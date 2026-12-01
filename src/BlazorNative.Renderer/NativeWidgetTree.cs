namespace BlazorNative.Renderer;

// ─────────────────────────────────────────────────────────────────────────────
// NativeWidgetTree
//
// Maintains the mapping between Blazor's internal component/frame identifiers
// and our native node IDs. This is the authoritative source of truth for
// which native widget corresponds to which Blazor render tree frame.
//
// Thread safety: none — mutated only from the renderer's single-threaded
// dispatcher (all render batches arrive there), so no locking is needed.
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>Discriminates the two things a slot-list entry can be.</summary>
internal enum SlotKind : byte
{
    /// <summary>default(Slot) — "no slot here" (out-of-range lookups).</summary>
    None = 0,
    /// <summary>A real native view, identified by NodeId.</summary>
    Node,
    /// <summary>A child component occupying a sibling position but owning
    /// no view of its own, identified by ComponentId.</summary>
    Component,
    /// <summary>A Markup frame (Phase 7.0 — the Razor compiler emits these
    /// for inter-element whitespace): occupies a sibling position so Blazor's
    /// diff SiblingIndex stays aligned, owns no view and contributes nothing
    /// to host insert-index translation. No id.</summary>
    Markup,
}

/// <summary>One entry in a slot list: a node slot XOR a component slot
/// (Phase 3.3 design §1). Accessing the wrong id property throws — the ids
/// live in different id spaces and silently conflating them is exactly the
/// class of bug the slot model exists to kill.</summary>
internal readonly record struct Slot
{
    private readonly int _id;
    public SlotKind Kind { get; }

    private Slot(SlotKind kind, int id) { Kind = kind; _id = id; }

    public static Slot ForNode(int nodeId) => new(SlotKind.Node, nodeId);
    public static Slot ForComponent(int componentId) => new(SlotKind.Component, componentId);
    public static Slot ForMarkup() => new(SlotKind.Markup, 0);

    public bool IsNode => Kind == SlotKind.Node;
    public bool IsComponent => Kind == SlotKind.Component;
    public bool IsNone => Kind == SlotKind.None;

    public int NodeId => IsNode
        ? _id
        : throw new InvalidOperationException($"Slot is {Kind}, not a node slot.");

    public int ComponentId => IsComponent
        ? _id
        : throw new InvalidOperationException($"Slot is {Kind}, not a component slot.");

    public override string ToString() => Kind switch
    {
        SlotKind.Node => $"Node({_id})",
        SlotKind.Component => $"Component({_id})",
        SlotKind.Markup => "Markup",
        _ => "None",
    };
}

internal sealed class NativeWidgetTree
{
    private int _nextNodeId = 1;

    // ── Slot lists (Phase 3.3 §1) ─────────────────────────────────────────────
    //
    // Per container, the ordered slot list mirroring Blazor's sibling numbering
    // EXACTLY: node slots (real views) and component slots (a child component's
    // marker — occupies a sibling position, owns no view). Key -1 per component
    // = the component's root level (root-level slots have no parent node).
    //
    // Replaces the Phase 3.2 append-only _childOrderMap (List<int> of node ids,
    // no component entries). Fixed in 3.3 Tasks 2-3: (a) PrependFrame inserts
    // at the edit's SiblingIndex and RemoveFrame trims; (b) component frames
    // occupy a component slot (interleaved children no longer offset later
    // cursor indices; StepIn into a component slot descends into its root
    // list); (c) SetAttribute resolves through the cursor — the batch-relative
    // (componentId, frameIndex) sibling map is DELETED. Remaining carryovers:
    //  (d) PrependFrame under a poisoned cursor is DROPPED (explicit guard in
    //      NativeRenderer); with a-c fixed a poisoned cursor is a genuine bug
    //      and reports through strict mode — Task 6.
    // Fixed in Task 5 (carryover e): on* RemoveAttribute emits
    // DetachEventPatch(nodeId, handlerId, eventName) via the renderer's
    // event-handler registry (see NativeRenderer._eventHandlers).
    // Fixed in Task 4 (DoD #10): CreateNodePatch.InsertIndex carries the host
    // insert position (TranslateToHostInsertIndex below); AppendChildPatch is
    // deleted.
    // FIXED 2026-07-10 (Phase 3.4 Task 1): Region frames (RenderFragment /
    // CascadingValue bodies) are now walked EXPLICITLY — ProcessFrame's Region
    // arm descends transparently (same container/parent, no slot for the
    // region itself; children number inline per Blazor's region-transparent
    // sibling numbering). Correction to the 3.3 diagnosis: content was not
    // being dropped on Blazor 10.0.x — RenderTreeDiffBuilder decomposes region
    // inserts/removes into per-child edits (a PrependFrame's reference root is
    // never a Region), and the pre-3.4 element walk fell through region frames
    // by ACCIDENT, which coincidentally produced transparent numbering. 3.4
    // converts that accident into a contract: explicit Region arm + subtree
    // skip, pinned by RegionWalkTests (incl. components inside regions getting
    // slot + parent record, nested regions, and mid-list region inserts).
    private const int RootParentKey = -1;
    private readonly Dictionary<(int ComponentId, int ParentKey), List<Slot>> _slotLists = new();

