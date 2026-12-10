using NasCertificate.Core.Cloudflare;
using NasCertificate.Core.Tests.Fakes;
using NasCertificate.Core.Wizard;

namespace NasCertificate.Core.Tests.Wizard.Steps;

public class RecordStepTests
{
    private readonly TestWorld _world = new TestWorld().Named();

    private FakeCloudflare Cloudflare => _world.Cloudflare;

    private Task<StepResult> RunAsync() => _world.RunAsync(_world.Record);

    private Task<StepResult> RunWithTokenAsync(string? token = null)
    {
        _world.Session.CloudflareToken = token ?? TestSecrets.ApiToken;
        return RunAsync();
    }

    // ----- the token -----------------------------------------------------------------

    [Fact]
    public async Task Without_a_token_the_step_asks_for_one_and_asks_cloudflare_nothing()
    {
        var result = await RunAsync();

        Assert.Equal(StepOutcome.NeedsInput, result.Outcome);
        Assert.Equal("Create a Cloudflare API token for example.com and paste it here.", result.Message);
        Assert.True(_world.Session.TokenRequired);
        Assert.Empty(Cloudflare.Calls);
    }

    [Fact]
    public async Task Something_that_is_no_token_is_thrown_away_and_asked_for_again()
    {
        var result = await RunWithTokenAsync("too short");

        Assert.Equal(StepOutcome.NeedsInput, result.Outcome);
        Assert.Null(_world.Session.CloudflareToken);
        Assert.True(_world.Session.TokenRequired);
        Assert.Empty(Cloudflare.Calls);
    }

    [Fact]
    public async Task A_token_cloudflare_does_not_know_is_thrown_away_and_asked_for_again()
    {
        var result = await RunWithTokenAsync(TestSecrets.OtherApiToken);

        Assert.Equal(StepOutcome.NeedsInput, result.Outcome);
        Assert.Equal("Cloudflare does not accept this token.", result.Message);
        Assert.Null(_world.Session.CloudflareToken);
        Assert.True(_world.Session.TokenRequired);
        Assert.Empty(Cloudflare.Records);
    }

