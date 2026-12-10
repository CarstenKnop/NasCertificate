using System.Net;
using NasCertificate.Core.Cloudflare;
using NasCertificate.Core.Net;

namespace NasCertificate.Core.Tests.Fakes;

/// <summary>Certificates as a server might present them. Fingerprints are 64 made-up hex digits.</summary>
public static class Certs
{
    public static readonly DateTimeOffset IssuedOn = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    public static string Sha(char digit) => new(digit, 64);

    /// <summary>What a NAS presents out of the box: signed by itself, for a name nobody typed.</summary>
    public static ServedCertificate SelfSigned(char digit = '1') => new(
        "synology",
        ["synology"],
        "Synology Inc.",
        IssuedOn.AddYears(-1),
        IssuedOn.AddYears(1),
        Sha(digit),
        ChainTrusted: false,
        NameMatches: false,
        SelfSigned: true);

    public static ServedCertificate LetsEncrypt(string name, string sha, bool askedByName = true) => new(
        name,
        [name],
        "Let's Encrypt R12",
        IssuedOn,
        IssuedOn.AddDays(90),
        sha,
        ChainTrusted: true,
        NameMatches: askedByName,
        SelfSigned: false);
}

/// <summary>Answers for the certificate a server presents, without a network.</summary>
public sealed class FakeProbe : ICertificateProbe
{
    public List<(string Host, int Port, string ServerName)> Probes { get; } = [];

    /// <summary>Thrown first, one per probe.</summary>
    public Queue<CertificateProbeException> Failures { get; } = new();

    /// <summary>What is presented, given the host connected to and the name asked for.</summary>
    public Func<string, string, ServedCertificate> Serve { get; set; } = (_, _) => Certs.SelfSigned();

    public Task<ServedCertificate> ProbeAsync(string host, int port, string serverName, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Probes.Add((host, port, serverName));

        return Failures.TryDequeue(out var failure) ? throw failure : Task.FromResult(Serve(host, serverName));
    }
}

/// <summary>This PC's own name lookup. An address is its own answer; a name is known only when a test says so.</summary>
public sealed class FakeResolver : ISystemResolver
{
    private readonly Dictionary<string, IReadOnlyList<IPAddress>> _known = new(StringComparer.OrdinalIgnoreCase);

    public List<string> Lookups { get; } = [];

    /// <summary>Answers given first, one per lookup - for a name that takes a while to appear.</summary>
    public Queue<IReadOnlyList<IPAddress>> First { get; } = new();

    public FakeResolver Knows(string name, params IPAddress[] addresses)
    {
        _known[name] = addresses;
        return this;
    }

    public Task<IReadOnlyList<IPAddress>> ResolveAsync(string name, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Lookups.Add(name);

        if (First.TryDequeue(out var early))
        {
            return Task.FromResult(early);
        }

        if (IPAddress.TryParse(name, out var literal))
        {
            return Task.FromResult<IReadOnlyList<IPAddress>>([literal]);
        }

        return Task.FromResult(_known.TryGetValue(name, out var addresses) ? addresses : []);
    }
}

/// <summary>A Cloudflare account with one zone and whatever records a test puts there.</summary>
public sealed class FakeCloudflare : ICloudflareDns
{
    private int _nextId = 1;

    public List<string> Calls { get; } = [];

    /// <summary>The tokens Cloudflare knows.</summary>
    public HashSet<string> ValidTokens { get; } = [TestSecrets.ApiToken, TestSecrets.AccountToken];

    public bool MayListZones { get; set; } = true;

    public bool MayEditRecords { get; set; } = true;

    public List<CloudflareZone> Zones { get; } = [new(Home.ZoneId, Home.Zone, "active")];

    public List<CloudflareRecord> Records { get; } = [];

    /// <summary>Called after a record was created or changed - where public DNS learns about it.</summary>
    public Action<CloudflareRecord>? OnPublished { get; set; }

    public CloudflareRecord Add(string type, string name, string content, bool proxied = false, string? comment = null)
    {
        var record = new CloudflareRecord("rec-" + _nextId++, type, name, content, proxied, HomeRecord.AutomaticTtl, comment);
        Records.Add(record);
        return record;
    }

    public Task VerifyTokenAsync(string token, CancellationToken cancellationToken)
    {
        Calls.Add("Verify");
        Require(token);

        return Task.CompletedTask;
    }

    public Task<CloudflareZone?> FindZoneAsync(string token, string zoneName, CancellationToken cancellationToken)
    {
        Calls.Add("FindZone");
        Require(token);

        return Task.FromResult(MayListZones
            ? Zones.FirstOrDefault(zone => string.Equals(zone.Name, zoneName, StringComparison.OrdinalIgnoreCase))
            : null);
    }

    public Task<CloudflareZone> GetZoneAsync(string token, string zoneId, CancellationToken cancellationToken)
    {
        Calls.Add("GetZone");
        Require(token);

        return Task.FromResult(
            Zones.FirstOrDefault(zone => zone.Id == zoneId) ??
            throw new CloudflareApiException("Cloudflare did not find it.", CloudflareFailure.NotFound));
    }

    public Task<IReadOnlyList<CloudflareRecord>> ListRecordsAsync(string token, string zoneId, string name, CancellationToken cancellationToken)
    {
        Calls.Add("ListRecords");
        Require(token);
        RequireEdit();

        return Task.FromResult<IReadOnlyList<CloudflareRecord>>(
            [.. Records.Where(record => string.Equals(record.Name, name, StringComparison.OrdinalIgnoreCase))]);
    }

    public Task<CloudflareRecord> CreateAddressRecordAsync(string token, string zoneId, string name, IPAddress address, CancellationToken cancellationToken)
    {
        Calls.Add("Create");
        Require(token);
        RequireEdit();

        var record = Add("A", name, address.ToString(), proxied: false, HomeRecord.Comment);
        OnPublished?.Invoke(record);

        return Task.FromResult(record);
    }

    public Task<CloudflareRecord> UpdateAddressRecordAsync(string token, string zoneId, string recordId, string name, IPAddress address, CancellationToken cancellationToken)
    {
        Calls.Add("Update");
        Require(token);
        RequireEdit();

        var index = Records.FindIndex(record => record.Id == recordId);
        var record = Records[index] with { Type = "A", Content = address.ToString(), Proxied = false, Comment = HomeRecord.Comment };

        Records[index] = record;
        OnPublished?.Invoke(record);

        return Task.FromResult(record);
    }

    private void Require(string token)
    {
        if (!ValidTokens.Contains(token))
        {
            throw new CloudflareApiException("Cloudflare does not accept this token.", CloudflareFailure.InvalidToken);
        }
    }

    private void RequireEdit()
    {
        if (!MayEditRecords)
        {
            throw new CloudflareApiException("The token cannot manage DNS records of this domain.", CloudflareFailure.NotPermitted);
        }
    }
}
