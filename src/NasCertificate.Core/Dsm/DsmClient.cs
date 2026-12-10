using System.Diagnostics;
using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using NasCertificate.Core.Abstractions;
using NasCertificate.Core.Net;

namespace NasCertificate.Core.Dsm;

/// <summary>
/// What the wizard asks of DSM through its web interface's own API: who are you, switch
/// SSH on or off, which certificates are there, which tasks.
/// </summary>
public interface IDsm
{
    bool IsSignedIn { get; }

    /// <summary>Signs in. Throws <see cref="DsmSignInException"/> with the reason when DSM says no.</summary>
    /// <param name="endpoint">Where DSM answers.</param>
    /// <param name="account">A DSM administrator.</param>
    /// <param name="password">Sent in the encrypted request body; kept nowhere.</param>
    /// <param name="code">The six-digit code, when the account has two-factor sign-in.</param>
    /// <param name="cancellationToken">Stops the attempt.</param>
    Task SignInAsync(NasEndpoint endpoint, string account, string password, string? code, CancellationToken cancellationToken);

    Task SignOutAsync(CancellationToken cancellationToken);

    Task<DsmInfo> GetInfoAsync(CancellationToken cancellationToken);

    /// <summary>Reads the SSH switch. Administrators only - which makes this the administrator check as well.</summary>
    Task<TerminalState> GetTerminalAsync(CancellationToken cancellationToken);

    Task SetSshAsync(bool enabled, CancellationToken cancellationToken);

    Task<IReadOnlyList<DsmCertificate>> ListCertificatesAsync(CancellationToken cancellationToken);

    Task SetDefaultCertificateAsync(DsmCertificate certificate, CancellationToken cancellationToken);

    /// <summary>Moves services from the certificate they use now to another one.</summary>
    Task MoveServicesAsync(IReadOnlyList<DsmService> services, string fromCertificateId, string toCertificateId, CancellationToken cancellationToken);

    Task<IReadOnlyList<DsmTask>> ListTasksAsync(CancellationToken cancellationToken);

    Task<DsmTaskDetail> GetTaskAsync(DsmTask task, CancellationToken cancellationToken);

    /// <summary>Creates a daily script task that runs as root.</summary>
    /// <param name="name">The task's name in the Task Scheduler.</param>
    /// <param name="script">The script.</param>
    /// <param name="hour">Hour of the day, NAS time.</param>
    /// <param name="minute">Minute of the hour.</param>
    /// <param name="password">DSM asks for the password again before it accepts a root task.</param>
    /// <param name="cancellationToken">Stops the attempt.</param>
    /// <returns>The new task's id.</returns>
    Task<int> CreateRootTaskAsync(string name, string script, int hour, int minute, string password, CancellationToken cancellationToken);

    Task UpdateRootTaskAsync(int id, string name, string script, int hour, int minute, string password, CancellationToken cancellationToken);

    Task RunTaskAsync(DsmTask task, CancellationToken cancellationToken);
}

public sealed class DsmClient(HttpClient http, IAppLog log) : IDsm
{
    private const string Source = "DSM";

    private const string Auth = "SYNO.API.Auth";
    private const string Info = "SYNO.DSM.Info";
    private const string Terminal = "SYNO.Core.Terminal";
    private const string Certificates = "SYNO.Core.Certificate.CRT";
    private const string CertificateServices = "SYNO.Core.Certificate.Service";
    private const string Tasks = "SYNO.Core.TaskScheduler";
    private const string RootTasks = "SYNO.Core.TaskScheduler.Root";
    private const string PasswordConfirm = "SYNO.Core.User.PasswordConfirm";

    private static readonly string[] Wanted =
        [Auth, Info, Terminal, Certificates, CertificateServices, Tasks, RootTasks, PasswordConfirm];

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(40);

    private static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private readonly Dictionary<string, ApiEntry> _apis = new(StringComparer.Ordinal);

    private NasEndpoint? _endpoint;
    private string? _sid;
    private string? _synoToken;

    public bool IsSignedIn => _sid is not null;

