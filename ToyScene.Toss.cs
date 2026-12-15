using System.Numerics;

namespace DeskShardling;

/// <summary>
/// Toss: an idle act in which the cube throws a small glass paper plane, a copy of itself. It does so
/// on a hop or a spin (letting go at the top, or as it comes round) and watches it fly till it touches
/// down, slides a bit and stops. There it stays as a husk (breaks at a touch, counts toward
/// <see cref="MaxHusks"/>).
///
/// The flight is a point mass with a body frame, the way a paper plane flies: gravity, drag, and lift
/// across its way along the plane's "up". Lift grows with the square of the speed, so a fast plane
/// climbs, slows, sinks, speeds up and climbs again (the phugoid: a swooping path, slowly dying out);
/// thrown hard it may loop. Banking tips the lift sideways, so it curves; dihedral rolls it back toward
/// level, against a trim that differs each throw (straight, curving, spiralling down). Each throw
/// differs in speed, angle, heading, trim and a slow wobble of the roll.
///
/// The flight is tried out before the throw, so the plane stays on the screens all the way (across
/// monitors too, never through a gap between them) and comes down clear of the cube and of the husks
/// already lying about. While in the air it is drawn on its own small layer, which the window moves
/// along with it.
/// </summary>
public sealed partial class ToyScene
{
    private const float TossScale = 0.65f;              // the copy against the cube's size
    private const double TossGrow = 0.18;               // seconds growing out of the cube to full size
    private const float TossClear = 2.5f;               // body radii it must land clear of the cube

    // Flight, in DIPs and seconds (slowed down from a real paper plane to suit the screen). The lift
    // coefficient is set so the plane flies level at its trim speed; the swoops' period follows from
    // that speed and the gravity, about 2.5 s here.
    private const float TossGravity = 220f;             // DIPs/s^2
    private const float TossGlide = 7f;                  // lift over drag: a paper plane's glide
    private const float TossDihedral = 2.5f;            // rad/s of roll back toward level per unit of wing tilt
    private const float TossSlide = 6f;                 // per second, the slide on the desk dying out
    private const float TossDropMin = 30f, TossDropMax = 90f;    // DIPs at size 1: its floor below the cube's
    private const float TossTurnRate = 14f;             // per second: the drawn body follows its way this fast
    private const float TossNearMin = 40f, TossNearMax = 150f;   // DIPs from the cursor an aimed throw comes to rest
    private const int TossAimTries = 60, TossTries_ = 90;          // aimed tries first, then any way at all
    private const int TossTargetFrom = MaxHusks - 2;    // husks lying about from which junk is thrown at an old one
    private const float TossTargetFar = 4f;             // body radii a target must lie from the cube (else it's just a drop)

    // Glass junk instead: a small copy of a Morph shape, lobbed, tumbling, bouncing a few times and sliding to a stop.
    private const float JunkScale = 0.55f;              // against the Morph shape at full size
    private const float JunkBounce = 0.45f;             // of its speed into the floor it keeps, up again
    private const float JunkScuff = 0.75f;              // of its speed along the floor it keeps at a bounce
    private const float JunkSettle = 70f;               // DIPs/s into the floor below which it stays down

    private sealed class Flyer
    {
        public Vector3 X, V;                            // desk frame: x right, y down (gravity), z depth; velocity
        public Vector3 Up = -Vector3.UnitY;             // the plane's "up", across its way: where its lift points
        public float Lift0, Roll0, Wobble, WobbleRate, WobblePhase;   // per throw: lift coefficient, roll trim, its wobble
        public float Drop;                              // how far below the cube's own floor it comes down
        public Rect Area;                               // all it shows on screen from throw to rest (DIPs)
        public Vector3 Shift0;                          // where it really left from, against the plan: shown, fading out
        public float Pending;                           // seconds not yet stepped (it steps in fixed steps)
        public double Age;
        public bool Landed;
        public bool Junk;                               // glass junk, not a plane: no lift, it tumbles and bounces
        public Quaternion Rot = Quaternion.Identity;    // junk: its turn (desk frame)
        public Vector3 Spin;                            // junk: its tumbling, axis times rad/s (desk frame)
        public PlaneFace[]? Faces;                      // junk: its shape, about its centre, DIPs at size 1
        public int Seed, Bounces;
        public float Knocked;                           // the hardest bounce since last asked (DIPs/s into the floor)
        public Husk? Target;                            // junk: the husk it is thrown at, breaking both where it first comes down
        public bool Hit;                                // junk: it has come down on its target
        public List<Vector2>? Touches;                  // junk in play (not a trial run): where it met the floor since last asked

