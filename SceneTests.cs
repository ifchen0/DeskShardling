using System.Numerics;
using Vortice.Direct2D1;
using Vortice.DXGI;
using Vortice.Mathematics;
using Vortice.WIC;

namespace DeskShardling;

/// <summary>
/// Offline check of the background-work swirl on top of each idle act. Each act runs twice from the
/// same state and seed, swirl off and on, with opaque water and no eyes so the surface reads clearly.
/// Writes one contact sheet per act (top row off, bottom row on, time left to right) and a summary.
/// Run with <c>--stir-test &lt;dir&gt;</c>.
/// </summary>
internal static class SceneTests
{
    private const double Dt = 1 / 60.0;
    private const double WarmUp = 3;                 // seconds of swirl before the act, to reach full strength
    private const double Tail = 0.8;                 // seconds kept after the act ends
    private const double MaxRun = 12;
    private const int Columns = 10, Cell = 200;
    private const float Scale = 3;                   // pixels per DIP
    private const int Seed = 1234;

    public static void Run(string dir)
    {
        Directory.CreateDirectory(dir);
        var lines = new List<string> { "act,seconds,off_rms,swirl_rms,swirl_share,max_tilt_on,clamped_frames" };
        foreach (var act in new[] { "None" }.Concat(ToyScene.ActNames))
        {
            var off = Simulate(act, stir: false, duration: null);
            var on = Simulate(act, stir: true, duration: off.Seconds);

            int n = Math.Min(off.Tilts.Count, on.Tilts.Count);
            double offSq = 0, diffSq = 0, maxOn = 0;
            int clamped = 0;
            for (int i = 0; i < n; i++)
            {
                offSq += off.Tilts[i].LengthSquared();
                diffSq += (on.Tilts[i] - off.Tilts[i]).LengthSquared();
                float len = on.Tilts[i].Length();
                maxOn = Math.Max(maxOn, len);
                if (len >= ToyScene.MaxTilt * 0.999f) clamped++;
            }
            double offRms = Math.Sqrt(offSq / n), diffRms = Math.Sqrt(diffSq / n);
            double share = diffRms / Math.Max(1e-6, Math.Sqrt(offRms * offRms + diffRms * diffRms));
            lines.Add(FormattableString.Invariant(
                $"{act},{off.Seconds:0.00},{offRms:0.000},{diffRms:0.000},{share:0.00},{maxOn:0.000},{clamped}"));

            WriteSheet(Path.Combine(dir, $"{act}.png"), off.Frames, on.Frames);
        }
        File.WriteAllLines(Path.Combine(dir, "summary.csv"), lines);
        Console.WriteLine(string.Join(Environment.NewLine, lines));
    }

    private sealed record Result(double Seconds, List<Vector2> Tilts, List<byte[]> Frames);

    private static ToyScene NewScene(bool stir)
    {
        var scene = new ToyScene
        {
            Field = new Playfield(new[] { new Rect(0, 0, 800, 600) }),
            P = new Vector2(400, 400),
            OpaqueWater = true,
            HideEyes = true,
            NoAutoActs = true,
            Stirring = stir,
        };
        scene.Reseed(Seed);
        scene.SetLevelNow(0.5f);
        return scene;
    }

    /// <summary>Warm up, start the act, then record until it ends (or for the given length).</summary>
    private static Result Simulate(string act, bool stir, double? duration)
    {
        var scene = NewScene(stir);
        for (double t = 0; t < WarmUp; t += Dt) scene.Step(Dt);
        scene.Reseed(Seed + 1);                      // same draws for the act whether or not the swirl ran
        if (act != "None") scene.TestAct(act);

        var tilts = new List<Vector2>();
        double time = 0, endAt = duration ?? MaxRun;
        using var cam = new Camera();
        var frames = new List<byte[]>();
        // Frames are shot at even times across the run, so its length must be known first: for an
        // open-ended run, play the act once on a twin scene to find where it ends.
        if (duration == null)
        {
            var probe = NewScene(stir);
            for (double t = 0; t < WarmUp; t += Dt) probe.Step(Dt);
            probe.Reseed(Seed + 1);
            if (act != "None") probe.TestAct(act);
            double pt = 0;
            while (pt < MaxRun)
            {
                probe.Step(Dt);
                pt += Dt;
                if (!probe.Acting && pt > (act == "None" ? 2.5 : 0.1)) break;
            }
            endAt = Math.Min(MaxRun, pt + Tail);
        }
        int next = 0;
        while (time < endAt - 1e-9)
        {
            double shotAt = endAt * next / (Columns - 1);
            if (next < Columns && time >= shotAt - 1e-9) { frames.Add(cam.Shoot(scene)); next++; }
            scene.Step(Dt);
            time += Dt;
            tilts.Add(scene.Tilt);
        }
        while (frames.Count < Columns) frames.Add(cam.Shoot(scene));
        return new Result(endAt, tilts, frames);
    }

    /// <summary>Renders the scene centred on the cube into a Cell×Cell premultiplied BGRA buffer.</summary>
    private sealed class Camera : IDisposable
    {
        private readonly IWICImagingFactory _wic = new();
        private readonly ID2D1Factory _d2d = D2D1.D2D1CreateFactory<ID2D1Factory>();

        /// <summary>The colour behind the scene.</summary>
        public Color4 Backdrop { get; set; } = new(28 / 255f, 32 / 255f, 38 / 255f, 1);

        public byte[] Shoot(ToyScene scene) => Shoot(scene, null, Scale);

        /// <summary>Shoot centred on <paramref name="centre"/> (world DIPs; null follows the cube) at <paramref name="scale"/> pixels per DIP.</summary>
        public byte[] Shoot(ToyScene scene, Vector2? centre, float scale, IReadOnlyList<List<Vector2>>? lines = null) =>
            Shoot(scene, centre, scale, Cell, Cell, null, lines);

        /// <summary>
        /// As above at <paramref name="w"/> x <paramref name="h"/> pixels, with an arrow drawn at <paramref name="pointer"/>
        /// and lines along <paramref name="lines"/> (monitor edges, a route) if given.
        /// </summary>
        public byte[] Shoot(ToyScene scene, Vector2? centre, float scale, int w, int h, Vector2? pointer, IReadOnlyList<List<Vector2>>? lines = null)
        {
            using var bmp = _wic.CreateBitmap((uint)w, (uint)h, PixelFormat.Format32bppPBGRA, BitmapCreateCacheOption.CacheOnLoad);
            using var rt = _d2d.CreateWicBitmapRenderTarget(bmp, new RenderTargetProperties(
                new Vortice.DCommon.PixelFormat(Format.B8G8R8A8_UNorm, Vortice.DCommon.AlphaMode.Premultiplied)));
            using (var renderer = new Renderer(_d2d, rt))
            {
                rt.BeginDraw();
                rt.Clear(Backdrop);
                var c = centre ?? scene.ShownCentre;
                rt.Transform = Matrix3x2.CreateTranslation(-c) * Matrix3x2.CreateScale(scale) *
                               Matrix3x2.CreateTranslation(w / 2f, h / 2f);
                foreach (var line in lines ?? [])
                    for (int i = 1; i < line.Count; i++)
                        renderer.Line(new Vector3(line[i - 1], 0), new Vector3(line[i], 0), new Rgb(255, 200, 80), 0.6f, 1.5f / scale);
                // Their own layers, under the shape; the app fades a new one in on its composition layer.
                foreach (var k in scene.Husks)
                {
                    if (k.Opacity >= 1) { scene.DrawHusk(renderer, k); continue; }
                    using var layer = rt.CreateLayer();
                    rt.PushLayer(new LayerParameters
                    {
                        ContentBounds = new Vortice.RawRectF(-1e6f, -1e6f, 1e6f, 1e6f),
                        MaskTransform = Matrix3x2.Identity,
                        Opacity = k.Opacity,
                    }, layer);
                    scene.DrawHusk(renderer, k);
                    rt.PopLayer();
                }
                if (scene.FlyerHusk is { } flyer) scene.DrawHusk(renderer, flyer);   // a thrown plane, on its own layer in the app
                scene.Draw(renderer);
                foreach (var b in scene.Bursts) scene.DrawBurst(renderer, b);   // on their own layers in the app
                if (pointer is Vector2 at)
                {
                    // A plain arrow pointer, a fixed size on the picture whatever the zoom.
                    float u = 1 / scale;
                    var arrow = new[] { (0f, 0f), (0f, 17f), (4f, 13f), (7f, 20f), (10f, 19f), (7f, 12f), (12f, 12f) }
                        .Select(q => new Vector3(at.X + q.Item1 * u, at.Y + q.Item2 * u, 0)).ToArray();
                    renderer.FillPolygon(arrow, new Rgb(255, 255, 255), 1);
                    renderer.OutlinePolygon(arrow, new Rgb(0, 0, 0), 1, 1.2f * u);
                }
                rt.EndDraw();
            }
            var px = new byte[w * h * 4];
            bmp.CopyPixels((uint)(w * 4), px);
            return px;
        }

        public void Dispose()
        {
            _d2d.Dispose();
            _wic.Dispose();
        }
    }

