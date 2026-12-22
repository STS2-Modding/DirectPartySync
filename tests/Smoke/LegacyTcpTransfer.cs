using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace DirectPartySync;

internal sealed record DownloadChoice(bool Approved, IReadOnlySet<string>? DeclinedFolders = null);

internal sealed class Transfer : IDisposable, IAsyncDisposable
{
    internal const long Limit = 2L * 1024 * 1024 * 1024;
    private const int ChunkSize = 128 * 1024;
    private const int NonceSize = 32;
    private const int TagSize = 16;
    private static readonly byte[] Protocol = "DPARTY03"u8.ToArray();
    private readonly TcpListener listener;
    private readonly CancellationTokenSource shutdown = new();
    private readonly byte[] secret = RandomNumberGenerator.GetBytes(32);
    private readonly string archive;
    private readonly Task serving;
    private readonly ConcurrentDictionary<int, string> peers = new();
    private Task? cleanup;
    private int nextPeer;

    public Transfer(string archive, int port, IPAddress? bind = null)
    {
        this.archive = archive;
        listener = new TcpListener(bind ?? IPAddress.Loopback, port);
        listener.Start();
        shutdown.CancelAfter(TimeSpan.FromMinutes(30));
        serving = Task.Run(() => Serve(shutdown.Token));
    }

    public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;
    public string Invite(string address) => $"DPS3|{address}|{Port}|{Convert.ToHexString(secret)}";
    internal bool Expired => shutdown.IsCancellationRequested;
    internal int Completed => Volatile.Read(ref completed);
    private int completed;
    internal string[] PeerStatus() => peers.OrderBy(pair => pair.Key).Select(pair => $"参加者 {pair.Key}  {pair.Value}").ToArray();

    private async Task Serve(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(stop); }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
            catch (SocketException) when (stop.IsCancellationRequested) { break; }
            catch (ObjectDisposedException) when (stop.IsCancellationRequested) { break; }

