using System.Globalization;
using NasCertificate.Core.Dsm;

namespace NasCertificate.Core.Nas;

/// <summary>
/// Everything the inspection script found on the NAS, as facts the steps can decide on.
/// Reading it changes nothing.
/// </summary>
public sealed record NasState
{
    private static readonly string[] RequiredTools = ["curl", "openssl", "tar", "synouser", "synogetkeyvalue"];

    /// <summary>False when the script was cut short and the facts are incomplete.</summary>
    public bool Complete { get; init; }

    public string DsmVersion { get; init; } = string.Empty;

    public IReadOnlyList<string> Tools { get; init; } = [];

    public int HttpPort { get; init; } = 5000;

    public int HttpsPort { get; init; } = 5001;

    /// <summary>HTTP status DSM gave on its unencrypted port, asked from the NAS itself. 200 means it answers there directly.</summary>
    public int HttpLocalStatus { get; init; }

    /// <summary>HTTP status DSM gave when the NAS called itself under the home name over HTTPS.</summary>
    public int HttpsNamedStatus { get; init; }

    public int LetsEncryptStatus { get; init; }

    public int CloudflareStatus { get; init; }

    public int GitHubStatus { get; init; }

    /// <summary>An administrator account from a broken-off deployment is still there.</summary>
    public bool LeftoverTemporaryAdministrator { get; init; }

    /// <summary>The installed version of the certificate client, or null.</summary>
    public string? AcmeVersion { get; init; }

    /// <summary>The client has a configuration for the home name.</summary>
    public bool HasConfiguration { get; init; }

    public string ConfiguredServer { get; init; } = string.Empty;

    public string ConfiguredDeployHook { get; init; } = string.Empty;

    public string ConfiguredScheme { get; init; } = string.Empty;

    public string ConfiguredHost { get; init; } = string.Empty;

    public int? ConfiguredPort { get; init; }

    public bool ConfiguredTemporaryAdministrator { get; init; }

    public DateTimeOffset? NextRenewal { get; init; }

    public string ConfiguredZone { get; init; } = string.Empty;

    /// <summary>First eight hex digits of the stored token's SHA-256 - enough to tell whether it is the one just typed.</summary>
    public string StoredTokenPrint { get; init; } = string.Empty;

    /// <summary>SHA-256 of the issued certificate, upper-case hex, or empty.</summary>
    public string CertificateSha256 { get; init; } = string.Empty;

    public DateTimeOffset? CertificateEnd { get; init; }

    public string CertificateIssuer { get; init; } = string.Empty;

    /// <summary>The certificate file exists and has not expired.</summary>
    public bool CertificateValid { get; init; }

    /// <summary>The last line of the renewal record, e.g. <c>2026-12-10T03:17:02Z exit=0</c>.</summary>
    public string LastRun { get; init; } = string.Empty;

    public bool AcmeInstalled => AcmeSh.IsAtLeast(AcmeVersion, AcmeSh.MinimumVersion);

    public IReadOnlyList<string> MissingTools => [.. RequiredTools.Where(tool => !Tools.Contains(tool, StringComparer.Ordinal))];

    /// <summary>curl reports 000 when no connection was made at all.</summary>
    public bool ReachesLetsEncrypt => LetsEncryptStatus is >= 200 and < 400;

    public bool ReachesCloudflare => CloudflareStatus > 0;

    public bool ReachesGitHub => GitHubStatus is >= 200 and < 400;

    public bool IsFromLetsEncrypt =>
        CertificateIssuer.Contains("Let's Encrypt", StringComparison.OrdinalIgnoreCase) &&
        ConfiguredServer.Contains("letsencrypt.org", StringComparison.OrdinalIgnoreCase);

    /// <summary>A Let's Encrypt certificate for the name is there, valid, and the client can renew it.</summary>
    public bool HasUsableCertificate =>
        HasConfiguration && CertificateValid && IsFromLetsEncrypt && CertificateSha256.Length > 0 && StoredTokenPrint.Length > 0;

