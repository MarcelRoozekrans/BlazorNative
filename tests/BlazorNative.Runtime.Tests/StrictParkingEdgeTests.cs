using System.Globalization;
using System.Runtime.CompilerServices;
using BlazorNative.Components;
using BlazorNative.Core;
using BlazorNative.Renderer;
using BlazorNative.Runtime;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Xunit;

namespace BlazorNative.Runtime.Tests;

// ─────────────────────────────────────────────────────────────────────────────
// Phase 19.5 — #593: the edges of the strict-mode parking window, and the invariants the
// design names for it.
//
// StrictBatchDeliveryTests pins the middle of the mechanism: a render fault inside a batch
// parks, the batch is delivered, and the fault then surfaces. This file pins where it stops
// and what it must never do:
//   - Invariant 1, no lost fault: a parked fault surfaces when a #164 binding abort follows
//     it, when the frame build fails, and when the 17.3 replaced-root drop sends no frame;
//   - Invariant 2, one surfacing and no new log line, on a HostSession mount and on a direct
//     renderer mount;
//   - first fault wins in a batch with two parkable faults;
//   - the window's close: an OnAfterRender fault still rethrows at once;
//   - a non-binding fault from a child's SetParametersAsync parks, so its batch is delivered;
//   - a dispose fault parks, so its batch is delivered: inside a render batch, and in the
//     disposal-only batch of an unmount, which is the window's open edge in StartBatches;
//   - the release out of UpdateDisplayAsync skips the batch's OnAfterRender calls, which the
//     StrictErrors doc names;
//   - an exception Blazor throws itself inside a batch, with nothing parked, surfaces once
//     and the batch's disposed handler ids lose their call sites.
//
// DOES NOT COVER:
//   - an event-handler fault. Through the exports it is captured by the dispatch window, which
//     wins over strict mode before the parking window is read; FaultNoticeTests pins that path;
//   - the NativeAOT build. These facts run under the JIT.
// ─────────────────────────────────────────────────────────────────────────────

[Collection("host-session")]
public sealed class StrictParkingEdgeTests
{
    /// <summary>Any registered name works; the registry entry is swapped for the fact.</summary>
    private const string MountProbeName = "HelloComponent";

    [Fact]
    public Task AParkedFault_ThenABindingAbort_SurfacesTheParkedOne() => OffPool.Run(() =>
    {
        // One batch: the thrower renders first and its fault parks, then the gate inserts a child
        // with a parameter it does not declare, which is a #164 binding abort. The abort must not
        // replace the parked fault, it must keep its own #164 line, and it must still abort its
        // batch at once: no frame is delivered, in strict mode too.
        var frames = new List<RenderFrame>();
        var pending = new List<Task>();
        Action<ulong, string, Task>? previous = Exports.PendingDispatchObserver;
        var log = new LogCapture();
        try
        {
            NativeRenderer renderer = FaultNoticeTests.StartSession(strict: true, frames);
            BindHost.Reset();
            renderer.Mount<BindHost>();
            int seen;
            lock (frames) seen = frames.Count;

            Exception? thrown;
            using (log.Start())
            {
                thrown = Record.Exception(() => renderer.Dispatcher.InvokeAsync(() =>
                {
                    EdgeThrower.ThrowWith = "edge-bind-render";
                    BindHost.Bad = true;
                    BindHost.Instance!.Refresh();
                }).GetAwaiter().GetResult());
            }

            Assert.True(thrown is InvalidOperationException { Message: "edge-bind-render" },
                "the binding abort replaced the parked render fault, or the parked fault was lost: got "
                + $"{thrown?.GetType().Name ?? "no exception"}: {thrown?.Message}");
            Assert.True(thrown!.StackTrace?.Contains(nameof(EdgeThrower.ThrowFromRender), StringComparison.Ordinal) == true,
                $"the surfaced render fault lost its original stack: {thrown.StackTrace}");
            int bindingLines = log.Errors.Count(m => m.Contains("(#164)", StringComparison.Ordinal));
            Assert.True(bindingLines == 1,
                $"the binding abort behind a parked fault logged {bindingLines} #164 lines, not one. Lines: {log.Dump()}");
            Assert.True(!log.Errors.Any(m => m.StartsWith(NativeRenderer.FaultBehindParkedLogLabel, StringComparison.Ordinal)),
                $"the binding fault was logged as a dropped render fault instead of keeping its #164 line. Lines: {log.Dump()}");
            int delivered;
            lock (frames) delivered = frames.Count - seen;
            Assert.True(delivered == 0,
                $"the #164 binding abort did not abort its batch: {delivered} frame(s) were delivered after it. Behind a parked "
                + "fault, HandleException returned for the binding fault instead of throwing the parked one at once, so Blazor "
                + "carried on and delivered a batch the binding fault should have dropped.");
        }
        finally { log.Dispose(); FaultNoticeTests.TearDown(pending, previous); }
    });

