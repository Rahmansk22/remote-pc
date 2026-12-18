namespace RemotePc.Agent.Services;

public sealed class CommandExecutionCache
{
    private static readonly TimeSpan Retention = TimeSpan.FromMinutes(4);
    private const int MaximumEntries = 4096;
    private readonly object _gate = new();
    private readonly Dictionary<(string DeviceId, string RequestId), CacheEntry> _entries = [];
    private readonly ICommandResultStore? _store;
    private bool _storeHealthy = true;

    public CommandExecutionCache()
        : this(store: null)
    {
    }

    public CommandExecutionCache(ICommandResultStore? store)
    {
        _store = store;
        if (store is null)
        {
            return;
        }

        try
        {
            var now = DateTimeOffset.UtcNow;
            foreach (var record in store.Load())
            {
                if (string.IsNullOrWhiteSpace(record.DeviceId) ||
                    string.IsNullOrWhiteSpace(record.RequestId) ||
                    record.DeviceId.Length > 64 ||
                    record.RequestId.Length > 64)
                {
                    continue;
                }

                DateTimeOffset expiresAt;
                try
                {
                    expiresAt = DateTimeOffset.FromUnixTimeSeconds(record.ExpiresAtUnixSeconds);
                }
                catch (ArgumentOutOfRangeException)
                {
                    continue;
                }

                if (expiresAt <= now)
                {
                    continue;
                }

                _entries[(record.DeviceId, record.RequestId)] =
                    new CacheEntry(record.Accepted, record.Message ?? string.Empty, expiresAt, record.Pending);
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException or InvalidDataException)
        {
            // Atomic writes should make this unlikely. Fail closed: never execute a
            // command when the durable idempotency state cannot be read.
            _entries.Clear();
            _storeHealthy = false;
        }
    }

    public bool TryExecute(
        string deviceId,
        string requestId,
        DateTimeOffset now,
        Func<ActionResult> execute,
        out ActionResult result,
        out bool wasExecuted)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestId);
        ArgumentNullException.ThrowIfNull(execute);

        lock (_gate)
        {
            PruneExpiredEntries(now);
            var key = (deviceId, requestId);
            if (_entries.TryGetValue(key, out var existing))
            {
                wasExecuted = false;
                result = existing.Pending
                    ? new ActionResult(
                        false,
                        "An identical command was already in progress when the agent stopped; it was not repeated.")
                    : existing.Result;
                return true;
            }

            if (_entries.Count >= MaximumEntries)
            {
                result = new ActionResult(false, "The command idempotency cache is full.");
                wasExecuted = false;
                return false;
            }

            if (!_storeHealthy)
            {
                result = new ActionResult(
                    false,
                    "The durable command history is unavailable; the command was not executed.");
                wasExecuted = false;
                return false;
            }

            var reserved = new CacheEntry(false, string.Empty, now + Retention, pending: true);
            _entries.Add(key, reserved);
            if (!PersistLocked())
            {
                _entries.Remove(key);
                result = new ActionResult(
                    false,
                    "The command could not be durably recorded; it was not executed.");
                wasExecuted = false;
                return false;
            }

            try
            {
                result = execute();
                reserved.Result = result;
                reserved.Pending = false;
                PersistLocked();
                wasExecuted = true;
                return true;
            }
            catch
            {
                _entries.Remove(key);
                PersistLocked();
                throw;
            }
        }
    }

    private void PruneExpiredEntries(DateTimeOffset now)
    {
        var removed = false;
        foreach (var entry in _entries.ToArray())
        {
            if (now > entry.Value.ExpiresAt)
            {
                _entries.Remove(entry.Key);
                removed = true;
            }
        }

        if (removed)
        {
            PersistLocked();
        }
    }

    private bool PersistLocked()
    {
        if (_store is null)
        {
            return true;
        }

        try
        {
            var records = _entries
                .Select(entry => new PersistedCommandResult(
                    entry.Key.DeviceId,
                    entry.Key.RequestId,
                    entry.Value.Result.Accepted,
                    entry.Value.Result.Message,
                    entry.Value.ExpiresAt.ToUnixTimeSeconds(),
                    entry.Value.Pending))
                .ToArray();
            _store.Save(records);
            return true;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            _storeHealthy = false;
            return false;
        }
    }

    private sealed class CacheEntry(
        bool accepted,
        string message,
        DateTimeOffset expiresAt,
        bool pending)
    {
        public ActionResult Result { get; set; } = new(accepted, message);
        public DateTimeOffset ExpiresAt { get; } = expiresAt;
        public bool Pending { get; set; } = pending;
    }
}
