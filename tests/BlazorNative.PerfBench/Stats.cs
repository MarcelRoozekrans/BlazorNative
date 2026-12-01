using System.Diagnostics;

namespace BlazorNative.PerfBench;

/// <summary>Median and quartiles of one case's samples.</summary>
internal readonly record struct Quartiles(double Median, double Q1, double Q3)
{
    public double Iqr => Q3 - Q1;
}

/// <summary>The quartile method of tools/BlazorNative.PerfReport (Summary.cs, Stats.Compute):
/// linear interpolation between closest ranks, numpy's default (type 7). Kept the same so a
/// bench figure and a PerfReport figure are read with one rule.</summary>
internal static class Stats
{
    public static Quartiles Compute(IReadOnlyList<double> values)
    {
        if (values.Count == 0) throw new ArgumentException("no values", nameof(values));
        double[] sorted = [.. values];
        Array.Sort(sorted);
        return new Quartiles(Percentile(sorted, 0.5), Percentile(sorted, 0.25), Percentile(sorted, 0.75));
    }

    private static double Percentile(double[] sorted, double p)
    {
        double pos = p * (sorted.Length - 1);
        int lo = (int)Math.Floor(pos);
        int hi = (int)Math.Ceiling(pos);
        return sorted[lo] + (sorted[hi] - sorted[lo]) * (pos - lo);
    }

    /// <summary>Stopwatch ticks to nanoseconds.</summary>
    public static double TicksToNs(long ticks) => ticks * 1_000_000_000.0 / Stopwatch.Frequency;

    /// <summary>Stopwatch ticks to microseconds.</summary>
    public static double TicksToUs(long ticks) => ticks * 1_000_000.0 / Stopwatch.Frequency;
}

/// <summary>A case's setup is not what its label says. The case prints no numbers.</summary>
internal sealed class BenchSetupException(string message) : Exception(message);

/// <summary>One row of bench.csv and of bench.md's tables.</summary>
internal sealed record BenchRow(string Issue, string Case, int N, string Unit, Quartiles Q, int Reps, string Note);

/// <summary>The repetition counts the brief fixes: 200 warm-up repetitions, then at least
/// 1000 timed ones for #12 and #13 and 200 for #575.</summary>
internal static class Reps
{
    public const int WarmUp = 200;
    public const int Scan = 1000;
    public const int HostCall = 200;
}
