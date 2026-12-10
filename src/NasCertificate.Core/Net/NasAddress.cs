using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace NasCertificate.Core.Net;

/// <summary>Which addresses count as "inside the home".</summary>
public static class PrivateAddress
{
    /// <summary>
    /// True for the address ranges reserved for private networks (RFC 1918) and for the
    /// IPv6 unique-local range. These are the only addresses the wizard will publish in
    /// DNS: a name that points at one of them leads nowhere from the internet.
    /// </summary>
    public static bool IsPrivate(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        var bytes = address.GetAddressBytes();

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            return bytes[0] == 10 ||
                   (bytes[0] == 172 && bytes[1] is >= 16 and <= 31) ||
                   (bytes[0] == 192 && bytes[1] == 168);
        }

        // fc00::/7
        return address.AddressFamily == AddressFamily.InterNetworkV6 && (bytes[0] & 0xFE) == 0xFC;
    }

    public static bool IsPrivateV4(IPAddress address) =>
        address.AddressFamily == AddressFamily.InterNetwork && IsPrivate(address);
}

/// <param name="Host">Host name or IP address as it will be connected to.</param>
/// <param name="Port">DSM's HTTPS port.</param>
public sealed record NasEndpoint(string Host, int Port)
{
    public const int DefaultHttpsPort = 5001;

    public const int DefaultHttpPort = 5000;

    public Uri BaseUri => new(
        "https://" + (Host.Contains(':', StringComparison.Ordinal) ? "[" + Host + "]" : Host) +
        ":" + Port.ToString(CultureInfo.InvariantCulture) + "/");

    public string Display => BaseUri.GetLeftPart(UriPartial.Authority);

    /// <summary>The address literal, when the host was typed as one.</summary>
    public IPAddress? Literal => IPAddress.TryParse(Host, out var address) ? address : null;
}

/// <summary>Reads what a person types as "the address of my NAS".</summary>
public static partial class NasAddress
{
    /// <summary>
    /// Accepts an IP address, a host name, either with a port, or a full URL copied from the
    /// browser. The wizard always talks HTTPS to DSM - the sign-in travels over this
    /// connection - so a missing port becomes 5001 and DSM's unencrypted port is refused.
    /// </summary>
    public static bool TryNormalize(string? input, out NasEndpoint endpoint, out string error)
    {
        endpoint = new NasEndpoint(string.Empty, NasEndpoint.DefaultHttpsPort);
        error = string.Empty;

        var text = (input ?? string.Empty).Trim();

        if (text.Length == 0)
        {
            error = "Type the address of your NAS on your home network, for example 192.0.2.10 or nas.local.";
            return false;
        }

        var typedHttp = text.StartsWith("http://", StringComparison.OrdinalIgnoreCase);

        // A port was typed when what stands before the first slash ends in a colon and digits.
        var authority = Scheme().Replace(text, string.Empty);
        var pathStart = authority.IndexOfAny(['/', '?', '#']);
        var hasPort = TypedPort().IsMatch(pathStart >= 0 ? authority[..pathStart] : authority);

        if (!Scheme().IsMatch(text))
        {
            text = "https://" + text;
        }

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") ||
            string.IsNullOrEmpty(uri.Host))
        {
            error = "That does not look like an address. Use the IP address or name of the NAS, for example 192.0.2.10 or nas.local.";
            return false;
        }

        var port = hasPort ? uri.Port : NasEndpoint.DefaultHttpsPort;

        if (port == NasEndpoint.DefaultHttpPort || (typedHttp && !hasPort))
        {
            error = "That is DSM's unencrypted address. The wizard signs in over HTTPS only - use the HTTPS port, normally 5001.";
            return false;
        }

        var host = uri.IdnHost.Trim('[', ']').ToLowerInvariant();

        endpoint = new NasEndpoint(host, port);
        return true;
    }

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9+.\-]*://")]
    private static partial Regex Scheme();

    [GeneratedRegex(@":\d+$")]
    private static partial Regex TypedPort();
}