    /// <summary>
    /// Every trick the menu can ask for, from rest with the cursor on the cube, and while it is on its way or in
    /// pieces: does it start, how soon, and is the cube whole again after; then how often each is picked.
    /// </summary>
    public static void RunDeeds()
    {
        foreach (var act in ToyScene.DeedNames)
            foreach (var from in new[] { "rest", "trip", "pieces" })
            {
                var scene = NewScene(stir: false);
                scene.SampleBackdrop = (_, _) => new Rgb(40, 60, 80);
                for (double t = 0; t < WarmUp; t += Dt) scene.Step(Dt);
                var home = scene.P;
                if (from == "rest") scene.Cursor = home + new Vector2(5, 5);
                if (from == "trip") scene.TestGlide(home + new Vector2(200, 0));
                if (from == "pieces") scene.TestAct("Morph");
                for (int i = 0; i < 30; i++) scene.Step(Dt);
                scene.Perform(new ToyScene.Deed(act, act == ToyScene.PictureDeed ? FigureStore.Any() : null));
                double began = -1, picture = -1;
                string did = "";
                for (double t = 0; t < 40; t += Dt)
                {
                    scene.Step(Dt);
                    if (began < 0 && !scene.DeedWaiting) { began = t; did = scene.ActName; }
                    if (began >= 0 && picture < 0 && scene.Husks.Any(h => h.Drawing != null)) picture = t;
                    if (began >= 0 && t > began + 3) scene.Cursor = null;
                }
                Console.WriteLine($"{act} from {from}: begins at {began:0.00} s as {did}{(act == ToyScene.PictureDeed ? $", picture at {picture:0.00} s" : "")}, after 40 s whole={scene.State == ToyState.Intact}");
            }
        foreach (float size in new[] { 0.5f, 1f, 1.7f, 2f })
        {
            // Every built-in picture shows once it has stepped aside, however big it is.
            int shown = 0, all = 0;
            foreach (var (_, f) in FigureStore.AllBuiltIn())
            {
                var scene = NewScene(stir: false);
                scene.Field = new Playfield(new[] { new Rect(0, 0, 1920, 1140) });
                scene.P = new Vector2(900, 600);
                scene.SetSize(size, instant: true);
                scene.NoAutoActs = true;
                scene.Reseed(all + 1);                  // else it always steps the same way off
                for (double t = 0; t < WarmUp; t += Dt) scene.Step(Dt);
                scene.Perform(new ToyScene.Deed(ToyScene.PictureDeed, f));
                for (double t = 0; t < 15; t += Dt) scene.Step(Dt);
                all++;
                if (scene.Husks.Any(h => h.Drawing == f)) shown++;
            }
            Console.WriteLine($"pictures at size {size}: {shown} of {all} show {(shown == all ? "ok" : "BAD")}");
        }
        int kept = 0, crowded = 0, bumped = 0;
        for (int run = 0; run < 40; run++)
        {
            // Wandering about for half an hour, the picture left on purpose is not what it tidies up. It may still
            // go as the oldest of too many husks, or be run into in passing.
            var scene = NewScene(stir: false);
            scene.Field = new Playfield(new[] { new Rect(0, 0, 1920, 1140) });
            scene.P = new Vector2(900, 600);
            scene.NoAutoActs = true;
            scene.Reseed(run + 1);
            for (double t = 0; t < WarmUp; t += Dt) scene.Step(Dt);
            var f = FigureStore.Any()!;
            scene.Perform(new ToyScene.Deed(ToyScene.PictureDeed, f));
            var layout = new List<Rect> { new(0, 0, 1920, 1140) };
            double check = 0;
            int before = 0;
            bool was = false, gone = false;
            for (double t = 0; t < 1800 && !gone; t += Dt)
            {
                if (scene.ReadyToRoam && t >= check) { check = t + 2; scene.PlanRoam(layout, (_, _) => 0); }
                scene.Step(Dt);
                bool there = scene.Husks.Any(h => h.Drawing == f);
                gone = was && !there;
                if (gone && before >= 8) crowded++;
                else if (gone) bumped++;
                was = there;
                before = scene.Husks.Count;
            }
            if (was) kept++;
        }
        Console.WriteLine($"picture still there after half an hour of wandering: {kept} of 40, {crowded} went as one of many, {bumped} bumped into");
        for (int run = 0; run < 5; run++)
        {
            // Asked for with the cursor on the cube: it stands there under a still cursor, then a moving one, until that comes back.
            var scene = NewScene(stir: false);
            for (double t = 0; t < WarmUp; t += Dt) scene.Step(Dt);
            var home = scene.P;
            void For(double seconds, Func<double, Vector2> at) { for (double t = 0; t < seconds; t += Dt) { scene.Cursor = home + at(t); scene.Step(Dt); } }
            scene.Cursor = home;
            scene.Perform(new ToyScene.Deed(ToyScene.PictureDeed, FigureStore.Any()));
            For(5, _ => Vector2.Zero);
            int still = scene.Husks.Count;
            float side = scene.P.X > home.X ? -1 : 1;       // away from the cube
            For(0.5, t => new Vector2(side * (float)t * 300, 0));
            int left = scene.Husks.Count;
            For(0.5, t => new Vector2(side * (150 - (float)t * 300), 0));
            Console.WriteLine($"picture under the cursor: {still} while it rests, {left} once it left, {scene.Husks.Count} after it came back");
        }
        ToyScene.Deed? last = null;
        var picks = new List<string>();
        for (int i = 0; i < 1900; i++) picks.Add((last = ToyScene.PickDeed(last, FigureStore.Any)).Act);
        Console.WriteLine(string.Join(", ", picks.GroupBy(p => p).OrderByDescending(g => g.Count()).Select(g => $"{g.Key} {g.Count()}")) +
                          $"; same twice in a row: {picks.Zip(picks.Skip(1)).Count(p => p.First == p.Second)}");
    }

    /// <summary>
    /// A month of winter days, a line every 20 minutes for 9 hours a day: how often a weather line comes, and how far
    /// apart; then a picture left for each kind of weather, with chance poses due meanwhile.
    /// </summary>
    public static void RunWeather()
    {
        var pack = new LinePack([]);
        var at = new List<(DateTime When, string Text)>();
        int lines = 0;
        for (int day = 0; day < 30; day++)
            for (int i = 0; i < 27; i++, lines++)
            {
                var now = new DateTime(2027, 1, 3, 9, 0, 0).AddDays(day).AddMinutes(20 * i);
                if (pack.Next(now) is { Weather: not null } q) at.Add((now, q.Text));
            }
        double gap = at.Zip(at.Skip(1), (a, b) => (b.When - a.When).TotalHours).Min();
        Console.WriteLine($"{at.Count} weather lines of {lines}, {at.Select(a => a.Text).Distinct().Count()} different, on {at.Select(a => a.When.Date).Distinct().Count()} of 30 days, at least {gap:0.0} h apart");
        foreach (var tag in new[] { "rain", "hot", "cold" })
            for (int run = 0; run < 4; run++)
            {
                var scene = NewScene(stir: false);
                for (double t = 0; t < WarmUp; t += Dt) scene.Step(Dt);
                var home = scene.P;
                var f = FigureStore.ForWeather(tag)!;
                int told = 0;
                scene.LeaveFigure(f, () => told++);
                for (int i = 0; i < 60; i++) { scene.TestHuskDue(); scene.Step(Dt); }
                bool early = scene.Husks.Count > 0;
                scene.TestGlide(home + new Vector2(200, 0));
                double shown = -1;
                for (double t = 0; t < 15 && shown < 0; t += Dt) { scene.Step(Dt); if (scene.Husks.Count > 0) shown = t; }
                bool right = scene.Husks.Count == 1 && scene.Husks[0].Drawing == f && Vector2.Distance(scene.Husks[0].Center, home) < 5;
                Console.WriteLine($"{tag}: shows at {shown:0.00} s, the right picture where it stood={right}, early={early}, told on a touch={Touch()}");

                // The cursor sweeps over it once: broken, and told once.
                bool Touch()
                {
                    for (double t = 0; t < 1.5; t += Dt) { scene.Cursor = home + new Vector2(-150 + (float)t * 200, 0); scene.Step(Dt); }
                    return told == 1 && scene.Husks.Count == 0;
                }
            }
        // Last the lookup, as the month above goes by the season: a dead HTTPS_PROXY shows what a failure does.
        Weather.Refresh();
        while (!Weather.State.Idle) Thread.Sleep(50);
        Console.WriteLine($"lookup: {(Weather.Reading != null ? "answered" : "failed")}, next try in {Weather.State.Next.TotalMinutes:0} min");
    }

    /// <summary>Husks that are drawings: the cube glides off one, then the cursor passes over it. A row each; even rows light, the last red.</summary>
    public static void RunFigures(string dir)
    {
        Directory.CreateDirectory(dir);
        var rows = new List<List<byte[]>>();
        var made = new[] { Drawn(DrawTeapot), Drawn(DrawCup) };
        for (int k = 0; k < 5; k++)
        {
            bool hot = k == 4;
            var scene = NewScene(stir: false);
            scene.OpaqueWater = false;
            scene.HideEyes = false;
            for (double t = 0; t < WarmUp; t += Dt) scene.Step(Dt);
            var home = scene.P;
            using var cam = new Camera();
            if (k % 2 == 1) cam.Backdrop = new Color4(214 / 255f, 222 / 255f, 230 / 255f, 1);
            scene.TestFigureHusk(made[hot ? 0 : k / 2], hot);
            var frames = new List<byte[]> { cam.Shoot(scene, home, 2) };
            scene.TestGlide(home + new Vector2(200, 0));
            double shown = -1, broke = -1;
            for (double time = 0; time < 15 && frames.Count < Columns; time += Dt)
            {
                if (shown >= 0 && time > shown + 1.2) scene.Cursor = home + new Vector2(-120 + (float)(time - shown - 1.2) * 400, 0);
                scene.Step(Dt);
                if (shown < 0 && scene.Husks.Count > 0) shown = time;
                if (shown >= 0 && broke < 0 && scene.Husks.Count == 0) broke = time;
                double next = frames.Count switch { 1 => 0.2, 2 => 0.5, 3 => 1.1, _ => (frames.Count - 4) * 0.07 };
                if (frames.Count < 4 ? shown >= 0 && time >= shown + next : broke >= 0 && time >= broke + next) frames.Add(cam.Shoot(scene, home, 2));
            }
            Console.WriteLine($"{(hot ? "red" : k / 2 == 0 ? "teapot" : "cup")}: shows at {shown:0.00} s, breaks at {broke:0.00} s, cube whole={scene.State == ToyState.Intact}");
            while (frames.Count < Columns) frames.Add(cam.Shoot(scene, home, 2));
            rows.Add(frames);
        }
        WriteSheet(Path.Combine(dir, "figures.png"), rows.ToArray());
    }

    /// <summary>A figure made from a plain drawing, through its text form and back.</summary>
    private static Figure Drawn(Func<float, float, bool> ink)
    {
        const int S = 300;
        var px = new float[S * S];
        for (int i = 0; i < px.Length; i++) px[i] = ink(i % S, i / S) ? 1 : 0;
        var f = FigureMaker.Make(new FigureMaker.Picture(S, S, px), out string why) ?? throw new InvalidOperationException($"the test drawing was refused: {why}");
        return Figure.Parse(f.ToText());
    }

    // A solid one with a hole: a round pot, its spout and its handle.
    private static bool DrawTeapot(float x, float y)
    {
        float body = MathF.Sqrt((x - 140) * (x - 140) + (y - 180) * (y - 180) * 1.6f), handle = MathF.Sqrt((x - 140) * (x - 140) + (y - 110) * (y - 110));
        return body < 95 || handle is > 60 and < 78 && y < 125 || y is > 130 and < 180 && x > 200 && x < 340 - y * 0.6f;
    }

