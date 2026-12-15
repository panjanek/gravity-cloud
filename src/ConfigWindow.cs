using SDL;
using SkiaSharp;
using static SDL.SDL3;
using static SDL.SDL_EventType;
using Key = SDL.SDL_Keycode;

namespace GravityCloud;

enum Control
{
    None, Help, Pause, Step, Fit, Fullscreen, Capture, Export, NewSeed, Preset, Count, CountOption,
    Speed, Dt, Color, Size, Exposure, Compute, Mode, Quality, Theta,
    Restart, Contrast, Progress, Slice, Depth, Layout, Resolution, AtOne, Mesh, SliceMode, Field, Radius,
    ShellRadius, ShellThickness, FilamentEmphasis, GalaxyTab, Halo, Refine, Track, SeekDisk, Birth,
    DiskRadius, DiskThickness, DiskTilt, DiskAzimuth, Spin, SpinSteps, WebLight, DiskLight, RotationSource,
    LocalDamping, LimitDensity, CoolingStep, CoolingRamp, FineLight, SeekCooling,
    Appearance, Palette, Sharpness, Glow, Highlights, TemporalSmoothing, ResetStyle
}

record PanelState(Model Model, Diagnostics Stats, bool Paused, bool Fullscreen, bool UseGpu, float Speed,
    int Color, float Size, float Exposure, int Fps, int StepsPerSecond, string Message,
    WebSettings? Web, long WebStep, float Slice, float Depth, long? Seeking, bool PauseAtOne, WebView View, float Radius,
    ShellSettings Shell, WebAppearance Appearance);

unsafe sealed partial class ConfigWindow : IDisposable
{
    const int Width = 396, Height = 792;
    readonly SDL_Window* window;
    readonly SDL_Cursor* pointer;
    readonly Action<Control, double> change;
    readonly record struct Target(Control Id, SKRect Box, int Value = 0)
    {
        public bool IsSlider => Id is Control.Speed or Control.Dt or Control.Size or Control.Exposure
            or Control.Theta or Control.Contrast or Control.Progress or Control.Slice or Control.Depth or Control.Radius
            or Control.ShellRadius or Control.ShellThickness or Control.FilamentEmphasis
            or Control.Sharpness or Control.Glow or Control.Highlights or Control.TemporalSmoothing
            or Control.FineLight or Control.LocalDamping or Control.CoolingStep or Control.CoolingRamp
            or Control.Birth or Control.DiskRadius or Control.DiskThickness or Control.DiskTilt
            or Control.DiskAzimuth or Control.Spin or Control.SpinSteps or Control.WebLight or Control.DiskLight;
        public bool OnRelease => Id is Control.Contrast or Control.Progress or Control.Birth or Control.DiskRadius
            or Control.LocalDamping or Control.CoolingStep or Control.CoolingRamp
            or Control.DiskThickness or Control.DiskTilt or Control.DiskAzimuth or Control.Spin or Control.SpinSteps;
    }

    readonly List<Target> targets = [];
    Target hover, pressed, focus;
    double? preview;
    bool help, menu, appearance, dirty = true;
    int selected;
    int galaxyTab;
    int[] counts = [];
    double lastUpdate = -1;
    SKBitmap? bitmap;

    public bool Visible { get; private set; }
    public bool Owns(SDL_Event e) => SDL_GetWindowFromEvent(&e) == window;

    public ConfigWindow(SDL_Window* main, bool visible, Action<Control, double> change)
    {
        this.change = change;
        var display = SDL_GetDisplayForWindow(main);
        SDL_Rect bounds;
        Renderer.Check(SDL_GetDisplayUsableBounds(display, &bounds));
        float ui = SDL_GetWindowDisplayScale(main) / SDL_GetWindowPixelDensity(main);
        float scale = Math.Min(Math.Max(1, ui), Math.Min((bounds.h-64f)/Height, (bounds.w-24f)/Width));
        int width = (int)(Width * scale), height = (int)(Height * scale);
        window = SDL_CreateWindow("Gravity Cloud Controls", width, height,
            SDL_WindowFlags.SDL_WINDOW_HIDDEN | SDL_WindowFlags.SDL_WINDOW_HIGH_PIXEL_DENSITY);
        Renderer.Check(window != null);
        pointer = SDL_CreateSystemCursor(SDL_SystemCursor.SDL_SYSTEM_CURSOR_POINTER);
        // An independent top-level window can be selected in the OS window switcher.
        SDL_SetWindowOpacity(window, 0.94f);
        int x, y, w, h;
        SDL_GetWindowPosition(main, &x, &y);
        SDL_GetWindowSize(main, &w, &h);
        int gap = 18, right = bounds.x + bounds.w - 12 - width;
        if (visible && w + width + gap + 24 <= bounds.w)
        {
            x = bounds.x + (bounds.w - w - width - gap)/2;
            SDL_SetWindowPosition(main, x, y);
        }
        SDL_SetWindowPosition(window, Math.Min(right, x + w + gap),
            Math.Clamp(y, bounds.y + 40, bounds.y + bounds.h - height - 12));
        Show(visible);
    }

