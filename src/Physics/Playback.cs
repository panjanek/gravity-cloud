using System.Diagnostics;

namespace GravityCloud;

// The viewer owns its last two frames. Producer and mailbox each own a separate buffer.
sealed class Playback : IDisposable
{
    readonly object gate = new();
    readonly Thread worker;
    readonly AutoResetEvent wake = new(false);
    readonly Simulation sim;
    readonly LiveProfile? profile;
    public Octree? Tree => sim.Gravity as Octree;
    readonly string output;
    Snapshot pending, next;
    bool available;
    volatile bool stop;
    volatile Exception? failure;
    int requested;
    public volatile bool Paused;
    public volatile float Speed = 1;
    double stepSize;
    public double StepSize
    {
        get => Volatile.Read(ref stepSize);
        set => Volatile.Write(ref stepSize, value);
    }

    public Playback(Model model, Snapshot visible, bool paused, string output, GpuWalk? gpu,
                    LiveProfile? profile, float speed = 1)
    {
        this.profile = profile;
        sim = new(model, gpu, allowFallback: profile == null);
        this.output = output;
        visible.Fill(sim);
        pending = new(model.N);
        next = new(model.N);
        Paused = paused;
        Speed = speed;
        StepSize = model.Dt;
        worker = new Thread(Produce) { Name = "Gravity", IsBackground = true };
        worker.Start();
    }

    public void Read(ref Snapshot visible, ref Snapshot previous)
    {
        if (failure != null) throw new InvalidOperationException("Simulation stopped", failure);
        lock (gate)
        {
            if (!available) return;
            (previous, visible, pending) = (visible, pending, previous);
            available = false;
        }
    }

    public void SingleStep()
    {
        Paused = true;
        Interlocked.Increment(ref requested);
        wake.Set();
    }

    void Produce()
    {
        try
        {
            var clock = Stopwatch.StartNew();
            profile?.Start();
            double due = 0;
            while (!stop)
            {
                double now = clock.Elapsed.TotalSeconds;
                if (Volatile.Read(ref requested) > 0)
                    Interlocked.Decrement(ref requested);
                else if (Paused || due > now)
                {
                    if (Paused) due = now;
                    wake.WaitOne(Paused ? 20 : Math.Clamp((int)((due-now)*1000), 1, 16));
                    continue;
                }
                double period = 1 / (60.0 * Speed);
                due = Math.Max(due + period, now - period);
                long start = Stopwatch.GetTimestamp();
                Program.Advance(sim, output, StepSize);
                next.Fill(sim);
                profile?.Step(sim, start, next.PublishedAt);
                lock (gate)
                {
                    (next, pending) = (pending, next);
                    available = true;
                }
                if (profile != null && sim.Stats.Step == profile.Target) return;
            }
        }
        catch (Exception error) { failure = error; }
    }

    public void Dispose()
    {
        stop = true;
        wake.Set();
        worker.Join();
        wake.Dispose();
    }
}
