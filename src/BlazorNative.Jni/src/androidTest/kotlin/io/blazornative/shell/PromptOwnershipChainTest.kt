package io.blazornative.shell

import androidx.test.ext.junit.runners.AndroidJUnit4
import androidx.test.platform.app.InstrumentationRegistry
import io.blazornative.jni.HostCallOp
import io.blazornative.jni.SecureStorageStatus
import org.junit.After
import org.junit.Assert.assertEquals
import org.junit.Assert.assertNotNull
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Before
import org.junit.Test
import org.junit.runner.RunWith
import java.util.Collections
import java.util.concurrent.LinkedBlockingQueue
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicLong
import java.util.concurrent.atomic.AtomicReference

/**
 * Phase 19.5 (#621) — a final destroy denies only the pending secure-storage prompts of its own
 * bridge's predecessor chain: itself, and the bridges it took over through configuration changes.
 *
 * On a configuration change androidx keeps a prompt up and moves it into the recreated Activity's
 * fragment, so the recreated Activity's final destroy is the one that drops its answer. Before
 * 19.5 a final destroy denied the prompts of every bridge whose Activity a configuration change
 * had destroyed, so an unrelated instance's finish also denied an orphan whose new owner was
 * alive. Since 19.5 the recreated Activity's bridge records the old one through
 * AndroidShellBridge.takeOver, which MainActivity.onCreate calls with the bridge its
 * BridgeHandover ViewModel carried across the change, and a final destroy denies along that chain
 * only, then cuts it.
 *
 * The bridges here are the test's own, and the destroys call AndroidShellBridge's entry point
 * directly, with prompts held at biometricGateHook, as AndroidHostCallContractTest's 18.4 section
 * does. Request ids start at 3_000_000_000, apart from the other suites' ranges.
 *
 * DOES NOT COVER: MainActivity's hand-over itself, which SecureHoldAcrossRecreationAndroidTest
 * drives through a real recreate() and a real finish; a real system prompt and
 * cancelAuthentication on it; biometrics' authenticate, which the same final destroy cancels
 * since #600 and BiometricsDestroyDenyTest pins. iOS is not affected: it never recreates its
 * root view controller, so it has one bridge per process.
 */
@RunWith(AndroidJUnit4::class)
class PromptOwnershipChainTest {

    private data class Completion(val requestId: Long, val status: Int)

    /** Every bridge a test builds. [cleanup] destroys each of them. */
    private val bridges: MutableList<AndroidShellBridge> = Collections.synchronizedList(mutableListOf())
    private val completions: MutableList<Completion> = Collections.synchronizedList(mutableListOf())
    private val gates = LinkedBlockingQueue<AndroidShellBridge.BiometricGate>()
    private val key = "bn_ownership_chain_test"
    /** A bridge no test destroys before [cleanup] and no chain names, for the key's housekeeping. */
    private lateinit var own: AndroidShellBridge

    companion object {
        /** Process-wide, so no two tests ever share a request id. */
        private val ids = AtomicLong(3_000_000_000L)
    }

    @Before
    fun setup() {
        AndroidShellBridge.resetHostCallContractForTest()
        AndroidShellBridge.completeHookForTest = { id, status, _, _ -> completions.add(Completion(id, status)) }
        own = AndroidShellBridge(InstrumentationRegistry.getInstrumentation().targetContext) { _, _ -> }
        own.secureDeleteCore(key)
    }

    @After
    fun cleanup() {
        // A failed pin leaves its prompt unanswered and its key held, process-wide since 18.4. A final
        // destroy of every bridge the test built denies what is still pending through the product's
        // own path, which releases the key. Each denial hops through the executor, so this drains
        // until the key is free.
        for (each in synchronized(bridges) { bridges.toList() }) {
            onMain { each.onHostActivityDestroyed(isChangingConfigurations = false) }
        }
        var rounds = 0
        while (rounds < 10 && own.isKeyHeldForTest(key)) {
            own.drainForTest()
            rounds++
        }
        try {
            own.secureDeleteCore(key)
        } finally {
            // The reset clears the hooks, then throws when a key is still held, so a leak fails
            // here with "secure storage: a test left a held key" before the next test's @Before.
            AndroidShellBridge.resetHostCallContractForTest()
        }
    }

    private fun newBridge(): AndroidShellBridge =
        AndroidShellBridge(InstrumentationRegistry.getInstrumentation().targetContext) { _, _ -> }.also { bridges.add(it) }

    private fun onMain(block: () -> Unit) = InstrumentationRegistry.getInstrumentation().runOnMainSync { block() }

    private fun begin(args: String, on: AndroidShellBridge): Long {
        val id = ids.getAndIncrement()
        on.hostCallBegin(id, HostCallOp.SECURE_STORAGE, args)
        return id
    }

    private fun awaitGate(what: String): AndroidShellBridge.BiometricGate {
        val gate = gates.poll(10, TimeUnit.SECONDS)
        assertNotNull("anchor: the $what never reached the prompt", gate)
        return gate!!
    }

    /** The completion for [id] as it stands now, without waiting. */
    private fun completionNow(id: Long): Completion? =
        synchronized(completions) { completions.firstOrNull { it.requestId == id } }

