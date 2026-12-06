using System.Numerics;

namespace DeskShardling;

/// <summary>
/// Coming and going by shrinking, the other way to the shards flying in and bursting apart: on the way
/// in it pops up from nothing past full size and settles, unwinding a turn; on the way out it swells a
/// touch, then shrinks away to nothing, twirling. The same moves as the vanishing trip, on their own.
/// </summary>
public sealed partial class ToyScene
{
    private enum Pop { None, In, Out }
    private Pop _pop;
    private double _popT;
    private const double PopInDelay = 0.15;             // seconds of nothing before it pops up

    /// <summary>Gone by shrinking away on exit: nothing left to see.</summary>
    private bool PoppedOut => _pop == Pop.Out && _popT >= VanishOut;

    /// <summary>Entrance by popping up whole where it is, instead of the shards flying in.</summary>
    private void PopIn()
    {
        Interrupt();
        ClearIdleOffsets();
        Vel = Vector2.Zero;
        W = Vector3.Zero;
        _hueIndex = _rng.Next(Tints.Length);
        _level = 0;                                     // fills up once there, as after assembling
        _vanishing = false;
        _shardFade = 1;
        _drops.Clear();
        SetState(ToyState.Intact);
        _shrink = VanishMin;
        _pop = Pop.In;
        _popT = 0;
    }

    /// <summary>Exit by shrinking away where it is, instead of bursting apart.</summary>
    private void PopOut()
    {
        Interrupt();
        ClearIdleOffsets();
        Vel = Vector2.Zero;
        W = Vector3.Zero;
        _pop = Pop.Out;
        _popT = 0;
    }

    /// <summary>Every step, after the idle act: the pop owns the size and the twirl while it runs.</summary>
    private void UpdatePop(float dt)
    {
        if (_pop == Pop.None) return;
        if (State != ToyState.Intact) { EndPop(); return; }     // broken meanwhile: the break takes over
        _popT += dt;
        var up = -Down;
        if (_pop == Pop.Out)
        {
            float p = (float)Math.Min(1, _popT / VanishOut);
            _shrink = MathF.Max(VanishMin, (1 - p) * (1 - p) * (1 + 3 * p));
            _idleRot = Quaternion.CreateFromAxisAngle(up, MathF.Tau * p * p);
            return;                                     // stays gone: the window closes
        }
        double t = _popT - PopInDelay;
        if (t < 0) { _shrink = VanishMin; return; }
        if (t < VanishIn)
        {
            float p = (float)(t / VanishIn), q = p - 1;
            const float c = 1.70158f;
            _shrink = MathF.Max(VanishMin, 1 + (c + 1) * q * q * q + c * q * q);
            _idleRot = Quaternion.CreateFromAxisAngle(up, MathF.Tau * (1 - q * q));
            return;
        }
        EndPop();
        _flash = 0.6;                                   // the same little glow as when whole again
    }

    private void EndPop()
    {
        _pop = Pop.None;
        _shrink = 1;
        _idleRot = Quaternion.Identity;
    }
}
