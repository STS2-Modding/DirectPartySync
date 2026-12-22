using DirectPartySync.Contracts.Ui;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;

namespace DirectPartySync.Presentation;

// Appearance per character: a summary on character select and one screen for changing it. This is only the frame.
// What can be changed comes from plugins; "save and close" keeps it and "back" has each of them put back what it was.
internal static class AppearanceScreen
{
    private const string SummaryName = "DpsAppearanceSummary", ScreenName = "DpsAppearanceScreen";

    private static readonly Color Back = new("0d1318"), Panel = new("162129"), Lit = new("24414b"),
        Gold = new("efc66a"), Dim = new("8b989f");

    private static (NCharacterSelectScreen Screen, NCharacterSelectButton Button)? shown;

    [HarmonyPatch(typeof(NCharacterSelectScreen), nameof(NCharacterSelectScreen.SelectCharacter))]
    private static class SelectPatch
    {
        // Other MODs draw their own controls after this, so theirs can be replaced one frame later.
        private static void Postfix(NCharacterSelectScreen __instance, NCharacterSelectButton __0) =>
            Callable.From(() => Summarise(__instance, __0)).CallDeferred();
    }

    // For looks that changed from outside: the character on screen was drawn with the old ones.
    internal static void Refresh()
    {
        if (shown is not var (screen, button) || !GodotObject.IsInstanceValid(screen) ||
            !GodotObject.IsInstanceValid(button) || !screen.IsVisibleInTree() || !button.IsEnabled) return;
        Callable.From(() => screen.SelectCharacter(button)).CallDeferred();
    }

    private static void Summarise(NCharacterSelectScreen screen, NCharacterSelectButton selected)
    {
        try
        {
            if (!GodotObject.IsInstanceValid(screen) || !GodotObject.IsInstanceValid(selected))
                return;
            shown = (screen, selected);
            screen.GetNodeOrNull(SummaryName)?.Free();
            var character = selected.IsRandom || selected.IsLocked ? null : selected.Character;
            var offers = new List<(IAppearanceProvider Provider, AppearanceOffer Offer)>();
            foreach (var provider in PartyContext.Appearance())
                Safely(() =>
                {
                    if (provider.CharacterShown(screen, character) is { } offer) offers.Add((provider, offer));
                });
            if (offers.Count == 0 || character == null) return;

            var box = new PanelContainer { Name = SummaryName, Theme = GameTheme.Get(), ZIndex = 20 };
            var tint = character.NameColor;
            var style = Card(new Color(0, 0, 0, 0.55f), 14);
            style.SetCornerRadiusAll(22);
            style.BorderColor = new Color(tint, 0.65f);
            style.SetBorderWidthAll(2);
            box.AddThemeStyleboxOverride("panel", style);
            var column = new VBoxContainer { CustomMinimumSize = new Vector2(430, 0) };
            column.AddThemeConstantOverride("separation", 4);
            box.AddChild(column);
            foreach (var line in offers.SelectMany(item => item.Offer.Summary))
            {
                var row = new HBoxContainer();
                row.AddChild(Text(line.Name, 22, Dim));
                var label = Text(line.Value, 22, Colors.White);
                label.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
                label.HorizontalAlignment = HorizontalAlignment.Right;
                label.ClipText = true;
                label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
                row.AddChild(label);
                column.AddChild(row);
            }
            string title = offers[0].Offer.Title;
            var providers = offers.Select(item => item.Provider).ToArray();
            var open = Flat(title, true, () => Open(screen, providers, title, character, selected), 26);
            foreach (string state in new[] { "normal", "hover", "pressed", "focus" })
            {
                var look = Card(new Color(tint.Darkened(state == "hover" ? 0.5f : 0.68f), 0.9f), 10);
                look.SetCornerRadiusAll(16);
                open.AddThemeStyleboxOverride(state, look);
            }
            open.AddThemeColorOverride("font_color", Gold);
            column.AddChild(open);
            screen.AddChild(box);
            box.Position = new Vector2(screen.Size.X * 0.1f, screen.Size.Y * 0.652f);
        }
        catch (Exception error) { GD.PushWarning($"[DirectPartySync] appearance summary: {error}"); }
    }

    private static void Open(NCharacterSelectScreen parent, IAppearanceProvider[] providers, string title,
        CharacterModel initial, NCharacterSelectButton selected)
    {
        if (parent.GetNodeOrNull(ScreenName) != null) return;
        new Session(parent, initial, selected).Build(providers, title);
    }

