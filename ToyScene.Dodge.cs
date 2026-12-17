using System.Numerics;

namespace DeskShardling;

/// <summary>
/// Wary after being broken too often: it keeps away from the cursor. A few breaks in a short while and
/// it glides off whenever the cursor comes near; a few more and it either dashes off much faster or
/// vanishes, popping up somewhere far off. It calms down again as those breaks age out of the window.
/// </summary>
public sealed partial class ToyScene
{
    private const double WaryWindow = 120;              // seconds a break is remembered
    private const int WaryBreaks = 3, ScaredBreaks = 5; // breaks within the window for each stage
    private const float DodgeRange = 100f;              // DIPs between cursor and body edge that is too close, when first wary
    private const float RangePerBreak = 25f, MaxDodgeRange = 250f;  // keeps farther away with every further break
    private const float DodgeGlideSpeed = 500f;         // DIPs per second
    private const float DodgeFarMin = 400f;             // DIPs from the cursor a vanish lands at least
    private const double DodgeCooldown = 1.0;           // seconds after a dodge before the next one
    // Scared (second stage): dashes faster and dodges again sooner.
    private const float ScaredDashSpeed = 1200f;
    private const double ScaredCooldown = 0.5;

    private readonly Queue<double> _breaks = new();
    private bool _dodging;
    private double _dodgeCooldown;

    /// <summary>Hopping, gliding or dashing off from the cursor (not vanishing): no roll, so the face stays readable.</summary>
    private bool Fleeing => _dodging && _roamTarget != null && _travel is Travel.Glide or Travel.Hop;

    /// <summary>The fast scared dash: eyes squeezed shut "&gt; &lt;". A slower glide looks back warily.</summary>
    private bool Dashing => Fleeing && _roamSpeed >= ScaredDashSpeed;

    /// <summary>0 = at ease, 1 = glides away from the cursor, 2 = dashes or vanishes away from it.</summary>
    private int Wariness
    {
        get
        {
            while (_breaks.Count > 0 && _time - _breaks.Peek() > WaryWindow) _breaks.Dequeue();
            return _breaks.Count >= ScaredBreaks ? 2 : _breaks.Count >= WaryBreaks ? 1 : 0;
        }
    }

    /// <summary>The user broke it: counts toward wariness.</summary>
    private void NoteBreak() => _breaks.Enqueue(_time);

    private void UpdateDodge(float dt)
    {
        _dodgeCooldown = Math.Max(0, _dodgeCooldown - dt);
        if (_dodging && _roamTarget == null) _dodging = false;          // arrived or cancelled
        // Still gliding off and the cursor caught up: dodge again from here. A vanish runs its course.
        if (_dodging && _travel == Travel.Vanish) return;
        if (_dodgeCooldown > 0 || !Calm || _leaving || Dozing || Talking || HasNews) return;
        if (Cursor is not { } c || Field is not { } field) return;
        int stage = Wariness;
        if (stage == 0) return;
        float d = Vector2.Distance(c, P);
        float range = MathF.Min(MaxDodgeRange, DodgeRange + RangePerBreak * (_breaks.Count - WaryBreaks));
        if (d > range + BodyRadius) return;
        DodgeFrom(c, field, stage);
    }

    /// <summary>A single click while wary: runs off from the click at once, whatever it was doing. False when at ease.</summary>
    private bool DodgeClick(Vector2 at)
    {
        if (State != ToyState.Intact || Dragging || _leaving || Field is not { } field) return false;
        int stage = Wariness;
        return stage > 0 && DodgeFrom(at, field, stage);
    }

    private bool DodgeFrom(Vector2 c, Playfield field, int stage)
    {
        Interrupt();
        EndDie();
        Vel = Vector2.Zero;
        W = Vector3.Zero;
        _visit = VisitPhase.None;
        _wide = MathF.Max(_wide, 0.8f);
        _dodgeCooldown = stage == 2 ? ScaredCooldown : DodgeCooldown;
        // Scared: half the time a fast dash twice as far, otherwise vanish; cornered, vanish anyway.
        bool ok = stage == 1 ? GlideAway(field, c, DodgeGlideSpeed, 1) || VanishAway(field, c)
                : _rng.Next(2) == 0 ? GlideAway(field, c, ScaredDashSpeed, 2) || VanishAway(field, c)
                : VanishAway(field, c);
        _dodging = ok;
        System.Diagnostics.Debug.WriteLine($"dodge: stage {stage}, {(ok ? "away" : "cornered")}");
        return ok;
    }

    /// <summary>Glide straight away from the cursor, or sideways along a wall when backed into it.</summary>
    private bool GlideAway(Playfield field, Vector2 cursor, float speed, float reach)
    {
        var off = P - cursor;
        var away = off.LengthSquared() > 1 ? Vector2.Normalize(off) : new Vector2(_rng.Next(2) == 0 ? -1 : 1, 0);
        float step = (DodgeRange + BodyRadius + 60) * reach;
        var side = new Vector2(-away.Y, away.X);
        foreach (var dir in new[] { away, Vector2.Normalize(away + side), Vector2.Normalize(away - side), side, -side })
        {
            var spot = field.Confine(P + dir * step, BodyRadius).p;
            if (Vector2.Distance(spot, cursor) < DodgeRange + BodyRadius) continue;     // still within reach
            if (SetRoamTarget(spot, speed)) return true;
        }
        return false;
    }

    /// <summary>Set the pose at once (while out of sight), upright and turned toward <paramref name="at"/>.</summary>
    private void FaceAt(Vector2 at)
    {
        (_toYaw, _toPitch) = HeadingToward(at - P);
        _yaw = _toYaw; _pitch = _toPitch;
        Q = _uprightQ = Posed(_yaw, _pitch);
        W = Vector3.Zero;
        _upright = true;
    }

    /// <summary>Shrink away and pop up at a random spot on the same monitor, well clear of the cursor.</summary>
    private bool VanishAway(Playfield field, Vector2 cursor)
    {
        var a = field.Areas[field.AreaFor(P)];
        float r = BodyRadius;
        for (int i = 0; i < 12; i++)
        {
            var spot = new Vector2(Rand((float)a.X + r, (float)(a.X + a.Width) - r), Rand((float)a.Y + r, (float)(a.Y + a.Height) - r));
            if (Vector2.Distance(spot, cursor) < DodgeFarMin) continue;
            if (!SetRoamTarget(spot)) continue;
            _travel = Travel.Vanish;
            _vanishT = 0;
            return true;
        }
        return false;
    }
}
