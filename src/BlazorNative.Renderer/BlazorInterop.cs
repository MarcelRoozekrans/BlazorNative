// ─────────────────────────────────────────────────────────────────────────────
// BlazorInterop.cs — SINGLE SEAM between BlazorNative.Renderer and the
// internal layout of Microsoft.AspNetCore.Components.
//
// Bound to Microsoft.AspNetCore.Components 10.0.* — bump BlazorCompatVersion
// and re-verify against the linked Blazor source revision before any major-
// version package upgrade.
//
// Phase 1.1 finding: against Blazor 10.0.8, almost every render-tree member
// the renderer needs is already accessible as a public field or public
// property. Only Renderer.DispatchEventAsync (which takes the internal
// EventFieldInfo type) still requires UnsafeAccessor + UnsafeAccessorType.
//
// The Bn* wrappers remain because they:
//   1. Quarantine all `Microsoft.AspNetCore.Components.RenderTree` names to
//      this one file (NativeRenderer.cs never references those internals);
//   2. Give us a single place to swap in [UnsafeAccessor] field reads later
//      if Blazor ever makes any of the currently-public members internal.
//
// See docs/plans/2026-05-23-renderer-internal-api-design.md for rationale.
// ─────────────────────────────────────────────────────────────────────────────

using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.RenderTree;
using BlazorRenderer = Microsoft.AspNetCore.Components.RenderTree.Renderer;

namespace BlazorNative.Renderer;

internal static class BlazorInterop
{
    public static readonly Version BlazorCompatVersion = new(10, 0);

    private const string RenderBatchBuilderFullName =
        "Microsoft.AspNetCore.Components.Rendering.RenderBatchBuilder";

    internal const string RenderBatchBuilderTypeName =
        RenderBatchBuilderFullName + ", Microsoft.AspNetCore.Components";

    private const string EventFieldInfoTypeName =
        "Microsoft.AspNetCore.Components.RenderTree.EventFieldInfo, Microsoft.AspNetCore.Components";

    static BlazorInterop()
    {
        VerifyVersion();
        VerifyAccessors();
    }

    /// <summary>Idempotent trigger for the static constructor (probes layout).</summary>
    public static void EnsureInitialized() { }

    /// <summary>The delegate an element's event attribute runs (Phase 16.3), or null
    /// when the value is neither shape Blazor stores: a raw delegate, or a boxed
    /// <see cref="EventCallback"/> whose delegate is not bound to its receiver.</summary>
    public static Delegate? HandlerDelegate(object? attributeValue)
    {
        switch (attributeValue)
        {
            case Delegate handler:
                return handler;
            case EventCallback callback:
                return RefAccessors.EventCallbackDelegate(ref callback);
            default:
                return null;
        }
    }

    /// <summary>Phase 18.5 (#522): where a compiler lambda's call site sits in one component's
    /// frames. <see cref="Control"/> is a component's short type name, or <c>element</c> and
    /// the element's name; never carries <c>&lt;</c>.</summary>
    internal readonly record struct FramePosition(string Control, int Sequence)
    {
        public override string ToString() => $"{Control} at sequence {Sequence}";
    }

