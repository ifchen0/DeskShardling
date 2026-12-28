using System.Numerics;

namespace DeskShardling;

/// <summary>A triangle of a generated shape: right angle at A, legs one cube edge long; shape space at size 1.</summary>
public readonly record struct MorphTri(Vector3 A, Vector3 B, Vector3 C)
{
    public Vector3 Centroid => (A + B + C) / 3;
    public MorphTri Map(Func<Vector3, Vector3> f) => new(f(A), f(B), f(C));
}

/// <summary>
/// New shapes out of the cube's twelve pieces: grown like a crystal, one triangle at a time glued
/// edge to matching edge (leg to leg, long side to long side) at a fold of 0, 60, 90 or 120 degrees,
/// never through another piece. Usually a small motif is grown and repeated 2, 3, 4 or 6 times
/// round the vertical axis, so the pile reads as a made thing; sometimes all twelve grow freely.
/// Shape space follows body space: +Y is down.
/// </summary>
public static class MorphShapes
{
    private const float L = ToyScene.Edge;
    private static readonly int[] Symmetries = { 1, 2, 2, 3, 3, 4, 4, 6 };
    private static readonly (float deg, float w)[] Folds =
        { (0, 2), (60, 1), (-60, 1), (90, 1.5f), (-90, 1.5f), (120, 1), (-120, 1) };

    public static List<MorphTri>? Generate(Random rng)
    {
        for (int attempt = 0; attempt < 40; attempt++)
        {
            int n = Symmetries[rng.Next(Symmetries.Length)];
            var tris = TryGrow(rng, n, compact: rng.Next(3) > 0);
            if (tris == null) continue;
            var c = tris.Aggregate(Vector3.Zero, (a, t) => a + t.Centroid) / tris.Count;
            if (tris.Max(t => new[] { t.A, t.B, t.C }.Max(v => Vector3.Distance(v, c))) > 2.2f * L) continue;
            return tris;
        }
        return null;
    }

    private static List<MorphTri>? TryGrow(Random rng, int n, bool compact)
    {
        int k = 12 / n;
        var copies = Enumerable.Range(0, n).Select(j => Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.Tau * j / n)).ToArray();
        var all = new List<MorphTri>();
        var motif = new List<MorphTri>();

