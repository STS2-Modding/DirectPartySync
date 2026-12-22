using System.Reflection;

namespace DirectPartySync.Application;

/// <summary>Text for the player. Screens and the edges (Presentation, Infrastructure, Application) call
/// <c>Loc.T("area.name", args)</c>; Domain and the wire protocol do not: they hand out a <see cref="Msg"/>.
/// The locale is read at each call, so a change of the game's language shows at the next text.</summary>
internal static class Loc
{
    private static readonly Lock Gate = new();
    private static Translations? translations;
    private static Func<string?> locale = () => null;

    /// <summary>Sets where the locale comes from and an optional folder of the player's own translations.
    /// Without this call the embedded languages are used and the base language is shown.</summary>
    internal static void Initialize(Func<string?> currentLocale, string? externalFolder)
    {
        var loaded = Translations.Load(typeof(Loc).Assembly, externalFolder);
        lock (Gate) { translations = loaded; locale = currentLocale; }
    }

    /// <summary>Replaces the languages and the locale (tests).</summary>
    internal static void Use(Translations languages, Func<string?> currentLocale)
    {
        lock (Gate) { translations = languages; locale = currentLocale; }
    }

    internal static IReadOnlyCollection<string> Languages => Current().Languages;

    private static Translations Current()
    {
        lock (Gate) return translations ??= Translations.Load(typeof(Loc).Assembly, null);
    }

    private static string? CurrentLocale()
    {
        Func<string?> read;
        lock (Gate) read = locale;
        try { return read(); }
        catch (Exception) { return null; }
    }

    /// <summary>The text for <paramref name="key"/> with <c>{0}</c>, <c>{1}</c>... filled in. Never empty, never throws.</summary>
    internal static string T(string key, params object?[] args) => Current().Get(CurrentLocale(), key, args);

    internal static string Of(Msg msg, string? forLocale = null) => Current().Get(forLocale ?? CurrentLocale(), msg.Key, msg.Args);

    /// <summary>What to show for an error: the translation when it carries a message, otherwise its own text.</summary>
    internal static string Describe(Exception error) => Coded.Of(error) is { } coded ? Of(coded) : error.Message;

    /// <summary>Like <see cref="Describe"/>, for the innermost error.</summary>
    internal static string DescribeBase(Exception error) => Describe(error.GetBaseException());
}
