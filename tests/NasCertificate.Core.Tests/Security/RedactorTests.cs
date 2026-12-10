using NasCertificate.Core.Security;
using NasCertificate.Core.Tests.Fakes;

namespace NasCertificate.Core.Tests.Security;

public class RedactorTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Nothing_in_gives_nothing_out(string? text)
    {
        Assert.Equal(string.Empty, Redactor.Redact(text));
    }

    [Theory]
    [InlineData("Read the SSH switch: SYNO.Core.Terminal.get -> ok in 12 ms")]
    [InlineData("Step 3 of 8 started: Create the DNS record")]
    [InlineData("nas-lan.example.com points to the NAS at 192.0.2.10 (DNS only).")]
    [InlineData("First contact: the certificate's fingerprint (3F:A1:0C:77:52:9E:D4:18) is remembered.")]
    [InlineData("Create the scheduled task: SYNO.Core.TaskScheduler.Root.create -> error 105 in 40 ms")]
    [InlineData("{\"success\":false,\"error\":{\"code\":105}}")]
    [InlineData("The zone 0123456789abcdef0123456789abcdef belongs to example.com.")]
    [InlineData("Cloudflare accepts the token (#1a2b3c4d).")]
    public void An_ordinary_line_passes_untouched(string line)
    {
        Assert.Equal(line, Redactor.Redact(line));
    }

    [Fact]
    public void A_json_web_token_is_masked()
    {
        Assert.Equal("auth failed for " + Redactor.Mask, Redactor.Redact("auth failed for " + TestSecrets.JsonWebToken));
    }

    [Fact]
    public void A_bearer_header_keeps_its_word_and_loses_its_token()
    {
        var line = Redactor.Redact("Authorization: Bearer " + TestSecrets.ApiToken);

        Assert.Equal("Authorization: Bearer " + Redactor.Mask, line);
    }

    [Fact]
    public void A_bare_api_token_is_masked_by_its_shape()
    {
        var line = Redactor.Redact("Cloudflare said: unknown token " + TestSecrets.ApiToken + " (code 1000)");

        Assert.Equal("Cloudflare said: unknown token " + Redactor.Mask + " (code 1000)", line);
    }

    [Theory]
    [InlineData("account=alex&passwd=open sesame&format=sid", "account=alex&passwd=[hidden] sesame&format=sid")]
    [InlineData("account=alex&passwd=opensesame&format=sid", "account=alex&passwd=[hidden]&format=sid")]
    [InlineData("api=SYNO.Core.Terminal&_sid=abcDEF123", "api=SYNO.Core.Terminal&_sid=[hidden]")]
    [InlineData("otp_code=123456", "otp_code=[hidden]")]
    [InlineData("Cookie: id=1; did=xyz789", "Cookie: id=1; did=[hidden]")]
    [InlineData("X-SYNO-TOKEN header, synotoken=abcd.efgh", "X-SYNO-TOKEN header, synotoken=[hidden]")]
    [InlineData("SynoConfirmPWToken=\"abc def\"", "SynoConfirmPWToken=[hidden]")]
    [InlineData("CF_Token='abc-def_123'", "CF_Token=[hidden]")]
    [InlineData("export CF_Key=abc123", "export CF_Key=[hidden]")]
    [InlineData("SAVED_SYNO_PASSWORD='two words'", "SAVED_SYNO_PASSWORD=[hidden]")]
    public void A_value_assigned_to_a_name_that_means_secret_is_masked(string line, string expected)
    {
        Assert.Equal(expected, Redactor.Redact(line));
    }

    [Fact]
    public void A_secret_inside_a_json_reply_is_masked_and_the_rest_stays_readable()
    {
        var line = Redactor.Redact("{\"data\":{\"sid\":\"abc123\",\"synotoken\":\"def456\",\"account\":\"alex\"},\"success\":true}");

        Assert.Equal("{\"data\":{\"sid\":\"[hidden]\",\"synotoken\":\"[hidden]\",\"account\":\"alex\"},\"success\":true}", line);
    }

    [Fact]
    public void A_private_key_is_masked_as_a_whole()
    {
        var line = Redactor.Redact("the key file holds\n" + TestSecrets.PrivateKey + "\nand nothing else");

        Assert.Equal("the key file holds\n" + Redactor.Mask + "\nand nothing else", line);
    }

    [Fact]
    public void A_private_key_that_arrives_line_by_line_is_masked_line_by_line()
    {
        var lines = TestSecrets.PrivateKey.Split('\n').Select(Redactor.Redact).ToArray();

        Assert.All(lines, line => Assert.Equal(Redactor.Mask, line));
    }

    [Fact]
    public void A_long_base64_run_is_masked_whatever_it_is()
    {
        var body = string.Concat(Enumerable.Repeat("AAAA/BBBB+", 7));

        Assert.Equal("body: " + Redactor.Mask, Redactor.Redact("body: " + body + "=="));
    }

    [Fact]
    public void A_fingerprint_names_a_secret_without_giving_it_away()
    {
        var first = Redactor.Fingerprint(TestSecrets.ApiToken);
        var second = Redactor.Fingerprint(TestSecrets.OtherApiToken);

        Assert.Matches("^#[0-9a-f]{8}$", first);
        Assert.Equal(first, Redactor.Fingerprint(TestSecrets.ApiToken));
        Assert.NotEqual(first, second);
        Assert.DoesNotContain(first[1..], TestSecrets.ApiToken, StringComparison.OrdinalIgnoreCase);
    }
}
