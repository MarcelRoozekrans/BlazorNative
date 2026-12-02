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
//
// DOES NOT COVER:
//   - the ContractWarning fallback for a component whose slot is gone from its
//     recorded parent; no generated tree trims a slot;
//   - generated trees past depth 30 or width 50; only the two chain facts go deeper;
//   - the cost of a mid-list insert, which still counts the views before it.
// ─────────────────────────────────────────────────────────────────────────────

public sealed class HostInsertIndexEquivalenceTests
{
    private static readonly int? Root = null;

    // Generator mix, per slot of a component root bucket (parentNodeId null):
    //   0-9   markup slot
    //   10-19 empty component (registered child that owns no slots)
    //   20-59 node slot; 25% of these also get a child ELEMENT bucket (see
    //         Fill with a node container), once budget remains
    //   60-99 component; it descends while the per-tree budget lasts, with
    //         probability 40%, otherwise it stays EMPTY. So the real empty
    //         rate is the 10% above plus the non-descending components:
    //         60% of the 40% component slots, which is 24%. That is about a
    //         third of all slots while the budget lasts, and higher after,
    //         because every later component then stays empty.
    // One slot of every root bucket below maxDepth is forced to be a component
    // that always descends, whatever is left of the budget, so the chain
    // reaches the drawn depth (1 to 30). The budget only limits the side
    // branches and the width, never the chain.
    private sealed class Gen
    {
        public required Random Rng;
        public required NativeWidgetTree Tree;
        public int MaxDepth;
        public int NextComponent = 2;
        public int NextNode = 1;
        public int Budget = 400;
        public readonly List<(int Component, int? Node)> Buckets = new() { (1, null) };
        public int ElementBuckets;
    }

    private static int NewChild(Gen g, int parent, int? container)
    {
        var child = g.NextComponent++;
        g.Buckets.Add((child, null));
        g.Tree.RegisterComponentParent(child, parent, container);
        g.Tree.AppendSlot(parent, container, Slot.ForComponent(child));
        return child;
    }

    // Fills bucket (id, container); container null = component root level.
    private static void Fill(Gen g, int id, int? container, int depth)
    {
        var width = Math.Min(g.Rng.Next(1, container is null ? 51 : 9), Math.Max(1, g.Budget));
        g.Budget -= width;
        var forced = container is null && depth < g.MaxDepth ? g.Rng.Next(width) : -1;
        for (var i = 0; i < width; i++)
        {
            if (i == forced)
            {
                Fill(g, NewChild(g, id, container), null, depth + 1);
                continue;
            }
            var roll = g.Rng.Next(100);
            if (roll < 10)
            {
                g.Tree.AppendSlot(id, container, Slot.ForMarkup());
            }
            else if (roll < 20)
            {
                NewChild(g, id, container); // empty component
            }
            else if (roll < 60 || depth >= g.MaxDepth)
            {
                var node = g.NextNode++;
                g.Tree.AppendSlot(id, container, Slot.ForNode(node));
                if (g.Budget > 0 && g.Rng.Next(100) < 25)
                {
                    g.Buckets.Add((id, node));
                    g.ElementBuckets++;
                    Fill(g, id, node, depth);
                }
            }
            else
            {
                var child = NewChild(g, id, container);
                if (g.Budget > 0 && g.Rng.Next(100) < 40)
                    Fill(g, child, null, depth + 1);
            }
        }
    }

    [Fact]
    public void Translate_MatchesFrozenReference_OverGeneratedTrees()
    {
        const int Seed = 1904;
        var rng = new Random(Seed);
        var elementBuckets = 0;
        for (var t = 0; t < 500; t++)
        {
            var g = new Gen { Rng = rng, Tree = new NativeWidgetTree(), MaxDepth = rng.Next(1, 31) };
            Fill(g, 1, null, 1);
            elementBuckets += g.ElementBuckets;

            foreach (var (c, node) in g.Buckets)
            {
                var count = g.Tree.GetSlotCount(c, node);
                for (var s = 0; s <= count; s++)
                {
                    var expected = ReferenceHostInsertIndex.Translate(g.Tree, c, node, s);
                    var actual = g.Tree.TranslateToHostInsertIndex(c, node, s);
                    Assert.True(expected == actual,
                        $"seed {Seed}, tree {t}, component {c}, container {node?.ToString() ?? "root"}, slotIndex {s}: expected {expected}, got {actual}");
                }
            }
        }
        // The element-bucket stop must really be exercised.
        Assert.True(elementBuckets > 500, $"only {elementBuckets} element buckets generated");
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
    public void TailInsert_BeforeANoneSlot_MatchesTheReference()
    {
        // The reference counts every kind but Component and Markup as one view, so a
        // SlotKind.None slot, default(Slot), is a later view to it. First the root
        // bucket of component 1 alone: [node 1][none].
        var tree = new NativeWidgetTree();
        tree.AppendSlot(1, Root, Slot.ForNode(1));
        tree.AppendSlot(1, Root, default);
        Assert.Equal(1, ReferenceHostInsertIndex.Translate(tree, 1, Root, 1));
        Assert.Equal(1, tree.TranslateToHostInsertIndex(1, Root, 1));

        // Then through HasAnyRootView: component 1 becomes [node 1][none][component 3]
        // [markup], and component 3 holds only [none]. An insert at 2, before
        // component 3, is not an append.
        tree.RegisterComponentParent(3, 1, Root);
        tree.AppendSlot(1, Root, Slot.ForComponent(3));
        tree.AppendSlot(3, Root, default);
        tree.AppendSlot(1, Root, Slot.ForMarkup());
        Assert.Equal(2, ReferenceHostInsertIndex.Translate(tree, 1, Root, 2));
        Assert.Equal(2, tree.TranslateToHostInsertIndex(1, Root, 2));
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

    [Fact]
    public void TailInsert_WithEmptyComponentChainsAfterEachLevel_StaysLinear()
    {
        // Component d holds [component d + 1][empty-chain head]. The head is
        // the top of K nested empty components, each holding one component
        // slot, so HasAnyRootView has to descend K - 1 slots to find nothing.
        // Per level the scan examines 1 slot (the head) plus K - 1 inside the
        // chain: K slots. The climb passes 99 levels, so the total is
        // 99 * K = 495 for K = 5. The bound allows one extra slot per level
        // (99 * (K + 1) = 594). The old total > before form expanded every
        // later subtree at every level, which is quadratic.
        var tree = new NativeWidgetTree();
        const int Depth = 100, K = 5;
        var next = Depth + 1;
        for (var d = 1; d < Depth; d++)
        {
            tree.RegisterComponentParent(d + 1, d, Root);
            tree.AppendSlot(d, Root, Slot.ForComponent(d + 1));
            var parent = d;
            for (var k = 0; k < K; k++)
            {
                var empty = next++;
                tree.RegisterComponentParent(empty, parent, Root);
                tree.AppendSlot(parent, Root, Slot.ForComponent(empty));
                parent = empty;
            }
        }
        tree.AppendSlot(Depth, Root, Slot.ForNode(1));

        tree.SlotsVisitedForTests = 0;
        var index = tree.TranslateToHostInsertIndex(Depth, Root, 1);

        Assert.Equal(-1, index);
        Assert.Equal(-1, ReferenceHostInsertIndex.Translate(tree, Depth, Root, 1));
        Assert.True(tree.SlotsVisitedForTests <= 99 * (K + 1),
            $"tail insert visited {tree.SlotsVisitedForTests} slots, bound {99 * (K + 1)}");
    }
}
