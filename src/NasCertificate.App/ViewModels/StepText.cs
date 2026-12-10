using NasCertificate.Core.Nas;
using NasCertificate.Core.Wizard;

namespace NasCertificate.App.ViewModels;

/// <param name="Title">Heading of the step.</param>
/// <param name="RailTitle">Two or three words for the step rail.</param>
/// <param name="Purpose">What the step does and why it is needed, in plain words.</param>
/// <param name="ByHand">How to do the same thing without this application.</param>
public sealed record StepText(string Title, string RailTitle, string Purpose, string ByHand);

/// <summary>
/// The words shown for each step. Kept together, apart from the logic, so the explanation
/// of the whole journey can be read - and edited - in one place.
/// </summary>
public static class StepTexts
{
    public static StepText For(string stepId) => stepId switch
    {
        StepIds.Connect => new StepText(
            "Connect to the NAS",
            "Connect",
            "The wizard works on your NAS as an administrator: it installs a small certificate program, adds a certificate and creates one scheduled task. " +
            "You type the password here yourself. It is kept in memory until the last step and never written to a file or to the log. " +
            "Today the NAS presents a certificate nobody can check, so the wizard remembers its fingerprint on first contact and from then on sends the password only to a server that presents the same one.",
            "Nothing to do by hand here - this step only signs in. It changes nothing on the NAS."),

        StepIds.Name => new StepText(
            "Choose the home name",
            "Home name",
            "A certificate is issued for a name, not for an address like 192.0.2.10. So the NAS gets a name on a domain you own, for example nas-lan.example.com. " +
            "The name is for use at home only: it will point to the NAS's private address, which leads nowhere from the internet. " +
            "It must be a name nothing else uses - a name you already use to reach the NAS from outside stays exactly as it is.",
            "Decide on a name below a domain whose DNS is at Cloudflare. Check in the Cloudflare dashboard, under DNS, Records, that no record with this name exists."),

        StepIds.Record => new StepText(
            "Create the DNS record",
            "DNS record",
            "The wizard creates one record at Cloudflare: your home name, pointing to the NAS's address at home, with Cloudflare's proxy switched off (\"DNS only\"). " +
            "For that it needs an API token, which you create in your Cloudflare account and paste here. The token is allowed one thing only - editing DNS records of this one domain. " +
            "Later the NAS uses the same token to prove to Let's Encrypt that the name is yours. A record that already exists and was not made by this wizard is never changed.",
            "In the Cloudflare dashboard: your domain, DNS, Records, Add record. Type A, the name, the NAS's home address as IPv4 address, and switch the proxy off (grey cloud, \"DNS only\")."),

        StepIds.Prepare => new StepText(
            "Prepare the NAS",
            "Prepare the NAS",
            "Requesting and renewing the certificate is done by the NAS itself, so that it never depends on this PC being switched on. " +
            "The wizard opens an administrator connection (SSH) to the NAS - switching SSH on for the duration of the set-up if it is off - checks that the NAS can reach Let's Encrypt and Cloudflare, " +
            "and installs acme.sh, the widely used open-source certificate program, into its own folder (" + AcmeSh.Home + ").",
            "Switch on SSH (Control Panel, Terminal & SNMP), sign in as an administrator and follow the \"Synology NAS Guide\" in the acme.sh wiki: download the release and run " +
            "./acme.sh --install --nocron --home " + AcmeSh.Home),

        StepIds.Issue => new StepText(
            "Get the certificate",
            "Get the certificate",
            "The NAS asks Let's Encrypt for a certificate for your home name. Let's Encrypt wants proof that the name is yours: the NAS places a short-lived record at Cloudflare with your token, " +
            "Let's Encrypt reads it, and the record is removed again. Nothing has to be reachable from the internet for this. " +
            "The token then stays on the NAS, in a file only its administrator (root) can read, for future renewals - this PC forgets it.",
            "As root on the NAS, with CF_Token and CF_Zone_ID set: acme.sh --issue --server letsencrypt --dns dns_cf -d your-home-name --home " + AcmeSh.Home),

        StepIds.Install => new StepText(
            "Install it in DSM",
            "Install in DSM",
            "The certificate is handed to DSM and made the default, so DSM's web interface and the services that used the old default certificate present the new one. " +
            "The NAS does this through DSM's own interface with an account that exists for a single request and is deleted again - no password is stored for renewals. " +
            "Your previous certificate stays in DSM's list. At the end the wizard connects like a browser and checks that DSM really presents the new certificate.",
            "In DSM: Control Panel, Security, Certificate, Add, import the certificate, private key and intermediate certificate from " + AcmeSh.Home + ", and tick \"Set as default certificate\"."),

        StepIds.Renewal => new StepText(
            "Schedule the renewal",
            "Renewal",
            "Let's Encrypt certificates are valid for a few weeks - 90 days today, 45 days from 2028 - and are meant to be renewed by a machine. " +
            "The wizard creates a task in DSM's Task Scheduler that lets the NAS check once a day whether the certificate is due; when it is, the NAS fetches a new one and hands it to DSM, all by itself. " +
            "To make sure this is more than a promise, the wizard starts the task once and reads its result.",
            "In DSM: Control Panel, Task Scheduler, Create, Scheduled Task, User-defined script. User: root. Schedule: daily. Script: " + AcmeSh.Home + "/acme.sh --cron --home " + AcmeSh.Home),

        StepIds.Finish => new StepText(
            "Finish and verify",
            "Finish",
            "The wizard puts the NAS back the way it found it - SSH is switched off again if the wizard switched it on - signs out and forgets the password. " +
            "Then comes the real test, from this PC: the home name is looked up the way your browser will look it up, and a secure connection is opened to it. " +
            "Only if the certificate is trusted without a warning is the set-up reported as done.",
            "Open https:// followed by your home name and :5001 in a browser. There should be no warning, and the padlock should show a certificate from Let's Encrypt."),

        _ => new StepText(stepId, stepId, string.Empty, string.Empty)
    };

