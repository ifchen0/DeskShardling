using System.Numerics;

namespace DeskShardling;

/// <summary>An empty glass copy left where the toy stood: one frozen pose, no water, no eyes, no glow.</summary>
public sealed class Husk
{
    internal readonly record struct Tri(Vector3[] W, Vector3 N, bool[] Edge, Rgb Fill, float FillA, bool Front, Rgb? Tint = null);

    public int Id { get; internal set; }
    internal Tri[] Tris = [];                     // back to front
    internal List<Vector2> Outline = [];          // convex hull, scene DIPs
    internal float LineScale;
    internal bool Broken;                               // taken from a rearranged shape: drawn piece by piece
    internal Vector2 Center;
    internal float Radius;
    /// <summary>0 while the toy still stands in it, 1 once it has stepped clear.</summary>
    public float Opacity { get; internal set; }
    internal bool Revealed => Opacity >= 1;
    internal bool Cleared;                              // the toy has been off it since it showed
    internal bool Hot;                                  // red: goes off when touched, instead of just breaking
    internal bool Meant;                                // left on purpose: a chance pose doesn't take its place,
    internal Action? Touched;                           // ...what to do when the cursor breaks it
    internal bool CursorOff;                            // ...and a cursor it shows under breaks it only by coming back
    internal Figure? Drawing;                           // a drawing instead of the cube (see ToyScene.Figure)
    internal Quaternion Turn;                           // ...how it stands, and its size
    internal float Size;
    internal Rgb Fill;                                  // its flat face, back and sides
    internal float FillA;

    /// <summary>Points of the drawing, <paramref name="z"/> into its thickness, on the scene.</summary>
    internal Vector3[] Place(Vector2[] pts, float z) =>
        pts.Select(p => new Vector3(Center, 0) + Vector3.Transform(new Vector3(p, z) * Size, Turn)).ToArray();

    internal Vector2 Vel;                               // sliding a little, pushed by one going off, DIPs per second

    /// <summary>Drawing extent, scene DIPs (the rim included).</summary>
    public Rect Bounds { get; internal set; }

    internal void Move(Vector2 d)
    {
        foreach (var t in Tris)
            for (int i = 0; i < 3; i++) t.W[i] += new Vector3(d, 0);
        for (int i = 0; i < Outline.Count; i++) Outline[i] += d;
        Center += d;
        Bounds = Bounds with { X = Bounds.X + d.X, Y = Bounds.Y + d.Y };
    }

    internal bool Contains(Vector2 p) => Inside(Outline, p);

    /// <summary>Whether a point is inside a convex outline.</summary>
    internal static bool Inside(List<Vector2> outline, Vector2 p)
    {
        if (outline.Count < 3) return false;
        bool? side = null;
        for (int i = 0; i < outline.Count; i++)
        {
            var a = outline[i];
            var b = outline[(i + 1) % outline.Count];
            float c = (b.X - a.X) * (p.Y - a.Y) - (b.Y - a.Y) * (p.X - a.X);
            if (c == 0) continue;
            if (side == null) side = c > 0;
            else if (side != c > 0) return false;
        }
        return true;
    }
}

