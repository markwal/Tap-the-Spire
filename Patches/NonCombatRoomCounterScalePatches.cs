using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;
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

// NEventRoom uses the same room-root counter-scale as other non-combat rooms.
// Ancient background compensation is handled separately via NAncientBgContainer
// so only ancient event rooms are affected.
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

[HarmonyPatch(typeof(NAncientBgContainer), "OnWindowChange")]
internal static class AncientBackgroundOnWindowChangeCompensationPatch
{
    [HarmonyPostfix]
    private static void Postfix(NAncientBgContainer __instance)
    {
        if (!GodotObject.IsInstanceValid(__instance)) return;
        UiScaleService.ApplyAncientBackgroundPositionCompensation(__instance, captureVanilla: true);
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

// ── Merchant SlotsContainer (carpet) scaling ──
// The MerchantRoom root is counter-scaled by 1/uiScale. Scaling SlotsContainer
// by uiScale cancels the inherited counter-scale, making the carpet appear larger.
//
// Hidden-state invariant:
//   Vanilla hides the carpet at Position.Y=-1000, relying on Size.Y≈978 so the
//   visual bottom is -22 (just off-screen). With Scale=s the visual bottom becomes
//   -1000 + Size.Y*s e.g. -1000+1467=467 at s=1.5 — visible. We therefore move
//   the hidden position to -(Size.Y*s)-10 so visual bottom ≈ -10 (hidden).
//
// Lifecycle:
//   _Ready:  apply scale + hidden-Y compensation (deferred for layout pass)
//   Open():  PREFIX ensures hidden-Y before .FromCurrent() tween starts
//   Close(): POSTFIX overrides close tween target from -1000 to hidden-Y so the
//            carpet slides fully off-screen. Our tween is created AFTER the game's
//            parallel tween, so it wins the position property each frame.
//
// Decompiled references:
//   NMerchantInventory._Ready   → _slotsContainer.Position.Y = -1000f
//   NMerchantInventory.Open()   → DoOpenAnimation: TweenProperty position:y → 80f 0.7s .FromCurrent()
//   NMerchantInventory.Close()  → TweenProperty position:y → -1000f 0.5s EaseOut Cubic .FromCurrent()

[HarmonyPatch(typeof(NMerchantInventory), "_Ready")]
internal static class MerchantInventoryReadyScalePatch
{
    [HarmonyPostfix]
    private static void Postfix(NMerchantInventory __instance)
    {
        if (!GodotObject.IsInstanceValid(__instance)) return;
        var slotsContainer = __instance.GetNodeOrNull<Control>("%SlotsContainer");
        if (slotsContainer == null || !GodotObject.IsInstanceValid(slotsContainer)) return;
        UiScaleService.ApplyMerchantSlotsContainerScale(slotsContainer);
    }
}

// Ensure hidden-Y is set before the open tween starts (.FromCurrent() reads it).
[HarmonyPatch(typeof(NMerchantInventory), "Open")]
internal static class MerchantInventoryOpenScalePreparePatch
{
    [HarmonyPrefix]
    private static void Prefix(NMerchantInventory __instance)
    {
        if (!GodotObject.IsInstanceValid(__instance)) return;
        if (!TapTheSpire.Config.TapTheSpireConfig.Current.EnableUiScaling) return;
        var scale = Math.Clamp(TapTheSpire.Config.TapTheSpireConfig.Current.UiScale, 0.5f, 1.5f);
        if (Math.Abs(scale - 1.0f) < 0.01f) return;
        var slotsContainer = __instance.GetNodeOrNull<Control>("%SlotsContainer");
        if (slotsContainer == null || !GodotObject.IsInstanceValid(slotsContainer)) return;
        if (slotsContainer.Size.Y > 0)
        {
            var hiddenY = -(slotsContainer.Size.Y * scale) - 10f;
            slotsContainer.Position = new Vector2(slotsContainer.Position.X, hiddenY);
        }
    }
}

// Override close tween to slide carpet fully off-screen instead of to -1000.
[HarmonyPatch(typeof(NMerchantInventory), "Close")]
internal static class MerchantInventoryCloseScalePatch
{
    [HarmonyPostfix]
    private static void Postfix(NMerchantInventory __instance)
    {
        if (!GodotObject.IsInstanceValid(__instance)) return;
        if (!TapTheSpire.Config.TapTheSpireConfig.Current.EnableUiScaling) return;
        var scale = Math.Clamp(TapTheSpire.Config.TapTheSpireConfig.Current.UiScale, 0.5f, 1.5f);
        if (Math.Abs(scale - 1.0f) < 0.01f) return;
        var slotsContainer = __instance.GetNodeOrNull<Control>("%SlotsContainer");
        if (slotsContainer == null || !GodotObject.IsInstanceValid(slotsContainer)) return;
        var hiddenY = -(slotsContainer.Size.Y * scale) - 10f;
        // Match game's Close duration/ease. Our tween is created after game's
        // parallel tween so it overwrites position:y each frame.
        __instance.CreateTween()
            .TweenProperty(slotsContainer, "position:y", (Variant)hiddenY, 0.5)
            .SetEase(Tween.EaseType.Out)
            .SetTrans(Tween.TransitionType.Cubic)
            .FromCurrent();
        Log.Debug($"[UiScale] Merchant Close: override tween → hiddenY={hiddenY:F0}");
    }
}
