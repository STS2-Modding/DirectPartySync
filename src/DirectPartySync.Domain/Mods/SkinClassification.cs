namespace DirectPartySync.Domain;

// A whole MOD is the unit that can be switched on the next start. Parts that come with
// a character skin are reported to the user instead of being treated as separable.
internal sealed record CharacterSkin(string Character, Msg[] Bundled);

internal static class SkinClassification
{
    internal static CharacterSkin? Describe(Inspection scan)
    {
        var characters = scan.Features.Where(feature => feature.Character != null && feature.Kind is
            FeatureKind.Model or FeatureKind.Spine or FeatureKind.Animation or FeatureKind.SelectScreen)
            .Select(feature => feature.Character!).Distinct(StringComparer.Ordinal).ToArray();
        if (characters.Length != 1 || scan.Packs.All(pack => pack.Resources == null)) return null;
        string character = characters[0];
        var bundled = new List<Msg>();
        bool Has(params FeatureKind[] kinds) => scan.Features.Any(feature => kinds.Contains(feature.Kind));
        if (Has(FeatureKind.CardIllustration, FeatureKind.CardFrame)) bundled.Add(new Msg("skin.bundled.cards"));
        if (Has(FeatureKind.CombatVoice, FeatureKind.EventVoice, FeatureKind.SelectVoice)) bundled.Add(new Msg("skin.bundled.voice"));
        if (Has(FeatureKind.Sound, FeatureKind.Music)) bundled.Add(new Msg("skin.bundled.audio"));
        // Character icons and multiplayer hands of the same character belong to the skin.
        if (scan.Features.Any(feature => feature.Kind == FeatureKind.Interface && feature.Character != character)) bundled.Add(new Msg("skin.bundled.ui"));
        if (Has(FeatureKind.Gameplay, FeatureKind.Library)) bundled.Add(new Msg("skin.bundled.other"));
        if (scan.Binaries.Length != 0) bundled.Add(new Msg("skin.bundled.dll"));
        if (scan.Packs.Length > 1) bundled.Add(new Msg("skin.bundled.packs"));
        return new CharacterSkin(character, bundled.ToArray());
    }
}
