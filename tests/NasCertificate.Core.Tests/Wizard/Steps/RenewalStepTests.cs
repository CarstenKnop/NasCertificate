using NasCertificate.Core.Nas;
using NasCertificate.Core.Net;
using NasCertificate.Core.Tests.Fakes;
using NasCertificate.Core.Wizard;
using NasCertificate.Core.Wizard.Steps;

namespace NasCertificate.Core.Tests.Wizard.Steps;

public class RenewalStepTests
{
    private const string OldScript = "#!/bin/sh\n/usr/local/share/.acme.sh/acme.sh --cron --home /usr/local/share/.acme.sh\n";

    private readonly TestWorld _world = new TestWorld().Installed();

    private static readonly int Minute = RenewalStep.MinuteFor(Home.Name);

    private static readonly string Time = "03:" + Minute.ToString("00", System.Globalization.CultureInfo.InvariantCulture);

    private FakeNas Nas => _world.Nas;

    private FakeDsm Dsm => _world.Dsm;

    private Task<StepResult> RunAsync() => _world.RunAsync(_world.Renewal);

    // ----- the time of day -----------------------------------------------------------

    [Theory]
    [InlineData("nas-lan.example.com")]
    [InlineData("nas.home.example.com")]
    [InlineData("storage.example.org")]
    [InlineData("a.example.net")]
    public void The_minute_is_fixed_for_a_name_and_never_on_the_hour(string name)
    {
        var minute = RenewalStep.MinuteFor(name);

        Assert.InRange(minute, 1, 58);
        Assert.Equal(minute, RenewalStep.MinuteFor(name));
    }

    [Fact]
    public void Different_names_do_not_all_get_the_same_minute()
    {
        var minutes = Enumerable.Range(0, 40).Select(i => RenewalStep.MinuteFor("nas" + i + ".example.com")).Distinct().Count();

        Assert.True(minutes > 10);
    }

    // ----- creating ------------------------------------------------------------------

    [Fact]
    public async Task The_task_is_created_as_root_started_once_and_its_result_read()
    {
        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.StartsWith(
            "The NAS checks every day at " + Time + " whether the certificate is due, and renews it by itself. A test run just now ended without errors. The next renewal is due around ",
            result.Message,
            StringComparison.Ordinal);

        var task = Assert.Single(Dsm.Tasks);
        Assert.Equal("NAS Certificate renewal", task.Name);
        Assert.Equal("root", task.Owner);
        Assert.True(task.Enabled);

        var detail = Dsm.Details[task.Id];
        Assert.Equal(NasScripts.RenewalTask, detail.Script);
        Assert.Equal(3, detail.Hour);
        Assert.Equal(Minute, detail.Minute);
        Assert.Equal(TestSecrets.Password, Dsm.ConfirmedWith);

        Assert.Contains("RunTask", Dsm.Calls);
        Assert.Equal(new RenewalRun(Nas.Now, 0), _world.Session.LastRenewalRun);
        Assert.False(_world.Session.ManualTaskNeeded);
        Assert.Equal(3, _world.Session.RenewalHour);
        Assert.Equal(Minute, _world.Session.RenewalMinute);

        Assert.Contains(_world.Session.Changes, change => change.What == "Created the scheduled task \"NAS Certificate renewal\" in DSM (daily, as root).");
        Assert.Contains("Created the task \"NAS Certificate renewal\": every day at " + Time + ".", _world.Report.Successes);
        Assert.Contains("DSM's Task Scheduler ran the task.", _world.Report.Infos);
        Assert.Contains("acme.sh: Skipped, Next renewal time is: 2027-02-08T11:42:07Z", _world.Report.Infos);
        Assert.Contains("The test run ended without errors.", _world.Report.Successes);

        Assert.Equal(0, Nas.Count(ScriptKind.ForceRenewal));
        Assert.False(_world.Session.RealRenewalProven);
    }

    [Fact]
    public async Task When_the_web_interface_refuses_the_task_is_created_through_dsms_command_line()
    {
        Dsm.CreateTaskFailure = FakeDsm.Refusal("SYNO.Core.TaskScheduler.Root", "create");

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Equal(1, Nas.Count(ScriptKind.CreateTask));
        Assert.Single(Dsm.Tasks);

        var script = Nas.Last(ScriptKind.CreateTask);
        Assert.Contains("name='\"NAS Certificate renewal\"'", script, StringComparison.Ordinal);
        Assert.Contains("\"hour\":3", script, StringComparison.Ordinal);
        Assert.DoesNotContain(TestSecrets.Password, script, StringComparison.Ordinal);
    }

