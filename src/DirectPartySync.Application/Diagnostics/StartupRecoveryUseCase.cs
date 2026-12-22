using System.Text.Json;

namespace DirectPartySync.Application;

/// <summary>Notices a start that never reached the main menu (startup-pending.json).</summary>
internal sealed class StartupRecoveryUseCase(Func<string> markerPath, Action<string, string> writeAtomic)
{
    private sealed record Marker(int ProcessId, DateTime StartTimeUtc, DateTime CreatedUtc);
    private Marker? marker;

    internal bool PreviousFailure { get; private set; }

    internal void Begin()
    {
        string path = markerPath();
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (File.Exists(path))
        {
            try
            {
                var previous = JsonSerializer.Deserialize<Marker>(File.ReadAllText(path));
                if (previous != null)
                {
                    try
                    {
                        using var process = System.Diagnostics.Process.GetProcessById(previous.ProcessId);
                        PreviousFailure = process.HasExited || process.StartTime.ToUniversalTime() != previous.StartTimeUtc;
                    }
                    catch (ArgumentException) { PreviousFailure = true; }
                }
            }
            catch (JsonException) { PreviousFailure = true; }
        }

        using var current = System.Diagnostics.Process.GetCurrentProcess();
        marker = new Marker(current.Id, current.StartTime.ToUniversalTime(), DateTime.UtcNow);
        writeAtomic(path, JsonSerializer.Serialize(marker));
    }

    /// <summary>The menu was reached: this start's own marker is removed.</summary>
    internal void Reached()
    {
        string path = markerPath();
        if (marker != null && File.Exists(path) && JsonSerializer.Deserialize<Marker>(File.ReadAllText(path)) == marker)
            File.Delete(path);
    }

    /// <summary>Safe mode: DPS alone stays enabled.</summary>
    internal static ModChoice[] SafeMode(ManagedMod[] catalog) => catalog.Select(mod =>
        new ModChoice(mod.Id, mod.Source, mod.Id == PlanRules.Name && mod.LoadedOrder >= 0)).ToArray();
}