    /// <summary>Phase 18.5 (#522): the delegate an attribute frame's value runs, in any shape
    /// a call site's frame can hold it: what <see cref="HandlerDelegate"/> reads, a raw
    /// delegate or a boxed <see cref="EventCallback"/>, or a boxed
    /// <see cref="EventCallback{TValue}"/> of any <c>TValue</c>, the shape a component
    /// parameter holds. Null for any other value. Runs only on the slow-handler warning path.
    /// <para>The <c>EventCallback&lt;T&gt;</c> field is read by reflection on the boxed value's
    /// type, because the walk meets arbitrary <c>T</c> and an <c>[UnsafeAccessor]</c> needs the
    /// <c>T</c> at compile time. <c>[DynamicDependency]</c> keeps the field in the NativeAOT
    /// build; the JVM <c>SlowHandlerProbeTest</c> pins that it resolves in the published dll for
    /// <c>EventCallback&lt;MouseEventArgs&gt;</c> and <c>EventCallback&lt;bool&gt;</c>. Other
    /// instantiations are unpinned.</para></summary>
    [DynamicDependency(DynamicallyAccessedMemberTypes.NonPublicFields, typeof(EventCallback<>))]
    internal static Delegate? CallbackDelegate(object? value)
    {
        if (HandlerDelegate(value) is { } handler)
            return handler;
        if (value is null)
            return null;
        Type type = value.GetType();
        if (!type.IsGenericType || type.GetGenericTypeDefinition() != typeof(EventCallback<>))
            return null;
        return ReadDelegateField(value);

        // Suppression scope: IL2075 (GetField on the return value of GetType, which carries no
        // annotation) is silenced here, and only here, because the value is always a boxed,
        // closed EventCallback<T> by the check above, and the [DynamicDependency] on
        // CallbackDelegate keeps EventCallback<>'s non-public fields, Delegate among them. The
        // analyzer cannot see that link, so ILC reports IL2075 on a NativeAOT publish (measured
        // in Phase 18.5, record section 5). The JVM SlowHandlerProbeTest pins that the read
        // resolves in the published dll for EventCallback<MouseEventArgs> and EventCallback<bool>;
        // other instantiations are unpinned. If the field were trimmed the read returns null and
        // the warning falls back to the page alone, never a fault.
        [UnconditionalSuppressMessage("Trimming", "IL2075",
            Justification = "EventCallback<>'s non-public fields are kept by [DynamicDependency] on " +
                            "CallbackDelegate. The JVM SlowHandlerProbeTest pins the read in the published dll " +
                            "for EventCallback<MouseEventArgs> and EventCallback<bool>; other instantiations are unpinned.")]
        static Delegate? ReadDelegateField(object callback) =>
            callback.GetType().GetField("Delegate", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(callback) as Delegate;
    }

    /// <summary>Phase 18.5 (#522): the position of the first attribute frame in
    /// <paramref name="frames"/> whose value runs <paramref name="method"/>, read with
    /// <see cref="CallbackDelegate"/>: the element or component frame that attribute belongs
    /// to, which is the latest one before it, since attribute frames follow their owner's
    /// frame. Matched by <see cref="MethodInfo"/>, never by delegate instance: a capturing
    /// lambda is a new delegate on every render. Null when nothing matches. One linear pass;
    /// runs only on the slow-handler warning path.</summary>
    internal static FramePosition? FindCallSite(in ArrayRange<RenderTreeFrame> frames, MethodInfo method)
    {
        int ownerIndex = -1;
        for (int i = 0; i < frames.Count; i++)
        {
            ref RenderTreeFrame frame = ref frames.Array[i];
            switch (frame.FrameType)
            {
                case RenderTreeFrameType.Element:
                case RenderTreeFrameType.Component:
                    ownerIndex = i;
                    break;
                case RenderTreeFrameType.Attribute when ownerIndex >= 0
                        && CallbackDelegate(frame.AttributeValue)?.Method == method:
                    ref RenderTreeFrame owner = ref frames.Array[ownerIndex];
                    return owner.FrameType == RenderTreeFrameType.Component
                        ? new FramePosition(ShortName(owner.ComponentType), owner.Sequence)
                        : new FramePosition("element " + owner.ElementName, owner.Sequence);
            }
        }
        return null;
    }

    /// <summary>A type's name cut at the first backtick, so a generic component reads
    /// <c>BnList</c>, not <c>BnList`1</c>.</summary>
    private static string ShortName(Type type)
    {
        int tick = type.Name.IndexOf('`');
        return tick < 0 ? type.Name : type.Name[..tick];
    }

    private static void VerifyVersion()
    {
        var actual = typeof(BlazorRenderer).Assembly.GetName().Version;
        if (actual is null
            || actual.Major != BlazorCompatVersion.Major
            || actual.Minor != BlazorCompatVersion.Minor)
        {
            throw new BlazorVersionMismatchException(
                $"BlazorNative.Renderer expects Microsoft.AspNetCore.Components " +
                $"{BlazorCompatVersion.Major}.{BlazorCompatVersion.Minor}.* — " +
                $"found {actual?.ToString() ?? "<unknown>"}. " +
                $"Update BlazorInterop.cs (see file header) or pin the package.");
        }
    }

    private static void VerifyAccessors()
    {
        var failures = new List<string>();

        // Blazor's Renderer.DispatchEventAsync(ulong, EventFieldInfo?, EventArgs) is
        // the one accessor we genuinely depend on. If Blazor renames it or changes
        // its arity, the [UnsafeAccessor(Method)] binding fails at first call —
        // verify the underlying member exists *now* so we fail at load time instead.
        // Suppression scope: IL2057 (Type.GetType with non-recognized string literal)
        // is silenced here because EventFieldInfo is kept alive by [UnsafeAccessorType]
        // on RefAccessors.DispatchEventAsync below — the trimmer roots the type via
        // that reference, this lookup is for drift detection only and never invokes
        // members reflectively. IL2026 (RequiresUnreferencedCode) is NOT suppressed
        // because Type.GetType(string, bool) doesn't carry RUC; if a future Blazor
        // release annotates EventFieldInfo with [RequiresUnreferencedCode], IL2026
        // would surface and we'd add the suppression then with concrete justification.
        [UnconditionalSuppressMessage("Trimming", "IL2057",
            Justification = "Type name is a const referring to a type rooted by [UnsafeAccessorType] " +
                            "on RefAccessors.DispatchEventAsync. Lookup is for drift detection only.")]
        static Type? GetEventFieldInfoType() =>
            Type.GetType(EventFieldInfoTypeName, throwOnError: false);

        var eventFieldInfoType = GetEventFieldInfoType();
        if (eventFieldInfoType is null)
        {
            failures.Add("Microsoft.AspNetCore.Components.RenderTree.EventFieldInfo type not found");
        }
        else
        {
            var dispatchMethod = typeof(BlazorRenderer).GetMethod(
                "DispatchEventAsync",
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public,
                binder: null,
                types: new[] { typeof(ulong), eventFieldInfoType, typeof(EventArgs) },
                modifiers: null);
            if (dispatchMethod is null)
                failures.Add("BlazorRenderer.DispatchEventAsync(ulong, EventFieldInfo?, EventArgs) not found");
        }

        // ComponentBase.StateHasChanged (protected, parameterless) backs the
        // Phase 4.2 test-only re-render seam (NativeRenderer
        // .TriggerRootRenderForTests). Same rationale as above: verify the
        // member NOW so an [UnsafeAccessor] binding failure surfaces at load
        // time, not at first test-seam call.
        var stateHasChanged = typeof(ComponentBase).GetMethod(
            "StateHasChanged",
            BindingFlags.Instance | BindingFlags.NonPublic,
            binder: null,
            types: Type.EmptyTypes,
            modifiers: null);
        if (stateHasChanged is null)
            failures.Add("ComponentBase.StateHasChanged() not found");

        // Phase 16.3: EventCallback's internal Delegate field backs the slow-handler
        // warning's owner key (RefAccessors.EventCallbackDelegate).
        if (typeof(EventCallback).GetField("Delegate", BindingFlags.Instance | BindingFlags.NonPublic) is null)
            failures.Add("EventCallback.Delegate field not found");

        // Phase 18.2 (#500): ComponentBase._hasPendingQueuedRender is set by StateHasChanged when
        // it enqueues a render and cleared as that render starts. The fault attribution reads it
        // to see which components a dispatch dirtied (RefAccessors.HasPendingQueuedRender).
        if (PendingQueuedRenderFieldProblem(typeof(ComponentBase)) is { } pendingFlagProblem)
            failures.Add(pendingFlagProblem);

        // Phase 19.5 (#593): the dropped-batch call-site prune reads Renderer._batchBuilder, then
        // its DisposedEventHandlerIds (an internal ArrayBuilder<ulong>), then Buffer and Count.
        if (BatchBuilderProblem() is { } batchBuilderProblem)
            failures.Add(batchBuilderProblem);

        if (failures.Count > 0)
            throw new BlazorVersionMismatchException(
                "Blazor internal-layout drift detected:\n  - " + string.Join("\n  - ", failures));
    }

    /// <summary>Phase 18.2 (#500): the failure text when <paramref name="componentBase"/> has no
    /// instance bool field <c>_hasPendingQueuedRender</c>, else null. Takes the type so a fact can
    /// plant one without the field; VerifyAccessors passes <c>typeof(ComponentBase)</c>. The
    /// parameter's annotation tells the trimmer to keep the non-public fields of every type passed
    /// in, so the lookup sees the real field in the NativeAOT build and ILC reports no IL2070.</summary>
    internal static string? PendingQueuedRenderFieldProblem(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.NonPublicFields)] Type componentBase)
        => componentBase.GetField("_hasPendingQueuedRender", BindingFlags.Instance | BindingFlags.NonPublic)?.FieldType == typeof(bool)
            ? null
            : "ComponentBase._hasPendingQueuedRender (bool) field not found; " +
              "Phase 18.2's queued-fault attribution reads it";

    /// <summary>Phase 19.5 (#593): <c>Renderer._batchBuilder</c>, read by reflection. It is the one
    /// link of the dropped-batch read that cannot be an <c>[UnsafeAccessor]</c>: the field's type,
    /// <c>RenderBatchBuilder</c>, is internal, and .NET 10 does not let <c>[UnsafeAccessorType]</c>
    /// type a field accessor's return. Measured on the 10.0.14 runtime against Blazor 10.0.15:
    /// <c>ref object</c> and <c>ref readonly object</c> throw "NotSupportedException: Invalid usage
    /// of UnsafeAccessorTypeAttribute.", a non-ref <c>object</c> throws "BadImageFormatException:
    /// Invalid usage of UnsafeAccessorAttribute.", and a generic <c>ref T</c> accessor throws
    /// MissingFieldException. No Blazor method returns the builder. A <c>GetField</c> with a constant
    /// name on <c>typeof</c> is a pattern ILC recognises, so the NativeAOT build keeps the field and
    /// reports no trim warning. <see cref="BatchBuilderProblem"/> checks the field at load; the
    /// <c>GetValue</c> itself runs only on a dropped batch. The JVM <c>DroppedBatchProbeTest</c> runs
    /// it in the published dll, in CI's build-test lane, which publishes win-x64 only: the Android
    /// and iOS builds are not measured.</summary>
    private static readonly FieldInfo? s_batchBuilderField =
        typeof(BlazorRenderer).GetField("_batchBuilder", BindingFlags.Instance | BindingFlags.NonPublic);

    /// <summary>Phase 19.5 (#593): the failure text when the reads behind
    /// <see cref="CurrentBatchDisposedEventHandlerIds"/> cannot bind, else null. The field is
    /// checked by name and type, since reading it needs a renderer. The accessor chain after it is
    /// RUN on a fresh, empty <c>RenderBatchBuilder</c>, so the generic
    /// <c>ArrayBuilder&lt;ulong&gt;</c> accessors bind now, at load, in the JIT and the NativeAOT
    /// build alike, and not at the first dropped batch. That matters beyond a late failure: the
    /// read runs inside <c>HandleException</c>, where a throw is routed as a plain render fault
    /// and swallows the abort it was serving.</summary>
    private static string? BatchBuilderProblem()
    {
        if (s_batchBuilderField?.FieldType.FullName != RenderBatchBuilderFullName)
            return "BlazorRenderer._batchBuilder (" + RenderBatchBuilderFullName + ") field not found; " +
                   "Phase 19.5's dropped-batch call-site prune reads it";
        try
        {
            object builder = RefAccessors.NewRenderBatchBuilder();
            try
            {
                object ids = RefAccessors.DisposedEventHandlerIds(builder);
                _ = ArrayBuilderAccessors<ulong>.Buffer(ids);
                _ = ArrayBuilderAccessors<ulong>.Count(ids);
            }
            finally
            {
                ((IDisposable)builder).Dispose();
            }
            return null;
        }
        // NotSupportedException and BadImageFormatException are what a runtime throws for an accessor
        // shape it rejects (measured for a field accessor, see s_batchBuilderField), so a future
        // runtime that rejects one of these still fails load as drift, not as a raw type-init fault.
        catch (Exception ex) when (ex is MissingMemberException or TypeLoadException or InvalidCastException
                                       or NotSupportedException or BadImageFormatException)
        {
            return "RenderBatchBuilder.DisposedEventHandlerIds (ArrayBuilder<ulong>) Buffer/Count did not bind (" +
                   ex.GetType().Name + ": " + ex.Message + "); Phase 19.5's dropped-batch call-site prune reads them";
        }
    }

    /// <summary>Phase 19.5 (#593): the handler ids Blazor's batch builder holds as disposed in the
    /// batch it is building now, read before Blazor's <c>finally</c> clears them. Empty when the
    /// builder holds none. The span aliases Blazor's pooled buffer: read it at once, on the render
    /// thread, and keep none of it. The field is read through <see cref="s_batchBuilderField"/>, the
    /// rest through <see cref="RefAccessors"/> and <see cref="ArrayBuilderAccessors{T}"/>, all
    /// checked at load by <see cref="BatchBuilderProblem"/>.</summary>
    internal static ReadOnlySpan<ulong> CurrentBatchDisposedEventHandlerIds(BlazorRenderer renderer)
    {
        object? builder = s_batchBuilderField?.GetValue(renderer);
        if (builder is null)
            return ReadOnlySpan<ulong>.Empty;
        object ids = RefAccessors.DisposedEventHandlerIds(builder);
        int count = ArrayBuilderAccessors<ulong>.Count(ids);
        if (count == 0)
            return ReadOnlySpan<ulong>.Empty;
        return ArrayBuilderAccessors<ulong>.Buffer(ids).AsSpan(0, count);
    }

    public static Task DispatchEventViaAccessor(
        BlazorRenderer renderer,
        ulong eventHandlerId,
        EventArgs eventArgs)
        => RefAccessors.DispatchEventAsync(renderer, eventHandlerId, fieldInfo: null, eventArgs);

    /// <summary>Phase 4.2: <c>ComponentBase.StateHasChanged()</c> — protected,
    /// so it needs an accessor. Only consumer: NativeRenderer's test-only
    /// re-render seam (<c>TriggerRootRenderForTests</c>).</summary>
    public static void StateHasChangedViaAccessor(ComponentBase component)
        => RefAccessors.StateHasChanged(component);

    /// <summary>Phase 18.2 (#500): whether <paramref name="component"/> has a render queued that has
    /// not started yet, read from Blazor's private flag. Going through here, not
    /// <see cref="RefAccessors"/> directly, runs the static constructor and so the load-time check.</summary>
    public static bool HasPendingQueuedRender(ComponentBase component)
        => RefAccessors.HasPendingQueuedRender(component);

    // ── Phase 11.4 Gate D (#164): parameter-binding fault PROVENANCE ─────────
    //
    // #164's fault — `<BnSwitch @bind-Value=…>` where the property is `Checked`
    // — is an InvalidOperationException raised by Blazor's parameter-property
    // writer. It is categorically an AUTHOR bug: it cannot be transient, it
    // fails identically on every run of every device, and continuing renders a
    // screen that is wrong in a way the user cannot report. NativeRenderer
    // aborts the mount for it (design §6.2) instead of logging and carrying on.
    //
    // WHY THE CLASSIFIER LIVES HERE, and not in NativeRenderer: deciding "this
    // exception came out of Blazor's parameter-supply path" is knowledge of
    // Microsoft.AspNetCore.Components' INTERNAL LAYOUT, which is this file's
    // entire job (see the header). NativeRenderer asks a question; the answer's
    // fragility is quarantined here with the rest of it.
    //
    // WHY CALL SITE AND NOT MESSAGE TEXT (design §11 R3 — the phase's sharpest
    // risk). `ex.Message.Contains("does not have a property matching")` would be
    // LOCALIZABLE (the BCL/ASP.NET resource strings are satellite-assembly
    // material), version-fragile, and — worst of all — its failure mode is
    // SILENT: it stops matching, mount goes back to returning 0, and nothing
    // looks broken. The frames below are METHOD IDENTITIES. They are not
    // localized, they are not reworded for clarity, and when Blazor renames one
    // the pin in ParameterBindingFaultTests reddens on the upgrade PR — which is
    // the moment a human is already reading the diff.
    //
    // FAIL DIRECTION. A stack with no recognizable frame classifies as NOT a
    // binding fault, so the renderer keeps today's log-and-continue posture.
    // That is deliberate: the failure mode of this predicate is "#164 is not
    // fixed for that fault", never "a recoverable fault crashed the app" — the
    // StrictErrors-in-production outcome #164 explicitly rules out.

    /// <summary>The Blazor methods that MAKE a fault a parameter-binding fault:
    /// the property-writing machinery behind <c>SetParametersAsync</c>.
    /// <list type="bullet">
    /// <item><c>ComponentProperties.SetProperties</c> — the writer itself; it is
    /// what throws for an unknown/unsettable incoming parameter name (internal
    /// type, and the only frame guaranteed to survive an optimized build: it is
    /// far too large to inline).</item>
    /// <item><c>ParameterView.SetParameterProperties</c> — its one-line PUBLIC
    /// caller, listed because a debug/JIT stack shows it and an inlining
    /// decision that erases it must not erase the classification.</item>
    /// </list>
    /// Deliberately NOT listed: <c>ComponentState.SupplyCombinedParameters</c>
    /// and <c>ComponentBase.SetParametersAsync</c>. They enclose the whole of
    /// parameter supply, including a component's own <c>SetParametersAsync</c>
    /// override — genuinely app code, and not the "always an author bug, never
    /// transient" class §6.2 scoped this to. Widening to them is a decision,
    /// not a tweak.</summary>
    internal static readonly string[] ParameterBindingFrames =
    [
        "Microsoft.AspNetCore.Components.Reflection.ComponentProperties.SetProperties",
        "Microsoft.AspNetCore.Components.ParameterView.SetParameterProperties",
    ];

    /// <summary>True when <paramref name="exception"/> (or anything in its inner
    /// chain) was raised inside Blazor's parameter-property writer — see
    /// <see cref="ParameterBindingFrames"/>.</summary>
    /// <remarks>Reads <c>Exception.StackTrace</c>, the recorded PROVENANCE of the
    /// throw, not <c>Message</c>. NativeAOT keeps member names in stack traces by
    /// default (the repo sets no <c>StackTraceSupport</c> anywhere, and
    /// <c>Exports.Init</c> already banks on ToString()'s stack surviving the
    /// C-ABI crossing); if a consumer ever trims them away, this returns false
    /// and the renderer falls back to log-and-continue. The chain walk is
    /// depth-capped so a cyclic/pathological InnerException cannot spin an error
    /// path.</remarks>
    internal static bool IsParameterBindingFault(Exception? exception)
    {
        for (int depth = 0; exception is not null && depth < 8; depth++)
        {
            if (exception is AggregateException aggregate)
            {
                foreach (Exception inner in aggregate.InnerExceptions)
                {
                    if (IsParameterBindingFault(inner))
                        return true;
                }
                return false;
            }

            string? stack = exception.StackTrace;
            if (stack is not null)
            {
                foreach (string frame in ParameterBindingFrames)
                {
                    if (stack.Contains(frame, StringComparison.Ordinal))
                        return true;
                }
            }

            exception = exception.InnerException;
        }

        return false;
    }
}

