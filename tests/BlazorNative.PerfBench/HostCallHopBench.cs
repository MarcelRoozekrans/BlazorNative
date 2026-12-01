using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using BlazorNative.Core;
using BlazorNative.Runtime;

namespace BlazorNative.PerfBench;

// ─────────────────────────────────────────────────────────────────────────────
// #575 — host-call completion to continuation, on a render-thread stand-in.
//
// WHAT IS TIMED. A handler on the render thread awaits a capability call; the shell
// later calls blazornative_host_call_complete, whose managed core is
// NativeShellBridge.CompleteHostCall. The timed region runs from just before
// CompleteHostCall to the first line of the awaiting method's continuation. In
// between is #575's path. Before the 19.4 fix, InvokeHostCallAsync and the facade
// method awaited with ConfigureAwait(false), so the completion reached a pool thread
// before it was posted back to the render thread. Since the fix both await on the
// caller's context: the host-call TCS, which runs its continuations asynchronously,
// posts the completion straight to the render thread, with no pool thread in
// between. So the idle case now measures one post, the same as the control.
//
// THE PIECES. The render thread is a dedicated thread pumping a
// SynchronizationContext, which is what the awaiting code sees on the real render
// thread. The call is CheckGeolocationPermissionAsync, a real facade method with the
// same two awaits as CapturePhotoAsync (the one #575 names) and no payload to parse.
// The shell is a HostCallBegin callback that records the request id and returns; no
// other slot is set. CompleteHostCall runs on the bench's main thread, which is not a
// pool thread, as the shell's thread is not.
//
// THE CASES.
//   idle: nothing else runs. Before the case, a pool probe must run within 1 s, so
//         the pool is not already starved. The completion comes 100 ms after the
//         call parks, the same gap the held case spends on its probe, so in both
//         cases the pool's workers and the stand-in thread have gone idle, as they
//         have on a device when the shell answers after a prompt. Back to back,
//         with spinning threads, the figure would be a best case no device sees.
//   held: every pool worker is held on a gate (PoolHold, the technique of
//         tests/BlazorNative.Runtime.Tests/PoolStarvationTests.cs, copied, not
//         referenced) from before the completion. A PoolProbe queued after the
//         hold must stay unrun for 100 ms, or the repetition fails its setup check.
//         The gate is released 50 ms after the completion, by the main thread.
//         Before #575's fix the continuation needed a pool thread, so the latency
//         was just over 50 ms and none ran before the release. Since the fix it
//         needs none, so the expected latency is the idle case's, well under the
//         50 ms, and every continuation runs before the release. The bench reports
//         the latency, the time from release to continuation, which is negative
//         when the continuation ran first, and how many ran before the release.
//   control-no-pool-hop: the idle case's shape, but the awaited task is a bare
//         TaskCompletionSource with RunContinuationsAsynchronously, completed from the
//         main thread: one post to the stand-in and no pool hop, the shape #575's
//         option A gives the facade call. The idle timer starts before
//         CompleteHostCall, so idle minus control is the full host-call path's
//         residual cost over a bare post, including CompleteHostCall's processing,
//         which before #575 was the pool hop.
//
// IDLE AND CONTROL INTERLEAVED. The difference idle minus control only measures the
// full host-call path's residual cost if both see the same host. Run as two blocks, a drift in the
// host's thread-wake latency between the blocks would land in the difference. So the
// two run as one case, RunIdleAndControl: repetition i, warm-up and timed alike, takes
// one control sample and one idle sample, control first when i is even and idle
// first when i is odd. The order is fixed by i, not random, and each row's note
// states it. held runs as its own case: it is not part of the difference.
//
// PER-REPETITION SAMPLES. Besides the summary rows, each case hands Program the raw
// timings of its timed repetitions (not the warm-ups), in Samples: the repetition
// index, for the interleaved pair which of the two ran first, and the latencies in
// microseconds. Program writes them to hop-samples.csv next to bench.csv, so the
// idle-minus-control comparison and its order can be audited. A case that fails its
// setup check leaves no samples, so the file then holds its header only.
//
// NO CASE LEAVES A HOST CALL REGISTERED. Each repetition (Once) posts the call to the
// stand-in and waits, bounded, for it to park. The posted callback and the main
// thread decide through Pending.State who owns the start, so a callback that the
// main thread gave up on never starts a call later; see Once.
//
// NEVER A HANG. Every wait is bounded. The hold is disposed in a finally, and it is
// published to Program's watchdog, which disposes it before it exits 3 at the
// whole-bench deadline. PoolHold caps the pool's maximum at its minimum to make the
// hold real, and restores the maximum on disposal; the bench checks after the case
// that the pool's minimum and maximum are what they were before it.
// ─────────────────────────────────────────────────────────────────────────────

