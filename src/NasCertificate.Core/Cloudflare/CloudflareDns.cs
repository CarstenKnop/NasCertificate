using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NasCertificate.Core.Abstractions;

namespace NasCertificate.Core.Cloudflare;

/// <summary>What a Cloudflare API token looks like, as far as can be told without asking Cloudflare.</summary>
public static partial class CloudflareToken
{
    /// <summary>Where a person creates one.</summary>
    public const string TokenPageUrl = "https://dash.cloudflare.com/profile/api-tokens";

    /// <summary>
    /// The same page with the form filled in for the one permission the wizard needs:
    /// Zone - DNS - Edit. The person still chooses the one domain it applies to.
    /// </summary>
    public const string PrefilledTokenUrl =
        TokenPageUrl +
        "?permissionGroupKeys=%5B%7B%22key%22%3A%22dns%22%2C%22type%22%3A%22edit%22%7D%5D&accountId=%2A&zoneId=all&name=NAS%20Certificate";

    /// <summary>Opens the dashboard at the overview of whichever domain the person then picks; the Zone ID is on that page.</summary>
    public const string ZoneOverviewUrl = "https://dash.cloudflare.com/?to=/:account/:zone";

    /// <summary>Removes what a copy and paste tends to add around a token.</summary>
    public static string Clean(string? pasted) => (pasted ?? string.Empty).Trim().Trim('"', '\'');

    /// <summary>
    /// Tokens are 40 URL-safe characters, newer ones with a prefix and a checksum. The check
    /// is deliberately loose about length - and strict about the characters, because the
    /// token is later written into a script on the NAS.
    /// </summary>
    public static bool TryValidate(string? pasted, out string token, out string error)
    {
        token = Clean(pasted);
        error = string.Empty;

        if (token.Length == 0)
        {
            error = "Paste the API token Cloudflare showed you when you created it.";
            return false;
        }

        if (token.StartsWith("cfk_", StringComparison.Ordinal))
        {
            error = "That is the Global API Key, which can change everything in your Cloudflare account. Create an API token for this one domain instead.";
            return false;
        }

        if (!Shape().IsMatch(token))
        {
            error = "That does not look like a Cloudflare API token. A token is one unbroken run of about 40 to 60 letters, digits, hyphens and underscores.";
            return false;
        }

        return true;
    }

    /// <summary>Account-owned tokens cannot be checked at the address meant for a person's own tokens.</summary>
    public static bool IsAccountOwned(string token) => token.StartsWith("cfat_", StringComparison.Ordinal);

    /// <summary>A Zone ID is 32 hexadecimal digits.</summary>
    public static bool TryValidateZoneId(string? pasted, out string zoneId)
    {
        zoneId = (pasted ?? string.Empty).Trim().ToLowerInvariant();
        return ZoneIdShape().IsMatch(zoneId);
    }

    [GeneratedRegex(@"^[A-Za-z0-9_\-]{30,200}$")]
    private static partial Regex Shape();

    [GeneratedRegex("^[0-9a-f]{32}$")]
    private static partial Regex ZoneIdShape();
}

public sealed record CloudflareZone(string Id, string Name, string Status);

public sealed record CloudflareRecord(string Id, string Type, string Name, string Content, bool Proxied, int Ttl, string? Comment)
{
    /// <summary>True for the record types that give a name an address: nothing else may share the name with ours.</summary>
    public bool IsAddressLike => Type is "A" or "AAAA" or "CNAME";
}

/// <summary>How the wizard marks, and later recognises, the one DNS record it created.</summary>
public static class HomeRecord
{
    public const string Marker = "NAS Certificate";

    /// <summary>Cloudflare shows this beside the record. At most 100 characters on a free plan.</summary>
    public const string Comment = Marker + ": home-only name for the NAS (DNS only - do not proxy)";

    /// <summary>"Automatic", which Cloudflare serves as five minutes for a record that is not proxied.</summary>
    public const int AutomaticTtl = 1;

    public static bool IsOurs(CloudflareRecord record) =>
        record.Comment is { } comment && comment.StartsWith(Marker, StringComparison.OrdinalIgnoreCase);
}

public enum CloudflareFailure
{
    /// <summary>Cloudflare does not know the token, or it is disabled or expired.</summary>
    InvalidToken,

    /// <summary>The token is fine but may not do this.</summary>
    NotPermitted,

    NotFound,

    Other
}

/// <summary>Cloudflare's API said no; the message is Cloudflare's own where it gave one.</summary>
public sealed class CloudflareApiException(string message, CloudflareFailure failure = CloudflareFailure.Other) : Exception(message)
{
    public CloudflareFailure Failure { get; } = failure;
}

/// <summary>
/// The few calls to Cloudflare the wizard makes from this PC. The token is passed to each
/// call and kept nowhere in the client.
/// </summary>
public interface ICloudflareDns
{
    /// <summary>Asks Cloudflare whether the token is known and active. Throws when it is not.</summary>
    Task VerifyTokenAsync(string token, CancellationToken cancellationToken);

