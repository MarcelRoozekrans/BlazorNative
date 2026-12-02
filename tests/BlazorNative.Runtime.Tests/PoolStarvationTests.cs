using System.Diagnostics;

namespace BlazorNative.Runtime.Tests;

// ─────────────────────────────────────────────────────────────────────────────
// Phase 18.1, #551, tightened by phase 19.4, #575 — the positive control under a
// starved thread pool.
//
// ShutdownQuiescenceTests' positive control completes a held Take Photo call and
// waits for the frame. Until #575 that frame crossed the thread pool once:
// NativeShellBridge.InvokeHostCallAsync awaited the host-call TaskCompletionSource
// with ConfigureAwait(false), so the handler resumed on a pool thread before it
// posted back to the render thread. On the Windows runner the test process held its
// own pool threads in blocking process waits, and the frame came more than 10 s late.
//
// THE INVARIANT, #575. A host-call result resumes on its caller's context. The
// handler awaits on the render thread, so the completion is posted straight to the
// render thread and the frame path needs no pool thread. The first fact pins that:
// with every pool worker held from before the completion, the frame still arrives.
// If anything puts a pool hop back on that path, the frame waits for the release and
// the fact reds, naming thread-pool starvation. HostCallResumeContextTests pins the
// same rule for a facade call on its own, and through the Device wrapper.
//
// The suite still keeps its own blocking waits off the pool, from #551: the
// pending handler's Task completes where the dispatch's settle resumes, on the pool,
// so a test body holding pool threads can still delay what the control waits for
// after its frame. BoundedScript.RunBounded refuses a pool thread, which
// GeneratorRunTests pins; and RunHeldCall's positive control refuses one, so every
// fact that runs it goes through OffPool. The other two facts here pin that refusal
// and the contrast: with a free pool and no frame, the control blames BnCameraDemo,
// not starvation.
//
// WHY ITS OWN COLLECTION. Holding every pool thread stalls every test that runs at
// the same time. A collection with parallelization disabled runs after all the
// parallel ones, alone, so the hold can starve nothing but this fact.
//
// DOES NOT COVER:
//   - the 10 s magnitude seen on Windows; the hold is total, so any budget fails;
//   - which blocking wait starved the pool on the runner. The message reports a
//     starved pool, not its cause;
//   - starvation by I/O completion threads; only worker threads are held.
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>The collection for <see cref="PoolStarvationTests"/>: it runs alone,
/// after every parallel collection.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class PoolStarvationCollection
{
    public const string Name = "pool-starvation";
}

[Collection(PoolStarvationCollection.Name)]
public sealed class PoolStarvationTests
{
    /// <summary>The frame wait under the hold. The hold is total, so a longer wait
    /// would only make the fact slower.</summary>
    private static readonly TimeSpan FrameBudget = TimeSpan.FromSeconds(2);

    /// <summary>How long a probe queued after the hold must stay unrun for the
    /// anchor to hold.</summary>
    private static readonly TimeSpan ProbeWindow = TimeSpan.FromMilliseconds(500);

    /// <summary>Text of the positive control's starvation message.</summary>
    internal const string Starvation = "thread-pool starvation";

    internal const string ArrivedOnRelease = "arrived once the pool was released";

    /// <summary>
    /// PIN, #575: with every worker thread of the pool held on a gate from just before
    /// the completion, ShutdownQuiescenceTests' positive control still gets its frame,
    /// because a host-call result resumes on the render thread's context with no pool
    /// thread in between. ANCHOR: a probe queued after the hold does not run within
    /// <see cref="ProbeWindow"/>, so the pool really was held.
    /// </summary>
    [Fact]
    public Task ThePositiveControl_WithEveryPoolThreadHeld_GetsItsFrame() => OffPool.Run(() =>
    {
        bool? held = null;
        Exception? ex = Record.Exception(() => { ShutdownQuiescenceTests.RunHeldCall(
            shutdown: false,
            holdPool: () =>
            {
                var hold = new PoolHold();
                held = hold.EveryWorkerHeld(ProbeWindow);
                return hold;
            },
            frameBudget: FrameBudget); });

        Assert.True(held == true, held is null
            ? "anchor: the positive control never reached the hold; it failed before the completion: " + ex
            : $"anchor: a work item queued after the hold ran within {ProbeWindow.TotalMilliseconds} ms, "
              + "so the pool was not starved and this fact shows nothing");
        Assert.True(ex is null,
            "the positive control got no frame with every pool thread held, so the host-call result still "
            + "needs a pool thread before it reaches the render thread (#575): " + ex?.Message);
    });

    /// <summary>Text of the positive control's message for a missed frame with a free pool.</summary>
    private const string BlamesTheDemo = "Has BnCameraDemo stopped re-rendering";

