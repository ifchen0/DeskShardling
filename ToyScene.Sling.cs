using System.Numerics;

namespace DeskShardling;

/// <summary>The slingshot's aim: which way the cube will fly and how hard, drawn as an arrow.</summary>
public sealed partial class ToyScene
{
    /// <summary>While pulled back in the slingshot: the way it will fly (scene DIPs), else null.</summary>
    public Vector2? SlingAim;
    /// <summary>How far it is pulled, 0 .. 1 of the longest pull.</summary>
    public float SlingPower;

    private const float ArrowGap = 1.3f;                // arrow starts this many body radii out

    /// <summary>
    /// Facing the shot all the way round: down the screen is toward the viewer, sideways is side on, and up
    /// the screen turns its back (the screen read as a desk seen from the front). Tipped down a little for
    /// a shot downward.
    /// </summary>
    private (float Yaw, float Pitch) SlingHeading(Vector2 aim)
    {
        var d = Vector2.Normalize(aim);
        return (MathF.Atan2(d.X, d.Y), RestPitch - 0.3f * MathF.Max(0, d.Y));
    }

    private void DrawSlingArrow(Renderer r)
    {
        if (SlingAim is not { } aim || State != ToyState.Intact || aim.LengthSquared() < 1e-6f) return;
        var dir = Vector2.Normalize(aim);
        var side = new Vector2(-dir.Y, dir.X);
        // Front and back halves match: each reaches as far past the cube as the pull does.
        float rad = BodyRadius, len = aim.Length() - rad * ArrowGap;
        if (len <= 0) return;
        float head = MathF.Min(MathF.Max(6, rad * 0.45f), len), width = MathF.Max(2, rad * 0.12f);
        var a = DisplayP + dir * rad * ArrowGap;
        var tip = a + dir * len;
        var b = tip - dir * head;                       // the shaft stops at the head's base

        static Vector3 V(Vector2 v) => new(v.X, v.Y, 0);
        float alpha = 0.55f + 0.4f * SlingPower;
        r.LineShadow(V(a), V(b), 0.25f * alpha, width, 1.5f);
        r.Line(V(a), V(b), White, alpha, width, roundCaps: true);
        // The back half: from the far side of the cube out to where it is being pulled.
        var tailFrom = DisplayP - dir * rad * ArrowGap;
        var tailTo = DisplayP - aim;
        r.LineShadow(V(tailFrom), V(tailTo), 0.25f * alpha, width, 1.5f);
        r.Line(V(tailFrom), V(tailTo), White, alpha, width, roundCaps: true);
        var tri = new[] { tip, b + side * head * 0.6f, b - side * head * 0.6f };
        r.Rim(tri, 0.5f, alpha);
        r.FillPolygon(tri.Select(V).ToArray(), White, alpha);
    }
}
