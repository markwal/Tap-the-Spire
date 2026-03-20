using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using TapTheSpire.Services;

namespace TapTheSpire.Patches;

// Decompiled references: NCombatRoom.cs
//   _Ready sets SceneContainer.Scale/Position, then calls AdjustCreatureScaleForAspectRatio.
//   AdjustCreatureScaleForAspectRatio calls PositionPlayersAndPets and PositionEnemies.
//   PositionPlayersAndPets (public static) and PositionEnemies (private) set creature.Position.
//
// We hook all four to apply vertical offset after vanilla positioning.
// This is idempotent: each call just re-applies offset from cached original Y values.

// ── After all vanilla positioning is done ──
[HarmonyPatch(typeof(NCombatRoom), "AdjustCreatureScaleForAspectRatio")]
internal static class CreatureAdjustScaleOffsetPatch
{
    [HarmonyPostfix]
    private static void Postfix()
    {
        CombatCreatureOffsetService.ApplyOffsets();
    }
}

// ── After players/pets are repositioned ──
[HarmonyPatch(typeof(NCombatRoom), "PositionPlayersAndPets")]
internal static class PositionPlayersOffsetPatch
{
    [HarmonyPostfix]
    private static void Postfix()
    {
        CombatCreatureOffsetService.ApplyOffsets();
    }
}

// ── After enemies are repositioned ──
[HarmonyPatch(typeof(NCombatRoom), "PositionEnemies")]
internal static class PositionEnemiesOffsetPatch
{
    [HarmonyPostfix]
    private static void Postfix()
    {
        CombatCreatureOffsetService.ApplyOffsets();
    }
}

// ── Reset cache when combat room exits ──
[HarmonyPatch(typeof(NCombatRoom), "_ExitTree")]
internal static class CombatRoomExitCreatureOffsetPatch
{
    [HarmonyPostfix]
    private static void Postfix()
    {
        CombatCreatureOffsetService.ResetCache();
    }
}
