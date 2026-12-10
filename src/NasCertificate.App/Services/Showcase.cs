using System.Net;
using NasCertificate.App.ViewModels;
using NasCertificate.Core.Abstractions;
using NasCertificate.Core.Cloudflare;
using NasCertificate.Core.Dsm;
using NasCertificate.Core.Nas;
using NasCertificate.Core.Net;
using NasCertificate.Core.Wizard;

namespace NasCertificate.App.Services;

/// <summary>What the command line asked for.</summary>
/// <param name="Showcase">The scene to present instead of running the wizard, or null for normal use.</param>
public sealed record StartupOptions(string? Showcase)
{
    public const string ShowcaseSwitch = "--showcase";

    public bool IsShowcase => Showcase is not null;

    /// <summary><c>--showcase</c> alone presents the finished wizard; <c>--showcase token</c> a particular scene.</summary>
    public static StartupOptions Parse(IReadOnlyList<string> arguments)
    {
        for (var index = 0; index < arguments.Count; index++)
        {
            if (!string.Equals(arguments[index], ShowcaseSwitch, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var scene = index + 1 < arguments.Count ? arguments[index + 1].Trim().ToLowerInvariant() : string.Empty;

            return new StartupOptions(ShowcaseDirector.Scenes.Contains(scene) ? scene : ShowcaseDirector.Finished);
        }

        return new StartupOptions(Showcase: null);
    }
}

/// <summary>
/// Stands in for a real step while a scene is presented: it has the step's name and
/// nothing else. Pressing a button in a showcase therefore contacts nothing.
/// </summary>
public sealed class ShowcaseStep(ISetupStep real) : ISetupStep
{
    public string Id => real.Id;

    public string Title => real.Title;

    public bool CanSkip => real.CanSkip;

    public Task<StepResult> RunAsync(SetupSession session, IStepReporter report, CancellationToken cancellationToken) =>
        Task.FromResult(StepResult.Done("This is a showcase - nothing was contacted or changed."));
}

/// <summary>Settings for a showcase: example values, never read from or written to this PC.</summary>
public sealed class ShowcaseSettingsStore : ISettingsStore
{
    public WizardSettings Load() => new()
    {
        NasAddress = ShowcaseDirector.NasAddress,
        Account = ShowcaseDirector.Account,
        HomeName = ShowcaseDirector.Name,
        ApprovedName = ShowcaseDirector.Name
    };

    public void Save(WizardSettings settings)
    {
        // Nothing is kept.
    }
}

/// <summary>
/// Puts the window into a prepared state with example data, for screenshots and for a look
/// at the application without a NAS at hand. Nothing here touches a network, a file or
/// this PC's settings; every name and address on screen is invented.
/// </summary>
public sealed class ShowcaseDirector(SetupSession session)
{
    public const string Connect = "connect";
    public const string Plan = "name";
    public const string Token = "token";
    public const string Issue = "issue";
    public const string Renewal = "renewal";
    public const string Finished = "done";

    public const string Name = "nas-lan.example.com";
    public const string Account = "alex";

    /// <summary>An address reserved for documentation, standing in for a home address.</summary>
    public const string NasAddress = "192.0.2.10";

    private const string Model = "DS923+";
    private const string Version = "DSM 7.2.2-72806";
    private const string Url = "https://" + Name + ":5001";

    private static readonly string[] Order =
    [
        StepIds.Connect, StepIds.Name, StepIds.Record, StepIds.Prepare,
        StepIds.Issue, StepIds.Install, StepIds.Renewal, StepIds.Finish
    ];

    private static readonly Dictionary<string, string> DoneText = new()
    {
        [StepIds.Connect] = "Connected to " + Model + " (" + Version + ") at " + NasAddress + ".",
        [StepIds.Name] = Name + " can be used: it belongs to example.com at Cloudflare and nothing else uses it.",
        [StepIds.Record] = Name + " points to the NAS at " + NasAddress + " (DNS only). From the internet this address leads nowhere.",
        [StepIds.Prepare] = "The NAS is ready. Installed the certificate client acme.sh " + AcmeSh.Version + ".",
        [StepIds.Issue] = "Let's Encrypt issued the certificate for " + Name + ", valid until 10 March 2027.",
        [StepIds.Install] = "DSM presents the Let's Encrypt certificate for " + Name + " on port 5001.",
        [StepIds.Renewal] = "The NAS checks every day at 03:17 whether the certificate is due, and renews it by itself. A test run just now ended without errors.",
        [StepIds.Finish] = "Done. " + Url + " opens DSM with a trusted certificate - at home, and only at home. The NAS renews it by itself."
    };

    public static IReadOnlySet<string> Scenes { get; } = new HashSet<string> { Connect, Plan, Token, Issue, Renewal, Finished };

    public void Present(MainViewModel window, string scene)
    {
        Prepare();

        var (current, state, message) = scene switch
        {
            Connect => (StepIds.Connect, StepState.NeedsInput, "Sign in with an administrator account of the NAS."),
            Plan => (StepIds.Name, StepState.NeedsInput, "Read what the set-up will change, then press \"Start the setup\"."),
            Token => (StepIds.Record, StepState.NeedsInput, "Create a Cloudflare API token for example.com and paste it here."),
            Issue => (StepIds.Issue, StepState.Running, "The NAS is asking Let's Encrypt for the certificate - this takes a minute or two …"),
            Renewal => (StepIds.Renewal, StepState.Done, DoneText[StepIds.Renewal]),
            _ => (StepIds.Finish, StepState.Done, DoneText[StepIds.Finish])
        };

        var reached = Array.IndexOf(Order, current);

        if (scene == Connect)
        {
            session.Info = null;
            session.Account = null;
            session.HomeName = null;
            session.Zone = null;
        }

        if (scene == Token)
        {
            session.TokenRequired = true;
        }

        if (reached >= Array.IndexOf(Order, StepIds.Issue) && scene != Issue)
        {
            session.Nas = new NasState { CertificateEnd = new DateTimeOffset(2027, 3, 10, 12, 0, 0, TimeSpan.Zero) };
        }

        if (scene == Finished)
        {
            Finish();
        }

        var statuses = new List<StepStatus>();

        for (var index = 0; index < Order.Length; index++)
        {
            if (index < reached)
            {
                statuses.Add(new StepStatus(Order[index], StepState.Done, DoneText[Order[index]]));
            }
            else if (index == reached)
            {
                statuses.Add(new StepStatus(current, state, message));
            }
        }

        window.Present(statuses, Activity(scene), running: state == StepState.Running, current);
    }

    /// <summary>What most scenes have in common: a NAS that is signed in to and a name that has been checked.</summary>
    private void Prepare()
    {
        session.NasAddressInput = NasAddress;
        session.AccountInput = Account;
        session.Account = Account;
        session.Endpoint = new NasEndpoint(NasAddress, NasEndpoint.DefaultHttpsPort);
        session.NasIp = IPAddress.Parse(NasAddress);
        session.Info = new DsmInfo(Model, Version);

        session.HomeNameInput = Name;
        session.HomeName = Name;
        session.ChangesApproved = true;
        session.ApprovalIsFor = Name;
        session.Zone = new ZoneInfo("example.com", ["ada.ns.cloudflare.com", "bob.ns.cloudflare.com"]);

        session.RenewalHour = 3;
        session.RenewalMinute = 17;
    }

    private void Finish()
    {
        session.CertificateAtEnd = new ServedCertificate(
            Name,
            [Name],
            "Let's Encrypt R12",
            new DateTimeOffset(2026, 12, 10, 12, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2027, 3, 10, 12, 0, 0, TimeSpan.Zero),
            new string('0', 64),
            ChainTrusted: true,
            NameMatches: true,
            SelfSigned: false);

        session.RecordChange(
            "Created the DNS record " + Name + " -> " + NasAddress + " at Cloudflare (DNS only, not proxied).",
            "Cloudflare dashboard, example.com, DNS, Records: delete the A record " + Name + ".");
        session.RecordChange(
            "Switched on SSH on the NAS for the duration of the set-up.",
            "Done already: the last step switched it off again.");
        session.RecordChange(
            "Installed the certificate client acme.sh " + AcmeSh.Version + " on the NAS, in " + AcmeSh.Home + ".",
            "With SSH on, as an administrator: sudo rm -rf " + AcmeSh.Home);
        session.RecordChange(
            "Added the certificate to DSM as \"" + AcmeSh.CertificateDescription(Name) + "\" and made it the default (before: \"synology.com\").",
            "DSM, Control Panel, Security, Certificate: make the previous certificate the default again, then delete this one.");
        session.RecordChange(
            "Created the scheduled task \"" + UndoGuide.TaskName + "\" in DSM (daily, as root).",
            "DSM, Control Panel, Task Scheduler: select the task and choose Delete.");

        session.Undo = UndoGuide.For(Name, "synology.com");
    }

    private static List<StepActivity> Activity(string scene)
    {
        var lines = new List<StepActivity>();

        void Add(string step, int second, LogLevel level, string text) =>
            lines.Add(new StepActivity(step, At(second), level, text));

        switch (scene)
        {
            case Connect:
                Add(StepIds.Connect, 1, LogLevel.Info, "The NAS presents a certificate the NAS signed itself. Browsers do not trust it - that is what this wizard changes.");
                Add(StepIds.Connect, 1, LogLevel.Info, "First contact: the certificate's fingerprint (3F:A1:0C:77:52:9E:D4:18) is remembered. From now on the password is sent only to a server that presents it.");
                break;

            case Plan:
                Add(StepIds.Name, 2, LogLevel.Info, Name + " belongs to example.com, whose DNS is at Cloudflare.");
                Add(StepIds.Name, 3, LogLevel.Info, Name + " is free.");
                break;

            case Issue:
                Add(StepIds.Issue, 4, LogLevel.Info, "Asking Let's Encrypt for a certificate for " + Name + ". The NAS proves the name with a temporary record at Cloudflare.");
                Add(StepIds.Issue, 6, LogLevel.Info, "Using CA: https://acme-v02.api.letsencrypt.org/directory");
                Add(StepIds.Issue, 9, LogLevel.Info, "Single domain='" + Name + "'");
                Add(StepIds.Issue, 12, LogLevel.Info, "Adding TXT value for domain: '_acme-challenge." + Name + "'");
                Add(StepIds.Issue, 14, LogLevel.Info, "The TXT record has been successfully added.");
                Add(StepIds.Issue, 15, LogLevel.Info, "Let's check each DNS record now. Sleeping for 20 seconds first.");
                break;

            case Renewal:
                Add(StepIds.Renewal, 31, LogLevel.Success, "Created the task \"" + UndoGuide.TaskName + "\": every day at 03:17.");
                Add(StepIds.Renewal, 40, LogLevel.Info, "DSM's Task Scheduler ran the task.");
                Add(StepIds.Renewal, 40, LogLevel.Info, "acme.sh: Skipped, Next renewal time is: 2027-02-08T11:42:07Z");
                Add(StepIds.Renewal, 40, LogLevel.Success, "The test run ended without errors.");
                break;

            case Finished:
                Add(StepIds.Finish, 52, LogLevel.Success, "SSH on the NAS is switched off again.");
                Add(StepIds.Finish, 55, LogLevel.Info, "This PC resolves " + Name + " to " + NasAddress + ".");
                Add(StepIds.Finish, 56, LogLevel.Success, Url + " presents a certificate from Let's Encrypt R12 that this PC trusts, valid until 10 March 2027.");
                Add(StepIds.Finish, 57, LogLevel.Info, "Signed out of DSM. The password is forgotten; it was never written anywhere.");
                break;
        }

        return lines;
    }

    /// <summary>A fixed evening, so two showcases of the same scene look the same.</summary>
    private static DateTimeOffset At(int second) =>
        new DateTimeOffset(new DateTime(2026, 12, 10, 20, 32, 0, DateTimeKind.Local)).AddSeconds(second);
}