    // componentId → the ParentKey of every bucket it owns in _slotLists, so
    // RemoveComponent touches only the component's own buckets (#12). Kept in
    // step with _slotLists at every creation and removal site; an entry is
    // dropped when its set empties.
    private readonly Dictionary<int, HashSet<int>> _bucketKeysByComponent = new();

    private static (int, int) SlotKey(int componentId, int? parentNodeId)
        => (componentId, parentNodeId ?? RootParentKey);

    /// <summary>Appends a slot at the end of the container's slot list
    /// (mount-walk creation order — creation order IS sibling order there).
    /// Deliberately NOT routed through <see cref="InsertSlotAt"/>: appends
    /// carry no diff-provided index, so the insert path's out-of-range
    /// handling (a Blazor contract violation, strict-mode reportable) must
    /// never see them.</summary>
    public void AppendSlot(int componentId, int? parentNodeId, Slot slot)
        => GetOrAddSlotList(componentId, parentNodeId).Add(slot);

    /// <summary>Inserts a slot at <paramref name="index"/> (a DIFF-PROVIDED
    /// Blazor sibling position — appends go through <see cref="AppendSlot"/>)
    /// in the container's slot list. Indices are clamped to [0, Count]:
    /// Blazor's diff contract guarantees in-range sibling indices, so an
    /// out-of-range index is a contract violation the caller reports through
    /// strict mode (NativeRenderer, Task 6); the clamp keeps the non-strict
    /// path alive.</summary>
    public void InsertSlotAt(int componentId, int? parentNodeId, int index, Slot slot)
    {
        var slots = GetOrAddSlotList(componentId, parentNodeId);
        index = Math.Clamp(index, 0, slots.Count);
        slots.Insert(index, slot);
    }

    private List<Slot> GetOrAddSlotList(int componentId, int? parentNodeId)
    {
        var key = SlotKey(componentId, parentNodeId);
        if (!_slotLists.TryGetValue(key, out List<Slot>? slots))
        {
            _slotLists[key] = slots = new List<Slot>();
            if (!_bucketKeysByComponent.TryGetValue(key.Item1, out HashSet<int>? keys))
                _bucketKeysByComponent[key.Item1] = keys = new HashSet<int>();
            keys.Add(key.Item2);
        }
        return slots;
    }

    /// <summary>Removes and returns the slot at <paramref name="index"/>,
    /// trimming the list so later sibling indices shift down (Blazor's
    /// RemoveFrame semantics). Returns <c>default</c> (None) when the
    /// container or index is unknown.</summary>
    public Slot RemoveSlot(int componentId, int? parentNodeId, int index)
    {
        if (!_slotLists.TryGetValue(SlotKey(componentId, parentNodeId), out List<Slot>? slots)
            || index < 0 || index >= slots.Count)
            return default;
        var removed = slots[index];
        slots.RemoveAt(index);
        return removed;
    }

