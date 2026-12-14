using System.Numerics;

namespace GravityCloud.Cli;

// All samples are indexed directly. Preview and resume use exactly the same
// times as a full run, without accumulating a rounding error per frame.
sealed class Timeline
{
    public readonly int Count;
    public readonly double Duration, FirstStep, LastStep;
    readonly WebSettings? linearWeb;
    readonly double firstScale, lastScale;
    readonly StepKey[]? keys;

    public Timeline(RenderRequest request)
    {
        var t = request.Config.Timeline;
        if (t.Duration <= 0 || t.Fps <= 0) throw new ArgumentException("Duration and FPS must be positive.");
        Duration = (double)t.Duration;
        Count = checked((int)Math.Round(t.Duration * t.Fps, MidpointRounding.AwayFromZero));
        if (Count < 1) throw new ArgumentException("The selected duration and FPS give zero frames.");
        if (request.Preview?.Any(f => f < 0 || f >= Count) == true)
            throw new ArgumentException($"Preview frames must be between 0 and {Count-1}.");

        var web = request.Options.Web;
        bool scales = t.StartScale.HasValue || t.EndScale.HasValue || t.Progression != null;
        bool times = t.StartTime.HasValue || t.EndTime.HasValue;
        if (t.StepKeys is { } path)
        {
            if (times || scales || t.StartStep != null || t.EndStep != null || path.Length < 2 ||
                path.Any(k => k == null || !double.IsFinite(k.Time) || !double.IsFinite(k.Step)) ||
                path[0].Time != 0 || path[^1].Time != Duration ||
                path.Zip(path.Skip(1)).Any(pair => pair.First.Time >= pair.Second.Time || pair.First.Step > pair.Second.Step))
                throw new ArgumentException("Use stepKeys alone with increasing times from 0 to duration and nondecreasing steps.");
            keys = path;
            FirstStep = path[0].Step;
            LastStep = path[^1].Step;
        }
        else if (t.StartStep.HasValue || t.EndStep.HasValue)
        {
            if (times || scales || t.EndStep == null)
                throw new ArgumentException("Use an end step and optional start step without times or scales.");
            FirstStep = t.StartStep ?? 0;
            LastStep = t.EndStep.Value;
        }
        else if (web != null)
        {
            if (times || t.Progression is not (null or "logarithmic" or "linear"))
                throw new ArgumentException("Web requires scales and logarithmic or linear progression.");
            firstScale = t.StartScale ?? 0.025;
            lastScale = t.EndScale ?? 1;
            if (!(firstScale >= 0.025 && firstScale <= lastScale && double.IsFinite(lastScale)))
                throw new ArgumentException("Web needs 0.025 <= startScale <= endScale.");
            FirstStep = StepAtScale(web, firstScale);
            LastStep = StepAtScale(web, lastScale);
            if (t.Progression == "linear") linearWeb = web;
        }
        else
        {
            if (scales) throw new ArgumentException("Use startTime and endTime for a cloud.");
            FirstStep = (t.StartTime ?? 0) / request.Options.Model.Dt;
            LastStep = (t.EndTime ?? 2) / request.Options.Model.Dt;
        }
        if (!(FirstStep >= 0 && FirstStep <= LastStep && LastStep <= int.MaxValue))
            throw new ArgumentException("Expected 0 <= start <= end within the supported step range.");
    }

    static double StepAtScale(WebSettings web, double scale) =>
        Math.Max(0, web.Resolution + Math.Log(scale) / web.StepSize);

    public (double Time, double Step) Sample(int index)
    {
        double u = Count == 1 ? 0 : (double)index / (Count - 1);
        double step = linearWeb == null ? double.Lerp(FirstStep, LastStep, u)
            : StepAtScale(linearWeb, double.Lerp(firstScale, lastScale, u));
        if (keys != null)
        {
            double time = u * Duration;
            int i = 1;
            while (i+1 < keys.Length && keys[i].Time < time) i++;
            var a = keys[i-1];
            var b = keys[i];
            step = double.Lerp(a.Step, b.Step, (time - a.Time)/(b.Time - a.Time));
        }
        // Avoid doing a whole extra solve for an integer landing a few ulps high.
        if (Math.Abs(step - Math.Round(step)) < 1e-9) step = Math.Round(step);
        return (u * Duration, step);
    }
}

sealed class CameraPath
{
    readonly record struct Pose(double Time, Vector3 Target, Quaternion Rotation, float Distance,
        float Exposure, float Radius, ShellSettings Shell);
    readonly Pose[] poses;
    readonly bool smooth;
    readonly Vector3 orbitAxis;
    readonly double orbitRate;
    public Camera Camera { get; }

