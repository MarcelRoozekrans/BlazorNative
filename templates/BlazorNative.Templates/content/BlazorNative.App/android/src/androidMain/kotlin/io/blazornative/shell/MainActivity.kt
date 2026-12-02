package io.blazornative.shell

import android.content.Intent
import android.content.pm.ApplicationInfo
import android.content.pm.PackageManager
import android.os.Build
import android.os.Bundle
import android.widget.FrameLayout
import androidx.activity.OnBackPressedCallback
import androidx.annotation.VisibleForTesting
import androidx.core.view.ViewCompat
import androidx.core.view.WindowInsetsCompat
import androidx.fragment.app.FragmentActivity
import androidx.lifecycle.ViewModel
import androidx.lifecycle.ViewModelProvider
// LOAD-BEARING, and it is the one import the reference shell does NOT have.
//
// AGP generates `R` into the `namespace` package (build.gradle.kts — YOURS),
// while Kotlin resolves a bare `R` against THIS FILE's package. The reference
// shell gets away with a bare `R` only because its namespace happens to equal
// its source package (io.blazornative.shell). Here they are deliberately
// different: the shell's Kotlin stays io.blazornative.shell so it is
// byte-identical library code, and `namespace` is your app's. So the import is
// what makes R.layout.main / R.id.* below resolve at all. It is rewritten to
// your namespace at generation time.
//
// Delete it and the generated app does not compile: "Unresolved reference 'R'".
import com.example.starterapp.R
import io.blazornative.jni.BlazorNativeRuntime
import io.blazornative.jni.BnDiagnostics
import io.blazornative.jni.BnHostEvent
import io.blazornative.jni.BnLogLevel
import io.blazornative.jni.BnPlatformKind
import io.blazornative.jni.BnPrivacy
import java.util.concurrent.atomic.AtomicReference
import kotlin.concurrent.thread

/**
 * Phase 3.0d Android shell entry point — boots the NativeAOT pipeline.
 *
 * On launch: spawns a background thread that runs [BlazorNativeRuntime.start]
 * (init → register frame callback → register shell bridge → mount
 * the app's default component, or the [EXTRA_COMPONENT] Intent-extra
 * override; 4 [BOOT] lines since Phase 3.1) against the
 * NativeAOT libBlazorNative.Runtime.so from the APK's jniLibs. Frames
 * arrive through the C-ABI struct path (NativeFrameAdapter) and render via
 * [WidgetMapper] into widget_root, which is the WHOLE Activity — the app owns the
 * screen, exactly as it does on iOS (#204). [BOOT] status lines go to logcat
 * through [BnShellLog] at [BnLogLevel.INFO] or higher (#200 — they are narration,
 * and the default threshold is Warn).
 *
 * There is NO on-screen console. There used to be: a green-on-black TextView in a
 * ScrollView holding 40% of the screen by layout weight, which cost the app 93dp
 * of its content in landscape and occluded the rest (see res/layout/main.xml for
 * the measured numbers). Narration lives in logcat now — `adb logcat -s
 * BlazorNative`, which is where scripts/devloop.ps1 already read it from.
 *
 * The wasmtime/.wasm boot path was retired from this Activity in Phase 3.0d,
 * and Phase 3.0e deleted the WASM era from the tree entirely — the NativeAOT
 * runtime is the only boot path.
 *
 * Phase 9.2 (M9 DoD #4): a FragmentActivity (not a plain Activity) — androidx
 * BiometricPrompt requires a FragmentActivity host to attach its internal
 * fragment, and AndroidShellBridge's op=Biometrics / op=SecureStorage prompt
 * against this activity. FragmentActivity extends ComponentActivity, which is what
 * gives this activity the AndroidX onBackPressedDispatcher that back rides since
 * Phase 16.2 (see [backCallback]).
 *
 * Threading/lifetime notes:
 *  - [runtime] is an Activity FIELD deliberately: it strongly holds the JNA
 *    frame callback; if it were a local, GC could collect the callback's
 *    trampoline while native code still points at it.
 *  - All throwables are caught → BnShellLog.error, which ships in Release by
 *    design (only narration is gated). A boot crash is visible in logcat.
 *    Frame-level errors (adapter/consumer throws inside the JNA callback) route
 *    through onError → BnShellLog.error — JNA would otherwise swallow them to
 *    stderr. In a build that is not debuggable, a REDACTED line's message is
 *    written as `<private>` and its throwable is dropped, as iOS writes them
 *    (#426); a SAFE literal keeps its text, and its throwable is dropped too.
 */
class MainActivity : FragmentActivity() {

