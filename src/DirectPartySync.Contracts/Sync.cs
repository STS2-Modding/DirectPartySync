using System.Text.Json.Nodes;

namespace DirectPartySync.Contracts;

/// <summary>What a plugin puts into the plan for those who join. <see cref="Schema"/> is the plugin's own number.</summary>
public sealed record ExtensionData(int Schema, JsonObject Data)
{
    /// <summary>Settings files of the guest to keep for undoing, under the rules of <see cref="PreservedFiles"/>; the
    /// MOD has to be one of the shared ones. For guests who do not have the plugin yet.</summary>
    public IReadOnlyList<string>? Preserve { get; init; }
}

/// <summary>Before the restart that loads the host's MODs, or after it: a guest who did not have the plugin yet can
/// only run it afterwards.</summary>
public enum ApplyPhase { BeforeRestart, AfterRestart }

public enum ApplyOutcome { Done, RestartRequired }

/// <summary>A plugin's part of a sync. Every method runs on the game's main thread. Data from the host is unverified
/// input: check it.</summary>
public interface ISnapshotContributor : ICapability
{
    /// <summary>Host side. Null when there is nothing to send. Asked only while one of the plugin's features is active.</summary>
    ExtensionData? Capture(IHostContext host);
    /// <summary>Guest side. Changes go through <see cref="IApplyScope.Files"/>, so that they can be undone.</summary>
    ApplyOutcome Apply(ExtensionData data, ApplyPhase phase, IApplyScope scope);
    /// <summary>What still differs from the host; empty when all is as sent.</summary>
    IReadOnlyList<string> Verify(ExtensionData data);
}

/// <summary>MODs that have to be shared although no manifest says so.</summary>
public interface IDependencyContributor : ICapability
{
    IEnumerable<string> Needs(IReadOnlyList<SharedMod> shared);
}

public interface IDiagnosticsContributor : ICapability
{
    /// <summary>About this game, for the host's details.</summary>
    IEnumerable<string> Describe();
    /// <summary>About the host's data, shown before joining.</summary>
    IEnumerable<string> Review(ExtensionData data);
}
