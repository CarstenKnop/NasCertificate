using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Threading;
using NasCertificate.Core.Abstractions;
using Serilog;
using Serilog.Events;
using CoreLogLevel = NasCertificate.Core.Abstractions.LogLevel;

namespace NasCertificate.App.Services;

/// <summary>Where the application keeps its files. All of it is outside the source tree.</summary>
public static class AppPaths
{
    public static string DataFolder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "NasCertificate");

    public static string LogFolder { get; } = Path.Combine(DataFolder, "logs");

    public static string SettingsFile { get; } = Path.Combine(DataFolder, "settings.json");
}

/// <summary>
/// Writes the application log to a rolling file.
/// <para>
/// The list in the window is bounded and gone when the window closes - the wrong property
/// when working out afterwards why a step failed. The file keeps fourteen days.
/// </para>
/// </summary>
public sealed class SerilogAppLog(ILogger logger) : IAppLog
{
    /// <summary>
    /// Builds the Serilog pipeline. Done before dependency injection exists so that
    /// start-up itself is recorded.
    /// </summary>
    public static Serilog.Core.Logger CreateLogger()
    {
        Directory.CreateDirectory(AppPaths.LogFolder);

        return new LoggerConfiguration()
            .MinimumLevel.Debug()
            .Enrich.WithProperty("Source", "App")
            .WriteTo.Debug(
                formatProvider: CultureInfo.InvariantCulture,
                outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {Source} {Message:lj}{NewLine}{Exception}")
            .WriteTo.File(
                Path.Combine(AppPaths.LogFolder, "nas-certificate-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14,
                fileSizeLimitBytes: 16L * 1024 * 1024,
                rollOnFileSizeLimit: true,
                shared: true,
                flushToDiskInterval: TimeSpan.FromSeconds(1),
                formatProvider: CultureInfo.InvariantCulture,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] [{Source}] {Message:lj}{NewLine}{Exception}")
            .CreateLogger();
    }

    public void Write(CoreLogLevel level, string source, string message) =>
        logger
            .ForContext("Source", source)
            .Write(ToSerilog(level), "{Message}", message);

    /// <summary>"Success" has no Serilog equivalent; it is a normal outcome, so Information.</summary>
    private static LogEventLevel ToSerilog(CoreLogLevel level) => level switch
    {
        CoreLogLevel.Trace => LogEventLevel.Debug,
        CoreLogLevel.Warning => LogEventLevel.Warning,
        CoreLogLevel.Error => LogEventLevel.Error,
        _ => LogEventLevel.Information
    };
}

/// <summary>
/// Feeds the log shown in the window. Entries arrive from worker threads, so every append
/// is marshalled to the dispatcher, and the list is bounded to keep memory flat.
/// </summary>
public sealed class UiAppLog(Dispatcher dispatcher) : IAppLog
{
    private const int Capacity = 800;

    /// <summary>Newest entry last.</summary>
    public ObservableCollection<LogEntry> Entries { get; } = [];

    public void Write(CoreLogLevel level, string source, string message)
    {
        var entry = new LogEntry(DateTimeOffset.Now, level, source, message);

        if (dispatcher.CheckAccess())
        {
            Append(entry);
        }
        else
        {
            dispatcher.BeginInvoke(DispatcherPriority.Background, () => Append(entry));
        }
    }

    private void Append(LogEntry entry)
    {
        Entries.Add(entry);

        while (Entries.Count > Capacity)
        {
            Entries.RemoveAt(0);
        }
    }
}

/// <summary>
/// Routes WPF data-binding failures into the application log.
/// <para>
/// A broken binding normally writes one line to the debugger and then fails silently: the
/// control simply shows nothing. Promoting those to warnings makes a XAML mistake visible
/// in the same place as everything else.
/// </para>
/// </summary>
public sealed class BindingErrorListener : TraceListener
{
    private readonly IAppLog _log;
    private readonly StringBuilder _pending = new();

    private BindingErrorListener(IAppLog log) => _log = log;

    public static void Attach(IAppLog log)
    {
        PresentationTraceSources.Refresh();

        var source = PresentationTraceSources.DataBindingSource;
        source.Listeners.Add(new BindingErrorListener(log));
        source.Switch.Level = SourceLevels.Warning;
    }

    public override void Write(string? message)
    {
        if (message is not null)
        {
            _pending.Append(message);
        }
    }

    public override void WriteLine(string? message)
    {
        Write(message);

        var text = _pending.ToString().Trim();
        _pending.Clear();

        if (text.Length > 0)
        {
            _log.Warning("Binding", text);
        }
    }
}
