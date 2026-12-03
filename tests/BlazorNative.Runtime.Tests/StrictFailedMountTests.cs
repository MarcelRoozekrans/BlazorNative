using System.Globalization;
using BlazorNative.Core;
using BlazorNative.Renderer;
using BlazorNative.Runtime;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Xunit;

namespace BlazorNative.Runtime.Tests;

// ─────────────────────────────────────────────────────────────────────────────
// Phase 19.5 — #593, the CodeRabbit round: a strict mount whose first render faults removes
// what it delivered.
//
// Under StrictErrors a fault inside the first render's batch parks, the batch's frame reaches
// the host, and the fault then surfaces out of the mount. The caller never gets the root id:
// HostSession.TryMount returns rc 2 without tracking the root. Before the fix the half-rendered
// root's views stayed on the host, the root stayed live, so a refresh of it still sent patches,
// and the next successful mount stacked a second root beside it with no removes.
// NativeRenderer.RemoveFailedRoot now unmounts the failed root before the fault leaves the mount.
// These facts pin that on each mount entry: HostSession.TryMount, a direct renderer.Mount, and
// renderer.MountAsync. They also pin the two edges: a #164 binding abort during a mount, in strict
// and in production mode, whose batch is dropped, so the removal must still retire the root but
// remove nothing the host never received; and a fault the removal raises itself, which must not
// replace the mount's own fault.
//
// The host is modelled from the frames: every CreateNode adds a node under its parent, and
// every RemoveNode removes a node with its subtree, as the shells' WidgetMapper does.
//
// DOES NOT COVER:
//   - a first render that is still running when Mount returns. That is not a fault, and the root
//     is kept, as before;
//   - the NativeAOT build. These facts run under the JIT.
// ─────────────────────────────────────────────────────────────────────────────

[Collection("host-session")]
public sealed class StrictFailedMountTests
{
    /// <summary>Any registered name works; the registry entry is swapped for the fact.</summary>
    private const string MountProbeName = "HelloComponent";

    [Fact]
    public Task AFailedStrictTryMount_RemovesWhatItDelivered() => OffPool.Run(() =>
    {
        var frames = new List<RenderFrame>();
        var pending = new List<Task>();
        Action<ulong, string, Task>? previous = Exports.PendingDispatchObserver;
        Func<NativeRenderer, int> original = HostSession.ReplaceRegistryEntryForTests(MountProbeName, r => r.Mount<FailHost>());
        try
        {
            NativeRenderer renderer = FaultNoticeTests.StartSession(strict: true, frames);
            FailHost.Reset();
            FailChild.ThrowOnRender = true;

            int rc = HostSession.TryMount(MountProbeName);

            Assert.True(rc == 2, $"anchor: the mount whose child threw on its first render returned rc {rc}, not 2.");
            FailHost failed = FailHost.Instance ?? throw new InvalidOperationException("anchor: the root never initialised.");
            Assert.True(Created(frames, 0).Length > 0,
                "anchor: the failed mount delivered no node, so there is nothing for the removal to remove.");
            int[] left = HostTree(frames);
            Assert.True(left.Length == 0,
                $"the failed strict mount left {left.Length} node(s) on the host: [{string.Join(", ", left)}]. Its batch was "
                + "delivered before the fault surfaced, and nothing removed the half-rendered root's views.");

            // The next mount succeeds, and finds nothing of the old root to remove.
            int before;
            lock (frames) before = frames.Count;
            FailChild.ThrowOnRender = false;
            Assert.Equal(0, HostSession.TryMount(MountProbeName));
            int[] removed = Removed(frames, before);
            Assert.True(removed.Length == 0,
                $"the successful mount after the failed one removed {removed.Length} node(s): nothing of the old root should be left.");
            int[] live = HostTree(frames);
            int[] mine = Created(frames, before);
            Assert.True(live.Order().SequenceEqual(mine.Order()),
                $"after the second mount the host holds [{string.Join(", ", live)}], not only the second mount's nodes "
                + $"[{string.Join(", ", mine)}]: the failed root is stacked beside the new one.");

            // The failed root is gone from the renderer: a refresh of it sends nothing.
            lock (frames) before = frames.Count;
            renderer.Dispatcher.InvokeAsync(failed.Refresh).GetAwaiter().GetResult();
            int sent;
            lock (frames) sent = frames.Count - before;
            Assert.True(sent == 0, $"a refresh of the failed root sent {sent} frame(s): the root is still live.");
        }
        finally
        {
            FaultNoticeTests.TearDown(pending, previous);
            HostSession.ReplaceRegistryEntryForTests(MountProbeName, original);
        }
    });