            using (client)
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop))
            {
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                try { await Send(client.GetStream(), timeout); }
                catch (Exception ex) when (ex is IOException or SocketException or CryptographicException or OperationCanceledException or InvalidDataException)
                {
                    System.Diagnostics.Trace.WriteLine(ex.Message);
                }
            }
        }
        listener.Stop();
    }

    private async Task Send(NetworkStream stream, CancellationTokenSource timeout)
    {
        var stop = timeout.Token;
        var request = new byte[Protocol.Length + NonceSize];
        await stream.ReadExactlyAsync(request, stop);
        if (!request.AsSpan(0, Protocol.Length).SequenceEqual(Protocol))
            return;

        var serverNonce = RandomNumberGenerator.GetBytes(NonceSize);
        await stream.WriteAsync(serverNonce, stop);
        byte[] salt = request.Concat(serverNonce).ToArray();
        var proof = new byte[32];
        await stream.ReadExactlyAsync(proof, stop);
        byte[] expected = HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 32, salt, "DPS2 client proof"u8.ToArray());
        bool authorized = CryptographicOperations.FixedTimeEquals(proof, expected);
        CryptographicOperations.ZeroMemory(expected);
        if (!authorized)
            return;

        int peer = Interlocked.Increment(ref nextPeer);
        if (peer > 50)
            peers.TryRemove(peer - 50, out _);
        peers[peer] = "ファイル照合中";
        bool succeeded = false;
        try
        {
            succeeded = await ServeFiles(stream, salt, timeout, peer);
            if (succeeded)
                Interlocked.Increment(ref completed);
        }
        finally
        {
            peers[peer] = succeeded ? "受信・ハッシュ照合済み" : "切断または中止";
        }
    }

    private async Task<bool> ServeFiles(NetworkStream stream, byte[] salt, CancellationTokenSource timeout, int peer)
    {
        var stop = timeout.Token;
        timeout.CancelAfter(TimeSpan.FromMinutes(15));
        using var channel = new RecordCipher(secret, salt, "DPS3 server data"u8);
        using var reply = new RecordCipher(secret, salt, "DPS3 client selection"u8);
        using var zip = ZipFile.OpenRead(archive);
        var metadata = zip.GetEntry(PlanRules.Metadata)!;
        using var planBytes = new MemoryStream();
        using (var source = metadata.Open())
            await source.CopyToAsync(planBytes, stop);
        planBytes.Position = 0;
        var plan = PlanRules.ReadPlan(planBytes, null);
        var sizeHeader = new byte[4];
        BinaryPrimitives.WriteInt32BigEndian(sizeHeader, checked((int)planBytes.Length));
        await channel.Write(stream, sizeHeader, stop);
        await WriteChunks(stream, channel, planBytes.GetBuffer().AsMemory(0, (int)planBytes.Length), stop);
        var requestFiles = new byte[plan.Files!.Length];
        peers[peer] = "環境比較・承認待ち";
        await reply.Read(stream, requestFiles, stop);
        peers[peer] = "ファイル転送中";
        var optional = OptionalFolders(plan);
        if (requestFiles.Where((value, index) => value > 2 || (value == 2 && !optional.Contains(FolderOf(plan.Files[index].Path)))).Any())
            throw new InvalidDataException("差分リクエストが不正です。");
        var buffer = new byte[ChunkSize];
        for (int i = 0; i < requestFiles.Length; i++)
        {
            if (requestFiles[i] != 1)
                continue;
            var file = plan.Files[i];
            using var input = zip.GetEntry(file.Path)!.Open();
            long remaining = file.Size;
            while (remaining > 0)
            {
                int size = (int)Math.Min(remaining, buffer.Length);
                await input.ReadExactlyAsync(buffer.AsMemory(0, size), stop);
                await channel.Write(stream, buffer.AsMemory(0, size), stop);
                remaining -= size;
            }
        }
        var receipt = new byte[1];
        await reply.Read(stream, receipt, stop);
        return receipt[0] == 1;
    }

    public static async Task Receive(string invite, string destination, CancellationToken stop,
        string? gameBuild = null, IReadOnlyCollection<string>? reusable = null,
        IProgress<(long Bytes, long Total, string Status)>? progress = null,
        Func<Plan, IReadOnlySet<string>, long, CancellationToken, Task<DownloadChoice>>? approve = null)
    {
        var fields = invite.Trim().Split('|');
        if (fields.Length != 4 || fields[0] != "DPS3" || Uri.CheckHostName(fields[1]) == UriHostNameType.Unknown ||
            !int.TryParse(fields[2], out int port) || port is < 1 or > 65535 || fields[3].Length != 64)
            throw new InvalidDataException("招待コードの形式が正しくありません。");

        byte[] key = Convert.FromHexString(fields[3]);
        try
        {
            await Download(fields[1], port, key, destination, gameBuild, reusable ?? [], progress, approve, stop);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    private static async Task Download(string address, int port, byte[] key, string destination, string? gameBuild,
        IReadOnlyCollection<string> reusable, IProgress<(long Bytes, long Total, string Status)>? progress,
        Func<Plan, IReadOnlySet<string>, long, CancellationToken, Task<DownloadChoice>>? approve,
        CancellationToken stop)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        using var client = new TcpClient();
        await client.ConnectAsync(address, port, timeout.Token);
        using var stream = client.GetStream();
        byte[] hello = Protocol.Concat(RandomNumberGenerator.GetBytes(NonceSize)).ToArray();
        await stream.WriteAsync(hello, timeout.Token);
        var serverNonce = new byte[NonceSize];
        await stream.ReadExactlyAsync(serverNonce, timeout.Token);
        byte[] salt = hello.Concat(serverNonce).ToArray();
        byte[] proof = HKDF.DeriveKey(HashAlgorithmName.SHA256, key, 32, salt, "DPS2 client proof"u8.ToArray());
        await stream.WriteAsync(proof, timeout.Token);

        using var channel = new RecordCipher(key, salt, "DPS3 server data"u8);
        using var reply = new RecordCipher(key, salt, "DPS3 client selection"u8);
        var header = new byte[4];
        await channel.Read(stream, header, timeout.Token);
        int length = BinaryPrimitives.ReadInt32BigEndian(header);
        if (length is <= 0 or > 8 * 1024 * 1024)
            throw new InvalidDataException("同期情報が大きすぎます。");
        var metadata = new byte[length];
        for (int offset = 0; offset < length; offset += ChunkSize)
            await channel.Read(stream, metadata.AsMemory(offset, Math.Min(length - offset, ChunkSize)), timeout.Token);
        var plan = PlanRules.ReadPlan(new MemoryStream(metadata), gameBuild);
        timeout.CancelAfter(TimeSpan.FromMinutes(15));
        progress?.Report((0, 0, "手元のファイルを照合しています…"));
        var descriptors = plan.Files!;
        var groups = descriptors.Select(f => f.Size).ToHashSet();
        var local = await Task.Run(() => MatchLocal(reusable, groups, timeout.Token), timeout.Token);
        var request = plan.Files!.Select(file => local.ContainsKey((file.Size, file.Sha256)) ? (byte)0 : (byte)1).ToArray();
        long total = plan.Files!.Where((_, index) => request[index] != 0).Sum(file => file.Size);
        if (approve != null)
        {
            var matches = plan.Files!.Where((_, index) => request[index] == 0).Select(file => file.Path).ToHashSet(StringComparer.Ordinal);
            var choice = await approve(plan, matches, total, timeout.Token);
            if (!choice.Approved)
                throw new OperationCanceledException("参加者が同期を中止しました。", stop);
            if (choice.DeclinedFolders is { Count: > 0 } declined)
            {
                if (!declined.IsSubsetOf(OptionalFolders(plan)))
                    throw new InvalidDataException("必須ファイルを解除できません。");
                for (int index = 0; index < request.Length; index++)
                    if (declined.Contains(FolderOf(descriptors[index].Path))) request[index] = 2;
                var selectedPlan = plan with { Mods = plan.Mods.Where(mod => !declined.Contains(mod.Folder ?? "")).ToArray(),
                    Files = descriptors.Where((_, index) => request[index] != 2).ToArray() };
                metadata = System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(selectedPlan);
                total = descriptors.Where((_, index) => request[index] == 1).Sum(file => file.Size);
            }
        }
        long received = 0;
        long lastReport = Environment.TickCount64;
        await reply.Write(stream, request, timeout.Token);
        var buffer = new byte[ChunkSize];
        using (var zip = ZipFile.Open(destination, ZipArchiveMode.Create))
        {
            using (var output = zip.CreateEntry(PlanRules.Metadata).Open())
                await output.WriteAsync(metadata, timeout.Token);
            for (int index = 0; index < plan.Files!.Length; index++)
            {
                if (request[index] == 2) continue;
                var file = plan.Files[index];
                progress?.Report((received, total, file.Path));
                using var output = zip.CreateEntry(file.Path, CompressionLevel.Fastest).Open();
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                await using var localInput = request[index] == 0 ? File.OpenRead(local[(file.Size, file.Sha256)]) : null;
                long remaining = file.Size;
                while (remaining > 0)
                {
                    int size = (int)Math.Min(remaining, buffer.Length);
                    if (localInput == null)
                    {
                        await channel.Read(stream, buffer.AsMemory(0, size), timeout.Token);
                        received += size;
                    }
                    else
                        await localInput.ReadExactlyAsync(buffer.AsMemory(0, size), timeout.Token);
                    await output.WriteAsync(buffer.AsMemory(0, size), timeout.Token);
                    hash.AppendData(buffer, 0, size);
                    remaining -= size;
                    if (Environment.TickCount64 - lastReport >= 150)
                    {
                        progress?.Report((received, total, file.Path));
                        lastReport = Environment.TickCount64;
                    }
                }
                if ((localInput != null && localInput.ReadByte() != -1) ||
                    Convert.ToHexString(hash.GetHashAndReset()) != file.Sha256)
                    throw new InvalidDataException($"転送中にファイルの内容が変化しました: {file.Path}");
            }
        }
        progress?.Report((received, total, "受信ファイルを検証しています…"));
        await reply.Write(stream, new byte[] { 1 }, timeout.Token);
    }

    internal static HashSet<string> OptionalFolders(Plan plan)
    {
        var needed = plan.Mods.SelectMany(mod => mod.Dependencies ?? []).Select(dep => dep.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return plan.Mods.Where(mod => mod.Optional && !mod.AffectsGameplay && !needed.Contains(mod.Id) &&
            plan.Gameplay?.ContainsKey(mod.Id) != true && !string.IsNullOrWhiteSpace(mod.Folder))
            .Select(mod => mod.Folder!).Where(folder => plan.Mods.Count(mod => mod.Folder == folder) == 1).ToHashSet(StringComparer.Ordinal);
    }

    private static string FolderOf(string path) => path.Split('/', 2)[0];

    private static Dictionary<(long, string), string> MatchLocal(IEnumerable<string> paths, HashSet<long> sizes, CancellationToken stop)
    {
        var result = new Dictionary<(long, string), string>();
        foreach (string path in paths)
        {
            stop.ThrowIfCancellationRequested();
            try
            {
                long size = new FileInfo(path).Length;
                if (sizes.Contains(size))
                    result.TryAdd((size, SafeFiles.Hash(path)), path);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return result;
    }

    private static async Task WriteChunks(Stream stream, RecordCipher cipher, ReadOnlyMemory<byte> data, CancellationToken stop)
    {
        for (int offset = 0; offset < data.Length; offset += ChunkSize)
            await cipher.Write(stream, data.Slice(offset, Math.Min(data.Length - offset, ChunkSize)), stop);
    }

    private sealed class RecordCipher : IDisposable
    {
        private readonly AesGcm cipher;
        private readonly byte[] packet = new byte[ChunkSize + TagSize];
        private readonly byte[] nonce = new byte[12];
        private ulong sequence;

        internal RecordCipher(byte[] key, byte[] salt, ReadOnlySpan<byte> domain)
        {
            byte[] derived = HKDF.DeriveKey(HashAlgorithmName.SHA256, key, 32, salt, domain.ToArray());
            try { cipher = new AesGcm(derived, TagSize); }
            finally { CryptographicOperations.ZeroMemory(derived); }
        }

        internal async ValueTask Write(Stream stream, ReadOnlyMemory<byte> data, CancellationToken stop)
        {
            BinaryPrimitives.WriteUInt64BigEndian(nonce.AsSpan(4), sequence++);
            cipher.Encrypt(nonce, data.Span, packet.AsSpan(0, data.Length), packet.AsSpan(data.Length, TagSize));
            await stream.WriteAsync(packet.AsMemory(0, data.Length + TagSize), stop);
        }

        internal async ValueTask Read(Stream stream, Memory<byte> data, CancellationToken stop)
        {
            await stream.ReadExactlyAsync(packet.AsMemory(0, data.Length + TagSize), stop);
            BinaryPrimitives.WriteUInt64BigEndian(nonce.AsSpan(4), sequence++);
            cipher.Decrypt(nonce, packet.AsSpan(0, data.Length), packet.AsSpan(data.Length, TagSize), data.Span);
        }

        public void Dispose() => cipher.Dispose();
    }

    public void Dispose() => _ = DisposeAsync();

    public ValueTask DisposeAsync()
    {
        if (cleanup != null)
            return new ValueTask(cleanup);
        shutdown.Cancel();
        listener.Stop();
        cleanup = Finish();
        return new ValueTask(cleanup);
    }

    private async Task Finish()
    {
        try { await serving.ConfigureAwait(false); }
        finally
        {
            CryptographicOperations.ZeroMemory(secret);
            shutdown.Dispose();
            try { File.Delete(archive); }
            catch (IOException ex) { System.Diagnostics.Trace.WriteLine(ex.Message); }
            catch (UnauthorizedAccessException ex) { System.Diagnostics.Trace.WriteLine(ex.Message); }
        }
    }
}