/// <summary>
/// Husks: now and then a pose from an idle act is kept as an empty glass copy. It stays hidden while
/// the toy stands in it and shows as the toy moves off (roaming, dragged, vanishing), so the toy seems
/// to step out of its own shell. Each husk is drawn once into its own still layer, so it costs nothing
/// per frame. The cursor passing over it, or the toy bumping into it, breaks it into chips.
/// Rarely a trip leaves a trail of them instead: one every short step, like a slow-motion exposure.
/// Carried about by hand, it leaves such a trail every so far.
/// At most <see cref="MaxHusks"/> stay: each new one past that breaks the oldest as it shows.
/// A few are red (<see cref="Husk.Hot"/>): touched, one goes off, pushing the husks around it
/// a little way off and making the toy flinch. It breaks nothing else, so none sets off another.
/// </summary>
public sealed partial class ToyScene
{
    private const int MaxHusks = 10;                    // more than this: the oldest breaks
    private const float HuskFadeIn = 0.5f;              // seconds
    private const double HuskChance = 0.02;             // per act that changes the shape's pose: a rare sight
    private const double MorphHuskChance = 0.1;         // per rearrange: the shapes are the best part
#if DEBUG
    private const double HotChance = 0.5;               // easy to see while trying it out
    private const double TrailChance = 0.5;
    private const double ThrowTrailChance = 0.5;
#else
    private const double HotChance = 0.05;              // per husk left
    private const double TrailChance = 0.03;            // per trip long enough to lay one
    private const double ThrowTrailChance = 0.1;        // per throw: trips are mostly short, throws go far
#endif
    private const float TrailThrowSpeed = 400;          // DIPs per second at the release to count as a throw
    private const float TrailStopSpeed = 60;            // a thrown trail ends once it slows below this
    private const float TrailFromSpeed = 0.75f;         // of the release speed: a throw's copies start once it slows to this,
    private const float TrailToSpeed = 0.3f;            // and end by this, so none sit at the release or the stop
    private const float TrailSpin = 8;                  // rad/s at least, given at the release, so the copies turn
    private const int TrailCount = 5;
    private const float DragHuskMin = 3000, DragHuskMax = 9000;   // DIPs carried by hand from one trail to the next
    private static readonly Rgb HotTint = new(255, 0, 0);  // the glass only: its edges stay white, so it differs just a little
    private const float BlastRange = 6;                 // body radii from the red one's centre
    private const float BlastSlide = 20;                // DIPs a husk right beside it is pushed, less farther off
    private const float SlideDrag = 9;                  // per second
    private const float BlastNudge = 60;                // and to the toy right beside it: a flinch, it stays about where it is
    private const float CrumbSpeed = 1500;              // DIPs per second the fastest bits start at
    private const float CrumbDrag = 9;                  // per second: nearly all the way in the first moment
    private const float TrailGap = 1.5f;                // body radii between copies: they overlap a little

    private static readonly IdleAct[] HuskActs =
    {
        IdleAct.Spin, IdleAct.Hop, IdleAct.Shiver, IdleAct.Stretch, IdleAct.Recolour, IdleAct.Shrink,
        IdleAct.Slosh, IdleAct.Jiggle, IdleAct.Doze, IdleAct.Roll,
    };

    private readonly List<Husk> _husks = new();
    private readonly List<Husk> _pendingHusks = new();  // taken, waiting for the toy to step out of them
    private int _trailLeft;                             // copies still to take on this trip
    private Vector2 _trailLast;                         // where the last one was taken
    private enum TrailBy { Trip, Throw, Drag }
    private TrailBy _trailBy;
    private float _dragHuskIn = float.NaN;              // DIPs still to be carried until the next trail, NaN: not picked yet
    private float _trailFrom, _trailTo;                 // a throw's speed band for its copies, DIPs per second
    private bool _huskWasDragging;
    private float _huskAtU = float.NaN;                 // act progress at which to take one, NaN if not this act
    private double _huskAtMorph = double.NaN;           // state time in a rearrange at which to take one
    private bool _huskDue, _husksChanged;
    private int _nextHuskId = 1;
    private Vector2? _huskPrevCursor;

    /// <summary>The husks on screen, for the window to give each its own layer.</summary>
    public IReadOnlyList<Husk> Husks => _husks;

    private bool HuskRoom => !_leaving;

    /// <summary>The window's panel while one is up (scene DIPs): looked at now and then, as a husk is.</summary>
    public Rect? Sheet { get; set; }

    /// <summary>Where a fully shown husk or the panel is, picked at random, for an idle peek; null if there is none.</summary>
    private Vector2? RandomLeftover()
    {
        int n = 0;
        Vector2? pick = null;
        foreach (var h in _husks)
            if (h.Revealed && _rng.Next(++n) == 0) pick = h.Center;   // reservoir pick, no list
        if (Sheet is { } s && _rng.Next(++n) == 0) pick = new Vector2((float)(s.X + s.Width / 2), (float)(s.Y + s.Height / 2));
        return pick;
    }

    /// <summary>From <paramref name="p"/> to the nearest point of <paramref name="r"/>; 0 inside it.</summary>
    internal static float Distance(Rect r, Vector2 p) =>
        Vector2.Distance(p, new Vector2(Math.Clamp(p.X, (float)r.Left, (float)r.Right), Math.Clamp(p.Y, (float)r.Top, (float)r.Bottom)));

