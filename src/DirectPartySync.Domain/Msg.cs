using System.Globalization;

namespace DirectPartySync.Domain;

/// <summary>A message for the player, as a key and its arguments. Domain and the transport never look a key up:
/// the screens (or Application) turn it into text in the player's language. Arguments may be other messages.</summary>
internal sealed class Msg(string key, params object?[] args) : IEquatable<Msg>
{
    internal string Key { get; } = key;
    internal object?[] Args { get; } = args;

    /// <summary>For logs and tests: the key and the arguments, not a translation.</summary>
    public override string ToString() => Args.Length == 0 ? Key
        : Key + "(" + string.Join(", ", Args.Select(arg => Convert.ToString(arg, CultureInfo.InvariantCulture))) + ")";

    public bool Equals(Msg? other) => other != null && ToString() == other.ToString();
    public override bool Equals(object? other) => Equals(other as Msg);
    public override int GetHashCode() => ToString().GetHashCode(StringComparison.Ordinal);
}

/// <summary>Errors whose text is for the player. The exception keeps its usual type (so callers can still catch it);
/// the message travels in <see cref="Exception.Data"/> and <see cref="Exception.Message"/> holds the key and arguments only.</summary>
internal static class Coded
{
    private const string Slot = "dps.msg";

    internal static InvalidDataException Data(Msg msg) => With(new InvalidDataException(msg.ToString()), msg);
    internal static IOException IO(Msg msg, Exception? inner = null) => With(new IOException(msg.ToString(), inner), msg);

    private static T With<T>(T error, Msg msg) where T : Exception
    {
        error.Data[Slot] = msg;
        return error;
    }

    /// <summary>The message an error carries, or null for an ordinary error.</summary>
    internal static Msg? Of(Exception error) => error.Data[Slot] as Msg;
}