/// <summary>Thrown when the linked Blazor assembly's internal layout no longer matches the shape
/// this renderer reflects over.</summary>
/// <remarks>Not part of the supported public API: it escapes only from the renderer's
/// reflection-over-Blazor-internals seam (this file), which runs behind
/// <see cref="NativeRenderer"/>. A consumer would catch it only if it were driving the renderer
/// directly, which is unsupported. Public because the seam that throws it is reached from types
/// outside <c>BlazorInterop</c>'s accessibility. Tier NOT-API.</remarks>
// Fully qualified — see the note on NativeRenderer: System.ComponentModel.IComponent would
// collide with Microsoft.AspNetCore.Components.IComponent in this file.
[System.ComponentModel.EditorBrowsable(System.ComponentModel.EditorBrowsableState.Never)]
public sealed class BlazorVersionMismatchException : Exception
{
    public BlazorVersionMismatchException(string message) : base(message) { }
}

// ── ArrayRange<T> ────────────────────────────────────────────────────────────
// Array and Count are public readonly fields of ArrayRange<T>.

internal struct BnArrayRange<T>
{
    private ArrayRange<T> _range;

    public BnArrayRange(in ArrayRange<T> range) { _range = range; }

    public int Count => _range.Count;
    public ref T this[int i] => ref _range.Array[i];

