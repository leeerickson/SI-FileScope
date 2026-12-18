using System.Diagnostics;
using FileScope;

// sifilescope: SI FileScope from the command line (batch checks, CI, Mac and Linux), or --ui for the web interface.
var argv = args.ToList();
if (argv.Count == 0 || argv.Contains("-h") || argv.Contains("--help"))
{
    Console.WriteLine($"""
    SI FileScope {Analyzer.Version}: whole-file video quality report

    sifilescope FILE [--ref ORIGINAL] [options]     analyze a file
    sifilescope --ui [--port N] [--no-browser]      start the web interface
    sifilescope --pdf REPORT_FOLDER                 rebuild report.pdf from a report folder's report.json

    Every analysis writes report.html, report.pdf (white-paper layout), report.json and frames.csv.

    --ref FILE         the original/master: adds VMAF, PSNR, SSIM, MS-SSIM and banding (CAMBI)
    --viewing MODE     tv (default; 4K uses the 1.5H model), tv-far (4K TV at 3H), phone, v0 (legacy VMAF v0)
    --neg              also score VMAF v0.6.1 NEG (ignores sharpening gains)
    --offset N         frame offset instead of automatic alignment (positive: skip N reference frames)
    --loudness T       r128 (default, -23 LUFS), a85 (-24 LKFS), stream14, stream16, none
    --fast             sample blocking/blur on ~5 frames a second instead of every frame
    --out DIR          report folder (default: Documents/SI FileScope/Reports/NAME-TIME)
    --threads N        libvmaf threads (default: all cores)
    --no-gpu           decode on the CPU only (by default the GPU decodes when it can)
    --json             print the report JSON to stdout when done
    """);
    return 0;
}

if (Opt("--pdf") is string pdfDir)
{
    var jsonPath = Path.Combine(pdfDir, "report.json");
    if (!File.Exists(jsonPath)) { Console.Error.WriteLine($"No report.json in {pdfDir}"); return 2; }
    var rep = System.Text.Json.JsonSerializer.Deserialize<Report>(File.ReadAllText(jsonPath), ReportWriter.Json)!;
    Console.WriteLine(PdfReport.Write(rep, pdfDir));
    return 0;
}

if (argv.Contains("--ui"))
{
    int port = Opt("--port") is string ps && int.TryParse(ps, out var pp) ? pp : 0;
    using var srv = new UiServer(port);
    Console.WriteLine($"SI FileScope {Analyzer.Version} interface: {srv.Url}");
    Console.WriteLine($"Reports: {srv.ReportsDir}");
    if (!argv.Contains("--no-browser"))
    {
        try
        {
            if (OperatingSystem.IsMacOS()) Process.Start("open", new[] { srv.Url });
            else if (OperatingSystem.IsWindows()) Process.Start(new ProcessStartInfo(srv.Url) { UseShellExecute = true });
            else Process.Start("xdg-open", new[] { srv.Url });
        }
        catch { }
    }
    Console.WriteLine("Press Ctrl+C to quit.");
    var quit = new TaskCompletionSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; quit.TrySetResult(); };
    await quit.Task;
    return 0;
}

var file = argv.FirstOrDefault(a => !a.StartsWith("--") && !IsValueOfOption(a));
if (file == null) { Console.Error.WriteLine("No file given. sifilescope --help"); return 2; }
var o = new AnalyzeOptions
{
    File = file,
    Reference = Opt("--ref"),
    Neg = argv.Contains("--neg"),
    Gpu = !argv.Contains("--no-gpu"),
    Depth = argv.Contains("--fast") ? Depth.Fast : Depth.Full,
    OutDir = Opt("--out"),
    Viewing = Opt("--viewing") switch { "phone" => Viewing.Phone, "tv-far" => Viewing.TvFar, "v0" => Viewing.LegacyV0, _ => Viewing.Tv },
    Loudness = Opt("--loudness") switch { "a85" => LoudnessTarget.AtscA85, "stream14" => LoudnessTarget.Streaming14, "stream16" => LoudnessTarget.Streaming16, "none" => LoudnessTarget.None, _ => LoudnessTarget.EbuR128 },
};
if (Opt("--offset") is string os && int.TryParse(os, out var off)) o.Offset = off;
if (Opt("--threads") is string ts && int.TryParse(ts, out var th)) o.Threads = th;

var an = new Analyzer();
string lastStage = "";
bool tty = !Console.IsErrorRedirected;
an.OnProgress += p =>
{
    if (p.Stage != lastStage) { if (tty && lastStage != "") Console.Error.WriteLine(); lastStage = p.Stage; if (!tty) Console.Error.WriteLine(p.Stage); }
    if (tty) Console.Error.Write($"\r{p.Fraction * 100,5:0.0}%  {p.Stage}{(p.Speed is double s ? $"  {s:0.0}x" : "")}        ");
};
if (argv.Contains("--verbose")) an.OnLog += l => Console.Error.WriteLine("  " + l);
using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
try
{
    var (rep, dir) = await an.RunAsync(o, cts.Token);
    if (tty) Console.Error.WriteLine();
    if (argv.Contains("--json")) Console.WriteLine(File.ReadAllText(Path.Combine(dir, "report.json")));
    else
    {
        Console.WriteLine($"{rep.Verdict}: {rep.Headline}");
        foreach (var f in rep.Findings.Where(f => f.Level != "ok")) Console.WriteLine($"  [{f.Level}] {f.Area}: {f.Text}");
        Console.WriteLine($"Report: {Path.Combine(dir, "report.html")}");
    }
    return rep.VerdictLevel == "error" ? 1 : 0;
}
catch (OperationCanceledException) { Console.Error.WriteLine("\nStopped."); return 130; }
catch (Exception e) { Console.Error.WriteLine("\nError: " + e.Message); return 2; }

string? Opt(string name) { int i = argv.IndexOf(name); return i >= 0 && i + 1 < argv.Count ? argv[i + 1] : null; }
bool IsValueOfOption(string a)
{
    int i = argv.IndexOf(a);
    return i > 0 && argv[i - 1] is "--ref" or "--viewing" or "--offset" or "--loudness" or "--out" or "--threads" or "--port";
}
