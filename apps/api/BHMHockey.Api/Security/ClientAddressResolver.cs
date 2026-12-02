using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Options;

namespace BHMHockey.Api.Security;

/// <summary>
/// The network address a request really came from, reduced to the form limits
/// are counted by.
/// </summary>
public sealed class ClientAddress
{
    public ClientAddress(IPAddress address)
    {
        Address = address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address;
        Key = BuildKey(Address);
    }

    public IPAddress Address { get; }

    /// <summary>
    /// What limits are keyed by: the IPv4 address itself, or the /64 network of
    /// an IPv6 address. One IPv6 customer normally holds a whole /64, so counting
    /// single IPv6 addresses would let them walk around any limit.
    /// </summary>
    public string Key { get; }

    public override string ToString() => Key;

    private static string BuildKey(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return address.ToString();
        }

        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes) + "/64";
    }
}

public interface IClientAddressResolver
{
    /// <summary>
    /// The caller's address, or null when it cannot be trusted. Null means
    /// "skip per-address limits", never "treat everyone as one caller".
    /// </summary>
    ClientAddress? Resolve(HttpContext context);
}

/// <summary>
/// Works out the caller's address behind the hosting proxy.
///
/// In production every connection arrives from DigitalOcean's ingress, so the
/// connection's own address is the proxy's. App Platform puts the caller's
/// address in the "do-connecting-ip" header (its documentation says
/// X-Forwarded-For holds the ingress server's address there, so that header is
/// not used). The header name and the number of proxies are configuration.
///
/// Two rules keep this safe when it is wrong:
///  - The address is read counting from the END of the header's values. A
///    proxy adds its value after whatever the caller sent, so a caller who
///    sends the header themselves cannot choose the address that is read.
///  - Outside Development, a missing or unreadable header, or one that yields a
///    private or loopback address, resolves to null. Callers of this class then
///    skip their per-address limit instead of counting the whole internet as
///    one address. A single warning is logged so the misconfiguration is visible.
/// </summary>
public sealed class ClientAddressResolver : IClientAddressResolver
{
    private static readonly object CacheKey = new();
    private static readonly object Unresolved = new();

    private readonly IOptions<LoginSecurityOptions> _options;
    private readonly IHostEnvironment _environment;
    private readonly ILogger<ClientAddressResolver> _logger;
    private int _warned;
    private int _confirmed;

    public ClientAddressResolver(
        IOptions<LoginSecurityOptions> options,
        IHostEnvironment environment,
        ILogger<ClientAddressResolver> logger)
    {
        _options = options;
        _environment = environment;
        _logger = logger;
    }

    public ClientAddress? Resolve(HttpContext context)
    {
        // Several limits ask about the same request; work it out once
        if (context.Items.TryGetValue(CacheKey, out var cached))
        {
            return cached as ClientAddress;
        }

        var resolved = ResolveCore(context);
        context.Items[CacheKey] = (object?)resolved ?? Unresolved;
        return resolved;
    }

    private ClientAddress? ResolveCore(HttpContext context)
    {
        var options = _options.Value;
        var header = (options.ClientAddressHeader ?? string.Empty).Trim();
        var hops = Math.Max(1, options.ClientAddressProxyHops);
        var peer = context.Connection.RemoteIpAddress;
        var development = _environment.IsDevelopment();

        IPAddress? candidate;
        var headerValues = header.Length == 0 ? new List<string>() : ReadHeader(context, header);

        if (headerValues.Count > 0)
        {
            if (headerValues.Count < hops)
            {
                return Undetermined(
                    $"header '{header}' has {headerValues.Count} value(s) but {hops} proxy hop(s) are configured", peer);
            }

            var raw = headerValues[^hops];
            if (!TryParseAddress(raw, out candidate))
            {
                return Undetermined($"header '{header}' does not contain an IP address where one is expected", peer);
            }
        }
        else if (header.Length > 0 && !development)
        {
            // Behind the proxy the connection's address is the proxy's, the same
            // for everyone. Without the header there is nothing to tell callers apart.
            return Undetermined($"header '{header}' is missing", peer);
        }
        else
        {
            candidate = peer;
            if (candidate == null)
            {
                return Undetermined("the connection has no remote address", peer);
            }
        }

        var address = new ClientAddress(candidate!);
        if (!development && !IsPublic(address.Address))
        {
            return Undetermined("the address found is private or loopback, so it belongs to a proxy, not a caller", peer);
        }

        if (headerValues.Count > 0 && Interlocked.Exchange(ref _confirmed, 1) == 0)
        {
            _logger.LogInformation(
                "Client addresses are being read from header '{Header}' ({ValueCount} value(s) on the first request, {Hops} proxy hop(s) configured; connection peer {Peer})",
                header, headerValues.Count, hops, peer);
        }

        return address;
    }

