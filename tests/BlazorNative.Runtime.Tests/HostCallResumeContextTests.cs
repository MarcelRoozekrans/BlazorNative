using System.Collections.Concurrent;
using BlazorNative.Core;
using BlazorNative.Device;
using Microsoft.Extensions.DependencyInjection;

namespace BlazorNative.Runtime.Tests;

// ─────────────────────────────────────────────────────────────────────────────
// Phase 19.4, #575 — a host-call result resumes on the caller's context.
//
// A capability call awaited on a single-threaded SynchronizationContext, which is
// what a handler sees on the render thread, resumes there with no thread-pool thread
// in between. The two context pins prove it the only way that is not a timing guess:
// every pool worker is held (PoolHold) from before the shell's answer until after the
// wait, so a continuation that still crossed the pool could not run in time. The
// answer comes from this fact's own thread, which OffPool keeps off the pool, as the
// shell's thread is.
//
// The third fact is the no-context half: a call awaited with no SynchronizationContext
// still completes, and its continuation runs on the pool, as it did before #575.
//
// WHY THE POOL-STARVATION COLLECTION. Holding every pool worker stalls every test that
// runs at the same time; that collection runs alone, after every parallel one. It also
// keeps these facts apart from the "host-session" facts that share FakeShellHost.
//
// DOES NOT COVER:
//   - every facade method. The geolocation check stands for the Runtime facades, which
//     all share InvokeHostCallAsync and the same one-await shape; the Device pin covers
//     the one Device wrapper that awaits, Biometrics.IsAvailableAsync. The others return
//     the bridge's ValueTask without an await;
//   - the real render thread. RenderThreadDispatcher's context is a different type from
//     the stand-in here; ShutdownQuiescenceTests' positive control, which
//     PoolStarvationTests runs under the same hold, covers the real one end to end.
// ─────────────────────────────────────────────────────────────────────────────

[Collection(PoolStarvationCollection.Name)]
public sealed class HostCallResumeContextTests
{
    /// <summary>How long the continuation may take under the hold.</summary>
    private static readonly TimeSpan ResumeBudget = TimeSpan.FromSeconds(2);

    /// <summary>How long a probe queued after the hold must stay unrun for the anchor.</summary>
    private static readonly TimeSpan ProbeWindow = TimeSpan.FromMilliseconds(500);

    /// <summary>The bound on every other wait.</summary>
    private static readonly TimeSpan StepBudget = TimeSpan.FromSeconds(10);

    /// <summary>
    /// PIN, #575: <see cref="NativeShellBridge.CheckGeolocationPermissionAsync"/> awaited on
    /// a single-threaded context resumes on that context's thread while every pool worker
    /// is still held. ANCHORS: the call reached the shell and was pending before the answer,
    /// and a probe queued after the hold did not run.
    /// </summary>
    [Fact]
    public Task FacadeCall_OnAContext_WithEveryPoolWorkerHeld_ResumesBeforeTheRelease() => OffPool.Run(() =>
    {
        var bridge = RegisterFake();
        ResumesOnTheContextUnderTheHold(
            async () => await bridge.CheckGeolocationPermissionAsync() == GeolocationStatus.Granted,
            (int)GeolocationStatus.Granted, "CheckGeolocationPermissionAsync");
    });

    /// <summary>
    /// PIN, #575: the Device wrapper <see cref="IBiometrics.IsAvailableAsync"/>, the one
    /// Device facade that awaits the bridge, resumes on the caller's context too, so a
    /// Device-API caller does not hop either. Same anchors as the fact above.
    /// </summary>
    [Fact]
    public Task DeviceBiometrics_OnAContext_WithEveryPoolWorkerHeld_ResumesBeforeTheRelease() => OffPool.Run(() =>
    {
        var services = new ServiceCollection();
        services.AddSingleton<IMobileBridge>(RegisterFake());
        services.AddBlazorNativeDevice();
        using ServiceProvider provider = services.BuildServiceProvider();
        IBiometrics biometrics = provider.GetRequiredService<IBiometrics>();
        ResumesOnTheContextUnderTheHold(
            async () => await biometrics.IsAvailableAsync(),
            (int)BiometricStatus.Authenticated, "IBiometrics.IsAvailableAsync");
    });