internal static class HostCallHopBench
{
    /// <summary>The fixed delay from completion to the gate's release, in the held case.</summary>
    public static readonly TimeSpan ReleaseAfter = TimeSpan.FromMilliseconds(50);

    /// <summary>How long a probe queued after the hold must stay unrun.</summary>
    public static readonly TimeSpan ProbeWindow = TimeSpan.FromMilliseconds(100);

    /// <summary>The bound on every wait for the stand-in render thread.</summary>
    private static readonly TimeSpan StepBudget = TimeSpan.FromSeconds(5);

    /// <summary>The hold in force, if any, for Program's watchdog to release.</summary>
    public static PoolHold? ActiveHold;

    private static long s_lastRequestId;

    /// <summary>One timed repetition's raw timings. <paramref name="PairFirst"/> is "control" or
    /// "idle" for the interleaved pair and empty for held; <paramref name="AfterReleaseUs"/> and
    /// <paramref name="BeforeRelease"/> are only set for held.</summary>
    public sealed record HopSample(string Case, int Rep, string PairFirst, double LatencyUs, double? AfterReleaseUs, bool? BeforeRelease);

    private static readonly List<HopSample> s_samples = [];

    /// <summary>The timed repetitions of every hop case that finished without a failed setup
    /// check, in the order the cases ran. A case that throws adds none.</summary>
    public static IReadOnlyList<HopSample> Samples => s_samples;

    /// <summary>The three shapes one repetition can take: the facade call with a free pool,
    /// the same call with every pool worker held, and the hop-free control.</summary>
    public enum Mode { Idle, Held, Control }

    /// <summary>The idle and control cases, interleaved per repetition: even repetitions run
    /// control then idle, odd ones idle then control, warm-ups included.</summary>
    public static IReadOnlyList<BenchRow> RunIdleAndControl() => WithCase("idle and control", probeIdle: true, (bridge, renderThread, samples) =>
    {
        for (int i = 0; i < Reps.WarmUp; i++)
            OncePair(bridge, renderThread, i);
        var idle = new double[Reps.HostCall];
        var control = new double[Reps.HostCall];
        for (int i = 0; i < idle.Length; i++)
        {
            var (c, d) = OncePair(bridge, renderThread, i);
            control[i] = Stats.TicksToUs(c.ContinuationAt - c.CompletedAt);
            idle[i] = Stats.TicksToUs(d.ContinuationAt - d.CompletedAt);
            string first = i % 2 == 0 ? "control" : "idle";
            samples.Add(new HopSample("control-no-pool-hop", i, first, control[i], null, null));
            samples.Add(new HopSample("idle", i, first, idle[i], null, null));
        }
        int controlFirst = (idle.Length + 1) / 2;
        string Order(string other) => $"measured interleaved with {other}: repetition i runs control first when i is even, "
            + $"idle first when i is odd, warm-ups included ({controlFirst} of {idle.Length} timed repetitions control first)";
        return
        [
            new BenchRow("#575", "control-no-pool-hop", 0, "us", Stats.Compute(control), control.Length,
                "a TaskCompletionSource with RunContinuationsAsynchronously, awaited on the stand-in and completed from the main thread: "
                + $"one post to the stand-in, no pool hop; same {ProbeWindow.TotalMilliseconds:F0} ms gap. idle minus this is the full host-call path's residual cost over a bare post, including CompleteHostCall's processing, which before #575 was the pool hop; "
                + Order("idle")),
            new BenchRow("#575", "idle", 0, "us", Stats.Compute(idle), idle.Length,
                $"CompleteHostCall to continuation on the render-thread stand-in, idle pool, completed {ProbeWindow.TotalMilliseconds:F0} ms after the call parked; "
                + Order("control-no-pool-hop")),
        ];
    });