    [Fact]
    public Task AFailedStrictDirectMount_RemovesWhatItDelivered() => OffPool.Run(() =>
    {
        var frames = new List<RenderFrame>();
        var pending = new List<Task>();
        Action<ulong, string, Task>? previous = Exports.PendingDispatchObserver;
        try
        {
            NativeRenderer renderer = FaultNoticeTests.StartSession(strict: true, frames);
            FailHost.Reset();
            FailChild.ThrowOnRender = true;

            Exception? thrown = Record.Exception(() => renderer.Mount<FailHost>());

            Assert.True(thrown is not null && Chain(thrown).Any(e => e.Message == FailChild.Message),
                $"the direct mount did not surface its child's render fault: {thrown}");
            FailHost failed = FailHost.Instance ?? throw new InvalidOperationException("anchor: the root never initialised.");
            Assert.True(Created(frames, 0).Length > 0, "anchor: the failed mount delivered no node.");
            int[] left = HostTree(frames);
            Assert.True(left.Length == 0,
                $"the failed strict direct mount left {left.Length} node(s) on the host: [{string.Join(", ", left)}].");

            int before;
            lock (frames) before = frames.Count;
            renderer.Dispatcher.InvokeAsync(failed.Refresh).GetAwaiter().GetResult();
            int sent;
            lock (frames) sent = frames.Count - before;
            Assert.True(sent == 0, $"a refresh of the failed root sent {sent} frame(s): the root is still live.");
        }
        finally { FaultNoticeTests.TearDown(pending, previous); }
    });

    [Fact]
    public Task AFailedStrictMountAsync_RemovesWhatItDelivered() => OffPool.Run(() =>
    {
        var frames = new List<RenderFrame>();
        var pending = new List<Task>();
        Action<ulong, string, Task>? previous = Exports.PendingDispatchObserver;
        try
        {
            NativeRenderer renderer = FaultNoticeTests.StartSession(strict: true, frames);
            FailHost.Reset();
            FailChild.ThrowOnRender = true;

            Exception? thrown = Record.Exception(() => renderer.MountAsync<FailHost>().GetAwaiter().GetResult());

            Assert.True(thrown is not null && Chain(thrown).Any(e => e.Message == FailChild.Message),
                $"MountAsync did not surface its child's render fault: {thrown}");
            FailHost failed = FailHost.Instance ?? throw new InvalidOperationException("anchor: the root never initialised.");
            Assert.True(Created(frames, 0).Length > 0, "anchor: the failed mount delivered no node.");
            int[] left = HostTree(frames);
            Assert.True(left.Length == 0,
                $"the failed strict MountAsync left {left.Length} node(s) on the host: [{string.Join(", ", left)}].");

            int before;
            lock (frames) before = frames.Count;
            renderer.Dispatcher.InvokeAsync(failed.Refresh).GetAwaiter().GetResult();
            int sent;
            lock (frames) sent = frames.Count - before;
            Assert.True(sent == 0, $"a refresh of the failed root sent {sent} frame(s): the root is still live.");
        }
        finally { FaultNoticeTests.TearDown(pending, previous); }
    });

    [Fact]
    public Task ABindingAbortInAMount_RemovesNothing_AndSendsNoNodePatch() => OffPool.Run(() => BindingAbortInAMount(strict: true));

    [Fact]
    public Task ANonStrictBindingAbortInAMount_RemovesItsRoot() => OffPool.Run(() => BindingAbortInAMount(strict: false));

