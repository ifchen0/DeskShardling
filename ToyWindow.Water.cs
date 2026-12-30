using System.Runtime.InteropServices;
using Microsoft.Win32;
using static DeskShardling.Win32;

namespace DeskShardling;

/// <summary>
/// Water colour: the default blue, the Windows accent colour (followed as it changes), random (the
/// recolour trick keeps its last colour), or one picked in the standard colour dialog.
/// Kept in the settings as "Default", "Accent", "Random" or "#RRGGBB".
/// </summary>
internal sealed partial class ToyWindow
{
    private const int MenuWaterDefault = 30, MenuWaterAccent = 31, MenuWaterCustom = 32, MenuWaterOpaque = 33,
                      MenuWaterRandom = 34, MenuStayOnScreen = 35, MenuSounds = 36, MenuFitSize = 37, MenuFigures = 38;

    // The colour dialog's 16 custom swatches, kept for the session (native memory it writes into).
    private static readonly IntPtr CustomSwatches = NewSwatches();

    private static IntPtr NewSwatches()
    {
        var p = Marshal.AllocHGlobal(16 * sizeof(int));
        for (int i = 0; i < 16; i++) Marshal.WriteInt32(p, i * sizeof(int), 0xFFFFFF);   // white
        return p;
    }

    /// <summary>The water group of Settings: colour choice, then opacity.</summary>
    private void AddWaterItems(IntPtr menu)
    {
        string w = _settings.WaterColor;
        bool custom = Settings.ParseHex(w) != null;
        AppendMenu(menu, MF_STRING | (w == Settings.DefaultWater ? MF_CHECKED : 0), MenuWaterDefault, "Water: blue (default)");
        AppendMenu(menu, MF_STRING | (w == Settings.AccentWater ? MF_CHECKED : 0), MenuWaterAccent, "Water: Windows accent colour");
        AppendMenu(menu, MF_STRING | (w == Settings.RandomWater ? MF_CHECKED : 0), MenuWaterRandom, "Water: random (changes with the recolour trick)");
        AppendMenu(menu, MF_STRING | (custom ? MF_CHECKED : 0), MenuWaterCustom, custom ? $"Water: custom ({w})…" : "Water: custom…");
        AppendMenu(menu, MF_STRING | (_settings.OpaqueWater ? MF_CHECKED : 0), MenuWaterOpaque, "Opaque water");
        AppendMenu(menu, MF_SEPARATOR, 0, null);
        AppendMenu(menu, MF_STRING | (_settings.StayOnScreen ? MF_CHECKED : 0), MenuStayOnScreen, "Stay on its screen (drag it to move)");
        AppendMenu(menu, MF_STRING | (_settings.FitSize ? MF_CHECKED : 0), MenuFitSize, "Fit its size to the free space");
        AppendMenu(menu, MF_STRING | (_settings.FigureHusks ? MF_CHECKED : 0), MenuFigures, "Mimic pictures from the web");
        AppendMenu(menu, MF_STRING | (_settings.Sounds ? MF_CHECKED : 0), MenuSounds, "Sounds");
    }

    /// <summary>Turned on, or shown off by the debug aid (see ToyScene.FigureDemo).</summary>
    private bool FiguresOn => _settings.FigureHusks
#if DEBUG
        || Environment.GetEnvironmentVariable("DS_FIGURE") is { Length: > 0 }
#endif
        ;

    /// <summary>Where the husks' drawings come from: the built-in set, and the web if turned on.</summary>
    private void ApplyFigures()
    {
        bool web = FiguresOn;                           // (its stock is kept up in UpdatesTick)
        if (!web) FigureStore.Stop();
        _scene.NextFigure = () =>
        {
            if (_settings.CheckWeather) Weather.Refresh();      // serves the next ones
            return FigureStore.Next(web);
        };
#if DEBUG
        if (Environment.GetEnvironmentVariable("DS_FIGURE") is { Length: > 0 })
        {
            // Every built-in one in turn, now and then one from the web.
            var all = FigureStore.AllBuiltIn().Select(f => f.Figure).ToArray();
            Random.Shared.Shuffle(all);
            int i = 0;
            _scene.NextFigure = () => ++i % 4 == 0 && FigureStore.Take() is { } f ? f : all[i % all.Length];
        }
#endif
    }

