#!/usr/bin/env python3
"""
Accuracy check for SI FileScope: every measurement against an independent answer.

Builds short test clips whose correct results are known (or computed here from the decoded pixels and samples),
runs sifilescope on them and compares. Independent references:
  * PSNR Y/Cb/Cr: computed here in numpy from the raw decoded frames.
  * SSIM: computed here in numpy (Wang et al. 2004, 11x11 Gaussian, sigma 1.5, with libvmaf's down-scaling).
  * VMAF, MS-SSIM, CAMBI: a plain, separate libvmaf run through FFmpeg (the reference implementation), compared
    with what FileScope reports after its own alignment, format conversion, parsing and pooling.
  * Self-comparison: a file against itself must give VMAF ~100 and the PSNR ceiling.
  * Alignment: encodes shifted by known frame counts in both directions.
  * Loudness: EBU Tech 3341 test signal (stereo 1 kHz sine at -23 dBFS = -23.0 LUFS); true peak of a known sine.
  * Levels: a picture with an exact share of pixels below legal black.
  * Freeze and black: inserted at known times and lengths.
  * Bitrate and GOP: totals from the packet sizes, and a fixed GOP of known length.
  * Scan: a real interlaced (TFF) encode must be flagged, a progressive one must not.
  * Model choice: 50 fps picks the HFR model.
  * Report consistency: per-moment numbers equal the per-frame CSV and per-second series; bits per pixel arithmetic.

Usage: tools/accuracy-test.py [path/to/sifilescope]  (FILESCOPE_FFMPEG / FILESCOPE_FFPROBE or ffmpeg with libvmaf on PATH)
Exit code 0 when every check passes.
"""
import csv, json, math, os, subprocess, sys, tempfile
import numpy as np

CLI = sys.argv[1] if len(sys.argv) > 1 else "src/FileScope.Cli/bin/Release/net8.0/sifilescope"
FF = os.environ.get("FILESCOPE_FFMPEG", "ffmpeg")
FP = os.environ.get("FILESCOPE_FFPROBE", "ffprobe")
W = tempfile.mkdtemp(prefix="fs-acc-")
W_, H_, FPS, SECS = 1280, 720, 25, 4
results = []


def ff(*args):
    subprocess.run([FF, "-v", "error", "-y", *args], check=True)


def check(name, measured, expected, tol, unit=""):
    ok = measured is not None and expected is not None and abs(measured - expected) <= tol
    results.append((ok, name, measured, expected, tol, unit))
    m = "–" if measured is None else f"{measured:.4f}"
    e = "–" if expected is None else f"{expected:.4f}"
    print(f"{'PASS' if ok else 'FAIL'}  {name}: measured {m}{unit}, expected {e}{unit} (±{tol}{unit})", flush=True)
    return ok


def check_true(name, cond, detail=""):
    results.append((bool(cond), name, None, None, None, ""))
    print(f"{'PASS' if cond else 'FAIL'}  {name}{(': ' + detail) if detail else ''}", flush=True)


def analyze(test, ref=None, *extra):
    out = os.path.join(W, "rep-" + os.path.basename(test).split(".")[0] + ("-" + os.path.basename(ref).split(".")[0] if ref else ""))
    cmd = [CLI, test] + (["--ref", ref] if ref else []) + ["--out", out, "--no-gpu", *extra]
    p = subprocess.run(cmd, capture_output=True, text=True)
    if p.returncode not in (0, 1):
        print(p.stdout[-2000:], p.stderr[-2000:])
        raise SystemExit(f"sifilescope failed on {test}")
    rep = json.load(open(os.path.join(out, "report.json")))
    rows = list(csv.DictReader(open(os.path.join(out, "frames.csv"))))
    return rep, rows, out


