using System;
using System.Collections.Generic;
using System.Reflection;
using Godot;
using TapTheSpire.Services;

namespace TapTheSpire.Config;

internal static class ModConfigBridge
{
    private const string ModId = "TapTheSpire";
    private const string ModDisplayName = "Tap the Spire";

    private static bool _registered;
    private static bool _retryScheduled;
    private static Type? _apiType;
    private static Type? _entryType;
    private static Type? _configType;

    private static bool IsAvailable
    {
        get
        {
            if (_apiType != null && _entryType != null && _configType != null)
                return true;
            DetectTypes();
            return _apiType != null && _entryType != null && _configType != null;
        }
    }

    public static void InitializeDeferred()
    {
        if (_retryScheduled || _registered)
            return;

        var tree = Engine.GetMainLoop() as SceneTree;
        if (tree == null)
        {
            Register();
            return;
        }

        _retryScheduled = true;
        var attempts = 0;

        void WaitOneFrame()
        {
            tree.ProcessFrame -= WaitOneFrame;
            tree.ProcessFrame += TryRegister;
        }

        void TryRegister()
        {
            tree.ProcessFrame -= TryRegister;
            attempts++;

            if (Register())
            {
                _retryScheduled = false;
                return;
            }

            if (attempts >= 300)
            {
                _retryScheduled = false;
                Log.Debug("ModConfig not found within retry window.");
                return;
            }

            tree.ProcessFrame += TryRegister;
        }

        tree.ProcessFrame += WaitOneFrame;
    }

    private static bool Register()
    {
        if (_registered)
            return true;
        if (!IsAvailable)
            return false;

        try
        {
            var entries = new List<object>
            {
                MakeHeader("header_combat", "Combat"),
                MakeToggle(
                    "enable_tap_combat",
                    "Tap Combat Tweaks",
                    TapTheSpireConfig.Current.EnableTapCombat,
                    value => TapTheSpireConfig.Current.EnableTapCombat = value),
                MakeToggle(
                    "enable_tap_combat_swipe_targeting",
                    "Swipe Up Targeting Arrow",
                    TapTheSpireConfig.Current.EnableTapCombatSwipeTargeting,
                    value => TapTheSpireConfig.Current.EnableTapCombatSwipeTargeting = value),
                MakeToggle(
                    "enable_flat_hand_layout",
                    "Flat Hand Layout",
                    TapTheSpireConfig.Current.EnableFlatHandLayout,
                    value => { TapTheSpireConfig.Current.EnableFlatHandLayout = value; FlatHandLayoutService.TriggerRefresh(); }),
                MakeToggle(
                    "enable_hand_bottom_align",
                    "Cards Anchored to Screen Bottom",
                    TapTheSpireConfig.Current.EnableHandBottomAlign,
                    value => { TapTheSpireConfig.Current.EnableHandBottomAlign = value; FlatHandLayoutService.TriggerRefresh(); }),
                MakeToggle(
                    "enable_armed_card_tint",
                    "Armed Card Yellow Tint",
                    TapTheSpireConfig.Current.EnableArmedCardTint,
                    value => TapTheSpireConfig.Current.EnableArmedCardTint = value),
                MakeSlider("combat_card_scale", "Card Size (Hand)",
                    TapTheSpireConfig.Current.CombatCardScale, 0.5f, 1.5f, 0.05f, "F2",
                    v => { TapTheSpireConfig.Current.CombatCardScale = v; FlatHandLayoutService.TriggerRefresh(); }),
                MakeSlider("combat_card_scale_active", "Card Size (Active)",
                    TapTheSpireConfig.Current.CombatCardScaleActive, 0.5f, 1.5f, 0.05f, "F2",
                    v => { TapTheSpireConfig.Current.CombatCardScaleActive = v; FlatHandLayoutService.TriggerRefresh(); }),
                MakeSlider("hand_side_margin", "Hand Side Margin",
                    TapTheSpireConfig.Current.HandSideMargin, 0.0f, 400.0f, 10.0f, "F0",
                    v => { TapTheSpireConfig.Current.HandSideMargin = v; FlatHandLayoutService.TriggerRefresh(); }),

                MakeSeparator("sep_scroll"),
                MakeHeader("header_scroll", "Shop"),
                MakeToggle(
                    "enable_merchant_scroll",
                    "Scroll Merchant Carpet",
                    TapTheSpireConfig.Current.EnableMerchantScroll,
                    value => TapTheSpireConfig.Current.EnableMerchantScroll = value),

                MakeSeparator("sep_1"),
                MakeHeader("header_layout", "Layout"),
                MakeToggle(
                    "enable_ui_scaling",
                    "UI Scaling",
                    TapTheSpireConfig.Current.EnableUiScaling,
                    value => { TapTheSpireConfig.Current.EnableUiScaling = value; UiScaleService.RefreshNow(); }),
                MakeSlider("ui_scale", "UI Scale",
                    TapTheSpireConfig.Current.UiScale, 0.5f, 1.5f, 0.05f, "F2",
                    v => { TapTheSpireConfig.Current.UiScale = v; UiScaleService.RefreshNow(); }),
                MakeSlider("safe_area_margin", "Safe Area Margin",
                    TapTheSpireConfig.Current.SafeAreaMargin, 0.0f, 120.0f, 2.0f, "F0",
                    v => { TapTheSpireConfig.Current.SafeAreaMargin = v; SafeAreaService.ApplyAll(); }),
                MakeSlider("combat_creature_offset", "Creature Vertical Offset",
                    TapTheSpireConfig.Current.CombatCreatureOffset, 0.0f, 300.0f, 5.0f, "F0",
                    v => { TapTheSpireConfig.Current.CombatCreatureOffset = v; CombatCreatureOffsetService.RefreshNow(); }),

                MakeSeparator("sep_2"),
                MakeHeader("header_confirm", "Confirm Actions"),
                MakeToggle(
                    "enable_double_tap_confirm",
                    "Double Tap Confirm",
                    TapTheSpireConfig.Current.EnableDoubleTapConfirm,
                    value => TapTheSpireConfig.Current.EnableDoubleTapConfirm = value),

                MakeSeparator("sep_debug"),
                MakeHeader("header_debug", "Debug"),
                MakeToggle(
                    "debug_logging",
                    "Debug Logging",
                    TapTheSpireConfig.Current.DebugLogging,
                    value => TapTheSpireConfig.Current.DebugLogging = value)
            };

            var typedArray = BuildTypedArray(entries);
            InvokeRegister(typedArray);
            _registered = true;

            ApplyPersistedValues();
            Log.Info("ModConfig registered successfully.");
            return true;
        }
        catch (Exception ex)
        {
            Log.Error($"ModConfig registration failed: {ex}");
            return false;
        }
    }

