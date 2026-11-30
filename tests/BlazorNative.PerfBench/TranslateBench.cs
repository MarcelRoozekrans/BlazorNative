using System.Diagnostics;
using BlazorNative.Renderer;

namespace BlazorNative.PerfBench;

// ─────────────────────────────────────────────────────────────────────────────
// #13 — the host insert-index translation behind one insert patch.
//
// WHAT IS TIMED. For a mid-list insert, NativeRenderer.ProcessFrame calls
// NativeWidgetTree.TranslateToHostInsertIndex once per CreateNodePatch. That runs
// HasHostViewsAfter (TranslateToViewIndex twice), then HostBaseOffset, which
// recomputes the component's start offset by walking the component-slot chain up
// to the nearest element bucket: at every level IndexOfComponentSlot (a linear
// List.IndexOf) and TranslateToViewIndex over the slots before the component, which
// expands every component slot through RootViewCount. Nothing is memoised, so each
// patch pays the whole walk again. That recompute is #13, as the Phase 3.3
// conclusion ledgered it ("O(subtree slots) per mid-list insert").
//
// THE TREE. Anchor component 1 owns one element (node 1); that element's bucket is
// the anchor, where HostBaseOffset stops. In it sit WIDTH component slots: WIDTH-1
// siblings, each owning one root view, then the chain head. The chain has DEPTH
// components: each level above the bottom holds one node slot and then the next
// level's component slot in its root bucket, so each level adds one view to the
// offset. The bottom holds two node slots, and the insert goes between them, at
// slot 1, so it is a real mid-list insert and never the append shortcut (-1).
// The two series are depth 10/100/1000 at width 1 and width 10/100/1000 at depth 1,
// not their cross product. The tree is read-only under the timed call, so one tree
// serves every repetition.
//
// SETUP CHECK, before timing: the anchor holds WIDTH slots; the parent records from
// the bottom reach the anchor in exactly DEPTH levels; the anchor's full view count,
// TranslateToViewIndex of its last slot, is WIDTH + DEPTH; and the insert translates
// to WIDTH + DEPTH - 1. Every timed call's result is compared with that figure too.
//
// PER FRAME. PerfProbe's click frame is 51 patches (PerfProbe.RowCount + 1), so the
// frame rows time 51 back-to-back translations of the same insert in one timed
// region. That frame is 51 ReplaceText patches, which never translate an index, so
// the per-frame figure is the cost IF every patch of a frame that size were a
// mid-list insert at this shape, an upper bound for the shape, not the click's cost.
// ─────────────────────────────────────────────────────────────────────────────

internal static class TranslateBench
{
    public static readonly int[] Sizes = [10, 100, 1000];

    /// <summary>PerfProbe's patches per click frame: 50 rows plus the count label.</summary>
    public const int FrameSize = 51;

    private const int AnchorComponent = 1;

    private sealed record Shape(NativeWidgetTree Tree, int Bottom, int Expected);

    public static BenchRow RunPerPatch(int depth, int width)
    {
        Shape shape = Build(depth, width);
        for (int i = 0; i < Reps.WarmUp; i++)
            Time(shape, 1);
        var samples = new double[Reps.Scan];
        for (int i = 0; i < samples.Length; i++)
            samples[i] = Stats.TicksToNs(Time(shape, 1));
        return new BenchRow("#13", CaseName("patch", depth, width), depth == 1 ? width : depth, "ns",
            Stats.Compute(samples), samples.Length, $"depth {depth}, width {width}; one TranslateToHostInsertIndex");
    }

    public static BenchRow RunPerFrame(int depth, int width)
    {
        Shape shape = Build(depth, width);
        for (int i = 0; i < Reps.WarmUp; i++)
            Time(shape, FrameSize);
        var samples = new double[Reps.Scan];
        for (int i = 0; i < samples.Length; i++)
            samples[i] = Stats.TicksToNs(Time(shape, FrameSize)) / 1000.0;
        return new BenchRow("#13", CaseName("frame", depth, width), depth == 1 ? width : depth, "us",
            Stats.Compute(samples), samples.Length,
            $"depth {depth}, width {width}; {FrameSize} translations in one timed region");
    }

    /// <summary>"depth-patch" for the depth series, "width-patch" for the width series.
    /// Depth 1 at width 1 is not a case, so the series is never ambiguous.</summary>
    private static string CaseName(string what, int depth, int width)
        => (width == 1 ? "depth" : "width") + "-" + what;

    private static long Time(Shape shape, int calls)
    {
        int last = 0;
        long t0 = Stopwatch.GetTimestamp();
        for (int i = 0; i < calls; i++)
            last = shape.Tree.TranslateToHostInsertIndex(shape.Bottom, null, 1);
        long elapsed = Stopwatch.GetTimestamp() - t0;
        if (last != shape.Expected)
            throw new BenchSetupException($"#13: the insert translated to {last}, expected {shape.Expected}");
        return elapsed;
    }

    private static Shape Build(int depth, int width)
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

        var shape = new Shape(tree, level, width + depth - 1);
        Check(shape, anchorNode, depth, width);
        return shape;
    }

    private static void Check(Shape shape, int anchorNode, int depth, int width)
    {
        NativeWidgetTree tree = shape.Tree;
        int anchorSlots = tree.GetSlotCount(AnchorComponent, anchorNode);
        if (anchorSlots != width)
            throw new BenchSetupException($"#13 setup: the anchor bucket holds {anchorSlots} slots, expected width {width}");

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
        if (views != width + depth)
            throw new BenchSetupException($"#13 setup: the anchor's last slot translates to view index {views}, expected width + depth = {width + depth}");

        int index = tree.TranslateToHostInsertIndex(shape.Bottom, null, 1);
        if (index != shape.Expected)
            throw new BenchSetupException($"#13 setup: the insert translates to {index}, expected width + depth - 1 = {shape.Expected}");
    }
}
