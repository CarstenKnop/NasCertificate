using System.Net;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using NasCertificate.Core.Net;
using NasCertificate.Core.Tests.Fakes;

namespace NasCertificate.Core.Tests.Net;

public class CertificateTests
{
    private static readonly DateTimeOffset NotBefore = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset NotAfter = new(2027, 3, 1, 0, 0, 0, TimeSpan.Zero);

    // ----- what was served -----------------------------------------------------------

    [Theory]
    [InlineData("nas-lan.example.com", "nas-lan.example.com", true)]
    [InlineData("NAS-LAN.Example.com", "nas-lan.example.com", true)]
    [InlineData("*.example.com", "nas-lan.example.com", true)]
    [InlineData("*.example.com", "a.b.example.com", false)]
    [InlineData("*.example.com", "example.com", false)]
    [InlineData("nas.example.com", "nas-lan.example.com", false)]
    [InlineData("synology", "nas-lan.example.com", false)]
    public void A_certificate_covers_its_own_names_and_a_wildcard_covers_one_label(string onCertificate, string asked, bool expected)
    {
        var served = Certs.SelfSigned() with { DnsNames = [onCertificate] };

        Assert.Equal(expected, served.CoversName(asked));
    }

    [Fact]
    public void Trusted_means_a_known_issuer_and_the_right_name_together()
    {
        var good = Certs.LetsEncrypt(Home.Name, Certs.Sha('A'));

        Assert.True(good.IsTrusted);
        Assert.False((good with { NameMatches = false }).IsTrusted);
        Assert.False((good with { ChainTrusted = false }).IsTrusted);
        Assert.True(good.IsFromLetsEncrypt);
        Assert.False(Certs.SelfSigned().IsFromLetsEncrypt);
    }

    [Fact]
    public void The_short_fingerprint_is_the_first_eight_bytes_in_pairs()
    {
        var served = Certs.SelfSigned() with { Sha256 = "3FA10C77529ED418" + new string('0', 48) };

        Assert.Equal("3F:A1:0C:77:52:9E:D4:18", served.ShortFingerprint);
    }

    [Fact]
    public void Days_left_are_counted_in_whole_days()
    {
        var served = Certs.SelfSigned() with { NotAfter = NotAfter };

        Assert.Equal(90, served.DaysLeft(NotBefore));
        Assert.Equal(0, served.DaysLeft(NotAfter.AddHours(-1)));
        Assert.Equal(-1, served.DaysLeft(NotAfter.AddHours(1)));
    }

    // ----- may the password be sent to it --------------------------------------------

    [Fact]
    public void An_unknown_self_signed_certificate_is_not_accepted()
    {
        Assert.False(new NasTrust().Accepts(Certs.SelfSigned()));
    }

    [Fact]
    public void A_certificate_this_pc_trusts_for_the_name_is_accepted()
    {
        Assert.True(new NasTrust().Accepts(Certs.LetsEncrypt(Home.Name, Certs.Sha('A'))));
    }

    [Fact]
    public void The_certificate_remembered_from_first_contact_is_accepted_and_no_other()
    {
        var trust = new NasTrust();
        trust.Pin(Certs.Sha('1').ToLowerInvariant());

        Assert.True(trust.IsPinned(Certs.Sha('1')));
        Assert.True(trust.Accepts(Certs.SelfSigned('1')));
        Assert.False(trust.Accepts(Certs.SelfSigned('2')));
    }

    [Fact]
    public void A_trusted_certificate_for_the_home_name_is_accepted_although_the_nas_was_asked_by_address()
    {
        var byAddress = Certs.LetsEncrypt(Home.Name, Certs.Sha('A'), askedByName: false);
        var trust = new NasTrust();

        Assert.False(trust.Accepts(byAddress));

        trust.HomeName = Home.Name;

        Assert.True(trust.Accepts(byAddress));
    }

    [Fact]
    public void A_trusted_certificate_for_somebody_elses_name_is_not_accepted()
    {
        var trust = new NasTrust { HomeName = Home.Name };

        Assert.False(trust.Accepts(Certs.LetsEncrypt("www.example.org", Certs.Sha('B'), askedByName: false)));
    }

    [Fact]
    public void An_untrusted_certificate_that_merely_carries_the_home_name_is_not_accepted()
    {
        var trust = new NasTrust { HomeName = Home.Name };
        var forged = Certs.SelfSigned() with { DnsNames = [Home.Name] };

        Assert.False(trust.Accepts(forged));
    }

