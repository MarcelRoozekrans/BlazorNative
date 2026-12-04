using System.Diagnostics;
using System.Globalization;
using BlazorNative.Core;
using BlazorNative.Renderer;
using BlazorNative.Runtime;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;
using Xunit;

namespace BlazorNative.Runtime.Tests;

// ─────────────────────────────────────────────────────────────────────────────
// Phase 16.1 — #8: a fault AFTER a handler's first await reaches the shell.
//
// Since #345's fix an export returns as soon as the handler's synchronous part
// has run, so a later fault can no longer be its rc 2. Task 3 made such a fault
// fault the handler's pending Task, in production mode too. This file pins the
// last hop: .NET turns that faulted Task into a FaultNotice host call, op 5 on
// the existing hostCallBegin slot, whose flat-JSON args carry the handler id, the
// event name, the exception type and its message. The shells route it to onError.
//
// EVERY PIN RUNS IN PRODUCTION MODE, StrictErrors = false. Task 3 found a design
// that passed in strict mode while production stayed silent, so strict mode
// appears here only as a control.
//
// The fault is driven through the real exports and the real FakeShellHost
// hostCallBegin, so the notice is read back as the shell would receive it.
//
// Later phases added sections below, each with its own limits:
//   - 16.7 (#455): a fault after the handler BEGAN a host call or a fetch is a FaultNotice with
//     rc 0, whether the shell answered inside hostCallBegin or later;
//   - 17.1 (#464): a fault belongs to the dispatch whose own code raised it, even when that code
//     is another dispatch's continuation running inline inside this dispatch's window;
//   - 18.1 (#564): a dispatch whose render thread logs into a blocked stderr still returns
//     within its budget, and a dispatch that overruns it is torn down by its own fact.
//
// DOES NOT COVER, for the 16.1 facts:
//   - what a shell DOES with the notice: FaultNoticeTest.kt pins that Kotlin's
//     BridgeRegistrar hands it to BlazorNativeRuntime's onError, and
//     BnFaultNoticeTests.swift the iOS arm;
//   - a fault after the first await in a passthrough host event or in the app
//     multicast: those arms run their subscribers synchronously and have no
//     pending Task to hand on;
//   - fire-and-forget work a handler starts and does not await. Its fault takes
//     Blazor's no-window path once the handler has finished, and is logged only;
//   - a handler still pending at shutdown: its mirror ends Canceled, which is not
//     a fault and sends nothing. ShutdownQuiescenceTests pins the cancellation;
//   - a late fault that RACES shutdown: the handler resumes and throws, and
//     HostSession.Shutdown runs at once. AwaitWholeHandler resumes on the thread
//     pool, so either the mirror is cancelled first and no notice is sent, or the
//     notice arrives after Shutdown has returned. Measured by the final review,
//     over 30 runs: no notice in 28, a notice after Shutdown returned in 2. The
//     fault still reaches stderr in both. Shutdown is process exit only, and the
//     bridge callbacks live for the whole process, so this is documented on
//     HostSession.Shutdown rather than changed, and it is not pinned.
// ─────────────────────────────────────────────────────────────────────────────

[Collection("host-session")]
public sealed class FaultNoticeTests
{
    private static readonly TimeSpan ExportBudget = TimeSpan.FromSeconds(1);
    internal static readonly TimeSpan Budget = TimeSpan.FromSeconds(10);

    /// <summary>A user's text-field input, carried as the change event's payload. It must
    /// never reach the notice.</summary>
    private const string SecretPayload = "secret-input-7f3a";

    private static int FaultNoticeOp => (int)HostCallOp.FaultNotice;

    // ── Harness ─────────────────────────────────────────────────────────────

    internal static NativeRenderer StartSession(bool strict, List<RenderFrame> frames)
    {
        // 18.1 (#564): every late FaultNotice send is recorded, so TearDown can wait for it:
        // the send after a begun shell call, and since 18.2 the send for a pending Task, whose
        // tap Task the export hands on before it returns. Installed before the reset and never
        // removed, so a send from an earlier fact that is still in flight is recorded too,
        // wherever it lands. Each add first drops the sends already complete, which no wait
        // needs, so the list holds only what is in flight, even in a class that never waits.
        Exports.LateFaultNoticeObserver = (_, _, send) =>
        {
            lock (s_noticeSends)
            {
                s_noticeSends.RemoveAll(t => t.IsCompleted);
                s_noticeSends.Add(send);
            }
        };
        FakeShellHost.Reset();
        NativeShellBridge.Register(FakeShellHost.BuildCallbacks());
        HostSession.ResetForTests();
        NativeRenderer renderer = HostSession.EnsureSession();
        renderer.StrictErrors = strict;
        renderer.Frames += (f, _) => { lock (frames) frames.Add(f); return ValueTask.CompletedTask; };
        return renderer;
    }

    /// <summary>Tears a fact down. <paramref name="release"/> frees whatever the fact holds
    /// open, such as a gate a handler waits on, so a dispatch that overran its budget can
    /// finish. When the last <see cref="DispatchBounded"/> overran, this first waits for that
    /// dispatch to return. Then it answers every open host call, waits for the fact's pending
    /// Tasks, and only then waits for every late FaultNotice send to complete, so a Task that
    /// faults once its call is answered still sends into this fact and not the next one (18.1,
    /// #564; 18.2). The notices those sends begin are answered last.
    ///
    /// <para>The waiting itself needs no pool thread (18.9, #564); what it waits for may, such
    /// as a notice send. Each wait is bounded by <see cref="Budget"/> on its own. One that does
    /// not finish in time does not stop the teardown: every later step still runs, so the
    /// observer and the session are reset, and only then does it throw a
    /// <see cref="TimeoutException"/> naming what was still running. A dispatch that did not
    /// return is still running on the render thread, most likely blocked by its handler, so the
    /// session is then abandoned with <see cref="HostSession.AbandonForTests"/> and not disposed:
    /// a dispose runs on that render thread and waits for it with no bound, which would hang the
    /// teardown before it threw. The blocked render thread stays a background thread until the
    /// test process exits. Something still running can
    /// deliver a late notice into the next fact. Thrown from a finally, that exception replaces
    /// the fact's own; DispatchProbe and DispatchTwo, which tear down from a catch, throw both
    /// in an <see cref="AggregateException"/>.</para>
    ///
    /// <para>Any other exception, such as the #711 guard's InvalidOperationException when this
    /// runs on a pool thread, does not skip the cleanup either: the observer is restored and the
    /// session and the bridge are reset in finally blocks, and then the exception surfaces.
    /// FaultNoticePoolGuardTests pins that the observer is restored.</para></summary>
    internal static void TearDown(List<Task> pending, Action<ulong, string, Task>? previousObserver,
        Action? release = null)
    {
        var stillRunning = new List<string>();
        bool dispatchOverran = false;
        // The restores and resets below run in finally blocks, whatever a step above them
        // throws, so an unexpected exception, such as the #711 guard's, still leaves the next
        // fact a clean observer, session and bridge, and then surfaces.
        try
        {
            release?.Invoke();
            if (s_overrunDispatch is { } overrun)
            {
                s_overrunDispatch = null;
                // Once it has returned, the dispatch has handed its notice send to the tap.
                if (!overrun.Join(Budget))
                {
                    dispatchOverran = true;
                    stillRunning.Add("the dispatch that overran its budget has not returned");
                }
            }
            FakeShellHost.AutoCompleteHostCall = true;
            // Complete every call still open, as the shell would once the user answers. A call
            // that already completed answers rc 1, which is benign here.
            foreach (var call in FakeShellHost.HostCalls())
                NativeShellBridge.CompleteHostCall(call.RequestId, 0, null);
            Task[] snapshot;
            lock (pending) snapshot = pending.ToArray();
            if (WaitBounded(snapshot, "pending dispatch Task(s)") is { } running)
                stillRunning.Add(running);
            // After the pending Tasks: one that faulted only once its call was answered above
            // sends its notice now, and the send must land in this fact.
            try { WaitForNoticeSends(); }
            catch (TimeoutException ex) { stillRunning.Add(ex.Message); }
        }
        finally
        {
            try
            {
                // Then answer what those sends began.
                foreach (var call in FakeShellHost.HostCalls())
                    NativeShellBridge.CompleteHostCall(call.RequestId, 0, null);
            }
            finally
            {
                Exports.PendingDispatchObserver = previousObserver;
                try
                {
                    // A dispatch still running holds the render thread, and a dispose would wait
                    // on it with no bound. Abandon the session instead, as the BackHoldProbe fact
                    // does.
                    if (dispatchOverran)
                        HostSession.AbandonForTests();
                    else
                        HostSession.ResetForTests();
                }
                finally
                {
                    NativeShellBridge.ResetForTests();
                }
            }
        }
        if (stillRunning.Count > 0)
            throw new TimeoutException($"each of TearDown's waits was bounded by {Budget.TotalSeconds:0} s, and these were still running: "
                + string.Join("; ", stillRunning) + ". One can still send a late FaultNotice into the next fact (#564).");
    }

    /// <summary>Waits until every task in <paramref name="tasks"/> has completed, in any state,
    /// bounded by <see cref="Budget"/> in total. Each task is waited on directly, so the wait needs
    /// no pool thread; a continuation would be queued to the pool, and on a starved pool it would
    /// time out although every task had completed (18.9, #564). A task's own fault is not this
    /// wait's business and is ignored. Returns null when all completed, else how many of
    /// <paramref name="what"/> did not, with their ids.</summary>
    private static string? WaitBounded(Task[] tasks, string what)
    {
        var clock = Stopwatch.StartNew();
        foreach (Task t in tasks)
        {
            TimeSpan left = Budget - clock.Elapsed;
            try { t.Wait(left > TimeSpan.Zero ? left : TimeSpan.Zero); }
            catch (AggregateException) { }
        }
        Task[] running = tasks.Where(t => !t.IsCompleted).ToArray();
        return running.Length == 0 ? null
            : $"{running.Length} of {tasks.Length} {what}, ids [{string.Join(", ", running.Select(t => t.Id))}]";
    }

    /// <summary>Every late FaultNotice send <see cref="Exports.LateFaultNoticeObserver"/>
    /// has handed on and <see cref="WaitForNoticeSends"/> has not yet seen complete.</summary>
    private static readonly List<Task> s_noticeSends = [];

    /// <summary>Refuses a thread-pool thread (#711): a notice wait blocks the calling thread,
    /// <see cref="WaitForNoticeSends"/> in Task.Wait and <see cref="WaitUntil"/> in a sleep-poll,
    /// for a send whose path crosses the pool, so on a pool thread it would hold a thread its own
    /// notice needs.
    ///
    /// <para>Every fact in this project that blocks on <see cref="WaitUntil"/>,
    /// <see cref="WaitForNoticeSends"/> or <see cref="TearDown"/>, directly or through a local
    /// helper, synchronous facts included, runs its body through OffPool.Run, so the wait runs
    /// on a dedicated thread. The guard catches any caller that reaches a wait on a pool thread,
    /// such as an async fact resumed after an await or a body under Task.Run.</para>
    ///
    /// <para>Its gap: a NEW synchronous fact added without the wrap is not caught. xUnit 2 runs
    /// synchronous facts on its own threads, not on pool threads, so the guard never trips for
    /// one, and nothing pins that every blocking fact is wrapped.</para></summary>
    internal static void ThrowIfOnPool(string helper)
    {
        if (Thread.CurrentThread.IsThreadPoolThread)
            throw new InvalidOperationException(
                $"{helper} must not run on a thread-pool thread: it blocks on a FaultNotice whose send needs the pool. Run the fact through OffPool.Run (#711).");
    }

    /// <summary>Waits, bounded by <see cref="Budget"/> and without a pool thread, until every
    /// recorded FaultNotice send has completed, so its notice is in the fake's log. A send whose
    /// task is complete has begun its host call, because SendNotice begins it synchronously.
    /// Throws a <see cref="TimeoutException"/> naming the sends still running when the budget
    /// runs out (18.9, #564).</summary>
    internal static void WaitForNoticeSends()
    {
        ThrowIfOnPool(nameof(WaitForNoticeSends));
        Task[] sends;
        lock (s_noticeSends) sends = s_noticeSends.Where(t => !t.IsCompleted).ToArray();
        s_waitingForNoticeSends?.Invoke(sends.Length);
        string? running = WaitBounded(sends, "late FaultNotice send(s)");
        lock (s_noticeSends) s_noticeSends.RemoveAll(t => t.IsCompleted);
        if (running is not null)
            throw new TimeoutException($"{running} did not complete within "
                + $"{Budget.TotalSeconds:0} s, so a notice can still land in the next fact (#564)");
    }

