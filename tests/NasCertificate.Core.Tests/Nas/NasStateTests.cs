using NasCertificate.Core.Nas;
using NasCertificate.Core.Tests.Fakes;

namespace NasCertificate.Core.Tests.Nas;

public class NasStateTests
{
    private readonly FakeNas _nas = new();

    private NasState Inspect() => NasState.Parse(_nas.Run(NasScripts.Inspect(Home.Name)));

    // ----- what a script left behind -------------------------------------------------

    [Fact]
    public void An_answer_is_a_line_that_starts_with_the_marker_and_the_last_one_counts()
    {
        var result = new ShellResult(0, ["@@stage=download", "some words", "@@stage= unpack ", "@@done"]);

        Assert.Equal("unpack", result.Value("stage"));
        Assert.Equal(new[] { "download", "unpack" }, result.Values("stage"));
        Assert.Null(result.Value("missing"));
        Assert.Empty(result.Values("missing"));
    }

    [Fact]
    public void A_key_is_matched_whole()
    {
        var result = new ShellResult(0, ["@@acme_version=3.1.7", "@@acme_rc=0", "@@conf=1", "@@conf_server=x"]);

        Assert.Null(result.Value("acme"));
        Assert.False(result.Has("acme"));
        Assert.Equal("1", result.Value("conf"));
        Assert.Equal(0, result.Number("acme_rc"));
        Assert.Null(result.Number("acme_version"));
        Assert.Null(result.Number("missing"));
    }

    [Fact]
    public void A_bare_marker_line_counts_as_present()
    {
        var result = new ShellResult(0, ["@@not_root", "@@cert_valid=1"]);

        Assert.True(result.Has("not_root"));
        Assert.True(result.Has("cert_valid"));
        Assert.False(result.Has("done"));
    }

    [Fact]
    public void A_script_ran_to_its_end_only_when_it_said_so()
    {
        Assert.True(new ShellResult(0, ["words", "@@done"]).RanToEnd);
        Assert.False(new ShellResult(0, ["words"]).RanToEnd);
        Assert.False(new ShellResult(0, ["done"]).RanToEnd);
    }

    [Fact]
    public void The_narrative_is_everything_that_is_neither_an_answer_nor_blank()
    {
        var result = new ShellResult(1, ["first", "@@acme_rc=1", "", "   ", "second", "third", "fourth", "  fifth  ", "@@done"]);

        Assert.Equal(new[] { "first", "second", "third", "fourth", "  fifth  " }, result.Narrative);
        Assert.Equal("second | third | fourth | fifth", result.Tail());
        Assert.Equal("fourth | fifth", result.Tail(2));
    }

    [Theory]
    [InlineData("@@done", true)]
    [InlineData("@@key=value", true)]
    [InlineData(" @@key=value", false)]
    [InlineData("user@@host", false)]
    [InlineData("", false)]
    public void Only_a_line_that_starts_with_the_marker_is_an_answer(string line, bool expected)
    {
        Assert.Equal(expected, ShellResult.IsAnswer(line));
    }

    // ----- the NAS as it comes -------------------------------------------------------

    [Fact]
    public void A_fresh_nas_has_the_tools_and_the_internet_and_nothing_of_the_wizards()
    {
        var state = Inspect();

        Assert.True(state.Complete);
        Assert.Equal("7.2.2-72806", state.DsmVersion);
        Assert.Empty(state.MissingTools);
        Assert.Equal(5000, state.HttpPort);
        Assert.Equal(5001, state.HttpsPort);
        Assert.Equal(200, state.HttpLocalStatus);
        Assert.Equal(0, state.HttpsNamedStatus);
        Assert.True(state.ReachesLetsEncrypt);
        Assert.True(state.ReachesCloudflare);
        Assert.True(state.ReachesGitHub);
        Assert.False(state.LeftoverTemporaryAdministrator);

        Assert.Null(state.AcmeVersion);
        Assert.False(state.AcmeInstalled);
        Assert.False(state.HasConfiguration);
        Assert.False(state.CertificateValid);
        Assert.False(state.HasUsableCertificate);
        Assert.False(state.DeployIsConfigured);
        Assert.Equal(string.Empty, state.CertificateSha256);
        Assert.Null(state.CertificateEnd);
        Assert.Null(state.NextRenewal);
        Assert.Equal(string.Empty, state.LastRun);
    }

