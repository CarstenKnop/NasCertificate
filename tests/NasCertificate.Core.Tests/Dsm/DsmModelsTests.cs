using NasCertificate.Core.Dsm;

namespace NasCertificate.Core.Tests.Dsm;

public class DsmModelsTests
{
    [Theory]
    [InlineData("DSM 7.2.2-72806", 7)]
    [InlineData("DSM 7.3-81180 Update 1", 7)]
    [InlineData("DSM 6.2.4-25556", 6)]
    [InlineData("DSM 10.0-90000", 10)]
    [InlineData("", 0)]
    [InlineData("unknown", 0)]
    public void The_major_version_is_the_first_number(string version, int expected)
    {
        Assert.Equal(expected, new DsmInfo("DS923+", version).MajorVersion);
    }

    [Fact]
    public void A_nas_is_shown_as_its_model_and_version()
    {
        Assert.Equal("DS923+ (DSM 7.2.2-72806)", new DsmInfo("DS923+", "DSM 7.2.2-72806").Display);
    }

    [Theory]
    [InlineData("default", "system", true)]
    [InlineData("default", "WebStation", false)]
    [InlineData("ftpd", "system", false)]
    public void The_dsm_desktop_is_the_systems_default_service(string service, string subscriber, bool expected)
    {
        Assert.Equal(expected, new DsmService("x", service, subscriber, "{}").IsDsmDesktop);
    }

    [Fact]
    public void A_certificate_is_called_by_its_description_or_else_by_its_name()
    {
        var certificate = new DsmCertificate("id", "My certificate", false, "issuer", "nas.example.com", [], null, []);

        Assert.Equal("My certificate", certificate.Label);
        Assert.Equal("nas.example.com", (certificate with { Description = string.Empty }).Label);
    }

    [Theory]
    [InlineData("Mar  5 12:00:00 2027 GMT", 2027, 3, 5, 12)]
    [InlineData("Mar 10 12:00:00 2027 GMT", 2027, 3, 10, 12)]
    [InlineData("  Dec 31 23:00:00 2026 GMT  ", 2026, 12, 31, 23)]
    [InlineData("Jan  1 00:00:00 2028", 2028, 1, 1, 0)]
    public void The_date_format_of_openssl_is_read_as_utc(string text, int year, int month, int day, int hour)
    {
        Assert.Equal(new DateTimeOffset(year, month, day, hour, 0, 0, TimeSpan.Zero), OpenSslDate.Parse(text));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("2027-03-05T12:00:00Z")]
    [InlineData("not a date")]
    public void Anything_else_is_no_date(string? text)
    {
        Assert.Null(OpenSslDate.Parse(text));
    }

    [Theory]
    [InlineData(106, true, false)]
    [InlineData(107, true, false)]
    [InlineData(119, true, false)]
    [InlineData(105, false, true)]
    [InlineData(101, false, false)]
    public void An_error_code_says_whether_the_session_is_gone_or_the_account_may_not(int code, bool sessionLost, bool notPermitted)
    {
        var failure = new DsmException(code, "SYNO.Core.Terminal", "get", DsmException.Describe(code));

        Assert.Equal(sessionLost, failure.IsSessionLost);
        Assert.Equal(notPermitted, failure.IsNotPermitted);
        Assert.Equal(code, failure.Code);
    }

    [Theory]
    [InlineData(105, "not allowed")]
    [InlineData(106, "timed out")]
    [InlineData(152, "password confirmed")]
    [InlineData(4800, "Task Scheduler refused the task (code 4800)")]
    [InlineData(9999, "error code 9999")]
    public void Every_error_code_has_a_sentence(int code, string expected)
    {
        Assert.Contains(expected, DsmException.Describe(code), StringComparison.Ordinal);
    }
}