    companion object {
        /**
         * Phase 3.3 Task 9: Intent-extra override for the mounted component
         * (a mount-registry name, HostSession.cs). Absent → the app's default
         * launcher component (the last-resort mount name in [onCreate]'s chain,
         * which the deep-link route table's "/" row overrides); tests that pin
         * another component's shape pass it explicitly ("HelloComponent",
         * "CompositionProbe") via ActivityScenario.launch(Intent). An unknown
         * name fails the boot loudly (mount rc 1 → FAIL in the console pane),
         * same as any other boot error.
         */
        const val EXTRA_COMPONENT = "io.blazornative.shell.EXTRA_COMPONENT"

        /** 17.3 (#425): the saved-state key for the route a recreated Activity restores. */
        private const val STATE_ROUTE = "io.blazornative.shell.STATE_ROUTE"

        /** Phase 5.1 deep-link custom scheme (design §4): blazornative://<route>.
         * A custom scheme (no domain verification) is the simplest honest proof
         * of the launch-time deep-link mechanism; https App Links are later work. */
        const val DEEP_LINK_SCHEME = "blazornative"

        /**
         * Phase 11.4 Gate B (#155): Intent-extra override for the framework log
         * level — a BnLogLevel NAME ("Error"/"Warn"/"Info"/"Debug"/"Verbose"),
         * case-insensitive. Highest precedence, mirroring [EXTRA_COMPONENT]'s
         * test-override role: an instrumented test or `adb shell am start -e … Debug`
         * can raise verbosity for ONE launch without touching the app.
         */
        const val EXTRA_LOG_LEVEL = "io.blazornative.shell.EXTRA_LOG_LEVEL"

        /**
         * Phase 11.4 Gate B (#155): THE APP AUTHOR'S KNOB — a manifest
         * `<meta-data android:name="io.blazornative.logLevel" android:value="Debug"/>`
         * on the `<application>` (or on this `<activity>`).
         *
         * WHY MANIFEST META-DATA RATHER THAN THE MSBUILD PROPERTY §3.3(3) SKETCHES.
         * The design's third input is "an MSBuild property flowing into the shell's
         * own default". On Android there is no such flow: the shell is a GRADLE
         * project built from COPIED SOURCE, and the .NET build only ever produces the
         * `.so` it links — no MSBuild property reaches this file. The honest Android
         * equivalents were a gradle `buildConfigField` (which needs
         * `buildFeatures { buildConfig = true }` in both this build.gradle.kts and
         * the template's mirror, to configure something a manifest attribute already
         * expresses) or this. Manifest meta-data wins: it is per-APK, per-flavour,
         * needs no build-system change in either copy, and an app author editing
         * their own AndroidManifest is the platform-idiomatic way to set an app-wide
         * default. The MSBuild-property variant is therefore SCOPED OUT for Android,
         * deliberately; iOS's Info.plist twin is Gate C's to decide.
         *
         * An absent or unparseable value resolves to UNSET → the runtime's quiet
         * Release default (Warn), never to silence.
         */
        const val LOG_LEVEL_META_DATA = "io.blazornative.logLevel"

        /** Parses a VIEW-intent deep link `blazornative://<route>` into a nav route
         * ("blazornative://settings" → "/settings"). Null for a normal (LAUNCHER)
         * launch or a foreign scheme.
         *
         * A COMPANION member, not an instance one: it reads nothing but its
         * argument, and BnDeepLinkVectorTest must exercise the REAL parser rather
         * than a copy.
         * Both in-class call sites ([onCreate]'s launch parse and [onNewIntent]'s
         * warm re-route) still call it unqualified, so nothing else moved. */
        private fun parseDeepLinkRoute(intent: Intent): String? {
            if (intent.action != Intent.ACTION_VIEW) return null
            val data = intent.data ?: return null
            // Schemes are case-insensitive (RFC 3986 3.1), and iOS's twin,
            // BnDeepLink.route(from:), lowercases before comparing. Until #296 this
            // compared exactly, so BLAZORNATIVE://settings routed on iOS and returned
            // null here. The filter may never deliver that spelling, but an explicit
            // intent bypasses the filter: BnDeepLinkReachabilityTest measures both.
            if (data.scheme?.lowercase() != DEEP_LINK_SCHEME) return null

            // HOST + PATH, matching iOS (BnDeepLink.route(from:)). The host is the first
            // path segment because `blazornative://settings` parses with host "settings"
            // and an empty path — the shape a person actually types. Until Phase 13.4 this
            // returned "/$host" and DROPPED the path, so every nested route silently
            // resolved to its first segment and missed .NET's exact-string table.
            //
            // `data.host` is null (not "") for `blazornative:///settings` — an empty
            // authority with an explicit path, where iOS's `url.host` is "". Coercing
            // both to "" is what makes the two shells agree on that shape.
            val host = data.host ?: ""
            val path = data.path ?: ""
            if (host.isEmpty() && path.isEmpty()) return "/"

            val joined = if (host.isEmpty()) path else "/$host$path"
            // Trim a trailing slash so `blazornative://about/` and `blazornative://about`
            // are one route — .NET's table is an exact-string lookup, so two spellings
            // would be a silent miss.
            return if (joined.length > 1 && joined.endsWith("/")) joined.dropLast(1) else joined
        }

        /** Test seam for BnDeepLinkVectorTest — [parseDeepLinkRoute] is private and
         * the shared vector table (src/deeplink-vectors.json) must be asserted
         * against the shipping parser, not a re-implementation of it. */
        @JvmStatic
        internal fun parseDeepLinkRouteForTest(intent: Intent): String? = parseDeepLinkRoute(intent)

        /**
         * 18.4 (#511) test seam, `null` in production: invoked first on the boot thread, with
         * the runtime that thread boots. RecreationDuringBootAndroidTest holds the first
         * Activity's boot here, chosen by runtime identity, and releases it in its `@After`.
         */
        @VisibleForTesting @Volatile internal var bootEntryHookForTest: ((BlazorNativeRuntime) -> Unit)? = null

        /** 18.4 (#511): one Activity's boot, its thread and the runtime that thread starts. */
        private class Boot(val thread: Thread, val runtime: BlazorNativeRuntime)

        /**
         * 18.4 (#511): the newest Activity's boot, process-wide, because the native session the
         * boots share is. [onCreate] swaps its own boot in on main before it starts the thread,
         * and Activities are created on main in creation order, so the boot it gets back is the
         * immediately older Activity's. Its boot thread joins that one and retires its runtime
         * before its own start(): RecreationDuringBootAndroidTest pins both.
         */
        private val lastBoot = AtomicReference<Boot?>(null)
    }

    private val tag = "BlazorNative"

    /** Strong ref for the .so's lifetime — see class KDoc. */
    private lateinit var runtime: BlazorNativeRuntime

    /**
     * Phase 5.1 boot guard: true only after [BlazorNativeRuntime.start] has
     * completed on the boot thread. Lifecycle callbacks (onResume/onPause/
     * onDestroy) and back are host→.NET entry — they MUST NOT fire
     * before the mount, both because there is nothing to notify and (the real
     * hazard) because entering the dispatch lane while the boot thread is still
     * inside start() would put two threads in the .NET session at once (the
     * concurrent-entry hazard the runtime KDoc warns about). @Volatile: written
     * on the boot thread, read on the main thread.
     */
    @Volatile private var booted = false

    /** Test-only: whether host events reach .NET yet. The first frame is on screen BEFORE
     * this turns true, because the boot thread delivers it from inside start(), so a test
     * that dispatches a host event as soon as the page appears can have it dropped by the
     * boot guard. The instrumented tests wait for it through `awaitBooted`. */
    internal val bootedForTest: Boolean get() = booted

    /** 17.7 test seam: this Activity's runtime. RecreationAndroidTest keeps the one it reads
     * before a rotation and checks that onDestroy retired it. */
    @VisibleForTesting internal val runtimeForTest: BlazorNativeRuntime get() = runtime

