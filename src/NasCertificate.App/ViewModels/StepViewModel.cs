using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NasCertificate.App.Services;
using NasCertificate.Core.Abstractions;
using NasCertificate.Core.Wizard;

namespace NasCertificate.App.ViewModels;

/// <summary>One line in a step's "what happened" list.</summary>
public sealed record ActivityLine(string Time, LogLevel Level, string Text);

/// <summary>
/// What the window shows for one step: its explanation, where it stands, what it did, and
/// the actions every step shares. Steps that need something from the person derive from
/// this and add their own inputs.
/// </summary>
public partial class StepViewModel : ObservableObject
{
    private const int MaxActivity = 200;

    public StepViewModel(ISetupStep step, int number, int count, WizardRunner runner, SetupSession session)
    {
        Step = step;
        Number = number;
        Count = count;
        Runner = runner;
        Session = session;
        Text = StepTexts.For(step.Id);
        _statusText = DefaultStatus(StepState.Pending);
    }

    public ISetupStep Step { get; }

    public int Number { get; }

    public int Count { get; }

    public StepText Text { get; }

    public string Id => Step.Id;

    public string Title => Text.Title;

    public string ShortTitle => Text.RailTitle;

    public string Purpose => Text.Purpose;

    public string ByHand => Text.ByHand;

    public string Position => string.Create(CultureInfo.InvariantCulture, $"STEP {Number} OF {Count}");

    public string NumberText => Number.ToString(CultureInfo.InvariantCulture);

    public ObservableCollection<ActivityLine> Activity { get; } = [];

    protected WizardRunner Runner { get; }

    protected SetupSession Session { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StateWord))]
    [NotifyPropertyChangedFor(nameof(IsBusy))]
    [NotifyPropertyChangedFor(nameof(IsDone))]
    [NotifyPropertyChangedFor(nameof(NeedsInput))]
    [NotifyPropertyChangedFor(nameof(ShowContinue))]
    [NotifyPropertyChangedFor(nameof(ContinueLabel))]
    [NotifyPropertyChangedFor(nameof(ShowRecheck))]
    [NotifyPropertyChangedFor(nameof(RecheckLabel))]
    [NotifyPropertyChangedFor(nameof(ShowSkip))]
    [NotifyPropertyChangedFor(nameof(AccessibleName))]
    private StepState _state;

    [ObservableProperty]
    private string _statusText;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActivity))]
    private int _activityCount;

    /// <summary>True while any run of the wizard is in progress - not only this step's.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    private bool _isWizardRunning;

    public bool IsIdle => !IsWizardRunning;

    public bool HasActivity => ActivityCount > 0;

    /// <summary>The state as a word, so it never depends on colour.</summary>
    public string StateWord => State switch
    {
        StepState.Running => "Working",
        StepState.WaitingForYou => "Waiting for you",
        StepState.NeedsInput => "Your turn",
        StepState.Done => "Done",
        StepState.Skipped => "Skipped",
        StepState.Failed => "Problem",
        _ => "Not started"
    };

    public bool IsBusy => State is StepState.Running or StepState.WaitingForYou;

    public bool IsDone => State == StepState.Done;

    public bool NeedsInput => State == StepState.NeedsInput;

    /// <summary>True when the step's own view offers the action for "your turn", so the shared Continue button is not needed then.</summary>
    protected virtual bool HasOwnInput => false;

    public bool ShowContinue =>
        State is StepState.Pending or StepState.Failed || (State == StepState.NeedsInput && !HasOwnInput);

    public string ContinueLabel => State == StepState.Failed ? "Retry" : "Continue";

    public bool ShowRecheck => State is StepState.Done or StepState.Skipped;

    public string RecheckLabel => State == StepState.Skipped ? "Do this step now" : "Check again";

    public bool ShowSkip => Step.CanSkip && State is StepState.Pending or StepState.NeedsInput or StepState.Failed;

    public string AccessibleName => string.Create(CultureInfo.InvariantCulture, $"Step {Number}: {Title}. {StateWord}.");

    /// <summary>Called on the UI thread when the engine reports a new state for this step.</summary>
    public void Apply(StepStatus status)
    {
        State = status.State;
        StatusText = status.Message.Length > 0 ? status.Message : DefaultStatus(status.State);
        Refresh();
    }

    public void Add(StepActivity activity)
    {
        Activity.Add(new ActivityLine(
            activity.Timestamp.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture),
            activity.Level,
            activity.Message));

        while (Activity.Count > MaxActivity)
        {
            Activity.RemoveAt(0);
        }

        ActivityCount = Activity.Count;
    }

    public void SetWizardRunning(bool running)
    {
        IsWizardRunning = running;
        ContinueCommand.NotifyCanExecuteChanged();
        RecheckCommand.NotifyCanExecuteChanged();
        SkipCommand.NotifyCanExecuteChanged();
        OnWizardRunningChanged();
    }

    /// <summary>Re-reads whatever this step shows from the session. Called after every state change.</summary>
    public virtual void Refresh()
    {
    }

    protected virtual void OnWizardRunningChanged()
    {
    }

    protected bool CanAct() => !IsWizardRunning;

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void Continue() => Runner.Continue();

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void Recheck() => Runner.RerunFrom(Id);

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void Skip() => Runner.SkipAndContinue(Id);

    private static string DefaultStatus(StepState state) => state switch
    {
        StepState.Pending => "This step has not started yet.",
        StepState.Running => "Working …",
        StepState.Done => "Done.",
        StepState.Skipped => "Skipped.",
        _ => string.Empty
    };
}
