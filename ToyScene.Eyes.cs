using System.Numerics;

namespace DeskShardling;

/// <summary>
/// Eyes: two short upright strokes (like a power socket) on one face of the cube. They sit on that
/// face, lined up with its edges, and show faintly through the glass when the face turns away.
/// The cube turns that face toward what it looks at, about the vertical only (see <see cref="UpdateFace"/>).
/// Expressions follow what the toy is doing: blink now and then, look toward the cursor or a new
/// window, look down while you type, close when asleep, squint "&gt; &lt;" when hit, open wide when it
/// speaks or is called, or take the look that fits what it says; on idle peeks now and then a passing look (doubtful, a wink, peering, pleased).
/// </summary>
public sealed partial class ToyScene
{
    // The resting pose, and the face that looks most toward the viewer in it: the face with the eyes.
    // Turned about 34 degrees to the side and tipped about 26 degrees toward the viewer: the eye face
    // looks out with its upright edges upright on screen, and a side and the top still show.
    internal static readonly Quaternion RestQ = Quaternion.Concatenate(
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

    /// <summary>Has something to say and waits for the cursor to come near: peeks at the cursor more.</summary>
    public bool Eager { get; set; }

    /// <summary>Awake, whole and at rest, with the cursor near enough that it turns to watch it.</summary>
    public bool WatchingCursor =>
        Calm && _roamTarget == null && _sleep == 0 && !_sleepWanted && Cursor is { } c && Watching(c);
    private double _faceCalm;                           // seconds calm, whole and not roaming
    private bool _turning;                              // righting itself or turning its heading this frame

    private const float BlinkTime = 0.15f;
    private float _blink = -1, _blinkWait = 8;          // blink progress (<0: not blinking), seconds to next
    private float _ouch, _wide;                         // seconds left of a squint / wide-open look
    private bool _meh;                                  // unimpressed "- -" after a swipe, until righted

    // A passing look, one at a time: doubtful (one eye narrowed), a wink (one eye shut), peering
    // (both narrowed), pleased ("^ ^"); with something said also flat ("- -"), cross ("\ /")
    // or sorry ("/ \"). Eases in and out, and only the easing repaints; the held
    // look costs nothing.
    private enum Look { Doubt, Wink, Peer, Pleased, Flat, Cross, Sorry }
    private const float SkewEase = 0.15f;               // seconds to ease into the look, and out of it again
    private float _skew, _skewDur;                      // seconds left of the look, and its length
    private Look _skewLook;
    private int _skewSide = 1;                          // the eye a one-eyed look uses: -1 left, 1 right
    private float _skewDrawn;                           // how far into the look the last frame drew it

    private float SkewAmount => _skew <= 0 ? 0 : MathF.Min(1, MathF.Min(_skewDur - _skew, _skew) / SkewEase);

    private void LookDoubtful(float seconds) => Express(Look.Doubt, seconds);

    private void Express(Look look, float seconds)
    {
        if (_skew > 0) return;
        _skew = _skewDur = MathF.Max(seconds, 2 * SkewEase);
        _skewLook = look;
        _skewSide = _rng.Next(2) == 0 ? -1 : 1;
    }

    /// <summary>
    /// The look it says something with, by name, held for <paramref name="seconds"/>, in place of any passing
    /// one. None, or an unknown name: the plain eyes, opened wide for a moment (<see cref="Speak"/>).
    /// </summary>
    public void SpeakWith(string? face, float seconds)
    {
        _skew = 0;
        if (Enum.TryParse(face, ignoreCase: true, out Look look) && Enum.IsDefined(look)) Express(look, seconds);
    }

    /// <summary>What it was saying was sent away: ease out of the look.</summary>
    public void EndLook() => _skew = MathF.Min(_skew, SkewEase);

    /// <summary>
    /// The look on an idle peek at the cursor: mostly none, else one of the passing looks, so the
    /// peeks don't all read the same.
    /// </summary>
    private void PeekLook(float seconds)
    {
        switch (_rng.Next(8))
        {
            case 0: case 1: Express(Look.Doubt, seconds); break;
            case 2: Express(Look.Wink, Rand(0.45f, 0.7f)); break;
            case 3: Express(Look.Pleased, seconds); break;
        }
    }
    private Vector2 _eyeLook, _eyeLookTarget;           // gaze offset on screen, DIPs (unscaled)

    // Heading: the cube only ever turns about the vertical (yaw) and tips toward the viewer (pitch),
    // so its upright edges stay upright on screen. Eye face +Z: yaw 0 faces the viewer.
    private const float RestYaw = -0.6f, RestPitch = -0.45f;
    private const float LookUpPitch = 0.4f;             // tipped back, looking up at a cursor just above it
    // Following the cursor it may face square on or side on, but left to itself it stays at least
    // this far off both, so it doesn't sit there looking like a flat square.
    private const float RestMinYaw = 0.4f;              // rad (about 23 degrees)

    /// <summary>A random yaw on the given side (-1 or 1) that shows the cube as a cube, never a flat face.</summary>
    private float RestingYaw(int side) =>
        side * (RestMinYaw + (float)_rng.NextDouble() * (MathF.PI / 2 - 2 * RestMinYaw));
    // Headings come in steps, so a cursor moving about nearby doesn't keep it turning (and repainting):
    // it turns only once the cursor calls for another step, and stays put until it is clearly past
    // halfway to the next one (no flicker on a boundary).
    private const float YawStep = MathF.PI / 12;        // 15 degrees
    private const float PitchStep = 0.15f;              // rad (about 9 degrees)
    private const float StepHold = 0.65f;               // of a step: how far off before moving on
    private const float HeadingSnap = 0.01f;            // rad: close enough to stop easing (the tail is unseen but repaints)
    private const float GazeStep = 0.1f;                // DIPs of gaze offset (about 2 degrees at full offset)
    private const float BehindRange = LookRange * 2;    // a cursor behind it (above) holds its attention further away
    private const double FaceBackAfter = 1.0;           // seconds calm before righting itself / turning back
    private const float RightingSpeed = 2.2f;           // rad/s, getting upright again after tumbling or travelling
    private bool _upright;                              // Q is exactly Posed(_yaw, _pitch)
    private Quaternion _uprightQ;
    private float _yaw = RestYaw, _pitch = RestPitch;   // current heading while upright
    private float _toYaw = RestYaw, _toPitch = RestPitch;
    private bool _haveHeading;                          // _toYaw is chosen for this calm spell
    private double _sinceLook;                          // seconds since it last had something to look at

    // Interest in a nearby cursor: it follows one that moves, not one left lying still, and loses
    // interest once following it has turned it about enough (a busy cursor tires it sooner), or after
    // a long while of small moves, until the cursor clearly moves on or leaves and comes back.
    private const float StillAfter = 4f;                // seconds without moving before it stops following
    private const float StillMove = 6f;                 // DIPs: smaller drift doesn't count as moving
    private const float BoredMove = LookRange * 0.5f;   // DIPs the cursor must travel to win it back
    private const float TurnLimit = 4 * MathF.PI;       // rad turned following it before it gets bored
    private const float StareLimit = 60f;               // seconds following it before it gets bored anyway
    private const float BoredomWatched = 1f / 30;       // per second of following the cursor: a 10 s pass-by eases it like a click
    private Vector2 _stillAt;                           // where the cursor last counted as moving
    private float _still;                               // seconds the cursor has stayed put
    private float _stare;                               // seconds spent following it this time
    private float _turned;                              // rad turned following it this time
    private bool _bored;
    private Vector2 _boredAt;

    // Gravity, like a die: once its spin has died down it falls onto whichever face is nearest the
    // floor (any of the six), tipping over the edge or corner it rests on, and stops dead with a
    // squash. The floor is the resting pose's: "down" is the body +Y of Pose(any yaw, RestPitch).
    // Then the face looking most toward the viewer becomes the eye face (the eyes move there in a
    // blink), so it never needs to turn over to face you.
    private static readonly Vector3 Down = Vector3.Transform(Vector3.UnitY, Quaternion.CreateFromAxisAngle(Vector3.UnitX, RestPitch));
    private static readonly Vector3[] Axes =
        { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ };
    private const float SettleSpin = 6f;                // rad/s: spinning faster it tumbles freely
    private const float GravityPull = 100f;             // rad/s^2 tipping toward a face from nearly flat
    private const float EdgeNudge = 0.3f;               // share of that pull left balanced on an edge
    private const float DiceRollRate = 0.025f;          // rad/s of tumbling per DIP/s of travel
    private const float DiceRollMax = 10f;              // rad/s
    private Vector3 _diceWobble;                        // this trip's tumble off the plain rolling axis

    /// <summary>
    /// A click sends it off: tumble across the desk like a thrown die, then land on a face. A click's
    /// throw (<paramref name="click"/>) taps as it goes, louder the farther it is off to (call it once the
    /// destination is set; none, it rolls where it stands).
    /// </summary>
    private void StartDiceRoll(bool click = true)
    {
        if (click)
        {
            float far = _roamTarget is { } to ? Vector2.Distance(P, to) : 0;
            GlassSfx.Clack(far, P.X);
            if (far > 0 && _roamPath.TryPeek(out var next)) KickChips(next - P, far);
        }
        _diceLanding = true;
        _falling = false;
        _dieHold = 0;
        _dieBreak = _rng.NextDouble() < DieBreakChance;         // now and then it breaks as it lands
        _idleToss = false;                                      // TossDie says so when it is one
        var r = new Vector3(Rand(-1, 1), Rand(-1, 1), Rand(-1, 1));
        _diceWobble = r.LengthSquared() > 1e-4f ? Vector3.Normalize(r) * 0.35f : Vector3.Zero;
    }

    private const float KickLight = 350, KickHard = 1100;   // as chips off a wall hit at this speed: the shortest throw, the farthest

    /// <summary>
    /// Struck from behind as a click throws it: chips fly off that side, as off a wall, more the farther
    /// it goes. No cracks: they would weaken it, and clicking again and again shouldn't break it.
    /// </summary>
    private void KickChips(Vector2 way, float distance)
    {
        if (State != ToyState.Intact || way.LengthSquared() < 1) return;
        var back = -Vector2.Normalize(way);
        var q = DisplayQ;
        var spot = Corners.Select(c => ToVector2(Vector3.Transform(c * (Edge / 2 * _size), q))).MaxBy(c => Vector2.Dot(c, back));
        SpawnChips(DisplayP + spot, back, KickLight + (KickHard - KickLight) * Math.Clamp(distance / 600, 0, 1));
    }

    /// <summary>
    /// An idle trick: roll itself like a die where it stands. It flicks into a tumble about a random
    /// axis, mostly one lying on the desk; the spin dies down, then gravity drops it onto a face.
    /// Also the fallback when a click finds nowhere to go (<paramref name="idle"/> false).
    /// </summary>
    private void TossDie(bool idle = false)
    {
        StartDiceRoll(click: !idle);
        _idleToss = idle;
        var up = -Down;
        var r = new Vector3(Rand(-1, 1), Rand(-1, 1), Rand(-1, 1));
        r -= up * (0.7f * Vector3.Dot(r, up));          // mostly tumbling over, a little turning about the vertical
        W = (r.LengthSquared() > 1e-4f ? Vector3.Normalize(r) : Vector3.UnitX) * Rand(9, 12);
        Squash(new Vector2(0, 1), 2f);                  // the flick
        _idleWait = Rand(15, 40);
    }

    /// <summary>
    /// No longer a die (called over, or off on another trip): the pips fade and the eyes come back.
    /// A tilted cube then rights itself the usual way.
    /// </summary>
    private void EndDie()
    {
        _diceLanding = false;
        _falling = false;
        _dieHold = 0;
        _landed = true;
    }

    /// <summary>
    /// Spin for rolling along the desk toward screen direction <paramref name="dir"/>: about the axis
    /// lying on the desk across the way it goes (not the screen's), a little off it for a tumble.
    /// </summary>
    private Vector3 DiceRoll(Vector2 dir, float speed)
    {
        var up = -Down;
        var along = new Vector3(dir, 0);
        along -= up * Vector3.Dot(along, up);           // onto the desk
        if (along.LengthSquared() < 1e-6f) return Vector3.Zero;
        var axis = Vector3.Normalize(Vector3.Cross(up, Vector3.Normalize(along)) + _diceWobble);
        return axis * MathF.Min(speed * DiceRollRate, DiceRollMax);
    }
    private const float LandAngle = 0.03f;              // rad from flat that counts as landed
    private bool _landed = true;                        // resting flat on a face (UpdateFace may take over)
    private bool _diceLanding;                          // clicked away: land like a die where it stops
    private bool _falling;                              // falling onto a face (set once the free tumble slows)

    // Which way the cube faces, as a symmetry of the cube: Q = Pose(yaw, pitch) after _base. The cube
    // looks the same whichever symmetry it is; only the eyes tell (they sit on _eyeFace, in body axes).
    private Quaternion _base = Quaternion.Identity;
    private Vector3 _eyeFace = EyeFace, _eyeU = EyeU, _eyeV = EyeV;
    private (Vector3 Face, Vector3 U, Vector3 V)? _eyesTo;  // the eyes' next face, taken at mid-blink

    private Quaternion Posed(float yaw, float pitch) => Quaternion.Concatenate(_base, Pose(yaw, pitch));

    private void ApplyGravity(float dt)
    {
        // Only after a click sends it rolling off; thrown, it rights itself the usual way (UpdateFace).
        if (!_diceLanding || State != ToyState.Intact || Dragging) { _diceLanding = false; _landed = true; return; }
        if (_roamTarget != null && !_falling) { _landed = false; return; }   // still rolling there
        if (_landed && Calm) return;                    // UpdateFace has it: looking up or down is not a fall
        // Spinning fast it tumbles freely; once slow enough it starts falling onto a face, and the spin
        // the fall itself builds up doesn't count (or it would tumble past the face and start over).
        if (!_falling)
        {
            if (W.Length() > SettleSpin) { _landed = false; return; }
            _falling = true;
        }

        // The body axis nearest straight down, and how far it is off.
        var bottom = Axes.MaxBy(a => Vector3.Dot(Vector3.Transform(a, Q), Down));
        var down = Vector3.Transform(bottom, Q);
        float tilt = MathF.Acos(Math.Clamp(Vector3.Dot(down, Down), -1, 1));
        var tiltAxis = Vector3.Cross(down, Down);       // turning about this lowers that face onto the floor
        tiltAxis = tiltAxis.LengthSquared() > 1e-8f ? Vector3.Normalize(tiltAxis) : Vector3.Zero;
        var wTilt = W - Down * Vector3.Dot(W, Down);    // the part of the spin that tips (not the turn about the vertical)

        if (tilt <= MathF.Max(LandAngle, wTilt.Length() * dt * 1.2f))
        {
            if (_landed) return;
            Land(down, wTilt.Length());
            return;
        }
        _landed = false;

        // Tipping over the lowest edge or corner: the pull is strongest nearly flat and fades to a
        // little nudge balanced on an edge (45 degrees), so it falls one way or the other.
        float pull = GravityPull * MathF.Max(MathF.Sin(MathF.PI / 4 - tilt) / MathF.Sin(MathF.PI / 4), EdgeNudge);
        W += tiltAxis * (pull * dt);

        // Pivoting about that contact, not the centre: the centre rises and falls and shifts along.
        float half = Edge / 2 * _size;
        // The lowest corner, or the middle of the corners level with it (an edge).
        float lowest = float.MinValue, level = half * 0.02f;
        foreach (var c in Corners) lowest = MathF.Max(lowest, Vector3.Dot(Vector3.Transform(c * half, Q), Down));
        Vector3 pivot = Vector3.Zero;
        int n = 0;
        foreach (var c in Corners)
        {
            var w = Vector3.Transform(c * half, Q);
            if (Vector3.Dot(w, Down) >= lowest - level) { pivot += w; n++; }
        }
        pivot /= n;
        var v = Vector3.Cross(wTilt, -pivot);           // the centre's velocity about the pivot
        P += new Vector2(v.X, v.Y) * dt;
        // Kept off the screen edges, or a glide ending by one would count as blocked and be given up.
        if (Field != null) P = Field.Confine(P, BodyRadius).p;
    }

    private static readonly Vector3[] Corners =
    {
        new(-1, -1, -1), new(1, -1, -1), new(-1, 1, -1), new(1, 1, -1),
        new(-1, -1, 1), new(1, -1, 1), new(-1, 1, 1), new(1, 1, 1),
    };

    /// <summary>Flat on a face: stop dead, squash, pick the new front.</summary>
    private void Land(Vector3 down, float impact)
    {
        Q = Quaternion.Normalize(Quaternion.Concatenate(Q, RotationBetween(down, Down)));
        W = Vector3.Zero;                               // stops dead (and still calm, so a glide carries on)
        if (impact > 0.5f) Squash(new Vector2(0, 1), MathF.Min(impact * 0.6f, 2.5f));
        _landed = true;
        _diceLanding = false;
        _falling = false;
        _dieHold = DieHoldTime;
        _upright = false; _haveHeading = false;
        ChooseBase();
        if (_dieBreak) { _dieBreak = false; BreakOnDesk(); }   // the accident
    }

    /// <summary>
    /// The cube symmetry that makes Pose(yaw, pitch) right for how it now lies: the face on the floor is
    /// "bottom", the side face looking most toward the viewer is the eye face. Moves the eyes there.
    /// </summary>
    private void ChooseBase()
    {
        var bottom = Axes.MaxBy(a => Vector3.Dot(Vector3.Transform(a, Q), Down));
        var front = Axes.Where(a => MathF.Abs(Vector3.Dot(a, bottom)) < 0.5f).MaxBy(a => Vector3.Transform(a, Q).Z);
        // Rows are body axes; this maps bottom -> +Y and front -> EyeFace (the resting pose's).
        var side = Vector3.Cross(bottom, front);
        var from = new Matrix4x4(bottom.X, front.X, side.X, 0, bottom.Y, front.Y, side.Y, 0, bottom.Z, front.Z, side.Z, 0, 0, 0, 0, 1);
        var to = new Matrix4x4(0, 1, 0, 0, EyeFace.X, EyeFace.Y, EyeFace.Z, 0, 0, 0, 0, 0, 0, 0, 0, 1);
        var toSide = Vector3.Cross(Vector3.UnitY, EyeFace);
        to.M31 = toSide.X; to.M32 = toSide.Y; to.M33 = toSide.Z;
        _base = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(from * to));

        var inv = Quaternion.Inverse(_base);
        var eyes = (Vector3.Transform(EyeFace, inv), Vector3.Transform(EyeU, inv), Vector3.Transform(EyeV, inv));
        if (Vector3.DistanceSquared(eyes.Item1, _eyeFace) < 1e-4f && Vector3.DistanceSquared(eyes.Item3, _eyeV) < 1e-4f)
        {
            _eyesTo = null;
            return;
        }
        if (_die > 0) { (_eyeFace, _eyeU, _eyeV) = eyes; _eyesTo = null; return; }   // hidden by the pips: move them now
        _eyesTo = eyes;
        if (_blink < 0) _blink = 0;                     // move them in a blink
    }

