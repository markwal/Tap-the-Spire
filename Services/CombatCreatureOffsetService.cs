using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using TapTheSpire.Config;

namespace TapTheSpire.Services;

/// <summary>
/// Offsets individual combat creatures (players and enemies) vertically.
///
/// Positive offset moves creatures UP (smaller Y in Godot 2D), making room
/// for UI elements like the hand or safe area margin.
///
/// Approach: per-creature original-Y tracking (same as old mod's ApplyVerticalOffsets).
/// We record each NCreature's vanilla Y on first encounter and shift by -offset on each
/// call. This is idempotent and safe to call from multiple postfixes.
///
/// Does NOT touch SceneContainer or BgContainer — background and VFX are unaffected.
///
/// Decompiled references:
///   NCombatRoom.CreatureNodes — public IEnumerable<NCreature>
///   NCombatRoom.PositionPlayersAndPets — public static, sets creature.Position
///   NCombatRoom.PositionEnemies — private, sets creature.Position
///   NCombatRoom.AdjustCreatureScaleForAspectRatio — private, calls both above
/// </summary>
internal static class CombatCreatureOffsetService
{
    // Tracks vanilla Y position for each creature (keyed by InstanceId).
    // Populated on first encounter; cleared on _ExitTree / main menu.
    private static readonly Dictionary<ulong, float> _creatureOriginalY = new();

    /// <summary>
    /// Apply vertical offset to all live creatures in the current combat room.
    /// Safe to call repeatedly — idempotent for the same offset value.
    /// Called from postfixes on _Ready, PositionPlayersAndPets, PositionEnemies,
    /// and AdjustCreatureScaleForAspectRatio.
    /// </summary>
    public static void ApplyOffsets()
    {
        var offset = TapTheSpireConfig.Current.CombatCreatureOffset;
        var combatRoom = NCombatRoom.Instance;
        if (combatRoom == null) return;

        var count = 0;
        foreach (var creature in combatRoom.CreatureNodes)
        {
            if (!GodotObject.IsInstanceValid(creature)) continue;

            var id = creature.GetInstanceId();

            // Capture vanilla Y on first encounter (before we move it).
            if (!_creatureOriginalY.ContainsKey(id))
                _creatureOriginalY[id] = creature.Position.Y;

            // Positive offset = move UP = negative Y delta in Godot 2D.
            var targetY = _creatureOriginalY[id] - offset;
            if (Math.Abs(creature.Position.Y - targetY) > 0.5f)
                creature.Position = new Vector2(creature.Position.X, targetY);

            count++;
        }

        Log.Debug($"[CreatureOffset] Applied offset={offset:F0} to {count} creatures.");
    }

    /// <summary>
    /// Clear the cached original Y values (call on combat end / main menu).
    /// Next ApplyOffsets() call will re-capture from whatever vanilla positions are set.
    /// </summary>
    public static void ResetCache()
    {
        _creatureOriginalY.Clear();
        Log.Debug("[CreatureOffset] Cache cleared.");
    }

    /// <summary>
    /// Called from ModConfigBridge slider — immediately re-applies with the new offset.
    /// The stored originals are still valid (vanilla Y), so we just reapply.
    /// </summary>
    public static void RefreshNow()
    {
        ApplyOffsets();
    }

    /// <summary>
    /// Called when returning to the main menu. Clears cache so next combat starts fresh.
    /// </summary>
    public static void Reset()
    {
        ResetCache();
    }
}
