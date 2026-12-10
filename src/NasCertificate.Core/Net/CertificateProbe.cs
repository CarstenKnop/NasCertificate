using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace NasCertificate.Core.Net;

/// <summary>What a server presented when asked for its certificate.</summary>
/// <param name="Subject">The certificate's own name (common name), or its full subject when it has none.</param>
/// <param name="DnsNames">The names the certificate is valid for.</param>
/// <param name="Issuer">Who signed it, as a readable name.</param>
/// <param name="NotBefore">Start of validity.</param>
/// <param name="NotAfter">End of validity.</param>
/// <param name="Sha256">SHA-256 fingerprint, upper-case hex without separators.</param>
/// <param name="ChainTrusted">True when this PC trusts the chain it was signed with.</param>
/// <param name="NameMatches">True when the certificate is valid for the name that was asked for.</param>
/// <param name="SelfSigned">True when subject and issuer are the same.</param>
public sealed record ServedCertificate(
    string Subject,
    IReadOnlyList<string> DnsNames,
    string Issuer,
    DateTimeOffset NotBefore,
    DateTimeOffset NotAfter,
    string Sha256,
    bool ChainTrusted,
    bool NameMatches,
    bool SelfSigned)
{
    public const string LetsEncrypt = "Let's Encrypt";

    /// <summary>A browser on this PC would accept it for the name without a warning.</summary>
    public bool IsTrusted => ChainTrusted && NameMatches;

    public bool IsFromLetsEncrypt => Issuer.Contains(LetsEncrypt, StringComparison.OrdinalIgnoreCase);

    /// <summary>The first eight bytes, in pairs - enough to compare by eye, short enough to read.</summary>
    public string ShortFingerprint => FormatFingerprint(Sha256);

    public bool CoversName(string name) =>
        DnsNames.Any(candidate => Matches(candidate, name));

    public int DaysLeft(DateTimeOffset now) => (int)Math.Floor((NotAfter - now).TotalDays);

    public static string FormatFingerprint(string sha256) =>
        string.Join(':', sha256.Take(16).Chunk(2).Select(pair => new string(pair)));

    internal static bool Matches(string pattern, string name)
    {
        if (string.Equals(pattern, name, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        // A wildcard covers exactly one label.
        if (pattern.StartsWith("*.", StringComparison.Ordinal))
        {
            var dot = name.IndexOf('.', StringComparison.Ordinal);
            return dot > 0 && string.Equals(pattern[2..], name[(dot + 1)..], StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }
}

/// <summary>The server could not be reached or did not speak TLS.</summary>
public sealed class CertificateProbeException(string message, Exception? inner = null) : Exception(message, inner);

public interface ICertificateProbe
{
    /// <summary>
    /// Connects, asks for the certificate as a browser would when opening
    /// <paramref name="serverName"/>, and reports what came back. Never sends anything else.
    /// </summary>
    /// <param name="host">Where to connect: a name or an address.</param>
    /// <param name="port">The TLS port.</param>
    /// <param name="serverName">The name to ask for and to judge the certificate against.</param>
    /// <param name="cancellationToken">Stops the attempt.</param>
    Task<ServedCertificate> ProbeAsync(string host, int port, string serverName, CancellationToken cancellationToken);
}

public sealed class TlsCertificateProbe : ICertificateProbe
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    public async Task<ServedCertificate> ProbeAsync(string host, int port, string serverName, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Timeout);

        ServedCertificate? seen = null;

        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(host, port, limit.Token).ConfigureAwait(false);

            await using var stream = new SslStream(client.GetStream(), leaveInnerStreamOpen: false);

            var options = new SslClientAuthenticationOptions
            {
                TargetHost = serverName,
                CertificateRevocationCheckMode = X509RevocationMode.NoCheck,

                // The probe only looks. Whether the certificate is acceptable is decided by
                // whoever reads the result, so every certificate is let through here - and
                // nothing is ever sent over this connection.
#pragma warning disable CA5359 // Deliberate: this is the measuring instrument, not the gate.
                RemoteCertificateValidationCallback = (_, certificate, _, errors) =>
                {
                    if (certificate is not null)
                    {
                        using var copy = new X509Certificate2(certificate);
                        seen = Describe(copy, errors);
                    }

                    return true;
                }
#pragma warning restore CA5359
            };

            await stream.AuthenticateAsClientAsync(options, limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new CertificateProbeException(string.Create(
                CultureInfo.InvariantCulture,
                $"There was no answer from {host} on port {port} within {Timeout.TotalSeconds:0} seconds."));
        }
        catch (Exception ex) when (ex is SocketException or IOException or System.Security.Authentication.AuthenticationException)
        {
            throw new CertificateProbeException(string.Create(
                CultureInfo.InvariantCulture,
                $"{host} could not be reached on port {port}: {ex.Message}"), ex);
        }

        return seen ?? throw new CertificateProbeException(host + " did not present a certificate.");
    }

    internal static ServedCertificate Describe(X509Certificate2 certificate, SslPolicyErrors errors)
    {
        var names = new List<string>();

        foreach (var extension in certificate.Extensions)
        {
            if (extension is X509SubjectAlternativeNameExtension alternative)
            {
                names.AddRange(alternative.EnumerateDnsNames());
                names.AddRange(alternative.EnumerateIPAddresses().Select(address => address.ToString()));
            }
        }

        var commonName = certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: false);
        var issuer = certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: true);
        var organisation = OrganisationOf(certificate.IssuerName);

        if (names.Count == 0 && !string.IsNullOrEmpty(commonName))
        {
            names.Add(commonName);
        }

        return new ServedCertificate(
            string.IsNullOrEmpty(commonName) ? certificate.Subject : commonName,
            names,
            organisation is null || issuer.Contains(organisation, StringComparison.OrdinalIgnoreCase) ? issuer : organisation + " " + issuer,
            new DateTimeOffset(certificate.NotBefore.ToUniversalTime(), TimeSpan.Zero),
            new DateTimeOffset(certificate.NotAfter.ToUniversalTime(), TimeSpan.Zero),
            Convert.ToHexString(SHA256.HashData(certificate.RawData)),
            ChainTrusted: (errors & SslPolicyErrors.RemoteCertificateChainErrors) == 0,
            NameMatches: (errors & SslPolicyErrors.RemoteCertificateNameMismatch) == 0,
            SelfSigned: certificate.SubjectName.RawData.AsSpan().SequenceEqual(certificate.IssuerName.RawData));
    }

    private static string? OrganisationOf(X500DistinguishedName name)
    {
        foreach (var part in name.EnumerateRelativeDistinguishedNames())
        {
            // 2.5.4.10 is "organization".
            if (part.GetSingleElementType().Value == "2.5.4.10")
            {
                return part.GetSingleElementValue();
            }
        }

        return null;
    }
}

