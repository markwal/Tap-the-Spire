using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TapTheSpire.Config;

internal sealed class TapTheSpireConfig
{
    public static TapTheSpireConfig Current { get; private set; } = new();

    // --- Feature toggles ---
    public bool EnableTapCombat { get; set; } = true;
    public bool EnableDoubleTapConfirm { get; set; } = true;
    public bool EnableFlatHandLayout { get; set; } = true;
    public bool EnableArmedCardTint { get; set; } = true;

    // --- Scrolling ---
    public bool EnableMerchantScroll { get; set; } = true;

    // --- Scaling ---
    public bool EnableUiScaling { get; set; } = false;
    public float UiScale { get; set; } = 1.0f;
    public float CombatCardScale { get; set; } = 1.0f;
    public float CombatCardScaleActive { get; set; } = 1.0f;
    public float SafeAreaMargin { get; set; } = 0.0f;

    // --- Layout ---
    // Positive value shifts creatures/players UP (negative Y in Godot 2D).
    public float CombatCreatureOffset { get; set; } = 0.0f;

    // --- Debug ---
    public bool DebugLogging { get; set; }

    // --- Serialization ---
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        PropertyNameCaseInsensitive = true
    };

    public static string GetConfigPath()
    {
        var dir = Path.GetDirectoryName(typeof(TapTheSpireConfig).Assembly.Location) ?? ".";
        return Path.Combine(dir, "TapTheSpire.config.json");
    }

    public static void Load()
    {
        var path = GetConfigPath();
        try
        {
            if (File.Exists(path))
            {
                var json = File.ReadAllText(path);
                Current = JsonSerializer.Deserialize<TapTheSpireConfig>(json, JsonOptions) ?? new TapTheSpireConfig();
            }
            else
            {
                Current = new TapTheSpireConfig();
                SaveCurrent();
            }
        }
        catch
        {
            Current = new TapTheSpireConfig();
        }
    }

    public static void SaveCurrent()
    {
        try
        {
            var path = GetConfigPath();
            var json = JsonSerializer.Serialize(Current, JsonOptions);
            File.WriteAllText(path, json);
        }
        catch
        {
            // Best-effort save; don't crash the mod.
        }
    }
}