    /// <summary>The slot at diff-cursor <paramref name="siblingIndex"/> under
    /// <paramref name="parentNodeId"/> (null = component root level): a node
    /// slot, a component marker, or None when unknown/out of range.</summary>
    public Slot GetSlotAt(int componentId, int? parentNodeId, int siblingIndex)
    {
        if (!_slotLists.TryGetValue(SlotKey(componentId, parentNodeId), out List<Slot>? slots))
            return default;
        return siblingIndex >= 0 && siblingIndex < slots.Count ? slots[siblingIndex] : default;
    }

    public int GetSlotCount(int componentId, int? parentNodeId)
        => _slotLists.TryGetValue(SlotKey(componentId, parentNodeId), out List<Slot>? slots)
            ? slots.Count
            : 0;

    /// <summary>Translates a slot position into a HOST view index: counts real
    /// views only. Node slots before <paramref name="slotIndex"/> count 1 each;
    /// a component slot contributes its subtree's ROOT-view count (recursively —
    /// a component's root views attach to the SAME host container as its
    /// parent's siblings, so they occupy host child positions here).
    /// This is the CreateNodePatch.InsertIndex translation (Task 4 consumer).
    /// Complexity: O(subtree slots) per call — each component slot before
    /// <paramref name="slotIndex"/> is expanded recursively (acyclic by
    /// Blazor's tree guarantee, so termination is safe). Called once per
    /// mid-list insert. The tail-insert check (HasHostViewsAfter) no longer
    /// calls this over later slots: it stops at the first later host view and
    /// never expands later subtrees (#13). RE-LEDGERED — Phase 4.2 triage
    /// item 6 (ledger of record:
    /// docs/plans/2026-07-11-phase-4.2-hardening-triage.md): memoize
    /// per-diff only when a mid-list-insert-heavy profile makes this
    /// measurable.</summary>
    public int TranslateToViewIndex(int componentId, int? parentNodeId, int slotIndex)
    {
        if (!_slotLists.TryGetValue(SlotKey(componentId, parentNodeId), out List<Slot>? slots))
            return 0;
        var viewIndex = 0;
        var upTo = Math.Min(slotIndex, slots.Count);
        for (var i = 0; i < upTo; i++)
        {
            var slot = slots[i];
            SlotsVisitedForTests++;
            viewIndex += slot.Kind switch
            {
                SlotKind.Component => RootViewCount(slot.ComponentId),
                // Markup slots keep Blazor's sibling numbering aligned but
                // own no host view (Phase 7.0) — they translate to nothing.
                SlotKind.Markup => 0,
                _ => 1,
            };
        }
        return viewIndex;
    }

    /// <summary>Test seam: slots examined by <see cref="TranslateToViewIndex"/>
    /// and by the tail-insert scan, one per slot. Tests reset it to 0 before
    /// the call they measure.</summary>
    internal long SlotsVisitedForTests { get; set; }

    /// <summary>How many host views a component contributes at its parent's
    /// level: its root-level node slots plus, recursively, the root views of
    /// components sitting at its own root level.</summary>
    private int RootViewCount(int componentId)
        => TranslateToViewIndex(componentId, parentNodeId: null, int.MaxValue);

    /// <summary>Translates a diff-provided slot insert position into
    /// CreateNodePatch.InsertIndex (Task 4, DoD #10): −1 when the insert is a
    /// genuine host APPEND (no host views after the position anywhere in the
    /// shared host container), else the absolute child index within the host
    /// container. Call BEFORE inserting the new slot.
    /// A host container's children can come from MULTIPLE buckets: the owning
    /// component's element bucket plus the root-level buckets of child
    /// components occupying its component slots. For a root-level bucket
    /// (parentNodeId null) the component's own start offset within the
    /// enclosing container — the component-slot chain up to the nearest
    /// element bucket (or host root) — is added, and slots AFTER the
    /// component in that chain count toward the append check.</summary>
    public int TranslateToHostInsertIndex(int componentId, int? parentNodeId, int slotIndex)
    {
        if (!HasHostViewsAfter(componentId, parentNodeId, slotIndex))
            return -1;
        return HostBaseOffset(componentId, parentNodeId)
             + TranslateToViewIndex(componentId, parentNodeId, slotIndex);
    }

