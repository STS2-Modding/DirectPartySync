using Godot;

namespace DirectPartySync.Presentation;

// Draws this mod's screens with the game's own art and fonts.
internal static class GameTheme
{
    internal static readonly Color Cream = new("#fff6e2"), Gold = new("#efc851"), Muted = new("#b4c6cc"),
        Outline = new("#1c2a33");

    private static Theme? theme;

    internal static Theme Get()
    {
        if (theme != null) return theme;
        theme = new Theme { DefaultFontSize = 20 };
        string font = TranslationServer.GetLocale().StartsWith("ja", StringComparison.OrdinalIgnoreCase) ||
                      TranslationServer.GetLocale().StartsWith("jpn", StringComparison.OrdinalIgnoreCase)
            ? "res://themes/fonts/jpn/noto_sans_cjkjp_bold_shared.tres" : "res://themes/kreon_bold_shared.tres";
        if (ResourceLoader.Exists(font)) theme.DefaultFont = GD.Load<Font>(font);
        foreach (string type in new[] { "Label", "Button", "CheckBox", "LineEdit" })
        {
            theme.SetColor("font_color", type, Cream);
            theme.SetColor("font_outline_color", type, Outline);
            theme.SetConstant("outline_size", type, 6);
        }
        theme.SetColor("font_hover_color", "Button", Colors.White);
        theme.SetColor("font_pressed_color", "Button", Gold);
        theme.SetColor("font_focus_color", "Button", Cream);
        theme.SetColor("font_disabled_color", "Button", new Color("#8d9498"));
        foreach (var (state, shade) in States)
            theme.SetStylebox(state, "Button", Art(Row, 40, shade, 30, 8));
        theme.SetStylebox("focus", "Button", new StyleBoxEmpty());
        theme.SetStylebox("normal", "LineEdit", Flat(new Color("#16232bcc")));
        theme.SetStylebox("focus", "LineEdit", new StyleBoxEmpty());
        foreach (var (icon, path) in new[] { ("checked", "checkbox_ticked"), ("unchecked", "checkbox_unticked"),
                     ("checked_disabled", "checkbox_ticked"), ("unchecked_disabled", "checkbox_unticked") })
            if (Sprite("ui_atlas.sprites/" + path) is { } texture)
                theme.SetIcon(icon, "CheckBox", Scaled(texture, 46, grey: icon.EndsWith("_disabled")));
        foreach (string state in new[] { "normal", "hover", "pressed", "disabled", "focus", "hover_pressed" })
            theme.SetStylebox(state, "CheckBox", new StyleBoxEmpty());
        foreach (string state in new[] { "normal", "read_only", "focus" })
            theme.SetStylebox(state, "TextEdit", new StyleBoxEmpty());
        theme.SetColor("font_readonly_color", "TextEdit", Cream);
        theme.SetColor("font_color", "TextEdit", Cream);
        theme.SetStylebox("grabber", "VScrollBar", Flat(Gold.Darkened(0.2f)));
        theme.SetStylebox("grabber_highlight", "VScrollBar", Flat(Gold));
        theme.SetStylebox("grabber_pressed", "VScrollBar", Flat(Gold));
        theme.SetStylebox("scroll", "VScrollBar", Flat(new Color("#16232b88")));
        return theme;
    }

    private const string Row = "res://images/ui/reward_screen/reward_item_button.png";
    private static readonly (string State, Color Shade)[] States =
    [
        ("normal", new Color(0.72f, 0.72f, 0.72f)), ("hover", Colors.White),
        ("pressed", new Color(1.15f, 1.15f, 1.15f)), ("disabled", new Color(0.42f, 0.44f, 0.46f))
    ];

    internal static StyleBox Panel() => Art("res://images/ui/reward_screen/reward_panel.png", 130, Colors.White, 58, 52);
    internal static StyleBox RowBox(bool lit) => Art(Row, 40, lit ? Colors.White : new Color(0.62f, 0.66f, 0.68f), 30, 18);

    // The same red and green plates the game's own yes/no popups use.
    internal static void Confirm(Button button) => Plate(button, "popup_confirm_button", green: true);
    internal static void Cancel(Button button) => Plate(button, "popup_cancel_button", green: false);

    // The sprite itself is blue; the game tints it with a shader, which a style box cannot use.
    private static Texture2D Greened(Texture2D texture)
    {
        using var image = Pixels(texture);
        for (int y = 0; y < image.GetHeight(); y++)
        for (int x = 0; x < image.GetWidth(); x++)
        {
            var pixel = image.GetPixel(x, y);
            image.SetPixel(x, y, new Color(pixel.R, pixel.B, pixel.G, pixel.A));
        }
        return ImageTexture.CreateFromImage(image);
    }