        public Flyer Clone() => new()
        {
            X = X, V = V, Up = Up, Drop = Drop, Area = Area, Junk = Junk, Rot = Rot, Spin = Spin, Faces = Faces, Seed = Seed, Target = Target, Lift0 = Lift0, Roll0 = Roll0, Wobble = Wobble, WobbleRate = WobbleRate, WobblePhase = WobblePhase,
        };
    }

    private Flyer? _flyer;
    private Flyer? _tossNext;                           // planned at the act's start, let go at the fling
    private Husk? _flyerHusk;                           // the plane as drawn this frame
    private Vector2 _tossDir;                           // the way it is thrown, on screen (for the eyes)
    private float _tossAtU;                             // act progress at which it lets go

    /// <summary>The thrown plane while it flies, for the window to draw on its own layer; null otherwise.</summary>
    public Husk? FlyerHusk => _flyerHusk;

    /// <summary>The husk the last plane became on landing, for the window to keep it on the plane's own layer.</summary>
    public int LandedFlyerId { get; private set; } = -1;

    /// <summary>All a planned or flying plane will show on screen (DIPs), for the window to make its layer; null otherwise.</summary>
    public Rect? FlyerArea => (_flyer ?? _tossNext)?.Area;

    /// <summary>The most the flyer's layer must hold around its centre (at the largest size).</summary>
    public static float FlyerViewRadius => PlaneFaces().Max(f => MathF.Max(f.A.Length(), MathF.Max(f.B.Length(), f.C.Length()))) *
                                           TossScale * MaxSize + 8;

    private readonly record struct PlaneFace(Vector3 A, Vector3 B, Vector3 C, Vector3 Out, bool BC = true);   // BC: draw that side

    /// <summary>
    /// A classic dart, nose along +X, +Y down, about its centre, in DIPs at size 1: each wing a long
    /// triangle from the nose back to the tail, raised a little at the tip; under the fold two keel
    /// halves, deepest at the tail, opened a little into a V.
    /// </summary>
    private static PlaneFace[] PlaneFaces()
    {
        const float L = Edge;
        Vector3 nose = new(1.7f * L, 0, 0), tail = new(-1.3f * L, 0, 0);
        var faces = new List<PlaneFace>();
        foreach (float side in new[] { 1f, -1f })
        {
            faces.Add(new PlaneFace(nose, tail, new Vector3(-1.3f * L, -0.15f * L, 1.1f * L * side), new Vector3(0, -1, 0)));
            faces.Add(new PlaneFace(nose, tail, new Vector3(-1.3f * L, 0.4f * L, 0.07f * L * side), new Vector3(0, 0.2f, side)));
        }
        var c = faces.Aggregate(Vector3.Zero, (a, f) => a + (f.A + f.B + f.C) / 3) / faces.Count;
        return faces.Select(f => new PlaneFace(f.A - c, f.B - c, f.C - c, f.Out)).ToArray();
    }

    /// <summary>
    /// A piece of glass junk: one of the shapes the cube's own pieces make in a Morph act (see
    /// <see cref="MorphShapes"/>), small, about its centre, DIPs at size 1. Drawn like the cube's pieces:
    /// the two legs of each triangle as lines, not the long side. Null if none could be grown.
    /// </summary>
    private PlaneFace[]? JunkFaces()
    {
        if (MorphShapes.Generate(_rng) is not { } tris) return null;
        var c = tris.Aggregate(Vector3.Zero, (a, t) => a + t.Centroid) / tris.Count;
        return tris.Select(t => new PlaneFace((t.A - c) * JunkScale, (t.B - c) * JunkScale, (t.C - c) * JunkScale,
                                              t.Centroid - c, BC: false)).ToArray();
    }

    // The desk frame and the screen: the view's tilt takes desk depth z to screen y (and height up the screen).
    private static readonly Quaternion DeskTilt = Quaternion.CreateFromAxisAngle(Vector3.UnitX, RestPitch);
    private static readonly float DepthToScreen = -MathF.Sin(RestPitch);
    private static Vector3 DeskOf(Vector2 screenGround, float height) => new(screenGround.X, -height, screenGround.Y / DepthToScreen);
    private static Vector2 GroundOf(Vector3 x) => new(x.X, x.Z * DepthToScreen);
    private static Vector2 SeenOf(Vector3 x) => GroundOf(x) - new Vector2(Down.X, Down.Y) * -x.Y;

