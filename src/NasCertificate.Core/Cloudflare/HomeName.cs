using System.Text.RegularExpressions;

namespace NasCertificate.Core.Cloudflare;

/// <summary>Rules for the home-only name, such as <c>nas-lan.example.com</c>.</summary>
public static partial class HomeName
{
    public const int MaxLength = 253;

    public const int MaxLabelLength = 63;

    private const string Example = "nas-lan.example.com";

    /// <summary>
    /// Cleans up what a person typed - a pasted URL is fine - and checks that the result is
    /// a name both DNS and a certificate authority accept.
    /// </summary>
    public static bool TryNormalize(string? input, out string name, out string error)
    {
        name = string.Empty;
        error = string.Empty;

        var text = (input ?? string.Empty).Trim().ToLowerInvariant();

        if (text.Length == 0)
        {
            error = "Type the name you want to reach the NAS at from home, for example " + Example + ".";
            return false;
        }

        text = Scheme().Replace(text, string.Empty);

        var pathStart = text.IndexOfAny(['/', '?', '#']);

        if (pathStart >= 0)
        {
            text = text[..pathStart];
        }

        text = Port().Replace(text, string.Empty).TrimEnd('.');

        if (text.Length == 0)
        {
            error = "Type the name you want to reach the NAS at from home, for example " + Example + ".";
            return false;
        }

        if (text.StartsWith("*.", StringComparison.Ordinal))
        {
            error = "A wildcard is not needed here. Type one name for the NAS, for example " + Example + ".";
            return false;
        }

        if (text.Length > MaxLength)
        {
            error = "That name is too long. A name can have at most 253 characters.";
            return false;
        }

        var labels = text.Split('.');

        if (labels.Length < 2)
        {
            error = "The name must include your domain, for example " + Example + ".";
            return false;
        }

        foreach (var label in labels)
        {
            if (label.Length == 0)
            {
                error = "The name has two dots in a row or starts with a dot.";
                return false;
            }

            if (label.Length > MaxLabelLength)
            {
                error = "The part \"" + label[..20] + "…\" is too long. Each part can have at most 63 characters.";
                return false;
            }

            if (!Label().IsMatch(label))
            {
                error = "\"" + label + "\" is not allowed. Use only the letters a-z, digits and hyphens, and do not start or end a part with a hyphen.";
                return false;
            }
        }

        if (Digits().IsMatch(labels[^1]))
        {
            error = "That looks like an IP address. A name on your own domain is needed, for example " + Example + ".";
            return false;
        }

        if (labels[^1] is "local" or "lan" or "home" or "internal" or "localhost")
        {
            error = "A name ending in ." + labels[^1] + " exists only inside your home, so no certificate authority can issue a certificate for it. " +
                    "Use a name on a domain you own, for example " + Example + ".";
            return false;
        }

        name = text;
        return true;
    }

    /// <summary>How many labels the name sits below its zone: 1 for <c>nas-lan.example.com</c> in <c>example.com</c>.</summary>
    public static int DepthBelow(string name, string zone) =>
        string.Equals(name, zone, StringComparison.OrdinalIgnoreCase)
            ? 0
            : name[..^(zone.Length + 1)].Split('.').Length;

    /// <summary>Where the certificate authority looks for the proof that the name is yours.</summary>
    public static string ChallengeName(string name) => "_acme-challenge." + name;

    /// <summary>The name and each of its parents down to the zone, nearest first: where CAA records are looked for.</summary>
    public static IReadOnlyList<string> SelfAndParents(string name, string zone)
    {
        var result = new List<string>();
        var current = name;

        while (true)
        {
            result.Add(current);

            if (string.Equals(current, zone, StringComparison.OrdinalIgnoreCase) || !current.Contains('.', StringComparison.Ordinal))
            {
                break;
            }

            current = current[(current.IndexOf('.', StringComparison.Ordinal) + 1)..];

            if (current.Length < zone.Length)
            {
                break;
            }
        }

        return result;
    }

    [GeneratedRegex(@"^[a-z][a-z0-9+.\-]*://")]
    private static partial Regex Scheme();

    [GeneratedRegex(@":\d+$")]
    private static partial Regex Port();

    [GeneratedRegex(@"^[a-z0-9]([a-z0-9\-]*[a-z0-9])?$")]
    private static partial Regex Label();

    [GeneratedRegex(@"^\d+$")]
    private static partial Regex Digits();
}
