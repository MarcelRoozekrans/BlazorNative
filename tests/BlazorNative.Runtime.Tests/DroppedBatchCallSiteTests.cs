using BlazorNative.Components;
using BlazorNative.Renderer;
using BlazorNative.Runtime;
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
//   - the views the dropped batch never removed from the host. The #164 abort keeps dropping
//     its frame by design, decision 2 of the 19.5 design;
//   - the NativeAOT build. This fact runs under the JIT. In the published library, the load-time
//     check proves the _batchBuilder field is kept, but nothing runs its reflection read there.
// ─────────────────────────────────────────────────────────────────────────────

[Collection("host-session")]
public sealed class DroppedBatchCallSiteTests
{
    [Fact]
    public void ABindingAbort_ForgetsTheHandlersItsBatchDisposed()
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
