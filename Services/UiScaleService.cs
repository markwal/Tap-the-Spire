using System;
using System.Collections.Generic;
using Godot;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens;
using TapTheSpire.Config;

namespace TapTheSpire.Services;

/// <summary>
/// Central infrastructure service for viewport/content scaling.
/// Captures the game's base ContentScaleSize and applies a user-configurable
/// scale factor by dividing the base size (larger scale = bigger UI elements).
///
/// Decompiled reference: NGame.ApplyDisplaySettings, NGlobalUi.OnWindowChange,
/// NMainMenu.OnWindowChange — all set ContentScaleSize based on aspect ratio.
///
/// Scaling lifetime: RUN-WIDE.
///   ContentScaleSize is applied once when a run starts (NGlobalUi.Initialize)
///   and restored when returning to the main menu. Every node loaded during the
///   run renders at the scaled canvas size — GlobalUI (TopBar, relic icons, pause
///   menu, map, smithing, deck view) always appears larger. ✓
///
/// Problem: Non-combat rooms (event, merchant, rest-site, treasure) use
///   BgContainer with anchors_preset=8 (center-anchored) and fixed offsets, e.g.
///   offset_left=-970. At ContentScaleSize=1280×720 those fixed offsets produce the
///   same 2560-unit-wide background but with each virtual unit now 1.5× physical
///   → background physically stretches to 3840px, completely overflowing the screen.
///
/// Solution: Non-combat room root counter-scaling.
///   Each non-combat room scene root (NMerchantRoom, NEventRoom, NRestSiteRoom,
///   NTreasureRoom) is a full-rect Control (anchors_preset=15) that fills the
///   virtual canvas. In its _Ready postfix we set:
///     PivotOffset = Size / 2   (virtual canvas center)
///     Scale       = Vector2(1/uiScale, 1/uiScale)
///   This scales all room content — backgrounds AND in-room UI — uniformly around
///   the virtual canvas center. The physical result exactly matches vanilla positions:
///     physical_pos = virtual_pos × (physical_screen / virtual_canvas)
///   For a center-anchored BgContainer at 1280×720 virtual, center = (950, 440).
///   After room counter-scale by 0.667 from (640, 360) (canvas center):
///     virtual_center = (640 + (950−640)×0.667, 360 + (440−360)×0.667) = (847, 413)
///     physical_center = (847×1.5, 413×1.5) = (1270, 620)  ← same as vanilla ✓
///   GlobalUI nodes (NGlobalUi → TopBar, MapScreen, PauseMenu) live in a separate
///   branch of the scene tree and are NEVER counter-scaled → they stay bigger. ✓
///
/// Counter-scaling strategy:
///   - Non-combat room roots: see above. Applied in _Ready postfix per room.
///   - Creature containers (AllyContainer, EnemyContainer): handled via Harmony
///     postfix on NCombatRoom.AdjustCreatureScaleForAspectRatio — multiplies
///     vanilla's Scale by inverse AFTER vanilla sets it. Vanilla calls this
///     EXPLICITLY in NCombatRoom._Ready (line 174) — since ContentScaleSize is
///     already reduced when _Ready runs, the postfix fires without SizeChanged. ✓
///   - Hand cards (CardHolderContainer): counter-scaled in ApplyHandCounterScale.
///     Applied from CombatRoomSetUpScalePatch (when hand nodes exist).
///   - InspectRelicScreen Popup / RewardsScreen Rewards: fixed-pixel modals that
///     overflow the reduced canvas — counter-scaled via RegisterRoomCounterScale.
///     Registrations persist for the whole run (ContentScaleSize always active).
///
/// Does NOT own safe-area margin logic — that lives in SafeAreaService.
/// Does NOT contain feature state (combat tap, hand layout, etc.).
/// </summary>
internal static class UiScaleService
{
    // The game's intended ContentScaleSize (captured after vanilla sets it).
    private static Vector2I _baseContentScaleSize = Vector2I.Zero;

    // What we last wrote to ContentScaleSize, to detect deferred echo signals.
    private static Vector2I _lastAppliedScaleSize = Vector2I.Zero;

    // Re-entry guard: prevents the game's OnWindowChange from overwriting our value.
    // Exposed so Harmony prefix patches can skip the game's method body while we apply.
    private static bool _applying;
    public static bool IsApplying => _applying;

