using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes.Screens.Settings;
using TapTheSpire.Services;

namespace TapTheSpire.Patches;

// Pause-menu-only scrollbar placement fix.
// Hook point from decompiled vanilla: NSettingsScreen.OnSubmenuOpened.
// The service additionally verifies that the active capstone screen is PauseMenu.

[HarmonyPatch(typeof(NSettingsScreen), nameof(NSettingsScreen.OnSubmenuOpened))]
internal static class PauseMenuScrollbarSettingsScreenOpenedPatch
{
    [HarmonyPostfix]
    private static void Postfix(NSettingsScreen __instance)
    {
        PauseMenuScrollbarService.ApplyPauseMenuScrollbarLayout(__instance);
    }
}
