using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json;
using NasCertificate.Core.Abstractions;

namespace NasCertificate.Core.Cloudflare;

public sealed record DnsRecord(string Name, int Type, string Data);

/// <param name="Status">DNS response code: 0 is success, 3 means the name does not exist.</param>
/// <param name="Records">The answer section.</param>
public sealed record DnsAnswer(int Status, IReadOnlyList<DnsRecord> Records)
{
    public const int TypeA = 1;
    public const int TypeNs = 2;
    public const int TypeCname = 5;
    public const int TypeAaaa = 28;
    public const int TypeCaa = 257;

    public IEnumerable<DnsRecord> OfType(int type) => Records.Where(record => record.Type == type);
}

public interface IDnsLookup
{
    /// <param name="name">The name to ask about.</param>
    /// <param name="type">Record type as text: <c>NS</c>, <c>A</c>, <c>AAAA</c>, <c>CAA</c>.</param>
    Task<DnsAnswer> QueryAsync(string name, string type, CancellationToken cancellationToken);
}

/// <summary>
/// DNS lookups over HTTPS against Cloudflare's public resolver.
/// <para>
/// This is "what the world sees": it does not go through the home router, so it is not
/// affected by a router that filters private addresses out of answers, and it sees a new
/// Cloudflare record at once. What this PC's own resolver answers is a separate question,
/// asked through <see cref="Net.ISystemResolver"/>.
/// </para>
/// </summary>
public sealed class DohDnsLookup(HttpClient http, IAppLog log) : IDnsLookup
{
    private const string Endpoint = "https://cloudflare-dns.com/dns-query";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    public async Task<DnsAnswer> QueryAsync(string name, string type, CancellationToken cancellationToken)
    {
        var address = Endpoint + "?name=" + Uri.EscapeDataString(name) + "&type=" + Uri.EscapeDataString(type);

        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.TryAddWithoutValidation("Accept", "application/dns-json");

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Timeout);

        var watch = Stopwatch.StartNew();

        using var response = await http.SendAsync(request, limit.Token).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(limit.Token).ConfigureAwait(false);

        response.EnsureSuccessStatusCode();

        var answer = Parse(body);

        log.Trace("DNS", string.Create(
            CultureInfo.InvariantCulture,
            $"{type} {name} -> status {answer.Status}, {answer.Records.Count} record(s) in {watch.ElapsedMilliseconds} ms"));

        return answer;
    }

    internal static DnsAnswer Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        var status = root.TryGetProperty("Status", out var s) && s.TryGetInt32(out var code) ? code : -1;
        var records = new List<DnsRecord>();

        if (root.TryGetProperty("Answer", out var answers) && answers.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in answers.EnumerateArray())
            {
                var name = item.TryGetProperty("name", out var n) ? n.GetString() : null;
                var data = item.TryGetProperty("data", out var d) ? d.GetString() : null;
                var type = item.TryGetProperty("type", out var t) && t.TryGetInt32(out var number) ? number : 0;

                if (name is not null && data is not null)
                {
                    records.Add(new DnsRecord(Clean(name), type, Clean(data)));
                }
            }
        }

        return new DnsAnswer(status, records);
    }

    private static string Clean(string value) => value.Trim().TrimEnd('.').ToLowerInvariant();
}

/// <param name="Zone">The domain that holds the DNS records, e.g. <c>example.com</c>.</param>
/// <param name="NameServers">Its authoritative name servers.</param>
public sealed record ZoneInfo(string Zone, IReadOnlyList<string> NameServers)
{
    /// <summary>Cloudflare's name servers are always <c>&lt;name&gt;.ns.cloudflare.com</c>.</summary>
    public bool IsOnCloudflare =>
        NameServers.Count > 0 &&
        NameServers.All(server => server.EndsWith(".ns.cloudflare.com", StringComparison.OrdinalIgnoreCase));
}

