namespace DirectPartySync.Application;

/// <summary>Trusted hosts and the way back into a lobby (private-steam.json).</summary>
internal interface ITrustStore
{
    bool SkipHostWarning { get; }
    void HideHostWarning();
    void ResetHostWarning();
    bool Contains(ulong id);
    TrustedHost[] List();
    void Remove(ulong id);
    void Clear();
    void Apply(ulong lobby, ulong host, bool remember, string plan);
    ResumeParty? Resume { get; }
    void CountAttempt();
    void StopResuming();
    (int Width, int Height, byte[] Pixels)? Avatar(ulong player);
}

/// <summary>What the host chose to share (host-selection.json, profiles.json, default-profile.txt).</summary>
internal interface IShareStore
{
    Dictionary<string, bool>? Selection();
    void SaveSelection(Dictionary<string, bool> choices);
    Dictionary<string, LocalProfile> Profiles();
    void SaveProfiles(Dictionary<string, LocalProfile> profiles);
    /// <summary>"" for none.</summary>
    string DefaultProfile();
    void SetDefaultProfile(string name);
}
