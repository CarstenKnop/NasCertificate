using System.Text.RegularExpressions;
using NasCertificate.Core.Abstractions;
using NasCertificate.Core.Cloudflare;
using NasCertificate.Core.Dsm;
using NasCertificate.Core.Nas;
using NasCertificate.Core.Net;
using NasCertificate.Core.Security;

namespace NasCertificate.Core.Wizard;

/// <summary>
/// Runs the steps in order and keeps track of where each one stands.
/// <para>
/// A run starts at the first step that is neither done nor skipped and continues until a
/// step needs the person, fails, or the last step completes. The engine knows nothing
/// about windows; it publishes what happens and the desktop project listens.
/// </para>
/// </summary>
public sealed partial class WizardEngine
{
    private const string Source = "Wizard";

    private readonly ISetupStep[] _steps;
    private readonly StepStatus[] _status;
    private readonly IAppLog _log;
    private readonly ITimeline _timeline;
    private readonly SecretRegistry _secrets;

    private int _running;

    public WizardEngine(IEnumerable<ISetupStep> steps, SetupSession session, IAppLog log, ITimeline timeline, SecretRegistry? secrets = null)
    {
        _steps = [.. steps];
        _status = [.. _steps.Select(step => new StepStatus(step.Id, StepState.Pending, string.Empty))];
        _log = log;
        _timeline = timeline;
        _secrets = secrets ?? new SecretRegistry();
        Session = session;
    }

    public SetupSession Session { get; }

    public IReadOnlyList<ISetupStep> Steps => _steps;

    public bool IsRunning => Volatile.Read(ref _running) == 1;

    /// <summary>Raised on whatever thread the run is on; listeners marshal as they need.</summary>
    public event Action<StepStatus>? StatusChanged;

    public event Action<StepActivity>? Activity;

    public event Action<bool>? RunningChanged;

    public StepStatus StatusOf(string stepId) => _status[IndexOf(stepId)];

    /// <summary>True once every step is done or skipped.</summary>
    public bool IsComplete => _status.All(status => status.State is StepState.Done or StepState.Skipped);

    /// <summary>Runs from the first step that is not complete. Does nothing if a run is in progress.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
        {
            return;
        }

        RunningChanged?.Invoke(true);

