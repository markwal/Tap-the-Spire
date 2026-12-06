using System.Collections.Generic;
using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using TapTheSpire.Config;
using TapTheSpire.Services;

namespace TapTheSpire.Patches;

// ── Intercept card press: two-tap instead of drag ──

[HarmonyPatch(typeof(NPlayerHand), "OnHolderPressed")]
internal static class CombatTapPlayerHandOnHolderPressedPatch
{
    [HarmonyPrefix]
    private static bool Prefix(NPlayerHand __instance, NCardHolder holder)
    {
        if (!TapTheSpireConfig.Current.EnableTapCombat)
            return true;

        // Only intercept in Play mode
        if (__instance.CurrentMode != NPlayerHand.Mode.Play)
            return true;

        // If game already has an active card play, let game handle it
        if (__instance.InCardPlay)
            return true;

        if (holder is not NHandCardHolder handHolder)
            return true;

        var service = CombatTapService.Instance;
        if (service == null)
            return true;

        // HandleCardTap returns false to block vanilla, true to allow
        return service.HandleCardTap(__instance, handHolder);
    }
}

// ── Combat lifecycle: reset tap state ──

[HarmonyPatch]
internal static class CombatTapCombatManagerLifecycleResetPatches
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        var reset = AccessTools.Method(typeof(CombatManager), "Reset");
        if (reset != null) yield return reset;

        var endCombat = AccessTools.Method(typeof(CombatManager), "EndCombatInternal");
        if (endCombat != null) yield return endCombat;

        var setUp = AccessTools.Method(typeof(CombatManager), "SetUpCombat");
        if (setUp != null) yield return setUp;
    }

    [HarmonyPostfix]
    private static void Postfix()
    {
        CombatTapService.Instance?.Reset();
    }
}

// ── Global input: tap-away deselect ──

[HarmonyPatch(typeof(NCombatUi), "_Input")]
internal static class CombatTapCombatUiInputPatch
{
    [HarmonyPostfix]
    private static void Postfix(InputEvent inputEvent)
    {
        if (!TapTheSpireConfig.Current.EnableTapCombat)
            return;

        CombatTapService.Instance?.HandleInputEvent(inputEvent);
    }
}

// The card can leave the hand on press, exposing End Turn before release.
// Suppress both pointer handlers so a card tap cannot start a hold or end the turn.
[HarmonyPatch]
internal static class CombatTapEndTurnPointerPatch
{
    private static IEnumerable<MethodBase> TargetMethods()
    {
        yield return AccessTools.Method(typeof(NClickableControl), "HandleMousePress");
        yield return AccessTools.Method(typeof(NClickableControl), "HandleMouseRelease");
    }

    [HarmonyPrefix]
    private static bool Prefix(NClickableControl __instance, InputEvent inputEvent)
    {
        return !(__instance is NEndTurnButton &&
            inputEvent is InputEventMouseButton { ButtonIndex: MouseButton.Left } &&
            TapTheSpireConfig.Current.EnableTapCombat &&
            !TapTheSpireConfig.Current.EnableTapCombatSwipeTargeting &&
            CombatTapService.Instance?.MousePressStartedOnCard == true);
    }
}

// ── Swipe-targeted card play: skip vanilla center snap before selector ──

[HarmonyPatch(typeof(NCardPlay), "CenterCard")]
internal static class CombatTapCardPlayCenterCardPatch
{
    [HarmonyPrefix]
    private static bool Prefix(NCardPlay __instance)
    {
        if (!TapTheSpireConfig.Current.EnableTapCombat || !TapTheSpireConfig.Current.EnableTapCombatSwipeTargeting)
            return true;

        var service = CombatTapService.Instance;
        if (service == null)
            return true;

        if (!service.ConsumeVanillaCenterSuppression(__instance.Holder?.CardModel))
            return true;

        Log.Debug("[CombatTap] Suppressed vanilla CenterCard during swipe-target targeting.");
        return false;
    }
}

// ── Combat UI deactivate: reset state ──

[HarmonyPatch(typeof(NCombatUi), "Deactivate")]
internal static class CombatTapCombatUiDeactivatePatch
{
    [HarmonyPostfix]
    private static void Postfix()
    {
        CombatTapService.Instance?.Reset();
    }
}

// ArmedCardBlockUnfocusPatch removed: armed card visual state
// is now maintained by FlatHandLayoutService.ApplyPostLayout postfix
// after every RefreshLayout. This allows OnUnfocus to run normally
// so hover tips get cleared properly.