    /// <summary>Handle a water colour menu command; false if it isn't one.</summary>
    private bool OnWaterMenu(int cmd)
    {
        switch (cmd)
        {
            case MenuWaterDefault: SetWater(Settings.DefaultWater); return true;
            case MenuWaterAccent: SetWater(Settings.AccentWater); return true;
            case MenuWaterRandom:
                if (_settings.WaterColor != Settings.RandomWater)
                    _settings.RandomWaterColor = Settings.ToHex(_scene.WaterColor);   // start from what shows now
                SetWater(Settings.RandomWater);
                return true;
            case MenuWaterCustom:
                ForceClickThrough();                    // the dialog is modal: don't block the rest of the screen
                if (PickColour(_scene.WaterColor) is { } c) SetWater(Settings.ToHex(c));
                return true;
            case MenuStayOnScreen:
                _settings.StayOnScreen = !_settings.StayOnScreen;
                SaveSettings();
                _scene.StayOnScreen = _settings.StayOnScreen;
                return true;
            case MenuFitSize:
                _settings.FitSize = !_settings.FitSize;
                SaveSettings();
                _scene.FitSize = _settings.FitSize;
                _wasActive = true;                      // back to the user's size at once when turned off
                return true;
            case MenuFigures:
                _settings.FigureHusks = !_settings.FigureHusks;
                SaveSettings();
                ApplyFigures();
                return true;
            case MenuSounds:
                _settings.Sounds = !_settings.Sounds;
                SaveSettings();
                GlassSfx.Enabled = _settings.Sounds;
                if (_settings.Sounds) GlassSfx.Knock(1000, _scene.P.X); // what it will sound like
                return true;
            case MenuWaterOpaque:
                _settings.OpaqueWater = !_settings.OpaqueWater;
                SaveSettings();
                ApplyWater();
                return true;
        }
        return false;
    }

    private void SetWater(string value)
    {
        _settings.WaterColor = value;
        SaveSettings();
        ApplyWater();
    }

    /// <summary>Show the water in the colour the settings ask for (also when the accent colour changes).</summary>
    private void ApplyWater()
    {
        var c = _settings.WaterColor == Settings.AccentWater ? AccentWater() ?? ToyScene.DefaultWater
              : _settings.WaterColor == Settings.RandomWater ? Settings.ParseHex(_settings.RandomWaterColor) ?? ToyScene.DefaultWater
              : Settings.ParseHex(_settings.WaterColor) ?? ToyScene.DefaultWater;
        _scene.OpaqueWater = _settings.OpaqueWater;
        _scene.KeepRecolour = _settings.WaterColor == Settings.RandomWater ? KeepRandomWater : null;
        if (c == _scene.WaterColor) return;
        _scene.WaterColor = c;
        _wasActive = true;                              // repaint
    }

    /// <summary>Random water: the recolour trick ended on <paramref name="c"/>; keep it across restarts.</summary>
    private void KeepRandomWater(Rgb c)
    {
        _settings.RandomWaterColor = Settings.ToHex(c);
        SaveSettings();
    }

    /// <summary>
    /// The Windows accent colour, brightened if needed: a dark accent (some themes use near-black)
    /// would vanish in the glass, which is drawn see-through. Null if it can't be read.
    /// </summary>
    private static Rgb? AccentWater()
    {
        try
        {
            using var dwm = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
            if (dwm?.GetValue("AccentColor") is not int abgr) return null;
            var c = new Rgb((byte)abgr, (byte)(abgr >> 8), (byte)(abgr >> 16));
            const int Floor = 170;                      // brightest channel at least this
            int max = Math.Max(c.R, Math.Max(c.G, c.B));
            if (max >= Floor) return c;
            if (max == 0) return new Rgb(Floor, Floor, Floor);
            float k = (float)Floor / max;
            return new Rgb((byte)(c.R * k), (byte)(c.G * k), (byte)(c.B * k));
        }
        catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return null;
        }
    }

    /// <summary>The standard Windows colour dialog, starting at <paramref name="start"/>; null if cancelled.</summary>
    private Rgb? PickColour(Rgb start)
    {
        var cc = new CHOOSECOLOR
        {
            lStructSize = Marshal.SizeOf<CHOOSECOLOR>(),
            hwndOwner = _hwnd,
            rgbResult = start.R | start.G << 8 | start.B << 16,  // COLORREF: 0x00BBGGRR
            lpCustColors = CustomSwatches,
            Flags = CC_RGBINIT | CC_FULLOPEN | CC_ANYCOLOR,
        };
        if (!ChooseColor(ref cc)) return null;
        int v = cc.rgbResult;
        return new Rgb((byte)v, (byte)(v >> 8), (byte)(v >> 16));
    }
}