        try
        {
            for (var i = 0; i < _steps.Length; i++)
            {
                if (_status[i].State is StepState.Done or StepState.Skipped)
                {
                    continue;
                }

                if (!await RunStepAsync(i, cancellationToken).ConfigureAwait(false))
                {
                    return;
                }
            }

            _log.Success(Source, "Every step is complete.");
        }
        finally
        {
            Volatile.Write(ref _running, 0);
            RunningChanged?.Invoke(false);
        }
    }

    /// <summary>Runs a step again, and everything after it that was not skipped.</summary>
    public Task RerunFromAsync(string stepId, CancellationToken cancellationToken)
    {
        Reset(stepId);
        return RunAsync(cancellationToken);
    }

    /// <summary>Puts a step, and the non-skipped steps after it, back to "not started".</summary>
    public void Reset(string stepId)
    {
        if (IsRunning)
        {
            return;
        }

        var from = IndexOf(stepId);

        for (var i = from; i < _steps.Length; i++)
        {
            if (i == from || _status[i].State != StepState.Skipped)
            {
                Set(i, StepState.Pending, string.Empty);
            }
        }
    }

    /// <summary>Marks an optional step as deliberately not done.</summary>
    public bool Skip(string stepId)
    {
        var index = IndexOf(stepId);

        if (IsRunning || !_steps[index].CanSkip)
        {
            return false;
        }

        Set(index, StepState.Skipped, "Skipped - you can come back to this step at any time.");
        _log.Info(_steps[index].Id, "Skipped by the person.");

        return true;
    }

    private async Task<bool> RunStepAsync(int index, CancellationToken cancellationToken)
    {
        var step = _steps[index];
        var reporter = new Reporter(this, index);

        Set(index, StepState.Running, "Working …");
        _log.Info(step.Id, $"Step {index + 1} of {_steps.Length} started: {step.Title}");

        StepResult result;

        try
        {
            result = await step.RunAsync(Session, reporter, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Set(index, StepState.Pending, "Stopped. Press Continue to carry on from here.");
            _log.Warning(step.Id, "Stopped by the person.");
            return false;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Error(step.Id, "Failed with " + ex.GetType().Name + ": " + ex);
            Set(index, StepState.Failed, Explain(ex));
            return false;
        }

        switch (result.Outcome)
        {
            case StepOutcome.Done:
                _log.Success(step.Id, "Done: " + result.Message);
                Set(index, StepState.Done, result.Message);
                return true;

            case StepOutcome.NeedsInput:
                _log.Info(step.Id, "Waiting for input: " + result.Message);
                Set(index, StepState.NeedsInput, result.Message);
                return false;

            default:
                _log.Error(step.Id, "Failed: " + result.Message + (result.Detail is null ? string.Empty : " | " + result.Detail));
                Set(index, StepState.Failed, result.Message);
                return false;
        }
    }

    /// <summary>Turns an exception into something a person can act on.</summary>
    internal static string Explain(Exception exception) => exception switch
    {
        NeedsYouException needsYou =>
            needsYou.Message,
        DsmException { IsSessionLost: true } =>
            "The sign-in to DSM is no longer valid. Go back to step 1 and sign in again.",
        DsmException dsm =>
            dsm.Message + " (" + dsm.Api + ", " + dsm.Method + ")",
        DsmSignInException signIn =>
            signIn.Message,
        NasShellException shell =>
            shell.Message,
        CloudflareApiException cloudflare =>
            cloudflare.Message,
        CertificateProbeException probe =>
            probe.Message,
        HttpRequestException http =>
            "A network request failed: " + http.Message,
        TaskCanceledException =>
            "A request was not answered in time. Check that the NAS and the internet connection are up, then retry.",
        TimeoutException timeout =>
            timeout.Message,
        _ =>
            "Something unexpected went wrong: " + exception.Message + " The log has the details."
    };

    private void Set(int index, StepState state, string message)
    {
        // Whatever is shown passes the same filter as whatever is logged.
        var status = new StepStatus(_steps[index].Id, state, _secrets.Scrub(message));
        _status[index] = status;
        StatusChanged?.Invoke(status);
    }

    private int IndexOf(string stepId)
    {
        var index = Array.FindIndex(_steps, step => step.Id == stepId);

        return index >= 0 ? index : throw new ArgumentException("Unknown step: " + stepId, nameof(stepId));
    }

    [GeneratedRegex(@"\d+")]
    private static partial Regex Digits();

    private sealed class Reporter(WizardEngine engine, int index) : IStepReporter
    {
        private readonly string _stepId = engine._steps[index].Id;
        private string _lastStatusShape = string.Empty;

        public void Info(string message) => Publish(LogLevel.Info, message);

        public void Success(string message) => Publish(LogLevel.Success, message);

        public void Warning(string message) => Publish(LogLevel.Warning, message);

        public void Working(string message)
        {
            engine.Set(index, StepState.Running, message);
            LogStatusOnce(message);
        }

        public void Waiting(string message)
        {
            engine.Set(index, StepState.WaitingForYou, message);
            Publish(LogLevel.Info, message);
        }

        public void Detail(string message) => engine._log.Trace(_stepId, message);

        private void Publish(LogLevel level, string message)
        {
            engine._log.Write(level, _stepId, message);
            engine.Activity?.Invoke(new StepActivity(_stepId, engine._timeline.UtcNow, level, engine._secrets.Clean(message)));
        }

        /// <summary>
        /// Status lines often carry a running counter ("… 12 s"). Each distinct sentence is
        /// logged once, so the file shows the sequence without a line per tick.
        /// </summary>
        private void LogStatusOnce(string message)
        {
            var shape = Digits().Replace(message, "#");

            if (shape == _lastStatusShape)
            {
                return;
            }

            _lastStatusShape = shape;
            engine._log.Info(_stepId, message);
        }
    }
}
