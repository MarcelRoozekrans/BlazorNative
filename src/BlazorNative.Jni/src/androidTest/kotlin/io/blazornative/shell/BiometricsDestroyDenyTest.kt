package io.blazornative.shell

import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import io.blazornative.jni.BiometricStatus
import io.blazornative.jni.HostCallOp
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith
import java.util.Collections
import java.util.concurrent.CountDownLatch
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicLong

/**
 * Phase 19.5 (#600) — a final destroy cancels a pending biometrics `authenticate`, and the request
 * completes exactly once.
 *
 * A non-configuration destroy can drop a prompt's answer, measured in the 18.3 record §1, so an
 * `authenticate` whose prompt was up when its Activity finished used to hang. Since 19.5 the
 * request registers a pending entry before its gate, a final destroy completes every pending entry
 * of its bridge's predecessor chain `Cancelled`, and every completion path claims the entry first,
 * so a late answer completes nothing. A destroy that lands before the gate is caught by the gate's
 * own destroyed-Activity check, which now answers `Cancelled` as well.
 *
 * The bridges here are the test's own, the destroys call AndroidShellBridge's entry point directly,
 * and the prompt is held at biometricGateHook, as AndroidHostCallContractTest and
 * PromptOwnershipChainTest do. No secure-storage key is used, so no lock-screen PIN is needed.
 * Request ids start at 4_000_000_000, apart from the other suites' ranges.
 *
 * DOES NOT COVER: a real system prompt, and cancelAuthentication on it, whose ERROR_CANCELED
 * answer takes the same claimed onDenied path the hook's late deny takes here; the destroyed-
 * Activity check on main, which needs a real prompt; MainActivity's hand-over, which
 * SecureHoldAcrossRecreationAndroidTest drives for the chain. iOS is not affected: it never
 * recreates its root view controller.
 */
@RunWith(AndroidJUnit4::class)
class BiometricsDestroyDenyTest {

    private data class Completion(val requestId: Long, val status: Int)

    /** Every bridge a test builds. [cleanup] destroys each of them. */
    private val bridges: MutableList<AndroidShellBridge> = Collections.synchronizedList(mutableListOf())
    private val completions: MutableList<Completion> = Collections.synchronizedList(mutableListOf())
    private val gates = LinkedBlockingQueue<AndroidShellBridge.BiometricGate>()
    /** A bridge no test destroys before [cleanup] and no chain names, used only to drain. */
    private lateinit var own: AndroidShellBridge

    companion object {
        /** Process-wide, so no two tests ever share a request id. */
        private val ids = AtomicLong(4_000_000_000L)
        private const val AUTHENTICATE = """{"action":"authenticate","reason":"test"}"""
    }

    @Before
    fun setup() {
        AndroidShellBridge.resetHostCallContractForTest()
        AndroidShellBridge.completeHookForTest = { id, status, _, _ -> completions.add(Completion(id, status)) }
        AndroidShellBridge.biometricGateHook = { g -> gates.add(g) }
        own = AndroidShellBridge(InstrumentationRegistry.getInstrumentation().targetContext) { _, _ -> }
    }

    @After
    fun cleanup() {
        // A failed pin can leave the biometrics executor held: release it first, so the destroys
        // below can reach every request.
        AndroidShellBridge.workGateForTest?.countDown()
        for (each in synchronized(bridges) { bridges.toList() }) {
            onMain { each.onHostActivityDestroyed(isChangingConfigurations = false) }
        }
        for (each in synchronized(bridges) { bridges.toList() }) each.drainForTest()
        own.drainForTest()
        AndroidShellBridge.resetHostCallContractForTest()
    }

    private fun newBridge(): AndroidShellBridge =
        AndroidShellBridge(InstrumentationRegistry.getInstrumentation().targetContext) { _, _ -> }.also { bridges.add(it) }

    private fun onMain(block: () -> Unit) = InstrumentationRegistry.getInstrumentation().runOnMainSync { block() }

    private fun authenticate(on: AndroidShellBridge): Long {
        val id = ids.getAndIncrement()
        on.hostCallBegin(id, HostCallOp.BIOMETRICS, AUTHENTICATE)
        return id
    }

    private fun awaitGate(what: String): AndroidShellBridge.BiometricGate {
        val gate = gates.poll(10, TimeUnit.SECONDS)
        assertNotNull("anchor: the $what never reached the prompt", gate)
        return gate!!
    }

    /** Every completion for [id] as it stands now, without waiting. */
    private fun completionsNow(id: Long): List<Completion> =
        synchronized(completions) { completions.filter { it.requestId == id } }

    private fun completionFor(id: Long, timeoutMs: Long = 10_000): Completion? {
        val deadline = System.currentTimeMillis() + timeoutMs
        while (System.currentTimeMillis() < deadline) {
            completionsNow(id).firstOrNull()?.let { return it }
            Thread.sleep(10)
        }
        return null
    }

