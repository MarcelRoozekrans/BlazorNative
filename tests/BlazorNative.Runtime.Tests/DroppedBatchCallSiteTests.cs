using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using BlazorNative.Components;
using BlazorNative.Core;
using BlazorNative.Renderer;
using BlazorNative.Runtime;
using BlazorNative.SampleApp;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Xunit;

namespace BlazorNative.Runtime.Tests;

// ─────────────────────────────────────────────────────────────────────────────
// Phase 19.5 — #593: a dropped batch forgets the call sites of the handler ids it disposed.
//
// A batch that a fault aborts leaves ProcessRenderQueue through its catch, and Blazor's
// finally then clears the batch builder. The batch never reaches UpdateDisplayAsync, so
// before 19.5 its DisposedEventHandlerIDs never reached _handlerCallSites, and those call
// sites stayed recorded for the renderer's lifetime. HandleException now reads the ids from
// Blazor's batch builder before it rethrows, while they are still there.
//
// DOES NOT COVER:
//   - the strict-mode rethrow. It calls the same prune, but Task 2 of 19.5 makes a strict
//     render fault park and deliver its batch, so its pin lands with that change;
//   - the host's views. The #164 abort keeps dropping its frame by design, decision 2 of the
//     19.5 design; the next frame removes the views of the components it disposed, pinned by
//     DroppedBatchDisposedViewsTests, and its other changes stay lost;
//   - the NativeAOT build. These facts run under the JIT. The JVM DroppedBatchProbeTest drives
//     the sample's DroppedBatchProbe through the published library, and the probe fact below
//     drives the same page and the same clicks here, so the JVM test's flow is proven on CoreCLR.
// ─────────────────────────────────────────────────────────────────────────────

[Collection("host-session")]
public sealed class DroppedBatchCallSiteTests
{
    [Fact]
    public Task ABindingAbort_ForgetsTheHandlersItsBatchDisposed() => OffPool.Run(() =>
    {
        // Production mode, no dispatch window: a #164 parameter-binding fault rethrows out of
        // Blazor's render queue and the batch is dropped. In that batch the churning button
        // rendered first, so its previous handler id is among the batch's disposed ids, and
        // then the gate inserted a child with a parameter it does not declare, which aborted.
        var frames = new List<RenderFrame>();
        var pending = new List<Task>();
        Action<ulong, string, Task>? previous = Exports.PendingDispatchObserver;
        try
        {
            NativeRenderer renderer = FaultNoticeTests.StartSession(strict: false, frames);
            ChurnHost.Reset();
            renderer.Mount<ChurnHost>();
            int[] mounted = ClickHandlerIds(frames, from: 0);
            Assert.True(mounted.Length == 2,
                $"anchor: the mount attached {mounted.Length} click handlers, not the churning and the stable button's.");

            // A clean re-render first: the churning button gets a new id, the stable one keeps its
            // own, and the delivered batch prunes the churning button's first id the normal way.
            int seen;
            lock (frames) seen = frames.Count;
            renderer.Dispatcher.InvokeAsync(() => ChurnHost.Instance!.Refresh()).GetAwaiter().GetResult();
            int[] reattached = ClickHandlerIds(frames, from: seen);
            Assert.True(reattached.Length == 1,
                $"anchor: the clean re-render attached {reattached.Length} click handlers, not one: the churning "
                + "button's OnClick is not a new handler on each render.");
            int old = reattached[0];
            int[] stillMounted = mounted.Where(renderer.HasHandlerCallSiteForTests).ToArray();
            Assert.True(stillMounted.Length == 1,
                $"anchor: {stillMounted.Length} of the mount's click handlers kept a call site after a delivered "
                + "re-render, not only the stable button's.");
            int stable = stillMounted[0];
            Assert.True(renderer.HasHandlerCallSiteForTests(old),
                "anchor: the churning button's current handler id has no call site, so nothing below can show it is forgotten.");

            Exception? thrown = Record.Exception(() => renderer.Dispatcher.InvokeAsync(() =>
            {
                ChurnHost.Bad = true;
                ChurnHost.Instance!.Refresh();
            }).GetAwaiter().GetResult());
            Assert.True(thrown is not null && BlazorInterop.IsParameterBindingFault(thrown),
                $"anchor: the batch was meant to end in the #164 binding abort, got {thrown?.GetType().Name ?? "no exception"}.");

            Assert.False(renderer.HasHandlerCallSiteForTests(old),
                "the handler id the aborted batch disposed kept its call site: the dropped batch's DisposedEventHandlerIDs never reached _handlerCallSites");
            Assert.True(renderer.HasHandlerCallSiteForTests(stable),
                "control: the stable button's handler, which the aborted batch did not dispose, lost its call site: "
                + "the prune removes more than the batch's disposed ids.");
        }
        finally { FaultNoticeTests.TearDown(pending, previous); }
    });

