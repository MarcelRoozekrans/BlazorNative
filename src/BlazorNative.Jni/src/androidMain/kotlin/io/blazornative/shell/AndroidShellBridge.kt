package io.blazornative.shell

import android.Manifest
import android.annotation.SuppressLint
import android.app.Activity
import android.app.AlarmManager
import android.app.Notification
import android.app.NotificationChannel
import android.app.NotificationManager
import android.app.PendingIntent
import android.content.BroadcastReceiver
import android.content.ClipData
import android.content.ClipboardManager
import android.content.Context
import android.content.Intent
import android.content.SharedPreferences
import android.content.pm.PackageManager
import android.graphics.Bitmap
import android.graphics.BitmapFactory
import android.graphics.Matrix
import android.location.Location
import android.location.LocationListener
import android.location.LocationManager
import android.media.ExifInterface
import android.net.Uri
import android.os.Build
import android.os.Handler
import android.os.HandlerThread
import android.provider.MediaStore
import android.security.keystore.KeyGenParameterSpec
import android.security.keystore.KeyInfo
import android.security.keystore.KeyProperties
import android.util.Base64
import androidx.annotation.VisibleForTesting
import androidx.biometric.BiometricManager
import androidx.biometric.BiometricPrompt
import androidx.core.content.ContextCompat
import androidx.core.content.FileProvider
import androidx.fragment.app.FragmentActivity
import io.blazornative.jni.BiometricStatus
import io.blazornative.jni.BnPrivacy
import io.blazornative.jni.BridgeFetchCompleter
import io.blazornative.jni.BridgeFetchRequest
import io.blazornative.jni.BridgeHostCallCompleter
import io.blazornative.jni.CameraStatus
import io.blazornative.jni.FlatJson
import io.blazornative.jni.HostCallOp
import io.blazornative.jni.HostCallStatus
import io.blazornative.jni.NotificationStatus
import io.blazornative.jni.SecureStorageStatus
import io.blazornative.jni.ShellBridgeHandlers
import java.io.File
import java.io.FileOutputStream
import java.lang.ref.WeakReference
import java.net.HttpURLConnection
import java.net.URL
import java.security.KeyStore
import java.util.concurrent.ConcurrentHashMap
import java.util.concurrent.ExecutorService
import java.util.concurrent.Executors
import java.util.concurrent.atomic.AtomicBoolean
import java.util.concurrent.atomic.AtomicInteger
import javax.crypto.Cipher
import javax.crypto.KeyGenerator
import javax.crypto.SecretKey
import javax.crypto.SecretKeyFactory
import javax.crypto.spec.GCMParameterSpec

/**
 * Phase 3.1 Gate 3 — the Android implementation of [ShellBridgeHandlers]:
 * route = in-memory var + logcat line, storage = SharedPreferences
 * ("blazornative"), fetch = HttpURLConnection on a single background executor
 * completed via [BridgeFetchCompleter] (the async completion pattern).
 *
 * THREADING (contract on [ShellBridgeHandlers]): the five sync handlers are
 * called with the .NET runtime BLOCKED on them — they stay
 * SharedPreferences-grade fast. Only fetch does real I/O, and it happens on
 * [fetchExecutor] AFTER fetchBegin returned.
 */
