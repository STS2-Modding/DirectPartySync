using System.Text.Json.Nodes;
using DirectPartySync.Contracts;

namespace DirectPartySync.Application;

/// <summary>The files a plugin declared, and writes turned into journal steps.</summary>
internal sealed class PluginFiles(string userData, IReadOnlyCollection<string> declared, List<Step> journal) : IPluginFiles
{
    private sealed class Transaction(PluginFiles owner) : IFileTransaction
    {
        private readonly List<Step> writes = [];

        public void WriteJson(SafePath path, string json)
        {
            if (JsonNode.Parse(json) is not JsonObject)
                throw new InvalidDataException("The file is not a JSON object.");
            writes.Add(Step.Json(owner.Full(path), json));
        }

        public void Commit()
        {
            owner.steps.AddRange(writes);
            writes.Clear();
        }
    }

    private readonly List<Step> steps = journal;

    public string? ReadText(SafePath path)
    {
        string full = Full(path);
        return File.Exists(full) ? File.ReadAllText(full) : null;
    }

    public IFileTransaction Begin(string reason) => new Transaction(this);

    private string Full(SafePath path)
    {
        if (path.Root != FileRoot.ModSettings || !declared.Contains(path.Relative, StringComparer.OrdinalIgnoreCase) ||
            Path.IsPathRooted(path.Relative) || path.Relative.Split('/', '\\').Any(part => part is "" or "." or ".."))
            throw new InvalidDataException($"The plugin did not declare this file: {path.Relative}");
        return Path.Combine(userData, path.Relative);
    }
}
