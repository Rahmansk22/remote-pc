using Microsoft.VisualStudio.TestTools.UnitTesting;
using RemotePc.Agent.Services;

namespace RemotePc.Agent.Tests;

[TestClass]
public sealed class AuditLogTests
{
    [TestMethod]
    public void ReadRecentReturnsNewestEntriesAndSanitizesFields()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"remote-pc-audit-{Guid.NewGuid():N}");
        var log = new AuditLog(Path.Combine(directory, "activity.log"));
        try
        {
            log.Record("first", "completed");
            log.Record("LOCK\tPC", "accepted");
            log.Record("restart", "cancelled");

            var entries = log.ReadRecent(2);

            Assert.AreEqual(2, entries.Count);
            Assert.AreEqual("LOCK PC", entries[0].Operation);
            Assert.AreEqual("accepted", entries[0].Outcome);
            Assert.AreEqual("restart", entries[1].Operation);
            Assert.AreEqual("cancelled", entries[1].Outcome);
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
    public void ReadRecentRejectsUnboundedLimits()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"remote-pc-audit-{Guid.NewGuid():N}");
        var log = new AuditLog(Path.Combine(directory, "activity.log"));

        Assert.ThrowsException<ArgumentOutOfRangeException>(() => log.ReadRecent(101));
    }
}
