namespace DirectPartySync.Contracts;

/// <summary>Windows of the core that a plugin may offer from another screen.</summary>
public interface IPartyTools
{
    void Diagnose();
    void ManageTrustedHosts();
    /// <summary>True while a host's set of MODs is installed and can still be undone.</summary>
    bool SetApplied { get; }
    /// <summary>Draws the character on the select screen again, after its looks changed.</summary>
    void RefreshCharacterSelect();
}

/// <summary>This plugin offers <see cref="IPartyTools"/> somewhere while all its target MODs are loaded, so the core
/// need not show its own buttons for them.</summary>
public sealed record ProvidesTools : ICapability;
