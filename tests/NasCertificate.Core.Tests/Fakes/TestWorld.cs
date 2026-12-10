using NasCertificate.Core.Cloudflare;
using NasCertificate.Core.Dsm;
using NasCertificate.Core.Nas;
using NasCertificate.Core.Net;
using NasCertificate.Core.Security;
using NasCertificate.Core.Wizard;
using NasCertificate.Core.Wizard.Steps;

namespace NasCertificate.Core.Tests.Fakes;

/// <summary>
/// Everything a step talks to, made up and wired together the way the real pieces hang
/// together: the deploy hook on the NAS adds the certificate to DSM, DSM's default
/// certificate decides what a browser is shown, a record created at Cloudflare shows up in
/// public DNS, and starting the scheduled task leaves a line in the NAS's record of runs.
/// </summary>
public sealed class TestWorld
{
    public TestWorld()
    {
        Access = new NasAccess(Dsm, Nas, Settings, Timeline, Log);

        Nas.SshIsOn = () => Dsm.Terminal.SshEnabled;

        Nas.OnDeployed = () =>
        {
            Dsm.Import(Description, Home.Name, Nas.CertificateEnd);
            DeployedSha = Nas.CertificateSha;
        };

        Nas.OnSshOffScheduled = () => Dsm.Terminal = Dsm.Terminal with { SshEnabled = false };

        Nas.OnTaskCreated = (_, _) => Dsm.AddTask(RenewalStep.TaskName, NasScripts.RenewalTask, RenewalStep.Hour, RenewalStep.MinuteFor(Home.Name));

        Dsm.OnRunTask = _ => Nas.RecordRun(Nas.CronExit);

        Probe.Serve = (_, serverName) =>
            Dsm.Default?.Description == Description
                ? Certs.LetsEncrypt(Home.Name, DeployedSha, askedByName: serverName == Home.Name)
                : Certs.SelfSigned();

        Cloudflare.OnPublished = record =>
        {
            Dns.WithAddress(record.Name, record.Content);
            Resolver.Knows(record.Name, System.Net.IPAddress.Parse(record.Content));
        };

        Dns.WithCloudflareZone(Home.Zone);
    }

    public static string Description => AcmeSh.CertificateDescription(Home.Name);

    public FakeTimeline Timeline { get; } = new();

    public RecordingLog Log { get; } = new();

    public SecretRegistry Secrets { get; } = new();

    public MemorySettingsStore Settings { get; } = new();

    public NasTrust Trust { get; } = new();

    public FakeDsm Dsm { get; } = new();

    public FakeNas Nas { get; } = new();

    public FakeProbe Probe { get; } = new();

    public FakeResolver Resolver { get; } = new();

    public FakeDnsLookup Dns { get; } = new();

    public FakeCloudflare Cloudflare { get; } = new();

    public SetupSession Session { get; } = new();

    public RecordingReporter Report { get; } = new();

    public NasAccess Access { get; }

    /// <summary>The fingerprint of the certificate DSM was last handed.</summary>
    public string DeployedSha { get; set; } = string.Empty;

    // ----- the steps -----------------------------------------------------------------

    public ConnectStep Connect => new(Dsm, Probe, Resolver, Trust, Settings, Secrets);

    public NameStep NameStep => new(Dns, Trust, Settings);

    public RecordStep Record => new(Cloudflare, Dns, Settings, Timeline, Secrets);

    public PrepareStep Prepare => new(Access);

    public IssueStep Issue => new(Access, Settings, Secrets);

    public InstallStep Install => new(Access, Dsm, Probe, Settings, Timeline);

    public RenewalStep Renewal => new(Access, Dsm, Probe, Timeline);

    public FinishStep Finish => new(Access, Dsm, Probe, Resolver, Settings, Timeline);

    public IReadOnlyList<ISetupStep> AllSteps => [Connect, NameStep, Record, Prepare, Issue, Install, Renewal, Finish];

    public Task<StepResult> RunAsync(ISetupStep step) => step.RunAsync(Session, Report, TestContext.Current.CancellationToken);

    // ----- where a run stands, as the earlier steps leave it -------------------------

