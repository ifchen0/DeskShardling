using System.Numerics;

namespace DeskShardling;

/// <summary>
/// Things it does when asked from the menu ("Do something"): the idle acts that are plain to see, the rarer ones
/// likelier, or a picture left behind as it steps aside. Asked while it is broken, on its way or busy, it does it
/// as soon as it can.
/// </summary>
public sealed partial class ToyScene
{
    /// <summary>One such thing: an idle act by name, or a picture to leave.</summary>
    internal sealed record Deed(string Act, Figure? Figure = null);

    internal const string PictureDeed = "Picture";
    private const double DeedKeep = 20;                 // seconds until one it couldn't start is forgotten
    private const float AsideMax = 260;                 // DIPs: how far it steps aside from a picture

    private static readonly (string Act, int Weight)[] Deeds =
    [
        (nameof(IdleAct.Morph), 3), (nameof(IdleAct.Toss), 3), (PictureDeed, 3),
        (nameof(IdleAct.Blend), 2), (nameof(IdleAct.Recolour), 2), (nameof(IdleAct.Roll), 2),
        (nameof(IdleAct.Shrink), 1), (nameof(IdleAct.Bubbles), 1), (nameof(IdleAct.Jiggle), 1), (nameof(IdleAct.Spin), 1),
    ];

    internal static IEnumerable<string> DeedNames => Deeds.Select(d => d.Act);

    private Deed? _deed;                                // asked for, not started yet
    private double _deedUntil;
    private bool _blendUnseen;                          // hiding with the cursor on it since before: no find until it has been off once

    /// <summary>Whether it takes requests: not while it leaves or updates.</summary>
    internal bool TakesDeeds => !_leaving && !_working && Field != null;

    /// <summary>One at random, not the same act as <paramref name="last"/>; <paramref name="picture"/> supplies the drawing.</summary>
    internal static Deed PickDeed(Deed? last, Func<Figure?> picture)
    {
#if DEBUG
        if (Environment.GetEnvironmentVariable("DS_ACT") is { Length: > 0 } force && DeedNames.Contains(force))
            return new Deed(force, force == PictureDeed ? picture() : null);
#endif
        var pool = Deeds.Where(d => d.Act != last?.Act).SelectMany(d => Enumerable.Repeat(d.Act, d.Weight)).ToArray();
        string act = pool[Random.Shared.Next(pool.Length)];
        if (act != PictureDeed) return new Deed(act);
        return picture() is { } f ? new Deed(act, f) : new Deed(nameof(IdleAct.Spin));
    }

    /// <summary>Do it now, dropping an idle act or a trip under way, or as soon as it is whole and still.</summary>
    internal void Perform(Deed deed)
    {
        if (!TakesDeeds) return;
        Played(0.4f);
        if (State == ToyState.Intact && !Dragging) Interrupt();
        _deed = deed;
        _deedUntil = _time + DeedKeep;
    }

    private void UpdateDeed()
    {
        if (_deed is not { } d) return;
        if (_time > _deedUntil || !TakesDeeds) { _deed = null; return; }
        if (!Calm || _act != IdleAct.None || _roamTarget != null || _sleep > 0 || HasNews) return;
        _deed = null;
        if (d.Figure is { } f)
        {
            _trailLeft = 0;
            LeaveFigure(f);
            StepAside();
            return;
        }
        StartAct(Enum.Parse<IdleAct>(d.Act));
        if (_act == IdleAct.Blend) _blendUnseen = _cursorInside;
    }

    /// <summary>A short way off, clear of what it leaves here and of the husks about if it can.</summary>
    private void StepAside()
    {
        float body = Radius * MathF.Max(_size, _sizeTarget);
        float near = MathF.Max(WanderNear, 3.2f * body);
        foreach (var h in _pendingHusks) near = MathF.Max(near, h.Radius + body + 6 * h.LineScale + 1);     // nearer, it wouldn't show
        float far = MathF.Max(AsideMax, near + 2 * RoamStep);
        var spots = RoamGrid(Field!.Areas[Field.AreaFor(P)], _sizeTarget)
            .Where(c => Vector2.Distance(c, P) is var d && d >= near && d <= far)
            .OrderBy(c => _husks.Any(h => Vector2.Distance(h.Center, c) < h.Radius + BodyRadius) ? 1 : 0).ThenBy(_ => _rng.Next());
        foreach (var c in spots)
        {
            if (!SetRoamTarget(c)) continue;
            _trailLeft = 0;
            if (_edgeStay) _edgeBound = true;           // its spot at the edge is there now, not back through the picture
            return;
        }
    }

    /// <summary>Turn its face to the side the cursor isn't on for a while.</summary>
    internal void TurnAway(double seconds)
    {
        float side = Cursor is { } c && c.X > P.X ? -1 : 1;
        LookToward(P + new Vector2(side * LookRange * 1.3f, -0.2f * LookRange), seconds);
    }

    internal bool DeedWaiting => _deed != null;
    internal string ActName => _morph ? nameof(IdleAct.Morph) : _act.ToString();
}
