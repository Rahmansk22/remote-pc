using System.Net;
using System.Net.Sockets;
using System.Text;

namespace RemotePc.Agent.Services;

/// <summary>
/// Advertises the local control endpoint over multicast DNS so a phone on the
/// same trusted network can find the laptop again after its private IPv4
/// address changes. Discovery is advisory: pairing and request authentication
/// remain mandatory, and the advertised certificate fingerprint lets a phone
/// match a saved computer without trusting a spoofed service name.
/// </summary>
public sealed class MdnsAdvertisement : IAsyncDisposable
{
    private const string ServiceType = "_remotepc._tcp.local";
    private const string ServiceTypeEnumeration = "_services._dns-sd._udp.local";
    private const ushort TypeA = 1;
    private const ushort TypePtr = 12;
    private const ushort TypeTxt = 16;
    private const ushort TypeSrv = 33;
    private const ushort TypeAny = 255;
    private const ushort ClassIn = 1;
    private const ushort CacheFlush = 0x8000;
    private static readonly IPAddress MulticastAddress = IPAddress.Parse("224.0.0.251");
    private static readonly TimeSpan AnnouncementInterval = TimeSpan.FromSeconds(60);
    private readonly IPAddress _address;
    private readonly int _port;
    private readonly string _certificateSha256;
    private readonly string _instanceName;
    private readonly string _hostName;
    private readonly string _computerName;
    private UdpClient? _client;
    private CancellationTokenSource? _cancellation;
    private Task? _receiveTask;
    private Task? _announcementTask;

    public MdnsAdvertisement(IPAddress address, string computerName, int port, string certificateSha256)
    {
        ArgumentNullException.ThrowIfNull(address);
        ArgumentException.ThrowIfNullOrWhiteSpace(computerName);
        ArgumentException.ThrowIfNullOrWhiteSpace(certificateSha256);
        _address = address;
        _port = port;
        _computerName = computerName;
        _certificateSha256 = certificateSha256.ToUpperInvariant();

        var label = SanitizeLabel(computerName);
        var suffix = certificateSha256[..6].ToLowerInvariant();
        _instanceName = $"{label}-{suffix}.{ServiceType}";
        _hostName = $"{label}.local";
    }

    public string InstanceName => _instanceName;

    public Task StartAsync()
    {
        if (_client is not null)
        {
            throw new InvalidOperationException("The mDNS advertisement is already running.");
        }

        var client = new UdpClient(AddressFamily.InterNetwork)
        {
            MulticastLoopback = false
        };
        try
        {
            client.Client.ExclusiveAddressUse = false;
            client.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            client.Client.Bind(new IPEndPoint(IPAddress.Any, 5353));
            client.JoinMulticastGroup(MulticastAddress, _address);
            client.Client.SetSocketOption(
                SocketOptionLevel.IP,
                SocketOptionName.MulticastInterface,
                _address.GetAddressBytes());
        }
        catch
        {
            client.Dispose();
            throw;
        }

        _client = client;
        _cancellation = new CancellationTokenSource();
        var token = _cancellation.Token;
        _receiveTask = Task.Run(() => ReceiveLoopAsync(client, token), token);
        _announcementTask = Task.Run(() => AnnounceLoopAsync(client, token), token);
        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        var cancellation = Interlocked.Exchange(ref _cancellation, null);
        cancellation?.Cancel();
        var client = Interlocked.Exchange(ref _client, null);
        client?.Dispose();

        foreach (var task in new[] { _receiveTask, _announcementTask })
        {
            if (task is null)
            {
                continue;
            }

            try
            {
                await task.ConfigureAwait(false);
            }
            catch (Exception exception) when (
                exception is OperationCanceledException or SocketException or ObjectDisposedException)
            {
            }
        }

        cancellation?.Dispose();
        _receiveTask = null;
        _announcementTask = null;
    }

    private async Task AnnounceLoopAsync(UdpClient client, CancellationToken token)
    {
        await SendAnnouncementAsync(client, token).ConfigureAwait(false);
        while (!token.IsCancellationRequested)
        {
            await Task.Delay(AnnouncementInterval, token).ConfigureAwait(false);
            await SendAnnouncementAsync(client, token).ConfigureAwait(false);
        }
    }

