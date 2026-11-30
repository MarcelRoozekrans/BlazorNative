using System.Diagnostics;
using System.Globalization;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Text;

namespace BlazorNative.PerfBench;

// ─────────────────────────────────────────────────────────────────────────────
// BlazorNative.PerfBench — Phase 19.3 Task 6, the .NET cost harness for #12, #13
// and #575 (design: docs/superpowers/specs/2026-11-30-phase-19.3-design.md, section 4).
//
//   dotnet run --project tests/BlazorNative.PerfBench -c Release -- --out <dir>
//
// Writes <dir>/bench.csv (issue,case,n,unit,median,q1,q3,iqr,reps) and <dir>/bench.md.
// Exit codes:
//   0  every case ran and every setup check passed;
//   1  a setup check failed: that case prints no numbers, the others still run.
//      A Debug build also exits 1, because its numbers would not be Release numbers;
//   2  bad arguments;
//   3  the whole bench passed its 10-minute deadline. The watchdog is a dedicated
//      thread, not a timer, because timers run on the thread pool, which #575's
//      held case starves on purpose. It releases any pool hold before it exits;
//   4  an unexpected error, any exception other than a failed setup check, in a
//      case or while writing the output: the exception is printed, any pool hold
//      is released, and the output may be missing or partial.
//
// TIMING. A Stopwatch loop: 200 warm-up repetitions, then 1000 timed ones for #12
// and #13 and 200 for #575, each repetition timed on its own with
// Stopwatch.GetTimestamp. The median and quartiles use PerfReport's method (Stats.cs).
// The "timer" row is an empty timed region, the floor under every ns figure.
// ─────────────────────────────────────────────────────────────────────────────

internal static class Program
{
    private static readonly TimeSpan Deadline = TimeSpan.FromMinutes(10);

    private sealed record CaseResult(string Issue, string Case, int N, string? Failure, IReadOnlyList<BenchRow> Rows);

    public static int Main(string[] args)
    {
        if (args.Length != 2 || args[0] != "--out" || string.IsNullOrWhiteSpace(args[1]))
        {
            Console.Error.WriteLine("usage: BlazorNative.PerfBench --out <dir>");
            return 2;
        }
        string outDir = Path.GetFullPath(args[1]);

#if DEBUG
        Console.Error.WriteLine("setup check failed: this is a Debug build; run with -c Release, so the numbers are Release numbers");
        return 1;
#else
        using var finished = new ManualResetEventSlim(false);
        var watchdog = new Thread(() =>
        {
            if (finished.Wait(Deadline))
                return;
            HostCallHopBench.ActiveHold?.Dispose();
            Console.Error.WriteLine($"deadline: the bench did not finish within {Deadline.TotalMinutes:F0} minutes");
            Environment.Exit(3);
        }) { IsBackground = true, Name = "bench-watchdog" };
        watchdog.Start();

        var started = DateTime.UtcNow;
        var results = new List<CaseResult>();
        try
        {
            RunAll(results);
            finished.Set();

            Directory.CreateDirectory(outDir);
            File.WriteAllText(Path.Combine(outDir, "bench.csv"), Csv(results));
            string md = Markdown(results, started);
            File.WriteAllText(Path.Combine(outDir, "bench.md"), md);
            Console.Write(md);

            int failed = results.Count(r => r.Failure is not null);
            Console.WriteLine();
            Console.WriteLine(failed == 0
                ? $"PerfBench: {results.Count} cases, every setup check passed. Output: {outDir}"
                : $"PerfBench: {failed} of {results.Count} cases FAILED a setup check and print no numbers. Output: {outDir}");
            return failed == 0 ? 0 : 1;
        }
        catch (Exception ex)
        {
            HostCallHopBench.ActiveHold?.Dispose();
            Console.Error.WriteLine("unexpected error (exit 4); bench.csv and bench.md may be missing or partial:");
            Console.Error.WriteLine(ex);
            return 4;
        }
        finally
        {
            HostCallHopBench.ActiveHold?.Dispose();
            finished.Set();
        }
#endif
    }

