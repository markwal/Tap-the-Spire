using System;
using System.Collections.Generic;
using Godot;
using MegaCrit.Sts2.Core.Nodes.Combat;
using TapTheSpire.Config;

namespace TapTheSpire.Services;

/// <summary>
/// Applies safe-area insets (left/right margins) to TopBar, RelicInventory,
/// and combat pile buttons. Prevents UI from being hidden behind
/// notches or curved screen edges on phones / handhelds.
///
/// Uses OffsetLeft / OffsetRight (Shrink mode) on full-width containers,
/// and simple X position shift (ShiftRight mode) on left-anchored containers.
/// Combat piles use direct _showPosition/_hidePosition adjustment.
///
/// Never modifies Window.ContentScaleSize — game manages that.
/// </summary>
internal static class SafeAreaService
{
    private enum Mode { Shrink, ShiftRight }

    // Cache original offsets by node InstanceId so we can restore and detect game resets.
    private static readonly Dictionary<ulong, (float left, float right)> _originalOffsets = new();
    private static readonly Dictionary<ulong, (float left, float right)> _lastApplied = new();

    // Combat pile tracking: original vanilla positions + direction (+1 = shift right, -1 = shift left).
    // Keyed by Godot InstanceId. Allows live updates when margin slider changes.
    private static readonly Dictionary<ulong, PileData> _pileData = new();

    private readonly struct PileData
    {
        public readonly NCombatCardPile Pile;
        public readonly Vector2 OrigShow;
        public readonly Vector2 OrigHide;
        public readonly float Direction; // +1 = right (draw), -1 = left (discard/exhaust)

        public PileData(NCombatCardPile pile, Vector2 origShow, Vector2 origHide, float direction)
        {
            Pile = pile;
            OrigShow = origShow;
            OrigHide = origHide;
            Direction = direction;
        }
    }

    /// <summary>
    /// Called from Harmony postfixes on pile SetAnimInOutPositions.
    /// Captures vanilla positions and applies current margin.
    /// direction: +1 for draw pile (shift right), -1 for discard/exhaust (shift left).
    /// </summary>
    public static void RegisterPileMargin(NCombatCardPile pile, float direction)
    {
        if (pile == null || !GodotObject.IsInstanceValid(pile)) return;

        var id = pile.GetInstanceId();
        // Capture vanilla positions BEFORE we modify them.
        _pileData[id] = new PileData(pile, pile._showPosition, pile._hidePosition, direction);
        ApplyPileMargin(id);
    }

    private static void ApplyPileMargin(ulong id)
    {
        if (!_pileData.TryGetValue(id, out var data)) return;
        if (!GodotObject.IsInstanceValid(data.Pile)) { _pileData.Remove(id); return; }

        float margin = TapTheSpireConfig.Current.SafeAreaMargin;
        var offset = new Vector2(data.Direction * margin, 0f);

        if (margin <= 0f)
        {
            data.Pile._showPosition = data.OrigShow;
            data.Pile._hidePosition = data.OrigHide;
        }
        else
        {
            data.Pile._showPosition = data.OrigShow + offset;
            data.Pile._hidePosition = data.OrigHide + offset;
        }

        // Update current Position to match show position (piles are visible during combat).
        data.Pile.Position = data.Pile._showPosition;

        Log.Debug($"  Pile {data.Pile.Name} margin: dir={data.Direction:+0;-0} show={data.Pile._showPosition} hide={data.Pile._hidePosition}");
    }

    private static void ApplyAllPileMargins()
    {
        var deadIds = new List<ulong>();
        foreach (var kvp in _pileData)
        {
            if (!GodotObject.IsInstanceValid(kvp.Value.Pile))
            {
                deadIds.Add(kvp.Key);
                continue;
            }
            ApplyPileMargin(kvp.Key);
        }
        foreach (var id in deadIds)
            _pileData.Remove(id);
    }

    /// <summary>
    /// Apply safe-area margins to all known UI containers and combat piles.
    /// Safe to call repeatedly (idempotent).
    /// </summary>
    public static void ApplyAll()
    {
        float margin = TapTheSpireConfig.Current.SafeAreaMargin;

        Log.Debug($"SafeArea.ApplyAll: margin={margin:F0}px");

        // TopBar — shrink from both sides
        var topBar = GetTopBar();
        if (topBar != null)
        {
            ApplyToControl(topBar, margin, Mode.Shrink);
            Log.Debug($"  TopBar applied (Shrink). OffsetL={topBar.OffsetLeft:F0} OffsetR={topBar.OffsetRight:F0}");
        }

        // RelicInventory — shift right (left-anchored FlowContainer)
        var relics = GetRelicInventory();
        if (relics != null)
        {
            ApplyToControl(relics, margin, Mode.ShiftRight);
            Log.Debug($"  RelicInventory applied (ShiftRight). OffsetL={relics.OffsetLeft:F0} OffsetR={relics.OffsetRight:F0}");
        }

        // Combat piles — re-apply tracked pile margins for live slider updates.
        ApplyAllPileMargins();
    }

    /// <summary>
    /// Clear all cached offsets. Called on scene transitions that
    /// destroy the nodes (main menu return, etc.).
    /// </summary>
    public static void ResetCache()
    {
        _originalOffsets.Clear();
        _lastApplied.Clear();
        _pileData.Clear();
    }

    // ── Per-control application ──

    private static void ApplyToControl(Control control, float margin, Mode mode)
    {
        var id = control.GetInstanceId();

        // Margin 0 → restore originals if we changed them
        if (margin <= 0f)
        {
            if (_originalOffsets.TryGetValue(id, out var orig))
            {
                control.OffsetLeft = orig.left;
                control.OffsetRight = orig.right;
                _originalOffsets.Remove(id);
            }
            _lastApplied.Remove(id);
            return;
        }

        // First encounter → cache original offsets
        if (!_originalOffsets.ContainsKey(id))
            _originalOffsets[id] = (control.OffsetLeft, control.OffsetRight);

        var origOffsets = _originalOffsets[id];

        // Detect if the game reset offsets externally (not our last apply)
        if (_lastApplied.TryGetValue(id, out var lastApplied))
        {
            if (Math.Abs(control.OffsetLeft - lastApplied.left) > 2f ||
                Math.Abs(control.OffsetRight - lastApplied.right) > 2f)
            {
                // Game changed offsets → re-capture as new originals
                _originalOffsets[id] = (control.OffsetLeft, control.OffsetRight);
                origOffsets = _originalOffsets[id];
            }
        }

        float newLeft, newRight;
        if (mode == Mode.Shrink)
        {
            newLeft = origOffsets.left + margin;
            newRight = origOffsets.right - margin;
        }
        else // ShiftRight
        {
            newLeft = origOffsets.left + margin;
            newRight = origOffsets.right + margin;
        }

        control.OffsetLeft = newLeft;
        control.OffsetRight = newRight;
        _lastApplied[id] = (newLeft, newRight);
    }

    // ── Node accessors (null-safe) ──

    private static Control? GetTopBar()
    {
        try
        {
            var tb = MegaCrit.Sts2.Core.Nodes.NRun.Instance?.GlobalUi?.TopBar;
            return tb != null && GodotObject.IsInstanceValid(tb) ? tb : null;
        }
        catch { return null; }
    }

    private static Control? GetRelicInventory()
    {
        try
        {
            var ri = MegaCrit.Sts2.Core.Nodes.NRun.Instance?.GlobalUi?.RelicInventory;
            return ri != null && GodotObject.IsInstanceValid(ri) ? ri : null;
        }
        catch { return null; }
    }
}
