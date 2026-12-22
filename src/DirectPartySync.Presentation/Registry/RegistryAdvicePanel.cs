using Godot;

namespace DirectPartySync.Presentation;

// What the registry has to say about patches, plugins and MODs: on the host's share screen a banner that only counts the
// items with a list behind it, and on the title screen one window, once, with the same list. What applies is decided in
// RegistryService; this only draws it. Nothing is installed, updated or removed from here.
internal sealed partial class SyncPanel
{
    private readonly PanelContainer adviceBanner = new() { Visible = false };
    private readonly Label adviceSummary = new() { AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
    private readonly VBoxContainer adviceList = new();
    private Control advicePopup = null!;
    private AdviceCard[] advice = [];

    private void BuildAdvice(VBoxContainer page)
    {
        adviceSummary.AddThemeFontSizeOverride("font_size", 20);
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 12);
        adviceBanner.AddChild(row);
        row.AddChild(adviceSummary);
        var show = new Button { Text = RegistryText.Show, CustomMinimumSize = new Vector2(190, 44) };
        show.AddThemeFontSizeOverride("font_size", 19);
        GameTheme.Plain(show, Quiet);
        show.Pressed += () => advicePopup.Show();
        row.AddChild(show);
        page.AddChild(adviceBanner);
        page.MoveChild(adviceBanner, 1);

        (advicePopup, var box) = Popup(Screen, RegistryText.Title, 920);
        box.AddChild(Text(RegistryText.Note, 17, Muted));
        box.AddChild(Scrolled(adviceList));
        AddClose(box, advicePopup);
    }

    // Asked again whenever the screen scans the MODs: what is installed does not change while it is open.
    private void LoadAdvice()
    {
        try { advice = PartyContext.Registry.Advice(PartyContext.Mods.Installed(), GameBuild(), TranslationServer.GetLocale(), PluginApi()); }
        catch (Exception error)
        {
            GD.PushWarning($"[DirectPartySync] registry advice: {error.Message}");
            advice = [];
        }
    }

    private static string? GameBuild()
    {
        try { return PartyContext.Game.Build(); }
        catch (Exception) { return null; /* the game version only narrows what applies */ }
    }

    private static string PluginApi() => $"{Contracts.PartySync.Version.Major}.{Contracts.PartySync.Version.Minor}";

    private void ShowAdvice()
    {
        adviceBanner.Visible = advice.Length > 0;
        Clear(adviceList);
        if (advice.Length == 0)
        {
            advicePopup.Hide();
            return;
        }
        int critical = advice.Count(card => card.Severity == AdviceSeverity.Critical);
        adviceSummary.Text = critical > 0 ? string.Format(RegistryText.SummaryCritical, advice.Length, critical)
            : string.Format(RegistryText.Summary, advice.Length);
        adviceBanner.AddThemeStyleboxOverride("panel", GameTheme.Surface(RowColor, SeverityColor(advice[0].Severity)));
        foreach (var card in advice) adviceList.AddChild(AdviceRow(card, () =>
        {
            LoadAdvice();
            Callable.From(ShowAdvice).CallDeferred();
        }));
    }

    // ---- The title screen: one window the first time something is new ----

    /// <summary>The window of the title screen. Shown by <see cref="TellNews"/> only; it covers the screen until closed.</summary>
    internal Control Notice { get; } = new() { Name = "DpsAdviceNotice", Visible = false, MouseFilter = Control.MouseFilterEnum.Stop };
    private readonly VBoxContainer noticeList = new();
    private Control noticePopup = null!;
    private AdviceCard[] news = [];

    private void BuildNotice()
    {
        Notice.Theme = GameTheme.Get();
        Notice.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        (noticePopup, var box) = Popup(Notice, RegistryText.NoticeTitle, 920);
        box.AddChild(Text(RegistryText.NoticeNote, 17, Muted));
        box.AddChild(Scrolled(noticeList));
        var close = new Button { Text = RegistryText.NoticeClose, CustomMinimumSize = new Vector2(0, 56) };
        GameTheme.Plain(close, Quiet);
        close.Pressed += CloseNotice;
        box.AddChild(close);
    }

    /// <summary>Tells what is new about the installed patches and plugins, once: what was told before in the same situation
    /// is not told again. Nothing is shown when there is nothing; any failure is silent.</summary>
    internal void TellNews()
    {
        try
        {
            news = PartyContext.Registry.News(PartyContext.Mods.Installed(), GameBuild(), TranslationServer.GetLocale(), PluginApi());
            if (news.Length == 0) return;
            Clear(noticeList);
            foreach (var card in news) noticeList.AddChild(AdviceRow(card, null));
            Notice.Show();
            noticePopup.Show();
            GD.Print($"[DirectPartySync] registry notice shown: {news.Length} item(s)");
        }
        catch (Exception error) { GD.PushWarning($"[DirectPartySync] registry notice: {error.Message}"); }
    }

