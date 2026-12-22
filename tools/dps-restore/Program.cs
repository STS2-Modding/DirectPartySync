using System.Diagnostics;
using System.Text;

// Restores the MOD folders and settings a party sync changed, without starting the game.
Console.OutputEncoding = Encoding.UTF8;
// The messages of the shared restore code follow the system language; this tool's own lines stay as they are.
Loc.Initialize(() => System.Globalization.CultureInfo.CurrentUICulture.Name, null);
const string Usage = """
    使い方: dps-restore --game <Slay the Spire 2 のフォルダ> [list | show | restore] [--one] [--replace]
      list     バックアップの一覧(既定)
      show     いま有効な同期の内容と、同期後に変更されたもの
      restore  最初の同期より前へ戻す。--one は直近の 1 回だけ。
               同期後に変更されたものは残す。--replace はコピーを保存してから戻す。
    """;
string? game = null;
string command = "list";
bool one = false, replace = false;
for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--game" && i + 1 < args.Length) game = Path.GetFullPath(args[++i]);
    else if (args[i] == "--one") one = true;
    else if (args[i] == "--replace") replace = true;
    else if (args[i] is "list" or "show" or "restore") command = args[i];
    else { Console.WriteLine(Usage); return 2; }
}
if (game == null || !Directory.Exists(game)) { Console.WriteLine(Usage); return 2; }
string work = Path.Combine(game, "DirectPartySyncData");
if (!Directory.Exists(work)) { Console.WriteLine("同期の記録はありません。"); return 0; }

try
{
    string? active = Journal.Active(work);
    if (command == "list")
    {
        foreach (string folder in Directory.GetDirectories(work, Journal.Prefix + "*").OrderBy(Directory.GetCreationTimeUtc))
        {
            string state;
            try { state = Journal.Load(folder)?.Status.State.ToString() ?? "旧形式"; }
            catch (InvalidDataException) { state = "読めません"; }
            string name = Path.GetFileName(folder);
            Console.WriteLine($"{(name == active ? "*" : " ")} {name}  {Directory.GetCreationTime(folder):yyyy-MM-dd HH:mm}  {state}");
        }
        return 0;
    }
    if (command == "show")
    {
        if (active == null) { Console.WriteLine("有効な同期はありません。"); return 0; }
        var journal = Journal.Load(Path.Combine(work, active));
        if (journal == null) { Console.WriteLine($"{active} は旧形式です。ゲーム内の復元を使ってください。"); return 1; }
        foreach (var step in journal.Plan.Steps)
            Console.WriteLine(step.Kind == "move" ? $"移動 {step.From} → {step.To}" : $"変更 {step.Target}");
        foreach (string path in journal.Conflicts(Store(journal)))
            Console.WriteLine($"同期後に変更あり: {path}");
        return 0;
    }

    if (Running(game)) { Console.WriteLine("このフォルダのゲームが起動中です。終了してから実行してください。"); return 1; }
    var resolution = replace ? Resolution.Replace : Resolution.Keep;
    using var held = Journal.Lock(work);
    int restored = 0;
    foreach (var journal in Journal.Interrupted(work).ToArray())
    {
        Report(journal, journal.Restore(Store(journal), journal.Status.State == JournalState.Restoring ? journal.Status.Resolution : resolution));
        restored++;
    }
    var seen = new HashSet<string>();
    while (!(one && restored > 0) && Journal.Active(work) is { } name)
    {
        if (!seen.Add(name)) throw new InvalidDataException("バックアップの参照が循環しています。");
        var journal = Journal.Load(Path.Combine(work, name));
        if (journal == null)
        {
            Console.WriteLine($"{name} は旧形式のバックアップです。ここから先はゲーム内の「同期前に復元」を使ってください。");
            return 1;
        }
        Report(journal, journal.Restore(Store(journal), resolution));
        restored++;
    }
    Console.WriteLine($"{restored} 件を復元しました。");
    return 0;
}
catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
{
    Console.WriteLine($"失敗しました。記録は残っています: {Loc.Describe(error)}");
    return 1;
}

static IModListStore Store(Journal journal) => new SettingsFileStore(
    journal.Plan.Steps.FirstOrDefault(step => step.Kind == "modlist")?.Target ?? "settings.save");

void Report(Journal journal, string[] changed)
{
    foreach (string path in changed)
        Console.WriteLine(replace ? $"コピーを保存して戻しました: {path}" : $"変更されていたので残しました: {path}");
}

static bool Running(string game) => Process.GetProcessesByName("SlayTheSpire2").Any(process =>
{
    // A process that cannot be inspected counts as this game.
    try { return process.MainModule!.FileName.StartsWith(game + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase); }
    catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException) { return true; }
});
