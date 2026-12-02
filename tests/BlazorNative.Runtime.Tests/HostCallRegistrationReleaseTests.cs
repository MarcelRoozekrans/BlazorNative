using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using BlazorNative.Core;

namespace BlazorNative.Runtime.Tests;

// ─────────────────────────────────────────────────────────────────────────────
// Phase 19.4 CodeRabbit fix, #575 — a host call's token registration is released when
// the call completes, not when its caller resumes.
//
// Since #575 a capability call resumes on its caller's context. After render-thread
// shutdown, RenderThreadDispatcher drops that post, so code after the await never runs.
// A registration disposed only there would stay on the caller's token, and its state
// reaches the completed TCS and its result. For GetSecretAsync that result is the
// plaintext secret, kept in memory for as long as the token's source lives.
//
// The fact starts GetSecretAsync, with a live, uncancelled token, from inside a
// single-threaded SynchronizationContext stand-in, stops the stand-in so it drops every
// later post as the render thread does after shutdown, and then answers the call from a
// non-inlined helper that keeps only a WeakReference to the answer's payload. The
// observable is that payload: once nothing but the token's source could still reach it,
// a full GC collects it. The fact keeps the token's source alive past the check, and
// keeps no reference to the awaiting task, the TCS or the result.
//
// WHY THE POOL-STARVATION COLLECTION. The fact shares FakeShellHost with the
// "host-session" facts, and its forced GCs are best taken while nothing else runs. That
// collection runs alone, after every parallel one. No pool worker is held.
//
// DOES NOT COVER:
//   - the real render thread. RenderThreadDispatcher's context is a different type from
//     the stand-in; its post-after-shutdown drop is pinned by ShutdownQuiescenceTests;
//   - the cancel path. A cancel completes the TCS from the registration's own callback,
//     and the same continuation releases the registration;
//   - the other facades. They share InvokeHostCallAsync, so the secret read stands for
//     every capability call.
// ─────────────────────────────────────────────────────────────────────────────

[Collection(PoolStarvationCollection.Name)]
public sealed class HostCallRegistrationReleaseTests
{
    /// <summary>The bound on every wait, including the wait for the payload to be collected.</summary>
    private static readonly TimeSpan StepBudget = TimeSpan.FromSeconds(10);

    /// <summary>
    /// PIN, #575 CodeRabbit fix: a secret read awaited on a context that stops before the
    /// shell answers, with a token whose source stays alive and uncancelled, does not keep
    /// the answer's payload reachable once the answer is in. ANCHORS: the call reached the
    /// shell and was pending before the answer, its resume was posted to the stopped
    /// context and never ran, and the token was never cancelled.
    /// </summary>
    [Fact]
    public Task SecretRead_AnsweredAfterItsContextStopped_DoesNotKeepThePayloadOnTheToken() => OffPool.Run(() =>
    {
        var bridge = RegisterFake();
        using var cts = new CancellationTokenSource();
        using var context = new CountingContext("registration-context-stand-in");
        var resumed = new StrongBox<bool>(false);
        long id = -1;
        try
        {
            int postsAfterStart = StartSecretReadOn(context, bridge, cts.Token, resumed);
            id = PendingCall();
            context.Stop();

            WeakReference payload = Answer(id);
            id = -1;

            bool collected = false;
            var deadline = DateTime.UtcNow + StepBudget;
            while (!collected && DateTime.UtcNow < deadline)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
                collected = !payload.IsAlive;
                if (!collected)
                    Thread.Sleep(20);
            }

            Assert.True(context.Posts == postsAfterStart + 1,
                $"anchor: the answered call posted {context.Posts - postsAfterStart} resume(s) to the stopped "
                + "context instead of one, so this fact does not show a dropped resume");
            Assert.False(Volatile.Read(ref resumed.Value), "anchor: the call's caller resumed on a stopped context");
            Assert.False(cts.IsCancellationRequested, "anchor: the token was cancelled");
            Assert.True(collected,
                $"the payload of a secret read answered after its context stopped was still reachable "
                + $"{StepBudget.TotalSeconds:0} s after the answer, while the call's token source lived. The token's "
                + "registration still holds the completed call and its result, the plaintext secret (#575).");
            GC.KeepAlive(cts);
        }
        finally
        {
            if (id >= 0)
                NativeShellBridge.CompleteHostCall(id, (int)SecureStorageStatus.NotFound, null);
            NativeShellBridge.ResetForTests();
            FakeShellHost.Reset();
        }
    });

    private static NativeShellBridge RegisterFake()
    {
        FakeShellHost.Reset();
        FakeShellHost.AutoCompleteHostCall = false;
        NativeShellBridge.Register(FakeShellHost.BuildCallbacks());
        return new NativeShellBridge();
    }

    /// <summary>Starts a secret read from inside a post to <paramref name="context"/>, keeps
    /// no reference to its task, and returns the context's post count once that post has run.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int StartSecretReadOn(
        CountingContext context, NativeShellBridge bridge, CancellationToken ct, StrongBox<bool> resumed)
    {
        using var started = new ManualResetEventSlim(false);
        context.Post(_ =>
        {
            async Task Await()
            {
                await bridge.GetSecretAsync("registration-pin-key", ct);
                Volatile.Write(ref resumed.Value, true);
            }
            _ = Await();
            started.Set();
        }, null);
        Assert.True(started.Wait(StepBudget), "anchor: the context stand-in never started the call");
        return context.Posts;
    }

    /// <summary>The call the fake shell recorded, checked to be a secure-storage call and
    /// still pending.</summary>
    private static long PendingCall()
    {
        long id = FakeShellHost.LastHostCallRequestId;
        Assert.True(id > 0, "anchor: the call never reached the shell's hostCallBegin");
        Assert.Equal((int)HostCallOp.SecureStorage, FakeShellHost.LastHostCallOp);
        Assert.Equal(1, NativeShellBridge.PendingHostCallCountForTests);
        return id;
    }

    /// <summary>Answers <paramref name="id"/> with a freshly built secret payload and returns
    /// only a weak reference to it, so no frame of the fact keeps the payload alive.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference Answer(long id)
    {
        string payload = "{\"value\":\"" + new string('s', 32) + "\"}";
        var weak = new WeakReference(payload);
        Assert.Equal(0, NativeShellBridge.CompleteHostCall(id, (int)SecureStorageStatus.Ok, payload));
        return weak;
    }

    /// <summary>The render thread's stand-in: one dedicated thread that runs every posted
    /// callback in order under its own SynchronizationContext, and counts every post.
    /// After <see cref="Stop"/> it runs nothing more and drops each post, as
    /// RenderThreadDispatcher does after shutdown.</summary>
    private sealed class CountingContext : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();
        private readonly Thread _thread;
        private int _posts;

        public CountingContext(string name)
        {
            _thread = new Thread(Pump) { IsBackground = true, Name = name };
            _thread.Start();
        }

        public int Posts => Volatile.Read(ref _posts);

        public override void Post(SendOrPostCallback d, object? state)
        {
            Interlocked.Increment(ref _posts);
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

        public void Stop()
        {
            if (!_queue.IsAddingCompleted)
                _queue.CompleteAdding();
            _thread.Join(TimeSpan.FromSeconds(5));
        }

        public void Dispose() => Stop();
    }
}
