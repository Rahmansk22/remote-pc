using System.Net;
using System.Net.Http.Headers;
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
public sealed class ControlApiServerIntegrationTests
{
    [TestMethod]
    public async Task PairingApprovalAndAuthenticatedStatus_WorkOverPinnedHttps()
    {
        var address = IPAddress.Loopback;

        using var certificate = CreateCertificate(address);
        Assert.IsTrue(certificate.HasPrivateKey);
        Assert.IsNotNull(certificate.GetRSAPrivateKey());
        var deviceStore = new InMemoryDeviceStore();
        var pairingManager = new PairingManager(deviceStore);
        var actionExecutor = new InMemoryActionExecutor();
        var auditLog = new InMemoryAuditLog();
        var now = DateTimeOffset.UtcNow;
        var (pairingToken, _) = pairingManager.BeginPairing(now);
        pairingManager.ApprovalRequested += request =>
            pairingManager.Resolve(request.ApprovalId, approve: true, DateTimeOffset.UtcNow);

        await using var server = new ControlApiServer(
            pairingManager,
            new SystemStatusProvider(),
            actionExecutor,
            auditLog);
        await server.StartAsync(address, certificate);

        var fingerprint = ServerCertificateStore.GetSha256Fingerprint(certificate);
        using var handler = new HttpClientHandler
        {
            UseProxy = false,
            ServerCertificateCustomValidationCallback = (_, peerCertificate, _, _) =>
                peerCertificate is not null &&
                peerCertificate.GetCertHashString(HashAlgorithmName.SHA256)
                    .Equals(fingerprint, StringComparison.OrdinalIgnoreCase)
        };
        using var client = new HttpClient(handler)
        {
            BaseAddress = new Uri($"https://{address}:{ControlApiServer.Port}"),
            Timeout = TimeSpan.FromSeconds(10)
        };

        var deviceId = Guid.NewGuid().ToString("N");
        var key = RandomNumberGenerator.GetBytes(32);
        var pairBody = JsonSerializer.SerializeToUtf8Bytes(new
        {
            pairingToken,
            deviceId,
            deviceName = "Integration test phone",
            keyBase64 = Convert.ToBase64String(key)
        });
        using var pairResponse = await client.PostAsync(
            "/v1/pair/request",
            new ByteArrayContent(pairBody));
        Assert.AreEqual(HttpStatusCode.Accepted, pairResponse.StatusCode);

        using var pairDocument = JsonDocument.Parse(await pairResponse.Content.ReadAsByteArrayAsync());
        var approvalId = pairDocument.RootElement.GetProperty("approvalId").GetString();
        Assert.IsNotNull(approvalId);

        using var resultResponse = await client.GetAsync($"/v1/pair/result/{approvalId}");
        Assert.AreEqual(HttpStatusCode.OK, resultResponse.StatusCode);
        using var resultDocument = JsonDocument.Parse(await resultResponse.Content.ReadAsByteArrayAsync());
        Assert.AreEqual("approved", resultDocument.RootElement.GetProperty("state").GetString());

        var emptyBody = Array.Empty<byte>();
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var requestId = Guid.NewGuid().ToString("N");
        var signedRequest = RequestAuthenticator.Sign(
            deviceId,
            "POST",
            "/v1/status",
            timestamp,
            requestId,
            key,
            emptyBody);
        using var statusRequest = new HttpRequestMessage(HttpMethod.Post, "/v1/status")
        {
            Content = new ByteArrayContent(emptyBody)
        };
        statusRequest.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        statusRequest.Headers.Add("X-RPC-Device-Id", signedRequest.DeviceId);
        statusRequest.Headers.Add("X-RPC-Timestamp", signedRequest.UnixTimeSeconds.ToString());
        statusRequest.Headers.Add("X-RPC-Request-Id", signedRequest.RequestId);
        statusRequest.Headers.Add("X-RPC-Body-Sha256", signedRequest.BodySha256);
        statusRequest.Headers.Add("X-RPC-Signature", signedRequest.Signature);
        using var statusResponse = await client.SendAsync(statusRequest);
        Assert.AreEqual(HttpStatusCode.OK, statusResponse.StatusCode);
        using var statusDocument = JsonDocument.Parse(await statusResponse.Content.ReadAsByteArrayAsync());
        Assert.IsFalse(string.IsNullOrWhiteSpace(
            statusDocument.RootElement.GetProperty("computerName").GetString()));

        var activityRequestId = Guid.NewGuid().ToString("N");
        var activitySignature = RequestAuthenticator.Sign(
            deviceId,
            "POST",
            "/v1/activity",
            DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            activityRequestId,
            key,
            emptyBody);
        using var activityRequest = new HttpRequestMessage(HttpMethod.Post, "/v1/activity")
        {
            Content = new ByteArrayContent(emptyBody)
        };
        activityRequest.Headers.Add("X-RPC-Device-Id", activitySignature.DeviceId);
        activityRequest.Headers.Add("X-RPC-Timestamp", activitySignature.UnixTimeSeconds.ToString());
        activityRequest.Headers.Add("X-RPC-Request-Id", activitySignature.RequestId);
        activityRequest.Headers.Add("X-RPC-Body-Sha256", activitySignature.BodySha256);
        activityRequest.Headers.Add("X-RPC-Signature", activitySignature.Signature);
        using var activityResponse = await client.SendAsync(activityRequest);
        Assert.AreEqual(HttpStatusCode.OK, activityResponse.StatusCode);
        using var activityDocument = JsonDocument.Parse(await activityResponse.Content.ReadAsByteArrayAsync());
        Assert.IsTrue(activityDocument.RootElement.GetProperty("records").EnumerateArray()
            .Any(record => record.GetProperty("operation").GetString() == $"status:{deviceId}"));

        var commandId = Guid.NewGuid().ToString("N");
        var commandBody = JsonSerializer.SerializeToUtf8Bytes(new
        {
            action = "LOCK_PC",
            requestId = commandId,
            confirmed = false
        });
        using var commandRequest = CreateSignedPostRequest(deviceId, key, "/v1/commands", commandBody, commandId);
        using var commandResponse = await client.SendAsync(commandRequest);
        Assert.AreEqual(HttpStatusCode.Accepted, commandResponse.StatusCode);

        using var retryRequest = CreateSignedPostRequest(deviceId, key, "/v1/commands", commandBody, commandId);
        using var retryResponse = await client.SendAsync(retryRequest);
        Assert.AreEqual(HttpStatusCode.Accepted, retryResponse.StatusCode);
        Assert.AreEqual(1, actionExecutor.ExecutionCount);
        Assert.AreEqual(1, auditLog.ReadRecent(50)
            .Count(entry => entry.Operation == $"Lock:{deviceId}"));

        var changedCommandBody = JsonSerializer.SerializeToUtf8Bytes(new
        {
            action = "SHUTDOWN_PC",
            requestId = commandId,
            confirmed = true
        });
        using var changedCommandRequest = CreateSignedPostRequest(
            deviceId, key, "/v1/commands", changedCommandBody, commandId);
        using var changedCommandResponse = await client.SendAsync(changedCommandRequest);
        Assert.AreEqual(HttpStatusCode.Unauthorized, changedCommandResponse.StatusCode);
        Assert.AreEqual(1, actionExecutor.ExecutionCount);

        var invalidId = Guid.NewGuid().ToString("N");
        var invalidSignature = RequestAuthenticator.Sign(
            deviceId,
            "POST",
            "/v1/status",
            DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            invalidId,
            key,
            emptyBody);
        using var invalidRequest = new HttpRequestMessage(HttpMethod.Post, "/v1/status")
        {
            Content = new ByteArrayContent(emptyBody)
        };
        invalidRequest.Headers.Add("X-RPC-Device-Id", invalidSignature.DeviceId);
        invalidRequest.Headers.Add("X-RPC-Timestamp", invalidSignature.UnixTimeSeconds.ToString());
        invalidRequest.Headers.Add("X-RPC-Request-Id", invalidSignature.RequestId);
        invalidRequest.Headers.Add("X-RPC-Body-Sha256", invalidSignature.BodySha256);
        invalidRequest.Headers.Add("X-RPC-Signature", new string('0', 64));
        using var invalidResponse = await client.SendAsync(invalidRequest);
        Assert.AreEqual(HttpStatusCode.Unauthorized, invalidResponse.StatusCode);
        CryptographicOperations.ZeroMemory(key);
    }

