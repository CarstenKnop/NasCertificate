using NasCertificate.Core.Cloudflare;

namespace NasCertificate.Core.Tests.Fakes;

/// <summary>A resolver that knows only what a test told it; every other name does not exist.</summary>
public sealed class FakeDnsLookup : IDnsLookup
{
    public const int NameDoesNotExist = 3;

    private readonly Dictionary<(string Name, string Type), DnsAnswer> _answers = [];

    public List<(string Name, string Type)> Queries { get; } = [];

    /// <summary>When set, every query throws this.</summary>
    public Exception? Failure { get; set; }

    /// <summary>When set, queries of this record type throw; the others still answer.</summary>
    public (string Type, Exception Exception)? FailureForType { get; set; }

    public FakeDnsLookup With(string name, string type, params DnsRecord[] records)
    {
        _answers[(name, type)] = new DnsAnswer(0, records);
        return this;
    }

    public FakeDnsLookup WithNameServers(string zone, params string[] servers) =>
        With(zone, "NS", [.. servers.Select(server => new DnsRecord(zone, DnsAnswer.TypeNs, server))]);

    /// <summary>Makes a zone that is on Cloudflare.</summary>
    public FakeDnsLookup WithCloudflareZone(string zone) =>
        WithNameServers(zone, "ada.ns.cloudflare.com", "bob.ns.cloudflare.com");

    public FakeDnsLookup WithAddress(string name, string address) =>
        With(name, "A", new DnsRecord(name, DnsAnswer.TypeA, address));

    public Task<DnsAnswer> QueryAsync(string name, string type, CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<DnsAnswer>(cancellationToken);
        }

        Queries.Add((name, type));

        if (Failure is not null)
        {
            return Task.FromException<DnsAnswer>(Failure);
        }

        if (FailureForType is { } failing && failing.Type == type)
        {
            return Task.FromException<DnsAnswer>(failing.Exception);
        }

        return Task.FromResult(
            _answers.TryGetValue((name, type), out var answer) ? answer : new DnsAnswer(NameDoesNotExist, []));
    }
}
