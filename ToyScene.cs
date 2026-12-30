using System.Numerics;

namespace DeskShardling;

/// <summary>One triangular piece of the shape. Vertices are in body space.</summary>
public sealed class Shard
{
    public required Vector3[] V;      // body-space vertices (3)
    public required bool[] Edge;      // Edge[i]: V[i]->V[i+1] is a real outline edge (not a face diagonal)
    public required Vector3 N;        // body-space outward normal
    public Vector3 C;                 // body-space centroid

    // Absolute state (screen x/y in DIPs, z toward viewer), used while broken apart.
    public Vector3 Pos;
    public Quaternion Rot = Quaternion.Identity;
    public Vector3 Vel;
    public Vector3 Spin;

    // Place in a rearranged shape (see ToyScene.Morph): centroid in shape space at size 1, and the
    // turn taking the piece's body-space corners into that shape.
    public Vector3 FormPos;
    public Quaternion FormRot = Quaternion.Identity;

    // Pose captured when reforming starts; blended toward the body's live pose.
    public Vector3 FromPos;
    public Quaternion FromRot = Quaternion.Identity;
    public float Delay;               // seconds this shard waits before starting its blend
}

public enum ToyState { Intact, Shattered, Reforming }

/// <summary>
/// Pure-geometry toy: a translucent cube built from triangles, rotated in 3D,
/// orthographically projected, and drawn as vector polygons. No bitmaps.
/// </summary>
public sealed partial class ToyScene
{
    public const float Edge = 22f;
    private const float Radius = Edge * 0.87f;          // bounding radius for wall collisions
    private const float ShatterSpeed = 2600f;
    private const double BrokenTime = 1.1;              // seconds before reforming starts

    // Accident: now and then a die (clicked away, or tossed as an idle trick) breaks as it lands. The pieces fall under
    // the die's own gravity (Down, the tilted desk) onto the desk plane it landed on, bounce a little
    // and slide to a stop; the water spills onto the same desk. They lie there a while, then reform
    // (from an idle toss, only once found: see _keepBroken).
    private const double DieBreakChance = 1.0 / 16;
    private const float DeskGravity = 900f;             // DIPs/s^2 along Down
    private const float DeskBounce = 0.3f;              // share of the speed into the desk kept as bounce
    private const double DeskBrokenTime = 2.4;          // seconds lying in pieces before reforming
    private bool _dieBreak;                             // this toss breaks on landing
    private bool _onDesk;                               // the pieces are on the desk (gravity, a floor)
    // Broken by a die it tossed itself (nobody watching), the pieces stay on the desk until the user
    // finds them: the cursor coming near makes them start and pull together; a click or a summon also
    // brings it back, and after a while unfound it reforms anyway. Once still they stop being redrawn.
    private const float FoundRange = 60f;               // DIPs from the nearest piece that counts as found
    private const double FoundStart = 0.35;             // seconds the pieces jump before pulling together
    private const double KeepBrokenMax = 600;           // seconds unfound before it pulls itself together anyway
    private bool _idleToss;                             // this die was tossed as an idle trick
    private bool _keepBroken;                           // lying in pieces until found
    private bool _piecesStill;                          // ...and settled: nothing moves, nothing to draw
    private double _foundAt = -1;                       // state time the pieces were found, -1 if not yet
    private Vector3 _deskPoint;                         // a point on the desk plane (normal Down)
    private float? _dropFloor;                          // screen y the spilled drops stop at

    // Sometimes, instead of reforming on the spot, the pieces fade away and the toy turns up again
    // somewhere else a few seconds later.
    private const float VanishChance = 0.4f;
    private const double FadeStart = 1.0, FadeTime = 1.0;   // after shattering: rest, then fade
    private double _fadeStart = FadeStart;                  // shorter when leaving for good
    private bool _leaving;                              // exiting: break, fade away, never come back
    private const double GoneMin = 3, GoneMax = 12;         // seconds unseen before turning up again
    private bool _vanishing;                            // this break ends in a fade and a reappearance
    private double _reappearAt;                         // state time of the reappearance
    private float _shardFade = 1;                       // shard opacity while fading away (and back)
    private float _fadeInTime = 0.3f;                   // seconds to become fully visible while reforming
    private const double ReformTime = 0.45;             // seconds for shards to snap back together
    private const double IntroTime = 0.9;               // per-shard flight time of the entrance
    private const double IntroStagger = 0.35;           // max random start delay per shard on entrance

    private static readonly Vector3 Light = Vector3.Normalize(new(-0.45f, -0.65f, 0.6f));
    private static readonly Vector3 HalfVec = Vector3.Normalize(Light + Vector3.UnitZ);

    private Random _rng = new();
    private readonly Shard[] _shards;

    /// <summary>
    /// Where the toy may move; null until the window knows its monitors. Set to every monitor; with
    /// <see cref="StayOnScreen"/> it reads as just the one the toy is on, except while the user moves it.
    /// </summary>
    public Playfield? Field
    {
        get => StayOnScreen && !_userMove && _homeField != null ? _homeField : _field;
        set { _field = value; _homeField = null; }
    }
    private Playfield? _field, _homeField;

    /// <summary>Keep to the monitor it is on; only dragging or summoning it takes it to another (a throw stays on the monitor it was let go on).</summary>
    public bool StayOnScreen
    {
        get => _stayOnScreen;
        set
        {
            if (value && !_stayOnScreen) StayHere();
            _stayOnScreen = value;
        }
    }
    private bool _stayOnScreen;
    private bool _userMove;           // being dragged, or summoned and not yet at rest: may cross monitors
    private bool _wasDragging;
    public Vector2 P;                 // body center on screen
    public Vector2 Vel;
    public Quaternion Q = RestQ;                        // starts in the resting pose, eye face toward the viewer
    public Vector3 W;                 // angular velocity (rad/s)
    public bool Dragging;
    public ToyState State { get; private set; } = ToyState.Intact;

    private double _stateTime;
    private double _reformDur = ReformTime, _reformStagger;
    private double _flash;
    private int _hueIndex;

    private static readonly Rgb[] Tints =
    {
        new(150, 220, 255),
        new(160, 255, 200),
        new(255, 175, 225),
        new(255, 225, 150),
        new(200, 175, 255),
    };

    // Idle behaviour: occasional small acts.
    // They are display-only offsets layered on top of the physics pose (P, Q).
    private enum IdleAct { None, Spin, Hop, Shiver, Glint, Stretch, Recolour, Shrink, LookAround, Slosh, Jiggle, Doze, Roll, Bubbles, Morph, Blend, Toss }

    /// <summary>The acts picked at random when idle, weighted by the hour (Stretch also follows waking up).</summary>
    private static readonly IdleAct[] RandomActs =
    {
        IdleAct.Spin, IdleAct.Hop, IdleAct.Shiver, IdleAct.Glint, IdleAct.Recolour, IdleAct.Shrink,
        IdleAct.LookAround, IdleAct.Slosh, IdleAct.Jiggle, IdleAct.Doze, IdleAct.Roll, IdleAct.Bubbles,
        IdleAct.Stretch, IdleAct.Morph, IdleAct.Blend, IdleAct.Toss,
    };

    // How lively the hour is: 1 mid-afternoon, 0 in the small hours, smooth in between. It only leans
    // the odds and the vigour of acts; a timetable would soon read as a script.
    private static float DayEnergy()
    {
        var now = DateTime.Now;
        double h = now.Hour + now.Minute / 60.0;
        return (float)(0.5 + 0.5 * Math.Cos(2 * Math.PI * (h - 15) / 24));
    }
    private float _energy = DayEnergy();

    /// <summary>Lively acts a little likelier in the afternoon, quiet ones late at night; tossing only once bored; the rest as is.</summary>
    private static float ActWeight(IdleAct a, float energy, float boredom) => a switch
    {
        IdleAct.Hop or IdleAct.Spin or IdleAct.Roll or IdleAct.Jiggle or IdleAct.Shiver => 0.7f + 0.6f * energy,
        IdleAct.Doze or IdleAct.Shrink or IdleAct.Stretch or IdleAct.LookAround => 1.3f - 0.6f * energy,
        IdleAct.Toss => 1.2f * MathF.Max(0, boredom - 0.5f), // a bid for attention: none until half bored (a few minutes alone), up to 0.6
        _ => 1,
    };

    /// <summary>A weighted pick of an idle act, or null for the die (weighted as a plain act).</summary>
    private IdleAct? PickIdleAct(bool allowDie)
    {
#if DEBUG
        // Debug aid: DS_ACT=<act name> makes every random pick that act.
        if (Enum.TryParse(Environment.GetEnvironmentVariable("DS_ACT"), out IdleAct forced)) return forced;
#endif
        _energy = DayEnergy();
        float total = allowDie ? 1 : 0;
        foreach (var a in RandomActs) total += ActWeight(a, _energy, _boredom);
        float r = (float)_rng.NextDouble() * total;
        foreach (var a in RandomActs)
            if ((r -= ActWeight(a, _energy, _boredom)) < 0) return a;
        return allowDie ? null : RandomActs[0];
    }
    private const float LookRange = 180f;               // cursor distance (DIPs) that draws attention

    public Vector2? Cursor;           // cursor position in scene DIPs, null if unknown

    private IdleAct _act;
    private double _actTime, _actDur;
    private double _idleWait = 12;
    private Vector3 _spinAxis;
    private float _hopHeight;

    /// <summary>The highest it hops, DIPs, with nothing in the way above.</summary>
    public float MaxHopHeight => Edge * 1.3f * _size;
    private Vector2 _idleOff;
    private Quaternion _idleRot = Quaternion.Identity;
    private float _glint, _glintX;

    // Each act draws its own variety when it starts: a variant (a different shape of the act, 0 the
    // plain one) and a strength and a rate around the plain values, so no two look quite alike.
    private int _variant;
    private float _amp = 1, _rate = 1;
    private int _actStep;                               // act-specific progress counter (hops landed, looks taken...)

    // Spin: one or two turns, or (variant 1) a half turn and back.
    private float _spinTurns = 1;

    // Hop variants: 1 two hops, the second lower; 2 a turn in the air.
    private const int HopDouble = 1, HopTwirl = 2;

    // Recolour trick: a few hops, the water taking a new colour at each, then a shake back to its own.
    private const double RecolourHop = 0.6, RecolourHold = 0.45, RecolourShake = 0.6;
    private Rgb[] _recolours = Array.Empty<Rgb>();
    private int _recolourLanded;                        // hops landed so far

    // Blend: the water slowly takes on the screen's main colour round the toy, as if to hide; holds
    // it, then slowly goes back. The cursor coming onto it ends the act at once: spotted.
    private const double BlendIn = 3, BlendOut = 2;
    private Rgb _blendTo;
    private double _blendHold;
    private float _blendAmt;                            // how far hidden: edges dashed, rim faded (lingers like the tint)

    /// <summary>
    /// The screen's main colour in a ring round a point (DIPs) of the given radius, or null when there
    /// is none to match (a busy background); set by the window.
    /// </summary>
    public Func<Vector2, float, Rgb?>? SampleBackdrop { get; set; }
    private Rgb _tintWater;                             // the colour shown over WaterColor...
    private float _tintAmt;                             // ...and how much (fades out if interrupted)

    // Shrink trick: shrink to the smallest size, stay small a while, then pop back; or (variant 1)
    // puff up big for a moment instead. A display-only factor on top of the user's size, applied
    // through Deform().
    private const double ShrinkIn = 0.6, ShrinkOut = 0.45;
    private const int ShrinkPuff = 1;
    private double _shrinkHold;
    private float _shrinkTo = 1;                        // factor to hold at
    private float _shrink = 1;                          // current factor (eases back to 1 if interrupted)

    // Look around: glance off to one side, then the other (through the usual glance heading);
    // variant 1 ends on the cursor, eyes wide, as if just noticing it.
    private const int LookFindCursor = 1;
    private double _lookStep;
    private int _lookCount;
    private float _lookSide;

    // Slosh: rock from side to side, driving the liquid surface at its own swing rate.
    private const float SloshRate = 10f;                // rad/s, the surface spring's natural rate
    private Vector2 _sloshPush;                         // extra force on the surface tilt while rocking

    // Stir: while Claude is at work (a main turn, background agents or commands), the liquid swirls like a
    // blender's, the cube itself still: a push that turns round at the surface's swing rate tips the surface toward
    // each side in turn, steadily until the work is done.
    private const float StirPush = 9f;                  // force on the surface tilt
    private const double StirRampUp = 1.0;              // seconds to get going
    private Vector2 _stirPush;
    private double _stirTime;                           // seconds into the current swirl
    private float _stirDir = 1;                         // which way round it turns

    /// <summary>Claude is at work (a main turn, agents, background commands), in view or not: swirl the liquid.</summary>
    public bool Stirring { get; set; }

    // Hooks for the offline scene tests (SceneTests: --stir-test, --bounce-test, --crack-test, --eyes-test).
    internal bool HideEyes { get; set; }
    internal bool NoAutoActs { get; set; }
    internal Vector2 ShownCentre => DisplayP;
    internal Vector2 Tilt => _tilt;
    internal bool Acting => _act != IdleAct.None || State != ToyState.Intact;
    internal void Reseed(int seed) => _rng = new Random(seed);
    internal void TestAct(string name) => StartAct(Enum.Parse<IdleAct>(name));
    internal void TestWanderNow() => _wanderAt = 0;
    internal void TestBoredom(float b) => _boredom = b;
    internal bool TestRoaming => _roamTarget != null;
    internal bool TestEdgeStay => _edgeStay;
    internal static string[] ActNames => RandomActs.Select(a => a.ToString()).ToArray();
    internal void TestLook(string name, float seconds) { _skew = 0; Express(Enum.Parse<Look>(name), seconds); }
    internal string CrackLookState => _crackLook < 0 ? "-" : _crackHidden ? "hidden" : "seen";
    internal static string[] LookNames => Enum.GetNames<Look>();

    // Doze: nod off where it stands, then jerk awake; or (variant 1) come round slowly and shake it off.
    private const int DozeGentle = 1;
    private const double DozeSnap = 0.15, DozeAfterSnap = 0.25;     // jerk awake, then settle
    private const double DozeLift = 0.8, DozeShake = 0.45;          // gentle: lift the head, then shake
    private double _dozeDroop;                          // seconds spent drooping
    private double _dozeHold;                           // then seconds fast asleep, quite still
    private int _dozeNods;                              // little sags on the way down
    private bool _dozeWoke;
    private float _drowsy;                              // 0 eyes open .. 1 shut

    // Roll: tip over its bottom edge onto the next face, one cube's width to the side.
    // Variant 1 rolls back again ("never mind"); variant 2 tips part way and falls back.
    private const int RollBack = 1, RollFail = 2;
    private Vector3 _rollAlong, _rollAxis;
    private float _rollPeak;                            // how far a failed roll gets, rad
    private double _rollHold;                           // seconds lying on the new face before looking round
    private bool _rollLanded;

    // Bubbles: a few rise from the liquid surface and float up out of the top, popping before
    // they leave the drawn area (so they never need the full-screen view drops do).
    // Variant 1 lets out one big slow one among them.
    private const int BubblesBig = 1;
    private double _bubbleSpawn;                        // seconds over which they come out
    private int _bubbleTotal, _bigBubble;
    private sealed class Bubble
    {
        public Vector2 Pos;
        public float Rise, R, Age, Phase;
    }
    private readonly List<Bubble> _bubbles = new();
    private int _bubbleCount;

    // Paging fizz: while the machine keeps reading pages back from disk (hard faults), small bubbles
    // rise inside the liquid and pop at its surface, more of them the heavier the paging. Unlike the
    // idle Bubbles act they never leave the liquid, so the two don't read as the same thing.
    // Thresholds are the published rules of thumb for "\Memory\Pages Input/sec", not tuned per machine:
    // about 20/s is where guidance says to start watching, about 300/s is "investigate" even on a fast disk.
    private const float FizzStart = 20, FizzFull = 300;
    private const float FizzMinRate = 1.5f, FizzMaxRate = 14;   // bubbles per second, just past start / at full
    private const int FizzMax = 30;                             // cap on bubbles alive at once
    private sealed class FizzBubble
    {
        public Vector3 Rel;                             // offset from the cube centre
        public float Left, Rise, R, Age, Phase;         // Left: distance still to rise before the surface
    }
    private readonly List<FizzBubble> _fizzBubbles = new();
    private float _fizz;                                // strength, 0..1
    private float _fizzDue;                             // fractional bubbles owed to the spawn rate

    /// <summary>Holding still mid-act (shrunk, or fast asleep in a doze): nothing changes, so nothing needs redrawing.</summary>
    /// <summary>Blend's hold: fully hidden and nothing changing, so no redraws needed.</summary>
    private bool Hidden => _act == IdleAct.Blend && _actTime >= BlendIn && _actTime < BlendIn + _blendHold;

    private bool HoldingStill => _act == IdleAct.Shrink && _actTime >= ShrinkIn && _actTime < ShrinkIn + _shrinkHold ||
        _act == IdleAct.Doze && _actTime >= _dozeDroop && _actTime < _dozeDroop + _dozeHold;

    // Roaming: once at rest, drift to a plain (single-colour, unchanging) spot, edges first.
    private const double RoamDelay = 3;                 // seconds at rest before looking for a spot
    private const float RoamSpeed = 55f;                // DIPs per second
    private const float RoamStep = 40f;                 // spacing of the candidate grid
    private const double RecheckInterval = 30;          // seconds before re-judging a settled spot
    private const double WanderMin = 120, WanderMax = 300;      // seconds settled before drifting to another spot
    private const float WanderNear = 120, WanderFar = 600;      // DIPs: how far such a drift goes
    // Share of wanders that go to another monitor (never with StayOnScreen: the field is then just one).
    private const double CrossWanderChance = 0.2;
    private const double CrossToCursorShare = 0.8;      // of those, with the cursor on another monitor: go to that one
    private const double CrossToCursorBored = 0.3;      // added to the chance at full boredom when the cursor is elsewhere
    private const int HuskVisitFrom = MaxHusks - 2;     // husks lying about from which a wander always goes to break one, the oldest
    private double _wanderAt = double.PositiveInfinity;
    private const float QuietLevel = 0.02f;             // max busyness for a spot to count as empty
    private Vector2? _roamTarget;                        // final destination
    private readonly Queue<Vector2> _roamPath = new();  // waypoints up to and including the destination
    private float _roamSpeed = RoamSpeed;

    // How a trip it sets off on by itself gets there: glide, tumble, hop or vanish, picked at random
    // (weighted by the trip's length) among the ones it can do from where it is; visits too.
    // Summons and click-away trips always glide.
    private enum Travel { Glide, Tumble, Hop, Vanish }

    // Vanishing: swell a touch, then shrink away to nothing while twirling about the vertical; a moment
    // later pop up at the destination (straight there, whatever lies between), overshooting a little.
    private const double VanishOut = 0.4, VanishGone = 0.3, VanishIn = 0.45;    // seconds
    private const float VanishMin = 0.01f;              // shrink factor while gone (drawn, but too small to see)
    private double _vanishT;
    private Travel _travel;

    // Tumbling: edge over edge, face after face. First it turns a side square to the next waypoint, so it
    // rolls straight there (left as it stood it would zigzag between two sides, quickest straight up or
    // down); the last bit (under half a roll) glides. A long run gathers pace: each roll is shorter than the
    // one before down to TumbleFastest, and the last few slow down again the same way.
    private const double TumbleFirst = 0.55, TumbleStep = 0.42;     // seconds: the first roll (from rest), the next at its slowest
    private const double TumbleFastest = 0.22;          // seconds per roll at full pace
    private const float TumbleGain = 0.87f;             // each roll's time against the one before, gathering pace
    private const int TumbleRamp = 5;                   // rolls to get from TumbleStep to TumbleFastest
    private const float AimTime = 0.18f, AimTimePerRad = 0.35f;     // seconds turning a side to the way it goes (45 degrees at most)
    private const float TumbleThud = 1.2f;              // squash kick at each landing
    private bool _tumbleFirst;                          // the next roll starts from rest
    private Vector2? _aimedAt;                          // the waypoint a side was last turned to
    private float _aimAngle, _aimT, _aimDur;            // that turn: rad about the vertical, seconds into it, its length
    private int _tumbles;                               // rolls done in a row toward this waypoint
    private float _tumblePace;                          // the current roll's pace: 0 at TumbleStep .. 1 at TumbleFastest

