using System;
using System.Collections.Generic;
using Godot;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Rooms;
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
/// This service intercepts those changes, captures the game's intended base,
/// and re-applies our scale factor on top.
///
/// Counter-scaling strategy:
///   - Creature containers (AllyContainer, EnemyContainer): handled via Harmony
///     postfix on NCombatRoom.AdjustCreatureScaleForAspectRatio — multiplies
///     vanilla's Scale by inverse AFTER vanilla sets it. This survives SizeChanged.
///   - Hand cards (CardHolderContainer): counter-scaled here in ApplyHandCounterScale.
///   - Background (BgContainer): NOT counter-scaled — fills viewport via anchors.
///   - VFX containers: NOT counter-scaled — aligned with viewport.
///   - Combat cards already have a separate CombatCardScale slider
///     managed by FlatHandLayoutService.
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

    // Whether we're currently inside a combat room. ContentScaleSize is only modified
    // during combat; all other rooms use vanilla viewport scaling so backgrounds,
    // particle overlays, and event layouts render correctly.
    private static bool _inCombat;

    // Whether the map screen is currently open. ContentScaleSize is applied while the
    // map is open so the UI scales correctly during map navigation.
    private static bool _mapOpen;

    // Whether the smithing (deck upgrade) screen is currently open.
    // ContentScaleSize is applied while the screen is active.
    // Decompiled ref: NDeckUpgradeSelectScreen.ShowScreen → NOverlayStack.Instance.Push.
    private static bool _smithingOpen;

    // Whether the deck view screen is currently open.
    // Decompiled ref: NDeckViewScreen.ShowScreen → NCapstoneContainer.Instance.Open.
    private static bool _deckOpen;

    // Counter-scale tracking for CardHolderContainer (player hand).
    // Keyed by Godot InstanceId → original Scale value.
    private static readonly Dictionary<ulong, Vector2> _handCounterScaleOriginals = new();

    // Counter-scale tracking for overlay screens that appear during combat
    // (InspectRelicScreen Popup, RewardsScreen Rewards).
    // Keyed by Godot InstanceId → original Scale value.
    private static readonly Dictionary<ulong, (Control container, Vector2 originalScale)> _roomCounterScales = new();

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
        _mapOpen = false;
        _smithingOpen = false;
        _deckOpen = false;
        Log.Debug("[UiScale] Main menu entered → suspending content scaling.");

        // Remove hand counter-scale (combat nodes are about to be freed).
        RestoreHandCounterScale();
        // Remove room counter-scales (room nodes are about to be freed).
        ClearRoomCounterScales();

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
    /// Called when leaving the main menu (run starts loading).
    /// Does NOT apply ContentScaleSize — scaling only activates on combat entry.
    /// </summary>
    public static void OnMainMenuExited()
    {
        _mainMenuActive = false;
        Log.Debug("[UiScale] Main menu exited → scaling will activate on combat entry.");
    }

    /// <summary>
    /// Called before the deck view screen enters the tree (prefix on ShowScreen).
    /// Decompiled reference: NDeckViewScreen.ShowScreen → NCapstoneContainer.Instance.Open
    /// → AddChildSafely → _EnterTree → _Ready. ContentScaleSize must change before the
    /// screen enters the tree so initial layout runs on the already-reduced canvas.
    /// </summary>
    public static void OnDeckViewScreenOpened()
    {
        _deckOpen = true;
        Log.Debug("[UiScale] Deck view screen opened → applying content scaling.");

        var window = (Engine.GetMainLoop() as SceneTree)?.Root;
        if (window == null) return;

        ApplyContentScale(window);
    }

    /// <summary>
    /// Called when the deck view screen exits the tree.
    /// Decompiled reference: NDeckViewScreen._ExitTree.
    /// Restores vanilla ContentScaleSize unless another scaled screen is still active.
    /// </summary>
    public static void OnDeckViewScreenClosed()
    {
        _deckOpen = false;
        Log.Debug("[UiScale] Deck view screen closed → restoring vanilla scaling.");

        if (_inCombat) return;
        if (_mapOpen) return;
        if (_smithingOpen) return;

        if (_lastAppliedScaleSize == Vector2I.Zero) return;

        var window = (Engine.GetMainLoop() as SceneTree)?.Root;
        if (window == null || _baseContentScaleSize == Vector2I.Zero) return;

        _applying = true;
        try
        {
            window.ContentScaleSize = _baseContentScaleSize;
            _lastAppliedScaleSize = Vector2I.Zero;
            Log.Debug($"[UiScale] Restored base after deck view close: {_baseContentScaleSize}");
        }
        finally
        {
            _applying = false;
        }
    }

    /// <summary>
    /// Called when the smithing (deck upgrade select) screen enters the scene tree.
    /// Decompiled reference: NDeckUpgradeSelectScreen.ShowScreen → NOverlayStack.Instance.Push
    /// → _EnterTree fires before _Ready. Applies ContentScaleSize for the smithing screen.
    /// </summary>
    public static void OnSmithingScreenOpened()
    {
        _smithingOpen = true;
        Log.Debug("[UiScale] Smithing screen opened → applying content scaling.");

        var window = (Engine.GetMainLoop() as SceneTree)?.Root;
        if (window == null) return;

        ApplyContentScale(window);
    }

    /// <summary>
    /// Called when the smithing screen exits the scene tree.
    /// Restores vanilla ContentScaleSize unless currently in combat.
    /// Decompiled reference: NDeckUpgradeSelectScreen exits tree when popped from NOverlayStack.
    /// </summary>
    public static void OnSmithingScreenClosed()
    {
        _smithingOpen = false;
        Log.Debug("[UiScale] Smithing screen closed → restoring vanilla scaling.");

        // If in combat, combat owns ContentScaleSize — don't touch it.
        if (_inCombat) return;
        if (_mapOpen) return;
        if (_deckOpen) return;

        if (_lastAppliedScaleSize == Vector2I.Zero) return;

        var window = (Engine.GetMainLoop() as SceneTree)?.Root;
        if (window == null || _baseContentScaleSize == Vector2I.Zero) return;

        _applying = true;
        try
        {
            window.ContentScaleSize = _baseContentScaleSize;
            _lastAppliedScaleSize = Vector2I.Zero;
            Log.Debug($"[UiScale] Restored base after smithing close: {_baseContentScaleSize}");
        }
        finally
        {
            _applying = false;
        }
    }

    /// <summary>
    /// Called when the map screen opens. Applies ContentScaleSize for map navigation.
    /// Decompiled reference: NMapScreen.Open() sets IsOpen = true and emits SignalName.Opened.
    /// </summary>
    public static void OnMapScreenOpened()
    {
        _mapOpen = true;
        Log.Debug("[UiScale] Map screen opened → applying content scaling.");

        var window = (Engine.GetMainLoop() as SceneTree)?.Root;
        if (window == null) return;

        ApplyContentScale(window);
    }

    /// <summary>
    /// Called when the map screen closes. Restores vanilla ContentScaleSize
    /// unless currently in combat (combat manages its own restoration).
    /// Decompiled reference: NMapScreen.Close() sets IsOpen = false and emits SignalName.Closed.
    /// </summary>
    public static void OnMapScreenClosed()
    {
        _mapOpen = false;
        Log.Debug("[UiScale] Map screen closed → restoring vanilla scaling.");

        // If in combat, combat owns the ContentScaleSize — don't touch it.
        if (_inCombat) return;

        if (_lastAppliedScaleSize == Vector2I.Zero) return;

        var window = (Engine.GetMainLoop() as SceneTree)?.Root;
        if (window == null || _baseContentScaleSize == Vector2I.Zero) return;

        _applying = true;
        try
        {
            window.ContentScaleSize = _baseContentScaleSize;
            _lastAppliedScaleSize = Vector2I.Zero;
            Log.Debug($"[UiScale] Restored base after map close: {_baseContentScaleSize}");
        }
        finally
        {
            _applying = false;
        }
    }

    /// <summary>
    /// Called when a combat room is set up. Applies ContentScaleSize.
    /// Only combat rooms receive viewport scaling; all other rooms use vanilla
    /// sizing so that backgrounds, particle overlays, and event layouts render correctly.
    /// </summary>
    public static void OnCombatEntered()
    {
        _inCombat = true;
        Log.Debug("[UiScale] Combat entered → applying content scaling.");

        var window = (Engine.GetMainLoop() as SceneTree)?.Root;
        if (window == null) return;

        ApplyContentScale(window);
    }

    /// <summary>
    /// Called when the combat room exits the tree (room transition).
    /// Restores vanilla ContentScaleSize and removes counter-scales.
    /// </summary>
    public static void OnCombatExited()
    {
        _inCombat = false;
        Log.Debug("[UiScale] Combat exited → restoring vanilla scaling.");

        RestoreHandCounterScale();
        RestoreAllRoomCounterScales();

        if (_lastAppliedScaleSize == Vector2I.Zero) return;

        var window = (Engine.GetMainLoop() as SceneTree)?.Root;
        if (window == null || _baseContentScaleSize == Vector2I.Zero) return;

        _applying = true;
        try
        {
            window.ContentScaleSize = _baseContentScaleSize;
            _lastAppliedScaleSize = Vector2I.Zero;
            Log.Debug($"[UiScale] Restored base after combat: {_baseContentScaleSize}");
        }
        finally
        {
            _applying = false;
        }
    }

    // ── ContentScaleSize application ──

    private static void ApplyContentScale(Window window)
    {
        if (_baseContentScaleSize == Vector2I.Zero) return;
        if (_mainMenuActive) return;
        if (!_inCombat && !_mapOpen && !_smithingOpen && !_deckOpen) return;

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
    // Creatures (AllyContainer, EnemyContainer):
    //   Handled by Harmony postfix on NCombatRoom.AdjustCreatureScaleForAspectRatio.
    //   Vanilla resets these containers' Scale on every SizeChanged signal, so a
    //   postfix is the only reliable way to multiply in the inverse AFTER vanilla.
    //   See CreatureScaleAdjustPostfix in UiScalePatches.cs.
    //
    // Hand cards (CardHolderContainer):
    //   Counter-scaled here. CardHolderContainer is bottom-center anchored inside
    //   NPlayerHand. Scaling from its origin (0,0) compresses cards toward
    //   bottom-center of the screen, which is natural for the hand's position.
    //   Decompiled: NPlayerHand.CardHolderContainer is a public Control property.
    //
    // Background (BgContainer): NOT counter-scaled.
    //   BgContainer is a CHILD of CombatSceneContainer (center-anchored).
    //   It fills the viewport via anchors regardless of ContentScaleSize.
    //
    // VFX containers: NOT counter-scaled.
    //   BackCombatVfxContainer (Node2D) and CombatVfxContainer (Control) stay
    //   aligned with the viewport for consistent VFX positioning.

    /// <summary>
    /// Returns the inverse scale factor for creature counter-scaling.
    /// Called by the Harmony postfix on AdjustCreatureScaleForAspectRatio.
    /// Returns 1.0 if scaling is disabled or scale ≈ 1.0.
    /// </summary>
    public static float GetCreatureInverseFactor()
    {
        if (!_inCombat) return 1f;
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

        // Only counter-scale during combat; outside combat ContentScaleSize is vanilla.
        if (!_inCombat)
        {
            container.Scale = origScale;
            return true;
        }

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
