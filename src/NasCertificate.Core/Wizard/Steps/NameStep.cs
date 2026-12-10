using System.Net;
using NasCertificate.Core.Cloudflare;
using NasCertificate.Core.Net;

namespace NasCertificate.Core.Wizard.Steps;

/// <summary>
/// Step 2: check the home name against public DNS - is it a name on a Cloudflare domain,
/// is it free, may Let's Encrypt issue for it - and wait for the person's approval.
/// Changes nothing.
/// </summary>
public sealed class NameStep(IDnsLookup dns, NasTrust trust, ISettingsStore settings) : ISetupStep
{
    /// <summary>
    /// A name nobody has. If it gets the same answer as the chosen name, the domain has a
    /// wildcard record and the answer says nothing about the chosen name.
    /// </summary>
    internal const string WildcardProbeLabel = "nas-certificate-wildcard-check";

    private readonly ZoneFinder _zones = new(dns);

    public string Id => StepIds.Name;

    public string Title => "Choose the home name";

    public bool CanSkip => false;

    public async Task<StepResult> RunAsync(SetupSession session, IStepReporter report, CancellationToken cancellationToken)
    {
        if (!HomeName.TryNormalize(session.HomeNameInput, out var name, out var error))
        {
            return StepResult.NeedsInput(error);
        }

        var nas = session.RequireNasIp();

        // ----- whose name is it -------------------------------------------------------

        report.Working("Looking up " + name + " in public DNS …");

        var zone = await _zones.FindAsync(name, cancellationToken).ConfigureAwait(false);

        if (zone is null)
        {
            return StepResult.NeedsInput(
                "Public DNS knows no domain that " + name + " could belong to. Check the spelling - the name must end in a domain you own.");
        }

        if (!zone.IsOnCloudflare)
        {
            return StepResult.NeedsInput(
                "The DNS of " + zone.Zone + " is not at Cloudflare (its name servers are " + string.Join(", ", zone.NameServers.Take(2)) + "). " +
                "This wizard proves the name through Cloudflare's DNS, so it needs a domain that is managed there.");
        }

        if (string.Equals(name, zone.Zone, StringComparison.OrdinalIgnoreCase))
        {
            return StepResult.NeedsInput(
                name + " is the domain itself. Choose a name below it for the NAS, for example nas-lan." + zone.Zone + ".");
        }

        report.Info(name + " belongs to " + zone.Zone + ", whose DNS is at Cloudflare.");

        // ----- is it free -------------------------------------------------------------

        var existing = await _zones.AddressesAsync(name, cancellationToken).ConfigureAwait(false);

        if (existing.Exists)
        {
            var pointsHere = existing.Alias is null && existing.Addresses.Count == 1 && existing.Addresses[0].Equals(nas);
            var onlyPrivate = existing.Alias is null && existing.Addresses.All(PrivateAddress.IsPrivate);

            if (pointsHere)
            {
                report.Info(name + " already points to the NAS.");
            }
            else if (onlyPrivate)
            {
                report.Warning(
                    name + " already exists and points to another home address (" + string.Join(", ", existing.Addresses) + "). " +
                    "The next step looks at the record at Cloudflare: it is updated only if this wizard created it.");
            }
            else if (await IsWildcardAsync(name, existing, cancellationToken).ConfigureAwait(false))
            {
                report.Info(
                    zone.Zone + " has a wildcard record, so every name below it already gets an answer. " +
                    "Whether " + name + " itself is free is checked at Cloudflare in the next step.");
            }
            else
            {
                return StepResult.NeedsInput(
                    name + " is already in use: public DNS answers with " + Describe(existing) + ". " +
                    "The wizard never changes a name that is in use. Choose another one for the NAS at home, for example " + Suggest(name, zone.Zone) + ".");
            }
        }
        else
        {
            report.Info(name + " is free.");
        }

        // ----- may Let's Encrypt issue for it -----------------------------------------

        var obstacle = await _zones.FindCaaObstacleAsync(name, zone.Zone, cancellationToken).ConfigureAwait(false);

        if (obstacle is not null)
        {
            return StepResult.Failed(
                obstacle + " has CAA records - the list of certificate authorities that may issue for it - and Let's Encrypt is not on it. " +
                "Add a CAA record with the tag \"issue\" and the value \"" + ZoneFinder.LetsEncryptCaa + "\" at Cloudflare (DNS, Records), then retry.");
        }

        session.HomeName = name;
        session.Zone = zone;
        trust.HomeName = name;

        // ----- the person's go-ahead --------------------------------------------------

        var saved = settings.Load();

        var approvedNow = session.ChangesApproved && string.Equals(session.ApprovalIsFor, name, StringComparison.OrdinalIgnoreCase);
        var approvedBefore = string.Equals(saved.ApprovedName, name, StringComparison.OrdinalIgnoreCase);

        if (!approvedNow && !approvedBefore)
        {
            session.ChangesApproved = false;
            session.ApprovalIsFor = name;

            return StepResult.NeedsInput("Read what the set-up will change, then press \"Start the setup\".");
        }

        saved.HomeName = name;
        saved.ApprovedName = name;
        settings.Save(saved);

        return StepResult.Done(name + " can be used: it belongs to " + zone.Zone + " at Cloudflare and nothing else uses it.");
    }

    private async Task<bool> IsWildcardAsync(string name, PublicAddresses existing, CancellationToken cancellationToken)
    {
        var parent = name[(name.IndexOf('.', StringComparison.Ordinal) + 1)..];
        var sibling = await _zones.AddressesAsync(WildcardProbeLabel + "." + parent, cancellationToken).ConfigureAwait(false);

        return sibling.Exists &&
               string.Equals(sibling.Alias, existing.Alias, StringComparison.OrdinalIgnoreCase) &&
               new HashSet<IPAddress>(sibling.Addresses).SetEquals(existing.Addresses);
    }

    private static string Describe(PublicAddresses existing)
    {
        if (existing.Alias is { } alias)
        {
            return "an alias to " + alias;
        }

        return existing.Addresses.Count == 1
            ? "the public address " + existing.Addresses[0] + " (a website, a tunnel or Cloudflare's proxy)"
            : "public addresses (a website, a tunnel or Cloudflare's proxy)";
    }

    private static string Suggest(string name, string zone)
    {
        var first = name.Split('.')[0];
        return (first.EndsWith("-lan", StringComparison.Ordinal) ? first + "2" : first + "-lan") + "." + zone;
    }
}