        // The seed: standing in a plane through the axis, lying flat, or any way at all.
        var seedRot = rng.Next(3) switch
        {
            0 => Quaternion.CreateFromAxisAngle(Vector3.UnitY, Rand(rng, 0, MathF.Tau)) * Quaternion.Identity,
            1 => Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2),
            _ => Quaternion.Normalize(new Quaternion(Rand(rng, -1, 1), Rand(rng, -1, 1), Rand(rng, -1, 1), Rand(rng, -1, 1))),
        };
        var seed = new MorphTri(Vector3.Zero, new Vector3(L, 0, 0), new Vector3(0, L, 0));
        var sc = seed.Centroid;
        var off = new Vector3(n == 1 ? 0 : Rand(rng, 0.2f, 0.8f) * L, 0, 0);
        if (!Place(seed.Map(v => Vector3.Transform(v - sc, seedRot) + off))) return null;

        for (int tries = 0; motif.Count < k; tries++)
        {
            if (tries > 300) return null;
            if (Grow(rng, motif, all, compact) is { } t) Place(t);
        }
        return all;

        bool Place(MorphTri t)
        {
            var group = copies.Select(q => t.Map(v => Vector3.Transform(v, q))).ToList();
            for (int i = 0; i < group.Count; i++)
            {
                for (int j = i + 1; j < group.Count; j++)
                    if (Clash(group[i], group[j])) return false;
                foreach (var a in all)
                    if (Clash(group[i], a)) return false;
            }
            all.AddRange(group);
            motif.Add(t);
            return true;
        }
    }

    /// <summary>A new triangle on a free edge of the motif, or null if the edge picked is taken.</summary>
    private static MorphTri? Grow(Random rng, List<MorphTri> motif, List<MorphTri> all, bool compact)
    {
        var centre = motif.Aggregate(Vector3.Zero, (a, t) => a + t.Centroid) / motif.Count;
        var edges = new List<(Vector3 p, Vector3 q, Vector3 r, bool hyp, float w)>();
        foreach (var t in motif)
            foreach (var (p, q, r, hyp) in new[] { (t.A, t.B, t.C, false), (t.A, t.C, t.B, false), (t.B, t.C, t.A, true) })
            {
                if (all.Count(o => Has(o, p) && Has(o, q)) > 1) continue;      // already shared
                float d = Vector3.Distance((p + q) / 2, centre);
                edges.Add((p, q, r, hyp, compact ? MathF.Exp(-d / (0.5f * L)) : 1));
            }
        if (edges.Count == 0) return null;
        var e = Pick(rng, edges, x => x.w);

        var axis = Vector3.Normalize(e.q - e.p);
        var u = e.r - (e.p + axis * Vector3.Dot(e.r - e.p, axis));
        u = Vector3.Normalize(u);                       // in the old piece's plane, toward its far corner
        float fold = Pick(rng, Folds, f => f.w).deg * MathF.PI / 180;
        var d2 = Vector3.Transform(-u, Quaternion.CreateFromAxisAngle(axis, fold));
        if (e.hyp) return new MorphTri((e.p + e.q) / 2 + d2 * (L / MathF.Sqrt(2)), e.p, e.q);
        return rng.Next(2) == 0 ? new MorphTri(e.p, e.q, e.p + d2 * L) : new MorphTri(e.q, e.p, e.q + d2 * L);
    }

    private static bool Has(MorphTri t, Vector3 v) =>
        Vector3.DistanceSquared(t.A, v) < 0.01f || Vector3.DistanceSquared(t.B, v) < 0.01f || Vector3.DistanceSquared(t.C, v) < 0.01f;

    /// <summary>Whether two pieces would overlap: crossing through each other, or lying on top of each other.</summary>
    private static bool Clash(MorphTri a, MorphTri b)
    {
        int shared = (Has(b, a.A) ? 1 : 0) + (Has(b, a.B) ? 1 : 0) + (Has(b, a.C) ? 1 : 0);
        if (shared == 3) return true;
        if (shared == 2) return Vector3.Distance(a.Centroid, b.Centroid) < 0.2f * L;   // folded flat onto each other
        // Shrunk a little, so touching at a corner isn't crossing.
        var sa = Shrink(a); var sb = Shrink(b);
        if (Crosses(sa, sb) || Crosses(sb, sa)) return true;
        var pa = Samples(a); var pb = Samples(b);
        foreach (var p in pa)
            foreach (var q in pb)
                if (Vector3.DistanceSquared(p, q) < 0.22f * L * 0.22f * L) return true;
        return false;
    }

    private static MorphTri Shrink(MorphTri t)
    {
        var c = t.Centroid;
        return t.Map(v => c + (v - c) * 0.95f);
    }

    private static IEnumerable<Vector3> Samples(MorphTri t)
    {
        yield return t.Centroid;
        yield return 0.6f * t.A + 0.2f * t.B + 0.2f * t.C;
        yield return 0.2f * t.A + 0.6f * t.B + 0.2f * t.C;
        yield return 0.2f * t.A + 0.2f * t.B + 0.6f * t.C;
        yield return 0.45f * t.A + 0.45f * t.B + 0.1f * t.C;
        yield return 0.45f * t.A + 0.1f * t.B + 0.45f * t.C;
        yield return 0.1f * t.A + 0.45f * t.B + 0.45f * t.C;
    }

    /// <summary>Whether an edge of <paramref name="a"/> passes through triangle <paramref name="b"/>.</summary>
    private static bool Crosses(MorphTri a, MorphTri b) =>
        Segment(a.A, a.B, b) || Segment(a.B, a.C, b) || Segment(a.C, a.A, b);

    private static bool Segment(Vector3 p, Vector3 q, MorphTri t)
    {
        // Moller-Trumbore on the segment p..q.
        var dir = q - p;
        var e1 = t.B - t.A; var e2 = t.C - t.A;
        var h = Vector3.Cross(dir, e2);
        float det = Vector3.Dot(e1, h);
        if (MathF.Abs(det) < 1e-6f) return false;       // parallel: the samples catch overlap in a plane
        float inv = 1 / det;
        var s = p - t.A;
        float u = Vector3.Dot(s, h) * inv;
        if (u < 0 || u > 1) return false;
        var qv = Vector3.Cross(s, e1);
        float v = Vector3.Dot(dir, qv) * inv;
        if (v < 0 || u + v > 1) return false;
        float x = Vector3.Dot(e2, qv) * inv;
        return x >= 0 && x <= 1;
    }

    private static T Pick<T>(Random rng, IReadOnlyList<T> items, Func<T, float> weight)
    {
        float total = items.Sum(weight), r = (float)rng.NextDouble() * total;
        foreach (var it in items)
            if ((r -= weight(it)) <= 0) return it;
        return items[^1];
    }

    private static float Rand(Random rng, float a, float b) => a + (float)rng.NextDouble() * (b - a);
}

