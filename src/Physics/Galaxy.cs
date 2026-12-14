using System.Numerics;

namespace GravityCloud;

// Disk lengths use cells of a 128³ reference box, independent of the parent mesh.
sealed record GalaxySettings(int? BirthStep = null, int Halo = 1, float[]? Anchor = null,
    int Tracers = 196608, float DiskRadius = 5.2f, float Thickness = 0.045f,
    float Tilt = 14, float Azimuth = 55, float Spin = 1,
    float WebLight = 0.035f, float DiskLight = 1, bool Refine = true, bool Follow = true)
{
    public int Birth(int resolution) => BirthStep ?? (int)Math.Round(706.0 * resolution / 512);
    public int SelectAt(int resolution) => Math.Max(0, Birth(resolution) - 96 * resolution / 512);

    public static bool IsOption(string key) => key is "--birth-step" or "--halo" or "--anchor" or "--tracers" or "--disk-radius" or "--disk-thickness"
        or "--disk-tilt" or "--disk-azimuth" or "--disk-spin" or "--web-light" or "--disk-light" or "--refine" or "--follow";

    public GalaxySettings WithOption(string key, string value)
    {
        bool Toggle() => value switch { "on" => true, "off" => false,
            _ => throw new ArgumentException($"Choose on or off for {key}.") };
        return key switch
        {
            "--birth-step" => this with { BirthStep = int.Parse(value) },
            "--halo" => this with { Halo = int.Parse(value) },
            "--anchor" => this with { Anchor = value.Split(',').Select(float.Parse).ToArray() },
            "--tracers" => this with { Tracers = int.Parse(value) },
            "--disk-radius" => this with { DiskRadius = float.Parse(value) },
            "--disk-thickness" => this with { Thickness = float.Parse(value) },
            "--disk-spin" => this with { Spin = float.Parse(value) },
            "--disk-tilt" => this with { Tilt = float.Parse(value) },
            "--disk-azimuth" => this with { Azimuth = float.Parse(value) },
            "--web-light" => this with { WebLight = float.Parse(value) },
            "--disk-light" => this with { DiskLight = float.Parse(value) },
            "--refine" => this with { Refine = Toggle() },
            "--follow" => this with { Follow = Toggle() },
            _ => throw new ArgumentException($"Unknown Galaxy option {key}.")
        };
    }

    public void Validate(int resolution)
    {
        if (Birth(resolution) <= 96 * resolution / 512 || Birth(resolution) > 10 * resolution)
            throw new ArgumentException("Choose a disk birth step after the tracking interval and within ten reference epochs.");
        if (Halo is < 1 or > 4 || Anchor != null && (Anchor.Length != 3 || Anchor.Any(v => !(v >= 0 && v <= 1))))
            throw new ArgumentException("Galaxy requires halo rank 1–4 and an optional [x,y,z] anchor in box coordinates.");
        if (Tracers is < 4096 or > 1048576 || !(DiskRadius is >= 1 and <= 9 && Thickness is >= 0.005f and <= 0.6f
            && Tilt is >= 0 and <= 180 && Azimuth is >= -360 and <= 360 && Spin is >= -2 and <= 2
            && WebLight is >= 0 and <= 1 && DiskLight is >= 0 and <= 5))
            throw new ArgumentException("Invalid disk parameters. Check tracer count, size, angles, spin and brightness.");
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public Vector3 Normal
    {
        get
        {
            float t = float.DegreesToRadians(Tilt), a = float.DegreesToRadians(Azimuth);
            return new(MathF.Sin(t) * MathF.Cos(a), MathF.Sin(t) * MathF.Sin(a), MathF.Cos(t));
        }
    }
}

static class Halo
{
    public static Vector3 Wrap(Vector3 v, float box) => v - box * Vector3.Round(v / box);

    // Score local mass in a 3x3x3 aperture. Suppress nearby peaks to avoid
    // offering several ranks for the same extended object.
    public static Vector3 Select(ReadOnlySpan<Vector4> points, int mesh, GalaxySettings g)
    {
        const int size = 128;
        var grid = new int[size * size * size];
        static int At(int x, int y, int z) => (x & 127) + ((y & 127) << 7) + ((z & 127) << 14);
        foreach (var p in points)
        {
            var a = p.AsVector3() * ((float)size / mesh);
            grid[At((int)a.X, (int)a.Y, (int)a.Z)]++;
        }
        var anchor = g.Anchor is { } pos ? size * new Vector3(pos) : (Vector3?)null;
        var scores = new float[grid.Length];
        Parallel.For(0, size, z =>
        {
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                int i = At(x,y,z);
                if (grid[i] == 0) continue;
                int mass = 0;
                for (int c = z-1; c <= z+1; c++)
                for (int b = y-1; b <= y+1; b++)
                    mass += grid[At(x-1,b,c)] + grid[At(x,b,c)] + grid[At(x+1,b,c)];
                float penalty = anchor is Vector3 h
                    ? 1 + Wrap(new Vector3(x+.5f,y+.5f,z+.5f) - h, size).LengthSquared() / 9 : 1;
                scores[i] = mass / penalty;
            }
        });
        Vector3 peak = default;
        for (int rank = 1; rank <= g.Halo; rank++)
        {
            int best = 0;
            for (int i = 1; i < scores.Length; i++)
                if (scores[i] > scores[best]) best = i;
            if (scores[best] == 0) break;
            int x = best & 127, y = (best >> 7) & 127, z = best >> 14;
            peak = new(x+.5f, y+.5f, z+.5f);
            for (int k = -8; k <= 8; k++)
            for (int j = -8; j <= 8; j++)
            for (int i = -8; i <= 8; i++)
                if (i*i+j*j+k*k <= 64) scores[At(x+i,y+j,z+k)] = 0;
        }
        return peak * (mesh / (float)size);
    }

    // Work in the unwrapped neighborhood. Follow the previous core through
    // close passes instead of jumping to the brightest object every frame.
    public static Vector3 Locate(ReadOnlySpan<Vector4> points, Vector3 prediction, int mesh)
    {
        float unit = mesh / 128f;
        Vector3 c = prediction;
        foreach (float r in (ReadOnlySpan<float>)[2.4f, 1.8f, 1.3f, 1, .8f, .67f, .55f, .5f])
        {
            Vector3 sum = default;
            int n = 0;
            foreach (var p in points)
            {
                Vector3 d = Wrap(p.AsVector3() - c, mesh);
                if (d.LengthSquared() >= r*r*unit*unit) continue;
                sum += d;
                n++;
            }
            if (n < 12) break;
            c += sum / n;
        }
        return c;
    }

    public static Vector4[] Disk(WebSettings w, Vector3 center, ReadOnlySpan<Vector4> state)
    {
        var g = w.Galaxy!;
        float unit = w.Mesh / 128f;
        Vector3 velocity = default;
        int n = 0;
        const int bins = 1024;
        var mass = new int[bins+1];
        for (int i = 0; i < w.Count; i++)
        {
            float r = Wrap(state[i].AsVector3() - center, w.Mesh).Length();
            if (r <= g.DiskRadius * unit) mass[(int)(bins * r / (g.DiskRadius * unit))]++;
            if (r > .75f * unit) continue;
            velocity += state[w.Count+i].AsVector3();
            n++;
        }
        velocity /= Math.Max(1, n);
        for (int i = 1; i <= bins; ++i) mass[i] += mass[i-1];
        var random = new Random(w.Seed ^ 0x74696465);
        float Normal() => MathF.Sqrt(-2 * MathF.Log(1-random.NextSingle())) * MathF.Cos(MathF.Tau * random.NextSingle());
        var z = g.Normal;
        var a = Vector3.Normalize(Vector3.Cross(MathF.Abs(z.Y) < .99f ? Vector3.UnitY : Vector3.UnitX, z));
        var b = Vector3.Cross(z, a);
        var disk = new Vector4[2*g.Tracers];
        float gravity = 1.5f * w.Mesh * w.Mesh * w.Mesh / (4 * MathF.PI * w.Count);
        float epsilon = g.Refine ? .25f : 1;
        for (int i = 0; i < g.Tracers; i++)
        {
            // Exponential surface density has radial PDF proportional to r exp(-r/h).
            float u;
            do u = -.2154f * MathF.Log((1-random.NextSingle()) * (1-random.NextSingle()));
            while (u is < .012f or > 1);
            float r = u * unit * g.DiskRadius;
            var (sin,cos) = MathF.SinCos(MathF.Tau * random.NextSingle());
            float speed = MathF.Sqrt(gravity * mass[(int)(bins*u)] / MathF.Sqrt(r*r + epsilon*epsilon));
            var pos = center + r*(cos*a+sin*b) + Normal()*unit*g.Thickness*z;
            var v = velocity + g.Spin * speed * (cos*b-sin*a) + 1.3f*unit*new Vector3(Normal(),Normal(),Normal());
            float Periodic(float x) => x - w.Mesh * MathF.Floor(x/w.Mesh);
            disk[i] = new(Periodic(pos.X), Periodic(pos.Y), Periodic(pos.Z), 0);
            disk[g.Tracers+i] = new(v,0);
        }
        return disk;
    }
}
