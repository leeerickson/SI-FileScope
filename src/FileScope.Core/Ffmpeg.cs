using System.Diagnostics;
using System.Text;

namespace FileScope;

/// <summary>Finds the bundled FFmpeg/ffprobe and runs them.</summary>
public static class Ffmpeg
{
    static string? _ffmpeg, _ffprobe;

    /// <summary>Folder searched first: set by the Windows app after it unpacks its embedded copy.</summary>
    public static string? BundledDir { get; set; }

    public static string FfmpegPath => _ffmpeg ??= Find("ffmpeg");
    public static string FfprobePath => _ffprobe ??= Find("ffprobe");

    static string Find(string name)
    {
        string exe = OperatingSystem.IsWindows() ? name + ".exe" : name;
        var env = Environment.GetEnvironmentVariable(name == "ffmpeg" ? "FILESCOPE_FFMPEG" : "FILESCOPE_FFPROBE");
        if (!string.IsNullOrEmpty(env) && File.Exists(env)) return env;
        var dirs = new List<string>();
        if (BundledDir != null) dirs.Add(BundledDir);
        dirs.Add(AppContext.BaseDirectory);
        dirs.Add(Path.Combine(AppContext.BaseDirectory, "ffmpeg"));
        dirs.Add(Path.Combine(AppContext.BaseDirectory, "..", "Resources")); // macOS .app bundle
        foreach (var d in dirs)
        {
            var p = Path.Combine(d, exe);
            if (File.Exists(p)) return Path.GetFullPath(p);
        }
        foreach (var d in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            if (string.IsNullOrWhiteSpace(d)) continue;
            var p = Path.Combine(d, exe);
            if (File.Exists(p)) return p;
        }
        return exe; // let the OS report it missing
    }

    /// <summary>Runs a tool; stderr lines go to onStderr, stdout lines to onStdout. Returns the exit code.</summary>
    public static async Task<int> RunAsync(string exe, IEnumerable<string> args, string? workDir,
        Action<string>? onStdout, Action<string>? onStderr, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        if (workDir != null) psi.WorkingDirectory = workDir;
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = new Process { StartInfo = psi };
        try { p.Start(); }
        catch (System.ComponentModel.Win32Exception e)
        {
            throw new InvalidOperationException($"Could not start {Path.GetFileName(exe)}: {e.Message}. Put ffmpeg and ffprobe next to the app or on PATH.");
        }
        using var reg = ct.Register(() => { try { p.Kill(true); } catch { } });
        var tOut = Task.Run(async () =>
        {
            string? l;
            while ((l = await p.StandardOutput.ReadLineAsync()) != null) onStdout?.Invoke(l);
        });
        var tErr = Task.Run(async () =>
        {
            string? l;
            while ((l = await p.StandardError.ReadLineAsync()) != null) onStderr?.Invoke(l);
        });
        await Task.WhenAll(tOut, tErr);
        await p.WaitForExitAsync();
        ct.ThrowIfCancellationRequested();
        return p.ExitCode;
    }

    /// <summary>Runs a tool and returns stdout as one string; throws with the stderr tail on failure.</summary>
    public static async Task<string> CaptureAsync(string exe, IEnumerable<string> args, CancellationToken ct)
    {
        var sbOut = new StringBuilder();
        var tail = new Queue<string>();
        int code = await RunAsync(exe, args, null, l => sbOut.AppendLine(l),
            l => { tail.Enqueue(l); if (tail.Count > 20) tail.Dequeue(); }, ct);
        if (code != 0) throw new InvalidOperationException($"{Path.GetFileName(exe)} failed: {string.Join(" / ", tail)}");
        return sbOut.ToString();
    }

    /// <summary>Version line and whether libvmaf is compiled in.</summary>
    public static async Task<(string version, bool hasVmaf, bool hasV1)> CheckAsync(CancellationToken ct = default)
    {
        try
        {
            var v = await CaptureAsync(FfmpegPath, new[] { "-hide_banner", "-version" }, ct);
            var first = v.Split('\n')[0].Trim();
            bool vmaf = v.Contains("--enable-libvmaf");
            bool v1 = false;
            if (vmaf)
            {
                // the v1 models are built into libvmaf 3.2.1+: try one frame
                var code = await RunAsync(FfmpegPath, new[] { "-hide_banner", "-v", "error",
                    "-f", "lavfi", "-i", "color=s=320x240:d=0.2", "-f", "lavfi", "-i", "color=s=320x240:d=0.2",
                    "-lavfi", "[0:v][1:v]libvmaf=model=version=vmaf_v1.0.16_3d0h", "-f", "null", "-" },
                    null, null, null, ct);
                v1 = code == 0;
            }
            return (first, vmaf, v1);
        }
        catch (Exception e) { return ("FFmpeg not found: " + e.Message, false, false); }
    }
}