    /** 18.4 (#601) test seam: this Activity's shell bridge. SecureHoldAcrossRecreationAndroidTest
     * begins a request on it before a rotation, so the request's prompt belongs to the bridge whose
     * Activity the rotation destroys. */
    @VisibleForTesting internal val shellBridgeForTest: AndroidShellBridge? get() = shellBridge

    /** Phase 14.2 (#338): the last safe-area report SENT (dp, post-conversion),
     * so [reportSafeAreaIfChanged] can dedup on the VALUE rather than on some
     * other signal — insets change independently of view size (a rotation, a
     * keyboard, a call banner can all move them without a layout-size change),
     * so the dedup has to compare the insets themselves, the same shape iOS's
     * `lastReportedInsets` (HostViewController.swift) uses. Null before the
     * first report. */
    private var lastReportedInsets: androidx.core.graphics.Insets? = null

    /**
     * Phase 16.2 (#346): THE back entry point, on every API level. An AndroidX callback on
     * [getOnBackPressedDispatcher], which on API 33+ drives the platform's predictive back
     * (the manifest sets `enableOnBackInvokedCallback`), and below it the classic back.
     *
     * It is ENABLED only while the shell must intercept back: a modal is open, or .NET has
     * said it can go back. [WidgetMapper.onBackEnabledChanged] sets that, on main, in the same
     * batch as the frame that shows the page (spec decision 2), so the screen the user sees
     * decides what back does. Disabled, back takes the platform default (finish, or on API 31+
     * a launcher task root moves to the background), without
     * asking .NET, which is what closes #346: the main thread never waits on .NET for a back.
     * Starts disabled, the root's answer, until the first batch says otherwise.
     */
    private val backCallback = object : OnBackPressedCallback(false) {
        override fun handleOnBackPressed() = handleBack()
    }

    /** Phase 9.0: the shell bridge, held as a field so [onRequestPermissionsResult]
     * can forward the OS permission callback into it. Assigned in onCreate; a
     * recreated Activity builds a FRESH bridge (the app-scoped requestCode→requestId
     * map is static on AndroidShellBridge, so the in-flight request still routes —
     * the recreation-survival design). */
    private var shellBridge: AndroidShellBridge? = null

    /** 19.5 (#621): carries this Activity's shell bridge across a configuration change to the
     * recreated Activity, whose bridge takes it over through [AndroidShellBridge.takeOver], so that
     * bridge's final destroy denies the prompts the rotation moved into its fragment. A ViewModel
     * because MainActivity is a FragmentActivity on androidx.activity 1.13.0, where
     * onRetainNonConfigurationInstance is final and the custom variants are deprecated. The
     * ViewModel outlives a configuration change and is cleared by a final destroy. Pinned on a
     * real recreate() by SecureHoldAcrossRecreationAndroidTest. */
    class BridgeHandover : ViewModel() {
        var previous: AndroidShellBridge? = null
    }

    /** 19.5 (#621): this Activity's [BridgeHandover], obtained in onCreate, so [onDestroy] can fill
     * it. Null until then: a throw in onCreate before the assignment still destroys. */
    private var bridgeHandover: BridgeHandover? = null

    /** Phase 6.1: held as a field so [onDestroy] can tear its trees down. The
     * runtime's frame callback captures it and OUTLIVES this Activity (the native
     * session is process-global), so an un-destroyed mapper keeps a dead Activity's
     * whole view hierarchy — and its native Yoga peers — alive across recreation.
     *
     * `internal` rather than private so YogaNodeLifecycleAndroidTest can read its
     * node counts: the subtree-purge regression is only observable in the mapper's
     * BOOKKEEPING (a leaked node still lays out nothing and shows nothing), and the
     * only honest way to see it is against the real renderer's patch stream. */
    internal lateinit var mapper: WidgetMapper