    // Hopping: straight at the next waypoint in hops of about two cubes. Each hop crouches and springs,
    // leans into the hop on the way up and stretches with its speed; the landing's squash flows into
    // the next crouch. Heights vary a little. The last hop stretches to land right on the waypoint.
    private const float HopLength = 2.2f, HopRise = 0.8f;           // in cube edges
    private const double HopTime = 0.45;                            // seconds in the air (a full hop)
    private const double HopCrouchFirst = 0.22, HopCrouch = 0.13;   // seconds crouching: from rest, between hops
    private const float HopThud = 2f;                               // squash kick at landing
    private Vector2 _hopFrom, _hopTo;
    private Vector3 _hopAxis;                           // leaning about this tips the top forward
    private float _hopArc;                              // this hop's height, DIPs
    private bool _hopFirst;                             // the next hop starts from rest
    private double _hopT = -1, _hopDur;                 // seconds into this hop, crouch included (< 0: none yet)
    private double _tumbleT = -1, _tumbleDur;           // seconds into the current roll (< 0: between rolls)

    // Visits: now and then, drift over to rest beside a still cursor, greet it, then wander off to a
    // new spot (the usual wander, see PlanRoam).
    private enum VisitPhase { None, Going, Staying }
    private const float VisitSpeed = 140f;              // DIPs per second
    private const float VisitGap = 90f;                 // how far from the cursor to stop
    private const float VisitMinDistance = 200f;        // closer than this, there's nothing to visit
    private const double VisitStayTime = 3;
    private VisitPhase _visit;
    private double _visitWait = 240;
    private double _visitStay;
    private Vector2 _visitCursor;
    private bool _leftVisit;                            // just left a visit: the next roam check wanders off, cursor near or not
    private double _leftVisitAt;
    // Past this the leaving is stale (held off while hushed or asleep): a cursor near it keeps it put again.
    // A few roam checks fit well inside.
    private const double LeftVisitKeep = 15;
    private double _calmTime;
    private Vector2 _settledAt = new(float.NaN);
    private List<Rect>? _settledRects;
    private double _settledTime, _time;
    private List<Rect>? _settleRectsOnArrival;

    // Load glow: a soft amber halo (pale yellow vanished on white backgrounds) whose strength follows how busy the machine is (CPU or GPU).
    private const float GlowRadius = Radius * 1.6f;
    private static readonly Rgb GlowColor = new(255, 140, 20);
    private const float GlowAlpha = 150 / 255f;          // center opacity at full strength
    private float _glow, _glowTarget;                   // current / target strength, 0..1

    // Memory liquid: the cube is filled to the memory load. The surface stays level under
    // gravity (screen down) and sloshes when the cube is pushed, dragged or spun.
    private const float ViewTilt = 0.3f;                // tip the surface toward the viewer so it reads as a surface, not a line
    private const float SloshStiffness = 100f;          // (rad/s)^2, about 1.6 Hz
    private const float SloshDamping = 3f;
    private const float SloshKick = 0.003f;             // tilt rate per DIP/s of velocity change
    private const float SloshDrag = 6f;                 // tilt force per rad/s of spin
    internal const float MaxTilt = 0.9f;
    public static readonly Rgb DefaultWater = new(60, 150, 255);
    /// <summary>The liquid's colour (and its drops'): the default blue, the Windows accent or the user's pick.</summary>
    public Rgb WaterColor { get; set; } = DefaultWater;
    /// <summary>Draw the liquid (and its drops) fully opaque instead of see-through.</summary>
    public bool OpaqueWater { get; set; }

    /// <summary>
    /// When set (random water), the recolour trick keeps its last colour instead of shaking back:
    /// it becomes <see cref="WaterColor"/> and is handed to this to be saved.
    /// </summary>
    public Action<Rgb>? KeepRecolour { get; set; }

    private bool _spilled;                              // the water was poured out; it refills once whole again
    private Rgb _dropWater = DefaultWater;              // colour of the drops in flight: the water they left

    /// <summary>Random water, poured out and about to refill: a new colour, saved like a kept recolour.</summary>
    private void NewRandomWater()
    {
        if (KeepRecolour == null) return;
        WaterColor = RandomWaterAfter(WaterColor);
        KeepRecolour(WaterColor);
    }

    /// <summary>
    /// A bright, fairly saturated colour a fair way round the hue circle from <paramref name="from"/>,
    /// so the change shows: the recolour trick's colours and random water's refills.
    /// </summary>
    private Rgb RandomWaterAfter(Rgb from) => FromHsv(Hue(from) + Rand(70, 290), Rand(0.75f, 1), 1);

    /// <summary>Hue of <paramref name="c"/> in degrees (0 for greys).</summary>
    private static float Hue(Rgb c)
    {
        float r = c.R / 255f, g = c.G / 255f, b = c.B / 255f;
        float max = MathF.Max(r, MathF.Max(g, b)), d = max - MathF.Min(r, MathF.Min(g, b));
        if (d <= 0) return 0;
        float h = max == r ? (g - b) / d : max == g ? 2 + (b - r) / d : 4 + (r - g) / d;
        return (h * 60 + 360) % 360;
    }

    /// <summary>The colour the liquid shows now: its own, or a passing one from the recolour trick.</summary>
    private Rgb ShownWater => _tintAmt <= 0 ? WaterColor : Lerp(WaterColor, _tintWater, _tintAmt);

    private static Rgb Lerp(Rgb a, Rgb b, float k) => new(
        (byte)MathF.Round(a.R + (b.R - a.R) * k),
        (byte)MathF.Round(a.G + (b.G - a.G) * k),
        (byte)MathF.Round(a.B + (b.B - a.B) * k));

    /// <summary>A colour from hue (degrees), saturation and value (0..1).</summary>
    internal static Rgb FromHsv(float h, float s, float v)
    {
        h = ((h % 360) + 360) % 360 / 60;
        float c = v * s, x = c * (1 - MathF.Abs(h % 2 - 1)), m = v - c;
        var (r, g, b) = (int)h switch
        {
            0 => (c, x, 0f), 1 => (x, c, 0f), 2 => (0f, c, x),
            3 => (0f, x, c), 4 => (x, 0f, c), _ => (c, 0f, x),
        };
        return new((byte)MathF.Round((r + m) * 255), (byte)MathF.Round((g + m) * 255), (byte)MathF.Round((b + m) * 255));
    }
    private float _level, _levelTarget;                 // current / target fill fraction, 0..1
    private Vector2 _tilt, _tiltVel;                    // surface tilt: X toward +x, Y toward +z (viewer)
    private Vector2 _prevP, _prevV;
    private int _sloshFrames;                           // frames of motion history (acceleration needs two)

    // Droplets: the liquid bursts out as falling drops when the cube shatters.
    private const float DropGravity = 1800f;            // DIPs/s^2, screen down
    private const int MaxDrops = 24;                    // at a full cube
    internal sealed class Drop
    {
        public Vector2 Pos, Vel;
        public float R, Life, Age;
        public Vector2 Tail => Pos - Vel * 0.012f;      // drawn as a streak from here
    }
    private bool Dripping => _bursts.Any(b => b.Drops.Count > 0);

    private void ClearDrops()
    {
        foreach (var b in _bursts) b.Drops.Clear();
        _bursts.RemoveAll(b => b.Chips.Count == 0);
    }

    // Swipe (read from the polled cursor, no click needed): a fast swipe right past the cube spins it.
    private const float NudgeRange = Radius * 1.6f;    // the swipe must pass this close to the center
    private const float NudgeSpeed = 1500f;             // cursor DIPs/s; ordinary pointer travel stays below
    private const double NudgeCooldown = 0.35;
    private Vector2? _prevCursor;
    private double _nudgeCooldown, _sinceDrag;
    private const int SwipesBeforeMeh = 20;              // swipes since it last righted itself that only ever squint
    private int _swipes;                                // swipes since it last righted itself
    private bool _cursorInside;                         // cursor over the body last step (to catch it on entry)
    private const float RestDoubtAfter = 3f;            // seconds the cursor rests on it before a doubtful look
    private float _cursorRest;                          // seconds the cursor has rested on it, -1 once looked

    private const float CatchMinSpeed = 40f;            // DIPs/s: drifting enough to be caught
    private const float CatchMinSpin = 1f;              // rad/s
    private const float CatchMaxCursorSpeed = 600f;     // DIPs/s: faster is a swipe, not a catch
    // A flick carries the cursor on past the release, often ahead of the shape, where it stops and
    // gets run into: the throwing hand can't catch for a moment after letting go.
    private const double CatchAfterThrow = 0.5;         // seconds

    // Sleep: while the user is away it droops forward, dims and breathes slowly; input wakes it.
    private const float FallAsleepTime = 3f;            // seconds to doze off
    private const float WakeTime = 0.6f;
    private const float BreathPeriod = 4f;
    private const double BreathFrame = 1.0 / 12;        // redraw rate while asleep: the full-screen repaint is costly
    private bool _userAway, _sleepWanted;
    private float _sleep;                               // 0 awake .. 1 asleep
    private float _breathPhase;
    private double _breathTick;
    private bool _breathRedraw;
    private Vector2 _sleepOff;
    private Quaternion _sleepRot = Quaternion.Identity;

    // Boredom (0..1): builds while nobody plays with it, speeding up idle acts and visits.
    private const float BoredomRise = 1f / 600;         // per second: fully bored after 10 minutes alone
    private float _boredom = 0.3f;

    // Nod: each keystroke while the user types kicks a small damped nod.
    // Nearly critically damped (critical = 2*sqrt(120), about 22): one dip and back, no bounce,
    // so fast typing reads as nodding rather than shaking.
    private const float NodStiffness = 120f, NodDamping = 20f, NodKick = 3.2f, MaxNod = 0.3f;
    private float _nod, _nodVel;

    // Glance: lean toward a newly shown window for a moment.
    private const double GlanceTime = 1.8;
    private Vector2 _glanceAt;
    private double _glance;

    private static readonly (Vector3 N, Vector3[] Q)[] Faces = CubeFaces(Edge / 2);

    public ToyScene() => _shards = BuildCube(Edge / 2);

    /// <summary>
    /// Set the glow from machine load (0..1, the busier of CPU and GPU): invisible below ~30%, full past ~90%.
    /// The glow fades toward the new strength over about half a second.
    /// </summary>
    public void SetLoad(float load)
    {
        float s = Math.Clamp((load - 0.3f) / 0.6f, 0, 1);
        s = s * s * (3 - 2 * s);
        _glowTarget = MathF.Round(s * 20) / 20; // 5% steps, so small jitter doesn't cause a fade
    }

    private bool GlowFading => _glow != _glowTarget;

    /// <summary>
    /// Set the fizz from paging (pages read in from disk per second, already averaged over a few seconds):
    /// none up to <see cref="FizzStart"/>, full at <see cref="FizzFull"/>, on a log scale between, since the
    /// rate spans orders of magnitude.
    /// </summary>
    public void SetPagingRate(float pagesPerSec)
    {
        float s = pagesPerSec <= FizzStart ? 0 : MathF.Log(pagesPerSec / FizzStart) / MathF.Log(FizzFull / FizzStart);
        _fizz = MathF.Round(Math.Clamp(s, 0, 1) * 20) / 20;
    }

    /// <summary>Set the liquid level from memory load (0..1), in 1% steps. Ignored while updating.</summary>
    public void SetMemoryLoad(float load)
    {
        if (!_working) _levelTarget = MathF.Round(Math.Clamp(load, 0, 1) * 100) / 100;
    }

    // Updating: the liquid drains, then fills with the download's progress instead of memory load;
    // no tricks or trips meanwhile, and the eyes watch the level.
    private bool _working, _drained;
    private float _progress;

    public void BeginWork()
    {
        Interrupt();
        _working = true;
        _drained = false;
        _progress = 0;
    }

    public void SetProgress(float p) => _progress = Math.Clamp(p, 0, 1);

    /// <summary>The update didn't go through: back to showing memory load (from its next reading).</summary>
    public void EndWork() => _working = false;

    /// <summary>Drained and filled up again to the full download.</summary>
    public bool WorkFilled => _working && _drained && _progress >= 1 && _level >= 0.99f;

    /// <summary>Fill to <paramref name="level"/> at once, skipping the fade (for still renders).</summary>
    public void SetLevelNow(float level) => _level = _levelTarget = Math.Clamp(level, 0, 1);

    private bool LevelMoving => _level != _levelTarget;
    private bool Sloshing => _tilt != Vector2.Zero || _tiltVel != Vector2.Zero;

    /// <summary>Faded away after shattering, waiting to reappear: nothing to draw.</summary>
    private bool Gone => State == ToyState.Shattered && _shardFade <= 0 && !Dripping;

    /// <summary>Leaving and fully faded: the window can close.</summary>
    public bool Left => _leaving && (Gone || PoppedOut) && _bursts.Count == 0;

    public bool IsActive => !Gone && !_piecesStill && (
        !Calm || (_act != IdleAct.None && !HoldingStill && !Hidden) || _shrink != 1 && _act == IdleAct.None ||
        _roamTarget != null || _bubbles.Count > 0 || _fizzBubbles.Count > 0 || GlowFading || LevelMoving || Sloshing || _bursts.Count > 0 || Squashing || LiftMoving || Resizing ||
        SleepChanging || _breathRedraw || _nod != 0 || _nodVel != 0 || _beacon > 0 || EyesChanging || CracksFading) || _husksChanged ||
        _flyer != null ||                               // a thrown plane flies on whatever the shape does
        _bursts.Count > 0;                              // a husk's chips fly on even with the shape gone

    private bool SleepChanging => _sleep != (_sleepWanted ? 1 : 0);

    /// <summary>Where the whole shape is drawn (scene DIPs); while whole, everything stays within <see cref="ViewRadius"/> of it.</summary>
    public Vector2 ViewCenter => DisplayP;

    // Size: the user can scale the whole toy (mouse wheel over it), 0.5x to 2x. Everything that
    // depends on its size reads these instead of the base constants.
    public const float MinSize = 0.5f, MaxSize = 2f;
    private float _size = 1, _sizeTarget = 1;

    /// <summary>Current size factor (eases toward <see cref="SizeTarget"/>).</summary>
    public float Size => _size;
    public float SizeTarget => _sizeTarget;

    /// <summary>Set the user's size factor, clamped to 0.5x..2x; <paramref name="instant"/> skips the easing.</summary>
    public void SetSize(float size, bool instant = false)
    {
        _userSize = _sizeTarget = Math.Clamp(size, MinSize, MaxSize);
        _sizeOnArrival = null;
        if (instant) _size = _sizeTarget;
    }

    private bool Resizing => _size != _sizeTarget;

    /// <summary>Bounding radius for walls and clicks at the current size.</summary>
    public float BodyRadius => Radius * _size;

    /// <summary>Drawing extent around <see cref="ViewCenter"/> while whole: the CPU glow is the widest part.</summary>
    public float ViewRadius => GlowRadius * _size;

    /// <summary>The largest <see cref="ViewRadius"/> can get (surfaces are sized once for it).</summary>
    public const float MaxViewRadius = GlowRadius * MaxSize;

    /// <summary>Asleep or dozing off.</summary>
    public bool Dozing => _sleep > 0 || _sleepWanted;

    /// <summary>
    /// The user shook the cursor to find it: if it's already close, a hop and a flash to say "here";
    /// otherwise it flies over to rest beside the cursor (about a second and a half, however far), and
    /// says hello with a hop. If there is no way across (a gap between monitors) or it is in pieces,
    /// it reassembles beside the cursor instead.
    /// </summary>
    public void Summon(Vector2 cursor)
    {
        const float Near = 220;                         // DIPs: close enough to just wave
        Played();
        EndDie();                                       // called over: no longer a die
        _userMove = true;                               // the user's call, like a drag: may cross monitors
        _homeField = null;
        if (State == ToyState.Intact && Vector2.Distance(cursor, DisplayP) < Near)
        {
            Interrupt();
            _beacon = 0.7f;                             // a flash that doesn't count as being disturbed
            _wide = 1.5f;
            StartAct(IdleAct.Hop);
            return;
        }

        // Beside the cursor, on the side with more room, never on top of it.
        float side = 1;
        if (Field != null)
        {
            var a = Field.Areas[Field.AreaFor(cursor)];
            if (cursor.X > a.Left + a.Width / 2) side = -1;
        }
        var spot = cursor + new Vector2(side * VisitGap, 0);
        if (Field != null) spot = Field.Confine(spot, BodyRadius).p;

        if (State == ToyState.Intact)
        {
            Interrupt();
            // Settle it so the trip isn't cancelled as "disturbed" on the first frame.
            Vel = Vector2.Zero;
            W = Vector3.Zero;
            _flash = 0;
            float speed = Math.Clamp(Vector2.Distance(spot, P) / 1.5f, 600, 2500);
            if (SetRoamTarget(spot, speed))
            {
                _summoned = true;
                return;
            }
        }

        // Pieces still on screen: they fly over from where they are, rather than jumping to the spot.
        if (State != ToyState.Intact && _shardFade > 0 && !_leaving)
        {
            GatherAt(spot);
            return;
        }

        P = spot;
        Vel = Vector2.Zero;
        W = Vector3.Zero;
        ClearDrops();
        Intro();                                        // shards fly in from around the new spot
    }

    /// <summary>
    /// Reform at <paramref name="spot"/> from the pieces' current poses, each setting off with a small
    /// random delay; the flight takes longer the farther the pieces are. A fading break fades back in.
    /// </summary>
    private void GatherAt(Vector2 spot)
    {
        Interrupt();
        _vanishing = false;
        _onDesk = false;
        _fadeInTime = 0.3f;
        var center = Vector2.Zero;
        foreach (var s in _shards) center += new Vector2(s.Pos.X, s.Pos.Y);
        float dist = Vector2.Distance(center / _shards.Length, spot);
        double stagger = 0.2;
        foreach (var s in _shards)
        {
            s.FromPos = s.Pos;
            s.FromRot = s.Rot;
            s.Delay = Rand(0, (float)stagger);
        }
        _reformDur = Math.Clamp(dist / 1500, 0.5, 1.3);
        _reformStagger = stagger;
        P = spot;
        Vel = Vector2.Zero;
        W = Vector3.Zero;
        SetState(ToyState.Reforming);
    }

    private bool _summoned;                             // flying to the cursor after a shake
    private float _beacon;                              // greeting flash: drawn like _flash, but the toy stays calm

    // Squash and stretch: a display-only, area-preserving deformation along one axis in the screen
    // plane (squash > 0 flattens along the axis and widens across it; < 0 stretches). A damped spring
    // takes impacts (walls, clicks, swipes, landings); scripted acts (hop, wake-up stretch) add their
    // own vertical shape on top and hand it to the spring when they end, so nothing snaps.
    private const float SquashStiffness = 355f;         // (rad/s)^2, about 3 Hz
    private const float SquashDamping = 11f;            // a couple of visible wobbles
    private const float MaxSquash = 0.2f;
    private float _squash, _squashVel, _actSquash;
    private Vector2 _squashAxis = Vector2.UnitY;

    private bool Squashing => _squash != 0 || _squashVel != 0 || _actSquash != 0;

    /// <summary>Kick the squash spring along <paramref name="axis"/> (screen plane); positive flattens.</summary>
    private void Squash(Vector2 axis, float kick)
    {
        if (State != ToyState.Intact || axis.LengthSquared() < 1e-6f) return;
        _squashAxis = Vector2.Normalize(axis);
        _squashVel += kick;
        _ouch = 0.35f;                                  // squints at every knock
        _meh = false;
    }

    /// <summary>An impact at <paramref name="speed"/> (DIPs/s) along <paramref name="axis"/>: harder flattens more.</summary>
    private void Impact(Vector2 axis, float speed)
    {
        if (speed > 150) Squash(axis, MathF.Min(speed / 600f, 4f));
    }

    // Held and dragged, the body stretches along its motion: the spring's rest point moves to a stretch
    // that grows with drag speed, so starting, stopping and turning overshoot and wobble like jelly.
    private const float DragStretchPerSpeed = 0.12f / 2000f; // stretch per DIP/s of drag speed
    private const float MaxDragStretch = 0.12f;
    // Held, the body doesn't stick to the cursor: a springy leash pulls it after the grab point, so it
    // trails behind on the way and overshoots a little when the cursor stops.
    private const float LeashStiffness = 250f;          // (rad/s)^2, about 2.5 Hz
    private const float LeashDamping = 16f;             // one overshoot, then settled
    /// <summary>Where the dragging hand holds the body's centre; the body follows it on the leash.</summary>
    public Vector2 DragTarget;
    private Vector2 _dragVel;
    private bool _dragTracked;

