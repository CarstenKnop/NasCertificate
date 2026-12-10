using System.Globalization;
using NasCertificate.Core.Abstractions;
using NasCertificate.Core.Dsm;
using NasCertificate.Core.Nas;
using NasCertificate.Core.Net;

namespace NasCertificate.Core.Wizard.Steps;

/// <summary>
/// Step 7: create the daily task in DSM's Task Scheduler, then start it once and read what
/// it reported - so "renews by itself" is something that was seen to work, not a hope.
/// On request it also carries out a real renewal.
/// </summary>
public sealed class RenewalStep(NasAccess access, IDsm dsm, ICertificateProbe probe, ITimeline timeline) : ISetupStep
{
    public const string TaskName = UndoGuide.TaskName;

    /// <summary>A quiet hour, NAS time.</summary>
    public const int Hour = 3;

    private static readonly TimeSpan RunWithin = TimeSpan.FromMinutes(4);
    private static readonly TimeSpan RenewTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan SettleWithin = TimeSpan.FromSeconds(150);
    private static readonly TimeSpan PollEvery = TimeSpan.FromSeconds(3);

    public string Id => StepIds.Renewal;

    public string Title => "Schedule the renewal";

    public bool CanSkip => false;

    /// <summary>
    /// The minute of the hour, derived from the name: stable for one NAS, different between
    /// installations, so they do not all call Let's Encrypt in the same second.
    /// </summary>
    public static int MinuteFor(string name)
    {
        var sum = 0;

        foreach (var character in name)
        {
            sum = ((sum * 31) + character) % 3600;
        }

        return 1 + (sum % 58);
    }

    public async Task<StepResult> RunAsync(SetupSession session, IStepReporter report, CancellationToken cancellationToken)
    {
        var name = session.RequireHomeName();

        await access.SignedInAsync(session, cancellationToken).ConfigureAwait(false);

        session.RenewalHour = Hour;
        session.RenewalMinute = MinuteFor(name);

        // ----- the task ---------------------------------------------------------------

        var task = await FindTaskAsync(cancellationToken).ConfigureAwait(false);

        if (task is null)
        {
            report.Working("Creating the daily renewal task in DSM …");

            var created = await CreateAsync(session, name, report, cancellationToken).ConfigureAwait(false);

            task = created ? await FindTaskAsync(cancellationToken).ConfigureAwait(false) : null;

            if (task is null)
            {
                session.ManualTaskNeeded = true;

                return StepResult.NeedsInput(
                    "DSM did not let the wizard create the scheduled task. Please create it by hand - the steps are below - and press Continue.");
            }

            session.RecordChange(
                "Created the scheduled task \"" + TaskName + "\" in DSM (daily, as root).",
                "DSM, Control Panel, Task Scheduler: select \"" + TaskName + "\" and choose Delete.");

            report.Success("Created the task \"" + TaskName + "\": every day at " + Time(session) + ".");
        }
        else
        {
            var problem = await CheckExistingAsync(session, task, report, cancellationToken).ConfigureAwait(false);

            if (problem is not null)
            {
                return problem;
            }
        }

        session.ManualTaskNeeded = false;

        // ----- does it work -----------------------------------------------------------

        var shell = await access.EnsureShellAsync(session, report, cancellationToken).ConfigureAwait(false);

        var run = await TestRunAsync(session, shell, task, name, report, cancellationToken).ConfigureAwait(false);

        if (run.Problem is not null)
        {
            return run.Problem;
        }

        // ----- a real renewal, when asked for -----------------------------------------

        if (session.RealRenewalRequested)
        {
            session.RealRenewalRequested = false;

            var problem = await RenewForRealAsync(session, shell, name, report, cancellationToken).ConfigureAwait(false);

            if (problem is not null)
            {
                return problem;
            }
        }

        var state = await access.InspectAsync(session, report, cancellationToken).ConfigureAwait(false);

        var next = state.NextRenewal is { } when
            ? " The next renewal is due around " + when.ToLocalTime().ToString("d MMMM yyyy", CultureInfo.InvariantCulture) + "."
            : string.Empty;

        return StepResult.Done(
            "The NAS checks every day at " + Time(session) + " whether the certificate is due, and renews it by itself. " +
            "A test run just now ended without errors." + next);
    }

    private async Task<DsmTask?> FindTaskAsync(CancellationToken cancellationToken)
    {
        var tasks = await dsm.ListTasksAsync(cancellationToken).ConfigureAwait(false);

        return tasks.FirstOrDefault(task => string.Equals(task.Name, TaskName, StringComparison.OrdinalIgnoreCase));
    }