    /// <summary>The held case, run as its own block.</summary>
    public static IReadOnlyList<BenchRow> RunHeld() => WithCase("held", probeIdle: false, (bridge, renderThread, samples) =>
    {
        for (int i = 0; i < Reps.WarmUp; i++)
            Once(bridge, renderThread, Mode.Held);
        var latency = new double[Reps.HostCall];
        var afterRelease = new double[Reps.HostCall];
        int beforeRelease = 0;
        for (int i = 0; i < latency.Length; i++)
        {
            Sample s = Once(bridge, renderThread, Mode.Held);
            latency[i] = Stats.TicksToUs(s.ContinuationAt - s.CompletedAt);
            afterRelease[i] = Stats.TicksToUs(s.ContinuationAt - s.ReleasedAt);
            if (s.ContinuationAt < s.ReleasedAt)
                beforeRelease++;
            samples.Add(new HopSample("held", i, "", latency[i], afterRelease[i], s.ContinuationAt < s.ReleasedAt));
        }
        return
        [
            new BenchRow("#575", "held", 0, "us", Stats.Compute(latency), latency.Length,
                $"every pool worker held, released {ReleaseAfter.TotalMilliseconds:F0} ms after CompleteHostCall; "
                + $"{beforeRelease} of {latency.Length} continuations ran before the release"),
            new BenchRow("#575", "held-after-release", 0, "us", Stats.Compute(afterRelease), afterRelease.Length,
                "release of the gate to continuation, same repetitions"),
        ];
    });

    /// <summary>One control sample and one idle sample, in the order repetition
    /// <paramref name="i"/> fixes: control first when i is even, idle first when it is odd.</summary>
    private static (Sample Control, Sample Idle) OncePair(NativeShellBridge bridge, SingleThreadContext renderThread, int i)
    {
        if (i % 2 == 0)
        {
            Sample c = Once(bridge, renderThread, Mode.Control);
            return (c, Once(bridge, renderThread, Mode.Idle));
        }
        Sample d = Once(bridge, renderThread, Mode.Idle);
        return (Once(bridge, renderThread, Mode.Control), d);
    }

    /// <summary>A case's setup and its checks after: the stand-in, the shell, the idle-pool
    /// probe before the case when asked, and after it the pool's limits and no pending call.
    /// The body fills a list of samples that is published to <see cref="Samples"/> only once
    /// every check after the case has passed, so a failed case leaves no samples.</summary>
    private static IReadOnlyList<BenchRow> WithCase(string name, bool probeIdle,
        Func<NativeShellBridge, SingleThreadContext, List<HopSample>, IReadOnlyList<BenchRow>> body)
    {
        ThreadPool.GetMinThreads(out int minW, out int minIo);
        ThreadPool.GetMaxThreads(out int maxW, out int maxIo);

        using var renderThread = new SingleThreadContext("bench-render-thread");
        RegisterShell();
        var bridge = new NativeShellBridge();

        if (probeIdle)
        {
            var probe = PoolProbe.Queue();
            if (!probe.WaitRun(TimeSpan.FromSeconds(1)))
                throw new BenchSetupException($"#575 {name} setup: a pool probe did not run within 1 s ({probe.Describe()}), so the pool is not idle");
        }

        var samples = new List<HopSample>();
        IReadOnlyList<BenchRow> rows = body(bridge, renderThread, samples);

        ThreadPool.GetMinThreads(out int minW2, out int minIo2);
        ThreadPool.GetMaxThreads(out int maxW2, out int maxIo2);
        if ((minW2, minIo2, maxW2, maxIo2) != (minW, minIo, maxW, maxIo))
            throw new BenchSetupException(
                $"#575 {name}: the pool's limits changed across the case: min {minW}/{minIo} -> {minW2}/{minIo2}, max {maxW}/{maxIo} -> {maxW2}/{maxIo2}");
        if (NativeShellBridge.PendingHostCallCountForTests != 0)
            throw new BenchSetupException($"#575 {name}: {NativeShellBridge.PendingHostCallCountForTests} host calls are still pending after the case");
        s_samples.AddRange(samples);
        return rows;
    }