    /// <summary>The #164 abort drops the mount's batch, in either mode, so the host never received a
    /// node. The removal of the failed root must still remove the root from the renderer, so a
    /// refresh of it sends nothing, and it must not remove or create anything on the host: its
    /// disposal batch reaches the host as exactly one frame that carries only its commit.</summary>
    private static void BindingAbortInAMount(bool strict)
    {
        var frames = new List<RenderFrame>();
        var pending = new List<Task>();
        Action<ulong, string, Task>? previous = Exports.PendingDispatchObserver;
        Func<NativeRenderer, int> original = HostSession.ReplaceRegistryEntryForTests(MountProbeName, r => r.Mount<BindHost>());
        try
        {
            NativeRenderer renderer = FaultNoticeTests.StartSession(strict, frames);
            BindHost.Reset();
            BindHost.Bad = true;

            int rc = HostSession.TryMount(MountProbeName);

            Assert.True(rc == 2, $"the mount with a #164 binding fault returned rc {rc}, not 2.");
            BindHost failed = BindHost.Instance ?? throw new InvalidOperationException("anchor: the root never initialised.");
            RenderFrame[] abortFrames;
            lock (frames) abortFrames = frames.ToArray();

            // The failed root is gone from the renderer: a refresh of it, now able to render
            // cleanly, sends nothing.
            BindHost.Bad = false;
            renderer.Dispatcher.InvokeAsync(failed.Refresh).GetAwaiter().GetResult();
            int sent;
            lock (frames) sent = frames.Count - abortFrames.Length;
            Assert.True(sent == 0,
                $"a refresh of the root whose mount the #164 abort failed sent {sent} frame(s): the root is still live (strict: {strict}).");

            RenderPatch[] stray = abortFrames.SelectMany(f => f.Patches).Where(p => p is not CommitFramePatch).ToArray();
            Assert.True(stray.Length == 0,
                $"the aborted mount sent {stray.Length} node patch(es) to the host: "
                + string.Join(", ", stray.Select(p => p.GetType().Name)) + ". The #164 abort drops its batch, and the "
                + "removal of the failed root must remove nothing the host never received.");
            Assert.True(abortFrames.Length == 1 && abortFrames[0].Patches is [CommitFramePatch],
                $"the aborted mount sent {abortFrames.Length} frame(s); the removal's disposal batch must reach the host as "
                + "exactly one frame that carries only its commit.");

            // A clean mount afterwards holds exactly its own nodes.
            int before;
            lock (frames) before = frames.Count;
            Assert.Equal(0, HostSession.TryMount(MountProbeName));
            int[] live = HostTree(frames);
            int[] mine = Created(frames, before);
            Assert.True(mine.Length > 0 && live.Order().SequenceEqual(mine.Order()),
                $"after the clean mount the host holds [{string.Join(", ", live)}], not only its nodes [{string.Join(", ", mine)}].");
        }
        finally
        {
            FaultNoticeTests.TearDown(pending, previous);
            HostSession.ReplaceRegistryEntryForTests(MountProbeName, original);
        }
    }

    [Fact]
    public Task ACleanupFault_IsLoggedOnce_AndTheMountsFaultSurfaces() => OffPool.Run(() =>
    {
        // The failed root's Dispose throws, so the removal raises a fault of its own. The mount's
        // render fault must still be the one that surfaces, and the dispose fault is logged once.
        var frames = new List<RenderFrame>();
        var pending = new List<Task>();
        Action<ulong, string, Task>? previous = Exports.PendingDispatchObserver;
        var log = new LogCapture();
        try
        {
            NativeRenderer renderer = FaultNoticeTests.StartSession(strict: true, frames);
            FailHost.Reset();
            FailChild.ThrowOnRender = true;

            Exception? thrown;
            using (log.Start())
                thrown = Record.Exception(() => renderer.Mount<DisposeThrowingHost>());

            Assert.True(DisposeThrowingHost.Disposed, "anchor: the removal never disposed the failed root.");
            Assert.True(thrown is not null && Chain(thrown).Any(e => e.Message == FailChild.Message),
                $"the mount did not surface its own render fault: {thrown}");
            Assert.False(Chain(thrown!).Any(e => e.Message == DisposeThrowingHost.Message),
                $"the removal's dispose fault replaced or joined the mount's render fault: {thrown}");
            string[] cleanup = log.Errors.Where(m => m.StartsWith(NativeRenderer.FailedMountCleanupFaultLogLabel, StringComparison.Ordinal)).ToArray();
            Assert.True(cleanup.Length == 1 && cleanup[0].Contains(DisposeThrowingHost.Message, StringComparison.Ordinal),
                $"the removal's dispose fault was logged {cleanup.Length} times under its label; it must be logged once. Lines: {log.Dump()}");
            Assert.True(log.Errors.Count == 1, $"the failed mount logged {log.Errors.Count} Error lines, not one. Lines: {log.Dump()}");
            int[] left = HostTree(frames);
            Assert.True(left.Length == 0,
                $"the failed mount left {left.Length} node(s) on the host although its removal's frame was delivered.");
        }
        finally { log.Dispose(); FaultNoticeTests.TearDown(pending, previous); }
    });