    override fun onCreate(savedInstanceState: Bundle?) {
        super.onCreate(savedInstanceState)

        // ── Phase 11.4 Gate B (#155/#164): THE STDERR → LOGCAT PUMP ──────────
        //
        // INSTALLED FIRST IN onCreate, after only the #426 statements just above
        // the call, AND THE ORDER IS THE POINT — not tidiness. Everything the
        // .NET runtime, the BCL and NativeAOT itself diagnose goes
        // to process fd 2, which Android sends to /dev/null. BnStderrLogcatPump
        // dup2()s a pipe over fd 2 and forwards each line to logcat through
        // BnShellLog.
        //
        // It MUST be installed before `blazornative_init` runs — i.e. before the
        // dlopen that NativeBindings.INSTANCE triggers inside runtime.start() on
        // the boot thread below. init's failure path is the one place the
        // framework deliberately emits a full ex.ToString(), because for the real
        // NativeAOT trim failures (TypeLoadException, MissingMethodException) the
        // Message alone hides the offending type. Catching THAT line is one of the
        // two reasons the design chose this transport over routing logs through
        // the bridge; install it late and the highest-value diagnostic the
        // framework ever writes is still lost.
        //
        // Ahead of SoLoader too, so a native-loader failure is visible as well.
        // Idempotent: Activity recreation re-enters onCreate and the second call
        // is a no-op — fd 2 is already ours and one reader thread is enough.
        //
        // #426: the reveal switch and the diagnostics sink are set before the
        // pump, so its first forwarded line already follows the reveal rule. A
        // debuggable build shows every line's text; any other build writes
        // `<private>`, as iOS does. LogPrivacyDriftTests holds the order and the
        // condition.
        BnShellLog.reveal = (applicationInfo.flags and ApplicationInfo.FLAG_DEBUGGABLE) != 0
        // The sink is process-wide, so it captures a String, not this Activity.
        val shellTag = tag
        BnDiagnostics.sink = { level, msg, t -> BnShellLog.diagnostic(shellTag, level, msg, t) }
        BnStderrLogcatPump.install()

        // ── #200: THE SHELL'S OWN NARRATION JOINS THE SAME GATE ──────────────
        //
        // ONE resolution, TWO uses, from ONE local — and that is the whole
        // guarantee that this is not a second level concept. `resolveLogLevel()`
        // reads the documented knobs (EXTRA_LOG_LEVEL / the manifest meta-data)
        // exactly once; the ordinal is installed in BnShellLog here and handed to
        // the runtime at BlazorNativeInitOptions.logLevel (offset 28) on the boot
        // thread below. Raising the level raises both, always, because they are
        // the same number.
        //
        // RESOLVED HERE, NOT ON THE BOOT THREAD (where it used to be read): the
        // FIRST gated line in this Activity is the deep-link startup route, and
        // that is emitted further down onCreate, long before the boot thread
        // reaches init. A threshold installed later would let exactly the lines
        // #200 observed through at Warn.
        val logLevel = resolveLogLevel()
        BnShellLog.setLevelFromOrdinal(logLevel)
        // Phase 19.2: `boot.start`, after the level is installed so the gate reads it.
        // The mark's time is the process start the OS recorded, not the time of this call.
        BnPerfMark.bootStart()

        // Phase 6.1: Yoga's JNI core loads through SoLoader, which must be
        // initialised once per process BEFORE the first YogaNode — and every
        // node the WidgetMapper creates below allocates one. Done at shell start
        // (the 6.0 conclusion's Android note; the spike did it from the test).
        // Idempotent, so YogaLayout's own guard can also call it in the
        // Activity-less synthetic-frame tests.
        YogaLayout.ensureSoLoader(this)

        setContentView(R.layout.main)

        val widgetRoot = findViewById<FrameLayout>(R.id.widget_root)

        // Phase 14.2 (#338): the safe-area report, the twin of iOS's
        // viewDidLayoutSubviews hook. systemBars() alone is NOT enough — a display
        // cutout is reported separately, and the cutout is precisely what made the
        // iPhone's Take Photo button untappable.
        ViewCompat.setOnApplyWindowInsetsListener(widgetRoot) { _, windowInsets ->
            val bars = windowInsets.getInsets(
                WindowInsetsCompat.Type.systemBars() or WindowInsetsCompat.Type.displayCutout())
            reportSafeAreaIfChanged(bars)
            windowInsets
        }

        // Phase 3.2: UI listeners forward into the dispatch lane. The lambda
        // captures the lateinit `runtime` field (constructed just below) —
        // safe: onUiEvent only fires from listeners that AttachEvent installs,
        // i.e. after runtime.start() has mounted, long after assignment.
        // dispatchEvent is a non-blocking submit — UI-thread safe.
        mapper = WidgetMapper(this, widgetRoot,
            onUiEvent = { h, n, p ->
                // Phase 19.2: `dispatch.post`, on the UI thread, before the hop to the
                // dispatch lane. Every event kind is marked; the report filters by id.
                BnPerfMark.mark("dispatch.post", h.toLong())
                runtime.dispatchEvent(h, n, p)
            },
            // Phase 7.2: the scroll wire needs the COMPLETION signal — the
            // conflation submits at most one scroll dispatch per
            // lane-availability, and only this overload can say when the lane
            // freed. Same lane, same FIFO: scroll can never overtake a queued
            // tap (the wire contract's ordering row).
            onScrollEvent = { h, payload, done ->
                runtime.dispatchEvent(h, "scroll", payload, done)
            })

        // Phase 16.2 (#346): back follows the pushed back state, applied on main with the
        // frame that shows the page. Wired before the runtime exists, so the mount's first
        // batch already reaches the callback.
        mapper.onBackEnabledChanged = { enabled -> backCallback.isEnabled = enabled }
        onBackPressedDispatcher.addCallback(this, backCallback)

        val onError: (String, Throwable) -> Unit = { msg, t -> BnShellLog.error(tag, msg, t) }
        runtime = BlazorNativeRuntime(
            onFrame = { frame -> mapper.apply(frame) },
            onError = onError,
            // Phase 19.2: `frame.recv`, from the render thread, at the callback's entry.
            perfMark = { BnPerfMark.mark("frame.recv") },
            // Phase 16.2 (#346): on whatever thread .NET sent it from — only BUFFERED here,
            // for the mapper's next batch to apply on main (spec decision 2).
            onBackState = { canGoBack -> mapper.offerBackState(canGoBack) },
            // Phase 16.2 (#346): a back reached .NET with nothing to go back to. Hand the press
            // to the platform's default, so it is never swallowed: on API 31+ a launcher task
            // root moves to the background rather than finishing, exactly as a back at the
            // root does when the callback is disabled. Posted: this arrives off the main thread.
            onBackUnhandled = { runOnUiThread { handBackUnhandledToPlatform() } },
        )

        // Phase 5.1 (M5 DoD #5): a VIEW-intent deep link (blazornative://<route>)
        // both seeds the startup route (so .NET's CurrentRoute agrees) AND
        // resolves the mount component by name (the generated route map) — the
        // mount is still by NAME, per the design, but resolved shell-side so it
        // is robust to Activity recreation + the shared instrumented session
        // (see loadDeepLinkRoutes). PRECEDENCE: an explicit EXTRA_COMPONENT
        // (test override) wins the mount over a deep link, and since 17.3 it
        // seeds its own route too; a recreated Activity's saved route wins both.
        val deepLinkRoute = parseDeepLinkRoute(intent)
        // #200: Info — narration, suppressed at the Release default (Warn) and
        // back at `Info` or higher. NOT deleted: the Phase 11.2 device runbook
        // names this exact line in its deep-link PASS criteria.
        if (deepLinkRoute != null) BnShellLog.info(tag, "[deep-link] startup route → $deepLinkRoute")

        // Phase 3.1: the shell half of IMobileBridge. Passing the Activity is
        // safe — AndroidShellBridge captures applicationContext ONLY (the
        // process-lifetime retention contract on ShellBridgeHandlers).
        // 17.3 (#425): .NET compares the shell's route with the session's on every mount after
        // the first. The same route means a recreation: the page and its back stack stay. A
        // different one means a fresh launch: .NET resets the back stack. So the launch seeds the
        // route of the page it mounts: an EXTRA_COMPONENT its own route, else the deep link's. An
        // unrouted page has none, and seeds the deep link or "/". A recreated Activity restores
        // the route it saved in onSaveInstanceState, which outranks its launch Intent; when the
        // user navigated away from the launch's route, the restored route also picks the page.
        val routes = loadDeepLinkRoutes()
        val restoredRoute = savedInstanceState?.getString(STATE_ROUTE)
        val extraComponent = intent.getStringExtra(EXTRA_COMPONENT)
        val extraRoute = extraComponent?.let { name -> routes.entries.firstOrNull { it.value == name }?.key }
        val launchRoute = extraRoute ?: deepLinkRoute ?: "/"
        val bridge = AndroidShellBridge(
            this,
            initialRoute = restoredRoute ?: launchRoute,
            onError = onError,
        )
        shellBridge = bridge
        // 19.5 (#621): a recreation after a configuration change finds the previous Activity's
        // bridge in the handover; this bridge takes it over, so its final destroy denies the
        // prompts androidx moved into this Activity. On main, before the boot thread hands the
        // bridge to the runtime, so before the bridge can begin any request; the link is @Volatile
        // for the secure-storage executor that reads it. Cleared once taken, so it never reaches a
        // later Activity twice.
        val handover = ViewModelProvider(this)[BridgeHandover::class.java]
        handover.previous?.let { bridge.takeOver(it) }
        handover.previous = null
        bridgeHandover = handover

        val launchComponent = extraComponent
            ?: deepLinkRoute?.let { routes[it] }
            ?: routes["/"]
            ?: "BnStarterPage"
        val componentName = restoredRoute?.takeIf { it != launchRoute }?.let { routes[it] } ?: launchComponent

        // 18.4 (#511): the older Activity's boot, read by the thread below. Assigned on main before
        // the thread starts, and Thread.start orders that write before everything the thread does.
        var previous: Boot? = null
        val bootThread = thread(start = false, name = "BlazorNative-Runtime-Boot") {
            // 18.4 test seam, null in production; see bootEntryHookForTest.
            val entryHook = bootEntryHookForTest
            if (entryHook != null) entryHook(runtime)
            // 18.4 (#511): wait for the older Activity's boot to leave start(), then retire its
            // runtime, so its frame callback, bridge registration and mount all land before this
            // boot's, and its runtime drops any frame that still reaches it. The join waits for
            // the older thread to end, not for it to succeed or set `booted`, so a failed older
            // boot is joined and retired too. Unbounded on purpose
            // (design 18.4 D2): a boot that hangs inside start() means a broken native session,
            // and starting a second one beside it is concurrent entry. The warn names the hang.
            val older = previous
            if (older != null) {
                older.thread.join(10_000)
                if (older.thread.isAlive) {
                    BnShellLog.warn(tag,
                        "The previous Activity's boot is still running after 10 s; this boot waits for it",
                        privacy = BnPrivacy.SAFE)
                    older.thread.join()
                }
                older.runtime.retire()
            }
            try {
                val lines = runtime.start(
                    componentName = componentName,
                    platformOs = "android",
                    apiLevel = Build.VERSION.SDK_INT,
                    platformKind = BnPlatformKind.ANDROID, // Phase 10.0 (#121): report Android, not a shared default
                    logLevel = logLevel,                   // Phase 11.4 (#155): offset 28, resolved in onCreate (#200) — the SAME ordinal BnShellLog holds
                    bridge = bridge,
                )
                booted = true // host→.NET entry (lifecycle/back) is safe only now
                // Phase 14.2 fix round 1 (#338): the FIRST onApplyWindowInsets callback
                // almost certainly fired before boot completed (this thread is
                // asynchronous — see reportSafeAreaIfChanged's "THE BOOT-RACE FIX" KDoc)
                // and returned WITHOUT recording. Insets only re-fire on CHANGE, so a
                // static-orientation launch has nothing left to deliver on its own —
                // force one. requestApplyInsets is a View call; hop to the main thread.
                runOnUiThread { ViewCompat.requestApplyInsets(widgetRoot) }
                // Emit each line as one gated Info call so logcat shows them as
                // atomic lines (filter via `adb logcat -s BlazorNative`).
                //
                // #200: these four are the lines observed leaking at the default
                // Warn on a released device build. They are NARRATION — Info — so
                // they are silent in Release and reappear at Info or higher.
                //
                // #204: logcat is now the ONLY destination. This used to also write
                // the joined lines into an on-screen TextView, and that panel is
                // gone — it held 40% of the screen to show ~84dp of text and
                // occluded the app's own content in landscape. Nothing is lost: the
                // gate above governs the same lines, and `adb logcat -s BlazorNative`
                // is what devloop already watched.
                lines.forEach { BnShellLog.info(tag, it) }
            } catch (t: Throwable) {
                // BnShellLog.error, NOT the gate: errors ship in Release by design. This was
                // also mirrored into the on-screen panel ("FAIL: …") before #204
                // removed it; logcat carries the whole throwable, which the panel
                // never did.
                BnShellLog.error(tag, "Boot failed", t, BnPrivacy.SAFE)
            }
        }
        previous = lastBoot.getAndSet(Boot(bootThread, runtime))
        bootThread.start()
    }