    private readonly record struct Sample(long CompletedAt, long ReleasedAt, long ContinuationAt);

    private sealed class Pending
    {
        /// <summary>Who owns the start of the call: <see cref="New"/> until the posted
        /// callback claims it (<see cref="Started"/>) or the main thread gives up on it
        /// (<see cref="Abandoned"/>). Only one compare-exchange from New can win.</summary>
        public int State = New;
        public const int New = 0;
        public const int Started = 1;
        public const int Abandoned = 2;
        public readonly ManualResetEventSlim Parked = new(false);
        public readonly ManualResetEventSlim Done = new(false);
        public readonly TaskCompletionSource<GeolocationStatus> Control =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task? Awaiting;
        public long ContinuationAt;
        public int ContinuationThread;
        public GeolocationStatus Status;
    }

    private static Sample Once(NativeShellBridge bridge, SingleThreadContext renderThread, Mode mode)
    {
        bool held = mode == Mode.Held;
        bool control = mode == Mode.Control;
        Interlocked.Exchange(ref s_lastRequestId, 0);
        var pending = new Pending();
        // The handshake on pending.State keeps the invariant that no repetition leaves a
        // host call registered, or an await running, once it returns or throws:
        // - The callback starts the call only if it moves State from New to Started. If
        //   the main thread got there first (Abandoned), the callback returns without
        //   calling anything, however late the stand-in runs it; SingleThreadContext
        //   still runs queued callbacks after Dispose, so this check is what stops them.
        // - When the main thread's wait for Parked times out, it tries New to Abandoned.
        //   Winning means no call was or will be started: nothing to answer, so it can
        //   throw the setup check. Losing means the callback holds Started and is starting
        //   the call; the main thread waits for Parked again and goes on as usual.
        // - From Parked on, every check runs inside the try, whose finally answers a call
        //   that was not answered yet, so a failed check cannot leave the call parked.
        // - If the callback holds Started but does not park within a second bound, the
        //   call may or may not be registered and its id may not be known, so the main
        //   thread cannot answer it. That is not a setup check: it throws an
        //   InvalidOperationException, which Program does not catch per case, so the bench
        //   exits 4 and no later case runs beside the stray call.
        renderThread.Post(static state =>
        {
            var (b, p, c) = ((NativeShellBridge, Pending, bool))state!;
            if (Interlocked.CompareExchange(ref p.State, Pending.Started, Pending.New) != Pending.New)
                return;
            p.Awaiting = c ? AwaitControl(p) : AwaitOnRenderThread(b, p);
            p.Parked.Set();
        }, (bridge, pending, control));

        if (!pending.Parked.Wait(StepBudget))
        {
            if (Interlocked.CompareExchange(ref pending.State, Pending.Abandoned, Pending.New) == Pending.New)
                throw new BenchSetupException("#575 setup: the render-thread stand-in did not start the call within 5 s; the call was abandoned unstarted");
            if (!pending.Parked.Wait(StepBudget))
                throw new InvalidOperationException(
                    "#575: the render-thread stand-in began the call after 5 s and did not park it within 5 s more, so the call cannot be answered");
        }

        long id = Interlocked.Read(ref s_lastRequestId);
        PoolHold? hold = null;
        bool answered = false;
        try
        {
            if (pending.Awaiting!.IsCompleted)
                throw new BenchSetupException($"#575 setup: the call completed before the shell answered ({pending.Awaiting.Status})");
            if (!control)
            {
                if (id <= 0)
                    throw new BenchSetupException("#575 setup: HostCallBegin never saw the call");
                if (NativeShellBridge.PendingHostCallCountForTests != 1)
                    throw new BenchSetupException($"#575 setup: {NativeShellBridge.PendingHostCallCountForTests} host calls pending, expected 1");
            }

            long released = 0;
            if (!held)
            {
                Thread.Sleep(ProbeWindow);
            }
            else
            {
                hold = new PoolHold();
                Volatile.Write(ref ActiveHold, hold);
                var probe = PoolProbe.Queue();
                if (probe.WaitRun(ProbeWindow))
                    throw new BenchSetupException(
                        $"#575 held setup: a pool probe queued after the hold ran ({probe.Describe()}), so the pool was not held");
            }

            long completed = Stopwatch.GetTimestamp();
            int rc = control
                ? (pending.Control.TrySetResult(GeolocationStatus.Granted) ? 0 : 1)
                : NativeShellBridge.CompleteHostCall(id, (int)GeolocationStatus.Granted, null);
            answered = true;

            if (held)
            {
                long releaseAt = completed + (long)(ReleaseAfter.TotalSeconds * Stopwatch.Frequency);
                int sleepMs = (int)ReleaseAfter.TotalMilliseconds - 5;
                Thread.Sleep(sleepMs);
                while (Stopwatch.GetTimestamp() < releaseAt)
                    Thread.SpinWait(20);
                released = Stopwatch.GetTimestamp();
                hold!.Dispose();
                Volatile.Write(ref ActiveHold, null);
            }

            if (rc != 0)
                throw new BenchSetupException($"#575: the completion returned {rc}, expected 0 (delivered)");
            if (!pending.Done.Wait(StepBudget))
                throw new BenchSetupException("#575: the continuation did not run within 5 s of the completion");
            if (pending.Awaiting.IsFaulted)
                throw new BenchSetupException($"#575: the awaiting call faulted: {pending.Awaiting.Exception}");
            if (pending.ContinuationThread != renderThread.ManagedThreadId)
                throw new BenchSetupException(
                    $"#575: the continuation ran on thread {pending.ContinuationThread}, not the render-thread stand-in {renderThread.ManagedThreadId}");
            if (pending.Status != GeolocationStatus.Granted)
                throw new BenchSetupException($"#575: the call returned {pending.Status}, expected Granted");
            return new Sample(completed, released, pending.ContinuationAt);
        }
        finally
        {
            if (hold is not null)
            {
                hold.Dispose();
                Volatile.Write(ref ActiveHold, null);
            }
            // A setup check that failed before the answer leaves the call parked: answer it
            // here, with the pool free again, so no call or continuation outlives the case.
            if (!answered)
            {
                if (control)
                    pending.Control.TrySetResult(GeolocationStatus.Error);
                else
                    NativeShellBridge.CompleteHostCall(id, (int)GeolocationStatus.Error, null);
                pending.Done.Wait(StepBudget);
            }
        }
    }

