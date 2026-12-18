using Microsoft.VisualStudio.TestTools.UnitTesting;
using RemotePc.Agent.Services;

namespace RemotePc.Agent.Tests;

[TestClass]
public sealed class CommandExecutionCacheTests
{
    [TestMethod]
    public void TryExecuteRunsSameDeviceRequestOnlyOnce()
    {
        var cache = new CommandExecutionCache();
        var now = DateTimeOffset.UtcNow;
        var executions = 0;
        ActionResult Execute()
        {
            Interlocked.Increment(ref executions);
            return new ActionResult(true, "accepted");
        }

        Assert.IsTrue(cache.TryExecute("device", "request", now, Execute, out var first, out var firstExecuted));
        Assert.IsTrue(firstExecuted);
        Assert.IsTrue(cache.TryExecute("device", "request", now, Execute, out var retry, out var retryExecuted));

        Assert.AreEqual(1, executions);
        Assert.IsFalse(retryExecuted);
        Assert.AreEqual(first, retry);
    }

    [TestMethod]
    public void TryExecuteIsSafeForConcurrentRetries()
    {
        var cache = new CommandExecutionCache();
        var now = DateTimeOffset.UtcNow;
        var executions = 0;
        var initialExecutions = 0;

        Parallel.For(0, 20, iteration =>
        {
            if (cache.TryExecute(
                    "device",
                    "request",
                    now,
                    () =>
                    {
                        Interlocked.Increment(ref executions);
                        return new ActionResult(true, "accepted");
                    },
                    out _,
                    out var wasExecuted) && wasExecuted)
            {
                Interlocked.Increment(ref initialExecutions);
            }
        });

        Assert.AreEqual(1, executions);
        Assert.AreEqual(1, initialExecutions);
    }

    [TestMethod]
    public void TryExecuteDoesNotRepeatCommandAfterCacheIsRecreated()
    {
        var store = new InMemoryCommandResultStore();
        var now = DateTimeOffset.UtcNow;
        var executions = 0;

        var cache = new CommandExecutionCache(store);
        Assert.IsTrue(cache.TryExecute(
            "device",
            "request",
            now,
            () =>
            {
                executions++;
                return new ActionResult(true, "accepted");
            },
            out var first,
            out var firstExecuted));
        Assert.IsTrue(firstExecuted);

        var recreated = new CommandExecutionCache(store);
        Assert.IsTrue(recreated.TryExecute(
            "device",
            "request",
            now.AddSeconds(10),
            () =>
            {
                executions++;
                return new ActionResult(true, "accepted again");
            },
            out var retry,
            out var retryExecuted));

        Assert.AreEqual(1, executions);
        Assert.IsFalse(retryExecuted);
        Assert.AreEqual(first, retry);
    }

    [TestMethod]
    public void TryExecuteDoesNotRepeatInterruptedCommandAfterRestart()
    {
        var now = DateTimeOffset.UtcNow;
        var store = new InMemoryCommandResultStore
        {
            Results =
            [
                new PersistedCommandResult(
                    "device",
                    "request",
                    Accepted: true,
                    Message: "accepted",
                    ExpiresAtUnixSeconds: now.AddMinutes(2).ToUnixTimeSeconds(),
                    Pending: true)
            ]
        };
        var cache = new CommandExecutionCache(store);
        var executed = false;

        Assert.IsTrue(cache.TryExecute(
            "device",
            "request",
            now,
            () =>
            {
                executed = true;
                return new ActionResult(true, "accepted");
            },
            out var result,
            out var wasExecuted));

        Assert.IsFalse(executed);
        Assert.IsFalse(wasExecuted);
        Assert.IsFalse(result.Accepted);
    }

    [TestMethod]
    public void TryExecuteIgnoresExpiredDurableEntry()
    {
        var now = DateTimeOffset.UtcNow;
        var store = new InMemoryCommandResultStore
        {
            Results =
            [
                new PersistedCommandResult(
                    "device",
                    "request",
                    Accepted: true,
                    Message: "old",
                    ExpiresAtUnixSeconds: now.AddMinutes(-1).ToUnixTimeSeconds(),
                    Pending: false)
            ]
        };
        var cache = new CommandExecutionCache(store);

        Assert.IsTrue(cache.TryExecute(
            "device",
            "request",
            now,
            () => new ActionResult(true, "fresh"),
            out var result,
            out var wasExecuted));

        Assert.IsTrue(wasExecuted);
        Assert.AreEqual("fresh", result.Message);
    }

    [TestMethod]
    public void TryExecuteFailsClosedWhenDurableStateCannotBeRead()
    {
        var cache = new CommandExecutionCache(new UnreadableCommandResultStore());
        var executed = false;

        Assert.IsFalse(cache.TryExecute(
            "device",
            "request",
            DateTimeOffset.UtcNow,
            () =>
            {
                executed = true;
                return new ActionResult(true, "accepted");
            },
            out var result,
            out var wasExecuted));

        Assert.IsFalse(executed);
        Assert.IsFalse(wasExecuted);
        Assert.IsFalse(result.Accepted);
    }

    [TestMethod]
    public void TryExecuteFailsClosedWhenDurableStateCannotBeWritten()
    {
        var cache = new CommandExecutionCache(new UnwritableCommandResultStore());
        var executed = false;

        Assert.IsFalse(cache.TryExecute(
            "device",
            "request",
            DateTimeOffset.UtcNow,
            () =>
            {
                executed = true;
                return new ActionResult(true, "accepted");
            },
            out var result,
            out var wasExecuted));

        Assert.IsFalse(executed);
        Assert.IsFalse(wasExecuted);
        Assert.IsFalse(result.Accepted);
    }

    private sealed class InMemoryCommandResultStore : ICommandResultStore
    {
        public IReadOnlyList<PersistedCommandResult> Results { get; set; } = [];

        public IReadOnlyList<PersistedCommandResult> Load() => Results.ToArray();

        public void Save(IReadOnlyCollection<PersistedCommandResult> results) =>
            Results = results.ToArray();
    }

    private sealed class UnreadableCommandResultStore : ICommandResultStore
    {
        public IReadOnlyList<PersistedCommandResult> Load() =>
            throw new InvalidDataException("The durable command history is corrupt.");

        public void Save(IReadOnlyCollection<PersistedCommandResult> results) =>
            throw new InvalidOperationException("The durable command history is unwritable.");
    }

    private sealed class UnwritableCommandResultStore : ICommandResultStore
    {
        public IReadOnlyList<PersistedCommandResult> Load() => [];

        public void Save(IReadOnlyCollection<PersistedCommandResult> results) =>
            throw new IOException("The durable command history is unwritable.");
    }
}
