using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace DirectPartySync.Infrastructure;

internal static class Transfer
{
    private const int Chunk = 32 * 1024;
    private const int MetadataLimit = 8 * 1024 * 1024;

    // In the game every await that really waits resumes on the next frame. Files are therefore read and
    // written directly, or each block would cost a frame; this hands the frame back now and then instead.
    private static async ValueTask Breathe(Stopwatch work, CancellationToken stop)
    {
        if (work.ElapsedMilliseconds < 8) return;
        await Task.Delay(1, stop);
        work.Restart();
    }

    internal static async Task Serve(Stream wire, string archive, Action<Msg> progress, CancellationToken stop)
    {
        using var zip = ZipFile.OpenRead(archive);
        var descriptor = zip.GetEntry(PlanRules.Metadata) ?? throw new InvalidDataException("Missing package plan");
        if (descriptor.Length is <= 0 or > MetadataLimit) throw new InvalidDataException("Package plan exceeds the limit");
        using var metadata = new MemoryStream();
        using (var source = descriptor.Open()) await source.CopyToAsync(metadata, stop);
        byte[] bytes = metadata.ToArray();
        var plan = PlanRules.ReadPlan(new MemoryStream(bytes), null);
        var header = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(header, bytes.Length);
        await wire.WriteAsync(header, stop);
        for (int start = 0; start < bytes.Length; start += Chunk)
            await wire.WriteAsync(bytes.AsMemory(start, Math.Min(Chunk, bytes.Length - start)), stop);
        progress(new Msg("transfer.status.compare"));
        var files = plan.Files!;
        var request = new byte[files.Length];
        await wire.ReadExactlyAsync(request, stop);
        var optional = PlanRules.OptionalFolders(plan);
        if (request.Where((value, index) => value > 2 || value == 2 && !optional.Contains(Folder(files[index].Path))).Any())
            throw new InvalidDataException("Invalid request file selection");
        var buffer = new byte[Chunk];
        long total = files.Where((_, index) => request[index] == 1).Sum(file => file.Size);
        long sent = 0;
        var work = Stopwatch.StartNew();
        for (int index = 0; index < files.Length; index++)
        {
            if (request[index] != 1) continue;
            var file = files[index];
            using var source = zip.GetEntry(file.Path)!.Open();
            long remaining = file.Size;
            while (remaining > 0)
            {
                int bytesToSend = (int)Math.Min(remaining, buffer.Length);
                source.ReadExactly(buffer, 0, bytesToSend);
                await wire.WriteAsync(buffer.AsMemory(0, bytesToSend), stop);
                remaining -= bytesToSend;
                sent += bytesToSend;
                progress(new Msg("transfer.status.sending", sent / 1048576.0, total / 1048576.0));
                await Breathe(work, stop);
            }
        }
        var ack = new byte[1];
        await wire.ReadExactlyAsync(ack, stop);
        if (ack[0] != 1) throw new InvalidDataException("Invalid package receipt");
        progress(new Msg("transfer.status.received"));
    }

    internal static async Task Receive(Stream wire, string destination, string gameBuild,
        IReadOnlyCollection<string> reusable, IProgress<(long Bytes, long Total, Msg Status)>? progress,
        Func<Plan, IReadOnlySet<string>, long, CancellationToken, Task<DownloadChoice>> approve, CancellationToken stop)
    {
        byte[] header = new byte[4];
        await wire.ReadExactlyAsync(header, stop);
        int length = BinaryPrimitives.ReadInt32BigEndian(header);
        if (length is <= 0 or > MetadataLimit) throw Coded.Data(new Msg("transfer.error.metadataLarge"));
        var data = new byte[length];
        await wire.ReadExactlyAsync(data, stop);
        var plan = PlanRules.ReadPlan(new MemoryStream(data), gameBuild);
        var files = plan.Files!;
        progress?.Report((0, 0, new Msg("transfer.status.checking")));
        var sizes = files.Select(file => file.Size).ToHashSet();
        var local = await Task.Run(() => MatchLocal(reusable, sizes, stop), stop);
        var reusableNames = files.Where(file => local.ContainsKey((file.Size, file.Sha256))).Select(file => file.Path).ToHashSet();
        var choice = await approve(plan, reusableNames, files.Where(file => !reusableNames.Contains(file.Path)).Sum(file => file.Size), stop);
        if (!choice.Approved) throw new OperationCanceledException("The participant cancelled the sync.", stop);
        var declined = choice.DeclinedFolders ?? new HashSet<string>();
        if (!declined.IsSubsetOf(PlanRules.OptionalFolders(plan))) throw Coded.Data(new Msg("transfer.error.required"));
        byte[] request = files.Select(file => declined.Contains(Folder(file.Path)) ? (byte)2 :
            reusableNames.Contains(file.Path) ? (byte)0 : (byte)1).ToArray();
        await wire.WriteAsync(request, stop);
        var acceptedPlan = plan with { Mods = plan.Mods.Where(mod => !declined.Contains(mod.Folder ?? "")).ToArray(),
            Files = files.Where((_, index) => request[index] != 2).ToArray() };
        long total = files.Where((_, index) => request[index] == 1).Sum(file => file.Size);
        long received = 0;
        var work = Stopwatch.StartNew();
        var buffer = new byte[Chunk];
        using (var zip = ZipFile.Open(destination, ZipArchiveMode.Create))
        {
            using (var metadata = zip.CreateEntry(PlanRules.Metadata).Open()) JsonSerializer.Serialize(metadata, acceptedPlan);
            for (int index = 0; index < files.Length; index++)
            {
                if (request[index] == 2) continue;
                var file = files[index];
                using var output = zip.CreateEntry(file.Path, CompressionLevel.Fastest).Open();
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using var reused = request[index] == 0 ? File.OpenRead(local[(file.Size, file.Sha256)]) : null;
                long remaining = file.Size;
                while (remaining > 0)
                {
                    int count = (int)Math.Min(remaining, buffer.Length);
                    if (reused == null)
                    {
                        await wire.ReadExactlyAsync(buffer.AsMemory(0, count), stop);
                        received += count;
                    }
                    else reused.ReadExactly(buffer, 0, count);
                    hash.AppendData(buffer, 0, count);
                    output.Write(buffer, 0, count);
                    remaining -= count;
                    progress?.Report((received, total, new Msg("transfer.status.file", file.Path)));
                    await Breathe(work, stop);
                }
                if ((reused != null && reused.ReadByte() != -1) || Convert.ToHexString(hash.GetHashAndReset()) != file.Sha256)
                    throw Coded.Data(new Msg("transfer.error.hash", file.Path));
            }
        }
        await wire.WriteAsync(new byte[] { 1 }, stop);
    }

    private static string Folder(string path) => path.Split('/', 2)[0];

    private static Dictionary<(long, string), string> MatchLocal(IEnumerable<string> paths, HashSet<long> sizes, CancellationToken stop)
    {
        var matched = new Dictionary<(long, string), string>();
        foreach (string path in paths)
        {
            stop.ThrowIfCancellationRequested();
            try
            {
                long size = new FileInfo(path).Length;
                if (sizes.Contains(size)) matched.TryAdd((size, SafeFiles.Hash(path)), path);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return matched;
    }
}