    private static void Safely(Action action)
    {
        try { action(); }
        catch (Exception error) { GD.PushWarning($"[DirectPartySync] appearance: {error}"); }
    }

    private static Label Text(string text, int size, Color color)
    {
        var label = new Label { Text = text };
        label.AddThemeFontSizeOverride("font_size", size);
        label.AddThemeColorOverride("font_color", color);
        return label;
    }

    private static StyleBoxFlat Card(Color color, int padding)
    {
        var style = new StyleBoxFlat { BgColor = color };
        style.SetCornerRadiusAll(10);
        style.SetContentMarginAll(padding);
        return style;
    }

    private static Button Flat(string text, bool lit, Action pressed, int size = 24)
    {
        var button = new Button { Text = text, CustomMinimumSize = new Vector2(0, 52) };
        foreach (string state in new[] { "normal", "hover", "pressed", "disabled", "focus" })
            button.AddThemeStyleboxOverride(state, Card(state == "hover" ? Lit.Lightened(0.1f) : lit ? Lit : Panel, 10));
        button.AddThemeFontSizeOverride("font_size", size);
        button.Pressed += pressed;
        return button;
    }

    private static Button Tab(string text, bool open, Action pressed)
    {
        var button = Flat(text, open, pressed);
        foreach (string state in new[] { "normal", "hover", "pressed", "focus" })
        {
            var look = Card(state == "hover" ? Lit.Lightened(0.1f) : open ? Lit : Panel, 10);
            look.BorderColor = open ? Gold : Colors.Transparent;
            look.BorderWidthBottom = 5;
            button.AddThemeStyleboxOverride(state, look);
        }
        button.AddThemeColorOverride("font_color", open ? Gold : Dim);
        return button;
    }

    private static void Clear(Node node)
    {
        foreach (var child in node.GetChildren())
        {
            node.RemoveChild(child);
            child.QueueFree();
        }
    }

