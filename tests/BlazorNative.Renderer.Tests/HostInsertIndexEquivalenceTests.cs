using Xunit;

namespace BlazorNative.Renderer.Tests;

// ─────────────────────────────────────────────────────────────────────────────
// HostInsertIndexEquivalenceTests — phase 19.4, #13.
//
// The tail-insert check in TranslateToHostInsertIndex used to expand every
// later subtree to learn whether any host view follows. It now stops at the
// first later view. These tests pin that the result is identical to the frozen
// reference for every generated tree, that empty components never count as a
// later view, and that the work is linear in depth.
// ─────────────────────────────────────────────────────────────────────────────

public sealed class HostInsertIndexEquivalenceTests
{
    private static readonly int? Root = null;

    // Fills component `id`'s root bucket and, recursively, its child components.
    private static void Build(NativeWidgetTree tree, Random rng, int id, int depth, int maxDepth,
        ref int nextComponent, ref int nextNode, ref int budget, List<int> components)
    {
        var width = Math.Min(rng.Next(1, 51), Math.Max(1, budget));
        budget -= width;
        var chained = false;
        for (var i = 0; i < width; i++)
        {
            var roll = rng.Next(100);
            if (roll < 10)
            {
                tree.AppendSlot(id, Root, Slot.ForMarkup());
            }
            else if (roll < 20)
            {
                // Empty component: registered as a child, owns no slots at all.
                var empty = nextComponent++;
                components.Add(empty);
                tree.RegisterComponentParent(empty, id, Root);
                tree.AppendSlot(id, Root, Slot.ForComponent(empty));
            }
            else if (roll < 60 || depth >= maxDepth)
            {
                tree.AppendSlot(id, Root, Slot.ForNode(nextNode++));
            }
            else
            {
                var child = nextComponent++;
                components.Add(child);
                tree.RegisterComponentParent(child, id, Root);
                tree.AppendSlot(id, Root, Slot.ForComponent(child));
                // The first child of each bucket always descends, so the tree
                // reaches maxDepth; the rest descend only while the per-tree
                // slot budget lasts, which keeps wide trees from exploding.
                if (!chained || (budget > 0 && rng.Next(100) < 15))
                {
                    chained = true;
                    Build(tree, rng, child, depth + 1, maxDepth, ref nextComponent, ref nextNode, ref budget, components);
                }
            }
        }
    }

    [Fact]
    public void Translate_MatchesFrozenReference_OverGeneratedTrees()
    {
        const int Seed = 1904;
        var rng = new Random(Seed);
        for (var t = 0; t < 500; t++)
        {
            var tree = new NativeWidgetTree();
            var maxDepth = rng.Next(1, 31);
            int nextComponent = 2, nextNode = 1;
            var components = new List<int> { 1 };
            var budget = 400;
            Build(tree, rng, 1, 1, maxDepth, ref nextComponent, ref nextNode, ref budget, components);

            foreach (var c in components)
            {
                var count = tree.GetSlotCount(c, Root);
                for (var s = 0; s <= count; s++)
                {
                    var expected = ReferenceHostInsertIndex.Translate(tree, c, Root, s);
                    var actual = tree.TranslateToHostInsertIndex(c, Root, s);
                    Assert.True(expected == actual,
                        $"seed {Seed}, tree {t}, component {c}, slotIndex {s}: expected {expected}, got {actual}");
                }
            }
        }
    }

    [Fact]
    public void TailInsert_BeforeOnlyEmptyComponents_IsHostAppend()
    {
        // Root component 1: [node 1][component 2 (empty)][component 3 (empty)].
        var tree = new NativeWidgetTree();
        tree.AppendSlot(1, Root, Slot.ForNode(1));
        tree.RegisterComponentParent(2, 1, Root);
        tree.RegisterComponentParent(3, 1, Root);
        tree.AppendSlot(1, Root, Slot.ForComponent(2));
        tree.AppendSlot(1, Root, Slot.ForComponent(3));

        // Insert at position 1: only empty components follow, so it is an append.
        Assert.Equal(-1, tree.TranslateToHostInsertIndex(1, Root, 1));
        Assert.Equal(-1, ReferenceHostInsertIndex.Translate(tree, 1, Root, 1));

        // The same through a nested bucket: component 2 gets a view, then the
        // empty component 3 follows its parent slot.
        tree.AppendSlot(2, Root, Slot.ForNode(2));
        Assert.Equal(-1, tree.TranslateToHostInsertIndex(2, Root, 1));
        Assert.Equal(-1, ReferenceHostInsertIndex.Translate(tree, 2, Root, 1));
    }

    [Fact]
    public void TailInsert_AtDepth100_VisitsLinearlyManySlots()
    {
        // Width-1 chain: component d holds one component slot for d + 1, and
        // component 100 holds one node. Every level's later slots are empty.
        var tree = new NativeWidgetTree();
        const int Depth = 100;
        for (var d = 1; d < Depth; d++)
        {
            tree.RegisterComponentParent(d + 1, d, Root);
            tree.AppendSlot(d, Root, Slot.ForComponent(d + 1));
        }
        tree.AppendSlot(Depth, Root, Slot.ForNode(1));

        tree.SlotsVisitedForTests = 0;
        var index = tree.TranslateToHostInsertIndex(Depth, Root, 1);

        Assert.Equal(-1, index);
        Assert.True(tree.SlotsVisitedForTests <= 1000,
            $"tail insert visited {tree.SlotsVisitedForTests} slots at depth {Depth}");
    }
}
