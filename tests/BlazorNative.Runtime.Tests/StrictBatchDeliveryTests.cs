using System.Globalization;
using System.Runtime.CompilerServices;
using BlazorNative.Renderer;
using BlazorNative.Runtime;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Xunit;

namespace BlazorNative.Runtime.Tests;

// ─────────────────────────────────────────────────────────────────────────────
// Phase 19.5 — #593: under StrictErrors, a fault inside a batch's parking window is parked,
// the batch's frame is delivered, and the fault then surfaces at the original boundary with
// its original stack.
//
// Before 19.5 the strict rethrow left Blazor's render queue at once, and Blazor's finally
// cleared the batch. The host never saw the removes of the components that batch disposed,
// nor the diffs of the components it had already rendered, while the renderer's own trees had
// moved on. Every later diff then described a tree the host never had.
//
// DOES NOT COVER (Task 3 of 19.5 pins these):
//   - the window's edges: an OnAfterRender fault and an event-handler fault still rethrow at
//     once, and a dispose fault inside the batch parks;
//   - Invariant 1's other exits: a parked fault followed by an aborting fault, and a parked
//     fault released through the _dropDeliveryOfReplacedRoot return;
//   - Invariant 2, the unchanged log count on a HostSession mount and on a direct mount.
// ─────────────────────────────────────────────────────────────────────────────

[Collection("host-session")]
public sealed class StrictBatchDeliveryTests
{
    [Fact]
    public void AStrictRenderFault_DeliversItsBatch_ThenSurfaces()
    {
        // Strict mode, no dispatch window. One refresh of the host removes a child that has a
        // root view, re-renders the thrower, which throws, and then re-renders a sibling whose
        // text changes. The sibling renders after the fault, so the batch must go on past it.
        var frames = new List<RenderFrame>();
        var pending = new List<Task>();
        Action<ulong, string, Task>? previous = Exports.PendingDispatchObserver;
        try
        {
            NativeRenderer renderer = FaultNoticeTests.StartSession(strict: true, frames);
            DeliverHost.Reset();
            renderer.Mount<DeliverHost>();
            int childView = TextNode(frames, DeliverChild.Text);
            int seen;
            lock (frames) seen = frames.Count;

            Exception? thrown = Record.Exception(() => renderer.Dispatcher.InvokeAsync(() =>
            {
                DeliverHost.ShowChild = false;
                DeliverHost.SiblingText = "sibling-2";
                DeliverThrower.ThrowOnce = true;
                DeliverHost.Instance!.Refresh();
            }).GetAwaiter().GetResult());

            Assert.True(thrown is InvalidOperationException { Message: DeliverThrower.Message },
                $"the strict render fault did not surface at the refresh's boundary: got {thrown?.GetType().Name ?? "no exception"}.");
            Assert.True(thrown!.StackTrace?.Contains(nameof(DeliverThrower.ThrowFromRender), StringComparison.Ordinal) == true,
                $"the surfaced fault lost its original stack, which named {nameof(DeliverThrower.ThrowFromRender)}: {thrown.StackTrace}");
            Assert.True(DeliverChild.Disposed, "anchor: Blazor did not dispose the removed child in the faulted batch.");

            List<RenderFrame> faulted;
            lock (frames) faulted = frames.Skip(seen).ToList();
            Assert.True(faulted.SelectMany(f => f.Patches).OfType<RemoveNodePatch>().Any(p => p.NodeId == childView),
                $"no frame removed the disposed child's view {childView}: the faulted batch was dropped, and the view stays on the host. "
                + $"Frames since the refresh: {faulted.Count}.");
            Assert.True(faulted.SelectMany(f => f.Patches).OfType<ReplaceTextPatch>().Any(p => p.Text == "sibling-2"),
                "no frame carried the sibling's new text: the diff the faulted batch computed for it never reached the host.");

            // The follow-up batch's diffs are computed against the trees the faulted batch left. They
            // apply cleanly only if the host saw that batch.
            lock (frames) seen = frames.Count;
            renderer.Dispatcher.InvokeAsync(() =>
            {
                DeliverHost.SiblingText = "sibling-3";
                DeliverHost.Instance!.Refresh();
            }).GetAwaiter().GetResult();
            List<RenderFrame> all;
            lock (frames) all = frames.ToList();
            List<RenderFrame> followUp = all.Skip(seen).ToList();
            Assert.True(followUp.SelectMany(f => f.Patches).OfType<ReplaceTextPatch>().Any(p => p.Text == "sibling-3"),
                "anchor: the follow-up refresh did not deliver the sibling's next text.");
            Assert.True(!followUp.SelectMany(f => f.Patches).Any(p => NodeOf(p) == childView),
                $"a follow-up patch names the removed view {childView}.");
            var host = new StrictMirror();
            foreach (RenderFrame f in all)
                host.Apply(f);
            Assert.True(host.Violations.Count == 0,
                "the frames do not apply cleanly in order on a host that rejects unknown nodes: "
                + string.Join("; ", host.Violations));
        }
        finally { FaultNoticeTests.TearDown(pending, previous); }
    }

