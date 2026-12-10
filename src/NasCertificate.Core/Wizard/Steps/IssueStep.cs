using System.Globalization;
using NasCertificate.Core.Cloudflare;
using NasCertificate.Core.Nas;
using NasCertificate.Core.Security;

namespace NasCertificate.Core.Wizard.Steps;

/// <summary>
/// Step 5: the NAS asks Let's Encrypt for the certificate and proves the name through a
/// record it creates at Cloudflare and removes again. The token moves from this PC to the
/// NAS here, and is forgotten on this PC.
/// </summary>
public sealed class IssueStep(NasAccess access, ISettingsStore settings, SecretRegistry secrets) : ISetupStep
{
    private static readonly TimeSpan IssueTimeout = TimeSpan.FromMinutes(10);

    public string Id => StepIds.Issue;

    public string Title => "Get the certificate";

    public bool CanSkip => false;

    public async Task<StepResult> RunAsync(SetupSession session, IStepReporter report, CancellationToken cancellationToken)
    {
        var name = session.RequireHomeName();

        var state = await access.InspectAsync(session, report, cancellationToken).ConfigureAwait(false);

        if (!state.AcmeInstalled)
        {
            return StepResult.Failed("The certificate client is not installed on the NAS. Run step 4 again.");
        }

        var zoneId = session.ZoneId ?? settings.Load().ZoneId;

        if (!CloudflareToken.TryValidateZoneId(zoneId, out zoneId))
        {
            return StepResult.Failed("The Cloudflare zone is not known. Run step 3 again.");
        }

        var shell = await access.EnsureShellAsync(session, report, cancellationToken).ConfigureAwait(false);

        string? token = null;

        if (!string.IsNullOrEmpty(session.CloudflareToken))
        {
            if (!CloudflareToken.TryValidate(session.CloudflareToken, out var typed, out var tokenError))
            {
                session.CloudflareToken = null;
                session.TokenRequired = true;
                return StepResult.NeedsInput(tokenError);
            }

            token = typed;
            secrets.Add(token);
        }

        // ----- already there? ---------------------------------------------------------

        if (state.HasUsableCertificate)
        {
            // A token typed in this run replaces the stored one if it is another one -
            // that is how a rolled or re-created token reaches the NAS.
            if (token is not null && !SameToken(token, state.StoredTokenPrint))
            {
                var save = await NasAccess.RunAsync(
                    shell, NasScripts.SaveToken(name, token, zoneId), report, TimeSpan.FromMinutes(1), show: false, cancellationToken).ConfigureAwait(false);

                if (save.Has("token_saved"))
                {
                    report.Info("The NAS now keeps the token you pasted in this run (" + Redactor.Fingerprint(token) + ") for future renewals.");
                }
            }

            Forget(session);

            return StepResult.Done(
                "The NAS already holds a valid Let's Encrypt certificate for " + name + Until(state.CertificateEnd) + ". Nothing had to be requested.");
        }

        // ----- ask for it -------------------------------------------------------------

        if (token is null)
        {
            session.TokenRequired = true;

            return StepResult.NeedsInput(
                "Paste the Cloudflare API token again: the NAS needs it to prove the name to Let's Encrypt, and this PC did not keep it.");
        }

        report.Working("The NAS is asking Let's Encrypt for the certificate - this takes a minute or two …");
        report.Info("Asking Let's Encrypt for a certificate for " + name + ". The NAS proves the name with a temporary record at Cloudflare.");

        // A certificate that is valid but not usable - from another authority, or without
        // a stored token - is replaced; without "force" the client would keep it.
        var force = state.CertificateValid;

        var issue = await NasAccess.RunAsync(
            shell, NasScripts.Issue(name, token, zoneId, force), report, IssueTimeout, show: true, cancellationToken).ConfigureAwait(false);

        var code = issue.Number("acme_rc");

        // 2 is the client's "nothing to do, the certificate is still good".
        if (!issue.RanToEnd || code is not (0 or 2))
        {
            var why = AcmeOutput.Explain(issue.Lines);

            // A refused token is asked for again; everything else is a failure to retry.
            if (why is not null && why.Contains("token", StringComparison.OrdinalIgnoreCase))
            {
                session.CloudflareToken = null;
                session.TokenRequired = true;
                return StepResult.NeedsInput(why);
            }

            return StepResult.Failed(
                why ?? "Let's Encrypt did not issue the certificate. The lines above show what the NAS reported; the log has all of it.",
                issue.Tail());
        }

        state = await access.InspectAsync(session, report, cancellationToken).ConfigureAwait(false);

        if (!state.HasUsableCertificate)
        {
            return StepResult.Failed(
                "The certificate client reported success, but no valid Let's Encrypt certificate for " + name + " was found on the NAS afterwards. Retry.");
        }

        session.RecordChange(
            "Stored your Cloudflare API token on the NAS, in the certificate client's configuration (readable by root only).",
            "It is removed together with " + AcmeSh.Home + ". Deleting the token at Cloudflare makes it worthless at once.");

        session.RecordChange(
            "Let's Encrypt issued a certificate for " + name + ". It is listed in the public certificate logs.",
            "A certificate cannot be withdrawn from the logs; it simply expires. Nothing needs to be done.");

        Forget(session);

        return StepResult.Done("Let's Encrypt issued the certificate for " + name + Until(state.CertificateEnd) + ".");
    }

    /// <summary>The token is on the NAS now; this PC has no further use for it.</summary>
    private static void Forget(SetupSession session)
    {
        session.CloudflareToken = null;
        session.TokenRequired = false;
    }

    private static bool SameToken(string token, string storedPrint) =>
        string.Equals(Redactor.Fingerprint(token)[1..], storedPrint, StringComparison.OrdinalIgnoreCase);

    private static string Until(DateTimeOffset? end) =>
        end is { } value ? ", valid until " + value.ToLocalTime().ToString("d MMMM yyyy", CultureInfo.InvariantCulture) : string.Empty;
}
