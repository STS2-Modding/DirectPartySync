using System.Security.Cryptography;

namespace DirectPartySync.Infrastructure;

internal static class SafeFiles
{
    internal static IEnumerable<string> Files(string root) => Directory.EnumerateFiles(root, "*", new EnumerationOptions
    {
        RecurseSubdirectories = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = false
    });

    // A running MOD can hold its folder open (RitsuLib does) so that it cannot be renamed, although
    // each file in it can still be moved. Folders that stay behind are empty.
    internal static void MoveTree(string from, string to)
    {
        if (!Directory.Exists(to))
            try { Directory.Move(from, to); return; }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        var moved = new Stack<(string Source, string Target)>();
        try
        {
            foreach (string source in Files(from).ToArray())
            {
                string target = Path.Combine(to, Path.GetRelativePath(from, source));
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.Move(source, target);
                moved.Push((source, target));
            }
        }
        catch
        {
            while (moved.TryPop(out var file))
                File.Move(file.Target, file.Source);
            throw;
        }
        foreach (string folder in Directory.GetDirectories(from, "*", SearchOption.AllDirectories)
                     .OrderByDescending(path => path.Length).Append(from))
            try { Directory.Delete(folder); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    internal static void CheckPath(string root, string path)
    {
        if (!PlanRules.Inside(root, path) && !string.Equals(root, path, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException(T("files.error.outside"));
        for (string? current = path; current != null; current = Path.GetDirectoryName(current))
        {
            if ((File.Exists(current) || Directory.Exists(current)) &&
                (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException(T("files.error.link"));
            if (string.Equals(current, root, StringComparison.OrdinalIgnoreCase))
                return;
        }
    }

    internal static string Hash(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
}
