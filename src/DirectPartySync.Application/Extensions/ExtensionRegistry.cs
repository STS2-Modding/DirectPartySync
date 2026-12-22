using DirectPartySync.Contracts;

namespace DirectPartySync.Application;

/// <summary>Which plugins are in and what each can do. One that fails is left out; the others are not affected.</summary>
internal sealed class ExtensionRegistry(Action<string, Exception?> report)
{
    private sealed class Entry(ExtensionRegistry owner, IPartyPlugin plugin, PluginDescriptor descriptor) : IRegistration, IPluginBuilder
    {
        internal IPartyPlugin Plugin => plugin;
        internal PluginDescriptor Descriptor => descriptor;
        internal List<(Type Kind, ICapability Value)> Capabilities { get; } = [];

        public void Add<TCapability>(TCapability value) where TCapability : class, ICapability =>
            Capabilities.Add((typeof(TCapability), value ?? throw new ArgumentNullException(nameof(value))));

        public void Dispose() => owner.Remove(this);
    }

    private sealed class Refused : IRegistration
    {
        public void Dispose() { }
    }

    private readonly List<Entry> entries = [];

    /// <summary>Set at the first hosting or joining: the set of plugins is fixed from then on.</summary>
    internal bool Closed { get; set; }
    /// <summary>Set while a plan is being applied or restored.</summary>
    internal bool Busy { get; set; }

    internal IRegistration Register(IPartyPlugin plugin)
    {
        string name = "?";
        try
        {
            var descriptor = plugin.Descriptor;
            name = descriptor.Id;
            if (string.IsNullOrWhiteSpace(name)) return Refuse(name, "プラグインの ID がありません。");
            if (Closed) return Refuse(name, "ホストまたは参加を始めた後は登録できません。");
            if (!descriptor.Api.Contains(PartySync.Version))
                return Refuse(name, $"対応する API が違います({descriptor.Api.Min}〜{descriptor.Api.Max}、本体は {PartySync.Version})。");
            if (entries.Any(entry => entry.Descriptor.Id.Equals(name, StringComparison.OrdinalIgnoreCase)))
                return Refuse(name, "同じ ID のプラグインが登録済みです。");
            var added = new Entry(this, plugin, descriptor);
            plugin.Configure(added);
            entries.Add(added);
            return added;
        }
        catch (Exception error) { return Refuse(name, "登録に失敗しました。", error); }
    }

    private Refused Refuse(string plugin, string why, Exception? error = null)
    {
        report($"{plugin}: {why}", error);
        return new Refused();
    }

    internal (PluginDescriptor Plugin, T Value)[] Capabilities<T>() where T : class, ICapability => entries
        .SelectMany(entry => entry.Capabilities.Where(item => item.Kind == typeof(T))
            .Select(item => (entry.Descriptor, (T)item.Value)))
        .ToArray();

    internal IPartyPlugin? Plugin(string id) => entries.FirstOrDefault(entry => entry.Descriptor.Id == id)?.Plugin;
    internal IPartyPlugin[] Plugins => entries.Select(entry => entry.Plugin).ToArray();

    private void Remove(Entry entry)
    {
        if (Busy) throw new InvalidOperationException("A plugin cannot be released while a sync is being applied.");
        if (!entries.Remove(entry)) return;
        Release(entry);
    }

    private async void Release(Entry entry)
    {
        try { await entry.Plugin.OnDisposeAsync(CancellationToken.None); }
        catch (Exception error) { report($"{entry.Descriptor.Id}: 解除に失敗しました。", error); }
    }
}