    /// <summary>What the person types in step 1.</summary>
    public TestWorld Typed()
    {
        Session.NasAddressInput = Home.Nas.ToString();
        Session.AccountInput = Home.Account;
        Session.Password = TestSecrets.Password;
        return this;
    }

    /// <summary>After step 1: signed in, the NAS known.</summary>
    public TestWorld Connected()
    {
        Typed();

        Dsm.IsSignedIn = true;

        Session.Endpoint = Home.Endpoint;
        Session.NasIp = Home.Nas;
        Session.Account = Home.Account;
        Session.Info = Dsm.Info;
        Session.CertificateAtStart = Certs.SelfSigned();

        Trust.Pin(Certs.SelfSigned().Sha256);
        Settings.With(saved =>
        {
            saved.NasAddress = Home.Nas + ":5001";
            saved.Account = Home.Account;
            saved.PinnedCertificates = [Certs.SelfSigned().Sha256];
        });

        return this;
    }

    /// <summary>After step 2: the name checked and the plan approved.</summary>
    public TestWorld Named()
    {
        Connected();

        Session.HomeNameInput = Home.Name;
        Session.HomeName = Home.Name;
        Session.Zone = Home.ZoneInfo;
        Session.ChangesApproved = true;
        Session.ApprovalIsFor = Home.Name;

        Trust.HomeName = Home.Name;
        Settings.With(saved =>
        {
            saved.HomeName = Home.Name;
            saved.ApprovedName = Home.Name;
        });

        return this;
    }

    /// <summary>After step 3: the record exists and public DNS shows it.</summary>
    public TestWorld Recorded()
    {
        Named();

        Cloudflare.Add("A", Home.Name, Home.Nas.ToString(), proxied: false, HomeRecord.Comment);
        Dns.WithAddress(Home.Name, Home.Nas.ToString());
        Resolver.Knows(Home.Name, Home.Nas);

        Session.ZoneId = Home.ZoneId;
        Settings.With(saved =>
        {
            saved.ZoneId = Home.ZoneId;
            saved.RecordName = Home.Name;
        });

        return this;
    }

    /// <summary>After step 4: the certificate client is installed. SSH is as the test sets it.</summary>
    public TestWorld Prepared()
    {
        Recorded();
        Nas.WithClient();
        return this;
    }

    /// <summary>After step 5: the NAS holds a certificate and the token.</summary>
    public TestWorld Issued()
    {
        Prepared();
        Nas.WithCertificate(TestSecrets.ApiToken);
        return this;
    }

    /// <summary>After step 6: DSM has the certificate and presents it.</summary>
    public TestWorld Installed()
    {
        Issued();

        Nas.DeployHook = "synology_dsm";
        Nas.UsesTemporaryAdministrator = true;
        Nas.ConfiguredTarget = new DeployTarget("http", "localhost", 5000);
        Nas.OnDeployed!();

        var ours = Dsm.Find(Description)!;
        var old = Dsm.Certificates.Single(certificate => certificate.Id == FakeDsm.OldCertificateId);

        Dsm.Certificates.Clear();
        Dsm.Certificates.Add(old with { IsDefault = false, Services = [] });
        Dsm.Certificates.Add(ours with { IsDefault = true, Services = [FakeDsm.Desktop, FakeDsm.Ftps] });

        Settings.With(saved => saved.PreviousDefaultCertificate = "synology");

        return this;
    }

    /// <summary>After step 7: the task exists.</summary>
    public TestWorld Scheduled()
    {
        Installed();
        Dsm.AddTask(RenewalStep.TaskName, NasScripts.RenewalTask, RenewalStep.Hour, RenewalStep.MinuteFor(Home.Name));
        return this;
    }

    /// <summary>The wizard switched SSH on earlier in this run and holds an open shell.</summary>
    public async Task<TestWorld> WithShellOpenedByTheWizardAsync()
    {
        Dsm.Terminal = Dsm.Terminal with { SshEnabled = false };
        await Access.EnsureShellAsync(Session, new RecordingReporter(), TestContext.Current.CancellationToken);
        return this;
    }

    /// <summary>SSH was on before the wizard came along.</summary>
    public TestWorld WithSshAlreadyOn()
    {
        Dsm.Terminal = Dsm.Terminal with { SshEnabled = true };
        return this;
    }

    public DsmCertificate? Ours => Dsm.Find(Description);
}