    private void CloseNotice()
    {
        try { PartyContext.Registry.MarkTold(news); }
        catch (Exception error) { GD.PushWarning($"[DirectPartySync] registry notice: {error.Message}"); }
        noticePopup.Hide();
        Notice.Hide();
    }

    // ---- Rows ----

    private static Color SeverityColor(AdviceSeverity severity) =>
        severity == AdviceSeverity.Critical ? Bad : severity == AdviceSeverity.Recommended ? Gold : Muted;

    private static string StatusText(AdviceStatus status) => status switch
    {
        AdviceStatus.Missing => RegistryText.Missing, AdviceStatus.Update => RegistryText.Update,
        AdviceStatus.Incompatible => RegistryText.Incompatible, _ => RegistryText.Retire
    };

    private static string VersionLine(AdviceCard card)
    {
        string installed = card.Status == AdviceStatus.Missing ? RegistryText.VersionNone
            : card.InstalledVersion is { Length: > 0 } version ? version : RegistryText.VersionUnknown;
        return card.RecommendedVersion is { Length: > 0 } recommended
            ? string.Format(RegistryText.Versions, installed, recommended) : string.Format(RegistryText.VersionsInstalled, installed);
    }

    private static string ActionText(AdviceCard card) => card.Status switch
    {
        AdviceStatus.Missing => RegistryText.ActionMissing, AdviceStatus.Update => RegistryText.ActionUpdate,
        AdviceStatus.Incompatible => RegistryText.ActionIncompatible,
        _ => string.Format(RegistryText.ActionRetire, string.Join(RegistryText.TargetSeparator, card.Targets))
    };

    /// <param name="hidden">Called after the player ignored the item; null: the row has no ignore button.</param>
    private Control AdviceRow(AdviceCard card, Action? hidden)
    {
        var color = SeverityColor(card.Severity);
        var panel = new PanelContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        panel.AddThemeStyleboxOverride("panel", GameTheme.Surface(RowColor, color));
        var box = new VBoxContainer();
        box.AddThemeConstantOverride("separation", 4);
        panel.AddChild(box);
        string tag = card.Severity switch
        {
            AdviceSeverity.Critical => RegistryText.Critical, AdviceSeverity.Recommended => RegistryText.Recommended, _ => RegistryText.Optional
        };
        string kind = card.Kind switch
        {
            AdviceKind.Patch => RegistryText.KindPatch, AdviceKind.Plugin => RegistryText.KindPlugin, _ => RegistryText.KindMod
        };
        var head = new HBoxContainer();
        head.AddThemeConstantOverride("separation", 10);
        box.AddChild(head);
        head.AddChild(Text($"[{tag}]", 20, color));
        var name = Text($"{card.Name} ({kind})", 22, Gold);
        name.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        name.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        head.AddChild(name);
        box.AddChild(Text(StatusText(card.Status), 19, card.Status == AdviceStatus.Retire ? Muted : card.Status == AdviceStatus.Update ? Gold : Bad));
        box.AddChild(Text(VersionLine(card), 18, Colors.White));
        box.AddChild(Text(card.Reason, 19, Colors.White));
        box.AddChild(Text(string.Format(RegistryText.Targets, string.Join(RegistryText.TargetSeparator, card.Targets)), 17, Muted));
        box.AddChild(Text(ActionText(card), 17, Muted));
        var buttons = new HBoxContainer();
        buttons.AddThemeConstantOverride("separation", 10);
        box.AddChild(buttons);
        var open = new Button { Text = RegistryText.Open, CustomMinimumSize = new Vector2(230, 44), Disabled = card.Link == null };
        open.AddThemeFontSizeOverride("font_size", 18);
        GameTheme.Plain(open, Selected);
        if (card.Link == null) open.TooltipText = RegistryText.NoPage;
        else open.Pressed += () => OS.ShellOpen(card.Link);
        buttons.AddChild(open);
        if (hidden == null) return panel;
        var ignore = new Button { Text = RegistryText.Ignore, CustomMinimumSize = new Vector2(150, 44), TooltipText = RegistryText.IgnoreHint };
        ignore.AddThemeFontSizeOverride("font_size", 18);
        GameTheme.Plain(ignore, Quiet);
        ignore.Pressed += () =>
        {
            PartyContext.Registry.Ignore(card);
            hidden();
        };
        buttons.AddChild(ignore);
        return panel;
    }
}