    [Fact]
    public Task APendingSubscriberFault_StillLetsTheRemovalDeliver() => OffPool.Run(() =>
    {
        // The failed mount's own frame goes to an async Frames subscriber that faults on a pool
        // thread. The fault is captured while the removal runs, before the removal's batch is
        // delivered: the failed root's Dispose releases it and waits for the capture. Delivery
        // drains a captured subscriber fault first, and in strict mode that rethrow used to end
        // the removal's batch, so its removes never reached the host while the renderer had
        // already forgotten the root. The removal must still deliver, the subscriber fault must
        // be reported once, at its capture, and the mount's own fault must surface.
        var frames = new List<RenderFrame>();
        var pending = new List<Task>();
        Action<ulong, string, Task>? previous = Exports.PendingDispatchObserver;
        var log = new LogCapture();
        try
        {
            NativeRenderer renderer = FaultNoticeTests.StartSession(strict: true, frames);
            var release = new TaskCompletionSource();
            int calls = 0;
            renderer.Frames += (_, _) => Interlocked.Increment(ref calls) == 1
                ? new ValueTask(FaultWhenReleased())
                : ValueTask.CompletedTask;
            async Task FaultWhenReleased()
            {
                await release.Task.ConfigureAwait(false);
                throw new InvalidOperationException(SubscriberFaultHost.SubscriberMessage);
            }
            SubscriberFaultHost.Reset(release, renderer);
            FailChild.ThrowOnRender = true;

            Exception? thrown;
            using (log.Start())
                thrown = Record.Exception(() => renderer.Mount<SubscriberFaultHost>());

            Assert.True(SubscriberFaultHost.CapturedBeforeDelivery,
                "anchor: the subscriber fault was not captured while the removal ran, before its batch was delivered.");
            Assert.True(thrown is not null && Chain(thrown).Any(e => e.Message == FailChild.Message),
                $"the mount did not surface its own render fault: {thrown}");
            int[] left = HostTree(frames);
            Assert.True(left.Length == 0,
                $"the failed mount left {left.Length} node(s) on the host: [{string.Join(", ", left)}]. The pending subscriber "
                + "fault, drained at the top of the removal's delivery, ended the removal's batch, so its removes never reached the host.");
            int subscriberLines = log.Errors.Count(m => m.Contains(SubscriberFaultHost.SubscriberMessage, StringComparison.Ordinal));
            Assert.True(subscriberLines == 1,
                $"the subscriber fault was logged {subscriberLines} times; it must be logged once, at its capture. Lines: {log.Dump()}");
            Assert.True(renderer.AsyncFramesFaultForTests is null,
                "the subscriber fault is still pending after the removal: it would surface at the next, unrelated batch.");
        }
        finally { log.Dispose(); FaultNoticeTests.TearDown(pending, previous); }
    });

    // ── The host model ──────────────────────────────────────────────────────

    /// <summary>The nodes the host holds after applying every frame in order.</summary>
    private static int[] HostTree(List<RenderFrame> frames)
    {
        var parentOf = new Dictionary<int, int?>();
        lock (frames)
        {
            foreach (RenderPatch patch in frames.SelectMany(f => f.Patches))
            {
                if (patch is CreateNodePatch create)
                {
                    parentOf[create.NodeId] = create.ParentId;
                }
                else if (patch is RemoveNodePatch remove && parentOf.ContainsKey(remove.NodeId))
                {
                    var doomed = new HashSet<int> { remove.NodeId };
                    bool grew = true;
                    while (grew)
                    {
                        grew = false;
                        foreach ((int id, int? parent) in parentOf)
                        {
                            if (parent is { } p && doomed.Contains(p) && doomed.Add(id))
                                grew = true;
                        }
                    }
                    foreach (int id in doomed)
                        parentOf.Remove(id);
                }
            }
        }
        return parentOf.Keys.ToArray();
    }

    private static int[] Created(List<RenderFrame> frames, int from)
    {
        lock (frames)
            return frames.Skip(from).SelectMany(f => f.Patches.OfType<CreateNodePatch>()).Select(p => p.NodeId).ToArray();
    }

    private static int[] Removed(List<RenderFrame> frames, int from)
    {
        lock (frames)
            return frames.Skip(from).SelectMany(f => f.Patches.OfType<RemoveNodePatch>()).Select(p => p.NodeId).ToArray();
    }

    private static IEnumerable<Exception> Chain(Exception e)
    {
        for (Exception? x = e; x is not null; x = x.InnerException)
        {
            yield return x;
            if (x is AggregateException agg)
                foreach (Exception inner in agg.InnerExceptions)
                    foreach (Exception y in Chain(inner))
                        yield return y;
        }
    }

    /// <summary>Captures BnLog's Error lines between <see cref="Start"/> and the end of its
    /// scope, and restores the sink and level on <see cref="Dispose"/>.</summary>
    private sealed class LogCapture : IDisposable
    {
        private readonly Action<BnLogLevel, string, string>? _sink = BnLog.Sink;
        private readonly BnLogLevel _level = BnLog.Level;
        private readonly List<string> _errors = [];
        private bool _capturing;