    /// <summary>Plan a throw that stays on the screens and lands clear of the cube and the husks; false if none does.</summary>
    /// <param name="lift">How high above its usual height the cube will be when it lets go.</param>
    private bool PlanToss(float lift)
    {
        if (_flyer != null || !HuskRoom || Field == null || State != ToyState.Intact) return false;
        var field = Field;                              // every monitor (just this one with StayOnScreen)
        int kind = TossKind;
#if DEBUG
        // Debug aid: DS_TOSS_KIND=plane|junk throws only that.
        if (kind == 0) kind = Environment.GetEnvironmentVariable("DS_TOSS_KIND") switch { "plane" => 1, "junk" => 2, _ => 0 };
#endif
        // Junk is thrown toward the cursor, to be seen (and heard: it lands with taps), coming to rest
        // near it but not on it, and never flying through it. With no cursor on a screen it goes any way.
        // A plane goes its own way: it is there to be watched, its curving flight can't aim well anyway.
        var aim = Cursor is { } cur && Vector2.DistanceSquared(field.Confine(cur, 0).p, cur) < 0.01f &&
                  Vector2.Distance(cur, P) > TossClear * BodyRadius + TossNearMin ? cur : (Vector2?)null;
        float aimHeading = aim is { } a ? MathF.Atan2((a.Y - P.Y) / DepthToScreen, a.X - P.X) : 0;
        // With many husks about, junk goes for an old one a fair way off instead, clearing it away (and
        // the one lying most over it) rather than the oldest just breaking when a new one comes.
        var target = _husks.Count >= TossTargetFrom
            ? _husks.Where(h => h.Revealed && Vector2.Distance(h.Center, P) > TossTargetFar * BodyRadius).Take(3).ToList()
            : [];
        if (kind == 0 ? _rng.Next(2) == 0 : kind == 2) return PlanJunk(lift, field, aim, aimHeading, target);
        float reach = FlyerViewRadius * _size / MaxSize;
        for (int i = 0; i < 60; i++)
        {
            // Speed against the trim speed decides the swoops: a little over glides in long waves, well
            // over climbs steeply (and may loop). Pitched up a little, sometimes level or a bit down.
            float trim = Rand(115, 150);
            float speed = trim * Rand(1.3f, 2.3f);
            float heading = Rand(0, MathF.Tau), pitch = Rand(-0.05f, 0.5f);
            var dir = new Vector3(MathF.Cos(heading) * MathF.Cos(pitch), -MathF.Sin(pitch), MathF.Sin(heading) * MathF.Cos(pitch));
            var f = new Flyer
            {
                X = DeskOf(P, Edge * 0.6f * _size + lift),     // out of its top
                V = dir * speed,
                Lift0 = TossGravity / (trim * trim),
                Roll0 = Rand(-0.9f, 0.9f) * Rand(0, 1),         // mostly near straight, now and then a strong curve
                Wobble = Rand(0.2f, 0.6f),
                WobbleRate = Rand(0.6f, 1.4f),
                WobblePhase = Rand(0, MathF.Tau),
                // There is no real desk to land on: its floor may as well lie lower than the cube's, so it
                // has more height to glide down (and comes down lower on the screen).
                Drop = Rand(TossDropMin, TossDropMax) * _size,
            };
            f.Up = Vector3.Normalize(-Vector3.UnitY - Vector3.Dot(-Vector3.UnitY, dir) * dir);
            float boost = 1;
            if (!TryThrow(f, reach, field, i, null, ref boost)) continue;
            var flat = new Vector2(dir.X, dir.Z * DepthToScreen);
            _tossDir = flat.LengthSquared() > 1e-6f ? Vector2.Normalize(flat) : Vector2.UnitX;
            return true;
        }
        TossTries = -1;
        return false;
    }