    private async Task<bool> CreateAsync(SetupSession session, string name, IStepReporter report, CancellationToken cancellationToken)
    {
        try
        {
            await dsm.CreateRootTaskAsync(
                TaskName, NasScripts.RenewalTask, session.RenewalHour, session.RenewalMinute, session.RequirePassword(), cancellationToken).ConfigureAwait(false);

            return true;
        }
        catch (DsmException ex) when (!ex.IsSessionLost)
        {
            report.Detail("DSM refused the task through its web API (" + ex.Message + "); trying its command-line tool.");
        }

        // The second door: DSM's own command-line tool, as root.
        var shell = await access.EnsureShellAsync(session, report, cancellationToken).ConfigureAwait(false);
        var parameters = DsmClient.TaskParameters(TaskName, NasScripts.RenewalTask, session.RenewalHour, session.RenewalMinute, null);

        var result = await NasAccess.RunAsync(
            shell,
            NasScripts.CreateTask(
                name,
                TaskName,
                parameters.First(pair => pair.Key == "schedule").Value,
                parameters.First(pair => pair.Key == "extra").Value),
            report,
            TimeSpan.FromMinutes(1),
            show: false,
            cancellationToken).ConfigureAwait(false);

        if (!result.Has("api_ok"))
        {
            report.Detail("The command-line tool refused as well (code " + (result.Value("api_error") ?? "unknown") + ").");
            return false;
        }

        return true;
    }

    private async Task<StepResult?> CheckExistingAsync(SetupSession session, DsmTask task, IStepReporter report, CancellationToken cancellationToken)
    {
        if (!string.Equals(task.Owner, "root", StringComparison.Ordinal))
        {
            return StepResult.Failed(
                "A task called \"" + TaskName + "\" exists but runs as \"" + task.Owner + "\". It has to run as root. " +
                "Delete it in DSM (Control Panel, Task Scheduler) and retry - the wizard then creates it correctly.");
        }

        DsmTaskDetail detail;

        try
        {
            detail = await dsm.GetTaskAsync(task, cancellationToken).ConfigureAwait(false);
        }
        catch (DsmException ex) when (!ex.IsSessionLost)
        {
            report.Warning("The task \"" + TaskName + "\" exists, but DSM did not show its details. It is used as it is.");
            return null;
        }

        session.RenewalHour = detail.Hour;
        session.RenewalMinute = detail.Minute;

        if (detail.Enabled && NasScripts.SameScript(detail.Script, NasScripts.RenewalTask))
        {
            report.Info("The task \"" + TaskName + "\" exists already: every day at " + Time(session) + ".");
            return null;
        }

        report.Working("Bringing the task \"" + TaskName + "\" up to date …");

        try
        {
            await dsm.UpdateRootTaskAsync(
                task.Id, TaskName, NasScripts.RenewalTask, detail.Hour, detail.Minute, session.RequirePassword(), cancellationToken).ConfigureAwait(false);

            report.Success(detail.Enabled ? "Updated the task's script." : "Switched the task on again and updated its script.");
            return null;
        }
        catch (DsmException ex) when (!ex.IsSessionLost)
        {
            report.Detail("DSM refused the update: " + ex.Message);
        }

        if (!detail.Enabled)
        {
            return StepResult.Failed(
                "The task \"" + TaskName + "\" is switched off and DSM did not let the wizard switch it on. " +
                "Tick it in DSM (Control Panel, Task Scheduler) and retry.");
        }

        if (!detail.Script.Contains("acme.sh", StringComparison.Ordinal) || !detail.Script.Contains("--cron", StringComparison.Ordinal))
        {
            session.ManualTaskNeeded = true;

            return StepResult.NeedsInput(
                "The task \"" + TaskName + "\" exists but does not run the renewal, and DSM did not let the wizard correct it. " +
                "Replace its script by hand - the steps are below - and press Continue.");
        }

        report.Warning("The task's script differs from the wizard's, and DSM did not let the wizard replace it. It runs the renewal, so it is used as it is.");
        return null;
    }

