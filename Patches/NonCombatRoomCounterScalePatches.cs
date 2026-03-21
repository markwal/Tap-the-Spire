using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using TapTheSpire.Services;

namespace TapTheSpire.Patches;

// ── Non-combat room root counter-scaling ──
// ContentScaleSize is active for the entire run (run-wide scaling). This makes
// GlobalUI (TopBar, relic icons, pause menu, map, smithing, deck view) appear
// larger — which is the goal.
//
// Problem: non-combat rooms have center-anchored BgContainer nodes with fixed
// offsets. With a smaller virtual canvas (e.g., 1280×720 at UiScale=1.5), those
// fixed-offset nodes render at the same virtual size but each virtual unit is now
// 1.5× physical pixels → backgrounds appear zoomed/overflowing.
//
// Solution: counter-scale the ROOM ROOT Control by 1/uiScale from the virtual
// canvas center (PivotOffset = Size/2). Mathematical proof:
//
//   At UiScale=1.5, virtual canvas = 1280×720, canvas center = (640, 360).
//   Merchant BgContainer center in virtual coords = (950, 440).
//   After room root scale 0.667 from (640, 360):
//     virtual_center = (640 + (950−640)×0.667, 360 + (440−360)×0.667) = (847, 413)
//     physical_center = (847×1.5, 413×1.5) = (1270, 620)
//   Vanilla (1920×1080 virtual): physical_center = (1270, 620) ✓ — exact match.
//
// The room root is full-rect (anchors_preset=15), so Size = virtual canvas after
// the layout pass. We use CallDeferred to ensure Size is resolved.
//
// Decompiled references:
//   merchant_room.tscn  — MerchantRoom  Control, anchors_preset=15
//   event_room.tscn     — EventRoom     Control, anchors_preset=15
//   rest_site_room.tscn — RestSiteRoom  Control, anchors_preset=15
//   treasure_room.tscn  — TreasureRoom  Control, anchors_preset=15
// All have _Ready() overrides confirmed in decompiled source.

[HarmonyPatch(typeof(NMerchantRoom), "_Ready")]
internal static class MerchantRoomReadyCounterScalePatch
{
    [HarmonyPostfix]
    private static void Postfix(NMerchantRoom __instance)
    {
        if (!GodotObject.IsInstanceValid(__instance)) return;
        UiScaleService.ApplyNonCombatRoomCounterScale(__instance);
    }
}

// NEventRoom intentionally NOT counter-scaled.
// NAncientBgContainer (Neow background etc.) computes its own Position/Scale
// from its Size in OnWindowChange. Counter-scaling the room root from the
// canvas center pivot shifts those computed positions, making the background
// appear offset. Without counter-scale the background is slightly larger but
// correctly positioned. Merchant/RestSite work because their BgContainers use
// anchors_preset=8 (center-anchored), which is compatible with the canvas-center pivot.
[HarmonyPatch(typeof(NEventRoom), "_Ready")]
internal static class EventRoomReadyCounterScalePatch
{
    [HarmonyPostfix]
    private static void Postfix(NEventRoom __instance)
    {
        if (!GodotObject.IsInstanceValid(__instance)) return;
        UiScaleService.ApplyNonCombatRoomCounterScale(__instance);
    }
}
[HarmonyPatch(typeof(NRestSiteRoom), "_Ready")]
internal static class RestSiteRoomReadyCounterScalePatch
{
    [HarmonyPostfix]
    private static void Postfix(NRestSiteRoom __instance)
    {
        if (!GodotObject.IsInstanceValid(__instance)) return;
        UiScaleService.ApplyNonCombatRoomCounterScale(__instance);
    }
}

[HarmonyPatch(typeof(NTreasureRoom), "_Ready")]
internal static class TreasureRoomReadyCounterScalePatch
{
    [HarmonyPostfix]
    private static void Postfix(NTreasureRoom __instance)
    {
        if (!GodotObject.IsInstanceValid(__instance)) return;
        UiScaleService.ApplyNonCombatRoomCounterScale(__instance);
    }
}