    /// <summary>Plan a piece of glass junk, lobbed: a steeper throw, tumbling, on the same kind of lower floor.</summary>
    private bool PlanJunk(float lift, Playfield field, Vector2? aim, float aimHeading, List<Husk> targets)
    {
        if (JunkFaces() is not { } faces) return false;
        float reach = faces.Max(fc => MathF.Max(fc.A.Length(), MathF.Max(fc.B.Length(), fc.C.Length()))) * _size + 8;
        float boost = 1;
        int targetTries = targets.Count * TossAimTries / 2;
        for (int i = 0; i < targetTries + TossTries_; i++)
        {
            // The oldest targets first, then the cursor, then anywhere.
            var target = i < targetTries ? targets[i / (TossAimTries / 2)] : null;
            if (target != null && i % (TossAimTries / 2) == 0) boost = 1;
            int k = i - targetTries;
            bool aimed = target != null || aim != null && k >= 0 && k < TossAimTries;
            if (k == 0) boost = 1;
            var goal = target?.Center ?? aim ?? P;
            float goalHeading = target != null ? MathF.Atan2((goal.Y - P.Y) / DepthToScreen, goal.X - P.X) : aimHeading;
            float heading = aimed ? goalHeading + Rand(-0.25f, 0.25f) : Rand(0, MathF.Tau), pitch = Rand(0.3f, 0.9f);
            float speed = Rand(170, 300) * (aimed ? boost : 1);
            float drop = Rand(TossDropMin, TossDropMax) * _size;
            var from = DeskOf(P, Edge * 0.6f * _size + lift);
            if (target != null)
            {
                // A husk is small: worked out rather than tried. With no lift it falls in a plain arc; it
                // comes down on its floor (drop below) where it shows over the husk's centre.
                var ground = target.Center - new Vector2(Down.X, Down.Y) * drop;
                float dx = ground.X - from.X, dz = ground.Y / DepthToScreen - from.Z, range = MathF.Sqrt(dx * dx + dz * dz);
                float fall = drop - from.Y + range * MathF.Tan(pitch);      // how far it must come down from its top, as if thrown flat
                if (fall <= 0) continue;
                heading = MathF.Atan2(dz, dx);
                speed = MathF.Sqrt(TossGravity * range * range / (2 * MathF.Cos(pitch) * MathF.Cos(pitch) * fall));
                if (speed is < 100 or > 450) continue;
            }
            var dir = new Vector3(MathF.Cos(heading) * MathF.Cos(pitch), -MathF.Sin(pitch), MathF.Sin(heading) * MathF.Cos(pitch));
            var axis = Vector3.Normalize(new Vector3(Rand(-1, 1), Rand(-1, 1), Rand(-1, 1)) + new Vector3(0.01f, 0, 0));
            var f = new Flyer
            {
                X = from,
                V = dir * speed,
                Junk = true,
                Faces = faces,
                Rot = Quaternion.CreateFromAxisAngle(axis, Rand(0, MathF.Tau)),
                Spin = Vector3.Normalize(new Vector3(Rand(-1, 1), Rand(-1, 1), Rand(-1, 1)) + new Vector3(0, 0, 0.01f)) * Rand(5, 12),
                Seed = _rng.Next(),
                Drop = drop,
                Target = target,
            };
            if (!TryThrow(f, reach, field, i, target == null && aimed ? goal : null, ref boost)) continue;
            var flat = new Vector2(dir.X, dir.Z * DepthToScreen);
            _tossDir = flat.LengthSquared() > 1e-6f ? Vector2.Normalize(flat) : Vector2.UnitX;
            return true;
        }
        TossTries = -1;
        return false;
    }

    /// <summary>
    /// Fly a throw through first: on screen all the way (across monitors, never through a gap), landing
    /// clear of the cube and the husks. If it does, it is the next throw, with the area it will show in.
    /// Aimed at <paramref name="near"/>: it must also come to rest near it without passing through it;
    /// <paramref name="boost"/> learns from a throw that falls short or flies past.
    /// </summary>
    private bool TryThrow(Flyer f, float reach, Playfield field, int tried, Vector2? near, ref float boost)
    {
        {
            var sim = f.Clone();
            bool fits = true;
            var lo = SeenOf(sim.X);
            var hi = lo;
            for (int k = 0; k < 20 / FlyerStep && fits; k++)
            {
                if (StepFlyerOnce(sim)) break;
                var seen = SeenOf(sim.X);
                lo = Vector2.Min(lo, seen);
                hi = Vector2.Max(hi, seen);
                fits = Vector2.DistanceSquared(field.Confine(seen, reach).p, seen) < 0.01f;   // all of it on a screen, not in a gap
                if (near is { } c && Vector2.Distance(seen, c) < reach) fits = false;         // not through the cursor
            }
            var rest = SeenOf(sim.X);
            if (f.Target is { } t)
            {
                // Thrown at a husk: it must come down on it (well inside, not just grazing its edge).
                float got = Vector2.Distance(rest, P), want = Vector2.Distance(t.Center, P);
                if (sim.Landed && got > 1) boost = Math.Clamp(boost * Math.Clamp(MathF.Sqrt(want / got), 0.75f, 1.35f), 0.5f, 2.5f);
                if (!fits || !sim.Hit || Vector2.Distance(rest, t.Center) > 0.5f * t.Radius) return false;
            }
            else if (near is { } n && sim.Landed)
            {
                float want = Vector2.Distance(n, P), got = Vector2.Distance(rest, P);
                if (got > 1) boost = Math.Clamp(boost * Math.Clamp(MathF.Sqrt(want / got), 0.75f, 1.35f), 0.5f, 2.5f);
                float d = Vector2.Distance(rest, n);
                if (d < TossNearMin || d > TossNearMax) return false;
            }
            if (f.Target == null)
            {
                if (!fits || !sim.Landed || Vector2.Distance(rest, P) < TossClear * BodyRadius) return false;
                // A plane comes to rest clear of the husks; junk may come down among them, breaking what it lands on.
                if (!f.Junk && _husks.Any(h => Vector2.Distance(h.Center, rest) < h.Radius + reach)) return false;
            }
            TossTries = tried + 1;
            TossAimed = near != null;
            TossTargeted = f.Target != null;
            LandedFlyerId = -1;
            float pad = reach + 20;                     // and a little for where the act has it when it lets go
            f.Area = new Rect(lo.X - pad, lo.Y - pad, hi.X - lo.X + 2 * pad, hi.Y - lo.Y + 2 * pad);
            _tossNext = f;
            return true;
        }
    }