    // Lines: a cup with a band across it and an ear.
    private static bool DrawCup(float x, float y)
    {
        bool side = MathF.Abs(x - 70 - (y - 60) * 0.15f) < 3 || MathF.Abs(x - 210 + (y - 60) * 0.15f) < 3;
        bool wall = y is >= 60 and <= 240 && side, across = x > 67 + (y - 60) * 0.15f && x < 213 - (y - 60) * 0.15f && (MathF.Abs(y - 60) < 3 || MathF.Abs(y - 130) < 3 || MathF.Abs(y - 240) < 3);
        float ear = MathF.Sqrt((x - 200) * (x - 200) + (y - 140) * (y - 140));
        return wall || across || x > 198 && (MathF.Abs(ear - 60) < 3 || MathF.Abs(ear - 40) < 3);
    }

    /// <summary>All the built-in drawings on one sheet, and what fits at a few times of the year.</summary>
    public static void RunFigureSet(string dir)
    {
        Directory.CreateDirectory(dir);
        using var cam = new Camera();
        var cells = FigureStore.AllBuiltIn().Select((f, i) => ShootFigure(cam, f.Figure, i)).ToList();
        while (cells.Count % Columns != 0) cells.Add(new byte[Cell * Cell * 4]);
        WriteSheet(Path.Combine(dir, "set.png"), cells.Chunk(Columns).Select(r => r.ToList()).ToArray());
        var have = FigureStore.AllBuiltIn().Select(f => f.Word).ToHashSet();
        foreach (var t in new[] { "2026-12-25 15:00", "2027-01-01 10:00", "2027-02-06 15:00", "2027-04-10 08:00", "2027-07-15 15:00", "2027-10-05 23:00", "2027-10-30 15:00", "2027-05-10 15:00" })
        {
            var words = FigureStore.WordsAt(DateTime.Parse(t, System.Globalization.CultureInfo.InvariantCulture));
            var missing = words.Where(w => !have.Contains(w)).ToArray();
            Console.WriteLine($"{t}: {string.Join(' ', words)}{(missing.Length > 0 ? "  MISSING " + string.Join(' ', missing) : "")}");
        }
    }

    /// <summary>
    /// For choosing the built-in drawings: figures made of the pictures in <paramref name="from"/> (word-number.png), each
    /// written as text to <paramref name="dir"/>, and numbered sheets of source and figure side by side.
    /// </summary>
    public static void RunFigureGather(string dir, string from)
    {
        Directory.CreateDirectory(dir);
        var cells = new List<byte[]>();
        using var cam = new Camera();
        int sheet = 0;
        void Write()
        {
            while (cells.Count % Columns != 0) cells.Add(new byte[Cell * Cell * 4]);
            if (cells.Count > 0) WriteSheet(Path.Combine(dir, $"sheet{sheet++}.png"), cells.Chunk(Columns).Select(r => r.ToList()).ToArray());
            cells.Clear();
        }
        foreach (var file in Directory.GetFiles(from, "*.png").Order())
        {
            Figure? f = null;
            string why = "unreadable";
            FigureMaker.Picture? pic = null;
            try { pic = FigureMaker.Decode(File.ReadAllBytes(file)); f = FigureMaker.Make(pic, out why); }
            catch (SharpGen.Runtime.SharpGenException) { }
            string name = Path.GetFileNameWithoutExtension(file);
            if (f == null || pic == null) { Console.WriteLine($"-- {name}: {why}"); continue; }
            Console.WriteLine($"sheet {sheet} row {cells.Count / Columns + 1} place {cells.Count % Columns / 2 + 1}: {name}");
            File.WriteAllText(Path.Combine(dir, name + ".txt"), f.ToText());
            cells.Add(ShootFigure(cam, f, 7));                  // any colours, then its own
            cells.Add(ShootFigure(cam, Figure.Parse(f.ToText(), FigureStore.ColoursOf(name[..name.LastIndexOf('-')])), 7));
            if (cells.Count == Columns * 8) Write();
        }
        Write();
    }

    private static byte[] Thumb(FigureMaker.Picture p)
    {
        var px = new byte[Cell * Cell * 4];
        float k = Math.Max(p.W, p.H) / (float)Cell;
        for (int i = 0; i < Cell * Cell; i++)
        {
            int x = (int)(i % Cell * k), y = (int)(i / Cell * k);
            px[i * 4] = px[i * 4 + 1] = px[i * 4 + 2] = (byte)(255 * (1 - (x < p.W && y < p.H ? p.Ink[y * p.W + x] : 0)));
            px[i * 4 + 3] = 255;
        }
        return px;
    }

    private static byte[] ShootFigure(Camera cam, Figure f, int seed)
    {
        var scene = NewScene(stir: false);
        scene.Reseed(seed);
        scene.TestFigureHusk(f, false, show: true);
        var at = scene.Husks[0].Center;
        scene.P = at + new Vector2(300, 0);
        return cam.Shoot(scene, at, 2);
    }

    /// <summary>Look real drawings up and show each beside the figure made of it; the ones refused are listed with the reason.</summary>
    public static async Task RunFigureFetch(string dir, IEnumerable<string> words)
    {
        Directory.CreateDirectory(dir);
        var cells = new List<byte[]>();
        int seen = 0, used = 0;
        double ms = 0;
        using var cam = new Camera();
        await foreach (var c in FigureStore.Find(words))
        {
            seen++;
            Console.WriteLine($"{c.Word}: {c.Title}: {(c.Figure == null ? "no, " + c.Why : "yes")}");
            var watch = System.Diagnostics.Stopwatch.StartNew();
            FigureMaker.Make(c.Picture, out _);
            ms = Math.Max(ms, watch.Elapsed.TotalMilliseconds);
            if (c.Figure == null) continue;
            used++;
            cells.Add(Thumb(c.Picture));
            cells.Add(ShootFigure(cam, c.Figure, seen));
            // Written as it goes: the lookups are slow, and may be cut short.
            var full = cells.Concat(Enumerable.Repeat(new byte[Cell * Cell * 4], (Columns - cells.Count % Columns) % Columns));
            WriteSheet(Path.Combine(dir, "fetched.png"), full.Chunk(Columns).Select(r => r.ToList()).ToArray());
        }
        Console.WriteLine($"{used} of {seen} used, the slowest took {ms:0} ms");
    }

    private static void WriteSheet(string path, params List<byte[]>[] rows)
    {
        int w = Cell * Columns, h = (Cell + 4) * rows.Length - 4;
        var px = new byte[w * h * 4];
        for (int i = 3; i < px.Length; i += 4) px[i] = 255;   // opaque black dividers by default
        void Blit(byte[] src, int col, int y0)
        {
            for (int y = 0; y < Cell; y++)
                Buffer.BlockCopy(src, y * Cell * 4, px, ((y0 + y) * w + col * Cell) * 4, Cell * 4);
        }
        for (int r = 0; r < rows.Length; r++)
            for (int i = 0; i < Columns; i++) Blit(rows[r][i], i, r * (Cell + 4));
        File.WriteAllBytes(path, IconExport.EncodePng(w, h, px));
    }

    // ---------------------------------------------------------------- drag test

    private const double DragRun = 3;                // seconds held
    private static readonly (string Name, Func<double, Vector2> Path)[] DragPaths =
    {
        ("hold", t => Vector2.Zero),                                           // grabbed, kept still
        ("slow", t => new Vector2((float)(t * 150), 0)),                       // dragged steadily, 150 DIP/s
        ("shake", t => new Vector2(60 * MathF.Sin((float)(t * MathF.Tau * 1.5)), 0)),   // waved side to side
    };

    /// <summary>
    /// Holds the cube along each drag path from the same state and seed, swirl off (top row) and on
    /// (bottom row); one sheet per path and drag.csv. Run with <c>--drag-test &lt;dir&gt;</c>.
    /// </summary>
    public static void RunDrag(string dir)
    {
        Directory.CreateDirectory(dir);
        var lines = new List<string> { "path,off_rms,swirl_rms,swirl_share,max_tilt_on,clamped_frames" };
        foreach (var (name, path) in DragPaths)
        {
            var off = Drag(path, stir: false);
            var on = Drag(path, stir: true);
            int n = Math.Min(off.Tilts.Count, on.Tilts.Count);
            double curSq = 0, diffSq = 0, maxOn = 0;
            int clamped = 0;
            for (int i = 0; i < n; i++)
            {
                curSq += off.Tilts[i].LengthSquared();
                diffSq += (on.Tilts[i] - off.Tilts[i]).LengthSquared();
                float len = on.Tilts[i].Length();
                maxOn = Math.Max(maxOn, len);
                if (len >= ToyScene.MaxTilt * 0.999f) clamped++;
            }
            double curRms = Math.Sqrt(curSq / n), diffRms = Math.Sqrt(diffSq / n);
            double share = diffRms / Math.Max(1e-6, Math.Sqrt(curRms * curRms + diffRms * diffRms));
            lines.Add(FormattableString.Invariant($"{name},{curRms:0.000},{diffRms:0.000},{share:0.00},{maxOn:0.000},{clamped}"));
            WriteSheet(Path.Combine(dir, $"drag_{name}.png"), off.Frames, on.Frames);
        }
        File.WriteAllLines(Path.Combine(dir, "drag.csv"), lines);
    }

    private static Result Drag(Func<double, Vector2> path, bool stir)
    {
        var scene = NewScene(stir);
        for (double t = 0; t < WarmUp; t += Dt) scene.Step(Dt);   // swirling at full strength before the grab
        scene.Reseed(Seed + 1);
        var grab = scene.P;
        scene.Dragging = true;

        var tilts = new List<Vector2>();
        var frames = new List<byte[]>();
        using var cam = new Camera();
        double time = 0;
        int next = 0;
        while (time < DragRun - 1e-9)
        {
            if (next < Columns && time >= DragRun * next / (Columns - 1) - 1e-9) { frames.Add(cam.Shoot(scene)); next++; }
            scene.DragTarget = grab + path(time);
            scene.Step(Dt);
            time += Dt;
            tilts.Add(scene.Tilt);
        }
        while (frames.Count < Columns) frames.Add(cam.Shoot(scene));
        return new Result(DragRun, tilts, frames);
    }

