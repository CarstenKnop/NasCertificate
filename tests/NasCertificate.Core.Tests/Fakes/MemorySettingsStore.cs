using System.Text.Json;
using NasCertificate.Core.Wizard;

namespace NasCertificate.Core.Tests.Fakes;

/// <summary>Settings kept in memory. Like the real store, every load is a fresh copy.</summary>
public sealed class MemorySettingsStore : ISettingsStore
{
    private string _json = JsonSerializer.Serialize(new WizardSettings());

    public int Saves { get; private set; }

    /// <summary>What is stored right now.</summary>
    public WizardSettings Current => Load();

    public WizardSettings Load() => JsonSerializer.Deserialize<WizardSettings>(_json)!;

    public void Save(WizardSettings settings)
    {
        _json = JsonSerializer.Serialize(settings);
        Saves++;
    }

    public MemorySettingsStore With(Action<WizardSettings> change)
    {
        var settings = Load();
        change(settings);
        _json = JsonSerializer.Serialize(settings);
        return this;
    }
}
