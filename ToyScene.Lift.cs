using System.Numerics;

namespace DeskShardling;

/// <summary>
/// Picked up and put down. Held, the cube is drawn a little larger, as if lifted off the desk toward the
/// viewer; its centre stays under the hand, so it lands exactly where it is let go. Let go gently it drops
/// back to size, tips flat onto its nearest face, turned the way it was left, and squashes a little; thrown, it only eases back to size.
/// </summary>
public sealed partial class ToyScene
{
    private const float LiftScale = 0.06f;              // how much larger it is drawn while held
    private const float LiftStiffness = 600f;           // (rad/s)^2, about 4 Hz: up in a tenth of a second
    private const float LiftDamping = 30f;              // a slight overshoot on the way up
    private const float LiftFall = 140f;                // per s^2: put down, it drops in about 0.12 s
    private const float PutDownSpeed = 40f;             // DIPs/s: let go all but still is put down; any faster is a toss, however gentle
    private const float SettleRate = 16f;               // per second: how fast it gets flat once put down
    private const float SetDownSquash = 0.12f;          // about half of it shows at the deepest
    private const float SetDownTime = 0.45f;            // seconds until the squash has died out

    /// <summary>Set while the hand that drags it also lifts it (a slingshot pull doesn't).</summary>
    public bool PickedUp;

    private bool _wasHeld, _dropping, _settling;
    private float _lift, _liftVel;                      // 0 on the desk .. 1 held
    private float _setDown = -1, _setDownAmp;           // seconds since it touched down (<0: not settling)

    private bool LiftMoving => _lift != 0 || _setDown >= 0;

    private void UpdateLift(float dt)
    {
        bool held = Dragging && PickedUp;
        bool released = _wasHeld && !held;
        _wasHeld = held;
        if (State != ToyState.Intact)
        {
            _lift = _liftVel = 0; _setDown = -1;
            _dropping = _settling = false;
            return;
        }

        if (_setDown >= 0 && (_setDown += dt) >= SetDownTime) _setDown = -1;
        if (held)
        {
            _dropping = _settling = false;
            int n = Math.Clamp((int)MathF.Ceiling(dt * 120), 1, 8);
            float h = dt / n;
            for (int i = 0; i < n; i++)
            {
                _liftVel += (LiftStiffness * (1 - _lift) - LiftDamping * _liftVel) * h;
                _lift += _liftVel * h;
            }
            return;
        }

        if (released && Vel.Length() < PutDownSpeed)
        {
            // Stays where it was put, and lies down on the face it is already nearest to.
            Vel = Vector2.Zero;
            W = Vector3.Zero;
            _dropping = _settling = true;
            _liftVel = 0;
            LieFlat();
            // The hand is still on it: no turning to look at it until the cursor moves on.
            if (Cursor is { } c) { _bored = true; _boredAt = c; }
        }
        if (_lift == 0) return;
        if (_dropping)
        {
            _liftVel -= LiftFall * dt;
            _lift += _liftVel * dt;
            if (_lift > 0) return;
            _setDown = 0;
            _setDownAmp = SetDownSquash * MathF.Min(1, -_liftVel / MathF.Sqrt(2 * LiftFall));
            _lift = _liftVel = 0;
            _dropping = false;
        }
        else
        {
            _lift *= MathF.Exp(-8f * dt);
            if (_lift < 0.01f) _lift = _liftVel = 0;
        }
    }

    /// <summary>Head for lying flat on the nearest face by tipping only: no turn toward anything.</summary>
    private void LieFlat()
    {
        ChooseBase();
        var down = Vector3.Transform(Axes.MaxBy(a => Vector3.Dot(Vector3.Transform(a, Q), Down)), Q);
        var flat = Quaternion.Concatenate(Q, RotationBetween(down, Down));
        // Which way the eye face then points, with the resting tip toward the viewer taken off.
        var front = Vector3.Transform(_eyesTo?.Face ?? _eyeFace, flat);
        front = Vector3.Transform(front, Quaternion.CreateFromAxisAngle(Vector3.UnitX, -RestPitch));
        _toYaw = MathF.Atan2(front.X, front.Z);
        _toPitch = RestPitch;
        _upright = false;
        _haveHeading = true;
        _sinceLook = 0;
    }

    /// <summary>The lift's part of the deformation: larger while held, a dying squash once put down.</summary>
    private Matrix3x2 LiftDeform()
    {
        var m = Matrix3x2.CreateScale(1 + LiftScale * _lift);
        if (_setDown >= 0)
            m *= AxisScale(Vector2.UnitY, _setDownAmp * MathF.Exp(-10f * _setDown) * MathF.Sin(MathF.Tau * 3.5f * _setDown));
        return m;
    }
}
