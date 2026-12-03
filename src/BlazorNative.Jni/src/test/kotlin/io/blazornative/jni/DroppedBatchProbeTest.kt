package io.blazornative.jni

import org.junit.jupiter.api.Assertions.assertEquals
import org.junit.jupiter.api.Assertions.assertTrue
import org.junit.jupiter.api.Test
import java.util.Collections

/**
 * Phase 19.5 (#593) — a dropped batch forgets the call sites of the handler ids it disposed,
 * in the published NativeAOT dll.
 *
 * When a #164 parameter-binding fault aborts a batch, the renderer reads the batch's disposed
 * handler ids out of Blazor's internal batch builder before Blazor clears it, and removes their
 * call sites. The read takes the builder from `Renderer._batchBuilder` by reflection, because a
 * .NET 10 `[UnsafeAccessorType]` cannot type a field accessor's return, and the rest through
 * `[UnsafeAccessor]`. The .NET suite runs that read on CoreCLR only; load-time verification in the
 * dll proves the field is kept but never runs `GetValue`. This test runs it in the published dll.
 *
 * The sample's DroppedBatchProbe has a churning BnButton, whose handler is a new lambda on every
 * render, and an "Arm" button that posts a render outside any dispatch window. In that render the
 * churning button re-renders first, disposing its previous handler id, and then a gate inserts a
 * child with a parameter it does not declare, which aborts the batch. The renderer's prune logs
 * "dropped batch: forgot N call site(s)" at Debug; the probe raises the level, captures the line
 * through a BnLog sink and echoes it in a BnText when "Report" re-renders. "Done" puts the sink and
 * level back, so the probe does not outlive this test in the shared JVM process.
 *
 * Arm's render is posted, so it can land after Arm's dispatch returns: the test clicks Report
 * until the echo shows the abort, within a deadline.
 *
 * DOES NOT COVER: the strict-mode rethrow, which 19.5 Task 2 reworks; the Android and iOS builds,
 * which use the same compiler but are not measured here; the host's views, since #164's abort drops
 * its frame by design and only the next frame's removes for the components it disposed recover any,
 * pinned on CoreCLR by DroppedBatchDisposedViewsTests.
 */
class DroppedBatchProbeTest {

    private companion object {
        const val ECHO_PREFIX = "dropped-batch:"
        const val DEADLINE_MS = 10_000L
        val FORGOT_LINE = Regex("""^dropped batch: forgot (\d+) call site\(s\)$""")
    }

    @Test
    fun a_binding_abort_in_the_published_dll_forgets_the_call_sites_its_batch_disposed() {
        val frames = Collections.synchronizedList(mutableListOf<RenderFrame>())
        val runtime = BlazorNativeRuntime(onFrame = { frames.add(it) }, onError = { _, _ -> })
        runtime.start(componentName = "DroppedBatchProbe", platformOs = "test-host", bridge = NoopBridge)
        var done: Int? = null
        try {
            val mount = frames.first()
            // Done first: if a lookup below throws, finally still restores the probe's sink and level.
            done = clickHandlerOn(mount, containerOfText(mount, "Done"))
            val arm = clickHandlerOn(mount, containerOfText(mount, "Arm"))
            val report = clickHandlerOn(mount, containerOfText(mount, "Report"))
            // Anchor: the echo starts idle, so any line below came from Arm's render.
            assertEquals("${ECHO_PREFIX}idle", latestEcho(frames), "anchor: the probe's echo did not start idle")

            assertEquals(0, runtime.dispatchEventBlocking(arm, "click"), "the Arm click did not complete")
            var echo = latestEcho(frames)
            val deadline = System.currentTimeMillis() + DEADLINE_MS
            while (!echo.startsWith("${ECHO_PREFIX}aborted") && !echo.startsWith("${ECHO_PREFIX}not-aborted") &&
                System.currentTimeMillis() < deadline) {
                assertEquals(0, runtime.dispatchEventBlocking(report, "click"), "a Report click did not complete")
                echo = latestEcho(frames)
            }

            val lines = echo.split("\n")
            assertEquals("${ECHO_PREFIX}aborted", lines[0],
                "anchor: the probe's posted render did not end in the #164 binding abort. Either no batch was " +
                    "dropped, or a throw inside the prune or the reflective batch-builder read was routed as a " +
                    "render fault and swallowed the abort, which 'not-aborted' shows. Echo: $echo")
            assertEquals(2, lines.size,
                "the published dll logged ${lines.size - 1} dropped-batch prune lines, not one: the aborted " +
                    "batch's disposed handler ids were not read from Blazor's batch builder, or not pruned, " +
                    "under NativeAOT. Echo: $echo")
            val forgot = FORGOT_LINE.matchEntire(lines[1])
            assertTrue(forgot != null && forgot.groupValues[1].toInt() >= 1,
                "the prune line is not 'dropped batch: forgot N call site(s)' with N >= 1, so the dropped " +
                    "batch's call sites were not forgotten in the NativeAOT dll. Got: ${lines[1]}")
        } finally {
            done?.let { runtime.dispatchEventBlocking(it, "click") }
            runtime.retire()
        }
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private object NoopBridge : ShellBridgeHandlers {
        override fun navigate(route: String) {}
        override fun currentRoute(): String = "/"
        override fun storageRead(key: String): String? = null
        override fun storageWrite(key: String, value: String) {}
        override fun storageDelete(key: String) {}
        override fun fetchBegin(requestId: Long, request: BridgeFetchRequest) {
            BridgeFetchCompleter.completeFailure(requestId, "DroppedBatchProbeTest performs no fetch")
        }
        override fun clipboardRead(): String = ""
        override fun clipboardWrite(text: String) {}
        override fun share(text: String) {}
        override fun hostCallBegin(requestId: Long, op: Int, argsJson: String) {
            BridgeHostCallCompleter.complete(requestId, HostCallStatus.ERROR, null)
        }
    }

    private fun latestEcho(frames: List<RenderFrame>): String {
        val snapshot = synchronized(frames) { frames.toList() }
        return checkNotNull(
            snapshot.flatMap { it.patches.filterIsInstance<RenderPatch.ReplaceText>() }
                .lastOrNull { it.text.startsWith(ECHO_PREFIX) }
        ) { "no frame carried the probe's '$ECHO_PREFIX' echo; has DroppedBatchProbe moved?" }.text
    }

    private fun createOf(frame: RenderFrame, nodeId: Int): RenderPatch.CreateNode =
        checkNotNull(
            frame.patches.filterIsInstance<RenderPatch.CreateNode>().singleOrNull { it.nodeId == nodeId }
        ) { "expected exactly one CreateNode for node $nodeId; got ${frame.patches}" }

    private fun containerOfText(frame: RenderFrame, text: String): Int {
        val t = checkNotNull(
            frame.patches.filterIsInstance<RenderPatch.ReplaceText>().singleOrNull { it.text == text }
        ) { "expected exactly one ReplaceText '$text'; got ${frame.patches}" }
        return checkNotNull(createOf(frame, t.nodeId).parentId) { "text '$text' node must have a parent" }
    }

    private fun clickHandlerOn(frame: RenderFrame, nodeId: Int): Int =
        checkNotNull(
            frame.patches.filterIsInstance<RenderPatch.AttachEvent>()
                .singleOrNull { it.nodeId == nodeId && it.eventName == "click" }
        ) { "expected exactly one click AttachEvent on node $nodeId; got ${frame.patches}" }.handlerId
}
