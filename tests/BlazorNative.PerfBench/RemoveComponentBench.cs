using System.Diagnostics;
using BlazorNative.Renderer;

namespace BlazorNative.PerfBench;

// ─────────────────────────────────────────────────────────────────────────────
// #12 — the cost of disposing one child component's tree bookkeeping.
//
// WHAT IS TIMED. NativeRenderer.CleanupDisposedComponent makes two NativeWidgetTree
// calls per disposed component:
//   - RemoveComponentSlot: List<Slot>.Remove on the parent container's slot list,
//     linear in the slot's position and in the sibling count. The first/middle/last
//     cases vary this one.
//   - RemoveComponent: since 19.4, a walk over _bucketKeysByComponent, the index of
//     that component's own bucket keys, so its cost is O(the component's own
//     buckets), independent of the tree's total bucket count. Before 19.4 it was
//     _slotLists.Keys.Where(k => k.ComponentId == id).ToList(), linear in EVERY live
//     bucket in the tree, whatever the position. That scan is what the Phase 3.3
//     conclusion ledgered as #12 ("O(total live buckets) per disposal"), and the
//     bucket-count cases exist to show whether it is still there.
// "cleanup" times both calls in the renderer's order, including the parent lookup
// (TryGetComponentParent) the renderer makes first; "slot-remove" times that lookup
// plus RemoveComponentSlot; "bucket-scan" times RemoveComponent alone. Each part
// still runs untimed when it is not the one timed, so every repetition ends in the
// same state.
//
// THE TREE. Parent component 1 owns one element (node 1, a slot in its root
// bucket). That element's bucket holds N component slots, children 2..N+1, each
// registered as a child of (1, node 1), and each child's root bucket holds one
// node slot. So the tree has N+2 buckets, of which RemoveComponent walks only the
// target's own one. The
// realistic-scale cases (ScaleCount.cs) also need the page's total bucket
// count, which is larger than its largest sibling list: for those, component 1's
// root bucket holds a second element whose bucket holds E more component slots,
// each with a one-node root bucket, for N+2+E+1 buckets in all; the case name
// carries the total. Each repetition builds a fresh tree outside the timed region.
//
// SETUP CHECK, before the timed call: the container holds N slots, the tree has
// the stated bucket count and one parent record per child, and the target slot sits at the position the
// case names. AFTER the call: N-1 slots, one bucket and one parent record fewer, the
// target's record gone and its one node purged. A no-op removal, such as one that
// missed the right container, fails the after-check instead of timing nothing.
// ─────────────────────────────────────────────────────────────────────────────

internal static class RemoveComponentBench
{
    public static readonly int[] Sizes = [10, 100, 1000];

    public enum Position { First, Middle, Last }

    public enum Part { Cleanup, SlotRemove, BucketScan }

    private const int ParentComponent = 1;

    private static int s_purged;
    private static readonly Action<int> OnNodePurged = static _ => s_purged++;

    public static string CaseName(Part part, Position position, int n, int buckets)
        => $"{PartName(part)}-{position.ToString().ToLowerInvariant()}" + (buckets == n + 2 ? "" : $"-buckets{buckets}");

    private static string PartName(Part part) => part switch
    {
        Part.Cleanup => "cleanup",
        Part.SlotRemove => "slot-remove",
        _ => "bucket-scan",
    };

    /// <summary>Times one part at <paramref name="n"/> siblings in a tree of
    /// <paramref name="buckets"/> buckets: N+2 for the plain grid, or a realistic total.</summary>
    public static BenchRow Run(Part part, Position position, int n, int buckets)
    {
        int extra = ExtraComponents(n, buckets);
        for (int i = 0; i < Reps.WarmUp; i++)
            Once(part, position, n, extra);
        var samples = new double[Reps.Scan];
        for (int i = 0; i < samples.Length; i++)
            samples[i] = Stats.TicksToNs(Once(part, position, n, extra));
        return new BenchRow("#12", CaseName(part, position, n, buckets), n, "ns", Stats.Compute(samples), samples.Length,
            $"{n} siblings in a tree of {buckets} buckets; {Describe(part)}");
    }

    /// <summary>How many extra components a total of <paramref name="buckets"/> needs: none
    /// for N+2, else E with N+2+E+1 = buckets (the second element's bucket is the +1).</summary>
    private static int ExtraComponents(int n, int buckets)
    {
        if (buckets == n + 2)
            return 0;
        int extra = buckets - (n + 3);
        if (extra < 1)
            throw new BenchSetupException($"#12 setup: {buckets} buckets cannot hold {n} siblings (need N + 2 = {n + 2}, or at least N + 4 = {n + 4})");
        return extra;
    }

    private static string Describe(Part part) => part switch
    {
        Part.Cleanup => "lookup + RemoveComponentSlot + RemoveComponent, as CleanupDisposedComponent calls them",
        Part.SlotRemove => "lookup + RemoveComponentSlot: TryGetComponentParent, then List.Remove on the parent's slot list",
        _ => "RemoveComponent alone: the walk over the component's own bucket keys",
    };

