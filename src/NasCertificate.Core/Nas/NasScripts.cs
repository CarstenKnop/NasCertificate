using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace NasCertificate.Core.Nas;

/// <summary>The fixed facts about the certificate client that is installed on the NAS.</summary>
public static class AcmeSh
{
    /// <summary>The release that is installed. Pinned: the wizard never installs "whatever is newest today".</summary>
    public const string Version = "3.1.7";

    /// <summary>An installation older than this is replaced: it lacks the temporary-administrator deployment.</summary>
    public const string MinimumVersion = "3.1.4";

    /// <summary>Where it lives. The folder is owned by root and closed to everybody else.</summary>
    public const string Home = "/usr/local/share/.acme.sh";

    public const string DownloadUrl = "https://github.com/acmesh-official/acme.sh/archive/refs/tags/" + Version + ".tar.gz";

    public const string ProjectUrl = "https://github.com/acmesh-official/acme.sh";

    /// <summary>The account the deploy hook creates for one login and deletes again.</summary>
    public const string TemporaryAdministrator = "sc-acmesh-tmp";

    /// <summary>RSA 2048: accepted by every DSM version and every client that may talk to the NAS.</summary>
    public const string KeyLength = "2048";

    public const string LetsEncryptDirectory = "https://acme-v02.api.letsencrypt.org/directory";

    public const string LastRunLog = Home + "/nas-certificate-last-run.log";

    public const string RunsLog = Home + "/nas-certificate-runs.log";

    /// <summary>The certificate's description in DSM; also how the deploy hook finds it again at every renewal.</summary>
    public static string CertificateDescription(string name) => "NAS Certificate - " + name;

    /// <summary>True when <paramref name="installed"/> is at least <paramref name="required"/>.</summary>
    public static bool IsAtLeast(string? installed, string required) =>
        System.Version.TryParse(installed, out var have) &&
        System.Version.TryParse(required, out var need) &&
        have >= need;
}

/// <summary>How the deploy hook reaches DSM on the NAS itself.</summary>
/// <param name="Scheme"><c>http</c> or <c>https</c>.</param>
/// <param name="Host"><c>localhost</c>, or the home name when DSM insists on HTTPS.</param>
/// <param name="Port">DSM's port for that scheme.</param>
public sealed record DeployTarget(string Scheme, string Host, int Port)
{
    /// <summary>
    /// True when the hook talks to DSM under the home name. The certificate then matches the
    /// name, so later renewals pass the certificate check; only the very first deployment,
    /// which still meets the old certificate, has to skip it.
    /// </summary>
    public bool UsesHomeName => Scheme == "https";

    public string Display => Scheme + "://" + Host + ":" + Port.ToString(CultureInfo.InvariantCulture);
}

/// <summary>
/// The shell scripts the wizard runs on the NAS as root. They are text, built here and
/// handed to a shell over the encrypted connection; nothing is copied to the NAS as a file.
/// <para>
/// Every script starts with the same preamble and ends by printing <c>@@done</c>. What a
/// script wants the wizard to know it prints as <c>@@key=value</c>. Values that go into a
/// script are checked against a strict pattern first - a host name, a token, a number -
/// because they end up between single quotes in a root shell.
/// </para>
/// </summary>
public static partial class NasScripts
{
    private const string Preamble =
        """
        PATH=/sbin:/bin:/usr/sbin:/usr/bin:/usr/syno/sbin:/usr/syno/bin:/usr/local/sbin:/usr/local/bin
        export PATH
        HOME=/root
        export HOME
        unset SUDO_COMMAND SUDO_USER SUDO_UID SUDO_GID
        umask 077
        H='{HOME}'
        D='{NAME}'
        echo '@@begin'
        if [ "$(id -u)" != "0" ]; then
          echo '@@not_root=1'
          echo '@@done'
          exit 90
        fi

        """;