    [Fact]
    public Task AParkedFault_SurfacesThroughTheReplacedRootDrop() => OffPool.Run(() =>
    {
        // A second TryMount over a live root replaces it, and UnmountReplacedRoot drops the
        // disposal batch's frame at DeliverBatch's 17.3 return. A child of the replaced page pokes
        // a second root from its Dispose, so that root renders in the disposal batch and throws.
        // The fault parks; the batch sends no frame, and the fault must still surface at the swap's
        // caller, TryMount, as its rc 2.
        var frames = new List<RenderFrame>();
        var pending = new List<Task>();
        Action<ulong, string, Task>? previous = Exports.PendingDispatchObserver;
        Func<NativeRenderer, int> original = HostSession.ReplaceRegistryEntryForTests(MountProbeName, r => r.Mount<ReplacedPage>());
        var log = new LogCapture();
        try
        {
            NativeRenderer renderer = FaultNoticeTests.StartSession(strict: true, frames);
            ReplacedPage.Reset();
            Assert.Equal(0, HostSession.TryMount(MountProbeName));
            renderer.Mount<OtherRoot>();
            Assert.True(OtherRoot.Instance is not null, "anchor: the second root did not mount.");

            ReplacedChild.PokeOnDispose = true;
            int rc;
            using (log.Start())
                rc = HostSession.TryMount(MountProbeName);

            Assert.True(ReplacedChild.Disposed, "anchor: the replacing mount did not dispose the old page's child.");
            Assert.True(OtherRoot.Threw, "anchor: the second root did not render, and throw, inside the disposal batch.");
            Assert.True(rc == 2,
                $"the render fault parked in the replaced root's disposal batch did not surface at TryMount: rc {rc}. "
                + $"The 17.3 drop return lost it. Lines: {log.Dump()}");
            string[] failed = log.Errors.Where(m => m.StartsWith($"mount '{MountProbeName}' failed", StringComparison.Ordinal)).ToArray();
            Assert.True(failed.Length == 1 && failed[0].Contains(OtherRoot.Message, StringComparison.Ordinal),
                $"TryMount's one failure line does not carry the parked render fault. Lines: {log.Dump()}");
        }
        finally
        {
            log.Dispose();
            FaultNoticeTests.TearDown(pending, previous);
            HostSession.ReplaceRegistryEntryForTests(MountProbeName, original);
        }
    });

    [Fact]
    public Task AParkedFault_SurfacesWhenTheFrameBuildFails() => OffPool.Run(() =>
    {
        // One batch: the thrower's fault parks, then a sibling renders non-whitespace markup, which
        // the frame build reports as a strict contract violation inside UpdateDisplayAsync. The
        // parked fault surfaces, and the violation is logged once, as the fault behind it.
        var frames = new List<RenderFrame>();
        var pending = new List<Task>();
        Action<ulong, string, Task>? previous = Exports.PendingDispatchObserver;
        var log = new LogCapture();
        try
        {
            NativeRenderer renderer = FaultNoticeTests.StartSession(strict: true, frames);
            MarkupHost.Reset();
            renderer.Mount<MarkupHost>();

            Exception? thrown;
            using (log.Start())
            {
                thrown = Record.Exception(() => renderer.Dispatcher.InvokeAsync(() =>
                {
                    EdgeThrower.ThrowWith = "edge-frame-render";
                    MarkupHost.Bad = true;
                    MarkupHost.Instance!.Refresh();
                }).GetAwaiter().GetResult());
            }

            Assert.True(thrown is InvalidOperationException { Message: "edge-frame-render" },
                "the frame build's contract violation replaced the parked render fault, or the parked fault was lost: got "
                + $"{thrown?.GetType().Name ?? "no exception"}: {thrown?.Message}");
            string[] violations = log.Errors.Where(m => m.Contains("contract violation", StringComparison.Ordinal)).ToArray();
            Assert.True(violations.Length == 1,
                $"the contract violation behind the parked fault was logged {violations.Length} times, not once. Lines: {log.Dump()}");
            Assert.True(violations[0].StartsWith(NativeRenderer.FaultBehindParkedLogLabel, StringComparison.Ordinal),
                $"the violation's one line is not the fault-behind-parked line: {violations[0]}");
        }
        finally { log.Dispose(); FaultNoticeTests.TearDown(pending, previous); }
    });

    [Fact]
    public Task AnOnAfterRenderFault_StillRethrowsAtOnce() => OffPool.Run(() =>
    {
        // OnAfterRender runs after UpdateDisplayAsync has closed the window, so its fault must not
        // park. Before it throws, the thrower queues a render of the label. Blazor would render that
        // in a batch it starts from the tail of this one; a parked fault would wait for that batch's
        // UpdateDisplayAsync and surface only after its frame. Rethrown at once, it surfaces first.
        var frames = new List<RenderFrame>();
        var pending = new List<Task>();
        Action<ulong, string, Task>? previous = Exports.PendingDispatchObserver;
        var log = new LogCapture();
        try
        {
            NativeRenderer renderer = FaultNoticeTests.StartSession(strict: true, frames);
            AfterHost.Reset();
            renderer.Mount<AfterHost>();
            int seen;
            lock (frames) seen = frames.Count;

            Exception? thrown;
            using (log.Start())
            {
                thrown = Record.Exception(() => renderer.Dispatcher.InvokeAsync(() =>
                {
                    AfterThrower.Armed = true;
                    AfterThrower.Instance!.Poke();
                }).GetAwaiter().GetResult());
            }

            // Blazor hands an OnAfterRender fault to HandleException as its faulted Task's
            // AggregateException, so that is what surfaces, as it did before 19.5.
            Assert.True(Unwrap(thrown) is InvalidOperationException { Message: AfterThrower.Message },
                $"the OnAfterRender fault did not surface from the call that rendered it: got {thrown?.GetType().Name ?? "no exception"}: {thrown?.Message}");
            Assert.True(Unwrap(thrown)!.StackTrace?.Contains(nameof(AfterThrower.ThrowFromAfterRender), StringComparison.Ordinal) == true,
                $"the surfaced fault lost its original stack: {Unwrap(thrown)!.StackTrace}");
            List<RenderFrame> after;
            lock (frames) after = frames.Skip(seen).ToList();
            Assert.True(after.SelectMany(f => f.Patches).OfType<ReplaceTextPatch>().Any(p => p.Text == AfterThrower.Message + "-poked"),
                "anchor: the thrower's own batch was not delivered before its OnAfterRender ran.");
            Assert.True(!after.SelectMany(f => f.Patches).OfType<ReplaceTextPatch>().Any(p => p.Text == AfterLabel.Queued),
                "the OnAfterRender fault was held back: the batch Blazor started after it, for the render it queued, was "
                + "delivered before the fault surfaced. Parking reached past UpdateDisplayAsync.");
            Assert.True(log.Errors.Count == 0,
                $"the strict OnAfterRender rethrow logged {log.Errors.Count} Error lines; the boundary owns the report. Lines: {log.Dump()}");

            // Nothing is left parked: an unrelated refresh renders and delivers cleanly.
            lock (frames) seen = frames.Count;
            Exception? later = Record.Exception(() => renderer.Dispatcher.InvokeAsync(() =>
            {
                Unrelated.Text = "unrelated-2";
                Unrelated.Instance!.Poke();
            }).GetAwaiter().GetResult());
            Assert.True(later is null,
                $"an unrelated refresh after the OnAfterRender fault threw {later?.GetType().Name}: {later?.Message}. "
                + "A fault was still parked and surfaced at the wrong boundary.");
            lock (frames) after = frames.Skip(seen).ToList();
            Assert.True(after.SelectMany(f => f.Patches).OfType<ReplaceTextPatch>().Any(p => p.Text == "unrelated-2"),
                "anchor: the unrelated refresh delivered no frame.");
        }
        finally { log.Dispose(); FaultNoticeTests.TearDown(pending, previous); }
    });