    // ── Lifecycle → host events (Phase 5.1, M5 DoD #5) ───────────────────────
    //
    // Each override marshals a host event onto the dispatch lane
    // (fire-and-forget), guarded by [booted] so nothing enters .NET before the
    // mount. The first onResume runs before boot completes (guard skips it —
    // the initial mount IS the first resume); later resume/pause pairs fire.

    override fun onResume() {
        super.onResume()
        if (booted) runtime.dispatchHostEvent(BnHostEvent.OnResume)
    }

    override fun onPause() {
        super.onPause()
        if (booted) runtime.dispatchHostEvent(BnHostEvent.OnPause)
    }

    override fun onSaveInstanceState(outState: Bundle) {
        super.onSaveInstanceState(outState)
        // 17.3 (#425): the route a recreation restores; see the bridge construction in onCreate.
        shellBridge?.currentRoute()?.let { outState.putString(STATE_ROUTE, it) }
    }

    override fun onDestroy() {
        // THE onDestroy TRAP (BlazorNativeRuntime.start KDoc): fire the lifecycle
        // event but DO NOT call runtime.shutdown(). Activity recreation re-runs
        // start() against the PROCESS-GLOBAL native session; shutting it down
        // here would clear the frame callback + tear down the session the
        // recreated Activity expects. shutdown() is reserved for genuine
        // process-exit paths, which Android does not give an Activity.
        if (booted) runtime.dispatchHostEvent(BnHostEvent.OnDestroy)
        // 17.3 (#425): retire this runtime, so a frame that still reaches it, before the
        // recreated Activity's start() re-registers the callback, is dropped instead of
        // rendered into this Activity's views. retire() waits, bounded at 5 s, only for a
        // dispatch's synchronous part, since 16.1 returns at its first yield; the OnDestroy
        // event above is queued ahead of it and still runs. 18.4 (#511): a boot that is still
        // running here, `booted` false, is not retired here: the next Activity's boot thread joins
        // it and retires its runtime before it calls start(), RecreationDuringBootAndroidTest.
        if (booted) runtime.retire()
        // Phase 6.1: the view tree and the Yoga tree die with the Activity. The
        // mapper is reachable from the runtime's frame callback (process-global
        // session), so without this every recreation would leak a complete view
        // hierarchy plus a complete native Yoga tree. A frame that lands on this
        // mapper after teardown is harmless — it renders into a detached root and
        // the recreated Activity's start() re-registers its own mapper.
        // (isInitialized: a throw in onCreate before the assignment still destroys.)
        if (::mapper.isInitialized) mapper.destroy()
        // 18.3 (#506): a destroy that is not a configuration change can drop a pending
        // secure-storage prompt's answer, which would hold its key forever; the bridge denies
        // those prompts. A configuration change keeps the prompt up and denies nothing.
        // 18.4 (#601): the hold is process-wide, so the per-key order holds across a rotation.
        // 19.5 (#621): a configuration change hands this bridge to the recreated Activity through
        // [bridgeHandover], and that Activity's final destroy denies the prompts this rotation
        // orphaned into it, and no other instance's. Pinned by SecureHoldAcrossRecreationAndroidTest.
        if (isChangingConfigurations) bridgeHandover?.previous = shellBridge
        shellBridge?.onHostActivityDestroyed(isChangingConfigurations)
        super.onDestroy()
    }

