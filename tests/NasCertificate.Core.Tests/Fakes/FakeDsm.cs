using NasCertificate.Core.Dsm;
using NasCertificate.Core.Net;

namespace NasCertificate.Core.Tests.Fakes;

/// <summary>
/// A DSM that keeps its state in memory: who is signed in, the SSH switch, the list of
/// certificates and the scheduled tasks. Failures are queued by the test that wants them.
/// </summary>
public sealed class FakeDsm : IDsm
{
    public const string OldCertificateId = "old";

    private int _nextId = 1;

    public FakeDsm()
    {
        Certificates.Add(new DsmCertificate(
            OldCertificateId,
            string.Empty,
            IsDefault: true,
            "Synology Inc.",
            "synology",
            ["synology"],
            new DateTimeOffset(2027, 6, 1, 0, 0, 0, TimeSpan.Zero),
            [Desktop, Ftps]));
    }

    public static DsmService Desktop { get; } =
        new("DSM Desktop Service", "default", "system", "{\"display_name\":\"DSM Desktop Service\",\"service\":\"default\",\"subscriber\":\"system\"}");

    public static DsmService Ftps { get; } =
        new("FTPS", "ftpd", "smbftpd", "{\"display_name\":\"FTPS\",\"service\":\"ftpd\",\"subscriber\":\"smbftpd\"}");

    public bool IsSignedIn { get; set; }

    /// <summary>Every call, by name, in order.</summary>
    public List<string> Calls { get; } = [];

    public List<(NasEndpoint Endpoint, string Account, string Password, string? Code)> SignIns { get; } = [];

    public Queue<Exception> SignInFailures { get; } = new();

    public DsmInfo Info { get; set; } = new("DS923+", "DSM 7.2.2-72806");

    public TerminalState Terminal { get; set; } = new(SshEnabled: false, TerminalState.DefaultSshPort);

    public Queue<Exception> TerminalFailures { get; } = new();

    public Exception? SetSshFailure { get; set; }

    /// <summary>The switch is accepted but does not move - a DSM that says yes and does nothing.</summary>
    public bool SshSwitchIsStuck { get; set; }

    public List<DsmCertificate> Certificates { get; } = [];

    public Queue<Exception> ListCertificateFailures { get; } = new();

    public Exception? SetDefaultFailure { get; set; }

    public Exception? MoveFailure { get; set; }

    public List<DsmTask> Tasks { get; } = [];

    public Dictionary<int, DsmTaskDetail> Details { get; } = [];

    public Exception? ListTasksFailure { get; set; }

    public Exception? GetTaskFailure { get; set; }

    public Exception? CreateTaskFailure { get; set; }

    public Exception? UpdateTaskFailure { get; set; }

    public Exception? RunTaskFailure { get; set; }

    /// <summary>The password DSM was asked to confirm before a root task was written.</summary>
    public string? ConfirmedWith { get; private set; }

    public Action<DsmTask>? OnRunTask { get; set; }

    public DsmCertificate? Default => Certificates.FirstOrDefault(certificate => certificate.IsDefault);

    public DsmCertificate? Find(string description) =>
        Certificates.FirstOrDefault(certificate => certificate.Description == description);

    /// <summary>What the deploy hook does: adds the certificate, or replaces the one with the same description.</summary>
    public void Import(string description, string commonName, DateTimeOffset? validTill)
    {
        var index = Certificates.FindIndex(certificate => certificate.Description == description);

        if (index >= 0)
        {
            Certificates[index] = Certificates[index] with { ValidTill = validTill };
            return;
        }

        Certificates.Add(new DsmCertificate(
            "cert-" + _nextId++, description, IsDefault: false, "Let's Encrypt", commonName, [commonName], validTill, []));
    }

    public DsmTask AddTask(string name, string script, int hour, int minute, string owner = "root", bool enabled = true)
    {
        var task = new DsmTask(_nextId++, name, owner, enabled, "script");

        Tasks.Add(task);
        Details[task.Id] = new DsmTaskDetail(task.Id, name, owner, enabled, script, hour, minute);

        return task;
    }

    public Task SignInAsync(NasEndpoint endpoint, string account, string password, string? code, CancellationToken cancellationToken)
    {
        Calls.Add("SignIn");
        SignIns.Add((endpoint, account, password, code));
        IsSignedIn = false;

        if (SignInFailures.TryDequeue(out var failure))
        {
            throw failure;
        }

        IsSignedIn = true;
        return Task.CompletedTask;
    }

    public Task SignOutAsync(CancellationToken cancellationToken)
    {
        if (IsSignedIn)
        {
            Calls.Add("SignOut");
        }

        IsSignedIn = false;
        return Task.CompletedTask;
    }

    public Task<DsmInfo> GetInfoAsync(CancellationToken cancellationToken)
    {
        Calls.Add("GetInfo");
        RequireSession("SYNO.DSM.Info", "getinfo");

        return Task.FromResult(Info);
    }