public sealed partial class ToyScene
{
    // Rearrange: an idle trick on the shatter's footing. The pieces burst apart a little (the water
    // spills onto the desk), gather into a new shape grown from the same twelve triangles, turn it
    // slowly about the vertical a few seconds, then pull back into the cube where it stood. The cursor
    // coming onto the shape does one of three things, as likely: it pulls back into the cube at once,
    // gathers into yet another shape, or breaks, the pieces dropping to lie strewn on the desk a while. A click pulls it back early, as with any break. The eyes stay where they were all along, floating if
    // no piece happens to be there.
    private const double MorphBurst = 0.3;              // seconds flying apart
    private const double MorphAssemble = 0.6;           // per-piece flight into the new shape
    private const double MorphStagger = 0.3;            // max start delay per piece
    private bool _morph, _morphCaptured;
    private bool _morphOff;                             // the cursor has been off the shape since it began
    private double _morphEnd;                           // state time the cube comes back
    private float _morphYaw, _morphSpin;
    private Vector2 _morphHome;
    private bool _eyesFloat;                            // eyes stay where the cube's eye face was, in mid-air

    /// <summary>Start the rearrange; false if it can't be done now (then another act is picked).</summary>
    private bool BeginMorph()
    {
        if (_die > 0 || _leaving) return false;
        var tris = MorphShapes.Generate(_rng);
        if (tris == null) return false;
        Interrupt();

        // The water spills where the cube stands, as when a die breaks on landing.
        float h = Edge / 2 * _size;
        _deskPoint = new Vector3(P, 0) + Down * h;
        _dropFloor = _deskPoint.Y - Down.Z * _deskPoint.Z / Down.Y;
        SpawnDrops(new Vector2(0, -40), 150);           // before the state change: the liquid is only defined while whole
        _spilled = true;

        var q = DisplayQ;
        foreach (var s in _shards) { s.Pos = Target(s); s.Rot = q; }
        SetState(ToyState.Shattered);
        _morph = true;
        _eyesFloat = true;
        _wide = MathF.Max(_wide, 0.8f);
        _morphCaptured = false;
        _morphOff = false;
        _morphHome = P;
        _onDesk = false;
        _vanishing = false;
        _level = 0;                                     // refills once whole again
        _flash = 0.6;

        AssignShape(tris);
        foreach (var s in _shards)
        {
            var outward = Vector3.Normalize(Vector3.Transform(s.C, q));
            s.Vel = outward * Rand(0.5f, 1.2f) * 150 - Down * Rand(30, 90);
            s.Spin = new Vector3(Rand(-1, 1), Rand(-1, 1), Rand(-1, 1)) * Rand(3, 9);
        }
        _morphYaw = _yaw;
        _morphSpin = Rand(0.35f, 0.7f) * (_rng.Next(2) == 0 ? -1 : 1);
        _morphEnd = MorphBurst + MorphAssemble + MorphStagger + Rand(3, 6);
        return true;
    }

