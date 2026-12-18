using System.Security.Cryptography;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using RemotePc.Agent.Models;
using RemotePc.Agent.Services;

namespace RemotePc.Agent.Tests;

[TestClass]
public sealed class PairingManagerTests
{
    [TestMethod]
    public void TryCreateRequest_RequiresApprovalBeforeStoringDevice()
    {
        var store = new InMemoryDeviceStore();
        var manager = new PairingManager(store);
        var now = DateTimeOffset.UtcNow;
        var (token, _) = manager.BeginPairing(now);
        var request = NewRequest(token);
        PendingPairing? raisedApproval = null;
        manager.ApprovalRequested += pending => raisedApproval = pending;

        Assert.IsTrue(manager.TryCreateRequest(request, now, out var pending, out _));
        Assert.IsNotNull(pending);
        Assert.AreEqual(pending, raisedApproval);
        Assert.AreEqual(0, store.Load().Count);
        Assert.AreEqual(PairingDecision.Pending, manager.GetDecision(pending.ApprovalId, now));

        Assert.IsTrue(manager.Resolve(pending.ApprovalId, approve: true, now));
        Assert.AreEqual(PairingDecision.Approved, manager.GetDecision(pending.ApprovalId, now));
        Assert.AreEqual(request.DeviceId, store.Load().Single().DeviceId);
        Assert.IsFalse(manager.TryGetKey("not-paired", out _));
    }

    [TestMethod]
    public void TryCreateRequest_ConsumesTemporaryToken()
    {
        var manager = new PairingManager(new InMemoryDeviceStore());
        var now = DateTimeOffset.UtcNow;
        var (token, _) = manager.BeginPairing(now);

        Assert.IsTrue(manager.TryCreateRequest(NewRequest(token), now, out var first, out _));
        Assert.IsFalse(manager.TryCreateRequest(NewRequest(token), now, out _, out _));
        Assert.IsTrue(manager.Resolve(first!.ApprovalId, approve: false, now));
        Assert.AreEqual(PairingDecision.Rejected, manager.GetDecision(first.ApprovalId, now));
    }

    [TestMethod]
    public void TryCreateRequest_RejectsExpiredToken()
    {
        var manager = new PairingManager(new InMemoryDeviceStore());
        var now = DateTimeOffset.UtcNow;
        var (token, _) = manager.BeginPairing(now);

        Assert.IsFalse(manager.TryCreateRequest(NewRequest(token), now.AddMinutes(6), out _, out _));
    }

    [TestMethod]
    public void Resolve_DoesNotApproveExpiredRequest()
    {
        var manager = new PairingManager(new InMemoryDeviceStore());
        var now = DateTimeOffset.UtcNow;
        var (token, _) = manager.BeginPairing(now);
        Assert.IsTrue(manager.TryCreateRequest(NewRequest(token), now, out var pending, out _));

        Assert.IsFalse(manager.Resolve(pending!.ApprovalId, approve: true, now.AddMinutes(6)));
        Assert.AreEqual(PairingDecision.Expired, manager.GetDecision(pending.ApprovalId, now.AddMinutes(6)));
    }

    [TestMethod]
    public void Revoke_PreservesAuthorizationWhenPersistenceFails()
    {
        var store = new InMemoryDeviceStore();
        var manager = new PairingManager(store);
        var now = DateTimeOffset.UtcNow;
        var (token, _) = manager.BeginPairing(now);
        var request = NewRequest(token);
        Assert.IsTrue(manager.TryCreateRequest(request, now, out var pending, out _));
        Assert.IsTrue(manager.Resolve(pending!.ApprovalId, approve: true, now));
        store.ThrowOnSave = true;

        Assert.ThrowsException<IOException>(() => manager.Revoke(request.DeviceId));
        Assert.AreEqual(request.DeviceId, manager.GetDevices().Single().DeviceId);
        Assert.IsTrue(manager.TryGetKey(request.DeviceId, out var key));
        CryptographicOperations.ZeroMemory(key);
    }

    [TestMethod]
    public void RevokeAll_RemovesEveryAuthorizedDevice()
    {
        var store = new InMemoryDeviceStore();
        var manager = new PairingManager(store);
        var now = DateTimeOffset.UtcNow;

        for (var index = 0; index < 2; index++)
        {
            var (token, _) = manager.BeginPairing(now);
            Assert.IsTrue(manager.TryCreateRequest(NewRequest(token), now, out var pending, out _));
            Assert.IsTrue(manager.Resolve(pending!.ApprovalId, approve: true, now));
        }

        Assert.AreEqual(2, manager.GetDevices().Count);
        Assert.AreEqual(2, manager.RevokeAll());
        Assert.AreEqual(0, manager.GetDevices().Count);
        Assert.AreEqual(0, store.Load().Count);
        Assert.AreEqual(0, manager.RevokeAll());
    }

    private static PairingRequest NewRequest(string token) =>        new(token, Guid.NewGuid().ToString("N"), "Test Android", Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));

    private sealed class InMemoryDeviceStore : IDeviceStore
    {
        private IReadOnlyList<PairedDevice> _devices = [];
        public bool ThrowOnSave { get; set; }

        public IReadOnlyList<PairedDevice> Load() => _devices;

        public void Save(IReadOnlyCollection<PairedDevice> devices)
        {
            if (ThrowOnSave)
            {
                throw new IOException("Simulated storage failure.");
            }

            _devices = devices.ToArray();
        }
    }
}