    private static void Plate(Button button, string name, bool green)
    {
        if (Sprite("ui_atlas.sprites/" + name) is not { } texture) return;
        if (green) texture = Greened(texture);
        foreach (var (state, shade) in States)
            button.AddThemeStyleboxOverride(state, new StyleBoxTexture
            {
                Texture = texture, ModulateColor = state == "normal" ? Colors.White : state == "disabled" ? shade : shade.Lightened(0.1f),
                TextureMarginLeft = 34, TextureMarginRight = 34, TextureMarginTop = 24, TextureMarginBottom = 24
            });
    }

    // Parchment banner with a title, as on the reward screen.
    internal static Control Banner(string title)
    {
        var holder = new Control { CustomMinimumSize = new Vector2(820, 130), SizeFlagsHorizontal = Control.SizeFlags.ShrinkCenter };
        const string path = "res://images/ui/reward_screen/reward_banner.png";
        if (ResourceLoader.Exists(path))
        {
            var art = new TextureRect
            {
                Texture = GD.Load<Texture2D>(path), ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.Scale
            };
            holder.AddChild(art);
            art.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        }
        var label = new Label { Text = title, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        label.AddThemeFontSizeOverride("font_size", 42);
        label.AddThemeConstantOverride("outline_size", 12);
        label.AddThemeColorOverride("font_outline_color", new Color("#4a3320"));
        holder.AddChild(label);
        label.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        label.OffsetBottom = -22;
        return holder;
    }

    private static StyleBox Art(string path, int margin, Color shade, int horizontal, int vertical)
    {
        StyleBox box = ResourceLoader.Exists(path)
            ? new StyleBoxTexture
            {
                Texture = GD.Load<Texture2D>(path), ModulateColor = shade,
                TextureMarginLeft = margin, TextureMarginRight = margin, TextureMarginTop = margin, TextureMarginBottom = margin
            }
            : Flat(new Color("#2b414c"));
        box.ContentMarginLeft = box.ContentMarginRight = horizontal;
        box.ContentMarginTop = box.ContentMarginBottom = vertical;
        return box;
    }

    // Quiet flat surfaces, so that only state and the main action stand out.
    internal static StyleBoxFlat Surface(Color color, Color? edge = null)
    {
        var box = Flat(color);
        box.ContentMarginLeft = box.ContentMarginRight = 14;
        box.ContentMarginTop = box.ContentMarginBottom = 8;
        if (edge is { } border)
        {
            box.BorderColor = border;
            box.BorderWidthLeft = 5;
        }
        return box;
    }

    internal static void Plain(Button button, Color color, Color? edge = null)
    {
        button.AddThemeStyleboxOverride("normal", Surface(color, edge));
        button.AddThemeStyleboxOverride("hover", Surface(color.Lightened(0.12f), edge));
        button.AddThemeStyleboxOverride("pressed", Surface(color.Lightened(0.18f), edge));
        button.AddThemeStyleboxOverride("disabled", Surface(color with { A = color.A * 0.5f }, edge));
        button.AddThemeConstantOverride("outline_size", 3);
    }

    private static StyleBoxFlat Flat(Color color)
    {
        var box = new StyleBoxFlat { BgColor = color };
        box.SetCornerRadiusAll(6);
        box.ContentMarginLeft = box.ContentMarginRight = 8;
        box.ContentMarginTop = box.ContentMarginBottom = 4;
        return box;
    }

    private static Texture2D? Sprite(string name)
    {
        string path = $"res://images/atlases/{name}.tres";
        return ResourceLoader.Exists(path) ? GD.Load<Texture2D>(path) : null;
    }

    // The sprites live in compressed atlases, which have to be decompressed before being cut out.
    private static Image Pixels(Texture2D texture)
    {
        var atlas = texture as AtlasTexture;
        var image = (atlas?.Atlas ?? texture).GetImage();
        if (image.IsCompressed()) image.Decompress();
        if (atlas == null) return image;
        using (image) return image.GetRegion((Rect2I)atlas.Region);
    }

    // "grey" marks a box that cannot be changed, such as a required MOD's.
    private static Texture2D Scaled(Texture2D texture, int size, bool grey = false)
    {
        using var image = Pixels(texture);
        image.Resize(size, size, Image.Interpolation.Lanczos);
        if (grey)
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                var pixel = image.GetPixel(x, y);
                float light = pixel.Luminance * 0.7f;
                image.SetPixel(x, y, new Color(light, light, light, pixel.A));
            }
        return ImageTexture.CreateFromImage(image);
    }
}
