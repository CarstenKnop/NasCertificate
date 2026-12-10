namespace NasCertificate.Core.Security;

/// <summary>
/// The secrets that are in use right now - the password and the API token the person typed.
/// <para>
/// The pattern rules of the <see cref="Redactor"/> recognise secrets by their shape. A
/// password has no shape. So every secret the wizard is handed is also registered here, and
/// each log line and each line shown in the window has the registered values removed before
/// it goes anywhere. Call sites are written never to log a secret in the first place; this
/// is what makes that true even when a server echoes one back in an error message.
/// </para>
/// </summary>
public sealed class SecretRegistry
{
    /// <summary>Shorter values are not replaced: masking every "ab" would wreck the log and protect nothing.</summary>
    public const int MinimumLength = 4;

    private readonly Lock _gate = new();
    private readonly HashSet<string> _secrets = new(StringComparer.Ordinal);

    private string[] _longestFirst = [];

    public void Add(string? secret)
    {
        if (secret is null || secret.Length < MinimumLength)
        {
            return;
        }

        lock (_gate)
        {
            if (_secrets.Add(secret))
            {
                Rebuild();
            }
        }
    }

    public void Remove(string? secret)
    {
        if (secret is null)
        {
            return;
        }

        lock (_gate)
        {
            if (_secrets.Remove(secret))
            {
                Rebuild();
            }
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _secrets.Clear();
            Rebuild();
        }
    }

    /// <summary>Replaces every registered secret in the text with the mask.</summary>
    public string Scrub(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var secrets = Volatile.Read(ref _longestFirst);
        var result = text;

        foreach (var secret in secrets)
        {
            if (result.Contains(secret, StringComparison.Ordinal))
            {
                result = result.Replace(secret, Redactor.Mask, StringComparison.Ordinal);
            }
        }

        return result;
    }

    /// <summary>Exact values first, then everything that merely looks like a secret.</summary>
    public string Clean(string? text) => Redactor.Redact(Scrub(text));

    private void Rebuild() =>
        Volatile.Write(ref _longestFirst, [.. _secrets.OrderByDescending(secret => secret.Length)]);
}
