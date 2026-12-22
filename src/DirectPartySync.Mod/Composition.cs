using DirectPartySync.Contracts.Ui;
using DirectPartySync.Infrastructure;
using DirectPartySync.Presentation;
using Godot;
using MegaCrit.Sts2.Core.Modding;

namespace DirectPartySync;

/// <summary>The one place that knows every layer: hands the screens their implementations.</summary>
internal static class Composition
{
    private static string[]? hostShared;

    internal static void Wire()
    {
        // Languages are the embedded files plus any the player adds under DirectPartySyncData\lang.
        Loc.Initialize(GameLocale.Current, Path.Combine(GameFiles.Work, "lang"));
        // Plugins are MODs that depend on this one, so they register after it.
        var extensions = new ExtensionRegistry(Report);
        Contracts.PartySync.Host = extensions.Register;
        Contracts.PartySync.Tools = new PartyTools();
        Contracts.PartySync.DataFolder = GameFiles.Work;
        PartyContext.ToolsElsewhere = () => extensions.Capabilities<Contracts.ProvidesTools>().Any(item =>
            item.Plugin.Targets.All(target => ModManager.GetLoadedMods().Any(mod => mod.manifest?.id == target.Id)));
        PartyContext.Appearance = () => extensions.Capabilities<IAppearanceProvider>().Select(item => item.Value)
            .OrderBy(provider => provider.Order).ToArray();
        GameFiles.Extension = new SyncExtensions(new PluginSync(extensions, ModOf, OS.GetUserDataDir, Report), Settings(extensions));
        PartyContext.Game = new GameEnvironment();
        var registrySource = RegistryFiles.ReadSource(Path.Combine(GameFiles.Work, "registry-source.json"));
        PartyContext.Registry = new RegistryService(new RegistryFiles(GameFiles.Work),
            registrySource.Enabled ? new RegistryHttp(registrySource) : null, line => GD.Print("[DirectPartySync] " + line));
        PartyContext.Registry.Load();
        PartyContext.Mods = new GameModRepository(() => PartyContext.Registry.Current);
        PartyContext.Files = new PartyFiles();
        PartyContext.Transport = new PackageTransport();
        PartyContext.Lobby = new SteamLobbyGateway();
        PartyContext.Version = ModManager.GetLoadedMods().FirstOrDefault(mod => mod.manifest?.id == "DirectPartySync")?.manifest?.version ?? "";
        var updateSource = GitHubReleases.Read(Path.Combine(GameFiles.Work, "update-source.json"));
        PartyContext.ReleasePage = updateSource.PageUrl;
        PartyContext.Lobby.SetProductVersion(PartyContext.Version);
        PartyContext.Lobby.SetIncompatibleNotice(UpdateDialogs.Incompatible);
        PartyContext.Updates = new UpdateCheck(new GitHubReleases(updateSource), PartyContext.Version);
        PartyContext.Trust = new TrustStore();
        PartyContext.Shares = new ShareStore();
        PartyContext.Share = new HostedShare();
        PartyContext.Startup = new StartupRecoveryUseCase(
            () => Path.Combine(GameFiles.Work, "startup-pending.json"), ProfileManager.Write);
        StartSessions(extensions);


        NativeHost.AskBeforeHosting = HostFlowHooks.AskBeforeHosting;
        NativeHost.Opened = host =>
        {
            if (SteamParty.Prepared)
            {
                HostOnly.ApplyToHanded();
                SteamParty.Bind(host);
            }
            HostFlowHooks.LobbyOpened();
        };
    }

