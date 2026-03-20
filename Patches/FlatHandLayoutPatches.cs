using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes.Combat;
using TapASpire.Services;

namespace TapASpire.Patches;

[HarmonyPatch(typeof(NPlayerHand), "RefreshLayout")]
internal static class FlatHandLayoutPatch
{
    [HarmonyPostfix]
    private static void Postfix(NPlayerHand __instance)
    {
        FlatHandLayoutService.ApplyPostLayout(__instance);
    }
}