        public IReadOnlyList<string> Errors { get { lock (_errors) return _errors.ToArray(); } }

        public IDisposable Start()
        {
            BnLog.Level = BnLogLevel.Warn;
            _capturing = true;
            BnLog.Sink = (level, _, message) =>
            {
                if (_capturing && level == BnLogLevel.Error)
                    lock (_errors) _errors.Add(message);
            };
            return new Stop(this);
        }

        public string Dump() => Errors.Count == 0 ? "(none)" : string.Join(" || ", Errors.Select(e => e.Split('\n')[0]));

        public void Dispose()
        {
            _capturing = false;
            BnLog.Sink = _sink;
            BnLog.Level = _level;
        }

        private sealed class Stop(LogCapture owner) : IDisposable
        {
            public void Dispose() => owner._capturing = false;
        }
    }

    // ── Components ──────────────────────────────────────────────────────────

    private sealed class FailHost : ComponentBase
    {
        public static FailHost? Instance;
        private int _generation;

        public static void Reset() { Instance = null; FailChild.ThrowOnRender = false; }

        protected override void OnInitialized() => Instance = this;

        public void Refresh() { _generation++; StateHasChanged(); }

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            b.OpenElement(0, "view");
            b.AddContent(1, "failed-mount-" + _generation.ToString(CultureInfo.InvariantCulture));
            b.CloseElement();
            b.OpenComponent<FailChild>(2);
            b.CloseComponent();
        }
    }

    private sealed class FailChild : ComponentBase
    {
        public const string Message = "failed-mount-child-render";
        public static volatile bool ThrowOnRender;

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            if (ThrowOnRender)
                throw new InvalidOperationException(Message);
            b.OpenElement(0, "view");
            b.CloseElement();
        }
    }

    private sealed class DisposeThrowingHost : ComponentBase, IDisposable
    {
        public const string Message = "failed-mount-root-dispose";
        public static volatile bool Disposed;

        protected override void OnInitialized() => Disposed = false;

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            b.OpenElement(0, "view");
            b.AddContent(1, "dispose-throwing-root");
            b.CloseElement();
            b.OpenComponent<FailChild>(2);
            b.CloseComponent();
        }

        public void Dispose()
        {
            Disposed = true;
            throw new InvalidOperationException(Message);
        }
    }

    private sealed class SubscriberFaultHost : ComponentBase, IDisposable
    {
        public const string SubscriberMessage = "failed-mount-subscriber-fault";
        public static volatile bool CapturedBeforeDelivery;
        private static TaskCompletionSource? s_release;
        private static NativeRenderer? s_renderer;

        public static void Reset(TaskCompletionSource release, NativeRenderer renderer)
        {
            s_release = release;
            s_renderer = renderer;
            CapturedBeforeDelivery = false;
        }

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            b.OpenElement(0, "view");
            b.AddContent(1, "subscriber-fault-root");
            b.CloseElement();
            b.OpenComponent<FailChild>(2);
            b.CloseComponent();
        }

        // Runs inside the removal's batch, before Blazor hands the batch to UpdateDisplayAsync.
        public void Dispose()
        {
            if (s_release is not { } release || s_renderer is not { } renderer)
                return;
            s_release = null;
            release.SetResult();
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (renderer.AsyncFramesFaultForTests is null && DateTime.UtcNow < deadline)
                Thread.Sleep(5);
            CapturedBeforeDelivery = renderer.AsyncFramesFaultForTests is not null;
        }
    }

    private sealed class BindHost : ComponentBase
    {
        public static BindHost? Instance;
        public static bool Bad;
        private int _generation;

        public static void Reset() { Instance = null; Bad = false; }

        protected override void OnInitialized() => Instance = this;

        public void Refresh() { _generation++; StateHasChanged(); }

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            b.OpenElement(0, "view");
            b.AddContent(1, "bind-mount-root-" + _generation.ToString(CultureInfo.InvariantCulture));
            b.CloseElement();
            b.OpenComponent<BindGate>(2);
            b.AddComponentParameter(3, nameof(BindGate.Bad), Bad);
            b.CloseComponent();
        }
    }

    private sealed class BindGate : ComponentBase
    {
        [Parameter] public bool Bad { get; set; }

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            b.OpenElement(0, "view");
            b.CloseElement();
            if (!Bad)
                return;
            b.OpenComponent<Undeclaring>(1);
            b.AddComponentParameter(2, "NotAParameter", 1);
            b.CloseComponent();
        }
    }

    private sealed class Undeclaring : ComponentBase
    {
        protected override void BuildRenderTree(RenderTreeBuilder b) { }
    }
}