    // Main menu: scaling is suspended to avoid positioning issues.
    // Defaults to true — we only enable scaling once a run starts (NGlobalUi.Initialize).
    private static bool _mainMenuActive = true;

    // Whether we're currently inside a combat room.
    // Used to gate hand-card counter-scaling and creature inverse factor.
    private static bool _inCombat;

    // Counter-scale tracking for CardHolderContainer (player hand).
    // Keyed by Godot InstanceId → original Scale value.
    private static readonly Dictionary<ulong, Vector2> _handCounterScaleOriginals = new();

    // Counter-scale tracking for overlay screens that appear during combat
    // (InspectRelicScreen Popup, RewardsScreen Rewards).
    // Keyed by Godot InstanceId → original Scale value.
    private static readonly Dictionary<ulong, (Control container, Vector2 originalScale)> _roomCounterScales = new();

    // Ancient-event background compensation tracking (NAncientBgContainer).
    // Keyed by Godot InstanceId → (node, vanilla Position from OnWindowChange).
    private static readonly Dictionary<ulong, (Control container, Vector2 vanillaPosition)> _ancientBgVanillaPositions = new();

    /// <summary>
    /// Called from Harmony postfixes on NGame.ApplyDisplaySettings,
    /// NGlobalUi.OnWindowChange, and NMainMenu.OnWindowChange — right after
    /// the game sets ContentScaleSize.
    /// Captures the game's base value and re-applies our scale factor.
    /// </summary>
    public static void OnGameContentScaleChanged()
    {
        if (_applying) return;

        var window = (Engine.GetMainLoop() as SceneTree)?.Root;
        if (window == null) return;

        var current = window.ContentScaleSize;

        // Skip if this is our own scaled value echoing back via deferred SizeChanged signal.
        // Setting ContentScaleSize fires Viewport.SizeChanged deferred — by that time _applying
        // is already false, so the postfix fires and reads our value back. Don't re-capture it.
        if (_lastAppliedScaleSize != Vector2I.Zero && current == _lastAppliedScaleSize)
            return;

        _baseContentScaleSize = current;
        Log.Debug($"[UiScale] Base captured: {_baseContentScaleSize}");

        // On main menu, only capture base — don't apply mod scaling.
        if (_mainMenuActive) return;

        ApplyContentScale(window);
    }

    /// <summary>
    /// Called from ModConfigBridge slider callback for immediate visual feedback.
    /// </summary>
    public static void RefreshNow()
    {
        if (_applying) return;

        var window = (Engine.GetMainLoop() as SceneTree)?.Root;
        if (window == null) return;

        ApplyContentScale(window);
    }

    /// <summary>
    /// Called when the main menu is entered or BEFORE returning to main menu.
    /// Restores the game's base ContentScaleSize and removes all counter-scales.
    /// Must be called early (before scene swap) to avoid crashes.
    /// </summary>
    public static void OnMainMenuEntered()
    {
        _mainMenuActive = true;
        _inCombat = false;
        Log.Debug("[UiScale] Main menu entered → suspending content scaling.");

        // Remove hand counter-scale (combat nodes are about to be freed).
        RestoreHandCounterScale();
        // Remove room counter-scales (room nodes are about to be freed).
        ClearRoomCounterScales();
        // Remove ancient background compensation tracking (event nodes are about to be freed).
        ClearAncientBackgroundCompensationTracking();
        if (_lastAppliedScaleSize == Vector2I.Zero) return;

        var window = (Engine.GetMainLoop() as SceneTree)?.Root;
        if (window == null || _baseContentScaleSize == Vector2I.Zero) return;

        _applying = true;
        try
        {
            window.ContentScaleSize = _baseContentScaleSize;
            _lastAppliedScaleSize = Vector2I.Zero;
            Log.Debug($"[UiScale] Restored base for main menu: {_baseContentScaleSize}");
        }
        finally
        {
            _applying = false;
        }
    }

