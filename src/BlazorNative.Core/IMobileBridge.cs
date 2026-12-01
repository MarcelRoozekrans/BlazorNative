namespace BlazorNative.Core;

// ─────────────────────────────────────────────────────────────────────────────
// IMobileBridge
// The .NET-side bridge contract between app code and the native host.
// (Began as the typed C# form of the WASM era's mobile-bridge.wit IDL; since
// Phase 3.1 the wire contract is the hand-declared C ABI — host-registered
// callbacks consumed by NativeShellBridge.)
// On-device, NativeShellBridge implements it over the host callbacks;
// DevHostBridge is the in-process mock for tests and dev harnesses.
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>The .NET-side bridge contract between app code and the native host.
/// Resolve it from DI and call it; the host supplies the implementation
/// (<c>NativeShellBridge</c> on-device, <c>DevHostBridge</c> in a harness).</summary>
/// <remarks>
/// <para><b>API-additions policy (consume-only contract).</b> This interface is a
/// contract you <i>call</i>, not one you implement. Members are added to it as
/// capabilities land — one small group per capability — and such an addition is
/// declared <b>non-breaking</b>, because every supported consumer is a caller and a
/// caller is unaffected by a wider interface.</para>
/// <para>The corollary is the part that binds: <b>implementing this interface
/// outside BlazorNative is unsupported.</b> A new member will break an external
/// implementer at compile time, in a minor version, with no major bump and no
/// deprecation window. If you need a stand-in for tests, use
/// <see cref="DevHostBridge"/> or the narrow <c>BlazorNative.Device</c> façades
/// (<c>IGeolocation</c>, <c>INotifications</c>, <c>IBiometrics</c>,
/// <c>ISecureStorage</c>, <c>ICamera</c>) — those are sized to be mocked; this is
/// not. The alternative policy — shipping <c>virtual</c> default implementations so
/// additions stay source-compatible for implementers — was considered and rejected:
/// it would put method bodies in a package whose entire purpose is to hold none.</para>
/// <para>See <c>docs/plans/2026-07-21-phase-11.3-api-tiers.md</c> (tier: STABLE).</para>
/// </remarks>
public interface IMobileBridge
{
    // Navigation
    /// <summary>Navigates the host to <paramref name="route"/>.</summary>
    ValueTask NavigateAsync(string route, CancellationToken ct = default);
    /// <summary>Returns the host's current route.</summary>
    ValueTask<string> GetCurrentRouteAsync(CancellationToken ct = default);

    // Storage  (key/value, maps to SharedPreferences / UserDefaults)
    /// <summary>Reads a plain (unencrypted) key/value entry — SharedPreferences on
    /// Android, UserDefaults on iOS. Null if the key is absent. For secrets use
    /// <see cref="GetSecretAsync"/>.</summary>
    ValueTask<string?> ReadStorageAsync(string key, CancellationToken ct = default);
    /// <summary>Writes a plain (unencrypted) key/value entry.</summary>
    ValueTask WriteStorageAsync(string key, string value, CancellationToken ct = default);
    /// <summary>Deletes a plain key/value entry (a no-op if absent).</summary>
    ValueTask DeleteStorageAsync(string key, CancellationToken ct = default);

    // Network (thin fetch — TLS handled by native layer)
    /// <summary>Performs an HTTP request through the host, which owns TLS, proxying
    /// and permissions. Prefer the <c>HttpClient</c> registered by
    /// <c>AddBlazorNativeHttp()</c>, which routes through this.</summary>
    /// <remarks>The response is delivered <b>once, complete</b>: the host buffers the whole
    /// body and completes the call with a single <see cref="BridgeHttpResponse"/> whose
    /// <see cref="BridgeHttpResponse.Body"/> is UTF-8 text. There is no incremental delivery
    /// path, so streaming protocols (SSE, chunked-read, long-poll) degrade to polling and
    /// binary bodies are unsupported.</remarks>
    ValueTask<BridgeHttpResponse> FetchAsync(BridgeHttpRequest request, CancellationToken ct = default);

    // Clipboard + Share
    /// <summary>Reads the system clipboard's text (empty if none). A host that
    /// predates this slot raises <see cref="System.NotSupportedException"/>.</summary>
    ValueTask<string> ClipboardReadAsync(CancellationToken ct = default);
    /// <summary>Writes <paramref name="text"/> to the system clipboard.</summary>
    ValueTask ClipboardWriteAsync(string text, CancellationToken ct = default);
    /// <summary>Presents the OS share sheet with <paramref name="text"/>.</summary>
    ValueTask ShareAsync(string text, CancellationToken ct = default);

