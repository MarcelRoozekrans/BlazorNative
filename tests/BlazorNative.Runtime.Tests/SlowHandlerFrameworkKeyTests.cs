using System.Diagnostics;
using BlazorNative.Components;
using BlazorNative.Core;
using BlazorNative.Renderer;
using BlazorNative.Runtime;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Xunit;

namespace BlazorNative.Runtime.Tests;

// ─────────────────────────────────────────────────────────────────────────────
// Phase 19.6 (record row E20, N15) — the FRAMEWORK slow-handler key is per call
// site, not per instance.
//
// When a slow handler's method is framework code and no app delegate is reachable
// through IForwardsUiEvent, NativeRenderer.HandlerCallSite.Resolve keys the warning
// by the framework method combined with the tree owner: component type, frame
// sequence and event. Every instance of one wrapper runs its handler from the same
// line of the wrapper's own tree, so every instance shares one key and an app with
// many bare wrappers gets one warning, not one per instance.
//
// SlowHandlerWarningTests.AWrapperWithNoAppCallback_StillKeysByItsCallSite pins the
// framework key's NAME with one bare BnCheckbox; no fact there dispatches two
// instances, so a key that also carried the instance (mutant E20) stayed green. This
// fact lives in its own file with its own probe so the sequence numbers and lines
// that other pins' recorded reds cite in SlowHandlerWarningTests stay unchanged.
//
// DOES NOT COVER: wrappers other than BnCheckbox, events other than change, and
// framework handlers outside BlazorNative.Components (Blazor's @bind binder lambda),
// whose per-call-site split is pinned in SlowHandlerWarningTests.
// ─────────────────────────────────────────────────────────────────────────────

[Collection("host-session")]
public sealed class SlowHandlerFrameworkKeyTests
{
    /// <summary>How far the clock jumps on each read once a dispatch is to be slow: five
    /// times the budget, so a single pair of reads is far over it.</summary>
    private static readonly int SlowMs = 5 * NativeRenderer.SlowHandlerBudget;

    private static string Change(string payload) => $$"""{"name":"change","payload":"{{payload}}"}""";

    private static int Dispatch(int handlerId, string args) => Exports.DispatchEventCore((ulong)handlerId, args);

    /// <summary>A production-mode session mounting <see cref="TwoBareCheckboxes"/>, capturing
    /// frames and BnLog at the default level. A minimal copy of SlowHandlerWarningTests'
    /// Session, which is private to that class.</summary>
    private sealed class Session : IDisposable
    {
        private readonly Func<NativeRenderer, int> _demo;
        private readonly Action<BnLogLevel, string, string>? _sink = BnLog.Sink;
        private readonly BnLogLevel _level = BnLog.Level;
        private readonly List<RenderFrame> _frames = new();
        private readonly List<string> _log = new();
        private long _ticks = 1_000_000;

        /// <summary>When set, every clock read advances the clock by <see cref="SlowMs"/>
        /// before returning it.</summary>
        public volatile bool Jumping;

        public NativeRenderer Renderer { get; }

        /// <summary>The clock's reading in milliseconds, without advancing it.</summary>
        public long ElapsedMs => Interlocked.Read(ref _ticks) * 1000 / Stopwatch.Frequency;

        public Session()
        {
            FakeShellHost.Reset();
            NativeShellBridge.Register(FakeShellHost.BuildCallbacks());
            HostSession.ResetForTests();
            _demo = HostSession.ReplaceRegistryEntryForTests("BnDemo", r => r.Mount<TwoBareCheckboxes>());
            Renderer = HostSession.EnsureSession();
            Renderer.StrictErrors = false;
            Renderer.TimestampForTests = Now;
            Renderer.Frames += (f, _) => { lock (_frames) _frames.Add(f); return ValueTask.CompletedTask; };
            Assert.Equal(0, HostSession.TryMount("BnDemo"));
            BnLog.Level = BnLog.DefaultLevel;
            BnLog.Sink = (_, category, message) => { lock (_log) _log.Add($"{category}: {message}"); };
        }

        private long Now()
        {
            if (Jumping)
                Interlocked.Add(ref _ticks, SlowMs * Stopwatch.Frequency / 1000);
            return Interlocked.Read(ref _ticks);
        }

