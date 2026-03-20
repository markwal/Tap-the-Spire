using System;
using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using TapASpire.Config;
using TapASpire.Services;

namespace TapASpire;

[ModInitializer(nameof(Initialize))]
public static class Plugin
{
    public const string ModId = "TapASpire";
    private const string HarmonyId = "pascal.tapaspire";
    private static Harmony? _harmony;
    private static bool _initialized;

    public static void Initialize()
    {
        if (_initialized)
            return;
        _initialized = true;

        TapASpireConfig.Load();
        Log.Info("Tap a Spire initializing.");

        try
        {
            CombatTapService.EnsureInstalled();
            DoubleTapConfirmService.EnsureInstalled();

            _harmony = new Harmony(HarmonyId);
            _harmony.PatchAll(Assembly.GetExecutingAssembly());

            ModConfigBridge.InitializeDeferred();

            var patchCount = _harmony.GetPatchedMethods().Count();
            Log.Info($"Harmony patches active: {patchCount}");
        }
        catch (Exception ex)
        {
            Log.Error($"Failed to initialize: {ex}");
        }
    }
}