    private static void RunAll(List<CaseResult> results)
    {
        Run(results, "timer", "empty-region", 0, () => [TimerFloor()]);

        foreach (int n in RemoveComponentBench.Sizes)
            RunRemoveComponent(results, n, n + 2);
        // Realistic scale and 10x it: the largest page's sibling list, in a tree of its bucket total.
        RunRemoveComponent(results, ScaleCounts.SiblingComponents, ScaleCounts.Buckets);
        RunRemoveComponent(results, 10 * ScaleCounts.SiblingComponents, 10 * ScaleCounts.Buckets);

        var depths = TranslateBench.Sizes.Concat([ScaleCounts.ChainDepth, 10 * ScaleCounts.ChainDepth]).Order();
        var widths = TranslateBench.Sizes.Concat([ScaleCounts.SiblingComponents, 10 * ScaleCounts.SiblingComponents]).Order();
        foreach (int depth in depths)
        {
            Run(results, "#13", "depth-patch", depth, () => [TranslateBench.RunPerPatch(depth, 1)]);
            Run(results, "#13", "depth-frame", depth, () => [TranslateBench.RunPerFrame(depth, 1)]);
        }
        foreach (int depth in depths)
        {
            Run(results, "#13", "depth-tail-patch", depth, () => [TranslateBench.RunPerPatch(depth, 1, TranslateBench.Insert.Tail)]);
            Run(results, "#13", "depth-tail-frame", depth, () => [TranslateBench.RunPerFrame(depth, 1, TranslateBench.Insert.Tail)]);
        }
        foreach (int width in widths)
        {
            Run(results, "#13", "width-patch", width, () => [TranslateBench.RunPerPatch(1, width)]);
            Run(results, "#13", "width-frame", width, () => [TranslateBench.RunPerFrame(1, width)]);
        }

        Run(results, "#575", "control-no-pool-hop", 0, () => HostCallHopBench.Run(HostCallHopBench.Mode.Control));
        Run(results, "#575", "idle", 0, () => HostCallHopBench.Run(HostCallHopBench.Mode.Idle));
        Run(results, "#575", "held", 0, () => HostCallHopBench.Run(HostCallHopBench.Mode.Held));
    }

    private static void RunRemoveComponent(List<CaseResult> results, int n, int buckets)
    {
        foreach (RemoveComponentBench.Part part in Enum.GetValues<RemoveComponentBench.Part>())
        {
            foreach (RemoveComponentBench.Position position in Enum.GetValues<RemoveComponentBench.Position>())
            {
                Run(results, "#12", RemoveComponentBench.CaseName(part, position, n, buckets), n,
                    () => [RemoveComponentBench.Run(part, position, n, buckets)]);
            }
        }
    }

    private static void Run(List<CaseResult> results, string issue, string name, int n, Func<IReadOnlyList<BenchRow>> run)
    {
        Console.Error.WriteLine($"running {issue} {name} n={n}");
        try
        {
            results.Add(new CaseResult(issue, name, n, null, run()));
        }
        catch (BenchSetupException ex)
        {
            Console.Error.WriteLine($"  setup check FAILED: {ex.Message}");
            results.Add(new CaseResult(issue, name, n, ex.Message, []));
        }
    }

    private static BenchRow TimerFloor()
    {
        for (int i = 0; i < Reps.WarmUp; i++)
            _ = Stopwatch.GetTimestamp() - Stopwatch.GetTimestamp();
        var samples = new double[Reps.Scan];
        for (int i = 0; i < samples.Length; i++)
        {
            long t0 = Stopwatch.GetTimestamp();
            long t1 = Stopwatch.GetTimestamp();
            samples[i] = Stats.TicksToNs(t1 - t0);
        }
        return new BenchRow("timer", "empty-region", 0, "ns", Stats.Compute(samples), samples.Length,
            "two back-to-back Stopwatch.GetTimestamp calls: the floor under every ns figure");
    }

    private static string Csv(IEnumerable<CaseResult> results)
    {
        var sb = new StringBuilder("issue,case,n,unit,median,q1,q3,iqr,reps\n");
        foreach (BenchRow r in results.SelectMany(c => c.Rows))
            sb.Append(CultureInfo.InvariantCulture,
                $"{r.Issue},{r.Case},{r.N},{r.Unit},{F(r.Q.Median)},{F(r.Q.Q1)},{F(r.Q.Q3)},{F(r.Q.Iqr)},{r.Reps}\n");
        return sb.ToString();
    }

    private static string F(double v) => v.ToString("F3", CultureInfo.InvariantCulture);

