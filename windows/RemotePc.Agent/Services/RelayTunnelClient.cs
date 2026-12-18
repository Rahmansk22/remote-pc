using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RemotePc.Agent.Services;

public sealed class RelaySettings
{
    private readonly string _settingsPath;
    private readonly object _gate = new();
    private RelayConfig _config;

    public sealed record RelayConfig(
        bool Enabled,
        string RelayUrl,
        string ComputerId,
        string RelaySecret,
        bool AutoStartControl = false);

    public RelaySettings(string? settingsPath = null)
    {
        _settingsPath = settingsPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RemotePc.Agent",
            "relay.json");
        _config = Load();
    }

    public RelayConfig GetConfig()
    {
        lock (_gate)
        {
            return _config;
        }
    }

    public RelayConfig Update(bool enabled, string relayUrl, bool? autoStartControl = null)
    {
        lock (_gate)
        {
            _config = _config with
            {
                Enabled = enabled,
                RelayUrl = relayUrl.Trim().TrimEnd('/'),
                AutoStartControl = autoStartControl ?? _config.AutoStartControl
            };
            Save(_config);
            return _config;
        }
    }

    public void SetAutoStartControl(bool autoStart)
    {
        lock (_gate)
        {
            _config = _config with { AutoStartControl = autoStart };
            Save(_config);
        }
    }

    private RelayConfig Load()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                var loaded = JsonSerializer.Deserialize<RelayConfig>(File.ReadAllText(_settingsPath));
                if (loaded is not null && !string.IsNullOrWhiteSpace(loaded.ComputerId) && !string.IsNullOrWhiteSpace(loaded.RelaySecret))
                {
                    return loaded;
                }
            }
        }
        catch
        {
        }

        var fresh = new RelayConfig(
            Enabled: false,
            RelayUrl: string.Empty,
            ComputerId: Guid.NewGuid().ToString("N"),
            RelaySecret: Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
        Save(fresh);
        return fresh;
    }

    private void Save(RelayConfig config)
    {
        var dir = Path.GetDirectoryName(_settingsPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        File.WriteAllText(_settingsPath, JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true }));
    }
}

public sealed class RelayTunnelClient : IAsyncDisposable
{
    private sealed record RelayEnvelope(
        [property: JsonPropertyName("id")] string Id,
        [property: JsonPropertyName("kind")] string Kind,
        [property: JsonPropertyName("method")] string? Method = null,
        [property: JsonPropertyName("path")] string? Path = null,
        [property: JsonPropertyName("headers")] Dictionary<string, string>? Headers = null,
        [property: JsonPropertyName("bodyBase64")] string? BodyBase64 = null,
        [property: JsonPropertyName("statusCode")] int? StatusCode = null);

    private readonly string _relayBaseUrl;
    private readonly string _computerId;
    private readonly string _relaySecret;
    private readonly Uri _localApiBaseUri;
    private readonly HttpClient _localHttpClient;
    private readonly CancellationTokenSource _cts = new();
    private Task? _runnerTask;

    public event Action<string>? StatusChanged;

