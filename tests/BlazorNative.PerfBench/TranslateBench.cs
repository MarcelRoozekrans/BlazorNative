using System.Diagnostics;
using BlazorNative.Renderer;

namespace BlazorNative.PerfBench;

// ─────────────────────────────────────────────────────────────────────────────
// #13 — the host insert-index translation behind one insert patch.
//
// WHAT IS TIMED. For a mid-list insert, NativeRenderer.ProcessFrame calls
// NativeWidgetTree.TranslateToHostInsertIndex once per CreateNodePatch. That runs
// HasHostViewsAfter (a scan of the slots after the insert that stops at the first
// node slot or the first component slot with a root view, and, when the insert's own
// bucket has no view after it, the same check again one level up, recursively), then
// HostBaseOffset, which recomputes the component's start offset by walking the
// component-slot chain up to the nearest element bucket: at every level
// IndexOfComponentSlot (a linear List.IndexOf) and TranslateToViewIndex over the
// slots before the component, which expands every component slot through
// RootViewCount. Nothing is memoised, so each patch pays the whole walk again. That
// recompute is #13, as the Phase 3.3 conclusion ledgered it ("O(subtree slots) per
// mid-list insert").
//
// THE TREE. Anchor component 1 owns one element (node 1); that element's bucket is
// the anchor, where HostBaseOffset stops. In it sit WIDTH component slots: WIDTH-1
// siblings, each owning one root view, then the chain head. The chain has DEPTH
// components: each level above the bottom holds one node slot and then the next
// level's component slot in its root bucket, so each level adds one view to the
// offset. The bottom holds two node slots. The series are depth 10/100/1000 at
// width 1 and width 10/100/1000 at depth 1, not their cross product. The tree is
// read-only under the timed call, so one tree serves every repetition.
//
// TWO INSERT SHAPES.
//   mid (depth-*, width-*): the insert goes between the bottom's two nodes, at
//         slot 1. A view follows it in its own bucket, so HasHostViewsAfter returns
//         at the bottom bucket without recursing; the cost is HostBaseOffset's chain
//         walk plus the local translations. Expected index WIDTH + DEPTH - 1.
//   tail (depth-tail-*): the insert goes at the END of the bottom bucket, slot 2,
//         and the anchor gets one more node slot after the chain head. No view
//         follows the insert in any chain bucket, so HasHostViewsAfter recurses up
//         all DEPTH chain buckets and finds the anchor's trailing node, then HostBaseOffset
//         walks the chain again. Expected index WIDTH + DEPTH. Depth series only:
//         at depth 1 the recursion is a single level. Each level of that recursion
//         scans the slots after the climb position and stops at the first later view;
//         in a width-1 chain with no later view each level examines no later slots, so
//         the call is linear in depth. Before 19.4 each level called TranslateToViewIndex
//         with int.MaxValue, which expanded the whole subtree below it, so it was
//         quadratic in depth and the tail call is linear in depth since 19.4; its frame rows
//         stop at TailFrameMaxDepth, the cap from when it was quadratic.
//
// SETUP CHECK, before timing: the anchor holds WIDTH slots (WIDTH + 1 for tail); the
// parent records from the bottom reach the anchor in exactly DEPTH levels; the
// anchor's full view count, TranslateToViewIndex of its last slot, is WIDTH + DEPTH
// (one more for tail); a replay of HasHostViewsAfter's walk, through the tree's
// public reads, returns at the bottom bucket after 1 bucket for mid, and for tail
// finds no view in any of the DEPTH chain buckets and returns at the anchor's
// element bucket after DEPTH + 1; and the insert translates to the expected index, which is
// never -1, the append shortcut. Every timed call's result is compared with that
// figure too.
//
// PER FRAME. The frame rows time 51 identical, warm translations of the same insert
// in one timed region, against a tree that does not change: 51 is PerfProbe's click
// frame size (PerfProbe.RowCount + 1). That is a hypothetical insert-heavy frame of
// PerfProbe's patch count, not the click's cost, because the click's 51 patches are
// ReplaceText and translate no index. It is NOT a bound in either direction: a real
// frame of 51 inserts adds a slot after each translation, so later inserts see
// longer lists, and it runs on colder caches.
// ─────────────────────────────────────────────────────────────────────────────

internal static class TranslateBench
{
    public static readonly int[] Sizes = [10, 100, 1000];

    /// <summary>PerfProbe's patches per click frame: 50 rows plus the count label.</summary>
    public const int FrameSize = 51;