    private static string Markdown(List<CaseResult> results, DateTime started)
    {
        var sb = new StringBuilder();
        sb.Append("# BlazorNative.PerfBench\n\n");
        sb.Append(ScaleCounts.Markdown);
        sb.Append("\n## Run\n\n");
        sb.Append(CultureInfo.InvariantCulture, $"- Started: {started:yyyy-MM-dd HH:mm:ss} UTC\n");
        sb.Append(CultureInfo.InvariantCulture, $"- Commit: {Commit()}\n");
        sb.Append(CultureInfo.InvariantCulture, $"- Runtime: {RuntimeInformation.FrameworkDescription}, {RuntimeInformation.RuntimeIdentifier}\n");
        sb.Append(CultureInfo.InvariantCulture, $"- OS: {RuntimeInformation.OSDescription}, {Environment.ProcessorCount} logical CPUs\n");
        sb.Append(CultureInfo.InvariantCulture, $"- Build: Release; TieredCompilation in runtimeconfig: {AppContext.GetData("System.Runtime.TieredCompilation") ?? "unset"}\n");
        sb.Append(CultureInfo.InvariantCulture, $"- GC: {(GCSettings.IsServerGC ? "server" : "workstation")}, latency mode {GCSettings.LatencyMode}\n");
        sb.Append(CultureInfo.InvariantCulture, $"- Stopwatch: {Stopwatch.Frequency} ticks/s, high resolution {Stopwatch.IsHighResolution}\n");
        sb.Append("\n## Method\n\n");
        sb.Append("A Stopwatch loop: 200 warm-up repetitions, then 1000 timed ones for #12 and #13 and 200 for #575, ");
        sb.Append("each repetition timed on its own. Quartiles use linear interpolation, the method of PerfReport. ");
        sb.Append("#12 rebuilds its tree before every repetition, outside the timed region. #13's tree is read-only under the timed call. ");
        sb.Append("Each case checks its setup before it times anything, and a case whose check fails prints no numbers. ");
        sb.Append("The file headers of RemoveComponentBench.cs, TranslateBench.cs and HostCallHopBench.cs say what each case builds and times.\n\n");
        sb.Append("- **#12** times `NativeWidgetTree.RemoveComponent`'s bucket scan and `RemoveComponentSlot`'s list removal, as `NativeRenderer.CleanupDisposedComponent` calls them for one disposed child, with N sibling components in one parent's slot list. ");
        sb.Append("`cleanup` is the parent lookup and both calls, `slot-remove` is the lookup + `RemoveComponentSlot`, `bucket-scan` is `RemoveComponent` alone. A case name ending in `-bucketsB` has B buckets in all; otherwise the tree has N + 2.\n");
        sb.Append("- **#13** times one `TranslateToHostInsertIndex`, the translation behind one mid-list insert patch, which recomputes the component-slot chain's base offset every call. ");
        sb.Append("`depth-*` rows are a chain of N components at width 1, `width-*` rows N component slots in the anchor bucket at depth 1. ");
        sb.Append("`depth-patch`, `depth-frame` and the `width-*` rows insert mid-list in the bottom bucket, so `HasHostViewsAfter` returns there without recursing and the depth cost is `HostBaseOffset`'s chain walk. ");
        sb.Append("`depth-tail-*` rows insert at the end of the bottom bucket with the only later view in the anchor, so `HasHostViewsAfter` also recurses up every level. ");
        sb.Append(CultureInfo.InvariantCulture, $"`*-frame` rows time {TranslateBench.FrameSize} identical warm translations against an unchanged tree in one region: a hypothetical insert-heavy frame of PerfProbe's patch count, not the click's cost, since the click's patches are all ReplaceText, and not a bound in either direction, since a real frame of inserts lengthens the lists as it goes and runs on colder caches.\n");
        sb.Append("- **#575** times `NativeShellBridge.CompleteHostCall` to the awaiting method's continuation on a single-threaded SynchronizationContext standing in for the render thread, through `CheckGeolocationPermissionAsync`. ");
        sb.Append(CultureInfo.InvariantCulture, $"`idle` has a free pool and completes {HostCallHopBench.ProbeWindow.TotalMilliseconds:F0} ms after the call parks, so the threads involved have gone idle. `held` holds every pool worker from before the completion and releases them {HostCallHopBench.ReleaseAfter.TotalMilliseconds:F0} ms after it; `held-after-release` is the release-to-continuation part of the same repetitions. `control-no-pool-hop` awaits a bare TaskCompletionSource on the stand-in with the idle case's gap: one post and no pool hop, so `idle` minus it is the pool hop's share. The `idle` and `control-no-pool-hop` figures are this host's thread-wake latencies, which vary with the machine and its load: quote `idle - control-no-pool-hop`, the cost of the pool hop, not either figure alone.\n");

        sb.Append("\n## Results\n\n| issue | case | n | unit | median | Q1 | Q3 | IQR | reps | setup |\n|---|---|---|---|---|---|---|---|---|---|\n");
        foreach (CaseResult c in results)
        {
            if (c.Failure is not null)
            {
                sb.Append(CultureInfo.InvariantCulture, $"| {c.Issue} | {c.Case} | {c.N} | | | | | | | FAILED |\n");
                continue;
            }
            foreach (BenchRow r in c.Rows)
                sb.Append(CultureInfo.InvariantCulture,
                    $"| {r.Issue} | {r.Case} | {r.N} | {r.Unit} | {F(r.Q.Median)} | {F(r.Q.Q1)} | {F(r.Q.Q3)} | {F(r.Q.Iqr)} | {r.Reps} | passed |\n");
        }

        sb.Append("\n## Notes per row\n\n");
        foreach (BenchRow r in results.SelectMany(c => c.Rows))
            sb.Append(CultureInfo.InvariantCulture, $"- {r.Issue} {r.Case} n={r.N}: {r.Note}\n");

        var failures = results.Where(c => c.Failure is not null).ToList();
        sb.Append("\n## Setup checks\n\n");
        sb.Append(failures.Count == 0
            ? $"All {results.Count} cases passed their setup checks.\n"
            : $"{failures.Count} of {results.Count} cases FAILED their setup checks and print no numbers:\n\n");
        foreach (CaseResult c in failures)
            sb.Append(CultureInfo.InvariantCulture, $"- {c.Issue} {c.Case} n={c.N}: {c.Failure}\n");
        return sb.ToString();
    }

