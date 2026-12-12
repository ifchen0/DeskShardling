using System.Numerics;
using static DeskShardling.Win32;

namespace DeskShardling;

/// <summary>
/// Right-drag slingshot: press on the cube and pull (it stays put), let go and it shoots the opposite way,
/// faster the further the cursor was pulled. A right-click that barely moves still opens the menu.
/// </summary>
internal sealed partial class ToyWindow
{
    private const float SlingMaxPull = 6;               // longest pull, in body radii
    private const float SlingMaxSpeed = 3000;           // DIPs/s at a full pull

    private bool _slinging, _slingPulled;
    private Vector2 _slingAnchor, _slingDown;

    private void OnSlingDown(Vector2 p)
    {
        _scene.Interrupt();
        _scene.Played();
        _wasActive = true;
        _slinging = _pressed = true;
        _slingPulled = false;
        _slingDown = p;
        _slingAnchor = _scene.P;
        SetCapture(_hwnd);
    }

    private void OnSlingMove(Vector2 p)
    {
        if (!_slingPulled)
        {
            if (Vector2.Distance(p, _slingDown) <= DragThreshold || _scene.State != ToyState.Intact) return;
            _slingPulled = true;
            _scene.Dragging = true;
            _scene.Vel = Vector2.Zero;
        }
        _scene.DragTarget = _slingAnchor;               // it waits where it was; only the pull is aimed
        // Back over the cube: no aim (no arrow), and letting go there calls the shot off.
        if (_scene.HitTest(p)) { _scene.SlingAim = null; _scene.SlingPower = 0; }
        else
        {
            var pull = Pull(p);
            _scene.SlingAim = -pull;                    // faces where it will fly
            _scene.SlingPower = pull.Length() / (SlingMaxPull * _scene.BodyRadius);
        }
        _wasActive = true;
    }

    /// <summary>Let go. True when it was a pull (shot), false for a plain right-click.</summary>
    private bool OnSlingUp(Vector2 p)
    {
        _slinging = _pressed = false;
        ReleaseCapture();
        _scene.SlingAim = null;
        if (!_slingPulled) return false;
        _slingPulled = false;
        if (_scene.HitTest(p))                          // let go over the cube: called off
        {
            _scene.Dragging = false;
            _scene.Vel = Vector2.Zero;
            return true;
        }
        var pull = Pull(p);
        float max = SlingMaxPull * _scene.BodyRadius;
        _scene.Vel = -pull / max * SlingMaxSpeed;
        _scene.Dragging = false;
        _scene.SlingAim = null;
        _wasActive = true;
        return true;
    }

    private Vector2 Pull(Vector2 p)
    {
        var d = p - _slingDown;
        float len = d.Length(), max = SlingMaxPull * _scene.BodyRadius;
        return len > max ? d / len * max : d;
    }
}
