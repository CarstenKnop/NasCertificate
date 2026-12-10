using System.Net;
using NasCertificate.Core.Dsm;
using NasCertificate.Core.Net;
using NasCertificate.Core.Tests.Fakes;

namespace NasCertificate.Core.Tests.Dsm;

public class DsmClientTests
{
    private const string Entry = "https://192.0.2.10:5001/webapi/entry.cgi";

    private static readonly NasEndpoint Endpoint = new("192.0.2.10", 5001);

    private readonly StubHttpHandler _http = new();
    private readonly RecordingLog _log = new();
    private readonly DsmClient _dsm;

    /// <summary>What the made-up DSM answers, by "api.method".</summary>
    private readonly Dictionary<string, string> _replies = new()
    {
        ["SYNO.API.Auth.login"] = Ok("{ \"sid\": \"" + TestSecrets.SessionId + "\", \"synotoken\": \"" + TestSecrets.SynoToken + "\", \"account\": \"alex\" }"),
        ["SYNO.API.Auth.logout"] = Ok("null")
    };

    private string _offered = AllApis();

    public DsmClientTests()
    {
        _dsm = new DsmClient(_http.CreateClient(), _log);

        _http.Responder = request =>
        {
            if (request.Method == HttpMethod.Get)
            {
                return StubHttpHandler.Json(_offered);
            }

            var key = request.Form["api"] + "." + request.Form["method"];

            return _replies.TryGetValue(key, out var reply)
                ? StubHttpHandler.Json(reply)
                : throw new InvalidOperationException("The test did not prepare a reply for " + key);
        };
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private SentRequest Last => _http.Requests[^1];

    private static string Ok(string data) => "{ \"success\": true, \"data\": " + data + " }";

    private static string Fail(int code) => "{ \"success\": false, \"error\": { \"code\": " + code + " } }";

    private static string AllApis(int authVersion = 7, bool passwordConfirm = true, bool auth = true)
    {
        var apis = new List<string>
        {
            "\"SYNO.DSM.Info\": { \"path\": \"entry.cgi\", \"minVersion\": 1, \"maxVersion\": 2 }",
            "\"SYNO.Core.Terminal\": { \"path\": \"entry.cgi\", \"minVersion\": 1, \"maxVersion\": 3 }",
            "\"SYNO.Core.Certificate.CRT\": { \"path\": \"entry.cgi\", \"minVersion\": 1, \"maxVersion\": 1 }",
            "\"SYNO.Core.Certificate.Service\": { \"path\": \"entry.cgi\", \"minVersion\": 1, \"maxVersion\": 1 }",
            "\"SYNO.Core.TaskScheduler\": { \"path\": \"entry.cgi\", \"minVersion\": 1, \"maxVersion\": 4 }",
            "\"SYNO.Core.TaskScheduler.Root\": { \"path\": \"entry.cgi\", \"minVersion\": 4, \"maxVersion\": 4 }"
        };

        if (auth)
        {
            apis.Add("\"SYNO.API.Auth\": { \"path\": \"entry.cgi\", \"minVersion\": 1, \"maxVersion\": " + authVersion + " }");
        }

        if (passwordConfirm)
        {
            apis.Add("\"SYNO.Core.User.PasswordConfirm\": { \"path\": \"entry.cgi\", \"minVersion\": 1, \"maxVersion\": 2 }");
        }

        return Ok("{ " + string.Join(", ", apis) + " }");
    }

    private Task SignInAsync(string? code = null) => _dsm.SignInAsync(Endpoint, "alex", TestSecrets.Password, code, Ct);

    // ----- signing in ----------------------------------------------------------------

    [Fact]
    public async Task Signing_in_first_asks_what_this_dsm_offers_and_then_posts_the_login()
    {
        Assert.False(_dsm.IsSignedIn);

        await SignInAsync();

        Assert.True(_dsm.IsSignedIn);
        Assert.Equal(2, _http.Requests.Count);

        var discovery = _http.Requests[0];
        Assert.Equal(HttpMethod.Get, discovery.Method);
        Assert.StartsWith("https://192.0.2.10:5001/webapi/query.cgi?api=SYNO.API.Info&version=1&method=query&query=SYNO.API.Auth,", discovery.Uri.AbsoluteUri, StringComparison.Ordinal);
        Assert.Null(discovery.Body);

        var login = _http.Requests[1];
        Assert.Equal(HttpMethod.Post, login.Method);
        Assert.Equal(Entry, login.Uri.AbsoluteUri);
        Assert.Equal("SYNO.API.Auth", login.Form["api"]);
        Assert.Equal("7", login.Form["version"]);
        Assert.Equal("login", login.Form["method"]);
        Assert.Equal("alex", login.Form["account"]);
        Assert.Equal(TestSecrets.Password, login.Form["passwd"]);
        Assert.Equal("sid", login.Form["format"]);
        Assert.Equal("yes", login.Form["enable_syno_token"]);
        Assert.False(login.Form.ContainsKey("otp_code"));
        Assert.False(login.Form.ContainsKey("_sid"));
        Assert.Null(login.Header("Cookie"));
    }

    [Fact]
    public async Task The_password_travels_in_the_body_and_never_in_the_address()
    {
        await SignInAsync();

        Assert.All(_http.Requests, request => Assert.DoesNotContain("passwd", request.Uri.AbsoluteUri, StringComparison.Ordinal));
        Assert.All(_http.Requests, request => Assert.DoesNotContain("alex", request.Uri.AbsoluteUri, StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_six_digit_code_is_sent_along_when_there_is_one()
    {
        await SignInAsync(" 123456 ");

        Assert.Equal("123456", Last.Form["otp_code"]);
    }

    [Fact]
    public async Task An_older_dsm_is_spoken_to_in_the_newest_version_it_knows()
    {
        _offered = AllApis(authVersion: 6);

        await SignInAsync();

        Assert.Equal("6", Last.Form["version"]);
    }

    [Theory]
    [InlineData(400, SignInFailure.WrongNameOrPassword)]
    [InlineData(401, SignInFailure.AccountDisabled)]
    [InlineData(402, SignInFailure.Denied)]
    [InlineData(403, SignInFailure.CodeRequired)]
    [InlineData(404, SignInFailure.CodeWrong)]
    [InlineData(406, SignInFailure.CodeRequired)]
    [InlineData(407, SignInFailure.AddressBlocked)]
    [InlineData(409, SignInFailure.PasswordMustChange)]
    [InlineData(499, SignInFailure.Other)]
    public async Task A_refused_sign_in_says_why(int code, SignInFailure expected)
    {
        _replies["SYNO.API.Auth.login"] = Fail(code);

        var failure = await Assert.ThrowsAsync<DsmSignInException>(() => SignInAsync());

        Assert.Equal(expected, failure.Failure);
        Assert.False(_dsm.IsSignedIn);
        Assert.DoesNotContain(TestSecrets.Password, failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Something_that_answers_but_is_not_dsm_is_recognised()
    {
        _http.Responder = _ => StubHttpHandler.Response(HttpStatusCode.OK, "<html><body>A router</body></html>", "text/html");

        var failure = await Assert.ThrowsAsync<DsmSignInException>(() => SignInAsync());

        Assert.Equal(SignInFailure.NotDsm, failure.Failure);
        Assert.Contains("https://192.0.2.10:5001", failure.Message, StringComparison.Ordinal);
        Assert.Single(_http.Requests);
    }

    [Theory]
    [InlineData("{ \"success\": false, \"error\": { \"code\": 102 } }")]
    [InlineData("[1, 2, 3]")]
    public async Task A_reply_without_a_list_of_functions_is_not_dsm_either(string reply)
    {
        _offered = reply;

        Assert.Equal(SignInFailure.NotDsm, (await Assert.ThrowsAsync<DsmSignInException>(() => SignInAsync())).Failure);
    }

    [Fact]
    public async Task A_device_without_dsms_sign_in_is_not_signed_in_to()
    {
        _offered = AllApis(auth: false);

        Assert.Equal(SignInFailure.NotDsm, (await Assert.ThrowsAsync<DsmSignInException>(() => SignInAsync())).Failure);
        Assert.Single(_http.Requests);
    }

    [Fact]
    public async Task A_sign_in_that_opens_no_session_is_a_failure()
    {
        _replies["SYNO.API.Auth.login"] = Ok("{ \"account\": \"alex\" }");

        Assert.Equal(SignInFailure.Other, (await Assert.ThrowsAsync<DsmSignInException>(() => SignInAsync())).Failure);
        Assert.False(_dsm.IsSignedIn);
    }

    // ----- the session ---------------------------------------------------------------

    [Fact]
    public async Task Every_later_request_carries_the_session_three_ways()
    {
        _replies["SYNO.DSM.Info.getinfo"] = Ok("{ \"model\": \"DS923+\", \"version_string\": \"DSM 7.2.2-72806\" }");
        await SignInAsync();

        var info = await _dsm.GetInfoAsync(Ct);

        Assert.Equal(new DsmInfo("DS923+", "DSM 7.2.2-72806"), info);
        Assert.Equal(TestSecrets.SessionId, Last.Form["_sid"]);
        Assert.Equal("id=" + TestSecrets.SessionId, Last.Header("Cookie"));
        Assert.Equal(TestSecrets.SynoToken, Last.Header("X-SYNO-TOKEN"));
        Assert.Equal("2", Last.Form["version"]);
    }

    [Fact]
    public async Task Without_a_sign_in_nothing_is_sent()
    {
        var failure = await Assert.ThrowsAsync<DsmException>(() => _dsm.GetInfoAsync(Ct));

        Assert.True(failure.IsSessionLost);
        Assert.Empty(_http.Requests);
    }

    [Theory]
    [InlineData(106)]
    [InlineData(107)]
    [InlineData(119)]
    public async Task A_session_dsm_no_longer_knows_is_forgotten_here_too(int code)
    {
        _replies["SYNO.Core.Terminal.get"] = Fail(code);
        await SignInAsync();

        var failure = await Assert.ThrowsAsync<DsmException>(() => _dsm.GetTerminalAsync(Ct));

        Assert.True(failure.IsSessionLost);
        Assert.False(_dsm.IsSignedIn);
    }

    [Fact]
    public async Task A_refusal_names_the_function_and_keeps_the_session()
    {
        _replies["SYNO.Core.Terminal.get"] = Fail(105);
        await SignInAsync();

        var failure = await Assert.ThrowsAsync<DsmException>(() => _dsm.GetTerminalAsync(Ct));

        Assert.True(failure.IsNotPermitted);
        Assert.Equal("SYNO.Core.Terminal", failure.Api);
        Assert.Equal("get", failure.Method);
        Assert.True(_dsm.IsSignedIn);
    }

    [Fact]
    public async Task A_function_this_dsm_does_not_offer_is_reported_without_asking_for_it()
    {
        _offered = AllApis().Replace("SYNO.Core.Terminal", "SYNO.Core.SomethingElse", StringComparison.Ordinal);
        await SignInAsync();
        var sent = _http.Requests.Count;

        var failure = await Assert.ThrowsAsync<DsmException>(() => _dsm.GetTerminalAsync(Ct));

        Assert.Equal(DsmException.NoSuchApi, failure.Code);
        Assert.Equal(sent, _http.Requests.Count);
    }

    [Fact]
    public async Task A_reply_that_is_no_json_is_a_network_problem_not_a_dsm_answer()
    {
        await SignInAsync();
        _http.Enqueue(HttpStatusCode.BadGateway, "<html>restarting</html>", "text/html");

        var failure = await Assert.ThrowsAsync<HttpRequestException>(() => _dsm.GetTerminalAsync(Ct));

        Assert.Contains("502", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Signing_out_tells_dsm_and_forgets_the_session()
    {
        await SignInAsync();

        await _dsm.SignOutAsync(Ct);

        Assert.False(_dsm.IsSignedIn);
        Assert.Equal("logout", Last.Form["method"]);
        Assert.Equal(TestSecrets.SessionId, Last.Form["_sid"]);

        var sent = _http.Requests.Count;
        await _dsm.SignOutAsync(Ct);
        Assert.Equal(sent, _http.Requests.Count);
    }

    [Fact]
    public async Task Signing_out_forgets_the_session_even_when_dsm_cannot_be_told()
    {
        await SignInAsync();
        _http.EnqueueFailure(new HttpRequestException("The connection was reset."));

        await _dsm.SignOutAsync(Ct);

        Assert.False(_dsm.IsSignedIn);
    }

    // ----- SSH -----------------------------------------------------------------------

    [Theory]
    [InlineData("{ \"enable_ssh\": true, \"ssh_port\": 2222, \"enable_telnet\": false }", true, 2222)]
    [InlineData("{ \"enable_ssh\": false, \"ssh_port\": 22 }", false, 22)]
    [InlineData("{ \"enable_ssh\": true }", true, 22)]
    public async Task The_ssh_switch_is_read_with_its_port(string data, bool enabled, int port)
    {
        _replies["SYNO.Core.Terminal.get"] = Ok(data);
        await SignInAsync();

        Assert.Equal(new TerminalState(enabled, port), await _dsm.GetTerminalAsync(Ct));
        Assert.Equal("3", Last.Form["version"]);
    }

    [Theory]
    [InlineData(true, "true")]
    [InlineData(false, "false")]
    public async Task The_ssh_switch_is_set_and_nothing_else(bool enabled, string sent)
    {
        _replies["SYNO.Core.Terminal.set"] = Ok("null");
        await SignInAsync();

        await _dsm.SetSshAsync(enabled, Ct);

        Assert.Equal(sent, Last.Form["enable_ssh"]);
        Assert.Equal(
            new[] { "_sid", "api", "enable_ssh", "method", "version" },
            Last.Form.Keys.Order(StringComparer.Ordinal));
    }

    // ----- certificates --------------------------------------------------------------

    private const string CertificateList =
        """
        { "certificates": [
          { "id": "aBcD12", "desc": "", "is_default": true, "is_broken": false, "valid_from": "Jun  1 00:00:00 2025 GMT",
            "valid_till": "Jun  1 00:00:00 2027 GMT",
            "issuer": { "common_name": "Synology Inc. CA", "organization": "Synology Inc." },
            "subject": { "common_name": "synology", "sub_alt_name": ["synology"] },
            "services": [
              { "display_name": "DSM Desktop Service", "display_name_i18n": "common:web_desktop", "isPkg": false, "owner": "root", "service": "default", "subscriber": "system" },
              { "display_name": "FTPS", "isPkg": false, "owner": "root", "service": "ftpd", "subscriber": "smbftpd" } ] },
          { "id": "xYz789", "desc": "NAS Certificate - nas-lan.example.com", "is_default": false,
            "valid_till": "Mar 10 12:00:00 2027 GMT",
            "issuer": { "common_name": "R12", "organization": "Let's Encrypt" },
            "subject": { "common_name": "nas-lan.example.com", "sub_alt_name": ["nas-lan.example.com"] },
            "services": [] } ] }
        """;

    [Fact]
    public async Task The_certificate_list_is_read_with_what_each_certificate_is_used_for()
    {
        _replies["SYNO.Core.Certificate.CRT.list"] = Ok(CertificateList);
        await SignInAsync();

        var certificates = await _dsm.ListCertificatesAsync(Ct);

        Assert.Equal(2, certificates.Count);

        var old = certificates[0];
        Assert.Equal("aBcD12", old.Id);
        Assert.True(old.IsDefault);
        Assert.Equal("Synology Inc.", old.Issuer);
        Assert.Equal("synology", old.CommonName);
        Assert.Equal("synology", old.Label);
        Assert.Equal(new DateTimeOffset(2027, 6, 1, 0, 0, 0, TimeSpan.Zero), old.ValidTill);
        Assert.Equal(new[] { "DSM Desktop Service", "FTPS" }, old.Services.Select(service => service.DisplayName));
        Assert.True(old.Services[0].IsDsmDesktop);
        Assert.False(old.Services[1].IsDsmDesktop);
        Assert.Contains("\"display_name_i18n\": \"common:web_desktop\"", old.Services[0].Json, StringComparison.Ordinal);

        var ours = certificates[1];
        Assert.Equal("NAS Certificate - nas-lan.example.com", ours.Label);
        Assert.False(ours.IsDefault);
        Assert.Equal("Let's Encrypt", ours.Issuer);
        Assert.Equal(new[] { "nas-lan.example.com" }, ours.AlternativeNames);
        Assert.Equal(new DateTimeOffset(2027, 3, 10, 12, 0, 0, TimeSpan.Zero), ours.ValidTill);
        Assert.Empty(ours.Services);
    }

    [Fact]
    public async Task An_empty_reply_is_an_empty_list()
    {
        _replies["SYNO.Core.Certificate.CRT.list"] = Ok("{}");
        await SignInAsync();

        Assert.Empty(await _dsm.ListCertificatesAsync(Ct));
    }

    [Fact]
    public async Task Making_a_certificate_the_default_sends_its_id_and_description_as_json_text()
    {
        _replies["SYNO.Core.Certificate.CRT.list"] = Ok(CertificateList);
        _replies["SYNO.Core.Certificate.CRT.set"] = Ok("{ \"restart_httpd\": true }");
        await SignInAsync();
        var ours = (await _dsm.ListCertificatesAsync(Ct))[1];

        await _dsm.SetDefaultCertificateAsync(ours, Ct);

        Assert.Equal("set", Last.Form["method"]);
        Assert.Equal("\"xYz789\"", Last.Form["id"]);
        Assert.Equal("\"NAS Certificate - nas-lan.example.com\"", Last.Form["desc"]);
        Assert.Equal("true", Last.Form["as_default"]);
    }

    [Fact]
    public async Task Services_are_moved_by_handing_dsm_back_its_own_description_of_them()
    {
        _replies["SYNO.Core.Certificate.CRT.list"] = Ok(CertificateList);
        _replies["SYNO.Core.Certificate.Service.set"] = Ok("{ \"restart_httpd\": true }");
        await SignInAsync();
        var old = (await _dsm.ListCertificatesAsync(Ct))[0];

        await _dsm.MoveServicesAsync(old.Services, "aBcD12", "xYz789", Ct);

        var settings = Json.Parse(Last.Form["settings"]);
        Assert.Equal(2, settings.GetArrayLength());
        Assert.Equal("aBcD12", settings[0].GetProperty("old_id").GetString());
        Assert.Equal("xYz789", settings[0].GetProperty("id").GetString());
        Assert.Equal("default", settings[0].GetProperty("service").GetProperty("service").GetString());
        Assert.Equal("common:web_desktop", settings[0].GetProperty("service").GetProperty("display_name_i18n").GetString());
        Assert.Equal("ftpd", settings[1].GetProperty("service").GetProperty("service").GetString());
    }

    [Fact]
    public async Task Moving_no_services_sends_nothing()
    {
        await SignInAsync();
        var sent = _http.Requests.Count;

        await _dsm.MoveServicesAsync([], "aBcD12", "xYz789", Ct);

        Assert.Equal(sent, _http.Requests.Count);
    }

    // ----- scheduled tasks -----------------------------------------------------------

    [Fact]
    public async Task The_task_list_is_read_with_the_user_each_task_really_runs_as()
    {
        _replies["SYNO.Core.TaskScheduler.list"] = Ok(
            """
            { "total": 3, "tasks": [
              { "id": 7, "name": "NAS Certificate renewal", "owner": "root", "real_owner": "root", "enable": true, "type": "script" },
              { "id": 9, "name": "Backup", "owner": "alex", "enable": false, "type": "script" },
              { "name": "no id" } ] }
            """);
        await SignInAsync();

        var tasks = await _dsm.ListTasksAsync(Ct);

        Assert.Equal(
            new[]
            {
                new DsmTask(7, "NAS Certificate renewal", "root", true, "script"),
                new DsmTask(9, "Backup", "alex", false, "script")
            },
            tasks);
        Assert.Equal("-1", Last.Form["limit"]);
    }

    [Fact]
    public async Task One_task_is_read_with_its_script_and_time()
    {
        _replies["SYNO.Core.TaskScheduler.get"] = Ok(
            """
            { "id": 7, "name": "NAS Certificate renewal", "owner": "root", "enable": true, "type": "script",
              "schedule": { "date_type": 0, "hour": 3, "minute": 17 },
              "extra": { "script": "#!/bin/sh\necho hello\n", "notify_enable": false } }
            """);
        await SignInAsync();

        var detail = await _dsm.GetTaskAsync(new DsmTask(7, "NAS Certificate renewal", "root", true, "script"), Ct);

        Assert.Equal(new DsmTaskDetail(7, "NAS Certificate renewal", "root", true, "#!/bin/sh\necho hello\n", 3, 17), detail);
        Assert.Equal("7", Last.Form["id"]);
        Assert.Equal("\"root\"", Last.Form["real_owner"]);
        Assert.Equal("4", Last.Form["version"]);
    }

    [Fact]
    public async Task A_root_task_is_created_after_dsm_has_confirmed_the_password()
    {
        _replies["SYNO.Core.User.PasswordConfirm.auth"] = Ok("{ \"SynoConfirmPWToken\": \"" + TestSecrets.ConfirmToken + "\" }");
        _replies["SYNO.Core.TaskScheduler.Root.create"] = Ok("{ \"id\": 12 }");
        await SignInAsync();

        var id = await _dsm.CreateRootTaskAsync("NAS Certificate renewal", "#!/bin/sh\necho 'hello'\n", 3, 17, TestSecrets.Password, Ct);

        Assert.Equal(12, id);

        var confirm = _http.Requests[^2];
        Assert.Equal("SYNO.Core.User.PasswordConfirm", confirm.Form["api"]);
        Assert.Equal("auth", confirm.Form["method"]);
        Assert.Equal(TestSecrets.Password, Json.Parse(confirm.Form["password"]).GetString());

        var create = Last;
        Assert.Equal("SYNO.Core.TaskScheduler.Root", create.Form["api"]);
        Assert.Equal("create", create.Form["method"]);
        Assert.Equal("4", create.Form["version"]);
        Assert.Equal("\"NAS Certificate renewal\"", create.Form["name"]);
        Assert.Equal("\"root\"", create.Form["owner"]);
        Assert.Equal("\"root\"", create.Form["real_owner"]);
        Assert.Equal("true", create.Form["enable"]);
        Assert.Equal("\"script\"", create.Form["type"]);
        Assert.Equal("\"" + TestSecrets.ConfirmToken + "\"", create.Form["SynoConfirmPWToken"]);

        var schedule = Json.Parse(create.Form["schedule"]);
        Assert.Equal(3, schedule.GetProperty("hour").GetInt32());
        Assert.Equal(17, schedule.GetProperty("minute").GetInt32());
        Assert.Equal("0,1,2,3,4,5,6", schedule.GetProperty("week_day").GetString());
        Assert.Equal(0, schedule.GetProperty("repeat_hour").GetInt32());

        var extra = Json.Parse(create.Form["extra"]);
        Assert.Equal("#!/bin/sh\necho 'hello'\n", extra.GetProperty("script").GetString());
        Assert.False(extra.GetProperty("notify_enable").GetBoolean());
    }

    [Fact]
    public async Task A_dsm_that_does_not_ask_for_the_confirmation_is_not_given_one()
    {
        _offered = AllApis(passwordConfirm: false);
        _replies["SYNO.Core.TaskScheduler.Root.create"] = Ok("{ \"id\": 12 }");
        await SignInAsync();
        var sent = _http.Requests.Count;

        await _dsm.CreateRootTaskAsync("NAS Certificate renewal", "echo", 3, 17, TestSecrets.Password, Ct);

        Assert.Equal(sent + 1, _http.Requests.Count);
        Assert.False(Last.Form.ContainsKey("SynoConfirmPWToken"));
    }

    [Fact]
    public async Task A_root_task_is_updated_under_its_id()
    {
        _replies["SYNO.Core.User.PasswordConfirm.auth"] = Ok("{ \"SynoConfirmPWToken\": \"" + TestSecrets.ConfirmToken + "\" }");
        _replies["SYNO.Core.TaskScheduler.Root.set"] = Ok("{ \"id\": 12 }");
        await SignInAsync();

        await _dsm.UpdateRootTaskAsync(12, "NAS Certificate renewal", "echo", 4, 30, TestSecrets.Password, Ct);

        Assert.Equal("set", Last.Form["method"]);
        Assert.Equal("12", Last.Form["id"]);
        Assert.Equal(4, Json.Parse(Last.Form["schedule"]).GetProperty("hour").GetInt32());
        Assert.Equal("\"" + TestSecrets.ConfirmToken + "\"", Last.Form["SynoConfirmPWToken"]);
    }

    [Fact]
    public async Task A_task_is_started_by_its_id_and_owner()
    {
        _replies["SYNO.Core.TaskScheduler.run"] = Ok("null");
        await SignInAsync();

        await _dsm.RunTaskAsync(new DsmTask(7, "NAS Certificate renewal", "root", true, "script"), Ct);

        Assert.Equal("run", Last.Form["method"]);
        Assert.Equal("2", Last.Form["version"]);

        var tasks = Json.Parse(Last.Form["tasks"]);
        Assert.Equal(7, tasks[0].GetProperty("id").GetInt32());
        Assert.Equal("root", tasks[0].GetProperty("real_owner").GetString());
    }

    [Fact]
    public void The_task_parameters_hold_the_script_as_one_line_of_json()
    {
        var parameters = DsmClient.TaskParameters("NAS Certificate renewal", "#!/bin/sh\necho 'it''s'\n", 3, 17, null);

        Assert.Equal(
            new[] { "name", "owner", "real_owner", "enable", "type", "schedule", "extra" },
            parameters.Select(pair => pair.Key));
        Assert.All(parameters, pair => Assert.DoesNotContain('\n', pair.Value));
        Assert.Contains("echo 'it''s'", parameters.Single(pair => pair.Key == "extra").Value, StringComparison.Ordinal);
    }

    // ----- the log -------------------------------------------------------------------

    [Fact]
    public async Task The_log_says_what_was_asked_and_how_it_went_and_nothing_secret()
    {
        _replies["SYNO.Core.User.PasswordConfirm.auth"] = Ok("{ \"SynoConfirmPWToken\": \"" + TestSecrets.ConfirmToken + "\" }");
        _replies["SYNO.Core.TaskScheduler.Root.create"] = Fail(105);
        await SignInAsync("123456");

        await Assert.ThrowsAsync<DsmException>(
            () => _dsm.CreateRootTaskAsync("NAS Certificate renewal", "echo", 3, 17, TestSecrets.Password, Ct));

        Assert.Contains(_log.Entries, entry => entry.Message.StartsWith("Sign in: SYNO.API.Auth.login -> ok", StringComparison.Ordinal));
        Assert.Contains(_log.Entries, entry => entry.Message.StartsWith("Create the scheduled task: SYNO.Core.TaskScheduler.Root.create -> error 105", StringComparison.Ordinal));

        Assert.DoesNotContain(TestSecrets.Password, _log.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(TestSecrets.SessionId, _log.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(TestSecrets.SynoToken, _log.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(TestSecrets.ConfirmToken, _log.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("123456", _log.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("alex", _log.Text, StringComparison.Ordinal);
    }
}