    /// <summary>The deepest tail shape that gets a frame row. Before 19.4 the tail insert's
    /// HasHostViewsAfter counted the whole subtree at every level it climbed, so a call was
    /// quadratic in depth: at depth 1000, 1200 repetitions of 51 calls overran the bench's
    /// 10-minute deadline. Each climbed bucket now stops at the first later view, so the call
    /// is linear in depth; the cap stays so the rows remain comparable with the earlier run.
    /// The per-patch row still runs at every depth.</summary>
    public const int TailFrameMaxDepth = 100;

    private const int AnchorComponent = 1;

    public enum Insert { Mid, Tail }

    private sealed record Shape(NativeWidgetTree Tree, int Bottom, int Slot, int Expected);

    public static BenchRow RunPerPatch(int depth, int width, Insert insert = Insert.Mid)
    {
        Shape shape = Build(depth, width, insert);
        for (int i = 0; i < Reps.WarmUp; i++)
            Time(shape, 1);
        var samples = new double[Reps.Scan];
        for (int i = 0; i < samples.Length; i++)
            samples[i] = Stats.TicksToNs(Time(shape, 1));
        return new BenchRow("#13", CaseName("patch", depth, width, insert), depth == 1 ? width : depth, "ns",
            Stats.Compute(samples), samples.Length,
            $"depth {depth}, width {width}, {Describe(insert)}; one TranslateToHostInsertIndex");
    }

    public static BenchRow RunPerFrame(int depth, int width, Insert insert = Insert.Mid)
    {
        Shape shape = Build(depth, width, insert);
        for (int i = 0; i < Reps.WarmUp; i++)
            Time(shape, FrameSize);
        var samples = new double[Reps.Scan];
        for (int i = 0; i < samples.Length; i++)
            samples[i] = Stats.TicksToNs(Time(shape, FrameSize)) / 1000.0;
        return new BenchRow("#13", CaseName("frame", depth, width, insert), depth == 1 ? width : depth, "us",
            Stats.Compute(samples), samples.Length,
            $"depth {depth}, width {width}, {Describe(insert)}; {FrameSize} identical warm translations against an unchanged tree: "
            + "a hypothetical insert-heavy frame of PerfProbe's patch count, not the click's cost and not a bound");
    }

    private static string Describe(Insert insert) => insert == Insert.Mid
        ? "mid insert, HasHostViewsAfter returns at the bottom bucket"
        : "tail insert, HasHostViewsAfter climbs every chain bucket to the anchor, stopping at the first later view in each; replayed by the setup check";

    /// <summary>"depth-patch" for the depth series, "width-patch" for the width series,
    /// "depth-tail-patch" for the tail shape. Depth 1 at width 1 is not a case, so the
    /// series is never ambiguous.</summary>
    public static string CaseName(string what, int depth, int width, Insert insert = Insert.Mid)
        => (width == 1 ? "depth" : "width") + (insert == Insert.Tail ? "-tail" : "") + "-" + what;

    private static long Time(Shape shape, int calls)
    {
        int last = 0;
        long t0 = Stopwatch.GetTimestamp();
        for (int i = 0; i < calls; i++)
            last = shape.Tree.TranslateToHostInsertIndex(shape.Bottom, null, shape.Slot);
        long elapsed = Stopwatch.GetTimestamp() - t0;
        if (last != shape.Expected)
            throw new BenchSetupException($"#13: the insert translated to {last}, expected {shape.Expected}");
        return elapsed;
    }

    private static Shape Build(int depth, int width, Insert insert)
    {
        if (depth < 1 || width < 1)
            throw new BenchSetupException($"#13 setup: depth {depth} and width {width} must both be at least 1");
        var tree = new NativeWidgetTree();
        int anchorNode = tree.AllocateNode();
        tree.AppendSlot(AnchorComponent, null, Slot.ForNode(anchorNode));
        int nextComponent = AnchorComponent + 1;

        for (int i = 0; i < width - 1; i++)
        {
            int sibling = nextComponent++;
            tree.AppendSlot(AnchorComponent, anchorNode, Slot.ForComponent(sibling));
            tree.RegisterComponentParent(sibling, AnchorComponent, anchorNode);
            tree.AppendSlot(sibling, null, Slot.ForNode(tree.AllocateNode()));
        }

        int level = nextComponent++;
        tree.AppendSlot(AnchorComponent, anchorNode, Slot.ForComponent(level));
        tree.RegisterComponentParent(level, AnchorComponent, anchorNode);
        if (insert == Insert.Tail)
            tree.AppendSlot(AnchorComponent, anchorNode, Slot.ForNode(tree.AllocateNode()));
        for (int d = 1; d < depth; d++)
        {
            int next = nextComponent++;
            tree.AppendSlot(level, null, Slot.ForNode(tree.AllocateNode()));
            tree.AppendSlot(level, null, Slot.ForComponent(next));
            tree.RegisterComponentParent(next, level, null);
            level = next;
        }
        tree.AppendSlot(level, null, Slot.ForNode(tree.AllocateNode()));
        tree.AppendSlot(level, null, Slot.ForNode(tree.AllocateNode()));

        var shape = insert == Insert.Mid
            ? new Shape(tree, level, 1, width + depth - 1)
            : new Shape(tree, level, 2, width + depth);
        Check(shape, anchorNode, depth, width, insert);
        return shape;
    }