    /// <returns>The zone, or null when this token is not allowed to look zones up by name.</returns>
    Task<CloudflareZone?> FindZoneAsync(string token, string zoneName, CancellationToken cancellationToken);

    Task<CloudflareZone> GetZoneAsync(string token, string zoneId, CancellationToken cancellationToken);

    /// <summary>Every record, of any type, with exactly this name.</summary>
    Task<IReadOnlyList<CloudflareRecord>> ListRecordsAsync(string token, string zoneId, string name, CancellationToken cancellationToken);

    /// <summary>Creates the DNS-only address record, marked as made by this wizard.</summary>
    Task<CloudflareRecord> CreateAddressRecordAsync(string token, string zoneId, string name, IPAddress address, CancellationToken cancellationToken);

    /// <summary>Points an existing record of this wizard at another address.</summary>
    Task<CloudflareRecord> UpdateAddressRecordAsync(string token, string zoneId, string recordId, string name, IPAddress address, CancellationToken cancellationToken);
}

public sealed class CloudflareDnsClient(HttpClient http, IAppLog log) : ICloudflareDns
{
    private const string Source = "Cloudflare";
    private const string Root = "https://api.cloudflare.com/client/v4/";

    private const string DnsPermissionHint =
        "The token cannot manage DNS records of this domain. It needs the permission DNS - Edit, and this domain must be among the zones the token is for.";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    public async Task VerifyTokenAsync(string token, CancellationToken cancellationToken)
    {
        var (status, body) = await SendAsync(HttpMethod.Get, "user/tokens/verify", null, token, "Verify token", cancellationToken).ConfigureAwait(false);

        if (!Succeeded(status, body))
        {
            throw new CloudflareApiException(
                "Cloudflare does not accept this token" + Said(body) + " Check that all of it was copied, or create a new one.",
                CloudflareFailure.InvalidToken);
        }

        var state = body.GetProperty("result").TryGetProperty("status", out var s) ? s.GetString() : null;

        if (!string.Equals(state, "active", StringComparison.OrdinalIgnoreCase))
        {
            throw new CloudflareApiException(
                "Cloudflare says this token is " + (state ?? "not active") + ". Create a new one.",
                CloudflareFailure.InvalidToken);
        }
    }

    public async Task<CloudflareZone?> FindZoneAsync(string token, string zoneName, CancellationToken cancellationToken)
    {
        var (status, body) = await SendAsync(
            HttpMethod.Get, "zones?name=" + Uri.EscapeDataString(zoneName), null, token, "Find zone", cancellationToken).ConfigureAwait(false);

        // A token that may only edit DNS is not necessarily allowed to list zones; that is
        // not an error, the Zone ID can be given instead.
        if (status is HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized)
        {
            return null;
        }

        EnsureSuccess(status, body, DnsPermissionHint);

        foreach (var item in body.GetProperty("result").EnumerateArray())
        {
            var zone = ReadZone(item);

            if (string.Equals(zone.Name, zoneName, StringComparison.OrdinalIgnoreCase))
            {
                return zone;
            }
        }

        return null;
    }

    public async Task<CloudflareZone> GetZoneAsync(string token, string zoneId, CancellationToken cancellationToken)
    {
        var (status, body) = await SendAsync(HttpMethod.Get, "zones/" + zoneId, null, token, "Read zone", cancellationToken).ConfigureAwait(false);

        EnsureSuccess(status, body, "The token has no access to the zone with this Zone ID. Check the ID, and that this domain is among the zones the token is for.");

        return ReadZone(body.GetProperty("result"));
    }

