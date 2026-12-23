using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace ModernIIS.Becca;

/// <summary>Which addresses belong to a home or office, and never to somebody on the internet.</summary>
public static class HomeNetwork
{
    public static readonly IReadOnlyList<string> Ranges = ["10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "169.254.0.0/16", "fc00::/7", "fe80::/10"];
    private static readonly IPNetwork[] _ranges = [.. Ranges.Select(r => IPNetwork.Parse(r))];
    private static readonly TimeSpan Fresh = TimeSpan.FromMinutes(1);
    private static volatile Tuple<long, IPNetwork[]>? _own;

    public static bool Contains(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address) || _ranges.Any(r => r.Contains(address))) return true;
        // With IPv6, the computers at home have addresses of the internet. They share the first half with this one.
        return address.AddressFamily == AddressFamily.InterNetworkV6 && Own().Any(r => r.Contains(address));
    }

    private static IPNetwork[] Own()
    {
        if (_own is { } known && Environment.TickCount64 - known.Item1 < Fresh.TotalMilliseconds) return known.Item2;
        IPNetwork[] found = [];
        try
        {
            found = [.. NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up).SelectMany(n => n.GetIPProperties().UnicastAddresses).Select(a => a.Address)
                .Where(a => a.AddressFamily == AddressFamily.InterNetworkV6 && (a.GetAddressBytes()[0] & 0xE0) == 0x20).Select(HalfOf).Distinct()];
        }
        catch (NetworkInformationException) { } // then only the ranges above count
        _own = new(Environment.TickCount64, found);
        return found;
    }

    private static IPNetwork HalfOf(IPAddress address)
    {
        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new(new IPAddress(bytes), 64);
    }
}
