using NasCertificate.Core.Abstractions;
using NasCertificate.Core.Cloudflare;
using NasCertificate.Core.Dsm;
using NasCertificate.Core.Nas;
using NasCertificate.Core.Net;
using NasCertificate.Core.Security;
using NasCertificate.Core.Tests.Fakes;
using NasCertificate.Core.Wizard;

namespace NasCertificate.Core.Tests.Wizard;

public class WizardEngineTests
{
    private const string SkippedMessage = "Skipped - you can come back to this step at any time.";
    private const string StoppedMessage = "Stopped. Press Continue to carry on from here.";

    private readonly FakeStep _first = new("first");
    private readonly FakeStep _optional = new("optional", canSkip: true);
    private readonly FakeStep _last = new("last");
    private readonly SetupSession _session = new();
    private readonly RecordingLog _log = new();
    private readonly FakeTimeline _timeline = new();
    private readonly List<StepStatus> _statuses = [];
    private readonly List<StepActivity> _activities = [];
    private readonly List<bool> _running = [];
    private readonly WizardEngine _engine;

    public WizardEngineTests()
    {
        _engine = new WizardEngine([_first, _optional, _last], _session, _log, _timeline);
        _engine.StatusChanged += _statuses.Add;
        _engine.Activity += _activities.Add;
        _engine.RunningChanged += _running.Add;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private StepState StateOf(FakeStep step) => _engine.StatusOf(step.Id).State;

    private StepState[] States() => [StateOf(_first), StateOf(_optional), StateOf(_last)];

    private int[] Runs() => [_first.Runs, _optional.Runs, _last.Runs];

    // ----- before anything runs ------------------------------------------------------

    [Fact]
    public void A_new_engine_has_every_step_waiting_to_start()
    {
        Assert.Equal(new[] { StepState.Pending, StepState.Pending, StepState.Pending }, States());
        Assert.Equal(string.Empty, _engine.StatusOf("first").Message);
        Assert.False(_engine.IsComplete);
        Assert.False(_engine.IsRunning);
        Assert.Same(_session, _engine.Session);
        Assert.Equal(new ISetupStep[] { _first, _optional, _last }, _engine.Steps);
    }

    [Fact]
    public void Asking_about_a_step_that_does_not_exist_is_an_error()
    {
        Assert.Throws<ArgumentException>(() => _engine.StatusOf("no-such-step"));
        Assert.Throws<ArgumentException>(() => _engine.Skip("no-such-step"));
        Assert.Throws<ArgumentException>(() => _engine.Reset("no-such-step"));
    }

    // ----- a run ---------------------------------------------------------------------

    [Fact]
    public async Task A_run_takes_the_steps_in_order_until_the_last_one_is_done()
    {
        var order = new List<string>();
        _first.Behaviour = (_, _, _) => Note(order, "first");
        _optional.Behaviour = (_, _, _) => Note(order, "optional");
        _last.Behaviour = (_, _, _) => Note(order, "last");

        await _engine.RunAsync(Ct);

        Assert.Equal(new[] { "first", "optional", "last" }, order);
        Assert.Equal(new[] { StepState.Done, StepState.Done, StepState.Done }, States());
        Assert.Equal("first is done", _engine.StatusOf("first").Message);
        Assert.True(_engine.IsComplete);
        Assert.False(_engine.IsRunning);
        Assert.Contains("Every step is complete.", _log.Messages(LogLevel.Success));
    }

    [Fact]
    public async Task Every_step_is_given_the_session_of_the_engine()
    {
        SetupSession? seen = null;
        _first.Behaviour = (session, _, _) =>
        {
            seen = session;
            session.HomeNameInput = "nas-lan.example.com";
            return Task.FromResult(StepResult.Done("ok"));
        };

        await _engine.RunAsync(Ct);

        Assert.Same(_session, seen);
        Assert.Equal("nas-lan.example.com", _engine.Session.HomeNameInput);
    }

    [Fact]
    public async Task A_run_stops_at_a_step_that_needs_input()
    {
        _optional.Behaviour = (_, _, _) => Task.FromResult(StepResult.NeedsInput("Type the name."));

        await _engine.RunAsync(Ct);

        Assert.Equal(new[] { StepState.Done, StepState.NeedsInput, StepState.Pending }, States());
        Assert.Equal("Type the name.", _engine.StatusOf("optional").Message);
        Assert.Equal(new[] { 1, 1, 0 }, Runs());
        Assert.False(_engine.IsComplete);
        Assert.False(_engine.IsRunning);
        Assert.DoesNotContain("Every step is complete.", _log.Messages(LogLevel.Success));
    }

    [Fact]
    public async Task A_run_stops_at_a_step_that_fails_and_logs_the_detail()
    {
        _first.Behaviour = (_, _, _) => Task.FromResult(StepResult.Failed("It did not work.", "exit code 3"));

        await _engine.RunAsync(Ct);

        Assert.Equal(new[] { StepState.Failed, StepState.Pending, StepState.Pending }, States());
        Assert.Equal("It did not work.", _engine.StatusOf("first").Message);
        Assert.Equal(new[] { 1, 0, 0 }, Runs());
        Assert.Contains("Failed: It did not work. | exit code 3", _log.Messages(LogLevel.Error));
    }

    [Fact]
    public async Task The_next_run_carries_on_from_the_first_step_that_is_not_complete()
    {
        _optional.Behaviour = (_, _, _) => Task.FromResult(StepResult.NeedsInput("Type the name."));
        await _engine.RunAsync(Ct);

        _optional.Behaviour = (_, _, _) => Task.FromResult(StepResult.Done("Got it."));
        await _engine.RunAsync(Ct);

        Assert.Equal(new[] { 1, 2, 1 }, Runs());
        Assert.Equal(new[] { StepState.Done, StepState.Done, StepState.Done }, States());
        Assert.True(_engine.IsComplete);
    }

    [Fact]
    public async Task A_failed_step_is_tried_again_by_the_next_run()
    {
        _last.Behaviour = (_, _, _) => Task.FromResult(StepResult.Failed("Not yet."));
        await _engine.RunAsync(Ct);
        await _engine.RunAsync(Ct);

        Assert.Equal(new[] { 1, 1, 2 }, Runs());
        Assert.Equal(StepState.Failed, StateOf(_last));
    }

    [Fact]
    public async Task A_run_over_a_finished_wizard_runs_nothing()
    {
        await _engine.RunAsync(Ct);
        await _engine.RunAsync(Ct);

        Assert.Equal(new[] { 1, 1, 1 }, Runs());
        Assert.True(_engine.IsComplete);
    }

    // ----- skipping ------------------------------------------------------------------

    [Fact]
    public async Task An_optional_step_can_be_skipped_and_is_then_passed_over()
    {
        Assert.True(_engine.Skip("optional"));

        await _engine.RunAsync(Ct);

        Assert.Equal(new[] { StepState.Done, StepState.Skipped, StepState.Done }, States());
        Assert.Equal(SkippedMessage, _engine.StatusOf("optional").Message);
        Assert.Equal(new[] { 1, 0, 1 }, Runs());
        Assert.True(_engine.IsComplete);
        Assert.Contains("Skipped by the person.", _log.Messages(LogLevel.Info));
    }

    [Fact]
    public void A_step_the_set_up_depends_on_cannot_be_skipped()
    {
        Assert.False(_engine.Skip("first"));
        Assert.False(_engine.Skip("last"));

        Assert.Equal(new[] { StepState.Pending, StepState.Pending, StepState.Pending }, States());
        Assert.Empty(_statuses);
    }

    [Fact]
    public async Task A_step_that_asked_for_input_can_still_be_skipped()
    {
        _optional.Behaviour = (_, _, _) => Task.FromResult(StepResult.NeedsInput("Type the code."));
        await _engine.RunAsync(Ct);

        Assert.True(_engine.Skip("optional"));
        await _engine.RunAsync(Ct);

        Assert.Equal(new[] { StepState.Done, StepState.Skipped, StepState.Done }, States());
        Assert.Equal(new[] { 1, 1, 1 }, Runs());
    }

    [Fact]
    public async Task Nothing_can_be_skipped_or_reset_while_a_run_is_in_progress()
    {
        var gate = new TaskCompletionSource<StepResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _first.Behaviour = (_, _, _) => gate.Task;

        var run = _engine.RunAsync(Ct);

        Assert.True(_engine.IsRunning);
        Assert.False(_engine.Skip("optional"));
        _engine.Reset("first");
        Assert.Equal(new[] { StepState.Running, StepState.Pending, StepState.Pending }, States());

        gate.SetResult(StepResult.Done("ok"));
        await run.WaitAsync(TimeSpan.FromSeconds(15), Ct);

        Assert.Equal(new[] { StepState.Done, StepState.Done, StepState.Done }, States());
        Assert.Equal(new[] { 1, 1, 1 }, Runs());
    }

    // ----- running again -------------------------------------------------------------

    [Fact]
    public async Task Running_again_from_a_step_repeats_it_and_the_later_ones_but_leaves_skipped_steps_skipped()
    {
        _engine.Skip("optional");
        await _engine.RunAsync(Ct);

        await _engine.RerunFromAsync("first", Ct);

        Assert.Equal(new[] { 2, 0, 2 }, Runs());
        Assert.Equal(new[] { StepState.Done, StepState.Skipped, StepState.Done }, States());
    }

    [Fact]
    public async Task Running_again_from_a_later_step_leaves_the_earlier_ones_alone()
    {
        await _engine.RunAsync(Ct);

        await _engine.RerunFromAsync("last", Ct);

        Assert.Equal(new[] { 1, 1, 2 }, Runs());
    }

    [Fact]
    public async Task Running_again_from_a_skipped_step_runs_that_step_after_all()
    {
        _engine.Skip("optional");
        await _engine.RunAsync(Ct);

        await _engine.RerunFromAsync("optional", Ct);

        Assert.Equal(new[] { 1, 1, 2 }, Runs());
        Assert.Equal(new[] { StepState.Done, StepState.Done, StepState.Done }, States());
    }

    [Fact]
    public async Task Reset_puts_a_step_and_the_ones_after_it_back_to_not_started()
    {
        _engine.Skip("optional");
        await _engine.RunAsync(Ct);

        _engine.Reset("first");

        Assert.Equal(new[] { StepState.Pending, StepState.Skipped, StepState.Pending }, States());
        Assert.Equal(string.Empty, _engine.StatusOf("first").Message);
        Assert.Equal(SkippedMessage, _engine.StatusOf("optional").Message);
        Assert.False(_engine.IsComplete);
    }

    // ----- failures and stopping -----------------------------------------------------

    [Fact]
    public async Task An_exception_in_a_step_fails_it_with_words_a_person_can_act_on()
    {
        _first.Behaviour = (_, _, _) => throw new DsmException(106, "SYNO.Core.Terminal", "get", "The DSM sign-in has timed out.");

        await _engine.RunAsync(Ct);

        Assert.Equal(new[] { StepState.Failed, StepState.Pending, StepState.Pending }, States());
        Assert.Equal(
            "The sign-in to DSM is no longer valid. Go back to step 1 and sign in again.",
            _engine.StatusOf("first").Message);
        Assert.Equal(new[] { 1, 0, 0 }, Runs());
        Assert.False(_engine.IsRunning);
        Assert.Contains(_log.Messages(LogLevel.Error), line => line.StartsWith("Failed with DsmException:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_exception_from_a_step_that_was_already_awaiting_is_handled_the_same_way()
    {
        _first.Behaviour = async (_, _, _) =>
        {
            await Task.Yield();
            throw new InvalidOperationException("The reply had no result.");
        };

        await _engine.RunAsync(Ct);

        Assert.Equal(StepState.Failed, StateOf(_first));
        Assert.Equal(
            "Something unexpected went wrong: The reply had no result. The log has the details.",
            _engine.StatusOf("first").Message);
    }

    [Fact]
    public void Explain_has_a_sentence_for_every_kind_of_failure()
    {
        Assert.Equal("Sign in again, please.", WizardEngine.Explain(new NeedsYouException("Sign in again, please.")));
        Assert.Contains("sign in again", WizardEngine.Explain(new DsmException(119, "SYNO.Core.Terminal", "get", "gone")), StringComparison.Ordinal);
        Assert.Equal(
            "DSM says no. (SYNO.Core.Certificate.CRT, set)",
            WizardEngine.Explain(new DsmException(105, "SYNO.Core.Certificate.CRT", "set", "DSM says no.")));
        Assert.Equal("Wrong password.", WizardEngine.Explain(new DsmSignInException(SignInFailure.WrongNameOrPassword, "Wrong password.")));
        Assert.Equal("No SSH service answered.", WizardEngine.Explain(new NasShellException(ShellFailure.Unreachable, "No SSH service answered.")));
        Assert.Equal("It did not present a certificate.", WizardEngine.Explain(new CertificateProbeException("It did not present a certificate.")));
        Assert.Contains("not answered in time", WizardEngine.Explain(new TaskCanceledException()), StringComparison.Ordinal);
        Assert.Equal("The token lacks a permission.", WizardEngine.Explain(new CloudflareApiException("The token lacks a permission.")));
        Assert.Equal("A network request failed: Connection refused", WizardEngine.Explain(new HttpRequestException("Connection refused")));
        Assert.Equal("It did not answer within 25 seconds.", WizardEngine.Explain(new TimeoutException("It did not answer within 25 seconds.")));
        Assert.Equal(
            "Something unexpected went wrong: Index was out of range. The log has the details.",
            WizardEngine.Explain(new ArgumentOutOfRangeException(null, "Index was out of range.")));
    }

    [Fact]
    public async Task Stopping_puts_the_step_back_to_not_started_so_the_next_run_resumes_there()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        _optional.Behaviour = async (_, _, cancellationToken) =>
        {
            await stop.CancelAsync();
            cancellationToken.ThrowIfCancellationRequested();
            return StepResult.Done("never");
        };

        await _engine.RunAsync(stop.Token);

        Assert.Equal(new[] { StepState.Done, StepState.Pending, StepState.Pending }, States());
        Assert.Equal(StoppedMessage, _engine.StatusOf("optional").Message);
        Assert.False(_engine.IsRunning);
        Assert.Contains("Stopped by the person.", _log.Messages(LogLevel.Warning));
        Assert.Empty(_log.Messages(LogLevel.Error));

        _optional.Behaviour = (_, _, _) => Task.FromResult(StepResult.Done("ok"));
        await _engine.RunAsync(Ct);

        Assert.Equal(new[] { 1, 2, 1 }, Runs());
        Assert.True(_engine.IsComplete);
    }

    [Fact]
    public async Task A_timeout_inside_a_step_is_a_failure_not_a_stop()
    {
        _first.Behaviour = (_, _, _) => throw new TaskCanceledException("The request was canceled due to the configured timeout.");

        await _engine.RunAsync(Ct);

        Assert.Equal(StepState.Failed, StateOf(_first));
        Assert.NotEqual(StoppedMessage, _engine.StatusOf("first").Message);
    }

    [Fact]
    public async Task A_second_run_started_while_one_is_in_progress_does_nothing()
    {
        var gate = new TaskCompletionSource<StepResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _first.Behaviour = (_, _, _) => gate.Task;

        var run = _engine.RunAsync(Ct);
        var second = _engine.RunAsync(Ct);
        var third = _engine.RerunFromAsync("first", Ct);

        Assert.True(second.IsCompletedSuccessfully);
        Assert.True(third.IsCompletedSuccessfully);
        Assert.False(run.IsCompleted);
        Assert.Equal(1, _first.Runs);
        Assert.Equal(new[] { true }, _running);

        gate.SetResult(StepResult.Done("ok"));
        await run.WaitAsync(TimeSpan.FromSeconds(15), Ct);

        Assert.Equal(new[] { 1, 1, 1 }, Runs());
        Assert.Equal(new[] { true, false }, _running);
    }

    // ----- what the engine publishes -------------------------------------------------

    [Fact]
    public async Task Every_change_of_a_step_is_published_in_order()
    {
        _optional.Behaviour = (_, _, _) => Task.FromResult(StepResult.NeedsInput("Type the name."));

        await _engine.RunAsync(Ct);

        Assert.Equal(
            new[]
            {
                new StepStatus("first", StepState.Running, "Working …"),
                new StepStatus("first", StepState.Done, "first is done"),
                new StepStatus("optional", StepState.Running, "Working …"),
                new StepStatus("optional", StepState.NeedsInput, "Type the name.")
            },
            _statuses);
    }

    [Fact]
    public async Task The_start_and_the_end_of_a_run_are_published_also_when_it_ends_badly()
    {
        _first.Behaviour = (_, _, _) => throw new InvalidOperationException("boom");

        await _engine.RunAsync(Ct);

        Assert.Equal(new[] { true, false }, _running);
    }

    [Fact]
    public async Task What_a_step_reports_reaches_the_activity_list_with_the_time_and_the_log()
    {
        _first.Behaviour = (_, report, _) =>
        {
            report.Info("Looked at the store.");
            _timeline.Advance(TimeSpan.FromSeconds(5));
            report.Success("Found the app.");
            report.Warning("It is an old version.");
            return Task.FromResult(StepResult.Done("ok"));
        };

        await _engine.RunAsync(Ct);

        Assert.Equal(
            new[]
            {
                new StepActivity("first", FakeTimeline.Start, LogLevel.Info, "Looked at the store."),
                new StepActivity("first", FakeTimeline.Start.AddSeconds(5), LogLevel.Success, "Found the app."),
                new StepActivity("first", FakeTimeline.Start.AddSeconds(5), LogLevel.Warning, "It is an old version.")
            },
            _activities);
        Assert.Contains(_log.Entries, entry => entry is { Level: LogLevel.Warning, Source: "first", Message: "It is an old version." });
    }

    [Fact]
    public async Task Waiting_for_the_person_shows_on_the_step_and_in_the_activity_list()
    {
        _first.Behaviour = (_, report, _) =>
        {
            report.Waiting("Sign in to Cloudflare in the browser.");
            return Task.FromResult(StepResult.Done("ok"));
        };

        await _engine.RunAsync(Ct);

        Assert.Contains(new StepStatus("first", StepState.WaitingForYou, "Sign in to Cloudflare in the browser."), _statuses);
        Assert.Equal("Sign in to Cloudflare in the browser.", Assert.Single(_activities).Message);
    }

    [Fact]
    public async Task A_status_line_replaces_the_previous_one_without_filling_the_activity_list()
    {
        _first.Behaviour = (_, report, _) =>
        {
            report.Working("Installing the app …");
            report.Working("Starting the app …");
            return Task.FromResult(StepResult.Done("ok"));
        };

        await _engine.RunAsync(Ct);

        Assert.Contains(new StepStatus("first", StepState.Running, "Installing the app …"), _statuses);
        Assert.Contains(new StepStatus("first", StepState.Running, "Starting the app …"), _statuses);
        Assert.Empty(_activities);
    }

    [Fact]
    public async Task A_status_line_with_a_running_counter_is_logged_once_not_once_per_tick()
    {
        _first.Behaviour = (_, report, _) =>
        {
            report.Working("Home Assistant is restarting … 3 s");
            report.Working("Home Assistant is restarting … 6 s");
            report.Working("Home Assistant is restarting … 12 s");
            report.Working("Home Assistant is starting up … 15 s");
            report.Working("Home Assistant is restarting … 18 s");
            return Task.FromResult(StepResult.Done("ok"));
        };

        await _engine.RunAsync(Ct);

        Assert.Equal(
            new[]
            {
                "Home Assistant is restarting … 3 s",
                "Home Assistant is starting up … 15 s",
                "Home Assistant is restarting … 18 s"
            },
            _log.Messages(LogLevel.Info).Where(line => line.StartsWith("Home Assistant is", StringComparison.Ordinal)));
        Assert.Equal(5, _statuses.Count(status => status.Message.StartsWith("Home Assistant is", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Technical_detail_goes_to_the_log_only()
    {
        _first.Behaviour = (_, report, _) =>
        {
            report.Detail("Read the SSH switch: SYNO.Core.Terminal.get -> ok in 12 ms");
            return Task.FromResult(StepResult.Done("ok"));
        };

        await _engine.RunAsync(Ct);

        Assert.Contains("Read the SSH switch: SYNO.Core.Terminal.get -> ok in 12 ms", _log.Messages(LogLevel.Trace));
        Assert.Empty(_activities);
        Assert.Equal(2, _statuses.Count(status => status.StepId == "first"));
    }

    [Fact]
    public async Task The_log_tells_which_step_started_and_how_it_ended()
    {
        _last.Behaviour = (_, _, _) => Task.FromResult(StepResult.NeedsInput("Paste the token."));

        await _engine.RunAsync(Ct);

        Assert.Contains(_log.Entries, entry => entry is { Source: "first", Message: "Step 1 of 3 started: The first step" });
        Assert.Contains(_log.Entries, entry => entry is { Source: "first", Level: LogLevel.Success, Message: "Done: first is done" });
        Assert.Contains(_log.Entries, entry => entry is { Source: "last", Message: "Step 3 of 3 started: The last step" });
        Assert.Contains(_log.Entries, entry => entry is { Source: "last", Level: LogLevel.Info, Message: "Waiting for input: Paste the token." });
    }

    private static Task<StepResult> Note(List<string> order, string id)
    {
        order.Add(id);
        return Task.FromResult(StepResult.Done(id + " is done"));
    }

    private sealed class FakeStep(string id, bool canSkip = false) : ISetupStep
    {
        public string Id { get; } = id;

        public string Title => "The " + Id + " step";

        public bool CanSkip { get; } = canSkip;

        public int Runs { get; private set; }

        public Func<SetupSession, IStepReporter, CancellationToken, Task<StepResult>> Behaviour { get; set; } =
            (_, _, _) => Task.FromResult(StepResult.Done(id + " is done"));

        public Task<StepResult> RunAsync(SetupSession session, IStepReporter report, CancellationToken cancellationToken)
        {
            Runs++;
            return Behaviour(session, report, cancellationToken);
        }
    }
}
