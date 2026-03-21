using System;
using Godot;
using TapTheSpire.Config;

namespace TapTheSpire.Services;

/// <summary>
/// Scrollable merchant carpet service. Allows vertical scrolling of the
/// SlotsContainer inside NMerchantInventory when the carpet overflows the viewport.
///
/// Follows the same scroll pattern as the game's NMapScreen / ScrollHelper:
///   - Mouse wheel: ±40px per tick
///   - Pan gesture (two-finger touchpad/touchscreen): delta.Y × 50
///   - Touch drag: single finger with dead zone
///   - Smooth position update via direct Position.Y manipulation
///
/// Decompiled references:
///   NMerchantInventory._Ready: _slotsContainer = GetNode&lt;Control&gt;("%SlotsContainer")
///   NMerchantInventory.Open: animates _slotsContainer.Position.Y from -1000 → 80
///   NMerchantInventory.Close: animates _slotsContainer.Position.Y back to -1000
///   ScrollHelper.GetDragForScrollEvent: WheelUp=+40, WheelDown=-40, Pan=-delta.Y*50
/// </summary>
internal static class MerchantScrollService
{
    private static Control? _scrollTarget;
    private static float _scrollOffset;
    private static float _openY;
    private static float _scrollLimitBottom;

    // Touch drag state
    private static bool _isDragging;
    private static float _dragStartScreenY;
    private static float _scrollAtDragStart;
    private static bool _dragCommitted;
    private const float DragDeadZone = 12f;

    public static bool IsScrollActive => _scrollTarget != null;

    /// <summary>
    /// Enable scrolling on the SlotsContainer. Called from NMerchantInventory.Open postfix.
    /// </summary>
    /// <param name="container">The SlotsContainer Control whose Position.Y will be scrolled.</param>
    /// <param name="openPositionY">The target Y after the open animation (80f for merchant).</param>
    public static void EnableScroll(Control container, float openPositionY)
    {
        if (!TapTheSpireConfig.Current.EnableMerchantScroll) return;

        _scrollTarget = container;
        _openY = openPositionY;
        _scrollOffset = 0;
        _isDragging = false;
        _dragCommitted = false;

        RecalculateLimits();
        Log.Debug($"[MerchantScroll] Enabled: openY={openPositionY} size={container.Size} limit={_scrollLimitBottom:F0}");
    }

    /// <summary>
    /// Disable scrolling and reset state. Called from NMerchantInventory._ExitTree postfix.
    /// </summary>
    public static void DisableScroll()
    {
        if (_scrollTarget != null)
            Log.Debug("[MerchantScroll] Disabled.");
        _scrollTarget = null;
        _scrollOffset = 0;
        _isDragging = false;
        _dragCommitted = false;
    }

    private static void RecalculateLimits()
    {
        if (_scrollTarget == null) return;

        var viewportHeight = _scrollTarget.GetViewportRect().Size.Y;
        // Use visual (scaled) height. PivotOffset.Y=0 means the carpet scales
        // downward from openY, so visual bottom = openY + Size.Y * Scale.Y.
        var visualHeight = _scrollTarget.Size.Y * _scrollTarget.Scale.Y;
        var contentBottom = _openY + visualHeight;

        // How much content overflows below viewport bottom
        var overflow = contentBottom - viewportHeight;
        // Negative limit = scroll up to reveal bottom items; 60px bottom padding
        _scrollLimitBottom = overflow > 0 ? -(overflow + 60f) : 0;
    }

    /// <summary>
    /// Process input for scrolling. Called from NGame._Input postfix.
    /// Handles mouse wheel, pan gestures, and single-finger touch drag.
    /// </summary>
    public static void HandleInput(InputEvent inputEvent)
    {
        if (_scrollTarget == null) return;
        if (!TapTheSpireConfig.Current.EnableMerchantScroll) return;

        // Auto-cleanup if the node was freed or the inventory closed
        if (!GodotObject.IsInstanceValid(_scrollTarget))
        {
            DisableScroll();
            return;
        }

        // No overflow → nothing to scroll
        if (_scrollLimitBottom >= 0) return;

        // Wait for the open animation to finish before allowing scroll.
        // Tween animates position:y to _openY; once within 5px, scroll is active.
        if (_scrollOffset == 0 && Math.Abs(_scrollTarget.Position.Y - _openY) > 5f)
            return;

        // Detect if the close animation started (position moved far from expected)
        var expectedY = _openY + _scrollOffset;
        if (Math.Abs(_scrollTarget.Position.Y - expectedY) > 50f)
        {
            DisableScroll();
            return;
        }

        float delta = 0;

        // Mouse wheel (same values as game's ScrollHelper: ±40)
        if (inputEvent is InputEventMouseButton mb && mb.Pressed)
        {
            if (mb.ButtonIndex == MouseButton.WheelUp) delta = 40f;
            else if (mb.ButtonIndex == MouseButton.WheelDown) delta = -40f;
        }
        // Pan gesture (two-finger touchpad/touchscreen: -delta.Y × 50)
        else if (inputEvent is InputEventPanGesture pan)
        {
            delta = -pan.Delta.Y * 50f;
        }
        // Touch drag: single finger scroll with dead zone
        else if (inputEvent is InputEventScreenTouch touch)
        {
            if (touch.Pressed)
            {
                _isDragging = true;
                _dragCommitted = false;
                _dragStartScreenY = touch.Position.Y;
                _scrollAtDragStart = _scrollOffset;
            }
            else
            {
                _isDragging = false;
                _dragCommitted = false;
            }
            return;
        }
        else if (inputEvent is InputEventScreenDrag drag && _isDragging)
        {
            var dragDelta = drag.Position.Y - _dragStartScreenY;
            if (!_dragCommitted && Math.Abs(dragDelta) > DragDeadZone)
                _dragCommitted = true;

            if (_dragCommitted)
            {
                _scrollOffset = Mathf.Clamp(_scrollAtDragStart + dragDelta, _scrollLimitBottom, 0);
                ApplyScroll();
            }
            return;
        }

        if (Math.Abs(delta) > 0.1f)
        {
            _scrollOffset = Mathf.Clamp(_scrollOffset + delta, _scrollLimitBottom, 0);
            ApplyScroll();
        }
    }

    private static void ApplyScroll()
    {
        if (_scrollTarget != null && GodotObject.IsInstanceValid(_scrollTarget))
        {
            _scrollTarget.Position = new Vector2(_scrollTarget.Position.X, _openY + _scrollOffset);
        }
    }
}