    [Fact]
    public void TheDroppedBatchProbe_EchoesThePrunesLine()
    {
        // The JVM DroppedBatchProbeTest's flow, through the same exports: mount the probe, click
        // Arm, which posts a render outside any dispatch window that aborts on #164, then click
        // Report until the echo shows the abort, and read the renderer's prune line from it.
        Assert.True(DroppedBatchProbe.ForgotLinePrefix == NativeRenderer.DroppedBatchForgotLogPrefix,
            "the probe's copy of the prune line's prefix drifted from NativeRenderer.DroppedBatchForgotLogPrefix, "
            + "so the probe captures nothing and the JVM DroppedBatchProbeTest reds for the wrong reason.");
        BnLogLevel level = BnLog.Level;
        Action<BnLogLevel, string, string>? sink = BnLog.Sink;
        var frames = new List<RenderFrame>();
        try
        {
            FakeShellHost.Reset();
            NativeShellBridge.Register(FakeShellHost.BuildCallbacks());
            HostSession.ResetForTests();
            NativeRenderer renderer = HostSession.EnsureSession();
            // Production mode, as the JVM unit tests run: no BLAZORNATIVE_STRICT there, so the abort
            // takes the #164 branch. The .NET host-session harness would otherwise run strict.
            renderer.StrictErrors = false;
            renderer.Frames += (f, _) => { lock (frames) frames.Add(f); return ValueTask.CompletedTask; };
            Assert.Equal(0, HostSession.TryMount("DroppedBatchProbe"));
            RenderFrame mount;
            lock (frames) mount = frames[0];
            int arm = ClickHandlerForLabel(mount, "Arm");
            int report = ClickHandlerForLabel(mount, "Report");
            int done = ClickHandlerForLabel(mount, "Done");
            Assert.True(LatestEcho(frames) == DroppedBatchProbe.EchoPrefix + "idle",
                $"anchor: the probe's echo did not start idle: {LatestEcho(frames)}");

            Assert.Equal(0, Exports.DispatchEventCore((ulong)arm, """{"name":"click"}"""));
            string echo = LatestEcho(frames);
            var clock = Stopwatch.StartNew();
            while (!echo.StartsWith(DroppedBatchProbe.EchoPrefix + "aborted", StringComparison.Ordinal)
                   && !echo.StartsWith(DroppedBatchProbe.EchoPrefix + "not-aborted", StringComparison.Ordinal)
                   && clock.Elapsed < FaultNoticeTests.Budget)
            {
                Assert.Equal(0, Exports.DispatchEventCore((ulong)report, """{"name":"click"}"""));
                echo = LatestEcho(frames);
            }
            Assert.Equal(0, Exports.DispatchEventCore((ulong)done, """{"name":"click"}"""));

            string[] lines = echo.Split('\n');
            Assert.True(lines[0] == DroppedBatchProbe.EchoPrefix + "aborted",
                $"anchor: the probe's posted render did not end in the #164 abort. Either no batch was dropped, "
                + $"or a throw inside the prune or the batch-builder read was routed as a render fault and "
                + $"swallowed the abort. Echo: {echo}");
            Assert.True(lines.Length == 2,
                $"the probe captured {lines.Length - 1} dropped-batch prune lines, not one: the aborted batch's "
                + $"disposed handler ids were not read or not pruned. Echo: {echo}");
            Match forgot = Regex.Match(lines[1], @"^dropped batch: forgot (\d+) call site\(s\)$");
            Assert.True(forgot.Success && int.Parse(forgot.Groups[1].Value, CultureInfo.InvariantCulture) >= 1,
                $"the prune line is not 'dropped batch: forgot N call site(s)' with N >= 1: {lines[1]}");
            Assert.True(BnLog.Sink == sink && BnLog.Level == level, "Done did not put the probe's sink and level back.");
        }
        finally
        {
            BnLog.Sink = sink;
            BnLog.Level = level;
            HostSession.ResetForTests();
            NativeShellBridge.ResetForTests();
        }
    }

    private static string LatestEcho(List<RenderFrame> frames)
    {
        lock (frames)
        {
            return frames.SelectMany(f => f.Patches.OfType<ReplaceTextPatch>())
                .Last(p => p.Text.StartsWith(DroppedBatchProbe.EchoPrefix, StringComparison.Ordinal)).Text;
        }
    }

    private static int ClickHandlerForLabel(RenderFrame mount, string label)
    {
        var text = Assert.Single(mount.Patches.OfType<ReplaceTextPatch>(), p => p.Text == label);
        int buttonNode = Assert.Single(mount.Patches.OfType<CreateNodePatch>(), p => p.NodeId == text.NodeId).ParentId!.Value;
        return Assert.Single(mount.Patches.OfType<AttachEventPatch>(),
            p => p.NodeId == buttonNode && p.EventName == "click").HandlerId;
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

    /// <summary>A churning button whose OnClick is a new lambda on every render, a gate that
    /// inserts a child with an undeclared parameter once <see cref="Bad"/> is set, and a stable
    /// button that never re-renders. The gate sits after the churning button, so in one batch
    /// the button renders, disposing its previous handler id, before the gate aborts.</summary>
    private sealed class ChurnHost : ComponentBase
    {
        public static ChurnHost? Instance;
        public static bool Bad;
        private int _generation;

        public static void Reset()
        {
            Instance = null;
            Bad = false;
        }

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
            b.OpenComponent<BindingGate>(3);
            b.AddComponentParameter(4, nameof(BindingGate.Bad), Bad);
            b.CloseComponent();
            b.OpenComponent<StableButton>(5);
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

    /// <summary>Takes no parameters, so a parent's re-render never re-renders it and its
    /// handler id stays live.</summary>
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