    [Fact]
    public void The_http_handler_gets_the_same_answers_from_the_raw_certificate()
    {
        using var certificate = SelfSigned("synology");
        var trust = new NasTrust();

        Assert.True(trust.Accepts(certificate, SslPolicyErrors.None));
        Assert.False(trust.Accepts(null, SslPolicyErrors.RemoteCertificateNotAvailable));
        Assert.False(trust.Accepts(certificate, SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch));

        trust.Pin(Convert.ToHexString(SHA256.HashData(certificate.RawData)));

        Assert.True(trust.Accepts(certificate, SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch));
    }

    // ----- reading a certificate -----------------------------------------------------

    [Fact]
    public void A_self_signed_certificate_is_described_as_what_it_is()
    {
        using var certificate = SelfSigned("synology", "synology", "diskstation.local");

        var served = TlsCertificateProbe.Describe(
            certificate, SslPolicyErrors.RemoteCertificateChainErrors | SslPolicyErrors.RemoteCertificateNameMismatch);

        Assert.Equal("synology", served.Subject);
        Assert.Equal(new[] { "synology", "diskstation.local" }, served.DnsNames);
        Assert.Equal("synology", served.Issuer);
        Assert.True(served.SelfSigned);
        Assert.False(served.ChainTrusted);
        Assert.False(served.NameMatches);
        Assert.False(served.IsTrusted);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(certificate.RawData)), served.Sha256);
        Assert.Equal(NotBefore, served.NotBefore);
        Assert.Equal(NotAfter, served.NotAfter);
    }

    [Fact]
    public void A_certificate_without_alternative_names_is_valid_for_its_common_name()
    {
        using var certificate = SelfSigned("synology");

        var served = TlsCertificateProbe.Describe(certificate, SslPolicyErrors.RemoteCertificateChainErrors);

        Assert.Equal(new[] { "synology" }, served.DnsNames);
        Assert.True(served.NameMatches);
    }

    [Fact]
    public void An_address_on_the_certificate_counts_as_one_of_its_names()
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=synology", key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Parse("192.0.2.10"));
        request.CertificateExtensions.Add(names.Build());

        using var certificate = request.CreateSelfSigned(NotBefore, NotAfter);

        Assert.Equal(new[] { "192.0.2.10" }, TlsCertificateProbe.Describe(certificate, SslPolicyErrors.None).DnsNames);
    }

    [Fact]
    public void A_certificate_from_an_authority_names_the_organisation_that_signed_it()
    {
        using var authorityKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var authorityRequest = new CertificateRequest("CN=R12, O=Let's Encrypt, C=US", authorityKey, HashAlgorithmName.SHA256);
        authorityRequest.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        using var authority = authorityRequest.CreateSelfSigned(NotBefore.AddYears(-1), NotAfter.AddYears(1));

        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=" + Home.Name, key, HashAlgorithmName.SHA256);
        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName(Home.Name);
        request.CertificateExtensions.Add(names.Build());
        using var certificate = request.Create(authority, NotBefore, NotAfter, [1, 2, 3, 4]);

        var served = TlsCertificateProbe.Describe(certificate, SslPolicyErrors.None);

        Assert.Equal(Home.Name, served.Subject);
        Assert.Equal("Let's Encrypt R12", served.Issuer);
        Assert.True(served.IsFromLetsEncrypt);
        Assert.False(served.SelfSigned);
        Assert.True(served.IsTrusted);
        Assert.True(served.CoversName(Home.Name));
    }

    [Fact]
    public async Task An_address_needs_no_lookup()
    {
        var addresses = await new SystemResolver().ResolveAsync("192.0.2.10", TestContext.Current.CancellationToken);

        Assert.Equal(new[] { IPAddress.Parse("192.0.2.10") }, addresses);
    }

    private static X509Certificate2 SelfSigned(string commonName, params string[] alternativeNames)
    {
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=" + commonName, key, HashAlgorithmName.SHA256);

        if (alternativeNames.Length > 0)
        {
            var names = new SubjectAlternativeNameBuilder();

            foreach (var name in alternativeNames)
            {
                names.AddDnsName(name);
            }

            request.CertificateExtensions.Add(names.Build());
        }

        return request.CreateSelfSigned(NotBefore, NotAfter);
    }
}
