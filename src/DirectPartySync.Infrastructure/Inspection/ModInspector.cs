using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace DirectPartySync.Infrastructure;

internal interface IFeatureAdapter
{
    string Id { get; }
    IEnumerable<Feature> Detect(Inspection input);
}

internal static class ModCatalog
{
    private static readonly IFeatureAdapter[] Adapters = [new PackAdapter(), new BinaryAdapter()];

    internal static IEnumerable<string> Files(string root) => Directory.Exists(root)
        ? Directory.EnumerateFiles(root, "*", new EnumerationOptions
        {
            RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true
        }) : [];

    internal static Inspection Inspect(string root, IEnumerable<string> paths)
    {
        var files = paths.Distinct(StringComparer.OrdinalIgnoreCase).Order().ToArray();
        string Local(string path) => Path.GetRelativePath(root, path).Replace('\\', '/');
        var packs = files.Where(file => HasExtension(file, ".pck")).Select(file =>
        {
            var index = PckFileExtractor.TryReadIndex(file);
            return new PackInfo(Local(file), index?.Keys.Select(NormalizeResource).Distinct().Order().ToArray());
        }).ToArray();
        var binaries = files.Where(file => HasExtension(file, ".dll")).Select(file => ReadBinary(file, Local(file))).ToArray();
        var settings = files.Where(file => HasExtension(file, ".cfg") || HasExtension(file, ".json") ||
            HasExtension(file, ".ini") || HasExtension(file, ".preset")).Select(Local).ToArray();
        var warnings = packs.Where(pack => pack.Resources == null).Select(pack => $"{pack.File}: PCK directory unavailable")
            .Concat(binaries.Where(binary => binary.Error != null).Select(binary => $"{binary.File}: {binary.Error}")).ToArray();
        var result = new Inspection(files.Select(Local).ToArray(), packs, binaries, [], settings, warnings);
        return result with { Features = Adapters.SelectMany(adapter => adapter.Detect(result)).ToArray() };
    }

    internal static bool HasExtension(string file, string extension) =>
        Path.GetExtension(file).Equals(extension, StringComparison.OrdinalIgnoreCase);

    private static string NormalizeResource(string path)
    {
        path = path.Replace('\\', '/');
        return path.StartsWith("res://", StringComparison.Ordinal) ? path[6..] : path;
    }

    internal static BinaryInfo ReadBinary(string path, string name)
    {
        try
        {
            using var reader = new PEReader(File.OpenRead(path));
            if (!reader.HasMetadata)
                return new BinaryInfo(name, null, [], [], "native or non-managed DLL");
            var table = reader.GetMetadataReader();
            var references = table.AssemblyReferences.Select(handle => table.GetString(table.GetAssemblyReference(handle).Name)).Order().ToArray();
            var indicators = new HashSet<string>(StringComparer.Ordinal);
            foreach (var handle in table.MemberReferences)
            {
                var member = table.GetMemberReference(handle);
                string method = table.GetString(member.Name);
                if (method is "Patch" or "PatchAll" or "LoadResourcePack" or "SetNormalMaterial" or "Load" or
                    "Play" or "PlayOneShot" or "GetDataStore" or "GetNode" or "RegisterMessageHandler" or "LoadFromAssemblyPath")
                {
                    string type = member.Parent.Kind == HandleKind.TypeReference
                        ? table.GetString(table.GetTypeReference((TypeReferenceHandle)member.Parent).Name) : "?";
                    indicators.Add($"{type}.{method}");
                }
            }
            foreach (var handle in table.TypeReferences)
            {
                string type = table.GetString(table.GetTypeReference(handle).Name);
                if (type is "HarmonyPatch" or "ModInitializerAttribute" or "AudioStreamPlayer" or "MegaSprite" or "SpineSprite" or "AudioStreamWav")
                    indicators.Add(type);
            }
            string? assembly = table.IsAssembly ? table.GetString(table.GetAssemblyDefinition().Name) : null;
            return new BinaryInfo(name, assembly, references, indicators.Order().ToArray());
        }
        catch (Exception error) when (error is IOException or BadImageFormatException or UnauthorizedAccessException)
        {
            return new BinaryInfo(name, null, [], [], error.Message);
        }
    }

