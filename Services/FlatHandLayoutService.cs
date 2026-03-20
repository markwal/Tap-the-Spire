using System.Collections.Generic;
using Godot;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.HoverTips;
using TapTheSpire.Config;

namespace TapTheSpire.Services;

/// <summary>
/// Harmony postfix on NPlayerHand.RefreshLayout.
/// When flat layout is enabled: overrides card positions to a flat row with zero angle.
/// Also applies CombatCardScale / CombatCardScaleActive regardless of flat layout mode.
/// </summary>
internal static class FlatHandLayoutService
{
    private const float FlatY = -50f;
    private static bool _loggedActivation;

    /// <summary>
    /// Trigger a full hand re-layout (calls vanilla RefreshLayout which fires our postfix).
    /// Safe to call any time — no-ops if hand doesn't exist.
    /// </summary>
    public static void TriggerRefresh()
    {
        try
        {
            var hand = NPlayerHand.Instance;
            if (hand != null && GodotObject.IsInstanceValid(hand))
            {
                hand.RefreshLayout();
                Log.Debug("TriggerRefresh: RefreshLayout called.");
            }
        }
        catch (System.Exception ex)
        {
            Log.Debug($"TriggerRefresh failed: {ex.Message}");
        }
    }

    /// <summary>
    /// Called after vanilla RefreshLayout. Handles:
    /// 1. Armed card visual state (raised position, scale, ZIndex)
    /// 2. Card scale overrides (CombatCardScale / CombatCardScaleActive)
    /// 3. Flat hand layout (zero-angle, edge-to-edge row)
    /// </summary>
    public static void ApplyPostLayout(NPlayerHand hand)
    {
        IReadOnlyList<NHandCardHolder> holders = hand.ActiveHolders;
        int count = holders.Count;
        if (count <= 0) return;

        var cfg = TapTheSpireConfig.Current;
        bool flatLayout = cfg.EnableFlatHandLayout;
        float cardScale = cfg.CombatCardScale;
        float activeScale = cfg.CombatCardScaleActive;
        bool hasScaleOverride = cardScale != 1.0f || activeScale != 1.0f;

        // Determine which card should be visually "raised"
        // Priority: Godot-focused > armed (tap-combat)
        int raisedIndex = -1;
        if (hand.FocusedHolder != null)
        {
            for (int i = 0; i < count; i++)
            {
                if (ReferenceEquals(holders[i], hand.FocusedHolder))
                { raisedIndex = i; break; }
            }
        }

        // If no Godot-focused card, check armed card from tap service
        NHandCardHolder? armedHolder = null;
        if (raisedIndex < 0 && cfg.EnableTapCombat)
        {
            armedHolder = CombatTapService.Instance?.ArmedHolder;
            if (armedHolder != null && GodotObject.IsInstanceValid(armedHolder))
            {
                for (int i = 0; i < count; i++)
                {
                    if (ReferenceEquals(holders[i], armedHolder))
                    { raisedIndex = i; break; }
                }
            }
        }

        bool needsWork = flatLayout || hasScaleOverride || raisedIndex >= 0;
        if (!needsWork) return;

        if (flatLayout && !_loggedActivation)
        {
            Log.Info("Flat hand layout active.");
            _loggedActivation = true;
        }

        Vector2 baseScale = HandPosHelper.GetScale(count);

        // ── Apply raised card visual state ──
        if (raisedIndex >= 0)
        {
            NHandCardHolder raised = holders[raisedIndex];
            float raisedScale = hasScaleOverride ? activeScale : 1.0f;
            raised.SetAngleInstantly(0f);
            raised.SetScaleInstantly(Vector2.One * raisedScale);
            raised.ZIndex = 1;

            float hitboxH = raised.Hitbox.Size.Y;
            float raisedY = -(hitboxH * raisedScale * 0.5f) + 2f;
            raised.Position = new Vector2(raised.Position.X, raisedY);
            raised.SetTargetPosition(new Vector2(raised.TargetPosition.X, raisedY));

            Log.Debug($"PostLayout: raised card [{raisedIndex}] scale={raisedScale:F2} Y={raisedY:F0}");
        }

        // ── Scale overrides for non-raised cards ──
        if (hasScaleOverride)
        {
            for (int i = 0; i < count; i++)
            {
                if (i == raisedIndex) continue;
                holders[i].SetTargetScale(baseScale * cardScale);
            }
        }

        // ── Ensure non-raised cards have ZIndex 0 ──
        for (int i = 0; i < count; i++)
        {
            if (i != raisedIndex)
                holders[i].ZIndex = 0;
        }

        if (!flatLayout)
            return;

        // ── Flat layout: evenly-spaced row, zero angle ──
        float cardVisualWidth = NCard.defaultSize.X;
        Vector2 effectiveNormalScale = hasScaleOverride ? baseScale * cardScale : baseScale;
        float normalWidth = cardVisualWidth * effectiveNormalScale.X;
        float raisedWidth = (raisedIndex >= 0)
            ? cardVisualWidth * (hasScaleOverride ? activeScale : 1.0f)
            : normalWidth;

        float totalWidth = 0f;
        for (int i = 0; i < count; i++)
            totalWidth += (i == raisedIndex) ? raisedWidth : normalWidth;

        float currentX = -totalWidth / 2f;
        for (int i = 0; i < count; i++)
        {
            NHandCardHolder holder = holders[i];
            float w = (i == raisedIndex) ? raisedWidth : normalWidth;
            float centerX = currentX + w / 2f;

            if (i == raisedIndex)
            {
                holder.SetTargetPosition(new Vector2(centerX, holder.Position.Y));
            }
            else
            {
                holder.SetTargetPosition(new Vector2(centerX, FlatY));
                holder.SetTargetAngle(0f);
            }

            currentX += w;
        }
    }
}
