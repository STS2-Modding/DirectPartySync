using System.Diagnostics;
using System.Threading.Channels;
using DirectPartySync;

string root = Path.Combine(Path.GetTempPath(), "DPSWire-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(root);
try
{
    string mandatory = Path.Combine(root, "Required.json");
    string optional = Path.Combine(root, "Media.json");
    string audio = Path.Combine(root, "voice.ogg");
    File.WriteAllText(mandatory, """{"id":"Required"}""");
    File.WriteAllText(optional, """{"id":"Media"}""");
    File.WriteAllBytes(audio, [1, 2, 3, 4, 5]);
    void Rejected(string label, Action action)
    {
        try { action(); }
        catch (InvalidDataException) { return; }
        throw new InvalidOperationException($"Accepted: {label}");
    }
    foreach (string name in new[] { "mod0/../escape.json", "mod0/tool.exe", "loose.json", "mod0/CON.json", "mod0\\back.json" })
        Rejected($"package name {name}", () => Package.Create(Path.Combine(root, Guid.NewGuid().ToString("N") + ".zip"),
            new Plan("test/current", []), new Dictionary<string, string> { [name] = audio }, CancellationToken.None));
    Console.WriteLine("PASS: unsafe package names are refused");
    string source = Path.Combine(root, "source.zip");
    string received = Path.Combine(root, "received.zip");
    var plan = new Plan("test/current", [
        new Entry("Required", "1", true, Folder: "mod0"),
        new Entry("Media", "1", true, AffectsGameplay: false, Folder: "mod1", Optional: true)
    ]);
    Package.Create(source, plan, new Dictionary<string, string>
    {
        ["mod0/Required.json"] = mandatory, ["mod0/voices/voice.ogg"] = audio, ["mod1/Media.json"] = optional
    }, CancellationToken.None);

    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
    var a = Channel.CreateUnbounded<byte[]>();
    var b = Channel.CreateUnbounded<byte[]>();
    using var host = new Wire(a.Reader, b.Writer);
    using var guest = new Wire(b.Reader, a.Writer);
    string status = "";
    var sender = Transfer.Serve(host, source, value => status = value.ToString(), timeout.Token);
    await Transfer.Receive(guest, received, "test/current", [mandatory], null,
        (offer, matched, bytes, token) =>
        {
            if (File.Exists(received) || !matched.Contains("mod0/Required.json") || bytes != new FileInfo(optional).Length + new FileInfo(audio).Length)
                throw new InvalidOperationException("Invalid pre-approval state");
            return Task.FromResult(new DownloadChoice(true, new HashSet<string> { "mod1" }));
        }, timeout.Token);
    await sender;
    using (var staged = Package.Stage(received, Path.Combine(root, "staged"), "test/current", timeout.Token))
        if (staged.Plan.Mods.Single().Id != "Required" || status != "transfer.status.received" ||
            !File.ReadAllBytes(Path.Combine(staged.Folder, "mod0", "voices", "voice.ogg")).SequenceEqual(File.ReadAllBytes(audio)))
            throw new InvalidOperationException("Optional refusal or receipt failed");
    Console.WriteLine("PASS: Stream protocol, approval before files, identical-file reuse, optional refusal, staged SHA-256");

    // Three players joining at once, served from the same package; the set in a DownloadChoice is what is refused. Every guest holds back its
    // answer until all three have been offered the files, so the transfers really overlap.
    int offered = 0;
    var everyone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
    using var together = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    async Task<string> Guest(int number, bool wantsMedia)
    {
        var down = Channel.CreateUnbounded<byte[]>();
        var up = Channel.CreateUnbounded<byte[]>();
        using var hostSide = new Wire(up.Reader, down.Writer);
        using var guestSide = new Wire(down.Reader, up.Writer);
        string mine = Path.Combine(root, $"received{number}.zip");
        var serving = Transfer.Serve(hostSide, source, _ => { }, together.Token);
        await Transfer.Receive(guestSide, mine, "test/current", [mandatory], null,
            async (offer, matched, bytes, token) =>
            {
                if (Interlocked.Increment(ref offered) == 3) everyone.SetResult();
                await everyone.Task.WaitAsync(token);
                return new DownloadChoice(true, new HashSet<string>(wantsMedia ? [] : ["mod1"]));
            }, together.Token);
        await serving;
        return mine;
    }
    bool[] choices = [true, false, true];
    var files = await Task.WhenAll(choices.Select((wantsMedia, i) => Guest(i, wantsMedia)));
    for (int i = 0; i < 3; i++)
    {
        using var staged = Package.Stage(files[i], Path.Combine(root, $"staged{i}"), "test/current", together.Token);
        bool media = File.Exists(Path.Combine(staged.Folder, "mod1", "Media.json"));
        bool voice = File.ReadAllBytes(Path.Combine(staged.Folder, "mod0", "voices", "voice.ogg")).SequenceEqual(File.ReadAllBytes(audio));
        if (!voice || media != choices[i] || staged.Plan.Mods.Length != (choices[i] ? 2 : 1))
            throw new InvalidOperationException($"Guest {i + 1} of 3 received the wrong set");
    }
    Console.WriteLine("PASS: three guests served at the same time, each got the files of its own choice");
}
catch (Exception error) { Console.Error.WriteLine(error); Environment.ExitCode = 1; }
finally { Directory.Delete(root, true); }

sealed class Wire(ChannelReader<byte[]> input, ChannelWriter<byte[]> output) : Stream
{
    private byte[] chunk = [];
    private int offset;
    public override bool CanRead => true;
    public override bool CanWrite => true;
    public override bool CanSeek => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken stop = default)
        => output.WriteAsync(buffer.ToArray(), stop);
    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken stop = default)
    {
        if (offset >= chunk.Length) { chunk = await input.ReadAsync(stop); offset = 0; }
        int count = Math.Min(chunk.Length - offset, buffer.Length);
        chunk.AsMemory(offset, count).CopyTo(buffer);
        offset += count;
        return count;
    }
}