    private static Quaternion RotationBetween(Vector3 a, Vector3 b)
    {
        var axis = Vector3.Cross(a, b);
        float s = axis.Length(), c = Vector3.Dot(a, b);
        return s < 1e-6f ? Quaternion.Identity : Quaternion.CreateFromAxisAngle(axis / s, MathF.Atan2(s, c));
    }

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

    /// <summary>A short look off at some spot in direction <paramref name="angle"/> (rad, screen axes).</summary>
    private void LookOff(float angle)
    {
        _glanceAt = P + new Vector2(MathF.Cos(angle), MathF.Sin(angle)) * Rand(LookRange * 0.8f, LookRange * 2);
        _glance = Rand(1.2f, 2.5f);
        if (_rng.Next(4) == 0) Express(Look.Peer, (float)_glance);   // peering at something over there
    }

    /// <summary>Whether it follows the cursor at <paramref name="c"/>: in range, moving, and not bored of it.</summary>
    private bool FollowsCursor(Vector2 c) => !_bored && _still < StillAfter && Watching(c);

    /// <summary>Track how long the cursor has stayed put and how long it has been followed.</summary>
    private void UpdateCursorInterest(float dt)
    {
        if (Cursor is not { } c) { _still = 0; _stare = _turned = 0; _bored = false; return; }
        if (Vector2.Distance(c, _stillAt) > StillMove) { _stillAt = c; _still = 0; }
        else _still += dt;

        if (!Watching(c)) { _stare = _turned = 0; _bored = false; return; }   // gone: fresh interest when it returns
        if (_bored)
        {
            if (Vector2.Distance(c, _boredAt) > BoredMove) { _bored = false; _stare = _turned = 0; }
            return;
        }
        if (_still < StillAfter)
        {
            _stare += dt;
            _boredom = MathF.Max(0, _boredom - BoredomWatched * dt);   // a cursor worth watching is company too
        }
        if (_turned >= TurnLimit || _stare >= StareLimit)
        {
            _bored = true; _boredAt = c;
            // Half the time it pointedly looks off somewhere away from the cursor; else it just turns back.
            if (_glance <= 0 && _sleep == 0 && _rng.Next(2) == 0)
            {
                var d = P - c;
                float a = MathF.Atan2(d.Y, d.X) + Rand(-MathF.PI / 3, MathF.PI / 3);
                LookOff(a);
            }
        }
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

        // In front: as if the cursor floated about half a cube in front of it. Past the top that point
        // slides back, crossing the cube a margin above it, so one continuous heading runs from square
        // on, through a full side turn, round to straight behind (+-pi) for a cursor right above.
        float front = h;
        float depth = d.Y > 0 ? d.Y + front : north > 0 ? front * (1 - north / margin) : front;
        float yawFront = MathF.Atan2(d.X, depth);                               // -pi .. pi
        if (depth < 0) return (yawFront, RestPitch);                            // behind it
        float up = Math.Clamp((h - d.Y) / (2 * h), 0, 1);                       // 0 bottom edge .. 1 top edge and above
        float level = Math.Clamp(1 - (MathF.Abs(d.X) - h) / (2 * h), 0, 1);     // fades out off to the sides
        float down = MathF.Max(0, d.Y) / MathF.Sqrt(d.LengthSquared() + front * front);
        return (yawFront, RestPitch + (LookUpPitch - RestPitch) * up * level - 0.3f * down);
    }

