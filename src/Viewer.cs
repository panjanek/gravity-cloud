using System.Diagnostics;
using SDL;
using static SDL.SDL3;
using static SDL.SDL_EventType;
using Key = SDL.SDL_Keycode;

namespace GravityCloud;

unsafe sealed class Viewer(Options options, Renderer renderer, SDL_Window* window)
{
    readonly Stopwatch clock = Stopwatch.StartNew();
    Model model = options.Model;
    Snapshot state = new(options.Model.N);
    Snapshot previous = new(options.Model.N);
    Playback playback = null!;
    readonly LiveProfile? profile = options.ProfileSteps == 0 ? null : new(options.ProfileSteps);
    ConfigWindow panel = null!;
    Camera camera = new();
    int color = options.Color;
    float exposure = options.Exposure, particleSize = options.ParticleSize;
    bool running = true, save, savePanel, fullscreen, restorePanel;
    byte dragging;
    string message = "";
    double messageUntil;
    int frames, lastStep, fps, rate;
    double since;

    public void Run()
    {
        using var config = new ConfigWindow(window, options.Hud, Change);
        panel = config;
        playback = new(model, state, options.Paused, options.Output, SelectDevice(options.UseGpu), profile);
        try
        {
            if (options.Fullscreen) ToggleFullscreen();
            while (running)
            {
                SDL_Event e;
                while (SDL_PollEvent(&e)) Handle(e);
                if (!running) break;
                playback.Read(ref state, ref previous);
                if (playback.Tree is { FallbackReason: { } reason } tree)
                {
                    tree.FallbackReason = null;
                    GpuUnavailable(reason);
                }
                double now = clock.Elapsed.TotalSeconds;
                if (now - since >= 0.75)
                {
                    fps = (int)Math.Round(frames/(now - since));
                    rate = Math.Max(0, (int)Math.Round((state.Stats.Step - lastStep)/(now - since)));
                    since = now;
                    lastStep = state.Stats.Step;
                    frames = 0;
                }
                panel.Refresh(new(model, state.Stats, playback.Paused, fullscreen, playback.Tree?.Accelerator != null, playback.Speed, color,
                    particleSize, exposure, fps, rate, now < messageUntil ? message : ""), now);
                if (save)
                {
                    string name = $"cloud-{DateTime.Now:yyyyMMdd-HHmmss-fff}";
                    Program.Save(renderer, options.Output, name, model,
                        state, camera, color, exposure, particleSize);
                    if (savePanel && panel.Visible)
                        panel.SaveImage(Path.Combine(options.Output, name + "-controls.png"));
                    save = savePanel = false;
                    Notify("PNG and JSON saved");
                }
                else
                {
                    var size = renderer.Draw(state, camera, color, exposure, particleSize, previous: playback.Paused ? null : previous);
                    if (profile != null)
                    {
                        if (size.Width > 0) profile.Frame(size);
                        if (state.Stats.Step == profile.Target) running = false;
                    }
                }
                ++frames;
            }
        }
        finally { playback.Dispose(); }
        if (profile != null && state.Stats.Step == profile.Target)
            profile.Save(options, renderer.Backend, playback.Tree?.Accelerator);
    }

    GpuWalk? SelectDevice(bool useGpu)
    {
        if (!useGpu) return null;
        try { return renderer.Compute; }
        catch (InvalidOperationException e) when (profile == null)
        {
            GpuUnavailable(e.Message);
            return null;
        }
    }

    void GpuUnavailable(string reason)
    {
        Console.Error.WriteLine($"GPU gravity unavailable. Using CPU. {reason}");
        Notify("GPU unavailable. Using CPU gravity.");
    }

    void Notify(string text)
    {
        message = text;
        messageUntil = clock.Elapsed.TotalSeconds + 2;
        panel.Invalidate();
    }

    void ToggleFullscreen()
    {
        dragging = 0;
        if (!fullscreen)
        {
            restorePanel = panel.Visible;
            panel.Show(false);
            SDL_RaiseWindow(window);
        }
        if (!SDL_SetWindowFullscreen(window, !fullscreen))
        {
            panel.Show(true);
            Notify("Fullscreen unavailable");
            return;
        }
        fullscreen = !fullscreen;
        if (!fullscreen) panel.Show(restorePanel);
    }