    /// <summary>The commit the bench ran on, marked dirty when the tree has changes.</summary>
    private static string Commit()
    {
        try
        {
            string head = Git("rev-parse --short HEAD").Trim();
            string status = Git("status --porcelain");
            return head.Length == 0 ? "unknown" : head + (status.Trim().Length == 0 ? "" : " (dirty working tree)");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return "unknown (git not available)";
        }
    }

    private static string Git(string arguments)
    {
        var psi = new ProcessStartInfo("git", arguments)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        using Process p = Process.Start(psi) ?? throw new InvalidOperationException("git did not start");
        string output = p.StandardOutput.ReadToEnd();
        p.StandardError.ReadToEnd();
        if (!p.WaitForExit(10_000))
        {
            p.Kill();
            throw new InvalidOperationException("git timed out");
        }
        return p.ExitCode == 0 ? output : "";
    }
}

/// <summary>The realistic scale, counted once from samples/BlazorNative.SampleApp (Step 4).
/// Re-count it when the sample's pages change; the method is in <see cref="Markdown"/>.</summary>
internal static class ScaleCounts
{
    /// <summary>The most component slots in one bucket, on any page: PerfProbe's row list.</summary>
    public const int SiblingComponents = 52;

    /// <summary>The live buckets of the page with the most: PerfProbe.</summary>
    public const int Buckets = 108;

    /// <summary>The longest component-slot chain HostBaseOffset walks, on any page.</summary>
    public const int ChainDepth = 3;

    public const string Markdown = """
        ## Realistic scale

        Counted at commit 8e015ffd, by mounting each of the 23 rows of `SampleAppPages.All`
        through `HostSession.TryMount`, the production mount path, and reading the renderer's
        `NativeWidgetTree` on the render thread after the first render. Three figures per page:
        the live slot-list buckets (what #12's bucket scan reads), the most component slots in
        one bucket (#12's N and #13's width), and the longest component-slot chain, the levels
        `HostBaseOffset` walks from a component's root bucket to the nearest element bucket
        (#13's depth). The counts are of the first render; no page was clicked or scrolled.

        | page | buckets | most sibling components in one bucket | longest chain |
        |---|---|---|---|
        | PerfProbe (`/perf`), the largest | 108 | 52 | 3 |
        | BnDemo (`/`), the largest that is not a probe | 47 | 19 | 3 |
        | BnListDemo (`/list`) | 47 | 13 | 3 |
        | any page, maximum | 108 | 52 | 3 |

        Realistic scale is therefore N = 52 siblings in a tree of 108 buckets for #12, width 52
        and depth 3 for #13; 10x is N = 520 in 1080 buckets, width 520 and depth 30. Those
        scales run as their own cases below, beside the 10/100/1000 grid.

        """;
}