def raw_frames(path, pix="yuv420p", w=W_, h=H_):
    data = subprocess.run([FF, "-v", "error", "-i", path, "-f", "rawvideo", "-pix_fmt", pix, "-"], capture_output=True, check=True).stdout
    fs = w * h * 3 // 2
    n = len(data) // fs
    a = np.frombuffer(data[: n * fs], dtype=np.uint8).reshape(n, fs)
    y = a[:, : w * h].reshape(n, h, w)
    u = a[:, w * h : w * h + w * h // 4].reshape(n, h // 2, w // 2)
    v = a[:, w * h + w * h // 4 :].reshape(n, h // 2, w // 2)
    return y, u, v


def psnr_planes(a, b, peak=255.0):
    out = []
    for i in range(len(a)):
        mse = np.mean((a[i].astype(np.float64) - b[i].astype(np.float64)) ** 2)
        out.append(10 * math.log10(peak * peak / mse) if mse > 0 else float("inf"))
    return out


def gauss_1d(n=11, s=1.5):
    x = np.arange(n) - n // 2
    g = np.exp(-(x * x) / (2 * s * s))
    return g / g.sum()


def filt(img, k):
    # separable 'valid' filter, as in the reference SSIM code
    t = np.apply_along_axis(lambda r: np.convolve(r, k, mode="valid"), 1, img)
    return np.apply_along_axis(lambda c: np.convolve(c, k, mode="valid"), 0, t)


def ssim_frame(x, y):
    """SSIM as libvmaf's float_ssim computes it: down-scale by round(min(w,h)/256) with a box filter, then Wang 2004."""
    x = x.astype(np.float64); y = y.astype(np.float64)
    f = max(1, round(min(x.shape) / 256))
    if f > 1:
        box = np.ones(f) / f
        x = filt(x, box)[::f, ::f]; y = filt(y, box)[::f, ::f]
    g = gauss_1d()
    C1, C2 = (0.01 * 255) ** 2, (0.03 * 255) ** 2
    mx, my = filt(x, g), filt(y, g)
    sxx = filt(x * x, g) - mx * mx; syy = filt(y * y, g) - my * my; sxy = filt(x * y, g) - mx * my
    s = ((2 * mx * my + C1) * (2 * sxy + C2)) / ((mx * mx + my * my + C1) * (sxx + syy + C2))
    return float(s.mean())


def plain_vmaf(dist, ref, model="vmaf_v1.0.16_3d0h", scale_to=None):
    """The reference run: libvmaf on the two files, written the way the VMAF docs show it, no FileScope code involved."""
    log = os.path.join(W, "plain-" + os.path.basename(dist) + ".json")
    sc = f",scale={scale_to}:flags=bicubic" if scale_to else ""
    ff("-i", dist, "-i", ref, "-lavfi",
       f"[0:v]settb=AVTB,setpts=PTS-STARTPTS{sc},format=yuv420p10le[d];[1:v]settb=AVTB,setpts=PTS-STARTPTS,format=yuv420p10le[r];"
       f"[d][r]libvmaf=model=version={model}:feature='name=float_ms_ssim':log_fmt=json:log_path={log}:n_threads=4",
       "-f", "null", "-")
    j = json.load(open(log))
    pm = j["pooled_metrics"]
    return {"vmaf": pm["vmaf"]["mean"], "ms_ssim": pm["float_ms_ssim"]["mean"], "frames": [f["metrics"]["vmaf"] for f in j["frames"]]}


def native_cambi(path):
    """CAMBI (no-reference) of a file at its own size and bit depth, libvmaf defaults. FileScope reaches the same
    number on the upscaled 10-bit comparison by telling CAMBI the encode's real size and depth (enc_width/height/bitdepth).
    Note: VMAF v1 models also compute an internal CAMBI with their own settings (cambi_hrs_1080_cmxv_17_vlt_0.06);
    that one is a model input, not the banding figure reported."""
    log = os.path.join(W, "cambi-" + os.path.basename(path) + ".json")
    ff("-i", path, "-i", path, "-lavfi", f"[0:v][1:v]libvmaf=model=version=vmaf_v0.6.1:feature='name=cambi':log_fmt=json:log_path={log}:n_threads=4", "-f", "null", "-")
    return json.load(open(log))["pooled_metrics"]["cambi"]["mean"]


print(f"Working in {W}\n", flush=True)

# ------------------------------------------------------------------------------------------------ clips
ref = os.path.join(W, "ref.mkv")              # lossless master, progressive, with EBU 3341 test tone
ff("-f", "lavfi", "-i", f"testsrc2=s={W_}x{H_}:r={FPS}:d={SECS}",
   "-f", "lavfi", "-i", f"aevalsrc=0.0707946*sin(2*PI*1000*t)|0.0707946*sin(2*PI*1000*t):s=48000:d={SECS}",
   "-c:v", "ffv1", "-pix_fmt", "yuv420p", "-c:a", "pcm_s24le", ref)
dist = os.path.join(W, "dist.mp4")            # lossy encode, same size and timeline, fixed 1 s GOP, CBR
ff("-i", ref, "-c:v", "libx264", "-preset", "fast", "-b:v", "1200k", "-minrate", "1200k", "-maxrate", "1200k", "-bufsize", "1200k",
   "-x264-params", "nal-hrd=cbr", "-g", "25", "-keyint_min", "25", "-sc_threshold", "0", "-pix_fmt", "yuv420p", "-c:a", "copy", dist)

# ------------------------------------------------------------------------------------------------ 1. full reference
print("== Full-reference metrics (same size, no offset)")
rep, rows, out = analyze(dist, ref)
fr = rep["fullRef"]
check("alignment offset", fr["offset"], 0, 0)
check("frames compared", fr["framesCompared"], FPS * SECS, 0)
ry, ru, rv = raw_frames(ref); dy, du, dv = raw_frames(dist)
n = min(len(ry), len(dy))
py, pu, pv = psnr_planes(dy[:n], ry[:n]), psnr_planes(du[:n], ru[:n]), psnr_planes(dv[:n], rv[:n])
# FileScope compares at 10-bit (8-bit values x4); libvmaf's PSNR peak at 10 bits is 1023, so it reads
# 20*log10(1023/1020) = 0.0255 dB above the 8-bit figure. Expected values include that offset.
k10 = 20 * math.log10(1023 / 1020)
check("PSNR-Y mean vs numpy", fr["psnrY"]["mean"], float(np.mean(py)) + k10, 0.02, " dB")
check("PSNR-Cb mean vs numpy", fr["psnrCb"]["mean"], float(np.mean(pu)) + k10, 0.02, " dB")
check("PSNR-Cr mean vs numpy", fr["psnrCr"]["mean"], float(np.mean(pv)) + k10, 0.02, " dB")
check("PSNR-Y minimum vs numpy", fr["psnrY"]["min"], float(np.min(py)) + k10, 0.02, " dB")
csv_py = [float(r["psnr_y"]) for r in rows if r.get("psnr_y")]
check("PSNR-Y per frame (CSV) vs numpy, worst frame error", max(abs(a - (b + k10)) for a, b in zip(csv_py, py)), 0, 0.03, " dB")
sub = list(range(0, n, 10))
ss = [ssim_frame(dy[i], ry[i]) for i in sub]
csv_ss = [float(rows[i]["ssim"]) for i in sub]
check("SSIM vs numpy (every 10th frame, mean)", float(np.mean(csv_ss)), float(np.mean(ss)), 0.002)
plain = plain_vmaf(dist, ref)
check("VMAF mean vs plain libvmaf run", fr["vmaf"]["mean"], plain["vmaf"], 0.01)
check("VMAF per frame (CSV) vs plain run, worst frame error", max(abs(float(r["vmaf"]) - p) for r, p in zip(rows, plain["frames"])), 0, 0.01)
check("MS-SSIM mean vs plain libvmaf run", fr["msSsim"]["mean"], plain["ms_ssim"], 0.0005)
check("CAMBI mean vs plain libvmaf CAMBI on the 8-bit encode", fr["cambi"]["mean"], native_cambi(dist), 0.01)
vm = [float(r["vmaf"]) for r in rows]
check("VMAF harmonic mean (libvmaf definition)", fr["vmaf"]["harmonicMean"], len(vm) / sum(1 / (v + 1) for v in vm) - 1, 0.01)
check("VMAF 5th percentile", fr["vmaf"]["p5"], float(np.percentile(vm, 5)), 0.2)

# bitrate and GOP of the same encode
print("== Bitrate and GOP")
pk = subprocess.run([FP, "-v", "error", "-select_streams", "v:0", "-show_entries", "packet=size,flags", "-of", "csv=p=0", dist],
                    capture_output=True, text=True, check=True).stdout.split()
sizes = [int(l.split(",")[0]) for l in pk]
keys = sum(1 for l in pk if "K" in l.split(",")[1])
check("average video bitrate vs packet total", rep["bitrate"]["averageKbps"], sum(sizes) * 8 / SECS / 1000, 1.0, " kb/s")
check("average video bitrate vs CBR target 1200 (x264 overshoots a little on 4 s)", rep["bitrate"]["averageKbps"], 1200, 120, " kb/s")
check("keyframes counted", rep["bitrate"]["keyframes"], keys, 0)
check("GOP length (fixed 25 frames)", rep["bitrate"]["avgGopSeconds"], 1.0, 0.001, " s")
check_true("GOP reported as fixed", rep["bitrate"]["fixedGop"])
bpp = rep["bitrate"]["averageKbps"] * 1000 / (W_ * H_ * FPS)
check("bits per pixel arithmetic", rep["advice"]["bitsPerPixel"], bpp, 0.0005)

# loudness of the EBU Tech 3341 tone (audio copied unchanged into the encode)
print("== Loudness (EBU Tech 3341 test 1: stereo 1 kHz at -23 dBFS)")
a = rep["audio"][0]
check("integrated loudness", a["integrated"], -23.0, 0.1, " LUFS")
check("true peak", a["truePeak"], -23.0, 0.3, " dBTP")
check("loudness range of a steady tone", a["lra"], 0.0, 0.5, " LU")

# report consistency: per-moment numbers vs CSV and series
print("== Report consistency")
fps = rep["file"]["video"]["fps"]
for m in [m for m in rep["moments"] if m["kind"] == "vmaf"][:3]:
    f = m["frame"]
    check(f"moment at frame {f}: VMAF equals CSV", m["metrics"]["vmaf"], float(rows[f]["vmaf"]), 0.0001)
    sec = int(f / fps)
    check(f"moment at frame {f}: bitrate equals that second's series value", m["metrics"]["kbps_this_second"], rep["series"]["values"]["kbps"][sec], 0.01)
    check(f"moment at frame {f}: file-mean VMAF equals summary", m["metrics"]["vmaf_file_mean"], fr["vmaf"]["mean"], 0.001)

# ------------------------------------------------------------------------------------------------ 1b. scaled encode
print("== Full-reference metrics, 720p encode of a 1080p master (scaling path)")
ref1080 = os.path.join(W, "ref1080.mkv")
ff("-f", "lavfi", "-i", "testsrc2=s=1920x1080:r=25:d=3", "-c:v", "ffv1", "-pix_fmt", "yuv420p", ref1080)
d720 = os.path.join(W, "d720.mp4")
ff("-i", ref1080, "-vf", "scale=1280:720:flags=lanczos", "-c:v", "libx264", "-crf", "26", "-pix_fmt", "yuv420p", d720)
rs, rows_s, _ = analyze(d720, ref1080)
ps_ = plain_vmaf(d720, ref1080, scale_to="1920:1080")
check("VMAF of the upscaled encode vs plain run (bicubic to 1080p)", rs["fullRef"]["vmaf"]["mean"], ps_["vmaf"], 0.05)
check("CAMBI of the 720p encode vs plain CAMBI at its native size", rs["fullRef"]["cambi"]["mean"], native_cambi(d720), 0.05)

# ------------------------------------------------------------------------------------------------ 2. self comparison
print("== Self comparison (reference against itself)")
rep2, _, _ = analyze(ref, ref)
check("VMAF of identical files", rep2["fullRef"]["vmaf"]["mean"], 100, 2.0)
check_true("PSNR-Y of identical files at the ceiling (>= 60 dB)", rep2["fullRef"]["psnrY"]["mean"] >= 60, f"{rep2['fullRef']['psnrY']['mean']:.2f} dB")
check("SSIM of identical files", rep2["fullRef"]["ssim"]["mean"], 1.0, 1e-6)

# ------------------------------------------------------------------------------------------------ 3. alignment
print("== Alignment (known shifts)")
late = os.path.join(W, "late.mp4")    # test starts 3 frames into the reference
ff("-i", ref, "-vf", "trim=start_frame=3,setpts=PTS-STARTPTS", "-an", "-c:v", "libx264", "-crf", "18", "-pix_fmt", "yuv420p", late)
early = os.path.join(W, "early.mp4")  # test has 2 extra frames in front
ff("-i", ref, "-vf", "tpad=start=2:start_mode=clone", "-an", "-c:v", "libx264", "-crf", "18", "-pix_fmt", "yuv420p", early)
r3, _, _ = analyze(late, ref, "--fast")
check("offset for a test that starts 3 frames late", r3["fullRef"]["offset"], 3, 0)
r4, _, _ = analyze(early, ref, "--fast")
check("offset for a test with 2 extra leading frames", r4["fullRef"]["offset"], -2, 0)
check_true("aligned VMAF is high (alignment really fixed)", r3["fullRef"]["vmaf"]["mean"] > 85 and r4["fullRef"]["vmaf"]["mean"] > 85,
           f"{r3['fullRef']['vmaf']['mean']:.1f}, {r4['fullRef']['vmaf']['mean']:.1f}")

# ------------------------------------------------------------------------------------------------ 4. no-reference checks
print("== Levels, freeze, black")
lv = os.path.join(W, "levels.mkv")  # grey picture, left quarter at luma 5 (below legal black 16) = 25.0 % of pixels
ff("-f", "lavfi", "-i", f"color=c=gray:s={W_}x{H_}:r={FPS}:d=2", "-vf",
   f"format=yuv420p,geq=lum='if(lt(X,{W_ // 4}),5,128)':cb=128:cr=128", "-c:v", "ffv1", "-pix_fmt", "yuv420p", lv)
ly, _, _ = raw_frames(lv)
true_pct = float(np.mean((ly[0] < 16) | (ly[0] > 235)) * 100)
r5, _, _ = analyze(lv)
check("share of out-of-range pixels (luma) vs numpy", r5["noRef"]["maxBrngPct"], true_pct, 0.5, " %")
check("lowest luma", r5["noRef"]["yMin"], float(ly.min()), 0.5)
check_true("levels finding raised", any(f["area"] == "Levels" for f in r5["findings"]))

ev = os.path.join(W, "events.mp4")  # freeze 4.0-6.0 s (frames 100-149 repeat frame 100), black 7.0-7.6 s
ff("-f", "lavfi", "-i", f"testsrc2=s={W_}x{H_}:r={FPS}:d=10", "-vf",
   "split[a][b];[a][b]freezeframes=first=101:last=149:replace=100,drawbox=enable='between(t,7,7.59)':c=black:t=fill",
   "-c:v", "libx264", "-crf", "16", "-pix_fmt", "yuv420p", ev)
r6, _, _ = analyze(ev, None, "--fast")
fz = r6["noRef"]["freezes"]; bl = r6["noRef"]["blacks"]
check_true("one freeze found", len(fz) == 1, f"{len(fz)} found")
if fz:
    check("freeze start", fz[0]["time"], 4.0, 0.1, " s")
    check("freeze length", fz[0]["duration"], 2.0, 0.1, " s")
check_true("one black segment found", len(bl) == 1, f"{len(bl)} found")
if bl:
    check("black start", bl[0]["time"], 7.0, 0.05, " s")
    check("black length", bl[0]["duration"], 0.6, 0.05, " s")

# ------------------------------------------------------------------------------------------------ 5. scan and model choice
print("== Scan type and model choice")
il = os.path.join(W, "interlaced.mp4")
ff("-f", "lavfi", "-i", f"testsrc2=s={W_}x{H_}:r=50:d=4", "-vf", "tinterlace=interleave_top,fieldorder=tff",
   "-c:v", "libx264", "-flags", "+ildct+ilme", "-x264-params", "tff=1", "-crf", "16", "-pix_fmt", "yuv420p", il)
r7, _, _ = analyze(il, None, "--fast")
check_true("interlaced (TFF) encode flagged", any(f["area"] == "Scan" for f in r7["findings"]) and r7["noRef"]["tff"] > r7["noRef"]["bff"],
           f"TFF {r7['noRef']['tff']}, BFF {r7['noRef']['bff']}, progressive {r7['noRef']['progressive']}")
check_true("progressive encode not flagged as interlaced", not any(f["area"] == "Scan" for f in r6["findings"]))
hf = os.path.join(W, "hfr.mp4"); hr = os.path.join(W, "hfr-ref.mkv")
ff("-f", "lavfi", "-i", f"testsrc2=s={W_}x{H_}:r=50:d=2", "-c:v", "ffv1", "-pix_fmt", "yuv420p", hr)
ff("-i", hr, "-c:v", "libx264", "-crf", "28", "-pix_fmt", "yuv420p", hf)
r8, _, _ = analyze(hf, hr, "--fast")
check_true("50 fps uses the HFR VMAF model", "hfr" in r8["fullRef"]["model"], r8["fullRef"]["model"])

# ------------------------------------------------------------------------------------------------ summary
bad = [r for r in results if not r[0]]
print(f"\n{len(results) - len(bad)} of {len(results)} checks passed.")
for r in bad:
    print("FAILED:", r[1])
sys.exit(1 if bad else 0)