    // ---------------------------------------------------------------- lift test

    private static readonly double[] LiftShots = { 0, 0.05, 0.1, 0.5, 1.0, 1.06, 1.12, 1.18, 1.3, 1.8 };

    /// <summary>
    /// Picks the cube up, drags it for a second and lets go: put down (top row), tossed gently
    /// (middle) and thrown (bottom), shot at <see cref="LiftShots"/> seconds. Prints where it was let go and where it ended up.
    /// Run with <c>--lift-test &lt;dir&gt;</c>.
    /// </summary>
    public static void RunLift(string dir)
    {
        Directory.CreateDirectory(dir);
        var rows = new List<List<byte[]>>();
        foreach (float speed in new[] { 0f, 100f, 900f })
        {
            var scene = NewScene(stir: false);
            scene.OpaqueWater = false;
            scene.HideEyes = false;
            scene.P = new Vector2(250, 300);
            for (double t = 0; t < WarmUp; t += Dt) scene.Step(Dt);
            var grab = scene.P;
            var frames = new List<byte[]>();
            using var cam = new Camera();
            scene.Dragging = scene.PickedUp = true;
            Vector2 letGo = default;
            int next = 0;
            for (double t = 0; next < LiftShots.Length; t += Dt)
            {
                if (t >= LiftShots[next] - 1e-9) { frames.Add(cam.Shoot(scene)); next++; }
                if (t < 1)
                {
                    float go = (float)Math.Clamp((t - 0.2) / 0.5, 0, 1);
                    scene.DragTarget = grab + new Vector2(120 * go, 0);
                    scene.W = go is > 0 and < 1 ? new Vector3(0, -1.5f, 0) + new Vector3(0.6f, 0, 0) : scene.W;
                    scene.Cursor = scene.DragTarget;
                }
                else if (scene.Dragging)
                {
                    letGo = scene.P;
                    scene.Vel = new Vector2(speed, 0);
                    scene.Dragging = scene.PickedUp = false;
                }
                scene.Step(Dt);
            }
            Console.WriteLine(FormattableString.Invariant($"speed {speed}: let go at {letGo}, ended at {scene.P}, active {scene.IsActive}"));
            rows.Add(frames);
        }
        WriteSheet(Path.Combine(dir, "lift.png"), rows.ToArray());
    }

    // ---------------------------------------------------------------- crack test

    private static readonly float[] CrackSpeeds = { 800, 1500, 2400 };
    private static readonly double[] CrackShots = { 0, 0.05, 0.12, 0.25, 0.5, 1, 2, 5, 20.6, 21.4 };
    private static readonly double[] ChipShots = { 0, 0.04, 0.08, 0.13, 0.2, 0.3, 0.45, 0.6, 0.8, 1.0 };
    private const float ChipScale = 1.5f;            // zoomed out, on a fixed spot by the wall, to follow the chips

    /// <summary>
    /// Throws the cube, as the toy shows it (eyes, see-through water), into a side wall and into the
    /// floor of a desktop-sized field; one sheet per direction, a row per speed (slowest on top),
    /// shot at <see cref="CrackShots"/> seconds: the hit, the tumble, the held cracks and their fade.
    /// Run with <c>--crack-test &lt;dir&gt;</c>.
    /// </summary>
    public static void RunCracks(string dir)
    {
        Directory.CreateDirectory(dir);
        foreach (var (name, along) in new[] { ("wall", Vector2.UnitX), ("floor", Vector2.UnitY) })
        {
            var rows = new List<List<byte[]>>();
            var chipRows = new List<List<byte[]>>();
            foreach (float speed in CrackSpeeds)
            {
                rows.Add(Throw(name, along, speed, CrackShots, null, Scale));
                // The chips' camera: fixed, a little way out from the wall where it was hit.
                var spot = along.X != 0 ? new Vector2(1920 - 60, 540) : new Vector2(960, 1080 - 60);
                chipRows.Add(Throw(name, along, speed, ChipShots, spot, ChipScale));
            }
            WriteSheet(Path.Combine(dir, $"cracks_{name}.png"), rows.ToArray());
            WriteSheet(Path.Combine(dir, $"chips_{name}.png"), chipRows.ToArray());
        }
        RunCrackLooks(dir);
    }

    /// <summary>
    /// The look at its own crack after it settles: a row per throw, shot every 0.3 s from when the look
    /// starts. Prints when it started and ended, and whether the crack was in view.
    /// </summary>
    private static void RunCrackLooks(string dir)
    {
        var rows = new List<List<byte[]>>();
        for (int i = 0; i < 8; i++)
        {
            var scene = NewScene(stir: false);
            scene.Field = new Playfield(new[] { new Rect(0, 0, 1920, 1080) });
            scene.OpaqueWater = false;
            scene.HideEyes = false;
            var along = i % 2 == 0 ? Vector2.UnitX : Vector2.UnitY;
            float reach = (along.X != 0 ? 1920 : 1080) - scene.BodyRadius - WallGap;
            scene.P = along.X != 0 ? new Vector2(reach, 540) : new Vector2(960, reach);
            for (double t = 0; t < 0.5; t += Dt) scene.Step(Dt);
            scene.Reseed(Seed + i);
            scene.Vel = along * (i < 4 ? 1200 : 2300);

            using var cam = new Camera();
            var frames = new List<byte[]>();
            double start = -1, end = -1, next = 0;
            string kind = "-";
            for (double t = 0; t < 20 && frames.Count < 11; t += Dt)
            {
                scene.Step(Dt);
                string now = scene.CrackLookState;
                if (start < 0 && now != "-") { start = next = t; kind = now; }
                if (start >= 0 && end < 0 && now == "-") end = t;
                if (start >= 0 && t >= next - 1e-9) { frames.Add(cam.Shoot(scene)); next += 0.3; }
            }
            Console.Error.WriteLine(FormattableString.Invariant($"crack look {i}: {kind} {start:0.0}-{end:0.0} s"));
            if (frames.Count > 0) rows.Add(frames);
        }
        if (rows.Count > 0) WriteSheet(Path.Combine(dir, "crack_looks.png"), rows.ToArray());
    }

    /// <summary>Throw the cube at the wall or floor of a desktop-sized field and shoot it at the given times.</summary>
    private static List<byte[]> Throw(string name, Vector2 along, float speed, double[] shots, Vector2? centre, float scale)
    {
        var scene = NewScene(stir: false);
        scene.Field = new Playfield(new[] { new Rect(0, 0, 1920, 1080) });
        scene.OpaqueWater = false;
        scene.HideEyes = false;
        float reach = (along.X != 0 ? 1920 : 1080) - scene.BodyRadius - WallGap;
        scene.P = along.X != 0 ? new Vector2(reach, 540) : new Vector2(960, reach);
        for (double t = 0; t < 0.5; t += Dt) scene.Step(Dt);
        scene.Reseed(Seed + 1);
        scene.Vel = along * speed;

        using var cam = new Camera();
        var frames = new List<byte[]>();
        double time = 0;
        foreach (double at in shots)
        {
            for (; time < at - 1e-9; time += Dt) scene.Step(Dt);
            frames.Add(cam.Shoot(scene, centre, scale));
            if (scene.CrackStray > 0.01f)
                Console.Error.WriteLine(FormattableString.Invariant($"{name} {speed} t={at}: crack off the surface by {scene.CrackStray:0.00} DIP"));
            if (scene.BurstStray > 0.01f)
                Console.Error.WriteLine(FormattableString.Invariant($"{name} {speed} t={at}: a chip or drop out of its layer by {scene.BurstStray:0.0} DIP"));
        }
        return frames;
    }

    // ---------------------------------------------------------------- eyes test

    /// <summary>
    /// Each passing look on the resting cube, a row per look, shot across its length (easing in,
    /// held, easing out). Run with <c>--eyes-test &lt;dir&gt;</c>.
    /// </summary>
    public static void RunEyes(string dir)
    {
        Directory.CreateDirectory(dir);
        const float Length = 1.2f;
        var rows = new List<List<byte[]>>();
        foreach (var look in ToyScene.LookNames)
        {
            var scene = NewScene(stir: false);
            scene.OpaqueWater = false;
            scene.HideEyes = false;
            for (double t = 0; t < 3; t += Dt) scene.Step(Dt);   // settle and face the viewer
            scene.TestLook(look, Length);
            using var cam = new Camera();
            var frames = new List<byte[]>();
            double time = 0;
            for (int i = 0; i < Columns; i++)
            {
                double at = Length * i / (Columns - 1);
                for (; time < at - 1e-9; time += Dt) scene.Step(Dt);
                frames.Add(cam.Shoot(scene));
            }
            rows.Add(frames);
        }
        WriteSheet(Path.Combine(dir, "looks.png"), rows.ToArray());
    }

    // ---------------------------------------------------------------- bounce test

    private static readonly float[] ThrowSpeeds = { 500, 1200, 2200 };   // below the shatter speed (2600)
    private const double BounceRun = 1.2;            // seconds recorded from the throw
    private const float WallGap = 40;                // DIPs between the cube's surface and the wall at the throw

    /// <summary>
    /// Throws the cube into a side wall and into the floor at a few speeds, one sheet per direction
    /// (a row per speed, slowest on top), and writes bounce.csv with the surface tilt it got.
    /// Run with <c>--bounce-test &lt;dir&gt;</c>.
    /// </summary>
    public static void RunBounce(string dir)
    {
        Directory.CreateDirectory(dir);
        var lines = new List<string> { "direction,speed,peak_tilt,peak_tilt_x,peak_tilt_y,peak_at" };
        foreach (var (name, along) in new[] { ("wall", Vector2.UnitX), ("floor", Vector2.UnitY) })
        {
            var rows = new List<List<byte[]>>();
            foreach (float speed in ThrowSpeeds)
            {
                var scene = NewScene(stir: false);
                float reach = (along.X != 0 ? 800 : 600) - scene.BodyRadius - WallGap;
                scene.P = along.X != 0 ? new Vector2(reach, 300) : new Vector2(400, reach);
                for (double t = 0; t < 0.5; t += Dt) scene.Step(Dt);   // settle shard poses
                scene.Reseed(Seed + 1);
                scene.Vel = along * speed;

                using var cam = new Camera();
                var frames = new List<byte[]>();
                double time = 0, peakAt = 0;
                Vector2 peak = default, peakX = default, peakY = default;
                int next = 0;
                while (time < BounceRun - 1e-9)
                {
                    if (next < Columns && time >= BounceRun * next / (Columns - 1) - 1e-9) { frames.Add(cam.Shoot(scene)); next++; }
                    scene.Step(Dt);
                    time += Dt;
                    var tilt = scene.Tilt;
                    if (tilt.Length() > peak.Length()) { peak = tilt; peakAt = time; }
                    if (MathF.Abs(tilt.X) > MathF.Abs(peakX.X)) peakX = tilt;
                    if (MathF.Abs(tilt.Y) > MathF.Abs(peakY.Y)) peakY = tilt;
                }
                while (frames.Count < Columns) frames.Add(cam.Shoot(scene));
                rows.Add(frames);
                lines.Add(FormattableString.Invariant(
                    $"{name},{speed},{peak.Length():0.000},{peakX.X:0.000},{peakY.Y:0.000},{peakAt:0.00}"));
            }
            WriteSheet(Path.Combine(dir, $"bounce_{name}.png"), rows.ToArray());
        }
        File.WriteAllLines(Path.Combine(dir, "bounce.csv"), lines);
    }