    [Fact]
    public void AFaultInABatchAnOnAfterRenderQueued_ParksToo()
    {
        // Blazor starts the batch that renders what an OnAfterRender queued from the tail of the
        // previous batch, through no entry point the renderer overrides. The previous batch's
        // UpdateDisplayAsync closed the window, so only the RenderingComponent event at the top of
        // the new batch's first render reopens it. Here the kicker's OnAfterRender queues the
        // thrower, then a label whose text changes; the thrower's fault must park, and the label's
        // diff must still be delivered before the fault surfaces.
        var frames = new List<RenderFrame>();
        var pending = new List<Task>();
        Action<ulong, string, Task>? previous = Exports.PendingDispatchObserver;
        try
        {
            NativeRenderer renderer = FaultNoticeTests.StartSession(strict: true, frames);
            Kicker.Reset();
            renderer.Mount<KickHost>();
            int seen;
            lock (frames) seen = frames.Count;

            Exception? thrown = Record.Exception(() => renderer.Dispatcher.InvokeAsync(() =>
            {
                Kicker.Armed = true;
                Kicker.Instance!.Poke();
            }).GetAwaiter().GetResult());

            Assert.True(Kicker.Kicked, "anchor: the kicker's OnAfterRender never queued the follow-up renders.");
            Assert.True(thrown is InvalidOperationException { Message: KickThrower.Message },
                $"the fault of the batch the OnAfterRender queued did not surface at the boundary: got {thrown?.GetType().Name ?? "no exception"}.");
            List<RenderFrame> after;
            lock (frames) after = frames.Skip(seen).ToList();
            Assert.True(after.SelectMany(f => f.Patches).OfType<ReplaceTextPatch>().Any(p => p.Text == KickLabel.Kicked),
                "the batch an OnAfterRender queued was dropped by its fault: the label it re-rendered after the fault never "
                + "reached the host. The parking window did not reopen for a batch Blazor starts from the tail of the previous one.");
        }
        finally { FaultNoticeTests.TearDown(pending, previous); }
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private static int TextNode(List<RenderFrame> frames, string text)
    {
        lock (frames)
            return frames.SelectMany(f => f.Patches.OfType<ReplaceTextPatch>()).Single(p => p.Text == text).NodeId;
    }

    /// <summary>The node a patch acts on, or null for the commit.</summary>
    private static int? NodeOf(RenderPatch patch) => patch switch
    {
        CreateNodePatch p => p.NodeId,
        RemoveNodePatch p => p.NodeId,
        UpdatePropPatch p => p.NodeId,
        ReplaceTextPatch p => p.NodeId,
        SetStylePatch p => p.NodeId,
        AttachEventPatch p => p.NodeId,
        DetachEventPatch p => p.NodeId,
        ScrollToPatch p => p.NodeId,
        _ => null,
    };

    /// <summary>A host that applies frames in order and records every patch that names a node it
    /// does not have, or creates one it already has. A remove takes the node's subtree with it.</summary>
    private sealed class StrictMirror
    {
        private readonly Dictionary<int, int?> _parentOf = new();
        public List<string> Violations { get; } = [];

        public void Apply(RenderFrame frame)
        {
            foreach (RenderPatch patch in frame.Patches)
            {
                switch (patch)
                {
                    case CommitFramePatch:
                        break;
                    case CreateNodePatch c:
                        if (_parentOf.ContainsKey(c.NodeId))
                            Violations.Add($"frame {frame.FrameId} creates node {c.NodeId}, which exists");
                        if (c.ParentId is { } parent && !_parentOf.ContainsKey(parent))
                            Violations.Add($"frame {frame.FrameId} creates node {c.NodeId} under unknown node {parent}");
                        _parentOf[c.NodeId] = c.ParentId;
                        break;
                    case RemoveNodePatch r:
                        if (!_parentOf.ContainsKey(r.NodeId))
                            Violations.Add($"frame {frame.FrameId} removes unknown node {r.NodeId}");
                        RemoveSubtree(r.NodeId);
                        break;
                    default:
                        if (NodeOf(patch) is { } node && !_parentOf.ContainsKey(node))
                            Violations.Add($"frame {frame.FrameId} sends {patch.GetType().Name} to unknown node {node}");
                        break;
                }
            }
        }

        private void RemoveSubtree(int node)
        {
            foreach (int child in _parentOf.Where(e => e.Value == node).Select(e => e.Key).ToArray())
                RemoveSubtree(child);
            _parentOf.Remove(node);
        }
    }

    // ── Components ──────────────────────────────────────────────────────────

    private sealed class DeliverHost : ComponentBase
    {
        public static DeliverHost? Instance;
        public static bool ShowChild = true;
        public static string SiblingText = "sibling-1";
        private int _generation;

        public static void Reset()
        {
            Instance = null;
            ShowChild = true;
            SiblingText = "sibling-1";
            DeliverThrower.ThrowOnce = false;
            DeliverChild.Disposed = false;
        }

        protected override void OnInitialized() => Instance = this;

        public void Refresh() { _generation++; StateHasChanged(); }

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            if (ShowChild)
            {
                b.OpenComponent<DeliverChild>(0);
                b.CloseComponent();
            }
            // The thrower comes before the sibling, so its render, and its fault, come first.
            b.OpenComponent<DeliverThrower>(1);
            b.AddComponentParameter(2, nameof(DeliverThrower.Generation), _generation);
            b.CloseComponent();
            b.OpenComponent<DeliverSibling>(3);
            b.AddComponentParameter(4, nameof(DeliverSibling.Text), SiblingText);
            b.CloseComponent();
        }
    }