    /// <summary>The control's shape: the same await on the render thread, on a bare
    /// TaskCompletionSource, so the continuation is one post to the context and no pool hop.</summary>
    private static async Task AwaitControl(Pending pending)
    {
        try
        {
            GeolocationStatus status = await pending.Control.Task;
            pending.ContinuationAt = Stopwatch.GetTimestamp();
            pending.ContinuationThread = Environment.CurrentManagedThreadId;
            pending.Status = status;
        }
        finally
        {
            pending.Done.Set();
        }
    }

    /// <summary>The handler's shape: await the facade call on the render thread, with the
    /// default ConfigureAwait, so the continuation is posted back to the context.</summary>
    private static async Task AwaitOnRenderThread(NativeShellBridge bridge, Pending pending)
    {
        try
        {
            GeolocationStatus status = await bridge.CheckGeolocationPermissionAsync();
            pending.ContinuationAt = Stopwatch.GetTimestamp();
            pending.ContinuationThread = Environment.CurrentManagedThreadId;
            pending.Status = status;
        }
        finally
        {
            pending.Done.Set();
        }
    }

    private static unsafe void RegisterShell()
    {
        var callbacks = new BlazorNativeBridgeCallbacks
        {
            HostCallBegin = (IntPtr)(delegate* unmanaged[Cdecl]<long, int, byte*, int>)&HostCallBegin,
        };
        NativeShellBridge.Register(in callbacks);
    }

    /// <summary>The shell's begin: record the id and return. The bench answers later.</summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe int HostCallBegin(long requestId, int op, byte* argsUtf8)
    {
        Interlocked.Exchange(ref s_lastRequestId, requestId);
        return 0;
    }
}

