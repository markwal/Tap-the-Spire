using System.Collections.Generic;
using Godot;
using HarmonyLib;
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
    private static NPlayerHand? _lastLayoutHand;
    private static NHandCardHolder? _lastLayoutFocusedHolder;
    private static int _lastLayoutCount = -1;
    private static readonly AccessTools.FieldRef<NHandCardHolder, Vector2>? TargetScaleRef =
        AccessTools.FieldRefAccess<NHandCardHolder, Vector2>("_targetScale");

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
        if (count <= 0)
        {
            RememberLayoutState(hand, count);
            return;
        }

        var cfg = TapTheSpireConfig.Current;
        bool flatLayout = cfg.EnableFlatHandLayout;
        float cardScale = cfg.CombatCardScale;
        float activeScale = cfg.CombatCardScaleActive;
        bool hasScaleOverride = cardScale != 1.0f || activeScale != 1.0f;
        bool enforceScaleTargets = flatLayout || hasScaleOverride;
        bool hoverFocusTransition = flatLayout && IsHoverFocusTransition(hand, count);

        // Determine which card should be visually "raised"
        // In tap-combat, armed card must stay pinned while moving over other cards.
        int raisedIndex = -1;
        NHandCardHolder? armedHolder = null;
        if (cfg.EnableTapCombat && !cfg.EnableTapCombatSwipeTargeting)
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

        // Fallback to Godot-focused holder when no armed card is active.
        if (raisedIndex < 0 && hand.FocusedHolder != null)
        {
            for (int i = 0; i < count; i++)
            {
                if (ReferenceEquals(holders[i], hand.FocusedHolder))
                { raisedIndex = i; break; }
            }
        }

        bool needsWork = flatLayout || hasScaleOverride || raisedIndex >= 0;
        if (!needsWork)
        {
            RememberLayoutState(hand, count);
            return;
        }

        if (flatLayout && !_loggedActivation)
        {
            Log.Info("Flat hand layout active.");
            _loggedActivation = true;
        }

        Vector2 baseScale = HandPosHelper.GetScale(count);
        Vector2 effectiveNormalScaleBase = baseScale * cardScale;
        Vector2 effectiveRaisedScaleBase = baseScale * activeScale;
        bool hasArmedLock = flatLayout && raisedIndex >= 0 && armedHolder != null && GodotObject.IsInstanceValid(armedHolder);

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
            Vector2 effectiveScaleTemp = flatLayout ? effectiveNormalScaleBase : (hasScaleOverride ? effectiveNormalScaleBase : baseScale);
            normalHalfH = NCard.defaultSize.Y * effectiveScaleTemp.Y / 2f;
        }
        if (bottomAlignEnabled)
            flatY = screenBottomLocal - normalHalfH; // card bottom exactly at screen edge

        // ── Apply raised card visual state ──
        float raisedCardY = flatY;
        if (raisedIndex >= 0)
        {
            NHandCardHolder raised = holders[raisedIndex];
            float raisedScale = (flatLayout || hasScaleOverride) ? activeScale : 1.0f;
            Vector2 raisedEffectiveScale = (flatLayout || hasScaleOverride) ? effectiveRaisedScaleBase : Vector2.One;
            SetAngleInstantlyIfChanged(raised, 0f);
            SetScaleInstantlyIfChanged(raised, raisedEffectiveScale);
            SetTargetAngleIfChanged(raised, 0f);
            SetTargetScaleIfChanged(raised, raisedEffectiveScale);
            raised.ZIndex = 1;

            float hitboxH = raised.Hitbox.Size.Y;
            float raisedY;
            if (bottomAlignEnabled)
            {
                // Raised card: bottom also touches screen edge; taller card sticks up more
                // → visually distinct from normal cards without going below the screen.
                raisedY = screenBottomLocal - hitboxH * raisedEffectiveScale.Y * 0.5f;
            }
            else
            {
                raisedY = -(hitboxH * raisedEffectiveScale.Y * 0.5f) + 2f;
            }
            SetPositionInstantlyIfChanged(raised, new Vector2(raised.Position.X, raisedY));
            SetTargetPositionIfChanged(raised, new Vector2(raised.TargetPosition.X, raisedY));
            raisedCardY = raisedY;

            Log.Debug($"PostLayout: raised card [{raisedIndex}] scale={raisedScale:F2} Y={raisedY:F0} bottomAlign={bottomAlignEnabled}");
        }

        // ── Scale overrides for non-raised cards ──
        if (enforceScaleTargets)
        {
            for (int i = 0; i < count; i++)
            {
                if (i == raisedIndex) continue;
                SetTargetScaleIfChanged(holders[i], effectiveNormalScaleBase);
            }
        }

        // ── Ensure non-raised cards have ZIndex 0 ──
        for (int i = 0; i < count; i++)
        {
            if (i != raisedIndex)
                holders[i].ZIndex = 0;
        }

        if (!flatLayout)
        {
            RememberLayoutState(hand, count);
            return;
        }

        // ── Flat layout: evenly-spaced row, zero angle ──
        float cardVisualWidth = NCard.defaultSize.X;
        Vector2 effectiveNormalScale = effectiveNormalScaleBase;
        float normalWidth = cardVisualWidth * effectiveNormalScale.X;

        // Keep horizontal slots stable while hovering:
        // slot width MUST stay at normal card width; otherwise hovering one card would
        // create visible extra gaps between all cards.
        float slotWidth = normalWidth;
        float totalWidth = slotWidth * count;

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
                        slotWidth *= shrinkFactor;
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
            float centerX = currentX + slotWidth / 2f;
            float targetY;

            if (i == raisedIndex)
            {
                targetY = raisedCardY;
                SetTargetPositionIfChanged(holder, new Vector2(centerX, targetY));
                SetTargetAngleIfChanged(holder, 0f);
            }
            else
            {
                targetY = flatY;
                SetTargetPositionIfChanged(holder, new Vector2(centerX, targetY));
                SetTargetAngleIfChanged(holder, 0f);
            }

            currentX += slotWidth;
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
                    var newPos = new Vector2(hp.X, newFlatY);
                    SetTargetPositionIfChanged(holders[i], newPos);
                }
                // Re-apply raised card Y (shrunken scale, same bottom-edge).
                if (raisedIndex >= 0)
                {
                    float raisedScaleY2 = effectiveRaisedScaleBase.Y * shrinkFactor;
                    float raisedHalfH2 = holders[raisedIndex].Hitbox.Size.Y * raisedScaleY2 / 2f;
                    float raisedY2 = screenBottomLocal - raisedHalfH2;
                    SetPositionInstantlyIfChanged(holders[raisedIndex], new Vector2(holders[raisedIndex].Position.X, raisedY2));
                    SetTargetPositionIfChanged(holders[raisedIndex], new Vector2(holders[raisedIndex].TargetPosition.X, raisedY2));
                    raisedCardY = raisedY2;
                }
            }
            for (int i = 0; i < count; i++)
            {
                if (i == raisedIndex)
                {
                    var raisedScale3 = enforceScaleTargets
                        ? effectiveRaisedScaleBase * shrinkFactor
                        : Vector2.One * shrinkFactor;
                    SetScaleInstantlyIfChanged(holders[i], raisedScale3);
                    SetTargetScaleIfChanged(holders[i], raisedScale3);
                    SetTargetAngleIfChanged(holders[i], 0f);
                }
                else
                    SetTargetScaleIfChanged(holders[i], effectiveNormalScale * shrinkFactor);
            }
        }

        // While a card is armed in flat layout, keep the rest of the hand visually locked
        // so vanilla focus-refresh cannot briefly reapply curved/rotated states.
        if (hasArmedLock)
        {
            Vector2 lockedNormalScale = effectiveNormalScale * shrinkFactor;
            for (int i = 0; i < count; i++)
            {
                if (i == raisedIndex)
                    continue;

                NHandCardHolder holder = holders[i];
                SetPositionInstantlyIfChanged(holder, holder.TargetPosition);
                SetScaleInstantlyIfChanged(holder, lockedNormalScale);
                SetAngleInstantlyIfChanged(holder, 0f);
            }
        }

        // Hover-only focus transitions can cause a tiny visible "twitch":
        // vanilla RefreshLayout briefly starts curved/shifted animations before this postfix
        // reapplies flat targets. During pure hover transitions we lock transforms once so the
        // user sees a stable flat hand, while keeping draw/discard animations intact.
        if (hoverFocusTransition && !hasArmedLock)
        {
            Vector2 lockedNormalScale = effectiveNormalScale * shrinkFactor;
            Vector2 lockedRaisedScale = enforceScaleTargets
                ? effectiveRaisedScaleBase * shrinkFactor
                : Vector2.One * shrinkFactor;

            for (int i = 0; i < count; i++)
            {
                NHandCardHolder holder = holders[i];
                SetPositionInstantlyIfChanged(holder, holder.TargetPosition);
                SetAngleInstantlyIfChanged(holder, 0f);
                SetScaleInstantlyIfChanged(holder, i == raisedIndex ? lockedRaisedScale : lockedNormalScale);
            }
        }

        RememberLayoutState(hand, count);
    }

    private static bool IsHoverFocusTransition(NPlayerHand hand, int count)
    {
        if (!ReferenceEquals(_lastLayoutHand, hand))
            return false;

        if (_lastLayoutCount != count)
            return false;

        return !ReferenceEquals(_lastLayoutFocusedHolder, hand.FocusedHolder);
    }

    private static void RememberLayoutState(NPlayerHand hand, int count)
    {
        _lastLayoutHand = hand;
        _lastLayoutCount = count;
        _lastLayoutFocusedHolder = hand.FocusedHolder;
    }

    private static void SetTargetPositionIfChanged(NHandCardHolder holder, Vector2 targetPosition)
    {
        if (!GodotObject.IsInstanceValid(holder))
            return;

        if (holder.TargetPosition.DistanceSquaredTo(targetPosition) < 0.0001f)
            return;

        holder.SetTargetPosition(targetPosition);
    }

    private static void SetTargetScaleIfChanged(NHandCardHolder holder, Vector2 targetScale)
    {
        if (!GodotObject.IsInstanceValid(holder))
            return;
        if (TargetScaleRef == null)
        {
            holder.SetTargetScale(targetScale);
            return;
        }

        var currentTargetScale = TargetScaleRef(holder);
        if (currentTargetScale.DistanceSquaredTo(targetScale) < 0.0001f)
            return;

        holder.SetTargetScale(targetScale);
    }

    private static void SetTargetAngleIfChanged(NHandCardHolder holder, float targetAngle)
    {
        if (!GodotObject.IsInstanceValid(holder))
            return;

        if (Mathf.Abs(holder.TargetAngle - targetAngle) < 0.001f)
            return;

        holder.SetTargetAngle(targetAngle);
    }

    private static void SetScaleInstantlyIfChanged(NHandCardHolder holder, Vector2 targetScale)
    {
        if (!GodotObject.IsInstanceValid(holder))
            return;
        if (holder.Scale.DistanceSquaredTo(targetScale) < 0.0001f)
            return;

        holder.SetScaleInstantly(targetScale);
    }

    private static void SetAngleInstantlyIfChanged(NHandCardHolder holder, float targetAngle)
    {
        if (!GodotObject.IsInstanceValid(holder))
            return;
        if (Mathf.Abs(holder.RotationDegrees - targetAngle) < 0.001f)
            return;

        holder.SetAngleInstantly(targetAngle);
    }

    private static void SetPositionInstantlyIfChanged(NHandCardHolder holder, Vector2 targetPosition)
    {
        if (!GodotObject.IsInstanceValid(holder))
            return;
        if (holder.Position.DistanceSquaredTo(targetPosition) < 0.0001f)
            return;

        holder.Position = targetPosition;
    }
}
