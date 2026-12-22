namespace DirectPartySync.Domain;

internal enum FeatureKind { Model, Spine, Animation, SelectScreen, Portrait, CardIllustration, CardFrame, CombatVoice,
    EventVoice, SelectVoice, Sound, Music, Interface, Gameplay, Library, Unknown }
internal sealed record Feature(string Id, FeatureKind Kind, string? Character, string Evidence, string Confidence,
    string Scope = "package", bool IndependentlySwitchable = false);
internal sealed record BinaryInfo(string File, string? Assembly, string[] References, string[] Indicators, string? Error = null);
internal sealed record PackInfo(string File, string[]? Resources);
internal sealed record Inspection(string[] Files, PackInfo[] Packs, BinaryInfo[] Binaries, Feature[] Features,
    string[] Settings, string[] Errors);
