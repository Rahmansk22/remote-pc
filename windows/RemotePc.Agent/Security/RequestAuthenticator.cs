using System.Security.Cryptography;
using System.Text;

namespace RemotePc.Agent.Security;

public enum RequestValidationFailure
{
    None,
    InvalidDevice,
    InvalidTimestamp,
    InvalidRequestId,
    InvalidBodyHash,
    InvalidSignature,
    Replay,
    RequestCapacityExceeded
}

public sealed class RequestAuthenticator
{
    private static readonly TimeSpan AllowedClockSkew = TimeSpan.FromMinutes(2);
    private const int MaximumTrackedRequests = 4096;
    private readonly object _requestGate = new();
    private readonly Dictionary<string, SeenRequest> _seenRequestIds = new(StringComparer.Ordinal);

    public bool TryValidate(
        AuthenticatedRequest request,
        ReadOnlySpan<byte> key,
        string expectedDeviceId,
        ReadOnlySpan<byte> body,
        DateTimeOffset now,
        out RequestValidationFailure failure) =>
        TryValidate(request, key, expectedDeviceId, body, now,
            allowIdenticalReplay: false, out _, out failure);

    public bool TryValidate(
        AuthenticatedRequest request,
        ReadOnlySpan<byte> key,
        string expectedDeviceId,
        ReadOnlySpan<byte> body,
        DateTimeOffset now,
        bool allowIdenticalReplay,
        out bool wasReplay,
        out RequestValidationFailure failure)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedDeviceId);
        wasReplay = false;
        failure = RequestValidationFailure.None;

        if (key.Length < 32)
        {
            failure = RequestValidationFailure.InvalidSignature;
            return false;
        }

        if (!string.Equals(request.DeviceId, expectedDeviceId, StringComparison.Ordinal))
        {
            failure = RequestValidationFailure.InvalidDevice;
            return false;
        }

        if (string.IsNullOrWhiteSpace(request.Method) || request.Method.Length > 16 ||
            string.IsNullOrWhiteSpace(request.PathAndQuery) || request.PathAndQuery.Length > 2048)
        {
            failure = RequestValidationFailure.InvalidSignature;
            return false;
        }

        DateTimeOffset timestamp;
        try
        {
            timestamp = DateTimeOffset.FromUnixTimeSeconds(request.UnixTimeSeconds);
        }
        catch (ArgumentOutOfRangeException)
        {
            failure = RequestValidationFailure.InvalidTimestamp;
            return false;
        }

        if (Math.Abs((now - timestamp).TotalSeconds) > AllowedClockSkew.TotalSeconds)
        {
            failure = RequestValidationFailure.InvalidTimestamp;
            return false;
        }

        if (!Guid.TryParseExact(request.RequestId, "N", out _))
        {
            failure = RequestValidationFailure.InvalidRequestId;
            return false;
        }

        if (request.BodySha256 is null || request.BodySha256.Length != 64)
        {
            failure = RequestValidationFailure.InvalidBodyHash;
            return false;
        }

        var actualBodyHash = Convert.ToHexString(SHA256.HashData(body));
        if (!CryptographicOperations.FixedTimeEquals(
                Encoding.ASCII.GetBytes(actualBodyHash),
                Encoding.ASCII.GetBytes(request.BodySha256.ToUpperInvariant())))
        {
            failure = RequestValidationFailure.InvalidBodyHash;
            return false;
        }

        var canonical = CreateCanonicalString(
            request.Method,
            request.PathAndQuery,
            request.UnixTimeSeconds,
            request.RequestId,
            actualBodyHash);
        var expectedSignature = HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(canonical));
        if (request.Signature is null || request.Signature.Length != 64)
        {
            failure = RequestValidationFailure.InvalidSignature;
            return false;
        }

        byte[] providedSignature;
        try
        {
            providedSignature = Convert.FromHexString(request.Signature);
        }
        catch (FormatException)
        {
            failure = RequestValidationFailure.InvalidSignature;
            return false;
        }

        if (providedSignature.Length != expectedSignature.Length ||
            !CryptographicOperations.FixedTimeEquals(providedSignature, expectedSignature))
        {
            failure = RequestValidationFailure.InvalidSignature;
            return false;
        }

        var replayKey = $"{request.DeviceId}:{request.RequestId}";
        var fingerprint = SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{request.Method.ToUpperInvariant()}\n{request.PathAndQuery}\n{actualBodyHash}"));
        lock (_requestGate)
        {
            PruneExpiredRequests(now);
            if (_seenRequestIds.TryGetValue(replayKey, out var existing))
            {
                var identical = CryptographicOperations.FixedTimeEquals(existing.Fingerprint, fingerprint);
                CryptographicOperations.ZeroMemory(fingerprint);
                if (allowIdenticalReplay && identical)
                {
                    wasReplay = true;
                    return true;
                }

                failure = RequestValidationFailure.Replay;
                return false;
            }

            if (_seenRequestIds.Count >= MaximumTrackedRequests)
            {
                CryptographicOperations.ZeroMemory(fingerprint);
                failure = RequestValidationFailure.RequestCapacityExceeded;
                return false;
            }

            _seenRequestIds.Add(replayKey, new SeenRequest(fingerprint, timestamp + AllowedClockSkew));
        }

        return true;
    }

    public static AuthenticatedRequest Sign(
        string deviceId,
        string method,
        string pathAndQuery,
        long unixTimeSeconds,
        string requestId,
        ReadOnlySpan<byte> key,
        ReadOnlySpan<byte> body)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(deviceId);
        ArgumentException.ThrowIfNullOrWhiteSpace(method);
        ArgumentException.ThrowIfNullOrWhiteSpace(pathAndQuery);
        if (key.Length < 32)
        {
            throw new ArgumentException("Request keys must contain at least 256 bits.", nameof(key));
        }

        if (!Guid.TryParseExact(requestId, "N", out _))
        {
            throw new ArgumentException("Request IDs must be 32-character GUIDs in N format.", nameof(requestId));
        }

        var bodyHash = Convert.ToHexString(SHA256.HashData(body));
        var canonical = CreateCanonicalString(method, pathAndQuery, unixTimeSeconds, requestId, bodyHash);
        var signature = Convert.ToHexString(HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(canonical)));
        return new AuthenticatedRequest(
            deviceId,
            method,
            pathAndQuery,
            unixTimeSeconds,
            requestId,
            bodyHash,
            signature);
    }

    private static string CreateCanonicalString(
        string method,
        string pathAndQuery,
        long unixTimeSeconds,
        string requestId,
        string bodyHash) =>
        $"{method.ToUpperInvariant()}\n{pathAndQuery}\n{unixTimeSeconds}\n{requestId}\n{bodyHash}";

    private void PruneExpiredRequests(DateTimeOffset now)
    {
        foreach (var request in _seenRequestIds.ToArray())
        {
            if (now > request.Value.ExpiresAt)
            {
                CryptographicOperations.ZeroMemory(request.Value.Fingerprint);
                _seenRequestIds.Remove(request.Key);
            }
        }
    }

    private sealed record SeenRequest(byte[] Fingerprint, DateTimeOffset ExpiresAt);
}
