using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NasCertificate.App.Services;
using NasCertificate.Core.Abstractions;
using NasCertificate.Core.Cloudflare;
using NasCertificate.Core.Nas;
using NasCertificate.Core.Wizard;

namespace NasCertificate.App.ViewModels;

/// <summary>Step 1: the address of the NAS and the sign-in.</summary>
public sealed partial class ConnectStepViewModel : StepViewModel
{
    public ConnectStepViewModel(ISetupStep step, int number, int count, WizardRunner runner, SetupSession session)
        : base(step, number, count, runner, session)
    {
        _address = session.NasAddressInput;
        _account = session.AccountInput;
    }

    protected override bool HasOwnInput => true;

    [ObservableProperty]
    private string _address;

    [ObservableProperty]
    private string _account;

    [ObservableProperty]
    private string _code = string.Empty;

    /// <summary>DSM asked for the six-digit code of the account's two-factor sign-in.</summary>
    [ObservableProperty]
    private bool _showCode;

    /// <summary>The password typed earlier in this run is still in memory, so the field may stay empty.</summary>
    [ObservableProperty]
    private bool _hasPassword;

    [ObservableProperty]
    private string _connectionSummary = string.Empty;

    /// <summary>Set when the NAS presents another certificate than the one remembered.</summary>
    [ObservableProperty]
    private bool _showChangedCertificate;

    [ObservableProperty]
    private string _changedCertificateText = string.Empty;

    public override void Refresh()
    {
        ShowCode = Session.CodeRequired && State != StepState.Done;
        HasPassword = Session.Password is not null;

        ConnectionSummary = State == StepState.Done && Session is { Info: { } info, Account: { } account, NasIp: { } address }
            ? info.Display + " at " + address + " · signed in as " + account
            : string.Empty;

        if (Session.ChangedCertificate is { } changed && State != StepState.Done)
        {
            ShowChangedCertificate = true;
            ChangedCertificateText =
                "Issued for " + changed.Subject + " by " + changed.Issuer + ", valid until " +
                changed.NotAfter.ToLocalTime().ToString("d MMMM yyyy", CultureInfo.InvariantCulture) +
                ". Fingerprint (SHA-256): " + changed.ShortFingerprint + " …";
        }
        else
        {
            ShowChangedCertificate = false;
            ChangedCertificateText = string.Empty;
        }
    }

    protected override void OnWizardRunningChanged() => TrustCertificateCommand.NotifyCanExecuteChanged();

    /// <summary>Called by the view with the content of the password field, which is cleared there.</summary>
    public void SignIn(string password)
    {
        if (IsWizardRunning)
        {
            return;
        }

        Session.NasAddressInput = Address;
        Session.AccountInput = Account;

        // An empty field keeps the password typed earlier in this run.
        if (password.Length > 0)
        {
            Session.Password = password;
        }

        Session.SignInCode = string.IsNullOrWhiteSpace(Code) ? null : Code.Trim();
        Code = string.Empty;

        Runner.RerunFrom(Id);
    }

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void TrustCertificate()
    {
        Session.AcceptedCertificate = Session.ChangedCertificate?.Sha256;
        Runner.RerunFrom(Id);
    }
}

/// <summary>Step 2: the home name and the approval to start.</summary>
public sealed partial class NameStepViewModel : StepViewModel
{
    private readonly ISettingsStore _store;

    public NameStepViewModel(ISetupStep step, int number, int count, WizardRunner runner, SetupSession session, ISettingsStore store)
        : base(step, number, count, runner, session)
    {
        _store = store;
        _name = session.HomeNameInput;
    }

    protected override bool HasOwnInput => true;