    /// <summary>
    /// PIN, #551, the contrast for the fact above: with the pool free and no completion,
    /// so no frame can come, the positive control blames BnCameraDemo and does not name
    /// thread-pool starvation. Its probe ran, so the pool was not starved, and the message
    /// must say what is really wrong. ANCHOR: the control failed.
    /// </summary>
    [Fact]
    public Task ThePositiveControl_WithAFreePoolAndNoFrame_BlamesBnCameraDemo_NotStarvation() => OffPool.Run(() =>
    {
        Exception? ex = Record.Exception(() => { ShutdownQuiescenceTests.RunHeldCall(
            shutdown: false, frameBudget: ContrastBudget, complete: false); });

        Assert.True(ex is not null, "anchor: the positive control passed with no completion, so no frame was missed");
        Assert.False(ex.Message.Contains(Starvation, StringComparison.Ordinal),
            "the positive control named thread-pool starvation with a free pool, so a real regression would "
            + "read as starvation (#551): " + ex.Message);
        Assert.Contains(BlamesTheDemo, ex.Message);
    });

    /// <summary>The frame wait in the contrast fact. No frame can come, so a longer wait
    /// would only make the fact slower.</summary>
    private static readonly TimeSpan ContrastBudget = TimeSpan.FromSeconds(1);

    /// <summary>The rule, as RunHeldCall's refusal states it.</summary>
    private const string ControlRule = "positive control must not run on a thread-pool thread";

    /// <summary>
    /// PIN, #551: ShutdownQuiescenceTests.RunHeldCall's positive control, called on a
    /// thread-pool thread, fails before it starts a session, naming the rule. It
    /// blocks while it waits for the pending handler's Task, which completes on the pool,
    /// so on a pool thread it holds one of the threads that work needs. ANCHOR: the call
    /// really ran on a pool thread.
    /// </summary>
    [Fact]
    public async Task ThePositiveControl_OnAPoolThread_FailsNamingTheRule()
    {
        bool onPool = false;
        Exception? ex = await Task.Run(() =>
        {
            onPool = Thread.CurrentThread.IsThreadPoolThread;
            return Record.Exception(() => { ShutdownQuiescenceTests.RunHeldCall(shutdown: false); });
        });
        Assert.True(onPool, "anchor: Task.Run did not run the call on a thread-pool thread");
        Assert.True(ex is InvalidOperationException,
            "RunHeldCall ran its positive control on a thread-pool thread instead of refusing: "
            + (ex is null ? "it returned normally" : $"it threw {ex.GetType().Name}: {ex.Message}")
            + ". It blocks while it waits for work that completes on the pool, so it holds a thread that work needs (#551).");
        Assert.Contains(ControlRule, ex!.Message);
    }
}

/// <summary>Holds every worker thread of the pool on one gate until disposed. The
/// pool's maximum is capped at its minimum first, so it cannot inject a thread past
/// the gate; disposal opens the gate and restores the maximum.</summary>
internal sealed class PoolHold : IDisposable
{
    private readonly ManualResetEventSlim _gate = new(false);
    private readonly int _maxWorkers;
    private readonly int _maxIo;
    private int _disposed;

    public PoolHold()
    {
        ThreadPool.GetMaxThreads(out _maxWorkers, out _maxIo);
        ThreadPool.GetMinThreads(out int minWorkers, out _);
        int cap = Math.Max(minWorkers, Environment.ProcessorCount);
        if (!ThreadPool.SetMaxThreads(cap, _maxIo))
            throw new InvalidOperationException($"could not cap the thread pool at {cap} workers");
        // More items than threads that can run them: a thread that frees up takes a gate
        // item before anything queued later, so nothing queued after this can run.
        int items = 2 * Math.Max(cap, ThreadPool.ThreadCount);
        for (int i = 0; i < items; i++)
            ThreadPool.UnsafeQueueUserWorkItem(static g => ((ManualResetEventSlim)g!).Wait(), _gate);
    }

    /// <summary>Whether a work item queued now stays unrun for <paramref name="window"/>.</summary>
    public bool EveryWorkerHeld(TimeSpan window)
    {
        var ran = new ManualResetEventSlim(false);
        ThreadPool.UnsafeQueueUserWorkItem(static r => ((ManualResetEventSlim)r!).Set(), ran);
        return !ran.Wait(window);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _gate.Set();
        ThreadPool.SetMaxThreads(_maxWorkers, _maxIo);
    }
}

/// <summary>A work item queued on the thread pool that records how long it waited to
/// run: the pool's queue delay at the moment it was queued (#551).</summary>
internal sealed class PoolProbe
{
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private long _ranAtTicks = -1;

    public static PoolProbe Queue()
    {
        var probe = new PoolProbe();
        ThreadPool.UnsafeQueueUserWorkItem(
            static p => Interlocked.Exchange(ref ((PoolProbe)p!)._ranAtTicks, ((PoolProbe)p!)._clock.ElapsedTicks), probe);
        return probe;
    }

    public bool HasRun => Interlocked.Read(ref _ranAtTicks) >= 0;

    /// <summary>The queue delay in milliseconds, or that it has not run yet.</summary>
    public string Describe()
    {
        long ticks = Interlocked.Read(ref _ranAtTicks);
        return ticks < 0
            ? $"not run after {_clock.Elapsed.TotalMilliseconds:F0} ms"
            : $"{ticks * 1000.0 / Stopwatch.Frequency:F1} ms";
    }
}
