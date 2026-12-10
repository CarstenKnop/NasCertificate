using NasCertificate.Core.Nas;
using NasCertificate.Core.Net;
using NasCertificate.Core.Tests.Fakes;
using NasCertificate.Core.Wizard;

namespace NasCertificate.Core.Tests.Wizard.Steps;

public class FinishStepTests
{
    private readonly TestWorld _world = new TestWorld().Scheduled();

    private FakeDsm Dsm => _world.Dsm;

    private Task<StepResult> RunAsync() => _world.RunAsync(_world.Finish);

    [Fact]
    public async Task The_nas_is_left_as_it_was_found_and_the_result_is_proven_from_this_pc()
    {
        await _world.WithShellOpenedByTheWizardAsync();
        var shell = _world.Session.Shell!;

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Equal(
            "Done. https://nas-lan.example.com:5001 opens DSM with a trusted certificate - at home, and only at home. The NAS renews it by itself.",
            result.Message);

        // SSH is off again and nothing remembers that it has to be.
        Assert.False(Dsm.Terminal.SshEnabled);
        Assert.False(_world.Settings.Current.SshEnabledByWizard);
        Assert.False(shell.IsConnected);
        Assert.Null(_world.Session.Shell);
        Assert.Contains("SSH on the NAS is switched off again.", _world.Report.Successes);

        // The proof goes by name, the way a browser would.
        Assert.Contains(Home.Name, _world.Resolver.Lookups);
        Assert.Equal((Home.Name, 5001, Home.Name), _world.Probe.Probes[^1]);
        Assert.True(_world.Session.CertificateAtEnd!.IsTrusted);
        Assert.Contains("This PC resolves nas-lan.example.com to " + Home.Nas + ".", _world.Report.Infos);
        Assert.Contains(
            _world.Report.Successes,
            line => line.StartsWith("https://nas-lan.example.com:5001 presents a certificate from Let's Encrypt R12 that this PC trusts, valid until ", StringComparison.Ordinal));

        // Nothing secret is left in memory.
        Assert.False(Dsm.IsSignedIn);
        Assert.Null(_world.Session.Password);
        Assert.Null(_world.Session.CloudflareToken);
        Assert.Contains("Signed out of DSM. The password is forgotten; it was never written anywhere.", _world.Report.Infos);

        Assert.Equal(6, _world.Session.Undo.Count);
        Assert.Contains("\"synology\"", _world.Session.Undo[1].How, StringComparison.Ordinal);
        Assert.Empty(_world.Session.Reminders);
    }

