namespace DirectPartySync.Domain;

/// <summary>A condition on a MOD's version such as "&gt;=1.4 &lt;2.0": comparisons joined by spaces, all of which have to hold.</summary>
internal sealed class VersionRange
{
    private readonly List<(string Op, Version Bound)> parts = [];

    internal static bool TryParse(string text, out VersionRange range)
    {
        range = new VersionRange();
        foreach (string token in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            string op = new(token.TakeWhile(c => c is '<' or '>' or '=').ToArray());
            if (op is not ("<" or "<=" or ">" or ">=" or "=" or "") || !Parse(token[op.Length..], out var bound)) return false;
            range.parts.Add((op == "" ? "=" : op, bound));
        }
        return range.parts.Count > 0;
    }

    /// <summary>A version that cannot be read matches nothing.</summary>
    internal bool Matches(string? version)
    {
        if (!Parse(version, out var actual)) return false;
        return parts.All(part => part.Op switch
        {
            "<" => actual < part.Bound, "<=" => actual <= part.Bound, ">" => actual > part.Bound,
            ">=" => actual >= part.Bound, _ => actual == part.Bound
        });
    }

    /// <summary>Whether this is one plain version such as "1.2.3" (no comparison sign).</summary>
    internal static bool IsVersion(string? text) =>
        text != null && text.Length > 0 && char.IsDigit(text.TrimStart('v', 'V').FirstOrDefault()) && Parse(text, out _);

    /// <summary>Which of two versions is newer (negative: the first is older); null when either cannot be read.</summary>
    internal static int? Compare(string? first, string? second) =>
        Parse(first, out var a) && Parse(second, out var b) ? a.CompareTo(b) : null;

    private static bool Parse(string? text, out Version version)
    {
        version = new Version(0, 0);
        if (string.IsNullOrWhiteSpace(text)) return false;
        string core = text.TrimStart('v', 'V').Split('-', '+')[0];
        var numbers = core.Split('.');
        if (numbers.Length is < 1 or > 4 || numbers.Any(number => !int.TryParse(number, out int n) || n < 0)) return false;
        version = new Version(numbers.Length > 0 ? int.Parse(numbers[0]) : 0, numbers.Length > 1 ? int.Parse(numbers[1]) : 0,
            numbers.Length > 2 ? int.Parse(numbers[2]) : 0, numbers.Length > 3 ? int.Parse(numbers[3]) : 0);
        return true;
    }
}
