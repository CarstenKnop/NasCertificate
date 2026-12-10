using System.Text.RegularExpressions;
using NasCertificate.Core.Dsm;
using NasCertificate.Core.Nas;
using NasCertificate.Core.Tests.Fakes;

namespace NasCertificate.Core.Tests.Nas;

public partial class NasScriptsTests
{
    private static readonly DeployTarget Local = new("http", "localhost", 5000);
    private static readonly DeployTarget Named = new("https", Home.Name, 5001);

    public static TheoryData<string, string> EveryScript => new()
    {
        { "Inspect", NasScripts.Inspect(Home.Name) },
        { "Install", NasScripts.Install(Home.Name) },
        { "Issue", NasScripts.Issue(Home.Name, TestSecrets.ApiToken, Home.ZoneId, force: false) },
        { "SaveToken", NasScripts.SaveToken(Home.Name, TestSecrets.ApiToken, Home.ZoneId) },
        { "Deploy", NasScripts.Deploy(Home.Name, Local, skipCertificateCheck: false) },
        { "DeployNamed", NasScripts.Deploy(Home.Name, Named, skipCertificateCheck: true) },
        { "ForceRenewal", NasScripts.ForceRenewal(Home.Name) },
        { "ReadLastRun", NasScripts.ReadLastRun(Home.Name) },
        { "RemoveTemporaryAdministrator", NasScripts.RemoveTemporaryAdministrator(Home.Name) },
        { "RunRenewalNow", NasScripts.RunRenewalNow(Home.Name) },
        { "SwitchSshOffShortly", NasScripts.SwitchSshOffShortly(Home.Name) },
        { "CreateTask", NasScripts.CreateTask(Home.Name, "NAS Certificate renewal", "{\"hour\":3}", "{\"script\":\"echo 'x'\"}") }
    };

    // ----- what all of them share ----------------------------------------------------

    [Theory]
    [MemberData(nameof(EveryScript))]
    public void Every_script_announces_itself_checks_for_root_and_says_when_it_is_done(string which, string script)
    {
        Assert.NotEmpty(which);
        Assert.StartsWith("PATH=/sbin:/bin:", script, StringComparison.Ordinal);
        Assert.Contains("\necho '@@begin'\nif [ \"$(id -u)\" != \"0\" ]; then\n  echo '@@not_root=1'\n", script, StringComparison.Ordinal);
        Assert.Contains("\numask 077\n", script, StringComparison.Ordinal);
        Assert.Contains("\nH='/usr/local/share/.acme.sh'\n", script, StringComparison.Ordinal);
        Assert.Contains("\nD='nas-lan.example.com'\n", script, StringComparison.Ordinal);
        Assert.EndsWith("\necho '@@done'\n", script, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(EveryScript))]
    public void Every_script_is_plain_unix_text_with_nothing_left_to_fill_in(string which, string script)
    {
        Assert.NotEmpty(which);
        Assert.DoesNotContain('\r', script);
        Assert.DoesNotMatch(Placeholder(), script);
    }

