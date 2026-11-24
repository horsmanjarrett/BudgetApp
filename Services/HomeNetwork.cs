using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace BudgetApp.Services;

/// <summary>
/// Other devices may only use the app from the same local network as this PC (your home Wi-Fi), and only after signing in.
/// Requests from anywhere else, such as through a router port-forward or a VPN, are refused even with a valid password.
/// </summary>
public static class HomeNetwork
{
    static (DateTime At, List<(byte[] Address, int PrefixLength)> Subnets) _cache = (DateTime.MinValue, []);

    public static bool IsLocal(HttpContext ctx) => ctx.Connection.RemoteIpAddress is { } ip && IPAddress.IsLoopback(ip);

    /// <summary>True when the address is on one of this PC's local subnets, e.g. 192.168.1.x when the PC is 192.168.1.20/24.</summary>
    public static bool IsOnHomeNetwork(IPAddress? ip)
    {
        if (ip is null) return false;
        if (ip.IsIPv4MappedToIPv6) ip = ip.MapToIPv4();
        if (IPAddress.IsLoopback(ip)) return true;
        var bytes = ip.GetAddressBytes();
        return Subnets().Any(s => s.Address.Length == bytes.Length && SamePrefix(bytes, s.Address, s.PrefixLength));
    }

    static List<(byte[] Address, int PrefixLength)> Subnets()
    {
        // Network changes are rare; look the addresses up at most once a minute.
        if (_cache.At > DateTime.UtcNow.AddMinutes(-1)) return _cache.Subnets;
        var subnets = Interfaces()
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Where(u => !IPAddress.IsLoopback(u.Address) && u.PrefixLength is > 0 and < 128)
            .Select(u => (u.Address.GetAddressBytes(), u.PrefixLength))
            .ToList();
        _cache = (DateTime.UtcNow, subnets);
        return subnets;
    }

    static bool SamePrefix(byte[] a, byte[] b, int bits)
    {
        for (var i = 0; i < a.Length && bits > 0; i++, bits -= 8)
        {
            var mask = bits >= 8 ? 0xFF : (byte)(0xFF << (8 - bits));
            if ((a[i] & mask) != (b[i] & mask)) return false;
        }
        return true;
    }

    static IEnumerable<NetworkInterface> Interfaces() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType is not (NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel));

    /// <summary>This PC's addresses on the home network, e.g. https://192.168.1.20:5193.</summary>
    public static List<string> LanUrls() => PhoneHttps.LanAddresses().Select(a => $"https://{a}:{PhoneHttps.Port}").ToList();
}
