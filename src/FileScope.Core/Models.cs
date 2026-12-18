namespace FileScope;

public enum Viewing { Tv, TvFar, Phone, LegacyV0 }
public enum LoudnessTarget { EbuR128, AtscA85, Streaming14, Streaming16, None }
public enum Depth { Full, Fast }

public sealed class AnalyzeOptions
{
    public string File { get; set; } = "";
    public string? Reference { get; set; }
    public Viewing Viewing { get; set; } = Viewing.Tv;
    public LoudnessTarget Loudness { get; set; } = LoudnessTarget.EbuR128;
    public Depth Depth { get; set; } = Depth.Full;
    /// <summary>Also score VMAF v0.6.1 NEG (no-enhancement-gain) next to the main model.</summary>
    public bool Neg { get; set; }
    /// <summary>Frame offset; null = find it automatically. Positive: the reference starts later (skip reference frames).</summary>
    public int? Offset { get; set; }
    public string? OutDir { get; set; }
    public int Threads { get; set; } = Math.Max(1, Environment.ProcessorCount);
    /// <summary>Decode on the GPU when it works for the file (falls back to the CPU per file).</summary>
    public bool Gpu { get; set; } = true;
}

public sealed class Progress
{
    public string Stage { get; set; } = "";
    public double Fraction { get; set; }        // 0..1 of the whole job
    public double StageFraction { get; set; }   // 0..1 of the current stage
    public double? Speed { get; set; }          // x realtime
    public string? Note { get; set; }
}