    [Fact]
    public void An_inspection_that_was_cut_short_is_not_complete()
    {
        _nas.InspectionIsCutShort = true;

        Assert.False(Inspect().Complete);
    }

    [Fact]
    public void Missing_tools_are_named()
    {
        _nas.Tools.Remove("openssl");
        _nas.Tools.Remove("synouser");
        _nas.Tools.Remove("synogroup");

        Assert.Equal(new[] { "openssl", "synouser" }, Inspect().MissingTools);
    }

    [Theory]
    [InlineData(200, true)]
    [InlineData(301, true)]
    [InlineData(0, false)]
    [InlineData(403, false)]
    [InlineData(503, false)]
    public void Lets_encrypt_and_github_are_reached_when_they_answer_properly(int status, bool expected)
    {
        _nas.LetsEncrypt = status;
        _nas.GitHub = status;

        var state = Inspect();

        Assert.Equal(expected, state.ReachesLetsEncrypt);
        Assert.Equal(expected, state.ReachesGitHub);
    }

    [Theory]
    [InlineData(400, true)]
    [InlineData(200, true)]
    [InlineData(0, false)]
    public void Cloudflare_is_reached_when_it_answers_at_all(int status, bool expected)
    {
        _nas.Cloudflare = status;

        Assert.Equal(expected, Inspect().ReachesCloudflare);
    }

    [Theory]
    [InlineData("3.1.7", true)]
    [InlineData("3.1.4", true)]
    [InlineData("3.2.0", true)]
    [InlineData("3.1.3", false)]
    [InlineData("2.9.0", false)]
    [InlineData("garbage", false)]
    public void An_installation_counts_from_the_first_version_that_can_do_what_is_needed(string version, bool expected)
    {
        _nas.AcmeVersion = version;

        Assert.Equal(expected, Inspect().AcmeInstalled);
    }

    // ----- the certificate -----------------------------------------------------------

