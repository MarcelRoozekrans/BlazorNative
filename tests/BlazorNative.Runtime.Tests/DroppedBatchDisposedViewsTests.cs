using System.Globalization;
using BlazorNative.Core;
using BlazorNative.Renderer;
using BlazorNative.Runtime;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Xunit;

namespace BlazorNative.Runtime.Tests;

// ─────────────────────────────────────────────────────────────────────────────
// Phase 19.5 — #593, CodeRabbit round 3: the views of a component that a dropped batch disposed
// are removed by the next frame.
//
// A #164 binding abort drops its batch, and with it the removes for the components that batch
// disposed. Blazor never reports those ids again, so the renderer found them only through
// PruneDisposedComponents, which dropped their tree buckets and sent nothing: their views stayed on
// the host. A failed mount whose first batch was delivered, and whose re-render from
// OnAfterRender was then dropped, therefore left a disposed top-level child on the host, although
// RemoveFailedRoot claims the host ends with none of the failed root's views. The prune now sends a
// RemoveNode for each root-level view of every component it cleans up, at the head of the next
// frame, before that frame's diffs.
//
// The host is modelled from the frames, as in StrictFailedMountTests: every CreateNode adds a node
// under its parent, and every RemoveNode removes a node with its subtree.
//
// DOES NOT COVER:
//   - the rest of a dropped batch: its creates and updates for components that survive are still
//     lost, so the host's tree stays undefined after a #164 abort until the next successful mount;
//   - the NativeAOT build. These facts run under the JIT.
// ─────────────────────────────────────────────────────────────────────────────

[Collection("host-session")]
public sealed class DroppedBatchDisposedViewsTests
{
    /// <summary>Any registered name works; the registry entry is swapped for the fact.</summary>
    private const string MountProbeName = "HelloComponent";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public Task AFailedMount_WhoseReRenderIsDropped_LeavesNoViewOnTheHost(bool strict) => OffPool.Run(() =>
    {
        var frames = new List<RenderFrame>();
        var pending = new List<Task>();
        Action<ulong, string, Task>? previous = Exports.PendingDispatchObserver;
        Func<NativeRenderer, int> original = HostSession.ReplaceRegistryEntryForTests(MountProbeName, r => r.Mount<AfterRenderHost>());
        try
        {
            FaultNoticeTests.StartSession(strict, frames);
            AfterRenderHost.Reset();

            int rc = HostSession.TryMount(MountProbeName);

            Assert.True(rc == 2, $"anchor: the mount whose re-render hit a #164 binding fault returned rc {rc}, not 2 (strict: {strict}).");
            Assert.True(AfterRenderHost.ReRendered, "anchor: OnAfterRender never queued the re-render that disposes the child.");
            int[] child = ViewsOf(frames, TopChild.Text);
            Assert.True(child.Length > 0, "anchor: the mount's first frame never delivered the top-level child's view.");
            int[] left = HostTree(frames);
            Assert.True(left.Length == 0,
                $"the failed mount left {left.Length} node(s) on the host: [{string.Join(", ", left)}] (strict: {strict}). The "
                + $"top-level child's views [{string.Join(", ", child)}] were delivered by the first frame; the re-render that "
                + "disposed the child was dropped by the #164 abort, and the removal of the failed root never removed them.");
        }
        finally
        {
            FaultNoticeTests.TearDown(pending, previous);
            HostSession.ReplaceRegistryEntryForTests(MountProbeName, original);
        }
    });

