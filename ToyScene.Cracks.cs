using System.Numerics;

namespace DeskShardling;

/// <summary>
/// Cracks: a hard hit against a screen edge cracks the glass where it struck. Lines run out from the
/// contact point across the face that took the blow, more and longer the harder the hit; they ride
/// on the face as the cube turns, stay a while, then fade as the glass heals. Breaking clears them.
/// Held cracks need no repaint: only their fade does, at the slow in-place rate. Hits of any
/// strength may also knock chips of glass off the struck spot, more the harder (see <see cref="SpawnChips"/>).
/// </summary>
public sealed partial class ToyScene
{
    private const float CrackFrom = 600;                 // impact speed (DIP/s) that starts to crack the glass
    private const double CrackHold = 20, CrackFade = 2;  // seconds shown in full, then fading
    private const int MaxCracks = 6;                     // oldest dropped beyond this
    private const float CrackAlpha = 0.8f, CrackBackAlpha = 0.25f, CrackWidth = 1f;

    private sealed class Crack
    {
        // Body space, unscaled, each with the normal of the face it lies on.
        public readonly List<(Vector3 A, Vector3 B, Vector3 N, float W)> Segs = new();
        public double Age;
        public float S;                                  // how hard the hit was, 0 (just cracked) to 1 (just short of shattering)
    }

    private readonly List<Crack> _cracks = new();

    // Cracked glass gives way sooner: each held crack lowers the shatter speed, more for a harder one,
    // down to a floor. Fading cracks no longer count. A crack made by this very hit doesn't count (Age 0).
    private const float CrackWeaken = 700;               // from a crack at full strength; half that from the lightest
    private const float MinShatterSpeed = 800;

    private float BreakSpeed => MathF.Max(MinShatterSpeed,
        ShatterSpeed - CrackWeaken * _cracks.Where(c => c.Age > 0 && c.Age < CrackHold).Sum(c => 0.5f + 0.5f * c.S));

    private bool CracksFading => _cracks.Any(c => c.Age > CrackHold);

    /// <summary>For the crack test: how far any crack point strays off the cube's surface (DIP, body space).</summary>
    internal float CrackStray => _cracks.SelectMany(c => c.Segs).SelectMany(s => new[] { (P: s.A, s.N), (P: s.B, s.N) })
        .Select(x => MathF.Max(MathF.Abs(Vector3.Dot(x.P, x.N) - Edge / 2),
                     MathF.Max(MathF.Abs(x.P.X), MathF.Max(MathF.Abs(x.P.Y), MathF.Abs(x.P.Z))) - Edge / 2))
        .DefaultIfEmpty(0).Max();

    // Chips: hits knock small flakes of glass off the struck spot, on average a number in proportion
    // to the impact speed (a light bump now and then one, a hit just short of shattering about eight).
    // They fly out away from the wall with a share of the hit's speed, tumbling so their faces catch
    // the light, slow quickly in the air (no gravity: the toy floats, and so do they) and fade within a second.
    private const float MaxChips = 8;                    // average from a hit at the shatter speed
    private const float ChipDrag = 4f;                   // per second
    private const float ChipSpread = 1.1f;               // radians either side of straight out from the wall

    private sealed class Chip
    {
        public Vector2 Pos, Vel;
        public Vector3[] V = null!;                      // triangle about its centre, DIP
        public Vector3 N = Vector3.UnitZ;                // its normal before turning
        public Quaternion Rot;
        public Vector3 Spin;                             // rad/s
        public float Life, Age;
        public Rgb? Tint;                                // of another glass than the cube's
    }

    private readonly List<Chip> _chips = new();

    private static Vector2 ToVector2(Vector3 v) => new(v.X, v.Y);

