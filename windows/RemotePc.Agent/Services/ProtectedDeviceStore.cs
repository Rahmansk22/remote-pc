using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RemotePc.Agent.Models;

namespace RemotePc.Agent.Services;

public interface IDeviceStore
{
    IReadOnlyList<PairedDevice> Load();
    void Save(IReadOnlyCollection<PairedDevice> devices);
}

public sealed class ProtectedDeviceStore : IDeviceStore
{
    private static readonly byte[] Entropy = "RemotePcControl.DeviceStore.v1"u8.ToArray();
    private readonly string _path = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "RemotePcControl",
        "devices.dpapi");

    public IReadOnlyList<PairedDevice> Load()
    {
        if (!File.Exists(_path))
        {
            return [];
        }

        var protectedBytes = File.ReadAllBytes(_path);
        var plainBytes = ProtectedData.Unprotect(protectedBytes, Entropy, DataProtectionScope.CurrentUser);
        try
        {
            return JsonSerializer.Deserialize<List<PairedDevice>>(plainBytes) ?? [];
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plainBytes);
        }
    }

    public void Save(IReadOnlyCollection<PairedDevice> devices)
    {
        var directory = Path.GetDirectoryName(_path)!;
        Directory.CreateDirectory(directory);

        var plainBytes = JsonSerializer.SerializeToUtf8Bytes(devices);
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