    /// <summary>At the start of a trip: maybe lay a trail, if the way is long enough.</summary>
    private void PlanTrail()
    {
        _trailLeft = 0;
        if (_leaving || _rng.NextDouble() >= TrailChance) return;
        float len = 0;
        var from = P;
        foreach (var w in _roamPath) { len += Vector2.Distance(from, w); from = w; }
        // All taken, and the toy clear of the last one, before it eases to a stop.
        if (len < ((TrailCount - 1) * TrailGap + 4) * BodyRadius) return;
        StartTrail(TrailBy.Trip);
    }

    private void StartTrail(TrailBy by)
    {
        _trailLeft = by == TrailBy.Drag ? Math.Min(TrailCount, MaxHusks - _husks.Count - _pendingHusks.Count) : TrailCount;
        _trailLast = new Vector2(float.NaN);
        _trailBy = by;
        if (by != TrailBy.Throw) return;
        float v = Vel.Length();
        _trailFrom = TrailFromSpeed * v;
        _trailTo = MathF.Max(TrailStopSpeed, TrailToSpeed * v);
        // Spin it up if the hand let go too square: about the rolling axis if it barely turned at all.
        float w = W.Length();
        if (w < TrailSpin)
        {
            var dir = Vel / v;
            var axis = w > 0.5f ? W / w : Vector3.Normalize(new Vector3(dir.Y, -dir.X, Rand(-0.5f, 0.5f)));
            W = axis * TrailSpin;
        }
    }

    /// <summary>At the release of a drag: a real throw may lay a trail on its way.</summary>
    private void CheckThrowTrail()
    {
        bool released = _huskWasDragging && !Dragging;
        _huskWasDragging = Dragging;
        if (!released || State != ToyState.Intact || Vel.Length() < TrailThrowSpeed || _leaving ||
            _rng.NextDouble() >= ThrowTrailChance) return;
        StartTrail(TrailBy.Throw);
    }

    /// <summary>
    /// Carried by hand: leaves a trail every so far, so a short move seldom does and carrying it about fills the desktop.
    /// Never past the most that stay, so this can't push out the rarer ones.
    /// </summary>
    private void CheckDragHusk(float dt)
    {
        if (!Dragging || !PickedUp || State != ToyState.Intact || !HuskRoom ||
            _trailLeft > 0 || _husks.Count + _pendingHusks.Count >= MaxHusks) return;
        if (float.IsNaN(_dragHuskIn)) _dragHuskIn = Rand(0, DragHuskMax);
        _dragHuskIn -= _dragVel.Length() * dt;
        if (_dragHuskIn > 0) return;
        _dragHuskIn = Rand(DragHuskMin, DragHuskMax);
        StartTrail(TrailBy.Drag);
    }

    /// <summary>Each step of a trip with a trail: take the next copy once a gap further on.</summary>
    private void UpdateTrail()
    {
        if (_trailLeft == 0) return;
        bool going = _trailBy switch
        {
            TrailBy.Throw => !Dragging && Vel.Length() >= _trailTo,
            TrailBy.Drag => Dragging,
            _ => _roamTarget != null && _travel != Travel.Vanish,
        };
        if (!going || State != ToyState.Intact) { _trailLeft = 0; return; }
        if (_trailBy == TrailBy.Throw && float.IsNaN(_trailLast.X) && Vel.Length() > _trailFrom) return;
        var back = Vector2.Zero;
        if (!float.IsNaN(_trailLast.X))
        {
            var d = DisplayP - _trailLast;
            float dist = d.Length(), gap = TrailGap * BodyRadius;
            if (dist < gap) return;
            back = d / dist * (dist - gap);         // a fast throw passes the mark between frames: back onto it, for even gaps
        }
        var h = CaptureHusk(_rng.NextDouble() < HotChance);
        h.Move(-back);
        _trailLast = DisplayP - back;
        _trailLeft--;
        _pendingHusks.Add(h);
    }

