namespace CamtasiaCleanup.Engine.Dsp;

public static class SlidingMedian
{
    /// <summary>
    /// Median filter with an odd window. At the edges the window shrinks to the samples that exist
    /// (no zero padding, so a constant signal stays constant right up to the ends).
    /// </summary>
    public static double[] Filter(ReadOnlySpan<double> x, int window)
    {
        if (window < 1 || window % 2 == 0) throw new ArgumentException("Window must be a positive odd number.", nameof(window));
        int n = x.Length, half = window / 2;
        var y = new double[n];
        if (n == 0) return y;

        // Keep the current window sorted; slide by removing the outgoing sample and inserting the incoming one.
        var sorted = new List<double>(window);
        int lo = 0, hi = -1;                        // window currently covers [lo, hi]
        for (int i = 0; i < n; i++)
        {
            int wantLo = Math.Max(0, i - half), wantHi = Math.Min(n - 1, i + half);
            while (hi < wantHi) { hi++; Insert(sorted, x[hi]); }
            while (lo < wantLo) { Remove(sorted, x[lo]); lo++; }
            int m = sorted.Count;
            y[i] = (m & 1) == 1 ? sorted[m / 2] : 0.5 * (sorted[m / 2 - 1] + sorted[m / 2]);
        }
        return y;
    }

    /// <summary>Plain median of a span (average of the middle pair for even counts), like <c>numpy.median</c>.</summary>
    public static double Median(ReadOnlySpan<double> values)
    {
        if (values.IsEmpty) throw new ArgumentException("Cannot take the median of nothing.");
        var copy = values.ToArray();
        Array.Sort(copy);
        int m = copy.Length;
        return (m & 1) == 1 ? copy[m / 2] : 0.5 * (copy[m / 2 - 1] + copy[m / 2]);
    }

    private static void Insert(List<double> sorted, double v)
    {
        int idx = sorted.BinarySearch(v);
        sorted.Insert(idx < 0 ? ~idx : idx, v);
    }

    private static void Remove(List<double> sorted, double v)
    {
        int idx = sorted.BinarySearch(v);
        sorted.RemoveAt(idx);                       // an equal value is always present
    }
}
