using Godot;

namespace DirectPartySync.Presentation;

// The participant's review of what the host shares, laid out like the host's share screen:
// categories on the left, one line per MOD in the middle, what it means for you on the right.
internal sealed partial class SyncPanel
{
    internal Control Join { get; } = new() { Name = "DpsJoinScreen", Visible = false, MouseFilter = Control.MouseFilterEnum.Stop };

    private sealed record JoinMod(string Id, string Label, string Note, long Bytes, long Fetch, bool Required,
        string? Optional, JoinKind Kind);

    private static readonly (string Name, Func<JoinMod, bool> Has)[] JoinGroups =
    [
        ("join.group.all", _ => true), ("join.group.new", mod => mod.Kind == JoinKind.New), ("join.group.changed", mod => mod.Kind == JoinKind.Changed),
        ("join.group.have", mod => mod.Kind == JoinKind.Have), ("join.group.disabled", mod => mod.Kind == JoinKind.Disabled),
        ("join.group.optional", mod => mod.Optional != null)
    ];

    private JoinMod[] joinMods = [];
    private string[] joinWarnings = [];
    private readonly HashSet<string> declined = new(StringComparer.Ordinal);
    private int joinGroup;
    private string? joinFocused;
    private bool choosing;
    // Everything the host shares is already here: joining only takes a restart, so there is
    // nothing to receive and nothing to ask about when it is over.
    private bool nothingToFetch;
    private readonly CheckBox autoRestart = new()
    {
        Text = T("join.autoRestart"), ButtonPressed = true, SizeFlagsVertical = Control.SizeFlags.ShrinkCenter
    };
    private HBoxContainer joinColumns = null!;