    /// <summary>Looks at everything and changes nothing.</summary>
    public static string Inspect(string name) => Build(
        name,
        """
        if [ -r /etc.defaults/VERSION ]; then . /etc.defaults/VERSION; fi
        echo "@@dsm_version=${productversion:-}"
        echo "@@dsm_build=${buildnumber:-}"
        for t in curl openssl tar synouser synogroup synosetkeyvalue synogetkeyvalue; do
          if command -v "$t" >/dev/null 2>&1; then echo "@@tool=$t"; fi
        done
        HP=$(synogetkeyvalue /etc/synoinfo.conf admin_port 2>/dev/null)
        SP=$(synogetkeyvalue /etc/synoinfo.conf secure_admin_port 2>/dev/null)
        HP=${HP:-5000}
        SP=${SP:-5001}
        echo "@@http_port=$HP"
        echo "@@https_port=$SP"
        Q='webapi/query.cgi?api=SYNO.API.Info&version=1&method=query&query=SYNO.API.Auth'
        echo "@@http_local=$(curl -s -o /dev/null -m 10 -w '%{http_code}' "http://localhost:$HP/$Q" 2>/dev/null)"
        echo "@@https_named=$(curl -sk -o /dev/null -m 10 -w '%{http_code}' "https://$D:$SP/$Q" 2>/dev/null)"
        echo "@@letsencrypt=$(curl -s -o /dev/null -m 20 -w '%{http_code}' '{DIRECTORY}' 2>/dev/null)"
        echo "@@cloudflare=$(curl -s -o /dev/null -m 20 -w '%{http_code}' 'https://api.cloudflare.com/client/v4/' 2>/dev/null)"
        echo "@@github=$(curl -s -o /dev/null -m 20 -w '%{http_code}' -I '{PROJECT}' 2>/dev/null)"
        if synouser --get '{TEMPADMIN}' >/dev/null 2>&1; then echo '@@leftover_temp_admin=1'; fi
        if [ -x "$H/acme.sh" ]; then
          echo "@@acme_version=$("$H/acme.sh" --version 2>/dev/null | sed -n 's/^v\([0-9][0-9.]*\).*/\1/p' | head -n 1)"
        fi
        C="$H/$D/$D.conf"
        CER="$H/$D/$D.cer"
        conf_value() { sed -n "s/^$1='\(.*\)'\$/\1/p" "$C" | head -n 1; }
        if [ -f "$C" ]; then
          echo '@@conf=1'
          echo "@@conf_server=$(conf_value Le_API)"
          echo "@@conf_deploy_hook=$(conf_value Le_DeployHook)"
          echo "@@conf_syno_scheme=$(conf_value SAVED_SYNO_SCHEME)"
          echo "@@conf_syno_hostname=$(conf_value SAVED_SYNO_HOSTNAME)"
          echo "@@conf_syno_port=$(conf_value SAVED_SYNO_PORT)"
          echo "@@conf_syno_temp_admin=$(conf_value SAVED_SYNO_USE_TEMP_ADMIN)"
          echo "@@conf_next_renew=$(conf_value Le_NextRenewTime)"
          echo "@@conf_zone=$(conf_value CF_Zone_ID)"
          T=$(conf_value CF_Token)
          if [ -n "$T" ]; then echo "@@conf_token_print=$(printf '%s' "$T" | sha256sum | cut -c1-8)"; fi
          T=
        fi
        if [ -f "$CER" ]; then
          echo "@@cert_sha256=$(openssl x509 -in "$CER" -noout -fingerprint -sha256 2>/dev/null | sed 's/^.*=//; s/://g')"
          echo "@@cert_end=$(openssl x509 -in "$CER" -noout -enddate 2>/dev/null | sed 's/^.*=//')"
          echo "@@cert_issuer=$(openssl x509 -in "$CER" -noout -issuer 2>/dev/null | sed 's/^issuer= *//')"
          if openssl x509 -in "$CER" -noout -checkend 0 >/dev/null 2>&1; then echo '@@cert_valid=1'; fi
        fi
        if [ -f '{RUNS}' ]; then echo "@@last_run=$(tail -n 1 '{RUNS}')"; fi

        """);

    /// <summary>Downloads the pinned release and installs it into its own folder, without a cron entry and without touching root's profile.</summary>
    public static string Install(string name) => Build(
        name,
        """
        W=$(mktemp -d /tmp/nas-certificate.XXXXXX) || { echo 'Could not create a temporary folder.'; echo '@@done'; exit 20; }
        trap 'rm -rf "$W"' EXIT
        cd "$W" || exit 20
        echo 'Downloading acme.sh {VERSION} from GitHub ...'
        if ! curl -fsSL -m 180 -o acme.tar.gz '{DOWNLOAD}'; then
          echo 'The download failed.'
          echo '@@stage=download'
          echo '@@done'
          exit 21
        fi
        if ! tar -xzf acme.tar.gz; then
          echo 'The downloaded archive could not be unpacked.'
          echo '@@stage=unpack'
          echo '@@done'
          exit 22
        fi
        cd 'acme.sh-{VERSION}' || exit 22
        echo 'Installing into {HOME} ...'
        # Handed to the shell, not started directly: DSM does not allow programs to be started from /tmp.
        /bin/sh ./acme.sh --install --nocron --noprofile --home "$H" --no-color
        rc=$?
        echo "@@acme_rc=$rc"
        if [ "$rc" = "0" ] && [ -x "$H/acme.sh" ]; then
          chmod 700 "$H"
          echo "@@acme_version=$("$H/acme.sh" --version 2>/dev/null | sed -n 's/^v\([0-9][0-9.]*\).*/\1/p' | head -n 1)"
        fi

        """);