    /** Waits for the deny work queued so far, twice, as PromptOwnershipChainTest's settle does: a
     * destroy's deny runs on the process-wide secure-storage executor, which drainForTest drains. */
    private fun settle() {
        assertTrue("the executors did not drain within 5 s; a negative check would read too early", own.drainForTest())
        assertTrue("the executors did not drain within 5 s; a negative check would read too early", own.drainForTest())
    }

    @Test
    fun a_final_destroy_cancels_a_pending_authenticate_and_ignores_its_late_answer() {
        val bridge = newBridge()
        val id = authenticate(on = bridge)
        val gate = awaitGate("authenticate")
        settle()
        assertTrue("anchor: the authenticate completed before any answer or destroy", completionsNow(id).isEmpty())

        onMain { bridge.onHostActivityDestroyed(isChangingConfigurations = false) }
        assertEquals("a final destroy left a pending authenticate unanswered: its await hangs (#600)",
            BiometricStatus.CANCELLED, completionFor(id)?.status)

        // The real prompt answers on main, as cancelAuthentication's ERROR_CANCELED would; so do these.
        onMain { gate.deny(BiometricStatus.LOCKED_OUT) }
        onMain { gate.succeed() }
        settle()
        assertEquals("a late answer after the destroy's deny completed the authenticate again: " +
            "it must complete exactly once (#600), got ${completionsNow(id)}",
            1, completionsNow(id).size)
        assertEquals("the destroy's deny left the cancelled authenticate registered: its claim did not remove it (#600)",
            0, bridge.pendingAuthCountForTest())
    }

    @Test
    fun a_successful_authenticate_leaves_no_pending_entry() {
        // The common path: the prompt answers success. Its claim must remove the entry, or every
        // authenticate would leave one behind on its bridge for the bridge's whole life.
        val bridge = newBridge()
        val id = authenticate(on = bridge)
        val gate = awaitGate("authenticate")
        assertEquals("anchor: the authenticate waiting at its prompt is not registered",
            1, bridge.pendingAuthCountForTest())

        onMain { gate.succeed() }
        assertEquals("anchor: the hook's success did not complete the authenticate Authenticated",
            BiometricStatus.AUTHENTICATED, completionFor(id)?.status)
        assertEquals("an answered authenticate stayed registered: its claim did not remove it (#600)",
            0, bridge.pendingAuthCountForTest())
    }

    @Test
    fun a_destroy_before_the_gate_cancels_the_authenticate() {
        val bridge = newBridge()
        val held = CountDownLatch(1)
        val reached = CountDownLatch(1)
        AndroidShellBridge.workGateForTest = held
        AndroidShellBridge.gateReachedForTest = reached
        val id = authenticate(on = bridge)
        assertTrue("anchor: the authenticate never reached the work gate, so it was not held",
            reached.await(10, TimeUnit.SECONDS))

        onMain { bridge.onHostActivityDestroyed(isChangingConfigurations = false) }
        settle()
        assertTrue("anchor: the authenticate completed while it was held before its registration",
            completionsNow(id).isEmpty())

        held.countDown()
        assertEquals("an authenticate that reached its gate after a final destroy did not complete Cancelled (#600)",
            BiometricStatus.CANCELLED, completionFor(id)?.status)
        assertNull("the authenticate reached the prompt after its Activity was destroyed", gates.poll())
    }

    @Test
    fun a_rotated_authenticate_is_cancelled_by_its_chain_not_by_an_unrelated_destroy() {
        // Instance A rotates with its prompt up, and A' takes A over. X is another live instance,
        // which is then finished. X's destroy drops nothing of A's prompt and must not cancel it;
        // A''s finish must.
        val a = newBridge()
        val a2 = newBridge()
        val x = newBridge()
        val id = authenticate(on = a)
        awaitGate("authenticate on the rotated bridge")

        onMain { a.onHostActivityDestroyed(isChangingConfigurations = true) }
        onMain { a2.takeOver(a) }
        settle()
        assertTrue("anchor: a rotation answered the authenticate, which androidx keeps up across a configuration change",
            completionsNow(id).isEmpty())
        onMain { x.onHostActivityDestroyed(isChangingConfigurations = false) }
        settle()
        assertTrue("an unrelated instance's final destroy cancelled an authenticate whose new owner is alive (#600)",
            completionsNow(id).isEmpty())

        onMain { a2.onHostActivityDestroyed(isChangingConfigurations = false) }
        assertEquals("the final destroy of the bridge that took the rotated one over did not cancel its " +
            "authenticate: its await hangs (#600)",
            BiometricStatus.CANCELLED, completionFor(id)?.status)
    }
}