    public Enumerator GetEnumerator() => new(in _range);

    public struct Enumerator
    {
        private ArrayRange<T> _range;
        private int _index;
        public Enumerator(in ArrayRange<T> range) { _range = range; _index = -1; }
        public bool MoveNext() => ++_index < _range.Count;
        public ref T Current => ref _range.Array[_index];
    }
}

// ── ArrayBuilderSegment<T> ───────────────────────────────────────────────────
// Array / Offset / Count are public on ArrayBuilderSegment<T>.

internal struct BnArrayBuilderSegment<T>
{
    private ArrayBuilderSegment<T> _seg;

    public BnArrayBuilderSegment(in ArrayBuilderSegment<T> seg) { _seg = seg; }

    public int Count => _seg.Count;
    public int Offset => _seg.Offset;
    public ref T this[int i] => ref _seg.Array[_seg.Offset + i];

    public Enumerator GetEnumerator() => new(in _seg);

    public struct Enumerator
    {
        private ArrayBuilderSegment<T> _seg;
        private int _index;
        public Enumerator(in ArrayBuilderSegment<T> seg) { _seg = seg; _index = -1; }
        public bool MoveNext() => ++_index < _seg.Count;
        public ref T Current => ref _seg.Array[_seg.Offset + _index];
    }
}