    /// <summary>
    /// Asks Let's Encrypt for the certificate, proving the name through a TXT record that
    /// the client creates at Cloudflare and removes again.
    /// </summary>
    /// <param name="name">The home name.</param>
    /// <param name="token">The Cloudflare API token. It stays on the NAS, in a file only root can read.</param>
    /// <param name="zoneId">The Cloudflare zone, so the token needs nothing beyond DNS edit.</param>
    /// <param name="force">Issue again although a valid certificate exists.</param>
    public static string Issue(string name, string token, string zoneId, bool force) => Build(
        name,
        """
        CF_Token='{TOKEN}'
        CF_Zone_ID='{ZONE}'
        export CF_Token CF_Zone_ID
        "$H/acme.sh" --issue --server letsencrypt --dns dns_cf -d "$D" --keylength {KEYLENGTH} --home "$H" --log "$H/acme.sh.log" --no-color{FORCE}
        rc=$?
        CF_Token=
        echo "@@acme_rc=$rc"

        """,
        ("TOKEN", RequireToken(token)),
        ("ZONE", RequireZoneId(zoneId)),
        ("FORCE", force ? " --force" : string.Empty));

    /// <summary>Replaces the token the client keeps for renewals, without asking for a new certificate.</summary>
    public static string SaveToken(string name, string token, string zoneId) => Build(
        name,
        """
        CF_Token='{TOKEN}'
        CF_Zone_ID='{ZONE}'
        C="$H/$D/$D.conf"
        N="$C.new"
        if [ -f "$C" ]; then
          {
            while IFS= read -r line || [ -n "$line" ]; do
              case "$line" in
                CF_Token=*|CF_Zone_ID=*) ;;
                *) printf '%s\n' "$line" ;;
              esac
            done < "$C"
            printf "CF_Token='%s'\n" "$CF_Token"
            printf "CF_Zone_ID='%s'\n" "$CF_Zone_ID"
          } > "$N" && chmod 600 "$N" && mv "$N" "$C" && echo '@@token_saved=1'
        fi
        CF_Token=

        """,
        ("TOKEN", RequireToken(token)),
        ("ZONE", RequireZoneId(zoneId)));

    /// <summary>
    /// Hands the certificate to DSM through the client's own Synology hook. The hook creates
    /// an administrator for one login and deletes it again, so no DSM password is stored.
    /// </summary>
    /// <param name="name">The home name.</param>
    /// <param name="target">How the hook reaches DSM on the NAS itself.</param>
    /// <param name="skipCertificateCheck">
    /// For this run only: accept whatever certificate DSM presents. Needed once, when DSM
    /// insists on HTTPS and still has its old certificate.
    /// </param>
    public static string Deploy(string name, DeployTarget target, bool skipCertificateCheck) => Build(
        name,
        """
        SYNO_USE_TEMP_ADMIN=1
        SYNO_SCHEME='{SCHEME}'
        SYNO_HOSTNAME='{TARGETHOST}'
        SYNO_PORT='{PORT}'
        SYNO_CERTIFICATE='{DESCRIPTION}'
        SYNO_CREATE=1
        export SYNO_USE_TEMP_ADMIN SYNO_SCHEME SYNO_HOSTNAME SYNO_PORT SYNO_CERTIFICATE SYNO_CREATE{LOCALNAME}
        "$H/acme.sh" --deploy -d "$D" --deploy-hook synology_dsm --home "$H" --log "$H/acme.sh.log" --no-color{INSECURE}
        rc=$?
        echo "@@acme_rc=$rc"
        if synouser --get '{TEMPADMIN}' >/dev/null 2>&1; then
          synouser --del '{TEMPADMIN}' >/dev/null 2>&1
          echo '@@removed_temp_admin=1'
        fi

        """,
        ("SCHEME", target.Scheme is "http" or "https" ? target.Scheme : throw new ArgumentException("Unknown scheme.", nameof(target))),
        ("TARGETHOST", target.Host == "localhost" ? target.Host : RequireName(target.Host)),
        ("PORT", RequirePort(target.Port)),
        ("DESCRIPTION", AcmeSh.CertificateDescription(RequireName(name))),
        ("LOCALNAME", target.UsesHomeName ? "\nSYNO_LOCAL_HOSTNAME=1\nexport SYNO_LOCAL_HOSTNAME" : string.Empty),
        ("INSECURE", skipCertificateCheck ? " --insecure" : string.Empty));

