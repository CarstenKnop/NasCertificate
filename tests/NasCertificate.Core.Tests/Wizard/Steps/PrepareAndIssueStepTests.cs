using NasCertificate.Core.Nas;
using NasCertificate.Core.Tests.Fakes;
using NasCertificate.Core.Wizard;

namespace NasCertificate.Core.Tests.Wizard.Steps;

public class PrepareStepTests
{
    private readonly TestWorld _world = new TestWorld().Recorded();

    private FakeNas Nas => _world.Nas;

    private Task<StepResult> RunAsync() => _world.RunAsync(_world.Prepare);

    [Fact]
    public async Task A_fresh_nas_gets_ssh_switched_on_is_looked_at_and_gets_the_certificate_client()
    {
        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Equal("The NAS is ready. Installed the certificate client acme.sh " + AcmeSh.Version + ".", result.Message);

        Assert.Equal(new[] { ScriptKind.Inspect, ScriptKind.Install }, Nas.Kinds);
        Assert.True(_world.Dsm.Terminal.SshEnabled);
        Assert.True(_world.Settings.Current.SshEnabledByWizard);
        Assert.Equal(new DeployTarget("http", "localhost", 5000), _world.Session.Target);

        Assert.Equal(2, _world.Session.Changes.Count);
        Assert.StartsWith("Switched on SSH on the NAS", _world.Session.Changes[0].What, StringComparison.Ordinal);
        Assert.Equal(
            "Installed the certificate client acme.sh " + AcmeSh.Version + " on the NAS, in " + AcmeSh.Home + ".",
            _world.Session.Changes[1].What);
        Assert.Equal("With SSH on, as an administrator: sudo rm -rf " + AcmeSh.Home, _world.Session.Changes[1].Undo);

        Assert.Contains("Connected to the NAS as administrator (root).", _world.Report.Infos);
        Assert.Contains("The NAS reaches Let's Encrypt and Cloudflare.", _world.Report.Infos);
        Assert.Contains("The NAS hands over certificates to DSM locally, at http://localhost:5000.", _world.Report.Infos);
        Assert.Contains("Installed to " + AcmeSh.Home + "/acme.sh", _world.Report.Infos);
    }

    [Fact]
    public async Task A_nas_that_has_the_client_already_is_only_looked_at()
    {
        Nas.WithClient();

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Equal("The NAS is ready. The certificate client acme.sh " + AcmeSh.Version + " is installed already.", result.Message);
        Assert.Equal(new[] { ScriptKind.Inspect }, Nas.Kinds);
        Assert.DoesNotContain(_world.Session.Changes, change => change.What.StartsWith("Installed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_client_that_is_too_old_is_replaced()
    {
        Nas.AcmeVersion = "3.0.1";

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Equal(AcmeSh.Version, Nas.AcmeVersion);
        Assert.Equal(1, Nas.Count(ScriptKind.Install));
    }

    [Fact]
    public async Task The_installation_gets_the_time_a_slow_download_needs()
    {
        await RunAsync();

        Assert.Equal(TimeSpan.FromMinutes(6), ((FakeShell)_world.Session.Shell!).Timeouts[^1]);
    }

    [Fact]
    public async Task A_missing_tool_is_named_and_nothing_is_installed()
    {
        Nas.Tools.Remove("openssl");

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Failed, result.Outcome);
        Assert.StartsWith("The NAS lacks a tool the set-up needs: openssl.", result.Message, StringComparison.Ordinal);
        Assert.Equal(0, Nas.Count(ScriptKind.Install));
    }

    [Fact]
    public async Task A_nas_without_a_way_to_lets_encrypt_is_stopped_here_and_not_at_the_certificate()
    {
        Nas.LetsEncrypt = 0;

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Failed, result.Outcome);
        Assert.StartsWith("The NAS cannot reach Let's Encrypt on the internet.", result.Message, StringComparison.Ordinal);
        Assert.Equal(0, Nas.Count(ScriptKind.Install));
    }

    [Fact]
    public async Task A_nas_without_a_way_to_cloudflare_is_stopped_here_too()
    {
        Nas.Cloudflare = 0;

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Failed, result.Outcome);
        Assert.StartsWith("The NAS cannot reach Cloudflare's API on the internet.", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_nas_without_a_way_to_github_cannot_download_the_client()
    {
        Nas.GitHub = 0;

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Failed, result.Outcome);
        Assert.StartsWith("The NAS cannot reach GitHub", result.Message, StringComparison.Ordinal);
        Assert.Equal(0, Nas.Count(ScriptKind.Install));
    }

    [Fact]
    public async Task Github_does_not_matter_when_the_client_is_there()
    {
        Nas.WithClient().GitHub = 0;

        Assert.Equal(StepOutcome.Done, (await RunAsync()).Outcome);
    }

    [Fact]
    public async Task A_dsm_that_redirects_to_https_is_reached_under_the_home_name()
    {
        Nas.WithClient();
        Nas.HttpLocal = 301;
        Nas.HttpsNamed = 200;

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Equal(new DeployTarget("https", Home.Name, 5001), _world.Session.Target);
        Assert.Contains(
            "DSM redirects to HTTPS, so the NAS will hand over certificates at https://nas-lan.example.com:5001.",
            _world.Report.Infos);
    }

    [Fact]
    public async Task A_nas_that_cannot_reach_its_own_dsm_either_way_is_told_what_to_change()
    {
        Nas.HttpLocal = 301;
        Nas.HttpsNamed = 0;

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Failed, result.Outcome);
        Assert.Contains("Automatically redirect HTTP connection to HTTPS for DSM desktop", result.Message, StringComparison.Ordinal);
        Assert.Null(_world.Session.Target);
        Assert.Equal(0, Nas.Count(ScriptKind.Install));
    }