    public async Task<IReadOnlyList<CloudflareRecord>> ListRecordsAsync(string token, string zoneId, string name, CancellationToken cancellationToken)
    {
        var (status, body) = await SendAsync(
            HttpMethod.Get,
            "zones/" + zoneId + "/dns_records?name=" + Uri.EscapeDataString(name) + "&per_page=100",
            null,
            token,
            "List records",
            cancellationToken).ConfigureAwait(false);

        EnsureSuccess(status, body, DnsPermissionHint);

        var records = new List<CloudflareRecord>();

        foreach (var item in body.GetProperty("result").EnumerateArray())
        {
            var record = ReadRecord(item);

            // The filter is exact already; this is a second look, because everything that
            // follows relies on the record being for this very name.
            if (string.Equals(record.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                records.Add(record);
            }
        }

        return records;
    }

    public async Task<CloudflareRecord> CreateAddressRecordAsync(string token, string zoneId, string name, IPAddress address, CancellationToken cancellationToken)
    {
        var (status, body) = await SendAsync(
            HttpMethod.Post, "zones/" + zoneId + "/dns_records", RecordBody(name, address), token, "Create record", cancellationToken).ConfigureAwait(false);

        EnsureSuccess(status, body, DnsPermissionHint);

        return ReadRecord(body.GetProperty("result"));
    }

    public async Task<CloudflareRecord> UpdateAddressRecordAsync(string token, string zoneId, string recordId, string name, IPAddress address, CancellationToken cancellationToken)
    {
        var (status, body) = await SendAsync(
            HttpMethod.Patch, "zones/" + zoneId + "/dns_records/" + recordId, RecordBody(name, address), token, "Update record", cancellationToken).ConfigureAwait(false);

        EnsureSuccess(status, body, DnsPermissionHint);

        return ReadRecord(body.GetProperty("result"));
    }

    private static JsonObject RecordBody(string name, IPAddress address) => new()
    {
        ["type"] = address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6 ? "AAAA" : "A",
        ["name"] = name,
        ["content"] = address.ToString(),
        ["ttl"] = HomeRecord.AutomaticTtl,

        // The whole point: Cloudflare answers with the address itself and does not put its
        // proxy in front. A proxied record would lead to Cloudflare, not into the home.
        ["proxied"] = false,
        ["comment"] = HomeRecord.Comment
    };

    private static CloudflareZone ReadZone(JsonElement item) => new(
        item.GetProperty("id").GetString() ?? string.Empty,
        item.TryGetProperty("name", out var name) ? name.GetString() ?? string.Empty : string.Empty,
        item.TryGetProperty("status", out var status) ? status.GetString() ?? string.Empty : string.Empty);

    private static CloudflareRecord ReadRecord(JsonElement item) => new(
        item.GetProperty("id").GetString() ?? string.Empty,
        item.TryGetProperty("type", out var type) ? type.GetString() ?? string.Empty : string.Empty,
        (item.TryGetProperty("name", out var name) ? name.GetString() ?? string.Empty : string.Empty).TrimEnd('.').ToLowerInvariant(),
        item.TryGetProperty("content", out var content) ? content.GetString() ?? string.Empty : string.Empty,
        item.TryGetProperty("proxied", out var proxied) && proxied.ValueKind == JsonValueKind.True,
        item.TryGetProperty("ttl", out var ttl) && ttl.TryGetInt32(out var seconds) ? seconds : 0,
        item.TryGetProperty("comment", out var comment) && comment.ValueKind == JsonValueKind.String ? comment.GetString() : null);

    private async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(
        HttpMethod method,
        string path,
        JsonObject? body,
        string token,
        string purpose,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, Root + path);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        if (body is not null)
        {
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Timeout);

        var watch = Stopwatch.StartNew();

        using var response = await http.SendAsync(request, limit.Token).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync(limit.Token).ConfigureAwait(false);

        // What was asked and how it went - never the address with its identifiers, the
        // headers or the body.
        log.Trace(Source, string.Create(
            CultureInfo.InvariantCulture,
            $"{purpose}: {method} -> {(int)response.StatusCode} in {watch.ElapsedMilliseconds} ms"));

        try
        {
            using var document = JsonDocument.Parse(text);
            return (response.StatusCode, document.RootElement.Clone());
        }
        catch (JsonException)
        {
            return (response.StatusCode, default);
        }
    }

    private static bool Succeeded(HttpStatusCode status, JsonElement body) =>
        (int)status is >= 200 and < 300 &&
        body.ValueKind == JsonValueKind.Object &&
        body.TryGetProperty("success", out var success) &&
        success.ValueKind == JsonValueKind.True &&
        body.TryGetProperty("result", out var result) &&
        result.ValueKind is JsonValueKind.Object or JsonValueKind.Array;

    private static string Said(JsonElement body)
    {
        var message = ErrorText(body);
        return message.Length > 0 ? " (\"" + message + "\")." : ".";
    }

    private static string ErrorText(JsonElement body)
    {
        if (body.ValueKind != JsonValueKind.Object ||
            !body.TryGetProperty("errors", out var errors) ||
            errors.ValueKind != JsonValueKind.Array)
        {
            return string.Empty;
        }

        return string.Join(
            " ",
            errors.EnumerateArray()
                .Select(item => item.ValueKind == JsonValueKind.Object && item.TryGetProperty("message", out var m) ? m.GetString() : null)
                .Where(text => !string.IsNullOrEmpty(text)));
    }

    private static void EnsureSuccess(HttpStatusCode status, JsonElement body, string permissionHint)
    {
        if (Succeeded(status, body))
        {
            return;
        }

        var message = ErrorText(body);

        if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            throw new CloudflareApiException(
                permissionHint + (message.Length > 0 ? " Cloudflare said: " + message : string.Empty),
                CloudflareFailure.NotPermitted);
        }

        if (status == HttpStatusCode.NotFound)
        {
            throw new CloudflareApiException(
                "Cloudflare did not find it. " + (message.Length > 0 ? message : string.Empty),
                CloudflareFailure.NotFound);
        }

        if ((int)status == 429)
        {
            throw new CloudflareApiException("Cloudflare is asking for a pause (too many requests). Wait five minutes and try again.");
        }

        throw new CloudflareApiException(string.Create(
            CultureInfo.InvariantCulture,
            $"Cloudflare answered HTTP {(int)status}. {(message.Length > 0 ? message : "No explanation was given.")}"));
    }
}