    [Fact]
    public Task ADisposeFaultInABatch_Parks_AndTheBatchIsDelivered() => OffPool.Run(() =>
    {
        // One refresh removes a child whose Dispose throws. Blazor reports the dispose fault from
        // inside the batch, so it parks: the frame carries the child's RemoveNode, and the fault
        // then surfaces.
        var frames = new List<RenderFrame>();
        var pending = new List<Task>();
        Action<ulong, string, Task>? previous = Exports.PendingDispatchObserver;
        var log = new LogCapture();
        try
        {
            NativeRenderer renderer = FaultNoticeTests.StartSession(strict: true, frames);
            DisposeHost.Reset();
            renderer.Mount<DisposeHost>();
            int childView = TextNode(frames, DisposeThrower.Text);
            int seen;
            lock (frames) seen = frames.Count;

            Exception? thrown;
            using (log.Start())
            {
                thrown = Record.Exception(() => renderer.Dispatcher.InvokeAsync(() =>
                {
                    DisposeHost.ShowChild = false;
                    DisposeHost.SiblingText = "dispose-sibling-2";
                    DisposeHost.Instance!.Refresh();
                }).GetAwaiter().GetResult());
            }

            Assert.True(Unwrap(thrown) is InvalidOperationException { Message: DisposeThrower.Message },
                $"the dispose fault did not surface at the refresh's boundary: got {thrown?.GetType().Name ?? "no exception"}: {thrown?.Message}");
            List<RenderFrame> faulted;
            lock (frames) faulted = frames.Skip(seen).ToList();
            Assert.True(faulted.SelectMany(f => f.Patches).OfType<RemoveNodePatch>().Any(p => p.NodeId == childView),
                $"no frame removed the disposed child's view {childView}: the dispose fault dropped its batch. Frames since: {faulted.Count}.");
            Assert.True(faulted.SelectMany(f => f.Patches).OfType<ReplaceTextPatch>().Any(p => p.Text == "dispose-sibling-2"),
                "no frame carried the sibling's new text: the dispose fault dropped its batch.");
            Assert.True(log.Errors.Count == 0,
                $"parking the dispose fault logged {log.Errors.Count} Error lines; parking logs nothing. Lines: {log.Dump()}");
        }
        finally { log.Dispose(); FaultNoticeTests.TearDown(pending, previous); }
    });

    [Fact]
    public Task ADisposeFaultInAnUnmount_Parks_AndTheRemovesAreDelivered() => OffPool.Run(() =>
    {
        // The window's open edge. RemoveRootComponent starts a batch that only disposes: Blazor
        // runs the disposals before any render, so no RenderingComponent event has opened the
        // window yet. StartBatches opens it on entry, so the child's dispose fault parks there too,
        // and the unmount's RemoveNode reaches the host before the fault surfaces from Unmount.
        var frames = new List<RenderFrame>();
        var pending = new List<Task>();
        Action<ulong, string, Task>? previous = Exports.PendingDispatchObserver;
        var log = new LogCapture();
        try
        {
            NativeRenderer renderer = FaultNoticeTests.StartSession(strict: true, frames);
            int root = renderer.Mount<UnmountRoot>();
            int rootView = TextNode(frames, UnmountRoot.Text);
            int seen;
            lock (frames) seen = frames.Count;

            Exception? thrown;
            using (log.Start())
                thrown = Record.Exception(() => renderer.Unmount(root));

            Assert.True(Unwrap(thrown) is InvalidOperationException { Message: DisposeThrower.Message },
                $"the dispose fault did not surface from Unmount: got {thrown?.GetType().Name ?? "no exception"}: {thrown?.Message}");
            List<RenderFrame> faulted;
            lock (frames) faulted = frames.Skip(seen).ToList();
            Assert.True(faulted.SelectMany(f => f.Patches).OfType<RemoveNodePatch>().Any(p => p.NodeId == rootView),
                $"no frame removed the unmounted root's view {rootView}: the dispose fault dropped the unmount's batch, and "
                + $"its views stay on the host. Frames since: {faulted.Count}.");
            Assert.True(log.Errors.Count == 0,
                $"parking the dispose fault logged {log.Errors.Count} Error lines; parking logs nothing. Lines: {log.Dump()}");
        }
        finally { log.Dispose(); FaultNoticeTests.TearDown(pending, previous); }
    });

