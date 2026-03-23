using Godot;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.Capstones;
using MegaCrit.Sts2.Core.Nodes.Screens.Settings;

namespace TapTheSpire.Services;

/// <summary>
/// Pause-menu-only scrollbar alignment fix for the in-run settings screen.
///
/// Decompiled references:
/// - NTopBarPauseButton.OnRelease opens CapstoneSubmenuType.PauseMenu.
/// - NCapstoneSubmenuStack.ShowScreen stores ScreenType == NetScreenType.PauseMenu.
/// - NSettingsScreen.OnSubmenuOpened is the entry point when Settings is pushed.
/// - settings_screen.tscn uses node path "%ScrollContainer/Scrollbar".
///
/// Behavior:
/// - Always on (no config toggle).
/// - Applies only when Settings is opened from the pause capstone stack.
/// - Leaves main-menu settings and all other screens untouched.
/// </summary>
internal static class PauseMenuScrollbarService
{
    private const float RightMarginPx = 12f;
    private const float FallbackScrollbarWidthPx = 48f;

    public static void ApplyPauseMenuScrollbarLayout(NSettingsScreen settingsScreen)
    {
        if (!GodotObject.IsInstanceValid(settingsScreen))
            return;
        if (!IsPauseMenuCapstoneActive())
            return;

        // Run after layout so Size-based width reads are valid.
        Callable.From(() => ApplyNow(settingsScreen)).CallDeferred();
    }

    private static void ApplyNow(NSettingsScreen settingsScreen)
    {
        if (!GodotObject.IsInstanceValid(settingsScreen))
            return;

        var scrollContainer = settingsScreen.GetNodeOrNull("%ScrollContainer") as Control;
        var scrollbar = scrollContainer?.GetNodeOrNull("Scrollbar") as Control;
        if (scrollbar == null || !GodotObject.IsInstanceValid(scrollbar))
            return;

        var width = scrollbar.Size.X > 1f ? scrollbar.Size.X : FallbackScrollbarWidthPx;

        // Preserve vertical anchoring/offsets from vanilla and only move to right edge.
        var anchorTop = scrollbar.AnchorTop;
        var anchorBottom = scrollbar.AnchorBottom;
        var offsetTop = scrollbar.OffsetTop;
        var offsetBottom = scrollbar.OffsetBottom;

        scrollbar.AnchorLeft = 1f;
        scrollbar.AnchorRight = 1f;
        scrollbar.AnchorTop = anchorTop;
        scrollbar.AnchorBottom = anchorBottom;

        scrollbar.OffsetLeft = -RightMarginPx - width;
        scrollbar.OffsetRight = -RightMarginPx;
        scrollbar.OffsetTop = offsetTop;
        scrollbar.OffsetBottom = offsetBottom;

        scrollbar.GrowHorizontal = Control.GrowDirection.Begin;

        Log.Debug($"[PauseMenuScrollbar] Applied right-edge layout. width={width:F1} margin={RightMarginPx:F1}");
    }

    private static bool IsPauseMenuCapstoneActive()
    {
        if (NCapstoneContainer.Instance?.CurrentCapstoneScreen is not NCapstoneSubmenuStack stack)
            return false;

        return stack.ScreenType == NetScreenType.PauseMenu;
    }
}
