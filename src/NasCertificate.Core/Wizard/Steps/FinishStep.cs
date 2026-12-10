using System.Globalization;
using NasCertificate.Core.Abstractions;
using NasCertificate.Core.Dsm;
using NasCertificate.Core.Nas;
using NasCertificate.Core.Net;

namespace NasCertificate.Core.Wizard.Steps;

/// <summary>
/// Step 8: put the NAS back the way it was found - SSH off, shell closed - and then prove
/// the result the way it will be used: this PC looks the name up and opens a TLS
/// connection to it. Finally the password is forgotten.
/// </summary>
public sealed class FinishStep(
    NasAccess access,
    IDsm dsm,
    ICertificateProbe probe,
    ISystemResolver resolver,
    ISettingsStore settings,
    ITimeline timeline) : ISetupStep
{
    private static readonly TimeSpan ResolveWithin = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan PollEvery = TimeSpan.FromSeconds(3);

    public string Id => StepIds.Finish;

    public string Title => "Finish and verify";

    public bool CanSkip => false;

    public async Task<StepResult> RunAsync(SetupSession session, IStepReporter report, CancellationToken cancellationToken)
    {
        var name = session.RequireHomeName();
        var nas = session.RequireNasIp();
        var endpoint = session.RequireEndpoint();
        var port = endpoint.Port.ToString(CultureInfo.InvariantCulture);

        // ----- leave the NAS as it was found ------------------------------------------

        if (dsm.IsSignedIn || session.Password is not null)
        {
            await TidyUpAsync(session, name, report, cancellationToken).ConfigureAwait(false);
        }

        // ----- the proof, from this PC ------------------------------------------------

        report.Working("Asking this PC's own DNS for " + name + " …");

        var waited = TimeSpan.Zero;
        IReadOnlyList<System.Net.IPAddress> addresses;

        while (true)
        {
            addresses = await resolver.ResolveAsync(name, cancellationToken).ConfigureAwait(false);

            if (addresses.Contains(nas) || waited >= ResolveWithin)
            {
                break;
            }

            await timeline.DelayAsync(PollEvery, cancellationToken).ConfigureAwait(false);
            waited += PollEvery;
        }

        if (!addresses.Contains(nas))
        {
            return StepResult.Failed(addresses.Count == 0
                ? "Everything on the NAS is set up, but this PC cannot look up " + name + ". The record exists in public DNS, so something between this PC " +
                  "and the internet removes private addresses from DNS answers - routers call this \"DNS rebind protection\". Add an exception for " +
                  (session.Zone?.Zone ?? "your domain") + " in the router (or the DNS filter you use), then press Retry."
                : "Everything on the NAS is set up, but this PC gets " + string.Join(", ", addresses) + " for " + name + " instead of " + nas + ". " +
                  "A local DNS entry or a hosts file probably overrides the name. Remove it, then press Retry.");
        }

        report.Info("This PC resolves " + name + " to " + nas + ".");
        report.Working("Opening https://" + name + ":" + port + " …");

        ServedCertificate served;

        try
        {
            served = await probe.ProbeAsync(name, endpoint.Port, name, cancellationToken).ConfigureAwait(false);
        }
        catch (CertificateProbeException ex)
        {
            return StepResult.Failed("This PC could not connect to https://" + name + ":" + port + ". " + ex.Message);
        }

        if (!served.IsTrusted)
        {
            return StepResult.Failed(
                "DSM answers at https://" + name + ":" + port + ", but this PC does not trust what it presents: a certificate for " + served.Subject +
                " from " + served.Issuer.TrimEnd('.') + (served.ChainTrusted ? ", which is not valid for this name." : ".") +
                " Run step 6 again.");
        }

        session.CertificateAtEnd = served;

        report.Success(
            "https://" + name + ":" + port + " presents a certificate from " + served.Issuer + " that this PC trusts, valid until " +
            served.NotAfter.ToLocalTime().ToString("d MMMM yyyy", CultureInfo.InvariantCulture) + ".");

        // ----- forget -----------------------------------------------------------------

        await dsm.SignOutAsync(cancellationToken).ConfigureAwait(false);

        session.Password = null;
        session.CloudflareToken = null;
        session.Undo = UndoGuide.For(name, settings.Load().PreviousDefaultCertificate);

        report.Info("Signed out of DSM. The password is forgotten; it was never written anywhere.");

        return StepResult.Done(
            "Done. https://" + name + ":" + port + " opens DSM with a trusted certificate - at home, and only at home. The NAS renews it by itself.");
    }

    private async Task TidyUpAsync(SetupSession session, string name, IStepReporter report, CancellationToken cancellationToken)
    {
        if (session.Shell is { IsConnected: true } shell)
        {
            try
            {
                var removal = await NasAccess.RunAsync(
                    shell, NasScripts.RemoveTemporaryAdministrator(name), report, TimeSpan.FromMinutes(1), show: false, cancellationToken).ConfigureAwait(false);

                if (removal.Has("removed_temp_admin"))
                {
                    report.Info("Removed a leftover temporary account (\"" + AcmeSh.TemporaryAdministrator + "\").");
                }
            }
            catch (NasShellException ex)
            {
                report.Detail("The last look for a leftover account did not complete: " + ex.Message);
            }
        }

        SshOutcome outcome;

        try
        {
            outcome = await access.CloseAsync(session, report, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is DsmException or HttpRequestException)
        {
            report.Detail("Closing the administrator connection: " + ex.Message);
            outcome = settings.Load().SshEnabledByWizard ? SshOutcome.StillOn : SshOutcome.Off;
        }

        switch (outcome)
        {
            case SshOutcome.SwitchedOff:
                report.Success("SSH on the NAS is switched off again.");
                break;

            case SshOutcome.StillOn:
                report.Warning("SSH on the NAS is still switched on - the wizard could not switch it off. Please do it by hand: " + NasAccess.SshByHand + ", remove the tick.");
                session.Remind("SSH on the NAS is still switched on. Switch it off: " + NasAccess.SshByHand + " - remove the tick.");
                break;

            case SshOutcome.LeftOn:
                report.Info("SSH was switched on before the wizard started, so it was left on.");
                session.Remind("SSH on the NAS is switched on, as it was before the wizard started. If you do not use it, switch it off: " + NasAccess.SshByHand + ".");
                break;

            default:
                break;
        }
    }
}
