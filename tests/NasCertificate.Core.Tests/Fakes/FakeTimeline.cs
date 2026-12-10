using NasCertificate.Core.Abstractions;

namespace NasCertificate.Core.Tests.Fakes;

/// <summary>
/// A clock that only moves when somebody waits on it: a delay returns at once and pushes
/// the time forward by the requested amount.
/// </summary>
public sealed class FakeTimeline : ITimeline
{
    public static readonly DateTimeOffset Start = new(2026, 1, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly Lock _gate = new();
    private DateTimeOffset _now = Start;
    private int _delays;

    public DateTimeOffset UtcNow
    {
        get
        {
            lock (_gate)
            {
                return _now;
            }
        }
    }

    /// <summary>How much time has passed since the clock was created.</summary>
    public TimeSpan Elapsed => UtcNow - Start;

    /// <summary>How many times something waited.</summary>
    public int Delays => Volatile.Read(ref _delays);

    /// <summary>Called after every delay, with the clock already advanced.</summary>
    public Action? OnDelay { get; set; }

    public void Advance(TimeSpan by)
    {
        lock (_gate)
        {
            _now += by;
        }
    }

    public Task DelayAsync(TimeSpan duration, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled(cancellationToken);
        }

        Advance(duration);
        Interlocked.Increment(ref _delays);
        OnDelay?.Invoke();

        return Task.CompletedTask;
    }
}
