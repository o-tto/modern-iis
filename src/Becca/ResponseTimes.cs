namespace ModernIIS.Becca;

/// <summary>
/// How many requests took about how long. Every step is a quarter longer than the one before it, so a few dozen numbers
/// are enough for anything between a millisecond and minutes, and the numbers of two moments can simply be added.
/// </summary>
public static class ResponseTimes
{
    private const double Growth = 1.25;
    private const int Most = 60; // about ten minutes

    /// <summary>One request.</summary>
    public static int[] Of(double milliseconds)
    {
        var counts = new int[StepOf(milliseconds) + 1];
        counts[^1] = 1;
        return counts;
    }

    /// <summary>Adds one request to a list that nobody else uses.</summary>
    public static void AddTo(ref int[] counts, double milliseconds)
    {
        var step = StepOf(milliseconds);
        if (step >= counts.Length) Array.Resize(ref counts, step + 1);
        counts[step]++;
    }

    private static int StepOf(double milliseconds) => milliseconds < 1 ? 0 : Math.Min(Most, 1 + (int)(Math.Log(milliseconds) / Math.Log(Growth)));

    /// <summary>Makes a new list, because both can still be in use somewhere else.</summary>
    public static int[]? Add(int[]? a, int[]? b)
    {
        if (a is null || b is null) return a ?? b;
        var (longest, other) = a.Length >= b.Length ? (a, b) : (b, a);
        var sum = (int[])longest.Clone();
        for (var i = 0; i < other.Length; i++) sum[i] += other[i];
        return sum;
    }

    /// <summary>The time that half of the requests stayed under. A few very slow ones do not change it, unlike the average.</summary>
    public static double? Typical(int[]? counts)
    {
        var half = (counts ?? []).Sum(c => (long)c) / 2.0;
        if (half <= 0) return null;
        double before = 0;
        for (var i = 0; ; i++)
        {
            if (before + counts![i] < half) { before += counts[i]; continue; }
            var (from, to) = (i == 0 ? 0 : Math.Pow(Growth, i - 1), Math.Pow(Growth, i));
            return from + (to - from) * (half - before) / counts[i];
        }
    }
}
