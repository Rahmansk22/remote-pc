using System.Security.Cryptography;
using System.Text.Json;

namespace RemotePc.Agent.Services;

public sealed record PersistedCommandResult(
    string DeviceId,
    string RequestId,
    bool Accepted,
    string Message,
    long ExpiresAtUnixSeconds,
    bool Pending);

public interface ICommandResultStore
{
    IReadOnlyList<PersistedCommandResult> Load();
    void Save(IReadOnlyCollection<PersistedCommandResult> results);
}

/// <summary>
/// Persists command idempotency records with current-user DPAPI protection so an
/// identical retry cannot re-run a power action after the agent restarts.
/// </summary>
public sealed class ProtectedCommandResultStore : ICommandResultStore
{
    private static readonly byte[] Entropy = "RemotePcControl.CommandResults.v1"u8.ToArray();
    private readonly string _path;

    public ProtectedCommandResultStore()
        : this(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RemotePcControl",
            "command-results.dpapi"))
    {
    }

    public ProtectedCommandResultStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = path;
    }

    public IReadOnlyList<PersistedCommandResult> Load()
    {
        if (!File.Exists(_path))
        {
            return [];
        }

        var protectedBytes = File.ReadAllBytes(_path);
        var plainBytes = ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.CurrentUser);
        try
        {
            return JsonSerializer.Deserialize<List<PersistedCommandResult>>(plainBytes) ?? [];
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("Saved command idempotency records are invalid.", exception);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plainBytes);
            CryptographicOperations.ZeroMemory(protectedBytes);
        }
    }

    public void Save(IReadOnlyCollection<PersistedCommandResult> results)
    {
        var directory = Path.GetDirectoryName(_path)!;
        Directory.CreateDirectory(directory);

        var plainBytes = JsonSerializer.SerializeToUtf8Bytes(results);
        byte[] protectedBytes;
        try
        {
            protectedBytes = ProtectedData.Protect(plainBytes, Entropy, DataProtectionScope.CurrentUser);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plainBytes);
        }

        var temporaryPath = $"{_path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(temporaryPath, protectedBytes);
            File.Move(temporaryPath, _path, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(protectedBytes);
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }
}