    // ---------------------------------------------------------------- toss test

    /// <summary>
    /// A row per seed: the cube tossing a paper plane, shot from a fixed spot until the plane rests as a
    /// husk, then the cursor sweeping over it. Prints each flight's time and where it came down.
    /// Run with <c>--toss-test &lt;dir&gt;</c>.
    /// </summary>
    /// <summary>
    /// Husks left while carried by hand: how often a short move leaves one, then a long carry over fresh and over the same ground, and that a full
    /// desktop keeps what it has. Run with <c>--drag-husk-test</c>.
    /// </summary>
    public static void RunDragHusks()
    {
        static ToyScene Fresh(int seed)
        {
            var s = NewScene(stir: false);
            s.Field = new Playfield(new[] { new Rect(0, 0, 1920, 1080) });
            s.P = new Vector2(600, 540); s.OpaqueWater = false; s.HideEyes = false;
            for (double t = 0; t < 1; t += Dt) s.Step(Dt);
            s.Reseed(seed);
            s.Dragging = s.PickedUp = true;
            return s;
        }
        const int Runs = 100;
        int left = 0;
        for (int seed = 0; seed < Runs; seed++)
        {
            var s = Fresh(seed);
            var from = s.P;
            for (double t = 0; t < 1; t += Dt)
            {
                s.Cursor = s.DragTarget = from + new Vector2(500 * (float)Math.Min(1, t / 0.5), 0);
                s.Step(Dt);
            }
            left += s.Husks.Count;
        }
        Console.WriteLine($"500 DIP moves: {left} husks in {Runs}");
        foreach (var (name, full) in new[] { ("rows", 0), ("loops", 0), ("rows", 7), ("rows", 10) })
            foreach (int seed in new[] { 7, 8, 9 })
            {
                var s = Fresh(seed);
                for (int i = 0; i < full; i++) s.TestPlaceHusk(new Vector2(100 + 180 * i, 1040));
                var before = s.Husks.ToList();
                var seen = new HashSet<Husk>(before);
                for (double t = 0; t < 6; t += Dt)
                {
                    // About 2000 DIP/s: down the screen in rows, or round and round over the same ground.
                    float way = 2000 * (float)t, row = way / 1600;
                    float x = row % 2 < 1 ? row % 1 : 1 - row % 1;
                    s.Cursor = s.DragTarget = name == "rows"
                        ? new Vector2(160 + 1600 * x, 60 + 110 * row)
                        : new Vector2(900, 480) + 300 * new Vector2(MathF.Cos(way / 300), MathF.Sin(way / 300));
                    s.Step(Dt);
                    seen.UnionWith(s.Husks);
                }
                Console.WriteLine($"{name}, 12000 DIP from {full}: left {seen.Count - full}, {s.Husks.Count} there at the end, {before.Count(s.Husks.Contains)} of the first");
            }
    }

    /// <summary>With many husks about, a wander goes to an old one and breaks it: prints the husks before and after.</summary>
    public static void RunHuskVisit()
    {
        var field = new Playfield(new[] { new Rect(0, 0, 1200, 800), new Rect(1200, 300, 1200, 800) });
        foreach (int seed in new[] { 3, 11, 29 })
        {
            var s = NewScene(stir: false);
            s.Field = field; s.P = new Vector2(900, 450); s.OpaqueWater = false; s.HideEyes = false;
            s.StayOnScreen = Environment.GetEnvironmentVariable("DS_TOSS_STAY") != null;
            for (double t = 0; t < 3; t += Dt) s.Step(Dt);
            s.Reseed(seed);
            // DS_VISIT_EDGE: the oldest lies at a screen's edge, too near to stand on: it should be passed over.
            if (Environment.GetEnvironmentVariable("DS_VISIT_EDGE") != null) s.TestPlaceHusk(new Vector2(4, 400));
            foreach (var at in new Vector2[] { new(1500, 500), new(400, 600), new(300, 250), new(700, 700), new(1600, 800),
                                               new(1000, 200), new(1300, 650), new(520, 380) })
                s.TestPlaceHusk(at);
            var before = s.Husks.Select(h => h.Center).ToList();
            s.TestWanderNow();
            s.PlanRoam(Array.Empty<Rect>(), (_, _) => 0f);
            bool went = s.TestRoaming;
            double time = 0;
            for (; time < 30 && s.TestRoaming; time += Dt) s.Step(Dt);
            var gone = before.Where(c => !s.Husks.Any(h => Vector2.Distance(h.Center, c) < 1)).ToList();
            Console.WriteLine(FormattableString.Invariant(
                $"seed {seed}: went={went}, {time:0.0} s, husks {before.Count} -> {s.Husks.Count}, broke {string.Join(" ", gone.Select(c => $"({c.X:0},{c.Y:0})"))}, cube at ({s.P.X:0},{s.P.Y:0})"));
        }

        // Few husks: tidies up any of them, the likelier the less bored: about 80% of the wanders at 0.2,
        // none at 1 (but for one that happens to lie in the way).
        // The left half of the first monitor is busy: it must not stay there after breaking the one on it.
        foreach (bool stay in new[] { false, true })
            foreach (float boredom in new[] { 0.2f, 0.6f, 1f })
            {
                int here = 0, there = 0, stuck = 0;
                const int Runs = 60;
                for (int seed = 1; seed <= Runs; seed++)
                {
                    var s = NewScene(stir: false);
                    s.Field = stay ? new Playfield(new[] { field.Areas[0] }) : field;
                    s.P = new Vector2(900, 450); s.OpaqueWater = false; s.HideEyes = false; s.StayOnScreen = stay;
                    for (double t = 0; t < 1; t += Dt) s.Step(Dt);
                    s.Reseed(seed);
                    Vector2 a = new(400, 600), b = new(1700, 700), c = new(300, 200);
                    s.TestPlaceHusk(a); s.TestPlaceHusk(b); s.TestPlaceHusk(c);
                    var laid = s.Husks.ToArray();       // themselves, not their places: a trail may leave a new one there
                    s.TestBoredom(boredom);
                    s.TestWanderNow();
                    float Busy(Vector2 at, float half) => at.X - half < 600 ? 1 : 0;
                    s.PlanRoam(Array.Empty<Rect>(), Busy);
                    for (double t = 0; t < 40 && s.TestRoaming; t += Dt) s.Step(Dt);
                    for (double t = 0; t < 5; t += Dt) s.Step(Dt);
                    if (!s.TestRoaming) s.PlanRoam(Array.Empty<Rect>(), Busy);
                    for (double t = 0; t < 40 && s.TestRoaming; t += Dt) s.Step(Dt);
                    if (Busy(s.P, 0) > 0) stuck++;
                    if (!s.Husks.Contains(laid[0])) here++;
                    if (!s.Husks.Contains(laid[1])) there++;
                    if (!s.Husks.Contains(laid[2])) here++;
                }
                Console.WriteLine(FormattableString.Invariant(
                    $"stay={stay}, boredom {boredom}: of {Runs} wanders broke {here} husks here, {there} on the other monitor; left on a busy spot {stuck}"));
            }
    }

    /// <summary>
    /// A game's map: plain patches that turn up anywhere and are gone at the next look, under a title bar that
    /// makes the middle of the top edge the least cluttered. Prints the trips made and where it ends up, then
    /// again after a drag, once a patch lasts, and once a window moved. Run with <c>--edge-stay-test [seed...]</c>.
    /// </summary>
    public static void RunEdgeStay(int[] seeds)
    {
        foreach (int seed in seeds.Length > 0 ? seeds : new[] { 3, 11, 29, 41 })
            foreach (bool patches in new[] { true, false })
            {
                var s = NewScene(stir: false);
                s.Field = new Playfield(new[] { new Rect(0, 0, 1920, 1140) });
                s.P = new Vector2(900, 600); s.OpaqueWater = false; s.HideEyes = false; s.NoAutoActs = true;
                s.Reseed(seed);
                var layout = new List<Rect> { new(0, 0, 1920, 1140) };
                double now = 0;
                Vector2? lasting = null;
                float Busy(Vector2 c, float half)
                {
                    if (lasting is { } l && Vector2.Distance(c, l) < 60) return 0;
                    int slot = (int)(now / 20);         // the map moves every 20 s
                    return patches && new Random(HashCode.Combine(slot, (int)c.X / 40, (int)c.Y / 40)).Next(40) == 0 ? 0 : 0.6f;
                }
                float Clutter(Vector2 c, float half) => c.Y < 100 && c.X is > 600 and < 1300 ? 0.4f : 0.8f;
                string Run(double seconds)
                {
                    int trips = 0;
                    double last = 0, check = 0;
                    bool was = s.TestRoaming;
                    for (double t = 0; t < seconds; t += Dt, now += Dt)
                    {
                        if (s.ReadyToRoam && t >= check) { check = t + 2; s.PlanRoam(layout, Busy, Clutter); }
                        if (s.TestRoaming && !was) { trips++; last = t; }
                        was = s.TestRoaming;
                        s.Step(Dt);
                    }
                    return FormattableString.Invariant($"{trips} trips, last at {last:0} s, at ({s.P.X:0},{s.P.Y:0}) edge={s.TestEdgeStay}");
                }
                Console.WriteLine($"seed {seed}, patches {patches}: {Run(280)}");
                s.Interrupt(); s.Dragging = true; s.DragTarget = new Vector2(500, 500);
                Run(2);
                s.Dragging = false;
                Console.WriteLine($"  dragged to (500,500): {Run(200)}");
                var clicked = s.P;
                s.MoveAwayFrom(clicked + new Vector2(5, 5), layout, Busy);
                string after = Run(200);
                Console.WriteLine($"  clicked away: {after}, {Vector2.Distance(s.P, clicked):0} away {(Vector2.Distance(s.P, clicked) > 100 ? "ok" : "BAD")}");
                lasting = new Vector2(1500, 800);
                Console.WriteLine($"  lasting patch at (1500,800): {Run(500)}");
                lasting = null;
                Console.WriteLine($"  gone again: {Run(200)}");
                layout = new List<Rect> { new(0, 0, 900, 1140) };
                lasting = new Vector2(300, 300);
                Console.WriteLine($"  window moved, plain at (300,300): {Run(60)}");
            }
    }

