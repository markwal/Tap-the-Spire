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
    /// <summary>
    /// Fallback FlatY (card center Y in CardHolderContainer local units) used when
    /// EnableHandBottomAlign is false or the viewport size cannot be determined.
    /// </summary>
    private const float FlatYFallback = -50f;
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

        // ── Compute dynamic card Y (bottom-align mode) ──
        // When EnableHandBottomAlign is true, the card CENTER is placed so that
        // the card's BOTTOM EDGE is exactly at the virtual canvas bottom edge.
        // This guarantees the full card face is always visible.
        //
        // The calculation converts the viewport bottom (in global canvas coords) to
        // CardHolderContainer's local coordinate system so it works regardless of
        // UIScale counter-scale, hand position, or screen resolution.
        float flatY = FlatYFallback;
        float screenBottomLocal = FlatYFallback; // fallback if we can't compute
        bool bottomAlignEnabled = cfg.EnableHandBottomAlign && cfg.EnableFlatHandLayout;
        if (bottomAlignEnabled)
        {
            var chc = hand.CardHolderContainer;
            var viewport = hand.GetViewport();
            float viewportH = viewport?.GetVisibleRect().Size.Y ?? 0f;
            if (chc != null && GodotObject.IsInstanceValid(chc) && viewportH > 0f)
            {
                // Convert the viewport bottom (global canvas Y) to chc local Y.
                // GetGlobalTransform().Origin.Y is the global Y of local Y=0.
                // GetGlobalTransform().Y.Y is the Y-scale factor (no rotation assumed).
                var gt = chc.GetGlobalTransform();
                float gtScaleY = gt.Y.Y;
                float gtOriginY = gt.Origin.Y;
                if (Mathf.Abs(gtScaleY) > 0.001f)
                {
                    screenBottomLocal = (viewportH - gtOriginY) / gtScaleY;
                    flatY = screenBottomLocal; // will be offset by halfCardH below
                }
            }
        }

        // Half-height of a normal (non-raised) card in CardHolderContainer local units.
        // NCard.defaultSize.Y = 422. baseScale × cardScale = effective scale of the holder.
        // Divided by 2 → distance from card center to card edge in local units.
        float normalHalfH;
        {
            Vector2 effectiveScaleTemp = hasScaleOverride ? baseScale * cardScale : baseScale;
            normalHalfH = NCard.defaultSize.Y * effectiveScaleTemp.Y / 2f;
        }
        if (bottomAlignEnabled)
            flatY = screenBottomLocal - normalHalfH; // card bottom exactly at screen edge

        // ── Apply raised card visual state ──
        if (raisedIndex >= 0)
        {
            NHandCardHolder raised = holders[raisedIndex];
            float raisedScale = hasScaleOverride ? activeScale : 1.0f;
            raised.SetAngleInstantly(0f);
            raised.SetScaleInstantly(Vector2.One * raisedScale);
            raised.ZIndex = 1;

            float hitboxH = raised.Hitbox.Size.Y;
            float raisedY;
            if (bottomAlignEnabled)
            {
                // Raised card: bottom also touches screen edge; taller card sticks up more
                // → visually distinct from normal cards without going below the screen.
                raisedY = screenBottomLocal - hitboxH * raisedScale * 0.5f;
            }
            else
            {
                raisedY = -(hitboxH * raisedScale * 0.5f) + 2f;
            }
            raised.Position = new Vector2(raised.Position.X, raisedY);
            raised.SetTargetPosition(new Vector2(raised.TargetPosition.X, raisedY));

            Log.Debug($"PostLayout: raised card [{raisedIndex}] scale={raisedScale:F2} Y={raisedY:F0} bottomAlign={bottomAlignEnabled}");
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

        // ── Auto-shrink: cap total hand width so end-turn button and side UI stay visible ──
        // HandSideMargin is in virtual screen pixels (total reserved on both sides).
        // Card positions are in CardHolderContainer local units, so we convert back
        // by dividing by the container's current counter-scale factor (1/UiScale when active).
        float shrinkFactor = 1.0f;
        {
            var chc = hand.CardHolderContainer;
            float margin = cfg.HandSideMargin;
            if (chc != null && GodotObject.IsInstanceValid(chc) && margin > 0f)
            {
                float viewportW = hand.GetViewport()?.GetVisibleRect().Size.X ?? 0f;
                if (viewportW > 0f)
                {
                    float cscale = chc.Scale.X > 0.001f ? chc.Scale.X : 1.0f;
                    float maxLocal = (viewportW - margin) / cscale;
                    if (totalWidth > maxLocal && maxLocal > 0f)
                    {
                        shrinkFactor = maxLocal / totalWidth;
                        normalWidth *= shrinkFactor;
                        raisedWidth *= shrinkFactor;
                        totalWidth = maxLocal;
                        Log.Debug($"[FlatHand] Auto-shrink: shrink={shrinkFactor:F3} maxLocal={maxLocal:F0} viewportW={viewportW:F0} cscale={cscale:F3}");
                    }
                }
            }
        }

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
                holder.SetTargetPosition(new Vector2(centerX, flatY));
                holder.SetTargetAngle(0f);
            }

            currentX += w;
        }

        // If auto-shrink was applied, update card scales and re-anchor Y positions.
        // Smaller cards change halfCardH, so we must recalculate flatY for bottom-align mode.
        if (shrinkFactor < 1.0f)
        {
            if (bottomAlignEnabled)
            {
                // Recalculate flatY with the shrunken card height.
                float shrunkHalfH = normalHalfH * shrinkFactor;
                float newFlatY = screenBottomLocal - shrunkHalfH;
                // Re-apply Y positions for non-raised cards.
                for (int i = 0; i < count; i++)
                {
                    if (i == raisedIndex) continue;
                    var hp = holders[i].TargetPosition;
                    holders[i].SetTargetPosition(new Vector2(hp.X, newFlatY));
                }
                // Re-apply raised card Y (shrunken scale, same bottom-edge).
                if (raisedIndex >= 0)
                {
                    float raisedScale2 = hasScaleOverride ? activeScale : 1.0f;
                    float raisedHalfH2 = holders[raisedIndex].Hitbox.Size.Y * raisedScale2 * shrinkFactor / 2f;
                    float raisedY2 = screenBottomLocal - raisedHalfH2;
                    holders[raisedIndex].Position = new Vector2(holders[raisedIndex].Position.X, raisedY2);
                    holders[raisedIndex].SetTargetPosition(new Vector2(holders[raisedIndex].TargetPosition.X, raisedY2));
                }
            }
            for (int i = 0; i < count; i++)
            {
                if (i == raisedIndex)
                    holders[i].SetScaleInstantly(Vector2.One * (hasScaleOverride ? activeScale : 1.0f) * shrinkFactor);
                else
                    holders[i].SetTargetScale(effectiveNormalScale * shrinkFactor);
            }
        }
    }
}
