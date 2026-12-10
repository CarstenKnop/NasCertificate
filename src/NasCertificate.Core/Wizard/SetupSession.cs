using System.Net;
using NasCertificate.Core.Cloudflare;
using NasCertificate.Core.Dsm;
using NasCertificate.Core.Nas;
using NasCertificate.Core.Net;

namespace NasCertificate.Core.Wizard;

/// <param name="What">What the wizard changed.</param>
/// <param name="Undo">How to reverse it by hand.</param>
public sealed record ChangeRecord(string What, string Undo);

/// <summary>
/// Everything one run of the wizard knows: what the person entered and what the steps
/// found out. Steps read from and write to it; nothing here is ever saved to disk.
/// </summary>
public sealed class SetupSession
{
    // ----- entered by the person -------------------------------------------------

    /// <summary>Address of the NAS as typed.</summary>
    public string NasAddressInput { get; set; } = string.Empty;

    /// <summary>Name of a DSM administrator as typed.</summary>
    public string AccountInput { get; set; } = string.Empty;

    /// <summary>
    /// The DSM password. Needed for the sign-in, for the SSH login and for becoming root;
    /// forgotten by the last step. Never logged, never saved.
    /// </summary>
    public string? Password { get; set; }

    /// <summary>Six digits from the authenticator app. Cleared as soon as it has been used.</summary>
    public string? SignInCode { get; set; }

    /// <summary>Fingerprint of a changed NAS certificate the person chose to trust.</summary>
    public string? AcceptedCertificate { get; set; }

    /// <summary>The home name as typed.</summary>
    public string HomeNameInput { get; set; } = string.Empty;

    /// <summary>True once the person has read what will change and pressed "Start the setup".</summary>
    public bool ChangesApproved { get; set; }

    /// <summary>
    /// The name the approval belongs to: the one that was last checked and shown with the
    /// list of what will happen. An approval never carries over to another name.
    /// </summary>
    public string? ApprovalIsFor { get; set; }

    /// <summary>
    /// The Cloudflare API token. Used from this PC to create the DNS record, then handed to
    /// the NAS and forgotten here. Never logged, never saved on this PC.
    /// </summary>
    public string? CloudflareToken { get; set; }

    /// <summary>The Zone ID as typed; only asked for when the token may not look the domain up by name.</summary>
    public string ZoneIdInput { get; set; } = string.Empty;

    /// <summary>The person asked for a real renewal now, as proof that renewing works.</summary>
    public bool RealRenewalRequested { get; set; }

    // ----- found out by the steps ------------------------------------------------

    public NasEndpoint? Endpoint { get; set; }

    /// <summary>The address of the NAS on the home network: what the DNS record will point to.</summary>
    public IPAddress? NasIp { get; set; }

    public string? Account { get; set; }

    public DsmInfo? Info { get; set; }

    /// <summary>The certificate DSM presented when the wizard connected.</summary>
    public ServedCertificate? CertificateAtStart { get; set; }

    /// <summary>A certificate that differs from the remembered one and waits for the person's decision.</summary>
    public ServedCertificate? ChangedCertificate { get; set; }

    /// <summary>DSM asked for a six-digit code.</summary>
    public bool CodeRequired { get; set; }

    /// <summary>The validated home name.</summary>
    public string? HomeName { get; set; }

    public ZoneInfo? Zone { get; set; }

    /// <summary>Cloudflare's identifier of the zone.</summary>
    public string? ZoneId { get; set; }

    /// <summary>The token may not look the zone up by name; the Zone ID has to be typed.</summary>
    public bool ZoneIdRequired { get; set; }

    /// <summary>A step needs the Cloudflare token (again).</summary>
    public bool TokenRequired { get; set; }

    /// <summary>The open root shell on the NAS, while the set-up needs one.</summary>
    public INasShell? Shell { get; set; }

    /// <summary>What the last inspection of the NAS found.</summary>
    public NasState? Nas { get; set; }

    /// <summary>How the NAS's certificate client reaches DSM.</summary>
    public DeployTarget? Target { get; set; }

    /// <summary>The scheduled task has to be created by hand; the window shows how.</summary>
    public bool ManualTaskNeeded { get; set; }

    public int RenewalHour { get; set; }

    public int RenewalMinute { get; set; }

    /// <summary>What the last test run of the renewal task reported.</summary>
    public RenewalRun? LastRenewalRun { get; set; }

    /// <summary>A real renewal was carried out in this run and DSM presented the new certificate.</summary>
    public bool RealRenewalProven { get; set; }

    /// <summary>What this PC saw at the home name at the very end.</summary>
    public ServedCertificate? CertificateAtEnd { get; set; }

    /// <summary>Things the person should still do or know, e.g. "SSH is still on".</summary>
    public List<string> Reminders { get; } = [];

    /// <summary>What this run changed, for the summary.</summary>
    public List<ChangeRecord> Changes { get; } = [];

    /// <summary>How to take everything back, once the set-up is complete.</summary>
    public IReadOnlyList<UndoItem> Undo { get; set; } = [];

    public string HomeUrl =>
        "https://" + HomeName + ":" + (Endpoint?.Port ?? NasEndpoint.DefaultHttpsPort).ToString(System.Globalization.CultureInfo.InvariantCulture);

    public NasEndpoint RequireEndpoint() =>
        Endpoint ?? throw new NeedsYouException("Not connected to the NAS yet. Run step 1 first.");

    public IPAddress RequireNasIp() =>
        NasIp ?? throw new NeedsYouException("The address of the NAS is not known yet. Run step 1 first.");

    public string RequireHomeName() =>
        HomeName ?? throw new NeedsYouException("The home name has not been chosen yet. Run step 2 first.");

    public string RequirePassword() =>
        Password ?? throw new NeedsYouException("The password is no longer in memory. Go back to step 1 and sign in again.");

    public void RecordChange(string what, string undo)
    {
        if (!Changes.Any(change => change.What == what))
        {
            Changes.Add(new ChangeRecord(what, undo));
        }
    }

    public void Remind(string reminder)
    {
        if (!Reminders.Contains(reminder))
        {
            Reminders.Add(reminder);
        }
    }
}

/// <summary>
/// The wizard cannot go on by itself; the message says what the person has to do. Shown as
/// it is - it is written for the person, not for the log.
/// </summary>
public sealed class NeedsYouException(string message) : Exception(message);
