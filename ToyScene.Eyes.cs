using System.Numerics;

namespace DeskShardling;

/// <summary>
/// Eyes: two short upright strokes (like a power socket) on one face of the cube. They sit on that
/// face, lined up with its edges, and show faintly through the glass when the face turns away.
/// The cube turns that face toward what it looks at, about the vertical only (see <see cref="UpdateFace"/>).
/// Expressions follow what the toy is doing: blink now and then, look toward the cursor or a new
/// window, look down while you type, close when asleep, squint "&gt; &lt;" when hit, open wide when it
/// speaks or is called.
/// </summary>
public sealed partial class ToyScene
{
    // The resting pose, and the face that looks most toward the viewer in it: the face with the eyes.
    // Turned about 34 degrees to the side and tipped about 26 degrees toward the viewer: the eye face
    // looks out with its upright edges upright on screen, and a side and the top still show.
    private static readonly Quaternion RestQ = Quaternion.Concatenate(
        Quaternion.CreateFromAxisAngle(Vector3.UnitY, -0.6f), Quaternion.CreateFromAxisAngle(Vector3.UnitX, -0.45f));
    private static readonly Vector3 EyeFace = new[]
    {
        Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ,
    }.OrderByDescending(n => Vector3.Transform(n, RestQ).Z).First();

    // The eyes run along that face's own edges (like the slots of a power socket): EyeV is the face's
    // edge direction that looks most vertical in the resting pose (pointing down there), EyeU the other
    // edge direction (pointing right there). Both are fixed to the cube, so the eyes turn with it.
    private static readonly Vector3 EyeV = PickEyeV();
    private static readonly Vector3 EyeU = PickEyeU();

