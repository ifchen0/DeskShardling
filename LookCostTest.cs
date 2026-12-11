using System.Numerics;
using Vortice.Mathematics;

namespace DeskShardling;

/// <summary>
/// Offline cost of following the cursor: runs fixed cursor paths around a resting cube (no idle acts)
/// and counts the frames the scene asks to be redrawn. Run with <c>--look-cost</c>.
/// </summary>
internal static class LookCostTest
{
    private const double Dt = 1 / 60.0, Settle = 3, Run = 60;
    private static readonly Vector2 At = new(400, 400);

    public static void RunAll()
    {
        Report("behind sweep", t => Arc(t, 150, 1.05f, 8, up: true));
        Report("behind drift", t => Drift(t, At + new Vector2(0, -150)));
        Report("front sweep", t => Arc(t, 150, 1.05f, 8, up: false));
        Report("front drift", t => Drift(t, At + new Vector2(0, 120)));
    }

    /// <summary>Slow swing along an arc above (or below) the cube, +-<paramref name="half"/> rad.</summary>
    private static Vector2 Arc(double t, float r, float half, double period, bool up)
    {
        float th = half * MathF.Sin((float)(2 * Math.PI * t / period));
        return At + new Vector2(r * MathF.Sin(th), (up ? -1 : 1) * r * MathF.Cos(th));
    }

    /// <summary>A cursor resting near a spot, nudged a few DIPs now and then (as while reading).</summary>
    private static Vector2 Drift(double t, Vector2 around)
    {
        int step = (int)(t / 0.7);
        var rng = new Random(step);
        return around + new Vector2(rng.Next(-40, 41), rng.Next(-20, 21));
    }

    private static void Report(string name, Func<double, Vector2> cursor)
    {
        var scene = new ToyScene
        {
            Field = new Playfield(new[] { new Rect(0, 0, 800, 800) }),
            P = At,
            NoAutoActs = true,
        };
        scene.Reseed(1234);
        scene.SetLevelNow(0.5f);
        scene.Cursor = null;
        for (double t = 0; t < Settle; t += Dt) scene.Step(Dt);
        int active = 0, frames = 0;
        for (double t = 0; t < Run; t += Dt, frames++)
        {
            scene.Cursor = cursor(t);
            scene.Step(Dt);
            if (scene.IsActive) active++;
        }
        Console.WriteLine($"{name,-14} {active,5} / {frames} frames redrawn ({100.0 * active / frames:0.0}%)");
    }
}