    [Fact]
    public async Task When_both_doors_are_closed_the_person_is_shown_how_to_create_the_task()
    {
        Dsm.CreateTaskFailure = FakeDsm.Refusal("SYNO.Core.TaskScheduler.Root", "create");
        Nas.CommandLineApiWorks = false;

        var result = await RunAsync();

        Assert.Equal(StepOutcome.NeedsInput, result.Outcome);
        Assert.StartsWith("DSM did not let the wizard create the scheduled task. Please create it by hand", result.Message, StringComparison.Ordinal);
        Assert.True(_world.Session.ManualTaskNeeded);
        Assert.Empty(Dsm.Tasks);
        Assert.DoesNotContain(_world.Session.Changes, change => change.What.Contains("scheduled task", StringComparison.Ordinal));

        // The person follows the steps on screen and presses Continue.
        Dsm.AddTask(RenewalStep.TaskName, NasScripts.RenewalTask, 3, Minute);

        var again = await RunAsync();

        Assert.Equal(StepOutcome.Done, again.Outcome);
        Assert.False(_world.Session.ManualTaskNeeded);
        Assert.DoesNotContain(_world.Session.Changes, change => change.What.StartsWith("Created the scheduled task", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Without_the_password_in_memory_the_task_cannot_be_confirmed()
    {
        _world.Session.Password = null;

        var failure = await Assert.ThrowsAsync<NeedsYouException>(RunAsync);

        Assert.Contains("step 1", failure.Message, StringComparison.Ordinal);
        Assert.Empty(Dsm.Tasks);
    }

    // ----- a task that is there ------------------------------------------------------

    [Fact]
    public async Task A_task_that_is_right_is_left_alone_and_only_tested()
    {
        var world = new TestWorld().Scheduled();

        var result = await world.RunAsync(world.Renewal);

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.DoesNotContain("CreateTask", world.Dsm.Calls);
        Assert.DoesNotContain("UpdateTask", world.Dsm.Calls);
        Assert.Contains("RunTask", world.Dsm.Calls);
        Assert.Single(world.Dsm.Tasks);
        Assert.Contains("The task \"NAS Certificate renewal\" exists already: every day at " + Time + ".", world.Report.Infos);
        Assert.DoesNotContain(world.Session.Changes, change => change.What.Contains("scheduled task", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_task_with_another_script_is_brought_up_to_date_and_keeps_its_time()
    {
        var task = Dsm.AddTask(RenewalStep.TaskName, OldScript, 4, 30);

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Equal(NasScripts.RenewalTask, Dsm.Details[task.Id].Script);
        Assert.Equal(4, Dsm.Details[task.Id].Hour);
        Assert.Equal(30, Dsm.Details[task.Id].Minute);
        Assert.Contains("Updated the task's script.", _world.Report.Successes);
        Assert.Contains("every day at 04:30", result.Message, StringComparison.Ordinal);
        Assert.Single(Dsm.Tasks);
    }

    [Fact]
    public async Task A_task_that_was_switched_off_is_switched_on_again()
    {
        var task = Dsm.AddTask(RenewalStep.TaskName, NasScripts.RenewalTask, 3, Minute, enabled: false);

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.True(Dsm.Details[task.Id].Enabled);
        Assert.Contains("Switched the task on again and updated its script.", _world.Report.Successes);
    }

    [Fact]
    public async Task A_task_of_that_name_that_does_not_run_as_root_is_not_used()
    {
        Dsm.AddTask(RenewalStep.TaskName, NasScripts.RenewalTask, 3, Minute, owner: "alex");

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Failed, result.Outcome);
        Assert.StartsWith("A task called \"NAS Certificate renewal\" exists but runs as \"alex\". It has to run as root.", result.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("RunTask", Dsm.Calls);
    }

    [Fact]
    public async Task A_switched_off_task_dsm_will_not_let_the_wizard_change_is_for_the_person_to_tick()
    {
        Dsm.AddTask(RenewalStep.TaskName, NasScripts.RenewalTask, 3, Minute, enabled: false);
        Dsm.UpdateTaskFailure = FakeDsm.Refusal("SYNO.Core.TaskScheduler.Root");

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Failed, result.Outcome);
        Assert.Contains("is switched off and DSM did not let the wizard switch it on", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_task_that_does_something_else_and_cannot_be_corrected_is_for_the_person_to_replace()
    {
        Dsm.AddTask(RenewalStep.TaskName, "#!/bin/sh\necho hello\n", 3, Minute);
        Dsm.UpdateTaskFailure = FakeDsm.Refusal("SYNO.Core.TaskScheduler.Root");

        var result = await RunAsync();

        Assert.Equal(StepOutcome.NeedsInput, result.Outcome);
        Assert.Contains("exists but does not run the renewal", result.Message, StringComparison.Ordinal);
        Assert.True(_world.Session.ManualTaskNeeded);
        Assert.DoesNotContain("RunTask", Dsm.Calls);
    }

    [Fact]
    public async Task A_task_that_runs_the_renewal_in_its_own_words_is_used_when_it_cannot_be_replaced()
    {
        Dsm.AddTask(RenewalStep.TaskName, OldScript, 3, Minute);
        Dsm.UpdateTaskFailure = FakeDsm.Refusal("SYNO.Core.TaskScheduler.Root");

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Contains(_world.Report.Warnings, line => line.StartsWith("The task's script differs from the wizard's", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_task_whose_details_dsm_keeps_to_itself_is_used_as_it_is()
    {
        Dsm.AddTask(RenewalStep.TaskName, NasScripts.RenewalTask, 3, Minute);
        Dsm.GetTaskFailure = FakeDsm.Refusal("SYNO.Core.TaskScheduler", "get");

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Contains("The task \"NAS Certificate renewal\" exists, but DSM did not show its details. It is used as it is.", _world.Report.Warnings);
    }

    // ----- the test run --------------------------------------------------------------

    [Fact]
    public async Task When_dsm_will_not_start_the_task_on_request_its_command_is_run_directly()
    {
        Dsm.RunTaskFailure = FakeDsm.Refusal("SYNO.Core.TaskScheduler", "run");

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Equal(1, Nas.Count(ScriptKind.RunRenewalNow));
        Assert.Contains("DSM did not start the task on request, so the wizard ran the task's command directly instead.", _world.Report.Infos);
        Assert.Equal(0, _world.Session.LastRenewalRun?.ExitCode);
    }

    [Fact]
    public async Task The_step_waits_for_the_task_to_report_back()
    {
        await _world.WithShellOpenedByTheWizardAsync();
        var before = _world.Timeline.Delays;

        Dsm.OnRunTask = _ => { };
        _world.Timeline.OnDelay = () =>
        {
            if (_world.Timeline.Delays - before == 5)
            {
                Nas.RecordRun(0);
            }
        };

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Equal(5, _world.Timeline.Delays - before);
    }

    [Fact]
    public async Task A_run_from_before_does_not_count_as_this_one()
    {
        Nas.RecordRun(0);
        Dsm.OnRunTask = _ => { };

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Failed, result.Outcome);
    }

    [Fact]
    public async Task A_task_that_never_reports_back_is_a_failure_after_four_minutes()
    {
        await _world.WithShellOpenedByTheWizardAsync();
        var before = _world.Timeline.Elapsed;
        Dsm.OnRunTask = _ => { };

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Failed, result.Outcome);
        Assert.StartsWith("DSM started the task, but it did not report back within 4 minutes.", result.Message, StringComparison.Ordinal);
        Assert.Equal(TimeSpan.FromMinutes(4), _world.Timeline.Elapsed - before);
    }

    [Fact]
    public async Task A_test_run_that_ends_with_an_error_is_a_failure_with_what_the_client_said()
    {
        Nas.CronExit = 1;
        Nas.LastRunOutput.Clear();
        Nas.LastRunOutput.Add("[Thu Dec 10 03:17:02 UTC 2026] Something nobody has seen before.");

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Failed, result.Outcome);
        Assert.StartsWith("The renewal check ended with an error (exit code 1).", result.Message, StringComparison.Ordinal);
        Assert.Contains("Something nobody has seen before.", result.Detail, StringComparison.Ordinal);
        Assert.Equal(1, _world.Session.LastRenewalRun?.ExitCode);
        Assert.Contains("acme.sh: Something nobody has seen before.", _world.Report.Infos);
    }

    [Fact]
    public async Task A_known_reason_for_a_failed_test_run_is_explained()
    {
        Nas.CronExit = 1;
        Nas.LastRunOutput.Add("curl: (60) SSL certificate problem: self-signed certificate");

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Failed, result.Outcome);
        Assert.Contains("did not trust the certificate", result.Message, StringComparison.Ordinal);
    }

    // ----- a real renewal ------------------------------------------------------------

    [Fact]
    public async Task On_request_a_real_renewal_is_carried_out_and_seen_from_this_pc()
    {
        var before = Nas.CertificateSha;
        _world.Session.RealRenewalRequested = true;

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Equal(1, Nas.Count(ScriptKind.ForceRenewal));
        Assert.NotEqual(before, Nas.CertificateSha);
        Assert.Equal(Nas.CertificateSha, _world.DeployedSha);
        Assert.True(_world.Session.RealRenewalProven);
        Assert.False(_world.Session.RealRenewalRequested);
        Assert.Equal(Nas.CertificateEnd, _world.Ours!.ValidTill);
        Assert.Contains(_world.Report.Successes, line => line.StartsWith("A real renewal worked from start to finish: DSM presents the new certificate", StringComparison.Ordinal));
        Assert.Contains(TimeSpan.FromMinutes(10), ((FakeShell)_world.Session.Shell!).Timeouts);
    }

    [Fact]
    public async Task A_real_renewal_is_not_repeated_by_the_next_run_of_the_step()
    {
        _world.Session.RealRenewalRequested = true;

        await RunAsync();
        await RunAsync();

        Assert.Equal(1, Nas.Count(ScriptKind.ForceRenewal));
    }

    [Fact]
    public async Task A_real_renewal_that_fails_is_a_failure()
    {
        _world.Session.RealRenewalRequested = true;
        Nas.RenewExit = 1;

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Failed, result.Outcome);
        Assert.StartsWith("The renewal did not go through.", result.Message, StringComparison.Ordinal);
        Assert.Contains("Error renewing.", result.Detail, StringComparison.Ordinal);
        Assert.False(_world.Session.RealRenewalProven);
        Assert.False(_world.Session.RealRenewalRequested);
    }

    [Fact]
    public async Task A_renewal_that_leaves_the_same_certificate_is_not_believed()
    {
        _world.Session.RealRenewalRequested = true;
        Nas.RenewKeepsTheCertificate = true;

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Failed, result.Outcome);
        Assert.Equal("The renewal reported success, but the certificate on the NAS is still the same one. Retry.", result.Message);
        Assert.False(_world.Session.RealRenewalProven);
    }

    [Fact]
    public async Task A_renewed_certificate_dsm_does_not_present_is_not_proof()
    {
        var old = _world.DeployedSha;
        _world.Session.RealRenewalRequested = true;
        _world.Probe.Serve = (_, _) => Certs.LetsEncrypt(Home.Name, old);

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Failed, result.Outcome);
        Assert.Equal("The NAS renewed the certificate, but DSM does not present the new one yet. Give it a minute and retry.", result.Message);
        Assert.False(_world.Session.RealRenewalProven);
    }

    [Fact]
    public async Task A_dsm_that_restarts_after_the_renewal_is_waited_for()
    {
        _world.Session.RealRenewalRequested = true;
        _world.Probe.Failures.Enqueue(new CertificateProbeException("Connection refused."));
        _world.Probe.Failures.Enqueue(new CertificateProbeException("Connection refused."));

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.True(_world.Session.RealRenewalProven);
    }

    // ----- again ---------------------------------------------------------------------

    [Fact]
    public async Task Running_the_step_again_creates_no_second_task()
    {
        await RunAsync();
        var changes = _world.Session.Changes.Count;

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Single(Dsm.Tasks);
        Assert.Equal(1, Dsm.Calls.Count(call => call == "CreateTask"));
        Assert.Equal(changes, _world.Session.Changes.Count);
    }

    [Fact]
    public async Task A_session_that_timed_out_is_renewed_before_the_task_list_is_read()
    {
        Dsm.TerminalFailures.Enqueue(FakeDsm.SessionLost());

        var result = await RunAsync();

        Assert.Equal(StepOutcome.Done, result.Outcome);
        Assert.Single(Dsm.SignIns);
    }
}
