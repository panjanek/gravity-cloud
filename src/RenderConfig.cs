using System.Text.Json;
using System.Text.Json.Serialization;

namespace GravityCloud;

// Shared between the interactive exporter, the console and saved render jobs.
// Nullable simulation parameters belong to one solver or take a preset default.
sealed record SceneConfig(string Mode = "cloud", int Seed = 42, int? Particles = null,
    string? Layout = null, int? GravityMesh = null, int? InitialField = null,
    double? InitialContrast = null, int? StepsToOne = null,
    string? Preset = null, string? Compute = null, string? Solver = null,
    double? Theta = null, double? Epsilon = null, double? Dt = null, int? Workers = null,
    GalaxySettings? Galaxy = null)
{
    public static SceneConfig From(Model m, WebSettings? web, bool gpu) => web != null
        ? new(web.Galaxy == null ? "web" : "galaxy", web.Seed, web.Count, web.Glass ? "glass" : "lattice", web.Mesh,
            web.Field, web.Contrast, web.Resolution, Galaxy: web.Galaxy)
        : new("cloud", m.Seed, m.N, Preset: m.Preset, Compute: gpu ? "gpu" : "cpu",
            Solver: m.Solver, Theta: m.Theta, Epsilon: m.Epsilon, Dt: m.Dt, Workers: m.Workers);
}

sealed record StepKey(double Time, double Step);

sealed record TimelineConfig(decimal Duration = 30, int Fps = 60,
    double? StartScale = null, double? EndScale = null, string? Progression = null,
    double? StartTime = null, double? EndTime = null, int? StartStep = null, int? EndStep = null,
    StepKey[]? StepKeys = null)
{
    public static TimelineConfig ForExport(long step, double? exactStep)
    {
        var result = new TimelineConfig();
        if (exactStep is double s && s > 0 && s <= int.MaxValue && s != step)
            return result with { StepKeys = [new(0, 0), new((double)result.Duration, s)] };
        return result with { EndStep = step is > 0 and <= int.MaxValue ? (int)step : null };
    }
}

// Numeric values match style.x in web.comp.hlsl.
enum WebPalette { Classic, Adaptive, Density, Velocity, Violet }

readonly record struct WebAppearance(WebPalette Palette, float Sharpness = .6f,
    float Glow = .2f, float TemporalSmoothing = 0, float Highlights = .8f)
{
    public static readonly WebAppearance Live = new(WebPalette.Classic);
    public static readonly WebAppearance Movie = new(WebPalette.Adaptive);
    public string Name => Palette.ToString().ToLowerInvariant();
    public static WebPalette Parse(string name) => name switch
    {
        "classic" => WebPalette.Classic, "adaptive" => WebPalette.Adaptive,
        "density" => WebPalette.Density, "velocity" => WebPalette.Velocity,
        "violet" => WebPalette.Violet,
        _ => throw new ArgumentException("Choose classic, adaptive, density, velocity or violet.")
    };
}

sealed record ImageConfig(int Width = 1920, int Height = 1080, float? Exposure = null,
    string? View = null, float? Radius = null, float? Slice = null, float? Depth = null,
    string? Color = null, float? ParticleSize = null, bool Hud = false,
    int Supersampling = 1, float MotionBlur = 0,
    float? ShellRadius = null, float? ShellThickness = null, float? FilamentEmphasis = null,
    string? Palette = null, float? Sharpness = null, float? Glow = null, float? TemporalSmoothing = null,
    float? Highlights = null)
{
    public static ImageConfig From(int width, int height, float exposure, bool hud, Camera camera,
        float depth, int color, float particleSize, WebAppearance? appearance = null)
    {
        if (!camera.Orthographic)
            return new(width, height, exposure, Color: Options.Colors[color], ParticleSize: particleSize, Hud: hud);
        var look = appearance ?? WebAppearance.Live;
        var image = new ImageConfig(width, height, exposure, camera.View.ToString().ToLowerInvariant(),
            Slice: camera.Slice, Hud: hud, Palette: look.Name, TemporalSmoothing: look.TemporalSmoothing,
            Sharpness: look.Palette == WebPalette.Classic ? null : look.Sharpness,
            Glow: look.Palette == WebPalette.Classic ? null : look.Glow,
            Highlights: look.Palette == WebPalette.Classic ? null : look.Highlights);
        if (camera.View == WebView.Shell)
            return image with
            {
                ShellRadius = camera.Shell.Radius, ShellThickness = camera.Shell.Thickness,
                FilamentEmphasis = camera.Shell.Emphasis
            };
        return image with { Radius = camera.Radius, Depth = depth };
    }
}

sealed record CameraKey(double Time, float Yaw = 0, float Pitch = 0, float Roll = 0,
    float Zoom = 1, float[]? Target = null, float? Exposure = null, float? Radius = null,
    float? ShellRadius = null, float? ShellThickness = null, float? FilamentEmphasis = null);

sealed record CameraConfig(string? Preset = null, string Interpolation = "smooth",
    CameraKey[]? Keyframes = null, float[]? Target = null, float[]? Rotation = null,
    float? Distance = null, float? ReferenceDistance = null, float[]? PlaneNormal = null,
    float PlaneOffset = 0, float? OrbitDegrees = null)
{
    public static CameraConfig From(Camera c) => new(
        Target: [c.Pivot.X, c.Pivot.Y, c.Pivot.Z],
        Rotation: [c.Rotation.X, c.Rotation.Y, c.Rotation.Z, c.Rotation.W],
        Distance: c.Distance, ReferenceDistance: c.ReferenceDistance,
        PlaneNormal: c.Orthographic && c.View == WebView.Fixed
            ? [c.SliceNormal.X, c.SliceNormal.Y, c.SliceNormal.Z] : null,
        PlaneOffset: c.PlaneOffset);
}

sealed record OutputConfig(string? Directory = null, string Format = "png", bool Resume = false);

sealed record RenderConfig
{
    public int Version { get; init; } = 1;
    public string Backend { get; init; } = "auto";
    public SceneConfig Simulation { get; init; } = new();
    public TimelineConfig Timeline { get; init; } = new();
    public ImageConfig Render { get; init; } = new();
    public CameraConfig Camera { get; init; } = new();
    public OutputConfig Output { get; init; } = new();

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false
    };

    public static RenderConfig Load(string path) =>
        JsonSerializer.Deserialize<RenderConfig>(File.ReadAllText(path), Json)
        ?? throw new ArgumentException("Expected a render configuration.");

    public string Serialize() => JsonSerializer.Serialize(this, Json);
}
