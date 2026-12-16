using SkiaSharp;

namespace GravityCloud;

readonly record struct SliderScale(double Value, double Low, double High, long Ticks, bool Linear = false)
{
    public float Position => (float)Math.Clamp(((Linear ? Value : Math.Log2(Value)) - Low)/(High-Low), 0, 1);
    public double FromPosition(float t)
    {
        double v = Low + (High-Low) * Math.Round(Math.Clamp((double)t, 0, 1) * Ticks) / Ticks;
        return Linear ? Math.Round(v, 6) : Math.Pow(2, v);
    }
}

partial class ConfigWindow
{
    readonly Dictionary<Control, SliderScale> sliders = [];
    long timelineEnd;
    int referenceStep;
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
        bool web = s.Web != null;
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
        Text(s.Seeking != null ? "Seeking" : s.Paused ? "Paused" : "Running", 260, 42, 13, status, true);
        Button(Control.Help, 338, 20, 34, 34);
        if (help) Icon(Cross, 355, 37, 19, Ink);
        else Text("?", 355, 43, 17, Ink, true, SKTextAlign.Center);

        if (help)
        {
            Rule(73);
            Text("Keyboard & mouse", 24, 111, 19, Ink, true);
            (string Label, string Key)[] items = [
                ("Orbit", "Left drag"), ("Pan", "Right or middle drag"),
                ("Zoom toward cursor", "Scroll"), (web ? "Center slice" : "Focus a particle", "Double-click"),
                ("Reset view", "Home"), ("Fullscreen", "F   /   Esc to exit"),
                ("Pause or resume", "Space"), ("Single step", "Period"),
                ("Playback speed", "[   /   ]"), ("Warm · Rest · Spin", "1   /   2   /   3"),
                ("Restart · New seed", "R   /   Shift + R"), ("Cosmic Web · Galaxy · Color", "4   /   5   /   C"),
                ("Exposure", "−   /   +"), ("Capture · Include panel", "P   /   Shift + P"),
                ("Export render config", "E"), ("Toggle controls", "H"), ("Show shortcuts", "F1   /   ?")
            ];
            for (int i = 0; i < items.Length; i++)
            {
                float y = 154 + i * 31;
                Text(items[i].Label, 24, y, 15, Muted);
                Right(items[i].Key, y, Accent, 15);
            }
            Rule(676);
            Text("Tab selects a control. Enter activates it.", 24, 703, 14, Ink);
            Text("Use the arrow keys to adjust sliders.", 24, 725, 14, Muted);
            return;
        }

        void Choices(Control id, float start, float y, string[] labels, int selected)
        {
            float step = (378-start) / labels.Length;
            for (int i = 0; i < labels.Length; i++)
            {
                float x = start + i*step;
                bool active = i == selected;
                Button(id, x, y, step-6, 34, i, active);
                Text(labels[i], x+(step-6)/2, y+22, 14, active ? Accent : Ink, active, SKTextAlign.Center);
            }
        }
        Choices(Control.Mode, 24, 64, ["Isolated cloud", "Cosmic Web", "Galaxy"], s.Web?.Galaxy != null ? 2 : web ? 1 : 0);
        void Metric(string label, string value, float x)
        {
            Text(label, x, 120, 11, Muted, true);
            Text(value, x, 143, 17, Ink, true);
        }
        Metric(web ? "SCALE  a" : "TIME", s.Web?.ScaleLabel(s.WebStep) ?? s.Stats.Time.ToString("0.000"), 24);
        Metric(web ? "REDSHIFT  z" : "STEP", s.Web?.Redshift(s.WebStep).ToString("0.00") ?? s.Stats.Step.ToString("N0"), 113);
        Metric("FPS", s.Fps.ToString(), 202);
        if (s.Web?.Galaxy != null) Metric("STEPS/S", s.StepsPerSecond.ToString(), 277);
        else Metric("STEPS/S  ·  GOAL", $"{s.StepsPerSecond} / {60*s.Speed:0.#}", 267);

