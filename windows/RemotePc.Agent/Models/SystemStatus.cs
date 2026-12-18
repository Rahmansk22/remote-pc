using RemotePc.Agent.Services;

namespace RemotePc.Agent.Models;

public sealed record SystemStatus(
    string ComputerName,
    string WindowsVersion,
    int? BatteryPercent,
    DateTimeOffset CapturedAt,
    IReadOnlyList<NetworkAdapterStatus> Networks,
    AgentCapabilitiesSnapshot? Capabilities = null);

public sealed record NetworkAdapterStatus(
    string Address,
    string MacAddress,
    string BroadcastAddress);