    private async Task<(RenewalRun? Run, StepResult? Problem)> TestRunAsync(
        SetupSession session,
        INasShell shell,
        DsmTask task,
        string name,
        IStepReporter report,
        CancellationToken cancellationToken)
    {
        var before = (await ReadRecordAsync(shell, name, report, cancellationToken).ConfigureAwait(false)).Value("last_run");

        report.Working("Starting the task once, as a test …");

        ShellResult? record = null;

        try
        {
            await dsm.RunTaskAsync(task, cancellationToken).ConfigureAwait(false);

            var waited = TimeSpan.Zero;

            while (waited < RunWithin)
            {
                await timeline.DelayAsync(PollEvery, cancellationToken).ConfigureAwait(false);
                waited += PollEvery;

                report.Working("Waiting for the task to finish … " + ((int)waited.TotalSeconds).ToString(CultureInfo.InvariantCulture) + " s");

                var now = await ReadRecordAsync(shell, name, report, cancellationToken).ConfigureAwait(false);

                if (now.Value("last_run") is { Length: > 0 } line && !string.Equals(line, before, StringComparison.Ordinal))
                {
                    record = now;
                    break;
                }
            }

            if (record is null)
            {
                return (null, StepResult.Failed(
                    "DSM started the task, but it did not report back within " + RunWithin.TotalMinutes.ToString("0", CultureInfo.InvariantCulture) + " minutes. " +
                    "Look at the task's result in DSM (Control Panel, Task Scheduler, Action, View Result) and retry."));
            }

            report.Info("DSM's Task Scheduler ran the task.");
        }
        catch (DsmException ex) when (!ex.IsSessionLost)
        {
            // DSM would not start the task on request. The schedule still will; what can
            // be proven now is that the task's command works, by running the same command.
            report.Detail("DSM refused to start the task on request: " + ex.Message);
            report.Info("DSM did not start the task on request, so the wizard ran the task's command directly instead.");

            record = await NasAccess.RunAsync(
                shell, NasScripts.RunRenewalNow(name), report, RenewTimeout, show: false, cancellationToken).ConfigureAwait(false);

            record = await ReadRecordAsync(shell, name, report, cancellationToken).ConfigureAwait(false);
        }

        var run = RenewalRun.Parse(record.Value("last_run"));
        session.LastRenewalRun = run;

        foreach (var line in record.Narrative.Where(AcmeOutput.IsWorthShowing).TakeLast(4))
        {
            report.Info("acme.sh: " + AcmeOutput.Clean(line));
        }

        if (run is null || run.ExitCode != 0)
        {
            return (run, StepResult.Failed(
                AcmeOutput.Explain(record.Lines) ??
                "The renewal check ended with an error" + (run is null ? "." : " (exit code " + run.ExitCode.ToString(CultureInfo.InvariantCulture) + ").") +
                " The lines above show what the certificate client said.",
                record.Tail()));
        }

        report.Success("The test run ended without errors.");

        return (run, null);
    }

    private async Task<StepResult?> RenewForRealAsync(
        SetupSession session,
        INasShell shell,
        string name,
        IStepReporter report,
        CancellationToken cancellationToken)
    {
        var endpoint = session.RequireEndpoint();
        var before = (await access.InspectAsync(session, report, cancellationToken).ConfigureAwait(false)).CertificateSha256;

        report.Working("Renewing for real: the NAS asks Let's Encrypt for a new certificate and hands it to DSM …");
        report.Info("A real renewal, exactly as the scheduled task will do it one day - only today instead of when it is due.");

        var renew = await NasAccess.RunAsync(shell, NasScripts.ForceRenewal(name), report, RenewTimeout, show: true, cancellationToken).ConfigureAwait(false);

        if (!renew.RanToEnd || renew.Number("acme_rc") != 0)
        {
            return StepResult.Failed(
                AcmeOutput.Explain(renew.Lines) ?? "The renewal did not go through. The lines above show what the NAS reported.",
                renew.Tail());
        }

        var state = await access.InspectAsync(session, report, cancellationToken).ConfigureAwait(false);

        if (state.CertificateSha256.Length == 0 || string.Equals(state.CertificateSha256, before, StringComparison.OrdinalIgnoreCase))
        {
            return StepResult.Failed("The renewal reported success, but the certificate on the NAS is still the same one. Retry.");
        }

        var waited = TimeSpan.Zero;

        while (true)
        {
            report.Working("Checking that DSM presents the renewed certificate …");

            try
            {
                var served = await probe.ProbeAsync(endpoint.Host, endpoint.Port, name, cancellationToken).ConfigureAwait(false);

                if (string.Equals(served.Sha256, state.CertificateSha256, StringComparison.OrdinalIgnoreCase))
                {
                    session.RealRenewalProven = true;
                    report.Success("A real renewal worked from start to finish: DSM presents the new certificate (fingerprint " + served.ShortFingerprint + ").");
                    return null;
                }
            }
            catch (CertificateProbeException ex)
            {
                report.Detail("DSM did not answer yet: " + ex.Message);
            }

            if (waited >= SettleWithin)
            {
                return StepResult.Failed(
                    "The NAS renewed the certificate, but DSM does not present the new one yet. Give it a minute and retry.");
            }

            await timeline.DelayAsync(PollEvery, cancellationToken).ConfigureAwait(false);
            waited += PollEvery;
        }
    }

    private static Task<ShellResult> ReadRecordAsync(INasShell shell, string name, IStepReporter report, CancellationToken cancellationToken) =>
        NasAccess.RunAsync(shell, NasScripts.ReadLastRun(name), report, TimeSpan.FromMinutes(1), show: false, cancellationToken);

    private static string Time(SetupSession session) =>
        session.RenewalHour.ToString("00", CultureInfo.InvariantCulture) + ":" + session.RenewalMinute.ToString("00", CultureInfo.InvariantCulture);
}
