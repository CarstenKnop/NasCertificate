using NasCertificate.Core.Cloudflare;
using NasCertificate.Core.Nas;

namespace NasCertificate.Core.Wizard;

/// <param name="What">The thing the wizard set up.</param>
/// <param name="How">How to remove it by hand.</param>
public sealed record UndoItem(string What, string How);

/// <summary>
/// How to take back everything the wizard did. The order matters: first DSM gets its old
/// certificate back, then the pieces are removed.
/// </summary>
public static class UndoGuide
{
    public const string TaskName = "NAS Certificate renewal";

    public static IReadOnlyList<UndoItem> For(string homeName, string? previousDefaultCertificate)
    {
        var previous = string.IsNullOrWhiteSpace(previousDefaultCertificate)
            ? "the certificate DSM used before"
            : "the certificate DSM used before (\"" + previousDefaultCertificate + "\")";

        return
        [
            new UndoItem(
                "The renewal task",
                "DSM, Control Panel, Task Scheduler: select \"" + TaskName + "\" and choose Delete."),
            new UndoItem(
                "The certificate in DSM",
                "DSM, Control Panel, Security, Certificate: select " + previous + ", choose Action, Edit and tick \"Set as default certificate\". " +
                "Then select \"" + AcmeSh.CertificateDescription(homeName) + "\" and choose Action, Delete."),
            new UndoItem(
                "The certificate client on the NAS, with the stored Cloudflare token",
                "Switch on SSH (" + NasAccess.SshByHand + "), sign in as an administrator and run: sudo rm -rf " + AcmeSh.Home +
                " - then switch SSH off again."),
            new UndoItem(
                "The DNS record",
                "Cloudflare dashboard, your domain, DNS, Records: delete the A record " + homeName +
                " (its comment starts with \"" + HomeRecord.Marker + "\")."),
            new UndoItem(
                "The Cloudflare API token",
                "Cloudflare dashboard, My Profile, API Tokens: delete the token you created for this wizard."),
            new UndoItem(
                "What this PC remembers",
                "Delete the folder NasCertificate in your local application data folder (%LOCALAPPDATA%). It holds the settings and the logs, no secrets.")
        ];
    }
}
