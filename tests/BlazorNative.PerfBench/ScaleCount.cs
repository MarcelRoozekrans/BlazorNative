using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using BlazorNative.Renderer;
using BlazorNative.Runtime;
using BlazorNative.SampleApp;

namespace BlazorNative.PerfBench;

// ─────────────────────────────────────────────────────────────────────────────
// The realistic scale, counted live from samples/BlazorNative.SampleApp on every run.
//
// HOW. Each row of SampleAppPages.All is mounted through HostSession.TryMount, the
// production mount path, on a fresh session with minimal bridge callbacks: Navigate
// accepts, CurrentRoute answers empty, every other slot is unset, and HostCallBegin
// answers a notice (FaultNotice and later ops, which a real shell completes at once)
// inside the call, as a shell does, and leaves a capability call unanswered, as a
// shell does until its user responds. Unanswered capability calls are counted.
// After the first render, the renderer's NativeWidgetTree is read on its render
// thread. Its slot lists and parent records are private, so they are read by
// reflection; a missing field fails the count instead of reading as zero.
//
// THE RULE, per page:
//   buckets             the live slot-list buckets, what #12's pre-19.4 bucket scan read;
//   sibling components  the most component slots in one bucket, #12's N and #13's width;
//   chain               the longest component-slot chain, the levels HostBaseOffset
//                       walks: a component counts 1 when its slot sits in an element
//                       bucket, plus 1 for every ancestor level whose slot sits in its
//                       parent's ROOT bucket. 0 for a page with no child component.
// The realistic scale is the maximum of each figure over all pages, and the page
// with the most buckets gives the #12 bucket total. Counts are of the first render:
// no page is clicked or scrolled.
//
// SETUP CHECK: every page mounts with rc 0, and at least one page was counted with
// at least one bucket. Afterwards the session and the bridge are reset, so no render
// thread, registered callback or pending host call outlives the count.
// ─────────────────────────────────────────────────────────────────────────────

internal sealed record PageScale(string Name, string? Route, int Buckets, int SiblingComponents, int Chain);

internal sealed record ScaleResult(IReadOnlyList<PageScale> Pages, int UnansweredCalls)
{
    public PageScale Largest => Pages.MaxBy(p => p.Buckets)!;
    public int Buckets => Largest.Buckets;
    public int SiblingComponents => Pages.Max(p => p.SiblingComponents);
    public int ChainDepth => Pages.Max(p => p.Chain);
}

internal static class ScaleCount
{
    public const string RerunCommand = "dotnet run --project tests/BlazorNative.PerfBench -c Release -- --count-scale";

