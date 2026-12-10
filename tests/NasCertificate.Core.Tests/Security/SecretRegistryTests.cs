using NasCertificate.Core.Abstractions;
using NasCertificate.Core.Security;
using NasCertificate.Core.Tests.Fakes;

namespace NasCertificate.Core.Tests.Security;

public class SecretRegistryTests
{
    private readonly SecretRegistry _secrets = new();

    [Fact]
    public void A_registered_secret_is_removed_wherever_it_stands()
    {
        _secrets.Add(TestSecrets.Password);

        var line = _secrets.Scrub("sudo: password " + TestSecrets.Password + " rejected; tried " + TestSecrets.Password + " twice");

        Assert.Equal("sudo: password " + Redactor.Mask + " rejected; tried " + Redactor.Mask + " twice", line);
    }

    [Fact]
    public void A_password_has_no_shape_so_only_the_registry_catches_it()
    {
        var line = "The server echoed: " + TestSecrets.Password;

        Assert.Equal(line, Redactor.Redact(line));

        _secrets.Add(TestSecrets.Password);

        Assert.Equal("The server echoed: " + Redactor.Mask, _secrets.Clean(line));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void Nothing_in_gives_nothing_out(string? text)
    {
        _secrets.Add(TestSecrets.Password);

        Assert.Equal(string.Empty, _secrets.Scrub(text));
        Assert.Equal(string.Empty, _secrets.Clean(text));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("abc")]
    public void Something_too_short_to_be_a_secret_is_not_registered(string? value)
    {
        _secrets.Add(value);

        Assert.Equal("abc is the start of the alphabet", _secrets.Scrub("abc is the start of the alphabet"));
    }

    [Fact]
    public void The_longer_secret_wins_when_one_contains_the_other()
    {
        _secrets.Add("opensesame");
        _secrets.Add("opensesame-and-more");

        Assert.Equal("typed " + Redactor.Mask, _secrets.Scrub("typed opensesame-and-more"));
    }

    [Fact]
    public void A_secret_is_matched_exactly_as_it_was_typed()
    {
        _secrets.Add("OpenSesame");

        Assert.Equal("opensesame", _secrets.Scrub("opensesame"));
    }

    [Fact]
    public void A_removed_secret_is_no_longer_looked_for()
    {
        _secrets.Add("123456");
        _secrets.Remove("123456");
        _secrets.Remove(null);
        _secrets.Remove("never-registered");

        Assert.Equal("code 123456", _secrets.Scrub("code 123456"));
    }

    [Fact]
    public void Clearing_forgets_every_secret()
    {
        _secrets.Add(TestSecrets.Password);
        _secrets.Add("another secret");
        _secrets.Clear();

        Assert.Equal("another secret and " + TestSecrets.Password, _secrets.Scrub("another secret and " + TestSecrets.Password));
    }

    [Fact]
    public void Clean_removes_the_exact_values_first_and_then_what_merely_looks_secret()
    {
        _secrets.Add(TestSecrets.Password);

        var line = _secrets.Clean("login " + TestSecrets.Password + " with " + TestSecrets.JsonWebToken);

        Assert.Equal("login " + Redactor.Mask + " with " + Redactor.Mask, line);
    }

    // ----- the log that sits behind it -----------------------------------------------

    [Fact]
    public void The_redacting_log_removes_a_registered_secret_before_it_reaches_the_sink()
    {
        var sink = new RecordingLog();
        _secrets.Add(TestSecrets.Password);

        new RedactingAppLog(sink, _secrets).Write(LogLevel.Error, "SSH", "sudo said: " + TestSecrets.Password + " is wrong");

        var entry = Assert.Single(sink.Entries);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Equal("SSH", entry.Source);
        Assert.Equal("sudo said: " + Redactor.Mask + " is wrong", entry.Message);
    }

    [Fact]
    public void The_redacting_log_knows_a_secret_registered_after_it_was_created()
    {
        var sink = new RecordingLog();
        var log = new RedactingAppLog(sink, _secrets);

        _secrets.Add(TestSecrets.Password);
        log.Info("DSM", "echo " + TestSecrets.Password);

        Assert.DoesNotContain(TestSecrets.Password, sink.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_a_registry_the_redacting_log_still_masks_by_shape()
    {
        var sink = new RecordingLog();

        new RedactingAppLog(sink).Info("Cloudflare", "Authorization: Bearer " + TestSecrets.ApiToken);

        Assert.Equal("Authorization: Bearer " + Redactor.Mask, sink.Entries[0].Message);
    }

    [Fact]
    public void The_redacting_log_passes_an_ordinary_line_through_untouched()
    {
        var sink = new RecordingLog();
        _secrets.Add(TestSecrets.Password);

        new RedactingAppLog(sink, _secrets).Info("DSM", "List certificates: SYNO.Core.Certificate.CRT.list -> ok in 12 ms");

        Assert.Equal("List certificates: SYNO.Core.Certificate.CRT.list -> ok in 12 ms", sink.Entries[0].Message);
    }

    [Fact]
    public void The_composite_log_writes_to_every_target_in_turn()
    {
        var first = new RecordingLog();
        var second = new RecordingLog();
        var log = new CompositeAppLog(first, NullAppLog.Instance, second);

        log.Warning("Wizard", "something to know");

        Assert.Equal(first.Entries, second.Entries);
        Assert.Equal(LogLevel.Warning, Assert.Single(first.Entries).Level);
    }

    [Fact]
    public void Each_shorthand_writes_at_its_own_level()
    {
        var sink = new RecordingLog();

        sink.Trace("a", "1");
        sink.Info("a", "2");
        sink.Success("a", "3");
        sink.Warning("a", "4");
        sink.Error("a", "5");

        Assert.Equal(
            new[] { LogLevel.Trace, LogLevel.Info, LogLevel.Success, LogLevel.Warning, LogLevel.Error },
            sink.Entries.Select(entry => entry.Level));
        Assert.Equal(new[] { "1", "2", "3", "4", "5" }, sink.Entries.Select(entry => entry.Message));
    }
}
