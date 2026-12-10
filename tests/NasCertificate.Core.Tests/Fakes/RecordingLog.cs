using NasCertificate.Core.Abstractions;

namespace NasCertificate.Core.Tests.Fakes;

/// <summary>Keeps every log entry so a test can look at what was written.</summary>
public sealed class RecordingLog : IAppLog
{
    private readonly Lock _gate = new();
    private readonly List<LogEntry> _entries = [];

    public IReadOnlyList<LogEntry> Entries
    {
        get
        {
            lock (_gate)
            {
                return [.. _entries];
            }
        }
    }

    /// <summary>Everything that was written, one entry per line.</summary>
    public string Text => string.Join("\n", Entries.Select(entry => entry.Level + " [" + entry.Source + "] " + entry.Message));

    public IEnumerable<string> Messages(LogLevel level) =>
        Entries.Where(entry => entry.Level == level).Select(entry => entry.Message);

    public void Write(LogLevel level, string source, string message)
    {
        lock (_gate)
        {
            _entries.Add(new LogEntry(FakeTimeline.Start, level, source, message));
        }
    }
}