    /// <summary>Knock chips off at <paramref name="at"/> (world), flying out along <paramref name="away"/>.</summary>
    private void SpawnChips(Vector2 at, Vector2 away, float speed)
    {
        // The whole part of the average for sure, its fraction by chance.
        float mean = MaxChips * Math.Clamp(speed / ShatterSpeed, 0, 1);
        int count = (int)mean + (_rng.NextDouble() < mean - (int)mean ? 1 : 0);
        if (count == 0) return;
        float baseAngle = MathF.Atan2(away.Y, away.X);
        var along = Vel - away * Vector2.Dot(Vel, away);  // only the cube's slide along the wall carries over
        for (int i = 0; i < count; i++)
        {
            float a = baseAngle + ChipSpread * ((i + Rand(0.2f, 0.8f)) / count * 2 - 1);
            float size = Rand(2.2f, 4f) * _size;
            var v = new Vector3[3];
            for (int k = 0; k < 3; k++)
            {
                float t = k * MathF.Tau / 3 + Rand(-0.5f, 0.5f);
                float r = size * Rand(0.6f, 1.1f);
                v[k] = new Vector3(MathF.Cos(t) * r, MathF.Sin(t) * r, 0);
            }
            _chips.Add(new Chip
            {
                Pos = at,
                Vel = new Vector2(MathF.Cos(a), MathF.Sin(a)) * speed * Rand(0.18f, 0.4f) + along * 0.3f,
                V = v,
                Rot = Quaternion.CreateFromYawPitchRoll(Rand(0, MathF.Tau), Rand(0, MathF.Tau), Rand(0, MathF.Tau)),
                Spin = new Vector3(Rand(-1, 1), Rand(-1, 1), Rand(-1, 1)) * Rand(10, 22),
                Life = Rand(0.6f, 1.1f),
            });
        }
    }

    private void UpdateChips(float dt)
    {
        for (int i = _chips.Count - 1; i >= 0; i--)
        {
            var c = _chips[i];
            c.Age += dt;
            if (c.Age >= c.Life) { _chips.RemoveAt(i); continue; }
            c.Vel *= MathF.Exp(-ChipDrag * dt);
            c.Spin *= MathF.Exp(-1.5f * dt);
            c.Pos += c.Vel * dt;
            c.Rot = Integrate(c.Rot, c.Spin, dt);
            if (Field == null) continue;
            var (p, nx, ny) = Field.Confine(c.Pos, 1);
            c.Pos = p;
            if (nx != 0) c.Vel.X = MathF.Abs(c.Vel.X) * nx * 0.5f;
            if (ny != 0) c.Vel.Y = MathF.Abs(c.Vel.Y) * ny * 0.5f;
        }
    }

    /// <summary>The chips: thin glass, lit like the cube's faces from whichever side faces the viewer.</summary>
    private void DrawChips(Renderer r)
    {
        var tint = Tints[_hueIndex];
        foreach (var c in _chips)
        {
            float fade = Math.Clamp((c.Life - c.Age) / 0.3f, 0, 1);
            var pts = c.V.Select(v => new Vector3(c.Pos, 0) + Vector3.Transform(v, c.Rot)).ToArray();
            var n = Vector3.Transform(c.N, c.Rot);
            if (n.Z < 0) n = -n;
            float diffuse = MathF.Max(0, Vector3.Dot(n, Light));
            float spec = MathF.Pow(MathF.Max(0, Vector3.Dot(n, HalfVec)), 8);
            r.FillPolygon(pts, Shade(c.Tint ?? tint, 0.3f + 0.6f * diffuse + spec), (0.35f + 0.35f * diffuse + 0.3f * spec) * fade);
            r.OutlinePolygon(pts, White, (0.5f + 0.5f * spec) * fade, 0.6f);
        }
    }

    private void UpdateCracks(double dt)
    {
        if (State != ToyState.Intact) { _cracks.Clear(); return; }
        foreach (var c in _cracks) c.Age += dt;
        _cracks.RemoveAll(c => c.Age >= CrackHold + CrackFade);
    }