// ── RenderBatch ──────────────────────────────────────────────────────────────
// UpdatedComponents / ReferenceFrames / DisposedComponentIDs are public auto-
// properties on RenderBatch (which is a readonly struct).

internal ref struct BnRenderBatch
{
    private readonly ref readonly RenderBatch _batch;
    public BnRenderBatch(in RenderBatch batch) { _batch = ref batch; }

    public BnArrayRange<RenderTreeDiff>  UpdatedComponents    => new(_batch.UpdatedComponents);
    public BnArrayRange<RenderTreeFrame> ReferenceFrames      => new(_batch.ReferenceFrames);
    public BnArrayRange<int>             DisposedComponentIDs => new(_batch.DisposedComponentIDs);
    public BnArrayRange<ulong>           DisposedEventHandlerIDs => new(_batch.DisposedEventHandlerIDs);
}

// ── RenderTreeDiff ───────────────────────────────────────────────────────────
// ComponentId / Edits are public readonly fields.

internal ref struct BnRenderTreeDiff
{
    private readonly ref readonly RenderTreeDiff _diff;
    public BnRenderTreeDiff(in RenderTreeDiff diff) { _diff = ref diff; }

    public int ComponentId => _diff.ComponentId;
    public BnArrayBuilderSegment<RenderTreeEdit> Edits => new(_diff.Edits);
}

