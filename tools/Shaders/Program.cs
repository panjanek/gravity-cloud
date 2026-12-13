using System.Runtime.InteropServices;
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

    static void Main()
    {
        const string dir = "src/Shaders";
        Check(SDL_ShaderCross_Init() != 0);
        Directory.CreateDirectory(Path.Combine(dir, "Compiled"));
        foreach (string path in Directory.GetFiles(dir, "*.hlsl"))
        {
            string name = Path.GetFileNameWithoutExtension(path);
            Console.WriteLine(name);
            string output = Path.Combine(dir, "Compiled", name);
            fixed (byte* entry = "main"u8, text = Encoding.UTF8.GetBytes(File.ReadAllText(path) + '\0'))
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
                File.WriteAllText(output + ".msl", Marshal.PtrToStringUTF8((nint)metal));
                SDL_free((nint)metal);
                SDL_free((nint)spv);
                byte* dxil = SDL_ShaderCross_CompileDXILFromHLSL(&source, &size);
                Check(dxil != null);
                File.WriteAllBytes(output + ".dxil", new ReadOnlySpan<byte>(dxil, (int)size));
                SDL_free((nint)dxil);
            }
        }
        SDL_ShaderCross_Quit();
    }
}
