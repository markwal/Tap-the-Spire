using System.Collections.Generic;
using Godot;

namespace TapTheSpire.Services;

/// <summary>
/// Tracks double-tap state for confirmation actions (shop, events).
/// First tap on a control shows its tooltip; second tap within the time window executes the action.
/// </summary>
internal partial class DoubleTapConfirmService : Node
{
    private static DoubleTapConfirmService? _instance;
    public static DoubleTapConfirmService? Instance => _instance;

    private const ulong DoubleTapWindowMs = 800;

    // Maps Godot node instance ID → timestamp of last first-tap
    private readonly Dictionary<ulong, ulong> _lastTapTime = new();

    public static void EnsureInstalled()
    {
        if (_instance != null && IsInstanceValid(_instance))
            return;

        _instance = new DoubleTapConfirmService { Name = "TapTheSpire_DoubleTapConfirmService" };
        var tree = Engine.GetMainLoop() as SceneTree;
        tree?.Root.CallDeferred(Node.MethodName.AddChild, _instance);
        Log.Info("DoubleTapConfirmService installed.");
    }

    /// <summary>
    /// Returns true if the node should execute its action (second tap within window).
    /// Returns false if this is a first tap (action should be blocked).
    /// </summary>
    public bool ShouldExecute(Control node)
    {
        if (node == null || !IsInstanceValid(node))
            return true; // Safety: let vanilla handle invalid nodes

        ulong id = node.GetInstanceId();
        ulong now = Time.GetTicksMsec();

        if (_lastTapTime.TryGetValue(id, out ulong lastTime) && (now - lastTime) <= DoubleTapWindowMs)
        {
            // Second tap within window → execute
            _lastTapTime.Remove(id);
            Log.Debug($"DoubleTapConfirm: confirmed (id={id}).");
            return true;
        }

        // First tap → record and block
        _lastTapTime[id] = now;
        Log.Debug($"DoubleTapConfirm: first tap recorded (id={id}).");
        return false;
    }

    /// <summary>Remove tracking for a specific node (on unfocus/exit).</summary>
    public void ClearNode(ulong instanceId)
    {
        _lastTapTime.Remove(instanceId);
    }

    /// <summary>Reset all tracked state.</summary>
    public void ClearAll()
    {
        _lastTapTime.Clear();
    }

    public override void _ExitTree()
    {
        base._ExitTree();
        _instance = null;
    }
}
