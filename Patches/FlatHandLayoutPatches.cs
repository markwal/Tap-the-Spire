using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes.Combat;
using TapTheSpire.Services;

namespace TapTheSpire.Patches;

[HarmonyPatch(typeof(NPlayerHand), "RefreshLayout")]
internal static class FlatHandLayoutPatch
{
    [HarmonyPostfix]
    private static void Postfix(NPlayerHand __instance)
    {
        FlatHandLayoutService.ApplyPostLayout(__instance);
    }
}