    [Fact]
    public Task AChildSetParametersFault_Parks_AndTheBatchIsDelivered() => OffPool.Run(() =>
    {
        // One refresh removes a child with a view, hands a child new parameters that its own
        // SetParametersAsync rejects by throwing, and changes a sibling's text. The child's fault
        // is not a #164 binding fault: Blazor reports it through HandleExceptionViaErrorBoundary,
        // so it parks, and the frame with the remove and the sibling's text reaches the host
        // before the fault surfaces.
        var frames = new List<RenderFrame>();
        var pending = new List<Task>();
        Action<ulong, string, Task>? previous = Exports.PendingDispatchObserver;
        var log = new LogCapture();
        try
        {
            NativeRenderer renderer = FaultNoticeTests.StartSession(strict: true, frames);
            SetParamsHost.Reset();
            renderer.Mount<SetParamsHost>();
            int childView = TextNode(frames, SetParamsHost.RemovedText);
            int seen;
            lock (frames) seen = frames.Count;

            Exception? thrown;
            using (log.Start())
            {
                thrown = Record.Exception(() => renderer.Dispatcher.InvokeAsync(() =>
                {
                    SetParamsThrower.Armed = true;
                    SetParamsHost.ShowRemoved = false;
                    SetParamsHost.SiblingText = "setparams-sibling-2";
                    SetParamsHost.Instance!.Refresh();
                }).GetAwaiter().GetResult());
            }

            Exception? fault = Unwrap(thrown);
            Assert.True(fault is InvalidOperationException { Message: SetParamsThrower.Message },
                $"the child's SetParametersAsync fault did not surface at the refresh's boundary: got {thrown?.GetType().Name ?? "no exception"}: {thrown?.Message}");
            Assert.False(BlazorInterop.IsParameterBindingFault(fault),
                "anchor: the child's fault was classified as a #164 binding fault, so this fact does not reach the parking path.");
            List<RenderFrame> faulted;
            lock (frames) faulted = frames.Skip(seen).ToList();
            Assert.True(faulted.SelectMany(f => f.Patches).OfType<RemoveNodePatch>().Any(p => p.NodeId == childView),
                $"no frame removed the removed child's view {childView}: the SetParametersAsync fault dropped its batch. Frames since: {faulted.Count}.");
            Assert.True(faulted.SelectMany(f => f.Patches).OfType<ReplaceTextPatch>().Any(p => p.Text == "setparams-sibling-2"),
                "no frame carried the sibling's new text: the SetParametersAsync fault dropped its batch.");
            Assert.True(log.Errors.Count == 0,
                $"parking the SetParametersAsync fault logged {log.Errors.Count} Error lines; parking logs nothing. Lines: {log.Dump()}");
        }
        finally { log.Dispose(); FaultNoticeTests.TearDown(pending, previous); }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task AStrictFault_LogsAsBeforeParking(bool throughHostSession) => OffPool.Run(() =>
    {
        // Invariant 2: parking adds no log line. The fault that surfaces is logged where it was
        // before 19.5: once by HostSession's mount boundary, and not at all on a direct mount,
        // whose caller receives the exception.
        var frames = new List<RenderFrame>();
        var pending = new List<Task>();
        Action<ulong, string, Task>? previous = Exports.PendingDispatchObserver;
        Func<NativeRenderer, int> original = HostSession.ReplaceRegistryEntryForTests(MountProbeName, r => r.Mount<MountFaultPage>());
        var log = new LogCapture();
        try
        {
            NativeRenderer renderer = FaultNoticeTests.StartSession(strict: true, frames);
            MountFaultPage.Rendered = false;
            using (log.Start())
            {
                if (throughHostSession)
                {
                    int rc = HostSession.TryMount(MountProbeName);
                    Assert.True(rc == 2, $"anchor: the faulting mount returned rc {rc}, not 2.");
                }
                else
                {
                    Exception? thrown = Record.Exception(() => renderer.Mount<MountFaultPage>());
                    Assert.True(thrown is not null && Chain(thrown).Any(e => e.Message == MountFaultPage.Message),
                        $"anchor: the direct mount did not surface the render fault: {thrown}");
                }
            }
            Assert.True(MountFaultPage.Rendered, "anchor: the page's first render did not run.");

            string[] lines = log.Errors.Where(m => m.Contains(MountFaultPage.Message, StringComparison.Ordinal)).ToArray();
            if (throughHostSession)
            {
                Assert.True(lines.Length == 1 && lines[0].StartsWith($"mount '{MountProbeName}' failed", StringComparison.Ordinal),
                    $"a strict mount fault through HostSession logged {lines.Length} Error lines; it must log exactly one, "
                    + $"'mount '{MountProbeName}' failed'. Lines: {log.Dump()}");
            }
            else
            {
                Assert.True(lines.Length == 0,
                    $"a strict fault on a direct mount logged {lines.Length} Error lines; its caller gets the exception and "
                    + $"nothing logs it. Lines: {log.Dump()}");
            }
        }
        finally
        {
            log.Dispose();
            FaultNoticeTests.TearDown(pending, previous);
            HostSession.ReplaceRegistryEntryForTests(MountProbeName, original);
        }
    });

    [Fact]
    public Task ATwoFaultBatch_SurfacesTheFirst_AndLogsTheSecondOnce() => OffPool.Run(() =>
    {
        // Two components throw while rendering in one batch. The first fault parks and surfaces;
        // the second is logged once, under the fault-behind-parked label, and dropped.
        var frames = new List<RenderFrame>();
        var pending = new List<Task>();
        Action<ulong, string, Task>? previous = Exports.PendingDispatchObserver;
        var log = new LogCapture();
        try
        {
            NativeRenderer renderer = FaultNoticeTests.StartSession(strict: true, frames);
            TwoHost.Reset();
            renderer.Mount<TwoHost>();
            int seen;
            lock (frames) seen = frames.Count;

            Exception? thrown;
            using (log.Start())
            {
                thrown = Record.Exception(() => renderer.Dispatcher.InvokeAsync(() =>
                {
                    EdgeThrower.ThrowWith = "edge-first";
                    SecondThrower.ThrowWith = "edge-second";
                    TwoHost.SiblingText = "two-sibling-2";
                    TwoHost.Instance!.Refresh();
                }).GetAwaiter().GetResult());
            }

            Assert.True(thrown is InvalidOperationException { Message: "edge-first" },
                $"the batch's first fault did not surface: got {thrown?.GetType().Name ?? "no exception"}: {thrown?.Message}");
            string[] second = log.Errors.Where(m => m.Contains("edge-second", StringComparison.Ordinal)).ToArray();
            Assert.True(second.Length == 1 && second[0].StartsWith(NativeRenderer.FaultBehindParkedLogLabel, StringComparison.Ordinal),
                $"the second fault was logged {second.Length} times, not once under the fault-behind-parked label. Lines: {log.Dump()}");
            Assert.True(!log.Errors.Any(m => m.Contains("edge-first", StringComparison.Ordinal)),
                $"the surfacing fault was logged too; parking adds no line. Lines: {log.Dump()}");
            List<RenderFrame> faulted;
            lock (frames) faulted = frames.Skip(seen).ToList();
            Assert.True(faulted.SelectMany(f => f.Patches).OfType<ReplaceTextPatch>().Any(p => p.Text == "two-sibling-2"),
                "the two-fault batch was not delivered: the sibling's new text never reached the host.");
        }
        finally { log.Dispose(); FaultNoticeTests.TearDown(pending, previous); }
    });

    [Fact]
    public Task AReleasedFault_SkipsOnAfterRenderForItsFrame() => OffPool.Run(() =>
    {
        // The parked fault is thrown out of UpdateDisplayAsync, so it leaves Blazor's
        // ProcessRenderQueue before InvokeRenderCompletedCalls: a component the batch re-rendered
        // and delivered gets no OnAfterRender for that frame. The StrictErrors doc names this. If
        // the release moves past OnAfterRender, this fact reds and the doc must change with it.
        var frames = new List<RenderFrame>();
        var pending = new List<Task>();
        Action<ulong, string, Task>? previous = Exports.PendingDispatchObserver;
        try
        {
            NativeRenderer renderer = FaultNoticeTests.StartSession(strict: true, frames);
            AfterProbeHost.Reset();
            renderer.Mount<AfterProbeHost>();
            int mountedCalls = AfterProbe.AfterRenderCalls;
            Assert.True(mountedCalls == 1, $"anchor: the mount ran the probe's OnAfterRender {mountedCalls} times, not once.");
            int seen;
            lock (frames) seen = frames.Count;

            Exception? thrown = Record.Exception(() => renderer.Dispatcher.InvokeAsync(() =>
            {
                EdgeThrower.ThrowWith = "edge-after-skip";
                AfterProbeHost.Instance!.Refresh();
            }).GetAwaiter().GetResult());

            Assert.True(thrown is InvalidOperationException { Message: "edge-after-skip" },
                $"anchor: the parked fault did not surface: got {thrown?.GetType().Name ?? "no exception"}.");
            List<RenderFrame> faulted;
            lock (frames) faulted = frames.Skip(seen).ToList();
            Assert.True(faulted.SelectMany(f => f.Patches).OfType<ReplaceTextPatch>().Any(p => p.Text == "probe-1"),
                "anchor: the faulted batch did not deliver the probe's re-render.");
            Assert.True(AfterProbe.AfterRenderCalls == mountedCalls,
                $"the probe's OnAfterRender ran for the faulted batch's frame ({AfterProbe.AfterRenderCalls - mountedCalls} call(s)). "
                + "The parked fault was released after InvokeRenderCompletedCalls, not out of UpdateDisplayAsync; "
                + "update the StrictErrors doc, which says these components get no OnAfterRender for that frame.");

            // Control: a clean refresh runs it again, so the probe can observe the call.
            renderer.Dispatcher.InvokeAsync(() => AfterProbeHost.Instance!.Refresh()).GetAwaiter().GetResult();
            Assert.True(AfterProbe.AfterRenderCalls == mountedCalls + 1,
                $"control: a clean refresh ran the probe's OnAfterRender {AfterProbe.AfterRenderCalls - mountedCalls} times, not once.");
        }
        finally { FaultNoticeTests.TearDown(pending, previous); }
    });

    [Fact]
    public Task ABlazorAbortWithNothingParked_SurfacesOnce_AndForgetsItsDisposedHandlers() => OffPool.Run(() =>
    {
        // Blazor throws AssertTreeIsValid itself when a component leaves an element open. The throw
        // leaves the render loop through ProcessRenderQueue's catch, which hands it to
        // HandleException inside the window, so it parks with nothing ahead of it; Blazor then
        // abandons the batch, and StartBatches surfaces it. In the same batch the churning button
        // rendered first, so its previous handler id is among the batch's disposed ids, and that
        // call site must be gone, while the stable button's stays.
        var frames = new List<RenderFrame>();
        var pending = new List<Task>();
        Action<ulong, string, Task>? previous = Exports.PendingDispatchObserver;
        var log = new LogCapture();
        try
        {
            NativeRenderer renderer = FaultNoticeTests.StartSession(strict: true, frames);
            ChurnHost.Reset();
            renderer.Mount<ChurnHost>();
            int seen;
            lock (frames) seen = frames.Count;
            renderer.Dispatcher.InvokeAsync(() => ChurnHost.Instance!.Refresh()).GetAwaiter().GetResult();
            int[] reattached = ClickHandlerIds(frames, from: seen);
            Assert.True(reattached.Length == 1,
                $"anchor: the clean re-render attached {reattached.Length} click handlers, not the churning button's one.");
            int churned = reattached[0];
            int[] all = ClickHandlerIds(frames, from: 0);
            int stable = all.Single(id => id != churned && renderer.HasHandlerCallSiteForTests(id));
            Assert.True(renderer.HasHandlerCallSiteForTests(churned), "anchor: the churning button's handler has no call site.");

            Exception? thrown;
            using (log.Start())
            {
                thrown = Record.Exception(() => renderer.Dispatcher.InvokeAsync(() =>
                {
                    ChurnHost.Unclosed = true;
                    ChurnHost.Instance!.Refresh();
                }).GetAwaiter().GetResult());
            }

            Assert.True(thrown is not null,
                "the exception Blazor threw inside the batch never surfaced: it parked, and the batch Blazor abandoned did not release it.");
            Assert.True(thrown is InvalidOperationException && thrown.Message.Contains("Render output is invalid", StringComparison.Ordinal),
                $"anchor: the batch was meant to end in Blazor's AssertTreeIsValid, got {thrown.GetType().Name}: {thrown.Message}");
            Assert.True(log.Errors.Count == 0,
                $"the abort was logged {log.Errors.Count} times on its way out; it surfaces once, as the exception. Lines: {log.Dump()}");
            Assert.False(renderer.HasHandlerCallSiteForTests(churned),
                "the handler id the abandoned batch disposed kept its call site: the abort's batch was not pruned.");
            Assert.True(renderer.HasHandlerCallSiteForTests(stable),
                "control: the stable button's handler, which the batch did not dispose, lost its call site.");

            // Surfaced once: the next clean refresh throws nothing.
            Exception? later = Record.Exception(() => renderer.Dispatcher.InvokeAsync(() =>
            {
                ChurnHost.Unclosed = false;
                ChurnHost.Instance!.Refresh();
            }).GetAwaiter().GetResult());
            Assert.True(later is null, $"the abort surfaced a second time, at the next refresh: {later?.GetType().Name}: {later?.Message}");
        }
        finally { log.Dispose(); FaultNoticeTests.TearDown(pending, previous); }
    });

    // ── Helpers ─────────────────────────────────────────────────────────────

    private static int TextNode(List<RenderFrame> frames, string text)
    {
        lock (frames)
            return frames.SelectMany(f => f.Patches.OfType<ReplaceTextPatch>()).Single(p => p.Text == text).NodeId;
    }

    private static int[] ClickHandlerIds(List<RenderFrame> frames, int from)
    {
        lock (frames)
        {
            return frames.Skip(from)
                .SelectMany(f => f.Patches.OfType<AttachEventPatch>())
                .Where(p => p.EventName == "click")
                .Select(p => p.HandlerId)
                .ToArray();
        }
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

    private static Exception? Unwrap(Exception? e)
        => e is AggregateException { InnerExceptions.Count: 1 } agg ? Unwrap(agg.InnerExceptions[0]) : e;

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

    /// <summary>Throws from its render when <see cref="ThrowWith"/> is set, once, with that
    /// message. Takes a generation, so its parent's refresh re-renders it.</summary>
    private sealed class EdgeThrower : ComponentBase
    {
        public static string? ThrowWith;
        [Parameter] public int Generation { get; set; }

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            if (ThrowWith is { } message)
            {
                ThrowWith = null;
                ThrowFromRender(message);
            }
            b.AddContent(0, "thrower-" + Generation.ToString(CultureInfo.InvariantCulture));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void ThrowFromRender(string message) => throw new InvalidOperationException(message);
    }

    private sealed class SecondThrower : ComponentBase
    {
        public static string? ThrowWith;
        [Parameter] public int Generation { get; set; }

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            if (ThrowWith is { } message)
            {
                ThrowWith = null;
                throw new InvalidOperationException(message);
            }
            b.AddContent(0, "second-" + Generation.ToString(CultureInfo.InvariantCulture));
        }
    }

    private sealed class TextChild : ComponentBase
    {
        [Parameter] public string Text { get; set; } = "";
        protected override void BuildRenderTree(RenderTreeBuilder b) => b.AddContent(0, Text);
    }

    private sealed class BindHost : ComponentBase
    {
        public static BindHost? Instance;
        public static bool Bad;
        private int _generation;

        public static void Reset() { Instance = null; Bad = false; EdgeThrower.ThrowWith = null; }

        protected override void OnInitialized() => Instance = this;

        public void Refresh() { _generation++; StateHasChanged(); }

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            // The thrower comes first, so its fault parks before the gate's abort.
            b.OpenComponent<EdgeThrower>(0);
            b.AddComponentParameter(1, nameof(EdgeThrower.Generation), _generation);
            b.CloseComponent();
            b.OpenComponent<BindingGate>(2);
            b.AddComponentParameter(3, nameof(BindingGate.Bad), Bad);
            b.CloseComponent();
        }
    }

    private sealed class BindingGate : ComponentBase
    {
        [Parameter] public bool Bad { get; set; }

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            if (!Bad)
                return;
            b.OpenComponent<Undeclaring>(0);
            b.AddComponentParameter(1, "NotAParameter", 1);
            b.CloseComponent();
        }
    }