    /// <summary>At the start of an act: maybe keep a pose from somewhere in it.</summary>
    private void PlanHusk()
    {
        _huskAtU = HuskRoom && Array.IndexOf(HuskActs, _act) >= 0 && _rng.NextDouble() < HuskChance
            ? Rand(0.25f, 0.8f) : float.NaN;
    }

    private void PlanMorphHusk()
    {
        _huskAtMorph = HuskRoom && _rng.NextDouble() < MorphHuskChance
            ? MorphBurst + MorphAssemble + MorphStagger + Rand(0.3f, 2.5f) : double.NaN;
    }

    /// <summary>Called with the act's progress each step.</summary>
    private void CheckHuskMoment(float u)
    {
        if (float.IsNaN(_huskAtU) || u < _huskAtU) return;
        _huskAtU = float.NaN;
        _huskDue = true;
    }

    private void CheckMorphHuskMoment()
    {
        if (double.IsNaN(_huskAtMorph) || _stateTime < _huskAtMorph) return;
        _huskAtMorph = double.NaN;
        _huskDue = true;
    }

    /// <summary>The glass as drawn right now, without water, eyes, glow or flashes; red if <paramref name="hot"/>.</summary>
    private Husk CaptureHusk(bool hot = false)
    {
        bool broken = State != ToyState.Intact;
        var deform = broken ? Matrix3x2.Identity : Deform();
        var centre = DisplayP;
        var tint = hot ? HotTint : Tints[_hueIndex];
        var tris = new List<(Husk.Tri t, float z)>();
        foreach (var s in _shards)
        {
            var w = new Vector3[3];
            for (int i = 0; i < 3; i++)
            {
                var v = s.Pos + Vector3.Transform((s.V[i] - s.C) * _size, s.Rot);
                var d = Vector2.Transform(new Vector2(v.X - centre.X, v.Y - centre.Y), deform);
                w[i] = new Vector3(centre.X + d.X, centre.Y + d.Y, v.Z);
            }
            var n = Vector3.Transform(s.N, s.Rot);
            bool front = n.Z > 0;
            float diffuse = MathF.Max(0, Vector3.Dot(n, Light));
            float spec = front ? MathF.Pow(MathF.Max(0, Vector3.Dot(n, HalfVec)), 24) : 0;
            float fillA = front ? 0.12f + 0.28f * diffuse : 0.07f;
            tris.Add((new Husk.Tri(w, n, (bool[])s.Edge.Clone(), Shade(tint, 0.15f + 0.6f * diffuse + spec), fillA, front),
                      (w[0].Z + w[1].Z + w[2].Z) / 3));
        }
        var all = tris.SelectMany(t => t.t.W).ToList();
        var outline = Hull.Of(all);
        float lineScale = MathF.Sqrt(_size * _shrink);
        float pad = 6 * lineScale;                      // the widest rim stroke, and some
        float minX = all.Min(v => v.X) - pad, maxX = all.Max(v => v.X) + pad;
        float minY = all.Min(v => v.Y) - pad, maxY = all.Max(v => v.Y) + pad;
        var c = outline.Aggregate(Vector2.Zero, (a, p) => a + p) / Math.Max(1, outline.Count);
        return new Husk
        {
            Tris = tris.OrderBy(t => t.z).Select(t => t.t).ToArray(),
            Outline = outline,
            LineScale = lineScale,
            Broken = broken,
            Hot = hot,
            Center = c,
            Radius = outline.Count == 0 ? 0 : outline.Max(p => Vector2.Distance(p, c)),
            Bounds = new Rect(minX, minY, maxX - minX, maxY - minY),
        };
    }