    private bool EyesChanging =>
        _turning || _blink >= 0 || _ouch > 0 || _wide > 0 || SkewAmount != _skewDrawn || _drowsy is > 0 and < 1 || Vector2.DistanceSquared(_eyeLook, _eyeLookTarget) > 0.01f ||
        _die != (DieWanted ? 1 : 0);

    // While it is a die (clicked away until a moment after it lands) the faces show pips instead of eyes.
    private const float DieFadeTime = 0.2f;             // seconds to show or hide the pips
    private const float DieHoldTime = 1.0f;             // seconds lying still as a die after landing
    private float _die;                                 // 0 eyes .. 1 pips
    private float _dieHold;                             // seconds left lying still after landing
    private bool DieWanted => _diceLanding || _dieHold > 0;

    private void UpdateDie(float dt)
    {
        if (_dieHold > 0 && _landed && _roamTarget == null) _dieHold = MathF.Max(0, _dieHold - dt);   // from where it stops
        if (State != ToyState.Intact) _dieHold = 0;
        float to = DieWanted ? 1 : 0;
        _die = to > _die ? MathF.Min(to, _die + dt / DieFadeTime) : MathF.Max(to, _die - dt / DieFadeTime);
    }

    // Pips by body face, opposite faces adding up to seven. Positions on a -1..1 grid of the face.
    private static readonly (Vector3 Face, Vector3 A, Vector3 B, Vector2[] Pips)[] DieFaces = MakeDieFaces();

