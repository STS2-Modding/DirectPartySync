using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace DirectPartySync.Infrastructure;

internal sealed record Package(Plan Plan, string Folder, string Archive) : IStagedPackage, IDisposable
{
    internal static void Create(string archive, Plan plan, IReadOnlyDictionary<string, string> assets, CancellationToken stop)
    {
        long total = 0;
        if (assets.Count >= PlanRules.MaxFiles)
            throw Coded.Data(new Msg("transfer.error.modFiles"));
        using (var zip = ZipFile.Open(archive, ZipArchiveMode.Create))
        {
            var files = new List<Payload>();
            foreach (var (name, path) in assets)
            {
                stop.ThrowIfCancellationRequested();
                PlanRules.CheckName(name);
                using var source = File.OpenRead(path);
                long size = source.Length;
                total = checked(total + size);
                if (total > PlanRules.Limit)
                    throw Coded.Data(new Msg("transfer.error.modSize"));
                using var output = zip.CreateEntry(name, CompressionLevel.Fastest).Open();
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[128 * 1024];
                int count;
                while ((count = source.Read(buffer)) > 0)
                {
                    stop.ThrowIfCancellationRequested();
                    output.Write(buffer, 0, count);
                    hash.AppendData(buffer, 0, count);
                }
                files.Add(new Payload(name, size, Convert.ToHexString(hash.GetHashAndReset())));
            }
            using var metadata = zip.CreateEntry(PlanRules.Metadata).Open();
            JsonSerializer.Serialize(metadata, plan with { Files = files.ToArray() });
        }
        if (new FileInfo(archive).Length > PlanRules.Limit)
            throw Coded.Data(new Msg("transfer.error.sendSize"));
    }

    internal static Package Stage(string archive, string folder, string gameBuild, CancellationToken stop)
    {
        using var zip = ZipFile.OpenRead(archive);
        if (zip.Entries.Count is 0 or > PlanRules.MaxFiles)
            throw Coded.Data(new Msg("transfer.error.receiveFiles"));
        var metadata = zip.GetEntry(PlanRules.Metadata) ?? throw Coded.Data(new Msg("transfer.error.noMetadata"));
        if (metadata.Length > 8 * 1024 * 1024)
            throw Coded.Data(new Msg("transfer.error.metadataLarge"));
        using var json = metadata.Open();
        var plan = PlanRules.ReadPlan(json, gameBuild);
        var files = plan.Files!.ToDictionary(file => file.Path, StringComparer.OrdinalIgnoreCase);

        Directory.CreateDirectory(folder);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long expanded = 0;
        foreach (var entry in zip.Entries)
        {
            stop.ThrowIfCancellationRequested();
            if (!seen.Add(entry.FullName))
                throw Coded.Data(new Msg("transfer.error.duplicateFile"));
            if (entry == metadata)
                continue;
            if (!files.Remove(entry.FullName, out var descriptor) || descriptor.Size != entry.Length)
                throw Coded.Data(new Msg("transfer.error.sizeMismatch"));
            expanded = checked(expanded + entry.Length);
            if (expanded > PlanRules.Limit)
                throw Coded.Data(new Msg("transfer.error.expandSize"));
            string path = Path.GetFullPath(Path.Combine(folder, entry.FullName));
            SafeFiles.CheckPath(folder, path);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using var input = entry.Open();
            using var output = new FileStream(path, FileMode.CreateNew);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[128 * 1024];
            long remaining = entry.Length;
            while (remaining > 0)
            {
                stop.ThrowIfCancellationRequested();
                int size = (int)Math.Min(remaining, buffer.Length);
                input.ReadExactly(buffer.AsSpan(0, size));
                output.Write(buffer, 0, size);
                hash.AppendData(buffer, 0, size);
                remaining -= size;
            }
            if (input.ReadByte() != -1 || Convert.ToHexString(hash.GetHashAndReset()) != descriptor.Sha256)
                throw Coded.Data(new Msg("transfer.error.verify", entry.FullName));
        }
        if (files.Count != 0)
            throw Coded.Data(new Msg("transfer.error.missingFiles"));

        var ids = ModFiles.FindManifests(folder).Values.GroupBy(id => id, StringComparer.OrdinalIgnoreCase).ToArray();
        if (ids.Any(g => g.Count() != 1) ||
            !ids.Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(plan.Mods.Select(m => m.Id)))
            throw Coded.Data(new Msg("transfer.error.manifestMismatch"));
        foreach (var library in SafeFiles.Files(folder).Where(file => Path.GetExtension(file).Equals(".dll", StringComparison.OrdinalIgnoreCase)))
            if (!ModFiles.IsManagedLibrary(library))
                throw Coded.Data(new Msg("transfer.error.library", Path.GetFileName(library)));
        return new Package(plan, folder, archive);
    }

    internal void ValidateStaged()
    {
        var expected = Plan.Files!.ToDictionary(file => file.Path, StringComparer.OrdinalIgnoreCase);
        var roots = new Stack<string>();
        roots.Push(Folder);
        while (roots.TryPop(out string? root))
        {
            SafeFiles.CheckPath(Folder, root);
            foreach (string path in Directory.EnumerateFileSystemEntries(root))
            {
                var attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw Coded.Data(new Msg("transfer.error.link"));
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    roots.Push(path);
                    continue;
                }
                string name = Path.GetRelativePath(Folder, path).Replace('\\', '/');
                if (!expected.Remove(name, out var file) || new FileInfo(path).Length != file.Size || SafeFiles.Hash(path) != file.Sha256)
                    throw Coded.Data(new Msg("transfer.error.changed", name));
            }
        }
        if (expected.Count != 0)
            throw Coded.Data(new Msg("transfer.error.deleted"));
    }

    public void Dispose()
    {
        if (Directory.Exists(Folder))
            Directory.Delete(Folder, true);
        File.Delete(Archive);
    }
}