    private async Task ReceiveLoopAsync(UdpClient client, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            UdpReceiveResult result;
            try
            {
                result = await client.ReceiveAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (SocketException) when (token.IsCancellationRequested)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            try
            {
                if (IsMatchingQuery(result.Buffer))
                {
                    // Spread responses slightly so several agents do not answer in lockstep.
                    await Task.Delay(Random.Shared.Next(20, 120), token).ConfigureAwait(false);
                    var response = BuildResponse();
                    await client.SendAsync(response.AsMemory(), new IPEndPoint(MulticastAddress, 5353), token)
                        .ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (SocketException) when (token.IsCancellationRequested)
            {
                return;
            }
        }
    }

    private async Task SendAnnouncementAsync(UdpClient client, CancellationToken token)
    {
        var response = BuildResponse();
        try
        {
            await client.SendAsync(response.AsMemory(), new IPEndPoint(MulticastAddress, 5353), token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (SocketException) when (token.IsCancellationRequested)
        {
        }
    }

    internal byte[] BuildResponse()
    {
        using var stream = new MemoryStream();
        WriteUInt16(stream, 0);
        WriteUInt16(stream, 0x8400);
        WriteUInt16(stream, 0);
        WriteUInt16(stream, 5);
        WriteUInt16(stream, 0);
        WriteUInt16(stream, 0);

        WriteServiceEnumerationRecord(stream);
        WritePtrRecord(stream);
        WriteSrvRecord(stream);
        WriteTxtRecord(stream);
        WriteARecord(stream);
        return stream.ToArray();
    }

    private void WriteServiceEnumerationRecord(Stream stream)
    {
        using var data = new MemoryStream();
        WriteName(data, ServiceType);
        WriteRecord(stream, ServiceTypeEnumeration, TypePtr, ClassIn, 120, data.ToArray());
    }

    private void WritePtrRecord(Stream stream)
    {
        using var data = new MemoryStream();
        WriteName(data, _instanceName);
        WriteRecord(stream, ServiceType, TypePtr, ClassIn, 120, data.ToArray());
    }

    private void WriteSrvRecord(Stream stream)
    {
        using var data = new MemoryStream();
        WriteUInt16(data, 0);
        WriteUInt16(data, 0);
        WriteUInt16(data, (ushort)_port);
        WriteName(data, _hostName);
        WriteRecord(stream, _instanceName, TypeSrv, (ushort)(ClassIn | CacheFlush), 120, data.ToArray());
    }

    private void WriteTxtRecord(Stream stream)
    {
        using var data = new MemoryStream();
        WriteTxtString(data, $"cert={_certificateSha256}");
        WriteTxtString(data, $"name={_computerName}");
        WriteTxtString(data, "v=1");
        WriteRecord(stream, _instanceName, TypeTxt, (ushort)(ClassIn | CacheFlush), 120, data.ToArray());
    }

    private void WriteARecord(Stream stream)
    {
        WriteRecord(
            stream,
            _hostName,
            TypeA,
            (ushort)(ClassIn | CacheFlush),
            120,
            _address.GetAddressBytes());
    }

    internal bool IsMatchingQuery(ReadOnlySpan<byte> packet)
    {
        if (packet.Length < 12)
        {
            return false;
        }

        var flags = (ushort)((packet[2] << 8) | packet[3]);
        var questionCount = (packet[4] << 8) | packet[5];
        if ((flags & 0x8000) != 0 || questionCount == 0)
        {
            return false;
        }

        var offset = 12;
        for (var question = 0; question < questionCount; question++)
        {
            var name = ReadName(packet, ref offset);
            if (name is null || offset + 4 > packet.Length)
            {
                return false;
            }

            var type = (ushort)((packet[offset] << 8) | packet[offset + 1]);
            offset += 4;
            if (type != TypeAny && type is not (TypeA or TypePtr or TypeTxt or TypeSrv))
            {
                continue;
            }

            if (name.Equals(ServiceType, StringComparison.OrdinalIgnoreCase) ||
                name.Equals(_instanceName, StringComparison.OrdinalIgnoreCase) ||
                name.Equals(_hostName, StringComparison.OrdinalIgnoreCase) ||
                name.Equals(ServiceTypeEnumeration, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string? ReadName(ReadOnlySpan<byte> packet, ref int offset)
    {
        var builder = new StringBuilder();
        var position = offset;
        var jumped = false;
        var hops = 0;
        while (position < packet.Length)
        {
            var length = packet[position++];
            if (length == 0)
            {
                if (!jumped)
                {
                    offset = position;
                }

                return builder.Length == 0 ? "." : builder.ToString();
            }

            if ((length & 0xC0) == 0xC0)
            {
                if (position >= packet.Length || ++hops > 16)
                {
                    return null;
                }

                var pointer = ((length & 0x3F) << 8) | packet[position++];
                if (pointer >= packet.Length)
                {
                    return null;
                }

                if (!jumped)
                {
                    offset = position;
                    jumped = true;
                }

                position = pointer;
                continue;
            }

            if ((length & 0xC0) != 0 || position + length > packet.Length)
            {
                return null;
            }

            if (builder.Length > 0)
            {
                builder.Append('.');
            }

            builder.Append(Encoding.UTF8.GetString(packet.Slice(position, length)));
            position += length;
        }

        return null;
    }

    private static void WriteRecord(
        Stream stream,
        string name,
        ushort type,
        ushort recordClass,
        uint ttl,
        byte[] data)
    {
        WriteName(stream, name);
        WriteUInt16(stream, type);
        WriteUInt16(stream, recordClass);
        WriteUInt32(stream, ttl);
        WriteUInt16(stream, (ushort)data.Length);
        stream.Write(data);
    }

    private static void WriteName(Stream stream, string name)
    {
        foreach (var label in name.Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            var bytes = Encoding.UTF8.GetBytes(label);
            if (bytes.Length is 0 or > 63)
            {
                throw new ArgumentException($"Invalid DNS label in '{name}'.", nameof(name));
            }

            stream.WriteByte((byte)bytes.Length);
            stream.Write(bytes);
        }

        stream.WriteByte(0);
    }

    private static void WriteTxtString(Stream stream, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        if (bytes.Length > 255)
        {
            throw new ArgumentException("TXT record value is too long.", nameof(value));
        }

        stream.WriteByte((byte)bytes.Length);
        stream.Write(bytes);
    }

    private static void WriteUInt16(Stream stream, ushort value)
    {
        stream.WriteByte((byte)(value >> 8));
        stream.WriteByte((byte)value);
    }

    private static void WriteUInt32(Stream stream, uint value)
    {
        stream.WriteByte((byte)(value >> 24));
        stream.WriteByte((byte)(value >> 16));
        stream.WriteByte((byte)(value >> 8));
        stream.WriteByte((byte)value);
    }

    internal static string SanitizeLabel(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var character in value)
        {
            if (char.IsAsciiLetterOrDigit(character))
            {
                builder.Append(character);
            }
            else if (character is ' ' or '-' or '_')
            {
                builder.Append('-');
            }
        }

        var label = builder.ToString().Trim('-');
        if (label.Length == 0)
        {
            label = "remotepc";
        }

        return label[..Math.Min(label.Length, 48)];
    }
}
