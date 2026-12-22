// Translation files and lookup: every key used in the source exists in every language, the languages agree on
// placeholders, the fallback order holds, languages are found from the files, and bad files are ignored.
//   dotnet run -c Release --project tests/I18nTests
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
int failed = 0;
void Check(bool passed, string what)
{
    Console.WriteLine($"{(passed ? "ok  " : "FAIL")} {what}");
    if (!passed) failed++;
}

string Root()
{
    for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder != null; folder = folder.Parent)
        if (Directory.Exists(Path.Combine(folder.FullName, "lang")) && Directory.Exists(Path.Combine(folder.FullName, "src"))) return folder.FullName;
    throw new InvalidOperationException("repository not found");
}
string root = Root();
var files = Directory.GetFiles(Path.Combine(root, "lang"), "*.json").OrderBy(file => file, StringComparer.Ordinal).ToArray();
var languages = files.ToDictionary(file => Path.GetFileNameWithoutExtension(file),
    file => Translations.Parse(File.ReadAllText(file, Encoding.UTF8)), StringComparer.OrdinalIgnoreCase);

// 1. The files themselves.
Check(languages.Values.All(texts => texts != null), "every lang/*.json is a flat object of non-empty texts");
Check(languages.ContainsKey(Translations.BaseLanguage) && languages.ContainsKey(Translations.FallbackLanguage),
    "the base language and English have a file");
var baseTexts = languages[Translations.BaseLanguage]!;
foreach (var (tag, texts) in languages.Where(pair => pair.Value != null))
{
    var missing = baseTexts.Keys.Except(texts!.Keys).ToArray();
    var extra = texts.Keys.Except(baseTexts.Keys).ToArray();
    Check(missing.Length == 0 && extra.Length == 0, $"{tag}: same keys as {Translations.BaseLanguage} (missing {string.Join(",", missing.Take(5))}; extra {string.Join(",", extra.Take(5))})");
    var different = baseTexts.Keys.Where(key => texts.TryGetValue(key, out string? text) &&
        !Translations.Placeholders(text).SequenceEqual(Translations.Placeholders(baseTexts[key]))).ToArray();
    Check(different.Length == 0, $"{tag}: same placeholders per key (differ: {string.Join(",", different.Take(5))})");
    Check(texts.Values.All(text => text.Trim().Length > 0), $"{tag}: no empty texts");
    Check(texts.Keys.All(key => Regex.IsMatch(key, @"^[a-z][A-Za-z0-9]*(\.[A-Za-z0-9]+)+$")), $"{tag}: keys are area.name");
}
Check(languages.Where(pair => pair.Value != null).All(pair => File.ReadAllBytes(files.First(file =>
        Path.GetFileNameWithoutExtension(file).Equals(pair.Key, StringComparison.OrdinalIgnoreCase))) is not [0xEF, 0xBB, 0xBF, ..]),
    "the files are UTF-8 without a byte order mark");