        public string[] SlowLines()
        {
            lock (_log)
                return _log.Where(l => l.Contains(NativeRenderer.SlowHandlerLogLabel)).ToArray();
        }

        /// <summary>The live <paramref name="eventName"/> handler on the
        /// <paramref name="nth"/> node of type <paramref name="nodeType"/>, in creation order.</summary>
        public int HandlerOnNode(string nodeType, string eventName, int nth)
        {
            List<RenderFrame> all;
            lock (_frames) all = _frames.ToList();
            int[] nodes = all.SelectMany(f => f.Patches).OfType<CreateNodePatch>()
                .Where(p => p.NodeType == nodeType).Select(p => p.NodeId).ToArray();
            if (nodes.Length <= nth)
                throw new Xunit.Sdk.XunitException(
                    $"only {nodes.Length} '{nodeType}' nodes were created, not {nth + 1}. TwoBareCheckboxes moved; "
                    + "re-point this pin deliberately.");
            for (int i = all.Count - 1; i >= 0; i--)
            {
                AttachEventPatch? attach = all[i].Patches.OfType<AttachEventPatch>()
                    .LastOrDefault(p => p.NodeId == nodes[nth] && p.EventName == eventName);
                if (attach is not null)
                    return attach.HandlerId;
            }
            throw new Xunit.Sdk.XunitException($"'{nodeType}' node {nodes[nth]} never had a '{eventName}' handler.");
        }

        public void Dispose()
        {
            BnLog.Sink = _sink;
            BnLog.Level = _level;
            HostSession.ReplaceRegistryEntryForTests("BnDemo", _demo);
            HostSession.ResetForTests();
            NativeShellBridge.ResetForTests();
        }
    }

    /// <summary>Two instances of one wrapper, BnCheckbox, at two sequences of this probe,
    /// neither with an app callback. Each instance's change handler is BnCheckbox's own
    /// HandleChange, attached from the same line of BnCheckbox's own tree.</summary>
    private sealed class TwoBareCheckboxes : ComponentBase
    {
        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            b.OpenComponent<BnCheckbox>(0);
            b.CloseComponent();
            b.OpenComponent<BnCheckbox>(1);
            b.CloseComponent();
        }
    }

    /// <summary>Red when the framework key carries the wrapper's instance (E20): the two
    /// instances then warn twice.</summary>
    [Fact]
    public void TwoInstancesOfABareWrapper_ShareOneFrameworkKey_AndWarnOnce()
    {
        using var s = new Session();
        int first = s.HandlerOnNode("checkbox", "change", nth: 0);
        int second = s.HandlerOnNode("checkbox", "change", nth: 1);
        Assert.NotEqual(first, second); // two instances, two handlers
        s.Jumping = true;

        long before = s.ElapsedMs;
        Assert.Equal(0, Dispatch(first, Change("true")));
        long firstMs = s.ElapsedMs - before;
        before = s.ElapsedMs;
        Assert.Equal(0, Dispatch(s.HandlerOnNode("checkbox", "change", nth: 1), Change("true")));
        long secondMs = s.ElapsedMs - before;

        // Anchor: during each dispatch the renderer read the jumping clock at least twice,
        // so each was timed at SlowMs or more, five times the budget. Without it a dispatch
        // that never ran, or a clock that never jumped, gives fewer warnings and could pass
        // a weaker count below.
        Assert.True(firstMs >= 2 * SlowMs && secondMs >= 2 * SlowMs,
            $"the clock advanced {firstMs} ms and {secondMs} ms during the two dispatches; each needs at "
            + $"least {2 * SlowMs} ms, two jumping reads, to be timed over budget. A dispatch did not run, "
            + "the clock did not jump, or the timing moved off TimestampForTests, so this pin checked nothing.");
        string[] lines = s.SlowLines();
        Assert.True(lines.Length == 1,
            $"two instances of one bare BnCheckbox, both slow at the same call site, gave {lines.Length} "
            + "warnings, not 1. A framework handler is keyed per call site, its tree owner, sequence and "
            + "event; a key that also carries the wrapper instance warns once per instance:\n"
            + string.Join("\n", lines));
        Assert.Contains($"in {typeof(BnCheckbox).FullName} held", lines[0]);
    }
}