    public ObservableCollection<string> Plan { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckCommand))]
    private string _name;

    /// <summary>True when the name in the box is the one that has been checked.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCheck))]
    [NotifyPropertyChangedFor(nameof(ShowApprove))]
    private bool _isChecked;

    [ObservableProperty]
    private string _domainText = string.Empty;

    public bool ShowCheck => !IsChecked;

    public bool ShowApprove => IsChecked && State != StepState.Done;

    public override void Refresh()
    {
        UpdateChecked();

        DomainText = Session.Zone is { } zone && IsChecked
            ? "The name is free · domain " + zone.Zone + " is at Cloudflare"
            : string.Empty;

        Plan.Clear();

        if (IsChecked && Session.HomeName is { } checkedName)
        {
            foreach (var line in StepTexts.Plan(checkedName, Session.NasIp?.ToString() ?? "the NAS's home address"))
            {
                Plan.Add(line);
            }
        }

        OnPropertyChanged(nameof(ShowApprove));
    }

    protected override void OnWizardRunningChanged()
    {
        CheckCommand.NotifyCanExecuteChanged();
        ApproveCommand.NotifyCanExecuteChanged();
    }

    partial void OnNameChanged(string value) => UpdateChecked();

    private void UpdateChecked() =>
        IsChecked = Session.HomeName is { } checkedName &&
                    HomeName.TryNormalize(Name, out var typed, out _) &&
                    typed == checkedName;

    private bool CanCheck() => !IsWizardRunning && !string.IsNullOrWhiteSpace(Name);

    [RelayCommand(CanExecute = nameof(CanCheck))]
    private void Check()
    {
        Session.HomeNameInput = Name;
        Session.ChangesApproved = false;

        // Another name needs its own approval.
        var saved = _store.Load();
        saved.HomeName = Name.Trim();
        saved.ApprovedName = string.Empty;
        _store.Save(saved);

        Runner.RerunFrom(Id);
    }

    [RelayCommand(CanExecute = nameof(CanAct))]
    private void Approve()
    {
        Session.HomeNameInput = Name;
        Session.ChangesApproved = true;
        Session.ApprovalIsFor = Session.HomeName;

        Runner.RerunFrom(Id);
    }
}

/// <summary>Steps 3 and 5: the Cloudflare API token, and the Zone ID when Cloudflare wants it.</summary>
public sealed partial class TokenStepViewModel(
    ISetupStep step,
    int number,
    int count,
    WizardRunner runner,
    SetupSession session,
    IBrowserLauncher browser)
    : StepViewModel(step, number, count, runner, session)
{
    public ObservableCollection<string> TokenSteps { get; } = [];

    [ObservableProperty]
    private bool _showToken;

    [ObservableProperty]
    private bool _showZoneId;

    [ObservableProperty]
    private string _zoneId = string.Empty;

    [ObservableProperty]
    private string _domain = string.Empty;

    /// <summary>While the step asks for the token in its own panel, the shared Continue button is not needed.</summary>
    protected override bool HasOwnInput => ShowToken;

    public override void Refresh()
    {
        Domain = Session.Zone?.Zone ?? string.Empty;

        ShowToken = State == StepState.NeedsInput && (Session.TokenRequired || Session.ZoneIdRequired);
        ShowZoneId = ShowToken && Session.ZoneIdRequired;

        TokenSteps.Clear();

        foreach (var line in StepTexts.TokenSteps(Domain))
        {
            TokenSteps.Add(line);
        }

        OnPropertyChanged(nameof(ShowContinue));
    }

    /// <summary>Called by the view with the content of the masked token field, which is cleared there.</summary>
    public void UseToken(string token)
    {
        if (IsWizardRunning)
        {
            return;
        }

        // An empty field keeps a token pasted a moment ago - for example when only the Zone ID was missing.
        if (!string.IsNullOrWhiteSpace(token))
        {
            Session.CloudflareToken = token;
        }

        Session.ZoneIdInput = ZoneId;

        Runner.RerunFrom(Id);
    }

    [RelayCommand]
    private void OpenTokenPage() => browser.Open(new Uri(CloudflareToken.PrefilledTokenUrl));

    [RelayCommand]
    private void OpenZonePage() => browser.Open(new Uri(CloudflareToken.ZoneOverviewUrl));
}