    public void Show(bool value)
    {
        Visible = value;
        dirty = true;
        menu = help = false;
        focus = pressed = hover = default;
        if (value) { SDL_ShowWindow(window); SDL_RaiseWindow(window); }
        else { SDL_HideWindow(window); SDL_SetCursor(SDL_GetDefaultCursor()); }
    }

    public void ToggleHelp()
    {
        if (!Visible) Show(true);
        menu = false;
        help = !help;
        pressed = focus = hover = default;
        dirty = true;
        SDL_RaiseWindow(window);
    }

    public void Invalidate() => dirty = true;

    public void GlassProgress(int? percent)
    {
        SDL_SetWindowTitle(window, percent == null ? "Gravity Cloud Controls" : $"Preparing glass · {percent}%");
        // A large glass can take a minute or more. Pump native window messages
        // between GPU submissions and leave input queued for the viewer.
        SDL_PumpEvents();
    }

    public void ModeChanged()
    {
        targets.Clear();
        appearance = false;
        menu = false;
        preview = null;
        pressed = hover = focus = default;
        dirty = true;
    }

    public void Refresh(PanelState state, double now)
    {
        if (!Visible || (!dirty && now - lastUpdate < 0.2)) return;
        var surface = SDL_GetWindowSurface(window);
        if (surface == null || surface->w <= 0 || surface->h <= 0) return;
        if (bitmap == null || bitmap.Width != surface->w || bitmap.Height != surface->h)
        {
            bitmap?.Dispose();
            bitmap = new SKBitmap(surface->w, surface->h, SKColorType.Bgra8888, SKAlphaType.Opaque);
        }
        using (var c = new SKCanvas(bitmap))
        {
            c.Scale(bitmap.Width / (float)Width, bitmap.Height / (float)Height);
            targets.Clear();
            Draw(c, state);
        }
        Renderer.Check(SDL_LockSurface(surface));
        try
        {
            Renderer.Check(SDL_ConvertPixels(bitmap.Width, bitmap.Height, SDL_PIXELFORMAT_BGRA32,
                bitmap.GetPixels(), bitmap.RowBytes, surface->format, surface->pixels, surface->pitch));
        }
        finally { SDL_UnlockSurface(surface); }
        Renderer.Check(SDL_UpdateWindowSurface(window));
        dirty = false;
        lastUpdate = now;
    }

    public void SaveImage(string path)
    {
        if (bitmap == null) return;
        using var encoded = bitmap.Encode(SKEncodedImageFormat.Png, 100) ?? throw new IOException("Unable to encode controls");
        using var file = File.Create(path);
        encoded.SaveTo(file);
    }