    /// <summary>What the person is told will happen before anything is changed.</summary>
    public static IReadOnlyList<string> Plan(string homeName, string nasAddress) =>
    [
        "At Cloudflare: one DNS record is created - " + homeName + " pointing to " + nasAddress + ", DNS only. No existing record is changed or deleted.",
        "On the NAS: SSH is switched on if it is off, and switched off again at the end.",
        "On the NAS: the certificate program acme.sh is installed in " + AcmeSh.Home + ". It keeps your Cloudflare token in a file only root can read.",
        "Let's Encrypt issues a certificate for " + homeName + ". Certificates are listed in public logs, so the name becomes known - the NAS stays unreachable from the internet.",
        "In DSM: the certificate is added and made the default. Your previous certificate stays in the list.",
        "In DSM: a scheduled task \"" + UndoGuide.TaskName + "\" checks every day whether the certificate has to be renewed.",
        "Nothing is opened to the internet: no port forwarding, no proxy, no tunnel."
    ];

    /// <summary>How to create the scheduled task by hand, when DSM does not let the wizard do it.</summary>
    public static IReadOnlyList<string> ManualTask(string time) =>
    [
        "1.  In DSM open Control Panel, Task Scheduler.",
        "2.  Choose Create, Scheduled Task, User-defined script.",
        "3.  General: name the task exactly \"" + UndoGuide.TaskName + "\" and choose the user root.",
        "4.  Schedule: run on the following days - Daily; first run time " + time + "; frequency once a day.",
        "5.  Task Settings: paste the script below into \"User-defined script\".",
        "6.  Press OK, confirm with your password, then come back here and press Continue."
    ];

    /// <summary>How to create the token, in the order Cloudflare's page asks for things.</summary>
    public static IReadOnlyList<string> TokenSteps(string domain) =>
    [
        "1.  Press the button below. Cloudflare's token page opens with the form filled in: the name, and one permission - DNS, Edit.",
        "2.  Limit the token to your domain: where the form says which zones it is for - \"All zones\", on older pages under \"Zone Resources\" - choose " + (domain.Length > 0 ? domain : "your domain") + " instead.",
        "3.  Leave everything else as it is. At the bottom of the page continue to the summary, then create the token.",
        "4.  Copy the token - Cloudflare shows it only once - and paste it into the field below."
    ];
}
