using Godot;

namespace DirectPartySync.Presentation;

// The full-screen "what do we share?" step shown before the lobby and character select.
// It only draws SyncPanel's selection; the rules stay in ShareSelection.
internal sealed partial class SyncPanel
{
    internal Control Screen { get; } = new() { Name = "DpsShareScreen", Visible = false, MouseFilter = Control.MouseFilterEnum.Stop };

    private static Color Gold => GameTheme.Gold;
    private static Color Muted => GameTheme.Muted;

    private static readonly Color Side = new("#111b22e6"), Main = new("#27414ef2"), RowColor = new("#1b2f3a"),
        Selected = new("#1f6f7d"), Quiet = new("#24343d"), Good = new("#8fe39a"), Bad = new("#ff8a6b"),
        Off = new("#8b989e");

    private readonly VBoxContainer categoryList = new();
    private readonly VBoxContainer modList = new() { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
    private readonly VBoxContainer detail = new() { CustomMinimumSize = new Vector2(0, 150) };
    private readonly VBoxContainer summaryList = new() { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
    private readonly LineEdit screenSearch = new() { PlaceholderText = T("common.searchMods") };
    private readonly LineEdit screenProfile = new() { PlaceholderText = T("share.profile.name"), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
    private readonly Label categoryTitle = Text("", 26, Gold);
    private readonly Label screenStatus = Text("", 18, Muted);
    private Control offPopup = null!, profilePopup = null!;
    private readonly VBoxContainer profileList = new();
    private readonly Label profileNote = Text("", 17, new Color("#8fe39a"));
    private readonly VBoxContainer offList = new();
    private readonly List<Button> screenActions = [];
    private readonly CheckBox unlockBox = new() { Text = T("share.unlock"), TooltipText = T("share.unlock.tip") };
    private ShareCategory? shown;
    private string? focused;

    private void BuildScreen()
    {
        var page = Page(Screen, T("share.title"));
        var columns = new HBoxContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
        columns.AddThemeConstantOverride("separation", 14);
        page.AddChild(columns);
        BuildAdvice(page);

        var left = Card(columns, 340, Side);
        left.AddChild(Scrolled(categoryList));

        var center = Card(columns, 0, Main);
        var header = new HBoxContainer();
        categoryTitle.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        header.AddChild(categoryTitle);
        unlockBox.AddThemeFontSizeOverride("font_size", 19);
        unlockBox.Toggled += Unlock;
        header.AddChild(unlockBox);
        screenSearch.CustomMinimumSize = new Vector2(280, 0);
        header.AddChild(screenSearch);
        center.AddChild(header);
        modList.AddThemeConstantOverride("separation", 3);
        center.AddChild(Scrolled(modList));
        center.AddChild(new HSeparator());
        center.AddChild(detail);

        var right = Card(columns, 400, Side);
        right.AddChild(Scrolled(summaryList));
        right.AddChild(Text(T("share.profile.heading"), 18, Muted));
        var profiles = new HBoxContainer();
        right.AddChild(profiles);
        profiles.AddChild(screenProfile);
        var keep = Action(T("common.save"), () => Profile(true), 90, 44, 19);
        GameTheme.Plain(keep, Quiet);
        profiles.AddChild(keep);
        // Nothing to save under until a name is typed.
        void KeepState() => keep.Disabled = busy || screenProfile.Text.Trim().Length == 0;
        screenActions.Remove(keep);
        screenProfile.TextChanged += _ => KeepState();
        keep.AddThemeColorOverride("font_disabled_color", new Color("#8b989e"));
        KeepState();
        var open = Action(T("share.profile.fromList"), ShowProfiles, 0, 48, 20);
        GameTheme.Plain(open, Quiet);
        right.AddChild(open);
        profileNote.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        right.AddChild(profileNote);

        page.AddChild(screenStatus);
        // Helpers on the left, leaving in the middle, creating on the right with one strong button.
        var footer = new HBoxContainer();
        footer.AddThemeConstantOverride("separation", 12);
        page.AddChild(footer);
        foreach (var button in new[]
                 {
                     Action(T("share.selectCosmetics"), SelectCosmetics, 270, 52, 19),
                     Action(T("share.resetChoices"), () => { choices.Clear(); RefreshInventory(); }, 180, 52, 19)
                 })
        {
            button.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
            GameTheme.Plain(button, Quiet);
            footer.AddChild(button);
        }
        footer.AddChild(Spring());
        var back = Action(T("common.back"), LeaveGate, 220, 72);
        GameTheme.Cancel(back);
        screenActions.Remove(back); // Always available, so a running scan can be abandoned.
        footer.AddChild(back);
        footer.AddChild(Spring());
        var unshared = Action(T("share.createUnshared"), HostWithoutSharing, 220, 52, 19);
        unshared.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
        GameTheme.Plain(unshared, Quiet);
        footer.AddChild(unshared);
        footer.AddChild(new Control { CustomMinimumSize = new Vector2(40, 0) });
        var create = Action(T("share.create"), StartHosting, 380, 80, 28);
        GameTheme.Confirm(create);
        footer.AddChild(create);

        BuildOffPopup();
        BuildProfilePopup();
        screenSearch.TextChanged += _ => RefreshScreen();
        var mirror = new Godot.Timer { WaitTime = 0.2, Autostart = true };
        Screen.AddChild(mirror);
        mirror.Timeout += () =>
        {
            screenStatus.Text = status.Text;
            foreach (var button in screenActions) button.Disabled = busy;
            KeepState();
        };
    }

    // A panel over the screen with a title; the caller fills it.
    private static (Control Popup, VBoxContainer Box) Popup(Control screen, string title, int width = 720)
    {
        var popup = new Control { Visible = false, MouseFilter = Control.MouseFilterEnum.Stop, ZIndex = 1 };
        // Added deferred so that it lies over everything built after it.
        Callable.From(() => screen.AddChild(popup)).CallDeferred();
        popup.TreeEntered += () => popup.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        var shade = new ColorRect { Color = new Color(0, 0, 0, 0.7f) };
        popup.AddChild(shade);
        shade.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        var holder = new CenterContainer();
        popup.AddChild(holder);
        holder.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        var card = new PanelContainer { CustomMinimumSize = new Vector2(width, 700) };
        card.AddThemeStyleboxOverride("panel", GameTheme.Surface(Main with { A = 1 }));
        holder.AddChild(card);
        var box = new VBoxContainer();
        card.AddChild(box);
        box.AddChild(Text(title, 28, Gold));
        return (popup, box);
    }

    private static void AddClose(VBoxContainer box, Control popup)
    {
        var close = new Button { Text = T("common.close"), CustomMinimumSize = new Vector2(0, 56) };
        GameTheme.Plain(close, Quiet);
        close.Pressed += popup.Hide;
        box.AddChild(close);
    }

    private void BuildOffPopup()
    {
        (offPopup, var box) = Popup(Screen, T("share.unshared.title"));
        box.AddChild(Scrolled(offList));
        AddClose(box, offPopup);
    }

    private void BuildProfilePopup()
    {
        (profilePopup, var box) = Popup(Screen, T("share.profile.saved"), 920);
        box.AddChild(Scrolled(profileList));
        AddClose(box, profilePopup);
    }

    private void ShowProfiles()
    {
        Clear(profileList);
        Dictionary<string, LocalProfile> saved;
        try { saved = Profiles(); }
        catch (Exception error) { ShowError(error); return; }
        if (saved.Count == 0)
            profileList.AddChild(Text(T("share.profile.empty"), 20, Muted));
        else
            profileList.AddChild(Text(T("share.profile.defaultNote"), 17, Muted));
        string standard = DefaultProfile();
        foreach (var (name, content) in saved.OrderBy(row => row.Key, StringComparer.CurrentCulture))
        {
            var row = new HBoxContainer();
            profileList.AddChild(row);
            var label = new Label
            {
                Text = T("share.profile.row", name, content.Choices?.Count ?? 0), ClipText = true,
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
                SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
            };
            row.AddChild(label);
            bool chosen = name == standard;
            var mark = new Button { Text = T(chosen ? "share.profile.isDefault" : "share.profile.makeDefault"), CustomMinimumSize = new Vector2(150, 48) };
            GameTheme.Plain(mark, chosen ? new Color("#7a6326") : Quiet);
            mark.TooltipText = chosen ? T("share.profile.unsetTip") : "";
            mark.Pressed += () =>
            {
                try { SetDefaultProfile(chosen ? "" : name); }
                catch (Exception error) { ShowError(error); }
                Callable.From(ShowProfiles).CallDeferred();
            };
            row.AddChild(mark);
            var load = new Button { Text = T("share.profile.load"), CustomMinimumSize = new Vector2(130, 48) };
            GameTheme.Plain(load, Selected);
            load.Pressed += () =>
            {
                profilePopup.Hide();
                screenProfile.Text = name;
                screenProfile.EmitSignal(LineEdit.SignalName.TextChanged, name);
                Profile(false);
                profileNote.Text = T(unlockRequired ? "share.profile.loadedUnlocked" : "share.profile.loadedNamed", name);
            };
            row.AddChild(load);
            var remove = new Button { Text = T("common.delete"), CustomMinimumSize = new Vector2(90, 48) };
            GameTheme.Plain(remove, Quiet);
            remove.Pressed += () =>
            {
                try { DeleteProfile(name); }
                catch (Exception error) { ShowError(error); }
                Callable.From(ShowProfiles).CallDeferred();
            };
            row.AddChild(remove);
        }
        profilePopup.Show();
    }

    private async void Unlock(bool on)
    {
        if (on && !await GameDialog.Confirm(T("share.unlock.title"),
                T("share.unlock.body1") + "\n\n" + T("share.unlock.body2"),
                T("share.unlock.confirm"), lifetime.Token))
        {
            unlockBox.SetPressedNoSignal(false);
            return;
        }
        unlockRequired = on;
        RefreshInventory();
    }

    private void Profile(bool save)
    {
        profile.Text = screenProfile.Text.Trim();
        ManageProfile(save);
        if (save) profileNote.Text = T("share.profile.savedNamed", profile.Text);
    }

    private void SelectCosmetics()
    {
        foreach (var mod in candidates.Where(mod => mod.Category is ShareCategory.CharacterSkin or
                     ShareCategory.CardSkin or ShareCategory.Voice or ShareCategory.Audio))
            choices[mod.Id] = true;
        RefreshInventory();
    }

    private void RefreshScreen()
    {
        Clear(categoryList);
        Clear(modList);
        Clear(detail);
        Clear(summaryList);
        Clear(offList);
        offPopup.Hide();
        ShowAdvice();
        if (candidates.Length == 0) return;
        var states = States();
        string filter = screenSearch.Text.Trim();
        var present = ShareSelection.Names.Where(row => candidates.Any(mod => mod.Category == row.Category)).ToArray();
        if (shown == null || present.All(row => row.Category != shown)) shown = present[0].Category;
        foreach (var (category, name) in present)
        {
            var members = candidates.Where(mod => mod.Category == category).ToArray();
            int count = members.Count(mod => states[mod.Id] != ShareState.Off);
            var button = new Button
            {
                Text = $"{T(name)}　{count}/{members.Length}",
                Alignment = HorizontalAlignment.Left, CustomMinimumSize = new Vector2(0, 52)
            };
            button.AddThemeFontSizeOverride("font_size", 19);
            bool active = category == shown && filter.Length == 0;
            GameTheme.Plain(button, active ? Selected : Colors.Transparent);
            if (!active && count == 0) button.AddThemeColorOverride("font_color", Off);
            button.Pressed += () => { shown = category; focused = null; screenSearch.Text = ""; Callable.From(RefreshScreen).CallDeferred(); };
            categoryList.AddChild(button);
        }

        var rows = candidates.Where(mod => filter.Length == 0 ? mod.Category == shown
                : mod.Id.Contains(filter, StringComparison.OrdinalIgnoreCase) ||
                  shareRows[mod.Id].Label.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(mod => shareRows[mod.Id].Label, StringComparer.OrdinalIgnoreCase).ToArray();
        categoryTitle.Text = filter.Length == 0 ? T(present.First(row => row.Category == shown).Name) : T("common.searchResults");
        if (rows.All(mod => mod.Id != focused)) focused = rows.FirstOrDefault()?.Id;
        foreach (var mod in rows) modList.AddChild(Row(mod, states[mod.Id]));
        if (rows.FirstOrDefault(mod => mod.Id == focused) is { } chosen) Detail(chosen, states[chosen.Id]);

        var on = candidates.Where(mod => states[mod.Id] != ShareState.Off).ToArray();
        var known = candidates.Select(mod => mod.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var missing = on.SelectMany(mod => mod.Dependencies.Where(id => !known.Contains(id))
            .Select(id => $"{shareRows[mod.Id].Label} → {id}")).ToArray();
        summaryList.AddChild(Text(missing.Length == 0 ? T("common.noMissing") : T("share.missing", missing.Length), 30,
            missing.Length == 0 ? Good : Bad));
        foreach (string line in missing) summaryList.AddChild(Text(line, 18, Bad));
        var alone = candidates.Where(mod => mod.Required && states[mod.Id] == ShareState.Off).ToArray();
        if (alone.Length > 0)
        {
            summaryList.AddChild(Text(T("share.hostOnly", alone.Length), 20, Bad));
            summaryList.AddChild(Text(T("share.desyncWarning"), 17, Bad));
        }
        summaryList.AddChild(new HSeparator());
        summaryList.AddChild(Text(T("share.count.shared", on.Length, candidates.Length), 24, Colors.White));
        summaryList.AddChild(Text(T("share.transferSize", on.Sum(mod => shareRows[mod.Id].Bytes) / 1048576.0), 20, Muted));
        var off = candidates.Where(mod => states[mod.Id] == ShareState.Off).ToArray();
        summaryList.AddChild(Text(T("share.count.unshared", off.Length), 20, Off));
        if (off.Length == 0) return;
        var view = new Button { Text = T("share.viewUnshared"), CustomMinimumSize = new Vector2(0, 46) };
        view.AddThemeFontSizeOverride("font_size", 18);
        GameTheme.Plain(view, Quiet);
        view.Pressed += offPopup.Show;
        summaryList.AddChild(view);
        foreach (var mod in off.OrderBy(mod => shareRows[mod.Id].Label, StringComparer.OrdinalIgnoreCase))
            offList.AddChild(Text(T("list.bullet", shareRows[mod.Id].Label), 20, Colors.White));
    }

    // One line per MOD; everything longer goes in the detail area below the list.
    private Control Row(ShareCandidate mod, ShareState state)
    {
        var info = shareRows[mod.Id];
        bool required = state is ShareState.Required or ShareState.Dependency;
        bool alone = mod.Required && state == ShareState.Off;
        bool locked = state == ShareState.Dependency || state == ShareState.Required && (!unlockRequired || mod.Fixed);
        var panel = new PanelContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        panel.AddThemeStyleboxOverride("panel", GameTheme.Surface(mod.Id == focused ? Selected : RowColor,
            required ? Gold : null));
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 12);
        panel.AddChild(row);
        var check = new CheckBox
        {
            ButtonPressed = state != ShareState.Off, Disabled = busy || PartyContext.Lobby.Prepared || locked,
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter, TooltipText = mod.Id
        };
        check.Toggled += enabled =>
        {
            choices[mod.Id] = enabled;
            focused = mod.Id;
            // The check box is still handling the click, so rebuild afterwards.
            Callable.From(RefreshInventory).CallDeferred();
        };
        row.AddChild(check);
        var name = new Button
        {
            Text = info.Label, ClipText = true, Alignment = HorizontalAlignment.Left,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill
        };
        name.AddThemeFontSizeOverride("font_size", 20);
        name.AddThemeConstantOverride("outline_size", 3);
        foreach (string look in new[] { "normal", "hover", "pressed", "disabled" })
            name.AddThemeStyleboxOverride(look, new StyleBoxEmpty());
        if (state == ShareState.Off) name.AddThemeColorOverride("font_color", Off);
        name.Pressed += () => { focused = mod.Id; Callable.From(RefreshScreen).CallDeferred(); };
        row.AddChild(name);
        row.AddChild(Column(state switch
        {
            ShareState.Required => T("share.state.required"), ShareState.Dependency => T("share.state.dependency"),
            ShareState.Off => T(alone ? "share.state.hostOnly" : "share.state.unshared"), _ => T("share.state.optional")
        }, 110, required ? Gold : alone ? Bad : state == ShareState.Off ? Off : Colors.White));
        row.AddChild(Column($"{info.Bytes / 1048576.0:N1} MiB", 110, Muted));
        row.AddChild(Column(info.Source, 120, Muted));
        return panel;
    }

    private void Detail(ShareCandidate mod, ShareState state)
    {
        var info = shareRows[mod.Id];
        detail.AddChild(Text(info.Label, 20, Gold));
        if (unlockRequired && mod.Required && mod.Fixed)
            detail.AddChild(Text(T("share.detail.fixed"), 17, Bad));
        if (state == ShareState.Dependency)
            detail.AddChild(Text(T("share.detail.neededBy", string.Join(T("list.separator"), candidates.Where(other => other.Dependencies.Contains(mod.Id,
                StringComparer.OrdinalIgnoreCase)).Select(other => shareRows[other.Id].Label).Take(3))), 17, Gold));
        if (mod.Dependencies.Length > 0)
            detail.AddChild(Text(T("share.detail.requires", string.Join(T("list.separator"), mod.Dependencies.Select(id =>
                shareRows.TryGetValue(id, out var other) ? other.Label : id))), 17, Muted));
        var note = Text(info.Note.Length > 0 ? info.Note : T("share.detail.noNote"), 17, Colors.White);
        note.MaxLinesVisible = 3;
        detail.AddChild(note);
    }

    private static Label Column(string value, int width, Color color)
    {
        var label = new Label
        {
            Text = value, CustomMinimumSize = new Vector2(width, 0), ClipText = true, TooltipText = value,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center
        };
        label.AddThemeFontSizeOverride("font_size", 17);
        label.AddThemeColorOverride("font_color", color);
        label.AddThemeConstantOverride("outline_size", 3);
        return label;
    }

    private static Control Spring() => new() { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };

    private Button Action(string text, Action pressed, int width = 0, int height = 80, int font = 24)
    {
        var button = new Button { Text = text, CustomMinimumSize = new Vector2(width, height) };
        button.AddThemeFontSizeOverride("font_size", font);
        button.Pressed += () => pressed();
        screenActions.Add(button);
        return button;
    }

    private static Label Text(string value, int size, Color color)
    {
        var label = new Label { Text = value, AutowrapMode = TextServer.AutowrapMode.WordSmart };
        if (value.Length < 24 && size >= 20) label.AutowrapMode = TextServer.AutowrapMode.Off;
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_color", color);
        return label;
    }

    // The shared frame of this mod's full screens: the game dimmed, a banner, then the content.
    private static VBoxContainer Page(Control screen, string title)
    {
        screen.Theme = GameTheme.Get();
        screen.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        var shade = new ColorRect { Color = new Color(0.02f, 0.04f, 0.06f, 0.9f) };
        screen.AddChild(shade);
        shade.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        var margin = new MarginContainer();
        foreach (string side in new[] { "left", "right", "top", "bottom" })
            margin.AddThemeConstantOverride("margin_" + side, 24);
        screen.AddChild(margin);
        margin.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        var page = new VBoxContainer();
        page.AddThemeConstantOverride("separation", 10);
        margin.AddChild(page);
        page.AddChild(GameTheme.Banner(title));
        return page;
    }

    private static VBoxContainer Card(HBoxContainer columns, int width, Color? flat = null)
    {
        var card = new PanelContainer { CustomMinimumSize = new Vector2(width, 0) };
        if (width == 0) card.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        card.AddThemeStyleboxOverride("panel", flat is { } color ? GameTheme.Surface(color) : GameTheme.Panel());
        columns.AddChild(card);
        var box = new VBoxContainer();
        card.AddChild(box);
        return box;
    }

    private static ScrollContainer Scrolled(Control content)
    {
        var scroll = new ScrollContainer
        {
            SizeFlagsVertical = Control.SizeFlags.ExpandFill, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
        };
        content.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        scroll.AddChild(content);
        return scroll;
    }

    private static void Clear(Node node)
    {
        foreach (var child in node.GetChildren())
        {
            node.RemoveChild(child);
            child.QueueFree();
        }
    }
}
