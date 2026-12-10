namespace NasCertificate.Core.Nas;

/// <summary>What a script on the NAS left behind: its exit code and every line it printed.</summary>
/// <param name="ExitCode">The script's exit code; -1 when the NAS did not report one.</param>
/// <param name="Lines">Standard output and standard error together, in order.</param>
public sealed record ShellResult(int ExitCode, IReadOnlyList<string> Lines)
{
    /// <summary>Lines of the form <c>@@key=value</c> are the script's answers to the wizard.</summary>
    public const string Prefix = "@@";

    /// <summary>Printed by every script as its last act: without it the script did not run to its end.</summary>
    public const string Completed = "done";

    public bool RanToEnd => Has(Completed);

    public bool Has(string key) => Lines.Any(line => IsKey(line, key));

    /// <summary>The value of the last <c>@@key=value</c> line, or null.</summary>
    public string? Value(string key)
    {
        for (var i = Lines.Count - 1; i >= 0; i--)
        {
            if (TryRead(Lines[i], key, out var value))
            {
                return value;
            }
        }

        return null;
    }

    public IReadOnlyList<string> Values(string key)
    {
        var values = new List<string>();

        foreach (var line in Lines)
        {
            if (TryRead(line, key, out var value))
            {
                values.Add(value);
            }
        }

        return values;
    }

    public int? Number(string key) =>
        int.TryParse(Value(key), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var number)
            ? number
            : null;

    /// <summary>What the script said in words: everything that is not an answer line.</summary>
    public IEnumerable<string> Narrative => Lines.Where(line => !IsAnswer(line) && line.Trim().Length > 0);

    /// <summary>The last few things the script said, for an error message.</summary>
    public string Tail(int count = 4) => string.Join(" | ", Narrative.TakeLast(count).Select(line => line.Trim()));

    public static bool IsAnswer(string line) => line.StartsWith(Prefix, StringComparison.Ordinal);

    private static bool IsKey(string line, string key) =>
        TryRead(line, key, out _) || string.Equals(line, Prefix + key, StringComparison.Ordinal);

    private static bool TryRead(string line, string key, out string value)
    {
        value = string.Empty;

        if (!line.StartsWith(Prefix, StringComparison.Ordinal) ||
            line.Length <= Prefix.Length + key.Length ||
            line[Prefix.Length + key.Length] != '=' ||
            string.CompareOrdinal(line, Prefix.Length, key, 0, key.Length) != 0)
        {
            return false;
        }

        value = line[(Prefix.Length + key.Length + 1)..].Trim();
        return true;
    }
}

public enum ShellFailure
{
    /// <summary>No SSH service answered at the address.</summary>
    Unreachable,

    /// <summary>The NAS identifies itself with another key than last time.</summary>
    HostKeyChanged,

    /// <summary>The NAS did not accept the account for an SSH login.</summary>
    SignInRefused,

    /// <summary>The account may log in but is not allowed to work as administrator (root).</summary>
    RootRefused,

    /// <summary>The connection dropped or the script did not finish in time.</summary>
    Interrupted
}

public sealed class NasShellException(ShellFailure failure, string message, Exception? inner = null) : Exception(message, inner)
{
    public ShellFailure Failure { get; } = failure;
}

/// <summary>
/// A command line on the NAS with administrator (root) rights.
/// <para>
/// Scripts are handed over through the encrypted connection as input to a shell - never as
/// part of a command line, where the NAS would show them in its process list. That matters
/// because one of the scripts carries the Cloudflare token.
/// </para>
/// </summary>
public interface INasShell : IAsyncDisposable
{
    /// <summary>The SHA-256 fingerprint of the key the NAS identified itself with.</summary>
    string HostKeyFingerprint { get; }

    bool IsConnected { get; }

    /// <param name="script">A POSIX shell script. Never logged.</param>
    /// <param name="onLine">Called for each line the script prints, as it is printed.</param>
    /// <param name="timeout">How long the script may take.</param>
    /// <param name="cancellationToken">Stops waiting and closes the command.</param>
    Task<ShellResult> RunAsRootAsync(string script, Action<string>? onLine, TimeSpan timeout, CancellationToken cancellationToken);
}

/// <param name="Host">Address of the NAS.</param>
/// <param name="Port">The SSH port DSM reports.</param>
/// <param name="Account">A DSM administrator.</param>
/// <param name="Password">The account's password; used for the login and for becoming root, never stored.</param>
/// <param name="ExpectedHostKey">The fingerprint remembered from an earlier run, or null on first contact.</param>
public sealed record ShellLogin(string Host, int Port, string Account, string Password, string? ExpectedHostKey);

public interface INasShellFactory
{
    Task<INasShell> ConnectAsync(ShellLogin login, CancellationToken cancellationToken);
}
