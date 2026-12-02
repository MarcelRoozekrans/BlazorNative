using BlazorNative.Components;
using BlazorNative.Core;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Microsoft.AspNetCore.Components.Web;

namespace BlazorNative.SampleApp;

// ─────────────────────────────────────────────────────────────────────────────
// DroppedBatchProbe — Phase 19.5 (#593): the page that proves, in the published
// NativeAOT library, that a dropped batch forgets the call sites of the handler ids it
// disposed. SCAFFOLDING, like SlowHandlerProbe: a Named mount-registry entry, not a
// routed page, so it has no menu row and no deep link.
//
// Shape:
//   root div
//     ├─ DroppedBatchArmArea
//     │    ├─ BnButton "Churn" → a CAPTURING LAMBDA, a new handler id on every render
//     │    ├─ BnButton "Arm"   → posts a render that makes the gate abort (below)
//     │    └─ DroppedBatchGate(Bad) → once Bad, a child given a parameter it does not declare
//     └─ DroppedBatchReportArea
//          ├─ BnButton "Report" → re-renders this area only, so the echo shows what was captured
//          ├─ BnButton "Done"   → puts the previous BnLog sink and level back
//          └─ BnText echo: "dropped-batch:<state>" then one "\n<line>" per captured line
//
// WHY "Arm" POSTS. A #164 parameter-binding fault inside a dispatch window is captured
// into that dispatch and its batch is delivered, so a click alone never drops a batch.
// Arm hands the render to a pool thread with the execution context's flow suppressed, and
// that thread posts it back with InvokeAsync, the shape a timer's work has. That render
// runs outside every window, the binding fault rethrows, and Blazor drops the batch. In
// that batch the area re-renders: the churning button first, which disposes its previous
// handler id, then the gate, which aborts. The renderer's prune then logs
// "dropped batch: forgot N call site(s)" at Debug.
//
// WHY THE ECHO READS A SINK AT DEBUG. The JVM lane cannot read the native process's
// stderr, so the report area installs a BnLog.Sink when it mounts and keeps every
// dropped-batch line. The line is Debug, below the default threshold, so the area also
// raises BnLog.Level to Debug. "Done" puts both back; a session retired without disposing
// its components never runs Dispose, so they would otherwise stay changed for the rest of
// the process. Dispose restores them too, for a probe torn down before Done.
//
// The report area is a separate component so that Report re-renders it alone: a re-render
// of the arm area after the abort would meet the gate's bad child again.
// ─────────────────────────────────────────────────────────────────────────────

internal sealed class DroppedBatchProbe : ComponentBase
{
    /// <summary>The echo's prefix, followed by the probe's state: idle, armed or aborted.</summary>
    internal const string EchoPrefix = "dropped-batch:";

    /// <summary>The start of the renderer's Debug line for a dropped batch's prune. Mirrors
    /// NativeRenderer.DroppedBatchForgotLogPrefix, which this assembly cannot see.</summary>
    internal const string ForgotLinePrefix = "dropped batch: forgot ";

    private readonly DroppedBatchProbeState _state = new();

    protected override void BuildRenderTree(RenderTreeBuilder b)
    {
        b.OpenElement(0, "div");
        b.OpenComponent<DroppedBatchArmArea>(1);
        b.AddComponentParameter(2, nameof(DroppedBatchArmArea.State), _state);
        b.CloseComponent();
        b.OpenComponent<DroppedBatchReportArea>(3);
        b.AddComponentParameter(4, nameof(DroppedBatchReportArea.State), _state);
        b.CloseComponent();
        b.CloseElement();
    }
}

/// <summary>What the two areas share: the probe's state and the captured lines. Written on
/// the render thread and, for the state, on the pool thread Arm uses; read on the render
/// thread. Guarded by its own lock.</summary>
internal sealed class DroppedBatchProbeState
{
    private readonly object _gate = new();
    private readonly List<string> _lines = new();
    private string _state = "idle";

    public void SetState(string state) { lock (_gate) _state = state; }

    public void Add(string line) { lock (_gate) _lines.Add(line); }

    public string Echo()
    {
        lock (_gate)
            return DroppedBatchProbe.EchoPrefix + _state + string.Concat(_lines.Select(l => "\n" + l));
    }
}

internal sealed class DroppedBatchArmArea : ComponentBase
{
    [Parameter] public DroppedBatchProbeState State { get; set; } = null!;

    private bool _bad;
    private int _churns;

