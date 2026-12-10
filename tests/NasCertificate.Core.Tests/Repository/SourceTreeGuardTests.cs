using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;

namespace NasCertificate.Core.Tests.Repository;

/// <summary>
/// This repository is public. These tests read every text file in it and fail when
/// something has found its way in that belongs to one person, one machine or one network.
/// A failure names the file and the line and never repeats what was found there - the
/// output of a test run is public as well.
/// </summary>
public partial class SourceTreeGuardTests
{
    private const string Solution = "NasCertificate.slnx";
    private const string ThisFile = "tests/NasCertificate.Core.Tests/Repository/SourceTreeGuardTests.cs";

    private const char At = '@';
    private const char Backslash = '\\';

    private static readonly string[] TextFiles =
    [
        ".cs", ".xaml", ".csproj", ".props", ".targets", ".slnx", ".md", ".json", ".config", ".yml", ".yaml",
        ".manifest", ".editorconfig", ".gitignore", ".gitattributes", ".txt", ".ps1"
    ];

    private static readonly string[] SkippedFolders = ["bin", "obj", ".git", ".vs", "artifacts", "TestResults"];

    private static readonly Lazy<string> Root = new(() => FindRoot());

    private static readonly Lazy<IReadOnlyList<TextLine>> Tree = new(ReadTree);

    // ----- the tree ------------------------------------------------------------------

    [Fact]
    public void No_file_contains_a_token()
    {
        AssertNowhere("A token (a JSON Web Token or encoded JSON)", HasToken);
    }

    [Fact]
    public void No_file_contains_an_address_of_a_private_network()
    {
        AssertNowhere("An address of a private network", HasPrivateAddress);
    }

    [Fact]
    public void No_file_contains_a_path_into_somebodys_user_profile()
    {
        AssertNowhere("A path into a Windows user profile", HasProfilePath);
    }

    [Fact]
    public void No_file_contains_the_name_of_a_network_share()
    {
        AssertNowhere("A path to a network share", HasNetworkShare);
    }

    [Fact]
    public void No_file_contains_an_email_address()
    {
        AssertNowhere("An e-mail address", HasEmailAddress);
    }

