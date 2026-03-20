using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using TapTheSpire.Config;
using TapTheSpire.Services;

namespace TapTheSpire.Patches;

// ── Apply safe-area when GlobalUi initializes (run start) ──

[HarmonyPatch(typeof(NGlobalUi), "Initialize")]
internal static class GlobalUiInitSafeAreaPatch
{
    [HarmonyPostfix]
    private static void Postfix()
    {
        SafeAreaService.ResetCache();
        SafeAreaService.ApplyAll();
    }
}

// ── Reapply after window resize (game may reset offsets) ──

[HarmonyPatch(typeof(NGlobalUi), "OnWindowChange")]
internal static class WindowChangeSafeAreaPatch
{
    [HarmonyPostfix]
    private static void Postfix()
    {
        SafeAreaService.ApplyAll();
    }
}

// ── Combat pile safe-area: shift positions after vanilla calculates them ──
// DrawPile is bottom-left → shift right by margin.
// DiscardPile is bottom-right → shift left by margin.
// ExhaustPile is bottom-right (viewport-anchored) → shift left by margin.
// Fields _showPosition / _hidePosition are protected but accessible via publicizer.

[HarmonyPatch(typeof(NDrawPileButton), "SetAnimInOutPositions")]
internal static class DrawPileSafeAreaPatch
{
    [HarmonyPostfix]
    private static void Postfix(NDrawPileButton __instance)
    {
        float margin = TapTheSpireConfig.Current.SafeAreaMargin;
        if (margin <= 0f) return;
        __instance._showPosition += new Vector2(margin, 0f);
        __instance._hidePosition += new Vector2(margin, 0f);
        Log.Debug($"DrawPile safe-area: show={__instance._showPosition} hide={__instance._hidePosition}");
    }
}

[HarmonyPatch(typeof(NDiscardPileButton), "SetAnimInOutPositions")]
internal static class DiscardPileSafeAreaPatch
{
    [HarmonyPostfix]
    private static void Postfix(NDiscardPileButton __instance)
    {
        float margin = TapTheSpireConfig.Current.SafeAreaMargin;
        if (margin <= 0f) return;
        __instance._showPosition -= new Vector2(margin, 0f);
        __instance._hidePosition -= new Vector2(margin, 0f);
        Log.Debug($"DiscardPile safe-area: show={__instance._showPosition} hide={__instance._hidePosition}");
    }
}

[HarmonyPatch(typeof(NExhaustPileButton), "SetAnimInOutPositions")]
internal static class ExhaustPileSafeAreaPatch
{
    [HarmonyPostfix]
    private static void Postfix(NExhaustPileButton __instance)
    {
        float margin = TapTheSpireConfig.Current.SafeAreaMargin;
        if (margin <= 0f) return;
        __instance._showPosition -= new Vector2(margin, 0f);
        __instance._hidePosition -= new Vector2(margin, 0f);
        Log.Debug($"ExhaustPile safe-area: show={__instance._showPosition} hide={__instance._hidePosition}");
    }
}