        Button(Control.Pause, 24, 158, 90, 40, primary: true);
        Icon(s.Paused ? Play : Pause, 40, 178, 17, Dark, 2.6f);
        Text(s.Paused ? "Resume" : "Pause", 53, 183, 14, Dark, true);
        (Control Id, string Path)[] tools = [(Control.Step, Step), (Control.Fit, Frame), (Control.Capture, Photo),
            (Control.Fullscreen, s.Fullscreen ? Shrink : Full)];
        for (int i = 0; i < tools.Length; ++i)
        {
            float x = 120 + i*46;
            Button(tools[i].Id, x, 158, 40, 40);
            Icon(tools[i].Path, x + 20, 178, 20, Ink);
        }
        Button(Control.Export, 304, 158, 68, 40);
        Text("Export", 338, 183, 14, Accent, true, SKTextAlign.Center);

        int count = s.Web?.Count ?? s.Model.N;
        int seed = s.Web?.Seed ?? s.Model.Seed;
        bool tree = s.Model.Solver == "tree";
        Rule(212);
        if (web)
        {
            Button(Control.Restart, 24, 224, 80, 32);
            Text("Restart", 64, 245, 14, Ink, true, SKTextAlign.Center);
            Button(Control.Appearance, 112, 224, 82, 32, active: appearance);
            Text(appearance ? "Back" : "Style", 153, 245, 14, Accent, true, SKTextAlign.Center);
        }
        else Text("Restart with", 24, 245, 15, Ink, true);
        Text($"Seed {seed}", 323, 245, 13, Muted, false, SKTextAlign.Right);
        Button(Control.NewSeed, 334, 224, 38, 32);
        Icon(Shuffle, 353, 240, 18, Ink);
        if (!web)
        {
            int preset = s.Model.Preset switch { "cold" => 1, "rotating" => 2, _ => 0 };
            Choices(Control.Preset, 24, 266, ["1  Warm", "2  At rest", "3  Spin"], preset);
        }
        else if (appearance)
        {
            Text("Appearance", 24, 288, 18, Ink, true);
            Right("GPU rendering", 288, Muted);
        }
        else if (s.Web?.Galaxy != null)
            Choices(Control.GalaxyTab, 24, 265, ["Halo & camera", "Rotation", "Cooling"], galaxyTab);
        else
        {
            Text("Initial layout", 24, 287, 15, Ink);
            Choices(Control.Layout, 153, 265, ["Glass", "Lattice"], s.Web!.Glass ? 0 : 1);
        }
        Text("Particles", 24, 332, 15, Ink);
        Button(Control.Count, 181, 309, 191, 34, active: menu);
        Text(count.ToString("N0"), 196, 332, 16, Ink, true);
        Icon(Arrow, 351, 326, 17, Muted);

        void Slider(Control id, float baseline, string label, string value, SliderScale scale)
        {
            sliders[id] = scale;
            Text(label, 24, baseline, 15, Ink);
            Right(value, baseline, Accent, 15);
            bool compact = web && id != Control.Progress;
            bool shellRow = !appearance && s.View == WebView.Shell && id is Control.ShellRadius or Control.ShellThickness
                or Control.FilamentEmphasis or Control.Exposure;
            float left = !compact ? 24 : shellRow ? 169 : 153;
            float length = (compact ? 303 : 372) - left;
            float y = baseline + (compact ? -5 : 21), x = left + length * scale.Position;
            Target t = new(id, new SKRect(left, y - 15, left + length, y + 15));
            targets.Add(t);
            Stroke(Line, 4);
            c.DrawLine(left, y, left + length, y, paint);
            Stroke(Accent, 4);
            c.DrawLine(left, y, x, y, paint);
            if (id == Control.Progress)
            {
                float marker = left + length * referenceStep / timelineEnd;
                Stroke(Amber, 2);
                c.DrawLine(marker, y-8, marker, y+8, paint);
            }
            if (scale.Ticks <= 14)
            {
                Fill(Dark);
                for (int i = 1; i < scale.Ticks; i++) c.DrawCircle(left + length*i/scale.Ticks, y, 1.25f, paint);
            }
            if (Hot(t)) { Fill(Accent.WithAlpha(55)); c.DrawCircle(x, y, 13, paint); }
            Fill(Accent);
            c.DrawCircle(x, y, Hot(t) ? 8 : 7, paint);
            Fill(id == Control.Progress && scale.Value == referenceStep ? Amber : Dark);
            c.DrawCircle(x, y, 3, paint);
        }