// ── RenderTreeEdit ───────────────────────────────────────────────────────────
// Type / SiblingIndex / ReferenceFrameIndex / RemovedAttributeName are public
// readonly fields of the StructLayout-Explicit RenderTreeEdit.

internal struct BnRenderTreeEdit
{
    private RenderTreeEdit _edit;
    public BnRenderTreeEdit(in RenderTreeEdit edit) { _edit = edit; }

    public int     Type                  => (int)_edit.Type;
    public int     ReferenceFrameIndex   => _edit.ReferenceFrameIndex;
    public int     SiblingIndex          => _edit.SiblingIndex;
    public string? RemovedAttributeName  => _edit.RemovedAttributeName;
}

// ── RenderTreeFrame ──────────────────────────────────────────────────────────
// The *Field fields are internal but the public property wrappers cover every
// piece of data the renderer reads. RenderTreeFrame is a non-readonly struct
// with StructLayout(Explicit); we keep ref semantics so we don't copy
// 40-plus-byte structs in the hot loop.

internal ref struct BnRenderTreeFrame
{
    private readonly ref RenderTreeFrame _frame;
    public BnRenderTreeFrame(ref RenderTreeFrame frame) { _frame = ref frame; }

    public RenderTreeFrameType FrameType                => _frame.FrameType;
    public string?             ElementName              => _frame.ElementName;
    public int                 ElementSubtreeLength     => _frame.ElementSubtreeLength;
    public int                 ComponentSubtreeLength   => _frame.ComponentSubtreeLength;
    public int                 ComponentId              => _frame.ComponentId;
    public int                 RegionSubtreeLength      => _frame.RegionSubtreeLength;
    public string?             AttributeName            => _frame.AttributeName;
    public object?             AttributeValue           => _frame.AttributeValue;
    public ulong               AttributeEventHandlerId  => _frame.AttributeEventHandlerId;
    // Phase 16.3: the frame's sequence number, half of the slow-handler call-site key.
    public int                 Sequence                 => _frame.Sequence;
    public string?             TextContent              => _frame.TextContent;
    // Phase 7.0: the Razor compiler emits Markup frames (inter-element
    // whitespace at minimum) — the walk's Markup arm reads the content to
    // split whitespace (slot, no patch) from raw HTML (contract violation).
    public string?             MarkupContent            => _frame.MarkupContent;
}