    // ── Safe-area insets → dispatch (Phase 14.2, #338) ───────────────────────

    /**
     * Converts a reported inset from PIXELS (what [android.view.WindowInsets]
     * always carries) to DP (what the Yoga tree consumes), then dispatches the
     * reserved "safeAreaChanged" host event — but only when the value actually
     * changed, mirroring iOS's `reportSafeAreaIfChanged` (HostViewController.swift):
     * insets change independently of view size, so the dedup compares the
     * insets themselves rather than riding some other signal.
     *
     * The payload is flat JSON with STRING-valued numbers, all four edge keys
     * always present — the exact shape DispatchHostSafeArea/TryParseEdge
     * (Exports.cs) parses with `double.TryParse(..., InvariantCulture)`. Kotlin
     * string-templating a Float uses `Float.toString()`, which — unlike
     * `String.format` — is locale-INVARIANT, so a device in a comma-decimal
     * locale still emits "47.5", not "47,5" (a value the parser would reject as
     * rc 3, malformed — silently, only in the field, never in a test here).
     *
     * Guarded by [booted], same as the lifecycle events above: nothing enters
     * .NET before the mount. Dispatched with [BlazorNativeRuntime.dispatchHostEvent]
     * (fire-and-forget) — NOT the blocking `…AndWait` overload: that one blocks
     * the calling thread on `future.get()`, and this listener fires from a UI
     * callback (`setOnApplyWindowInsetsListener`), which would deadlock the
     * serial dispatch lane against the main thread (#346).
     *
     * ── THE BOOT-RACE FIX (fix round 1, #338; corrected in fix round 2 of the
     *    whole-branch review — see below) ─────────────────────────────────
     * iOS has the SAME class of boot race, not a different one: its
     * twin — `HostViewController.reportSafeAreaIfChanged` — used to claim safety
     * here on the grounds that `BnRuntime.start()` runs synchronously inside
     * `viewDidLoad`. That claim was FALSE. `viewDidLoad` boots on
     * `DispatchQueue.global(qos: .userInitiated).async`, and `BnRuntime.current`
     * is published LAST, after mount (`BnRuntime.swift`'s own comment: "Published
     * LAST, after mount") — so on an ordinary launch, `viewDidLayoutSubviews` can
     * fire, and `reportSafeAreaIfChanged` run, WHILE boot is still in flight and
     * `BnRuntime.current` is nil. iOS's fix now mirrors this method's two halves
     * exactly: it does not record `lastReportedInsets` while `BnRuntime.current`
     * is nil, and its boot block forces one re-report on the main queue right
     * after `runtime.start` returns — the analogue of `requestApplyInsets`
     * below. Android boots on a BACKGROUND thread
     * (`thread(name = "BlazorNative-Runtime-Boot")` in [onCreate]), so the
     * FIRST `onApplyWindowInsets` callback on an ordinary launch fires BEFORE
     * `booted` flips true. Two changes, and EITHER ALONE is still broken:
     *   1. [lastReportedInsets] is recorded ONLY when the dispatch actually
     *      fires (below) — recording it unconditionally (the original shape)
     *      would let a pre-boot callback "consume" the real value, and
     *      because insets only re-fire ON CHANGE, a static-orientation launch
     *      then has nothing left to deliver: .NET never learns the real
     *      insets, silently, which is the exact untappable-content defect
     *      this phase exists to fix.
     *   2. [onCreate]'s boot thread calls `ViewCompat.requestApplyInsets`
     *      the instant `booted` flips true, so the listener is FORCED to
     *      re-fire post-boot even when nothing on screen actually changed.
     *      Without this, fix #1 alone leaves the pre-boot callback silently
     *      dropped (correctly, un-recorded) but nothing ever asks for a
     *      SECOND delivery — same silent no-report outcome.
     * Ordering, all three cases: (a) callback fires ONLY before boot → not
     * booted, so it returns WITHOUT recording; requestApplyInsets then forces
     * a second callback once booted, which records and dispatches — correct.
     * (b) callback fires ONLY after boot (e.g. a genuine rotation, no forced
     * re-request needed) → booted, records and dispatches immediately —
     * correct, unchanged from before this fix. (c) callback fires BOTH before
     * and after boot (the ordinary case: once pre-boot, once from the forced
     * re-request) → the pre-boot call returns unrecorded, the post-boot call
     * records and dispatches exactly once — correct, and the dedup contract
     * ("do not re-render an unchanged inset") is intact because only ONE
     * recorded value exists at any time.
     */
    private fun reportSafeAreaIfChanged(insets: androidx.core.graphics.Insets) {
        if (lastReportedInsets == insets) return
        if (!booted) return // NOT recorded — see "THE BOOT-RACE FIX" above; a later
                             // identical value (forced by requestApplyInsets) must still fire
        lastReportedInsets = insets

        val d = resources.displayMetrics.density
        val payload = """{"top":"${insets.top / d}","right":"${insets.right / d}","bottom":"${insets.bottom / d}","left":"${insets.left / d}"}"""
        runtime.dispatchHostEvent(BnHostEvent.SafeAreaChanged, payload)
    }