    private sealed class PackAdapter : IFeatureAdapter
    {
        public string Id => "godot-pck";
        private static readonly Regex Character = new(@"(?:^|[/_])(?<character>ironclad|silent|defect|necrobinder|regent|fool)(?:[/_.-]|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        public IEnumerable<Feature> Detect(Inspection input)
        {
            foreach (var pack in input.Packs)
            {
                var classified = (pack.Resources ?? []).Where(path => !path.StartsWith(".godot/", StringComparison.Ordinal))
                    .Select(path => (path, Kind: Classify(path.ToLowerInvariant()), Character: Character.Match(path).Groups["character"].Value.ToLowerInvariant()))
                    .Where(x => x.Kind != FeatureKind.Unknown)
                    .GroupBy(x => (x.Kind, x.Character));
                foreach (var group in classified)
                    yield return new Feature($"{Id}:{pack.File}:{group.Key.Kind}:{group.Key.Character}", group.Key.Kind,
                        group.Key.Character.Length == 0 ? null : group.Key.Character,
                        string.Join(", ", group.Take(3).Select(x => x.path)), "path-evidence");
            }
        }

        private static FeatureKind Classify(string path)
        {
            if (path.Contains("character_select", StringComparison.Ordinal)) return FeatureKind.SelectScreen;
            if (path.Contains("card") && path.Contains("frame")) return FeatureKind.CardFrame;
            if (path.Contains("cards.sprites/") || path.Contains("card_atlas.sprites/")) return FeatureKind.CardIllustration;
            if ((path.Contains("card") || path.Contains("portrait")) && (path.Contains("portraits/") || path.Contains("/cards/")))
                return path.Contains("card") ? FeatureKind.CardIllustration : FeatureKind.Portrait;
            if (path.EndsWith(".spine-json") || path.EndsWith(".skel") || path.EndsWith(".atlas")) return FeatureKind.Spine;
            if (path.StartsWith("animations/")) return FeatureKind.Animation;
            if (path.StartsWith("characters/") && path.EndsWith(".tscn")) return FeatureKind.Model;
            if (path.Contains("voice") && path.Contains("event")) return FeatureKind.EventVoice;
            if (path.Contains("voice") && path.Contains("select")) return FeatureKind.SelectVoice;
            if (path.Contains("voice")) return FeatureKind.CombatVoice;
            if (path.Contains("music/") || path.Contains("bgm")) return FeatureKind.Music;
            if (path.EndsWith(".ogg") || path.EndsWith(".wav") || path.EndsWith(".mp3")) return FeatureKind.Sound;
            if (path.StartsWith("images/ui/") || path.StartsWith("scenes/ui/")) return FeatureKind.Interface;
            return FeatureKind.Unknown;
        }
    }

    private sealed class BinaryAdapter : IFeatureAdapter
    {
        public string Id => "managed-metadata";
        public IEnumerable<Feature> Detect(Inspection input)
        {
            foreach (var binary in input.Binaries)
            {
                if (binary.Indicators.Any(item => item.StartsWith("AudioStream", StringComparison.Ordinal)))
                    yield return new Feature($"{Id}:{binary.File}:audio", FeatureKind.Sound, null, string.Join(", ", binary.Indicators), "reference-only");
                if (binary.Indicators.Contains("MegaSprite") || binary.Indicators.Contains("SpineSprite"))
                    yield return new Feature($"{Id}:{binary.File}:spine", FeatureKind.Spine, null, string.Join(", ", binary.Indicators), "reference-only");
            }
        }
    }
}