    private static (Vector3, Vector3, Vector3, Vector2[])[] MakeDieFaces()
    {
        Vector2[][] layouts =
        {
            new Vector2[] { new(0, 0) },
            new Vector2[] { new(-1, -1), new(1, 1) },
            new Vector2[] { new(-1, -1), new(0, 0), new(1, 1) },
            new Vector2[] { new(-1, -1), new(1, -1), new(-1, 1), new(1, 1) },
            new Vector2[] { new(-1, -1), new(1, -1), new(0, 0), new(-1, 1), new(1, 1) },
            new Vector2[] { new(-1, -1), new(-1, 0), new(-1, 1), new(1, -1), new(1, 0), new(1, 1) },
        };
        (Vector3 n, int count)[] faces =
        {
            (Vector3.UnitX, 1), (-Vector3.UnitX, 6), (Vector3.UnitY, 2), (-Vector3.UnitY, 5), (Vector3.UnitZ, 3), (-Vector3.UnitZ, 4),
        };
        return faces.Select(f =>
        {
            var others = Axes.Where(a => MathF.Abs(Vector3.Dot(a, f.n)) < 0.5f && a.X + a.Y + a.Z > 0).ToArray();
            return (f.n, others[0], others[1], layouts[f.count - 1]);
        }).ToArray();
    }

