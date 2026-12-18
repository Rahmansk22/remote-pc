namespace RemotePc.Agent.Security;

public sealed record AuthenticatedRequest(
    string DeviceId,
    string Method,
    string PathAndQuery,
    long UnixTimeSeconds,
    string RequestId,
    string BodySha256,
    string Signature);
