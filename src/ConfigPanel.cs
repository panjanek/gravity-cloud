using SkiaSharp;

namespace GravityCloud;

readonly record struct LogSlider(double Value, int Low, int High, int Ticks)
{
    public float Position => (float)Math.Clamp((Math.Log2(Value) - Low)/(High-Low), 0, 1);
    public double FromPosition(float t) =>
        Math.Pow(2, Low + (High-Low) * Math.Round(Math.Clamp(t, 0, 1) * Ticks) / Ticks);
}

partial class ConfigWindow
{
    readonly Dictionary<Control, LogSlider> sliders = [];
    static readonly SKColor Ink = new(238, 244, 252), Muted = new(163, 180, 203), Accent = new(95, 231, 210),
        Dark = new(12, 21, 35), Line = new(47, 64, 86), Tile = new(26, 40, 60), Active = new(22, 62, 70),
        Amber = new(255, 195, 115);

    // Vector paths in a 24 x 24 box. No dependence on symbol fonts.
    const string Play = "M6 4 L19 12 L6 20 Z";
    const string Pause = "M8 5 V19 M16 5 V19";
    const string Step = "M5 5 L15 12 L5 19 Z M19 5 V19";
    const string Frame = "M3 9 V4 H8 M16 4 H21 V9 M3 15 V20 H8 M16 20 H21 V15 M8 12 A4 4 0 1 1 16 12 A4 4 0 1 1 8 12";
    const string Full = "M3 10 V4 H9 M15 4 H21 V10 M3 14 V20 H9 M15 20 H21 V14";
    const string Shrink = "M3 9 H9 V3 M15 3 V9 H21 M3 15 H9 V21 M15 21 V15 H21";
    const string Photo = "M3 7 H7 L9 4 H15 L17 7 H21 V20 H3 Z M8 13 A4 4 0 1 1 16 13 A4 4 0 1 1 8 13";
    const string Shuffle = "M3 6 H5 Q9 6 12 12 T19 18 H21 M18 15 L21 18 L18 21 M3 18 H5 Q8 18 10 15 M14 9 Q16 6 19 6 H21 M18 3 L21 6 L18 9";
    const string Cross = "M6 6 L18 18 M6 18 L18 6";
    const string Arrow = "M6 9 L12 15 L18 9";
    const string Check = "M5 12 L10 17 L20 7";

