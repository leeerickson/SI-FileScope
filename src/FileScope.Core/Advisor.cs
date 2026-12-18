using System.Globalization;

namespace FileScope;

public sealed class Cause
{
    public string Title { get; set; } = "";
    public string Detail { get; set; } = "";
    public string Evidence { get; set; } = "";
    public string Severity { get; set; } = "warn";   // error, warn, info
    public double? Impact { get; set; }              // VMAF points it costs the average, when it can be measured
}

public sealed class Tip
{
    public string Area { get; set; } = "";
    public string Title { get; set; } = "";
    public string Detail { get; set; } = "";
    public string? Setting { get; set; }             // the concrete option, e.g. "-g 50 -keyint_min 25"
}

public sealed class Advice
{
    public string Summary { get; set; } = "";
    public List<Cause> Causes { get; set; } = new();
    public List<Tip> Tips { get; set; } = new();
    public string? Command { get; set; }
    public string? CommandNote { get; set; }
    public string? LoudnessCommand { get; set; }
    public double? RecommendedKbps { get; set; }
    public double BitsPerPixel { get; set; }
}

/// <summary>
/// Explains what pulls the score down, from the measurements, and suggests encoder settings.
/// Every cause names the numbers it is based on; guidance values are rules of thumb and say so.
/// </summary>
public static class Advisor
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Typical bits per pixel for good-looking distribution encodes (rule of thumb, at 30 fps).</summary>
    static double GoodBpp(string codec) => codec switch
    {
        "hevc" => 0.065,
        "av1" or "vp9" => 0.055,
        "mpeg2video" => 0.22,
        "prores" or "dnxhd" or "v210" or "rawvideo" or "ffv1" => 1.0,
        _ => 0.10, // h264 and anything else
    };

    static string CodecName(string c) => c switch
    {
        "h264" => "H.264", "hevc" => "HEVC", "av1" => "AV1", "vp9" => "VP9", "mpeg2video" => "MPEG-2", "prores" => "ProRes", _ => c.ToUpperInvariant(),
    };

    public static Advice Build(Report rep, Dictionary<string, List<double>>? fr)
    {
        var a = new Advice();
        var v = rep.File.Video!;
        double fps = v.Fps > 0 ? v.Fps : 25;
        var br = rep.Bitrate;
        var frr = rep.FullRef;
        bool hasVmaf = frr is { VmafAvailable: true } && fr != null;
        string codec = v.Codec;
        bool intraOrMezz = codec is "prores" or "dnxhd" or "v210" or "rawvideo" or "ffv1" or "mjpeg";
        // the size the picture is shown at: the reference's when there is one
        var show = rep.Reference?.Video ?? v;
        double pixRate = (double)v.Width * v.Height * fps;
        a.BitsPerPixel = br != null && pixRate > 0 ? br.AverageKbps * 1000 / pixRate : 0;
        // fps scales sub-linearly: 60p needs ~1.5x the bits of 30p, not 2x
        double fpsFactor = Math.Pow(fps / 30.0, 0.6);
        double recKbps = GoodBpp(codec) * v.Width * v.Height * 30 * fpsFactor / 1000;
        a.RecommendedKbps = Math.Round(recKbps / 100) * 100;

        // per-second VMAF on the checked file's timeline
        var secV = rep.Series.Values.TryGetValue("vmaf", out var sv) ? sv : null;
        var secK = rep.Series.Values.TryGetValue("kbps", out var sk) ? sk : null;
        double mean = hasVmaf ? frr!.Vmaf.Mean : double.NaN;

        // ---- 1. freezes and black: not an encoding problem, but they drag the score down
        var events = rep.NoRef!.Freezes.Concat(rep.NoRef.Blacks).ToList();
        if (hasVmaf && events.Count > 0 && secV != null)
        {
            var bad = new HashSet<int>();
            foreach (var e in events)
                for (int s = (int)Math.Floor(e.Time); s <= (int)Math.Floor(e.Time + (e.Duration ?? 0)) && s < secV.Count; s++) bad.Add(s);
            var during = bad.Where(s => secV[s] != null).Select(s => secV[s]!.Value).ToList();
            var rest = secV.Select((x, i) => (x, i)).Where(t => t.x != null && !bad.Contains(t.i)).Select(t => t.x!.Value).ToList();
            if (during.Count > 0 && rest.Count > 0 && during.Average() < rest.Average() - 5)
            {
                a.Causes.Add(new Cause
                {
                    Severity = "error",
                    Title = "The picture freezes or goes black where the original keeps moving",
                    Detail = "This isn't compression: frames are missing or replaced. Look at the capture, playout or the edit before the encoder. Re-encoding with more bits won't fix it.",
                    Evidence = $"{events.Count} freeze/black moment(s), first at {Analyzer.Tc(events.Min(e => e.Time))}. VMAF in those seconds averages {during.Average():0.0}, against {rest.Average():0.0} elsewhere.",
                    Impact = rest.Average() - secV.Where(x => x != null).Average(x => x!.Value),
                });
            }
        }

        // ---- 2. bitrate too low for the picture size
        if (br != null && br.AverageKbps > 0 && !intraOrMezz)
        {
            double good = GoodBpp(codec) * fpsFactor / (fps / 30.0);
            double ratio = a.BitsPerPixel / good;
            bool scoreSaysSo = !hasVmaf || mean < 90;
            if (ratio < 0.6 && scoreSaysSo)
                a.Causes.Add(new Cause
                {
                    Severity = ratio < 0.35 ? "error" : "warn",
                    Title = "Not enough bitrate for this picture size",
                    Detail = $"The encoder has to throw detail away to fit. Either raise the bitrate towards about {Kbps(a.RecommendedKbps!.Value)}, use a more efficient codec (HEVC or AV1 need roughly 35 to 50% fewer bits than H.264 for the same look), or encode a smaller frame size so the bits go further.",
                    Evidence = $"{Kbps(br.AverageKbps)} average for {v.Width}×{v.Height} at {fps:0.##} fps in {CodecName(codec)} = {a.BitsPerPixel:0.000} bits per pixel. Around {good:0.000} is typical for a clean {CodecName(codec)} picture (rule of thumb).",
                });
        }

        // ---- 3. rate control: are the dips where the bitrate was capped?
        if (hasVmaf && secV != null && secK != null && br != null && br.AverageKbps > 0)
        {
            var pairs = secV.Select((x, i) => (vm: x, kb: i < secK.Count ? secK[i] : null, i)).Where(t => t.vm != null && t.kb != null && t.kb > 0).ToList();
            if (pairs.Count >= 6)
            {
                var eventSecs = new HashSet<int>(events.SelectMany(e => Enumerable.Range((int)e.Time, (int)Math.Ceiling(e.Duration ?? 0) + 1)));
                var clean = pairs.Where(p => !eventSecs.Contains(p.i)).ToList();
                if (clean.Count >= 6)
                {
                    var worst = clean.OrderBy(p => p.vm).Take(Math.Max(2, clean.Count / 10)).ToList();
                    double wv = worst.Average(p => p.vm!.Value), wk = worst.Average(p => p.kb!.Value);
                    double allV = clean.Average(p => p.vm!.Value), allK = clean.Average(p => p.kb!.Value);
                    double peakToAvg = br.PeakKbps / br.AverageKbps;
                    if (allV - wv > 6)
                    {
                        if (wk < allK * 1.15 && peakToAvg < 1.4)
                            a.Causes.Add(new Cause
                            {
                                Severity = "warn",
                                Title = "Hard scenes don't get extra bits (constant or tightly capped bitrate)",
                                Detail = "The busiest seconds score worst, but the bitrate stays flat through them. Let the encoder spend more on hard scenes: 2-pass VBR or CRF with a max rate about 1.5× the average and a buffer of about 2× the max rate. For live/CBR delivery, a bigger buffer (VBV) or a higher overall rate.",
                                Evidence = $"The worst {worst.Count} seconds average VMAF {wv:0.0} (file {allV:0.0}) at {Kbps(wk)}, the same as the {Kbps(allK)} average. The highest second is only {peakToAvg:0.00}× the average.",
                                Impact = allV - wv,
                            });
                        else if (wk >= allK * 1.15)
                            a.Causes.Add(new Cause
                            {
                                Severity = "info",
                                Title = "Some scenes are too complex for the bitrate, even with extra bits",
                                Detail = "The encoder already spends more on the worst seconds, so they are simply very detailed or fast (motion, grain, water, crowds, confetti). More overall bitrate, a slower preset, or light denoising before the encode helps most here.",
                                Evidence = $"The worst {worst.Count} seconds average VMAF {wv:0.0} (file {allV:0.0}) while using {Kbps(wk)}, {wk / allK:0.0}× the average.",
                                Impact = allV - wv,
                            });
                    }
                }
            }
        }

        // ---- 4. keyframe pulsing
        if (hasVmaf && br != null && br.KeyTimes.Count >= 3 && fr != null)
        {
            var vm = fr["vmaf"];
            int lead = Math.Max(0, -frr!.Offset);
            var after = new List<double>(); var before = new List<double>();
            foreach (var kt in br.KeyTimes.Skip(1))
            {
                int k = (int)Math.Round(kt * fps) - lead;
                if (k - 3 < 0 || k + 3 >= vm.Count) continue;
                for (int j = 0; j < 3; j++) { after.Add(vm[k + j]); before.Add(vm[k - 1 - j]); }
            }
            if (after.Count >= 6)
            {
                double diff = after.Average() - before.Average();
                if (diff > 3)
                    a.Causes.Add(new Cause
                    {
                        Severity = "warn",
                        Title = "Quality pulses at every keyframe",
                        Detail = "Keyframes look clearly better than the frames just before them, so the picture visibly 'breathes' every GOP. Use a smaller keyframe-to-P-frame quality gap: in x264/x265 lower ipratio (e.g. 1.2), enable mbtree/cutree, use a longer lookahead, and avoid very short buffers.",
                        Evidence = $"VMAF averages {after.Average():0.0} on the 3 frames after each keyframe and {before.Average():0.0} on the 3 frames before it ({diff:0.0} points).",
                    });
            }
        }

        // ---- 5. scaling
        if (rep.Reference?.Video is { } rv && (v.Width < rv.Width || v.Height < rv.Height))
        {
            double area = (double)v.Width * v.Height / (rv.Width * rv.Height);
            a.Causes.Add(new Cause
            {
                Severity = area < 0.5 ? "warn" : "info",
                Title = "Encoded at a smaller frame size than the original",
                Detail = $"Part of the score is the lower resolution itself: fine detail is lost before compression starts, and the score is measured after scaling back up to {rv.Width}×{rv.Height}. Only worth changing if the bitrate allows the full size (about {Kbps(Math.Round(GoodBpp(codec) * rv.Width * rv.Height * 30 * fpsFactor / 1000 / 100) * 100)} in {CodecName(codec)}). When downscaling, use a sharp scaler (lanczos).",
                Evidence = $"{v.Width}×{v.Height} is {area:P0} of the original's {rv.Width}×{rv.Height} pixels.",
            });
        }

        // ---- 6. banding
        if (frr != null && frr.Cambi.Max >= 5)
            a.Causes.Add(new Cause
            {
                Severity = "warn",
                Title = "Banding in smooth gradients",
                Detail = v.BitDepth <= 8
                    ? "Skies, fades and dark gradients break into steps. Encoding in 10-bit (HEVC Main10 or AV1 10-bit; H.264 High 10 has poor player support) is the biggest fix. Adaptive quantization tuned for dark areas (x264/x265 aq-mode=3) and a little grain or dither also help."
                    : "Skies, fades and dark gradients break into steps even at 10-bit: give dark, flat areas more bits (aq-mode=3), keep grain (film-grain synthesis in AV1, or tune=grain), and avoid denoising smooth areas flat.",
                Evidence = $"CAMBI reaches {frr.Cambi.Max:0.0} (5 is where banding starts to annoy), average {frr.Cambi.Mean:0.0}; encode is {v.BitDepth}-bit.",
            });

        // ---- 7. NEG gap: sharpening
        if (frr?.Neg != null && frr.Model.StartsWith("vmaf_v0") && frr.Vmaf.Mean - frr.Neg.Mean > 5)
            a.Causes.Add(new Cause
            {
                Severity = "info",
                Title = "Part of the score comes from sharpening, not detail",
                Detail = "VMAF rewards added sharpness and contrast; NEG doesn't. If a sharpen or enhancement filter runs before the encode, the real gain is smaller than VMAF suggests.",
                Evidence = $"VMAF {frr.Vmaf.Mean:0.0} vs NEG {frr.Neg.Mean:0.0}.",
            });

        // ---- 8. no reference: blocking spikes
        if (frr == null && rep.NoRef.Block is { } bl && bl.Max > bl.Mean * 1.5 && bl.Mean > 0)
            a.Causes.Add(new Cause
            {
                Severity = "info",
                Title = "Blocking rises sharply in places",
                Detail = "Some moments are much blockier than the rest of the file, which usually means the bitrate ran out on hard scenes. Add the original to measure how much it costs.",
                Evidence = $"Blockiness peaks at {bl.Max:0.0} against a {bl.Mean:0.0} file average.",
            });

        a.Causes = a.Causes.OrderBy(c => c.Severity switch { "error" => 0, "warn" => 1, _ => 2 }).ThenByDescending(c => c.Impact ?? 0).ToList();

        // ---- summary line
        if (hasVmaf)
            a.Summary = a.Causes.Count == 0
                ? (mean >= 90 ? $"Nothing is holding this encode back: VMAF {mean:0.0} is close to the original." : $"VMAF {mean:0.0}, with no single clear cause: the bitrate, preset and source detail all play a part.")
                : $"VMAF {mean:0.0}. Biggest factor: {a.Causes[0].Title.ToLowerInvariant()}.";
        else
            a.Summary = a.Causes.Count == 0 ? "No clear encoding problem in this file. Add the original to measure quality loss." : $"Biggest factor: {a.Causes[0].Title.ToLowerInvariant()}.";

        BuildTips(rep, a, fps, codec, show, intraOrMezz);
        return a;
    }

    static void BuildTips(Report rep, Advice a, double fps, string codec, StreamInfo show, bool intraOrMezz)
    {
        var v = rep.File.Video!;
        var T = a.Tips;
        int gop = (int)Math.Round(fps * 2);
        string cn = CodecName(codec);
        bool hevc = codec == "hevc", av1 = codec == "av1";
        double rec = a.RecommendedKbps ?? 0;
        var br = rep.Bitrate;

        if (!intraOrMezz)
        {
            T.Add(new Tip { Area = "Bitrate", Title = $"Aim for about {Kbps(rec)} for {v.Width}×{v.Height} at {fps:0.##} fps in {cn}",
                Detail = $"A rule-of-thumb target for clean distribution video (about {GoodBpp(codec):0.00} bits per pixel at 30 fps). This file has {Kbps(br?.AverageKbps ?? 0)}. Talking heads and graphics need less, sport and grain more: let the score guide you.",
                Setting = av1 ? $"-b:v {Kbps0(rec)}" : $"-b:v {Kbps0(rec)} -maxrate {Kbps0(rec * 1.5)} -bufsize {Kbps0(rec * 3)}" });
            T.Add(new Tip { Area = "Rate control", Title = "Files: 2-pass VBR or CRF with a cap. Live: CBR with a real buffer",
                Detail = "For files, constant quality (CRF) with a max rate keeps easy scenes small and gives hard scenes more. For live streaming, CBR with a buffer of 1 to 2 seconds of bitrate, not less.",
                Setting = hevc ? "-crf 22 -maxrate … -bufsize …" : av1 ? "-crf 30 (SVT-AV1) or -b:v … -pass 1/2" : "-crf 20 -maxrate … -bufsize …" });
            T.Add(new Tip { Area = "Speed", Title = "Use a slower preset when time allows",
                Detail = "Slower presets find better ways to spend the same bits. 'slow' gives most of the gain of 'veryslow' at a fraction of the time; 'veryfast' or hardware encoders (NVENC, QSV) need 20 to 40% more bitrate for the same look.",
                Setting = av1 ? "-preset 6 (SVT-AV1; lower is slower and better)" : "-preset slow" });
            T.Add(new Tip { Area = "GOP", Title = $"Keyframe every 2 seconds ({gop} frames), scene cuts on",
                Detail = br != null && br.Keyframes > 0 ? $"This file has keyframes every {br.AvgGopSeconds:0.0#} s on average. 2 s suits streaming (HLS/DASH segments, fast joining). For files that only play locally, longer GOPs save bits." : "2 s suits streaming segments and fast channel joining.",
                Setting = hevc ? $"-x265-params keyint={gop}:min-keyint={gop / 2}" : av1 ? $"-g {gop}" : $"-g {gop} -keyint_min {gop / 2}" });
            T.Add(new Tip { Area = "Detail", Title = "Adaptive quantization for dark scenes and gradients",
                Detail = "Gives flat and dark areas more bits so they don't band or block. Mode 3 is a safe default for most live-action content.",
                Setting = hevc ? "-x265-params aq-mode=3" : av1 ? "-svtav1-params enable-variance-boost=1" : "-aq-mode 3 (or -x264-params aq-mode=3)" });
            T.Add(new Tip { Area = "Bit depth", Title = v.BitDepth <= 8 ? "Encode 10-bit when the player supports it" : "Keep the 10-bit encode",
                Detail = "10-bit removes most banding at the same bitrate and even compresses slightly better. HEVC Main10 and AV1 are widely supported; H.264 10-bit is not.",
                Setting = "-pix_fmt yuv420p10le (HEVC/AV1)" });
        }
        if (rep.Reference?.Video is { } rv && (v.Width != rv.Width || v.Height != rv.Height))
            T.Add(new Tip { Area = "Scaling", Title = "Scale with lanczos, once",
                Detail = "Every resize softens the picture a little. Do it in one step from the master, with a sharp scaler.",
                Setting = $"-vf scale={v.Width}:{v.Height}:flags=lanczos" });
        if (rep.NoRef!.Tff + rep.NoRef.Bff > rep.NoRef.Progressive || v.IsInterlaced)
            T.Add(new Tip { Area = "Interlace", Title = "Deinterlace before encoding for the web",
                Detail = "Interlaced pictures waste bits on combing and look jagged on computers and phones. bwdif keeps motion smooth; send_field doubles the frame rate (50i to 50p).",
                Setting = "-vf bwdif=mode=send_field" });
        var nr = rep.NoRef;
        if (nr.OutOfRangeFramesPct > 1 && v.ColorRange != "pc")
            T.Add(new Tip { Area = "Levels", Title = "Keep levels inside 16 to 235 for broadcast",
                Detail = "Out-of-range whites and blacks get clipped by broadcast chains and some players. Fix it in the grade, or clamp it on the way out.",
                Setting = "-vf \"scale=out_range=tv\" or a legaliser in the edit" });
        if (string.IsNullOrEmpty(v.ColorPrimaries) || v.ColorPrimaries == "unknown")
            T.Add(new Tip { Area = "Color", Title = "Tag the colors",
                Detail = "Untagged files leave players to guess, and the guess can shift colors (BT.601 vs BT.709).",
                Setting = "-color_primaries bt709 -color_trc bt709 -colorspace bt709 -color_range tv" });
        var au = rep.Audio.FirstOrDefault();
        if (au is { TargetLufs: double tl, Integrated: double il } && Math.Abs(il - tl) > 1 && il > -70)
        {
            var tp = au.MaxTruePeak ?? -1;
            a.LoudnessCommand = $"-af loudnorm=I={tl.ToString("0", Inv)}:TP={tp.ToString("0", Inv)}:LRA=11";
            T.Add(new Tip { Area = "Loudness", Title = $"Normalize the audio to {tl:0} LUFS",
                Detail = $"The audio measures {il:0.0} LUFS. FFmpeg's loudnorm fixes it in one pass; for the most accurate result run it twice, feeding the first pass's measurements into the second.",
                Setting = a.LoudnessCommand });
        }

        // ---- a ready-to-run command for this file
        if (intraOrMezz) { a.CommandNote = "This file is a mezzanine/intra format, so there's no distribution encode to tune."; return; }
        string input = rep.Reference != null ? Quote(rep.Reference.Name) : Quote(rep.File.Name);
        string outName = Quote(Path.GetFileNameWithoutExtension(rep.File.Name) + "-better" + (av1 ? ".mkv" : ".mp4"));
        var vf = new List<string>();
        if (rep.Reference?.Video is { IsInterlaced: true } || (rep.Reference == null && v.IsInterlaced)) vf.Add("bwdif=mode=send_frame");
        if (rep.Reference?.Video is { } r2 && (r2.Width != v.Width || r2.Height != v.Height)) vf.Add($"scale={v.Width}:{v.Height}:flags=lanczos");
        string vfs = vf.Count > 0 ? $" -vf \"{string.Join(",", vf)}\"" : "";
        string video = hevc
            ? $"-c:v libx265 -preset slow -crf 22 -pix_fmt yuv420p10le -x265-params \"vbv-maxrate={Kbps0n(rec * 1.5)}:vbv-bufsize={Kbps0n(rec * 3)}:keyint={gop}:min-keyint={gop / 2}:aq-mode=3\" -tag:v hvc1"
            : av1
            ? $"-c:v libsvtav1 -preset 6 -crf 30 -pix_fmt yuv420p10le -g {gop} -svtav1-params \"tune=0:enable-variance-boost=1\""
            : $"-c:v libx264 -preset slow -crf 20 -maxrate {Kbps0(rec * 1.5)} -bufsize {Kbps0(rec * 3)} -g {gop} -keyint_min {gop / 2} -profile:v high -pix_fmt yuv420p -aq-mode 3";
        string tags = "-color_primaries bt709 -color_trc bt709 -colorspace bt709";
        if (show.IsHdr) tags = "-color_primaries bt2020 -color_trc " + show.ColorTransfer + " -colorspace bt2020nc";
        string audio = rep.File.Audio.Count == 0 ? "-an" : "-c:a aac -b:a 192k" + (a.LoudnessCommand != null ? " " + a.LoudnessCommand : "");
        a.Command = $"ffmpeg -i {input}{vfs} {video} {tags} {audio} -movflags +faststart {outName}";
        a.CommandNote = (rep.Reference != null ? "Starts from the original. " : "Starts from this file (an original would be better: re-encoding an encode loses more). ") +
            $"Same codec and frame size as the checked file, constant quality with a cap at {Kbps(rec * 1.5)}. Lower the CRF number for higher quality, then run SI FileScope again to compare.";
    }

    static string Kbps(double k) => k >= 1000 ? (k / 1000).ToString("0.0", Inv) + " Mb/s" : Math.Round(k).ToString(Inv) + " kb/s";
    static string Kbps0(double k) => k >= 1000 ? (Math.Round(k / 100) / 10).ToString("0.#", Inv) + "M" : Math.Round(k).ToString(Inv) + "k";
    static string Kbps0n(double k) => Math.Round(k).ToString(Inv);
    static string Quote(string s) => s.Contains(' ') ? "\"" + s + "\"" : s;
}
