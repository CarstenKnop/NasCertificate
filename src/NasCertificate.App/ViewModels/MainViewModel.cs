using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NasCertificate.App.Services;
using NasCertificate.Core.Abstractions;
using NasCertificate.Core.Wizard;

namespace NasCertificate.App.ViewModels;

/// <summary>Builds the view model that belongs to each step.</summary>
public sealed class StepViewModelFactory(
    WizardRunner runner,
    SetupSession session,
    IBrowserLauncher browser,
    ISettingsStore store)
{
    public StepViewModel Create(ISetupStep step, int number, int count) => step.Id switch
    {
        StepIds.Connect => new ConnectStepViewModel(step, number, count, runner, session),
        StepIds.Name => new NameStepViewModel(step, number, count, runner, session, store),
        StepIds.Record => new TokenStepViewModel(step, number, count, runner, session, browser),
        StepIds.Issue => new TokenStepViewModel(step, number, count, runner, session, browser),
        StepIds.Renewal => new RenewalStepViewModel(step, number, count, runner, session),
        StepIds.Finish => new FinishStepViewModel(step, number, count, runner, session, browser),
        _ => new StepViewModel(step, number, count, runner, session)
    };
}

/// <summary>
/// The window's view model: the eight steps, which one is on screen, the picture of the
/// route, and the diagnostic log. It listens to the engine - which reports from a worker
/// thread - and brings every report onto the UI thread before anything is touched.
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private readonly WizardRunner _runner;
    private readonly SetupSession _session;
    private readonly Dispatcher _dispatcher;
    private readonly IAppLog _log;
    private readonly Dictionary<string, StepViewModel> _byId;

    public MainViewModel(
        WizardRunner runner,
        SetupSession session,
        StepViewModelFactory factory,
        UiAppLog uiLog,
        IAppLog log,
        Dispatcher dispatcher)
    {
        _runner = runner;
        _session = session;
        _dispatcher = dispatcher;
        _log = log;

        var engine = runner.Engine;
        var count = engine.Steps.Count;

        Steps = [.. engine.Steps.Select((step, index) => factory.Create(step, index + 1, count))];
        _byId = Steps.ToDictionary(step => step.Id);

        LogEntries = uiLog.Entries;
        Diagram = new DiagramViewModel();

        _selectedStep = Steps[0];
        _progressText = string.Empty;
        _headline = string.Empty;

        engine.StatusChanged += status => OnUi(() => Apply(status));
        engine.Activity += activity => OnUi(() => Add(activity));
        engine.RunningChanged += running => OnUi(() => SetRunning(running));

        Summarise();
    }

    public IReadOnlyList<StepViewModel> Steps { get; }

    public ObservableCollection<LogEntry> LogEntries { get; }

    public DiagramViewModel Diagram { get; }

    public string LogFolder => AppPaths.LogFolder;

    [ObservableProperty]
    private StepViewModel _selectedStep;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(StopCommand))]
    private bool _isRunning;

    [ObservableProperty]
    private bool _isComplete;

    [ObservableProperty]
    private string _progressText;

    [ObservableProperty]
    private string _headline;

    [ObservableProperty]
    private double _progress;

    [ObservableProperty]
    private bool _isLogOpen;

    /// <summary>Called once the window is on screen: the wizard starts by itself.</summary>
    public void Start()
    {
        _log.Info("App", "Window ready; starting the wizard.");
        _runner.Continue();
    }

    /// <summary>
    /// Shows a prepared state without running anything: used by the showcase, which presents
    /// the window with example data.
    /// </summary>
    public void Present(IEnumerable<StepStatus> statuses, IEnumerable<StepActivity> activities, bool running, string selectedStepId)
    {
        foreach (var activity in activities)
        {
            Add(activity);
        }

        foreach (var status in statuses)
        {
            Apply(status);
        }

        SetRunning(running);

        if (_byId.TryGetValue(selectedStepId, out var selected))
        {
            SelectedStep = selected;
        }
    }

    public void Dispose()
    {
        foreach (var step in Steps.OfType<IDisposable>())
        {
            step.Dispose();
        }
    }

    private bool CanStop() => IsRunning;

    [RelayCommand(CanExecute = nameof(CanStop))]
    private void Stop() => _runner.Stop();

    [RelayCommand]
    private void OpenLogFolder() => ShellBrowserLauncher.OpenFolder(AppPaths.LogFolder);

    [RelayCommand]
    private void ToggleLog() => IsLogOpen = !IsLogOpen;

    private void Apply(StepStatus status)
    {
        if (!_byId.TryGetValue(status.StepId, out var step))
        {
            return;
        }

        step.Apply(status);

        // Follow the action: whatever is being worked on, or wants attention, is on screen.
        if (status.State is StepState.Running or StepState.WaitingForYou or StepState.NeedsInput or StepState.Failed)
        {
            SelectedStep = step;
        }

        Summarise();
    }

    private void Add(StepActivity activity)
    {
        if (_byId.TryGetValue(activity.StepId, out var step))
        {
            step.Add(activity);
        }
    }

    private void SetRunning(bool running)
    {
        IsRunning = running;

        foreach (var step in Steps)
        {
            step.SetWizardRunning(running);
        }

        if (running)
        {
            return;
        }

        // A run can change what other steps show - the name, the plan, the result.
        foreach (var step in Steps)
        {
            step.Refresh();
        }

        if (_runner.Engine.IsComplete && _byId.TryGetValue(StepIds.Finish, out var finish))
        {
            SelectedStep = finish;
        }

        Summarise();
    }

    private void Summarise()
    {
        var done = Steps.Count(step => step.State is StepState.Done or StepState.Skipped);

        Progress = Steps.Count == 0 ? 0 : (double)done / Steps.Count;
        ProgressText = string.Create(CultureInfo.InvariantCulture, $"{done} of {Steps.Count} steps complete");
        IsComplete = done == Steps.Count;

        var current = Steps.FirstOrDefault(step => step.State is not (StepState.Done or StepState.Skipped));

        Headline = current switch
        {
            null => "Finished - DSM opens at " + _session.HomeUrl + " with a trusted certificate",
            { State: StepState.Failed } => "Step " + current.NumberText + " needs attention: " + current.Title,
            { State: StepState.NeedsInput or StepState.WaitingForYou } => "Your turn in step " + current.NumberText + ": " + current.Title,
            { State: StepState.Running } => "Working on step " + current.NumberText + ": " + current.Title,
            _ => "Next: step " + current.NumberText + " - " + current.Title
        };

        Diagram.Update(StateOf, _session);
    }

    private StepState StateOf(string stepId) =>
        _byId.TryGetValue(stepId, out var step) ? step.State : StepState.Pending;

    private void OnUi(Action action)
    {
        if (_dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            _dispatcher.BeginInvoke(DispatcherPriority.Normal, action);
        }
    }
}
