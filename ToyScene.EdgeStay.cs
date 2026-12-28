using System.Numerics;

namespace DeskShardling;

/// <summary>
/// Edge stay: with a screen whose content keeps changing under it (a game's scrolling map), plain spots
/// turn up but don't last, and going from one to the next never ends. After a few that didn't last, or
/// with none at all, it goes to the least cluttered spot along its monitor's edge and stops looking.
/// It ends once windows moved, or when a plain spot is seen that does last.
/// </summary>
public sealed partial class ToyScene
{
    private const int MaxShortStays = 2;                // plain spots in a row that didn't last before giving up
    private const double EdgeCheckInterval = 300;       // seconds between looks for a plain spot again
    private const float EdgeNearEnough = 0.1f;          // clutter this close to the best counts as good: the nearest of those

    private int _shortStays;
    private bool _edgeStay;
    private bool _edgeBound;                            // the trip under way is the one to the edge spot
    private bool _edgePlaced;                           // at the spot: got there, or put somewhere by the user
    private Vector2? _edgeSpot;                         // where to go back to after a visit to the cursor and the like
    private List<Rect>? _edgeLayout;
    private double _edgeCheckAt;
    private Vector2? _edgePlain;                        // a plain spot seen at the last look: has it lasted?

    /// <summary>Note whether the plain spot it had settled on lasted.</summary>
    private void JudgeStay(bool plain, IReadOnlyList<Rect> layout)
    {
        if (_settledRects != null && !SameRects(_settledRects, layout)) { _shortStays = 0; return; }   // not the content's doing
        if (_settledAt != P) return;
        if (!plain)
        {
            _shortStays++;
            _settledAt = new Vector2(float.NaN);        // counted once
        }
        else if (_time - _settledTime >= RecheckInterval) _shortStays = 0;
    }

    private void BeginEdgeStay(IReadOnlyList<Rect> layout, Func<Vector2, float, float> clutter)
    {
        _edgeStay = true;
        _edgePlaced = false;
        _edgeSpot = null;
        _edgePlain = null;
        _edgeLayout = layout.ToList();
        _edgeCheckAt = _time + EdgeCheckInterval;
        _settledAt = new Vector2(float.NaN);
        if (_fitSize) _sizeTarget = FitSizes.Last();    // no room anywhere: in the way as little as can be
        GoToEdge(clutter);
    }

    private void EndEdgeStay(int shortStays)
    {
        _edgeStay = _edgeBound = _edgePlaced = false;
        _edgeSpot = _edgePlain = null;
        _edgeLayout = null;
        _shortStays = shortStays;
        _wanderAt = double.PositiveInfinity;            // a new stay starts where it settles next
    }

    /// <summary>The planning while staying at the edge. False once that is over and the usual planning applies.</summary>
    private bool PlanEdgeStay(IReadOnlyList<Rect> layout, Func<Vector2, float, float> busyness, Func<Vector2, float, float> clutter)
    {
        if (!SameRects(_edgeLayout, layout)) { EndEdgeStay(0); return false; }
        if (!_edgePlaced) { GoToEdge(clutter); return true; }
        _edgeSpot = P;
        if (_time < _edgeCheckAt) return true;

        float pad = BodyRadius + 4;
        if (_edgePlain is not { } spot)
        {
            float here = busyness(P, pad);
            if (float.IsNaN(here)) return true;         // no earlier capture yet: next check
            _edgePlain = here <= QuietLevel ? P : NearestPlain(busyness, pad);
            _edgeCheckAt = _time + (_edgePlain == null ? EdgeCheckInterval : RecheckInterval);
            return true;
        }

        float now = busyness(spot, pad);
        if (float.IsNaN(now)) return true;
        _edgePlain = null;
        _edgeCheckAt = _time + EdgeCheckInterval;
        if (now > QuietLevel) return true;              // didn't last
        if (Vector2.Distance(spot, P) < 1)
        {
            EndEdgeStay(MaxShortStays - 1);
            Settle(layout.ToList());
            return true;
        }
        if (!RoamToPlain(spot, busyness)) return true;
        System.Diagnostics.Debug.WriteLine("roam: a plain spot lasted, leaving the edge");
        EndEdgeStay(MaxShortStays - 1);                 // on trial: if it doesn't last after all, straight back
        _settleRectsOnArrival = layout.ToList();
        PickTravel();
        return true;
    }

    private Vector2? NearestPlain(Func<Vector2, float, float> busyness, float pad)
    {
        int home = Field!.AreaFor(P);
        foreach (var c in Enumerable.Range(0, Field.Areas.Count)
                     .SelectMany(k => RoamGrid(Field.Areas[k], _sizeTarget).Select(c => (c, away: k == home ? 0 : 1)))
                     .OrderBy(k => k.away).ThenBy(k => Vector2.DistanceSquared(k.c, P)).Select(k => k.c))
            if (busyness(c, pad) <= QuietLevel) return c;
        return null;
    }

    /// <summary>Off to the edge spot it had, or else the least cluttered one along this monitor's edge.</summary>
    private void GoToEdge(Func<Vector2, float, float> clutter)
    {
        if (_edgeSpot is not { } spot)
        {
            float m = Radius * _sizeTarget + 6, pad = Radius * _sizeTarget + 4;
            var a = Field!.Areas[Field.AreaFor(P)];
            float l = (float)a.Left + m, r = (float)a.Right - m, t = (float)a.Top + m, b = (float)a.Bottom - m;
            var rated = RoamGrid(a, _sizeTarget).Where(c => c.X <= l || c.X >= r || c.Y <= t || c.Y >= b)
                .Select(c => (c, much: clutter(c, pad))).ToList();
            if (rated.Any(k => float.IsNaN(k.much))) return;    // no earlier capture yet: next check
            if (rated.Count == 0) { _edgePlaced = true; return; }
            float best = rated.Min(k => k.much);
            spot = rated.Where(k => k.much <= best + EdgeNearEnough).MinBy(k => Vector2.DistanceSquared(k.c, P)).c;
            System.Diagnostics.Debug.WriteLine($"roam: no lasting plain spot, to the edge (clutter {best:F2})");
        }
        if (Vector2.Distance(spot, P) < 1 || !SetRoamTarget(spot)) { _edgePlaced = true; return; }
        _edgeBound = true;
        PickTravel();
    }

    /// <summary>Candidate centres over a monitor, kept clear of its edges by a toy of size <paramref name="size"/>.</summary>
    private IEnumerable<Vector2> RoamGrid(Rect a, float size)
    {
        float m = Radius * size + 6;
        float l = (float)a.Left + m, r = (float)a.Right - m, t = (float)a.Top + m, b = (float)a.Bottom - m;
        if (l >= r || t >= b) yield break;
        for (float y = t; ; y = MathF.Min(y + RoamStep, b))
        {
            for (float x = l; ; x = MathF.Min(x + RoamStep, r))
            {
                yield return new Vector2(x, y);
                if (x >= r) break;
            }
            if (y >= b) break;
        }
    }
}