    public RelayTunnelClient(
        string relayBaseUrl,
        string computerId,
        string relaySecret,
        Uri localApiBaseUri,
        X509Certificate2 pinnedCertificate)
    {
        _relayBaseUrl = relayBaseUrl.Trim().TrimEnd('/');
        _computerId = computerId;
        _relaySecret = relaySecret;
        _localApiBaseUri = localApiBaseUri;

        var expectedThumbprint = pinnedCertificate.GetCertHashString(HashAlgorithmName.SHA256);
        var handler = new HttpClientHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            ServerCertificateCustomValidationCallback = (_, cert, _, _) =>
                cert is not null &&
                cert.GetCertHashString(HashAlgorithmName.SHA256)
                    .Equals(expectedThumbprint, StringComparison.OrdinalIgnoreCase)
        };
        _localHttpClient = new HttpClient(handler)
        {
            BaseAddress = _localApiBaseUri,
            Timeout = TimeSpan.FromSeconds(25)
        };
    }

    public void Start()
    {
        if (_runnerTask is not null)
        {
            return;
        }

        _runnerTask = Task.Run(() => RunLoopAsync(_cts.Token));
    }

    private async Task RunLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                StatusChanged?.Invoke("Connecting to relay...");
                var wsUri = BuildWebSocketUri(_relayBaseUrl, _computerId, _relaySecret);
                using var socket = new ClientWebSocket();
                socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(25);
                await socket.ConnectAsync(wsUri, cancellationToken);
                StatusChanged?.Invoke("Relay connected (accessible from any network).");

                await ReceiveLoopAsync(socket, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                StatusChanged?.Invoke($"Relay disconnected ({ex.Message}); retrying in 5s...");
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }

        StatusChanged?.Invoke("Relay disconnected.");
    }

    private async Task ReceiveLoopAsync(ClientWebSocket socket, CancellationToken cancellationToken)
    {
        var sendLock = new SemaphoreSlim(1, 1);
        var buffer = new byte[64 * 1024];
        using var ms = new MemoryStream();

        while (socket.State == WebSocketState.Open && !cancellationToken.IsCancellationRequested)
        {
            ms.SetLength(0);
            WebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(buffer, cancellationToken);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    return;
                }

                ms.Write(buffer, 0, result.Count);
                if (ms.Length > 40 * 1024 * 1024)
                {
                    throw new InvalidOperationException("Relay frame exceeded limit.");
                }
            }
            while (!result.EndOfMessage);

            if (result.MessageType != WebSocketMessageType.Text)
            {
                continue;
            }

            RelayEnvelope? envelope;
            try
            {
                envelope = JsonSerializer.Deserialize<RelayEnvelope>(ms.GetBuffer().AsSpan(0, (int)ms.Length));
            }
            catch (JsonException)
            {
                continue;
            }

            if (envelope is null || envelope.Kind != "request")
            {
                continue;
            }

            _ = Task.Run(async () =>
            {
                var responseEnvelope = await DispatchLocalAsync(envelope, cancellationToken);
                var bytes = JsonSerializer.SerializeToUtf8Bytes(responseEnvelope);
                try
                {
                    await sendLock.WaitAsync(cancellationToken);
                    try
                    {
                        if (socket.State == WebSocketState.Open)
                        {
                            await socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, cancellationToken);
                        }
                    }
                    finally
                    {
                        sendLock.Release();
                    }
                }
                catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or ObjectDisposedException)
                {
                }
            }, cancellationToken);
        }
    }

    private async Task<RelayEnvelope> DispatchLocalAsync(RelayEnvelope req, CancellationToken cancellationToken)
    {
        try
        {
            var method = string.Equals(req.Method, "GET", StringComparison.OrdinalIgnoreCase)
                ? HttpMethod.Get
                : HttpMethod.Post;
            var path = req.Path ?? "/";
            using var message = new HttpRequestMessage(method, path);

            if (method == HttpMethod.Post)
            {
                var bodyBytes = string.IsNullOrEmpty(req.BodyBase64)
                    ? Array.Empty<byte>()
                    : Convert.FromBase64String(req.BodyBase64);
                message.Content = new ByteArrayContent(bodyBytes);
                var contentType = req.Headers?
                    .FirstOrDefault(kvp => kvp.Key.Equals("Content-Type", StringComparison.OrdinalIgnoreCase))
                    .Value;
                if (!string.IsNullOrWhiteSpace(contentType))
                {
                    message.Content.Headers.TryAddWithoutValidation("Content-Type", contentType);
                }
                else
                {
                    message.Content.Headers.TryAddWithoutValidation("Content-Type", "application/json");
                }
            }

            if (req.Headers is not null)
            {
                foreach (var kvp in req.Headers)
                {
                    if (kvp.Key.StartsWith("X-RPC-", StringComparison.OrdinalIgnoreCase))
                    {
                        message.Headers.TryAddWithoutValidation(kvp.Key, kvp.Value);
                    }
                }
            }

            using var resp = await _localHttpClient.SendAsync(message, cancellationToken);
            var respBytes = await resp.Content.ReadAsByteArrayAsync(cancellationToken);
            var respHeaders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (resp.Content.Headers.ContentType is not null)
            {
                respHeaders["Content-Type"] = resp.Content.Headers.ContentType.ToString();
            }

            if (resp.Content.Headers.ContentDisposition is not null)
            {
                respHeaders["Content-Disposition"] = resp.Content.Headers.ContentDisposition.ToString();
            }

            foreach (var h in resp.Headers)
            {
                if (h.Key.StartsWith("X-Screen-", StringComparison.OrdinalIgnoreCase))
                {
                    respHeaders[h.Key] = string.Join(",", h.Value);
                }
            }

            return new RelayEnvelope(
                Id: req.Id,
                Kind: "response",
                StatusCode: (int)resp.StatusCode,
                Headers: respHeaders,
                BodyBase64: respBytes.Length > 0 ? Convert.ToBase64String(respBytes) : string.Empty);
        }
        catch (Exception ex)
        {
            var errBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { error = ex.Message }));
            return new RelayEnvelope(
                Id: req.Id,
                Kind: "response",
                StatusCode: 502,
                Headers: new Dictionary<string, string> { ["Content-Type"] = "application/json" },
                BodyBase64: Convert.ToBase64String(errBytes));
        }
    }

    private static Uri BuildWebSocketUri(string relayBaseUrl, string computerId, string relaySecret)
    {
        var baseUri = new Uri(relayBaseUrl);
        var wsScheme = baseUri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase) ? "wss" : "ws";
        var builder = new UriBuilder(baseUri)
        {
            Scheme = wsScheme,
            Port = baseUri.IsDefaultPort ? -1 : baseUri.Port,
            Path = baseUri.AbsolutePath.TrimEnd('/') + "/agent/connect",
            Query = $"computerId={Uri.EscapeDataString(computerId)}&secret={Uri.EscapeDataString(relaySecret)}"
        };
        return builder.Uri;
    }

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        if (_runnerTask is not null)
        {
            try
            {
                await _runnerTask;
            }
            catch
            {
            }
        }

        _localHttpClient.Dispose();
        _cts.Dispose();
    }
}
