using System;
using System.Collections.Generic;
using Godot;
using TapTheSpire.Config;

namespace TapTheSpire.Services;

/// <summary>
/// Applies safe-area insets (left/right margins) to TopBar, RelicInventory,
/// and combat bottom-UI controls. Prevents UI from being hidden behind
/// notches or curved screen edges on phones / handhelds.
///
/// Uses OffsetLeft / OffsetRight (Shrink mode) on full-width containers,
/// and simple X position shift (ShiftRight mode) on left-anchored containers.
///
/// Never modifies Window.ContentScaleSize — game manages that.
/// </summary>
internal static class SafeAreaService
{
    private enum Mode { Shrink, ShiftRight }

    // Cache original offsets by node InstanceId so we can restore and detect game resets.
    private static readonly Dictionary<ulong, (float left, float right)> _originalOffsets = new();
    private static readonly Dictionary<ulong, (float left, float right)> _lastApplied = new();

    /// <summary>
    /// Apply safe-area margins to all known UI containers.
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

        // NOTE: NCombatUi is NOT adjusted here. Its children (EndTurnButton,
        // CombatPiles) position themselves with viewport-relative absolute coords.
        // Shifting NCombatUi offsets would break their positioning.
    }

    /// <summary>
    /// Clear all cached offsets. Called on scene transitions that
    /// destroy the nodes (main menu return, etc.).
    /// </summary>
    public static void ResetCache()
    {
        _originalOffsets.Clear();
        _lastApplied.Clear();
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