    private sealed class Session(NCharacterSelectScreen parent, CharacterModel initial, NCharacterSelectButton selected)
        : IAppearanceHost
    {
        private readonly ColorRect root = new() { Name = ScreenName, Color = Back, ZIndex = 100 };
        private readonly VBoxContainer targets = new(), content = new(), preview = new();
        private readonly Label note = new();
        private readonly List<IAppearancePage> pages = [];
        private Button standard = null!;
        private CharacterModel? character = initial;
        private AppearanceTarget? target;
        private string name = "";
        private string? tab;

        public Control Root => root;
        public VBoxContainer Content => content;
        public VBoxContainer Preview => preview;
        public CharacterModel? Character => character;
        public string? TargetId => target?.Id;
        public string TargetName => name;
        public string Note { get => note.Text; set => note.Text = value; }
        public void Redraw() => Run(Draw);

        internal void Build(IAppearanceProvider[] providers, string title)
        {
            root.Theme = GameTheme.Get();
            root.MouseFilter = Control.MouseFilterEnum.Stop;
            root.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            parent.AddChild(root);
            foreach (var provider in providers) Safely(() => pages.Add(provider.Open(this)));
            // Also when the screen underneath goes away, not only through the buttons.
            root.TreeExiting += Leave;
            var margin = new MarginContainer();
            margin.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
            foreach (string side in new[] { "margin_left", "margin_right", "margin_top", "margin_bottom" })
                margin.AddThemeConstantOverride(side, 32);
            root.AddChild(margin);
            var frame = new VBoxContainer();
            frame.AddThemeConstantOverride("separation", 16);
            margin.AddChild(frame);
            frame.AddChild(Text(title, 36, Gold));

            var body = new HBoxContainer { SizeFlagsVertical = Control.SizeFlags.ExpandFill };
            body.AddThemeConstantOverride("separation", 16);
            frame.AddChild(body);
            body.AddChild(Column(targets, 300, false));
            body.AddChild(Column(content, 0, true));
            var previewColumn = Column(preview, 540, false);
            previewColumn.Visible = pages.Any(page => page.HasPreview);
            body.AddChild(previewColumn);

            var footer = new HBoxContainer();
            footer.AddThemeConstantOverride("separation", 16);
            footer.AddChild(Flat(T("appearance.back"), false, () => Run(() =>
            {
                foreach (var page in pages) page.Revert();
                Close();
            })));
            standard = Flat(T("appearance.reset"), false, () => Run(() => pages.Select(page => page.Reset).FirstOrDefault(reset => reset != null)?.Run()));
            standard.Visible = false;
            footer.AddChild(standard);
            note.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            note.HorizontalAlignment = HorizontalAlignment.Center;
            note.AddThemeFontSizeOverride("font_size", 20);
            note.AddThemeColorOverride("font_color", Dim);
            footer.AddChild(note);
            var keep = Flat(T("appearance.save"), true, Close, 26);
            foreach (string state in new[] { "normal", "hover", "pressed", "focus" })
                keep.AddThemeStyleboxOverride(state, Card(new Color(state == "hover" ? "3b8a52" : "2f7244"), 14));
            footer.AddChild(keep);
            frame.AddChild(footer);

            name = character!.Title.GetFormattedText();
            Run(Draw);
        }

        private static ScrollContainer Column(VBoxContainer box, int width, bool expand)
        {
            var scroll = new ScrollContainer
            {
                CustomMinimumSize = new Vector2(width, 0), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled
            };
            if (expand) scroll.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            box.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            box.AddThemeConstantOverride("separation", 8);
            scroll.AddChild(box);
            return scroll;
        }

        // Errors stay on the screen instead of closing it.
        public void Run(Action action)
        {
            try { action(); }
            catch (Exception error)
            {
                GD.PushWarning($"[DirectPartySync] appearance: {error}");
                note.Text = T("appearance.failed", DescribeBase(error));
            }
        }

        // Once: pages put back what they show only for looking before the character is drawn again.
        private void Leave()
        {
            foreach (var page in pages) Safely(page.Closed);
            pages.Clear();
        }

        private void Close()
        {
            Leave();
            root.QueueFree();
            // Draws the character again with what is selected now.
            if (GodotObject.IsInstanceValid(parent) && GodotObject.IsInstanceValid(selected))
                Callable.From(() => parent.SelectCharacter(selected)).CallDeferred();
        }

        private void Draw()
        {
            foreach (var page in pages) page.Redrawing();
            DrawTargets();
            Clear(content);
            Clear(preview);
            var reset = pages.Select(page => page.Reset).FirstOrDefault(found => found != null);
            standard.Visible = reset != null;
            if (reset != null) (standard.Text, standard.TooltipText) = (reset.Label, reset.Tooltip);
            content.AddChild(Text(name, 30, Gold));
            foreach (var page in pages) page.Heading();
            if (target != null)
            {
                target.Draw();
                return;
            }
            var offered = pages.SelectMany(page => page.Tabs).ToArray();
            var open = offered.FirstOrDefault(found => found.Id == tab) ??
                offered.FirstOrDefault(found => found.Preferred) ?? offered.FirstOrDefault();
            if (open == null) return;
            tab = open.Id;
            var tabs = new HBoxContainer();
            foreach (var item in offered)
                tabs.AddChild(Tab(item.Title, item.Id == tab, () => Run(() =>
                {
                    tab = item.Id;
                    item.Selected?.Invoke();
                    Draw();
                })));
            content.AddChild(tabs);
            open.Draw();
        }

        private void DrawTargets()
        {
            Clear(targets);
            targets.AddChild(Text(T("appearance.characters"), 22, Dim));
            foreach (var item in ModelDb.AllCharacters)
            {
                string title = item.Title.GetFormattedText();
                var button = Flat(title, target == null && item == character, () => Choose(item, null, title));
                button.Icon = item.IconTexture;
                button.ExpandIcon = true;
                button.AddThemeConstantOverride("icon_max_width", 44);
                button.Alignment = HorizontalAlignment.Left;
                targets.AddChild(button);
            }
            foreach (var group in pages.SelectMany(page => page.Targets).Where(group => group.Items.Count > 0))
            {
                targets.AddChild(new HSeparator());
                targets.AddChild(Text(group.Title, 22, Dim));
                foreach (var item in group.Items)
                    targets.AddChild(Flat(item.Name, target?.Id == item.Id, () => Choose(null, item, item.Name)));
            }
        }

        private void Choose(CharacterModel? chosen, AppearanceTarget? other, string title) => Run(() =>
        {
            (character, target, name) = (chosen, other, title);
            if (other?.Tab is { } next) tab = next;
            note.Text = "";
            foreach (var page in pages) page.TargetChanged();
            Draw();
        });
    }
}
