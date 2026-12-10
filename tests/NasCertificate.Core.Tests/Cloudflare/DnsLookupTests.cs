using System.Net;
using NasCertificate.Core.Cloudflare;
using NasCertificate.Core.Tests.Fakes;

namespace NasCertificate.Core.Tests.Cloudflare;

public class DnsLookupTests
{
    private const string NameServers = """
        {
          "Status": 0, "TC": false, "RD": true, "RA": true, "AD": false, "CD": false,
          "Question": [{ "name": "example.com", "type": 2 }],
          "Answer": [
            { "name": "Example.com.", "type": 2, "TTL": 86400, "data": "Ada.NS.Cloudflare.com." },
            { "name": "example.com", "type": 2, "TTL": 86400, "data": "bob.ns.cloudflare.com." }
          ]
        }
        """;

    private const string NoSuchName = """
        {
          "Status": 3,
          "Question": [{ "name": "nothing.example.com", "type": 1 }],
          "Authority": [{ "name": "example.com", "type": 6, "TTL": 1800, "data": "ada.ns.cloudflare.com. dns.cloudflare.com. 1 10000 2400 604800 1800" }]
        }
        """;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ----- reading the resolver's reply ----------------------------------------------

    [Fact]
    public void Parse_reads_the_answers_in_lower_case_without_the_trailing_dot()
    {
        var answer = DohDnsLookup.Parse(NameServers);

        Assert.Equal(0, answer.Status);
        Assert.Equal(
            new[]
            {
                new DnsRecord("example.com", DnsAnswer.TypeNs, "ada.ns.cloudflare.com"),
                new DnsRecord("example.com", DnsAnswer.TypeNs, "bob.ns.cloudflare.com")
            },
            answer.Records);
    }

    [Fact]
    public void Parse_of_a_name_that_does_not_exist_has_the_status_and_no_records()
    {
        var answer = DohDnsLookup.Parse(NoSuchName);

        Assert.Equal(3, answer.Status);
        Assert.Empty(answer.Records);
    }

    [Fact]
    public void Parse_skips_incomplete_answers_and_copes_with_a_missing_status()
    {
        var answer = DohDnsLookup.Parse(
            "{\"Answer\":[{\"name\":\"a.example.com\"},{\"data\":\"192.0.2.1\"},{\"name\":\"b.example.com\",\"data\":\"192.0.2.2\"}]}");

        Assert.Equal(-1, answer.Status);
        Assert.Equal(new[] { new DnsRecord("b.example.com", 0, "192.0.2.2") }, answer.Records);
    }

    [Fact]
    public void OfType_picks_the_records_of_one_kind()
    {
        var answer = new DnsAnswer(
            0,
            [
                new DnsRecord("nas-lan.example.com", DnsAnswer.TypeCname, "tunnel.example.net"),
                new DnsRecord("tunnel.example.net", DnsAnswer.TypeA, "192.0.2.1"),
                new DnsRecord("tunnel.example.net", DnsAnswer.TypeA, "192.0.2.2")
            ]);

        Assert.Equal(2, answer.OfType(DnsAnswer.TypeA).Count());
        Assert.Single(answer.OfType(DnsAnswer.TypeCname));
        Assert.Empty(answer.OfType(DnsAnswer.TypeNs));
    }

