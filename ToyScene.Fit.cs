using System.Numerics;

namespace DeskShardling;

/// <summary>
/// Sizing itself to the room there is (<see cref="FitSize"/>): on a trip to a plain spot it takes the largest of a
/// few sizes around the user's that is still plain there, and squeezes into a small gap when nothing
/// bigger is left. It grows only by moving; where it stands it only shrinks, when something turns up beside it.
/// </summary>
public sealed partial class ToyScene
{
    // Factors on the user's size, largest first; far enough apart that a change is worth seeing.
    private static readonly float[] Fits = { 1.3f, 1.15f, 1f, 0.85f, 0.7f };

    private float _userSize = 1;                        // what the user set; the sizes it picks are around this
    private float? _sizeOnArrival;                      // grows only once there: on the way it might not fit past the walls
    private bool _fitSize;

    /// <summary>The size the user set, whatever size it has given itself.</summary>
    public float UserSize => _userSize;

    /// <summary>Let it pick its own size by the room around it; off, it goes back to the user's size.</summary>
    public bool FitSize
    {
        get => _fitSize;
        set
        {
            if (_fitSize == value) return;
            _fitSize = value;
            _sizeOnArrival = null;
            if (value) _wanderAt = _time;               // move soon, so the switch shows what it does
            else _sizeTarget = _userSize;
        }
    }

    /// <summary>
    /// The user's size changed by a factor (the wheel). A size it gave itself goes along by the same factor, so a notch
    /// up always looks bigger, but it is not taken for the user's.
    /// </summary>
    public void ScaleSize(float factor)
    {
        float shown = _sizeTarget;
        SetSize(_userSize * factor);
        if (_fitSize) _sizeTarget = Math.Clamp(shown * factor, FitSizes.Last(), FitSizes.First());
    }

    private IEnumerable<float> FitSizes => Fits.Select(f => Math.Clamp(_userSize * f, MinSize, MaxSize)).Distinct();

    /// <summary>The size to look for plain spots at, when any will do for a wander.</summary>
    private float SearchSize => _fitSize ? _userSize : _sizeTarget;

    /// <summary>The sizes to look for a plain spot at in turn, when it has to leave a busy one.</summary>
    private IEnumerable<float> SearchSizes => _fitSize ? new[] { _userSize, FitSizes.Last() }.Distinct() : new[] { _sizeTarget };

    /// <summary>
    /// Off to the plain spot <paramref name="c"/>, at the largest size that is plain there (moved in from the
    /// screen edges as far as that size needs). False if it can't be reached.
    /// </summary>
    private bool RoamToPlain(Vector2 c, Func<Vector2, float, float> busyness, float speed = RoamSpeed)
    {
        if (!_fitSize) return SetRoamTarget(c, speed);
        var a = Field!.Areas[Field.AreaFor(c)];
        foreach (float size in FitSizes)
        {
            float r = Radius * size, m = r + 6;
            if (a.Width < 2 * m || a.Height < 2 * m) continue;
            var at = new Vector2(Math.Clamp(c.X, (float)a.Left + m, (float)a.Right - m),
                                 Math.Clamp(c.Y, (float)a.Top + m, (float)a.Bottom - m));
            if (!(busyness(at, r + 4) <= QuietLevel)) continue;
            if (!SetRoamTarget(at, speed)) return false;
            if (size < _sizeTarget) _sizeTarget = size;
            else if (size > _sizeTarget) _sizeOnArrival = size;
            System.Diagnostics.Debug.WriteLine($"roam: size {size:F2} fits there");
            return true;
        }
        return false;
    }

    /// <summary>Something turned up beside it: shrink where it stands, if a smaller size is still plain here.</summary>
    private bool ShrinkToFit(Func<Vector2, float, float> busyness)
    {
        if (!_fitSize) return false;
        foreach (float size in FitSizes)
        {
            if (size >= _sizeTarget || !(busyness(P, Radius * size + 4) <= QuietLevel)) continue;
            _sizeTarget = size;
            return true;
        }
        return false;
    }
}