    void Draw(SKCanvas c, PanelState s)
    {
        c.Clear(Dark);
        using var paint = new SKPaint { IsAntialias = true, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
        using var regular = SKTypeface.FromFamilyName(Caption.Family);
        using var bold = SKTypeface.FromFamilyName(Caption.Family, SKFontStyle.Bold);
        using var font = new SKFont(regular) { Edging = SKFontEdging.Antialias };
        void Fill(SKColor ink) { paint.Color = ink; paint.Style = SKPaintStyle.Fill; }
        void Stroke(SKColor ink, float width = 1)
        {
            paint.Color = ink;
            paint.Style = SKPaintStyle.Stroke;
            paint.StrokeWidth = width;
        }
        void Text(string text, float x, float y, float size, SKColor ink, bool strong = false, SKTextAlign align = SKTextAlign.Left)
        {
            Fill(ink);
            font.Size = size;
            font.Typeface = strong ? bold : regular;
            c.DrawText(text, x, y, align, font, paint);
        }
        void Right(string text, float y, SKColor color, float size = 14) =>
            Text(text, 372, y, size, color, false, SKTextAlign.Right);
        void Icon(string path, float x, float y, float size, SKColor color, float weight = 1.8f)
        {
            using var shape = SKPath.ParseSvgPathData(path);
            c.Save();
            c.Translate(x-size/2, y-size/2);
            c.Scale(size/24);
            Stroke(color, weight);
            c.DrawPath(shape, paint);
            c.Restore();
        }
        void Rule(float y) { Stroke(Line); c.DrawLine(24, y, 372, y, paint); }
        bool Hot(Target t) => t == hover || t == focus || t == pressed;
        Target Button(Control id, float x, float y, float w, float h, int value = 0, bool active = false, bool primary = false)
        {
            Target t = new(id, SKRect.Create(x, y, w, h), value);
            targets.Add(t);
            Fill(primary ? (Hot(t) ? new SKColor(144, 255, 233) : Accent) :
                active ? Active : Hot(t) ? new SKColor(43, 62, 86) : Tile);
            c.DrawRoundRect(t.Box, 8, 8, paint);
            if (active || t == focus || t == pressed)
            {
                Stroke(t == focus ? Ink : Accent, 1.3f);
                c.DrawRoundRect(t.Box, 8, 8, paint);
            }
            return t;
        }

        // Header and orbit mark
        c.Save();
        c.Translate(40, 37);
        c.RotateDegrees(-37);
        Stroke(Accent, 1.6f);
        c.DrawOval(0, 0, 17, 7, paint);
        Fill(Accent);
        c.DrawCircle(0, 0, 4, paint);
        Fill(Ink);
        c.DrawCircle(12, -5, 2.4f, paint);
        c.Restore();
        Text("Gravity Cloud", 65, 44, 21, Ink, true);
        SKColor status = s.Paused ? Amber : Accent;
        Fill(status);
        c.DrawCircle(249, 37, 3.3f, paint);
        Text(s.Paused ? "Paused" : "Running", 260, 42, 13, status, true);
        Button(Control.Help, 338, 20, 34, 34);
        if (help) Icon(Cross, 355, 37, 19, Ink);
        else Text("?", 355, 43, 17, Ink, true, SKTextAlign.Center);

        if (help)
        {
            Rule(73);
            Text("Keyboard & mouse", 24, 111, 19, Ink, true);
            (string Label, string Key)[] items = [
                ("Orbit", "Left drag"), ("Pan", "Right or middle drag"),
                ("Move toward cursor", "Scroll"), ("Focus a particle", "Double-click"),
                ("Fit cloud", "Home"), ("Fullscreen", "F   /   Esc to exit"),
                ("Pause or resume", "Space"), ("Single step", "Period"),
                ("Playback speed", "[   /   ]"), ("Warm · Rest · Spin", "1   /   2   /   3"),
                ("Restart · New seed", "R   /   Shift + R"), ("Cycle colors", "C"),
                ("Exposure", "−   /   +"), ("Capture · Include panel", "P   /   Shift + P"),
                ("Toggle controls", "H"), ("Show shortcuts", "F1   /   ?")
            ];
            for (int i = 0; i < items.Length; i++)
            {
                float y = 154 + i * 33;
                Text(items[i].Label, 24, y, 15, Muted);
                Right(items[i].Key, y, Accent, 15);
            }
            Rule(676);
            Text("Tab selects a control. Enter activates it.", 24, 703, 14, Ink);
            Text("Use the arrow keys to adjust sliders.", 24, 725, 14, Muted);
            return;
        }

        void Metric(string label, string value, float x)
        {
            Text(label, x, 84, 11, Muted, true);
            Text(value, x, 108, 18, Ink, true);
        }
        Metric("TIME", s.Stats.Time.ToString("0.000"), 24);
        Metric("STEP", s.Stats.Step.ToString("N0"), 128);
        Metric("FPS", s.Fps.ToString(), 232);
        Metric("STEPS/S", s.StepsPerSecond.ToString(), 310);

        Button(Control.Pause, 24, 126, 118, 40, primary: true);
        Icon(s.Paused ? Play : Pause, 46, 146, 18, Dark, 2.6f);
        Text(s.Paused ? "Resume" : "Pause", 63, 151, 15, Dark, true);
        (Control Id, string Path)[] tools = [(Control.Step, Step), (Control.Fit, Frame), (Control.Capture, Photo),
            (Control.Fullscreen, s.Fullscreen ? Shrink : Full)];
        for (int i = 0; i < tools.Length; ++i)
        {
            float x = 152 + i*57;
            Button(tools[i].Id, x, 126, 49, 40);
            Icon(tools[i].Path, x + 24.5f, 146, 20, Ink);
        }
        Rule(185);
        Text("Restart with", 24, 221, 16, Ink, true);
        Text($"Seed {s.Model.Seed}", 323, 221, 13, Muted, false, SKTextAlign.Right);
        Button(Control.NewSeed, 334, 200, 38, 30);
        Icon(Shuffle, 353, 215, 18, Ink);
        string[] names = ["Warm", "At rest", "Spin"];
        int preset = s.Model.Preset switch { "cold" => 1, "rotating" => 2, _ => 0 };
        for (int i = 0; i < 3; i++)
        {
            float x = 24 + i*119;
            var ink = i == preset ? Accent : Ink;
            Button(Control.Preset, x, 242, 110, 42, i, i == preset);
            Text($"{i+1}", x+14, 268, 13, i == preset ? ink : Muted, true);
            Text(names[i], x+64, 268, 15, ink, true, SKTextAlign.Center);
        }
        Text("Particles", 24, 321, 15, Ink);
        Button(Control.Count, 181, 296, 191, 39, active: menu);
        Text(s.Model.N.ToString("N0"), 196, 321, 16, Ink, true);
        Icon(Arrow, 351, 316, 17, Muted);
        bool tree = s.Model.Solver == "tree";
        Text("Gravity", 24, 369, 15, Ink);
        if (tree)
        {
            for (int i = 0; i < 2; ++i)
            {
                bool active = s.UseGpu == (i == 1);
                float x = 181 + 98 * i;
                Button(Control.Compute, x, 345, 93, 36, i, active);
                Text(i == 0 ? "CPU" : "GPU", x + 46.5f, 368, 14, active ? Accent : Ink, true, SKTextAlign.Center);
            }
        }
        else Right("CPU  ·  Direct", 369, Muted);
        Rule(402);

        void Slider(Control id, float baseline, string label, string value, LogSlider scale)
        {
            sliders[id] = scale;
            Text(label, 24, baseline, 15, Ink);
            Right(value, baseline, Accent, 15);
            float y = baseline + 21, x = 24 + 348 * scale.Position;
            Target t = new(id, new SKRect(24, y - 15, 372, y + 15));
            targets.Add(t);
            Stroke(Line, 4);
            c.DrawLine(24, y, 372, y, paint);
            Stroke(Accent, 4);
            c.DrawLine(24, y, x, y, paint);
            if (scale.Ticks <= 14)
            {
                Fill(Dark);
                for (int i = 1; i < scale.Ticks; i++) c.DrawCircle(24 + 348f*i/scale.Ticks, y, 1.25f, paint);
            }
            if (Hot(t)) { Fill(Accent.WithAlpha(55)); c.DrawCircle(x, y, 13, paint); }
            Fill(Accent);
            c.DrawCircle(x, y, Hot(t) ? 8 : 7, paint);
            Fill(Dark);
            c.DrawCircle(x, y, 3, paint);
        }

        Slider(Control.Speed, 431, "Playback speed", $"{s.Speed:0.###}×", new(s.Speed, -3, 4, 7));
        double denominator = 1/s.Model.Dt;
        string dt = denominator == Math.Round(denominator) && denominator <= 100000 ?
            $"1 / {denominator:0}" : s.Model.Dt.ToString("G5");
        Slider(Control.Dt, 490, "Integration step", dt, new(s.Model.Dt, -13, -6, 7));
        Rule(538);
        Text("Color", 24, 580, 15, Ink);
        string[] modes = ["Ice", "Speed", "Radial"];
        for (int i = 0; i < modes.Length; i++)
        {
            float x = 103 + i*91;
            Button(Control.Color, x, 557, 87, 36, i, i == s.Color);
            Text(modes[i], x + 43.5f, 580, 14, i == s.Color ? Accent : Ink, i == s.Color, SKTextAlign.Center);
        }
        Slider(Control.Size, 627, "Particle size", $"{s.Size:0.##}×", new(s.Size, -2, 1, 60));
        Slider(Control.Exposure, 686, "Exposure", $"{s.Exposure:0.##}×", new(s.Exposure, -5, 5, 100));
        Rule(733);
        Text(tree ? $"Barnes–Hut   θ {s.Model.Theta:0.##}" : "Direct gravity", 24, 757, 13, Muted);
        Right($"{(tree ? "Est. " : "")}ΔE  {s.Stats.RelativeEnergyError:P3}", 757, Muted, 13);

        bool warning = s.Stats.MaxDriftOverEpsilon > 0.25;
        string hint = (pressed.Id != Control.None ? pressed.Id : hover.Id != Control.None ? hover.Id : focus.Id) switch
        {
            Control.Count or Control.CountOption => "Changing particle count restarts this preset.",
            Control.Compute => "Switch the tree walk without restarting.",
            Control.Step => "Pause and advance one step  ·  Period",
            Control.Fit => "Fit cloud  ·  Home",
            Control.Fullscreen => "Toggle fullscreen  ·  F",
            Control.Capture => "Save cloud image and data  ·  P",
            Control.NewSeed => "Restart with a new seed  ·  Shift + R",
            Control.Preset => "Restart with this preset and the current seed.",
            Control.Dt => "Smaller steps improve integration accuracy.",
            Control.Speed => $"Request {60*s.Speed:0.#} steps/s. The actual rate depends on load.",
            Control.Size => "Apparent size only. Gravity is unchanged.",
            Control.Color => "Radial colors show inward and outward motion.",
            _ => "H   Hide controls      F   Fullscreen      F1   Help"
        };
        Text(s.Message != "" ? s.Message : warning ? "Large drift. Reduce the integration step." : hint,
            24, 779, 13, warning ? Amber : s.Message != "" ? Accent : Muted);

        if (!menu)
        {
            counts = s.Model.Solver == "tree" ? [1024, 2048, 4096, 8192, 16384, 32768, 65536, 98304, 131072]
                : [128, 256, 512, 1024, 2048, 4096, 8192];
            selected = Math.Max(0, Array.IndexOf(counts, s.Model.N));
            return;
        }
        // The popup is modal to the config window. Clicks outside dismiss it.
        targets.Clear();
        var box = SKRect.Create(181, 338, 191, 12 + 35 * counts.Length);
        Fill(new SKColor(0, 0, 0, 100));
        c.DrawRoundRect(SKRect.Create(177, 342, 199, 16 + 35 * counts.Length), 10, 10, paint);
        Fill(Tile);
        c.DrawRoundRect(box, 9, 9, paint);
        Stroke(Line);
        c.DrawRoundRect(box, 9, 9, paint);
        for (int i = 0; i < counts.Length; ++i)
        {
            float y = 344 + i*35;
            Target t = new(Control.CountOption, SKRect.Create(186, y, 181, 35), counts[i]);
            targets.Add(t);
            if (i == selected || t == hover) { Fill(t == hover ? Line : Active); c.DrawRoundRect(t.Box, 6, 6, paint); }
            bool current = s.Model.N == counts[i];
            Text(counts[i].ToString("N0"), 196, y+23, 15, current ? Accent : Ink, current);
            if (current) Icon(Check, 349, y+17, 18, Accent);
        }
    }
}