    public async Task SignInAsync(NasEndpoint endpoint, string account, string password, string? code, CancellationToken cancellationToken)
    {
        _sid = null;
        _synoToken = null;
        _endpoint = endpoint;

        await DiscoverAsync(endpoint, cancellationToken).ConfigureAwait(false);

        var parameters = new List<KeyValuePair<string, string>>
        {
            new("account", account),
            new("passwd", password),
            new("format", "sid"),
            new("enable_syno_token", "yes")
        };

        if (!string.IsNullOrWhiteSpace(code))
        {
            parameters.Add(new("otp_code", code.Trim()));
        }

        JsonElement data;

        try
        {
            data = await CallAsync(Auth, 7, "login", parameters, "Sign in", cancellationToken, needsSession: false).ConfigureAwait(false);
        }
        catch (DsmException ex)
        {
            throw SignInError(ex.Code, account);
        }

        var sid = data.ValueKind == JsonValueKind.Object && data.TryGetProperty("sid", out var s) ? s.GetString() : null;

        if (string.IsNullOrEmpty(sid))
        {
            throw new DsmSignInException(SignInFailure.Other, "DSM accepted the sign-in but did not open a session. Try again.");
        }

        _sid = sid;
        _synoToken = data.TryGetProperty("synotoken", out var t) ? t.GetString() : null;
    }

