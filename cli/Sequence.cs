using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace GravityCloud.Cli;

// Preview files are genuine frames with the same indices and fingerprint as
// the full sequence. Only a verified file can be skipped during a replay.
sealed class Sequence : IDisposable
{
    sealed record Manifest(string Fingerprint, string Backend, int FrameCount, int Fps,
        Dictionary<int, string> Sha256, string Status = "rendering");

    readonly string folder;
    readonly string manifestPath;
    readonly Manifest manifest;
    readonly StreamWriter log;
    readonly bool resume;
    public int Completed => manifest.Sha256.Count;

    static string Hash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    public Sequence(RenderRequest request, Timeline timeline, string backend)
    {
        var config = request.Config;
        folder = config.Output.Directory!;
        resume = config.Output.Resume;
        manifestPath = Path.Combine(folder, "manifest.json");
        string configPath = Path.Combine(folder, "config.json");
        string logPath = Path.Combine(folder, "render.log");
        // Pre-relaxation sorting changes the halo tracker's sample order.
        // Never mix an older large-glass render with a replay of the new one.
        string version = request.Options.Web?.StreamGlass == true ? "sorted-runs-v1\n" : "";
        string fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            version + (config with { Output = new(), Backend = backend }).Serialize())));
        manifest = new(fingerprint, backend, timeline.Count, config.Timeline.Fps, []);
        Directory.CreateDirectory(folder);
        bool hasManifest = File.Exists(manifestPath);
        if (resume && hasManifest)
        {
            var saved = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(manifestPath), RenderConfig.Json);
            if (saved == null || saved.Fingerprint != fingerprint || saved.FrameCount != timeline.Count ||
                saved.Sha256.Keys.Any(i => i < 0 || i >= timeline.Count))
                throw new IOException("Resume settings or GPU backend differ. Use another output folder.");
            manifest = saved;
        }
        else if (!request.Overwrite && (hasManifest || File.Exists(configPath) || File.Exists(logPath)))
            throw new IOException("Output folder already contains a job. Choose --resume, --overwrite or a new folder.");

        foreach (var file in Directory.EnumerateFiles(folder, "frame-*.png"))
        {
            if (!int.TryParse(Path.GetFileNameWithoutExtension(file).AsSpan(6), out int n) || n < 0 ||
                Path.GetFileName(file) != Name(n)) continue;
            if (n >= timeline.Count || (request.Overwrite && request.Preview != null && !request.Preview.Contains(n)))
                throw new IOException("Existing frames outside this selection would mix sequences. Choose a new folder.");
            if (!request.Overwrite && !(resume && hasManifest))
                throw new IOException("Output frames already exist. Choose a new folder or --overwrite.");
        }

        // Hold the log open to exclude a second writer in the same folder.
        log = new StreamWriter(new FileStream(logPath, resume ? FileMode.Append : FileMode.Create,
            FileAccess.Write, FileShare.Read)) { AutoFlush = true };
        try
        {
            Save("rendering");
            Atomic(configPath, path => File.WriteAllText(path, config.Serialize()));
        }
        catch { log.Dispose(); throw; }
    }

    static string Name(int index) => $"frame-{index:D6}.png";

    static void Atomic(string destination, Action<string> write)
    {
        string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            write(temporary);
            File.Move(temporary, destination, true);
        }
        finally { File.Delete(temporary); }
    }

    public void Report(string message)
    {
        Console.WriteLine(message);
        log.WriteLine($"[{DateTimeOffset.Now:O}] {message}");
    }

    public bool Verified(int index)
    {
        if (!resume || !manifest.Sha256.TryGetValue(index, out var checksum)) return false;
        string path = Path.Combine(folder, Name(index));
        if (File.Exists(path) && Hash(path) == checksum) return true;
        manifest.Sha256.Remove(index);
        return false;
    }

    public void Write(int index, Action<string> draw)
    {
        string file = Path.Combine(folder, Name(index));
        Atomic(file, draw);
        manifest.Sha256[index] = Hash(file);
        // Keep the manifest small enough to rewrite periodically. An unplanned
        // power loss can cost at most the last batch, never a partial PNG.
        if (Completed == 1 || Completed % 16 == 0) Save("rendering");
    }

    public void Save(string status)
    {
        Atomic(manifestPath, path => File.WriteAllText(path,
            JsonSerializer.Serialize(manifest with { Status = status }, RenderConfig.Json)));
    }

    public void Dispose() => log.Dispose();
}
