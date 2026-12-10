using System.Net;
using NasCertificate.Core.Net;

namespace NasCertificate.Core.Tests.Net;

public class NasAddressTests
{
    // ----- which addresses are "at home" ---------------------------------------------

    [Theory]
    [InlineData(new byte[] { 10, 0, 0, 1 })]
    [InlineData(new byte[] { 10, 255, 255, 254 })]
    [InlineData(new byte[] { 172, 16, 0, 1 })]
    [InlineData(new byte[] { 172, 31, 255, 254 })]
    [InlineData(new byte[] { 192, 168, 0, 1 })]
    [InlineData(new byte[] { 192, 168, 178, 20 })]
    public void The_ranges_set_aside_for_private_networks_are_private(byte[] address)
    {
        Assert.True(PrivateAddress.IsPrivate(new IPAddress(address)));
        Assert.True(PrivateAddress.IsPrivateV4(new IPAddress(address)));
        Assert.True(PrivateAddress.IsPrivate(new IPAddress(address).MapToIPv6()));
    }

    [Theory]
    [InlineData(new byte[] { 9, 255, 255, 255 })]
    [InlineData(new byte[] { 11, 0, 0, 1 })]
    [InlineData(new byte[] { 172, 15, 255, 255 })]
    [InlineData(new byte[] { 172, 32, 0, 1 })]
    [InlineData(new byte[] { 192, 167, 0, 1 })]
    [InlineData(new byte[] { 192, 169, 0, 1 })]
    [InlineData(new byte[] { 127, 0, 0, 1 })]
    [InlineData(new byte[] { 169, 254, 10, 10 })]
    [InlineData(new byte[] { 100, 64, 0, 1 })]
    [InlineData(new byte[] { 192, 0, 2, 10 })]
    [InlineData(new byte[] { 203, 0, 113, 9 })]
    public void Everything_else_is_not(byte[] address)
    {
        Assert.False(PrivateAddress.IsPrivate(new IPAddress(address)));
        Assert.False(PrivateAddress.IsPrivateV4(new IPAddress(address)));
    }

    [Theory]
    [InlineData("fd00::20", true)]
    [InlineData("fc00::1", true)]
    [InlineData("fe80::1", false)]
    [InlineData("2001:db8::20", false)]
    [InlineData("::1", false)]
    public void Of_the_ipv6_addresses_only_the_unique_local_range_is_private(string address, bool expected)
    {
        Assert.Equal(expected, PrivateAddress.IsPrivate(IPAddress.Parse(address)));
        Assert.False(PrivateAddress.IsPrivateV4(IPAddress.Parse(address)));
    }

    // ----- the endpoint --------------------------------------------------------------

    [Fact]
    public void An_endpoint_knows_its_address_for_requests_and_for_people()
    {
        var endpoint = new NasEndpoint("192.0.2.10", 5001);

        Assert.Equal("https://192.0.2.10:5001/", endpoint.BaseUri.AbsoluteUri);
        Assert.Equal("https://192.0.2.10:5001", endpoint.Display);
        Assert.Equal(IPAddress.Parse("192.0.2.10"), endpoint.Literal);
    }

    [Fact]
    public void An_ipv6_endpoint_gets_its_brackets()
    {
        var endpoint = new NasEndpoint("fd00::20", 5443);

        Assert.Equal("https://[fd00::20]:5443/", endpoint.BaseUri.AbsoluteUri);
        Assert.Equal(IPAddress.Parse("fd00::20"), endpoint.Literal);
    }

    [Fact]
    public void A_named_endpoint_has_no_literal_address()
    {
        Assert.Null(new NasEndpoint("nas.local", 5001).Literal);
    }

    // ----- what a person types -------------------------------------------------------

    [Theory]
    [InlineData("192.0.2.10", "192.0.2.10", 5001)]
    [InlineData("  192.0.2.10  ", "192.0.2.10", 5001)]
    [InlineData("192.0.2.10:5001", "192.0.2.10", 5001)]
    [InlineData("192.0.2.10:5443", "192.0.2.10", 5443)]
    [InlineData("192.0.2.10:443", "192.0.2.10", 443)]
    [InlineData("https://192.0.2.10:5001/", "192.0.2.10", 5001)]
    [InlineData("https://192.0.2.10", "192.0.2.10", 5001)]
    [InlineData("https://192.0.2.10:443", "192.0.2.10", 443)]
    [InlineData("HTTPS://NAS.Local:5001/#/signin", "nas.local", 5001)]
    [InlineData("nas.local", "nas.local", 5001)]
    [InlineData("DiskStation", "diskstation", 5001)]
    [InlineData("nas.local/webman/index.cgi?launchApp=SYNO.SDS.AdminCenter", "nas.local", 5001)]
    [InlineData("http://192.0.2.10:5001", "192.0.2.10", 5001)]
    [InlineData("[fd00::20]:5001", "fd00::20", 5001)]
    [InlineData("https://[fd00::20]", "fd00::20", 5001)]
    public void An_address_is_accepted_however_it_was_copied(string typed, string host, int port)
    {
        Assert.True(NasAddress.TryNormalize(typed, out var endpoint, out var error), error);
        Assert.Equal(new NasEndpoint(host, port), endpoint);
        Assert.Equal(string.Empty, error);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Nothing_typed_asks_for_the_address(string? typed)
    {
        Assert.False(NasAddress.TryNormalize(typed, out _, out var error));
        Assert.StartsWith("Type the address of your NAS", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("192.0.2.10:5000")]
    [InlineData("http://192.0.2.10:5000/")]
    [InlineData("http://192.0.2.10")]
    [InlineData("http://nas.local")]
    public void The_unencrypted_port_is_refused_because_the_password_travels_over_this_connection(string typed)
    {
        Assert.False(NasAddress.TryNormalize(typed, out _, out var error));
        Assert.Contains("unencrypted", error, StringComparison.Ordinal);
        Assert.Contains("5001", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("my nas")]
    [InlineData("ftp://192.0.2.10")]
    [InlineData("https://")]
    [InlineData("192.0.2.10:port")]
    public void What_is_no_address_is_refused_with_an_example(string typed)
    {
        Assert.False(NasAddress.TryNormalize(typed, out _, out var error));
        Assert.Contains("does not look like an address", error, StringComparison.Ordinal);
    }
}
