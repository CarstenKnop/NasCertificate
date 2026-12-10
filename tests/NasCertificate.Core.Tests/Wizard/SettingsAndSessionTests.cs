using NasCertificate.Core.Abstractions;
using NasCertificate.Core.Nas;
using NasCertificate.Core.Net;
using NasCertificate.Core.Tests.Fakes;
using NasCertificate.Core.Wizard;

namespace NasCertificate.Core.Tests.Wizard;

public sealed class SettingsAndSessionTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "nas-certificate-tests-" + Guid.NewGuid().ToString("N"));
    private readonly RecordingLog _log = new();

    private string FilePath => Path.Combine(_folder, "settings.json");

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private JsonSettingsStore Store(string? path = null) => new(path ?? FilePath, _log);

    private static WizardSettings Sample() =>
        new()
        {
            NasAddress = "192.0.2.10:5001",
            Account = "alex",
            HomeName = "nas-lan.example.com",
            ApprovedName = "nas-lan.example.com",
            ZoneId = Home.ZoneId,
            RecordName = "nas-lan.example.com",
            PinnedCertificates = [Certs.Sha('1'), Certs.Sha('2')],
            SshHostKey = FakeNas.HostKey,
            SshEnabledByWizard = true,
            PreviousDefaultCertificate = "synology"
        };

    // ----- the settings file ---------------------------------------------------------

    [Fact]
    public void What_was_saved_is_what_is_loaded()
    {
        Store().Save(Sample());

        var loaded = Store().Load();

        Assert.Equal("192.0.2.10:5001", loaded.NasAddress);
        Assert.Equal("alex", loaded.Account);
        Assert.Equal("nas-lan.example.com", loaded.HomeName);
        Assert.Equal("nas-lan.example.com", loaded.ApprovedName);
        Assert.Equal(Home.ZoneId, loaded.ZoneId);
        Assert.Equal("nas-lan.example.com", loaded.RecordName);
        Assert.Equal(new[] { Certs.Sha('1'), Certs.Sha('2') }, loaded.PinnedCertificates);
        Assert.Equal(FakeNas.HostKey, loaded.SshHostKey);
        Assert.True(loaded.SshEnabledByWizard);
        Assert.Equal("synology", loaded.PreviousDefaultCertificate);
        Assert.Empty(_log.Entries);
    }

    [Fact]
    public void Without_a_file_the_defaults_are_used_and_nothing_is_created()
    {
        var loaded = Store().Load();

        Assert.Equal(string.Empty, loaded.NasAddress);
        Assert.Equal(string.Empty, loaded.Account);
        Assert.Equal(string.Empty, loaded.HomeName);
        Assert.Equal(string.Empty, loaded.ApprovedName);
        Assert.Empty(loaded.PinnedCertificates);
        Assert.False(loaded.SshEnabledByWizard);
        Assert.False(Directory.Exists(_folder));
        Assert.Empty(_log.Entries);
    }

    [Theory]
    [InlineData("this is not json")]
    [InlineData("{ \"HomeName\": ")]
    [InlineData("[1, 2, 3]")]
    [InlineData("{ \"SshEnabledByWizard\": \"perhaps\" }")]
    [InlineData("")]
    public void A_damaged_file_means_defaults_and_a_warning_not_a_crash(string content)
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(FilePath, content);

        var loaded = Store().Load();

        Assert.Equal(string.Empty, loaded.HomeName);
        Assert.False(loaded.SshEnabledByWizard);

        var entry = Assert.Single(_log.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains("could not be read", entry.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_holding_json_null_means_defaults()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(FilePath, "null");

        Assert.Equal(string.Empty, Store().Load().HomeName);
    }

    [Fact]
    public void A_file_from_another_version_keeps_what_it_has_and_gets_defaults_for_the_rest()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(FilePath, "{ \"HomeName\": \"nas-lan.example.com\", \"SomethingRemoved\": 42 }");

        var loaded = Store().Load();

        Assert.Equal("nas-lan.example.com", loaded.HomeName);
        Assert.Equal(string.Empty, loaded.ApprovedName);
        Assert.Empty(loaded.PinnedCertificates);
        Assert.Empty(_log.Entries);
    }

    [Fact]
    public void Saving_creates_the_folder_when_it_is_not_there_yet()
    {
        var path = Path.Combine(_folder, "nested", "deeper", "settings.json");

        Store(path).Save(Sample());

        Assert.True(File.Exists(path));
        Assert.Equal("nas-lan.example.com", Store(path).Load().HomeName);
    }

    [Fact]
    public void Saving_again_replaces_what_was_there()
    {
        Store().Save(Sample());

        var changed = Sample();
        changed.HomeName = "storage.example.org";
        changed.ApprovedName = string.Empty;
        changed.SshEnabledByWizard = false;
        Store().Save(changed);

        var loaded = Store().Load();
        Assert.Equal("storage.example.org", loaded.HomeName);
        Assert.Equal(string.Empty, loaded.ApprovedName);
        Assert.False(loaded.SshEnabledByWizard);
    }

    [Fact]
    public void The_file_is_readable_json_with_one_entry_per_setting_and_no_place_for_a_secret()
    {
        Store().Save(Sample());

        var text = File.ReadAllText(FilePath);
        var names = Json.Parse(text).EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal).ToArray();

        Assert.Contains('\n', text);
        Assert.Equal(
            new[]
            {
                "Account", "ApprovedName", "HomeName", "NasAddress", "PinnedCertificates", "PreviousDefaultCertificate",
                "RecordName", "SshEnabledByWizard", "SshHostKey", "ZoneId"
            },
            names);
        Assert.DoesNotContain(names, name => name.Contains("Password", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(names, name => name.Contains("Token", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void A_file_that_cannot_be_written_is_reported_and_does_not_stop_the_wizard()
    {
        Directory.CreateDirectory(_folder);

        // A folder stands where the file should be, so writing fails.
        Directory.CreateDirectory(FilePath);

        Store().Save(Sample());

        var entry = Assert.Single(_log.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains("could not be saved", entry.Message, StringComparison.Ordinal);
    }

    // ----- the session ---------------------------------------------------------------

    [Fact]
    public void The_address_for_the_browser_is_the_home_name_on_dsms_https_port()
    {
        var session = new SetupSession { HomeName = Home.Name };

        Assert.Equal("https://nas-lan.example.com:5001", session.HomeUrl);

        session.Endpoint = new NasEndpoint("192.0.2.10", 5443);

        Assert.Equal("https://nas-lan.example.com:5443", session.HomeUrl);
    }

    [Fact]
    public void Asking_for_something_an_earlier_step_has_not_found_yet_says_which_step_to_run()
    {
        var session = new SetupSession();

        Assert.Contains("step 1", Assert.Throws<NeedsYouException>(() => session.RequireEndpoint()).Message, StringComparison.Ordinal);
        Assert.Contains("step 1", Assert.Throws<NeedsYouException>(() => session.RequireNasIp()).Message, StringComparison.Ordinal);
        Assert.Contains("step 2", Assert.Throws<NeedsYouException>(() => session.RequireHomeName()).Message, StringComparison.Ordinal);
        Assert.Contains("sign in again", Assert.Throws<NeedsYouException>(() => session.RequirePassword()).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void What_is_there_is_handed_out()
    {
        var session = new SetupSession
        {
            Endpoint = Home.Endpoint,
            NasIp = Home.Nas,
            HomeName = Home.Name,
            Password = TestSecrets.Password
        };

        Assert.Equal(Home.Endpoint, session.RequireEndpoint());
        Assert.Equal(Home.Nas, session.RequireNasIp());
        Assert.Equal(Home.Name, session.RequireHomeName());
        Assert.Equal(TestSecrets.Password, session.RequirePassword());
    }

    [Fact]
    public void A_change_and_a_reminder_are_noted_once_however_often_a_step_runs()
    {
        var session = new SetupSession();

        session.RecordChange("Created the record.", "Delete it.");
        session.RecordChange("Created the record.", "Delete it.");
        session.RecordChange("Installed the client.", "Remove the folder.");
        session.Remind("SSH is still on.");
        session.Remind("SSH is still on.");

        Assert.Equal(
            new[] { new ChangeRecord("Created the record.", "Delete it."), new ChangeRecord("Installed the client.", "Remove the folder.") },
            session.Changes);
        Assert.Equal(new[] { "SSH is still on." }, session.Reminders);
    }

    // ----- the way back --------------------------------------------------------------

    [Fact]
    public void The_undo_guide_gives_dsm_its_certificate_back_before_anything_is_removed()
    {
        var guide = UndoGuide.For(Home.Name, "synology");

        Assert.Equal(
            new[]
            {
                "The renewal task",
                "The certificate in DSM",
                "The certificate client on the NAS, with the stored Cloudflare token",
                "The DNS record",
                "The Cloudflare API token",
                "What this PC remembers"
            },
            guide.Select(item => item.What));

        Assert.Contains("\"NAS Certificate renewal\"", guide[0].How, StringComparison.Ordinal);
        Assert.Contains("the certificate DSM used before (\"synology\")", guide[1].How, StringComparison.Ordinal);
        Assert.Contains("\"NAS Certificate - nas-lan.example.com\"", guide[1].How, StringComparison.Ordinal);
        Assert.Contains("sudo rm -rf " + AcmeSh.Home, guide[2].How, StringComparison.Ordinal);
        Assert.Contains("switch SSH off again", guide[2].How, StringComparison.Ordinal);
        Assert.Contains("delete the A record nas-lan.example.com", guide[3].How, StringComparison.Ordinal);
        Assert.Contains("API Tokens", guide[4].How, StringComparison.Ordinal);
        Assert.Contains("%LOCALAPPDATA%", guide[5].How, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Without_a_remembered_name_the_guide_still_says_what_to_do(string? previous)
    {
        var guide = UndoGuide.For(Home.Name, previous);

        Assert.Contains("select the certificate DSM used before, choose", guide[1].How, StringComparison.Ordinal);
    }
}
