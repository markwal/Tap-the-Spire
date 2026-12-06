using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using TapTheSpire.Config;

namespace TapTheSpire.Services;

/// <summary>
/// Two-tap card play state machine for touch combat.
/// - First tap on card: arm (select) with gold tint.
/// - Second tap on same card: play it (non-targeted) or auto-play (single target).
/// - Tap creature while targeted card armed: set preview target. Double-tap creature: play.
/// - Tap away: deselect.
/// Optional swipe-up targeting hand-off starts vanilla flow via:
/// NPlayerHand.StartCardPlay(...) -> NMouseCardPlay.TargetSelection(...).
/// </summary>
internal partial class CombatTapService : Node
{
    private static readonly MethodInfo? StartCardPlayMethod = AccessTools.Method(
        typeof(NPlayerHand),
        "StartCardPlay",
        new[] { typeof(NHandCardHolder), typeof(bool) });
    private static readonly MethodInfo? CreatureOnUnfocusMethod = AccessTools.Method(
        typeof(NCreature),
        "OnUnfocus");

    private static CombatTapService? _instance;
    public static CombatTapService? Instance => _instance;

    // ── Armed card state ──
    private CardModel? _armedCardModel;
    private NHandCardHolder? _armedHolder;
    private long _armedPointerSerial = -1;
    private static readonly Color ArmedTint = new(1.15f, 1.05f, 0.75f);
    private static readonly Color DefaultTint = Colors.White;

    // ── Creature target tracking ──
    private Creature? _selectedTarget;
    private NCreature? _selectedTargetNode;
    private NCreature? _lastTappedTargetNode;
    private ulong _lastTappedTargetMs;
    private const ulong CreatureDoubleTapWindowMs = 900;

    // ── Cached valid targets for current armed card ──
    private readonly List<NCreature> _validTargetNodes = new();

    // ── Pointer serial (incremented on each holder press) ──
    private long _pointerSerial;
    private ulong _lastPressedHolderId;
    private ulong _lastPressedHolderTimeMs;
    private const ulong DuplicateHolderPressThresholdMs = 60;

    // ── Global press-release tracking (for tap-away and creature taps) ──
    private bool _pressActive;
    private bool _mousePressStartedOnCard;
    private bool _pressBecameDrag;
    private Vector2 _pressStartPosition;
    private ulong _pressStartTimeMs;
    private NHandCardHolder? _swipeGestureHoverHolder;
    private bool _swipeGestureStartedCardPlay;
    private Vector2 _swipeGestureAnchorPosition;
    private bool _swipeGestureAnchorSet;
    private bool _swipeTargetCardPlayActive;
    private Vector2 _swipeTargetCardPlayStartPosition;
    private const float TapMaxDistance = 72f;
    private const ulong TapMaxDurationMs = 550;
    private const float SwipeUpTriggerDistance = 90f;
    private const float SwipeUpHorizontalAllowance = 120f;
    private const float SwipeDownCancelDistance = 48f;

    // ── Swipe-targeting bridge state (vanilla CenterCard suppression) ──
    private CardModel? _suppressVanillaCenterForCard;
    private ulong _suppressVanillaCenterUntilMs;
    private const ulong SuppressVanillaCenterDurationMs = 2000;

    // ── Tap-away cooldown ──
    private ModelId? _tapAwayCooldownCardId;
    private ulong _tapAwayCooldownMs;
    private const ulong TapAwayCooldownDurationMs = 500;

    // ── Hit-test padding for touch-friendly creature detection ──
    private const float HitTestPadding = 20f;

    // ── Accessors ──
    public CardModel? ArmedCardModel => _armedCardModel;
    public NHandCardHolder? ArmedHolder => _armedHolder;
    public bool MousePressStartedOnCard => _mousePressStartedOnCard;

    public static void EnsureInstalled()
    {
        if (_instance != null && IsInstanceValid(_instance))
            return;

        _instance = new CombatTapService { Name = "TapTheSpire_CombatTapService" };
        var tree = Engine.GetMainLoop() as SceneTree;
        tree?.Root.CallDeferred(Node.MethodName.AddChild, _instance);
        Log.Info("CombatTapService installed.");
    }

    // ═══════════════════════════════════════════════════════════════
    // HandleCardTap — called from OnHolderPressed Harmony prefix.
    // Returns false to block vanilla drag, true to let vanilla handle.
    // ═══════════════════════════════════════════════════════════════

