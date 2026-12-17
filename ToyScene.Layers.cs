using System.Numerics;

namespace DeskShardling;

/// <summary>
/// How much of the screen the loose parts need to be drawn on. Drawing on a surface covering every monitor
/// halves the frame rate, so the pieces get one only as large as they will fly: the flight is run ahead to
/// find out. (Chips and drops work out theirs in the same way as they are made, see <see cref="Burst"/>.)
/// </summary>
public sealed partial class ToyScene
{
    private static readonly Rect Everywhere = new(-1e6, -1e6, 2e6, 2e6);
    private const float AreaSlack = 12;                 // DIPs: real steps are longer than the ones run ahead, so they land a little off
    private const float AheadDt = 1 / 120f;

    private Rect? _piecesArea;
    private bool _areaStale = true;                     // the pieces set off anew

    /// <summary>Pieces or the sling's arrow are out, and the small surface round the shape won't do.</summary>
    private bool Scattered => State != ToyState.Intact && !Gone;

    /// <summary>
    /// The area to draw the shape on, DIPs; null while the small surface that follows it will do. Asked once
    /// per paint. It holds still through a flight, and where possible through the pulling together after it.
    /// </summary>
    public Rect? WideArea()
    {
        if (SlingAim != null) return Everywhere;
        if (!Scattered) { _piecesArea = null; _areaStale = true; return null; }
        var now = PiecesNow(0);
        if (_areaStale)
        {
            var b = PiecesNow(AreaSlack);
            PiecesAhead(b);
            var want = b.ToRect();
            if (_piecesArea is not { } had || !had.Contains(want)) _piecesArea = want;
            _areaStale = false;
        }
        // Gone another way than foreseen (dragged off while pulling together, say): no more guessing.
        else if (!_piecesArea!.Value.Contains(now.ToRect())) _piecesArea = Everywhere;
        return _piecesArea;
    }

    /// <summary>A piece's reach from its middle, rim included.</summary>
    private float PieceReach => (Edge * 0.75f + 5) * _size;

    private Box PiecesNow(float slack)
    {
        var b = new Box();
        foreach (var s in _shards) b.Add(ToVector2(s.Pos), PieceReach + slack);
        foreach (var bubble in _bubbles) b.Add(bubble.Pos, bubble.R + 1 + slack);
        if (State == ToyState.Reforming) b.Add(DisplayP, ViewRadius + slack);   // the glow is back
        else if (_eyesFloat) b.Add(DisplayP, BodyRadius + slack);
        return b;
    }

    private void PiecesAhead(Box b)
    {
        float reach = PieceReach + AreaSlack, whole = ViewRadius + AreaSlack;
        if (State == ToyState.Reforming)
        {
            // Straight from where they are (in the box already) to the body, which drifts on a little and may come back off a wall.
            var way = Vel * (float)(_reformDur + _reformStagger);
            b.Add(P + way, whole);
            if (Field is { } f && Vector2.Distance(f.Confine(P + way, BodyRadius).p, P + way) > 0.5f) b.Add(P - way, whole);
            return;
        }
        if (_morph)
        {
            b.Add(_morphHome, MathF.Max(whole, Edge * 5 * _size + AreaSlack));
            return;
        }
        if (_piecesStill) return;
        var ahead = _shards.Select(s => new Shard { V = s.V, Edge = s.Edge, N = s.N, Pos = s.Pos, Vel = s.Vel }).ToArray();
        double until = _vanishing ? _fadeStart + FadeTime : _onDesk ? DeskBrokenTime : BrokenTime;
        for (double t = _stateTime; t < until; t += AheadDt)
        {
            var mid = Vector2.Zero;
            foreach (var s in ahead)
            {
                StepPiece(s, AheadDt);
                b.Add(ToVector2(s.Pos), reach);
                mid += ToVector2(s.Pos);
            }
            b.Add(mid / ahead.Length, whole);           // a click may pull them together at any moment
        }
    }
}