        if (web && appearance)
        {
            var look = s.Appearance;
            void Palette(WebPalette palette, string label, uint[] colors)
            {
                bool active = look.Palette == palette;
                float y = 353 + (int)palette * 36;
                Button(Control.Palette, 24, y, 348, 34, (int)palette, active);
                Text(label, 37, y+22, 14, active ? Accent : Ink, active);
                for (int i = 0; i < colors.Length; i++)
                {
                    Fill(new SKColor(0xff000000 | colors[i]));
                    c.DrawRect(199 + i*22, y+11, 22, 12, paint);
                }
                if (active) Icon(Check, 351, y+17, 18, Accent);
            }
            Palette(WebPalette.Classic, "Classic", [0x142951,0x2357a0,0x699eda,0xb7bdca,0xffdb8a,0xfffdec]);
            Palette(WebPalette.Adaptive, "Adaptive", [0x183f84,0x2a88c3,0x49cde4,0xb05276,0xf9825e,0xffd999]);
            Palette(WebPalette.Density, "Density", [0x183f84,0x49cde4,0x8be4ee,0x5c2f66,0xffb16b,0xfff6df]);
            Palette(WebPalette.Velocity, "Velocity", [0x2a88c3,0x49cde4,0xc3faf8,0xfff6df,0xffb16b,0xf9825e]);
            Palette(WebPalette.Violet, "Violet & gold", [0x304791,0x6259ac,0xbc75bd,0xfba193,0xffce84,0xffe6be]);
            Text(look.Palette switch
            {
                WebPalette.Classic => "Original broad filter and blue-gold colors",
                WebPalette.Adaptive => "Density and motion tint the bright strands.",
                WebPalette.Density => "Dense knots turn warm inside the blue web.",
                WebPalette.Velocity => "Cyan approaches the camera. Coral recedes.",
                _ => "Bright regions fade from violet to gold."
            }, 24, 550, 14, Muted);
            if (look.Palette != WebPalette.Classic)
            {
                Slider(Control.Sharpness, 579, "Sharpness", $"{100*look.Sharpness:0}%", new(look.Sharpness,0,1,100,true));
                Slider(Control.Glow, 610, "Diffuse glow", $"{100*look.Glow:0}%", new(look.Glow,0,1,100,true));
                Slider(Control.Highlights, 641, "Soften peaks", $"{100*look.Highlights:0}%", new(look.Highlights,0,1,100,true));
            }
            Slider(Control.TemporalSmoothing, 672, "Frame blend", $"{100*look.TemporalSmoothing:0}%", new(look.TemporalSmoothing,0,1,100,true));
            Slider(Control.Exposure, 706, "Exposure", $"{s.Exposure:0.##}×", new(s.Exposure,-5,5,100));
            Button(Control.ResetStyle, 24, 722, 168, 34);
            Text("Movie defaults", 108, 744, 14, Accent, true, SKTextAlign.Center);
            Button(Control.Appearance, 202, 722, 170, 34, primary:true);
            Text("Done", 287, 744, 14, Dark, true, SKTextAlign.Center);
        }
        else if (s.Web is { Galaxy: { } g } galaxy)
        {
            double Edit(Control id, double value) => pressed.Id == id ? preview ?? value : value;
            referenceStep = g.Birth(galaxy.Resolution);
            if (pressed.Id != Control.Progress)
            {
                timelineEnd = Math.Max(2L * galaxy.Resolution, referenceStep + galaxy.Resolution / 2);
                while (timelineEnd < Math.Max(s.WebStep, s.Seeking ?? 0)) timelineEnd *= 2;
            }
            long step = (long)Edit(Control.Progress, s.Seeking ?? s.WebStep);
            Slider(Control.Progress, 367, "Expansion", $"Step {step:N0}", new(step, 0, timelineEnd, timelineEnd, true));
            Slider(Control.Speed, 420, "Playback speed", $"{s.Speed:0.###}×", new(s.Speed, -3, 2, 5));
            if (galaxyTab == 0)
            {
                Text("Halo rank", 24, 456, 15, Ink);
                Choices(Control.Halo, 153, 434, ["1", "2", "3", "4"], g.Halo - 1);
                Text("Local gravity", 24, 497, 15, Ink);
                Choices(Control.Refine, 153, 475, ["Standard", "4× finer"], g.Refine ? 1 : 0);
                Text("Camera", 24, 538, 15, Ink);
                Choices(Control.Track, 153, 516, ["Free", "Track halo"], g.Follow ? 1 : 0);
                double birth = Edit(Control.Birth,referenceStep);
                Slider(Control.Birth, 578, "Spin at step", $"{birth:0}", new(birth, galaxy.Resolution/2, 2*galaxy.Resolution, 3*galaxy.Resolution/2, true));
                Slider(Control.Exposure, 615, "Exposure", $"{s.Exposure:0.##}×", new(s.Exposure,-5,5,100));
            }
            else if (galaxyTab == 2)
            {
                double rate = Edit(Control.LocalDamping, g.LocalDamping);
                double start = Edit(Control.CoolingStep, g.CoolAt(galaxy.Resolution));
                double ramp = Edit(Control.CoolingRamp, g.CoolingRamp);
                int last = Math.Max(g.CoolAt(galaxy.Resolution), referenceStep + galaxy.Resolution);
                Slider(Control.LocalDamping, 460, "Local damping", rate == 0 ? "Off" : $"{rate:0.##}",
                    new(rate,0,4,80,true));
                Slider(Control.CoolingStep, 501, "Start at step", $"{start:0}",
                    new(start,referenceStep,last,last-referenceStep,true));
                Slider(Control.CoolingRamp, 542, "Ramp length", ramp == 0 ? "Instant" : $"{ramp:0} steps",
                    new(ramp,0,256,256,true));
                Text("Dense cores", 24, 587, 15, Ink);
                Choices(Control.LimitDensity, 153, 565, ["Full rate", "Reduce"], g.LimitDensity ? 1 : 0);
                Text("Only motion relative to neighbors is damped.", 24, 619, 14, Muted);
            }
            else
            {
                double radius = Edit(Control.DiskRadius,g.DiskRadius);
                double thick = Edit(Control.DiskThickness,g.Thickness);
                double tilt = Edit(Control.DiskTilt,g.Tilt);
                double angle = Edit(Control.DiskAzimuth,g.Azimuth);
                double spin = Edit(Control.Spin,g.Spin);
                Text("Rotate", 24, 456, 15, Ink);
                Choices(Control.RotationSource, 153, 434, ["Halo", "Tracers"], g.RotateHalo ? 0 : 1);
                Slider(Control.DiskRadius, 490, "Outer radius", $"{radius:0.##}", new(radius,1,9,160,true));
                if (!g.RotateHalo)
                    Slider(Control.DiskThickness, 521, "Thickness", $"{thick:0.###}", new(thick,.005,.6,119,true));
                Slider(Control.DiskTilt, g.RotateHalo ? 531 : 552, "Tilt", $"{tilt:0}°", new(tilt,0,180,180,true));
                Slider(Control.DiskAzimuth, g.RotateHalo ? 572 : 583, "Azimuth", $"{angle:0}°", new(angle,-360,360,720,true));
                Slider(Control.Spin, 614, "Rotation", $"{spin:0.##}×", new(spin,-2,2,160,true));
            }
            Rule(630);
            if (galaxyTab == 2)
            {
                if (g.Follow && g.Refine && s.View == WebView.Shell)
                {
                    Slider(Control.FineLight, 658, "Fine light", $"{100*g.FineLight:0}%", new(g.FineLight,0,1,100,true));
                    Text("Emphasize compact knots during the zoom.", 24, 686, 14, Muted);
                }
                else
                {
                    Text("Fine light needs Shell view,", 24, 658, 14, Muted);
                    Text("4× finer gravity and Track halo.", 24, 682, 14, Muted);
                }
            }
            else if (galaxyTab == 1)
            {
                double steps = Edit(Control.SpinSteps, g.SpinSteps);
                Slider(Control.SpinSteps, 656, "Spin-up", steps == 0 ? "Instant" : $"{steps:0} steps",
                    new(steps,0,96,96,true));
                Text(g.RotateHalo ? "Gradually steer the existing halo." : "Add tracers in groups. Lights in Halo & camera.",
                    24, 686, 14, Muted);
            }
            else if (g.RotateHalo)
            {
                Text("Spin the existing halo", 24, 657, 15, Ink, true);
                Text("Changes particle velocities. Adds no tracers.", 24, 682, 14, Muted);
            }
            else
            {
                Slider(Control.WebLight, 656, "Web light", $"{100*g.WebLight:0.#}%", new(g.WebLight,0,1,200,true));
                Slider(Control.DiskLight, 693, "Disk light", $"{g.DiskLight:0.##}×", new(g.DiskLight,0,5,100,true));
            }
            Button(galaxyTab == 2 ? Control.SeekCooling : Control.SeekDisk,24,714,138,38,primary:true);
            Text(galaxyTab == 2 ? "Jump to cooling" : "Jump to spin",93,738,14,Dark,true,SKTextAlign.Center);
            float progress = g.SpinProgress(s.WebStep, galaxy.Resolution);
            Right(galaxyTab == 2 ?
                (g.LocalDamping == 0 ? "Cooling off" :
                    s.WebStep < g.CoolAt(galaxy.Resolution) ? $"Cooling at {g.CoolAt(galaxy.Resolution)}" :
                    $"Damping {g.CoolingRate(s.WebStep, galaxy.Resolution):0.##}") :
                s.WebStep < g.SelectAt(galaxy.Resolution) ? $"Halo search at {g.SelectAt(galaxy.Resolution)}" :
                s.WebStep <= referenceStep ? $"Spin at step {referenceStep}" :
                g.RotateHalo ? (progress < 1 ? $"Spin-up {progress:P0}" : "Halo spin applied") :
                $"{progress*g.Tracers:N0} tracers",738,Accent);
        }
        else if (s.Web is { } settings)
        {
            double contrast = pressed.Id == Control.Contrast ? preview ?? settings.Contrast : settings.Contrast;
            Text("Gravity mesh", 24, 372, 15, Ink);
            Choices(Control.Mesh, 153, 350, ["128³", "256³"], Array.IndexOf(WebSettings.Meshes, settings.Mesh));
            Text("Initial field", 24, 411, 15, Ink);
            Choices(Control.Field, 153, 389, ["64³", "128³", "256³"], Array.IndexOf(WebSettings.Fields, settings.Field));
            Slider(Control.Contrast, 445, "Initial contrast", $"{contrast:0.000}", new(contrast, 0.025, 0.2, 35, true));
            Text("Steps to a = 1", 24, 479, 14, Ink);
            Choices(Control.Resolution, 129, 457, ["256", "512", "1024", "2048"], Array.IndexOf(WebSettings.Resolutions, settings.Resolution));
            Text("At a = 1", 24, 518, 15, Amber);
            Choices(Control.AtOne, 129, 496, ["Pause", "Continue"], s.PauseAtOne ? 0 : 1);
            if (referenceStep != settings.Resolution || (s.WebStep == 0 && s.Seeking == null))
            {
                referenceStep = settings.Resolution;
                timelineEnd = 5 * referenceStep / 4;
            }
            if (pressed.Id != Control.Progress)
                while (timelineEnd < Math.Max(s.WebStep, s.Seeking ?? 0)) timelineEnd *= 2;
            long step = pressed.Id == Control.Progress ? (long)(preview ?? s.WebStep) : s.Seeking ?? s.WebStep;
            Slider(Control.Progress, 550, "Expansion", $"Step {step:N0}", new(step, 0, timelineEnd, timelineEnd, true));
            Slider(Control.Speed, 600, "Playback speed", $"{s.Speed:0.###}×", new(s.Speed, -3, 2, 5));
            Text("View", 24, 636, 15, Ink);
            Choices(Control.SliceMode, 78, 614, ["Volume", "Fixed", "Follow", "Shell"], (int)s.View);
            if (s.View == WebView.Shell)
            {
                var shell = s.Shell;
                Slider(Control.ShellRadius, 670, "Shell radius", $"{100*shell.Radius:0.#}%",
                    new(shell.Radius, ShellSettings.MinRadius, ShellSettings.MaxRadius, 575, true));
                Slider(Control.ShellThickness, 700, "Shell thickness", $"{100*shell.Thickness:0.##}%",
                    new(shell.Thickness, ShellSettings.MinThickness, ShellSettings.MaxThickness, 280, true));
                Slider(Control.FilamentEmphasis, 730, "Filament emphasis", $"{100*shell.Emphasis:0}%",
                    new(shell.Emphasis, 0, 1, 100, true));
                Slider(Control.Exposure, 760, "Exposure", $"{s.Exposure:0.##}×", new(s.Exposure, -5, 5, 100));
            }
            else if (s.View == WebView.Volume)
            {
                Slider(Control.Radius, 685, "Volume radius", $"{100*s.Radius:0}%", new(s.Radius, 0.1, 1.25, 115, true));
                Slider(Control.Exposure, 717, "Exposure", $"{s.Exposure:0.##}×", new(s.Exposure, -5, 5, 100));
                Rule(733);
                Text($"GPU  ·  {settings.Mesh}³ mesh", 24, 757, 13, Muted);
                Right($"{s.Appearance.Palette}  ·  C to change", 757, Muted, 13);
            }
            else
            {
                Slider(Control.Slice, 685, "Slice center", $"{100*s.Slice:0}%", new(s.Slice, 0, 1, 100, true));
                Slider(Control.Depth, 717, "Slice thickness", $"{100*s.Depth:0}%", new(s.Depth, 0.02, 1, 98, true));
                Slider(Control.Exposure, 749, "Exposure", $"{s.Exposure:0.##}×", new(s.Exposure, -5, 5, 100));
            }
        }
        else
        {
            Text("Gravity", 24, 375, 15, Ink);
            if (tree)
            {
                Choices(Control.Compute, 181, 352, ["CPU", "GPU"], s.UseGpu ? 1 : 0);
                double theta = s.Model.Theta;
                int quality = theta == 0.3 ? 0 : theta == 0.5 ? 1 : theta == 0.8 ? 2 : -1;
                Choices(Control.Quality, 24, 395, ["Precise", "Balanced", "Fast"], quality);
                Slider(Control.Theta, 453, "Opening angle  θ", $"{theta:0.###}", new(theta, 0.2, 1.2, 20, true));
            }
            else Right("CPU  ·  Direct", 375, Muted);
            Slider(Control.Speed, 502, "Playback speed", $"{s.Speed:0.###}×", new(s.Speed, -3, 4, 7));
            double denominator = 1/s.Model.Dt;
            string dt = denominator == Math.Round(denominator) && denominator <= 100000 ?
                $"1 / {denominator:0}" : s.Model.Dt.ToString("G5");
            Slider(Control.Dt, 551, "Integration step", dt, new(s.Model.Dt, -13, -6, 7));
            Text("Color", 24, 613, 15, Ink);
            Choices(Control.Color, 103, 591, ["Ice", "Speed", "Radial"], s.Color);
            Slider(Control.Size, 650, "Particle size", $"{s.Size:0.##}×", new(s.Size, -2, 1, 60));
            Slider(Control.Exposure, 699, "Exposure", $"{s.Exposure:0.##}×", new(s.Exposure, -5, 5, 100));
            Rule(739);
            Text(tree ? "Barnes–Hut" : "Direct gravity", 24, 758, 13, Muted);
            Right($"{(tree ? "Est. " : "")}ΔE  {s.Stats.RelativeEnergyError:P3}", 758, Muted, 13);
        }
        bool warning = !web && s.Stats.MaxDriftOverEpsilon > 0.25;
        string hint = (pressed.Id != Control.None ? pressed.Id : hover.Id != Control.None ? hover.Id : focus.Id) switch
        {
            Control.Count or Control.CountOption => "Changing particle count restarts this preset.",
            Control.Appearance => "Change the palette and filtering without restarting.",
            Control.Palette => "Choose a palette or press C to cycle.",
            Control.Sharpness => "Increase to reveal more individual particles.",
            Control.Glow => "Light from the surrounding diffuse material.",
            Control.Highlights => "Compress bright cores to preserve color and detail.",
            Control.FineLight => "Blend fine 3D density into the close view.",
            Control.LocalDamping => "Zero disables cooling. Strong damping uses 2.",
            Control.LimitDensity => "Reduce damping in already dense regions.",
            Control.CoolingStep => "Cooling begins at or after spin. Edits may rewind.",
            Control.CoolingRamp => "Steps at 512 resolution. Zero is instantaneous.",
            Control.TemporalSmoothing => "Blend with the previous frame to reduce shimmer.",
            Control.ResetStyle => "Adaptive, 60% detail, 20% glow, softer peaks.",
            Control.Contrast => "Release to restart with this fluctuation strength.",
            Control.Progress when s.Web?.Galaxy != null => "Release to seek. Gold marks the spin step.",
            Control.Progress => "Release to seek. The gold tick marks a = 1.",
            Control.Refine => "Refine near the halo. Changing restarts the run.",
            Control.Track => "Follow the halo while keeping mouse control.",
            Control.Halo => "Choose a peak by mass. Changing may rewind.",
            Control.SeekDisk => "Seek to the first winding arms and pause.",
            Control.SeekCooling => "Seek to the end of the cooling ramp and pause.",
            Control.Birth => "Set the spin step. Changing may rewind.",
            Control.RotationSource => "Spin existing matter or add tracers. Restarts.",
            Control.WebLight => "Web brightness after the disk fades in.",
            Control.DiskLight => "Independent light from massless tracers.",
            Control.DiskRadius or Control.DiskThickness => "In 128³ cells. Editing after spin rewinds.",
            Control.DiskTilt or Control.DiskAzimuth => "Spin axis. Editing after spin rewinds.",
            Control.Spin => "Negative reverses spin. Editing rewinds.",
            Control.SpinSteps => "Steps at 512 resolution. Zero is instantaneous.",
            Control.Speed when s.Web?.Galaxy != null => "Playback uses smaller ticks near the halo.",
            Control.GalaxyTab => "Switch panels without restarting.",
            Control.Layout => "Glass breaks up particle rows. Changing restarts.",
            Control.Resolution => "More steps slow expansion and refine integration.",
            Control.AtOne => "Choose whether to pause at the gold tick.",
            Control.Mesh => "256³ resolves finer structure. Changing restarts.",
            Control.Field => "Initial density grid. Changing it restarts the run.",
            Control.SliceMode => "Shell highlights a sphere that stays put in orbit.",
            Control.Radius => "Equal viewing radius along every axis.",
            Control.ShellRadius => "Distance from the pivot, in box widths.",
            Control.ShellThickness => "Widen the layer to include more structures.",
            Control.FilamentEmphasis => "Favor strands over haze and dense knots.",
            Control.Slice => "Move the slice along its normal.",
            Control.Depth => "Fraction of the box included in the projection.",
            Control.Theta or Control.Quality => "Larger θ is faster. Prefer 0.3 for At rest.",
            Control.Mode => "Switch simulations. The selected mode restarts.",
            Control.Compute => "Switch the tree walk without restarting.",
            Control.Step => "Pause and advance one step  ·  Period",
            Control.Fit => "Reset view  ·  Home",
            Control.Fullscreen => "Toggle fullscreen  ·  F",
            Control.Capture => "Save image and data  ·  P",
            Control.Export => "Save render settings and camera as JSON  ·  E",
            Control.NewSeed => "Restart with a new seed  ·  Shift + R",
            Control.Preset => "Restart with this preset and the current seed.",
            Control.Dt => "Smaller steps improve integration accuracy.",
            Control.Speed => $"Request {60*s.Speed:0.#} steps/s. The actual rate depends on load.",
            Control.Size => "Apparent size only. Gravity is unchanged.",
            Control.Color => "Radial colors show inward and outward motion.",
            _ when !web && s.Model.Preset == "cold" && tree && s.Model.Theta > 0.3 => "At rest is most accurate with Precise (θ 0.3).",
            _ => "H   Hide controls      F   Fullscreen      F1   Help"
        };
        Text(s.Message != "" ? s.Message : warning ? "Large drift. Reduce the integration step." : hint,
            24, 779, 13, warning ? Amber : s.Message != "" ? Accent : Muted);