    internal static bool WaitUntil(Func<bool> condition, TimeSpan budget)
    {
        ThrowIfOnPool(nameof(WaitUntil));
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < budget)
        {
            if (condition())
                return true;
            Thread.Sleep(10);
        }
        return condition();
    }

    internal static int HandlerFor(List<RenderFrame> frames, string eventName, string? label = null)
    {
        List<RenderFrame> all;
        lock (frames) all = frames.ToList();
        foreach (RenderFrame f in all)
        {
            foreach (AttachEventPatch attach in f.Patches.OfType<AttachEventPatch>().Where(p => p.EventName == eventName))
            {
                if (label is null)
                    return attach.HandlerId;
                ReplaceTextPatch? text = f.Patches.OfType<ReplaceTextPatch>().FirstOrDefault(p => p.Text == label);
                if (text is not null && f.Patches.OfType<CreateNodePatch>()
                        .Any(c => c.NodeId == text.NodeId && c.ParentId == attach.NodeId))
                    return attach.HandlerId;
            }
        }
        throw new Xunit.Sdk.XunitException($"no '{eventName}' handler{(label is null ? "" : $" labelled '{label}'")} was attached");
    }

    /// <summary>The managed thread the last <see cref="DispatchBounded"/> called
    /// DispatchEventCore on, the shell's dispatch lane in these facts.</summary>
    private static volatile int s_lastDispatchThread;

    /// <summary>18.1 (#564): called by <see cref="WaitForNoticeSends"/>, from TearDown or a
    /// fact, just before it waits, with the number of sends still in flight that it is about
    /// to wait for. A fact sets it to learn that a send it holds is being waited on.</summary>
    private static Action<int>? s_waitingForNoticeSends;

    /// <summary>The worker of the last <see cref="DispatchBounded"/> that overran its budget
    /// and may still be running, until <see cref="TearDown"/> waits for it.</summary>
    private static Thread? s_overrunDispatch;

    /// <summary>Runs one dispatch_event on a worker with a bounded wait.</summary>
    internal static int DispatchBounded(int handlerId, string argsJson, TimeSpan? budget = null)
    {
        TimeSpan bound = budget ?? ExportBudget;
        int rc = -1;
        // Not disposed on an overrun: the worker still sets it when the dispatch returns.
        var returned = new ManualResetEventSlim(false);
        var worker = new Thread(() =>
        {
            s_lastDispatchThread = Environment.CurrentManagedThreadId;
            rc = Exports.DispatchEventCore((ulong)handlerId, argsJson);
            returned.Set();
        })
        { IsBackground = true, Name = "fault-notice-probe" };
        worker.Start();
        if (!returned.Wait(bound))
            s_overrunDispatch = worker;
        else
            returned.Dispose();
        Assert.True(s_overrunDispatch != worker,
            $"dispatch_event for handler {handlerId} did not return within {bound.TotalSeconds:0}s");
        return rc;
    }

    /// <summary>Every text a ReplaceTextPatch has set so far, in delivery order.</summary>
    private static List<string> FrameTexts(List<RenderFrame> frames)
    {
        lock (frames)
            return frames.SelectMany(f => f.Patches.OfType<ReplaceTextPatch>()).Select(p => p.Text).ToList();
    }

    private static List<(long RequestId, int Op, string? Args)> Notices()
        => FakeShellHost.HostCalls().Where(c => c.Op == FaultNoticeOp).ToList();

    /// <summary>The late-fault flow: dispatch <paramref name="eventName"/> with the host call
    /// held open, answer the call, and return the FaultNotice the handler's later fault sent.
    /// <paramref name="completeNotices"/> false leaves the notice unanswered, as a shell that
    /// never completes it would.
    ///
    /// <para>It refuses a thread-pool thread (18.9), as ShutdownQuiescenceTests' positive control
    /// does for #551: it sleep-polls for a notice whose path crosses the pool by the product's
    /// design, through AwaitWholeHandler's resumption and the send's continuation, so on a pool
    /// thread it would hold a thread its own notice needs. Its facts run through <see cref="OffPool.Run(Action)"/>.</para></summary>
    private static (int HandlerId, Dictionary<string, string> Args, long RequestId) RunLateFault(
        bool strict, string eventName, string argsJson, bool completeNotices = true)
    {
        if (Thread.CurrentThread.IsThreadPoolThread)
            throw new InvalidOperationException(
                "RunLateFault must not run on a thread-pool thread: it sleep-polls for a FaultNotice whose "
                + "path crosses the pool, so it would hold a thread its own notice needs. Run the fact "
                + "through OffPool.Run.");
        var frames = new List<RenderFrame>();
        var pending = new List<Task>();
        // A TEST TAP only (ruling 1): delivery never goes through this static. It lets the
        // teardown wait for the handler before the renderer is disposed under it.
        Action<ulong, string, Task>? previousObserver = Exports.PendingDispatchObserver;
        Exports.PendingDispatchObserver = (_, _, t) => { lock (pending) pending.Add(t); };
        try
        {
            NativeRenderer renderer = StartSession(strict, frames);
            renderer.Mount<LateFaultNoticeProbe>();
            int handlerId = eventName == "click" ? HandlerFor(frames, "click", "late") : HandlerFor(frames, eventName);

            // The device condition: the capability call stays open.
            FakeShellHost.AutoCompleteHostCall = false;
            Assert.Equal(0, DispatchBounded(handlerId, argsJson));

            // Rule 2 anchor: the handler really is suspended on an open host call, and no
            // notice was sent for a handler that has not faulted yet.
            var geolocation = Assert.Single(FakeShellHost.HostCalls());
            Assert.Equal((int)HostCallOp.Geolocation, geolocation.Op);
            lock (pending)
                Assert.True(pending.Count == 1 && !pending[0].IsCompleted,
                    $"expected exactly one still-running dispatch, got {pending.Count}");

            // The user answers. The handler resumes on the render thread and throws.
            FakeShellHost.AutoCompleteHostCall = completeNotices;
            Assert.Equal(0, NativeShellBridge.CompleteHostCall(geolocation.RequestId, 0, null));

            Assert.True(WaitUntil(() => Notices().Count > 0, Budget),
                $"the handler threw after its first await and no FaultNotice reached the shell within "
                + $"{Budget.TotalSeconds:0}s (strict={strict}). The fault was only logged, which is #8: "
                + $"host calls seen were [{string.Join(", ", FakeShellHost.HostCalls().Select(c => c.Op))}].");

            var notice = Assert.Single(Notices());
            return (handlerId, NativeShellBridge.ParseFlatJsonObject(notice.Args), notice.RequestId);
        }
        finally
        {
            TearDown(pending, previousObserver);
        }
    }

    // ── The late fault reaches the shell ────────────────────────────────────

    [Fact]
    public Task AFaultAfterTheFirstAwait_SendsAFaultNotice() => OffPool.Run(() =>
    {
        var (handlerId, args, _) = RunLateFault(strict: false, "click", """{"name":"click"}""");

        Assert.Equal(handlerId.ToString(CultureInfo.InvariantCulture), args["handlerId"]);
        Assert.Equal("click", args["event"]);
        Assert.Equal(typeof(InvalidOperationException).FullName, args["type"]);
        Assert.Equal("late", args["message"]);
        // Ruling 3: a stack trace can carry user data, so it never crosses.
        Assert.False(args.ContainsKey("stack"), "the notice carries a stack trace");
        Assert.DoesNotContain(" at ", string.Join("|", args.Values), StringComparison.Ordinal);
    });

    [Fact]
    public Task AFaultAfterTheFirstAwait_InStrictMode_SendsAFaultNotice_Control() => OffPool.Run(() =>
    {
        // Strict mode reached the pending Task even before Task 3's attribution fix, so
        // this control shows the harness can see a notice by a second route. The
        // production pin above is then about the production path alone.
        var (_, args, _) = RunLateFault(strict: true, "click", """{"name":"click"}""");
        Assert.Equal("late", args["message"]);
    });

    [Fact]
    public Task AFaultNoticeCarriesNoPayloadField() => OffPool.Run(() =>
    {
        var (handlerId, args, _) = RunLateFault(strict: false, "change",
            $$"""{"name":"change","payload":"{{SecretPayload}}"}""");

        // Anchor: this really is the change handler's notice, so the absence below is about
        // the payload of the dispatch that faulted, not about some other notice.
        Assert.Equal("change", args["event"]);
        Assert.Equal(handlerId.ToString(CultureInfo.InvariantCulture), args["handlerId"]);

        Assert.Equal(["event", "handlerId", "message", "type"], args.Keys.Order(StringComparer.Ordinal).ToArray());
        Assert.DoesNotContain(SecretPayload, string.Join("|", args.Values), StringComparison.Ordinal);
    });

    [Fact]
    public Task ASynchronousFault_IsRc2_AndSendsNoFaultNotice() => OffPool.Run(() =>
    {
        // The other branch. A synchronous fault before the handler began a host call or a
        // fetch is the export's own rc 2, and a notice as well would report one fault twice.
        // This handler begins none, so its fault is rc 2.
        var frames = new List<RenderFrame>();
        try
        {
            NativeRenderer renderer = StartSession(strict: false, frames);
            renderer.Mount<LateFaultNoticeProbe>();

            int rc = DispatchBounded(HandlerFor(frames, "click", "sync"), """{"name":"click"}""");

            Assert.Equal(2, rc);
            // Nothing is pending, so nothing can arrive later; the short wait covers a
            // regression that sends a notice from a continuation.
            Thread.Sleep(200);
            Assert.Empty(Notices());
        }
        finally
        {
            HostSession.ResetForTests();
            NativeShellBridge.ResetForTests();
        }
    });

    // ── The reserved host events, back and navigate ─────────────────────────

    [Theory]
    [InlineData("back")]
    [InlineData("navigate")]
    public Task ALateFaultInAReservedHostEvent_SendsAFaultNotice_WithHandlerIdZero(string name) => OffPool.Run(() =>
    {
        var held = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Exports.HostBackWorkForTests = async () => { await held.Task; throw new InvalidOperationException("late-" + name); };
        Exports.HostNavigateWorkForTests = async _ => { await held.Task; throw new InvalidOperationException("late-" + name); };
        try
        {
            NativeRenderer renderer = StartSession(strict: false, new List<RenderFrame>());
            Assert.Equal(0, HostSession.TryMount("BnDemo"));
            renderer.StrictErrors = false;

            string? payload = name == BnHostEvents.Navigate ? "/settings" : null;
            Assert.Equal(0, Exports.DispatchHostEventCore(name, payload));
            Assert.Empty(Notices()); // anchor: nothing has faulted yet

            held.SetResult();
            Assert.True(WaitUntil(() => Notices().Count > 0, Budget),
                $"the '{name}' arm's work faulted after its first await and no FaultNotice was sent");

            Dictionary<string, string> args = NativeShellBridge.ParseFlatJsonObject(Assert.Single(Notices()).Args);
            Assert.Equal("0", args["handlerId"]);
            Assert.Equal(name, args["event"]);
            Assert.Equal("late-" + name, args["message"]);
        }
        finally
        {
            held.TrySetResult();
            Exports.HostBackWorkForTests = null;
            Exports.HostNavigateWorkForTests = null;
            HostSession.ResetForTests();
            NativeShellBridge.ResetForTests();
        }
    });

    // ── Ruling 4: fire-and-forget from .NET's side ──────────────────────────

    [Fact]
    public Task AnAnsweredFaultNotice_LeavesNoPendingHostCall() => OffPool.Run(() =>
    {
        RunLateFault(strict: false, "click", """{"name":"click"}""");
        // RunLateFault's teardown has run; the notice was answered inline by the fake shell.
        Assert.Equal(0, NativeShellBridge.PendingHostCallCountForTests);
    });

    [Fact]
    public Task AFaultNoticeTheShellNeverAnswers_IsDroppedAfterItsTimeout() => OffPool.Run(() =>
    {
        TimeSpan previous = NativeShellBridge.FaultNoticeTimeout;
        NativeShellBridge.FaultNoticeTimeout = TimeSpan.FromMilliseconds(300);
        var frames = new List<RenderFrame>();
        var pending = new List<Task>();
        Action<ulong, string, Task>? previousObserver = Exports.PendingDispatchObserver;
        Exports.PendingDispatchObserver = (_, _, t) => { lock (pending) pending.Add(t); };
        try
        {
            NativeRenderer renderer = StartSession(strict: false, frames);
            renderer.Mount<LateFaultNoticeProbe>();
            FakeShellHost.AutoCompleteHostCall = false; // the shell answers nothing
            Assert.Equal(0, DispatchBounded(HandlerFor(frames, "click", "late"), """{"name":"click"}"""));
            long geolocation = Assert.Single(FakeShellHost.HostCalls()).RequestId;
            NativeShellBridge.CompleteHostCall(geolocation, 0, null);

            Assert.True(WaitUntil(() => Notices().Count > 0, Budget), "no FaultNotice was sent");
            // Rule 3 control: while the timeout runs, the unanswered notice IS pending, so
            // the drop below is observed rather than assumed.
            Assert.Equal(1, NativeShellBridge.PendingHostCallCountForTests);

            Assert.True(WaitUntil(() => NativeShellBridge.PendingHostCallCountForTests == 0, Budget),
                "an unanswered FaultNotice stayed in the pending host-call table past its timeout. "
                + "Every late fault on a shell that never answers would leak one entry for the life "
                + "of the process.");
        }
        finally
        {
            NativeShellBridge.FaultNoticeTimeout = previous;
            TearDown(pending, previousObserver);
        }
    });

    [Fact]
    public void SendFaultNotice_NeverThrows_WithNoBridgeRegistered()
    {
        NativeShellBridge.ResetForTests();
        NativeShellBridge.SendFaultNotice(7, "click", new InvalidOperationException("late"));
        Assert.Equal(0, NativeShellBridge.PendingHostCallCountForTests);
    }

    [Fact]
    public Task SendFaultNotice_NeverThrows_WhenTheShellRefusesTheBegin() => OffPool.Run(() =>
    {
        FakeShellHost.Reset();
        NativeShellBridge.Register(FakeShellHost.BuildCallbacks());
        try
        {
            FakeShellHost.HostCallBeginReturnCode = -1;
            NativeShellBridge.SendFaultNotice(7, "click", new InvalidOperationException("late"));
            // Anchor: the begin was really attempted, and refused.
            Assert.Equal(FaultNoticeOp, FakeShellHost.LastHostCallOp);
            Assert.True(WaitUntil(() => NativeShellBridge.PendingHostCallCountForTests == 0, Budget),
                "a refused FaultNotice begin left its entry in the pending host-call table");
        }
        finally
        {
            NativeShellBridge.ResetForTests();
        }
    });

    // ── 16.7 (#455): a fault after the handler began a shell call ──
    //
    // The rc contract's boundary is the BEGIN of a host call or a fetch, not the yield. A
    // handler that began one and then faulted in its synchronous part is a FaultNotice with
    // rc 0, whether the shell answered inside hostCallBegin or later. The fake shell answers
    // inside begin here, and the HostCallsCompletedInsideBegin anchor proves it did.
    //
    // DOES NOT COVER:
    //   - a shell call the handler starts on another thread, such as inside Task.Run. The
    //     mark is thread-bound to the synchronous part, so that call is not marked, and a
    //     synchronous fault after it stays rc 2. The contract does not promise this, but
    //     AShellCallBegunOnAnotherThread_DoesNotMarkTheDispatch_SoAFaultAfterItIsRc2 pins it,
    //     and with it the thread-bound choice: the 16.7 record's M4-after is its red under M4;
    //   - a continuation of ANOTHER dispatch that this handler's synchronous part runs inline.
    //     That was #464; the 17.1 section pins it now;
    //   - a handler cancelled in its synchronous part. Measured on 2026-10-02: it returns rc 0
    //     with nothing sent, after a begun call or before one, and with the cancelled-Task arm
    //     in DispatchSyncPart made to throw the cancel-only fact still returned rc 0, so that
    //     arm was not reached. Why is not established here; it rests on that measurement;
    //   - a host call or fetch begun by a NAVIGATION SWAP the handler queued. The swap runs
    //     when the synchronous part's scope closes, still inside the export, so the rc counts
    //     its faults; but the scope is no longer this thread's synchronous scope then, so a
    //     call the new page begins never marks the dispatch, and a later fault in the swap
    //     stays rc 2 unless the handler itself had begun a call. That rests on reading
    //     DispatchSyncPart's finally, which restores the thread-bound scope before it drains.
    //
    // COVERED SINCE 17.1, and listed above as a gap until 17.7: a host call or fetch begun by
    // a CHILD component during the handler's re-render. The re-render is part of the
    // handler's synchronous part, so that call marks the dispatch too, and a later render
    // fault in the same synchronous part is a FaultNotice with rc 0, not rc 2.
    // AChildsBegunCall_DuringTheReRender_MarksTheDispatch_SoALaterRenderFaultIsRc0 pins that
    // rc 0 half, and AFaultBeforeASiblingBeginsAShellCall_IsStillRc2_AndSendsNoNotice pins
    // the order: a fault captured before that call stays rc 2.

    [Fact]
    public Task AFaultAfterAnInlineAnsweredHostCall_IsAFaultNotice_AndRc0() => OffPool.Run(() =>
    {
        var (rc, frames, pending, previous) = DispatchProbe("host-throw");
        try
        {
            Assert.True(FakeShellHost.HostCallsCompletedInsideBegin == 1,
                $"anchor: the fake must answer the geolocation call inside hostCallBegin, but it answered "
                + $"{FakeShellHost.HostCallsCompletedInsideBegin} that way; without it this fact tests nothing.");
            Assert.True(rc == 0,
                $"rc was {rc}: the handler faulted after it began a host call the shell answered inside begin, "
                + "and the fault came back as the dispatch's rc. That is #455.");
            Assert.True(WaitUntil(() => Notices().Count > 0, Budget),
                "no FaultNotice reached the shell for a fault after a begun host call.");
            var args = NativeShellBridge.ParseFlatJsonObject(Assert.Single(Notices()).Args);
            Assert.Equal("click", args["event"]);
            Assert.Equal(typeof(InvalidOperationException).FullName, args["type"]);
            Assert.Equal("after-host", args["message"]);
            Assert.False(string.IsNullOrEmpty(args["handlerId"]), "the notice carries no handler id");

            // The session survives the reclassified fault: the next dispatch, a handler that
            // begins no shell call and completes, returns rc 0 and its frame arrives before the
            // export returns, as a synchronous part's frames always do.
            Assert.DoesNotContain(FrameTexts(frames), t => t.StartsWith("ok:", StringComparison.Ordinal));
            int next = DispatchBounded(HandlerFor(frames, "click", "next-ok"), """{"name":"click"}""");
            Assert.True(next == 0, $"rc was {next}: the dispatch after a reclassified fault did not complete normally.");
            Assert.True(FrameTexts(frames).Contains("ok:1"),
                "the dispatch after a reclassified fault returned, but its frame never arrived: the session did not survive.");
        }
        finally { TearDown(pending, previous); }
    });

    [Fact]
    public Task AFaultNoticeAfterABegunCall_IsNotBegunOnTheDispatchingThread() => OffPool.Run(() =>
    {
        // Exports sends the FaultedAfterShellCall notice from the pool, so the shell is never
        // re-entered from its own dispatch lane: a shell that serialises hostCallBegin behind
        // the dispatch it is inside would otherwise wait on itself.
        var (rc, _, pending, previous) = DispatchProbe("host-throw");
        try
        {
            Assert.True(rc == 0, $"anchor: rc was {rc}, so the fault was not classified as after a begun call "
                + "and no notice of this kind was sent.");
            Assert.True(WaitUntil(() => Notices().Count > 0, Budget), "no FaultNotice reached the shell.");
            int dispatchThread = s_lastDispatchThread;
            int noticeThread = FakeShellHost.HostCallBeginThread(Assert.Single(Notices()).RequestId);
            int renderThread = HostSession.EnsureSession().RenderThreadId;
            Assert.True(dispatchThread > 0 && noticeThread > 0,
                $"anchor: a thread was not recorded: dispatch {dispatchThread}, notice {noticeThread}.");
            Assert.True(noticeThread != dispatchThread,
                $"the FaultNotice was begun on thread {noticeThread}, the thread that called DispatchEventCore: "
                + "the shell was re-entered from its own dispatch lane.");
            // The notice must also be off the render thread: a notice sent synchronously from the
            // classification, which runs on the render thread, is not on the dispatch thread
            // either, so the check above alone would pass it.
            Assert.True(renderThread > 0 && noticeThread != renderThread,
                $"the FaultNotice was begun on thread {noticeThread}, the render thread {renderThread}: "
                + "it was sent synchronously from the classification instead of from the pool.");
        }
        finally { TearDown(pending, previous); }
    });

    [Fact]
    public Task AFaultAfterAnInlineAnsweredFetch_IsAFaultNotice_AndRc0() => OffPool.Run(() =>
    {
        var (rc, _, pending, previous) = DispatchProbe("fetch-throw", autoCompleteFetch: true);
        try
        {
            Assert.True(FakeShellHost.FetchesCompletedInsideBegin == 1,
                $"anchor: the fake must answer the fetch inside fetchBegin, but it answered "
                + $"{FakeShellHost.FetchesCompletedInsideBegin} that way; without it this fact tests nothing.");
            Assert.True(rc == 0, $"rc was {rc}: a fault after the handler began a fetch the shell answered inside "
                + "begin came back as the dispatch's rc.");
            Assert.True(WaitUntil(() => Notices().Count > 0, Budget), "no FaultNotice for a fault after a begun fetch.");
            var args = NativeShellBridge.ParseFlatJsonObject(Assert.Single(Notices()).Args);
            Assert.Equal("click", args["event"]);
            Assert.Equal(typeof(InvalidOperationException).FullName, args["type"]);
            Assert.Equal("after-fetch", args["message"]);
            Assert.False(string.IsNullOrEmpty(args["handlerId"]), "the notice carries no handler id");
        }
        finally { TearDown(pending, previous); }
    });

    // ── 16.7 regression guards: the mount and the back probe's hold ──
    //
    // 16.7 classifies a fault after a begun shell call and changes no scheduling. The first
    // 16.7 design added a yield after begin, and that broke exactly the two things below.
    //   - The mount guard goes red if a later change puts a yield back after begin: a call
    //     the shell answers inside begin must still complete synchronously.
    //   - The hold guard pins that BackHoldProbe holds the render thread and releases when the
    //     shell answers. Since #575 a capability call resumes on its caller's context, so
    //     blocking the render thread on a call started there deadlocks, by contract. The probe
    //     therefore starts its capture on the pool, and the guard goes red if the probe, or
    //     anything under it, makes the capture's continuation need the render thread again.
    //
    // DOES NOT COVER:
    //   - a yield after a FETCH begin. The mount guard's page awaits a host call only, so a
    //     yield added after BeginFetch alone leaves it green;
    //   - a held host call other than the camera call. The hold guard drives BackHoldProbe,
    //     which blocks on a camera capture; another op with its own path would need its own
    //     probe. Both rest on what the two probes call, read from their code.

    [Fact]
    public void AComponentAwaitingAnInlineAnsweredHostCall_InOnInitializedAsync_MountsSynchronously()
    {
        // Guards against any future scheduling change after begin. A page whose
        // OnInitializedAsync awaits a host call the shell answers inside begin must still render
        // synchronously, because Mount<T> refuses a first render that is not complete. The first
        // 16.7 design yielded after begin and broke exactly this mount.
        var frames = new List<RenderFrame>();
        try
        {
            NativeRenderer renderer = StartSession(strict: false, frames);
            Assert.True(FakeShellHost.AutoCompleteHostCall, "the fake must answer host calls inside begin.");

            renderer.Mount<InitAwaitMountProbe>(); // 1: Mount does not throw

            Assert.True(FakeShellHost.HostCallsCompletedInsideBegin == 1, // 2: the counter anchor
                $"anchor: the fake must answer the page's geolocation call INSIDE hostCallBegin, but it answered "
                + $"{FakeShellHost.HostCallsCompletedInsideBegin} that way; without it this fact tests nothing.");

            // 3: the mount frame, the first frame, already carries the continuation's text.
            RenderFrame first;
            lock (frames)
            {
                Assert.True(frames.Count > 0, "Mount returned but no frame was delivered.");
                first = frames[0];
            }
            Assert.True(first.Patches.OfType<ReplaceTextPatch>().Any(p => p.Text.StartsWith("init:", StringComparison.Ordinal)),
                "the first frame lacks the text set after the awaited host call: the first render was not synchronous.");
        }
        finally
        {
            HostSession.ResetForTests();
            NativeShellBridge.ResetForTests();
        }
    }

    [Fact]
    public Task TheBackHoldProbe_HoldsTheRenderThread_AndTheShellsAnswerReleasesIt() => OffPool.Run(() =>
    {
        // Guards that BackHoldProbe holds the render thread on an asynchronously answered camera
        // call and releases when the shell answers. The probe starts the capture on the pool, so
        // the capture's continuations never need the render thread it blocks. A capture started
        // on the render thread's context would post its continuation to that blocked thread and
        // deadlock, which since #575 is the documented contract for a blocking wait there. The
        // JVM BackNoticeTest and both device back tests drive this probe; this fact is the
        // bounded .NET pin. Under such a deadlock it reds within its budget, and its finally
        // abandons the deadlocked session through HostSession.AbandonForTests instead of
        // disposing it, so the next fact gets a fresh session and the rest of the run completes. Only the deadlocked render thread
        // stays blocked, a background thread left until the test process exits. The dispatch
        // worker is released: AbandonForTests shuts the dispatcher down with a zero join
        // budget, the join fails, and CancelPending cancels the post the worker waits on, so
        // DispatchEventCore takes its catch and returns rc 2. The 16.7 record's M7 row
        // measured this with the CI test command.
        var frames = new List<RenderFrame>();
        int rc = -1;
        bool started = false;
        using var returned = new ManualResetEventSlim(false);
        try
        {
            NativeRenderer renderer = StartSession(strict: false, frames);
            FakeShellHost.AutoCompleteHostCall = false; // the shell holds the capture
            renderer.Mount<BlazorNative.SampleApp.BackHoldProbe>();
            int hold = HandlerFor(frames, "click");

            var worker = new Thread(() =>
            {
                rc = Exports.DispatchEventCore((ulong)hold, """{"name":"click"}""");
                returned.Set();
            })
            { IsBackground = true, Name = "back-hold-probe" };
            worker.Start();
            started = true;

            // Anchor: the capture really began and the handler really is held on it.
            Assert.True(WaitUntil(() => FakeShellHost.HostCalls().Any(c => c.Op == (int)HostCallOp.Camera), Budget),
                "the Hold handler never began its camera call.");
            Assert.False(returned.Wait(TimeSpan.FromMilliseconds(200)),
                "the Hold dispatch returned while its camera call was still held: the probe no longer holds the render thread.");

            long capture = FakeShellHost.HostCalls().Single(c => c.Op == (int)HostCallOp.Camera).RequestId;
            Assert.Equal(0, NativeShellBridge.CompleteHostCall(capture, 1, null)); // 1 = Cancelled

            Assert.True(returned.Wait(Budget),
                $"the Hold dispatch did not return within {Budget.TotalSeconds:0}s of the shell answering its camera "
                + "call. The render thread is blocked on a call whose continuation was posted back to the render "
                + "thread itself: the probe's capture no longer starts off the render thread's context.");
            Assert.Equal(0, rc);
            Assert.True(WaitUntil(() =>
            {
                lock (frames)
                    return frames.SelectMany(f => f.Patches.OfType<ReplaceTextPatch>())
                        .Any(p => p.Text == BlazorNative.SampleApp.BackHoldProbe.ReleasedPrefix + "Cancelled");
            }, Budget), "the released Hold handler never rendered its echo.");
        }
        finally
        {
            // An assertion that failed before the answer leaves the camera call held, and the
            // Hold handler blocking the render thread on it. Until the dispatch returns, within
            // the budget, answer every camera call seen so far, as the shell would. The log is
            // read again on each pass, so a begin that lands late is answered too. Each call is
            // answered once; one the body already answered gives rc 1, which is benign here.
            // Skipped when the worker never started: then nothing is held.
            if (started)
            {
                var answered = new HashSet<long>();
                var sw = Stopwatch.StartNew();
                do
                {
                    foreach (var call in FakeShellHost.HostCalls().Where(c => c.Op == (int)HostCallOp.Camera))
                    {
                        if (answered.Add(call.RequestId))
                            NativeShellBridge.CompleteHostCall(call.RequestId, 1, null);
                    }
                }
                while (!returned.Wait(TimeSpan.FromMilliseconds(50)) && sw.Elapsed < Budget);
            }
            // A released handler, or one never dispatched, lets the session go normally. A
            // deadlocked one would hang ResetForTests, whose dispose waits on the blocked render
            // thread with no bound, and with it every later fact. So it is abandoned instead:
            // detached without a dispose, its render thread left blocked while the cancelled
            // post releases the dispatch worker with rc 2. The fact has already failed.
            if (!started || returned.IsSet)
                HostSession.ResetForTests();
            else
                HostSession.AbandonForTests();
            NativeShellBridge.ResetForTests();
        }
    });

    private sealed class InitAwaitMountProbe : ComponentBase
    {
        private string _status = "pending";
        [Inject] public IMobileBridge Bridge { get; set; } = default!;

        protected override async Task OnInitializedAsync()
        {
            var s = await Bridge.CheckGeolocationPermissionAsync();
            _status = "init:" + s;
        }

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            b.OpenElement(0, "text");
            b.AddContent(1, _status);
            b.CloseElement();
        }
    }

    [Fact]
    public Task AHostCallTheShellRefusesToBegin_FaultsTheHandlerWithRc2_AndSendsNoNotice() => OffPool.Run(() =>
    {
        var (rc, _, pending, previous) = DispatchProbe("refused-begin", hostCallBeginReturnCode: -1);
        try
        {
            // The log, not LastHostCallOp: a FaultNotice sent from the pool under a mutation would
            // overwrite LastHostCallOp and red this anchor instead of the rc. The log keeps refused begins.
            Assert.True(FakeShellHost.HostCalls().Any(c => c.Op == (int)HostCallOp.Geolocation),
                "anchor: the begin was never attempted, so this fact tests nothing.");
            Assert.True(rc == 2, $"rc was {rc}: a begin the shell refused throws into the handler before any shell "
                + "call is begun, so that fault must stay the dispatch's rc 2.");
            Assert.Empty(Notices());
        }
        finally { TearDown(pending, previous); }
    });

    [Fact]
    public Task AFetchTheShellRefusesToBegin_FaultsTheHandlerWithRc2_AndSendsNoNotice() => OffPool.Run(() =>
    {
        var (rc, _, pending, previous) = DispatchProbe("refused-fetch", fetchBeginReturnCode: -1);
        try
        {
            // FetchBeginFn records the url before it checks its return code, so this proves the
            // begin was attempted, and refused.
            Assert.True(FakeShellHost.LastFetchUrl == "https://refused.test/",
                $"anchor: the fetch begin was never attempted, the last fetch url was '{FakeShellHost.LastFetchUrl}', "
                + "so this fact tests nothing.");
            Assert.True(rc == 2, $"rc was {rc}: a fetch begin the shell refused throws into the handler before any shell "
                + "call is begun, so that fault must stay the dispatch's rc 2.");
            lock (pending) Assert.True(pending.Count == 0, "nothing may still be running after a synchronous fault");
            Assert.Empty(Notices());
        }
        finally { TearDown(pending, previous); }
    });

    [Fact]
    public Task AFaultAfterBeginningAHostCall_WithoutAwaitingIt_IsAFaultNotice_AndRc0() => OffPool.Run(() =>
    {
        var (rc, _, pending, previous) = DispatchProbe("begin-then-throw");
        try
        {
            Assert.True(rc == 0, $"rc was {rc}: a fault after the handler BEGAN a host call must be a FaultNotice, "
                + "even when it never awaited the call. The contract's boundary is the begin, not the await.");
            Assert.True(WaitUntil(() => Notices().Count > 0, Budget), "no FaultNotice for a fault after a begun call.");
            Assert.Equal("after-begin", NativeShellBridge.ParseFlatJsonObject(Assert.Single(Notices()).Args)["message"]);
        }
        finally { TearDown(pending, previous); }
    });

    [Fact]
    public Task ACancellationAfterABegunHostCall_IsRc0_AndSendsNothing() => OffPool.Run(() =>
    {
        var (rc, _, pending, previous) = DispatchProbe("begin-then-cancel");
        try
        {
            Assert.True(ShellCallProbe.ReachedThrow, "anchor: the handler body never reached its throw, so rc 0 "
                + "and no notice would prove nothing.");
            Assert.True(FakeShellHost.HostCalls().Any(c => c.Op == (int)HostCallOp.Geolocation),
                $"anchor: the begin was not attempted; ops seen: [{string.Join(", ", FakeShellHost.HostCalls().Select(c => c.Op))}].");
            // Rule 7 limit, named in 17.1 from #494: no probe-side change can red this rc assertion,
            // because turning the cancellation into a fault after the begun call is rc 0 too. The
            // 16.8 re-audit's X2 reds the Assert.Empty below instead.
            Assert.True(rc == 0, $"rc was {rc}: a handler cancelled in its synchronous part after it began a host "
                + "call must match a late cancellation: rc 0 and nothing sent.");
            lock (pending) Assert.True(pending.Count == 0, "nothing may still be running");
            // rc 0 and an empty pending list exclude every notice source, so no wait is needed.
            Assert.Empty(Notices());
        }
        finally { TearDown(pending, previous); }
    });

    [Fact]
    public Task ACancellationWithNoShellCallBegun_IsAlsoRc0_AndSendsNothing() => OffPool.Run(() =>
    {
        var (rc, _, pending, previous) = DispatchProbe("cancel-only");
        try
        {
            Assert.True(ShellCallProbe.ReachedThrow, "anchor: the handler body never reached its throw, so rc 0 "
                + "and no notice would prove nothing.");
            lock (pending) Assert.True(pending.Count == 0, "nothing may still be running");
            Assert.True(rc == 0, $"rc was {rc}: a cancelled handler is not a fault, so it is rc 0 and sends nothing.");
            Assert.Empty(Notices());
        }
        finally { TearDown(pending, previous); }
    });

    [Fact]
    public Task AFaultWithNoShellCallBegun_IsStillRc2_Control() => OffPool.Run(() =>
    {
        var (rc, _, pending, previous) = DispatchProbe("completed-throw");
        try
        {
            Assert.True(rc == 2, $"rc was {rc}: a handler that began no shell call and faulted in its synchronous "
                + "part must still return rc 2.");
            lock (pending) Assert.True(pending.Count == 0, "nothing may still be running after a synchronous fault");
            // No wait is needed. rc 2 and an empty pending list exclude every notice source:
            // the FaultedAfterShellCall arm returns rc 0, and DeliverLateFault attaches only
            // to a Pending dispatch. So the check below is immediate by construction.
            Assert.Empty(Notices());
        }
        finally { TearDown(pending, previous); }
    });

    [Fact]
    public Task AFaultBeforeASiblingBeginsAShellCall_IsStillRc2_AndSendsNoNotice() => OffPool.Run(() =>
    {
        // The classification is ordered, not window-wide: a fault captured BEFORE any shell
        // call was begun stays rc 2, even when a later part of the same synchronous part
        // begins one. Here the handler's re-render mounts two siblings: the first throws in
        // OnInitialized, then the second begins a host call in OnInitialized.
        var (rc, _, pending, previous) = DispatchProbe("child-throw-then-sibling-begin");
        try
        {
            // Anchors: the first child really threw, the sibling really began its call, and
            // in that order. Without them rc 2 would only show that nothing was begun.
            Assert.True(ShellCallProbe.ChildThrowSeq > 0,
                "anchor: the first child never reached its throw, so this fact tests nothing.");
            Assert.True(FakeShellHost.HostCalls().Any(c => c.Op == (int)HostCallOp.Geolocation),
                $"anchor: the sibling's begin was not attempted; ops seen: [{string.Join(", ", FakeShellHost.HostCalls().Select(c => c.Op))}].");
            Assert.True(ShellCallProbe.SiblingBeginSeq > ShellCallProbe.ChildThrowSeq,
                $"anchor: the fault must come before the begin, but the child threw at {ShellCallProbe.ChildThrowSeq} "
                + $"and the sibling began at {ShellCallProbe.SiblingBeginSeq}.");
            Assert.True(rc == 2, $"rc was {rc}: the fault was captured before any shell call was begun, so it is the "
                + "dispatch's rc 2. A begin later in the same synchronous part must not reclassify an earlier fault.");
            lock (pending) Assert.True(pending.Count == 0, "nothing may still be running after a synchronous fault");
            // rc 2 and an empty pending list exclude every FaultNotice source, as in the control.
            Assert.Empty(Notices());
        }
        finally { TearDown(pending, previous); }
    });

    [Fact]
    public Task AChildsBegunCall_DuringTheReRender_MarksTheDispatch_SoALaterRenderFaultIsRc0() => OffPool.Run(() =>
    {
        // 17.1, from #494: the re-render is part of the handler's synchronous part and flows its
        // scope, so a call a CHILD begins there marks the dispatch, and a render fault after it
        // in the same synchronous part is a FaultNotice with rc 0. The mirror of the sibling-order
        // fact above, and a guard on 17.1's flowing check in NoteShellCallBegun: a child's render
        // must still mark.
        var (rc, _, pending, previous) = DispatchProbe("child-begin-then-sibling-throw");
        try
        {
            Assert.True(FakeShellHost.HostCalls().Any(c => c.Op == (int)HostCallOp.Geolocation),
                $"anchor: the child's begin was not attempted; ops seen: [{string.Join(", ", FakeShellHost.HostCalls().Select(c => c.Op))}].");
            Assert.True(ShellCallProbe.ChildThrowSeq > ShellCallProbe.SiblingBeginSeq && ShellCallProbe.SiblingBeginSeq > 0,
                $"anchor: the begin must come before the fault, but the child began at {ShellCallProbe.SiblingBeginSeq} "
                + $"and the sibling threw at {ShellCallProbe.ChildThrowSeq}.");
            Assert.True(rc == 0, $"rc was {rc}: the child's begun call marks the dispatch, so the later render fault "
                + "is a FaultNotice with rc 0, not the dispatch's rc 2.");
            Assert.True(WaitUntil(() => Notices().Count > 0, Budget), "no FaultNotice for the render fault after the begun call.");
            Assert.Equal("child-after-begin", NativeShellBridge.ParseFlatJsonObject(Assert.Single(Notices()).Args)["message"]);
        }
        finally { TearDown(pending, previous); }
    });

    [Fact]
    public Task ANoticeDotNetSends_DoesNotMarkTheDispatch_SoAFaultAfterItIsRc2() => OffPool.Run(() =>
    {
        var (rc, _, pending, previous) = DispatchProbe("notice-then-throw");
        try
        {
            // Rule 2 anchor: the probe's own notice really was begun inside the synchronous
            // part, so the rc below is about a dispatch that went through the notice path.
            var messages = Notices()
                .Select(n => NativeShellBridge.ParseFlatJsonObject(n.Args)["message"])
                .ToList();
            Assert.True(messages.Contains("notice"),
                $"anchor: the probe's FaultNotice was not begun; notices seen: [{string.Join(", ", messages)}]");
            Assert.True(rc == 2, $"rc was {rc}: a notice .NET sends is not a shell call the handler began, so a "
                + "fault after it must stay rc 2.");
            // 17.1, from #494: read the notices again after the rc, with nothing pending. rc 2 and an
            // empty pending list exclude every notice source, as in the control, so this check is
            // immediate by construction; reading the list taken before the rc checked nothing.
            lock (pending) Assert.True(pending.Count == 0, "nothing may still be running after a synchronous fault");
            Assert.DoesNotContain("after-notice",
                Notices().Select(n => NativeShellBridge.ParseFlatJsonObject(n.Args)["message"]));
        }
        finally { TearDown(pending, previous); }
    });

    [Theory]
    [InlineData("back-state-then-throw")]
    [InlineData("back-unhandled-then-throw")]
    public Task ABackNoticeDotNetSends_DoesNotMarkTheDispatch_SoAFaultAfterItIsRc2(string label) => OffPool.Run(() =>
    {
        // The other two notices .NET sends itself. Each reaches InvokeHostCallAsync through
        // SendNotice, which passes markDispatch false. Before that parameter the exclusion was
        // an op list with one arm per notice, and dropping either arm alone left every other
        // fact green; each notice keeps its own case so a notice that bypasses SendNotice reds.
        int op = label == "back-state-then-throw" ? (int)HostCallOp.BackState : (int)HostCallOp.BackUnhandled;
        var (rc, _, pending, previous) = DispatchProbe(label);
        try
        {
            // Anchor: the probe's notice really was begun inside the synchronous part.
            Assert.True(FakeShellHost.HostCalls().Any(c => c.Op == op),
                $"anchor: the probe's notice, op {op}, was not begun; ops seen: "
                + $"[{string.Join(", ", FakeShellHost.HostCalls().Select(c => c.Op))}]");
            Assert.True(rc == 2, $"rc was {rc}: a notice .NET sends, op {op}, is not a shell call the handler began, "
                + "so a fault after it must stay rc 2.");
            lock (pending) Assert.True(pending.Count == 0, "nothing may still be running after a synchronous fault");
            // rc 2 and an empty pending list exclude every FaultNotice source, as in the control.
            Assert.Empty(Notices());
        }
        finally { TearDown(pending, previous); }
    });

    [Fact]
    public Task AShellCallBegunOnAnotherThread_DoesNotMarkTheDispatch_SoAFaultAfterItIsRc2() => OffPool.Run(() =>
    {
        // The mark is thread-bound to the synchronous part, never the flowing AsyncLocal scope.
        // A call begun on another thread carries the flowing scope but runs off the dispatch's
        // thread, so it must not mark the dispatch, and the synchronous fault after it stays
        // rc 2. The call is begun on a dedicated thread that the ExecutionContext flows to, and
        // not on the pool, because a pool thread put the queue delay of xunit's busy pool
        // inside the 1 s dispatch bound (#564, 18.9).
        var (rc, _, pending, previous) = DispatchProbe("thread-begin-then-throw");
        try
        {
            // Anchors: the call really was begun, answered inside begin, on a thread other than
            // the handler's, which the dispatch's flowing scope reached. Without them rc 2 would
            // only show that no call was begun, or that the scope never left the handler's thread.
            Assert.True(FakeShellHost.HostCalls().Any(c => c.Op == (int)HostCallOp.Geolocation),
                $"anchor: the begin was not attempted; ops seen: [{string.Join(", ", FakeShellHost.HostCalls().Select(c => c.Op))}].");
            Assert.True(FakeShellHost.HostCallsCompletedInsideBegin == 1,
                $"anchor: the fake answered {FakeShellHost.HostCallsCompletedInsideBegin} calls inside begin, not 1.");
            Assert.True(ShellCallProbe.BeginThreadFault is null,
                $"anchor: the begin thread threw: {ShellCallProbe.BeginThreadFault}");
            Assert.True(ShellCallProbe.BeginThread > 0 && ShellCallProbe.BeginThread != ShellCallProbe.HandlerThread,
                $"anchor: the call was begun on thread {ShellCallProbe.BeginThread}, the handler ran on "
                + $"{ShellCallProbe.HandlerThread}; the begin must be on another thread.");
            Assert.True(ShellCallProbe.FlowingScopeSeenOnBeginThread,
                "anchor: the dispatch's flowing scope was not set on the begin thread after its begin returned, "
                + "so the scope did not reach that thread, and rc 2 would not show that the mark ignores that scope.");
            Assert.True(rc == 2, $"rc was {rc}: a call begun on another thread is not marked, so a synchronous fault "
                + "after it stays rc 2. rc 0 means the dispatch was marked although no call was begun on its synchronous "
                + "part's thread, for example because the mark followed the flowing scope.");
            lock (pending) Assert.True(pending.Count == 0, "nothing may still be running after a synchronous fault");
            // rc 2 and an empty pending list exclude every notice source, as in the control.
            Assert.Empty(Notices());
        }
        finally { TearDown(pending, previous); }
    });

    [Fact]
    public Task DispatchUiEventAsync_FaultsWithAFaultAfterABegunHostCall() => OffPool.Run(() =>
    {
        // DispatchUiEventAsync is the direct caller's path, BnTestHost's and the Renderer
        // tests'. It has no FaultNotice, so the classification must not swallow the fault:
        // its Task faults with it, exactly as for a plain synchronous fault.
        var frames = new List<RenderFrame>();
        var pending = new List<Task>();
        Action<ulong, string, Task>? previous = Exports.PendingDispatchObserver;
        try
        {
            NativeRenderer renderer = StartSession(strict: false, frames);
            renderer.Mount<ShellCallProbe>();
            int handlerId = HandlerFor(frames, "click", "begin-then-throw");

            Task dispatch = renderer.DispatchUiEventAsync(new NativeUiEvent(0, handlerId, "click", null));

            Assert.True(WaitUntil(() => dispatch.IsCompleted, Budget), "DispatchUiEventAsync did not complete");
            // Anchor: the bridge really began the geolocation call, so the dispatch was marked.
            Assert.Contains(FakeShellHost.HostCalls(), c => c.Op == (int)HostCallOp.Geolocation);
            Assert.True(dispatch.IsFaulted,
                $"DispatchUiEventAsync ended {dispatch.Status}: a fault after a begun host call was swallowed "
                + "on the direct path, which has no FaultNotice to carry it.");
            var fault = Assert.IsType<InvalidOperationException>(dispatch.Exception!.InnerException);
            Assert.Equal("after-begin", fault.Message);
        }
        finally { TearDown(pending, previous); }
    });

    // ── 17.1 (#464): a fault belongs to the dispatch whose own code raised it ──
    //
    // Dispatch A awaits a TaskCompletionSource the app made WITHOUT RunContinuationsAsynchronously.
    // Dispatch B's handler completes it, so A's continuation runs inline inside B's synchronous
    // part, on the render thread, inside B's window. Its execution context still flows A's scope,
    // and that is what tells the two apart: a fault A's own code raises is A's, a late FaultNotice
    // under A's handler id, and B keeps its own rc. A call A's continuation begins never marks B.
    // Code that flows no dispatch scope is still the window's, and a fault from a dispatch that has
    // already finished goes to the no-window path, never to the window. Each fact's anchor,
    // InlineContinuationProbe.RanInsideB, proves the continuation really ran inside B's window.
    //
    // DOES NOT COVER:
    //   - a flowing scope that another renderer owns: treated as no flow, so the window's. That
    //     rests on reading HandleException; a second renderer in one process has no test here;
    //   - a nested dispatch: B's own fire-and-forget continuation running inline inside a window C
    //     opened while B's synchronous part was still open. Not built here; it rests on reading.
    //
    // COVERED SINCE 18.2 (#500), and listed above as gaps until then: a re-render that A's
    // continuation queues inside B's window, and work it queues there through RunAfterDispatch.
    // A fault in either is A's now. The 18.2 section below pins both and states its own limits.

    [Fact]
    public Task AnInlineContinuationsFault_IsItsOwnDispatchs_NotTheWindows() => OffPool.Run(() =>
    {
        var run = DispatchTwo("a-await-then-throw", "b-complete");
        try
        {
            Assert.True(InlineContinuationProbe.RanInsideB,
                "anchor: A's continuation did not run inline inside B's synchronous part, so this proves nothing.");
            Assert.True(run.RcA == 0, $"A returned rc {run.RcA}; it suspended on the gate, so its synchronous part was clean.");
            Assert.True(run.RcB == 0, $"rc was {run.RcB}: B's own synchronous part did not fault. A's fault was charged to "
                + "B's window, which is #464.");
            Assert.True(WaitUntil(() => Notices().Count > 0, Budget),
                "no FaultNotice: A's fault was lost instead of reaching A as a late fault.");
            var args = NativeShellBridge.ParseFlatJsonObject(Assert.Single(Notices()).Args);
            Assert.Equal(run.HandlerA.ToString(CultureInfo.InvariantCulture), args["handlerId"]);
            Assert.Equal("a-late", args["message"]);
        }
        finally { TearDown(run.Pending, run.Previous); }
    });

    [Fact]
    public Task AnInlineContinuationsFault_LeavesTheWindowsOwnFault_Rc2() => OffPool.Run(() =>
    {
        var run = DispatchTwo("a-await-then-throw", "b-complete-then-throw");
        try
        {
            Assert.True(InlineContinuationProbe.RanInsideB, "anchor: A's continuation did not run inside B's window.");
            Assert.True(run.RcB == 2, $"rc was {run.RcB}: B faulted in its own synchronous part after completing the gate, "
                + "and that fault must be its rc 2, not lost behind A's.");
            Assert.True(WaitUntil(() => Notices().Count > 0, Budget), "no FaultNotice for A's fault.");
            WaitForNoticeSends();
            var notices = Notices().Select(n => NativeShellBridge.ParseFlatJsonObject(n.Args)).ToList();
            // 19.6 (#562): this count carries "B's own fault is not sent as a notice". A separate
            // check for b-own among the notices could only fail after this count had already failed.
            Assert.True(notices.Count == 1, $"{notices.Count} FaultNotices were sent, not one, with messages "
                + $"[{string.Join(", ", notices.Select(n => n["message"]))}]: only A's fault is late, and B's own "
                + "fault is its rc 2, not a notice.");
            var single = notices[0];
            Assert.Equal(run.HandlerA.ToString(CultureInfo.InvariantCulture), single["handlerId"]);
            Assert.Equal("a-late", single["message"]);
        }
        finally { TearDown(run.Pending, run.Previous); }
    });

    [Fact]
    public Task ACallBegunByAnInlineContinuation_DoesNotMarkTheWindow() => OffPool.Run(() =>
    {
        var run = DispatchTwo("a-await-then-begin-and-throw", "b-complete-then-throw");
        try
        {
            Assert.True(InlineContinuationProbe.RanInsideB, "anchor: A's continuation did not run inside B's window.");
            Assert.True(FakeShellHost.HostCalls().Any(c => c.Op == (int)HostCallOp.Geolocation),
                "anchor: A's continuation never began its geolocation call.");
            Assert.True(run.RcB == 2, $"rc was {run.RcB}: the call A's continuation began marked B, so B's own "
                + "synchronous fault became rc 0. Only B's own synchronous part may mark B.");
            Assert.True(WaitUntil(() => Notices().Count > 0, Budget), "no FaultNotice for A's fault.");
            var args = NativeShellBridge.ParseFlatJsonObject(Assert.Single(Notices()).Args);
            Assert.Equal(run.HandlerA.ToString(CultureInfo.InvariantCulture), args["handlerId"]);
        }
        finally { TearDown(run.Pending, run.Previous); }
    });

    [Fact]
    public Task AFaultWithNoDispatchFlow_InsideAWindow_IsTheWindows() => OffPool.Run(() =>
    {
        var run = DispatchTwo("a-register-no-flow", "b-complete");
        try
        {
            Assert.True(InlineContinuationProbe.RanInsideB, "anchor: the no-flow continuation did not run inside B's window.");
            Assert.True(InlineContinuationProbe.SawNoFlow,
                "anchor: the continuation was meant to flow no dispatch scope, but the renderer saw one.");
            Assert.True(run.RcB == 2, $"rc was {run.RcB}: a fault from code that flows no dispatch is the window's, "
                + "so nothing that is B's today becomes unreported.");
            lock (run.Pending) Assert.True(run.Pending.Count == 0, "nothing may still be running");
            Assert.Empty(Notices());
        }
        finally { TearDown(run.Pending, run.Previous); }
    });

    [Fact]
    public Task AFinishedDispatchsFault_InsideAWindow_IsNotTheWindows() => OffPool.Run(() =>
    {
        var log = new List<string>();
        Action<BnLogLevel, string, string>? sink = BnLog.Sink;
        BnLog.Sink = (_, category, message) => { lock (log) log.Add($"{category}: {message}"); };
        try
        {
            var run = DispatchTwo("a-register-flowing", "b-complete");
            try
            {
                Assert.True(InlineContinuationProbe.RanInsideB, "anchor: A's continuation did not run inside B's window.");
                Assert.True(run.RcA == 0, $"A returned rc {run.RcA}; it finished cleanly, so its scope is Done.");
                Assert.True(run.RcB == 0, $"rc was {run.RcB}: A's code raised the fault after A finished. It is A's, and "
                    + "A can no longer report it, so it is logged and never charged to B's window.");
                lock (run.Pending) Assert.True(run.Pending.Count == 0, "nothing may still be running");
                WaitForNoticeSends();
                Assert.True(Notices().Count == 0, "a FaultNotice was sent for a finished dispatch's fault, which nothing can report.");
                lock (log)
                {
                    string line = Assert.Single(log, l => l.Contains("a-orphan", StringComparison.Ordinal));
                    Assert.True(line.Contains(NativeRenderer.FinishedDispatchFaultLogLabel, StringComparison.Ordinal),
                        $"the fault was logged, but not as a finished dispatch's fault inside another window: {line}");
                }
            }
            finally { TearDown(run.Pending, run.Previous); }
        }
        finally { BnLog.Sink = sink; }
    });

    [Fact]
    public Task AFinishedDispatchsFault_InsideAWindow_IsLoggedInStrictModeToo() => OffPool.Run(() =>
    {
        // From the 17.1 final review: in strict mode the no-window path rethrows, and inside B's
        // window that throw lands in a Task nobody observes, so the fault vanished with no log.
        // Strict mode exists to make faults loud; a finished dispatch's fault must still be logged.
        var log = new List<string>();
        Action<BnLogLevel, string, string>? sink = BnLog.Sink;
        BnLog.Sink = (_, category, message) => { lock (log) log.Add($"{category}: {message}"); };
        try
        {
            var run = DispatchTwo("a-register-flowing", "b-complete", strict: true);
            try
            {
                Assert.True(InlineContinuationProbe.RanInsideB, "anchor: A's continuation did not run inside B's window.");
                Assert.True(run.RcB == 0, $"rc was {run.RcB}: a finished dispatch's fault is never charged to B's window.");
                lock (log) Assert.True(log.Any(l => l.Contains("a-orphan", StringComparison.Ordinal)
                        && l.Contains(NativeRenderer.FinishedDispatchFaultLogLabel, StringComparison.Ordinal)),
                    "the finished dispatch's fault vanished in strict mode: nothing logged it, nothing reported it.");
            }
            finally { TearDown(run.Pending, run.Previous); }
        }
        finally { BnLog.Sink = sink; }
    });

    // ── 18.2 (#500): charge a fault in queued work to the dispatch that queued it ──
    //
    // 17.1 charges a fault that A's own code raises inside B's window to A. Two kinds of work
    // A's inline continuation leaves in B's window still ran later under B's flow, so B was
    // charged: a re-render A queued, by StateHasChanged or by ComponentBase's own render after
    // A's handler completes, and an action A queued through RunAfterDispatch. 18.2 tags both
    // with A. A queued action carries A as its queuer. A re-render is found at the flow switch
    // to and away from A inside the window: every ComponentBase whose pending-render flag went
    // from clear to set in between is tagged with A. The tag is used up by that component's
    // first render, which Blazor announces through its Debug RenderingComponent log call. A
    // fault in tagged work is A's late fault, or a log line once A has finished, and never the
    // window's. B's window holds A open from the queuing, or from the segment's entry, until
    // its outermost close, so A's pending Task cannot finish first and lose the fault: the
    // Done trap. Each two-dispatch fact's anchor, RanInsideB, proves A's continuation really
    // ran inside B's window.
    //
    // The first four facts pin the Blazor internals this reads. ComponentBase keeps a private
    // flag, _hasPendingQueuedRender. StateHasChanged sets it when it enqueues a render, and the
    // component's render fragment clears it as that render starts. BlazorInterop reads it, and
    // VerifyAccessors checks at load that it exists.
    //
    // DOES NOT COVER:
    //   - a custom IComponent that A re-renders inside B's window. It has no pending-render flag
    //     to read, so its render is not tagged, and a fault in it stays B's;
    //   - a component B had already dirtied before A's segment opened, which A dirtied again. It
    //     renders once, in B's batch, and is B's: its flag was already set at the snapshot, and
    //     nothing observable separates the two;
    //   - a child re-render that A's tagged render enqueues. It is not tagged, so it is B's. Only
    //     a synchronous fault during the tagged render itself is A's, a child's
    //     SetParametersAsync or a Dispose included;
    //   - frame delivery of the mixed batch. A fault in UpdateDisplayAsync is batch-level and
    //     stays B's, as before 18.2;
    //   - inline segments outside a dispatch window, during a mount or a host-event arm. There
    //     A's StateHasChanged renders at once under A's flow, so it is A's through 17.1, unless a
    //     batch that is not a dispatch is in progress. Not built here; it rests on reading;
    //   - a nested edge: a nested dispatch B that returned synchronously, whose inline
    //     continuation queued work inside a window C nested in B. B is Done at its synchronous
    //     return, so B's tagged fault is logged as a finished dispatch's, while B's untagged
    //     actions still land in the outer window O's fault. Not built; it rests on reading
    //     DispatchSyncPart's nested close;
    //   - inside a nested window D, a switch to the outer window B's own flow makes B hold
    //     itself. The hold is released at B's outermost close, so nothing hangs. A fault in work
    //     tagged with B there goes to B's late fault while B's synchronous part is still open.
    //     If B then returns completed or faulted, DispatchSyncPart never reads the late fault,
    //     so it is only logged under LateFaultLogLabel and reaches no rc and no notice; before
    //     18.2 it was D's rc. 17.1's nested edge for B's own code behaves the same way. Not
    //     pinned;
    //   - a batch that a fault ends early. Since 19.5 (#593) a strict render or dispose fault
    //     inside a batch no longer ends it: the fault parks, the batch is delivered with its
    //     removes, and the fault then surfaces; StrictBatchDeliveryTests and
    //     StrictParkingEdgeTests pin that. The #164 binding abort still drops its batch, in strict
    //     mode too, by design: its disposed components are cleaned up at the next batch, which
    //     AComponentDisposedInABatchAFaultEnded_IsDroppedFromTheLiveSet pins, but their remove
    //     patches are never delivered, so the host's view tree is undefined until the next
    //     successful mount. The call sites of a dropped batch's disposed handler ids are removed
    //     before the rethrow; DroppedBatchCallSiteTests pins that for the #164 abort;
    //   - a throw from that cleanup. It runs inside UpdateDisplayAsync's try, so it is routed
    //     like any other frame fault, but no public path makes the cleanup throw. Not pinned;
    //   - the self-tag check in HandleException. It is defence in depth: EnterSegment never
    //     opens a segment for the window itself, so no tag names it, and removing the check
    //     alone leaves every fact green. ARenderBQueuesItself_IsStillTheWindows reds only with
    //     EnterSegment's check removed too;
    //   - the call in VerifyAccessors that runs PendingQueuedRenderFieldProblem at load. The
    //     check is pinned by its own fact; a deleted call would go unnoticed until a Blazor
    //     patch drops the field;
    //   - a flowing scope that another renderer owns: RunAfterDispatch treats it as no flow, so
    //     the action stays the window's. That rests on reading; a second renderer in one
    //     process has no test here.

    [Fact]
    public Task HasPendingQueuedRender_ReadsBlazorsFlag() => OffPool.Run(() =>
    {
        var frames = new List<RenderFrame>();
        // TearDown requires both arguments; this fact dispatches nothing, so they stay empty.
        var pending = new List<Task>();
        Action<ulong, string, Task>? previous = Exports.PendingDispatchObserver;
        try
        {
            NativeRenderer renderer = StartSession(strict: false, frames);
            PendingFlagProbe.Reset();
            renderer.Mount<PendingFlagHost>();
            Assert.NotNull(PendingFlagProbe.Target);
            Assert.NotNull(PendingFlagProbe.Trigger);

            // B's render runs inside an open batch, so A's StateHasChanged only enqueues.
            renderer.Dispatcher.InvokeAsync(() => BlazorInterop.StateHasChangedViaAccessor(PendingFlagProbe.Trigger!))
                .GetAwaiter().GetResult();

            Assert.True(PendingFlagProbe.FlagInsideBatch,
                "the accessor did not see StateHasChanged set Blazor's pending-render flag");
            bool after = renderer.Dispatcher.InvokeAsync(
                () => BlazorInterop.HasPendingQueuedRender(PendingFlagProbe.Target!)).GetAwaiter().GetResult();
            Assert.False(after, "the flag stayed set after the render");
        }
        finally { TearDown(pending, previous); }
    });

    [Fact]
    public Task BlazorsRenderingComponentEvent_ReachesTheRenderer() => OffPool.Run(() =>
    {
        var frames = new List<RenderFrame>();
        var pending = new List<Task>();
        Action<ulong, string, Task>? previous = Exports.PendingDispatchObserver;
        try
        {
            NativeRenderer renderer = StartSession(strict: false, frames);
            PendingFlagProbe.Reset();
            renderer.Mount<PendingFlagHost>();
            renderer.ForceRenderLogForTests = true;
            int before = renderer.RenderingComponentEventsForTests;

            renderer.Dispatcher.InvokeAsync(() => BlazorInterop.StateHasChangedViaAccessor(PendingFlagProbe.Trigger!))
                .GetAwaiter().GetResult();

            Assert.True(renderer.RenderingComponentEventsForTests > before,
                "Blazor's Debug RenderingComponent log call never reached the renderer: 18.2's re-render attribution has no signal, so #500 is back. Check Renderer.Log on this Blazor version.");
        }
        finally { TearDown(pending, previous); }
    });

    [Fact]
    public Task ForcingTheRenderLog_WritesNothingNewThroughBnLog() => OffPool.Run(() =>
    {
        var log = new List<string>();
        Action<BnLogLevel, string, string>? sink = BnLog.Sink;
        BnLogLevel level = BnLog.Level;
        var frames = new List<RenderFrame>();
        var pending = new List<Task>();
        Action<ulong, string, Task>? previous = Exports.PendingDispatchObserver;
        try
        {
            BnLog.Level = BnLogLevel.Warn;
            BnLog.Sink = (_, category, message) => { lock (log) log.Add($"{category}: {message}"); };
            NativeRenderer renderer = StartSession(strict: false, frames);
            PendingFlagProbe.Reset();
            renderer.Mount<PendingFlagHost>();
            renderer.ForceRenderLogForTests = true;
            int before = renderer.RenderingComponentEventsForTests;
            lock (log) log.Clear();

            renderer.Dispatcher.InvokeAsync(() => BlazorInterop.StateHasChangedViaAccessor(PendingFlagProbe.Trigger!))
                .GetAwaiter().GetResult();

            Assert.True(renderer.RenderingComponentEventsForTests > before,
                "anchor: the RenderingComponent event was not counted, so this fact proves nothing.");
            lock (log) Assert.False(log.Any(l => l.Contains("RenderTree.Renderer", StringComparison.Ordinal)),
                "forcing the render log wrote Blazor's Debug lines through BnLog at Warn: the capture changed log output.");
        }
        finally
        {
            BnLog.Sink = sink;
            BnLog.Level = level;
            TearDown(pending, previous);
        }
    });

    [Fact]
    public void PendingQueuedRenderFieldProblem_NamesTheFieldWhenItIsMissingOrNotBool()
    {
        string? present = BlazorInterop.PendingQueuedRenderFieldProblem(typeof(ComponentBase));
        Assert.True(present is null, $"the control: ComponentBase on this Blazor has the bool field, yet it was reported: {present}");
        string? missing = BlazorInterop.PendingQueuedRenderFieldProblem(typeof(NoFlagType));
        Assert.True(missing is not null && missing.Contains("_hasPendingQueuedRender"),
            $"a type without the field was not reported by name: {missing ?? "null"}");
        string? wrongType = BlazorInterop.PendingQueuedRenderFieldProblem(typeof(IntFlagType));
        Assert.True(wrongType is not null && wrongType.Contains("_hasPendingQueuedRender"),
            $"a non-bool field of that name was not reported by name: {wrongType ?? "null"}");
    }

    [Fact]
    public Task AnActionQueuedByAnInlineContinuation_IsItsOwnDispatchs_NotTheWindows() => OffPool.Run(() =>
    {
        // A's continuation runs inline inside B's window and queues an action through
        // RunAfterDispatch. The action runs when B's window closes, after A's handler Task has
        // already completed inside B's synchronous part. It is A's: A's completion waits for it,
        // and its fault reaches A as a late FaultNotice, never B's rc.
        var run = DispatchTwo("a-await-then-queue-throwing", "b-complete");
        try
        {
            Assert.True(InlineContinuationProbe.RanInsideB,
                "anchor: A's continuation did not run inline inside B's synchronous part, so this proves nothing.");
            Assert.True(run.RcB == 0, $"rc was {run.RcB}: the action A's continuation queued was charged to B's window, "
                + "which is #500.");
            Assert.True(WaitUntil(() => Notices().Count > 0, Budget),
                "no FaultNotice: the queued action's fault never reached A.");
            WaitForNoticeSends();
            var notices = Notices().Select(n => NativeShellBridge.ParseFlatJsonObject(n.Args)).ToList();
            Assert.True(notices.Count == 1, $"{notices.Count} FaultNotices were sent, not one: the queued action's fault must reach A once, and nothing else may.");
            Assert.True(notices[0]["handlerId"] == run.HandlerA.ToString(CultureInfo.InvariantCulture),
                $"the FaultNotice went to handler {notices[0]["handlerId"]}, not A's {run.HandlerA}: the queued action's fault was not charged to A.");
            Assert.True(notices[0]["message"] == "a-queued",
                $"the FaultNotice carried '{notices[0]["message"]}', not a-queued: A's notice does not carry the queued action's fault.");
        }
        finally { TearDown(run.Pending, run.Previous); }
    });

    [Fact]
    public Task ATaggedReRender_IsItsOwnDispatchs_NotTheWindows()
        => OffPool.Run(() => ATaggedReRenderIsItsOwnDispatchs(strict: false));

    [Fact]
    public Task ATaggedReRender_IsItsOwnDispatchs_InStrictModeToo()
        => OffPool.Run(() => ATaggedReRenderIsItsOwnDispatchs(strict: true));

    /// <summary>A's continuation runs inline inside B's window and pokes a child, whose render
    /// throws. B's batch renders it, under B's flow, but the render is A's: A gets a late
    /// FaultNotice, and B keeps rc 0. In strict mode too, since attribution runs before the
    /// strict rethrow.</summary>
    private static void ATaggedReRenderIsItsOwnDispatchs(bool strict)
    {
        var run = DispatchTwo("a-await-then-poke-throwing", "b-complete", strict);
        try
        {
            Assert.True(InlineContinuationProbe.RanInsideB,
                "anchor: A's continuation did not run inline inside B's synchronous part, so this proves nothing.");
            Assert.True(run.RcB == 0, $"rc was {run.RcB}: the re-render A's continuation queued was charged to B's window, which is #500.");
            Assert.True(WaitUntil(() => Notices().Count > 0, Budget),
                "no FaultNotice: A's re-render fault never reached A.");
            WaitForNoticeSends();
            var notices = Notices().Select(n => NativeShellBridge.ParseFlatJsonObject(n.Args)).ToList();
            Assert.True(notices.Count == 1, $"{notices.Count} FaultNotices were sent, not one: A's re-render fault must reach A once, and nothing else may.");
            Assert.True(notices[0]["handlerId"] == run.HandlerA.ToString(CultureInfo.InvariantCulture),
                $"the FaultNotice went to handler {notices[0]["handlerId"]}, not A's {run.HandlerA}: A's re-render fault was not charged to A.");
            Assert.True(notices[0]["message"] == "a-render",
                $"the FaultNotice carried '{notices[0]["message"]}', not a-render: A's notice does not carry A's re-render fault.");
        }
        finally { TearDown(run.Pending, run.Previous); }
    }

    [Fact]
    public Task TheReRenderAfterAnInlineHandlerCompletes_IsItsOwnDispatchs() => OffPool.Run(() =>
    {
        // A's handler completes inside B's window, and ComponentBase queues its after-handler
        // re-render there. B's batch renders it after A's handler Task has completed, so A's
        // completion must wait for it, or the fault could only be logged: the Done trap.
        //
        // A's pending Task resumes on the thread pool and can run while A's segment is still
        // open on the render thread. The seam makes that happen every run: before the segment
        // closes, it waits until A's pending Task has reached its settle, either waiting on a
        // hold or Done. Only the hold the window takes at segment entry keeps A from being Done
        // there, so without it this fact reds every run, whatever the pool's timing. The wait
        // runs inside B's dispatch, so B is given the fact Budget, not the export's 1 s, and the
        // wait's own 5 s stays under it: a pending Task that never gets there reds the settle
        // anchor, not B's dispatch timeout.
        int seamCalls = 0;
        bool doneAtFlush = false;
        bool settleReached = false;
        var run = DispatchTwo("a-await-then-arm-self", "b-complete", arm: renderer =>
            renderer.BeforeSegmentFlushForTests = (reachedSettle, isDone) =>
            {
                if (Interlocked.Increment(ref seamCalls) != 1)
                    return;
                settleReached = SpinWait.SpinUntil(reachedSettle, TimeSpan.FromSeconds(5));
                doneAtFlush = isDone();
            }, budgetB: Budget);
        try
        {
            Assert.True(InlineContinuationProbe.RanInsideB,
                "anchor: A's continuation did not run inline inside B's synchronous part, so this proves nothing.");
            Assert.True(Volatile.Read(ref seamCalls) == 1,
                $"anchor: the seam ran {seamCalls} times, not once as A's inline segment closed, so the race was not forced.");
            Assert.True(settleReached,
                "anchor: A's pending Task never reached its settle within 5 s while the segment was open, so the race was not forced.");
            Assert.True(run.RcB == 0, $"rc was {run.RcB}: the re-render A's continuation queued was charged to B's window, which is #500.");
            Assert.False(doneAtFlush,
                "A was Done before its inline segment closed: its pending Task resumed on the thread pool and finished while "
                + "the segment was still open, so nothing held A for its re-render. That is the Done trap.");
            Assert.True(WaitUntil(() => Notices().Count > 0, Budget),
                "no FaultNotice: Blazor's re-render after A's handler finished became a log line, because A was Done before B's batch rendered it. That is the Done trap.");
            WaitForNoticeSends();
            var notices = Notices().Select(n => NativeShellBridge.ParseFlatJsonObject(n.Args)).ToList();
            Assert.True(notices.Count == 1, $"{notices.Count} FaultNotices were sent, not one: the fault in Blazor's re-render after A's handler must reach A once, and nothing else may.");
            Assert.True(notices[0]["handlerId"] == run.HandlerA.ToString(CultureInfo.InvariantCulture),
                $"the FaultNotice went to handler {notices[0]["handlerId"]}, not A's {run.HandlerA}: the fault in Blazor's re-render after A's handler was not charged to A.");
            Assert.True(notices[0]["message"] == "a-after-render",
                $"the FaultNotice carried '{notices[0]["message"]}', not a-after-render: A's notice does not carry the fault in Blazor's re-render after A's handler.");
        }
        finally { TearDown(run.Pending, run.Previous); }
    });

    [Fact]
    public Task ATaggedReRendersFault_LeavesTheWindowsOwnFault_Rc2() => OffPool.Run(() =>
    {
        var run = DispatchTwo("a-await-then-poke-throwing", "b-complete-then-throw");
        try
        {
            Assert.True(InlineContinuationProbe.RanInsideB, "anchor: A's continuation did not run inside B's window.");
            Assert.True(run.RcB == 2, $"rc was {run.RcB}: B faulted in its own synchronous part after completing the gate, "
                + "and that fault must be its rc 2, not lost behind A's tagged re-render.");
            Assert.True(WaitUntil(() => Notices().Count > 0, Budget), "no FaultNotice for A's re-render fault.");
            WaitForNoticeSends();
            var notices = Notices().Select(n => NativeShellBridge.ParseFlatJsonObject(n.Args)).ToList();
            Assert.True(notices.Count == 1, $"{notices.Count} FaultNotices were sent, not one: only A's re-render fault is late.");
            Assert.True(notices[0]["handlerId"] == run.HandlerA.ToString(CultureInfo.InvariantCulture),
                $"the FaultNotice went to handler {notices[0]["handlerId"]}, not A's {run.HandlerA}: A's re-render fault was not charged to A.");
            Assert.True(notices[0]["message"] == "a-render",
                $"the FaultNotice carried '{notices[0]["message"]}', not a-render: B's fault and A's were swapped.");
        }
        finally { TearDown(run.Pending, run.Previous); }
    });

    // ── 18.2 (#500): the edges of the re-render tag ──
    //
    // A tag is A's for its component's FIRST render only, a Done A's tag is logged, the window
    // releases every hold whatever became of the tagged component, and a render nobody tagged
    // stays the window's. Each fact anchors the render ordering it builds.

    [Fact]
    public Task ARenderBQueuesItself_IsStillTheWindows() => OffPool.Run(() =>
    {
        // B pokes the target in its own synchronous part, then hops its flow away and back.
        // Nothing but B runs, so the target's render fault is B's rc 2 whatever segment rule is
        // in force.
        var run = DispatchTwo(null, "b-poke-throwing");
        try
        {
            Assert.True(InlineContinuationProbe.SawNoFlow, "anchor: B's flow hop never ran, so no segment switch happened.");
            Assert.True(RenderTarget.ThrowOn is null, "anchor: B's poke never rendered the target, so nothing threw.");
            Assert.True(run.RcB == 2, $"rc was {run.RcB}: a render B queued itself must stay B's rc 2; the tag rule over-reached.");
            Assert.True(WaitUntil(() => { lock (run.Pending) return run.Pending.All(t => t.IsCompleted); }, Budget),
                "B left a pending Task that never completed.");
            WaitForNoticeSends();
            Assert.True(Notices().Count == 0, "a FaultNotice was sent for a render B queued itself: the tag rule charged B's own render to a dispatch.");
        }
        finally { TearDown(run.Pending, run.Previous); }
    });

    [Fact]
    public Task ARenderBQueuedBeforeASegment_IsStillTheWindows() => OffPool.Run(() =>
    {
        // B pokes the target, armed to throw, and then completes the gate. A's continuation runs
        // inline in B's window, and its segment's snapshot already holds the target's flag, so A
        // does not tag it. The target's render is B's: rc 2, and A sends no notice. Without the
        // snapshot, every flag set when the segment closes would be A's.
        var run = DispatchTwo("a-await", "b-poke-throwing-then-complete");
        try
        {
            Assert.True(InlineContinuationProbe.RanInsideB, "anchor: A's continuation did not run inside B's window.");
            Assert.True(RenderTarget.ThrowOn is null, "anchor: B's batch never rendered the target B poked, so nothing threw.");
            Assert.True(run.RcB == 2,
                $"rc was {run.RcB}: a render B queued before A's segment opened was charged to A: the segment's snapshot did not exclude it.");
            Assert.True(WaitUntil(() => { lock (run.Pending) return run.Pending.All(t => t.IsCompleted); }, Budget),
                "A's pending Task never completed.");
            WaitForNoticeSends();
            Assert.True(Notices().Count == 0, "a FaultNotice was sent for a render B queued before A's segment opened.");
        }
        finally { TearDown(run.Pending, run.Previous); }
    });

    [Fact]
    public Task TheSecondRenderOfATaggedComponent_IsTheWindows() => OffPool.Run(() =>
    {
        // A pokes the target inline inside B's window. B's batch renders it, A's render, then
        // re-renders the probe after B's handler, and the probe's new Generation re-renders the
        // target a second time in the same batch. Only the first render is A's.
        var run = DispatchTwo("a-await-then-poke-second", "b-complete");
        try
        {
            Assert.True(InlineContinuationProbe.RanInsideB, "anchor: A's continuation did not run inside B's window.");
            int renders = RenderTarget.Renders - RenderTarget.RendersAtPoke;
            Assert.True(renders == 2, $"anchor: the target rendered {renders} times after A's poke, not twice in B's batch.");
            Assert.True(run.RcB == 2,
                $"rc was {run.RcB}: the tag outlived the render A queued, so B's own re-render of the same component was charged to A.");
            Assert.True(WaitUntil(() => { lock (run.Pending) return run.Pending.All(t => t.IsCompleted); }, Budget),
                "A's pending Task never completed.");
            WaitForNoticeSends();
            Assert.True(!Notices().Any(), "a FaultNotice was sent for B's second render of the target: A's used-up tag still charged it to A.");
        }
        finally { TearDown(run.Pending, run.Previous); }
    });

    [Fact]
    public Task AFinishedDispatchsTaggedReRender_IsLoggedNotTheWindows() => OffPool.Run(() =>
    {
        var log = new List<string>();
        Action<BnLogLevel, string, string>? sink = BnLog.Sink;
        BnLog.Sink = (_, category, message) => { lock (log) log.Add($"{category}: {message}"); };
        try
        {
            var run = DispatchTwo("a-register-flowing-poke", "b-complete");
            try
            {
                Assert.True(InlineContinuationProbe.RanInsideB, "anchor: A's continuation did not run inside B's window.");
                Assert.True(run.RcA == 0, $"anchor: A returned rc {run.RcA}; it finished cleanly, so its scope is Done.");
                lock (run.Pending) Assert.True(run.Pending.Count == 0, "anchor: A was meant to finish in its synchronous part.");
                Assert.True(RenderTarget.ThrowOn is null, "anchor: B's batch never rendered the target A's continuation poked.");
                Assert.True(run.RcB == 0, $"rc was {run.RcB}: a finished dispatch's tagged re-render was charged to B's window.");
                WaitForNoticeSends();
                Assert.True(Notices().Count == 0, "a FaultNotice was sent for a finished dispatch's tagged re-render, which nothing can report.");
                lock (log)
                {
                    List<string> lines = log.Where(l => l.Contains("a-orphan-render", StringComparison.Ordinal)).ToList();
                    Assert.True(lines.Count == 1, $"the finished dispatch's render fault was logged {lines.Count} times, not once.");
                    Assert.True(lines[0].Contains(NativeRenderer.FinishedDispatchFaultLogLabel, StringComparison.Ordinal),
                        $"the fault was logged, but not as a finished dispatch's fault inside another window: {lines[0]}");
                }
            }
            finally { TearDown(run.Pending, run.Previous); }
        }
        finally { BnLog.Sink = sink; }
    });

    [Fact]
    public Task ATaggedComponentDisposedBeforeItRenders_StillLetsAComplete() => OffPool.Run(() =>
    {
        // B queues the probe's render first, then completes the gate, so A's poke queues the
        // target behind it. The probe's render removes the target before its queued render runs.
        //
        // The subject is the release at the window's outermost close. No mutation reds this fact
        // alone under the current design: A is held from its segment's entry, and nothing ties
        // the hold's release to the tag, so whether the tagged component rendered cannot change
        // when A finishes. Removing the release reds this fact together with every fact that
        // holds A.
        var run = DispatchTwo("a-await-then-poke", "b-hide-target-then-complete");
        try
        {
            Assert.True(InlineContinuationProbe.RanInsideB, "anchor: A's continuation did not run inside B's window.");
            Assert.True(InlineContinuationProbe.TargetTaggedAtHide == true,
                "anchor: when the probe's render removed the target, A held no tag on it, so no tag was outstanding to release.");
            Assert.True(RenderTarget.Disposed, "anchor: B's batch did not dispose the target A poked.");
            Assert.True(RenderTarget.Renders == RenderTarget.RendersAtPoke,
                "anchor: the target rendered after A's poke, so its tag was used up before it was disposed.");
            Assert.True(run.RcB == 0, $"rc was {run.RcB}: nothing faulted, yet B's dispatch failed.");
            Task[] pending;
            lock (run.Pending) pending = run.Pending.ToArray();
            Assert.True(pending.Length == 1, $"anchor: expected A's one pending Task, got {pending.Length}.");
            Assert.True(Task.WaitAll(pending.Select(t => t.ContinueWith(_ => { })).ToArray(), Budget),
                "A's pending Task never completed: the window did not release a tag whose component was disposed before it rendered.");
        }
        finally { TearDown(run.Pending, run.Previous); }
    });

    [Fact]
    public Task ADisposalFaultCausedByATaggedRender_IsItsOwnDispatchs() => OffPool.Run(() =>
    {
        // A's tagged render of the target stops rendering the grandchild, whose Dispose throws.
        var run = DispatchTwo("a-await-then-hide-grandchild", "b-complete");
        try
        {
            Assert.True(InlineContinuationProbe.RanInsideB, "anchor: A's continuation did not run inside B's window.");
            Assert.True(DisposeThrower.DisposeRan, "anchor: A's render of the target never disposed the grandchild.");
            Assert.True(run.RcB == 0,
                $"rc was {run.RcB}: the Dispose fault of a component A's tagged render removed was charged to B's window.");
            Assert.True(WaitUntil(() => Notices().Count > 0, Budget),
                "no FaultNotice: the Dispose fault A's tagged render caused never reached A.");
            WaitForNoticeSends();
            var notices = Notices().Select(n => NativeShellBridge.ParseFlatJsonObject(n.Args)).ToList();
            Assert.True(notices.Count == 1, $"{notices.Count} FaultNotices were sent, not one: the Dispose fault A's tagged render caused must reach A once, and nothing else may.");
            Assert.True(notices[0]["handlerId"] == run.HandlerA.ToString(CultureInfo.InvariantCulture),
                $"the FaultNotice went to handler {notices[0]["handlerId"]}, not A's {run.HandlerA}: the Dispose fault A's tagged render caused was not charged to A.");
            Assert.True(notices[0]["message"] == "a-dispose",
                $"the FaultNotice carried '{notices[0]["message"]}', not a-dispose: A's notice does not carry the Dispose fault A's tagged render caused.");
        }
        finally { TearDown(run.Pending, run.Previous); }
    });

    [Fact]
    public Task AHandlerFaultWhileAHoldIsOutstanding_IsStillItsOwnLateFault() => OffPool.Run(() =>
    {
        // A's continuation pokes the target, so the window holds A, and then throws its own
        // fault. That fault is A's under 17.1, and A finishes once the window releases it.
        var run = DispatchTwo("a-await-then-poke-and-throw", "b-complete");
        try
        {
            Assert.True(InlineContinuationProbe.RanInsideB, "anchor: A's continuation did not run inside B's window.");
            Assert.True(run.RcB == 0, $"rc was {run.RcB}: A's own fault, raised while B's window held A, was charged to B.");
            Task[] pending;
            lock (run.Pending) pending = run.Pending.ToArray();
            Assert.True(pending.Length == 1, $"anchor: expected A's one pending Task, got {pending.Length}.");
            Assert.True(Task.WaitAll(pending.Select(t => t.ContinueWith(_ => { })).ToArray(), Budget),
                "A's pending Task never completed: the hold B's window took for A was never released after A's own fault.");
            Assert.True(WaitUntil(() => Notices().Count > 0, Budget),
                "no FaultNotice: A's own fault, raised while a hold was outstanding, did not reach A.");
            WaitForNoticeSends();
            var notices = Notices().Select(n => NativeShellBridge.ParseFlatJsonObject(n.Args)).ToList();
            Assert.True(notices.Count == 1, $"{notices.Count} FaultNotices were sent, not one: A's own fault, raised while a hold was outstanding, must reach A once, and nothing else may.");
            Assert.True(notices[0]["handlerId"] == run.HandlerA.ToString(CultureInfo.InvariantCulture),
                $"the FaultNotice went to handler {notices[0]["handlerId"]}, not A's {run.HandlerA}: A's own fault, raised while a hold was outstanding, was not charged to A.");
            Assert.True(notices[0]["message"] == "a-own",
                $"the FaultNotice carried '{notices[0]["message"]}', not a-own: A's notice does not carry A's own fault.");
        }
        finally { TearDown(run.Pending, run.Previous); }
    });

    [Fact]
    public Task AnUntaggedRenderAfterTheLastTag_IsTheWindows() => OffPool.Run(() =>
    {
        // One batch: the target and the probe, both dirtied by A's continuation, use up A's tags
        // without a fault. Then LaterTarget, which only B poked, renders and throws. The logger
        // must keep reporting after the last tag is used up, or that later render inherits A as
        // its dispatch. BnLog stays at Warn, so only WantsRenderLog keeps the event coming.
        BnLogLevel level = BnLog.Level;
        BnLog.Level = BnLogLevel.Warn;
        try
        {
            var run = DispatchTwo("a-await-then-poke", "b-complete-then-poke-later");
            try
            {
                Assert.True(InlineContinuationProbe.RanInsideB, "anchor: A's continuation did not run inside B's window.");
                Assert.True(LaterTarget.TargetRendersAtThrow == 1,
                    $"anchor: the target had rendered {LaterTarget.TargetRendersAtThrow} times since A's poke when "
                    + "LaterTarget threw, not once, so A's tag was not used up first.");
                Assert.True(LaterTarget.ProbeRendersAtThrow == 1,
                    $"anchor: the probe had rendered {LaterTarget.ProbeRendersAtThrow} times since A's poke when LaterTarget "
                    + "threw, not once, so the probe's tag, A's last, was not used up first.");
                Assert.True(LaterTarget.TagsAtThrow == 0,
                    $"anchor: {LaterTarget.TagsAtThrow} tags were still outstanding when LaterTarget threw, so its render did "
                    + "not come after A's last tag.");
                Assert.True(run.RcB == 2,
                    $"rc was {run.RcB}: a render after A's last tag was charged to A: a stale _renderingFor outlived its render.");
                Assert.True(WaitUntil(() => { lock (run.Pending) return run.Pending.All(t => t.IsCompleted); }, Budget),
                    "A's pending Task never completed.");
                WaitForNoticeSends();
                Assert.True(!Notices().Any(), "a FaultNotice was sent for LaterTarget's render, which only B dirtied: A's last tag reached past its render.");
            }
            finally { TearDown(run.Pending, run.Previous); }
        }
        finally { BnLog.Level = level; }
    });

    [Fact]
    public Task AComponentDisposedInABatchAFaultEnded_IsDroppedFromTheLiveSet() => OffPool.Run(() =>
    {
        // With no window open, a #164 parameter-binding fault aborts out of Blazor's render
        // queue, in strict mode too, so the batch never reaches UpdateDisplayAsync, where disposed
        // components are cleaned up. Since 19.5 a strict render fault no longer drops its batch,
        // it parks and the batch is delivered, so the binding abort is the path that still drops
        // one here. The components the same batch disposed must still be cleaned up as the
        // normal path would: the ComponentBase child leaves the live set, or every later inline
        // segment keeps walking it, and the bare IComponent child, which no live set holds,
        // loses its type and its tree bucket, or both stay for the renderer's lifetime.
        var frames = new List<RenderFrame>();
        var pending = new List<Task>();
        Action<ulong, string, Task>? previous = Exports.PendingDispatchObserver;
        try
        {
            NativeRenderer renderer = StartSession(strict: true, frames);
            PruneHost.Reset();
            renderer.Mount<PruneHost>();
            int before = renderer.LiveComponentCountForTests;
            int dying = Assert.Single(renderer.ComponentIdsOfTypeForTests(typeof(PruneDying)));
            int bare = Assert.Single(renderer.ComponentIdsOfTypeForTests(typeof(PruneBare)));
            Assert.True(renderer.WidgetTree.GetSlotCount(bare, null) > 0, "anchor: the bare child never got a tree bucket.");

            Exception? thrown = Record.Exception(() => renderer.Dispatcher.InvokeAsync(() =>
            {
                PruneHost.Show = false;
                PruneThrower.BindOnce = true;
                PruneHost.Instance!.Refresh();
            }).GetAwaiter().GetResult());
            Assert.True(thrown is not null && BlazorInterop.IsParameterBindingFault(thrown),
                $"anchor: the batch was meant to end in the #164 binding abort, got {thrown?.GetType().Name ?? "no exception"}.");
            Assert.True(PruneDying.Disposed, "anchor: Blazor did not dispose the removed child in the faulted batch.");
            Assert.True(PruneBare.Detached, "anchor: Blazor did not dispose the bare child in the faulted batch.");

            renderer.Dispatcher.InvokeAsync(() => PruneHost.Instance!.Refresh()).GetAwaiter().GetResult();

            Assert.True(renderer.LiveComponentCountForTests == before - 1,
                $"the live set holds {renderer.LiveComponentCountForTests} components, not {before - 1}: the child disposed in the "
                + "faulted batch is still in it, kept alive and walked by every inline segment snapshot.");
            Assert.False(renderer.HasComponentTypeForTests(dying),
                "the ComponentBase child disposed in the faulted batch left the live set but kept its type, a leak on the same path.");
            Assert.False(renderer.HasComponentTypeForTests(bare),
                "the bare IComponent child disposed in the faulted batch kept its type: the prune only walks ComponentBase instances.");
            Assert.True(renderer.WidgetTree.GetSlotCount(bare, null) == 0,
                "the bare IComponent child disposed in the faulted batch kept its tree bucket: the faulted path skipped its cleanup.");
        }
        finally { TearDown(pending, previous); }
    });

    [Fact]
    public Task AComponentDisposedInTheBatchAFaultHit_StillHasItsViewRemoved() => OffPool.Run(() =>
    {
        // Not strict, no window: the thrower's render fault is only logged, and the batch that
        // removed the child still reaches UpdateDisplayAsync. The fault asks for a prune at its
        // start, where the child's state is already gone. The batch itself carries the child's
        // removes, so the prune must leave the child to it, or its view stays on the host.
        var frames = new List<RenderFrame>();
        var pending = new List<Task>();
        Action<ulong, string, Task>? previous = Exports.PendingDispatchObserver;
        try
        {
            NativeRenderer renderer = StartSession(strict: false, frames);
            PruneHost.Reset();
            renderer.Mount<PruneHost>();
            int view;
            lock (frames) view = frames.SelectMany(f => f.Patches.OfType<ReplaceTextPatch>()).Single(p => p.Text == "dying").NodeId;
            int framesBefore;
            lock (frames) framesBefore = frames.Count;

            renderer.Dispatcher.InvokeAsync(() =>
            {
                PruneHost.Show = false;
                PruneThrower.ThrowOnce = true;
                PruneHost.Instance!.Refresh();
            }).GetAwaiter().GetResult();
            Assert.True(PruneDying.Disposed, "anchor: Blazor did not dispose the removed child.");
            Assert.False(PruneThrower.ThrowOnce, "anchor: the thrower's render never ran, so no fault asked for a prune.");

            List<RenderFrame> after;
            lock (frames) after = frames.Skip(framesBefore).ToList();
            Assert.True(after.SelectMany(f => f.Patches.OfType<RemoveNodePatch>()).Any(p => p.NodeId == view),
                "the batch that disposed the child sent no remove for its view: the prune cleaned up a component its own batch "
                + "was still about to remove, and the view stays on the host.");
        }
        finally { TearDown(pending, previous); }
    });

    private sealed class PruneHost : ComponentBase
    {
        public static PruneHost? Instance;
        public static bool Show = true;
        private int _generation;

        public static void Reset()
        {
            Instance = null;
            Show = true;
            PruneThrower.ThrowOnce = false;
            PruneThrower.BindOnce = false;
            PruneDying.Disposed = false;
            PruneBare.Detached = false;
        }

        protected override void OnInitialized() => Instance = this;

        public void Refresh() { _generation++; StateHasChanged(); }

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            if (Show)
            {
                b.OpenComponent<PruneDying>(0);
                b.CloseComponent();
                b.OpenComponent<PruneBare>(1);
                b.CloseComponent();
            }
            b.OpenComponent<PruneThrower>(2);
            b.AddComponentParameter(3, nameof(PruneThrower.Generation), _generation);
            b.CloseComponent();
        }
    }

    private sealed class PruneDying : ComponentBase, IDisposable
    {
        public static volatile bool Disposed;
        public void Dispose() => Disposed = true;
        protected override void BuildRenderTree(RenderTreeBuilder b) => b.AddContent(0, "dying");
    }

    /// <summary>18.2 (#500): a component that is not a ComponentBase, as CascadingValue or a
    /// router is, with one view of its own.</summary>
    private sealed class PruneBare : IComponent, IDisposable
    {
        public static volatile bool Detached;
        private RenderHandle _handle;

        public void Attach(RenderHandle renderHandle) => _handle = renderHandle;

        public Task SetParametersAsync(ParameterView parameters)
        {
            _handle.Render(b =>
            {
                b.OpenElement(0, "div");
                b.AddContent(1, "bare");
                b.CloseElement();
            });
            return Task.CompletedTask;
        }

        public void Dispose() => Detached = true;
    }

    private sealed class PruneThrower : ComponentBase
    {
        public static bool ThrowOnce;
        /// <summary>19.5 (#593): renders, once, a child with a parameter it does not declare, so
        /// its batch ends in the #164 binding abort, which still drops the batch.</summary>
        public static bool BindOnce;
        [Parameter] public int Generation { get; set; }

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            if (ThrowOnce)
            {
                ThrowOnce = false;
                throw new InvalidOperationException("prune-render");
            }
            b.AddContent(0, Generation.ToString(CultureInfo.InvariantCulture));
            if (BindOnce)
            {
                BindOnce = false;
                b.OpenComponent<PruneUndeclaring>(1);
                b.AddComponentParameter(2, "NotAParameter", 1);
                b.CloseComponent();
            }
        }
    }

    private sealed class PruneUndeclaring : ComponentBase
    {
        protected override void BuildRenderTree(RenderTreeBuilder b) { }
    }

    private sealed class NoFlagType { }

    private sealed class IntFlagType
    {
#pragma warning disable CS0169
        private int _hasPendingQueuedRender;
#pragma warning restore CS0169
    }

    private sealed class PendingFlagHost : ComponentBase
    {
        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            b.OpenComponent<PendingFlagProbe>(0);
            b.AddComponentParameter(1, nameof(PendingFlagProbe.IsTrigger), false);
            b.CloseComponent();
            b.OpenComponent<PendingFlagProbe>(2);
            b.AddComponentParameter(3, nameof(PendingFlagProbe.IsTrigger), true);
            b.CloseComponent();
        }
    }

    /// <summary>Target renders text; Trigger, re-rendered alone, dirties Target from inside its own
    /// render, which is inside an open batch, and reads the flag there.</summary>
    private sealed class PendingFlagProbe : ComponentBase
    {
        public static PendingFlagProbe? Target;
        public static PendingFlagProbe? Trigger;
        public static volatile bool FlagInsideBatch;
        private static bool s_armed;

        [Parameter] public bool IsTrigger { get; set; }

        public static void Reset() { Target = null; Trigger = null; FlagInsideBatch = false; s_armed = false; }

        protected override void OnInitialized()
        {
            if (IsTrigger) Trigger = this; else Target = this;
        }

        protected override void OnAfterRender(bool firstRender)
        {
            if (IsTrigger && firstRender) s_armed = true;
        }

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            if (IsTrigger && s_armed)
            {
                s_armed = false;
                BlazorInterop.StateHasChangedViaAccessor(Target!);
                FlagInsideBatch = BlazorInterop.HasPendingQueuedRender(Target!);
            }
            b.AddContent(0, IsTrigger ? "trigger" : "target");
        }
    }

    // ── 18.1 (#564): a dispatch that overruns its budget ──
    //
    // On the Windows runner a FaultNotice dispatch took about 1.05 s instead of 2 ms, and its
    // late notice landed in the next fact. Two causes, one pin each. The render thread logged
    // its render fault through BnLog into a full stderr pipe and blocked there, inside the
    // dispatch. And DispatchProbe threw before it returned the state its caller's teardown
    // needs, so nothing tore the stuck fact down.
    //
    // DOES NOT COVER: a real pipe. GatedWriter stands in for one; squeeze.sh, in the 18.1
    // investigation's appendix A, drives a real 4 KiB pipe, and its runs are in the 18.1
    // record. The queue's drop counting is pinned in BnLogTests.

    [Fact]
    public Task AFaultLoggedWhileStderrIsBlocked_DoesNotHoldTheDispatchPastItsBudget() => OffPool.Run(() =>
    {
        // The #564 dispatch: a child begins a host call, then its sibling faults in the same
        // synchronous part. NativeRenderer.HandleException logs that fault on the render thread
        // while the dispatch waits for it, and Exports logs it again on the dispatch lane.
        Action<BnLogLevel, string, string>? sink = BnLog.Sink;
        TextWriter original = Console.Error;
        var stderr = new GatedWriter();
        (int Rc, List<RenderFrame> Frames, List<Task> Pending, Action<ulong, string, Task>? Previous)? probe = null;
        Exception? overran;
        try
        {
            BnLog.Sink = null;
            Console.SetError(stderr);
            overran = Record.Exception(() => probe = DispatchProbe("child-begin-then-sibling-throw", release: stderr.Open));
        }
        finally
        {
            stderr.Open();
            Console.SetError(original);
            BnLog.Sink = sink;
        }
        try
        {
            Assert.True(overran is null,
                $"the dispatch did not return within its budget while stderr was blocked: {overran?.Message} "
                + "The render fault is logged on the render thread inside the dispatch, so a BnLog sink that "
                + "writes synchronously holds the dispatch for as long as stderr stays full (#564).");
            // anchor: the dispatch really logged its render fault into the blocked stderr. Without
            // it the dispatch returning in time would prove nothing about the sink.
            Assert.True(WaitUntil(() => stderr.Text.Contains("child-after-begin", StringComparison.Ordinal), Budget),
                $"anchor: the render fault never reached stderr once it drained; lines seen: [{string.Join(" | ", stderr.Lines)}].");
        }
        finally
        {
            if (probe is { } p)
                TearDown(p.Pending, p.Previous);
        }
    });

    [Fact]
    public Task ADispatchPastItsBudget_LeavesTheNextFactOnlyItsOwnNotice_AndRestoresItsObserver() => OffPool.Run(() =>
    {
        // One dispatch is forced past ExportBudget: its handler begins a host call, then waits on
        // a gate in its synchronous part, then throws. That fault is a FaultNotice, sent from the
        // pool once the dispatch finally returns, so a fact that did not wait for it hands it to
        // whichever fact runs next.
        Action<ulong, string, Task>? outer = Exports.PendingDispatchObserver;
        ShellCallProbe.Gate.Reset();
        Thread? lateReader = null;
        try
        {
            Exception? overran = Record.Exception(() => DispatchProbe("gated-begin-then-throw", release: ShellCallProbe.Gate.Set));
            // anchor: the gated dispatch really overran its budget. Without it there is nothing to leak.
            Assert.True(overran is not null && overran.Message.Contains("did not return within", StringComparison.Ordinal),
                $"anchor: the gated dispatch did not overrun its budget; got: {overran?.Message ?? "no exception"}.");

            // The late reader. Like a stderr reader that drains only once the next fact has begun,
            // it opens the gate after the next fact's StartSession has cleared the host-call log.
            // When the overrun fact tore itself down, the gate is open already and this stands down
            // at once: the next fact's empty log can be too brief to see.
            lateReader = new Thread(() =>
            {
                WaitUntil(() => ShellCallProbe.Gate.IsSet || FakeShellHost.HostCalls().Count == 0, Budget);
                ShellCallProbe.Gate.Set();
            })
            { IsBackground = true, Name = "fault-notice-late-reader" };
            lateReader.Start();

            // The next fact: a handler that begins a call and throws sends one notice of its own.
            var (_, _, pending, previous) = DispatchProbe("begin-then-throw");
            try
            {
                Assert.True(WaitUntil(() => Notices().Any(n => MessageOf(n.Args) == "after-begin"), Budget),
                    "anchor: the next fact's own FaultNotice never arrived, so it cannot show what else did.");
                // Every notice send recorded so far has landed before the log is read.
                WaitForNoticeSends();
                List<string> messages = Notices().Select(n => MessageOf(n.Args)).ToList();
                Assert.True(messages.All(m => m == "after-begin"),
                    $"the next fact saw a FaultNotice that is not its own: [{string.Join(", ", messages)}]. "
                    + "'after-gate' is the overrun dispatch's fault: its fact did not tear down when "
                    + "DispatchBounded threw, so its late notice landed here (#564).");
            }
            finally { TearDown(pending, previous); }

            Assert.True(ReferenceEquals(outer, Exports.PendingDispatchObserver),
                "PendingDispatchObserver still points at the overrun fact's tap: DispatchProbe threw before "
                + "it returned its teardown state, so nothing restored the observer (#564).");
        }
        finally
        {
            ShellCallProbe.Gate.Set();
            lateReader?.Join(Budget);
            Exports.PendingDispatchObserver = outer;
        }
    });

    [Fact]
    public Task ADispatchPastItsBudget_WhoseNoticeIsSlowToBegin_StillLeavesTheNextFactOnlyItsOwnNotice() => OffPool.Run(() =>
    {
        // The leak's narrow half. The overrun dispatch's FaultNotice is sent from the pool once
        // the dispatch returns, and here the fake shell holds that notice's begin at a gate, as a
        // pool item scheduled late or a shell slow to take the call would. TearDown must wait
        // for the send itself: the gate opens only when a wait on at least one live send
        // begins, or else when the next fact's StartSession resets the fake, which logs the
        // held notice into the next fact.
        Action<ulong, string, Task>? outer = Exports.PendingDispatchObserver;
        using var noticeGate = new ManualResetEventSlim(false);
        ShellCallProbe.Gate.Reset();
        s_waitingForNoticeSends = live => { if (live > 0) noticeGate.Set(); };
        try
        {
            Exception? overran = Record.Exception(() => DispatchProbe("gated-begin-then-throw", release: () =>
            {
                FakeShellHost.FaultNoticeBeginGate = noticeGate;
                ShellCallProbe.Gate.Set();
            }));
            // anchor: the gated dispatch really overran its budget. Without it there is nothing to leak.
            Assert.True(overran is not null && overran.Message.Contains("did not return within", StringComparison.Ordinal),
                $"anchor: the gated dispatch did not overrun its budget; got: {overran?.Message ?? "no exception"}.");

            var (_, _, pending, previous) = DispatchProbe("begin-then-throw");
            try
            {
                Assert.True(WaitUntil(() => Notices().Any(n => MessageOf(n.Args) == "after-begin"), Budget),
                    "anchor: the next fact's own FaultNotice never arrived, so it cannot show what else did.");
                WaitForNoticeSends();
                List<string> messages = Notices().Select(n => MessageOf(n.Args)).ToList();
                Assert.True(messages.All(m => m == "after-begin"),
                    $"the next fact saw a FaultNotice that is not its own: [{string.Join(", ", messages)}]. "
                    + "'after-gate' is the overrun dispatch's fault, whose send was still in flight when its "
                    + "fact's TearDown finished: TearDown did not wait for the send (#564).");
            }
            finally { TearDown(pending, previous); }
        }
        finally
        {
            s_waitingForNoticeSends = null;
            noticeGate.Set();
            ShellCallProbe.Gate.Set();
            Exports.PendingDispatchObserver = outer;
        }
    });

    private static string MessageOf(string? noticeArgs)
        => NativeShellBridge.ParseFlatJsonObject(noticeArgs).GetValueOrDefault("message", "");

    /// <summary>17.1 (#464): two dispatches, A then B, against one InlineContinuationProbe. A null
    /// <paramref name="labelA"/> dispatches B alone, and A's rc and handler id are then 0.</summary>
    private static (int RcA, int RcB, int HandlerA, int HandlerB, List<Task> Pending, Action<ulong, string, Task>? Previous)
        DispatchTwo(string? labelA, string labelB, bool strict = false, Action<NativeRenderer>? arm = null,
            TimeSpan? budgetB = null)
    {
        var frames = new List<RenderFrame>();
        var pending = new List<Task>();
        Action<ulong, string, Task>? previous = Exports.PendingDispatchObserver;
        Exports.PendingDispatchObserver = (_, _, t) => { lock (pending) pending.Add(t); };
        try
        {
            NativeRenderer renderer = StartSession(strict, frames);
            InlineContinuationProbe.Reset();
            InlineContinuationProbe.FlowingScopeIsSet = () => renderer.FlowingScopeIsSetForTests;
            InlineContinuationProbe.Renderer = renderer;
            renderer.Mount<InlineContinuationProbe>();
            arm?.Invoke(renderer);
            int a = labelA is null ? 0 : HandlerFor(frames, "click", labelA);
            int b = HandlerFor(frames, "click", labelB);
            FakeShellHost.AutoCompleteHostCall = true;
            int rcA = labelA is null ? 0 : DispatchBounded(a, """{"name":"click"}""");
            int rcB = DispatchBounded(b, """{"name":"click"}""", budgetB);
            return (rcA, rcB, a, b, pending, previous);
        }
        catch (Exception primary)
        {
            // The caller's finally never sees this state: tear down here (18.1, #564). A
            // TearDown timeout is reported beside the primary failure, never instead of it.
            try { TearDown(pending, previous); }
            catch (TimeoutException leak) { throw new AggregateException(primary, leak); }
            throw;
        }
    }

    /// <summary>17.1 (#464): A's handlers wait on an app-made gate; B's handlers complete it inline.</summary>
    private sealed class InlineContinuationProbe : ComponentBase
    {
        /// <summary>Made WITHOUT RunContinuationsAsynchronously, as the app code in #464 does.</summary>
        public static TaskCompletionSource Gate = new();
        private static volatile bool s_inB;
        /// <summary>The anchor: a continuation of A ran while B's handler was completing the gate.</summary>
        public static volatile bool RanInsideB;
        /// <summary>The no-flow anchor: that continuation saw no execution context.</summary>
        public static volatile bool SawNoFlow;

        /// <summary>Reads the renderer's flowing scope for the no-flow anchor. DispatchTwo sets it.</summary>
        public static Func<bool> FlowingScopeIsSet = () => true;
        /// <summary>18.2 (#500): the renderer the probe is mounted in, for the RunAfterDispatch
        /// buttons. DispatchTwo sets it, and Reset clears it.</summary>
        public static NativeRenderer? Renderer;
        private static ExecutionContext? s_mountContext;

        protected override void OnInitialized() => s_mountContext = ExecutionContext.Capture();

        public static void Reset()
        {
            Gate = new TaskCompletionSource();
            s_inB = false;
            RanInsideB = false;
            SawNoFlow = false;
            Renderer = null;
            ThrowOnRender = null;
            HideTarget = false;
            Renders = 0;
            TargetTaggedAtHide = null;
            RenderTarget.Reset();
            LaterTarget.Reset();
            DisposeThrower.Reset();
        }

        /// <summary>18.2 (#500): how many times this probe has rendered.</summary>
        public static volatile int Renders;
        /// <summary>18.2 (#500): whether A held a render tag on the target when this probe first
        /// rendered with <see cref="HideTarget"/> set, or null before that render.</summary>
        public static bool? TargetTaggedAtHide;
        /// <summary>18.2 (#500): when set, this probe stops rendering its <see cref="RenderTarget"/>.</summary>
        public static bool HideTarget;
        /// <summary>18.2 (#500): bumped on every render and passed to the target, so each
        /// render of this probe re-renders the target too.</summary>
        private int _generation;

        /// <summary>18.2 (#500): when set, this probe's next render throws it, once.</summary>
        public static string? ThrowOnRender;

        [Inject] public IMobileBridge Bridge { get; set; } = default!;

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            Renders++;
            if (HideTarget && TargetTaggedAtHide is null && Renderer is { } renderer)
            {
                int[] target = renderer.ComponentIdsOfTypeForTests(typeof(RenderTarget));
                TargetTaggedAtHide = target.Length == 1 && renderer.HasRenderTagForTests(target[0]);
            }
            if (ThrowOnRender is { } armed)
            {
                ThrowOnRender = null;
                throw new InvalidOperationException(armed);
            }
            Button(b, 0, "a-await-then-throw", async () =>
            {
                await Gate.Task;
                RanInsideB = s_inB;
                throw new InvalidOperationException("a-late");
            });
            Button(b, 10, "a-await-then-begin-and-throw", async () =>
            {
                await Gate.Task;
                RanInsideB = s_inB;
                _ = Bridge.CheckGeolocationPermissionAsync();
                throw new InvalidOperationException("a-late");
            });
            Button(b, 20, "a-register-no-flow", () =>
            {
                // Code that flows no dispatch scope: it runs in the execution context captured at
                // mount, when no dispatch was open, not in whatever context completes the gate.
                ExecutionContext mountContext = s_mountContext!;
                _ = Gate.Task.ContinueWith(_ => ExecutionContext.Run(mountContext.CreateCopy(), _ =>
                {
                    RanInsideB = s_inB;
                    SawNoFlow = !FlowingScopeIsSet();
                    _ = DispatchExceptionAsync(new InvalidOperationException("no-flow"));
                }, null), TaskContinuationOptions.ExecuteSynchronously);
            });
            Button(b, 30, "a-register-flowing", () =>
            {
                _ = Gate.Task.ContinueWith(_ =>
                {
                    RanInsideB = s_inB;
                    _ = DispatchExceptionAsync(new InvalidOperationException("a-orphan"));
                }, TaskContinuationOptions.ExecuteSynchronously);
            });
            Button(b, 60, "a-await-then-queue-throwing", async () =>
            {
                await Gate.Task;
                RanInsideB = s_inB;
                Renderer!.RunAfterDispatch(() => throw new InvalidOperationException("a-queued"));
            });
            Button(b, 70, "a-await-then-poke-throwing", async () =>
            {
                await Gate.Task;
                RanInsideB = s_inB;
                RenderTarget.ThrowOn = "a-render";
                RenderTarget.Instance!.Poke();
            });
            Button(b, 80, "a-await-then-arm-self", async () =>
            {
                await Gate.Task;
                RanInsideB = s_inB;
                // ComponentBase's re-render after this handler completes does the render.
                ThrowOnRender = "a-after-render";
            });
            Button(b, 100, "a-await-then-poke", async () =>
            {
                await Gate.Task;
                RanInsideB = s_inB;
                RenderTarget.Instance!.Poke();
            });
            Button(b, 110, "a-await-then-poke-second", async () =>
            {
                await Gate.Task;
                RanInsideB = s_inB;
                RenderTarget.ThrowOnSecond = "second";
                RenderTarget.Instance!.Poke();
            });
            Button(b, 120, "a-register-flowing-poke", () =>
            {
                // A is Done when this returns, so the poke below is a finished dispatch's.
                _ = Gate.Task.ContinueWith(_ =>
                {
                    RanInsideB = s_inB;
                    RenderTarget.ThrowOn = "a-orphan-render";
                    RenderTarget.Instance!.Poke();
                }, TaskContinuationOptions.ExecuteSynchronously);
            });
            Button(b, 130, "a-await-then-hide-grandchild", async () =>
            {
                await Gate.Task;
                RanInsideB = s_inB;
                RenderTarget.HideGrandchild = true;
                DisposeThrower.ThrowOnDispose = "a-dispose";
                RenderTarget.Instance!.Poke();
            });
            Button(b, 140, "a-await-then-poke-and-throw", async () =>
            {
                await Gate.Task;
                RanInsideB = s_inB;
                RenderTarget.Instance!.Poke();
                throw new InvalidOperationException("a-own");
            });
            Button(b, 150, "b-poke-throwing", () =>
            {
                RenderTarget.ThrowOn = "b-render";
                RenderTarget.Instance!.Poke();
                // A flow hop away from B and back, as app code completing a callback captured in
                // another context makes. It gives an over-reaching segment rule a switch to tag on.
                ExecutionContext.Run(s_mountContext!.CreateCopy(), _ => SawNoFlow = !FlowingScopeIsSet(), null);
            });
            Button(b, 160, "b-hide-target-then-complete", () =>
            {
                // The probe is queued before A's poke, so B's batch removes the target before it
                // reaches the target's queued render.
                HideTarget = true;
                StateHasChanged();
                CompleteGate();
            });
            Button(b, 170, "b-complete-then-poke-later", () =>
            {
                CompleteGate();
                // Queued after the target and this probe, which A's continuation dirtied, so it
                // renders after A's last tag is used up. Only B dirtied it.
                LaterTarget.ThrowOn = "b-later";
                LaterTarget.Instance!.Poke();
            });
            Button(b, 190, "a-await", async () =>
            {
                await Gate.Task;
                RanInsideB = s_inB;
            });
            Button(b, 200, "b-poke-throwing-then-complete", () =>
            {
                // B dirties the target before A's continuation runs, so A's segment snapshots it.
                RenderTarget.ThrowOn = "b-before";
                RenderTarget.Instance!.Poke();
                CompleteGate();
            });
            b.OpenComponent<LaterTarget>(95);
            b.CloseComponent();
            if (!HideTarget)
            {
                b.OpenComponent<RenderTarget>(90);
                b.AddComponentParameter(91, nameof(RenderTarget.Generation), _generation++);
                b.CloseComponent();
            }
            Button(b, 40, "b-complete", () => CompleteGate());
            Button(b, 50, "b-complete-then-throw", () =>
            {
                CompleteGate();
                throw new InvalidOperationException("b-own");
            });
        }

        private static void CompleteGate()
        {
            s_inB = true;
            try { Gate.SetResult(); }
            finally { s_inB = false; }
        }

        private void Button(RenderTreeBuilder b, int seq, string label, Func<Task> onClick)
        {
            b.OpenElement(seq, "button");
            b.AddAttribute(seq + 1, "onclick", EventCallback.Factory.Create<MouseEventArgs>(this, onClick));
            b.AddContent(seq + 2, label);
            b.CloseElement();
        }

        private void Button(RenderTreeBuilder b, int seq, string label, Action onClick)
        {
            b.OpenElement(seq, "button");
            b.AddAttribute(seq + 1, "onclick", EventCallback.Factory.Create<MouseEventArgs>(this, onClick));
            b.AddContent(seq + 2, label);
            b.CloseElement();
        }
    }

    /// <summary>18.2 (#500): a child of <see cref="InlineContinuationProbe"/> that a dispatch's
    /// continuation re-renders through <see cref="Poke"/>. Its render throws
    /// <see cref="ThrowOn"/> once when that is set, and <see cref="ThrowOnSecond"/> on its second
    /// render after a poke. It renders a <see cref="DisposeThrower"/> until
    /// <see cref="HideGrandchild"/> is set.</summary>
    private sealed class RenderTarget : ComponentBase, IDisposable
    {
        public static RenderTarget? Instance;
        public static string? ThrowOn;
        public static string? ThrowOnSecond;
        public static bool HideGrandchild;
        /// <summary>How many times the target has rendered, and that count when it was last poked.</summary>
        public static volatile int Renders;
        public static volatile int RendersAtPoke;
        /// <summary>How many times the probe had rendered when the target was last poked.</summary>
        public static volatile int ProbeRendersAtPoke;
        public static volatile bool Disposed;

        [Parameter] public int Generation { get; set; }

        public static void Reset()
        {
            Instance = null;
            ThrowOn = null;
            ThrowOnSecond = null;
            HideGrandchild = false;
            Renders = 0;
            RendersAtPoke = 0;
            ProbeRendersAtPoke = 0;
            Disposed = false;
        }

        protected override void OnInitialized() => Instance = this;

        public void Poke()
        {
            RendersAtPoke = Renders;
            ProbeRendersAtPoke = InlineContinuationProbe.Renders;
            StateHasChanged();
        }

        public void Dispose() => Disposed = true;

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            Renders++;
            if (ThrowOn is { } armed)
            {
                ThrowOn = null;
                throw new InvalidOperationException(armed);
            }
            if (ThrowOnSecond is { } second && Renders - RendersAtPoke == 2)
            {
                ThrowOnSecond = null;
                throw new InvalidOperationException(second);
            }
            b.AddContent(0, "target");
            if (!HideGrandchild)
            {
                b.OpenComponent<DisposeThrower>(1);
                b.CloseComponent();
            }
        }
    }

    /// <summary>18.2 (#500): a second child of <see cref="InlineContinuationProbe"/>, with no
    /// parameters, so only a <see cref="Poke"/> re-renders it. Its render throws
    /// <see cref="ThrowOn"/> once when that is set, and records how often the target had
    /// rendered since its poke.</summary>
    private sealed class LaterTarget : ComponentBase
    {
        public static LaterTarget? Instance;
        public static string? ThrowOn;
        public static volatile int TargetRendersAtThrow = -1;
        public static volatile int ProbeRendersAtThrow = -1;
        public static volatile int TagsAtThrow = -1;

        public static void Reset()
        {
            Instance = null;
            ThrowOn = null;
            TargetRendersAtThrow = -1;
            ProbeRendersAtThrow = -1;
            TagsAtThrow = -1;
        }

        protected override void OnInitialized() => Instance = this;

        public void Poke() => StateHasChanged();

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            if (ThrowOn is { } armed)
            {
                ThrowOn = null;
                TargetRendersAtThrow = RenderTarget.Renders - RenderTarget.RendersAtPoke;
                ProbeRendersAtThrow = InlineContinuationProbe.Renders - RenderTarget.ProbeRendersAtPoke;
                TagsAtThrow = InlineContinuationProbe.Renderer?.RenderTagCountForTests ?? -1;
                throw new InvalidOperationException(armed);
            }
            b.AddContent(0, "later");
        }
    }

    /// <summary>18.2 (#500): a grandchild of the probe whose Dispose throws
    /// <see cref="ThrowOnDispose"/> when that is set.</summary>
    private sealed class DisposeThrower : ComponentBase, IDisposable
    {
        public static string? ThrowOnDispose;
        public static volatile bool DisposeRan;

        public static void Reset() { ThrowOnDispose = null; DisposeRan = false; }

        public void Dispose()
        {
            DisposeRan = true;
            if (ThrowOnDispose is { } armed)
            {
                ThrowOnDispose = null;
                throw new InvalidOperationException(armed);
            }
        }

        protected override void BuildRenderTree(RenderTreeBuilder b) => b.AddContent(0, "grandchild");
    }

    /// <summary>16.7 (#455): handlers that fault after beginning a shell call, and controls.</summary>
    private sealed class ShellCallProbe : ComponentBase
    {
        /// <summary>Set immediately before a cancellation probe throws: proves the handler body ran.
        /// DispatchProbe resets it.</summary>
        public static volatile bool ReachedThrow;

        /// <summary>The threads thread-begin-then-throw ran its handler and its begin on.
        /// DispatchProbe resets both.</summary>
        public static volatile int HandlerThread, BeginThread;

        /// <summary>Whether the renderer's flowing dispatch scope was set on the begin thread
        /// once its begin returned, and any fault that thread hit. DispatchProbe resets both.</summary>
        public static volatile bool FlowingScopeSeenOnBeginThread;
        public static volatile Exception? BeginThreadFault;

        /// <summary>18.1 (#564): gated-begin-then-throw waits on this in its synchronous part.
        /// Open unless a fact closes it; that fact opens it again in its finally.</summary>
        public static readonly ManualResetEventSlim Gate = new(true);

        [Inject] public IMobileBridge Bridge { get; set; } = default!;

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            Button(b, 0, "host-throw", async () =>
            {
                await Bridge.CheckGeolocationPermissionAsync();
                throw new InvalidOperationException("after-host");
            });
            Button(b, 10, "begin-then-throw", () =>
            {
                _ = Bridge.CheckGeolocationPermissionAsync();
                throw new InvalidOperationException("after-begin");
            });
            Button(b, 20, "completed-throw", async () =>
            {
                await Task.CompletedTask;
                throw new InvalidOperationException("no-shell-call");
            });
            Button(b, 30, "notice-then-throw", () =>
            {
                // A notice .NET sends is not a shell call the handler began: it must not mark.
                NativeShellBridge.SendFaultNotice(0, "probe", new InvalidOperationException("notice"));
                throw new InvalidOperationException("after-notice");
            });
            Button(b, 60, "begin-then-cancel", async () =>
            {
                _ = Bridge.CheckGeolocationPermissionAsync();
                await Task.CompletedTask;
                ReachedThrow = true;
                throw new OperationCanceledException();
            });
            Button(b, 70, "cancel-only", async () =>
            {
                await Task.CompletedTask;
                ReachedThrow = true;
                throw new OperationCanceledException();
            });
            Button(b, 50, "refused-begin", async () =>
            {
                await Bridge.CheckGeolocationPermissionAsync();
            });
            Button(b, 80, "thread-begin-then-throw", () =>
            {
                HandlerThread = Environment.CurrentManagedThreadId;
                // A dedicated thread, started with Start so the ExecutionContext and with it the
                // dispatch's flowing scope reach it, not a pool thread (#564). The thread discards
                // the call's task, so the join waits only for the begin call to return.
                var t = new Thread(() =>
                {
                    try
                    {
                        _ = Bridge.CheckGeolocationPermissionAsync();
                        BeginThread = Environment.CurrentManagedThreadId;
                        FlowingScopeSeenOnBeginThread = HostSession.CurrentRenderer?.FlowingScopeIsSetForTests == true;
                    }
                    catch (Exception ex) { BeginThreadFault = ex; }
                }) { IsBackground = true, Name = "fault-notice-begin" };
                t.Start();
                if (!t.Join(FaultNoticeTests.Budget))
                    BeginThreadFault ??= new TimeoutException(
                        $"the begin thread did not finish within {FaultNoticeTests.Budget.TotalSeconds:0} s");
                throw new InvalidOperationException("after-thread-begin");
            });
            Button(b, 90, "back-state-then-throw", () =>
            {
                NativeShellBridge.SendBackState(true);
                throw new InvalidOperationException("after-back-state");
            });
            Button(b, 100, "back-unhandled-then-throw", () =>
            {
                NativeShellBridge.SendBackUnhandled();
                throw new InvalidOperationException("after-back-unhandled");
            });
            Button(b, 110, "refused-fetch", async () =>
            {
                await Bridge.FetchAsync(new BridgeHttpRequest("https://refused.test/"));
            });
            Button(b, 40, "fetch-throw", async () =>
            {
                await Bridge.FetchAsync(new BridgeHttpRequest("https://inline.test/"));
                throw new InvalidOperationException("after-fetch");
            });
            Button(b, 120, "child-throw-then-sibling-begin", () => { _showChildren = true; });
            Button(b, 130, "next-ok", () => { _okCount++; });
            Button(b, 160, "child-begin-then-sibling-throw", () => { _showBeginFirst = true; });
            Button(b, 180, "gated-begin-then-throw", () =>
            {
                // 18.1 (#564): holds the render thread inside the synchronous part, as a full
                // stderr pipe did, after a begun call, so the fault it then throws is a notice.
                _ = Bridge.CheckGeolocationPermissionAsync();
                Gate.Wait(Budget);
                throw new InvalidOperationException("after-gate");
            });
            if (_okCount > 0)
            {
                b.OpenElement(140, "text");
                b.AddContent(141, "ok:" + _okCount.ToString(CultureInfo.InvariantCulture));
                b.CloseElement();
            }
            if (_showChildren)
            {
                // Siblings, rendered in this order by the handler's own re-render: the first
                // faults, then the second begins a host call. Both run in the synchronous part.
                b.OpenComponent<ThrowOnInitChild>(150);
                b.CloseComponent();
                b.OpenComponent<BeginOnInitChild>(151);
                b.CloseComponent();
            }
            if (_showBeginFirst)
            {
                // The mirror: the first child begins a host call, then its sibling faults.
                b.OpenComponent<BeginOnInitChild>(170);
                b.CloseComponent();
                b.OpenComponent<ThrowAfterSiblingBeganChild>(171);
                b.CloseComponent();
            }
        }

        private bool _showChildren;
        private bool _showBeginFirst;
        private int _okCount;

        /// <summary>Order stamps for child-throw-then-sibling-begin: each child takes the next
        /// value of <see cref="Sequence"/>. DispatchProbe resets all three.</summary>
        public static int Sequence, ChildThrowSeq, SiblingBeginSeq;

        private void Button(RenderTreeBuilder b, int seq, string label, Func<Task> onClick)
        {
            b.OpenElement(seq, "button");
            b.AddAttribute(seq + 1, "onclick", EventCallback.Factory.Create<MouseEventArgs>(this, onClick));
            b.AddContent(seq + 2, label);
            b.CloseElement();
        }

        private void Button(RenderTreeBuilder b, int seq, string label, Action onClick)
        {
            b.OpenElement(seq, "button");
            b.AddAttribute(seq + 1, "onclick", EventCallback.Factory.Create<MouseEventArgs>(this, onClick));
            b.AddContent(seq + 2, label);
            b.CloseElement();
        }
    }

    /// <summary>Faults in its synchronous OnInitialized, before its sibling begins a call.</summary>
    private sealed class ThrowOnInitChild : ComponentBase
    {
        protected override void OnInitialized()
        {
            ShellCallProbe.ChildThrowSeq = Interlocked.Increment(ref ShellCallProbe.Sequence);
            throw new InvalidOperationException("child-before-begin");
        }
    }

    /// <summary>Faults in its synchronous OnInitialized, after its sibling began a call (17.1).</summary>
    private sealed class ThrowAfterSiblingBeganChild : ComponentBase
    {
        protected override void OnInitialized()
        {
            ShellCallProbe.ChildThrowSeq = Interlocked.Increment(ref ShellCallProbe.Sequence);
            throw new InvalidOperationException("child-after-begin");
        }
    }

    /// <summary>Begins a host call in its synchronous OnInitialized, after its sibling faulted.</summary>
    private sealed class BeginOnInitChild : ComponentBase
    {
        [Inject] public IMobileBridge Bridge { get; set; } = default!;

        protected override void OnInitialized()
        {
            ShellCallProbe.SiblingBeginSeq = Interlocked.Increment(ref ShellCallProbe.Sequence);
            _ = Bridge.CheckGeolocationPermissionAsync();
        }
    }

    internal static (int Rc, List<RenderFrame> Frames, List<Task> Pending, Action<ulong, string, Task>? Previous)
        DispatchProbe(string label, bool autoCompleteFetch = false, int hostCallBeginReturnCode = 0,
            int fetchBeginReturnCode = 0, Action? release = null)
    {
        var frames = new List<RenderFrame>();
        var pending = new List<Task>();
        Action<ulong, string, Task>? previous = Exports.PendingDispatchObserver;
        Exports.PendingDispatchObserver = (_, _, t) => { lock (pending) pending.Add(t); };
        try
        {
            NativeRenderer renderer = StartSession(strict: false, frames);
            renderer.Mount<ShellCallProbe>();
            int handlerId = HandlerFor(frames, "click", label);
            ShellCallProbe.ReachedThrow = false;
            ShellCallProbe.HandlerThread = ShellCallProbe.BeginThread = 0;
            ShellCallProbe.FlowingScopeSeenOnBeginThread = false;
            ShellCallProbe.BeginThreadFault = null;
            ShellCallProbe.Sequence = ShellCallProbe.ChildThrowSeq = ShellCallProbe.SiblingBeginSeq = 0;
            FakeShellHost.AutoCompleteHostCall = true;
            FakeShellHost.AutoCompleteFetch = autoCompleteFetch;
            FakeShellHost.HostCallBeginReturnCode = hostCallBeginReturnCode;
            FakeShellHost.FetchBeginReturnCode = fetchBeginReturnCode;
            int rc = DispatchBounded(handlerId, """{"name":"click"}""");
            return (rc, frames, pending, previous);
        }
        catch (Exception primary)
        {
            // 18.1 (#564): the caller's try/finally starts only once this returns, so a throw
            // here, a dispatch past its budget above all, must tear its own fact down.
            // Otherwise the observer, the session and the dispatch's late notice carry over
            // into the next fact. `release` frees what the fact holds, so the dispatch can end.
            // A TearDown timeout is reported beside the primary failure, never instead of it.
            try { TearDown(pending, previous, release); }
            catch (TimeoutException leak) { throw new AggregateException(primary, leak); }
            throw;
        }
    }

    /// <summary>"click" awaits a held geolocation check, then throws; "change" does the
    /// same with a payload; "sync" throws before any await.</summary>
    private sealed class LateFaultNoticeProbe : ComponentBase
    {
        [Inject] public IMobileBridge Bridge { get; set; } = default!;

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            b.OpenElement(0, "button");
            b.AddAttribute(1, "onclick", EventCallback.Factory.Create<MouseEventArgs>(this, async () =>
            {
                await Bridge.CheckGeolocationPermissionAsync();
                throw new InvalidOperationException("late");
            }));
            b.AddContent(2, "late");
            b.CloseElement();

            b.OpenElement(3, "input");
            b.AddAttribute(4, "onchange", EventCallback.Factory.Create<ChangeEventArgs>(this, async (ChangeEventArgs _) =>
            {
                await Bridge.CheckGeolocationPermissionAsync();
                throw new InvalidOperationException("late");
            }));
            b.CloseElement();

            b.OpenElement(5, "button");
            b.AddAttribute(6, "onclick", EventCallback.Factory.Create<MouseEventArgs>(this,
                () => throw new InvalidOperationException("sync")));
            b.AddContent(7, "sync");
            b.CloseElement();
        }
    }
}
