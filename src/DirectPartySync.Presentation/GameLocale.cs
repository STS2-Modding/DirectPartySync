using Godot;

namespace DirectPartySync.Presentation;

/// <summary>The language the game is showing, as the translation system asks for it.</summary>
internal static class GameLocale
{
    internal static string? Current() => TranslationServer.GetLocale();
}
