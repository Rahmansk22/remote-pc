namespace RemotePc.Agent.Models;

public sealed record PairedDevice(
    string DeviceId,
    string Name,
    string KeyBase64,
    DateTimeOffset PairedAt);