/// <summary>Step 7: the task by hand when DSM insists, and the optional real renewal.</summary>
public sealed partial class RenewalStepViewModel(
    ISetupStep step,
    int number,
    int count,
    WizardRunner runner,
    SetupSession session)
    : StepViewModel(step, number, count, runner, session)
{
    public ObservableCollection<string> ManualSteps { get; } = [];

    public string TaskScript => NasScripts.RenewalTask;

    [ObservableProperty]
    private bool _showManual;

    [ObservableProperty]
    private bool _showRealRenewal;

    [ObservableProperty]
    private string _realRenewalResult = string.Empty;

    [ObservableProperty]
    private string _copyFeedback = string.Empty;

    public override void Refresh()
    {
        ShowManual = Session.ManualTaskNeeded && State == StepState.NeedsInput;
        ShowRealRenewal = State == StepState.Done;
        CopyFeedback = string.Empty;

        RealRenewalResult = Session.RealRenewalProven
            ? "A real renewal was carried out in this run: the NAS fetched a new certificate and DSM presents it."
            : string.Empty;

        ManualSteps.Clear();

        var time = Session.RenewalHour.ToString("00", CultureInfo.InvariantCulture) + ":" + Session.RenewalMinute.ToString("00", CultureInfo.InvariantCulture);

        foreach (var line in StepTexts.ManualTask(time))
        {
            ManualSteps.Add(line);
        }
    }

    protected override void OnWizardRunningChanged() => RenewForRealCommand.NotifyCanExecuteChanged();

    [RelayCommand]
    private void CopyScript() =>
        CopyFeedback = ClipboardHelper.TryCopy(TaskScript) ? "Script copied." : "Could not copy - select the text instead.";

    /// <summary>
    /// Asks for a real renewal. Once the wizard has finished, the password is forgotten, so
    /// the run then starts at the sign-in and carries the request along to this step.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanAct))]
    private void RenewForReal()
    {
        Session.RealRenewalRequested = true;

        Runner.RerunFrom(Session.Password is null ? StepIds.Connect : Id);
    }
}

/// <summary>Step 8: the result, what is left to do, what was changed and how to take it back.</summary>
public sealed partial class FinishStepViewModel(
    ISetupStep step,
    int number,
    int count,
    WizardRunner runner,
    SetupSession session,
    IBrowserLauncher browser)
    : StepViewModel(step, number, count, runner, session)
{
    public ObservableCollection<ChangeRecord> Changes { get; } = [];

    public ObservableCollection<string> Reminders { get; } = [];

    public ObservableCollection<UndoItem> Undo { get; } = [];

    public ObservableCollection<string> Facts { get; } = [];

    [ObservableProperty]
    private bool _showResult;

    [ObservableProperty]
    private string _homeUrl = string.Empty;

    [ObservableProperty]
    private bool _hasChanges;

    [ObservableProperty]
    private bool _hasReminders;

    [ObservableProperty]
    private bool _hasUndo;

    [ObservableProperty]
    private string _copyFeedback = string.Empty;

    public override void Refresh()
    {
        ShowResult = State == StepState.Done && Session.HomeName is not null;
        HomeUrl = Session.HomeName is null ? string.Empty : Session.HomeUrl;
        CopyFeedback = string.Empty;

        Facts.Clear();

        if (ShowResult)
        {
            if (Session.CertificateAtEnd is { } served)
            {
                Facts.Add("Certificate from " + served.Issuer + ", valid until " + served.NotAfter.ToLocalTime().ToString("d MMMM yyyy", CultureInfo.InvariantCulture) + ".");
            }

            if (Session.RenewalHour > 0 || Session.RenewalMinute > 0)
            {
                Facts.Add(
                    "The NAS checks every day at " + Session.RenewalHour.ToString("00", CultureInfo.InvariantCulture) + ":" +
                    Session.RenewalMinute.ToString("00", CultureInfo.InvariantCulture) + " whether it is due, and renews it without you.");
            }

            Facts.Add("The name works at home only. Away from home it leads nowhere - that is intended.");
            Facts.Add("Use the name, not the IP address: the certificate is valid for the name only.");
        }

        Replace(Changes, Session.Changes);
        Replace(Reminders, Session.Reminders);
        Replace(Undo, ShowResult ? Session.Undo : []);

        HasChanges = Changes.Count > 0;
        HasReminders = Reminders.Count > 0;
        HasUndo = Undo.Count > 0;
    }

    [RelayCommand]
    private void OpenHome()
    {
        if (Session.HomeName is not null)
        {
            browser.Open(new Uri(Session.HomeUrl));
        }
    }

    [RelayCommand]
    private void CopyHome() =>
        CopyFeedback = ClipboardHelper.TryCopy(HomeUrl) ? "Address copied." : "Could not copy - select the text instead.";

    private static void Replace<T>(ObservableCollection<T> target, IEnumerable<T> source)
    {
        target.Clear();

        foreach (var item in source)
        {
            target.Add(item);
        }
    }
}