    /// <summary>Once per step, after the pieces have been posed.</summary>
    private void UpdateHusks(float dt)
    {
        _husksChanged = false;
#if DEBUG
        HotDemo();
        FigureDemo();
#endif
        if (_huskDue)
        {
            _huskDue = false;
            if (_trailLeft == 0 && !_pendingHusks.Any(h => h.Meant))
            {
                _pendingHusks.Clear();                  // a later pose replaces one not yet left behind
                bool hot = _rng.NextDouble() < HotChance;
                if (HuskRoom) _pendingHusks.Add(PickFigure() is { } f ? FigureHusk(f, hot) : CaptureHusk(hot));
            }
        }
        CheckThrowTrail();
        CheckDragHusk(dt);
        UpdateTrail();

        // It shows only once the toy is fully clear of it (bounding circles apart, rims included), so the
        // two are never seen overlapping; until then a short step leaves it hidden. Once shown it fades
        // in fully and is no longer pending, so a pose taken meanwhile can't leave it half faded in.
        for (int i = 0; i < _pendingHusks.Count && State == ToyState.Intact && !_morph; i++)
        {
            var h = _pendingHusks[i];
            if (Vector2.Distance(DisplayP, h.Center) <= h.Radius + BodyRadius + 6 * h.LineScale) continue;
            h.Id = _nextHuskId++;
            _husks.Add(h);
            _pendingHusks.RemoveAt(i--);
            if (_husks.Count > MaxHusks) Crumble(_husks[0], _husks[0].Center, Vector2.Zero);   // full: the oldest goes
        }
        foreach (var k in _husks)
        {
            if (k.Revealed) continue;
            k.Opacity = MathF.Min(1, k.Opacity + dt / HuskFadeIn);
            _husksChanged = true;
        }

        // Pushed by one going off: a short slide, stopped by the edges.
        foreach (var k in _husks)
        {
            if (k.Vel == Vector2.Zero) continue;
            var to = k.Center + k.Vel * dt;
            if (Field != null) to = Field.Confine(to, k.Radius).p;
            k.Move(to - k.Center);
            k.Vel *= MathF.Exp(-SlideDrag * dt);
            if (k.Vel.LengthSquared() < 9) k.Vel = Vector2.Zero;
            _husksChanged = true;
        }

        // Touched: by the cursor passing over it, or by the toy running into it.
        var cursor = Cursor;
        var cursorVel = cursor is { } now && _huskPrevCursor is { } before && dt > 0 ? (now - before) / dt : Vector2.Zero;
        _huskPrevCursor = cursor;
        _cursorVel = cursorVel;
        for (int i = _husks.Count - 1; i >= 0; i--)
        {
            var k = _husks[i];
            if (!k.Revealed) continue;
            // The toy only breaks it by coming back: not while still stepping out of it.
            bool bumped = State == ToyState.Intact && Vector2.Distance(DisplayP, k.Center) < HuskBumpReach(k);
            if (k.Vel != Vector2.Zero) k.Cleared = false;   // pushed up against the toy: not its doing either
            else if (!bumped) k.Cleared = true;
            bool touched = cursor is { } on && k.Contains(on);
            if (!touched) k.CursorOff = true;
            if (touched && (k.CursorOff || !k.Meant))
            {
                Break(k, cursor!.Value, cursorVel);
                k.Touched?.Invoke();
            }
            else if (!touched && bumped && k.Cleared) Break(k, DisplayP, Vel);
        }
        if (cursor is { } q && _flyerHusk is { } fh && fh.Contains(q)) BreakFlyer(q, cursorVel);   // caught in the air
    }

    /// <summary>How near the toy's centre must come to a husk's to bump it.</summary>
    private float HuskBumpReach(Husk h) => 0.75f * BodyRadius + 0.6f * h.Radius;

    /// <summary>A husk touched: it crumbles, or a red one goes off.</summary>
    private void Break(Husk h, Vector2 at, Vector2 push)
    {
        if (h.Hot) Blast(h, push);
        else Crumble(h, at, push);
    }

    /// <summary>Each face cut into small uneven triangles; those facing away more coarsely, being hardly seen.</summary>
    private (Husk.Tri, Vector3[])[] CrumbsOf(Husk h)
    {
        var bits = new List<(Husk.Tri, Vector3[])>();
        foreach (var t in h.Tris)
        {
            int n = t.Front ? 3 : 2;
            var g = new Vector3[n + 1, n + 1];
            for (int i = 0; i <= n; i++)
                for (int j = 0; i + j <= n; j++)
                {
                    // Corners stay, points on a side slide along it, those inside move about.
                    float a = i, b = j, c = n - i - j;
                    if (a > 0 && b > 0) { float d = Rand(-0.3f, 0.3f); a += d; b -= d; }
                    if (b > 0 && c > 0) { float d = Rand(-0.3f, 0.3f); b += d; c -= d; }
                    if (a > 0 && c > 0) { float d = Rand(-0.3f, 0.3f); a += d; c -= d; }
                    g[i, j] = (t.W[0] * a + t.W[1] * b + t.W[2] * c) / n;
                }
            for (int i = 0; i < n; i++)
                for (int j = 0; i + j < n; j++)
                {
                    bits.Add((t, [g[i, j], g[i + 1, j], g[i, j + 1]]));
                    if (i + j < n - 1) bits.Add((t, [g[i + 1, j], g[i + 1, j + 1], g[i, j + 1]]));
                }
        }
        return bits.ToArray();
    }