    /// <summary>Chip and crack the glass for a hit toward <paramref name="into"/> (world, pointing at the wall).</summary>
    private void HitGlass(Vector2 into, float speed)
    {
        if (State != ToyState.Intact) return;
        float h = Edge / 2;

        // The struck spot: the body's farthest point toward the wall (a corner, an edge or a face),
        // on the face that faces the wall most.
        var d = Vector3.Transform(new Vector3(into, 0), Quaternion.Conjugate(DisplayQ));
        var corners = new List<Vector3>();
        for (int i = 0; i < 8; i++) corners.Add(new Vector3((i & 1) == 0 ? -h : h, (i & 2) == 0 ? -h : h, (i & 4) == 0 ? -h : h));
        float reach = corners.Max(v => Vector3.Dot(v, d));
        var hits = corners.Where(v => Vector3.Dot(v, d) >= reach - 0.08f * h).ToList();
        var contact = hits.Aggregate(Vector3.Zero, (a, v) => a + v) / hits.Count;

        var n = MathF.Abs(d.X) >= MathF.Abs(d.Y) && MathF.Abs(d.X) >= MathF.Abs(d.Z) ? Vector3.UnitX * MathF.Sign(d.X)
              : MathF.Abs(d.Y) >= MathF.Abs(d.Z) ? Vector3.UnitY * MathF.Sign(d.Y) : Vector3.UnitZ * MathF.Sign(d.Z);
        var u = MathF.Abs(n.X) > 0 ? Vector3.UnitY : Vector3.UnitX;
        var v = Vector3.Cross(n, u);
        var start = n * h + u * Vector3.Dot(contact, u) + v * Vector3.Dot(contact, v);
        var o = new Vector2(Vector3.Dot(contact, u), Vector3.Dot(contact, v));
        SpawnChips(DisplayP + ToVector2(Vector3.Transform(start * _size, DisplayQ)), -into, speed);

        if (speed < CrackFrom) return;
        float s = Math.Clamp((speed - CrackFrom) / (ShatterSpeed - CrackFrom), 0, 1);

        var crack = new Crack { S = s };
        // Rays fan out from the spot, aimed into the face: all round from the middle, a narrower fan
        // from a corner. At an edge they carry on round onto the next face, as cracks in glass do.
        int rays = 2 + (int)MathF.Round(4 * s);
        float toCentre = o.LengthSquared() < 1e-4f ? Rand(0, MathF.Tau) : MathF.Atan2(-o.Y, -o.X);
        float spread = MathF.PI * (1 - 0.6f * Math.Clamp(o.Length() / (h * MathF.Sqrt(2)), 0, 1));
        float length = 2 * h * (0.35f + 0.65f * s);
        for (int i = 0; i < rays; i++)
        {
            float a = toCentre + spread * ((i + Rand(0.2f, 0.8f)) / rays * 2 - 1);
            var dir = u * MathF.Cos(a) + v * MathF.Sin(a);
            var mid = AddRay(crack, start, n, dir, length * Rand(0.6f, 1f), CrackWidth, h);
            // Harder hits branch: a shorter line off the middle of each ray.
            if (s > 0.5f && mid is var (mp, mn, md))
                AddRay(crack, mp, mn, Turn(md, mn, Rand(0.5f, 0.9f) * (_rng.Next(2) == 0 ? -1 : 1)), length * 0.35f, CrackWidth * 0.6f, h);
        }
        if (crack.Segs.Count == 0) return;
        _cracks.Add(crack);
        if (_cracks.Count > MaxCracks) _cracks.RemoveAt(0);
        // Of several hits in one throw, the hardest is the one it looks at.
        if (_crackLook >= 0 || _crackToSee == null || !_cracks.Contains(_crackToSee) || crack.S >= _crackToSee.S) _crackToSee = crack;
        _crackLook = -1;
    }

    // Noticing a crack: once it has settled and righted itself after the throw, one look at the crack.
    // On a face turned toward the viewer it peers at it. On a face turned away it turns after it, but the
    // crack turns along, so after a few tries it gives up with a doubtful look. A harder hit takes longer.
    private const float CrackTug = 0.5f;                // seconds per try at turning far enough to see it
    private const float CrackTugYaw = 0.5f, CrackTugPitch = 0.2f;   // rad per try
    private const float CrackGiveUp = 1.3f;             // seconds of the doubtful look after the last try
    private Crack? _crackToSee;                         // not looked at yet, or being looked at
    private float _crackLook = -1;                      // seconds into the look (<0: not started)
    private bool _crackHidden;                          // it is on a side turned away
    private float _crackYaw, _crackPitch;               // the heading the look started from
    private Vector2 _crackWay;                          // which way it turns after a hidden crack (screen axes)
    private Vector3 _crackSpot;                         // the middle of the part it looks at, body space
    private Vector2? _crackGaze;                        // where the eyes go this frame (offset, DIPs)

