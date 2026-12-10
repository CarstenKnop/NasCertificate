using System.Globalization;
using System.Text.RegularExpressions;
using NasCertificate.Core.Nas;
using NasCertificate.Core.Security;

namespace NasCertificate.Core.Tests.Fakes;

/// <summary>Which of the wizard's scripts the NAS was handed.</summary>
public enum ScriptKind
{
    Inspect,
    Install,
    Issue,
    SaveToken,
    Deploy,
    ForceRenewal,
    CreateTask,
    SwitchSshOff,
    RunRenewalNow,
    ReadLastRun,
    RemoveTemporaryAdministrator
}

/// <summary>
/// The NAS as the root shell sees it: a handful of facts, and a reaction to each of the
/// wizard's scripts that changes those facts the way the real commands would. It is also
/// the factory the wizard opens its shell with.
/// </summary>
public sealed partial class FakeNas : INasShellFactory
{
    public const string HostKey = "SHA256:made-up-host-key-of-the-nas";

    private const string LetsEncryptIssuer = "C = US, O = Let's Encrypt, CN = R12";

    private int _certificates;

    // ----- the SSH service -----------------------------------------------------------

    /// <summary>Whether the SSH service answers; wired to DSM's switch by the test world.</summary>
    public Func<bool> SshIsOn { get; set; } = () => true;

    public string PresentedHostKey { get; set; } = HostKey;

    public Queue<Exception> ConnectFailures { get; } = new();

    public List<ShellLogin> Logins { get; } = [];

    public List<FakeShell> Shells { get; } = [];

    /// <summary>Every script that was run, in order.</summary>
    public List<(ScriptKind Kind, string Text)> Scripts { get; } = [];

    // ----- the facts an inspection reports -------------------------------------------

    public bool IsRoot { get; set; } = true;

    /// <summary>The inspection is cut short before its last line.</summary>
    public bool InspectionIsCutShort { get; set; }

    public List<string> Tools { get; } = ["curl", "openssl", "tar", "synouser", "synogroup", "synosetkeyvalue", "synogetkeyvalue"];

    public int HttpLocal { get; set; } = 200;

    public int HttpsNamed { get; set; }

    public int LetsEncrypt { get; set; } = 200;

    public int Cloudflare { get; set; } = 400;

    public int GitHub { get; set; } = 200;

    public bool LeftoverTemporaryAdministrator { get; set; }

    public bool TemporaryAdministratorCanBeRemoved { get; set; } = true;

    public string? AcmeVersion { get; set; }

    public bool Configured { get; set; }

    public string ConfiguredServer { get; set; } = string.Empty;

    public string DeployHook { get; set; } = string.Empty;

    public DeployTarget? ConfiguredTarget { get; set; }

    public bool UsesTemporaryAdministrator { get; set; }

    public DateTimeOffset? NextRenewal { get; set; }

    public string ConfiguredZone { get; set; } = string.Empty;

    public string TokenPrint { get; set; } = string.Empty;

    public string CertificateSha { get; set; } = string.Empty;

    public DateTimeOffset? CertificateEnd { get; set; }

    public string CertificateIssuer { get; set; } = string.Empty;

    public bool CertificateValid { get; set; }

    /// <summary>The record the renewal task keeps, one line per run.</summary>
    public List<string> Runs { get; } = [];

    /// <summary>What the certificate client printed during its last run.</summary>
    public List<string> LastRunOutput { get; } = ["[Thu Dec 10 03:17:02 UTC 2026] Skipped, Next renewal time is: 2027-02-08T11:42:07Z"];

    // ----- how the commands end ------------------------------------------------------

    public string? InstallFailsAt { get; set; }

    public string InstalledVersion { get; set; } = AcmeSh.Version;

    public int IssueExit { get; set; }

    public List<string> IssueSays { get; } = [];

    /// <summary>The client reports success and leaves nothing behind.</summary>
    public bool IssueLeavesNothing { get; set; }

    public int DeployExit { get; set; }

    public List<string> DeploySays { get; } = [];

    public int RenewExit { get; set; }

    public bool RenewKeepsTheCertificate { get; set; }

    public int CronExit { get; set; }

    public bool CommandLineApiWorks { get; set; } = true;

    /// <summary>Answers a script itself when it returns something.</summary>
    public Func<ScriptKind, string, ShellResult?>? Override { get; set; }

    public DateTimeOffset Now { get; set; } = FakeTimeline.Start;

