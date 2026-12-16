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
    Snapshot state = new(0);
    Snapshot previous = new(0);
    Playback? playback;
    WebMesh? web;
    WebSettings webSettings = options.Web ?? new(WebSettings.DefaultCount, options.Model.Seed);
    GalaxySettings galaxySettings = options.Web?.Galaxy ?? GalaxySettings.Defaults([]);
    readonly WebPlayback webClock = new() { Paused = options.Paused, PauseAtOne = options.PauseAtOne };
    readonly WebProfile? webProfile = options.Web != null && options.ProfileSteps > 0 ? new() : null;
    bool useGpu = options.UseGpu, cloudPaused = options.Paused;
    double warmTheta = options.ThetaOverride ?? Options.DefaultTheta("warm", options.Fast);
    float cloudSpeed = 1, depth = options.Depth;
    int action;
    float Speed => web != null ? webClock.Speed : playback!.Speed;
    bool Paused => web != null ? webClock.Paused : playback!.Paused;
    long CurrentStep => web?.Step ?? state.Stats.Step;
    bool Profiling => options.ProfileSteps != 0;
    readonly LiveProfile? profile = options.ProfileSteps == 0 || options.Web != null ? null : new(options.ProfileSteps);
    ConfigWindow panel = null!;
    Camera camera = new();
    int color = options.Color;
    float cloudExposure = options.Web == null ? options.Exposure : 1;
    float webExposure = options.Web != null ? options.Exposure : Camera.DefaultWebExposure;
    float exposure => web != null ? webExposure : cloudExposure;
    float particleSize = options.ParticleSize;
    bool running = true, save, savePanel, fullscreen, restorePanel;
    byte dragging;
    string message = "";
    double messageUntil;
    long lastStep;
    int frames, fps, rate;
    double since;

    public void Run()
    {
        using var config = new ConfigWindow(window, options.Hud, Change);
        panel = config;
        try
        {
            if (options.Fullscreen) ToggleFullscreen();
            if (options.Web != null) StartWeb(webSettings);
            else StartCloud(model);
            if (web != null)
            {
                // Show the initial state and warm the swapchain before timing evolution.
                RefreshPanel(clock.Elapsed.TotalSeconds);
                renderer.DrawWeb(web, 0, camera, depth, exposure);
                renderer.WaitIdle();
                ResetRates();
                webProfile?.Start();
            }
            while (running)
            {
                SDL_Event e;
                while (SDL_PollEvent(&e)) Handle(e);
                if (!running) break;

                if (playback != null)
                {
                    playback.Read(ref state, ref previous);
                    if (playback.Tree is { FallbackReason: { } reason } tree)
                    {
                        tree.FallbackReason = null;
                        GpuUnavailable(reason);
                    }
                }
                double now = clock.Elapsed.TotalSeconds;
                if (now - since >= 0.75)
                {
                    fps = (int)Math.Round(frames/(now - since));
                    rate = Math.Max(0, (int)Math.Round((CurrentStep - lastStep)/(now - since)));
                    since = now;
                    lastStep = CurrentStep;
                    frames = 0;
                }
                RefreshPanel(now);
                if (save)
                {
                    string name = $"{(web == null ? "cloud" : web.Settings.Galaxy == null ? "web" : "galaxy")}-{DateTime.Now:yyyyMMdd-HHmmss-fff}";
                    if (web != null) Program.SaveWeb(renderer, options.Output, name, web, camera, depth, exposure);
                    else Program.Save(renderer, options.Output, name, model, state, camera, color, exposure, particleSize);
                    if (savePanel && panel.Visible)
                        panel.SaveImage(Path.Combine(options.Output, name + "-controls.png"));
                    save = savePanel = false;
                    Notify("PNG and JSON saved");
                }
                else if (web != null) DrawWeb(web, now);
                else
                {
                    var size = renderer.Draw(state, camera, color, exposure, particleSize, previous: Paused ? null : previous);
                    if (profile != null)
                    {
                        if (size.Width > 0) profile.Frame(size);
                        if (state.Stats.Step == profile.Target) running = false;
                    }
                }
                ++frames;
            }
        }
        finally
        {
            playback?.Dispose();
            web?.Dispose();
        }
        if (profile != null && state.Stats.Step == profile.Target)
        {
            profile.Save(options, renderer.Backend, playback?.Tree?.Accelerator);
            if (panel.Visible) panel.SaveImage(Path.Combine(options.Output, "controls.png"));
        }
    }

    void RefreshPanel(double now) =>
        panel.Refresh(new(model, state.Stats, Paused, fullscreen, playback?.Tree?.Accelerator != null, Speed, color,
            particleSize, exposure, fps, rate, now < messageUntil ? message : "",
            web?.Settings, web?.Step ?? 0, camera.Slice, depth, webClock.Target, webClock.PauseAtOne, camera.View, camera.Radius,
            camera.Shell, renderer.Appearance), now);

    void DrawWeb(WebMesh mesh, double now)
    {
        long end = webClock.StopAt(mesh.Step, mesh.Settings.Resolution, options.ProfileSteps);
        int steps = webClock.Next(mesh.Step, now, end);
        // After halo selection, show each small gravity tick instead of
        // blocking the UI for all six substeps of an expansion step.
        if (mesh.Settings.Galaxy != null && steps > 0 && webClock.Target == null)
        {
            mesh.AdvanceGalaxy(Math.Min(end, mesh.ExactStep + steps * mesh.Tick), default);
            steps = 0;
        }
        while (action < options.Actions.Length && options.Actions[action].Step <= mesh.Step + steps)
            camera.Apply(options.Actions[action++], options.Width / (float)options.Height, []);
        var size = renderer.DrawWeb(mesh, steps, camera, depth, exposure);
        if (size.Width == 0) { webClock.ResetTime(); return; }
        webProfile?.Frame(mesh.Step);
        if (mesh.Step != end) return;
        if (!webClock.Paused || webClock.Target != null)
        {
            webClock.Play(true);
            panel.Invalidate();
        }
        if (webProfile != null)
        {
            webProfile.Save(options, renderer, size);
            RefreshPanel(clock.Elapsed.TotalSeconds);
            if (panel.Visible) panel.SaveImage(Path.Combine(options.Output, "controls.png"));
            running = false;
        }
    }

    GpuWalk? SelectDevice(bool useGpu)
    {
        if (!useGpu) return null;
        try { return renderer.Compute; }
        catch (InvalidOperationException e) when (!Profiling)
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
            case Key.SDLK_LEFTBRACKET: Change(Control.Speed, Math.Max(0.125f, Speed/2)); break;
            case Key.SDLK_RIGHTBRACKET: Change(Control.Speed, Math.Min(16, Speed*2)); break;
            case Key.SDLK_F: ToggleFullscreen(); break;
            case Key.SDLK_KP_7:
            case Key.SDLK_HOME: Change(Control.Fit); break;
            case Key.SDLK_SLASH when (key.mod & SDL_Keymod.SDL_KMOD_SHIFT) != 0:
            case Key.SDLK_QUESTION:
            case Key.SDLK_F1: panel.ToggleHelp(); break;
            case Key.SDLK_H: panel.Show(!panel.Visible); break;
            case Key.SDLK_E: Change(Control.Export); break;
            case Key.SDLK_P:
                savePanel = (key.mod & SDL_Keymod.SDL_KMOD_SHIFT) != 0;
                Change(Control.Capture);
                break;
            case Key.SDLK_C when web == null: Change(Control.Color, (color + 1) % 3); break;
            case Key.SDLK_C: Change(Control.Palette, ((int)renderer.Appearance.Palette + 1) % Enum.GetValues<WebPalette>().Length); break;
            case Key.SDLK_MINUS:
            case Key.SDLK_EQUALS:
                Change(Control.Exposure, Math.Clamp(exposure * (key.key == Key.SDLK_MINUS ? 0.8f : 1.25f), 0.01f, 64));
                break;
            case Key.SDLK_1: Change(Control.Preset, 0); break;
            case Key.SDLK_2: Change(Control.Preset, 1); break;
            case Key.SDLK_3: Change(Control.Preset, 2); break;
            case Key.SDLK_4: Change(Control.Mode, 1); break;
            case Key.SDLK_5: Change(Control.Mode, 2); break;
            case Key.SDLK_R:
                Change((key.mod & SDL_Keymod.SDL_KMOD_SHIFT) != 0 ? Control.NewSeed : Control.Restart);
                break;
        }
    }

    void Change(Control control, double value = 0)
    {
        panel.Invalidate();
        if (Profiling)
        {
            Notify("Profiling at 1×. Settings are locked.");
            return;
        }
        switch (control)
        {
            case Control.Mode:
                if (value == 0 && web != null) StartCloud(model);
                else if (value != 0 && (web == null || (value == 2) != (web.Settings.Galaxy != null)))
                    StartWeb(webSettings with { Galaxy = value == 2 ? galaxySettings : null });
                return;
            case Control.Preset:
                string preset = value switch { 0 => "warm", 1 => "cold", _ => "rotating" };
                StartCloud(model with { Preset = preset, Dt = options.StepOverride ?? Options.DefaultStep(preset),
                    Theta = preset == "cold" ? options.ThetaOverride ?? Options.DefaultTheta(preset) : warmTheta });
                return;
            case Control.Fit:
                int w, h;
                SDL_GetWindowSize(window, &w, &h);
                camera.Apply(new(0, "home"), Math.Max(1, w)/(float)Math.Max(1, h), state.Bodies);
                return;
            case Control.Fullscreen: ToggleFullscreen(); return;
            case Control.Capture: save = true; return;
            case Control.Export: ExportRender(); return;
            case Control.Exposure:
                if (web != null) webExposure = (float)value;
                else cloudExposure = (float)value;
                return;
        }
        if (web != null) ChangeWeb(web, control, value);
        else ChangeCloud(playback!, control, value);
    }

    void ExportRender()
    {
        int w, h;
        SDL_GetWindowSizeInPixels(window, &w, &h);
        string name = $"render-{DateTime.Now:yyyyMMdd-HHmmss-fff}";
        try
        {
            var job = new RenderConfig
            {
                Simulation = SceneConfig.From(model, web?.Settings, playback?.Tree?.Accelerator != null),
                Timeline = TimelineConfig.ForExport(CurrentStep, web?.ExactStep),
                Render = ImageConfig.From(w, h, exposure, false, camera, depth, color, particleSize, renderer.Appearance),
                Camera = CameraConfig.From(camera),
                Output = new(Path.GetFullPath(Path.Combine(options.Output, name)))
            };
            Directory.CreateDirectory(options.Output);
            File.WriteAllText(Path.Combine(options.Output, name + ".json"), job.Serialize());
            Notify($"Saved {name}.json");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine(e.Message);
            Notify("Cannot write render config. Check the output path.");
        }
    }

    void ChangeCloud(Playback cloud, Control control, double value)
    {
        switch (control)
        {
            case Control.Compute:
                if (cloud.Tree is { } tree) tree.Accelerator = SelectDevice(value == 1);
                break;
            case Control.Pause: cloud.Paused = !cloud.Paused; break;
            case Control.Step: cloud.SingleStep(); break;
            case Control.Speed: cloud.Speed = (float)value; break;
            case Control.Dt:
                model = model with { Dt = value };
                cloud.StepSize = value;
                break;
            case Control.Quality:
            case Control.Theta:
                if (cloud.Tree is not { } gravity) break;
                double theta = control == Control.Theta ? value : value switch { 0 => 0.3, 1 => 0.5, _ => 0.8 };
                gravity.Theta = theta;
                model = model with { Theta = theta };
                if (model.Preset != "cold") warmTheta = theta;
                break;
            case Control.Color: color = (int)value; break;
            case Control.Size: particleSize = (float)value; break;
            case Control.Count:
                if (model.N != (int)value) StartCloud(model with { N = (int)value });
                break;
            case Control.Restart: StartCloud(model); break;
            case Control.NewSeed: StartCloud(model with { Seed = Random.Shared.Next() }); break;
        }
    }

    void ChangeWeb(WebMesh mesh, Control control, double value)
    {
        if (control is Control.Palette or Control.Sharpness or Control.Glow or Control.Highlights or Control.TemporalSmoothing or Control.ResetStyle)
        {
            var look = mesh.Appearance;
            renderer.Appearance = mesh.Appearance = control switch
            {
                Control.Palette => look with { Palette = (WebPalette)(int)value },
                Control.Sharpness => look with { Sharpness = (float)value },
                Control.Glow => look with { Glow = (float)value },
                Control.Highlights => look with { Highlights = (float)value },
                Control.TemporalSmoothing => look with { TemporalSmoothing = (float)value },
                _ => WebAppearance.Movie
            };
            if (control == Control.Palette) Notify($"{mesh.Appearance.Palette} palette");
            return;
        }
        if (webSettings.Galaxy is { } g)
        {
            if (control is Control.SeekDisk or Control.SeekCooling)
            {
                int resolution = webSettings.Resolution;
                int target = control == Control.SeekCooling
                    ? g.CoolAt(resolution) + (resolution * g.CoolingRamp + 511) / 512
                    : g.Birth(resolution) + resolution * 20 / 512;
                if (mesh.ExactStep > target) { Rewind(mesh); ResetRates(); }
                webClock.Seek(target);
                return;
            }
            if (control == Control.Refine && (value == 1) != g.Refine)
            {
                StartWeb(webSettings with { Galaxy = g with { Refine = value == 1 } });
                return;
            }
            if (control == Control.RotationSource && (value == 0) != g.RotateHalo)
            {
                StartWeb(webSettings with { Galaxy = g with { RotationSource = value == 0 ? "halo" : "tracers" } });
                return;
            }
            var next = control switch
            {
                Control.Halo => g with { Halo = 1 + (int)value },
                Control.Track => g with { Follow = value == 1 },
                Control.Birth => g with { BirthStep = (int)value,
                    CoolingStep = g.CoolingStep is int start ? Math.Max(start, (int)value) : null },
                Control.LocalDamping => g with { LocalDamping = (float)value },
                Control.CoolingStep => g with { CoolingStep = (int)value },
                Control.CoolingRamp => g with { CoolingRamp = (int)value },
                Control.LimitDensity => g with { LimitDensity = value == 1 },
                Control.FineLight => g with { FineLight = (float)value },
                Control.DiskRadius => g with { DiskRadius = (float)value },
                Control.DiskThickness => g with { Thickness = (float)value },
                Control.DiskTilt => g with { Tilt = (float)value },
                Control.DiskAzimuth => g with { Azimuth = (float)value },
                Control.Spin => g with { Spin = (float)value },
                Control.SpinSteps => g with { SpinSteps = (int)value },
                Control.WebLight => g with { WebLight = (float)value },
                Control.DiskLight => g with { DiskLight = (float)value },
                _ => g
            };
            if (next != g)
            {
                if (mesh.ChangeGalaxy(next, percent => panel.GlassProgress(percent)))
                {
                    panel.GlassProgress(null);
                    webClock.Play(true);
                    ResetRates();
                    Notify("Rewound · Use Jump to preview");
                }
                galaxySettings = next;
                webSettings = mesh.Settings;
                return;
            }
        }
        switch (control)
        {
            case Control.Pause:
                webClock.Play(!webClock.Paused);
                break;
            case Control.Step:
                webClock.Seek(mesh.Step + 1);
                break;
            case Control.Progress:
                if (value < mesh.ExactStep) { Rewind(mesh); ResetRates(); }
                webClock.Seek((long)value);
                break;
            case Control.Layout:
                if (value != 0 && !WebSettings.LatticeCounts.Contains(webSettings.Count))
                {
                    Notify("Choose 8M or fewer particles for a lattice.");
                    return;
                }
                if (webSettings.Glass != (value == 0)) StartWeb(webSettings with { Glass = value == 0 });
                break;
            case Control.Resolution:
                int resolution = WebSettings.Resolutions[(int)value];
                if (webSettings.Resolution != resolution) StartWeb(webSettings with { Resolution = resolution });
                break;
            case Control.Mesh:
                int size = WebSettings.Meshes[(int)value];
                if (webSettings.Mesh != size) StartWeb(webSettings with { Mesh = size });
                break;
            case Control.Field:
                int field = WebSettings.Fields[(int)value];
                if (webSettings.Field != field) StartWeb(webSettings with { Field = field });
                break;
            case Control.SliceMode: camera.SetView((WebView)value); break;
            case Control.Radius: camera.Radius = (float)value; break;
            case Control.ShellRadius: camera.Shell = camera.Shell with { Radius = (float)value }; break;
            case Control.ShellThickness: camera.Shell = camera.Shell with { Thickness = (float)value }; break;
            case Control.FilamentEmphasis: camera.Shell = camera.Shell with { Emphasis = (float)value }; break;
            case Control.AtOne:
                webClock.PauseAtOne = value == 0;
                break;
            case Control.Speed: webClock.Speed = Math.Min((float)value, 4); break;
            case Control.Slice: camera.SetSlice((float)value); break;
            case Control.Depth: depth = (float)value; break;
            case Control.Count:
                if (webSettings.Count != (int)value) StartWeb(webSettings with { Count = (int)value });
                break;
            case Control.Contrast:
                if (webSettings.Contrast != value) StartWeb(webSettings with { Contrast = value });
                break;
            case Control.NewSeed: StartWeb(webSettings with { Seed = Random.Shared.Next() }); break;
            case Control.Restart:
                webClock.Play(webClock.Paused && mesh.Step != webSettings.Resolution);
                Rewind(mesh);
                ResetRates();
                break;
        }
    }

    void StopCloud()
    {
        if (playback == null) return;
        playback.Dispose();
        useGpu = playback.Tree?.Accelerator != null;
        cloudPaused = playback.Paused;
        cloudSpeed = playback.Speed;
        playback = null;
    }

    void StartCloud(Model settings)
    {
        if (web != null)
        {
            if (web.Step == webSettings.Resolution) webClock.Play(false);
            web.Dispose();
            web = null;
            renderer.SetWebPacing(false);
            panel.ModeChanged();
        }
        StopCloud();
        model = settings;
        camera = new();
        state = new(model.N);
        previous = new(model.N);
        playback = new(model, state, cloudPaused, options.Output, SelectDevice(useGpu), profile, cloudSpeed);
        ResetRates();
    }

    void Rewind(WebMesh mesh)
    {
        try { mesh.Rewind(percent => panel.GlassProgress(percent)); }
        finally { panel.GlassProgress(null); }
    }

    void StartWeb(WebSettings settings)
    {
        bool switchMode = (web?.Settings.Galaxy != null) != (settings.Galaxy != null);
        bool wasWeb = web != null;
        bool wasAtOne = web?.Step == webSettings.Resolution;
        // Never hold two large particle sets while switching a preset.
        if (web?.Settings.StreamGlass == true && settings.StreamGlass)
        {
            web.Dispose();
            web = null;
            renderer.WaitIdle();
        }
        WebMesh next;
        try { next = renderer.CreateWeb(settings, percent => panel.GlassProgress(percent)); }
        catch (InvalidOperationException e) when (playback != null || wasWeb)
        {
            Console.Error.WriteLine(e);
            if (web != null || playback != null)
            {
                Notify("Unable to start GPU particle mesh.");
                return;
            }
            settings = settings with { Count = WebSettings.DefaultCount };
            next = renderer.CreateWeb(settings, percent => panel.GlassProgress(percent));
            Notify("GPU allocation failed. Restarted with 8M particles.");
        }
        finally { panel.GlassProgress(null); }
        if (!wasWeb)
        {
            StopCloud();
            renderer.SetWebPacing(true);
            panel.ModeChanged();
            camera = options.WebCamera();
            state = previous = new(0);
        }
        if (switchMode)
        {
            panel.ModeChanged();
            camera = settings.Galaxy != null
                ? (options.Web?.Galaxy != null ? options.WebCamera() : Camera.Web(view: WebView.Shell))
                : (options.Web?.Galaxy == null ? options.WebCamera() : Camera.Web());
        }
        if (settings.Galaxy != null) galaxySettings = settings.Galaxy;
        else if (settings.Resolution != webSettings.Resolution)
        {
            // The resolution picker lives on the Web tab. Keep the chosen
            // birth epoch valid when switching back to Galaxy after a change.
            int? ScaleStep(int? step) => step is int n ?
                (int)Math.Ceiling((double)n * settings.Resolution / webSettings.Resolution) : null;
            galaxySettings = galaxySettings with { BirthStep = ScaleStep(galaxySettings.BirthStep),
                CoolingStep = ScaleStep(galaxySettings.CoolingStep) };
        }
        webClock.Play(webClock.Paused && !wasAtOne);
        web?.Dispose();
        web = next;
        webSettings = settings;
        ResetRates();
    }

    void ResetRates()
    {
        since = clock.Elapsed.TotalSeconds;
        lastStep = rate = frames = fps = 0;
        dragging = 0;
    }
}