    // Geolocation (Phase 9.0 — M9 DoD #2; the permission pattern's worked
    // example). A SINGLE call that requests-then-fetches: the whole permission
    // dance (check → prompt → obtain-a-fix / note-a-denial) is HOST-SIDE, and
    // the terminal outcome always comes back as a status VALUE — denial is DATA,
    // never an exception and never a hang (the milestone law). On-device this
    // rides the generic HostCallBegin/host_call_complete ABI (NativeShellBridge);
    // DevHostBridge mocks all six statuses headless. The CancellationToken lets a
    // caller abandon a never-completing call (a process killed during the prompt):
    // the pending entry is dropped and the task is cancelled — a cancel, never a
    // leak. A read-only CheckPermissionAsync (no prompt) is provided only so a UI
    // can SHOW the current state without triggering a dialog.
    /// <summary>Requests-then-fetches the current position in one call: the whole
    /// permission dance runs host-side, and the terminal outcome is always a
    /// <see cref="GeolocationResult"/> — a denial is DATA, never an exception or a
    /// hang. The token abandons a never-completing call (e.g. the app killed during
    /// the prompt) as a cancel, never a leak.</summary>
    /// <remarks>The result resumes on the caller's SynchronizationContext. On the render thread,
    /// do not block on the returned task: the result needs the render thread to arrive, so a
    /// blocking wait deadlocks.</remarks>
    ValueTask<GeolocationResult> GetCurrentPositionAsync(CancellationToken ct = default);
    /// <summary>Reads the current geolocation permission WITHOUT prompting — for a UI
    /// that wants to show state before offering to locate.</summary>
    /// <remarks>The result resumes on the caller's SynchronizationContext. On the render thread,
    /// do not block on the returned task: the result needs the render thread to arrive, so a
    /// blocking wait deadlocks.</remarks>
    ValueTask<GeolocationStatus> CheckGeolocationPermissionAsync(CancellationToken ct = default);

    // Notifications (Phase 9.1 — M9 DoD #3; the FIRST reuse of the 9.0 generic
    // ABI). schedule / show / cancel + the POST_NOTIFICATIONS / UNUserNotification
    // permission, each a permission-gated host call that rides the SAME
    // HostCallBegin/host_call_complete pair geolocation opened — NO struct grow,
    // NO new export, NO drift-pin move (op-enum value + wire vocabulary only). The
    // terminal outcome is always a NotificationStatus VALUE — denial is DATA, never
    // an exception and never a hang (the milestone law). schedule/show/cancel carry
    // NO completion payload (a status is the whole answer); the two permission calls
    // (request may prompt, check never does) reuse geolocation's mode-in-JSON shape.
    // On-device NativeShellBridge maps each op into argsJson{action:…} over the
    // generic InvokeHostCallAsync; DevHostBridge mocks the five statuses headless.
    // The inbound tap-through half (a notification tap → route) is NOT here: it is
    // an unsolicited host→.NET event, not a host-call completion — it rides the
    // cold deep-link path or the reserved "navigate" host-event name.
    /// <summary>Schedules a local notification to fire at <see cref="NotificationSpec.When"/>.
    /// The outcome is a <see cref="NotificationStatus"/> — a denial is DATA, never a throw.</summary>
    /// <remarks>The result resumes on the caller's SynchronizationContext. On the render thread,
    /// do not block on the returned task: the result needs the render thread to arrive, so a
    /// blocking wait deadlocks.</remarks>
    ValueTask<NotificationStatus> ScheduleNotificationAsync(NotificationSpec spec, CancellationToken ct = default);
    /// <summary>Shows a local notification immediately.</summary>
    /// <remarks>The result resumes on the caller's SynchronizationContext. On the render thread,
    /// do not block on the returned task: the result needs the render thread to arrive, so a
    /// blocking wait deadlocks.</remarks>
    ValueTask<NotificationStatus> ShowNotificationAsync(NotificationSpec spec, CancellationToken ct = default);
    /// <summary>Cancels a scheduled/shown notification by its <see cref="NotificationSpec.Id"/>.</summary>
    /// <remarks>The result resumes on the caller's SynchronizationContext. On the render thread,
    /// do not block on the returned task: the result needs the render thread to arrive, so a
    /// blocking wait deadlocks.</remarks>
    ValueTask<NotificationStatus> CancelNotificationAsync(int id, CancellationToken ct = default);
    /// <summary>Requests notification permission (may prompt).</summary>
    /// <remarks>The result resumes on the caller's SynchronizationContext. On the render thread,
    /// do not block on the returned task: the result needs the render thread to arrive, so a
    /// blocking wait deadlocks.</remarks>
    ValueTask<NotificationStatus> RequestNotificationPermissionAsync(CancellationToken ct = default);
    /// <summary>Reads notification permission WITHOUT prompting.</summary>
    /// <remarks>The result resumes on the caller's SynchronizationContext. On the render thread,
    /// do not block on the returned task: the result needs the render thread to arrive, so a
    /// blocking wait deadlocks.</remarks>
    ValueTask<NotificationStatus> CheckNotificationPermissionAsync(CancellationToken ct = default);