public sealed class StreamInfo
{
    public int Index { get; set; }
    public string Kind { get; set; } = "";
    public string Codec { get; set; } = "";
    public string? Profile { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public string? PixFmt { get; set; }
    public int BitDepth { get; set; } = 8;
    public double Fps { get; set; }
    public string? FrameRate { get; set; }
    public string? AvgFrameRate { get; set; }
    public bool VariableFrameRate { get; set; }
    public string? FieldOrder { get; set; }
    public string? ColorRange { get; set; }
    public string? ColorSpace { get; set; }
    public string? ColorTransfer { get; set; }
    public string? ColorPrimaries { get; set; }
    public string? Dar { get; set; }
    public long? Frames { get; set; }
    public double? StartTime { get; set; }
    public double? Duration { get; set; }
    public long? BitRate { get; set; }
    public int Channels { get; set; }
    public string? ChannelLayout { get; set; }
    public int SampleRate { get; set; }
    public string? Language { get; set; }
    public bool IsHdr => ColorTransfer is "smpte2084" or "arib-std-b67";
    public bool IsInterlaced => FieldOrder is "tt" or "bb" or "tb" or "bt";
}

public sealed class MediaInfo
{
    public string Path { get; set; } = "";
    public string Name { get; set; } = "";
    public long Size { get; set; }
    public string Format { get; set; } = "";
    public double Duration { get; set; }
    public long? BitRate { get; set; }
    public StreamInfo? Video { get; set; }
    public List<StreamInfo> Audio { get; set; } = new();
    public List<StreamInfo> Other { get; set; } = new();
    public long EstimatedFrames => Video == null ? 0 : Video.Frames ?? (long)Math.Round(Duration * Video.Fps);
}

public sealed class Summary
{
    public double Mean { get; set; }
    public double HarmonicMean { get; set; }
    public double P5 { get; set; }
    public double P1 { get; set; }
    public double Min { get; set; }
    public double Max { get; set; }
    public int MinFrame { get; set; }
    public int Count { get; set; }
}

public sealed class Moment
{
    public string Kind { get; set; } = "";      // vmaf, block, blur, freeze, black, levels, ...
    public double Time { get; set; }
    public int Frame { get; set; }
    public double? Value { get; set; }
    public double? Duration { get; set; }
    public string Text { get; set; } = "";
    public string? Image { get; set; }          // file name of the frame grab (next to the report)
    public string? Heat { get; set; }           // error heat map (difference to the original)
    public string? Crop { get; set; }           // 1:1 crop of the worst area: original | this file
    public string? Region { get; set; }         // where the worst area is
    public double? Concentration { get; set; }  // worst area's error / the picture's average error
    public Dictionary<string, double?> Metrics { get; set; } = new();
    public List<string> Why { get; set; } = new();
}

public sealed class Finding
{
    public string Level { get; set; } = "ok";   // ok, info, warn, error
    public string Area { get; set; } = "";
    public string Text { get; set; } = "";
}

public sealed class FullRefResult
{
    public string ReferencePath { get; set; } = "";
    public string Model { get; set; } = "";
    public string ModelNote { get; set; } = "";
    public string? NegModel { get; set; }
    public int Offset { get; set; }
    public string OffsetNote { get; set; } = "";
    public string Scaler { get; set; } = "none";
    public string ComparePixFmt { get; set; } = "yuv420p10le";
    public int FramesCompared { get; set; }
    public List<string> Prep { get; set; } = new();
    public Summary Vmaf { get; set; } = new();
    public Summary? Neg { get; set; }
    public Summary PsnrY { get; set; } = new();
    public Summary PsnrCb { get; set; } = new();
    public Summary PsnrCr { get; set; } = new();
    public Summary Ssim { get; set; } = new();
    public Summary MsSsim { get; set; } = new();
    public Summary Cambi { get; set; } = new();
    public bool VmafAvailable { get; set; } = true;
    public string? VmafUnavailableReason { get; set; }
    public double PsnrYuv { get; set; }         // 6:1:1 weighted mean of the Y, Cb, Cr means
}

public sealed class NoRefResult
{
    public Summary? Block { get; set; }
    public Summary? Blur { get; set; }
    public int SampleEvery { get; set; } = 1;
    public double YMin { get; set; }
    public double YMax { get; set; }
    public double OutOfRangeFramesPct { get; set; }
    public double MaxBrngPct { get; set; }
    public double? MaxSatPct { get; set; }
    public int Tff { get; set; }
    public int Bff { get; set; }
    public int Progressive { get; set; }
    public int Undetermined { get; set; }
    public List<Moment> Freezes { get; set; } = new();
    public List<Moment> Blacks { get; set; } = new();
    public double? SiMean { get; set; }
    public double? TiMean { get; set; }
}

public sealed class AudioResult
{
    public int StreamIndex { get; set; }
    public string Description { get; set; } = "";
    public double? Integrated { get; set; }
    public double? Lra { get; set; }
    public double? TruePeak { get; set; }
    public double? MaxMomentary { get; set; }
    public double? MaxShortTerm { get; set; }
    public List<Moment> Silences { get; set; } = new();
    public double? TargetLufs { get; set; }
    public double? MaxTruePeak { get; set; }
    public string TargetName { get; set; } = "";
}

public sealed class BitrateResult
{
    public double AverageKbps { get; set; }
    public double PeakKbps { get; set; }        // highest 1-second window
    public double MinKbps { get; set; }
    public int Keyframes { get; set; }
    public double AvgGopSeconds { get; set; }
    public double MaxGopSeconds { get; set; }
    public double MinGopSeconds { get; set; }
    public int AvgGopFrames { get; set; }
    public bool FixedGop { get; set; }
    public long Packets { get; set; }
    public List<double> KeyTimes { get; set; } = new();
}

/// <summary>Per-second curves for the charts.</summary>
public sealed class Series
{
    public List<double> Time { get; set; } = new();
    public Dictionary<string, List<double?>> Values { get; set; } = new();
}

public sealed class Report
{
    public string App { get; set; } = "SI FileScope";
    public string Version { get; set; } = "";
    public DateTime Created { get; set; } = DateTime.Now;
    public string FfmpegVersion { get; set; } = "";
    public string Decoding { get; set; } = "CPU";
    public double AnalysisSeconds { get; set; }
    public MediaInfo File { get; set; } = new();
    public MediaInfo? Reference { get; set; }
    public string Verdict { get; set; } = "";
    public string VerdictLevel { get; set; } = "ok";
    public string Headline { get; set; } = "";
    public List<Finding> Findings { get; set; } = new();
    public FullRefResult? FullRef { get; set; }
    public NoRefResult? NoRef { get; set; }
    public List<AudioResult> Audio { get; set; } = new();
    public BitrateResult? Bitrate { get; set; }
    public List<Moment> Moments { get; set; } = new();
    public Series Series { get; set; } = new();
    public Advice? Advice { get; set; }
    public AnalyzeOptions Options { get; set; } = new();
}
