using System.Text.Json;
using Godot;
using Steamworks;

namespace DirectPartySync.Infrastructure;

internal static class SteamTrust
{
    private const int WarningRevision = 1;
    private sealed class LocalTrust
    {
        public int HostWarning { get; set; }
        public Dictionary<ulong, TrustedHost> Hosts { get; init; } = [];
        public ResumeParty? Resume { get; set; }
    }

    private static string PathName => Path.Combine(OS.GetUserDataDir(), "DirectPartySync", "private-steam.json");
    private static LocalTrust Load() => File.Exists(PathName) && new FileInfo(PathName).Length < 1024 * 1024
        ? JsonSerializer.Deserialize<LocalTrust>(File.ReadAllText(PathName)) ?? new() : new();
    private static void Save(LocalTrust trust) => ProfileManager.Write(PathName, JsonSerializer.Serialize(trust));
    internal static bool SkipHostWarning => Load().HostWarning == WarningRevision;
    internal static void HideHostWarning() { var settings = Load(); settings.HostWarning = WarningRevision; Save(settings); }
    internal static void ResetHostWarning() { var settings = Load(); settings.HostWarning = 0; Save(settings); }
    internal static bool Contains(ulong id) => Load().Hosts.ContainsKey(id);
    internal static TrustedHost[] List() => Load().Hosts.Values.OrderByDescending(host => host.LastSync ?? host.Added).ToArray();
    internal static void Remove(ulong id) { var settings = Load(); settings.Hosts.Remove(id); Save(settings); }
    internal static void Clear() { var settings = Load(); settings.Hosts.Clear(); Save(settings); }
    internal static void Apply(CSteamID lobby, CSteamID host, bool remember, string plan)
    {
        var local = Load();
        ulong id = host.m_SteamID;
        if (remember || local.Hosts.ContainsKey(id))
        {
            var previous = local.Hosts.GetValueOrDefault(id);
            local.Hosts[id] = new TrustedHost(id, SteamFriends.GetFriendPersonaName(host), previous?.Added ?? DateTimeOffset.UtcNow,
                DateTimeOffset.UtcNow);
        }
        local.Resume = new ResumeParty(lobby.m_SteamID, id, DateTimeOffset.UtcNow.AddMinutes(10),
            SteamUser.GetSteamID().m_SteamID, plan, Pending: true);
        Save(local);
    }

    internal static ResumeParty? Resume => Load().Resume is { } ticket && ticket.ValidUntil > DateTimeOffset.UtcNow ? ticket : null;

    internal static void CountAttempt() => Change(ticket => ticket with { Attempts = ticket.Attempts + 1 });
    internal static void StopResuming() => Change(ticket => ticket with { Pending = false });
    private static void Change(Func<ResumeParty, ResumeParty> change)
    {
        var local = Load();
        if (local.Resume == null) return;
        local.Resume = change(local.Resume);
        Save(local);
    }

    // Pixels only: the screen makes the texture.
    internal static (int Width, int Height, byte[] Pixels)? AvatarPixels(CSteamID id)
    {
        if (!SteamParty.Ready) return null;
        int imageId = SteamFriends.GetMediumFriendAvatar(id);
        if (imageId <= 0 || !SteamUtils.GetImageSize(imageId, out uint w, out uint h) || w is 0 or > 256 || h is 0 or > 256)
            return null;
        byte[] pixels = new byte[checked((int)(w * h * 4))];
        if (!SteamUtils.GetImageRGBA(imageId, pixels, pixels.Length)) return null;
        return ((int)w, (int)h, pixels);
    }
}

internal sealed class TrustStore : ITrustStore
{
    public bool SkipHostWarning => SteamTrust.SkipHostWarning;
    public void HideHostWarning() => SteamTrust.HideHostWarning();
    public void ResetHostWarning() => SteamTrust.ResetHostWarning();
    public bool Contains(ulong id) => SteamTrust.Contains(id);
    public TrustedHost[] List() => SteamTrust.List();
    public void Remove(ulong id) => SteamTrust.Remove(id);
    public void Clear() => SteamTrust.Clear();
    public void Apply(ulong lobby, ulong host, bool remember, string plan) =>
        SteamTrust.Apply(new CSteamID(lobby), new CSteamID(host), remember, plan);
    public ResumeParty? Resume => SteamTrust.Resume;
    public void CountAttempt() => SteamTrust.CountAttempt();
    public void StopResuming() => SteamTrust.StopResuming();
    public (int Width, int Height, byte[] Pixels)? Avatar(ulong player) => SteamTrust.AvatarPixels(new CSteamID(player));
}
