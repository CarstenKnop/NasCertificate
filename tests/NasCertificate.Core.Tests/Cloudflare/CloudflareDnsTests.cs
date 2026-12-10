using System.Net;
using NasCertificate.Core.Cloudflare;
using NasCertificate.Core.Tests.Fakes;

namespace NasCertificate.Core.Tests.Cloudflare;

public class CloudflareDnsTests
{
    private const string Api = "https://api.cloudflare.com/client/v4/";

    private const string RecordJson =
        """
        { "id": "rec-1", "type": "A", "name": "NAS-LAN.example.com", "content": "192.0.2.10", "proxied": false, "ttl": 1,
          "comment": "NAS Certificate: home-only name for the NAS (DNS only - do not proxy)" }
        """;

    private readonly StubHttpHandler _http = new();
    private readonly RecordingLog _log = new();
    private readonly CloudflareDnsClient _client;

    public CloudflareDnsTests() => _client = new CloudflareDnsClient(_http.CreateClient(), _log);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Ok(string result) => "{ \"success\": true, \"errors\": [], \"result\": " + result + " }";

    private static string Error(int code, string message) =>
        "{ \"success\": false, \"errors\": [{ \"code\": " + code + ", \"message\": \"" + message + "\" }], \"result\": null }";

    // ----- the token as text ---------------------------------------------------------

    [Fact]
    public void A_pasted_token_loses_the_quotes_and_spaces_around_it()
    {
        Assert.True(CloudflareToken.TryValidate("  \"" + TestSecrets.ApiToken + "\"\r\n", out var token, out var error));
        Assert.Equal(TestSecrets.ApiToken, token);
        Assert.Equal(string.Empty, error);
    }

    [Fact]
    public void An_account_owned_token_is_accepted_and_recognised()
    {
        Assert.True(CloudflareToken.TryValidate(TestSecrets.AccountToken, out var token, out _));
        Assert.True(CloudflareToken.IsAccountOwned(token));
        Assert.False(CloudflareToken.IsAccountOwned(TestSecrets.ApiToken));
    }

    [Theory]
    [InlineData(null, "Paste the API token")]
    [InlineData("  ", "Paste the API token")]
    [InlineData("too-short", "does not look like a Cloudflare API token")]
    [InlineData("abcdefghijklmnopqrstuvwxyz0123456789 abcd", "does not look like a Cloudflare API token")]
    [InlineData("abcdefghijklmnopqrstuvwxyz0123456789'; rm", "does not look like a Cloudflare API token")]
    [InlineData("abcdefghijklmnopqrstuvwxyz0123456789$(id)", "does not look like a Cloudflare API token")]
    public void What_is_no_token_is_refused(string? pasted, string reason)
    {
        Assert.False(CloudflareToken.TryValidate(pasted, out _, out var error));
        Assert.Contains(reason, error, StringComparison.Ordinal);
    }

