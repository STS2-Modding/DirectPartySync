using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.Json;

namespace DirectPartySync.Application;

/// <summary>The texts of every language found, and the rules for choosing one. The files are flat JSON objects
/// (key to text) named after their language tag: <c>lang/ja.json</c>, <c>lang/pt-BR.json</c>. Placeholders are
/// <c>{0}</c>, <c>{1}</c>... (with an optional format such as <c>{0:N1}</c>); <c>{{</c> and <c>}}</c> are braces.</summary>
internal sealed class Translations
{
    /// <summary>The language the source was written in; every key exists in it. The one place that names it.</summary>
    internal const string BaseLanguage = "ja";
    internal const string FallbackLanguage = "en";

    internal const int MaxFileBytes = 512 * 1024;
    internal const int MaxEntries = 5000;
    internal const int MaxValueLength = 4000;
    internal const int MaxExternalFiles = 64;

    private const string ResourcePrefix = "DirectPartySync.lang.";
    private readonly Dictionary<string, Dictionary<string, string>> languages;

    internal Translations(IEnumerable<KeyValuePair<string, IReadOnlyDictionary<string, string>>> source)
    {
        languages = new(StringComparer.OrdinalIgnoreCase);
        foreach (var (tag, texts) in source)
            if (ValidTag(tag)) Merge(Normalize(tag), texts);
    }

    /// <summary>The tags that have a file, as written in the file names.</summary>
    internal IReadOnlyCollection<string> Languages => languages.Keys.OrderBy(tag => tag, StringComparer.OrdinalIgnoreCase).ToArray();

    internal bool Has(string tag) => languages.ContainsKey(Normalize(tag));

    internal IReadOnlyDictionary<string, string> Of(string tag) =>
        languages.TryGetValue(Normalize(tag), out var texts) ? texts : new Dictionary<string, string>();

