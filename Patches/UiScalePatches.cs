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
// Applies ContentScaleSize immediately for the rest of the run (run-wide scaling).
// GlobalUI (TopBar, pause menu, map, smithing, deck view) stays at the scaled size.
// Non-combat rooms counter-scale their own roots in _Ready via NonCombatRoomCounterScalePatches.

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

// ── Combat room: set _inCombat = true in _EnterTree (before _Ready) ──
// ContentScaleSize is already applied from run start.
// _inCombat must be true BEFORE _Ready so GetCreatureInverseFactor() returns the
// correct value when NCombatRoom._Ready calls AdjustCreatureScaleForAspectRatio()
// directly at line 174 (not just via SizeChanged). Pile buttons also capture their
// AnimIn positions at the already-reduced canvas size — no timing issue. ✓
// Decompiled: NCombatRoom._EnterTree fires before _Ready.

[HarmonyPatch(typeof(NCombatRoom), "_EnterTree")]
internal static class CombatRoomEnterTreeScalePatch
{
    [HarmonyPostfix]
    private static void Postfix()
    {
        UiScaleService.OnCombatEntered();
    }
}

// ── Re-apply hand counter-scale after OnCombatSetUp (hand nodes now exist) ──
// ContentScaleSize is already reduced from _EnterTree. RefreshNow re-runs
// ApplyHandCounterScale now that NCombatRoom.Ui?.Hand is available.

[HarmonyPatch(typeof(NCombatRoom), "OnCombatSetUp")]
internal static class CombatRoomSetUpScalePatch
{
    [HarmonyPostfix]
    private static void Postfix()
    {
        UiScaleService.RefreshNow();
    }
}

// ── Combat room: clear _inCombat on _ExitTree ──
// ContentScaleSize stays reduced for the whole run.
// Hand counter-scale tracking is cleared (NCombatRoom nodes about to be freed).
// The next non-combat room counter-scales its own root in _Ready.
// Note: CombatCreatureOffsetPatches.cs ALSO patches _ExitTree (for creature offset reset).
// Harmony supports multiple postfixes on the same method; both run independently.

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
// It's connected to Viewport.SizeChanged — but with run-wide ContentScaleSize,
// no new SizeChanged fires at combat entry. Instead, vanilla calls this method
// DIRECTLY in NCombatRoom._Ready at line 174 — our postfix fires then,
// _inCombat is already true, and the inverse scale is applied. ✓
// Still fires on window resize / resolution change via SizeChanged as before.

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

// ── Scaling strategy: run-wide ContentScaleSize + non-combat room root counter-scaling ──
// ContentScaleSize is applied once when a run starts (NGlobalUi.Initialize) and
// restored when returning to main menu.
//
// GlobalUI (NGlobalUi → TopBar, relic icons, pause menu, map screen, smithing,
// deck view) is a separate scene-tree branch that lives OUTSIDE room nodes.
// It is NEVER counter-scaled and always appears at the larger scaled size. ✓
//
// Non-combat rooms (event, merchant, rest-site, treasure) have center-anchored
// backgrounds with fixed offsets. Their scene-root Controls are counter-scaled
// by 1/uiScale from the virtual canvas center in NonCombatRoomCounterScalePatches.cs.
// This restores background and in-room UI to vanilla apparent physical size, while
// GlobalUI stays enlarged.
//
// Only fixed-pixel modals that extend beyond the scaled canvas need counter-scaling:
//   - InspectRelicScreen Popup (864×864 virtual units)
//   - RewardsScreen Rewards window
// These register via _Ready and are counter-scaled for the whole run.

// ── Inspect-relic modal: counter-scale Popup so it doesn't overflow the virtual canvas ──
// Decompiled: inspect_relic_screen.tscn — Popup node is center-anchored with fixed
// offsets ±432 / -400..+464 giving a constant size of 864×864 virtual units, designed
// for a 1920×1080 canvas. At UiScale=1.6 the virtual canvas is 1200×675 and the popup
// (864 virt → 1382 phys px tall) overflows the screen. Counter-scale by 1/UiScale restores
// the vanilla 864-physical-pixel appearance. PivotOffset=Size/2 keeps it centered.
// NInspectRelicScreen.Open() only tweens position and modulate — Scale is unaffected. ✓
// Counter-scaled for the whole run (InspectRelic can be opened from TopBar at any time).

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
// offsets ±264 / -304..+336 giving a constant size of 526×640 virtual units.
// At UiScale=1.6 on 1920×1080, physical height = 640×1.6 = 1024px which overflows 1080px.
// On Steam Deck (800×500 virtual canvas) it also overflows. Counter-scale by 1/UiScale.
// NRewardsScreen only tweens modulate on _rewardsWindow — Scale is unaffected. ✓
// Counter-scaled for the whole run (Rewards appears after combat, before room transition).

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
