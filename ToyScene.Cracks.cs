using System.Numerics;

namespace DeskShardling;

/// <summary>
/// Cracks: a hard hit against a screen edge cracks the glass where it struck. Lines run out from the
/// contact point across the face that took the blow, more and longer the harder the hit; they ride
/// on the face as the cube turns, stay a while, then fade as the glass heals. Breaking clears them.
/// Held cracks need no repaint: only their fade does, at the slow in-place rate.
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
    }

    private readonly List<Crack> _cracks = new();

    private bool CracksFading => _cracks.Any(c => c.Age > CrackHold);

    /// <summary>For the crack test: how far any crack point strays off the cube's surface (DIP, body space).</summary>
    internal float CrackStray => _cracks.SelectMany(c => c.Segs).SelectMany(s => new[] { (P: s.A, s.N), (P: s.B, s.N) })
        .Select(x => MathF.Max(MathF.Abs(Vector3.Dot(x.P, x.N) - Edge / 2),
                     MathF.Max(MathF.Abs(x.P.X), MathF.Max(MathF.Abs(x.P.Y), MathF.Abs(x.P.Z))) - Edge / 2))
        .DefaultIfEmpty(0).Max();

    private void UpdateCracks(double dt)
    {
        if (State != ToyState.Intact) { _cracks.Clear(); return; }
        foreach (var c in _cracks) c.Age += dt;
        _cracks.RemoveAll(c => c.Age >= CrackHold + CrackFade);
    }

    /// <summary>Crack the glass for a hit toward <paramref name="into"/> (world, pointing at the wall).</summary>
    private void CrackAt(Vector2 into, float speed)
    {
        if (State != ToyState.Intact || speed < CrackFrom) return;
        float s = Math.Clamp((speed - CrackFrom) / (ShatterSpeed - CrackFrom), 0, 1);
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

        var crack = new Crack();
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