    /// <summary>Draw the pips on all six faces, after the glass (faint on the faces turned away).</summary>
    private void DrawPips(Renderer r, Matrix3x2 deform)
    {
        var q = DisplayQ;
        float s = _size, half = Edge / 2 * s;
        var c2 = DisplayP;
        var white = new Rgb(255, 255, 255);
        Vector3 Pt(Vector3 w)
        {
            var d = Vector2.Transform(new Vector2(w.X, w.Y), deform);
            return new Vector3(c2.X + d.X, c2.Y + d.Y, w.Z);
        }
        var dot = new Vector3[8];
        foreach (var (face, a, b, pips) in DieFaces)
        {
            var n = Vector3.Transform(face, q);
            float alpha = (0.28f + 0.67f * Smooth(-0.15f, 0.2f, n.Z)) * _die;
            var u = Vector3.Transform(a, q) * half;
            var v = Vector3.Transform(b, q) * half;
            var centre = n * half;
            foreach (var p in pips)
            {
                var at = centre + u * (p.X * 0.5f) + v * (p.Y * 0.5f);
                for (int i = 0; i < dot.Length; i++)
                {
                    float t = MathF.Tau * i / dot.Length;
                    dot[i] = Pt(at + (u * MathF.Cos(t) + v * MathF.Sin(t)) * 0.17f);
                }
                r.FillPolygon(dot, white, alpha);
            }
        }
    }