    // ── Permission results → the shell bridge (Phase 9.0, M9 DoD #1) ──────────

    /**
     * Forwards the system permission-dialog result into the app-scoped
     * [AndroidShellBridge], which looks the in-flight requestId up in its STATIC
     * requestCode→requestId map and completes the .NET call (grant → fetch a fix;
     * deny → a tri-state status). This callback may land on a RECREATED Activity —
     * the map is static precisely so the fresh bridge this recreated Activity built
     * still routes the result to the right in-flight .NET continuation (the phase's
     * named risk). A requestCode the shell never issued is ignored.
     */
    override fun onRequestPermissionsResult(
        requestCode: Int,
        permissions: Array<out String>,
        grantResults: IntArray,
    ) {
        super.onRequestPermissionsResult(requestCode, permissions, grantResults)
        shellBridge?.onPermissionResult(requestCode, permissions, grantResults)
    }

    // ── Camera capture result → the shell bridge (Phase 9.3, M9 DoD #5) ────────

    /**
     * Forwards the ACTION_IMAGE_CAPTURE result into the app-scoped [AndroidShellBridge], which
     * looks the in-flight requestId up in its STATIC requestCode→pending-capture map and
     * completes the .NET call (RESULT_OK → downscale + EXIF-normalize + return the file path;
     * RESULT_CANCELED → Cancelled, no path). Like the permission result this may land on a
     * RECREATED Activity (the system camera activity can recreate the caller) — the map is
     * static precisely so the fresh bridge this recreated Activity built still routes the result
     * to the right in-flight .NET continuation. A requestCode the shell never issued is ignored.
     */
    @Deprecated("startActivityForResult/onActivityResult — the shell routes the camera result via the static pending map (recreation-survival, the permission-result twin)")
    @Suppress("DEPRECATION")
    override fun onActivityResult(requestCode: Int, resultCode: Int, data: Intent?) {
        super.onActivityResult(requestCode, resultCode, data)
        shellBridge?.onCameraResult(requestCode, resultCode)
    }

    // ── Warm notification tap-through → NavigateToAsync (Phase 9.1, M9 DoD #3) ──

    /**
     * A WARM tap on a notification (the app is alive; the activity is singleTop)
     * delivers the deep-link Intent HERE rather than re-running onCreate. 5.1 left
     * this unhandled (launch-time deep links only); 9.1 wires it: parse the same
     * `blazornative://<route>` and ask the LIVE .NET session to re-route via the
     * reserved "navigate" host event (payload = the route), which
     * DispatchHostEventCore maps to NavigateToAsync (the root swap). The COLD case
     * (a killed app) is unchanged — it relaunches through onCreate's deep-link mount.
     *
     * `public` so the instrumented tap-through test can drive it; `setIntent` keeps
     * getIntent() current. FIRE-AND-FORGET since Phase 16.2 (#346): until then this
     * blocked the main thread on the dispatch lane for the swap and only logged the
     * rc. Now the swap's frames arrive like any other, and a re-route the live
     * session refuses (rc 1, an unknown route) or that faults (rc 2) reaches the
     * runtime's onError, so it is still reported and still ships in Release. The
     * tap-through test asserts the page that lands, not an rc.
     */
    public override fun onNewIntent(intent: Intent) {
        super.onNewIntent(intent)
        setIntent(intent)
        val route = parseDeepLinkRoute(intent) ?: return
        if (!booted) return // nothing mounted yet — a (rare) pre-boot tap is dropped
        // #200: narration (Info). A refused re-route is reported through onError
        // (BnShellLog.error), which ships in Release.
        BnShellLog.info(tag, "[deep-link] warm re-route → $route")
        // Phase 9.1 — BnHostEvent.Navigate is the reserved host event for WARM
        // notification tap-through, dispatched here with the route as the
        // payload; .NET's DispatchHostEventCore maps it to NavigateToAsync (the
        // "back" precedent — the name→verb mapping lives in .NET so every shell
        // gets identical semantics). Its wire name must equal BnHostEvents.Navigate
        // (BlazorNative.Core).
        runtime.dispatchHostEvent(BnHostEvent.Navigate, route)
    }

    // ── System back → NavigateBack (Phase 5.1; off the main thread since 16.2) ──

    /**
     * [backCallback]'s body, so it runs only while back is ENABLED: a modal is open, or .NET
     * said it can go back. It never waits on .NET (#346).
     *
     * ── PHASE 7.4 (design decision 3): BACK CONSULTS THE MODAL STACK FIRST ──
     * The rule, stated once: *on back-invoked, if the mapper has ≥ 1 live
     * overlay, the shell dispatches on the topmost modal's `click` wire — the
     * dismissal REQUEST, the same wire a scrim tap rides — and CONSUMES the
     * back event; navigation-back runs only when no overlay is live.* The
     * dispatch is a request: .NET flips Visible and the re-render removes the
     * overlay — the shell never self-closes (the 7.3 state-owner lesson). A
     * back that races an in-flight dismissal is absorbed by construction
     * (Visible already false, the second VisibleChanged(false) moves nothing;
     * a stale handler is rc-0 at-most-once).
     *
     * ── PHASE 16.2 (#346): NAVIGATION-BACK IS FIRE-AND-FORGET ──
     * Until 16.2 this blocked the main thread on the dispatch lane for .NET's
     * handled/not-handled rc, and a lane held by another handler held the main
     * thread with it. Now the back is queued and this returns at once. .NET
     * navigates back, and its BackState for the page it lands on arrives ahead of
     * that page's frames; or, if it could not go back after all, its BackUnhandled
     * notice hands the press to the platform's default (the runtime's
     * onBackUnhandled), so a press that found a stale enabled state is never swallowed.
     *
     * Before boot there is no session to enter, and entering the lane then would put
     * two threads in .NET at once. The mount's batches are posted before `booted`
     * flips, so the callback CAN be enabled in that window; the press then takes the
     * platform's default, as a pre-boot back always has.
     */
    private fun handleBack() {
        // A predictive-back gesture already in progress is delivered to its callback even
        // after that callback was disabled mid-gesture. Disabled means the shell no longer
        // intercepts back, so do nothing rather than act on a stale enabled state.
        if (!backCallback.isEnabled) return
        if (mapper.requestTopmostModalDismissal()) return
        if (!booted) {
            passBackToPlatform()
            return
        }
        runtime.dispatchHostEvent(BnHostEvent.Back)
    }