    /// <summary>A real renewal, now: a new certificate from Let's Encrypt, deployed the way the scheduled task will do it.</summary>
    public static string ForceRenewal(string name) => Build(
        name,
        """
        "$H/acme.sh" --renew -d "$D" --force --home "$H" --log "$H/acme.sh.log" --no-color
        rc=$?
        echo "@@acme_rc=$rc"
        if synouser --get '{TEMPADMIN}' >/dev/null 2>&1; then
          synouser --del '{TEMPADMIN}' >/dev/null 2>&1
          echo '@@removed_temp_admin=1'
        fi

        """);

    /// <summary>Reads what the scheduled task wrote the last time it ran.</summary>
    public static string ReadLastRun(string name) => Build(
        name,
        """
        if [ -f '{RUNS}' ]; then echo "@@last_run=$(tail -n 1 '{RUNS}')"; fi
        if [ -f '{LASTRUN}' ]; then tail -n 12 '{LASTRUN}'; fi

        """);

    /// <summary>Removes an administrator account a broken-off deployment left behind.</summary>
    public static string RemoveTemporaryAdministrator(string name) => Build(
        name,
        """
        if synouser --get '{TEMPADMIN}' >/dev/null 2>&1; then
          synouser --del '{TEMPADMIN}' >/dev/null 2>&1 && echo '@@removed_temp_admin=1'
        fi

        """);

    /// <summary>
    /// Runs the daily check right now, the same way the scheduled task does, and leaves the
    /// same record. Used when DSM will not start the task on request.
    /// </summary>
    public static string RunRenewalNow(string name) => Build(
        name,
        """
        "$H/acme.sh" --cron --home "$H" > '{LASTRUN}' 2>&1
        rc=$?
        echo "$(date -u '+%Y-%m-%dT%H:%M:%SZ') exit=$rc" >> '{RUNS}'
        echo "@@acme_rc=$rc"
        tail -n 12 '{LASTRUN}'

        """);

    /// <summary>
    /// Switches SSH off through DSM's own command-line door to its API - a few seconds from
    /// now, because switching it off ends the very connection this script arrives on.
    /// </summary>
    public static string SwitchSshOffShortly(string name) => Build(
        name,
        """
        if command -v synowebapi >/dev/null 2>&1; then
          ( trap '' HUP; sleep 3; synowebapi --exec api=SYNO.Core.Terminal method=set version=3 enable_ssh=false ) >/dev/null 2>&1 &
          echo '@@scheduled=1'
        fi

        """);

    /// <summary>Creates the scheduled task through DSM's own command-line door to its API.</summary>
    /// <param name="name">The home name.</param>
    /// <param name="taskName">The task's name in the Task Scheduler.</param>
    /// <param name="scheduleJson">The schedule, as one line of JSON.</param>
    /// <param name="extraJson">The script and notification settings, as one line of JSON.</param>
    public static string CreateTask(string name, string taskName, string scheduleJson, string extraJson) => Build(
        name,
        """
        SCHEDULE=$(cat <<'NAS_CERTIFICATE_END'
        {SCHEDULE}
        NAS_CERTIFICATE_END
        )
        EXTRA=$(cat <<'NAS_CERTIFICATE_END'
        {EXTRA}
        NAS_CERTIFICATE_END
        )
        R=$(synowebapi --exec api=SYNO.Core.TaskScheduler.Root method=create version=4 name='"{TASKNAME}"' owner='"root"' real_owner='"root"' enable=true type='"script"' schedule="$SCHEDULE" extra="$EXTRA" 2>&1)
        case "$R" in
          *'"success" : true'*|*'"success":true'*) echo '@@api_ok=1' ;;
          *) echo "@@api_error=$(printf '%s' "$R" | tr -d '\n' | sed -n 's/.*"code" *: *\([0-9][0-9]*\).*/\1/p')" ;;
        esac

        """,
        ("SCHEDULE", RequireOneLine(scheduleJson)),
        ("EXTRA", RequireOneLine(extraJson)),
        ("TASKNAME", SafeTaskName().IsMatch(taskName) ? taskName : throw new ArgumentException("Not a task name.", nameof(taskName))));