    [Fact]
    public Task ADroppedBatch_TheNextFrameRemovesOnlyTheViewsOfWhatItDisposed_BeforeItsDiffs() => OffPool.Run(() =>
    {
        var frames = new List<RenderFrame>();
        var pending = new List<Task>();
        Action<ulong, string, Task>? previous = Exports.PendingDispatchObserver;
        try
        {
            NativeRenderer renderer = FaultNoticeTests.StartSession(strict: false, frames);
            RefreshHost.Reset();
            renderer.Mount<RefreshHost>();
            RefreshHost host = RefreshHost.Instance ?? throw new InvalidOperationException("anchor: the root never initialised.");
            int[] child = ViewsOf(frames, TopChild.Text);
            Assert.True(child.Length > 0, "anchor: the mount never delivered the top-level child's view.");
            int[] stayers = HostTree(frames).Except(child).ToArray();

            // The refresh disposes the child and aborts on a #164 binding fault: its batch is dropped.
            int beforeAbort;
            lock (frames) beforeAbort = frames.Count;
            RefreshHost.Phase = 1;
            Exception? abort = Record.Exception(() => renderer.Dispatcher.InvokeAsync(host.Refresh).GetAwaiter().GetResult());
            Assert.True(abort is not null, "anchor: the refresh with an undeclared parameter did not abort.");
            int dropped;
            lock (frames) dropped = frames.Count - beforeAbort;
            Assert.True(dropped == 0, $"anchor: the aborted refresh delivered {dropped} frame(s); the #164 abort drops its batch.");

            // The next batch, clean, carries the removes the dropped one lost, ahead of its own creates.
            RefreshHost.Phase = 2;
            renderer.Dispatcher.InvokeAsync(host.Refresh).GetAwaiter().GetResult();
            RenderFrame next;
            lock (frames)
            {
                Assert.True(frames.Count == beforeAbort + 1, "anchor: the clean refresh after the abort delivered no frame.");
                next = frames[^1];
            }
            int[] left = HostTree(frames);
            int[] zombies = left.Intersect(child).ToArray();
            Assert.True(zombies.Length == 0,
                $"the dropped batch disposed the top-level child, yet its views [{string.Join(", ", zombies)}] are still on the host "
                + "after the next frame: the prune cleaned the child up and sent no remove.");
            int[] lost = stayers.Except(left).ToArray();
            Assert.True(lost.Length == 0,
                $"the next frame removed [{string.Join(", ", lost)}], views of components the dropped batch did not dispose.");

            int firstCreate = Array.FindIndex(next.Patches, p => p is CreateNodePatch);
            int lastChildRemove = Array.FindLastIndex(next.Patches, p => p is RemoveNodePatch r && child.Contains(r.NodeId));
            Assert.True(firstCreate >= 0, "anchor: the clean refresh created no node, so the order of its patches proves nothing.");
            Assert.True(lastChildRemove < firstCreate,
                $"the child's remove sits at patch {lastChildRemove}, after the frame's first create at {firstCreate}: a host applying "
                + "the frame in order inserts against sibling slots that still hold the disposed child's view.");
        }
        finally { FaultNoticeTests.TearDown(pending, previous); }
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

    /// <summary>The root-level view that holds the text node showing <paramref name="text"/>, with
    /// every node under it, as the frames created them.</summary>
    private static int[] ViewsOf(List<RenderFrame> frames, string text)
    {
        lock (frames)
        {
            RenderPatch[] all = frames.SelectMany(f => f.Patches).ToArray();
            var parentOf = new Dictionary<int, int?>();
            foreach (CreateNodePatch c in all.OfType<CreateNodePatch>())
                parentOf[c.NodeId] = c.ParentId;
            if (all.OfType<ReplaceTextPatch>().FirstOrDefault(p => p.Text == text) is not { } shown)
                return [];
            int top = shown.NodeId;
            while (parentOf.TryGetValue(top, out int? up) && up is { } parent)
                top = parent;
            var subtree = new HashSet<int> { top };
            bool grew = true;
            while (grew)
            {
                grew = false;
                foreach ((int id, int? parent) in parentOf)
                {
                    if (parent is { } p && subtree.Contains(p) && subtree.Add(id))
                        grew = true;
                }
            }
            return subtree.ToArray();
        }
    }

    // ── Components ──────────────────────────────────────────────────────────

    /// <summary>A top-level child component: its view sits at the root level of its parent,
    /// under no element of the parent's own.</summary>
    private sealed class TopChild : ComponentBase
    {
        public const string Text = "dropped-batch-top-child";

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            b.OpenElement(0, "view");
            b.AddContent(1, Text);
            b.CloseElement();
        }
    }

    /// <summary>Renders an undeclared parameter when <see cref="Bad"/> is set: a #164 binding fault.</summary>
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

    /// <summary>A root whose first render holds the top-level child. Its OnAfterRender re-renders it
    /// without the child and with the binding fault, inside the mount.</summary>
    private sealed class AfterRenderHost : ComponentBase
    {
        private static bool s_disposeChild;
        public static volatile bool ReRendered;

        public static void Reset() { s_disposeChild = false; ReRendered = false; }

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            if (!s_disposeChild)
            {
                b.OpenComponent<TopChild>(0);
                b.CloseComponent();
            }
            b.OpenComponent<BindGate>(1);
            b.AddComponentParameter(2, nameof(BindGate.Bad), s_disposeChild);
            b.CloseComponent();
        }

        protected override void OnAfterRender(bool firstRender)
        {
            if (!firstRender)
                return;
            s_disposeChild = true;
            ReRendered = true;
            StateHasChanged();
        }
    }

    /// <summary>A root that a refresh moves through three phases: 0 holds the top-level child,
    /// 1 drops it and hits the binding fault, 2 renders cleanly with a new label.</summary>
    private sealed class RefreshHost : ComponentBase
    {
        public static RefreshHost? Instance;
        public static int Phase;

        public static void Reset() { Instance = null; Phase = 0; }

        protected override void OnInitialized() => Instance = this;

        public void Refresh() => StateHasChanged();

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            b.OpenElement(0, "view");
            b.AddContent(1, "dropped-batch-root");
            b.CloseElement();
            if (Phase == 0)
            {
                b.OpenComponent<TopChild>(2);
                b.CloseComponent();
            }
            if (Phase == 2)
            {
                b.OpenElement(3, "view");
                b.AddContent(4, "dropped-batch-after-" + Phase.ToString(CultureInfo.InvariantCulture));
                b.CloseElement();
            }
            b.OpenComponent<BindGate>(5);
            b.AddComponentParameter(6, nameof(BindGate.Bad), Phase == 1);
            b.CloseComponent();
        }
    }
}