    // Biometrics + Secure storage (Phase 9.2 — M9 DoD #4; the SECOND reuse of the
    // 9.0 generic ABI, and it closes the M5 secure-storage deferral). TWO op-enum
    // values (Biometrics = 2, SecureStorage = 3) + two wire-mirrored status enums —
    // and NOTHING else on the ABI: NO struct grow (still 80 bytes / 10 slots), NO
    // new export (still 10), NO drift-pin move. The "pay once (9.0), reuse thrice"
    // bet paying its THIRD draw. Every op is a permission-gated host call riding the
    // SAME HostCallBegin/host_call_complete pair geolocation opened; the action lives
    // INSIDE the flat JSON (geolocation's `mode` precedent).
    //
    // Biometrics: AuthenticateAsync shows an OS biometric prompt and returns a
    // BiometricStatus VALUE — failure / cancellation / lockout / no-hardware are all
    // DATA, never an exception and never a hang (the milestone law). The read-only
    // availability check (never prompts) is the geolocation-check sibling: it returns
    // Authenticated to mean "present + enrolled + ready" (no auth performed — the
    // check-returns-success precedent, geolocation's check returning Granted).
    //
    // Secure storage: an encrypted-at-rest key/value store (Keystore / Keychain
    // host-side), DISTINCT from the plain unencrypted StorageRead/Write/Delete slots
    // (offsets 16/24/32) — this is what M5 deferred. set/get/getWithAuth/delete each
    // return a SecureStorageStatus; get/getWithAuth carry the value back in the
    // OPTIONAL flat-JSON {"value":…} payload host_call_complete has carried since 9.0
    // (geolocation's fix is the first user; this is the second) — NO new export.
    // getWithAuth is THE PAIRING: the secret is bound to biometric auth at the
    // OS-KEY level (the OS itself refuses the plaintext without a fresh auth), so an
    // auth-bound write (requireAuth:true) MUST pair with an auth-bound read. A soft
    // 8 KB cap on the value is enforced at THIS .NET boundary (an oversize value
    // RETURNS a status, never crosses, never crashes — SecretResult.MaxValueBytes).
    /// <summary>Shows an OS biometric prompt with <paramref name="reason"/> and returns
    /// a <see cref="BiometricStatus"/> — failure / cancellation / lockout / no-hardware
    /// are all DATA, never a throw.</summary>
    /// <remarks>The result resumes on the caller's SynchronizationContext. On the render thread,
    /// do not block on the returned task: the result needs the render thread to arrive, so a
    /// blocking wait deadlocks.</remarks>
    ValueTask<BiometricStatus>     AuthenticateAsync(string reason, CancellationToken ct = default);
    /// <summary>Checks biometric availability WITHOUT prompting;
    /// <c>BiometricStatus.Authenticated</c> means "present + enrolled + ready".</summary>
    /// <remarks>The result resumes on the caller's SynchronizationContext. On the render thread,
    /// do not block on the returned task: the result needs the render thread to arrive, so a
    /// blocking wait deadlocks.</remarks>
    ValueTask<BiometricStatus>     IsBiometricAvailableAsync(CancellationToken ct = default);
    /// <summary>Writes an encrypted-at-rest secret. When <paramref name="requireAuth"/>
    /// is true the secret is bound to biometric auth at the OS-key level, so it can only
    /// be read back by <see cref="GetSecretWithAuthAsync"/>. Values over
    /// <see cref="SecretResult.MaxValueBytes"/> are rejected with a status, never crash.</summary>
    /// <remarks>The result resumes on the caller's SynchronizationContext. On the render thread,
    /// do not block on the returned task: the result needs the render thread to arrive, so a
    /// blocking wait deadlocks.</remarks>
    ValueTask<SecureStorageStatus> SetSecretAsync(string key, string value, bool requireAuth, CancellationToken ct = default);
    /// <summary>Reads a secret that is NOT auth-bound. The value rides
    /// <see cref="SecretResult.Value"/> only on <c>SecureStorageStatus.Ok</c>.</summary>
    /// <remarks>The result resumes on the caller's SynchronizationContext. On the render thread,
    /// do not block on the returned task: the result needs the render thread to arrive, so a
    /// blocking wait deadlocks.</remarks>
    ValueTask<SecretResult>        GetSecretAsync(string key, CancellationToken ct = default);
    /// <summary>Reads an auth-bound secret, presenting a biometric prompt with
    /// <paramref name="reason"/>. The OS itself refuses the plaintext without a fresh auth.</summary>
    /// <remarks>The result resumes on the caller's SynchronizationContext. On the render thread,
    /// do not block on the returned task: the result needs the render thread to arrive, so a
    /// blocking wait deadlocks.</remarks>
    ValueTask<SecretResult>        GetSecretWithAuthAsync(string key, string reason, CancellationToken ct = default);
    /// <summary>Deletes a secret (a no-op if absent).</summary>
    /// <remarks>The result resumes on the caller's SynchronizationContext. On the render thread,
    /// do not block on the returned task: the result needs the render thread to arrive, so a
    /// blocking wait deadlocks.</remarks>
    ValueTask<SecureStorageStatus> DeleteSecretAsync(string key, CancellationToken ct = default);