    private static void Check(Shape shape, int anchorNode, int depth, int width, Insert insert)
    {
        NativeWidgetTree tree = shape.Tree;
        int tail = insert == Insert.Tail ? 1 : 0;
        int anchorSlots = tree.GetSlotCount(AnchorComponent, anchorNode);
        if (anchorSlots != width + tail)
            throw new BenchSetupException($"#13 setup: the anchor bucket holds {anchorSlots} slots, expected {width + tail}");

        int levels = 1;
        int current = shape.Bottom;
        while (true)
        {
            if (!tree.TryGetComponentParent(current, out var parent))
                throw new BenchSetupException($"#13 setup: component {current} has no parent record");
            if (parent.ParentNodeId is not null)
            {
                if (parent.ParentComponentId != AnchorComponent || parent.ParentNodeId != anchorNode)
                    throw new BenchSetupException($"#13 setup: the chain ends in ({parent.ParentComponentId}, node {parent.ParentNodeId}), not the anchor");
                break;
            }
            levels++;
            current = parent.ParentComponentId;
            if (levels > depth)
                break;
        }
        if (levels != depth)
            throw new BenchSetupException($"#13 setup: the chain has {levels} levels, expected depth {depth}");

        int views = tree.TranslateToViewIndex(AnchorComponent, anchorNode, int.MaxValue);
        if (views != width + depth + tail)
            throw new BenchSetupException($"#13 setup: the anchor's last slot translates to view index {views}, expected {width + depth + tail}");

        // Which branch HasHostViewsAfter takes at every bucket it visits, replayed with the
        // same public reads it makes: at each bucket, a view after the position returns
        // true there; none, in a root-level bucket, moves up to the slot after the
        // component in its parent. The mid shape must return at the bottom bucket after
        // 1 bucket; the tail shape must find no view in all DEPTH chain buckets and return
        // at the anchor's element bucket, after DEPTH + 1 buckets.
        int visited = ReplayHasHostViewsAfter(tree, shape.Bottom, shape.Slot, out int returnedAt);
        int expectedVisited = insert == Insert.Mid ? 1 : depth + 1;
        int expectedReturnedAt = insert == Insert.Mid ? shape.Bottom : AnchorComponent;
        if (visited != expectedVisited || returnedAt != expectedReturnedAt)
            throw new BenchSetupException(
                $"#13 setup: HasHostViewsAfter visits {visited} buckets and returns true at component {returnedAt}; "
                + $"the {(insert == Insert.Mid ? "mid" : "tail")} shape must visit {expectedVisited} and return at component {expectedReturnedAt}");

        int index = tree.TranslateToHostInsertIndex(shape.Bottom, null, shape.Slot);
        if (index != shape.Expected)
            throw new BenchSetupException($"#13 setup: the insert translates to {index}, expected {shape.Expected}");
    }

    /// <summary>Replays NativeWidgetTree.HasHostViewsAfter's walk through public reads and
    /// returns how many buckets it visits; <paramref name="returnedAt"/> is the component
    /// whose bucket has a view after the position, or -1 when the walk ends without one.</summary>
    private static int ReplayHasHostViewsAfter(NativeWidgetTree tree, int componentId, int slotIndex, out int returnedAt)
    {
        int? nodeId = null;
        int visited = 0;
        while (true)
        {
            visited++;
            int total = tree.TranslateToViewIndex(componentId, nodeId, int.MaxValue);
            int before = tree.TranslateToViewIndex(componentId, nodeId, slotIndex);
            if (total > before)
            {
                returnedAt = componentId;
                return visited;
            }
            if (nodeId is not null || !tree.TryGetComponentParent(componentId, out var parent))
            {
                returnedAt = -1;
                return visited;
            }
            int count = tree.GetSlotCount(parent.ParentComponentId, parent.ParentNodeId);
            int pos = -1;
            for (int i = 0; i < count; i++)
            {
                Slot slot = tree.GetSlotAt(parent.ParentComponentId, parent.ParentNodeId, i);
                if (slot.IsComponent && slot.ComponentId == componentId)
                {
                    pos = i;
                    break;
                }
            }
            if (pos < 0)
            {
                returnedAt = -1;
                return visited;
            }
            componentId = parent.ParentComponentId;
            nodeId = parent.ParentNodeId;
            slotIndex = pos + 1;
        }
    }
}
