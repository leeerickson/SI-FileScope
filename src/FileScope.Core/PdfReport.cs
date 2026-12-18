using System.Globalization;
using PdfSharp.Drawing;
using PdfSharp.Fonts;
using PdfSharp.Pdf;

namespace FileScope;

/// <summary>
/// The report as a PDF in a white-paper layout: results explained on the first page, then test material,
/// method, results, analysis of the lowest-scoring segments, root causes, recommendations, limitations and
/// numbered references. Drawn with PDFsharp (MIT) and the embedded OFL fonts, so it works the same on every OS.
/// </summary>
public static class PdfReport
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    // ---- page and palette (print: white paper, house colours kept for accents)
    const double PW = 612, PH = 792, ML = 60, MR = 60, MT = 64, MB = 62;   // US Letter, points
    const double CW = PW - ML - MR;
    static readonly XColor Ink = XColor.FromArgb(0x1b, 0x1a, 0x2e);
    static readonly XColor Muted = XColor.FromArgb(0x5d, 0x5a, 0x78);
    static readonly XColor Rule = XColor.FromArgb(0xd8, 0xd6, 0xe4);
    static readonly XColor Faint = XColor.FromArgb(0xf3, 0xf2, 0xf8);
    static readonly XColor Navy = XColor.FromArgb(0x1c, 0x1a, 0x33);
    static readonly XColor Accent = XColor.FromArgb(0x2f, 0xb8, 0x5a);
    static readonly XColor Lime = XColor.FromArgb(0xc8, 0xf5, 0x3a);
    static readonly XColor Series1 = XColor.FromArgb(0x24, 0x8a, 0x3e);   // VMAF
    static readonly XColor Series2 = XColor.FromArgb(0x2f, 0x6f, 0xc9);   // PSNR, bitrate, loudness
    static readonly XColor Bad = XColor.FromArgb(0xc0, 0x2a, 0x3a);
    static readonly XColor Warn = XColor.FromArgb(0xb8, 0x6e, 0x00);
    static readonly XColor Good = XColor.FromArgb(0x1f, 0x8a, 0x3d);

    static readonly object FontLock = new();
    static bool _fontsReady;

    static XFont F(double size, string face = "Inter") => new(face, size, XFontStyleEx.Regular);
    static XFont B(double size) => new("Inter SemiBold", size, XFontStyleEx.Regular);
    static XFont I(double size) => new("Inter Italic", size, XFontStyleEx.Regular);
    static XFont Mono(double size) => new("IBM Plex Mono", size, XFontStyleEx.Regular);
    static XFont Display(double size) => new("Bai Jamjuree", size, XFontStyleEx.Regular);

    /// <summary>Writes report.pdf next to the other report files. Returns the path.</summary>
    public static string Write(Report rep, string dir, string? path = null)
    {
        EnsureFonts();
        path ??= Path.Combine(dir, "report.pdf");
        var w = new Writer(rep, dir);
        w.Build();
        w.Save(path);
        return path;
    }

    static void EnsureFonts()
    {
        lock (FontLock)
        {
            if (_fontsReady) return;
            if (GlobalFontSettings.FontResolver is not EmbeddedFonts)
            {
                try { GlobalFontSettings.FontResolver = new EmbeddedFonts(); } catch (InvalidOperationException) { }
            }
            _fontsReady = true;
        }
    }

    sealed class EmbeddedFonts : IFontResolver
    {
        static readonly Dictionary<string, string> Faces = new(StringComparer.OrdinalIgnoreCase)
        {
            ["Inter"] = "Inter-Regular", ["Inter SemiBold"] = "Inter-SemiBold", ["Inter Italic"] = "Inter-Italic",
            ["Bai Jamjuree"] = "BaiJamjuree-SemiBold", ["IBM Plex Mono"] = "IBMPlexMono-Regular",
        };
        public FontResolverInfo? ResolveTypeface(string familyName, bool bold, bool italic)
        {
            if (Faces.TryGetValue(familyName, out var face))
            {
                if (face == "Inter-Regular" && bold) face = "Inter-SemiBold";
                else if (face == "Inter-Regular" && italic) face = "Inter-Italic";
                return new FontResolverInfo(face);
            }
            return new FontResolverInfo(bold ? "Inter-SemiBold" : "Inter-Regular");
        }
        public byte[]? GetFont(string faceName)
        {
            using var s = typeof(PdfReport).Assembly.GetManifestResourceStream("fonts/" + faceName + ".ttf");
            if (s == null) return null;
            using var ms = new MemoryStream(); s.CopyTo(ms); return ms.ToArray();
        }
    }

    // =====================================================================================================
    sealed class Writer
    {
        readonly Report R;
        readonly string Dir;
        readonly PdfDocument Doc = new();
        PdfPage _page = null!;
        XGraphics G = null!;
        double Y;
        int _fig, _tab;
        readonly List<(int n, string text)> Refs = new();
        readonly Dictionary<string, int> RefIds = new();

        public Writer(Report r, string dir) { R = r; Dir = dir; }

        public void Save(string path)
        {
            G?.Dispose();
            // running header and footer on every page but the first
            int total = Doc.PageCount;
            for (int i = 0; i < total; i++)
            {
                using var g = XGraphics.FromPdfPage(Doc.Pages[i], XGraphicsPdfPageOptions.Append);
                if (i > 0)
                {
                    g.DrawString("SI FileScope  ·  Video Quality Assessment", F(7.5), new XSolidBrush(Muted), new XPoint(ML, 40));
                    var t = Trunc(g, R.File.Name, F(7.5), 260);
                    g.DrawString(t, F(7.5), new XSolidBrush(Muted), new XRect(ML, 33, CW, 10), XStringFormats.TopRight);
                    g.DrawLine(new XPen(Rule, 0.5), ML, 46, PW - MR, 46);
                }
                g.DrawLine(new XPen(Rule, 0.5), ML, PH - 44, PW - MR, PH - 44);
                g.DrawString($"Report {Id}  ·  generated {R.Created.ToString("yyyy-MM-dd HH:mm", Inv)}  ·  SI FileScope {R.Version}", F(7), new XSolidBrush(Muted), new XPoint(ML, PH - 32));
                g.DrawString($"Page {i + 1} of {total}", F(7), new XSolidBrush(Muted), new XRect(ML, PH - 39, CW, 10), XStringFormats.TopRight);
            }
            Doc.Info.Title = $"Video quality assessment: {R.File.Name}";
            Doc.Info.Author = "SI FileScope";
            Doc.Info.Subject = "Full-reference and no-reference video quality measurements";
            Doc.Info.Creator = $"SI FileScope {R.Version}";
            Doc.Save(path);
        }

        string Id => new DirectoryInfo(Dir).Name;

        // ------------------------------------------------------------------------------- layout primitives
        void NewPage()
        {
            G?.Dispose();
            _page = Doc.AddPage();
            _page.Width = XUnit.FromPoint(PW); _page.Height = XUnit.FromPoint(PH);
            G = XGraphics.FromPdfPage(_page);
            Y = MT;
        }

        void Need(double h) { if (Y + h > PH - MB) NewPage(); }

        static string Trunc(XGraphics g, string s, XFont f, double w)
        {
            if (g.MeasureString(s, f).Width <= w) return s;
            while (s.Length > 4 && g.MeasureString(s + "…", f).Width > w) s = s[..^1];
            return s + "…";
        }

        List<string> Wrap(string text, XFont f, double width)
        {
            var lines = new List<string>();
            foreach (var para in text.Replace("\r", "").Split('\n'))
            {
                var words = para.Split(' ');
                var cur = "";
                foreach (var word0 in words)
                {
                    var word = word0;
                    var trial = cur.Length == 0 ? word : cur + " " + word;
                    if (G.MeasureString(trial, f).Width <= width) { cur = trial; continue; }
                    if (cur.Length > 0) lines.Add(cur);
                    // a single word wider than the line (paths, commands): break it
                    while (G.MeasureString(word, f).Width > width && word.Length > 1)
                    {
                        int k = word.Length;
                        while (k > 1 && G.MeasureString(word[..k], f).Width > width) k--;
                        lines.Add(word[..k]); word = word[k..];
                    }
                    cur = word;
                }
                lines.Add(cur);
            }
            return lines;
        }

        double TextHeight(string text, XFont f, double width, double lead = 1.42) => Wrap(text, f, width).Count * f.Size * lead;

        /// <summary>Draws wrapped text at (x, Y), moving Y down. Breaks across pages line by line.</summary>
        void Text(string text, XFont f, XColor c, double x = ML, double width = CW, double lead = 1.42, double after = 6)
        {
            var br = new XSolidBrush(c);
            foreach (var line in Wrap(text, f, width))
            {
                Need(f.Size * lead);
                G.DrawString(line, f, br, new XPoint(x, Y + f.Size));
                Y += f.Size * lead;
            }
            Y += after;
        }

        void Para(string text) => Text(text, F(9.5), Ink, after: 7);

        void Bullets(IEnumerable<string> items, XFont? f = null, XColor? c = null)
        {
            f ??= F(9.2);
            foreach (var it in items)
            {
                Need(f.Size * 1.5);
                G.DrawEllipse(new XSolidBrush(Accent), ML + 3, Y + f.Size * 0.55, 3.2, 3.2);
                Text(it, f, c ?? Ink, ML + 13, CW - 13, after: 2.5);
            }
            Y += 4;
        }

        int _h1, _h2;
        void H1(string title)
        {
            _h1++; _h2 = 0;
            Need(70);
            Y += 8;
            G.DrawString($"{_h1}", Display(15), new XSolidBrush(Accent), new XPoint(ML, Y + 15));
            G.DrawString(title, Display(15), new XSolidBrush(Navy), new XPoint(ML + 22, Y + 15));
            Y += 22;
            G.DrawLine(new XPen(Rule, 0.8), ML, Y, PW - MR, Y);
            Y += 10;
        }

        void H2(string title)
        {
            _h2++;
            Need(48);
            Y += 4;
            G.DrawString($"{_h1}.{_h2}  {title}", B(10.5), new XSolidBrush(Navy), new XPoint(ML, Y + 10.5));
            Y += 18;
        }

        int Cite(string key, string text)
        {
            if (RefIds.TryGetValue(key, out var n)) return n;
            n = Refs.Count + 1; RefIds[key] = n; Refs.Add((n, text)); return n;
        }

        // ---- tables: first row is the header; numeric columns right-aligned
        void Table(string? caption, IList<string[]> rows, double[] widths, bool[]? right = null, double size = 8.4, bool header = true, bool zebra = true)
        {
            double total = widths.Sum();
            var ws = widths.Select(w => w / total * CW).ToArray();
            var fb = B(size); var fr = F(size);
            // keep a table that fits on one page together
            double totalH = caption != null ? 20 : 0;
            for (int r = 0; r < rows.Count; r++)
            {
                var font = header && r == 0 ? fb : fr;
                int maxLines = 1;
                for (int c = 0; c < ws.Length; c++) maxLines = Math.Max(maxLines, Wrap(c < rows[r].Length ? rows[r][c] ?? "" : "", font, ws[c] - 8).Count);
                totalH += maxLines * size * 1.35 + 7;
            }
            if (totalH < PH - MT - MB - 40 && Y + totalH > PH - MB) NewPage();
            if (caption != null)
            {
                _tab++;
                Need(40);
                Text($"Table {_tab}. {caption}", I(8.4), Muted, after: 3);
            }
            for (int r = 0; r < rows.Count; r++)
            {
                bool isHead = header && r == 0;
                var font = isHead ? fb : fr;
                double h = 0;
                var wrapped = new List<List<string>>();
                for (int c = 0; c < ws.Length; c++)
                {
                    var cell = c < rows[r].Length ? rows[r][c] ?? "" : "";
                    var lines = Wrap(cell, font, ws[c] - 8);
                    wrapped.Add(lines);
                    h = Math.Max(h, lines.Count * size * 1.35);
                }
                h += 7;
                if (Y + h > PH - MB)
                {
                    NewPage();
                    if (header && r > 0) { var save = rows[0]; Row(save, ws, fb, size, true, right, Wrap); }
                }
                if (isHead) G.DrawRectangle(new XSolidBrush(Navy), ML, Y, CW, h);
                else if (zebra && r % 2 == 0) G.DrawRectangle(new XSolidBrush(Faint), ML, Y, CW, h);
                double x = ML;
                for (int c = 0; c < ws.Length; c++)
                {
                    double ty = Y + 4 + size;
                    foreach (var line in wrapped[c])
                    {
                        var br = new XSolidBrush(isHead ? XColors.White : (c == 0 ? Ink : Ink));
                        if (right != null && c < right.Length && right[c])
                            G.DrawString(line, font, br, new XRect(x, ty - size, ws[c] - 5, size * 1.3), XStringFormats.TopRight);
                        else G.DrawString(line, font, br, new XPoint(x + 5, ty));
                        ty += size * 1.35;
                    }
                    x += ws[c];
                }
                Y += h;
                G.DrawLine(new XPen(Rule, 0.4), ML, Y, PW - MR, Y);
            }
            Y += 10;
        }

        void Row(string[] row, double[] ws, XFont f, double size, bool head, bool[]? right, Func<string, XFont, double, List<string>> wrap)
        {
            double h = 0;
            var wrapped = new List<List<string>>();
            for (int c = 0; c < ws.Length; c++) { var l = wrap(c < row.Length ? row[c] : "", f, ws[c] - 8); wrapped.Add(l); h = Math.Max(h, l.Count * size * 1.35); }
            h += 7;
            G.DrawRectangle(new XSolidBrush(Navy), ML, Y, CW, h);
            double x = ML;
            for (int c = 0; c < ws.Length; c++)
            {
                double ty = Y + 4 + size;
                foreach (var line in wrapped[c])
                {
                    if (right != null && c < right.Length && right[c]) G.DrawString(line, f, XBrushes.White, new XRect(x, ty - size, ws[c] - 5, size * 1.3), XStringFormats.TopRight);
                    else G.DrawString(line, f, XBrushes.White, new XPoint(x + 5, ty));
                    ty += size * 1.35;
                }
                x += ws[c];
            }
            Y += h;
        }

        void KeyValue(string? caption, IList<(string k, string v)> rows) =>
            Table(caption, rows.Select(r => new[] { r.k, r.v }).ToList(), new[] { 1.0, 2.6 }, header: false);

        /// <summary>Picture scaled to the given width, with a numbered caption under it.</summary>
        void Figure(string? file, string caption, double width = CW, double maxH = 300)
        {
            if (file == null) return;
            var p = Path.Combine(Dir, file);
            if (!File.Exists(p)) return;
            XImage img;
            try { img = XImage.FromFile(p); } catch { return; }
            using (img)
            {
                double w = width, h = w * img.PixelHeight / Math.Max(1, img.PixelWidth);
                if (h > maxH) { h = maxH; w = h * img.PixelWidth / Math.Max(1, img.PixelHeight); }
                _fig++;
                var cap = $"Figure {_fig}. {caption}";
                Need(h + TextHeight(cap, I(8.2), CW) + 14);
                double x = ML + (CW - w) / 2;
                G.DrawImage(img, x, Y, w, h);
                G.DrawRectangle(new XPen(Rule, 0.5), x, Y, w, h);
                Y += h + 5;
                Text(cap, I(8.2), Muted, after: 10);
            }
        }

        // ------------------------------------------------------------------------------- charts
        sealed record Line(List<double?> Values, XColor Color, string Label);

        /// <summary>One-axis line chart over the file's seconds. Reference lines are labelled at the right edge.</summary>
        void Chart(string caption, string yLabel, IList<Line> lines, double? yMin = null, double? yMax = null,
                   IList<(double v, string label)>? refs = null, IList<double>? marks = null, Func<double, string>? fmt = null, double h = 150)
        {
            var t = R.Series.Time;
            if (t.Count < 2 || lines.All(l => l.Values.All(v => v == null))) return;
            fmt ??= v => v.ToString("0.#", Inv);
            var all = lines.SelectMany(l => l.Values).Where(v => v is double d && !double.IsNaN(d)).Select(v => v!.Value).ToList();
            if (refs != null) all.AddRange(refs.Select(r => r.v));
            double lo = yMin ?? Math.Floor(all.Min()), hi = yMax ?? Math.Ceiling(all.Max());
            if (hi - lo < 1e-9) { hi = lo + 1; }
            var (ticks, step) = NiceTicks(lo, hi, 5);
            if (yMin == null) lo = ticks.First();
            if (yMax == null) hi = ticks.Last();

            _fig++;
            var cap = $"Figure {_fig}. {caption}";
            Need(h + 50 + TextHeight(cap, I(8.2), CW));
            double x0 = ML + 40, x1 = PW - MR - 56, y0 = Y + 6, y1 = Y + h;
            double tMax = Math.Max(t.Last() + 1, 1);
            double X(double s) => x0 + (x1 - x0) * s / tMax;
            double Yv(double v) => y1 - (y1 - y0) * (Math.Clamp(v, lo, hi) - lo) / (hi - lo);

            var gridPen = new XPen(Rule, 0.4);
            var axisBr = new XSolidBrush(Muted);
            var ft = F(7);
            foreach (var tk in ticks)
            {
                if (tk < lo - 1e-9 || tk > hi + 1e-9) continue;
                G.DrawLine(gridPen, x0, Yv(tk), x1, Yv(tk));
                G.DrawString(fmt(tk), ft, axisBr, new XRect(ML, Yv(tk) - 4, 36, 9), XStringFormats.TopRight);
            }
            // time axis: about 8 ticks on whole seconds
            double ts = NiceStep(tMax / 8);
            for (double s = 0; s <= tMax + 1e-9; s += ts)
            {
                G.DrawLine(gridPen, X(s), y1, X(s), y1 + 3);
                G.DrawString(Analyzer.Tc(s).Split('.')[0], ft, axisBr, new XRect(X(s) - 20, y1 + 5, 40, 9), XStringFormats.TopCenter);
            }
            G.DrawLine(new XPen(Muted, 0.6), x0, y1, x1, y1);
            G.DrawString(yLabel, F(7.2), axisBr, new XPoint(x0, y0 - 2));

            if (marks != null)
                foreach (var m in marks)
                    G.DrawLine(new XPen(XColor.FromArgb(120, Bad), 0.6) { DashStyle = XDashStyle.Dash }, X(m + 0.5), y0, X(m + 0.5), y1);

            foreach (var l in lines)
            {
                var pen = new XPen(l.Color, 1.3) { LineJoin = XLineJoin.Round, LineCap = XLineCap.Round };
                var pts = new List<XPoint>();
                for (int i = 0; i < Math.Min(t.Count, l.Values.Count); i++)
                {
                    if (l.Values[i] is double v && !double.IsNaN(v)) pts.Add(new XPoint(X(t[i] + 0.5), Yv(v)));
                    else { if (pts.Count > 1) G.DrawLines(pen, pts.ToArray()); pts.Clear(); }
                }
                if (pts.Count > 1) G.DrawLines(pen, pts.ToArray());
                else if (pts.Count == 1) G.DrawEllipse(new XSolidBrush(l.Color), pts[0].X - 1.5, pts[0].Y - 1.5, 3, 3);
            }
            if (refs != null)
                foreach (var (v, label) in refs)
                {
                    G.DrawLine(new XPen(Muted, 0.7) { DashStyle = XDashStyle.Dot }, x0, Yv(v), x1, Yv(v));
                    G.DrawString(label, F(6.8), axisBr, new XPoint(x1 + 4, Yv(v) + 2.5));
                }
            // legend (only when more than one line)
            if (lines.Count > 1)
            {
                double lx = x0 + 120;
                foreach (var l in lines)
                {
                    G.DrawLine(new XPen(l.Color, 2), lx, y0 - 5, lx + 12, y0 - 5);
                    G.DrawString(l.Label, F(7), new XSolidBrush(Ink), new XPoint(lx + 16, y0 - 2));
                    lx += 30 + G.MeasureString(l.Label, F(7)).Width;
                }
            }
            Y = y1 + 20;
            Text(cap, I(8.2), Muted, after: 12);
        }

        static double NiceStep(double raw)
        {
            if (raw <= 0) return 1;
            double p = Math.Pow(10, Math.Floor(Math.Log10(raw)));
            double f = raw / p;
            return (f <= 1 ? 1 : f <= 2 ? 2 : f <= 5 ? 5 : 10) * p;
        }

        static (List<double>, double) NiceTicks(double lo, double hi, int n)
        {
            double step = NiceStep((hi - lo) / n);
            var list = new List<double>();
            for (double v = Math.Floor(lo / step) * step; v <= Math.Ceiling(hi / step) * step + step * 0.01; v += step) list.Add(Math.Round(v, 6));
            return (list, step);
        }

        // ------------------------------------------------------------------------------- formatting helpers
        static string N(double? v, string f = "0.0") => v is double d && !double.IsNaN(d) && !double.IsInfinity(d) ? d.ToString(f, Inv) : "–";
        static string Kbps(double? k) => k is not double d || double.IsNaN(d) ? "–" : d >= 1000 ? (d / 1000).ToString("0.00", Inv) + " Mb/s" : d.ToString("0", Inv) + " kb/s";
        static string Codec(string c) => c switch { "h264" => "H.264/AVC", "hevc" => "H.265/HEVC", "av1" => "AV1", "vp9" => "VP9", "mpeg2video" => "MPEG-2", "prores" => "Apple ProRes", "dnxhd" => "Avid DNxHD/HR", _ => c.ToUpperInvariant() };
        static string Range(string? r) => r == "pc" ? "full" : r == "tv" ? "limited" : "untagged";
        static string Dur(double s) => s >= 3600 ? $"{(int)(s / 3600)} h {(int)(s % 3600 / 60)} min" : s >= 60 ? $"{(int)(s / 60)} min {(int)(s % 60)} s" : s.ToString("0.0", Inv) + " s";

        string VideoLine(MediaInfo m)
        {
            var v = m.Video;
            if (v == null) return m.Name;
            return $"{Codec(v.Codec)}{(v.Profile != null ? " " + v.Profile : "")}, {v.Width}×{v.Height}, {v.Fps.ToString("0.###", Inv)} fps, {v.BitDepth}-bit {v.PixFmt}";
        }

        // ------------------------------------------------------------------------------- document
        public void Build()
        {
            NewPage();
            Cover();
            Material();
            Method();
            Results();
            Segments();
            Causes();
            Recommendations();
            Limitations();
            References();
            Appendix();
        }

        bool HasFr => R.FullRef != null;
        bool HasVmaf => R.FullRef is { VmafAvailable: true };

        void Cover()
        {
            // title band
            G.DrawRectangle(new XSolidBrush(Navy), 0, 0, PW, 150);
            G.DrawRectangle(new XLinearGradientBrush(new XPoint(0, 0), new XPoint(PW, 0), Lime, Accent), 0, 150, PW, 4);
            double x = ML;
            G.DrawString("SI", Display(22), XBrushes.White, new XPoint(x, 58));
            x += G.MeasureString("SI ", Display(22)).Width;
            G.DrawString("FileScope", Display(22), new XSolidBrush(Lime), new XPoint(x, 58));
            G.DrawString("VIDEO QUALITY ASSESSMENT REPORT", B(8.5), new XSolidBrush(XColor.FromArgb(0xa9, 0xa5, 0xc4)), new XPoint(ML, 84));
            var title = Trunc(G, R.File.Name, Display(17), CW);
            G.DrawString(title, Display(17), XBrushes.White, new XPoint(ML, 112));
            G.DrawString(HasFr ? $"Full-reference assessment against {Trunc(G, R.Reference!.Name, F(9), CW - 170)}" : "No-reference assessment (no original supplied)",
                F(9), new XSolidBrush(XColor.FromArgb(0xa9, 0xa5, 0xc4)), new XPoint(ML, 132));
            Y = 172;

            // document facts
            var facts = new (string, string)[]
            {
                ("Report ID", Id),
                ("Date", R.Created.ToString("d MMMM yyyy, HH:mm", Inv)),
                ("Software", $"SI FileScope {R.Version} with FFmpeg {ShortFfmpeg()}"),
                ("Method", HasVmaf ? $"VMAF ({R.FullRef!.Model}), PSNR, SSIM, MS-SSIM, CAMBI; picture, bitrate and loudness checks" :
                           HasFr ? "PSNR, SSIM, MS-SSIM, CAMBI (VMAF unavailable for this material); picture, bitrate and loudness checks" :
                           "No-reference picture checks, bitrate structure and loudness"),
            };
            double fy = Y;
            foreach (var (k, v) in facts)
            {
                G.DrawString(k.ToUpperInvariant(), B(6.8), new XSolidBrush(Muted), new XPoint(ML, fy + 7));
                G.DrawString(Trunc(G, v, F(8.6), CW - 80), F(8.6), new XSolidBrush(Ink), new XPoint(ML + 80, fy + 7.5));
                fy += 14;
            }
            Y = fy + 10;

            // key numbers
            var tiles = new List<(string label, string value, string sub, XColor color)>();
            var fr = R.FullRef;
            if (HasVmaf) tiles.Add(("VMAF mean", N(fr!.Vmaf.Mean), $"5th pct {N(fr.Vmaf.P5)} · min {N(fr.Vmaf.Min)}", LevelColor(R.VerdictLevel)));
            if (fr != null) tiles.Add(("PSNR-Y", N(fr.PsnrY.Mean, "0.00") + " dB", $"YUV 6:1:1 {N(fr.PsnrYuv, "0.00")} dB", Ink));
            if (fr != null) tiles.Add(("SSIM", N(fr.Ssim.Mean, "0.0000"), $"MS-SSIM {N(fr.MsSsim.Mean, "0.0000")}", Ink));
            if (R.Bitrate != null) tiles.Add(("Video bitrate", Kbps(R.Bitrate.AverageKbps), $"peak 1 s {Kbps(R.Bitrate.PeakKbps)}", Ink));
            if (R.Audio.Count > 0 && R.Audio[0].Integrated is double li) tiles.Add(("Loudness", li < -70 ? "silent" : li.ToString("0.0", Inv) + " LUFS", R.Audio[0].TargetLufs is double tl ? $"target {tl:0} LUFS" : "no target", Ink));
            if (tiles.Count < 5 && R.NoRef?.Block != null) tiles.Add(("Blockiness", N(R.NoRef.Block.Mean), $"max {N(R.NoRef.Block.Max)}", Ink));
            if (tiles.Count > 0)
            {
                double tw = (CW - (tiles.Count - 1) * 8) / tiles.Count, th = 58;
                double tx = ML;
                foreach (var t in tiles)
                {
                    G.DrawRoundedRectangle(new XPen(Rule, 0.7), new XSolidBrush(Faint), tx, Y, tw, th, 6, 6);
                    G.DrawString(t.label.ToUpperInvariant(), B(6.6), new XSolidBrush(Muted), new XPoint(tx + 9, Y + 14));
                    // big number, smaller unit after it, so long values still fit
                    var parts = t.value.Split(' ', 2);
                    var big = Display(16); var small = F(8);
                    G.DrawString(parts[0], big, new XSolidBrush(t.color), new XPoint(tx + 9, Y + 36));
                    if (parts.Length > 1) G.DrawString(parts[1], small, new XSolidBrush(t.color), new XPoint(tx + 9 + G.MeasureString(parts[0] + " ", big).Width, Y + 36));
                    G.DrawString(Trunc(G, t.sub, F(6.8), tw - 14), F(6.8), new XSolidBrush(Muted), new XPoint(tx + 9, Y + 50));
                    tx += tw + 8;
                }
                Y += th + 16;
            }

            // verdict line
            var vc = LevelColor(R.VerdictLevel);
            G.DrawRectangle(new XSolidBrush(vc), ML, Y, 4, 30);
            G.DrawString("Overall result: " + R.Verdict, B(11), new XSolidBrush(vc), new XPoint(ML + 12, Y + 12));
            G.DrawString(Trunc(G, R.Headline, F(8.6), CW - 14), F(8.6), new XSolidBrush(Ink), new XPoint(ML + 12, Y + 26));
            Y += 44;

            // results explained
            G.DrawString("Results explained", Display(13), new XSolidBrush(Navy), new XPoint(ML, Y + 13));
            Y += 22;
            foreach (var p in Explanation()) Para(p);
        }

        string ShortFfmpeg() => (R.FfmpegVersion ?? "").Split(' ').FirstOrDefault(s => s.Length > 0 && char.IsDigit(s[0]) || s.StartsWith("N-")) ?? R.FfmpegVersion ?? "";

        static XColor LevelColor(string l) => l switch { "error" => Bad, "warn" => Warn, _ => Good };

        string Band(double vmaf) { double k = R.FullRef!.Model.Contains("3d0h_2160") ? 1.1 : 1; return vmaf >= 93 * k ? "Excellent" : vmaf >= 85 * k ? "Good" : vmaf >= 75 * k ? "Fair" : "Poor"; }

        /// <summary>The front-page paragraphs: what was measured, what it means, why, and what to do.</summary>
        List<string> Explanation()
        {
            var ps = new List<string>();
            var v = R.File.Video;
            var fr = R.FullRef;
            string kb = R.Bitrate != null ? $", averaging {Kbps(R.Bitrate.AverageKbps)}" : "";
            if (fr != null && R.Reference != null)
            {
                string scaled = fr.Scaler != "none" ? $" The test file was scaled to the reference frame size ({fr.Scaler}) before comparison." : "";
                ps.Add($"This report assesses the picture and sound quality of {R.File.Name} ({VideoLine(R.File)}{kb}; {Dur(R.File.Duration)}) by comparing it frame by frame with the reference {R.Reference.Name} ({VideoLine(R.Reference)}). "
                     + $"{fr.FramesCompared:N0} frames were compared after aligning the two files with an offset of {fr.Offset} frame{(Math.Abs(fr.Offset) == 1 ? "" : "s")}.{scaled}");
                if (HasVmaf)
                {
                    var s = fr.Vmaf;
                    ps.Add($"The encode scored a mean VMAF of {N(s.Mean)} on the {fr.Model} model ({fr.ModelNote}), which falls in the \"{Band(s.Mean)}\" band used in this report. "
                         + $"The harmonic mean is {N(s.HarmonicMean)}, the 5th percentile {N(s.P5)} and the lowest frame {N(s.Min)} at {Analyzer.Tc(s.MinFrame / (v?.Fps ?? 25))} (frame {s.MinFrame}). "
                         + (s.Mean - s.P5 > 8 ? $"The {N(s.Mean - s.P5)}-point gap between the mean and the 5th percentile shows that quality is uneven: most of the file is better than the average suggests, but some passages are clearly worse. "
                                             : "The mean and the 5th percentile are close, so quality is consistent across the file. ")
                         + $"Objective fidelity agrees: PSNR-Y averages {N(fr.PsnrY.Mean, "0.00")} dB and SSIM {N(fr.Ssim.Mean, "0.0000")}"
                         + (fr.Cambi.Mean > 0 ? $"; banding (CAMBI) averages {N(fr.Cambi.Mean, "0.00")} with a peak of {N(fr.Cambi.Max, "0.00")} on a 0 to 24 scale, where about 5 is where banding starts to be noticed." : "."));
                }
                else
                {
                    ps.Add($"VMAF could not be measured for this material ({fr.VmafUnavailableReason}). The fidelity metrics are: PSNR-Y {N(fr.PsnrY.Mean, "0.00")} dB (5th percentile {N(fr.PsnrY.P5, "0.00")} dB), SSIM {N(fr.Ssim.Mean, "0.0000")}, MS-SSIM {N(fr.MsSsim.Mean, "0.0000")}.");
                }
            }
            else
            {
                ps.Add($"This report checks {R.File.Name} ({VideoLine(R.File)}{kb}; {Dur(R.File.Duration)}) without a reference. Without the original, no fidelity score such as VMAF or PSNR can be given; "
                     + "the results below are indicators of visible faults (blocking, blur, levels, freezes, black frames, interlacing) and of the bitrate and loudness structure.");
            }
            var ad = R.Advice;
            if (ad != null && ad.Causes.Count > 0)
            {
                var c0 = ad.Causes[0];
                var others = ad.Causes.Skip(1).Take(3).Select(c => LowerFirst(c.Title)).ToList();
                ps.Add($"The main reason for the result is: {LowerFirst(c0.Title)}. {c0.Evidence}"
                     + (others.Count > 0 ? $" Other contributing factors: {string.Join("; ", others)}." : "")
                     + " Section 5 gives the evidence for each factor and Section 4 examines the lowest-scoring passages in detail.");
            }
            var issues = R.Findings.Where(f => f.Level is "error" or "warn").Select(f => f.Text).Take(3).ToList();
            if (issues.Count > 0 && (ad == null || ad.Causes.Count == 0))
                ps.Add("Issues found: " + string.Join(" ", issues));
            if (R.Audio.Count > 0 && R.Audio[0].Integrated is double li && li > -70)
            {
                var a = R.Audio[0];
                string tgt = a.TargetLufs is double t ? (Math.Abs(li - t) <= 1 ? $", within ±1 LU of the {a.TargetName} target of {t:0} LUFS" : $", {Math.Abs(li - t):0.0} LU {(li > t ? "above" : "below")} the {a.TargetName} target of {t:0} LUFS") : "";
                ps.Add($"Audio: integrated loudness is {li:0.0} LUFS{tgt}; true peak {N(a.TruePeak)} dBTP, loudness range {N(a.Lra)} LU.");
            }
            if (ad != null)
            {
                string rec = ad.RecommendedKbps is double rk ? $" For this content we estimate that about {Kbps(rk)} is needed for a good result with the same codec and frame size." : "";
                var first = ad.Tips.Take(3).Select(t => t.Title.TrimEnd('.') + ".").ToList();
                if (first.Count > 0 || rec.Length > 0)
                    ps.Add($"Recommended actions: {string.Join(" ", first)}{(first.Count > 0 && ad.Tips[0].Area == "Bitrate" ? "" : rec)} Section 6 lists the settings and a ready-to-run FFmpeg command.");
            }
            return ps;
        }

        static string LowerFirst(string s) => s.Length > 1 && char.IsUpper(s[0]) && !char.IsUpper(s[1]) ? char.ToLowerInvariant(s[0]) + s[1..] : s;

        void Material()
        {
            NewPage();
            H1("Test material");
            Para(HasFr ? "Two files were examined: the file under test and the reference (the original or master it was made from). All times in this report are on the test file's timeline."
                       : "One file was examined. No reference was supplied, so only no-reference measurements were made.");
            Table("Properties of the examined files, from ffprobe.", FileRows(), HasFr ? new[] { 1.1, 1.8, 1.8 } : new[] { 1.1, 2.6 });
        }

        List<string[]> FileRows()
        {
            var cols = new List<MediaInfo> { R.File };
            if (R.Reference != null) cols.Add(R.Reference);
            var rows = new List<string[]> { new[] { "Property" }.Concat(cols.Select((_, i) => i == 0 ? "Test file" : "Reference")).ToArray() };
            void Add(string k, Func<MediaInfo, string> f) => rows.Add(new[] { k }.Concat(cols.Select(f)).ToArray());
            Add("File name", m => m.Name);
            Add("Container", m => m.Format);
            Add("Size", m => (m.Size / 1048576.0).ToString("0.0", Inv) + " MiB");
            Add("Duration", m => $"{Analyzer.Tc(m.Duration)} ({Dur(m.Duration)})");
            Add("Overall bitrate", m => m.BitRate is long b ? Kbps(b / 1000.0) : "–");
            Add("Video codec", m => m.Video == null ? "–" : Codec(m.Video.Codec) + (m.Video.Profile != null ? ", " + m.Video.Profile : ""));
            Add("Frame size", m => m.Video == null ? "–" : $"{m.Video.Width}×{m.Video.Height}{(m.Video.Dar != null ? " (DAR " + m.Video.Dar + ")" : "")}");
            Add("Frame rate", m => m.Video == null ? "–" : m.Video.Fps.ToString("0.###", Inv) + " fps" + (m.Video.VariableFrameRate ? " (variable)" : ""));
            Add("Scan", m => m.Video?.FieldOrder ?? "unknown");
            Add("Pixel format", m => m.Video == null ? "–" : $"{m.Video.PixFmt}, {m.Video.BitDepth}-bit");
            Add("Colour", m => m.Video == null ? "–" : $"{m.Video.ColorPrimaries ?? "?"} primaries, {m.Video.ColorTransfer ?? "?"} transfer, {m.Video.ColorSpace ?? "?"} matrix, {Range(m.Video.ColorRange)} range");
            Add("Frames", m => m.EstimatedFrames.ToString("N0", Inv));
            int na = cols.Max(m => m.Audio.Count);
            for (int i = 0; i < na; i++)
            {
                int k = i;
                Add($"Audio {i + 1}", m => k < m.Audio.Count ? $"{m.Audio[k].Codec.ToUpperInvariant()} {m.Audio[k].ChannelLayout ?? m.Audio[k].Channels + " ch"}, {(m.Audio[k].SampleRate / 1000.0).ToString("0.0", Inv)} kHz{(m.Audio[k].BitRate is long b ? ", " + Kbps(b / 1000.0) : "")}" : "–");
            }
            return rows;
        }

        void Method()
        {
            H1("Method");
            var fr = R.FullRef;
            int rVmaf = Cite("vmaf", "Z. Li, A. Aaron, I. Katsavounidis, A. Moorthy, M. Manohara. \"Toward A Practical Perceptual Video Quality Metric.\" Netflix Technology Blog, 2016.");
            int rVmafGit = Cite("vmafgit", "Netflix. VMAF: Video Multi-Method Assessment Fusion, libvmaf and model documentation (resource/doc/models.md, models_v1.md). https://github.com/Netflix/vmaf");
            if (fr != null)
            {
                H2("Full-reference metrics");
                int rSsim = Cite("ssim", "Z. Wang, A. C. Bovik, H. R. Sheikh, E. P. Simoncelli. \"Image quality assessment: from error visibility to structural similarity.\" IEEE Transactions on Image Processing, 13(4):600-612, 2004.");
                int rMs = Cite("msssim", "Z. Wang, E. P. Simoncelli, A. C. Bovik. \"Multiscale structural similarity for image quality assessment.\" Proc. 37th Asilomar Conference on Signals, Systems and Computers, 2003.");
                int rCambi = Cite("cambi", "P. Tandon, M. Afonso, J. Sole, L. Krasula. \"CAMBI: Contrast-aware Multiscale Banding Index.\" Picture Coding Symposium (PCS), 2021.");
                Para($"Video Multi-Method Assessment Fusion (VMAF) [{rVmaf}] predicts the quality a viewer would give the test file relative to the reference, on a scale where 100 matches the reference (0 to 110 for the 4K 3H model). "
                   + $"It fuses visual information fidelity, detail loss and motion features with a model trained on subjective scores. The model used here is {fr.Model}: {fr.ModelNote} [{rVmafGit}]. "
                   + "Scores from different VMAF models are on different scales and must not be compared with each other.");
                if (fr.NegModel != null)
                    Para($"The no-enhancement-gain variant ({fr.NegModel}) was also computed. It removes the credit VMAF gives to sharpening and contrast enhancement, so a large gap between the two scores points to pre-processing rather than better compression.");
                Para($"Peak signal-to-noise ratio (PSNR) is reported per plane (Y, Cb, Cr) and as the 6:1:1 weighted YUV value. The structural similarity index (SSIM) [{rSsim}] and its multi-scale form MS-SSIM [{rMs}] measure loss of local structure. "
                   + $"The Contrast-aware Multiscale Banding Index (CAMBI) [{rCambi}] measures visible banding in smooth gradients, from 0 (none) to 24 (worst); values around 5 begin to be noticeable. "
                   + "All full-reference metrics were computed in one libvmaf pass so that they refer to exactly the same frame pairs. libvmaf's SSIM includes a downsampling step and differs slightly from FFmpeg's ssim filter.");
                H2("Alignment, scaling and pixel format");
                Para($"Before scoring, the start of the two files was aligned by testing offsets of up to ±12 frames on PSNR at reduced resolution; the offset with the highest PSNR was used ({fr.Offset} frames; {fr.OffsetNote}). "
                   + $"Time bases were normalised and timestamps reset to zero. The test file was {(fr.Scaler == "none" ? "already at the reference size and was not scaled" : "scaled to the reference frame size using " + fr.Scaler + ", the usual practice so that the score reflects viewing at the display resolution")}. "
                   + $"Both pictures were compared as {fr.ComparePixFmt}, so that banding and fine gradients are not hidden by 8-bit rounding.");
                if (fr.Prep.Count > 0) Bullets(fr.Prep.Select(p => "Preparation: " + p));
                H2("Analysis of low-scoring segments");
                Para("The lowest-scoring windows (one second long, at least three seconds apart) were located from the per-frame VMAF (or PSNR when VMAF was unavailable). For each, the reference and test frames were extracted at the same instant, "
                   + "an absolute-difference image of the luma plane was computed and colour-mapped as an error heat map, the picture was divided into a 16×9 grid to find where the error concentrates, and a 1:1 crop of the worst area was taken. "
                   + "Frame-level metrics, local bitrate, motion and the position in the group of pictures (GOP) were recorded to explain each dip.");
            }
            H2("No-reference picture checks");
            int rFf = Cite("ffmpeg", "FFmpeg project. FFmpeg Filters Documentation (signalstats, blockdetect, blurdetect, idet, freezedetect, blackdetect, ebur128, silencedetect, libvmaf). https://ffmpeg.org/ffmpeg-filters.html");
            int r709 = Cite("bt709", "ITU-R Recommendation BT.709-6. \"Parameter values for the HDTV standards for production and international programme exchange.\" 2015.");
            var nr = R.NoRef;
            Para($"Every frame was checked with FFmpeg filters [{rFf}]: signalstats for luma range and the share of pixels outside the nominal video range (16 to 235 for 8-bit limited range, per ITU-R BT.709 [{r709}]); idet for interlacing and field order; "
               + $"freezedetect (−60 dB, 0.5 s) and blackdetect (0.1 s) for frozen and black pictures; blockdetect and blurdetect for compression blocking and loss of sharpness"
               + (nr != null && nr.SampleEvery > 1 ? $" (sampled every {nr.SampleEvery} frames)" : "") + ". Blockiness and blur have no absolute scale; they are used to compare passages within the file.");
            H2("Bitrate and GOP structure");
            Para("Packet sizes and keyframe flags were read with ffprobe to give the bitrate per second, the peak one-second bitrate, keyframe positions and GOP lengths. The bits per pixel (average bitrate divided by pixels per second) is compared with typical values for the codec as a rule of thumb.");
            if (R.Audio.Count > 0)
            {
                H2("Loudness");
                int rBs = Cite("bs1770", "ITU-R Recommendation BS.1770-5. \"Algorithms to measure audio programme loudness and true-peak audio level.\" 2023.");
                int rEbu = Cite("r128", "EBU Recommendation R 128. \"Loudness normalisation and permitted maximum level of audio signals.\" European Broadcasting Union, 2023.");
                int rAtsc = Cite("a85", "ATSC A/85:2013. \"Techniques for Establishing and Maintaining Audio Loudness for Digital Television.\" Advanced Television Systems Committee.");
                Para($"Integrated loudness, loudness range (LRA) and true peak were measured per ITU-R BS.1770 [{rBs}] with FFmpeg's ebur128 filter, and compared with the selected target ({R.Audio[0].TargetName}). "
                   + $"Common targets are −23 LUFS for EBU R 128 [{rEbu}] and −24 LKFS for ATSC A/85 [{rAtsc}]. Silences below −60 dB were logged.");
            }
            if (HasVmaf)
            {
                H2("Interpretation");
                int rP910 = Cite("p910", "ITU-T Recommendation P.910. \"Subjective video quality assessment methods for multimedia applications.\" 2023.");
                int rBt500 = Cite("bt500", "ITU-R Recommendation BT.500-15. \"Methodologies for the subjective assessment of the quality of television images.\" 2023.");
                Para($"Verdict bands used in this report are Excellent (VMAF 93 and above), Good (85 to 93), Fair (75 to 85) and Poor (below 75); for the 4K 3H model, which runs to 110, the thresholds are multiplied by 1.1. "
                   + $"These bands are guidance, not a standard. VMAF approximates the result of a formal subjective test (ITU-T P.910 [{rP910}], ITU-R BT.500 [{rBt500}]); differences under about one point are within the metric's noise. "
                   + "The mean, harmonic mean, 5th and 1st percentile and minimum are all reported because a good mean can hide short, visible failures.");
            }
        }

        void Results()
        {
            NewPage();
            H1("Results");
            var fr = R.FullRef;
            if (fr != null)
            {
                H2("Full-reference scores");
                var rows = new List<string[]> { new[] { "Metric", "Mean", "Harmonic", "5th pct", "1st pct", "Min", "Max", "Min at" } };
                double fps = R.File.Video?.Fps ?? 25;
                void S(string name, Summary? s, string f)
                {
                    if (s == null || s.Count == 0) return;
                    rows.Add(new[] { name, N(s.Mean, f), N(s.HarmonicMean, f), N(s.P5, f), N(s.P1, f), N(s.Min, f), N(s.Max, f), $"{Analyzer.Tc(s.MinFrame / fps)} (f{s.MinFrame})" });
                }
                if (HasVmaf) S($"VMAF ({fr.Model})", fr.Vmaf, "0.00");
                if (fr.Neg != null) S($"VMAF NEG", fr.Neg, "0.00");
                S("PSNR-Y (dB)", fr.PsnrY, "0.00");
                S("PSNR-Cb (dB)", fr.PsnrCb, "0.00");
                S("PSNR-Cr (dB)", fr.PsnrCr, "0.00");
                S("SSIM", fr.Ssim, "0.0000");
                S("MS-SSIM", fr.MsSsim, "0.0000");
                if (fr.Cambi.Count > 0)
                    rows.Add(new[] { "CAMBI (banding)", N(fr.Cambi.Mean, "0.00"), "–", "–", "–", N(fr.Cambi.Min, "0.00"), N(fr.Cambi.Max, "0.00"), "higher is worse" });
                Table($"Summary statistics over {fr.FramesCompared:N0} compared frames. PSNR YUV (6:1:1) = {N(fr.PsnrYuv, "0.00")} dB.", rows, new[] { 2.1, 0.8, 0.9, 0.8, 0.8, 0.8, 0.8, 1.3 },
                    new[] { false, true, true, true, true, true, true, false });

                var marks = R.Moments.Where(m => m.Kind == "vmaf").Select(m => Math.Floor(m.Time)).ToList();
                if (HasVmaf && R.Series.Values.TryGetValue("vmaf", out var vs))
                {
                    var lines = new List<Line> { new(vs, Series1, "VMAF") };
                    if (R.Series.Values.TryGetValue("neg", out var ns)) lines.Add(new(ns, Series2, "VMAF NEG"));
                    double top = fr.Model.Contains("3d0h_2160") ? 110 : 100;
                    Chart($"VMAF per second (mean of the frames in each second). Dashed red lines mark the lowest-scoring segments analysed in Section 4.", "VMAF",
                        lines, Math.Max(0, Math.Floor(Math.Min(vs.Where(x => x != null).DefaultIfEmpty(0).Min() ?? 0, fr.Vmaf.P1) / 10) * 10), top,
                        new List<(double, string)> { (fr.Vmaf.Mean, $"mean {fr.Vmaf.Mean:0.0}"), (fr.Vmaf.P5, $"P5 {fr.Vmaf.P5:0.0}") }, marks);
                }
                if (R.Series.Values.TryGetValue("psnr_y", out var ps))
                    Chart("Luma PSNR per second.", "PSNR-Y (dB)", new List<Line> { new(ps, Series2, "PSNR-Y") }, null, null,
                        new List<(double, string)> { (fr.PsnrY.Mean, $"mean {fr.PsnrY.Mean:0.0}") }, marks);
                if (R.Series.Values.TryGetValue("cambi", out var cs) && fr.Cambi.Max >= 1)
                    Chart("Banding (CAMBI, highest frame in each second). About 5 is where banding becomes noticeable.", "CAMBI", new List<Line> { new(cs, Series2, "CAMBI") }, 0, Math.Max(6, Math.Ceiling(fr.Cambi.Max)),
                        new List<(double, string)> { (5, "noticeable") });
            }

            if (R.Bitrate != null)
            {
                H2("Bitrate and GOP structure");
                var b = R.Bitrate;
                var v = R.File.Video;
                double bpp = R.Advice?.BitsPerPixel ?? 0;
                KeyValue("Bitrate and GOP measurements of the test file's video stream.", new List<(string, string)>
                {
                    ("Average video bitrate", Kbps(b.AverageKbps)),
                    ("Peak 1-second bitrate", $"{Kbps(b.PeakKbps)} ({(b.AverageKbps > 0 ? b.PeakKbps / b.AverageKbps : 0):0.00}× average)"),
                    ("Lowest 1-second bitrate", Kbps(b.MinKbps)),
                    ("Bits per pixel", bpp > 0 ? bpp.ToString("0.000", Inv) : "–"),
                    ("Keyframes", $"{b.Keyframes:N0}"),
                    ("GOP length", $"average {b.AvgGopSeconds:0.00} s ({b.AvgGopFrames} frames), range {b.MinGopSeconds:0.00} to {b.MaxGopSeconds:0.00} s, {(b.FixedGop ? "fixed" : "variable")}"),
                    ("Video packets", $"{b.Packets:N0}"),
                });
                if (R.Series.Values.TryGetValue("kbps", out var ks))
                    Chart("Video bitrate per second.", "Mb/s", new List<Line> { new(ks.Select(x => x / 1000).ToList(), Series2, "bitrate") }, 0, null,
                        new List<(double, string)> { (b.AverageKbps / 1000, $"avg {b.AverageKbps / 1000:0.00}") }, null, x => x.ToString("0.#", Inv));
            }

            var nr = R.NoRef;
            if (nr != null)
            {
                H2("Picture integrity");
                int scanTotal = nr.Tff + nr.Bff + nr.Progressive + nr.Undetermined;
                var rows = new List<(string, string)>
                {
                    ("Luma range", $"{nr.YMin:0} to {nr.YMax:0} (8-bit scale; nominal limited range 16 to 235)"),
                    ("Out-of-range pixels", $"{nr.OutOfRangeFramesPct:0.0}% of frames have pixels outside the nominal range; worst frame {nr.MaxBrngPct:0.00}% of pixels"),
                    ("Scan (idet)", scanTotal > 0 ? $"progressive {nr.Progressive:N0}, top field first {nr.Tff:N0}, bottom field first {nr.Bff:N0}, undetermined {nr.Undetermined:N0} frames" : "–"),
                    ("Blockiness", nr.Block != null ? $"mean {nr.Block.Mean:0.00}, max {nr.Block.Max:0.00}" : "not measured"),
                    ("Blur", nr.Blur != null ? $"mean {nr.Blur.Mean:0.00}, max {nr.Blur.Max:0.00}" : "not measured"),
                    ("Freezes", nr.Freezes.Count == 0 ? "none" : $"{nr.Freezes.Count}, total {nr.Freezes.Sum(f => f.Duration ?? 0):0.0} s"),
                    ("Black frames", nr.Blacks.Count == 0 ? "none" : $"{nr.Blacks.Count}, total {nr.Blacks.Sum(f => f.Duration ?? 0):0.00} s"),
                };
                KeyValue("No-reference picture checks over the whole test file.", rows);
                var events = nr.Freezes.Concat(nr.Blacks).Concat(R.Audio.SelectMany(a => a.Silences)).OrderBy(e => e.Time).ToList();
                if (events.Count > 0)
                {
                    var er = new List<string[]> { new[] { "Start", "Duration", "Event" } };
                    er.AddRange(events.Take(40).Select(e => new[] { Analyzer.Tc(e.Time), e.Duration is double d ? d.ToString("0.00", Inv) + " s" : "–", e.Text }));
                    Table("Timed events (freezes, black, silence)" + (events.Count > 40 ? $"; first 40 of {events.Count}" : "") + ".", er, new[] { 1, 1, 4.0 });
                }
                if (R.Series.Values.TryGetValue("block", out var bs) && bs.Any(x => x != null))
                    Chart("Blockiness per second (FFmpeg blockdetect; relative scale, higher is worse).", "blockiness", new List<Line> { new(bs, Series2, "blockiness") }, 0, null,
                        nr.Block != null ? new List<(double, string)> { (nr.Block.Mean, $"mean {nr.Block.Mean:0.0}") } : null);
            }

            if (R.Audio.Count > 0)
            {
                H2("Audio loudness");
                var rows = new List<string[]> { new[] { "Track", "Integrated", "LRA", "True peak", "Max short-term", "Max momentary", "Silences" } };
                rows.AddRange(R.Audio.Select(a => new[] { a.Description, a.Integrated is double i && i > -70 ? i.ToString("0.0", Inv) + " LUFS" : "silent", N(a.Lra) + " LU", N(a.TruePeak) + " dBTP", N(a.MaxShortTerm), N(a.MaxMomentary), a.Silences.Count.ToString(Inv) }));
                Table($"Loudness per ITU-R BS.1770. Target: {R.Audio[0].TargetName}" + (R.Audio[0].TargetLufs is double t ? $" ({t:0} LUFS" + (R.Audio[0].MaxTruePeak is double mp ? $", true peak ≤ {mp:0} dBTP)" : ")") : "") + ".",
                    rows, new[] { 2.6, 1.1, 0.8, 1.0, 1.1, 1.1, 0.8 }, new[] { false, true, true, true, true, true, true });
                if (R.Series.Values.TryGetValue("loud_s", out var ls) && ls.Any(x => x != null))
                {
                    var refs = new List<(double, string)>();
                    if (R.Audio[0].TargetLufs is double tl) refs.Add((tl, $"target {tl:0}"));
                    Chart("Short-term loudness (3 s window) of the first audio track.", "LUFS", new List<Line> { new(ls, Series2, "short-term") }, null, null, refs);
                }
            }

            if (R.Findings.Count > 0)
            {
                H2("Findings");
                var rows = new List<string[]> { new[] { "Level", "Area", "Finding" } };
                rows.AddRange(R.Findings.OrderBy(f => f.Level switch { "error" => 0, "warn" => 1, "info" => 2, _ => 3 })
                    .Select(f => new[] { f.Level switch { "error" => "Problem", "warn" => "Warning", "info" => "Note", _ => "OK" }, f.Area, f.Text }));
                Table("All findings, most serious first.", rows, new[] { 0.8, 1.0, 4.6 });
            }
        }

        void Segments()
        {
            var deep = R.Moments.Where(m => m.Kind is "vmaf" or "banding").OrderBy(m => m.Kind == "banding" ? 1 : 0).ThenBy(m => m.Value).ToList();
            var other = R.Moments.Where(m => m.Kind is "block" or "levels" or "freeze" && m.Image != null).ToList();
            if (deep.Count == 0 && other.Count == 0) { _h1++; return; }
            NewPage();
            H1(deep.Count > 0 ? "Analysis of low-scoring segments" : "Moments to inspect");
            if (deep.Count > 0)
                Para($"{deep.Count} passage{(deep.Count == 1 ? " was" : "s were")} examined in detail, worst first. Each shows the reference and the test frame at the same instant, the luma error heat map (blue = no difference, red = large difference, amplified ×6), "
                   + "and a 1:1 crop of the area where the error is most concentrated. Frame grabs are taken by time and can be one frame away from the measured frame.");
            foreach (var m in deep) Segment(m);
            foreach (var m in other)
            {
                Need(260);
                H2($"{Analyzer.Tc(m.Time)} (frame {m.Frame}): {m.Text}");
                Figure(m.Image, $"{m.Text} at {Analyzer.Tc(m.Time)}.", CW, 220);
            }
        }

        void Segment(Moment m)
        {
            var M = m.Metrics;
            double? G1(string k) => M.TryGetValue(k, out var v) ? v : null;
            string head = m.Kind == "banding" ? $"Strongest banding at {Analyzer.Tc(m.Time)} (frame {m.Frame}): CAMBI {N(m.Value)}"
                        : HasVmaf ? $"{Analyzer.Tc(m.Time)} (frame {m.Frame}): VMAF {N(m.Value)}" : $"{Analyzer.Tc(m.Time)} (frame {m.Frame}): PSNR-Y {N(m.Value)} dB";
            NeedSegmentStart();
            H2(head);
            Figure(m.Image, $"Reference (left) and test file (right) at {Analyzer.Tc(m.Time)}.", CW, 190);
            if (m.Heat != null || m.Crop != null)
            {
                Figure(m.Heat, $"Luma error heat map at {Analyzer.Tc(m.Time)}{(m.Region != null ? "; the error is concentrated " + m.Region : "")}{(m.Concentration is double c ? $" ({c:0.0}× the picture's average error in the worst cell)" : "")}.", CW * 0.62, 170);
                var zoom = G1("crop_zoom");
                Figure(m.Crop, $"1:1 crop of the worst area, reference (left) and test (right){(G1("crop_w") is double cw ? $", {cw:0}×{G1("crop_h"):0} pixels at x={G1("crop_x"):0}, y={G1("crop_y"):0}" : "")}{(zoom is double z && z > 1 ? $", enlarged {z:0}× without smoothing" : "")}.", CW, 210);
            }
            var rows = new List<string[]> { new[] { "Measurement", "This frame", "File mean", "Comment" } };
            void R2(string name, string k, string? mean, string f, string comment = "") { if (G1(k) is double v) rows.Add(new[] { name, N(v, f), mean != null && G1(mean) is double mv ? N(mv, f) : "–", comment }); }
            R2("VMAF", "vmaf", "vmaf_file_mean", "0.00");
            R2("VMAF NEG", "neg", null, "0.00");
            R2("PSNR-Y (dB)", "psnr_y", "psnr_y_file_mean", "0.00");
            R2("PSNR-Cb (dB)", "psnr_cb", null, "0.00");
            R2("PSNR-Cr (dB)", "psnr_cr", null, "0.00");
            R2("SSIM", "ssim", null, "0.0000");
            R2("MS-SSIM", "ms_ssim", null, "0.0000");
            R2("CAMBI", "cambi", null, "0.00", "0 none, ~5 noticeable, 24 worst");
            R2("Motion (VMAF motion2)", "motion", "motion_file_mean", "0.00", "mean absolute luma change between frames");
            if (G1("kbps_this_second") is double kb) rows.Add(new[] { "Bitrate this second", Kbps(kb), Kbps(G1("kbps_file_mean")), "" });
            R2("Blockiness", "block", "block_file_mean", "0.00", "nearest sampled frame");
            R2("Blur", "blur", "blur_file_mean", "0.00", "nearest sampled frame");
            R2("Average luma (8-bit)", "luma_avg", null, "0", "");
            if (G1("frames_since_keyframe") is double sk) rows.Add(new[] { "Frames since keyframe", sk.ToString("0", Inv), "–", G1("gop_frames") is double g ? $"GOP of {g:0} frames" : "" });
            if (G1("error_concentration") is double ec) rows.Add(new[] { "Error concentration", ec.ToString("0.0", Inv) + "×", "–", "worst grid cell vs picture average" });
            if (rows.Count > 1) Table($"Frame-level measurements at {Analyzer.Tc(m.Time)}.", rows, new[] { 1.7, 0.9, 0.9, 2.2 }, new[] { false, true, true, false });
            if (m.Why.Count > 0)
            {
                Need(30);
                Text("Why this passage scores low", B(9), Navy, after: 3);
                Bullets(m.Why);
            }
        }

        void NeedSegmentStart() => Need(260);

        void Causes()
        {
            var ad = R.Advice;
            if (ad == null || ad.Causes.Count == 0) { _h1++; return; }
            NewPage();
            H1("Root-cause analysis");
            Para("The factors below are derived from the measurements in Sections 3 and 4. Each states the evidence it is based on. Where the effect on VMAF can be measured directly, the cost is given as the average VMAF points lost in the passages where the factor applies.");
            foreach (var c in ad.Causes)
            {
                Need(70);
                var col = c.Severity switch { "error" => Bad, "warn" => Warn, _ => Muted };
                double top = Y;
                Text(c.Title, B(10), Ink, ML + 12, CW - 12, after: 2);
                Text(c.Detail, F(9.2), Ink, ML + 12, CW - 12, after: 2);
                Text("Evidence: " + c.Evidence + (c.Impact is double imp ? $" Estimated cost: about {imp:0.0} VMAF points where it occurs." : ""), I(8.8), Muted, ML + 12, CW - 12, after: 0);
                if (Y > top) G.DrawRectangle(new XSolidBrush(col), ML, top + 2, 3, Math.Max(10, Y - top - 2));
                Y += 12;
            }
        }

        void Recommendations()
        {
            var ad = R.Advice;
            if (ad == null || (ad.Tips.Count == 0 && ad.Command == null)) { _h1++; return; }
            H1("Recommendations");
            if (ad.RecommendedKbps is double rk)
                Para($"Estimated bitrate for a good result with the same codec, frame size and frame rate: about {Kbps(rk)} (current {Kbps(R.Bitrate?.AverageKbps)}; bits per pixel {ad.BitsPerPixel:0.000}). This is a rule of thumb for clean distribution content and should be confirmed by measuring a new encode.");
            if (ad.Tips.Count > 0)
            {
                var rows = new List<string[]> { new[] { "Area", "Recommendation", "Setting" } };
                rows.AddRange(ad.Tips.Select(t => new[] { t.Area, t.Title + ". " + t.Detail, t.Setting ?? "" }));
                Table("Recommended encoder settings, in order of expected benefit.", rows, new[] { 0.9, 3.6, 1.8 });
            }
            if (ad.Command != null)
            {
                Need(80);
                Text("Suggested FFmpeg command for this file", B(9), Navy, after: 4);
                var lines = Wrap(ad.Command, Mono(7.8), CW - 20);
                double h = lines.Count * 7.8 * 1.45 + 14;
                if (Y + h > PH - MB) NewPage();
                G.DrawRoundedRectangle(new XPen(Rule, 0.6), new XSolidBrush(Faint), ML, Y, CW, h, 4, 4);
                double ty = Y + 8 + 7.8;
                foreach (var l in lines) { G.DrawString(l, Mono(7.8), new XSolidBrush(Ink), new XPoint(ML + 10, ty)); ty += 7.8 * 1.45; }
                Y += h + 6;
                if (ad.CommandNote != null) Text(ad.CommandNote, I(8.4), Muted);
            }
            if (ad.LoudnessCommand != null)
            {
                Need(50);
                Text("Loudness correction", B(9), Navy, after: 4);
                Text(ad.LoudnessCommand, Mono(7.8), Ink, ML + 10, CW - 20);
            }
        }

        void Limitations()
        {
            H1("Limitations");
            var items = new List<string>
            {
                "Objective metrics approximate viewer judgement; they do not replace a formal subjective test. Differences under about one VMAF point are within the metric's noise.",
                "The analysis examines still frames and measurements, not playback. Judder, flicker, cadence errors and lip sync need a person to watch the file.",
                "Blockiness and blur from FFmpeg's detectors have no absolute scale and are only meaningful relative to other passages of the same or similar content.",
                "Bitrate recommendations are rules of thumb for clean distribution content; grain, noise and very high motion need more.",
            };
            if (R.FullRef != null) items.Insert(1, "Full-reference scores are only as good as the reference: if the reference is itself a lossy copy, the scores measure only the last generation.");
            if (R.File.Video?.IsHdr == true) items.Add("The test file is HDR. SDR VMAF models do not apply to HDR material; HDR VMAF needs libvmaf built with zimg.");
            Bullets(items);
        }

        void References()
        {
            H1("References");
            foreach (var (n, text) in Refs)
            {
                Need(26);
                double top = Y;
                G.DrawString($"[{n}]", F(8.6), new XSolidBrush(Muted), new XPoint(ML, Y + 8.6));
                Text(text, F(8.6), Ink, ML + 24, CW - 24, after: 4);
            }
        }

        void Appendix()
        {
            Need(160);
            Y += 6;
            G.DrawString("Appendix A  Measurement environment", Display(12), new XSolidBrush(Navy), new XPoint(ML, Y + 12));
            Y += 22;
            var o = R.Options;
            var rows = new List<(string, string)>
            {
                ("Software", $"SI FileScope {R.Version}"),
                ("FFmpeg", R.FfmpegVersion),
                ("Decoding", R.Decoding + "; metrics computed on CPU threads"),
                ("Analysis time", $"{R.AnalysisSeconds:0} s for {Dur(R.File.Duration)} of video"),
                ("Options", $"viewing {o.Viewing}, depth {o.Depth}, loudness target {o.Loudness}, NEG {(o.Neg ? "on" : "off")}, offset {(o.Offset?.ToString(Inv) ?? "auto")}, threads {o.Threads}"),
                ("Test file", R.File.Path),
            };
            if (R.Reference != null) rows.Add(("Reference", R.Reference.Path));
            rows.Add(("Data files", "report.json (all results), frames.csv (per-frame metrics), report.html (interactive report) and the frame grabs are in the same folder as this PDF."));
            KeyValue(null, rows);
        }
    }
}
