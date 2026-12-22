namespace DirectPartySync.Presentation;

/// <summary>What the screens and their Harmony hooks work with. The MOD fills it at startup; the screens know the
/// game, Steam and the disk only through these.</summary>
internal static class PartyContext
{
    internal static IGameEnvironment Game = null!;
    internal static IGameMods Mods = null!;
    /// <summary>What is known about MODs from outside: their classes and the patches that go with them.</summary>
    internal static RegistryService Registry = null!;
    internal static IPartyFiles Files = null!;
    internal static IPackageTransport Transport = null!;
    internal static ILobbyGateway Lobby = null!;
    internal static ITrustStore Trust = null!;
    internal static IShareStore Shares = null!;
    internal static IHostedShare Share = null!;
    internal static StartupRecoveryUseCase Startup = null!;
    /// <summary>This MOD's version, from its manifest.</summary>
    internal static string Version = "";
    internal static string ReleasePage = "";
    /// <summary>The newest stable release, if this version is behind it. Null when none, or when it could not be asked.</summary>
    internal static UpdateCheck Updates = null!;
    /// <summary>The host's settings on this guest, from the join to the end of the lobby.</summary>
    internal static SettingsSession Settings = new(() => DateTime.UtcNow, TimeSpan.FromSeconds(120));
    /// <summary>What plugins offer for the appearance screen, in their order.</summary>
    internal static Func<DirectPartySync.Contracts.Ui.IAppearanceProvider[]> Appearance = () => [];
    /// <summary>Whether a plugin shows diagnostics and trusted hosts, so that the MOD screen need not.</summary>
    internal static Func<bool> ToolsElsewhere = () => false;
}