    [Fact]
    public async Task Ssh_that_was_on_before_the_wizard_came_stays_on_and_the_person_is_reminded()
    {
        _world.WithSshAlreadyOn();
        await _world.Access.EnsureShellAsync(_world.Session, new RecordingReporter(), TestContext.Current.CancellationToken);

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.True(Dsm.Terminal.SshEnabled);
        Assert.DoesNotContain("SshOff", Dsm.Calls);
        Assert.Contains("SSH was switched on before the wizard started, so it was left on.", _world.Report.Infos);
        Assert.StartsWith("SSH on the NAS is switched on, as it was before the wizard started.", Assert.Single(_world.Session.Reminders), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ssh_the_wizard_cannot_switch_off_is_said_loudly_and_stays_on_the_list()
    {
        await _world.WithShellOpenedByTheWizardAsync();
        await NasAccess.DropShellAsync(_world.Session);
        Dsm.SetSshFailure = FakeDsm.Refusal("SYNO.Core.Terminal");

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.True(Dsm.Terminal.SshEnabled);
        Assert.True(_world.Settings.Current.SshEnabledByWizard);
        Assert.Contains(_world.Report.Warnings, line => line.StartsWith("SSH on the NAS is still switched on - the wizard could not switch it off.", StringComparison.Ordinal));
        Assert.StartsWith("SSH on the NAS is still switched on. Switch it off: ", Assert.Single(_world.Session.Reminders), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Ssh_left_on_by_a_run_that_was_closed_early_is_switched_off_by_this_one()
    {
        _world.WithSshAlreadyOn();
        _world.Settings.With(saved => saved.SshEnabledByWizard = true);

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.False(Dsm.Terminal.SshEnabled);
        Assert.False(_world.Settings.Current.SshEnabledByWizard);
    }

    [Fact]
    public async Task A_one_time_account_that_is_still_there_is_removed_before_the_shell_closes()
    {
        await _world.WithShellOpenedByTheWizardAsync();
        _world.Nas.LeftoverTemporaryAdministrator = true;

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.False(_world.Nas.LeftoverTemporaryAdministrator);
        Assert.Contains("Removed a leftover temporary account (\"" + AcmeSh.TemporaryAdministrator + "\").", _world.Report.Infos);
    }

    [Fact]
    public async Task Without_an_open_shell_no_new_one_is_opened_just_to_tidy_up()
    {
        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Empty(_world.Nas.Logins);
        Assert.DoesNotContain("SshOn", Dsm.Calls);
    }

    // ----- the name, from this PC ----------------------------------------------------

    [Fact]
    public async Task A_pc_that_cannot_look_the_name_up_is_told_about_rebind_protection()
    {
        _world.Resolver.Knows(Home.Name);

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Failed, result.Outcome);
        Assert.Contains("this PC cannot look up nas-lan.example.com", result.Message, StringComparison.Ordinal);
        Assert.Contains("DNS rebind protection", result.Message, StringComparison.Ordinal);
        Assert.Contains("Add an exception for example.com", result.Message, StringComparison.Ordinal);
        Assert.Equal(TimeSpan.FromSeconds(45), _world.Timeline.Elapsed);

        // The retry still needs the session; nothing was forgotten yet.
        Assert.NotNull(_world.Session.Password);
        Assert.Empty(_world.Session.Undo);
        Assert.Null(_world.Session.CertificateAtEnd);
    }

    [Fact]
    public async Task A_pc_that_gets_another_address_for_the_name_is_told_which()
    {
        _world.Resolver.Knows(Home.Name, Home.Other);

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Failed, result.Outcome);
        Assert.Contains("this PC gets " + Home.Other + " for nas-lan.example.com instead of " + Home.Nas, result.Message, StringComparison.Ordinal);
        Assert.Contains("hosts file", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_name_that_takes_a_moment_to_reach_this_pc_is_waited_for()
    {
        _world.Resolver.First.Enqueue([]);
        _world.Resolver.First.Enqueue([]);

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Equal(2, _world.Timeline.Delays);
    }

    [Fact]
    public async Task One_of_several_answers_being_the_nas_is_enough()
    {
        _world.Resolver.Knows(Home.Name, Home.Other, Home.Nas);

        Assert.Equal(StepOutcome.Done, (await RunAsync()).Outcome);
    }

    // ----- the certificate, from this PC ---------------------------------------------

    [Fact]
    public async Task A_connection_that_fails_is_a_failure_with_the_reason()
    {
        _world.Probe.Failures.Enqueue(new CertificateProbeException("Nothing answered at the address."));

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Failed, result.Outcome);
        Assert.Equal("This PC could not connect to https://nas-lan.example.com:5001. Nothing answered at the address.", result.Message);
        Assert.NotNull(_world.Session.Password);
    }

    [Fact]
    public async Task A_certificate_this_pc_does_not_trust_is_not_a_finished_set_up()
    {
        _world.Probe.Serve = (_, _) => Certs.SelfSigned();

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Failed, result.Outcome);
        Assert.Contains("this PC does not trust what it presents: a certificate for synology from Synology Inc.", result.Message, StringComparison.Ordinal);
        Assert.EndsWith("Run step 6 again.", result.Message, StringComparison.Ordinal);
        Assert.Null(_world.Session.CertificateAtEnd);
        Assert.True(Dsm.IsSignedIn);
    }

    [Fact]
    public async Task A_trusted_certificate_for_another_name_is_not_one_either()
    {
        _world.Probe.Serve = (_, _) => Certs.LetsEncrypt("storage.example.com", Certs.Sha('B'), askedByName: false);

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Failed, result.Outcome);
        Assert.Contains("which is not valid for this name.", result.Message, StringComparison.Ordinal);
    }

    // ----- again ---------------------------------------------------------------------

    [Fact]
    public async Task The_proof_can_be_repeated_after_everything_was_forgotten()
    {
        await RunAsync();
        var signIns = Dsm.SignIns.Count;

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Equal(signIns, Dsm.SignIns.Count);
        Assert.False(Dsm.IsSignedIn);
        Assert.Null(_world.Session.Password);
    }

    [Fact]
    public async Task Before_step_2_the_step_says_so()
    {
        var world = new TestWorld().Connected();

        var failure = await Assert.ThrowsAsync<NeedsYouException>(() => world.RunAsync(world.Finish));

        Assert.Contains("step 2", failure.Message, StringComparison.Ordinal);
    }
}
