// SI FileScope built-in help. Plain data: the app renders it into the Help tab.
// Citations are written [[key]] and turn into numbered links to the References section.
window.FS_HELP = (() => {
  const refs = [
    ['vmaf', 'Z. Li, A. Aaron, I. Katsavounidis, A. Moorthy, M. Manohara. “Toward A Practical Perceptual Video Quality Metric.” Netflix Technology Blog, June 2016.', 'https://netflixtechblog.com/toward-a-practical-perceptual-video-quality-metric-653f208b9652'],
    ['vmafgit', 'Netflix. VMAF: Video Multi-Method Assessment Fusion. libvmaf source, models and documentation.', 'https://github.com/Netflix/vmaf'],
    ['vmafmodels', 'Netflix. VMAF models: v0.6.1, 4K, phone, NEG and v1 model documentation (resource/doc/models.md).', 'https://github.com/Netflix/vmaf/blob/master/resource/doc/models.md'],
    ['ssim', 'Z. Wang, A. C. Bovik, H. R. Sheikh, E. P. Simoncelli. “Image quality assessment: from error visibility to structural similarity.” IEEE Transactions on Image Processing, 13(4):600–612, 2004.', 'https://doi.org/10.1109/TIP.2003.819861'],
    ['msssim', 'Z. Wang, E. P. Simoncelli, A. C. Bovik. “Multiscale structural similarity for image quality assessment.” Proc. 37th Asilomar Conference on Signals, Systems and Computers, 2003.', 'https://doi.org/10.1109/ACSSC.2003.1292216'],
    ['cambi', 'P. Tandon, M. Afonso, J. Sole, L. Krasula. “CAMBI: Contrast-aware Multiscale Banding Index.” Picture Coding Symposium (PCS), 2021. arXiv:2102.00079.', 'https://arxiv.org/abs/2102.00079'],
    ['bt500', 'ITU-R Recommendation BT.500-15. “Methodologies for the subjective assessment of the quality of television images.” 2023.', 'https://www.itu.int/rec/R-REC-BT.500'],
    ['p910', 'ITU-T Recommendation P.910. “Subjective video quality assessment methods for multimedia applications.” 2023.', 'https://www.itu.int/rec/T-REC-P.910'],
    ['bt709', 'ITU-R Recommendation BT.709-6. “Parameter values for the HDTV standards for production and international programme exchange.” 2015.', 'https://www.itu.int/rec/R-REC-BT.709'],
    ['bt2020', 'ITU-R Recommendation BT.2020-2. “Parameter values for ultra-high definition television systems for production and international programme exchange.” 2015.', 'https://www.itu.int/rec/R-REC-BT.2020'],
    ['bt2100', 'ITU-R Recommendation BT.2100-2. “Image parameter values for high dynamic range television for use in production and international programme exchange” (PQ and HLG). 2018.', 'https://www.itu.int/rec/R-REC-BT.2100'],
    ['r103', 'EBU Recommendation R 103. “Video signal tolerance in digital television systems.” European Broadcasting Union.', 'https://tech.ebu.ch/publications/r103'],
    ['bs1770', 'ITU-R Recommendation BS.1770-5. “Algorithms to measure audio programme loudness and true-peak audio level.” 2023.', 'https://www.itu.int/rec/R-REC-BS.1770'],
    ['r128', 'EBU Recommendation R 128. “Loudness normalisation and permitted maximum level of audio signals.” European Broadcasting Union, 2023.', 'https://tech.ebu.ch/publications/r128'],
    ['tech3341', 'EBU Tech 3341. “Loudness Metering: ‘EBU Mode’ metering to supplement EBU R 128 loudness normalisation.”', 'https://tech.ebu.ch/publications/tech3341'],
    ['tech3342', 'EBU Tech 3342. “Loudness Range: A measure to supplement EBU R 128 loudness normalisation.”', 'https://tech.ebu.ch/publications/tech3342'],
    ['a85', 'ATSC A/85:2013. “Techniques for Establishing and Maintaining Audio Loudness for Digital Television.” Advanced Television Systems Committee.', 'https://www.atsc.org/atsc-documents/a85-techniques-for-establishing-and-maintaining-audio-loudness-for-digital-television/'],
    ['aes77', 'AES77-2023. “AES Recommended Practice: Loudness guidelines for internet audio streaming and on-demand distribution” (successor to AES TD1008). Audio Engineering Society, 2023.', 'https://www.aes.org/standards/blog/2023/7/aes77-2023'],
    ['ffmpeg', 'FFmpeg project. FFmpeg Filters Documentation: libvmaf, signalstats, blockdetect, blurdetect, idet, freezedetect, blackdetect, ebur128, silencedetect.', 'https://ffmpeg.org/ffmpeg-filters.html'],
    ['ffprobe', 'FFmpeg project. ffprobe Documentation.', 'https://ffmpeg.org/ffprobe.html'],
  ];
  const num = {}; refs.forEach((r, i) => num[r[0]] = i + 1);

  const S = [];
  const add = (group, id, title, html) => S.push({ group, id, title, html });

  // ------------------------------------------------------------ Getting started
  add('Getting started', 'overview', 'What SI FileScope does', `
<p class="lead">SI FileScope opens a finished video file, goes through it from the first frame to the last, and writes one report that tells you whether the picture and sound are fit to deliver, and if not, exactly where and why.</p>
<p>It is the file-based sibling of SI StreamScope. StreamScope watches a live stream; FileScope judges a file you already have: an encode for a streaming ladder, a broadcast delivery, a transcode from an editor, a mezzanine for an OTT platform.</p>
<div class="cards">
  <div><h4>Full check</h4><p>With the original it was made from. Every frame is scored against the source with <b>VMAF</b>, <b>PSNR</b>, <b>SSIM</b>, <b>MS-SSIM</b> and <b>CAMBI</b> banding, then every file check runs as well.</p></div>
  <div><h4>File check</h4><p>Video on its own. Blocking, blur, frozen picture, black frames, broadcast-legal levels, scan type, color tags, loudness to EBU R128 / ATSC A/85 / web targets, bitrate and GOP.</p></div>
  <div><h4>Report</h4><p>A verdict, findings ranked by severity, interactive charts, frame grabs of the worst moments, causes, encoding recommendations, and a PDF white paper with references.</p></div>
</div>
<p>Everything runs on your computer. Nothing is uploaded: FileScope runs a bundled copy of FFmpeg locally and keeps reports in your Documents folder.</p>`);

  add('Getting started', 'quick-start', 'Step-by-step: your first report', `
<ol class="steps">
  <li><h4>Open the Analyze tab</h4><p>It opens by default. The four numbered panels are the steps. The step bar at the top shows where you are: the current step is outlined, finished steps get a tick.</p></li>
  <li><h4>Step 1: choose the video to check</h4><p>Press <b>Browse…</b> and pick the file, or paste its full path into the box and press <kbd>Enter</kbd>. FileScope reads the file at once and shows its properties: codec and profile, resolution, frame rate, scan type, bit depth, color, duration, bitrate and every audio track. If the file can't be read, the reason appears in red.</p></li>
  <li><h4>Step 2: add the original (recommended)</h4><p>Pick the master or mezzanine the video was made from. FileScope checks the two files are compatible: same frame rate (required), similar length, and tells you how it will line them up (scaling, deinterlacing). Leave this empty for a file check.</p></li>
  <li><h4>Step 3: check the settings</h4><p><b>Viewing condition</b> chooses the VMAF model: TV for most HD and UHD work, Phone for mobile-first encodes. <b>Loudness target</b> should match where the file is going: EBU R128 in Europe, ATSC A/85 in North America, −16 or −14 LUFS for web platforms. Leave <b>Picture checks</b> on Every frame unless the file is very long.</p></li>
  <li><h4>Step 4: review and press Analyze</h4><p>The panel lists exactly what will be measured and with which model. Press <b>Analyze</b>. A progress bar, the current stage, speed (× real time) and time remaining are shown, with the live FFmpeg log underneath.</p></li>
  <li><h4>Read the report</h4><p>It opens when the run finishes. Start with the verdict and headline, then the findings (most serious first), the charts and the worst moments. See <a href="#help/reading">Reading the report</a>.</p></li>
  <li><h4>Share it</h4><p>Press <b>PDF white paper</b> for a formal technical report, or <b>Report .html</b> for a single self-contained file you can email. <b>Data .json</b> and <b>Per-frame .csv</b> hold every number for your own analysis.</p></li>
</ol>
<div class="note"><b>Tip.</b> Press <kbd>F1</kbd> anywhere to open this help. Every <span class="q">?</span> next to a setting jumps straight to its section.</div>`);

  add('Getting started', 'files', 'Choosing files', `
<p><b>The video to check</b> is the file you want to judge. <b>The original</b> is the higher-quality file it was made from: a camera master, ProRes/DNxHR mezzanine, an uncompressed or visually lossless export. Scoring an encode against another lossy encode works, but measures the difference between the two, not the quality of either.</p>
<h4>Supported files</h4>
<p>Anything FFmpeg can decode [[ffmpeg]]: MP4, MOV, MXF (OP1a and OP-Atom), MKV, WebM, MPEG-TS/M2TS, AVI, Y4M and raw elementary streams (.264, .265, .ivf), with H.264, HEVC, AV1, VP9, MPEG-2, ProRes, DNxHD/HR, XAVC, JPEG 2000 and uncompressed video.</p>
<h4>Rules for a full check</h4>
<table class="t">
<tr><th>Requirement</th><th>Why</th><th>What FileScope does</th></tr>
<tr><td>Same frame rate</td><td>VMAF compares frame N with frame N. A 25 fps encode of a 50 fps master has no matching frames.</td><td>Blocks the run and shows both rates. Convert one file first.</td></tr>
<tr><td>Same content, roughly the same start</td><td>Encoders sometimes drop or add a few frames at the head.</td><td>Finds the offset automatically, within ±12 frames, and reports it.</td></tr>
<tr><td>Any resolution</td><td>Ladder rungs are smaller than the master.</td><td>Scales the checked file up to the original's size with bicubic, as the VMAF authors recommend [[vmafmodels]].</td></tr>
<tr><td>Interlaced inputs</td><td>Comparing fields with frames is meaningless.</td><td>Deinterlaces before scoring and notes it.</td></tr>
<tr><td>Different lengths</td><td>Slates, black or credits on one file only.</td><td>Scores the overlap only, and says how many frames.</td></tr>
</table>
<div class="note warn"><b>Network drives.</b> Reading a large master over SMB or NFS can be the slowest part of a run. Copy files to a local SSD for the fastest result.</div>`);

  add('Getting started', 'full-vs-file', 'Full check or file check?', `
<table class="t">
<tr><th></th><th>Full check (with original)</th><th>File check (video only)</th></tr>
<tr><td>Answers</td><td>How much quality did the encode lose compared with the source?</td><td>Is this file technically sound and deliverable?</td></tr>
<tr><td>Picture quality</td><td>VMAF v1 (or v0), VMAF NEG, PSNR Y/Cb/Cr, SSIM, MS-SSIM, CAMBI banding, per frame</td><td>Relative blocking and blur over time</td></tr>
<tr><td>Faults</td><td colspan="2">Frozen picture, black frames, broadcast-legal levels, interlace vs flag, variable frame rate, missing color tags, HDR type, loudness, true peak, silence, bitrate, GOP (both modes)</td></tr>
<tr><td>Worst moments</td><td>Side-by-side frame grabs: original | this file</td><td>Frame grabs of the worst blocking, blur, levels, freezes</td></tr>
<tr><td>Speed</td><td>Slower: decodes both files and runs libvmaf</td><td>Faster</td></tr>
</table>
<p>Use a full check when you control the encode (ladder tuning, codec comparison, vendor acceptance). Use a file check for deliveries you receive with no master, or as a fast technical QC gate.</p>`);

  // ------------------------------------------------------------ Settings
  add('Settings', 'settings', 'Settings at a glance', `
<table class="t">
<tr><th>Setting</th><th>Choices</th><th>Default</th><th>Affects</th></tr>
<tr><td><a href="#help/viewing">Viewing condition</a></td><td>TV, 4K TV far, Phone, VMAF v0</td><td>TV</td><td>Which VMAF model scores the file (full check only)</td></tr>
<tr><td><a href="#help/loudness">Loudness target</a></td><td>EBU R128 −23, ATSC A/85 −24, Web −16, Web −14</td><td>EBU R128</td><td>Pass/fail limits for integrated loudness and true peak</td></tr>
<tr><td><a href="#help/depth">Picture checks</a></td><td>Every frame, Fast</td><td>Every frame</td><td>How many frames the blocking and blur detectors look at</td></tr>
<tr><td><a href="#help/options">VMAF NEG</a></td><td>On / off</td><td>Off</td><td>Adds a second VMAF score that ignores enhancement gains</td></tr>
<tr><td><a href="#help/options">GPU decoding</a></td><td>On / off</td><td>On</td><td>Decode speed only; never the numbers</td></tr>
</table>
<p>Your choices are remembered between sessions.</p>`);

  add('Settings', 'viewing', 'Viewing condition (VMAF model)', `
<p>VMAF predicts what a panel of viewers would score, and that depends on how big the picture looks: the same encode looks better on a phone at arm's length than on a 65-inch TV. Models are trained for a viewing distance expressed in <b>picture heights (H)</b>, following the subjective test methods of ITU-R BT.500 [[bt500]] and ITU-T P.910 [[p910]].</p>
<table class="t">
<tr><th>Choice</th><th>Model used</th><th>Viewing assumed</th><th>Use for</th></tr>
<tr><td><b>TV</b></td><td>VMAF v1, 1080p model (3H); 4K model (1.5H) when the original is 2160p; HFR variant at 50/60 fps</td><td>HD TV at 3 picture heights; UHD TV close enough to resolve 4K detail</td><td>Almost all broadcast, OTT and ladder work</td></tr>
<tr><td><b>4K TV far</b></td><td>VMAF v1, 2160p model at 3H (scale runs to about 110) when the original is 2160p; HD originals use the 1080p 3H model</td><td>A living-room 4K TV watched from the sofa</td><td>UHD where viewers sit far back</td></tr>
<tr><td><b>Phone</b></td><td>VMAF v1 at 5 picture heights (HFR variant at 50/60 fps)</td><td>Small screen, relatively far away: a handheld phone</td><td>Mobile-first encodes, social</td></tr>
<tr><td><b>VMAF v0</b></td><td>vmaf_v0.6.1 (or 4K v0.6.1)</td><td>As TV</td><td>Only for comparing with older v0 scores from other tools</td></tr>
</table>
<p>The exact model name is printed in the report and the PDF so the result can be reproduced [[vmafmodels]]. Scores from different models are <b>not comparable</b>: a 92 on the phone model is not the same quality as a 92 on the TV model.</p>
<div class="note">HDR (PQ or HLG) files use the HDR VMAF models where the bundled FFmpeg supports them. On Windows the bundled build can't run HDR VMAF yet, so HDR files get PSNR, SSIM, MS-SSIM and banding, and the report says why VMAF is missing.</div>`);

  add('Settings', 'loudness', 'Loudness target', `
<p>Loudness is measured to ITU-R BS.1770 [[bs1770]] (K-weighted, gated), the basis of every current broadcast and streaming loudness standard. The target sets what counts as a pass.</p>
<table class="t">
<tr><th>Choice</th><th>Integrated</th><th>Max true peak</th><th>Standard</th><th>Use for</th></tr>
<tr><td>EBU R128 −23</td><td>−23 LUFS</td><td>−1 dBTP</td><td>EBU R 128 [[r128]], metering per Tech 3341 [[tech3341]]</td><td>European and most international broadcast</td></tr>
<tr><td>ATSC A/85 −24</td><td>−24 LKFS</td><td>−2 dBTP</td><td>ATSC A/85 [[a85]] (CALM Act in the US)</td><td>North American broadcast</td></tr>
<tr><td>Web −16</td><td>−16 LUFS</td><td>−1 dBTP</td><td>AES77 guidance for streaming [[aes77]]</td><td>Podcasts, most streaming platforms</td></tr>
<tr><td>Web −14</td><td>−14 LUFS</td><td>−1 dBTP</td><td>Common music and video platform normalisation level</td><td>Music video, YouTube-style platforms</td></tr>
</table>
<h4>How findings are graded</h4>
<ul>
<li>More than <b>1 LU</b> from target: warning. More than <b>3 LU</b>: problem.</li>
<li>True peak above the limit: warning (inter-sample peaks clip in lossy codecs and D/A converters).</li>
<li>Silent gaps of <b>2 s or more</b> below −60 dBFS are listed with times.</li>
<li>Loudness range (LRA, EBU Tech 3342 [[tech3342]]) and maximum short-term and momentary loudness are reported for context.</li>
</ul>`);

  add('Settings', 'depth', 'Picture checks: every frame or fast', `
<p>The blocking and blur detectors are the slowest of the file checks. <b>Every frame</b> runs them on all frames. <b>Fast</b> samples about 5 frames a second, which is several times quicker on long files and usually finds the same problem areas.</p>
<p>Freeze, black, broadcast-legal level and interlace detection <b>always</b> look at every frame, whichever you choose, so short faults are never missed. VMAF, PSNR and SSIM in a full check also always score every frame.</p>`);

  add('Settings', 'options', 'VMAF NEG and GPU decoding', `
<h4>VMAF NEG</h4>
<p>“No Enhancement Gain.” Sharpening and contrast boost can raise standard VMAF without adding real detail. The NEG variant (vmaf_v0.6.1neg) is built to ignore those gains [[vmafmodels]]. Turn it on when comparing encoders or pre-processing chains. If NEG is several points below VMAF, part of the score probably comes from enhancement; the report says so. NEG uses the v0 scale: compare it only with other NEG scores.</p>
<h4>GPU decoding</h4>
<p>Decodes the videos on the graphics card (FFmpeg picks the API: D3D11VA or CUDA on Windows, VideoToolbox on Mac, VAAPI on Linux) when it supports the codec: much faster for HEVC, AV1 and 4K. It falls back to the CPU per file automatically. The measurements themselves always run on the CPU in libvmaf and FFmpeg's filters, so the numbers are identical either way.</p>`);

  // ------------------------------------------------------------ Measurements
  add('Measurements', 'vmaf', 'VMAF', `
<p><b>Video Multi-Method Assessment Fusion</b>, developed by Netflix with the University of Southern California, fuses several elementary features (visual information fidelity at four scales, detail loss, and motion) with a machine-learned model trained on subjective viewer scores [[vmaf]] [[vmafgit]]. The result predicts the mean opinion of viewers on a 0–100 scale, where 100 is indistinguishable from the original in the trained viewing condition.</p>
<h4>Statistics reported</h4>
<table class="t">
<tr><th>Statistic</th><th>Meaning</th></tr>
<tr><td>Mean</td><td>Average over every compared frame. The headline number.</td></tr>
<tr><td>Harmonic mean</td><td>Weighted towards low frames: falls further when a few frames are bad.</td></tr>
<tr><td>5th / 1st percentile</td><td>The score that the worst 5% / 1% of frames fall below. Shows short visible failures a good average hides.</td></tr>
<tr><td>Minimum (and when)</td><td>The single worst frame, with timecode and frame number.</td></tr>
</table>
<h4>Verdict bands</h4>
<table class="t">
<tr><th>Verdict</th><th>VMAF mean</th><th>In practice</th></tr>
<tr><td class="lvl-ok">Excellent</td><td>93 and above</td><td>Typically indistinguishable from the source for most viewers; top rung of a ladder</td></tr>
<tr><td class="lvl-ok">Good</td><td>85 to 93</td><td>Small differences visible side by side; good everyday streaming quality</td></tr>
<tr><td class="lvl-warn">Fair</td><td>75 to 85</td><td>Visible softness or artifacts on a large screen</td></tr>
<tr><td class="lvl-error">Poor</td><td>below 75</td><td>Clearly degraded</td></tr>
</table>
<p>For the 4K far model (scale to ~110) the thresholds are multiplied by 1.1. These bands are guide values used by FileScope, not a standard: set your own acceptance limits for your service. A commonly used rule of thumb is that about 6 VMAF points is one just-noticeable difference.</p>
<div class="note">FileScope also flags quality <b>dips</b> (worst 5% more than 10 points under the mean) and any frame below 50, because a few seconds of bad picture are what viewers remember.</div>`);

  add('Measurements', 'psnr-ssim', 'PSNR, SSIM and MS-SSIM', `
<h4>PSNR (peak signal-to-noise ratio)</h4>
<p>The classic pixel-difference measure, in decibels, reported for luma (Y) and both chroma planes (Cb, Cr), plus a weighted YUV figure (6:1:1, as used in codec standardisation). Higher is better. Useful for engineering comparisons on the same content; it does not model what viewers see, so a blur and a block of the same energy score the same. Roughly: above 45 dB is near-transparent, 38–45 dB is typical good streaming, below 32 dB is visibly degraded. 10-bit comparisons use a peak of 1023.</p>
<h4>SSIM (structural similarity)</h4>
<p>Compares local luminance, contrast and structure in small windows [[ssim]]. 1.0 means identical. Values above 0.98 are usually excellent, 0.95 good. FileScope uses libvmaf's implementation: do not mix its numbers with FFmpeg's separate <span class="mono">ssim</span> filter, which is computed differently.</p>
<h4>MS-SSIM (multi-scale SSIM)</h4>
<p>SSIM computed at five resolutions and combined [[msssim]], which makes it less sensitive to viewing distance and better correlated with perception than single-scale SSIM.</p>`);

  add('Measurements', 'cambi', 'CAMBI banding', `
<p><b>Contrast-aware Multiscale Banding Index</b> [[cambi]] detects false contours: the visible steps that appear in smooth gradients (skies, studio backdrops, fades) when an encode removes the fine noise that hid them, or when the bit depth is too low.</p>
<table class="t">
<tr><th>CAMBI</th><th>Meaning</th></tr>
<tr><td>0</td><td>No banding</td></tr>
<tr><td>below 3</td><td>Rarely noticed</td></tr>
<tr><td>3 to 5</td><td>Some banding in large flat areas (FileScope notes it)</td></tr>
<tr><td>5 and above</td><td>Visible and annoying (FileScope warns)</td></tr>
<tr><td>24</td><td>Worst possible</td></tr>
</table>
<p>Lower is better. FileScope tells CAMBI the encode's real resolution and bit depth even after scaling it for comparison, so the number reflects what the viewer's decoder outputs. Cures are listed in <a href="#help/tips">Fixing common problems</a>.</p>`);

  add('Measurements', 'nr-picture', 'Picture checks without an original', `
<table class="t">
<tr><th>Check</th><th>How it is measured</th><th>Reported when</th></tr>
<tr><td>Blocking</td><td>FFmpeg <span class="mono">blockdetect</span>: strength of 8×8 / macroblock edges [[ffmpeg]]</td><td>Charted over time; worst frame grabbed. Relative: compare moments within a file, not across files.</td></tr>
<tr><td>Blur</td><td>FFmpeg <span class="mono">blurdetect</span>: edge width</td><td>Charted over time; worst frame grabbed. Relative, as above.</td></tr>
<tr><td>Frozen picture</td><td><span class="mono">freezedetect</span>, noise −60 dB, at least 0.5 s</td><td>Warning; over 2 s is a problem</td></tr>
<tr><td>Black frames</td><td><span class="mono">blackdetect</span>, at least 0.1 s, 10% pixel threshold</td><td>Warning mid-file; note at the very start or end</td></tr>
<tr><td>Broadcast-legal levels</td><td><span class="mono">signalstats</span>: luma min/max, % of pixels outside the legal range (BRNG)</td><td>Warning when frames have more than 1% of pixels outside 16–235 (8-bit) [[bt709]] [[r103]]</td></tr>
<tr><td>Scan type</td><td><span class="mono">idet</span>: field-order statistics per frame</td><td>Warning when the picture is interlaced but flagged progressive; note for the reverse</td></tr>
<tr><td>Timing</td><td>ffprobe nominal vs average frame rate [[ffprobe]]</td><td>Warning for variable frame rate</td></tr>
<tr><td>Color tags</td><td>ffprobe primaries, transfer, matrix, range</td><td>Note when missing (players guess, colors can shift); HDR type reported (PQ / HLG) [[bt2100]]</td></tr>
</table>`);

  add('Measurements', 'audio', 'Loudness and audio checks', `
<p>Every audio track is measured separately with FFmpeg's <span class="mono">ebur128</span> filter (true-peak mode) to ITU-R BS.1770 [[bs1770]]:</p>
<ul>
<li><b>Integrated loudness</b> (LUFS / LKFS): the gated average over the whole programme.</li>
<li><b>Loudness range</b> (LU): how much the loudness varies, per EBU Tech 3342 [[tech3342]].</li>
<li><b>True peak</b> (dBTP): the highest inter-sample peak, from 4× oversampling.</li>
<li><b>Short-term</b> (3 s) and <b>momentary</b> (400 ms) loudness over time, charted against the target band.</li>
<li><b>Silence</b>: gaps of 2 s or more below −60 dB; a fully silent track is a warning.</li>
</ul>
<p>Targets and grading are described in <a href="#help/loudness">Loudness target</a>.</p>`);

  add('Measurements', 'bitrate', 'Bitrate and GOP', `
<p>FileScope reads every video packet's size and timestamp to build bitrate per second, the peak, and the position of every keyframe (I-frame).</p>
<ul>
<li><b>Very variable bitrate</b>: a note when the peak second is more than 3× the average. Fine for files; a risk for constrained delivery pipes.</li>
<li><b>Long GOP</b>: a note when keyframes are more than 10 s apart: slow seeking, slow channel join if streamed, and poor segment alignment for HLS/DASH.</li>
<li>Keyframe ticks on the bitrate chart line up with quality dips, which makes keyframe pumping and starved P/B-frames easy to see.</li>
</ul>`);

  // ------------------------------------------------------------ Reports
  add('Reports', 'reading', 'Reading the report', `
<ol class="steps">
<li><h4>Verdict and headline</h4><p>One word (Excellent, Good, Fair, Poor, or a problem/warning state for file checks) and a sentence that says why. The colored dot in the report list uses the same level.</p></li>
<li><h4>Key numbers</h4><p>VMAF mean and 5th percentile, PSNR, SSIM, banding, loudness, bitrate. Hover any number in the charts for exact values.</p></li>
<li><h4>Findings</h4><p>Every issue found, most serious first: <span class="lvl-error">problem</span>, <span class="lvl-warn">warning</span>, <span class="lvl-info">note</span>. Each gives the time so you can jump to it in your player or NLE.</p></li>
<li><h4>Why the score is low</h4><p>When quality is below Good, FileScope names the likely causes (starved bitrate, scaling loss, banding, keyframe pumping, motion, dark scenes) from the measurements, not guesses.</p></li>
<li><h4>Charts over time</h4><p>Quality, PSNR, banding, bitrate with keyframe ticks, loudness with the target band, brightness, out-of-range pixels, blocking and blur, on one time axis.</p></li>
<li><h4>Worst moments</h4><p>Frame grabs of the lowest-scoring seconds (original beside this file in a full check), the most banded frame, the blockiest frame, freezes and level problems, each with engineer-level numbers for that frame: VMAF features, PSNR per plane, bitrate that second, frames since keyframe, error concentration.</p></li>
<li><h4>Encoding tips</h4><p>Concrete settings to fix what was found, with a ready-to-run FFmpeg command.</p></li>
<li><h4>Method</h4><p>Exact model, scaler, offset found, frames compared and FFmpeg version, so any result can be reproduced.</p></li>
</ol>`);

  add('Reports', 'outputs', 'Report files and where they are kept', `
<p>Each run makes a folder in <span class="mono">Documents/SI FileScope/Reports</span>. Use <b>Show folder</b> to open it.</p>
<table class="t">
<tr><th>File</th><th>Contents</th><th>For</th></tr>
<tr><td class="mono">report.html</td><td>The full interactive report, images embedded, one file</td><td>Emailing, archiving, viewing in any browser</td></tr>
<tr><td class="mono">report.pdf</td><td>White-paper style technical report: results explained on page one, test material, method, results, analysis of the lowest-scoring segments, root causes, recommendations, limitations, numbered references</td><td>Formal sign-off, vendor acceptance, clients</td></tr>
<tr><td class="mono">report.json</td><td>Every summary number, finding and setting</td><td>Scripts, dashboards, databases</td></tr>
<tr><td class="mono">frames.csv</td><td>Every metric for every frame</td><td>Excel, Python, your own charts</td></tr>
</table>
<p>The Reports tab lists every report, newest first; filter by name or verdict, open, export the PDF or delete.</p>`);

  add('Reports', 'tips', 'Fixing common problems', `
<table class="t">
<tr><th>Symptom</th><th>Likely cause</th><th>Try</th></tr>
<tr><td>Low VMAF overall, blocking</td><td>Bitrate too low for the content and resolution</td><td>Raise bitrate or lower CRF; use a slower preset; consider a lower resolution rung at this bitrate</td></tr>
<tr><td>Low VMAF, high PSNR gap on small rungs</td><td>Scaling loss rather than compression</td><td>Use a better downscaler (lanczos or spline), check the ladder's resolution/bitrate pairs</td></tr>
<tr><td>Dips every N seconds</td><td>Keyframe pumping</td><td>Enable adaptive quantisation / psy tuning; increase VBV buffer; check GOP length</td></tr>
<tr><td>Dips on fast motion</td><td>Rate control starving high-motion scenes</td><td>Capped CRF or 2-pass VBR with a higher maxrate; lookahead on</td></tr>
<tr><td>CAMBI 5+</td><td>Gradients lose dither in 8-bit encodes</td><td>Encode 10-bit (HEVC Main10, AV1, H.264 High10); add film grain or debanding; raise bitrate in dark scenes; aq-mode with dark-scene bias</td></tr>
<tr><td>VMAF NEG well below VMAF</td><td>Sharpening or contrast boost in the chain</td><td>Remove pre-processing sharpening if comparing encoders fairly</td></tr>
<tr><td>Levels out of range</td><td>Full-range content tagged limited, or graded hot</td><td>Legalise in the grade or convert range with a scale/zscale filter; fix range tags</td></tr>
<tr><td>Interlaced but flagged progressive</td><td>Deinterlacer skipped or wrong flag</td><td>Deinterlace (bwdif/yadif) or set the correct field order</td></tr>
<tr><td>Loudness off target</td><td>No normalisation in the chain</td><td>Two-pass <span class="mono">loudnorm</span> or your mix's loudness processor; recheck true peak</td></tr>
</table>`);

  // ------------------------------------------------------------ Reference
  add('More', 'running', 'What happens during a run', `
<ol class="steps">
<li><h4>Reading the file</h4><p>ffprobe reads both files' streams and timing [[ffprobe]].</p></li>
<li><h4>Scoring against the reference</h4><p>(Full check.) Finds the frame offset, scales and deinterlaces as needed, converts both to 10-bit and runs libvmaf with the chosen model plus PSNR, SSIM, MS-SSIM and CAMBI on every frame [[vmafgit]]. Usually the longest stage.</p></li>
<li><h4>Checking the picture</h4><p>One decode pass runs signalstats, idet, freezedetect, blackdetect, blockdetect and blurdetect together [[ffmpeg]].</p></li>
<li><h4>Loudness and bitrate</h4><p>Each audio track through ebur128 and silencedetect; packet sizes and keyframes from the video stream.</p></li>
<li><h4>Grabbing the worst frames</h4><p>Exact frames for every worst moment, from both files.</p></li>
<li><h4>Writing the report</h4><p>HTML, PDF, JSON and CSV into a new report folder.</p></li>
</ol>
<p>Stopping cancels FFmpeg straight away and discards the partial run. Only one analysis runs at a time.</p>`);

  add('More', 'cli', 'Command line', `
<p>The same engine runs from a terminal on Windows, Mac and Linux (FFmpeg with libvmaf 3.2.1+ next to it or on PATH). The exit code is 1 when the verdict is an error, so it can gate a delivery script.</p>
<pre class="code">sifilescope encode.mp4 --ref master.mov            # full check
sifilescope delivery.mxf --loudness a85            # file check only
sifilescope encode.mp4 --ref master.mov --viewing phone --neg --fast
sifilescope --ui                                   # this interface in a browser
sifilescope --pdf REPORT_FOLDER                    # rebuild report.pdf from report.json
sifilescope --help                                 # every option</pre>`);

  add('More', 'limits', 'Limits and accuracy', `
<ul>
<li>The two files must have the same frame rate for a full check.</li>
<li>Automatic alignment searches ±12 frames. Larger offsets (different edits, long slates) need trimming first.</li>
<li>Blocking and blur are relative measures: use them to find the worst moments in one file, not to rank different files.</li>
<li>VMAF is a prediction of average viewer opinion for one viewing condition. It does not replace looking at the picture, and it was trained on SDR entertainment content.</li>
<li>HDR VMAF needs an FFmpeg build with zimg; the bundled Windows build lacks it (see <a href="#help/viewing">Viewing condition</a>).</li>
<li>Verdict bands are guide values, not a standard.</li>
</ul>
<p>Accuracy is checked on every build by an automated suite of 46 tests that compare each measurement against an independently computed answer.</p>`);

  add('More', 'glossary', 'Glossary', `
<dl class="gl">
<dt>Bit depth</dt><dd>Bits per sample: 8-bit has 256 code values per channel, 10-bit has 1024. More bits mean smoother gradients.</dd>
<dt>BRNG</dt><dd>Percentage of pixels outside the broadcast-legal range, from FFmpeg signalstats.</dd>
<dt>Chroma subsampling</dt><dd>4:2:0, 4:2:2, 4:4:4: how much color resolution is kept relative to luma.</dd>
<dt>dBTP</dt><dd>Decibels true peak, relative to full scale, measured with oversampling.</dd>
<dt>Full reference</dt><dd>A metric that compares a test file with its original (VMAF, PSNR, SSIM). No-reference metrics look at one file.</dd>
<dt>GOP</dt><dd>Group of pictures: the frames from one keyframe to the next.</dd>
<dt>H (picture heights)</dt><dd>Viewing distance divided by screen height. 3H for HD, 1.5H for UHD in ITU-R methods.</dd>
<dt>HLG / PQ</dt><dd>The two HDR transfer functions of ITU-R BT.2100 [[bt2100]]. PQ (SMPTE ST 2084) is used by HDR10 and Dolby Vision; HLG by broadcast.</dd>
<dt>Ladder</dt><dd>The set of resolution/bitrate renditions an adaptive stream switches between.</dd>
<dt>Legal range</dt><dd>Limited/video range: 16–235 for 8-bit luma (64–940 for 10-bit) [[bt709]] [[bt2020]].</dd>
<dt>LU, LUFS, LKFS</dt><dd>Loudness units. LUFS (EBU) and LKFS (ATSC) are the same scale, relative to full scale.</dd>
<dt>Mezzanine</dt><dd>A high-quality intermediate file used as the source for distribution encodes.</dd>
<dt>Offset</dt><dd>How many frames the test file is shifted relative to the original.</dd>
<dt>Percentile (P5)</dt><dd>The value below which 5% of frames fall.</dd>
</dl>`);

  add('More', 'about', 'About and licences', `
<p><b>SI FileScope</b> by Streaming Idiot. Version <span id="aboutVer">–</span>. Measurement engine: <span class="mono" id="aboutFf">–</span>.</p>
<p>FileScope bundles <b>FFmpeg</b> (GPL build) and <b>libvmaf</b> (BSD+Patent, © Netflix), and uses <b>PDFsharp</b> (MIT) for the PDF report. VMAF is a trademark of Netflix, Inc. FileScope is not affiliated with Netflix, the EBU, the ITU, ATSC or the AES; their publications are cited for method.</p>
<p>Reports are kept in <span class="mono" id="aboutDir">Documents/SI FileScope/Reports</span>.</p>`);

  add('More', 'references', 'References', '__REFS__');

  // ------------------------------------------------------------ render helpers
  const cite = html => html.replace(/\[\[(\w+)\]\]/g, (_, k) => num[k] ? `<a class="cite" href="#help/ref-${num[k]}" title="${refs[num[k] - 1][1].replace(/"/g, '&quot;')}">[${num[k]}]</a>` : '');
  const refsHtml = `<p>Standards, papers and documentation behind FileScope's measurements and limits. Numbers match the citations throughout this help; the PDF report carries its own numbered list for the methods it uses.</p><ol class="refs">` +
    refs.map((r, i) => `<li id="ref-${i + 1}">${r[1]}${r[2] ? ` <a href="${r[2]}" target="_blank" rel="noopener">${r[2].replace(/^https?:\/\//, '')}</a>` : ''}</li>`).join('') + '</ol>';
  S.forEach(s => s.html = s.html === '__REFS__' ? refsHtml : cite(s.html));
  return { sections: S, refs };
})();
