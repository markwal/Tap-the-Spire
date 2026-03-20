using System;
using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using TapTheSpire.Config;
using TapTheSpire.Services;

namespace TapTheSpire;

[ModInitializer(nameof(Initialize))]
public static class Plugin
{
    public const string ModId = "TapTheSpire";
    private const string HarmonyId = "pascal.tapthespire";
    private static Harmony? _harmony;
    private static bool _initialized;

    public static void Initialize()
    {
        if (_initialized)
            return;
        _initialized = true;

        TapTheSpireConfig.Load();
        Log.Info("Tap the Spire initializing.");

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
