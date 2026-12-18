using Microsoft.Win32;

namespace RemotePc.Agent.Services;

public sealed class StartupSettings
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "RemotePcControlAgent";
    private readonly string? _executablePath = Environment.ProcessPath;

    public bool CanConfigure => !string.IsNullOrWhiteSpace(_executablePath) &&
                                Path.GetFileName(_executablePath).Equals(
                                    "RemotePc.Agent.exe",
                                    StringComparison.OrdinalIgnoreCase) &&
                                IsPublishedOrInstalledDirectory(Path.GetDirectoryName(_executablePath));

    private static bool IsPublishedOrInstalledDirectory(string? directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath))
        {
            return false;
        }

        var name = new DirectoryInfo(directoryPath).Name;
        return string.Equals(name, "publish", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(name, "RemotePcControl", StringComparison.OrdinalIgnoreCase);
    }

    public bool IsEnabled()
    {
        if (!CanConfigure)
        {
            return false;
        }

        using var runKey = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
        var value = runKey?.GetValue(ValueName) as string;
        return string.Equals(value, BuildCommandLine(_executablePath!), StringComparison.OrdinalIgnoreCase);
    }

    public void SetEnabled(bool enabled)
    {
        if (!CanConfigure)
        {
            throw new InvalidOperationException("Publish the Windows agent before configuring startup.");
        }

        using var runKey = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true)
            ?? throw new InvalidOperationException("Unable to open the current-user startup registry key.");

        if (enabled)
        {
            runKey.SetValue(ValueName, BuildCommandLine(_executablePath!), RegistryValueKind.String);
        }
        else
        {
            runKey.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }

    public static string BuildCommandLine(string executablePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        return $"\"{executablePath}\" --minimized";
    }
}