    /// <summary>Contract-WARNING hook (Phase 3.3 Gate 1b review): quiet
    /// fallbacks in the host-index translation report here. The renderer
    /// wires it so the message is VISIBLE under strict mode and silently
    /// tolerated otherwise — a warning, not a violation: the fallback result
    /// (treat as append / zero offset) is still applied either way.</summary>
    internal Action<string>? ContractWarning { get; set; }

    /// <summary>Whether any host view sits AFTER the given slot position in
    /// the shared host container (own bucket, then — for root-level buckets —
    /// the enclosing component-slot chain). Stops at the first later view: a
    /// component slot whose subtree has a root view, or any other non-markup
    /// slot, which <see cref="TranslateToViewIndex"/> counts as one view. It
    /// never counts views, so later subtrees are not expanded past that first
    /// hit.</summary>
    private bool HasHostViewsAfter(int componentId, int? parentNodeId, int slotIndex)
    {
        if (_slotLists.TryGetValue(SlotKey(componentId, parentNodeId), out List<Slot>? slots))
        {
            for (var i = Math.Max(slotIndex, 0); i < slots.Count; i++)
            {
                var slot = slots[i];
                SlotsVisitedForTests++;
                if (IsHostView(slot))
                    return true;
            }
        }
        // An element bucket IS the complete host container — stop here.
        if (parentNodeId is not null)
            return false;
        // Root-level bucket: the component's views share the host container
        // with its parent's other slots — check after the component's slot.
        if (!_componentParents.TryGetValue(componentId, out var parent))
            return false; // root component at the host root
        var slotPos = IndexOfComponentSlot(parent.ParentComponentId, parent.ParentNodeId, componentId);
        if (slotPos < 0)
        {
            // Quiet fallback — exactly the class strict mode exists to make
            // visible: a component whose slot is gone from its recorded
            // parent container should only occur mid-teardown.
            ContractWarning?.Invoke(
                $"component {componentId} has no slot in its recorded parent container " +
                $"(component {parent.ParentComponentId}, container {parent.ParentNodeId?.ToString() ?? "root"}) " +
                "— treating its insert as a host append");
            return false;
        }
        return HasHostViewsAfter(parent.ParentComponentId, parent.ParentNodeId, slotPos + 1);
    }

    /// <summary>True as soon as the component contributes one root-level host
    /// view: a component slot that itself has a root view, or any other
    /// non-markup slot. Markup slots count as nothing, so a component holding
    /// only markup or empty components answers false.</summary>
    private bool HasAnyRootView(int componentId)
    {
        if (!_slotLists.TryGetValue(SlotKey(componentId, null), out List<Slot>? slots))
            return false;
        foreach (var slot in slots)
        {
            SlotsVisitedForTests++;
            if (IsHostView(slot))
                return true;
        }
        return false;
    }

    /// <summary>The existence form of <see cref="TranslateToViewIndex"/>'s per-slot
    /// count, so the two classify every slot kind alike: a component slot is a view
    /// when its subtree has a root view, a markup slot never is, and every other kind
    /// counts as one view.</summary>
    private bool IsHostView(Slot slot) => slot.Kind switch
    {
        SlotKind.Component => HasAnyRootView(slot.ComponentId),
        SlotKind.Markup => false,
        _ => true,
    };

