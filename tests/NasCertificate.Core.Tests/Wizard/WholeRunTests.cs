using System.Text.Json;
using NasCertificate.Core.Abstractions;
using NasCertificate.Core.Cloudflare;
using NasCertificate.Core.Nas;
using NasCertificate.Core.Tests.Fakes;
using NasCertificate.Core.Wizard;

namespace NasCertificate.Core.Tests.Wizard;

/// <summary>
/// The eight real steps, run by the real engine against a made-up NAS, DSM, Cloudflare and
/// DNS - driven the way the window drives them: run, give what is asked for, run again.
/// </summary>
public class WholeRunTests
{
    private readonly TestWorld _world = new();
    private readonly List<StepActivity> _activities = [];
    private readonly List<StepStatus> _statuses = [];

    /// <summary>The record somebody else made, for the name the public site lives at.</summary>
    private readonly CloudflareRecord _publicSite;

    public WholeRunTests()
    {
        _publicSite = _world.Cloudflare.Add("A", "nas.example.com", Home.Public.ToString(), proxied: true);
        _world.Dns.WithAddress("nas.example.com", Home.Public.ToString());
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private WizardEngine Engine(SetupSession session)
    {
        // The log is wrapped the way the application wraps it.
        var engine = new WizardEngine(_world.AllSteps, session, new RedactingAppLog(_world.Log, _world.Secrets), _world.Timeline, _world.Secrets);

        engine.Activity += _activities.Add;
        engine.StatusChanged += _statuses.Add;

        return engine;
    }

    private static StepState[] States(WizardEngine engine) => [.. engine.Steps.Select(step => engine.StatusOf(step.Id).State)];

    /// <summary>Runs the wizard from nothing to the end, answering each question as a person would.</summary>
    private async Task<WizardEngine> FirstRunAsync()
    {
        _world.Typed();
        _world.Session.HomeNameInput = Home.Name;

        var engine = Engine(_world.Session);

        await engine.RunAsync(Ct);
        Assert.Equal(StepState.NeedsInput, engine.StatusOf(StepIds.Name).State);

        _world.Session.ChangesApproved = true;

        await engine.RunAsync(Ct);
        Assert.Equal(StepState.NeedsInput, engine.StatusOf(StepIds.Record).State);

        _world.Session.CloudflareToken = TestSecrets.ApiToken;

        await engine.RunAsync(Ct);

        return engine;
    }

    /// <summary>Starts the application again: a new session, filled from what was saved, and the password typed once more.</summary>
    private SetupSession SessionOfALaterStart()
    {
        var saved = _world.Settings.Current;

        return new SetupSession
        {
            NasAddressInput = saved.NasAddress,
            AccountInput = saved.Account,
            HomeNameInput = saved.HomeName,
            Password = TestSecrets.Password
        };
    }

    [Fact]
    public async Task Nothing_is_changed_anywhere_before_the_person_has_approved_the_plan()
    {
        _world.Typed();
        _world.Session.HomeNameInput = Home.Name;

        var engine = Engine(_world.Session);
        await engine.RunAsync(Ct);

        Assert.Equal(StepState.Done, engine.StatusOf(StepIds.Connect).State);
        Assert.Equal(StepState.NeedsInput, engine.StatusOf(StepIds.Name).State);
        Assert.Equal(StepState.Pending, engine.StatusOf(StepIds.Record).State);

        Assert.Empty(_world.Cloudflare.Calls);
        Assert.Empty(_world.Nas.Logins);
        Assert.False(_world.Dsm.Terminal.SshEnabled);
        Assert.Empty(_world.Session.Changes);
        Assert.DoesNotContain(_world.Dsm.Calls, call => call is "SshOn" or "SetDefault" or "MoveServices" or "CreateTask");
    }

    [Fact]
    public async Task The_whole_set_up_runs_to_the_end()
    {
        var engine = await FirstRunAsync();

        Assert.All(States(engine), state => Assert.Equal(StepState.Done, state));
        Assert.True(engine.IsComplete);

        // Cloudflare: one new record, DNS only, pointing home.
        var record = _world.Cloudflare.Records.Single(candidate => candidate.Name == Home.Name);
        Assert.Equal("A", record.Type);
        Assert.Equal(Home.Nas.ToString(), record.Content);
        Assert.False(record.Proxied);
        Assert.True(HomeRecord.IsOurs(record));

        // The NAS: client, certificate, token, hook.
        Assert.Equal(AcmeSh.Version, _world.Nas.AcmeVersion);
        Assert.True(_world.Nas.CertificateValid);
        Assert.Equal("synology_dsm", _world.Nas.DeployHook);
        Assert.True(_world.Nas.UsesTemporaryAdministrator);
        Assert.Equal(
            new[] { ScriptKind.Install, ScriptKind.Issue, ScriptKind.Deploy },
            _world.Nas.Kinds.Where(kind => kind is ScriptKind.Install or ScriptKind.Issue or ScriptKind.Deploy or ScriptKind.SaveToken or ScriptKind.ForceRenewal));

        // DSM: the certificate is the default and serves DSM itself; the task exists.
        Assert.True(_world.Ours!.IsDefault);
        Assert.Contains(FakeDsm.Desktop, _world.Ours.Services);
        Assert.Equal(UndoGuide.TaskName, Assert.Single(_world.Dsm.Tasks).Name);
        Assert.Equal(0, _world.Session.LastRenewalRun?.ExitCode);

        // Left as found.
        Assert.False(_world.Dsm.Terminal.SshEnabled);
        Assert.False(_world.Settings.Current.SshEnabledByWizard);
        Assert.False(_world.Dsm.IsSignedIn);
        Assert.Null(_world.Session.Shell);

        // Proven by name, and the way back written down.
        Assert.True(_world.Session.CertificateAtEnd!.IsTrusted);
        Assert.Equal(Home.Url, _world.Session.HomeUrl);
        Assert.Equal(6, _world.Session.Undo.Count);
        Assert.Empty(_world.Session.Reminders);

        Assert.Contains(_world.Log.Entries, entry => entry.Level == LogLevel.Success && entry.Message == "Every step is complete.");
    }

    [Fact]
    public async Task Every_change_of_the_run_is_listed_with_the_way_to_take_it_back()
    {
        await FirstRunAsync();

        var changes = _world.Session.Changes.Select(change => change.What).ToArray();

        Assert.Equal(8, changes.Length);
        Assert.StartsWith("Created the DNS record nas-lan.example.com", changes[0], StringComparison.Ordinal);
        Assert.StartsWith("Switched on SSH on the NAS", changes[1], StringComparison.Ordinal);
        Assert.StartsWith("Installed the certificate client acme.sh", changes[2], StringComparison.Ordinal);
        Assert.StartsWith("Stored your Cloudflare API token on the NAS", changes[3], StringComparison.Ordinal);
        Assert.StartsWith("Let's Encrypt issued a certificate", changes[4], StringComparison.Ordinal);
        Assert.StartsWith("Added the certificate to DSM", changes[5], StringComparison.Ordinal);
        Assert.StartsWith("Made \"NAS Certificate - nas-lan.example.com\" DSM's default certificate", changes[6], StringComparison.Ordinal);
        Assert.StartsWith("Created the scheduled task", changes[7], StringComparison.Ordinal);
        Assert.All(_world.Session.Changes, change => Assert.NotEmpty(change.Undo));
    }

    [Fact]
    public async Task No_password_and_no_token_is_left_in_memory_in_the_settings_the_log_or_on_screen()
    {
        await FirstRunAsync();

        Assert.Null(_world.Session.Password);
        Assert.Null(_world.Session.CloudflareToken);
        Assert.Null(_world.Session.SignInCode);

        var settings = JsonSerializer.Serialize(_world.Settings.Current);
        var onScreen = string.Join("\n", _activities.Select(activity => activity.Message).Concat(_statuses.Select(status => status.Message)));

        foreach (var secret in new[] { TestSecrets.Password, TestSecrets.ApiToken })
        {
            Assert.DoesNotContain(secret, settings, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, _world.Log.Text, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, onScreen, StringComparison.Ordinal);
        }

        Assert.DoesNotContain("PRIVATE KEY", _world.Log.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("BEGIN CERTIFICATE", _world.Log.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_token_reaches_the_nas_in_one_script_and_the_password_in_none()
    {
        await FirstRunAsync();

        Assert.Equal(
            new[] { ScriptKind.Issue },
            _world.Nas.Scripts.Where(script => script.Text.Contains(TestSecrets.ApiToken, StringComparison.Ordinal)).Select(script => script.Kind));

        Assert.DoesNotContain(_world.Nas.Scripts, script => script.Text.Contains(TestSecrets.Password, StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_record_of_the_public_name_is_exactly_as_it_was()
    {
        await FirstRunAsync();

        Assert.Contains(_publicSite, _world.Cloudflare.Records);
        Assert.Equal(2, _world.Cloudflare.Records.Count);
        Assert.DoesNotContain("Update", _world.Cloudflare.Calls);
        Assert.Equal(1, _world.Cloudflare.Calls.Count(call => call == "Create"));
    }

    [Fact]
    public async Task The_public_name_itself_is_refused_before_cloudflare_is_asked_anything()
    {
        _world.Typed();
        _world.Session.HomeNameInput = "nas.example.com";
        _world.Session.ChangesApproved = true;
        _world.Session.ApprovalIsFor = "nas.example.com";
        _world.Session.CloudflareToken = TestSecrets.ApiToken;

        var engine = Engine(_world.Session);
        await engine.RunAsync(Ct);

        Assert.Equal(StepState.NeedsInput, engine.StatusOf(StepIds.Name).State);
        Assert.Contains("nas.example.com is already in use", engine.StatusOf(StepIds.Name).Message, StringComparison.Ordinal);
        Assert.Equal(StepState.Pending, engine.StatusOf(StepIds.Record).State);

        Assert.Empty(_world.Cloudflare.Calls);
        Assert.Equal(_publicSite, Assert.Single(_world.Cloudflare.Records));
    }

    [Fact]
    public async Task Even_past_the_name_check_the_public_names_record_is_refused_and_left_alone()
    {
        // As if public DNS had not shown the record: the name check lets the name through,
        // and the look at Cloudflare itself has to stop it.
        var world = new TestWorld().Connected();
        var foreign = world.Cloudflare.Add("A", "nas.example.com", Home.Public.ToString(), proxied: true);

        world.Session.HomeNameInput = "nas.example.com";
        world.Session.ChangesApproved = true;
        world.Session.ApprovalIsFor = "nas.example.com";
        world.Session.CloudflareToken = TestSecrets.ApiToken;

        var engine = new WizardEngine(world.AllSteps, world.Session, world.Log, world.Timeline, world.Secrets);
        await engine.RunAsync(Ct);

        Assert.Equal(StepState.Done, engine.StatusOf(StepIds.Name).State);
        Assert.Equal(StepState.Failed, engine.StatusOf(StepIds.Record).State);
        Assert.Contains("this wizard did not create", engine.StatusOf(StepIds.Record).Message, StringComparison.Ordinal);
        Assert.Equal(StepState.Pending, engine.StatusOf(StepIds.Prepare).State);

        Assert.Equal(foreign, Assert.Single(world.Cloudflare.Records));
        Assert.Empty(world.Nas.Logins);
    }

    [Fact]
    public async Task A_second_run_finds_everything_in_place_asks_for_no_token_and_changes_nothing()
    {
        await FirstRunAsync();

        var records = _world.Cloudflare.Records.ToArray();
        var certificates = _world.Dsm.Certificates.ToArray();
        var tasks = _world.Dsm.Tasks.ToArray();
        var certificate = _world.Nas.CertificateSha;
        var cloudflareCalls = _world.Cloudflare.Calls.Count;
        var scripts = _world.Nas.Scripts.Count;
        var dsmCalls = _world.Dsm.Calls.Count;

        var session = SessionOfALaterStart();
        var engine = Engine(session);

        await engine.RunAsync(Ct);

        Assert.All(States(engine), state => Assert.Equal(StepState.Done, state));

        Assert.Equal(cloudflareCalls, _world.Cloudflare.Calls.Count);
        Assert.Equal(records, _world.Cloudflare.Records);
        Assert.Equal(certificates, _world.Dsm.Certificates);
        Assert.Equal(tasks, _world.Dsm.Tasks);
        Assert.Equal(certificate, _world.Nas.CertificateSha);

        var newScripts = _world.Nas.Scripts.Skip(scripts).Select(script => script.Kind).Distinct();
        Assert.All(newScripts, kind => Assert.Contains(kind, new[] { ScriptKind.Inspect, ScriptKind.ReadLastRun, ScriptKind.RemoveTemporaryAdministrator }));

        var newCalls = _world.Dsm.Calls.Skip(dsmCalls).ToArray();
        Assert.DoesNotContain(newCalls, call => call is "SetDefault" or "MoveServices" or "CreateTask" or "UpdateTask");

        // The one thing a later run does: it borrows SSH for its look at the NAS, and gives it back.
        Assert.StartsWith("Switched on SSH on the NAS", Assert.Single(session.Changes).What, StringComparison.Ordinal);
        Assert.False(_world.Dsm.Terminal.SshEnabled);
        Assert.False(_world.Settings.Current.SshEnabledByWizard);

        Assert.False(session.TokenRequired);
        Assert.Null(session.Password);
        Assert.EndsWith("Nothing had to be changed.", engine.StatusOf(StepIds.Record).Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_run_that_was_closed_half_way_is_finished_by_the_next_one()
    {
        _world.Typed();
        _world.Session.HomeNameInput = Home.Name;
        _world.Session.ChangesApproved = true;
        _world.Session.ApprovalIsFor = Home.Name;
        _world.Session.CloudflareToken = TestSecrets.ApiToken;

        // The first run gets as far as a refusal by Let's Encrypt, and the window is closed.
        _world.Nas.IssueExit = 1;
        _world.Nas.IssueSays.Add("urn:ietf:params:acme:error:rateLimited: too many certificates already issued");

        var first = Engine(_world.Session);
        await first.RunAsync(Ct);

        Assert.Equal(StepState.Failed, first.StatusOf(StepIds.Issue).State);
        Assert.True(_world.Dsm.Terminal.SshEnabled);
        Assert.True(_world.Settings.Current.SshEnabledByWizard);

        await NasAccess.DropShellAsync(_world.Session);
        await _world.Dsm.SignOutAsync(Ct);

        // Later: the pause is over. The token has to be pasted again - this PC never kept it.
        _world.Nas.IssueExit = 0;
        _world.Nas.IssueSays.Clear();

        var session = SessionOfALaterStart();
        var second = Engine(session);

        await second.RunAsync(Ct);

        Assert.Equal(StepState.Done, second.StatusOf(StepIds.Record).State);
        Assert.Equal(StepState.Done, second.StatusOf(StepIds.Prepare).State);
        Assert.Equal(StepState.NeedsInput, second.StatusOf(StepIds.Issue).State);
        Assert.True(session.TokenRequired);

        session.CloudflareToken = TestSecrets.ApiToken;
        await second.RunAsync(Ct);

        Assert.All(States(second), state => Assert.Equal(StepState.Done, state));
        Assert.Equal(1, _world.Nas.Count(ScriptKind.Install));
        Assert.Equal(1, _world.Cloudflare.Calls.Count(call => call == "Create"));

        // SSH was switched on by the first run; the second one still knows and switches it off.
        Assert.False(_world.Dsm.Terminal.SshEnabled);
        Assert.False(_world.Settings.Current.SshEnabledByWizard);
    }
}