    [Fact]
    public async Task The_token_is_shown_and_logged_only_as_a_fingerprint()
    {
        await RunWithTokenAsync("  " + TestSecrets.ApiToken + "\n");

        Assert.Equal(TestSecrets.ApiToken, _world.Session.CloudflareToken);
        Assert.DoesNotContain(TestSecrets.ApiToken, _world.Report.Text, StringComparison.Ordinal);
        Assert.Contains(_world.Report.Infos, line => line.StartsWith("Cloudflare accepts the token (", StringComparison.Ordinal));
        Assert.DoesNotContain(TestSecrets.ApiToken, _world.Secrets.Scrub("token " + TestSecrets.ApiToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_token_that_belongs_to_an_account_is_tested_by_using_it()
    {
        var result = await RunWithTokenAsync(TestSecrets.AccountToken);

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.DoesNotContain("Verify", Cloudflare.Calls);
    }

    // ----- creating ------------------------------------------------------------------

    [Fact]
    public async Task A_free_name_gets_one_record_dns_only_pointing_at_the_nas()
    {
        var result = await RunWithTokenAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Equal(
            "nas-lan.example.com points to the NAS at " + Home.Nas + " (DNS only). From the internet this address leads nowhere.",
            result.Message);

        var record = Assert.Single(Cloudflare.Records);
        Assert.Equal("A", record.Type);
        Assert.Equal(Home.Name, record.Name);
        Assert.Equal(Home.Nas.ToString(), record.Content);
        Assert.False(record.Proxied);
        Assert.True(HomeRecord.IsOurs(record));

        Assert.Equal(new[] { "Verify", "FindZone", "ListRecords", "Create" }, Cloudflare.Calls);

        Assert.Equal(Home.ZoneId, _world.Session.ZoneId);
        Assert.Equal(Home.ZoneId, _world.Settings.Current.ZoneId);
        Assert.Equal(Home.Name, _world.Settings.Current.RecordName);
        Assert.False(_world.Session.TokenRequired);

        var change = Assert.Single(_world.Session.Changes);
        Assert.StartsWith("Created the DNS record nas-lan.example.com -> ", change.What, StringComparison.Ordinal);
        Assert.Contains("delete the A record nas-lan.example.com", change.Undo, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_token_stays_in_memory_for_the_step_that_hands_it_to_the_nas()
    {
        await RunWithTokenAsync();

        Assert.Equal(TestSecrets.ApiToken, _world.Session.CloudflareToken);
    }

    [Fact]
    public async Task The_step_waits_until_public_dns_shows_the_record()
    {
        Cloudflare.OnPublished = null;
        _world.Timeline.OnDelay = () =>
        {
            if (_world.Timeline.Delays == 4)
            {
                _world.Dns.WithAddress(Home.Name, Home.Nas.ToString());
            }
        };

        var result = await RunWithTokenAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Equal(4, _world.Timeline.Delays);
        Assert.Equal(TimeSpan.FromSeconds(12), _world.Timeline.Elapsed);
    }

    [Fact]
    public async Task A_record_that_never_shows_up_is_a_failure_that_can_be_retried()
    {
        Cloudflare.OnPublished = null;

        var result = await RunWithTokenAsync();

        Assert.Equal(StepOutcome.Failed, result.Outcome);
        Assert.Contains("public DNS does not answer with " + Home.Nas + " for nas-lan.example.com yet", result.Message, StringComparison.Ordinal);
        Assert.Equal(TimeSpan.FromSeconds(90), _world.Timeline.Elapsed);
        Assert.Single(Cloudflare.Records);

        // The retry finds the wizard's own record and creates no second one.
        _world.Dns.WithAddress(Home.Name, Home.Nas.ToString());

        var again = await RunAsync();

        Assert.Equal(StepOutcome.Done, again.Outcome);
        Assert.Single(Cloudflare.Records);
    }

    // ----- what is there already -----------------------------------------------------

    [Fact]
    public async Task The_wizards_own_record_that_is_right_is_left_as_it_is()
    {
        Cloudflare.Add("A", Home.Name, Home.Nas.ToString(), proxied: false, HomeRecord.Comment);
        _world.Dns.WithAddress(Home.Name, Home.Nas.ToString());

        var result = await RunWithTokenAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.DoesNotContain("Create", Cloudflare.Calls);
        Assert.DoesNotContain("Update", Cloudflare.Calls);
        Assert.Empty(_world.Session.Changes);
        Assert.Contains("The record is there already, as this wizard created it.", _world.Report.Infos);
    }

    [Fact]
    public async Task The_wizards_own_record_follows_the_nas_to_a_new_address()
    {
        var before = Cloudflare.Add("A", Home.Name, Home.Other.ToString(), proxied: false, HomeRecord.Comment);

        var result = await RunWithTokenAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);

        var record = Assert.Single(Cloudflare.Records);
        Assert.Equal(before.Id, record.Id);
        Assert.Equal(Home.Nas.ToString(), record.Content);
        Assert.Contains("Update", Cloudflare.Calls);
        Assert.DoesNotContain("Create", Cloudflare.Calls);
        Assert.StartsWith("Updated the wizard's DNS record", Assert.Single(_world.Session.Changes).What, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_wizards_own_record_that_somebody_proxied_is_made_dns_only_again()
    {
        Cloudflare.Add("A", Home.Name, Home.Nas.ToString(), proxied: true, HomeRecord.Comment);

        var result = await RunWithTokenAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.False(Assert.Single(Cloudflare.Records).Proxied);
        Assert.Contains(", proxied).", Assert.Single(_world.Session.Changes).What, StringComparison.Ordinal);
    }

    public static TheoryData<string, string, string, bool, string?> ForeignRecords => new()
    {
        // The name the public site lives at: proxied, protected, somebody else's.
        { "proxied", "A", "203.0.113.9", true, null },
        { "another address", "A", "203.0.113.9", false, "my own record" },
        { "an alias", "CNAME", "tunnel.example.net", true, null },
        { "IPv6", "AAAA", "2001:db8::10", false, null },

        // Even one that is exactly what the wizard would create: it did not create it.
        { "the same address", "A", "", false, null },
        { "the same address with a comment", "A", "", false, "made by hand" }
    };

    [Theory]
    [MemberData(nameof(ForeignRecords))]
    public async Task A_record_the_wizard_did_not_create_is_never_touched_and_the_name_is_refused(
        string which, string type, string content, bool proxied, string? comment)
    {
        Assert.NotEmpty(which);

        var foreign = Cloudflare.Add(type, Home.Name, content.Length > 0 ? content : Home.Nas.ToString(), proxied, comment);
        _world.Dns.WithAddress(Home.Name, Home.Nas.ToString());

        var result = await RunWithTokenAsync();

        Assert.Equal(StepOutcome.Failed, result.Outcome);
        Assert.Contains("already has a record at Cloudflare that this wizard did not create", result.Message, StringComparison.Ordinal);
        Assert.Contains("It is left untouched. Go back to step 2 and choose another name", result.Message, StringComparison.Ordinal);

        Assert.Equal(foreign, Assert.Single(Cloudflare.Records));
        Assert.DoesNotContain("Create", Cloudflare.Calls);
        Assert.DoesNotContain("Update", Cloudflare.Calls);
        Assert.Empty(_world.Session.Changes);
        Assert.Equal(string.Empty, _world.Settings.Current.RecordName);
    }

    [Fact]
    public async Task The_wizards_record_next_to_a_foreign_one_is_not_touched_either()
    {
        var ours = Cloudflare.Add("A", Home.Name, Home.Other.ToString(), proxied: false, HomeRecord.Comment);
        var foreign = Cloudflare.Add("A", Home.Name, "203.0.113.9", proxied: true);

        var result = await RunWithTokenAsync();

        Assert.Equal(StepOutcome.Failed, result.Outcome);
        Assert.Contains("type A, proxied through Cloudflare, and 1 more", result.Message, StringComparison.Ordinal);
        Assert.Equal(new[] { ours, foreign }, Cloudflare.Records);
    }

    [Fact]
    public async Task Records_of_other_kinds_under_the_same_name_do_not_stand_in_the_way()
    {
        Cloudflare.Add("TXT", Home.Name, "some note");

        var result = await RunWithTokenAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Equal(2, Cloudflare.Records.Count);
    }

    [Fact]
    public async Task Records_of_other_names_are_not_even_looked_at()
    {
        var site = Cloudflare.Add("A", "nas.example.com", "203.0.113.9", proxied: true);

        var result = await RunWithTokenAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Contains(site, Cloudflare.Records);
        Assert.Equal(2, Cloudflare.Records.Count);
    }

    // ----- the zone ------------------------------------------------------------------

    [Fact]
    public async Task A_token_that_cannot_look_the_domain_up_leads_to_a_question_for_the_zone_id()
    {
        Cloudflare.MayListZones = false;

        var result = await RunWithTokenAsync();

        Assert.Equal(StepOutcome.NeedsInput, result.Outcome);
        Assert.Contains("Paste the Zone ID of example.com", result.Message, StringComparison.Ordinal);
        Assert.True(_world.Session.ZoneIdRequired);
        Assert.Equal(TestSecrets.ApiToken, _world.Session.CloudflareToken);
        Assert.Empty(Cloudflare.Records);
    }

    [Fact]
    public async Task With_the_zone_id_typed_the_record_is_created()
    {
        Cloudflare.MayListZones = false;
        _world.Session.ZoneIdInput = " " + Home.ZoneId.ToUpperInvariant() + " ";

        var result = await RunWithTokenAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.False(_world.Session.ZoneIdRequired);
        Assert.Equal(Home.ZoneId, _world.Session.ZoneId);
        Assert.Single(Cloudflare.Records);
    }

    [Fact]
    public async Task The_zone_id_of_another_domain_is_refused()
    {
        Cloudflare.Zones.Add(new CloudflareZone(Home.OtherZoneId, "example.org", "active"));
        _world.Session.ZoneIdInput = Home.OtherZoneId;

        var result = await RunWithTokenAsync();

        Assert.Equal(StepOutcome.NeedsInput, result.Outcome);
        Assert.Equal("That Zone ID belongs to example.org, not to example.com. Paste the Zone ID of example.com.", result.Message);
        Assert.True(_world.Session.ZoneIdRequired);
        Assert.Empty(Cloudflare.Records);
    }

    [Fact]
    public async Task A_zone_id_cloudflare_does_not_know_is_asked_for_again()
    {
        _world.Session.ZoneIdInput = Home.OtherZoneId;

        var result = await RunWithTokenAsync();

        Assert.Equal(StepOutcome.NeedsInput, result.Outcome);
        Assert.True(_world.Session.ZoneIdRequired);
    }

    [Fact]
    public async Task The_zone_id_from_an_earlier_run_is_used_when_the_token_cannot_look_it_up()
    {
        Cloudflare.MayListZones = false;
        _world.Settings.With(saved => saved.ZoneId = Home.ZoneId);

        var result = await RunWithTokenAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Contains("GetZone", Cloudflare.Calls);
    }

    [Fact]
    public async Task A_token_without_the_right_to_edit_records_is_thrown_away_and_asked_for_again()
    {
        Cloudflare.MayEditRecords = false;

        var result = await RunWithTokenAsync();

        Assert.Equal(StepOutcome.NeedsInput, result.Outcome);
        Assert.Null(_world.Session.CloudflareToken);
        Assert.True(_world.Session.TokenRequired);
    }

    // ----- running again -------------------------------------------------------------

    [Fact]
    public async Task A_later_run_finds_everything_in_order_without_asking_for_the_token()
    {
        var world = new TestWorld().Recorded();

        var result = await world.RunAsync(world.Record);

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Equal("nas-lan.example.com points to the NAS at " + Home.Nas + " (DNS only). Nothing had to be changed.", result.Message);
        Assert.Empty(world.Cloudflare.Calls);
        Assert.False(world.Session.TokenRequired);
        Assert.Equal(Home.ZoneId, world.Session.ZoneId);
        Assert.Empty(world.Session.Changes);
    }

    [Fact]
    public async Task A_later_run_asks_for_the_token_when_public_dns_no_longer_agrees()
    {
        var world = new TestWorld().Recorded();
        world.Dns.WithAddress(Home.Name, Home.Other.ToString());

        var result = await world.RunAsync(world.Record);

        Assert.Equal(StepOutcome.NeedsInput, result.Outcome);
        Assert.True(world.Session.TokenRequired);
        Assert.Empty(world.Cloudflare.Calls);
    }

    [Fact]
    public async Task A_remembered_record_for_another_name_does_not_count()
    {
        _world.Settings.With(saved =>
        {
            saved.RecordName = "storage.example.com";
            saved.ZoneId = Home.ZoneId;
        });
        _world.Dns.WithAddress(Home.Name, Home.Nas.ToString());

        var result = await RunAsync();

        Assert.Equal(StepOutcome.NeedsInput, result.Outcome);
        Assert.True(_world.Session.TokenRequired);
    }

    [Fact]
    public async Task Before_step_2_the_step_says_so()
    {
        var world = new TestWorld().Connected();

        var failure = await Assert.ThrowsAsync<NeedsYouException>(() => world.RunAsync(world.Record));

        Assert.Contains("step 2", failure.Message, StringComparison.Ordinal);
    }
}