    /// <summary>
    /// Sizing itself to the free space: open desk, a small gap only, something turning up beside it, nothing free,
    /// the wheel and the switch off again; then what the searches cost on the real screen. <c>--fit-test</c>.
    /// </summary>
    public static void RunFit()
    {
        var area = new Rect(0, 0, 1920, 1140);
        int bad = 0;
        foreach (int seed in new[] { 3, 11, 29, 41, 53, 67, 71, 83 })
        {
            var s = NewScene(stir: false);
            s.Field = new Playfield(new[] { area });
            s.P = new Vector2(900, 600); s.OpaqueWater = false; s.HideEyes = false; s.NoAutoActs = true;
            s.Reseed(seed);
            var layout = new List<Rect> { area };
            // Free: a square of this half width round a centre; null: all of it.
            (Vector2 c, float half)? free = null;
            float Busy(Vector2 c, float half) =>
                free is not { } f || Math.Abs(c.X - f.c.X) + half <= f.half && Math.Abs(c.Y - f.c.Y) + half <= f.half ? 0 : 0.6f;
            void Run(double seconds)
            {
                double check = 0;
                for (double t = 0; t < seconds; t += Dt)
                {
                    if (s.ReadyToRoam && t >= check) { check = t + 2; s.PlanRoam(layout, Busy); }
                    s.Step(Dt);
                }
            }
            void Expect(string what, float size, bool edge = false)
            {
                bool ok = MathF.Abs(s.Size - size) < 0.01f && s.TestEdgeStay == edge &&
                          Vector2.Distance(s.Field!.Confine(s.P, s.BodyRadius).p, s.P) < 0.5f;
                if (!ok) bad++;
                Console.WriteLine(FormattableString.Invariant(
                    $"seed {seed}, {what}: size {s.Size:0.00} (want {size:0.00}), at ({s.P.X:0},{s.P.Y:0}), edge={s.TestEdgeStay} {(ok ? "ok" : "BAD")}"));
            }
            float R = s.BodyRadius;                     // at size 1
            Run(20); Expect("off", 1);
            s.FitSize = true;
            Run(60); Expect("open desk", 1.3f);
            free = (s.P, R + 5);
            layout = new List<Rect> { area, area };
            Run(10); Expect("crowded where it is", 1);
            float g = R * 0.7f + 6;                     // on a spot of the smallest size's grid, too tight for size 1
            free = (new Vector2(g + 40 * 34, g + 40 * 7), R * 0.85f + 4.5f);
            layout = new List<Rect> { area };
            Run(60); Expect("one small gap", 0.85f);
            free = (new Vector2(-900, 0), 0);
            layout = new List<Rect> { area, area };
            Run(60); Expect("nothing free", 0.7f, edge: true);
            s.ScaleSize(1.1f);                          // a notch: the size it shows and the user's, each by as much
            Run(3); Expect("a wheel notch while squeezed", 0.77f, edge: true);
            if (MathF.Abs(s.UserSize - 1.1f) > 0.001f) { bad++; Console.WriteLine($"user's size {s.UserSize:0.00} BAD"); }
            s.SetSize(1.8f);
            Run(3); Expect("set", 1.8f, edge: true);
            s.FitSize = false;
            free = null;
            layout = new List<Rect> { area };
            Run(30); Expect("off again", 1.8f);
        }
        Console.WriteLine(bad == 0 ? "all ok" : $"{bad} BAD");

        var px = new Int32Rect(0, 0, 1920, 1080);
        var one = ScreenCapture.Grab(px);
        Thread.Sleep(200);
        var two = ScreenCapture.Grab(px);
        if (one == null || two == null) { Console.WriteLine("no capture"); return; }
        foreach (float size in new[] { 1f, 0.7f })
        {
            double half = NewScene(stir: false).BodyRadius * size + 4;
            int n = 0, plain = 0;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (double y = half; y <= px.Height - half; y += 40)
                for (double x = half; x <= px.Width - half; x += 40, n++)
                    if (Math.Max(Math.Max(two.Busyness(x, y, half, 0), one.Busyness(x, y, half, 0)), two.Changed(one, x, y, half, 0)) <= 0.02f) plain++;
            Console.WriteLine(FormattableString.Invariant($"whole-screen search at {size}: {n} spots, {plain} plain, {sw.Elapsed.TotalMilliseconds:0.0} ms"));
        }
    }