    private static X509Certificate2 CreateCertificate(IPAddress address)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(
            "CN=RemotePcControl Integration Test",
            rsa,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        var alternativeNames = new SubjectAlternativeNameBuilder();
        alternativeNames.AddIpAddress(address);
        request.CertificateExtensions.Add(alternativeNames.Build());
        using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
        var pfx = generated.Export(X509ContentType.Pfx);
        try
        {
            return X509CertificateLoader.LoadPkcs12(
                pfx,
                null,
                X509KeyStorageFlags.UserKeySet);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(pfx);
        }
    }

    private static HttpRequestMessage CreateSignedPostRequest(
        string deviceId,
        byte[] key,
        string path,
        byte[] body,
        string requestId)
    {
        var signature = RequestAuthenticator.Sign(
            deviceId,
            "POST",
            path,
            DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            requestId,
            key,
            body);
        var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new ByteArrayContent(body)
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.Add("X-RPC-Device-Id", signature.DeviceId);
        request.Headers.Add("X-RPC-Timestamp", signature.UnixTimeSeconds.ToString());
        request.Headers.Add("X-RPC-Request-Id", signature.RequestId);
        request.Headers.Add("X-RPC-Body-Sha256", signature.BodySha256);
        request.Headers.Add("X-RPC-Signature", signature.Signature);
        return request;
    }

    private sealed class InMemoryDeviceStore : IDeviceStore
    {
        private IReadOnlyList<PairedDevice> _devices = [];
        public IReadOnlyList<PairedDevice> Load() => _devices;
        public void Save(IReadOnlyCollection<PairedDevice> devices) => _devices = devices.ToArray();
    }

    private sealed class InMemoryAuditLog : IAuditLog
    {
        private readonly List<AuditEntry> _entries = [];

        public void Record(string operation, string outcome) =>
            _entries.Add(new AuditEntry(DateTimeOffset.UtcNow, operation, outcome));

        public IReadOnlyList<AuditEntry> ReadRecent(int maximumEntries) =>
            _entries.TakeLast(maximumEntries).ToArray();
    }

    private sealed class InMemoryActionExecutor : IWindowsActionExecutor
    {
        public int ExecutionCount { get; private set; }

        public ActionResult Execute(LocalPowerAction action)
        {
            ExecutionCount++;
            return new ActionResult(true, $"{action} accepted for integration test.");
        }
    }
}