    // --- Persisted value restore ---

    private static void ApplyPersistedValues()
    {
        Apply("enable_tap_combat", TapTheSpireConfig.Current.EnableTapCombat,
            v => TapTheSpireConfig.Current.EnableTapCombat = v);
        Apply("enable_tap_combat_swipe_targeting", TapTheSpireConfig.Current.EnableTapCombatSwipeTargeting,
            v => TapTheSpireConfig.Current.EnableTapCombatSwipeTargeting = v);
        Apply("enable_flat_hand_layout", TapTheSpireConfig.Current.EnableFlatHandLayout,
            v => TapTheSpireConfig.Current.EnableFlatHandLayout = v);
        Apply("enable_hand_bottom_align", TapTheSpireConfig.Current.EnableHandBottomAlign,
            v => TapTheSpireConfig.Current.EnableHandBottomAlign = v);
        Apply("enable_armed_card_tint", TapTheSpireConfig.Current.EnableArmedCardTint,
            v => TapTheSpireConfig.Current.EnableArmedCardTint = v);
        Apply("combat_card_scale", TapTheSpireConfig.Current.CombatCardScale,
            v => TapTheSpireConfig.Current.CombatCardScale = v);
        Apply("combat_card_scale_active", TapTheSpireConfig.Current.CombatCardScaleActive,
            v => TapTheSpireConfig.Current.CombatCardScaleActive = v);
        Apply("enable_ui_scaling", TapTheSpireConfig.Current.EnableUiScaling,
            v => TapTheSpireConfig.Current.EnableUiScaling = v);
        Apply("ui_scale", TapTheSpireConfig.Current.UiScale,
            v => TapTheSpireConfig.Current.UiScale = v);
        Apply("safe_area_margin", TapTheSpireConfig.Current.SafeAreaMargin,
            v => TapTheSpireConfig.Current.SafeAreaMargin = v);
        Apply("combat_creature_offset", TapTheSpireConfig.Current.CombatCreatureOffset,
            v => TapTheSpireConfig.Current.CombatCreatureOffset = v);
        Apply("hand_side_margin", TapTheSpireConfig.Current.HandSideMargin,
            v => TapTheSpireConfig.Current.HandSideMargin = v);
        Apply("enable_merchant_scroll", TapTheSpireConfig.Current.EnableMerchantScroll,
            v => TapTheSpireConfig.Current.EnableMerchantScroll = v);
        Apply("enable_double_tap_confirm", TapTheSpireConfig.Current.EnableDoubleTapConfirm,
            v => TapTheSpireConfig.Current.EnableDoubleTapConfirm = v);
        Apply("debug_logging", TapTheSpireConfig.Current.DebugLogging,
            v => TapTheSpireConfig.Current.DebugLogging = v);
        TapTheSpireConfig.SaveCurrent();
    }

