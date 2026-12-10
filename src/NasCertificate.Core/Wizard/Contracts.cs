using NasCertificate.Core.Abstractions;

namespace NasCertificate.Core.Wizard;

/// <summary>Stable identifiers of the eight steps, in order.</summary>
public static class StepIds
{
    public const string Connect = "connect";
    public const string Name = "name";
    public const string Record = "record";
    public const string Prepare = "prepare";
    public const string Issue = "issue";
    public const string Install = "install";
    public const string Renewal = "renewal";
    public const string Finish = "finish";
}

public enum StepState
{
    /// <summary>Not started.</summary>
    Pending,

    /// <summary>The application is working.</summary>
    Running,

    /// <summary>The application is waiting for the person to do something outside it, e.g. in the browser.</summary>
    WaitingForYou,

    /// <summary>The step stopped because it needs something typed or chosen in the application.</summary>
    NeedsInput,

    Done,

    /// <summary>The person chose not to do this step.</summary>
    Skipped,

    Failed
}

public enum StepOutcome
{
    Done,
    NeedsInput,
    Failed
}

/// <param name="Outcome">How the step ended.</param>
/// <param name="Message">One or two sentences for the person.</param>
/// <param name="Detail">Extra technical detail for the log.</param>
public sealed record StepResult(StepOutcome Outcome, string Message, string? Detail = null)
{
    public static StepResult Done(string message) => new(StepOutcome.Done, message);

    public static StepResult NeedsInput(string message) => new(StepOutcome.NeedsInput, message);

    public static StepResult Failed(string message, string? detail = null) => new(StepOutcome.Failed, message, detail);
}

public sealed record StepStatus(string StepId, StepState State, string Message);

public sealed record StepActivity(string StepId, DateTimeOffset Timestamp, LogLevel Level, string Message);

/// <summary>How a step tells the person - and the log - what it is doing.</summary>
public interface IStepReporter
{
    /// <summary>Something that happened; shown in the step's activity list.</summary>
    void Info(string message);

    void Success(string message);

    void Warning(string message);

    /// <summary>What the application is doing right now; replaces the previous status line.</summary>
    void Working(string message);

    /// <summary>The application is waiting for the person to act outside it.</summary>
    void Waiting(string message);

    /// <summary>Technical detail for the log file only.</summary>
    void Detail(string message);
}

/// <summary>
/// One step of the set-up.
/// <para>
/// The contract that makes the wizard safe to re-run: <see cref="RunAsync"/> first finds
/// out whether the step's outcome already holds and returns <see cref="StepOutcome.Done"/>
/// without changing anything if it does. A step that cannot continue without the person
/// returns <see cref="StepOutcome.NeedsInput"/>; the input is written to the
/// <see cref="SetupSession"/> and the step is run again.
/// </para>
/// </summary>
public interface ISetupStep
{
    string Id { get; }

    string Title { get; }

    /// <summary>True when the set-up works without this step. None of the eight is optional; the engine supports it all the same.</summary>
    bool CanSkip { get; }

    Task<StepResult> RunAsync(SetupSession session, IStepReporter report, CancellationToken cancellationToken);
}
