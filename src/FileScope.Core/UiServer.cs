using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace FileScope;

/// <summary>
/// Small HTTP server on 127.0.0.1 that serves the web interface and its JSON API. The Windows app shows it in
/// WebView2; on other systems the command-line tool opens it in the browser (sifilescope --ui).
/// Every API call and report download needs the random token handed to the page, so other web pages can't use it.
/// </summary>
public sealed class UiServer : IDisposable
{
    readonly TcpListener _listener;
    readonly CancellationTokenSource _cts = new();
    public int Port { get; }
    public string Token { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
    public string Url => $"http://127.0.0.1:{Port}/?t={Token}";
    public string ReportsDir { get; set; } = Analyzer.DefaultReportsDir;

    /// <summary>Native file dialog from the host app (kind = "file" or "reference"); null if the host has none.</summary>
    public Func<string, Task<string?>>? PickFile { get; set; }
    /// <summary>Shows a folder in the system file manager.</summary>
    public Action<string>? RevealFolder { get; set; }
    /// <summary>Opens a file in its default app (the PDF report); the system default when null.</summary>
    public Action<string>? OpenFile { get; set; }
    public string HostName { get; set; } = "cli";

    // the one running job
    readonly object _lock = new();
    CancellationTokenSource? _jobCts;
    Progress _progress = new();
    string? _error, _lastId, _jobFile;
    bool _running;
    readonly List<string> _log = new();
    DateTime _started;

    public UiServer(int port = 0)
    {
        _listener = new TcpListener(IPAddress.Loopback, port);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _ = Task.Run(AcceptLoop);
    }

    public void Dispose() { _cts.Cancel(); try { _listener.Stop(); } catch { } _jobCts?.Cancel(); }

    async Task AcceptLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient c;
            try { c = await _listener.AcceptTcpClientAsync(_cts.Token); } catch { break; }
            _ = Task.Run(() => Handle(c));
        }
    }

    sealed record Req(string Method, string Path, Dictionary<string, string> Query, Dictionary<string, string> Headers, byte[] Body);

    async Task Handle(TcpClient c)
    {
        using var _ = c;
        try
        {
            c.ReceiveTimeout = 15000;
            var ns = c.GetStream();
            var req = await ReadRequest(ns);
            if (req == null) return;
            try { await Route(req, ns); }
            catch (Exception e) { await SendJson(ns, 500, new { error = e.Message }); }
        }
        catch { }
    }

    static async Task<Req?> ReadRequest(NetworkStream ns)
    {
        var buf = new MemoryStream();
        var one = new byte[8192];
        int headerEnd = -1;
        while (headerEnd < 0)
        {
            int n = await ns.ReadAsync(one);
            if (n <= 0) return null;
            buf.Write(one, 0, n);
            var arr = buf.GetBuffer();
            for (int i = 3; i < buf.Length; i++)
                if (arr[i - 3] == '\r' && arr[i - 2] == '\n' && arr[i - 1] == '\r' && arr[i] == '\n') { headerEnd = i + 1; break; }
            if (buf.Length > 65536) return null;
        }
        var all = buf.ToArray();
        var head = Encoding.ASCII.GetString(all, 0, headerEnd);
        var lines = head.Split("\r\n");
        var first = lines[0].Split(' ');
        if (first.Length < 2) return null;
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in lines.Skip(1)) { int k = l.IndexOf(':'); if (k > 0) headers[l[..k].Trim()] = l[(k + 1)..].Trim(); }
        int len = headers.TryGetValue("Content-Length", out var cl) && int.TryParse(cl, out var cli) ? Math.Min(cli, 1 << 20) : 0;
        var body = new MemoryStream();
        body.Write(all, headerEnd, all.Length - headerEnd);
        while (body.Length < len) { int n = await ns.ReadAsync(one); if (n <= 0) break; body.Write(one, 0, n); }
        var target = first[1];
        var q = new Dictionary<string, string>();
        int qi = target.IndexOf('?');
        string path = qi >= 0 ? target[..qi] : target;
        if (qi >= 0)
            foreach (var kv in target[(qi + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                int e = kv.IndexOf('=');
                q[Uri.UnescapeDataString(e >= 0 ? kv[..e] : kv)] = e >= 0 ? Uri.UnescapeDataString(kv[(e + 1)..].Replace('+', ' ')) : "";
            }
        return new Req(first[0], Uri.UnescapeDataString(path), q, headers, body.ToArray());
    }

    bool Authorized(Req r) =>
        (r.Headers.TryGetValue("X-Token", out var h) && h == Token) || (r.Query.TryGetValue("t", out var t) && t == Token);

    async Task Route(Req r, NetworkStream ns)
    {
        var p = r.Path;
        if (p == "/" || p == "/index.html")
        {
            if (!Authorized(r)) { await Send(ns, 403, "text/plain", Encoding.UTF8.GetBytes("Open SI FileScope from the app.")); return; }
            var html = WebAssets.ReadText("index.html") ?? "missing index.html";
            await Send(ns, 200, "text/html; charset=utf-8", Encoding.UTF8.GetBytes(html.Replace("__TOKEN__", Token)));
            return;
        }
        if (p.StartsWith("/api/") || p.StartsWith("/r/"))
        {
            if (!Authorized(r)) { await SendJson(ns, 403, new { error = "forbidden" }); return; }
            if (p.StartsWith("/r/")) { await ServeReportFile(r, ns); return; }
            await Api(r, ns);
            return;
        }
        // static assets of the interface (css, js, fonts, icons)
        using var s = WebAssets.Open(p);
        if (s == null || p.EndsWith("report.html")) { await Send(ns, 404, "text/plain", Encoding.UTF8.GetBytes("not found")); return; }
        var ms = new MemoryStream(); await s.CopyToAsync(ms);
        await Send(ns, 200, Mime(p), ms.ToArray());
    }

    async Task Api(Req r, NetworkStream ns)
    {
        JsonNode? body = r.Body.Length > 0 ? JsonNode.Parse(r.Body) : null;
        switch (r.Path)
        {
            case "/api/info":
            {
                var (ver, vmaf, v1) = await Ffmpeg.CheckAsync();
                await SendJson(ns, 200, new { app = "SI FileScope", version = Analyzer.Version, ffmpeg = ver, vmaf, v1, host = HostName, nativePicker = PickFile != null, reportsDir = ReportsDir, home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) });
                return;
            }
            case "/api/ls":
                await SendJson(ns, 200, ListDir(r.Query.GetValueOrDefault("path")));
                return;
            case "/api/pick":
            {
                if (PickFile == null) { await SendJson(ns, 200, new { path = (string?)null, unsupported = true }); return; }
                var path = await PickFile(body?["kind"]?.GetValue<string>() ?? "file");
                await SendJson(ns, 200, new { path });
                return;
            }
            case "/api/probe":
            {
                var m = await Probe.RunAsync(body?["path"]?.GetValue<string>() ?? "", CancellationToken.None);
                await SendJson(ns, 200, new { info = m, video = m.Video != null ? Probe.Describe(m.Video) : null, audio = m.Audio.Select(Probe.Describe) });
                return;
            }
            case "/api/analyze":
            {
                var o = new AnalyzeOptions
                {
                    File = body?["file"]?.GetValue<string>() ?? "",
                    Reference = body?["reference"]?.GetValue<string>() is { Length: > 0 } rf ? rf : null,
                    Viewing = Enum.TryParse<Viewing>(body?["viewing"]?.GetValue<string>(), true, out var vw) ? vw : Viewing.Tv,
                    Loudness = Enum.TryParse<LoudnessTarget>(body?["loudness"]?.GetValue<string>(), true, out var lt) ? lt : LoudnessTarget.EbuR128,
                    Depth = Enum.TryParse<Depth>(body?["depth"]?.GetValue<string>(), true, out var dp) ? dp : Depth.Full,
                    Neg = body?["neg"]?.GetValue<bool>() ?? false,
                    Gpu = body?["gpu"]?.GetValue<bool>() ?? true,
                };
                if (!File.Exists(o.File)) { await SendJson(ns, 400, new { error = "Pick a video file to check." }); return; }
                if (o.Reference != null && !File.Exists(o.Reference)) { await SendJson(ns, 400, new { error = "The reference file can't be found." }); return; }
                lock (_lock)
                {
                    if (_running) { _ = SendJson(ns, 409, new { error = "An analysis is already running." }); return; }
                    _running = true; _error = null; _lastId = null; _log.Clear(); _progress = new Progress { Stage = "Starting" };
                    _jobCts = new CancellationTokenSource(); _started = DateTime.Now; _jobFile = Path.GetFileName(o.File);
                }
                _ = Task.Run(() => RunJob(o, _jobCts.Token));
                await SendJson(ns, 200, new { started = true });
                return;
            }
            case "/api/job":
            {
                object snap;
                lock (_lock)
                    snap = new { running = _running, file = _jobFile, progress = _progress, error = _error, id = _lastId, elapsed = _running ? (DateTime.Now - _started).TotalSeconds : 0, log = _log.TakeLast(6).ToArray() };
                await SendJson(ns, 200, snap);
                return;
            }
            case "/api/cancel":
                _jobCts?.Cancel();
                await SendJson(ns, 200, new { ok = true });
                return;
            case "/api/reports":
                await SendJson(ns, 200, ListReports());
                return;
            case "/api/reveal":
            {
                var id = body?["id"]?.GetValue<string>() ?? "";
                var dir = ReportDir(id);
                if (dir != null) (RevealFolder ?? DefaultReveal)(dir);
                await SendJson(ns, 200, new { ok = dir != null });
                return;
            }
            case "/api/pdf":
            {
                // opens report.pdf, building it first for reports made before PDFs existed
                var dir = ReportDir(body?["id"]?.GetValue<string>() ?? "");
                string? pdf = null;
                if (dir != null)
                {
                    pdf = Path.Combine(dir, "report.pdf");
                    if (!File.Exists(pdf) && File.Exists(Path.Combine(dir, "report.json")))
                    {
                        var rep = System.Text.Json.JsonSerializer.Deserialize<Report>(await File.ReadAllTextAsync(Path.Combine(dir, "report.json")), ReportWriter.Json);
                        if (rep != null) PdfReport.Write(rep, dir);
                    }
                    if (File.Exists(pdf)) (OpenFile ?? DefaultOpen)(pdf); else pdf = null;
                }
                await SendJson(ns, 200, new { ok = pdf != null, path = pdf });
                return;
            }
            case "/api/delete":
            {
                var dir = ReportDir(body?["id"]?.GetValue<string>() ?? "");
                if (dir != null) Directory.Delete(dir, true);
                await SendJson(ns, 200, new { ok = dir != null });
                return;
            }
        }
        await SendJson(ns, 404, new { error = "unknown call" });
    }

    async Task RunJob(AnalyzeOptions o, CancellationToken ct)
    {
        try
        {
            var a = new Analyzer();
            a.OnProgress += p => { lock (_lock) _progress = p; };
            a.OnLog += l => { lock (_lock) { _log.Add(l); if (_log.Count > 200) _log.RemoveAt(0); } };
            o.OutDir = Path.Combine(ReportsDir, Path.GetFileNameWithoutExtension(o.File).Replace(' ', '_') + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
            var (_, dir) = await a.RunAsync(o, ct);
            lock (_lock) _lastId = Path.GetFileName(dir);
        }
        catch (OperationCanceledException) { lock (_lock) _error = "Stopped."; }
        catch (Exception e) { lock (_lock) _error = e.Message; }
        finally
        {
            lock (_lock) _running = false;
            if (o.OutDir != null && Directory.Exists(o.OutDir) && !File.Exists(Path.Combine(o.OutDir, "report.json")))
                try { Directory.Delete(o.OutDir, true); } catch { }
        }
    }

    string? ReportDir(string id)
    {
        if (string.IsNullOrEmpty(id) || id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || id.Contains("..")) return null;
        var d = Path.Combine(ReportsDir, id);
        return Directory.Exists(d) ? d : null;
    }

    object ListReports()
    {
        var list = new List<object>();
        if (!Directory.Exists(ReportsDir)) return list;
        foreach (var d in Directory.GetDirectories(ReportsDir).OrderByDescending(Directory.GetCreationTimeUtc))
        {
            var j = Path.Combine(d, "report.json");
            if (!File.Exists(j)) continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(j));
                var root = doc.RootElement;
                list.Add(new
                {
                    id = Path.GetFileName(d),
                    name = root.GetProperty("file").GetProperty("name").GetString(),
                    reference = root.TryGetProperty("reference", out var rf) && rf.ValueKind == JsonValueKind.Object ? rf.GetProperty("name").GetString() : null,
                    created = root.GetProperty("created").GetDateTime(),
                    verdict = root.GetProperty("verdict").GetString(),
                    level = root.GetProperty("verdictLevel").GetString(),
                    headline = root.GetProperty("headline").GetString(),
                });
            }
            catch { }
            if (list.Count >= 200) break;
        }
        return list;
    }

    async Task ServeReportFile(Req r, NetworkStream ns)
    {
        var parts = r.Path.Split('/', StringSplitOptions.RemoveEmptyEntries); // r, id, file
        if (parts.Length != 3) { await Send(ns, 404, "text/plain", Array.Empty<byte>()); return; }
        var dir = ReportDir(parts[1]);
        var name = parts[2];
        if (dir == null || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains("..")) { await Send(ns, 404, "text/plain", Array.Empty<byte>()); return; }
        var f = Path.Combine(dir, name);
        if (!File.Exists(f)) { await Send(ns, 404, "text/plain", Array.Empty<byte>()); return; }
        var extra = r.Query.ContainsKey("download") ? $"Content-Disposition: attachment; filename=\"{parts[1]}-{name}\"\r\n" : null;
        await Send(ns, 200, Mime(name), await File.ReadAllBytesAsync(f), extra);
    }

    static readonly string[] VideoExt = { ".mp4", ".mov", ".mkv", ".mxf", ".ts", ".m2ts", ".mts", ".m4v", ".avi", ".webm", ".y4m", ".mpg", ".mpeg", ".m2v", ".wmv", ".flv", ".3gp", ".gxf", ".dv", ".264", ".h264", ".265", ".hevc", ".ivf", ".vob", ".lxf" };

    static object ListDir(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            // roots: home, common folders, drives
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var roots = new List<object> { new { name = "Home", path = home } };
            foreach (var sf in new[] { Environment.SpecialFolder.MyVideos, Environment.SpecialFolder.Desktop, Environment.SpecialFolder.MyDocuments })
            {
                var d = Environment.GetFolderPath(sf);
                if (!string.IsNullOrEmpty(d) && Directory.Exists(d)) roots.Add(new { name = Path.GetFileName(d), path = d });
            }
            var dl = Path.Combine(home, "Downloads");
            if (Directory.Exists(dl)) roots.Add(new { name = "Downloads", path = dl });
            foreach (var dr in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType != DriveType.Ram))
                roots.Add(new { name = dr.Name, path = dr.RootDirectory.FullName });
            return new { path = "", parent = (string?)null, dirs = roots, files = Array.Empty<object>() };
        }
        var di = new DirectoryInfo(path);
        var dirs = new List<object>(); var files = new List<object>();
        try
        {
            foreach (var d in di.EnumerateDirectories().Where(d => (d.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0 && !d.Name.StartsWith('.')).OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
                dirs.Add(new { name = d.Name, path = d.FullName });
            foreach (var f in di.EnumerateFiles().Where(f => VideoExt.Contains(f.Extension.ToLowerInvariant())).OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
                files.Add(new { name = f.Name, path = f.FullName, size = f.Length, modified = f.LastWriteTime });
        }
        catch (Exception e) { return new { path = di.FullName, parent = di.Parent?.FullName ?? "", dirs, files, error = e.Message }; }
        return new { path = di.FullName, parent = di.Parent?.FullName ?? "", dirs, files };
    }

    static void DefaultOpen(string file)
    {
        try
        {
            if (OperatingSystem.IsWindows()) Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
            else if (OperatingSystem.IsMacOS()) Process.Start("open", new[] { file });
            else Process.Start("xdg-open", new[] { file });
        }
        catch { }
    }

    static void DefaultReveal(string dir)
    {
        try
        {
            if (OperatingSystem.IsWindows()) Process.Start("explorer.exe", $"\"{dir}\"");
            else if (OperatingSystem.IsMacOS()) Process.Start("open", new[] { dir });
            else Process.Start("xdg-open", new[] { dir });
        }
        catch { }
    }

    static string Mime(string p) => Path.GetExtension(p).ToLowerInvariant() switch
    {
        ".html" => "text/html; charset=utf-8",
        ".js" => "text/javascript; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".json" => "application/json; charset=utf-8",
        ".csv" => "text/csv; charset=utf-8",
        ".svg" => "image/svg+xml",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".woff2" => "font/woff2",
        ".ico" => "image/x-icon",
        _ => "application/octet-stream",
    };

    static Task SendJson(NetworkStream ns, int code, object o) =>
        Send(ns, code, "application/json; charset=utf-8", JsonSerializer.SerializeToUtf8Bytes(o, ReportWriter.Json));

    static async Task Send(NetworkStream ns, int code, string type, byte[] body, string? extraHeaders = null)
    {
        var reason = code switch { 200 => "OK", 400 => "Bad Request", 403 => "Forbidden", 404 => "Not Found", 409 => "Conflict", _ => "Error" };
        var head = $"HTTP/1.1 {code} {reason}\r\nContent-Type: {type}\r\nContent-Length: {body.Length}\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\n{extraHeaders}Connection: close\r\n\r\n";
        await ns.WriteAsync(Encoding.ASCII.GetBytes(head));
        await ns.WriteAsync(body);
    }
}
