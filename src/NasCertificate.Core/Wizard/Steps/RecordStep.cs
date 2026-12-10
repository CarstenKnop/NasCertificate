using System.Net;
using NasCertificate.Core.Abstractions;
using NasCertificate.Core.Cloudflare;
using NasCertificate.Core.Security;

namespace NasCertificate.Core.Wizard.Steps;

/// <summary>
/// Step 3: make sure the home name points at the NAS - one address record at Cloudflare,
/// DNS only. A name that already has an address record this wizard did not create is
/// refused, and that record is never changed.
/// </summary>
public sealed class RecordStep(
    ICloudflareDns cloudflare,
    IDnsLookup dns,
    ISettingsStore settings,
    ITimeline timeline,
    SecretRegistry secrets) : ISetupStep
{
    private static readonly TimeSpan VisibleWithin = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan PollEvery = TimeSpan.FromSeconds(3);

    private readonly ZoneFinder _zones = new(dns);

    public string Id => StepIds.Record;

    public string Title => "Create the DNS record";

    public bool CanSkip => false;

    public async Task<StepResult> RunAsync(SetupSession session, IStepReporter report, CancellationToken cancellationToken)
    {
        var name = session.RequireHomeName();
        var nas = session.RequireNasIp();
        var zone = session.Zone ?? throw new NeedsYouException("The domain is not known yet. Run step 2 first.");

        var saved = settings.Load();

        // ----- already in order? ------------------------------------------------------

        // Known from an earlier run, and public DNS still agrees: nothing to ask, nothing to do.
        if (string.IsNullOrEmpty(session.CloudflareToken) &&
            string.Equals(saved.RecordName, name, StringComparison.OrdinalIgnoreCase) &&
            saved.ZoneId.Length > 0 &&
            await PointsToAsync(name, nas, cancellationToken).ConfigureAwait(false))
        {
            session.ZoneId = saved.ZoneId;
            session.TokenRequired = false;

            return StepResult.Done(name + " points to the NAS at " + nas + " (DNS only). Nothing had to be changed.");
        }

        // ----- the token --------------------------------------------------------------

        if (string.IsNullOrEmpty(session.CloudflareToken))
        {
            session.TokenRequired = true;
            return StepResult.NeedsInput("Create a Cloudflare API token for " + zone.Zone + " and paste it here.");
        }

        if (!CloudflareToken.TryValidate(session.CloudflareToken, out var token, out var tokenError))
        {
            session.CloudflareToken = null;
            session.TokenRequired = true;
            return StepResult.NeedsInput(tokenError);
        }

        session.CloudflareToken = token;
        secrets.Add(token);

        report.Working("Asking Cloudflare about the token …");

        try
        {
            // Tokens that belong to an account instead of a person cannot be asked about
            // at this address; for those the zone lookup below is the test.
            if (!CloudflareToken.IsAccountOwned(token))
            {
                await cloudflare.VerifyTokenAsync(token, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (CloudflareApiException ex) when (ex.Failure == CloudflareFailure.InvalidToken)
        {
            session.CloudflareToken = null;
            session.TokenRequired = true;
            return StepResult.NeedsInput(ex.Message);
        }

        report.Info("Cloudflare accepts the token (" + Redactor.Fingerprint(token) + ").");

        // ----- the zone ---------------------------------------------------------------

        CloudflareZone? found;

        try
        {
            found = await ResolveZoneAsync(session, token, zone, saved, cancellationToken).ConfigureAwait(false);
        }
        catch (CloudflareApiException ex) when (ex.Failure is CloudflareFailure.NotPermitted or CloudflareFailure.NotFound)
        {
            session.ZoneIdRequired = true;
            return StepResult.NeedsInput(ex.Message);
        }

        if (found is null)
        {
            session.ZoneIdRequired = true;

            return StepResult.NeedsInput(
                "This token may edit DNS records but not look the domain up by name. Paste the Zone ID of " + zone.Zone +
                " - it is on the domain's Overview page in the Cloudflare dashboard, at the bottom right.");
        }

        if (!string.Equals(found.Name, zone.Zone, StringComparison.OrdinalIgnoreCase))
        {
            session.ZoneIdRequired = true;

            return StepResult.NeedsInput(
                "That Zone ID belongs to " + found.Name + ", not to " + zone.Zone + ". Paste the Zone ID of " + zone.Zone + ".");
        }

        session.ZoneIdRequired = false;
        session.ZoneId = found.Id;

        // ----- what is there ----------------------------------------------------------

        report.Working("Looking at the DNS records of " + name + " …");

        IReadOnlyList<CloudflareRecord> records;

        try
        {
            records = await cloudflare.ListRecordsAsync(token, found.Id, name, cancellationToken).ConfigureAwait(false);
        }
        catch (CloudflareApiException ex) when (ex.Failure == CloudflareFailure.NotPermitted)
        {
            session.CloudflareToken = null;
            session.TokenRequired = true;
            return StepResult.NeedsInput(ex.Message);
        }

        var addressLike = records.Where(record => record.IsAddressLike).ToArray();
        var wanted = nas.ToString();

        if (addressLike.Length == 0)
        {
            report.Working("Creating the DNS record …");

            await cloudflare.CreateAddressRecordAsync(token, found.Id, name, nas, cancellationToken).ConfigureAwait(false);

            session.RecordChange(
                "Created the DNS record " + name + " -> " + wanted + " at Cloudflare (DNS only, not proxied).",
                "Cloudflare dashboard, " + zone.Zone + ", DNS, Records: delete the A record " + name + ".");

            report.Success("Created: " + name + " -> " + wanted + ", DNS only.");
        }
        else if (addressLike.Length == 1 && HomeRecord.IsOurs(addressLike[0]) && IsExactlyRight(addressLike[0], wanted))
        {
            report.Info("The record is there already, as this wizard created it.");
        }
        else if (addressLike.Length == 1 && HomeRecord.IsOurs(addressLike[0]) && addressLike[0].Type == "A")
        {
            var ours = addressLike[0];

            report.Working("Updating the wizard's own DNS record …");

            await cloudflare.UpdateAddressRecordAsync(token, found.Id, ours.Id, name, nas, cancellationToken).ConfigureAwait(false);

            session.RecordChange(
                "Updated the wizard's DNS record " + name + ": it now points to " + wanted + ", DNS only (before: " + ours.Content + (ours.Proxied ? ", proxied" : string.Empty) + ").",
                "Cloudflare dashboard, " + zone.Zone + ", DNS, Records: edit or delete the A record " + name + ".");

            report.Success("Updated: " + name + " -> " + wanted + ", DNS only.");
        }
        else
        {
            var foreign = addressLike.FirstOrDefault(record => !HomeRecord.IsOurs(record)) ?? addressLike[0];

            return StepResult.Failed(
                name + " already has a record at Cloudflare that this wizard did not create (" + Describe(foreign) +
                (addressLike.Length > 1 ? ", and " + (addressLike.Length - 1) + " more" : string.Empty) + "). " +
                "It is left untouched. Go back to step 2 and choose another name for the NAS at home.");
        }

        saved = settings.Load();
        saved.ZoneId = found.Id;
        saved.RecordName = name;
        settings.Save(saved);

        // ----- visible to the world? --------------------------------------------------

        var waited = TimeSpan.Zero;

        while (!await PointsToAsync(name, nas, cancellationToken).ConfigureAwait(false))
        {
            if (waited >= VisibleWithin)
            {
                return StepResult.Failed(
                    "The record exists at Cloudflare, but public DNS does not answer with " + wanted + " for " + name + " yet. Wait a minute and retry.");
            }

            report.Working("Waiting for the record to show up in public DNS … " + (int)waited.TotalSeconds + " s");

            await timeline.DelayAsync(PollEvery, cancellationToken).ConfigureAwait(false);
            waited += PollEvery;
        }

        session.TokenRequired = false;

        return StepResult.Done(name + " points to the NAS at " + wanted + " (DNS only). From the internet this address leads nowhere.");
    }

    private async Task<CloudflareZone?> ResolveZoneAsync(
        SetupSession session,
        string token,
        ZoneInfo zone,
        WizardSettings saved,
        CancellationToken cancellationToken)
    {
        if (CloudflareToken.TryValidateZoneId(session.ZoneIdInput, out var typed))
        {
            return await cloudflare.GetZoneAsync(token, typed, cancellationToken).ConfigureAwait(false);
        }

        var byName = await cloudflare.FindZoneAsync(token, zone.Zone, cancellationToken).ConfigureAwait(false);

        if (byName is not null)
        {
            return byName;
        }

        // Remembered from an earlier run - still checked, because it must fit this token and this domain.
        return saved.ZoneId.Length > 0
            ? await cloudflare.GetZoneAsync(token, saved.ZoneId, cancellationToken).ConfigureAwait(false)
            : null;
    }

    private async Task<bool> PointsToAsync(string name, IPAddress nas, CancellationToken cancellationToken)
    {
        var now = await _zones.AddressesAsync(name, cancellationToken).ConfigureAwait(false);

        return now.Alias is null && now.Addresses.Count == 1 && now.Addresses[0].Equals(nas);
    }

    private static bool IsExactlyRight(CloudflareRecord record, string wanted) =>
        record.Type == "A" && !record.Proxied && string.Equals(record.Content, wanted, StringComparison.Ordinal);

    private static string Describe(CloudflareRecord record) =>
        "type " + record.Type + (record.Proxied ? ", proxied through Cloudflare" : ", pointing to " + record.Content);
}