    Target Hit(float x, float y) => targets.FindLast(t => t.Box.Contains(x, y));
    public void Handle(SDL_Event e)
    {
        var type = (SDL_EventType)e.type;
        switch (type)
        {
            case SDL_EVENT_WINDOW_CLOSE_REQUESTED: Show(false); return;
            case SDL_EVENT_WINDOW_FOCUS_LOST: pressed = focus = default; menu = false; dirty = true; return;
            case SDL_EVENT_WINDOW_EXPOSED:
            case SDL_EVENT_WINDOW_PIXEL_SIZE_CHANGED: dirty = true; return;
            case SDL_EVENT_WINDOW_MOUSE_LEAVE:
                hover = default;
                SDL_SetCursor(SDL_GetDefaultCursor());
                dirty = true;
                return;
        }
        if (type is not (SDL_EVENT_MOUSE_MOTION or SDL_EVENT_MOUSE_BUTTON_DOWN or SDL_EVENT_MOUSE_BUTTON_UP)) return;
        if (type != SDL_EVENT_MOUSE_MOTION && e.button.button != 1) return;
        int w, h;
        SDL_GetWindowSize(window, &w, &h);
        float x = (type == SDL_EVENT_MOUSE_MOTION ? e.motion.x : e.button.x) * Width / w;
        float y = (type == SDL_EVENT_MOUSE_MOTION ? e.motion.y : e.button.y) * Height / h;
        Target hit = Hit(x, y);
        if (hit != hover)
        {
            hover = hit;
            SDL_SetCursor(hover.Id == Control.None || pointer == null ? SDL_GetDefaultCursor() : pointer);
            dirty = true;
        }
        if (type == SDL_EVENT_MOUSE_BUTTON_DOWN)
        {
            dirty = true;
            focus = default;
            if (menu && hit.Id != Control.CountOption)
            {
                menu = false;
                pressed = default;
                return;
            }
            pressed = hit;
        }
        if (pressed.IsSlider)
        {
            float t = Math.Clamp((x - pressed.Box.Left) / pressed.Box.Width, 0, 1);
            double value = sliders[pressed.Id].FromPosition(t);
            if (pressed.Id == Control.Progress && value > 0 && Math.Abs(value - referenceStep) < timelineEnd * 0.012)
                value = referenceStep;
            if (pressed.OnRelease && type != SDL_EVENT_MOUSE_BUTTON_UP) preview = value;
            else
            {
                preview = null;
                change(pressed.Id, value);
            }
            dirty = true;
        }
        if (type == SDL_EVENT_MOUSE_BUTTON_UP)
        {
            if (pressed == hit && !hit.IsSlider) Activate(hit);
            pressed = default;
            dirty = true;
        }
    }

    void Activate(Target hit)
    {
        dirty = true;
        switch (hit.Id)
        {
            case Control.GalaxyTab: galaxyTab = hit.Value; focus = default; break;
            case Control.Appearance: appearance = !appearance; focus = default; break;
            case Control.Help: ToggleHelp(); break;
            case Control.Count: menu = !menu; break;
            case Control.CountOption: menu = false; focus = default; change(Control.Count, hit.Value); break;
            case Control.None: break;
            default: change(hit.Id, hit.Value); break;
        }
    }

    // Global shortcuts work in either window. Only local navigation is consumed here.
    public bool KeyDown(SDL_KeyboardEvent e)
    {
        dirty = true;
        if (menu)
        {
            switch (e.key)
            {
                case Key.SDLK_UP: selected = Math.Max(0, selected-1); break;
                case Key.SDLK_DOWN: selected = Math.Min(counts.Length-1, selected+1); break;
                case Key.SDLK_RETURN: Activate(new(Control.CountOption, default, counts[selected])); break;
                case Key.SDLK_ESCAPE: menu = false; break;
                default: menu = false; return false;
            }
            return true;
        }
        if (e.key == Key.SDLK_ESCAPE && help) { ToggleHelp(); return true; }
        if (e.key == Key.SDLK_TAB && targets.Count > 0)
        {
            int dir = (e.mod & SDL_Keymod.SDL_KMOD_SHIFT) != 0 ? -1 : 1;
            int index = targets.IndexOf(focus);
            focus = targets[index == -1 ? (dir > 0 ? 0 : targets.Count-1)
                : (index + dir + targets.Count) % targets.Count];
            return true;
        }
        if (focus.Id == Control.None) return false;
        if (e.key == Key.SDLK_RETURN && !focus.IsSlider) { Activate(focus); return true; }
        if (focus.IsSlider && e.key is Key.SDLK_LEFT or Key.SDLK_RIGHT)
        {
            var slider = sliders[focus.Id];
            change(focus.Id, slider.FromPosition(slider.Position + (e.key == Key.SDLK_LEFT ? -1 : 1) / (float)slider.Ticks));
            return true;
        }
        return false;
    }

    public void Dispose()
    {
        bitmap?.Dispose();
        SDL_SetCursor(SDL_GetDefaultCursor());
        if (pointer != null) SDL_DestroyCursor(pointer);
        SDL_DestroyWindow(window);
    }
}