    [Fact]
    public void The_whole_repository_is_read_except_what_a_build_leaves_behind()
    {
        var files = Tree.Value.Select(line => line.File).Distinct().ToArray();

        Assert.Contains(ThisFile, files);
        Assert.Contains("README.md", files);
        Assert.Contains(".gitignore", files);
        Assert.Contains(Solution, files);
        Assert.Contains(files, file => file.StartsWith("src/NasCertificate.Core/", StringComparison.Ordinal) && file.EndsWith(".cs", StringComparison.Ordinal));
        Assert.Contains(files, file => file.EndsWith(".csproj", StringComparison.Ordinal));
        Assert.DoesNotContain(files, file => ("/" + file).Contains("/bin/", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(files, file => ("/" + file).Contains("/obj/", StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("bin/")]
    [InlineData("src/NasCertificate.App/bin/")]
    [InlineData("src/NasCertificate.App/bin/Release/NasCertificate.App.dll")]
    [InlineData("obj/")]
    [InlineData("tests/NasCertificate.Core.Tests/obj/project.assets.json")]
    [InlineData("setup.log")]
    [InlineData("src/NasCertificate.App/logs/setup.log")]
    [InlineData("settings.json")]
    [InlineData("src/NasCertificate.App/settings.json")]
    [InlineData("signin.bin")]
    [InlineData("src/NasCertificate.App/signin.bin")]
    public void What_a_build_or_a_run_leaves_behind_is_kept_out_of_git(string path)
    {
        Assert.True(IsIgnored(IgnorePatterns(), path), path + " is not covered by .gitignore.");
    }

    [Theory]
    [InlineData("README.md")]
    [InlineData("src/NasCertificate.Core/Wizard/WizardSettings.cs")]
    [InlineData("tests/NasCertificate.Core.Tests/NasCertificate.Core.Tests.csproj")]
    public void The_sources_themselves_are_not_kept_out_of_git(string path)
    {
        Assert.False(IsIgnored(IgnorePatterns(), path), path + " is covered by .gitignore.");
    }

    // ----- the rules themselves ------------------------------------------------------

    [Fact]
    public void A_token_is_recognised_by_its_shape()
    {
        var header = "eyJ" + new string('a', 20);
        var payload = "eyJ" + new string('b', 40);
        var signature = new string('c', 30);

        Assert.True(HasToken("token: " + string.Join('.', header, payload, signature)));
        Assert.True(HasToken("--token " + "eyJ" + new string('d', 90)));

        Assert.False(HasToken("eyJ"));
        Assert.False(HasToken("A token starts with eyJ and has three parts."));
        Assert.False(HasToken(string.Join('.', header, "middle", signature)));
    }

    [Fact]
    public void An_address_of_a_private_network_is_recognised_wherever_it_stands()
    {
        Assert.True(HasPrivateAddress(Quad(10, 0, 0, 5)));
        Assert.True(HasPrivateAddress(Quad(10, 255, 255, 254)));
        Assert.True(HasPrivateAddress(Quad(172, 16, 0, 1)));
        Assert.True(HasPrivateAddress(Quad(172, 31, 255, 254)));
        Assert.True(HasPrivateAddress(Quad(192, 168, 1, 20)));
        Assert.True(HasPrivateAddress("https://" + Quad(192, 168, 1, 20) + ":5001/"));
        Assert.True(HasPrivateAddress("  - " + Quad(10, 0, 0, 0) + "/8"));
        Assert.True(HasPrivateAddress("server=\"" + Quad(172, 20, 3, 4) + "\""));
    }

    [Fact]
    public void This_computer_and_addresses_made_for_examples_are_let_through()
    {
        Assert.False(HasPrivateAddress("127.0.0.1"));
        Assert.False(HasPrivateAddress("192.0.2.10, 198.51.100.7, 203.0.113.9"));

        // Just outside the private ranges.
        Assert.False(HasPrivateAddress(Quad(9, 255, 255, 255)));
        Assert.False(HasPrivateAddress(Quad(11, 0, 0, 1)));
        Assert.False(HasPrivateAddress(Quad(172, 15, 0, 1)));
        Assert.False(HasPrivateAddress(Quad(172, 32, 0, 1)));
        Assert.False(HasPrivateAddress(Quad(192, 167, 0, 1)));
        Assert.False(HasPrivateAddress(Quad(192, 169, 0, 1)));
    }

    [Fact]
    public void Numbers_that_only_look_like_an_address_are_let_through()
    {
        Assert.False(HasPrivateAddress("net10.0-windows10.0.19041.0"));
        Assert.False(HasPrivateAddress("<TargetFramework>net10.0</TargetFramework>"));
        Assert.False(HasPrivateAddress("Version 10.0.400"));
        Assert.False(HasPrivateAddress(Quad(10, 0, 0, 5) + ".7"));
        Assert.False(HasPrivateAddress("1." + Quad(10, 0, 0, 5)));
        Assert.False(HasPrivateAddress(Quad(10, 0, 0, 999)));
    }

    [Fact]
    public void A_path_into_a_user_profile_is_recognised_however_its_slashes_are_written()
    {
        var single = "C:" + Backslash + "Users" + Backslash + "someone" + Backslash + "Documents";

        Assert.True(HasProfilePath(single));
        Assert.True(HasProfilePath("\"" + single.Replace("\\", "\\\\", StringComparison.Ordinal) + "\""));
        Assert.True(HasProfilePath(single.Replace('\\', '/')));
        Assert.True(HasProfilePath("d:" + Backslash + "users" + Backslash + "someone"));

        Assert.False(HasProfilePath(@"C:\Users\<you>\AppData\Local\NasCertificate"));
        Assert.False(HasProfilePath(@"%LOCALAPPDATA%\NasCertificate\settings.json"));
        Assert.False(HasProfilePath(@"C:\Program Files\dotnet\dotnet.exe"));
        Assert.False(HasProfilePath("Users of the mobile app"));
    }

    [Fact]
    public void A_network_share_is_recognised_plain_or_escaped()
    {
        var share = new string(Backslash, 2) + "server" + Backslash + "share" + Backslash + "file.txt";

        Assert.True(HasNetworkShare(share));
        Assert.True(HasNetworkShare("copy " + share + " ."));
        Assert.True(HasNetworkShare("path = \"" + share.Replace("\\", "\\\\", StringComparison.Ordinal) + "\";"));
        Assert.True(HasNetworkShare("`" + new string(Backslash, 2) + "192.0.2.10" + Backslash + "c$`"));

        Assert.False(HasNetworkShare("\"..\\\\src\\\\NasCertificate.Core\""));
        Assert.False(HasNetworkShare("\"C:\\\\Temp\\\\file.txt\""));
        Assert.False(HasNetworkShare("\"\\\\r\\\\n\""));
        Assert.False(HasNetworkShare(@"\\.\pipe\name"));
        Assert.False(HasNetworkShare(@"..\src\NasCertificate.Core\NasCertificate.Core.csproj"));
    }

    [Fact]
    public void An_email_address_is_recognised_and_what_merely_contains_the_sign_is_not()
    {
        Assert.True(HasEmailAddress("someone" + At + "example.com"));
        Assert.True(HasEmailAddress("<first.last+tag" + At + "mail.example.org>"));
        Assert.True(HasEmailAddress("git" + At + "example.com:owner/repository.git"));

        Assert.False(HasEmailAddress("uses: actions/checkout@v4"));
        Assert.False(HasEmailAddress("uses: actions/setup-dotnet@v4.1.0"));
        Assert.False(HasEmailAddress("var path = @\"text\";"));
        Assert.False(HasEmailAddress("var text = $@\"{name}.txt\";"));
        Assert.False(HasEmailAddress("someone at example.com"));
        Assert.False(HasEmailAddress("name@host"));
    }

    // ----- how a line is judged ------------------------------------------------------

    private static bool HasToken(string line) => Token().IsMatch(line);

    private static bool HasProfilePath(string line) => ProfilePath().IsMatch(line);

    private static bool HasNetworkShare(string line) => NetworkShare().IsMatch(line);

    private static bool HasEmailAddress(string line) => EmailAddress().IsMatch(line);

    private static bool HasPrivateAddress(string line)
    {
        foreach (Match match in DottedQuad().Matches(line))
        {
            var parts = new int[4];

            for (var i = 0; i < 4; i++)
            {
                parts[i] = int.Parse(match.Groups[i + 1].Value, CultureInfo.InvariantCulture);
            }

            if (parts.Any(part => part > 255))
            {
                continue;
            }

            var isPrivate =
                parts[0] == 10 ||
                (parts[0] == 172 && parts[1] is >= 16 and <= 31) ||
                (parts[0] == 192 && parts[1] == 168);

            if (isPrivate)
            {
                return true;
            }
        }

        return false;
    }

    private static string Quad(params int[] parts) => string.Join('.', parts);

    [GeneratedRegex(@"eyJ[A-Za-z0-9_-]{6,}\.eyJ[A-Za-z0-9_-]{6,}\.[A-Za-z0-9_-]{6,}|eyJ[A-Za-z0-9_-]{60,}")]
    private static partial Regex Token();

    [GeneratedRegex(@"(?<![\d.])(\d{1,3})\.(\d{1,3})\.(\d{1,3})\.(\d{1,3})(?!\d)(?!\.\d)")]
    private static partial Regex DottedQuad();

    [GeneratedRegex(@"[A-Za-z]:(?:\\{1,2}|/)Users(?:\\{1,2}|/)[^\\/\s""'<>|:*?%$]+", RegexOptions.IgnoreCase)]
    private static partial Regex ProfilePath();

    /// <summary>Two backslashes (four when escaped) at the start of a word, a server, a share.</summary>
    [GeneratedRegex(@"(?<![^\s""'`=(>,;\[{|])(?:\\{4}|\\{2})[A-Za-z0-9][A-Za-z0-9._-]+(?:\\{2}|\\)[A-Za-z0-9$][A-Za-z0-9$._-]+")]
    private static partial Regex NetworkShare();

    [GeneratedRegex(@"(?<![A-Za-z0-9._%+-])[A-Za-z0-9._%+-]+@[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*\.[A-Za-z]{2,}")]
    private static partial Regex EmailAddress();

    // ----- reading the tree ----------------------------------------------------------

    private static void AssertNowhere(string what, Func<string, bool> found)
    {
        var places = Tree.Value
            .Where(line => found(line.Text))
            .Select(line => line.File + ", line " + line.Number.ToString(CultureInfo.InvariantCulture))
            .ToArray();

        if (places.Length == 0)
        {
            return;
        }

        var message = new StringBuilder()
            .Append(what)
            .Append(" was found in ")
            .Append(places.Length)
            .AppendLine(" place(s). Replace it with a made-up value, and check that it was never committed:");

        foreach (var place in places)
        {
            message.Append("  ").AppendLine(place);
        }

        Assert.Fail(message.ToString());
    }

    private static string FindRoot([CallerFilePath] string thisFile = "")
    {
        // Where this file was compiled from; the other two are for a build that hides that path.
        string?[] starts = [Path.GetDirectoryName(thisFile), AppContext.BaseDirectory, Environment.CurrentDirectory];

        foreach (var start in starts)
        {
            for (var folder = start; !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
            {
                if (File.Exists(Path.Combine(folder, Solution)))
                {
                    return folder;
                }
            }
        }

        throw new InvalidOperationException("The folder with " + Solution + " was not found above the tests.");
    }

    private static IReadOnlyList<TextLine> ReadTree()
    {
        var lines = new List<TextLine>();

        foreach (var file in TextFilesBelow(Root.Value))
        {
            var relative = Path.GetRelativePath(Root.Value, file).Replace('\\', '/');
            var number = 0;

            foreach (var text in File.ReadLines(file))
            {
                lines.Add(new TextLine(relative, ++number, text));
            }
        }

        return lines;
    }

    private static IEnumerable<string> TextFilesBelow(string folder)
    {
        foreach (var file in Directory.EnumerateFiles(folder))
        {
            if (TextFiles.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase))
            {
                yield return file;
            }
        }

        foreach (var child in Directory.EnumerateDirectories(folder))
        {
            if (SkippedFolders.Contains(Path.GetFileName(child), StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            foreach (var file in TextFilesBelow(child))
            {
                yield return file;
            }
        }
    }

    // ----- .gitignore ----------------------------------------------------------------

    private static string[] IgnorePatterns() =>
    [
        .. File.ReadAllLines(Path.Combine(Root.Value, ".gitignore"))
            .Select(line => line.Trim())
            .Where(line => line.Length > 0 && line[0] != '#')
    ];

    /// <summary>
    /// The part of git's rules these files use: a later pattern wins, "!" takes back, a
    /// pattern without a slash applies at every depth, a closing slash means folders only,
    /// and what lies in an ignored folder is ignored with it.
    /// </summary>
    /// <param name="patterns">The lines of the file, without comments.</param>
    /// <param name="path">Relative to the root, with forward slashes; a closing slash marks a folder.</param>
    private static bool IsIgnored(IEnumerable<string> patterns, string path)
    {
        var isFolder = path.EndsWith('/');
        var segments = path.TrimEnd('/').Split('/');
        var ignored = false;

        foreach (var line in patterns)
        {
            var takesBack = line.StartsWith('!');
            var pattern = takesBack ? line[1..] : line;
            var foldersOnly = pattern.EndsWith('/');

            pattern = pattern.TrimEnd('/');

            var fromRoot = pattern.Contains('/');
            var glob = new Regex("^" + GlobToRegex(pattern.TrimStart('/')) + "$", RegexOptions.CultureInvariant);

            for (var length = 1; length <= segments.Length; length++)
            {
                var standsForFolder = length < segments.Length || isFolder;

                if (foldersOnly && !standsForFolder)
                {
                    continue;
                }

                var candidate = fromRoot ? string.Join('/', segments[..length]) : segments[length - 1];

                if (glob.IsMatch(candidate))
                {
                    ignored = !takesBack;
                    break;
                }
            }
        }

        return ignored;
    }

    private static string GlobToRegex(string glob)
    {
        var regex = new StringBuilder();

        for (var i = 0; i < glob.Length; i++)
        {
            var c = glob[i];

            if (c == '*' && i + 1 < glob.Length && glob[i + 1] == '*')
            {
                var withSlash = i + 2 < glob.Length && glob[i + 2] == '/';
                regex.Append(withSlash ? "(?:.*/)?" : ".*");
                i += withSlash ? 2 : 1;
            }
            else if (c == '*')
            {
                regex.Append("[^/]*");
            }
            else if (c == '?')
            {
                regex.Append("[^/]");
            }
            else if (c == '[' && glob.IndexOf(']', i + 1) is var end and > 0)
            {
                var set = glob[(i + 1)..end];
                regex.Append('[').Append(set.StartsWith('!') ? "^" + set[1..] : set).Append(']');
                i = end;
            }
            else
            {
                regex.Append(Regex.Escape(c.ToString()));
            }
        }

        return regex.ToString();
    }

    private sealed record TextLine(string File, int Number, string Text);
}
