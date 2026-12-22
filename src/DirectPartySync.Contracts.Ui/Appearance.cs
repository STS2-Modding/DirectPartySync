using Godot;
using MegaCrit.Sts2.Core.Models;

namespace DirectPartySync.Contracts.Ui;

/// <summary>Takes part in the appearance screen that opens from character select. The core owns the screen and the
/// plugins what is on it; without a plugin that offers something there is no button.</summary>
public interface IAppearanceProvider : ICapability
{
    /// <summary>Summary lines, tabs and targets appear in this order, and the first offer names the screen.</summary>
    int Order { get; }
    /// <summary>Called each time the select screen shows a character; null is given for a random or locked one, when
    /// no summary is drawn. Null back when there is nothing to offer now.</summary>
    AppearanceOffer? CharacterShown(Control screen, CharacterModel? character);
    /// <summary>The screen was opened.</summary>
    IAppearancePage Open(IAppearanceHost host);
}

public sealed record AppearanceLine(string Name, string Value);

public sealed record AppearanceOffer(string Title, IReadOnlyList<AppearanceLine> Summary);

/// <summary>The screen, as a page sees it.</summary>
public interface IAppearanceHost
{
    /// <summary>The whole screen, for what is laid over it. Freed when the screen closes.</summary>
    Control Root { get; }
    VBoxContainer Content { get; }
    VBoxContainer Preview { get; }
    /// <summary>The character chosen on the left; null while another target is.</summary>
    CharacterModel? Character { get; }
    /// <summary>The chosen <see cref="AppearanceTarget.Id"/>; null while a character is.</summary>
    string? TargetId { get; }
    string TargetName { get; }
    /// <summary>The line at the bottom. Cleared when another target is chosen.</summary>
    string Note { get; set; }
    void Redraw();
    /// <summary>An error is shown on the screen instead of closing it.</summary>
    void Run(Action action);
}

/// <param name="Preferred">Shown first, before the tabs ahead of it.</param>
/// <param name="Selected">The tab was pressed; drawing follows.</param>
public sealed record AppearanceTab(string Id, string Title, Action Draw, bool Preferred = false, Action? Selected = null);

/// <param name="Tab">The tab a character shows when chosen after this target; null leaves it.</param>
public sealed record AppearanceTarget(string Id, string Name, Action Draw, string? Tab = null);

public sealed record AppearanceTargets(string Title, IReadOnlyList<AppearanceTarget> Items);

/// <summary>A button that puts the chosen target back to the game's own look.</summary>
public sealed record AppearanceReset(string Label, string Tooltip, Action Run);

/// <summary>One plugin's part of one opened screen.</summary>
public interface IAppearancePage
{
    IReadOnlyList<AppearanceTab> Tabs { get; }
    /// <summary>More groups in the left column, after the characters.</summary>
    IReadOnlyList<AppearanceTargets> Targets { get; }
    /// <summary>Whether the screen needs its preview column.</summary>
    bool HasPreview { get; }
    AppearanceReset? Reset { get; }
    /// <summary>The screen is about to be drawn again: put back what was changed only to show it.</summary>
    void Redrawing();
    /// <summary>Drawn under the target's name, before the tabs.</summary>
    void Heading();
    void TargetChanged();
    /// <summary>Puts back what was there when the screen opened.</summary>
    void Revert();
    void Closed();
}