    private static SettingsEngine Settings(ExtensionRegistry extensions) => new(
        () => extensions.Capabilities<Contracts.ISettingsProvider>().Select(item => new ProviderSource(item.Plugin.Id, item.Value)).ToArray(),
        () => extensions.Capabilities<Contracts.SettingsDefinitions>().Select(item => new DefinitionSource(item.Plugin.Id, item.Value.Json, item.Plugin.Id))
            .Concat(ExternalDefinitions()).ToArray(),
        () => SettingsClaims.From(AppDomain.CurrentDomain.GetAssemblies().SelectMany(Exported), type => type.Assembly.GetName().Name ?? "?"),
        id => ModManager.GetLoadedMods().FirstOrDefault(mod => mod.manifest?.id == id)?.manifest?.version,
        new UndoFile(Path.Combine(GameFiles.Work, "settings-undo.json")), Report);

    private static IEnumerable<Type> Exported(System.Reflection.Assembly assembly)
    {
        try { return assembly.IsDynamic ? [] : assembly.GetExportedTypes(); }
        catch (Exception) { return []; }
    }

    // Definitions the player adds: data only, by the rules of the definition format.
    private static IEnumerable<DefinitionSource> ExternalDefinitions()
    {
        string folder = Path.Combine(GameFiles.Work, "settings-definitions");
        if (!Directory.Exists(folder)) yield break;
        foreach (string file in Directory.GetFiles(folder, "*.json").OrderBy(name => name, StringComparer.Ordinal).Take(64))
        {
            string text = "";
            try { if (new FileInfo(file).Length <= SettingsDefinitionFile.MaxText) text = File.ReadAllText(file); }
            catch (IOException error) { Report($"{Path.GetFileName(file)} を読めません。", error); }
            yield return new DefinitionSource(Path.GetFileName(file), text, null);
        }
    }

    private sealed class UndoFile(string path) : ISettingsUndoStore
    {
        public string? Read() => File.Exists(path) ? File.ReadAllText(path) : null;
        public void Write(string json) => ProfileManager.Write(path, json);
        public void Delete() => File.Delete(path);
    }

    // Plugins that take part in a lobby; without one nothing here reaches Steam.
    private static void StartSessions(ExtensionRegistry extensions)
    {
        PartyContext.Lobby.OnStartOverdue(SettingsFlow.StartOverdue);
        PartyContext.Lobby.OnStarting(SettingsFlow.RunStarting);
        var hub = new SessionHub(new SteamLobbyData(), extensions, HostShares, Report);
        var timer = new Godot.Timer { Name = "DpsSessions", WaitTime = 0.5, Autostart = true };
        timer.Timeout += () =>
        {
            try { SettingsFlow.Tick(); PartyContext.Lobby.PollStart(); }
            catch (Exception error) { Report("設定の同期を止めます。", error); }
            try { hub.Tick(); }
            catch (Exception error) { Report("ロビーの通信を止めます。", error); timer.Stop(); }
        };
        ((SceneTree)Engine.GetMainLoop()).Root.CallDeferred(Node.MethodName.AddChild, timer);
    }

    private static IReadOnlyList<Contracts.SharedMod>? HostShares() => hostShared?.Select(id => new Contracts.SharedMod(id,
        ModManager.GetLoadedMods().FirstOrDefault(mod => mod.manifest?.id == id)?.manifest?.version ?? "")).ToArray();

    private sealed class HostedShare : IHostedShare
    {
        public void Shared(string[]? mods) => hostShared = mods;
    }

    private sealed class PartyTools : Contracts.IPartyTools
    {
        public void Diagnose() => Tools.Diagnose();
        public void ManageTrustedHosts() => Tools.Hosts();
        public bool SetApplied => PartyContext.Files.CanRestore;
        public void RefreshCharacterSelect() => AppearanceScreen.Refresh();
    }

    private static void Report(string what, Exception? error) => GD.PushWarning($"[DPS Plugin] {what} {error}");

    private static (string Id, string Version)? ModOf(Contracts.IPartyPlugin plugin) =>
        ModManager.GetLoadedMods().FirstOrDefault(mod => mod.assemblies.Contains(plugin.GetType().Assembly)) is
            { manifest.id: { } id } found ? (id, found.manifest.version ?? "") : null;
}