    public bool HandleCardTap(NPlayerHand hand, NHandCardHolder holder)
    {
        if (!TapTheSpireConfig.Current.EnableTapCombat)
            return true;

        var nowMs = Time.GetTicksMsec();
        var holderId = holder.GetInstanceId();

        // Suppress duplicate signals for the same physical press
        if (_lastPressedHolderId == holderId && nowMs - _lastPressedHolderTimeMs <= DuplicateHolderPressThresholdMs)
            return false;
        _lastPressedHolderId = holderId;
        _lastPressedHolderTimeMs = nowMs;

        _pointerSerial++;

        var cardModel = holder.CardModel;
        if (cardModel == null)
            return true;

        // Swipe mode overrides tap-combat arm/play behavior completely.
        if (TapTheSpireConfig.Current.EnableTapCombatSwipeTargeting)
        {
            if (_armedCardModel != null)
                DisarmCard();
            return false;
        }

        // Tap-away cooldown: don't re-arm the same card type immediately after deselect
        if (_tapAwayCooldownCardId != null &&
            cardModel.Id.Equals(_tapAwayCooldownCardId) &&
            nowMs - _tapAwayCooldownMs < TapAwayCooldownDurationMs)
        {
            Log.Debug($"HandleCardTap: cooldown active, blocking re-arm for {cardModel.Title}");
            return false;
        }

        // ── No card armed → arm this one ──
        if (_armedCardModel == null)
        {
            ArmCard(holder);
            return false;
        }

        // ── Different holder → switch to new card ──
        bool isSameHolder = ReferenceEquals(holder, _armedHolder);
        if (!isSameHolder)
        {
            SwitchArmedCard(holder);
            return false;
        }

        // ── Same holder, new press → second tap → play ──
        if (_pointerSerial != _armedPointerSerial)
        {
            if (RequiresCreatureTarget(cardModel))
            {
                // If a target was already selected by creature tap → play on that
                if (_selectedTarget != null && !_selectedTarget.IsDead)
                {
                    Log.Debug($"Playing on selected target: {cardModel.Title}");
                    PlayCardDirectly(cardModel, _selectedTarget, _selectedTargetNode);
                    DisarmCard();
                    return false;
                }

                // If only one valid target → auto-play on it
                RefreshValidTargets();
                if (_validTargetNodes.Count == 1)
                {
                    var autoTargetNode = _validTargetNodes[0];
                    var autoTarget = _validTargetNodes[0].Entity;
                    Log.Debug($"Auto-target play: {cardModel.Title}");
                    PlayCardDirectly(cardModel, autoTarget, autoTargetNode);
                    DisarmCard();
                    return false;
                }

                // Multiple targets, no selection yet → stay armed
                Log.Debug("Multiple targets, no selection: keep armed for creature tap.");
                return false;
            }
            else
            {
                // Non-targeting card (Defend, AoE, Self, etc.) → play directly
                PlayCardDirectly(cardModel, null);
                DisarmCard();
                return false;
            }
        }

        return false; // Same serial (same physical press) → no-op
    }

    // ═══════════════════════════════════════════════════════════════
    // HandleInputEvent — called from NCombatUi._Input postfix.
    // Tracks press → move → release to detect taps for
    // tap-away deselect and creature targeting.
    // ═══════════════════════════════════════════════════════════════

    public void HandleInputEvent(InputEvent inputEvent)
    {
        bool swipeModeEnabled = TapTheSpireConfig.Current.EnableTapCombatSwipeTargeting;
        if (inputEvent is InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true } mousePress)
        {
            var hand = NPlayerHand.Instance;
            _mousePressStartedOnCard = !swipeModeEnabled &&
                hand is { CurrentMode: NPlayerHand.Mode.Play, InCardPlay: false } &&
                FindHandHolderAtPosition(mousePress.Position) is { CardModel: not null } holder &&
                holder.Hitbox.IsVisibleInTree();
        }
        if (swipeModeEnabled && _armedCardModel != null)
            DisarmCard();

        if (swipeModeEnabled)
        {
            ForwardTouchToMouseForVanillaCardPlay(inputEvent);
            var hand = NPlayerHand.Instance;
            if (_swipeTargetCardPlayActive && (hand == null || !hand.InCardPlay))
                _swipeTargetCardPlayActive = false;

            if (!_pressActive && inputEvent is InputEventScreenDrag dragStart)
            {
                // Fallback: in some touch paths we may only see drag events.
                _pressActive = true;
                _pressBecameDrag = false;
                _pressStartPosition = dragStart.Position;
                _pressStartTimeMs = Time.GetTicksMsec();
                _swipeGestureHoverHolder = null;
                _swipeGestureStartedCardPlay = false;
                _swipeGestureAnchorSet = false;
                UpdateSwipeHoverAnchor(dragStart.Position);
            }
        }