    /// <summary>
    /// Called when a run starts (NGlobalUi.Initialize fires).
    /// Applies ContentScaleSize immediately so every room and screen that loads
    /// during the run sees the already-reduced canvas in its _Ready.
    /// GlobalUI (TopBar, pause menu, map, smithing, deck view) stays scaled.
    /// Non-combat room roots are separately counter-scaled in their own _Ready.
    /// Decompiled reference: NGlobalUi.Initialize is called once at run start.
    /// </summary>
    public static void OnMainMenuExited()
    {
        _mainMenuActive = false;
        Log.Debug("[UiScale] Run started → applying run-wide content scaling.");

        var window = (Engine.GetMainLoop() as SceneTree)?.Root;
        if (window != null) ApplyContentScale(window);
    }

    /// <summary>
    /// Called when the combat room enters the tree (_EnterTree, before _Ready).
    /// ContentScaleSize is already applied from run start. Sets _inCombat = true
    /// so GetCreatureInverseFactor() returns the correct value when NCombatRoom._Ready
    /// calls AdjustCreatureScaleForAspectRatio() at line 174 (direct call, not SizeChanged).
    /// </summary>
    public static void OnCombatEntered()
    {
        _inCombat = true;
        Log.Debug("[UiScale] Combat entered → creature/hand counter-scaling enabled.");
    }

    /// <summary>
    /// Called when the combat room exits the tree (room transition).
    /// ContentScaleSize stays reduced for the whole run — the next room will
    /// counter-scale its own root in _Ready if it's a non-combat room.
    /// </summary>
    public static void OnCombatExited()
    {
        _inCombat = false;
        RestoreHandCounterScale();
        Log.Debug("[UiScale] Combat exited → cleared hand counter-scale tracking.");
    }

    // ── Non-combat room root counter-scaling ──
    // ContentScaleSize is active for the whole run, which zooms non-combat room content.
    // We counter-scale the room root from the virtual canvas center by 1/uiScale so
    // backgrounds and in-room UI render at the same physical size as vanilla.
    // GlobalUI lives in a separate scene-tree branch and is NOT affected. ✓
    //
    // Called from Harmony _Ready postfixes on:
    //   NMerchantRoom, NEventRoom, NRestSiteRoom, NTreasureRoom
    //
    // PivotOffset = Size/2 uses the room root's size, which equals the virtual canvas
    // size because the room root is full-rect anchored (anchors_preset=15). Deferred
    // call is used because Size may be (0,0) until the layout pass completes.

    public static void ApplyNonCombatRoomCounterScale(Control roomRoot)
    {
        if (!GodotObject.IsInstanceValid(roomRoot)) return;
        if (!TapTheSpireConfig.Current.EnableUiScaling) return;

        var scale = Math.Clamp(TapTheSpireConfig.Current.UiScale, 0.5f, 1.5f);
        if (Math.Abs(scale - 1.0f) < 0.01f) return;

        var inverse = 1f / scale;

        // Deferred: Size is (0,0) at the time _Ready fires before the layout pass.
        Callable.From(() =>
        {
            if (!GodotObject.IsInstanceValid(roomRoot)) return;
            roomRoot.PivotOffset = roomRoot.Size / 2;
            roomRoot.Scale = new Vector2(inverse, inverse);
            Log.Debug($"[UiScale] Non-combat room root counter-scaled: {roomRoot.Name} " +
                      $"size={roomRoot.Size} pivot={roomRoot.PivotOffset} scale={inverse:F3}");

            // Ancient-only fix:
            // NAncientBgContainer computes vanilla Position in OnWindowChange.
            // With center-pivot room counter-scale, it gets a constant down-right
            // shift by (uiScale-1) * roomPivot in physical space.
            // Compensate only NAncientBgContainer so normal event UI stays untouched.
            if (roomRoot is NEventRoom)
            {
                ApplyAncientBackgroundCompensationForEventRoom(roomRoot);
                Callable.From(() =>
                {
                    if (!GodotObject.IsInstanceValid(roomRoot)) return;
                    ApplyAncientBackgroundCompensationForEventRoom(roomRoot);
                }).CallDeferred();
            }
        }).CallDeferred();
    }

