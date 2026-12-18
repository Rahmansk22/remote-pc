using System.Security.Cryptography;
using System.Text;
using RemotePc.Agent.Models;

namespace RemotePc.Agent.Services;

public enum PairingDecision
{
    Pending,
    Approved,
    Rejected,
    Expired
}

public sealed class PairingManager
{
    private static readonly TimeSpan PairingLifetime = TimeSpan.FromMinutes(5);
    private readonly object _gate = new();
    private readonly IDeviceStore _store;
    private readonly Dictionary<string, PairedDevice> _devices;
    private readonly Dictionary<string, PairingState> _requests = new(StringComparer.Ordinal);
    private string? _pairingToken;
    private DateTimeOffset _pairingExpiresAt;
    private bool _pairingTokenConsumed;

    public PairingManager(IDeviceStore store)
    {
        _store = store;
        _devices = store.Load().ToDictionary(device => device.DeviceId, StringComparer.Ordinal);
    }

    public event Action<PendingPairing>? ApprovalRequested;

    public IReadOnlyList<PairedDevice> GetDevices()
    {
        lock (_gate)
        {
            return _devices.Values.OrderBy(device => device.PairedAt).ToArray();
        }
    }

    public void Revoke(string deviceId)
    {
        lock (_gate)
        {
            if (!_devices.TryGetValue(deviceId, out _))
            {
                return;
            }

            var remainingDevices = _devices.Values
                .Where(device => !string.Equals(device.DeviceId, deviceId, StringComparison.Ordinal))
                .ToArray();
            _store.Save(remainingDevices);
            _devices.Remove(deviceId);
        }
    }

    public int RevokeAll()
    {
        lock (_gate)
        {
            var count = _devices.Count;
            if (count == 0)
            {
                return 0;
            }

            _store.Save([]);
            _devices.Clear();
            return count;
        }
    }

    public (string Token, DateTimeOffset ExpiresAt) BeginPairing(DateTimeOffset now)
    {
        lock (_gate)
        {
            _pairingToken = Base64Url(RandomNumberGenerator.GetBytes(32));
            _pairingExpiresAt = now.Add(PairingLifetime);
            _pairingTokenConsumed = false;
            _requests.Clear();
            return (_pairingToken, _pairingExpiresAt);
        }
    }

    public void StopPairing()
    {
        lock (_gate)
        {
            _pairingToken = null;
            _pairingTokenConsumed = true;
            _requests.Clear();
        }
    }

    public bool TryCreateRequest(
        PairingRequest request,
        DateTimeOffset now,
        out PendingPairing? pending,
        out string error)
    {
        pending = null;
        error = "Pairing request is invalid or expired.";
        if (request.PairingToken is null || request.DeviceId is null || request.DeviceName is null ||
            request.KeyBase64 is null ||
            !Guid.TryParseExact(request.DeviceId, "N", out _) ||
            request.DeviceName.Length is < 1 or > 64 ||
            request.DeviceName.Any(char.IsControl))
        {
            return false;
        }

        byte[] key;
        try
        {
            key = Convert.FromBase64String(request.KeyBase64);
        }
        catch (FormatException)
        {
            return false;
        }

        if (key.Length != 32)
        {
            CryptographicOperations.ZeroMemory(key);
            return false;
        }

        var newApprovalId = Base64Url(RandomNumberGenerator.GetBytes(32));
        var approval = new PendingPairing(newApprovalId, request.DeviceId, request.DeviceName, now.Add(PairingLifetime));
        lock (_gate)
        {
            if (_pairingToken is null || _pairingTokenConsumed || now >= _pairingExpiresAt ||
                !FixedTokenEquals(request.PairingToken, _pairingToken))
            {
                CryptographicOperations.ZeroMemory(key);
                return false;
            }

            if (_devices.ContainsKey(request.DeviceId))
            {
                error = "This device is already paired.";
                CryptographicOperations.ZeroMemory(key);
                return false;
            }

            _pairingTokenConsumed = true;
            _requests.Add(newApprovalId, new PairingState(approval, Convert.ToBase64String(key)));
        }

        CryptographicOperations.ZeroMemory(key);
        pending = approval;
        ApprovalRequested?.Invoke(approval);
        return true;
    }

    public PairingDecision GetDecision(string approvalId, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (!_requests.TryGetValue(approvalId, out var state))
            {
                return PairingDecision.Expired;
            }

            if (state.Decision == PairingDecision.Pending && now >= state.Request.ExpiresAt)
            {
                state.Decision = PairingDecision.Expired;
            }

            return state.Decision;
        }
    }

    public bool Resolve(string approvalId, bool approve, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (!_requests.TryGetValue(approvalId, out var state) ||
                state.Decision != PairingDecision.Pending || now >= state.Request.ExpiresAt)
            {
                return false;
            }

            if (approve)
            {
                var device = new PairedDevice(
                    state.Request.DeviceId,
                    state.Request.DeviceName,
                    state.KeyBase64,
                    now);
                _store.Save(_devices.Values.Append(device).ToArray());
                _devices.Add(device.DeviceId, device);
                state.Decision = PairingDecision.Approved;
            }
            else
            {
                state.Decision = PairingDecision.Rejected;
            }

            return true;
        }
    }

    public bool TryGetKey(string deviceId, out byte[] key)
    {
        lock (_gate)
        {
            if (_devices.TryGetValue(deviceId, out var device))
            {
                key = Convert.FromBase64String(device.KeyBase64);
                return true;
            }
        }

        key = [];
        return false;
    }

    private static bool FixedTokenEquals(string candidate, string expected)
    {
        if (candidate.Length != expected.Length)
        {
            return false;
        }

        return CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(candidate),
            Encoding.ASCII.GetBytes(expected));
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private sealed class PairingState(PendingPairing request, string keyBase64)
    {
        public PendingPairing Request { get; } = request;
        public string KeyBase64 { get; } = keyBase64;
        public PairingDecision Decision { get; set; }
    }
}
