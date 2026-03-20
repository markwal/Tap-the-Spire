using System.Collections.Generic;
using System.Linq;
using Godot;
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
/// Uses CardModel.TryManualPlay() directly — no drag/NMouseCardPlay flow.
/// </summary>
internal partial class CombatTapService : Node
{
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
    private bool _pressBecameDrag;
    private Vector2 _pressStartPosition;
    private ulong _pressStartTimeMs;
    private const float TapMaxDistance = 72f;
    private const ulong TapMaxDurationMs = 550;

    // ── Tap-away cooldown ──
    private ModelId? _tapAwayCooldownCardId;
    private ulong _tapAwayCooldownMs;
    private const ulong TapAwayCooldownDurationMs = 500;

    // ── Hit-test padding for touch-friendly creature detection ──
    private const float HitTestPadding = 20f;

    // ── Accessors ──
    public CardModel? ArmedCardModel => _armedCardModel;
    public NHandCardHolder? ArmedHolder => _armedHolder;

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
                    PlayCardDirectly(cardModel, _selectedTarget);
                    DisarmCard();
                    return false;
                }

                // If only one valid target → auto-play on it
                RefreshValidTargets();
                if (_validTargetNodes.Count == 1)
                {
                    var autoTarget = _validTargetNodes[0].Entity;
                    Log.Debug($"Auto-target play: {cardModel.Title}");
                    PlayCardDirectly(cardModel, autoTarget);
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
        if (TryGetPointerPress(inputEvent, out var pressPos))
        {
            _pressActive = true;
            _pressBecameDrag = false;
            _pressStartPosition = pressPos;
            _pressStartTimeMs = Time.GetTicksMsec();
            return;
        }

        if (TryGetPointerMotion(inputEvent, out var motionPos) && _pressActive)
        {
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

            if (wasTap)
                HandleTapRelease(releasePos);
        }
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
            PlayCardDirectly(_armedCardModel!, _selectedTarget!);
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

    private static void PlayCardDirectly(CardModel card, Creature? target)
    {
        Log.Info($"PlayCardDirectly: {card.Title} → target={target?.GetType().Name ?? "none"}");
        bool success = card.TryManualPlay(target);
        if (!success)
            Log.Debug("TryManualPlay returned false (not enough energy / unplayable).");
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
    /// Switch from one armed card to another without focus manipulation.
    /// The new card already received Godot focus from the tap (before our prefix),
    /// triggering RefreshLayout that repositioned the old card at rest.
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
        _pressActive = false;
        _tapAwayCooldownCardId = null;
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
        var hand = NPlayerHand.Instance;
        if (hand == null)
            return false;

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
            if (rect.HasPoint(position))
                return true;
        }
        return false;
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