    // Camera photo capture (Phase 9.3 — M9 DoD #5; the THIRD reuse of the 9.0
    // generic ABI, and the LAST M9 capability). ONE op-enum value (Camera = 4) + one
    // wire-mirrored status enum (CameraStatus) — and NOTHING else on the ABI: NO
    // struct grow (still 80 bytes / 10 slots), NO new export (still 10), NO drift-pin
    // move. The "pay once (9.0), reuse thrice" bet paying its FOURTH draw.
    //
    // THE NEW TEACHING (the phase's real design work): the result is an IMAGE —
    // potentially megabytes — but it CROSSES AS A FILE PATH, not bytes. The shell
    // captures the photo to an app-cache temp JPEG and the completion payload names
    // the file: {"path":"file:///…","width","height","bytes"} (a few hundred bytes of
    // JSON, the exact small-flat-JSON channel geolocation's fix / secure get already
    // use). The bytes never touch the wire; the OS wrote them to disk and .NET is
    // handed their address — which is why the ABI stays frozen and no binary/buffer
    // export is added. A captured file:// path is a valid BnImage.Src, so the
    // capability the app just exercised feeds straight into the M7 image component.
    //
    // Denial/cancellation is DATA: a user cancel, a denied permission, no camera and a
    // host error are all CameraStatus VALUES — never an exception, never a hang (the
    // milestone law). CapturePhotoAsync returns a typed PhotoResult (path + final,
    // post-downscale dims + file size on Captured; nulls/zeros otherwise). The
    // read-only availability check (never prompts, never launches the camera UI) is
    // the geolocation-check sibling: it returns Captured to mean "present + usable"
    // (no capture ran) and Unavailable on a device with no camera (the honest iOS
    // simulator result). The temp file is APP-OWNED after handoff (the .NET side never
    // deletes it — it lives in the shell's cache dir); the shell prunes its own
    // capture subdir on each capture as a leak backstop. On-device NativeShellBridge
    // maps the op into argsJson{action:…} over the generic InvokeHostCallAsync;
    // DevHostBridge mocks every status + a canned test-image path headless.
    /// <summary>Captures a photo through the system camera. The image crosses back as
    /// a <c>file://</c> PATH in <see cref="PhotoResult"/> (the bytes stay on disk), which
    /// is a valid <c>BnImage.Src</c>. A cancel / denied / no-camera outcome is a
    /// <see cref="CameraStatus"/> value, never a throw. Use <paramref name="options"/> to
    /// bound the file size; the app owns the temp file after return.</summary>
    /// <remarks>The result resumes on the caller's SynchronizationContext. On the render thread,
    /// do not block on the returned task: the result needs the render thread to arrive, so a
    /// blocking wait deadlocks.</remarks>
    ValueTask<PhotoResult>  CapturePhotoAsync(CaptureOptions options, CancellationToken ct = default);
    /// <summary>Checks camera availability WITHOUT prompting or launching the UI;
    /// <c>CameraStatus.Captured</c> means "present + usable",
    /// <c>CameraStatus.Unavailable</c> means no camera.</summary>
    /// <remarks>The result resumes on the caller's SynchronizationContext. On the render thread,
    /// do not block on the returned task: the result needs the render thread to arrive, so a
    /// blocking wait deadlocks.</remarks>
    ValueTask<CameraStatus> CheckCameraAvailabilityAsync(CancellationToken ct = default);

    // Platform info — sync raw-JSON form + async typed form. (The sync form is
    // a Phase 2.3 WASM-era shape — it read the BLAZOR_PLATFORM_INFO env var on
    // Mono-WASI; today NativeShellBridge builds the JSON from the
    // host-registered PlatformOptions.)
    /// <summary>Platform info as a raw JSON string (the WASM-era sync shape).
    /// Prefer <see cref="GetPlatformInfoAsync"/> for the typed form.</summary>
    string PlatformInfo { get; }
    /// <summary>Returns typed <see cref="Core.PlatformInfo"/> for the running platform.</summary>
    ValueTask<PlatformInfo> GetPlatformInfoAsync(CancellationToken ct = default);

    /// <summary>Raised when the native host pushes an event into .NET — a lifecycle
    /// callback, a notification tap-through, and the like.</summary>
    event Action<NativeEvent> NativeEvents;
}

// ─────────────────────────────────────────────────────────────────────────────
// Value types  (zero-alloc friendly — structs where possible)
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>An HTTP request to route through the host bridge
/// (<see cref="IMobileBridge.FetchAsync"/>), so the native layer owns TLS,
/// permissions and proxying. <see cref="Url"/> is required; a
/// <c>default(BridgeHttpRequest)</c> is not a valid request (null Url/Method).</summary>
/// <param name="Url">The absolute request URL.</param>
/// <param name="Method">The HTTP method; defaults to <c>GET</c>.</param>
/// <param name="Body">The request body, or null for none.</param>
/// <param name="Headers">Request headers, or null for none.</param>
public readonly record struct BridgeHttpRequest(
    string Url,
    string Method = "GET",
    string? Body = null,
    IReadOnlyDictionary<string, string>? Headers = null);

/// <summary>An HTTP response returned by <see cref="IMobileBridge.FetchAsync"/>. Always a
/// <b>complete</b> response: the host buffers the entire body before completing the fetch —
/// there is no partial or streamed delivery.</summary>
/// <param name="StatusCode">The HTTP status code.</param>
/// <param name="Body">The complete response body as UTF-8 text (binary bodies are unsupported).</param>
/// <param name="Headers">The response headers.</param>
public readonly record struct BridgeHttpResponse(
    int StatusCode,
    string Body,
    IReadOnlyDictionary<string, string> Headers);

/// <summary>Static information about the running platform, served by
/// <see cref="IMobileBridge.GetPlatformInfoAsync"/>.</summary>
/// <param name="Platform">Which platform the app is running on.</param>
/// <param name="OsVersion">The OS version string.</param>
/// <param name="AppVersion">The app's version string.</param>
/// <param name="IsDebug">Whether this is a debug build.</param>
public readonly record struct PlatformInfo(
    PlatformKind Platform,
    string OsVersion,
    string AppVersion,
    bool IsDebug);

/// <summary>An unsolicited event raised by the native host into .NET
/// (<see cref="IMobileBridge.NativeEvents"/>) — a lifecycle callback, a
/// notification tap-through, and the like.</summary>
/// <param name="Name">The event name (e.g. a lifecycle phase or the reserved
/// <c>navigate</c> name).</param>
/// <param name="Payload">An optional payload string, or null.</param>
public readonly record struct NativeEvent(
    string Name,
    string? Payload = null);

