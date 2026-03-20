using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes.Events;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;
using TapTheSpire.Config;
using TapTheSpire.Services;

namespace TapTheSpire.Patches;

// ── Event option buttons: double-tap to confirm ──

[HarmonyPatch(typeof(NEventOptionButton), "OnRelease")]
internal static class EventOptionDoubleClickPatch
{
    [HarmonyPrefix]
    private static bool Prefix(NEventOptionButton __instance)
    {
        if (!TapTheSpireConfig.Current.EnableDoubleTapConfirm)
            return true;

        // Let vanilla handle locked options
        if (__instance.Option != null && __instance.Option.IsLocked)
            return true;

        var service = DoubleTapConfirmService.Instance;
        if (service == null)
            return true;

        return service.ShouldExecute(__instance);
    }
}

// ── Event option button unfocus: clear tap state ──

[HarmonyPatch(typeof(NEventOptionButton), "OnUnfocus")]
internal static class EventOptionUnfocusPatch
{
    [HarmonyPostfix]
    private static void Postfix(NEventOptionButton __instance)
    {
        DoubleTapConfirmService.Instance?.ClearNode(__instance.GetInstanceId());
    }
}

// ── Merchant slots: double-tap to confirm purchase ──
// We patch OnMouseReleased since OnReleased is private async Task.
// OnMouseReleased is the actual input entry point from the signal.

[HarmonyPatch(typeof(NMerchantSlot), "OnMouseReleased")]
internal static class MerchantSlotMouseReleasedPatch
{
    [HarmonyPrefix]
    private static bool Prefix(NMerchantSlot __instance, InputEvent inputEvent)
    {
        if (!TapTheSpireConfig.Current.EnableDoubleTapConfirm)
            return true;

        // Only intercept left-click (right-click is preview)
        if (inputEvent is not InputEventMouseButton { ButtonIndex: MouseButton.Left })
            return true;

        // Don't intercept if item is sold out
        var entry = __instance.Entry;
        if (entry == null || !entry.IsStocked)
            return true;

        var service = DoubleTapConfirmService.Instance;
        if (service == null)
            return true;

        return service.ShouldExecute(__instance);
    }
}

// ── Merchant slot unfocus: clear tap state ──

[HarmonyPatch(typeof(NMerchantSlot), "OnUnfocus")]
internal static class MerchantSlotUnfocusPatch
{
    [HarmonyPostfix]
    private static void Postfix(NMerchantSlot __instance)
    {
        DoubleTapConfirmService.Instance?.ClearNode(__instance.GetInstanceId());
    }
}
