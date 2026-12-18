namespace RemotePc.Agent.Models;

public sealed record PairingRequest(
    string PairingToken,
    string DeviceId,
    string DeviceName,
    string KeyBase64);

public sealed record PendingPairing(
    string ApprovalId,
    string DeviceId,
    string DeviceName,
    DateTimeOffset ExpiresAt);