    public CameraPath(RenderRequest request, double duration)
    {
        var c = request.Config.Camera;
        var o = request.Options;
        if (c.Interpolation is not ("linear" or "smooth"))
            throw new ArgumentException("Camera interpolation must be smooth or linear.");
        smooth = c.Interpolation == "smooth";
        Camera = o.Web == null ? new() : o.WebCamera();

        static Vector3 Point(float[]? a, Vector3 fallback) => a switch
        {
            null => fallback,
            [var x, var y, var z] when float.IsFinite(x) && float.IsFinite(y) && float.IsFinite(z) => new(x,y,z),
            _ => throw new ArgumentException("Camera coordinates need three finite values.")
        };
        var target = Point(c.Target, Camera.Pivot);
        var rotation = Camera.Rotation;
        if (c.Rotation != null)
        {
            if (c.Rotation is not [var x, var y, var z, var w])
                throw new ArgumentException("Camera rotation must be a quaternion [x,y,z,w].");
            rotation = new(x,y,z,w);
            if (!(rotation.LengthSquared() is > 1e-12f and < float.MaxValue))
                throw new ArgumentException("Invalid camera quaternion.");
            rotation = Quaternion.Normalize(rotation);
        }
        // A separate yaw clock keeps the camera turning through eased zooms
        // and exposure changes, including when previewing individual frames.
        if (!float.IsFinite(c.OrbitDegrees ?? 0)) throw new ArgumentException("Orbit angle must be finite.");
        orbitAxis = Vector3.Transform(Vector3.UnitY, rotation);
        orbitRate = (c.OrbitDegrees ?? 0) * (Math.PI / 180) / duration;
        float distance = c.Distance ?? Camera.Distance;
        float reference = c.ReferenceDistance ?? Camera.ReferenceDistance;
        if (!(distance > 0 && reference > 0)) throw new ArgumentException("Camera distances must be positive.");
        Camera.SetPose(target, rotation, distance, reference);
        var normal = Point(c.PlaneNormal, Camera.Forward);
        if (!(normal.LengthSquared() is > 1e-12f and < float.MaxValue))
            throw new ArgumentException("Invalid plane normal.");
        Camera.SetPlane(Vector3.Normalize(normal), c.PlaneOffset);

        var destination = target + Camera.Forward * (o.Web != null ? 1f : distance * 0.8f);
        if (c.Preset is not (null or "custom") && c.Keyframes != null)
            throw new ArgumentException("Use camera keyframes or a preset.");
        CameraKey[] keys = (c.Preset ?? (c.Keyframes == null ? "static" : "custom")) switch
        {
            "static" => [new(0)],
            "orbit" when c.OrbitDegrees.HasValue => [new(0)],
            "orbit" => [new(0), new(duration, Yaw: 90)],
            "zoom" => [new(0), new(duration, Zoom: 2)],
            "fly-through" => [new(0), new(duration, Target: [destination.X, destination.Y, destination.Z])],
            "custom" when c.Keyframes is { Length: > 0 } => c.Keyframes,
            _ => throw new ArgumentException("Choose static, orbit, zoom, fly-through or supply camera.keyframes.")
        };
        poses = new Pose[keys.Length];
        for (int i = 0; i < keys.Length; i++)
        {
            var key = keys[i];
            if (key == null || !(key.Time >= 0 && key.Time <= duration) || (i > 0 && key.Time <= poses[i-1].Time))
                throw new ArgumentException("Camera keyframe times must increase within the video duration.");
            if (!(key.Zoom > 0 && float.IsFinite(distance / key.Zoom))
                || key.Exposure is <= 0 or > 100 || key.Radius is < 0.1f or > 1.25f
                || (key.Radius.HasValue && (o.Web == null || o.View != WebView.Volume)))
                throw new ArgumentException("Check camera zoom, exposure and volume radius.");
            if (o.View != WebView.Shell && (key.ShellRadius != null || key.ShellThickness != null || key.FilamentEmphasis != null))
                throw new ArgumentException("Shell keyframes require Shell view.");
            var shell = new ShellSettings(key.ShellRadius ?? o.Shell.Radius, key.ShellThickness ?? o.Shell.Thickness,
                key.FilamentEmphasis ?? o.Shell.Emphasis);
            shell.Validate();
            const float rad = MathF.PI / 180;
            Quaternion delta = Quaternion.CreateFromYawPitchRoll(key.Yaw * rad, key.Pitch * rad, key.Roll * rad);
            poses[i] = new(key.Time, Point(key.Target, target), rotation * delta, distance / key.Zoom,
                key.Exposure ?? o.Exposure, key.Radius ?? o.Radius, shell);
        }
    }

    public float Apply(double time)
    {
        int i = 0;
        while (i+1 < poses.Length && poses[i+1].Time <= time) i++;
        var a = poses[i];
        var b = poses[Math.Min(poses.Length-1, i+1)];
        float u = a.Time == b.Time ? 0 : (float)Math.Clamp((time - a.Time)/(b.Time - a.Time), 0, 1);
        if (smooth) u = u*u*(3 - 2*u);
        var rotation = Quaternion.Slerp(a.Rotation, b.Rotation, u);
        if (orbitRate != 0)
            rotation = Quaternion.Normalize(Quaternion.CreateFromAxisAngle(orbitAxis, (float)(time * orbitRate)) * rotation);
        Camera.SetPose(Vector3.Lerp(a.Target, b.Target, u), rotation,
            a.Distance * MathF.Pow(b.Distance / a.Distance, u), Camera.ReferenceDistance);
        Camera.Radius = float.Lerp(a.Radius, b.Radius, u);
        Camera.Shell = new(float.Lerp(a.Shell.Radius, b.Shell.Radius, u),
            float.Lerp(a.Shell.Thickness, b.Shell.Thickness, u), float.Lerp(a.Shell.Emphasis, b.Shell.Emphasis, u));
        return float.Lerp(a.Exposure, b.Exposure, u);
    }
}