    /// <summary>
    /// While whole and at rest: turn (about the vertical only) toward the cursor when it comes near or
    /// a new window, and keep facing that way afterwards; a heading that ended up behind it turns back
    /// to the resting pose after a moment. After tumbling or travelling, and now and then while idle,
    /// look over at the cursor wherever it is (a glance), getting upright again on the way.
    /// </summary>
    private void UpdateFace(float dt)
    {
        _turning = false;
        _crackGaze = null;
        if (SlingAim is { } aim && State == ToyState.Intact)
        {
            // Held in a slingshot: face where it will fly, as if eyeing a target a few cubes away.
            W = Vector3.Zero;
            _faceCalm = 0; _haveHeading = true; _sinceLook = 0;
            (_toYaw, _toPitch) = SlingHeading(aim);
            TurnToHeading(dt);
            return;
        }
        if (Fleeing && State == ToyState.Intact && _roamTarget is { } runTo)
        {
            // Running off: wary, it keeps turning to watch the cursor; scared, it turns toward where it runs.
            W = Vector3.Zero;
            if (_upright && MathF.Abs(Quaternion.Dot(Q, _uprightQ)) < 1 - 1e-6f) _upright = false;
            var watch = !Dashing && Cursor is { } fc ? fc : runTo;
            (_toYaw, _toPitch) = HeadingToward(watch - P);
            _faceCalm = 0; _haveHeading = true;
            TurnToHeading(dt);
            return;
        }
        // Floating eyes (a rearrange) keep turning to look: only they show the heading then.
        if (!_eyesFloat && (State != ToyState.Intact || !Calm) || _roamTarget != null)
        {
            _faceCalm = 0; _upright = false; _haveHeading = false; _settling = false;
            return;
        }
        if (_act == IdleAct.Roll) return;               // the roll drives the pose; righting waits until it's over
        if (_act == IdleAct.Blend) return;              // hiding: the body holds still, it doesn't turn to look
        // Still lying tilted (let go without a spin, say): gravity tips it onto a face first.
        // A die lies still until the pips have gone.
        if (!_landed || _die > 0) { _faceCalm = 0; return; }
        _faceCalm += dt;
        _sinceLook += dt;
        W = Vector3.Zero;                               // the heading drives the pose now: no residual drift
        if (_upright && MathF.Abs(Quaternion.Dot(Q, _uprightQ)) < 1 - 1e-6f) { _upright = false; _haveHeading = false; }

        if (_settling) { TurnToHeading(dt); return; }   // just put down: lies flat first, the way it was left

        bool awake = _sleep == 0 && !_sleepWanted;
        if (LookAtCrack(dt, awake)) { TurnToHeading(dt); return; }
        if (awake && _glance <= 0 && (_peekWait -= dt) <= 0)
        {
            // With something to say it peeks at the cursor more often, and plainly (never doubtful).
            _peekWait = Eager ? Rand(6, 14) : Rand(15, 40);
            // Half the time a peek at the cursor, else a look off somewhere else (even with the cursor
            // near), so it doesn't only ever stare at the cursor.
            if ((Eager || _rng.Next(2) == 0) && Cursor is { } c)
            {
                _glanceAt = c; _glance = GlanceTime;
                if (!Eager) PeekLook((float)GlanceTime);   // now and then a doubtful, winking or pleased one
            }
            else if (_rng.Next(2) == 0 && RandomLeftover() is { } left)
            {
                _glanceAt = left; _glance = GlanceTime;       // one of its old shells, or the panel
                switch (_rng.Next(8))                          // mostly a plain look, else sizing it up
                {
                    case 0: case 1: Express(Look.Peer, (float)GlanceTime); break;   // peering at it
                    case 2: LookDoubtful((float)GlanceTime); break;                 // was that me?
                    case 3: _wide = 0.8f; break;                                    // oh, that's there
                }
            }
            else LookOff(Rand(0, MathF.Tau));
        }
        if (!_haveHeading && _faceCalm >= FaceBackAfter)
        {
            // Settled after a tumble or a trip: glance at the cursor; asleep or no cursor: the resting pose.
            _haveHeading = true;
            _toYaw = RestingYaw(_rng.Next(2) == 0 ? -1 : 1); _toPitch = RestPitch;
            if (awake && Cursor is { } c) { _glanceAt = c; _glance = GlanceTime; }
        }

        // Something to look at: a glance (a new window, a peek at the cursor), else a nearby cursor.
        Vector2? at = null;
        bool following = false;
        if (awake)
        {
            if (_glance > 0) at = _glanceAt;
            else if (Cursor is { } c && FollowsCursor(c)) { at = c; following = true; }
        }
        if (at is { } p)
        {
            var (yaw, pitch) = HeadingToward(p - P);
            float fromYaw = _toYaw, fromPitch = _toPitch;
            if (MathF.Abs(WrapAngle(yaw - _toYaw)) > YawStep * StepHold)
                _toYaw = WrapAngle(MathF.Round(yaw / YawStep) * YawStep);
            if (MathF.Abs(pitch - _toPitch) > PitchStep * StepHold)
                _toPitch = MathF.Round(pitch / PitchStep) * PitchStep;
            if (following) _turned += MathF.Abs(WrapAngle(_toYaw - fromYaw)) + MathF.Abs(_toPitch - fromPitch);
            _haveHeading = true;
            _sinceLook = 0;
        }
        else if (_faceCalm < FaceBackAfter) return;   // just settled: give it a moment
        else
        {
            if (_sinceLook > FaceBackAfter)
            {
                _toPitch = RestPitch;                                       // stop looking up or down
                // Left facing behind, square on or side on: turn to some angle on the same side that
                // shows it as a cube. Once there it stays, so this picks only once per spell.
                float a = MathF.Abs(_toYaw);
                if (a < RestMinYaw || a > MathF.PI / 2 - RestMinYaw) _toYaw = RestingYaw(_toYaw > 0 ? 1 : -1);
            }
        }

        TurnToHeading(dt);
    }

