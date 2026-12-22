namespace DirectPartySync.Application;

/// <summary>A received package, checked and unpacked into the work folder. Nothing of the game has changed yet.</summary>
internal interface IStagedPackage
{
    Plan Plan { get; }
    string Folder { get; }
    string Archive { get; }
}