    private ClientAddress? Undetermined(string reason, IPAddress? peer)
    {
        if (Interlocked.Exchange(ref _warned, 1) == 0)
        {
            _logger.LogWarning(
                "Client address could not be determined: {Reason} (connection peer {Peer}). " +
                "Per-address login limits are being SKIPPED for such requests; per-account limits still apply. " +
                "Check LoginSecurity:ClientAddressHeader and LoginSecurity:ClientAddressProxyHops. " +
                "This warning is logged once per process.",
                reason, peer);
        }

        return null;
    }

    private static List<string> ReadHeader(HttpContext context, string header)
    {
        var values = new List<string>();
        if (!context.Request.Headers.TryGetValue(header, out var lines))
        {
            return values;
        }

        // A header can arrive as several lines and each line as a comma list;
        // together, in order, they are one list
        foreach (var line in lines)
        {
            if (string.IsNullOrEmpty(line)) continue;
            foreach (var part in line.Split(','))
            {
                var trimmed = part.Trim();
                if (trimmed.Length > 0) values.Add(trimmed);
            }
        }

        return values;
    }

    /// <summary>Accepts "1.2.3.4", "1.2.3.4:5678", "2001:db8::1" and "[2001:db8::1]:5678".</summary>
    internal static bool TryParseAddress(string raw, out IPAddress? address)
    {
        address = null;
        var value = raw.Trim().Trim('"');
        if (value.Length == 0 || value.Length > 64) return false;

        if (value.StartsWith('['))
        {
            var end = value.IndexOf(']');
            if (end < 0) return false;
            value = value[1..end];
        }
        else if (value.Count(c => c == ':') == 1)
        {
            // IPv4 with a port
            value = value[..value.IndexOf(':')];
        }

        if (!IPAddress.TryParse(value, out var parsed)) return false;
        if (parsed.AddressFamily != AddressFamily.InterNetwork && parsed.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return false;
        }

        address = parsed;
        return true;
    }

    /// <summary>False for loopback, private, link-local, carrier-NAT and unspecified addresses.</summary>
    internal static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return false;

        var bytes = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            return bytes[0] switch
            {
                0 => false,                                        // "this network"
                10 => false,                                       // private
                100 when bytes[1] >= 64 && bytes[1] <= 127 => false, // carrier NAT (and DigitalOcean's ingress)
                127 => false,                                      // loopback
                169 when bytes[1] == 254 => false,                 // link-local
                172 when bytes[1] >= 16 && bytes[1] <= 31 => false, // private
                192 when bytes[1] == 168 => false,                 // private
                >= 224 => false,                                   // multicast, reserved, broadcast
                _ => true
            };
        }

        if (address.Equals(IPAddress.IPv6None) || address.Equals(IPAddress.IPv6Any)) return false;
        if (address.IsIPv6LinkLocal || address.IsIPv6SiteLocal || address.IsIPv6Multicast) return false;
        if ((bytes[0] & 0xFE) == 0xFC) return false;               // unique local fc00::/7
        return true;
    }
}
