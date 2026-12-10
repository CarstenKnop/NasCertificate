using NasCertificate.Core.Abstractions;
using NasCertificate.Core.Dsm;
using NasCertificate.Core.Nas;

namespace NasCertificate.Core.Wizard;

/// <summary>How SSH on the NAS was left when the wizard was done with it.</summary>
public enum SshOutcome
{
    /// <summary>SSH is off, and the wizard had not switched it on.</summary>
    Off,

    /// <summary>The wizard had switched it on and has switched it off again.</summary>
    SwitchedOff,

    /// <summary>It was on before the wizard started and was left on.</summary>
    LeftOn,

    /// <summary>The wizard had switched it on and could not switch it off.</summary>
    StillOn
}

/// <summary>
/// The wizard's two ways into the NAS - the signed-in DSM session and the root shell -
/// kept in working order for the steps that need them.
/// <para>
/// SSH is off on most NAS, and that is how it should be. So the shell is opened on demand:
/// SSH is switched on if it is off, the fact is written down at once (on disk, so that not
/// even a crash loses it), and the last step switches it off again.
/// </para>
/// </summary>
public sealed class NasAccess(IDsm dsm, INasShellFactory shells, ISettingsStore settings, ITimeline timeline, IAppLog log)
{
    public const string SshByHand =
        "Control Panel, Terminal & SNMP, Terminal: \"Enable SSH service\"";

    private const string Source = "NAS";

