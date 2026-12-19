using System.IO.Compression;
using System.Security.Cryptography;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace FileScope.App;

/// <summary>The window: WebView2 showing the interface that UiServer serves on 127.0.0.1.</summary>
public sealed class MainForm : Form
{
    readonly WebView2 _web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.FromArgb(0x23, 0x21, 0x3d) };
    UiServer? _server;
    static readonly string DataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SI FileScope");

    public MainForm()
    {
        Text = "SI FileScope";
        BackColor = Color.FromArgb(0x23, 0x21, 0x3d);
        MinimumSize = new Size(980, 640);
        var wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1600, 1000);
        Size = new Size(Math.Min(1500, wa.Width - 80), Math.Min(980, wa.Height - 80));
        StartPosition = FormStartPosition.CenterScreen;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        Controls.Add(_web);
        Load += async (_, _) => await StartAsync();
        FormClosed += (_, _) => _server?.Dispose();
    }

    async Task StartAsync()
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(DataDir, "WebView2"));
            await _web.EnsureCoreWebView2Async(env);
        }
        catch (WebView2RuntimeNotFoundException)
        {
            MessageBox.Show(this, "SI FileScope needs the Microsoft Edge WebView2 Runtime (part of Windows 10/11 updates).\n\nGet it from https://developer.microsoft.com/microsoft-edge/webview2/",
                "WebView2 Runtime missing", MessageBoxButtons.OK, MessageBoxIcon.Error);
            Close();
            return;
        }
        var core = _web.CoreWebView2;
        core.Settings.AreDevToolsEnabled = false;
        core.Settings.IsStatusBarEnabled = false;
        core.NavigateToString("<html><body style='background:#23213d;color:#a9a5c4;font:15px Segoe UI;display:grid;place-items:center;height:95vh'>Starting SI FileScope…</body></html>");

        // unpack the bundled FFmpeg (with libvmaf) once per version
        await Task.Run(UnpackFfmpeg);

        _server = new UiServer
        {
            HostName = "windows",
            PickFile = kind => PickAsync(kind),
            RevealFolder = dir => { try { System.Diagnostics.Process.Start("explorer.exe", $"\"{dir}\""); } catch { } },
        };
        // links that leave the app (help pages) open in the browser
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(e.Uri) { UseShellExecute = true }); } catch { }
        };
        core.Navigate(_server.Url);
    }

    static void UnpackFfmpeg()
    {
        using var s = typeof(MainForm).Assembly.GetManifestResourceStream("ffmpeg-bundle.zip");
        if (s == null) return; // not bundled: FFmpeg next to the exe or on PATH is used
        var ms = new MemoryStream(); s.CopyTo(ms);
        var hash = Convert.ToHexString(SHA256.HashData(ms.ToArray()))[..12];
        var dir = Path.Combine(DataDir, "ffmpeg-" + hash);
        if (!File.Exists(Path.Combine(dir, "ffprobe.exe")))
        {
            var tmp = dir + ".part";
            if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
            ms.Position = 0;
            ZipFile.ExtractToDirectory(ms, tmp);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.Move(tmp, dir);
            // older unpacked versions
            foreach (var old in Directory.GetDirectories(DataDir, "ffmpeg-*"))
                if (!string.Equals(old, dir, StringComparison.OrdinalIgnoreCase)) try { Directory.Delete(old, true); } catch { }
        }
        Ffmpeg.BundledDir = dir;
    }

    Task<string?> PickAsync(string kind)
    {
        var tcs = new TaskCompletionSource<string?>();
        BeginInvoke(() =>
        {
            using var dlg = new OpenFileDialog
            {
                Title = kind == "reference" ? "Pick the original / master" : "Pick the video to check",
                Filter = "Video files|*.mp4;*.mov;*.mkv;*.mxf;*.ts;*.m2ts;*.mts;*.m4v;*.avi;*.webm;*.y4m;*.mpg;*.mpeg;*.m2v;*.wmv;*.flv;*.gxf;*.dv;*.264;*.h264;*.265;*.hevc;*.ivf;*.vob;*.lxf|All files|*.*",
                RestoreDirectory = false,
            };
            tcs.SetResult(dlg.ShowDialog(this) == DialogResult.OK ? dlg.FileName : null);
        });
        return tcs.Task;
    }
}
