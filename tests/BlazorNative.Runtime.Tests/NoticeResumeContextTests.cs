using System.Collections.Concurrent;
using BlazorNative.Core;

namespace BlazorNative.Runtime.Tests;

// ─────────────────────────────────────────────────────────────────────────────
// Phase 19.4, #575 — a notice .NET sends itself does not resume on the sender's context.
//
// Since #575 a capability call resumes on its caller's context. A notice is the
// exception, and its invariant is that it never posts to its sender's context: a late
// answer or a timeout resumes on the pool. NativeNavigationManager sends BackState on the
// render thread, inside the navigation swap and the replacing-mount unit. If the notice
// resumed on its sender's context, a shell that answers after begin would post the
// observer, AwaitNotice, to the render thread; after shutdown that post is dropped, with
// the "not answered within" warning and the timeout's disposal. An answer inside begin,
// as the shipping shells give, completes the call synchronously, so AwaitNotice runs
// inline on the sending thread and nothing is posted; that was so before #575 too.
//
// Each fact sends a BackState notice from inside a single-threaded SynchronizationContext
// stand-in that counts every post it gets, and answers or times it out from elsewhere:
//   - answered: the shell's answer comes from this fact's own thread. The observable is
//     the host-call Debug line, which InvokeHostCallAsync writes after its await, on the
//     thread AwaitNotice's continuation then runs on inline;
//   - timed out, on a stopped stand-in: the observable is AwaitNotice's own warning. The
//     stand-in drops every post after the send, as the render thread does after
//     shutdown, so a notice that still resumed on it would lose the warning.
// Both require that nothing was posted to the stand-in after the send.
//
// WHY THE POOL-STARVATION COLLECTION. These facts set BnLog's level and sink and the
// notice timeout, which are process-wide, and share FakeShellHost with the "host-session"
// facts. That collection runs alone, after every parallel one. No pool worker is held.
//
// DOES NOT COVER:
//   - the real render thread. RenderThreadDispatcher's context is a different type from
//     the stand-in; its post-after-shutdown drop is pinned by ShutdownQuiescenceTests;
//   - FaultNotice and BackUnhandled. They share SendNotice with BackState, so one op
//     stands for the three;
//   - an answer inside begin, the shipping shells' path. AutoCompleteHostCall is off in
//     both facts; that path posts nothing by construction and runs the observer inline
//     on the sender.
// ─────────────────────────────────────────────────────────────────────────────

[Collection(PoolStarvationCollection.Name)]
public sealed class NoticeResumeContextTests
{
    /// <summary>The bound on every wait.</summary>
    private static readonly TimeSpan StepBudget = TimeSpan.FromSeconds(10);

    /// <summary>
    /// PIN, #575 fix wave: a BackState notice sent on a single-threaded context and
    /// answered from another thread completes with nothing posted to that context, and
    /// its completion runs off the context's thread. ANCHORS: the notice reached the shell
    /// and was pending before the answer.
    /// </summary>
    [Fact]
    public Task AnsweredNotice_SentOnAContext_CompletesWithNothingPostedToIt() => OffPool.Run(() =>
    {
        RegisterFake();
        using var context = new CountingContext("notice-context-stand-in");
        BnLogLevel level = BnLog.Level;
        Action<BnLogLevel, string, string>? sink = BnLog.Sink;
        long id = -1;
        try
        {
            int completionThread = -1;
            using var completed = new ManualResetEventSlim(false);
            int postsAfterSend = SendBackStateOn(context);
            id = PendingNotice();

            string line = $"host-call {HostCallOp.BackState} #{id} ";
            BnLog.Level = BnLogLevel.Debug;
            BnLog.Sink = (_, category, message) =>
            {
                if (category == "NativeShellBridge" && message.StartsWith(line, StringComparison.Ordinal))
                {
                    completionThread = Environment.CurrentManagedThreadId;
                    completed.Set();
                }
            };

            Assert.Equal(0, NativeShellBridge.CompleteHostCall(id, 0, null));
            id = -1;

            Assert.True(completed.Wait(StepBudget),
                $"the answered BackState notice did not complete within {StepBudget.TotalSeconds:0} s of the answer");
            Assert.True(context.Posts == postsAfterSend,
                $"the answered BackState notice posted {context.Posts - postsAfterSend} continuation(s) to the "
                + "context it was sent on. A notice sent on the render thread then resumes there, and after "
                + "shutdown that post is dropped with the notice's observer (#575 fix wave).");
            Assert.NotEqual(context.ManagedThreadId, completionThread);
        }
        finally
        {
            BnLog.Sink = sink;
            BnLog.Level = level;
            if (id >= 0)
                NativeShellBridge.CompleteHostCall(id, 0, null);
            NativeShellBridge.ResetForTests();
            FakeShellHost.Reset();
        }
    });

