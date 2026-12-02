using Xunit;

namespace BlazorNative.Renderer.Tests;

// ─────────────────────────────────────────────────────────────────────────────
// ComponentBucketIndexTests — phase 19.4, #12.
//
// NativeWidgetTree.RemoveComponent used to scan every live slot bucket in the
// tree to find the disposed component's own. The tree now keeps a
// componentId → bucket-key index, so removal touches only the component's own
// buckets. These tests pin that cost, the unchanged observable behaviour
// (same buckets dropped, same node ids reported) and that the index never
// drifts from the real bucket dictionary.
//
// DOES NOT COVER:
//   - the renderer's disposal passes that call RemoveComponent; these facts drive
//     NativeWidgetTree directly;
//   - the order in which onNodePurged fires across buckets. It is set order now and
//     was dictionary order before; the facts compare the purged ids as a set.
// ─────────────────────────────────────────────────────────────────────────────

public sealed class ComponentBucketIndexTests
{
    private static readonly int? Root = null;

    [Fact]
    public void RemoveComponent_VisitsOnlyItsOwnBuckets()
    {
        var tree = new NativeWidgetTree();
        for (int c = 0; c < 1000; c++)
        {
            tree.AppendSlot(c, Root, Slot.ForNode(c * 10 + 1));
            tree.AppendSlot(c, c * 10 + 1, Slot.ForNode(c * 10 + 2));
        }
        const int Target = 5000;
        tree.AppendSlot(Target, Root, Slot.ForNode(900001));
        tree.AppendSlot(Target, 900001, Slot.ForNode(900002));
        tree.AppendSlot(Target, 900002, Slot.ForNode(900003));
        Assert.Equal(2003, tree.SlotListCount);

        tree.RemoveComponent(Target);

        Assert.Equal(3, tree.LastRemoveBucketsVisitedForTests);
        Assert.Equal(2000, tree.SlotListCount);
        Assert.True(tree.BucketIndexMatchesSlotListsForTests());
    }

    [Fact]
    public void RemoveComponent_DropsExactlyItsBuckets_AndReportsItsNodeSlots()
    {
        var tree = new NativeWidgetTree();
        tree.AppendSlot(1, Root, Slot.ForNode(1));
        tree.AppendSlot(1, 1, Slot.ForNode(2));
        tree.AppendSlot(1, 1, Slot.ForNode(3));
        tree.AppendSlot(2, Root, Slot.ForNode(9));
        Assert.Equal(3, tree.SlotListCount);

        var purged = new HashSet<int>();
        tree.RemoveComponent(1, id => purged.Add(id));

        Assert.Equal(new HashSet<int> { 1, 2, 3 }, purged);
        Assert.Equal(1, tree.SlotListCount);
        Assert.Equal(1, tree.GetSlotCount(2, Root));
        Assert.Equal(0, tree.GetSlotCount(1, Root));
        Assert.Equal(0, tree.GetSlotCount(1, 1));
        Assert.True(tree.BucketIndexMatchesSlotListsForTests());
    }

    [Fact]
    public void Index_AfterPurgeNodeSubtree_ThenRemoveComponent_IsConsistent()
    {
        var tree = new NativeWidgetTree();
        tree.AppendSlot(1, Root, Slot.ForNode(1));
        tree.AppendSlot(1, 1, Slot.ForNode(2));
        tree.AppendSlot(1, 2, Slot.ForNode(3));

        tree.PurgeNodeSubtree(1, 1);
        Assert.Equal(1, tree.SlotListCount);
        Assert.True(tree.BucketIndexMatchesSlotListsForTests());

        var purged = new HashSet<int>();
        tree.RemoveComponent(1, id => purged.Add(id));

        Assert.Equal(new HashSet<int> { 1 }, purged);
        Assert.Equal(0, tree.SlotListCount);
        Assert.True(tree.BucketIndexMatchesSlotListsForTests());
    }

    [Fact]
    public void Index_AfterClear_IsEmptyAndRebuilds()
    {
        var tree = new NativeWidgetTree();
        tree.AppendSlot(1, Root, Slot.ForNode(1));
        tree.AppendSlot(1, 1, Slot.ForNode(2));

        tree.Clear();
        Assert.Equal(0, tree.SlotListCount);
        Assert.True(tree.BucketIndexMatchesSlotListsForTests());

        tree.AppendSlot(1, Root, Slot.ForNode(1));
        tree.AppendSlot(1, 1, Slot.ForNode(2));
        Assert.Equal(2, tree.SlotListCount);
        Assert.True(tree.BucketIndexMatchesSlotListsForTests());

        tree.RemoveComponent(1);
        Assert.Equal(0, tree.SlotListCount);
        Assert.Equal(2, tree.LastRemoveBucketsVisitedForTests);
    }

    [Fact]
    public void Index_TracksEveryCreationPath()
    {
        var tree = new NativeWidgetTree();

        tree.AppendSlot(1, Root, Slot.ForNode(1));
        Assert.True(tree.BucketIndexMatchesSlotListsForTests());

        tree.InsertSlotAt(1, Root, 0, Slot.ForNode(2));
        Assert.True(tree.BucketIndexMatchesSlotListsForTests());

        tree.InsertSlotAt(1, 1, 0, Slot.ForNode(3));          // new element bucket via insert-at
        Assert.True(tree.BucketIndexMatchesSlotListsForTests());

        tree.RegisterComponentParent(7, 1, Root);             // nested component
        tree.AppendSlot(1, Root, Slot.ForComponent(7));
        tree.AppendSlot(7, Root, Slot.ForNode(4));
        Assert.True(tree.BucketIndexMatchesSlotListsForTests());

        tree.AppendSlot(7, 4, Slot.ForNode(5));               // element bucket under the nested component
        Assert.True(tree.BucketIndexMatchesSlotListsForTests());
        Assert.Equal(4, tree.SlotListCount);

        tree.RemoveComponent(7);
        Assert.Equal(2, tree.SlotListCount);
        Assert.True(tree.BucketIndexMatchesSlotListsForTests());
    }
}
