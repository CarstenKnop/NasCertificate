using System.Text.RegularExpressions;

namespace NasCertificate.Core.Nas;

/// <summary>Makes what the certificate client prints readable, and its failures understandable.</summary>
public static partial class AcmeOutput
{
    /// <summary>
    /// The client starts every line with the date in square brackets. In a list that already
    /// shows the time, that is noise.
    /// </summary>
    public static string Clean(string line) => Stamp().Replace(line, string.Empty).Trim();

    /// <summary>True for lines worth showing: not blank, not a row of dashes, not a certificate body.</summary>
    public static bool IsWorthShowing(string line)
    {
        var text = Clean(line);

        return text.Length > 0 &&
               !text.StartsWith("-----", StringComparison.Ordinal) &&
               !Base64Line().IsMatch(text);
    }

    /// <summary>
    /// Looks through what the client said for a known cause, and says what to do about it.
    /// </summary>
    /// <returns>A sentence or two for the person, or null when nothing was recognised.</returns>
    public static string? Explain(IEnumerable<string> lines)
    {
        var all = string.Join('\n', lines);

        bool Said(string text) => all.Contains(text, StringComparison.OrdinalIgnoreCase);

        if (Said("rateLimited") || Said("too many certificates") || Said("too many failed authorizations") || Said("too many new orders"))
        {
            return "Let's Encrypt is asking for a pause: too many certificates or failed attempts for this name recently. " +
                   "Wait an hour (after failed attempts) or up to a week (after five certificates for the same name), then try again.";
        }

        if (Said("invalid domain") || Said("Cannot find this domain") || Said("Can not find this domain"))
        {
            return "Cloudflare did not let the token see this domain. Check that the token has the permission Zone - DNS - Edit " +
                   "and that this domain is among the zones the token is for, then paste the token again.";
        }

        if (Said("Error add txt for domain") || Said("Error adding txt") || Said("Authentication error") || Said("Invalid access token") || Said("Invalid request headers"))
        {
            return "Cloudflare refused the token when the NAS tried to create the proof record. " +
                   "Check that the token is active, has the permission Zone - DNS - Edit for this domain, and paste it again.";
        }

        if (Said("CAA record") || Said("urn:ietf:params:acme:error:caa"))
        {
            return "The domain has a CAA record that does not allow Let's Encrypt. " +
                   "Add a CAA record with the value letsencrypt.org at Cloudflare (DNS, Records), or remove the CAA records.";
        }

        if (Said("NXDOMAIN looking up TXT") || Said("No TXT record found") || Said("Incorrect TXT record"))
        {
            return "Let's Encrypt did not find the proof record in DNS. That is usually a matter of timing - try again in a minute.";
        }

        if (Said("Could not resolve host") || Said("Couldn't resolve host") || Said("Resolving timed out"))
        {
            return "The NAS could not look up an internet address. Check the DNS server set on the NAS (Control Panel, Network, General).";
        }

        if (Said("Connection timed out") || Said("Failed to connect") || Said("Could not get nonce") || Said("Can not init api") || Said("Cannot init API"))
        {
            return "The NAS could not reach Let's Encrypt. Check that the NAS has internet access (Control Panel, Network: gateway and DNS server).";
        }

        if (Said("Unable to authenticate to") || Said("Unable to login") || Said("Failed to authenticate"))
        {
            return "The NAS could not sign in to its own DSM to hand over the certificate. " +
                   "If automatic blocking or a firewall rule on the NAS blocks local connections, allow them and retry.";
        }

        if (Said("certificate verify failed") || Said("SSL certificate problem") || Said("self signed certificate") || Said("self-signed certificate"))
        {
            return "The NAS did not trust the certificate of the server it called. Retry; if it happens again the log has the details.";
        }

        if (Said("Unable to update certificate") || Said("Unable to find certificate"))
        {
            return "DSM did not accept the certificate from the NAS's own client. Retry; if it happens again the log has the details.";
        }

        if (Said("Verify error") || Said("Verification failed"))
        {
            return "Let's Encrypt could not verify the name. Retry in a minute; if it happens again the lines above say why.";
        }

        return null;
    }

    [GeneratedRegex(@"^\s*\[[A-Za-z]{3} [A-Za-z]{3} +\d{1,2} [^\]]*\]\s*")]
    private static partial Regex Stamp();

    [GeneratedRegex(@"^[A-Za-z0-9+/=]{40,}$")]
    private static partial Regex Base64Line();
}