    /// <summary>Host child index at which the component's root-level views
    /// START inside their host container: the view-translated position of its
    /// component slot, accumulated up the component-slot chain until an
    /// element bucket (or the host root) anchors the container.</summary>
    private int HostBaseOffset(int componentId, int? parentNodeId)
    {
        if (parentNodeId is not null)
            return 0; // element bucket: local view indices ARE host indices
        if (!_componentParents.TryGetValue(componentId, out var parent))
            return 0;
        var slotPos = IndexOfComponentSlot(parent.ParentComponentId, parent.ParentNodeId, componentId);
        if (slotPos < 0)
        {
            // Same quiet-fallback class as HasHostViewsAfter's trimmed-slot
            // branch (which normally short-circuits this path to -1 first).
            ContractWarning?.Invoke(
                $"component {componentId} has no slot in its recorded parent container " +
                $"(component {parent.ParentComponentId}, container {parent.ParentNodeId?.ToString() ?? "root"}) " +
                "— base offset 0 assumed");
            return 0;
        }
        return HostBaseOffset(parent.ParentComponentId, parent.ParentNodeId)
             + TranslateToViewIndex(parent.ParentComponentId, parent.ParentNodeId, slotPos);
    }

    private int IndexOfComponentSlot(int componentId, int? parentNodeId, int childComponentId)
        => _slotLists.TryGetValue(SlotKey(componentId, parentNodeId), out List<Slot>? slots)
            ? slots.IndexOf(Slot.ForComponent(childComponentId))
            : -1;

    /// <summary>Drops the slot-list bookkeeping for a removed node's subtree
    /// (its own child bucket plus, recursively, its node-slot children's).
    /// Node ids are never reused, so this is hygiene — stale buckets can't
    /// alias — but a long-lived session shouldn't accrete them. Component
    /// slots inside the subtree are NOT purged here: their buckets live under
    /// their own componentId and are cleaned by component disposal.
    /// <paramref name="onNodePurged"/> fires for every DESCENDANT node slot
    /// dropped (not the root — the caller already holds it): the renderer
    /// uses it to clean its event registry (Task 5).</summary>
    public void PurgeNodeSubtree(int componentId, int nodeId, Action<int>? onNodePurged = null)
    {
        if (!_slotLists.Remove((componentId, nodeId), out List<Slot>? slots))
            return;
        ForgetBucketKey(componentId, nodeId);
        foreach (var slot in slots)
        {
            if (slot.IsNode)
            {
                onNodePurged?.Invoke(slot.NodeId);
                PurgeNodeSubtree(componentId, slot.NodeId, onNodePurged);
            }
        }
    }

    // ── Component-parent map (Phase 3.3 §2, DoD #8) ───────────────────────────
    //
    // childComponentId → (parentComponentId, parentNodeId). Recorded when the
    // parent's diff walks the child's Component frame; consulted when the
    // CHILD's own RenderTreeDiff arrives so its root-level views parent under
    // the recorded host container instead of the host root.
    // FIXED 2026-07-10 (Phase 3.4 Task 4): parentNodeId is the child's SLOT
    // CONTAINER (null = the child's slot sits in the parent component's ROOT
    // bucket), NOT the resolved host node — the two differ for component
    // CHAINS (a wrapper whose entire tree is another component, e.g.
    // BnThemedPanel → BnView). IndexOfComponentSlot consumers (host-index
    // translation, RemoveComponentSlot) key slot buckets by it; recording the
    // host node sent chained mid-list inserts into the append fallback
    // (ComponentChainTests pins the fix). Host-node resolution now walks the
    // chain (NativeRenderer.ResolveComponentEmitParent).
    private readonly Dictionary<int, (int ParentComponentId, int? ParentNodeId)> _componentParents = new();

    public void RegisterComponentParent(int childComponentId, int parentComponentId, int? parentNodeId)
        => _componentParents[childComponentId] = (parentComponentId, parentNodeId);

    public bool TryGetComponentParent(int childComponentId, out (int ParentComponentId, int? ParentNodeId) parent)
        => _componentParents.TryGetValue(childComponentId, out parent);

    /// <summary>Removes the child component's slot from its recorded parent
    /// container's slot list (no-op when a RemoveFrame edit already trimmed it).</summary>
    public void RemoveComponentSlot(int parentComponentId, int? parentNodeId, int childComponentId)
    {
        if (_slotLists.TryGetValue(SlotKey(parentComponentId, parentNodeId), out List<Slot>? slots))
            slots.Remove(Slot.ForComponent(childComponentId));
    }

    // ── Allocation ────────────────────────────────────────────────────────────