// 2. The source and the files agree.
string[] allKeys = [.. baseTexts.Keys];
var areas = allKeys.Select(key => key.Split('.')[0]).ToHashSet(StringComparer.Ordinal);
var called = new Regex(@"(?:\bT|Loc\.T|\bnew Msg|\bMsg)\(\s*""((?:[^""\\]|\\.)*)""", RegexOptions.Compiled);
var literal = new Regex(@"""([a-z][A-Za-z0-9]*(?:\.[A-Za-z0-9]+)+)""", RegexOptions.Compiled);
var japanese = new Regex("[\u3040-\u30ff\u4e00-\u9fff\uff00-\uffef]", RegexOptions.Compiled);
string[] FileSuffixes = ["json", "lock", "save", "cfg", "txt", "zip", "dll", "pck", "tmp", "log", "bak"];
var used = new SortedDictionary<string, string>(StringComparer.Ordinal);
var leftovers = new List<string>();
foreach (string file in Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
             .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") &&
                            !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")))
{
    string name = Path.GetRelativePath(root, file);
    var lines = File.ReadAllLines(file);
    for (int i = 0; i < lines.Length; i++)
    {
        string line = lines[i];
        if (line.TrimStart().StartsWith("//", StringComparison.Ordinal)) continue;
        foreach (Match match in called.Matches(line)) used.TryAdd(match.Groups[1].Value, $"{name}:{i + 1}");
        // A key may also be held in a field or a table before it is looked up.
        // File names look like keys (plan.json, journal.lock); they are not.
        foreach (Match match in literal.Matches(line))
            if (areas.Contains(match.Groups[1].Value.Split('.')[0]) && !FileSuffixes.Contains(match.Groups[1].Value.Split('.')[^1]))
                used.TryAdd(match.Groups[1].Value, $"{name}:{i + 1}");
        // Log lines are for people who read logs, not for players.
        if (japanese.IsMatch(line) && !line.Contains("GD.", StringComparison.Ordinal) && !name.Contains($"{Path.DirectorySeparatorChar}Infrastructure{Path.DirectorySeparatorChar}") &&
            (name.Contains("Domain") || name.Contains("Presentation") || name.Contains("Contracts")))
            leftovers.Add($"{name}:{i + 1}");
    }
}
Check(used.Count > 100, $"the scan found the keys used in the source ({used.Count})");
foreach (var language in languages.Where(pair => pair.Value != null))
{
    var absent = used.Where(pair => !language.Value!.ContainsKey(pair.Key)).Select(pair => $"{pair.Key} ({pair.Value})").ToArray();
    Check(absent.Length == 0, $"{language.Key}: every key used in the source exists {string.Join(", ", absent.Take(5))}");
}
var unused = allKeys.Where(key => !used.ContainsKey(key)).ToArray();
Check(unused.Length == 0, $"every key in {Translations.BaseLanguage}.json is used in the source {string.Join(", ", unused.Take(5))}");
Check(leftovers.Count == 0, $"Domain, Presentation and Contracts hold no Japanese text {string.Join(", ", leftovers.Take(5))}");

// 3. The order of fallback.
Translations Make(params (string Tag, string Key, string Text)[] rows) => new(rows.GroupBy(row => row.Tag).Select(group =>
    new KeyValuePair<string, IReadOnlyDictionary<string, string>>(group.Key, group.ToDictionary(row => row.Key, row => row.Text))));
var chain = Make(("ja", "a", "ja-a"), ("ja", "b", "ja-b"), ("ja", "c", "ja-c"), ("en", "a", "en-a"), ("en", "b", "en-b"),
    ("pt", "a", "pt-a"), ("pt-BR", "a", "ptbr-a"), ("pt-BR", "z", "ptbr-z"), ("pt", "d", "pt-d"));
Check(chain.Get("pt-BR", "a") == "ptbr-a", "fallback: the exact tag first");
Check(chain.Get("pt_BR", "a") == "ptbr-a", "fallback: an underscore is read as a hyphen");
Check(chain.Get("pt-br", "a") == "ptbr-a", "fallback: tags are not case sensitive");
Check(chain.Get("pt-BR", "d") == "pt-d", "fallback: then the primary language (pt-BR to pt)");
Check(chain.Get("pt-PT", "a") == "pt-a", "fallback: a region without a file uses the primary language");
Check(chain.Get("pt-BR", "c") == "ja-c", "fallback: then the base language");
Check(chain.Get("pt-BR", "b") == "ja-b", "fallback: the base language comes before English");
Check(chain.Get("fr", "a") == "ja-a", "fallback: a language without a file shows the base language");
Check(chain.Get(null, "a") == "ja-a" && chain.Get("", "a") == "ja-a", "fallback: no locale shows the base language");
var withoutBase = Make(("en", "e", "en-e"), ("de", "x", "de-x"));
Check(withoutBase.Get("de", "e") == "en-e", "fallback: English when the base language lacks the key");
Check(chain.Get("de", "nowhere") == "nowhere", "fallback: the key itself when nothing has it");
Check(Make().Get("ja", "k.y") == "k.y", "fallback: the key itself with no language at all");
Check(Make(("ja", "a", "x")).Get("ja-JP", "a") == "x", "fallback: ja-JP reads the ja file");
Check(chain.Get("pt", "a") != "", "a text is never empty");

// 4. Arguments.
string F(string template, params object?[] args) => Translations.Format(template, args);
Check(F("{0} and {1}", "a", "b") == "a and b", "format: arguments in order");
Check(F("{1} {0}", "a", "b") == "b a", "format: arguments out of order");
Check(F("{0} {1}", "a") == "a {1}", "format: a missing argument stays as written");
Check(F("{0}", "a", "b", "c") == "a", "format: extra arguments are ignored");
Check(F("{0}") == "{0}" && F("plain") == "plain", "format: no arguments");
Check(F("{0:N1} MiB", 1234.56) == "1,234.6 MiB", "format: a format string is applied");
Check(F("{0:N1}", "text") == "text", "format: a format string on text is ignored");
Check(F("{0}", (object?)null) == "", "format: null is empty");
Check(F("{{0}} {0}", "a") == "{0} a", "format: doubled braces are braces");
Check(F("{x} {", "a") == "{x} {" && F("}", "a") == "}" && F("{0", "a") == "{0", "format: broken placeholders stay as text");
Check(F("{99999999999}", "a") == "{99999999999}", "format: a huge number is no placeholder");
Check(F("{0:Q?}", 5) == "5" || F("{0:Q?}", 5).Length > 0, "format: a bad format string does not throw");
Check(Make(("ja", "n", "x {0}")).Get("ja", "n", new Msg("n", "inner")) is { Length: > 0 }, "format: a message as argument");
var nested = Make(("ja", "outer", "[{0}]"), ("ja", "inner", "<{0}>"));
Check(nested.Get("ja", "outer", new Msg("inner", 5)) == "[<5>]", "format: a message argument is translated too");
Check(Translations.Placeholders("{0} {2:N1} {{9}} {0}").SequenceEqual([0, 2]), "placeholders: numbers found, escapes skipped");

// 5. Languages come from the files.
string work = Path.Combine(Path.GetTempPath(), "dps-i18n-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(work);
try
{
    var assembly = typeof(Loc).Assembly;
    var embedded = Translations.Load(assembly, null);
    var onDisk = files.Select(Path.GetFileNameWithoutExtension).Order(StringComparer.OrdinalIgnoreCase).ToArray();
    Check(embedded.Languages.SequenceEqual(onDisk!), $"the embedded languages are the files of lang/ ({string.Join(" ", embedded.Languages)})");
    Check(embedded.Get("ja", allKeys[0]) == baseTexts[allKeys[0]], "an embedded text is found");

    File.WriteAllText(Path.Combine(work, "xx.json"), "{ \"update.later\": \"XX-later\" }");
    File.WriteAllText(Path.Combine(work, "xx-YY.json"), "{ \"update.later\": \"XXYY-later\" }");
    File.WriteAllText(Path.Combine(work, "en.json"), "{ \"update.later\": \"EN-override\" }");
    var found = Translations.Load(assembly, work);
    Check(found.Has("xx") && found.Languages.Contains("xx"), "a new language file is found without any change of code");
    Check(found.Get("xx", "update.later") == "XX-later", "the new language is used for its locale");
    Check(found.Get("xx-YY", "update.later") == "XXYY-later" && found.Get("xx-ZZ", "update.later") == "XX-later", "regions of the new language");
    Check(found.Get("xx", "common.close") == baseTexts["common.close"], "the new language falls back for keys it lacks");
    Check(found.Get("en", "update.later") == "EN-override" && found.Get("en", "common.close") == languages["en"]!["common.close"],
        "a file of an existing language adds to it");

    // Files that must be ignored.
    string bad = Path.Combine(work, "bad");
    Directory.CreateDirectory(bad);
    File.WriteAllText(Path.Combine(bad, "aa.json"), "{ not json");
    File.WriteAllText(Path.Combine(bad, "ab.json"), "[\"a\"]");
    File.WriteAllText(Path.Combine(bad, "ac.json"), "{ \"k\": 5 }");
    File.WriteAllText(Path.Combine(bad, "ad.json"), "{ \"k\": \"\" }");
    File.WriteAllText(Path.Combine(bad, "ae.json"), "{ \"k\": { \"x\": \"y\" } }");
    File.WriteAllText(Path.Combine(bad, "af.json"), "{ \"" + new string('k', 200) + "\": \"long key\" }");
    File.WriteAllText(Path.Combine(bad, "ag.json"), "{ \"k\": \"" + new string('v', Translations.MaxValueLength + 1) + "\" }");
    File.WriteAllText(Path.Combine(bad, "ah.json"), "{ \"k\": \"" + new string('v', Translations.MaxFileBytes) + "\" }");
    File.WriteAllText(Path.Combine(bad, "not a tag!.json"), "{ \"k\": \"v\" }");
    File.WriteAllText(Path.Combine(bad, "ai.txt"), "{ \"k\": \"v\" }");
    File.WriteAllBytes(Path.Combine(bad, "aj.json"), [0xFF, 0xFE, 0x00, 0x01]);
    File.WriteAllText(Path.Combine(bad, "ak.json"), "{ \"k\": \"fine\" }");
    var entries = string.Join(",", Enumerable.Range(0, Translations.MaxEntries + 1).Select(n => $"\"k{n}\":\"v\""));
    File.WriteAllText(Path.Combine(bad, "al.json"), "{" + entries + "}");
    var ignored = Translations.Load(assembly, bad);
    Check(ignored.Languages.Except(embedded.Languages).SequenceEqual(["ak"]), $"malformed, oversized and oddly named files are ignored ({string.Join(" ", ignored.Languages.Except(embedded.Languages))})");
    Check(Translations.Load(assembly, Path.Combine(work, "missing")).Languages.SequenceEqual(embedded.Languages), "a missing folder is no problem");
    Check(Translations.Parse("") == null && Translations.Parse("null") == null, "empty and null JSON are refused");
    Check(Translations.Parse("{ // note\n \"a\": \"b\", }") is { Count: 1 }, "comments and a trailing comma are tolerated");
    var many = Enumerable.Range(0, Translations.MaxExternalFiles + 5).Select(n => $"q{n:D3}").ToArray();
    string crowd = Path.Combine(work, "crowd");
    Directory.CreateDirectory(crowd);
    foreach (string tag in many) File.WriteAllText(Path.Combine(crowd, tag + ".json"), "{ \"k\": \"v\" }");
    Check(Translations.Load(assembly, crowd).Languages.Except(embedded.Languages).Count() == Translations.MaxExternalFiles, "only a limited number of files is read");
}
finally { Directory.Delete(work, true); }

// 6. The static entry and errors that carry a message.
Loc.Use(Make(("ja", "k.a", "日本語 {0}"), ("en", "k.a", "English {0}")), () => "en-US");
Check(Loc.T("k.a", 1) == "English 1", "Loc.T: the game's language");
Loc.Use(Make(("ja", "k.a", "日本語 {0}"), ("en", "k.a", "English {0}")), () => throw new InvalidOperationException("no locale"));
Check(Loc.T("k.a", 1) == "日本語 1", "Loc.T: a failing locale source shows the base language");
Check(Loc.T("k.a") == "日本語 {0}" && Loc.T("k.a", 1, 2, 3) == "日本語 1", "Loc.T: missing and extra arguments");
var coded = Coded.Data(new Msg("k.a", "x"));
Check(coded is InvalidDataException && Loc.Describe(coded) == "日本語 x" && coded.Message == "k.a(x)", "Describe: a coded error is translated, its message stays a code");
Check(Loc.Describe(new IOException("plain")) == "plain" && Loc.DescribeBase(new AggregateException(coded)) == "日本語 x", "Describe: other errors keep their message; the inner error is found");
Check(new Msg("a", 1).Equals(new Msg("a", 1)) && !new Msg("a", 1).Equals(new Msg("a", 2)), "Msg: equal by key and arguments");

// 7. The real files, in the real order.
Loc.Initialize(() => "ja", null);
Check(Loc.Languages.Contains("ja") && Loc.Languages.Contains("en"), "Loc.Initialize: ja and en are there");
Check(Loc.T("common.close") == baseTexts["common.close"], "Loc.T with the real files (ja)");
Loc.Initialize(() => "en-GB", null);
Check(Loc.T("common.close") == languages["en"]!["common.close"], "Loc.T with the real files (en-GB reads en)");
Loc.Initialize(() => "fr", null);
Check(Loc.T("common.close") == baseTexts["common.close"], "Loc.T with the real files (no file for the language shows the base language)");

Console.WriteLine(failed == 0 ? "PASS" : $"FAIL: {failed}");
return failed == 0 ? 0 : 1;