    public static void ApplyAncientBackgroundPositionCompensation(Control ancientBgContainer, bool captureVanilla = false)
    {
        if (!GodotObject.IsInstanceValid(ancientBgContainer)) return;

        var id = ancientBgContainer.GetInstanceId();
        if (captureVanilla || !_ancientBgVanillaPositions.ContainsKey(id))
            _ancientBgVanillaPositions[id] = (ancientBgContainer, ancientBgContainer.Position);

        if (!_ancientBgVanillaPositions.TryGetValue(id, out var data)) return;
        var (container, vanillaPosition) = data;
        if (container == null || !GodotObject.IsInstanceValid(container))
        {
            _ancientBgVanillaPositions.Remove(id);
            return;
        }

        if (!TapTheSpireConfig.Current.EnableUiScaling)
        {
            container.Position = vanillaPosition;
            return;
        }

        var uiScale = Math.Clamp(TapTheSpireConfig.Current.UiScale, 0.5f, 1.5f);
        if (Math.Abs(uiScale - 1.0f) < 0.01f)
        {
            container.Position = vanillaPosition;
            return;
        }

        var eventRoom = FindEventRoomAncestor(container);
        if (eventRoom == null || !GodotObject.IsInstanceValid(eventRoom))
            return;

        var roomScale = eventRoom.Scale;
        if (Math.Abs(roomScale.X) < 0.001f || Math.Abs(roomScale.Y) < 0.001f)
            return;
        if (Math.Abs(roomScale.X - 1f) < 0.01f && Math.Abs(roomScale.Y - 1f) < 0.01f)
        {
            container.Position = vanillaPosition;
            return;
        }

        var roomPivot = eventRoom.PivotOffset;
        var inverseRoomScale = new Vector2(1f / roomScale.X, 1f / roomScale.Y);
        var pivotShift = new Vector2(
            (inverseRoomScale.X - 1f) * roomPivot.X,
            (inverseRoomScale.Y - 1f) * roomPivot.Y
        );

        container.Position = vanillaPosition - pivotShift;
        Log.Debug($"[UiScale] Ancient background compensated: {container.Name} " +
                  $"roomScale={roomScale} vanillaPos={vanillaPosition} compensatedPos={container.Position}");
    }

    // ── Merchant SlotsContainer (carpet) scaling ──
    // The MerchantRoom root is counter-scaled by 1/uiScale, so the carpet appears
    // at vanilla size. Applying scale=uiScale here on the SlotsContainer cancels
    // the inherited counter-scale, making the carpet appear s× vanilla physically
    // — the same "bigger" effect that ContentScaleSize provides for GlobalUI.
    //
    // PivotOffset.Y = 0 (scale from top edge) so the open animation's target
    // Position.Y=80 stays valid and the carpet grows downward. The MerchantScrollService
    // RecalculateLimits uses the visual height (Size.Y * Scale.Y) to compute the
    // correct scroll limit for the larger carpet.
    //
    // Decompiled reference: NMerchantInventory._Ready → _slotsContainer = "%SlotsContainer"
    //   NMerchantInventory.Open → animates Position.Y to 80f (const _openPosition)

    public static void ApplyMerchantSlotsContainerScale(Control slotsContainer)
    {
        if (!GodotObject.IsInstanceValid(slotsContainer)) return;
        if (!TapTheSpireConfig.Current.EnableUiScaling) return;

        var scale = Math.Clamp(TapTheSpireConfig.Current.UiScale, 0.5f, 1.5f);
        if (Math.Abs(scale - 1.0f) < 0.01f) return;

        Callable.From(() =>
        {
            if (!GodotObject.IsInstanceValid(slotsContainer)) return;
            // PivotOffset.Y=0: scale from top so the open Y=80 is preserved and
            // overflow grows downward — compatible with MerchantScrollService.
            slotsContainer.PivotOffset = new Vector2(slotsContainer.Size.X / 2f, 0f);
            slotsContainer.Scale = new Vector2(scale, scale);
            // Compensate hidden position: at Y=-1000 with scale>1 the carpet's
            // scaled bottom intrudes into the viewport. Move to -(Size.Y*scale)-10
            // so the visual bottom is just off-screen. Open() and Close() patches
            // maintain this invariant around animations.
            var hiddenY = -(slotsContainer.Size.Y * scale) - 10f;
            slotsContainer.Position = new Vector2(slotsContainer.Position.X, hiddenY);
            Log.Debug($"[UiScale] Merchant SlotsContainer scaled: size={slotsContainer.Size} " +
                      $"pivot={slotsContainer.PivotOffset} scale={scale:F3} hiddenY={hiddenY:F0}");
        }).CallDeferred();
    }

    // ── ContentScaleSize application ──