    /** Phase 16.2 (#346): .NET's BackUnhandled, on main. Nothing to do once the activity is
     * already going away; otherwise the press goes to the platform's default. */
    private fun handBackUnhandledToPlatform() {
        if (isFinishing || isDestroyed) return
        passBackToPlatform()
    }

    /** Phase 16.2 (#346): the platform's default back, with [backCallback] put back to the
     * state the mapper computes afterwards — never left disabled, or a later batch that
     * computes `true` publishes nothing and back exits from a sub-page (handBackToPlatform). */
    private fun passBackToPlatform() = handBackToPlatform(
        setEnabled = { backCallback.isEnabled = it },
        enabledNow = { mapper.backEnabled },
        dispatch = { onBackPressedDispatcher.onBackPressed() },
    )

    /**
     * Phase 11.0 (M11 DoD #1): the deep-link route → mount-component map, read
     * from the build-time-GENERATED Android resource
     * res/raw/blazornative_routes.json.
     *
     * A page is declared ONCE, in the app's manifest (AppPages.All →
     * BlazorNativeApp.RegisterPages); BlazorNative.RouteGen reads that registry at
     * build time and emits this resource, so the map is never hand-maintained and
     * cannot drift from the pages — the pre-11.0 footgun (add a routed page, forget
     * the hand-written map, and the deep link silently opens the wrong screen). The
     * shell still resolves the target component HERE, at Intent-parse time BEFORE
     * the native library loads: the resource is readable without .NET.
     *
     * Resolved by NAME (getIdentifier), not the compile-time
     * R.raw.blazornative_routes: this file is a byte-identical template mirror and a
     * generated app's R lives in a different package, so a compile-time R reference
     * here would fail `dotnet new` template compilation (the WidgetMapper font
     * precedent). A missing or malformed resource → an empty map, LOGGED, and the
     * caller falls back to the default component — a deep link resolves to the
     * default rather than crashing Intent parse.
     */
    private fun loadDeepLinkRoutes(): Map<String, String> {
        return try {
            val id = resources.getIdentifier("blazornative_routes", "raw", packageName)
            if (id == 0) {
                BnShellLog.warn(
                    tag,
                    "deep-link routes (res/raw/blazornative_routes.json) did not resolve — deep links fall back to the default component",
                    privacy = BnPrivacy.SAFE,
                )
                return emptyMap()
            }
            val json = resources.openRawResource(id).bufferedReader().use { it.readText() }
            val obj = org.json.JSONObject(json)
            buildMap {
                for (key in obj.keys()) put(key, obj.getString(key))
            }
        } catch (t: Throwable) {
            BnShellLog.error(
                tag,
                "failed to read res/raw/blazornative_routes.json — deep links fall back to the default component",
                t,
                BnPrivacy.SAFE,
            )
            emptyMap()
        }
    }

    /**
     * Phase 11.4 Gate B (#155): resolves the BnLogLevel ordinal this boot passes in
     * `BlazorNativeInitOptions.logLevel` (offset 28) — and, since #200, the ordinal
     * [BnShellLog] gates the shell's OWN narration with. Called EXACTLY ONCE, at the
     * top of [onCreate], and the single result feeds both: that is what makes the
     * shell and the runtime incapable of disagreeing about the configured level.
     *
     * PRECEDENCE, highest first — the same shape [EXTRA_COMPONENT] establishes for
     * the mount name:
     *   1. the [EXTRA_LOG_LEVEL] Intent extra — a per-launch override for a test or
     *      an `adb shell am start -e …` session;
     *   2. the [LOG_LEVEL_META_DATA] manifest entry — the APP AUTHOR'S declaration,
     *      read from this Activity's `<meta-data>` first and then the
     *      `<application>`'s, so an app can set one app-wide default and still
     *      override it for a debug Activity;
     *   3. nothing — ordinal 0 (UNSET), which the runtime resolves to its own quiet
     *      Release default (Warn).
     *
     * NEVER THROWS AND NEVER SILENCES. A typo'd name, a missing package entry, or a
     * SecurityException reading meta-data all fall through to UNSET, because the
     * failure mode of "the log config was wrong" must not be "there are no logs".
     */
    private fun resolveLogLevel(): Int {
        intent?.getStringExtra(EXTRA_LOG_LEVEL)?.let { name ->
            val fromExtra = BnLogLevel.fromName(name)
            if (fromExtra != BnLogLevel.UNSET) return fromExtra
            BnShellLog.warn(tag, "$EXTRA_LOG_LEVEL='$name' is not a BnLogLevel name " +
                "(Error/Warn/Info/Debug/Verbose) — falling back to the manifest/default")
        }

        return try {
            val pm = packageManager
            val activityMeta = pm.getActivityInfo(componentName, PackageManager.GET_META_DATA)
                .metaData?.getString(LOG_LEVEL_META_DATA)
            val appMeta = pm.getApplicationInfo(packageName, PackageManager.GET_META_DATA)
                .metaData?.getString(LOG_LEVEL_META_DATA)

            val name = activityMeta ?: appMeta ?: return BnLogLevel.UNSET
            val level = BnLogLevel.fromName(name)
            if (level == BnLogLevel.UNSET) {
                BnShellLog.warn(tag, "<meta-data android:name=\"$LOG_LEVEL_META_DATA\" " +
                    "android:value=\"$name\"/> is not a BnLogLevel name " +
                    "(Error/Warn/Info/Debug/Verbose) — using the runtime default")
            }
            level
        } catch (t: Throwable) {
            BnShellLog.warn(tag, "could not read $LOG_LEVEL_META_DATA — using the runtime default", t)
            BnLogLevel.UNSET
        }
    }
}