    /// <summary>
    /// A red husk gone in one go: small bits shoot out from its middle at all speeds, so they fill the space rather than
    /// fly as a shell, nearly all the way in the first moment, and shrink to nothing.
    /// </summary>
    private void BurstApart(Husk h, Vector2 push)
    {
        _husks.Remove(h);
        _husksChanged = true;
        var burst = new Burst();
        foreach (var (t, w) in CrumbsOf(h))
        {
            var c = (w[0] + w[1] + w[2]) / 3;
            var away = new Vector2(c.X, c.Y) - h.Center;
            away = away.LengthSquared() < 1 ? new Vector2(Rand(-1, 1), Rand(-1, 1)) : Vector2.Normalize(away);
            float a = Rand(-0.35f, 0.35f);
            away = Vector2.Transform(away, Matrix3x2.CreateRotation(a));
            burst.Chips.Add(new Chip
            {
                Pos = new Vector2(c.X, c.Y),
                Vel = push + away * CrumbSpeed * Rand(0.15f, 1),
                V = w.Select(v => v - c).ToArray(),
                N = t.N,
                Tint = HotTint,
                Rot = Quaternion.Identity,
                Spin = new Vector3(Rand(-1, 1), Rand(-1, 1), Rand(-1, 1)) * Rand(10, 30),
                Life = Rand(0.1f, 0.2f),
                Drag = CrumbDrag,
                Crumb = true,
            });
        }
        AddBurst(burst);
    }

    /// <summary>
    /// A red husk goes off like a balloon: small bits all round, gone at once; the husks in range slide
    /// a little way off and the toy flinches and gives a little, more the nearer it is. A toy held in the hand stays there.
    /// </summary>
    private void Blast(Husk h, Vector2 push)
    {
        GlassSfx.Pop(h.Center.X);
        if (push.Length() > 1500) push = Vector2.Normalize(push) * 1500;
        BurstApart(h, push * 0.3f);
        float range = BlastRange * BodyRadius;
        foreach (var k in _husks)
        {
            var d = k.Center - h.Center;
            float dist = d.Length();
            if (dist < range) k.Vel += (dist > 1 ? d / dist : new Vector2(0, -1)) * (BlastSlide * SlideDrag * (1 - dist / range));
        }

        if (State != ToyState.Intact || Dragging || _leaving || _pop != Pop.None) return;
        var off = DisplayP - h.Center;
        float away = off.Length();
        if (away >= range) return;
        var dir = away > 1 ? off / away : new Vector2(0, -1);
        float near = Math.Clamp((range - away) / (range - BodyRadius), 0, 1);
        Interrupt();
        // Several going off in a row add up only so far.
        float speed = Vector2.Dot(Vel, dir), kick = BlastNudge * near;
        Vel += dir * MathF.Max(0, MathF.Min(kick, BlastNudge - speed));
        Squash(dir, 3f * near);
        W += new Vector3(-dir.Y, dir.X, Rand(-0.6f, 0.6f)) * (1.2f * near);
    }

