using NasCertificate.Core.Nas;

namespace NasCertificate.Core.Wizard.Steps;

/// <summary>
/// Step 4: open the administrator connection, look at the NAS, and install the certificate
/// client if it is not there. Everything that could stop the later steps is found here,
/// before a certificate is asked for.
/// </summary>
public sealed class PrepareStep(NasAccess access) : ISetupStep
{
    private static readonly TimeSpan InstallTimeout = TimeSpan.FromMinutes(6);

    public string Id => StepIds.Prepare;

    public string Title => "Prepare the NAS";

    public bool CanSkip => false;

    public async Task<StepResult> RunAsync(SetupSession session, IStepReporter report, CancellationToken cancellationToken)
    {
        var name = session.RequireHomeName();

        var shell = await access.EnsureShellAsync(session, report, cancellationToken).ConfigureAwait(false);

        report.Info("Connected to the NAS as administrator (root).");

        var state = await access.InspectAsync(session, report, cancellationToken).ConfigureAwait(false);

        // ----- can the rest work at all -----------------------------------------------

        if (state.MissingTools.Count > 0)
        {
            return StepResult.Failed(
                "The NAS lacks a tool the set-up needs: " + string.Join(", ", state.MissingTools) + ". " +
                "That is unusual for DSM 7 - check that DSM is up to date.");
        }

        if (!state.ReachesLetsEncrypt)
        {
            return StepResult.Failed(
                "The NAS cannot reach Let's Encrypt on the internet. It only needs outgoing connections - check the gateway and the DNS server " +
                "in DSM (Control Panel, Network, General) and that no firewall rule blocks the NAS from going out.");
        }

        if (!state.ReachesCloudflare)
        {
            return StepResult.Failed(
                "The NAS cannot reach Cloudflare's API on the internet. Check the gateway and the DNS server in DSM (Control Panel, Network, General).");
        }

        report.Info("The NAS reaches Let's Encrypt and Cloudflare.");

        var target = state.ChooseDeployTarget(name);

        if (target is null)
        {
            return StepResult.Failed(
                "The NAS cannot reach its own DSM in a way that works for renewals: DSM redirects its unencrypted port to HTTPS, " +
                "and the NAS does not reach itself as " + name + ". Either remove the tick at \"Automatically redirect HTTP connection to HTTPS for DSM desktop\" " +
                "(Control Panel, Login Portal, DSM), or make sure the DNS server the NAS uses answers for " + name + ". Then retry.");
        }

        session.Target = target;

        report.Info(target.UsesHomeName
            ? "DSM redirects to HTTPS, so the NAS will hand over certificates at " + target.Display + "."
            : "The NAS hands over certificates to DSM locally, at " + target.Display + ".");

        // ----- tidy up ----------------------------------------------------------------

        if (state.LeftoverTemporaryAdministrator)
        {
            var removal = await NasAccess.RunAsync(
                shell, NasScripts.RemoveTemporaryAdministrator(name), report, TimeSpan.FromMinutes(1), show: false, cancellationToken).ConfigureAwait(false);

            if (removal.Has("removed_temp_admin"))
            {
                report.Info("Removed the account \"" + AcmeSh.TemporaryAdministrator + "\" that an interrupted earlier run had left behind.");
            }
            else
            {
                report.Warning("An account \"" + AcmeSh.TemporaryAdministrator + "\" from an interrupted earlier run exists and could not be removed. Delete it in Control Panel, User & Group.");
            }
        }

        // ----- the certificate client -------------------------------------------------

        if (state.AcmeInstalled)
        {
            return StepResult.Done("The NAS is ready. The certificate client acme.sh " + state.AcmeVersion + " is installed already.");
        }

        if (!state.ReachesGitHub)
        {
            return StepResult.Failed(
                "The NAS cannot reach GitHub, where the certificate client acme.sh is downloaded from. Check the NAS's internet access and retry.");
        }

        report.Working("Installing the certificate client acme.sh " + AcmeSh.Version + " on the NAS …");

        var install = await NasAccess.RunAsync(shell, NasScripts.Install(name), report, InstallTimeout, show: true, cancellationToken).ConfigureAwait(false);

        var installed = install.Value("acme_version");

        if (!install.RanToEnd || install.Number("acme_rc") != 0 || !AcmeSh.IsAtLeast(installed, AcmeSh.MinimumVersion))
        {
            var where = install.Value("stage") switch
            {
                "download" => "The download from GitHub failed.",
                "unpack" => "The downloaded file could not be unpacked.",
                _ => "The installer did not finish."
            };

            return StepResult.Failed(where + " Retry; if it happens again the log shows what the NAS said.", install.Tail());
        }

        session.RecordChange(
            "Installed the certificate client acme.sh " + installed + " on the NAS, in " + AcmeSh.Home + ".",
            "With SSH on, as an administrator: sudo rm -rf " + AcmeSh.Home);

        return StepResult.Done("The NAS is ready. Installed the certificate client acme.sh " + installed + ".");
    }
}
