using System.Net;
using Microsoft.AspNetCore.Http;

namespace ModernIIS.Runkle;

/// <summary>Who is really asking, and how. A reverse proxy in front of this server is believed only when its address is trusted.</summary>
public sealed record Visitor(string Address, string Scheme, string Host)
{
    public static Visitor Of(IPAddress? connection, IHeaderDictionary headers, string scheme, string host, IReadOnlyList<IPNetwork> trusted)
    {
        var address = Plain(connection ?? IPAddress.None);
        if (!IsTrusted(address)) return new(address.ToString(), scheme, host);

        // Every proxy adds the address it saw at the end. So read from the end, and stop at the first one that is not ours:
        // everything before that was written by the visitor and proves nothing.
        foreach (var part in Values("X-Forwarded-For").Reverse())
        {
            if (!TryParse(part, out var previous)) break;
            address = previous;
            if (!IsTrusted(address)) break;
        }
        var forwardedScheme = Values("X-Forwarded-Proto").LastOrDefault()?.ToLowerInvariant();
        var forwardedHost = Values("X-Forwarded-Host").LastOrDefault();
        return new(address.ToString(), forwardedScheme is "http" or "https" ? forwardedScheme : scheme, string.IsNullOrEmpty(forwardedHost) ? host : forwardedHost);

        bool IsTrusted(IPAddress a) => trusted.Any(n => n.Contains(a));
        IEnumerable<string> Values(string name) => headers[name].SelectMany(v => (v ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
    }

    public static IReadOnlyList<IPNetwork> ParseTrusted(IReadOnlyList<string>? addresses) =>
        [.. (addresses ?? []).Select(a => IPNetwork.TryParse(a, out var range) ? range : IPAddress.Parse(a) is var one ? new IPNetwork(Plain(one), Plain(one).GetAddressBytes().Length * 8) : default)];

    /// <summary>Some proxies add the port: 1.2.3.4:5678 or [::1]:5678.</summary>
    private static bool TryParse(string text, out IPAddress address)
    {
        address = IPAddress.None;
        if (IPAddress.TryParse(text, out var plain)) address = Plain(plain);
        else if (IPEndPoint.TryParse(text, out var point)) address = Plain(point.Address);
        else return false;
        return true;
    }

    private static IPAddress Plain(IPAddress address) => address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
}