    public async Task SignOutAsync(CancellationToken cancellationToken)
    {
        if (_sid is null)
        {
            return;
        }

        try
        {
            await CallAsync(Auth, 7, "logout", [], "Sign out", cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is DsmException or HttpRequestException or TaskCanceledException)
        {
            log.Trace(Source, "Sign out did not complete: " + ex.Message);
        }
        finally
        {
            _sid = null;
            _synoToken = null;
        }
    }

    public async Task<DsmInfo> GetInfoAsync(CancellationToken cancellationToken)
    {
        var data = await CallAsync(Info, 2, "getinfo", [], "Read model and version", cancellationToken).ConfigureAwait(false);

        return new DsmInfo(Text(data, "model"), Text(data, "version_string"));
    }

    public async Task<TerminalState> GetTerminalAsync(CancellationToken cancellationToken)
    {
        var data = await CallAsync(Terminal, 3, "get", [], "Read the SSH switch", cancellationToken).ConfigureAwait(false);

        return new TerminalState(
            Flag(data, "enable_ssh"),
            data.TryGetProperty("ssh_port", out var port) && port.TryGetInt32(out var number) ? number : TerminalState.DefaultSshPort);
    }

    public async Task SetSshAsync(bool enabled, CancellationToken cancellationToken) =>
        await CallAsync(
            Terminal, 3, "set", [new("enable_ssh", enabled ? "true" : "false")],
            enabled ? "Switch SSH on" : "Switch SSH off", cancellationToken).ConfigureAwait(false);

    public async Task<IReadOnlyList<DsmCertificate>> ListCertificatesAsync(CancellationToken cancellationToken)
    {
        var data = await CallAsync(Certificates, 1, "list", [], "List certificates", cancellationToken).ConfigureAwait(false);
        var result = new List<DsmCertificate>();

        if (data.ValueKind != JsonValueKind.Object ||
            !data.TryGetProperty("certificates", out var list) ||
            list.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var item in list.EnumerateArray())
        {
            var names = new List<string>();
            var commonName = string.Empty;

            if (item.TryGetProperty("subject", out var subject) && subject.ValueKind == JsonValueKind.Object)
            {
                commonName = Text(subject, "common_name");

                if (subject.TryGetProperty("sub_alt_name", out var alternatives) && alternatives.ValueKind == JsonValueKind.Array)
                {
                    names.AddRange(alternatives.EnumerateArray().Select(name => name.GetString() ?? string.Empty).Where(name => name.Length > 0));
                }
            }

            var services = new List<DsmService>();

            if (item.TryGetProperty("services", out var serviceList) && serviceList.ValueKind == JsonValueKind.Array)
            {
                foreach (var service in serviceList.EnumerateArray())
                {
                    services.Add(new DsmService(
                        Text(service, "display_name"),
                        Text(service, "service"),
                        Text(service, "subscriber"),
                        service.GetRawText()));
                }
            }

            result.Add(new DsmCertificate(
                Text(item, "id"),
                Text(item, "desc"),
                Flag(item, "is_default"),
                item.TryGetProperty("issuer", out var issuer) && issuer.ValueKind == JsonValueKind.Object
                    ? FirstText(issuer, "organization", "common_name")
                    : string.Empty,
                commonName,
                names,
                OpenSslDate.Parse(Text(item, "valid_till")),
                services));
        }

        return result;
    }

    public async Task SetDefaultCertificateAsync(DsmCertificate certificate, CancellationToken cancellationToken) =>
        await CallAsync(
            Certificates, 1, "set",
            [
                new("id", Quote(certificate.Id)),
                new("desc", Quote(certificate.Description)),
                new("as_default", "true")
            ],
            "Make the certificate the default", cancellationToken).ConfigureAwait(false);

    public async Task MoveServicesAsync(IReadOnlyList<DsmService> services, string fromCertificateId, string toCertificateId, CancellationToken cancellationToken)
    {
        if (services.Count == 0)
        {
            return;
        }

        var settings = new JsonArray();

        foreach (var service in services)
        {
            settings.Add(new JsonObject
            {
                ["service"] = JsonNode.Parse(service.Json),
                ["old_id"] = fromCertificateId,
                ["id"] = toCertificateId
            });
        }

        await CallAsync(
            CertificateServices, 1, "set", [new("settings", settings.ToJsonString(Plain))],
            "Move services to the certificate", cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<DsmTask>> ListTasksAsync(CancellationToken cancellationToken)
    {
        var data = await CallAsync(
            Tasks, 3, "list", [new("offset", "0"), new("limit", "-1")], "List scheduled tasks", cancellationToken).ConfigureAwait(false);

        var result = new List<DsmTask>();

        if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("tasks", out var list) && list.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in list.EnumerateArray())
            {
                if (item.TryGetProperty("id", out var id) && id.TryGetInt32(out var number))
                {
                    result.Add(new DsmTask(
                        number,
                        Text(item, "name"),
                        FirstText(item, "real_owner", "owner"),
                        Flag(item, "enable"),
                        Text(item, "type")));
                }
            }
        }

        return result;
    }

    public async Task<DsmTaskDetail> GetTaskAsync(DsmTask task, CancellationToken cancellationToken)
    {
        var data = await CallAsync(
            Tasks, 4, "get",
            [new("id", task.Id.ToString(CultureInfo.InvariantCulture)), new("real_owner", Quote(task.Owner))],
            "Read the scheduled task", cancellationToken).ConfigureAwait(false);

        var script = data.TryGetProperty("extra", out var extra) && extra.ValueKind == JsonValueKind.Object ? Text(extra, "script") : string.Empty;
        var hour = 0;
        var minute = 0;

        if (data.TryGetProperty("schedule", out var schedule) && schedule.ValueKind == JsonValueKind.Object)
        {
            hour = schedule.TryGetProperty("hour", out var h) && h.TryGetInt32(out var hh) ? hh : 0;
            minute = schedule.TryGetProperty("minute", out var m) && m.TryGetInt32(out var mm) ? mm : 0;
        }

        return new DsmTaskDetail(task.Id, Text(data, "name"), task.Owner, Flag(data, "enable"), script, hour, minute);
    }

    public async Task<int> CreateRootTaskAsync(string name, string script, int hour, int minute, string password, CancellationToken cancellationToken)
    {
        var confirmation = await ConfirmPasswordAsync(password, cancellationToken).ConfigureAwait(false);
        var parameters = TaskParameters(name, script, hour, minute, confirmation);

        var data = await CallAsync(RootTasks, 4, "create", parameters, "Create the scheduled task", cancellationToken).ConfigureAwait(false);

        return data.ValueKind == JsonValueKind.Object && data.TryGetProperty("id", out var id) && id.TryGetInt32(out var number) ? number : 0;
    }

    public async Task UpdateRootTaskAsync(int id, string name, string script, int hour, int minute, string password, CancellationToken cancellationToken)
    {
        var confirmation = await ConfirmPasswordAsync(password, cancellationToken).ConfigureAwait(false);
        var parameters = TaskParameters(name, script, hour, minute, confirmation);
        parameters.Insert(0, new("id", id.ToString(CultureInfo.InvariantCulture)));

        await CallAsync(RootTasks, 4, "set", parameters, "Update the scheduled task", cancellationToken).ConfigureAwait(false);
    }

    public async Task RunTaskAsync(DsmTask task, CancellationToken cancellationToken)
    {
        var tasks = new JsonArray { new JsonObject { ["id"] = task.Id, ["real_owner"] = task.Owner } };

        await CallAsync(
            Tasks, 2, "run", [new("tasks", tasks.ToJsonString(Plain))], "Run the scheduled task", cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The schedule and script of the task, in the shape DSM's own Task Scheduler sends.</summary>
    internal static List<KeyValuePair<string, string>> TaskParameters(string name, string script, int hour, int minute, string? confirmation)
    {
        var schedule = new JsonObject
        {
            ["date_type"] = 0,
            ["week_day"] = "0,1,2,3,4,5,6",
            ["repeat_date"] = 1001,
            ["monthly_week"] = new JsonArray(),
            ["hour"] = hour,
            ["minute"] = minute,
            ["repeat_hour"] = 0,
            ["repeat_min"] = 0,
            ["last_work_hour"] = hour,
            ["repeat_min_store_config"] = new JsonArray(1, 5, 10, 15, 20, 30),
            ["repeat_hour_store_config"] = new JsonArray([.. Enumerable.Range(1, 23).Select(value => (JsonNode)value)])
        };

        var extra = new JsonObject
        {
            ["script"] = script,
            ["notify_enable"] = false,
            ["notify_mail"] = string.Empty,
            ["notify_if_error"] = false
        };

        var parameters = new List<KeyValuePair<string, string>>
        {
            new("name", Quote(name)),
            new("owner", Quote("root")),
            new("real_owner", Quote("root")),
            new("enable", "true"),
            new("type", Quote("script")),
            new("schedule", schedule.ToJsonString(Plain)),
            new("extra", extra.ToJsonString(Plain))
        };

        if (!string.IsNullOrEmpty(confirmation))
        {
            parameters.Add(new("SynoConfirmPWToken", Quote(confirmation)));
        }

        return parameters;
    }

    private async Task<string?> ConfirmPasswordAsync(string password, CancellationToken cancellationToken)
    {
        // Older DSM 7 versions do not ask for the confirmation and do not offer the function.
        if (!_apis.ContainsKey(PasswordConfirm))
        {
            return null;
        }

        var data = await CallAsync(
            PasswordConfirm, 2, "auth", [new("password", Quote(password))], "Confirm the password", cancellationToken).ConfigureAwait(false);

        return data.ValueKind == JsonValueKind.Object && data.TryGetProperty("SynoConfirmPWToken", out var token) ? token.GetString() : null;
    }

    private async Task DiscoverAsync(NasEndpoint endpoint, CancellationToken cancellationToken)
    {
        _apis.Clear();

        var address = new Uri(
            endpoint.BaseUri,
            "webapi/query.cgi?api=SYNO.API.Info&version=1&method=query&query=" + string.Join(',', Wanted));

        JsonElement root;

        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            limit.CancelAfter(Timeout);

            using var response = await http.GetAsync(address, limit.Token).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync(limit.Token).ConfigureAwait(false);

            log.Trace(Source, string.Create(CultureInfo.InvariantCulture, $"Ask what this DSM offers -> {(int)response.StatusCode}"));

            using var document = JsonDocument.Parse(text);
            root = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw new DsmSignInException(
                SignInFailure.NotDsm,
                "Something answered at " + endpoint.Display + ", but it is not DSM. Check the address and the port (DSM uses 5001 for HTTPS unless it was changed).");
        }

        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("data", out var data) ||
            data.ValueKind != JsonValueKind.Object)
        {
            throw new DsmSignInException(
                SignInFailure.NotDsm,
                "Something answered at " + endpoint.Display + ", but it is not DSM. Check the address and the port.");
        }

        foreach (var api in data.EnumerateObject())
        {
            var path = Text(api.Value, "path");
            var max = api.Value.TryGetProperty("maxVersion", out var m) && m.TryGetInt32(out var version) ? version : 1;

            if (path.Length > 0)
            {
                _apis[api.Name] = new ApiEntry(path, max);
            }
        }

        if (!_apis.ContainsKey(Auth))
        {
            throw new DsmSignInException(SignInFailure.NotDsm, "The device at " + endpoint.Display + " does not offer DSM's sign-in.");
        }
    }

    private async Task<JsonElement> CallAsync(
        string api,
        int version,
        string method,
        IReadOnlyList<KeyValuePair<string, string>> parameters,
        string purpose,
        CancellationToken cancellationToken,
        bool needsSession = true)
    {
        if (_endpoint is null || (needsSession && _sid is null))
        {
            throw new DsmException(119, api, method, "Not signed in to DSM. Run step 1 again.");
        }

        if (!_apis.TryGetValue(api, out var entry))
        {
            throw new DsmException(DsmException.NoSuchApi, api, method, DsmException.Describe(DsmException.NoSuchApi));
        }

        var form = new List<KeyValuePair<string, string>>
        {
            new("api", api),
            new("version", Math.Min(version, entry.MaxVersion).ToString(CultureInfo.InvariantCulture)),
            new("method", method)
        };

        form.AddRange(parameters);

        if (_sid is not null)
        {
            form.Add(new("_sid", _sid));
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_endpoint.BaseUri, "webapi/" + entry.Path))
        {
            Content = new FormUrlEncodedContent(form)
        };

        if (_sid is not null)
        {
            request.Headers.TryAddWithoutValidation("Cookie", "id=" + _sid);
        }

        if (_synoToken is not null)
        {
            request.Headers.TryAddWithoutValidation("X-SYNO-TOKEN", _synoToken);
        }

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(Timeout);

        var watch = Stopwatch.StartNew();

        using var response = await http.SendAsync(request, limit.Token).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync(limit.Token).ConfigureAwait(false);

        JsonElement root;

        try
        {
            using var document = JsonDocument.Parse(text);
            root = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            log.Trace(Source, string.Create(
                CultureInfo.InvariantCulture, $"{purpose}: {api}.{method} -> HTTP {(int)response.StatusCode}, not JSON, in {watch.ElapsedMilliseconds} ms"));

            throw new HttpRequestException(string.Create(
                CultureInfo.InvariantCulture, $"DSM answered HTTP {(int)response.StatusCode} without a readable reply."));
        }

        var success = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("success", out var ok) && ok.ValueKind == JsonValueKind.True;

        if (!success)
        {
            var code = root.ValueKind == JsonValueKind.Object &&
                       root.TryGetProperty("error", out var error) &&
                       error.ValueKind == JsonValueKind.Object &&
                       error.TryGetProperty("code", out var c) &&
                       c.TryGetInt32(out var number)
                ? number
                : 100;

            // What was asked and how it ended - never the parameters, the session or the reply.
            log.Trace(Source, string.Create(
                CultureInfo.InvariantCulture, $"{purpose}: {api}.{method} -> error {code} in {watch.ElapsedMilliseconds} ms"));

            if (code is 106 or 107 or 119)
            {
                _sid = null;
                _synoToken = null;
            }

            throw new DsmException(code, api, method, DsmException.Describe(code));
        }

        log.Trace(Source, string.Create(
            CultureInfo.InvariantCulture, $"{purpose}: {api}.{method} -> ok in {watch.ElapsedMilliseconds} ms"));

        return root.TryGetProperty("data", out var data) ? data : default;
    }