    private static void ApplyContentScale(Window window)
    {
        if (_baseContentScaleSize == Vector2I.Zero) return;
        if (_mainMenuActive) return;
        // ContentScaleSize is active for the entire run (set at OnMainMenuExited).

        if (!TapTheSpireConfig.Current.EnableUiScaling)
        {
            // Feature disabled → restore base if we had applied a mod scale.
            if (_lastAppliedScaleSize != Vector2I.Zero)
            {
                _applying = true;
                try
                {
                    window.ContentScaleSize = _baseContentScaleSize;
                    _lastAppliedScaleSize = Vector2I.Zero;
                    Log.Debug($"[UiScale] Disabled → restored base: {_baseContentScaleSize}");
                }
                finally
                {
                    _applying = false;
                }
            }
            return;
        }

        var scale = Math.Clamp(TapTheSpireConfig.Current.UiScale, 0.5f, 1.5f);

        // Scale ≈ 1.0 → no modification needed.
        if (Math.Abs(scale - 1.0f) < 0.01f)
        {
            if (_lastAppliedScaleSize != Vector2I.Zero)
            {
                _applying = true;
                try
                {
                    window.ContentScaleSize = _baseContentScaleSize;
                    _lastAppliedScaleSize = Vector2I.Zero;
                }
                finally
                {
                    _applying = false;
                }
            }
            return;
        }

        // Dividing the virtual canvas makes everything appear larger on screen.
        // scale > 1 → smaller virtual canvas → bigger UI elements.
        var newSize = new Vector2I(
            (int)(_baseContentScaleSize.X / scale),
            (int)(_baseContentScaleSize.Y / scale)
        );

        if (window.ContentScaleSize != newSize)
        {
            _applying = true;
            try
            {
                window.ContentScaleSize = newSize;
                _lastAppliedScaleSize = newSize;
                Log.Debug($"[UiScale] Applied: base={_baseContentScaleSize} scale={scale:F2} → {newSize}");
            }
            finally
            {
                _applying = false;
            }
        }
        else if (_lastAppliedScaleSize == Vector2I.Zero)
        {
            _lastAppliedScaleSize = newSize;
        }

        // Apply inverse scale to the hand so cards stay at vanilla apparent size.
        ApplyHandCounterScale();

        // Apply inverse scale to non-combat room containers (merchant bg, rest site bg).
        ApplyAllRoomCounterScales();
    }

    // ── Counter-scaling for combat nodes ──
    // ContentScaleSize affects everything globally. To keep specific elements at
    // their vanilla apparent size, targeted counter-scaling is applied:
    //
    // Non-combat room roots (NMerchantRoom, NEventRoom, NRestSiteRoom, NTreasureRoom):
    //   Counter-scaled in _Ready postfix via ApplyNonCombatRoomCounterScale (above).
    //   Room root is full-rect Control (anchors_preset=15). Scale from canvas center
    //   (PivotOffset = Size/2) by 1/uiScale exactly recovers vanilla physical positions.
    //
    // Creatures (AllyContainer, EnemyContainer):
    //   Handled by Harmony postfix on NCombatRoom.AdjustCreatureScaleForAspectRatio.
    //   Vanilla calls this method directly in _Ready (line 174) AND on SizeChanged.
    //   Since ContentScaleSize is already set at run start, it fires via _Ready's
    //   direct call — no SizeChanged needed. _inCombat must be true at that point.
    //
    // Hand cards (CardHolderContainer):
    //   Counter-scaled here. Applied from CombatRoomSetUpScalePatch.
    //
    // InspectRelicScreen Popup / RewardsScreen Rewards:
    //   Registered via RegisterRoomCounterScale in _Ready postfix. Counter-scaled
    //   for the whole run (ContentScaleSize always active during run).

    /// <summary>
    /// Returns the inverse scale factor for creature counter-scaling.
    /// Called by the Harmony postfix on NCombatRoom.AdjustCreatureScaleForAspectRatio.
    /// Returns 1.0 if not in combat, scaling is disabled, or scale ≈ 1.0.
    /// </summary>
    public static float GetCreatureInverseFactor()
    {
        if (!_inCombat) return 1f; // only counter-scale during combat
        if (!TapTheSpireConfig.Current.EnableUiScaling) return 1f;

        var scale = Math.Clamp(TapTheSpireConfig.Current.UiScale, 0.5f, 1.5f);
        if (Math.Abs(scale - 1.0f) < 0.01f) return 1f;

        return 1f / scale;
    }

