namespace NasCertificate.Core.Abstractions;

/// <summary>
/// Time as the wizard sees it: "what time is it" and "wait this long".
/// <para>
/// Several steps poll - for a DNS record to become visible, for the scheduled task to
/// finish - with limits measured in minutes. Behind this seam a test replaces both the
/// clock and the wait, so a ten minute timeout is exercised in a millisecond.
/// </para>
/// </summary>
public interface ITimeline
{
    DateTimeOffset UtcNow { get; }

    Task DelayAsync(TimeSpan duration, CancellationToken cancellationToken);
}

public sealed class SystemTimeline : ITimeline
{
    public static readonly SystemTimeline Instance = new();

    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;

    public Task DelayAsync(TimeSpan duration, CancellationToken cancellationToken) =>
        Task.Delay(duration, cancellationToken);
}

/// <summary>Hands an address to the person's default browser.</summary>
public interface IBrowserLauncher
{
    /// <returns>False when the address was refused or the browser could not be started.</returns>
    bool Open(Uri address);
}
