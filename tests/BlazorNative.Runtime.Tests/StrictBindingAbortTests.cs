using System.Globalization;
using BlazorNative.Core;
using BlazorNative.Renderer;
using BlazorNative.Runtime;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Xunit;

namespace BlazorNative.Runtime.Tests;

// ─────────────────────────────────────────────────────────────────────────────
// Phase 19.5 — #593 and #164: a lone parameter-binding fault in strict mode still aborts its
// batch at once, with no frame.
//
// Inside the parking window, HandleException parks a strict fault so its batch is delivered
// first. Its `if (!binding)` guard keeps a #164 binding fault out of that: the binding fault
// rethrows at once and Blazor drops the batch, as before 19.5. StrictParkingEdgeTests pins the
// binding abort behind an already parked fault; this file pins it with nothing parked, which
// is the branch that guard alone decides. Without the guard the binding fault would park, Blazor
// would carry on, and the host would receive a half-rendered frame before the fault surfaced.
//
// DOES NOT COVER:
//   - non-strict mode. DroppedBatchCallSiteTests and ParameterBindingFaultTests pin the #164
//     abort there;
//   - the NativeAOT build. This fact runs under the JIT.
// ─────────────────────────────────────────────────────────────────────────────

[Collection("host-session")]
public sealed class StrictBindingAbortTests
{
    [Fact]
    public Task AStrictBindingFault_WithNothingParked_AbortsItsBatchWithNoFrame() => OffPool.Run(() =>
    {
        // Mount clean, then refresh so the gate inserts a child with a parameter it does not
        // declare. Nothing else in the batch faults, so the binding fault is the first and only
        // strict fault of its batch.
        var frames = new List<RenderFrame>();
        var pending = new List<Task>();
        Action<ulong, string, Task>? previous = Exports.PendingDispatchObserver;
        try
        {
            NativeRenderer renderer = FaultNoticeTests.StartSession(strict: true, frames);
            LoneBindHost.Reset();
            renderer.Mount<LoneBindHost>();
            int seen;
            lock (frames) seen = frames.Count;
            Assert.True(seen > 0, "anchor: the clean mount delivered no frame.");

            Exception? thrown = Record.Exception(() => renderer.Dispatcher.InvokeAsync(() =>
            {
                LoneBindHost.Bad = true;
                LoneBindHost.Instance!.Refresh();
            }).GetAwaiter().GetResult());

            Assert.True(thrown is not null && BlazorInterop.IsParameterBindingFault(thrown),
                "the strict refresh that inserted an undeclared parameter did not throw a parameter-binding fault: got "
                + $"{thrown?.GetType().Name ?? "no exception"}: {thrown?.Message}");
            int delivered;
            lock (frames) delivered = frames.Count - seen;
            Assert.True(delivered == 0,
                $"the lone strict #164 binding fault did not abort its batch: {delivered} frame(s) were delivered before it "
                + "surfaced. HandleException parked the binding fault as if it were a render fault, so Blazor carried on and "
                + "the host received a half-rendered frame the #164 abort must drop.");
        }
        finally { FaultNoticeTests.TearDown(pending, previous); }
    });

    // ── Components ──────────────────────────────────────────────────────────

    private sealed class LoneBindHost : ComponentBase
    {
        public static LoneBindHost? Instance;
        public static bool Bad;
        private int _generation;

        public static void Reset() { Instance = null; Bad = false; }

        protected override void OnInitialized() => Instance = this;

        public void Refresh() { _generation++; StateHasChanged(); }

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            // The label changes on every refresh, so a delivered batch always carries a diff.
            b.AddContent(0, "lone-bind-" + _generation.ToString(CultureInfo.InvariantCulture));
            b.OpenComponent<LoneBindingGate>(1);
            b.AddComponentParameter(2, nameof(LoneBindingGate.Bad), Bad);
            b.CloseComponent();
        }
    }

    private sealed class LoneBindingGate : ComponentBase
    {
        [Parameter] public bool Bad { get; set; }

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            if (!Bad)
                return;
            b.OpenComponent<LoneUndeclaring>(0);
            b.AddComponentParameter(1, "NotAParameter", 1);
            b.CloseComponent();
        }
    }

    private sealed class LoneUndeclaring : ComponentBase
    {
        protected override void BuildRenderTree(RenderTreeBuilder b) { }
    }
}