        if (TryGetPointerPress(inputEvent, out var pressPos))
        {
            _pressActive = true;
            _pressBecameDrag = false;
            _pressStartPosition = pressPos;
            _pressStartTimeMs = Time.GetTicksMsec();
            if (swipeModeEnabled)
            {
                _swipeGestureHoverHolder = null;
                _swipeGestureStartedCardPlay = false;
                _swipeGestureAnchorSet = false;
                UpdateSwipeHoverAnchor(pressPos);
            }
            return;
        }

        if (TryGetPointerMotion(inputEvent, out var motionPos) && _pressActive)
        {
            if (swipeModeEnabled)
            {
                TryCancelSwipeTargetCardPlayOnDownSwipe(motionPos);
                TryRearmSwipeGestureAfterCardPlay(motionPos);
                UpdateSwipeHoverAnchor(motionPos);

                if (!_swipeGestureStartedCardPlay &&
                    _swipeGestureAnchorSet &&
                    IsSwipeUpGesture(motionPos, _swipeGestureAnchorPosition))
                {
                    var holderForSwipe = _swipeGestureHoverHolder;
                    if (holderForSwipe != null && CanStartSwipeUpTargeting(holderForSwipe))
                    {
                        _pressBecameDrag = true;
                        _swipeGestureStartedCardPlay = TryExecuteSwipeAction(holderForSwipe, motionPos);

                        // If swipe started vanilla card play in this same drag event,
                        // forward immediately so targeting state sees current touch position.
                        if (_swipeGestureStartedCardPlay && NPlayerHand.Instance?.InCardPlay == true)
                            ForwardTouchToMouseForVanillaCardPlay(inputEvent);
                    }
                }
            }

            if (motionPos.DistanceTo(_pressStartPosition) > TapMaxDistance)
                _pressBecameDrag = true;
            return;
        }

