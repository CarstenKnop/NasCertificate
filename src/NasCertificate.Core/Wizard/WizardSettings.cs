using System.Text.Json;
using NasCertificate.Core.Abstractions;

namespace NasCertificate.Core.Wizard;

/// <summary>
/// What the wizard remembers between runs so the person does not retype it.
/// Nothing here is a secret: no password, no token, no code.
/// </summary>
public sealed class WizardSettings
{
    /// <summary>Address of the NAS as it was typed.</summary>
    public string NasAddress { get; set; } = string.Empty;

    /// <summary>Name of the DSM administrator that was used. A name, not a secret.</summary>
    public string Account { get; set; } = string.Empty;

    public string HomeName { get; set; } = string.Empty;

    /// <summary>
    /// The home name for which "Start the setup" was pressed. A later run for the same
    /// name does not ask again; another name does.
    /// </summary>
    public string ApprovedName { get; set; } = string.Empty;

    /// <summary>Cloudflare's identifier of the domain. Visible to anyone who can open the dashboard; not a secret.</summary>
    public string ZoneId { get; set; } = string.Empty;

    /// <summary>The name whose DNS record this wizard found in order or created.</summary>
    public string RecordName { get; set; } = string.Empty;

    /// <summary>
    /// SHA-256 fingerprints of the certificates the NAS was seen with and trusted. The
    /// password is sent only to a server that presents one of them, or a certificate this
    /// PC trusts for the home name.
    /// </summary>
    public List<string> PinnedCertificates { get; set; } = [];

    /// <summary>The key the NAS identified itself with over SSH.</summary>
    public string SshHostKey { get; set; } = string.Empty;

    /// <summary>
    /// True from the moment the wizard switches SSH on until it has switched it off again.
    /// Survives a crash, so the next run still knows it has to.
    /// </summary>
    public bool SshEnabledByWizard { get; set; }

    /// <summary>What DSM's default certificate was called before; for the undo guide.</summary>
    public string PreviousDefaultCertificate { get; set; } = string.Empty;
}

public interface ISettingsStore
{
    WizardSettings Load();

    void Save(WizardSettings settings);
}

/// <summary>Keeps the settings as a small JSON file. A missing or damaged file just means defaults.</summary>
public sealed class JsonSettingsStore(string path, IAppLog log) : ISettingsStore
{
    private const string Source = "Settings";

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public WizardSettings Load()
    {
        try
        {
            if (File.Exists(path))
            {
                return JsonSerializer.Deserialize<WizardSettings>(File.ReadAllText(path), Options) ?? new WizardSettings();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            log.Warning(Source, "The saved settings could not be read and were ignored: " + ex.Message);
        }

        return new WizardSettings();
    }

    public void Save(WizardSettings settings)
    {
        try
        {
            var folder = Path.GetDirectoryName(path);

            if (!string.IsNullOrEmpty(folder))
            {
                Directory.CreateDirectory(folder);
            }

            File.WriteAllText(path, JsonSerializer.Serialize(settings, Options));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Warning(Source, "The settings could not be saved: " + ex.Message);
        }
    }
}