    /// <summary>
    /// The script of the scheduled task, exactly as it is stored in DSM. It runs the client's
    /// own daily check and keeps a short record of each run that the wizard can read back.
    /// </summary>
    public static string RenewalTask =>
        """
        #!/bin/sh
        # NAS Certificate: renews the Let's Encrypt certificate of this NAS when it is due.
        # Created by the NAS Certificate wizard. The check runs daily; most days it has nothing to do.
        H='{HOME}'
        "$H/acme.sh" --cron --home "$H" > '{LASTRUN}' 2>&1
        rc=$?
        echo "$(date -u '+%Y-%m-%dT%H:%M:%SZ') exit=$rc" >> '{RUNS}'
        tail -n 60 '{RUNS}' > '{RUNS}.tmp' && mv '{RUNS}.tmp' '{RUNS}'
        exit $rc

        """
        .Replace("{HOME}", AcmeSh.Home, StringComparison.Ordinal)
        .Replace("{LASTRUN}", AcmeSh.LastRunLog, StringComparison.Ordinal)
        .Replace("{RUNS}", AcmeSh.RunsLog, StringComparison.Ordinal)
        .ReplaceLineEndings("\n");

    /// <summary>Two task scripts are the same when they differ only in line endings and outer blank space.</summary>
    public static bool SameScript(string? left, string? right) =>
        string.Equals(Normalise(left), Normalise(right), StringComparison.Ordinal);

    private static string Normalise(string? script) =>
        (script ?? string.Empty).ReplaceLineEndings("\n").Trim();

    private static string Build(string name, string body, params (string Key, string Value)[] values)
    {
        var text = new StringBuilder(Preamble).Append(body).Append("echo '@@done'\n");

        foreach (var (key, value) in values)
        {
            text.Replace("{" + key + "}", value);
        }

        text.Replace("{NAME}", RequireName(name));
        text.Replace("{HOME}", AcmeSh.Home);
        text.Replace("{VERSION}", AcmeSh.Version);
        text.Replace("{DOWNLOAD}", AcmeSh.DownloadUrl);
        text.Replace("{PROJECT}", AcmeSh.ProjectUrl);
        text.Replace("{DIRECTORY}", AcmeSh.LetsEncryptDirectory);
        text.Replace("{KEYLENGTH}", AcmeSh.KeyLength);
        text.Replace("{TEMPADMIN}", AcmeSh.TemporaryAdministrator);
        text.Replace("{LASTRUN}", AcmeSh.LastRunLog);
        text.Replace("{RUNS}", AcmeSh.RunsLog);

        return text.ToString().ReplaceLineEndings("\n");
    }

    // Everything below guards the single quotes the values are placed between.

    private static string RequireName(string name) =>
        SafeName().IsMatch(name) ? name : throw new ArgumentException("Not a host name.", nameof(name));

    private static string RequireToken(string token) =>
        SafeToken().IsMatch(token) ? token : throw new ArgumentException("Not a token.", nameof(token));

    private static string RequireZoneId(string zoneId) =>
        SafeZoneId().IsMatch(zoneId) ? zoneId : throw new ArgumentException("Not a zone id.", nameof(zoneId));

    private static string RequirePort(int port) =>
        port is > 0 and < 65536 ? port.ToString(CultureInfo.InvariantCulture) : throw new ArgumentOutOfRangeException(nameof(port));

    [GeneratedRegex(@"^[a-z0-9]([a-z0-9\-]*[a-z0-9])?(\.[a-z0-9]([a-z0-9\-]*[a-z0-9])?)+$")]
    private static partial Regex SafeName();

    [GeneratedRegex(@"^[A-Za-z0-9_\-]{30,200}$")]
    private static partial Regex SafeToken();

    private static string RequireOneLine(string json) =>
        json.Length > 0 && !json.Contains('\n', StringComparison.Ordinal) && !json.Contains('\r', StringComparison.Ordinal)
            ? json
            : throw new ArgumentException("Not one line of JSON.", nameof(json));

    [GeneratedRegex("^[0-9a-f]{32}$")]
    private static partial Regex SafeZoneId();

    [GeneratedRegex("^[A-Za-z0-9 ]{1,60}$")]
    private static partial Regex SafeTaskName();
}
