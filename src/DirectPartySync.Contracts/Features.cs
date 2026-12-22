namespace DirectPartySync.Contracts;

/// <summary>Who needs a feature: each player for themselves, the host, anyone who has it, or everyone while active.</summary>
public enum FeatureScope { Local, HostOnly, PeerOptional, RequiredWhenActive }

public readonly record struct FeatureVersion(int Major, int Minor);

public sealed record FeatureDescriptor(string Id, FeatureVersion Version, FeatureScope Scope);

/// <param name="Required">Only read for <see cref="FeatureScope.PeerOptional"/>: the host insists on it this time.</param>
/// <param name="Reason">Shown to the one who joins.</param>
public sealed record FeatureActivation(bool Active, bool Required = false, string Reason = "")
{
    public static FeatureActivation Inactive { get; } = new(false);
}

public sealed record SharedMod(string Id, string Version);

public interface IHostContext
{
    /// <summary>The MODs the host shares with this lobby.</summary>
    IReadOnlyList<SharedMod> SharedMods { get; }
}

public interface IFeature : ICapability
{
    FeatureDescriptor Descriptor { get; }
    FeatureActivation Evaluate(IHostContext host);
}
