using SkiaSharp;

namespace GravityCloud;

// Optional captions are added only to offline PNGs, after GPU readback.
static class Caption
{
    internal static string Family => OperatingSystem.IsWindows() ? "Segoe UI" : OperatingSystem.IsMacOS() ? "Helvetica Neue" : "DejaVu Sans";

    public static void Web(SKCanvas c, int width, int height, WebMesh web, double rewind = 0)
    {
        c.Scale(Math.Min(width / 630f, Math.Clamp(height / 840f, 0.9f, 2)));
        using var paint = new SKPaint { IsAntialias = true, Color = new SKColor(5, 13, 30, 210) };
        using var face = SKTypeface.FromFamilyName(Family, SKFontStyle.Bold);
        using var font = new SKFont(face, 16);
        c.DrawRoundRect(20, 20, 480, 64, 10, 10, paint);
        paint.Color = SKColors.White;
        string mode = web.Settings.Galaxy == null ? "Cosmic Web" : "Galaxy";
        c.DrawText($"{mode}    ·    {web.Settings.Count:N0} particles    ·    Seed {web.Settings.Seed}",
            34, 46, SKTextAlign.Left, font, paint);
        paint.Color = new(95, 231, 210);
        double step = web.ExactStep - rewind;
        c.DrawText($"Step {step:0.##}     a = {web.Settings.ScaleLabel(step)}     z = {web.Settings.Redshift(step):0.00}",
            34, 69, SKTextAlign.Left, font, paint);
    }

    public static void Paint(SKCanvas c, int width, int height, Model model, Diagnostics stats, int color, double rewind = 0)
    {
        float scale = Math.Min(width / 630f, Math.Clamp(height / 840f, 0.9f, 2));
        c.Scale(scale);
        float w = width / scale, h = height / scale;
        using var paint = new SKPaint { IsAntialias = true };
        using var normal = SKTypeface.FromFamilyName(Family);
        using var bold = SKTypeface.FromFamilyName(Family, SKFontStyle.Bold);
        using var font = new SKFont(normal) { Edging = SKFontEdging.Antialias };
        SKColor white = new(228, 238, 250), muted = new(143, 162, 187);
        void Text(string s, float x, float y, float size, SKColor ink, bool strong = false, bool right = false)
        {
            paint.Color = ink;
            font.Typeface = strong ? bold : normal;
            font.Size = size;
            c.DrawText(s, x, y, right ? SKTextAlign.Right : SKTextAlign.Left, font, paint);
        }
        Text("Gravity Cloud", 30, 45, 21, white, true);
        Text(model.Preset switch { "cold" => "From rest", "rotating" => "Rotating", _ => "Warm collapse" },
            31, 72, 14, new(90, 230, 209), true);
        Text($"{model.N:N0} bodies", w-30, 45, 17, white, true, true);
        Text(model.Solver == "tree" ? $"Barnes–Hut   θ {model.Theta:0.##}" : "Direct", w-30, 70, 14, muted, false, true);
        Text($"t  {stats.Time - rewind*model.Dt:0.000}     /     Step {stats.Step - rewind:#,0.##}", 30, h-54, 16, white, true);
        string mode = color switch { 1 => "Speed", 2 => "Radial velocity", _ => "Ice" };
        Text($"{mode}     ·     Seed {model.Seed}", 30, h-30, 14, muted);
    }
}
