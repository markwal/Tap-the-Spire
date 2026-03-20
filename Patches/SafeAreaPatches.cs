using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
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

// ── Combat pile safe-area: delegate to SafeAreaService for live-update support ──
// DrawPile is bottom-left → shift right by margin (+1 direction).
// DiscardPile is bottom-right → shift left by margin (-1 direction).
// ExhaustPile is bottom-right (viewport-anchored) → shift left by margin (-1 direction).
// SafeAreaService caches vanilla positions and re-applies when margin slider changes.

[HarmonyPatch(typeof(NDrawPileButton), "SetAnimInOutPositions")]
internal static class DrawPileSafeAreaPatch
{
    [HarmonyPostfix]
    private static void Postfix(NDrawPileButton __instance)
    {
        SafeAreaService.RegisterPileMargin(__instance, +1f);
    }
}

[HarmonyPatch(typeof(NDiscardPileButton), "SetAnimInOutPositions")]
internal static class DiscardPileSafeAreaPatch
{
    [HarmonyPostfix]
    private static void Postfix(NDiscardPileButton __instance)
    {
        SafeAreaService.RegisterPileMargin(__instance, -1f);
    }
}

[HarmonyPatch(typeof(NExhaustPileButton), "SetAnimInOutPositions")]
internal static class ExhaustPileSafeAreaPatch
{
    [HarmonyPostfix]
    private static void Postfix(NExhaustPileButton __instance)
    {
        SafeAreaService.RegisterPileMargin(__instance, -1f);
    }
}