    private static Vector3 PickEyeV()
    {
        var axes = new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ }.Where(a => MathF.Abs(Vector3.Dot(a, EyeFace)) < 0.5f);
        var v = axes.OrderByDescending(a => MathF.Abs(Vector3.Transform(a, RestQ).Y)).First();
        return Vector3.Transform(v, RestQ).Y >= 0 ? v : -v;
    }

    private static Vector3 PickEyeU()
    {
        var u = Vector3.Cross(EyeV, EyeFace);
        return Vector3.Transform(u, RestQ).X >= 0 ? u : -u;
    }

    private float _peekWait = 20;                       // seconds to the next look at the cursor or elsewhere
    private double _faceCalm;                           // seconds calm, whole and not roaming
    private bool _turning;                              // righting itself or turning its heading this frame

    private const float BlinkTime = 0.15f;
    private float _blink = -1, _blinkWait = 8;          // blink progress (<0: not blinking), seconds to next
    private float _ouch, _wide;                         // seconds left of a squint / wide-open look
    private Vector2 _eyeLook, _eyeLookTarget;           // gaze offset on screen, DIPs (unscaled)

    // Heading: the cube only ever turns about the vertical (yaw) and tips toward the viewer (pitch),
    // so its upright edges stay upright on screen. Eye face +Z: yaw 0 faces the viewer.
    private const float RestYaw = -0.6f, RestPitch = -0.45f;
    private const float LookUpPitch = 0.4f;             // tipped back, looking up at a cursor just above it
    private const float MinYaw = 0.4f;                  // looking ahead it always turns at least this far to a side
    // Small cursor moves don't change where it looks: each change would mean a repaint, unseen.
    private const float HeadingStep = 0.035f;           // rad (about 2 degrees)
    private const float HeadingSnap = 0.01f;            // rad: close enough to stop easing (the tail is unseen but repaints)
    private static readonly float[] BehindYaws = { -0.65f * MathF.PI, MathF.PI, 0.65f * MathF.PI };
    private const float BehindSwitch = 0.25f;           // rad closer to another way back before it turns to it
    private const float GazeStep = 0.1f;                // DIPs of gaze offset (about 2 degrees at full offset)
    private const float BehindRange = LookRange * 2;    // a cursor behind it (above) holds its attention further away
    private const double FaceBackAfter = 1.0;           // seconds calm before righting itself / turning back
    private const float RightingSpeed = 2.2f;           // rad/s, getting upright again after tumbling or travelling
    private bool _upright;                              // Q is exactly Pose(_yaw, _pitch)
    private Quaternion _uprightQ;
    private float _yaw = RestYaw, _pitch = RestPitch;   // current heading while upright
    private float _toYaw = RestYaw, _toPitch = RestPitch;
    private bool _haveHeading;                          // _toYaw is chosen for this calm spell
    private double _sinceLook;                          // seconds since it last had something to look at
    private bool _lookingBehind;                        // the cursor is far enough north to count as behind

    private static Quaternion Pose(float yaw, float pitch) => Quaternion.Concatenate(
        Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw), Quaternion.CreateFromAxisAngle(Vector3.UnitX, pitch));

    private static float WrapAngle(float a)
    {
        a %= MathF.Tau;
        return a > MathF.PI ? a - MathF.Tau : a < -MathF.PI ? a + MathF.Tau : a;
    }

    /// <summary>
    /// Whether the cursor at <paramref name="c"/> draws its look: anywhere near, or further off when it is
    /// well above (behind it), so it keeps looking back while the cursor stays up there.
    /// </summary>
    private bool Watching(Vector2 c)
    {
        var d = c - P;
        float dist = d.Length();
        return dist < LookRange || (dist < BehindRange && -d.Y - BodyRadius > Edge * _size);
    }

    /// <summary>
    /// Heading toward offset <paramref name="d"/> (scene DIPs from the cube). The screen reads like a desk
    /// seen from the front. A cursor on or around the cube hovers just in front of it: turn toward it
    /// sideways, tip down for one below, look up at one over the cube or just past its top. Only once
    /// the cursor is well past the top (a cube's edge beyond it) is it behind, and the cube turns round.
    /// </summary>
    private (float Yaw, float Pitch) HeadingToward(Vector2 d)
    {
        float h = BodyRadius;                           // about half the cube's height on screen
        float margin = Edge * _size;
        float north = -d.Y - h;                         // how far past the top
        _lookingBehind = north > (_lookingBehind ? margin * 0.5f : margin);
        if (_lookingBehind)
        {
            float a = MathF.Atan2(d.X, d.Y);            // +-pi/2 sides .. +-pi straight above
            float yaw = WrapAngle(MathF.Sign(a) * (MathF.PI / 4 + (MathF.Abs(a) - MathF.PI / 2) * 1.5f));

            // Behind it only three ways (back left, back, back right): following every move of a cursor
            // up there would keep it turning, and repainting, nearly all the time.
            float best = BehindYaws.MinBy(c => MathF.Abs(WrapAngle(yaw - c)));
            if (MathF.Abs(_toYaw) > MathF.PI / 2
                && MathF.Abs(WrapAngle(yaw - _toYaw)) - MathF.Abs(WrapAngle(yaw - best)) < BehindSwitch)
                best = _toYaw;                          // keep the way it already faces unless clearly another
            return (best, RestPitch);
        }

        // In front: as if the cursor floated about half a cube in front of it.
        float front = h;
        // Never square on (that looks flat): at least MinYaw to one side. Near the middle it keeps the
        // side it is already on, so a cursor wavering there doesn't swing it from side to side.
        float raw = 0.5f * MathF.Atan2(d.X, MathF.Max(d.Y, 0) + front);         // -pi/4 .. pi/4
        float side = MathF.Abs(raw) > 0.15f ? MathF.Sign(raw) : _toYaw > 0 ? 1 : -1;
        float yawFront = side * (MinYaw + MathF.Abs(raw) * (1 - MinYaw / (MathF.PI / 4)));
        float up = Math.Clamp((h - d.Y) / (2 * h), 0, 1);                       // 0 bottom edge .. 1 top edge and above
        float level = Math.Clamp(1 - (MathF.Abs(d.X) - h) / (2 * h), 0, 1);     // fades out off to the sides
        float down = MathF.Max(0, d.Y) / MathF.Sqrt(d.LengthSquared() + front * front);
        return (yawFront, RestPitch + (LookUpPitch - RestPitch) * up * level - 0.3f * down);
    }

    private bool EyesChanging =>
        _turning || _blink >= 0 || _ouch > 0 || _wide > 0 || Vector2.DistanceSquared(_eyeLook, _eyeLookTarget) > 0.01f;

    /// <summary>
    /// While whole and at rest: turn (about the vertical only) toward the cursor when it comes near or
    /// a new window, and keep facing that way afterwards; a heading that ended up behind it turns back
    /// to the resting pose after a moment. After tumbling or travelling, and now and then while idle,
    /// look over at the cursor wherever it is (a glance), getting upright again on the way.
    /// </summary>
    private void UpdateFace(float dt)
    {
        _turning = false;
        if (State != ToyState.Intact || !Calm || _roamTarget != null)
        {
            _faceCalm = 0; _upright = false; _haveHeading = false;
            return;
        }
        _faceCalm += dt;
        _sinceLook += dt;
        W = Vector3.Zero;                               // the heading drives the pose now: no residual drift
        if (_upright && MathF.Abs(Quaternion.Dot(Q, _uprightQ)) < 1 - 1e-6f) { _upright = false; _haveHeading = false; }

        bool awake = _sleep == 0 && !_sleepWanted;
        if (awake && _glance <= 0 && (_peekWait -= dt) <= 0)
        {
            _peekWait = Rand(15, 40);
            // Half the time a peek at the cursor, else a look off somewhere else (even with the cursor
            // near), so it doesn't only ever stare at the cursor.
            if (_rng.Next(2) == 0 && Cursor is { } c) { _glanceAt = c; _glance = GlanceTime; }
            else
            {
                float a = Rand(0, MathF.Tau);
                _glanceAt = P + new Vector2(MathF.Cos(a), MathF.Sin(a)) * Rand(LookRange * 0.8f, LookRange * 2);
                _glance = Rand(1.2f, 2.5f);
            }
        }
        if (!_haveHeading && _faceCalm >= FaceBackAfter)
        {
            // Settled after a tumble or a trip: glance at the cursor; asleep or no cursor: the resting pose.
            _haveHeading = true;
            _toYaw = RestYaw; _toPitch = RestPitch;
            if (awake && Cursor is { } c) { _glanceAt = c; _glance = GlanceTime; }
        }

        // Something to look at: a glance (a new window, a peek at the cursor), else a nearby cursor.
        Vector2? at = null;
        if (awake)
        {
            if (_glance > 0) at = _glanceAt;
            else if (Cursor is { } c && Watching(c)) at = c;
        }
        if (at is { } p)
        {
            var (yaw, pitch) = HeadingToward(p - P);
            if (MathF.Abs(WrapAngle(yaw - _toYaw)) > HeadingStep || MathF.Abs(pitch - _toPitch) > HeadingStep)
                (_toYaw, _toPitch) = (yaw, pitch);
            _haveHeading = true;
            _sinceLook = 0;
        }
        else if (_faceCalm < FaceBackAfter) return;   // just settled: give it a moment
        else
        {
            _lookingBehind = false;
            if (_sinceLook > FaceBackAfter)
            {
                _toPitch = RestPitch;                                       // stop looking up or down
                if (MathF.Abs(_toYaw) > MathF.PI / 2) _toYaw = RestYaw;     // looked behind: turn back
            }
        }

        if (!_upright)
        {
            var target = Pose(_toYaw, _toPitch);
            float dot = Quaternion.Dot(Q, target);
            if (dot < 0) target = Quaternion.Negate(target);
            float angle = 2 * MathF.Acos(Math.Clamp(MathF.Abs(dot), 0, 1));
            if (angle < 0.002f)
            {
                _yaw = _toYaw; _pitch = _toPitch; _upright = true;
                Q = _uprightQ = Pose(_yaw, _pitch);
                return;
            }
            Q = Quaternion.Normalize(Quaternion.Slerp(Q, target, MathF.Min(1, RightingSpeed * dt / angle)));
            _turning = true;
            return;
        }

        // Upright: ease the two angles (yaw the short way round), so the upright edges never lean.
        float k = 1 - MathF.Exp(-6f * dt);
        float dy = WrapAngle(_toYaw - _yaw), dp = _toPitch - _pitch;
        if (MathF.Abs(dy) < HeadingSnap && MathF.Abs(dp) < HeadingSnap) { _yaw = _toYaw; _pitch = _toPitch; }
        else
        {
            _yaw = WrapAngle(_yaw + Math.Clamp(dy * k, -5 * dt, 5 * dt));
            _pitch += dp * k;
            _turning = true;
        }
        var q = Pose(_yaw, _pitch);
        if (q != _uprightQ) Q = _uprightQ = q;
    }

    private void UpdateEyes(float dt)
    {
        if (_ouch > 0) _ouch = MathF.Max(0, _ouch - dt);
        if (_wide > 0) _wide = MathF.Max(0, _wide - dt);

        // Blink now and then while awake; each blink is a few frames.
        if (_blink >= 0)
        {
            _blink += dt;
            if (_blink >= BlinkTime) { _blink = -1; _blinkWait = Rand(6, 12); }
        }
        else if (State == ToyState.Intact && _sleep == 0 && (_blinkWait -= dt) <= 0)
        {
            _blink = 0;
        }

        // Gaze: toward a new window, else a nearby cursor; down while typing.
        var look = Vector2.Zero;
        if (Calm && _sleep == 0)
        {
            Vector2? toward = _glance > 0 ? _glanceAt : Cursor is { } c && Vector2.Distance(c, P) < LookRange ? c : null;
            // Shrinks as the cursor nears the middle, so it doesn't flick about right over the cube.
            if (toward is { } at && Vector2.Distance(at, P) is var dist && dist > 0.5f)
                look = (at - P) / dist * (Edge * 0.12f * MathF.Min(1, dist / BodyRadius));
        }
        if (_nod > 0.02f) look = new Vector2(look.X * 0.5f, Edge * 0.12f);
        if (Vector2.DistanceSquared(look, _eyeLookTarget) > GazeStep * GazeStep || look == Vector2.Zero) _eyeLookTarget = look;
        _eyeLook += (_eyeLookTarget - _eyeLook) * (1 - MathF.Exp(-10f * dt));
        if (Vector2.DistanceSquared(_eyeLook, _eyeLookTarget) <= 0.01f) _eyeLook = _eyeLookTarget;
    }

    /// <summary>Draw the eyes on the eye face, after the glass (faint when that face looks away).</summary>
    private void DrawEyes(Renderer r, Matrix3x2 deform) => DrawEyes(r, deform, EyeFace, EyeU, EyeV);

    private void DrawEyes(Renderer r, Matrix3x2 deform, Vector3 eyeFace, Vector3 eyeU, Vector3 eyeV)
    {
        var q = DisplayQ;
        var n = Vector3.Transform(eyeFace, q);
        float s = _size;
        var centre = new Vector3(DisplayP, 0) + n * (Edge / 2 * s);

        // Along the face's own edges.
        var v = Vector3.Transform(eyeV, q);
        var u = Vector3.Transform(eyeU, q);

        // Gaze moves the eyes across the face: the screen offset expressed along u and v.
        var gaze = new Vector3(_eyeLook, 0);
        float gx = Vector3.Dot(gaze, u), gy = Vector3.Dot(gaze, v);

        var centre2 = DisplayP;
        Vector3 Pt(float x, float y)
        {
            var w = centre + (u * x + v * y) * s;
            var d = Vector2.Transform(new Vector2(w.X - centre2.X, w.Y - centre2.Y), deform);
            return new Vector3(centre2.X + d.X, centre2.Y + d.Y, w.Z);
        }

        // Facing the viewer: solid; turned away: faint, seen through the glass.
        float facing = Smooth(-0.15f, 0.2f, n.Z);
        float alpha = 0.28f + 0.67f * facing;
        float sep = Edge * 0.2f, hgt = Edge * 0.34f, y0 = -Edge * 0.05f, lw = Edge * 0.095f * s;
        var white = new Rgb(255, 255, 255);

        foreach (int side in new[] { -1, 1 })
        {
            float cx = side * sep + gx, cy = y0 + gy;
            Vector3 V(float x, float y) => Pt(cx + x, cy + y);
            if (_sleep > 0.4f)
                r.Line(V(-hgt * 0.38f, hgt * 0.2f), V(hgt * 0.38f, hgt * 0.2f), white, alpha, lw, true);   // closed
            else if (_ouch > 0)
            {
                float k = hgt * 0.4f;                                                                     // > <
                r.Line(V(side * k, -k), V(-side * k * 0.25f, 0), white, alpha, lw, true);
                r.Line(V(-side * k * 0.25f, 0), V(side * k, k), white, alpha, lw, true);
            }
            else
            {
                float open = _wide > 0 ? 1.3f : 1f;
                if (_blink >= 0) open *= 1 - 0.85f * MathF.Sin(MathF.PI * _blink / BlinkTime);
                float half = hgt / 2 * open;
                if (half < lw * 0.3f) r.Line(V(-hgt * 0.16f, 0), V(hgt * 0.16f, 0), white, alpha, lw, true); // shut: a dash
                else r.Line(V(0, -half), V(0, half), white, alpha, lw, true);
            }
        }
    }
}
