Put Windows `ffmpeg.exe` and `ffprobe.exe` built **with libvmaf 3.2.1 or newer** (VMAF v1 models are built in) here before building the Windows app. They are embedded zipped and unpacked to `%LOCALAPPDATA%\SI FileScope` on first run.

CI downloads the BtbN static GPL build (https://github.com/BtbN/FFmpeg-Builds) and checks that a VMAF v1 model loads.

Known gap: BtbN's libvmaf is built without zimg, so the HDR VMAF models can't run. SI FileScope then measures PSNR, SSIM, MS-SSIM and banding on HDR files and says why VMAF is missing.
