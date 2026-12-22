using Godot;

namespace DirectPartySync.Presentation;

internal static class TrustedHostsDialog
{
    internal static ImageTexture? Avatar(ulong player)
    {
        if (PartyContext.Trust.Avatar(player) is not var (width, height, pixels)) return null;
        using var image = Image.CreateFromData(width, height, false, Image.Format.Rgba8, pixels);
        return ImageTexture.CreateFromImage(image);
    }

    internal static void Open(Node parent)
    {
        var dialog = new AcceptDialog { Title = T("trust.title"), MinSize = new Vector2I(760, 540), Theme = GameTheme.Get() };
        parent.AddChild(dialog);
        var rows = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        var scroll = new ScrollContainer { CustomMinimumSize = new Vector2(730, 440) };
        dialog.AddChild(scroll);
        scroll.AddChild(rows);

        void Draw()
        {
            foreach (var child in rows.GetChildren()) { rows.RemoveChild(child); child.QueueFree(); }
            var warning = new Button { Text = T("trust.resetWarning"), CustomMinimumSize = new Vector2(0, 52) };
            warning.Pressed += PartyContext.Trust.ResetHostWarning;
            rows.AddChild(warning);
            foreach (var host in PartyContext.Trust.List())
            {
                var row = new HBoxContainer();
                rows.AddChild(row);
                ulong id = host.SteamId;
                var avatar = new TextureRect { Texture = Avatar(id), CustomMinimumSize = new Vector2(42, 42),
                    ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize, StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered };
                row.AddChild(avatar);
                string name = PartyContext.Lobby.Ready ? PartyContext.Lobby.Name(id) : host.LastName;
                row.AddChild(new Label { Text = $"{name}\n" + T("trust.row", host.Added.ToLocalTime().ToString("yyyy-MM-dd HH:mm"), host.LastSync?.ToLocalTime().ToString("yyyy-MM-dd HH:mm")),
                    AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(320, 0) });
                var revoke = new Button { Text = T("trust.revoke"), CustomMinimumSize = new Vector2(170, 52) };
                revoke.Pressed += () => { PartyContext.Trust.Remove(host.SteamId); Draw(); };
                row.AddChild(revoke);
            }
            var clear = new Button { Text = T("trust.revokeAll"), CustomMinimumSize = new Vector2(0, 52) };
            clear.Pressed += () =>
            {
                var confirm = new ConfirmationDialog { DialogText = T("trust.revokeAll.confirm") };
                dialog.AddChild(confirm);
                confirm.Confirmed += () => { PartyContext.Trust.Clear(); Draw(); confirm.QueueFree(); };
                confirm.Canceled += confirm.QueueFree;
                confirm.PopupCentered();
            };
            rows.AddChild(clear);
        }
        Draw();
        dialog.Confirmed += dialog.QueueFree;
        dialog.CloseRequested += dialog.QueueFree;
        dialog.PopupCentered();
    }
}
