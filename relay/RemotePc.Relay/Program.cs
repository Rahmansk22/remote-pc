using System.Net.WebSockets;
using RemotePc.Relay;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(options =>
{
    options.Limits.MaxRequestBodySize = 30 * 1024 * 1024;
});
builder.Services.AddSingleton<RelayHub>();

var app = builder.Build();
app.UseWebSockets(new WebSocketOptions
{
    KeepAliveInterval = TimeSpan.FromSeconds(25)
});

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

var quickPairs = new System.Collections.Concurrent.ConcurrentDictionary<string, (string PayloadJson, DateTimeOffset ExpiresAt)>();

app.MapPost("/pair/quick/{code}", async (string code, HttpContext context) =>
{
    if (code.Length is < 4 or > 12 || !code.All(char.IsDigit))
    {
        return Results.BadRequest(new { error = "Invalid quick code." });
    }

    using var reader = new StreamReader(context.Request.Body);
    var json = await reader.ReadToEndAsync();
    if (string.IsNullOrWhiteSpace(json) || json.Length > 16384)
    {
        return Results.BadRequest(new { error = "Invalid payload." });
    }

    var now = DateTimeOffset.UtcNow;
    if (quickPairs.Count > 100)
    {
        foreach (var kvp in quickPairs)
        {
            if (kvp.Value.ExpiresAt <= now)
            {
                quickPairs.TryRemove(kvp.Key, out _);
            }
        }
    }

    quickPairs[code] = (json, now.AddMinutes(5));
    return Results.Ok(new { code });
});

app.MapGet("/pair/quick/{code}", (string code) =>
{
    if (!quickPairs.TryRemove(code, out var entry) || entry.ExpiresAt <= DateTimeOffset.UtcNow)
    {
        return Results.NotFound(new { error = "Quick code expired or not found." });
    }

    return Results.Text(entry.PayloadJson, "application/json");
});

app.MapGet("/agent/status/{computerId}", (string computerId, RelayHub hub) =>
    Results.Ok(new { computerId, online = hub.IsAgentOnline(computerId) }));

app.Map("/agent/connect", async (HttpContext context, RelayHub hub) =>
{
    if (!context.WebSockets.IsWebSocketRequest)
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        return;
    }

    var computerId = context.Request.Headers["X-RPC-Computer-Id"].ToString();
    var relaySecret = context.Request.Headers["X-RPC-Relay-Secret"].ToString();
    if (string.IsNullOrWhiteSpace(computerId))
    {
        computerId = context.Request.Query["computerId"].ToString();
    }

    if (string.IsNullOrWhiteSpace(relaySecret))
    {
        relaySecret = context.Request.Query["secret"].ToString();
    }

    using var socket = await context.WebSockets.AcceptWebSocketAsync();
    if (!hub.TryRegisterAgent(computerId, relaySecret, socket, out var error))
    {
        try
        {
            await socket.CloseAsync(WebSocketCloseStatus.PolicyViolation, error ?? "Unauthorized", context.RequestAborted);
        }
        catch
        {
        }
        return;
    }

    await hub.RunAgentReceiveLoopAsync(computerId, socket, context.RequestAborted);
});

app.MapMethods("/relay/{computerId}/{**rest}", ["GET", "POST"], async (
    string computerId,
    string? rest,
    HttpContext context,
    RelayHub hub) =>
{
    var path = "/" + (rest ?? string.Empty).TrimStart('/');
    var pathAndQuery = path + context.Request.QueryString;

    var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    foreach (var header in context.Request.Headers)
    {
        if (header.Key.StartsWith("X-RPC-", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(header.Key, "Content-Type", StringComparison.OrdinalIgnoreCase))
        {
            headers[header.Key] = header.Value.ToString();
        }
    }

    await using var ms = new MemoryStream();
    await context.Request.Body.CopyToAsync(ms, context.RequestAborted);
    var body = ms.ToArray();

    RelayEnvelope? response;
    try
    {
        response = await hub.ForwardRequestAsync(
            computerId,
            context.Request.Method,
            pathAndQuery,
            headers,
            body,
            TimeSpan.FromSeconds(35),
            context.RequestAborted);
    }
    catch (OperationCanceledException)
    {
        return Results.StatusCode(StatusCodes.Status504GatewayTimeout);
    }

    if (response is null)
    {
        return Results.Json(
            new { error = "Computer is offline on the relay." },
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }

    if (response.Headers is not null)
    {
        foreach (var kvp in response.Headers)
        {
            if (kvp.Key.StartsWith("X-Screen-", StringComparison.OrdinalIgnoreCase) ||
                kvp.Key.StartsWith("X-RPC-", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(kvp.Key, "Content-Disposition", StringComparison.OrdinalIgnoreCase))
            {
                context.Response.Headers[kvp.Key] = kvp.Value;
            }
        }
    }

    var contentType = response.Headers is not null &&
                      response.Headers.TryGetValue("Content-Type", out var ct) &&
                      !string.IsNullOrWhiteSpace(ct)
        ? ct
        : "application/json";

    byte[] responseBytes;
    try
    {
        responseBytes = string.IsNullOrEmpty(response.BodyBase64)
            ? Array.Empty<byte>()
            : Convert.FromBase64String(response.BodyBase64);
    }
    catch (FormatException)
    {
        return Results.Json(
            new { error = "Invalid binary payload from agent." },
            statusCode: StatusCodes.Status502BadGateway);
    }

    var statusCode = response.StatusCode ?? StatusCodes.Status200OK;
    if (responseBytes.Length == 0)
    {
        if (!string.IsNullOrWhiteSpace(contentType) &&
            statusCode != StatusCodes.Status204NoContent &&
            statusCode != StatusCodes.Status304NotModified)
        {
            context.Response.ContentType = contentType;
        }

        return Results.StatusCode(statusCode);
    }

    context.Response.StatusCode = statusCode;
    return Results.Bytes(responseBytes, contentType: contentType);
});

app.Run();
