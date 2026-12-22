using System.Text.Json;
using System.Text.Json.Nodes;

namespace DirectPartySync.Infrastructure;

internal static class ModFiles
{
    internal static Dictionary<string, string> FindManifests(string root)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in SafeFiles.Files(root).Where(p => p.EndsWith(".json", StringComparison.OrdinalIgnoreCase)))
        {
            if (new FileInfo(file).Length > 1024 * 1024)
                continue;
            try
            {
                var json = JsonNode.Parse(File.ReadAllText(file)) as JsonObject;
                if (json?["id"] is JsonValue value && value.TryGetValue(out string? id) && !string.IsNullOrWhiteSpace(id))
                    result.Add(file, id);
            }
            catch (JsonException) { }
        }
        return result;
    }

    internal static bool IsManagedLibrary(string file)
    {
        try
        {
            using var reader = new System.Reflection.PortableExecutable.PEReader(File.OpenRead(file));
            return reader.HasMetadata && reader.PEHeaders.CorHeader != null;
        }
        catch (BadImageFormatException) { return false; }
    }
}