    /// <summary>Next node id. Position bookkeeping lives in the slot lists —
    /// the Phase 3.2 (componentId, siblingIndex) map was deleted in 3.3
    /// Task 2 (ReferenceFrameIndex is batch-relative, never a node key).</summary>
    public int AllocateNode() => _nextNodeId++;

    // ── Cleanup ───────────────────────────────────────────────────────────────

    /// <summary>Purges a disposed component's bookkeeping: all its slot lists
    /// and its component-parent map entry. Callers emit the RemoveNodePatches
    /// and trim its sibling slot first (see NativeRenderer's
    /// EmitDisposedComponentRemoves / CleanupDisposedComponent passes).
    /// <paramref name="onNodePurged"/> fires for every node slot in the
    /// dropped buckets — every node the component ever created still holds
    /// exactly one slot in a bucket keyed by its componentId (nodes trimmed
    /// earlier by RemoveFrame were cleaned at trim time) — so the renderer's
    /// event registry cleans completely (Task 5).</summary>
    public void RemoveComponent(int componentId, Action<int>? onNodePurged = null)
    {
        _componentParents.Remove(componentId);

        // Drop the component's slot lists.
        // Complexity: O(this component's own buckets) — _bucketKeysByComponent
        // (#12) names them, so no scan of the tree's other buckets. Pinned by
        // ComponentBucketIndexTests.RemoveComponent_VisitsOnlyItsOwnBuckets.
        LastRemoveBucketsVisitedForTests = 0;
        if (!_bucketKeysByComponent.Remove(componentId, out HashSet<int>? parentKeys))
            return;
        foreach (int parentKey in parentKeys)
        {
            LastRemoveBucketsVisitedForTests++;
            if (!_slotLists.Remove((componentId, parentKey), out List<Slot>? slots))
                continue;
            if (onNodePurged is not null)
            {
                foreach (var slot in slots)
                {
                    if (slot.IsNode)
                        onNodePurged(slot.NodeId);
                }
            }
        }
    }

    /// <summary>Drops one bucket key from the per-component index, and the
    /// component's entry when it was its last.</summary>
    private void ForgetBucketKey(int componentId, int parentKey)
    {
        if (_bucketKeysByComponent.TryGetValue(componentId, out HashSet<int>? keys)
            && keys.Remove(parentKey) && keys.Count == 0)
            _bucketKeysByComponent.Remove(componentId);
    }

    public void Clear()
    {
        _componentParents.Clear();
        _slotLists.Clear();
        _bucketKeysByComponent.Clear();
        _nextNodeId = 1;
    }

    // ── Diagnostics ───────────────────────────────────────────────────────────

    /// <summary>Live slot-list buckets — disposal tests assert bookkeeping
    /// doesn't accrete after component teardown.</summary>
    public int SlotListCount => _slotLists.Count;

    /// <summary>Bucket keys <see cref="RemoveComponent"/> examined in its last
    /// call — pins that removal costs the component's own buckets only.</summary>
    internal int LastRemoveBucketsVisitedForTests { get; private set; }

    /// <summary>True when the per-component bucket index holds exactly the keys
    /// found by scanning the slot lists, with no empty sets.</summary>
    internal bool BucketIndexMatchesSlotListsForTests()
    {
        var scanned = new Dictionary<int, HashSet<int>>();
        foreach (var (componentId, parentKey) in _slotLists.Keys)
        {
            if (!scanned.TryGetValue(componentId, out HashSet<int>? keys))
                scanned[componentId] = keys = new HashSet<int>();
            keys.Add(parentKey);
        }
        if (scanned.Count != _bucketKeysByComponent.Count)
            return false;
        foreach (var (componentId, keys) in scanned)
        {
            if (!_bucketKeysByComponent.TryGetValue(componentId, out HashSet<int>? indexed)
                || !indexed.SetEquals(keys))
                return false;
        }
        return true;
    }

    /// <summary>Live component-parent map entries — see SlotListCount.</summary>
    public int ComponentParentCount => _componentParents.Count;
}