    /// <summary>Break a husk into chips flying on with what touched it.</summary>
    private void Crumble(Husk h, Vector2 at, Vector2 push, bool sound = true)
    {
        if (sound) GlassSfx.HuskBreak(push.Length(), at, push);
        _husks.Remove(h);
        _husksChanged = true;
        if (push.Length() > 1500) push = Vector2.Normalize(push) * 1500;
        float speed = 40 + 0.15f * push.Length();
        var chips = new Burst();
        foreach (var t in h.Tris)
        {
            var c = (t.W[0] + t.W[1] + t.W[2]) / 3;
            var away = new Vector2(c.X - at.X, c.Y - at.Y);
            away = away.LengthSquared() < 1 ? new Vector2(Rand(-1, 1), Rand(-1, 1)) : Vector2.Normalize(away);
            chips.Chips.Add(new Chip
            {
                Pos = new Vector2(c.X, c.Y),
                Vel = push * Rand(0.25f, 0.55f) + away * speed * Rand(0.6f, 1.3f),
                V = t.W.Select(v => v - c).ToArray(),
                N = t.N,
                Tint = h.Hot ? HotTint : t.Tint,
                Rot = Quaternion.Identity,
                Spin = new Vector3(Rand(-1, 1), Rand(-1, 1), Rand(-1, 1)) * Rand(4, 12),
                Life = Rand(0.6f, 1.1f),
            });
        }
        AddBurst(chips);
    }

    /// <summary>
    /// Break a flat sheet of dark glass (the panel) the way a husk breaks: cut into triangles on a jittered
    /// grid, flying on with what touched it at <paramref name="at"/>.
    /// </summary>
    public void BreakSheet(Rect box, Vector2 at, Vector2 push, bool sound = true)
    {
        if (sound) GlassSfx.HuskBreak(push.Length(), at, push);
        if (push.Length() > 1500) push = Vector2.Normalize(push) * 1500;
        float burst = 40 + 0.15f * push.Length();
        int nx = Math.Max(2, (int)(box.Width / 30)), ny = Math.Max(2, (int)(box.Height / 26));
        float w = (float)box.Width / nx, h = (float)box.Height / ny;
        var g = new Vector2[nx + 1, ny + 1];
        for (int x = 0; x <= nx; x++)
            for (int y = 0; y <= ny; y++)
                g[x, y] = new Vector2((float)box.X + w * (x + (x > 0 && x < nx ? Rand(-0.3f, 0.3f) : 0)),
                                      (float)box.Y + h * (y + (y > 0 && y < ny ? Rand(-0.3f, 0.3f) : 0)));
        var chips = new Burst();
        for (int x = 0; x < nx; x++)
            for (int y = 0; y < ny; y++)
            {
                Vector2 a = g[x, y], b = g[x + 1, y], c = g[x + 1, y + 1], d = g[x, y + 1];
                if (_rng.Next(2) == 0) { Piece(a, b, c); Piece(a, c, d); }
                else { Piece(a, b, d); Piece(b, c, d); }
            }
        AddBurst(chips);

        void Piece(Vector2 a, Vector2 b, Vector2 c)
        {
            var m = (a + b + c) / 3;
            var away = m - at;
            away = away.LengthSquared() < 1 ? new Vector2(Rand(-1, 1), Rand(-1, 1)) : Vector2.Normalize(away);
            chips.Chips.Add(new Chip
            {
                Pos = m,
                Vel = push * Rand(0.25f, 0.55f) + away * burst * Rand(0.6f, 1.3f),
                V = new[] { new Vector3(a - m, 0), new Vector3(b - m, 0), new Vector3(c - m, 0) },
                Rot = Quaternion.Identity,
                Spin = new Vector3(Rand(-1, 1), Rand(-1, 1), Rand(-1, 1)) * Rand(4, 12),
                Life = Rand(0.5f, 0.9f),
                Tint = new Rgb(64, 72, 86),
            });
        }
    }

    private Vector2 _cursorVel;                         // DIPs per second, over the last step

    /// <summary>All husks break (the toy is leaving).</summary>
    private void CrumbleAllHusks()
    {
        _pendingHusks.Clear();
        _trailLeft = 0;
        CrumbleFlyer();
        foreach (var h in _husks.ToList()) Crumble(h, h.Center, Vector2.Zero, sound: false);  // the shape's own break is heard
    }

    private void ShiftHusks(Vector2 d)
    {
        // New ids: the window draws them again at the new spot.
        foreach (var h in _husks) { h.Move(d); h.Id = _nextHuskId++; }
        foreach (var p in _pendingHusks) p.Move(d);
        _husksChanged = true;
    }

