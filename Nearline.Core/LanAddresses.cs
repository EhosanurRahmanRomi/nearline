using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace Nearline.Core;

public sealed record NetworkLink(string Type, long BitsPerSecond);
internal sealed record LanAddress(IPAddress Address, IPAddress Mask, IPAddress Broadcast, NetworkLink Link)
{
    public bool Includes(IPAddress remote)
    {
        var localBytes = Address.GetAddressBytes();
        var remoteBytes = remote.GetAddressBytes();
        var maskBytes = Mask.GetAddressBytes();
        for (var i = 0; i < localBytes.Length; i++)
        {
            if ((localBytes[i] & maskBytes[i]) != (remoteBytes[i] & maskBytes[i])) return false;
        }
        return true;
    }

    public static LanAddress[] Active()
    {
        return NetworkInterface.GetAllNetworkInterfaces()
            .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up &&
                adapter.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel))
            .OrderByDescending(adapter => adapter.NetworkInterfaceType == NetworkInterfaceType.Wireless80211)
            .ThenByDescending(adapter => adapter.GetIPProperties().GatewayAddresses.Any())
            .SelectMany(adapter => adapter.GetIPProperties().UnicastAddresses
                .Where(entry => entry.Address.AddressFamily == AddressFamily.InterNetwork && entry.PrefixLength is > 0 and < 32 &&
                    !IPAddress.IsLoopback(entry.Address))
                .Select(entry => new LanAddress(entry.Address, entry.IPv4Mask, BroadcastAddress(entry.Address, entry.IPv4Mask),
                    new NetworkLink(adapter.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? "Wi-Fi" : "Network", adapter.Speed))))
            .ToArray();
    }

    private static IPAddress BroadcastAddress(IPAddress address, IPAddress mask)
    {
        var bytes = address.GetAddressBytes();
        var maskBytes = mask.GetAddressBytes();
        for (var i = 0; i < bytes.Length; i++) bytes[i] |= (byte)~maskBytes[i];
        return new IPAddress(bytes);
    }
}