    private static void Apply<T>(string key, T fallback, Action<T> setter)
    {
        try { setter(GetValue(key, fallback)); }
        catch { /* best-effort */ }
    }

    private static T GetValue<T>(string key, T fallback)
    {
        if (_apiType == null) return fallback;
        try
        {
            var method = _apiType.GetMethod("GetValue")?.MakeGenericMethod(typeof(T));
            var result = method?.Invoke(null, new object[] { ModId, key });
            return result is T typed ? typed : fallback;
        }
        catch { return fallback; }
    }

    // --- Type discovery ---

    private static void DetectTypes()
    {
        var asm = FindModConfigAssembly();
        if (asm != null)
        {
            _apiType = asm.GetType("ModConfig.ModConfigApi", false, false);
            _entryType = asm.GetType("ModConfig.ConfigEntry", false, false);
            _configType = asm.GetType("ModConfig.ConfigType", false, false);
        }
        else
        {
            _apiType = Type.GetType("ModConfig.ModConfigApi, ModConfig", false);
            _entryType = Type.GetType("ModConfig.ConfigEntry, ModConfig", false);
            _configType = Type.GetType("ModConfig.ConfigType, ModConfig", false);
        }
    }

    private static Assembly? FindModConfigAssembly()
    {
        foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            try
            {
                if (string.Equals(asm.GetName().Name, "ModConfig", StringComparison.OrdinalIgnoreCase))
                    return asm;
            }
            catch { }
        }
        return null;
    }

    // --- Entry builders ---

    private static object MakeHeader(string key, string label) =>
        MakeEntry(key, label, "Header");

    private static object MakeSeparator(string key) =>
        MakeEntry(key, string.Empty, "Separator");

    private static object MakeToggle(string key, string label, bool defaultValue, Action<bool> onChanged) =>
        MakeEntry(key, label, "Toggle", defaultValue: defaultValue, onChanged: value =>
        {
            onChanged(Convert.ToBoolean(value));
            TapTheSpireConfig.SaveCurrent();
        });

    private static object MakeSlider(string key, string label, float defaultValue,
        float min, float max, float step, string format, Action<float> onChanged) =>
        MakeEntry(key, label, "Slider", defaultValue: defaultValue, min: min, max: max,
            step: step, format: format, onChanged: value =>
        {
            onChanged(Convert.ToSingle(value));
            TapTheSpireConfig.SaveCurrent();
        });

    private static object MakeEntry(
        string key, string label, string typeName,
        object? defaultValue = null,
        float min = 0f, float max = 100f, float step = 1f, string format = "F0",
        Action<object>? onChanged = null)
    {
        var entry = Activator.CreateInstance(_entryType!)
            ?? throw new InvalidOperationException("Failed to create ConfigEntry.");

        SetProp(entry, "Key", key);
        SetProp(entry, "Label", label);
        SetProp(entry, "Type", Enum.Parse(_configType!, typeName));

        if (defaultValue != null) SetProp(entry, "DefaultValue", defaultValue);
        SetProp(entry, "Min", min);
        SetProp(entry, "Max", max);
        SetProp(entry, "Step", step);
        SetProp(entry, "Format", format);
        if (onChanged != null) SetProp(entry, "OnChanged", onChanged);

        return entry;
    }

    // --- Reflection helpers ---

    private static Array BuildTypedArray(IReadOnlyList<object> entries)
    {
        var arr = Array.CreateInstance(_entryType!, entries.Count);
        for (var i = 0; i < entries.Count; i++)
            arr.SetValue(entries[i], i);
        return arr;
    }

    private static void InvokeRegister(Array entries)
    {
        var method = _apiType!.GetMethod("Register", new[] { typeof(string), typeof(string), entries.GetType() })
            ?? throw new MissingMethodException("ModConfigApi.Register not found.");
        method.Invoke(null, new object[] { ModId, ModDisplayName, entries });
    }

    private static void SetProp(object obj, string name, object value) =>
        obj.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
           ?.SetValue(obj, value);
}
