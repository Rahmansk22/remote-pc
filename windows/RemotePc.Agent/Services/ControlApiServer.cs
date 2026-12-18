using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.Logging;
using RemotePc.Agent.Models;
using RemotePc.Agent.Security;

namespace RemotePc.Agent.Services;

public sealed class ControlApiServer : IAsyncDisposable
{
    public const int Port = 47821;
    private const int MaximumBodyBytes = 16 * 1024;
    private const int MaxUploadBodyBytes = 25 * 1024 * 1024;
    private const int PerDeviceRequestsPerMinute = 30;
    private const int InteractiveRequestsPerMinute = 1200;
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };
    private readonly RequestAuthenticator _authenticator = new();
    private readonly CommandExecutionCache _commandExecutionCache;
    private readonly PairingManager _pairingManager;
    private readonly SystemStatusProvider _statusProvider;
    private readonly IWindowsActionExecutor _actionService;
    private readonly IAuditLog _auditLog;
    private readonly AgentCapabilitySettings _capabilitySettings;
    private readonly IInputSimulator _inputSimulator;
    private readonly IMediaController _mediaController;
    private readonly IFileBrowserService _fileBrowser;
    private readonly IScreenCaptureService _screenCapture;
    private readonly IProcessAndAppService _processAndAppService;
    private readonly ITerminalService _terminalService;
    private WebApplication? _application;

    public ControlApiServer(
        PairingManager pairingManager,
        SystemStatusProvider statusProvider,
        IWindowsActionExecutor actionService,
        IAuditLog auditLog,
        CommandExecutionCache? commandExecutionCache = null,
        AgentCapabilitySettings? capabilitySettings = null,
        IInputSimulator? inputSimulator = null,
        IMediaController? mediaController = null,
        IFileBrowserService? fileBrowser = null,
        IScreenCaptureService? screenCapture = null,
        IProcessAndAppService? processAndAppService = null,
        ITerminalService? terminalService = null)
    {
        _pairingManager = pairingManager;
        _statusProvider = statusProvider;
        _actionService = actionService;
        _auditLog = auditLog;
        _commandExecutionCache = commandExecutionCache ?? new CommandExecutionCache();
        _capabilitySettings = capabilitySettings ?? new AgentCapabilitySettings();
        _inputSimulator = inputSimulator ?? new InputSimulationService();
        _mediaController = mediaController ?? new MediaControlService();
        _fileBrowser = fileBrowser ?? new FileBrowserService();
        _screenCapture = screenCapture ?? new ScreenCaptureService();
        _processAndAppService = processAndAppService ?? new ProcessAndAppService();
        _terminalService = terminalService ?? new TerminalService();
    }

    public async Task StartAsync(IPAddress privateAddress, X509Certificate2 certificate)
    {
        if (_application is not null)
        {
            throw new InvalidOperationException("The local control server is already running.");
        }

        if (!IsPrivateIpv4(privateAddress) && !IPAddress.IsLoopback(privateAddress))
        {
            throw new ArgumentException("The control server can only bind to a private IPv4 address or loopback.", nameof(privateAddress));
        }

        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Limits.MaxRequestBodySize = MaxUploadBodyBytes;
            options.Listen(privateAddress, Port, listen => listen.UseHttps(certificate));
        });
        builder.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 1500,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
                        AutoReplenishment = true
                    }));
            options.AddPolicy("pairing-request", context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 4,
                        Window = TimeSpan.FromMinutes(5),
                        QueueLimit = 0,
                        AutoReplenishment = true
                    }));
            options.AddPolicy("pairing-poll", context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = 60,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
                        AutoReplenishment = true
                    }));
            options.AddPolicy("paired-device", context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    GetDevicePartitionKey(context),
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = PerDeviceRequestsPerMinute,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
                        AutoReplenishment = true
                    }));
            options.AddPolicy("interactive-device", context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    GetDevicePartitionKey(context),
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = InteractiveRequestsPerMinute,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
                        AutoReplenishment = true
                    }));
        });

        var app = builder.Build();
        app.UseRateLimiter();
        app.MapPost("/v1/pair/request", (Delegate)HandlePairRequest)
            .RequireRateLimiting("pairing-request");
        app.MapGet("/v1/pair/result/{approvalId}", (Delegate)HandlePairResult)
            .RequireRateLimiting("pairing-poll");
        app.MapPost("/v1/status", (Delegate)HandleStatus)
            .RequireRateLimiting("paired-device");
        app.MapPost("/v1/activity", (Delegate)HandleActivity)
            .RequireRateLimiting("paired-device");
        app.MapPost("/v1/commands", (Delegate)HandleCommand)
            .RequireRateLimiting("paired-device");
        app.MapPost("/v1/input", (Delegate)HandleInput)
            .RequireRateLimiting("interactive-device");
        app.MapPost("/v1/media", (Delegate)HandleMedia)
            .RequireRateLimiting("interactive-device");
        app.MapPost("/v1/screen", (Delegate)HandleScreen)
            .RequireRateLimiting("interactive-device");
        app.MapPost("/v1/files/list", (Delegate)HandleFilesList)
            .RequireRateLimiting("interactive-device");
        app.MapPost("/v1/files/open", (Delegate)HandleFilesOpen)
            .RequireRateLimiting("interactive-device");
        app.MapPost("/v1/files/download", (Delegate)HandleFilesDownload)
            .RequireRateLimiting("interactive-device");
        app.MapPost("/v1/files/upload", (Delegate)HandleFilesUpload)
            .RequireRateLimiting("interactive-device");
        app.MapPost("/v1/files/mkdir", (Delegate)HandleFilesMkdir)
            .RequireRateLimiting("interactive-device");
        app.MapPost("/v1/files/rename", (Delegate)HandleFilesRename)
            .RequireRateLimiting("interactive-device");
        app.MapPost("/v1/files/delete", (Delegate)HandleFilesDelete)
            .RequireRateLimiting("interactive-device");
        app.MapPost("/v1/apps/list", (Delegate)HandleAppsList)
            .RequireRateLimiting("interactive-device");
        app.MapPost("/v1/apps/launch", (Delegate)HandleAppsLaunch)
            .RequireRateLimiting("interactive-device");
        app.MapPost("/v1/processes/list", (Delegate)HandleProcessesList)
            .RequireRateLimiting("interactive-device");
        app.MapPost("/v1/processes/kill", (Delegate)HandleProcessesKill)
            .RequireRateLimiting("interactive-device");
        app.MapPost("/v1/terminal/exec", (Delegate)HandleTerminalExec)
            .RequireRateLimiting("interactive-device");

        try
        {
            await app.StartAsync();
            _application = app;
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }
    }

    public async Task StopAsync()
    {
        var app = Interlocked.Exchange(ref _application, null);
        if (app is null)
        {
            return;
        }

        await app.StopAsync();
        await app.DisposeAsync();
    }

    public ValueTask DisposeAsync() => new(StopAsync());

    private async Task<IResult> HandlePairRequest(HttpContext context)
    {
        var body = await ReadBodyAsync(context.Request);
        if (body is null)
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        PairingRequest? request;
        try
        {
            request = JsonSerializer.Deserialize<PairingRequest>(
                body,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        }
        catch (JsonException)
        {
            return Results.BadRequest(new { error = "Invalid pairing request." });
        }

        if (request is null)
        {
            return Results.BadRequest(new { error = "Pairing request is invalid or expired." });
        }

        if (!_pairingManager.TryCreateRequest(request, DateTimeOffset.UtcNow, out var pending, out var pairError))
        {
            return Results.BadRequest(new { error = pairError });
        }

        return Results.Accepted(
            $"/v1/pair/result/{pending!.ApprovalId}",
            new { approvalId = pending.ApprovalId, state = "pending" });
    }

    private IResult HandlePairResult(string approvalId)
    {
        if (approvalId.Length is < 40 or > 64)
        {
            return Results.NotFound();
        }

        var decision = _pairingManager.GetDecision(approvalId, DateTimeOffset.UtcNow);
        var state = decision switch
        {
            PairingDecision.Pending => "pending",
            PairingDecision.Approved => "approved",
            PairingDecision.Rejected => "rejected",
            _ => "expired"
        };
        return Results.Ok(new { state });
    }

    private async Task<IResult> HandleStatus(HttpContext context)
    {
        var authResult = await AuthenticateAsync(context);
        if (!authResult.Authorized)
        {
            return Results.Unauthorized();
        }

        try
        {
            var status = _statusProvider.GetCurrentStatus() with
            {
                Capabilities = _capabilitySettings.GetSnapshot()
            };
            _auditLog.Record($"status:{authResult.DeviceId}", "completed");
            return Results.Ok(status);
        }
        catch (Exception exception) when (exception is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return Results.Problem("Unable to retrieve or record system status.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(authResult.Key);
        }
    }

    private async Task<IResult> HandleActivity(HttpContext context)
    {
        var authResult = await AuthenticateAsync(context);
        if (!authResult.Authorized)
        {
            return Results.Unauthorized();
        }

        try
        {
            return Results.Ok(new { records = _auditLog.ReadRecent(50) });
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Results.Problem("Unable to retrieve the activity history.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(authResult.Key);
        }
    }

    private async Task<IResult> HandleCommand(HttpContext context)
    {
        var authResult = await AuthenticateAsync(context, allowIdenticalReplay: true);
        if (!authResult.Authorized)
        {
            return Results.Unauthorized();
        }

        try
        {
            var body = (byte[])context.Items["rpc.body"]!;

            CommandRequest? command;
            try
            {
                command = JsonSerializer.Deserialize<CommandRequest>(
                    body,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            }
            catch (JsonException)
            {
                return Results.BadRequest(new { error = "Invalid command request." });
            }

            if (command is null ||
                !string.Equals(command.RequestId, context.Items["rpc.request-id"] as string, StringComparison.Ordinal) ||
                !Guid.TryParseExact(command.RequestId, "N", out _) ||
                !TryParseAction(command.Action, out var action))
            {
                return Results.BadRequest(new { error = "Unsupported command." });
            }

            if ((action is LocalPowerAction.ShutDown or LocalPowerAction.Restart) && !command.Confirmed)
            {
                return Results.BadRequest(new { error = "Explicit confirmation is required." });
            }

            if (!_commandExecutionCache.TryExecute(
                    authResult.DeviceId,
                    command.RequestId,
                    DateTimeOffset.UtcNow,
                    () => _actionService.Execute(action),
                    out var result,
                    out var wasExecuted))
            {
                return Results.Problem(
                    "The command cache is busy; the command was not executed.",
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            if (wasExecuted)
            {
                _auditLog.Record($"{action}:{authResult.DeviceId}", result.Accepted ? "accepted" : "failed");
            }

            return result.Accepted
                ? Results.Accepted(value: new { state = "accepted", message = result.Message })
                : Results.Problem(result.Message);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Results.Problem("The command result could not be recorded.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(authResult.Key);
        }
    }

    private async Task<(bool Authorized, string DeviceId, byte[] Key)> AuthenticateAsync(
        HttpContext context,
        bool allowIdenticalReplay = false,
        int maxBodyBytes = MaximumBodyBytes)
    {
        var body = await ReadBodyAsync(context.Request, maxBodyBytes);
        if (body is null)
        {
            return (false, string.Empty, []);
        }

        var headers = context.Request.Headers;
        var deviceId = headers["X-RPC-Device-Id"].ToString();
        if (deviceId.Length is < 1 or > 64 || !_pairingManager.TryGetKey(deviceId, out var key))
        {
            return (false, string.Empty, []);
        }

        if (!long.TryParse(headers["X-RPC-Timestamp"], NumberStyles.None, CultureInfo.InvariantCulture, out var timestamp))
        {
            CryptographicOperations.ZeroMemory(key);
            return (false, string.Empty, []);
        }

        var request = new AuthenticatedRequest(
            deviceId,
            context.Request.Method,
            context.Request.Path + context.Request.QueryString,
            timestamp,
            headers["X-RPC-Request-Id"].ToString(),
            headers["X-RPC-Body-Sha256"].ToString(),
            headers["X-RPC-Signature"].ToString());
        var valid = _authenticator.TryValidate(
            request,
            key,
            deviceId,
            body,
            DateTimeOffset.UtcNow,
            allowIdenticalReplay,
            out _,
            out _);
        if (!valid)
        {
            CryptographicOperations.ZeroMemory(key);
            return (false, string.Empty, []);
        }

        context.Items["rpc.body"] = body;
        context.Items["rpc.request-id"] = request.RequestId;
        return (true, deviceId, key);
    }

    private static async Task<byte[]?> ReadBodyAsync(HttpRequest request, int maxBytes = MaximumBodyBytes)
    {
        if (request.ContentLength is > 0 && request.ContentLength > maxBytes)
        {
            return null;
        }

        await using var buffer = new MemoryStream();
        var chunk = new byte[4096];
        int read;
        while ((read = await request.Body.ReadAsync(chunk)) > 0)
        {
            if (buffer.Length + read > maxBytes)
            {
                return null;
            }

            await buffer.WriteAsync(chunk.AsMemory(0, read));
        }

        return buffer.ToArray();
    }

    private static string GetDevicePartitionKey(HttpContext context)
    {
        var deviceId = context.Request.Headers["X-RPC-Device-Id"].ToString();
        if (deviceId.Length is 32 && Guid.TryParseExact(deviceId, "N", out _))
        {
            return $"device:{deviceId}";
        }

        return $"ip:{context.Connection.RemoteIpAddress?.ToString() ?? "unknown"}";
    }

    private static bool IsPrivateIpv4(IPAddress address){
        if (address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork)
        {
            return false;
        }

        var bytes = address.GetAddressBytes();
        return bytes[0] == 10 ||
               bytes[0] == 172 && bytes[1] is >= 16 and <= 31 ||
               bytes[0] == 192 && bytes[1] == 168;
    }

    private static bool TryParseAction(string action, out LocalPowerAction powerAction)
    {
        powerAction = action switch
        {
            "LOCK_PC" => LocalPowerAction.Lock,
            "SLEEP_PC" => LocalPowerAction.Sleep,
            "SHUTDOWN_PC" => LocalPowerAction.ShutDown,
            "RESTART_PC" => LocalPowerAction.Restart,
            _ => (LocalPowerAction)(-1)
        };
        return Enum.IsDefined(powerAction);
    }

    private async Task<IResult> HandleInput(HttpContext context) =>
        await ExecuteCapabilityJsonAsync<InputCommand>(
            context,
            RemoteCapability.Input,
            auditOperation: null,
            command =>
            {
                var result = _inputSimulator.Execute(command);
                return result.Accepted
                    ? Results.Ok(new { ok = true, message = result.Message })
                    : Results.BadRequest(new { error = result.Message });
            });

    private async Task<IResult> HandleMedia(HttpContext context) =>
        await ExecuteCapabilityJsonAsync<MediaRequest>(
            context,
            RemoteCapability.Media,
            auditOperation: null,
            req =>
            {
                if (!TryParseMediaAction(req.Action, out var action))
                {
                    return Results.BadRequest(new { error = "Unsupported media action." });
                }

                var result = _mediaController.Execute(action);
                return result.Accepted
                    ? Results.Ok(new { ok = true, message = result.Message })
                    : Results.BadRequest(new { error = result.Message });
            });

    private async Task<IResult> HandleScreen(HttpContext context)
    {
        var authResult = await AuthenticateAsync(context);
        if (!authResult.Authorized)
        {
            return Results.Unauthorized();
        }

        try
        {
            if (DisabledResult(RemoteCapability.Screen) is { } disabled)
            {
                return disabled;
            }

            var body = (byte[])context.Items["rpc.body"]!;
            var req = body.Length > 0
                ? TryDeserialize<ScreenRequest>(body)
                : new ScreenRequest(1280, 55);
            if (req is null)
            {
                return Results.BadRequest(new { error = "Invalid screen request." });
            }

            var frame = _screenCapture.CaptureJpeg(req.MaxWidth ?? 1280, req.Quality ?? 55);
            context.Response.Headers["X-Screen-Width"] = frame.Width.ToString(CultureInfo.InvariantCulture);
            context.Response.Headers["X-Screen-Height"] = frame.Height.ToString(CultureInfo.InvariantCulture);
            return Results.Bytes(frame.JpegBytes, "image/jpeg");
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)
        {
            return Results.Problem(ex.Message);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(authResult.Key);
        }
    }

    private async Task<IResult> HandleFilesList(HttpContext context) =>
        await ExecuteCapabilityJsonAsync<PathRequest>(
            context,
            RemoteCapability.Files,
            auditOperation: null,
            req =>
            {
                try
                {
                    return Results.Ok(_fileBrowser.List(req.Path));
                }
                catch (Exception ex) when (ex is DirectoryNotFoundException or UnauthorizedAccessException or IOException or ArgumentException)
                {
                    return Results.BadRequest(new { error = ex.Message });
                }
            });

    private async Task<IResult> HandleFilesOpen(HttpContext context) =>
        await ExecuteCapabilityJsonAsync<PathRequest>(
            context,
            RemoteCapability.Files,
            auditOperation: "files:open",
            req =>
            {
                if (string.IsNullOrWhiteSpace(req.Path))
                {
                    return Results.BadRequest(new { error = "Path is required." });
                }

                try
                {
                    var result = _fileBrowser.OpenOnPc(req.Path);
                    return result.Accepted
                        ? Results.Ok(new { ok = true, message = result.Message })
                        : Results.BadRequest(new { error = result.Message });
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or ArgumentException)
                {
                    return Results.BadRequest(new { error = ex.Message });
                }
            });

    private async Task<IResult> HandleFilesDownload(HttpContext context) =>
        await ExecuteCapabilityJsonAsync<PathRequest>(
            context,
            RemoteCapability.Files,
            auditOperation: "files:download",
            req =>
            {
                if (string.IsNullOrWhiteSpace(req.Path))
                {
                    return Results.BadRequest(new { error = "Path is required." });
                }

                try
                {
                    var download = _fileBrowser.Download(req.Path, MaxUploadBodyBytes);
                    return Results.File(download.Content, "application/octet-stream", download.FileName);
                }
                catch (Exception ex) when (ex is FileNotFoundException or UnauthorizedAccessException or IOException or InvalidOperationException or ArgumentException)
                {
                    return Results.BadRequest(new { error = ex.Message });
                }
            });

    private async Task<IResult> HandleFilesUpload(HttpContext context)
    {
        var authResult = await AuthenticateAsync(context, maxBodyBytes: MaxUploadBodyBytes);
        if (!authResult.Authorized)
        {
            return Results.Unauthorized();
        }

        try
        {
            if (DisabledResult(RemoteCapability.Files) is { } disabled)
            {
                return disabled;
            }

            var dir = context.Request.Query["dir"].ToString();
            var name = context.Request.Query["name"].ToString();
            if (string.IsNullOrWhiteSpace(dir) || string.IsNullOrWhiteSpace(name))
            {
                return Results.BadRequest(new { error = "Both 'dir' and 'name' query parameters are required." });
            }

            var body = (byte[])context.Items["rpc.body"]!;
            var result = _fileBrowser.Upload(dir, name, body);
            _auditLog.Record($"files:upload:{authResult.DeviceId}", result.Accepted ? "completed" : "failed");
            return result.Accepted
                ? Results.Ok(new { ok = true, message = result.Message })
                : Results.BadRequest(new { error = result.Message });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _auditLog.Record($"files:upload:{authResult.DeviceId}", "failed");
            return Results.BadRequest(new { error = ex.Message });
        }
        finally
        {
            CryptographicOperations.ZeroMemory(authResult.Key);
        }
    }

    private async Task<IResult> HandleFilesMkdir(HttpContext context) =>
        await ExecuteCapabilityJsonAsync<MkdirRequest>(
            context,
            RemoteCapability.Files,
            auditOperation: "files:mkdir",
            req =>
            {
                try
                {
                    var result = _fileBrowser.CreateDirectory(req.ParentPath, req.Name);
                    return result.Accepted
                        ? Results.Ok(new { ok = true, message = result.Message })
                        : Results.BadRequest(new { error = result.Message });
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    return Results.BadRequest(new { error = ex.Message });
                }
            });

    private async Task<IResult> HandleFilesRename(HttpContext context) =>
        await ExecuteCapabilityJsonAsync<RenameRequest>(
            context,
            RemoteCapability.Files,
            auditOperation: "files:rename",
            req =>
            {
                try
                {
                    var result = _fileBrowser.Rename(req.Path, req.NewName);
                    return result.Accepted
                        ? Results.Ok(new { ok = true, message = result.Message })
                        : Results.BadRequest(new { error = result.Message });
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    return Results.BadRequest(new { error = ex.Message });
                }
            });

    private async Task<IResult> HandleFilesDelete(HttpContext context) =>
        await ExecuteCapabilityJsonAsync<PathRequest>(
            context,
            RemoteCapability.Files,
            auditOperation: "files:delete",
            req =>
            {
                if (string.IsNullOrWhiteSpace(req.Path))
                {
                    return Results.BadRequest(new { error = "Path is required." });
                }

                try
                {
                    var result = _fileBrowser.Delete(req.Path);
                    return result.Accepted
                        ? Results.Ok(new { ok = true, message = result.Message })
                        : Results.BadRequest(new { error = result.Message });
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    return Results.BadRequest(new { error = ex.Message });
                }
            });

    private async Task<IResult> HandleAppsList(HttpContext context) =>
        await ExecuteCapabilityEmptyAsync(
            context,
            RemoteCapability.AppsAndProcesses,
            () => Results.Ok(new { apps = _processAndAppService.ListApps() }));

    private async Task<IResult> HandleAppsLaunch(HttpContext context) =>
        await ExecuteCapabilityJsonAsync<LaunchAppRequest>(
            context,
            RemoteCapability.AppsAndProcesses,
            auditOperation: "apps:launch",
            req =>
            {
                try
                {
                    var result = _processAndAppService.LaunchApp(req.Target);
                    return result.Accepted
                        ? Results.Ok(new { ok = true, message = result.Message })
                        : Results.BadRequest(new { error = result.Message });
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or ArgumentException)
                {
                    return Results.BadRequest(new { error = ex.Message });
                }
            });

    private async Task<IResult> HandleProcessesList(HttpContext context) =>
        await ExecuteCapabilityEmptyAsync(
            context,
            RemoteCapability.AppsAndProcesses,
            () => Results.Ok(new { processes = _processAndAppService.ListProcesses() }));

    private async Task<IResult> HandleProcessesKill(HttpContext context) =>
        await ExecuteCapabilityJsonAsync<KillProcessRequest>(
            context,
            RemoteCapability.AppsAndProcesses,
            auditOperation: "processes:kill",
            req =>
            {
                try
                {
                    var result = _processAndAppService.KillProcess(req.Pid);
                    return result.Accepted
                        ? Results.Ok(new { ok = true, message = result.Message })
                        : Results.BadRequest(new { error = result.Message });
                }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    return Results.BadRequest(new { error = ex.Message });
                }
            });

    private async Task<IResult> HandleTerminalExec(HttpContext context)
    {
        var authResult = await AuthenticateAsync(context);
        if (!authResult.Authorized)
        {
            return Results.Unauthorized();
        }

        try
        {
            if (DisabledResult(RemoteCapability.Terminal) is { } disabled)
            {
                return disabled;
            }

            var body = (byte[])context.Items["rpc.body"]!;
            var req = TryDeserialize<TerminalRequest>(body);
            if (req is null || string.IsNullOrWhiteSpace(req.Command))
            {
                return Results.BadRequest(new { error = "Command is required." });
            }

            var result = await _terminalService.ExecuteAsync(req.Command, req.WorkingDirectory, context.RequestAborted);
            _auditLog.Record($"terminal:exec:{authResult.DeviceId}", result.TimedOut ? "timed_out" : $"exit:{result.ExitCode}");
            return Results.Ok(result);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException)
        {
            return Results.BadRequest(new { error = ex.Message });
        }
        finally
        {
            CryptographicOperations.ZeroMemory(authResult.Key);
        }
    }

    private async Task<IResult> ExecuteCapabilityEmptyAsync(
        HttpContext context,
        RemoteCapability capability,
        Func<IResult> handler)
    {
        var authResult = await AuthenticateAsync(context);
        if (!authResult.Authorized)
        {
            return Results.Unauthorized();
        }

        try
        {
            if (DisabledResult(capability) is { } disabled)
            {
                return disabled;
            }

            return handler();
        }
        finally
        {
            CryptographicOperations.ZeroMemory(authResult.Key);
        }
    }

    private async Task<IResult> ExecuteCapabilityJsonAsync<TRequest>(
        HttpContext context,
        RemoteCapability capability,
        string? auditOperation,
        Func<TRequest, IResult> handler) where TRequest : class
    {
        var authResult = await AuthenticateAsync(context);
        if (!authResult.Authorized)
        {
            return Results.Unauthorized();
        }

        try
        {
            if (DisabledResult(capability) is { } disabled)
            {
                return disabled;
            }

            var body = (byte[])context.Items["rpc.body"]!;
            var request = TryDeserialize<TRequest>(body);
            if (request is null)
            {
                return Results.BadRequest(new { error = "Invalid request payload." });
            }

            var result = handler(request);
            if (auditOperation is not null)
            {
                _auditLog.Record($"{auditOperation}:{authResult.DeviceId}", "completed");
            }

            return result;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(authResult.Key);
        }
    }

    private IResult? DisabledResult(RemoteCapability capability)
    {
        if (_capabilitySettings.IsEnabled(capability))
        {
            return null;
        }

        return Results.Json(
            new { error = $"Capability '{capability}' is disabled on this PC." },
            statusCode: StatusCodes.Status403Forbidden);
    }

    private static T? TryDeserialize<T>(byte[] body) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(body, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool TryParseMediaAction(string action, out MediaAction mediaAction)
    {
        mediaAction = action switch
        {
            "VOLUME_UP" => MediaAction.VolumeUp,
            "VOLUME_DOWN" => MediaAction.VolumeDown,
            "VOLUME_MUTE" => MediaAction.VolumeMute,
            "MEDIA_PLAY_PAUSE" => MediaAction.PlayPause,
            "MEDIA_NEXT" => MediaAction.NextTrack,
            "MEDIA_PREV" => MediaAction.PreviousTrack,
            "MEDIA_STOP" => MediaAction.Stop,
            "BRIGHTNESS_UP" => MediaAction.BrightnessUp,
            "BRIGHTNESS_DOWN" => MediaAction.BrightnessDown,
            _ => (MediaAction)(-1)
        };
        return Enum.IsDefined(mediaAction);
    }

    private sealed record CommandRequest(string Action, string RequestId, bool Confirmed);
    private sealed record MediaRequest(string Action);
    private sealed record ScreenRequest(int? MaxWidth, int? Quality);
    private sealed record PathRequest(string? Path);
    private sealed record MkdirRequest(string ParentPath, string Name);
    private sealed record RenameRequest(string Path, string NewName);
    private sealed record LaunchAppRequest(string Target);
    private sealed record KillProcessRequest(int Pid);
    private sealed record TerminalRequest(string Command, string? WorkingDirectory);
}