    [Fact]
    public async Task An_account_left_behind_by_an_interrupted_run_is_removed()
    {
        Nas.WithClient().LeftoverTemporaryAdministrator = true;

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.False(Nas.LeftoverTemporaryAdministrator);
        Assert.Equal(new[] { ScriptKind.Inspect, ScriptKind.RemoveTemporaryAdministrator }, Nas.Kinds);
        Assert.Contains(_world.Report.Infos, line => line.StartsWith("Removed the account \"" + AcmeSh.TemporaryAdministrator + "\"", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_account_that_cannot_be_removed_is_pointed_out()
    {
        Nas.WithClient().LeftoverTemporaryAdministrator = true;
        Nas.TemporaryAdministratorCanBeRemoved = false;

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Contains(_world.Report.Warnings, line => line.Contains("could not be removed", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("download", "The download from GitHub failed.")]
    [InlineData("unpack", "The downloaded file could not be unpacked.")]
    [InlineData("install", "The installer did not finish.")]
    public async Task A_failed_installation_says_where_it_stopped(string stage, string expected)
    {
        Nas.InstallFailsAt = stage;

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Failed, result.Outcome);
        Assert.StartsWith(expected, result.Message, StringComparison.Ordinal);
        Assert.Contains("The download failed.", result.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain(_world.Session.Changes, change => change.What.StartsWith("Installed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_installation_that_ends_with_a_version_too_old_is_not_accepted()
    {
        Nas.InstalledVersion = "3.0.1";

        Assert.Equal(StepOutcome.Failed, (await RunAsync()).Outcome);
    }

    [Fact]
    public async Task Running_the_step_again_changes_nothing()
    {
        await RunAsync();
        var changes = _world.Session.Changes.Count;

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Equal(1, Nas.Count(ScriptKind.Install));
        Assert.Single(Nas.Logins);
        Assert.Equal(changes, _world.Session.Changes.Count);
    }

    [Fact]
    public async Task An_account_that_cannot_become_root_stops_the_step_with_the_reason()
    {
        Nas.IsRoot = false;

        var failure = await Assert.ThrowsAsync<NasShellException>(RunAsync);

        Assert.Equal(ShellFailure.RootRefused, failure.Failure);
    }
}

public class IssueStepTests
{
    private readonly TestWorld _world = new TestWorld().Prepared();

    private FakeNas Nas => _world.Nas;

    private Task<StepResult> RunAsync() => _world.RunAsync(_world.Issue);

    private Task<StepResult> RunWithTokenAsync(string? token = null)
    {
        _world.Session.CloudflareToken = token ?? TestSecrets.ApiToken;
        return RunAsync();
    }

    [Fact]
    public async Task The_nas_asks_lets_encrypt_and_this_pc_forgets_the_token()
    {
        var result = await RunWithTokenAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.StartsWith("Let's Encrypt issued the certificate for nas-lan.example.com, valid until ", result.Message, StringComparison.Ordinal);
        Assert.EndsWith("March 2027.", result.Message, StringComparison.Ordinal);

        Assert.Equal(new[] { ScriptKind.Inspect, ScriptKind.Issue, ScriptKind.Inspect }, Nas.Kinds);

        var script = Nas.Last(ScriptKind.Issue);
        Assert.Contains("CF_Token='" + TestSecrets.ApiToken + "'", script, StringComparison.Ordinal);
        Assert.Contains("CF_Zone_ID='" + Home.ZoneId + "'", script, StringComparison.Ordinal);
        Assert.DoesNotContain("--force", script, StringComparison.Ordinal);

        Assert.Null(_world.Session.CloudflareToken);
        Assert.False(_world.Session.TokenRequired);
        Assert.True(_world.Session.Nas!.HasUsableCertificate);

        Assert.Contains(_world.Session.Changes, change => change.What.StartsWith("Stored your Cloudflare API token on the NAS", StringComparison.Ordinal));
        Assert.Contains(_world.Session.Changes, change => change.What.StartsWith("Let's Encrypt issued a certificate for nas-lan.example.com.", StringComparison.Ordinal));

        Assert.Contains("Cert success.", _world.Report.Infos);
        Assert.DoesNotContain(_world.Report.Entries, entry => entry.Message.Contains("BEGIN CERTIFICATE", StringComparison.Ordinal));
        Assert.DoesNotContain(TestSecrets.ApiToken, _world.Report.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(TestSecrets.ApiToken, _world.Log.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Asking_lets_encrypt_gets_the_time_it_can_take()
    {
        await RunWithTokenAsync();

        Assert.Contains(TimeSpan.FromMinutes(10), ((FakeShell)_world.Session.Shell!).Timeouts);
    }

    [Fact]
    public async Task Without_the_token_the_step_asks_for_it_and_asks_lets_encrypt_nothing()
    {
        var result = await RunAsync();

        Assert.Equal(StepOutcome.NeedsInput, result.Outcome);
        Assert.StartsWith("Paste the Cloudflare API token again", result.Message, StringComparison.Ordinal);
        Assert.True(_world.Session.TokenRequired);
        Assert.Equal(0, Nas.Count(ScriptKind.Issue));
    }

    [Fact]
    public async Task Something_that_is_no_token_never_reaches_the_nas()
    {
        var result = await RunWithTokenAsync("pasted the wrong thing");

        Assert.Equal(StepOutcome.NeedsInput, result.Outcome);
        Assert.Null(_world.Session.CloudflareToken);
        Assert.True(_world.Session.TokenRequired);
        Assert.Equal(0, Nas.Count(ScriptKind.Issue));
    }

    [Fact]
    public async Task A_certificate_that_is_there_already_is_not_asked_for_again()
    {
        Nas.WithCertificate(TestSecrets.ApiToken);

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Contains("already holds a valid Let's Encrypt certificate for nas-lan.example.com", result.Message, StringComparison.Ordinal);
        Assert.EndsWith("Nothing had to be requested.", result.Message, StringComparison.Ordinal);
        Assert.Equal(new[] { ScriptKind.Inspect }, Nas.Kinds);
        Assert.DoesNotContain(_world.Session.Changes, change => change.What.Contains("issued", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_same_token_pasted_again_is_not_written_again()
    {
        Nas.WithCertificate(TestSecrets.ApiToken);

        var result = await RunWithTokenAsync(TestSecrets.ApiToken);

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Equal(0, Nas.Count(ScriptKind.SaveToken));
        Assert.Null(_world.Session.CloudflareToken);
    }

    [Fact]
    public async Task Another_token_pasted_in_a_later_run_replaces_the_stored_one()
    {
        Nas.WithCertificate(TestSecrets.ApiToken);
        _world.Cloudflare.ValidTokens.Add(TestSecrets.OtherApiToken);
        var before = Nas.TokenPrint;

        var result = await RunWithTokenAsync(TestSecrets.OtherApiToken);

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Equal(1, Nas.Count(ScriptKind.SaveToken));
        Assert.Equal(0, Nas.Count(ScriptKind.Issue));
        Assert.NotEqual(before, Nas.TokenPrint);
        Assert.Null(_world.Session.CloudflareToken);
        Assert.Contains(_world.Report.Infos, line => line.StartsWith("The NAS now keeps the token you pasted in this run", StringComparison.Ordinal));
        Assert.DoesNotContain(TestSecrets.OtherApiToken, _world.Report.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_certificate_from_another_authority_is_replaced()
    {
        Nas.WithCertificate(TestSecrets.ApiToken);
        Nas.CertificateIssuer = "C = AT, O = ZeroSSL, CN = ZeroSSL RSA Domain Secure Site CA";
        Nas.ConfiguredServer = "https://acme.zerossl.com/v2/DV90";

        var result = await RunWithTokenAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Contains("--force", Nas.Last(ScriptKind.Issue), StringComparison.Ordinal);
        Assert.True(_world.Session.Nas!.IsFromLetsEncrypt);
    }

    [Fact]
    public async Task The_clients_nothing_to_do_counts_when_the_certificate_is_there()
    {
        Nas.Override = (kind, _) =>
        {
            if (kind != ScriptKind.Issue)
            {
                return null;
            }

            Nas.WithCertificate(TestSecrets.ApiToken);
            return new ShellResult(2, ["Skipped, Next renewal time is: 2027-02-08T11:42:07Z", "@@acme_rc=2", "@@done"]);
        };

        Assert.Equal(StepOutcome.Done, (await RunWithTokenAsync()).Outcome);
    }

    [Fact]
    public async Task A_token_cloudflare_refuses_at_the_nas_is_asked_for_again()
    {
        Nas.IssueExit = 1;
        Nas.IssueSays.Add("[Thu Dec 10 20:32:30 UTC 2026] Error add txt for domain:_acme-challenge.nas-lan.example.com");

        var result = await RunWithTokenAsync();

        Assert.Equal(StepOutcome.NeedsInput, result.Outcome);
        Assert.Contains("Cloudflare refused the token", result.Message, StringComparison.Ordinal);
        Assert.Null(_world.Session.CloudflareToken);
        Assert.True(_world.Session.TokenRequired);
        Assert.DoesNotContain(_world.Session.Changes, change => change.What.Contains("issued", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_pause_lets_encrypt_asks_for_is_a_failure_with_the_reason_and_the_token_is_kept_for_the_retry()
    {
        Nas.IssueExit = 1;
        Nas.IssueSays.Add("urn:ietf:params:acme:error:rateLimited: too many certificates already issued");

        var result = await RunWithTokenAsync();

        Assert.Equal(StepOutcome.Failed, result.Outcome);
        Assert.Contains("Let's Encrypt is asking for a pause", result.Message, StringComparison.Ordinal);
        Assert.Contains("rateLimited", result.Detail, StringComparison.Ordinal);
        Assert.Equal(TestSecrets.ApiToken, _world.Session.CloudflareToken);
    }

    [Fact]
    public async Task A_failure_nobody_has_seen_before_is_not_explained_away()
    {
        Nas.IssueExit = 1;
        Nas.IssueSays.Add("Something nobody has seen before.");

        var result = await RunWithTokenAsync();

        Assert.Equal(StepOutcome.Failed, result.Outcome);
        Assert.StartsWith("Let's Encrypt did not issue the certificate.", result.Message, StringComparison.Ordinal);
        Assert.Contains("Something nobody has seen before.", result.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Success_is_believed_only_when_the_certificate_is_really_there()
    {
        Nas.IssueLeavesNothing = true;

        var result = await RunWithTokenAsync();

        Assert.Equal(StepOutcome.Failed, result.Outcome);
        Assert.Contains("reported success, but no valid Let's Encrypt certificate", result.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(_world.Session.Changes, change => change.What.Contains("issued", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Without_the_client_the_step_points_back_to_step_4()
    {
        Nas.AcmeVersion = null;

        var result = await RunWithTokenAsync();

        Assert.Equal(StepOutcome.Failed, result.Outcome);
        Assert.Equal("The certificate client is not installed on the NAS. Run step 4 again.", result.Message);
    }

    [Fact]
    public async Task Without_the_zone_the_step_points_back_to_step_3()
    {
        _world.Session.ZoneId = null;
        _world.Settings.With(saved => saved.ZoneId = string.Empty);

        var result = await RunWithTokenAsync();

        Assert.Equal(StepOutcome.Failed, result.Outcome);
        Assert.Equal("The Cloudflare zone is not known. Run step 3 again.", result.Message);
        Assert.Equal(0, Nas.Count(ScriptKind.Issue));
    }

    [Fact]
    public async Task The_zone_remembered_from_an_earlier_run_is_enough()
    {
        _world.Session.ZoneId = null;

        Assert.Equal(StepOutcome.Done, (await RunWithTokenAsync()).Outcome);
    }
}
