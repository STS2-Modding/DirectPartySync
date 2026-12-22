namespace DirectPartySync.Contracts;

/// <summary>The entry for plugins. Call <see cref="Register"/> from the plugin's mod initializer.</summary>
public static class PartySync
{
    /// <summary>The plugin API version. It changes independently of the product version.</summary>
    public static ApiVersion Version { get; } = new(0, 2);

    internal static Func<IPartyPlugin, IRegistration>? Host;

    /// <summary>Null until Direct Party Sync has started.</summary>
    public static IPartyTools? Tools { get; internal set; }

    /// <summary>Where the core keeps what it needs across restarts; plugins keep their own files here too. Empty
    /// until Direct Party Sync has started.</summary>
    public static string DataFolder { get; internal set; } = "";

    public static IRegistration Register(IPartyPlugin plugin) =>
        Host?.Invoke(plugin) ?? throw new InvalidOperationException("Direct Party Sync is not running.");
}

public interface IRegistration : IDisposable;

public readonly record struct ApiVersion(int Major, int Minor) : IComparable<ApiVersion>
{
    public int CompareTo(ApiVersion other) => (Major, Minor).CompareTo((other.Major, other.Minor));
    public override string ToString() => $"{Major}.{Minor}";
}

/// <summary>The API versions a plugin works with, both ends included.</summary>
public readonly record struct ApiRange(ApiVersion Min, ApiVersion Max)
{
    public bool Contains(ApiVersion version) => version.CompareTo(Min) >= 0 && version.CompareTo(Max) <= 0;
}