    // ----- what the rest of the world is told ----------------------------------------

    public Action? OnDeployed { get; set; }

    public Action<string, string>? OnTaskCreated { get; set; }

    public Action? OnSshOffScheduled { get; set; }

    public IEnumerable<ScriptKind> Kinds => Scripts.Select(script => script.Kind);

    public int Count(ScriptKind kind) => Scripts.Count(script => script.Kind == kind);

    public string Last(ScriptKind kind) => Scripts.Last(script => script.Kind == kind).Text;

    /// <summary>Puts the certificate client there, as step 4 leaves it.</summary>
    public FakeNas WithClient()
    {
        AcmeVersion = AcmeSh.Version;
        return this;
    }

    /// <summary>Puts a certificate there, as step 5 leaves it.</summary>
    public FakeNas WithCertificate(string token)
    {
        WithClient();
        Configured = true;
        ConfiguredServer = AcmeSh.LetsEncryptDirectory;
        ConfiguredZone = Home.ZoneId;
        TokenPrint = Redactor.Fingerprint(token)[1..];
        NewCertificate();
        return this;
    }

    /// <summary>Records a run of the renewal check, the way the task's script does.</summary>
    public void RecordRun(int exit)
    {
        Now = Now.AddSeconds(1);
        Runs.Add(Now.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture) + " exit=" + exit.ToString(CultureInfo.InvariantCulture));
    }

    public Task<INasShell> ConnectAsync(ShellLogin login, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Logins.Add(login);

        if (ConnectFailures.TryDequeue(out var failure))
        {
            throw failure;
        }

        if (!SshIsOn())
        {
            throw new NasShellException(ShellFailure.Unreachable, "No SSH service answered at the NAS.");
        }

        if (login.ExpectedHostKey is { } expected && expected != PresentedHostKey)
        {
            throw new NasShellException(ShellFailure.HostKeyChanged, "The NAS identifies itself with another key than last time.");
        }

        var shell = new FakeShell(this);
        Shells.Add(shell);

        return Task.FromResult<INasShell>(shell);
    }

    internal ShellResult Run(string script)
    {
        var kind = Recognise(script);
        Scripts.Add((kind, script));

        if (Override?.Invoke(kind, script) is { } answer)
        {
            return answer;
        }

        if (!IsRoot)
        {
            return new ShellResult(90, ["@@not_root=1", "@@done"]);
        }

        var lines = new List<string>();
        var exit = 0;

        switch (kind)
        {
            case ScriptKind.Inspect:
                Inspect(lines);

                if (InspectionIsCutShort)
                {
                    return new ShellResult(-1, lines);
                }

                break;

            case ScriptKind.Install:
                exit = Install(lines);
                break;

            case ScriptKind.Issue:
                exit = Issue(script, lines);
                break;

            case ScriptKind.SaveToken:
                TokenPrint = Redactor.Fingerprint(Assigned(script, "CF_Token"))[1..];
                ConfiguredZone = Assigned(script, "CF_Zone_ID");
                lines.Add("@@token_saved=1");
                break;

            case ScriptKind.Deploy:
                exit = Deploy(script, lines);
                break;

            case ScriptKind.ForceRenewal:
                exit = Renew(lines);
                break;

            case ScriptKind.CreateTask:
                if (CommandLineApiWorks)
                {
                    OnTaskCreated?.Invoke(Heredoc(script, 0), Heredoc(script, 1));
                    lines.Add("@@api_ok=1");
                }
                else
                {
                    lines.Add("@@api_error=105");
                }

                break;

            case ScriptKind.SwitchSshOff:
                OnSshOffScheduled?.Invoke();
                lines.Add("@@scheduled=1");
                break;

            case ScriptKind.RunRenewalNow:
                RecordRun(CronExit);
                lines.Add("@@acme_rc=" + CronExit.ToString(CultureInfo.InvariantCulture));
                lines.AddRange(LastRunOutput);
                exit = CronExit;
                break;

            case ScriptKind.ReadLastRun:
                if (Runs.Count > 0)
                {
                    lines.Add("@@last_run=" + Runs[^1]);
                }

                lines.AddRange(LastRunOutput);
                break;

            case ScriptKind.RemoveTemporaryAdministrator:
                if (LeftoverTemporaryAdministrator && TemporaryAdministratorCanBeRemoved)
                {
                    LeftoverTemporaryAdministrator = false;
                    lines.Add("@@removed_temp_admin=1");
                }

                break;
        }

        lines.Add("@@done");

        return new ShellResult(exit, lines);
    }

    private static ScriptKind Recognise(string script)
    {
        bool Has(string text) => script.Contains(text, StringComparison.Ordinal);

        return Has("--install --nocron") ? ScriptKind.Install
            : Has("--issue --server") ? ScriptKind.Issue
            : Has("@@token_saved") ? ScriptKind.SaveToken
            : Has("--deploy-hook synology_dsm") ? ScriptKind.Deploy
            : Has("--renew -d") ? ScriptKind.ForceRenewal
            : Has("method=create") ? ScriptKind.CreateTask
            : Has("enable_ssh=false") ? ScriptKind.SwitchSshOff
            : Has("@@dsm_version") ? ScriptKind.Inspect
            : Has("--cron --home") ? ScriptKind.RunRenewalNow
            : Has("tail -n 12") ? ScriptKind.ReadLastRun
            : Has("synouser --del") ? ScriptKind.RemoveTemporaryAdministrator
            : throw new InvalidOperationException("The fake NAS does not know this script.");
    }

    private void Inspect(List<string> lines)
    {
        static string Status(int status) => status == 0 ? "000" : status.ToString(CultureInfo.InvariantCulture);

        lines.Add("@@dsm_version=7.2.2");
        lines.Add("@@dsm_build=72806");
        lines.AddRange(Tools.Select(tool => "@@tool=" + tool));
        lines.Add("@@http_port=5000");
        lines.Add("@@https_port=5001");
        lines.Add("@@http_local=" + Status(HttpLocal));
        lines.Add("@@https_named=" + Status(HttpsNamed));
        lines.Add("@@letsencrypt=" + Status(LetsEncrypt));
        lines.Add("@@cloudflare=" + Status(Cloudflare));
        lines.Add("@@github=" + Status(GitHub));

        if (LeftoverTemporaryAdministrator)
        {
            lines.Add("@@leftover_temp_admin=1");
        }

        if (AcmeVersion is not null)
        {
            lines.Add("@@acme_version=" + AcmeVersion);
        }

        if (Configured)
        {
            lines.Add("@@conf=1");
            lines.Add("@@conf_server=" + ConfiguredServer);
            lines.Add("@@conf_deploy_hook=" + DeployHook);
            lines.Add("@@conf_syno_scheme=" + (ConfiguredTarget?.Scheme ?? string.Empty));
            lines.Add("@@conf_syno_hostname=" + (ConfiguredTarget?.Host ?? string.Empty));
            lines.Add("@@conf_syno_port=" + (ConfiguredTarget?.Port.ToString(CultureInfo.InvariantCulture) ?? string.Empty));
            lines.Add("@@conf_syno_temp_admin=" + (UsesTemporaryAdministrator ? "1" : string.Empty));
            lines.Add("@@conf_next_renew=" + (NextRenewal?.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture) ?? string.Empty));
            lines.Add("@@conf_zone=" + ConfiguredZone);

            if (TokenPrint.Length > 0)
            {
                lines.Add("@@conf_token_print=" + TokenPrint);
            }
        }

        if (CertificateSha.Length > 0)
        {
            lines.Add("@@cert_sha256=" + CertificateSha);
            lines.Add("@@cert_end=" + CertificateEnd?.ToString("MMM d HH:mm:ss yyyy 'GMT'", CultureInfo.InvariantCulture));
            lines.Add("@@cert_issuer=" + CertificateIssuer);

            if (CertificateValid)
            {
                lines.Add("@@cert_valid=1");
            }
        }

        if (Runs.Count > 0)
        {
            lines.Add("@@last_run=" + Runs[^1]);
        }
    }

    private int Install(List<string> lines)
    {
        lines.Add("Downloading acme.sh " + AcmeSh.Version + " from GitHub ...");

        if (InstallFailsAt is not null)
        {
            lines.Add("The download failed.");
            lines.Add("@@stage=" + InstallFailsAt);
            return 21;
        }

        AcmeVersion = InstalledVersion;

        lines.Add("Installing into " + AcmeSh.Home + " ...");
        lines.Add("[Thu Dec 10 20:32:09 UTC 2026] Installed to " + AcmeSh.Home + "/acme.sh");
        lines.Add("@@acme_rc=0");
        lines.Add("@@acme_version=" + InstalledVersion);

        return 0;
    }

    private int Issue(string script, List<string> lines)
    {
        lines.Add("[Thu Dec 10 20:32:11 UTC 2026] Using CA: " + AcmeSh.LetsEncryptDirectory);
        lines.AddRange(IssueSays);

        if (IssueExit == 0 && !IssueLeavesNothing)
        {
            Configured = true;
            ConfiguredServer = AcmeSh.LetsEncryptDirectory;
            ConfiguredZone = Assigned(script, "CF_Zone_ID");
            TokenPrint = Redactor.Fingerprint(Assigned(script, "CF_Token"))[1..];
            NewCertificate();

            lines.Add("[Thu Dec 10 20:33:40 UTC 2026] Cert success.");
            lines.Add("-----BEGIN CERTIFICATE-----");
            lines.Add(new string('M', 64));
            lines.Add("-----END CERTIFICATE-----");
        }

        lines.Add("@@acme_rc=" + IssueExit.ToString(CultureInfo.InvariantCulture));

        return IssueExit;
    }

    private int Deploy(string script, List<string> lines)
    {
        lines.AddRange(DeploySays);

        if (DeployExit == 0)
        {
            DeployHook = "synology_dsm";
            UsesTemporaryAdministrator = true;
            ConfiguredTarget = new DeployTarget(
                Assigned(script, "SYNO_SCHEME"),
                Assigned(script, "SYNO_HOSTNAME"),
                int.Parse(Assigned(script, "SYNO_PORT"), CultureInfo.InvariantCulture));

            OnDeployed?.Invoke();
            lines.Add("[Thu Dec 10 20:34:02 UTC 2026] Success");
        }

        lines.Add("@@acme_rc=" + DeployExit.ToString(CultureInfo.InvariantCulture));

        return DeployExit;
    }

    private int Renew(List<string> lines)
    {
        if (RenewExit == 0)
        {
            if (!RenewKeepsTheCertificate)
            {
                NewCertificate();
                OnDeployed?.Invoke();
            }

            lines.Add("[Thu Dec 10 20:36:15 UTC 2026] Cert success.");
        }
        else
        {
            lines.Add("[Thu Dec 10 20:36:15 UTC 2026] Error renewing.");
        }

        lines.Add("@@acme_rc=" + RenewExit.ToString(CultureInfo.InvariantCulture));

        return RenewExit;
    }

    private void NewCertificate()
    {
        _certificates++;

        CertificateSha = new string((char)('A' + (_certificates % 6)), 64);
        CertificateEnd = new DateTimeOffset(2027, 3, 10, 12, 0, 0, TimeSpan.Zero).AddDays(_certificates);
        CertificateIssuer = LetsEncryptIssuer;
        CertificateValid = true;
        NextRenewal = CertificateEnd.Value.AddDays(-30);
    }

    private static string Assigned(string script, string variable) =>
        Regex.Match(script, "^" + Regex.Escape(variable) + "='([^']*)'$", RegexOptions.Multiline) is { Success: true } match
            ? match.Groups[1].Value
            : throw new InvalidOperationException("The script does not set " + variable + ".");

    private static string Heredoc(string script, int index) => HeredocBody().Matches(script)[index].Groups[1].Value;

    [GeneratedRegex(@"<<'NAS_CERTIFICATE_END'\n(.*)\nNAS_CERTIFICATE_END")]
    private static partial Regex HeredocBody();
}

/// <summary>The shell the fake NAS hands out. Like the real one it passes on what a script says in words, not its answers.</summary>
public sealed class FakeShell(FakeNas nas) : INasShell
{
    public string HostKeyFingerprint => nas.PresentedHostKey;

    public bool IsConnected { get; private set; } = true;

    /// <summary>When set, every script fails with this - a connection that drops.</summary>
    public NasShellException? Failure { get; set; }

    public List<TimeSpan> Timeouts { get; } = [];

    public void Drop() => IsConnected = false;

    public Task<ShellResult> RunAsRootAsync(string script, Action<string>? onLine, TimeSpan timeout, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!IsConnected)
        {
            throw new NasShellException(ShellFailure.Interrupted, "The SSH connection to the NAS was interrupted.");
        }

        if (Failure is not null)
        {
            throw Failure;
        }

        Timeouts.Add(timeout);

        var result = nas.Run(script);

        foreach (var line in result.Lines.Where(line => !ShellResult.IsAnswer(line)))
        {
            onLine?.Invoke(line);
        }

        return Task.FromResult(result);
    }

    public ValueTask DisposeAsync()
    {
        IsConnected = false;
        return ValueTask.CompletedTask;
    }
}
