using System.Globalization;

namespace FileScope;

/// <summary>
/// Close look at one low-scoring frame: an error heat map against the original, a 1:1 crop of the area
/// with the most error, every metric at that frame, and plain reasons for the low score.
/// </summary>
public static class Inspector
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    const int GW = 16, GH = 9;   // error grid

    public sealed record Context(Report Rep, Dictionary<string, List<double>> Fr, NoReference.VideoFrames Vf, List<double> Kbps, string OutDir);

    /// <summary>i = compared-frame index (into the per-frame lists).</summary>
    public static async Task InspectAsync(Moment m, int i, Context c, CancellationToken ct)
    {
        var rep = c.Rep; var fr = c.Fr;
        var r = rep.Reference!.Video!; var d = rep.File.Video!;
        double fps = d.Fps > 0 ? d.Fps : 25;
        int distLead = Math.Max(0, -rep.FullRef!.Offset), refLead = Math.Max(0, rep.FullRef.Offset);
        double tr = (i + refLead) / fps, td = (i + distLead) / fps;
        string tag = $"{m.Kind}-{i}";

        // ---- error heat map + 16x9 grid of mean absolute luma difference
        var grid = Path.Combine(c.OutDir, tag + ".grid");
        var heat = tag + "-heat.jpg";
        string di = d.IsInterlaced ? "bwdif=mode=send_frame," : "", ri = r.IsInterlaced ? "bwdif=mode=send_frame," : "";
        var g = $"[1:v]{di}scale={r.Width}:{r.Height}:flags=bicubic,format=yuv444p[d];[0:v]{ri}format=yuv444p[r];" +
                $"[r][d]blend=all_mode=difference,extractplanes=y,split[a][b];[a]scale={GW}:{GH}:flags=area,format=gray[g];" +
                $"[b]lutyuv=y='min(val*6\\,255)',format=gbrp,pseudocolor=preset=turbo,scale='min(960,iw)':-2[h]";
        await Ffmpeg.RunAsync(Ffmpeg.FfmpegPath, new[] { "-hide_banner", "-v", "error", "-ss", T(tr), "-i", rep.Reference.Path, "-ss", T(td), "-i", rep.File.Path,
            "-filter_complex", g, "-map", "[g]", "-frames:v", "1", "-f", "rawvideo", "-y", grid,
            "-map", "[h]", "-frames:v", "1", "-q:v", "3", "-y", Path.Combine(c.OutDir, heat) }, null, null, null, ct);
        if (File.Exists(Path.Combine(c.OutDir, heat))) m.Heat = heat;
        if (File.Exists(grid))
        {
            var cells = File.ReadAllBytes(grid);
            File.Delete(grid);
            if (cells.Length >= GW * GH)
            {
                int best = 0; double sum = 0;
                for (int k = 0; k < GW * GH; k++) { sum += cells[k]; if (cells[k] > cells[best]) best = k; }
                double avg = sum / (GW * GH);
                m.Concentration = avg > 0 ? cells[best] / avg : null;
                int cx = best % GW, cy = best / GW;
                m.Region = (cy < 3 ? "top" : cy < 6 ? "middle" : "bottom") + "-" + (cx < 5 ? "left" : cx < 11 ? "centre" : "right");
                if (m.Region == "middle-centre") m.Region = "centre";
                // 1:1 crop around that cell: a quarter of the picture each way
                int w = r.Width / 4 / 2 * 2, h = r.Height / 4 / 2 * 2;
                int x = Math.Clamp((int)((cx + 0.5) * r.Width / GW) - w / 2, 0, r.Width - w) / 2 * 2;
                int y = Math.Clamp((int)((cy + 0.5) * r.Height / GH) - h / 2, 0, r.Height - h) / 2 * 2;
                int zoom = Math.Max(1, 1280 / (2 * w));
                var crop = tag + "-crop.png";
                var cg = $"[1:v]{di}scale={r.Width}:{r.Height}:flags=bicubic,crop={w}:{h}:{x}:{y}[d];[0:v]{ri}crop={w}:{h}:{x}:{y}[r];" +
                         $"[r][d]hstack" + (zoom > 1 ? $",scale=iw*{zoom}:ih*{zoom}:flags=neighbor" : "");
                await Ffmpeg.RunAsync(Ffmpeg.FfmpegPath, new[] { "-hide_banner", "-v", "error", "-ss", T(tr), "-i", rep.Reference.Path, "-ss", T(td), "-i", rep.File.Path,
                    "-filter_complex", cg, "-frames:v", "1", "-y", Path.Combine(c.OutDir, crop) }, null, null, null, ct);
                if (File.Exists(Path.Combine(c.OutDir, crop))) m.Crop = crop;
                m.Metrics["crop_x"] = x; m.Metrics["crop_y"] = y; m.Metrics["crop_w"] = w; m.Metrics["crop_h"] = h; m.Metrics["crop_zoom"] = zoom;
            }
        }

        // ---- metrics at this frame
        double V(string k) => fr.TryGetValue(k, out var l) && i < l.Count ? l[i] : double.NaN;
        double Avg(string k) => fr.TryGetValue(k, out var l) ? l.Where(x => !double.IsNaN(x)).DefaultIfEmpty(double.NaN).Average() : double.NaN;
        int file = i + distLead;
        int sec = (int)(file / fps);
        double kb = sec < c.Kbps.Count ? c.Kbps[sec] : double.NaN;
        double kbAvg = rep.Bitrate?.AverageKbps ?? double.NaN;
        var samp = c.Vf.Samples.Count > 0 ? c.Vf.Samples.MinBy(s => Math.Abs(s.frame - file)) : default;
        double scale = d.BitDepth > 8 ? Math.Pow(2, d.BitDepth - 8) : 1;
        double yavg = file < c.Vf.YAvg.Count ? c.Vf.YAvg[file] / scale : double.NaN;
        var keys = rep.Bitrate?.KeyTimes ?? new();
        double tFile = file / fps;
        double lastKey = keys.Where(k => k <= tFile + 0.5 / fps).DefaultIfEmpty(double.NaN).Max();
        double nextKey = keys.Where(k => k > tFile + 0.5 / fps).DefaultIfEmpty(double.NaN).Min();
        int sinceKey = double.IsNaN(lastKey) ? -1 : (int)Math.Round((tFile - lastKey) * fps);
        int gopLen = double.IsNaN(lastKey) || double.IsNaN(nextKey) ? -1 : (int)Math.Round((nextKey - lastKey) * fps);
        var M = m.Metrics;
        M["vmaf"] = N(V("vmaf")); M["vmaf_file_mean"] = N(Avg("vmaf"));
        if (fr.ContainsKey("neg")) M["neg"] = N(V("neg"));
        M["psnr_y"] = N(V("psnr_y")); M["psnr_cb"] = N(V("psnr_cb")); M["psnr_cr"] = N(V("psnr_cr")); M["psnr_y_file_mean"] = N(Avg("psnr_y"));
        M["ssim"] = N(V("ssim")); M["ms_ssim"] = N(V("ms_ssim")); M["cambi"] = N(V("cambi"));
        M["motion"] = N(V("motion")); M["motion_file_mean"] = N(Avg("motion"));
        M["kbps_this_second"] = N(kb); M["kbps_file_mean"] = N(kbAvg);
        if (samp != default) { M["block"] = N(samp.block); M["blur"] = N(samp.blur); }
        if (rep.NoRef?.Block != null) M["block_file_mean"] = rep.NoRef.Block.Mean;
        if (rep.NoRef?.Blur != null) M["blur_file_mean"] = rep.NoRef.Blur.Mean;
        M["luma_avg"] = N(yavg);
        if (sinceKey >= 0) M["frames_since_keyframe"] = sinceKey;
        if (gopLen > 0) M["gop_frames"] = gopLen;
        if (m.Concentration is double conc) M["error_concentration"] = conc;

        // ---- reasons, most specific first, each with its numbers
        var W = m.Why;
        var ev = rep.NoRef!.Freezes.Concat(rep.NoRef.Blacks).FirstOrDefault(e => tFile >= e.Time - 0.05 && tFile <= e.Time + (e.Duration ?? 0) + 0.05);
        if (ev != null)
        {
            W.Add($"{(ev.Kind == "black" ? "This file is black here" : "This file is frozen here")} ({ev.Text.ToLowerInvariant()} from {Analyzer.Tc(ev.Time)}) while the original keeps moving: missing or repeated frames, not compression. That explains the score on its own.");
            return;
        }
        double mot = V("motion"), motAvg = Avg("motion");
        if (!double.IsNaN(mot) && !double.IsNaN(motAvg) && motAvg > 0.1)
        {
            if (mot > 3 * motAvg && mot > 8) W.Add($"Scene change or a sudden big move: motion {mot:0.0} against a {motAvg:0.0} file average. Encoders often have too few bits for the first frames after a cut.");
            else if (mot > 1.5 * motAvg) W.Add($"Fast motion: {mot:0.0} against a {motAvg:0.0} average. Motion needs more bits to keep detail.");
        }
        if (m.Concentration is double cn && m.Region != null)
        {
            if (cn > 3) W.Add($"The loss is concentrated in the {m.Region} of the picture (that area has {cn:0.0}× the average error): usually fine text, graphics, a fast object or a detailed texture there. See the 1:1 crop.");
            else if (ev == null) W.Add($"The loss is spread over the whole picture (worst area only {cn:0.0}× the average): a frame-wide loss of detail, not one object.");
        }
        if (!double.IsNaN(kb) && kbAvg > 0 && ev == null)
        {
            var peakToAvg = rep.Bitrate!.PeakKbps / kbAvg;
            if (kb <= kbAvg * 1.1 && peakToAvg < 1.4) W.Add($"The encoder didn't spend extra here: {Kb(kb)} this second, {Kb(kbAvg)} average, and the whole file never goes above {peakToAvg:0.00}× the average. A constant or tightly capped bitrate.");
            else if (kb >= kbAvg * 1.3) W.Add($"The encoder already spent {kb / kbAvg:0.0}× the average bitrate this second ({Kb(kb)}) and it still wasn't enough for this content.");
            else if (kb < kbAvg * 0.7) W.Add($"Bitrate dropped to {Kb(kb)} this second ({kb / kbAvg:0.0}× the average) just when quality fell.");
        }
        if (sinceKey == 0) W.Add("This is a keyframe that came out poorly: keyframes are coded without reference to other frames, so a starved keyframe affects the frames that follow it too.");
        else if (gopLen > 0 && sinceKey > 0.8 * gopLen) W.Add($"Late in the GOP ({sinceKey} of {gopLen} frames since the last keyframe): prediction errors build up until the next keyframe.");
        double bk = samp != default ? samp.block : double.NaN, bkAvg = rep.NoRef.Block?.Mean ?? double.NaN;
        if (!double.IsNaN(bk) && bkAvg > 0 && bk > bkAvg * 1.3) W.Add($"Visible blocking: blockiness {bk:0.0} against {bkAvg:0.0} for the file.");
        double bu = samp != default ? samp.blur : double.NaN, buAvg = rep.NoRef.Blur?.Mean ?? double.NaN;
        if (!double.IsNaN(bu) && buAvg > 0 && bu > buAvg * 1.15) W.Add($"Softer than the rest of the file: blur {bu:0.00} against {buAvg:0.00}. Detail has been smoothed away (deblocking or low bitrate).");
        double py = V("psnr_y"), pcb = V("psnr_cb"), pcr = V("psnr_cr");
        if (!double.IsNaN(py) && Math.Min(pcb, pcr) < py - 1) W.Add($"Colour detail suffers more than brightness: chroma PSNR {Math.Min(pcb, pcr):0.0} dB vs luma {py:0.0} dB (usually chroma is higher). Look for colour smearing or chroma blocking.");
        double ssim = V("ssim");
        if (ssim > 0.97 && V("vmaf") < (Avg("vmaf") - 10) && ev == null) W.Add($"Structure is intact (SSIM {ssim:0.000}) but fine detail and contrast are lost, which VMAF penalises: typical of a smoothed or slightly soft picture.");
        if (V("cambi") >= 5) W.Add($"Banding: CAMBI {V("cambi"):0.0} on this frame (5 is where it starts to annoy). Smooth gradients break into steps.");
        if (!double.IsNaN(yavg) && yavg < 50) W.Add($"Dark scene (average luma {yavg:0} on a 16 to 235 scale). Encoders tend to under-spend in dark areas: adaptive quantization (aq-mode 3) helps.");
        if (W.Count == 0) W.Add("No single cause stands out: the frame is generally more detailed than the bitrate allows.");
    }

    static double? N(double d) => double.IsNaN(d) || double.IsInfinity(d) ? null : d;
    static string T(double t) => Math.Max(0, t).ToString("0.###", Inv);
    static string Kb(double k) => k >= 1000 ? (k / 1000).ToString("0.0", Inv) + " Mb/s" : Math.Round(k).ToString(Inv) + " kb/s";
}