    /// <summary>The client knows how to hand the certificate to DSM, without a stored password.</summary>
    public bool DeployIsConfigured =>
        ConfiguredDeployHook.Contains("synology_dsm", StringComparison.Ordinal) && ConfiguredTemporaryAdministrator;

    /// <summary>
    /// How the deploy hook should reach DSM: on the unencrypted local port when DSM answers
    /// there, otherwise over HTTPS under the home name. Null when neither works.
    /// </summary>
    public DeployTarget? ChooseDeployTarget(string homeName)
    {
        if (HttpLocalStatus == 200)
        {
            return new DeployTarget("http", "localhost", HttpPort);
        }

        return HttpsNamedStatus == 200 ? new DeployTarget("https", homeName, HttpsPort) : null;
    }

    public bool DeployTargetIs(DeployTarget target) =>
        string.Equals(ConfiguredScheme, target.Scheme, StringComparison.Ordinal) &&
        string.Equals(ConfiguredHost, target.Host, StringComparison.OrdinalIgnoreCase) &&
        ConfiguredPort == target.Port;

    public static NasState Parse(ShellResult result) => new()
    {
        Complete = result.RanToEnd,
        DsmVersion = Join(result.Value("dsm_version"), result.Value("dsm_build")),
        Tools = result.Values("tool"),
        HttpPort = result.Number("http_port") ?? 5000,
        HttpsPort = result.Number("https_port") ?? 5001,
        HttpLocalStatus = result.Number("http_local") ?? 0,
        HttpsNamedStatus = result.Number("https_named") ?? 0,
        LetsEncryptStatus = result.Number("letsencrypt") ?? 0,
        CloudflareStatus = result.Number("cloudflare") ?? 0,
        GitHubStatus = result.Number("github") ?? 0,
        LeftoverTemporaryAdministrator = result.Has("leftover_temp_admin"),
        AcmeVersion = result.Value("acme_version") is { Length: > 0 } version ? version : null,
        HasConfiguration = result.Has("conf"),
        ConfiguredServer = result.Value("conf_server") ?? string.Empty,
        ConfiguredDeployHook = result.Value("conf_deploy_hook") ?? string.Empty,
        ConfiguredScheme = result.Value("conf_syno_scheme") ?? string.Empty,
        ConfiguredHost = result.Value("conf_syno_hostname") ?? string.Empty,
        ConfiguredPort = result.Number("conf_syno_port"),
        ConfiguredTemporaryAdministrator = result.Value("conf_syno_temp_admin") == "1",
        NextRenewal = long.TryParse(result.Value("conf_next_renew"), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds) && seconds > 0
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : null,
        ConfiguredZone = result.Value("conf_zone") ?? string.Empty,
        StoredTokenPrint = result.Value("conf_token_print") ?? string.Empty,
        CertificateSha256 = (result.Value("cert_sha256") ?? string.Empty).ToUpperInvariant(),
        CertificateEnd = OpenSslDate.Parse(result.Value("cert_end")),
        CertificateIssuer = result.Value("cert_issuer") ?? string.Empty,
        CertificateValid = result.Has("cert_valid"),
        LastRun = result.Value("last_run") ?? string.Empty
    };

    private static string Join(string? version, string? build) =>
        string.IsNullOrEmpty(version) ? string.Empty : string.IsNullOrEmpty(build) ? version : version + "-" + build;
}

/// <summary>One line of the renewal record the scheduled task keeps.</summary>
/// <param name="When">When the run ended, NAS clock, UTC.</param>
/// <param name="ExitCode">What the certificate client returned; 0 means nothing failed.</param>
public sealed record RenewalRun(DateTimeOffset When, int ExitCode)
{
    public static RenewalRun? Parse(string? line)
    {
        var parts = (line ?? string.Empty).Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);

        if (parts.Length != 2 || !parts[1].StartsWith("exit=", StringComparison.Ordinal))
        {
            return null;
        }

        return DateTimeOffset.TryParse(parts[0], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var when) &&
               int.TryParse(parts[1][5..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var exit)
            ? new RenewalRun(when, exit)
            : null;
    }
}
