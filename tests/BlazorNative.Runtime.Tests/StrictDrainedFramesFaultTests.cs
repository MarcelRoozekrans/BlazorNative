using System.Globalization;
using BlazorNative.Core;
using BlazorNative.Renderer;
using BlazorNative.Runtime;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Rendering;
using Xunit;

namespace BlazorNative.Runtime.Tests;

// ─────────────────────────────────────────────────────────────────────────────
// Phase 19.5 — #593 and #213 item 2: a drained Frames subscriber fault behind a parked fault is
// not logged a second time.
//
// An async Frames subscriber fault is logged when the pool thread captures it, and routed to
// HandleException at the top of the next batch's delivery, after UpdateDisplayAsync has closed
// the parking window. In strict mode it then rethrows at once out of the delivery. When that
// batch already parked a render fault, UpdateDisplayAsync's catch logs the delivery fault as
// the fault behind the parked one, unless it is the drained subscriber fault, which
// _drainedAsyncFramesFault marks: that one was logged at capture. The parked render fault
// surfaces either way; this file pins the one line.
//
// DOES NOT COVER:
//   - the capture itself and the drain with nothing parked. AsyncFramesFaultTests pins those;
//   - the NativeAOT build. This fact runs under the JIT.
// ─────────────────────────────────────────────────────────────────────────────

[Collection("host-session")]
public sealed class StrictDrainedFramesFaultTests
{
    private const string SubscriberMessage = "drained-subscriber-fault";
    private const string RenderMessage = "drained-render-fault";

    [Fact]
    public Task ADrainedSubscriberFault_BehindAParkedFault_IsLoggedOnce() => OffPool.Run(() =>
    {
        var frames = new List<RenderFrame>();
        var pending = new List<Task>();
        Action<ulong, string, Task>? previous = Exports.PendingDispatchObserver;
        Action<BnLogLevel, string, string>? sink = BnLog.Sink;
        BnLogLevel level = BnLog.Level;
        var errors = new List<string>();
        try
        {
            NativeRenderer renderer = FaultNoticeTests.StartSession(strict: true, frames);

            // The first frame's subscriber task cannot complete until the fact releases it, so the
            // renderer takes the async continuation and captures the fault on a pool thread. Every
            // later frame completes at once.
            var release = new TaskCompletionSource();
            int calls = 0;
            renderer.Frames += (_, _) => Interlocked.Increment(ref calls) == 1
                ? new ValueTask(FaultWhenReleased())
                : ValueTask.CompletedTask;
            async Task FaultWhenReleased()
            {
                await release.Task.ConfigureAwait(false);
                throw new InvalidOperationException(SubscriberMessage);
            }

            BnLog.Level = BnLogLevel.Warn;
            BnLog.Sink = (lvl, _, message) =>
            {
                if (lvl == BnLogLevel.Error)
                    lock (errors) errors.Add(message);
            };

            DrainedHost.Reset();
            renderer.Mount<DrainedHost>();
            release.SetResult();
            for (int i = 0; i < 200 && renderer.AsyncFramesFaultForTests is null; i++)
                Task.Delay(10).GetAwaiter().GetResult();
            Assert.True(renderer.AsyncFramesFaultForTests is not null,
                "anchor: the async Frames subscriber fault was never captured.");

            // One batch: the thrower's render fault parks, then the delivery drains the subscriber
            // fault, which strict mode rethrows out of the delivery behind the parked fault.
            Exception? thrown = Record.Exception(() => renderer.Dispatcher.InvokeAsync(() =>
            {
                DrainedThrower.ThrowWith = RenderMessage;
                DrainedHost.Instance!.Refresh();
            }).GetAwaiter().GetResult());

            Assert.True(renderer.AsyncFramesFaultForTests is null,
                "anchor: the batch's delivery did not drain the captured subscriber fault.");
            Assert.True(thrown is InvalidOperationException { Message: RenderMessage },
                "the parked render fault did not surface over the drained subscriber fault: got "
                + $"{thrown?.GetType().Name ?? "no exception"}: {thrown?.Message}");
            string[] lines;
            lock (errors) lines = errors.ToArray();
            int subscriberLines = lines.Count(m => m.Contains(SubscriberMessage, StringComparison.Ordinal));
            Assert.True(subscriberLines == 1,
                $"the drained subscriber fault was logged {subscriberLines} times, not once at its capture. Behind the "
                + "parked fault, UpdateDisplayAsync logged it again as the fault behind it. Lines: "
                + (lines.Length == 0 ? "(none)" : string.Join(" || ", lines.Select(e => e.Split('\n')[0]))));
        }
        finally
        {
            BnLog.Sink = sink;
            BnLog.Level = level;
            FaultNoticeTests.TearDown(pending, previous);
        }
    });

    // ── Components ──────────────────────────────────────────────────────────

    private sealed class DrainedHost : ComponentBase
    {
        public static DrainedHost? Instance;
        private int _generation;

        public static void Reset() { Instance = null; DrainedThrower.ThrowWith = null; }

        protected override void OnInitialized() => Instance = this;

        public void Refresh() { _generation++; StateHasChanged(); }

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            b.AddContent(0, "drained-" + _generation.ToString(CultureInfo.InvariantCulture));
            b.OpenComponent<DrainedThrower>(1);
            b.AddComponentParameter(2, nameof(DrainedThrower.Generation), _generation);
            b.CloseComponent();
        }
    }

    private sealed class DrainedThrower : ComponentBase
    {
        public static string? ThrowWith;
        [Parameter] public int Generation { get; set; }

        protected override void BuildRenderTree(RenderTreeBuilder b)
        {
            if (ThrowWith is { } message)
            {
                ThrowWith = null;
                throw new InvalidOperationException(message);
            }
            b.AddContent(0, "drained-thrower-" + Generation.ToString(CultureInfo.InvariantCulture));
        }
    }
}
