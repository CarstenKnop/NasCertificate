using NasCertificate.Core.Dsm;
using NasCertificate.Core.Nas;
using NasCertificate.Core.Net;
using NasCertificate.Core.Tests.Fakes;
using NasCertificate.Core.Wizard;

namespace NasCertificate.Core.Tests.Wizard.Steps;

public class InstallStepTests
{
    private readonly TestWorld _world = new TestWorld().Issued();

    private FakeNas Nas => _world.Nas;

    private FakeDsm Dsm => _world.Dsm;

    private Task<StepResult> RunAsync() => _world.RunAsync(_world.Install);

    private string[] CertificateCalls() =>
        [.. Dsm.Calls.Where(call => call is "SetDefault" or "MoveServices")];

    private void DsmRedirectsToHttps()
    {
        Nas.HttpLocal = 301;
        Nas.HttpsNamed = 200;
    }

    // ----- the first time ------------------------------------------------------------

    [Fact]
    public async Task The_certificate_is_handed_over_made_the_default_and_seen_from_this_pc()
    {
        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Equal("DSM presents the Let's Encrypt certificate for nas-lan.example.com on port 5001.", result.Message);

        Assert.Equal(new[] { ScriptKind.Inspect, ScriptKind.Deploy }, Nas.Kinds);
        Assert.Equal(new[] { "SetDefault", "MoveServices" }, CertificateCalls());

        var ours = _world.Ours!;
        Assert.True(ours.IsDefault);
        Assert.Equal(new[] { FakeDsm.Desktop, FakeDsm.Ftps }, ours.Services);

        var old = Dsm.Certificates.Single(certificate => certificate.Id == FakeDsm.OldCertificateId);
        Assert.False(old.IsDefault);
        Assert.Empty(old.Services);

        Assert.Equal((Home.Nas.ToString(), 5001, Home.Name), _world.Probe.Probes[^1]);
        Assert.Equal("synology", _world.Settings.Current.PreviousDefaultCertificate);

        Assert.Contains(_world.Session.Changes, change => change.What == "Added the certificate to DSM as \"NAS Certificate - nas-lan.example.com\".");
        Assert.Contains(_world.Session.Changes, change => change.What == "Made \"NAS Certificate - nas-lan.example.com\" DSM's default certificate (before: \"synology\").");

        Assert.Contains("DSM has the certificate: \"NAS Certificate - nas-lan.example.com\".", _world.Report.Successes);
        Assert.Contains("It is DSM's default certificate now.", _world.Report.Successes);
        Assert.Contains("Now using \"NAS Certificate - nas-lan.example.com\": DSM Desktop Service, FTPS.", _world.Report.Infos);
        Assert.Contains(_world.Report.Successes, line => line.StartsWith("DSM presents the new certificate (fingerprint ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_hand_over_is_local_uses_the_one_time_account_and_checks_certificates()
    {
        await RunAsync();

        var script = Nas.Last(ScriptKind.Deploy);

        Assert.Contains("SYNO_SCHEME='http'", script, StringComparison.Ordinal);
        Assert.Contains("SYNO_HOSTNAME='localhost'", script, StringComparison.Ordinal);
        Assert.Contains("SYNO_USE_TEMP_ADMIN=1", script, StringComparison.Ordinal);
        Assert.DoesNotContain("--insecure", script, StringComparison.Ordinal);
        Assert.DoesNotContain(TestSecrets.Password, script, StringComparison.Ordinal);
        Assert.Equal(new DeployTarget("http", "localhost", 5000), _world.Session.Target);
    }

    // ----- again ---------------------------------------------------------------------

    [Fact]
    public async Task A_second_run_finds_everything_in_place_and_changes_nothing()
    {
        var world = new TestWorld().Installed();
        var before = world.Dsm.Certificates.ToArray();

        var result = await world.RunAsync(world.Install);

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Equal(new[] { ScriptKind.Inspect }, world.Nas.Kinds);
        Assert.DoesNotContain("SetDefault", world.Dsm.Calls);
        Assert.DoesNotContain("MoveServices", world.Dsm.Calls);
        Assert.Equal(before, world.Dsm.Certificates);
        Assert.Contains("DSM already has this certificate, and the NAS knows how to hand over the next one.", world.Report.Infos);
        Assert.DoesNotContain(world.Session.Changes, change => change.What.Contains("certificate", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_certificate_the_nas_renewed_and_dsm_does_not_have_yet_is_handed_over_again()
    {
        var world = new TestWorld().Installed();
        world.Nas.WithCertificate(TestSecrets.ApiToken);

        var result = await world.RunAsync(world.Install);

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Equal(1, world.Nas.Count(ScriptKind.Deploy));
        Assert.Equal(world.Nas.CertificateEnd, world.Ours!.ValidTill);
        Assert.DoesNotContain("SetDefault", world.Dsm.Calls);
        Assert.DoesNotContain(world.Session.Changes, change => change.What.StartsWith("Added", StringComparison.Ordinal));
        Assert.Equal("synology", world.Settings.Current.PreviousDefaultCertificate);
    }

    [Fact]
    public async Task The_name_of_the_previous_default_is_remembered_once_and_not_overwritten()
    {
        _world.Settings.With(saved => saved.PreviousDefaultCertificate = "the one before");

        await RunAsync();

        Assert.Equal("the one before", _world.Settings.Current.PreviousDefaultCertificate);
    }

    [Fact]
    public async Task Dsms_own_web_interface_is_moved_over_even_when_it_was_assigned_elsewhere()
    {
        var world = new TestWorld().Installed();
        var old = world.Dsm.Certificates[0];
        var ours = world.Dsm.Certificates[1];

        world.Dsm.Certificates[0] = old with { Services = [FakeDsm.Desktop] };
        world.Dsm.Certificates[1] = ours with { Services = [FakeDsm.Ftps] };

        var result = await world.RunAsync(world.Install);

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Contains(FakeDsm.Desktop, world.Ours!.Services);
        Assert.Contains("Now using \"NAS Certificate - nas-lan.example.com\": DSM Desktop Service.", world.Report.Infos);
    }

    // ----- what has to be there first ------------------------------------------------

    [Fact]
    public async Task Without_a_certificate_on_the_nas_the_step_points_back_to_step_5()
    {
        var world = new TestWorld().Prepared();

        var result = await world.RunAsync(world.Install);

        Assert.Equal(StepOutcome.Failed, result.Outcome);
        Assert.Equal("There is no certificate for nas-lan.example.com on the NAS yet. Run step 5 again.", result.Message);
        Assert.Equal(0, world.Nas.Count(ScriptKind.Deploy));
    }

    [Fact]
    public async Task Without_a_way_to_its_own_dsm_the_step_points_back_to_step_4()
    {
        Nas.HttpLocal = 301;

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Failed, result.Outcome);
        Assert.StartsWith("The NAS cannot reach its own DSM any more.", result.Message, StringComparison.Ordinal);
        Assert.Equal(0, Nas.Count(ScriptKind.Deploy));
    }

    // ----- over HTTPS ----------------------------------------------------------------

    [Fact]
    public async Task The_very_first_hand_over_over_https_may_skip_the_check_of_the_old_certificate()
    {
        DsmRedirectsToHttps();

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);

        var script = Nas.Last(ScriptKind.Deploy);
        Assert.Contains("SYNO_SCHEME='https'", script, StringComparison.Ordinal);
        Assert.Contains("SYNO_HOSTNAME='nas-lan.example.com'", script, StringComparison.Ordinal);
        Assert.Contains("--insecure", script, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Once_dsm_presents_a_trusted_certificate_no_hand_over_skips_the_check()
    {
        var world = new TestWorld().Installed();
        world.Nas.HttpLocal = 301;
        world.Nas.HttpsNamed = 200;

        var result = await world.RunAsync(world.Install);

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.DoesNotContain("--insecure", world.Nas.Last(ScriptKind.Deploy), StringComparison.Ordinal);
        Assert.Equal(new DeployTarget("https", Home.Name, 5001), world.Nas.ConfiguredTarget);
    }

    [Fact]
    public async Task What_the_nas_stores_for_renewals_never_skips_the_check()
    {
        DsmRedirectsToHttps();

        await RunAsync();

        // The switch is on the command line of this one run; it is not among the settings
        // the hook saves for the scheduled runs.
        var script = Nas.Last(ScriptKind.Deploy);
        Assert.DoesNotContain("SYNO_INSECURE", script, StringComparison.Ordinal);
        Assert.DoesNotContain("HTTPS_INSECURE", script, StringComparison.Ordinal);
        Assert.DoesNotContain("--insecure", NasScripts.RenewalTask, StringComparison.Ordinal);
        Assert.DoesNotContain("--insecure", NasScripts.ForceRenewal(Home.Name), StringComparison.Ordinal);
    }

    // ----- when DSM or the client says no --------------------------------------------

    [Fact]
    public async Task A_hand_over_the_client_reports_as_failed_is_explained()
    {
        Nas.DeployExit = 1;
        Nas.DeploySays.Add("[Thu Dec 10 20:34:01 UTC 2026] Unable to authenticate to http://localhost:5000 - check your username & password.");

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Failed, result.Outcome);
        Assert.Contains("could not sign in to its own DSM", result.Message, StringComparison.Ordinal);
        Assert.Contains("Unable to authenticate", result.Detail, StringComparison.Ordinal);
        Assert.Empty(CertificateCalls());
        Assert.Null(_world.Ours);
    }

    [Fact]
    public async Task A_hand_over_that_fails_for_a_reason_nobody_knows_points_to_the_log()
    {
        Nas.DeployExit = 1;

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Failed, result.Outcome);
        Assert.StartsWith("DSM did not take the certificate.", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Success_is_believed_only_when_dsm_lists_the_certificate()
    {
        Nas.OnDeployed = null;

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Failed, result.Outcome);
        Assert.Contains("reported success, but DSM does not list a certificate \"NAS Certificate - nas-lan.example.com\"", result.Message, StringComparison.Ordinal);
        Assert.Empty(CertificateCalls());
    }

    [Fact]
    public async Task When_dsm_will_not_make_it_the_default_the_person_is_told_where_to_tick()
    {
        Dsm.SetDefaultFailure = FakeDsm.Refusal("SYNO.Core.Certificate.CRT");

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Failed, result.Outcome);
        Assert.Contains("Please do it by hand - DSM, Control Panel, Security, Certificate", result.Message, StringComparison.Ordinal);
        Assert.Contains("Then press Retry.", result.Message, StringComparison.Ordinal);
        Assert.False(_world.Ours!.IsDefault);
        Assert.DoesNotContain(_world.Session.Changes, change => change.What.StartsWith("Made", StringComparison.Ordinal));
    }

    [Fact]
    public async Task After_the_tick_was_set_by_hand_the_retry_goes_through()
    {
        Dsm.SetDefaultFailure = FakeDsm.Refusal("SYNO.Core.Certificate.CRT");
        await RunAsync();

        // The person does what the message says; DSM moves the services along.
        var old = Dsm.Certificates[0];
        var ours = Dsm.Certificates[1];
        Dsm.Certificates[0] = old with { IsDefault = false, Services = [] };
        Dsm.Certificates[1] = ours with { IsDefault = true, Services = [FakeDsm.Desktop, FakeDsm.Ftps] };

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Equal(1, Nas.Count(ScriptKind.Deploy));
    }

    [Fact]
    public async Task A_connection_that_drops_while_dsm_restarts_its_web_server_is_not_a_failure()
    {
        Dsm.SetDefaultFailure = new HttpRequestException("The connection was closed.");
        Dsm.ListCertificateFailures.Enqueue(new HttpRequestException("Connection refused."));

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.True(_world.Ours!.IsDefault);
        Assert.Contains("The connection dropped while DSM switched certificates: The connection was closed.", _world.Report.Details);
    }

    [Fact]
    public async Task A_session_that_ended_is_not_mistaken_for_a_refusal()
    {
        Dsm.SetDefaultFailure = FakeDsm.SessionLost("SYNO.Core.Certificate.CRT", "set");

        var failure = await Assert.ThrowsAsync<DsmException>(RunAsync);

        Assert.True(failure.IsSessionLost);
    }

    [Fact]
    public async Task Services_dsm_will_not_move_are_named_and_the_step_goes_on()
    {
        Dsm.MoveFailure = FakeDsm.Refusal("SYNO.Core.Certificate.Service");

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Contains(
            _world.Report.Warnings,
            line => line.StartsWith("DSM did not let the wizard move these services to the new certificate: DSM Desktop Service, FTPS.", StringComparison.Ordinal));
    }

    // ----- the proof -----------------------------------------------------------------

    [Fact]
    public async Task The_step_waits_while_dsm_restarts_and_does_not_answer()
    {
        await _world.WithShellOpenedByTheWizardAsync();
        var before = _world.Timeline.Delays;

        for (var i = 0; i < 3; i++)
        {
            _world.Probe.Failures.Enqueue(new CertificateProbeException("Connection refused."));
        }

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Equal(3, _world.Timeline.Delays - before);
    }

    [Fact]
    public async Task A_dsm_that_keeps_presenting_the_old_certificate_is_a_failure_after_two_minutes()
    {
        await _world.WithShellOpenedByTheWizardAsync();
        var before = _world.Timeline.Elapsed;
        _world.Probe.Serve = (_, _) => Certs.SelfSigned();

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Failed, result.Outcome);
        Assert.StartsWith("DSM still presents another certificate (for synology, from Synology Inc.).", result.Message, StringComparison.Ordinal);
        Assert.Equal(TimeSpan.FromSeconds(120), _world.Timeline.Elapsed - before);
    }

    [Fact]
    public async Task A_dsm_that_never_answers_again_is_a_failure_that_says_so()
    {
        for (var i = 0; i < 60; i++)
        {
            _world.Probe.Failures.Enqueue(new CertificateProbeException("Connection refused."));
        }

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Failed, result.Outcome);
        Assert.Equal("DSM did not answer on port 5001 after the change. Give it a minute and retry.", result.Message);
    }

    [Fact]
    public async Task Before_step_1_the_step_says_so()
    {
        var world = new TestWorld();
        world.Session.HomeName = Home.Name;

        var failure = await Assert.ThrowsAsync<NeedsYouException>(() => world.RunAsync(world.Install));

        Assert.Contains("step 1", failure.Message, StringComparison.Ordinal);
    }
}