    private sealed class Undeclaring : ComponentBase
    {
        protected override void BuildRenderTree(RenderTreeBuilder b) { }
    }

    private sealed class ReplacedPage : ComponentBase
    {
        public static void Reset()
        {
            ReplacedChild.PokeOnDispose = false;
            ReplacedChild.Disposed = false;
            OtherRoot.Instance = null;
            OtherRoot.ThrowNext = false;
            OtherRoot.Threw = false;
        }

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            b.OpenComponent<ReplacedChild>(0);
            b.CloseComponent();
        }
    }

    /// <summary>When armed, its Dispose arms the second root and asks it to render. That render is
    /// queued into the disposal batch the replacing mount started.</summary>
    private sealed class ReplacedChild : ComponentBase, IDisposable
    {
        public static bool PokeOnDispose;
        public static volatile bool Disposed;

        public void Dispose()
        {
            Disposed = true;
            if (!PokeOnDispose)
                return;
            PokeOnDispose = false;
            OtherRoot.ThrowNext = true;
            OtherRoot.Instance!.Poke();
        }

        protected override void BuildRenderTree(RenderTreeBuilder b) => b.AddContent(0, "replaced-child");
    }

    private sealed class OtherRoot : ComponentBase
    {
        public const string Message = "edge-replaced-render";
        public static OtherRoot? Instance;
        public static bool ThrowNext;
        public static volatile bool Threw;

        protected override void OnInitialized() => Instance = this;

        public void Poke() => StateHasChanged();

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            if (ThrowNext)
            {
                ThrowNext = false;
                Threw = true;
                throw new InvalidOperationException(Message);
            }
            b.AddContent(0, "other-root");
        }
    }

    private sealed class MarkupHost : ComponentBase
    {
        public static MarkupHost? Instance;
        public static bool Bad;
        private int _generation;

        public static void Reset() { Instance = null; Bad = false; EdgeThrower.ThrowWith = null; }

        protected override void OnInitialized() => Instance = this;

        public void Refresh() { _generation++; StateHasChanged(); }

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            b.OpenComponent<EdgeThrower>(0);
            b.AddComponentParameter(1, nameof(EdgeThrower.Generation), _generation);
            b.CloseComponent();
            b.OpenComponent<MarkupChild>(2);
            b.AddComponentParameter(3, nameof(MarkupChild.Bad), Bad);
            b.CloseComponent();
        }
    }

    /// <summary>Renders non-whitespace markup when <see cref="Bad"/>, which a native widget tree
    /// cannot show: the frame build reports it as a contract violation, and strict mode throws.</summary>
    private sealed class MarkupChild : ComponentBase
    {
        [Parameter] public bool Bad { get; set; }

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            if (Bad)
                b.AddMarkupContent(0, "<b>edge-markup</b>");
        }
    }

    private sealed class AfterHost : ComponentBase
    {
        public static void Reset()
        {
            AfterThrower.Instance = null;
            AfterThrower.Armed = false;
            AfterLabel.Instance = null;
            AfterLabel.Text = "after-label";
            Unrelated.Instance = null;
            Unrelated.Text = "unrelated-1";
        }

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            b.OpenComponent<AfterThrower>(0);
            b.CloseComponent();
            b.OpenComponent<AfterLabel>(1);
            b.CloseComponent();
            b.OpenComponent<Unrelated>(2);
            b.CloseComponent();
        }
    }

    /// <summary>Armed, it renders a new text, and its OnAfterRender queues the label's render and
    /// then throws synchronously.</summary>
    private sealed class AfterThrower : ComponentBase
    {
        public const string Message = "edge-after";
        public static AfterThrower? Instance;
        public static bool Armed;

        protected override void OnInitialized() => Instance = this;

        public void Poke() => StateHasChanged();

        protected override void BuildRenderTree(RenderTreeBuilder b) => b.AddContent(0, Armed ? Message + "-poked" : Message);

        protected override void OnAfterRender(bool firstRender)
        {
            if (!Armed)
                return;
            Armed = false;
            AfterLabel.Text = AfterLabel.Queued;
            AfterLabel.Instance!.Poke();
            ThrowFromAfterRender();
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void ThrowFromAfterRender() => throw new InvalidOperationException(Message);
    }

    private sealed class AfterLabel : ComponentBase
    {
        public const string Queued = "after-label-queued";
        public static AfterLabel? Instance;
        public static string Text = "after-label";

        protected override void OnInitialized() => Instance = this;

        public void Poke() => StateHasChanged();

        protected override void BuildRenderTree(RenderTreeBuilder b) => b.AddContent(0, Text);
    }

    private sealed class Unrelated : ComponentBase
    {
        public static Unrelated? Instance;
        public static string Text = "unrelated-1";

        protected override void OnInitialized() => Instance = this;

        public void Poke() => StateHasChanged();

        protected override void BuildRenderTree(RenderTreeBuilder b) => b.AddContent(0, Text);
    }

    private sealed class DisposeHost : ComponentBase
    {
        public static DisposeHost? Instance;
        public static bool ShowChild = true;
        public static string SiblingText = "dispose-sibling-1";

        public static void Reset()
        {
            Instance = null;
            ShowChild = true;
            SiblingText = "dispose-sibling-1";
        }

        protected override void OnInitialized() => Instance = this;

        public void Refresh() => StateHasChanged();

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            if (ShowChild)
            {
                b.OpenComponent<DisposeThrower>(0);
                b.CloseComponent();
            }
            b.OpenComponent<TextChild>(1);
            b.AddComponentParameter(2, nameof(TextChild.Text), SiblingText);
            b.CloseComponent();
        }
    }

    private sealed class DisposeThrower : ComponentBase, IDisposable
    {
        public const string Text = "dispose-thrower";
        public const string Message = "edge-dispose";

        public void Dispose() => throw new InvalidOperationException(Message);

        protected override void BuildRenderTree(RenderTreeBuilder b) => b.AddContent(0, Text);
    }

    private sealed class SetParamsHost : ComponentBase
    {
        public const string RemovedText = "setparams-removed";
        public static SetParamsHost? Instance;
        public static bool ShowRemoved = true;
        public static string SiblingText = "setparams-sibling-1";
        private int _generation;

        public static void Reset()
        {
            Instance = null;
            ShowRemoved = true;
            SiblingText = "setparams-sibling-1";
            SetParamsThrower.Armed = false;
        }

        protected override void OnInitialized() => Instance = this;

        public void Refresh() { _generation++; StateHasChanged(); }

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            if (ShowRemoved)
            {
                b.OpenComponent<TextChild>(0);
                b.AddComponentParameter(1, nameof(TextChild.Text), RemovedText);
                b.CloseComponent();
            }
            b.OpenComponent<SetParamsThrower>(2);
            b.AddComponentParameter(3, nameof(SetParamsThrower.Generation), _generation);
            b.CloseComponent();
            b.OpenComponent<TextChild>(4);
            b.AddComponentParameter(5, nameof(TextChild.Text), SiblingText);
            b.CloseComponent();
        }
    }

    /// <summary>Armed, its SetParametersAsync throws synchronously, once, before it binds
    /// anything, so the fault is the component's own and not a #164 binding fault.</summary>
    private sealed class SetParamsThrower : ComponentBase
    {
        public const string Message = "edge-setparams";
        public static bool Armed;
        [Parameter] public int Generation { get; set; }

        public override Task SetParametersAsync(ParameterView parameters)
        {
            if (Armed)
            {
                Armed = false;
                ThrowFromSetParameters();
            }
            return base.SetParametersAsync(parameters);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void ThrowFromSetParameters() => throw new InvalidOperationException(Message);

        protected override void BuildRenderTree(RenderTreeBuilder b)
            => b.AddContent(0, "setparams-" + Generation.ToString(CultureInfo.InvariantCulture));
    }

    private sealed class UnmountRoot : ComponentBase
    {
        public const string Text = "unmount-root";

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            b.AddContent(0, Text);
            b.OpenComponent<DisposeThrower>(1);
            b.CloseComponent();
        }
    }

    private sealed class MountFaultPage : ComponentBase
    {
        public const string Message = "edge-mount-render";
        public static volatile bool Rendered;

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            Rendered = true;
            throw new InvalidOperationException(Message);
        }
    }

    private sealed class TwoHost : ComponentBase
    {
        public static TwoHost? Instance;
        public static string SiblingText = "two-sibling-1";
        private int _generation;

        public static void Reset()
        {
            Instance = null;
            SiblingText = "two-sibling-1";
            EdgeThrower.ThrowWith = null;
            SecondThrower.ThrowWith = null;
        }

        protected override void OnInitialized() => Instance = this;

        public void Refresh() { _generation++; StateHasChanged(); }

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            b.OpenComponent<EdgeThrower>(0);
            b.AddComponentParameter(1, nameof(EdgeThrower.Generation), _generation);
            b.CloseComponent();
            b.OpenComponent<SecondThrower>(2);
            b.AddComponentParameter(3, nameof(SecondThrower.Generation), _generation);
            b.CloseComponent();
            b.OpenComponent<TextChild>(4);
            b.AddComponentParameter(5, nameof(TextChild.Text), SiblingText);
            b.CloseComponent();
        }
    }

    private sealed class AfterProbeHost : ComponentBase
    {
        public static AfterProbeHost? Instance;
        private int _generation;

        public static void Reset()
        {
            Instance = null;
            AfterProbe.AfterRenderCalls = 0;
            EdgeThrower.ThrowWith = null;
        }

        protected override void OnInitialized() => Instance = this;

        public void Refresh() { _generation++; StateHasChanged(); }

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            b.OpenComponent<EdgeThrower>(0);
            b.AddComponentParameter(1, nameof(EdgeThrower.Generation), _generation);
            b.CloseComponent();
            b.OpenComponent<AfterProbe>(2);
            b.AddComponentParameter(3, nameof(AfterProbe.Generation), _generation);
            b.CloseComponent();
        }
    }

    /// <summary>Counts its OnAfterRender calls. Re-rendered by every refresh of its host.</summary>
    private sealed class AfterProbe : ComponentBase
    {
        public static int AfterRenderCalls;
        [Parameter] public int Generation { get; set; }

        protected override void BuildRenderTree(RenderTreeBuilder b)
            => b.AddContent(0, "probe-" + Generation.ToString(CultureInfo.InvariantCulture));

        protected override void OnAfterRender(bool firstRender) => AfterRenderCalls++;
    }

    /// <summary>A churning button whose OnClick is a new lambda on every render, a gate that
    /// leaves an element open once <see cref="Unclosed"/> is set, which fails Blazor's
    /// AssertTreeIsValid, and a stable button that never re-renders. The gate sits after the
    /// churning button, so in one batch the button renders, disposing its previous handler id,
    /// before Blazor throws.</summary>
    private sealed class ChurnHost : ComponentBase
    {
        public static ChurnHost? Instance;
        public static bool Unclosed;
        private int _generation;

        public static void Reset() { Instance = null; Unclosed = false; }

        protected override void OnInitialized() => Instance = this;

        public void Refresh() { _generation++; StateHasChanged(); }

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            int generation = _generation;
            b.OpenComponent<BnButton>(0);
            b.AddComponentParameter(1, nameof(BnButton.Label), "churn");
            b.AddComponentParameter(2, nameof(BnButton.OnClick),
                EventCallback.Factory.Create<Microsoft.AspNetCore.Components.Web.MouseEventArgs>(this, () => _ = generation));
            b.CloseComponent();
            b.OpenComponent<UnclosedGate>(3);
            b.AddComponentParameter(4, nameof(UnclosedGate.Unclosed), Unclosed);
            b.AddComponentParameter(5, nameof(UnclosedGate.Generation), generation);
            b.CloseComponent();
            b.OpenComponent<StableButton>(6);
            b.CloseComponent();
        }
    }

    private sealed class UnclosedGate : ComponentBase
    {
        [Parameter] public bool Unclosed { get; set; }
        [Parameter] public int Generation { get; set; }

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            if (Unclosed)
                b.OpenElement(0, "view"); // never closed: AssertTreeIsValid throws after this render
        }
    }

    private sealed class StableButton : ComponentBase
    {
        private static void OnStable() { }

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            b.OpenComponent<BnButton>(0);
            b.AddComponentParameter(1, nameof(BnButton.Label), "stable");
            b.AddComponentParameter(2, nameof(BnButton.OnClick),
                EventCallback.Factory.Create<Microsoft.AspNetCore.Components.Web.MouseEventArgs>(this, OnStable));
            b.CloseComponent();
        }
    }
}