    [Fact]
    public void The_global_api_key_is_refused_because_it_can_do_everything()
    {
        Assert.False(CloudflareToken.TryValidate("cfk_" + new string('a', 40), out _, out var error));
        Assert.Contains("Global API Key", error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("0123456789abcdef0123456789abcdef", true)]
    [InlineData("  0123456789ABCDEF0123456789ABCDEF ", true)]
    [InlineData("0123456789abcdef0123456789abcde", false)]
    [InlineData("0123456789abcdef0123456789abcdefa", false)]
    [InlineData("0123456789abcdef0123456789abcdeg", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void A_zone_id_is_32_hexadecimal_digits(string? pasted, bool expected)
    {
        Assert.Equal(expected, CloudflareToken.TryValidateZoneId(pasted, out var zoneId));

        if (expected)
        {
            Assert.Equal("0123456789abcdef0123456789abcdef", zoneId);
        }
    }

    [Fact]
    public void The_pages_the_wizard_opens_are_on_cloudflares_dashboard()
    {
        Assert.StartsWith("https://dash.cloudflare.com/", CloudflareToken.PrefilledTokenUrl, StringComparison.Ordinal);
        Assert.StartsWith("https://dash.cloudflare.com/", CloudflareToken.ZoneOverviewUrl, StringComparison.Ordinal);
        Assert.Equal("dash.cloudflare.com", new Uri(CloudflareToken.PrefilledTokenUrl).Host);
        Assert.Contains("dns", CloudflareToken.PrefilledTokenUrl, StringComparison.Ordinal);
    }

    // ----- the record's marker -------------------------------------------------------

    [Theory]
    [InlineData("NAS Certificate: home-only name for the NAS (DNS only - do not proxy)", true)]
    [InlineData("nas certificate - edited by hand", true)]
    [InlineData("my own record", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void A_record_is_the_wizards_when_its_comment_starts_with_the_marker(string? comment, bool expected)
    {
        var record = new CloudflareRecord("rec-1", "A", Home.Name, "192.0.2.10", Proxied: false, 1, comment);

        Assert.Equal(expected, HomeRecord.IsOurs(record));
    }

    [Fact]
    public void The_comment_fits_cloudflares_limit_and_starts_with_the_marker()
    {
        Assert.True(HomeRecord.Comment.Length <= 100);
        Assert.StartsWith(HomeRecord.Marker, HomeRecord.Comment, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("A", true)]
    [InlineData("AAAA", true)]
    [InlineData("CNAME", true)]
    [InlineData("TXT", false)]
    [InlineData("MX", false)]
    [InlineData("CAA", false)]
    public void Only_records_that_give_a_name_an_address_compete_for_it(string type, bool expected)
    {
        Assert.Equal(expected, new CloudflareRecord("rec-1", type, Home.Name, "x", false, 1, null).IsAddressLike);
    }

    // ----- asking Cloudflare ---------------------------------------------------------

    [Fact]
    public async Task Verifying_sends_the_token_as_a_bearer_and_accepts_an_active_one()
    {
        _http.Enqueue(HttpStatusCode.OK, Ok("{ \"id\": \"abc\", \"status\": \"active\" }"));

        await _client.VerifyTokenAsync(TestSecrets.ApiToken, Ct);

        var request = Assert.Single(_http.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(Api + "user/tokens/verify", request.Uri.AbsoluteUri);
        Assert.Equal("Bearer " + TestSecrets.ApiToken, request.Header("Authorization"));
    }

    [Fact]
    public async Task A_token_cloudflare_does_not_know_is_reported_with_cloudflares_own_words()
    {
        _http.Enqueue(HttpStatusCode.Unauthorized, Error(1000, "Invalid API Token"));

        var failure = await Assert.ThrowsAsync<CloudflareApiException>(() => _client.VerifyTokenAsync(TestSecrets.ApiToken, Ct));

        Assert.Equal(CloudflareFailure.InvalidToken, failure.Failure);
        Assert.Contains("Invalid API Token", failure.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(TestSecrets.ApiToken, failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_token_that_is_switched_off_is_not_accepted()
    {
        _http.Enqueue(HttpStatusCode.OK, Ok("{ \"id\": \"abc\", \"status\": \"disabled\" }"));

        var failure = await Assert.ThrowsAsync<CloudflareApiException>(() => _client.VerifyTokenAsync(TestSecrets.ApiToken, Ct));

        Assert.Equal(CloudflareFailure.InvalidToken, failure.Failure);
        Assert.Contains("disabled", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_zone_is_looked_up_by_name()
    {
        _http.Enqueue(HttpStatusCode.OK, Ok("[{ \"id\": \"" + Home.ZoneId + "\", \"name\": \"example.com\", \"status\": \"active\" }]"));

        var zone = await _client.FindZoneAsync(TestSecrets.ApiToken, "example.com", Ct);

        Assert.Equal(new CloudflareZone(Home.ZoneId, "example.com", "active"), zone);
        Assert.Equal(Api + "zones?name=example.com", Assert.Single(_http.Requests).Uri.AbsoluteUri);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.Unauthorized)]
    public async Task A_token_that_may_not_list_zones_gives_no_zone_instead_of_an_error(HttpStatusCode status)
    {
        _http.Enqueue(status, Error(9109, "Unauthorized to access requested resource"));

        Assert.Null(await _client.FindZoneAsync(TestSecrets.ApiToken, "example.com", Ct));
    }

    [Fact]
    public async Task A_zone_with_another_name_is_not_the_zone()
    {
        _http.Enqueue(HttpStatusCode.OK, Ok("[{ \"id\": \"" + Home.OtherZoneId + "\", \"name\": \"example.org\", \"status\": \"active\" }]"));

        Assert.Null(await _client.FindZoneAsync(TestSecrets.ApiToken, "example.com", Ct));
    }

    [Fact]
    public async Task The_zone_is_read_by_its_id()
    {
        _http.Enqueue(HttpStatusCode.OK, Ok("{ \"id\": \"" + Home.ZoneId + "\", \"name\": \"example.com\", \"status\": \"active\" }"));

        var zone = await _client.GetZoneAsync(TestSecrets.ApiToken, Home.ZoneId, Ct);

        Assert.Equal("example.com", zone.Name);
        Assert.Equal(Api + "zones/" + Home.ZoneId, Assert.Single(_http.Requests).Uri.AbsoluteUri);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, CloudflareFailure.NotFound)]
    [InlineData(HttpStatusCode.Forbidden, CloudflareFailure.NotPermitted)]
    [InlineData(HttpStatusCode.Unauthorized, CloudflareFailure.NotPermitted)]
    [InlineData(HttpStatusCode.TooManyRequests, CloudflareFailure.Other)]
    [InlineData(HttpStatusCode.InternalServerError, CloudflareFailure.Other)]
    public async Task A_refusal_says_which_kind_it_is(HttpStatusCode status, CloudflareFailure expected)
    {
        _http.Enqueue(status, Error(7003, "Could not route to the zone"));

        var failure = await Assert.ThrowsAsync<CloudflareApiException>(() => _client.GetZoneAsync(TestSecrets.ApiToken, Home.ZoneId, Ct));

        Assert.Equal(expected, failure.Failure);
    }

    [Fact]
    public async Task A_reply_that_is_no_json_is_an_error_with_the_status()
    {
        _http.Enqueue(HttpStatusCode.BadGateway, "<html>Bad gateway</html>", "text/html");

        var failure = await Assert.ThrowsAsync<CloudflareApiException>(() => _client.GetZoneAsync(TestSecrets.ApiToken, Home.ZoneId, Ct));

        Assert.Contains("HTTP 502", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Records_are_listed_for_exactly_one_name()
    {
        _http.Enqueue(
            HttpStatusCode.OK,
            Ok("[" + RecordJson + ", { \"id\": \"rec-2\", \"type\": \"TXT\", \"name\": \"other.example.com\", \"content\": \"x\" }, " +
               "{ \"id\": \"rec-3\", \"type\": \"CNAME\", \"name\": \"nas-lan.example.com.\", \"content\": \"elsewhere.example.net\", \"proxied\": true, \"ttl\": 300, \"comment\": null }]"));

        var records = await _client.ListRecordsAsync(TestSecrets.ApiToken, Home.ZoneId, Home.Name, Ct);

        Assert.Equal(
            new[]
            {
                new CloudflareRecord("rec-1", "A", Home.Name, "192.0.2.10", false, 1, HomeRecord.Comment),
                new CloudflareRecord("rec-3", "CNAME", Home.Name, "elsewhere.example.net", true, 300, null)
            },
            records);

        Assert.Equal(
            Api + "zones/" + Home.ZoneId + "/dns_records?name=nas-lan.example.com&per_page=100",
            Assert.Single(_http.Requests).Uri.AbsoluteUri);
    }

    [Fact]
    public async Task Listing_without_the_permission_says_which_permission_is_missing()
    {
        _http.Enqueue(HttpStatusCode.Forbidden, Error(10000, "Authentication error"));

        var failure = await Assert.ThrowsAsync<CloudflareApiException>(
            () => _client.ListRecordsAsync(TestSecrets.ApiToken, Home.ZoneId, Home.Name, Ct));

        Assert.Equal(CloudflareFailure.NotPermitted, failure.Failure);
        Assert.Contains("DNS - Edit", failure.Message, StringComparison.Ordinal);
        Assert.Contains("Authentication error", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_record_is_created_dns_only_and_marked_as_the_wizards()
    {
        _http.Enqueue(HttpStatusCode.OK, Ok(RecordJson));

        var record = await _client.CreateAddressRecordAsync(TestSecrets.ApiToken, Home.ZoneId, Home.Name, IPAddress.Parse("192.0.2.10"), Ct);

        Assert.True(HomeRecord.IsOurs(record));

        var request = Assert.Single(_http.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(Api + "zones/" + Home.ZoneId + "/dns_records", request.Uri.AbsoluteUri);

        var body = Json.Parse(request.Body!);
        Assert.Equal("A", body.GetProperty("type").GetString());
        Assert.Equal(Home.Name, body.GetProperty("name").GetString());
        Assert.Equal("192.0.2.10", body.GetProperty("content").GetString());
        Assert.Equal(1, body.GetProperty("ttl").GetInt32());
        Assert.False(body.GetProperty("proxied").GetBoolean());
        Assert.Equal(HomeRecord.Comment, body.GetProperty("comment").GetString());
    }

    [Fact]
    public async Task An_ipv6_address_makes_an_aaaa_record()
    {
        _http.Enqueue(HttpStatusCode.OK, Ok(RecordJson));

        await _client.CreateAddressRecordAsync(TestSecrets.ApiToken, Home.ZoneId, Home.Name, IPAddress.Parse("fd00::20"), Ct);

        Assert.Equal("AAAA", Json.Parse(_http.Requests[0].Body!).GetProperty("type").GetString());
    }

    [Fact]
    public async Task The_wizards_own_record_is_changed_in_place()
    {
        _http.Enqueue(HttpStatusCode.OK, Ok(RecordJson));

        await _client.UpdateAddressRecordAsync(TestSecrets.ApiToken, Home.ZoneId, "rec-1", Home.Name, IPAddress.Parse("192.0.2.10"), Ct);

        var request = Assert.Single(_http.Requests);
        Assert.Equal(HttpMethod.Patch, request.Method);
        Assert.Equal(Api + "zones/" + Home.ZoneId + "/dns_records/rec-1", request.Uri.AbsoluteUri);
        Assert.False(Json.Parse(request.Body!).GetProperty("proxied").GetBoolean());
    }

    [Fact]
    public async Task The_log_says_what_was_asked_and_never_with_which_token_or_for_which_zone()
    {
        _http.Enqueue(HttpStatusCode.OK, Ok("{ \"id\": \"abc\", \"status\": \"active\" }"));
        _http.Enqueue(HttpStatusCode.OK, Ok("[" + RecordJson + "]"));
        _http.Enqueue(HttpStatusCode.Forbidden, Error(10000, "Authentication error"));

        await _client.VerifyTokenAsync(TestSecrets.ApiToken, Ct);
        await _client.ListRecordsAsync(TestSecrets.ApiToken, Home.ZoneId, Home.Name, Ct);
        await Assert.ThrowsAsync<CloudflareApiException>(
            () => _client.CreateAddressRecordAsync(TestSecrets.ApiToken, Home.ZoneId, Home.Name, IPAddress.Parse("192.0.2.10"), Ct));

        Assert.Equal(3, _log.Entries.Count);
        Assert.StartsWith("Verify token: GET -> 200", _log.Entries[0].Message, StringComparison.Ordinal);
        Assert.StartsWith("List records: GET -> 200", _log.Entries[1].Message, StringComparison.Ordinal);
        Assert.StartsWith("Create record: POST -> 403", _log.Entries[2].Message, StringComparison.Ordinal);
        Assert.DoesNotContain(TestSecrets.ApiToken, _log.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(Home.ZoneId, _log.Text, StringComparison.Ordinal);
    }
}