    public Task<TerminalState> GetTerminalAsync(CancellationToken cancellationToken)
    {
        Calls.Add("GetTerminal");
        RequireSession("SYNO.Core.Terminal", "get");

        if (TerminalFailures.TryDequeue(out var failure))
        {
            if (failure is DsmException { IsSessionLost: true })
            {
                IsSignedIn = false;
            }

            throw failure;
        }

        return Task.FromResult(Terminal);
    }

    public Task SetSshAsync(bool enabled, CancellationToken cancellationToken)
    {
        Calls.Add(enabled ? "SshOn" : "SshOff");
        RequireSession("SYNO.Core.Terminal", "set");

        if (SetSshFailure is not null)
        {
            throw SetSshFailure;
        }

        if (!SshSwitchIsStuck)
        {
            Terminal = Terminal with { SshEnabled = enabled };
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<DsmCertificate>> ListCertificatesAsync(CancellationToken cancellationToken)
    {
        Calls.Add("ListCertificates");

        if (ListCertificateFailures.TryDequeue(out var failure))
        {
            throw failure;
        }

        RequireSession("SYNO.Core.Certificate.CRT", "list");

        return Task.FromResult<IReadOnlyList<DsmCertificate>>([.. Certificates]);
    }

    public Task SetDefaultCertificateAsync(DsmCertificate certificate, CancellationToken cancellationToken)
    {
        Calls.Add("SetDefault");
        RequireSession("SYNO.Core.Certificate.CRT", "set");

        // A refusal changes nothing; a dropped connection happens after DSM has acted.
        if (SetDefaultFailure is DsmException)
        {
            throw SetDefaultFailure;
        }

        for (var i = 0; i < Certificates.Count; i++)
        {
            Certificates[i] = Certificates[i] with { IsDefault = Certificates[i].Id == certificate.Id };
        }

        return SetDefaultFailure is null ? Task.CompletedTask : throw SetDefaultFailure;
    }

    public Task MoveServicesAsync(IReadOnlyList<DsmService> services, string fromCertificateId, string toCertificateId, CancellationToken cancellationToken)
    {
        Calls.Add("MoveServices");
        RequireSession("SYNO.Core.Certificate.Service", "set");

        if (MoveFailure is not null)
        {
            throw MoveFailure;
        }

        var from = Certificates.FindIndex(certificate => certificate.Id == fromCertificateId);
        var to = Certificates.FindIndex(certificate => certificate.Id == toCertificateId);

        Certificates[from] = Certificates[from] with { Services = [.. Certificates[from].Services.Except(services)] };
        Certificates[to] = Certificates[to] with { Services = [.. Certificates[to].Services.Concat(services)] };

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<DsmTask>> ListTasksAsync(CancellationToken cancellationToken)
    {
        Calls.Add("ListTasks");
        RequireSession("SYNO.Core.TaskScheduler", "list");

        return ListTasksFailure is null ? Task.FromResult<IReadOnlyList<DsmTask>>([.. Tasks]) : throw ListTasksFailure;
    }

    public Task<DsmTaskDetail> GetTaskAsync(DsmTask task, CancellationToken cancellationToken)
    {
        Calls.Add("GetTask");
        RequireSession("SYNO.Core.TaskScheduler", "get");

        return GetTaskFailure is null ? Task.FromResult(Details[task.Id]) : throw GetTaskFailure;
    }

    public Task<int> CreateRootTaskAsync(string name, string script, int hour, int minute, string password, CancellationToken cancellationToken)
    {
        Calls.Add("CreateTask");
        RequireSession("SYNO.Core.TaskScheduler.Root", "create");
        ConfirmedWith = password;

        return CreateTaskFailure is null ? Task.FromResult(AddTask(name, script, hour, minute).Id) : throw CreateTaskFailure;
    }

    public Task UpdateRootTaskAsync(int id, string name, string script, int hour, int minute, string password, CancellationToken cancellationToken)
    {
        Calls.Add("UpdateTask");
        RequireSession("SYNO.Core.TaskScheduler.Root", "set");
        ConfirmedWith = password;

        if (UpdateTaskFailure is not null)
        {
            throw UpdateTaskFailure;
        }

        var index = Tasks.FindIndex(task => task.Id == id);

        Tasks[index] = Tasks[index] with { Name = name, Enabled = true };
        Details[id] = new DsmTaskDetail(id, name, "root", Enabled: true, script, hour, minute);

        return Task.CompletedTask;
    }

    public Task RunTaskAsync(DsmTask task, CancellationToken cancellationToken)
    {
        Calls.Add("RunTask");
        RequireSession("SYNO.Core.TaskScheduler", "run");

        if (RunTaskFailure is not null)
        {
            throw RunTaskFailure;
        }

        OnRunTask?.Invoke(task);
        return Task.CompletedTask;
    }

    public static DsmException Refusal(string api = "SYNO.Core", string method = "set") =>
        new(DsmException.NoPermission, api, method, "DSM says the signed-in account is not allowed to do this.");

    public static DsmException SessionLost(string api = "SYNO.Core", string method = "get") =>
        new(106, api, method, "The DSM sign-in has timed out.");

    private void RequireSession(string api, string method)
    {
        if (!IsSignedIn)
        {
            throw new DsmException(119, api, method, "Not signed in to DSM. Run step 1 again.");
        }
    }
}