    /// <summary>The look at a fresh crack; true while it has the heading. The cursor or an act goes first.</summary>
    private bool LookAtCrack(float dt, bool awake)
    {
        if (_crackToSee is not { } crack) return false;
        bool started = _crackLook >= 0;
        bool busy = _act != IdleAct.None || _glance > 0 || (Cursor is { } c && FollowsCursor(c));
        if (!awake || crack.Age > CrackHold || !_cracks.Contains(crack) || (started && (busy || _faceCalm < FaceBackAfter)))
        {
            _crackToSee = null; _crackLook = -1;
            return false;
        }
        if (busy || _faceCalm < FaceBackAfter) return false;   // later, if the crack is still there
        _sinceLook = 0;

        if (!started)
        {
            float a = MathF.Abs(_toYaw);
            if (!_haveHeading || a < RestMinYaw || a > MathF.PI / 2 - RestMinYaw) _toYaw = RestingYaw(_rng.Next(2) == 0 ? -1 : 1);
            _toPitch = RestPitch;
            _haveHeading = true;
            if (!_upright || _yaw != _toYaw || _pitch != _toPitch) return true;   // get upright first
            BeginCrackLook(crack);
        }
        _crackLook += dt;

        if (!_crackHidden)
        {
            // From the middle of the eye face to the crack, as seen on screen.
            var d = ToVector2(Vector3.Transform(_crackSpot - _eyeFace * (Edge / 2), Q));
            _crackGaze = d / MathF.Max(d.Length(), Edge * 0.3f) * (Edge * 0.12f);
            if (_crackLook >= 1 + crack.S) { _crackToSee = null; _crackLook = -1; }
            return true;
        }

        int tries = crack.S > 0.5f ? 3 : 2;
        int done = (int)(_crackLook / CrackTug);
        if (done < tries)
        {
            _toYaw = WrapAngle(_crackYaw + _crackWay.X * CrackTugYaw * (done + 1));
            _toPitch = _crackPitch - _crackWay.Y * CrackTugPitch * (done + 1);
            _crackGaze = _crackWay * (Edge * 0.12f);
            return true;
        }
        _toYaw = _crackYaw; _toPitch = _crackPitch;
        if (_crackLook - dt < tries * CrackTug) LookDoubtful(CrackGiveUp);   // nothing there?
        if (_crackLook >= tries * CrackTug + CrackGiveUp) { _crackToSee = null; _crackLook = -1; }
        return true;
    }

    /// <summary>Pick the face to look at: the one with the most crack on it, of those in view if enough shows there.</summary>
    private void BeginCrackLook(Crack crack)
    {
        var faces = crack.Segs.GroupBy(s => s.N).Select(g =>
        {
            float len = g.Sum(s => Vector3.Distance(s.A, s.B));
            var mid = g.Aggregate(Vector3.Zero, (m, s) => m + (s.A + s.B) / 2 * Vector3.Distance(s.A, s.B)) / MathF.Max(len, 1e-3f);
            return (N: g.Key, Len: len, Mid: mid, Seen: Vector3.Transform(g.Key, Q).Z > 0.2f);
        }).OrderByDescending(f => f.Len).ToList();
        float total = faces.Sum(f => f.Len);
        int seen = faces.FindIndex(f => f.Seen && f.Len >= total * 0.25f);
        var face = faces[Math.Max(seen, 0)];

        _crackLook = 0;
        _crackHidden = seen < 0;
        _crackSpot = face.Mid;
        _crackYaw = _toYaw; _crackPitch = _toPitch;
        if (!_crackHidden) { Express(Look.Peer, 1 + crack.S); return; }
        // Relative to the way it faces: underneath, on a side, or at the back (then round by the front,
        // where its eyes stay in view).
        var n = Vector3.Transform(face.N, _base);
        _crackWay = MathF.Abs(n.Y) > 0.5f ? new Vector2(0, MathF.Sign(n.Y))
                  : new Vector2(MathF.Abs(n.X) > 0.5f ? MathF.Sign(n.X) : -MathF.Sign(_yaw), 0);
    }

