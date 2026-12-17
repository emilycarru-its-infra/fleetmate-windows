using System.Net;
using System.Net.Sockets;

namespace FleetMate.Core.Models.Tickets;

/// <summary>
/// Which images a ticket body may load, and which requests carry the
/// TeamDynamix session. Ticket HTML comes from anyone who can comment, so a
/// remote image is a tracking pixel until shown otherwise, and a comment that
/// embeds a third-party image must never make the app hand that host the
/// operator's session. The same rules as FleetMate for Mac.
/// </summary>
public static class TdxImageAuthPolicy
{
    /// <summary>
    /// True when an image at <paramref name="url"/> may be fetched with the
    /// session: only the TeamDynamix host itself, over https, on the same
    /// port. Every other image loads anonymously.
    /// </summary>
    public static bool SendsCredentials(Uri url, Uri? tdxBase) =>
        tdxBase is { IsAbsoluteUri: true }
        && url.IsAbsoluteUri && url.Scheme == Uri.UriSchemeHttps && tdxBase.Scheme == Uri.UriSchemeHttps
        && url.Host.Length > 0 && string.Equals(url.Host, tdxBase.Host, StringComparison.OrdinalIgnoreCase)
        && url.Port == tdxBase.Port;

    /// <summary>A remote image loads only over https; plain http is refused rather than leaking the request.</summary>
    public static bool MayLoad(Uri url) => url.IsAbsoluteUri && url.Scheme == Uri.UriSchemeHttps && url.Host.Length > 0;

    /// <summary>A redirect followed with the session must stay on the TeamDynamix host, so the token never rides along to a sign-in page or a CDN.</summary>
    public static bool MayFollowRedirect(Uri next, Uri? tdxBase) => SendsCredentials(next, tdxBase);

    /// <summary>True when the bytes are an accepted image type; HTML (a sign-in page) never is.</summary>
    public static bool LooksLikeImage(ReadOnlySpan<byte> data, string? contentType) =>
        !(contentType ?? "").TrimStart().StartsWith("text/html", StringComparison.OrdinalIgnoreCase)
        && TdxImageTypes.Sniff(data) != null;

    /// <summary>True for the TeamDynamix host itself, whose images load without asking.</summary>
    public static bool IsTdxHost(Uri url, Uri? tdxBase) => SendsCredentials(url, tdxBase);

    /// <summary>True when the source is a remote image off the TeamDynamix host.</summary>
    public static bool IsExternal(TdxImageSource source, Uri? tdxBase) =>
        source.RemoteUri is { } uri && !IsTdxHost(uri, tdxBase);

    /// <summary>
    /// Whether an image on another host may be fetched once external images
    /// are allowed: https, and never a host that names a private, loopback,
    /// link-local or otherwise local address, so a comment cannot make the app
    /// probe the operator's own network. The literal check only.
    /// </summary>
    public static bool MayLoadExternal(Uri url) => MayLoad(url) && !IsLocalHost(url.Host);

    /// <summary>The literal check plus a lookup: the host must resolve, and every address it resolves to must be public.</summary>
    public static bool MayLoadExternal(Uri url, Func<string, IReadOnlyList<IPAddress>?> resolve) =>
        MayLoadExternal(url) && ResolvesOnlyToPublicAddresses(url.Host, resolve);

    public static bool ResolvesOnlyToPublicAddresses(string host, Func<string, IReadOnlyList<IPAddress>?> resolve)
    {
        var bare = host.Trim('[', ']');
        return resolve(bare) is { Count: > 0 } addresses && !addresses.Any(IsLocalAddress);
    }

    /// <summary>Hostnames and literal addresses that point inside the machine or the local network.</summary>
    public static bool IsLocalHost(string rawHost)
    {
        var host = rawHost.ToLowerInvariant().Trim('[', ']');
        if (host.EndsWith('.')) host = host[..^1];
        if (host.Length == 0) return true;
        if (host == "localhost" || host.EndsWith(".localhost") || host.EndsWith(".local") || host.EndsWith(".internal")
            || host.EndsWith(".home.arpa")) return true;
        if (host.Contains(':'))
        {
            var zoneless = host.Split('%')[0];
            return !IPAddress.TryParse(zoneless, out var v6) || IsLocalAddress(v6);
        }
        if (LooksNumeric(host)) return !TryParseV4(host, out var v4) || IsLocalAddress(v4);
        return !host.Contains('.');
    }

    private static bool LooksNumeric(string host) => host.Length > 0 && host.All(c => char.IsAsciiHexDigit(c) || c is '.' or 'x' or 'X') && char.IsAsciiDigit(host[0]);

    /// <summary>Accepts the shorthand forms the resolver does (127.1, 2130706433, 0x7f.1) as well as dotted quads.</summary>
    private static bool TryParseV4(string host, out IPAddress address)
    {
        address = IPAddress.None;
        var parts = host.Split('.');
        if (parts.Length is < 1 or > 4) return false;
        var values = new List<ulong>();
        foreach (var part in parts)
        {
            if (part.Length == 0) return false;
            try
            {
                var value = part.StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? Convert.ToUInt64(part[2..], 16)
                    : part.Length > 1 && part[0] == '0' ? Convert.ToUInt64(part, 8)
                    : ulong.Parse(part);
                values.Add(value);
            }
            catch (Exception) { return false; }
        }
        ulong result = 0;
        for (var i = 0; i < values.Count - 1; i++)
        {
            if (values[i] > 255) return false;
            result |= values[i] << (8 * (3 - i));
        }
        var last = values[^1];
        var room = 8 * (4 - (values.Count - 1));
        if (room < 64 && last >= 1UL << room) return false;
        result |= last;
        address = new IPAddress(new[] { (byte)(result >> 24), (byte)(result >> 16), (byte)(result >> 8), (byte)result });
        return true;
    }

    public static bool IsLocalAddress(IPAddress address)
    {
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (address.IsIPv4MappedToIPv6) return IsLocalAddress(address.MapToIPv4());
            var b = address.GetAddressBytes();
            if (b.All(x => x == 0)) return true;
            if (IPAddress.IsLoopback(address)) return true;
            if ((b[0] & 0xFE) == 0xFC) return true;
            if (b[0] == 0xFE && (b[1] & 0xC0) is 0x80 or 0xC0) return true;
            if (b[0] == 0xFF) return true;
            if (b[..10].All(x => x == 0) && b[10] == 0 && b[11] == 0) return IsLocalAddress(new IPAddress(b[12..]));
            if (b[0] == 0x00 && b[1] == 0x64 && b[2] == 0xFF && b[3] == 0x9B && b[4..12].All(x => x == 0))
                return IsLocalAddress(new IPAddress(b[12..]));
            return false;
        }
        if (address.AddressFamily != AddressFamily.InterNetwork) return true;
        var v = address.GetAddressBytes();
        var ip = (uint)v[0] << 24 | (uint)v[1] << 16 | (uint)v[2] << 8 | v[3];
        static bool In(uint ip, uint baseAddress, int bits) =>
            bits == 0 || (ip & (uint.MaxValue << (32 - bits))) == (baseAddress & (uint.MaxValue << (32 - bits)));
        return In(ip, 0x00000000, 8) || In(ip, 0x0A000000, 8) || In(ip, 0x64400000, 10) || In(ip, 0x7F000000, 8)
            || In(ip, 0xA9FE0000, 16) || In(ip, 0xAC100000, 12) || In(ip, 0xC0000000, 24) || In(ip, 0xC0A80000, 16)
            || In(ip, 0xC6120000, 15) || ip >= 0xE0000000;
    }
}
