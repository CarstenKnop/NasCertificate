using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using NasCertificate.Core.Abstractions;
using NasCertificate.Core.Wizard;

namespace NasCertificate.App.Services;

/// <summary>
/// Opens addresses in the default browser - but only the two kinds this wizard has any
/// business opening: Cloudflare's dashboard and the home name being set up. Anything else,
/// wherever it came from, is refused.
/// </summary>
public sealed class ShellBrowserLauncher(SetupSession session, IAppLog log) : IBrowserLauncher
{
    private const string Source = "Browser";

    public bool Open(Uri address)
    {
        if (!IsAllowed(address))
        {
            log.Warning(Source, "Refused to open an address outside the allowed sites: " + address.Host);
            return false;
        }

        try
        {
            Process.Start(new ProcessStartInfo(address.AbsoluteUri) { UseShellExecute = true });

            // The host only: paths and queries are nobody's business.
            log.Info(Source, "Opened " + address.Scheme + "://" + address.Host + " in the default browser.");
            return true;
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or FileNotFoundException)
        {
            log.Warning(Source, "The browser could not be started: " + ex.Message);
            return false;
        }
    }

    public static void OpenFolder(string path)
    {
        Directory.CreateDirectory(path);
        Process.Start(new ProcessStartInfo("explorer.exe", "\"" + path + "\"") { UseShellExecute = true });
    }

    private bool IsAllowed(Uri address)
    {
        if (!address.IsAbsoluteUri || address.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        if (string.Equals(address.Host, "dash.cloudflare.com", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return session.HomeName is { } homeName &&
               string.Equals(address.Host, homeName, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Asks Windows to draw the title bar dark, matching the rest of the window.</summary>
public static class WindowChrome
{
    private const int UseImmersiveDarkMode = 20;

    public static void UseDarkTitleBar(Window window)
    {
        var handle = new WindowInteropHelper(window).EnsureHandle();
        var enabled = 1;

        // Purely cosmetic: a failure here is ignored.
        _ = DwmSetWindowAttribute(handle, UseImmersiveDarkMode, ref enabled, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
