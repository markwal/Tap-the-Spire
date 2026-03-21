using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.InspectScreens;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using TapTheSpire.Services;

namespace TapTheSpire.Patches;

// ── Capture base ContentScaleSize after game sets it in ApplyDisplaySettings ──
// Decompiled: NGame.ApplyDisplaySettings sets ContentScaleSize per aspect ratio.

[HarmonyPatch(typeof(NGame), "ApplyDisplaySettings")]
internal static class GameApplyDisplaySettingsPatch
{
    [HarmonyPostfix]
    private static void Postfix()
    {
        UiScaleService.OnGameContentScaleChanged();
    }
}

// ── In-game: capture base after NGlobalUi.OnWindowChange adjusts for Auto aspect ──
// Decompiled: NGlobalUi.OnWindowChange (no params) sets ContentScaleSize when Auto.

[HarmonyPatch(typeof(NGlobalUi), "OnWindowChange")]
internal static class GlobalUiWindowChangeScalePatch
{
    /// <summary>
    /// Prefix: skip vanilla's ContentScaleSize write while UiScaleService is applying.
    /// </summary>
    [HarmonyPrefix]
    private static bool Prefix()
    {
        return !UiScaleService.IsApplying;
    }

    [HarmonyPostfix]
    private static void Postfix()
    {
        UiScaleService.OnGameContentScaleChanged();
    }
}

// ── Main menu: capture base ContentScaleSize but don't apply scale ──
// Decompiled: NMainMenu.OnWindowChange(bool isAspectRatioAuto) sets ContentScaleSize.
// _mainMenuActive defaults to true in UiScaleService; cleared when NGlobalUi.Initialize fires.

[HarmonyPatch(typeof(NMainMenu), "OnWindowChange")]
internal static class MainMenuWindowChangeScalePatch
{
    [HarmonyPrefix]
    private static bool Prefix()
    {
        return !UiScaleService.IsApplying;
    }

    [HarmonyPostfix]
    private static void Postfix()
    {
        // Capture base but don't apply scale (main menu is active by default).
        UiScaleService.OnGameContentScaleChanged();
    }
}

// ── CRITICAL: Reset scaling BEFORE returning to main menu to prevent crash ──
// Decompiled: NGame.ReturnToMainMenu() calls FadeOut → CleanUp → LoadMainMenu.
// The crash occurs when LoadMainMenu creates the main menu scene with non-standard
// ContentScaleSize. We must restore base BEFORE the scene swap.
// This prefix runs before FadeOut, ensuring the scale is reset early.

[HarmonyPatch(typeof(NGame), "ReturnToMainMenu")]
internal static class ReturnToMainMenuScalePatch
{
    [HarmonyPrefix]
    private static void Prefix()
    {
        UiScaleService.OnMainMenuEntered();
        CombatCreatureOffsetService.Reset();
    }
}

// ── Also handle GoToTimeline (other path back to main menu) ──
// Decompiled: NGame.GoToTimeline() → FadeOut → CleanUp → LoadMainMenu(openTimeline: true)

[HarmonyPatch(typeof(NGame), "GoToTimeline")]
internal static class GoToTimelineScalePatch
{
    [HarmonyPrefix]
    private static void Prefix()
    {
        UiScaleService.OnMainMenuEntered();
        CombatCreatureOffsetService.Reset();
    }
}

// ── Detect main menu exit: NGlobalUi.Initialize means a run started ──
// This is where we resume scaling after main menu.

[HarmonyPatch(typeof(NGlobalUi), "Initialize")]
internal static class GlobalUiInitScalePatch
{
    [HarmonyPostfix]
    private static void Postfix()
    {
        UiScaleService.OnMainMenuExited();
    }
}

// ── Detect main menu entry via _Ready (fallback for initial startup) ──

[HarmonyPatch(typeof(NMainMenu), "_Ready")]
internal static class MainMenuReadyScalePatch
{
    [HarmonyPostfix]
    private static void Postfix()
    {
        UiScaleService.OnMainMenuEntered();
    }
}

// ── Apply ContentScaleSize when combat room is set up ──
// Decompiled: NCombatRoom.OnCombatSetUp fires after UI activates and background loads.
// ContentScaleSize is only modified during combat; all other rooms use vanilla scaling
// so that backgrounds, particle overlays, and event layouts render correctly.

[HarmonyPatch(typeof(NCombatRoom), "OnCombatSetUp")]
internal static class CombatRoomSetUpScalePatch
{
    [HarmonyPostfix]
    private static void Postfix()
    {
        UiScaleService.OnCombatEntered();
    }
}

// ── Restore vanilla ContentScaleSize when combat room exits ──
// _ExitTree fires when the node is removed from the scene tree (room transition).
// By this point, overlay screens (Rewards, CardReward) are already closed.
// Restoring base scale here means the next room (event, treasure, merchant, rest site)
// loads with vanilla ContentScaleSize.

