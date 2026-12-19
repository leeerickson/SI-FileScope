# SI FileScope

Whole-file video quality reports. The file-based sibling of SI StreamScope: instead of watching a live stream, it goes through a finished file from start to end and writes one report.

![icon](assets/icon-256.png)

## What it measures

**With the original (full reference)**, scored frame by frame against the master it was made from:

| Metric | Notes |
|---|---|
| VMAF v1 | Model picked from the picture and viewing setting: 1080p TV at 3 screen heights, 4K at 1.5H (or 3H for a living-room TV, 0 to 110 scale), phone, high-frame-rate variants for 50/60 fps, HDR models for PQ/HLG. VMAF v0 is available for comparing with older scores. |
| VMAF NEG (optional) | v0.6.1 NEG: ignores gains from sharpening and contrast boost. Own scale. |
| PSNR | Y, Cb, Cr and a 6:1:1 weighted YUV figure. |
| SSIM, MS-SSIM | From libvmaf (don't mix with FFmpeg's `ssim` filter numbers). |
| Banding | CAMBI. Told the encode's real size and bit depth when it was scaled. |

Before scoring it **finds the frame offset** between the two files automatically (±12 frames), scales the checked file up to the original's size with bicubic, deinterlaces interlaced inputs, and compares at 10-bit so banding counts. Mean, harmonic mean, 5th percentile and minimum are reported, because a good average can hide short visible failures.

**On any file (no reference needed):**

- Blocking and blur over time (relative numbers: compare moments within a file)
- Frozen picture and black segments
- Broadcast-legal levels: luma range and % of pixels outside 16 to 235
- Scan type: interlace detected on a file flagged progressive, and the reverse
- Missing color tags, variable frame rate, HDR type
- Loudness per track (ITU-R BS.1770): integrated, range, true peak and short-term over time against EBU R128, ATSC A/85 or web targets; silent gaps
- Video bitrate per second, peak, keyframe positions and GOP length

## The report

- A verdict and headline, key numbers, and a list of findings (most serious first)
- Charts over time with hover readouts: quality, PSNR, banding, bitrate with keyframe ticks, loudness with the target band, brightness, out-of-range pixels, blocking, blur
- **Worst moments**: side-by-side frame grabs (original | this file) of the lowest-scoring seconds, the most banded frame, the blockiest frame, freezes and level problems
- File details for both files, and exactly how it was measured (model, scaler, offset, frames compared, FFmpeg version)

Each report is a folder with `report.html` (one self-contained file you can email), `report.pdf` (a white-paper style technical report: results explained on the first page, test material, method, results, analysis of the lowest-scoring segments, root causes, recommendations, limitations and numbered references), `report.json` (all numbers) and `frames.csv` (every metric for every frame). Reports are kept in `Documents\SI FileScope\Reports` and listed in the app.

## Using it

**Windows app** (`SIFileScope.exe`) and **Mac app** (`SI FileScope.app`, Apple Silicon and Intel). FFmpeg and ffprobe with VMAF are built in. The app has three tabs:

- **Analyze**: four guided steps (video, original, settings, review). Each file's full properties are shown as soon as it is picked (codec, resolution, frame rate, scan, bit depth, color, HDR, bitrate, audio tracks), the two files are checked for compatibility, each setting explains itself, and the review step lists exactly what will be measured and with which VMAF model. While it runs: every stage, progress, speed, time left and the live FFmpeg log.
- **Reports**: every report made, with filter, open, PDF white paper, folder and delete.
- **Help** (`F1`, or any `?`): a full built-in manual with search: step-by-step guide, every setting, every measurement and its thresholds, how to read the report, fixing common problems, command line, limits, glossary and 20 numbered references (ITU-R, EBU, ATSC, AES, Netflix VMAF, SSIM/MS-SSIM and CAMBI papers, FFmpeg docs).

**Command line** (Windows, Mac, Linux; needs FFmpeg with libvmaf 3.2.1+ next to it or on PATH):

```
sifilescope encode.mp4 --ref master.mov            # full check
sifilescope delivery.mxf --loudness a85            # file check only
sifilescope encode.mp4 --ref master.mov --viewing phone --neg --fast
sifilescope --ui                                   # the app's interface in your browser (Linux)
sifilescope --pdf REPORT_FOLDER                    # rebuild report.pdf from a report's report.json
```

`sifilescope --help` lists every option. The exit code is 1 when the verdict is an error, so it can gate a delivery script.

## Limits

- The frame rates of the two files must match.
- The Windows FFmpeg (BtbN build) has libvmaf without zimg, so **HDR VMAF can't run there yet**: HDR files get PSNR, SSIM, MS-SSIM and banding, and the report says why VMAF is missing.
- Verdict words (Excellent 93+, Good 85+, Fair 75+) are guide bands, not a standard.
- Judder, flicker and lip sync need a person to watch.

## Building

