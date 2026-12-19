using System.Diagnostics;
using Photino.NET;

namespace FileScope.Mac;

/// <summary>
/// macOS shell: a native WebKit window (Photino) showing the interface that UiServer serves on 127.0.0.1,
/// the same pages the Windows app shows in WebView2. FFmpeg and ffprobe (with libvmaf) sit in the app's
/// Contents/Resources folder.
/// </summary>
static class Program
{
    static PhotinoWindow? _win;

    [STAThread]
    static void Main(string[] args)
    {
        // "SI FileScope.app/Contents/MacOS/SIFileScope" -> look in "Contents/Resources" first
        var res = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "Resources"));
        if (File.Exists(Path.Combine(res, "ffprobe"))) Ffmpeg.BundledDir = res;

        using var server = new UiServer
        {
            HostName = "mac",
            PickFile = PickAsync,
            RevealFolder = dir => Open(dir),
            OpenFile = path => Open(path),
        };

        _win = new PhotinoWindow()
            .SetTitle("SI FileScope")
            .SetUseOsDefaultSize(false)
            .SetSize(1440, 920)
            .SetMinSize(980, 640)
            .Center()
            .SetResizable(true)
            .SetContextMenuEnabled(false)
            .SetDevToolsEnabled(Environment.GetEnvironmentVariable("FILESCOPE_DEVTOOLS") == "1")
            .Load(new Uri(server.Url));
        var icon = Path.Combine(res, "SIFileScope.icns");
        if (File.Exists(icon)) _win.SetIconFile(icon);
        _win.WaitForClose();
    }

    static async Task<string?> PickAsync(string kind)
    {
        if (_win == null) return null;
        string title = kind == "reference" ? "Pick the original / master" : "Pick the video to check";
        var exts = new[] { "mp4", "mov", "mkv", "mxf", "ts", "m2ts", "mts", "m4v", "avi", "webm", "y4m", "mpg", "mpeg", "m2v", "wmv", "flv", "gxf", "dv", "264", "h264", "265", "hevc", "ivf", "vob", "lxf" };
        try
        {
            var r = await _win.ShowOpenFileAsync(title, null, false, new[] { ("Video files", exts), ("All files", new[] { "*" }) });
            return r is { Length: > 0 } ? r[0] : null;
        }
        catch { return null; }
    }

    static void Open(string path)
    {
        try
        {
            var psi = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
            psi.ArgumentList.Add(path);
            Process.Start(psi);
        }
        catch { }
    }
}
