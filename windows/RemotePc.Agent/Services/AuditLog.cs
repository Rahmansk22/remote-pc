using System.Text;

namespace RemotePc.Agent.Services;

public interface IAuditLog
{
    void Record(string operation, string outcome);
    IReadOnlyList<AuditEntry> ReadRecent(int maximumEntries);
}

public sealed class AuditLog : IAuditLog
{
    private const int MaximumLogBytes = 1024 * 1024;
    private const int MaximumFieldLength = 256;
    private static readonly object SyncRoot = new();
    private readonly string _path;
    private string BackupPath => _path + ".1";

    public AuditLog(string? path = null)
    {
        _path = path ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RemotePcControl",
            "activity.log");
    }

    public void Record(string operation, string outcome)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        ArgumentException.ThrowIfNullOrWhiteSpace(outcome);

        var safeOperation = Sanitize(operation);
        var safeOutcome = Sanitize(outcome);
        var line = $"{DateTimeOffset.UtcNow:O}\t{safeOperation}\t{safeOutcome}{Environment.NewLine}";
        lock (SyncRoot)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            var bytes = Encoding.UTF8.GetByteCount(line);
            if (File.Exists(_path) && new FileInfo(_path).Length + bytes > MaximumLogBytes)
            {
                File.Move(_path, BackupPath, overwrite: true);
            }

            File.AppendAllText(_path, line, Encoding.UTF8);
        }
    }

    public IReadOnlyList<AuditEntry> ReadRecent(int maximumEntries)
    {
        if (maximumEntries is < 1 or > 100)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumEntries), "The history limit must be between 1 and 100.");
        }

        lock (SyncRoot)
        {
            var paths = new[] { BackupPath, _path };
            var lines = new Queue<string>(maximumEntries);
            foreach (var path in paths)
            {
                if (!File.Exists(path))
                {
                    continue;
                }

                foreach (var line in File.ReadLines(path))
                {
                    if (lines.Count == maximumEntries)
                    {
                        lines.Dequeue();
                    }

                    lines.Enqueue(line);
                }
            }

            return lines.Select(ParseEntry).Where(entry => entry is not null).Cast<AuditEntry>().ToArray();
        }
    }

    private static AuditEntry? ParseEntry(string line)
    {
        var fields = line.TrimStart('\uFEFF').Split('\t', 3);
        if (fields.Length != 3 ||
            !DateTimeOffset.TryParse(fields[0], System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var timestamp))
        {
            return null;
        }

        return new AuditEntry(timestamp, fields[1], fields[2]);
    }

    private static string Sanitize(string value) =>
        value.Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ')[..Math.Min(value.Length, MaximumFieldLength)];
}

public sealed record AuditEntry(DateTimeOffset Timestamp, string Operation, string Outcome);
