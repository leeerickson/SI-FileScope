using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FileScope;

/// <summary>Full-reference scoring: VMAF (v1 models), PSNR, SSIM, MS-SSIM and CAMBI in one libvmaf pass.</summary>
public static class FullReference
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public sealed record ModelChoice(string Version, string Note);

    public static ModelChoice PickModel(StreamInfo refV, Viewing viewing, bool hasV1)
    {
        bool uhd = refV.Height > 1440 || refV.Width > 2560;
        bool hfr = refV.Fps >= 49;
        if (viewing == Viewing.LegacyV0 || !hasV1)
        {
            var why = hasV1 ? "chosen to compare with older v0 scores" : "this FFmpeg's libvmaf has no v1 models";
            return uhd ? new("vmaf_4k_v0.6.1", $"VMAF v0 4K model ({why})")
                       : new("vmaf_v0.6.1", $"VMAF v0 1080p model ({why})");
        }
        if (refV.IsHdr)
            return uhd ? new("hdr_vmaf_v1.1.8_1d5h_2160", "HDR VMAF v1, 4K at 1.5 screen heights")
                       : new("hdr_vmaf_v1.1.8_3d0h", "HDR VMAF v1, 1080p TV at 3 screen heights");
        string h = hfr ? "hfr_" : "";
        string hfrNote = hfr ? ", high frame rate variant" : "";
        return viewing switch
        {
            Viewing.Phone => new($"vmaf_v1.0.16_{h}5d0h", "VMAF v1 phone model (5 screen heights)" + hfrNote),
            Viewing.TvFar when uhd => new($"vmaf_v1.0.16_{h}3d0h_2160", "VMAF v1 4K consumer TV at 3 screen heights (scale 0 to 110)" + hfrNote),
            _ when uhd => new($"vmaf_v1.0.16_{h}1d5h_2160", "VMAF v1 4K at 1.5 screen heights" + hfrNote),
            _ => new($"vmaf_v1.0.16_{h}3d0h", "VMAF v1 1080p TV at 3 screen heights" + hfrNote),
        };
    }

    /// <summary>Shared preparation of both inputs; returns the filter text before the metric for [d] and [r].</summary>
    static (string dist, string refr, List<string> notes, string scaler) Prep(MediaInfo dist, MediaInfo refm, int offset, int? startFrame = null, int? frames = null, int? workWidth = null)
    {
        var d = dist.Video!; var r = refm.Video!;
        var notes = new List<string>();
        string dc = "settb=AVTB,setpts=PTS-STARTPTS", rc = "settb=AVTB,setpts=PTS-STARTPTS";
        if (r.IsInterlaced) { rc += ",bwdif=mode=send_frame"; notes.Add("Reference is interlaced: deinterlaced with bwdif (frame rate kept)"); }
        if (d.IsInterlaced) { dc += ",bwdif=mode=send_frame"; notes.Add("Checked file is interlaced: deinterlaced with bwdif (frame rate kept)"); }
        int s = startFrame ?? 0;
        int dStart = s + Math.Max(0, -offset), rStart = s + Math.Max(0, offset);
        if (dStart > 0 || frames != null) dc += $",trim=start_frame={dStart}" + (frames != null ? $":end_frame={dStart + frames}" : "") + ",setpts=PTS-STARTPTS";
        if (rStart > 0 || frames != null) rc += $",trim=start_frame={rStart}" + (frames != null ? $":end_frame={rStart + frames}" : "") + ",setpts=PTS-STARTPTS";
        string scaler = "none";
        if (workWidth != null)
        {
            // same small size for both, even when the aspect ratios differ slightly
            int wh = Math.Max(2, (int)Math.Round(workWidth.Value * (double)r.Height / r.Width / 2) * 2);
            dc += $",scale={workWidth}:{wh}:flags=bicubic"; rc += $",scale={workWidth}:{wh}:flags=bicubic";
        }
        else if (d.Width != r.Width || d.Height != r.Height)
        {
            dc += $",scale={r.Width}:{r.Height}:flags=bicubic";
            scaler = $"bicubic, {d.Width}x{d.Height} scaled up to the reference's {r.Width}x{r.Height}";
            notes.Add($"Checked file scaled from {d.Width}x{d.Height} to {r.Width}x{r.Height} (bicubic), as a viewer's display would");
        }
        return (dc, rc, notes, scaler);
    }

    /// <summary>Finds the frame offset between the two files by trying small shifts on a moving section.</summary>
    public static async Task<(int offset, string note)> FindOffsetAsync(MediaInfo dist, MediaInfo refm, int range, Action<string> log, CancellationToken ct)
    {
        var fps = refm.Video!.Fps;
        long total = Math.Min(dist.EstimatedFrames, refm.EstimatedFrames);
        int window = (int)Math.Min(150, Math.Max(10, total - 2 * range - 1));
        // start a little way in (past slates and fades) but never far: frames before it are decoded and thrown away
        int start = (int)Math.Clamp(Math.Min(total / 10, (long)(fps * 10)), 0, Math.Max(0, total - window - range - 1));
        var offsets = Enumerable.Range(-range, 2 * range + 1).ToList();
        int n = offsets.Count;
        var g = new List<string>();
        var (dc, rc, _, _) = Prep(dist, refm, 0, null, null, 480);
        g.Add($"[0:v]{dc},split={n}" + string.Concat(Enumerable.Range(0, n).Select(i => $"[d{i}]")));
        g.Add($"[1:v]{rc},split={n}" + string.Concat(Enumerable.Range(0, n).Select(i => $"[r{i}]")));
        for (int i = 0; i < n; i++)
        {
            int o = offsets[i];
            int ds = start + Math.Max(0, -o), rs = start + Math.Max(0, o);
            g.Add($"[d{i}]trim=start_frame={ds}:end_frame={ds + window},setpts=PTS-STARTPTS[dd{i}];" +
                  $"[r{i}]trim=start_frame={rs}:end_frame={rs + window},setpts=PTS-STARTPTS[rr{i}];" +
                  $"[dd{i}][rr{i}]psnr=shortest=1" + (i == n - 1 ? "[out]" : ",nullsink"));
        }
        log("alignment: " + string.Join(";", g));
        var scores = new Dictionary<int, double>();
        var rx = new Regex(@"Parsed_psnr_(\d+).*average:([0-9.]+|inf)");
        // psnr filters are numbered by their position among all filters; map them back in order of appearance
        var found = new List<(int filterNo, double avg)>();
        var tail = new Queue<string>();
        int code = await Ffmpeg.RunAsync(Ffmpeg.FfmpegPath, new[] { "-hide_banner", "-nostats", "-i", dist.Path, "-i", refm.Path,
            "-filter_complex", string.Join(";", g), "-map", "[out]", "-f", "null", "-" }, null, null, l =>
            {
                tail.Enqueue(l); if (tail.Count > 8) tail.Dequeue();
                var m = rx.Match(l);
                if (m.Success) found.Add((int.Parse(m.Groups[1].Value), m.Groups[2].Value == "inf" ? 100 : double.Parse(m.Groups[2].Value, Inv)));
            }, ct);
        if (found.Count != n) return (0, "Could not check alignment, assumed none (" + string.Join(" / ", tail.TakeLast(2)).Trim() + ")");
        var ordered = found.OrderBy(f => f.filterNo).ToList();
        for (int i = 0; i < n; i++) scores[offsets[i]] = ordered[i].avg;
        var best = scores.OrderByDescending(kv => kv.Value).First();
        double zero = scores[0];
        var second = scores.Where(kv => kv.Key != best.Key).Max(kv => kv.Value);
        if (best.Key != 0 && best.Value - zero < 0.5)
            return (0, $"No clear offset (shifts within 0.5 dB of each other on frames {start} to {start + window}), assumed none");
        string dir = best.Key == 0 ? "aligned, no offset" :
            best.Key > 0 ? $"reference is {best.Key} frame(s) ahead: its first {best.Key} frame(s) skipped" :
                           $"checked file is {-best.Key} frame(s) ahead: its first {-best.Key} frame(s) skipped";
        return (best.Key, $"{dir} (PSNR {best.Value:0.0} dB vs {second:0.0} dB for the next best shift, tested ±{range} frames)");
    }

    public static async Task<(FullRefResult result, Dictionary<string, List<double>> perFrame)> RunAsync(MediaInfo dist, MediaInfo refm, AnalyzeOptions o, bool hasV1, string workDir,
        Action<double, double?> progress, Action<string> log, CancellationToken ct)
    {
        var d = dist.Video ?? throw new InvalidOperationException("The checked file has no video.");
        var r = refm.Video ?? throw new InvalidOperationException("The reference has no video.");
        if (Math.Abs(d.Fps - r.Fps) / r.Fps > 0.002)
            throw new InvalidOperationException($"Frame rates differ ({d.Fps:0.###} vs {r.Fps:0.###} fps). Scores would compare the wrong frames, so this needs a reference at the same rate.");
        var res = new FullRefResult { ReferencePath = refm.Path };
        var mc = PickModel(r, o.Viewing, hasV1);
        res.Model = mc.Version; res.ModelNote = mc.Note;
        if (r.IsHdr != d.IsHdr) res.Prep.Add("Only one of the files is tagged HDR: check the transfer tags, the score may be meaningless");

        int offset = 0;
        if (o.Offset is int fixedOff) { offset = fixedOff; res.OffsetNote = $"set by hand: {fixedOff}"; }
        else
        {
            log("Finding the frame alignment");
            (offset, res.OffsetNote) = await FindOffsetAsync(dist, refm, 12, log, ct);
        }
        res.Offset = offset;
        progress(0.05, null);

        var (dc, rc, notes, scaler) = Prep(dist, refm, offset);
        res.Prep.AddRange(notes); res.Scaler = scaler;
        // v1 is meant to run at 10-bit for SDR even with 8-bit sources, so banding is seen
        string pf = Math.Max(d.BitDepth, r.BitDepth) > 10 ? "yuv420p12le" : "yuv420p10le";
        res.ComparePixFmt = pf;
        dc += $",format={pf}"; rc += $",format={pf}";
        var jsonPath = Path.Combine(workDir, "vmaf.json");
        long total = Math.Min(dist.EstimatedFrames - Math.Max(0, -offset), refm.EstimatedFrames - Math.Max(0, offset));
        var (code, err) = await RunVmaf(dist.Path, refm.Path, mc.Version, o.Neg, d, r, dc, rc, o.Threads, workDir, total, progress, log, ct);
        if (code != 0 && r.IsHdr && err.Contains("zimg"))
        {
            // HDR VMAF needs libvmaf built with zimg. Measure everything else with an SDR model and hide its score,
            // because an SDR model on PQ/HLG pictures gives a meaningless number.
            res.VmafAvailable = false;
            res.VmafUnavailableReason = "HDR VMAF needs a libvmaf built with zimg, which this FFmpeg doesn't have. PSNR, SSIM and MS-SSIM are still measured; the VMAF score is left out because an SDR model on HDR pictures gives a meaningless number.";
            log("HDR model unavailable (no zimg): measuring the other metrics only");
            var sdr = PickModel(new StreamInfo { Width = r.Width, Height = r.Height, Fps = r.Fps }, o.Viewing, hasV1);
            res.Model = sdr.Version; res.ModelNote = "not used for a score: " + res.VmafUnavailableReason;
            (code, err) = await RunVmaf(dist.Path, refm.Path, sdr.Version, false, d, r, dc, rc, o.Threads, workDir, total, progress, log, ct);
        }
        if (code != 0 || !File.Exists(jsonPath)) throw new InvalidOperationException("VMAF run failed: " + err);
        if (!res.VmafAvailable) o = new AnalyzeOptions { Neg = false };
        else if (o.Neg) res.NegModel = "vmaf_v0.6.1neg";

        var vm = new List<double>(); var neg = new List<double>(); var py = new List<double>(); var pu = new List<double>(); var pv = new List<double>();
        var ss = new List<double>(); var ms = new List<double>(); var cb = new List<double>(); var mo = new List<double>();
        using (var fs = File.OpenRead(jsonPath))
        using (var doc = await JsonDocument.ParseAsync(fs, cancellationToken: ct))
        {
            foreach (var fr in doc.RootElement.GetProperty("frames").EnumerateArray())
            {
                var m = fr.GetProperty("metrics");
                vm.Add(Get(m, "vmaf"));
                if (o.Neg) neg.Add(Get(m, "neg"));
                py.Add(Get(m, "psnr_y")); pu.Add(Get(m, "psnr_cb")); pv.Add(Get(m, "psnr_cr"));
                ss.Add(Get(m, "float_ssim")); ms.Add(Get(m, "float_ms_ssim")); cb.Add(GetPrefixed(m, "cambi", "cambi_enc"));
                mo.Add(GetPrefixed(m, "integer_motion2", "integer_motion2_"));
            }
        }
        res.FramesCompared = vm.Count;
        res.Vmaf = Stats.Summarize(vm);
        if (o.Neg) res.Neg = Stats.Summarize(neg);
        res.PsnrY = Stats.Summarize(py); res.PsnrCb = Stats.Summarize(pu); res.PsnrCr = Stats.Summarize(pv);
        res.PsnrYuv = (6 * res.PsnrY.Mean + res.PsnrCb.Mean + res.PsnrCr.Mean) / 8;
        res.Ssim = Stats.Summarize(ss); res.MsSsim = Stats.Summarize(ms); res.Cambi = Stats.Summarize(cb);
        if (!res.VmafAvailable) { res.Vmaf = new Summary(); vm = vm.Select(_ => double.NaN).ToList(); }
        var perFrame = new Dictionary<string, List<double>> { ["vmaf"] = vm, ["psnr_y"] = py, ["psnr_cb"] = pu, ["psnr_cr"] = pv, ["ssim"] = ss, ["ms_ssim"] = ms, ["cambi"] = cb, ["motion"] = mo };
        if (o.Neg) perFrame["neg"] = neg;
        return (res, perFrame);
    }

    static async Task<(int code, string error)> RunVmaf(string distPath, string refPath, string model, bool neg, StreamInfo d, StreamInfo r, string dc, string rc, int threads, string workDir,
        long total, Action<double, double?> progress, Action<string> log, CancellationToken ct)
    {
        var models = $"version={model}\\:name=vmaf";
        if (neg) models += "|version=vmaf_v0.6.1neg\\:name=neg";
        string cambi = "name=cambi";
        if (d.Width < r.Width) cambi += $"\\:enc_width={d.Width}\\:enc_height={d.Height}";
        cambi += $"\\:enc_bitdepth={d.BitDepth}";
        var features = $"name=psnr|name=float_ssim|name=float_ms_ssim|{cambi}";
        var lv = $"libvmaf=model='{models}':feature='{features}':n_threads={threads}:shortest=1:log_fmt=json:log_path=vmaf.json";
        var graph = $"[0:v]{dc}[d];[1:v]{rc}[r];[d][r]{lv}";
        log("libvmaf: " + graph);
        var tail = new Queue<string>();
        double? speed = null;
        int code = await Ffmpeg.RunAsync(Ffmpeg.FfmpegPath, new[] { "-hide_banner", "-nostats", "-progress", "pipe:1",
            "-i", distPath, "-i", refPath, "-filter_complex", graph, "-an", "-f", "null", "-" }, workDir,
            l =>
            {
                if (l.StartsWith("frame=") && long.TryParse(l.AsSpan(6), out var f) && total > 0)
                    progress(0.05 + 0.95 * Math.Min(1, (double)f / total), speed);
                else if (l.StartsWith("speed=") && double.TryParse(l.AsSpan(6).TrimEnd('x'), NumberStyles.Float, Inv, out var sp)) speed = sp;
            },
            l => { tail.Enqueue(l); if (tail.Count > 40) tail.Dequeue(); }, ct);
        var err = tail.FirstOrDefault(t => t.Contains("libvmaf ERROR")) ?? tail.LastOrDefault(t => t.Contains("rror")) ?? tail.LastOrDefault() ?? "";
        return (code, err.Trim());
    }

    /// <summary>libvmaf names a feature after its non-default options (cambi_encbd_8_ench_720_encw_1280): exact name first, then the prefix.</summary>
    static double GetPrefixed(JsonElement m, string exact, string prefix)
    {
        var v = Get(m, exact);
        if (!double.IsNaN(v)) return v;
        foreach (var p in m.EnumerateObject())
            if (p.Name.StartsWith(prefix, StringComparison.Ordinal) && p.Value.ValueKind == JsonValueKind.Number) return p.Value.GetDouble();
        return double.NaN;
    }

    static double Get(JsonElement m, string k) => m.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : double.NaN;
}