    internal static int TossTries;                      // test: throws tried before one fitted (-1: none did)
    internal static readonly List<Vector2> TossTouchLog = [];   // test: where junk met the floor (with LogTouches)
    internal static bool LogTouches;
    internal static bool TossTargeted;                  // test: the last throw planned was at a husk
    internal static bool TossAimed;                     // test: the last throw planned was aimed at the cursor
    internal static int TossKind;                       // test: 0 either, 1 plane, 2 glass junk

    /// <summary>
    /// Fit the hop or spin just set up (see <see cref="StartAct"/>) for throwing: a plain hop lets go at
    /// the top, a hop with a turn as it comes round, a spin about the vertical near the end of its turn,
    /// as with a hammer throw. No room to land the plane: the act goes on without one.
    /// </summary>
    private void StartToss(float headroom, float calm)
    {
        float lift = 0;
        if (_act == IdleAct.Hop)
        {
            float maxHop = MathF.Min(Edge * 1.3f * _size, headroom);
            bool twirl = _rng.Next(2) == 0;
            _variant = twirl ? HopTwirl : 0;
            _hopHeight = twirl ? maxHop : maxHop * Rand(0.7f, 1) * calm;
            _spinAxis = Vector3.UnitY * (_rng.Next(2) == 0 ? -1 : 1);
            _actDur = twirl ? 0.85 : Rand(0.6f, 0.8f);
            _tossAtU = twirl ? 0.68f : 0.6f;            // the top of the hop is at 0.6
            lift = _hopHeight * (twirl ? 0.95f : 1);
        }
        else
        {
            _variant = 0;
            _spinTurns = 1;
            _spinAxis = Vector3.UnitY * (_rng.Next(2) == 0 ? -1 : 1);
            _actDur = Rand(0.8f, 1.0f);
            _tossAtU = 0.72f;
        }
        if (!PlanToss(lift)) _tossNext = null;
    }

    /// <summary>Each step of the act: let the plane go at the planned moment, from where the cube shows.</summary>
    private void CheckTossMoment(float u)
    {
        if (_tossNext is not { } f || u < _tossAtU) return;
        _tossNext = null;
        // Out of its top, wherever the act has it now (up in a hop). It flies the planned way (that one
        // fits the screens and its layer); the difference from where it really leaves only shows, and
        // fades out over the first moments.
        f.Shift0 = DeskOf(P, Edge * 0.6f * _size + MathF.Max(0, -_idleOff.Y / MathF.Abs(Down.Y))) - f.X;
        if (f.Junk) f.Touches = [];
        _flyer = f;
        _flyerFresh = true;
    }

    private const float FlyerStep = 1 / 120f;           // seconds: fixed, so the flight is the one planned whatever the frame rate
    private const float FlyerShiftFade = 0.4f;          // seconds the start's difference from the plan takes to fade out

    /// <summary>Move a flyer on by <paramref name="dt"/>, in fixed steps; true once it has come to rest.</summary>
    private static bool StepFlyer(Flyer f, float dt)
    {
        f.Pending += dt;
        for (; f.Pending >= FlyerStep; f.Pending -= FlyerStep)
            if (StepFlyerOnce(f)) return true;
        return false;
    }

