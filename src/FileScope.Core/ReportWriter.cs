using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FileScope;

public static class ReportWriter
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        Converters = { new JsonStringEnumConverter(), new RoundingConverter() },
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    static readonly JsonSerializerOptions Compact = new(Json) { WriteIndented = false };

    /// <summary>Writes report.json, frames.csv, report.html (self-contained, frame grabs inlined) and report.pdf (white-paper layout).</summary>
    public static async Task WriteAllAsync(Report rep, Dictionary<string, List<double>>? fr, NoReference.VideoFrames vf, string dir, CancellationToken ct)
    {
        var json = JsonSerializer.Serialize(rep, Json);
        await File.WriteAllTextAsync(Path.Combine(dir, "report.json"), json, ct);
        await WriteCsvAsync(rep, fr, vf, Path.Combine(dir, "frames.csv"), ct);
        await File.WriteAllTextAsync(Path.Combine(dir, "report.html"), Html(rep, dir), ct);
        try { PdfReport.Write(rep, dir); }
        catch (Exception ex) { await File.WriteAllTextAsync(Path.Combine(dir, "report-pdf-error.txt"), ex.ToString(), ct); }
    }

    static async Task WriteCsvAsync(Report rep, Dictionary<string, List<double>>? fr, NoReference.VideoFrames vf, string path, CancellationToken ct)
    {
        double fps = rep.File.Video?.Fps ?? 25;
        int distLead = rep.FullRef != null ? Math.Max(0, -rep.FullRef.Offset) : 0;
        var frCols = fr?.Keys.ToList() ?? new List<string>();
        var samples = vf.Samples.ToDictionary(s => s.frame);
        int n = Math.Max(vf.Time.Count, fr != null ? fr["vmaf"].Count + distLead : 0);
        using var w = new StreamWriter(path, false, new UTF8Encoding(false));
        await w.WriteLineAsync("frame,time,timecode," + string.Join(",", frCols) + (frCols.Count > 0 ? "," : "") + "luma_min,luma_avg,luma_max,out_of_range_pct,blockiness,blur");
        double scale = rep.File.Video!.BitDepth > 8 ? Math.Pow(2, rep.File.Video.BitDepth - 8) : 1;
        var sb = new StringBuilder();
        for (int i = 0; i < n; i++)
        {
            sb.Clear();
            double t = i / fps;
            sb.Append(i).Append(',').Append(t.ToString("0.###", Inv)).Append(',').Append(Analyzer.Tc(t)).Append(',');
            foreach (var c in frCols)
            {
                int k = i - distLead;
                sb.Append(k >= 0 && k < fr![c].Count ? F(fr[c][k]) : "").Append(',');
            }
            bool hv = i < vf.Time.Count;
            sb.Append(hv ? F(vf.YMin[i] / scale) : "").Append(',').Append(hv ? F(vf.YAvg[i] / scale) : "").Append(',')
              .Append(hv ? F(vf.YMax[i] / scale) : "").Append(',').Append(hv ? F(vf.Brng[i] * 100) : "").Append(',');
            if (samples.TryGetValue(i, out var s)) sb.Append(F(s.block)).Append(',').Append(F(s.blur)); else sb.Append(',');
            await w.WriteLineAsync(sb.ToString());
        }
    }

    static string F(double d) => double.IsNaN(d) || double.IsInfinity(d) ? "" : Math.Round(d, 4).ToString(Inv);

    public static string Html(Report rep, string dir)
    {
        var tpl = WebAssets.ReadText("report.html") ?? "<html><body><pre id=data></pre><script>/*__DATA__*/</script></body></html>";
        // frame grabs go inline so the single .html file can be mailed or uploaded on its own
        var images = new Dictionary<string, string>();
        foreach (var m in rep.Moments)
            foreach (var img in new[] { m.Image, m.Heat, m.Crop })
                if (img != null && !images.ContainsKey(img) && File.Exists(Path.Combine(dir, img)))
                    images[img] = (img.EndsWith(".png") ? "data:image/png;base64," : "data:image/jpeg;base64,") + Convert.ToBase64String(File.ReadAllBytes(Path.Combine(dir, img)));
        var data = JsonSerializer.Serialize(new { report = rep, images }, Compact);
        data = data.Replace("</", "<\\/");
        return tpl.Replace("/*__DATA__*/", "window.REPORT = " + data + ";")
                  .Replace("/*__THEME__*/", WebAssets.ReadText("theme.css") ?? "")
                  .Replace("__ICON__", WebAssets.ReadText("icon.svg") ?? "")
                  .Replace("__TITLE__", System.Net.WebUtility.HtmlEncode($"{rep.File.Name}: SI FileScope report"));
    }

    /// <summary>Keeps the JSON small and readable: 4 decimals at most, non-finite numbers as null.</summary>
    sealed class RoundingConverter : JsonConverter<double>
    {
        public override double Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o) => r.TokenType == JsonTokenType.Null ? double.NaN : r.GetDouble();
        public override void Write(Utf8JsonWriter w, double v, JsonSerializerOptions o)
        {
            if (double.IsNaN(v) || double.IsInfinity(v)) w.WriteNullValue();
            else w.WriteNumberValue(Math.Round(v, 4));
        }
    }
}

/// <summary>The web interface and report template, embedded in FileScope.Core.</summary>
public static class WebAssets
{
    static readonly Dictionary<string, string> Names = typeof(WebAssets).Assembly.GetManifestResourceNames()
        .ToDictionary(n => n.Replace('\\', '/'), n => n, StringComparer.OrdinalIgnoreCase);

    /// <summary>Optional folder that overrides the embedded files (for UI work without rebuilding).</summary>
    public static string? OverrideDir { get; set; } = Environment.GetEnvironmentVariable("FILESCOPE_WEB");

    public static Stream? Open(string path)
    {
        path = path.TrimStart('/');
        if (path.Contains("..")) return null;
        if (OverrideDir != null)
        {
            var f = Path.Combine(OverrideDir, path);
            if (File.Exists(f)) return File.OpenRead(f);
        }
        return Names.TryGetValue("web/" + path, out var n) ? typeof(WebAssets).Assembly.GetManifestResourceStream(n) : null;
    }

    public static string? ReadText(string path)
    {
        using var s = Open(path);
        if (s == null) return null;
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }
}
