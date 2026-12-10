using System.Text.Json;

namespace NasCertificate.Core.Tests.Fakes;

public static class Json
{
    public static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