    /// <summary>One fixed step of a flyer; true once it has come to rest on the desk.</summary>
    private static bool StepFlyerOnce(Flyer f)
    {
        const float dt = FlyerStep;
        f.Age += dt;
        if (f.Junk) return StepJunk(f);
        var up = -Vector3.UnitY;
        if (!f.Landed)
        {
            float v = f.V.Length();
            var fwd = f.V / v;
            // Gravity, drag back along its way, lift along its "up".
            float lift = f.Lift0 * v * v;
            var acc = new Vector3(0, TossGravity, 0) - fwd * (lift / TossGlide) + f.Up * lift;
            f.V += acc * dt;
            f.X += f.V * dt;
            fwd = Vector3.Normalize(f.V);
            f.Up = Vector3.Normalize(f.Up - Vector3.Dot(f.Up, fwd) * fwd);     // stays across its way

            // Roll: the dihedral brings a raised wing back down, against the trim and its slow wobble.
            var wing = Vector3.Cross(fwd, -f.Up);       // one wing's way
            float level = Vector3.Dot(Vector3.Cross(fwd, wing), up);    // 1 flying upright, -1 upside down
            float trim = f.Roll0 + f.Wobble * MathF.Sin((float)f.Age * f.WobbleRate + f.WobblePhase) * 0.5f;
            float roll = (-TossDihedral * Vector3.Dot(wing, up) * level + trim) * dt;
            f.Up = Vector3.Normalize(Vector3.Transform(f.Up, Quaternion.CreateFromAxisAngle(fwd, roll)));

            if (f.X.Y >= f.Drop && f.V.Y > 0)
            {
                // Down: on the desk, sliding on with some of its way across it.
                f.X.Y = f.Drop;
                f.V = new Vector3(f.V.X, 0, f.V.Z) * 0.5f;
                f.Landed = true;
            }
            return false;
        }

        // Sliding to a stop, settling flat (nose along the slide, the right way up).
        f.V *= MathF.Exp(-TossSlide * dt);
        f.X += f.V * dt;
        float k = 1 - MathF.Exp(-8 * dt);
        f.Up = Vector3.Normalize(Vector3.Lerp(f.Up, up, k));
        return f.V.Length() < 4 && Vector3.Dot(f.Up, up) > 0.999f;
    }

    /// <summary>One fixed step of glass junk: falling and tumbling, bouncing off the floor, then sliding to a stop.</summary>
    private static bool StepJunk(Flyer f)
    {
        const float dt = FlyerStep;
        if (!f.Landed) f.V.Y += TossGravity * dt;
        else
        {
            f.V *= MathF.Exp(-TossSlide * dt);
            f.Spin *= MathF.Exp(-TossSlide * 1.5f * dt);
        }
        f.X += f.V * dt;
        if (f.Landed && f.Touches != null && f.V.LengthSquared() > 16) f.Touches.Add(SeenOf(f.X));   // sliding along the floor
        float turn = f.Spin.Length();
        if (turn > 1e-4f) f.Rot = Quaternion.Normalize(Quaternion.Concatenate(f.Rot, Quaternion.CreateFromAxisAngle(f.Spin / turn, turn * dt)));
        if (!f.Landed && f.X.Y >= f.Drop && f.V.Y > 0)
        {
            f.X.Y = f.Drop;
            float into = f.V.Y;
            f.Knocked = MathF.Max(f.Knocked, into);
            f.Touches?.Add(SeenOf(f.X));
            if (f.Target != null) { f.Hit = f.Landed = true; return true; }   // down on its target: both break
            if (into > JunkSettle)
            {
                // Up again, slower along the floor, its tumble knocked about a bit.
                var rng = new Random(f.Seed + ++f.Bounces);
                f.V = new Vector3(f.V.X * JunkScuff, -into * JunkBounce, f.V.Z * JunkScuff);
                f.Spin = f.Spin * 0.6f + new Vector3((float)rng.NextDouble() - 0.5f, (float)rng.NextDouble() - 0.5f, (float)rng.NextDouble() - 0.5f) * 8;
            }
            else
            {
                f.V = new Vector3(f.V.X, 0, f.V.Z);
                f.Landed = true;
            }
        }
        return f.Landed && f.V.Length() < 4 && f.Spin.Length() < 0.3f;
    }