    /// <summary>
    /// PIN, #575, the no-context half: a facade call awaited with no SynchronizationContext
    /// and a free pool still completes, and its continuation runs on a pool thread, as it
    /// did before the change. ANCHOR: the caller really had no context.
    /// </summary>
    [Fact]
    public Task FacadeCall_WithNoContext_StillCompletes() => OffPool.Run(() =>
    {
        var bridge = RegisterFake();
        try
        {
            Assert.True(SynchronizationContext.Current is null, "anchor: the fact's thread has a SynchronizationContext");
            bool? onPool = null;
            GeolocationStatus status = default;
            async Task Await()
            {
                status = await bridge.CheckGeolocationPermissionAsync();
                onPool = Thread.CurrentThread.IsThreadPoolThread;
            }
            Task awaiting = Await();
            long id = ParkedCall(awaiting);

            Assert.Equal(0, NativeShellBridge.CompleteHostCall(id, (int)GeolocationStatus.Granted, null));

            Assert.True(awaiting.Wait(StepBudget),
                $"a facade call awaited with no context did not complete within {StepBudget.TotalSeconds:0} s of the answer: {awaiting.Status}");
            Assert.Equal(GeolocationStatus.Granted, status);
            Assert.True(onPool == true,
                "a facade call awaited with no context resumed off the thread pool; with no context to "
                + "return to, its continuation belongs on the pool, as before #575");
        }
        finally { NativeShellBridge.ResetForTests(); }
    });

    private static NativeShellBridge RegisterFake()
    {
        FakeShellHost.Reset();
        FakeShellHost.AutoCompleteHostCall = false;
        NativeShellBridge.Register(FakeShellHost.BuildCallbacks());
        return new NativeShellBridge();
    }

    /// <summary>The call the fake shell recorded for <paramref name="awaiting"/>, checked
    /// to be begun and still pending.</summary>
    private static long ParkedCall(Task awaiting)
    {
        long id = FakeShellHost.LastHostCallRequestId;
        Assert.True(id > 0, "anchor: the call never reached the shell's hostCallBegin");
        Assert.False(awaiting.IsCompleted, $"anchor: the call completed before the shell answered: {awaiting.Status}");
        Assert.Equal(1, NativeShellBridge.PendingHostCallCountForTests);
        return id;
    }

    /// <summary>Starts <paramref name="call"/> on a single-threaded context, holds every
    /// pool worker, answers the call from this thread, and requires the awaiting method's
    /// continuation to run on the context's thread within <see cref="ResumeBudget"/>
    /// while the hold is still on. <paramref name="call"/> returns whether it got the
    /// result <paramref name="answer"/> stands for.</summary>
    private static void ResumesOnTheContextUnderTheHold(Func<Task<bool>> call, int answer, string what)
    {
        using var context = new SingleThreadContext("resume-context-stand-in");
        PoolHold? hold = null;
        long id = -1;
        int continuationThread = -1;
        bool result = false;
        using var resumed = new ManualResetEventSlim(false);
        Task? awaiting = null;
        try
        {
            using var started = new ManualResetEventSlim(false);
            context.Post(_ =>
            {
                async Task Await()
                {
                    result = await call();
                    continuationThread = Environment.CurrentManagedThreadId;
                    resumed.Set();
                }
                awaiting = Await();
                started.Set();
            }, null);
            Assert.True(started.Wait(StepBudget), "anchor: the context stand-in never started the call");
            id = ParkedCall(awaiting!);

            hold = new PoolHold();
            Assert.True(hold.EveryWorkerHeld(ProbeWindow),
                $"anchor: a work item queued after the hold ran within {ProbeWindow.TotalMilliseconds} ms, "
                + "so the pool was not held and this fact shows nothing");

            Assert.Equal(0, NativeShellBridge.CompleteHostCall(id, answer, null));
            id = -1;

            bool inTime = resumed.Wait(ResumeBudget);
            Assert.True(inTime,
                $"{what} awaited on a SynchronizationContext did not resume within {ResumeBudget.TotalSeconds:0} s "
                + "of the shell's answer while every pool worker was held. Its result still crosses the thread "
                + "pool before it reaches the caller's context (#575).");
            Assert.Equal(context.ManagedThreadId, continuationThread);
            Assert.True(result, $"{what} returned the wrong result for the shell's answer");
        }
        finally
        {
            hold?.Dispose();
            if (id >= 0)
                NativeShellBridge.CompleteHostCall(id, answer, null);
            // With the pool free again, let a late continuation finish before the reset.
            resumed.Wait(StepBudget);
            NativeShellBridge.ResetForTests();
        }
    }

    /// <summary>The render thread's stand-in: one dedicated thread that runs every posted
    /// callback in order under its own SynchronizationContext. Its queue waits without the
    /// thread pool, so the hold cannot stall it.</summary>
    private sealed class SingleThreadContext : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();
        private readonly Thread _thread;

        public SingleThreadContext(string name)
        {
            _thread = new Thread(Pump) { IsBackground = true, Name = name };
            _thread.Start();
        }

        public int ManagedThreadId => _thread.ManagedThreadId;

        public override void Post(SendOrPostCallback d, object? state)
        {
            try { _queue.Add((d, state)); }
            catch (InvalidOperationException) when (_queue.IsAddingCompleted) { }
        }

        public override void Send(SendOrPostCallback d, object? state)
            => throw new NotSupportedException("the context stand-in only takes posts");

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
}