    [Fact]
    public void After_issuing_the_nas_holds_a_usable_certificate()
    {
        _nas.WithCertificate(TestSecrets.ApiToken);

        var state = Inspect();

        Assert.True(state.HasConfiguration);
        Assert.True(state.CertificateValid);
        Assert.True(state.IsFromLetsEncrypt);
        Assert.True(state.HasUsableCertificate);
        Assert.Equal(_nas.CertificateSha, state.CertificateSha256);
        Assert.Equal(_nas.CertificateEnd, state.CertificateEnd);
        Assert.Equal(_nas.NextRenewal, state.NextRenewal);
        Assert.Equal(Home.ZoneId, state.ConfiguredZone);
        Assert.Equal(8, state.StoredTokenPrint.Length);
        Assert.DoesNotContain(state.StoredTokenPrint, TestSecrets.ApiToken, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_certificate_is_not_usable_when_it_has_expired()
    {
        _nas.WithCertificate(TestSecrets.ApiToken).CertificateValid = false;

        Assert.False(Inspect().HasUsableCertificate);
    }

    [Fact]
    public void A_certificate_is_not_usable_without_a_stored_token_because_it_could_not_be_renewed()
    {
        _nas.WithCertificate(TestSecrets.ApiToken).TokenPrint = string.Empty;

        Assert.False(Inspect().HasUsableCertificate);
    }

    [Theory]
    [InlineData("C = AT, O = ZeroSSL, CN = ZeroSSL RSA Domain Secure Site CA", "https://acme-v02.api.letsencrypt.org/directory")]
    [InlineData("C = US, O = Let's Encrypt, CN = R12", "https://acme.zerossl.com/v2/DV90")]
    [InlineData("C = US, O = (STAGING) Let's Encrypt, CN = (STAGING) Riddling Rhubarb R12", "https://acme-staging-v02.api.letsencrypt.org/directory")]
    public void A_certificate_from_another_authority_is_not_the_one_the_wizard_wants(string issuer, string server)
    {
        _nas.WithCertificate(TestSecrets.ApiToken);
        _nas.CertificateIssuer = issuer;
        _nas.ConfiguredServer = server;

        var state = Inspect();

        // The staging authority is Let's Encrypt by name and by address; it is told apart
        // by nobody trusting it, which the last step finds.
        Assert.Equal(issuer.Contains("STAGING", StringComparison.Ordinal), state.HasUsableCertificate);
    }

    // ----- handing over to DSM -------------------------------------------------------

    [Fact]
    public void Dsm_is_reached_locally_when_it_answers_on_its_unencrypted_port()
    {
        var target = Inspect().ChooseDeployTarget(Home.Name);

        Assert.Equal(new DeployTarget("http", "localhost", 5000), target);
        Assert.False(target!.UsesHomeName);
        Assert.Equal("http://localhost:5000", target.Display);
    }

    [Fact]
    public void Dsm_is_reached_under_the_home_name_when_it_insists_on_https()
    {
        _nas.HttpLocal = 302;
        _nas.HttpsNamed = 200;

        var target = Inspect().ChooseDeployTarget(Home.Name);

        Assert.Equal(new DeployTarget("https", Home.Name, 5001), target);
        Assert.True(target!.UsesHomeName);
    }

    [Fact]
    public void Without_either_way_there_is_no_target()
    {
        _nas.HttpLocal = 302;
        _nas.HttpsNamed = 0;

        Assert.Null(Inspect().ChooseDeployTarget(Home.Name));
    }

    [Fact]
    public void The_deployment_is_configured_once_the_hook_and_its_one_time_account_are_saved()
    {
        _nas.WithCertificate(TestSecrets.ApiToken);
        Assert.False(Inspect().DeployIsConfigured);

        _nas.DeployHook = "synology_dsm,";
        _nas.UsesTemporaryAdministrator = true;
        _nas.ConfiguredTarget = new DeployTarget("http", "localhost", 5000);

        var state = Inspect();

        Assert.True(state.DeployIsConfigured);
        Assert.True(state.DeployTargetIs(new DeployTarget("http", "LOCALHOST", 5000)));
        Assert.False(state.DeployTargetIs(new DeployTarget("https", Home.Name, 5001)));
        Assert.False(state.DeployTargetIs(new DeployTarget("http", "localhost", 5080)));
    }

    [Fact]
    public void A_hook_that_stores_a_password_instead_is_not_what_the_wizard_set_up()
    {
        _nas.WithCertificate(TestSecrets.ApiToken);
        _nas.DeployHook = "synology_dsm";
        _nas.UsesTemporaryAdministrator = false;

        Assert.False(Inspect().DeployIsConfigured);
    }

    // ----- the record of runs --------------------------------------------------------

    [Fact]
    public void The_last_run_is_the_last_line_of_the_record()
    {
        _nas.RecordRun(1);
        _nas.RecordRun(0);

        var run = RenewalRun.Parse(Inspect().LastRun);

        Assert.NotNull(run);
        Assert.Equal(0, run.ExitCode);
        Assert.Equal(_nas.Now, run.When);
        Assert.Equal(TimeSpan.Zero, run.When.Offset);
    }

    [Theory]
    [InlineData("2026-12-10T03:17:02Z exit=0", 0)]
    [InlineData("  2026-12-10T03:17:02Z   exit=1  ", 1)]
    [InlineData("2026-12-10T03:17:02Z exit=-1", -1)]
    public void A_line_of_the_record_holds_the_time_and_the_exit_code(string line, int exit)
    {
        var run = RenewalRun.Parse(line);

        Assert.Equal(new RenewalRun(new DateTimeOffset(2026, 12, 10, 3, 17, 2, TimeSpan.Zero), exit), run);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("exit=0")]
    [InlineData("yesterday exit=0")]
    [InlineData("2026-12-10T03:17:02Z exit=fine")]
    [InlineData("2026-12-10T03:17:02Z code=0")]
    [InlineData("2026-12-10T03:17:02Z exit=0 extra")]
    public void Anything_else_is_no_record_line(string? line)
    {
        Assert.Null(RenewalRun.Parse(line));
    }
}