- Engine and command line: `dotnet build src/FileScope.Cli -c Release` (.NET 8, any OS). `tools/smoke-test.sh` runs an end-to-end check on generated clips. `tools/accuracy-test.py` checks every measurement against an independent answer (PSNR and SSIM recomputed from the decoded pixels, VMAF/MS-SSIM/CAMBI against a plain libvmaf run, EBU Tech 3341 loudness tone, exact levels, freeze, black, GOP and alignment shifts); CI runs both.
- Mac app: `tools/make-mac-app.sh osx-arm64|osx-x64 <ffmpeg> <ffprobe>` (static macOS builds with libvmaf; CI uses Martin Riedl's signed builds). It signs and notarizes when `MAC_SIGN_IDENTITY` and the Apple notarization variables are set, like StreamScope.
- Windows app: put `ffmpeg.exe` and `ffprobe.exe` in `third_party/ffmpeg`, then `dotnet publish src/FileScope.App -c Release -o publish`.
- The web interface and report template are in `web/` and embedded in the engine. Set `FILESCOPE_WEB` to that folder to edit them without rebuilding.
- CI (`.github/workflows/build.yml`) runs the Linux check, builds and smoke-tests the Windows and Mac apps, and publishes a release for `v*` tags. Code signing uses the shared Streaming Idiot Azure Artifact Signing account and turns on when the repository variable `SIGNING_ENABLED` is `true`. Mac signing and notarization turn on when the secrets `MAC_CERT_P12_BASE64`, `MAC_CERT_PASSWORD`, `APPLE_ID`, `APPLE_APP_PASSWORD` and `APPLE_TEAM_ID` are added (the same names as StreamScope).

## What's new

### 0.1.0
First version: full-reference VMAF v1 / PSNR / SSIM / MS-SSIM / CAMBI with automatic alignment, no-reference picture, level, scan, loudness and bitrate checks, HTML/JSON/CSV reports, Windows app and command-line tool.

### 0.2.0
- **Why it scored this way**: causes worked out from the measurements (freezes/black, bitrate per pixel, rate control that doesn't feed hard scenes, keyframe pulsing, smaller frame size, banding, sharpening), each with the numbers behind it and what it costs.
- **Lowest-scoring moments in detail**: for each, the whole frame side by side, an error heat map against the original, a 1:1 crop of the worst area, every metric at that frame against the file average (VMAF, PSNR Y/Cb/Cr, SSIM, MS-SSIM, CAMBI, motion, bitrate that second, blockiness, blur, luma, GOP position, error concentration), and the reasons it is low there.
- **Tips for a better encode**: recommended bitrate for the frame size and codec, rate control, preset, GOP, adaptive quantization, bit depth, scaling, deinterlacing, levels, colour tags and loudness, plus a ready-to-run FFmpeg command.
- **GPU decoding** when the graphics card supports the codec (d3d11va, CUDA, VideoToolbox, VAAPI…), checked per file with a CPU fallback. `--no-gpu` / the "Use GPU" switch turns it off.
- Fixed: banding (CAMBI) and motion were missing when the encode was smaller than the original.

### 0.3.0
- **Mac app**: the same interface in a native window (Photino/WebKit), with FFmpeg and ffprobe (libvmaf) inside, for Apple Silicon and Intel. Signed and notarized in CI once the Apple secrets are added.
- **PDF report** in a white-paper layout, written with every analysis: results explained on the first page, test material, method with references (VMAF, SSIM, MS-SSIM, CAMBI, BS.1770, EBU R 128, ATSC A/85, BT.709, P.910, BT.500), summary statistics, charts, each low-scoring segment with frame grabs, heat map, crop and frame-level table, root causes, recommended settings with the FFmpeg command, limitations and the measurement environment. **PDF report** button in the app; `--pdf REPORT_FOLDER` rebuilds it.

### Accuracy (checked 18 December 2026, 46 of 46)
PSNR Y/Cb/Cr per frame match a numpy computation from the decoded frames exactly (FileScope compares at 10-bit, where libvmaf's peak of 1023 reads 0.026 dB above the 8-bit figure; the check allows for it). SSIM matches a numpy implementation of Wang et al. with libvmaf's down-scaling within 0.0001. VMAF (mean, per frame, harmonic mean, 5th percentile) and MS-SSIM equal a plain libvmaf run, including the bicubic-upscaled 720p-to-1080p case. CAMBI equals libvmaf's CAMBI on the 8-bit encode at its own size. Loudness of the EBU Tech 3341 test tone reads -23.0 LUFS and -23.0 dBTP. Out-of-range pixel share, freeze and black start and length, keyframe count, GOP length, average bitrate, ±frame alignment, TFF detection and the HFR model choice all match their known values.

## Licence

GPL-3.0 (see LICENSE). The bundled FFmpeg build is GPL too. PDFs are drawn with PDFsharp 6.2.4 (MIT; later versions changed licence, so it is pinned) and embed Inter, Bai Jamjuree and IBM Plex Mono (SIL Open Font License, see `src/FileScope.Core/Fonts/LICENSES.txt`).
