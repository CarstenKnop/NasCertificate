using System.Net;
using NasCertificate.Core.Cloudflare;
using NasCertificate.Core.Net;

namespace NasCertificate.Core.Tests.Fakes;

/// <summary>
/// The made-up home every test lives in. The private addresses are put together from
/// numbers when the tests run, so no file holds one written out.
/// </summary>
public static class Home
{
    public const string Name = "nas-lan.example.com";

    public const string Zone = "example.com";

    public const string ZoneId = "0123456789abcdef0123456789abcdef";

    public const string OtherZoneId = "fedcba9876543210fedcba9876543210";

    public const string Account = "alex";

    public const int Port = NasEndpoint.DefaultHttpsPort;

    /// <summary>Where the NAS is on the home network.</summary>
    public static IPAddress Nas { get; } = new([192, 168, 50, 20]);

    /// <summary>Another device on the same network.</summary>
    public static IPAddress Other { get; } = new([192, 168, 50, 99]);

    /// <summary>An address on the internet, from the range reserved for documentation.</summary>
    public static IPAddress Public { get; } = IPAddress.Parse("203.0.113.9");

    public static NasEndpoint Endpoint { get; } = new(Nas.ToString(), Port);

    public static ZoneInfo ZoneInfo { get; } = new(Zone, ["ada.ns.cloudflare.com", "bob.ns.cloudflare.com"]);

    public static string Url => "https://" + Name + ":5001";
}