        if (!menu)
        {
            counts = web ? (s.Web!.Glass ? WebSettings.Counts : WebSettings.LatticeCounts)
                : tree ? [1024, 2048, 4096, 8192, 16384, 32768, 65536, 98304, 131072, 196608, 262144]
                : [128, 256, 512, 1024, 2048, 4096, 8192];
            selected = Math.Max(0, Array.IndexOf(counts, count));
            return;
        }
        // The popup is modal to the config window. Clicks outside dismiss it.
        targets.Clear();
        bool glass = s.Web?.Glass == true;
        int row = glass ? 30 : 35;
        var box = SKRect.Create(181, 347, 191, 12 + row * counts.Length + (glass ? 30 : 0));
        Fill(new SKColor(0, 0, 0, 100));
        c.DrawRoundRect(SKRect.Create(177, 351, 199, box.Height + 4), 10, 10, paint);
        Fill(Tile);
        c.DrawRoundRect(box, 9, 9, paint);
        Stroke(Line);
        c.DrawRoundRect(box, 9, 9, paint);
        if (glass) Text("1B needs ~23 GiB on GPU", 192, box.Bottom - 13, 12, Muted);
        for (int i = 0; i < counts.Length; ++i)
        {
            float y = 353 + i*row;
            Target t = new(Control.CountOption, SKRect.Create(186, y, 181, row), counts[i]);
            targets.Add(t);
            if (i == selected || t == hover) { Fill(t == hover ? Line : Active); c.DrawRoundRect(t.Box, 6, 6, paint); }
            bool current = count == counts[i];
            Text(counts[i].ToString("N0"), 196, y+row/2+6, 15, current ? Accent : Ink, current);
            if (current) Icon(Check, 349, y+row/2, 18, Accent);
        }
    }
}