    void Handle(SDL_Event e)
    {
        var type = (SDL_EventType)e.type;
        if (type == SDL_EVENT_QUIT) { running = false; return; }
        bool inConfig = panel.Owns(e);
        if (type == SDL_EVENT_KEY_DOWN)
        {
            if (fullscreen && e.key.key == Key.SDLK_ESCAPE) { ToggleFullscreen(); return; }
            if (inConfig && panel.KeyDown(e.key)) return;
            if (!e.key.repeat) Keyboard(e.key);
            return;
        }
        if (inConfig) { panel.Handle(e); return; }
        int w, h;
        SDL_GetWindowSize(window, &w, &h);
        if (w <= 0 || h <= 0) return;
        float aspect = w / (float)h;
        void Move(CameraAction input) => camera.Apply(input, aspect, state.Bodies);
        switch (type)
        {
            case SDL_EVENT_WINDOW_CLOSE_REQUESTED: running = false; break;
            case SDL_EVENT_WINDOW_FOCUS_LOST: dragging = 0; break;
            case SDL_EVENT_MOUSE_BUTTON_DOWN:
                dragging = e.button.button;
                if (dragging == 1 && e.button.clicks == 2) Move(new(0, "focus", e.button.x/w, e.button.y/h));
                break;
            case SDL_EVENT_MOUSE_BUTTON_UP:
                if (e.button.button == dragging) dragging = 0;
                break;
            case SDL_EVENT_MOUSE_MOTION when dragging is 1 or 2 or 3:
                var m = e.motion;
                Move(new(0, dragging == 1 ? "orbit" : "pan",
                    (m.x-m.xrel)/w, (m.y-m.yrel)/h, m.xrel/w, m.yrel/h));
                break;
            case SDL_EVENT_MOUSE_WHEEL:
                var wheel = e.wheel;
                float sign = wheel.direction == SDL_MouseWheelDirection.SDL_MOUSEWHEEL_FLIPPED ? -1 : 1;
                Move(new(0, "dolly", wheel.mouse_x/w, wheel.mouse_y/h, Amount: sign * wheel.y));
                break;
        }
    }

    void Keyboard(SDL_KeyboardEvent key)
    {
        panel.Invalidate();
        switch (key.key)
        {
            case Key.SDLK_ESCAPE:
                if (panel.Visible) panel.Show(false);
                break;
            case Key.SDLK_SPACE: Change(Control.Pause); break;
            case Key.SDLK_PERIOD: Change(Control.Step); break;
            case Key.SDLK_LEFTBRACKET: Change(Control.Speed, Math.Max(0.125f, playback.Speed/2)); break;
            case Key.SDLK_RIGHTBRACKET: Change(Control.Speed, Math.Min(16, playback.Speed*2)); break;
            case Key.SDLK_F: ToggleFullscreen(); break;
            case Key.SDLK_KP_7:
            case Key.SDLK_HOME: Change(Control.Fit); break;
            case Key.SDLK_SLASH when (key.mod & SDL_Keymod.SDL_KMOD_SHIFT) != 0:
            case Key.SDLK_QUESTION:
            case Key.SDLK_F1: panel.ToggleHelp(); break;
            case Key.SDLK_H: panel.Show(!panel.Visible); break;
            case Key.SDLK_P:
                savePanel = (key.mod & SDL_Keymod.SDL_KMOD_SHIFT) != 0;
                Change(Control.Capture);
                break;
            case Key.SDLK_C: Change(Control.Color, (color + 1) % 3); break;
            case Key.SDLK_MINUS:
            case Key.SDLK_EQUALS:
                Change(Control.Exposure, Math.Clamp(exposure * (key.key == Key.SDLK_MINUS ? 0.8f : 1.25f), 0.01f, 64));
                break;
            case Key.SDLK_1: Change(Control.Preset, 0); break;
            case Key.SDLK_2: Change(Control.Preset, 1); break;
            case Key.SDLK_3: Change(Control.Preset, 2); break;
            case Key.SDLK_R:
                if ((key.mod & SDL_Keymod.SDL_KMOD_SHIFT) != 0) Change(Control.NewSeed);
                else Restart(model);
                break;
        }
    }

    void Change(Control control, double value = 0)
    {
        panel.Invalidate();
        if (profile != null)
        {
            Notify("Profiling at 1×. Settings are locked.");
            return;
        }
        switch (control)
        {
            case Control.Compute:
                if (playback.Tree is { } tree) tree.Accelerator = SelectDevice(value == 1);
                break;
            case Control.Pause: playback.Paused = !playback.Paused; break;
            case Control.Step: playback.SingleStep(); break;
            case Control.Speed: playback.Speed = (float)value; break;
            case Control.Dt:
                model = model with { Dt = value };
                playback.StepSize = value;
                break;
            case Control.Fit:
                int w, h;
                SDL_GetWindowSize(window, &w, &h);
                camera.Apply(new(0, "home"), Math.Max(1, w)/(float)Math.Max(1, h), state.Bodies);
                break;
            case Control.Fullscreen: ToggleFullscreen(); break;
            case Control.Capture: save = true; break;
            case Control.Color: color = (int)value; break;
            case Control.Exposure: exposure = (float)value; break;
            case Control.Size: particleSize = (float)value; break;
            case Control.Preset:
                string preset = value switch { 0 => "warm", 1 => "cold", _ => "rotating" };
                Restart(model with { Preset = preset, Dt = options.StepOverride ?? Options.DefaultStep(preset),
                    Theta = options.ThetaOverride ?? Options.DefaultTheta(preset) });
                break;
            case Control.Count:
                if (model.N != (int)value) Restart(model with { N = (int)value });
                break;
            case Control.NewSeed: Restart(model with { Seed = Random.Shared.Next() }); break;
        }
    }

    void Restart(Model settings)
    {
        bool paused = playback.Paused;
        float speed = playback.Speed;
        playback.Dispose();
        var gpu = playback.Tree?.Accelerator;
        model = settings;
        camera = new();
        state = new(model.N);
        previous = new(model.N);
        playback = new(model, state, paused, options.Output, gpu, profile, speed);
        since = clock.Elapsed.TotalSeconds;
        rate = frames = lastStep = 0;
        Notify("Restarted");
    }
}
