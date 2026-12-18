using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using RemotePc.Agent.Models;
using RemotePc.Agent.Security;
using RemotePc.Agent.Services;

namespace RemotePc.Agent.Tests;

[TestClass]
[DoNotParallelize]
public sealed class UnifiedRemoteCapabilityTests
{
    [TestMethod]
    public void AgentCapabilitySettings_PersistsToggles()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "rpc-cap-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var settingsPath = Path.Combine(tempDir, "capabilities.json");
            var settings = new AgentCapabilitySettings(settingsPath);
            Assert.IsFalse(settings.IsEnabled(RemoteCapability.Input));
            Assert.IsFalse(settings.IsEnabled(RemoteCapability.Terminal));

            settings.SetEnabled(RemoteCapability.Input, true);
            settings.SetEnabled(RemoteCapability.Files, true);

            var reloaded = new AgentCapabilitySettings(settingsPath);
            Assert.IsTrue(reloaded.IsEnabled(RemoteCapability.Input));
            Assert.IsTrue(reloaded.IsEnabled(RemoteCapability.Files));
            Assert.IsFalse(reloaded.IsEnabled(RemoteCapability.Terminal));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public void FileBrowserService_CrudAndSanitization_Work()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "rpc-files-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var files = new FileBrowserService();
            var mkdir = files.CreateDirectory(tempDir, "sub");
            Assert.IsTrue(mkdir.Accepted);

            var subDir = Path.Combine(tempDir, "sub");
            var upload = files.Upload(subDir, "../note.txt", "hello"u8.ToArray());
            Assert.IsTrue(upload.Accepted);
            Assert.IsTrue(File.Exists(Path.Combine(subDir, "note.txt")));

            var listed = files.List(subDir);
            Assert.AreEqual(1, listed.Entries.Count);
            Assert.AreEqual("note.txt", listed.Entries[0].Name);

            var downloaded = files.Download(Path.Combine(subDir, "note.txt"), 1024);
            Assert.AreEqual("hello", Encoding.UTF8.GetString(downloaded.Content));

            var renamed = files.Rename(Path.Combine(subDir, "note.txt"), "renamed.txt");
            Assert.IsTrue(renamed.Accepted);
            Assert.IsTrue(File.Exists(Path.Combine(subDir, "renamed.txt")));

            var deleted = files.Delete(Path.Combine(subDir, "renamed.txt"));
            Assert.IsTrue(deleted.Accepted);
            Assert.IsFalse(File.Exists(Path.Combine(subDir, "renamed.txt")));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public async Task TerminalService_ExecutesPowerShellCommand()
    {
        var terminal = new TerminalService();
        var result = await terminal.ExecuteAsync("Write-Output 'rpc-ok'");
        Assert.AreEqual(0, result.ExitCode);
        Assert.IsFalse(result.TimedOut);
        StringAssert.Contains(result.Stdout, "rpc-ok");
    }

    [TestMethod]
    public async Task ControlApiServer_EnforcesCapabilityToggles()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "rpc-srv-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var address = IPAddress.Loopback;
            using var certificate = CreateCertificate(address);
            var deviceStore = new MemoryDeviceStore();
            var deviceId = Guid.NewGuid().ToString("N");
            var key = RandomNumberGenerator.GetBytes(32);
            deviceStore.Add(new PairedDevice(deviceId, "Phone", Convert.ToBase64String(key), DateTimeOffset.UtcNow));

            var pairingManager = new PairingManager(deviceStore);
            var capabilities = new AgentCapabilitySettings(Path.Combine(tempDir, "caps.json"));
            var fakeInput = new FakeInputSimulator();
            var fakeMedia = new FakeMediaController();

            await using var server = new ControlApiServer(
                pairingManager,
                new SystemStatusProvider(),
                new FakeActionExecutor(),
                new MemoryAuditLog(),
                capabilitySettings: capabilities,
                inputSimulator: fakeInput,
                mediaController: fakeMedia);
            await server.StartAsync(address, certificate);

            var fingerprint = ServerCertificateStore.GetSha256Fingerprint(certificate);
            using var handler = new HttpClientHandler
            {
                UseProxy = false,
                ServerCertificateCustomValidationCallback = (_, peerCert, _, _) =>
                    peerCert is not null &&
                    peerCert.GetCertHashString(HashAlgorithmName.SHA256)
                        .Equals(fingerprint, StringComparison.OrdinalIgnoreCase)
            };
            using var client = new HttpClient(handler)
            {
                BaseAddress = new Uri($"https://{address}:{ControlApiServer.Port}")
            };

            // Disabled by default -> 403 Forbidden
            var inputBody = JsonSerializer.SerializeToUtf8Bytes(new { type = "move", dx = 10, dy = -5 });
            using var forbiddenResp = await SendSignedAsync(client, deviceId, key, "/v1/input", inputBody);
            Assert.AreEqual(HttpStatusCode.Forbidden, forbiddenResp.StatusCode);
            Assert.AreEqual(0, fakeInput.Calls);

            // Enable Input -> 200 OK
            capabilities.SetEnabled(RemoteCapability.Input, true);
            using var okResp = await SendSignedAsync(client, deviceId, key, "/v1/input", inputBody);
            Assert.AreEqual(HttpStatusCode.OK, okResp.StatusCode);
            Assert.AreEqual(1, fakeInput.Calls);

            // Media disabled -> 403, then enabled -> 200
            var mediaBody = JsonSerializer.SerializeToUtf8Bytes(new { action = "VOLUME_UP" });
            using var mediaForbidden = await SendSignedAsync(client, deviceId, key, "/v1/media", mediaBody);
            Assert.AreEqual(HttpStatusCode.Forbidden, mediaForbidden.StatusCode);