    private void FollowDrag(float dt)
    {
        if (!_dragTracked) { _dragTracked = true; _dragVel = Vector2.Zero; }
        // Small steps keep the spring steady when frames are few and far between.
        int n = Math.Clamp((int)MathF.Ceiling(dt * 120), 1, 8);
        float h = dt / n;
        for (int i = 0; i < n; i++)
        {
            _dragVel += (LeashStiffness * (DragTarget - P) - LeashDamping * _dragVel) * h;
            P += _dragVel * h;
        }
    }

    /// <summary>The stretch the spring rests at this frame: 0 unless being dragged.</summary>
    private float DragStretch(float dt)
    {
        if (!Dragging || dt < 1e-4f) return 0;
        float speed = _dragVel.Length();
        if (speed > 100)
        {
            // Turn the axis toward the motion gradually (either end will do), so the shape never snaps.
            var dir = _dragVel / speed;
            if (Vector2.Dot(dir, _squashAxis) < 0) dir = -dir;
            var axis = Vector2.Lerp(_squashAxis, dir, 1 - MathF.Exp(-12f * dt));
            if (axis.LengthSquared() > 1e-6f) _squashAxis = Vector2.Normalize(axis);
        }
        return -MathF.Min(speed * DragStretchPerSpeed, MaxDragStretch);
    }

    private void UpdateSquash(float dt)
    {
        if (State != ToyState.Intact) { _squash = _squashVel = _actSquash = 0; return; }
        float rest = DragStretch(dt);
        if (_squash == 0 && _squashVel == 0 && rest == 0) return;
        _squashVel += (-SquashStiffness * (_squash - rest) - SquashDamping * _squashVel) * dt;
        _squash = Math.Clamp(_squash + _squashVel * dt, -MaxSquash, MaxSquash);
        if (MathF.Abs(_squash) < 1e-3f && MathF.Abs(_squashVel) < 1e-2f) _squash = _squashVel = 0;
    }

    /// <summary>Scale by (1 - s) along <paramref name="a"/> and 1 / (1 - s) across it: area stays the same.</summary>
    private static Matrix3x2 AxisScale(Vector2 a, float s)
    {
        float along = 1 - s, across = 1 / along, k = along - across;
        return new Matrix3x2(across + k * a.X * a.X, k * a.X * a.Y, k * a.X * a.Y, across + k * a.Y * a.Y, 0, 0);
    }

    /// <summary>The current deformation, about the shape's centre.</summary>
    private Matrix3x2 Deform()
    {
        var m = Matrix3x2.Identity;
        if (_squash != 0) m *= AxisScale(_squashAxis, _squash);
        if (_actSquash != 0) m *= AxisScale(Vector2.UnitY, _actSquash);
        if (_shrink != 1) m *= Matrix3x2.CreateScale(_shrink);
        if (LiftMoving) m *= LiftDeform();
        return m;
    }

    /// <summary>Hand a scripted vertical shape to the spring, so the act can end without a jump.</summary>
    private void FoldActSquash()
    {
        if (_actSquash == 0) return;
        _squashAxis = Vector2.UnitY;
        _squash = _actSquash;
        _squashVel = 0;
        _actSquash = 0;
    }

    /// <summary>
    /// Passing on what Claude is doing: at work, so idle tricks come only a third as often and the die
    /// (which may break) stays put. Wandering to empty spots goes on as usual.
    /// </summary>
    public bool Relaying { get; set; }
    private const double RelayingPace = 1.0 / 3;

    /// <summary>
    /// A bubble is up: no idle trick, wandering or visit starts until it is gone, so the bubble stays put
    /// to be read and clicked.
    /// </summary>
    public bool Talking { get; set; }

    /// <summary>
    /// Something waits on the user and only needs the shape to hold still to be said: a trip under way stops
    /// at its next step, an idle act with more than <see cref="NewsWait"/> to go is cut short, and nothing
    /// new starts. A summon, a dodge and a die's throw
    /// still finish: they are short, and the user's doing.
    /// </summary>
    public bool HasNews { get; set; }
    private const double NewsWait = 2;                  // seconds an idle act may still take before it is said

    /// <summary>
    /// Something full-screen is up (a borderless video or game) or presentation mode is on (Windows 11's
    /// Do Not Disturb doesn't show in the notification state, so it doesn't count):
    /// no new idle act, trip or visit starts on its own. One under way finishes; the user's doings still answer.
    /// </summary>
    public bool Hushed { get; set; }

    /// <summary>The trip can end here: between two rolls or hops, anywhere in a glide, not halfway vanished.</summary>
    private bool CanStopTrip => !_summoned && !_dodging && !_diceLanding && _travel switch
    {
        Travel.Vanish => false,
        Travel.Tumble => _tumbleT < 0,
        Travel.Hop => _hopT < 0,
        _ => true,
    };

    /// <summary>Whole and still: no trick or trip under way. Things said on its own wait for this.</summary>
    public bool AtRest => Calm && (_act == IdleAct.None || HoldingStill) && _roamTarget == null;

    /// <summary>Lying in pieces with something to say: pull back together where the pieces are.</summary>
    public void PullTogether()
    {
        if (State == ToyState.Shattered) BeginReform();
    }

    /// <summary>Look at <paramref name="at"/> for a while (something put up beside it).</summary>
    public void LookToward(Vector2 at, double seconds)
    {
        if (!Calm || Dozing) return;
        _glanceAt = at;
        _glance = seconds;
    }

    /// <summary>Gives a little as it hands something out toward <paramref name="to"/>, or takes it back from there: a nudge, not a knock, so no squint.</summary>
    public void Nudge(Vector2 to)
    {
        if (State != ToyState.Intact || Dragging || Squashing) return;
        var axis = to - P;
        _squashAxis = axis.LengthSquared() < 1 ? Vector2.UnitY : Vector2.Normalize(axis);
        _squashVel += 2.4f;
    }

    /// <summary>About to say something: a little hop, if it's free to (not while travelling or busy).</summary>
    public void Speak()
    {
        _wide = 1.2f;
        if (Calm && _act == IdleAct.None && _roamTarget == null && !Dozing) StartAct(IdleAct.Hop);
    }

    /// <summary>
    /// The shape is going somewhere or doing something (thrown, dragged, spinning, broken, splashing,
    /// roaming, visiting, an idle trick): draw every frame, since lower rates read as lag.
    /// Only in-place idle changes (leaning, nodding, fades, sloshing settling) are drawn at a lower rate.
    /// </summary>
    public bool FullRate =>
        State != ToyState.Intact || Dragging || _bursts.Count > 0 || _roamTarget != null || _flyer != null ||
        (_act != IdleAct.None && !HoldingStill && !Hidden) || _shrink != 1 && _act == IdleAct.None || _tintAmt > 0 && !Hidden || _bubbles.Count > 0 ||
        Vel.LengthSquared() > 4 || W.LengthSquared() > 0.25f || Squashing || LiftMoving || Resizing;

    /// <summary>True when the scene wants <see cref="PlanRoam"/> called with fresh window rects.</summary>
    public bool ReadyToRoam =>
        Calm && _calmTime > RoamDelay && _act == IdleAct.None && _roamTarget == null && _visit == VisitPhase.None && !Talking && !HasNews && !Hushed &&
        _sleep == 0 && !_sleepWanted && !_working;

    /// <summary>The user has been idle long enough that the toy may doze off; false wakes it.</summary>
    public void SetUserAway(bool away)
    {
        _userAway = away;
        if (!away) _sleepWanted = false;
    }

    /// <summary>A keystroke (input without cursor motion): nod along.</summary>
    public void KeyPressed()
    {
        if (State != ToyState.Intact || Dragging || _sleep > 0) return;
        _nodVel += NodKick;
    }

    /// <summary>A window was just shown, centered at <paramref name="at"/> (scene DIPs): glance at it.</summary>
    public void NoticeWindow(Vector2 at)
    {
        if (State != ToyState.Intact || Dragging || _sleep > 0 || _sleepWanted) return;
        _glanceAt = at;
        _glance = GlanceTime;
        _wide = MathF.Max(_wide, 0.8f);
    }

    /// <summary>The user played with it (click, drag, swipe): less bored.</summary>
    public void Played(float amount = 0.35f) => _boredom = MathF.Max(0, _boredom - amount);

    /// <summary>Whole, untouched and at rest (not popping in or out).</summary>
    /// <summary>
    /// Follow the user's moves for <see cref="StayOnScreen"/>: a drag or a summon frees it. A drag ends at the
    /// release, so a throw stays on the monitor it was let go on; a summon ends once it comes to rest. Either way
    /// the monitor it is on then becomes its home.
    /// </summary>
    private void UpdateHome()
    {
        bool released = _wasDragging && !Dragging;
        _wasDragging = Dragging;
        if (Dragging) _userMove = _edgePlaced = true;   // where the user puts it is where it stays
        else if (released) { _userMove = false; _homeField = null; }
        else if (_userMove && Calm && _roamTarget == null) { _userMove = false; _homeField = null; }
        if (_userMove || _homeField != null || _field == null) return;
        _homeField = _field.Areas.Count == 1 ? _field : new Playfield(new[] { _field.Areas[_field.AreaFor(P)] });
    }

    /// <summary>
    /// <see cref="StayOnScreen"/> was just turned on: forget the monitor noted earlier (it may have wandered
    /// off it since), so the one it is on now becomes its home, and drop a trip of its own to another one.
    /// </summary>
    private void StayHere()
    {
        _homeField = null;
        if (_field == null || _userMove || _roamTarget == null) return;   // a summon may still cross
        int here = _field.AreaFor(P);
        if (_roamPath.All(w => _field.AreaFor(w) == here)) return;
        CancelRoam();
        _visit = VisitPhase.None;
    }

    private bool Calm =>
        State == ToyState.Intact && !Dragging && _flash <= 0 && _pop == Pop.None &&
        Vel.LengthSquared() <= 4 && W.LengthSquared() <= 0.0004f;

    // Physics pose, then idle act, then ambient layers (sleep posture, nod).
    private Vector2 DisplayP => P + _idleOff + _sleepOff + new Vector2(0, _nod * 3f);
    private Quaternion DisplayQ
    {
        get
        {
            var q = Quaternion.Concatenate(Quaternion.Concatenate(Q, _idleRot), _sleepRot);
            if (_nod == 0) return q;
            // Nod about the eye face's own sideways axis, so +nod tips that face toward screen-down
            // whichever way it is turned (about world X it would roll a face turned to the side).
            var n = Vector3.Transform(_eyeFace, q);
            var axis = Vector3.Cross(n, Vector3.UnitY);
            axis = axis.LengthSquared() > 1e-4f ? Vector3.Normalize(axis) : -Vector3.UnitX;   // eyes straight up/down
            return Quaternion.Concatenate(q, Quaternion.CreateFromAxisAngle(axis, _nod));
        }
    }

    /// <summary>The cube's six faces in body space: outward normal and four corners.</summary>
    private static (Vector3 N, Vector3[] Q)[] CubeFaces(float h)
    {
        Vector3 v(float x, float y, float z) => new(x * h, y * h, z * h);
        return new[]
        {
            (Vector3.UnitX,  new[] { v(1, -1, -1), v(1, 1, -1), v(1, 1, 1), v(1, -1, 1) }),
            (-Vector3.UnitX, new[] { v(-1, -1, -1), v(-1, -1, 1), v(-1, 1, 1), v(-1, 1, -1) }),
            (Vector3.UnitY,  new[] { v(-1, 1, -1), v(-1, 1, 1), v(1, 1, 1), v(1, 1, -1) }),
            (-Vector3.UnitY, new[] { v(-1, -1, -1), v(1, -1, -1), v(1, -1, 1), v(-1, -1, 1) }),
            (Vector3.UnitZ,  new[] { v(-1, -1, 1), v(1, -1, 1), v(1, 1, 1), v(-1, 1, 1) }),
            (-Vector3.UnitZ, new[] { v(-1, -1, -1), v(-1, 1, -1), v(1, 1, -1), v(1, -1, -1) }),
        };
    }

    private static Shard[] BuildCube(float h)
    {
        var shards = new List<Shard>();

        static Shard Make(Vector3 n, Vector3 a, Vector3 b, Vector3 c, bool[] e) =>
            new() { V = new[] { a, b, c }, Edge = e, N = n, C = (a + b + c) / 3 };

        foreach (var (n, q) in CubeFaces(h))
        {
            shards.Add(Make(n, q[0], q[1], q[2], new[] { true, true, false }));
            shards.Add(Make(n, q[0], q[2], q[3], new[] { false, true, true }));
        }
        return shards.ToArray();
    }

    // ---------------------------------------------------------------- simulation

    public void Step(double dtD)
    {
        float dt = (float)dtD;
        _stateTime += dtD;
        _time += dtD;
        UpdateHome();
        UpdateLift(dt);
        if (_flash > 0) _flash = Math.Max(0, _flash - dtD * 2.0);
        if (_beacon > 0) _beacon = MathF.Max(0, _beacon - dt * 2f);
        if (GlowFading)
        {
            _glow += (_glowTarget - _glow) * (1 - MathF.Exp(-6f * dt));
            if (MathF.Abs(_glowTarget - _glow) < 0.005f) _glow = _glowTarget;
        }
        if (_working)
        {
            if (!_drained && _level <= 0.01f) { _drained = true; NewRandomWater(); }
            _levelTarget = _drained ? _progress : 0;
        }
        if (_spilled && State == ToyState.Intact) { _spilled = false; NewRandomWater(); }
        // The liquid only fills while whole, so it visibly refills after reassembling.
        if (LevelMoving && State == ToyState.Intact)
        {
            _level += (_levelTarget - _level) * (1 - MathF.Exp(-3f * dt));
            if (MathF.Abs(_levelTarget - _level) < 0.002f) _level = _levelTarget;
        }

        // While shattered the body is irrelevant: it is re-placed at the shards when reforming begins.
        if (!Dragging && State != ToyState.Shattered)
        {
            Vel = Damp(Vel, 0.5f, SlideFriction, dt);
            P += Vel * dt;
            CollideBody();
        }
        if (Dragging && State != ToyState.Shattered) FollowDrag(dt);
        else _dragTracked = false;

        ApplyGravity(dt);
        W = Damp(W, 0.7f, SpinFriction, dt);
        Q = Integrate(Q, W, dt);

        UpdateSwipe(dt);
        UpdateDodge(dt);
        UpdateCursorInterest(dt);
        UpdateSleep(dt);
        UpdateNod(dt);
        UpdateSquash(dt);
        if (Resizing)
        {
            _size += (_sizeTarget - _size) * (1 - MathF.Exp(-12f * dt));
            if (MathF.Abs(_sizeTarget - _size) < 0.002f) _size = _sizeTarget;
        }
        if (_sleep == 0 && !_userAway) _boredom = MathF.Min(1, _boredom + BoredomRise * dt);
        _calmTime = Calm ? _calmTime + dtD : 0;
        UpdateVisit(dtD);
        UpdateRoam(dt);
        UpdateIdle(dtD);
        UpdatePop(dt);
        UpdateLook(dt);
        UpdateFace(dt);
        UpdateEyes(dt);

        // Time-based blend from the captured pose to the live target: always lands exactly,
        // even while the body keeps moving.
        foreach (var s in _shards)
        {
            var target = Target(s);
            switch (State)
            {
                case ToyState.Intact:
                    s.Pos = target;
                    s.Rot = DisplayQ;
                    break;

                case ToyState.Shattered:
                    if (_morph) { StepMorphShard(s, dt); break; }
                    if (_piecesStill) break;
                    StepPiece(s, dt);
                    break;

                case ToyState.Reforming:
                    float u = (float)Math.Clamp((_stateTime - s.Delay) / _reformDur, 0, 1);
                    float ease = u * u * (3 - 2 * u);
                    s.Pos = Vector3.Lerp(s.FromPos, target, ease);
                    s.Rot = Quaternion.Slerp(s.FromRot, DisplayQ, ease);
                    break;
            }
        }

        UpdateSlosh(dt);
        UpdateCracks(dtD);
        UpdateBursts(dt);
        UpdateBubbles(dt);
        UpdateFizz(dt);

        if (State == ToyState.Shattered && _morph) UpdateMorph(dt);
        else if (State == ToyState.Shattered && _keepBroken && !_vanishing) UpdateKeptBroken();
        else if (State == ToyState.Shattered && !_vanishing && _stateTime > (_onDesk ? DeskBrokenTime : BrokenTime))
            BeginReform();
        else if (State == ToyState.Shattered && _vanishing)
        {
            _shardFade = MathF.Min(_shardFade, 1 - (float)Math.Clamp((_stateTime - _fadeStart) / FadeTime, 0, 1));
            if (_stateTime >= _reappearAt) Reappear();
        }
        // Pieces fade in while they come together: flying in from nowhere, or a fading break pulled back.
        if (State == ToyState.Reforming && _shardFade < 1)
            _shardFade = MathF.Min(1, _shardFade + dt / _fadeInTime);
        else if (State == ToyState.Reforming && _stateTime >= _reformDur + _reformStagger)
        {
            SetState(ToyState.Intact);
            _flash = 0.6; // little glow when whole again
        }
        UpdateHusks(dt);
        CheckMorphTouch();
        UpdateFlyer(dt);
        WarmSound();
    }

    private const float WarmRange = 200;                // DIPs: the cursor this close to a husk or the panel wakes the speakers
    private const float WarmStill = 3;                  // seconds: a cursor resting longer stops keeping them awake

    /// <summary>
    /// A break or a knock may be coming: keep the speakers awake, so it isn't heard late (see
    /// <see cref="GlassSfx.KeepWarm"/>): the cursor nearing a husk or a rearranged shape (they may break at a touch, with no other
    /// warning) or the panel (at a quick click), or a drag. The shape itself needs a press to make a sound, so the press wakes them (the window's
    /// OnDown and OnSlingDown), not a cursor passing by; only a quick double-click's break may be heard a little late.
    /// Only the user's doing: the shape wandering into a husk on its own may be heard late, but costs nothing while idle.
    /// A cursor left resting nearby stops counting after <see cref="WarmStill"/> s.
    /// </summary>
    private void WarmSound()
    {
        bool near = _still < WarmStill && Cursor is { } c && (_husks.Any(h => Vector2.Distance(c, h.Center) < h.Radius + WarmRange) ||
                                        _morph && Vector2.Distance(c, _morphHome) < 2 * BodyRadius + WarmRange ||
                                        Sheet is { } s && Distance(s, c) < WarmRange);
        if (near || Dragging) GlassSfx.KeepWarm();
    }

    /// <summary>Turn up again after fading away: assemble at a random spot (the roaming moves it off clutter).</summary>
    private void Reappear()
    {
        _vanishing = false;
        _edgePlaced = false;
        if (Field != null)
        {
            // A monitor picked by area, then a point on it clear of the edges.
            double total = Field.Areas.Sum(a => a.Width * a.Height), pick = _rng.NextDouble() * total;
            var area = Field.Areas[^1];
            foreach (var a in Field.Areas)
            {
                if ((pick -= a.Width * a.Height) <= 0) { area = a; break; }
            }
            float m = BodyRadius + 40;
            P = new Vector2(Rand((float)area.Left + m, (float)area.Right - m), Rand((float)area.Top + m, (float)area.Bottom - m));
            P = Field.Confine(P, BodyRadius).p;
        }
        Vel = Vector2.Zero;
        W = Vector3.Zero;
        Intro();
    }

    /// <summary>
    /// Move everything kept in scene coordinates by <paramref name="d"/>: the scene's origin moved (a monitor
    /// added left of or above the others) and the toy stays at the same spot on the real screen. Body-space
    /// state (cracks, fizz) needs nothing.
    /// </summary>
    public void Shift(Vector2 d)
    {
        if (d == Vector2.Zero) return;
        var d3 = new Vector3(d, 0);
        P += d;
        DragTarget += d;
        if (_roamTarget is { } r) _roamTarget = r + d;
        if (_prevCursor is { } c) _prevCursor = c + d;
        if (Cursor is { } k) Cursor = k + d;
        _hopFrom += d; _hopTo += d;
        _visitCursor += d;
        _morphHome += d;
        ShiftFlyer(d);
        _glanceAt += d;
        _settledAt = new Vector2(float.NaN);            // laid out again on the next check
        if (_edgeStay) EndEdgeStay(0);
        foreach (var s in _shards) { s.Pos += d3; s.FromPos += d3; }
        foreach (var b in _bubbles) b.Pos += d;
        ShiftBursts(d);
        _piecesArea = null;
        _areaStale = true;
        ShiftHusks(d);
    }

    /// <summary>Entrance where it is: the shards flying in, or popping up whole (<see cref="PopIn"/>), either as likely.</summary>
    public void Intro()
    {
        if (_leaving) return;
        if (_rng.Next(2) == 0) PopIn();
        else FlyIn();
    }

