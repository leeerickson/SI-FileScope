using System.Globalization;
using System.Text.RegularExpressions;

namespace FileScope;

/// <summary>Checks that need no reference: picture artifacts, levels, freezes, black, scan type, loudness, bitrate and GOP.</summary>
public static class NoReference
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public sealed class VideoFrames
    {
        public List<double> Time = new();
        public List<double> YMin = new(), YMax = new(), YAvg = new(), Brng = new(), YDif = new();
        public List<(int frame, double time, double block, double blur)> Samples = new();
    }

    public static async Task<(NoRefResult result, VideoFrames frames)> VideoAsync(MediaInfo m, AnalyzeOptions o, string workDir,
        Action<double, double?> progress, Action<string> log, CancellationToken ct)
    {
        var v = m.Video ?? throw new InvalidOperationException("No video stream.");
        var res = new NoRefResult();
        int every = o.Depth == Depth.Fast ? Math.Max(2, (int)Math.Round(v.Fps / 5)) : 1;
        res.SampleEvery = every;
        string sel = every > 1 ? $"select='not(mod(n\\,{every}))'," : "";
        var graph = $"[0:v:0]split=2[a][b];" +
                    $"[a]signalstats=stat=brng,metadata=mode=print:file=sig.txt,idet,freezedetect=n=-60dB:d=0.5,blackdetect=d=0.1:pix_th=0.10,nullsink;" +
                    $"[b]{sel}blockdetect,blurdetect,metadata=mode=print:file=bb.txt[out]";
        log("picture checks: " + graph);
        long total = m.EstimatedFrames;
        double? speed = null;
        var rxFreezeS = new Regex(@"freeze_start: ([0-9.]+)");
        var rxFreezeE = new Regex(@"freeze_end: ([0-9.]+)");
        var rxBlack = new Regex(@"black_start:([0-9.]+) black_end:([0-9.]+) black_duration:([0-9.]+)");
        var rxIdet = new Regex(@"Multi frame detection: TFF:\s*(\d+) BFF:\s*(\d+) Progressive:\s*(\d+) Undetermined:\s*(\d+)");
        double? freezeStart = null;
        var tail = new Queue<string>();
        int code = await Ffmpeg.RunAsync(Ffmpeg.FfmpegPath, new[] { "-hide_banner", "-nostats", "-progress", "pipe:1",
            "-i", m.Path, "-filter_complex", graph, "-map", "[out]", "-f", "null", "-" }, workDir,
            l =>
            {
                if (l.StartsWith("frame=") && long.TryParse(l.AsSpan(6), out var f) && total > 0)
                    progress(Math.Min(1, (double)f * every / total), speed);
                else if (l.StartsWith("out_time_us=") && long.TryParse(l.AsSpan(12), out var us) && m.Duration > 0)
                    progress(Math.Min(1, us / 1e6 / m.Duration), speed);
                else if (l.StartsWith("speed=") && double.TryParse(l.AsSpan(6).TrimEnd('x'), NumberStyles.Float, Inv, out var sp)) speed = sp;
            },
            l =>
            {
                tail.Enqueue(l); if (tail.Count > 20) tail.Dequeue();
                Match mm;
                if ((mm = rxFreezeS.Match(l)).Success) freezeStart = D(mm.Groups[1].Value);
                else if ((mm = rxFreezeE.Match(l)).Success && freezeStart is double fs)
                {
                    var fe = D(mm.Groups[1].Value);
                    res.Freezes.Add(new Moment { Kind = "freeze", Time = fs, Duration = fe - fs, Frame = (int)Math.Round(fs * v.Fps), Text = $"Frozen picture for {fe - fs:0.0} s" });
                    freezeStart = null;
                }
                else if ((mm = rxBlack.Match(l)).Success)
                {
                    var bs = D(mm.Groups[1].Value); var bd = D(mm.Groups[3].Value);
                    res.Blacks.Add(new Moment { Kind = "black", Time = bs, Duration = bd, Frame = (int)Math.Round(bs * v.Fps), Text = $"Black for {bd:0.00} s" });
                }
                else if ((mm = rxIdet.Match(l)).Success)
                {
                    res.Tff = int.Parse(mm.Groups[1].Value); res.Bff = int.Parse(mm.Groups[2].Value);
                    res.Progressive = int.Parse(mm.Groups[3].Value); res.Undetermined = int.Parse(mm.Groups[4].Value);
                }
            }, ct);
        if (code != 0) throw new InvalidOperationException("Picture checks failed: " + string.Join(" / ", tail.TakeLast(3)));
        if (freezeStart is double open)
            res.Freezes.Add(new Moment { Kind = "freeze", Time = open, Duration = m.Duration - open, Frame = (int)Math.Round(open * v.Fps), Text = $"Frozen picture to the end ({m.Duration - open:0.0} s)" });

        // a black stretch is also a frozen one: report it once, as black
        res.Freezes.RemoveAll(f => res.Blacks.Any(b => f.Time < b.Time + (b.Duration ?? 0) && b.Time < f.Time + (f.Duration ?? 0)
            && (f.Duration ?? 0) <= (b.Duration ?? 0) + 0.1));
        var vf = new VideoFrames();
        await ParseMetadata(Path.Combine(workDir, "sig.txt"), (t, kv) =>
        {
            vf.Time.Add(t);
            vf.YMin.Add(G(kv, "lavfi.signalstats.YMIN")); vf.YMax.Add(G(kv, "lavfi.signalstats.YMAX"));
            vf.YAvg.Add(G(kv, "lavfi.signalstats.YAVG")); vf.Brng.Add(G(kv, "lavfi.signalstats.BRNG"));
            vf.YDif.Add(G(kv, "lavfi.signalstats.YDIF"));
        }, ct);
        int n = 0;
        await ParseMetadata(Path.Combine(workDir, "bb.txt"), (t, kv) =>
        {
            vf.Samples.Add((n * every, t, G(kv, "lavfi.block"), G(kv, "lavfi.blur"))); n++;
        }, ct);
        // signalstats reports levels in the stream's own bit depth; express them in 8-bit units
        double scale = v.BitDepth > 8 ? Math.Pow(2, v.BitDepth - 8) : 1;
        if (vf.YMin.Count > 0)
        {
            res.YMin = vf.YMin.Where(x => !double.IsNaN(x)).DefaultIfEmpty(0).Min() / scale;
            res.YMax = vf.YMax.Where(x => !double.IsNaN(x)).DefaultIfEmpty(0).Max() / scale;
            var br = vf.Brng.Where(x => !double.IsNaN(x)).ToList();
            if (br.Count > 0)
            {
                res.MaxBrngPct = br.Max() * 100;
                res.OutOfRangeFramesPct = 100.0 * br.Count(x => x > 0.01) / br.Count;
            }
        }
        if (vf.Samples.Count > 0)
        {
            res.Block = Stats.Summarize(vf.Samples.Select(s => s.block).ToList());
            res.Blur = Stats.Summarize(vf.Samples.Select(s => s.blur).ToList());
        }
        return (res, vf);
    }

    public static async Task<(AudioResult result, List<(double t, double m, double s)> curve)> AudioAsync(MediaInfo m, StreamInfo a, int audioIdx,
        LoudnessTarget target, string workDir, CancellationToken ct)
    {
        var res = new AudioResult { StreamIndex = a.Index, Description = Probe.Describe(a) };
        (res.TargetLufs, res.MaxTruePeak, res.TargetName) = target switch
        {
            LoudnessTarget.EbuR128 => ((double?)-23, (double?)-1, "EBU R128 (-23 LUFS, -1 dBTP)"),
            LoudnessTarget.AtscA85 => (-24, -2, "ATSC A/85 (-24 LKFS, -2 dBTP)"),
            LoudnessTarget.Streaming14 => (-14, -1, "Streaming (-14 LUFS, -1 dBTP)"),
            LoudnessTarget.Streaming16 => (-16, -1, "Streaming (-16 LUFS, -1 dBTP)"),
            _ => (null, null, "No target"),
        };
        var file = $"a{audioIdx}.txt";
        var rxI = new Regex(@"^\s+I:\s+(-?[0-9.]+|-inf) LUFS");
        var rxLra = new Regex(@"^\s+LRA:\s+([0-9.]+) LU");
        var rxPk = new Regex(@"^\s+Peak:\s+(-?[0-9.]+|-inf) dBFS");
        var rxSs = new Regex(@"silence_start: (-?[0-9.]+)");
        var rxSe = new Regex(@"silence_end: ([0-9.]+) \| silence_duration: ([0-9.]+)");
        var tail = new Queue<string>();
        int code = await Ffmpeg.RunAsync(Ffmpeg.FfmpegPath, new[] { "-hide_banner", "-nostats", "-i", m.Path, "-map", $"0:{a.Index}", "-vn",
            "-af", $"ebur128=peak=true:metadata=1,ametadata=mode=print:file={file},silencedetect=n=-60dB:d=2", "-f", "null", "-" }, workDir, null,
            l =>
            {
                tail.Enqueue(l); if (tail.Count > 20) tail.Dequeue();
                Match mm;
                if ((mm = rxI.Match(l)).Success) res.Integrated = DN(mm.Groups[1].Value);
                else if ((mm = rxLra.Match(l)).Success) res.Lra = DN(mm.Groups[1].Value);
                else if ((mm = rxPk.Match(l)).Success) res.TruePeak = DN(mm.Groups[1].Value);
                else if ((mm = rxSe.Match(l)).Success)
                {
                    var e = D(mm.Groups[1].Value); var d = D(mm.Groups[2].Value);
                    res.Silences.Add(new Moment { Kind = "silence", Time = Math.Max(0, e - d), Duration = d, Text = $"Silence (below -60 dB) for {d:0.0} s" });
                }
            }, ct);
        if (code != 0) throw new InvalidOperationException("Loudness check failed: " + string.Join(" / ", tail.TakeLast(3)));
        var curve = new List<(double, double, double)>();
        double mx = double.NegativeInfinity, sx = double.NegativeInfinity;
        await ParseMetadata(Path.Combine(workDir, file), (t, kv) =>
        {
            var mm = G(kv, "lavfi.r128.M"); var s = G(kv, "lavfi.r128.S");
            curve.Add((t, mm, s));
            if (t >= 0.4 && mm > mx) mx = mm;   // the momentary window needs 400 ms to fill
            if (t >= 3 && s > sx) sx = s;       // the short-term window needs 3 s
        }, ct);
        if (!double.IsNegativeInfinity(mx)) res.MaxMomentary = mx;
        if (!double.IsNegativeInfinity(sx)) res.MaxShortTerm = sx;
        return (res, curve);
    }

    public static async Task<(BitrateResult result, List<double> kbpsPerSecond, List<double> keyTimes)> BitrateAsync(MediaInfo m, CancellationToken ct)
    {
        var v = m.Video!;
        var res = new BitrateResult();
        var perSec = new List<double>();
        var keys = new List<double>();
        double t0 = double.NaN; long bytes = 0; long packets = 0; double last = 0;
        int code = await Ffmpeg.RunAsync(Ffmpeg.FfprobePath, new[] { "-v", "error", "-select_streams", "v:0",
            "-show_entries", "packet=pts_time,dts_time,size,flags", "-of", "csv=p=0", m.Path }, null,
            l =>
            {
                var p = l.Split(',');
                if (p.Length < 4) return;
                double t = double.TryParse(p[0], NumberStyles.Float, Inv, out var pt) ? pt : double.TryParse(p[1], NumberStyles.Float, Inv, out var dt) ? dt : double.NaN;
                if (double.IsNaN(t) || !long.TryParse(p[2], out var size)) return;
                if (double.IsNaN(t0)) t0 = t;
                double rel = Math.Max(0, t - t0);
                int sec = (int)rel;
                while (perSec.Count <= sec) perSec.Add(0);
                perSec[sec] += size * 8 / 1000.0;
                bytes += size; packets++;
                if (rel > last) last = rel;
                if (p[3].StartsWith('K')) keys.Add(rel);
            }, null, ct);
        res.Packets = packets;
        double dur = m.Duration > 0 ? m.Duration : last + 1 / Math.Max(1, v.Fps);
        res.AverageKbps = dur > 0 ? bytes * 8 / 1000.0 / dur : 0;
        // the last second is usually partial: leave it out of the peak/min
        var full = perSec.Count > 2 ? perSec.Take(perSec.Count - 1).ToList() : perSec;
        res.PeakKbps = full.DefaultIfEmpty(0).Max();
        res.MinKbps = full.DefaultIfEmpty(0).Min();
        keys.Sort();
        res.Keyframes = keys.Count;
        res.KeyTimes = keys.Count <= 3000 ? keys.Select(k => Math.Round(k, 3)).ToList() : new();
        if (keys.Count >= 2)
        {
            var gops = keys.Zip(keys.Skip(1), (a, b) => b - a).ToList();
            // the GOP that ends the file is usually cut short: leave it out when there are others
            if (gops.Count > 2) gops.RemoveAt(gops.Count - 1);
            res.AvgGopSeconds = gops.Average(); res.MaxGopSeconds = gops.Max(); res.MinGopSeconds = gops.Min();
            res.AvgGopFrames = (int)Math.Round(res.AvgGopSeconds * v.Fps);
            res.FixedGop = gops.All(g => Math.Abs(g - gops[0]) < 1.5 / Math.Max(1, v.Fps));
        }
        else if (keys.Count == 1) { res.AvgGopSeconds = res.MaxGopSeconds = res.MinGopSeconds = dur; res.AvgGopFrames = (int)m.EstimatedFrames; }
        return (res, perSec, keys);
    }

    /// <summary>Reads FFmpeg's metadata=print output: a "frame:N pts:P pts_time:T" line followed by key=value lines.</summary>
    static async Task ParseMetadata(string path, Action<double, Dictionary<string, string>> onFrame, CancellationToken ct)
    {
        if (!File.Exists(path)) return;
        using var r = new StreamReader(path);
        Dictionary<string, string>? cur = null; double t = 0;
        string? l;
        while ((l = await r.ReadLineAsync(ct)) != null)
        {
            if (l.StartsWith("frame:"))
            {
                if (cur != null) onFrame(t, cur);
                cur = new Dictionary<string, string>();
                int i = l.IndexOf("pts_time:", StringComparison.Ordinal);
                t = i >= 0 && double.TryParse(l.AsSpan(i + 9).Trim(), NumberStyles.Float, Inv, out var tt) ? tt : t;
            }
            else if (cur != null)
            {
                int eq = l.IndexOf('=');
                if (eq > 0) cur[l[..eq]] = l[(eq + 1)..];
            }
        }
        if (cur != null) onFrame(t, cur);
    }

    static double G(Dictionary<string, string> kv, string k) => kv.TryGetValue(k, out var s) && double.TryParse(s, NumberStyles.Float, Inv, out var d) ? d : double.NaN;
    static double D(string s) => double.Parse(s, Inv);
    static double? DN(string s) => s == "-inf" ? double.NegativeInfinity : double.TryParse(s, NumberStyles.Float, Inv, out var d) ? d : null;
}