    /// <summary>
    /// PIN, #575 fix wave: a BackState notice sent on a context that then stops pumping,
    /// as the render thread does at shutdown, still logs AwaitNotice's "not answered
    /// within" warning when the shell never answers, off the context's thread, with
    /// nothing posted to the context. ANCHORS: the notice reached the shell and was
    /// pending before the stop.
    /// </summary>
    [Fact]
    public Task UnansweredNotice_SentOnAStoppedContext_StillLogsItsTimeout() => OffPool.Run(() =>
    {
        RegisterFake();
        using var context = new CountingContext("notice-context-stand-in");
        TimeSpan timeout = NativeShellBridge.FaultNoticeTimeout;
        Action<BnLogLevel, string, string>? sink = BnLog.Sink;
        long id = -1;
        try
        {
            int warningThread = -1;
            using var warned = new ManualResetEventSlim(false);
            BnLog.Sink = (_, category, message) =>
            {
                if (category == "NativeShellBridge"
                    && message.StartsWith("BackState canGoBack=true was not answered within", StringComparison.Ordinal))
                {
                    warningThread = Environment.CurrentManagedThreadId;
                    warned.Set();
                }
            };
            NativeShellBridge.FaultNoticeTimeout = TimeSpan.FromMilliseconds(300);

            int postsAfterSend = SendBackStateOn(context);
            id = PendingNotice();
            context.Stop();

            Assert.True(warned.Wait(StepBudget),
                $"a BackState notice sent on a context that then stopped logged no timeout warning within "
                + $"{StepBudget.TotalSeconds:0} s; {context.Posts - postsAfterSend} post(s) reached the stopped "
                + "context and were dropped. A notice sent on the render thread loses its observer after "
                + "shutdown (#575 fix wave).");
            Assert.True(context.Posts == postsAfterSend,
                $"the timed-out BackState notice posted {context.Posts - postsAfterSend} continuation(s) to the "
                + "context it was sent on (#575 fix wave).");
            Assert.NotEqual(context.ManagedThreadId, warningThread);
            Assert.Equal(0, NativeShellBridge.PendingHostCallCountForTests);
            id = -1;
        }
        finally
        {
            NativeShellBridge.FaultNoticeTimeout = timeout;
            BnLog.Sink = sink;
            if (id >= 0)
                NativeShellBridge.CompleteHostCall(id, 0, null);
            NativeShellBridge.ResetForTests();
            FakeShellHost.Reset();
        }
    });

    private static void RegisterFake()
    {
        FakeShellHost.Reset();
        FakeShellHost.AutoCompleteHostCall = false;
        NativeShellBridge.Register(FakeShellHost.BuildCallbacks());
    }

    /// <summary>Sends a BackState notice from inside a post to <paramref name="context"/>
    /// and returns the context's post count once that post has run.</summary>
    private static int SendBackStateOn(CountingContext context)
    {
        using var sent = new ManualResetEventSlim(false);
        context.Post(_ =>
        {
            NativeShellBridge.SendBackState(canGoBack: true);
            sent.Set();
        }, null);
        Assert.True(sent.Wait(StepBudget), "anchor: the context stand-in never sent the notice");
        return context.Posts;
    }

    /// <summary>The notice the fake shell recorded, checked to be a BackState and still
    /// pending.</summary>
    private static long PendingNotice()
    {
        long id = FakeShellHost.LastHostCallRequestId;
        Assert.True(id > 0, "anchor: the notice never reached the shell's hostCallBegin");
        Assert.Equal((int)HostCallOp.BackState, FakeShellHost.LastHostCallOp);
        Assert.Equal(1, NativeShellBridge.PendingHostCallCountForTests);
        return id;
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

        public int ManagedThreadId => _thread.ManagedThreadId;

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
