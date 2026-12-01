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
//   dotnet run --project tests/BlazorNative.PerfBench -c Release -- --count-scale
//
// The first runs every case; the second only counts the realistic scale (ScaleCount.cs)
// and prints it, which every full run also does first.
//
// Writes <dir>/bench.csv (issue,case,n,unit,median,q1,q3,iqr,reps), <dir>/bench.md and
// <dir>/hop-samples.csv (the #575 cases' per-repetition timings, header only when they failed).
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
// --count-scale uses the same codes: 0 counted, 1 the count's setup check failed,
// 3 the same 10-minute deadline passed, 4 an unexpected error.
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
        if (args is ["--count-scale"])
            return CountScaleOnly();
        if (args.Length != 2 || args[0] != "--out" || string.IsNullOrWhiteSpace(args[1]))
        {
            Console.Error.WriteLine("usage: BlazorNative.PerfBench --out <dir> | --count-scale");
            return 2;
        }
        string outDir = Path.GetFullPath(args[1]);

#if DEBUG
        Console.Error.WriteLine("setup check failed: this is a Debug build; run with -c Release, so the numbers are Release numbers");
        return 1;
#else
        using var finished = new ManualResetEventSlim(false);
        StartWatchdog(finished);

        var started = DateTime.UtcNow;
        var results = new List<CaseResult>();
        ScaleResult? scale = null;
        try
        {
            scale = RunAll(results);
            finished.Set();

            Directory.CreateDirectory(outDir);
            File.WriteAllText(Path.Combine(outDir, "bench.csv"), Csv(results));
            File.WriteAllText(Path.Combine(outDir, "hop-samples.csv"), HopSamplesCsv(HostCallHopBench.Samples));
            string md = Markdown(results, started, scale, outDir);
            File.WriteAllText(Path.Combine(outDir, "bench.md"), md);
            Console.Write(md);

            int failed = results.Count(r => r.Failure is not null);
            if (SingleThreadContext.DroppedPosts > 0)
                Console.Error.WriteLine($"{SingleThreadContext.DroppedPosts} late continuation posts were dropped after their failed #575 case closed its render-thread stand-in");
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

    private static void StartWatchdog(ManualResetEventSlim finished)
    {
        var watchdog = new Thread(() =>
        {
            if (finished.Wait(Deadline))
                return;
            HostCallHopBench.ActiveHold?.Dispose();
            Console.Error.WriteLine($"deadline: the bench did not finish within {Deadline.TotalMinutes:F0} minutes");
            Environment.Exit(3);
        }) { IsBackground = true, Name = "bench-watchdog" };
        watchdog.Start();
    }

    /// <summary>--count-scale: the count alone, under the full run's deadline and
    /// top-level handling, so its exit codes mean the same.</summary>
    private static int CountScaleOnly()
    {
        using var finished = new ManualResetEventSlim(false);
        StartWatchdog(finished);
        try
        {
            ScaleResult scale = ScaleCount.Count();
            finished.Set();
            Console.Write(ScaleCount.Markdown(scale));
            return 0;
        }
        catch (BenchSetupException ex)
        {
            Console.Error.WriteLine($"setup check FAILED: {ex.Message}");
            return 1;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("unexpected error (exit 4); the count printed nothing:");
            Console.Error.WriteLine(ex);
            return 4;
        }
        finally
        {
            finished.Set();
        }
    }

    private static ScaleResult? RunAll(List<CaseResult> results)
    {
        ScaleResult? scale = null;
        Run(results, "scale", "count", 0, () =>
        {
            scale = ScaleCount.Count();
            return [];
        });

        Run(results, "timer", "empty-region", 0, () => [TimerFloor()]);

        foreach (int n in RemoveComponentBench.Sizes)
            RunRemoveComponent(results, n, n + 2);
        // Realistic scale and 10x it: the most siblings on any page, in a tree of the largest
        // page's bucket total. Skipped, with the count's failure already recorded, when the
        // count failed.
        int[] scaleDepths = [];
        int[] scaleWidths = [];
        if (scale is not null)
        {
            RunRemoveComponent(results, scale.SiblingComponents, scale.Buckets);
            RunRemoveComponent(results, 10 * scale.SiblingComponents, 10 * scale.Buckets);
            scaleDepths = [scale.ChainDepth, 10 * scale.ChainDepth];
            scaleWidths = [scale.SiblingComponents, 10 * scale.SiblingComponents];
        }

        var depths = TranslateBench.Sizes.Concat(scaleDepths).Where(d => d >= 1).Distinct().Order().ToArray();
        // Width 1 is the depth series' shape, so the width series starts at 2.
        var widths = TranslateBench.Sizes.Concat(scaleWidths).Where(w => w >= 2).Distinct().Order().ToArray();
        foreach (int depth in depths)
        {
            Run(results, "#13", "depth-patch", depth, () => [TranslateBench.RunPerPatch(depth, 1)]);
            Run(results, "#13", "depth-frame", depth, () => [TranslateBench.RunPerFrame(depth, 1)]);
        }
        foreach (int depth in depths)
        {
            Run(results, "#13", "depth-tail-patch", depth, () => [TranslateBench.RunPerPatch(depth, 1, TranslateBench.Insert.Tail)]);
            if (depth <= TranslateBench.TailFrameMaxDepth)
                Run(results, "#13", "depth-tail-frame", depth, () => [TranslateBench.RunPerFrame(depth, 1, TranslateBench.Insert.Tail)]);
        }
        foreach (int width in widths)
        {
            Run(results, "#13", "width-patch", width, () => [TranslateBench.RunPerPatch(1, width)]);
            Run(results, "#13", "width-frame", width, () => [TranslateBench.RunPerFrame(1, width)]);
        }

        // control-no-pool-hop and idle are one interleaved measurement, so a failed setup
        // check fails both; each keeps its own name in the results.
        Run(results, "#575", ["control-no-pool-hop", "idle"], 0, HostCallHopBench.RunIdleAndControl);
        Run(results, "#575", "held", 0, HostCallHopBench.RunHeld);
        return scale;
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
        => Run(results, issue, [name], n, run);

    /// <summary>Runs one measurement that yields the rows of every case in
    /// <paramref name="names"/>. Each name gets one result on both paths, so the case totals
    /// count the same schedule whether it passes or fails: a passed measurement records each
    /// row under the name it carries (a row matching no name goes under the first), and a
    /// failed setup check is recorded under each name, so every case it covers reads FAILED.</summary>
    private static void Run(List<CaseResult> results, string issue, string[] names, int n, Func<IReadOnlyList<BenchRow>> run)
    {
        Console.Error.WriteLine($"running {issue} {string.Join(" + ", names)} n={n}");
        try
        {
            IReadOnlyList<BenchRow> rows = run();
            foreach (string name in names)
                results.Add(new CaseResult(issue, name, n, null,
                    [.. rows.Where(r => r.Case == name || (name == names[0] && !names.Contains(r.Case)))]));
        }
        catch (BenchSetupException ex)
        {
            Console.Error.WriteLine($"  setup check FAILED: {ex.Message}");
            foreach (string name in names)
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

    private static string HopSamplesCsv(IEnumerable<HostCallHopBench.HopSample> samples)
    {
        var sb = new StringBuilder("case,rep,pair_first,latency_us,after_release_us,ran_before_release\n");
        foreach (var s in samples)
            sb.Append(CultureInfo.InvariantCulture,
                $"{s.Case},{s.Rep},{s.PairFirst},{F(s.LatencyUs)},{(s.AfterReleaseUs is { } a ? F(a) : "")},{(s.BeforeRelease is { } b ? (b ? "true" : "false") : "")}\n");
        return sb.ToString();
    }

    private static string F(double v) => v.ToString("F3", CultureInfo.InvariantCulture);

    private static string Markdown(List<CaseResult> results, DateTime started, ScaleResult? scale, string outDir)
    {
        var sb = new StringBuilder();
        sb.Append("# BlazorNative.PerfBench\n\n");
        sb.Append(scale is null
            ? "## Realistic scale\n\nThe count FAILED its setup check (see Setup checks), so the realistic-scale cases did not run.\n"
            : ScaleCount.Markdown(scale));
        sb.Append("\n## Run\n\n");
        sb.Append(CultureInfo.InvariantCulture, $"- Started: {started:yyyy-MM-dd HH:mm:ss} UTC\n");
        sb.Append(CultureInfo.InvariantCulture, $"- Commit: {Commit(outDir)}\n");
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
        sb.Append("The `scale count` case is one of those checks: it fails when a sample page no longer mounts or the counter's reflection no longer finds its fields, and then the bench exits 1 and the realistic-scale rows are skipped, while the fixed-size rows still run and are valid. ");
        sb.Append("So an exit 1 whose only failed case is `scale count` means the sample app changed, not that a measurement is bad. ");
        sb.Append("The file headers of RemoveComponentBench.cs, TranslateBench.cs and HostCallHopBench.cs say what each case builds and times.\n\n");
        sb.Append("- **#12** times `NativeWidgetTree.RemoveComponent`'s walk over the component's own bucket keys (before 19.4 a scan of every bucket) and `RemoveComponentSlot`'s list removal, as `NativeRenderer.CleanupDisposedComponent` calls them for one disposed child, with N sibling components in one parent's slot list. ");
        sb.Append("`cleanup` is the parent lookup and both calls, `slot-remove` is the lookup + `RemoveComponentSlot`, `bucket-scan` is `RemoveComponent` alone. A case name ending in `-bucketsB` has B buckets in all; otherwise the tree has N + 2.\n");
        sb.Append("- **#13** times one `TranslateToHostInsertIndex`, the translation behind one mid-list insert patch, which recomputes the component-slot chain's base offset every call. ");
        sb.Append("`depth-*` rows are a chain of N components at width 1, `width-*` rows N component slots in the anchor bucket at depth 1. ");
        sb.Append("`depth-patch`, `depth-frame` and the `width-*` rows insert mid-list in the bottom bucket, so `HasHostViewsAfter` returns there without recursing and the depth cost is `HostBaseOffset`'s chain walk. ");
        sb.Append("`depth-tail-*` rows insert at the end of the bottom bucket with the only later view in the anchor, so `HasHostViewsAfter` finds no view in any chain bucket and climbs every one of them to the anchor, which the setup check replays bucket by bucket through the tree's public reads. Each climbed bucket stops at the first later view, and with no later view in a width-1 chain each level examines no later slots, so the call is linear in depth. Before 19.4 each level counted the whole subtree below, which made it quadratic in depth. ");
        sb.Append(CultureInfo.InvariantCulture, $"`depth-tail-frame` runs only up to depth {TranslateBench.TailFrameMaxDepth}: the cap dates from when the call was quadratic, when {Reps.WarmUp + Reps.Scan} repetitions of {TranslateBench.FrameSize} calls beyond it would not fit the 10-minute deadline. ");
        sb.Append(CultureInfo.InvariantCulture, $"`*-frame` rows time {TranslateBench.FrameSize} identical warm translations against an unchanged tree in one region: a hypothetical insert-heavy frame of PerfProbe's patch count, not the click's cost, since the click's patches are all ReplaceText, and not a bound in either direction, since a real frame of inserts lengthens the lists as it goes and runs on colder caches.\n");
        sb.Append("- **#575** times `NativeShellBridge.CompleteHostCall` to the awaiting method's continuation on a single-threaded SynchronizationContext standing in for the render thread, through `CheckGeolocationPermissionAsync`. ");
        sb.Append(CultureInfo.InvariantCulture, $"`idle` has a free pool and completes {HostCallHopBench.ProbeWindow.TotalMilliseconds:F0} ms after the call parks, so the threads involved have gone idle. `held` holds every pool worker from before the completion and releases them {HostCallHopBench.ReleaseAfter.TotalMilliseconds:F0} ms after it; `held-after-release` is the release-to-continuation part of the same repetitions. `control-no-pool-hop` awaits a bare TaskCompletionSource on the stand-in with the idle case's gap: one post and no pool hop, so `idle` minus it is the full host-call path's residual cost over a bare post, including CompleteHostCall's processing; before #575 that difference was the pool hop. `idle` and `control-no-pool-hop` are measured interleaved, one sample of each per repetition, control first in even repetitions and idle first in odd ones, warm-ups included, so a drift in the host's wake latency over the run reaches both alike; `held` runs as its own block after them. The `idle` and `control-no-pool-hop` figures are this host's thread-wake latencies, which vary with the machine and its load: quote `idle - control-no-pool-hop`, the full host-call path's residual cost over a bare post, including CompleteHostCall's processing, not either figure alone. ");
        sb.Append("The timed repetitions' own timings and which of the pair ran first are in `hop-samples.csv`, next to `bench.csv`.\n");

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

    /// <summary>The commit the bench ran on, marked dirty when the tree has changes.
    /// Untracked files count, because the SDK globs an untracked .cs file in a project
    /// directory into the build, and listed one by one (-uall), so an untracked parent
    /// directory does not hide them. Only the bench's own output directory is left out:
    /// it is written before this check runs, and would otherwise mark every in-repo run
    /// dirty. An output directory outside the repository, or the repository root
    /// itself, excludes nothing.</summary>
    private static string Commit(string outDir)
    {
        try
        {
            // Any git call that exits non-zero makes the state unknown: a failed status
            // prints nothing, which must not read as a clean tree.
            string head = Git("rev-parse", "--short", "HEAD")?.Trim() ?? "";
            if (head.Length == 0)
                return "unknown";
            string? root = Git("rev-parse", "--show-toplevel")?.Trim();
            if (string.IsNullOrEmpty(root))
                return head + " (dirty state unknown)";
            var status = new List<string> { "status", "--porcelain", "-uall" };
            string? excluded = OutputPathspec(root, outDir);
            if (excluded is not null)
                status.AddRange(["--", excluded]);
            string? changes = Git([.. status]);
            if (changes is null)
                return head + " (dirty state unknown)";
            return head + (changes.Trim().Length == 0 ? "" : " (dirty working tree)");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return "unknown (git not available)";
        }
    }

    /// <summary>An exclude pathspec for <paramref name="outDir"/>, relative to the
    /// repository root through the "top" magic so git's working directory does not
    /// matter, and "literal" so a *, ? or [ in the path is not read as a glob; null when
    /// the directory is not strictly inside the repository.</summary>
    private static string? OutputPathspec(string repoRoot, string outDir)
    {
        string relative = Path.GetRelativePath(Path.GetFullPath(repoRoot), Path.GetFullPath(outDir));
        if (relative == "." || Path.IsPathRooted(relative)
            || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            return null;
        return ":(top,exclude,literal)" + relative.Replace(Path.DirectorySeparatorChar, '/');
    }

    /// <summary>git's standard output, or null when git exits non-zero.</summary>
    private static string? Git(params string[] arguments)
    {
        var psi = new ProcessStartInfo("git")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (string argument in arguments)
            psi.ArgumentList.Add(argument);
        using Process p = Process.Start(psi) ?? throw new InvalidOperationException("git did not start");
        // Both pipes are drained at once, so a full stderr pipe cannot block git while
        // stdout is read, and one deadline covers the reads and the exit: a git that keeps
        // a pipe open past it is killed with its children. This runs after the watchdog
        // has stood down, so nothing else would end a hang here.
        var clock = Stopwatch.StartNew();
        Task<string> stdout = p.StandardOutput.ReadToEndAsync();
        Task<string> stderr = p.StandardError.ReadToEndAsync();
        bool done;
        try
        {
            done = Task.WhenAll(stdout, stderr).Wait(GitTimeout)
                && p.WaitForExit(Math.Max(0, (int)(GitTimeout - clock.Elapsed).TotalMilliseconds));
        }
        catch (AggregateException ex)
        {
            KillQuietly(p);
            throw new InvalidOperationException("git's output could not be read", ex);
        }
        if (!done)
        {
            KillQuietly(p);
            throw new InvalidOperationException("git timed out");
        }
        return p.ExitCode == 0 ? stdout.Result : null;
    }

    private static readonly TimeSpan GitTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Kills git and its children. It may have exited since the check, or be
    /// beyond reach; either way the caller reports git as unavailable, so a failed kill
    /// is not an error of its own.</summary>
    private static void KillQuietly(Process p)
    {
        try
        {
            p.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException)
        {
        }
    }
}