/// <summary>The platform a running app reports through
/// <see cref="PlatformInfo.Platform"/>. The ordinal is the ABI contract — the
/// shell passes it through the init options; do not reorder.</summary>
public enum PlatformKind
{
    /// <summary>The in-process dev host / test harness (<see cref="DevHostBridge"/>) —
    /// no native shell. The safe default when a shell predates the platform-kind field.</summary>
    DevHost,
    /// <summary>The Android shell.</summary>
    Android,
    /// <summary>The iOS shell.</summary>
    iOS,
    /// <summary>The Windows shell.</summary>
    Windows,
    /// <summary>The macOS shell.</summary>
    Mac,
}

// ─────────────────────────────────────────────────────────────────────────────
// Geolocation value types (Phase 9.0 — M9 DoD #2)
//
// GeolocationStatus is the WIRE-MIRRORED tri-state: the host maps each
// platform's native permission/outcome into it host-side, and .NET only ever
// sees the integer + the payload. The numeric values are the ABI contract —
// mirrored byte-identically by the Kotlin and Swift enums (pinned like the
// callback struct). Do NOT reorder: the host passes these integers across
// blazornative_host_call_complete.
//
//   0 Granted             — permission held; a fix was obtained (payload = the fix)
//   1 Denied              — denied THIS time; a later request MAY prompt again
//   2 DeniedPermanently   — "don't ask again" / iOS .denied — only Settings changes it
//   3 Restricted          — parental controls / MDM — the user CANNOT grant it
//   4 LocationUnavailable — permission fine, but services off / no fix
//   5 Error               — unexpected host error (a caught Kotlin/Swift throw)
//
// Denial (1/2/3), unavailability (4) and error (5) are all VALUES, never
// exceptions and never hangs — the awaiting ValueTask always resolves.
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>The wire-mirrored outcome of a geolocation request. Denial (1/2/3),
/// unavailability (4) and error (5) are all VALUES — never an exception, never a
/// hang. The numeric values are the ABI contract; do not reorder.</summary>
public enum GeolocationStatus
{
    /// <summary>Permission held; a fix was obtained (the payload carries it).</summary>
    Granted = 0,
    /// <summary>Denied THIS time; a later request MAY prompt again.</summary>
    Denied = 1,
    /// <summary>"Don't ask again" / iOS <c>.denied</c> — only a Settings change lifts it.</summary>
    DeniedPermanently = 2,
    /// <summary>Parental controls / MDM — the user CANNOT grant it.</summary>
    Restricted = 3,
    /// <summary>Permission is fine, but location services are off or no fix is available.</summary>
    LocationUnavailable = 4,
    /// <summary>Unexpected host error (a caught native throw).</summary>
    Error = 5,
}

/// <summary>The terminal outcome of a <see cref="IMobileBridge.GetCurrentPositionAsync"/>
/// call: a status and, only when <c>GeolocationStatus.Granted</c>, a
/// position. Every non-Granted status carries a null position.</summary>
/// <param name="Status">The permission/fetch outcome.</param>
/// <param name="Position">The fix on <c>GeolocationStatus.Granted</c>, else null.</param>
public readonly record struct GeolocationResult(GeolocationStatus Status, GeolocationPosition? Position);

/// <summary>A single position fix. Crosses the ABI as a flat JSON object of
/// string→string (numbers string-encoded, reusing the fetch-headers serializer);
/// .NET parses it into this typed form.</summary>
/// <param name="Latitude">Latitude in degrees.</param>
/// <param name="Longitude">Longitude in degrees.</param>
/// <param name="Accuracy">Horizontal accuracy in metres.</param>
/// <param name="Altitude">Altitude in metres, or null if unavailable.</param>
/// <param name="TimestampUnixMs">Fix time as Unix epoch milliseconds.</param>
public readonly record struct GeolocationPosition(
    double Latitude,
    double Longitude,
    double Accuracy,
    double? Altitude,
    long TimestampUnixMs);

