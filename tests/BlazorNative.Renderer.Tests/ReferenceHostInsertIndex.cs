namespace BlazorNative.Renderer.Tests;

// ─────────────────────────────────────────────────────────────────────────────
// ReferenceHostInsertIndex — FROZEN from the phase 19.4 base commit 3bb53b70.
// It is the quadratic host-insert translation, rewritten only against the
// tree's public read API. NEVER edit it to match the product: it is the
// oracle HostInsertIndexEquivalenceTests compares the product against.
// ContractWarning is left out; its two fallbacks return the same values
// here: -1 for the append check and 0 for the base offset.
// ─────────────────────────────────────────────────────────────────────────────

internal static class ReferenceHostInsertIndex
{
    public static int Translate(NativeWidgetTree tree, int componentId, int? parentNodeId, int slotIndex)
    {
        if (!HasHostViewsAfter(tree, componentId, parentNodeId, slotIndex))
            return -1;
        return HostBaseOffset(tree, componentId, parentNodeId)
             + ViewIndex(tree, componentId, parentNodeId, slotIndex);
    }

    private static int ViewIndex(NativeWidgetTree tree, int componentId, int? parentNodeId, int slotIndex)
    {
        var count = tree.GetSlotCount(componentId, parentNodeId);
        var viewIndex = 0;
        var upTo = Math.Min(slotIndex, count);
        for (var i = 0; i < upTo; i++)
        {
            var slot = tree.GetSlotAt(componentId, parentNodeId, i);
            viewIndex += slot.Kind switch
            {
                SlotKind.Component => RootViewCount(tree, slot.ComponentId),
                SlotKind.Markup => 0,
                _ => 1,
            };
        }
        return viewIndex;
    }

    private static int RootViewCount(NativeWidgetTree tree, int componentId)
        => ViewIndex(tree, componentId, null, int.MaxValue);

    private static bool HasHostViewsAfter(NativeWidgetTree tree, int componentId, int? parentNodeId, int slotIndex)
    {
        var total = ViewIndex(tree, componentId, parentNodeId, int.MaxValue);
        var before = ViewIndex(tree, componentId, parentNodeId, slotIndex);
        if (total > before)
            return true;
        if (parentNodeId is not null)
            return false;
        if (!tree.TryGetComponentParent(componentId, out var parent))
            return false;
        var slotPos = IndexOfComponentSlot(tree, parent.ParentComponentId, parent.ParentNodeId, componentId);
        if (slotPos < 0)
            return false;
        return HasHostViewsAfter(tree, parent.ParentComponentId, parent.ParentNodeId, slotPos + 1);
    }

    private static int HostBaseOffset(NativeWidgetTree tree, int componentId, int? parentNodeId)
    {
        if (parentNodeId is not null)
            return 0;
        if (!tree.TryGetComponentParent(componentId, out var parent))
            return 0;
        var slotPos = IndexOfComponentSlot(tree, parent.ParentComponentId, parent.ParentNodeId, componentId);
        if (slotPos < 0)
            return 0;
        return HostBaseOffset(tree, parent.ParentComponentId, parent.ParentNodeId)
             + ViewIndex(tree, parent.ParentComponentId, parent.ParentNodeId, slotPos);
    }

    private static int IndexOfComponentSlot(NativeWidgetTree tree, int componentId, int? parentNodeId, int childComponentId)
    {
        var count = tree.GetSlotCount(componentId, parentNodeId);
        for (var i = 0; i < count; i++)
        {
            var slot = tree.GetSlotAt(componentId, parentNodeId, i);
            if (slot.IsComponent && slot.ComponentId == childComponentId)
                return i;
        }
        return -1;
    }
}
