using System.Text.Json;

namespace RemotePc.Agent.Services;

public enum RemoteCapability
{
    Input,
    Media,
    Files,
    Screen,
    AppsAndProcesses,
    Terminal
}

public sealed record AgentCapabilitiesSnapshot(
    bool Input,
    bool Media,
    bool Files,
    bool Screen,
    bool AppsAndProcesses,
    bool Terminal);

public sealed class AgentCapabilitySettings
{
    private readonly string _settingsPath;
    private readonly object _gate = new();
    private AgentCapabilitiesSnapshot _snapshot;

    public AgentCapabilitySettings(string? settingsPath = null)
    {
        _settingsPath = settingsPath ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "RemotePc.Agent",
            "capabilities.json");
        _snapshot = LoadFromDisk();
    }

    public AgentCapabilitiesSnapshot GetSnapshot()
    {
        lock (_gate)
        {
            return _snapshot;
        }
    }

    public bool IsEnabled(RemoteCapability capability)
    {
        lock (_gate)
        {
            return capability switch
            {
                RemoteCapability.Input => _snapshot.Input,
                RemoteCapability.Media => _snapshot.Media,
                RemoteCapability.Files => _snapshot.Files,
                RemoteCapability.Screen => _snapshot.Screen,
                RemoteCapability.AppsAndProcesses => _snapshot.AppsAndProcesses,
                RemoteCapability.Terminal => _snapshot.Terminal,
                _ => false
            };
        }
    }

    public void SetEnabled(RemoteCapability capability, bool enabled)
    {
        lock (_gate)
        {
            _snapshot = capability switch
            {
                RemoteCapability.Input => _snapshot with { Input = enabled },
                RemoteCapability.Media => _snapshot with { Media = enabled },
                RemoteCapability.Files => _snapshot with { Files = enabled },
                RemoteCapability.Screen => _snapshot with { Screen = enabled },
                RemoteCapability.AppsAndProcesses => _snapshot with { AppsAndProcesses = enabled },
                RemoteCapability.Terminal => _snapshot with { Terminal = enabled },
                _ => _snapshot
            };
            SaveToDisk(_snapshot);
        }
    }

    public void SetAll(AgentCapabilitiesSnapshot snapshot)
    {
        lock (_gate)
        {
            _snapshot = snapshot;
            SaveToDisk(_snapshot);
        }
    }

    private AgentCapabilitiesSnapshot LoadFromDisk()
    {
        try
        {
            if (!File.Exists(_settingsPath))
            {
                return new AgentCapabilitiesSnapshot(false, false, false, false, false, false);
            }

            var json = File.ReadAllText(_settingsPath);
            return JsonSerializer.Deserialize<AgentCapabilitiesSnapshot>(
                    json,
                    new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                ?? new AgentCapabilitiesSnapshot(false, false, false, false, false, false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new AgentCapabilitiesSnapshot(false, false, false, false, false, false);
        }
    }

    private void SaveToDisk(AgentCapabilitiesSnapshot snapshot)
    {
        var directory = Path.GetDirectoryName(_settingsPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var json = JsonSerializer.Serialize(snapshot, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(_settingsPath, json);
    }
}
