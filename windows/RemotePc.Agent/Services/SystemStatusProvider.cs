using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using RemotePc.Agent.Models;

namespace RemotePc.Agent.Services;

public sealed class SystemStatusProvider
{
    public SystemStatus GetCurrentStatus()
    {
        var powerStatus = SystemInformation.PowerStatus;
        var hasBattery =
            (powerStatus.BatteryChargeStatus & BatteryChargeStatus.NoSystemBattery) == 0 &&
            (powerStatus.BatteryChargeStatus & BatteryChargeStatus.Unknown) == 0 &&
            float.IsFinite(powerStatus.BatteryLifePercent) &&
            powerStatus.BatteryLifePercent is >= 0 and <= 1;

        var batteryPercent = hasBattery
            ? (int?)Math.Round(powerStatus.BatteryLifePercent * 100, MidpointRounding.AwayFromZero)
            : null;

        return new SystemStatus(
            Environment.MachineName,
            RuntimeInformation.OSDescription,
            batteryPercent,
            DateTimeOffset.Now,
            GetWakeOnLanNetworks());
    }

    private static IReadOnlyList<NetworkAdapterStatus> GetWakeOnLanNetworks()
    {
        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(network => network.OperationalStatus == OperationalStatus.Up &&
                              network.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(network =>
            {
                var mac = network.GetPhysicalAddress().GetAddressBytes();
                if (mac.Length != 6 || mac.All(value => value == 0) || (mac[0] & 1) != 0)
                {
                    return Array.Empty<NetworkAdapterStatus>();
                }

                var macText = Convert.ToHexString(mac);
                return network.GetIPProperties().UnicastAddresses
                    .Where(unicast => IsPrivateIpv4(unicast.Address) &&
                                      unicast.IPv4Mask is not null &&
                                      IsPrivateIpv4(GetBroadcastAddress(unicast.Address, unicast.IPv4Mask)))
                    .Select(unicast => new NetworkAdapterStatus(
                        unicast.Address.ToString(),
                        macText,
                        GetBroadcastAddress(unicast.Address, unicast.IPv4Mask!).ToString()))
                    .ToArray();
            })
            .ToArray();
    }

    private static IPAddress GetBroadcastAddress(IPAddress address, IPAddress mask)
    {
        var addressBytes = address.GetAddressBytes();
        var maskBytes = mask.GetAddressBytes();
        for (var index = 0; index < addressBytes.Length; index++)
        {
            addressBytes[index] = (byte)(addressBytes[index] | ~maskBytes[index]);
        }

        return new IPAddress(addressBytes);
    }

    private static bool IsPrivateIpv4(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork)
        {
            return false;
        }

        var bytes = address.GetAddressBytes();
        return bytes[0] == 10 ||
               bytes[0] == 172 && bytes[1] is >= 16 and <= 31 ||
               bytes[0] == 192 && bytes[1] == 168;
    }
}
