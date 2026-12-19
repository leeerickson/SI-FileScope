using System.Globalization;
using System.Text.Json;

namespace FileScope;

public static class Probe
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static async Task<MediaInfo> RunAsync(string path, CancellationToken ct)
    {
        if (!File.Exists(path)) throw new FileNotFoundException("File not found", path);
        var json = await Ffmpeg.CaptureAsync(Ffmpeg.FfprobePath, new[] {
            "-v", "error", "-print_format", "json", "-show_format", "-show_streams", path }, ct);
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var info = new MediaInfo { Path = Path.GetFullPath(path), Name = Path.GetFileName(path), Size = new FileInfo(path).Length };
        if (root.TryGetProperty("format", out var fmt))
        {
            info.Format = Str(fmt, "format_long_name") ?? Str(fmt, "format_name") ?? "";
            info.Duration = Dbl(fmt, "duration") ?? 0;
            info.BitRate = Lng(fmt, "bit_rate");
        }
        if (root.TryGetProperty("streams", out var streams))
        {
            foreach (var s in streams.EnumerateArray())
            {
                var kind = Str(s, "codec_type") ?? "";
                var si = new StreamInfo
                {
                    Index = s.GetProperty("index").GetInt32(),
                    Kind = kind,
                    Codec = Str(s, "codec_name") ?? "?",
                    Profile = Str(s, "profile"),
                    Duration = Dbl(s, "duration"),
                    StartTime = Dbl(s, "start_time"),
                    BitRate = Lng(s, "bit_rate"),
                    Frames = Lng(s, "nb_frames"),
                };
                if (s.TryGetProperty("tags", out var tags)) si.Language = Str(tags, "language");
                if (kind == "video")
                {
                    // cover art / attached pictures are video streams too
                    if (s.TryGetProperty("disposition", out var disp) && disp.TryGetProperty("attached_pic", out var ap) && ap.GetInt32() == 1)
                    { info.Other.Add(si); continue; }
                    si.Width = Int(s, "width") ?? 0;
                    si.Height = Int(s, "height") ?? 0;
                    si.PixFmt = Str(s, "pix_fmt");
                    si.BitDepth = BitDepthOf(si.PixFmt, Int(s, "bits_per_raw_sample"));
                    si.FrameRate = Str(s, "r_frame_rate");
                    si.AvgFrameRate = Str(s, "avg_frame_rate");
                    var r = Rate(si.FrameRate); var a = Rate(si.AvgFrameRate);
                    si.Fps = a > 0 ? a : r;
                    if (r > 0 && a > 0 && Math.Abs(r - a) / r > 0.01) si.VariableFrameRate = true;
                    si.FieldOrder = Str(s, "field_order");
                    si.ColorRange = Str(s, "color_range");
                    si.ColorSpace = Str(s, "color_space");
                    si.ColorTransfer = Str(s, "color_transfer");
                    si.ColorPrimaries = Str(s, "color_primaries");
                    si.Dar = Str(s, "display_aspect_ratio");
                    if (info.Video == null) info.Video = si; else info.Other.Add(si);
                }
                else if (kind == "audio")
                {
                    si.Channels = Int(s, "channels") ?? 0;
                    si.ChannelLayout = Str(s, "channel_layout");
                    si.SampleRate = Int(s, "sample_rate") ?? 0;
                    info.Audio.Add(si);
                }
                else info.Other.Add(si);
            }
        }
        if (info.Duration <= 0 && info.Video?.Duration is double vd) info.Duration = vd;
        return info;
    }

    public static int BitDepthOf(string? pixFmt, int? raw)
    {
        if (raw is > 0) return raw.Value;
        if (pixFmt == null) return 8;
        if (pixFmt.Contains("16")) return 16;
        if (pixFmt.Contains("12")) return 12;
        if (pixFmt.Contains("10")) return 10;
        return 8;
    }

    public static double Rate(string? r)
    {
        if (string.IsNullOrEmpty(r)) return 0;
        var p = r.Split('/');
        if (p.Length == 2 && double.TryParse(p[0], NumberStyles.Float, Inv, out var n) && double.TryParse(p[1], NumberStyles.Float, Inv, out var d) && d != 0) return n / d;
        return double.TryParse(r, NumberStyles.Float, Inv, out var v) ? v : 0;
    }

    static string? Str(JsonElement e, string k) => e.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    static double? Dbl(JsonElement e, string k) => double.TryParse(Str(e, k), NumberStyles.Float, Inv, out var d) ? d : null;
    static long? Lng(JsonElement e, string k) => long.TryParse(Str(e, k), NumberStyles.Integer, Inv, out var d) ? d : null;
    static int? Int(JsonElement e, string k)
    {
        if (!e.TryGetProperty(k, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number) return v.GetInt32();
        return int.TryParse(v.GetString(), out var i) ? i : null;
    }

    /// <summary>One-line human description of a stream.</summary>
    public static string Describe(StreamInfo s)
    {
        if (s.Kind == "video")
        {
            var scan = s.IsInterlaced ? (s.FieldOrder is "tt" or "tb" ? "i TFF" : "i BFF") : "p";
            var hdr = s.ColorTransfer == "smpte2084" ? " HDR10/PQ" : s.ColorTransfer == "arib-std-b67" ? " HLG" : "";
            return $"{s.Codec.ToUpperInvariant()} {s.Profile} {s.Width}x{s.Height}{scan} {s.Fps.ToString("0.###", Inv)} fps, {s.PixFmt} ({s.BitDepth}-bit){hdr}".Replace("  ", " ");
        }
        if (s.Kind == "audio")
            return $"{s.Codec.ToUpperInvariant()} {s.ChannelLayout ?? s.Channels + " ch"} {s.SampleRate / 1000.0:0.#} kHz" + (s.Language != null && s.Language != "und" ? $" [{s.Language}]" : "");
        return $"{s.Kind} {s.Codec}";
    }
}
