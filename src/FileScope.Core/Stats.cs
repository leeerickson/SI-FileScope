namespace FileScope;

public static class Stats
{
    public static Summary Summarize(IReadOnlyList<double> all)
    {
        var v = all.Where(x => !double.IsNaN(x)).ToList();
        var s = new Summary { Count = v.Count };
        if (v.Count == 0) return s;
        double sum = 0, inv = 0, min = double.MaxValue, max = double.MinValue; int minAt = 0;
        bool harmonicOk = true;
        for (int i = 0; i < v.Count; i++)
        {
            var x = v[i];
            sum += x;
            if (x >= 0) inv += 1.0 / (x + 1.0); else harmonicOk = false;
            if (x < min) { min = x; minAt = i; }
            if (x > max) max = x;
        }
        s.Mean = sum / v.Count;
        // libvmaf's harmonic mean: n / sum(1/(x+1)) - 1, which punishes dips harder than the plain mean
        s.HarmonicMean = harmonicOk && inv > 0 ? v.Count / inv - 1.0 : s.Mean;
        s.Min = min; s.Max = max; s.MinFrame = minAt;
        var sorted = v.OrderBy(x => x).ToArray();
        s.P5 = Percentile(sorted, 0.05);
        s.P1 = Percentile(sorted, 0.01);
        return s;
    }

    public static double Percentile(double[] sorted, double p)
    {
        if (sorted.Length == 0) return 0;
        double idx = p * (sorted.Length - 1);
        int lo = (int)Math.Floor(idx), hi = (int)Math.Ceiling(idx);
        return sorted[lo] + (sorted[hi] - sorted[lo]) * (idx - lo);
    }

    /// <summary>Averages per-frame values into one value per second (null where there is no data).</summary>
    public static List<double?> PerSecond(IReadOnlyList<double> perFrame, double fps, int seconds, int frameOffset = 0, Func<IEnumerable<double>, double>? agg = null)
    {
        agg ??= xs => xs.Average();
        var res = new List<double?>(seconds);
        for (int s = 0; s < seconds; s++)
        {
            int a = (int)Math.Round(s * fps) - frameOffset, b = (int)Math.Round((s + 1) * fps) - frameOffset;
            a = Math.Max(0, a); b = Math.Min(perFrame.Count, b);
            res.Add(b > a ? agg(Slice(perFrame, a, b)) : null);
        }
        return res;
    }

    static IEnumerable<double> Slice(IReadOnlyList<double> v, int a, int b) { for (int i = a; i < b; i++) yield return v[i]; }

    /// <summary>Indices of the worst windows (lowest rolling mean), at least minGap apart.</summary>
    public static List<int> WorstFrames(IReadOnlyList<double> v, int window, int minGap, int count, bool lowIsBad = true)
    {
        var res = new List<int>();
        if (v.Count == 0) return res;
        window = Math.Max(1, Math.Min(window, v.Count));
        var roll = new double[v.Count];
        double acc = 0;
        for (int i = 0; i < v.Count; i++)
        {
            acc += v[i];
            if (i >= window) acc -= v[i - window];
            roll[i] = acc / Math.Min(i + 1, window);
        }
        var order = Enumerable.Range(0, v.Count).OrderBy(i => lowIsBad ? roll[i] : -roll[i]);
        foreach (var end in order)
        {
            if (res.Any(r => Math.Abs(r - end) < minGap)) continue;
            // the single worst frame inside that window
            int a = Math.Max(0, end - window + 1), best = end;
            for (int i = a; i <= end; i++) if (lowIsBad ? v[i] < v[best] : v[i] > v[best]) best = i;
            res.Add(best);
            if (res.Count >= count) break;
        }
        return res;
    }
}