/// <summary>What public DNS says a name points to right now.</summary>
/// <param name="Addresses">Every A and AAAA answer.</param>
/// <param name="Alias">The target when the name is an alias (CNAME).</param>
public sealed record PublicAddresses(IReadOnlyList<IPAddress> Addresses, string? Alias)
{
    public bool Exists => Addresses.Count > 0 || Alias is not null;
}

/// <summary>Finds the DNS zone a name belongs to by asking for name servers from the name upward.</summary>
public sealed class ZoneFinder(IDnsLookup dns)
{
    /// <summary>What a certificate authority must be allowed as, in a CAA record, for Let's Encrypt to issue.</summary>
    public const string LetsEncryptCaa = "letsencrypt.org";

    public async Task<ZoneInfo?> FindAsync(string name, CancellationToken cancellationToken)
    {
        var labels = name.Split('.');

        // Stop before the bare top-level domain: "com" is nobody's zone to manage.
        for (var i = 0; i <= labels.Length - 2; i++)
        {
            var candidate = string.Join('.', labels[i..]);
            var answer = await dns.QueryAsync(candidate, "NS", cancellationToken).ConfigureAwait(false);

            var servers = answer
                .OfType(DnsAnswer.TypeNs)
                .Where(record => string.Equals(record.Name, candidate, StringComparison.OrdinalIgnoreCase))
                .Select(record => record.Data)
                .ToArray();

            if (servers.Length > 0)
            {
                return new ZoneInfo(candidate, servers);
            }
        }

        return null;
    }

    /// <summary>The addresses the name has in public DNS, if any.</summary>
    public async Task<PublicAddresses> AddressesAsync(string name, CancellationToken cancellationToken)
    {
        var addresses = new List<IPAddress>();
        string? alias = null;

        foreach (var type in (string[])["A", "AAAA"])
        {
            var answer = await dns.QueryAsync(name, type, cancellationToken).ConfigureAwait(false);

            foreach (var record in answer.Records)
            {
                if (record.Type is DnsAnswer.TypeA or DnsAnswer.TypeAaaa && IPAddress.TryParse(record.Data, out var address))
                {
                    if (!addresses.Contains(address))
                    {
                        addresses.Add(address);
                    }
                }
                else if (record.Type == DnsAnswer.TypeCname)
                {
                    alias ??= record.Data;
                }
            }
        }

        return new PublicAddresses(addresses, alias);
    }

    /// <summary>
    /// Looks for CAA records - the list of certificate authorities a domain allows - from
    /// the name upward; the nearest set of records counts. No records at all means every
    /// authority may issue.
    /// </summary>
    /// <returns>Null when Let's Encrypt may issue; otherwise the name that forbids it.</returns>
    public async Task<string?> FindCaaObstacleAsync(string name, string zone, CancellationToken cancellationToken)
    {
        foreach (var candidate in HomeName.SelfAndParents(name, zone))
        {
            var answer = await dns.QueryAsync(candidate, "CAA", cancellationToken).ConfigureAwait(false);

            var issuers = answer
                .OfType(DnsAnswer.TypeCaa)
                .Where(record => string.Equals(record.Name, candidate, StringComparison.OrdinalIgnoreCase))
                .Select(record => ParseCaaIssuer(record.Data))
                .Where(issuer => issuer is not null)
                .ToArray();

            if (issuers.Length == 0)
            {
                continue;
            }

            return issuers.Any(issuer => string.Equals(issuer, LetsEncryptCaa, StringComparison.OrdinalIgnoreCase))
                ? null
                : candidate;
        }

        return null;
    }

    /// <summary>
    /// The authority named in an <c>issue</c> record such as <c>0 issue "letsencrypt.org; validationmethods=dns-01"</c>.
    /// Other tags (<c>issuewild</c>, <c>iodef</c>) do not decide who may issue for one name.
    /// </summary>
    internal static string? ParseCaaIssuer(string data)
    {
        var parts = data.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);

        if (parts.Length < 3 || !string.Equals(parts[1], "issue", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var value = parts[2].Trim().Trim('"');
        var end = value.IndexOf(';', StringComparison.Ordinal);

        return (end >= 0 ? value[..end] : value).Trim();
    }
}