    private static DsmSignInException SignInError(int code, string account) => code switch
    {
        400 => new(SignInFailure.WrongNameOrPassword, "DSM does not accept this name and password. Check both and try again."),
        401 => new(SignInFailure.AccountDisabled, "The account \"" + account + "\" is disabled in DSM."),
        402 => new(SignInFailure.Denied, "DSM does not allow the account \"" + account + "\" to sign in."),
        403 => new(SignInFailure.CodeRequired, "This account uses two-factor sign-in. Type the six-digit code from your authenticator app."),
        404 => new(SignInFailure.CodeWrong, "DSM did not accept the six-digit code. Wait for the next one and try again."),
        406 => new(SignInFailure.CodeRequired, "DSM requires two-factor sign-in for this account, but it has not been set up yet. Sign in to DSM in the browser once to set it up."),
        407 => new(SignInFailure.AddressBlocked, "DSM has blocked this PC after too many failed sign-ins. Unblock it in Control Panel, Security, Protection - or wait until the block expires."),
        408 or 409 or 410 => new(SignInFailure.PasswordMustChange, "DSM wants the password of \"" + account + "\" changed before the next sign-in. Sign in to DSM in the browser, change it, then come back."),
        _ => new(SignInFailure.Other, "DSM refused the sign-in (code " + code.ToString(CultureInfo.InvariantCulture) + ").")
    };

    /// <summary>DSM's "Core" functions expect each parameter as JSON text, so a string travels with its quotes.</summary>
    private static string Quote(string value) => JsonSerializer.Serialize(value, Plain);

    private static string Text(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static string FirstText(JsonElement item, params string[] names) =>
        names.Select(name => Text(item, name)).FirstOrDefault(text => text.Length > 0) ?? string.Empty;

    private static bool Flag(JsonElement item, string name) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private sealed record ApiEntry(string Path, int MaxVersion);
}