class AndroidShellBridge(
    context: Context,
    // Phase 5.1 (M5 DoD #5): the startup route slot for deep links. MainActivity
    // parses a VIEW-intent `blazornative://<route>` and passes it here BEFORE
    // boot, so the .NET nav manager's QueryStartupRoute (which calls
    // currentRoute()) reads it and the 3.5 startup-honor mounts the linked
    // page. Default "/" = normal launch. NOT a navigation — just the seed the
    // first mount resolves against (design §4). BEFORE onError so the existing
    // trailing-lambda callers (AndroidShellBridge(ctx) { … }) keep binding the
    // lambda to onError.
    initialRoute: String = "/",
    private val onError: (String, Throwable) -> Unit,
) : ShellBridgeHandlers {

    /**
     * applicationContext ONLY — never the incoming [context] itself (which
     * MainActivity passes as an Activity): this instance is transitively
     * retained for the PROCESS LIFETIME by BridgeRegistrar's park list (the
     * retention contract on [ShellBridgeHandlers]), so retaining an Activity
     * here would leak its entire view hierarchy on every recreation.
     */
    private val appContext: Context = context.applicationContext

    /**
     * Phase 9.0: the CURRENT foreground Activity, held WEAKLY (the retention rule
     * — never a strong Activity ref: a strong one leaks the whole view hierarchy
     * for the process lifetime). Needed ONLY to raise the system permission dialog
     * (ActivityCompat/requestPermissions demands an Activity). MainActivity passes
     * `this` as [context]; a recreated Activity constructs a FRESH bridge with the
     * new Activity, so this always points at whoever is current. The pending
     * requestCode→requestId map, by contrast, is app-scoped (static) so it SURVIVES
     * that recreation — the design's split.
     */
    private val activityRef: WeakReference<Activity> = WeakReference(context as? Activity)

    // ── Route ────────────────────────────────────────────────────────────────

    @Volatile private var route: String = initialRoute

    override fun navigate(route: String) {
        this.route = route
        // #200: narration (Info) — gated by BnShellLog, which MainActivity
        // installs from the same resolved ordinal the runtime is given. It was a
        // bare Log.i, so it printed at the default Warn on every navigation.
        BnShellLog.info(TAG, "[bridge] navigate → $route")
    }

    override fun currentRoute(): String = route

    // ── Storage — SharedPreferences("blazornative") ──────────────────────────

    private val prefs: SharedPreferences =
        appContext.getSharedPreferences(PREFS_NAME, Context.MODE_PRIVATE)

    override fun storageRead(key: String): String? = prefs.getString(key, null)

    // commit() (synchronous), NOT apply() (async write-behind): the sync
    // handler contract is completed-when-returned — the .NET runtime treats a
    // returned storageWrite as durable, and apply() would hand it a success
    // for a write still sitting in a pending queue. commit()'s Boolean also
    // lets a persistence failure surface as -1 (via the guarded throw) instead
    // of vanishing.
    override fun storageWrite(key: String, value: String) {
        check(prefs.edit().putString(key, value).commit()) {
            "SharedPreferences commit failed for storageWrite('$key')"
        }
    }

    override fun storageDelete(key: String) {
        check(prefs.edit().remove(key).commit()) {
            "SharedPreferences commit failed for storageDelete('$key')"
        }
    }

    // ── Fetch — HttpURLConnection on a single background thread ──────────────
    //
    // KNOWN SEMANTICS (POC posture — the M4 Swift mirror must match these):
    //  (a) TEXT BODIES ONLY: request and response bodies cross the ABI as
    //      UTF-8 STRINGS — a binary response (image, gzip, protobuf) is
    //      corrupted by the bytes→String decode. By design until the ABI
    //      grows a byte-array lane.
    //  (b) TRANSPARENT GZIP: Android's HttpURLConnection adds
    //      "Accept-Encoding: gzip" and decompresses transparently — but ONLY
    //      when the caller did NOT set Accept-Encoding itself. Forwarding a
    //      caller Accept-Encoding header disables that, so the raw gzip
    //      bytes then hit (a) as mojibake. Forwarded response
    //      Content-Length / Content-Encoding may likewise describe the WIRE
    //      body, not the decoded string we return.
    //  (c) HttpURLConnection QUIRKS: PATCH is rejected by setRequestMethod
    //      (ProtocolException → surfaces as a transport failure, not HTTP);
    //      a GET with a body silently becomes POST (doOutput flips the
    //      method); redirects are followed within a scheme but never cross
    //      http↔https (the 3xx comes back as the response instead).
    //  (d) MULTI-VALUE RESPONSE HEADERS collapse to a single value — the
    //      flat-JSON ABI is Map<String,String>; note headerFields lists a
    //      name's values in REVERSE arrival order, so "first" is the
    //      LAST-received value.

    /** Single daemon thread: fetches complete in FIFO order; a hung request
     * can't pile up threads (POC posture — one in-flight fetch at a time).
     * Worst-case stall for queued fetches: [CONNECT_TIMEOUT_MS] to connect
     * plus [READ_TIMEOUT_MS] per read() — a slow-drip server feeding a byte
     * every just-under-10-s can hold this thread far beyond 20 s. */
    private val fetchExecutor: ExecutorService = Executors.newSingleThreadExecutor { r ->
        Thread(r, "BlazorNative-Fetch").apply { isDaemon = true }
    }

    override fun fetchBegin(requestId: Long, request: BridgeFetchRequest) {
        // Returns immediately (fetchBegin contract); the request is already a
        // fully-detached copy, safe to use from the executor thread.
        fetchExecutor.execute { performFetch(requestId, request) }
    }

    // ── Clipboard + Share (Phase 5.4 Gate 2 — real Android backends) ──────────
    //
    // Clipboard → the system ClipboardManager (appContext service). read/write run
    // on the .NET dispatch lane (the sync-handler contract) — get/setPrimaryClip
    // are Binder calls that need no Looper (we register no clip listener, which is
    // the only ClipboardManager path that would). Android 10+ only returns clip
    // data to the FOREGROUND app; the shell reads while its own Activity has focus,
    // so this holds. The buffer -needed protocol is applied by BridgeRegistrar's
    // writeUtf8 wrapper — the handler just returns the String (the storageRead twin).
    //
    // Share → an ACTION_SEND text/plain Intent (built by [buildShareIntent], the
    // test seam) wrapped in a chooser and launched from appContext with
    // FLAG_ACTIVITY_NEW_TASK: appContext is NOT an Activity (the retention rule —
    // ShellBridgeHandlers KDoc — forbids retaining one), and starting an Activity
    // from a non-Activity context REQUIRES NEW_TASK. Caveat: with no source
    // Activity the chooser opens as its own task (acceptable for the POC share
    // affordance). [shareLaunchHook], when set (instrumented test only), captures
    // the built Intent and SKIPS the launch so the test asserts the Intent without
    // popping the system share sheet.

    private val clipboardManager: ClipboardManager by lazy {
        appContext.getSystemService(Context.CLIPBOARD_SERVICE) as ClipboardManager
    }

    override fun clipboardRead(): String =
        clipboardManager.primaryClip?.takeIf { it.itemCount > 0 }?.getItemAt(0)?.text?.toString() ?: ""

    override fun clipboardWrite(text: String) {
        clipboardManager.setPrimaryClip(ClipData.newPlainText(CLIP_LABEL, text))
    }

    override fun share(text: String) {
        val send = buildShareIntent(text)
        shareLaunchHook?.let { it(send); return } // test seam — assert, do not launch
        appContext.startActivity(
            Intent.createChooser(send, null).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK)
        )
    }

    /** The ACTION_SEND text/plain share Intent (the seam the instrumented test
     * asserts — EXTRA_TEXT + type — without launching the chooser). */
    internal fun buildShareIntent(text: String): Intent =
        Intent(Intent.ACTION_SEND).apply {
            type = SHARE_MIME
            putExtra(Intent.EXTRA_TEXT, text)
        }

    // ── Geolocation (Phase 9.0 — the permission-gated async pattern) ──────────
    //
    // The GENERIC permission-gated begin (hostCallBegin) wired for op=Geolocation.
    // The whole permission dance is HOST-SIDE and the terminal outcome ALWAYS comes
    // back as a tri-state STATUS via BridgeHostCallCompleter — denial/restriction/
    // no-fix/error are DATA (a status value 1..5 + null payload), never a thrown
    // exception across the JNA boundary and never a dropped completion (a hang).
    //
    // THE RECREATION-SURVIVAL SPLIT (the phase's named risk on Android): the OS
    // permission dialog can recreate the Activity while the request is airborne.
    // The requestCode→requestId map is therefore APP-SCOPED (a companion/static
    // field, [pendingPermissionRequests]) — it survives the recreation. Only the
    // Activity ref (for raising the dialog) is per-instance and re-established by
    // the recreated Activity. The .NET pending registry is process-scoped and never
    // noticed the recreation; the recreated Activity's onRequestPermissionsResult
    // forwards to [onPermissionResult], which reads the surviving map and completes
    // the SAME .NET requestId.

    /** A single background thread for LocationManager work: getLastKnownLocation is
     * a Binder call and a single-update listener needs a Looper — never the .NET
     * dispatch lane and never the main thread. Daemon so it never blocks exit. */
    private val locationThread: HandlerThread =
        HandlerThread("BlazorNative-Location").apply { isDaemon = true; start() }
    private val locationHandler: Handler = Handler(locationThread.looper)

    /** Phase 9.3: a single daemon thread for camera capture-file processing (decode +
     * EXIF-rotate + downscale + JPEG re-encode of a multi-MB image) — NEVER the main thread /
     * dispatch lane. Daemon so it never blocks process exit. */
    private val cameraExecutor: ExecutorService = Executors.newSingleThreadExecutor { r ->
        Thread(r, "BlazorNative-Camera").apply { isDaemon = true }
    }

    /** Phase 17.2 (#440): THE BEGIN CONTRACT. hostCallBegin records the request and returns at
     * once; the outcome arrives later through host_call_complete. Biometrics and secure storage
     * used to do their BiometricManager and AndroidKeyStore work inside the begin, on the
     * caller's thread, which is .NET's render thread. Each handler now owns a serial executor,
     * as iOS's handlers own a serial queue since 16.4: biometrics one per bridge, and secure
     * storage, since 18.4 (#601), one per process, [secureStorageExecutor] in the companion
     * object. Serial so a handler's requests START in order, a plain set then a get of one key
     * included, and so [drainForTest] is a barrier. An auth-bound request frees its executor
     * while its prompt is up. 18.3 (#506): requests on one key take effect in begin order. A
     * storage request that shows a prompt holds its key ([held]) until its after-auth work has
     * run; a later request on that key parks behind it and runs when the prompt answers, granted
     * or denied. Requests on other keys keep flowing. 18.4 (#601): the hold is process-wide, so
     * this order holds across every bridge in the process, a recreated Activity's included: a
     * request on the new bridge parks behind a prompt the old bridge showed. That is pinned by
     * AndroidHostCallContractTest's 18.4 section.
     * An auth-bound storage request completes on its executor whether the prompt is granted or
     * denied, while biometrics' authenticate completes from the prompt's own callback, because
     * it does no work after the prompt, or since 19.5 (#600) from a final destroy's deny, see
     * [PendingAuth]. Daemon, so neither blocks process exit. */
    private val biometricsExecutor: ExecutorService = Executors.newSingleThreadExecutor { r ->
        Thread(r, "BlazorNative-Biometrics").apply { isDaemon = true }
    }

    /** 18.4 (#601): a request, named by the bridge that began it and its request id. It is the
     * owner of a [Hold] and the key of [pendingPrompts]. The bridge is part of it because a
     * request id is unique only within what one caller issues: the instrumented tests make up
     * their own ids, so two bridges in one process can use the same one, and with the id alone
     * one bridge's release would free the other bridge's hold. Pinned by
     * AndroidHostCallContractTest.the_same_request_id_on_another_bridge_does_not_release_a_hold.
     * The bridge compares by identity, since AndroidShellBridge does not override equals. */
    private data class PromptId(val bridge: AndroidShellBridge, val requestId: Long)

    /** 18.3 (#506): a key held by the request [owner], whose prompt is up, and the requests
     * begun on that key since, in begin order, on any bridge since 18.4. Each parked entry is the
     * request's whole runJob wrapper, a closure over the bridge that began it, so the work gate,
     * the Error-on-throw rule and the completion are that bridge's when it runs. */
    private class Hold(val owner: PromptId) {
        val parked = ArrayDeque<() -> Unit>()
    }

    /** 18.3 (#506): a secure-storage request whose prompt is up: its key, its denial path, the
     * bridge that showed it, [shownBy], since 18.4 (#601), and, once main has built it, its real
     * [prompt]. [prompt] is written and read on main only; it stays null under
     * [biometricGateHook], which shows no real prompt. */
    private class PendingPrompt(
        val requestId: Long,
        val key: String,
        val shownBy: AndroidShellBridge,
        val deny: () -> Unit,
    ) {
        var prompt: BiometricPrompt? = null
    }

    /** 18.3 (#506): set when the Activity this bridge prompts on was destroyed for good, not by a
     * configuration change. That Activity never comes back, since a new Activity builds a new
     * bridge, so from then on [runBiometricGate] denies at once, as it does with no Activity.
     * 19.5 (#600): written only under [authRegistrationLock]; see [PendingAuth] for why. */
    @Volatile private var hostActivityDestroyed = false

    /** 19.5 (#600): a biometrics authenticate request that has not answered yet, registered in
     * [pendingAuths] by [authenticate] on [biometricsExecutor] before it calls [runBiometricGate].
     * [deny] completes it Cancelled. [prompt] is the real prompt once main has built it; it stays
     * null under [biometricGateHook].
     * Answers once. Every completion path wins [claimed] through [claimAuth], which also removes
     * the entry, or does nothing: the prompt's success and error callbacks, the hook gate's
     * succeed and deny, [runBiometricGate]'s own denials, the destroyed-Activity check at its
     * entry and the late-gate checks on main among them, and the final destroy's deny in
     * [onHostActivityDestroyed]. A throw out of the gate completes Error through runJob only after
     * [authenticate] won the claim. So a late answer after the deny, the ERROR_CANCELED that
     * cancelAuthentication on the real prompt makes androidx deliver included, finds the claim
     * taken and completes nothing. Pinned through the hook by
     * BiometricsDestroyDenyTest.a_final_destroy_cancels_a_pending_authenticate_and_ignores_its_late_answer,
     * whose late deny and succeed add no completion; the real prompt's cancel takes the same
     * onDenied path and is unpinned, since a real prompt needs a real fingerprint sheet.
     * Ordering against a final destroy: [authenticate] puts the entry, and
     * [onHostActivityDestroyed] sets [hostActivityDestroyed], each under [authRegistrationLock].
     * If the registration takes the lock first, its unlock happens-before the destroy's lock, so
     * before the flag write, before the deny task the destroy queues on [secureStorageExecutor],
     * and that deny finds the entry. If the destroy takes the lock first, its unlock
     * happens-before the registration's lock, so the flag is visible to [runBiometricGate]'s entry
     * check, which reads it after the registration on the same thread and denies Cancelled.
     * Pinned in that order by BiometricsDestroyDenyTest.a_destroy_before_the_gate_cancels_the_authenticate,
     * and in the first by the late-answer pin above. The lock itself is unpinned: those pins order
     * the two sides by waiting, and no seam holds a thread between the put and the flag read, so
     * a pin cannot force the race the lock closes. */
    private class PendingAuth(val requestId: Long, val deny: () -> Unit) {
        val claimed = AtomicBoolean(false)
        @Volatile var prompt: BiometricPrompt? = null
    }

    /** 19.5 (#600): this bridge's unanswered authenticate requests, by request id. Concurrent,
     * since it is written on [biometricsExecutor] and by every answer's thread, main or the
     * hook's, and read by a final destroy's deny on [secureStorageExecutor], for this bridge or
     * for the bridge that took it over. */
    private val pendingAuths = ConcurrentHashMap<Long, PendingAuth>()

    /** 19.5 (#600): orders an authenticate's registration against [hostActivityDestroyed]'s
     * write; see [PendingAuth]. */
    private val authRegistrationLock = Any()

    /** 19.5 (#600): true for exactly one caller per [entry], which must then complete it; it
     * removes the entry, unless the id was registered again since. False for everyone else. The
     * removal is pinned by BiometricsDestroyDenyTest's late-answer pin, after the destroy's claim,
     * and by its a_successful_authenticate_leaves_no_pending_entry, after the hook's success,
     * through [pendingAuthCountForTest]. */
    private fun claimAuth(entry: PendingAuth): Boolean {
        if (!entry.claimed.compareAndSet(false, true)) return false
        pendingAuths.remove(entry.requestId, entry)
        return true
    }

    /** 19.5 (#621): the bridge this one took over through a configuration change, or null. A
     * configuration change destroys the predecessor's Activity, and androidx keeps that bridge's
     * pending prompts up and moves them into the recreated Activity's fragment, so the recreated
     * Activity's final destroy, this bridge's, is the one that drops their answers.
     * MainActivity hands the old bridge over through its BridgeHandover ViewModel and calls
     * [takeOver], so only a bridge whose Activity a configuration change destroyed is ever a
     * predecessor. Repeated rotations make a chain, which [chain] walks.
     * Threading: written on main by [takeOver], which MainActivity.onCreate calls before it hands
     * this bridge to the runtime, so before the bridge can begin any request, and cleared on
     * [secureStorageExecutor] by [onHostActivityDestroyed]'s deny. It is read on
     * [secureStorageExecutor] by that deny, and on any thread by [chainForTest]. @Volatile makes
     * main's write visible to the executor on its own; MainActivity's order, a takeOver before
     * the onDestroy that queues the deny, adds a second edge through the executor's queue, but
     * the tests call [takeOver] from other threads, so the field does not rely on it. */
    @Volatile private var predecessor: AndroidShellBridge? = null

    /** 19.5 (#621): records [predecessor] as the bridge whose place this one takes after a
     * configuration change destroyed its Activity. Called on main by MainActivity.onCreate, before
     * the runtime gets this bridge; the tests call it directly. A bridge cannot take itself over,
     * pinned by PromptOwnershipChainTest.a_bridge_cannot_take_itself_over_and_a_cycle_ends_the_walk. */
    internal fun takeOver(predecessor: AndroidShellBridge) {
        require(predecessor !== this) { "a shell bridge cannot take itself over" }
        this.predecessor = predecessor
    }

    /** 19.5 (#621): this bridge, then its predecessors, newest first. Stops at a bridge it has
     * already listed, so a cycle, which MainActivity never builds, cannot loop forever. Pinned on a
     * cycle crafted through [takeOver] by
     * PromptOwnershipChainTest.a_bridge_cannot_take_itself_over_and_a_cycle_ends_the_walk. */
    private fun chain(): List<AndroidShellBridge> {
        val result = ArrayList<AndroidShellBridge>()
        var next: AndroidShellBridge? = this
        while (next != null) {
            val current: AndroidShellBridge = next
            if (result.any { it === current }) break
            result.add(current)
            next = current.predecessor
        }
        return result
    }

    /** 19.5 (#621) test seam: [chain], this bridge followed by its predecessors. Reads the
     * @Volatile links, so it is safe from any thread. */
    @VisibleForTesting internal fun chainForTest(): List<AndroidShellBridge> = chain()

    /** 19.5 (#600) test seam: how many authenticate requests this bridge still holds in
     * [pendingAuths]. A concurrent map, so safe from any thread. */
    @VisibleForTesting internal fun pendingAuthCountForTest(): Int = pendingAuths.size

    /** 18.3 (#506): [requestId] holds [key] from now until its after-auth work has run. Called
     * on the executor immediately before the gate call. The order is not observable on Android,
     * since afterAuth always posts (record §3 M2). The take comes first so that `pending` reaches
     * the gate, which wires cancelAuthentication; that half needs a real prompt and is unpinned.
     * iOS needs it.
     * The key is free here: a request reaches its prompt only when it started on a free key, or
     * was drained by [releaseHold], which removes the hold before it drains. The check enforces
     * it: a throw here completes the request Error through runJob, never a hang. */
    private fun takeHold(key: String, owner: PromptId) {
        check(held[key] == null) { "secure storage: a request took a key that was already held" }
        held[key] = Hold(owner)
    }

    /** 18.3 (#506): ends [owner]'s hold on [key] and runs the requests parked behind it, in
     * order, inline in this executor task, whichever bridge began them. A drained request that
     * takes the hold itself, because it shows a prompt too, stops the drain, and the rest stay
     * parked behind it. When nothing takes the hold, the key leaves the map.
     * A no-op unless [owner] owns the hold: a second or late answer for a request that no
     * longer holds the key must not release another request's hold, and since 18.4 neither must
     * a request on another bridge that has the same id. */
    private fun releaseHold(key: String, owner: PromptId) {
        val hold = held[key]
        if (hold == null || hold.owner != owner) {
            // SAFE needs a literal with no template, so the line names no request id.
            BnShellLog.warn(TAG, "secure storage: ignored a release by a request that does not hold its key",
                privacy = BnPrivacy.SAFE)
            return
        }
        held.remove(key)
        val rest = hold.parked
        while (rest.isNotEmpty()) {
            val next = rest.removeFirst()
            try {
                next()
            } catch (t: Throwable) {
                // runJob already turns a throw into an Error completion; this keeps the rest of the
                // queue draining even if that completion itself throws.
                onError("secure storage: a parked request threw while its key drained", t)
            }
            val taken = held[key]
            if (taken != null) {
                taken.parked.addAll(rest)
                return
            }
        }
    }

    /** 17.2: the secure-storage completion after a biometric prompt answers, its KeyStore work
     * included. The prompt answers on main; this sends the work, granted or denied, back to the
     * secure-storage executor, so none of it runs on main.
     * Both auth paths, the auth-bound set and getWithAuth, come through here, so one hop is
     * pinned for both: AndroidHostCallContractTest's after-auth pin. A throw completes AuthFailed.
     * 17.7 (#537): a denied prompt's AuthFailed completion comes through here too, for both
     * paths, pinned by AndroidHostCallContractTest's denied-prompt pin.
     * 18.3 (#506): then, in a finally so that a throw still releases, [requestId]'s hold on [key]
     * ends and the requests parked behind it run.
     * A request answers once. A later answer, from the real prompt after [onHostActivityDestroyed]
     * denied it, or a second answer, finds no pending prompt and does no work: a late encrypt must
     * not write a blob after the requests parked behind the denial have run. Its release is then
     * ignored by [releaseHold]'s owner check. */
    private fun afterAuth(requestId: Long, key: String, failure: String, work: () -> Unit) {
        val id = PromptId(this, requestId)
        secureStorageExecutor.execute {
            try {
                if (pendingPrompts.remove(id) != null) {
                    work()
                } else {
                    BnShellLog.warn(TAG, "secure storage: ignored an answer for a prompt that already answered",
                        privacy = BnPrivacy.SAFE)
                }
            } catch (t: Throwable) {
                onError("$failure (request $requestId)", t)
                completeHostCall(requestId, SecureStorageStatus.AUTH_FAILED, null)
            } finally {
                releaseHold(key, id)
            }
        }
    }

    /** 18.3 (#506): called from MainActivity.onDestroy, on main. Record §1 measured that a destroy
     * that is not a configuration change, a finish() or a destroy after going to the background,
     * can drop a prompt's answer: androidx delivers it through an observer bound to the prompt's
     * fragment, which dies with the Activity. A lost answer would hold its key forever. So every
     * pending secure-storage prompt is denied here: AuthFailed through [afterAuth], which releases
     * its key, and its real prompt is cancelled so no orphan sheet stays up. A real answer that
     * still arrives is ignored by [afterAuth].
     * On a configuration change androidx keeps the prompt up and later answers the ORIGINAL
     * callback, measured in record §1, so that destroy denies and cancels nothing, and returns at
     * once. The recreated Activity's bridge takes this one over through [takeOver] instead.
     * 18.4 (#601), 19.5 (#621): the prompt maps are process-wide, so a final destroy denies
     * exactly the prompts whose answer it drops: those shown by a bridge in its [chain], itself and
     * the bridges it took over through configuration changes, since androidx moved their prompts
     * into this Activity's fragment. A prompt of any other bridge is never denied, an unrelated
     * live instance's orphan included. Pinned by AndroidHostCallContractTest's
     * a_final_destroy_denies_only_its_own_bridges_prompts and
     * a_final_destroy_denies_a_prompt_orphaned_by_a_configuration_change, by PromptOwnershipChainTest's
     * an_unrelated_final_destroy_leaves_a_rotated_prompt_pending and
     * two_rotations_then_a_finish_deny_the_first_orphan_and_cut_the_chain, and on a real
     * MainActivity, its BridgeHandover included, by SecureHoldAcrossRecreationAndroidTest.
     * The deny then cuts the chain, pinned by the two-rotations test's last assertions: every link
     * in it is cleared, so this bridge no longer keeps the dead bridges it names reachable. The cut
     * loses nothing a later deny needs. Each Activity has one final destroy, and a predecessor's
     * own Activity was destroyed by its configuration change, so no other destroy walks these
     * links. A request on a predecessor that drains after the cut reaches [runBiometricGate],
     * whose destroyed-Activity check denies it at once, pinned by AndroidHostCallContractTest's
     * a_prompt_on_an_activity_destroyed_by_a_configuration_change_is_denied_at_once.
     * 19.5 (#600): a pending biometrics authenticate is denied here too, though it holds no key,
     * because its answer is dropped the same way and the request would hang. Every unanswered
     * [PendingAuth] of every bridge in the same [chain] completes Cancelled, and its real prompt
     * is cancelled on main; the claim makes the cancel's own error answer a no-op. Pinned by
     * BiometricsDestroyDenyTest.a_final_destroy_cancels_a_pending_authenticate_and_ignores_its_late_answer,
     * and for the chain by
     * BiometricsDestroyDenyTest.a_rotated_authenticate_is_cancelled_by_its_chain_not_by_an_unrelated_destroy.
     * A crypto gate, a secure-storage prompt, keeps AuthFailed through its [PendingPrompt]. The
     * record of 18.3 §6 called this gap #600; 19.5 closes it. */
    internal fun onHostActivityDestroyed(isChangingConfigurations: Boolean) {
        if (isChangingConfigurations) return
        // 19.5 (#600): under the lock an authenticate registers under, so either this destroy's
        // deny finds the entry or the gate's entry check sees the flag; see PendingAuth.
        synchronized(authRegistrationLock) { hostActivityDestroyed = true }
        secureStorageExecutor.execute {
            // 19.5 (#621, #600): the chain is walked ONCE, here, before the cut below, and both
            // denies use this list. A second walk after the cut would see this bridge alone, so a
            // rotated authenticate would hang: pinned by BiometricsDestroyDenyTest's
            // a_rotated_authenticate_is_cancelled_by_its_chain_not_by_an_unrelated_destroy.
            val owners = chain()
            val lost = pendingPrompts.values.filter { pending -> owners.any { it === pending.shownBy } }
            // 19.5 (#621): the chain's prompts are denied below, so cut every link in it.
            for (each in owners) each.predecessor = null
            // 19.5 (#600): each auth's owner claims it, so a racing answer or a second destroy
            // completes nothing more.
            val deniedAuths = ArrayList<PendingAuth>()
            for (owner in owners) {
                for (auth in owner.pendingAuths.values) {
                    if (owner.claimAuth(auth)) deniedAuths.add(auth)
                }
            }
            if (lost.isEmpty() && deniedAuths.isEmpty()) return@execute
            for (pending in lost) pending.deny()
            for (auth in deniedAuths) auth.deny()
            ContextCompat.getMainExecutor(appContext).execute {
                for (pending in lost) pending.prompt?.cancelAuthentication()
                for (auth in deniedAuths) auth.prompt?.cancelAuthentication()
            }
        }
    }

    /** 18.3 (#506): [requestId] holds [key] and its prompt is pending, from now until its first
     * answer reaches [afterAuth]. Called on the executor immediately before the gate call. The
     * order is not observable on Android, since afterAuth always posts (record §3 M2). The take
     * comes first so that `pending` reaches the gate, which wires cancelAuthentication; that half
     * needs a real prompt and is unpinned. iOS needs it. */
    private fun holdForPrompt(key: String, requestId: Long, onDenied: (Int) -> Unit): PendingPrompt {
        val id = PromptId(this, requestId)
        takeHold(key, id)
        val pending = PendingPrompt(requestId, key, this) { onDenied(SecureStorageStatus.AUTH_FAILED) }
        pendingPrompts[id] = pending
        return pending
    }

    /** 18.3 (#506): undoes [holdForPrompt] after a throw before the gate was armed. It undoes the
     * take; a request parked behind it is still in the draining loop that ran this one, and
     * continues there. */
    private fun undoHoldForPrompt(key: String, requestId: Long) {
        val id = PromptId(this, requestId)
        pendingPrompts.remove(id)
        releaseHold(key, id)
    }

    /** 18.3 (#506): the key a secure-storage request names, parsed as [handleSecureStorage] does.
     * Malformed JSON or a missing key is "", a key like any other; the request then fails in
     * [handleSecureStorage] as it always has. */
    private fun secureStorageKeyOf(argsJson: String): String =
        try {
            FlatJson.parse(argsJson)["key"].orEmpty()
        } catch (_: Exception) {
            ""
        }

    /** Runs one biometrics or secure-storage job on its executor. A throw is DATA, never a
     * hang: it is reported to onError and the request completes with [errorStatus]. If the job
     * had already completed the request, the second completion gets rc 1, which the completer
     * treats as benign. */
    private fun runJob(requestId: Long, errorStatus: Int, job: () -> Unit) {
        try {
            testGateForWork()
            job()
        } catch (t: Throwable) {
            onError("host call $requestId failed on its executor", t)
            completeHostCall(requestId, errorStatus, null)
        }
    }

    override fun hostCallBegin(requestId: Long, op: Int, argsJson: String) {
        when (op) {
            HostCallOp.GEOLOCATION -> handleGeolocation(requestId, argsJson)
            HostCallOp.NOTIFICATIONS -> handleNotifications(requestId, argsJson)
            // 17.2 (#440): enqueue and return; the work runs on the handler's own executor.
            HostCallOp.BIOMETRICS -> biometricsExecutor.execute {
                runJob(requestId, BiometricStatus.ERROR) { handleBiometrics(requestId, argsJson) }
            }
            // 18.3 (#506): a request on a held key parks until that key's prompt answers, and since
            // 18.4 (#601) whichever bridge in the process showed that prompt.
            HostCallOp.SECURE_STORAGE -> secureStorageExecutor.execute {
                val job = { runJob(requestId, SecureStorageStatus.ERROR) { handleSecureStorage(requestId, argsJson) } }
                val hold = held[secureStorageKeyOf(argsJson)]
                if (hold != null) hold.parked.addLast(job) else job()
            }
            HostCallOp.CAMERA -> handleCamera(requestId, argsJson)
            // HostCallOp.FAULT_NOTICE (Phase 16.1) has no arm here ON PURPOSE: the shared
            // BridgeRegistrar answers it before any ShellBridgeHandlers sees it, and routes
            // it to the same onError MainActivity hands both of them.
            // An unknown op is DATA, not a crash: complete with Error so the
            // awaiting .NET ValueTask resolves rather than leaking pending.
            else -> {
                onError("hostCallBegin: unknown op $op (request $requestId)",
                    IllegalArgumentException("unsupported host-call op $op"))
                completeHostCall(requestId, HostCallStatus.ERROR, null)
            }
        }
    }

    /** The geolocation op: mode=request runs the whole request-then-fetch dance
     * (may prompt); mode=check is the read-only permission peek (never prompts). */
    private fun handleGeolocation(requestId: Long, argsJson: String) {
        val mode = FlatJson.parse(argsJson)["mode"] ?: "request"
        val held = hasLocationPermission()

        if (mode == "check") {
            // Read-only: report GRANTED/DENIED without ever prompting. .NET's
            // CheckPermissionAsync ignores the payload — only the status matters.
            completeHostCall(requestId, if (held) HostCallStatus.GRANTED else HostCallStatus.DENIED, null)
            return
        }

        // mode == request
        if (held) {
            fetchFixAndComplete(requestId)
            return
        }

        // Not held → prompt. Register the app-scoped requestCode→requestId entry
        // BEFORE the dialog (it must already be routable when the result lands on a
        // possibly-recreated Activity), then raise the system dialog on the current
        // Activity's UI thread.
        val activity = activityRef.get()
        if (activity == null) {
            // No Activity to prompt on (e.g. backgrounded) — DATA, not a hang.
            onError("geolocation request $requestId: no foreground Activity to prompt on",
                IllegalStateException("no Activity"))
            completeHostCall(requestId, HostCallStatus.LOCATION_UNAVAILABLE, null)
            return
        }

        val requestCode = nextRequestCode.getAndIncrement() and 0xFFFF // low 16 bits (framework rule)
        pendingPermissionRequests[requestCode] = requestId

        val permissions = arrayOf(Manifest.permission.ACCESS_FINE_LOCATION, Manifest.permission.ACCESS_COARSE_LOCATION)
        val hook = permissionRequestHook
        if (hook != null) {
            // Test seam (instrumented only): capture the request, do NOT pop the
            // real system dialog (unassertable/flaky under instrumentation — the
            // real dialog UX is owner-phone territory per the design's honesty
            // split). The test then drives onRequestPermissionsResult itself.
            hook(requestCode, permissions)
            return
        }
        activity.runOnUiThread { activity.requestPermissions(permissions, requestCode) }
    }

    /**
     * The forwarding target for MainActivity.onRequestPermissionsResult — reads the
     * APP-SCOPED map (so a recreated Activity routes to the in-flight requestId) and
     * completes the .NET call: a grant fetches a fix; a denial is DATA (Denied vs
     * DeniedPermanently by the post-request rationale). Returns true when the
     * requestCode was one of ours (found + routed), false otherwise (a foreign
     * requestCode the shell never issued — the caller ignores it).
     */
    fun onPermissionResult(requestCode: Int, permissions: Array<out String>, grantResults: IntArray): Boolean {
        val requestId = pendingPermissionRequests.remove(requestCode) ?: return false
        val granted = grantResults.isNotEmpty() &&
            grantResults.any { it == PackageManager.PERMISSION_GRANTED }

        // Phase 9.1: the SAME app-scoped requestCode→requestId machinery gates BOTH
        // capabilities — the parallel notification map says which arm this result
        // belongs to (absent ⇒ geolocation, the 9.0 path untouched). Notifications
        // reuse the recreation-survival split verbatim: both static maps survive the
        // Activity recreation the OS dialog can trigger, so a recreated Activity's
        // fresh bridge still routes the result to the in-flight .NET continuation.
        val notif = pendingNotificationRequests.remove(requestCode)
        if (notif != null) {
            if (granted) {
                runNotificationAction(requestId, notif) // posts/schedules then GRANTED
            } else {
                completeHostCall(requestId, notificationDenialStatus(permissions), null)
            }
            return true
        }

        if (granted) {
            fetchFixAndComplete(requestId)
        } else {
            // Denied vs DeniedPermanently: after a denial, rationale-false on every
            // requested permission ⇒ "don't ask again" (re-request will not prompt);
            // rationale-true ⇒ a later request MAY prompt again.
            val activity = activityRef.get()
            val permanent = activity != null && permissions.isNotEmpty() &&
                permissions.none { activity.shouldShowRequestPermissionRationale(it) }
            completeHostCall(
                requestId,
                if (permanent) HostCallStatus.DENIED_PERMANENTLY else HostCallStatus.DENIED,
                null,
            )
        }
        return true
    }

    /** Denied vs DeniedPermanently for a notification permission result — the
     * geolocation rationale rule, but mapped onto [NotificationStatus] (whose
     * DENIED/DENIED_PERMANENTLY happen to share geolocation's 1/2 by design). */
    private fun notificationDenialStatus(permissions: Array<out String>): Int {
        val activity = activityRef.get()
        val permanent = activity != null && permissions.isNotEmpty() &&
            permissions.none { activity.shouldShowRequestPermissionRationale(it) }
        return if (permanent) NotificationStatus.DENIED_PERMANENTLY else NotificationStatus.DENIED
    }

    private fun hasLocationPermission(): Boolean =
        appContext.checkSelfPermission(Manifest.permission.ACCESS_FINE_LOCATION) == PackageManager.PERMISSION_GRANTED ||
            appContext.checkSelfPermission(Manifest.permission.ACCESS_COARSE_LOCATION) == PackageManager.PERMISSION_GRANTED

    /** Obtains a single fix off-lane and completes the call. Last-known first (fed
     * directly by `adb emu geo fix` / a mock test provider); else a bounded
     * single-update, and on timeout LocationUnavailable — a status, never a hang. */
    @SuppressLint("MissingPermission") // only reached after hasLocationPermission()/a grant
    private fun fetchFixAndComplete(requestId: Long) {
        locationHandler.post {
            try {
                val lm = appContext.getSystemService(Context.LOCATION_SERVICE) as? LocationManager
                if (lm == null) {
                    completeHostCall(requestId, HostCallStatus.LOCATION_UNAVAILABLE, null)
                    return@post
                }
                val best = bestLastKnownLocation(lm)
                if (best != null) {
                    completeHostCall(requestId, HostCallStatus.GRANTED, fixPayload(best))
                    return@post
                }
                requestSingleFix(lm, requestId)
            } catch (se: SecurityException) {
                onError("geolocation fix: permission missing at fetch time (request $requestId)", se)
                completeHostCall(requestId, HostCallStatus.LOCATION_UNAVAILABLE, null)
            } catch (t: Throwable) {
                onError("geolocation fix failed (request $requestId)", t)
                completeHostCall(requestId, HostCallStatus.ERROR, null)
            }
        }
    }

    @SuppressLint("MissingPermission")
    private fun bestLastKnownLocation(lm: LocationManager): Location? =
        listOf(LocationManager.GPS_PROVIDER, LocationManager.NETWORK_PROVIDER, LocationManager.PASSIVE_PROVIDER)
            .mapNotNull { p -> runCatching { lm.getLastKnownLocation(p) }.getOrNull() }
            .maxByOrNull { it.time }

    @SuppressLint("MissingPermission")
    private fun requestSingleFix(lm: LocationManager, requestId: Long) {
        val provider = when {
            runCatching { lm.isProviderEnabled(LocationManager.GPS_PROVIDER) }.getOrDefault(false) ->
                LocationManager.GPS_PROVIDER
            runCatching { lm.isProviderEnabled(LocationManager.NETWORK_PROVIDER) }.getOrDefault(false) ->
                LocationManager.NETWORK_PROVIDER
            else -> null
        }
        if (provider == null) {
            completeHostCall(requestId, HostCallStatus.LOCATION_UNAVAILABLE, null)
            return
        }
        val done = AtomicBoolean(false)
        // A named object (not a SAM lambda) so removeUpdates can target this exact
        // instance from both the callback and the timeout.
        val listener = object : LocationListener {
            override fun onLocationChanged(location: Location) {
                if (done.compareAndSet(false, true)) {
                    lm.removeUpdates(this)
                    completeHostCall(requestId, HostCallStatus.GRANTED, fixPayload(location))
                }
            }
        }
        lm.requestLocationUpdates(provider, 0L, 0f, listener, locationThread.looper)
        locationHandler.postDelayed({
            if (done.compareAndSet(false, true)) {
                lm.removeUpdates(listener)
                completeHostCall(requestId, HostCallStatus.LOCATION_UNAVAILABLE, null)
            }
        }, FIX_TIMEOUT_MS)
    }

    /** The fix as the flat string→string JSON the wire carries (numbers as
     * locale-independent Double/Long strings — Java's Double.toString always uses
     * '.', matching .NET's InvariantCulture parse). Keys mirror
     * NativeShellBridge.ParseGeolocationResult: lat/lng/accuracy/altitude/timestamp. */
    private fun fixPayload(loc: Location): Map<String, String> {
        val fix = LinkedHashMap<String, String>()
        fix["lat"] = loc.latitude.toString()
        fix["lng"] = loc.longitude.toString()
        fix["accuracy"] = (if (loc.hasAccuracy()) loc.accuracy.toDouble() else 0.0).toString()
        if (loc.hasAltitude()) fix["altitude"] = loc.altitude.toString()
        fix["timestamp"] = loc.time.toString()
        return fix
    }

    // ── Notifications (Phase 9.1 — the FIRST reuse of the 9.0 generic ABI) ────
    //
    // op=Notifications rides the SAME hostCallBegin slot geolocation uses; the
    // action lives INSIDE the flat JSON (geolocation's `mode` precedent). Every
    // completion is a NotificationStatus INTEGER via BridgeHostCallCompleter —
    // denial/restriction/error are DATA (a status 1..4 + null payload), never a
    // thrown exception across the JNA boundary and never a dropped completion (a
    // hang). show/schedule are permission-gated (POST_NOTIFICATIONS on API 33+;
    // implicitly granted below 33 — the majority fast path); cancel needs no
    // permission; check never prompts. The permission dance REUSES the geolocation
    // machinery verbatim — the same static requestCode→requestId map and
    // onRequestPermissionsResult forward — pointed at a different permission string.
    //
    // TAP-THROUGH (both halves, ZERO ABI): a shown notification carries a content
    // PendingIntent whose Intent is the 5.1 launch deep link `blazornative://<route>`
    // to MainActivity — a COLD tap relaunches and onCreate mounts the route by name.
    // A WARM tap (app alive, singleTop) lands in MainActivity.onNewIntent, which
    // dispatches the reserved "navigate" host event → .NET NavigateToAsync. Neither
    // grows the ABI (cold reuses the deep-link path; warm reuses host_event).

    /** The notification op. `action` selects show / schedule / cancel / request /
     * check (the flat-JSON vocabulary NativeShellBridge builds). show/schedule/
     * request are permission-gated; cancel and check never prompt. */
    private fun handleNotifications(requestId: Long, argsJson: String) {
        val args = FlatJson.parse(argsJson)
        val req = NotificationRequest.from(args)
        when (req.action) {
            "check" ->
                // Read-only permission peek — never prompts.
                completeHostCall(
                    requestId,
                    if (hasNotificationPermission()) NotificationStatus.GRANTED else NotificationStatus.DENIED,
                    null,
                )
            "cancel" ->
                // Idempotent and permission-free: drop a shown notification AND any
                // pending alarm by the same id, then GRANTED (nothing to deny).
                try {
                    cancelNotification(req.id)
                    completeHostCall(requestId, NotificationStatus.GRANTED, null)
                } catch (t: Throwable) {
                    onError("notifications cancel failed (request $requestId)", t)
                    completeHostCall(requestId, NotificationStatus.ERROR, null)
                }
            "show", "schedule", "request" ->
                if (hasNotificationPermission()) {
                    runNotificationAction(requestId, req)
                } else {
                    // API 33+ and not held → prompt (the geolocation machinery).
                    promptNotificationPermission(requestId, req)
                }
            else -> {
                onError("notifications: unknown action '${req.action}' (request $requestId)",
                    IllegalArgumentException("unsupported notification action ${req.action}"))
                completeHostCall(requestId, NotificationStatus.ERROR, null)
            }
        }
    }

    /** Runs the actual post/schedule (permission already held or just granted) and
     * completes GRANTED; a caught throw is DATA (Error), never a hang. `request` is
     * permission-only, so it posts nothing and simply confirms the grant. */
    private fun runNotificationAction(requestId: Long, req: NotificationRequest) {
        try {
            when (req.action) {
                "show" -> postNotification(appContext, req.id, req.title, req.body, req.route)
                "schedule" -> scheduleNotification(
                    req.id, req.title, req.body, req.whenMs ?: System.currentTimeMillis(), req.route)
                // "request" — permission-only; nothing to post.
            }
            completeHostCall(requestId, NotificationStatus.GRANTED, null)
        } catch (t: Throwable) {
            onError("notifications '${req.action}' failed (request $requestId)", t)
            completeHostCall(requestId, NotificationStatus.ERROR, null)
        }
    }

    /** Raises the POST_NOTIFICATIONS dialog, registering BOTH app-scoped maps first
     * (requestCode→requestId AND requestCode→the pending action) so a result landing
     * on a recreated Activity still routes and still knows what to post on grant. */
    private fun promptNotificationPermission(requestId: Long, req: NotificationRequest) {
        val activity = activityRef.get()
        if (activity == null) {
            onError("notifications request $requestId: no foreground Activity to prompt on",
                IllegalStateException("no Activity"))
            completeHostCall(requestId, NotificationStatus.ERROR, null)
            return
        }
        val requestCode = nextRequestCode.getAndIncrement() and 0xFFFF // low 16 bits (framework rule)
        pendingPermissionRequests[requestCode] = requestId
        pendingNotificationRequests[requestCode] = req

        val permissions = arrayOf(POST_NOTIFICATIONS_PERMISSION)
        val hook = permissionRequestHook
        if (hook != null) {
            // Test seam (instrumented only) — capture, do NOT pop the real dialog
            // (owner-phone territory, the geolocation split). The test drives the
            // result through onRequestPermissionsResult itself.
            hook(requestCode, permissions)
            return
        }
        activity.runOnUiThread { activity.requestPermissions(permissions, requestCode) }
    }

    /** POST_NOTIFICATIONS held? Below API 33 the permission did not exist and is
     * implicitly granted — the majority fast path, no manifest gate, no prompt. */
    private fun hasNotificationPermission(): Boolean =
        Build.VERSION.SDK_INT < Build.VERSION_CODES.TIRAMISU ||
            appContext.checkSelfPermission(POST_NOTIFICATIONS_PERMISSION) == PackageManager.PERMISSION_GRANTED

    /** schedule → an INEXACT AlarmManager alarm (a notification needs no exact
     * timing, so no SCHEDULE_EXACT_ALARM permission) that fires [NotificationPublisher],
     * which reconstructs and posts the notification. The publish PendingIntent is
     * keyed by [id] so cancel can target it. */
    private fun scheduleNotification(id: Int, title: String, body: String, whenMs: Long, route: String?) {
        ensureNotificationChannel(appContext)
        val am = appContext.getSystemService(Context.ALARM_SERVICE) as AlarmManager
        val pi = PendingIntent.getBroadcast(
            appContext, id, publishIntent(appContext, id, title, body, route), publishFlags(create = true))
        am.set(AlarmManager.RTC_WAKEUP, whenMs, pi) // INEXACT — set, not setExact
    }

    /** cancel → both a shown notification AND a scheduled-but-unfired alarm, by id
     * (idempotent — a missing one is a no-op). */
    private fun cancelNotification(id: Int) {
        val nm = appContext.getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
        nm.cancel(id)
        val am = appContext.getSystemService(Context.ALARM_SERVICE) as AlarmManager
        // FLAG_NO_CREATE: null when no matching alarm is pending — nothing to cancel.
        val pi = PendingIntent.getBroadcast(
            appContext, id, publishIntent(appContext, id, "", "", null), publishFlags(create = false))
        if (pi != null) {
            am.cancel(pi)
            pi.cancel()
        }
    }

    /** Every host-call completion funnels here so the instrumented tests can
     * observe the host_call_complete return code ([lastHostCallCompleteRcForTest]):
     * 0 = the .NET continuation was found and resolved (proves recreation survival),
     * 1 = unknown/already-completed id (benign). */
    private fun completeHostCall(requestId: Long, status: Int, payload: Map<String, String>?) {
        // 17.2 test seam: when set, the test owns the completion and the thread it ran on, and
        // the request ids it begins were never issued by .NET, so nothing is sent on. One test
        // differs: FaultNoticeLogAndroidTest's hook takes a real id .NET issued and forwards it
        // to blazornative_host_call_complete itself, with a malformed payload.
        completeHookForTest?.let { hook ->
            hook(requestId, status, payload, Thread.currentThread().name)
            return
        }
        val rc = BridgeHostCallCompleter.complete(requestId, status, payload)
        lastHostCallCompleteRcForTest = rc
    }

    /** 17.2 test seam: runs at the start of biometrics and secure-storage work. Signals
     * [gateReachedForTest], waits on [workGateForTest], then calls [jobFaultForTest]. All three
     * are null in production, so this does nothing there. */
    private fun testGateForWork() {
        gateReachedForTest?.countDown()
        workGateForTest?.await(30, java.util.concurrent.TimeUnit.SECONDS)
        jobFaultForTest?.invoke()
    }

    /** 17.2 test seam: waits, bounded, until the biometrics and secure-storage work queued so far
     * has run. Each executor is serial, so a latch queued behind the work is a barrier. It is a
     * barrier only for work that CAN run: 18.3 (#506), a request parked behind a held key does
     * not run until that key's prompt answers, so a drain does not wait for it. Returns false
     * when any executor's barrier did not run within [timeoutMs]: the drain then proves nothing,
     * and a caller that checks for an absence after it must fail instead of reading too early. */
    internal fun drainForTest(timeoutMs: Long = 5_000): Boolean {
        var drained = true
        for (executor in listOf(biometricsExecutor, secureStorageExecutor)) {
            val done = java.util.concurrent.CountDownLatch(1)
            executor.execute { done.countDown() }
            if (!done.await(timeoutMs, java.util.concurrent.TimeUnit.MILLISECONDS))
                drained = false
        }
        return drained
    }

    // ── Biometrics + secure storage (Phase 9.2 — the SECOND reuse of the 9.0 ABI) ─
    //
    // op=Biometrics and op=SecureStorage ride the SAME hostCallBegin slot geolocation
    // opened; the action lives INSIDE the flat JSON (geolocation's `mode` precedent).
    // Every completion is a wire-mirrored status INTEGER (BiometricStatus /
    // SecureStorageStatus) via BridgeHostCallCompleter — denial / failure / cancel /
    // lockout / not-found / auth-failed are DATA, never a thrown exception across the
    // JNA boundary and never a dropped completion (a hang, the milestone law).
    //
    // SECURE STORAGE is raw AndroidKeyStore AES-256-GCM (no dependency; distinct from
    // the plain SharedPreferences store the storageRead/Write/Delete slots back). Each
    // value is encrypted with a per-key keystore key and stored as base64(iv):base64(ct)
    // in the "blazornative_secure" SharedPreferences — the CIPHERTEXT is safe at rest;
    // the prefs file is not itself a secret store.
    //
    // THE OS-KEY-LEVEL BINDING (the security crux): a requireAuth:true secret is
    // encrypted under a key generated with setUserAuthenticationRequired(true), so the
    // OS ITSELF refuses any crypto operation on it without a fresh auth (an AES per-use
    // auth key's doFinal throws UserNotAuthenticatedException — confirmed on device).
    // getWithAuth presents a BiometricPrompt wrapping the decrypt Cipher in a
    // CryptoObject; only the OS-unlocked cipher can decrypt. A plain get of the same
    // item CANNOT satisfy the key's auth requirement and returns AuthFailed — the OS
    // enforces the gate at the key, not the app, so a control-flow bypass still cannot
    // read the plaintext. (An AES per-use-auth key requires a fresh auth for ENCRYPT
    // too, so a requireAuth:true WRITE prompts as well — the honest consequence of AES.)
    //
    // BIOMETRICS is androidx BiometricPrompt (the CryptoObject-capable Jetpack API) run
    // on the main thread against MainActivity as the FragmentActivity host. The read-only
    // `check` maps BiometricManager.canAuthenticate(BIOMETRIC_STRONG) to a status and
    // never prompts.
    //
    // THE TEST SEAM (the geolocation/notifications split, verbatim): the REAL system
    // BiometricPrompt sheet + a real fingerprint are owner-phone territory — the
    // emulator's fingerprint is a synthetic path (adb emu finger touch injects a fake
    // event) and the sheet is not CI-drivable. So [biometricGateHook], when set
    // (instrumented only), REPLACES the real prompt: the test drives the outcome and CI
    // proves the wire, the CryptoObject binding, the status mapping and denial-as-data
    // no-hang. The deterministic OS-KEY BINDING (a plain get of an auth item AuthFails)
    // is proven directly against the keystore; the real fingerprint-driven decrypt is
    // the documented UNPROVEN-until-hardware half.

    /** SharedPreferences holding the encrypted secrets (base64(iv):base64(ct) per key).
     * The ciphertext is safe at rest — the encryption keys live in the AndroidKeyStore,
     * never here. Distinct from the plain "blazornative" store (storageRead/Write). */
    private val secretPrefs: SharedPreferences =
        appContext.getSharedPreferences(SECURE_PREFS_NAME, Context.MODE_PRIVATE)

    /** The biometrics op. action=check is the read-only availability peek (never
     * prompts — the geolocation `mode:check` sibling); action=authenticate shows the OS
     * BiometricPrompt (no CryptoObject) and returns a BiometricStatus. */
    private fun handleBiometrics(requestId: Long, argsJson: String) {
        val args = FlatJson.parse(argsJson)
        when (val action = args["action"] ?: "authenticate") {
            "check" -> completeHostCall(requestId, canAuthenticateStatus(), null)
            "authenticate" -> authenticate(requestId, args["reason"] ?: "Authenticate")
            else -> {
                onError("biometrics: unknown action '$action' (request $requestId)",
                    IllegalArgumentException("unsupported biometric action $action"))
                completeHostCall(requestId, BiometricStatus.ERROR, null)
            }
        }
    }

    /** 19.5 (#600): action=authenticate, on [biometricsExecutor]. Registers a [PendingAuth]
     * before the gate, so a final destroy can deny it, then routes every answer through
     * [claimAuth], so it completes once. If the gate throws, the throw goes on to runJob, which
     * completes Error, only when this request had not answered yet; otherwise it is reported and
     * dropped, since a second completion must not follow. A registration skipped reds
     * BiometricsDestroyDenyTest's late-answer pin and its rotated-chain pin. */
    private fun authenticate(requestId: Long, reason: String) {
        val entry = PendingAuth(requestId) { completeHostCall(requestId, BiometricStatus.CANCELLED, null) }
        synchronized(authRegistrationLock) { pendingAuths[requestId] = entry }
        try {
            runBiometricGate(
                reason = reason,
                crypto = null,
                onAuthenticated = { if (claimAuth(entry)) completeHostCall(requestId, BiometricStatus.AUTHENTICATED, null) },
                onDenied = { status -> if (claimAuth(entry)) completeHostCall(requestId, status, null) },
                auth = entry,
            )
        } catch (t: Throwable) {
            if (claimAuth(entry)) throw t
            onError("biometrics: the gate threw after request $requestId had answered", t)
        }
    }

    /** BiometricManager.canAuthenticate(BIOMETRIC_STRONG) → a BiometricStatus for the
     * read-only check: SUCCESS ⇒ Authenticated ("present + enrolled + ready"); no
     * hardware / none enrolled / unavailable ⇒ Unavailable (the design's check maps
     * every non-success to Unavailable — a status, never a throw). */
    internal fun canAuthenticateStatus(): Int =
        when (BiometricManager.from(appContext)
            .canAuthenticate(BiometricManager.Authenticators.BIOMETRIC_STRONG)) {
            BiometricManager.BIOMETRIC_SUCCESS -> BiometricStatus.AUTHENTICATED
            else -> BiometricStatus.UNAVAILABLE
        }

    /** The secure-storage op. set/get/getWithAuth/delete each complete with a
     * SecureStorageStatus; get/getWithAuth carry the value in the {"value":…} payload
     * on Ok. The synchronous arms (plain get / plain set / delete) compute a
     * [SecureOutcome] and complete inline; the auth arms (auth-bound set, getWithAuth of
     * an auth item) suspend behind a BiometricPrompt and complete from its callback. */
    private fun handleSecureStorage(requestId: Long, argsJson: String) {
        val args = FlatJson.parse(argsJson)
        val key = args["key"].orEmpty()
        when (val action = args["action"] ?: "get") {
            "set" ->
                if (args["auth"] == "1") secureSetAuth(requestId, key, args["value"].orEmpty())
                else complete(requestId, secureSetPlainCore(key, args["value"].orEmpty()))
            "get" -> complete(requestId, secureGetCore(key))
            "getWithAuth" -> secureGetWithAuth(requestId, key, args["reason"] ?: "Unlock")
            "delete" -> complete(requestId, secureDeleteCore(key))
            else -> {
                onError("secure storage: unknown action '$action' (request $requestId)",
                    IllegalArgumentException("unsupported secure-storage action $action"))
                completeHostCall(requestId, SecureStorageStatus.ERROR, null)
            }
        }
    }

    private fun complete(requestId: Long, outcome: SecureOutcome) =
        completeHostCall(requestId, outcome.status, outcome.value?.let { mapOf("value" to it) })

    /** A plain (non-auth) set: provision a non-auth keystore key, encrypt, persist.
     * Prompt-free. Returns Ok, or Error on a caught failure (a status, never a throw). */
    internal fun secureSetPlainCore(key: String, value: String): SecureOutcome =
        try {
            val secretKey = provisionKey(key, requireAuth = false)
            val cipher = Cipher.getInstance(AES_GCM).apply { init(Cipher.ENCRYPT_MODE, secretKey) }
            storeBlob(key, cipher.iv, cipher.doFinal(value.toByteArray(Charsets.UTF_8)))
            SecureOutcome(SecureStorageStatus.OK, null)
        } catch (t: Throwable) {
            onError("secure set('$key') failed", t)
            SecureOutcome(secureErrorStatus(t), null)
        }

    /** An auth-bound set: provision a user-auth-required key, then encrypt BEHIND a
     * BiometricPrompt (an AES per-use-auth key's encrypt doFinal also needs a fresh
     * auth — the honest consequence of AES-at-the-key). The CryptoObject wraps the
     * encrypt Cipher the OS unlocks. A no-biometric-enrolled device fails provisioning
     * with Unavailable; a denied prompt is AuthFailed — both DATA, never a hang. */
    private fun secureSetAuth(requestId: Long, key: String, value: String) {
        val cipher: Cipher
        val iv: ByteArray
        try {
            val secretKey = provisionKey(key, requireAuth = true,
                allowDeviceCredentialForTest = setAuthAllowsDeviceCredentialForTest)
            cipher = Cipher.getInstance(AES_GCM).apply { init(Cipher.ENCRYPT_MODE, secretKey) }
            iv = cipher.iv
        } catch (t: Throwable) {
            onError("secure set('$key', auth) provisioning failed (request $requestId)", t)
            completeHostCall(requestId, secureErrorStatus(t), null)
            return
        }
        // 18.3 (#506): hold the key before the gate call; afterAuth releases it. A throw before
        // the gate is armed undoes the take, and completes Error through runJob; a request parked
        // behind it is still in the draining loop that ran this one, and continues there.
        val onDenied: (Int) -> Unit = {
            afterAuth(requestId, key, "secure set('$key', auth) denial failed to complete") {
                completeHostCall(requestId, SecureStorageStatus.AUTH_FAILED, null)
            }
        }
        val pending = holdForPrompt(key, requestId, onDenied)
        try {
            runBiometricGate(
                reason = "Confirm to store a protected secret",
                crypto = BiometricPrompt.CryptoObject(cipher),
                onAuthenticated = { result ->
                    afterAuth(requestId, key, "secure set('$key', auth) encrypt failed after auth") {
                        val c = result?.cryptoObject?.cipher ?: cipher
                        storeBlob(key, iv, c.doFinal(value.toByteArray(Charsets.UTF_8)))
                        completeHostCall(requestId, SecureStorageStatus.OK, null)
                    }
                },
                onDenied = onDenied,
                pending = pending,
            )
        } catch (t: Throwable) {
            undoHoldForPrompt(key, requestId)
            throw t
        }
    }

    /** A plain get: NotFound when absent; AUTH-BOUND ITEMS RETURN AuthFailed (a plain
     * get cannot satisfy the key's user-auth requirement — the OS-key binding, read
     * from the keystore's own KeyInfo, and the OS would refuse the decrypt regardless);
     * otherwise decrypt and return the value on Ok. */
    internal fun secureGetCore(key: String): SecureOutcome =
        try {
            val blob = loadBlob(key)
            val secretKey = loadKey(key)
            when {
                blob == null || secretKey == null -> SecureOutcome(SecureStorageStatus.NOT_FOUND, null)
                keyRequiresAuth(secretKey) -> SecureOutcome(SecureStorageStatus.AUTH_FAILED, null)
                else -> SecureOutcome(SecureStorageStatus.OK, decrypt(secretKey, blob))
            }
        } catch (t: Throwable) {
            onError("secure get('$key') failed", t)
            SecureOutcome(secureErrorStatus(t), null)
        }

    /** getWithAuth: NotFound when absent; a NON-auth item is read directly (no prompt
     * to show); an AUTH-BOUND item inits the decrypt Cipher, wraps it in a CryptoObject
     * and lets the OS unlock it behind a fresh BiometricPrompt — only the OS-unlocked
     * cipher can decrypt (a plain get above correctly AuthFails). Denial/failure ⇒
     * AuthFailed, DATA, never a hang. */
    private fun secureGetWithAuth(requestId: Long, key: String, reason: String) {
        val blob: SecretBlob
        val secretKey: SecretKey
        val cipher: Cipher
        try {
            val b = loadBlob(key); val k = loadKey(key)
            if (b == null || k == null) { completeHostCall(requestId, SecureStorageStatus.NOT_FOUND, null); return }
            if (!keyRequiresAuth(k)) {
                completeHostCall(requestId, SecureStorageStatus.OK, mapOf("value" to decrypt(k, b)))
                return
            }
            blob = b; secretKey = k
            cipher = Cipher.getInstance(AES_GCM).apply {
                init(Cipher.DECRYPT_MODE, secretKey, GCMParameterSpec(GCM_TAG_BITS, blob.iv))
            }
        } catch (t: Throwable) {
            onError("secure getWithAuth('$key') failed (request $requestId)", t)
            completeHostCall(requestId, secureErrorStatus(t), null)
            return
        }
        // 18.3 (#506): hold the key before the gate call, as secureSetAuth does.
        val onDenied: (Int) -> Unit = {
            afterAuth(requestId, key, "secure getWithAuth('$key') denial failed to complete") {
                completeHostCall(requestId, SecureStorageStatus.AUTH_FAILED, null)
            }
        }
        val pending = holdForPrompt(key, requestId, onDenied)
        try {
            runBiometricGate(
                reason = reason,
                crypto = BiometricPrompt.CryptoObject(cipher),
                onAuthenticated = { result ->
                    afterAuth(requestId, key, "secure getWithAuth('$key') decrypt failed after auth") {
                        // The OS-unlocked cipher from the CryptoObject is the ONLY one that
                        // can decrypt — use it, never a fresh unbound cipher.
                        val c = result?.cryptoObject?.cipher ?: cipher
                        val plain = String(c.doFinal(blob.ct), Charsets.UTF_8)
                        completeHostCall(requestId, SecureStorageStatus.OK, mapOf("value" to plain))
                    }
                },
                onDenied = onDenied,
                pending = pending,
            )
        } catch (t: Throwable) {
            undoHoldForPrompt(key, requestId)
            throw t
        }
    }

    /** delete: drop the keystore key AND the stored ciphertext. Idempotent — a missing
     * key is still Ok (nothing to remove). */
    internal fun secureDeleteCore(key: String): SecureOutcome =
        try {
            androidKeyStore().deleteEntry(aliasFor(key))
            secretPrefs.edit().remove(key).commit()
            SecureOutcome(SecureStorageStatus.OK, null)
        } catch (t: Throwable) {
            onError("secure delete('$key') failed", t)
            SecureOutcome(SecureStorageStatus.ERROR, null)
        }

    /**
     * Presents the OS BiometricPrompt on the main thread against MainActivity as the
     * FragmentActivity host (with [crypto] when this auth gates a keystore cipher), OR,
     * when [biometricGateHook] is set (instrumented only), hands a [BiometricGate] to
     * the test INSTEAD OF popping the real system sheet — the geolocation/notifications
     * split (the real prompt is owner-phone territory; the emulator's is synthetic).
     * [onAuthenticated] runs on a successful auth; [onDenied] gets a BiometricStatus for
     * every non-success terminal (cancel/lockout/unavailable/error) — all DATA.
     * 18.3 (#506): a secure-storage gate passes its [pending] entry, so main can record the real
     * prompt for [onHostActivityDestroyed] to cancel. After that destroy no prompt can show, so
     * the gate denies at once, before the hook as well, since the hook stands in for a prompt.
     * 19.5 (#600): an authenticate gate passes its [auth] entry for the same reason. A gate denied
     * because this bridge's Activity was destroyed for good, at the entry check or on main,
     * completes Cancelled, the status the final destroy's deny gives a gate already up, so for
     * this bridge's own Activity, once the destroy has run, a gate gets Cancelled whether it was
     * up before the destroy or reached the gate after it; pinned at the entry by
     * BiometricsDestroyDenyTest.a_destroy_before_the_gate_cancels_the_authenticate, unpinned on
     * main, which needs a real prompt. A crypto gate keeps AuthFailed, and every other denial
     * keeps its status: no FragmentActivity, a stopped or finishing Activity, or one a
     * configuration change destroyed, is Error. Error stays there because none of them is this
     * bridge's own final destroy: a stopped Activity may come back, and a configuration-destroyed
     * one was replaced, not finished, so Cancelled, which says the app cancelled the request on
     * its own final destroy, would not be true of them. Two known Error cases follow from that:
     * a gate that reaches main between finish() and onDestroy takes the finishing branch, and a
     * predecessor's request that drains after its chain's deny has run reaches main on its
     * configuration-destroyed Activity. Both complete Error, once; neither hangs.
     */
    private fun runBiometricGate(
        reason: String,
        crypto: BiometricPrompt.CryptoObject?,
        onAuthenticated: (BiometricPrompt.AuthenticationResult?) -> Unit,
        onDenied: (Int) -> Unit,
        pending: PendingPrompt? = null,
        auth: PendingAuth? = null,
    ) {
        gateThrowForTest?.invoke()
        if (hostActivityDestroyed) {
            onDenied(if (crypto != null) SecureStorageStatus.AUTH_FAILED else BiometricStatus.CANCELLED)
            return
        }
        val hook = biometricGateHook
        if (hook != null) {
            hook(BiometricGate(crypto != null, onAuthenticated, onDenied))
            return
        }
        val activity = activityRef.get() as? FragmentActivity
        if (activity == null) {
            // No FragmentActivity to prompt on — DATA, not a hang.
            onError("biometric prompt: no foreground FragmentActivity",
                IllegalStateException("no FragmentActivity"))
            onDenied(if (crypto != null) SecureStorageStatus.AUTH_FAILED else BiometricStatus.ERROR)
            return
        }
        activity.runOnUiThread {
            // 18.3 (#506): this runs after the caller returned, so a throw here would otherwise go
            // uncaught on main and never answer: the request would hang, and a held key with it.
            // A prompt that cannot be shown is a denial, DATA.
            // 18.3 (#506): so is a gate whose Activity cannot show it: stopped, so its
            // FragmentManager has saved its state, finishing, or destroyed. androidx drops the
            // prompt silently there ("Called after onSaveInstanceState"), nothing would answer,
            // and the key would stay held, even if the user comes back and no destroy follows.
            // That covers a gate that reaches main after onHostActivityDestroyed, a request begun
            // or drained while the app is in the background, and a request drained after a
            // configuration change, which leaves this bridge on the old Activity.
            // 19.5 (#600): read once, so the condition and the status below agree.
            val destroyed = hostActivityDestroyed
            if (destroyed || activity.supportFragmentManager.isStateSaved ||
                activity.isDestroyed || activity.isFinishing
            ) {
                onDenied(when {
                    crypto != null -> SecureStorageStatus.AUTH_FAILED
                    destroyed -> BiometricStatus.CANCELLED
                    else -> BiometricStatus.ERROR
                })
                return@runOnUiThread
            }
            try {
                promptThrowForTest?.invoke()
                val prompt = BiometricPrompt(
                    activity, ContextCompat.getMainExecutor(appContext),
                    object : BiometricPrompt.AuthenticationCallback() {
                        override fun onAuthenticationSucceeded(result: BiometricPrompt.AuthenticationResult) =
                            onAuthenticated(result)

                        // Non-terminal on device (retry allowed; the sheet stays up) — do
                        // NOT complete here. A terminal outcome arrives via onError
                        // (cancel/lockout) or a later success, so the await never hangs.
                        override fun onAuthenticationFailed() {}

                        override fun onAuthenticationError(code: Int, msg: CharSequence) =
                            onDenied(errorCodeToStatus(code, crypto != null))
                    })
                val info = BiometricPrompt.PromptInfo.Builder()
                    .setTitle(reason)
                    .setNegativeButtonText("Cancel")
                    .setAllowedAuthenticators(BiometricManager.Authenticators.BIOMETRIC_STRONG)
                    .build()
                pending?.prompt = prompt
                auth?.prompt = prompt
                if (crypto != null) prompt.authenticate(info, crypto) else prompt.authenticate(info)
            } catch (t: Throwable) {
                onError("biometric prompt: could not be shown", t)
                onDenied(if (crypto != null) SecureStorageStatus.AUTH_FAILED else BiometricStatus.ERROR)
            }
        }
    }

    /** A BiometricPrompt error code → a status. For a storage gate ([storage] true) it
     * folds into SecureStorageStatus (AuthFailed/Unavailable); for standalone
     * authenticate it is the full BiometricStatus (Cancelled/LockedOut/Unavailable). */
    private fun errorCodeToStatus(code: Int, storage: Boolean): Int = when (code) {
        BiometricPrompt.ERROR_USER_CANCELED, BiometricPrompt.ERROR_NEGATIVE_BUTTON,
        BiometricPrompt.ERROR_CANCELED ->
            if (storage) SecureStorageStatus.AUTH_FAILED else BiometricStatus.CANCELLED
        BiometricPrompt.ERROR_LOCKOUT, BiometricPrompt.ERROR_LOCKOUT_PERMANENT ->
            if (storage) SecureStorageStatus.AUTH_FAILED else BiometricStatus.LOCKED_OUT
        BiometricPrompt.ERROR_NO_BIOMETRICS, BiometricPrompt.ERROR_HW_NOT_PRESENT,
        BiometricPrompt.ERROR_HW_UNAVAILABLE, BiometricPrompt.ERROR_NO_DEVICE_CREDENTIAL ->
            if (storage) SecureStorageStatus.UNAVAILABLE else BiometricStatus.UNAVAILABLE
        else -> if (storage) SecureStorageStatus.AUTH_FAILED else BiometricStatus.ERROR
    }

    // ── Keystore helpers (raw AndroidKeyStore AES-256-GCM) ────────────────────

    private fun aliasFor(key: String): String = KEY_ALIAS_PREFIX + key

    private fun androidKeyStore(): KeyStore =
        KeyStore.getInstance(ANDROID_KEYSTORE).apply { load(null) }

    /** Generates a fresh AES-256-GCM key for [key] (deleting any prior). A
     * [requireAuth] key is generated with setUserAuthenticationRequired(true) — the
     * OS-KEY-LEVEL binding — so the OS refuses every crypto op on it without a fresh
     * biometric auth (API 30+ pins BIOMETRIC_STRONG via setUserAuthenticationParameters;
     * such a key can only be GENERATED on a device with an enrolled biometric — a
     * no-biometric device surfaces as Unavailable, DATA). [allowDeviceCredentialForTest]
     * additionally permits the device credential, used ONLY by the instrumented binding
     * test so an auth-bound key can be provisioned on a CI emulator that has a lock-screen
     * PIN but no scriptable fingerprint; production is biometric-only. */
    internal fun provisionKey(
        key: String,
        requireAuth: Boolean,
        allowDeviceCredentialForTest: Boolean = false,
    ): SecretKey {
        androidKeyStore().deleteEntry(aliasFor(key))
        val gen = KeyGenerator.getInstance(KeyProperties.KEY_ALGORITHM_AES, ANDROID_KEYSTORE)
        val spec = KeyGenParameterSpec.Builder(
            aliasFor(key), KeyProperties.PURPOSE_ENCRYPT or KeyProperties.PURPOSE_DECRYPT)
            .setBlockModes(KeyProperties.BLOCK_MODE_GCM)
            .setEncryptionPaddings(KeyProperties.ENCRYPTION_PADDING_NONE)
            .setKeySize(256)
        if (requireAuth) {
            spec.setUserAuthenticationRequired(true)
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.R) {
                val types = if (allowDeviceCredentialForTest)
                    KeyProperties.AUTH_BIOMETRIC_STRONG or KeyProperties.AUTH_DEVICE_CREDENTIAL
                else KeyProperties.AUTH_BIOMETRIC_STRONG
                spec.setUserAuthenticationParameters(0, types)
            }
        }
        gen.init(spec.build())
        return gen.generateKey()
    }

    private fun loadKey(key: String): SecretKey? =
        androidKeyStore().getKey(aliasFor(key), null) as? SecretKey

    /** Reads the keystore's OWN record of whether [secretKey] is user-auth-bound
     * (KeyInfo.isUserAuthenticationRequired) — the OS-key property, not an app flag. A
     * plain get of such a key cannot proceed (the OS would refuse the decrypt); this is
     * the deterministic tripwire the "drop setUserAuthenticationRequired" mutation reds. */
    private fun keyRequiresAuth(secretKey: SecretKey): Boolean =
        try {
            val factory = SecretKeyFactory.getInstance(secretKey.algorithm, ANDROID_KEYSTORE)
            (factory.getKeySpec(secretKey, KeyInfo::class.java) as KeyInfo).isUserAuthenticationRequired
        } catch (t: Throwable) {
            // A key whose auth binding we cannot read is treated as auth-bound (fail
            // closed — never hand back plaintext on an unreadable gate).
            true
        }

    private fun decrypt(secretKey: SecretKey, blob: SecretBlob): String {
        val cipher = Cipher.getInstance(AES_GCM).apply {
            init(Cipher.DECRYPT_MODE, secretKey, GCMParameterSpec(GCM_TAG_BITS, blob.iv))
        }
        return String(cipher.doFinal(blob.ct), Charsets.UTF_8)
    }

    private fun storeBlob(key: String, iv: ByteArray, ct: ByteArray) {
        val encoded = Base64.encodeToString(iv, Base64.NO_WRAP) + ":" +
            Base64.encodeToString(ct, Base64.NO_WRAP)
        check(secretPrefs.edit().putString(key, encoded).commit()) {
            "secure store commit failed for '$key'"
        }
    }

    private fun loadBlob(key: String): SecretBlob? {
        val encoded = secretPrefs.getString(key, null) ?: return null
        val parts = encoded.split(":")
        if (parts.size != 2) return null
        return SecretBlob(
            Base64.decode(parts[0], Base64.NO_WRAP), Base64.decode(parts[1], Base64.NO_WRAP))
    }

    /** A provisioning failure for an auth-bound key on a device with no enrolled
     * biometric (KeyGenerator throws) is Unavailable, not Error — the honest "no secure
     * biometric here" status. Everything else caught is Error. */
    private fun secureErrorStatus(t: Throwable): Int =
        if (t is java.security.InvalidAlgorithmParameterException || t is IllegalStateException)
            SecureStorageStatus.UNAVAILABLE
        else SecureStorageStatus.ERROR

    /** The parsed ciphertext blob (a fresh GCM IV per write; the tag rides the
     * ciphertext). */
    private class SecretBlob(val iv: ByteArray, val ct: ByteArray)

    /** The outcome of a synchronous secure-storage op — a status and, only on Ok get,
     * the value (the GeolocationResult/SecretResult twin). */
    internal data class SecureOutcome(val status: Int, val value: String?)

    /**
     * The test seam's handle on a pending biometric auth (instrumented only). [succeed]
     * drives a successful auth; [deny] drives a terminal denial with a status. For a
     * storage CryptoObject gate, a hook [succeed] CANNOT unlock the OS-bound cipher (no
     * real auth happened) so the shell's decrypt/encrypt still refuses — the seam proves
     * the wire + the CryptoObject binding + denial-as-data no-hang, never the real
     * OS-unlocked decrypt (owner-phone territory).
     */
    class BiometricGate internal constructor(
        val hasCryptoObject: Boolean,
        private val onAuthenticated: (BiometricPrompt.AuthenticationResult?) -> Unit,
        private val onDenied: (Int) -> Unit,
    ) {
        fun succeed() = onAuthenticated(null)
        fun deny(status: Int) = onDenied(status)
    }

    private fun performFetch(requestId: Long, request: BridgeFetchRequest) {
        try {
            val conn = URL(request.url).openConnection() as HttpURLConnection
            try {
                conn.connectTimeout = CONNECT_TIMEOUT_MS
                conn.readTimeout = READ_TIMEOUT_MS
                conn.requestMethod = request.method // PATCH throws here — quirk (c)
                // Forwarded verbatim — incl. Accept-Encoding, see (b).
                for ((name, value) in request.headers) conn.setRequestProperty(name, value)
                request.body?.let { body ->
                    conn.doOutput = true
                    conn.outputStream.use { it.write(body.toByteArray(Charsets.UTF_8)) }
                }

                val status = conn.responseCode
                // HTTP 4xx/5xx are SUCCESS (the transport worked; the status
                // code IS the answer) — but HttpURLConnection throws from
                // inputStream for them; the body lives on errorStream.
                val stream = if (status >= 400) conn.errorStream else conn.inputStream
                val body = stream?.use { it.readBytes().toString(Charsets.UTF_8) } ?: ""

                // One value per header name — semantics note (d): collapse is
                // firstOrNull over headerFields' REVERSE-arrival-order lists.
                // The null key is the HTTP status line, not a header.
                val headers = LinkedHashMap<String, String>()
                for ((name, values) in conn.headerFields) {
                    if (name == null) continue
                    values.firstOrNull()?.let { headers[name] = it }
                }

                BridgeFetchCompleter.completeSuccess(requestId, status, body, headers)
            } finally {
                conn.disconnect()
            }
        } catch (t: Throwable) {
            // Transport failure (DNS/connect/timeout/policy) — surfaces
            // .NET-side as an HttpRequestException carrying this message.
            onError("shell bridge fetch failed (completed request $requestId as failure)", t)
            BridgeFetchCompleter.completeFailure(
                requestId, "${request.method} ${request.url} failed: $t"
            )
        }
    }

    /** The parsed notification request — the flat-JSON args NativeShellBridge builds
     * (every field a string; `id` decimal, `when` Unix epoch MILLISECONDS). Held
     * whole in the app-scoped pending map so a grant that lands on a recreated
     * Activity still knows exactly what to post. */
    private data class NotificationRequest(
        val action: String,
        val id: Int,
        val title: String,
        val body: String,
        val whenMs: Long?,
        val route: String?,
    ) {
        companion object {
            fun from(args: Map<String, String>): NotificationRequest = NotificationRequest(
                action = args["action"] ?: "show",
                id = args["id"]?.toIntOrNull() ?: 0,
                title = args["title"].orEmpty(),
                body = args["body"].orEmpty(),
                whenMs = args["when"]?.toLongOrNull(),
                route = args["route"],
            )
        }
    }

    /**
     * The scheduled-notification publisher (Phase 9.1). A MANIFEST-declared
     * receiver — not a runtime one — precisely so a `schedule` alarm still fires
     * after the app process is killed (a runtime receiver dies with the process).
     * The [AlarmManager] hands it the id/title/body/route as extras; it rebuilds the
     * notification through the SAME [postNotification] the immediate `show` path
     * uses (one builder, no drift). Declared in the manifest as the nested binary
     * name `io.blazornative.shell.AndroidShellBridge$NotificationPublisher`.
     */
    class NotificationPublisher : BroadcastReceiver() {
        override fun onReceive(context: Context, intent: Intent) {
            postNotification(
                context.applicationContext,
                intent.getIntExtra(EXTRA_ID, 0),
                intent.getStringExtra(EXTRA_TITLE).orEmpty(),
                intent.getStringExtra(EXTRA_BODY).orEmpty(),
                intent.getStringExtra(EXTRA_ROUTE),
            )
        }
    }

    /** Test seam (instrumented only): provisions an AUTH-BOUND keystore key for [key]
     * and writes a stored blob WITHOUT encrypting (an AES per-use-auth key's encrypt
     * needs a real auth, which is not CI-scriptable). Lets the binding test set up an
     * auth-bound item so a plain [secureGetCore] can prove it returns AuthFailed. Uses
     * the device-credential fallback so the key generates on a CI emulator with a PIN
     * but no enrolled fingerprint. Returns true if provisioned. */
    internal fun writeAuthBoundSecretForTest(key: String): Boolean =
        try {
            provisionKey(key, requireAuth = true, allowDeviceCredentialForTest = true)
            // A dummy blob — a plain get AuthFails at the key BEFORE any decrypt, so the
            // bytes need not be valid ciphertext (the mutation that drops the auth flag
            // makes the get attempt the decrypt, which then fails the GCM tag → Error,
            // still ≠ AuthFailed, so the tripwire reds either way).
            storeBlob(key, ByteArray(12), ByteArray(32))
            true
        } catch (t: Throwable) {
            onError("writeAuthBoundSecretForTest('$key') failed", t)
            false
        }

    /** 18.3 (#506) test seam: whether a stored ciphertext blob exists for [key], so a pin can
     * prove no orphan blob survives a delete. Reads the prefs only. */
    internal fun hasBlobForTest(key: String): Boolean = loadBlob(key) != null

    /** 18.7 (#396) test seam: whether the AndroidKeyStore holds a key entry for [key], so a pin can
     * prove a refused auth-bound set left no key behind. Reads the keystore only. */
    internal fun hasKeystoreEntryForTest(key: String): Boolean =
        androidKeyStore().containsAlias(aliasFor(key))

    /** 18.3 (#506) test seam: whether [key] is held by a pending prompt, on any bridge since 18.4.
     * Reads [held] on the secure-storage executor, its only thread, through a latch, as
     * [drainForTest] does. */
    internal fun isKeyHeldForTest(key: String): Boolean {
        val result = java.util.concurrent.atomic.AtomicBoolean(false)
        val done = java.util.concurrent.CountDownLatch(1)
        secureStorageExecutor.execute {
            result.set(held.containsKey(key))
            done.countDown()
        }
        check(done.await(5_000, java.util.concurrent.TimeUnit.MILLISECONDS)) {
            "secure-storage executor did not answer"
        }
        return result.get()
    }

    /** 18.4 (#601) test seam: runs [releaseHold] for [key] and [requestId] on the secure-storage
     * executor, as an answer on this bridge would, so a pin can release from one bridge with the
     * request id another bridge's hold uses. Production never calls it. Returns at once; drain to
     * wait for it. */
    @VisibleForTesting internal fun releaseHoldForTest(key: String, requestId: Long) {
        secureStorageExecutor.execute { releaseHold(key, PromptId(this, requestId)) }
    }

    // ── Camera (Phase 9.3 — the THIRD reuse of the 9.0 ABI, the last M9 capability) ─
    //
    // op=Camera rides the SAME hostCallBegin slot geolocation opened; the action lives
    // INSIDE the flat JSON (geolocation's `mode` precedent). Every completion is a
    // wire-mirrored CameraStatus INTEGER via BridgeHostCallCompleter — cancel / unavailable /
    // error are DATA (a status 1..4 + null payload), never a thrown exception across the JNA
    // boundary and never a dropped completion (a hang, the milestone law).
    //
    // THE INTENT PATH — NO runtime CAMERA permission. capture launches
    // MediaStore.ACTION_IMAGE_CAPTURE and hands off to the SYSTEM camera app, which owns the
    // sensor and its permission; the shell only supplies the output URI (via a FileProvider)
    // and receives the result. So there is no CAMERA-permission branch on Android at all
    // (denial-as-data still holds for Unavailable/Cancelled/Error). The direct Camera2/CameraX
    // path — an in-app camera UI that WOULD need the runtime permission — is rejected for 9.3.
    //
    // THE IMAGE HANDOFF — a file PATH, not bytes. The camera app writes a full-res JPEG to the
    // FileProvider content:// URI; the shell then downsamples to maxDim, NORMALIZES EXIF (bakes
    // the rotation into the pixels AND resets the tag to identity — a re-encoded JPEG carries no
    // orientation tag, so Coil/Kingfisher, which honor EXIF on decode, do NOT rotate a second
    // time), re-encodes at `quality`, and returns {"path":"file://…","width","height","bytes"}.
    // The bytes never cross the C-ABI. The temp file lives in an app-CACHE subdir the app owns
    // after handoff; each capture first PRUNES that subdir to a bounded budget (keep-last-N) as
    // the leak backstop.
    //
    // THE ACTIVITY-RESULT SPLIT (the geolocation recreation-survival split, verbatim): the
    // capture Intent's result lands in MainActivity.onActivityResult, which forwards to
    // [onCameraResult]. The requestCode→pending map is APP-SCOPED (static) so a result landing
    // on a recreated Activity still routes to the in-flight .NET requestId; the pending record
    // carries the output File + the options, holding no Activity ref.
    //
    // THE TEST SEAM (the geolocation/notifications/biometrics split, verbatim): the REAL system
    // camera app's shutter is not CI-drivable under instrumentation (the emulator's is a
    // synthetic scene, not a lens; the real camera-app UI is owner-phone territory). So
    // [cameraCaptureHook], when set (instrumented only), REPLACES the real Intent launch: it
    // hands the test a [CameraCapture] bound to the SAME FileProvider output URI and the SAME
    // result-processing path, so CI asserts the FILE→BnImage contract deterministically —
    // captureScene writes synthetic bytes THROUGH the FileProvider URI (exercising the provider
    // authority for real) and delivers RESULT_OK; cancel() delivers RESULT_CANCELED. The real
    // camera-app UI + a real sensor + real EXIF off a real capture are the documented
    // UNPROVEN-until-hardware half (owner's phone).

    /** The camera op. action=check is the read-only availability peek (never launches the
     * camera UI — the geolocation `mode:check` sibling); action=capture launches
     * ACTION_IMAGE_CAPTURE (or the seam) and returns a CameraStatus + a {"path",…} payload on
     * Captured. maxDim/quality ride the flat JSON (numbers string-encoded). */
    private fun handleCamera(requestId: Long, argsJson: String) {
        val args = FlatJson.parse(argsJson)
        when (val action = args["action"] ?: "capture") {
            "check" -> completeHostCall(requestId, cameraAvailabilityStatus(), null)
            "capture" -> capturePhoto(
                requestId,
                CaptureOptions(
                    // maxDim: absent OR unparseable → the default; a 0 is a DELIBERATE
                    // "keep full resolution" opt-in (documented on .NET's CaptureOptions
                    // and honored by scaleToMaxDim), so it is preserved, not overridden.
                    maxDim = args["maxDim"]?.toIntOrNull() ?: DEFAULT_MAX_DIM,
                    // quality: 0 is NOT a valid JPEG quality (the range is 1..100), so a 0
                    // — which is exactly what a marshalled default(CaptureOptions) sends
                    // (#178) — means UNSET, not "encode at coerceIn(1,100)→1" (all-255
                    // quantisation, visibly posterised). takeIf { it > 0 } routes a 0
                    // (or negative) to the documented default rather than the worst case.
                    quality = args["quality"]?.toIntOrNull()?.takeIf { it > 0 } ?: DEFAULT_QUALITY,
                ),
            )
            else -> {
                onError("camera: unknown action '$action' (request $requestId)",
                    IllegalArgumentException("unsupported camera action $action"))
                completeHostCall(requestId, CameraStatus.ERROR, null)
            }
        }
    }

    /** Is a system camera app present to satisfy ACTION_IMAGE_CAPTURE? Captured ("present +
     * usable" — no capture ran) when one resolves; Unavailable (the honest no-camera answer)
     * otherwise. Needs the manifest `<queries>` for IMAGE_CAPTURE on API 30+ (package
     * visibility). Never prompts, never launches the camera UI. */
    internal fun cameraAvailabilityStatus(): Int =
        if (Intent(MediaStore.ACTION_IMAGE_CAPTURE).resolveActivity(appContext.packageManager) != null)
            CameraStatus.CAPTURED
        else CameraStatus.UNAVAILABLE

    /** Launches ACTION_IMAGE_CAPTURE (or, under the seam, hands the test a [CameraCapture]). The
     * capture dir is PRUNED first (the leak backstop). A missing FileProvider/authority or no
     * resolving camera app is DATA (Error/Unavailable), never a thrown exception, never a hang. */
    private fun capturePhoto(requestId: Long, options: CaptureOptions) {
        pruneCaptureDir() // the leak backstop — keep-last-N, before every capture

        val outputFile: File
        val outputUri: Uri
        try {
            outputFile = newCaptureFile()
            outputUri = FileProvider.getUriForFile(appContext, fileProviderAuthority(), outputFile)
        } catch (t: Throwable) {
            // A mis-authoritied/misconfigured FileProvider throws here — DATA, not a crash.
            onError("camera capture: could not build the FileProvider output URI (request $requestId)", t)
            completeHostCall(requestId, CameraStatus.ERROR, null)
            return
        }

        val hook = cameraCaptureHook
        if (hook != null) {
            // Test seam (instrumented only) — the real system camera app's shutter is not
            // CI-drivable (owner-phone territory). The test writes a synthetic scene THROUGH the
            // FileProvider URI and delivers the result through the SAME processing path.
            hook(CameraCapture(
                outputUri,
                writeScene = { bytes -> writeThroughProvider(outputUri, bytes) },
                onResult = { resultCode -> completeCameraCapture(requestId, resultCode, outputFile, options) },
            ))
            return
        }

        val intent = Intent(MediaStore.ACTION_IMAGE_CAPTURE)
            .putExtra(MediaStore.EXTRA_OUTPUT, outputUri)
            .addFlags(Intent.FLAG_GRANT_WRITE_URI_PERMISSION)
        if (intent.resolveActivity(appContext.packageManager) == null) {
            // No camera app to satisfy the Intent — Unavailable, DATA.
            completeHostCall(requestId, CameraStatus.UNAVAILABLE, null)
            return
        }
        val activity = activityRef.get()
        if (activity == null) {
            onError("camera capture $requestId: no foreground Activity to launch the camera on",
                IllegalStateException("no Activity"))
            completeHostCall(requestId, CameraStatus.UNAVAILABLE, null)
            return
        }
        val requestCode = nextRequestCode.getAndIncrement() and 0xFFFF // low 16 bits (framework rule)
        pendingCameraRequests[requestCode] = CameraPending(requestId, outputFile, options)
        activity.runOnUiThread {
            @Suppress("DEPRECATION") // startActivityForResult — the result routes via onActivityResult
            activity.startActivityForResult(intent, requestCode)
        }
    }

    /**
     * The forwarding target for MainActivity.onActivityResult — reads the APP-SCOPED map (so a
     * recreated Activity routes to the in-flight requestId) and completes the .NET call. Returns
     * true when the requestCode was one of ours (found + routed), false otherwise (a foreign
     * requestCode the shell never issued — the caller ignores it).
     */
    fun onCameraResult(requestCode: Int, resultCode: Int): Boolean {
        val pending = pendingCameraRequests.remove(requestCode) ?: return false
        completeCameraCapture(pending.requestId, resultCode, pending.outputFile, pending.options)
        return true
    }

    /** RESULT_CANCELED (the user backed out) → Cancelled, NO path — DATA, never a hang.
     * RESULT_OK → process the written file (downscale + EXIF-normalize + re-encode) OFF the main
     * thread and complete Captured with the {"path",…} payload, or Error on a caught failure. */
    internal fun completeCameraCapture(requestId: Long, resultCode: Int, outputFile: File, options: CaptureOptions) {
        if (resultCode != Activity.RESULT_OK) {
            completeHostCall(requestId, CameraStatus.CANCELLED, null)
            return
        }
        // Decoding a multi-MB JPEG is heavy — never on the main thread / dispatch lane.
        cameraExecutor.execute {
            val outcome = processCapturedFile(outputFile, options)
            completeHostCall(requestId, outcome.status, outcome.payload)
        }
    }

    /** Writes [bytes] THROUGH the FileProvider content URI — exactly as the system camera app
     * writes to EXTRA_OUTPUT. Used by the capture seam so CI exercises the provider authority
     * for real (a mis-authoritied provider fails to open the stream). */
    private fun writeThroughProvider(uri: Uri, bytes: ByteArray) {
        (appContext.contentResolver.openOutputStream(uri)
            ?: error("could not open the FileProvider output URI for writing: $uri"))
            .use { it.write(bytes) }
    }

    /**
     * Downsamples [file] to [CaptureOptions.maxDim] on the long edge, NORMALIZES EXIF
     * orientation (bakes the rotation into the pixels AND resets the tag — a re-encoded JPEG
     * carries no orientation tag, so a raw-file consumer gets an upright image and Coil/
     * Kingfisher do NOT rotate a second time), re-encodes JPEG at [CaptureOptions.quality] back
     * into the same cache file, and reports the FINAL dimensions + byte size. A decode/encode
     * failure is DATA (Error), never a throw. `internal` so the direct instrumented test can
     * drive it against a synthetic input and assert the bounded dims + the identity tag.
     */
    internal fun processCapturedFile(file: File, options: CaptureOptions): CaptureOutcome =
        try {
            val orientation = readExifOrientation(file)

            val bounds = BitmapFactory.Options().apply { inJustDecodeBounds = true }
            BitmapFactory.decodeFile(file.absolutePath, bounds)
            if (bounds.outWidth <= 0 || bounds.outHeight <= 0) {
                onError("camera capture: '$file' did not decode to a bitmap",
                    IllegalStateException("empty/undecodable capture"))
                CaptureOutcome(CameraStatus.ERROR, null, 0, 0, 0)
            } else {
                val decodeOpts = BitmapFactory.Options().apply {
                    inSampleSize = computeInSampleSize(bounds.outWidth, bounds.outHeight, options.maxDim)
                }
                var bmp = BitmapFactory.decodeFile(file.absolutePath, decodeOpts)
                    ?: error("BitmapFactory.decodeFile returned null for $file")
                // Bake the EXIF rotation into the pixels FIRST (so the reported dims are upright),
                // then bound the long edge to maxDim.
                bmp = applyExifRotation(bmp, orientation)
                bmp = scaleToMaxDim(bmp, options.maxDim)
                FileOutputStream(file).use {
                    bmp.compress(Bitmap.CompressFormat.JPEG, options.quality.coerceIn(1, 100), it)
                }
                val outcome = CaptureOutcome(
                    CameraStatus.CAPTURED, "file://" + file.absolutePath, bmp.width, bmp.height, file.length())
                bmp.recycle()
                outcome
            }
        } catch (t: Throwable) {
            onError("camera capture processing failed for '$file'", t)
            CaptureOutcome(CameraStatus.ERROR, null, 0, 0, 0)
        }

    /** The captured photo's EXIF orientation tag (ORIENTATION_NORMAL when absent/unreadable). */
    private fun readExifOrientation(file: File): Int =
        try {
            ExifInterface(file.absolutePath)
                .getAttributeInt(ExifInterface.TAG_ORIENTATION, ExifInterface.ORIENTATION_NORMAL)
        } catch (t: Throwable) {
            ExifInterface.ORIENTATION_NORMAL
        }

    /** Applies an EXIF orientation to [bmp], returning an upright bitmap (the input recycled if a
     * new one is produced). Identity for ORIENTATION_NORMAL/undefined. */
    private fun applyExifRotation(bmp: Bitmap, orientation: Int): Bitmap {
        val matrix = Matrix()
        when (orientation) {
            ExifInterface.ORIENTATION_ROTATE_90 -> matrix.postRotate(90f)
            ExifInterface.ORIENTATION_ROTATE_180 -> matrix.postRotate(180f)
            ExifInterface.ORIENTATION_ROTATE_270 -> matrix.postRotate(270f)
            ExifInterface.ORIENTATION_FLIP_HORIZONTAL -> matrix.postScale(-1f, 1f)
            ExifInterface.ORIENTATION_FLIP_VERTICAL -> matrix.postScale(1f, -1f)
            ExifInterface.ORIENTATION_TRANSPOSE -> { matrix.postRotate(90f); matrix.postScale(-1f, 1f) }
            ExifInterface.ORIENTATION_TRANSVERSE -> { matrix.postRotate(270f); matrix.postScale(-1f, 1f) }
            else -> return bmp // NORMAL / undefined — nothing to bake
        }
        val rotated = Bitmap.createBitmap(bmp, 0, 0, bmp.width, bmp.height, matrix, true)
        if (rotated !== bmp) bmp.recycle()
        return rotated
    }

    /** Scales [bmp] so its LONG edge is at most [maxDim] (a `null`/`0`/negative maxDim keeps full
     * resolution). Never upscales. */
    private fun scaleToMaxDim(bmp: Bitmap, maxDim: Int): Bitmap {
        if (maxDim <= 0) return bmp
        val longEdge = maxOf(bmp.width, bmp.height)
        if (longEdge <= maxDim) return bmp
        val ratio = maxDim.toDouble() / longEdge
        val w = (bmp.width * ratio).toInt().coerceAtLeast(1)
        val h = (bmp.height * ratio).toInt().coerceAtLeast(1)
        val scaled = Bitmap.createScaledBitmap(bmp, w, h, true)
        if (scaled !== bmp) bmp.recycle()
        return scaled
    }

    /** The largest power-of-two inSampleSize that keeps both dimensions ≥ maxDim (the
     * decode-bounds → sampled-decode step; scaleToMaxDim then bounds the long edge exactly). */
    private fun computeInSampleSize(width: Int, height: Int, maxDim: Int): Int {
        if (maxDim <= 0) return 1
        var sample = 1
        var w = width
        var h = height
        while (w / 2 >= maxDim && h / 2 >= maxDim) {
            w /= 2; h /= 2; sample *= 2
        }
        return sample
    }

    /** The FileProvider authority — `${applicationId}.fileprovider`, matching the manifest
     * `<provider android:authorities="${applicationId}.fileprovider">`. packageName IS the
     * applicationId, so this is correct in both the reference app and a generated one. */
    private fun fileProviderAuthority(): String = appContext.packageName + ".fileprovider"

    /** The dedicated app-CACHE subdir the captures live in (OS-reclaimable, never backed up),
     * created on demand — declared in res/xml/file_paths.xml as a `<cache-path>`. */
    private fun captureDir(): File = File(appContext.cacheDir, CAPTURE_DIR_NAME).apply { mkdirs() }

    /** A fresh, unique output file in the capture dir. */
    private fun newCaptureFile(): File =
        File(captureDir(), "capture_${System.currentTimeMillis()}_${nextCaptureSeq.getAndIncrement()}.jpg")

    /** THE LEAK BACKSTOP (design §2c): keep the most recent [CAPTURE_KEEP_LAST] captures and
     * delete the rest, so a crashed/careless app cannot leak captures forever. A shell-side
     * safety net, not a correctness guarantee the app leans on. `internal` so the prune test can
     * drive it directly. */
    internal fun pruneCaptureDir() {
        try {
            val files = captureDir().listFiles()?.filter { it.isFile } ?: return
            if (files.size <= CAPTURE_KEEP_LAST) return
            files.sortedByDescending { it.lastModified() }
                .drop(CAPTURE_KEEP_LAST)
                .forEach { runCatching { it.delete() } }
        } catch (t: Throwable) {
            onError("camera capture-dir prune failed", t)
        }
    }

    /** Test seam (instrumented CameraCaptureAndroidTest): runs the FULL capture-file production
     * — a fresh capture file, its FileProvider content URI, a write of [jpegBytes] THROUGH that
     * URI (exercising the provider authority for real — a mis-authoritied provider throws here),
     * then the downscale + EXIF-normalize + re-encode — and RETURNS the outcome for assertion.
     * The direct-core equivalent of the seam's captureScene, minus the .NET completion, so CI can
     * assert the bounded dims / the baked-and-reset EXIF against a synthetic input. */
    internal fun captureThroughProviderForTest(jpegBytes: ByteArray, options: CaptureOptions): CaptureOutcome {
        val file = newCaptureFile()
        val uri = FileProvider.getUriForFile(appContext, fileProviderAuthority(), file)
        writeThroughProvider(uri, jpegBytes)
        return processCapturedFile(file, options)
    }

    /** Test seam (instrumented CameraCaptureAndroidTest): wipes the capture subdir so the prune
     * test starts from a known-empty state (the captures are app-cache — regenerable). */
    internal fun clearCaptureDirForTest() {
        captureDir().listFiles()?.forEach { runCatching { it.delete() } }
    }

    /** Test seam (instrumented CameraCaptureAndroidTest): how many capture files remain. */
    internal fun captureFileCountForTest(): Int = captureDir().listFiles()?.count { it.isFile } ?: 0

    /** The captured-photo options carried in the flat JSON (maxDim = the long-edge cap, quality =
     * the JPEG re-encode quality). The Kotlin mirror of .NET's CaptureOptions. */
    internal data class CaptureOptions(val maxDim: Int, val quality: Int)

    /** The outcome of processing a captured file — a status and, only on Captured, the file's
     * final path/dims/size (the SecureOutcome/GeolocationResult twin). The Captured payload is
     * the {"path",…} flat JSON host_call_complete carries; every other status carries null. */
    internal data class CaptureOutcome(
        val status: Int, val path: String?, val width: Int, val height: Int, val bytes: Long,
    ) {
        val payload: Map<String, String>?
            get() = if (status == CameraStatus.CAPTURED && path != null) linkedMapOf(
                "path" to path,
                "width" to width.toString(),
                "height" to height.toString(),
                "bytes" to bytes.toString(),
            ) else null
    }

    /** The app-scoped pending capture record — the requestId + the output File + the options,
     * held whole in the static map so a result landing on a recreated Activity still knows which
     * .NET call to complete and how to process the file. Holds NO Activity ref. */
    private class CameraPending(val requestId: Long, val outputFile: File, val options: CaptureOptions)

    /**
     * The test seam's handle on a pending capture (instrumented only). [captureScene] writes
     * synthetic JPEG bytes THROUGH the FileProvider [outputUri] — exactly as the system camera
     * app writes to EXTRA_OUTPUT, so the provider authority is exercised for real — and delivers
     * RESULT_OK; [cancel] delivers RESULT_CANCELED. The real system camera-app shutter is
     * owner-phone territory; this seam proves the wire + the FileProvider + the downscale/EXIF
     * processing + the file→path→BnImage composition deterministically on CI.
     */
    class CameraCapture internal constructor(
        val outputUri: Uri,
        private val writeScene: (ByteArray) -> Unit,
        private val onResult: (Int) -> Unit,
    ) {
        fun captureScene(jpegBytes: ByteArray) { writeScene(jpegBytes); onResult(Activity.RESULT_OK) }
        fun cancel() = onResult(Activity.RESULT_CANCELED)
    }

    companion object {
        private const val TAG = "BlazorNative"
        private const val PREFS_NAME = "blazornative"

        // ── Secure storage (Phase 9.2) ───────────────────────────────────────
        private const val SECURE_PREFS_NAME = "blazornative_secure"
        private const val KEY_ALIAS_PREFIX = "bn_secret_"
        private const val ANDROID_KEYSTORE = "AndroidKeyStore"
        private const val AES_GCM = "AES/GCM/NoPadding"
        private const val GCM_TAG_BITS = 128

        /** 18.4 (#601): ONE secure-storage executor, hold map and prompt map for every bridge in
         * the process. A configuration change builds a new bridge while androidx keeps the old
         * bridge's prompt up, so per-bridge maps let a same-key request on the new bridge run
         * ahead of that prompt, #506's hazard across a recreation. [held] holds the held keys: a
         * key in the map is held, even when nothing is parked behind it. [pendingPrompts] holds
         * the prompts that are up: an entry is added with its key's hold and removed when the
         * prompt's first answer reaches afterAuth, and onHostActivityDestroyed denies what it
         * drops. Both are read and written ONLY on [secureStorageExecutor], so they need no lock.
         * Its thread name is unchanged. */
        private val secureStorageExecutor: ExecutorService = Executors.newSingleThreadExecutor { r ->
            Thread(r, "BlazorNative-SecureStorage").apply { isDaemon = true }
        }
        private val held: MutableMap<String, Hold> = HashMap()
        private val pendingPrompts: MutableMap<PromptId, PendingPrompt> = HashMap()

        // ── Camera (Phase 9.3) ───────────────────────────────────────────────
        /** The app-cache subdir the captures live in (mirrored in res/xml/file_paths.xml's
         * `<cache-path>`), the default long-edge cap + JPEG quality (the .NET CaptureOptions
         * defaults), and the prune budget (keep-last-N — the leak backstop). */
        private const val CAPTURE_DIR_NAME = "blazornative_captures"
        private const val DEFAULT_MAX_DIM = 2048
        private const val DEFAULT_QUALITY = 85
        private const val CAPTURE_KEEP_LAST = 3

        /** ClipData label for clipboard writes + the share Intent MIME type. */
        private const val CLIP_LABEL = "BlazorNative"
        private const val SHARE_MIME = "text/plain"

        /** HttpURLConnection timeouts. READ_TIMEOUT_MS bounds each read(),
         * not the whole response — see the slow-drip note on [fetchExecutor]. */
        private const val CONNECT_TIMEOUT_MS = 10_000
        private const val READ_TIMEOUT_MS = 10_000

        // ── Geolocation (Phase 9.0) ──────────────────────────────────────────

        /** Bounds the single-update fallback when there is no last-known fix — on
         * expiry the call completes LocationUnavailable (a status, NEVER a hang). */
        private const val FIX_TIMEOUT_MS = 15_000L

        /** The APP-SCOPED requestCode→requestId map — the design's app-side half of
         * the pending permission state, deliberately STATIC so it survives an
         * Activity recreation behind the system dialog (a per-instance map would die
         * with the Activity that opened the dialog; the recreated Activity builds a
         * fresh bridge). The .NET registry is the process-scoped other half. */
        private val pendingPermissionRequests = ConcurrentHashMap<Int, Long>()

        /** Monotonic requestCode source (masked to the low 16 bits per the framework
         * requestPermissions rule). Static, matching the static map above. */
        private val nextRequestCode = AtomicInteger(1)

        /** Phase 9.1: the notification arm of the app-scoped pending state — the
         * requestCode→pending-action map that says a permission result belongs to a
         * notification (and what to post on grant), parallel to
         * [pendingPermissionRequests]. STATIC for the same recreation-survival reason:
         * the POST_NOTIFICATIONS dialog can recreate the Activity mid-request, and the
         * recreated Activity's fresh bridge must still know what to post. */
        private val pendingNotificationRequests = ConcurrentHashMap<Int, NotificationRequest>()

        /** Phase 9.3: the camera arm of the app-scoped pending state — the
         * requestCode→pending-capture map (the in-flight requestId + the output File + the
         * options), consulted when the capture Intent's result lands in onActivityResult. STATIC
         * for the same recreation-survival reason: the system camera activity can recreate the
         * calling Activity, and the recreated Activity's fresh bridge must still route the result
         * to the in-flight .NET continuation and know how to process the written file. */
        private val pendingCameraRequests = ConcurrentHashMap<Int, CameraPending>()

        /** Monotonic suffix for capture file names (paired with a millisecond timestamp) so two
         * captures in the same millisecond cannot collide. Static, matching the static map. */
        private val nextCaptureSeq = AtomicInteger(1)

        // ── Notifications: the channel + the shared builder (Phase 9.1) ──────────

        /** The single notification channel (Android 8+ requires one), created once
         * and idempotently. One literal, mirrored in the design doc. */
        const val CHANNEL_ID = "blazornative_default"
        private const val CHANNEL_NAME = "Notifications"

        /** POST_NOTIFICATIONS as a bare string so it compiles below the API 33 that
         * added the constant (referenced only on 33+, where it exists). */
        private const val POST_NOTIFICATIONS_PERMISSION = "android.permission.POST_NOTIFICATIONS"

        /** Publish-alarm extras (schedule → [NotificationPublisher]). */
        private const val EXTRA_ID = "io.blazornative.shell.NP_ID"
        private const val EXTRA_TITLE = "io.blazornative.shell.NP_TITLE"
        private const val EXTRA_BODY = "io.blazornative.shell.NP_BODY"
        private const val EXTRA_ROUTE = "io.blazornative.shell.NP_ROUTE"

        /** Creates the channel if absent (idempotent). Android 8+ only — below 26 a
         * notification posts without a channel. */
        fun ensureNotificationChannel(context: Context) {
            if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O) {
                val nm = context.getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
                if (nm.getNotificationChannel(CHANNEL_ID) == null) {
                    nm.createNotificationChannel(
                        NotificationChannel(CHANNEL_ID, CHANNEL_NAME, NotificationManager.IMPORTANCE_DEFAULT))
                }
            }
        }

        /** Builds + posts the notification on [CHANNEL_ID] (the shared builder — the
         * immediate `show` AND the scheduled [NotificationPublisher] both land here).
         * A non-null [route] attaches the tap-through content PendingIntent. */
        fun postNotification(context: Context, id: Int, title: String, body: String, route: String?) {
            ensureNotificationChannel(context)
            val nm = context.getSystemService(Context.NOTIFICATION_SERVICE) as NotificationManager
            @Suppress("DEPRECATION")
            val builder = if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.O)
                Notification.Builder(context, CHANNEL_ID)
            else
                Notification.Builder(context)
            builder.setContentTitle(title)
                .setContentText(body)
                .setSmallIcon(android.R.drawable.ic_dialog_info) // a small icon is REQUIRED to post
                .setAutoCancel(true)
            if (route != null) {
                builder.setContentIntent(
                    PendingIntent.getActivity(
                        context, id, buildTapIntent(context, route),
                        PendingIntent.FLAG_UPDATE_CURRENT or PendingIntent.FLAG_IMMUTABLE))
            }
            nm.notify(id, builder.build())
        }

        /** The tap-through Intent the content PendingIntent wraps — the EXACT 5.1
         * launch deep link (`blazornative://<route>` VIEW-intent to [MainActivity]),
         * so a cold tap relaunches into onCreate's deep-link mount and a warm tap
         * (singleTop) lands in onNewIntent. Test seam: instrumented tap-through
         * launches THIS intent (drop the data ⇒ the tap lands on the default page). */
        fun buildTapIntent(context: Context, route: String): Intent =
            Intent(
                Intent.ACTION_VIEW,
                Uri.parse("${MainActivity.DEEP_LINK_SCHEME}://${route.removePrefix("/")}"),
                context, MainActivity::class.java,
            ).addFlags(Intent.FLAG_ACTIVITY_NEW_TASK or Intent.FLAG_ACTIVITY_SINGLE_TOP)

        /** The publish-alarm Intent targeting [NotificationPublisher], carrying the
         * notification payload as extras (keyed by id via the PendingIntent). */
        private fun publishIntent(context: Context, id: Int, title: String, body: String, route: String?): Intent =
            Intent(context, NotificationPublisher::class.java).apply {
                putExtra(EXTRA_ID, id)
                putExtra(EXTRA_TITLE, title)
                putExtra(EXTRA_BODY, body)
                if (route != null) putExtra(EXTRA_ROUTE, route)
            }

        /** PendingIntent flags for the publish alarm: IMMUTABLE (targetSdk 34
         * requires a mutability flag); FLAG_NO_CREATE on the cancel path returns null
         * when no alarm is pending. */
        private fun publishFlags(create: Boolean): Int =
            (if (create) PendingIntent.FLAG_UPDATE_CURRENT else PendingIntent.FLAG_NO_CREATE) or
                PendingIntent.FLAG_IMMUTABLE

        /** Test seam (instrumented BnGeolocationAndroidTest): when non-null, a
         * permission request CAPTURES (requestCode, permissions) here and SKIPS the
         * real system dialog — the real dialog UX is owner-phone territory (the
         * design's PROVEN/UNPROVEN split), so CI drives the deny/recreation result
         * through onRequestPermissionsResult itself. Null in production; reset in the
         * test's finally so it never leaks across tests. */
        @Volatile @JvmStatic var permissionRequestHook: ((Int, Array<String>) -> Unit)? = null

        /** Test seam (instrumented BnGeolocationAndroidTest): the return code of the
         * most recent blazornative_host_call_complete — 0 = delivered to a live .NET
         * continuation (proves the process-scoped registry survived recreation), 1 =
         * unknown/already-completed id. Int.MIN_VALUE before any completion. */
        @Volatile @JvmStatic var lastHostCallCompleteRcForTest: Int = Int.MIN_VALUE

        /** Test seam: how many permission requests are currently in flight in the
         * APP-SCOPED map — the recreation-survival test asserts an entry persists
         * across scenario.recreate() and is consumed by the recreated Activity. */
        @JvmStatic fun pendingPermissionRequestCountForTest(): Int = pendingPermissionRequests.size

        /** Test seam: is [requestCode] still awaiting a result? (survives recreation
         * until the recreated Activity's onRequestPermissionsResult consumes it). */
        @JvmStatic fun hasPendingPermissionRequestForTest(requestCode: Int): Boolean =
            pendingPermissionRequests.containsKey(requestCode)

        /** Test seam: drain the app-scoped maps + reset the last-rc probe between
         * tests so a leftover entry never routes a later test's result. Drains the
         * notification map too — both arms share the requestCode space. */
        @JvmStatic fun resetGeolocationForTest() {
            pendingPermissionRequests.clear()
            pendingNotificationRequests.clear()
            lastHostCallCompleteRcForTest = Int.MIN_VALUE
        }

        /** Test seam (instrumented ClipboardAndroidTest): when non-null, [share]
         * hands the built ACTION_SEND Intent here and does NOT startActivity, so
         * the test can assert the Intent (EXTRA_TEXT + type) without popping the
         * system share sheet. Null in production. Process-static because the test
         * cannot reach MainActivity's private bridge instance; reset it in the
         * test's finally so it never leaks across tests. */
        @Volatile @JvmStatic var shareLaunchHook: ((Intent) -> Unit)? = null

        /** Test seam (instrumented BnSecureAndroidTest): when non-null, [runBiometricGate]
         * hands the pending auth to this hook INSTEAD OF popping the real system
         * BiometricPrompt sheet — the geolocation/notifications split (the real prompt +
         * a real fingerprint are owner-phone territory; the emulator's is synthetic). The
         * test drives BiometricGate.succeed()/deny(status) and CI proves the wire, the
         * CryptoObject binding (hasCryptoObject) and denial-as-data no-hang. Null in
         * production; reset in the test's finally so it never leaks across tests. */
        @Volatile @JvmStatic var biometricGateHook: ((BiometricGate) -> Unit)? = null

        /** 17.2 test seams (instrumented AndroidHostCallContractTest), null in production and
         * reset by [resetHostCallContractForTest]. [completeHookForTest] takes every host-call
         * completion with the thread it ran on, instead of sending it to .NET. One test
         * differs: FaultNoticeLogAndroidTest's hook forwards a real .NET-issued id to
         * blazornative_host_call_complete itself, with a malformed payload, to fault the demo.
         * [gateReachedForTest] counts down, and [workGateForTest] holds, the start of each
         * biometrics or secure-storage job; [jobFaultForTest] makes that job throw. */
        @VisibleForTesting @Volatile @JvmStatic internal var completeHookForTest:
            ((requestId: Long, status: Int, payload: Map<String, String>?, threadName: String) -> Unit)? = null
        @VisibleForTesting @Volatile @JvmStatic internal var workGateForTest: java.util.concurrent.CountDownLatch? = null
        @VisibleForTesting @Volatile @JvmStatic internal var gateReachedForTest: java.util.concurrent.CountDownLatch? = null
        @VisibleForTesting @Volatile @JvmStatic internal var jobFaultForTest: (() -> Unit)? = null

        /** 17.7 (#537) test seam: when true, an auth-bound set provisions its key with the
         * device-credential fallback, as [writeAuthBoundSecretForTest] does, so the set reaches
         * its prompt on a CI emulator that has a PIN but no enrolled fingerprint. False in
         * production; reset by [resetHostCallContractForTest]. */
        @VisibleForTesting @Volatile @JvmStatic internal var setAuthAllowsDeviceCredentialForTest: Boolean = false

        /** 18.3 (#506) test seam: invoked at the top of [runBiometricGate], so a pin can make an
         * auth request throw after it took its key's hold and before its gate is armed. Null in
         * production; reset by [resetHostCallContractForTest]. */
        @VisibleForTesting @Volatile @JvmStatic internal var gateThrowForTest: (() -> Unit)? = null

        /** 18.3 (#506) test seam: invoked on main inside [runBiometricGate]'s try, before the real
         * prompt is built, so a pin can make showing a prompt throw on a resumed Activity and prove
         * the catch denies it. Null in production; reset by [resetHostCallContractForTest]. */
        @VisibleForTesting @Volatile @JvmStatic internal var promptThrowForTest: (() -> Unit)? = null

        @VisibleForTesting @JvmStatic internal fun resetHostCallContractForTest() {
            completeHookForTest = null
            gateThrowForTest = null
            promptThrowForTest = null
            workGateForTest = null
            gateReachedForTest = null
            jobFaultForTest = null
            setAuthAllowsDeviceCredentialForTest = false
            biometricGateHook = null
            // 18.4 (#601): the hold is process-wide, so a key one test leaves held would park the
            // next test's requests on it. Fail by name after the test's drain; never clear the
            // maps, which would hide the leak.
            val left = AtomicBoolean(true)
            val done = java.util.concurrent.CountDownLatch(1)
            secureStorageExecutor.execute {
                left.set(held.isNotEmpty() || pendingPrompts.isNotEmpty())
                done.countDown()
            }
            check(done.await(5_000, java.util.concurrent.TimeUnit.MILLISECONDS)) {
                "secure-storage executor did not answer"
            }
            check(!left.get()) { "secure storage: a test left a held key" }
        }

        /** Test seam (instrumented BnCameraAndroidTest / CameraCaptureAndroidTest): when non-null,
         * a `capture` hands the pending capture to this hook INSTEAD OF launching the real
         * ACTION_IMAGE_CAPTURE Intent — the geolocation/notifications/biometrics real-UI split
         * (the system camera app's shutter is not CI-drivable; the emulator's is a synthetic
         * scene, the real camera-app UI is owner-phone territory). The test drives
         * CameraCapture.captureScene(bytes)/cancel() and CI proves the wire, the FileProvider
         * output URI, the downscale/EXIF processing and the file→path→BnImage composition
         * deterministically. Null in production; reset in the test's finally so it never leaks
         * across tests. */
        @Volatile @JvmStatic var cameraCaptureHook: ((CameraCapture) -> Unit)? = null

        /** Test seam: drain the app-scoped camera pending map + clear the capture hook between
         * tests so a leftover entry never routes a later test's result. */
        @JvmStatic fun resetCameraForTest() {
            pendingCameraRequests.clear()
            cameraCaptureHook = null
        }
    }
}
