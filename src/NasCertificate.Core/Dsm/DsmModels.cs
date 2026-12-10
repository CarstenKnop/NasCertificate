using System.Globalization;
using System.Text.RegularExpressions;

namespace NasCertificate.Core.Dsm;

/// <param name="Model">The model name, e.g. <c>DS920+</c>.</param>
/// <param name="VersionString">DSM's own description of its version, e.g. <c>DSM 7.2.2-72806</c>.</param>
public sealed partial record DsmInfo(string Model, string VersionString)
{
    /// <summary>The first number of the version: 7 for every DSM 7.x.</summary>
    public int MajorVersion =>
        Major().Match(VersionString) is { Success: true } match &&
        int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var major)
            ? major
            : 0;

    public string Display => (Model + " (" + VersionString + ")").Trim();

    [GeneratedRegex(@"(\d+)\.\d+")]
    private static partial Regex Major();
}

/// <param name="SshEnabled">True when the SSH service is switched on.</param>
/// <param name="SshPort">The port it listens on.</param>
public sealed record TerminalState(bool SshEnabled, int SshPort)
{
    public const int DefaultSshPort = 22;
}

/// <summary>One thing on the NAS that presents a certificate: DSM itself, a package, a file service.</summary>
/// <param name="DisplayName">The name DSM shows.</param>
/// <param name="Service">DSM's identifier of the service.</param>
/// <param name="Subscriber">Who owns it; <c>system</c> for DSM's own.</param>
/// <param name="Json">The entry exactly as DSM sent it. DSM wants it back unchanged when a service is moved.</param>
public sealed record DsmService(string DisplayName, string Service, string Subscriber, string Json)
{
    /// <summary>The DSM web interface itself.</summary>
    public bool IsDsmDesktop =>
        string.Equals(Service, "default", StringComparison.Ordinal) &&
        string.Equals(Subscriber, "system", StringComparison.Ordinal);
}

/// <summary>A certificate in DSM's own list (Control Panel, Security, Certificate).</summary>
public sealed record DsmCertificate(
    string Id,
    string Description,
    bool IsDefault,
    string Issuer,
    string CommonName,
    IReadOnlyList<string> AlternativeNames,
    DateTimeOffset? ValidTill,
    IReadOnlyList<DsmService> Services)
{
    /// <summary>What to call it in a sentence: its description, or the name it was issued for.</summary>
    public string Label => Description.Length > 0 ? Description : CommonName;
}

/// <summary>A task in DSM's Task Scheduler.</summary>
public sealed record DsmTask(int Id, string Name, string Owner, bool Enabled, string Type);

public sealed record DsmTaskDetail(int Id, string Name, string Owner, bool Enabled, string Script, int Hour, int Minute);

/// <summary>Reads the date format OpenSSL - and DSM, which uses it - prints: <c>Mar  5 12:00:00 2027 GMT</c>.</summary>
public static partial class OpenSslDate
{
    public static DateTimeOffset? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var normal = Spaces().Replace(text.Trim(), " ");

        return DateTimeOffset.TryParseExact(
            normal,
            ["MMM d HH:mm:ss yyyy 'GMT'", "MMM d HH:mm:ss yyyy"],
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var parsed)
            ? parsed
            : null;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
}

/// <summary>Why DSM did not let the person in.</summary>
public enum SignInFailure
{
    /// <summary>Nothing that speaks DSM's language answered at the address.</summary>
    NotDsm,

    WrongNameOrPassword,

    /// <summary>The account has two-factor sign-in; a six-digit code is needed.</summary>
    CodeRequired,

    CodeWrong,

    AccountDisabled,

    /// <summary>The account exists but may not sign in here.</summary>
    Denied,

    /// <summary>DSM has blocked this PC's address after too many failed attempts.</summary>
    AddressBlocked,

    /// <summary>The password has expired or must be changed before the next sign-in.</summary>
    PasswordMustChange,

    Other
}

public sealed class DsmSignInException(SignInFailure failure, string message) : Exception(message)
{
    public SignInFailure Failure { get; } = failure;
}

/// <summary>DSM answered a request with an error code.</summary>
public sealed class DsmException(int code, string api, string method, string message) : Exception(message)
{
    /// <summary>The API name is unknown to this DSM.</summary>
    public const int NoSuchApi = 102;

    public const int NoPermission = 105;

    public int Code { get; } = code;

    public string Api { get; } = api;

    public string Method { get; } = method;

    /// <summary>The signed-in session is gone: timed out, or ended from another place.</summary>
    public bool IsSessionLost => Code is 106 or 107 or 119;

    public bool IsNotPermitted => Code == NoPermission;

    internal static string Describe(int code) => code switch
    {
        100 => "DSM reported an unknown error.",
        101 => "DSM did not understand the request (a parameter is missing or wrong).",
        102 => "This DSM does not offer the function that was asked for.",
        103 => "This DSM does not offer the method that was asked for.",
        104 => "This DSM does not support the requested version of the function.",
        105 => "DSM says the signed-in account is not allowed to do this.",
        106 => "The DSM sign-in has timed out.",
        107 => "The DSM sign-in was ended because the same account signed in elsewhere.",
        119 => "DSM no longer knows the sign-in.",
        152 => "DSM wants the password confirmed before it makes this change.",
        4800 or 4801 or 4802 or 4803 => "DSM's Task Scheduler refused the task (code " + code.ToString(CultureInfo.InvariantCulture) + ").",
        _ => "DSM answered with error code " + code.ToString(CultureInfo.InvariantCulture) + "."
    };
}
