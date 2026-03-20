using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Rooms;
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

// ── Apply counter-scales when combat room is set up ──
// Decompiled: NCombatRoom.OnCombatSetUp fires after UI activates and background loads.
// Hand counter-scaling must be applied after the combat scene nodes exist.

[HarmonyPatch(typeof(NCombatRoom), "OnCombatSetUp")]
internal static class CombatRoomSetUpScalePatch
{
    [HarmonyPostfix]
    private static void Postfix()
    {
        UiScaleService.RefreshNow();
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

// ── Merchant room: counter-scale SceneContainer so background+characters stay vanilla size ──
// Decompiled: merchant_room.tscn has SceneContainer as a direct child of MerchantRoom.
// SceneContainer holds BgContainer (background), CharacterContainer (players), MerchantButton.
// These should NOT scale with ContentScaleSize — only UI elements (Inventory, ProceedButton) should.

[HarmonyPatch(typeof(NMerchantRoom), "_Ready")]
internal static class MerchantRoomReadyScalePatch
{
    [HarmonyPostfix]
    private static void Postfix(NMerchantRoom __instance)
    {
        // SceneContainer is not exposed as a property; find it by name.
        var sceneContainer = __instance.GetNodeOrNull("SceneContainer") as Control;
        if (sceneContainer != null && GodotObject.IsInstanceValid(sceneContainer))
        {
            UiScaleService.RegisterRoomCounterScale(sceneContainer);
        }
    }
}

// ── Rest site room: counter-scale BgContainer so campfire scene stays vanilla size ──
// Decompiled: NRestSiteRoom._Ready → BgContainer = GetNode<Control>("BgContainer")
// BgContainer holds the campfire background and Character_1..4 slots.

[HarmonyPatch(typeof(NRestSiteRoom), "_Ready")]
internal static class RestSiteRoomReadyScalePatch
{
    [HarmonyPostfix]
    private static void Postfix(NRestSiteRoom __instance)
    {
        var bgContainer = __instance.GetNodeOrNull("BgContainer") as Control;
        if (bgContainer != null && GodotObject.IsInstanceValid(bgContainer))
        {
            UiScaleService.RegisterRoomCounterScale(bgContainer);
        }
    }
}

// ── Event room: counter-scale EventContainer so event layouts stay vanilla size ──
// Decompiled: NEventRoom._Ready → _eventContainer = GetNode<NSceneContainer>("%EventContainer")
// EventContainer holds all event layout content.

[HarmonyPatch(typeof(NEventRoom), "_Ready")]
internal static class EventRoomReadyScalePatch
{
    [HarmonyPostfix]
    private static void Postfix(NEventRoom __instance)
    {
        var eventContainer = __instance.GetNodeOrNull("%EventContainer") as Control;
        if (eventContainer != null && GodotObject.IsInstanceValid(eventContainer))
        {
            UiScaleService.RegisterRoomCounterScale(eventContainer);
        }
    }
}