    /// <summary>Deal the pieces out over a new shape, centred on the axis, its lowest point on the desk where the cube's bottom was.</summary>
    private void AssignShape(List<MorphTri> tris)
    {
        var centre = tris.Aggregate(Vector3.Zero, (a, t) => a + t.Centroid) / tris.Count;
        float bottom = tris.Max(t => MathF.Max(t.A.Y, MathF.Max(t.B.Y, t.C.Y)));
        var shift = new Vector3(-centre.X, Edge / 2 - bottom, -centre.Z);
        var order = _shards.OrderBy(_ => _rng.Next()).ToArray();
        for (int i = 0; i < order.Length; i++) Assign(order[i], tris[i], centre, shift);
    }

    /// <summary>Start the flight into the shape from where the pieces are now.</summary>
    private void CaptureMorph()
    {
        _morphCaptured = true;
        foreach (var s in _shards)
        {
            s.FromPos = s.Pos;
            s.FromRot = s.Rot;
            s.Delay = Rand(0, (float)MorphStagger);
        }
    }

    /// <summary>From one shape straight into another, with a full stay there; false if none was found.</summary>
    private bool ChangeMorph()
    {
        if (MorphShapes.Generate(_rng) is not { } tris) return false;
        AssignShape(tris);
        CaptureMorph();
        _stateTime = MorphBurst;                        // no burst this time: gathering starts now
        _morphOff = false;                              // the cursor has to leave before it can set it off again
        _morphEnd = MorphBurst + MorphAssemble + MorphStagger + Rand(3, 6);
        _wide = MathF.Max(_wide, 0.8f);
        return true;
    }

    /// <summary>Give a piece its place in the new shape, outer side out.</summary>
    private static void Assign(Shard s, MorphTri t, Vector3 centre, Vector3 shift)
    {
        int a = 0;
        for (int i = 0; i < 3; i++)
            if (MathF.Abs(Vector3.Dot(s.V[(i + 1) % 3] - s.V[i], s.V[(i + 2) % 3] - s.V[i])) < 1e-3f) a = i;
        Vector3 A = s.V[a], B = s.V[(a + 1) % 3], C = s.V[(a + 2) % 3];
        var rot = FrameRotation(A, B, C, t.A, t.B, t.C);
        var pc = t.Centroid;
        if (Vector3.Dot(Vector3.Transform(s.N, rot), pc - centre) < 0) rot = FrameRotation(A, B, C, t.A, t.C, t.B);
        s.FormRot = rot;
        s.FormPos = pc + shift;
    }

    /// <summary>The rotation taking triangle a, b, c onto the congruent a2, b2, c2, corner to corner.</summary>
    private static Quaternion FrameRotation(Vector3 a, Vector3 b, Vector3 c, Vector3 a2, Vector3 b2, Vector3 c2)
    {
        var n1 = Vector3.Normalize(Vector3.Cross(b - a, c - a));
        var n2 = Vector3.Normalize(Vector3.Cross(b2 - a2, c2 - a2));
        var axis = Vector3.Cross(n1, n2);
        float sin = axis.Length(), cos = Vector3.Dot(n1, n2);
        Quaternion q1;
        if (sin > 1e-6f) q1 = Quaternion.CreateFromAxisAngle(axis / sin, MathF.Atan2(sin, cos));
        else if (cos > 0) q1 = Quaternion.Identity;
        else q1 = Quaternion.CreateFromAxisAngle(Vector3.Normalize(b - a), MathF.PI);   // turned over
        var v = Vector3.Transform(Vector3.Normalize(b - a), q1);
        var e = Vector3.Normalize(b2 - a2);
        float ang = MathF.Atan2(Vector3.Dot(n2, Vector3.Cross(v, e)), Vector3.Dot(v, e));
        return Quaternion.Normalize(Quaternion.Concatenate(q1, Quaternion.CreateFromAxisAngle(n2, ang)));
    }

