using System.Net;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using RemotePc.Agent.Services;

namespace RemotePc.Agent.Tests;

[TestClass]
public sealed class ServerCertificateStoreTests
{
    [TestMethod]
    public void LoadOrCreate_PersistsDpapiProtectedCertificateWithUsablePrivateKey()
    {
        var directory = Path.Combine(Path.GetTempPath(), "RemotePcControl.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "server-certificate.pfx.dpapi");

        try
        {
            using var created = new ServerCertificateStore(path).LoadOrCreate([IPAddress.Loopback]);
            Assert.IsTrue(created.HasPrivateKey);
            Assert.IsTrue(created.MatchesHostname(IPAddress.Loopback.ToString()));

            var fingerprint = ServerCertificateStore.GetSha256Fingerprint(created);
            using var reloaded = new ServerCertificateStore(path).LoadOrCreate([IPAddress.Loopback]);
            Assert.IsTrue(reloaded.HasPrivateKey);
            Assert.AreEqual(fingerprint, ServerCertificateStore.GetSha256Fingerprint(reloaded));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [TestMethod]
    public void Rotate_ReplacesThePinnedIdentityWithAUsableCertificate()
    {
        var directory = Path.Combine(Path.GetTempPath(), "RemotePcControl.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "server-certificate.pfx.dpapi");

        try
        {
            var store = new ServerCertificateStore(path);
            using var original = store.LoadOrCreate([IPAddress.Loopback]);
            var originalFingerprint = ServerCertificateStore.GetSha256Fingerprint(original);

            using var rotated = store.Rotate([IPAddress.Loopback]);
            Assert.IsTrue(rotated.HasPrivateKey);
            Assert.IsTrue(rotated.MatchesHostname(IPAddress.Loopback.ToString()));
            Assert.AreNotEqual(originalFingerprint, ServerCertificateStore.GetSha256Fingerprint(rotated));

            using var reloaded = store.LoadOrCreate([IPAddress.Loopback]);
            Assert.AreEqual(
                ServerCertificateStore.GetSha256Fingerprint(rotated),
                ServerCertificateStore.GetSha256Fingerprint(reloaded));
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }
}