    public static ScaleResult Count()
    {
        FieldInfo slotField = typeof(NativeWidgetTree).GetField("_slotLists", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new BenchSetupException("scale count: NativeWidgetTree has no _slotLists field; update ScaleCount.cs");
        FieldInfo parentField = typeof(NativeWidgetTree).GetField("_componentParents", BindingFlags.NonPublic | BindingFlags.Instance)
            ?? throw new BenchSetupException("scale count: NativeWidgetTree has no _componentParents field; update ScaleCount.cs");

        SampleAppPages.EnsureRegistered();
        s_unansweredCalls = 0;
        RegisterShell();
        var pages = new List<PageScale>();
        try
        {
            foreach (BlazorNativePage page in SampleAppPages.All)
            {
                HostSession.ResetForTests();
                NativeRenderer renderer = HostSession.EnsureSession();
                int rc = HostSession.TryMount(page.Name);
                if (rc != 0)
                    throw new BenchSetupException($"scale count: page {page.Name} did not mount (rc {rc})");
                PageScale? scale = null;
                renderer.Dispatcher.InvokeAsync(() =>
                {
                    object? slotValue = slotField.GetValue(renderer.WidgetTree);
                    object? parentValue = parentField.GetValue(renderer.WidgetTree);
                    if (slotValue is not Dictionary<(int ComponentId, int ParentKey), List<Slot>> slots
                        || parentValue is not Dictionary<int, (int ParentComponentId, int? ParentNodeId)> parents)
                        throw new BenchSetupException("scale count: NativeWidgetTree's fields changed type; update ScaleCount.cs");
                    scale = Measure(page, slots, parents);
                }).GetAwaiter().GetResult();
                pages.Add(scale!);
            }
        }
        finally
        {
            HostSession.ResetForTests();
            NativeShellBridge.ResetForTests();
        }

        if (pages.Count == 0 || pages.Max(p => p.Buckets) == 0)
            throw new BenchSetupException($"scale count: {pages.Count} pages counted, none with a bucket");
        return new ScaleResult(pages, s_unansweredCalls);
    }

    private static PageScale Measure(
        BlazorNativePage page,
        Dictionary<(int ComponentId, int ParentKey), List<Slot>> slots,
        Dictionary<int, (int ParentComponentId, int? ParentNodeId)> parents)
    {
        int siblings = slots.Values.Select(l => l.Count(s => s.IsComponent)).DefaultIfEmpty(0).Max();
        int chain = 0;
        foreach (int component in parents.Keys)
        {
            int levels = 1;
            int current = component;
            while (parents.TryGetValue(current, out var parent) && parent.ParentNodeId is null)
            {
                levels++;
                current = parent.ParentComponentId;
            }
            // A chain that climbs root buckets all the way to the root component counts
            // the root's level too: HostBaseOffset recurses into it and returns 0 there.
            chain = Math.Max(chain, levels);
        }
        return new PageScale(page.Name, page.Route, slots.Count, siblings, chain);
    }

    public static string Markdown(ScaleResult scale)
    {
        var sb = new StringBuilder("## Realistic scale\n\n");
        sb.Append(CultureInfo.InvariantCulture, $"Counted live on this run from the {scale.Pages.Count} rows of `SampleAppPages.All`. ");
        sb.Append("Each page is mounted through `HostSession.TryMount`, the production mount path, and the renderer's `NativeWidgetTree` is read on its render thread after the first render; no page is clicked or scrolled. ");
        sb.Append("Per page: **buckets** is the live slot-list buckets, what #12's pre-19.4 bucket scan read; **sibling components** is the most component slots in one bucket, #12's N and #13's width; ");
        sb.Append("**chain** is the longest component-slot chain, the levels `HostBaseOffset` walks: a component counts 1 when its slot sits in an element bucket, plus 1 for each ancestor level whose slot sits in its parent's root bucket. ");
        sb.Append(CultureInfo.InvariantCulture, $"The realistic scale is the maximum of each figure over all pages, with the bucket total of the page that has the most. Re-count alone with `{RerunCommand}`. {scale.UnansweredCalls} capability calls began during the count and were left unanswered, as a shell leaves them until its user responds.\n\n");
        sb.Append("| page | route | buckets | sibling components | chain |\n|---|---|---|---|---|\n");
        foreach (PageScale p in scale.Pages.OrderByDescending(p => p.Buckets))
            sb.Append(CultureInfo.InvariantCulture, $"| {p.Name} | {p.Route ?? "-"} | {p.Buckets} | {p.SiblingComponents} | {p.Chain} |\n");
        sb.Append(CultureInfo.InvariantCulture,
            $"\nRealistic scale: N = {scale.SiblingComponents} siblings in a tree of {scale.Buckets} buckets ({scale.Largest.Name}) for #12, width {scale.SiblingComponents} and depth {scale.ChainDepth} for #13. ");
        sb.Append(CultureInfo.InvariantCulture,
            $"10x: N = {10 * scale.SiblingComponents} in {10 * scale.Buckets} buckets, width {10 * scale.SiblingComponents}, depth {10 * scale.ChainDepth}. Both run as their own cases below, beside the 10/100/1000 grid.\n");
        return sb.ToString();
    }

    private static unsafe void RegisterShell()
    {
        var callbacks = new BlazorNativeBridgeCallbacks
        {
            Navigate = (IntPtr)(delegate* unmanaged[Cdecl]<byte*, int>)&Navigate,
            CurrentRoute = (IntPtr)(delegate* unmanaged[Cdecl]<byte*, int, int>)&CurrentRoute,
            HostCallBegin = (IntPtr)(delegate* unmanaged[Cdecl]<long, int, byte*, int>)&HostCallBegin,
        };
        NativeShellBridge.Register(in callbacks);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe int Navigate(byte* routeUtf8) => 0;

    /// <summary>An empty route: the buffer protocol's NUL alone, 1 byte written.</summary>
    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe int CurrentRoute(byte* buf, int cap)
    {
        if (cap < 1) return -1;
        buf[0] = 0;
        return 1;
    }

    /// <summary>Capability calls the pages began during the count and nobody answered.</summary>
    private static int s_unansweredCalls;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe int HostCallBegin(long requestId, int op, byte* argsUtf8)
    {
        if (op >= (int)HostCallOp.FaultNotice)
            NativeShellBridge.CompleteHostCall(requestId, 0, null);
        else
            Interlocked.Increment(ref s_unansweredCalls);
        return 0;
    }
}
