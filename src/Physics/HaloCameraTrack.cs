using System.Numerics;

namespace GravityCloud;

// Camera only. Sample the unwrapped core at fixed simulation intervals so
// seeking, dropped frames and changes in playback speed give the same view.
sealed class HaloCameraTrack
{
    Vector3 position, velocity;
    Vector3 prior, a, b, c, d;

    public void Reset(Vector3 center)
    {
        position = prior = a = b = c = d = center;
        velocity = Vector3.Zero;
    }

    public void Push(Vector3 center)
    {
        // Alpha-beta filter with a repeated pole at 0.8. Smooth brief shifts
        // in the sampled peak while following sustained drift without bias.
        var prediction = position + velocity;
        var error = center - prediction;
        position = prediction + .36f * error;
        velocity += .04f * error;
        // Predict one interval ahead to offset one of the spline's two
        // intervals of delay. This keeps the original one-interval framing lag.
        (prior, a, b, c, d) = (a, b, c, d, position + velocity);
    }

    // The GPU can have reached the next tracking boundary while a fractional
    // movie frame still belongs to the preceding span.
    public Vector3 Sample(float u) => u < 0
        ? Spline(prior, a, b, c, 1 + u)
        : Spline(a, b, c, d, u);

    // Uniform cubic B-spline, with continuous velocity and acceleration.
    static Vector3 Spline(Vector3 a, Vector3 b, Vector3 c, Vector3 d, float u)
    {
        float v = 1 - u;
        return b + (v*v*v*(a-b) + (1 + 3*u*(1 + u*v))*(c-b) + u*u*u*(d-b)) / 6;
    }
}