    private static readonly TimeSpan InspectTimeout = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Makes sure the DSM session is alive - signing in again quietly when it has timed
    /// out - and returns the state of the SSH switch.
    /// </summary>
    public async Task<TerminalState> SignedInAsync(SetupSession session, CancellationToken cancellationToken)
    {
        if (dsm.IsSignedIn)
        {
            try
            {
                return await dsm.GetTerminalAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DsmException ex) when (ex.IsSessionLost)
            {
                log.Info(Source, "The DSM sign-in had timed out; signing in again.");
            }
        }

        var endpoint = session.RequireEndpoint();
        var account = session.Account ?? throw new NeedsYouException("Not signed in to DSM. Go back to step 1 and sign in.");
        var password = session.RequirePassword();

        try
        {
            await dsm.SignInAsync(endpoint, account, password, null, cancellationToken).ConfigureAwait(false);
        }
        catch (DsmSignInException ex)
        {
            throw new NeedsYouException(
                ex.Failure is SignInFailure.CodeRequired or SignInFailure.CodeWrong
                    ? "The sign-in to DSM has timed out and needs a new six-digit code. Go back to step 1 and sign in again."
                    : "The sign-in to DSM has timed out and could not be renewed: " + ex.Message + " Go back to step 1.");
        }

        return await dsm.GetTerminalAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Returns the root shell, opening it - and switching SSH on - when needed.</summary>
    public async Task<INasShell> EnsureShellAsync(SetupSession session, IStepReporter report, CancellationToken cancellationToken)
    {
        if (session.Shell is { IsConnected: true } open)
        {
            return open;
        }

        await DropShellAsync(session).ConfigureAwait(false);

        var terminal = await SignedInAsync(session, cancellationToken).ConfigureAwait(false);
        var justSwitchedOn = false;

        if (!terminal.SshEnabled)
        {
            report.Working("Switching on SSH on the NAS …");

            try
            {
                await dsm.SetSshAsync(true, cancellationToken).ConfigureAwait(false);
            }
            catch (DsmException ex) when (!ex.IsSessionLost)
            {
                log.Warning(Source, "DSM refused to switch SSH on: " + ex.Message);

                throw new NeedsYouException(
                    "DSM did not let the wizard switch on SSH, which it needs for the set-up. Please switch it on by hand: " +
                    SshByHand + ". Then press Retry. Remember to switch it off again afterwards - the last step will remind you.");
            }

            // Written down before anything else happens, so the obligation to switch it
            // off again survives whatever comes next.
            Remember(saved => saved.SshEnabledByWizard = true);

            session.RecordChange(
                "Switched on SSH on the NAS for the duration of the set-up.",
                "The last step switches it off again. By hand: " + SshByHand + " - remove the tick.");

            report.Info("SSH was off. Switched it on for the set-up; the last step switches it off again.");

            justSwitchedOn = true;
            terminal = terminal with { SshEnabled = true };
        }
        else if (!settings.Load().SshEnabledByWizard)
        {
            report.Info("SSH is already switched on on the NAS; it is used as it is and left on.");
        }

        var endpoint = session.RequireEndpoint();
        var account = session.Account ?? throw new NeedsYouException("Not signed in to DSM. Go back to step 1 and sign in.");
        var expected = settings.Load().SshHostKey;

        var login = new ShellLogin(endpoint.Host, terminal.SshPort, account, session.RequirePassword(), expected.Length > 0 ? expected : null);

        // The SSH service needs a moment after it has been switched on.
        var attempts = justSwitchedOn ? 12 : 3;

        for (var attempt = 1; ; attempt++)
        {
            report.Working("Opening an administrator connection (SSH) to the NAS …");

            try
            {
                var shell = await shells.ConnectAsync(login, cancellationToken).ConfigureAwait(false);

                if (expected.Length == 0 && shell.HostKeyFingerprint.Length > 0)
                {
                    Remember(saved => saved.SshHostKey = shell.HostKeyFingerprint);
                }

                session.Shell = shell;
                return shell;
            }
            catch (NasShellException ex) when (ex.Failure == ShellFailure.Unreachable && attempt < attempts)
            {
                await timeline.DelayAsync(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>Runs a script as root. Lines the script says in words go to the log; with <paramref name="show"/> also to the window.</summary>
    public static Task<ShellResult> RunAsync(
        INasShell shell,
        string script,
        IStepReporter report,
        TimeSpan timeout,
        bool show,
        CancellationToken cancellationToken)
    {
        void Line(string line)
        {
            if (!AcmeOutput.IsWorthShowing(line))
            {
                return;
            }

            var text = AcmeOutput.Clean(line);

            if (show)
            {
                report.Info(text);
            }
            else
            {
                report.Detail(text);
            }
        }

        return shell.RunAsRootAsync(script, Line, timeout, cancellationToken);
    }

    /// <summary>Looks at the NAS without changing anything.</summary>
    public async Task<NasState> InspectAsync(SetupSession session, IStepReporter report, CancellationToken cancellationToken)
    {
        var shell = await EnsureShellAsync(session, report, cancellationToken).ConfigureAwait(false);

        report.Working("Looking at the NAS …");

        var result = await RunAsync(shell, NasScripts.Inspect(session.RequireHomeName()), report, InspectTimeout, show: false, cancellationToken).ConfigureAwait(false);

        if (result.Has("not_root"))
        {
            throw new NasShellException(ShellFailure.RootRefused, "The NAS did not give the account administrator (root) rights.");
        }

        var state = NasState.Parse(result);

        if (!state.Complete)
        {
            throw new NasShellException(ShellFailure.Interrupted, "The look at the NAS was cut short. Retry.");
        }

        session.Nas = state;
        return state;
    }

    /// <summary>
    /// Closes the root shell and puts SSH back the way it was found.
    /// </summary>
    public async Task<SshOutcome> CloseAsync(SetupSession session, IStepReporter? report, CancellationToken cancellationToken)
    {
        if (!settings.Load().SshEnabledByWizard)
        {
            await DropShellAsync(session).ConfigureAwait(false);

            try
            {
                var now = await SignedInAsync(session, cancellationToken).ConfigureAwait(false);
                return now.SshEnabled ? SshOutcome.LeftOn : SshOutcome.Off;
            }
            catch (NeedsYouException)
            {
                return SshOutcome.Off;
            }
        }

        report?.Working("Switching SSH off again …");

        try
        {
            await SignedInAsync(session, cancellationToken).ConfigureAwait(false);
            await dsm.SetSshAsync(false, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is DsmException or NeedsYouException or HttpRequestException)
        {
            log.Warning(Source, "Switching SSH off through DSM did not work: " + ex.Message);

            // The second door: DSM's own command-line tool, as root, while the shell is
            // still there. It is asked to act a few seconds from now, because switching
            // SSH off ends the connection the request arrives on.
            if (session.Shell is { IsConnected: true } shell && session.HomeName is { } name)
            {
                try
                {
                    await shell.RunAsRootAsync(NasScripts.SwitchSshOffShortly(name), null, TimeSpan.FromSeconds(30), cancellationToken).ConfigureAwait(false);
                }
                catch (NasShellException shellProblem)
                {
                    log.Warning(Source, "Switching SSH off through the shell did not work either: " + shellProblem.Message);
                }
            }
        }

        await DropShellAsync(session).ConfigureAwait(false);

        // Believe only what DSM reports afterwards.
        for (var attempt = 0; attempt < 6; attempt++)
        {
            try
            {
                var now = await SignedInAsync(session, cancellationToken).ConfigureAwait(false);

                if (!now.SshEnabled)
                {
                    Remember(saved => saved.SshEnabledByWizard = false);
                    return SshOutcome.SwitchedOff;
                }
            }
            catch (Exception ex) when (ex is DsmException or NeedsYouException or HttpRequestException)
            {
                log.Trace(Source, "Could not read the SSH switch: " + ex.Message);
            }

            await timeline.DelayAsync(TimeSpan.FromSeconds(3), cancellationToken).ConfigureAwait(false);
        }

        return SshOutcome.StillOn;
    }

    public static async Task DropShellAsync(SetupSession session)
    {
        if (session.Shell is { } shell)
        {
            session.Shell = null;
            await shell.DisposeAsync().ConfigureAwait(false);
        }
    }

    private void Remember(Action<WizardSettings> change)
    {
        var saved = settings.Load();
        change(saved);
        settings.Save(saved);
    }
}