    /// <summary>Turn the surface direction <paramref name="d"/> by <paramref name="angle"/> about the face normal.</summary>
    private static Vector3 Turn(Vector3 d, Vector3 n, float angle) =>
        d * MathF.Cos(angle) + Vector3.Cross(n, d) * MathF.Sin(angle);

    /// <summary>
    /// A jagged line walked across the cube's surface from <paramref name="p"/> on the face with normal
    /// <paramref name="n"/>, folding over edges onto the next face. Returns its midpoint, face and heading.
    /// </summary>
    private (Vector3 P, Vector3 N, Vector3 D)? AddRay(Crack crack, Vector3 p, Vector3 n, Vector3 d, float length, float width, float h)
    {
        const int Steps = 4;
        (Vector3, Vector3, Vector3)? mid = null;
        for (int k = 0; k < Steps; k++)
        {
            d = Turn(d, n, Rand(-0.35f, 0.35f));
            float w = width * (1 - 0.6f * k / Steps);    // tapers toward the tip
            float left = length / Steps;
            for (int folds = 0; folds < 3 && left > 1e-3f; folds++)
            {
                // How far before leaving this face across one of its four edges.
                float t = left;
                int axis = -1;
                for (int a = 0; a < 3; a++)
                {
                    float da = d.Get(a);
                    if (MathF.Abs(n.Get(a)) > 0.5f || MathF.Abs(da) < 1e-6f) continue;
                    float ta = ((da > 0 ? h : -h) - p.Get(a)) / da;
                    if (ta < t) { t = MathF.Max(0, ta); axis = a; }
                }
                var q = p + d * t;
                if (t > 1e-3f) crack.Segs.Add((p, q, n, w));
                p = q;
                left -= t;
                if (axis < 0) break;
                // Over the edge: the part of the heading across it now runs down the next face.
                float across = d.Get(axis);
                var e = Vector3.Zero.With(axis, MathF.Sign(across));
                d = Vector3.Normalize(d.With(axis, 0) - n * MathF.Abs(across));
                n = e;
            }
            if (k == Steps / 2 - 1) mid = (p, n, d);
        }
        return mid;
    }

    /// <summary>Draw the cracks on faces turned toward (<paramref name="front"/>) or away from the viewer.</summary>
    private void DrawCracks(Renderer r, Func<Vector3, Vector3> shape, Rgb color, float lineScale, bool front)
    {
        if (_cracks.Count == 0 || State != ToyState.Intact) return;
        var q = DisplayQ;
        var c = new Vector3(DisplayP, 0);
        foreach (var crack in _cracks)
        {
            float fade = crack.Age <= CrackHold ? 1 : 1 - (float)((crack.Age - CrackHold) / CrackFade);
            float alpha = (front ? CrackAlpha : CrackBackAlpha) * Math.Clamp(fade, 0, 1);
            foreach (var (a, b, n, w) in crack.Segs)
            {
                if (Vector3.Transform(n, q).Z > 0 != front) continue;
                r.Line(shape(c + Vector3.Transform(a * _size, q)), shape(c + Vector3.Transform(b * _size, q)),
                       color, alpha, w * lineScale, roundCaps: true);
            }
        }
    }
}

internal static class AxisAccess
{
    public static float Get(this Vector3 v, int axis) => axis switch { 0 => v.X, 1 => v.Y, _ => v.Z };

    public static Vector3 With(this Vector3 v, int axis, float value) => axis switch
    {
        0 => new Vector3(value, v.Y, v.Z),
        1 => new Vector3(v.X, value, v.Z),
        _ => new Vector3(v.X, v.Y, value),
    };
}