    [Fact]
    public async Task Query_asks_Cloudflares_resolver_for_json()
    {
        var handler = new StubHttpHandler().Enqueue(HttpStatusCode.OK, NameServers, "application/dns-json");
        var log = new RecordingLog();
        var dns = new DohDnsLookup(handler.CreateClient(), log);

        var answer = await dns.QueryAsync("example.com", "NS", Ct);

        Assert.Equal(2, answer.Records.Count);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("https://cloudflare-dns.com/dns-query?name=example.com&type=NS", request.Uri.AbsoluteUri);
        Assert.Equal("application/dns-json", request.Header("Accept"));
        Assert.Contains("NS example.com -> status 0, 2 record(s)", Assert.Single(log.Entries).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Query_fails_when_the_resolver_does()
    {
        var handler = new StubHttpHandler().Enqueue(HttpStatusCode.ServiceUnavailable, "{}");
        var dns = new DohDnsLookup(handler.CreateClient(), new RecordingLog());

        await Assert.ThrowsAsync<HttpRequestException>(() => dns.QueryAsync("example.com", "NS", Ct));
    }

    // ----- finding the zone ----------------------------------------------------------

    [Fact]
    public async Task The_zone_is_found_by_asking_from_the_name_upward()
    {
        var dns = new FakeDnsLookup().WithCloudflareZone("example.com");

        var zone = await new ZoneFinder(dns).FindAsync("nas.home.example.com", Ct);

        Assert.NotNull(zone);
        Assert.Equal("example.com", zone.Zone);
        Assert.Equal(new[] { "ada.ns.cloudflare.com", "bob.ns.cloudflare.com" }, zone.NameServers);
        Assert.Equal(
            new[] { ("nas.home.example.com", "NS"), ("home.example.com", "NS"), ("example.com", "NS") },
            dns.Queries);
    }

    [Fact]
    public async Task The_search_stops_at_the_first_zone_it_meets()
    {
        var dns = new FakeDnsLookup().WithCloudflareZone("home.example.com").WithCloudflareZone("example.com");

        var zone = await new ZoneFinder(dns).FindAsync("nas.home.example.com", Ct);

        Assert.Equal("home.example.com", zone?.Zone);
        Assert.Equal(2, dns.Queries.Count);
    }

    [Fact]
    public async Task A_name_that_is_itself_the_zone_is_found_with_one_question()
    {
        var dns = new FakeDnsLookup().WithCloudflareZone("example.com");

        var zone = await new ZoneFinder(dns).FindAsync("example.com", Ct);

        Assert.Equal("example.com", zone?.Zone);
        Assert.Single(dns.Queries);
    }

    [Theory]
    [InlineData("nas-lan.example.com", 2)]
    [InlineData("nas.home.example.com", 3)]
    [InlineData("example.com", 1)]
    [InlineData("nas.example.co.uk", 3)]
    public async Task The_bare_top_level_domain_is_never_asked_about(string name, int expectedQuestions)
    {
        var dns = new FakeDnsLookup();

        var zone = await new ZoneFinder(dns).FindAsync(name, Ct);

        Assert.Null(zone);
        Assert.Equal(expectedQuestions, dns.Queries.Count);
        Assert.All(dns.Queries, query => Assert.Contains('.', query.Name));
        Assert.All(dns.Queries, query => Assert.Equal("NS", query.Type));
    }

    [Fact]
    public async Task Name_servers_reported_for_a_different_name_do_not_make_a_zone()
    {
        var dns = new FakeDnsLookup()
            .With("nas-lan.example.com", "NS", new DnsRecord("example.com", DnsAnswer.TypeNs, "ada.ns.cloudflare.com"))
            .With("example.com", "NS", new DnsRecord("example.com", DnsAnswer.TypeCname, "elsewhere.example.org"));

        var zone = await new ZoneFinder(dns).FindAsync("nas-lan.example.com", Ct);

        Assert.Null(zone);
    }

    [Fact]
    public async Task The_zone_name_is_matched_whatever_its_case()
    {
        var dns = new FakeDnsLookup()
            .With("example.com", "NS", new DnsRecord("EXAMPLE.COM", DnsAnswer.TypeNs, "ada.ns.cloudflare.com"));

        var zone = await new ZoneFinder(dns).FindAsync("nas-lan.example.com", Ct);

        Assert.Equal("example.com", zone?.Zone);
    }

    [Theory]
    [InlineData(new[] { "ada.ns.cloudflare.com", "bob.ns.cloudflare.com" }, true)]
    [InlineData(new[] { "ADA.NS.CLOUDFLARE.COM" }, true)]
    [InlineData(new[] { "ada.ns.cloudflare.com", "ns1.example.net" }, false)]
    [InlineData(new[] { "ns1.example.net", "ns2.example.net" }, false)]
    [InlineData(new[] { "ada.ns.cloudflare.com.example.net" }, false)]
    [InlineData(new[] { "ns.cloudflare.com" }, false)]
    [InlineData(new string[0], false)]
    public void A_zone_is_on_Cloudflare_only_when_all_of_its_name_servers_are_Cloudflares(string[] servers, bool expected)
    {
        Assert.Equal(expected, new ZoneInfo("example.com", servers).IsOnCloudflare);
    }

    // ----- what a name points to ----------------------------------------------------

    [Fact]
    public async Task A_name_nobody_answers_for_does_not_exist()
    {
        var dns = new FakeDnsLookup();

        var found = await new ZoneFinder(dns).AddressesAsync("nas-lan.example.com", Ct);

        Assert.False(found.Exists);
        Assert.Empty(found.Addresses);
        Assert.Null(found.Alias);
        Assert.Equal(new[] { ("nas-lan.example.com", "A"), ("nas-lan.example.com", "AAAA") }, dns.Queries);
    }

    [Fact]
    public async Task Both_kinds_of_address_are_collected_and_none_twice()
    {
        var dns = new FakeDnsLookup()
            .With(
                "nas-lan.example.com",
                "A",
                new DnsRecord("nas-lan.example.com", DnsAnswer.TypeA, "192.0.2.10"),
                new DnsRecord("nas-lan.example.com", DnsAnswer.TypeA, "192.0.2.10"),
                new DnsRecord("nas-lan.example.com", DnsAnswer.TypeA, "192.0.2.11"))
            .With("nas-lan.example.com", "AAAA", new DnsRecord("nas-lan.example.com", DnsAnswer.TypeAaaa, "2001:db8::10"));

        var found = await new ZoneFinder(dns).AddressesAsync("nas-lan.example.com", Ct);

        Assert.True(found.Exists);
        Assert.Null(found.Alias);
        Assert.Equal(
            new[] { IPAddress.Parse("192.0.2.10"), IPAddress.Parse("192.0.2.11"), IPAddress.Parse("2001:db8::10") },
            found.Addresses);
    }

    [Fact]
    public async Task An_alias_is_reported_with_the_addresses_it_leads_to()
    {
        var dns = new FakeDnsLookup()
            .With(
                "nas.example.com",
                "A",
                new DnsRecord("nas.example.com", DnsAnswer.TypeCname, "tunnel.example.net"),
                new DnsRecord("tunnel.example.net", DnsAnswer.TypeA, "203.0.113.9"));

        var found = await new ZoneFinder(dns).AddressesAsync("nas.example.com", Ct);

        Assert.True(found.Exists);
        Assert.Equal("tunnel.example.net", found.Alias);
        Assert.Equal(new[] { IPAddress.Parse("203.0.113.9") }, found.Addresses);
    }

    [Fact]
    public async Task An_alias_that_leads_nowhere_still_means_the_name_exists()
    {
        var dns = new FakeDnsLookup()
            .With("nas.example.com", "A", new DnsRecord("nas.example.com", DnsAnswer.TypeCname, "gone.example.net"));

        var found = await new ZoneFinder(dns).AddressesAsync("nas.example.com", Ct);

        Assert.True(found.Exists);
        Assert.Empty(found.Addresses);
    }

    // ----- who may issue a certificate -----------------------------------------------

    [Fact]
    public async Task Without_any_list_every_authority_may_issue()
    {
        var dns = new FakeDnsLookup();

        Assert.Null(await new ZoneFinder(dns).FindCaaObstacleAsync("nas-lan.example.com", "example.com", Ct));
        Assert.Equal(new[] { ("nas-lan.example.com", "CAA"), ("example.com", "CAA") }, dns.Queries);
    }

    [Fact]
    public async Task A_list_with_lets_encrypt_on_it_is_no_obstacle()
    {
        var dns = new FakeDnsLookup().With(
            "example.com",
            "CAA",
            Caa("example.com", "0 issue \"pki.goog\""),
            Caa("example.com", "0 issue \"letsencrypt.org\""),
            Caa("example.com", "0 issuewild \"pki.goog\""));

        Assert.Null(await new ZoneFinder(dns).FindCaaObstacleAsync("nas-lan.example.com", "example.com", Ct));
    }

    [Fact]
    public async Task A_list_without_lets_encrypt_is_an_obstacle_and_names_where_it_is()
    {
        var dns = new FakeDnsLookup().With("example.com", "CAA", Caa("example.com", "0 issue \"pki.goog\""));

        Assert.Equal("example.com", await new ZoneFinder(dns).FindCaaObstacleAsync("nas-lan.example.com", "example.com", Ct));
    }

    [Fact]
    public async Task The_nearest_list_counts_and_the_ones_above_it_are_not_asked_for()
    {
        var dns = new FakeDnsLookup()
            .With("nas-lan.example.com", "CAA", Caa("nas-lan.example.com", "0 issue \"letsencrypt.org; validationmethods=dns-01\""))
            .With("example.com", "CAA", Caa("example.com", "0 issue \"pki.goog\""));

        Assert.Null(await new ZoneFinder(dns).FindCaaObstacleAsync("nas-lan.example.com", "example.com", Ct));
        Assert.Equal(new[] { ("nas-lan.example.com", "CAA") }, dns.Queries);
    }

    [Fact]
    public async Task A_list_that_forbids_everybody_is_an_obstacle()
    {
        var dns = new FakeDnsLookup().With("nas-lan.example.com", "CAA", Caa("nas-lan.example.com", "0 issue \";\""));

        Assert.Equal("nas-lan.example.com", await new ZoneFinder(dns).FindCaaObstacleAsync("nas-lan.example.com", "example.com", Ct));
    }

    [Fact]
    public async Task Records_that_only_speak_about_wildcards_or_reports_decide_nothing()
    {
        var dns = new FakeDnsLookup().With(
            "example.com",
            "CAA",
            Caa("example.com", "0 issuewild \"pki.goog\""),
            Caa("example.com", "0 iodef \"mailto:security\""));

        Assert.Null(await new ZoneFinder(dns).FindCaaObstacleAsync("nas-lan.example.com", "example.com", Ct));
    }

    [Fact]
    public async Task Records_reported_for_another_name_are_not_this_names_list()
    {
        // What a resolver returns when the name is an alias: the target's records.
        var dns = new FakeDnsLookup().With("nas-lan.example.com", "CAA", Caa("elsewhere.example.net", "0 issue \"pki.goog\""));

        Assert.Null(await new ZoneFinder(dns).FindCaaObstacleAsync("nas-lan.example.com", "example.com", Ct));
    }

    [Theory]
    [InlineData("0 issue \"letsencrypt.org\"", "letsencrypt.org")]
    [InlineData("0 issue \"letsencrypt.org; validationmethods=dns-01\"", "letsencrypt.org")]
    [InlineData("128 ISSUE \"LetsEncrypt.org\"", "LetsEncrypt.org")]
    [InlineData("0 issue \";\"", "")]
    [InlineData("0 issuewild \"letsencrypt.org\"", null)]
    [InlineData("0 iodef \"mailto:security\"", null)]
    [InlineData("nonsense", null)]
    [InlineData("", null)]
    public void The_authority_is_read_from_an_issue_record_only(string data, string? expected)
    {
        Assert.Equal(expected, ZoneFinder.ParseCaaIssuer(data));
    }

    private static DnsRecord Caa(string name, string data) => new(name, DnsAnswer.TypeCaa, data);
}
