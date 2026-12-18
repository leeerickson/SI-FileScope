using System.Diagnostics;
using System.Globalization;
using System.Reflection;

namespace FileScope;

/// <summary>Runs every check on a file (and its reference, if given) and writes the report.</summary>
public sealed class Analyzer
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    public static string Version => typeof(Analyzer).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0] ?? "0.0.0";

    public event Action<Progress>? OnProgress;
    public event Action<string>? OnLog;

    public static string DefaultReportsDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) is { Length: > 0 } d ? d : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                     "SI FileScope", "Reports");

    void Log(string s) => OnLog?.Invoke(s);

    // stage weights for the overall progress bar
    double _base, _weight;
    void Stage(string name, double start, double weight) { _base = start; _weight = weight; Report(name, 0, null); }
    void Report(string stage, double f, double? speed) => OnProgress?.Invoke(new Progress { Stage = stage, StageFraction = f, Fraction = _base + _weight * f, Speed = speed });

    public async Task<(Report report, string dir)> RunAsync(AnalyzeOptions o, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        var work = Path.Combine(Path.GetTempPath(), "sifilescope-" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(work);
        try { return await RunInner(o, work, sw, ct); }
        finally { Ffmpeg.GpuInputs.Clear(); try { Directory.Delete(work, true); } catch { } }
    }

    async Task<(Report, string)> RunInner(AnalyzeOptions o, string work, Stopwatch sw, CancellationToken ct)
    {
        Stage("Reading the file", 0, 0.01);
        var (ffv, hasVmaf, hasV1) = await Ffmpeg.CheckAsync(ct);
        var rep = new Report { Version = Version, FfmpegVersion = ffv, Options = o };
        rep.File = await Probe.RunAsync(o.File, ct);
        if (rep.File.Video == null) throw new InvalidOperationException("This file has no video stream.");
        bool fullRef = !string.IsNullOrWhiteSpace(o.Reference);
        if (fullRef)
        {
            if (!hasVmaf) throw new InvalidOperationException("This FFmpeg has no libvmaf, so VMAF can't be measured. Use the FFmpeg that ships with SI FileScope.");
            rep.Reference = await Probe.RunAsync(o.Reference!, ct);
            if (rep.Reference.Video == null) throw new InvalidOperationException("The reference file has no video stream.");
        }
        // GPU decoding: try each input, keep the ones that decode cleanly
        Ffmpeg.GpuInputs.Clear();
        if (o.Gpu)
        {
            var apis = new List<string>();
            foreach (var m in new[] { rep.File, rep.Reference }.Where(x => x != null))
            {
                var api = await Ffmpeg.DetectGpuAsync(m!.Path, ct);
                if (api != null) { Ffmpeg.GpuInputs.Add(m.Path); apis.Add($"{m.Name}: GPU ({api})"); }
                else apis.Add($"{m.Name}: CPU (no GPU decoder for {m.Video!.Codec} here)");
            }
            rep.Decoding = string.Join("; ", apis);
            Log("decoding: " + rep.Decoding);
        }
        else rep.Decoding = "CPU (GPU turned off)";
        var v = rep.File.Video;
        double fps = v.Fps > 0 ? v.Fps : 25;
        int seconds = Math.Max(1, (int)Math.Ceiling(rep.File.Duration));
        rep.Series.Time = Enumerable.Range(0, seconds).Select(i => (double)i).ToList();
        var outDir = o.OutDir ?? Path.Combine(DefaultReportsDir, Safe(Path.GetFileNameWithoutExtension(rep.File.Name)) + "-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"));
        Directory.CreateDirectory(outDir);

        // light checks run alongside the heavy picture passes
        var bitrateTask = NoReference.BitrateAsync(rep.File, ct);
        var audioTask = Task.Run(async () =>
        {
            var list = new List<(AudioResult, List<(double t, double m, double s)>)>();
            int i = 0;
            foreach (var a in rep.File.Audio.Take(8)) list.Add(await NoReference.AudioAsync(rep.File, a, i++, o.Loudness, work, ct));
            return list;
        }, ct);

        Dictionary<string, List<double>>? fr = null;
        double frWeight = fullRef ? 0.6 : 0;
        if (fullRef)
        {
            Stage("Scoring against the reference (VMAF, PSNR, SSIM, banding)", 0.01, frWeight);
            var frDir = Path.Combine(work, "fr"); Directory.CreateDirectory(frDir);
            (rep.FullRef, fr) = await FullReference.RunAsync(rep.File, rep.Reference!, o, hasV1, frDir,
                (f, s) => Report("Scoring against the reference (VMAF, PSNR, SSIM, banding)", f, s), Log, ct);
        }
        Stage("Checking the picture (blocking, blur, levels, freezes, black)", 0.01 + frWeight, 0.97 - frWeight - 0.01 - 0.02);
        var nrDir = Path.Combine(work, "nr"); Directory.CreateDirectory(nrDir);
        var (nr, vf) = await NoReference.VideoAsync(rep.File, o, nrDir, (f, s) => Report("Checking the picture (blocking, blur, levels, freezes, black)", f, s), Log, ct);
        rep.NoRef = nr;

        Stage("Loudness and bitrate", 0.95, 0.02);
        var audio = await audioTask;
        rep.Audio = audio.Select(a => a.Item1).ToList();
        var (br, kbps, keyTimes) = await bitrateTask;
        rep.Bitrate = br;

        // ---- curves, one value per second
        var S = rep.Series.Values;
        if (fr != null)
        {
            int distLead = Math.Max(0, -rep.FullRef!.Offset);
            // compared frame i is frame i + distLead of the checked file
            int shift = -distLead;
            if (rep.FullRef.VmafAvailable) S["vmaf"] = Stats.PerSecond(fr["vmaf"], fps, seconds, shift);
            if (fr.TryGetValue("neg", out var ng)) S["neg"] = Stats.PerSecond(ng, fps, seconds, shift);
            S["psnr_y"] = Stats.PerSecond(fr["psnr_y"], fps, seconds, shift);
            S["ssim"] = Stats.PerSecond(fr["ssim"], fps, seconds, shift);
            S["cambi"] = Stats.PerSecond(fr["cambi"], fps, seconds, shift, xs => xs.Max());
        }
        S["kbps"] = kbps.Take(seconds).Select(x => (double?)x).ToList();
        if (vf.Samples.Count > 0)
        {
            S["block"] = PerSecondTimes(vf.Samples.Select(s => (s.time, s.block)), seconds, rep.File.Video.StartTime ?? 0);
            S["blur"] = PerSecondTimes(vf.Samples.Select(s => (s.time, s.blur)), seconds, rep.File.Video.StartTime ?? 0);
        }
        if (vf.Time.Count > 0)
        {
            double st = vf.Time[0];
            double scale = v.BitDepth > 8 ? Math.Pow(2, v.BitDepth - 8) : 1;
            S["yavg"] = PerSecondTimes(vf.Time.Zip(vf.YAvg, (t, y) => (t, y / scale)), seconds, st);
            S["brng"] = PerSecondTimes(vf.Time.Zip(vf.Brng, (t, y) => (t, y * 100)), seconds, st, xs => xs.Max());
        }
        if (audio.Count > 0)
        {
            var c = audio[0].Item2;
            S["loud_s"] = PerSecondTimes(c.Where(x => x.t >= 3).Select(x => (x.t, x.s)), seconds, 0, xs => xs.Last());
            S["loud_m"] = PerSecondTimes(c.Where(x => x.t >= 0.4).Select(x => (x.t, x.m)), seconds, 0, xs => xs.Max());
        }

        // ---- moments worth a look, with frame grabs
        Stage("Grabbing the worst frames", 0.97, 0.03);
        var moments = new List<Moment>();
        if (fr != null)
        {
            var ff = rep.FullRef!;
            var ictx = new Inspector.Context(rep, fr, vf, kbps, outDir);
            int distLead = Math.Max(0, -ff.Offset), refLead = Math.Max(0, ff.Offset);
            var key = rep.FullRef!.VmafAvailable ? "vmaf" : "psnr_y";
            var vmafMean = rep.FullRef!.VmafAvailable ? rep.FullRef.Vmaf.Mean : rep.FullRef.PsnrY.Mean;
            var worst = Stats.WorstFrames(fr[key], Math.Max(1, (int)Math.Round(fps)), (int)Math.Round(fps * 3), 6);
            // keep the very worst, and the others only when they are real dips
            worst = worst.Where((i, k) => k == 0 || fr[key][i] < vmafMean - 3).ToList();
            foreach (var i in worst)
            {
                var m = new Moment { Kind = "vmaf", Frame = i + distLead, Time = (i + distLead) / fps, Value = fr[key][i],
                    Text = key == "vmaf" ? $"Lowest VMAF: {fr["vmaf"][i]:0.0} (PSNR {fr["psnr_y"][i]:0.0} dB, SSIM {fr["ssim"][i]:0.000})"
                                         : $"Lowest PSNR: {fr["psnr_y"][i]:0.0} dB (SSIM {fr["ssim"][i]:0.000})" };
                m.Image = await GrabPair(rep.Reference!, (i + refLead) / fps, rep.File, m.Time, outDir, $"vmaf-{i}.jpg", ct);
                await Inspector.InspectAsync(m, i, ictx, ct);
                moments.Add(m);
            }
            var cam = fr["cambi"];
            if (cam.Count > 0)
            {
                int ci = Enumerable.Range(0, cam.Count).OrderByDescending(i => double.IsNaN(cam[i]) ? -1 : cam[i]).First();
                if (cam[ci] >= 3)
                {
                    var m = new Moment { Kind = "banding", Frame = ci + distLead, Time = (ci + distLead) / fps, Value = cam[ci], Text = $"Most banding: CAMBI {cam[ci]:0.0}" };
                    m.Image = await GrabPair(rep.Reference!, (ci + refLead) / fps, rep.File, m.Time, outDir, $"cambi-{ci}.jpg", ct);
                    await Inspector.InspectAsync(m, ci, ictx, ct);
                    moments.Add(m);
                }
            }
        }
        if (vf.Samples.Count > 2)
        {
            var blocks = vf.Samples.Select(s => s.block).ToList();
            int win = Math.Max(1, (int)Math.Round(fps / nr.SampleEvery));
            foreach (var i in Stats.WorstFrames(blocks, win, win * 3, fullRef ? 1 : 2, lowIsBad: false))
            {
                var s = vf.Samples[i];
                var m = new Moment { Kind = "block", Frame = s.frame, Time = s.frame / fps, Value = s.block, Text = $"Most blocking: {s.block:0.0} (file average {nr.Block!.Mean:0.0})" };
                m.Image = await Grab(rep.File, m.Time, outDir, $"block-{s.frame}.jpg", ct);
                moments.Add(m);
            }
        }
        foreach (var f in nr.Freezes.Take(5)) { f.Image = await Grab(rep.File, f.Time + Math.Min(0.2, (f.Duration ?? 0) / 2), outDir, $"freeze-{f.Frame}.jpg", ct); moments.Add(f); }
        foreach (var b in nr.Blacks.Take(5)) moments.Add(b);
        if (nr.MaxBrngPct > 1 && vf.Brng.Count > 0)
        {
            int bi = Enumerable.Range(0, vf.Brng.Count).OrderByDescending(i => double.IsNaN(vf.Brng[i]) ? -1 : vf.Brng[i]).First();
            var t = vf.Time[bi] - vf.Time[0];
            var m = new Moment { Kind = "levels", Frame = bi, Time = t, Value = vf.Brng[bi] * 100, Text = $"Most pixels outside broadcast range: {vf.Brng[bi] * 100:0.0}%" };
            m.Image = await Grab(rep.File, t, outDir, $"levels-{bi}.jpg", ct);
            moments.Add(m);
        }
        foreach (var a in rep.Audio)
            foreach (var s in a.Silences.Take(5)) { s.Text += $" on audio {a.StreamIndex}"; moments.Add(s); }
        rep.Moments = moments.OrderBy(m => m.Time).ToList();

        Judge(rep);
        rep.Advice = Advisor.Build(rep, fr);
        rep.AnalysisSeconds = sw.Elapsed.TotalSeconds;
        Report("Writing the report", 1, null);
        await ReportWriter.WriteAllAsync(rep, fr, vf, outDir, ct);
        OnProgress?.Invoke(new Progress { Stage = "Done", Fraction = 1, StageFraction = 1 });
        return (rep, outDir);
    }

    static List<double?> PerSecondTimes(IEnumerable<(double t, double v)> pts, int seconds, double t0, Func<IEnumerable<double>, double>? agg = null)
    {
        agg ??= xs => xs.Average();
        var buckets = new List<double>[seconds];
        foreach (var (t, val) in pts)
        {
            if (double.IsNaN(val) || double.IsInfinity(val)) continue;
            int s = (int)Math.Floor(t - t0);
            if (s < 0 || s >= seconds) continue;
            (buckets[s] ??= new()).Add(val);
        }
        return buckets.Select(b => b is { Count: > 0 } ? (double?)agg(b) : null).ToList();
    }

    static string Safe(string s) => string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c == ' ' ? '_' : c)).Trim('_') is { Length: > 0 } r ? (r.Length > 60 ? r[..60] : r) : "file";

    static async Task<string?> Grab(MediaInfo m, double t, string outDir, string name, CancellationToken ct)
    {
        var path = Path.Combine(outDir, name);
        var vfil = (m.Video!.IsInterlaced ? "bwdif=mode=send_frame," : "") + "scale='min(1280,iw)':-2:flags=bicubic";
        int code = await Ffmpeg.RunAsync(Ffmpeg.FfmpegPath, new[] { "-hide_banner", "-v", "error", "-ss", Math.Max(0, t).ToString("0.###", Inv), "-i", m.Path,
            "-frames:v", "1", "-vf", vfil, "-q:v", "3", "-y", path }, null, null, null, ct);
        return code == 0 && File.Exists(path) ? name : null;
    }

    /// <summary>Reference on the left, checked file on the right, both at the reference's size.</summary>
    static async Task<string?> GrabPair(MediaInfo refm, double tr, MediaInfo dist, double td, string outDir, string name, CancellationToken ct)
    {
        var path = Path.Combine(outDir, name);
        var r = refm.Video!;
        int half = Math.Min(960, r.Width);
        var g = $"[0:v]{(r.IsInterlaced ? "bwdif=mode=send_frame," : "")}scale={r.Width}:{r.Height}:flags=bicubic,scale={half}:-2[a];" +
                $"[1:v]{(dist.Video!.IsInterlaced ? "bwdif=mode=send_frame," : "")}scale={r.Width}:{r.Height}:flags=bicubic,scale={half}:-2[b];[a][b]hstack";
        int code = await Ffmpeg.RunAsync(Ffmpeg.FfmpegPath, new[] { "-hide_banner", "-v", "error",
            "-ss", Math.Max(0, tr).ToString("0.###", Inv), "-i", refm.Path, "-ss", Math.Max(0, td).ToString("0.###", Inv), "-i", dist.Path,
            "-filter_complex", g, "-frames:v", "1", "-q:v", "3", "-y", path }, null, null, null, ct);
        return code == 0 && File.Exists(path) ? name : null;
    }

    /// <summary>Turns the measurements into findings and a one-line verdict.</summary>
    public static void Judge(Report rep)
    {
        var F = rep.Findings;
        void Add(string level, string area, string text) => F.Add(new Finding { Level = level, Area = area, Text = text });
        var v = rep.File.Video!;

        string verdict; string vlevel = "ok"; string headline;
        if (rep.FullRef is { VmafAvailable: false } fh)
        {
            verdict = ""; headline = $"PSNR {fh.PsnrY.Mean:0.00} dB, SSIM {fh.Ssim.Mean:0.0000}, MS-SSIM {fh.MsSsim.Mean:0.0000} against the reference. No VMAF score: see the note.";
            Add("warn", "VMAF", fh.VmafUnavailableReason ?? "VMAF not available.");
            foreach (var p in fh.Prep) Add("info", "Comparison", p);
        }
        else if (rep.FullRef is { } fr)
        {
            var mean = fr.Vmaf.Mean;
            bool scale110 = fr.Model.Contains("3d0h_2160");
            double k = scale110 ? 1.1 : 1.0;
            (verdict, vlevel) = mean >= 93 * k ? ("Excellent", "ok") : mean >= 85 * k ? ("Good", "ok") : mean >= 75 * k ? ("Fair", "warn") : ("Poor", "error");
            headline = $"VMAF {mean:0.0} against the reference ({fr.Model}); worst 5% of frames {fr.Vmaf.P5:0.0}, lowest {fr.Vmaf.Min:0.0}.";
            if (fr.Vmaf.Mean - fr.Vmaf.P5 > 10) Add("warn", "Picture", $"Quality dips: the worst 5% of frames score {fr.Vmaf.P5:0.0}, well under the {mean:0.0} average. See the worst moments below.");
            if (fr.Vmaf.Min < 50 * k) Add("warn", "Picture", $"Lowest frame scores {fr.Vmaf.Min:0.0} at {Tc((fr.Vmaf.MinFrame + Math.Max(0, -fr.Offset)) / Math.Max(1, v.Fps))}.");
            if (fr.Cambi.Max >= 5) Add("warn", "Banding", $"Visible banding likely: CAMBI reaches {fr.Cambi.Max:0.0} (5 is where it starts to annoy, 24 is the worst). Average {fr.Cambi.Mean:0.0}.");
            else if (fr.Cambi.Mean >= 3) Add("info", "Banding", $"Some banding: CAMBI averages {fr.Cambi.Mean:0.0}.");
            var dFrames = rep.File.EstimatedFrames; var rFrames = rep.Reference!.EstimatedFrames;
            if (Math.Abs(dFrames - rFrames) > v.Fps) Add("info", "Length", $"Lengths differ ({dFrames} vs {rFrames} frames). Only the {fr.FramesCompared} overlapping frames were compared.");
            if (fr.Neg != null && fr.Model.StartsWith("vmaf_v0") && fr.Vmaf.Mean - fr.Neg.Mean > 5)
                Add("info", "Picture", $"VMAF NEG is {fr.Vmaf.Mean - fr.Neg.Mean:0.0} points lower than VMAF: some of the score may come from sharpening or contrast boost rather than real detail.");
            foreach (var p in fr.Prep) Add("info", "Comparison", p);
        }
        else
        {
            verdict = ""; headline = "";
        }

        var nr = rep.NoRef!;
        foreach (var f in nr.Freezes) Add(f.Duration > 2 ? "error" : "warn", "Picture", $"{f.Text} at {Tc(f.Time)}.");
        foreach (var b in nr.Blacks)
        {
            bool edge = b.Time < 0.5 || b.Time + (b.Duration ?? 0) > rep.File.Duration - 0.5;
            Add(edge ? "info" : "warn", "Picture", $"{b.Text} at {Tc(b.Time)}{(edge ? " (start or end of the file)" : "")}.");
        }
        bool full = v.ColorRange == "pc";
        if (!full && nr.OutOfRangeFramesPct > 1)
            Add("warn", "Levels", $"{nr.OutOfRangeFramesPct:0.#}% of frames have more than 1% of pixels outside broadcast-legal range (peak {nr.MaxBrngPct:0.#}%). Luma spans {nr.YMin:0} to {Math.Min(255, nr.YMax):0} (legal 16 to 235).");
        else if (!full && (nr.YMin < 12 || nr.YMax > 240))
            Add("info", "Levels", $"Luma spans {nr.YMin:0} to {Math.Min(255, nr.YMax):0} (legal 16 to 235), but only in small areas.");
        if (full) Add("info", "Levels", "Tagged full range (0 to 255): fine for web and computer playback, needs converting for broadcast.");
        int det = nr.Tff + nr.Bff + nr.Progressive;
        if (det > 0)
        {
            double inter = (nr.Tff + nr.Bff) / (double)det;
            // real interlace shows one dominant field order; fine synthetic detail fools idet with a mix of both
            int dom = Math.Max(nr.Tff, nr.Bff), other = Math.Min(nr.Tff, nr.Bff);
            if (dom / (double)det > 0.5 && dom >= 3 * other && !v.IsInterlaced) Add("warn", "Scan", $"Looks interlaced ({dom * 100.0 / det:0}% of frames show {(nr.Tff >= nr.Bff ? "top" : "bottom")}-field-first combing) but is flagged progressive: it may need deinterlacing.");
            else if (v.IsInterlaced && inter < 0.05) Add("info", "Scan", "Flagged interlaced, but the picture looks progressive.");
            else if (v.IsInterlaced) Add("info", "Scan", $"Interlaced ({(nr.Tff >= nr.Bff ? "top field first" : "bottom field first")}).");
        }
        if (v.VariableFrameRate) Add("warn", "Timing", $"Variable frame rate (nominal {v.FrameRate}, average {v.AvgFrameRate}): some editors and broadcast chains don't accept it.");
        if (string.IsNullOrEmpty(v.ColorPrimaries) || v.ColorPrimaries == "unknown" || string.IsNullOrEmpty(v.ColorTransfer) || v.ColorTransfer == "unknown")
            Add("info", "Color", "Color tags are missing: players will guess (usually BT.709 for HD), which can shift colors.");
        if (v.IsHdr) Add("info", "Color", $"HDR: {(v.ColorTransfer == "smpte2084" ? "PQ (HDR10)" : "HLG")}, {v.ColorPrimaries} primaries.");

        if (rep.Audio.Count == 0) Add("info", "Audio", "No audio track.");
        foreach (var a in rep.Audio)
        {
            string who = rep.Audio.Count > 1 ? $"Audio {a.StreamIndex}: " : "";
            if (a.Integrated is double i && double.IsNegativeInfinity(i) || a.Integrated < -70) { Add("warn", "Audio", who + "The track is silent."); continue; }
            if (a.TargetLufs is double tgt && a.Integrated is double il)
            {
                var diff = il - tgt;
                if (Math.Abs(diff) > 3) Add("error", "Loudness", $"{who}{il:0.0} LUFS integrated, {Math.Abs(diff):0.0} LU {(diff > 0 ? "louder" : "quieter")} than {a.TargetName}.");
                else if (Math.Abs(diff) > 1) Add("warn", "Loudness", $"{who}{il:0.0} LUFS integrated, {Math.Abs(diff):0.0} LU {(diff > 0 ? "louder" : "quieter")} than the {tgt:0} target.");
                else Add("ok", "Loudness", $"{who}{il:0.0} LUFS integrated, within 1 LU of {a.TargetName}.");
            }
            if (a.MaxTruePeak is double mtp && a.TruePeak > mtp) Add("warn", "Loudness", $"{who}True peak {a.TruePeak:0.0} dBTP is above the {mtp:0} dBTP limit.");
            var mid = a.Silences.Where(s => s.Time > 1 && s.Time + (s.Duration ?? 0) < rep.File.Duration - 1).ToList();
            if (mid.Count > 0) Add("info", "Audio", $"{who}{mid.Count} silent gap(s) of 2 s or more, first at {Tc(mid[0].Time)}.");
        }
        if (rep.Bitrate is { } br && br.Packets > 0)
        {
            if (br.AverageKbps > 0 && br.PeakKbps > 3 * br.AverageKbps) Add("info", "Bitrate", $"Very variable bitrate: peaks at {br.PeakKbps / 1000:0.0} Mb/s against a {br.AverageKbps / 1000:0.0} Mb/s average.");
            if (br.MaxGopSeconds > 10) Add("info", "GOP", $"Keyframes up to {br.MaxGopSeconds:0.#} s apart: slow to seek and to join if streamed.");
        }

        int warns = F.Count(f => f.Level == "warn"), errs = F.Count(f => f.Level == "error");
        if (rep.FullRef is not { VmafAvailable: true })
        {
            var pre = headline;
            verdict = errs > 0 ? "Problems found" : warns > 0 ? "Worth a check" : "No problems found";
            vlevel = errs > 0 ? "error" : warns > 0 ? "warn" : "ok";
            headline = errs + warns == 0 ? "No freezes, black gaps, level or loudness problems found." :
                $"{errs + warns} thing(s) to look at: {string.Join(", ", F.Where(f => f.Level is "warn" or "error").Select(f => f.Area.ToLowerInvariant()).Distinct())}.";
            if (pre.Length > 0) headline = pre + " " + headline;
        }
        else if (errs > 0 && vlevel == "ok") vlevel = "warn";
        rep.Verdict = verdict; rep.VerdictLevel = vlevel; rep.Headline = headline;
        // most serious first
        var order = new Dictionary<string, int> { ["error"] = 0, ["warn"] = 1, ["info"] = 2, ["ok"] = 3 };
        rep.Findings = F.OrderBy(f => order[f.Level]).ToList();
    }

    public static string Tc(double t)
    {
        if (double.IsNaN(t) || t < 0) t = 0;
        var ts = TimeSpan.FromSeconds(t);
        return ts.TotalHours >= 1 ? $"{(int)ts.TotalHours}:{ts.Minutes:00}:{ts.Seconds:00}.{ts.Milliseconds / 100}" : $"{ts.Minutes}:{ts.Seconds:00}.{ts.Milliseconds / 100}";
    }
}