    /// <summary>
    /// Entrance: shards start scattered around the current position, tumbling, and fly in
    /// with staggered timing to assemble the shape there.
    /// </summary>
    private void FlyIn()
    {
        Interrupt();
        _pop = Pop.None;
        Vel = Vector2.Zero;
        W = Vector3.Zero;
        _hueIndex = _rng.Next(Tints.Length);
        _level = 0;
        _vanishing = false;
        _shardFade = 0;                                 // pieces fade in as they fly together
        _eyesFloat = false;
        _fadeInTime = 0.5f;
        ClearDrops();
        foreach (var s in _shards)
        {
            float a = Rand(0, 2 * MathF.PI), dist = Rand(120, 320);
            s.FromPos = new Vector3(P + new Vector2(MathF.Cos(a), MathF.Sin(a)) * dist, Rand(-120, 120));
            s.FromRot = Quaternion.Normalize(new Quaternion(Rand(-1, 1), Rand(-1, 1), Rand(-1, 1), Rand(-1, 1)));
            s.Delay = Rand(0, (float)IntroStagger);
            s.Pos = s.FromPos;
            s.Rot = s.FromRot;
        }
        _reformDur = IntroTime;
        _reformStagger = IntroStagger;
        SetState(ToyState.Reforming);
    }

    /// <summary>
    /// Re-place the body at the shards' centroid, carrying their average momentum,
    /// and capture each shard's pose as the blend start.
    /// </summary>
    private void BeginReform()
    {
        if (_leaving) return;
        bool home = _morph;                             // a rearrange ends where it started
        _vanishing = false;                             // pulled back before it could vanish
        _onDesk = false;
        _fadeInTime = 0.3f;
        var center = Vector2.Zero;
        var vel = Vector2.Zero;
        foreach (var s in _shards)
        {
            center += new Vector2(s.Pos.X, s.Pos.Y);
            vel += new Vector2(s.Vel.X, s.Vel.Y);
            s.FromPos = s.Pos;
            s.FromRot = s.Rot;
            s.Delay = 0;
        }
        _reformDur = ReformTime;
        _reformStagger = 0;
        P = center / _shards.Length;
        Vel = vel / _shards.Length;
        if (home) { P = _morphHome; Vel = Vector2.Zero; }
        if (Field != null) P = Field.Confine(P, BodyRadius).p;
        SetState(ToyState.Reforming);
    }

    private Vector3 Target(Shard s) => new Vector3(DisplayP, 0) + Vector3.Transform(s.C * _size, DisplayQ);

    // ---------------------------------------------------------------- idle

