using System.Globalization;
using NasCertificate.Core.Dsm;
using NasCertificate.Core.Net;
using NasCertificate.Core.Security;

namespace NasCertificate.Core.Wizard.Steps;

/// <summary>
/// Step 1: find the NAS, decide whether the server answering there may be trusted with the
/// password, sign in, and make sure the account is an administrator. Changes nothing on
/// the NAS.
/// </summary>
public sealed class ConnectStep(
    IDsm dsm,
    ICertificateProbe probe,
    ISystemResolver resolver,
    NasTrust trust,
    ISettingsStore settings,
    SecretRegistry secrets) : ISetupStep
{
    public string Id => StepIds.Connect;

    public string Title => "Connect to the NAS";

    public bool CanSkip => false;

    public async Task<StepResult> RunAsync(SetupSession session, IStepReporter report, CancellationToken cancellationToken)
    {
        if (!NasAddress.TryNormalize(session.NasAddressInput, out var endpoint, out var error))
        {
            return StepResult.NeedsInput(error);
        }

        // ----- where is it ------------------------------------------------------------

        report.Working("Looking for the NAS at " + endpoint.Display + " …");

        var addresses = await resolver.ResolveAsync(endpoint.Host, cancellationToken).ConfigureAwait(false);

        if (addresses.Count == 0)
        {
            return StepResult.NeedsInput("This PC cannot find \"" + endpoint.Host + "\". Check the spelling, or use the IP address of the NAS instead.");
        }

        var home = addresses.FirstOrDefault(PrivateAddress.IsPrivateV4);

        if (home is null)
        {
            return StepResult.NeedsInput(
                endpoint.Host + " is not an address on a home network. This wizard is for a NAS at home: the name it sets up " +
                "points to a private address that cannot be reached from the internet. Use the address the NAS has at home.");
        }

        // ----- who is answering -------------------------------------------------------

        ServedCertificate served;

        try
        {
            served = await probe.ProbeAsync(endpoint.Host, endpoint.Port, endpoint.Host, cancellationToken).ConfigureAwait(false);
        }
        catch (CertificateProbeException ex)
        {
            return StepResult.NeedsInput(
                ex.Message + " Check the address and the port - DSM answers on 5001 for HTTPS unless that was changed - and that the NAS is switched on.");
        }

        var saved = settings.Load();
        var sameNas = string.Equals(saved.NasAddress, Remembered(endpoint), StringComparison.OrdinalIgnoreCase);

        if (saved.HomeName.Length > 0)
        {
            trust.HomeName = saved.HomeName;
        }

        if (sameNas)
        {
            foreach (var pinned in saved.PinnedCertificates)
            {
                trust.Pin(pinned);
            }
        }

        report.Info(Describe(served));

        if (!trust.Accepts(served))
        {
            var firstContact = !sameNas || saved.PinnedCertificates.Count == 0;
            var accepted = string.Equals(session.AcceptedCertificate, served.Sha256, StringComparison.OrdinalIgnoreCase);

            if (!firstContact && !accepted)
            {
                session.ChangedCertificate = served;

                return StepResult.NeedsInput(
                    "The NAS presents a different certificate than last time (fingerprint " + served.ShortFingerprint + "). " +
                    "If you or DSM changed the certificate, choose \"Trust this certificate\". If not, stop here: something else may be answering at this address.");
            }

            trust.Pin(served.Sha256);

            saved.PinnedCertificates = firstContact ? [served.Sha256] : [.. saved.PinnedCertificates.Append(served.Sha256).Distinct(StringComparer.OrdinalIgnoreCase)];

            report.Info(firstContact
                ? "First contact: the certificate's fingerprint (" + served.ShortFingerprint + ") is remembered. From now on the password is sent only to a server that presents it."
                : "The new certificate (" + served.ShortFingerprint + ") is trusted from now on.");
        }

        session.ChangedCertificate = null;
        session.AcceptedCertificate = null;
        session.CertificateAtStart = served;

        saved.NasAddress = Remembered(endpoint);
        settings.Save(saved);

        // ----- sign in ----------------------------------------------------------------

        var account = session.AccountInput.Trim();
        var password = session.Password;

        if (account.Length == 0 || string.IsNullOrEmpty(password))
        {
            return StepResult.NeedsInput("Sign in with an administrator account of the NAS.");
        }

        secrets.Add(password);

        var alreadySignedIn = dsm.IsSignedIn &&
                              session.Endpoint == endpoint &&
                              string.Equals(session.Account, account, StringComparison.Ordinal);

        TerminalState? terminal = null;

        if (alreadySignedIn)
        {
            try
            {
                terminal = await dsm.GetTerminalAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (DsmException ex) when (ex.IsSessionLost)
            {
                alreadySignedIn = false;
            }
        }

        if (!alreadySignedIn)
        {
            await dsm.SignOutAsync(cancellationToken).ConfigureAwait(false);

            report.Working("Signing in to DSM …");

            var code = session.SignInCode;
            session.SignInCode = null;
            secrets.Add(code);

            try
            {
                await dsm.SignInAsync(endpoint, account, password, code, cancellationToken).ConfigureAwait(false);
            }
            catch (DsmSignInException ex)
            {
                session.CodeRequired = ex.Failure is SignInFailure.CodeRequired or SignInFailure.CodeWrong;
                return StepResult.NeedsInput(ex.Message);
            }
            finally
            {
                secrets.Remove(code);
            }
        }

        session.CodeRequired = false;

        // ----- may this account do what is needed -------------------------------------

        try
        {
            terminal ??= await dsm.GetTerminalAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DsmException ex) when (ex.IsNotPermitted)
        {
            await dsm.SignOutAsync(cancellationToken).ConfigureAwait(false);

            return StepResult.NeedsInput(
                "\"" + account + "\" is not an administrator of the NAS. The set-up changes the certificate and creates a scheduled task, " +
                "which only members of the administrators group may do. Sign in with an administrator account.");
        }

        var info = await dsm.GetInfoAsync(cancellationToken).ConfigureAwait(false);

        if (info.MajorVersion is > 0 and < 7)
        {
            return StepResult.Failed(
                "This NAS runs " + info.VersionString + ". The wizard needs DSM 7 or newer.");
        }

        session.Endpoint = endpoint;
        session.NasIp = home;
        session.Account = account;
        session.Info = info;

        saved = settings.Load();
        saved.Account = account;
        settings.Save(saved);

        report.Success("Signed in to " + info.Display + " as an administrator.");
        report.Info(terminal.SshEnabled
            ? "SSH is switched on on the NAS."
            : "SSH is switched off on the NAS. The wizard switches it on when it needs it and off again at the end.");

        return StepResult.Done("Connected to " + info.Display + " at " + home + ".");
    }

    private static string Remembered(NasEndpoint endpoint) =>
        endpoint.Host + ":" + endpoint.Port.ToString(CultureInfo.InvariantCulture);

    private static string Describe(ServedCertificate served)
    {
        var issued = served.SelfSigned
            ? "a certificate the NAS signed itself"
            : "a certificate for " + served.Subject + " from " + served.Issuer;

        return served.ChainTrusted
            ? "The NAS presents " + issued + ", which this PC trusts."
            : "The NAS presents " + issued + ". Browsers do not trust it - that is what this wizard changes.";
    }
}
