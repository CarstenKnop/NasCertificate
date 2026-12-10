using NasCertificate.Core.Wizard;

namespace NasCertificate.Core.Tests.Fakes;

public enum ReportKind
{
    Info,
    Success,
    Warning,
    Working,
    Waiting,
    Detail
}

public sealed record Reported(ReportKind Kind, string Message);

/// <summary>Keeps what a step told the person, in order.</summary>
public sealed class RecordingReporter : IStepReporter
{
    private readonly Lock _gate = new();
    private readonly List<Reported> _entries = [];

    public IReadOnlyList<Reported> Entries
    {
        get
        {
            lock (_gate)
            {
                return [.. _entries];
            }
        }
    }

    public IReadOnlyList<string> Infos => Of(ReportKind.Info);

    public IReadOnlyList<string> Successes => Of(ReportKind.Success);

    public IReadOnlyList<string> Warnings => Of(ReportKind.Warning);

    public IReadOnlyList<string> Workings => Of(ReportKind.Working);

    public IReadOnlyList<string> Waitings => Of(ReportKind.Waiting);

    public IReadOnlyList<string> Details => Of(ReportKind.Detail);

    /// <summary>Everything reported, one message per line.</summary>
    public string Text => string.Join("\n", Entries.Select(entry => entry.Kind + ": " + entry.Message));

    public void Info(string message) => Add(ReportKind.Info, message);

    public void Success(string message) => Add(ReportKind.Success, message);

    public void Warning(string message) => Add(ReportKind.Warning, message);

    public void Working(string message) => Add(ReportKind.Working, message);

    public void Waiting(string message) => Add(ReportKind.Waiting, message);

    public void Detail(string message) => Add(ReportKind.Detail, message);

    private IReadOnlyList<string> Of(ReportKind kind) =>
        [.. Entries.Where(entry => entry.Kind == kind).Select(entry => entry.Message)];

    private void Add(ReportKind kind, string message)
    {
        lock (_gate)
        {
            _entries.Add(new Reported(kind, message));
        }
    }
}