    /// <summary>Once per step, after the husks: fly the plane on; at rest it becomes a husk.</summary>
    private void UpdateFlyer(float dt)
    {
        if (_flyer == null) { _flyerHusk = null; return; }
        bool rest = StepFlyer(_flyer, dt);
        if (_flyer.Hit) { BreakOnTarget(_flyer); return; }
        if (_flyer.Touches is { Count: > 0 } touches)
        {
            // Coming down on a husk (a bounce, or sliding over one) breaks it, as a touch does; the junk goes on.
            var push = new Vector2(_flyer.V.X, _flyer.V.Z * DepthToScreen);
            if (LogTouches) TossTouchLog.AddRange(touches);
            foreach (var p in touches)
                foreach (var hit in _husks.Where(k => k.Revealed && k.Contains(p)).ToList()) Crumble(hit, p, push);
            touches.Clear();
        }
        if (_flyer.Knocked > 0) { GlassSfx.Knock(_flyer.Knocked * 2); _flyer.Knocked = 0; }   // a small piece: a light tap
        _flyerHusk = FlyerAsHusk(_flyer, dt);
        if (!rest) return;
        if (_flyer.Junk)
        {
            var at = SeenOf(_flyer.X);
            foreach (var under in _husks.Where(k => k.Revealed && k.Contains(at)).ToList()) Crumble(under, at, Vector2.Zero);
        }
        var h = _flyerHusk;
        _flyer = null;
        _flyerHusk = null;
        h.Id = _nextHuskId++;
        LandedFlyerId = h.Id;
        h.Opacity = 1;
        h.Cleared = true;
        _husks.Add(h);
        _husksChanged = true;
        if (_husks.Count > MaxHusks) Crumble(_husks[0], _husks[0].Center, Vector2.Zero);   // full: the oldest goes
    }

    // The way it points while it flies, and once at rest (sliding slowly) the way it was going.
    private Vector3 _flyerNose = Vector3.UnitX;
    private Quaternion _flyerBody = Quaternion.Identity, _flyerBodyLast = Quaternion.Identity;
    private bool _flyerFresh;                           // just let go: the drawn body starts as it is
    internal float FlyerShift => _flyer?.Shift0.Length() ?? 0;   // test: how far the real start was from the planned one
    internal float FlyerTurn;                           // test: how far the drawn body turned this step (radians)

    /// <summary>The plane as glass, the way <see cref="CaptureHusk"/> takes the cube's.</summary>
    private Husk FlyerAsHusk(Flyer f, float dt)
    {
        float grow = 0.3f + 0.7f * Smooth(0, (float)TossGrow, (float)f.Age);
        float scale = (f.Junk ? _size : TossScale * _size) * grow;
        if (f.V.LengthSquared() > 1) _flyerNose = Vector3.Normalize(f.V);
        var fwd = _flyerNose;
        var up = Vector3.Normalize(f.Up - Vector3.Dot(f.Up, fwd) * fwd);
        // Model nose +X, down +Y, wings along Z, onto the plane's own frame in the desk frame, then the view's tilt.
        var side = Vector3.Cross(fwd, -up);
        var body = Quaternion.CreateFromRotationMatrix(new Matrix4x4(
            fwd.X, fwd.Y, fwd.Z, 0,
            -up.X, -up.Y, -up.Z, 0,
            side.X, side.Y, side.Z, 0,
            0, 0, 0, 1));
        // The body has some weight to turn: it follows its way closely but not in one frame, so a stall at
        // the top of a swoop (its way swinging round fast) shows as a quick turn, not a jerk.
        if (_flyerFresh) { _flyerBody = _flyerBodyLast = body; _flyerFresh = false; }
        else _flyerBody = Quaternion.Normalize(Quaternion.Slerp(_flyerBody, body, 1 - MathF.Exp(-TossTurnRate * dt)));
        FlyerTurn = 2 * MathF.Acos(MathF.Min(1, MathF.Abs(Quaternion.Dot(_flyerBody, _flyerBodyLast))));
        _flyerBodyLast = _flyerBody;
        var q = Quaternion.Concatenate(f.Junk ? f.Rot : _flyerBody, DeskTilt);
        var centre = Vector3.Transform(f.X + f.Shift0 * (1 - Smooth(0, FlyerShiftFade, (float)f.Age)), DeskTilt);
        var tint = Tints[_hueIndex];
        var tris = new List<(Husk.Tri t, float z)>();
        foreach (var face in f.Faces ?? PlaneFaces())
        {
            var w = new[] { face.A, face.B, face.C }.Select(v => centre + Vector3.Transform(v * scale, q)).ToArray();
            var n = Vector3.Normalize(Vector3.Cross(w[1] - w[0], w[2] - w[0]));
            if (Vector3.Dot(n, Vector3.Transform(face.Out, q)) < 0) n = -n;
            bool front = n.Z > 0;
            float diffuse = MathF.Max(0, Vector3.Dot(n, Light));
            float spec = front ? MathF.Pow(MathF.Max(0, Vector3.Dot(n, HalfVec)), 24) : 0;
            tris.Add((new Husk.Tri(w, n, [true, face.BC, true], Shade(tint, 0.15f + 0.6f * diffuse + spec), front ? 0.12f + 0.28f * diffuse : 0.07f, front),
                      (w[0].Z + w[1].Z + w[2].Z) / 3));
        }
        var all = tris.SelectMany(t => t.t.W).ToList();
        var outline = Hull.Of(all);
        float lineScale = MathF.Sqrt(_size);
        float pad = 6 * lineScale;
        float minX = all.Min(v => v.X) - pad, maxX = all.Max(v => v.X) + pad;
        float minY = all.Min(v => v.Y) - pad, maxY = all.Max(v => v.Y) + pad;
        var c = outline.Aggregate(Vector2.Zero, (a, p) => a + p) / Math.Max(1, outline.Count);
        return new Husk
        {
            Tris = tris.OrderBy(t => t.z).Select(t => t.t).ToArray(),
            Outline = outline,
            LineScale = lineScale,
            Center = c,
            Radius = outline.Count == 0 ? 0 : outline.Max(p => Vector2.Distance(p, c)),
            Bounds = new Rect(minX, minY, maxX - minX, maxY - minY),
        };
    }