    private sealed class DeliverChild : ComponentBase, IDisposable
    {
        public const string Text = "deliver-child";
        public static volatile bool Disposed;
        public void Dispose() => Disposed = true;
        protected override void BuildRenderTree(RenderTreeBuilder b) => b.AddContent(0, Text);
    }

    private sealed class DeliverSibling : ComponentBase
    {
        [Parameter] public string Text { get; set; } = "";
        protected override void BuildRenderTree(RenderTreeBuilder b) => b.AddContent(0, Text);
    }

    private sealed class DeliverThrower : ComponentBase
    {
        public const string Message = "strict-deliver";
        public static bool ThrowOnce;
        [Parameter] public int Generation { get; set; }

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            if (ThrowOnce)
            {
                ThrowOnce = false;
                ThrowFromRender();
            }
            b.AddContent(0, Generation.ToString(CultureInfo.InvariantCulture));
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void ThrowFromRender() => throw new InvalidOperationException(Message);
    }

    private sealed class KickHost : ComponentBase
    {
        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            b.OpenComponent<KickThrower>(0);
            b.CloseComponent();
            b.OpenComponent<KickLabel>(1);
            b.CloseComponent();
            b.OpenComponent<Kicker>(2);
            b.CloseComponent();
        }
    }

    /// <summary>Armed, its OnAfterRender queues the thrower, armed to throw, and then the label
    /// with a new text. Both renders land in the batch Blazor starts after this one.</summary>
    private sealed class Kicker : ComponentBase
    {
        public static Kicker? Instance;
        public static bool Armed;
        public static volatile bool Kicked;

        public static void Reset()
        {
            Instance = null;
            Armed = false;
            Kicked = false;
            KickThrower.Instance = null;
            KickThrower.ThrowOnce = false;
            KickLabel.Instance = null;
            KickLabel.Text = "label";
        }

        protected override void OnInitialized() => Instance = this;

        public void Poke() => StateHasChanged();

        protected override void OnAfterRender(bool firstRender)
        {
            if (!Armed)
                return;
            Armed = false;
            Kicked = true;
            KickThrower.ThrowOnce = true;
            KickThrower.Instance!.Poke();
            KickLabel.Text = KickLabel.Kicked;
            KickLabel.Instance!.Poke();
        }

        protected override void BuildRenderTree(RenderTreeBuilder b) => b.AddContent(0, "kicker");
    }

    private sealed class KickThrower : ComponentBase
    {
        public const string Message = "strict-kick";
        public static KickThrower? Instance;
        public static bool ThrowOnce;

        protected override void OnInitialized() => Instance = this;

        public void Poke() => StateHasChanged();

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            if (ThrowOnce)
            {
                ThrowOnce = false;
                throw new InvalidOperationException(Message);
            }
            b.AddContent(0, "thrower");
        }
    }

    private sealed class KickLabel : ComponentBase
    {
        public const string Kicked = "label-kicked";
        public static KickLabel? Instance;
        public static string Text = "label";

        protected override void OnInitialized() => Instance = this;

        public void Poke() => StateHasChanged();

        protected override void BuildRenderTree(RenderTreeBuilder b) => b.AddContent(0, Text);
    }
}
