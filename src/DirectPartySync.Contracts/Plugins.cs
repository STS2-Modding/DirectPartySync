namespace DirectPartySync.Contracts;

public interface IPartyPlugin
{
    PluginDescriptor Descriptor { get; }
    /// <summary>Registers what the plugin can do.</summary>
    void Configure(IPluginBuilder builder);
    ValueTask OnDisposeAsync(CancellationToken stop);
}

/// <summary>Marks what can be given to <see cref="IPluginBuilder.Add{TCapability}"/>.</summary>
public interface ICapability;

public interface IPluginBuilder
{
    void Add<TCapability>(TCapability value) where TCapability : class, ICapability;
}

public sealed record PluginDescriptor(string Id, string Version, ApiRange Api, IReadOnlyList<ModRequirement> Targets);

/// <summary>A MOD the plugin is for. Without it the plugin's features stay inactive.</summary>
public sealed record ModRequirement(string Id, string? MinimumVersion = null);