    /// <summary>
    /// Apply inverse scale to CardHolderContainer so hand cards stay at vanilla
    /// apparent size. Called after ContentScaleSize is applied.
    /// Safe to call repeatedly (idempotent).
    /// </summary>
    private static void ApplyHandCounterScale()
    {
        if (!TapTheSpireConfig.Current.EnableUiScaling)
        {
            RestoreHandCounterScale();
            return;
        }

        var scale = Math.Clamp(TapTheSpireConfig.Current.UiScale, 0.5f, 1.5f);
        if (Math.Abs(scale - 1.0f) < 0.01f)
        {
            RestoreHandCounterScale();
            return;
        }

        var inverse = 1f / scale;

        var combatRoom = NCombatRoom.Instance;
        if (combatRoom == null || !GodotObject.IsInstanceValid(combatRoom)) return;

        var hand = combatRoom.Ui?.Hand;
        if (hand == null || !GodotObject.IsInstanceValid(hand)) return;

        var container = hand.CardHolderContainer;
        if (container == null || !GodotObject.IsInstanceValid(container)) return;

        var id = container.GetInstanceId();

        // Capture original scale on first encounter
        if (!_handCounterScaleOriginals.ContainsKey(id))
            _handCounterScaleOriginals[id] = container.Scale;

        var orig = _handCounterScaleOriginals[id];
        container.Scale = orig * inverse;

        Log.Debug($"[UiScale] Hand CardHolderContainer counter-scale: orig={orig} inverse={inverse:F3} → {container.Scale}");
    }

    /// <summary>
    /// Restore CardHolderContainer to its original Scale.
    /// Called when disabling scaling, resetting to 1.0, or leaving combat.
    /// </summary>
    private static void RestoreHandCounterScale()
    {
        foreach (var kvp in _handCounterScaleOriginals)
        {
            try
            {
                // Try to find the node and restore — it may already be freed.
                // Godot doesn't expose InstanceId→Node lookup, so we just
                // clean up tracking. The node will reset when the scene reloads.
            }
            catch { /* node already freed */ }
        }

        if (_handCounterScaleOriginals.Count > 0)
        {
            _handCounterScaleOriginals.Clear();
            Log.Debug("[UiScale] Cleared hand counter-scale tracking.");
        }
    }

    private static Control? GetChildByName(Node parent, string uniqueName)
    {
        try
        {
            var node = parent.GetNodeOrNull("%" + uniqueName) ?? parent.GetNodeOrNull(uniqueName);
            if (node is Control ctrl && GodotObject.IsInstanceValid(ctrl))
                return ctrl;
        }
        catch { /* node not found */ }
        return null;
    }

    private static NEventRoom? FindEventRoomAncestor(Node start)
    {
        Node? current = start;
        while (current != null)
        {
            if (current is NEventRoom room && GodotObject.IsInstanceValid(room))
                return room;
            current = current.GetParent();
        }
        return null;
    }

    private static void ApplyAncientBackgroundCompensationForEventRoom(Node root)
    {
        if (!GodotObject.IsInstanceValid(root)) return;

        if (root is NAncientBgContainer ancientBgContainer && GodotObject.IsInstanceValid(ancientBgContainer))
            ApplyAncientBackgroundPositionCompensation(ancientBgContainer);

        foreach (Node child in root.GetChildren())
            ApplyAncientBackgroundCompensationForEventRoom(child);
    }

    private static void ClearAncientBackgroundCompensationTracking()
    {
        if (_ancientBgVanillaPositions.Count == 0) return;

        var dead = new List<ulong>();
        foreach (var kvp in _ancientBgVanillaPositions)
        {
            var id = kvp.Key;
            var (container, vanillaPosition) = kvp.Value;
            if (container == null || !GodotObject.IsInstanceValid(container))
            {
                dead.Add(id);
                continue;
            }

            container.Position = vanillaPosition;
            dead.Add(id);
        }

        foreach (var id in dead)
            _ancientBgVanillaPositions.Remove(id);
    }

