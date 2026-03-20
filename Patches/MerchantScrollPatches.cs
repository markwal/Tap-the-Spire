using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;
using TapTheSpire.Services;

namespace TapTheSpire.Patches;

// ── Enable merchant carpet scrolling when the inventory opens ──
// Decompiled: NMerchantInventory.Open → animates SlotsContainer.Position.Y to 80f.
// We enable scrolling on SlotsContainer so the carpet can be panned vertically
// when content overflows the viewport (common at higher UI scale values).

[HarmonyPatch(typeof(NMerchantInventory), nameof(NMerchantInventory.Open))]
internal static class MerchantInventoryOpenScrollPatch
{
    [HarmonyPostfix]
    private static void Postfix(NMerchantInventory __instance)
    {
        var slotsContainer = __instance.GetNodeOrNull("%SlotsContainer") as Control;
        if (slotsContainer != null && GodotObject.IsInstanceValid(slotsContainer))
        {
            // 80f is the open animation target Y from decompiled NMerchantInventory
            MerchantScrollService.EnableScroll(slotsContainer, 80f);
        }
    }
}

// ── Disable scrolling when the merchant inventory exits the tree ──
// Safety cleanup: if the node is freed or the scene changes, stop scrolling.

[HarmonyPatch(typeof(NMerchantInventory), "_ExitTree")]
internal static class MerchantInventoryExitTreeScrollPatch
{
    [HarmonyPostfix]
    private static void Postfix()
    {
        MerchantScrollService.DisableScroll();
    }
}

// ── Global input hook: route input to MerchantScrollService ──
// Decompiled: NGame._Input is the global input handler.
// The scroll service needs to receive all input events (mouse wheel, pan, touch)
// to implement scrolling regardless of which control has focus.

[HarmonyPatch(typeof(NGame), "_Input")]
internal static class GameInputMerchantScrollPatch
{
    [HarmonyPostfix]
    private static void Postfix(InputEvent inputEvent)
    {
        MerchantScrollService.HandleInput(inputEvent);
    }
}