// ─────────────────────────────────────────────────────────────────────────────
// Notification value types (Phase 9.1 — M9 DoD #3)
//
// NotificationStatus is the WIRE-MIRRORED status: the host maps each platform's
// native permission/outcome into it host-side, and .NET only ever sees the
// integer. The numeric values are the ABI contract — mirrored byte-identically by
// the Kotlin (HostCallOp) and Swift (BnHostCallOp) shells at Gates 2/3 (pinned
// like the callback struct). Do NOT reorder: the host passes these integers back
// across blazornative_host_call_complete — the SAME export geolocation uses, with
// NO struct grow and NO new export (the phase headline).
//
// It is geolocation's shape minus LocationUnavailable (no notification analogue):
//
//   0 Granted            — permission held; the op ran (posted / scheduled / cancelled)
//   1 Denied             — denied THIS time; a later request MAY prompt again
//   2 DeniedPermanently  — "don't ask again" / iOS .denied — only Settings changes it
//   3 Restricted         — policy / MDM — the user CANNOT grant it
//   4 Error              — unexpected host error (a caught Kotlin/Swift throw)
//
// Denial (1/2/3) and error (4) are all VALUES, never exceptions and never hangs —
// the awaiting ValueTask always resolves.
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>The wire-mirrored outcome of a notification op (schedule / show /
/// cancel / permission). Geolocation's shape minus <c>LocationUnavailable</c>.
/// Denial (1/2/3) and error (4) are VALUES — never an exception, never a hang.
/// The numeric values are the ABI contract; do not reorder.</summary>
public enum NotificationStatus
{
    /// <summary>Permission held; the op ran (posted / scheduled / cancelled).</summary>
    Granted = 0,
    /// <summary>Denied THIS time; a later request MAY prompt again.</summary>
    Denied = 1,
    /// <summary>"Don't ask again" / iOS <c>.denied</c> — only a Settings change lifts it.</summary>
    DeniedPermanently = 2,
    /// <summary>Policy / MDM — the user CANNOT grant it.</summary>
    Restricted = 3,
    /// <summary>Unexpected host error (a caught native throw).</summary>
    Error = 4,
}

/// <summary>A local notification to schedule or show. Crosses the ABI as the
/// existing flat JSON object of string→string (numbers string-encoded, reusing
/// the fetch-headers serializer — no new serializer). <see cref="Id"/> is the
/// app-chosen 32-bit key that <c>cancel</c> targets (collisions replace, Android
/// <c>notify</c> semantics); <see cref="When"/> null means show immediately, else
/// it is the fire time (crossing as Unix epoch milliseconds); <see cref="Route"/>
/// is the tap-through target (a <c>DEEP_LINK_COMPONENTS</c> key) or null.</summary>
/// <param name="Id">The app-chosen 32-bit key that <c>cancel</c> targets (collisions replace).</param>
/// <param name="Title">The notification title.</param>
/// <param name="Body">The notification body.</param>
/// <param name="When">The fire time, or null to show immediately.</param>
/// <param name="Route">The tap-through route, or null.</param>
public readonly record struct NotificationSpec(
    int Id, string Title, string Body, DateTimeOffset? When, string? Route);

// ─────────────────────────────────────────────────────────────────────────────
// Biometrics + secure-storage value types (Phase 9.2 — M9 DoD #4)
//
// BiometricStatus and SecureStorageStatus are WIRE-MIRRORED: the host maps each
// platform's native outcome into them host-side, and .NET only ever sees the
// integer (+ the get payload). The numeric values are the ABI contract —
// mirrored byte-identically by the Kotlin (HostCallOp) and Swift (BnHostCallOp)
// shells at Gates 2/3 (pinned like the callback struct). Do NOT reorder: the host
// passes these integers back across blazornative_host_call_complete — the SAME
// export geolocation/notifications use, with NO struct grow and NO new export (the
// phase headline, made falsifiable by SecureBiometricsAbiUnchangedTests).
//
// BiometricStatus — SIX values (a richer terminal set than notifications: a prompt
// can fail-but-retryable, be cancelled, or lock out, so it earns its own enum):
//
//   0 Authenticated  — the user proved presence (evaluatePolicy / onAuthenticationSucceeded).
//                       On a read-only availability check it means "present + enrolled + ready"
//                       (no auth performed — the geolocation-check-returns-Granted precedent).
//   1 Failed         — a biometric was presented and rejected; retry allowed
//   2 Cancelled      — the user dismissed the prompt (or the app cancelled)
//   3 Unavailable    — no hardware, or none enrolled
//   4 LockedOut      — too many failures — temporarily (or permanently) locked
//   5 Error          — unexpected host error (a caught Kotlin/Swift throw)
//
// Failure (1), cancellation (2), unavailability (3), lockout (4) and error (5) are
// all VALUES, never exceptions and never hangs — the awaiting ValueTask always
// resolves. An out-of-range integer maps to Error (still data, never a throw).
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>The wire-mirrored outcome of a biometric prompt. Failure (1),
/// cancellation (2), unavailability (3), lockout (4) and error (5) are all VALUES —
/// never an exception, never a hang; an out-of-range integer maps to
/// <c>Error</c>. The numeric values are the ABI contract; do not reorder.</summary>
public enum BiometricStatus
{
    /// <summary>The user proved presence. On a read-only availability check it means
    /// "present + enrolled + ready" — no authentication was performed.</summary>
    Authenticated = 0,
    /// <summary>A biometric was presented and rejected; a retry is allowed.</summary>
    Failed = 1,
    /// <summary>The user dismissed the prompt (or the app cancelled it).</summary>
    Cancelled = 2,
    /// <summary>No biometric hardware, or none enrolled.</summary>
    Unavailable = 3,
    /// <summary>Too many failures — temporarily (or permanently) locked out.</summary>
    LockedOut = 4,
    /// <summary>Unexpected host error (a caught native throw).</summary>
    Error = 5,
}

// ─────────────────────────────────────────────────────────────────────────────
// SecureStorageStatus — FIVE values. The biometric-gate detail (failed vs
// cancelled vs lockout) folds into AuthFailed for storage — the caller only needs
// "couldn't unlock"; a consumer wanting the finer grain uses IBiometrics.
//
//   0 Ok           — set/delete succeeded; GET FOUND THE VALUE ({"value":…} payload on get)
//   1 NotFound     — get/getWithAuth of an absent key (no payload)
//   2 AuthFailed   — the biometric gate on getWithAuth denied / failed / cancelled / locked out
//   3 Unavailable  — no secure hardware, or Keystore/Keychain unusable. On ANDROID this is
//                    the auth-bound SET path only (AndroidShellBridge.secureSetAuth's
//                    provisionKey call, whose KeyGenParameterSpec refuses to provision a
//                    key with no biometric enrolled): a getWithAuth of an EXISTING item
//                    does NOT reach Unavailable the same way — a denied or unavailable
//                    prompt there always folds to AuthFailed (secureGetWithAuth's onDenied
//                    ignores the BiometricPrompt error code); only a SETUP exception can
//                    produce a different status there, and secureErrorStatus classifies
//                    only InvalidAlgorithmParameterException / IllegalStateException as
//                    Unavailable — everything else, for example a key invalidated by an
//                    enrolment change (KeyPermanentlyInvalidatedException), is Error.
//                    An auth-bound SET with no enrolled biometric returns Unavailable and
//                    stores nothing on BOTH shells (18.7, #396): Android's provisionKey
//                    refuses the key, and iOS checks enrolment before it builds the access
//                    control. With no biometric hardware each shell answers for itself.
//                    Pinned by BnSecureStorageTests' #396 tests and
//                    SecureStorageAndroidTest.auth_set_with_no_enrolled_biometric_is_unavailable.
//                    A refused set over an existing value leaves a later get at NotFound on
//                    both shells (an Android test pins it); Android keeps the old ciphertext
//                    blob in prefs, which apps cannot observe.
//   4 Error        — unexpected host error (a caught throw, a decrypt failure, malformed/oversize args)
//
// NotFound (1), AuthFailed (2), Unavailable (3) and Error (4) are all VALUES,
// never exceptions and never hangs. Out-of-range → Error.
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>The wire-mirrored outcome of a secure-storage op. The biometric-gate
/// detail (failed vs cancelled vs lockout) folds into <c>AuthFailed</c> —
/// a consumer wanting the finer grain uses <c>IBiometrics</c>. Every non-<c>Ok</c>
/// value is DATA — never an exception, never a hang; out-of-range maps to
/// <c>Error</c>. The numeric values are the ABI contract; do not reorder.</summary>
public enum SecureStorageStatus
{
    /// <summary>set/delete succeeded; a get FOUND the value (carried in the <c>{"value":…}</c> payload).</summary>
    Ok = 0,
    /// <summary>A get / getWithAuth of an absent key (no payload).</summary>
    NotFound = 1,
    /// <summary>The biometric gate on getWithAuth denied / failed / cancelled / locked out.</summary>
    AuthFailed = 2,
    /// <summary>No secure hardware, or the Keystore/Keychain is unusable. On Android this is
    /// the auth-bound <c>set</c> path refusing to provision a key when no biometric is
    /// enrolled — a <c>getWithAuth</c> of an existing item does not reach this status the
    /// same way; a denied or unavailable prompt there always resolves to
    /// <c>AuthFailed</c> instead. An auth-bound <c>set</c> with no enrolled biometric
    /// returns <c>Unavailable</c> and stores nothing on both shells (since 18.7, issue
    /// #396), pinned by <c>BnSecureStorageTests</c>' #396 tests and
    /// <c>SecureStorageAndroidTest.auth_set_with_no_enrolled_biometric_is_unavailable</c>.
    /// With no biometric hardware each shell answers for itself.</summary>
    Unavailable = 3,
    /// <summary>Unexpected host error (a caught throw, a decrypt failure, malformed/oversize args).</summary>
    Error = 4,
}

/// <summary>The terminal outcome of a secure <c>get</c> / <c>getWithAuth</c>: a
/// status and, only when <c>SecureStorageStatus.Ok</c>, the stored value.
/// Every other status carries a null value (the <see cref="GeolocationResult"/>
/// twin). The value crosses the intra-process C-ABI as a UTF-8 string in the flat
/// JSON <c>{"value":…}</c> payload — see the security note in
/// <c>docs/bridge-extension.md §(f).9</c>: the wire is trusted (encryption is at
/// rest, not on the wire); the POC's accepted hazard is the in-memory lifetime of
/// non-zeroable plaintext copies, a zeroable-buffer hardening pass being M10.
/// Binary secrets cross base64-encoded.</summary>
/// <param name="Status">The get outcome.</param>
/// <param name="Value">The stored value on <c>SecureStorageStatus.Ok</c>, else null.</param>
public readonly record struct SecretResult(SecureStorageStatus Status, string? Value)
{
    /// <summary>The soft cap on a secret value, enforced at the .NET boundary (an
    /// oversize value RETURNS a status — never crosses, never crashes). Secure
    /// storage is for secrets (tokens, keys), not blobs; a large value is a misuse,
    /// not a store. Recorded as a decision (§8).</summary>
    public const int MaxValueBytes = 8 * 1024;
}

// ─────────────────────────────────────────────────────────────────────────────
// Camera value types (Phase 9.3 — M9 DoD #5)
//
// CameraStatus is the WIRE-MIRRORED status: the host maps each platform's native
// outcome into it host-side, and .NET only ever sees the integer (+ the capture
// payload). The numeric values are the ABI contract — mirrored byte-identically by
// the Kotlin (HostCallOp) and Swift (BnHostCallOp) shells at Gates 2/3 (pinned like
// the callback struct). Do NOT reorder: the host passes these integers back across
// blazornative_host_call_complete — the SAME export geolocation/notifications/
// biometrics use, with NO struct grow and NO new export (the phase headline, made
// falsifiable by CameraAbiUnchangedTests).
//
//   0 Captured    — a photo was taken and written; the payload carries the path
//   1 Cancelled   — the user backed out of the camera UI (a NORMAL outcome)
//   2 Denied      — the OS refused camera access (a PERMISSION outcome; iOS)
//   3 Unavailable — no camera hardware / capture UI not available (the honest iOS-
//                    simulator result); also the read-only check's "no camera" answer
//   4 Error       — unexpected host error (a caught throw, a write/encode failure,
//                    malformed args)
//
// Cancellation (1), denial (2), unavailability (3) and error (4) are all VALUES,
// never exceptions and never hangs — the awaiting ValueTask always resolves. An
// out-of-range integer maps to Error (still data, never a throw). Note the split
// between Cancelled (the user chose not to shoot) and Denied (the OS refused access):
// the demo shows both distinctly.
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>The wire-mirrored outcome of a photo capture. Cancellation (1),
/// denial (2), unavailability (3) and error (4) are all VALUES — never an
/// exception, never a hang; out-of-range maps to <c>Error</c>. Note the
/// deliberate split between <c>Cancelled</c> (the user chose not to shoot)
/// and <c>Denied</c> (the OS refused access). The numeric values are the
/// ABI contract; do not reorder.</summary>
public enum CameraStatus
{
    /// <summary>A photo was taken and written; the payload carries its path.</summary>
    Captured = 0,
    /// <summary>The user backed out of the camera UI — a NORMAL outcome.</summary>
    Cancelled = 1,
    /// <summary>The OS refused camera access — a PERMISSION outcome (iOS).</summary>
    Denied = 2,
    /// <summary>No camera hardware / capture UI unavailable (the honest iOS-simulator
    /// result); also the read-only check's "no camera" answer.</summary>
    Unavailable = 3,
    /// <summary>Unexpected host error (a caught throw, a write/encode failure, malformed args).</summary>
    Error = 4,
}

/// <summary>The knobs the app sets so it controls the captured file's size. The
/// system camera app writes a full-resolution JPEG (often 4000×3000+, several MB);
/// the shell then downsamples it to <see cref="MaxDimension"/> on the long edge and
/// re-encodes at <see cref="Quality"/> before returning the path, so the file — and
/// the bitmap BnImage decodes from it — is bounded. A <c>0</c>
/// <see cref="MaxDimension"/> means "keep full resolution" (explicit opt-in to the
/// big file). Defaults: a ~2048 px long edge and JPEG quality 85 (a couple hundred
/// KB for fidelity a phone screen cannot out-resolve).
/// <para>NOTE (issue #178): the EXPLICIT parameterless constructor below is
/// load-bearing. For a <c>record struct</c> whose primary-constructor parameters
/// are all optional, <c>new CaptureOptions()</c> binds to the implicit field-zeroing
/// struct constructor — NOT the primary constructor — so WITHOUT this explicit ctor
/// even <c>new CaptureOptions()</c> would yield <c>MaxDimension=0, Quality=0</c>
/// rather than the documented 2048/85. The explicit ctor chains to the primary
/// constructor so <c>new CaptureOptions()</c> genuinely carries the defaults.
/// <c>default(CaptureOptions)</c> still zero-initialises (the language guarantees a
/// zeroing parameterless value for every struct and no ctor can suppress it). At the
/// shell boundary only the zeroed <see cref="Quality"/> is treated as UNSET: a 0
/// quality maps to the default rather than the worst-possible encode. A zeroed
/// <see cref="MaxDimension"/> keeps its documented meaning and captures at FULL
/// resolution, so <c>default(CaptureOptions)</c> gives the big file the 2048 px
/// default exists to avoid; use <c>new CaptureOptions()</c> for the defaults.</para></summary>
/// <param name="MaxDimension">Long-edge cap in pixels for the downscale; 0 keeps full
/// resolution. Default 2048.</param>
/// <param name="Quality">JPEG quality 1–100 for the re-encode. Default 85.</param>
public readonly record struct CaptureOptions(int MaxDimension = 2048, int Quality = 85)
{
    /// <summary>The documented defaults (2048 px long edge, JPEG quality 85). Present
    /// because a record struct's primary-constructor defaults do NOT apply to
    /// <c>new CaptureOptions()</c> — that binds to the field-zeroing struct ctor — so
    /// this explicit ctor chains to the primary constructor to make them real (#178).
    /// The literals must match the primary-constructor defaults above.</summary>
    public CaptureOptions() : this(MaxDimension: 2048, Quality: 85) { }
}

/// <summary>The terminal outcome of a <see cref="IMobileBridge.CapturePhotoAsync"/>
/// call: a status and, only when <c>CameraStatus.Captured</c>, the captured
/// file's <c>file://</c> path and its FINAL (post-downscale) dimensions + size. Every
/// other status carries a null path and zeros (the <see cref="GeolocationResult"/> /
/// <see cref="SecretResult"/> twin). The path points into the app's PRIVATE cache
/// (Android <c>getCacheDir()</c> / iOS <c>NSTemporaryDirectory()</c>) — not
/// world-readable, not external storage; the exposure is a location, not the image's
/// content, and the bytes never enter managed memory as a marshalled string (they
/// stay in the file the OS wrote — a benefit of the file-path handoff over
/// bytes-inline). THE OWNERSHIP BOUNDARY: once the path crosses to .NET the APP OWNS
/// THE FILE — the façade does NOT auto-delete on return (the app may still be reading
/// it, or handing it to BnImage which decodes asynchronously); the shell prunes its
/// own capture subdir on each capture as a leak backstop. See
/// <c>docs/bridge-extension.md §(f).10</c>.</summary>
/// <param name="Status">The capture outcome.</param>
/// <param name="Path"><c>file://</c> path in the app cache; null unless <c>CameraStatus.Captured</c>.</param>
/// <param name="Width">Final (post-downscale) pixel width; 0 unless Captured.</param>
/// <param name="Height">Final (post-downscale) pixel height; 0 unless Captured.</param>
/// <param name="SizeBytes">Final file size in bytes; 0 unless Captured.</param>
public readonly record struct PhotoResult(
    CameraStatus Status,
    string? Path,
    int Width,
    int Height,
    long SizeBytes);
