using NasCertificate.Core.Security;

namespace NasCertificate.Core.Abstractions;

public enum LogLevel
{
    Trace,
    Info,
    Success,
    Warning,
    Error
}

/// <param name="Timestamp">When the entry was produced.</param>
/// <param name="Level">Severity; drives the word and colour shown beside the line.</param>
/// <param name="Source">Short tag for the part of the application that wrote it.</param>
/// <param name="Message">Human readable text. Never contains a secret.</param>
public readonly record struct LogEntry(
    DateTimeOffset Timestamp,
    LogLevel Level,
    string Source,
    string Message);

/// <summary>
/// The one logging seam of the application. Everything that happens is written here; the
/// desktop project fans it out to the window and to a rolling file.
/// </summary>
public interface IAppLog
{
    void Write(LogLevel level, string source, string message);
}

public static class AppLogExtensions
{
    public static void Trace(this IAppLog log, string source, string message) => log.Write(LogLevel.Trace, source, message);

    public static void Info(this IAppLog log, string source, string message) => log.Write(LogLevel.Info, source, message);

    public static void Success(this IAppLog log, string source, string message) => log.Write(LogLevel.Success, source, message);

    public static void Warning(this IAppLog log, string source, string message) => log.Write(LogLevel.Warning, source, message);

    public static void Error(this IAppLog log, string source, string message) => log.Write(LogLevel.Error, source, message);
}

/// <summary>Discards everything. Default for unit tests.</summary>
public sealed class NullAppLog : IAppLog
{
    public static readonly NullAppLog Instance = new();

    public void Write(LogLevel level, string source, string message)
    {
        // Intentionally empty.
    }
}

/// <summary>Writes every entry to each target in turn.</summary>
public sealed class CompositeAppLog(params IAppLog[] targets) : IAppLog
{
    public void Write(LogLevel level, string source, string message)
    {
        foreach (var target in targets)
        {
            target.Write(level, source, message);
        }
    }
}

/// <summary>
/// Removes secrets before an entry reaches a sink: first the exact values in use - the
/// password and the token the person typed - then anything that looks like a secret.
/// <para>
/// Call sites are written never to log a secret in the first place. This decorator is the
/// second line of defence: an exception message or a server reply quoted into a log line
/// can carry a secret nobody thought about.
/// </para>
/// </summary>
public sealed class RedactingAppLog(IAppLog inner, SecretRegistry? secrets = null) : IAppLog
{
    public void Write(LogLevel level, string source, string message) =>
        inner.Write(level, source, secrets is null ? Redactor.Redact(message) : secrets.Clean(message));
}