/// <summary>What this PC's own resolver - usually the home router - answers for a name.</summary>
public interface ISystemResolver
{
    /// <returns>The addresses, or an empty list when the name is not known.</returns>
    Task<IReadOnlyList<IPAddress>> ResolveAsync(string name, CancellationToken cancellationToken);
}

public sealed class SystemResolver : ISystemResolver
{
    public async Task<IReadOnlyList<IPAddress>> ResolveAsync(string name, CancellationToken cancellationToken)
    {
        if (IPAddress.TryParse(name, out var literal))
        {
            return [literal];
        }

        try
        {
            return await Dns.GetHostAddressesAsync(name, cancellationToken).ConfigureAwait(false);
        }
        catch (SocketException)
        {
            return [];
        }
    }
}

/// <summary>
/// Decides which certificates the connection to DSM may be made with.
/// <para>
/// The NAS starts out with a certificate no browser trusts - that is the reason this
/// wizard exists - so the sign-in cannot simply demand a trusted one. Instead the
/// certificate seen on first contact is remembered by its fingerprint, and from then on
/// the connection is accepted only with that certificate, or with one that this PC trusts
/// and that was issued for the home name. Anything else - somebody answering in place of
/// the NAS - is refused before the password is sent.
/// </para>
/// </summary>
public sealed class NasTrust
{
    private readonly Lock _gate = new();
    private readonly HashSet<string> _pinned = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The name being set up; a certificate this PC trusts for it is accepted.</summary>
    public string? HomeName { get; set; }

    public void Pin(string sha256)
    {
        lock (_gate)
        {
            _pinned.Add(sha256);
        }
    }

    public bool IsPinned(string sha256)
    {
        lock (_gate)
        {
            return _pinned.Contains(sha256);
        }
    }

    public bool Accepts(ServedCertificate certificate) =>
        certificate.IsTrusted ||
        IsPinned(certificate.Sha256) ||
        (certificate.ChainTrusted && HomeName is { } name && certificate.CoversName(name));

    /// <summary>For the HTTP handler: the same decision, made on the raw certificate.</summary>
    public bool Accepts(X509Certificate? certificate, SslPolicyErrors errors)
    {
        if (errors == SslPolicyErrors.None)
        {
            return true;
        }

        if (certificate is null)
        {
            return false;
        }

        using var copy = new X509Certificate2(certificate);
        return Accepts(TlsCertificateProbe.Describe(copy, errors));
    }
}
