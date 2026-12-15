using System.Runtime.InteropServices;
using System.Diagnostics;
using System.Text;
using static SDL.SDL3;

// Build-time tool only. Run at the repository root. See SDL_shadercross.h for the ABI.
unsafe class Program
{
    const string Lib = "SDL3_shadercross";
    struct Source { public byte* Text, Entry, Include, Defines; public int Stage; public uint Properties; }
    struct Binary { public byte* Data; public nuint Size; public byte* Entry; public int Stage; public uint Properties; }

    [DllImport(Lib)] static extern byte SDL_ShaderCross_Init();
    [DllImport(Lib)] static extern void SDL_ShaderCross_Quit();
    [DllImport(Lib)] static extern byte* SDL_ShaderCross_CompileSPIRVFromHLSL(Source* info, nuint* size);
    [DllImport(Lib)] static extern byte* SDL_ShaderCross_CompileDXILFromHLSL(Source* info, nuint* size);
    [DllImport(Lib)] static extern byte* SDL_ShaderCross_TranspileMSLFromSPIRV(Binary* info);

    static void Check(bool ok)
    {
        if (!ok) throw new InvalidOperationException(SDL_GetError());
    }

    // ShaderCross targets Vulkan 1.0, which cannot express subgroup votes. Compile
    // the optional Direct3D wave variant directly with the Windows SDK compiler.
    static void CompileWaveShader(string path, string output)
    {
        var dxc = Environment.GetEnvironmentVariable("DXC_PATH");
        if (string.IsNullOrEmpty(dxc))
        {
            string kits = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                "Windows Kits", "10", "bin");
            if (Directory.Exists(kits))
                dxc = Directory.EnumerateDirectories(kits).OrderDescending()
                    .Select(dir => Path.Combine(dir, "x64", "dxc.exe")).FirstOrDefault(File.Exists);
        }
        var args = new ProcessStartInfo(dxc ?? "dxc.exe")
        {
            UseShellExecute = false,
            ArgumentList = { "-T", "cs_6_0", "-E", "main", "-O3", "-D", "WAVE_WALK=1", path, "-Fo", output }
        };
        using var compiler = Process.Start(args) ?? throw new InvalidOperationException("Set DXC_PATH to dxc.exe");
        compiler.WaitForExit();
        if (compiler.ExitCode != 0) throw new InvalidOperationException("Wave shader compilation failed");
    }

    static void Main()
    {
        const string dir = "src/Shaders";
        Check(SDL_ShaderCross_Init() != 0);
        Directory.CreateDirectory(Path.Combine(dir, "Compiled"));
        foreach (string path in Directory.GetFiles(dir, "*.hlsl"))
        {
            string name = Path.GetFileNameWithoutExtension(path);
            string sourceText = File.ReadAllText(path);
            if (name == "web.comp")
            {
                Compile("web.gather.comp", "#define gather main\n" + sourceText);
                Compile("local128.sampleDensity.comp", "#define LOCAL 1\n#define sampleDensity main\n" + sourceText);
                Compile("web.galaxy.comp", "#define OFFLINE 1\n#define GALAXY 1\n#define shade main\n" + sourceText);
                Compile("web.adaptive.comp", "#define ADAPTIVE 1\n#define shade main\n" + sourceText);
                foreach (string kernel in new[] { "deposit", "forwardFFT", "inverseFFT", "gradient", "advance" })
                {
                    Compile($"local32.{kernel}.comp", $"#define LOCAL 1\n#define REDUCED 32\n#define REDUCED_LOG 5\n#define {kernel} main\n" + sourceText);
                    if (kernel is "deposit" or "advance")
                        Compile($"local128.{kernel}.comp", $"#define LOCAL 1\n#define {kernel} main\n" + sourceText);
                }
                Compile("web.offline.comp", "#define OFFLINE 1\n#define shade main\n" + sourceText);
                Compile("web.projectOffline.comp", "#define OFFLINE 1\n#define project main\n" + sourceText);
                Compile("web256.projectOffline.comp", "#define FINE_MESH 1\n#define OFFLINE 1\n#define project main\n" + sourceText);
                foreach (string kernel in new[] { "clearGrid", "deposit", "sampleDensity", "forwardFFT", "inverseFFT", "gradient", "advance", "project", "shade" })
                {
                    Compile($"web.{kernel}.comp", $"#define {kernel} main\n" + sourceText);
                    if (kernel is not ("clearGrid" or "shade"))
                        Compile($"web256.{kernel}.comp", $"#define FINE_MESH 1\n#define {kernel} main\n" + sourceText);
                }
            }
            else Compile(name, sourceText);
        }
        SDL_ShaderCross_Quit();

        static void Compile(string name, string hlsl)
        {
            Console.WriteLine(name);
            string output = Path.Combine(dir, "Compiled", name);
            fixed (byte* entry = "main"u8, text = Encoding.UTF8.GetBytes(hlsl + '\0'))
            {
                int stage = Path.GetExtension(name) switch
                {
                    ".vert" => 0, ".frag" => 1, ".comp" => 2,
                    _ => throw new ArgumentException($"Unknown shader stage in {name}")
                };
                var source = new Source { Text = text, Entry = entry, Stage = stage,
                    Properties = 0, Include = null, Defines = null };
                nuint size;
                byte* spv = SDL_ShaderCross_CompileSPIRVFromHLSL(&source, &size);
                Check(spv != null);
                File.WriteAllBytes(output + ".spv", new ReadOnlySpan<byte>(spv, (int)size));
                var binary = new Binary { Data = spv, Size = size, Stage = source.Stage, Entry = entry, Properties = 0 };
                byte* metal = SDL_ShaderCross_TranspileMSLFromSPIRV(&binary);
                Check(metal != null);
                string msl = Marshal.PtrToStringUTF8((nint)metal)!.TrimEnd();
                File.WriteAllLines(output + ".msl", msl.Split('\n').Select(line => line.TrimEnd()));
                SDL_free((nint)metal);
                SDL_free((nint)spv);
                byte* dxil = SDL_ShaderCross_CompileDXILFromHLSL(&source, &size);
                Check(dxil != null);
                File.WriteAllBytes(output + ".dxil", new ReadOnlySpan<byte>(dxil, (int)size));
                SDL_free((nint)dxil);
                if (name == "walk.comp") CompileWaveShader(Path.Combine(dir, name + ".hlsl"), output + ".wave.dxil");
            }
        }
    }
}