internal static class RefAccessors
{
    // The one true UnsafeAccessor: Renderer.DispatchEventAsync takes an
    // internal EventFieldInfo type that we cannot reference directly.
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "DispatchEventAsync")]
    public static extern Task DispatchEventAsync(
        BlazorRenderer renderer,
        ulong eventHandlerId,
        [UnsafeAccessorType("Microsoft.AspNetCore.Components.RenderTree.EventFieldInfo, Microsoft.AspNetCore.Components")]
        object? fieldInfo,
        EventArgs eventArgs);

    // Phase 16.3: EventCallback.Delegate is internal. Blazor stores an element's
    // event attribute either as the raw delegate or, when the delegate's target is not
    // the receiver (a lambda's closure), as a boxed EventCallback; this reads the
    // delegate out of the latter (verified in VerifyAccessors).
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "Delegate")]
    public static extern ref MulticastDelegate? EventCallbackDelegate(ref EventCallback callback);

    // Phase 4.2: StateHasChanged is protected on ComponentBase — the
    // test-only re-render seam calls it through this accessor (verified in
    // VerifyAccessors like DispatchEventAsync above).
    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "StateHasChanged")]
    public static extern void StateHasChanged(ComponentBase component);

    // Phase 18.2 (#500): ComponentBase._hasPendingQueuedRender is private. StateHasChanged sets
    // it when it enqueues a render and the render fragment clears it as the render starts
    // (verified in VerifyAccessors).
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_hasPendingQueuedRender")]
    public static extern ref bool HasPendingQueuedRender(ComponentBase component);

    // Phase 19.5 (#593): RenderBatchBuilder is internal. The dropped-batch call-site prune reads
    // the builder's disposed handler ids through these; the builder itself comes from
    // BlazorInterop.s_batchBuilderField, by reflection (see there for why). Verified in
    // VerifyAccessors, which runs the constructor and the getter on a fresh builder.
    [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
    [return: UnsafeAccessorType(BlazorInterop.RenderBatchBuilderTypeName)]
    public static extern object NewRenderBatchBuilder();

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_DisposedEventHandlerIds")]
    [return: UnsafeAccessorType(ArrayBuilderAccessors<ulong>.ClosedTypeName)]
    public static extern object DisposedEventHandlerIds(
        [UnsafeAccessorType(BlazorInterop.RenderBatchBuilderTypeName)] object builder);
}

/// <summary>Phase 19.5 (#593): Blazor's internal <c>ArrayBuilder&lt;T&gt;</c>. The accessors sit in a
/// class generic over the same <c>T</c>, the shape a generic target's accessor needs, and name the
/// target with <c>!0</c>, this class's type parameter. Verified in VerifyAccessors for
/// <c>T = ulong</c>, the only instantiation used.</summary>
internal static class ArrayBuilderAccessors<T>
{
    private const string OpenTypeName =
        "Microsoft.AspNetCore.Components.RenderTree.ArrayBuilder`1[[!0]], Microsoft.AspNetCore.Components";

    /// <summary>The <c>ArrayBuilder&lt;ulong&gt;</c> name, for an accessor outside this class that
    /// returns one.</summary>
    internal const string ClosedTypeName =
        "Microsoft.AspNetCore.Components.RenderTree.ArrayBuilder`1[[System.UInt64, System.Private.CoreLib]], Microsoft.AspNetCore.Components";

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Buffer")]
    public static extern T[] Buffer([UnsafeAccessorType(OpenTypeName)] object builder);

    [UnsafeAccessor(UnsafeAccessorKind.Method, Name = "get_Count")]
    public static extern int Count([UnsafeAccessorType(OpenTypeName)] object builder);
}
