using System.Numerics;
using System.Text.Json.Serialization;

namespace GravityCloud;

[JsonConverter(typeof(JsonStringEnumConverter<WebView>))]
enum WebView { Volume, Fixed, Follow, Shell }

// Radius and full width at half maximum are in periodic box widths.
readonly record struct ShellSettings(float Radius, float Thickness, float Emphasis)
{
    public static readonly ShellSettings Default = new(0.836f, 0.08332f, 1);
    public const float MinRadius = 0.1f, MaxRadius = 1.25f, MinThickness = 0.02f, MaxThickness = 0.30f;

    public void Validate()
    {
        if (!(Radius is >= MinRadius and <= MaxRadius && Thickness is >= MinThickness and <= MaxThickness
            && Emphasis is >= 0 and <= 1))
            throw new ArgumentException("Shell radius must be 0.1–1.25, thickness 0.02–0.30 and filament emphasis 0–1.");
    }
}

record CameraAction(int Step, string Action, float X = 0.5f, float Y = 0.5f, float Dx = 0, float Dy = 0, float Amount = 0);

sealed class Camera
{
    const float Focal = 1.20710678f; // 45 degree vertical field of view
    public Quaternion Rotation { get; private set; } = Quaternion.Identity;
    public Vector3 Pivot { get; private set; }
    public float Distance { get; private set; } = 3.1f;
    public float ReferenceDistance { get; private set; } = 3;
    public Vector3 Right => Vector3.Transform(Vector3.UnitX, Rotation);
    public Vector3 Up => Vector3.Transform(Vector3.UnitY, Rotation);
    public Vector3 Forward => Vector3.Transform(-Vector3.UnitZ, Rotation);
    public Vector3 Eye => Pivot - Forward * Distance;

    public Camera Framed(Vector3 pivot, float zoom)
    {
        var view = (Camera)MemberwiseClone();
        view.Pivot = pivot;
        view.Distance /= zoom;
        return view;
    }
    public bool Orthographic { get; private init; }
    public float ViewHeight => Distance / Focal;
    public float Slice { get; private set; } = 0.5f;
    public const float DefaultRadius = 0.8f;
    public const WebView DefaultView = WebView.Fixed;
    public const float DefaultDepth = 0.14f, DefaultWebExposure = 1.15f;
    public WebView View { get; private set; }
    public float Radius { get; set; } = DefaultRadius;
    public ShellSettings Shell { get; set; } = ShellSettings.Default;
    Vector3 lockedNormal, planeOrigin;
    public Vector3 SliceNormal => View == WebView.Follow ? Forward : lockedNormal;
    public float PlaneOffset => View == WebView.Fixed ? Vector3.Dot(planeOrigin - Pivot, lockedNormal) : 0;

    public static Camera Web(float slice = 0.5f, WebView view = DefaultView, float radius = DefaultRadius)
    {
        var camera = new Camera { Orthographic = true, View = view, Radius = radius };
        camera.ResetSlice();
        camera.SetSlice(slice);
        return camera;
    }

    void ResetSlice()
    {
        Rotation = Quaternion.CreateFromYawPitchRoll(0.39f, -0.26f, 0);
        Pivot = new Vector3(0.5f);
        LockPlane();
        Slice = 0.5f;
        Distance = ReferenceDistance = 0.74f * Focal;
    }

    void LockPlane()
    {
        lockedNormal = Forward;
        planeOrigin = Pivot;
    }

    public void SetView(WebView view)
    {
        if (View == view) return;
        View = view;
        if (view == WebView.Fixed) LockPlane();
    }

    public void SetSlice(float value)
    {
        Vector3 shift = SliceNormal * (value - Slice);
        Pivot += shift;
        planeOrigin += shift;
        Slice = value;
    }

    // Keep the locked plane independent of the animated camera, including
    // its signed offset after a pan in a saved, tilted view.
    public void SetPose(Vector3 target, Quaternion rotation, float distance, float referenceDistance)
    {
        Pivot = target;
        Rotation = rotation;
        Distance = distance;
        ReferenceDistance = referenceDistance;
    }

    public void SetPlane(Vector3 normal, float offset)
    {
        lockedNormal = normal;
        planeOrigin = Pivot + offset * normal;
    }

    // Mouse positions are fractions of the viewport, shared by live input and replay.
    public void Apply(CameraAction input, float aspect, Body[] bodies)
    {
        float x = input.X, y = input.Y;
        switch (input.Action)
        {
            case "orbit":
                Vector3 p = OnBall(x, y, aspect);
                Vector3 q = OnBall(x + input.Dx, y + input.Dy, aspect);
                var turn = new Quaternion(Vector3.Cross(q, p), 1 + Vector3.Dot(q, p));
                if (turn.LengthSquared() > 1e-10f) Rotation = Quaternion.Normalize(Rotation * turn);
                break;
            case "pan":
                Pivot += (Up * input.Dy - Right * (aspect * input.Dx)) * (Distance / Focal);
                break;
            case "dolly":
                float distance = Math.Clamp(Distance * MathF.Pow(0.86f, input.Amount), 0.012f, 100000);
                if (Orthographic) distance = Math.Clamp(distance, 0.05f * Focal,
                    Math.Max(0.74f, 1.65f / Math.Max(1, aspect)) * Focal);
                Pivot += (Right * ((x - 0.5f) * aspect) + Up * (0.5f - y)) * ((Distance - distance) / Focal);
                Distance = distance;
                break;
            case "focus":
                if (Orthographic)
                    Pivot += (Right * ((x - 0.5f) * aspect) + Up * (0.5f - y)) * ViewHeight;
                else Pick(x, y, aspect, bodies);
                break;
            case "home":
                if (Orthographic) { ResetSlice(); break; }
                Rotation = Quaternion.Identity;
                Pivot = Vector3.Zero;
                float[] radii = Array.ConvertAll(bodies, body => body.Point.Length());
                Array.Sort(radii);
                Distance = Math.Max(0.04f, 3.05f * radii[(int)((radii.Length - 1) * 0.95)] / Math.Min(aspect, 1));
                ReferenceDistance = Distance;
                break;
            default: throw new ArgumentException($"Unknown camera action '{input.Action}'.");
        }
    }

    static Vector3 OnBall(float x, float y, float aspect)
    {
        float u = (2 * x - 1) * aspect, v = 1 - 2 * y;
        float r2 = u * u + v * v;
        float z = r2 < 0.5f ? MathF.Sqrt(1 - r2) : 0.5f / MathF.Sqrt(r2);
        return Vector3.Normalize(new Vector3(u, v, z));
    }

    void Pick(float x, float y, float aspect, Body[] bodies)
    {
        Vector3 eye = Eye, forward = Forward, right = Right, up = Up, chosen = Pivot;
        float best = 0.025f * 0.025f, distance = Distance;
        foreach (var b in bodies)
        {
            var d = b.Point - eye;
            float depth = Vector3.Dot(d, forward);
            if (depth < 0.012f) continue;
            float dx = Focal * Vector3.Dot(d, right) / depth - (x - 0.5f) * aspect;
            float dy = Focal * Vector3.Dot(d, up) / depth - (0.5f - y);
            float score = dx * dx + dy * dy;
            if (score >= best) continue;
            best = score;
            chosen = b.Point;
            distance = depth;
        }
        Pivot = chosen;
        Distance = distance;
    }

    public Vector4[] Uniforms(int width, int height, int color, float particleSize) =>
        [new(Eye, ReferenceDistance), new(Right, particleSize), new(Up, 0), new(Forward, 0), new(width, height, Focal * height, color)];
}