    /// <summary>Test: lay a husk of the cube as it stands now, centred on <paramref name="at"/>.</summary>
    internal void TestPlaceHusk(Vector2 at, bool hot = false)
    {
        var h = CaptureHusk(hot);
        h.Move(at - h.Center);
        h.Id = _nextHuskId++;
        h.Opacity = 1;
        h.Cleared = true;
        _husks.Add(h);
        _husksChanged = true;
    }

#if DEBUG
    private double _hotDemoAt = 4;
    private int _hotDemo;

    /// <summary>
    /// Debug aid: with DS_HOT set, whenever no husks are left and the toy rests, the next layout is laid by it:
    /// a red one alone, one amid plain ones, and two of them mixed with plain ones.
    /// </summary>
    private void HotDemo()
    {
        if (Environment.GetEnvironmentVariable("DS_HOT") is not { Length: > 0 } || Field == null) return;
        if (_husks.Count > 0 || _bursts.Count > 0 || !AtRest) { _hotDemoAt = _time + 2; return; }
        if (_time < _hotDemoAt) return;
        // Toward the middle of its screen, where there is room.
        var a = Field.Areas[Field.AreaFor(P)];
        float gap = 2.2f * BodyRadius, side = P.X < a.X + a.Width / 2 ? 1 : -1;
        string row = (_hotDemo++ % 3) switch { 0 => "R", 1 => "ppRpp", _ => "pRpRp" };
        for (int i = 0; i < row.Length; i++)
            TestPlaceHusk(Field.Confine(P + new Vector2(side * gap * (i + 1.2f), 0), BodyRadius).p, row[i] == 'R');
    }
#endif

    /// <summary>For the husk test: start an act that surely leaves a husk halfway through.</summary>
    internal void TestHuskAct(string name)
    {
        StartAct(Enum.Parse<IdleAct>(name));
        if (_morph) _huskAtMorph = MorphBurst + MorphAssemble + MorphStagger + 1;
        else _huskAtU = 0.5f;
    }

    /// <summary>For the husk test: glide straight to <paramref name="target"/>, surely laying a trail.</summary>
    internal void TestTrail(Vector2 target)
    {
        _roamPath.Clear();
        _roamPath.Enqueue(target);
        _roamTarget = target;
        _roamSpeed = RoamSpeed;
        StartTrail(TrailBy.Trip);
    }

    /// <summary>For the figure test: glide to <paramref name="target"/>, laying nothing.</summary>
    internal void TestGlide(Vector2 target)
    {
        TestTrail(target);
        _trailLeft = 0;
    }

    /// <summary>For the husk test: let go at <paramref name="vel"/>, surely laying a trail.</summary>
    internal void TestThrowTrail(Vector2 vel)
    {
        Vel = vel;
        StartTrail(TrailBy.Throw);
    }

    internal double TestStateTime => _stateTime;

    internal bool TestMorphDropped => State == ToyState.Shattered && !_morph && _onDesk;

    internal bool HasPendingHusk => _pendingHusks.Count > 0;

    internal static string[] HuskActNames => HuskActs.Select(a => a.ToString()).Append("Morph").ToArray();

    /// <summary>Draw one husk, as the glass of <see cref="Draw"/> would be with nothing inside.</summary>
    public void DrawHusk(Renderer r, Husk h)
    {
        r.Opacity = 1;
        if (h.Drawing is { } f) { DrawFigureHusk(r, h, f); return; }
        if (h.Broken) foreach (var t in h.Tris) r.Rim(Hull.Of(t.W), h.LineScale * ShardRimWidth, ShardRimAlpha);
        else r.Rim(h.Outline, h.LineScale, 1);
        foreach (var t in h.Tris)
        {
            r.FillPolygon(t.W, t.Fill, t.FillA);
            float edgeA = t.Front ? 0.85f : 0.3f;
            for (int i = 0; i < 3; i++)
            {
                if (t.Edge[i]) r.Line(t.W[i], t.W[(i + 1) % 3], White, edgeA, (t.Front ? 1.2f : 0.8f) * h.LineScale);
                else if (h.Broken) r.Line(t.W[i], t.W[(i + 1) % 3], White, edgeA * 0.4f, 0.6f * h.LineScale);
            }
        }
    }
}