    /// <summary>Turn toward the chosen heading: righted first if tilted, then the two angles eased.</summary>
    private void TurnToHeading(float dt)
    {
        if (!_upright)
        {
            var target = Posed(_toYaw, _toPitch);
            float dot = Quaternion.Dot(Q, target);
            if (dot < 0) target = Quaternion.Negate(target);
            float angle = 2 * MathF.Acos(Math.Clamp(MathF.Abs(dot), 0, 1));
            if (angle < 0.002f)
            {
                _yaw = _toYaw; _pitch = _toPitch; _upright = true;
                _settling = false;
                _meh = false;                           // righted: the unimpressed look from a swipe ends
                _swipes = 0;
                Q = _uprightQ = Posed(_yaw, _pitch);
                return;
            }
            float speed = _settling ? MathF.Max(RightingSpeed, angle * SettleRate) : RightingSpeed;   // just put down: flat at once
            Q = Quaternion.Normalize(Quaternion.Slerp(Q, target, MathF.Min(1, speed * dt / angle)));
            _turning = true;
            return;
        }

        // Upright: ease the two angles (yaw the short way round), so the upright edges never lean.
        float k = 1 - MathF.Exp(-12f * dt);
        float dy = WrapAngle(_toYaw - _yaw), dp = _toPitch - _pitch;
        if (MathF.Abs(dy) < HeadingSnap && MathF.Abs(dp) < HeadingSnap) { _yaw = _toYaw; _pitch = _toPitch; }
        else
        {
            _yaw = WrapAngle(_yaw + Math.Clamp(dy * k, -5 * dt, 5 * dt));
            _pitch += dp * k;
            _turning = true;
        }
        var q = Posed(_yaw, _pitch);
        if (q != _uprightQ) Q = _uprightQ = q;
    }

    private void UpdateEyes(float dt)
    {
        UpdateDie(dt);
        if (_ouch > 0) _ouch = MathF.Max(0, _ouch - dt);
        if (_wide > 0) _wide = MathF.Max(0, _wide - dt);
        if (_skew > 0) _skew = _sleep > 0 ? 0 : MathF.Max(0, _skew - dt);
        if (State != ToyState.Intact) _skew = _skewDrawn = 0;  // eyes not drawn while broken (nor skewed while floating)

        // Blink now and then while awake; each blink is a few frames.
        if (_blink >= 0)
        {
            _blink += dt;
            if (_blink >= BlinkTime) { _blink = -1; _blinkWait = Rand(6, 12); }
        }
        else if ((State == ToyState.Intact || _eyesFloat) && _sleep == 0 && (_blinkWait -= dt) <= 0)
        {
            _blink = 0;
        }
        // Moving to another face after landing: switch while the eyes are shut (or closed asleep).
        if (_eyesTo is { } to && (_blink < 0 || _blink >= BlinkTime / 2 || _sleep > 0.4f))
        {
            (_eyeFace, _eyeU, _eyeV) = to;
            _eyesTo = null;
        }

        // Gaze: toward a new window, else a nearby cursor; down while typing.
        var look = Vector2.Zero;
        if ((Calm || _eyesFloat) && _sleep == 0)
        {
            Vector2? toward = _glance > 0 ? _glanceAt : Cursor is { } c && Vector2.Distance(c, P) < LookRange && FollowsCursor(c) ? c : null;
            // Shrinks as the cursor nears the middle, so it doesn't flick about right over the cube.
            if (toward is { } at && Vector2.Distance(at, P) is var dist && dist > 0.5f)
                look = (at - P) / dist * (Edge * 0.12f * MathF.Min(1, dist / BodyRadius));
        }
        if (Fleeing && !Dashing && Cursor is { } fc && Vector2.Distance(fc, P) is var fd && fd > 0.5f)
            look = (fc - P) / fd * (Edge * 0.12f);              // looking back at the cursor while it backs off
        // Tossing a plane: eyes on the way it goes, then on the plane till it is down.
        if (_tossNext != null) look = _tossDir * (Edge * 0.12f);
        else if (FlyerSeen is { } fs && Calm && _roamTarget == null && Vector2.Distance(fs, P) > 1)
            look = Vector2.Normalize(fs - P) * (Edge * 0.12f);
        if (_crackGaze is { } cg) look = cg;                // eyeing a crack in its own glass
        if (_nod > 0.02f) look = new Vector2(look.X * 0.5f, Edge * 0.12f);
        if (_working && Calm) look = new Vector2(0, Edge * 0.12f);   // watching the level rise
        if (Vector2.DistanceSquared(look, _eyeLookTarget) > GazeStep * GazeStep || look == Vector2.Zero) _eyeLookTarget = look;
        _eyeLook += (_eyeLookTarget - _eyeLook) * (1 - MathF.Exp(-10f * dt));
        if (Vector2.DistanceSquared(_eyeLook, _eyeLookTarget) <= 0.01f) _eyeLook = _eyeLookTarget;
    }