        if (TryGetPointerRelease(inputEvent, out var releasePos) && _pressActive)
        {
            var duration = Time.GetTicksMsec() - _pressStartTimeMs;
            var distance = releasePos.DistanceTo(_pressStartPosition);
            bool wasTap = !_pressBecameDrag && duration <= TapMaxDurationMs && distance <= TapMaxDistance;

            _pressActive = false;
            _pressBecameDrag = false;
            _swipeGestureHoverHolder = null;
            _swipeGestureStartedCardPlay = false;
            _swipeGestureAnchorSet = false;
            _swipeTargetCardPlayActive = false;

            if (swipeModeEnabled)
                return;

            if (wasTap)
                HandleTapRelease(releasePos);
        }
    }

    // Uses vanilla flow from NPlayerHand.StartCardPlay(...) into NMouseCardPlay.
    private static bool CanStartSwipeUpTargeting(NHandCardHolder holder)
    {
        if (!IsInstanceValid(holder))
            return false;
        if (holder.CardModel == null)
            return false;

        var hand = NPlayerHand.Instance;
        if (hand == null || !IsInstanceValid(hand))
            return false;
        if (hand.CurrentMode != NPlayerHand.Mode.Play || hand.InCardPlay)
            return false;

        return ReferenceEquals(holder.GetParent(), hand.CardHolderContainer);
    }

    private void UpdateSwipeHoverAnchor(Vector2 pointerPosition)
    {
        var hoveredHolder = FindHandHolderAtPosition(pointerPosition);
        if (hoveredHolder == null)
            return;

        if (!ReferenceEquals(_swipeGestureHoverHolder, hoveredHolder))
        {
            _swipeGestureHoverHolder = hoveredHolder;
            _swipeGestureAnchorPosition = pointerPosition;
            _swipeGestureAnchorSet = true;
            return;
        }

        if (!_swipeGestureAnchorSet)
        {
            _swipeGestureAnchorPosition = pointerPosition;
            _swipeGestureAnchorSet = true;
        }
    }

    private static bool IsSwipeUpGesture(Vector2 currentPosition, Vector2 anchorPosition)
    {
        float upwardDistance = anchorPosition.Y - currentPosition.Y;
        if (upwardDistance < SwipeUpTriggerDistance)
            return false;

        float horizontalDistance = Mathf.Abs(currentPosition.X - anchorPosition.X);
        return horizontalDistance <= SwipeUpHorizontalAllowance || upwardDistance > horizontalDistance;
    }

    private void TryCancelSwipeTargetCardPlayOnDownSwipe(Vector2 pointerPosition)
    {
        if (!_swipeTargetCardPlayActive)
            return;

        var hand = NPlayerHand.Instance;
        if (hand == null || !hand.InCardPlay)
        {
            _swipeTargetCardPlayActive = false;
            return;
        }

        float downwardDistance = pointerPosition.Y - _swipeTargetCardPlayStartPosition.Y;
        if (downwardDistance < SwipeDownCancelDistance)
            return;

        if (FindHandHolderAtPosition(pointerPosition) == null)
            return;

        Log.Debug("[CombatTap] Swipe-down on hand detected: canceling active swipe target play.");
        hand.CancelAllCardPlay();
        _swipeTargetCardPlayActive = false;
        _swipeGestureStartedCardPlay = false;
        _swipeGestureAnchorSet = false;
        UpdateSwipeHoverAnchor(pointerPosition);
    }

    private void TryRearmSwipeGestureAfterCardPlay(Vector2 pointerPosition)
    {
        if (!_swipeGestureStartedCardPlay || _swipeTargetCardPlayActive)
            return;

        if (FindHandHolderAtPosition(pointerPosition) == null)
            return;

        _swipeGestureStartedCardPlay = false;
        _swipeGestureAnchorSet = false;
        _swipeGestureHoverHolder = null;
    }

    private bool TryExecuteSwipeAction(NHandCardHolder holder, Vector2 pointerPosition)
    {
        var card = holder.CardModel;
        if (card == null)
            return false;

        if (RequiresCreatureTarget(card))
            return TryStartVanillaSwipeTargeting(holder, startedViaShortcut: true, pointerPosition);

        Log.Debug($"[CombatTap] Swipe-up direct play (non-target): {card.Title}");
        PlayCardDirectly(card, null);
        return true;
    }

    private bool TryStartVanillaSwipeTargeting(NHandCardHolder holder, bool startedViaShortcut, Vector2 pointerPosition)
    {
        if (StartCardPlayMethod == null)
        {
            Log.Warn("[CombatTap] Swipe-up targeting unavailable: NPlayerHand.StartCardPlay method not found.");
            return false;
        }

        var hand = NPlayerHand.Instance;
        var card = holder.CardModel;
        if (hand == null || card == null)
            return false;
        if (!IsInstanceValid(holder))
            return false;
        if (hand.CurrentMode != NPlayerHand.Mode.Play || hand.InCardPlay)
            return false;

        // Swipe mode should not keep tap-selection state alive.
        if (_armedCardModel != null)
            DisarmCard();

        Vector2 preSwipeGlobalPosition = holder.GlobalPosition;
        Vector2 preSwipeGlobalScale = GetGlobalCanvasScale(holder);

        MarkVanillaCenterSuppression(card);

        try
        {
            StartCardPlayMethod.Invoke(hand, new object[] { holder, startedViaShortcut });
            RestoreSwipeHolderTransform(holder, preSwipeGlobalPosition, preSwipeGlobalScale);
            _swipeTargetCardPlayActive = true;
            _swipeTargetCardPlayStartPosition = pointerPosition;

            Log.Info($"[CombatTap] Swipe-up targeting started for '{card.Title}' via NPlayerHand.StartCardPlay.");
            return true;
        }
        catch (Exception ex)
        {
            ClearVanillaCenterSuppression();
            _swipeTargetCardPlayActive = false;
            Log.Error($"[CombatTap] Failed to start swipe-up targeting: {ex}");
            return false;
        }
    }

    private static Vector2 GetGlobalCanvasScale(Control control)
    {
        var gt = control.GetGlobalTransform();
        return new Vector2(gt.X.Length(), gt.Y.Length());
    }

    private static void RestoreSwipeHolderTransform(NHandCardHolder holder, Vector2 globalPosition, Vector2 globalScale)
    {
        if (!IsInstanceValid(holder))
            return;

        if (holder.GetParent() is not Control parent || !IsInstanceValid(parent))
            return;

        Vector2 parentGlobalScale = GetGlobalCanvasScale(parent);
        float localX = parentGlobalScale.X > 0.001f ? globalScale.X / parentGlobalScale.X : holder.Scale.X;
        float localY = parentGlobalScale.Y > 0.001f ? globalScale.Y / parentGlobalScale.Y : holder.Scale.Y;

        holder.SetScaleInstantly(new Vector2(localX, localY));
        holder.GlobalPosition = globalPosition;
        holder.SetTargetPosition(holder.Position);
    }

    private void MarkVanillaCenterSuppression(CardModel card)
    {
        _suppressVanillaCenterForCard = card;
        _suppressVanillaCenterUntilMs = Time.GetTicksMsec() + SuppressVanillaCenterDurationMs;
    }

    private void ClearVanillaCenterSuppression()
    {
        _suppressVanillaCenterForCard = null;
        _suppressVanillaCenterUntilMs = 0;
    }

    public bool ConsumeVanillaCenterSuppression(CardModel? card)
    {
        if (_suppressVanillaCenterForCard == null)
            return false;

        if (Time.GetTicksMsec() > _suppressVanillaCenterUntilMs)
        {
            ClearVanillaCenterSuppression();
            return false;
        }

        if (card == null || !ReferenceEquals(card, _suppressVanillaCenterForCard))
            return false;

        ClearVanillaCenterSuppression();
        return true;
    }

    // ═══════════════════════════════════════════════════════════════
    // Tap release handler — runs AFTER OnHolderPressed has already
    // processed card taps (release comes after press in input flow).
    // ═══════════════════════════════════════════════════════════════

    private void HandleTapRelease(Vector2 position)
    {
        if (_armedCardModel == null)
            return;

        // Card taps are handled by OnHolderPressed → skip
        if (IsTapOnAnyHandCard(position))
            return;

        // Creature tap (armed card needs a target)
        if (RequiresCreatureTarget(_armedCardModel))
        {
            var tappedNode = FindCreatureNodeAtPosition(position);
            if (tappedNode != null && IsValidCreatureTarget(_armedCardModel, tappedNode))
            {
                HandleCreatureTap(tappedNode);
                return;
            }
        }

        // Tap-away → deselect
        Log.Debug("Tap-away deselect.");
        var savedId = _armedCardModel.Id;
        DisarmCard();
        _tapAwayCooldownCardId = savedId;
        _tapAwayCooldownMs = Time.GetTicksMsec();
    }

    private void HandleCreatureTap(NCreature tappedNode)
    {
        var nowMs = Time.GetTicksMsec();
        bool isSameTarget = ReferenceEquals(_selectedTargetNode, tappedNode);
        bool isSameLastTap = ReferenceEquals(_lastTappedTargetNode, tappedNode);
        bool isWithinWindow = nowMs - _lastTappedTargetMs <= CreatureDoubleTapWindowMs;

        // Select (or switch) target — always show preview first
        SelectTarget(tappedNode);

        // Double-tap check: same creature tapped twice within window → play
        if (isSameTarget && isSameLastTap && isWithinWindow)
        {
            Log.Debug($"Creature double-tap → play {_armedCardModel!.Title}");
            PlayCardDirectly(_armedCardModel!, _selectedTarget!, tappedNode);
            DisarmCard();
            return;
        }

        // Record for double-tap detection
        _lastTappedTargetNode = tappedNode;
        _lastTappedTargetMs = nowMs;
    }

    // ═══════════════════════════════════════════════════════════════
    // Target selection — preview + reticles
    // ═══════════════════════════════════════════════════════════════

    private void SelectTarget(NCreature targetNode)
    {
        _selectedTargetNode = targetNode;
        _selectedTarget = targetNode.Entity;

        // Update card preview with selected target (shows calculated damage/block)
        if (_armedHolder != null && IsInstanceValid(_armedHolder))
            _armedHolder.CardNode?.SetPreviewTarget(_selectedTarget);

        // Update reticle visuals
        ShowTargetReticles();

        Log.Debug($"Target selected: {_selectedTarget?.GetType().Name ?? "null"}");
    }

    private void ShowTargetReticles()
    {
        // Clear all existing reticles first
        ClearAllReticles();

        // Show multiselect reticle on all valid targets (soft highlight)
        foreach (var node in _validTargetNodes)
        {
            if (IsInstanceValid(node))
                node.ShowMultiselectReticle();
        }

        // Show single-select reticle on the specifically selected one
        if (_selectedTargetNode != null && IsInstanceValid(_selectedTargetNode))
            _selectedTargetNode.ShowSingleSelectReticle();
    }

    private void ClearAllReticles()
    {
        var room = NCombatRoom.Instance;
        if (room == null) return;

        foreach (var node in room.CreatureNodes)
        {
            if (!IsInstanceValid(node)) continue;
            node.HideMultiselectReticle();
            node.HideSingleSelectReticle();
        }
    }

    // ═══════════════════════════════════════════════════════════════
    // Card play — direct via CardModel.TryManualPlay
    // ═══════════════════════════════════════════════════════════════

    private static bool PlayCardDirectly(CardModel card, Creature? target, NCreature? targetNode = null)
    {
        Log.Info($"PlayCardDirectly: {card.Title} → target={target?.GetType().Name ?? "none"}");
        bool success = card.TryManualPlay(target);
        if (!success)
            Log.Debug("TryManualPlay returned false (not enough energy / unplayable).");

        // Tap-combat direct targeted play bypasses vanilla NCardPlay/NTargetManager cleanup.
        // Ensure target hover tips don't remain stuck as "focused".
        if (success && target != null)
            ClearCreatureHoverStateAfterTapPlay(targetNode);

        return success;
    }

    // Decompiled reference:
    // NCreature.OnUnfocus() clears hover tips, reticle, and combat-state hover subscriptions.
    // Direct TryManualPlay(target) in tap-combat bypasses vanilla targeting flow, so we
    // explicitly invoke this cleanup for the tapped target node after successful play.
    private static void ClearCreatureHoverStateAfterTapPlay(NCreature? targetNode)
    {
        if (targetNode == null || !IsInstanceValid(targetNode))
            return;

        try
        {
            if (targetNode.IsFocused && CreatureOnUnfocusMethod != null)
            {
                CreatureOnUnfocusMethod.Invoke(targetNode, Array.Empty<object>());
                return;
            }
        }
        catch (Exception ex)
        {
            Log.Debug($"[CombatTap] Hover cleanup via NCreature.OnUnfocus failed: {ex.GetType().Name}");
        }

        // Fallback if private OnUnfocus wasn't invokable.
        targetNode.HideHoverTips();
        targetNode.HideSingleSelectReticle();
        var hitbox = targetNode.Hitbox;
        if (hitbox != null && IsInstanceValid(hitbox) && hitbox.HasFocus())
            hitbox.ReleaseFocus();
    }

    // ═══════════════════════════════════════════════════════════════
    // Armed state management
    // ═══════════════════════════════════════════════════════════════

    private void ArmCard(NHandCardHolder holder)
    {
        ClearTargetState();
        _armedCardModel = holder.CardModel;
        _armedHolder = holder;
        _armedPointerSerial = _pointerSerial;

        if (TapTheSpireConfig.Current.EnableArmedCardTint)
            holder.Modulate = ArmedTint;

        // If this is a targeted card, show reticles on valid creatures immediately
        if (_armedCardModel != null && RequiresCreatureTarget(_armedCardModel))
        {
            RefreshValidTargets();

            // Auto-select if only one valid target
            if (_validTargetNodes.Count == 1)
            {
                SelectTarget(_validTargetNodes[0]);
            }
            else if (_validTargetNodes.Count > 1)
            {
                ShowTargetReticles();
            }
        }

        Log.Debug($"Armed: {_armedCardModel?.Title}");
    }

    /// <summary>
    /// Switch from one armed card to another and immediately refresh visuals.
    /// We cannot rely on focus-only layout updates because flat-hand armed priority
    /// may keep the previous card visually raised until the next refresh.
    /// </summary>
    private void SwitchArmedCard(NHandCardHolder newHolder)
    {
        var oldHolder = _armedHolder;

        if (oldHolder != null && IsInstanceValid(oldHolder))
            oldHolder.Modulate = DefaultTint;

        ClearTargetState();
        ClearAllReticles();

        _armedCardModel = null;
        _armedHolder = null;
        _armedPointerSerial = -1;

        ArmCard(newHolder);

        // Important: refresh hand visuals immediately after switching armed holder.
        // The pre-switch focus RefreshLayout may still have been computed with the old
        // armed card state, which can leave the previous card visually raised.
        FlatHandLayoutService.TriggerRefresh();
    }

    public void DisarmCard()
    {
        var holderToCleanup = _armedHolder;

        if (holderToCleanup != null && IsInstanceValid(holderToCleanup))
        {
            holderToCleanup.Modulate = DefaultTint;
            holderToCleanup.CardNode?.SetPreviewTarget(null);
        }

        ClearTargetState();
        ClearAllReticles();

        // Clear armed state BEFORE triggering unfocus so the
        // postfix won't treat this card as armed anymore.
        _armedCardModel = null;
        _armedHolder = null;
        _armedPointerSerial = -1;

        // Trigger a full hand re-layout. Our postfix will see no armed card
        // and position everything at rest (vanilla or flat layout).
        // This handles both focus and non-focus cases correctly.
        if (holderToCleanup != null && IsInstanceValid(holderToCleanup) && holderToCleanup.HasFocus())
            holderToCleanup.ReleaseFocus();

        FlatHandLayoutService.TriggerRefresh();

        Log.Debug("DisarmCard: cleared armed state, triggered refresh.");
    }

    private void ClearTargetState()
    {
        _selectedTarget = null;
        _selectedTargetNode = null;
        _lastTappedTargetNode = null;
        _lastTappedTargetMs = 0;
        _validTargetNodes.Clear();
    }

    public void Reset()
    {
        DisarmCard();
        _mousePressStartedOnCard = false;
        _pressActive = false;
        _pressBecameDrag = false;
        _swipeGestureHoverHolder = null;
        _swipeGestureStartedCardPlay = false;
        _swipeGestureAnchorSet = false;
        _swipeTargetCardPlayActive = false;
        _swipeTargetCardPlayStartPosition = Vector2.Zero;
        _tapAwayCooldownCardId = null;
        ClearVanillaCenterSuppression();
        Log.Debug("CombatTapService reset.");
    }

    // ═══════════════════════════════════════════════════════════════
    // _Process — validate armed state each frame
    // ═══════════════════════════════════════════════════════════════

    public override void _Process(double delta)
    {
        if (_armedCardModel == null)
            return;

        // Holder freed?
        if (_armedHolder == null || !IsInstanceValid(_armedHolder))
        {
            DisarmCard();
            return;
        }

        // Card model changed (game removed/replaced the card)?
        if (_armedHolder.CardModel == null || !ReferenceEquals(_armedHolder.CardModel, _armedCardModel))
        {
            DisarmCard();
            return;
        }

        // Selected target died?
        if (_selectedTarget != null && _selectedTarget.IsDead)
        {
            _selectedTarget = null;
            _selectedTargetNode = null;
            _lastTappedTargetNode = null;

            // Refresh valid targets and reticles
            if (RequiresCreatureTarget(_armedCardModel))
            {
                RefreshValidTargets();
                ShowTargetReticles();
                _armedHolder?.CardNode?.SetPreviewTarget(null);
            }
        }
    }

    // ═══════════════════════════════════════════════════════════════
    // Valid target computation
    // ═══════════════════════════════════════════════════════════════

    private void RefreshValidTargets()
    {
        _validTargetNodes.Clear();

        if (_armedCardModel == null) return;

        var room = NCombatRoom.Instance;
        if (room == null) return;

        foreach (var node in room.CreatureNodes)
        {
            if (!IsInstanceValid(node) || !node.Visible)
                continue;
            if (!node.IsInteractable)
                continue;
            if (IsValidCreatureTarget(_armedCardModel, node))
                _validTargetNodes.Add(node);
        }

        // If the selected target is no longer valid, clear it
        if (_selectedTargetNode != null && !_validTargetNodes.Contains(_selectedTargetNode))
        {
            _selectedTargetNode = null;
            _selectedTarget = null;
        }
    }

    // ═══════════════════════════════════════════════════════════════
    // Hit testing & targeting validation
    // ═══════════════════════════════════════════════════════════════

    private static bool RequiresCreatureTarget(CardModel card)
    {
        return card.TargetType is TargetType.AnyEnemy or TargetType.AnyAlly or TargetType.AnyPlayer;
    }

    private static bool IsValidCreatureTarget(CardModel card, NCreature node)
    {
        var entity = node.Entity;
        if (entity == null || entity.IsDead || !entity.IsAlive)
            return false;

        bool basicMatch = card.TargetType switch
        {
            TargetType.AnyEnemy => entity.IsHittable && entity.Side != card.Owner.Creature.Side,
            TargetType.AnyPlayer => entity.IsAlive && entity.IsPlayer,
            TargetType.AnyAlly => entity.IsHittable && entity.IsAlive && entity != card.Owner.Creature,
            _ => false
        };

        if (!basicMatch) return false;

        // Also check game hooks (e.g. Artifact prevention)
        if (entity.CombatState != null)
            return Hook.ShouldAllowTargeting(entity.CombatState, entity, out _);

        return true;
    }

    private static bool IsTapOnAnyHandCard(Vector2 position)
    {
        return FindHandHolderAtPosition(position) != null;
    }

    private static NHandCardHolder? FindHandHolderAtPosition(Vector2 position)
    {
        var hand = NPlayerHand.Instance;
        if (hand == null)
            return null;

        NHandCardHolder? best = null;
        int bestZ = int.MinValue;
        int bestChildIndex = int.MinValue;

        foreach (var holder in hand.ActiveHolders)
        {
            if (!IsInstanceValid(holder))
                continue;
            var hitbox = holder.Hitbox;
            if (hitbox == null || !IsInstanceValid(hitbox))
                continue;
            var rect = hitbox.GetGlobalRect();
            if (rect.Size.X <= 0 || rect.Size.Y <= 0)
                continue;
            if (!rect.HasPoint(position))
                continue;

            int z = holder.ZIndex;
            int childIndex = holder.GetIndex();
            if (best == null || z > bestZ || (z == bestZ && childIndex > bestChildIndex))
            {
                best = holder;
                bestZ = z;
                bestChildIndex = childIndex;
            }
        }

        return best;
    }

    private static NCreature? FindCreatureNodeAtPosition(Vector2 position)
    {
        var room = NCombatRoom.Instance;
        if (room == null)
            return null;

        foreach (var creature in room.CreatureNodes)
        {
            if (!IsInstanceValid(creature) || !creature.Visible)
                continue;
            if (!creature.IsInteractable)
                continue;
            var hitbox = creature.Hitbox;
            if (hitbox == null || !IsInstanceValid(hitbox))
                continue;
            var rect = hitbox.GetGlobalRect();
            if (rect.Size.X <= 0 || rect.Size.Y <= 0)
                continue;
            if (rect.Grow(HitTestPadding).HasPoint(position))
                return creature;
        }
        return null;
    }

    private static void ForwardTouchToMouseForVanillaCardPlay(InputEvent inputEvent)
    {
        var hand = NPlayerHand.Instance;
        if (hand == null || !hand.InCardPlay)
            return;

        switch (inputEvent)
        {
            case InputEventScreenTouch touch:
                WarpMouseToViewportPosition(touch.Position, hand);
                Input.ParseInputEvent(new InputEventMouseButton
                {
                    ButtonIndex = MouseButton.Left,
                    Pressed = touch.Pressed,
                    Position = touch.Position,
                    GlobalPosition = touch.Position
                });
                break;
            case InputEventScreenDrag drag:
                // Keep pointer aligned to touch. Do not inject extra MouseMotion events:
                // NTargetingArrow reads viewport mouse position each frame and duplicate
                // synthetic motion can introduce visible jitter.
                WarpMouseToViewportPosition(drag.Position, hand);
                break;
        }
    }

    private static void WarpMouseToViewportPosition(Vector2 position, NPlayerHand hand)
    {
        var viewport = hand.GetViewport();
        if (viewport != null && IsInstanceValid(viewport))
        {
            viewport.WarpMouse(position);
            return;
        }

        Input.WarpMouse(position);
    }

    // ═══════════════════════════════════════════════════════════════
    // Pointer helpers (touch + mouse)
    // ═══════════════════════════════════════════════════════════════

    private static bool TryGetPointerPress(InputEvent e, out Vector2 position)
    {
        switch (e)
        {
            case InputEventScreenTouch { Pressed: true } touch:
                position = touch.Position;
                return true;
            case InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } mb:
                position = mb.Position;
                return true;
            default:
                position = Vector2.Zero;
                return false;
        }
    }

    private static bool TryGetPointerRelease(InputEvent e, out Vector2 position)
    {
        switch (e)
        {
            case InputEventScreenTouch { Pressed: false } touch:
                position = touch.Position;
                return true;
            case InputEventMouseButton { Pressed: false, ButtonIndex: MouseButton.Left } mb:
                position = mb.Position;
                return true;
            default:
                position = Vector2.Zero;
                return false;
        }
    }

    private static bool TryGetPointerMotion(InputEvent e, out Vector2 position)
    {
        switch (e)
        {
            case InputEventScreenDrag drag:
                position = drag.Position;
                return true;
            case InputEventMouseMotion motion:
                position = motion.Position;
                return true;
            default:
                position = Vector2.Zero;
                return false;
        }
    }

    public override void _ExitTree()
    {
        base._ExitTree();
        _instance = null;
    }
}