    /// <summary>Touched by the cursor in the air: it breaks like a husk, its chips flying on its way too.</summary>
    private void BreakFlyer(Vector2 at, Vector2 cursorVel)
    {
        if (_flyer is not { } f || _flyerHusk is not { } h) return;
        var seenVel = new Vector2(f.V.X, f.V.Z * DepthToScreen) + new Vector2(Down.X, Down.Y) * f.V.Y;
        _flyer = null;
        _flyerHusk = null;
        LandedFlyerId = -1;
        Crumble(h, at, cursorVel + seenVel);
    }

    /// <summary>
    /// Junk down on the husk it was thrown at: both break, and the husk lying most over that one too
    /// (overlapping, it would look hit as well), but no more. Gone already (touched, or the oldest
    /// making room): the junk just breaks where it comes down.
    /// </summary>
    private void BreakOnTarget(Flyer f)
    {
        var at = SeenOf(f.X);
        var push = new Vector2(f.V.X, f.V.Z * DepthToScreen) + new Vector2(Down.X, Down.Y) * f.V.Y;
        var h = _flyerHusk;
        _flyer = null;
        _flyerHusk = null;
        LandedFlyerId = -1;
        bool onIt = f.Target is { } t0 && _husks.Contains(t0);
        if (onIt && f.Target is { } t)
        {
            var also = _husks.Where(o => o != t && Vector2.Distance(o.Center, t.Center) < 0.5f * (o.Radius + t.Radius))
                             .OrderBy(o => Vector2.Distance(o.Center, t.Center)).FirstOrDefault();
            Crumble(t, at, push);
            if (also != null) Crumble(also, at, push, sound: false);
        }
        if (h != null) Crumble(h, at, push, sound: !onIt);   // one sound for the lot
    }

    /// <summary>Leaving: a plane still in the air breaks with the rest.</summary>
    private void CrumbleFlyer()
    {
        _tossNext = null;
        if (_flyerHusk is { } h) Crumble(h, h.Center, Vector2.Zero, sound: false);
        _flyer = null;
        _flyerHusk = null;
    }

    private void ShiftFlyer(Vector2 d)
    {
        foreach (var f in new[] { _flyer, _tossNext })
            if (f != null) { f.X += new Vector3(d.X, 0, d.Y / DepthToScreen); f.Area = f.Area with { X = f.Area.X + d.X, Y = f.Area.Y + d.Y }; }
        _flyerHusk?.Move(d);
    }

    internal Vector2? FlyerGround => _flyer == null ? null : GroundOf(_flyer.X);   // test: the desk spot under the plane
    internal float FlyerHeight => _flyer == null ? 0 : -_flyer.X.Y;                // test: its height above the desk
    internal Vector2? FlyerSeenAt => _flyer == null ? null : SeenOf(_flyer.X);    // test: where it shows on screen

    /// <summary>For the eyes: where the plane is on screen, while it flies.</summary>
    private Vector2? FlyerSeen => _flyerHusk?.Center;
}