    [Theory]
    [MemberData(nameof(EveryScript))]
    public void No_script_knows_a_dsm_account_or_password(string which, string script)
    {
        Assert.NotEmpty(which);
        Assert.DoesNotContain("SYNO_USERNAME", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SYNO_PASSWORD", script, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(TestSecrets.Password, script, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("nas")]
    [InlineData("NAS-LAN.example.com")]
    [InlineData("nas-lan.example.com'; rm -rf /; echo '")]
    [InlineData("nas lan.example.com")]
    [InlineData("nas-lan.example.com\nreboot")]
    [InlineData("$(reboot).example.com")]
    [InlineData("-nas.example.com")]
    public void A_name_that_is_not_a_plain_host_name_never_reaches_a_script(string name)
    {
        Assert.Throws<ArgumentException>(() => NasScripts.Inspect(name));
        Assert.Throws<ArgumentException>(() => NasScripts.Issue(name, TestSecrets.ApiToken, Home.ZoneId, force: false));
        Assert.Throws<ArgumentException>(() => NasScripts.Deploy(name, Local, skipCertificateCheck: false));
    }

    // ----- looking -------------------------------------------------------------------

    [Fact]
    public void The_inspection_reads_and_never_writes()
    {
        var script = NasScripts.Inspect(Home.Name);

        Assert.Contains("'https://acme-v02.api.letsencrypt.org/directory'", script, StringComparison.Ordinal);
        Assert.Contains("synouser --get 'sc-acmesh-tmp'", script, StringComparison.Ordinal);
        Assert.Contains("sha256sum | cut -c1-8", script, StringComparison.Ordinal);

        Assert.DoesNotContain("synouser --del", script, StringComparison.Ordinal);
        Assert.DoesNotContain(" rm ", script, StringComparison.Ordinal);
        Assert.DoesNotContain("--install", script, StringComparison.Ordinal);
        Assert.DoesNotContain(" > ", script.Replace(">/dev/null", string.Empty, StringComparison.Ordinal).Replace("2>&1", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
    }

    [Fact]
    public void The_stored_token_is_only_ever_reported_as_a_short_print()
    {
        var script = NasScripts.Inspect(Home.Name);

        Assert.DoesNotContain("echo \"@@conf_token=", script, StringComparison.Ordinal);
        Assert.Contains("echo \"@@conf_token_print=", script, StringComparison.Ordinal);
        Assert.Contains("\n  T=\n", script, StringComparison.Ordinal);
    }

    // ----- installing ----------------------------------------------------------------

    [Fact]
    public void The_client_is_installed_from_a_pinned_release_into_its_own_folder()
    {
        var script = NasScripts.Install(Home.Name);

        Assert.Contains("'https://github.com/acmesh-official/acme.sh/archive/refs/tags/" + AcmeSh.Version + ".tar.gz'", script, StringComparison.Ordinal);
        Assert.Contains("/bin/sh ./acme.sh --install --nocron --noprofile --home \"$H\"", script, StringComparison.Ordinal);
        Assert.Contains("chmod 700 \"$H\"", script, StringComparison.Ordinal);
        Assert.Contains("trap 'rm -rf \"$W\"' EXIT", script, StringComparison.Ordinal);
        Assert.DoesNotContain("master", script, StringComparison.Ordinal);
        Assert.DoesNotContain("| sh", script, StringComparison.Ordinal);
    }

    // ----- issuing -------------------------------------------------------------------

    [Fact]
    public void The_certificate_is_asked_for_at_lets_encrypt_with_proof_through_cloudflare()
    {
        var script = NasScripts.Issue(Home.Name, TestSecrets.ApiToken, Home.ZoneId, force: false);

        Assert.Contains("\nCF_Token='" + TestSecrets.ApiToken + "'\n", script, StringComparison.Ordinal);
        Assert.Contains("\nCF_Zone_ID='" + Home.ZoneId + "'\n", script, StringComparison.Ordinal);
        Assert.Contains(
            "\"$H/acme.sh\" --issue --server letsencrypt --dns dns_cf -d \"$D\" --keylength 2048 --home \"$H\" --log \"$H/acme.sh.log\" --no-color\n",
            script,
            StringComparison.Ordinal);
        Assert.Contains("\nCF_Token=\n", script, StringComparison.Ordinal);
        Assert.DoesNotContain("--force", script, StringComparison.Ordinal);
        Assert.DoesNotContain("--staging", script, StringComparison.Ordinal);
    }

    [Fact]
    public void Force_is_added_only_when_asked_for()
    {
        var script = NasScripts.Issue(Home.Name, TestSecrets.ApiToken, Home.ZoneId, force: true);

        Assert.Contains("--no-color --force\n", script, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("short")]
    [InlineData("abcdefghijklmnopqrstuvwxyz0123456789'; reboot; '")]
    [InlineData("abcdefghijklmnopqrstuvwxyz0123456789 abcd")]
    [InlineData("abcdefghijklmnopqrstuvwxyz0123456789$(id)")]
    [InlineData("abcdefghijklmnopqrstuvwxyz0123456789\nabcd")]
    public void A_token_that_could_break_out_of_its_quotes_never_reaches_a_script(string token)
    {
        Assert.Throws<ArgumentException>(() => NasScripts.Issue(Home.Name, token, Home.ZoneId, force: false));
        Assert.Throws<ArgumentException>(() => NasScripts.SaveToken(Home.Name, token, Home.ZoneId));
    }

    [Theory]
    [InlineData("")]
    [InlineData("0123456789ABCDEF0123456789ABCDEF")]
    [InlineData("0123456789abcdef")]
    [InlineData("0123456789abcdef0123456789abcde'")]
    public void A_zone_id_that_is_not_32_hex_digits_never_reaches_a_script(string zoneId)
    {
        Assert.Throws<ArgumentException>(() => NasScripts.Issue(Home.Name, TestSecrets.ApiToken, zoneId, force: false));
        Assert.Throws<ArgumentException>(() => NasScripts.SaveToken(Home.Name, TestSecrets.ApiToken, zoneId));
    }

    [Fact]
    public void Saving_a_token_rewrites_only_the_two_lines_that_hold_it()
    {
        var script = NasScripts.SaveToken(Home.Name, TestSecrets.OtherApiToken, Home.ZoneId);

        Assert.Contains("CF_Token=*|CF_Zone_ID=*) ;;", script, StringComparison.Ordinal);
        Assert.Contains("chmod 600 \"$N\" && mv \"$N\" \"$C\" && echo '@@token_saved=1'", script, StringComparison.Ordinal);
        Assert.DoesNotContain("--issue", script, StringComparison.Ordinal);
    }

    // ----- handing over --------------------------------------------------------------

    [Fact]
    public void The_hand_over_uses_an_account_that_exists_for_one_request()
    {
        var script = NasScripts.Deploy(Home.Name, Local, skipCertificateCheck: false);

        Assert.Contains("\nSYNO_USE_TEMP_ADMIN=1\n", script, StringComparison.Ordinal);
        Assert.Contains("\nSYNO_SCHEME='http'\n", script, StringComparison.Ordinal);
        Assert.Contains("\nSYNO_HOSTNAME='localhost'\n", script, StringComparison.Ordinal);
        Assert.Contains("\nSYNO_PORT='5000'\n", script, StringComparison.Ordinal);
        Assert.Contains("\nSYNO_CERTIFICATE='NAS Certificate - nas-lan.example.com'\n", script, StringComparison.Ordinal);
        Assert.Contains("\nSYNO_CREATE=1\n", script, StringComparison.Ordinal);
        Assert.Contains("--deploy -d \"$D\" --deploy-hook synology_dsm --home \"$H\"", script, StringComparison.Ordinal);
        Assert.Contains("synouser --del 'sc-acmesh-tmp'", script, StringComparison.Ordinal);

        Assert.DoesNotContain("--insecure", script, StringComparison.Ordinal);
        Assert.DoesNotContain("SYNO_LOCAL_HOSTNAME", script, StringComparison.Ordinal);
    }

    [Fact]
    public void Over_https_the_nas_calls_itself_by_the_home_name()
    {
        var script = NasScripts.Deploy(Home.Name, Named, skipCertificateCheck: false);

        Assert.Contains("\nSYNO_SCHEME='https'\n", script, StringComparison.Ordinal);
        Assert.Contains("\nSYNO_HOSTNAME='nas-lan.example.com'\n", script, StringComparison.Ordinal);
        Assert.Contains("\nSYNO_PORT='5001'\n", script, StringComparison.Ordinal);
        Assert.Contains("\nSYNO_LOCAL_HOSTNAME=1\nexport SYNO_LOCAL_HOSTNAME\n", script, StringComparison.Ordinal);
        Assert.DoesNotContain("--insecure", script, StringComparison.Ordinal);
    }

    [Fact]
    public void The_certificate_check_is_skipped_only_when_asked_for()
    {
        var script = NasScripts.Deploy(Home.Name, Named, skipCertificateCheck: true);

        Assert.Contains("--no-color --insecure\n", script, StringComparison.Ordinal);
    }

    [Fact]
    public void A_target_that_is_not_what_it_should_be_never_reaches_a_script()
    {
        Assert.Throws<ArgumentException>(() => NasScripts.Deploy(Home.Name, new DeployTarget("ftp", "localhost", 5000), false));
        Assert.Throws<ArgumentException>(() => NasScripts.Deploy(Home.Name, new DeployTarget("https", "bad host'", 5001), false));
        Assert.Throws<ArgumentOutOfRangeException>(() => NasScripts.Deploy(Home.Name, new DeployTarget("http", "localhost", 0), false));
        Assert.Throws<ArgumentOutOfRangeException>(() => NasScripts.Deploy(Home.Name, new DeployTarget("http", "localhost", 70000), false));
    }

    // ----- renewing ------------------------------------------------------------------

    [Fact]
    public void A_real_renewal_forces_a_new_certificate_and_tidies_up_after_the_hook()
    {
        var script = NasScripts.ForceRenewal(Home.Name);

        Assert.Contains("\"$H/acme.sh\" --renew -d \"$D\" --force --home \"$H\"", script, StringComparison.Ordinal);
        Assert.Contains("synouser --del 'sc-acmesh-tmp'", script, StringComparison.Ordinal);
    }

    [Fact]
    public void The_task_script_runs_the_daily_check_and_keeps_a_short_record()
    {
        var script = NasScripts.RenewalTask;

        Assert.StartsWith("#!/bin/sh\n", script, StringComparison.Ordinal);
        Assert.Contains("\nH='/usr/local/share/.acme.sh'\n", script, StringComparison.Ordinal);
        Assert.Contains("\"$H/acme.sh\" --cron --home \"$H\" > '/usr/local/share/.acme.sh/nas-certificate-last-run.log' 2>&1\n", script, StringComparison.Ordinal);
        Assert.Contains("exit=$rc\" >> '/usr/local/share/.acme.sh/nas-certificate-runs.log'\n", script, StringComparison.Ordinal);
        Assert.Contains("tail -n 60", script, StringComparison.Ordinal);
        Assert.EndsWith("exit $rc\n", script, StringComparison.Ordinal);

        Assert.DoesNotContain('\r', script);
        Assert.DoesNotMatch(Placeholder(), script);
        Assert.DoesNotContain("CF_Token", script, StringComparison.Ordinal);
        Assert.DoesNotContain(Home.Name, script, StringComparison.Ordinal);
    }

    [Fact]
    public void Running_the_check_by_hand_leaves_the_same_record_as_the_task()
    {
        var script = NasScripts.RunRenewalNow(Home.Name);

        Assert.Contains("\"$H/acme.sh\" --cron --home \"$H\" > '/usr/local/share/.acme.sh/nas-certificate-last-run.log' 2>&1\n", script, StringComparison.Ordinal);
        Assert.Contains("exit=$rc\" >> '/usr/local/share/.acme.sh/nas-certificate-runs.log'\n", script, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("#!/bin/sh\necho a\n", "#!/bin/sh\necho a\n", true)]
    [InlineData("#!/bin/sh\r\necho a\r\n", "#!/bin/sh\necho a\n", true)]
    [InlineData("\n#!/bin/sh\necho a\n\n  ", "#!/bin/sh\necho a", true)]
    [InlineData("#!/bin/sh\necho b\n", "#!/bin/sh\necho a\n", false)]
    [InlineData("#!/bin/sh\necho  a\n", "#!/bin/sh\necho a\n", false)]
    [InlineData(null, "", true)]
    [InlineData(null, "#!/bin/sh", false)]
    public void Two_task_scripts_are_the_same_when_only_line_ends_and_outer_space_differ(string? left, string? right, bool expected)
    {
        Assert.Equal(expected, NasScripts.SameScript(left, right));
    }

    // ----- DSM's command-line door ---------------------------------------------------

    [Fact]
    public void The_task_is_created_from_the_same_parameters_the_web_interface_sends()
    {
        var parameters = DsmClient.TaskParameters("NAS Certificate renewal", NasScripts.RenewalTask, 3, 17, null);
        var schedule = parameters.Single(pair => pair.Key == "schedule").Value;
        var extra = parameters.Single(pair => pair.Key == "extra").Value;

        var script = NasScripts.CreateTask(Home.Name, "NAS Certificate renewal", schedule, extra);

        Assert.Contains("SCHEDULE=$(cat <<'NAS_CERTIFICATE_END'\n" + schedule + "\nNAS_CERTIFICATE_END\n)\n", script, StringComparison.Ordinal);
        Assert.Contains("EXTRA=$(cat <<'NAS_CERTIFICATE_END'\n" + extra + "\nNAS_CERTIFICATE_END\n)\n", script, StringComparison.Ordinal);
        Assert.Contains(
            "synowebapi --exec api=SYNO.Core.TaskScheduler.Root method=create version=4 name='\"NAS Certificate renewal\"' owner='\"root\"' real_owner='\"root\"' enable=true type='\"script\"' schedule=\"$SCHEDULE\" extra=\"$EXTRA\"",
            script,
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("{\"a\":1}\n{\"b\":2}")]
    [InlineData("{\"a\":1}\r")]
    public void Json_that_is_not_one_line_never_reaches_the_script(string json)
    {
        Assert.Throws<ArgumentException>(() => NasScripts.CreateTask(Home.Name, "NAS Certificate renewal", json, "{}"));
        Assert.Throws<ArgumentException>(() => NasScripts.CreateTask(Home.Name, "NAS Certificate renewal", "{}", json));
    }

    [Theory]
    [InlineData("")]
    [InlineData("it's mine")]
    [InlineData("task\"; reboot; \"")]
    [InlineData("task$(id)")]
    public void A_task_name_with_anything_but_letters_digits_and_spaces_never_reaches_the_script(string taskName)
    {
        Assert.Throws<ArgumentException>(() => NasScripts.CreateTask(Home.Name, taskName, "{}", "{}"));
    }

    [Fact]
    public void Ssh_is_switched_off_a_moment_later_so_the_request_can_be_answered_first()
    {
        var script = NasScripts.SwitchSshOffShortly(Home.Name);

        Assert.Contains("sleep 3; synowebapi --exec api=SYNO.Core.Terminal method=set version=3 enable_ssh=false", script, StringComparison.Ordinal);
        Assert.Contains(") >/dev/null 2>&1 &\n", script, StringComparison.Ordinal);
        Assert.Contains("echo '@@scheduled=1'", script, StringComparison.Ordinal);
    }

    // ----- the fixed facts -----------------------------------------------------------

    [Theory]
    [InlineData("3.1.7", "3.1.4", true)]
    [InlineData("3.1.4", "3.1.4", true)]
    [InlineData("3.10.0", "3.9.0", true)]
    [InlineData("3.1.3", "3.1.4", false)]
    [InlineData(null, "3.1.4", false)]
    [InlineData("", "3.1.4", false)]
    [InlineData("v3.1.7", "3.1.4", false)]
    public void Versions_are_compared_as_numbers_not_as_text(string? installed, string required, bool expected)
    {
        Assert.Equal(expected, AcmeSh.IsAtLeast(installed, required));
    }

    [Fact]
    public void The_pinned_release_is_new_enough_for_itself()
    {
        Assert.True(AcmeSh.IsAtLeast(AcmeSh.Version, AcmeSh.MinimumVersion));
        Assert.Contains(AcmeSh.Version, AcmeSh.DownloadUrl, StringComparison.Ordinal);
        Assert.StartsWith(AcmeSh.Home + "/", AcmeSh.RunsLog, StringComparison.Ordinal);
        Assert.StartsWith(AcmeSh.Home + "/", AcmeSh.LastRunLog, StringComparison.Ordinal);
    }

    [Fact]
    public void The_certificate_is_described_in_dsm_by_the_name_it_is_for()
    {
        Assert.Equal("NAS Certificate - nas-lan.example.com", AcmeSh.CertificateDescription("nas-lan.example.com"));
    }

    // ----- what the client says ------------------------------------------------------

    [Theory]
    [InlineData("[Thu Dec 10 20:32:01 UTC 2026] Your cert is in: /usr/local/share/.acme.sh/x.cer", "Your cert is in: /usr/local/share/.acme.sh/x.cer")]
    [InlineData("[Tue Dec  1 03:17:00 CET 2026] Skipped", "Skipped")]
    [InlineData("  Downloading acme.sh from GitHub ...  ", "Downloading acme.sh from GitHub ...")]
    [InlineData("[note] kept as it is", "[note] kept as it is")]
    public void The_date_the_client_puts_in_front_of_every_line_is_dropped(string line, string expected)
    {
        Assert.Equal(expected, AcmeOutput.Clean(line));
    }

    [Theory]
    [InlineData("[Thu Dec 10 20:32:01 UTC 2026] Cert success.", true)]
    [InlineData("Installing into /usr/local/share/.acme.sh ...", true)]
    [InlineData("", false)]
    [InlineData("    ", false)]
    [InlineData("[Thu Dec 10 20:32:01 UTC 2026] ", false)]
    [InlineData("-----BEGIN CERTIFICATE-----", false)]
    [InlineData("-----END CERTIFICATE-----", false)]
    [InlineData("MIIFazCCA1OgAwIBAgIRAIIQz7DSQONZRGPgu2OCiwAwDQYJKoZIhvcNAQELBQAw", false)]
    public void Blank_lines_and_certificate_bodies_are_not_worth_showing(string line, bool expected)
    {
        Assert.Equal(expected, AcmeOutput.IsWorthShowing(line));
    }

    [Theory]
    [InlineData("urn:ietf:params:acme:error:rateLimited: too many certificates already issued", "Let's Encrypt is asking for a pause")]
    [InlineData("invalid domain", "did not let the token see this domain")]
    [InlineData("Error add txt for domain:_acme-challenge.nas-lan.example.com", "Cloudflare refused the token")]
    [InlineData("{\"success\":false,\"errors\":[{\"code\":10000,\"message\":\"Authentication error\"}]}", "Cloudflare refused the token")]
    [InlineData("CAA record for nas-lan.example.com prevents issuance", "CAA record that does not allow Let's Encrypt")]
    [InlineData("DNS problem: NXDOMAIN looking up TXT for _acme-challenge.nas-lan.example.com", "matter of timing")]
    [InlineData("curl: (6) Could not resolve host: acme-v02.api.letsencrypt.org", "could not look up an internet address")]
    [InlineData("Can not init api for: https://acme-v02.api.letsencrypt.org/directory", "could not reach Let's Encrypt")]
    [InlineData("Unable to authenticate to https://nas-lan.example.com:5001 - check your username & password.", "could not sign in to its own DSM")]
    [InlineData("curl: (60) SSL certificate problem: self-signed certificate", "did not trust the certificate")]
    [InlineData("Unable to update certificate, got error response", "DSM did not accept the certificate")]
    [InlineData("nas-lan.example.com: Verify error: something else entirely", "could not verify the name")]
    public void A_known_failure_is_explained_with_what_to_do(string said, string expected)
    {
        var explanation = AcmeOutput.Explain(["[Thu Dec 10 20:32:01 UTC 2026] Using CA: https://acme-v02.api.letsencrypt.org/directory", said]);

        Assert.NotNull(explanation);
        Assert.Contains(expected, explanation, StringComparison.Ordinal);
    }

    [Fact]
    public void An_unknown_failure_is_not_explained_away()
    {
        Assert.Null(AcmeOutput.Explain(["Something nobody has seen before.", "@@acme_rc=1"]));
        Assert.Null(AcmeOutput.Explain([]));
    }

    [GeneratedRegex(@"\{[A-Z]+\}")]
    private static partial Regex Placeholder();
}
