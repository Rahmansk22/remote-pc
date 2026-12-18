namespace RemotePc.Agent.Models;

public sealed record PairingPayload(
    int Version,
    string ComputerName,
    string Host,
    int Port,
    string CertificateSha256,
    string PairingToken,
    long ExpiresAtUnixSeconds,
    string? ComputerId = null,
    string? RelayUrl = null);
