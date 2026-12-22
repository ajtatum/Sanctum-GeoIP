using System.Net;
using System.Net.Sockets;

static class Address
{
    static readonly System.Net.IPNetwork[] Excluded = new[]{
        "0.0.0.0/8","10.0.0.0/8","100.64.0.0/10","127.0.0.0/8","169.254.0.0/16",
        "172.16.0.0/12","192.0.0.0/24","192.0.2.0/24","192.88.99.0/24","192.168.0.0/16",
        "198.18.0.0/15","198.51.100.0/24","203.0.113.0/24","224.0.0.0/3",
        "2001:db8::/32","2001:2::/48","2001:10::/28","2001:20::/28","3fff::/20"
    }.Select(System.Net.IPNetwork.Parse).ToArray();

    public static string? Normalize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Contains('%') || raw.Contains('[') ||
            !IPAddress.TryParse(raw,out var ip)) return null;
        if (ip.AddressFamily==AddressFamily.InterNetwork && raw!=ip.ToString()) return null;
        if (ip.IsIPv4MappedToIPv6) ip=ip.MapToIPv4();
        if (ip.AddressFamily==AddressFamily.InterNetworkV6 && (ip.GetAddressBytes()[0]&224)!=32)
            return null;
        return Excluded.Any(n=>n.Contains(ip)) ? null : ip.ToString();
    }
}
