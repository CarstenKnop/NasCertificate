using NasCertificate.Core.Cloudflare;

namespace NasCertificate.Core.Tests.Cloudflare;

public class HomeNameTests
{
    [Theory]
    [InlineData("nas-lan.example.com", "nas-lan.example.com")]
    [InlineData("  NAS-LAN.Example.COM  ", "nas-lan.example.com")]
    [InlineData("nas-lan.example.com.", "nas-lan.example.com")]
    [InlineData("https://nas-lan.example.com:5001/#/signin", "nas-lan.example.com")]
    [InlineData("nas-lan.example.com:5001", "nas-lan.example.com")]
    [InlineData("nas-lan.example.com/webman/index.cgi", "nas-lan.example.com")]
    [InlineData("nas.home.example.co.uk", "nas.home.example.co.uk")]
    [InlineData("n4s.example.com", "n4s.example.com")]
    public void A_name_is_accepted_however_it_was_typed_or_pasted(string typed, string expected)
    {
        Assert.True(HomeName.TryNormalize(typed, out var name, out var error), error);
        Assert.Equal(expected, name);
        Assert.Equal(string.Empty, error);
    }

    [Theory]
    [InlineData(null, "Type the name")]
    [InlineData("", "Type the name")]
    [InlineData("   ", "Type the name")]
    [InlineData("https://", "Type the name")]
    [InlineData("nas", "must include your domain")]
    [InlineData("*.example.com", "wildcard is not needed")]
    [InlineData("nas..example.com", "two dots in a row")]
    [InlineData(".nas.example.com", "two dots in a row")]
    [InlineData("-nas.example.com", "is not allowed")]
    [InlineData("nas-.example.com", "is not allowed")]
    [InlineData("nas_lan.example.com", "is not allowed")]
    [InlineData("nas lan.example.com", "is not allowed")]
    [InlineData("näs.example.com", "is not allowed")]
    [InlineData("192.0.2.10", "looks like an IP address")]
    [InlineData("nas.local", "exists only inside your home")]
    [InlineData("nas.lan", "exists only inside your home")]
    [InlineData("nas.home", "exists only inside your home")]
    [InlineData("nas.internal", "exists only inside your home")]
    public void What_cannot_get_a_certificate_is_refused_with_the_reason(string? typed, string reason)
    {
        Assert.False(HomeName.TryNormalize(typed, out var name, out var error));
        Assert.Equal(string.Empty, name);
        Assert.Contains(reason, error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_part_of_more_than_63_characters_is_refused()
    {
        Assert.True(HomeName.TryNormalize(new string('a', 63) + ".example.com", out _, out _));

        Assert.False(HomeName.TryNormalize(new string('a', 64) + ".example.com", out _, out var error));
        Assert.Contains("at most 63 characters", error, StringComparison.Ordinal);
    }

    [Fact]
    public void A_name_of_more_than_253_characters_is_refused()
    {
        var label = new string('a', 60);
        var name = string.Join('.', label, label, label, label, "example.com");

        Assert.True(name.Length > HomeName.MaxLength);
        Assert.False(HomeName.TryNormalize(name, out _, out var error));
        Assert.Contains("at most 253 characters", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("nas-lan.example.com", "example.com", 1)]
    [InlineData("nas.home.example.com", "example.com", 2)]
    [InlineData("example.com", "example.com", 0)]
    public void The_depth_below_the_zone_is_counted_in_labels(string name, string zone, int expected)
    {
        Assert.Equal(expected, HomeName.DepthBelow(name, zone));
    }

    [Fact]
    public void The_proof_is_looked_for_one_label_in_front_of_the_name()
    {
        Assert.Equal("_acme-challenge.nas-lan.example.com", HomeName.ChallengeName("nas-lan.example.com"));
    }

    [Fact]
    public void The_name_and_its_parents_are_listed_nearest_first_down_to_the_zone()
    {
        Assert.Equal(
            new[] { "nas.home.example.com", "home.example.com", "example.com" },
            HomeName.SelfAndParents("nas.home.example.com", "example.com"));

        Assert.Equal(new[] { "example.com" }, HomeName.SelfAndParents("example.com", "example.com"));
    }
}