            capabilities.SetEnabled(RemoteCapability.Media, true);
            using var mediaOk = await SendSignedAsync(client, deviceId, key, "/v1/media", mediaBody);
            Assert.AreEqual(HttpStatusCode.OK, mediaOk.StatusCode);
            Assert.AreEqual(1, fakeMedia.Calls);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public void MediaAndInput_NativeInputStructSize_MatchesWin32()
    {
        var expectedSize = IntPtr.Size == 8 ? 40 : 28;
        var mediaInputType = typeof(MediaControlService).GetNestedType(
            "INPUT",
            System.Reflection.BindingFlags.NonPublic);
        var simInputType = typeof(InputSimulationService).GetNestedType(
            "INPUT",
            System.Reflection.BindingFlags.NonPublic);

        Assert.IsNotNull(mediaInputType);
        Assert.IsNotNull(simInputType);
        Assert.AreEqual(expectedSize, System.Runtime.InteropServices.Marshal.SizeOf(mediaInputType));
        Assert.AreEqual(expectedSize, System.Runtime.InteropServices.Marshal.SizeOf(simInputType));
    }

    [TestMethod]
    public void AgentCapabilitySettings_LoadsCamelCaseJson()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "rpc-cap-case-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var settingsPath = Path.Combine(tempDir, "capabilities.json");
            File.WriteAllText(settingsPath, """{"input":true,"media":false,"files":true,"screen":true,"appsAndProcesses":false,"terminal":true}""");
            var settings = new AgentCapabilitySettings(settingsPath);
            Assert.IsTrue(settings.IsEnabled(RemoteCapability.Input));
            Assert.IsFalse(settings.IsEnabled(RemoteCapability.Media));
            Assert.IsTrue(settings.IsEnabled(RemoteCapability.Files));
            Assert.IsTrue(settings.IsEnabled(RemoteCapability.Screen));
            Assert.IsFalse(settings.IsEnabled(RemoteCapability.AppsAndProcesses));
            Assert.IsTrue(settings.IsEnabled(RemoteCapability.Terminal));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [TestMethod]
    public void InputAndFileServices_HandleNullOrEmptyInputsGracefully()
    {
        var input = new InputSimulationService();
        var inputResult = input.Execute(new InputCommand(null!));
        Assert.IsFalse(inputResult.Accepted);

        var files = new FileBrowserService();
        Assert.IsFalse(files.CreateDirectory(null!, "folder").Accepted);
        Assert.IsFalse(files.CreateDirectory("C:\\", null!).Accepted);
        Assert.IsFalse(files.Rename(null!, "new.txt").Accepted);
        Assert.IsFalse(files.Rename("C:\\test.txt", null!).Accepted);
    }

    private static async Task<HttpResponseMessage> SendSignedAsync(
        HttpClient client,
        string deviceId,
        byte[] key,
        string path,
        byte[] body)
    {
        var reqId = Guid.NewGuid().ToString("N");
        var ts = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var signed = RequestAuthenticator.Sign(deviceId, "POST", path, ts, reqId, key, body);
        using var message = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new ByteArrayContent(body)
        };
        message.Headers.Add("X-RPC-Device-Id", signed.DeviceId);
        message.Headers.Add("X-RPC-Timestamp", signed.UnixTimeSeconds.ToString());
        message.Headers.Add("X-RPC-Request-Id", signed.RequestId);
        message.Headers.Add("X-RPC-Body-Sha256", signed.BodySha256);
        message.Headers.Add("X-RPC-Signature", signed.Signature);
        return await client.SendAsync(message);
    }

    private static X509Certificate2 CreateCertificate(IPAddress address)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(
            $"CN={Environment.MachineName}",
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(
            X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment,
            critical: false));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
            [new Oid("1.3.6.1.5.5.7.3.1")],
            critical: false));
        var san = new SubjectAlternativeNameBuilder();
        san.AddIpAddress(address);
        request.CertificateExtensions.Add(san.Build());
        using var ephemeral = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddDays(30));
        return X509CertificateLoader.LoadPkcs12(
            ephemeral.Export(X509ContentType.Pfx),
            password: null,
            X509KeyStorageFlags.Exportable | X509KeyStorageFlags.UserKeySet);
    }

    private sealed class FakeInputSimulator : IInputSimulator
    {
        public int Calls { get; private set; }
        public ActionResult Execute(InputCommand command)
        {
            Calls++;
            return new ActionResult(true, "ok");
        }
    }

    private sealed class FakeMediaController : IMediaController
    {
        public int Calls { get; private set; }
        public ActionResult Execute(MediaAction action)
        {
            Calls++;
            return new ActionResult(true, "ok");
        }
    }

    private sealed class FakeActionExecutor : IWindowsActionExecutor
    {
        public ActionResult Execute(LocalPowerAction action) => new(true, "ok");
    }

    private sealed class MemoryDeviceStore : IDeviceStore
    {
        private readonly List<PairedDevice> _devices = [];
        public IReadOnlyList<PairedDevice> Load() => _devices;
        public void Save(IReadOnlyCollection<PairedDevice> devices)
        {
            _devices.Clear();
            _devices.AddRange(devices);
        }
        public void Add(PairedDevice device) => _devices.Add(device);
    }

    private sealed class MemoryAuditLog : IAuditLog
    {
        public void Record(string operation, string outcome) { }
        public IReadOnlyList<AuditEntry> ReadRecent(int maxCount) => [];
    }
}
