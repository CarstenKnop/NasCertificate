using System.Globalization;
using NasCertificate.Core.Abstractions;
using NasCertificate.Core.Dsm;
using NasCertificate.Core.Nas;
using NasCertificate.Core.Net;

namespace NasCertificate.Core.Wizard.Steps;

/// <summary>
/// Step 6: hand the certificate to DSM through the client's own Synology hook, make it the
/// default, and prove with a fresh TLS connection that DSM presents exactly this
/// certificate.
/// </summary>
public sealed class InstallStep(
    NasAccess access,
    IDsm dsm,
    ICertificateProbe probe,
    ISettingsStore settings,
    ITimeline timeline) : ISetupStep
{
    private const string ByHand =
        "DSM, Control Panel, Security, Certificate: select the certificate, choose Action, Edit, and tick \"Set as default certificate\".";

    private static readonly TimeSpan DeployTimeout = TimeSpan.FromMinutes(6);
    private static readonly TimeSpan SettleWithin = TimeSpan.FromSeconds(120);
    private static readonly TimeSpan PollEvery = TimeSpan.FromSeconds(3);

    public string Id => StepIds.Install;

    public string Title => "Install it in DSM";

    public bool CanSkip => false;

    public async Task<StepResult> RunAsync(SetupSession session, IStepReporter report, CancellationToken cancellationToken)
    {
        var name = session.RequireHomeName();
        var endpoint = session.RequireEndpoint();
        var description = AcmeSh.CertificateDescription(name);

        var state = await access.InspectAsync(session, report, cancellationToken).ConfigureAwait(false);

        if (!state.HasUsableCertificate)
        {
            return StepResult.Failed("There is no certificate for " + name + " on the NAS yet. Run step 5 again.");
        }

        var target = state.ChooseDeployTarget(name);

        if (target is null)
        {
            return StepResult.Failed("The NAS cannot reach its own DSM any more. Run step 4 again - it explains what to change.");
        }

        session.Target = target;

        var certificates = await ListAsync(report, cancellationToken).ConfigureAwait(false);
        var ours = Find(certificates, description);

        // ----- hand it over -----------------------------------------------------------

        var current = ours is not null &&
                      SameMoment(ours.ValidTill, state.CertificateEnd) &&
                      state.DeployIsConfigured &&
                      state.DeployTargetIs(target);

        if (current)
        {
            report.Info("DSM already has this certificate, and the NAS knows how to hand over the next one.");
        }
        else
        {
            RememberPreviousDefault(certificates, description);

            // Over HTTPS the client checks DSM's certificate - which, the first time, is
            // still the old one. That one run may skip the check; no later run does.
            var skipCheck = false;

            if (target.UsesHomeName)
            {
                try
                {
                    var before = await probe.ProbeAsync(endpoint.Host, endpoint.Port, name, cancellationToken).ConfigureAwait(false);
                    skipCheck = !before.IsTrusted;
                }
                catch (CertificateProbeException)
                {
                    skipCheck = true;
                }
            }

            var shell = await access.EnsureShellAsync(session, report, cancellationToken).ConfigureAwait(false);

            report.Working("Handing the certificate to DSM …");
            report.Info("The NAS signs in to its own DSM with an account that exists only for this one request, and imports the certificate.");

            var deploy = await NasAccess.RunAsync(
                shell, NasScripts.Deploy(name, target, skipCheck), report, DeployTimeout, show: true, cancellationToken).ConfigureAwait(false);

            if (!deploy.RanToEnd || deploy.Number("acme_rc") != 0)
            {
                return StepResult.Failed(
                    AcmeOutput.Explain(deploy.Lines) ?? "DSM did not take the certificate. The lines above show what the NAS reported; the log has all of it.",
                    deploy.Tail());
            }

            var wasThere = ours is not null;

            certificates = await ListAsync(report, cancellationToken).ConfigureAwait(false);
            ours = Find(certificates, description);

            if (ours is null)
            {
                return StepResult.Failed("The hand-over reported success, but DSM does not list a certificate \"" + description + "\". Retry.");
            }

            if (!wasThere)
            {
                session.RecordChange(
                    "Added the certificate to DSM as \"" + description + "\".",
                    "DSM, Control Panel, Security, Certificate: select it and choose Action, Delete (after another certificate has been made the default).");
            }

            report.Success("DSM has the certificate: \"" + description + "\".");
        }

        // ----- make it the default ----------------------------------------------------

        if (!ours!.IsDefault)
        {
            var previous = certificates.FirstOrDefault(certificate => certificate.IsDefault);

            report.Working("Making it DSM's default certificate …");

            try
            {
                await dsm.SetDefaultCertificateAsync(ours, cancellationToken).ConfigureAwait(false);
            }
            catch (DsmException ex) when (!ex.IsSessionLost)
            {
                return StepResult.Failed(
                    "DSM did not let the wizard make the certificate the default. Please do it by hand - " + ByHand + " Then press Retry.",
                    ex.Message);
            }
            catch (Exception ex) when (IsConnectionHiccup(ex, cancellationToken))
            {
                // DSM restarts its web server when the default certificate changes; the
                // request that caused it does not always get its answer.
                report.Detail("The connection dropped while DSM switched certificates: " + ex.Message);
            }

            certificates = await ListAsync(report, cancellationToken).ConfigureAwait(false);
            ours = Find(certificates, description);

            if (ours is null || !ours.IsDefault)
            {
                return StepResult.Failed("DSM did not make the certificate the default. Please do it by hand - " + ByHand + " Then press Retry.");
            }

            session.RecordChange(
                "Made \"" + description + "\" DSM's default certificate" + (previous is null ? "." : " (before: \"" + previous.Label + "\")."),
                "DSM, Control Panel, Security, Certificate: select the previous certificate, choose Action, Edit, and tick \"Set as default certificate\".");

            report.Success("It is DSM's default certificate now.");

            // Services that stayed with the previous default follow it.
            if (previous is not null &&
                certificates.FirstOrDefault(certificate => certificate.Id == previous.Id) is { Services.Count: > 0 } old)
            {
                certificates = await MoveAsync(old.Services, old.Id, ours, description, report, cancellationToken).ConfigureAwait(false) ?? certificates;
                ours = Find(certificates, description) ?? ours;
            }
        }

        // DSM's own web interface, whatever else was decided, has to use the certificate.
        var desktop = certificates.FirstOrDefault(certificate => certificate.Services.Any(service => service.IsDsmDesktop));

        if (desktop is not null && desktop.Id != ours.Id)
        {
            await MoveAsync([.. desktop.Services.Where(service => service.IsDsmDesktop)], desktop.Id, ours, description, report, cancellationToken).ConfigureAwait(false);
        }

        // ----- proof ------------------------------------------------------------------

        var waited = TimeSpan.Zero;
        ServedCertificate? served = null;

        while (true)
        {
            report.Working("Checking which certificate DSM presents now …");

            try
            {
                served = await probe.ProbeAsync(endpoint.Host, endpoint.Port, name, cancellationToken).ConfigureAwait(false);

                if (string.Equals(served.Sha256, state.CertificateSha256, StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }
            }
            catch (CertificateProbeException ex)
            {
                report.Detail("DSM did not answer yet: " + ex.Message);
            }

            if (waited >= SettleWithin)
            {
                return StepResult.Failed(
                    served is null
                        ? "DSM did not answer on port " + endpoint.Port.ToString(CultureInfo.InvariantCulture) + " after the change. Give it a minute and retry."
                        : "DSM still presents another certificate (for " + served.Subject + ", from " + served.Issuer + "). Give it a minute and retry; " +
                          "if it stays that way, check the assignment under Control Panel, Security, Certificate, Settings.");
            }

            await timeline.DelayAsync(PollEvery, cancellationToken).ConfigureAwait(false);
            waited += PollEvery;
        }

        report.Success("DSM presents the new certificate (fingerprint " + served.ShortFingerprint + ").");

        return StepResult.Done("DSM presents the Let's Encrypt certificate for " + name + " on port " + endpoint.Port.ToString(CultureInfo.InvariantCulture) + ".");
    }

    private async Task<IReadOnlyList<DsmCertificate>?> MoveAsync(
        IReadOnlyList<DsmService> services,
        string fromId,
        DsmCertificate ours,
        string description,
        IStepReporter report,
        CancellationToken cancellationToken)
    {
        if (services.Count == 0)
        {
            return null;
        }

        report.Working("Moving " + services.Count.ToString(CultureInfo.InvariantCulture) + " service(s) to the new certificate …");

        try
        {
            await dsm.MoveServicesAsync(services, fromId, ours.Id, cancellationToken).ConfigureAwait(false);
        }
        catch (DsmException ex) when (!ex.IsSessionLost)
        {
            report.Warning(
                "DSM did not let the wizard move these services to the new certificate: " +
                string.Join(", ", services.Select(service => service.DisplayName)) +
                ". You can assign them under Control Panel, Security, Certificate, Settings.");

            return null;
        }
        catch (Exception ex) when (IsConnectionHiccup(ex, cancellationToken))
        {
            report.Detail("The connection dropped while DSM moved the services: " + ex.Message);
        }

        report.Info("Now using \"" + description + "\": " + string.Join(", ", services.Select(service => service.DisplayName)) + ".");

        return await ListAsync(report, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads DSM's certificate list, patiently: DSM may be restarting its web server.</summary>
    private async Task<IReadOnlyList<DsmCertificate>> ListAsync(IStepReporter report, CancellationToken cancellationToken)
    {
        var waited = TimeSpan.Zero;

        while (true)
        {
            try
            {
                return await dsm.ListCertificatesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (IsConnectionHiccup(ex, cancellationToken) && waited < SettleWithin)
            {
                report.Detail("DSM is not answering yet: " + ex.Message);
            }

            await timeline.DelayAsync(PollEvery, cancellationToken).ConfigureAwait(false);
            waited += PollEvery;
        }
    }

    private void RememberPreviousDefault(IReadOnlyList<DsmCertificate> certificates, string description)
    {
        var previous = certificates.FirstOrDefault(certificate => certificate.IsDefault);

        if (previous is null || string.Equals(previous.Description, description, StringComparison.Ordinal))
        {
            return;
        }

        var saved = settings.Load();

        if (saved.PreviousDefaultCertificate.Length == 0)
        {
            saved.PreviousDefaultCertificate = previous.Label;
            settings.Save(saved);
        }
    }

    private static DsmCertificate? Find(IReadOnlyList<DsmCertificate> certificates, string description) =>
        certificates.FirstOrDefault(certificate => string.Equals(certificate.Description, description, StringComparison.Ordinal));

    private static bool SameMoment(DateTimeOffset? left, DateTimeOffset? right) =>
        left is { } a && right is { } b && (a - b).Duration() < TimeSpan.FromSeconds(2);

    private static bool IsConnectionHiccup(Exception exception, CancellationToken cancellationToken) =>
        exception is HttpRequestException or IOException ||
        (exception is OperationCanceledException && !cancellationToken.IsCancellationRequested);
}