    private void UpdateIdle(double dt)
    {
        if (_act is not (IdleAct.Recolour or IdleAct.Blend) && _tintAmt > 0) _tintAmt = MathF.Max(0, _tintAmt - (float)dt / 0.3f);
        if (_act != IdleAct.Blend && _blendAmt > 0) _blendAmt = MathF.Max(0, _blendAmt - (float)dt / 0.3f);
        if (_drowsy > 0 && _act != IdleAct.Doze && !(_act == IdleAct.Roll && _rollLanded))
            _drowsy = MathF.Max(0, _drowsy - (float)dt / 0.35f);
        if (_act != IdleAct.Shrink && _travel != Travel.Vanish && _pop == Pop.None && _shrink != 1)
            _shrink = _shrink < 1 ? MathF.Min(1, _shrink + (float)dt / 0.25f) : MathF.Max(1, _shrink - (float)dt / 0.25f);
        UpdateDeed();
        if (_act == IdleAct.None)
        {
            if (!Calm) { _idleWait = Math.Max(_idleWait, 10); return; }
            if (NoAutoActs) return;
            if (_roamTarget != null || _sleep > 0 || _sleepWanted || _working || Talking || HasNews || Hushed) return; // no tricks while travelling, dozing, updating, talking or hushed
            _idleWait -= dt * (0.6 + 1.4 * _boredom) * (0.8 + 0.4 * _energy) * (Relaying ? RelayingPace : 1); // bored or lively hour: tricks come sooner
            if (_idleWait <= 0)
            {
                var pick = PickIdleAct(allowDie: !Relaying);
                if (pick == null) TossDie(idle: true);
                else StartAct(pick);
            }
            return;
        }

        // Whatever the act, one with long to go makes way for news; a short one finishes first.
        if (!Calm || HasNews && _actDur - _actTime > NewsWait) { Interrupt(); return; }

        _actTime += dt;
        float u = (float)Math.Min(1, _actTime / _actDur);
        float t = (float)_actTime;
        switch (_act)
        {
            case IdleAct.Spin:
                float turn = _variant == 1
                    ? 0.5f * (Smooth(0, 0.4f, u) - Smooth(0.6f, 1, u))     // half round and back
                    : _spinTurns * u * u * (3 - 2 * u);
                _idleRot = Quaternion.CreateFromAxisAngle(_spinAxis, 2 * MathF.PI * turn);
                break;
            case IdleAct.Hop:
                UpdateHop(u);
                break;
            case IdleAct.Recolour:
                UpdateRecolour();
                break;
            case IdleAct.Blend:
                if (!_cursorInside) _blendUnseen = false;
                else if (!_blendUnseen)
                {
                    // Spotted: give up; the colour fades back quickly once the act is over.
                    _wide = MathF.Max(_wide, 0.6f);
                    u = 1;
                    break;
                }
                _tintWater = _blendTo;
                _tintAmt = _blendAmt = Smooth(0, (float)BlendIn, t) * (1 - Smooth((float)(BlendIn + _blendHold), (float)_actDur, t));
                break;
            case IdleAct.Stretch:
                // Waking up: stretch tall, hold it, then let go (the spring wobbles it back).
                _actSquash = -0.18f * _amp * Smooth(0, 0.55f, u);
                break;
            case IdleAct.Shiver:
                float wob = MathF.Sin(2 * MathF.PI * 14 * _rate * t) * (1 - u) * _amp;
                _idleOff = new Vector2(1.5f * wob, 0);
                _idleRot = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.12f * wob);
                break;
            case IdleAct.Shrink:
                UpdateShrink();
                break;
            case IdleAct.LookAround:
                UpdateLookAround();
                break;
            case IdleAct.Slosh:
                float env = MathF.Sin(MathF.PI * u);
                float sway = MathF.Sin(SloshRate * t) * env;
                RockOnBottom(0.12f * _amp * sway);
                _sloshPush = new Vector2(14f * _amp * MathF.Cos(SloshRate * t) * env, 0);
                break;
            case IdleAct.Jiggle:
                // Plop: a jelly wobble, quick at first and dying out.
                float decay = (1 - u) * (1 - u) * _amp;
                _actSquash = 0.17f * MathF.Sin(2 * MathF.PI * 3.5f * _rate * t) * decay;
                _idleRot = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.05f * MathF.Sin(2 * MathF.PI * 1.75f * _rate * t) * decay);
                break;
            case IdleAct.Doze:
                UpdateDoze();
                break;
            case IdleAct.Roll:
                if (!_rollLanded) UpdateRoll(u);
                if (u >= 1 && _variant != RollFail)
                {
                    // Landed: settle on the new face at once (the eyes move there while shut), then lie
                    // there a moment, eyes closed, before opening them, righting and looking round.
                    if (!_rollLanded)
                    {
                        _rollLanded = true;
                        EndRoll();
                        _drowsy = 1;
                        _squashVel += 3f;
                    }
                    if (_actTime < _actDur + _rollHold) u = 0.999f;
                }
                break;
            case IdleAct.Bubbles:
                // Ends once all are out and the last has popped.
                SpawnBubbles();
                u = _actTime >= _bubbleSpawn && _bubbles.Count == 0 ? 1 : 0;
                break;
            case IdleAct.Glint:
                _glint = MathF.Sin(MathF.PI * u);
                _glintX = _amp * (-1 + 2 * u);          // _amp is the sweep direction here
                break;
        }

        CheckHuskMoment(u);
        CheckTossMoment(u);

        if (u >= 1)
        {
            if (_act == IdleAct.Roll && _variant == RollBack && _actStep == 0)
            {
                // Never mind: roll straight back the way it came.
                _actStep = 1;
                _rollAlong = -_rollAlong;
                _rollAxis = -_rollAxis;
                _actTime = 0;
                _rollLanded = false;
                _rollHold = Rand(0.6f, 1);
                return;
            }
            bool landed = _act == IdleAct.Hop || _act == IdleAct.Roll && _variant == RollFail;
            if (_act == IdleAct.LookAround) _glance = 0;
            // Every act ends on its start pose, so clearing the offsets is seamless.
            ClearIdleOffsets();
            _shrink = 1;
            if (landed) _squashVel += 3f;               // landing squash
            _idleWait = Rand(15, 40);
#if DEBUG
            // Debug aid: DS_ACT_GAP=<seconds> between idle acts (with DS_ACT, a demo of one act).
            if (double.TryParse(Environment.GetEnvironmentVariable("DS_ACT_GAP"), out double gap)) _idleWait = gap;
#endif
        }
    }

    private void StartAct(IdleAct? pick = null)
    {
        _act = pick ?? PickIdleAct(allowDie: false)!.Value;
        _energy = DayEnergy();
        float calm = 0.8f + 0.2f * _energy;             // late at night acts are a bit softer, never stronger than by day
        _actTime = 0;
        _actStep = 0;
        _variant = 0;
        _amp = _rate = 1;

        // Acts that can't be done here fall back to one that can.
        float headroom = Field == null ? 0 : P.Y - BodyRadius - (float)Field.Areas[Field.AreaFor(P)].Top;
        if (_act == IdleAct.Hop && MathF.Min(MaxHopHeight, headroom) < 4) _act = IdleAct.Spin;
        if (_act == IdleAct.Roll && !StartRoll()) _act = IdleAct.Spin;      // no room, or not sitting square
        if (_act == IdleAct.Bubbles && LiquidSolid() == null) _act = IdleAct.Glint;   // nothing to bubble
        // A toss rides on a hop or a spin (set up below, then fitted for the throw in StartToss).
        bool toss = _act == IdleAct.Toss;
        if (toss) _act = MathF.Min(MaxHopHeight, headroom) >= 12 && _rng.Next(3) != 0 ? IdleAct.Hop : IdleAct.Spin;
        if (_act == IdleAct.Blend)
        {
            if (SampleBackdrop?.Invoke(P, BodyRadius) is { } bg) _blendTo = bg;
            else _act = IdleAct.Glint;                  // no clear colour to match
        }
        if (_act == IdleAct.Morph)
        {
            if (BeginMorph()) { PlanMorphHusk(); return; }  // it takes over from here, as a break does
            _act = IdleAct.Spin;
        }
        PlanHusk();

        switch (_act)
        {
            case IdleAct.Spin:
                _spinAxis = Vector3.Normalize(new Vector3(Rand(-1, 1), Rand(-1, 1), Rand(-0.3f, 0.3f)) + new Vector3(0, 0.01f, 0));
                _variant = _rng.Next(3) == 0 ? 1 : 0;
                _spinTurns = _rng.Next(3) == 0 ? 2 : 1;
                _actDur = _variant == 1 ? Rand(1.2f, 1.6f) : Rand(0.8f, 1.1f) * (_spinTurns == 2 ? 1.5f : 1);
                break;
            case IdleAct.Hop:
                float maxHop = MathF.Min(MaxHopHeight, headroom);
                _variant = _rng.Next(4) switch { 2 => HopDouble, 3 => HopTwirl, _ => 0 };
                if (_variant == HopTwirl && maxHop < 12) _variant = 0;     // too low to turn in the air
                _hopHeight = _variant == HopTwirl ? maxHop : maxHop * Rand(0.55f, 1) * calm;
                if (_variant == HopTwirl) _spinAxis = Vector3.UnitY * (_rng.Next(2) == 0 ? -1 : 1);
                _actDur = _variant switch { HopDouble => 2 * Rand(0.5f, 0.65f), HopTwirl => 0.85, _ => Rand(0.55f, 0.8f) };
                break;
            case IdleAct.Recolour:
                // One to four new colours, each a fair way round the hue circle from the one before.
                _recolours = new Rgb[_rng.Next(1, 5)];
                for (int i = 0; i < _recolours.Length; i++)
                    _recolours[i] = RandomWaterAfter(i == 0 ? WaterColor : _recolours[i - 1]);
                _recolourLanded = 0;
                _hopHeight = MathF.Min(Edge * 0.6f * _size, headroom);
                if (_hopHeight < 4) _hopHeight = 0;     // no headroom: bob in place
                _actDur = _recolours.Length * (RecolourHop + RecolourHold) + RecolourShake;
                break;
            case IdleAct.Stretch:
                _amp = Rand(0.75f, 1.1f) * calm;    // past 1.1 the hand-over to the spring would clip at MaxSquash
                _actDur = Rand(0.8f, 1.4f);
                break;
            case IdleAct.Shiver:
                _amp = Rand(0.7f, 1.3f) * calm;
                _rate = Rand(0.75f, 1.15f) * calm;
                _actDur = Rand(0.4f, 0.8f);
                break;
            case IdleAct.Glint:
                _amp = _rng.Next(2) == 0 ? -1 : 1;
                _actDur = Rand(0.6f, 1.1f);
                break;
            case IdleAct.Shrink:
                _variant = _rng.Next(3) == 0 ? ShrinkPuff : 0;
                if (_variant == ShrinkPuff)
                {
                    _shrinkTo = Rand(1.3f, 1.45f);
                    _shrinkHold = Rand(1.5f, 3);
                }
                else
                {
                    // Down to the smallest size, or a good bit smaller if already there.
                    _shrinkTo = MathF.Min(MinSize, _size * 0.6f) / _size;
                    _shrinkHold = Rand(6, 15);
                }
                _actDur = ShrinkIn + _shrinkHold + ShrinkOut;
                break;
            case IdleAct.LookAround:
                _lookCount = _rng.Next(2, 4);
                _lookSide = _rng.Next(2) == 0 ? -1 : 1;
                _lookStep = Rand(0.6f, 1.1f);
                if (Cursor != null && _rng.Next(3) == 0) { _variant = LookFindCursor; _lookCount++; }
                _actDur = _lookCount * _lookStep + (_variant == LookFindCursor ? 0.4 : 0);
                break;
            case IdleAct.Slosh:
                _amp = Rand(0.7f, 1.25f) * calm;
                _actDur = Rand(1.4f, 3);
                break;
            case IdleAct.Jiggle:
                _amp = Rand(0.7f, 1.2f) * calm;
                _rate = Rand(0.85f, 1.3f) * calm;
                _actDur = Rand(1, 1.8f);
                break;
            case IdleAct.Doze:
                _variant = _rng.Next(3) == 0 ? DozeGentle : 0;
                _dozeDroop = Rand(2.4f, 3.6f);
                _dozeHold = Rand(2.5f, 4);
                _dozeNods = _rng.Next(1, 5);
                _dozeWoke = false;
                _actDur = _dozeDroop + _dozeHold + (_variant == DozeGentle ? DozeLift + DozeShake : DozeSnap + DozeAfterSnap);
                break;
            case IdleAct.Roll:
                _variant = _rng.Next(4) switch { 2 => RollBack, 3 => RollFail, _ => 0 };
                _rollPeak = Rand(0.45f, 0.65f);
                _rollHold = _variant == RollBack ? Rand(0.4f, 0.7f) : Rand(0.6f, 1);
                _rollLanded = false;
                _actDur = _variant == RollFail ? Rand(0.9f, 1.2f) : Rand(0.6f, 0.9f);
                break;
            case IdleAct.Blend:
                _blendUnseen = false;
                _blendHold = Rand(20, 60);       // a real attempt at hiding, not a passing trick
                _actDur = BlendIn + _blendHold + BlendOut;
                break;
            case IdleAct.Bubbles:
                _variant = _rng.Next(3) == 0 ? BubblesBig : 0;
                _bubbleTotal = _rng.Next(3, 7);
                _bigBubble = _rng.Next(_bubbleTotal);
                _bubbleSpawn = Rand(1, 2.2f);
                _bubbleCount = 0;
                _actDur = double.PositiveInfinity;
                break;
            default:
                _actDur = 0.8;
                break;
        }
        if (toss) StartToss(headroom, calm);
    }

    /// <summary>A hop, two hops (the second lower), or a hop with a turn in the air.</summary>
    private void UpdateHop(float u)
    {
        if (_variant == HopDouble)
        {
            if (u < 0.5f) { HopPose(u * 2, _hopHeight); return; }
            if (_actStep == 0)
            {
                _actStep = 1;
                _idleOff = Vector2.Zero;
                FoldActSquash();
                _squashVel += 2.5f;                      // first landing, straight into the next hop
            }
            HopPose(u * 2 - 1, _hopHeight * 0.55f);
            return;
        }
        HopPose(u, _hopHeight);
        if (_variant == HopTwirl)
            _idleRot = Quaternion.CreateFromAxisAngle(_spinAxis, 2 * MathF.PI * Smooth(0.25f, 0.9f, u));
    }

    /// <summary>
    /// A hop at progress <paramref name="u"/>: crouch, spring up stretched, then come down stretched
    /// again; the landing squash comes from the spring once the caller folds the shape back.
    /// </summary>
    private void HopPose(float u, float height)
    {
        const float crouch = 0.2f;
        if (u < crouch)
        {
            float p = u / crouch;
            _idleOff = Vector2.Zero;
            _actSquash = 0.14f * MathF.Sin(MathF.PI * p) - 0.08f * Smooth(0.6f, 1, p);
        }
        else
        {
            float q = (u - crouch) / (1 - crouch);
            _idleOff = new Vector2(0, -height * 4 * q * (1 - q));
            _actSquash = -0.08f * MathF.Abs(1 - 2 * q);  // stretched while moving fast
        }
    }

    /// <summary>
    /// The recolour trick: hop, the water turning a new colour in the air; land and hold it a moment;
    /// again for each colour; then a shake, the water going back to its own colour (or, with random
    /// water, settling on the last one, which becomes its own).
    /// </summary>
    private void UpdateRecolour()
    {
        const double step = RecolourHop + RecolourHold;
        int n = _recolours.Length;
        int i = (int)Math.Min(n, _actTime / step);
        float s = (float)(_actTime - i * step);
        _tintAmt = 1;
        if (i < n)
        {
            float hop = (float)Math.Min(1, s / RecolourHop);
            var from = i == 0 ? WaterColor : _recolours[i - 1];
            _tintWater = Lerp(from, _recolours[i], Smooth(0.3f, 0.65f, hop));
            if (hop < 1) HopPose(hop, _hopHeight);
            else if (_recolourLanded <= i)
            {
                _recolourLanded = i + 1;
                _idleOff = Vector2.Zero;
                FoldActSquash();
                _squashVel += 2.5f;                      // landing squash
            }
        }
        else
        {
            if (KeepRecolour != null && _recolourLanded == n)
            {
                _recolourLanded = n + 1;                 // once per trick
                WaterColor = _recolours[n - 1];
                KeepRecolour(WaterColor);
            }
            float u = (float)Math.Min(1, s / RecolourShake);
            _tintWater = Lerp(_recolours[n - 1], WaterColor, Smooth(0, 0.6f, u));
            float wob = MathF.Sin(2 * MathF.PI * 12 * s) * (1 - u);
            _idleOff = new Vector2(1.5f * wob, 0);
            _idleRot = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.12f * wob);
        }
    }

    /// <summary>
    /// The shrink trick: ease to the held size (small, or big for a puff), stay there, then go back
    /// past full size and settle (an overshoot, so it pops rather than inflates or deflates).
    /// </summary>
    private void UpdateShrink()
    {
        double t = _actTime;
        if (t < ShrinkIn)
        {
            _shrink = 1 + (_shrinkTo - 1) * Smooth(0, 1, (float)(t / ShrinkIn));
            return;
        }
        t -= ShrinkIn + _shrinkHold;
        if (t < 0) { _shrink = _shrinkTo; return; }
        float p = (float)Math.Min(1, t / ShrinkOut) - 1;
        const float back = 2.2f;                        // overshoot strength (ease-out-back)
        float k = 1 + p * p * ((back + 1) * p + back);
        _shrink = _shrinkTo + (1 - _shrinkTo) * k;
    }

    /// <summary>
    /// Glance off to one side, then the other, a little above or below each time; when finding the
    /// cursor, the last look goes to it with the eyes wide.
    /// </summary>
    private void UpdateLookAround()
    {
        int step = (int)(_actTime / _lookStep);
        if (step >= _lookCount || step < _actStep) return;
        _actStep = step + 1;
        if (_variant == LookFindCursor && step == _lookCount - 1 && Cursor is { } c)
        {
            _glanceAt = c;
            _glance = _lookStep + 0.6;
            switch (_rng.Next(6))
            {
                case 0: case 1: LookDoubtful((float)_glance); break;   // oh, it's you
                case 2: Express(Look.Pleased, (float)_glance); break;  // oh, it's you!
                default: _wide = 0.8f; break;                          // oh, there you are
            }
            return;
        }
        float side = step % 2 == 0 ? _lookSide : -_lookSide;
        _glanceAt = P + new Vector2(side * LookRange * Rand(0.8f, 1.3f), Rand(-0.6f, 0.4f) * LookRange);
        _glance = _lookStep + 0.2;
    }

    /// <summary>
    /// Nodding off: droop forward like falling asleep, eyes closing, sagging a little lower with
    /// each small nod; then a jerk awake, eyes wide, or (gentle) a slow lift of the head and a shake.
    /// </summary>
    private void UpdateDoze()
    {
        double t = _actTime;
        if (t < _dozeDroop)
        {
            float p = (float)(t / _dozeDroop);
            float d = Smooth(0, 1, p);
            float bob = MathF.Sin(MathF.PI * _dozeNods * p) * d;
            _drowsy = MathF.Min(1, d * 1.2f);
            _idleRot = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.22f * d + 0.04f * bob);
            _idleOff = new Vector2(0, 1.5f * d + 0.8f * bob);
            return;
        }
        t -= _dozeDroop;
        if (t < _dozeHold)
        {
            // Fast asleep: hold the drooped pose, eyes shut.
            _drowsy = 1;
            _idleRot = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.22f);
            _idleOff = new Vector2(0, 1.5f);
            return;
        }
        t -= _dozeHold;
        if (_variant == DozeGentle)
        {
            float back = 1 - Smooth(0, 1, (float)Math.Min(1, t / DozeLift));
            _drowsy = back;
            _idleRot = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.22f * back);
            _idleOff = new Vector2(0, 1.5f * back);
            if (t > DozeLift)
            {
                float s = (float)Math.Min(1, (t - DozeLift) / DozeShake);
                float wob = MathF.Sin(2 * MathF.PI * 12 * (float)(t - DozeLift)) * (1 - s);
                _idleOff = new Vector2(1.5f * wob, 0);
                _idleRot = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.12f * wob);
            }
            return;
        }
        if (!_dozeWoke)
        {
            _dozeWoke = true;
            _drowsy = 0;
            _wide = 0.9f;                               // startled
            _squashVel -= 3f;                           // a jolt upright, stretching
        }
        float k = 1 - Smooth(0, 1, (float)Math.Min(1, t / DozeSnap));
        _idleRot = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.22f * k);
        _idleOff = new Vector2(0, 1.5f * k);
    }

    /// <summary>
    /// Rock in the screen plane by <paramref name="angle"/> (positive tips the top right), pivoting on
    /// the bottom corner on that side, as a box rocks on a table: the bottom stays put, the top swings.
    /// </summary>
    private void RockOnBottom(float angle)
    {
        float h = Edge / 2 * _size;
        var arm = new Vector2(-MathF.Sign(angle) * h, -h);     // centre relative to the pivot corner
        float sin = MathF.Sin(angle), cos = MathF.Cos(angle);
        _idleOff = new Vector2(arm.X * cos - arm.Y * sin, arm.X * sin + arm.Y * cos) - arm;
        _idleRot = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, angle);
    }

    /// <summary>Pick a side with room to roll to; only while sitting square on a face.</summary>
    private bool StartRoll()
    {
        if (!_upright || !_landed || _die > 0 || Field == null) return false;
        float dist = Edge * _size;
        float first = _rng.Next(2) == 0 ? -1 : 1;
        foreach (float side in new[] { first, -first })
        {
            var to = P + new Vector2(side * dist, 0);
            if (Vector2.DistanceSquared(Field.Confine(to, BodyRadius).p, to) > 0.25f) continue;
            var up = -Down;
            var along = new Vector3(side, 0, 0);
            _rollAlong = Vector3.Normalize(along - up * Vector3.Dot(along, up));
            _rollAxis = Vector3.Cross(up, _rollAlong);  // turning about this tips the top toward _rollAlong
            return true;
        }
        return false;
    }

    /// <summary>
    /// Tipping over the bottom edge on the side it rolls to: a little rock back first, then over,
    /// faster as it falls. The centre swings about that edge, rising and landing a cube's width along.
    /// A failed roll rises part way, slowing, and falls back.
    /// </summary>
    private void UpdateRoll(float u)
    {
        const float rock = 0.2f;
        float a;
        if (u < rock) a = -0.12f * MathF.Sin(MathF.PI * u / rock);
        else
        {
            float p = (u - rock) / (1 - rock);
            if (_variant != RollFail) a = MathF.PI / 2 * MathF.Pow(p, 1.6f);
            else
            {
                const float top = 0.55f;
                float f = (p - top) / (1 - top);
                a = _rollPeak * (p < top ? MathF.Sin(MathF.PI / 2 * p / top) : 1 - f * f);
            }
        }
        RollPose(a);
    }

    /// <summary>Tipped <paramref name="a"/> rad over the bottom edge toward _rollAlong: the centre swings about that edge.</summary>
    private void RollPose(float a)
    {
        float h = Edge / 2 * _size;
        var up = -Down;
        float sin = MathF.Sin(a), cos = MathF.Cos(a);
        var off = h * (_rollAlong * (sin - cos + 1) + up * (sin + cos - 1));
        _idleOff = new Vector2(off.X, off.Y);
        _idleRot = Quaternion.CreateFromAxisAngle(_rollAxis, a);
    }

    /// <summary>Landed on the next face: make the roll the real pose, and let the eyes move to the new front.</summary>
    private void EndRoll()
    {
        CommitRoll();
        _upright = false; _haveHeading = false;
        ChooseBase();
    }

    /// <summary>A full roll done: move the body one cube's width along and turn it onto the new face.</summary>
    private void CommitRoll()
    {
        var off = _rollAlong * (Edge * _size);
        P += new Vector2(off.X, off.Y);
        Q = Quaternion.Normalize(Quaternion.Concatenate(Q, Quaternion.CreateFromAxisAngle(_rollAxis, MathF.PI / 2)));
        _idleOff = Vector2.Zero;
        _idleRot = Quaternion.Identity;
    }

    /// <summary>Let the bubbles out one by one over the spawn time, from the middle of the liquid surface.</summary>
    private void SpawnBubbles()
    {
        int due = (int)Math.Min(_bubbleTotal, Math.Ceiling(_actTime / _bubbleSpawn * _bubbleTotal));
        if (_bubbleCount >= due || LiquidSolid() is not var (_, _, o)) return;
        bool big = _variant == BubblesBig && _bubbleCount == _bigBubble;
        _bubbleCount++;
        float h = Edge / 2 * _size;
        _bubbles.Add(new Bubble
        {
            Pos = new Vector2(o.X + Rand(-0.4f, 0.4f) * h, o.Y),
            Rise = Rand(18, 30) * _size * (big ? 0.5f : 1),
            R = Rand(1.1f, 2.2f) * MathF.Sqrt(_size) * (big ? 2.2f : 1),
            Phase = Rand(0, MathF.Tau),
        });
    }

    /// <summary>Float up with a little side-to-side wobble; pop before reaching the edge of the drawn area.</summary>
    private void UpdateBubbles(float dt)
    {
        if (_bubbles.Count == 0) return;
        float limit = ViewRadius;
        for (int i = _bubbles.Count - 1; i >= 0; i--)
        {
            var b = _bubbles[i];
            b.Age += dt;
            b.Pos += new Vector2(MathF.Cos(b.Age * 7 + b.Phase) * 6 * _size, -b.Rise) * dt;
            if (Vector2.Distance(b.Pos, DisplayP) > limit - b.R - 2 || b.Age > 3) _bubbles.RemoveAt(i);
        }
    }

    /// <summary>A bubble: a faint disc of the water's colour with a light rim and a glint.</summary>
    private void DrawBubbles(Renderer r)
    {
        if (_bubbles.Count == 0) return;
        var pts = new Vector3[10];
        var water = Shade(ShownWater, 0.85f);
        foreach (var b in _bubbles)
            DrawBubbleDisc(r, pts, b.Pos, b.R, water, Math.Clamp(b.Age / 0.15f, 0, 1));
    }

    /// <summary>A faint disc of <paramref name="water"/> with a light rim and a glint; <paramref name="pts"/> is scratch space.</summary>
    private void DrawBubbleDisc(Renderer r, Vector3[] pts, Vector2 pos, float radius, Rgb water, float fade)
    {
        for (int i = 0; i < pts.Length; i++)
        {
            float a = MathF.Tau * i / pts.Length;
            pts[i] = new Vector3(pos.X + MathF.Cos(a) * radius, pos.Y + MathF.Sin(a) * radius, 0);
        }
        r.FillPolygon(pts, water, (OpaqueWater ? 0.8f : 0.4f) * fade);
        for (int i = 0; i < pts.Length; i++)
            r.Line(pts[i], pts[(i + 1) % pts.Length], White, 0.55f * fade, 0.6f);
        var g = new Vector3(pos.X - radius * 0.35f, pos.Y - radius * 0.35f, 0);
        r.Line(g, g + new Vector3(0.01f, 0, 0), White, 0.8f * fade, radius * 0.5f, roundCaps: true);
    }

    /// <summary>
    /// Spawn fizz at the paging rate and float it up to the surface. Only while whole, filled with memory
    /// (not mid-update) and awake: asleep means nobody is watching, and every bubble costs redraws.
    /// </summary>
    private void UpdateFizz(float dt)
    {
        bool on = _fizz > 0 && State == ToyState.Intact && !_working && !Dozing && _level >= 0.05f;
        if (!on)
        {
            _fizzDue = 0;
            if (State != ToyState.Intact || _working) _fizzBubbles.Clear();
        }
        else
        {
            _fizzDue += (FizzMinRate + (FizzMaxRate - FizzMinRate) * _fizz) * dt;
            if (_fizzDue >= 1)
            {
                _fizzDue -= 1;
                if (_fizzBubbles.Count < FizzMax) SpawnFizz();
            }
        }

        for (int i = _fizzBubbles.Count - 1; i >= 0; i--)
        {
            var b = _fizzBubbles[i];
            float d = b.Rise * dt;
            b.Age += dt;
            b.Rel.Y -= d;
            b.Left -= d;
            if (b.Left <= 0) _fizzBubbles.RemoveAt(i);
        }
    }

    /// <summary>One fizz bubble at a random point inside the liquid, set to pop where rising straight up meets the surface.</summary>
    private void SpawnFizz()
    {
        if (LiquidSolid() is not var (_, up, o)) return;
        var q = DisplayQ;
        var c = new Vector3(DisplayP, 0);
        float h = Edge / 2 * _size;
        for (int tries = 0; tries < 8; tries++)
        {
            var w = c + Vector3.Transform(new Vector3(Rand(-0.8f, 0.8f), Rand(-0.8f, 0.8f), Rand(-0.8f, 0.8f)) * h, q);
            float below = -Vector3.Dot(up, w - o);  // distance under the surface along its normal
            if (below < 1) continue;
            _fizzBubbles.Add(new FizzBubble
            {
                Rel = w - c,
                Left = below / MathF.Max(-up.Y, 0.3f),  // up.Y < 0: screen up is out of the liquid
                Rise = Rand(9, 15) * _size,
                R = Rand(0.6f, 1.2f) * MathF.Sqrt(_size),
                Phase = Rand(0, MathF.Tau),
            });
            return;
        }
    }

    /// <summary>Fizz inside the liquid, under the front glass; fades in, and shrinks as it reaches the surface.</summary>
    private void DrawFizz(Renderer r, Func<Vector3, Vector3> shape)
    {
        if (_fizzBubbles.Count == 0) return;
        var pts = new Vector3[8];
        var water = Shade(ShownWater, 1.1f);
        var c = new Vector3(DisplayP, 0);
        foreach (var b in _fizzBubbles)
        {
            var p = shape(c + b.Rel + new Vector3(MathF.Sin(b.Age * 9 + b.Phase) * 0.8f * _size, 0, 0));
            float fade = Math.Clamp(b.Age / 0.12f, 0, 1);
            float radius = b.R * Math.Clamp(b.Left / 2 + 0.3f, 0.3f, 1);
            DrawBubbleDisc(r, pts, new Vector2(p.X, p.Y), radius, water, fade);
        }
    }

    private void ClearIdleOffsets()
    {
        _act = IdleAct.None;
        _tossNext = null;                               // a toss cut short before the fling throws nothing
        _huskAtU = float.NaN;
        FoldActSquash();
        _idleOff = Vector2.Zero;
        _idleRot = Quaternion.Identity;
        _glint = 0;
        _sloshPush = Vector2.Zero;
    }

    /// <summary>
    /// Stop any idle act, folding its current offset into the physics pose so nothing jumps.
    /// Call before the user grabs, pokes or breaks the shape.
    /// </summary>
    public void Interrupt()
    {
        CancelRoam();
        _visit = VisitPhase.None;
        _leftVisit = false;   // grabbed, poked or called over: the user is here, so no wandering off from the cursor
        _sleepWanted = false; // anything that interrupts also wakes it
        _falling = false;     // knocked or spun while landing as a die: tumble freely again first
        if (_act != IdleAct.None)
        {
            P += _idleOff;
            Q = Quaternion.Concatenate(Q, _idleRot);
            ClearIdleOffsets();
        }        _idleWait = Math.Max(_idleWait, 10);
    }

    // ---------------------------------------------------------------- swipe

    private void UpdateSwipe(float dt)
    {
        _nudgeCooldown = Math.Max(0, _nudgeCooldown - dt);
        _sinceDrag = Dragging ? 0 : _sinceDrag + dt;
        var prev = _prevCursor;
        _prevCursor = Cursor;
        bool wasInside = _cursorInside;
        _cursorInside = Cursor is { } cur && Vector2.Distance(cur, P) < BodyRadius * 0.9f;
        // The cursor left resting on it: after a while, half the time, a doubtful look (once per stay).
        if (!_cursorInside || Dragging) _cursorRest = 0;
        else if (_cursorRest >= 0 && (_cursorRest += dt) >= RestDoubtAfter)
        {
            _cursorRest = -1;
            if (State == ToyState.Intact && Calm && _sleep == 0 && !_sleepWanted && _rng.Next(2) == 0) LookDoubtful(1.6f);
        }
        if (State != ToyState.Intact || Dragging || Cursor is not { } b || prev is not { } a || dt < 1e-4f) return;
        TryNudge(a, b, dt);
        if (_cursorInside && !wasInside) TryCatch(a, b, dt);
    }

    /// <summary>
    /// Drifting (thrown, knocked, spun) and the cursor comes onto it, or it runs into a cursor held in
    /// its way: caught, no click needed. Not a cursor racing past (that is a swipe), and not one that
    /// was already on it (the hand that just let go).
    /// </summary>
    private void TryCatch(Vector2 a, Vector2 b, float dt)
    {
        if (_roamTarget != null || _nudgeCooldown > 0 || _sinceDrag < CatchAfterThrow) return;
        float speed = Vel.Length();
        if (speed < CatchMinSpeed && W.Length() < CatchMinSpin) return;
        if ((b - a).Length() / dt > CatchMaxCursorSpeed) return;

        if (speed > 1) Squash(Vel / speed, MathF.Min(speed / 900f, 1.5f));
        _ouch = 0;                                      // a soft catch, not a knock
        _meh = false;
        _wide = MathF.Max(_wide, 0.6f);
        Vel = Vector2.Zero;
        W = Vector3.Zero;
        Interrupt();
        Played();
    }

    /// <summary>A fast cursor swipe passing close by spins the cube in place, the way set by the side it passed on.</summary>
    private void TryNudge(Vector2 a, Vector2 b, float dt)
    {
        // Right after a throw the cursor is still racing alongside: that's not a swipe.
        // Wary: it keeps away from the cursor instead of letting it spin it.
        if (_nudgeCooldown > 0 || _sinceDrag < 0.4 || Wariness > 0) return;
        var move = b - a;
        float speed = move.Length() / dt;
        if (speed < NudgeSpeed) return;

        // Closest approach of this frame's cursor path to the center.
        float t = Math.Clamp(Vector2.Dot(P - a, move) / move.LengthSquared(), 0, 1);
        var off = P - (a + move * t);
        float d = off.Length();
        float range = NudgeRange * _size;
        if (d > range) return;

        // Spin in place only: pushing it away would make it hard to grab.
        var dir = move / move.Length();
        float mag = MathF.Min(speed * 0.006f, 12f) * (1 - 0.5f * d / range);
        float side = dir.X * off.Y - dir.Y * off.X;        // + when passing above a rightward swipe
        float sign = MathF.Abs(side) > 2f ? MathF.Sign(side) : (_rng.Next(2) == 0 ? -1 : 1);
        Interrupt();
        Played();
        // Mostly a spin about the view axis, plus a little roll in the swipe direction.
        W += new Vector3(dir.Y, -dir.X, 0) * (mag * 0.3f) + new Vector3(0, 0, sign * mag);
        if (d > 1)
        {
            Squash(off / d, mag * 0.3f);                // brushed on the side the cursor passed
            // Swiped again and again without a break: half the time unimpressed "- -" instead of
            // "> <", kept until it has righted itself.
            if (++_swipes > SwipesBeforeMeh && _rng.Next(2) == 0) { _meh = true; _ouch = 0; }
        }
        _flash = Math.Max(_flash, 0.2);
        _nudgeCooldown = NudgeCooldown;
    }

    // ---------------------------------------------------------------- roaming

    /// <summary>
    /// Pick where to drift, judged purely by what is on screen: a spot is "plain" when the
    /// area the toy would cover is a single colour and did not change between two captures, or is
    /// bare desktop (the probe decides; wallpaper patterns don't count).
    /// A plain spot is kept; from a busy one it moves to the nearest plain spot, this monitor first.
    /// After resting a while it wanders to another plain spot on the same monitor. When nothing plain
    /// exists or none lasts, it stays at the edge instead (<see cref="BeginEdgeStay"/>).
    /// </summary>
    /// <param name="layout">Window rects (scene DIPs), only used to notice that the screen may have changed.</param>
    /// <param name="busyness">
    /// (center, halfSize) in DIPs -> fraction of pixels in the square that stand out from its
    /// average colour or changed recently; NaN when it can't tell yet.
    /// </param>
    /// <param name="clutter">
    /// The same, but for comparing spots none of which is plain: a square of two flat colours (half over a
    /// title bar) rates well here, though it is not plain. <paramref name="busyness"/> when not given.
    /// </param>
    public void PlanRoam(IReadOnlyList<Rect> layout, Func<Vector2, float, float> busyness, Func<Vector2, float, float>? clutter = null)
    {
        clutter ??= busyness;
        // A nearby cursor means the user may be about to grab it: don't walk away (unless leaving a visit).
        if (_leftVisit && _time - _leftVisitAt > LeftVisitKeep) _leftVisit = false;
        if (!_leftVisit && Cursor is { } cur && Vector2.Distance(cur, P) < LookRange) return;

        if (_edgeStay && Field != null && PlanEdgeStay(layout, busyness, clutter)) return;

        // Settled here: only look again once windows moved, after a while, or when it's time to wander.
        bool wander = _time >= _wanderAt;
        if (!wander && _settledAt == P && SameRects(_settledRects, layout) && _time - _settledTime < RecheckInterval)
            return;

        if (Field == null) return;
        float m = BodyRadius + 6, search = SearchSize;
        float Busy(Vector2 c) => busyness(c, Radius * search + 4);

        // NaN: the probe has no earlier capture to compare against yet; decide on the next check.
        float hereBusy = busyness(P, Radius * _sizeTarget + 4);
        if (float.IsNaN(hereBusy)) return;
        _leftVisit = false;
        int home = Field.AreaFor(P);
        bool herePlain = hereBusy <= QuietLevel;

        if (!herePlain && ShrinkToFit(busyness))
        {
            Settle(layout.ToList());
            return;
        }

        JudgeStay(herePlain, layout);
        if (!herePlain && _shortStays >= MaxShortStays)
        {
            BeginEdgeStay(layout, clutter);             // plain spots here don't last: stop chasing them
            return;
        }

        if (herePlain && !wander)
        {
            Settle(layout.ToList());                    // already on a plain spot: stay
            return;
        }

        bool many = _husks.Count >= HuskVisitFrom;
        if (wander && (many || _rng.NextDouble() >= _boredom))
        {
            // Tidying up after itself: wander over to a husk, any of them, and bump it to bits, the likelier the
            // less bored it is. With many about it always does, and the oldest goes.
            // Not one right beside it, nor one too near an edge to stand on. Kept to its screen, those thrown
            // onto another stay there. A picture left on purpose is for the user to find: only when there are many.
            IEnumerable<Husk> litter = many ? _husks : _husks.OrderBy(_ => _rng.Next());
            foreach (var h in litter.Where(h => h.Revealed && h.Cleared && (many || !h.Meant) && Vector2.Distance(h.Center, P) > 2 * BodyRadius &&
                                                Vector2.DistanceSquared(Field.Confine(h.Center, 0).p, h.Center) < 0.01f))
            {
                var c = Field.Confine(h.Center, m).p;
                if (Vector2.Distance(c, h.Center) >= HuskBumpReach(h) || !SetRoamTarget(c)) continue;
                System.Diagnostics.Debug.WriteLine("roam: off to break a husk");
                _trailLeft = 0;                         // no trail of new husks on the way to tidy up
                _wanderAt = double.PositiveInfinity;
                // Not settled on arrival: the next check moves it on to a plain spot if it broke one on a busy spot.
                PickTravel();
                return;
            }
        }

        // The monitor the cursor is on, if not this one: where the user is looking.
        int cursorArea = Field.Areas.Count > 1 && Cursor is { } cu && Field.AreaFor(cu) is var ca && ca != home ? ca : -1;
        double crossChance = CrossWanderChance + (cursorArea >= 0 ? CrossToCursorBored * _boredom : 0);
        if (herePlain && Field.Areas.Count > 1 && _rng.NextDouble() < crossChance)
        {
            // Now and then a plain spot on another monitor instead, anywhere on it (not just the nearest,
            // as when escaping a busy spot). Mostly the cursor's monitor, so it turns up where the user is.
            bool toCursor = cursorArea >= 0 && _rng.NextDouble() < CrossToCursorShare;
            foreach (var c in Enumerable.Range(0, Field.Areas.Count).Where(k => toCursor ? k == cursorArea : k != home)
                         .SelectMany(k => RoamGrid(Field.Areas[k], search)).OrderBy(_ => _rng.Next()).Take(40))
            {
                if (Busy(c) > QuietLevel || !RoamToPlain(c, busyness)) continue;
                System.Diagnostics.Debug.WriteLine("roam: wandering to another monitor");
                _wanderAt = double.PositiveInfinity;
                _settleRectsOnArrival = layout.ToList();
                PickTravel();
                return;
            }
        }

        if (herePlain)
        {
            // Rested long enough: drift to another plain spot on this monitor, at random within a modest distance.
            foreach (var c in RoamGrid(Field.Areas[home], search)
                         .Where(c => Vector2.Distance(c, P) is >= WanderNear and <= WanderFar)
                         .OrderBy(_ => _rng.Next()))
            {
                if (Busy(c) > QuietLevel || !RoamToPlain(c, busyness)) continue;
                System.Diagnostics.Debug.WriteLine("roam: wandering");
                _wanderAt = double.PositiveInfinity;    // rescheduled when it settles there
                _settleRectsOnArrival = layout.ToList();
                PickTravel();
                return;
            }
            _wanderAt = double.PositiveInfinity;        // nowhere else to go: try again later
            Settle(layout.ToList());
            return;
        }

        // On a busy spot: the nearest plain one, this monitor first.
        foreach (float size in SearchSizes)
        {
            search = size;
            var candidates = Enumerable.Range(0, Field.Areas.Count)
                .SelectMany(k => RoamGrid(Field.Areas[k], size).Select(c => (c, away: k == home ? 0 : 1, d: Vector2.DistanceSquared(c, P))))
                .OrderBy(k => k.away).ThenBy(k => k.d);
            foreach (var (c, _, d) in candidates)
            {
                if (d < 1 || Busy(c) > QuietLevel || !RoamToPlain(c, busyness)) continue;
                // Settle on arrival: re-judging there would chase content that keeps changing.
                _settleRectsOnArrival = layout.ToList();
                _wanderAt = double.PositiveInfinity;    // a new stay starts there
                PickTravel();
                return;
            }
        }

        BeginEdgeStay(layout, clutter);                 // nothing plain anywhere
    }

    private void Settle(List<Rect> layout)
    {
        _settledAt = P;
        _settledRects = layout;
        _settledTime = _time;
        // Schedule the next wander once per stay: the periodic rechecks of a plain spot also land
        // here and must not keep pushing it back. Bored, it moves on sooner.
        if (double.IsPositiveInfinity(_wanderAt))
            _wanderAt = _time + Rand((float)WanderMin, (float)WanderMax) * (1.3f - 0.6f * _boredom);
#if DEBUG
        // Debug aid: DS_WANDER_GAP=<seconds> settled before wandering.
        if (double.TryParse(Environment.GetEnvironmentVariable("DS_WANDER_GAP"), out double gap)) _wanderAt = Math.Min(_wanderAt, _time + gap);
#endif
    }

    private static bool SameRects(List<Rect>? a, IReadOnlyList<Rect> b)
    {
        if (a == null || a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
            if (a[i] != b[i]) return false;
        return true;
    }

    /// <summary>Start drifting to <paramref name="target"/>; false if it can't be reached.</summary>
    private bool SetRoamTarget(Vector2 target, float speed = RoamSpeed)
    {
        var path = Field?.Route(P, target, BodyRadius);
        if (path == null) return false;
        EndDie();                                       // a new trip; a click's die trip starts again after this
        StopTravel();                                   // glides unless the caller says otherwise
        _roamPath.Clear();
        foreach (var w in path) _roamPath.Enqueue(w);
        _roamTarget = target;
        _roamSpeed = speed;
        _settleRectsOnArrival = null;
        _sizeOnArrival = null;
        _edgeBound = _edgePlaced = false;               // whatever this trip is for, it leaves the edge spot
        PlanTrail();
        System.Diagnostics.Debug.WriteLine($"roam: ({P.X:F0},{P.Y:F0}) -> ({target.X:F0},{target.Y:F0}) via {path.Count - 1} crossing(s)");
        return true;
    }

    private void CancelRoam()
    {
        StopTravel();
        _roamTarget = null;
        _roamPath.Clear();
        _settleRectsOnArrival = null;
        _sizeOnArrival = null;
        _edgeBound = false;
        _summoned = false;
    }

    private void UpdateRoam(float dt)
    {
        if (_roamTarget == null || _roamPath.Count == 0) return;
        // Falling onto a face as a die isn't a disturbance: it keeps gliding there meanwhile.
        if (!Calm && !_falling) { CancelRoam(); _visit = VisitPhase.None; return; }
        if (HasNews && CanStopTrip) { CancelRoam(); _visit = VisitPhase.None; return; }
        if (_travel == Travel.Vanish && UpdateVanish(dt)) return;

        var next = _roamPath.Peek();
        bool last = _roamPath.Count == 1;
        var d = next - P;
        float dist = d.Length();
        if (dist < 0.5f)
        {
            P = next;
            _roamPath.Dequeue();
            if (!last) return;
            StopTravel();
            _roamTarget = null;
            if (_edgeBound) { _edgeBound = false; _edgePlaced = true; }
            if (_settleRectsOnArrival != null)
            {
                Settle(_settleRectsOnArrival);
                _settleRectsOnArrival = null;
            }
            if (_sizeOnArrival is { } grown) { _sizeTarget = grown; _sizeOnArrival = null; }
            OnRoamArrived();
            return;
        }
        if (_travel == Travel.Tumble && UpdateTumble(dt, next)) return;
        if (_travel == Travel.Hop && UpdateHopTravel(dt, next)) return;

        // Ease out near the end; roll slightly in the travel direction.
        float speed = last ? MathF.Min(_roamSpeed, dist * 2.5f + 5) : _roamSpeed;
        var dir = d / dist;
        var np = P + dir * MathF.Min(speed * dt, dist);
        // If a wall would push it off the path, give up rather than fight the wall every frame.
        if (Field != null && Vector2.DistanceSquared(Field.Confine(np, BodyRadius).p, np) > 0.25f)
        {
            System.Diagnostics.Debug.WriteLine("roam: blocked, giving up");
            CancelRoam();
            _visit = VisitPhase.None;
            return;
        }
        P = np;
        if (_diceLanding)
        {
            // As a die: tumble until it slows, then hand the spin over to gravity, which drops it onto
            // a face while it glides the rest of the way.
            if (_falling) return;
            var tumble = DiceRoll(dir, speed);
            if (tumble.Length() < SettleSpin) { W = tumble; _falling = true; return; }
            Q = Integrate(Q, tumble, dt);
            return;
        }
        if (DieWanted || _travel != Travel.Glide) return;   // landed as a die on the way: lies still; tumbling or hopping: stays square
        if (Fleeing) return;                                // running off: keeps its face (and look back) to the viewer
        // Roll in the travel direction, capped so a fast trip doesn't turn into a blur.
        var roll = new Vector3(dir.Y, -dir.X, 0) * MathF.Min(speed * 0.01f, 3f);
        Q = Integrate(Q, roll, dt);
    }

    /// <summary>
    /// One frame of a vanishing trip. Once gone it is put down at the destination, so when it has
    /// grown back (false) the caller finds it arrived.
    /// </summary>
    private bool UpdateVanish(float dt)
    {
        double before = _vanishT;
        _vanishT += dt;
        var up = -Down;
        if (_vanishT < VanishOut)
        {
            // A little swell, then away faster and faster, twirling up to a full turn.
            float p = (float)(_vanishT / VanishOut);
            _shrink = MathF.Max(VanishMin, (1 - p) * (1 - p) * (1 + 3 * p));
            _idleRot = Quaternion.CreateFromAxisAngle(up, MathF.Tau * p * p);
            return true;
        }
        if (before < VanishOut)
        {
            // Gone: straight to the destination.
            var end = _roamPath.Last();
            _roamPath.Clear();
            _roamPath.Enqueue(end);
            P = end;
            if (_sizeOnArrival is { } grown) { _size = _sizeTarget = grown; _sizeOnArrival = null; }   // pops up at it
            _shrink = VanishMin;
            _idleRot = Quaternion.Identity;
            if (_dodging && Cursor is { } c) FaceAt(c);   // pops up already turned to keep an eye on the cursor
        }
        double t = _vanishT - VanishOut - VanishGone;
        if (t < 0) return true;
        if (t < VanishIn)
        {
            // Back: pop up past full size and settle (an overshooting ease), unwinding the same way round.
            float p = (float)(t / VanishIn), q = p - 1;
            const float c = 1.70158f;
            _shrink = MathF.Max(VanishMin, 1 + (c + 1) * q * q * q + c * q * q);
            _idleRot = Quaternion.CreateFromAxisAngle(up, MathF.Tau * (1 - q * q));
            return true;
        }
        _shrink = 1;
        _idleRot = Quaternion.Identity;
        return false;
    }

    // Travel preference by trip length, in cube edges: short trips favour tumbling and hopping (a few
    // rolls or hops read well), long ones favour vanishing (dozens of rolls drag on). Glide stays at 1.
    private const float TravelShort = 5, TravelLong = 15;

    /// <summary>
    /// Pick how the trip just planned gets there: glide, tumble (only sitting square on a face), hop
    /// (only with room above) or vanish, weighted by the trip's length among those it can do.
    /// </summary>
    private void PickTravel()
    {
        float length = 0;
        var from = P;
        foreach (var w in _roamPath) { length += Vector2.Distance(from, w); from = w; }
        // 0 at or below TravelShort edges, 1 at or above TravelLong.
        float far = Math.Clamp((length / (Edge * _size) - TravelShort) / (TravelLong - TravelShort), 0, 1);

        var ways = new List<(Travel way, float weight)> { (Travel.Glide, 1) };
        if (_die == 0 && !_diceLanding) ways.Add((Travel.Vanish, 0.2f + 1.8f * far));
        bool square = _upright && _landed && _die == 0 && !_diceLanding && MathF.Abs(_pitch - RestPitch) < 1e-3f;
        if (square) ways.Add((Travel.Tumble, 2f - 1.8f * far));
        if (_die == 0 && !_diceLanding && HopHeadroom(P) >= 4) ways.Add((Travel.Hop, 1.5f - far));
        float pick = (float)_rng.NextDouble() * ways.Sum(w => w.weight);
        _travel = ways[^1].way;
        foreach (var (way, weight) in ways)
        {
            if (pick < weight) { _travel = way; break; }
            pick -= weight;
        }
#if DEBUG
        // Debug aid: DS_TRAVEL=<way> makes every trip that can go that way do so.
        if (Enum.TryParse(Environment.GetEnvironmentVariable("DS_TRAVEL"), out Travel forced) && ways.Any(w => w.way == forced)) _travel = forced;
#endif
        System.Diagnostics.Debug.WriteLine($"roam: {length / (Edge * _size):F0} edges -> {_travel}");
        _tumbleFirst = true;
        _tumbles = 0;
        _aimedAt = null;
        _tumbleT = _hopT = -1;
        _hopFirst = true;
        _vanishT = 0;
    }

    /// <summary>
    /// One frame of a tumbling trip toward waypoint <paramref name="to"/>. False when no roll gets it
    /// any closer: the caller glides the rest of the way there.
    /// </summary>
    private bool UpdateTumble(float dt, Vector2 to)
    {
        if (_tumbleT < 0)
        {
            if (AimTumble(dt, to)) return true;
            if (!NextTumble(to)) { _tumbles = 0; return false; }
            _tumbleT = 0;
        }
        _tumbleT += dt;
        float u = (float)Math.Min(1, _tumbleT / _tumbleDur);
        float a;
        if (_tumbleFirst) a = MathF.PI / 2 * MathF.Pow(u, 1.6f);   // from rest: slow to tip, falling faster
        else
        {
            // Carried over from the last roll: quick off the face, slowest balanced on the edge, quick down.
            // At pace its momentum carries it over the edge with less of a pause.
            float x = 2 * u - 1, pause = 0.6f - 0.35f * _tumblePace;
            a = MathF.PI / 4 * (1 + (1 - pause) * x + pause * x * x * x);
        }
        RollPose(a);
        if (u >= 1)
        {
            CommitRoll();
            _tumbleT = -1;
            _tumbleFirst = false;
            _tumbles++;
            _squashVel += TumbleThud * (1 - 0.5f * _tumblePace);    // landings closer together: softer, or they pile up
        }
        return true;
    }

    /// <summary>
    /// Before the first roll toward <paramref name="to"/>: turn about the vertical until the nearest side
    /// faces it along the desk. True while turning.
    /// </summary>
    private bool AimTumble(float dt, Vector2 to)
    {
        var up = -Down;
        if (_aimedAt != to)
        {
            // The way there on the desk, whose depth shows foreshortened on screen.
            var d = to - P;
            var depth = Vector3.Cross(up, Vector3.UnitX);
            var way = Vector3.Normalize(Vector3.UnitX * d.X + depth * (d.Y / depth.Y));
            float step = new Vector2(way.X, way.Y).Length() * Edge * _size;
            if (d.Length() <= step / 2) return false;       // no roll gets it closer: not worth turning for
            _aimedAt = to;
            _aimAngle = MathF.PI;
            foreach (var axis in Axes)
            {
                var n = Vector3.Transform(axis, Q);
                if (MathF.Abs(Vector3.Dot(n, up)) > 0.5f) continue;    // top or bottom
                float a = MathF.Atan2(Vector3.Dot(Vector3.Cross(n, way), up), Vector3.Dot(n, way));
                if (MathF.Abs(a) < MathF.Abs(_aimAngle)) _aimAngle = a;
            }
            _aimT = 0;
            _aimDur = MathF.Abs(_aimAngle) < 0.01f ? 0 : AimTime + AimTimePerRad * MathF.Abs(_aimAngle);
        }
        if (_aimT >= _aimDur) return false;
        float before = Smooth(0, 1, _aimT / _aimDur);
        _aimT = MathF.Min(_aimDur, _aimT + dt);
        float turn = _aimAngle * (Smooth(0, 1, _aimT / _aimDur) - before);
        Q = Quaternion.Normalize(Quaternion.Concatenate(Q, Quaternion.CreateFromAxisAngle(up, turn)));
        return true;
    }

    /// <summary>Set up the next roll toward <paramref name="to"/>; false if none gets it any closer.</summary>
    private bool NextTumble(Vector2 to)
    {
        if (TumbleFrom(P, to) is not { } next) return false;
        _rollAlong = next.along;
        _rollAxis = Vector3.Cross(-Down, next.along);   // turning about this tips the top toward _rollAlong
        // Rolls still to come after this one, as far as they matter. A roll leaves the cube square on the
        // same grid, so the later ones can be picked with the pose it has now.
        int left = 0;
        for (var at = next.land; left < Math.Min(_tumbles, TumbleRamp) && TumbleFrom(at, to) is { } later; at = later.land) left++;
        double dur = Math.Max(TumbleFastest, TumbleStep * Math.Pow(TumbleGain, Math.Min(_tumbles, left)));
        _tumblePace = _tumbleFirst ? 0 : (float)((TumbleStep - dur) / (TumbleStep - TumbleFastest));
        _tumbleDur = _tumbleFirst ? TumbleFirst : dur;
        return true;
    }

    /// <summary>
    /// The roll to make from <paramref name="from"/>: of the four ways the side faces point (along the
    /// desk), the one landing nearest <paramref name="to"/>, if it lands closer than now and clear of the
    /// screen edges.
    /// </summary>
    private (Vector3 along, Vector2 land)? TumbleFrom(Vector2 from, Vector2 to)
    {
        if (Field == null) return null;
        var up = -Down;
        float step = Edge * _size, best = Vector2.Distance(from, to);
        (Vector3, Vector2)? pick = null;
        foreach (var axis in Axes)
        {
            var n = Vector3.Transform(axis, Q);
            if (MathF.Abs(Vector3.Dot(n, up)) > 0.5f) continue;    // top or bottom
            n = Vector3.Normalize(n - up * Vector3.Dot(n, up));
            var land = from + new Vector2(n.X, n.Y) * step;
            float d = Vector2.Distance(land, to);
            if (d >= best || Vector2.DistanceSquared(Field.Confine(land, BodyRadius).p, land) > 0.25f) continue;
            best = d;
            pick = (n, land);
        }
        return pick;
    }

    /// <summary>How far it can rise at <paramref name="at"/> before its top meets the top of the screen.</summary>
    private float HopHeadroom(Vector2 at) =>
        Field == null ? 0 : at.Y - BodyRadius - (float)Field.Areas[Field.AreaFor(at)].Top;

    /// <summary>
    /// One frame of a hopping trip toward waypoint <paramref name="to"/>. False when it can't hop there
    /// (a wall in the way): the caller glides instead, which gives up at the wall.
    /// </summary>
    private bool UpdateHopTravel(float dt, Vector2 to)
    {
        if (_hopT < 0)
        {
            if (!NextHop(to)) { FoldActSquash(); return false; }
            _hopT = 0;
        }
        _hopT += dt;
        float crouch = (float)(_hopFirst ? HopCrouchFirst : HopCrouch);
        float t = (float)_hopT;
        if (t < crouch)
        {
            // Crouch, then spring: squash down (deeper from rest, or still absorbing the last landing),
            // and come out of it already stretching upward.
            float p = t / crouch;
            float depth = _hopFirst ? 0.16f : 0.12f;
            _actSquash = depth * MathF.Sin(MathF.PI * MathF.Pow(p, 0.7f)) - 0.09f * Smooth(0.6f, 1, p);
            _idleOff = Vector2.Zero;
            _idleRot = Quaternion.CreateFromAxisAngle(_hopAxis, -0.06f * MathF.Sin(MathF.PI * p));  // a little wind-up back
            return true;
        }
        float u = MathF.Min(1, (t - crouch) / (float)_hopDur);
        // Along the ground at an even pace (the body is really there, for the walls and the cursor);
        // the rise is a display offset like an idle hop's. Stretched while fast (leaving, landing),
        // round at the top; leaning into the hop on the way up, level again to land.
        P = Vector2.Lerp(_hopFrom, _hopTo, u);
        _idleOff = new Vector2(0, -_hopArc * 4 * u * (1 - u));
        _actSquash = -0.09f * MathF.Pow(MathF.Abs(1 - 2 * u), 1.5f);
        float lean = 0.22f * MathF.Sin(MathF.PI * MathF.Min(1, u * 1.15f));
        _idleRot = Quaternion.CreateFromAxisAngle(_hopAxis, lean);
        if (u >= 1)
        {
            _idleOff = Vector2.Zero;
            _idleRot = Quaternion.Identity;
            _hopT = -1;
            _hopFirst = false;
            // Land: the stretch goes to the spring with a thump; the next hop's crouch takes it from there.
            FoldActSquash();
            _squashVel += HopThud * (0.7f + 0.3f * _hopArc / (HopRise * Edge * _size));
        }
        return true;
    }

    /// <summary>
    /// Aim the next hop straight at <paramref name="to"/>: a full hop, or all the way there when what
    /// would be left after it is short. False if it would land against a screen edge.
    /// </summary>
    private bool NextHop(Vector2 to)
    {
        if (Field == null) return false;
        float full = HopLength * Edge * _size;
        var d = to - P;
        float dist = d.Length();
        if (dist < 0.5f) return false;
        float len = dist <= full * 1.4f ? dist : full;
        var land = P + d / dist * len;
        if (Vector2.DistanceSquared(Field.Confine(land, BodyRadius).p, land) > 0.25f) return false;
        _hopFrom = P;
        _hopTo = land;
        // Each hop a little higher or lower than the last; a higher one stays up longer, as it would.
        float k = MathF.Min(1, len / full);
        float rise = HopRise * Edge * _size * (0.5f + 0.5f * k) * Rand(0.8f, 1.15f);
        _hopArc = MathF.Max(0, MathF.Min(rise, MathF.Min(HopHeadroom(P), HopHeadroom(land))));
        _hopDur = HopTime * (0.6f + 0.4f * k) * MathF.Sqrt(MathF.Max(0.3f, _hopArc / (HopRise * Edge * _size)));
        // Lean about the axis lying on the desk across the way it goes, so the top tips forward.
        var up = -Down;
        var along = new Vector3(d / dist, 0);
        along -= up * Vector3.Dot(along, up);
        _hopAxis = along.LengthSquared() > 1e-6f ? Vector3.Normalize(Vector3.Cross(up, Vector3.Normalize(along))) : Vector3.UnitZ;
        return true;
    }

    /// <summary>
    /// The trip is over (arrived, disturbed or sent elsewhere); the next one glides unless told otherwise.
    /// A roll or hop under way becomes the real pose so nothing jumps. After tumbling, the face now on the
    /// floor is its bottom, the eyes moving to the new front.
    /// </summary>
    private void StopTravel()
    {
        var was = _travel;
        _travel = Travel.Glide;
        if (was == Travel.Glide) return;
        _tumbleT = _hopT = -1;
        P += _idleOff;
        Q = Quaternion.Normalize(Quaternion.Concatenate(Q, _idleRot));
        _idleOff = Vector2.Zero;
        _idleRot = Quaternion.Identity;
        FoldActSquash();
        if (was != Travel.Tumble) return;
        _upright = false; _haveHeading = false;
        ChooseBase();
    }

    // ---------------------------------------------------------------- visits

    private void UpdateVisit(double dt)
    {
        switch (_visit)
        {
            case VisitPhase.None:
                if (!Calm || _roamTarget != null || _act != IdleAct.None || _sleep > 0 || _sleepWanted || Talking || HasNews || Hushed || Field == null || Wariness > 0) return;
                _visitWait -= dt * (0.5 + 1.5 * _boredom); // bored: comes looking for the user sooner
#if DEBUG
                // Debug aid: DS_VISIT_GAP=<seconds> between visits.
                if (double.TryParse(Environment.GetEnvironmentVariable("DS_VISIT_GAP"), out double gap)) _visitWait = Math.Min(_visitWait, gap);
#endif
                if (_visitWait > 0) return;
                if (Cursor is not { } c) return;
                _visitWait = Rand(180, 480);
                if (_field!.AreaFor(c) != _field.AreaFor(P) || Vector2.Distance(c, P) < VisitMinDistance) return;   // every monitor: the home-only field puts the cursor on its own
                if (HeadFor(c)) { _visit = VisitPhase.Going; PickTravel(); }
                break;

            case VisitPhase.Going:
                // Follow a moving cursor (gliding from then on); give up only if it leaves this monitor.
                // A roll, hop or vanish under way finishes first.
                if (!CanStopTrip) break;
                if (Cursor is not { } g || _field == null || _field.AreaFor(g) != _field.AreaFor(P)) { LeaveVisit(); break; }
                if (Vector2.Distance(g, P) <= VisitGap + 5) { CancelRoam(); OnRoamArrived(); break; } // it came to us
                if (Vector2.Distance(g, _visitCursor) > 30 && !HeadFor(g)) LeaveVisit();
                break;

            case VisitPhase.Staying:
                if (CursorWandered()) { LeaveVisit(); break; }
                _visitStay -= dt;
                if (_visitStay <= 0 && _act == IdleAct.None && !Talking && !HasNews) LeaveVisit();
                break;
        }
    }

    /// <summary>Head for a spot beside the cursor, on the side we come from, never on top of it.</summary>
    private bool HeadFor(Vector2 cursor)
    {
        _visitCursor = cursor;
        var spot = Field!.Confine(cursor + Vector2.Normalize(P - cursor) * VisitGap, BodyRadius).p;
        return SetRoamTarget(spot, VisitSpeed);
    }

    /// <summary>While staying: the cursor moved well away from us, so the user got busy.</summary>
    private bool CursorWandered()
    {
        if (Cursor is not { } c) return true;
        return Vector2.Distance(c, _visitCursor) > 120 &&
               Vector2.Distance(c, P) > Vector2.Distance(_visitCursor, P);
    }

    /// <summary>The visit is over: wander off to a new spot on the next roam check.</summary>
    private void LeaveVisit()
    {
        if (_roamTarget != null) CancelRoam();
        _visit = VisitPhase.None;
        _leftVisit = true;
        _leftVisitAt = _time;
        _wanderAt = _time;
    }

    private void OnRoamArrived()
    {
        if (_summoned)
        {
            _summoned = false;
            StartAct(IdleAct.Hop);                      // here I am
            return;
        }
        if (_visit == VisitPhase.Going)
        {
            Played(0.4f); // company counts
            _visit = VisitPhase.Staying;
            _visitStay = VisitStayTime;
            StartAct(_rng.Next(2) == 0 ? IdleAct.Hop : IdleAct.Spin); // say hello
        }
    }

    /// <summary>Count down a glance (at a new window or a peek at the cursor); drop it once disturbed or asleep.</summary>
    private void UpdateLook(float dt)
    {
        if (_glance > 0) _glance -= dt;
        if (!Calm || _sleep > 0 || _sleepWanted) _glance = 0;
    }

    /// <summary>
    /// Damped spring for the liquid surface tilt. The cube's change in velocity kicks the surface
    /// toward the push (the liquid lags behind); spinning walls drag it along.
    /// Kicks use the velocity change, not raw acceleration, so one-frame impulses stay bounded.
    /// </summary>
    private void UpdateSlosh(float dt)
    {
        if (State != ToyState.Intact) { _sloshFrames = 0; _tilt = _tiltVel = Vector2.Zero; return; }
        if (dt < 1e-4f) return;

        var p = DisplayP;
        var v = _sloshFrames > 0 ? (p - _prevP) / dt : Vector2.Zero;
        // Breathing bobs don't stir the liquid: that would keep the asleep toy repainting at full rate.
        var dv = _sloshFrames > 1 && _sleep == 0 ? v - _prevV : Vector2.Zero;
        _prevP = p;
        _prevV = v;
        _sloshFrames = Math.Min(_sloshFrames + 1, 2);

        // Vertical jolts (bounces, hops) have no sideways direction; rock toward/away from the viewer instead.
        _tiltVel += new Vector2(dv.X, MathF.Abs(dv.Y) * Rand(-0.5f, 0.5f)) * SloshKick;
        var drag = new Vector2(W.Z, -W.X) * SloshDrag;
        UpdateStir(dt);
        _tiltVel += (drag + _sloshPush + _stirPush - SloshStiffness * _tilt - SloshDamping * _tiltVel) * dt;
        _tilt += _tiltVel * dt;

        if (_tilt.Length() > MaxTilt)
        {
            _tilt = Vector2.Normalize(_tilt) * MaxTilt;
            _tiltVel *= 0.5f;
        }
        if (_tilt.LengthSquared() < 1e-5f && _tiltVel.LengthSquared() < 1e-5f)
            _tilt = _tiltVel = Vector2.Zero;
    }

    /// <summary>
    /// The swirl's push for this frame, easing in over <see cref="StirRampUp"/>; when it stops the swirl
    /// settles by itself. Only while whole, at rest or held, and awake (nobody watches a dozing toy, nor
    /// one nodding off in the Doze act); during idle acts, wanders and drags it adds to the liquid's own
    /// motion. Not while flying free after a throw or a knock.
    /// </summary>
    private void UpdateStir(float dt)
    {
        _stirPush = Vector2.Zero;
        bool held = Dragging && State == ToyState.Intact;
        if (!(Stirring && (Calm || held) && !Dozing && _act != IdleAct.Doze))
        {
            _stirTime = 0;
            return;
        }
        if (_stirTime == 0) _stirDir = _rng.Next(2) == 0 ? -1 : 1;
        _stirTime += dt;
        float env = (float)Math.Min(1, _stirTime / StirRampUp);
        float a = _stirDir * SloshRate * (float)_stirTime;
        _stirPush = new Vector2(MathF.Cos(a), MathF.Sin(a)) * (StirPush * env);
    }

    /// <summary>Burst the liquid into drops, placed at random points inside the liquid solid.</summary>
    private void SpawnDrops(Vector2 push, float power)
    {
        if (LiquidSolid() is not var (_, up, o)) return;
        _dropWater = ShownWater;                        // the old water keeps its colour if the refill gets a new one
        var q = DisplayQ;
        var c = new Vector3(DisplayP, 0);
        int count = (int)MathF.Ceiling(MaxDrops * _level);
        var burst = new Burst();
        for (int tries = 0; tries < count * 20 && count > 0; tries++)
        {
            var body = new Vector3(Rand(-1, 1), Rand(-1, 1), Rand(-1, 1)) * (Edge / 2 * _size);
            var w = c + Vector3.Transform(body, q);
            if (Vector3.Dot(up, w - o) > 0) continue; // above the surface: not liquid
            var p = new Vector2(w.X, w.Y);
            var outward = p - DisplayP;
            outward = outward.LengthSquared() > 1e-4f ? Vector2.Normalize(outward) : new Vector2(Rand(-1, 1), -1);
            burst.Drops.Add(new Drop
            {
                Pos = p,
                Vel = Vel * 0.4f + push * 0.5f + outward * Rand(0.3f, 1.1f) * power * 0.8f
                      + new Vector2(Rand(-60, 60), Rand(-260, -60)), // a little upward splash
                R = Rand(0.9f, 2.2f) * MathF.Sqrt(_size),
                Life = Rand(0.8f, 1.4f),
            });
            count--;
        }
        AddBurst(burst);
    }

    private void UpdateDrops(List<Drop> drops, float dt)
    {
        for (int i = drops.Count - 1; i >= 0; i--)
        {
            var d = drops[i];
            d.Age += dt;
            if (d.Age >= d.Life) drops.RemoveAt(i);
            else StepDrop(d, dt);
        }
    }

    private void StepDrop(Drop d, float dt)
    {
        d.Vel.Y += DropGravity * dt;
        d.Vel *= MathF.Exp(-0.8f * dt);
        d.Pos += d.Vel * dt;
        if (_dropFloor is { } floor && d.Pos.Y > floor - d.R)
        {
            // Spilled on the desk: splat and slide, as on the screen's bottom edge.
            d.Pos.Y = floor - d.R;
            if (d.Vel.Y > 0) { d.Vel.Y *= -0.15f; d.Vel.X *= 0.6f; }
        }
        if (Field == null) return;
        var (p, nx, ny) = Field.Confine(d.Pos, d.R);
        d.Pos = p;
        // Drops barely bounce: they splat and slide.
        if (nx != 0) d.Vel.X = MathF.Abs(d.Vel.X) * nx * 0.2f;
        if (ny != 0) { d.Vel.Y = MathF.Abs(d.Vel.Y) * ny * 0.15f; d.Vel.X *= 0.6f; }
    }

    /// <summary>
    /// Doze off once the user is away and nothing else is going on; wake when they return or
    /// anything interrupts. Waking ends with a hop and an early visit to say hello.
    /// </summary>
    private void UpdateSleep(float dt)
    {
        if (State != ToyState.Intact || Dragging) _sleepWanted = false;
        else if (_userAway && !_sleepWanted && Calm && _act == IdleAct.None && _roamTarget == null &&
                 _visit == VisitPhase.None)
            _sleepWanted = true;

        float before = _sleep;
        _sleep = _sleepWanted
            ? MathF.Min(1, _sleep + dt / FallAsleepTime)
            : MathF.Max(0, _sleep - dt / WakeTime);
        if (before > 0 && _sleep == 0)
        {
            _sleepOff = Vector2.Zero;
            _sleepRot = Quaternion.Identity;
            if (Calm) StartAct(IdleAct.Stretch);
            _visitWait = Math.Min(_visitWait, Rand(2, 5));
            return;
        }
        if (_sleep == 0) { _breathRedraw = false; return; }

        // Breathing: only advanced (and redrawn) at a low rate once fully asleep.
        _breathTick += dt;
        _breathRedraw = false;
        if (SleepChanging || _breathTick >= BreathFrame)
        {
            _breathPhase = (_breathPhase + (float)_breathTick * 2 * MathF.PI / BreathPeriod) % (2 * MathF.PI);
            _breathTick = 0;
            _breathRedraw = !SleepChanging; // while changing, IsActive already redraws every frame
            float s = _sleep * _sleep * (3 - 2 * _sleep);
            float breath = MathF.Sin(_breathPhase) * s;
            // Droop forward (top toward the viewer), rising and sinking a little with each breath.
            _sleepRot = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.3f * s + 0.05f * breath);
            _sleepOff = new Vector2(0, 2f * s - 1.2f * breath);
        }
    }

    private void UpdateNod(float dt)
    {
        if (_nod == 0 && _nodVel == 0) return;
        _nodVel += (-NodStiffness * _nod - NodDamping * _nodVel) * dt;
        _nod = Math.Clamp(_nod + _nodVel * dt, -MaxNod, MaxNod);
        if (MathF.Abs(_nod) < 1e-3f && MathF.Abs(_nodVel) < 1e-2f) _nod = _nodVel = 0;
    }

    private static float Smooth(float a, float b, float x)
    {
        float t = Math.Clamp((x - a) / (b - a), 0, 1);
        return t * t * (3 - 2 * t);
    }

    // Drag proportional to speed, plus a steady friction that stops it outright at the end instead of a
    // long, barely visible drift (which would keep it redrawing at full rate for seconds).
    private const float SlideFriction = 40f;            // DIP/s per second
    private const float SpinFriction = 0.4f;            // rad/s per second

    private static Vector2 Damp(Vector2 v, float drag, float friction, float dt)
    {
        v *= MathF.Exp(-drag * dt);
        float speed = v.Length();
        return speed > 0 ? v * (MathF.Max(0, speed - friction * dt) / speed) : v;
    }

    private static Vector3 Damp(Vector3 v, float drag, float friction, float dt)
    {
        v *= MathF.Exp(-drag * dt);
        float speed = v.Length();
        return speed > 0 ? v * (MathF.Max(0, speed - friction * dt) / speed) : v;
    }

    private static Quaternion Integrate(Quaternion q, Vector3 w, float dt)
    {
        var wq = new Quaternion(w, 0);
        return Quaternion.Normalize(q + (wq * q) * (0.5f * dt));
    }

    private void CollideBody()
    {
        if (Field == null) return;
        var (p, nx, ny) = Field.Confine(P, BodyRadius);
        P = p;
        // Body velocity only comes from a throw or a click's knock, so every bounce here is the user's doing.
        float hit = MathF.Max(nx != 0 && Vel.X * nx < 0 ? MathF.Abs(Vel.X) : 0, ny != 0 && Vel.Y * ny < 0 ? MathF.Abs(Vel.Y) : 0);
        if (hit > 0) GlassSfx.Knock(hit, P.X);
        if (nx != 0 && Vel.X * nx < 0) { Impact(Vector2.UnitX, MathF.Abs(Vel.X)); HitGlass(new Vector2(-nx, 0), MathF.Abs(Vel.X)); Bounce(ref Vel.X, Vel.Y, 0.8f); }
        if (ny != 0 && Vel.Y * ny < 0) { Impact(Vector2.UnitY, MathF.Abs(Vel.Y)); HitGlass(new Vector2(0, -ny), MathF.Abs(Vel.Y)); Bounce(ref Vel.Y, Vel.X, 0.8f); }
    }

    private void Bounce(ref float normalV, float tangentV, float restitution)
    {
        float speed = MathF.Abs(normalV);
        normalV = -normalV * restitution;
        // Wall contact converts some tangential motion into tumbling.
        W += new Vector3(Rand(-1, 1), Rand(-1, 1), tangentV * 0.004f) * (speed / 600f);
        Impact(speed);
    }

    /// <summary>A loose piece's flight for one step.</summary>
    private void StepPiece(Shard s, float dt)
    {
        if (_onDesk) s.Vel += Down * (DeskGravity * dt);
        s.Vel *= MathF.Exp(-1.4f * dt);
        s.Spin *= MathF.Exp(-0.6f * dt);
        s.Pos += s.Vel * dt;
        s.Rot = Integrate(s.Rot, s.Spin, dt);
        if (_onDesk) CollideDesk(s, dt);
        CollideShard(s);
    }

    private void CollideShard(Shard s)
    {
        if (Field == null) return;
        float r = Edge * 0.136f * _size;                   // shard wall-collision radius, scales with cube size
        var (p, nx, ny) = Field.Confine(new Vector2(s.Pos.X, s.Pos.Y), r);
        s.Pos.X = p.X; s.Pos.Y = p.Y;
        if (nx != 0) s.Vel.X = MathF.Abs(s.Vel.X) * nx * 0.7f;
        if (ny != 0) s.Vel.Y = MathF.Abs(s.Vel.Y) * ny * 0.7f;
    }

    /// <summary>
    /// The desk under a die that broke as it landed: a piece reaching the plane is put back on it,
    /// keeps a little of its speed into it as a bounce, and slides to a stop with friction.
    /// </summary>
    private void CollideDesk(Shard s, float dt)
    {
        float r = Edge * 0.136f * _size;
        float into = Vector3.Dot(s.Pos - _deskPoint, Down) + r;   // > 0: through the desk
        if (into <= 0) return;
        s.Pos -= Down * into;
        float vn = Vector3.Dot(s.Vel, Down);
        if (vn > 0) s.Vel -= Down * (vn * (1 + DeskBounce));
        var along = s.Vel - Down * Vector3.Dot(s.Vel, Down);
        s.Vel -= along * (1 - MathF.Exp(-5f * dt));     // friction
        s.Spin *= MathF.Exp(-8f * dt);                  // stops tumbling once down
    }

    /// <summary>
    /// The accident: break on landing, gently (a crack, not a burst), the pieces falling onto the
    /// desk the die just landed on and the water spilling there too.
    /// </summary>
    private void BreakOnDesk()
    {
        float h = Edge / 2 * _size;
        var centre = new Vector3(P, 0);
        _deskPoint = centre + Down * h;                 // the middle of the bottom face
        // The drops stop where the desk plane crosses the screen plane (z = 0).
        Shatter(Vector2.Zero, 140, byUser: false, dropFloor: _deskPoint.Y - Down.Z * _deskPoint.Z / Down.Y);
        _onDesk = true;
        _vanishing = false;                             // an accident: it pulls itself together where it fell
        _keepBroken = _idleToss;                        // nobody saw it fall: it lies there until found
        foreach (var s in _shards) s.Vel += -Down * Rand(30, 120);  // a little hop up off the desk
    }

    private void Impact(float speed)
    {
        if (speed < 200) return;
        _flash = Math.Max(_flash, Math.Min(1, speed / 3000));
        if (speed > BreakSpeed && State == ToyState.Intact) Shatter(Vector2.Zero, 500);
    }

    private void SetState(ToyState s)
    {
        State = s;
        _stateTime = 0;
        _areaStale = true;
        _piecesStill = false;
        _keepBroken = false;                            // set again by the break that wants it
        _morph = false;                                 // likewise the rearrange
        if (s != ToyState.Reforming) _eyesFloat = false;    // ...whose eyes stay up until it is whole
        _foundAt = -1;
    }

    /// <summary>
    /// Lying in pieces until found. Once everything has come to rest the pieces freeze (no physics, no
    /// redraws). The cursor coming near one makes them jump, and a moment later pull back together.
    /// </summary>
    private void UpdateKeptBroken()
    {
        if (_foundAt >= 0)
        {
            if (_stateTime - _foundAt >= FoundStart) BeginReform();
            return;
        }
        // Nobody came: don't leave it lying there for whoever comes back much later.
        if (_stateTime >= KeepBrokenMax) { BeginReform(); return; }
        if (Cursor is { } c)
        {
            float r2 = (FoundRange * _size) * (FoundRange * _size);
            foreach (var s in _shards)
            {
                if (Vector2.DistanceSquared(c, new Vector2(s.Pos.X, s.Pos.Y)) > r2) continue;
                // Found: a startled little jump off the desk, all at once.
                _piecesStill = false;
                _foundAt = _stateTime;
                foreach (var p in _shards)
                {
                    p.Vel += -Down * Rand(60, 130);
                    p.Spin += new Vector3(Rand(-1, 1), Rand(-1, 1), Rand(-1, 1)) * Rand(2, 6);
                }
                return;
            }
        }
        if (_piecesStill || _stateTime < DeskBrokenTime || Dripping) return;
        foreach (var s in _shards)
            if (s.Vel.LengthSquared() > 4 || s.Spin.LengthSquared() > 0.04f) return;
        foreach (var s in _shards) { s.Vel = Vector3.Zero; s.Spin = Vector3.Zero; }
        _piecesStill = true;
    }

    private float Rand(float a, float b) => a + (float)_rng.NextDouble() * (b - a);

    // ---------------------------------------------------------------- interaction

    /// <summary>Break into shards. <paramref name="push"/> biases the burst direction; <paramref name="byUser"/> counts toward wariness.</summary>
    public void Shatter(Vector2 push, float power, bool byUser = true, float? dropFloor = null)
    {
        if (State != ToyState.Intact) return;
        if (byUser) NoteBreak();
        GlassSfx.Shatter(power + push.Length(), P, push);
        Interrupt();
        _onDesk = false;
        _dropFloor = dropFloor;
        SpawnDrops(push, power); // before the state change: the liquid is only defined while whole
        _spilled = true;
        SetState(ToyState.Shattered);
        _hueIndex = (_hueIndex + 1) % Tints.Length;
        _flash = 1;
        _level = 0; // the liquid is gone with the glass; it refills once whole again
        _vanishing = _rng.NextDouble() < VanishChance;
        _fadeStart = FadeStart;
        if (_vanishing) _reappearAt = FadeStart + FadeTime + Rand((float)GoneMin, (float)GoneMax);

        var q = DisplayQ;
        foreach (var s in _shards)
        {
            s.Pos = Target(s);
            s.Rot = q;
            var outward = Vector3.Normalize(Vector3.Transform(s.C, q));
            s.Vel = new Vector3(Vel * 0.4f + push, 0) + outward * Rand(0.6f, 1.4f) * power;
            s.Spin = new Vector3(Rand(-1, 1), Rand(-1, 1), Rand(-1, 1)) * Rand(4, 14);
        }
        Vel *= 0.3f;
    }

    /// <summary>
    /// The instant reaction to a click, before the knock that follows it (which waits to rule out a
    /// double-click): squashed along the push, without moving yet.
    /// </summary>
    public void Flinch(Vector2 at)
    {
        var off = P - at;
        Squash(off.LengthSquared() > 1 ? off : new Vector2(0, -1), 2.5f);
    }

    /// <summary>
    /// A click: glide off to another plain spot 150 to 600 DIPs away on this monitor, preferring the
    /// side away from the cursor; if none, just away from the cursor a little. It settles there.
    /// </summary>
    /// <param name="layout">Window rects, remembered for the settle (see <see cref="PlanRoam"/>).</param>
    /// <param name="busyness">Same probe as <see cref="PlanRoam"/>, but answering from a single capture.</param>
    public void MoveAwayFrom(Vector2 cursor, IReadOnlyList<Rect> layout, Func<Vector2, float, float> busyness)
    {
        const float Near = 150, Far = 600, Speed = 400;
        if (Field == null) return;
        if (DodgeClick(cursor))                         // wary: runs off instead of rolling away
        {
            _edgeBound = _edgeStay;
            return;
        }
        Interrupt();
        EndDie();                                       // starts again below if it rolls off
        Vel = Vector2.Zero;
        W = Vector3.Zero;
        var away = P - cursor;
        away = away.LengthSquared() > 1 ? Vector2.Normalize(away) : new Vector2(0, -1);
        float m = Radius * SearchSize + 6, pad = Radius * SearchSize + 4;
        var a = Field.Areas[Field.AreaFor(P)];

        var options = new List<(Vector2 c, bool ahead)>();
        for (float y = (float)a.Top + m; y <= (float)a.Bottom - m; y += RoamStep)
            for (float x = (float)a.Left + m; x <= (float)a.Right - m; x += RoamStep)
            {
                var c = new Vector2(x, y);
                float d = Vector2.Distance(c, P);
                if (d >= Near && d <= Far) options.Add((c, Vector2.Dot(c - P, away) > 0));
            }
        foreach (var (c, _) in options.OrderBy(o => o.ahead ? 0 : 1).ThenBy(_ => _rng.Next()))
        {
            float busy = busyness(c, pad);
            if (float.IsNaN(busy) || busy > QuietLevel || !RoamToPlain(c, busyness, Speed)) continue;
            _settleRectsOnArrival = layout.ToList();
            _edgeBound = _edgeStay;                     // sent away from its spot at the edge: it stays there now, not back
            _wanderAt = double.PositiveInfinity;        // a new stay starts there
            StartDiceRoll();
            return;
        }
        // Nothing plain in reach: just step away from the cursor.
        if (SetRoamTarget(Field.Confine(P + away * Near, BodyRadius).p, Speed))
        {
            _edgeBound = _edgeStay;
            StartDiceRoll();
        }
        else TossDie();                                 // nowhere to go: roll the die where it stands
    }

    /// <summary>
    /// Exit: burst apart and fade away for good, or, whole and free to, shrink away (<see cref="PopOut"/>),
    /// either as likely (<see cref="Left"/> turns true once nothing is visible). A shape already in pieces
    /// or still assembling just scatters from where its pieces are.
    /// </summary>
    public void Leave()
    {
        if (_leaving) return;
        CrumbleAllHusks();
        if (State == ToyState.Intact && !Dragging && _pop == Pop.None && _rng.Next(2) == 0)
        {
            PopOut();
            _leaving = true;
            return;
        }
        if (State == ToyState.Intact) Shatter(Vector2.Zero, 500, byUser: false);
        else
        {
            Interrupt();
            foreach (var s in _shards)
            {
                var outward = new Vector3(s.Pos.X - P.X, s.Pos.Y - P.Y, s.Pos.Z);
                if (outward.LengthSquared() < 1) outward = new Vector3(Rand(-1, 1), Rand(-1, 1), 0);
                s.Vel = Vector3.Normalize(outward) * Rand(150, 350);
                s.Spin = new Vector3(Rand(-1, 1), Rand(-1, 1), Rand(-1, 1)) * Rand(4, 14);
            }
            SetState(ToyState.Shattered);
        }
        _leaving = true;
        _vanishing = true;
        _fadeStart = 0.4;
        _reappearAt = double.MaxValue;
    }

    /// <summary>A click: knock the shape away from the click point.</summary>
    public void Poke(Vector2 at)
    {
        if (_leaving) return;
        if (State != ToyState.Intact)
        {
            // Clicking a broken shape pulls it back together; don't restart a reform in progress.
            if (State == ToyState.Shattered) BeginReform();
            return;
        }
        Interrupt();

        var off = P - at;
        var dir = off.LengthSquared() > 1 ? Vector2.Normalize(off) : new Vector2(Rand(-1, 1), -1);
        Vel += dir * 1900;
        Squash(dir, 3f);                                // flattened along the push
        // Off-center hits spin it; everything tumbles a bit.
        float torque = (at.X - P.X) * dir.Y - (at.Y - P.Y) * dir.X;
        W += new Vector3(Rand(-3, 3), Rand(-3, 3), -torque * 0.25f);
        _flash = Math.Max(_flash, 0.5);
    }

    // ---------------------------------------------------------------- rendering

    /// <summary>Whether a point (scene DIPs) is on the shape or one of its pieces: where clicks are caught.</summary>
    public bool HitTest(Vector2 p)
    {
        if (State == ToyState.Intact) return Vector2.Distance(p, DisplayP) < BodyRadius * _shrink;
        if (_shardFade < 0.5f) return false;            // mostly faded: nothing left to click
        float r = Edge * 0.3f * _size;
        foreach (var s in _shards)
            if (Vector2.DistanceSquared(p, new Vector2(s.Pos.X, s.Pos.Y)) < r * r) return true;
        return false;
    }

    public void Draw(Renderer r)
    {
        var tint = Tints[_hueIndex];
        float flash = MathF.Max((float)_flash, _beacon);

        // Asleep: dimmed.
        r.Opacity = (1 - 0.45f * _sleep) * _shardFade;

        // CPU glow behind the shape (not while the pieces are scattered).
        if (_glow > 0.005f && State != ToyState.Shattered)
            r.Glow(DisplayP, GlowRadius * _size * MathF.Min(_shrink, 1), GlowColor, GlowAlpha * _glow);

        var polys = _shards.Select(s =>
        {
            var w = new Vector3[3];
            for (int i = 0; i < 3; i++)
                w[i] = s.Pos + Vector3.Transform((s.V[i] - s.C) * _size, s.Rot);
            var n = Vector3.Transform(s.N, s.Rot);
            return (s, w, n, z: (w[0].Z + w[1].Z + w[2].Z) / 3);
        });

        var liquid = LiquidPolys();
        // Whole and convex: every back face is behind every front face, so draw
        // back glass, then the liquid, then front glass.
        polys = liquid.Count > 0 ? polys.OrderBy(t => t.n.Z > 0).ThenBy(t => t.z) : polys.OrderBy(t => t.z);
        bool liquidDrawn = liquid.Count == 0;

        bool broken = State != ToyState.Intact;
        float lineScale = MathF.Sqrt(_size * _shrink);
        var deform = broken ? Matrix3x2.Identity : Deform();
        var centre = DisplayP;
        Vector3 Shape(Vector3 v)
        {
            var d = Vector2.Transform(new Vector2(v.X - centre.X, v.Y - centre.Y), deform);
            return new Vector3(centre.X + d.X, centre.Y + d.Y, v.Z);
        }
        if (!deform.IsIdentity)
        {
            polys = polys.Select(t => (t.s, t.w.Select(Shape).ToArray(), t.n, t.z)).ToList();
            liquid = liquid.Select(l => (l.Pts.Select(Shape).ToArray(), l.N, l.Cap)).ToList();
        }
        var drawn = polys.ToList();

        // Edges warm from white toward the glow colour with load: the halo alone fades into light backgrounds.
        // Only halfway: on white the edges go from barely visible to drawn, so a full shift glares.
        float warm = State != ToyState.Shattered ? _glow * 0.5f : 0;
        var edgeColor = new Rgb(
            (byte)(White.R + (GlowColor.R - White.R) * warm),
            (byte)(White.G + (GlowColor.G - White.G) * warm),
            (byte)(White.B + (GlowColor.B - White.B) * warm));

        // A soft dark rim around the outline, under the glass. The pieces get a thinner, fainter one:
        // so many small outlines at full strength turn into dark clutter, and none at all would make
        // the shape visibly change look the moment it breaks.
        if (broken) foreach (var t in drawn) r.Rim(Hull.Of(t.w), lineScale * ShardRimWidth, ShardRimAlpha);
        else r.Rim(Hull.Of(drawn.SelectMany(t => t.w)), lineScale, 1 - 0.8f * _blendAmt);
        DrawCracks(r, Shape, edgeColor, lineScale, front: false);   // under the liquid and the front glass

        foreach (var (s, w, n, _) in drawn)
        {
            bool front = n.Z > 0;
            if (front && !liquidDrawn)
            {
                DrawLiquid(r, liquid);
                DrawFizz(r, Shape);
                liquidDrawn = true;
            }
            float diffuse = MathF.Max(0, Vector3.Dot(n, Light));
            float spec = front ? MathF.Pow(MathF.Max(0, Vector3.Dot(n, HalfVec)), 24) : 0;
            if (front && _glint > 0)
            {
                // A highlight sweeping left to right across the glass.
                var g = Vector3.Normalize(new Vector3(_glintX * 1.2f, -0.2f, 1));
                spec += _glint * 0.9f * MathF.Pow(MathF.Max(0, Vector3.Dot(n, g)), 12);
            }

            float fillA = (front ? 0.12f + 0.28f * diffuse : 0.07f) + flash * 0.25f;
            r.FillPolygon(w, _blendAmt > 0 ? Lerp(Shade(tint, 0.15f + 0.6f * diffuse + spec), _blendTo, _blendAmt)
                                           : Shade(tint, 0.15f + 0.6f * diffuse + spec), fillA);

            // Edges one segment at a time: joined outlines would spike at thin angles.
            float edgeA = (front ? 0.85f : 0.3f) + flash * 0.15f;
            r.Dotted = _blendAmt > 0.5f;                // hidden (it thinks): the outline goes dotted
            for (int i = 0; i < 3; i++)
            {
                if (s.Edge[i]) r.Line(w[i], w[(i + 1) % 3], edgeColor, edgeA, (front ? 1.2f : 0.8f) * lineScale);
                else if (broken) r.Line(w[i], w[(i + 1) % 3], edgeColor, edgeA * 0.4f, 0.6f * lineScale);
            }
            r.Dotted = false;
        }
        if (!liquidDrawn)
        {
            DrawLiquid(r, liquid);
            DrawFizz(r, Shape);
        }
        DrawCracks(r, Shape, edgeColor, lineScale, front: true);
        if ((!broken || _eyesFloat) && !HideEyes) DrawEyes(r, deform);
        if (!broken && _die > 0) DrawPips(r, deform);
        DrawBubbles(r);
        r.Opacity = 1;
        DrawSlingArrow(r);
    }

    private static readonly Rgb White = new(255, 255, 255);
    private const float ShardRimWidth = 0.6f, ShardRimAlpha = 0.4f;   // the pieces' rim, relative to the whole shape's

    /// <summary>Each drop is a short round-capped streak along its motion, fading at the end of its life.</summary>
    private void DrawDrops(Renderer r, List<Drop> drops)
    {
        foreach (var d in drops)
        {
            float fade = Math.Clamp((d.Life - d.Age) / 0.4f, 0, 1);
            // Match the liquid's front faces inside the cube, not a highlight.
            r.Line(new Vector3(d.Pos, 0), new Vector3(d.Tail, 0), Shade(_dropWater, 0.7f), (OpaqueWater ? 1 : 0.45f) * fade, d.R * 2, roundCaps: true);
        }
    }

    private void DrawLiquid(Renderer r, List<(Vector3[] Pts, Vector3 N, bool Cap)> liquid)
    {
        // Convex solid: back faces first, then front faces.
        foreach (var (pts, n, cap) in liquid.OrderBy(l => l.N.Z > 0))
        {
            bool front = n.Z > 0;
            float diffuse = MathF.Max(0, Vector3.Dot(n, Light));
            float spec = front ? MathF.Pow(MathF.Max(0, Vector3.Dot(n, HalfVec)), 16) : 0;
            float alpha = OpaqueWater ? 1 : cap ? 0.5f + 0.3f * spec : front ? 0.35f + 0.15f * diffuse : 0.2f;
            r.FillPolygon(pts, Shade(ShownWater, Flatten((cap ? 0.75f : 0.45f) + 0.5f * diffuse + spec)), alpha);
            if (cap) r.OutlinePolygon(pts, White, 0.55f, 0.6f);
        }
    }

    // ---------------------------------------------------------------- liquid geometry

    /// <summary>
    /// The liquid solid for the current pose: the cube clipped below a plane whose height is
    /// solved so the clipped volume matches the fill level. World-space polygons with outward
    /// normals; empty when no liquid shows.
    /// </summary>
    private List<(Vector3[] Pts, Vector3 N, bool Cap)> LiquidPolys()
    {
        var result = new List<(Vector3[], Vector3, bool)>();
        if (LiquidSolid() is not var (faces, up, o)) return result;

        var cut = new List<Vector3>();
        foreach (var (n, quad) in faces)
        {
            var poly = ClipBelow(quad, up, o, cut);
            if (poly.Count >= 3) result.Add((poly.ToArray(), n, false));
        }
        var surface = OrderOnPlane(cut, up);
        if (surface.Length >= 3) result.Add((surface, up, true));
        return result;
    }

    /// <summary>
    /// World-space cube faces plus the liquid surface plane (normal <c>up</c> through <c>o</c>;
    /// liquid is where dot(up, p - o) &lt;= 0). Null when no liquid shows.
    /// </summary>
    private ((Vector3 N, Vector3[] Q)[] Faces, Vector3 Up, Vector3 O)? LiquidSolid()
    {
        if (State != ToyState.Intact || _level < 0.005f) return null;

        var q = DisplayQ;
        var c = new Vector3(DisplayP, 0);
        var faces = Faces.Select(f => (N: Vector3.Transform(f.N, q),
                                       Q: f.Q.Select(v => c + Vector3.Transform(v * _size, q)).ToArray())).ToArray();
        var up = Vector3.Normalize(new Vector3(_tilt.X, -1, _tilt.Y + ViewTilt));

        // Clipped volume grows monotonically with the plane height: bisect for the target.
        float reach = faces.SelectMany(f => f.Q).Max(v => MathF.Abs(Vector3.Dot(up, v - c)));
        float edge = Edge * _size;
        float target = Math.Clamp(_level, 0, 1) * edge * edge * edge;
        float lo = -reach, hi = reach;
        for (int i = 0; i < 20; i++)
        {
            float mid = (lo + hi) / 2;
            if (ClippedVolume(faces, up, c + up * mid) < target) lo = mid; else hi = mid;
        }
        return (faces, up, c + up * ((lo + hi) / 2));
    }

    /// <summary>
    /// Volume of the cube below the plane through <paramref name="o"/>: sum of pyramids from
    /// <paramref name="o"/> to each clipped face. The cap lies in the plane, so it adds nothing.
    /// </summary>
    private static float ClippedVolume((Vector3 N, Vector3[] Q)[] faces, Vector3 up, Vector3 o)
    {
        float vol = 0;
        foreach (var (n, quad) in faces)
        {
            var p = ClipBelow(quad, up, o, null);
            if (p.Count < 3) continue;
            var area = Vector3.Zero;
            for (int i = 1; i < p.Count - 1; i++) area += Vector3.Cross(p[i] - p[0], p[i + 1] - p[0]);
            vol += Vector3.Dot(n, p[0] - o) * area.Length() / 6;
        }
        return vol;
    }

    /// <summary>Keep the part of a convex polygon below the plane; plane crossings go to <paramref name="cut"/>.</summary>
    private static List<Vector3> ClipBelow(Vector3[] poly, Vector3 up, Vector3 o, List<Vector3>? cut)
    {
        var r = new List<Vector3>(poly.Length + 1);
        for (int i = 0; i < poly.Length; i++)
        {
            var a = poly[i];
            var b = poly[(i + 1) % poly.Length];
            float da = Vector3.Dot(up, a - o), db = Vector3.Dot(up, b - o);
            if (da <= 0) r.Add(a);
            if ((da <= 0) != (db <= 0))
            {
                var x = Vector3.Lerp(a, b, da / (da - db));
                r.Add(x);
                cut?.Add(x);
            }
        }
        return r;
    }

    /// <summary>Deduplicate points lying in a plane and order them around their centroid.</summary>
    private static Vector3[] OrderOnPlane(List<Vector3> pts, Vector3 up)
    {
        var uniq = new List<Vector3>();
        foreach (var p in pts)
            if (!uniq.Any(u => Vector3.DistanceSquared(u, p) < 1e-4f)) uniq.Add(p);
        if (uniq.Count < 3) return Array.Empty<Vector3>();

        var m = uniq.Aggregate(Vector3.Zero, (s, p) => s + p) / uniq.Count;
        var e1 = Vector3.Normalize(Vector3.Cross(up, Vector3.UnitX));
        var e2 = Vector3.Cross(up, e1);
        return uniq.OrderBy(p => MathF.Atan2(Vector3.Dot(p - m, e2), Vector3.Dot(p - m, e1))).ToArray();
    }

    /// <summary>Lit colour: scaled by <paramref name="light"/>, washing toward white above 1.</summary>
    /// <summary>Shading eased toward flat (1) while hiding, so the dark sides don't show on a light backdrop.</summary>
    private float Flatten(float light) => light + (1 - light) * _blendAmt;

    private static Rgb Shade(Rgb c, float light)
    {
        light = Math.Clamp(light, 0, 1.6f);
        byte L(byte ch) => (byte)Math.Clamp(ch * light + 255 * MathF.Max(0, light - 1), 0, 255);
        return new Rgb(L(c.R), L(c.G), L(c.B));
    }
}
