#!/usr/bin/env bash
# End-to-end check of the analysis engine: makes a master and a damaged encode
# (2-frame offset, 720p, freeze, black flash, quiet audio) and checks the report finds each problem.
# Usage: tools/smoke-test.sh [path/to/sifilescope]   (ffmpeg with libvmaf on PATH or FILESCOPE_FFMPEG/FFPROBE set)
set -euo pipefail
CLI=${1:-src/FileScope.Cli/bin/Release/net8.0/sifilescope}
FF=${FILESCOPE_FFMPEG:-ffmpeg}
W=$(mktemp -d)
trap 'rm -rf "$W"' EXIT
"$FF" -v error -f lavfi -i "testsrc2=s=1920x1080:r=25:d=12" -f lavfi -i "sine=f=1000:d=12:sample_rate=48000" \
  -filter_complex "[1]volume=-12dB[a]" -map 0:v -map "[a]" -c:v libx264 -crf 12 -preset fast -pix_fmt yuv420p -c:a pcm_s16le "$W/master.mov"
"$FF" -v error -i "$W/master.mov" -filter_complex \
  "[0:v]trim=start_frame=2,setpts=PTS-STARTPTS,split[a][b];[a][b]freezeframes=first=150:last=174:replace=150,drawbox=enable='between(t,9,9.5)':c=black:t=fill,scale=1280:720[v]" \
  -map "[v]" -map 0:a -c:v libx264 -b:v 1500k -maxrate 1500k -bufsize 1500k -g 50 -c:a aac -b:a 128k "$W/encode.mp4"
set +e
"$CLI" "$W/encode.mp4" --ref "$W/master.mov" --out "$W/report" --fast --neg
code=$?
set -e
echo "exit code $code"
python3 - "$W/report/report.json" <<'PY'
import json, sys
r = json.load(open(sys.argv[1]))
fr = r["fullRef"]
checks = {
    "VMAF v1 model used": fr["model"].startswith("vmaf_v1"),
    "offset of 2 frames found": fr["offset"] == 2,
    "VMAF in a sane range": 40 < fr["vmaf"]["mean"] < 99,
    "NEG scored": fr.get("neg") is not None,
    "freeze found near 6 s": any(abs(f["time"] - 6) < 0.3 for f in r["noRef"]["freezes"]),
    "black found near 9 s": any(abs(b["time"] - 9) < 0.3 for b in r["noRef"]["blacks"]),
    "loudness measured": r["audio"] and abs(r["audio"][0]["integrated"] + 33) < 3,
    "keyframes every 2 s": abs(r["bitrate"]["avgGopSeconds"] - 2) < 0.2,
    "CAMBI measured on the scaled encode": fr["cambi"]["count"] > 0,
    "motion measured on the worst moment": any(m.get("metrics", {}).get("motion") is not None for m in r["moments"]),
    "worst moment explained": any(m.get("why") for m in r["moments"]),
    "encoding advice written": bool(r.get("advice", {}).get("command")),
    "frame grabs made": sum(1 for m in r["moments"] if m.get("image")) >= 2,
}
for k, ok in checks.items(): print(("PASS " if ok else "FAIL ") + k)
sys.exit(0 if all(checks.values()) else 1)
PY
test -s "$W/report/report.html" && test -s "$W/report/frames.csv" && test -s "$W/report/report.pdf" && head -c 5 "$W/report/report.pdf" | grep -q "%PDF" && echo "report files written (html, csv, pdf)"
