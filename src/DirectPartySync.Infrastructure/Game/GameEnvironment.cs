namespace DirectPartySync.Infrastructure;

internal sealed class GameEnvironment : IGameEnvironment
{
    /// <summary>The one game build this version of DPS runs on.</summary>
    internal static bool Supported() => GameFiles.Build() is "v0.115.0/5b7e59a8";

    public string Build() => GameFiles.Build();
    public string? SteamBranch() => GameFiles.SteamBranch();
    public string Work => GameFiles.Work;
    public void Restart() => Infrastructure.Restart.Now((Godot.SceneTree)Godot.Engine.GetMainLoop());
}
