using System.Text.Json;
namespace Upracadabra.Core.Providers;
internal static class StrictMetadataJson
{
    internal static JsonDocument Parse(ReadOnlyMemory<byte> body)
    {
        var document = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 16 });
        try { Check(document.RootElement); return document; } catch { document.Dispose(); throw; }
    }
    private static void Check(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject()) { if (!names.Add(property.Name)) throw new JsonException("Duplicate metadata field."); Check(property.Value); }
        }
        else if (element.ValueKind == JsonValueKind.Array) foreach (var item in element.EnumerateArray()) Check(item);
    }
    internal static string Text(JsonElement root, string key) => root.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : throw new JsonException("Required text missing.");
}