    private readonly Label joinHost = Text("", 26, Colors.White);
    private readonly Label joinTrust = Text("", 20, Good);
    private readonly VBoxContainer joinGroups = new();
    private readonly VBoxContainer joinList = new() { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
    private readonly VBoxContainer joinDetail = new() { CustomMinimumSize = new Vector2(0, 130) };
    private readonly VBoxContainer joinSummary = new() { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
    private readonly Label joinTitle = Text("", 26, Gold);
    private readonly LineEdit joinSearch = new() { PlaceholderText = T("common.searchMods"), CustomMinimumSize = new Vector2(280, 0) };

    private void BuildJoinScreen()
    {
        var page = Page(Join, T("join.title"));
        var identity = new HBoxContainer();
        identity.AddThemeConstantOverride("separation", 24);
        identity.AddChild(joinHost);
        identity.AddChild(Spring());
        identity.AddChild(joinTrust);
        page.AddChild(identity);

        var columns = joinColumns = new HBoxContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        columns.AddThemeConstantOverride("separation", 14);
        page.AddChild(columns);
        Card(columns, 340, Side).AddChild(Scrolled(joinGroups));
        var center = Card(columns, 0, Main);
        var header = new HBoxContainer();
        joinTitle.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        header.AddChild(joinTitle);
        header.AddChild(joinSearch);
        center.AddChild(header);
        joinList.AddThemeConstantOverride("separation", 3);
        center.AddChild(Scrolled(joinList));
        center.AddChild(new HSeparator());
        center.AddChild(joinDetail);
        var right = Card(columns, 400, Side);
        right.AddChild(Scrolled(joinSummary));

        page.AddChild(BuildSyncView());

        // Everything in plain text, for when the lists are not enough.
        var (popup, box) = Popup(Join, T("join.details"), 1100);
        details.SizeFlagsVertical = Control.SizeFlags.ExpandFill;
        details.AddThemeFontSizeOverride("font_size", 18);
        box.AddChild(details);
        AddClose(box, popup);
        var more = new Button { Text = T("join.details"), CustomMinimumSize = new Vector2(0, 48) };
        more.AddThemeFontSizeOverride("font_size", 19);
        GameTheme.Plain(more, Quiet);
        more.Pressed += popup.Show;
        right.AddChild(more);

        var note = Text("", 18, Muted);
        note.MaxLinesVisible = 2;
        page.AddChild(note);
        var progress = new ProgressBar { Visible = false };
        page.AddChild(progress);

        var footer = new HBoxContainer();
        footer.AddThemeConstantOverride("separation", 14);
        page.AddChild(footer);
        var close = new Button { CustomMinimumSize = new Vector2(220, 60) };
        close.AddThemeFontSizeOverride("font_size", 24);
        close.Pressed += () =>
        {
            if (busy) operation?.Cancel();
            else Join.Hide();
        };
        GameTheme.Cancel(close);
        footer.AddChild(close);
        footer.AddChild(Spring());
        autoRestart.AddThemeFontSizeOverride("font_size", 20);
        footer.AddChild(autoRestart);
        approveDownload.Text = T("join.syncAndJoin");
        foreach (var button in new[] { approveDownload, apply })
        {
            button.CustomMinimumSize = new Vector2(380, 64);
            button.AddThemeFontSizeOverride("font_size", 26);
            GameTheme.Confirm(button);
            footer.AddChild(button);
        }

        joinSearch.TextChanged += _ => RefreshJoin();
        var mirror = new Godot.Timer { WaitTime = 0.2, Autostart = true };
        Join.AddChild(mirror);
        mirror.Timeout += () =>
        {
            note.Text = status.Text;
            progress.Visible = bar.Visible && busy && !syncView.Visible;
            if (syncView.Visible) ShowDownload();
            progress.MaxValue = bar.MaxValue;
            progress.Value = bar.Value;
            close.Text = busy ? T("common.stop") : T("common.close");
        };
    }

    private void ShowJoinHost(string name, bool friend, bool trusted)
    {
        joinHost.Text = name.Length == 0 ? "" : T("join.host", name, T(friend ? "join.friend" : "join.notFriend"));
        joinTrust.Text = name.Length == 0 ? "" : trusted ? T("join.trusted") : T("join.firstSync");
        joinTrust.AddThemeColorOverride("font_color", trusted ? Good : Gold);
    }

    private void ResetJoin(IEnumerable<JoinMod>? mods = null, IEnumerable<string>? warnings = null)
    {
        joinMods = mods?.ToArray() ?? [];
        joinWarnings = warnings?.ToArray() ?? [];
        declined.Clear();
        joinGroup = 0;
        joinFocused = null;
        choosing = mods != null;
        joinSearch.Text = "";
        HideDownload();
        RefreshJoin();
    }

    private void RefreshJoin()
    {
        Clear(joinGroups);
        Clear(joinList);
        Clear(joinDetail);
        Clear(joinSummary);
        joinTitle.Text = "";
        if (joinMods.Length == 0) return;
        for (int i = 0; i < JoinGroups.Length; i++)
        {
            int index = i, count = joinMods.Count(JoinGroups[i].Has);
            var button = new Button
            {
                Text = $"{T(JoinGroups[i].Name)}　{count}", Alignment = HorizontalAlignment.Left,
                CustomMinimumSize = new Vector2(0, 52)
            };
            button.AddThemeFontSizeOverride("font_size", 19);
            GameTheme.Plain(button, index == joinGroup ? Selected : Colors.Transparent);
            if (count == 0) button.AddThemeColorOverride("font_color", Off);
            button.Pressed += () => { joinGroup = index; joinFocused = null; Callable.From(RefreshJoin).CallDeferred(); };
            joinGroups.AddChild(button);
        }

        string filter = joinSearch.Text.Trim();
        var rows = joinMods.Where(filter.Length == 0 ? JoinGroups[joinGroup].Has
                : mod => mod.Id.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                         mod.Label.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(mod => mod.Required).ThenBy(mod => mod.Label, StringComparer.OrdinalIgnoreCase).ToArray();
        joinTitle.Text = filter.Length == 0 ? T(JoinGroups[joinGroup].Name) : T("common.searchResults");
        if (rows.All(mod => mod.Id != joinFocused)) joinFocused = rows.FirstOrDefault()?.Id;
        foreach (var mod in rows) joinList.AddChild(JoinRow(mod));
        if (rows.FirstOrDefault(mod => mod.Id == joinFocused) is { } chosen)
        {
            joinDetail.AddChild(Text(chosen.Label, 20, Gold));
            joinDetail.AddChild(Text(T(chosen.Kind == JoinKind.Disabled ? "join.why.disabled"
                : chosen.Required ? "join.why.required" : chosen.Optional != null
                    ? "join.why.optional" : "join.why.dependency"), 17, Muted));
            if (chosen.Note.Length > 0)
            {
                var text = Text(chosen.Note, 17, Colors.White);
                text.MaxLinesVisible = 2;
                joinDetail.AddChild(text);
            }
        }

        var taken = joinMods.Where(mod => mod.Kind != JoinKind.Disabled &&
            (mod.Optional == null || !declined.Contains(mod.Optional))).ToArray();
        joinSummary.AddChild(Text(joinWarnings.Length == 0 ? T("common.noMissing") : T("join.needsReview"), 30,
            joinWarnings.Length == 0 ? Good : Bad));
        foreach (string warning in joinWarnings) joinSummary.AddChild(Text(warning, 17, Bad));
        joinSummary.AddChild(new HSeparator());
        joinSummary.AddChild(Text(T("join.fetchSize"), 20, Muted));
        joinSummary.AddChild(Text($"{taken.Sum(mod => mod.Fetch) / 1048576.0:N1} MiB", 32, Gold));
        joinSummary.AddChild(Text(T("join.count.new", taken.Count(mod => mod.Kind == JoinKind.New)), 20, Colors.White));
        joinSummary.AddChild(Text(T("join.count.changed", taken.Count(mod => mod.Kind == JoinKind.Changed)), 20, Colors.White));
        joinSummary.AddChild(Text(T("join.count.have", taken.Count(mod => mod.Kind == JoinKind.Have)), 20, Colors.White));
        joinSummary.AddChild(Text(T("join.count.disabled", joinMods.Count(mod => mod.Kind == JoinKind.Disabled)), 20, Off));
        joinSummary.AddChild(new HSeparator());
        joinSummary.AddChild(Text(T("join.restartNeeded"), 22, Gold));
        joinSummary.AddChild(Text(T("join.saved"), 17, Muted));
    }

    private Control JoinRow(JoinMod mod)
    {
        bool off = mod.Kind == JoinKind.Disabled || mod.Optional != null && declined.Contains(mod.Optional);
        var panel = new PanelContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        panel.AddThemeStyleboxOverride("panel", GameTheme.Surface(mod.Id == joinFocused ? Selected : RowColor,
            mod.Required ? Gold : null));
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 12);
        panel.AddChild(row);
        var check = new CheckBox
        {
            ButtonPressed = !off, Disabled = !choosing || mod.Optional == null, TooltipText = mod.Id,
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter
        };
        check.Toggled += on =>
        {
            if (on) declined.Remove(mod.Optional!);
            else declined.Add(mod.Optional!);
            joinFocused = mod.Id;
            Callable.From(RefreshJoin).CallDeferred();
        };
        row.AddChild(check);
        var name = new Button
        {
            Text = mod.Label, ClipText = true, Alignment = HorizontalAlignment.Left,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        name.AddThemeFontSizeOverride("font_size", 20);
        name.AddThemeConstantOverride("outline_size", 3);
        foreach (string look in new[] { "normal", "hover", "pressed", "disabled" })
            name.AddThemeStyleboxOverride(look, new StyleBoxEmpty());
        if (off) name.AddThemeColorOverride("font_color", Off);
        name.Pressed += () => { joinFocused = mod.Id; Callable.From(RefreshJoin).CallDeferred(); };
        row.AddChild(name);
        row.AddChild(Column(mod.Kind == JoinKind.Disabled ? T("join.state.disabled") : mod.Required ? T("share.state.required") : mod.Optional != null ? T("share.state.optional") : T("share.state.dependency"),
            110, mod.Required ? Gold : off ? Off : Colors.White));
        row.AddChild(Column(mod.Kind switch
        {
            JoinKind.New => T("join.kind.new"), JoinKind.Changed => T("join.kind.changed"), JoinKind.Have => T("join.kind.have"), _ => ""
        }, 130, Muted));
        row.AddChild(Column(mod.Kind == JoinKind.Disabled ? "" : $"{mod.Bytes / 1048576.0:N1} MiB", 120, Muted));
        return panel;
    }
}