    private (Vector3 pos, Quaternion rot) MorphTarget(Shard s)
    {
        var q = Pose(_morphYaw, RestPitch);
        return (new Vector3(_morphHome, 0) + Vector3.Transform(s.FormPos * _size, q), Quaternion.Concatenate(s.FormRot, q));
    }

    /// <summary>One piece's motion: flying apart, then into its place in the turning shape.</summary>
    private void StepMorphShard(Shard s, float dt)
    {
        if (!_morphCaptured)
        {
            s.Vel *= MathF.Exp(-2.5f * dt);
            s.Spin *= MathF.Exp(-1f * dt);
            s.Pos += s.Vel * dt;
            s.Rot = Integrate(s.Rot, s.Spin, dt);
            CollideShard(s);
            return;
        }
        float u = (float)Math.Clamp((_stateTime - MorphBurst - s.Delay) / MorphAssemble, 0, 1);
        float ease = u * u * (3 - 2 * u);
        var (pos, rot) = MorphTarget(s);
        s.Pos = Vector3.Lerp(s.FromPos, pos, ease);
        s.Rot = Quaternion.Slerp(s.FromRot, rot, ease);
    }

    private void UpdateMorph(float dt)
    {
        if (!_morphCaptured && _stateTime >= MorphBurst) CaptureMorph();
        if (_morphCaptured) _morphYaw += _morphSpin * dt;
        CheckMorphHuskMoment();
        if (_stateTime >= _morphEnd) BeginReform();
    }

    /// <summary>
    /// The cursor moving onto the finished shape: back into the cube, into another shape, or it breaks, as likely each. Not a still cursor the shape turns into, and
    /// not one that was on the cube all along until it has been off once.
    /// </summary>
    private void CheckMorphTouch()
    {
        if (!_morph || State != ToyState.Shattered || _leaving) return;
        bool on = Cursor is { } c && Husk.Inside(
            Hull.Of(_shards.SelectMany(s => s.V.Select(v => s.Pos + Vector3.Transform((v - s.C) * _size, s.Rot))).ToList()), c);
        if (!on) { _morphOff = true; return; }
        if (!_morphOff || _cursorVel == Vector2.Zero || _stateTime < MorphBurst + MorphAssemble + MorphStagger) return;
        int next = _rng.Next(3);
        if (next == 0) DropMorph(_cursorVel);
        else if (next == 1 || !ChangeMorph()) BeginReform();
    }

    /// <summary>
    /// The shape comes apart where it stands: no burst, the pieces fall onto the desk under it (where the
    /// water already spilled), nudged a little along <paramref name="push"/>, and it pulls itself together there.
    /// </summary>
    private void DropMorph(Vector2 push)
    {
        const float Power = 45;                         // it gives way rather than bursts
        push *= 0.1f;
        if (push.Length() > 120) push = Vector2.Normalize(push) * 120;
        GlassSfx.Shatter(140, P, push);                 // sounds like a die cracking on landing
        _pendingHusks.RemoveAll(h => h.Broken);         // this pose is gone: no copy of it turns up later
        SetState(ToyState.Shattered);                   // ends the rearrange
        _onDesk = true;
        _hueIndex = (_hueIndex + 1) % Tints.Length;
        _flash = 1;
        var middle = _shards.Aggregate(Vector3.Zero, (a, s) => a + s.Pos) / _shards.Length;
        foreach (var s in _shards)
        {
            var outward = s.Pos - middle;
            outward = outward.LengthSquared() < 1 ? -Down : Vector3.Normalize(outward);
            s.Vel = new Vector3(push, 0) + outward * Rand(0.6f, 1.4f) * Power - Down * Rand(0, 40);
            s.Spin = new Vector3(Rand(-1, 1), Rand(-1, 1), Rand(-1, 1)) * Rand(4, 14);
        }
    }
}