    private fun completionFor(id: Long, timeoutMs: Long = 10_000): Completion? {
        val deadline = System.currentTimeMillis() + timeoutMs
        while (System.currentTimeMillis() < deadline) {
            completionNow(id)?.let { return it }
            Thread.sleep(10)
        }
        return null
    }

    /** Waits for the secure-storage work queued so far, twice: a deny queues its AuthFailed
     * completion from inside its own executor task, behind the first drain's barrier. */
    private fun settle() {
        assertTrue("the executors did not drain within 5 s; a negative check would read too early", own.drainForTest())
        assertTrue("the executors did not drain within 5 s; a negative check would read too early", own.drainForTest())
    }

    private fun authSet(value: String) = """{"action":"set","key":"$key","value":"$value","auth":"1"}"""

    /** Runs [body] with a lock-screen PIN and the set's device-credential fallback, as
     * AndroidHostCallContractTest's withPin does, so an auth-bound set can provision its key and
     * reach its prompt on the CI emulator, with every prompt held at the gate hook. */
    private fun withPin(body: () -> Unit) {
        SecureHarness.setPin()
        try {
            AndroidShellBridge.setAuthAllowsDeviceCredentialForTest = true
            AndroidShellBridge.biometricGateHook = { g -> gates.add(g) }
            body()
        } finally {
            SecureHarness.clearPin()
        }
    }

    @Test
    fun an_unrelated_final_destroy_leaves_a_rotated_prompt_pending() = withPin {
        // Instance A rotates with its prompt up, and A' takes A over. X is another live instance,
        // which is then finished. The prompt now lives in A''s fragment, so X's destroy drops
        // nothing of it and must not deny it; A''s own finish must.
        val a = newBridge()
        val a2 = newBridge()
        val x = newBridge()
        val set = begin(authSet("v1"), on = a)
        awaitGate("auth set on the rotated bridge")

        onMain { a.onHostActivityDestroyed(isChangingConfigurations = true) }
        onMain { a2.takeOver(a) }
        onMain { x.onHostActivityDestroyed(isChangingConfigurations = false) }
        settle()
        assertNull("an unrelated instance's final destroy denied a prompt whose new owner is alive (#621)",
            completionNow(set))

        onMain { a2.onHostActivityDestroyed(isChangingConfigurations = false) }
        assertEquals("the final destroy of the bridge that took the rotated one over did not deny its orphaned prompt: " +
            "its key is held forever (#621)",
            SecureStorageStatus.AUTH_FAILED, completionFor(set)?.status)
    }

    @Test
    fun two_rotations_then_a_finish_deny_the_first_orphan_and_cut_the_chain() = withPin {
        // A rotates into A', which rotates into A''. The first bridge's prompt has moved with each
        // recreation, so A'''s finish drops it, and must deny it through the whole chain.
        val a = newBridge()
        val a2 = newBridge()
        val a3 = newBridge()
        val set = begin(authSet("v1"), on = a)
        awaitGate("auth set on the first bridge")

        onMain { a.onHostActivityDestroyed(isChangingConfigurations = true) }
        onMain { a2.takeOver(a) }
        onMain { a2.onHostActivityDestroyed(isChangingConfigurations = true) }
        onMain { a3.takeOver(a2) }
        assertEquals("anchor: after two rotations the chain is not a3, a2, a",
            listOf(a3, a2, a), a3.chainForTest())
        settle()
        assertNull("anchor: a rotation denied the prompt, which androidx keeps up across a configuration change",
            completionNow(set))

        onMain { a3.onHostActivityDestroyed(isChangingConfigurations = false) }
        assertEquals("the finish after two rotations did not deny the first bridge's orphaned prompt: " +
            "the chain was not walked past its first link (#621)",
            SecureStorageStatus.AUTH_FAILED, completionFor(set)?.status)
        settle()
        assertEquals("the final destroy did not cut its predecessor chain: it keeps the dead bridges reachable (#621)",
            listOf(a3), a3.chainForTest())
        assertEquals("the final destroy cut only its own link: a2 still keeps a reachable (#621)",
            listOf(a2), a2.chainForTest())
    }

    @Test
    fun a_bridge_cannot_take_itself_over_and_a_cycle_ends_the_walk() {
        // MainActivity never builds a cycle: each recreation's new bridge takes over the old one.
        // The walk still guards against one, and takeOver refuses the shortest, a bridge naming
        // itself. A two-bridge cycle can be crafted through takeOver, so the guard is driven here.
        val a = newBridge()
        val b = newBridge()
        var refused = false
        try {
            a.takeOver(a)
        } catch (e: IllegalArgumentException) {
            refused = true
        }
        assertTrue("takeOver accepted a bridge taking itself over: its chain would be a cycle", refused)
        assertEquals("a refused self take-over still set the link", listOf(a), a.chainForTest())

        a.takeOver(b)
        b.takeOver(a)
        // On a worker thread, so a walk that never ends fails this assertion instead of hanging
        // the suite. A runaway walk keeps growing its list after the failure; run that mutant alone.
        val walked = AtomicReference<List<AndroidShellBridge>?>()
        val walker = Thread({ walked.set(a.chainForTest()) }, "chain-walk-test").apply { isDaemon = true }
        walker.start()
        walker.join(5_000)
        assertEquals("the chain walk did not end on a cycle, or did not list each bridge once",
            listOf(a, b), walked.get())
    }
}
