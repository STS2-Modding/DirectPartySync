using DirectPartySync;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;

string work = Path.Combine(Path.GetTempPath(), "DirectPartySyncTest-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(work);
try
{
    string manifest = Path.Combine(work, "Skin.json");
    string pck = Path.Combine(work, "Skin.pck");
    File.WriteAllText(manifest, """{"id":"Skin","version":"1.0.0"}""");
    byte[] content = System.Security.Cryptography.RandomNumberGenerator.GetBytes(300_000);
    File.WriteAllBytes(pck, content);
    var plan = new Plan("fixture", [new Entry("Skin", "1.0.0", true)]);
    string zipPath = Path.Combine(work, "host.zip");
    Package.Create(zipPath, plan, new Dictionary<string,string>
    {
        ["mod0000/Skin.json"] = manifest,
        ["mod0000/Skin.pck"] = pck
    }, CancellationToken.None);

    string received = Path.Combine(work, "guest.zip");
    string reused = Path.Combine(work, "reuse.zip");
    await using (var host = new Transfer(zipPath, 0))
    {
        string invite = host.Invite("127.0.0.1");
        string wrongInvite = invite[..^64] + new string('0', 64);
        await RejectAsync(() => Transfer.Receive(wrongInvite, received, CancellationToken.None));
        await Transfer.Receive(invite, received, CancellationToken.None);
        var progress = new TransferProgress();
        await Transfer.Receive(invite, reused, CancellationToken.None, "fixture", [manifest, pck], progress);
        if (progress.Total != 0 || !progress.Finished)
            throw new Exception("Expected SHA-256 matches to use zero transfer bytes");
    }
    Reject(() => Package.Stage(received, Path.Combine(work, "wrong"), "other", CancellationToken.None));
    using (var guest = Package.Stage(received, Path.Combine(work, "guest"), "fixture", CancellationToken.None))
    {
        if (guest.Plan.Mods.Single().Id != "Skin" ||
            !File.ReadAllBytes(Path.Combine(guest.Folder, "mod0000", "Skin.pck")).SequenceEqual(content))
            throw new Exception("Archive content changed");
    }
    using (var tampered = ZipFile.Open(reused, ZipArchiveMode.Update))
    {
        tampered.GetEntry("mod0000/Skin.pck")!.Delete();
        using var wrong = tampered.CreateEntry("mod0000/Skin.pck").Open();
        wrong.Write(new byte[content.Length]);
    }
    Reject(() => Package.Stage(reused, Path.Combine(work, "tampered"), "fixture", CancellationToken.None));

    foreach (string bad in new[] { "../outside.pck", "mod/..\\outside.pck", "mod/NUL.pck", "mod/file.pck:stream", "mod/start.exe" })
    {
        string invalid = Path.Combine(work, Guid.NewGuid() + ".zip");
        using (var zip = ZipFile.Open(invalid, ZipArchiveMode.Create))
        {
            using (var metadata = zip.CreateEntry("plan.json").Open())
                JsonSerializer.Serialize(metadata, plan with { Files = [new Payload(bad, 1, new string('0', 64))] });
            using var entry = zip.CreateEntry(bad).Open();
            entry.WriteByte(0);
        }
        Reject(() => Package.Stage(invalid, Path.Combine(work, "rejected"), "fixture", CancellationToken.None));
    }
    string modRoot = Path.Combine(work, "item");
    string At(string relative) => Path.Combine(modRoot, relative.Replace('/', Path.DirectorySeparatorChar));
    var all = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        { [At("mod.json")] = "Shared", [At("private/private.json")] = "Private" };
    var shared = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [At("mod.json")] = "Shared" };
    foreach (string name in new[] { "variants.manifest", "compat/0.1/compat-target.txt", "assets.rpak", "lang/ja.lang" })
        if (!PlanRules.IsModData(modRoot, At(name), all, shared))
            throw new Exception("Data file of a shared MOD was left out: " + name);
    foreach (string name in new[] { "private/notes.txt", "private/sub/settings.cfg", "tool.exe", "run.bat", "debug.log" })
        if (PlanRules.IsModData(modRoot, At(name), all, shared))
            throw new Exception("File must not be shared: " + name);

    string held = Path.Combine(work, "held"), moved = Path.Combine(work, "moved");
    Directory.CreateDirectory(Path.Combine(held, "sub"));
    File.WriteAllText(Path.Combine(held, "sub", "assets.rpak"), "data");
    using (new FileStream(Path.Combine(held, "sub", "assets.rpak"), FileMode.Open, FileAccess.Read,
               FileShare.Read | FileShare.Delete))
    {
        SafeFiles.MoveTree(held, moved);
        if (File.ReadAllText(Path.Combine(moved, "sub", "assets.rpak")) != "data" ||
            File.Exists(Path.Combine(held, "sub", "assets.rpak")))
            throw new Exception("A folder held open was not moved");
    }

    var lazy = new LoadedAssembly("Skin", new string('A', 64));
    var other = new LoadedAssembly("Skin", new string('B', 64));
    var cosmetic = new Entry("Skin", "1", true, AffectsGameplay: false, Folder: "mod0000", Assemblies: [lazy]);
    Payload[] sent = [new Payload("mod0000/Skin.dll", 1, new string('A', 64))];
    if (!PlanRules.SameAssemblies(cosmetic, [], sent) ||
        !PlanRules.SameAssemblies(cosmetic with { Assemblies = [] }, [lazy], sent) ||
        PlanRules.SameAssemblies(cosmetic, [other], sent) ||
        PlanRules.SameAssemblies(cosmetic with { AffectsGameplay = true }, [], sent) ||
        PlanRules.SameAssemblies(cosmetic, [], []))
        throw new Exception("Assembly comparison is wrong");

    // A copy adapted in memory has no file: accepted only for a skin, and only under the name of a sent DLL.
    var rebuilt = new LoadedAssembly("Skin", null);
    var chosen = cosmetic with { Assemblies = [rebuilt] };
    if (!PlanRules.SameAssemblies(chosen, [], sent) ||
        !PlanRules.SameAssemblies(cosmetic with { Assemblies = [] }, [rebuilt], sent) ||
        PlanRules.SameAssemblies(chosen with { AffectsGameplay = true }, [], sent) ||
        PlanRules.SameAssemblies(chosen, [], []) ||
        PlanRules.SameAssemblies(cosmetic with { Assemblies = [] }, [new LoadedAssembly("Else", null)], sent))
        throw new Exception("Assembly comparison is wrong");

    // A DLL whose file is not named after the assembly inside it (a real skin is shipped that way).
    var renamedRoot = Path.Combine(Path.GetTempPath(), "dps-smoke-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(Path.Combine(renamedRoot, "mod0000"));
    try
    {
        var self = typeof(LoadedAssembly).Assembly;
        File.Copy(self.Location, Path.Combine(renamedRoot, "mod0000", "Renamed.dll"));
        Payload[] renamed = [new Payload("mod0000/Renamed.dll", 1, new string('A', 64))];
        var inside = cosmetic with { Assemblies = [new LoadedAssembly(self.GetName().Name!, null)] };
        if (!PlanRules.SameAssemblies(inside, [], renamed, renamedRoot) || PlanRules.SameAssemblies(inside, [], renamed) ||
            PlanRules.SameAssemblies(chosen, [], renamed, renamedRoot))
            throw new Exception("The name inside a DLL is not compared correctly");
    }
    finally { Directory.Delete(renamedRoot, true); }

    Console.WriteLine("PASS: encrypted loopback, access key, zero-byte differential, SHA-256 tamper rejection, skin settings, game build and unsafe paths");
}
catch (Exception ex)
{
    Console.Error.WriteLine(ex);
    Environment.ExitCode = 1;
}
finally
{
    try { Directory.Delete(work, true); }
    catch (Exception ex)
    {
        Console.Error.WriteLine(ex);
        Environment.ExitCode = 1;
    }
}

static void Reject(Action action)
{
    try { action(); }
    catch (InvalidDataException) { return; }
    throw new Exception("Expected invalid package to be rejected");
}

static async Task RejectAsync(Func<Task> action)
{
    try { await action(); }
    catch (Exception ex) when (ex is IOException or System.Security.Authentication.AuthenticationException) { return; }
    throw new Exception("Expected invalid intent to be rejected");
}

sealed class TransferProgress : IProgress<(long Bytes, long Total, string Status)>
{
    public long Total { get; private set; }
    public bool Finished { get; private set; }
    public void Report((long Bytes, long Total, string Status) value)
    {
        Total = value.Total;
        Finished = value.Status.StartsWith("受信ファイル");
    }
}