    private void Merge(string tag, IReadOnlyDictionary<string, string> texts)
    {
        if (!languages.TryGetValue(tag, out var own)) languages[tag] = own = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, text) in texts) own[key] = text;
    }

    /// <summary>Embedded languages, then the files of <paramref name="externalFolder"/> (a player's own translations)
    /// on top. Whatever cannot be read, is too big or is not a flat object of texts is ignored.</summary>
    internal static Translations Load(Assembly assembly, string? externalFolder)
    {
        var found = new List<KeyValuePair<string, IReadOnlyDictionary<string, string>>>();
        foreach (string name in assembly.GetManifestResourceNames().OrderBy(name => name, StringComparer.Ordinal))
        {
            if (!name.StartsWith(ResourcePrefix, StringComparison.Ordinal) || !name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
            string tag = name[ResourcePrefix.Length..^".json".Length];
            using var stream = assembly.GetManifestResourceStream(name);
            if (stream == null || stream.Length > MaxFileBytes) continue;
            using var reader = new StreamReader(stream, Encoding.UTF8);
            if (Parse(reader.ReadToEnd()) is { } texts) found.Add(new(tag, texts));
        }
        if (externalFolder != null) found.AddRange(ReadFolder(externalFolder));
        return new Translations(found);
    }

    private static IEnumerable<KeyValuePair<string, IReadOnlyDictionary<string, string>>> ReadFolder(string folder)
    {
        string[] files;
        try { files = Directory.Exists(folder) ? Directory.GetFiles(folder, "*.json") : []; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { yield break; }
        foreach (string file in files.OrderBy(name => name, StringComparer.Ordinal).Take(MaxExternalFiles))
        {
            string tag = Path.GetFileNameWithoutExtension(file);
            if (!ValidTag(tag)) continue;
            IReadOnlyDictionary<string, string>? texts = null;
            try { if (new FileInfo(file).Length <= MaxFileBytes) texts = Parse(File.ReadAllText(file, Encoding.UTF8)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException) { }
            if (texts != null) yield return new(tag, texts);
        }
    }

    /// <summary>The texts of one file, or null when it is not a flat object of non-empty texts within the limits.</summary>
    internal static IReadOnlyDictionary<string, string>? Parse(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (document.RootElement.ValueKind != JsonValueKind.Object) return null;
            var texts = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (property.Value.ValueKind != JsonValueKind.String || texts.Count >= MaxEntries) return null;
                string text = property.Value.GetString() ?? "";
                if (text.Length == 0 || text.Length > MaxValueLength || property.Name.Length is 0 or > 128) return null;
                texts[property.Name] = text;
            }
            return texts;
        }
        catch (JsonException) { return null; }
    }

    /// <summary>A language tag as a file name may carry it: letters and digits in groups of up to 8, joined by '-'.</summary>
    internal static bool ValidTag(string tag)
    {
        if (tag.Length is 0 or > 35) return false;
        var groups = tag.Split('-');
        return groups.All(group => group.Length is >= 1 and <= 8 && group.All(char.IsAsciiLetterOrDigit)) && char.IsAsciiLetter(tag[0]);
    }

    private static string Normalize(string tag) => tag.Replace('_', '-').Trim();

    /// <summary>The languages to try for a game locale, best first: the tag itself, its primary language, and the
    /// two-letter language .NET knows for it (the game may name languages with three letters).</summary>
    internal static IEnumerable<string> Candidates(string? locale)
    {
        string tag = Normalize(locale ?? "");
        if (tag.Length == 0) yield break;
        yield return tag;
        int dash = tag.IndexOf('-');
        string primary = dash > 0 ? tag[..dash] : tag;
        if (primary != tag) yield return primary;
        string? known = null;
        try { known = CultureInfo.GetCultureInfo(primary).TwoLetterISOLanguageName; }
        catch (CultureNotFoundException) { }
        if (!string.IsNullOrEmpty(known) && known.Length == 2 && !known.Equals(primary, StringComparison.OrdinalIgnoreCase)) yield return known;
    }

    /// <summary>The text for a key: the game's language, then the base language, then English, then the key.</summary>
    internal string Get(string? locale, string key, params object?[] args)
    {
        string? template = null;
        foreach (string tag in Candidates(locale).Append(BaseLanguage).Append(FallbackLanguage))
            if (languages.TryGetValue(tag, out var texts) && texts.TryGetValue(key, out template) && template.Length > 0) break;
            else template = null;
        return template == null ? key : Format(template, args, msg => Get(locale, msg.Key, msg.Args));
    }

    /// <summary>Fills <c>{n}</c> from the arguments. A placeholder without an argument stays as written; extra
    /// arguments are ignored; a broken placeholder is kept as text. Never throws.</summary>
    internal static string Format(string template, object?[] args, Func<Msg, string>? nested = null)
    {
        if (template.IndexOf('{') < 0 && template.IndexOf('}') < 0) return template;
        var result = new StringBuilder(template.Length + 16);
        for (int i = 0; i < template.Length; i++)
        {
            char c = template[i];
            if (c == '{' && i + 1 < template.Length && template[i + 1] == '{') { result.Append('{'); i++; }
            else if (c == '}' && i + 1 < template.Length && template[i + 1] == '}') { result.Append('}'); i++; }
            else if (c == '{' && template.IndexOf('}', i) is var end and > 0 && Placeholder(template[(i + 1)..end], args, nested) is { } text)
            { result.Append(text); i = end; }
            else result.Append(c);
        }
        return result.ToString();
    }

    private static string? Placeholder(string body, object?[] args, Func<Msg, string>? nested)
    {
        int colon = body.IndexOf(':');
        string number = colon < 0 ? body : body[..colon];
        if (number.Length == 0 || number.Length > 4 || !number.All(char.IsAsciiDigit)) return null;
        int index = int.Parse(number, CultureInfo.InvariantCulture);
        if (index >= args.Length) return "{" + body + "}";
        object? value = args[index] is Msg msg ? (nested?.Invoke(msg) ?? msg.ToString()) : args[index];
        if (colon >= 0 && value is IFormattable formattable)
        {
            try { return formattable.ToString(body[(colon + 1)..], CultureInfo.CurrentCulture); }
            catch (FormatException) { return Convert.ToString(value, CultureInfo.CurrentCulture); }
        }
        return Convert.ToString(value, CultureInfo.CurrentCulture) ?? "";
    }

    /// <summary>The placeholder numbers a text uses, for checking that translations agree.</summary>
    internal static SortedSet<int> Placeholders(string template)
    {
        var found = new SortedSet<int>();
        for (int i = 0; i < template.Length; i++)
        {
            if (template[i] == '{' && i + 1 < template.Length && template[i + 1] == '{') { i++; continue; }
            if (template[i] != '{' || template.IndexOf('}', i) is not (var end and > 0)) continue;
            string body = template[(i + 1)..end];
            string number = body.Contains(':') ? body[..body.IndexOf(':')] : body;
            if (number.Length is > 0 and <= 4 && number.All(char.IsAsciiDigit)) found.Add(int.Parse(number, CultureInfo.InvariantCulture));
            i = end;
        }
        return found;
    }
}
