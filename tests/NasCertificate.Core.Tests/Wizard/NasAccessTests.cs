using NasCertificate.Core.Dsm;
using NasCertificate.Core.Nas;
using NasCertificate.Core.Tests.Fakes;
using NasCertificate.Core.Wizard;

namespace NasCertificate.Core.Tests.Wizard;

public class NasAccessTests
{
    private readonly TestWorld _world = new TestWorld().Named();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private NasAccess Access => _world.Access;

    private Task<INasShell> EnsureShellAsync() => Access.EnsureShellAsync(_world.Session, _world.Report, Ct);

    // ----- the DSM session -----------------------------------------------------------

    [Fact]
    public async Task A_live_session_is_used_as_it_is()
    {
        var terminal = await Access.SignedInAsync(_world.Session, Ct);

        Assert.False(terminal.SshEnabled);
        Assert.Empty(_world.Dsm.SignIns);
    }

    [Fact]
    public async Task A_session_that_timed_out_is_renewed_quietly()
    {
        _world.Dsm.TerminalFailures.Enqueue(FakeDsm.SessionLost());

        var terminal = await Access.SignedInAsync(_world.Session, Ct);

        Assert.Equal(22, terminal.SshPort);
        Assert.Equal((Home.Endpoint, Home.Account, TestSecrets.Password, (string?)null), Assert.Single(_world.Dsm.SignIns));
        Assert.True(_world.Dsm.IsSignedIn);
        Assert.DoesNotContain(TestSecrets.Password, _world.Log.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_the_password_in_memory_the_person_is_sent_back_to_step_1()
    {
        _world.Dsm.IsSignedIn = false;
        _world.Session.Password = null;

        var failure = await Assert.ThrowsAsync<NeedsYouException>(() => Access.SignedInAsync(_world.Session, Ct));

        Assert.Contains("step 1", failure.Message, StringComparison.Ordinal);
        Assert.Empty(_world.Dsm.SignIns);
    }

    [Theory]
    [InlineData(SignInFailure.CodeRequired, "new six-digit code")]
    [InlineData(SignInFailure.CodeWrong, "new six-digit code")]
    [InlineData(SignInFailure.WrongNameOrPassword, "could not be renewed: DSM said no.")]
    public async Task A_renewal_dsm_refuses_sends_the_person_back_to_step_1(SignInFailure reason, string expected)
    {
        _world.Dsm.IsSignedIn = false;
        _world.Dsm.SignInFailures.Enqueue(new DsmSignInException(reason, "DSM said no."));

        var failure = await Assert.ThrowsAsync<NeedsYouException>(() => Access.SignedInAsync(_world.Session, Ct));

        Assert.Contains(expected, failure.Message, StringComparison.Ordinal);
        Assert.Contains("step 1", failure.Message, StringComparison.Ordinal);
    }

    // ----- opening the shell ---------------------------------------------------------

    [Fact]
    public async Task With_ssh_off_the_wizard_switches_it_on_and_writes_that_down_first()
    {
        var shell = await EnsureShellAsync();

        Assert.True(shell.IsConnected);
        Assert.Same(shell, _world.Session.Shell);
        Assert.True(_world.Dsm.Terminal.SshEnabled);
        Assert.True(_world.Settings.Current.SshEnabledByWizard);
        Assert.Equal(FakeNas.HostKey, _world.Settings.Current.SshHostKey);

        var change = Assert.Single(_world.Session.Changes);
        Assert.StartsWith("Switched on SSH on the NAS", change.What, StringComparison.Ordinal);
        Assert.Contains("SSH was off. Switched it on for the set-up; the last step switches it off again.", _world.Report.Infos);

        var login = Assert.Single(_world.Nas.Logins);
        Assert.Equal(new ShellLogin(Home.Nas.ToString(), 22, Home.Account, TestSecrets.Password, null), login);
    }

    [Fact]
    public async Task The_obligation_to_switch_ssh_off_is_on_disk_before_the_connection_is_tried()
    {
        _world.Nas.ConnectFailures.Enqueue(new NasShellException(ShellFailure.SignInRefused, "The NAS did not accept the account."));

        await Assert.ThrowsAsync<NasShellException>(EnsureShellAsync);

        Assert.True(_world.Dsm.Terminal.SshEnabled);
        Assert.True(_world.Settings.Current.SshEnabledByWizard);
        Assert.Null(_world.Session.Shell);
    }

    [Fact]
    public async Task Ssh_that_was_already_on_is_used_and_not_claimed()
    {
        _world.WithSshAlreadyOn();

        await EnsureShellAsync();

        Assert.False(_world.Settings.Current.SshEnabledByWizard);
        Assert.Empty(_world.Session.Changes);
        Assert.DoesNotContain("SshOn", _world.Dsm.Calls);
        Assert.Contains("SSH is already switched on on the NAS; it is used as it is and left on.", _world.Report.Infos);
    }

    [Fact]
    public async Task The_ssh_port_dsm_reports_is_the_one_connected_to()
    {
        _world.Dsm.Terminal = new TerminalState(SshEnabled: true, 2222);

        await EnsureShellAsync();

        Assert.Equal(2222, Assert.Single(_world.Nas.Logins).Port);
    }

    [Fact]
    public async Task An_open_shell_is_reused()
    {
        var first = await EnsureShellAsync();
        var second = await EnsureShellAsync();

        Assert.Same(first, second);
        Assert.Single(_world.Nas.Logins);
        Assert.Equal(1, _world.Dsm.Calls.Count(call => call == "SshOn"));
    }

    [Fact]
    public async Task A_shell_that_dropped_is_replaced_and_the_host_key_is_expected_to_be_the_same()
    {
        var first = (FakeShell)await EnsureShellAsync();
        first.Drop();

        var second = await EnsureShellAsync();

        Assert.NotSame(first, second);
        Assert.Equal(2, _world.Nas.Logins.Count);
        Assert.Equal(FakeNas.HostKey, _world.Nas.Logins[1].ExpectedHostKey);
        Assert.Single(_world.Session.Changes);
    }

    [Fact]
    public async Task A_nas_that_shows_another_host_key_than_last_time_is_not_logged_in_to()
    {
        _world.WithSshAlreadyOn();
        _world.Settings.With(saved => saved.SshHostKey = "SHA256:the-key-from-last-time");

        var failure = await Assert.ThrowsAsync<NasShellException>(EnsureShellAsync);

        Assert.Equal(ShellFailure.HostKeyChanged, failure.Failure);
        Assert.Single(_world.Nas.Logins);
        Assert.Equal("SHA256:the-key-from-last-time", _world.Settings.Current.SshHostKey);
    }

    [Fact]
    public async Task When_dsm_will_not_switch_ssh_on_the_person_is_asked_to()
    {
        _world.Dsm.SetSshFailure = FakeDsm.Refusal("SYNO.Core.Terminal");

        var failure = await Assert.ThrowsAsync<NeedsYouException>(EnsureShellAsync);

        Assert.Contains(NasAccess.SshByHand, failure.Message, StringComparison.Ordinal);
        Assert.False(_world.Settings.Current.SshEnabledByWizard);
        Assert.Empty(_world.Nas.Logins);
    }

    [Fact]
    public async Task The_ssh_service_gets_a_moment_to_start_after_it_was_switched_on()
    {
        for (var i = 0; i < 4; i++)
        {
            _world.Nas.ConnectFailures.Enqueue(new NasShellException(ShellFailure.Unreachable, "Nothing answered."));
        }

        await EnsureShellAsync();

        Assert.Equal(5, _world.Nas.Logins.Count);
        Assert.Equal(4, _world.Timeline.Delays);
        Assert.Equal(TimeSpan.FromSeconds(8), _world.Timeline.Elapsed);
    }

    [Fact]
    public async Task A_service_that_was_on_and_does_not_answer_is_given_up_on_soon()
    {
        _world.WithSshAlreadyOn();

        for (var i = 0; i < 5; i++)
        {
            _world.Nas.ConnectFailures.Enqueue(new NasShellException(ShellFailure.Unreachable, "Nothing answered."));
        }

        var failure = await Assert.ThrowsAsync<NasShellException>(EnsureShellAsync);

        Assert.Equal(ShellFailure.Unreachable, failure.Failure);
        Assert.Equal(3, _world.Nas.Logins.Count);
    }

    // ----- running scripts -----------------------------------------------------------

    [Fact]
    public async Task What_a_script_says_is_shown_without_the_clients_date_and_without_certificate_bodies()
    {
        _world.Nas.WithClient();
        var shell = await EnsureShellAsync();
        var report = new RecordingReporter();

        await NasAccess.RunAsync(
            shell, NasScripts.Issue(Home.Name, TestSecrets.ApiToken, Home.ZoneId, force: false), report, TimeSpan.FromMinutes(1), show: true, Ct);

        Assert.Equal(
            new[] { "Using CA: https://acme-v02.api.letsencrypt.org/directory", "Cert success." },
            report.Infos);
        Assert.Empty(report.Details);
    }

    [Fact]
    public async Task What_a_quiet_script_says_goes_to_the_log_only()
    {
        var shell = await EnsureShellAsync();
        var report = new RecordingReporter();
        _world.Nas.RecordRun(0);

        await NasAccess.RunAsync(shell, NasScripts.ReadLastRun(Home.Name), report, TimeSpan.FromMinutes(1), show: false, Ct);

        Assert.Empty(report.Infos);
        Assert.Equal(new[] { "Skipped, Next renewal time is: 2027-02-08T11:42:07Z" }, report.Details);
    }

    [Fact]
    public async Task An_inspection_leaves_its_findings_in_the_session()
    {
        _world.Nas.WithClient();

        var state = await Access.InspectAsync(_world.Session, _world.Report, Ct);

        Assert.True(state.AcmeInstalled);
        Assert.Same(state, _world.Session.Nas);
        Assert.Equal(new[] { ScriptKind.Inspect }, _world.Nas.Kinds);
    }

    [Fact]
    public async Task An_account_that_does_not_become_root_is_reported_as_such()
    {
        _world.Nas.IsRoot = false;

        var failure = await Assert.ThrowsAsync<NasShellException>(() => Access.InspectAsync(_world.Session, _world.Report, Ct));

        Assert.Equal(ShellFailure.RootRefused, failure.Failure);
        Assert.Null(_world.Session.Nas);
    }

    [Fact]
    public async Task An_inspection_that_was_cut_short_is_not_believed()
    {
        _world.Nas.InspectionIsCutShort = true;

        var failure = await Assert.ThrowsAsync<NasShellException>(() => Access.InspectAsync(_world.Session, _world.Report, Ct));

        Assert.Equal(ShellFailure.Interrupted, failure.Failure);
        Assert.Null(_world.Session.Nas);
    }

    // ----- leaving -------------------------------------------------------------------

    [Fact]
    public async Task Ssh_the_wizard_switched_on_is_switched_off_again()
    {
        var shell = await EnsureShellAsync();

        var outcome = await Access.CloseAsync(_world.Session, _world.Report, Ct);

        Assert.Equal(SshOutcome.SwitchedOff, outcome);
        Assert.False(_world.Dsm.Terminal.SshEnabled);
        Assert.False(_world.Settings.Current.SshEnabledByWizard);
        Assert.False(shell.IsConnected);
        Assert.Null(_world.Session.Shell);
    }

    [Fact]
    public async Task Ssh_that_was_on_before_is_left_on()
    {
        _world.WithSshAlreadyOn();
        var shell = await EnsureShellAsync();

        var outcome = await Access.CloseAsync(_world.Session, _world.Report, Ct);

        Assert.Equal(SshOutcome.LeftOn, outcome);
        Assert.True(_world.Dsm.Terminal.SshEnabled);
        Assert.DoesNotContain("SshOff", _world.Dsm.Calls);
        Assert.False(shell.IsConnected);
    }

    [Fact]
    public async Task With_ssh_off_and_nothing_to_undo_there_is_nothing_to_do()
    {
        Assert.Equal(SshOutcome.Off, await Access.CloseAsync(_world.Session, _world.Report, Ct));
        Assert.DoesNotContain("SshOff", _world.Dsm.Calls);
    }

    [Fact]
    public async Task Closing_without_a_session_and_without_a_password_does_not_fail()
    {
        _world.Dsm.IsSignedIn = false;
        _world.Session.Password = null;

        Assert.Equal(SshOutcome.Off, await Access.CloseAsync(_world.Session, null, Ct));
    }

    [Fact]
    public async Task When_dsm_will_not_switch_ssh_off_the_root_shell_does_it()
    {
        await EnsureShellAsync();
        _world.Dsm.SetSshFailure = FakeDsm.Refusal("SYNO.Core.Terminal");

        var outcome = await Access.CloseAsync(_world.Session, _world.Report, Ct);

        Assert.Equal(SshOutcome.SwitchedOff, outcome);
        Assert.Equal(ScriptKind.SwitchSshOff, _world.Nas.Kinds.Last());
        Assert.False(_world.Dsm.Terminal.SshEnabled);
        Assert.False(_world.Settings.Current.SshEnabledByWizard);
    }

    [Fact]
    public async Task When_nothing_switches_ssh_off_the_wizard_says_so_and_keeps_the_note()
    {
        await EnsureShellAsync();
        await NasAccess.DropShellAsync(_world.Session);
        _world.Dsm.SetSshFailure = FakeDsm.Refusal("SYNO.Core.Terminal");

        var outcome = await Access.CloseAsync(_world.Session, _world.Report, Ct);

        Assert.Equal(SshOutcome.StillOn, outcome);
        Assert.True(_world.Dsm.Terminal.SshEnabled);
        Assert.True(_world.Settings.Current.SshEnabledByWizard);
        Assert.Equal(6, _world.Timeline.Delays);
    }

    [Fact]
    public async Task Only_what_dsm_reports_afterwards_counts_as_switched_off()
    {
        await EnsureShellAsync();
        _world.Dsm.SshSwitchIsStuck = true;

        var outcome = await Access.CloseAsync(_world.Session, _world.Report, Ct);

        Assert.Equal(SshOutcome.StillOn, outcome);
        Assert.True(_world.Settings.Current.SshEnabledByWizard);
    }

    [Fact]
    public async Task A_later_run_still_knows_that_ssh_has_to_be_switched_off()
    {
        // An earlier run switched SSH on and was closed before it could switch it off.
        _world.WithSshAlreadyOn();
        _world.Settings.With(saved => saved.SshEnabledByWizard = true);

        var outcome = await Access.CloseAsync(_world.Session, _world.Report, Ct);

        Assert.Equal(SshOutcome.SwitchedOff, outcome);
        Assert.False(_world.Dsm.Terminal.SshEnabled);
    }
}