[HarmonyPatch(typeof(NCombatRoom), "_ExitTree")]
internal static class CombatRoomExitScalePatch
{
    [HarmonyPostfix]
    private static void Postfix()
    {
        UiScaleService.OnCombatExited();
    }
}

// ── Creature counter-scaling: postfix on AdjustCreatureScaleForAspectRatio ──
// Decompiled: NCombatRoom.AdjustCreatureScaleForAspectRatio (private) resets
// _allyContainer.Scale and _enemyContainer.Scale to Vector2.One (or overflow-adjusted).
// It's connected to Viewport.SizeChanged — fires on every ContentScaleSize change.
// Our postfix multiplies the vanilla Scale by the inverse factor so creatures
// stay at their vanilla apparent size despite the smaller virtual canvas.
//
// This is the ONLY reliable hook for creature scaling because vanilla resets
// the containers' Scale on every SizeChanged, overwriting any external modification.

[HarmonyPatch(typeof(NCombatRoom), "AdjustCreatureScaleForAspectRatio")]
internal static class CreatureScaleAdjustPostfix
{
    [HarmonyPostfix]
    private static void Postfix(NCombatRoom __instance)
    {
        var inverse = UiScaleService.GetCreatureInverseFactor();
        if (inverse >= 0.999f) return; // 1.0 = no adjustment needed

        // Access AllyContainer and EnemyContainer via unique name lookup.
        // These are the direct children of CombatSceneContainer.
        var allyContainer = __instance.GetNodeOrNull("%AllyContainer") as Control;
        var enemyContainer = __instance.GetNodeOrNull("%EnemyContainer") as Control;

        if (allyContainer != null && GodotObject.IsInstanceValid(allyContainer))
            allyContainer.Scale *= inverse;

        if (enemyContainer != null && GodotObject.IsInstanceValid(enemyContainer))
            enemyContainer.Scale *= inverse;

        Log.Debug($"[UiScale] Creature containers counter-scaled by {inverse:F3}");
    }
}

// ── Scaling strategy: combat rooms only ──
// ContentScaleSize (UiScale) is applied exclusively during combat via OnCombatEntered/OnCombatExited.
// All non-combat rooms (events, treasure, merchant, rest sites) use vanilla ContentScaleSize.
// This ensures backgrounds, particle overlays, Neow, and event layouts render correctly.
//
// Only overlay screens that appear DURING combat need counter-scaling:
//   - InspectRelicScreen: fixed-size Popup (864x864) overflows the reduced virtual canvas
//   - RewardsScreen: fixed-size Rewards window
// These overlays are registered at _Ready and counter-scaled only while _inCombat is true.
// On combat exit, counter-scales are restored to original and ContentScaleSize returns to base.

// ── Inspect-relic modal: counter-scale Popup so it doesn't overflow the virtual canvas ──
// Decompiled: inspect_relic_screen.tscn — Popup node is center-anchored with fixed
// offsets ±432 / -400..+464 giving a constant size of 864x864 virtual units, designed
// for a 1920x1080 canvas. At UiScale=1.6 the virtual canvas is 1200x675 and the popup
// (864 virt → 1382 phys px tall) overflows the screen. Counter-scale by 1/UiScale restores
// the vanilla 864-physical-pixel appearance. PivotOffset=Size/2 keeps it centered.
// NInspectRelicScreen.Open() only tweens position and modulate — Scale is unaffected. ✓

[HarmonyPatch(typeof(NInspectRelicScreen), "_Ready")]
internal static class InspectRelicScreenReadyScalePatch
{
    [HarmonyPostfix]
    private static void Postfix(NInspectRelicScreen __instance)
    {
        if (!GodotObject.IsInstanceValid(__instance)) return;
        var popup = __instance.GetNodeOrNull("%Popup") as Control;
        if (popup != null && GodotObject.IsInstanceValid(popup))
            UiScaleService.RegisterRoomCounterScale(popup);
    }
}

// ── Rewards screen: counter-scale Rewards window so it doesn't overflow the virtual canvas ──
// Decompiled: rewards_screen.tscn — Rewards node is center-anchored with fixed
// offsets ±264 / -304..+336 giving a constant size of 526x640 virtual units.
// At UiScale=1.6 on 1920x1080, physical height = 640*1.6 = 1024px which overflows 1080px.
// On Steam Deck (800x500 virtual canvas) it also overflows. Counter-scale by 1/UiScale fixes this.
// NRewardsScreen only tweens modulate on _rewardsWindow — Scale is unaffected. ✓

[HarmonyPatch(typeof(NRewardsScreen), "_Ready")]
internal static class RewardsScreenReadyScalePatch
{
    [HarmonyPostfix]
    private static void Postfix(NRewardsScreen __instance)
    {
        if (!GodotObject.IsInstanceValid(__instance)) return;
        var rewards = __instance.GetNodeOrNull("Rewards") as Control;
        if (rewards != null && GodotObject.IsInstanceValid(rewards))
            UiScaleService.RegisterRoomCounterScale(rewards);
    }
}
