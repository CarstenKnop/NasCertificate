using System.Runtime.InteropServices;
using System.Windows;
using NasCertificate.Core.Abstractions;
using NasCertificate.Core.Wizard;

namespace NasCertificate.App.Services;

/// <summary>
/// Starts and stops runs of the wizard engine on behalf of the view models.
/// <para>
/// A run goes onto the thread pool, so the window never waits for the network; the engine
/// itself guarantees that only one run is active at a time.
/// </para>
/// </summary>
public sealed class WizardRunner(WizardEngine engine, IAppLog log) : IDisposable
{
    private CancellationTokenSource? _stop;

    public WizardEngine Engine => engine;

    public bool IsRunning => engine.IsRunning;

    /// <summary>Carries on from the first step that is not complete.</summary>
    public void Continue() => Start(token => engine.RunAsync(token));

    /// <summary>Runs a step again, and the steps after it.</summary>
    public void RerunFrom(string stepId) => Start(token => engine.RerunFromAsync(stepId, token));

    public void SkipAndContinue(string stepId)
    {
        if (engine.Skip(stepId))
        {
            Continue();
        }
    }

    public void Stop() => _stop?.Cancel();

    public void Dispose()
    {
        _stop?.Cancel();
        _stop?.Dispose();
        _stop = null;
    }

    private void Start(Func<CancellationToken, Task> run)
    {
        if (engine.IsRunning)
        {
            return;
        }

        _stop?.Dispose();
        _stop = new CancellationTokenSource();

        var token = _stop.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await run(token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // The engine turns step failures into states; anything arriving here is a defect.
                log.Error("Wizard", "The run ended unexpectedly: " + ex);
            }
        });
    }
}

public static class ClipboardHelper
{
    /// <summary>Copies text; the clipboard can be held by another program for a moment, which is not worth a crash.</summary>
    public static bool TryCopy(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        try
        {
            Clipboard.SetDataObject(text, copy: true);
            return true;
        }
        catch (Exception ex) when (ex is COMException or ExternalException)
        {
            return false;
        }
    }
}
