using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using NasCertificate.Core.Wizard;

namespace NasCertificate.App.ViewModels;

/// <summary>How far along one part of the picture is. Always shown together with a word.</summary>
public enum DiagramLevel
{
    Idle,
    Active,
    Ready
}

/// <summary>One box in the picture: the browser, the NAS, Let's Encrypt, Cloudflare.</summary>
public sealed partial class DiagramNode(string glyph, string name, string role) : ObservableObject
{
    public string Glyph { get; } = glyph;

    public string Name { get; } = name;

    /// <summary>One line on what this part does.</summary>
    public string Role { get; } = role;

    [ObservableProperty]
    private DiagramLevel _level;

    [ObservableProperty]
    private string _stateWord = string.Empty;

    [ObservableProperty]
    private string _detail = string.Empty;

    public void Set(DiagramLevel level, string stateWord, string detail = "")
    {
        Level = level;
        StateWord = stateWord;
        Detail = detail;
    }
}

/// <summary>One arrow between two boxes.</summary>
public sealed partial class DiagramLink(string label) : ObservableObject
{
    public string Label { get; } = label;

    [ObservableProperty]
    private DiagramLevel _level;

    [ObservableProperty]
    private string _stateWord = string.Empty;

    public void Set(DiagramLevel level, string stateWord)
    {
        Level = level;
        StateWord = stateWord;
    }
}

/// <summary>
/// The picture at the top of the window: who talks to whom so that a browser at home
/// trusts the NAS, and how much of it is in place so far.
/// </summary>
public sealed class DiagramViewModel
{
    public DiagramViewModel() => Update(_ => StepState.Pending, new SetupSession());

    public DiagramNode Browser { get; } = new("", "Your browser", "At home, on this PC or any device");

    public DiagramNode Nas { get; } = new("", "Your NAS", "DSM, on your home network");

    public DiagramNode LetsEncrypt { get; } = new("", "Let's Encrypt", "Issues the certificate, for free");

    public DiagramNode Cloudflare { get; } = new("", "Cloudflare DNS", "Holds the name and the proof");

    public DiagramLink BrowserToNas { get; } = new("HTTPS, inside your home");

    public DiagramLink NasToLetsEncrypt { get; } = new("Asks for a certificate");

    public DiagramLink LetsEncryptToCloudflare { get; } = new("Checks the proof in DNS");

    public void Update(Func<string, StepState> stateOf, SetupSession session)
    {
        var connected = stateOf(StepIds.Connect) == StepState.Done;
        var named = stateOf(StepIds.Name) == StepState.Done;
        var recorded = stateOf(StepIds.Record) == StepState.Done;
        var prepared = stateOf(StepIds.Prepare) == StepState.Done;
        var issued = stateOf(StepIds.Issue) == StepState.Done;
        var installed = stateOf(StepIds.Install) == StepState.Done;
        var scheduled = stateOf(StepIds.Renewal) == StepState.Done;
        var verified = stateOf(StepIds.Finish) == StepState.Done;

        var name = session.HomeName ?? string.Empty;

        // One fact per line: the boxes are narrow, and a state that has to wrap pushes
        // the whole picture down.
        Browser.Set(
            verified ? DiagramLevel.Ready : DiagramLevel.Idle,
            verified ? "Trusts the NAS" : "Shows a warning",
            verified ? name : string.Empty);

        if (installed)
        {
            Nas.Set(DiagramLevel.Ready, "Presents the certificate", (scheduled ? "Renews by itself\n" : string.Empty) + ModelOf(session));
        }
        else if (prepared)
        {
            Nas.Set(DiagramLevel.Active, "Prepared", ModelOf(session));
        }
        else if (connected)
        {
            Nas.Set(DiagramLevel.Active, "Connected", ModelOf(session));
        }
        else
        {
            Nas.Set(DiagramLevel.Idle, "Not connected");
        }

        LetsEncrypt.Set(
            issued ? DiagramLevel.Ready : DiagramLevel.Idle,
            issued ? "Certificate issued" : "Not asked yet",
            issued && session.Nas?.CertificateEnd is { } end
                ? "Valid until " + end.ToLocalTime().ToString("d MMM yyyy", CultureInfo.InvariantCulture)
                : string.Empty);

        if (recorded)
        {
            Cloudflare.Set(DiagramLevel.Ready, "Name points home", name);
        }
        else if (named)
        {
            Cloudflare.Set(DiagramLevel.Active, "Domain found", session.Zone?.Zone ?? name);
        }
        else
        {
            Cloudflare.Set(DiagramLevel.Idle, "Not set up");
        }

        BrowserToNas.Set(
            verified ? DiagramLevel.Ready : installed ? DiagramLevel.Active : DiagramLevel.Idle,
            verified ? "Trusted" : installed ? "Ready to check" : "Not yet");

        NasToLetsEncrypt.Set(
            issued ? DiagramLevel.Ready : DiagramLevel.Idle,
            scheduled ? "Daily check" : issued ? "Issued" : "Not yet");

        LetsEncryptToCloudflare.Set(issued ? DiagramLevel.Ready : DiagramLevel.Idle, issued ? "Proven" : "Not yet");
    }

    private static string ModelOf(SetupSession session) =>
        session.Info is { } info ? info.Model + " · " + info.VersionString : string.Empty;
}