/// <summary>The render thread's stand-in: one dedicated thread that runs every posted
/// callback in order under its own SynchronizationContext. Its queue is a
/// BlockingCollection, which waits without the thread pool.</summary>
internal sealed class SingleThreadContext : SynchronizationContext, IDisposable
{
    private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();
    private readonly Thread _thread;

    public SingleThreadContext(string name)
    {
        _thread = new Thread(Pump) { IsBackground = true, Name = name };
        _thread.Start();
    }

    public int ManagedThreadId => _thread.ManagedThreadId;

    private static int s_droppedPosts;

    /// <summary>Posts that arrived after a stand-in was disposed and were dropped. Only a
    /// continuation of a call whose case already failed can arrive that late: Once throws
    /// when a continuation misses its 5 s bound, and the case's stand-in is disposed next.</summary>
    public static int DroppedPosts => Volatile.Read(ref s_droppedPosts);

    /// <summary>Queues the callback, or drops and counts it when the queue is closed, so a
    /// late continuation cannot throw on a pool thread and end the bench before it reports.</summary>
    public override void Post(SendOrPostCallback d, object? state)
    {
        try
        {
            _queue.Add((d, state));
        }
        catch (InvalidOperationException) when (_queue.IsAddingCompleted)
        {
            Interlocked.Increment(ref s_droppedPosts);
        }
    }

    public override void Send(SendOrPostCallback d, object? state)
        => throw new NotSupportedException("the render-thread stand-in only takes posts");

    public override SynchronizationContext CreateCopy() => this;

    private void Pump()
    {
        SetSynchronizationContext(this);
        foreach (var (callback, state) in _queue.GetConsumingEnumerable())
            callback(state);
    }

    public void Dispose()
    {
        _queue.CompleteAdding();
        _thread.Join(TimeSpan.FromSeconds(5));
    }
}

/// <summary>Holds every worker thread of the pool on one gate until disposed. The pool's
/// maximum is capped at its minimum first, so it cannot inject a thread past the gate;
/// disposal opens the gate and restores the maximum. Copied from
/// tests/BlazorNative.Runtime.Tests/PoolStarvationTests.cs, not referenced, so the bench
/// stays free of the test assembly.</summary>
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
            throw new BenchSetupException($"#575 held setup: could not cap the thread pool at {cap} workers");
        // More items than threads that can run them: a thread that frees up takes a gate
        // item before anything queued later, so nothing queued after this can run.
        int items = 2 * Math.Max(cap, ThreadPool.ThreadCount);
        for (int i = 0; i < items; i++)
            ThreadPool.UnsafeQueueUserWorkItem(static g => ((ManualResetEventSlim)g!).Wait(), _gate);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _gate.Set();
        ThreadPool.SetMaxThreads(_maxWorkers, _maxIo);
    }
}

/// <summary>A work item queued on the thread pool that records when it ran. Copied from
/// PoolStarvationTests.cs, with a bounded wait added.</summary>
internal sealed class PoolProbe
{
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly ManualResetEventSlim _ran = new(false);
    private long _ranAtTicks = -1;

    public static PoolProbe Queue()
    {
        var probe = new PoolProbe();
        ThreadPool.UnsafeQueueUserWorkItem(static p =>
        {
            var probe = (PoolProbe)p!;
            Interlocked.Exchange(ref probe._ranAtTicks, probe._clock.ElapsedTicks);
            probe._ran.Set();
        }, probe);
        return probe;
    }

    /// <summary>Whether the probe ran within <paramref name="window"/>.</summary>
    public bool WaitRun(TimeSpan window) => _ran.Wait(window);

    /// <summary>The queue delay in milliseconds, or that it has not run yet.</summary>
    public string Describe()
    {
        long ticks = Interlocked.Read(ref _ranAtTicks);
        return ticks < 0
            ? $"not run after {_clock.Elapsed.TotalMilliseconds:F0} ms"
            : $"ran after {ticks * 1000.0 / Stopwatch.Frequency:F1} ms";
    }
}