    public static void RunToss(string dir)
    {
        Directory.CreateDirectory(dir);
        ToyScene.TossKind = Environment.GetEnvironmentVariable("DS_TOSS_KIND") switch { "plane" => 1, "junk" => 2, _ => 0 };
        var rows = new List<List<byte[]>>();
        using var cam = new Camera();
        // Two monitors, the second lower down: flights may cross, never through the gap.
        var mons = Environment.GetEnvironmentVariable("DS_TOSS_SMALL") != null
            ? new[] { new Rect(400, 100, 900, 600) }                   // one small screen: many trial flights fail
            : new[] { new Rect(0, 0, 1200, 800), new Rect(1200, 300, 1200, 800) };
        var field = new Playfield(mons);
        // Where the cursor is for each throw (null: none on screen), aimed at, across the monitors too.
        var cursors = new Vector2?[] { new(500, 300), new(1500, 650), new(300, 650), new(1100, 150), new(1900, 900), null };
        var seeds = new[] { 3, 11, 29, 41, 53, 67 };
        for (int si = 0; si < seeds.Length; si++)
        {
            int seed = seeds[si];
            var cursorAt = cursors[si];
            var home = new Vector2(900, 450);
            double planMs = 0;
            ToyScene Toss()
            {
                var s = NewScene(stir: false);
                s.Field = field; s.P = home; s.OpaqueWater = false; s.HideEyes = false;
                for (double t = 0; t < 3; t += Dt) s.Step(Dt);
                s.Reseed(seed);
                s.Cursor = cursorAt;
                s.StayOnScreen = Environment.GetEnvironmentVariable("DS_TOSS_STAY") != null;   // kept to its own monitor
                // DS_TOSS_HUSKS=<n>: that many husks already lying about (8 or more: junk goes for an old one).
                int lying = int.TryParse(Environment.GetEnvironmentVariable("DS_TOSS_HUSKS"), out int nh) ? nh : 0;
                foreach (var at in new Vector2[] { new(400, 600), new(1500, 500), new(300, 250), new(700, 700), new(1600, 800),
                                                   new(1000, 200), new(1300, 650), new(520, 380), new(1150, 450), new(650, 480) }.Take(lying))
                    s.TestPlaceHusk(at);
                // DS_TOSS_AT=x,y;x,y: husks at those spots as well (in the way of a throw, say).
                foreach (var spot in (Environment.GetEnvironmentVariable("DS_TOSS_AT") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
                    if (spot.Split(',') is [var sx, var sy]) s.TestPlaceHusk(new Vector2(float.Parse(sx), float.Parse(sy)));
                var sw = System.Diagnostics.Stopwatch.StartNew();
                s.TestAct("Toss");
                planMs = sw.Elapsed.TotalMilliseconds;
                return s;
            }
            var scene = Toss();
            // Probe run: how long until it rests, where, and the sharpest turn on its way (over 0.1 s).
            var probe = Toss();
            double end = 0;
            bool thrown = false;
            var track = new List<Vector2>();
            float way = 0, top = 0, turn = 0;
            var seenTrack = new List<Vector2>();
            (double w, double h) areaSize = default;
            float outside = float.MinValue, shift = 0;
            int peaks = 0;
            var heights = new List<float>();
            int tries = ToyScene.TossTries;
            double flightMs = 0, flightMax = 0;
            int flightSteps = 0;
            bool aimed = ToyScene.TossAimed;
            int husksBefore = probe.Husks.Count;
            ToyScene.TossTouchLog.Clear();
            ToyScene.LogTouches = true;
            var jitter = Environment.GetEnvironmentVariable("DS_TOSS_JITTER") != null ? new Random(seed) : null;   // uneven frames, as on screen
            while (end < 30 && (!thrown || probe.FlyerHusk != null))
            {
                double sdt = jitter != null ? jitter.NextDouble() * (1 / 30.0 - 1 / 144.0) + 1 / 144.0 : Dt;
                var stepWatch = System.Diagnostics.Stopwatch.StartNew();
                probe.Step(sdt); end += sdt;
                if (probe.FlyerHusk != null) { flightMs += stepWatch.Elapsed.TotalMilliseconds; flightSteps++; flightMax = Math.Max(flightMax, stepWatch.Elapsed.TotalMilliseconds); }
                thrown |= probe.FlyerHusk != null;
                if (probe.FlyerHusk != null) turn = MathF.Max(turn, probe.FlyerTurn);
                if (probe.FlyerSeenAt is { } fq) seenTrack.Add(fq);
                shift = MathF.Max(shift, probe.FlyerShift);
                if (probe.FlyerHusk is { } fb && probe.FlyerArea is { } ar)
                {
                    areaSize = (ar.Width, ar.Height);
                    var bb = fb.Bounds;
                    outside = MathF.Max(outside, (float)Math.Max(Math.Max(ar.X - bb.X, bb.Right - ar.Right), Math.Max(ar.Y - bb.Y, bb.Bottom - ar.Bottom)));
                }
                if (probe.FlyerGround is not { } g) continue;
                if (track.Count > 0) way += Vector2.Distance(track[^1], g);
                track.Add(g);
                heights.Add(probe.FlyerHeight);
                top = MathF.Max(top, probe.FlyerHeight);
                if (heights.Count >= 3 && heights[^2] > heights[^3] && heights[^2] >= heights[^1] && heights[^2] > 5) peaks++;
            }
            var rest = probe.Husks.Count > 0 ? probe.Husks[^1].Center : home;
            // On-screen speed per step (DIPs/s) and its sharpest change between steps.
            var sp = seenTrack.Zip(seenTrack.Skip(1), (a, b) => (b - a) / (float)Dt).ToList();
            float jerk = sp.Zip(sp.Skip(1), (a, b) => (b - a).Length()).DefaultIfEmpty().Max();
            var speeds = sp.Select(v => v.Length()).ToList();
            Console.WriteLine(FormattableString.Invariant($"  layer {areaSize.w:0}x{areaSize.h:0} DIPs, drawn past its edge by {outside:0} DIPs (<= 0: inside), start off plan by {shift:0} DIPs"));
            Console.WriteLine(FormattableString.Invariant($"  screen speed min {speeds.Take(speeds.Count * 3 / 4).DefaultIfEmpty().Min():0} max {speeds.DefaultIfEmpty().Max():0}, biggest step change {jerk:0} DIPs/s"));
            var slowAt = speeds.Select((v, i) => (v, i)).Where(x => x.i < speeds.Count * 3 / 4 && x.v < 25).Select(x => x.i).ToList();
            if (slowAt.Count > 0) Console.WriteLine($"  slow (<25 DIPs/s on screen) steps: {slowAt.Count}, first at {slowAt[0] * Dt:0.00} s");
            if (ToyScene.TossTouchLog.Count > 0) Console.WriteLine("  floor touches: " + string.Join(" ", ToyScene.TossTouchLog.Where((_, i) => i % 10 == 0).Select(t => FormattableString.Invariant($"({t.X:0},{t.Y:0})"))));
            Console.WriteLine(FormattableString.Invariant($"  plan {planMs:0.0} ms (tries {tries}); flight step avg {flightMs / Math.Max(1, flightSteps):0.000} ms, max {flightMax:0.00} ms over {flightSteps} steps"));
            string aimNote = (husksBefore > 0 ? $" husks {husksBefore} -> {probe.Husks.Count}" : "") + (aimed ? FormattableString.Invariant($" aimed, rests {Vector2.Distance(rest, cursorAt!.Value):0} DIPs from the cursor") : "");
            Console.WriteLine(FormattableString.Invariant(
                $"seed {seed}: tries {tries}{aimNote}, thrown={thrown}, rests after {end:0.0} s at ({rest.X:0},{rest.Y:0}), flew {way:0} DIPs, top {top:0} DIPs up, {peaks} swoop(s), quickest turn {turn * 180 / MathF.PI:0} deg/step"));
            var mid = new Vector2(1200, 550);
            float scale = 0.9f * Cell / 2400;
            var outlines = mons.Select(m => new List<Vector2>
            {
                new((float)m.Left, (float)m.Top), new((float)m.Right, (float)m.Top),
                new((float)m.Right, (float)m.Bottom), new((float)m.Left, (float)m.Bottom), new((float)m.Left, (float)m.Top),
            }).ToList();
            var trail = new List<Vector2>();
            var frames = new List<byte[]>();
            double time = 0;
            for (int i = 0; i < Columns - 1; i++)
            {
                double at = (end + 0.3) * i / (Columns - 2);
                for (; time < at - 1e-9; time += Dt) { scene.Step(Dt); if (scene.FlyerHusk is { } fh) trail.Add(fh.Center); }
                frames.Add(cam.Shoot(scene, mid, scale, outlines.Append(trail.ToList()).ToList()));
            }
            frames.Add(cam.Shoot(scene, rest, 3f));     // the plane up close
            rows.Add(frames);
        }
        WriteSheet(Path.Combine(dir, "toss.png"), rows.ToArray());
    }

    // ---------------------------------------------------------------- husk test

    /// <summary>
    /// A row per act that can leave a husk: the act at the moment the pose is kept, the toy gliding off
    /// (the husk showing as it clears), the husk alone, then the cursor sweeping across it and the chips.
    /// Run with <c>--husk-test &lt;dir&gt;</c>.
    /// </summary>
    public static void RunHusks(string dir)
    {
        Directory.CreateDirectory(dir);
        var rows = new List<List<byte[]>>();
        foreach (var act in ToyScene.HuskActNames)
        {
            var scene = NewScene(stir: false);
            scene.OpaqueWater = false;
            scene.HideEyes = false;
            for (double t = 0; t < WarmUp; t += Dt) scene.Step(Dt);
            scene.Reseed(Seed + 1);
            scene.TestHuskAct(act);
            using var cam = new Camera();
            var frames = new List<byte[]>();
            var home = scene.P;
            double time = 0;
            // Play the act out (and the cube back together after a rearrange).
            for (; time < 12 && (scene.Acting || scene.State != ToyState.Intact); time += Dt)
            {
                scene.Step(Dt);
                if (frames.Count == 0 && time > 0.2 && scene.HasPendingHusk) frames.Add(cam.Shoot(scene, home, Scale));
            }
            if (frames.Count == 0) frames.Add(cam.Shoot(scene, home, Scale));
            for (double t = 0; t < 0.5; t += Dt) scene.Step(Dt);
            // Slide off to the right a step at a time.
            for (int i = 1; i <= 4; i++)
            {
                scene.P = home + new Vector2(14 * i, 0);
                scene.Step(Dt);
                frames.Add(cam.Shoot(scene, home, Scale));
            }
            scene.P = home + new Vector2(200, 0);
            for (double t = 0; t < 0.6; t += Dt) scene.Step(Dt);   // fades in
            frames.Add(cam.Shoot(scene, home, Scale));
            // The cursor sweeps in from the left.
            scene.Cursor = home + new Vector2(-60, 0);
            scene.Step(Dt);
            scene.Cursor = home + new Vector2(-50, 0);
            scene.Step(Dt);
            for (int i = 0; i < 8 && scene.Husks.Count > 0; i++) { scene.Cursor += new Vector2(15, 0); scene.Step(Dt); }
            foreach (double at in new[] { 0.0, 0.1, 0.25, 0.5 })
            {
                double start = 0;
                for (; start < at - 1e-9; start += Dt) scene.Step(Dt);
                frames.Add(cam.Shoot(scene, home, Scale));
            }
            while (frames.Count < Columns) frames.Add(cam.Shoot(scene, home, Scale));
            rows.Add(frames.Take(Columns).ToList());
        }
        WriteSheet(Path.Combine(dir, "husks.png"), rows.ToArray());

        // The cursor moving onto a rearranged shape: the pieces drop onto the desk, it pulls back into the cube, or it takes another shape.
        // A row per seed; the last row's cursor is on the cube from the start and only leaves: nothing breaks.
        rows.Clear();
        for (int seed = 1; seed <= 10; seed++)
        {
            bool leaving = seed == 10;
            var scene = NewScene(stir: false);
            scene.OpaqueWater = false;
            scene.HideEyes = false;
            for (double t = 0; t < WarmUp; t += Dt) scene.Step(Dt);
            scene.Reseed(Seed + seed);
            var home = scene.P;
            scene.Cursor = home + new Vector2(leaving ? 0 : -150, 0);
            scene.Step(Dt);
            scene.TestHuskAct("Morph");
            using var cam = new Camera();
            var frames = new List<byte[]>();
            double broke = -1;
            bool dropped = false, changed = false;
            double[] shots = { 0, 0.1, 0.2, 0.35, 0.5, 0.8, 1.5, 2.6, 4 };
            for (double time = 0; time < 9 && frames.Count < Columns; time += Dt)
            {
                if (time > 2.4 && broke < 0) scene.Cursor += new Vector2(leaving ? 4 : 10, 0);
                if (frames.Count == 0 && time > 2.4) frames.Add(cam.Shoot(scene, home, Scale * 0.7f));
                double was = scene.TestStateTime;
                scene.Step(Dt);
                changed |= time > 2.4 && broke < 0 && !scene.TestMorphDropped && scene.State == ToyState.Shattered && scene.TestStateTime < was;
                dropped |= scene.TestMorphDropped;
                if (broke < 0 && time > 2.4 && (dropped || changed || leaving || scene.State != ToyState.Shattered)) broke = time;
                if (broke >= 0 && frames.Count <= shots.Length && time >= broke + shots[frames.Count - 1]) frames.Add(cam.Shoot(scene, home, Scale * 0.7f));
            }
            for (double t = 0; t < 8; t += Dt) scene.Step(Dt);     // all of them end whole
            Console.WriteLine($"morph touch {seed}: {(dropped ? "dropped" : changed ? "changed" : leaving ? "left alone" : "pulled back")} at {broke:0.00} s, whole={scene.State == ToyState.Intact}, copies waiting={scene.HasPendingHusk}");
            while (frames.Count < Columns) frames.Add(cam.Shoot(scene, home, Scale * 0.7f));
            rows.Add(frames);
        }
        WriteSheet(Path.Combine(dir, "morph_touch.png"), rows.ToArray());

        // A trail: the toy gliding a long way right, zoomed out, a frame every 0.6 s, then the cursor across it.
        {
            var scene = NewScene(stir: false);
            scene.OpaqueWater = false;
            scene.HideEyes = false;
            for (double t = 0; t < WarmUp; t += Dt) scene.Step(Dt);
            var home = scene.P;
            scene.TestTrail(home + new Vector2(220, 0));
            using var cam = new Camera();
            var frames = new List<byte[]>();
            var view = home + new Vector2(90, 0);
            double time = 0;
            for (; time < 10 && scene.TestRoaming; time += Dt)
            {
                scene.Step(Dt);
                if (frames.Count < 7 && time >= 0.6 * (frames.Count + 1)) frames.Add(cam.Shoot(scene, view, 0.9f));
            }
            for (double t = 0; t < 0.6; t += Dt) scene.Step(Dt);
            frames.Add(cam.Shoot(scene, view, 0.9f));
            scene.Cursor = home + new Vector2(-30, 0);
            scene.Step(Dt);
            for (int i = 0; i < 4; i++) { scene.Cursor += new Vector2(20, 0); scene.Step(Dt); }
            for (double t = 0; t < 0.1; t += Dt) scene.Step(Dt);
            frames.Add(cam.Shoot(scene, view, 0.9f));
            for (double t = 0; t < 1.5; t += Dt) scene.Step(Dt);   // the chips gone: the ones not touched stay
            while (frames.Count < Columns) frames.Add(cam.Shoot(scene, view, 0.9f));
            var rows2 = new List<List<byte[]>> { frames.Take(Columns).ToList() };

            // A throw to the right: a frame every 0.08 s, then once it has stopped.
            scene = NewScene(stir: false);
            scene.OpaqueWater = false;
            scene.HideEyes = false;
            for (double t = 0; t < WarmUp; t += Dt) scene.Step(Dt);
            scene.P = new Vector2(60, 300);
            home = scene.P;
            scene.TestThrowTrail(new Vector2(500, 0));
            frames = new List<byte[]>();
            view = home + new Vector2(340, 0);
            for (time = 0; time < 3; time += Dt)
            {
                scene.Step(Dt);
                if (frames.Count < 8 && time >= 0.08 * (frames.Count + 1)) frames.Add(cam.Shoot(scene, view, 0.28f));
            }
            frames.Add(cam.Shoot(scene, view, 0.28f));
            frames.Add(cam.Shoot(scene, scene.Husks.Count > 0 ? scene.Husks.Aggregate(Vector2.Zero, (a, h) => a + h.Center) / scene.Husks.Count : view, 1.2f));   // the trail up close
            rows2.Add(frames.Take(Columns).ToList());
            WriteSheet(Path.Combine(dir, "trail.png"), rows2.ToArray());
        }
    }

    /// <summary>
    /// Red husks going off: a sheet per layout (R red, p plain, the cube left of the row), a frame per row, the cursor
    /// touching the last one. Then many blasts by a screen edge, counting the cube's breaks (should be none).
    /// Run with <c>--hot-test &lt;dir&gt;</c>.
    /// </summary>
    public static void RunHot(string dir)
    {
        const int W = 900, H = 220;
        Directory.CreateDirectory(dir);
        using var cam = new Camera();
        foreach (var row in new[] { "Rpp", "ppRpp", "pRpRp" })
        {
            var s = NewScene(stir: false);
            s.OpaqueWater = false; s.HideEyes = false;
            for (double t = 0; t < WarmUp; t += Dt) s.Step(Dt);
            var home = s.P;
            float gap = 2.2f * s.BodyRadius;
            for (int i = 0; i < row.Length; i++) s.TestPlaceHusk(home + new Vector2(gap * (i + 1.2f), 0), row[i] == 'R');
            var view = home + new Vector2(120, 0);
            var px = new List<byte>(cam.Shoot(s, view, 2, W, H, null));
            int red = row.LastIndexOf('R');
            s.Cursor = home + new Vector2(gap * (red + 1.2f), 60); s.Step(Dt);
            s.Cursor = home + new Vector2(gap * (red + 1.2f), 0); s.Step(Dt);
            float top = 0;
            for (int f = 0; f < 60; f++)
            {
                if (f is 1 or 3 or 5 or 7 or 10 or 14) px.AddRange(cam.Shoot(s, view, 2, W, H, null));
                s.Step(Dt);
                top = MathF.Max(top, s.Vel.Length());
            }
            File.WriteAllBytes(Path.Combine(dir, $"hot_{row}.png"), IconExport.EncodePng(W, H * 7, px.ToArray()));
            Console.WriteLine(FormattableString.Invariant($"{row}: left {s.Husks.Count}, cube moved {s.P.X - home.X:0},{s.P.Y - home.Y:0}, husks at {string.Join(" ", s.Husks.Select(k => $"{(k.Center.X - home.X) / gap - 0.2f:0.00}"))}, top speed {top:0}, {s.State}"));
        }

        int broke = 0;
        for (int seed = 0; seed < 100; seed++)
        {
            var s = NewScene(stir: false);
            s.Reseed(seed);
            s.P = new Vector2(25, 300);
            for (int k = 0; k < 6; k++)
            {
                for (int i = 0; i < 5; i++) s.TestPlaceHusk(s.P + new Vector2(45 * (i + 1), 0), hot: true);
                s.Cursor = s.P + new Vector2(45, 0);
                for (double t = 0; t < 1; t += Dt) { s.Step(Dt); s.Cursor = null; if (s.State != ToyState.Intact) { broke++; break; } }
                if (s.State != ToyState.Intact) break;
            }
        }
        Console.WriteLine($"by the edge: {broke} of 100 broke");
    }

    // ---------------------------------------------------------------- husk gif

    /// <summary>
    /// Frames for a showcase GIF of a throw trail: the toy thrown across, five husks left mid-flight,
    /// then a pointer sweeping through them. Writes <c>frame_0000.png</c>... at 30 fps into
    /// <paramref name="dir"/>, framed to the whole trail. Run with <c>--husk-gif &lt;dir&gt;</c>.
    /// </summary>
    public static void RunHuskGif(string dir)
    {
        const int W = 720, H = 300, StepsPerFrame = 2;   // 60 Hz steps, 30 fps frames
        float ThrowSpeed = float.TryParse(Environment.GetEnvironmentVariable("DS_THROW"), out var v) ? v : 250;
        Directory.CreateDirectory(dir);
        foreach (var old in Directory.GetFiles(dir, "frame_*.png")) File.Delete(old);

        // The run, played twice from the same seed: once to find the framing, once to shoot it.
        void Play(Action<ToyScene, Vector2?> frame)
        {
            var scene = NewScene(stir: false);
            scene.Field = new Playfield(new[] { new Rect(0, 0, 1400, 600) });
            scene.OpaqueWater = false;
            scene.HideEyes = false;
            scene.P = new Vector2(120, 300);
            for (double t = 0; t < WarmUp; t += Dt) scene.Step(Dt);
            scene.P = new Vector2(120, 300);
            Vector2? pointer = null;
            void Run(int frames, Func<int, Vector2?>? move = null)
            {
                for (int f = 0; f < frames; f++)
                {
                    for (int s = 0; s < StepsPerFrame; s++)
                    {
                        if (move != null) { pointer = move(f * StepsPerFrame + s); scene.Cursor = pointer; }
                        scene.Step(Dt);
                    }
                    frame(scene, pointer);
                }
            }
            Run(15);                                          // sitting still a moment
            scene.TestThrowTrail(new Vector2(ThrowSpeed, 0));
            int flight = 0;
            for (; flight < 150 && (scene.Vel.Length() > 5 || flight < 30); flight++) Run(1);
            Run(24);                                          // settled, the trail behind it
            if (scene.Husks.Count > 0)
            {
                float y = scene.Husks.Average(k => k.Center.Y);
                float x0 = scene.Husks.Min(k => k.Center.X - k.Radius) - 40;
                float x1 = scene.Husks.Max(k => k.Center.X + k.Radius) + 10;
                int steps = (int)((x1 - x0) / (450 * Dt));   // 450 DIP/s, slow enough not to read as a throw
                Run(steps / StepsPerFrame + 1, i => new Vector2(x0 + (x1 - x0) * Math.Min(1f, i / (float)steps), y));
            }
            Run(45);                                          // the chips fall away
        }

        // Pass 1: the extent of everything drawn, for the framing.
        float minX = float.MaxValue, maxX = float.MinValue, minY = float.MaxValue, maxY = float.MinValue;
        Play((scene, _) =>
        {
            void Take(Vector2 p, float r) { minX = Math.Min(minX, p.X - r); maxX = Math.Max(maxX, p.X + r); minY = Math.Min(minY, p.Y - r); maxY = Math.Max(maxY, p.Y + r); }
            Take(scene.ShownCentre, scene.BodyRadius * 1.3f);
            foreach (var k in scene.Husks) if (!k.Broken) Take(k.Center, k.Radius);
        });
        var centre = new Vector2((minX + maxX) / 2, (minY + maxY) / 2);
        float scale = Math.Min(W * 0.9f / (maxX - minX), H * 0.8f / (maxY - minY));

        // Pass 2: the same run, shot.
        using var cam = new Camera();
        int n = 0;
        Play((scene, pointer) =>
            File.WriteAllBytes(Path.Combine(dir, $"frame_{n++:0000}.png"),
                IconExport.EncodePng(W, H, cam.Shoot(scene, centre, scale, W, H, pointer))));
        Console.WriteLine(FormattableString.Invariant($"{n} frames, scale {scale:0.00}, x {minX:0}..{maxX:0}"));
    }

    // ---------------------------------------------------------------- water colours

    /// <summary>
    /// Showcase tables of water colours: the default blue then hues every 30 degrees, the same toy and
    /// pose in each. One table per backdrop (dark, light) and liquid (see-through, opaque):
    /// <c>water_dark_clear.png</c> and so on. Run with <c>--water-sheet &lt;dir&gt;</c>.
    /// </summary>
    public static void RunWaterSheet(string dir)
    {
        const int Cols = 6, Rows = 2;
        Directory.CreateDirectory(dir);
        var colours = new List<Rgb> { ToyScene.DefaultWater };
        for (int i = 0; i < Cols * Rows - 1; i++) colours.Add(ToyScene.FromHsv(i * 360f / (Cols * Rows - 1), 0.85f, 1));
        var backdrops = new[] { ("dark", new Color4(28 / 255f, 32 / 255f, 38 / 255f, 1)), ("light", new Color4(236 / 255f, 239 / 255f, 243 / 255f, 1)) };
        using var cam = new Camera();
        int w = Cell * Cols, h = Cell * Rows;
        foreach (var (backName, backdrop) in backdrops)
            foreach (bool opaque in new[] { false, true })
            {
                cam.Backdrop = backdrop;
                var px = new byte[w * h * 4];
                for (int i = 0; i < colours.Count; i++)
                {
                    var scene = NewScene(stir: false);
                    scene.OpaqueWater = opaque;
                    scene.HideEyes = false;
                    scene.WaterColor = colours[i];
                    for (double t = 0; t < WarmUp; t += Dt) scene.Step(Dt);
                    var cell = cam.Shoot(scene, null, 2.6f);
                    int col = i % Cols, row = i / Cols;
                    for (int y = 0; y < Cell; y++)
                        Buffer.BlockCopy(cell, y * Cell * 4, px, ((row * Cell + y) * w + col * Cell) * 4, Cell * 4);
                }
                File.WriteAllBytes(Path.Combine(dir, $"water_{backName}_{(opaque ? "opaque" : "clear")}.png"), IconExport.EncodePng(w, h, px));
            }
    }
}