    /// <summary>One repetition: build, check, time the part, check the result.</summary>
    private static long Once(Part part, Position position, int n, int extra)
    {
        (NativeWidgetTree tree, int container, int target) = Build(position, n, extra);
        s_purged = 0;
        long elapsed;
        switch (part)
        {
            case Part.Cleanup:
            {
                long t0 = Stopwatch.GetTimestamp();
                if (tree.TryGetComponentParent(target, out var parent))
                    tree.RemoveComponentSlot(parent.ParentComponentId, parent.ParentNodeId, target);
                tree.RemoveComponent(target, OnNodePurged);
                elapsed = Stopwatch.GetTimestamp() - t0;
                break;
            }
            case Part.SlotRemove:
            {
                long t0 = Stopwatch.GetTimestamp();
                if (tree.TryGetComponentParent(target, out var parent))
                    tree.RemoveComponentSlot(parent.ParentComponentId, parent.ParentNodeId, target);
                elapsed = Stopwatch.GetTimestamp() - t0;
                tree.RemoveComponent(target, OnNodePurged);
                break;
            }
            default:
            {
                if (tree.TryGetComponentParent(target, out var parent))
                    tree.RemoveComponentSlot(parent.ParentComponentId, parent.ParentNodeId, target);
                long t0 = Stopwatch.GetTimestamp();
                tree.RemoveComponent(target, OnNodePurged);
                elapsed = Stopwatch.GetTimestamp() - t0;
                break;
            }
        }
        CheckAfter(tree, container, target, n, extra);
        return elapsed;
    }

    private static (NativeWidgetTree Tree, int Container, int Target) Build(Position position, int n, int extra)
    {
        var tree = new NativeWidgetTree();
        int container = tree.AllocateNode();
        tree.AppendSlot(ParentComponent, null, Slot.ForNode(container));
        for (int i = 0; i < n; i++)
        {
            int child = ParentComponent + 1 + i;
            tree.AppendSlot(ParentComponent, container, Slot.ForComponent(child));
            tree.RegisterComponentParent(child, ParentComponent, container);
            tree.AppendSlot(child, null, Slot.ForNode(tree.AllocateNode()));
        }
        if (extra > 0)
        {
            int other = tree.AllocateNode();
            tree.AppendSlot(ParentComponent, null, Slot.ForNode(other));
            for (int i = 0; i < extra; i++)
            {
                int component = ParentComponent + 1 + n + i;
                tree.AppendSlot(ParentComponent, other, Slot.ForComponent(component));
                tree.RegisterComponentParent(component, ParentComponent, other);
                tree.AppendSlot(component, null, Slot.ForNode(tree.AllocateNode()));
            }
        }
        int index = position switch
        {
            Position.First => 0,
            Position.Middle => n / 2,
            _ => n - 1,
        };
        int target = ParentComponent + 1 + index;
        CheckBefore(tree, container, index, target, n, extra);
        return (tree, container, target);
    }

    private static int Buckets(int n, int extra) => extra == 0 ? n + 2 : n + 3 + extra;

    private static void CheckBefore(NativeWidgetTree tree, int container, int index, int target, int n, int extra)
    {
        int slots = tree.GetSlotCount(ParentComponent, container);
        if (slots != n)
            throw new BenchSetupException($"#12 setup: the parent container holds {slots} slots, expected N = {n}");
        if (tree.SlotListCount != Buckets(n, extra))
            throw new BenchSetupException($"#12 setup: the tree has {tree.SlotListCount} buckets, expected {Buckets(n, extra)}");
        if (tree.ComponentParentCount != n + extra)
            throw new BenchSetupException($"#12 setup: the tree has {tree.ComponentParentCount} parent records, expected {n + extra}");
        Slot at = tree.GetSlotAt(ParentComponent, container, index);
        if (at != Slot.ForComponent(target))
            throw new BenchSetupException($"#12 setup: slot {index} is {at}, expected Component({target})");
        if (!tree.TryGetComponentParent(target, out var parent)
            || parent.ParentComponentId != ParentComponent || parent.ParentNodeId != container)
            throw new BenchSetupException($"#12 setup: component {target} is not registered under ({ParentComponent}, node {container})");
    }

    private static void CheckAfter(NativeWidgetTree tree, int container, int target, int n, int extra)
    {
        int slots = tree.GetSlotCount(ParentComponent, container);
        if (slots != n - 1)
            throw new BenchSetupException($"#12 after the removal: the container holds {slots} slots, expected N - 1 = {n - 1}");
        if (tree.SlotListCount != Buckets(n, extra) - 1)
            throw new BenchSetupException($"#12 after the removal: the tree has {tree.SlotListCount} buckets, expected {Buckets(n, extra) - 1}");
        if (tree.ComponentParentCount != n + extra - 1 || tree.TryGetComponentParent(target, out _))
            throw new BenchSetupException($"#12 after the removal: component {target}'s parent record is still there");
        if (s_purged != 1)
            throw new BenchSetupException($"#12 after the removal: {s_purged} nodes were purged, expected the target's 1");
    }
}