    /// <summary>Draw the eyes on the eye face, after the glass (faint when that face looks away).</summary>
    private void DrawEyes(Renderer r, Matrix3x2 deform) => DrawEyes(r, deform, _eyeFace, _eyeU, _eyeV);

    private void DrawEyes(Renderer r, Matrix3x2 deform, Vector3 eyeFace, Vector3 eyeU, Vector3 eyeV)
    {
        float skew = _skewDrawn = SkewAmount;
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
        float alpha = (0.28f + 0.67f * facing) * (1 - _die);
        if (alpha <= 0) return;
        float sep = Edge * 0.2f, hgt = Edge * 0.34f, y0 = -Edge * 0.05f, lw = Edge * 0.095f * s;
        var white = new Rgb(255, 255, 255);

        var strokes = new List<(Vector3 A, Vector3 B)>(4);
        foreach (int side in new[] { -1, 1 })
        {
            float cx = side * sep + gx, cy = y0 + gy;
            Vector3 V(float x, float y) => Pt(cx + x, cy + y);
            if (_sleep > 0.4f || _drowsy > 0.9f)
                strokes.Add((V(-hgt * 0.38f, hgt / 2), V(hgt * 0.38f, hgt / 2)));                      // closed, on the eyes' bottom
            else if (_ouch > 0 || Dashing)
            {
                float k = hgt * 0.4f;                                                                   // > <
                strokes.Add((V(side * k, -k), V(-side * k * 0.25f, 0)));
                strokes.Add((V(-side * k * 0.25f, 0), V(side * k, k)));
            }
            else if (_meh)
                strokes.Add((V(-hgt * 0.32f, 0), V(hgt * 0.32f, 0)));                                  // - -
            else if (_skewLook == Look.Pleased && skew > 0 && _drowsy == 0)
            {
                // ^ ^: the stroke folds at its top into a little arch, its ends spreading on the bottom.
                float bottom = hgt / 2, k = hgt * 0.3f;
                var foot = new Vector2(k * skew, -hgt * 0.1f * skew);
                var apex = new Vector2(0, -hgt + (hgt - 2.2f * k) * skew);
                strokes.Add((V(-foot.X, bottom + foot.Y), V(apex.X, bottom + apex.Y)));
                strokes.Add((V(apex.X, bottom + apex.Y), V(foot.X, bottom + foot.Y)));
            }
            else if (_skewLook == Look.Flat && skew > 0 && _drowsy == 0)
            {
                // - -: the stroke sinks to the middle and widens into a dash.
                float half = hgt / 2 * (1 - skew), k = hgt * 0.32f * skew;
                strokes.Add((V(-k, -half), V(k, half)));
            }
            else if (_skewLook is Look.Cross or Look.Sorry && skew > 0 && _drowsy == 0)
            {
                // \ / or / \: the strokes lean, their tops apart or together.
                float k = hgt * 0.2f * skew * side * (_skewLook == Look.Cross ? 1 : -1), top = -hgt / 2 + hgt * 0.36f * skew;
                strokes.Add((V(k, top), V(-k, hgt / 2)));
            }
            else
            {
                float open = Fleeing ? 0.5f : _wide > 0 ? 1.3f : 1f;   // backing off: narrowed, wary
                open *= _skewLook switch
                {
                    Look.Doubt when side == _skewSide => 1 - 0.5f * skew,          // one eye narrowed
                    Look.Wink when side == _skewSide => 1 - skew,                   // one eye shut
                    Look.Peer => 1 - 0.55f * skew,                                  // both narrowed
                    _ => 1,
                };
                if (_blink >= 0) open *= 1 - 0.85f * MathF.Sin(MathF.PI * _blink / BlinkTime);
                open *= 1 - 0.8f * _drowsy;
                // Standing on its bottom end (v points down): opening less only lowers the top.
                float half = hgt / 2 * open, bottom = hgt / 2;
                if (half < lw * 0.3f) strokes.Add((V(-hgt * 0.16f, bottom), V(hgt * 0.16f, bottom)));  // shut: a dash
                else strokes.Add((V(0, bottom - 2 * half), V(0, bottom)));
            }
        }
        // A dark edge under the white strokes, so they read on light glass over a light background.
        float pad = 1.5f * MathF.Sqrt(s);
        foreach (var (a, b) in strokes) r.LineShadow(a, b, alpha * 0.45f, lw, pad);
        foreach (var (a, b) in strokes) r.Line(a, b, white, alpha, lw, true);
    }
}