    private void Arm()
    {
        State.SetState("armed");
        using (ExecutionContext.SuppressFlow())
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await InvokeAsync(() =>
                    {
                        _bad = true;
                        StateHasChanged();
                    });
                    State.SetState("not-aborted");
                }
                catch (InvalidOperationException)
                {
                    // The #164 abort: the gate's child was given a parameter it does not declare.
                    State.SetState("aborted");
                }
            });
        }
    }

    protected override void BuildRenderTree(RenderTreeBuilder b)
    {
        int churns = _churns;
        b.OpenComponent<BnButton>(0);
        b.AddComponentParameter(1, nameof(BnButton.Label), "Churn");
        b.AddComponentParameter(2, nameof(BnButton.OnClick),
            EventCallback.Factory.Create<MouseEventArgs>(this, () => _churns = churns + 1));
        b.CloseComponent();

        b.OpenComponent<BnButton>(3);
        b.AddComponentParameter(4, nameof(BnButton.Label), "Arm");
        b.AddComponentParameter(5, nameof(BnButton.OnClick),
            EventCallback.Factory.Create<MouseEventArgs>(this, Arm));
        b.CloseComponent();

        b.OpenComponent<DroppedBatchGate>(6);
        b.AddComponentParameter(7, nameof(DroppedBatchGate.Bad), _bad);
        b.CloseComponent();
    }
}

internal sealed class DroppedBatchGate : ComponentBase
{
    [Parameter] public bool Bad { get; set; }

    protected override void BuildRenderTree(RenderTreeBuilder b)
    {
        if (!Bad)
            return;
        // Deliberately undeclared: the #164 parameter-binding fault this probe exists to raise.
        b.OpenComponent<DroppedBatchUndeclaring>(0);
        b.AddComponentParameter(1, "NotAParameter", 1);
        b.CloseComponent();
    }
}

internal sealed class DroppedBatchUndeclaring : ComponentBase
{
    protected override void BuildRenderTree(RenderTreeBuilder b) { }
}

internal sealed class DroppedBatchReportArea : ComponentBase, IDisposable
{
    [Parameter] public DroppedBatchProbeState State { get; set; } = null!;

    private Action<BnLogLevel, string, string>? _previousSink;
    private BnLogLevel _previousLevel;

    protected override void OnInitialized()
    {
        _previousSink = BnLog.Sink;
        _previousLevel = BnLog.Level;
        BnLog.Sink = Capture;
        BnLog.Level = BnLogLevel.Debug;
    }

    private void Capture(BnLogLevel level, string category, string message)
    {
        if (message.StartsWith(DroppedBatchProbe.ForgotLinePrefix, StringComparison.Ordinal))
            State.Add(message);
        // Forward only what the replaced threshold would have let through, so raising the level
        // for this probe adds no Debug noise downstream.
        if (!IsWithin(level, _previousLevel))
            return;
        if (_previousSink is { } previous)
            previous(level, category, message);
        else
            Console.Error.WriteLine(BnLog.FormatLine(level, category, message));
    }

    /// <summary>Whether <paramref name="level"/> is at <paramref name="threshold"/> or more severe.</summary>
    private static bool IsWithin(BnLogLevel level, BnLogLevel threshold) => (int)level <= (int)threshold;

    private void Report() { }

    private void Done() => Restore();

    /// <summary>Puts the replaced sink and level back, unless something else has replaced our
    /// sink since.</summary>
    private void Restore()
    {
        if (BnLog.Sink == (Action<BnLogLevel, string, string>)Capture)
        {
            BnLog.Sink = _previousSink;
            BnLog.Level = _previousLevel;
        }
    }

    protected override void BuildRenderTree(RenderTreeBuilder b)
    {
        b.OpenComponent<BnButton>(0);
        b.AddComponentParameter(1, nameof(BnButton.Label), "Report");
        b.AddComponentParameter(2, nameof(BnButton.OnClick),
            EventCallback.Factory.Create<MouseEventArgs>(this, Report));
        b.CloseComponent();

        b.OpenComponent<BnButton>(3);
        b.AddComponentParameter(4, nameof(BnButton.Label), "Done");
        b.AddComponentParameter(5, nameof(BnButton.OnClick),
            EventCallback.Factory.Create<MouseEventArgs>(this, Done));
        b.CloseComponent();

        b.OpenComponent<BnText>(6);
        b.AddComponentParameter(7, nameof(BnText.Text), State.Echo());
        b.CloseComponent();
    }

    public void Dispose() => Restore();
}