    // ── Room counter-scaling for non-combat rooms ──
    // Merchant room: SceneContainer holds BgContainer + CharacterContainer + MerchantButton.
    // Rest site: BgContainer holds background + character slots.
    // These containers should stay at vanilla apparent size when ContentScaleSize is modified.
    //
    // Decompiled references:
    //   NMerchantRoom: scene has SceneContainer as direct child (no unique name prefix).
    //   NRestSiteRoom: BgContainer accessed via GetNode<Control>("BgContainer").
    //
    // Called from Harmony postfixes on each room's _Ready. The container is registered
    // and counter-scaled whenever ContentScaleSize is applied or slider changes.

    /// <summary>
    /// Register a room scene container for counter-scaling. Called from room _Ready postfixes.
    /// Applies the current inverse factor immediately if scaling is active.
    /// </summary>
    public static void RegisterRoomCounterScale(Control container)
    {
        if (container == null || !GodotObject.IsInstanceValid(container)) return;

        var id = container.GetInstanceId();
        if (!_roomCounterScales.ContainsKey(id))
        {
            _roomCounterScales[id] = (container, container.Scale);
            Log.Debug($"[UiScale] Registered room container for counter-scale: {container.Name} origScale={container.Scale}");
        }

        ApplyRoomCounterScale(id);

        // Defer a second application so full-rect / anchor-sized nodes whose Size is (0,0)
        // at _Ready time (because the layout pass hasn't run yet) get their PivotOffset
        // centred correctly one frame later.
        Callable.From(() => ApplyRoomCounterScale(id)).CallDeferred();
    }

    /// <summary>
    /// Re-apply inverse scale to all tracked room containers.
    /// Called after ContentScaleSize changes or slider moves.
    /// </summary>
    private static void ApplyAllRoomCounterScales()
    {
        if (_roomCounterScales.Count == 0) return;

        var dead = new List<ulong>();
        foreach (var id in _roomCounterScales.Keys)
        {
            if (!ApplyRoomCounterScale(id))
                dead.Add(id);
        }

        foreach (var id in dead)
            _roomCounterScales.Remove(id);
    }

    /// <summary>
    /// Apply inverse scale to a single room container. Returns false if the node is dead.
    /// </summary>
    private static bool ApplyRoomCounterScale(ulong id)
    {
        if (!_roomCounterScales.TryGetValue(id, out var data)) return false;

        var (container, origScale) = data;
        if (container == null || !GodotObject.IsInstanceValid(container)) return false;

        if (!TapTheSpireConfig.Current.EnableUiScaling)
        {
            container.Scale = origScale;
            return true;
        }

        var scale = Math.Clamp(TapTheSpireConfig.Current.UiScale, 0.5f, 1.5f);
        if (Math.Abs(scale - 1.0f) < 0.01f)
        {
            container.Scale = origScale;
            return true;
        }

        var inverse = 1f / scale;
        // PivotOffset MUST be set before Scale — Godot applies Scale using
        // the CURRENT PivotOffset, so setting it afterwards has no effect.
        container.PivotOffset = container.Size / 2;
        container.Scale = origScale * inverse;

        return true;
    }

    /// <summary>
    /// Restore all tracked overlay containers to their original Scale.
    /// Called on combat exit — nodes survive but ContentScaleSize returns to vanilla.
    /// Does NOT clear the dictionary; registrations persist for the next combat.
    /// </summary>
    private static void RestoreAllRoomCounterScales()
    {
        foreach (var (container, origScale) in _roomCounterScales.Values)
        {
            try
            {
                if (container != null && GodotObject.IsInstanceValid(container))
                {
                    container.Scale = origScale;
                    container.PivotOffset = Vector2.Zero;
                }
            }
            catch { /* node already freed */ }
        }
        if (_roomCounterScales.Count > 0)
            Log.Debug($"[UiScale] Restored {_roomCounterScales.Count} overlay counter-scales to original.");
    }

    /// <summary>
    /// Clear all room counter-scale tracking. Called on main menu entry
    /// when room nodes are about to be freed.
    /// </summary>
    private static void ClearRoomCounterScales()
    {
        if (_roomCounterScales.Count > 0)
        {
            RestoreAllRoomCounterScales();
            _roomCounterScales.Clear();
            Log.Debug("[UiScale] Cleared overlay counter-scale tracking.");
        }
    }
}
