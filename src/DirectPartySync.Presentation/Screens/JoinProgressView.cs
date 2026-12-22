using System.Diagnostics;
using Godot;

namespace DirectPartySync.Presentation;

// The download as it happens: overall amount, speed, time left, and one bar per MOD.
internal sealed partial class SyncPanel
{
    private sealed class Download(string folder, string label, long total)
    {
        internal readonly string Folder = folder, Label = label;
        internal readonly long Total = total;
        internal long Done, Started = -1, Finished = -1;
        internal Control Row = null!;
        internal ProgressBar Bar = null!;
        internal Label State = null!, Amount = null!, Speed = null!;
    }

    private readonly VBoxContainer syncView = new() { Visible = false, SizeFlagsVertical = Control.SizeFlags.ExpandFill };
    private readonly VBoxContainer syncRows = new() { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
    private readonly Label syncDone = Text("", 30, Colors.White), syncSpeed = Text("", 30, Colors.White),
        syncLeft = Text("", 30, Colors.White);
    private readonly ProgressBar syncTotal = new() { CustomMinimumSize = new Vector2(0, 18) };
    private readonly PanelContainer syncFrame = new() { Visible = false, SizeFlagsVertical = Control.SizeFlags.ExpandFill };
    private readonly Dictionary<string, Download> downloads = new(StringComparer.Ordinal);
    // (time, bytes) of the last few seconds, for the speed.
    private readonly Queue<(long Time, long Bytes)> samples = new();
    private readonly Stopwatch syncClock = new();
    private long syncBytes, syncSize;
    private string syncFolder = "";

    private static void Tint(ProgressBar bar, Color color)
    {
        StyleBoxFlat Fill(Color value) => new()
        {
            BgColor = value, CornerRadiusTopLeft = 6, CornerRadiusTopRight = 6,
            CornerRadiusBottomLeft = 6, CornerRadiusBottomRight = 6
        };
        bar.AddThemeStyleboxOverride("background", Fill(Quiet));
        bar.AddThemeStyleboxOverride("fill", Fill(color));
    }

    private Control BuildSyncView()
    {
        syncFrame.AddThemeStyleboxOverride("panel", GameTheme.Surface(Side with { A = 1 }));
        syncFrame.AddChild(syncView);
        Tint(syncTotal, Selected.Lightened(0.25f));
        syncView.AddThemeConstantOverride("separation", 6);
        var numbers = new HBoxContainer();
        foreach (var (title, value) in new[] { (T("progress.done"), syncDone), (T("progress.speed"), syncSpeed), (T("progress.left"), syncLeft) })
        {
            var column = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            column.AddChild(Text(title, 18, Muted));
            column.AddChild(value);
            numbers.AddChild(column);
        }
        syncView.AddChild(numbers);
        syncView.AddChild(syncTotal);
        syncView.AddChild(Text(T("progress.perMod"), 22, Gold));
        syncRows.AddThemeConstantOverride("separation", 2);
        syncView.AddChild(Scrolled(syncRows));
        syncView.AddChild(Text(T("progress.verifyNote"), 17, Muted));
        return syncFrame;
    }

    private void StartDownload(IEnumerable<(string Folder, string Label, long Total)> mods)
    {
        downloads.Clear();
        samples.Clear();
        Clear(syncRows);
        syncBytes = syncSize = 0;
        syncFolder = "";
        foreach (var (folder, label, total) in mods)
        {
            var item = new Download(folder, label, total);
            downloads[folder] = item;
            syncSize += total;
            // One line per MOD, so that many of them fit.
            var panel = new PanelContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
            var back = GameTheme.Surface(RowColor);
            back.ContentMarginTop = back.ContentMarginBottom = 2;
            panel.AddThemeStyleboxOverride("panel", back);
            var line = new HBoxContainer();
            line.AddThemeConstantOverride("separation", 12);
            panel.AddChild(line);
            var name = new Label { Text = label, ClipText = true, TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis, TooltipText = label, CustomMinimumSize = new Vector2(420, 0) };
            name.AddThemeFontSizeOverride("font_size", 17);
            line.AddChild(name);
            item.Bar = new ProgressBar
            {
                MaxValue = Math.Max(total, 1), ShowPercentage = false, CustomMinimumSize = new Vector2(0, 8),
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, SizeFlagsVertical = Control.SizeFlags.ShrinkCenter
            };
            line.AddChild(item.Bar);
            line.AddChild(item.Amount = Column("", 200, Muted));
            line.AddChild(item.Speed = Column("", 130, Muted));
            line.AddChild(item.State = Column(T("progress.waiting"), 90, Muted));
            item.Row = panel;
            syncRows.AddChild(panel);
        }
        syncClock.Restart();
        syncView.Show();
        syncFrame.Show();
        joinColumns.Hide();
        ShowDownload();
    }

    // Reported for every block, with the path of the file it belongs to.
    private void ReportDownload(long bytes, string path)
    {
        if (!syncView.Visible || bytes < syncBytes) return;
        string folder = path.Split('/', 2)[0];
        if (downloads.TryGetValue(folder, out var item))
        {
            if (item.Started < 0) item.Started = syncClock.ElapsedMilliseconds;
            item.Done += bytes - syncBytes;
            if (item.Done >= item.Total && item.Finished < 0) item.Finished = syncClock.ElapsedMilliseconds;
            syncFolder = folder;
        }
        syncBytes = bytes;
    }

    private void ShowDownload()
    {
        long now = syncClock.ElapsedMilliseconds;
        samples.Enqueue((now, syncBytes));
        while (samples.Count > 1 && now - samples.Peek().Time > 3000) samples.Dequeue();
        var (then, before) = samples.Peek();
        double speed = now > then ? (syncBytes - before) * 1000.0 / (now - then) : 0;
        syncDone.Text = $"{syncBytes / 1048576.0:N1} / {syncSize / 1048576.0:N1} MiB";
        syncTotal.MaxValue = Math.Max(syncSize, 1);
        syncTotal.Value = syncSize == 0 ? 1 : syncBytes;
        bool complete = syncBytes >= syncSize;
        syncSpeed.Text = complete ? "—" : $"{speed / 1048576.0:N1} MiB/s";
        int seconds = speed > 0 ? (int)Math.Ceiling((syncSize - syncBytes) / speed) : -1;
        syncLeft.Text = complete ? T("progress.complete") : seconds < 0 ? T("progress.calculating") :
            seconds >= 60 ? T("progress.minutes", seconds / 60, seconds % 60) : T("progress.seconds", seconds);
        foreach (var item in downloads.Values)
        {
            bool done = item.Done >= item.Total, active = !done && item.Folder == syncFolder;
            item.State.Text = done ? T("progress.finished") : active ? T("progress.sending") : T("progress.waiting");
            item.State.AddThemeColorOverride("font_color", done ? Good : active ? Colors.White : Muted);
            item.Bar.Value = done ? item.Bar.MaxValue : item.Done;
            Tint(item.Bar, done ? Good.Darkened(0.35f) : Selected.Lightened(0.25f));
            item.Amount.Text = $"{item.Done / 1048576.0:N1} / {item.Total / 1048576.0:N1} MiB";
            // Now for the one arriving; the average once it is complete.
            long spent = item.Started < 0 ? 0 : (done ? item.Finished : now) - item.Started;
            item.Speed.Text = active ? $"{speed / 1048576.0:N1} MiB/s"
                : done && spent >= 500 ? T("progress.average", item.Total * 1000.0 / spent / 1048576.0) : "";
        }
        // The one arriving on top, then those waiting, then the finished ones.
        int place = 0;
        foreach (var item in downloads.Values.OrderBy(item => item.Done >= item.Total ? 2 : item.Folder == syncFolder ? 0 : 1))
            syncRows.MoveChild(item.Row, place++);
    }

    private void HideDownload()
    {
        syncView.Hide();
        syncFrame.Hide();
        joinColumns.Show();
    }
}
