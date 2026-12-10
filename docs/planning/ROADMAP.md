# BlazorNative — Roadmap

*Source of truth for milestone and phase state. Updated by project-orchestration sub-skills.*

## Milestones

> ### ⚠ The milestone tags `v1.0`–`v7.0` are RETIRED — and this is the place that says why
>
> **If `git checkout v6.0` fails for you, this note is the answer.**
>
> Every milestone below records the tag that closed it — *"tagged `v6.0`"* — and **each of
> those statements was true when it was written.** **Phase 8.6 (2026-07-17) retired the
> milestone-tag namespace**: `v<semver>` now belongs to release-please, which cuts
> `v0.1.0`-shaped tags for **package releases**, and **no `vN.0` will ever be cut
> again.** `v8.0` was **cancelled, not deferred** — M8's DoD #6 named it, M8 is complete
> without it, and the [M8 audit addendum](../plans/2026-07-17-milestone-8-audit-addendum.md)
> is where that is said out loud.
>
> **STATE, as of 2026-07-17 — stated precisely because the rest of this note is about
> their absence: ALL SEVEN TAGS (`v1.0`…`v7.0`) ARE GONE.** They were deleted on
> **2026-07-17** on the owner's go — `git push origin --delete v1.0 … v7.0`, plus the
> locals — as the **last step** of Phase 8.6's close. `git ls-remote --tags origin` returns
> **nothing**, and this repo now has **no tags at all** until release-please cuts the first
> `v0.1.0`. **That is why `git checkout v6.0` fails**, and it is the whole reason
> this note exists.
>
> **Two readers will now disagree about whether `v6.0` exists, and both are right:** a
> **fresh clone** does not have them; an **existing clone or fork keeps all seven forever**,
> because `git fetch --prune` does **not** delete tags without `--prune-tags`. So the
> failure this note answers is one that only *some* readers can see, which is exactly the
> kind that needs a written answer.
>
> **The chapter record is this file and the milestone audits — it always was.** The phase
> and audit documents in `docs/plans/` say *"tagged `vN.0`"* throughout and **are not
> rewritten**: they are **dated records**, and a record edited to agree with today is not a
> record. The tags were how the chapters were marked; the writing is what the chapters were.

> ### ⚠ The version is `0.x` — the `1.0.0-preview.N` scheme is RETIRED, and this note governs every mention of it below
>
> **Phase 8.7 (2026-07-17) moved the version from `1.0.0-preview.N` to pre-1.0 semver.**
> Entries below say *"Versioning verdict: `1.0.0-preview.1`"* and *"at `1.0.0-preview.1`,
> `fix:`/`feat:`/`feat!:` all produce `1.0.0-preview.2`"*. **Every one of those was true when
> it was written**, and — exactly as with the tags above — **they are not retrofitted.** This
> note is the answer instead.
>
> **What is true now**, measured against release-please 17.10.3's own strategy rather than
> reasoned: the first release is **`0.1.0`**, and from there `fix:` → `0.1.1`, `feat:` →
> `0.2.0`, `feat!:` → `0.2.0`. **The commit type moves the version again** — 8.6's *"the
> version is a counter"* was a property of the preview suffix, and the suffix is gone.
>
> **Nothing had ever been published when this changed** (0 releases, 0 release-triggered runs
> — verified at the time), which is the only reason it was free to do. **It is permanent at
> the first publish.** `docs/GITHUB-SETUP.md` carries the ladder and the graduation section.

### ✅ Milestone 1 — P0: Runtime Boots End-to-End  *(complete 2026-05-24, tagged `v1.0`)*

Toolchain produces a `.wasm` that loads under wasmtime with correct exports and a working cooperative scheduler. Renderer internal-API strategy decided. All 8 DoD criteria met — see [final audit](../plans/2026-05-24-milestone-1-final-audit.md).

Definition of done: see [MILESTONE.md](MILESTONE.md).

Phases:
- ✅ **Phase 1.1** — Renderer internal-API spike — *complete (2026-05-23)*
   - Verdict: `BlazorInterop.cs` isolation layer with `Bn*` ref-struct wrappers. Against Blazor 10, most render-tree members turned out to be public — `[UnsafeAccessor]` is only needed for `Renderer.DispatchEventAsync` (uses internal `EventFieldInfo`). See [design](../plans/2026-05-23-renderer-internal-api-design.md) + [implementation plan](../plans/2026-05-23-phase-1.1-implementation-plan.md).
   - Side effects: full retarget to .NET 10; `System.Reactive` → `ZeroAlloc.AsyncEvents`; `List<RenderPatch>` → `ZeroAlloc.Collections.PooledList`; smoke test (`FirstFrame_HasExpectedPatches`) passes; allocation budget test deferred to Milestone 4.
   - Discovered: .NET 10's `wasi-experimental` workload provides **Mono-AOT**, not NativeAOT, for `wasi-wasm`. Design's "Native AOT + WASI" framing was wrong; updated.
- ✅ **Phase 1.2** — WASI entry point + DI bootstrap — *complete (2026-05-24)*
   - Real `Main` in new `BlazorNative.WasiHost` project (architectural deviation from plan — Core stays a library; WasiHost is the executable composition root, breaks the would-be circular Core↔Renderer/Http dep). Builds DI graph via ZeroAlloc.Inject MS DI Extension mode, resolves IMobileBridge + NativeRenderer, exits 0. End-to-end verified by `tests/BlazorNative.Wasi.Tests/BootSmoke` which publishes for `wasi-wasm` + invokes the AOT'd `.wasm` under `wasmtime`.
   - Discoveries:
     - .NET 10 Mono-WASI **does not support async `Main`** — `Task.InternalWaitCore` throws `PlatformNotSupportedException`. The `await Task.Delay(1)` round-trip from MILESTONE DoD #5 was reframed; sync `Main` is the supported shape (matches `dotnet new wasiconsole` template).
     - wasi-experimental workload (manifest 10.0.108) pins to `wasi-sdk-25` specifically. Newer wasi-sdk versions are rejected.
     - `dotnet publish --output X` copies IL .dlls but NOT the AOT'd app `.wasm` — that lands at `bin/Release/.../wasi-wasm/AppBundle/<App>.wasm` always.
     - wasmtime needs `-Shttp` to enable wasi:http (Mono imports it via System.Net.Http transitively); `--dir=.` (not absolute) for ICU lookup.
   - See [design](../plans/2026-05-23-phase-1.2-design.md) + [implementation plan](../plans/2026-05-23-phase-1.2-implementation-plan.md).
- ✅ **Phase 1.3** — `[UnmanagedCallersOnly]` export verification — *complete (2026-05-24)*
   - Verified `blazornative_dispatch_event` appears in the AOT'd `.wasm` via direct byte-scan in `tests/BlazorNative.Wasi.Tests/ExportSmoke.cs`. No external tool required at test time.
   - Iteration findings: (a) `wasmtime --invoke` rejects core-module exports through the component-model layer wasi-experimental emits; (b) `wasm-tools print` works but produces ~10 MB output, piping deadlocks the test; (c) direct in-process byte scan settled cleanly.
   - **Critical fix uncovered:** `[UnmanagedCallersOnly]` alone wasn't enough of a trim root on Mono-AOT — `WasiBridge.DispatchEvent` got stripped completely (the string was absent from the 13 MB .wasm). Added `[DynamicDependency(All, typeof(WasiBridge))]` on `Program.Main` in `src/BlazorNative.WasiHost/WasiEntryPoint.cs`.
   - Also extracted `WasmtimeRunner` from `BootSmoke` for shared subprocess-invocation helpers.
   - See [design](../plans/2026-05-24-phase-1.3-design.md) + [implementation plan](../plans/2026-05-24-phase-1.3-implementation-plan.md).
- ✅ **Phase 1.4** — `DispatchEventAsync` signature fix — *complete (2026-05-24, work landed in Phase 1.1)*
   - `BlazorInterop.RefAccessors.DispatchEventAsync` (`src/BlazorNative.Renderer/BlazorInterop.cs:216-222`) declares `[UnsafeAccessor(Method)]` with `[UnsafeAccessorType("Microsoft.AspNetCore.Components.RenderTree.EventFieldInfo, Microsoft.AspNetCore.Components")]` for the internal `EventFieldInfo` parameter. Public helper `BlazorInterop.DispatchEventViaAccessor(renderer, handlerId, args)` passes `null` for `fieldInfo` (matches what we need for M1).
   - `NativeRenderer.DispatchUiEventAsync` (`src/BlazorNative.Renderer/NativeRenderer.cs:281-291`) calls the helper instead of the now-removed `WebEventData` shim.
   - `BlazorInterop.VerifyAccessors` (`BlazorInterop.cs:63-82`) probes the Blazor side at type-load — if `Renderer.DispatchEventAsync(ulong, EventFieldInfo?, EventArgs)` is renamed or its signature drifts, `BlazorVersionMismatchException` fires with the offending member named.
   - Formally closed out during Phase 1.4; no new code or test required.
- ✅ **Phase 1.5** — Analyzer scoping + DoD wording cleanup — *complete (2026-05-24)*
   - `BlazorNative.Analyzers` wired as `<ProjectReference OutputItemType="Analyzer">` from `BlazorNative.WasiHost` only — Core / Renderer / Http / DevHost / tests don't reference it, so analyzer-graph scoping satisfies DoD #7 without per-folder `.editorconfig` suppression. Verified: 0 BN0001-BN0013 warnings on full-solution build.
   - DoD wording housekeeping flagged by the 2026-05-24 mid-milestone audit: #1c (`BlazorNative.Core.wasm` → `BlazorNative.WasiHost.wasm` + drop pre-AOT launcher-script references), #3 (`src/BlazorNative.Core/WasiEntryPoint.cs` + ".NET 9 cooperative scheduler" → `src/BlazorNative.WasiHost/WasiEntryPoint.cs` + ".NET 10 Mono-WASI sync `Main`"), #4 (`wasm-tools dump | grep` → in-process byte-scan + note the `[DynamicDependency]` trim-root requirement), #7 (refined to project-graph scoping).
   - Suppressed RS2008 on the Analyzers csproj (release-tracking files are P3 work alongside the analyzer test harness).

---

### ✅ Milestone 2 — P1: First End-to-End Demo on Android  *(complete 2026-05-28, tagged `v2.0`)*

8 phases (2.0 — 2.7) + Phase 2.8 close-out shipped. Same `.wasm` boots
identically in three runtimes (wasmtime CLI, JVM JNA, Android JNA);
HelloComponent renders as native Android widgets via the Kotlin shell.
Audit verdict: PASS WITH PIVOTS (7/8 DoD PASS, #4 PIVOTED per Phase 2.3).
See [final audit](../plans/2026-05-27-milestone-2-final-audit.md).

Render a Blazor component as native Android widgets via a Kotlin shell that embeds Wasmtime and loads our WASI module. Full goal + 8-point DoD: [MILESTONE.md](MILESTONE.md).

Maps to BACKLOG.md "P1 — First end-to-end demo", plus the Mono-WASI async-trap remediation carried over from M1.

Phases:
- ✅ **Phase 2.0** — Mono-WASI async-trap remediation — *complete (2026-05-25)*
   - `IMobileBridge.NativeEvents` changed from `event AsyncEvent<NativeEvent>` to `event Action<NativeEvent>`. `WasiBridge.DispatchEvent` split into `[UnmanagedCallersOnly] DispatchEventNative` (the export) + `internal static DispatchEventCore` (managed-callable, used by both the export and `Main`'s self-test). Multicast via `GetInvocationList()` + per-handler try/catch so one subscriber's exception doesn't strand siblings.
   - New analyzer rule `BN0014` (error severity) flags async lambdas / async-method registrations against `IMobileBridge.NativeEvents` at compile time — closes the `async void` footgun that `Action<T>` alone permits.
   - End-to-end verified by new `[BOOT] event-ok fired=True name=self-test` marker emitted from `Main`'s self-test, asserted by `BootSmoke`. The trap is structurally absent from the call chain — no `Task` / `ValueTask` / `Wait` from `DispatchEventNative` → `DispatchEventCore` → subscriber.
   - New `tests/BlazorNative.Analyzers.Tests/` project establishes the analyzer-test infrastructure (BACKLOG P3 follow-up can drop in BN0001-BN0013 tests alongside).
   - 11 commits + atomic Tasks 1-3 bundle. See [design](../plans/2026-05-25-phase-2.0-design.md) + [implementation plan](../plans/2026-05-25-phase-2.0-implementation-plan.md).
   - **2026-05-25 follow-ups landed:** xUnit Collection for WasiBridge.Current singleton safety; DevHostBridge multicast-symmetry test; BN0014 async-method-reference test; payload in [BOOT] event-ok marker; trim-root doc comment on DispatchEventCore; stale DispatchEvent → DispatchEventNative doc renames. Final test count: 12 passed, 2 skipped.
- ✅ **Phase 2.1** — JVM desktop hosts `.wasm` via libwasmtime + JNA — *complete (2026-05-26)*
   - **GREEN CHECKPOINT met:** JNA loads `vendor/wasmtime/wasmtime.dll` (cargo-built from `bytecodealliance/wasmtime` v45.0.0 source, ~31 MB) into the JVM in-process, hosts `BlazorNative.WasiHost.wasm` as a wasmtime component, invokes the `wasi:cli/run` export, captures stdout via `wasi_config_set_stdout_file`, and `BootSmokeTest` asserts all 4 `[BOOT]` markers (parity with `.NET`-side `BootSmoke.cs`). Cross-validates the .wasm boots identically in subprocess `wasmtime` CLI and in-process JNA-bound `libwasmtime`. Strategy G (RN-Hermes pattern) validated on desktop JVM. Phase 2.2 ports to Android by cross-compiling `libwasmtime.so` for android-arm64 + adding the Android Gradle plugin; the Kotlin/JNA layer ships unchanged.
   - **Phase 2.1.0 format-pivot spike was a NO-OP** (committed `16a8e5f`). The original brainstorm premise that we needed to strip `wasi:http/types` was based on Phase 1.3 observations conflating wasmtime CLI's `-Shttp` flag with actual component imports. Baseline WIT capture (`docs/plans/2026-05-26-phase-2.1.0-baseline-wit.txt`) showed `wasi:http` was already absent. Additionally, Mono-AOT's trimmer stripped the unused `[DllImport("mobile_bridge")]` declarations in `WasiBridge.Native` (nothing in the reachable graph from `Main` calls any `shell_*` extern). The .wasm's actual import surface is just standard `wasi:*` interfaces, which wasmtime satisfies natively via `wasmtime_component_linker_add_wasip2` + `wasmtime_context_set_wasi`. **Carryover question for Phase 2.3:** when reviving `mobile_bridge` imports, choose between (a) `[DynamicDependency(All, typeof(Native))]` to root the externs, or (b) migrate to `wit-bindgen`-generated typed bindings. See `docs/plans/2026-05-26-phase-2.1.0-spike-conclusion.md`.
   - **Toolchain hardening landed mid-phase:** `setup.ps1` extended with sections for wasm-tools (cargo install), CMake (winget — wasmtime-c-api build.rs prereq), Temurin JDK 21 (winget — Gradle 8.x daemon needs JDK 8-23, JDK 25 on box was too new), and libwasmtime cargo build (clone + cargo build wasmtime-c-api + copy to `vendor/wasmtime/`). `vendor/`, `.gradle/`, `build/` added to `.gitignore`.
   - **New `src/BlazorNative.Jni/` Kotlin/Gradle module:**
     - `build.gradle.kts` — Kotlin 2.0.21 + JNA 5.14 + JUnit 5.11.3 + `jvmToolchain(21)`. `systemProperty` wiring for `wasm.path` and `jna.library.path`.
     - `WasmtimeBindings.kt` — JNA `Library` interface with the C-API surface used by Phase 2.1: engine / config / store / context / component / linker / instance / func / WASI config / error / trap / wasm_byte_vec helpers. JNA `Structure` wrappers for `ComponentInstance` and `ComponentFunc` (16-byte value types, NOT opaque pointers — important finding, the plan's spec was wrong).
     - `WasiHost.kt` — high-level façade: `loadAndRun(wasmPath: Path): String`. Engine + config(component-model=on) + store + WASI config(preopen_dir=AppBundleDir, argv=["BlazorNative.WasiHost.wasm"], stdout=tempfile) + component_new + linker_new + linker_add_wasip2 + linker.instantiate(store, component) + get_export_index for `wasi:cli/run@0.2.0`/`run` + func_call. Cleanup at the end.
     - `WasmtimeException.kt` + `WasmName.kt` — error marshaling helpers.
     - `BootSmokeTest.kt` — single JUnit 5 test asserting the 4 `[BOOT]` markers.
   - **C-API symbol-name corrections vs plan spec** (discovered via dumpbin + reading `vendor/wasmtime-src/crates/c-api/include/wasmtime/component/*.h`):
     - `wasmtime_config_new` is actually `wasm_config_new` (upstream wasm-c-api prefix).
     - `wasm_name_delete` doesn't exist; `wasm_byte_vec_delete` is the right call.
     - `wasmtime_component_instantiate` is actually `wasmtime_component_linker_instantiate` (signature is `(linker, context, component, instance_out) → error*`).
     - `wasmtime_component_instance_get_func` takes an `export_index` (opaque), not a name string — two-step lookup via `wasmtime_component_get_export_index`.
     - `wasmtime_component_func_call` has no trap out-param; traps come back as `wasmtime_error_t*`.
     - `wasmtime_component_linker_add_wasip2(linker)` is the canonical way to satisfy all standard `wasi:*` imports.
   - **Test count after Phase 2.1:** `.NET` test suite unchanged (12 passed, 2 skipped). Kotlin/JNA side adds 4 new tests (`EngineLifecycleTest`, `ComponentLoadTest`, `LinkerLifecycleTest`, `BootSmokeTest` — all green).
   - Commits: `252ee02`, `3ccc927`, `16a8e5f`, `685632b`, `3d0246b`, `172fba8`, `991c2ac`, `3651543`, `de77f23`, `ff4d7c7`, `0b4ca93`. See [design](../plans/2026-05-26-phase-2.1-design.md) + [implementation plan](../plans/2026-05-26-phase-2.1-implementation-plan.md) + [spike conclusion](../plans/2026-05-26-phase-2.1.0-spike-conclusion.md).
- ✅ **Phase 2.2** — Android port: cross-compile libwasmtime + Android Gradle scaffold — *complete (2026-05-26)*
   - **GREEN CHECKPOINT met:** `./gradlew connectedAndroidTest` → `BootSmokeAndroidTest > boots_and_emits_markers_on_android PASSED` on `blazornative-pixel6-x86_64` AVD. The same `.wasm` boots identically in three runtimes — wasmtime CLI subprocess (.NET-side `BootSmoke`), JVM in-process JNA (Phase 2.1's `BootSmokeTest`), AND Android in-process JNA. Three-way cross-validation complete.
   - **Toolchain:** `setup.ps1` sections 7 + 8c extended. NDK 26.3.11579264 + `system-images;android-34;google_apis;x86_64` + emulator + AVD `blazornative-pixel6-x86_64` installed via sdkmanager + avdmanager. `cargo-ndk` wrapper + Rust targets `aarch64-linux-android` + `x86_64-linux-android` added. `libwasmtime` cross-compiled for both ABIs into `vendor/wasmtime/jniLibs/` (arm64-v8a: 36 MB, x86_64: 39 MB). Three fixes landed during execution: JAVA_HOME=JDK21 before sdkmanager invocations (Java 8 was first on PATH → UnsupportedClassVersionError); idempotent 7a cleanup of stale `cmdline-tools/latest` (partial-install recovery); both prereq winget installs (CMake, JDK 21) for cargo + Gradle.
   - **Module restructure:** existing `src/BlazorNative.Jni/` extended with Android Gradle Plugin 8.7.3 + `kotlin("android") 2.0.21`. Shared Kotlin sources under `src/main/kotlin/` literal-reused across JVM tests and Android shell. New `androidMain/` source set (MainActivity, manifest, layout, assets, jniLibs). New `androidTest/` source set (BootSmokeAndroidTest). JNA scoped per-classpath: `:aar` on `implementation` (APK runtime, bundles `libjnidispatch.so` for both ABIs), `:jar` on `testImplementation` (JVM unit tests, bundles desktop dispatch). Packaging block excludes duplicate META-INF license files; `gradle.properties` enables `android.useAndroidX=true`.
   - **WasiHost.kt refactored:** primary signature now `(ByteArray, File)` (Android uses `assets + cacheDir`); legacy `(Path)` overload preserved as a thin delegate (JVM `BootSmokeTest` unchanged).
   - **Gradle automation:** `copyWasm` + `copyJniLibs` tasks wired to `preBuild` — APK always contains latest `.wasm` + `libwasmtime.so`. Both tasks fail-fast with actionable messages if source files missing. `.gitignore` extended to exclude the derived destinations.
   - **MainActivity:** green-on-black console-style ScrollView + TextView. Loads .wasm from assets on background thread, calls `WasiHost.loadAndRun(bytes, cacheDir)`, emits captured stdout to logcat (`Log.i("BlazorNative", ...)` per line) AND displays in the TextView. Catches throwables → `FAIL: ...` for diagnosis.
   - **One known issue documented as Phase 2.2b carryover:** `wasmtime_component_linker_delete` triggers SIGABRT (Scudo "corrupted chunk header") on Android's hardened allocator. The wasm execution completes BEFORE the crash — all 4 `[BOOT]` markers ARE captured to the stdout file. Workaround: skip the cleanup deletes (process-scoped leak, bounded to one test/app launch — acceptable for POC GREEN CHECKPOINT). Root-cause investigation deferred to BACKLOG.
   - **Test count after Phase 2.2:** `.NET` suite still 12 passed / 2 skipped (no change). JVM-side Kotlin tests still 4 passed (Phase 2.1's unchanged). Android-side: 1 new instrumented test (`BootSmokeAndroidTest`).
   - Commits: `3a2c807`, `1ef3e67`, `f15c48a`, `77173c3`, `3ccb4b1`, `7cbb4bc`, `58eb30f`, `8a24939`, `df5d0ac`, `c04d689`. Strategy G (RN-Hermes pattern) validated end-to-end: portable .wasm artifact + per-platform native libwasmtime + shared JNA bindings layer + thin per-platform Activity shell. See [design](../plans/2026-05-26-phase-2.2-design.md) + [implementation plan](../plans/2026-05-26-phase-2.2-implementation-plan.md).
- ✅ **Phase 2.3** — `mobile_bridge` revival via env-var bridge (`shell-platform-info`) — *complete (2026-05-26)*
   - **GREEN across all three runtimes:** the same `.wasm` emits `[BOOT] bridge-ok platform-info=<json>` with a host-supplied payload via wasmtime CLI subprocess (.NET-side `BootSmoke`), JVM in-process JNA (`BootSmokeTest`), AND Android in-process JNA (`BootSmokeAndroidTest`). Marker payload differs per host (Defaults stub vs Android `Build.*` vs CLI literal), proving real round-trip vs constant baked into .wasm. Sentinel-based `BridgePlatformInfoTest` further verifies the host's lambda actually fires.
   - **Design pivoted mid-execution** (`docs/plans/2026-05-26-phase-2.3-design-revision.md`, commit `e2975b7`). Original design called for WIT-typed imports via `wasmtime_component_linker_define_func`; Task 2's spike (commit `3aa83c9`) found **three wasi-experimental SDK gaps** that block custom WIT imports from materializing in the .wasm (custom `_WasmPInvokeModules`, `allow-undefined` linker arg, missing `wit-component` MSBuild bridge). Pivoted to env-var bridge over standard `wasi:cli/environment` — zero SDK gaps, ships today.
   - **Architecture:** host calls `MobileBridgeHandlers.platformInfo()` once during `WasiHost.loadAndRun` setup, passes the result via `wasi_config_set_env(wasiConfig, "BLAZOR_PLATFORM_INFO", json)` before `wasmtime_context_set_wasi`. `.NET` reads via `Environment.GetEnvironmentVariable("BLAZOR_PLATFORM_INFO")` which Mono-WASI implements through the standard `wasi:cli/environment.get-environment` surface that wasi-experimental's component-adapter pre-includes.
   - **Files touched:** `mobile_bridge.wit` (documentation-only); `IMobileBridge.cs` (+ sync `PlatformInfo` getter); `WasiBridge.cs` (delete `Native` class — 7 dead [DllImport]s gone; `PlatformInfo` reads env var); `DevHostBridge.cs` (+ matching `PlatformInfo`); `WasiEntryPoint.cs` (+ bridge-ok marker emission); `MobileBridgeHost.kt` (new; data class + Defaults); `WasmtimeBindings.kt` (+ `wasi_config_set_env` binding, 1 line); `WasiHost.kt` (accepts `MobileBridgeHandlers`); `AndroidPlatformInfo.kt` (new; real `Build.*` JSON); `MainActivity.kt` (passes AndroidPlatformInfo); test files (5 new/modified); `WasmtimeRunner.cs` (refactor to `ArgumentList` for JSON-containing args).
   - **Trade-offs accepted:** one-way (host → .NET), init-time only — correct semantics for platform-info, insufficient for dynamic runtime event callbacks. Phase 2.5+ revisits with export-based pattern when UI events need it.
   - **Test count after Phase 2.3:** `.NET` suite **12 passed**, 2 skipped, 0 failed (no regression; the bridge-ok marker is now part of `BootSmoke.cs`); JVM `./gradlew testDebugUnitTest` → **5 passed** (4 existing + `BridgePlatformInfoTest`); Android instrumented → **1 passed** (`BootSmokeAndroidTest` with new bridge-ok assertion).
   - 9 commits: `25efdb2`, `3aa83c9`, `e2975b7`, `aada6bf`, `83774e9`, `c18641e`, `98b3134`, ... See [design](../plans/2026-05-26-phase-2.3-design.md) + [revision](../plans/2026-05-26-phase-2.3-design-revision.md) + [implementation plan](../plans/2026-05-26-phase-2.3-implementation-plan.md).
- ✅ **Phase 2.4** — Render-frame consumer (WASM-side dispatch + Android-side parse) — *complete (2026-05-27)*
   - **Three-way GREEN with one observed flake (5/6 successive Android runs pass).** Same `.wasm` mounts the `_BridgeFrameSelfTest` sentinel in `Main`, emits one `[FRAME] {json}` line via sync `Console.WriteLine`; host parses by line-prefix, deserializes via `kotlinx.serialization` sealed `RenderPatch` hierarchy keyed on `op` discriminator; `handlers.onFrame` fires with the parsed frame. **Wasmtime CLI subprocess (.NET-side `BootSmoke` + `FrameSelfTestParsesAsRenderFrame`): PASS.** **JVM in-process JNA (`BootSmokeTest` + `FrameDispatchTest`): PASS.** **Android in-process JNA (`BootSmokeAndroidTest`): PASS (1/6 historical flake).** Task 14's initial Android run hit a non-deterministic `panic_bounds_check` in `wasmtime::Func::call → post_return_impl → export_lifted_function`; subsequent 5 runs (including dedicated Phase 2.4b reproducibility investigation) all PASS. Same family as Phase 2.2's intermittent Scudo-allocator issues — Android-x86_64-emulator-specific, low rate, root cause untraced (no actionable reproduction). Documented as Phase 2.4b watch item; not blocking.
   - **Sync mount API:** new `NativeRenderer.Mount<T>` calls `InstantiateComponent + AssignRootComponentId + RenderRootComponentAsync` directly (bypasses `MountAsync`'s async wrapper), inspects the inner Task's `IsCompletedSuccessfully`. No `.GetAwaiter().GetResult()` anywhere. **Three cascading Mono-WASI defects discovered in Task 4 investigation:** (a) `Dispatcher.CreateDefault()` is not inline-only on Mono-WASI even when work completes synchronously — replaced with a private `InlineDispatcher` that runs work directly on the calling thread; (b) `async`/`await` inside `MountAsync`'s lambda re-queues continuations even with an inline dispatcher — simplified to `() => AddComponentAsync(...)`; (c) `default(ParameterView)` throws NRE in `ComponentState.SupplyCombinedParameters` on Mono-WASI AOT (silently swallowed by `HandleException`, masquerading as "mount succeeded but nothing rendered") — `Mount<T>()` parameterless overload explicitly passes `ParameterView.Empty`. Plus AOT-trimming requirement: `[DynamicDependency(All, typeof(_BridgeFrameSelfTest))]` on Main keeps the component's ctor alive. All four findings documented in code comments.
   - **`DispatchFrame` is sync** — replaces the dead `DispatchFrameAsync` which awaited `_bridge.WriteStorageAsync` + `_bridge.FetchAsync` (both `NotImplementedException` stubs). Three lines, no bridge surface used. The now-unused `IMobileBridge` ctor dependency was dropped from `NativeRenderer` in a follow-up cleanup commit.
   - **Streaming spike: PASS at Rung 1** (tee'd stdout via `wasi_config_set_stdout_file`). Spike validated that the wasm's `Console.WriteLine` flushes line-by-line, observable from a 10ms background poller, with ≤15ms host-visible latency. Phase 2.5+ can build streaming on this primitive without inventing new transport. Full investigation in [`docs/plans/2026-05-27-phase-2.4-streaming-paths.md`](../plans/2026-05-27-phase-2.4-streaming-paths.md).
   - **Test counts:** `.NET` 12 + MountSyncTests (2) + Task-4-followup MountSyncTests (2) + FrameSelfTestParsesAsRenderFrame (1) = **17 passed / 2 skipped / 0 failed**; JVM 5 + RenderFrameSerializationTest (1) + FrameStreamParserTest (3) + FrameDispatchTest (1) + StreamingSpike_Rung1Test (1) = **11 passed**; Android instrumented 1 FAIL (the wasmtime regression above — to be unblocked via Phase 2.4b).
   - **Carryover items for future phases:**
     - **Phase 2.4b — Android wasmtime regression investigation.** Wasmtime v45 `post_return_impl` bounds-check on Android x86_64 after Phase 2.4's larger reachable IL surface. Try wasmtime v46+ upgrade, cargo cross-build flag review, or open upstream issue.
     - **Task 2 follow-up — `Mount<T>` faulted-task masking.** If `MountAsync` faults synchronously (constructor throws, etc.), `IsCompletedSuccessfully==false` → current diagnostic masks the real exception. Cheap fix: `if (task.IsFaulted) task.GetAwaiter().GetResult(); // rethrow original` before the generic check.
     - **Task 7 follow-ups.** `NativeUiEvent` is defined in `.NET` `PatchProtocol.cs` (lines 109-113) but not yet mirrored on the Kotlin side — needed when Phase 2.5+ wires native gesture events back to `.NET`. Also: `RenderFrame` serialization is currently read-only on the Kotlin side; future Phase 3+ symmetric round-trip + golden fixtures could lock the contract from both ends.
     - **Task 15 finding — BN0004 analyzer.** The `WasiThreadingAnalyzer` (BN0004) flags `Thread.Sleep` as forbidden, but the streaming-spike code path requires it (Mono-WASI's `Task.Delay` throws PNSE). Suppressed via pragma with explanatory comment in `WasiEntryPoint.cs`; consider adding a `// WASI: blocking-sleep-acceptable` opt-in annotation pattern instead.
   - **19 commits.** Task 1: `6f7500f`. Task 2: `b9d7dd0`. Task 3 + follow-ups: `ee514d6`, `9a43460`, `d238ee1`. Task 4 + fix + follow-ups: `3d8db4e`, `f58b16f`, `26d3274`. Task 5: `70bd5e5`. Task 6: `dc36715`. Task 7: `708f58d`. Task 8: `172241b`. Task 9: `9ae7c6f`. Task 10: `e94043b`. Task 11: `eb6bc6e`. Task 12: `561ca41`. Task 13: `ac9d3e1`. Task 14 marker: `11f352f`. Task 15: `2f0e497`. See [design](../plans/2026-05-26-phase-2.4-design.md) + [implementation plan](../plans/2026-05-26-phase-2.4-implementation-plan.md) + [streaming-paths](../plans/2026-05-27-phase-2.4-streaming-paths.md).
- 👁 **Phase 2.4b** — Android wasmtime flake watch — *low-priority, no scheduled work* *(2026-05-27)*
   - Original framing as "Phase 2.4 regression that needs fixing" was wrong — the failure was a 1/6 non-deterministic flake, not a deterministic regression. Phase 2.4b investigation re-ran `connectedAndroidTest` 5 times after the initial Task 14 failure; all 5 passed cleanly. No actionable reproduction → no root cause to fix → no fix to ship. **Action:** keep watching for recurrence in CI / future runs. Same family as Phase 2.2's intermittent Scudo-allocator issues. If recurrence rate rises (e.g., >10% on CI), revisit with: (a) wasmtime v46+ upgrade + re-cross-compile via `cargo ndk`; (b) JNA Structure clear/init audit on the call path; (c) minimal-repro for upstream wasmtime issue.
- ✅ **Phase 2.5** — Native widget mapper (`NodeType` → Android widgets) — *complete (2026-05-27)*
   - **Three-way GREEN with widgets on screen.** Sentinel `_BridgeFrameSelfTest` mounted in `Main` now renders as a real Android `TextView("frame-self-test")` inside a vertical `LinearLayout`, inside the `widget_root` FrameLayout in MainActivity's split-screen layout. New `WidgetMapperTest` instrumented test launches MainActivity via `ActivityScenario`, polls the widget tree, and asserts the structure (1 LinearLayout containing 1 TextView with the expected text). `BootSmokeAndroidTest` continues to assert the [FRAME] marker round-trip via captured stdout. Full pipeline validated end-to-end: .NET `DispatchFrame → [FRAME] stdout → FrameStreamParser → handlers.onFrame → WidgetMapper.apply → mainHandler.post → View mutations`.
   - **Architecture:** `WidgetMapper` — single class with `when (patch)` switch over 4 active patch types (CreateNode, ReplaceText, RemoveNode, CommitFrame). 5 deferred types (UpdateProp/SetStyle/AttachEvent/DetachEvent/AppendChild) stubbed with `Log.w` "TODO Phase 3+". Caller-thread-agnostic; collects patches per frame and atomically posts the batch to the main looper on CommitFrame. All 7 NodeTypes from DoD #6 wired in the create switch (view/text/button/input/image/scroll/picker) plus an `else → TextView` fallback for unknown types; only view+text exercised by the sentinel today.
   - **.NET-side fix (Task 1):** `NativeRenderer.ProcessFrame` now populates `CreateNodePatch.ParentId` for child elements/text — without it, the mapper would have attached every node to the widget root (TextView as sibling of LinearLayout instead of inside it). 5-line change; backward-compatible (existing renderer tests pass unchanged since `ParentId` already defaulted to `null`). **Known follow-up (Task 1 review finding):** the `PrependFrame` arm in `ProcessRenderTreeDiff` currently passes `parentNodeId: null`, which is correct for root-component PrependFrames but wrong for nested-component re-renders (each child component's diff arrives as a separate `BnRenderTreeDiff` and the root of *that* subtree should attach to the parent component's view, not to the host root). Track for Phase 3+/M3 when multi-component support lands.
   - **MainActivity layout:** split-screen 60/40. Top `FrameLayout(@+id/widget_root)` (white background) hosts the rendered widgets. Bottom keeps the green-on-black console `ScrollView+TextView(@+id/markers)` so BOOT/FRAME markers remain visible for diagnostics. Phase 2.7's audit can decide whether to drop the console for the polished demo.
   - **Task 7 deviation from plan:** `WidgetMapperTest` polling deadline extended from spec'd 10s to **60s** (with 250ms sleep interval). Justified: cold wasmtime JIT + Mono AOT init of the 14 MB .wasm on the AVD x86_64 measured ~36s in logcat. The poller exits as soon as `widget_root.childCount > 0`, so the extended deadline only affects fail-detection latency, not the happy path. Documented in the test's KDoc.
   - **Test counts:** `.NET` unchanged at **17 passed / 2 skipped** (the new assertion extends `FrameSelfTestParsesAsRenderFrame`, no new test file). JVM unchanged at **11 passed** (mapper is `androidMain`-only). Android +1 instrumented test: **2 passed** total (BootSmokeAndroidTest + WidgetMapperTest). One Phase 2.4b flake-pattern wasmtime crash recurred during Task 7 execution; passed cleanly on retry. The 1-in-N flake remains a known Android-x86_64 wasmtime characteristic; not Phase 2.5-specific.
   - **Carryover items:**
     - 5 deferred patch types (UpdateProp, SetStyle, AttachEvent, DetachEvent, AppendChild) — Phase 3+ when the M3 component library needs them.
     - 5 unexercised NodeTypes (button, input, image, scroll, picker) — wired in the switch, tests land as real components use them.
     - Event flow (host→.NET button click) — Phase 2.6+/M3 separately.
     - Nested-component `PrependFrame` parenting (Task 1 review finding) — Phase 3+.
   - **9 commits.** Task 1: `9e805bb`. Task 2: `d3c0bc3`. Task 3: `e1b0eef`. Task 4: `fbbae93`. Task 5: `ffd236d`. Task 6: `9e801a1`. Task 7: `e56eb6c`. Task 8 GREEN marker: `65e200a`. Task 9: this update. See [design](../plans/2026-05-27-phase-2.5-design.md) + [implementation plan](../plans/2026-05-27-phase-2.5-implementation-plan.md).
- ✅ **Phase 2.6** — Widget mapper completeness — *complete (2026-05-27)*
   - **Three-way GREEN.** 14 new instrumented tests pass on the AVD: 5 NodeType coverage tests (button, input, image, scroll, picker), 4 UpdateProp tests (placeholder happy/wrong-widget + enabled true/null-defaults-true), 5 SetStyle tests (backgroundColor + fontSize numeric + fontSize sp-suffix + padding all-4-sides + unknown-property no-op). `.NET` unchanged at 17/2; JVM unchanged at 11 (mapper is androidMain); Android **16 passed** (2 existing + 14 new).
   - **`UpdateProp` handler:** `placeholder` (EditText.hint, log-ignore on wrong widget), `enabled` (View.isEnabled, `null` value defaults to `true` matching HTML's absence-means-enabled semantics). Unknown property names + unknown nodeIds log-and-ignore without crashing.
   - **`SetStyle` handler:** `backgroundColor` (Color.parseColor accepts `#RGB` / `#RRGGBB` / `#AARRGGBB` / named colors), `fontSize` (TextView only, sp units, suffix-strips `sp`/`dp`/`px`), `padding` (any View, dp→px via `TypedValue.applyDimension`, all 4 sides equal). Helper functions `parseColorOrNull` / `parseFloatOrNull` for safe coercion.
   - **Test infrastructure:** synthetic frame fixtures via `InstrumentationRegistry.runOnMainSync` + `waitForIdleSync` for ~1s tests (vs. Phase 2.5 WidgetMapperTest's ~36s cold-boot pattern). The mapper's `Handler(Looper.getMainLooper()).post` batch dispatch still happens, but is drained by `waitForIdleSync` before assertions read the view tree. Helper duplicated across 3 test files (~18 lines each); hoist to a shared `WidgetMapperTestHelpers.kt` only when a 4th file lands.
   - **Out of scope** (genuine M3 work, see M3 inheritance section below): AttachEvent/DetachEvent (bidirectional event flow), AppendChild (not emitted), nested-component PrependFrame parenting, per-side padding, ImageView `src` URI handling, Spinner/EditText `value` semantics, color names beyond `Color.parseColor` builtins, style-shorthand parsing.
   - **Operational notes from execution:** one Phase 2.4b wasmtime flake recurred during the Android sweep (`BootSmokeAndroidTest` "Process crashed"); passed cleanly on first re-run. One MSBuild ILLink task-host hang on the Wasi project; resolved by `dotnet build-server shutdown` + republish (same pattern as Phase 2.4 Task 6 / Phase 2.5 Task 8 — known flake of this dev environment).
   - **5 commits.** Task 1: `4c5da6e`. Task 2: `28aae97`. Task 3: `390087c`. Task 4 GREEN marker: `5ab2285`. Task 5: this update. See [design](../plans/2026-05-27-phase-2.6-design.md) + [implementation plan](../plans/2026-05-27-phase-2.6-implementation-plan.md).
- ✅ **Phase 2.7** — Renderer hardening (Bugs A + B fix, spike graduation) — *complete (2026-05-27)*
   - **Three-way GREEN.** `.NET` 23 passed / 2 skipped (Renderer 16/2 = 10 original + 5 spike probes + 1 BugA regression); JVM 11 (unchanged); Android 16 (unchanged).
   - **Original "BlazorNativeHostElement stub" framing rejected.** Phase 2.7 was speculatively scoped before Phase 2.4-2.6 proved that `AssignRootComponentId`-based mounting is sufficient. The Phase 2.7 host-element investigation spike (doc: [`docs/plans/2026-05-27-phase-2.7-host-element-spike.md`](../plans/2026-05-27-phase-2.7-host-element-spike.md)) ran 5 probes covering parameters, events, nested components, `[Inject]` DI, and `CascadingValue` — all PASS with the current renderer. **No host element abstraction needed; no AngleSharp dependency added.** The spike surfaced two real renderer bugs instead, which became Phase 2.7's actual scope.
   - **Bug A fix** (`NativeRenderer.MountAsync<T>` no-args overload threads `ParameterView.Empty` explicitly): Phase 2.4 Task 4's sync `Mount<T>` fix was incomplete — the async variant still defaulted to `default(ParameterView)` which silently NREs in Blazor's `ParameterView.GetEnumerator` (swallowed by `HandleException`, masquerading as "mount succeeded but no frame fired"). Also fires on the .NET host CLR — recontextualizes the Phase 2.4 finding as a Blazor framework API misuse, not a Mono-WASI-specific defect.
   - **Bug B fix** (`NativeRenderer.ProcessFrame` handles `Component` frames): the subtree iteration now explicitly skips `Component` frames' `ComponentSubtreeLength`, preventing the component's child `Attribute` frames (carrying parameter values like `Label="A"`) from being mis-attributed to the parent `Element` as `UpdatePropPatch`es on the wrong nodeId. Visible output was already correct (children render via their own `ComponentRenderTreeDiff`); patch stream is now clean too. Required exposing `RenderTreeFrame.ComponentSubtreeLength` on the `BnRenderTreeFrame` wrapper.
   - **Spike graduation:** `Phase27HostElementSpike.cs` renamed to `RendererBlazorAPICoverage.cs` (90% similarity rename preserves history) as permanent regression coverage. Strengthened soft assertions to hard ones for the cascading-value probe.
   - **Operational note:** Android sweep hit the Phase 2.4b 1/N flake on first attempt (`WidgetMapperTest` timed out after 60s). Passed cleanly on first re-run. **Third recurrence of the documented Phase 2.4b pattern** since it was first observed (Phase 2.4 Task 14, Phase 2.6 Task 4, Phase 2.7 Task 4). All three re-runs PASS. Still 0% reproduction rate on re-attempt — the watch item stays low-priority.
   - **Carryover for Phase 2.8 audit:** (a) the renderer's `HandleException` silently swallowing exceptions to `Console.Error` is a debugging hazard — both Bug A and Bug B's silent symptoms came from this. Consider a strict-mode opt-in or public `LastException` property for M3. (b) Pre-existing doc-comment defect on sync `Mount<T>` in `NativeRenderer.cs` (duplicate `<summary>` opening tag inside the doc block) — surfaced during Task 1 spec review but out of scope for that fix. Cosmetic; cleanup in Phase 2.8 or M3.
   - **5 commits.** Spike: `5dcf3f9`. Bug A: `d13f25b`. Bug B: `9039d1d`. Spike graduation: `f82d734`. GREEN marker: `14cf70b`. Task 5: this update. See [spike findings](../plans/2026-05-27-phase-2.7-host-element-spike.md) + [implementation plan](../plans/2026-05-27-phase-2.7-implementation-plan.md).
- ✅ **Phase 2.8** — Hello demo + M2 final audit + runtime arch eval — *complete (2026-05-28)*
   - **Three-way GREEN.** `.NET` 23/2 (unchanged — assertions re-targeted from sentinel to Hello); JVM 11 (unchanged; one regression caught and fixed in `3007c69` — Task 1's `[DynamicDependency]` swap dropped `_BridgeFrameSelfTest`, which the dormant `BLAZOR_STREAMING_SPIKE=1` path still mounts → `CtorNotLocated` at runtime; re-added second trim-root annotation); Android 19 (16 baseline + 3 `WidgetMapperTextChildOnButtonTest` added in Task 3b; WidgetMapperTest's structural assertion now matches Hello's outer LinearLayout + 3 children shape).
   - **HelloComponent** renders on the AVD: outer LinearLayout (backgroundColor=#FFEEAA, padding=16dp) containing inner LinearLayout (fontSize=24sp "Hello, BlazorNative!") + Button ("Tap") + EditText (placeholder="Type here..."). Exercises Phase 2.5 mapper + Phase 2.6 SetStyle (backgroundColor/fontSize/padding) + Phase 2.6 UpdateProp (placeholder) in one screenshot. Evidence: `docs/plans/2026-05-27-phase-2.8-hello-screenshot.png` + `docs/plans/2026-05-27-phase-2.8-hello-logcat.txt`.
   - **Task 3b finding — text-child-on-TextView collapse.** Button/EditText extend TextView, not ViewGroup. Naive mapping would orphan child text nodes to `widget_root`. New `WidgetMapper` special-case: when a `CreateNode { nodeType=text, parentId=<TextView-derived> }` arrives, map the text node's id to its parent (no separate view); subsequent `ReplaceText` then calls `parent.setText(...)`. Matches the React Native idiom. 3 new regression tests in `WidgetMapperTextChildOnButtonTest`.
   - **M2 final audit:** `docs/plans/2026-05-27-milestone-2-final-audit.md` walks all 8 DoD criteria. **Verdict: PASS WITH PIVOTS — 7 of 8 PASS, DoD #4 PIVOTED (1 of 7 mobile_bridge exports shipped; 6 deferred to M3 per Phase 2.3 design revision).**
   - **Runtime architecture evaluation:** `docs/plans/2026-05-27-phase-2.8-runtime-architecture-eval.md` — research-subagent output with WebSearch/WebFetch evidence on all three options (wasi-experimental / componentize-dotnet / NativeAOT-per-ABI). Recommendation: start M3 on wasi-experimental (status quo); time-box 1-week componentize-dotnet spike at Phase 3.0; defer NativeAOT-per-ABI to M4/M5.
   - **Housekeeping:** sync `Mount<T>` doc-comment duplicate-`<summary>` defect fixed (Phase 2.7 carryover).
   - **M2 closed:** tagged `v2.0`. M3 ("P2 — Real Apps Can Be Built") opens with the runtime-architecture decision as its first concern.
   - See [design](../plans/2026-05-27-phase-2.8-design.md) + [implementation plan](../plans/2026-05-27-phase-2.8-implementation-plan.md).

---

### ✅ Milestone 3 — P2: Real Apps Can Be Built  *(complete 2026-07-10, tagged `v3.0`)*

10 phases (3.0a–3.0e runtime re-platform, 3.1–3.5 application layer) shipped.
A real two-page app runs on the AVD through a NativeAOT `.so` with a typed
eight-export C-ABI — **eight as of M3; the frozen surface is TEN today**, the
count every lane asserts, after `blazornative_host_event` and
`blazornative_host_call_complete` were added later: `Bn*` components, `@bind` mechanics, cascading values,
bidirectional events, the six shell-bridge operations, multi-component
composition, strict mode, and `INavigationManager` root-component navigation.
wasmtime + `.wasm` deleted entirely (3.0e). Audit verdict: **PASS — all 11 DoD
criteria PASS** (wording-level honesty notes on #3/#5/#6/#7 recorded per
criterion). See [final audit](../plans/2026-07-10-milestone-3-final-audit.md).

`@bind` two-way binding, `Bn*` component library, cascading values, end-to-end DI, navigation service, `BlazorNativeComponentBase` ergonomics.

**Runtime architecture decision committed 2026-05-28: NativeAOT-per-ABI** — drops wasmtime + .wasm; see [Phase 3.0 design](../plans/2026-05-28-phase-3.0-design.md). MILESTONE.md DoD #1 closed. Reaffirmed 2026-07-09: runtime-pack bypass makes NativeAOT viable for Android on .NET 10; the 2026-06-01 dual-runtime pivot is superseded.

Phases:
- ✅ **Phase 3.0a** — Renderer trim safety — *complete (2026-05-31)*
   - Annotation pass on `BlazorNative.Renderer` + `BlazorNative.WasiHost`. `<TrimmerSingleWarn>false</TrimmerSingleWarn>` surfaced 6 individual warnings (vs M2's single IL2104 aggregate). Fixes: `[DynamicallyAccessedMembers(All)]` on all 4 `Mount<T>` / `MountAsync<T>` overloads + `AddComponentAsync(Type)`; `BlazorInterop.VerifyAccessors` refactored to `Type.GetType` via const-hoisted name with scoped `[UnconditionalSuppressMessage("IL2057")]`. Eliminates IL2087 (Mount) + IL2026 (VerifyAccessors). 4 library-deep IL2072s **accepted** (on `Microsoft.AspNetCore.Components` parameter-binding hot path — root-descriptor is wrong tool for flow-annotation gaps; these are explicit Phase 3.0b runtime smoke-test targets). Regression test `TrimSafetyTests` mounts a `HelloComponent`-faithful `TrimSafetyProbe` via `NativeRenderer.Frames` event channel, strongly-typed assertion catches the componentize-spike null-ElementName bug shape. Test count: **.NET 24/2** (was 23/2), JVM 11, Android 19. 3 gates, 7 commits, ~2h wall-clock. See [conclusion doc](../plans/2026-05-28-phase-3.0a-spike-conclusion.md). **Phase 3.0b unblocked.**
- ⚠ **Phase 3.0b** — NativeAOT runtime works — *partial: Gates 1–3 GREEN, Gate 4 RED (2026-06-01)*
   - **Gates 1+2 GREEN — NativeAOT desktop (win-x64) foundation shipped.** `BlazorNative.NativeHost.csproj` with `PublishAot=true` produces a 2.02 MB .dll on win-x64 with 0 trim warnings (Phase 3.0a annotations carry over cleanly). Three boot exports (`blazornative_init/shutdown/version`) verified via dumpbin. JNA bindings (`NativeBindings.kt`) + `BootSmokeNativeTest` pass on JVM desktop; struct size sanity (24 bytes) verified. Three trim-validation probes (`ParameterProbe`, `CascadingProbe`, `InjectProbe`) pass on host CLR. `BlazorInterop.EnsureInitialized()` runs clean inside the NativeAOT .dll — R1 + R5 settled.
   - **Gate 3 GREEN — WSL `blazornative-ubuntu` distro installed** with .NET 10.0.300 SDK ready. setup.ps1 Section 3 rewritten. (Practical value now reduced under the dual-runtime pivot — but the distro doesn't hurt anything, and Phase 3.0c may still find uses for it.)
   - **Gate 4 RED — `linux-bionic-*` NativeAOT cross-compile not supported in .NET 10.** `Microsoft.DotNet.ILCompiler` 10.0.8's `runtime.json` lists 13 supported RIDs, none `linux-bionic-*`. `runtime.linux-bionic-x64.Microsoft.DotNet.ILCompiler` has exactly one nuget.org version (`8.0.0-preview.6.23329.7`, June 2023, abandoned). Failure is intrinsic to .NET 10 NativeAOT, reproduced in a 3-line minimal scaffold. R2 from the design materialized in its hardest form — not "limited experience" but "experience doesn't exist." Microsoft reserves `linux-bionic-*` for the Mono-AOT + `dotnet/android` workload path. See [Phase 3.0b conclusion doc](../plans/2026-05-31-phase-3.0b-spike-conclusion.md).
   - **Pivot decision committed 2026-06-01: dual runtime (option C).** Phase 3.0c will produce Android .so via Mono-AOT (`dotnet/android` workload / `net10.0-android` TFM) while keeping the NativeAOT desktop foundation from Gates 1+2 for the JVM dev loop. Both runtimes share `Exports.cs` + the JNA `NativeBindings.kt` surface.
   - **Test counts at merge:** .NET 28/2, JVM 13, Android 19. Phase 3.0b's Gate 5 (Android instrumented) deferred to 3.0c's Mono-AOT path.
- ✅ **Phase 3.0c** — Android NativeAOT via runtime-pack bypass — *complete (2026-07-09)*
   - **All 4 gates GREEN, Windows-direct — WSL never needed.** The runtime-pack bypass (`PublishAotUsingRuntimePack=true` + vendored `build/BionicNativeAot.targets` + NDK linker hookup) produces working Android NativeAOT `.so`s from a Windows host on .NET 10, resolving Phase 3.0b's Gate 4 RED.
   - **Pinned combo, enforced in-repo:** SDK 10.0.301 via `global.json` (10.0.3xx band), ILCompiler + runtime packs 10.0.9 via `RuntimeFrameworkVersion`, NDK 26.3.11579264 revision-checked by setup.ps1 §8d. One LOCAL DEVIATION in the vendored targets (`PrependShimDirToNodePath` inline task, solves `NoDefaultCurrentDirectoryInExePath=1` durably).
   - **Gate 2:** NativeHost publishes `linux-bionic-x64` (2,306,456 B) + `linux-bionic-arm64` (2,351,256 B) with 3 boot exports; win-x64 regression clean.
   - **Gate 3:** pure-JNA boot smoke on the AVD via **unchanged** `NativeBindings.kt` — C-ABI parity proven; dotted lib filename (`libBlazorNative.NativeHost.so`) loads fine.
   - **Gate 4:** `blazornative_run_trim_probes` runs the 3 trim probes (parameter binding, cascading values, `[Inject]` DI — covering the 4 Phase-3.0a-accepted IL2072 paths) **inside the trimmed binary**: status 0 on desktop win-x64 AND on the AVD. The 4 IL2072s reappeared under ILC once the probes rooted renderer code (Gate 2's zero was an artifact of nothing being rooted) — same 4 shapes as 3.0a, zero new, zero of-our-code, proven benign at runtime.
   - **Final test counts:** .NET 28 passed / 2 skipped; JVM `testDebugUnitTest` 14; Android `connectedAndroidTest` 22/22. Phase 2.4b wasmtime flake recurred twice during Gate 4 sweeps (pre-existing carrier tests only, never the NativeAOT tests), clean on re-run.
   - **Consequence: the 2026-06-01 dual-runtime pivot is SUPERSEDED** — single NativeAOT runtime on every platform; Mono never enters the codebase. 3.0d unblocked; WSL distro retirement is a 3.0e decision.
   - See [redesign doc](../plans/2026-07-08-phase-3.0c-redesign.md) + [implementation plan](../plans/2026-07-08-phase-3.0c-implementation-plan.md) + [spike conclusion](../plans/2026-07-08-phase-3.0c-spike-conclusion.md) (carryover list for 3.0d lives in the conclusion doc's "Carryover into Phase 3.0d" section).
- ✅ **Phase 3.0d** — Native wire protocol + renderer cutover — *complete (2026-07-09)*
   - **All 4 gates GREEN.** `HelloComponent` renders on the AVD through the NativeAOT `.so` via typed structs end-to-end: init → register frame callback → mount → `FrameEncoder` → cdecl callback → Kotlin offset-read adapter → unchanged `WidgetMapper`. The `[FRAME]` JSON-over-stdout transport survives only as the WasiHost fallback until 3.0e.
   - **Gate 1 — protocol types + `FrameArena` + `FrameEncoder` (.NET, TDD):** `PatchProtocolNative.cs` typed 9-kind ABI (`BlazorNativePatch` 48 B / `BlazorNativeFrame` 24 B, layout drift-tested on both sides), thread-cached NativeMemory `FrameArena`, `FrameEncoder` with 9-kind round-trip — 16 TDD tests. 6 kinds wired live; AttachEvent/DetachEvent/AppendChild are ABI-reserved for 3.2/M3 (dormant).
   - **Gate 2 — desktop end-to-end + golden fixture:** `NativeRenderer.FrameSink` pluggable transport (NativeHost installs the struct marshaller; WasiHost leaves it null → stdout fallback); `blazornative_register_frame_callback` + `blazornative_mount` + dormant `blazornative_dispatch_event` exports; Kotlin `NativeFrameAdapter` offset reads. Hello golden fixture proves **struct == JSON: 13 patches, zero diff across both transports** on the JVM (win-x64 .dll).
   - **Gate 3 — Android cutover:** `MainActivity` boots via new `BlazorNativeRuntime` lifecycle wrapper (wasmtime path stays for the pre-existing tests until 3.0e). `WidgetMapperTest` sees widgets in **~1.6 s vs ~36 s historical wasm cold-boot (≈22× faster demo boot)**; full instrumented suite 22/22; **zero cutover iterations, zero wasmtime flakes** during the Gate 3 runs.
   - **Gate 4 — full regression sweep:** .NET **55 passed / 2 skipped**, JVM `testDebugUnitTest` **21**, Android `connectedAndroidTest` **22/22** (zero flake re-runs), wasmtime CLI coexistence explicitly re-verified (`BlazorNative.Wasi.Tests` 4/4 — stdout fallback intact).
   - **Review-loop highlights:** Gate 1 — offset-pinning + FrameArena growth-path coverage added; Gate 2 — 8 follow-ups incl. shutdown callback-clear + JNA callback exception posture; Gate 3 — Activity-recreation contract documented in `BlazorNativeRuntime`, mount-error message honesty (Android discards native stderr), unknown-component failure-mapping test.
   - **Carryover** (3.0e deletion-list additions + 3.2 items incl. the async-frames trampoline re-register hazard): see the [conclusion doc](../plans/2026-07-09-phase-3.0d-conclusion.md).
- ✅ **Phase 3.0e** — WASM-era collapse — *complete (2026-07-09)*
   - **Three staged commit-groups, all gates GREEN.** Stage 1 delete (`17db745`…`28e71d4` + follow-ups `e572ab7`): WasiHost, Wasi.Tests, spikes, sln `WASI|*` platform surgery, `[FRAME]` stdout fallback + .NET JSON wire layer (`RendererJsonContext` + all serialization attributes), the 7-file wasmtime Kotlin layer + 10 wasmtime-era tests + kotlinx-serialization, analyzer detach from the runtime project, setup.ps1 collapsed to sequential §1–7 (old §8d = new §5), Makefile `wasi*` targets. Stage 2 rename (`4a251be`, `36d7f44`, gate `e9de4bc`): `BlazorNative.NativeHost` → **`BlazorNative.Runtime`** end-to-end — folder/csproj/sln/namespaces, JNA `Native.load("BlazorNative.Runtime")` (`BlazorNative.Runtime.dll` / `libBlazorNative.Runtime.so`), version string `BlazorNative.Runtime 0.5.0-phase-3.0e`, Gradle `copyRuntimeSo` + paths, fresh triple publish re-verified on JVM + AVD. Stage 3 docs: README rewritten to the NativeAOT architecture, conclusion doc, survivor sweep.
   - **Deletion scale:** 71 files, −2,823/+265 lines (through Stage 2), plus off-repo mass: `vendor/` deleted from disk (~GBs of cargo-built wasmtime) and `wsl --unregister blazornative-ubuntu`.
   - **Golden tests went typed on both sides** (the same 13 Hello patches as in-code expected lists; fixtures + byte-identity test deleted) — this is what made full kotlinx-serialization removal legal. Transcribe-before-delete verified in review.
   - **Final counts:** .NET **49 passed / 2 skipped**, JVM **10**, Android **21/21**.
   - **Survivor policy:** `grep -i "wasm|wasi|wasmtime|[FRAME]"` over src/tests/build files returns only deliberate survivors — Core bridge types (3.1 owns their fate), analyzer rule names/messages (rescope = P3/M4), `BridgeEventTests`/`WasiBridgeTestCollection`, and provenance comments that reference the era as retired. Verbatim list + rename record + carryovers (3.1 bridge fate + six exports; 3.2 NativeUiEvent serialization + dispatch_event wiring + async-frames hazard; M3-close trim-probes deletion; P3/M4 analyzer rescope): see the [conclusion doc](../plans/2026-07-09-phase-3.0e-conclusion.md).
- ✅ **Phase 3.1** — shell bridge C-ABI (six `shell_*` operations) — *complete (2026-07-09)*
   - **All 4 gates GREEN — M3 DoD #3 CLOSED.** The six operations (navigate, current-route, storage read/write/delete, fetch) ship as **host-registered C-ABI callbacks**, not .NET exports: the host registers a 6-pointer struct once at boot via `blazornative_register_bridge`; `NativeShellBridge : IMobileBridge` (Runtime) invokes them — sync ops via caller-allocated 4 KB buffers with the `-needed` one-retry protocol, fetch via the **async completion pattern** (`FetchBegin` returns immediately; the host answers later through the `blazornative_fetch_complete` export into a TCS table). That completion machinery is the template for 3.2's event completion.
   - **Milestone moment: plain injected `HttpClient` works on Android** for the first time — `BridgeHttpHandler` → `NativeShellBridge` → `AndroidShellBridge` (`SharedPreferences` storage, single daemon-executor `HttpURLConnection` fetch). Version string `BlazorNative.Runtime 0.6.0-phase-3.1`; new exports: `register_bridge` + `fetch_complete` + temporary `run_bridge_probes` (deletes at M3 close with the trim probes).
   - **Two Android findings:** (1) `INTERNET` permission is required for ANY socket, even a loopback fetch in an instrumented test; (2) the design doc's "localhost is cleartext-exempt" claim was WRONG — targetSdk >= 28 blocks cleartext with no localhost exemption; fixed via a debug res overlay for `network_security_config.xml` (`<debug-overrides>` can't express `cleartextTrafficPermitted`), release keeps the secure default.
   - **Final counts:** .NET **98 passed / 2 skipped**; JVM `testDebugUnitTest` **18**; Android `connectedAndroidTest` **23/23**. Zero contract mismatches in the Kotlin-mirror adversarial review.
   - Carryovers (3.2: WasiBridge deletion + `BridgeEventTests` retarget, `NativeEvents` redesign, dispatch_event wiring, main-thread/`commit()` StrictMode risk; M3 close: delete both probe exports; pre-production: cleartext-overlay scope, text-only bodies, header collapse): see the [conclusion doc](../plans/2026-07-09-phase-3.1-conclusion.md).
- ✅ **Phase 3.2** — bidirectional events — *complete (2026-07-09)*
   - **All 4 gates GREEN — M3 DoD #2 CLOSED.** The tap round-trip is live on the AVD: tap → `WidgetMapper` click listener → single Kotlin dispatch lane (`BlazorNative-Dispatch`) → `blazornative_dispatch_event` → `@onclick` handler in the trimmed `.so` → synchronous re-render → widget text updates (`taps: 1`, tap again → `taps: 2` — listener re-attach after re-render proven). `HelloComponent` is interactive; change events (EditText `TextWatcher` → `ChangeEventArgs`, `applyingBatch` re-entrancy guard) are plumbed end-to-end as `@bind` groundwork; focus/blur stay unwired. Export contract 0/1/2/3 (0 includes stale-handler at-most-once); WasiBridge deleted — `NativeShellBridge` is the sole runtime `IMobileBridge`. Version `BlazorNative.Runtime 0.7.0-phase-3.2`.
   - **Discovery 1: Blazor 10 swallows handler throws** — `Renderer.DispatchEventAsync` routes handler exceptions to `HandleException` and completes its task successfully. rc 2 is honored via a depth-counted exception-capture window in `NativeRenderer` around each dispatch (handler, re-render, and frame delivery all land in it) — the partial DoD #9: handler exceptions are now visible; full renderer strict mode stays open.
   - **Discovery 2: the device exposed a latent re-render addressing bug** — diff edits were resolved by relative `SiblingIndex` ignoring Blazor's StepIn/StepOut cursor; Hello's counter `ReplaceText` hit the outer div and silently no-opped on screen. Survived Gates 1–2 because every prior re-render assertion was text-only. Fixed with a proper diff cursor over ordered-child bookkeeping (`NativeWidgetTree._childOrderMap`) + poison-sentinel guard; nodeId now pinned at three layers (both goldens + the on-device test) plus a dedicated `StepIn(1)` `DiffCursorTests`.
   - **Final counts:** .NET **108 passed / 2 skipped**; JVM `testDebugUnitTest` **24**; Android `connectedAndroidTest` **25/25**.
   - Carryovers (3.3+: five in-code diff-cursor limits at `_childOrderMap` incl. no `DetachEventPatch` emission, async-handler window revisit, dispatch-lane starvation watch, focus/blur, WidgetMapper `AppendChild`; M3 remaining DoD #4–#10; M3 close: both probe exports delete): see the [conclusion doc](../plans/2026-07-09-phase-3.2-conclusion.md).
- ✅ **Phase 3.3** — composition-grade renderer — *complete (2026-07-10)*
   - **All 4 gates GREEN — M3 DoD #8/#9/#10 CLOSED.** The composite is live on the AVD: `CompositionProbe` (root div → header → interleaved `ItemComponent` badge → label → keyed `@foreach` list of `ItemComponent`s → Add/Insert/Remove buttons) renders with the badge **visibly at child index 1**, insert-at-front lands the new item **first** in the list container (`[item-3, item-1, item-2]`), remove-first promotes item-2, and the badge's own `@onclick` increments its own counter. Gate 3 shipped with zero iterations; zero contract mismatches across both Kotlin-mirror gates. Version `BlazorNative.Runtime 0.8.0-phase-3.3`.
   - **Slot lists** replace the append-only `_childOrderMap` (all five 3.2 carryovers (a)–(e) closed): `Slot` = node xor component marker, buckets keyed `(componentId, parentNodeId)`, every diff edit resolves through the cursor, the batch-relative sibling map deleted. **Nested parenting** (DoD #8): component frames occupy slots; the component-parent map roots a child component's diff at the parent's view, not the host root; `DisposedComponentIDs` really tears down — the old disposal loop read a never-populated map and had always silently no-oped. **`CreateNode.InsertIndex`** (DoD #10): `AppendChildPatch` deleted, wire kind 2 reserved-dormant; `TranslateToHostInsertIndex` adds the component-slot-chain base offset within shared host containers (the phase's one design deviation). **Detach**: `on*` RemoveAttribute now emits `DetachEventPatch` (+`EventName` on the ABI's free Text field) from a `(nodeId, eventName) → handlerId` registry. **Strict mode** (DoD #9): `NativeRenderer.StrictErrors` rethrows out-of-window `HandleException` routes (production default false — documented POC posture); all test harnesses run strict incl. the instrumented suite via `BLAZORNATIVE_STRICT=1`; **zero latent errors flushed** from the .NET surface.
   - **Final counts:** .NET **150 passed / 2 skipped**; JVM `testDebugUnitTest` **29**; Android `connectedAndroidTest` **29/29** (strict session).
   - Carryovers (3.4 MUST-FIX: **Region frames are not walked** — `RenderFragment`/`CascadingValue` ChildContent subtrees silently drop; plus strict-ordering one-shot hardening, bucket-scan/translation perf ledger, stale-watcher caveat; M3 close: probe-scaffolding deletion ledger): see the [conclusion doc](../plans/2026-07-10-phase-3.3-conclusion.md).
- ✅ **Phase 3.4** — `Bn*` component library + `@bind` + cascading values — *complete (2026-07-10)*
   - **All 5 gates GREEN — M3 DoD #4/#5/#6 CLOSED.** The `Bn*` library (new public `BlazorNative.Components`: sealed `BnView`/`BnText`/`BnButton`/`BnInput`, hand-written BuildRenderTree) is live on the AVD as the launcher default: `BnDemo`'s bound `BnInput` echoes `héllo→世界` live into the cascaded-theme panel **without clobbering the input** (the complementary write-back proof: JVM pins the value UpdateProp *arrives*, Android pins the EditText is *not* overwritten), Clear resets both halves, and the Theme button flips the `CascadingValue<BnTheme>` background on both themed views — both ways. `@bind` ships as **mechanics, not syntax**: the `Value`/`ValueChanged` pair `@bind-Value` compiles to (Razor syntax = M6). Version `BlazorNative.Runtime 0.9.0-phase-3.4`. **Zero iterations and zero contract mismatches across Gates 3–4 — no ABI change at all this phase.**
   - **Corrected diagnosis (honest reversal):** 3.3's "Region subtrees silently drop" claim was **empirically wrong** — Blazor 10 decomposes region inserts per-child and the old no-default fall-through was accidentally transparent; the plan's RegionWalkTests were GREEN pre-implementation, and sabotage testing (skip-without-descend → 4/6 RED) proved they bite. Gate 1's explicit Region arm converts the accident into a pinned contract.
   - **Two renderer finds:** (1) the corrected Region diagnosis above; (2) component-root chaining (`BnThemedPanel` → `BnView`) recorded the component-parent entry against the emit parent instead of the slot container — wrong-bucket lookups sent the chained inner's view to the quiet append fallback, **caught by 3.3's `ContractWarning` working as designed** (the strict infrastructure's first real bug); fixed in `e51d5de`, `ComponentChainTests` pins the mid-list `InsertIndex 1`.
   - **Final counts:** .NET **170 passed / 2 skipped**; JVM `testDebugUnitTest` **33**; Android `connectedAndroidTest` **32/32** (strict session).
   - Carryovers (PRE-3.5 MUST: custom `AndroidJUnitRunner` for strict mode — the `Os.setenv` pattern is at its ceiling incl. a filtered-run gap; M6 ledger: stringly FontSize/Padding, stale-echo sequence-stamping, paired pin-harness extraction; M3 close: probe-exports deletion + `CompositionProbe` fate, `BnDemo` stays): see the [conclusion doc](../plans/2026-07-10-phase-3.4-conclusion.md).
- ✅ **Phase 3.5** — navigation service (DoD #7) + M3 close — *complete (2026-07-10, the LAST M3 phase)*
   - **All 6 gates GREEN — M3 DoD #7 CLOSED ON-DEVICE; milestone complete.** The shipped demo is a two-page app: tap "Settings →" on the AVD → the whole screen swaps to `BnSettingsPage` (BnDemo's input GONE from the tree); "← Back" → `BnDemo` remounts **fresh**. `INavigationManager` (Core) + `NativeNavigationManager` (Runtime; route table `/` → BnDemo, `/settings` → BnSettingsPage): host-notify via the 3.1 `Navigate` callback → `Unmount` (`RemoveRootComponent`, verified FIRST — the 3.3 disposal machinery clears the screen) → fresh `TryMount` → afterSwap (`CurrentRoute`/`RouteChanged` track the screen, not the intent). Version `BlazorNative.Runtime 1.0.0-phase-3.5`.
   - **Gate 0 (the PRE-3.5 MUST):** `BlazorNativeTestRunner` sets `BLAZORNATIVE_STRICT=1` before any test class loads — both `@BeforeClass` setenv copies + ordering KDocs deleted; the filtered-run strict gap closed by construction.
   - **Mid-dispatch finding:** Blazor 10 holds the event batch open across handlers, so in-handler swaps defer via `NativeRenderer.RunAfterDispatch` and drain at the outermost dispatch unwind — still before `blazornative_dispatch_event` returns (dispatch-window pin holds; drain faults → rc 2, every fault stderr-logged).
   - **M3 close code (Gate 4):** both probe exports retired (`TrimProbes.cs`/`BridgeProbes.cs` + bindings + their tests, per-test judgment) — the final **eight-export C-ABI** verified via dumpbin + `llvm-readelf` on all three RIDs; guarded-catch → −1 → `HostError` re-pinned on both wire legs after review caught a false "covered elsewhere" claim. `TrimValidationProbes` + `CompositionProbe` stay (scaffolding ledger in the audit).
   - **Final counts:** .NET **177 passed / 2 skipped**; JVM **32**; Android **32/32** (runner-strict).
   - Honest boundaries (non-strict drain faults log-only; failed-swap blank screen with stale `CurrentRoute`; host-route-updates-first divergence; throwing `RouteChanged` subscriber) + carryovers (M5 host-initiated nav; M6 ledger incl. the `BlazorNative.Navigation` package lift; M4+ `RouteChanged` subscriber isolation): see the [conclusion doc](../plans/2026-07-10-phase-3.5-conclusion.md) + [final audit](../plans/2026-07-10-milestone-3-final-audit.md).

**M2 architectural carryover (resolved by Phase 3.0 decision):**
- **Bidirectional event flow.** No long-running-Main concern — the NativeAOT library is always loaded. ✅ shipped in Phase 3.2 (2026-07-09): `blazornative_dispatch_event` live, tap round-trip on the AVD, M3 DoD #2 closed.
- **6 deferred mobile_bridge exports** — ✅ shipped in Phase 3.1 (2026-07-09) as host-registered C-ABI callbacks + async fetch completion.
- **Multi-component support / `AppendChild` patch emission.** Pure renderer work, runtime-neutral. ✅ shipped in Phase 3.3 (2026-07-10): slot-list model + nested-component parenting close DoD #8; AppendChild deleted in favor of `CreateNode.InsertIndex` (DoD #10).

Maps to BACKLOG.md "P2 — Real apps can be built".

---

### ✅ Milestone 4 — P3: Production-Shippable  *(complete 2026-07-12, tagged `v4.0`)*

6 phases (4.0–4.5) shipped. The repo is public with branch protection and an
assert-don't-observe CI pipeline on every PR; the BN analyzer suite is rescoped
for NativeAOT, tested, and rides every src build under a zero-warning bar; the
runtime-hardening ledger is triaged (4 fixed with tests, 5 re-ledgered with
rationale + revisit triggers); the measured fast-restart dev loop and the
live-native-session DevTools inspector exist; and the five NuGet packages are
proven by a blank-consumer smoke that runs on every PR. **Windows + Android only —
the iOS Swift shell deferred to M5** (milestone-open decision). Audit verdict:
**PASS — all 8 DoD criteria PASS** (honesty notes on #1/#2/#4/#5/#6/#7 recorded
per criterion). See [final audit](../plans/2026-07-12-milestone-4-final-audit.md).
Full 8-point DoD: [MILESTONE.md](MILESTONE.md).

Maps to BACKLOG.md "P3 — Production readiness". Triage input: the [M3 final audit](../plans/2026-07-10-milestone-3-final-audit.md) carryover table (host-initiated nav is M5; the packaging ledger is M6; the diagnostics/host-error surface + still-open runtime items land in Phase 4.2's triage).

Phases (approved at milestone-open 2026-07-11):
- ✅ **Phase 4.0** — GitHub publish + CI pipeline (DoD #1, #2) — *complete (2026-07-11)*
   - Repo public at **github.com/MarcelRoozekrans/BlazorNative** (revised from the initial ZeroAlloc-Net choice at brainstorm — personal POC home, transfer is cheap later). PR CI (`ci`/`build-test`, windows-latest): build + analyzers, `dotnet test` **asserting 177/2/0**, three NativeAOT publishes asserting 4 IL2072s + eight-export set-equality, JVM `testDebugUnitTest` asserting 32/0 — green first attempt, 13m cold / 6m warm. Nightly + manual `android-instrumented`: windows `.so` artifact → ubuntu KVM emulator (API 34 x86_64 pixel_6) → **32/32 first attempt**; informational until a green-nightly baseline. Gradle `ciSoDir` property (x86_64-only CI staging; local path behavior-identical). Issue structure live: 37 labels, 7 milestones (M1–M3 closed w/ audit links), 25 open-work issues. Branch protection on `main` (require PR + `build-test`, admins included) — applied post-flip (private repos need Pro; documented deviation). **PR-merge workflow from 4.1 on.** Three-entry diagnosis ledger (workflow-dispatch registration quirk; git-bash MSYS path mangling on `gh api` — caught by Gate 0's failure surfacing exactly as designed; protection-needs-Pro). See [design](../plans/2026-07-11-phase-4.0-design.md) + [plan](../plans/2026-07-11-phase-4.0-implementation-plan.md) + [conclusion](../plans/2026-07-11-phase-4.0-conclusion.md).
- ✅ **Phase 4.1** — Analyzer rescope + unit tests (DoD #3) — *complete (2026-07-11)*
   - The BN rule set tells the truth about the NativeAOT runtime. **6 WASI-era rules retired** (BN0001/0002/0003/0005/0006/0012 — BN0006 was actively false: `FrameArena` uses `[ThreadStatic]` deliberately; IDs never reused), **5 survivors rescoped** (BN0004/0010 Error→Warning; BN0011 narrowed to the parameterless `HttpClient` ctor; BN0013 stays Error; BN0014 reworded off Mono-WASI → category `BlazorNative.Interop`), **2 new interop rules** for the `[UnmanagedCallersOnly]` C-ABI boundary: **BN0020** (no exception may escape — top-level try/catch-all shape, no throw in any catch) + **BN0021** (explicit `EntryPoint` + `CallConvCdecl`), both Error. Consolidation: `MobilePolicyAnalyzer` + `BridgeAsyncHandlerAnalyzer` + new `InteropBoundaryAnalyzer`; per-rule docs at `docs/analyzers.md`. TDD-first throughout: **23 analyzer tests** (18 + 2 review-driven false-negative fixes: target-typed `new()` evasion, BN0020 specific-catch rethrow), the 3 Phase-2.0 BN0014 markup tests green unchanged. Release tracking real (`AnalyzerReleases.Shipped.md` releases `2.0.0` backfill + `4.1.0` — RS2007 rejects prerelease suffixes, documented deviation; RS2008 NoWarn deleted; `-warnaserror` clean). Analyzer attached to **all six src projects**; `Exports.cs` conforms to its own rules (CallConvs cdecl ×8, Shutdown/Version wraps — behavior-neutral, dumpbin 8/8 exports unchanged, 4 IL2072s, JVM 32/0); zero-warning bar met with **one justified pragma** (BN0011, `DevHostBridge` — it IS the bridge). Solution **197/2/0** asserted in ci.yml. Commits `ff47531`, `fc3ad34`, `f211269`. See [design](../plans/2026-07-11-phase-4.1-design.md) + [plan](../plans/2026-07-11-phase-4.1-implementation-plan.md) + [conclusion](../plans/2026-07-11-phase-4.1-conclusion.md).
- ✅ **Phase 4.2** — Runtime hardening: ledger triage + fixes (DoD #4) — *complete (2026-07-11)*
   - The runtime-hardening ledger is deliberate: **4 fixed with tests, 1 stale skip cleaned up, 5 re-ledgered with written rationale + revisit triggers** in the [triage doc](../plans/2026-07-11-phase-4.2-hardening-triage.md) — the ledger of record, pointed at by in-code breadcrumbs at all five sites. **Fixed:** focus/blur wired end-to-end (BnInput optional `OnFocus`/`OnBlur` attach-only-when-set — BnDemo's 4-attach golden unchanged; `FocusProbe` scaffolding; WidgetMapper per-view `FocusEntry` pair behind Android's single focus-listener slot; proven on real EditText focus transitions on the AVD); RouteChanged subscriber isolation (`GetInvocationList` + per-subscriber try/catch, **contained under strict mode too** — strict surfaces renderer contract violations, not app-listener bugs); the M1 allocation-budget test enabled via the test-only `TriggerRootRenderForTests` seam — **measured 295,200 B / 900 steady-state re-renders = 328 B/frame deterministic, bound 600 KB (~2x)**; stale-watcher leak fixed (`watchers` re-keyed handlerId → nodeId, re-attach removes the prior TextWatcher — exactly-one-dispatch pinned on-device). **Re-ledgered:** async-handler capture window + dispatch-lane starvation (one design — first real async `@onclick` consumer owns both), RemoveComponent bucket scan + TranslateToViewIndex memoization (await a keyed Bn* list benchmark), NativeEvents redesign (→ M5 host-initiated lifecycle ingress; deleting would orphan BN0014 + the DevHost path). Version `1.1.0-phase-4.2`. Counts (all asserted in CI): .NET **203/0** (was 197/2), JVM **34** (was 32), Android **35** (was 32); 4 IL2072s ×3 RIDs unchanged. TDD throughout; gates `1d0158f` (.NET) / `02939bd` (JVM) / `3b00f56` (Android) + docs close-out. See [design](../plans/2026-07-11-phase-4.2-design.md) + [plan](../plans/2026-07-11-phase-4.2-implementation-plan.md) + [triage doc](../plans/2026-07-11-phase-4.2-hardening-triage.md) + [conclusion](../plans/2026-07-11-phase-4.2-conclusion.md).
- ✅ **Phase 4.3** — Dev inner loop / fast-restart (DoD #5) — *complete (2026-07-11)*
   - The one-command native dev loop, **measured**: `make devloop` watches `src/BlazorNative.{Core,Renderer,Http,Components,Runtime}/**/*.cs` (500 ms debounce, obj/bin excluded) and turns every save into win-x64 publish → **`PreviewHost`** — the repo's first interactive JVM surface: a `main()` that boots the dll via `BlazorNativeRuntime`, mounts a component (`-Pcomponent=`, default BnDemo), and prints the widget tree via **`TreeSnapshot`** (pure-JVM WidgetMapper-parity node model, 13 TDD tests: bucket-local InsertIndex, text-child collapse, last-wins re-attach, subtree remove, out-of-range-throws pin) + per-stage timings, exit-code honest (a dropped frame → PARTIAL + exit 1). `make devloop-android`: bionic-x64 publish → `installDebug` → `am start` with `EXTRA_COMPONENT` → logcat `[BOOT] mounted` marker, round-trip stamped. **Warm numbers (each reproduced ≥2×):** incremental publish 8.2–9.4 s · boot-to-tree ~0.3 s · JVM cycle 9.9–11.2 s · ADB cycle 14.1–14.5 s — the NativeAOT publish dominates; the gradle-overhead contingency was not needed (warm exec leg ~2 s, daemon kept — `JavaExec` forks, the daemon never loads the dll). **Fast-restart, not hot-reload**, honestly documented in the README's three-lane Dev experience rewrite (NativeAOT can't hot-patch; Windows locks the loaded dll; the design doc's "no unload API" wording corrected in the conclusion — `NativeLibrary.dispose()` exists but the other two legs make restart correct regardless). No .NET changes; version stays `1.1.0-phase-4.2`; JVM **47** (was 34), .NET 203/0 + Android 35 untouched. Gates `8ac3fb8` (PreviewHost TDD) / `9966b4f` (devloop + measurements + README) + docs close-out. See [design](../plans/2026-07-11-phase-4.3-design.md) + [plan](../plans/2026-07-11-phase-4.3-implementation-plan.md) + [conclusion](../plans/2026-07-11-phase-4.3-conclusion.md).
- ✅ **Phase 4.4** — DevTools render-tree inspector (DoD #6) — *complete (2026-07-11)*
   - `make inspect` serves a localhost DevTools page over a **live native session**: **`InspectorHost`** (PreviewHost's long-lived sibling) boots the real NativeAOT dll and serves the live patch stream (bounded ring, 500), the collapsible `<details>` widget tree, the event log (bounded, 200 — frame deliveries, dispatches with rc, onError faults), and **dispatch-from-the-page** (interactive-lite: "fire click" buttons, payload input + "send change") — same dll, C-ABI frames, and dispatch lane the APK rides. Zero new dependencies: JDK `com.sun.net.httpserver` + hand-rolled JSON (the FlatJson escaping contract, shared not copied); the page is ONE self-contained inline HTML+CSS+JS string (7.2 KB, `textContent`-only DOM — XSS-clean, no external requests, asserted in the e2e). **Forced discovery:** `com.sun.net.httpserver` is absent from `android.jar` and every AGP compilation targets it, so the server/host live in a `src/jvmHost/kotlin` source dir compiled by a dedicated plain-JVM KotlinCompile (KGP's sanctioned `KotlinBaseApiPlugin` factory + one reflective convention-set whose failure mode on a KGP bump is loud-by-design). New public `BlazorNativeRuntime.dispatchEventAndWait` (lane-marshalled blocking dispatch, self-deadlock carve-out pinned); ONE coarse state lock, SSE pull model with slow-client drop; in-memory `InspectorHostBridge` (fetch = honest transport failure). E2e over a real session rides the 3.5 navigation (harvested handlerId → dispatch rc 0 → settings tree → SSE `tree-changed`); Gate 2 smoke drove the page's own buttons in headless Chrome via CDP. No .NET changes; version stays `1.1.0-phase-4.2`; JVM **73** (was 47), .NET 203/0 + Android 35 untouched. Gates `0c49cc2` (host + API TDD) / `db3a726` (page + docs) + docs close-out. See [design](../plans/2026-07-11-phase-4.4-design.md) + [plan](../plans/2026-07-11-phase-4.4-implementation-plan.md) + [conclusion](../plans/2026-07-11-phase-4.4-conclusion.md).
- ✅ **Phase 4.5** — NuGet packaging + consumer smoke + M4 final audit → `v4.0` (DoD #7, #8) — *complete (2026-07-12, the LAST M4 phase)*
   - **All 3 gates GREEN — M4 DoD #7 CLOSED; #8 closed by the final audit; milestone complete.** The five packages (`BlazorNative.Core`/`.Renderer`/`.Http`/`.Components`/`.Analyzers`) pack **clean** (zero warnings, NU5xxx included) at **`1.2.0-phase-4.5`** with per-csproj metadata (MIT, repo URL, descriptions; documented call — no `Directory.Build.props` exists and a scoped one would leak onto the non-packed Runtime/Blazor projects). Analyzers package verified by unzip inspection: dll in `analyzers/dotnet/cs`, **no `lib/`**, `DevelopmentDependency=true`, Roslyn refs pinned (`4.1*`→4.14.0, `3.1*`→3.11.0), empty dependency group suppressed (the NU5128 metadata fix); **props/targets verified NOT needed** (plain DiagnosticAnalyzers; NuGet auto-loads the folder — proven live in the consumer). Library nuspecs carry correct deps (ZeroAlloc + AspNetCore concretes; no PrivateAssets leaks). **MIT LICENSE added — the repo had been public without one since 4.0** (Gate 1 step-0 finding).
   - **The DoD #7 proof (Gate 2):** `samples/ConsumerSmoke` — a blank console project **outside the solution**, restoring the five packages from the local `artifacts/packages` feed only (own `nuget.config` with `<clear/>`; provenance **asserted** from NuGet's `.nupkg.metadata`: BlazorNative.* ← local feed, transitives ← nuget.org) — mounts BnView/BnText/BnButton via the renderer harness shape and asserts the patch set (1 frame, 10 patches, exactly one click AttachEvent). Analyzers-live pin both directions: a `#if ANALYZER_TRIP` parameterless `HttpClient` fires **BN0011** under `-p:AnalyzerTrip=true`, zero BN diagnostics clean. `scripts/consumer-smoke.ps1` green locally and as a **ci.yml step on every PR** (PR #46 green first attempt, 6m59s; smoke step ~21 s).
   - **Honesty notes:** `BlazorNative.Runtime` deliberately NOT packaged (the NativeAOT composition root is an app-shape concern — M6 template/story); **nuget.org deferred** (local/CI feed only; re-decide at M6 — `PackageReadmeFile` is the recorded prerequisite). Version churn exercised the full contract: `Exports.cs` + both Kotlin assertions → `1.2.0-phase-4.5`, forcing both bionic republishes + the instrumented rerun (now five version-bearing surfaces incl. the smoke script/csproj — recorded carryover).
   - **Final counts (all CI-asserted):** .NET **203/0** · JVM **73/0** · Android **35/35** · 4 IL2072s ×3 RIDs unchanged. Commits `d54c761` (Gate 1) / `c4e4ac1` (Gate 2) + docs close-out. See [design](../plans/2026-07-12-phase-4.5-design.md) + [plan](../plans/2026-07-12-phase-4.5-implementation-plan.md) + [conclusion](../plans/2026-07-12-phase-4.5-conclusion.md) + [M4 final audit](../plans/2026-07-12-milestone-4-final-audit.md).

---

### ✅ Milestone 5 — P4: Full Platform Coverage  *(complete 2026-07-13, tagged `v5.0`)*

6 phases (5.0–5.5) shipped. A **second native platform in fact**: the same `BnDemo`
two-page app runs interactively on the **iOS simulator** in CI (a Swift/UIKit shell
over a NativeAOT static `.a`) and on the **Android AVD** (the Kotlin/JNA shell over a
bionic `.so`), from one runtime and one nine-export C-ABI. The Android shell gained
real host-initiated lifecycle/back/deep-link ingress (closing the `NativeEvents` fork
from the [4.2 triage](../plans/2026-07-11-phase-4.2-hardening-triage.md)); clipboard +
share landed on both platforms through a documented, size-negotiated bridge-extension
pattern. **iOS simulator-only** — device/signing/App Store deferred (no Apple
Developer account; milestone-open decision). Audit verdict: **PASS — all 8 DoD
criteria PASS** (honesty notes on #1/#2/#3/#4/#5/#6/#7 recorded per criterion,
incl. the DoD #4 two-job→single-job wording reconcile + the iOS-XCTest 12→13 count
reconcile). See [final audit](../plans/2026-07-13-milestone-5-final-audit.md).
Full 8-point DoD: [MILESTONE.md](MILESTONE.md).

**Locked at milestone-open (2026-07-12):** iOS via **free public-repo GitHub macOS
runners** (no Mac hardware — user decision), **simulator-only** (no signing/Apple
Developer account; device + App Store validation deferred), **spike-first** (a
feasibility RED reshapes the milestone early); Android scope = the host-initiated
events cluster only (FCM + secure storage stay BACKLOG); APIs = clipboard + share
only (the pattern is the deliverable).

Maps to BACKLOG.md "P4 — Full platform coverage" (scoped subset; iOS device
specifics — APNs, Keychain, universal links, App Store validation — deferred there).
Issues: #16 (Android, narrowed), #17 (iOS), #18 (APIs, narrowed), #19 (host-initiated).

Phases (approved at milestone-open):
- ✅ **Phase 5.0** — iOS feasibility spike (DoD #1) — *complete (2026-07-12, PR #47 `16a637a`)*
   - **GREEN — .NET 10 NativeAOT works on iOS.** The runtime-pack bypass (3.0c's linux-bionic trick) ports to iOS via `PublishAotUsingRuntimePack=true` + `DisableUnsupportedError=true`, RID-gated in `BlazorNative.Runtime.csproj` (behavior-neutral for win-x64/bionic — verified). Rungs 1/2 (plain-RID publish, iOS workload) RED on the SDK's `NETSDK1203` AOT-RID gate; rung 3 (bypass) GREEN. Produces a linkable `.dylib` for **`iossimulator-arm64` AND `ios-arm64`** with all 8 `blazornative_*` exports; the link probe builds a simulator executable; **bonus: the runtime BOOTS on the simulator via the C-ABI** (`simctl spawn` printed the version). Pinned: SDK 10.0.301, ILC+packs 10.0.9, `runtime.iossimulator-arm64.microsoft.dotnet.ilcompiler` 10.0.9 (the RID ILC exists on nuget.org, unlike bionic), Xcode 26.5 on `macos-latest`. Fallback ladder NOT triggered. `.github/workflows/ios-spike.yml` (dispatch-only), `scripts/ios-spike-verify.sh`, throwaway `spikes/ios-aot-probe/`. **DoD #1 closed.** See [design](../plans/2026-07-12-phase-5.0-design.md) + [spike conclusion](../plans/2026-07-12-phase-5.0-spike-conclusion.md).
- ✅ **Phase 5.1** — Host-initiated events: lifecycle + predictive back + deep links (DoD #5) — *complete (2026-07-12)*
   - **GREEN — host-originated events reach .NET and land on the screen, all three surfaces.** A **9th C-ABI export** `blazornative_host_event(name, payload)` fires the *real* `NativeShellBridge.NativeEvents` multicast (the 3.2 no-op is gone; per-subscriber isolation; rc 0/2/3). Android lifecycle (`onPause`/`onResume`/`onDestroy`) marshals into it (onDestroy fires but never `shutdown`s — the recreation trap); predictive back (`OnBackInvokedCallback` → `dispatchHostEventAndWait("back")`) routes through the *reserved "back" name, mapped in .NET* (intercepted before the multicast; rc 1 = not-handled → shell finishes) to a new `NavigateBackAsync` (single previous-route slot, cleared after a back — no ping-pong); a launch-time deep link (`blazornative://<route>`, custom scheme) starts the app on the linked page (shell-side component resolution — the .NET first-mount honor can't cover recreation/shared-session). `HostEventProbe` is the on-device consumer (scaffolding). The ABI grew **eight→nine** in one gate (5 assertion sites + `NativeBindings.kt` + README/GITHUB-SETUP prose); win-x64 + both bionic RIDs verified at **9 exports / 4 IL2072**. Counts: **.NET 220, JVM 78, Android 38**; version `1.3.0-phase-5.1`. `BN0014` now guards a real `NativeEvents`. **DoD #5 closed on the AVD** (the 4.2 `NativeEvents` fork closed). See [design](../plans/2026-07-12-phase-5.1-design.md) + [conclusion](../plans/2026-07-12-phase-5.1-conclusion.md).
- ✅ **Phase 5.2** — Swift shell foundation: boot + tree render on the simulator (DoD #2, #4) — *complete (2026-07-12)*
   - **GREEN — the first non-Kotlin shell: BnDemo renders on the CI iOS simulator through a Swift/UIKit shell over the NativeAOT static `.a`.** The shell is the imperative twin of the Android `WidgetMapper` (`UIStackView`/`UILabel`/`UIButton`/`UITextField` ↔ `LinearLayout`/`TextView`/`Button`/`EditText`), reading read-only rt→shell frames at the exact 48/24-byte offsets (`BnFrameAdapter`, `loadUnaligned`, copy-strings-in-callback), buffering to `DispatchQueue.main` on `CommitFrame` — the `mainHandler.post` twin. `NativeLib=Static` (iOS-only RID group; behavior-neutral — win-x64 stays `.dll`, bionic `.so`) emits `libBlazorNative.Runtime.a`. **The load-bearing discovery: linking a NativeAOT *static* archive into an Xcode app** — `bootstrapperdll.o` as a DIRECT object (its `__attribute__((constructor))` inits the runtime; as an archive member it is never pulled → SIGSEGV in `blazornative_init`) + `-force_load` the app `.a` + a merged on-demand `libBnRuntimeSupport.a` (the runtime pack's `native/*.a` minus the non-default GC/eventpipe variants) + the 5.0 spike frameworks (Foundation/Security/CoreFoundation, `c++`/`z`/`icucore`/`objc`). A hosted **XCTest** boots→mounts→asserts the real `UIView` tree (6 arranged subviews in order, mid-list echo panel at index 2, `#FFEEAA`, button titles, title fontSize 24) + a **Swift wire-drift guard** (the third alongside Kotlin/.NET). New **`.github/workflows/ios.yml`** (`macos-latest`, single job, **informational** like the emulator lane): publish → `nm -gU` 9 exports → XcodeGen + `xcodebuild test` on a runner-selected sim → assert **2 passed / 0 failed**. Retired the 5.0 `ios-spike.yml` + `scripts/ios-spike-verify.sh` + `spikes/ios-aot-probe/` (superseded). Version unchanged **`1.3.0-phase-5.1`** (no Runtime source changed — only the RID-gated csproj + new `src/BlazorNative.Apple/`). No-regression: **.NET 220 / JVM 78 / Android 38** untouched. Xcode 26.5, SDK 10.0.301, ILC+packs 10.0.9. **DoD #2 + #4 closed.** See [design](../plans/2026-07-12-phase-5.2-design.md) + [conclusion](../plans/2026-07-12-phase-5.2-conclusion.md). Interactivity/bridge/nav = 5.3; device/signing = later.
- ✅ **Phase 5.3** — Swift shell interactivity: events + bridge + navigation parity (DoD #3) — *complete (2026-07-12)*
   - **GREEN — the interactive two-page BnDemo runs on the iOS simulator: iOS reaches the Android v3.0 bar.** Additive to the 5.2 render shell, **Swift + `ios.yml` only — zero shared-code change** (`dispatch_event`/`register_bridge` already exist and are used by Android). A serial `DispatchQueue("BlazorNative-Dispatch")` crosses taps to `blazornative_dispatch_event` (rc 0/1/2/3 → error sink); `BnWidgetMapper` wires `AttachEvent` to UIControl targets (`UIButton .touchUpInside` / `UITextField .editingChanged`, last-wins, identity cleanup) via a retained `BnControlTarget` seam; `BnFlatJson` writes the args (`{"name":"click"}` / `{"name":"change","payload":"<raw>"}`) byte-exact to the Kotlin `FlatJson`. `AppleShellBridge` supplies all 6 `@convention(c)` callbacks (singleton-routed, no-throw by construction): `navigate`+`currentRoute` real (route slot `NSLock`-guarded, seeded `/`, the -needed buffer protocol = `writeUtf8` twin), storage ×3 in-memory, fetch fails synchronously. The **`@bind` iOS simplification**: value write-back needs NO re-entrancy guard — UIKit doesn't fire `.editingChanged` on a programmatic set, so the loop can't form. Nav + theme ride 5.2's render path (SetStyle backgroundColor + RemoveNode/CreateNode). Interactive hosted XCTests **2 → 9** (BnInteractionTests ×5: bind/echo with the `héllo→世界` UTF-8 leg + input-not-clobbered, Clear, Theme flip both ways, Settings→ no-textfield, ←Back fresh remount; BnBridgeTests ×2: the -needed protocol + FlatJson), asserted in `ios.yml`. **Green on the first CI attempt** (3m20s) — correct-first on the survey's byte-exact contracts + the proven 5.2 static-`.a` foundation. Version unchanged `1.3.0-phase-5.1`; **.NET 220 / JVM 78 / Android 38** untouched (nothing shared changed). **DoD #3 closed.** See [design](../plans/2026-07-12-phase-5.3-design.md) + [conclusion](../plans/2026-07-12-phase-5.3-conclusion.md). Clipboard/share = 5.4; real-device/signing = later.
- ✅ **Phase 5.4** — Clipboard + share + the bridge-extension pattern (DoD #6) — *complete (2026-07-12)*
   - **GREEN — clipboard + share on BOTH platforms, delivered through a documented, size-negotiated bridge-extension pattern (DoD #6's real deliverable).** The shell bridge grew 6→9 callbacks (`ClipboardRead@48`, `ClipboardWrite@56`, `Share@64`; struct 48→72) in lockstep across .NET + JVM + the Swift header. The growth is **versioned, not a raw lockstep edit**: `blazornative_register_bridge` gained a leading `structSize`, and the runtime **min-copies + zero-fills** (`Math.Clamp(structSize,0,72)` + `Buffer.MemoryCopy` + `RequireSlot`), so an unsupplied slot surfaces as `NotSupportedException` — the bridge is now forward- AND backward-compatible (old 48-byte shell ⇄ new 72-byte runtime), pinned by the 48-byte old-shell + negative-structSize tests. `IMobileBridge` gained `ClipboardReadAsync` (buffer protocol) / `ClipboardWriteAsync` / `ShareAsync` (one-string); `DevHostBridge` mocks them; the **`ClipboardProbe`** scaffolding (`[Inject] IMobileBridge`, Copy/Paste/Share `BnButton`s + echo `BnText`) is what all three shells mount. **Android** (`AndroidShellBridge`): real `ClipboardManager` (appContext) + an `ACTION_SEND` share Intent (`FLAG_ACTIVITY_NEW_TASK` from appContext — the no-Activity-retained rule) captured via a `shareLaunchHook` seam. **iOS** (`AppleShellBridge`): real `UIPasteboard.general` + a `UIActivityViewController` (main-thread hop, key-window root VC) captured via a `shareHook` seam. **Share is asserted at the callback-content bar** (the system sheet is unassertable). The pattern is documented in **[docs/bridge-extension.md](../bridge-extension.md)** — the recipe camera/geo/etc. follow in M6+. Counts **.NET 220→230 / JVM 78→79 / Android 38→40 / iOS XCTest 9→13** (the 13th = the Swift `bn_bridge_callbacks` struct-drift pin, PR #51 `c9ac4f2`); version **`1.4.0-phase-5.4`**; **exports unchanged at 9** (a struct grow + one-symbol signature change, not an export grow), 4 IL2072 per publish. See [design](../plans/2026-07-12-phase-5.4-design.md) + [conclusion](../plans/2026-07-12-phase-5.4-conclusion.md) + [pattern](../bridge-extension.md). M5 final audit + close = 5.5.
- ✅ **Phase 5.5** — M5 final audit + close (DoD #7, #8) → `v5.0` — *complete (2026-07-13, the LAST M5 phase)*
   - **All gates GREEN — M5 DoD #7 CLOSED (four CI-asserted count gates) + #8 CLOSED (decision log + this audit); milestone complete.** The [M5 final audit](../plans/2026-07-13-milestone-5-final-audit.md) walked all 8 DoD criteria against evidence (each phase conclusion + the CI count gates + the on-sim/on-AVD proofs) and returned **PASS on all eight** — two native platforms in fact. Docs-only gate; no code/test/csproj/workflow changed. **Three doc-vs-CI reconciles recorded** (all doc lags behind a correct shipped gate): DoD #4 "two-job" → **single job** (`ios.yml` publishes AND tests on one macOS runner); iOS XCTest count "12" → **13** (the shipped `ios.yml` baseline — the `bn_bridge_callbacks` struct-drift pin `c9ac4f2` landed after the 5.4 conclusion was written); .NET "2 skipped" → **0 skipped** (zero skips since M4). Counts at close (CI-asserted): **.NET 230 / JVM 79 / Android 40 / iOS XCTest 13**; version `1.4.0-phase-5.4`; ABI 9 exports + the 72-byte 9-callback bridge. Scaffolding ledger (HostEventProbe/ClipboardProbe/FocusProbe/CompositionProbe/TrimValidationProbes + the share/dispatch test seams — all STAY, none on the shipped ABI) + carryover table → M6+ in the audit. Tag command recorded for the controller (post-merge on main): `git tag -a v5.0 -m "Milestone 5: P4 — Full Platform Coverage complete"`. See [design](../plans/2026-07-13-phase-5.5-design.md) + [conclusion](../plans/2026-07-13-phase-5.5-conclusion.md) + [M5 final audit](../plans/2026-07-13-milestone-5-final-audit.md).

---

> **Roadmap re-planned 2026-07-13** (after the M5 close + a React-Native capability
> comparison). The original P0–P7 list had no milestone for a real **layout engine** —
> the single biggest gap between "proven POC" and "usable framework" — and it sequenced
> *ecosystem/packaging* (old P5) before the *capability* that makes packaging worthwhile.
> The re-plan applies **capability before ecosystem**: build what makes real apps
> possible (layout → components → platform breadth), then package/publish, then harden.
> M1–M5 (shipped, v1.0–v5.0) are unaffected; a new capability milestone (M6) is inserted,
> `.razor` compilation is promoted to its own milestone concern (M7), and the old
> Ecosystem/Hardening/Enterprise milestones shift down.

### ✅ Milestone 6 — Real-UI Foundation: Layout + Scroll + Image  *(complete 2026-07-15, tagged `v6.0`)*

The capability that unblocks real screens. **Yoga (C++, Facebook's flexbox engine) linked
into both shells** — Android via JNI/JNA, iOS via its C-API (the same interop the shells
already use for the runtime); the renderer stays thin (flex props —
`flexDirection`/`justifyContent`/`alignItems`/`flexGrow`/`flexWrap`/absolute — ride the
existing `SetStyle` wire), the shell builds a Yoga node tree, **measures text/images
natively** (Yoga's measure callback — the reason layout can't live purely in .NET), computes,
and places. Plus **real scrolling** (the `scroll` NodeType is stubbed today → `ScrollView`/
`UIScrollView`) and **URL images** (the `image` NodeType stub → async load into
`ImageView`/`UIImageView`). Flex containers (`BnRow`/`BnColumn`/`BnStack`) come as thin
`BnView` wrappers. This closes the #1 RN-parity gap (there is only vertical stacking today).

Maps to BACKLOG "P4/P5 UI/styling" (re-scoped). Full 8-point DoD: [MILESTONE.md](MILESTONE.md).

Phases (approved at milestone-open 2026-07-13):
- ✅ **Phase 6.0** — Yoga-integration spike, both shells (DoD #1) — *complete (2026-07-13)*
   - **Verdict: GREEN on both rungs.** Yoga **3.2.1** links alongside the NativeAOT runtime
     artifact on both shells (Android `libyoga.so` from the `com.facebook.yoga:yoga` Maven
     JNI bindings — no NDK build needed; iOS `libyoga.a` built from source for the simulator,
     C++20, no duplicate symbols against the runtime archives), and the **native
     measure-callback round-trip works in BOTH channels** — the measured width *and* height
     reach the frame. So the architecture holds: **Yoga in the shells, no C-ABI change**
     (flex props ride the existing `SetStyle` wire); the fallback ladder (managed flexbox in
     .NET / native-layout mapping) is closed.
   - **Frame parity is asserted, not assumed:** both rungs build one canonical tree (row
     300×100 · box1 50×50 · box2 `flexGrow:1` · text auto-sized by a measure func with
     `alignSelf: flex-start`) and each asserts **all twelve numbers** (x/y/w/h × 3 frames) —
     the same twelve. A review caught the two rungs originally building *different* trees and
     both staying green only because neither asserted the heights that differed.
   - **The load-bearing iOS lesson (six red CI runs):** Xcode's Swift explicit-module
     dependency scanner reads the bridging header with a path-less header search — it honours
     neither `HEADER_SEARCH_PATHS` nor `-Xcc -I`. **Yoga's headers must never be visible to
     Swift.** All Yoga interop lives in Objective-C++ (`BnYogaProbe.mm`) behind a plain-C
     surface — the same discipline the shell already uses for the runtime. **Phase 6.1's iOS
     Yoga layer is therefore Objective-C++, budgeted, not re-litigated.**
   - **Final counts (all CI-asserted):** .NET **230/0** · JVM **79/0** · Android instrumented
     **41/41** · iOS XCTest **14/14**; the Yoga version pin (3.2.1 in both shells) is now
     enforced by the required lane. Merged in `#54`. See
     [design](../plans/2026-07-13-phase-6.0-design.md) +
     [spike conclusion](../plans/2026-07-13-phase-6.0-spike-conclusion.md).
- ✅ **Phase 6.1** — Flexbox layout core: flex props + the shell Yoga pass + the flex demo (DoD #2, #3, #6) — *complete (2026-07-13)*
   - **Yoga owns all placement on both shells.** `view` containers became plain frame containers
     (`BnYogaFrameLayout` / `UIView`); the vertical `LinearLayout`, the `UIStackView` and the three
     `NSLayoutConstraint`s that pinned the top-level form are gone from the render path. Typed C#
     flex params (`BnRow`/`BnColumn`/`BnView`) ride the **existing** `SetStyle` wire — **no ABI
     change** (still 9 exports + the 72-byte bridge).
   - **DoD #2 is a test result, not a claim:** `BnLayoutDemo` (`/layout`) asserts the **same frame
     table number-for-number on the AVD and the iOS simulator** — a `Grow=1` box computing exactly
     200 on both, a wrap row breaking at the same child on both. Measured leaves are pinned by an
     independent oracle (a constant-size measure func passes every relational assertion and fails
     the oracle).
   - **What the devices taught us:** a stock `FrameLayout` is not inert (it re-places children by
     gravity behind Yoga's back — and only in a real Activity); Yoga rounds with *two* rules, so
     its own rounding is off on both shells and the one conversion site owns all snapping; one
     `RemoveNodePatch` means a whole **subtree**, and on iOS a missed descendant is a **dangling
     `YGNodeRef`**, not merely a leak; `margin: auto` is not `margin`'s default; `strtof("12px")`
     returns 12.0, so both parsers need a strict whole-string rule (and the C locale).
   - The style routing table is hand-written in three places (.NET, Kotlin, Objective-C++) and is
     pinned by a **drift test across all three mirrors** — including Kotlin against the `.mm`
     directly, which is the sentence DoD #2 rests on.
   - **Final counts (all CI-asserted):** .NET **294/0** · JVM **79/0** · Android instrumented
     **71/71** · iOS XCTest **29/29**. See [design](../plans/2026-07-13-phase-6.1-design.md) +
     [plan](../plans/2026-07-13-phase-6.1-implementation-plan.md) +
     [conclusion](../plans/2026-07-13-phase-6.1-conclusion.md).
- ✅ **Phase 6.2** — Real scrolling on both platforms (DoD #4) — *complete (2026-07-14)*
   - The `scroll` NodeType, stubbed since Phase 2.5, is real. A `scroll` node is a **viewport**;
     the shell synthesises a **content node** (`height: auto`, *not on the wire*) whose
     Yoga-computed height **is** the content size — read straight out of Yoga, never derived by
     each shell. `BnScrollDemo` (`/scroll`) computes the same 800dp of content over a 200dp
     viewport, and the same row frames, on the AVD **and** the iOS simulator — and actually
     scrolls on both. **No ABI change.**
   - **`BnScroll` is a flex ITEM, not a flex CONTAINER** — the container family is absent by
     construction (`Justify="Center"` over 800 of content in a 200 viewport would offset it to
     y = −300 and make the top of the page permanently unreachable). Compose a `BnColumn` inside.
     The shells enforce the same rule at the wire, pinned by a Kotlin ≡ Objective-C++ drift test.
   - **The phase's real lesson: four plausible causal stories were written into this design, and
     every one was wrong.** `overflow: scroll` does not produce the 800 (**Yoga's `flexShrink`
     default of 0** does); the `onMeasure` fallback does not make the page scroll (it stops it
     snapping to the top on re-render); `Grow="1"` does not bound a viewport (it needs
     `Basis="0"` — which is why CSS's `flex: 1` sets basis to 0); and the iOS `contentOffset` clamp
     did not fire "on shrink" but on *every commit*, killing a rubber-band under the user's finger.
     Each was caught only by writing the test — none survived one.
   - **Final counts (all CI-asserted):** .NET **304/0** · JVM **79/0** · Android instrumented
     **96/96** · iOS XCTest **50/50**. See
     [design](../plans/2026-07-14-phase-6.2-design.md) +
     [plan](../plans/2026-07-14-phase-6.2-implementation-plan.md) +
     [conclusion](../plans/2026-07-14-phase-6.2-conclusion.md).
- ✅ **Phase 6.3** — URL images on both platforms (DoD #5) — *complete (2026-07-14, the last capability criterion)*
   - `<BnImage Src="…" />` fetches, decodes, measures and lays out — **Coil** on Android, **Kingfisher**
     on iOS, with **identical computed frames**. The `image` NodeType, stubbed since Phase 2.5, is
     real. **No ABI change** (`Src` rides the existing `UpdateProp` wire; the shell fetches the bytes).
   - **The sibling is the witness, not the image.** An intrinsic image measures 0×0 until its bytes
     land, then marks the Yoga node dirty and re-solves — and the proof is that *the band below it
     moves*. A shell could paint the bytes and never re-solve, and the image would still look right;
     deleting `markDirty` produces exactly that, and only the band says otherwise.
   - **The unit rule — one file pixel is one dp/pt — is the divergence no frame table could have
     caught.** An `ImageView`'s intrinsic size is in *pixels*, so the generic measure path reports
     `px/density` (**61dp** at the AVD's 2.625) where iOS reports **160** (`UIImage(data:).scale == 1`).
     Both shells now read the decoded pixel buffer directly, and Kingfisher's documented
     `.scaleFactor(UIScreen.main.scale)` idiom is **forbidden** (it would give 53.3pt vs 160dp).
   - **Two of three demo cases assert that *nothing moved*** — so without awaiting each loader's
     terminal callback, a suite could be **fully green on a device that never loaded a byte** (a
     blocked cleartext fetch is indistinguishable from a 404). Defended by awaiting all three
     outcomes by name, asserting the fixture's decoded size before any frame, and a loopback fixture
     server so CI never touches the internet.
   - **Frames are necessary but not sufficient**: making the re-solve re-enter mid-batch reddens
     *only* a layout-pass counter — every frame stays correct. Mechanism-level pins (layout-pass
     count, in-flight count, a pure guard with a unit test) come from reasoning, not from more frame
     tests.
   - **Final counts (all CI-asserted):** .NET **319/0** · JVM **83/0** · Android instrumented
     **111/111** · iOS XCTest **72/72**. See [design](../plans/2026-07-14-phase-6.3-design.md) +
     [plan](../plans/2026-07-14-phase-6.3-implementation-plan.md) +
     [conclusion](../plans/2026-07-14-phase-6.3-conclusion.md).
- ✅ **Phase 6.4** — M6 final audit + close (DoD #7, #8) → `v6.0` — *complete (2026-07-15)*
   - **All eight DoD criteria PASS** — [final audit](../plans/2026-07-14-milestone-6-final-audit.md),
     evidence-based per the house rule (no criterion accepted because a conclusion doc says so;
     guards mutation-tested). DoD #7 was PARTIAL at first audit and was **closed rather than
     papered over**: the AGP 9 incident (a Renovate toolchain bump silently un-compiled the whole
     Android shell, PR #81) proved a green assertion can sit on a source set nobody builds — so
     the close added a **required compile gate per shell** (`android-build` #84/#87, `ios-build`
     #83; branch protection now requires all three checks) and a **frame-table drift test**
     (Kotlin ≡ Swift, symbolic for measured sizes), retiring the last cross-shell contract held
     by transcription.
   - The audit also caught a required-check design trap live: a `needs`-gated job is invisible on
     the PR check list and wedges "Expected — waiting" if its dependency fails — `android-build`
     was rebuilt self-contained (its own bionic publish, no `needs`), proven by all three compile
     jobs starting in parallel on PR #87.
   - **Final counts (all CI-asserted, all behind required or named lanes):** .NET **324/0** ·
     JVM **83/0** · Android instrumented **111/111** · iOS XCTest **72/72**.

---

### ✅ Milestone 7 — Components + Razor  *(complete 2026-07-16, tagged `v7.0`)*

The things you build UIs *with*: **`.razor` authoring** (the standing M3-era ledger item —
author components in Razor syntax instead of hand-written `BuildRenderTree`, with the five demo
pages rewritten as the parity proof) and the `Bn*` components a real app opens with, on top of
M6's engine: a **virtualized list** (`BnList` — which forces the `onScroll` wire design M6
deferred to exactly this customer), form controls + a real `picker`, `BnModal` (the first
overlay surface), `BnImage` polish (Placeholder/OnError/ContentMode — each a *measurement*
design), and a **React Native core-component parity survey** (have / ships-in-M7 / ledgered)
whose cheap wins ship. Hygiene: typed `FontSize`/`Padding`, the route-registry unification.
**Two named risks, spike-first:** Razor compilation under NativeAOT (7.0) and the 60Hz
`onScroll` producer on a wire designed for taps (7.2). Full 8-point DoD: [MILESTONE.md](MILESTONE.md).

Phases (approved at milestone-open 2026-07-15; subject to the 7.0 verdict):
- ✅ **Phase 7.0** — the Razor-compilation spike (DoD #1) — *complete (2026-07-15), verdict **GREEN***
   - A `.razor` file compiled by the Razor source generator (`Microsoft.NET.Sdk.Razor` on
     `BlazorNative.Components`, `StaticWebAssetsEnabled=false` the ONE switch) renders through
     `NativeRenderer` with a patch stream **byte-identical** to its hand-written twin across
     mount + `@bind` change + `@onclick` dispatches (`SpikeRazorTests.GoldenVsTwin`,
     mutation-verified: a `[Parameter]` removal and a one-digit style drift both redden by name).
   - **The `@bind` answer** (design risk #1): own `[BindElement]` attributes are **impossible**
     without Components.Web — the compiler's bind provider requires its
     `BindInputElementAttribute` type before reading ANY bind metadata (verified empirically and
     in the dotnet/roslyn source) — and Components.Web (already our pinned reference since 3.4)
     declares exactly our wire, so we declare nothing. Footgun recorded: an out-of-scope `@bind`
     compiles **silently** to literal markup — 7.1's `_Imports.razor` makes it structural.
   - **Renderer finding, fixed red-first** (`MarkupFrameTests`, 3/5 red before the fix): the
     compiler preserves inter-element whitespace as Markup frames, which the walk dropped
     WITHOUT a sibling slot while Blazor's diff counts them — every edit after a markup sibling
     resolved one slot short. Whitespace markup now takes a slot (`SlotKind.Markup`), emits no
     patch, contributes zero host views; non-whitespace markup (no native innerHTML) is a
     strict-mode contract violation. No ABI change, no shell change.
   - **Fallback ladder closed** (own generator / stay hand-written — not taken). Counts:
     .NET **324 → 333/0** (+5 renderer, +4 spike; ci.yml provenance) · JVM **83/0** · publish
     **4 IL2072 + 9 exports on all three RIDs**, zero web-asset traces in the publish log.
     See [design](../plans/2026-07-15-phase-7.0-design.md) +
     [conclusion](../plans/2026-07-15-phase-7.0-spike-conclusion.md) (the pinned recipe).
- ✅ **Phase 7.1** — `.razor` authoring end-to-end: the five pages + parity + typed-props cleanup (DoD #2, part #8) — *complete (2026-07-15)*
   - **The app is authored in `.razor`** (DoD #2 closed): all five pages + `BnThemedPanel`
     converted via **twin → swap → retire** (per page: a transitional `.razor` twin proven
     patch-stream **record-identical** across every interaction, mutation-verified, then the
     `.cs` deleted and the twin retired). **Zero golden edits, zero shell edits** — and the
     device lanes re-ran green on the converted app: **android-instrumented run 29420994993
     (111/0)** · **ios run 29420996916 (XCTest 72/0)**.
   - **Two pre-1.0 breaking changes, recorded, no shim:** `BnThemedPanel` `internal` → `public`
     (forced — Razor component discovery is public-only; an internal component in markup silently
     parses as a plain HTML element) and `FontSize`/`Padding` `string?` → `float?` (the M4-ledger
     stragglers — wire-identical via the 6.1 invariant-culture lift; the goldens were the tripwire
     and none moved). The typed-props half of DoD #8 is closed.
   - The **supported `.razor` subset** is normative and ledgered for a future analyzer (no
     `@page`/`.razor.css`/raw HTML/JS interop; `@key` insert/remove only — reorders stay a loud
     violation with 7.2's `BnList` as the named customer; `_Imports.razor` load-bearing;
     `[Inject] public` not `@inject`; public-only component discovery).
   - Counts: .NET **339/0** (the pre-conversion baseline — conversions are wire-neutral by
     construction) · JVM **83/0** · publish **4 IL2072 + 9 exports** · consumer smoke **PASS**.
     See [conclusion](../plans/2026-07-15-phase-7.1-conclusion.md) (subset + recipe + ledger).
- ✅ **Phase 7.2** — the `onScroll` wire design + `BnList` (DoD #3) — *complete (2026-07-15)*
   - **The first 60Hz producer runs on the existing event wire** (DoD #3 closed): shell-side
     conflation — ONE pending offset per scroll node, replace-not-queue, dispatched on the three
     lane-availability edges, ordering free via the single FIFO lane, dp at the source. **No ABI
     change** (9 exports, all three RIDs). Throughput evidence, both platforms: **Android burst
     100 samples → 2 dispatches (50:1), fling 78 → 35 (2.23:1), final offset always delivered;
     iOS mirrors on the same `/list` numbers.** Conflation mutation-proven at the mechanism on
     BOTH shells — iOS mutations run ON CI (dispatch-per-sample → run 29436079300, 81/4 red;
     queue-not-replace → run 29436083505, 83/2 red — the same failure shapes as Android).
   - **`BnList<TItem>`** (generic, `.razor` via `@typeparam`) over `BnListWindow.Compute` (pure,
     35 cases): keyed spacers + keyed window rows; `/list` = 500 × 64dp with **counted liveness**
     (11/15/11 rows, asserted .NET-side and on both shells' child counts). Row state travels by
     view IDENTITY (`EditText`/`UITextField` text + focus survive the slide); eviction destroys.
   - **The empirical `@key` answer:** a keyed window slide diffs as **insert/remove ONLY** —
     permutations fire only when surviving keys CROSS. Detector ran strict with the 7.0 `default:`
     arm live (`KeyedWindowSlideTests`); the loud arm stays, **no wire move-concept needed**. The
     true-move ABI conversation is deferred with its trigger (first component whose UX crosses
     surviving keys).
   - **Two 3.3-era renderer bugs, red-first:** disposal removes now PRECEDE the batch's creates
     (InsertIndex was translated against trimmed state); the same-batch re-render + disposal
     zombie — review-called "narrow future case", then **constructed through a public path**
     (child handler `StateHasChanged()` + parent remove callback) — fixed with a pass-2 delta
     emission, mutation-proven (`SameBatchRerenderDisposalTests`).
   - Hardening #9 re-examined with real numbers (the milestone's promise): scroll cannot flood
     the lane by construction; the slow-HANDLER half of #9 stays open for M10.
   - **Final counts (all CI-asserted):** .NET **388/0** · JVM **83/0** · Android instrumented
     **124/0** · iOS XCTest **85/0** (run 29435524820). See
     [design](../plans/2026-07-15-phase-7.2-design.md) +
     [conclusion](../plans/2026-07-15-phase-7.2-conclusion.md).
- ✅ **Phase 7.3** — form controls + a real `picker` (DoD #4) — *complete (2026-07-15)*
   - **The form is real on both shells** (DoD #4 closed): `BnCheckbox`/`BnSwitch`/`BnSlider`
     (three new NodeTypes 8/9/10 — a wire-VOCABULARY extension on the existing int32 field, no
     ABI change, pinned on all three mirrors incl. the Kotlin content pin Gate 1 found missing)
     + **`picker` made real** (`Spinner`/`UIPickerView`, ending the last 2.5-era stub). All four
     `.razor`, `@bind-` pairs on the existing change wire; `/form` is the seventh page.
   - **The state-owner precedent:** the picker owns items + selection natively — `items` as
     strict flat-JSON on `UpdateProp` (one acceptance set, three parsers, 15 normative malformed
     categories + the casing-discriminating rejection vector), selection back on the change
     wire, the normative clamp rule (`items`-before-`selectedIndex`, every items application
     re-clamps, the **CLAMPED index is dispatched** — asserted on both device lanes).
   - **The guard asymmetry, verified per control:** Android `applyingBatch` for the synchronous
     three + the Spinner's expected-selection compare (its notifier is POSTED) + the `BnSpinner`
     self-layout fix; iOS **no batch guard anywhere** — instead the slider step-dedup and the
     picker same-row compare, with record-before-apply recognized (Gate 3 review) as structurally
     the same expected-selection guard, made falsifiable by a raw-`selectRow` test.
   - **Two iOS 26 platform findings, fixed on CI:** `UISlider` stores value as a Float32 track
     fraction (one-ulp read-back → the exact-value shim); `UISwitch` refuses imposed frames —
     the first widget in either shell to do so (stretch law asserted on the Yoga box + oracle).
   - **Final counts (all CI-asserted):** .NET **492/0** · JVM **90/0** · Android instrumented
     **147/0** · iOS XCTest **111/0** (run 29451417339 on `e9a7376`). iOS mutations run ON CI:
     29449282815 (108/1), 29449284412 (108/1), 29449281293 (104/5). See
     [design](../plans/2026-07-15-phase-7.3-design.md) +
     [conclusion](../plans/2026-07-15-phase-7.3-conclusion.md).
- ✅ **Phase 7.4** — `BnModal` + the RN survey's cheap wins (DoD #5, #7) — *complete (2026-07-16)*
   - **The first overlay surface is real on both shells** (DoD #5 closed): `BnModal` as an
     **overlay in the existing root** — NodeType `modal = 11`, a wire-VOCABULARY extension, no
     ABI change; the native-dialog option rejected and recorded (a second Yoga root + a second
     frame-application surface + a window that OWNS its dismissal — the state-owner violation).
     The **anchor+overlay model**: a 0-sized absolute anchor at the modal's wire slot (the
     THIRD index-mapping rule — sibling insert indices never skew), a full-root overlay
     attached LAST (stacking = creation order; re-show = re-create = on top), children
     redirected, ONE resolved index feeding both trees; the two-subtree `RemoveNode` purge as
     a **fixpoint**, exactly-once by ownership-disjointness (nested-modal explicit test).
   - **Dismissal is a REQUEST** — scrim tap / dismiss button / Android back all ride the wire
     as `click`; the shell never self-closes; `@if (Visible)` unmount is the only close path.
     Android back consults the modal stack BEFORE navigation-back (consume-on-presence); iOS
     ships nothing there — the second "same wire, platform-appropriate trigger" divergence.
   - **The survey's cheap win** (DoD #7 closed): `BnActivityIndicator` (NodeType 12, measured
     leaf, `ProgressBar`/`UIActivityIndicatorView`, intrinsics by oracle) + the committed
     19-row RN parity table (11 have-it; Image polish → 7.5; SafeAreaView ledgered with the
     named edge-to-edge problem; the rest ledgered with reasons).
   - **Empirical findings:** a modal hide frame is FIVE removes (the 7.2 disposal shape
     composing — pinned at both altitudes); a zero-attribute `.razor` element collapses to
     `AddMarkupContent` (renderer rejects by contract → the indicator is hand-written C#); the
     design's literal tap-filter mutation expectation was unsatisfiable (no hosted XCTest can
     synthesize a `UITouch`) — restated as truth-table + wiring + live-recognizer pins, the
     untested seam shrunk to the `touch.view` property read.
   - **Final counts:** .NET **518/0** · JVM **92/0** · Android instrumented **166/0** (local
     AVD, asserted in android-instrumented.yml) · iOS XCTest **132/0** (run 29487073302).
     iOS mutations ON CI: 29485603676 (118/13), 29485649558 (125/6), 29485693301 (129/2);
     4 Android mutations run locally, redlines in the commit bodies. Reviews: Gate 1 PASS
     (findings applied in b4b8b02), Gate 2 PASS clean, Gate 3 PASS (M1 applied in 2e24d7d).
     See [design](../plans/2026-07-16-phase-7.4-design.md) +
     [conclusion](../plans/2026-07-16-phase-7.4-conclusion.md).
- ✅ **Phase 7.5** — `BnImage` polish: Placeholder/OnError/ContentMode (DoD #6) — *complete (2026-07-16)*
   - **The 6.3 image ledger resolved with ZERO new measurement states** (DoD #6 closed): two
     props on the existing prop wire (`placeholderColor`, `contentMode` — seq 25/26, no
     renumbering) + one event name (`error`) on the existing dispatch wire; no new NodeTypes,
     exports stay 9, no ABI change. The 6.3 measurement contract survives verbatim, re-proven
     on the ninth page (`/imagepolish` — `/image`'s parity goldens stayed byte-identical).
   - **The three features as proven:** placeholder = paint that never measures (4-row state
     table normative on both shells; kept on ERROR, cleared on SUCCESS/null; iOS's
     bounds-tracking subview a recorded improvement over the design's Kingfisher suggestion);
     `OnError` = the wire src verbatim, at-most-once per (src, generation) behind the shared
     liveness guard, attach-iff-HasDelegate, CANCELLED never dispatches, failure never
     changes measurement in either direction; `ContentMode` = the strict four-word table,
     paint-only (four identical frames under four modes), default Contain diverging from
     RN's cover with the recorded 6.3 reason, `clipsToBounds` always on iOS (pinned).
   - **The headline — the defer mechanism twice corrected by review:** Gate 2 I-1 (the DEFER
     arm fired a decision-time capture — latent on Android, proven LIVE on iOS via the
     nil-URL sync failure; fixed by fire-time re-decision on both shells, both adversarial
     same-batch orderings pinned end-to-end) and Gate 3 I-1 (the dispatch table's ROW ORDER
     was normative and wrong — handlerAttached before applyingBatch dropped the mount-time
     sync failure on iOS while Android dispatched, a divergence a test comment had recorded
     as parity; row swap in BOTH tables). Plus the .NET equivalent mutant (the HasDelegate
     drop is unobservable — RenderTreeBuilder omits delegate-less callbacks; honestly
     recorded, behavior pinned by the zero-wire-presence golden).
   - **Final counts:** .NET **537/0** · JVM **106/0** · Android instrumented **182/0** (local
     AVD, asserted in android-instrumented.yml) · iOS XCTest **153/0** (run 29510920883 — a
     re-run after a `BnClipboardTests` environmental flake, 5.4-era, zero image-adjacent
     diff; prior green 29501402766 at 152/0). iOS mutations ON CI: 29502212508 (149/3),
     29502258241 (149/3), 29502299416 (149/3), 29502355939 (149/3); seven Android mutations
     run locally, redlines in the commit bodies. Reviews: Gate 1 PASS (miscount fixed
     1dee252), Gate 2 PASS (I-1 fixed 8ef64be), Gate 3 PASS (I-1 fixed 20afbcb).
     See [design](../plans/2026-07-16-phase-7.5-design.md) +
     [conclusion](../plans/2026-07-16-phase-7.5-conclusion.md).
- ✅ **Phase 7.6** — route-registry unification + M7 final audit + close (rest of #8) — *complete (2026-07-16)*
   - **The route-registry unification** (DoD #8's last open half, promised since 5.1):
     `PageManifest.cs` declares every page ONCE (14 rows: 9 routed + 5 probes, the
     `Mount<T>` lambdas verbatim — the trim-law shape moved, not changed: publish stays
     **4 IL2072 + 9 exports**, verified live). `HostSession.s_components` and
     `NativeNavigationManager.s_routes` are **derived views** (one array, a fan-out, no
     static-init cycle); Android's `DEEP_LINK_COMPONENTS` is the one surviving **pinned
     mirror** (consulted at Intent-parse time, before the `.so` loads — transmit is
     structurally impossible, generate rejected as build machinery for an 8-row map),
     held by `RouteTableDriftTests` in the **required lane**: the PAIR-FOR-PAIR pin
     (a route on the wrong page is drift set-equality cannot see), the `?: "BnDemo"`
     fallback pin, the nine-page baseline retargeted to the manifest. Five mutations run
     red-first (redlines in `90ac62c`); the pin landed green against the untouched Kotlin
     map; the `EveryRoute_Resolves…` tautology retired, not kept. iOS: zero files —
     no route surface exists; the drift-test header names what a future deep-link story owes.
   - **The hygiene ledger paid** (7.4/7.5 deferrals): H1 stale lifecycle headers repointed
     (both shells), H2 `scrollDiagnostics` → `diagnostics` (both shells), H3
     `BnClipboardTests` bounded re-tap (3 attempts, real `UIPasteboard`, retry history in
     the failure), H4 the indexed-insert-at-root synthetic (+1 instrumented), H5 the
     matched placeholder recolor/null-clear pair (+1 instrumented, +1 XCTest). H6/H7
     deferred by name into the M8 ledger.
   - **ios.yml drops `pull_request`** (owner cost request, `eee4551`): the advisory lane's
     PR coverage moved to per-gate dispatch + push-main; both M6-audit F1 fixes stand
     (push-main kept, no paths filter); restore condition recorded in the workflow header.
   - **The M7 final audit** ([2026-07-16-milestone-7-final-audit.md](../plans/2026-07-16-milestone-7-final-audit.md)):
     **PASS on all eight DoD**, every locally runnable row re-run live at the tip
     (.NET 539/0 · JVM 106/0 · publish 4 IL2072 + 9 exports via dumpbin), every cited
     device run verified green via the GitHub API, branch protection read back == exactly
     the three required contexts, the ABI re-proven independently (72-byte bridge × 3
     mirrors, thirteen NodeTypes × 3 mirrors, Yoga 3.2.1 × 3 files). Four findings
     recorded, none blocking.
   - **Combined review PASS** — I-1 (MainActivity KDoc names its pin) + I-2 (GITHUB-SETUP
     vs. ios.yml contradiction) applied in `7aaa424`; M-1 (drift-parser comment-line
     limitation — the house pattern's shared limitation) and M-2 (retry visibility is
     log-only) recorded.
   - **Final counts:** .NET **539/0** · JVM **106/0** · Android instrumented **184/0**
     (local AVD, asserted in android-instrumented.yml) · iOS XCTest **154/0**
     (run 29515968994). See [design](../plans/2026-07-16-phase-7.6-design.md) +
     [conclusion](../plans/2026-07-16-phase-7.6-conclusion.md). **`v7.0` is tagged after
     the close PR merges, on the owner's go.**

Maps to BACKLOG "P5 — components".

---

### ✅ Milestone 8 — Developer Ecosystem  *(complete — opened 2026-07-16, closed 2026-07-17; **no `v8.0` tag — cancelled by Phase 8.6**, which retired the milestone-tag namespace: M8 is complete on its [final audit](../plans/2026-07-17-milestone-8-final-audit.md), see the [addendum](../plans/2026-07-17-milestone-8-audit-addendum.md); the old P5, repositioned after capability)*

Now there's a real layout engine + component library worth shipping. Scoped at
milestone-open (owner decisions recorded in [MILESTONE.md](MILESTONE.md)): publish-READY
packages with the real push on a GitHub Release (manual go); the `dotnet new` template =
.NET app + Android shell; the docs site = **Docusaurus** (the owner's AdoNet.Async
pattern); the `BlazorNative.Cli` **ledgered**, not built. Maps to BACKLOG.md "P5 —
Developer experience and ecosystem".

- ✅ **Phase 8.0** — the samples/library separation + registration inversion (DoD #1) —
  *complete (2026-07-16)*
   - **The inversion as proven:** `BlazorNativeApp.RegisterPages` +
     `BlazorNativePage.Routed<T>/Named<T>` (the DAM(All) factories are the ONLY
     constructors of the mount thunk, the lambda verbatim the 7.6 row shape); the app
     registers via `[ModuleInitializer]` (eager inside `blazornative_init` under
     NativeAOT, idempotent `EnsureRegistered()` for CoreCLR test hosts); `PageManifest`
     = the internal store (loud validation, register-once, never-after-freeze), the
     derived views lazy-after-freeze; Runtime's `ProjectReference` to Components
     **deleted** — the library dependency graph no longer knows the app. The publish
     head = `samples/BlazorNative.SampleApp` with `UnmanagedEntryPointsAssembly`
     keeping the 9 exports in Runtime and an `AfterTargets=Publish` target freezing
     the artifact names — every consumer re-pointed a DIRECTORY; **zero shell-code
     lines** (the filtered Kotlin/Swift/ObjC++/project.yml diff is empty;
     `build.gradle.kts` moved 4 path strings only).
   - **THE HEADLINE — the trim finding (the milestone's named risk, materialized):**
     the design's premise "module initializers are unconditional ILC roots" was FALSE
     in nativelib mode — ILC roots only the export assembly's entry points and trimmed
     the ENTIRE SampleApp (0 IL2072, 400KB smaller, pages absent, silent until rc-1 at
     first mount). Caught by the stop-and-analyze rule; fixed minimally with
     `TrimmerRootAssembly Include="BlazorNative.SampleApp"` (the app roots ITSELF; the
     shipped libraries stay fully trimmable — the restored 4-IL2072 shape is the
     proof). Now pinned three ways: the IL2072 `-ne 4` gate, the JVM lane's real mount
     of the published binary, the page-name presence probe in the export step. Recorded
     as a design-doc correction + two NAMED 8.3-template inputs (the csproj line; the
     M-1 `EnsureRegistered` guard order) in MILESTONE.md DoD #4.
   - **Purity + file fates:** 16 types moved (11 `.razor` at 100% rename similarity;
     SpikeRazor relocated — the codegen canary lives; BnThemedPanel out on the
     demo-only verdict); `PackagePurityTests` pins the roster BOTH directions + the
     pattern net + the shipped set at exactly six assemblies. 11 golden test files
     changed by exactly one `using` line each; `RouteTableDriftTests` retargeted one
     expression, green against the UNTOUCHED Kotlin map.
   - **Final counts:** .NET **553/0** (539 → 553: +10 RegistrationTests, +4
     PackagePurityTests; the ci.yml guard literal fixed in `b96a927` after review C-1
     caught it at 539) · JVM **106/0** (canonicalized win-x64 dll, new directory) ·
     Android instrumented **184/0** (local AVD; bionic republish 4 IL2072) · iOS XCTest
     **154/0** (run 29527121729 — iossimulator publish 4 IL2072 + all 9 symbols).
     Mutations run on both gates (purity ×2, dup-route, Kotlin wrong-page, deleted
     row — redlines quoted in `028d47d`). Review: Gate 1 PASS (C-1 + I-1/I-2 applied,
     M-1..M-3 carried). See [design](../plans/2026-07-16-phase-8.0-design.md) +
     [conclusion](../plans/2026-07-16-phase-8.0-conclusion.md).
- ✅ **Phase 8.1** — publish-ready packages + consumer smoke on the real set (DoD #2) —
  *complete (2026-07-16)*
   - **ZERO library code, the wire not at all, the publish head zero-diff — the packages
     became the truth.** The 4.5-era packaging (five packages at a phase-stamped version,
     metadata copied per-csproj, a smoke predating the registration API) becomes the M8
     shape: **six** packages (Core, Renderer, **Http**, Components, **Runtime**,
     Analyzers) sharing ONE metadata home (`src/Directory.Build.props`) and ONE version
     literal, each with a README + license + symbols + SourceLink, packed
     deterministically and proven every PR.
   - **Two set corrections, both findings:** DoD #2's five-name list was **shorthand
     drift** — Http has shipped through the smoke since 4.5 and the purity pin says six
     (MILESTONE.md corrected); and the 4.5 "per-csproj by design" rule was obsolete **by
     construction** — the purity pin proves src/ holds exactly the six, so a src-scoped
     props rides precisely the packed set. Runtime is the new package, packable only
     because 8.0 evicted `PublishAot`. **The M4 `PackageReadmeFile` prerequisite is
     CLOSED** (six READMEs; the Http one written against `AndroidShellBridge.kt` reality).
   - **Versioning verdict:** `1.0.0-preview.1`, hand-bumped, reset off the never-public
     `1.2.0-phase-4.5` (no observer of the downgrade); the churn surface collapses 7 → 1.
     GitVersion/release-please **rejected for now** — height-based version-per-merge
     contradicts DoD #3's "nothing public until the owner's Release", the payoff starts
     once 8.2's workflow exists (a named 8.2 input), conventional-commit inference
     mis-bumps phase-structured history, and `tag-prefix: v` collides with the `v4.0`–
     `v7.0` milestone tags.
     > *(**All four reasons are now answered, and release-please is IN** — Phase 8.6,
     > decision 1. Reason 1 (auto-publish contradicts DoD #3) → **`draft: true`**: a draft
     > Release fires no workflow, so the owner's click is still the go. Reason 2 (the payoff
     > starts once 8.2's workflow exists) → **it exists.** Reason 3 (mis-bumps
     > phase-structured history) → **`bootstrap-sha`** draws a line under all 580
     > pre-8.6 commits, plus the new commit contract. Reason 4 (`tag-prefix: v` collides
     > with the milestone tags) → **the milestone-tag namespace is retired.** **GitVersion
     > stays out** for reason 1, undisturbed. This is an append, not a retraction: **the
     > rejection was right on 2026-07-16** and it named, in advance, what would change it.)*
   - **THE HEADLINE — the review demonstrated a vacuous pass:** the nupkg type scanner
     passed GREEN while **blind** ("0 types clean" ×6, exit 0), violating the house rule
     this repo states in its own code — *a pin that cannot see its subject must never pass
     vacuously* — the same failure mode an in-code comment records EYE catching once
     before. Fixed with a two-arm positive control (non-empty + a real sentinel type per
     package), proven **non-redundant** by re-running the historical `return ,$names` bug:
     count=1 sails past the count arm; only the sentinel catches it.
   - **Mutation 4 corrected:** the design's SampleApp vehicle is structurally impossible
     (MSB4006 circular, quoted — a genuine finding), but the assertion is **provable** —
     Gate 1's Newtonsoft substitute had exercised the wrong branch (the allowlist, not the
     no-app-dependency tooth), now proven with an equivalent non-cyclic `BlazorNative.*`
     stub. Recorded as proven-with-an-equivalent-vehicle, NOT unprovable-by-construction.
   - **The four-copies finding (I-2):** only 1 of 4 shipped-set copies was pinned, and the
     roster's docstring claimed a pin that did not exist (false *and* unfalsifiable). The
     roster is **deleted** (the version pin enumerates src/ itself); the two irremovable
     copies (the .ps1, the out-of-solution ConsumerSmoke csproj) are pinned against the
     same enumeration. A fake seventh package now reds **five** pins instead of one
     greenable literal.
   - **Final counts:** .NET **557/0** (553 → 555 → 557; 23 + 132 + 402) · JVM **106/0**
     (untouched) · publish gates **unmoved** (win-x64: 4 IL2072 + 9 exports + the page
     probe; both bionic RIDs 4) · smoke green end to end (6 nupkg + 5 snupkg at
     `1.0.0-preview.1`, zero pack warnings, SourceLink `repository@commit` stamped,
     provenance ×6, BN0011 trip, ConsumerSmoke PASS — **the 8.0 API's first out-of-repo
     consumer**, RegisterPages laws proven from the packages alone). Device lanes
     untouched: **184**/**154** stand on 8.0's provenance. Review: Gate 1 PASS — 3 Important
     + 4 Minor (I-1/I-2/I-3 + M-1 fixed, M-4 accepted as-placed, the review's own M-2/M-3
     ledgered as accepted limitations; separately, 8.0's M-2/M-3 riders both closed here). See
     [design](../plans/2026-07-16-phase-8.1-design.md) +
     [conclusion](../plans/2026-07-16-phase-8.1-conclusion.md).
- ✅ **Phase 8.2** — the release pipeline, manual go (DoD #3) — *complete (2026-07-16)*
   - **One door, and every check in front of it.** `release.yml` — `validate` (**no key,
     ever**) → artifact → `push` (`needs: validate`, `if: event_name == 'release'`, the
     **sole** `NUGET_API_KEY` reference, **no checkout at all**, so *"it pushes only
     validated bytes"* is **structural**, not promised). The split exists for one fact:
     **the six-package push is not atomic, cannot be made atomic, and has no undo** —
     nuget.org has no hard delete, only unlist. Every **decision** lives in
     `scripts/release-preflight.ps1` (classifier + tag↔props assertion + the nuget.org
     preflight + an 8-row `-SelfTest` that runs on every PR), because YAML firing once
     per Release is the least testable code in the repo. **Zero library code, zero shell,
     zero wire.**
   - **THE HEADLINE — the `v8.0` hazard: the phase that builds the pipeline creates its
     own worst input.** DoD #6 tags `v8.0` to close M8, and the `release` event carries
     **no tag filter** — so an AdoNet.Async-shaped `${TAG#v}` would have turned that
     milestone announcement into **six packages pushed at version "8.0", permanently**.
     **Double-guarded and independently verified:** the classifier reads the tag's
     **shape** (milestone → announce + **skip**, exit 0 — reddening a legitimate
     announcement would train the owner to ignore reds on release runs), the assertion
     compares its **content** to the props; **the hazard survives removal of either**
     (milestone regex neutered → `v8.0` falls through to unrecognized → **RED**). The
     review built the adversarial set (`v8.0`, `v8.0.1`, `pkg/8.0`, `pkg/8.0.0`,
     `pkg/…+build`, `refs/tags/…`, whitespace, `pkg/`) — **no path from a milestone
     Release to a push**.
   - **`dotnet nuget push` has NO `--dry-run`** (verified against the live CLI) — so the
     DoD's "dry-run lane" became a **nuget.org-state preflight**: the only thing a real
     push can reject that no local step can know. Its own **vacuity trap** — all six ids
     404 today, so *every* current answer to "is it free?" is "absent" — is closed by a
     **two-arm positive control** (`newtonsoft.json` @ `13.0.3` = published, @
     `0.0.0-does-not-exist` = free), itself mutation-proven: already-published → RED;
     typo'd endpoint → RED *"HTTP 400 … not evidence the id is free"*; and **the offline
     arm proved itself for real** when the sandbox's DNS failed mid-gate.
   - **release-please: OUT — the re-evaluation reversed 8.1's REASON, not its verdict.**
     Not "too early": its payoff mechanism (**merge release PR → cut Release**) is
     verbatim what DoD #3 forbids, and its unit is the **commit** while this repo's is
     the **phase**. Reversal conditions named (component scopes **and** release cadence
     **and** draft-mode confirmed). **No CHANGELOG** — the Release body *is* the
     changelog; trigger = the **second** public release.
   - **The honesty deliverable — the PROVEN/UNPROVEN table (U1–U8), carried verbatim into
     the conclusion.** The real push cannot be tested (no key, nothing public, by
     decision), so the phase ships the arrows rather than a claim: **eight fail safe,
     SEVEN fail LOUD, and U8 (verdict propagation) is the quiet one** — an empty verdict
     **skips** `push` rather than redding it, **so the owner's first-Release check is
     "did `push` RUN?", not "was there a red?"**. **P1 is PROVEN** — run **29540566554**
     (`release / validate`, `pull_request`) **green**: the workflow runs on a real
     runner, **the paths filter SELECTS** (the one thing actionlint provably cannot
     check — a typo'd path passes green and silently narrows the lane to nothing), the
     self-test runs on GitHub's runner, and the preflight reaches nuget.org from GitHub's
     network. **The self-proving lane proved itself on its own PR.**
   - **Review: Gate 1 PASS — 3 Important, all applied.** **I-1** the P1 **ordering flaw**
     (a Gate 1 bar behind a Gate 2 deliverable — *the gates were wrong, not the
     mechanism*; fixed by opening the PR early) + the "no actionlint, no faith" wording
     that **disparaged the very evidence Gate 1 leaned on**; **I-2** U7/U8 missing from
     the table — the cross-job artifact hand-off and `needs.<job>.outputs` propagation,
     **both NOVEL to this repo**; **I-3** the hand-off's **precedent DID NOT EXIST**
     (`ci.yml` has **zero `needs:` edges**; the real precedent is `publish-so → emulator`
     in the advisory **nightly** lane). **The reviewer judged the honesty split directly
     and found it INCOMPLETE, NOT INFLATED — omissions of unproven arrows, never
     overclaims of proven ones.** The **false-belief sweep**: *"build-test uploads .so
     artifacts the shell lanes consume"* was never true — found and corrected in **four**
     places (root cause: `download-artifact` cannot read another **workflow's** run;
     **nothing consumes build-test's uploads** — they are diagnostics).
   - **Final counts:** .NET **559/0** (557 → 559; 23 + 132 + 404) · JVM **106/0**
     (untouched) · publish head **byte-identical** (no `src/`/`samples/` change, so the
     gates **could not have moved** — the review confirmed leaving them unrun is sound,
     not a shortcut) · smoke green with the new **pairing** tooth (**the counts stayed
     6/5 GREEN while Core shipped symbol-less** — pairing, not counts) · actionlint 1.7.7
     clean on all four workflows, five mutants caught (incl. `releases:`-for-`release:` =
     U1's exact shape). Device lanes untouched: **184**/**154** on prior provenance.
     **Nothing published; no tag created; no secret added.** See
     [design](../plans/2026-07-16-phase-8.2-design.md) +
     [conclusion](../plans/2026-07-16-phase-8.2-conclusion.md).
- ✅ **Phase 8.3** — the `dotnet new` template: app + Android shell (DoD #4) — *complete
  (2026-07-17)*
   - **`dotnet new blazornative`** — `templates/BlazorNative.Templates`, a real template pack
     on its **own feed** (`artifacts/templates`), **outside the shipped six** and outside the
     release path. `src/` membership is load-bearing: `PackagePurityTests` proves `src/` holds
     exactly the six, and **that proof is what licenses 8.1's props home** — a seventh csproj
     there un-licenses it, and the six's pins are **assembly-shaped** (type purity off the PE,
     a sentinel type per package, snupkg pairing) which a **content-only pack satisfies none
     of**. Joining would mean a special case in **five pinned places**, and **a special case is
     a hole in a pin**. The template's own feed is why the smoke's `6 nupkg + 5 snupkg` stays
     an *exact* count that means something.
   - **THE HEADLINE — two defects, both invisible to every pin, both found by DOING THE REAL
     THING.** **(1) The generated Android app did not compile.** `MainActivity` used a bare
     `R.layout.main` with no `import <namespace>.R`. AGP generates `R` into the `namespace`;
     Kotlin resolves a bare `R` against the **FILE's** package. **The repo's two match by
     COINCIDENCE** (`namespace = "io.blazornative.shell"` happens to equal its source package);
     **the template's differ BY DESIGN** — and that divergence **IS the byte-identity trick**
     that lets the shell's Kotlin be compared file-for-file while `namespace` is the user's app
     id. **So the trick had a hole exactly where the design didn't look.** **All nine .NET pins
     were green; only `assembleDebug` saw it** — precisely why the design chose a **real
     compile** over `gradlew tasks`. **DoD #4's own sentence ("runnable end-to-end") was unmet
     until this landed.** *Byte-identity to a reference is not correctness when the reference's
     correctness depends on a property the copy deliberately changes.* Fixed with an import
     rewritten by `finalApplicationId`'s **existing** `replaces` (**no new symbol**), chosen
     over changing the namespace **because that moves the trap into the user's code**.
     **(2) `.gitignore` was swallowing `templates/.../build/BionicNativeAot.targets`** — every
     generated app would have shipped with **no NDK shim → no bionic publish → no APK** — and
     **a byte-identity pin cannot see a file git never committed.** Found by construction; the
     second trap got right too (`template.json`'s `exclude` narrows to `**/build/**/*.jar`, not
     `**/build/**`, which would have re-swallowed it at *generation* time).
   - **THE CENTRAL PROOF — the trim line, proven on GENERATED output.** A text pin proves *the
     line is in the file*, not that the app survives ILC — and **8.0's own line was found
     missing by a PUBLISH, not by a READ**. So `scripts/template-smoke.ps1` **packs → installs
     from the NUPKG** (the real shipping path) **→ generates → restores** (temp cache,
     provenance ×3) **→ publishes → `assembleDebug`**. Green: **`IL2072: 4` · `Exports (9)` ·
     `probe 'BnStarterPage': present (3838 KB)` · `TemplateSmokeApp-debug.apk (15590 KB)`**.
     **The delete-the-line mutation reds arm 1 AND arm 3** (`IL2072: 0`, `probe: ABSENT`, 3592
     KB) — **and arm 2 STAYS GREEN**, because the 9 exports ride out of the *referenced*
     Runtime assembly and survive a whole-module trim of the app. **Arms 1–2 are facts about
     the LIBRARIES; only the probe is a fact about the USER'S CODE — that is why arm 3
     exists.** The step evaluates **all three arms before failing**: the trio is a *signature*,
     and a fail-fast at arm 1 could never have quoted arm 3.
   - **The decisions as proven:** the version is a **pinned MIRROR, not a wildcard** — the CI
     lane restores from a local feed holding **one** version, so `1.0.0-preview.*` always
     resolves and **the drift is invisible on CI**: a **vacuous pass**, 8.1's headline, **not
     twice**. **`$(AssemblyName)`** in the trim root (MSBuild does not validate a root name;
     verified on hostile names → `"Identity": "Weird.Name.With.Dots"`). The guard order flipped
     in **both** copies, behaviour-identical **verified at the mechanism**. **The FOURTH Yoga
     pin** (android=ios=ci=template=**3.2.1**) — without it a generated app lays out
     differently from **both** shells, silently. The lane lives **inside `build-test`** — **no
     fourth required check**, ~1.8 min local / ~3–5 min CI against a 45-min timeout, and
     **zero extra publishes** (`build-test` already publishes both bionic RIDs, so
     `-PappPubRoot` gets a real APK for free).
   - **Review: 1 Critical + 1 Important + 3 Minor — all fixed.** **C-1** is the headline.
     **I-1 — the shell pin was a ROSTER and did not know how many files it SHOULD pin**, proven
     live with **three mutations ALL GREEN** (roster 15→1; a new `src/` shell file the template
     never gets; **7 unrostered template files deleted** — `gradlew`, the wrapper JAR,
     `AndroidManifest.xml`, `BnStarterPage.razor`… **a `dotnet new` app missing its wrapper JAR
     is a tree whose FIRST command fails, and it would have shipped**) — violating **the file's
     OWN cited rule** ("never a roster"). **The fix pass then found the reviewer's prescribed
     fix insufficient for the reviewer's own class** (a manifest pin closes only the *deletion*
     mutation) and closed it **from three sides**: a **32-name content manifest** enumerated
     from disk and **matching the pack's own glob** (so **it IS the nupkg's inventory**), the
     shell set **DERIVED from the tree** (**15 → 19** — revealing `gradlew`/`gradlew.bat`/the
     wrapper JAR/`gradle-wrapper.properties` were byte-identical copies **nothing compared at
     all**), and the **repo-side** pin. **And the root cause the review missed: the design's
     split table filed the gradle wrapper as TEMPLATE-OWNED — that wrong row is WHY the roster
     never listed those four files. A wrong row in a table became a hole in a pin: the
     anti-roster argument, restated.** **M-1** the guard-order pin was **comment-blind** (the
     bug present + a comment naming the call → **PASSED**: *the pin was finding its own
     documentation and calling it code*); **M-2** a floor of 5 under a real count of 6 → a
     **named set** (*a count names a number and a set names the file*); **M-3** the prose
     staleness is **TWO** spots (`MainActivity.kt:33` and **`:58`, which contradicts the code
     134 lines below it**) — ledgered with the principle: **excisions we already need are free;
     new excisions are new holes**.
   - **The iOS doc** (`docs/ios-shell-setup.md`) — **its honesty is that it REFUSES to
     transcribe.** `project.yml` links against `$(SRCROOT)/vendor/…` and names no publish
     directory and no app anywhere; **the only thing that populates it today is CI** (~90 lines
     of bash in two workflow steps). A transcription would be a **fourth copy** that rots the
     day `ci.yml` moves. It points at what **`ios-build` compiles every PR** — a **required**
     check, so **the referenced material is kept true BY A GATE, not by prose discipline**.
     Three claims verified with real line numbers (`HostViewController.swift:60` hardcodes
     `"BnDemo"`, twin at `BnRuntime.swift:184`; the ATS exemption at `Info.plist:44-48` exists
     only for the fixture server) **and one correction: the design cited `AppleShellBridge.swift:102`
     — that is the doc comment; the code is `fetchBegin` at `:106`, `return -1` at `:108`.**
   - **Final counts:** .NET **570/0** (23 + 415 + 132; **559 → 568 → 570** with provenance) ·
     JVM **106/0** untouched · publish gates **re-quoted clean** after the head moved
     (`SampleAppPages.cs`): **4 IL2072, 9 exports, pages present, DLL 4217 KB — no
     re-baselining** · consumer smoke still exactly **6 nupkg + 5 snupkg** · template smoke
     **PASS** · actionlint clean · zero-warning bar holds. Device lanes untouched:
     **184**/**154** on prior provenance. **DoD #4 closes with its arrows NAMED** — **U1
     CLOSED** (`dotnet new search blazornative` → *"No templates found"*), **U3 mooted** by the
     generated-output probe; **U2** (the CI APK carries the sample's `.so`) and **U4** (no lane
     executes the iOS procedure) stand; **U6 stands and matters — proven on the CI runner, not
     on a stranger's laptop.** **Nothing published; no tag created.** See
     [design](../plans/2026-07-17-phase-8.3-design.md) +
     [conclusion](../plans/2026-07-17-phase-8.3-conclusion.md).
- ✅ **Phase 8.4** — the docs site: Docusaurus + GitHub Pages (DoD #5) — *complete (2026-07-17)*
   - **The site exists** — `website/`, Docusaurus **3.10.2**, scaffolded from the owner's **live**
     AdoNet.Async mirror: **41 pages**, `onBrokenLinks: 'throw'` **and `onBrokenAnchors: 'throw'`**,
     no versioning, no blog, no i18n, **no search** (assessed, not waved: Algolia needs a live URL
     and an application, so it **cannot be applied for until U1 closes**; ledgered with a trigger —
     >30 pages, or the owner asks). **`docs.yml` builds on PRs and deploys on main, and is
     ADVISORY** — the three required gates keep their names and contexts; a fourth required check is
     a branch-protection change DoD #5 does not ask for.
   - **THE HEADLINE — a phase about stale copies that KEPT CATCHING ITSELF.** **(1) The generator
     lied during design.** xmldoc2md against `bin/` → **`Generation: 10 succeeded, 0 failed` — exit
     0, green — and ZERO components.** `Microsoft.AspNetCore.Components.dll` is not beside the
     assembly → `ComponentBase` will not resolve → **every derived type drops SILENTLY**. Against a
     **publish** output: **26**. ***10 vs 26 is invisible to anything that does not count*** — the
     fourth arrival of 8.1's `return ,$names`, 8.1 I-3's blind scanner and 8.3 I-1's roster, by a
     new door. **It is not a risk that was mitigated; it is a defect that already happened, on this
     machine, during design — found by counting.** **(2) Pin 2 read as ON and was OFF, TWICE:**
     `src/Directory.Build.props` imports **before** the project body, so
     `{BnEnforceDocCoverage:true, NoWarn:…;CS1591}` — **true and suppressed anyway** (fixed with
     `src/Directory.Build.targets`); then **STILL not a pin**, because `ci.yml` builds without
     `-warnaserror` and nothing set `TreatWarningsAsErrors` — CS1591 would have been **8 warnings in
     a lane that exits 0**. ***A pin's costume on a pin's absence.*** **(3) Pin 2's guarantee covered
     exactly HALF the parameter surface** (review S1-1): **the Razor generator emits `#pragma warning
     disable 1591` at line 3 of every `*_razor.g.cs`**, and `@code`-block `[Parameter]`s live inside
     it → **CS1591 is structurally blind**. Deleting `BnSlider.Value`'s summary → **0 errors, 4/4
     pins green, and the property `@bind-Value` targets GONE from the shipped XML**. Closed by
     `EveryParameter_CarriesADocComment`. **(4) `onBrokenAnchors` defaults to `'warn'`** — anchors are
     **half** the internal-link surface, and **the reference is GENERATED from `<see cref>`→anchor
     links**, so the site's largest anchor body is machine-written from doc comments nobody
     proofreads; **Gate 2 fixed five at the source cref and nothing kept them fixed**. Now `'throw'`
     (Docusaurus's own default carries `// TODO Docusaurus v4: change to throw` — **v4's behaviour
     adopted early rather than inherited late**).
   - **THE COUNT THAT WAS TRUE OF SOMETHING ELSE — the phase's emblem.** **"21" was TRUE** as *21
     documented types* (27 − 6 headless razor components) **before Gate 2's editorial pass**. It was
     then **transplanted into three files as "21 components"**, where **it was never true of
     anything**. Measured: **15 concrete `ComponentBase` types, 26 public types, 196 `[Parameter]`
     properties** (`ci.yml`'s own recorded Pin 1 mutation says *"MISSING 15 OF 15 COMPONENTS"*, which
     is how we know). **The original measurement did not rot — it was COPIED OUT OF ITS MEANING**,
     the exact failure mode the design is built around, landing on the design. **And "192" was wrong
     too:** it came from `grep '[Parameter]'`, which **cannot see `[Parameter, EditorRequired]`**
     (BnList declares **four**; the review read BnList as **2**, the assembly says **6**). **The fix
     pass's pin DERIVED 196 on its first run, because it reflects instead of grepping** — and **the
     review had reproduced the design's number and reconciled to it, inheriting the same blind
     pattern**. The blind half is **exactly 50% (98/98)**, not the 51% computed. *A number is not
     measured until the thing that reads it can see every form it takes.*
   - **THE DocFX ANSWER, as the owner asked for it.** **DocFX genuinely wins the free API
     reference** — native .NET, ingests assemblies + XML docs, no glue, auto cross-linking; **for a
     repo whose reference surface IS .NET types that is the most relevant feature either tool has,
     and Docusaurus lacks it at any price.** **Docusaurus wins that the owner already runs it** (one
     toolchain, one CI shape, one thing to upgrade) **and a docs site is 80% prose**. **What
     MEASURING changed, and why it is not close:** the XML docs were **already COMPLETE** (8 gaps,
     all `BuildRenderTree`) — **so nothing was traded away; 8.1's premise that "doc coverage is
     8.4's editorial work" was WRONG. Coverage was done; VOICE was the job.** And their content was
     **repo-voiced**: `BnTheme` cited *"Phase 3.4 design §4"*; `BnView` said *"since Phase 3.4 Gate
     1"*, *"the BnDemo goldens stay byte-identical"* and *"Razor awaits .razor compilation (M6)"* —
     **which was not merely dated but FALSE**: `<BnInput @bind-Value="_text" />` is live in
     **`BnDemo.razor:51`**, so four component pages would have told strangers the framework cannot do
     what the sample app does on line 51. **DocFX would have published that phase history exactly as
     faithfully** — a generator is a printing press. **Both tools needed the same editorial pass on
     the same XML. DocFX saves the PLUMBING, not the WORK** — and against a toolchain the owner
     already knows, **plumbing is the cheaper thing to give up.**
   - **THE ONE-HOME RULE AS SHIPPED — GENERATED / LINKED / OWNED.** ***"Kept in sync is not a
     home."*** **The site NEVER includes — it POINTS.** Docusaurus *can* read outside its tree
     (`docs.path`), so INCLUDE was available and **rejected**: it makes the site's build depend on the
     shape of contributor docs and produces a second *rendering* of a doc written to be read in the
     repo — **it buys nothing a link does not**. **8.3's iOS-doc precedent, generalized: *prose a gate
     does not keep true should POINT, not COPY*.** **The component reference is GENERATED**
     (`scripts/generate-reference.ps1` → xmldoc2md against a **publish** output → **27 MDX** into a
     `.gitignore`d dir) **and never committed** — the `///` next to the code stays the one home; **if
     the copy need not exist, the pin for it need not exist**. `docs/plans/` links **as a class**; the
     parity page **states the claim and links** 6.3 §parity + `ShellFrameTableDriftTests` rather than
     reproducing the 10-row table. **Reviewer-audited: the site states NO number a gate owns** — no
     counts, no versions, **no Yoga literal**. *A number on a page nobody re-runs is a number that is
     already wrong.*
   - **GATE 1's BEST CATCH — a permanent 404 INSIDE a package.** The design named **ONE** inbound link
     to the moved docs; **there were EIGHT**. The other seven are **`helpLinkUri` values in the
     analyzer sources** — *the string a consumer's IDE opens from a BN squiggle*. **Deleting
     `docs/analyzers.md` per the fates table would have shipped a permanent 404 to every user of every
     BN rule, at the moment they are already confused.** Re-pointed — and now **PINNED**
     (`AnalyzerHelpLinkDriftTests`, review S2-2). They were correct; **nothing kept them correct**
     (`grep -rln helpLinkUri tests/` returned **nothing**). **They ship INSIDE a nupkg and are
     absolute external URLs: the ONE link class a consumer's IDE resolves that no site build can ever
     see** — `onBrokenLinks`/`onBrokenAnchors` check the links the *site contains*, not the ones
     pointed *at* it from a released package, and **a wrong one is a permanent 404 for everyone who
     installed that version; redeploying the site cannot fix it**. **Both sides derived** (subjects
     reflected from `SupportedDiagnostics`; anchors parsed from the page **with code fences skipped**
     — it opens with `#pragma warning disable BN0004` inside one, which a naive `/^#/` parser mints an
     anchor for; the base composed from the site's own `url` + `baseUrl` + `routeBasePath` + the file's
     name, so **not one segment is transcribed**). **Its `baseUrl` mutation reds all seven at once — U2
     from the package side.**
   - **The design-corrections** (the review judged **15 of 16** right — the corrections are the
     record): no `prism-razor.js` (it is **`prism-cshtml.js`**; razor is an alias); **Gate 1 cannot own
     the sidebar** (the autogenerated category needs Gate 2's generated dir); **`generate-reference.ps1`
     has exactly TWO callers** — the site's `prebuild` and Pin 1 — ***"had the lane and the pin run
     different pipelines, the pin would be green while the lane went blind"*** (**the review called this
     the strongest architectural call in the phase**); the script **asserts NOTHING about
     completeness**, so Pin 1's mutation proves **Pin 1**, not a guard; **GitHub Actions has no YAML
     anchors** (the two filters are duplicated by construction, kept identical); **`format: 'detect'`**
     (MDX rejects the generator's `<br>`); **the paths filter must be wider than `website/**`**
     (+`Directory.Build.props`/`.targets` — ***"they decide whether the XML exists at all"***);
     **Pin 3 scans the PUBLIC SURFACE, not the file** (the shipped XML also documents internal types —
     `BnItemsJson`, `BnListWindow.Compute`, `BnPicker.Clamp` — that the generator drops; **a whole-file
     regex would red on maintainer docs doing their job and *teach the next author to delete
     engineering truth to go green***); **Pin 3's own mutation CORRECTED the pin** (`/\bgolden\b/`
     **cannot match "goldens"**, the plural the repo writes — 3 of 4 fired; the boundary is gone).
     **THE 16th: the design asked for an IMPOSSIBLE mutation** (*"rename a component ⇒ Pin 1 red both
     ways"*) — **Pin 1 derives BOTH sides**, so a rename moves the type and its expectation together:
     **green, correctly, and by design**, exactly as its own doc comment claims. Satisfying it would
     need **the hand-maintained roster 8.3's I-1 forbids**. ***STRUCK, with the reason. The mutation was
     mis-specified, not the pin.***
   - **Review: PASS with 2 Important + 8 lesser — ALL applied, none deferred. And THREE PRESCRIPTIONS
     THE FIX PASS REFUSED, CORRECTLY** (worth recording: **the reviewer is strong and was still wrong
     three times**): **reusing `PublicSurfaceDocs()` for S1-1 would have reddened 124
     correctly-documented properties** — it returns `member.Value`, and **an inheritdoc-only member's
     Value is the EMPTY STRING**, indistinguishable from undocumented (**124 of the 196 are documented
     that way**, overwhelmingly BnView's flex vocabulary re-exposed — demanding a hand-written summary
     each would demand **the 124 copies this repo exists to refuse**); **`navbar.logo.to` is invalid** —
     **the build refuses it** (*"navbar.logo.to is not allowed"*): `to` is for navbar **items**, the
     logo schema takes `href` only, so **the diagnosis was right and `href: '/'` is the remedy, and the
     build is the pin that said so**; and **the "192" reconciliation**. **S2-3** also found **two more
     baseUrl copies inside the file the one-home rule is about** — the navbar logo's hardcoded
     `href: '/BlazorNative/'` **WORKED, and only by luck** (`addBaseUrl` skips prefixing when the url
     already `startsWith(baseUrl)`): **move the site and that guard stops matching** and the logo
     becomes `/Foo/BlazorNative/` and 404s. **U2's blast radius, from inside the config.**
   - **THE SEVENTH PACKAGE** (Gate 3's find — **no ledger had noticed**): 8.1 declared
     `src/Directory.Build.props` **the ONE metadata home**; **8.3 then created
     `templates/BlazorNative.Templates` OUTSIDE `src/` DELIBERATELY** — a seventh csproj inside
     **un-licenses** the props (**the shipped-set pin is what makes that home legal**) — so it carries
     its own `PackageProjectUrl` **by necessity**, and it was **still pointing at the repo while the six
     moved to the site**. ***Shipping 6-of-7 is not a rule, it is a coincidence waiting to be noticed by
     a user.*** Split the same way Gate 3 split the six: **`RepositoryUrl` = where the source is;
     `PackageProjectUrl` = where the docs are** — **verified in the PACKED nuspec rather than the
     csproj, since the pack is what a user gets** (a props edit that never reached a package would have
     read as done). **Also Gate 3's:** the footer label **`Source: <repo>`** re-pointed at a docs site
     would read ***"Source: a site that is not the source"*** — **a fact made wrong by the act of fixing
     it**, this phase's own failure class arriving through the door marked "mechanical". Now **`Docs:`**;
     nothing is lost — **nuget.org still renders Source from the nuspec's `<repository>`**, which the
     smoke already interrogates as `repository@commit`.
   - **FOUND ONLY BECAUSE SOMETHING FINALLY LOOKED:** the social-card SVG's tagline **overflowed its own
     1200px viewBox**, clipping the final "s" from "views" — SVG text does not wrap, and **nothing had
     ever rendered the file**, so **nothing had ever shown it**. And **`og:image` as an SVG renders NO
     preview on any social platform** (X, Facebook, LinkedIn, Slack — **all require a raster**): a link
     posted as a bare URL would have unfurled *nothing*, **with the tag present and the file resolving
     200**. **Decision 6 had already learned this for NuGet ("JPEG/PNG only, SVG unsupported") and it
     did not transfer.** Both fixed; **the card is a PNG**, the SVG stays as the vector source.
   - **The Gate 3 sweep — and the design was the one that was wrong.** The four counts
     (333/83/111/72 → **577/106/184/154**) were taken **from their own gates, not from the design**,
     which cited `ci.yml:1016` and `ci.yml:1273`; **the gates are at `:1076` and `:1333`**. ***Two of
     four line numbers rotted within a day of being written, in the document arguing that copies
     rot.*** The table now cites **WORKFLOW → JOB** — stable and greppable — and **never a line
     number**, **and it says it is a copy**. `GITHUB-SETUP.md`'s Pages section **refused to transcribe
     the paths filter**: the draft was **WRONG BEFORE IT WAS SAVED** (five entries against the seven
     `docs.yml` carries) — *a doc misquoting the filter it exists to explain, in the section about
     stale copies* — so it explains **why** the filter is wide and **sends the reader to `docs.yml`**.
     **Falsified by M7, found by reading the CODE rather than the ROADMAP:** *"Placeholder/OnError/
     ContentMode — each gets its own design in M7"* (**all three SHIPPED in 7.5**) and *"no onScroll…
     it needs its own design"* (**7.2**); two stale demo-page rosters **DELETED, not re-typed** — their
     home is `SampleAppPages.cs`, and *re-typing nine names that would be ten next phase is the defect,
     not the fix*.
   - **Final counts:** .NET **577/0** (Renderer **132** + Analyzers **25** + Runtime **420**;
     **570 → 574 → 577** with provenance; re-run at close: 25 / 132 / 420, 0 failed / 0 skipped) ·
     JVM **106/0** untouched · **device lanes untouched** (**184**/**154** on prior provenance — **no
     wire/ABI/golden/shell change**) · **publish gates unmoved STRUCTURALLY, argued not re-quoted**
     (`Directory.Build.props`/`.targets` exist **ONLY under `src/`**; the publish head is `samples/`,
     so **MSBuild's upward search finds nothing** — the XML docs, the CS1591 flip and the icon metadata
     never reach it; 4 IL2072 / 9 exports stand) · **smoke PASS: 6 nupkg + 5 snupkg**, zero pack
     warnings, nuspec + inventory ✓ ×6, **`icon.png` at the package ROOT**, and **it printed the
     packaged link live** (`warning BN0011: … /docs/analyzers#bn0011`) · **fresh-clone `npm run
     build`** (generated dir + `.docusaurus` + `build` deleted): `Generation: 26 succeeded, 0 failed` →
     **27 files** → **[SUCCESS], 41 pages, 0 warnings, 0 broken links, 0 broken anchors**, exactly
     **one** baseUrl-aware `og:image` · **actionlint 1.7.7 clean, all workflows** · **the icon: pack IS
     the pin, verified by RUNNING it** — **`error NU5019: File not found`, exit 1**, ***not NU5046 as
     three places claimed***: the `<None>` carries **no `Exists()` guard**, so the **item-level**
     failure fires before pack reaches the check NU5046 names (the load-bearing claim — *the pack is
     the pin* — is **VERIFIED TRUE**; only the code was wrong).
   - **DoD #5 closes with its arrows NAMED (U1–U7).** **U1/U2 stand and matter: NOTHING RENDERS until
     the owner clicks Settings → Pages → Source: GitHub Actions** (`has_pages: false` today), **and U2
     is THE QUIET ARROW — a wrong `baseUrl` builds GREEN, deploys GREEN, reports success, and serves a
     STYLELESS site; no local build and no workflow can see it. The owner's first check is a LOOK, not
     a red.** Every re-pointed link (**7 `helpLinkUri` + the twelve README links + the template's**)
     **404s until that click — bounded** (nothing publishes without the owner's Release; the interval is
     one setting long) **and strictly better than the old targets, which 404 FOREVER**; **the root
     README's Documentation link is the ONE exposure that argument does not cover** — the repo is
     public — **named rather than smuggled**. **U3 stands: Pin 3 catches phase history; it cannot catch
     dull, wrong-level or unhelpful — taste is unpinnable**, and **the review found it live**
     (`BnImage.cs:291`'s maintainer parenthetical shipping to a public page, carrying no banned word;
     cut). **U7** (the card's unfurl) is **decision 6's lesson arriving a second time**. **Nothing
     published; no tag created; no secret added — this phase publishes a website and nothing else, and
     does not publish that until one setting is clicked.** See
     [design](../plans/2026-07-17-phase-8.4-design.md) +
     [conclusion](../plans/2026-07-17-phase-8.4-conclusion.md).
- ✅ **Phase 8.5** — hygiene + M8 final audit + close (DoD #6) — *complete (2026-07-17)* — *(this
  line planned `→ v8.0`; Phase 8.6 cancelled the tag — see the retirement note at the top of this
  file and the [M8 audit addendum](../plans/2026-07-17-milestone-8-audit-addendum.md))*
   - **ALL SIX DoD PASS — [final audit](../plans/2026-07-17-milestone-8-final-audit.md)**, every row
     **re-verified LIVE at the tip, not cited** (the M7 audit's method, verbatim): .NET **580/0**
     (132 + 25 + 423) · JVM **106/0** across 19 suites via `--rerun-tasks` (**27 executed — a cached
     green is not a re-run**) · publish gate **4 IL2072 + 9 exports off dumpbin + the page probe** on
     a CLEAN ILC pass (DLL **4217 KB**, unmoved) · smoke **6 nupkg + 5 snupkg** at the one version
     literal, `repository@commit` at the tip · reference **`Generation: 26 succeeded`**, components
     present · `release-preflight -SelfTest` **8/8, exit 0** · template's **generated output** clean
     + **APK 15590 KB** (run 29554045138) · **Yoga 3.2.1 × FOUR pins** printed equal by the required
     lane · branch protection == exactly the three contexts · **iOS 154/0 AT `6afd8af`** (run
     **29554540199**) — main's exact tip.
   - **THE ABI DID NOT MOVE AND NEITHER DID THE SHELLS' SOURCE.** `git diff v7.0..HEAD` over both
     shell trees touches **zero** `.kt`/`.swift`/`.h`/`.mm` — only `project.yml` (**comment-only**)
     and `build.gradle.kts` (8.0's publish-head retarget). **The device baselines therefore stand on
     8.0's provenance, not v7.0's** — which is why 8.0 re-ran both. **M8 added no wire vocabulary at
     all**; 9 exports / 72-byte bridge / thirteen NodeTypes verified on all three mirrors.
   - **THE HONESTY ROWS.** **DoD #2 said five packages; SIX ship** (Http — shorthand drift, corrected
     8.1), **plus a SEVENTH** pack 8.1's one-metadata-home rule **structurally cannot reach** — the
     rule's true scope is **one home for the six; the seventh agrees by pin-less discipline**.
     **DoD #3 says "dry-run"; `dotnet nuget push` HAS no `--dry-run`** — a state preflight shipped
     instead: *the DoD's word is wrong; the thing is better than the word*. **DoD #5's "~20
     components" counts nothing** — re-measured: **15 / 26 / 196**, and **the blind grep reproduces
     at exactly 192**.
   - **THE HYGIENE LEDGER, ITEM BY ITEM.** **DONE** — the README's four counts + the Yoga literal are
     **gate-held** (`ReadmeDriftTests`, +3, required lane; both sides derived **from the `if`
     CONDITION, never the step's `name:` prose — this file's own header read "92 JVM" for four
     milestones**; the roster knows its size, 8.3's I-1; five mutations run and quoted). ⚠ **The
     literal-deleted mutation went GREEN on its first run: the paragraph explaining that the number
     has ONE home had named the number.** A third copy minted inside the sentence about not copying —
     **8.4's Gate 3 author did the identical thing.** **DEFERRED** — the KDoc sweep + map extraction
     (**one item**; the clean fix retires 8.3's brittle excision and costs a Kotlin change + a **184
     device re-run**; **trigger: before the first Release that publishes the template pack** — U5
     bounds it, the pack is not on nuget.org); `BionicNativeAot.targets` → Runtime's `build/` (costs
     the smoke's inventory tooth). **ACCEPTED, PREMISE FALSE** — 8.4's *"~15-min local Runtime lane"*
     measures **4 s cold**; the 15 min was the solution BUILD. ***A cost never measured, carried into
     a ledger, about to justify weakening a pin — this milestone's own failure mode arriving in a
     document about it.***
   - **U1 OBSERVED, NOT PREDICTED:** `/pages` → **404**; `Deploy Documentation` at main's tip is
     **`build: success` / `deploy: failure`** with the exact legible error 8.4 promised. **Nothing
     renders until the owner clicks Settings → Pages → Source: GitHub Actions**, and **U2 is the
     quiet arrow — the first check is a LOOK, not a red.**
   - **`v8.0` PUBLISHES NOTHING** — re-run live, the classifier reads it as a milestone tag and
     **announces + skips, exit 0**; a `pkg/<semver>` Release is the only publishing shape. **Nothing
     published; no tag created; no secret added.** See
     [final audit](../plans/2026-07-17-milestone-8-final-audit.md).
     > *(Superseded on the same day, and left standing as the record of what 8.5 measured:
     > **Phase 8.6 inverted this arm — `v8.0` is now RED, not announce-and-skip**, and the
     > `pkg/<semver>` namespace it names as "the only publishing shape" was itself retired in
     > favour of `v<semver>`. The self-test that was **8/8 with `v8.0 → SKIP`** is now **9/9
     > with `v8.0 → RED`**. **8.5's measurement was correct against the machine it measured**;
     > 8.6 changed the machine. See the
     > [M8 audit addendum](../plans/2026-07-17-milestone-8-audit-addendum.md).)*
- ✅ **Phase 8.6** — the release automation — *complete (2026-07-17, **after** M8's close; closes no
  DoD — it succeeds the audit rather than re-opening it)*
   - **release-please authors the version; the seven milestone tags are DELETED.** The
     **manifest** (`.release-please-manifest.json`) is the only file into which a version is ever
     *decided*; `src/Directory.Build.props`' `<Version>` is its **first mirror** and stays the
     build's only truth. **One author, six mirrors, seven literals, four files** — 8.1's "ONE
     literal" was always "one literal in `src/`". `release-please.yml` has **one job and it opens a
     PR**: no publish job, no `needs:`, and it never mentions the key (**the reference's own
     release-please.yml pushes six packages on merge with no click — copying it destroys DoD #3's
     law in one paste**; `ReleaseWorkflowPinTests`, written in 8.2 for another reason, already reds
     on it).
   - **THE HEADLINE — 8.2 wrote this phase's test in advance, and the owner waived it.** 8.2
     rejected release-please and named **three** conditions that would reverse it, *all three must
     hold*: (1) commit convention → component scopes — **holds**; (2) releases frequent enough that
     hand-writing the body is a chore — ❌ **does NOT hold, measured: `gh api …/releases` → 0.
     Nobody has hand-written one, ever**; (3) draft mode preserves the manual go — **holds, proven
     here**. **The owner waives #2. That is a VALUATION, not a discovery** — 8.2 named this exact
     config (`draft: true`) and judged its value insufficient against a measurement still true
     today. *A reversal that pretends to be a discovery is flattery.*
   - **What release-please actually buys — NOT the version.** Traced through `prerelease.ts` **and
     executed**: at `1.0.0-preview.1`, `fix:`/`feat:`/`feat!:` **all** produce `1.0.0-preview.2`.
     `isPreMajor = major < 1`, so both of the reference's `*-pre-major` flags are **dead no-ops** at
     major=1 — **and at the reference's own 1.3.3**, so mirroring it faithfully imports two no-ops
     (omitted: *config that cannot fire is a comment pretending to be a decision*). **The version is
     a COUNTER; the commits compute the CHANGELOG.** ⚠ **The graduation trap:** `Release-As: 1.0.0`
     needs a **config change too**, or **all three** commit types silently re-enter preview
     (`1.0.1-preview`/`1.1.0-preview`/`2.0.0-preview` — the design named only `fix:`; Gate 1
     corrected it by executing). **Nothing warns; every pin stays green while the version goes
     backwards.** Sited at `GITHUB-SETUP.md`'s graduation section, **where the person typing
     `Release-As` is standing**.
   - **P10 PROVEN — the phase's one belief became an observation.** Draft created (`draft:true`,
     `published_at:null`) → `release.yml` runs **byte-identical** before/after; **runs ever
     triggered by `release`: 0**. **Bonus: `--cleanup-tag` → "Reference does not exist" — a draft
     does not even CREATE the tag**, so it cannot fire a tag-push trigger either. ⚠ **And Gate 2 did
     this with the key LIVE** (`NUGET_API_KEY` set 06:27:40Z, mid-phase): **the "no key ⇒ no
     publish" backstop was gone, so it PROVED the guards instead of leaning on the key's absence** —
     the probe used a deliberately non-publishing shape whose failure mode is **the classifier doing
     its job** (`class: unrecognized`, exit 1, *"Nothing was published."*).
   - **The dry-run caught a crash Gate 1 would have shipped.** A **bare path** in `extra-files` lets
     the **FILE EXTENSION** pick the updater — `.json` → `CompositeUpdater(GenericJson, Generic)` →
     strict `JSON.parse` → **threw at line 48 col 42 of `template.json`, exactly where the
     annotation comment starts.** ***release-please would have crashed on EVERY run — no release PR,
     ever.*** The other three files reached the right updater **by accident of their extensions**.
     **Decision 3's "one updater kind everywhere" was true for three by luck and false for the
     fourth**; the object form (`{"type":"generic","path":…}`) makes it true **by construction**,
     applied at all four (*depending on a third-party tool's ignorance is not a design*). Pinned by
     a test carrying **no copy of release-please's dispatch ladder** — *a third party's table
     drifts*.
   - ⚠ **THE LINE WRAP DECLARED A BREAKING CHANGE.** The dry-run's changelog emitted
     `### ⚠ BREAKING CHANGES / * release: footers.` — **`004179f`'s body, hard-wrapped at 80 chars,
     pushed the token to column 0 in front of the word "footers."** **Decision 5's premise is HALF
     true: subjects are discarded under squash; BODIES ARE NOT** — they concatenate (the setting is
     `COMMIT_MESSAGES`) and release-please parses them. A **release-as** token at column 0 in the
     **last paragraph** → `Version.parse` → ***that becomes the released version***. So *"never a
     wrong version"* is **exact about the subject, not the body**.
   - **The footer check** (`scripts/footer-check.ps1`): **a PR's commit BODIES may declare a release
     footer only if the PR's TITLE declares the same thing** — it asserts **subject/body AGREEMENT,
     not intent**. **No label**, and the reason is the failure itself: ***a label is a human
     attesting to their own accident, and `004179f`'s author would have applied one without
     hesitating.*** ⚠ **"Column 0" is measurably the WRONG boundary** — indentation, tabs, `* `
     bullets, **lowercase** and **a missing colon** all still produce a note; **the naive check
     passes four real hazards** (the brief and the design both said column-0; Gate 3 measured
     against the real parser and corrected it). **It catches `004179f` on the real commit** (*"body
     line 28 … exit=1"*), **reds exactly one of the branch's 12 commits**, and **Gate 2's commit —
     which discusses these tokens at length — passes**. ***Then it caught its own author***: Gate
     3's final commit tripped it, **in the commit whose body claimed its bodies were clean**; fixed
     as the RED prescribes (re-wrap; never touch the title). **Self-test 14/14.**
   - **The classifier: SKIP → RED.** 8.2's SKIP rested on **one** premise — *a milestone Release is
     legitimate* — **and this phase deletes that premise.** 8 rows → **9** (1 PUBLISH, **8 RED, 0
     SKIP**); `skip` leaves the vocabulary, so `release.yml`'s `verdict != 'skip'` guard is **deleted
     rather than rewritten**. **M3′ proves the guard-count is real, not arithmetic: with SemVer
     validation neutered AND the legacy arm deleted, `v8.0` is STILL RED** — guard 3 holding alone.
     **`v8.0`'s defence went from 2 guards to 4.** *Converting arm 1 from SKIP to RED does not remove
     a guard; it makes the first one louder.*
   - **The tags are gone, and the machine did not notice.** `git push origin --delete v1.0 … v7.0` +
     the locals, on the owner's **fresh go** at the moment it would happen. **Both tag lists are now
     empty**; `git checkout v6.0` fails, and **the standing note at the top of this file is the named
     place that explains it**. ***Not one line of the classifier changed*** — it reds on a tag's
     **shape**, never on a tag list, which is the retirement-vs-emptying claim proving itself.
   - **The sweep's honesty.** The design's `33` was wrong twice **and its pattern was wrong in BOTH
     directions**: `v[1-7]\.0` counts `v1.0.0-preview.2` — ***the one shape that publishes*** — as a
     milestone tag; the obvious fix **under-counts** `git diff v7.0..HEAD`, a real reference. Precise:
     **35 → 29**. ⚠ **"Re-grep to zero" is the WRONG BAR** — unreachable and self-contradictory
     (**decision 7 MANDATES a note spelling `v1.0`–`v7.0` in the doc its Gate row forbids it**; zero
     would delete the note whose job is explaining why `git checkout v6.0` fails). **The bar worked
     to: ZERO EXISTENCE CLAIMS.** History keeps *"tagged `v6.0`"* **governed by the note** rather than
     rewritten — `docs/plans`' rule applied to a live doc. ⚠ **And the addendum's own deletion
     checklist was WRONG BY ONE**: it dropped `release-preflight.ps1:537` — **the site Gate 3 called
     "the sharpest"** — whose text carried a live existence claim **inside the self-test table that is
     the classifier's proof**. ***A list of what to change is a copy, and it rots the same way***;
     caught only because the close re-grepped instead of reading the roster. **`docs/plans`: zero
     pre-existing files touched across the whole branch.**
   - **The rider (8.3's defect, not 8.6's).** The template pin enumerated **disk** files, not
     **git-tracked** ones — and its message said *"add it to the manifest"*, ***so a developer
     following it would have added Gradle caches to the manifest***. **Worse, the pack shipped
     them**: **45 entries → 8 `.gradle` files rode**; `dotnet new` handed a stranger lock files from
     the packer's laptop. **After: 37 entries, 32 under `content/` = exactly tracked, zero junk** —
     **with the caches still on disk: the pin was fixed, not the tree**. The Exclude is **surgical**
     (`NoDefaultExcludes` respected — the wrapper still ships; `BionicNativeAot.targets` still ships)
     and **the pin now PARSES the Exclude, so pack and pin cannot disagree**.
   - **The review trail — PASS with 2 Important, both applied.** **S1-1:** the pin whose stated job
     is auditing the machine ***would never run on the machine's PR*** — GitHub creates
     approval-required runs for `GITHUB_TOKEN`-opened PRs, and **three shipped comments said the
     opposite**. The owner chose **keep `GITHUB_TOKEN` + name the approve-click** over a PAT (a second
     repo-scoped secret that expires and rotates, **against the one-secret law**); the click is itself
     a human gate. **New `U8`** records the shape U1 missed — ***the PR appears and its checks never
     start*** — which **fails by STALLING, so it is safe**. **S1-2:** the classifier's own failure
     message **instructed the ritual it REDs** (*"bump the props… tag `pkg/…`"*) — **both halves
     wrong**; the **duplicated** console/summary prose is **why it went stale twice**, now one
     `$remedy`.
   - **Evidence:** .NET **582/0** (25 + 132 + 425) · JVM **106** · device lanes **untouched**
     (184/154) · publish gates **unmoved** · `release-preflight -SelfTest` **9/9** · `footer-check
     -SelfTest` **14/14** · template-smoke **PASS** (31 files, 4 IL2072, 9 exports, APK 15590 KB) ·
     `actionlint` clean on **7** workflows · required contexts read back exactly
     `["build-test","ios-build","android-build"]` (**commitlint's two are OWED — sequenced AFTER this
     merge: the file must be on main first or it wedges every PR, the 7.x lesson**) · **0 releases, 0
     release-triggered runs — with the key LIVE**. See
     [design](../plans/2026-07-17-phase-8.6-design.md) +
     [conclusion](../plans/2026-07-17-phase-8.6-conclusion.md) +
     [M8 audit addendum](../plans/2026-07-17-milestone-8-audit-addendum.md).

---

### ✅ Milestone 9 — Host APIs (Platform Breadth)  *(complete 2026-07-18)*

The bridge grows four real capabilities via the
[bridge-extension pattern](../bridge-extension.md): **geolocation, local notifications,
biometrics + secure storage (the M5 deferral), and camera photo capture** — each on both
shells, each with the permission story the bridge had never carried (clipboard, the 5.4
growth, needed none: that's the milestone's named risk, proven first on geolocation in
9.0 — where the ABI grew a second time, generically, so the remaining phases add an op
constant and no more).
Scoped at milestone-open (owner decisions in [MILESTONE.md](MILESTONE.md)):
**real-device iOS is DEFERRED** — no Apple Developer account for now; with no local Mac
the honest path is CI-signed IPA → TestFlight, and that trigger is named. **FCM push
stays ledgered** (needs a Firebase project). The **owner's physical Android phone** is
the honesty check for what emulators only simulate (camera, biometrics); CI stays on the
emulator lanes. The inspector channel is ledgered a third time. Maps to BACKLOG.md
"P4 — full platform coverage" (remainder).

- ✅ **Phase 9.0** — the permission pattern + geolocation (DoD #1, #2) — *complete (2026-07-17)*
   - **THE HEADLINE — the ABI grew for the first time since Phase 3.1, deliberately and
     argued.** An honest async-permission completion could ride **no** existing export:
     `fetch_complete` is **fetch-typed**; `host_event` is **contractually synchronous** (it
     drives `StateHasChanged` inline, a permission result arrives on a background thread after
     an arbitrary suspension); polling re-invents a push the bridge already has. So the bridge
     grew **72 → 80 bytes** (+1 `HostCallBegin` slot at **offset 72**, the `FetchBegin` twin —
     op-enum + flat-JSON args) and **9 → 10 exports** (+`blazornative_host_call_complete`, the
     `fetch_complete` twin — `requestId` + `int status` + optional flat-JSON payload; contract
     **0 delivered / 1 unknown-benign / 2 failure**, never throws across the ABI). **Shaped
     GENERICALLY** so 9.1/9.2/9.3 add an op constant + a host handler with **ZERO** further
     struct/export/gate/drift change — *pay once, reuse thrice*, and the Gate 1 review verified
     it holds (no geolocation specifics in the struct or export; even request/check `mode`
     rides the JSON). **Every hard-coded-9 site moved in lockstep** — `ci.yml` ×4 RID arrays,
     `ios.yml`, `android-instrumented.yml`, template-smoke, `BootSmokeNativeTest` (9 → 10), the
     three-mirror drift pin (72 → 80 on .NET/Kotlin/Swift). A 72-byte shell against the 80-byte
     runtime fails **LOUDLY** for the new capability only (`NotSupportedException` via the
     `RequireSlot` guard), never a silent misread — tested.
   - **The permission model, proven (DoD #1).** **Denial is DATA — a status integer, never an
     exception, never a hang** (the milestone's law, tested on both shells within a bounded
     await). The status is a **wire-mirrored 6-value enum** (`Granted` / `Denied` /
     `DeniedPermanently` / `Restricted` / `LocationUnavailable` / `Error`, 0..5) across
     .NET/Kotlin/Swift; a non-`Granted` status carries a **null payload and never parses**. The
     pending-call registry (`s_pendingHostCalls`) is the `s_pendingFetches` twin: process-scoped,
     `Interlocked` id, `RunContinuationsAsynchronously`, CT → `TrySetCanceled`, unknown-id benign.
     **The named risk — surviving the OS suspending the app — is PROVEN:** Android recreates the
     Activity mid-prompt (a **static** `requestCode → requestId` map survives + the process-scoped
     .NET registry) and the result routes to the **same** in-flight continuation (rc 0); iOS's
     async `CLLocationManager` authorization routes by `requestId` the same way (the delegate is a
     **weak** ref — the 5.3/7.3 retention lesson restated for CoreLocation, so the shell holds the
     handler for the app lifetime). `docs/bridge-extension.md` grew **section (f)** as the pattern
     9.1/9.2/9.3 copy.
   - **Geolocation (DoD #2).** `IGeolocation` in the new **7th package `BlazorNative.Device`** over
     `IMobileBridge.GetCurrentPositionAsync` in **Core** (so `DevHostBridge` mocks the tri-state
     headless); both shells (Android `LocationManager` + `requestPermissions`; iOS
     `CLLocationManager` when-in-use, `NSLocationWhenInUseUsageDescription`); `/geolocation` demo
     (`BnGeolocationDemo`, the 10th routed page). Fix key set pinned exactly — `lat / lng /
     accuracy / altitude / timestamp` (`lng`, not `lon`).
   - **A milestone-first:** the **first off-lane async TCS completion the iOS shell has ever done**
     (fetch's stub fails synchronously; `host_event` is undeclared on iOS). The grown ABI exercised
     a path the shell didn't previously have — a ThreadPool continuation renders, the frame hops to
     main via the existing off-lane `CommitFrame`. It works (the two BOOT tests).
   - **Counts (all CI-asserted):** .NET **616/0** (132 + 25 + 459; **583 → 616**, +33) · JVM
     **106/0** (the moved 80-byte struct pin + `BridgeHostCallCompleter`; `BootSmokeNativeTest`
     9 → 10) · Android instrumented **188/0** (**184 → 188**, +4 on the local AVD: real fix
     round-trip + denial-no-hang + `scenario.recreate()` survival) · iOS XCTest **169/0** (**154 →
     169**, +15, run 29597931873; archive gate `all 10 blazornative_* present`) · publish gate
     **4 IL2072 + 10 exports** (dumpbin) + `BnGeolocationDemo` page-probe · consumer smoke **7
     nupkg + 6 snupkg**, Device pure. **Gate 1 review PASS** (4 Minors, folded). Mutations: Gate 1
     (deny-throws, mis-key, tri-state, export-9-stale), Gate 2 (struct-72, deny-throws, map-mis-key
     — all on the AVD), Gate 3 (three `ios.yml` runs — struct72 `29598528447`, deny-hang
     `29598558150`, tristate `29598581044`, each RED on its named assertion).
   - **PROVEN on CI** = the emulator mocked fix + mocked denial + recreation, the simulator
     mocked-`CLLocationManager` fix + denial. **UNPROVEN until the owner's physical Android phone**
     = the real GPS fix, the real system permission-dialog UX, `DeniedPermanently` across real
     restarts (both shells bypass the real OS dialog gesture in CI — not drivable in
     instrumentation/hosted XCTest; the design named this split). iOS real-device stays deferred
     (Apple Developer account trigger). See
     [design](../plans/2026-07-17-phase-9.0-design.md) +
     [conclusion](../plans/2026-07-17-phase-9.0-conclusion.md).
- ✅ **Phase 9.1** — local notifications + tap-through (DoD #3) — *complete (2026-07-17)*
   - **THE HEADLINE — the 9.0 ABI bet paid off on its FIRST draw: local notifications cost the ABI
     NOTHING.** 9.0 grew the bridge once, generically, arguing 9.1/9.2/9.3 would reuse it for free.
     They do: the three ops (`schedule` / `show` / `cancel`) + permission `request` / `check` all
     ride the **existing** `HostCallBegin` slot (offset 72) and `host_call_complete` export, the
     action carried in the flat JSON (geolocation's `mode` precedent). **Bridge stayed 80 bytes,
     exports stayed 10, no drift-pin moved, no gate arithmetic** — proven on all three RIDs
     (win-x64/bionic `dumpbin`+`readelf` 10; iOS archive `nm` the SAME ten; the 80-byte struct
     pins unmoved). Notifications added only **WIRE VOCABULARY**: one op value
     (`HostCallOp.Notifications = 1`), the `NotificationStatus` enum, the reserved host-event name
     `"navigate"`. The reuse is **falsifiable, not asserted**: `NotificationsAbiUnchangedTests`
     pins 80 bytes / offset 72 / op == 1, and assert-81-bytes reds it (`Actual: 80`) while the iOS
     struct-grow mutant **failed to COMPILE** (`missing argument 'mutSlot11'`) — the type system
     forbids a silent grow. *Pay once, reuse thrice, by construction.*
   - **Tap-through — an inbound event, solved without a new mechanism** (the design's hardest
     question). A tapped notification has **no in-flight .NET call to complete**, so it correctly
     does NOT use `host_call_complete`. Both cases, each on pre-existing machinery: **cold** (app
     killed) reuses the 5.1 launch deep-link `blazornative://<route>` → mount-by-name verbatim;
     **warm** (app alive) wires `onNewIntent` (Android, `singleTop`) / `didReceive` (iOS) — both
     unhandled since 5.1 — to CALL the pre-existing `blazornative_host_event` export with
     `"navigate"` → `NavigateToAsync` re-routes the live session (rc 0). **The iOS shell CALLS
     `host_event` for the FIRST TIME here** (the 9.0 `host_call_complete` precedent). The `"back"`
     shape from 5.1, extended to a route — no ABI, no new export.
   - **The three ops + permission.** `schedule` (inexact `AlarmManager` / `UNTimeInterval`) / `show`
     (`NotificationManager.notify` on the `blazornative_default` channel, Android 8+ /
     `UNMutableNotificationContent`) / `cancel`; `POST_NOTIFICATIONS` with the implicit-grant fast
     path below API 33; iOS `requestAuthorization` folding `.provisional` → Granted. **Denial is
     DATA on both shells** (a status, no throw, no hang, bounded — the 9.0 law, mutation-proven).
     `INotifications` in the existing **7th package** `BlazorNative.Device` (no 8th); `/notifications`
     demo (`BnNotificationsDemo`, the 11th routed page, sample-only).
   - **Two doc-vs-reality findings (Gate 3, honesty rows):** (1) an unauthorized simulator (all CI
     can offer) doesn't register a `getPendingNotificationRequests` entry, so schedule/cancel assert
     on a construction seam — the posted-in-the-shade proof is physical-device UNPROVEN; (2)
     `UNAuthorizationStatus` has **no `.restricted` case** — `restricted = 3` is a wire-parity
     constant only, iOS's reachable statuses are 0/1/2/4 (the design's table copied the row from
     `CLLocationManager`). **The 9.0 process fix, honored:** Gate 2 changed Android shell files with
     byte-identical template mirrors, synced the mirror AND ran the .NET drift tests (18/18) BEFORE
     pushing — the drift did NOT surprise at the merge.
   - **Counts (all CI-asserted):** .NET **655/0** (498 + 132 + 25; **616 → 655**, +39) · JVM
     **110/0** (**106 → 110**, +4 — `NotificationsTest.kt`; `BootSmokeNativeTest` still 10 exports)
     · Android instrumented **193/0** (**188 → 193**, +5 on the AVD: a real notification posts +
     cancels, both tap-through halves, denial-no-hang) · iOS XCTest **189/0** (**169 → 189**, +20,
     run 29612118131; archive `nm` gate the SAME ten symbols) · publish gate **4 IL2072 + 10
     exports** (UNCHANGED — the reuse proof) + `BnNotificationsDemo` page-probe. Mutations: Gate 1
     (deny-throws, navigate-missing, action-misparse, reuse-proof 81-bytes), Gate 2 (navigate-typo,
     route-dropped, deny-throws — on the AVD), Gate 3 (four `ios.yml` runs — navigate-typo
     `29612912372`, deny-drops `29612918098`, action-misparse `29612923977`, struct-grow
     `29612929731` — the COMPILE-FAIL).
   - **PROVEN on CI** = the AVD real post + cancel + both tap-through paths + denial-no-hang; the
     simulator schedule/cancel/denial + tap-through. **UNPROVEN until the owner's physical Android
     phone** = the real notification in the shade, a real tap from a genuinely killed process, the
     real `POST_NOTIFICATIONS` dialog gesture, `DeniedPermanently` across restarts. iOS
     simulator-scoped + labeled (Apple Developer account trigger). See
     [design](../plans/2026-07-17-phase-9.1-design.md) +
     [conclusion](../plans/2026-07-17-phase-9.1-conclusion.md).
- ✅ **Phase 9.2** — biometrics + secure storage (DoD #4) — *complete (2026-07-18)*
   - **THE HEADLINE — the 9.0 ABI bet paid a THIRD time: biometrics + secure storage cost the ABI
     NOTHING.** Two ops (`Biometrics = 2`, `SecureStorage = 3`) ride the **existing** `HostCallBegin`
     slot (offset 72) and `host_call_complete` export; the secure `get`'s value rides the OPTIONAL
     payload the completion channel has carried since 9.0 (geolocation's fix was the first user —
     this is the SECOND, proving the channel generic, not geolocation-shaped). **Bridge stayed 80
     bytes / 10 exports, no drift-pin moved, no gate arithmetic** — proven on all three RIDs
     (win-x64/bionic `dumpbin`+`readelf`; iOS `nm` gate `all 10 present`). Falsifiable, not asserted:
     `SecureBiometricsAbiUnchangedTests` pins 80 / offset 72 / ops 2+3, and the iOS struct-grow
     mutant **failed to COMPILE** (`missing argument 'mutantEleventhSlot'`, run 29636616995) — the
     type system enforces the freeze. *Pay once, reuse thrice — now demonstrated three times.*
   - **The OS-key binding — the security crux, and WHERE it can be proven** (this phase's real
     lesson). Owner chose **OS-key-level** binding (the OS refuses plaintext without a fresh auth,
     immune to a control-flow bypass) over app-level. **Android PROVES it** — the AVD's software
     keystore enforces `setUserAuthenticationRequired(true)`: a plain get of an auth-bound secret
     returns AuthFailed, mutation-airtight (drop `setUserAuthenticationRequired` → the binding test
     reds alone). **iOS asserts the CONTRACT with OS-enforcement UNPROVEN** — the simulator has NO
     Secure Enclave and treats `.biometryCurrentSet` as a no-op, so CI asserts the shell REQUESTS the
     ACL (construction seam) + enforces the contract from its own auth-bound cache, but the
     OS-enforced refusal is named **UNPROVEN-until-real-device**. The milestone's clearest example of
     a security property provable on one platform and not the other, recorded honestly.
   - **Two real platform asymmetries, both documented:** (1) an auth-bound `set` PROMPTS on Android
     (the AES per-use-auth key needs a fresh auth to encrypt) but does NOT on iOS (the Keychain ACL
     gates retrieval only) — same wire, different write-time UX; (2) the iOS simulator enforces no
     `SecAccessControl` (no Enclave) where the Android emulator's software keystore does. Storage:
     raw AndroidKeyStore AES/GCM (no dep) + iOS Keychain (no dep). **`androidx.biometric:biometric:1.1.0`
     is the first new gradle dep of M9** (repo + template, now drift-ENFORCED). MainActivity became
     a `FragmentActivity` (BiometricPrompt's host) — a real shell change, mirrored, predictive-back
     unchanged (all 193 prior instrumented tests stayed green). `IBiometrics` + `ISecureStorage` in
     the existing **7th package** `BlazorNative.Device` (no 8th); `/secure` demo (`BnSecureDemo`, the
     12th routed page, sample-only). **The M5 secure-storage deferral CLOSES here** — a
     four-milestone-old ledger item retired. Secret-in-memory: the wire is intra-process/trusted
     (encryption at rest); non-zeroable plaintext copies are documented for the POC, the zeroable
     pass is M10; 8 KB cap at the .NET boundary (`SecretResult.MaxValueBytes`, oversize → Error,
     never crosses).
   - **Gate 3's 5-run iOS Keychain convergence, honestly** (Mac-less setup): entitlement →
     sim-no-Enclave → a plain-path regression (the sim returns a `kSecAttrAccessControl` attr even
     for plain items → misclassification, fixed by keying off the shell's own cache) → **a real bug**
     (the biometrics deny replied SYNCHRONOUSLY inside `hostCallBegin`, hanging the bounded await —
     the milestone's **denial-as-data LAW caught it** — fixed via the notifications deferred-reply
     pattern). The law found a genuine bug.
   - **Counts (all CI-asserted):** .NET **717/0** (560 + 132 + 25) · JVM **115/0** (**110 → 115**,
     +5 — `BiometricsSecureStorageTest.kt`) · Android instrumented **201/0** (**193 → 201**, +8 on
     the AVD: OS-key binding proven, gated round-trip, denial-no-hang) · iOS XCTest **218/0**
     (**189 → 218**, +29, run 29636347300; the 10-export `nm` gate unchanged) · publish gate **4
     IL2072 + 10 exports** (UNCHANGED — the reuse proof). Mutations: Gate 1 (auth-throws,
     getWithAuth-ignores-requireAuth, reuse-proof-81-bytes, oversize-crosses), Gate 2
     (drop-`setUserAuthenticationRequired`, cryptoObject-null, deny-throws — on the AVD), Gate 3
     (acl-dropped `29636589965`, deny-drops `29636604241` the 11.6s hang, struct-grow `29636616995`
     the compile-fail).
   - **PROVEN on CI** = both status matrices as data, the Keystore/Keychain round-trip, Android's
     OS-enforced AuthFail, the gated read via the seam, denial-no-hang. **UNPROVEN until the owner's
     physical Android phone** = the real fingerprint sensor + TEE-enforced auth-bound decrypt + real
     lockout (biometrics is THE least emulator-like capability). **iOS OS-enforced binding → real
     device, DEFERRED** (no Apple account — doubly gated). See
     [design](../plans/2026-07-17-phase-9.2-design.md) +
     [conclusion](../plans/2026-07-18-phase-9.2-conclusion.md).
- ✅ **Phase 9.3** — camera photo capture (DoD #5) — *complete (2026-07-18)*
   - **THE HEADLINE — the 9.0 ABI bet paid a FOURTH time: camera cost the ABI NOTHING, despite a
     multi-MB result.** One op (`Camera = 4`) + `CameraStatus` ride the **existing** `HostCallBegin`
     slot (offset 72) and `host_call_complete` export; the captured image rides the OPTIONAL payload
     the completion channel has carried since 9.0 (geolocation first, secure-storage/notifications
     second/third — camera is the FOURTH, the channel now proven generic across a coordinate, a
     status, a secret, and a **file path**). **Bridge stayed 80 bytes / 10 exports, no drift-pin
     moved, no gate arithmetic** — proven on all three RIDs (win-x64/bionic `dumpbin`+`readelf`; iOS
     `nm` gate `all 10 present`, run 29639956941). Falsifiable, not asserted: `CameraAbiUnchangedTests`
     pins 80 / offset 72 / `Camera == 4`, and the iOS struct-grow mutant **failed to COMPILE**
     (`missing argument 'cameraExtra'`, run 29640255862) — the type system enforces the freeze.
     *Pay once, reuse thrice — now demonstrated four times, the sharpest test yet (a multi-MB image
     is exactly what "obviously" needs a new export; it did not).*
   - **THE IMAGE HANDOFF — the phase's real decision.** A photo is 1–10 MB, but the payload NAMES a
     file — `{"path":"file://…","width","height","bytes"}` — it does not carry the bytes. Bytes-inline
     REJECTED (multi-MB through a `const char*` + a non-zeroable .NET string, ~1000× the secure-storage
     in-memory hazard, and not even a secret); a binary export REJECTED (it would grow the ABI). The
     temp file lands in the app-cache dir (OS-reclaimable), the app owns it after handoff (`BnImage`
     decodes async — no auto-delete race), the shell prunes its capture dir per-capture as a leak
     backstop; the .NET side never deletes it (ownership boundary stated).
   - **BnImage composition — capabilities composing across milestones, and a ledger DISCHARGED.** The
     captured `file://` path is a valid `BnImage.Src` (Coil/Kingfisher load locals); the `/camera`
     demo displays it in a DEFINITE 240×320 `BnImage` with `ContentMode="Contain"`. **This DISCHARGES
     the M6/M7 "revisit ContentMode with a real natural-size image" ledger item** — a real megapixel
     photo in a definite box, natural size never measured, no reflow. Proven on the AVD end-to-end AND
     on iOS via `BnImageLoader.naturalPixelSize` (the exact function the image node's Yoga measure func
     calls). Both shells NORMALIZE EXIF (bake rotation into upright pixels + reset the tag) so
     Coil/Kingfisher never double-rotate — Android via `ExifInterface`+`Matrix`, iOS via
     `UIImage.imageOrientation` redraw.
   - **The capture path + permission.** Android `ACTION_IMAGE_CAPTURE` to the system camera app —
     **NO runtime CAMERA permission** (the system app owns the sensor), only a `FileProvider` for the
     output URI (a `<provider>` + `res/xml/file_paths.xml` — a NEW manifest+resource drift class,
     mirrored to the template, file-count 32 → 33). iOS `UIImagePickerController(.camera)` +
     `NSCameraUsageDescription` + `AVCaptureDevice` auth. Denial/cancel is DATA (`CameraStatus`
     Captured/Cancelled/Denied/Unavailable/Error) — never a thrown exception across the boundary,
     never a hang. `ICamera` the **5th Device façade** in the existing **7th package** (no 8th);
     `/camera` demo (`BnCameraDemo`, the 13th routed page, sample-only).
   - **The emulator/simulator honesty (this phase's sharpest).** Android's fake-scene satisfies
     `ACTION_IMAGE_CAPTURE` but the system camera-app SHUTTER isn't CI-drivable — so the result is
     seam-driven, BUT the synthetic bytes are written THROUGH the real FileProvider `content://` URI
     (the authority exercised for real — proven by the mis-authority mutation). **iOS is worse: the
     simulator has NO camera at all** — `check → Unavailable` is asserted as the CORRECT sim result
     (not a workaround), and a real capture is DOUBLY UNPROVEN (no sim camera AND no Apple account).
     **SafeAreaView — flagged three phases as camera's likely trigger — is NOT tripped**: the capture
     UI is system chrome, not app-laid-out. A three-phase-carried ledger item resolved with a reason.
   - **Counts (all CI-asserted):** .NET **754/0** (597 + 132 + 25) · JVM **119/0** (**115 → 119**,
     +4 — `CameraTest.kt`) · Android instrumented **209/0** (**201 → 209**, +8 on the AVD: the
     capture→file→BnImage round-trip through the real FileProvider URI, EXIF-normalize, cancel-no-hang)
     · iOS XCTest **233/0** (**218 → 233**, +15, run 29639956941; the 10-export `nm` gate unchanged)
     · publish gate **4 IL2072 + 10 exports** (UNCHANGED — the reuse proof). Mutations: Gate 1
     (cancel-throws, reuse-proof-81-bytes, no-path-on-cancel), Gate 2 (no-EXIF-normalize,
     mis-authority-FileProvider — on the AVD), Gate 3 (no-normalize `29640247999`, cancel-path
     `29640250307`, cancel-drop `29640252796` the hang, struct-grow `29640255862` the compile-fail).
   - **PROVEN on CI** = both status matrices as data, the capture→file→BnImage composition (real
     FileProvider URI on Android, seam on iOS), EXIF-normalize, cancel-no-hang, iOS check→Unavailable.
     **UNPROVEN until the owner's physical Android phone** = the real camera UI + sensor + EXIF (the
     milestone's SECOND least-emulated capability, with biometrics). **iOS real capture → doubly
     deferred** (no sim camera + no Apple account). **This is M9's LAST capability — only DoD #6
     (hygiene + audit, Phase 9.4) remains.** See
     [design](../plans/2026-07-18-phase-9.3-design.md) +
     [conclusion](../plans/2026-07-18-phase-9.3-conclusion.md).
- ✅ **Phase 9.4** — hygiene + M9 final audit + close (DoD #6; no tag — the 8.6 rule) —
  *complete (2026-07-18)*
   - **M9 CLOSED — all 6 DoD PASS**, verified against live artifacts, not planning prose. See the
     [final audit](../plans/2026-07-18-milestone-9-final-audit.md). **.NET suite re-run live: 754/0/0**
     (Runtime 597 + Renderer 132 + Analyzers 25) — matches the `ci.yml` gate literal. **The ABI grew
     EXACTLY ONCE** (9.0, 72→80 bytes / 9→10 exports): re-proven at three mirrors (`BridgeProtocolNative.cs`
     80 bytes/HostCallBegin@72, `BlazorNativeRuntimeC.h` the same, 10 `[UnmanagedCallersOnly]` exports)
     + three falsifiable `*AbiUnchangedTests` suites (every iOS struct-grow mutant failed to COMPILE);
     `HostCallOp` has exactly the 5 ops (Geolocation=0 … Camera=4). **Counts reconcile gate ↔ README**:
     754 / 119 / 209 / 233 — no row left behind (the 9.2 lesson). **Ledger settled**: M5 secure storage
     CONSUMED (9.2), M6/M7 natural-size + SafeAreaView DISCHARGED (9.3); carried forward = real-device
     iOS/TestFlight (Apple account), FCM push (Firebase), inspector channel (3rd deferral). **Honest
     UNPROVEN**: camera sensor + biometrics on the physical phone, iOS Secure Enclave. **No tag** (8.6
     rule — closure is the audit). Git: PRs #118/#127/#128/#129 landed on `main` as `feat:` commits;
     `git tag -l` empty.

---

### ✅ Milestone 10 — Consolidation & Hardening  *(complete 2026-07-19; old P6 "Framework Hardening", **rescoped to correctness + accuracy debt**)*

**0.1.0 is published** (seven packages, 2026-07-19) — the library is *consumed*, and the
9.0 full-repo review found defects that ship inside it. M10 adds **no platform surface**;
it makes the published 0.1.x **honestly correct** and its **docs + README accurate**, then
stops. Backbone = the review findings **#119–#125**; scope + owner decisions in
[MILESTONE.md](MILESTONE.md).

The broader "old P6" hardening — **accessibility, i18n, performance/memory budgets, the
security model, and the P3 perf-hardening ledger (#8/#9/#12/#13)** — is **re-deferred as
*investment, not need*** (worth doing only if this heads toward real adoption). Real-device
iOS (no Apple account), FCM push (no Firebase), and the inspector channel stay out.

- ✅ **Phase 10.0** — the two correctness bugs (#121, #123) — *complete (2026-07-19),
  red-first; iOS-reports-Android fixed via an explicit init-struct `PlatformInfoKind` (both
  shells, frozen bridge untouched), and the false-green `Frames` drop closed. .NET 766 / iOS
  235. [conclusion](../plans/2026-07-19-phase-10.0-conclusion.md)*
- ✅ **Phase 10.1** — version governance (#120, #122) — *complete (2026-07-19);
  `Exports.VersionNumber` now a release-please-governed mirror + drift pin (red-first proved
  the `1.4.0-phase-5.4` staleness), `RuntimeFrameworkVersion` drift-pinned across sample +
  template (mutation-proven). .NET 768. [conclusion](../plans/2026-07-19-phase-10.1-conclusion.md)*
- ✅ **Phase 10.2** — docs/README accuracy sweep (#119 + owner ask) + `BnListWindow` precision
  (#124) + grouped cleanups (#125) — *complete (2026-07-19); site + README swept to the
  auto-publish/published-0.1.0 reality with the honest CI-coverage split; `BnListWindow` in
  `double` (red-first); six #125 items fixed-or-ledgered; actions SHA-pinned. .NET 780 / JVM
  120. [conclusion](../plans/2026-07-19-phase-10.2-conclusion.md)*
- ✅ **Phase 10.3** — hygiene + M10 final audit + close (no tag — the 8.6 rule) — *complete
  (2026-07-19); all 7 DoD PASS on live evidence — .NET re-run live at 780/0/0, the four gate
  literals ↔ README rows reconciled, the frozen bridge re-proven unmoved (80 bytes / 10
  exports / 5 ops; the init-input struct the only thing that grew), issues #119–#125 CLOSED /
  #126 correctly deferred. [final audit](../plans/2026-07-19-milestone-10-final-audit.md)*.

---

### ✅ Milestone 11 — Production Readiness  *(complete — opened 2026-07-20, closed 2026-07-22)*

**All 6 DoD PASS** on the [final audit](../plans/2026-07-22-milestone-11-final-audit.md)
(**PASS WITH FINDINGS**, 7 findings recorded, 4 of them stale records the audit fixed). **No tag** —
the 8.6 rule; a milestone closes on its audit.

From *works + published + hardened* to **production-grade**: an app author builds on the
published packages without footguns (0.2.0 at milestone-open; 0.4.0 by the time 11.1 walked it),
the emulator-faked capabilities are proven on real
Android hardware, and the public API is committed to with concrete 1.0 criteria. Owner direction
(2026-07-20) + the seed finding that the deep-link route map is the last hand-written
single-source-of-truth violation. All four pillars in; device proof is Android-only (iOS
real-device still gated on the Apple account). Full scope + owner decisions in
[MILESTONE.md](MILESTONE.md).

- ✅ **Phase 11.0** — deep-link route codegen + the consumer-footgun audit (DoD #1) — *complete
  (2026-07-20).* The hand-written `DEEP_LINK_COMPONENTS` map is **generated from `AppPages.All` at
  build time** by `BlazorNative.RouteGen` (Roslyn **source** analysis — arch-independent, the arm64
  pivot; emits `res/raw/blazornative_routes.json`), shipped inside the `BlazorNative.Runtime` package
  so a `dotnet new` app derives its own map; `RouteTableDriftTests` reshaped to guard the generator.
  The [footgun audit](../plans/2026-07-20-phase-11.0-footgun-audit.md) confirmed it was the last
  page-keyed hand-edit: capability manifest entries are template-supplied (DERIVED), the un-derivable
  rest (app identity, URI scheme, iOS usage-string copy, iOS source edits) DOCUMENTED; three stale
  consumer docs fixed. [Conclusion](../plans/2026-07-20-phase-11.0-conclusion.md).
- ✅ **Phase 11.1** — consumer dogfooding + the ZeroAlloc showcase (DoD #3) — *complete
  (2026-07-21).* Two apps built **outside the repo from nuget.org only**, no `ProjectReference` —
  `bn-baseline` on published **0.3.0**, `bn-zeroalloc-showcase` on published **0.4.0** and scaffolded
  from the **published template**. **0.4.0 is the milestone release**: the `ConfigureServices`
  app-service DI seam (#159), the KDoc sweep (#161), a nuget-preflight fix (#163), and — via #162 —
  the **first release ever to publish `BlazorNative.Templates`** (verified live by a real
  `dotnet new install`, closing the M8 carryover and making the docs' front-door claim true). Every
  publish across `win-x64` / `linux-bionic-x64` / `linux-bionic-arm64` held the **4-IL2072
  yardstick** — including with **11 ZeroAlloc packages** layered on (no `Microsoft.CodeAnalysis`
  diamond, no duplicate-generator emit); 1 package dropped with a written reason (`ZeroAlloc.Cache`
  fails at `csc` — upstream Cache#87). RouteGen derived the deep-link map **from the packages alone**
  and regenerated it on an added page with zero shell edits (11.0's claim, proven for a consumer);
  the seam was proven **at runtime** by an ABI harness P/Invoking the *published* NativeAOT binary
  (app-service output in the first frame's patches, all 6 pages `rc = 0`). **14 friction items**, each
  fixed / resolved / dismissed / ledgered / deferred — docs fixes in #157, the template DI `using` in
  flight as #165, the rc-0-on-faulted-render design gap filed as #164 → Phase 11.4. **Boundaries:**
  initial-frame render only (no UI event dispatched), DevHost bridge only, APK built but **not
  installed** — real hardware is DoD #2; iOS-sim deferred.
  [Conclusion](../plans/2026-07-21-phase-11.1-conclusion.md) ·
  [friction ledger](../plans/2026-07-21-phase-11.1-friction-ledger.md) ·
  [walkthrough](../plans/2026-07-21-phase-11.1-walkthrough.md).
- ✅ **Phase 11.2** — real-device Android validation (DoD #2) — *complete (2026-07-22).* Run by the
  owner on a **Xiaomi 24069PC21G, `arm64-v8a`, Android 16 / SDK 36** — newer than any CI lane —
  with both bionic publishes holding the **4-IL2072 yardstick** and a dual-ABI APK.
  **All four capabilities proven against real hardware:** a fused **geolocation** fix
  (`fix:‹lat›,‹lon›`, *identical to platform rounding* against `dumpsys location`); a real
  **notification** with `POST_NOTIFICATIONS` genuinely flipping `false → true`, surviving a process
  kill, and **cold** tap-through into a new pid on `BnNotificationsDemo`; a real **camera** capture
  via `ACTION_IMAGE_CAPTURE` at `3072x4096` round-tripped into `BnImage`; and **biometrics +
  secure storage** with three distinct `keystore2` challenges and a complete positive/negative pair
  (`Unlock + CANCEL → AuthFailed` vs `Unlock + FINGERPRINT → value:hunter2`) — **the OS**, not the
  app, refusing decryption without fresh Class-3 auth, on a StrongBox-reporting device. Phase
  11.0's generated route map resolved a **cold** deep link *before the .NET runtime loaded* and
  carried **all 13 routes** with the pid unchanged — no crash on any route. **Two findings:**
  [#178](https://github.com/MarcelRoozekrans/BlazorNative/issues/178) (`CapturePhotoAsync()`'s
  `options = default` bypasses `CaptureOptions`' documented defaults → quality 1, no downscale —
  invisible to the DevHost bridge) and the **DoD #2 "+ EXIF" clause amended as unsatisfiable** (the
  shell strips EXIF on purpose when it normalises orientation; real-sensor evidence is now the
  sensor-resolution dimensions + a real scene + the `ACTION_IMAGE_CAPTURE` path). **Boundaries:**
  warm notification tap-through and the location permission prompt **not exercised**, interaction
  smoke **PARTIAL** — **MIUI blocks `adb shell input` entirely**, so every tap was a human tap and
  nothing could be scripted. **Discharges the M9 physical-phone ledger item.**
  [Device proof](../plans/2026-07-22-phase-11.2-device-proof.md) ·
  [design](../plans/2026-07-21-phase-11.2-design.md) ·
  [device runbook, amended](../plans/2026-07-21-phase-11.2-device-runbook.md).
- ✅ **Phase 11.3** — API stability: mark the stable surface (a PublicAPI baseline gate) + write
  the 1.0 criteria (DoD #4) — *complete (2026-07-22).* **1.0 is DEFINED here, not CUT.** Four
  sequential gates, A before B being the load-bearing ordering — *a baseline generated before the
  review acquires unearned authority.*
  **A** (#176): all **88** public types classified **55 STABLE / 2 PROVISIONAL / 31 NOT-API** in a
  reviewable [tier table](../plans/2026-07-21-phase-11.3-api-tiers.md); the four contentious calls
  decided in writing; the **consume-only** interface-additions policy written into `IMobileBridge`
  and `INavigationManager`'s own xmldoc, where a consumer meets it through IntelliSense.
  **B** (#180): six `PublicAPI.Shipped.txt` baselines (1 166 lines) with RS0016/RS0017/RS0037 as
  **errors** behind `BnEnforcePublicApi` in `Directory.Build.targets` (**not `.props`** — the
  CS1591 bug that cost that pin its teeth twice), plus a diagnostic-ID roster pin for Analyzers,
  which is deliberately baseline-*excluded* because its contract is the 7 `BN00xx` ids and a
  `.txt` would guard the wrong noun. **Proven by mutation:** `BnButton.Label` → `BnButton.Text`
  gave `error RS0016` ×2 + `error RS0017` ×2, exit 1.
  **C** (#183): 28 of 31 NOT-API types marked `[EditorBrowsable(Never)]` with a per-type reason;
  the 3 unmarkable generated types ledgered, not skipped; the
  [`[Experimental]` policy](../plans/2026-07-21-phase-11.3-experimental-policy.md) written with
  `BN1xxx` reserved and **zero** uses argued.
  **D**: the [1.0 criteria](../plans/2026-07-22-phase-11.3-one-point-oh-criteria.md) as a
  standalone checkable doc — **12 blockers, 8 met, 4 open and every open one owned** (**9 / 3** once
  Phase 11.4 closed **Q2**; see the [final audit](../plans/2026-07-22-milestone-11-final-audit.md)) — the
  consumer-facing [API-stability page + compatibility statement](../../website/docs/api-stability.md),
  and the README re-cut from *"not yet frozen"* to **"marked but not yet frozen"** with its
  version literal removed so it cannot re-stale.
  **The finding that justifies reading a baseline instead of generating one:**
  [#181](https://github.com/MarcelRoozekrans/BlazorNative/issues/181) — `default(BlazorNativePage)`
  yields a page with a **null mount thunk**, found in a `.txt` line nobody wrote.
- ✅ **Phase 11.4** — logging discipline ([#155](https://github.com/MarcelRoozekrans/BlazorNative/issues/155)
  + [#164](https://github.com/MarcelRoozekrans/BlazorNative/issues/164)) — *complete (2026-07-22).*
  Four gates. Before it, the framework's diagnostics reached **nobody on either shipping platform**:
  Android discards process stderr to `/dev/null` (the repo *depended* on that and said so), iOS had
  the opposite failure — **78** unconditional, always-public `NSLog` sites shipping in Release — and
  the only throttle in the whole framework was nine characters long and not configurable.
  **A** (#185): `BnLog` in `.Core` — five levels, a `volatile int` threshold, a pluggable sink,
  exception redaction; default **`Warn`** and deliberately **not `#if DEBUG`** (a build switch
  cannot be opened by a consumer already shipping Release). The level rides
  `BlazorNativeInitOptions` at **offset 28 with `SizeOf` still 32** — and the pin got *stronger*,
  asserting **both**, because neither alone distinguishes "free" from "smuggled in at a cost". All
  **31** `Console.Error` sites migrated; `RendererServices`' hard-coded `Warning` now delegates, so
  Blazor's `ILogger` shares the one throttle.
  **B** (#187): the Android transport — `Os.pipe()` + `Os.dup2()` over fd 2 into `android.util.Log`,
  **pure Kotlin, no NDK/JNI**, installed as the **first statement of `onCreate`** so it catches
  `blazornative_init`'s own trim-failure `ToString()`. Plus a `<meta-data>` / Intent-extra knob and
  the **12** KDoc rc contracts that pointed readers at a stderr Android destroys, true at last.
  **C** (#188): `BnLog.swift` on `os_log`/`Logger` — chosen for the **information-disclosure** half
  of #155, not the noise half (`Logger` interpolation is **private by default**; `NSLog` is always
  public, and gating cannot fix that because an `Error` ships in Release by design). All **78**
  sites swept to **zero**, an `@_cdecl BnLogC` shim for the 4 Objective-C++ sites, an iOS-13
  `os_log` fallback beneath `Logger`'s iOS-14 floor, and the same pump in Swift.
  **D** (#189): a parameter-binding fault **aborts the mount** at the **existing rc 2** — not a new
  rc, because `BlazorNativeRuntime.kt` treats an unknown rc as fatal and a "non-fatal rc 4" would
  hard-crash every consumer on an older **copied** shell. The classifier keys on **provenance,
  never message text**, proven by an **impostor carrying #164's message verbatim**; its fail
  direction is safe (unrecognised stack → log-and-continue, never a false fatal).
  **Two drift pins** keep the migrations from rotting, both asserting their own non-vacuity, the
  iOS one with a **deletion guard** — "no bare NSLog" is trivially satisfiable by deleting every
  diagnostic. Suite **782 → 864** · JVM **120 → 148** · Android **210 → 213** · iOS **236 → 242**.
  **Boundaries:** the iOS sweep **is** CI-verified (`ios.yml` green on `71470db` with its 242
  assertion), but **no device, simulator session or Mac was used by the author**; and **"a Release
  build is actually quiet on a device" is inspection-only and NOT done**.
  ✅ **The Android carve-out is RESOLVED.** DoD #6 was closed while `BnStderrPumpAndroidTest` — the
  only proof `Os.dup2` takes over fd 2 on a real Android runtime — had **never executed**; dispatched
  on `f53f74a` it went **red** (211/212), and three rounds established a **test-side** cause, not a
  transport one: on ART `FileDescriptor.err` is a dup at **fd 54**, so the probe bypassed the pipe
  while the pump was fine (`dup2Result=2`, reader alive, explicit-fd-2 control write passed).
  #193 swapped the instrument to `ParcelFileDescriptor.fromFd(2)` **without softening the assertion**
  and the lane is now **213/213 green**
  ([run 29948996623](https://github.com/MarcelRoozekrans/BlazorNative/actions/runs/29948996623));
  [#191](https://github.com/MarcelRoozekrans/BlazorNative/issues/191) is **closed**.
  **#155 therefore stays open** on one remainder plus a docs gap (the quiet-in-Release device
  observation; the level knob absent from `website/docs/**`); **#164 is closed**.
  [Conclusion](../plans/2026-07-22-phase-11.4-conclusion.md) ·
  [design](../plans/2026-07-21-phase-11.4-design.md).
- ✅ **Phase 11.5** — hygiene + the M11 final audit + close (DoD #5, **no milestone tag**) —
  *complete (2026-07-22).* Verdict **PASS WITH FINDINGS**. Audited in the spirit the milestone
  earned: CS1591 was *"read as ON and was OFF"* twice, Gate B was wired to prove itself **by
  mutation**, and Gate B's Android sibling merged with its device proof **unrun** — so nothing here
  is accepted on a conclusion doc's word. **Re-run live:** the .NET suite at the audited tip and the
  `BnButton.Label → Text` baseline mutation. **CI-observed and cited:** Android **213/213**
  (run 29948996623), iOS **242** (run 29949367282, on `cf80930`). **UNVERIFIED:** JVM **148** —
  `gradlew testDebugUnitTest` fails at `:verifyNativeAssets` without both bionic `.so` publishes.
  **Seven findings, none blocking.** Four were stale records, found and **fixed**: the resolved
  Android carve-out still written as red in three docs; a `210 → 212` delta where the gate says
  **213**; the README's *"not yet at 213/213"*; and a **7 met / 5 open** 1.0 tally contradicting the
  criteria doc's own **8 / 4**. The substantive two: **`[EditorBrowsable(Never)]` has no CI guard**
  — 28 markings asserted by nothing, since `PublicAPI.Shipped.txt` records signatures and not
  attributes, the single place DoD #5's *"every new surface CI-asserted"* is not literally true; and
  the route-map drift test proves the **generator**, not the **build wiring** (that half rides the
  advisory instrumented lane and the device session). **1.0 stands at 9 met / 3 open** — A5 is a
  release cycle, Q1 is one observation, Q3 is one decision; none is a build.
  [Final audit](../plans/2026-07-22-milestone-11-final-audit.md).

---

### ✅ Milestone 12 — Post-M11 Maintenance & Consumer Polish  *(complete — worked 2026-07-23 → 2026-08-18; **RETRO-FITTED 2026-08-19 — never planned, never audited**)*

> **Read this before citing anything below.** M12 is **not** a milestone in the sense
> M1–M11 are. Those were *planned* — brainstormed, given a written Definition of Done,
> worked as numbered phases with design specs and conclusion docs, and **closed on an
> `audit-milestone` that checked every DoD line against live evidence.** M12 was none of
> that. It is a **record written after the fact**, on **2026-08-19**, because ROADMAP.md
> had gone four weeks without an entry while nine release PRs merged — the file was lying
> by omission, and a roadmap nobody can navigate from is worse than one that admits a gap.
>
> Concretely, what that means for a reader:
>
> - **The "phases" below are groupings imposed afterwards**, not units anyone planned or
>   executed as such. There are **no `docs/plans/` phase conclusions for 12.x** and no
>   design specs. Numbering them 12.0–12.5 buys navigability, not provenance.
> - **There is no Definition of Done and no final audit**, so **nothing here is
>   audit-backed.** Where M11's phase lines cite an audit that verified them, these cite
>   merged PRs and published artefacts — weaker evidence, honestly labelled.
> - **The work itself is real and shipped**; only the *planning record* is retrospective.
>   Every PR number below is merged on `main`, and every published version named here was
>   verified by HEAD-ing the actual `.nupkg` — not read off the version index, which lags.
>
> The work was **issue-driven, not milestone-driven** — a reasonable way to spend a month
> of maintenance after a large milestone closes, and the reason the roadmap fell silent
> rather than the work being neglected.

**Shape of the month:** M11 closed on 2026-07-22 leaving a written debt ledger (5 issues) and a
1.0 scoreboard at **9 met / 3 open**. The four weeks that followed spent that ledger down, fixed
the live bugs a real device kept surfacing, finished the API-reference programme, took the
toolchain to .NET SDK 10.0.400, and shipped an **8th package**. Test counts moved **.NET 780 →
945 · JVM 120 → 161 · Android 214 → 224 · iOS 235 → 269.**

- ✅ **Phase 12.0** — the M11 debt ledger + the live-bug batch — *worked 2026-07-23 → 07-24.*
  Closed the **`default(T)`-on-struct trap as one bug class** (#196, then a standing sweep in
  #228) — `CaptureOptions` defaults never applying and a `default(BlazorNativePage)` null mount
  thunk were the same defect twice, so they were fixed together and pinned. Geolocation accuracy
  surfaced on its own node (#195, closing the #169 reverted-fix trap). Then the batch the
  **owner's own Android phone** produced: the `[BOOT]` strip deleted from shell *and* template so
  Android matches iOS (#207), `BnDemo` wrapped in a `BnScroll` so pages stop truncating (#208), a
  **capability menu** because the sample was a hub-and-spoke with eight back-buttons and no hub
  (#217), `← Back` on the four capability pages (#218), and the scroll viewport clipped with
  `clipToOutline` rather than `clipChildren` (#220). Plus the seam fixes: `ConfigureServices` and
  the JSON sink made to honour what they promised (#222), the camera picker hopped to main
  (#223), duplicate routes refused at build time (#224), and **#213 items 2/3/4** — the parked
  async `Frames` fault, size-negotiated `blazornative_init`, and the iOS stderr pump's EOF tail
  (#225 / #226 / #227). The 1.0 scoreboard was rewritten after two owner decisions and three live
  bugs (#221). **The owner accepted Q3** here, converting the P3 hardening ledger (#8 / #9 / #12 /
  #13) into **accepted debt that stays open**.
- ✅ **Phase 12.1** — the #173 API reference finished — *worked 2026-07-25.* Generated references
  for **Core** (#229), **Runtime** (#230, STABLE tier only) and **Http** (#232) completed the
  programme M11 left at 1 of 7 packages; a `cref` qualification kept pack warning-free (#235).
  The generator's `[EditorBrowsable(Never)]` filter **partly closes M11 audit finding F4** — the
  28 NOT-API marks now have *a* consumer, though still no CI guard.
- ✅ **Phase 12.2** — release recovery, trace logging, contributor on-ramp — *worked 2026-07-25 →
  08-07.* **0.7.0's publish failed** on a latent CS1574 (a missing `using` in `DeviceServices.cs`),
  and the fix hardened the PR gate itself: `consumer-smoke.ps1` now cleans `obj/` + `bin/` so
  `build-test` catches compile warnings rather than letting the *release* discover them (#235).
  Developer trace logging landed on the success paths (#237, closing #201) — guarded Debug traces
  on dispatch / mount / nav / bridge, Verbose per-frame. **CONTRIBUTING + an Apache-modeled CLA**
  (#239, closing #215), and a **README restructured for newcomers** (#242, 287 lines lighter).
  The **iOS real-device verification handover** was written for an external iOS developer (#243) —
  this is the documented **P3 path**, the only remaining 1.0 blocker. Shipped **0.8.0** and
  **0.8.1**.
- ✅ **Phase 12.3** — toolchain modernization — *worked 2026-08-16.* The .NET monorepo bump (#251)
  moved `global.json` to **SDK 10.0.400** — a hard environment prerequisite now, not a nicety.
  ZeroAlloc.Inject to 1.7.3 (#252), test SDK 18.9.0 (#253), xunit runner v4 (#254).
- ✅ **Phase 12.4** — docs debt, a command seam, codegen, and the styling hole — *worked
  2026-08-17.* Wrote down two things that were true but unwritten: **HTTP fetch is one-shot,
  fully buffered, UTF-8, no streaming** (#259) and the **C-ABI extension policy** (#260).
  **`BnScroll` got programmatic scroll** (#261 — `ScrollTo` / `ScrollToEnd` / `AutoScrollToEnd`),
  the repo's **first "command an existing node" API** and the design precedent for the next one.
  The **wire vocabulary now generates from one manifest** (#262) — style, scroll-ignore and
  node-type names live once in `src/wire-vocabulary.json`, and `tools/BlazorNative.WireGen` emits
  all five copies. An **audit of issues #16–#25** found a live hole rather than bookkeeping:
  **four visual-style names were accepted and silently dropped**; fixed and pinned in both shells
  (#263, replayed as #266 — see the force-push lesson in the notes). **0.9.0's publish failed**
  (#265 merged with a failing build: `Microsoft.CodeAnalysis` 5.9.0 depended on an unpublished
  Analyzers prerelease → NU1603 → the zero-warning pack bar failed the release's own `validate`
  job); pinned in #267.
- ✅ **Phase 12.5** — iOS parity and the consumer test harness — *worked 2026-08-18.* **iOS
  dispatches lifecycle events and handles `blazornative://` deep links** (#269), closing a
  long-standing gap with Android. Then the month's headline: **`BlazorNative.Testing`, an 8th
  package** (#271, closing #25) — `BnTestHost.Mount<T>()` yields a `Tree` of `BnTestNode`s with
  `ClickAsync` / `ChangeAsync`. It is **deliberately a separate package**: a dev-time-only
  dependency an app takes from its *test* project, so folding it into Core would ship test doubles
  into every production binary and freeze them as Core API at 1.0. **The key design constraint:
  the patch model is NOT-API, so the harness exposes a *projection*, not patches** — publishing
  golden-patch assertions would freeze the in-memory model by the back door. That projection must
  mirror two shell behaviours or it lies: children in **final sibling order** (Blazor's queue does
  not create them in order), and the **text-child collapse** (`BnText` renders a text child
  neither shell gives a widget to). `samples/ConsumerSmoke` drives the harness **from a nupkg,
  naming zero NOT-API types** — that is the evidence **1.0 criterion S3** asks for. Shipped
  **0.10.0**, verified live (`blazornative.testing 0.10.0` → HTTP 200).

**Releases: nine PRs, two orphans.** Published and verified: **0.5.1, 0.8.0, 0.8.1, 0.9.1,
0.10.0**. **`v0.6.0` and `v0.9.0` are orphan tags** — tag and GitHub Release exist, the `.nupkg`s
**404**. Both are the same shape of failure: the release's `validate` job *is*
`consumer-smoke.ps1`, so a build that cannot pack warning-free **skips the push while still
tagging**. Cleanup is cosmetic and optional; the *history* is honest, and 0.9.1 shipped 0.9.0's
whole batch because packages are built from the tree, not from the changelog.

**What M12 did not do: move 1.0.** The scoreboard stood at **9 met / 3 open** when M11 closed.
A5 (the baseline survives a real release cycle) is now met several times over, Q1 (a Release build
is quiet on a device) was observed, and **Q3 was accepted by the owner on 2026-07-24**. **1.0 now
blocks on exactly one thing — P3, verification on a real iPhone** — which is gated on an Apple
Developer account and is therefore **administrative, not technical**. #243 is the handover
written for it.

---

### ✅ Milestone 13 — Consumer Ergonomics  *(complete — 2026-08-19 → 2026-08-22)* [status: complete]

**Goal:** Make BlazorNative pleasant to write apps in — declare the typed layout surface **once**,
give it to every component that can have it, and **type the lengths** so malformed values become
compile errors instead of silent runtime log lines.
**Started:** 2026-08-19
**Completed:** 2026-08-22
**Audit:** [`docs/plans/2026-08-22-milestone-13-audit.md`](../plans/2026-08-22-milestone-13-audit.md)
— **PASS WITH FINDINGS**, 12 of 13 DoD criteria met on live evidence; all three findings remediated
the same day. **No tag** — `CONVENTIONS.md` records `Milestone completion tags a release: no`;
release-please owns the `v<semver>` namespace and Phase 8.6 retired milestone tags.
**Design:** [`docs/superpowers/specs/2026-08-19-milestone-13-design.md`](../superpowers/specs/2026-08-19-milestone-13-design.md)
· full scope, DoD and owner decisions in [MILESTONE.md](MILESTONE.md).

> **Note on format.** M1–M12 above are archival prose. M13 is *active*, so its phases carry the
> canonical `[status: …]`, `**Surface:**` and `**Plan:**` fields — `start-next-phase` reads
> `Surface` to route each phase to its specialist skill, and reads the status to decide what runs
> next. Do not reformat these into prose while the milestone is open.

**The seed, measured rather than recalled:** `BnFlexPreset` is `BnView` minus `Direction` — **23 of
24 parameters byte-identical**. The item surface is copy-pasted across **eight** components
(`BnView`, `BnFlexPreset`, `BnImage`, `BnScroll`, `BnCheckbox`, `BnPicker`, `BnSlider`, `BnSwitch`)
and **absent from four** (`BnText` 3 params, `BnButton` 3, `BnInput` 6, `BnActivityIndicator` 0).
You cannot give a `BnText` a margin, a width or an `AlignSelf`; a `BnButton` takes nothing at all.
And every length is `string?`, so **`Width="12px"` compiles, ships, and is silently
logged-and-ignored** by both shells — the same *accepted-then-dropped* shape as the visual-style
hole #21 was sitting on.

**Scope set by the [2026-08-17 audit of #16–#25](https://github.com/MarcelRoozekrans/BlazorNative/issues/21):**
**no `BlazorNative.Styling`** and **no `BlazorNative.State`** — both premises are obsolete and both
collide with the four-times-recorded "no 8th package" rule. **Owner decision (2026-08-19): break
now, while pre-1.0** — this surface freezes at 1.0 and 1.0 blocks on one administrative item, so
this is the last cheap window. **Every phase is independently shippable and none of M13 blocks a
1.0 cut**, deliberately, because P3 may clear at any time.

> ⚠ **CORRECTED 2026-08-20.** This block originally read *"the break is binary, not source."*
> **That was asserted without measurement and it is false.** Phase 13.0 measured it — one probe
> binary, compiled against the pre-refactor assembly and run against both, exits 0 with identical
> values against each. Moving a member **up** its hierarchy is non-breaking for callers
> (ECMA-335 II.22.25: a `MemberRef` with a `TypeRef` parent resolves by walking the base chain);
> moving it **down** is the breaking direction. Only **reflection about declarations** changes.
> The decision stands and is stronger for it: the benefit is unchanged, the cost was overstated.
> Full measurement and its bounds in the
> [phase conclusion](../plans/2026-08-19-phase-13.0-conclusion.md).

#### Phase 13.0: Extract the item surface [status: complete]
**Goal:** Declare the 17 item parameters once on `BnLayoutItem` (and the 6 container parameters on
`BnLayoutContainer`), collapse the eight copies, and give the four bare components the surface they
never had.
**Surface:** Refactor
**HelpWanted:** no
**Plan:** [`docs/superpowers/plans/2026-08-19-phase-13.0-item-surface.md`](../superpowers/plans/2026-08-19-phase-13.0-item-surface.md)
· [impact analysis](../plans/2026-08-19-phase-13.0-item-surface-impact-analysis.md)
· [conclusion](../plans/2026-08-19-phase-13.0-conclusion.md)

**Completed:** 2026-08-20 · [PR #287](https://github.com/MarcelRoozekrans/BlazorNative/pull/287)

> **The device lanes were dispatched, and that is why this line is dated 08-20 and not 08-19.**
> The build finished on 2026-08-19 with a conclusion doc reading COMPLETE, but the DoD's *"both
> device lanes dispatched"* had not happened and **could not have**: the branch was never pushed,
> so `gh workflow run --ref refactor/13.0-item-surface` had no remote ref to target. Two plan
> steps (Task 6 Step 7, Task 7 Step 7) sat unticked with no visible reason. Pushed and dispatched
> on 08-20 — **`android-instrumented` and `ios` both green, with no frame-table file in the diff**,
> which is the acceptance condition, not merely a green tick. The conclusion's argument that the
> lanes could not red (no `.kt`, no `.swift`, no `wire-vocabulary.json`) was correct — and it was
> an argument until it was observed. M11.4's pump bug is the standing reason this project does not
> settle for the argument.

#### Phase 13.1: Type the lengths [status: complete]
**Goal:** Introduce `BnLength` / `BnAutoLength` and convert every layout length, making malformed
values a compile error while leaving the wire grammar untouched.
**Surface:** Refactor
**HelpWanted:** no
**Design:** [`docs/superpowers/specs/2026-08-20-phase-13.1-design.md`](../superpowers/specs/2026-08-20-phase-13.1-design.md)
**Plan:** [`docs/superpowers/plans/2026-08-20-phase-13.1-typed-lengths.md`](../superpowers/plans/2026-08-20-phase-13.1-typed-lengths.md)
· [impact analysis](../plans/2026-08-20-phase-13.1-typed-lengths-impact-analysis.md)
· [conclusion](../plans/2026-08-21-phase-13.1-conclusion.md)
· [migration note](../../website/docs/migrating/typed-lengths.md) *(published at `/docs/migrating/typed-lengths`)*
**Started:** 2026-08-20
**Completed:** 2026-08-21 · [PR #289](https://github.com/MarcelRoozekrans/BlazorNative/pull/289)

> **Both device lanes dispatched and green** — `android-instrumented`
> [32422529858](https://github.com/MarcelRoozekrans/BlazorNative/actions/runs/32422529858), `ios`
> [32422532073](https://github.com/MarcelRoozekrans/BlazorNative/actions/runs/32422532073) — with
> no shell, frame-table or `wire-vocabulary.json` file in the diff. That pair is the acceptance
> condition; a green tick alone is not. .NET 1032 → 1051. Executed with subagent-driven
> development; the plan's [execution record](../superpowers/plans/2026-08-20-phase-13.1-typed-lengths.md)
> lists the five steps satisfied differently from how they were written.

#### Phase 13.2: The dispatcher's honest answer [status: complete]
**Goal:** Measure what breaks when `InlineDispatcher.CheckAccess()` stops returning an
unconditional `true`, then ship the guard the evidence supports.
**Surface:** Backend
**HelpWanted:** no
**Conclusion:** [`docs/plans/2026-08-21-phase-13.2-conclusion.md`](../plans/2026-08-21-phase-13.2-conclusion.md)
**Started:** 2026-08-21 · **Completed:** 2026-08-21

> **The premise was overturned by measurement, and that is the phase's product.** An honest
> `CheckAccess()` does not fail tests — it **kills the process** with a stack overflow,
> reproducibly. Blazor calls `CheckAccess()` to decide whether to **marshal**, not merely to
> assert, and an inline dispatcher runs work on the *calling* thread, so it has nowhere to marshal
> to: `Renderer.Dispose()` → `CheckAccess()` false → `InvokeAsync(Dispose)` → runs inline on the
> same thread → forever. The unconditional `true` is **load-bearing**, not an oversight. An honest
> answer needs a real queue and a real owner thread, which breaks the C-ABI sync-mount contract
> (`MountSyncTests`). **The door stays closed until the dispatcher changes.**
>
> What shipped is therefore **detection, not assertion**: a report when a batch is driven from a
> thread other than the one that drove the first batch — `Warn` under `StrictErrors`, `Debug`
> otherwise, never throwing. Three pins, each mutation-proven against a different mutation,
> including one that the ordinary path stays **silent**. .NET 1051 → 1054. **#9 remains open** —
> single-lane starvation is a scheduling problem, not a which-thread problem.

#### Phase 13.3: State docs + backlog retirement [status: complete]
**Goal:** Write the "State in BlazorNative" page that is #22's real deliverable, retire the stale
issues and backlog entries the 2026-08-17 audit already adjudicated, and — added 2026-08-21 —
document that Firebase's REST-accessible services work today via `HttpClient` (**#286**).
**Note (2026-08-21):** #286 was folded in rather than filed separately because it is the same
shape as the state page: *document what already works instead of building a package*. One phase,
one argument, one more section.
**Surface:** Docs
**HelpWanted:** no
**Conclusion:** [`docs/plans/2026-08-21-phase-13.3-conclusion.md`](../plans/2026-08-21-phase-13.3-conclusion.md)
**Completed:** 2026-08-21 · #22 closed · #21 retitled · #286 delivered

> **`BACKLOG.md` was contradicting itself**, which is worse than being stale: live
> `BlazorNative.Styling`/`BlazorNative.State` sections that the same file struck through 70 lines
> later. Both retired. Also corrected a line claiming a live, load-bearing allocation test was
> `[Fact(Skip)]`, and a WASM-era App Store row asking to validate a `.wasm` binary that has not
> existed since the Mono-WASI retirement. **The phase also corrected the issue it implemented:**
> #286 lists Cloud Storage as working today, but bridge bodies are UTF-8 text in both directions,
> so the JSON control plane works and moving object bytes does not — the page says so.

#### Phase 13.4: Parity and harness fidelity [status: complete]
**Goal:** Close the six defects a fresh review of 0.10.0 found — four of which are **one bug
class**: a hand-written twin that diverged from its counterpart, unpinned. Fix the class, not six
instances.
**Surface:** Backend
**HelpWanted:** no
**Issues:** #278 · #279 · #280 · #281 · #282 · #283
**Design:** [`docs/superpowers/specs/2026-08-21-phase-13.4-design.md`](../superpowers/specs/2026-08-21-phase-13.4-design.md)
**Plan:** [`docs/superpowers/plans/2026-08-21-phase-13.4-parity-harness.md`](../superpowers/plans/2026-08-21-phase-13.4-parity-harness.md)
**Migration note:** [`website/docs/migrating/testing-harness.md`](../../website/docs/migrating/testing-harness.md) *(published at `/docs/migrating/testing-harness`; it documents a break in a published package, so it lives where a consumer can find it — the 13.1 precedent)*
**Started:** 2026-08-21
**Completed:** 2026-08-21 · [PR #299](https://github.com/MarcelRoozekrans/BlazorNative/pull/299)
**Conclusion:** [`docs/plans/2026-08-21-phase-13.4-conclusion.md`](../plans/2026-08-21-phase-13.4-conclusion.md)

> **The class is closed by mechanism, not by patching four instances** — nine guards, every one
> mutation-proven. Both device lanes green, with no frame-table file in the diff (`.kt`/`.swift`
> DO appear this phase, on purpose). **#280's stated bug does not exist:** the renderer coerces an
> unknown element to `view` upstream of both the harness and the encoder, and the briefed fix would
> have needed a new edge in the shipped package dependency graph. Re-scoped to pinning the two
> node-type maps EQUAL, which catches a dropped arm the briefed gate never could.
> **Both parity bugs were latent** — every route today is single-segment, and #279's two lists
> matched — which is why neither was caught and why the answer had to be a guard.
> .NET 1054 → 1070 · instrumented 224 → 225 · iOS 269 → 270 · **JVM unchanged at 161**.
> Follow-ups: #296 #297 #298.
**Inserted:** 2026-08-21 (owner decision — these are shipped defects in 0.10.0/0.11.0 and should
not wait behind a paper design phase; 13.4 and 13.5 renumbered to 13.5 and 13.6)

> **Why one phase and not six issues worked separately.** #278 (Android deep-link parser drops
> path segments while iOS keeps them), #282 (iOS cold deep-link does not seed .NET's route while
> Android does), #279 (iOS `measuredNodeTypes` is a hardcoded Swift `Set` that **escaped the #262
> codegen** which eliminated drift for four of five vocabularies) and #280 (the test harness
> bypasses the C-ABI encode, so an unmapped node type **passes the harness and aborts rc 2 on
> device**) are all the same defect wearing four costumes: *two copies of one truth, one of them
> unpinned.* That is the shape of the visual-style hole (#263/#266) and of the wire-vocabulary
> drift (#262). Six independent patches leave the seventh instance free to appear; a mechanical
> fix — generate the twin, or pin it — does not.
>
> **#278 is a parity bug inside the feature #269 shipped "for parity."** That is the argument for
> doing this as a class: the doctrine existed and the instance still shipped.
>
> **#280 and #281 are the harness's own fidelity** — 0.10.0's headline feature has a
> false-negative and a `ServiceProvider`/renderer leak on its designed-for `StrictErrors` path. A
> testing product that passes when the device fails is worse than no testing product, because it
> converts "untested" into "tested and fine".
>
> #283 is the grouped low-severity remainder from the same review; it rides along or is split out.

#### Phase 13.5: Theme system design [status: complete]
**Goal:** Produce a written theme design and a go/no-go decision — not an implementation.
**Surface:** Docs
**HelpWanted:** no
**Spec:** `docs/superpowers/specs/2026-08-22-phase-13.5-theme-design.md`

> **Verdict: SPLIT.** GO on OS dark/light **detection** and on **`BnColor`**; **NO-GO before 1.0**
> on a prescribed colour-**role** vocabulary; **REMOVE** the shipped `BnTheme`.
>
> Two findings drove it. First, the risk register was wrong about cost: `blazornative_host_event`
> passes any unreserved name straight to `NativeShellBridge.NativeEvents`, which is *shipped public
> API* — so `themeChanged` is **not an ABI change and not even a .NET change**. The whole cost is
> the two shells.
>
> Second, and unplanned: **host-event names are not in the wire manifest.** They are hand-written
> literals in three languages — C# consts, *inline* Kotlin literals, Swift constants — with nothing
> comparing them, and .NET does not even declare the three lifecycle names. That is a live,
> unpinned instance of the class 13.4 closed, sitting inside the mechanism this phase depends on.
> So a `hostEvents` section in `src/wire-vocabulary.json` is a **prerequisite**, not a nicety.
>
> The no-go is the load-bearing half: role names are a design-system opinion (MD3 and HIG disagree,
> and neither contains the other), this phase excludes platform compliance, and an app can already
> cascade its own theme record today. Prescribing a third vocabulary would freeze it at 1.0. The
> gap only the framework can close is detection — so that is what ships.
>
> Implementation, if taken, is a separate phase; §9 of the spec gives the order it must respect.

#### Phase 13.6: Audit and close [status: complete]
**Goal:** Run `audit-milestone` against the DoD on live evidence and close M13. **No tag** — the
8.6 rule, and `CONVENTIONS.md` records `Milestone completion tags a release: no`.
**Surface:** Docs
**HelpWanted:** no

---

### ✅ Milestone 14 — Twin Divergence, Closed Mechanically  *(complete — 2026-09-21 → 2026-09-22)* [status: complete]

**Goal:** Close the twin-divergence class **mechanically** — wherever the framework holds one truth
in two places, either generate the second copy or pin the two against each other. M13 named this
class and closed four instances by hand, but built only half the mechanism its own DoD called for;
the P3 device run found the other half by killing a process on real hardware.
**Started:** 2026-09-21
**Completed:** 2026-09-22 · verdict **PASS WITH FINDINGS**
· [audit](../plans/2026-09-22-milestone-14-audit.md)
**Design:** [`docs/superpowers/specs/2026-09-21-milestone-14-design.md`](../superpowers/specs/2026-09-21-milestone-14-design.md)
· full scope, DoD and owner decisions in [MILESTONE.md](MILESTONE.md).
**Source:** the **P3 real-device verification run** by @ceesalberts on 2026-09-20 — iPhone 17 Pro
Max, iOS 26, Release `ios-arm64`, signed — reported on [#17][m14-i17] and [#213][m14-i213], split
into [#338][m14-i338] and [#339][m14-i339].

[m14-i17]: https://github.com/MarcelRoozekrans/BlazorNative/issues/17
[m14-i213]: https://github.com/MarcelRoozekrans/BlazorNative/issues/213
[m14-i338]: https://github.com/MarcelRoozekrans/BlazorNative/issues/338
[m14-i339]: https://github.com/MarcelRoozekrans/BlazorNative/issues/339

> **P3 has reported, and 1.0 no longer blocks on "a real iPhone".** From 2026-07-24 to 2026-09-20
> this repo's stated position was that 1.0 blocked on exactly one administrative item. That item is
> now spent: the device build needed **zero source changes**, and everything exercised on hardware
> passed — including the two things a simulator can never prove, a real sensor and the Secure
> Enclave. **P3 is still not MET**, because Phase B found two device-only defects, and items 4
> (APNs), 5 (universal links) and 7 (thermal/background) were not completed. But the blocker
> changed *kind*: it is engineering now, not an Apple Developer account.
>
> **M14 is explicitly NOT the 1.0 cut** — see scoping decision 1 in MILESTONE.md. It clears the two
> blockers and verifies them; whether that suffices is a separate owner call afterwards, evidenced
> by a re-run device checklist.

#### Phase 14.0: Pin the host-event vocabulary [status: complete]
**Goal:** Extend `tools/BlazorNative.WireGen` to emit host-event names into all three languages
from `src/wire-vocabulary.json`, closing **#300** and unblocking 14.2's inset event. This
vocabulary has now blocked two features in a row — theming in 13.5, insets here — which is the
argument for generating it rather than hand-adding a third name.
**Surface:** Backend
**HelpWanted:** no
**Design:** [`docs/superpowers/specs/2026-09-21-phase-14.0-design.md`](../superpowers/specs/2026-09-21-phase-14.0-design.md)
**Plan:** [`docs/superpowers/plans/2026-09-21-phase-14.0-host-event-vocabulary.md`](../superpowers/plans/2026-09-21-phase-14.0-host-event-vocabulary.md)
**Completed:** 2026-09-21 · [PR #341](https://github.com/MarcelRoozekrans/BlazorNative/pull/341) ·
**#300 closed**. Counts .NET 1070 → **1076**, iOS 270 → **269** (two vacuous asserts deleted, one
of them a whole method), JVM 161 unchanged, `GeneratedSymbolFloor` 13 → **14**. Both device lanes
dispatched and green. **No ABI change, no wire-byte change** — the enum is a shell-side surface and
the wire still carries a raw string.

> **What shipped beyond the plan, and why it matters to 14.2.** Enforcement is a **generated enum**,
> so production code cannot name a host event with a bare literal; the public `BnHostEvents` is
> **hand-written and pinned** rather than generated, following the `BlazorNativeNodeType` precedent
> that a generator able to rewrite public API is a generator able to move a frozen surface. Four
> guards now stand behind the vocabulary: the manifest tier check, the two-direction `BnHostEvents`
> pin, the dispatch-arm pin (every *reserved* name must reach a real routing arm rather than falling
> silently through to the app multicast), and a source-scan pin added by the final review because the
> code had asserted a bypass was impossible when three seams could still reach the raw name.
>
> **For whoever implements 14.2:** adding the insets event means adding it to the manifest,
> regenerating, adding the matching public constant, and — if it is `reserved` — giving
> `DispatchHostEventCore` an arm. Each of those four has a pin that reds if you skip it. The
> dispatch-arm pin encodes **rc 1** as the signature of "routed but idle"; a reserved arm that
> legitimately returns 0 with no session mounted would red falsely, so re-derive that assumption
> rather than trusting it.

#### Phase 14.1: The dispatch twins [status: complete]
**Goal:** Close **#339**. Enumerate the runtime's cross-shell dispatch method pairs, restore
Kotlin's fire-and-forget / and-wait split in Swift, repoint the lifecycle caller, build the
**differential pin**, and close at least one of the three test seams that made the deadlock
unreachable. Placed early despite being independent: it carries the milestone's riskiest claim, and
an early failure is a cheap re-scope.
**Surface:** Backend
**HelpWanted:** no
**Design:** [`docs/superpowers/specs/2026-09-21-phase-14.1-design.md`](../superpowers/specs/2026-09-21-phase-14.1-design.md)
**Plan:** [`docs/superpowers/plans/2026-09-21-phase-14.1-dispatch-twins.md`](../superpowers/plans/2026-09-21-phase-14.1-dispatch-twins.md)
**Conclusion:** [`docs/plans/2026-09-21-phase-14.1-conclusion.md`](../plans/2026-09-21-phase-14.1-conclusion.md)
**Completed:** 2026-09-21 · [PR #347](https://github.com/MarcelRoozekrans/BlazorNative/pull/347)
+ [PR #349](https://github.com/MarcelRoozekrans/BlazorNative/pull/349) · **#339 closed**. Counts
.NET 1076 → **1080**, JVM 161 → **162**, iOS 269 unchanged. `Exports.cs` **zero diff** — no ABI or
wire change.

> **The divergence was STRUCTURAL before it was semantic.** Swift was missing *both* of Kotlin's
> `AndWait` methods, so its single `dispatchHostEvent` did the job of Kotlin's two — which is how
> the lifecycle caller ended up on a blocking path. The fix mirrors the split; `dispatchLane.sync`
> survives byte-identical under `dispatchHostEventAndWait`, deliberately, as the known-bad baseline.
>
> **This phase deliberately ships TWO TESTS THAT ASSERT BUGS STILL EXIST**, because a spike measured
> that the root-cause fix is viable but not yet safe — an early return frees the lane in 42 ms, but
> claims *"handled"* while the handler runs, and Android's back needs a verdict
> `OnBackInvokedCallback` cannot wait for. **#345** is the .NET root cause; **#346** is Android's
> predictive back, which this phase *measured and confirmed* rather than merely suspecting. Both
> tests name their issue, explain that they pin a known defect, and flip cleanly when it is fixed.
>
> **What the pin proves, and what it does not.** `DispatchSurfaceDriftTests` reads source and
> asserts each shell's declared methods and their lane-call shape against `src/dispatch-surface.json`.
> **It never observes blocking at runtime** — a behavioural cross-shell pin would need a JVM test
> and an XCTest agreeing with each other, an unpinned twin in its own right. Say *structural*.
>
> **Known residual:** the completeness check `EveryDispatchNamedDeclaration_IsDeclaredOrIgnored` has
> no anti-vacuity assertion, so a regex that stops matching would make it pass while scanning
> nothing. Its siblings in the same file guard this; it does not. One assertion closes it.

#### Phase 14.2: Safe-area insets to .NET [status: complete]
**Goal:** Close **#338** on **both** shells. Each shell reports safe-area insets over the existing
`blazornative_host_event` export using 14.0's generated name; .NET consumes them; layout decides.
Frame parity re-baselined as *(layout, insets) → frames*. **Depends on 14.0** — the milestone's
only hard ordering constraint.
**Surface:** Mixed
**HelpWanted:** no
**Design:** [`docs/superpowers/specs/2026-09-21-phase-14.2-design.md`](../superpowers/specs/2026-09-21-phase-14.2-design.md)
**Plan:** [`docs/superpowers/plans/2026-09-21-phase-14.2-safe-area-insets.md`](../superpowers/plans/2026-09-21-phase-14.2-safe-area-insets.md)
**Conclusion:** [`docs/plans/2026-09-21-phase-14.2-conclusion.md`](../plans/2026-09-21-phase-14.2-conclusion.md)
**Completed:** 2026-09-22 · [PR #351](https://github.com/MarcelRoozekrans/BlazorNative/pull/351)
· **#338 closed**. Counts .NET 1080 → **1106**, Android 225 → **226**, iOS 269 → **270**, JVM 162
unchanged. **No ABI change** — insets ride the existing `blazornative_host_event` export, as
scoping decision 3 predicted.

> **`BnSafeArea` is opt-in, and that was the hard call.** The owner's instinct was automatic — a
> framework that silently lets content sit under a notch has a bug, not a preference. Research
> settled it the other way: SwiftUI is the *only* major framework that insets automatically, and
> every peer this repo could be compared against — Flutter's `SafeArea`, React Native's
> `SafeAreaView`, MAUI, Compose's `windowInsetsPadding` — is opt-in. The cost of automatic is that
> a full-bleed background becomes impossible to express. So the standard is followed, and the
> ergonomics problem is solved where it actually lives: **`BnSafeArea` appears in every snippet a
> user would copy** — the four capability pages, the `dotnet new` starter, the intro example, and
> a new guide — with a guard that reds if a sample loses its wrap.
>
> **THE BOOT RACE IS THIS PHASE'S REAL LESSON, AND IT WAS FOUND TWICE.** Both shells boot the
> runtime asynchronously, and both inset listeners only re-fire on an actual value *change*. So a
> first callback arriving before boot, that *records* the value it could not deliver, leaves .NET
> at `BnSafeAreaInsets.Zero` **forever on an ordinary static-orientation launch** — reproducing
> #338 behind a green build. The fix needs **both halves**: do not record when the dispatch is
> skipped, *and* force one re-report the moment boot completes. Neither half alone is sufficient.
>
> **The iOS half shipped only because a review caught a claim I had asserted without checking.**
> The conclusion doc, `MainActivity.kt`, and its template mirror all stated that iOS boots
> synchronously in `viewDidLoad` and therefore had no such race. That was false —
> `viewDidLoad` boots on `DispatchQueue.global(...).async` and publishes `BnRuntime.current` last,
> after mount. A reviewer repeated the claim from my own text, and it became the stated *reason
> iOS was safe*. iOS has the identical race; it does not have a different, safer one. The false
> sentence now survives only inside explicit corrections.
>
> **Known coverage boundary, recorded rather than papered over.** Neither shell's *reporting* path
> has automated coverage — `HostViewController` is inert under XCTest, and the device frame-table
> tests dispatch the event themselves instead of waiting for a real inset. Closing it would mean a
> new test-only seam, and 14.1 spent a whole phase on the damage those do.
>
> **Two residuals for the owner.** The sample-adoption guard is a literal text match, so it cannot
> tell a live `BnSafeArea` wrap from a commented-out one; and it covers the five sample and
> template files but not `intro.md` or `guides/safe-area.md`.

#### Phase 14.3: Auth semantics [status: complete]
**Goal:** Close **#213 item 1**. Decide one answer to what `requireAuth` means, pin the stored
keychain ACL against the read policy, and cover the read-side contract that the device run could
not exercise. The decision is **open** — see MILESTONE.md.
**Surface:** Backend
**HelpWanted:** no
**Design:** [`docs/superpowers/specs/2026-09-22-phase-14.3-design.md`](../superpowers/specs/2026-09-22-phase-14.3-design.md)
**Plan:** [`docs/superpowers/plans/2026-09-22-phase-14.3-auth-semantics.md`](../superpowers/plans/2026-09-22-phase-14.3-auth-semantics.md)
**Completed:** 2026-09-22 · [PR #355](https://github.com/MarcelRoozekrans/BlazorNative/pull/355)
· **#213 item 1 closed**. .NET 1106 → **1109**; JVM 162, Android 226, iOS 270 all unchanged — this
phase added no test to any shell suite. **No ABI, wire, or public-API change.**

> **The decision was NOT a three-way toss-up, and reading the code is what showed it.** The
> milestone recorded three live options. In fact **seven** sites across the two shells answer "what
> counts as authentication", and the split was **6-to-1**: Android means biometry on both its gate
> and its probe, the Apple write ACL means biometry, `BnBiometrics` means biometry. Only the
> storage *read* disagreed — and it was the one that **weakened** the guarantee. The device trace
> showed the OS honouring it exactly as written: `MechanismKofN(k:1)` over `{Passcode, Pearl}`, so
> a secret stored under a biometry-only ACL was readable with the passcode. The two alternatives
> were widenings dressed as consistency; adopting the permissive reading would have meant adding
> `AUTH_DEVICE_CREDENTIAL` to Android's key spec *and* prompt, weakening the shell that was right.
>
> **The lockout trade-off was accepted explicitly, not overlooked.** iOS loses the passcode rescue
> during biometric lockout. Android never had it, the secret is never permanently unreachable —
> unlocking the device resets biometry — and no new status ships. Device floors were **checked**:
> the policy exists since iOS 8 against a target of 13.0, covers Touch ID as well as Face ID, and
> Android below API 30 was already biometry-only. The change narrows *authenticators*, not device
> age.
>
> **The deliverable is the pin, not the one-token fix.** `src/auth-semantics.json` plus
> `AuthSemanticsDriftTests` assert each declared site still carries its token, that **no
> authenticator token appears anywhere undeclared**, and that the scan is **not vacuous** — the
> assertion 14.1's structurally identical pin still lacks, now filed as **#357**.
>
> **A review defeated the central claim once, and that is the phase's real lesson.** The dedup
> suppressed a shorter token whenever a longer one appeared *anywhere on the same line*, so
> `false ? .deviceOwnerAuthenticationWithBiometrics : .deviceOwnerAuthentication` — exactly the
> pair #213 was about — introduced an undeclared weak policy and the pin stayed **green**. Six
> mutations had missed it because every one placed its token alone on its own line and never
> entered the suppression branch. Fixed to match by span. *A mutation set needs coverage of the
> pin's **code paths**, not just the subject's behaviours — and the suppression path most of all,
> since that is where a pin is designed to go quiet and can go quiet by accident.*
>
> **Read-side contract: no test was added, deliberately.** Both shells already assert the refusal
> *and* the absent value. What was missing was the ability to perform it on hardware — the page
> described a refusal it had no button for. That button now exists.
>
> **One claim was corrected by admitting ignorance.** `secureSet` was documented as failing early
> when nothing is enrolled. Apple's docs do not say whether the ACL constructor or the later
> `SecItemAdd` fails, so it is now marked NOT ESTABLISHED with a falsifiable device-checklist item
> — rather than replaced by its inverse, which would be the same bug. **If the prediction holds,
> iOS returns `Ok` where Android returns `Unavailable`: a new instance of M14's own target class,
> found by this phase. Filed as #356.**

#### Phase 14.4: Device observability, docs, and the device lane [status: complete]
**Goal:** Make `Debug` and `Verbose` observable on real hardware, land the four documentation
landmines the device run found, and integrate the externally-offered staging script and
`ios-arm64` CI lane. The lane is the only externally-dependent item in M14; the rest of the phase
lands regardless.
**Surface:** Mixed
**HelpWanted:** yes
**Design:** [`docs/superpowers/specs/2026-09-22-phase-14.4-design.md`](../superpowers/specs/2026-09-22-phase-14.4-design.md)
**Plan:** [`docs/superpowers/plans/2026-09-22-phase-14.4-device-observability.md`](../superpowers/plans/2026-09-22-phase-14.4-device-observability.md)
**Completed:** 2026-09-22 · [PR #361](https://github.com/MarcelRoozekrans/BlazorNative/pull/361)
· .NET 1109 → **1111**, iOS 270 → **271**, Android 226 and JVM 162 unchanged. **No ABI, wire or
public-API change.** Four workstreams, grown from three by a review finding and an owner decision.

> **THE DEVICE SLICE IS NOW BUILT IN CI, AND GATED ON EVERY PR.** It had never been built by CI at
> all — an external developer's September run was the first time anyone compiled `ios-arm64`. It
> now builds on both `ios.yml` and, per-PR, on `ci.yml`, behind a **`vtool` `LC_BUILD_VERSION`
> gate** — because `lipo -info` reports `arm64` for **both** slices and cannot discriminate. **The
> gate was proven to red** on a deliberately staged simulator slice, observing `IOSSIMULATOR` while
> `lipo` said `arm64` on the same binary. A gate never observed failing is a gate nobody has
> tested, and this one's untested failure mode was *certifying the thing it exists to check*.
>
> **`ios-build` became an aggregator so a required context would not vanish.** Splitting it into a
> matrix would have destroyed a check that is required on `main` — blocking every PR, **including
> the one that renames it**. Caught before merge; branch protection needed **no** change. Adding
> the two leg contexts is optional.
>
> **`Debug` and `Verbose` are observable on a device for the first time.** Every route was closed —
> `log config` has no `--device` flag, macOS 26's `log stream` lost device support,
> `devicectl --console` carries only fd 1 and 2 — and the last one, `OS_ACTIVITY_DT_MODE`'s mirror
> to fd 2, **was closed by our own `dup2`.** The pump now stands aside when the mirror is on, and
> the recipe is recorded at `website/docs/shells/ios.md` §8, because a fix nobody can find is not
> observability.
> *Note, 2026-12-06 (phase 19.7, finding 22): the recipe was incomplete and unmeasured on a device. The
> mirror also needs debug enabled for `io.blazornative`, by a logging profile on a phone; §8 now says so.*
> *Note, 2026-12-07 (phase 19.7, finding 24): the logging profile is macOS only, so a phone cannot enable
> it. The perf marks now go straight to fd 2 under the variable; §8 says what stays invisible.*
>
> **#360's pin holes are closed**, so M14's central claim is unconditional rather than true-for-the
> -shapes-we-tested: the scanner sees tokens wrapped across lines, stops reading string literals as
> comments, **counts** what an `ignored` entry excuses, and pins the test-only guard that entry
> rests on — because **a token scanner cannot see a guard**. The source issue's own proposed fix,
> keying by line, would have caught none of it.
>
> **Every task's review found something real, and four changed the design.** A same-line ternary
> that defeated the dedup. A *new caller* that defeated both guards at once. The required-context
> destruction above. And a Yoga cache key with no RID in it, under which both legs wrote different
> slices to the same path — the `vtool` gate's own failure mode, reappearing one layer down where
> no gate was looking.
>
> **Two instructions of mine were wrong and were refused.** `ROADMAP:209`'s "eight-export C-ABI" is
> **historically correct** — the ABI genuinely was eight at M3 close — so it was annotated rather
> than falsified. And there is no 13-versus-10 export discrepancy: grep returns 13, but only 10
> apply the attribute.
>
> **Accepted debt, recorded rather than implied:** the caller count covers one spelling — a
> positional call, a no-spaces `=`, or a `"""` string still slips past; the device leg is
> compile-and-link only, so real-device *execution* remains #17's external dependency; and
> `IosSliceMatrixDriftTests` is what makes the aggregator's claim true, a load-bearing cross-file
> dependency worth naming at audit.

#### Phase 14.5: Audit and close [status: complete]
**Goal:** Run `audit-milestone` against the DoD on live evidence and close M14. **No tag** — the
8.6 rule, and `CONVENTIONS.md` records `Milestone completion tags a release: no`.
**Surface:** Docs
**HelpWanted:** no
**Audit:** [`docs/plans/2026-09-22-milestone-14-audit.md`](../plans/2026-09-22-milestone-14-audit.md)
**Completed:** 2026-09-22 · verdict **PASS WITH FINDINGS**

> **Ten criteria audited against live evidence, not against the phase reports.** The ABI was
> **diffed** — `Exports.cs`'s `EntryPoint` set at M14's opening commit versus `main`: 10 before, 10
> after, identical — because the DoD said *verified by diffing, not asserted*. The wire vocabulary
> was compared **by name set** rather than by line count: **0 removed, 15 added**, purely additive
> as scoping decision 3 predicted.
>
> **Nine criteria met; one met narrowly, and that one is the milestone's central claim.** The
> semantic pin makes a new divergence red for **eight shapes**, each reproduced before the fix and
> red after — and **fails for four more**, all reproduced as live green mutations, filed as
> **#364**. The DoD anticipated exactly this and said it must be *"recorded explicitly, never a
> line to quietly drop"*.
>
> **The pattern is the finding, not the four instances.** Five reviews across two phases each
> defeated this pin with a shape the previous round had not tried. That argues for reasoning about
> the pin's **coverage** — which trees, which spellings, which file kinds — rather than fixing four
> more instances and awaiting a sixth review.
>
> **Gap recorded rather than hidden:** no `pre-push-review` artifact exists for this milestone. The
> substance was covered by a different process — every task got a fresh-agent spec-and-quality
> review plus a per-phase whole-branch review, and five of those changed a design rather than
> polishing one — but the artifact the criterion names is absent, so the owner decides.

---

### ✅ Milestone 15 — A Standard for Pins  *(complete — 2026-09-22 → 2026-09-26)* [status: complete]

**Goal:** This repo defends its invariants with **drift pins** — tests that read source or config
and assert two copies of one truth agree. There are **at least nineteen** of them and **four** manifests,
accumulated across many milestones, each written to catch the bug in front of it. They have no
shared standard, and it shows. M15 establishes what a pin must do to be trusted, applies that
standard to every existing pin, and closes the backlog of missing and broken ones as
**consequences rather than as nine separate errands**.
**Started:** 2026-09-22
**Completed:** 2026-09-26 · verdict **PASS WITH FINDINGS**, 8 MET, 3 MET NARROWLY, 0 NOT MET
· [re-audit](../plans/2026-09-26-milestone-15-reaudit.md), after a first
[audit that FAILED](../plans/2026-09-25-milestone-15-audit.md) and is kept on record
**Design:** [`docs/superpowers/specs/2026-09-22-milestone-15-design.md`](../superpowers/specs/2026-09-22-milestone-15-design.md)
· full scope, DoD and risks in [MILESTONE.md](MILESTONE.md).
**Source:** M14's own audit. Its central criterion — *a NEW divergence reds* — was met **narrowly**,
and the four reproduced holes filed as [#364][m15-i364] carried an argument larger than themselves:
**the thing to reason about is a pin's coverage, not its assertions.**

[m15-i364]: https://github.com/MarcelRoozekrans/BlazorNative/issues/364

> **The thesis: a pin that can pass while checking nothing is not a pin — and today we cannot say
> which of ours can.** Vacuity is more general than "the scan stopped matching": any assertion of
> the form *for every X, assert Y* passes trivially when there are no X, whether X came from a
> regex, a directory walk, or a collection. `RouteMenuDriftTests` scans no files at all and still
> has the shape.
>
> **#357 is the thesis in miniature:** 14.1's completeness pin lacks an assertion its structurally
> identical 14.3 twin has. **The guards built to catch twin divergence have drifted from each
> other.**

**Phases:** 15.0 the pin standard `Mixed` · 15.1 close the nine gaps `Backend` · 15.2 define the
auth pin's coverage `Backend` · 15.3 the first live test, deep-link scheme `Backend` · 15.4 the
missing guards `Mixed` · 15.5 prose and the small corrections `Docs` · 15.6 audit and close `Docs`.

**Closes:** #364 · #357 · #296 · #297 · #302 · #291 · #298 · #356 · #365.
**No external dependency** — unlike M14, no phase needs a device, an Apple account, or an outside
contributor. That is deliberate.

#### Phase 15.0: The pin standard [status: complete]
**Goal:** Answer **what makes a test a pin** — the population is not enumerable by name — then
write down what a pin must do to be trusted, consolidate the 23 copy-pasted `RepoRoot()` helpers
into one so the population becomes *exactly* enumerable, and take a measured per-pin census.
**Surface:** Mixed
**HelpWanted:** no
**Design:** [`docs/superpowers/specs/2026-09-22-phase-15.0-design.md`](../superpowers/specs/2026-09-22-phase-15.0-design.md)
**Plan:** [`docs/superpowers/plans/2026-09-22-phase-15.0-pin-standard.md`](../superpowers/plans/2026-09-22-phase-15.0-pin-standard.md)
**Standard:** [`docs/pin-standard.md`](../pin-standard.md) · **Census:** [`docs/plans/2026-09-22-phase-15.0-census.md`](../plans/2026-09-22-phase-15.0-census.md)
**Completed:** 2026-09-22 · [PR #372](https://github.com/MarcelRoozekrans/BlazorNative/pull/372)
+ [PR #373](https://github.com/MarcelRoozekrans/BlazorNative/pull/373) · .NET 1111 → **1112**; JVM,
Android and iOS unchanged. **No production source change** — `tests/**` and `docs/**` only.

> **The population is enumerable by BEHAVIOUR, and that is the phase's deliverable.** `RepoRoot()`
> was copy-pasted into **24** test files. Consolidating it was not cleanup: **callers of the one
> shared helper are the pin population, exactly**, where no naming convention can enumerate them.
> The count had been wrong **four** times — `sixteen` by class suffix, `23` by method name, `25` by
> prediction, `26` after a commit in this very phase moved it. **Counting by what the code does is
> the only count that has held.**
>
> **It found a live, exploitable hole in a security guard.** Six unhardened comment strippers
> existed. One let a bare undeclared `NSLog` hide behind an ordinary URL on the same line, leaving
> all four `NSLogDriftTests` **green** over a tree that contained it — a pin whose own header calls
> it *"the sole pre-CI signal"* and notes `NSLog` is handed **keychain keys**. Now **one stripper,
> eight callers**. A raw scan confirmed the shipped shell never held a bare `NSLog`, so the
> blindness cost nothing — **checked rather than hoped**.
>
> **The census judges per FACT, not per file:** 27 files, 118 facts, **102 pins** —
> **93 conforms · 9 gap · 16 exempt**. Eight files are mixed, in two kinds, and one of those kinds
> was not predicted.
>
> **THE ENFORCEMENT VERDICT IS NEGATIVE, and that is the phase's most useful output.** Rule 2
> cannot be mechanically checked at acceptable cost. A convention test asserting every pin carries a
> count-style assertion scores **0 of 4** against the known defects, because all four **already
> execute** one — they floor the *manifest* or the *subtracted set* while the scanned set stays
> bare. Such a check would hand out a green over the only demonstrated false-green channel in the
> repo, **under a name claiming coverage**. A binding-aware analyzer would catch them, so the
> verdict is **cost, not impossibility** — and it is disclosed as revisable, with nothing pinning it.
>
> **Shipped open, by design:** `ShellStyleTableDriftTests`' name extractor collects every quoted
> string in the dispatch body, so a manifest name colliding with a Yoga value keyword reads as
> dispatched with **no arm written**. Item 1 for 15.1.
>
> **A hole in the milestone's own foundation, recorded rather than smoothed:** `RouteMenuDriftTests`
> is vacuous-capable and **invisible to every mechanism this phase built** — it compares two
> in-memory collections, so it never calls `BnRepo.Root()` and never enters the population.

#### Phase 15.1: Close the nine gaps [status: complete]
**Goal:** Bring every non-conforming pin up to the standard, **#357**'s asymmetry among them.
**Re-scoped by 15.0's enforcement verdict** — see *The enforcement verdict* in `docs/pin-standard.md`.
The original goal, *"make the standard mechanical — a new pin that can pass while checking nothing
reds"*, is **not achievable at acceptable cost** and is withdrawn: the cheap check scores **0 of 4**
against the known defects, because all four already execute an anti-vacuity assertion and the defect
is which side of the comparison it guards. **Rule 2 is a review obligation, not a mechanical one.**
What the census actually sized, in order:
1. The **live false green** in `ShellStyleTableDriftTests` — its extractor collects every quoted
   string in the dispatch body, so a manifest name colliding with a Yoga *value* keyword reads as
   dispatched with no arm written. A floor on the iterated set plus a negative control; 3 of the 9
   gap facts.
2. **Nine fixed-point assertions**, six of them copyable from `ConsoleErrorDriftTests`,
   `NSLogDriftTests` and `AndroidLogDriftTests` — every uncontrolled detector in the repo is an
   absence assertion, and the fix for one is a fixed point it must still hit.
3. **Optional: an inventory guard** — enumeration, never shape. A pin that reds when the population
   changes without the census being updated is decidable; *this pin is floored* is not. Build it only
   if it proves cheap.
4. **Decide the population's own limit**, `docs/plans/2026-09-22-phase-15.0-census.md` §9: the key is
   *callers of `BnRepo.Root()`*, so a vacuous-capable pin over two in-memory collections is invisible
   to it. **Deferred to 15.4 with #375**, ruled by the phase design before 15.1 began — the wrong
   second key reintroduces the name-based enumeration M15 spent a phase removing, and that is not a
   call to rush inside a fix phase. §9 records it as open rather than answered.
**Surface:** Backend
**HelpWanted:** no
**Design:** [`docs/superpowers/specs/2026-09-23-phase-15.1-design.md`](../superpowers/specs/2026-09-23-phase-15.1-design.md)
**Plan:** [`docs/superpowers/plans/2026-09-23-phase-15.1-close-the-nine-gaps.md`](../superpowers/plans/2026-09-23-phase-15.1-close-the-nine-gaps.md)
**Merged:** PR **#377**, 2026-09-23. Suite **1112 → 1132** — Analyzers 27 · Renderer 140 · Runtime 965.

> **Outcome: all nine gap facts closed, plus the live defect and the two non-pin detectors.** The
> mechanism held across all nine: every uncontrolled detector here is an **absence assertion**, and
> the fix for one is **a fixed point it must still hit**. The phase produced four anchor models, and
> the fourth is the one worth remembering — an **exempt subtree** that must keep holding live
> violations, a **spliced fixture** for a subject empty by construction, **the exclusion list itself**
> as a source of anchors, and the case where **no anchor is structurally available**, which ends in
> disclosure plus a named repair rather than a fix.
>
> **The census was wrong about item 6, and wider than recorded.** It read as a *commented-out*
> `BnSafeArea` wrap satisfying a raw-text match. The pin was in fact green over a wrap **simply
> deleted**, in all five files, because each file *documents* the mechanism it uses and the prose
> kept matching after the code was gone. Demonstrated before any code was written.
>
> **The whole-branch review found two fresh instances of the defect inside this branch** — absence
> loops with the iterated set unfloored, one of them in a fact this phase had just added, both
> mutation-proven rather than argued. Closed before the PR opened. The census rows that scored them
> as conforming now record why the overstatement survived three reads: **the assertion each one
> needed was present, and about the wrong set.**
>
> **Two decisions recorded.** §6.1: `BnRepo.cs`' by-name exemption needs no guard of its own, with
> the revisit trigger named — that file growing a third member. §6.3: resolved **by experiment**,
> not argument — the stale-dll channel is real but unreachable, because the same
> `ReferenceOutputAssembly` flag that forces the checkout fallback sits on the reference that keeps
> the analyzer freshly built.


> **Two residuals carried past this phase, and neither of them is this phase's work.** Both are
> disclosed at the pin that carries them; they are ledgered here so the disclosure is not the only
> place they exist.
>
> **1. Mentioning is not wrapping.** `BnSafeAreaCoverageTests` proves the name `BnSafeArea` appears
> in live, uncommented code in each of its five files — which is a real strengthening, because
> before 15.1 it was satisfied by a comment and green over a wrap that had been **deleted outright**.
> What it still cannot prove is that `BnSafeArea` is an **ancestor** of the page's content. A wrap
> moved to the wrong nesting level, or a component named in an unrelated position, reads the same to
> a name match. Closing it means mounting each page and asserting on the frame — a different and
> much larger pin. **It fails green**, which by the standard's own test makes it a defect rather
> than a footnote, and it is why the limit is written at the pin as well as here.
>
> **2. The Apple negative control's structural gap, which a fix round already tried and could not
> close.** Routing `ParseNameTable` through the shared stripper closed a false green in the three
> style-table facts and, in the same edit, took the teeth out of three of the Apple row's four fixed
> points: they are comment-derived, so their absence half became trivially true. The fourth is live
> code but is removed by the outermost-depth filter. **This is not fixable by finding a better
> anchor — that was attempted and the reason it fails is structural.** Swift puts `case` at `switch`
> depth, so every live quoted string in that body sits at least one level deeper than the arm
> labels; Kotlin puts its `when` arms level with a live guard and an `else ->` fallback, which is
> exactly why the Kotlin row keeps full teeth. The row still rules out a comment-collecting
> extractor and no longer rules out a depth-preserving widening; both directions were verified by
> mutation. The honest repair is a **fixture harness for `ParseNameTable`**, named and deliberately
> not built inside a fix round, because it is a new control design rather than a patch.

#### Phase 15.2: Define the auth pin's coverage [status: complete]
**Goal:** Answer **#364** by stating what the auth-semantics scan must cover — which trees, which
spellings, which file kinds — and closing its four reproduced holes as consequences of that
statement rather than as four patches.
**Surface:** Backend
**HelpWanted:** no
**Design:** [`docs/superpowers/specs/2026-09-23-phase-15.2-design.md`](../superpowers/specs/2026-09-23-phase-15.2-design.md)
**Plan:** [`docs/superpowers/plans/2026-09-23-phase-15.2-auth-pin-coverage.md`](../superpowers/plans/2026-09-23-phase-15.2-auth-pin-coverage.md)
**Completed:** 2026-09-24 · [PR #382](https://github.com/MarcelRoozekrans/BlazorNative/pull/382)
**Suite:** **1132 → 1163** — Analyzers 27 · Renderer 140 · Runtime 996, of which 15 are
`ReferenceDriftTests` counted by discovery. Census population 130 → **148** facts across **28**
files; the other 13 are the stripper's fixture harness, outside the population by Rule 1.

> **Outcome: all four of #364's holes closed, each measured green on the unfixed tree before its
> mechanism existed.** F1, half the Android shell unscanned. F2, the credential-caller count scoped
> to one file. F3, the shared comment stripper losing raw-string state and stripping past a `"""`
> body into live code. F4, an import alias rebinding the authenticator namespace so that every
> dotted token in the vocabulary became unseeable.
>
> **The mechanism is one roster, not four patches.** `src/shell-source-roots.json` is the single
> home for *what is the shell's source tree*, and every consuming pin accounts for every set exactly
> once as consumes / delegated / excluded. A partition makes **unmentioned** impossible **for a
> tree the roster lists or one inside the three `scanRoots` containers**, which is what "the pin
> did not look there" had been. It is not impossible for a tree the build compiles from outside
> them - that is residual 3, measured 11 of 11 green, and the qualifier belongs in the headline
> because the unqualified version was this phase's own repeated failure mode. Four review rounds then moved it from documentary to
> **binding**: the pins hold no root lists at all, the doors take a consumer name, and the call that
> proves coverage returns the very value the assertion consumes.
>
> **`templates/` is delegated, not unscanned** — recorded once, on the auth pin's consumer entry,
> with the delegate, the reason, and the guard that holds it,
> `TheAuthBearingShellFile_IsStillInTheTemplateMirrorList`. `src/auth-semantics.json` points at that
> record rather than restating it; a second copy of the terms is the defect this phase removed.
>
> **Thirteen claims were falsified by measurement and deleted rather than softened**, and the
> phase's own success criterion converged on **the pin's claims and its reach being the same size**
> rather than on *no route survives*. What replaced the last universal sentence is: *four
> mechanisms, each catching a named set of shapes, each shape measured green before its mechanism
> existed, and everything unmeasured in a residual list.*

> **Residuals carried past this phase. The fifteen-entry list is on the facts themselves and is
> reproduced in full in the PR body; only what outlives the phase is ledgered here.**
>
> **1. The raw platform integers.** `setAllowedAuthenticators(0x0000000F or 0x00008000)` is
> `BIOMETRIC_STRONG or DEVICE_CREDENTIAL` with no name for a token scanner to find. Measured
> **978 of 978 green** with the error arm intact. **This is the only residual of which "needs a
> parser" is true** — it needs type resolution over an Android classpath, so a Lint check or a
> compiler plugin, not a pin. Fails green.
>
> **2. Five ways to blind the machinery from inside**, each measured: a content-keyed filter inside
> the shared matcher; a filter inside a `ForPattern*` lambda; a new helper of the same name
> delegating to the per-line matcher; a path-keyed filter on the hit list after the coverage
> record; and — found by the final review, in the commit that added the ban partition — **a door
> the partition does not spell**. Adding a third `ShellSourceScan` door and routing a ban through
> it puts that ban in neither of the two lists every assertion reasons from: **32 of 32 green**
> with a live wrapped offender in both copies of the shell. A ban written as a parameterised
> `[Theory]`, and one delegating through a private helper, are the same class and were separately
> measured at 32 of 32. The commit had claimed *"a fact in neither half is a RED"*; that sentence
> is corrected at both of its homes and no fifth mechanism was built. All fail green. The general lesson is written at the pin: **a guard that RECEIVES a value
> cannot say where the value came from**, so each round's fix moved the hole one line further down
> rather than closing the class.
>
> **3. The derivation grammar is one build call deep, and subtractions have no backstop anywhere.**
> `EveryDerivedRootList_MatchesItsExternalRecord` compares the roster against the one call its
> pattern locates. `kotlin.setSrcDirs(listOf(…))` **replaces** the source dirs so a tree stops
> compiling; singular `kotlin.srcDir(rootProject.file(…))` adds one outside every `scanRoot`;
> XcodeGen `excludes:` drops files from the shipped target. Each measured **11 of 11 green** while
> changing what actually compiles, and the first shape recreates in two tokens the **AGP 9 incident
> that assertion's own message cites as the thing it prevents**. The message and the limit list now
> say what they do and do not catch. **The cheap closure is the dual of
> `EveryRootList_IsExternallyDerived`**: every source set and target found in the two build files
> must appear in the roster. Not built here — it is a new pin, not a patch.
>
> **4. The template's Gradle file is an unread second record.**
> `templates/…/android/build.gradle.kts` carries the same `kotlin.srcDirs` call byte-for-byte and
> nothing reads it, so `mirrorOf` is a choice rather than a necessity. Giving the mirror its own
> `derivedFrom` as well would turn `mirrorOf` into a real differential pin between the two Gradle
> files — the M14 shape this phase sits inside. Until then a narrowing of the template's own
> `srcDirs` reds nothing.
>
> **5. The enumeration key gained an error in each direction; the documented key is widened here,
> the decision stays with 15.4.** `grep -rl "BnRepo.Root()"` now misses `NSLogDriftTests`, which is
> still a pin but reaches the tree through `ShellSourceScan` in another file, and it catches
> `CommentStrippedSourceTests`, whose only two matches are in comments saying it is deliberately
> outside. §9 of the census asks what the key cannot see because a pin never touches the tree;
> **this is the same hole arriving from the other side**. The key is a **method-name proxy for the
> call graph** — the substitution `docs/pin-standard.md` scores four-for-four against — and it held
> only while proxy and call graph coincided. **Consolidation is what separates them, and 15.3
> routes another pin through the same roster**, so a second false negative arrives before 15.4
> runs. No interim pin was built. What this phase does is widen the DOCUMENTED key to
> `grep -rlE "BnRepo\.Root\(\)|ShellSourceScan\."`, measured to return **29 — exactly the 28
> plus `NSLogDriftTests`** — in the census and `docs/pin-standard.md`. The population decision
> deferred to 15.4 with **#375** should weigh both directions.
>
> **6. Ten CS1570 doc-comment warnings in the test tree, filed rather than fixed.** Three files —
> `ComponentReferenceDriftTests`, `PackageVersionPinTests`, `TextCollapseParityDriftTests` — carry
> badly-formed XML in `///` comments: an `<inheritdoc>` closed as `</summary>`, two `<Version>`
> fragments closed the same way, and two bare `&` characters. They are invisible today because test
> projects do not set `GenerateDocumentationFile`, and visible in one flag:
> `dotnet build -p:GenerateDocumentationFile=true`. **That is exactly why it is worth recording.**
> The release `validate` job enforces a zero-warning pack, and that mechanism is what orphaned
> **0.9.0** — a warning nobody could see until the gate that could see it ran. None of the three is
> in a file this phase touched. 15.5 is the natural home.

#### Phase 15.3: The first live test — deep-link scheme [status: complete]
**Goal:** Close **#296** using the mechanism rather than around it. Establish which behaviour is
correct, align the outlier, and pin it so the third copy in `AndroidManifest.xml` and its template
mirror cannot drift either. **It must red before it is fixed.**
**Surface:** Backend
**HelpWanted:** no
**Design:** [`docs/superpowers/specs/2026-09-24-phase-15.3-design.md`](../superpowers/specs/2026-09-24-phase-15.3-design.md)
**Plan:** [`docs/superpowers/plans/2026-09-24-phase-15.3-deeplink-scheme.md`](../superpowers/plans/2026-09-24-phase-15.3-deeplink-scheme.md)
**Completed:** 2026-09-24 · [PR #384](https://github.com/MarcelRoozekrans/BlazorNative/pull/384)
**Suite:** .NET **1163 → 1169** (Analyzers 27 · Renderer 140 · Runtime 996 → 1002: five
`DeepLinkSchemeDriftTests` facts plus one vector row) · Android instrumented **226 → 228**
(`BnDeepLinkReachabilityTest`) · iOS 271 and JVM 162 unchanged.

> **Outcome: #296 closed through the mechanism, and it redded before it was fixed.** The scheme
> now has one home, `src/deeplink-vectors.json`'s `scheme` key. `DeepLinkSchemeDriftTests` pins
> all six copies to it: both `MainActivity.kt`, both `AndroidManifest.xml`, `BnDeepLink.swift` and
> `Info.plist`.
>
> **The red.** Commit B `24917b4` added the eighth shared vector, `BLAZORNATIVE://settings → /settings`,
> with no fix. [Run 36004048485](https://github.com/MarcelRoozekrans/BlazorNative/actions/runs/36004048485),
> API 34, 228 tests, exactly one failure: `deep-link vector: BLAZORNATIVE://settings
> expected:</settings> but was:<null>`. `ios` was green on the same SHA — Swift already lowercased.
> The twins disagreed, and the shared vector saw it.
>
> **Reachability, as measured — hygiene, not a user-visible fix.**
> `BnDeepLinkReachabilityTest.theIntentFilter_resolvesLowercase_butNotAnUppercaseScheme` confirmed
> that the manifest filter resolves `blazornative://` and does **not** resolve `BLAZORNATIVE://`, so a
> browser or implicit intent never reaches the parser with that spelling.
> `anExplicitIntent_resolvesToMainActivity_independentOfTheScheme` confirmed that an explicit intent
> resolves anyway. The fix is therefore parity with iOS plus explicit-intent correctness. The
> deferral argument recorded in 0.11's migration note held for the filter and failed for explicit
> intents. Resolution is measured; delivery into `parseDeepLinkRoute` is inferred.
>
> **The green.** Commit C `1587af4` lowercases the scheme. The shell and template copies are
> byte-identical, and the mirror pin was proven by reverting only the template and watching
> `TemplateMainActivity_EqualsTheRepos_ModuloTheFallbackAndTheImport` go red.
> [android-instrumented](https://github.com/MarcelRoozekrans/BlazorNative/actions/runs/36030419938)
> 228/0 · [ios](https://github.com/MarcelRoozekrans/BlazorNative/actions/runs/36030419936) 271/0 ·
> [ci](https://github.com/MarcelRoozekrans/BlazorNative/actions/runs/36030419937) 1169 — all on
> `1587af4`'s exact `headSha`.
>
> **Mutation table (Rule 7): 13 rows plus one bonus, every row as predicted.** M1–M8 cover the floor,
> the vacuity contrast, a misspelling at each site kind, a dead mismatch detector and a
> comment-only negative. M9–M13 cover the comment-stripper branch, the Swift and plist extractors
> and the routed-vector anchor. The bonus, an always-true `UsesHomeScheme`, is caught by the anchor
> itself. Three rows also tripped the positive control, whose splice reads the mutated file —
> disclosed, not a defect. **Known gap, accepted:** the stripper mutations M9/M10 are full-line comments
> only, where Rule 7 prefers a same-line-after-code shape. It is not a false-green channel: the
> stripper treats `//` the same wherever it starts, `CommentStrippedSourceTests` covers the
> string-before-comment case, and an exactly-one floor reds whether the stripper keeps too much or
> too little.
>
> **Not covered (the pin's Rule 5 list):** a generated app that renames its scheme; whether the
> parsers *use* the declaration, which only the shared vectors on the advisory device lanes catch;
> a site not listed in `Sites`, which fails green; and a second declaration, which reds on the
> floor as unmodelled rather than as a mismatch. A scheme assembled from parts at a listed site
> reds; the first draft of the list said it failed green, and the final review corrected it. No API, wire or ABI change:
> outside tests and vectors, `MainActivity.kt` is the only `src` diff.

#### Phase 15.4: The missing guards [status: complete]
**Goal:** Close **#297** and **#302** — a pin that does not exist, and a release-notes guard that
does not exist — each written to the 15.0 standard. Also **#375**, and with it the population-key
decision 15.1 deferred here: `docs/plans/2026-09-22-phase-15.0-census.md` §9 asks whether the Rule 6
population is the population M15 wants, and #375 is the vacuous-capable pin the current key cannot
see. Decide the key first; #375 follows from it rather than the other way round.
**Surface:** Mixed
**HelpWanted:** no
**Design:** [`docs/superpowers/specs/2026-09-24-phase-15.4-design.md`](../superpowers/specs/2026-09-24-phase-15.4-design.md)
**Plan:** [`docs/superpowers/plans/2026-09-24-phase-15.4-missing-guards.md`](../superpowers/plans/2026-09-24-phase-15.4-missing-guards.md)
**Completed:** 2026-09-25 · [PR #388](https://github.com/MarcelRoozekrans/BlazorNative/pull/388), guard follow-up [PR #392](https://github.com/MarcelRoozekrans/BlazorNative/pull/392)
**Suite:** .NET **1169 → 1176** (Analyzers 27 · Renderer 140 · Runtime 1002 → 1009: five
`PatchKindDriftTests` facts plus two `ReleaseParserVersionPinTests` facts) · Android instrumented
228, iOS 271 and JVM 162 unchanged — no shell source moved.

> **Outcome: all three named issues closed.** #375's population-key decision, #297's missing
> patch-kind pin, and #302's missing release-notes guard, each built and mutation-proven to the
> 15.0 standard.
>
> **#375 — the population key stays *tree-readers*; a hand-kept register covers the rest.** §9 of
> the census asked whether Rule 6's population is the population M15 wants. Decided: yes, with a
> named exception — a `[Pin]` attribute was rejected as declared-not-derived, so pins over
> in-memory collections are listed by hand in `docs/pin-standard.md`, directly under Rule 6.
> `RouteMenuDriftTests` is the register's first row. Its two comparison facts were vacuity-capable
> individually — measured red-before-fix: with `BnDemo.Destinations` emptied,
> `EveryMenuRow_PointsAtARoutedPage` passed over nothing while its sibling still caught the defect
> on its own floor. `AssertBothSidesNonEmpty` now floors both sides of every comparison. M1–M4
> confirmed each shape: M1 empties `Destinations` and both facts red on the new floor; M2 empties
> `RoutedPages()` and both comparison facts red the same way, `TheTwoExemptions_…` unaffected; M3
> removes the floor call from one fact alone and reproduces the original vacuity; M4 adds a ghost
> route and the coverage fact reds naming it. The counts in census §1 and §3 remain counts of
> tree-readers, as the census always said — the register is not added to them.
>
> **#297 — `PatchKindDriftTests`, four facts plus the control, mutation-proven M1–M10.** Every
> `RenderPatch` subclass now encodes through the real `FrameEncoder` and is held against
> `BlazorNativePatchKind` and the Kotlin/Swift patch-kind `when`/`switch` arms, both directions.
> `MinimumSubclassCount = 9` is confirmed load-bearing by M6; M1–M3 red a missing or revived arm on
> each shell; M4–M5 red an unencodable or misrouted subclass; M7 is the corrected vacuity contrast
> — an emptied subclass scan passes fact 1 but fact 2 stays red on "declared kinds no subclass
> produces", an implicit reverse floor; M9–M10 red a moved anchor and a broken control. M8 was
> re-run in fix round 1: the original line-comment plant could never match the arm regex regardless
> of stripping, so it proved nothing; the re-run plants a block comment at arm indentation, green
> with `CommentStrippedSource.Strip` in place and red — naming the arm — with `Strip` bypassed,
> which is the actual demonstration that the stripper does real work on this pin's subject.
>
> **#302 — the reproduced cause, the guard, and the live red.** release-please 17.6.0 with parser
> 0.4.1 drops any commit-body chunk that throws while parsing, logged at debug level only, so the
> workflow stays green while the changelog silently loses content: `cf8e956` lost its headline (the
> 0.12.0 breaking change), and `6ec3894` lost a later chunk that turned out to be a sub-commit
> repeating its own headline, so nothing was actually missing from that changelog. The `!`
> breaking-change marker does not sidestep it, and a fenced code block does not protect a line
> either — confirmed by running the real parser both ways. `scripts/commit-parse-check/check.js`
> runs that same real parser, at the release-please version and the
> `@conventional-commits/parser` version `release-please-action` bundles
> (`ReleaseParserVersionPinTests` holds both pairs in sync), as two new `footer-check` steps. The live
> red is [scratch PR #389, run 36045241913](https://github.com/MarcelRoozekrans/BlazorNative/actions/runs/36045241913):
> only the parse step failed, naming `unexpected token '(' at 3:28` on a planted `cf8e956`-shaped
> line, while the self-tests on the same run passed; the branch was closed unmerged and deleted
> after the check was observed. Cause and reproduction are also recorded on
> [#302](https://github.com/MarcelRoozekrans/BlazorNative/issues/302#issuecomment-5820373973).
>
> **Not covered (the three Rule 5 lists, one line each).** `RouteMenuDriftTests` carries a Rule 5
> block, added in the final review — as a register entry outside Rule 6 it covers only the
> in-memory comparison between `SampleAppPages.All` and `BnDemo.Destinations`, nothing on the tree
> and no third mechanism to reach a page. `PatchKindDriftTests` does not cover arm *bodies* (that
> kind 6 decodes `SetStyle` correctly is `FrameEncoderTests`' job), the reserved id's meaning, the
> template's copy of `NativeFrameAdapter.kt` (delegated to `TemplateDriftTests`), or a subclass
> whose override argument is present but wrong. `check.js` does not restate the parser's grammar
> as a rule of thumb — "nested parentheses" is narrower than the real throwing shape in both directions, which
> is why it runs the real parser rather than a regex.
>
> **The final review triaged the ten deferred minors: four fixed before merge, six accepted and
> recorded.** Fixed: the `@conventional-commits/parser` version, now recorded in
> `action-version.json` and asserted by `TheGuardsLockedParser_IsTheRecordedVersion`; the
> CONTRIBUTING example, now the full `[Singleton(As = typeof(IDetector), AllowMultiple = true)]`
> form confirmed dropped by the real parser, with "a common cause" in place of "the usual cause";
> the `squashMessage` comment, which now says it approximates GitHub's squash; and the pin's Rule 5
> bullet, which now names `release-please.yml`. Accepted and recorded: `PatchKindDriftTests`'
> positive control splices Kotlin only; `TheEncodedKinds_AreExactlyTheLiveEnum_BothWays`'s
> `Assert.True` short-circuits so M5 is only half-observable per run; the per-shell arm floor is
> `Count > 0`, not `>= LiveKinds().Length`; Task 3's own report initially mis-listed the arm set, a
> report-only error; an unreadable messages file exits 1 by an uncaught throw where the header says
> 2; and the Suite line above omits that `android-instrumented` attempt 1 on `188f162` failed on
> infrastructure before any test ran — a system-image download "Premature EOF" — passing on attempt
> 2 with 228/0.

#### Phase 15.5: Prose, and the small corrections [status: complete]
**Goal:** Answer **#291** for the three unpinned documentation transcription pairs M14 found, and
land **#298**, **#356**, **#365**.
**Surface:** Docs
**HelpWanted:** no
**Design:** [`docs/superpowers/specs/2026-09-25-phase-15.5-design.md`](../superpowers/specs/2026-09-25-phase-15.5-design.md)
**Plan:** [`docs/superpowers/plans/2026-09-25-phase-15.5-prose-and-corrections.md`](../superpowers/plans/2026-09-25-phase-15.5-prose-and-corrections.md)
**Completed:** 2026-09-25 · [PR #397](https://github.com/MarcelRoozekrans/BlazorNative/pull/397), record and final-review fixes [PR #399](https://github.com/MarcelRoozekrans/BlazorNative/pull/399)
**Suite:** .NET **1176 → 1186** (Analyzers 27 · Renderer 140 · Runtime 1009 → 1019:
`DocsSamplesDriftTests` +7 over three fix rounds · `DocsNameDriftTests` +2 · one fact grown onto
`TextCollapseParityDriftTests`) · Android instrumented 228, iOS 271 and JVM 162 unchanged — no
shell source moved. `#397` (the phase PR) merged as `0bdeb84` before this record was written, while
`ci`, `ios` and `android-instrumented` were still running on its head; all three finished green on
`1b675a9`, including the new "Docs samples compile" step (33 compiled, 3 skipped).

> **Outcome: the audit closes #291, the two guards it left behind close #298 for real, #365's three
> prose pairs are answered one by one, and #356 is corrected everywhere without a behaviour change.**
>
> **The audit's headline: 46 false claims across 19 of the 20 hand-written pages, plus 6 coverage
> gaps.** Only `migrating/typed-lengths.md` had nothing false. **The most consequential finding was
> `api-stability.md`, the published compatibility contract**: its hand-maintained type counts were
> stale, its PROVISIONAL table omitted `BnLog`/`BnLogLevel` and the whole `BlazorNative.Testing`
> package, it said "six of seven packages" are baselined when seven of eight are, it linked a closed
> docs issue as the ABI-growth case instead of the real one, and it told the page's own reader that
> iOS "has never run on physical iOS hardware" — false since M14's device report on #17/#213. Nine
> public types added since the tier table has no tier anywhere; the page now says so openly rather
> than silently.
>
> **The two guards, `DocsSamplesDriftTests` and `DocsNameDriftTests`, are the docs pin pair #291
> asked for — one fence parser (`tools/BlazorNative.DocSamples`), so the CI compile step and the
> pins cannot disagree about what a fence is (Rule 8).** The CI "Docs samples compile" step compiles
> every `component`/`file`/`statements` fence on the 20 pages, through the generator; `DocsSamplesDriftTests`
> itself never invokes a compiler (its own Rule 5 says so) — it holds every fence to a declared kind.
> `DocsNameDriftTests` resolves every inline `` `Bn…` ``/`` `BlazorNative…` `` span against the
> shipped surface, shell declarations, tracked file names and analyzer string literals. **Three fix
> rounds on the samples pin, each closing a real hole rather than a cosmetic one:** round 0 shipped
> with **indented fences invisible end to end** — six `analyzers.md` samples, two spaces deep inside
> list items, were unclassified and uncompiled while the pin stayed green; round 1 fixed the
> CommonMark 0–3-space indent and found **four `skip` classifications that were dodges** under the
> owner's no-workarounds rule rather than fences that were genuinely uncompilable, compiling all
> four; the same round added the **named-component mechanism**, `bn-sample=component:<Name>`, so a
> second fence on a page can reference the first one's generated file by name, which is what let
> `testing-harness.md`'s `SettingsPage` and `state.md`'s `BnThemedPanel` compile as real cross-fence
> consumers instead of being left as `skip`. Final counts: 63 fences on the 20 pages, 36 in the
> compiled-language scope, of which 33 compile and 3 are genuinely uncompilable — a signature
> listing and two ✗ counterexamples that compile-and-throw by design. S1–S10 mutation-proven,
> including two vacuity contrasts (S4: the `migrating/*` version exemption passes, and reds when the
> directory name is perturbed; S8: `HandWrittenPages` emptied with the floor assert deleted passes
> over zero pages, proving the floor is what makes the fact mean anything). **The names pin's own
> history is a narrowing, not a widening:** the shell-declaration source first attributed every
> member in a file to every `Bn…` container that file declared — `BnWidgetMapper.swift` alone
> declares 14 containers, so one local variable resolved as a member of all of them — fixed by
> scoping to `func`/`fun` only, one container per file, the file's own stem. A later round nearly
> widened .NET reflection to the full public-and-internal surface to resolve one real span,
> `BnListWindow.Compute`; review called that a project-wide loosening and it was reverted to a
> **line-scoped "internal" prose gate** instead — a non-public member resolves only on a doc line
> whose prose says "internal" outside any backtick span, so code that merely contains the word
> cannot open the gate. Final count: 266 resolved spans, re-measured after the audit's own edits
> moved eleven of them off `api-stability.md`. N1–N6 mutation-proven, including the N6 vacuity
> contrast and an N3 re-run that caught a real bug before it shipped: a directory merely containing
> a dot (`BlazorNative.Apple`) was read as having a file extension, manufacturing a false resolution.
> Both pins moved the .NET count by measurement at every round, never by computation, matching the
> Global Constraint.
>
> **The widget pin, `TextCollapseParityDriftTests`' new fact, passed on #298's own regression in its
> first committed form and was rewritten to compare the named class exactly.** The original fact
> used `\bSwitch\b`, a word-boundary search over the whole claim text; run against `BnSwitch.razor`'s
> real pre-fix wording, `"Android: SwitchMaterial/Switch."`, it **passed**, because `\bSwitch\b`
> matches the standalone `Switch` after the slash without ever looking at what follows `Android:`
> specifically — a false green on the exact defect the pin exists to catch. Rewritten to extract the
> first token after `Android:` (and after `<c>…</c> on Android` in published docs) and compare it
> with `==` against the shell's derived widget class, never a regex search over the whole file;
> re-run against the same pre-fix text, it now reds naming `SwitchMaterial` against the derived
> `Switch`. Widening the scan from a hand-picked file list to every `.razor`/`.cs` file under
> `src/BlazorNative.Components`, and from internal comments alone to published `///` summaries too,
> surfaced claims the original #298 grep sweep never found. **Six wrong widget claims in total:**
> `BnSwitch` (#298 itself, `SwitchMaterial/Switch` → `Switch`, the framework widget), `BnCheckbox`
> (`MaterialCheckBox` → `CheckBox`), `BnPicker` (bare `Spinner` → `BnSpinner`, a `Spinner` subclass),
> `BnSlider` on iOS (`UISlider` → `BnSliderView`, the iOS 26 exact-value shim), `BnImage` on iOS
> (`UIImageView` → `BnImageView`, which carries the decoded pixel size), and `BnView` on Android
> (`FrameLayout` → `BnYogaFrameLayout`, which suppresses the framework's own layout pass). Two
> separate floors, one per scan: `floor: 5` for internal-comment claims and `floor: 11` for
> published-doc claims, measured once the scan moved from `Match` to `Matches` in the second fix
> round, so each means "every occurrence found" rather than "whichever occurrence came first".
>
> **F6, F7 and F8 — #365's three prose pairs — answered one by one, with the DoD's own reasoning for
> whether each is pinned.**
> - **F6** — stale "nine exports" prose in three CI comments, two of them never touched by the PR
>   that claimed to have fixed all copies. **Not pinned, not needed: the duplicate was removed**, so
>   the count now appears only in the assertion that holds it. Each comment points at that assertion
>   instead of repeating the number, so there is no second copy left to drift out of step.
> - **F7** — `GITHUB-SETUP.md` and `ios.yml` both called the device leg "already-required" when only
>   its *result* is gated through the required `ios-build` aggregator, not its own context.
>   **Pinned: no.** This is prose against prose about CI state — a test would only restate whichever
>   side it chose, and the truth lives in GitHub's live branch protection, not in anything the repo
>   itself carries. Corrected in both files and recorded with this reasoning, not tested.
> - **F8** — the device-verification handover's own DoD item still asked for the device-build lane
>   Phase 14.4 already built. **Pinned: no**, for the same reason as F7: a claim about what CI state
>   already exists, checked against no mechanism but a reader, and no more provable by a repo-local
>   test than F7 is. Corrected to match the handover's own `:315–319`.
>
> **#298 and #356, and the split issue.** #298's own component, plus five siblings the widened scan
> found, are corrected in both their internal comments and their published XML docs, held to
> `TextCollapseParityDriftTests`' new fact. #356's secure-storage legend is corrected in its three
> copies together — `BnSecureStorage.swift`, `ShellBridge.kt` plus its byte-identical template
> mirror, and `IMobileBridge.cs`'s public XML doc — scoped to the Android auth-bound **SET** path
> the code actually reaches (`getWithAuth` of an existing item cannot produce `Unavailable`; a
> denied or unavailable prompt there always folds to `AuthFailed`), with iOS's matching behaviour
> stated as **not established**, pointing at the split issue **#396**: *"iOS secure storage on an
> unenrolled device may return Ok where Android returns Unavailable."* #396 pre-existed at task
> start and was verified against the brief's requirements rather than refiled. `git diff --stat` and
> a hunk-by-hunk read of every `src/` change in both tasks confirm comments and XML docs only, and
> `git diff -- '**/PublicAPI*'` is empty.
>
> **Owner decisions left open, both already surfaced rather than buried.** Nine public types added
> since the tier table has no tier anywhere; the list now lives in
> `docs/plans/2026-07-21-phase-11.3-api-tiers.md` §8, "Not yet tiered — pending owner decision", and
> `api-stability.md` links it by name and count-free. The audit record's `## Code questions raised`
> holds seven items the audit found but did not fix in place, since fixing them changes behaviour or
> API tiers — five are still open, and two (the `Directory.Build.targets` "Six packages" comment and
> the version guard's `v`-prefix gap) were closed in fix round 1. Headline open ones: the
> stderr-pump twin divergence between iOS's `BnStderrPump.sink` (re-gates at the shell's level) and
> Android's `toLogcat` (does not), and the `IMobileBridge` consume-only policy gap `HostSession.cs`
> enforces for `INavigationManager` but not for `IMobileBridge`.
>
> **The live red.** Commit `bd0ab8b` broke `guides/safe-area.md` fence 1 with `Padding="16px"` on
> this follow-up branch, `docs/15.5-record`, since the phase PR's own live-red step could not run
> before the owner merged #397. [CI run
> 36119508755](https://github.com/MarcelRoozekrans/BlazorNative/actions/runs/36119508755) **FAILED**,
> and the only failing step was "Docs samples compile", naming `CS1003` in
> `Website_docs_guides_safe_area_1.razor` — the sample the mutation broke, by name, exactly as the
> pin's own doc comment promises a docs-sample break will fail. Reverted as `ae99eab`.
>
> **Not covered — each pin's Rule 5 list, one line each.** `DocsSamplesDriftTests`: whether a sample
> *means* what the prose around it claims is never checked; a `skip` sample is held only to carrying
> a reason, never compiled; the actual build runs in CI, not in this test. `DocsNameDriftTests`: a
> name's prose meaning is unchecked — a real type can still expire out from under a true sentence; a
> span without the `Bn`/`BlazorNative` prefix is invisible to it; a member is checked to exist, not
> to carry the signature the prose implies; the shell-member map is file-scoped, not brace-scoped,
> so an unrelated `func` in the same file as a matched container could in principle borrow its name;
> the "internal" gate is whole-line, not clause-scoped, and covers a dotted member only, never a
> bare non-public type name. `ComponentDocs_NameTheAndroidWidgetClassTheShellActuallyBuilds`: iOS
> claims are prose against `BnWidgetMapper.swift`'s `switch` arms, not a parseable table the way
> Kotlin's `when` is, so only the Android side is mechanically checked; a claim with no literal
> `Android:`/`<c>…</c> on Android` marker, or one stated only in free prose, is checked by hand and
> is not scanned.

#### Phase 15.6: Audit and close [status: complete]
**Goal:** Run `audit-milestone` against the DoD on live evidence and close M15. **No tag** — the
8.6 rule, and `CONVENTIONS.md` records `Milestone completion tags a release: no`.
**Surface:** Docs
**HelpWanted:** no
**Design:** [`docs/superpowers/specs/2026-09-25-phase-15.6-design.md`](../superpowers/specs/2026-09-25-phase-15.6-design.md)
**Plan:** [`docs/superpowers/plans/2026-09-25-phase-15.6-audit-and-close.md`](../superpowers/plans/2026-09-25-phase-15.6-audit-and-close.md)
**Completed:** 2026-09-25 · [PR #408](https://github.com/MarcelRoozekrans/BlazorNative/pull/408) — the audit phase is complete; the milestone is not, see 15.7–15.8

> **Outcome: the audit FAILS, and that is the audit working.** [`docs/plans/2026-09-25-milestone-15-audit.md`](../plans/2026-09-25-milestone-15-audit.md)
> records 7 MET, 2 MET NARROWLY and 2 NOT MET:
> - **Item 4, every pin assessed: NOT MET.** `LayoutSurfacePinTests` and `DefaultStructTrapSweepTests`
>   are named as pins in this milestone's own MILESTONE.md, but they do not read the tree. So they
>   are outside the census population, and neither has a verdict anywhere. This is the hole census
>   §9 warned about.
> - **Item 8: NOT MET.** #357's fix landed in 15.1, but the issue was never closed, and the census
>   claimed twice that it had been.
>
> Seven carried items are filed as #401–#407, beside #396. The owner chose to keep the FAIL on
> record, close the gaps in 15.7, and re-audit in 15.8.

#### Phase 15.7: Close the audit gaps [status: complete]
**Goal:** Close the two NOT MET items from the 15.6 audit, and one overclaimed register row:
- close **#357** with its evidence;
- give `LayoutSurfacePinTests` and `DefaultStructTrapSweepTests` a verdict, and sweep the remaining
  non-population test files once for in-memory two-copy pins, so that the non-tree population is
  measured instead of assumed;
- make `RouteMenuDriftTests`' register row true for every fact, and give its Rule 3 status a
  disposition;
- file the three unfiled 15.2 residuals.
**Surface:** Mixed
**HelpWanted:** no
**Design:** [`docs/superpowers/specs/2026-09-26-phase-15.7-design.md`](../superpowers/specs/2026-09-26-phase-15.7-design.md)
**Plan:** [`docs/superpowers/plans/2026-09-26-phase-15.7-close-the-audit-gaps.md`](../superpowers/plans/2026-09-26-phase-15.7-close-the-audit-gaps.md)
**Completed:** 2026-09-26 · [PR #415](https://github.com/MarcelRoozekrans/BlazorNative/pull/415)
**Suite:** .NET 1186 → 1200, measured; Android 228, iOS 271 and JVM 162 unchanged.

A read-only sweep of every non-tree test file
([`docs/plans/2026-09-26-phase-15.7-nontree-sweep.md`](../plans/2026-09-26-phase-15.7-nontree-sweep.md))
read all 93 files that hold a `[Fact]`/`[Theory]` and never reach the tree, found 15 of them holding
pins, 40 pin facts total, and gave every fact a per-rule verdict; 29 facts had gaps. **Every pin
fact now has a verdict: 25 of the 29 gap facts now conform on every rule, 1 was retired as a
tautology, and 3 remain partial** (rows 12 and 15 on Rule 2, row 38 on Rules 3 and 5). Outside the
40, group C stays partial on Rule 2, group E on Rule 5, and group D has no floor of its own. The
remaining partials are named per row in the register. Every mutation table, the row 37 provenance trace, the Activator proof and
the row 17 decision are transcribed into
[`docs/plans/2026-09-26-phase-15.7-record.md`](../plans/2026-09-26-phase-15.7-record.md), which
survives after the phase's gitignored SDD reports are deleted; `docs/pin-standard.md`'s register
points there for its Rule 7 cells.

**The fixes, by family:**
- **Layout surface** (`LayoutSurfacePinTests`, `LayoutSurfaceSequenceBandTests`, rows 5–15 and group
  D): a third hand copy of the item/container surface, `ItemNames`/`ContainerNames`, was pinned back
  to the declaration; the component-derivation and redeclaration sweeps got measured floors, a
  `BnView` anchor and fixed-point controls; the collision and band sweeps got per-row floors and
  controls fed synthetic `RenderTreeBuilder` frames.
- **Struct trap, lengths, binding frames, enum prefixes** (rows 19–22, 28, 35, group F): the
  struct-trap sweep now compares `new T()` against the primary constructor's declared defaults by
  **value**, not by existence of a ctor, catching a `WrongValueFixture` the old check missed; nested
  public value types are now swept; the length, binding-frame and enum-prefix sweeps each got a
  measured floor and an extracted-detector control.
- **Style partition, route menu, image polish, forwarded names** (rows 1, 2, 4, 37, 38, groups C and
  E): the route-menu absence detectors got extracted helpers and planted-ghost/planted-dangling
  controls; four tautological image-polish fixture equalities were deleted and the one genuine
  two-literal pin was kept; a Rule 5 note was added for the near-tautological forward-target facts.
- **Rule 5 disclosures** (rows 17, 23, 24–26, 27, 30): each remaining pin got a "what this does not
  cover" block; row 17 was **widened** rather than merely disclosed, to sweep all seven shipped
  packages instead of two, proven by a mutation against a planted stray mark.

**Row 37 decision: retired.** `NativeRenderer.StyleAttributes` is defined as the union of its two
halves, both generated from `src/wire-vocabulary.json`, and the union already has two independent
pins in `WireVocabularyCodegenTests`. No independent third copy exists, so the fact was retired as a
tautology, per the NavigationTests 7.6 precedent, rather than re-pointed.

**#357: closed 2026-09-25 by #408's merge, through an accidental "close #357" keyword in that PR's
next-steps list.** The fix itself is d481dae / #377, from Phase 15.1. 15.7 did not close it; it
found the issue already closed and posted an evidence comment. Do not credit 15.7 with the close.

**Issues filed:** #411 (subtractive build calls — `setSrcDirs`, a singular `srcDir`, XcodeGen
excludes — pass the shell source roster's derivation check), #412 (the template's
`build.gradle.kts` is an unread second record of the shell source dirs), #413 (ten CS1570
malformed-XML doc-comment warnings in the test tree, hidden until `GenerateDocumentationFile`),
#414 (a tree-reading differential pin for cross-language ABI and wire constants, read from Kotlin,
Swift and C and compared with .NET, replacing group A's common-mode-blind half-pins).

**What each pin still does not cover** is stated per row in `docs/pin-standard.md`'s register, under
the Rule 6 heading "The register — pins that do not read the tree".

**Lesson:** a PR body's next-steps list can close an issue through GitHub's keyword matching, so
write "#N to be closed", never "close #N".

#### Phase 15.8: Re-audit and close [status: complete]
**Goal:** Re-run `audit-milestone` on live evidence after 15.7, and close M15 if every DoD item is
MET or MET NARROWLY with its reason. **No tag**, per `CONVENTIONS.md`.
**Surface:** Docs
**HelpWanted:** no
**Design:** [`docs/superpowers/specs/2026-09-26-phase-15.8-design.md`](../superpowers/specs/2026-09-26-phase-15.8-design.md)
**Plan:** [`docs/superpowers/plans/2026-09-26-phase-15.8-reaudit-and-close.md`](../superpowers/plans/2026-09-26-phase-15.8-reaudit-and-close.md)
**Completed:** 2026-09-26 · [PR #419](https://github.com/MarcelRoozekrans/BlazorNative/pull/419)
**Audit:** [`docs/plans/2026-09-26-milestone-15-reaudit.md`](../plans/2026-09-26-milestone-15-reaudit.md)
**Suite:** .NET 1200 → 1201, from a clean rebuild; Android 228, iOS 271 and JVM 162 unchanged.

**The re-audit failed once before it passed, and both results are on record.** The first draft
scored item 4 MET NARROWLY; the reviewer ruled it NOT MET, because the non-tree register assessed
pins against Rules 2, 3, 5 and 7 and never against Rule 4, a minimum clause of DoD item 3. The
owner ruled "fix inside 15.8, record both": the FAIL was committed on its own, every register row
then got a Rule 4 cell citing a mechanism checked against the code, `BnActivityIndicatorTests` was
registered, census row 27a was split, and the two reviewer mutations that had survived now red.
Item 4 re-measured MET NARROWLY; final verdict **PASS WITH FINDINGS**, 8 MET, 3 MET NARROWLY, 0 NOT
MET. Filed: #417 (unpinned cross-language demo goldens and the `BuildHostGraph` mirror), #418 (test
warnings: 46 BL0006, 2 CS8669).

**Lesson:** a plan that narrows a DoD clause to a subset of the rules produces an audit that
inherits the narrowing. The 15.7 plan listed Rules 2, 3, 5 and 7; the DoD named Rule 4.

---

### ✅ Milestone 16 — Unblock the Dispatch Lane  *(complete — 2026-09-26 → 2026-10-14)* [status: complete]
**Completed:** 2026-10-14 · verdict **PASS WITH FINDINGS**, 8 MET, 2 MET NARROWLY, 0 NOT MET
· [re-audit](../plans/2026-10-14-milestone-16-reaudit.md), after a first
[audit that FAILED](../plans/2026-10-01-milestone-16-audit.md) and is kept on record

**Goal:** Give the renderer one .NET-owned thread so exports stop blocking on async handlers —
freeing the shell's dispatch lane (#345), taking Android back off the main thread (#346), and
delivering faults after the first await to the shell (#8) — with **no ABI change**. Today the
lane-blocking `GetAwaiter().GetResult()` is both the deadlock and, by accident, the only thing
serialising renderer work, so the two must be separated rather than the wait simply removed.
**Started:** 2026-09-26
**Design:** [`docs/superpowers/specs/2026-09-26-milestone-16-design.md`](../superpowers/specs/2026-09-26-milestone-16-design.md)
· full scope, DoD and risks in [MILESTONE.md](MILESTONE.md).
**Closes:** #345, #346, #8. **Re-assesses on measurement:** #9. Five phases after the 2026-09-26 fold.

#### Phase 16.0: The render-thread spike [status: complete]
**Goal:** Measure whether a .NET-owned single-thread dispatcher can replace `InlineDispatcher` —
exports post and wait for the synchronous part, continuations marshal back — against all tests,
`MountSyncTests`, the navigation dispatch-window tests, and 13.2's `Dispose → InvokeAsync`
recursion. Output a measured go/no-go; **a no-go stops M16 and goes to the owner.**
**Surface:** Backend
**HelpWanted:** no
**Design:** [`docs/superpowers/specs/2026-09-26-phase-16.0-design.md`](../superpowers/specs/2026-09-26-phase-16.0-design.md)
**Plan:** [`docs/superpowers/plans/2026-09-26-phase-16.0-render-thread-spike.md`](../superpowers/plans/2026-09-26-phase-16.0-render-thread-spike.md)
**Completed:** 2026-09-26 · [PR #422](https://github.com/MarcelRoozekrans/BlazorNative/pull/422)
**Conclusion:** [`docs/plans/2026-09-26-phase-16.0-spike-conclusion.md`](../plans/2026-09-26-phase-16.0-spike-conclusion.md)

**PROCEED, not a clean GO.** 5 of 7 criteria met: G2, G4, G5 and G7 cleanly, and G3 on its named
tests only. G1 and G6 fail as written. No failure is unfixable, so, per the spec's rule, M16
proceeds and every failure is a named 16.1 requirement. There are **11**. The spike code stays on
`spike/16.0-render-thread` at `9df59f0`, unmerged. #345 is freed on the spike: the export returns
within 1 s with the host call open, and the continuation renders on the render thread. The thread
hop costs microseconds.

**The finding that matters most:** a navigation issued while another handler is suspended waits
for that handler, because one capture-window depth counter spans the `await`. It caused four of
the six JVM failures, and it is requirement 1.

**Lesson, the near-miss:** the first JVM run reported a false 162/0. The win-x64 NativeAOT publish
failed because `vswhere` was not on the shell PATH, and Gradle loaded a stale library built from
`main`. Check the publish exit code and the library's timestamp before trusting a JVM count.

#### Phase 16.1: The render thread [status: complete]
**Goal:** Replace the inline dispatcher with a .NET-owned render thread and carry the 16.0 spike's
11 requirements: correct the false `Exports.cs` comment first, free the lane on yield and flip
`DispatchLaneBlockingTests`, scope the capture window per dispatch, pin render-thread ownership,
move `MountSyncTests` from the type name to behaviour, write the rc contract once, make shutdown
quiesce, and fix both shells' frame paths. **Also delivers async faults** — a reserved notice op
over `hostCallBegin`, routed to both shells' `onError` — folded in from the former 16.2 so there is
never a merged state where a fault after the first await is only logged. Closes #345 and #8.
> **Renumbered 2026-09-26.** The former Phase 16.2 "Async faults" was removed and folded into 16.1,
> so the former 16.3, 16.4 and 16.5 are now 16.2, 16.3 and 16.4. The 16.0 conclusion keeps the old
> numbers as written: its "16.2" means 16.1, its "16.3" means 16.2, and its "16.4" means 16.3.
**Surface:** Backend
**HelpWanted:** no
**Design:** [`docs/superpowers/specs/2026-09-26-phase-16.1-design.md`](../superpowers/specs/2026-09-26-phase-16.1-design.md)
**Plan:** [`docs/superpowers/plans/2026-09-26-phase-16.1-render-thread.md`](../superpowers/plans/2026-09-26-phase-16.1-render-thread.md)
**Completed:** 2026-09-27 · [PR #428](https://github.com/MarcelRoozekrans/BlazorNative/pull/428) · #345 and #8 closed with evidence

> **16.1 outcome: the render thread shipped, #345 and #8 are fixed in code, and all 11 spike
> requirements are accounted for. Three are carried in part, and each is named below.** The
> issues are to be closed by the phase PR: #345 and #8.

**What shipped:**
- **The dispatcher.** `InlineDispatcher` is gone. Each `NativeRenderer` now owns a
  `RenderThreadDispatcher`: one background thread named `BlazorNative-Render`, a single-threaded
  `SynchronizationContext` and an honest `CheckAccess()`. Every entry point that mutates the
  renderer is marshalled onto that thread and waits there. That covers mount, unmount, the root
  swap, dispose, `RunAfterDispatch` and every `host_event` arm.
- **Exports wait for the synchronous part only.** A handler that awaits frees the shell's lane at
  its first await. The capture window belongs to one dispatch, not to the renderer. A late fault
  is attributed to its own handler through an `AsyncLocal` scope, in production mode as well as
  strict.
- **Fault delivery.** A fault after the first await is sent to the shell as a `FaultNotice` host
  call, op 5, over the existing `hostCallBegin` slot. Its args are exactly `handlerId`, `event`,
  `type` and `message`, never the stack or the payload. Both shells route it to `onError`.
  `HostCallOp` is now generated from `src/wire-vocabulary.json` in C#, Kotlin and Swift, with the
  ids 0–4 frozen.
- **Shutdown quiesces.** A counted, two-epoch frame gate closes, and shutdown drains the
  callbacks already in flight. It then clears the pointer and joins the render thread, bounded at
  5 s. Re-registering a callback waits out any callback still holding the old pointer. Work that is
  pending at shutdown ends `Canceled`. `ResetForTests` joins every session thread, and it never
  waits under `s_lock`.
- **The shells.** Kotlin checks that frames have a single producer. The Kotlin and Swift comments
  that claimed "frames only inside host calls" and "a retired runtime is fully quiescent" are
  rewritten. There is a new XCTest twin of the lane pin.
- **No ABI change.** `BlazorNativeRuntimeC.h` differs from `main` in comment lines only, and the rc
  contract is written there and in `Exports.cs`.

**Requirement by requirement.** The requirements are the 16.0 conclusion's §5. Each row is checked
against the tree at `a2c6a9d`.

| # | Requirement | Commits | Pins | Status |
|---|---|---|---|---|
| — | The false `Exports.cs` "non-blocking" comment, truth first | `f13bcd8` | none; it is a comment | Met |
| 1 | A capture window per dispatch | `fdde723` `96b41d1` `5f942cd` `785e998` | `DispatchWindowScopeTests`: `ANavigationDuringAnotherHandlersSuspension_SwapsBeforeItsOwnExportReturns` and its control, `AFaultInASecondDispatch_IsAttributedToIt_NotToTheSuspendedFirst`, `ANavigationQueuedInsideANestedDispatch_…` | Met |
| 2 | The shells' frame paths | `fdde723` for the `Exports.cs` comment, `521d4c3` for Kotlin and Swift | JVM `FrameProducerTest` ×3, and the flipped `DispatchEventTest.async_dispatchEvent_rerenders_serially_on_one_non_lane_thread` | **Met on Android, partial on iOS.** Kotlin's single-producer check reports to `onError` and still delivers the frame. On iOS the trampoline was audited, and the mapper already hops to `DispatchQueue.main`, but no iOS pin asserts a single producer |
| 3 | No callback in flight when the pointer is cleared | `094f8f9` `2555dc3` `8a978ad` | `Shutdown_WaitsForACallbackAlreadyInFlight`, `SetFrameCallback_DoesNotReturn_WhileAnOldCallbackIsInFlight`, `…TwoSequentialRegistrations_WaitForAnEntryThatStraddledTheFirstFlip` | Met |
| 4 | Teardown: no wait under a lock, a deliberate post-shutdown policy, no thread leak | `55290d2` `64ced82` `094f8f9` `2555dc3` `bb45ee7` | `ResetForTests_DoesNotWaitWhileHoldingTheSessionLock`, `ResetForTests_JoinsTheRenderThread_AndLeaksNone`, `WorkPostedAfterShutdown_CompletesCancelled_NeverHangs`, `AnAwaitInFlightAtShutdown_…`, `APendingHandler_EndsCancelled_…`, `APendingHostEvent_EndsCancelled_AtShutdown` | **Met for session threads, partial for others.** A renderer that is built directly and never disposed still leaks one blocked background thread. This is disclosed in `ShutdownQuiescenceTests`' header. Production shutdown joins the thread but does not dispose the old session's components |
| 5 | Marshal every `host_event` arm deliberately, and pin each one | `fdde723` `96b41d1` `5f942cd` | `HostEventArmThreadTests.EveryHostEventArm_RunsItsComponentCode_OnTheRenderThread` and its control | Met. The arms wait for the synchronous part. Taking back off Android's main thread is 16.2's job |
| 6 | `ConfigureAwait(false)` followed by a re-render | none needed; see the audit below | none | **Audit met. The rest is carried.** The rule goes on 16.3's app-author page, per owner decision 4. The analyzer is #427 |
| 7 | Flip the tests that M16's DoD names, and delete none | `55290d2` `fdde723` `521d4c3` | `RenderThreadWarningTests` ×2, `MountSyncTests.Renderer_mounts_synchronously_on_its_render_thread`, `DispatchLaneBlockingTests.…_ReturnsWhileTheCallIsOpen`, JVM `HostEventTest.dispatchHostEventAndWait_returns_while_a_handler_holds_a_host_call`, JVM `DispatchEventTest` frame thread | Met. All six were flipped and none was deleted |
| 8 | JVM tests that suit a shared session which is never reset | `521d4c3` | `HeldCameraCall.kt`; every held call completes in a `finally`; the #346 flip asserts no rc | Met |
| 9 | Thread-identity pins use the renderer under test | `55290d2` onward | Every thread assertion compares with `renderer.RenderThreadId` | Met |
| 10 | A deliberate policy for render-thread exceptions | `55290d2` `64ced82` | `AThrowFromPostedWork_ReachesTheUnhandledExceptionSink`, `SendPropagatesTheException_ToItsCaller` | Met. The process crashes as on `main`, by owner decision 2 |
| 11 | The Kotlin quiescence claim | `094f8f9` `521d4c3` `a2c6a9d` | .NET `ShutdownQuiescenceTests`; JVM `ShutdownQuiescenceTest` and its control; JVM `RetireLateContinuationTest`, a hazard pin | **Met, by correcting the claim.** `shutdown()` is quiescent and pinned. `retire()` is not, and the comments now say so. Whether `retire()` should quiesce is #425 |
| #8 | Fault delivery, folded in from the former 16.2 | `a72dd2b` `54bc744`, on top of requirement 1's attribution | `FaultNoticeTests` (10 cases, all in production mode), JVM `FaultNoticeTest` ×2, XCTest `BnFaultNoticeTests` ×4, `WireVocabularyCodegenTests.TheHostCallOps_KeepTheirFrozenIds` | Met. An older iOS shell only logs the notice, as described below |

**The `ConfigureAwait(false)` audit, re-measured at `a2c6a9d`.** The command was
`grep -rn "ConfigureAwait(false)" samples templates src --include=*.cs --include=*.razor`, excluding
`bin`, `obj` and generated files. **It found 20 hits, all in library code and none in a component
or in `samples/` or `templates/`, and no render follows any of them on the same path.** The pre-plan
count was 18. The two new hits are 16.1's own:
- `NativeShellBridge.cs`, 18 hits, at lines 345, 436, 443, 487, 591, 662, 669, 676, 683, 690, 754, 763,
  776, 783, 794, 801, 906 and 916. Seventeen are the host-call plumbing and the capability facades
  over it. They return a value to their caller, and they never render. The new one, at `:591`, is in
  `AwaitFaultNotice`, which logs and disposes a timeout.
- `Biometrics.cs:20` maps a status to a `bool`, and it does not render.
- `NativeRenderer.cs:1656` is new. It is in `AwaitWholeHandler`, which marks the scope `Done` and
  rethrows a late fault. It does not render. Its only in-process awaiter is `DispatchUiEventAsync`,
  which awaits it inside `Dispatcher.InvokeAsync` without `ConfigureAwait`, so it resumes on the
  render thread.

No hit needed a fix. #427 is the analyzer that would catch a component doing this.

**Counts, measured on `a2c6a9d`.** The .NET build was a clean
`dotnet build BlazorNative.sln --no-incremental -v q`: 0 errors, and 24 warnings that already
existed, BL0006 and CS8669 in the test project. The JVM run followed a fresh
`dotnet publish samples/BlazorNative.SampleApp -c Release -r win-x64`, which exited 0 with 4 IL2072
and wrote a dll newer than the stamp. Gradle then ran with `--rerun`. A local JVM run on a machine
where no bionic `.so` has been built also needs `-PciSoDir=<bionic publish dir>`; without it
`verifyNativeAssets` fails before any test runs. #424 covers the related UP-TO-DATE trap.

| Surface | Before (`main`) | After | Change |
|---|---|---|---|
| .NET total | 1201 | **1255** | +54 |
| · Renderer | 139 | 147 | +8: `RenderThreadDispatcherTests` |
| · Analyzers | 27 | 27 | 0 |
| · Runtime | 1035 | 1081 | +46: `DispatchWindowScopeTests` 10, `ShutdownQuiescenceTests` 20, `FaultNoticeTests` 10, `HostEventArmThreadTests` 2, `WireVocabularyCodegenTests` +3, `GeneratedSymbolShadowTests` +1 |
| JVM | 162 | **170**, 0 failed | +8: `FaultNoticeTest` 2, `FrameProducerTest` 3, `ShutdownQuiescenceTest` 2, `RetireLateContinuationTest` 1 |
| iOS | 271 | **276** | +5: `BnFaultNoticeTests` 4, `BnDispatchLaneTests` 1. Measured on the ios lane, run 36283515416 at `521d4c3`, with 276 passed and 0 failed. No Swift changed after `521d4c3` |
| Android | 228 | 228 | No instrumented test was added. The android-instrumented lane, run 36283514207 at `521d4c3`, was green at 228 |

**Notable mutations.** Every mutation below went red unless it is marked otherwise. The per-pin
tables are in the register in `docs/pin-standard.md`.
- **The #345 flip:** putting back `GetResult` in `DispatchEventCore` reds the flipped lane pin with
  "did NOT return within 1s".
- **The cascade:** keeping the capture window open across the await, which is the old depth-counter
  shape, reds only the cascade pin. Every `DispatchEventTests` fact stayed green.
- **Production attribution:** removing the `AsyncLocal` branch in `HandleException` reds the
  production-mode pin, which reports "pending Task ended RanToCompletion". The strict control stays
  green, and that contrast is the whole of the lesson below.
- **Fault delivery:** removing `DeliverLateFault` from `ObservePendingDispatch` reds 5 of the 10
  `FaultNoticeTests` cases.
- **The gate:**
  - removing the epoch re-check in `TryEnter` reds the straddle pin;
  - a `TryEnter` that ignores `closed` reds `Shutdown_ReturnsWithinBudget_…`;
  - a drain that does not wait reds `Shutdown_WaitsForACallbackAlreadyInFlight`.
- **JNA:** without `CallbackThreadInitializer`, the JVM frame flip reads `got [Thread-6, Thread-7]`.
  JNA attaches a native thread for one callback and detaches it on return, so every frame arrived
  on a new Java thread.
- **Equivalent mutants, which stayed green:**
  - Clearing the pointer before the drain. The sink reads the pointer inside the gate.
  - Losing only the gate close, or only the join, against the JVM shutdown pin. Either mechanism
    alone still quiesces that scenario. The .NET `ShutdownQuiescenceTests` pin each one separately.
- **Pins with no recorded red:**
  - The XCTest twin `BnDispatchLaneTests` has never been run red. Its red on the old runtime is
    argued by reading.
  - `BnFaultNoticeTests` has no mutation.

**Behaviour changes, for the changelog and for shell authors:**
- **rc now reports the synchronous part only.** `dispatch_event` returns 0 once a handler has
  yielded, and that says nothing about the continuation. A later fault reaches the shell as a
  `FaultNotice`, not as rc 2.
- **`Shutdown` detaches the session.** A mount after shutdown builds a fresh session, with a new
  renderer and a new render thread, and `TryMount_AfterShutdown_BuildsAFreshSession` pins this.
  Before the detach, the dead session answered rc 2 to everything for the life of the process.
  Until something mounts again, these calls return rc 1, which was read from `Exports.cs` and is not
  pinned:
  - `dispatch_event`;
  - the reserved `host_event` arms: `back`, `navigate` and `safeAreaChanged`.

  A passthrough host event, such as a lifecycle event, still runs the app multicast on the caller's
  thread and returns 0 or 2.
- **Frames arrive from the .NET render thread.** That covers continuations, which come with no
  export in progress. JNA keeps that thread attached as one daemon named `BlazorNative-Render`,
  where before it attached and detached for each frame. Only the JVM lane and the green
  android-instrumented run at `521d4c3` have seen this; no hardware has run it yet.
- **An older iOS shell only logs a FaultNotice.** Its unknown-op branch completes the call with
  Error through `BnLog.warn`, and the fault never reaches `onError`. An older Android shell's
  unknown-op branch does call `onError`.
- **`onError` can run on any thread,** including a .NET thread-pool thread for a FaultNotice.
- **An off-thread render now throws under `StrictErrors`.** Without `StrictErrors` it warns. A
  component that calls `StateHasChanged` after `ConfigureAwait(false)` gets Blazor's own
  "not associated with the Dispatcher" exception.

**Issues filed:**
- **#424:** Gradle's `testDebugUnitTest` does not declare the native dll as an input, so a run can
  be a stale `UP-TO-DATE`. Use `--rerun`.
- **#425:** `retire()` does not quiesce .NET, which is a late-continuation hazard on Activity
  recreation. It is pinned by `RetireLateContinuationTest`, and it needs a decision.
- **#426:** a FaultNotice's `message` is logged unredacted by Android's `Log.e` in Release builds.
  iOS redacts it.
- **#427:** an analyzer for `ConfigureAwait(false)` followed by a render.

**Open questions for the owner:**
- **#426, privacy:** should the notice's exception message be redacted, dropped, or kept on
  Android? The behaviour was deliberately left unchanged overnight.
- **#425:** should `retire()` quiesce .NET, or should the shell be designed for late frames?
- **Uncommitted edits were reverted on disk during Task 4, three times, and the cause is unknown.**
  Twice it hit `src/` files and once `Exports.cs`. No agent was live at the third revert, and no IDE
  or watcher process was found. Only the files the implementer had open were affected, never the
  test file. The mitigation was to commit before every test run, and to run reviewers' probes in a
  separate worktree. Task 5 reported no recurrence, and none was seen while this record was written.
- **One register partial found while writing this record, and not fixed here.** Three absence
  assertions in `DispatchWindowScopeTests` match the literal log text "after the handler's first
  await". If that text is reworded, they pass while checking nothing. The Rule 4 cell of that row
  names it.

**Lesson:** strict-mode tests hid a production-only fault path. Every test harness sets
`StrictErrors = true`, and there Blazor's rethrow faults the handler's Task. In production,
`HandleException` only logged the fault, so the Task completed successfully and the planned
FaultNotice could never have fired on a device. The first design passed every test. **Every fault
pin in 16.1 now runs in production mode, and strict mode appears only as a control.**

#### Phase 16.2: Back and navigation off the main thread [status: complete]
**Goal:** Push `canGoBack` from .NET and toggle Android's `OnBackInvokedCallback` to match; make back
and deep-link navigation fire-and-forget on both shells; write and test the stale-window rule;
update `src/dispatch-surface.json`, add the iOS twin pin, and update the template mirrors. Closes
#346.
**Surface:** Mixed
**HelpWanted:** no
**Design:** [`docs/superpowers/specs/2026-09-27-phase-16.2-design.md`](../superpowers/specs/2026-09-27-phase-16.2-design.md)
**Plan:** [`docs/superpowers/plans/2026-09-27-phase-16.2-back-off-main.md`](../superpowers/plans/2026-09-27-phase-16.2-back-off-main.md)
**Completed:** 2026-09-27 · [PR #431](https://github.com/MarcelRoozekrans/BlazorNative/pull/431) · #346 closed with evidence

> **16.2 outcome: no main-thread entry point waits on .NET any more, on either shell.** Android's
> back is driven by a back state that .NET pushes, and deep-link and notification navigation are
> fire-and-forget on both shells. #346 is to be closed after the phase PR merges.

**What shipped:**
- **Two notice ops.** `src/wire-vocabulary.json` gains `BackState` = 6, with args exactly
  `{"canGoBack":"true"|"false"}`, and `BackUnhandled` = 7, with args `{}`. Both are generated into
  C#, Kotlin and Swift, and both ride FaultNotice's fire-and-forget delivery over the existing
  `hostCallBegin` slot. **No ABI change:** no header differs from `main`.
- **The order.** `NativeNavigationManager` sends `BackState` from the swap unit's new `beforeSwap`
  step. It carries the value the navigation is about to produce, because a swap's frames are
  emitted before `afterSwap` records the route. A failed swap resends the held value. Every mount
  resends the back state, even unchanged. Every rc-1 back sends `BackUnhandled` first: at the root,
  with no session, and a back that yields and later resolves false.
- **Android.** One AndroidX `OnBackPressedCallback`, enabled only while .NET can go back or a modal
  is open. `BackStateBuffer` holds each value until the first frame batch that is NOT removal-only,
  and `WidgetMapper` applies it at the end of that batch's own main-thread runnable. So back changes
  with the page, never with the blank removal frame before it. Disabled, back takes the platform
  default. Enabled, the press goes to .NET fire-and-forget. `BackUnhandled` hands the press back to
  the platform default through `handBackToPlatform`, which restores the callback afterwards.
  `registerPredictiveBack`, the `OnBackInvokedCallback` and the `onBackPressed` override are gone.
- **`androidx.activity` 1.9.3,** pinned explicitly in the shell's and the template's Gradle files.
  The transitive 1.1.0, through biometric and fragment, predates the dispatcher's predictive-back
  integration, which arrived in 1.6.0. 1.10.x fails `checkDebugAarMetadata` because it needs
  compileSdk 35; that was measured with 1.10.1.
- **Fire-and-forget navigators.** Android's `onNewIntent` and both iOS navigators, the deep link's
  and the notification tap's, call `dispatchHostEvent`. The iOS closures are now
  `(String) -> Void`, since a fire-and-forget call has no rc.
- **iOS arms.** `AppleShellBridge` has `backState` and `backUnhandled` arms that complete OK with no
  payload. iOS has no system back, so they do nothing else. `completeFaultNotice` is renamed
  `completeNotice`.
- **`dispatchHostEventAndWait` is internal and test-only, held by three mechanisms, not two.**
  Kotlin was already `internal` since 14.0, and Swift already defaulted to `internal`; the Swift
  keyword is now explicit — but `internal` alone stops nothing a same-module or same-target caller
  could not already do, and the final review proved it by reverting a fire-and-forget call back to
  the blocking one and watching every existing gate stay green. So three mechanisms hold it: the
  keyword itself; `src/dispatch-surface.json`'s `"visibility": "internal"`, held by a .NET
  differential pin and a JVM `KVisibility` pin; and a new source scan,
  `GeneratedSymbolShadowTests.NoShippedShellSource_CallsTheBlockingHostEventDispatch`, that reds if
  any shipped Kotlin (`src/main`, `src/androidMain`, both template mirrors) or Swift (`BnHost/`)
  source calls it outside its own declaration.

**What the reviews found, fixed in the loop:**
- **The back state landed on a blank screen.** A swap is two frames, the removal and then the page.
  "Apply with the next batch" applied the value with the removal, one runnable before the page. It
  now rides the first batch that is not removal-only.
- **The empty-first-render gap.** The round-1 rule, "a batch that creates a parentless node", never
  applied the value to a page whose first render is empty, because its mount frame is a lone
  CommitFrame. Back stayed disabled on that sub-page, so a press exited the app, which is #346's
  symptom. The removal-only rule closes it, pinned against the dll's real frames.
- **Callback and mapper drift.** The pre-boot branch and `BackUnhandled` both disabled the callback
  to re-dispatch, and nothing re-enabled it, because the mapper publishes only on a change.
  `handBackToPlatform` restores it in a `finally`, reading the state after the dispatch.
- **A #346 device pin that could not tell old code from new.** Since 16.1 frees the lane at a
  handler's first await, the old blocking back also returned quickly behind a held camera call.
  The pin now holds the RENDER THREAD with `BackHoldProbe`, whose synchronous handler blocks on a
  camera call. A JVM control proves the old blocking dispatch waits for the release there.
- **A consumption pin fooled twice.** Deleting a Swift op arm stayed green, because the scan read
  test trees and a test named the op. Deleting a Kotlin arm stayed green even with tests excluded,
  because the arm's own completion call named the constant. `GeneratedSymbolShadowTests` now scans
  shipped sources only, and an op counts as consumed only through a routing arm.
- **A vacuous visibility pin.** `MethodsWithADeclaredVisibility_MatchBothShells` passed with the
  manifest's visibility line deleted and both shells public. It is now floored on a named entry.
- **`internal` enforced nothing a caller could not already do.** MainActivity shares
  `BlazorNativeRuntime`'s Kotlin module, and `BnHost` is an app target where a modifier-less class
  is already `internal`, so the keyword changed nothing a same-target caller could not already
  reach. The final review measured it: reverting `onNewIntent`'s call and a Swift navigator's call
  back to the blocking one, one at a time, left every existing gate green. The new source scan is
  what actually enforces it now.
- **Smaller fixes:** the pending-then-unhandled back that swallowed a press; a re-back trail when a
  click handler calls back twice; the stale "the shell finishes" doc for `BackUnhandled` in about
  fifteen places; and a stale DOES NOT COVER bullet in `BackStateNoticeTests`, corrected in this
  record.

**Behaviour changes, for the changelog and for shell authors:**
- **Back never blocks the main thread** on Android. Deep-link and notification navigation never
  block it on either shell.
- **An unhandled back goes to the platform's default.** On Android 12 and later, API 31+, that
  moves a launcher task root to the background rather than finishing it. Owner decision 2 said
  "finish"; the Task 3 ruling made it match the platform's own root back.
- **A faulted back, rc 2, keeps the app.** This is a policy decision: a fault means history
  existed, the failed swap has already resent the held back state, and the fault reaches the shell
  through `onError` or FaultNotice. The next press retries.
- **Every mount re-sends the back state,** so a recreated Activity starts with the right callback
  state.
- **A refused warm deep link now logs at `Log.e` through `onError`,** where it used to log at
  `Log.w`. `onNewIntent` uses the fire-and-forget dispatch, whose rc-1 path reports to `onError`.
- **Test seams retired:** iOS `lastHostEventRcForTest` and Android `lastNavigateHostEventRcForTest`
  with `resetNavigateRcForTest`.
- **`dispatchHostEventAndWait` has no production caller left** on either shell. Its effective
  access did not change: Kotlin was already `internal`, and Swift's method, in a class with no
  modifier, already defaulted to `internal` too — a keyword that stops nothing a same-module or
  same-target caller could not already do, as the final review proved by reverting a call and
  watching every gate stay green. What actually holds "no caller" is three mechanisms: the
  explicit Swift keyword; `src/dispatch-surface.json`'s `"visibility": "internal"`, held by a .NET
  differential pin and a JVM `KVisibility` pin; and a new source scan across every shipped Kotlin
  and Swift file that reds on a call anywhere outside the method's own declaration.

**Counts, measured on `602a5e6`, with the .NET total and Runtime row re-measured after the final
review round added its two new facts.** The .NET build was a clean
`dotnet build BlazorNative.sln -c Release --no-incremental -v q`: 0 errors and the 24 warnings that
already existed. Each project was then tested with `-c Release --no-build`. The JVM run followed a
fresh `dotnet publish samples/BlazorNative.SampleApp -c Release -r win-x64`, which exited 0 with 4
IL2072 and wrote a dll newer than the run. Gradle ran with `--rerun`, and `verifyNativeAssets`
passed without `-PciSoDir`.

| Surface | Before (16.1) | After | Change |
|---|---|---|---|
| .NET total | 1255 | **1278** | +23 |
| · Renderer | 147 | 147 | 0 |
| · Analyzers | 27 | 27 | 0 |
| · Runtime | 1081 | 1104 | +23: `BackStateNoticeTests` 18, `GeneratedSymbolShadowTests` +4, `DispatchSurfaceDriftTests` +1 |
| JVM | 170 | **190**, 0 failed | +20: `BackNoticeTest` 7, `BackStateBufferTest` 11, `DispatchHostEventAndWaitVisibilityTest` 2 |
| Android | 228 | **233** | +5: `BackAndroidTest`. The android-instrumented lane, run 36316252930 at `d32f97f`, was green at 233. No instrumented test changed after `d32f97f` |
| iOS | 276 | **282** | +6: `BnBackOffMainTests`. The ios lane, run 36321225204 at `ba27ec5`, passed 282 and failed 0. After it, `BnRuntime.swift` changed in Task 5 and `BnSafeAreaTests.swift` changed in a comment only, so the final lane must cover both |

**Notable mutations.** Each went red unless marked otherwise. The per-pin cells are in the
register in `docs/pin-standard.md` and in census rows 13a and 14a.
- **The order:** sending `BackState` in `afterSwap` reds the three ordering pins and the failed-swap
  pin. A log whose frames stop draining host calls reds 5.
- **Never swallowed:** skipping `SendBackUnhandled` reds the at-root and no-session pins. Removing
  the continuation's send reds the yielding-back pin alone.
- **The slot clear:** moving it back after the swap reds only
  `TwoBacksFromOneClickHandler_DoNotLeaveAReBackTrail`; 35 other facts stay green.
- **The buffer:** the round-1 parentless rule reds the empty-render pins; dropping the removal-only
  skip reds the removal pins; a `handBackToPlatform` that stops restoring reds all three restore
  tests.
- **The probe:** making `BackHoldProbe`'s handler `async` reds the JVM control, because the blocking
  back then returns before the release.
- **The consumption pin:** deleting the Swift `backState` arm or the Kotlin `BACK_STATE` arm reds it.
  **Green, recorded:** the Kotlin arm deletion before the arm rule, and a name-only reference with an
  arm also deleted.
- **The visibility pin:** `internal` removed from either shell reds it, and deleting the manifest's
  `visibility` line reds the floor. **Never seen red:** the JVM `KVisibility` pin, because removing
  `internal` in Kotlin fails `compileDebugKotlin` first.
- **Device, not run locally, for the final review.** Android: apply the back state in a separate
  runnable, or on arrival; drop the `hasOpenModal` term; drop `publishBackEnabled()`; remove the
  modal consult in `handleBack`; revert `handleBack` to `dispatchHostEventAndWait`, expected to red
  the #346 pin at about 3 s. iOS: restore the blocking deep-link navigator; make it a no-op; delete
  either back arm; make an arm call `completeUnknownOp`; make Hold `async`; remove the Hold tap.
  Inspection only: the restore in the pre-boot and `BackUnhandled` paths, and the
  `if (!backCallback.isEnabled) return` guard.

**Coverage limits:**
- **Below API 33** AndroidX dispatches the classic back. Only AndroidX's own contract covers that
  path; the instrumented lane runs API 34.
- **The `BackUnhandled` hand-off to the platform is pinned on the JVM only.** On the device, back at
  the root goes through the disabled callback and the platform default, and no deterministic trigger
  gives a stale ENABLED state at the root. An `onBackUnhandled` that did nothing would stay green on
  the device.
- **The iOS notification navigator** under a held lane is pinned only by reading. It shares the
  deep link's one-line dispatch.
- **Unpinned:** an unmount that emits a frame which is not removal-only, followed by a mount that
  throws. The value applied with that frame stays until the next batch, as the `BackStateBuffer`
  KDoc says.

**Open items:**
- **#425** now also carries the history-reset question. A recreated Activity mounts the default page
  while .NET's history still points at the old sub-page, so back on that visible root navigates
  rather than exiting. Should a mount reset history?
- **#426**, the unredacted FaultNotice message in Android's Release logcat, is unchanged by this
  phase.
- **A process slip, reported to the owner.** During Task 4's fix round an implementer made a local
  commit with `--no-verify`, `2df5c94` in the reflog. It was reset at once with `--soft`, and it was
  never pushed.

#### Phase 16.3: Starvation, measured [status: complete]
**Goal:** With async offload in place, measure what a slow *synchronous* handler still costs, then
fix #9 or re-ledger it with a new trigger; publish an app-author page on what runs where and what
rc and async faults mean.
**Surface:** Mixed
**HelpWanted:** no
**Design:** [`docs/superpowers/specs/2026-09-27-phase-16.3-design.md`](../superpowers/specs/2026-09-27-phase-16.3-design.md)
**Plan:** [`docs/superpowers/plans/2026-09-27-phase-16.3-starvation.md`](../superpowers/plans/2026-09-27-phase-16.3-starvation.md)
**Completed:** 2026-09-27 · [PR #437](https://github.com/MarcelRoozekrans/BlazorNative/pull/437) · #9 closed with evidence

> **16.3 outcome: a slow synchronous handler now warns once, naming its own owner, instead of
> silently starving the lane.** The measured cost is one-for-one with no fixed overhead, so the
> fix is a warning at a budget rather than a mechanism change. #9 to be closed after the phase PR
> merges.

**What shipped:**
- **The measurement.** `docs/plans/2026-09-27-phase-16.3-record.md`: a slow handler's synchronous
  part costs the dispatch lane exactly what it takes, and a second event queued behind it waits
  the same amount, one for one, with no amplification and no fixed overhead:

  | Sync part (ms) | Dispatch sync time, median (ms) | Second event behind it, median (ms) | `back` behind it, median (ms) |
  |---:|---:|---:|---:|
  | 0 | 0.1 | 0.1 | 0.0 |
  | 200 | 205.8 | 204.5 | 206.3 |
  | 1,000 | 1,004.8 | 1,004.7 | 1,005.0 |

  Small rows are inflated by the 15.6 ms Windows scheduler quantum, not by BlazorNative. **The
  budget stays at `NativeRenderer.SlowHandlerBudget`, 100 ms, unchanged.** The cost is linear and
  one-for-one, so the budget is simply the delay the next event may suffer before the app author
  is told; 100 ms is the conventional limit for a response that still feels immediate, and a lower
  budget would sit inside the timer's own noise, since a requested 50 ms measured 63 ms on this
  host.
- **The warning fires once per call site per session.** Its key is the handler's owner: the
  declaring type and method of the delegate the handler runs, read where the renderer emits the
  AttachEvent patch, resolved only once a dispatch is over budget. For a framework-declared
  method, meaning Blazor's own binder such as `@bind`, the BCL, or a `BlazorNative.Components`
  wrapper, the owner key is combined with the call site: component type, frame sequence and event
  name. It is capped at `NativeRenderer.SlowHandlerWarningCap`, 32, per session; the next distinct
  slow key past the cap logs one `further slow-handler warnings suppressed` line, then stays
  silent until the session resets. It never includes the payload. Timing covers the synchronous
  part only: for a UI dispatch the clock runs from `DispatchScope` open to close, and for a host-
  event arm it runs inside the render-thread work item, so queue wait is excluded in both cases.
  `ASlowBackArm_IsWarned_KeyedByEventName_Once` pins this by recording the thread of every clock
  read and asserting it is always the render thread. The NativeAOT evidence is
  `SlowHandlerProbeTest`, which drives the published win-x64 dll's sample page
  `SlowHandlerProbe`, two `BnButton`s with different 500 ms handlers, and reads two warnings
  naming `SlowHandlerProbe.SlowOne` and `.SlowTwo`, never `BnButton`.
- **The page.** `website/docs/guides/threading.md`, new: the render thread and its honest
  `CheckAccess`, the rc contract, late-fault delivery through `FaultNotice`, off-thread
  `StateHasChanged` throwing, the blocking-handler anti-pattern with the measured one-for-one
  cost, the slow-handler warning's budget and keying and cap, the `BnInput` known limit, Android
  back, and shutdown. `website/docs/guides/state.md`'s stale "Threading" section, still describing
  the pre-16.1 inline dispatcher, is fixed to point at the new page as the canonical contract.

**What the reviews found, fixed in the loop:**
- A capturing lambda, such as `() => Select(item)`, gets a new handler id on every render, so
  keying the warning by handler id alone warned on every click of the same button.
- Keying by the tree that holds the AttachEvent attribute merged every `BnButton` click in an app
  into one warning, because `BnButton` forwards every app's `OnClick` from its own render-tree
  sequence.
- Keying by the handler's owner method alone then merged every `@bind` of one value type onto a
  single Blazor-internal key, because each runs Blazor's own binder lambda; the fix combines a
  framework-declared owner with the tree-owner key.
- "Queue wait is excluded from the timing" had no pin; `ASlowBackArm_IsWarned_KeyedByEventName_Once`
  now asserts every clock read happens on the render thread.

**Known limit.** A `BlazorNative.Components` wrapper that runs its own handler for every instance
still shares one warning across instances, naming the wrapper rather than the app's method:
`BnInput`'s change handler, `BnCheckbox`, `BnPicker`, `BnSlider` and `BnSwitch`'s change handlers,
and `BnModal`'s dismiss click. `BnButton`, `BnImage`'s `onerror` and `BnScroll`'s `onscroll`
forward the app's own delegate and are unaffected. Filed as **#435**; pinned as a known limit by
`TwoBnInputs_WithDifferentSlowHandlers_StillShareOneWarning_NamingBnInput_KnownLimit`.

**The accepted suppression.** `SlowHandlerProbe`'s two deliberately blocking handlers,
`SlowOne` and `SlowTwo`, carry a site-scoped `#pragma warning disable BN0004` with the
justification "a deliberate slow handler, the warning's subject". This is the analyzers doc's own
documented escape hatch for a justified, scoped suppression, not a workaround: BN0004 is right
that `Thread.Sleep` blocks a runtime thread, and blocking is the whole point of this probe page,
which exists only to be clicked in a test.

**Counts, re-measured on `4e3edb1`.** The .NET build was a clean
`dotnet build BlazorNative.sln -c Release --no-incremental -v q`: 0 errors, the 24 warnings that
already existed. Each project was then tested with `-c Release --no-build`. The JVM run followed
a fresh `dotnet publish samples/BlazorNative.SampleApp -c Release -r win-x64`, exit 0 with 4
IL2072, dll newer than the run; Gradle ran with `--rerun`. No instrumented or XCTest file changed
on this branch, so Android and iOS are carried forward unchanged.

| Surface | Before (16.2) | After | Change |
|---|---|---|---|
| .NET total | 1278 | **1295** | +17 |
| · Renderer | 147 | 147 | 0 |
| · Analyzers | 27 | 27 | 0 |
| · Runtime | 1104 | 1121 | +17: `SlowHandlerWarningTests`, the last from the final review |
| JVM | 190 | **191**, 0 failed | +1: `SlowHandlerProbeTest` |
| Android | 233 | **233**, unchanged | no instrumented test changed on this branch |
| iOS | 282 | **282**, unchanged | no XCTest file changed on this branch |

**Open items:**
- **#9**, the phase's own tracking issue, to be closed after the phase PR merges, with an evidence
  comment pointing at the record and the counts above.

#### Phase 16.4: The lost first tap (#438) [status: complete]
**Goal:** Find and fix why the first tap after a cold boot sometimes never reaches its host call on
iOS — measured at 2 failures in 12 runs of `BnBiometricsTests.testAuthenticateBootDeniedIsDataWithinABoundedAwaitNoHang`,
where 16.3's own slow-handler warning showed `BnSecureDemo.AuthenticateAsync`'s synchronous part
holding the render thread for 2.5 s before the evaluation never started. Reproduce it
deterministically, establish whether M16 introduced it (the lane on a pre-M16 commit), fix the root
cause, and pin it. Inserted 2026-09-28 by owner decision, before the audit, because the audit's
FAIL on the tests item was already known.
**Surface:** Mixed
**HelpWanted:** no
**Design:** [`docs/superpowers/specs/2026-09-28-phase-16.4-design.md`](../superpowers/specs/2026-09-28-phase-16.4-design.md)
**Plan:** [`docs/superpowers/plans/2026-09-28-phase-16.4-lost-first-tap.md`](../superpowers/plans/2026-09-28-phase-16.4-lost-first-tap.md)
**Completed:** 2026-10-01 · [PR #449](https://github.com/MarcelRoozekrans/BlazorNative/pull/449) · #438 closed with evidence

> **16.4 outcome: the lost first tap had two causes, neither an M16 regression, and both are
> fixed and pinned.** Evidence, mutations and verification are in
> [the 16.4 record](../plans/2026-09-28-phase-16.4-record.md). #438 to be closed after the phase PR
> merges.

**Root cause.** The failure has two signatures.
- **S2, the echo never arrived: a race in the test harness.** `BnBiometrics` publishes its in-flight
  flag before it arms the evaluation, and it must, because a reply may arrive synchronously. The
  boot tests read that flag as "the reply is armed". A poll landing in between called a nil reply,
  and the host call hung. The diagnostic logs confirm it.
- **S1, the request never arrived: a cold `LAContext()` inside `hostCallBegin`.** The first
  context in a process costs 0.5 to 1.7 s on the simulator lane, once 33 s. That cost was 95 to 99%
  of every cold synchronous part logged. Since 16.1 `hostCallBegin` runs on the .NET render thread,
  so that wait froze rendering.

**Baseline verdict: older than M16.** On `8fadff1`, before #428, ten runs gave one S1 failure, and
the history scan has a second pre-#428 S1. M16 made the cost visible by moving it onto the render
thread, where 16.3's slow-handler warning reported it.

**The fix.**
- **The harness:** the boot tests wait for the armed reply itself, through a lock-guarded holder.
- **The begin contract:** `BnBiometrics` and `BnSecureStorage` each own a serial work queue. `begin`
  parses, records and enqueues. Every LocalAuthentication and Keychain call runs on the queue.
  Secure storage had the same violation on an auth-bound set and on a gated read.
- **Observability:** `BnLAContextTiming` warns once per process when creating a context takes more
  than 5000 ms. That warning replaces the slow-handler line the move blinded.

**Pins: six XCTests, each forced through a seam, none through a sleep.**
- **The harness:** the window between the record and the arming is held open.
- **The begin contract, four tests:** authenticate, check, an auth-bound set and a gated read.
- **The retention rule:** added by the final review.

Each mutation was run alone, one lane run per mutation, and each reds exactly its own pin. The
vacuity contrast was observed: with the seam bypassed and the contract broken, the contract pins
go green only when both of their anchors are deleted.

**What the final review found, fixed in the loop.**
- `BnSecureStorage` held one retained-context slot that every completion cleared, while its comment
  claimed "iff the id matches". Contexts are now kept per request, with a pin.
- The rc static was raced by the move onto the queue. It is now lock-guarded, and the tests poll it.
- Three comments and the record's base-commit wording were corrected.

**Rates.** Before: about 1.6% across the history scan, 3 in 191, and 1 in 10 on the pre-M16
baseline. After: **0 in 10** sequential runs on `a65097f`, with `headSha` checked for each.
android-instrumented is green on the same head.

**The accepted residual, re-measured.** A cold LocalAuthentication start still delays the first tap
on the handler's queue, though never the render thread.
- **Measured:** 2 of the 10 runs logged it, at 6453 ms and 25681 ms.
- **What remains:** a cold start past the boot tests' 30 s wait would still fail them. It would now
  fail with a message naming the cause, with the warning beside it.
- **Status:** the owner accepted this in Task 3. It is restated with this data in the record,
  section 10.

**Filed, not fixed here.**
- **#440:** Android breaks the same begin contract. `check` and every secure-storage arm run inside
  `hostCallBegin`. It needs an executor and an instrumented pin, in `AndroidShellBridge.kt` and its
  template mirror.
- **#444:** a separate, pre-M16 iOS flake in `BnNotificationsTests`' show test, found in the
  baseline.

**Counts.** No .NET, Kotlin or instrumented file changed on this branch.

| Surface | Before (16.3) | After | Change |
|---|---|---|---|
| .NET total | 1295 | **1295**, unchanged | 0 |
| JVM | 191 | **191**, unchanged | 0 |
| Android | 233 | **233**, unchanged | 0 |
| iOS | 282 | **288**, 0 failed | +6: the six 16.4 pins |

#### Phase 16.5: Audit and close [status: complete]
**Goal:** Run `audit-milestone` against the DoD on live evidence and close M16. **No tag**, per
`CONVENTIONS.md`.
**Surface:** Docs
**HelpWanted:** no
**Design:** [`docs/superpowers/specs/2026-10-01-phase-16.5-design.md`](../superpowers/specs/2026-10-01-phase-16.5-design.md)
**Plan:** [`docs/superpowers/plans/2026-10-01-phase-16.5-audit-and-close.md`](../superpowers/plans/2026-10-01-phase-16.5-audit-and-close.md)
**Audit:** [`docs/plans/2026-10-01-milestone-16-audit.md`](../plans/2026-10-01-milestone-16-audit.md)
**Completed:** 2026-10-01 · [PR #456](https://github.com/MarcelRoozekrans/BlazorNative/pull/456), verdict **FAIL**. The audit phase is complete; the milestone is not, and its gap phases follow.

#### Phase 16.6: Prove the unreddened pins [status: complete]
**Goal:** Close the 16.5 audit's NOT MET item, the pin standard:
- run and record a mutation that turns each of the **16 pins never seen red** red:
  - XCTest: `BnFaultNoticeTests` ×4, `BnDispatchLaneTests` ×1, `BnBackOffMainTests` ×6;
  - JVM: `DispatchHostEventAndWaitVisibilityTest` ×2;
  - `TheEmittedHostCallOps_MatchTheManifest_InAllThreeLanguages`;
  - `BackAndroidTest`: `back_at_root_finishes_the_activity` and
    `back_with_a_modal_open_dismisses_the_modal`.

  Device mutations run one at a time per ref, with each lane's `headSha` checked;
- move `BackAndroidTest`'s D8/D10 record out of PR #431's body and into the register;
- assess the **23 carried pins** on Rules 2–5 **and 7** with per-pin register cells: the 18 16.3
  pins, the three 16.1 tree-reading facts, and the 16.2 caller scan with its control. Any of them
  with no recorded red gets one (owner decision 2026-10-01: Rules 2–5 alone would fail item 10
  again).
**Design:** [`docs/superpowers/specs/2026-10-01-phase-16.6-design.md`](../superpowers/specs/2026-10-01-phase-16.6-design.md)
**Plan:** [`docs/superpowers/plans/2026-10-01-phase-16.6-prove-pins.md`](../superpowers/plans/2026-10-01-phase-16.6-prove-pins.md)
**Record:** [`docs/plans/2026-10-01-phase-16.6-record.md`](../plans/2026-10-01-phase-16.6-record.md)
**Completed:** 2026-10-02 · [PR #459](https://github.com/MarcelRoozekrans/BlazorNative/pull/459). The population is 38 distinct pins, 39 list entries. Every pin has a recorded red on current code, and each partial is named. About 25 pin defects found by mutation were fixed in test code, each green before and red after. Production changed only in `BnLog.swift`, a lock-guarded test hook. .NET 1295, JVM 191, iOS 288, Android 233. #458 filed. The status went straight from `pending` to `complete`, because it was never set `active` when work began.
**Surface:** Mixed
**HelpWanted:** no

#### Phase 16.7: Make the rc contract true (#455) [status: complete]
**Goal:** A fault after the first await reaches the shell as a FaultNotice and never as an rc,
including when the awaited host call completed inside `hostCallBegin`. The owner chose on
2026-10-01 to change the code, not the words. The rc change on that path is called out in the
changelog. Pin the inline-completion path, mutation-proven, and pin the "verbatim" claim that the
`Exports.cs` and C-header copies of the contract agree. **Revised 2026-10-02, by owner
decision:** the fault is classified, not rescheduled. A fault after the handler has begun a host
call or a fetch is a FaultNotice with rc 0. A first design that forced a yield deadlocked a
blocked render thread, raced, and broke a mount, and it was abandoned on branch
`feat/16.7-rc-contract`.
**Design:** [`docs/superpowers/specs/2026-10-02-phase-16.7-design.md`](../superpowers/specs/2026-10-02-phase-16.7-design.md)
**Plan:** [`docs/superpowers/plans/2026-10-02-phase-16.7-classify-fault.md`](../superpowers/plans/2026-10-02-phase-16.7-classify-fault.md)
**Record:** [`docs/plans/2026-10-02-phase-16.7-record.md`](../plans/2026-10-02-phase-16.7-record.md)
**Completed:** 2026-10-03 · [PR #465](https://github.com/MarcelRoozekrans/BlazorNative/pull/465), released as 0.18.0 with a BREAKING note. A fault after a handler began a host call or a fetch is a FaultNotice with rc 0, whether the shell answered inside begin or not; scheduling is unchanged. The direct path `DispatchUiEventAsync` rethrows the same fault. The record holds each new pin's red and its mutation, including the notice being sent off both the dispatching and the render thread. .NET 1313, JVM 192, iOS 288, Android 233. #455 closed; #464 filed for the 16.1 window-attribution defect the phase measured but did not pin.
**Surface:** Backend
**HelpWanted:** no

#### Phase 16.8: Re-audit and close [status: complete]
**Goal:** Re-run `audit-milestone` on live evidence after 16.6 and 16.7, and close M16 if every DoD
item is MET, or MET NARROWLY with its reason. **No tag**, per `CONVENTIONS.md`.
**Design:** [`docs/superpowers/specs/2026-10-14-phase-16.8-design.md`](../superpowers/specs/2026-10-14-phase-16.8-design.md)
**Plan:** [`docs/superpowers/plans/2026-10-14-phase-16.8-reaudit.md`](../superpowers/plans/2026-10-14-phase-16.8-reaudit.md)
**Audit:** [`docs/plans/2026-10-14-milestone-16-reaudit.md`](../plans/2026-10-14-milestone-16-reaudit.md)
**Completed:** 2026-10-14 · [PR #496](https://github.com/MarcelRoozekrans/BlazorNative/pull/496), verdict **PASS WITH FINDINGS**: 8 MET, 2 MET NARROWLY. Item 7 is narrowed by #464, and item 10 by named partials in 16.7's pins, filed as #494. Item 10's grade is the auditor's call, which the owner accepted on 2026-10-14. 17 of 16.6's recorded mutations were re-run on `5dde7d3` and every one went red. 16.7's 18 pins were assessed on Rules 2–5 by the audit. Every lane is green at attempt 1: .NET 1316, JVM 192, Android 233, iOS 288.
**Surface:** Docs
**HelpWanted:** no

> **Gap phases added 2026-10-01, by owner decision**, after the 16.5 audit's FAIL. #454, the local
> fixture hang, is fixed separately outside M16: its code predates M16, so it gets its own
> bounded-wait PR.

---

### ✅ Milestone 17 — Close the Dispatch Lane's Debt  *(complete — 2026-10-14 to 2026-10-24)* [status: complete]
**Completed:** 2026-10-24 · verdict **PASS WITH FINDINGS**, [final re-audit](../plans/2026-10-22-milestone-17-reaudit-3.md), PR #569. No tag, per `CONVENTIONS.md`.

**Goal:** Close the defects M16 carried in and around the dispatch lane, so the lane, its fault
path and its Android host calls enter 1.0 with no known defect. No new features.
**Started:** 2026-10-14
**Design:** [`docs/superpowers/specs/2026-10-14-milestone-17-design.md`](../superpowers/specs/2026-10-14-milestone-17-design.md)
· full scope, DoD and risks in [MILESTONE.md](MILESTONE.md).
**Closes:** #464, #494, #440, #425, #426, #435, #454, #424, #458.

#### Phase 17.1: Fault attribution (#464, #494) [status: complete]
**Goal:** A fault belongs to the dispatch whose continuation raised it, checked through the flowing
scope at capture and at the begun-call mark. Both outcomes are pinned, and 16.7's
`FaultNoticeTests` partials are proven.
**Surface:** Backend
**HelpWanted:** no
**Design:** [`docs/superpowers/specs/2026-10-14-phase-17.1-design.md`](../superpowers/specs/2026-10-14-phase-17.1-design.md)
**Plan:** [`docs/superpowers/plans/2026-10-14-phase-17.1-fault-attribution.md`](../superpowers/plans/2026-10-14-phase-17.1-fault-attribution.md)
**Record:** [`docs/plans/2026-10-14-phase-17.1-record.md`](../plans/2026-10-14-phase-17.1-record.md)
**Completed:** 2026-10-15 · [PR #503](https://github.com/MarcelRoozekrans/BlazorNative/pull/503), released in 0.20.0 with a BREAKING note. A fault that a dispatch's own code raises is that dispatch's, even inline inside another dispatch's window. Capture and the begun-call mark both check the flowing scope; code with no dispatch flow stays the window's; a finished dispatch's fault is logged, in strict mode too. Every .NET and JVM anchor #494 listed has a recorded red, and the child-begin claim is pinned. 23 recorded mutations. .NET 1316 → 1323, Android 233, iOS 288. #464 and #494 closed; #500 filed.

#### Phase 17.2: Android host-call contract (#440) [status: complete]
**Goal:** Android's biometrics and KeyStore work leaves `hostCallBegin` for a background executor,
mirroring iOS 16.4.
**Surface:** Backend
**HelpWanted:** no
**Design:** [`docs/superpowers/specs/2026-10-15-phase-17.2-design.md`](../superpowers/specs/2026-10-15-phase-17.2-design.md)
**Plan:** [`docs/superpowers/plans/2026-10-15-phase-17.2-android-host-calls.md`](../superpowers/plans/2026-10-15-phase-17.2-android-host-calls.md)
**Record:** [`docs/plans/2026-10-15-phase-17.2-record.md`](../plans/2026-10-15-phase-17.2-record.md)
**Completed:** 2026-10-15 · [PR #507](https://github.com/MarcelRoozekrans/BlazorNative/pull/507). Android's biometrics and secure-storage work leaves `hostCallBegin` for one serial daemon executor per handler, as iOS since 16.4; a throw completes Error; after-auth KeyStore work goes through one `afterAuth` hop, never main. `AndroidHostCallContractTest`, 5 pins, 7 recorded mutations on scratch refs; Android 233 → 238. #440 closed; #506 filed. The baseline reproduced #454 on Linux, reported there.

#### Phase 17.3: Activity recreation (#425) [status: complete]
**Goal:** A recreated Activity never shows a frame from the page it replaced: a mount replaces the
root, so the old page's late continuation renders nothing; a retired runtime drops frames; the
shell retires the old runtime. The shell stays on its page with its back stack, and a disposed
root cannot navigate. *Revised 2026-10-15, by owner
decision: the session generation rested on a premise the code does not match.*
**Surface:** Backend
**HelpWanted:** no
**Design:** [`docs/superpowers/specs/2026-10-15-phase-17.3-design.md`](../superpowers/specs/2026-10-15-phase-17.3-design.md)
**Plan:** [`docs/superpowers/plans/2026-10-15-phase-17.3-activity-recreation.md`](../superpowers/plans/2026-10-15-phase-17.3-activity-recreation.md)
**Record:** [`docs/plans/2026-10-15-phase-17.3-record.md`](../plans/2026-10-15-phase-17.3-record.md)
**Completed:** 2026-10-15 · [PR #510](https://github.com/MarcelRoozekrans/BlazorNative/pull/510). A second shell mount replaces the root as one render-thread unit, disposing the old page without a removal frame. A recreated shell, whose saved route is the session's, keeps its page and back stack; a fresh launch starts at its own route. Navigation from a replaced root's code is dropped, from its UI events and its lifecycle code alike. A frame-callback registration while a page is mounted holds delivery until that shell's mount, by owner decision; the ABI documentation says so. A retired runtime drops frames and waits out a callback in flight. `RecreationTests` 9 facts, `RecreationAndroidTest` 4, `RetireLateContinuationTest` 2; M1–M11, J1–J2 and L1–L5 recorded, including three pins that were vacuous at first. .NET 1323 → 1332, JVM 192 → 193, Android 238 → 242. #511 filed: recreation during boot.

#### Phase 17.4: Fault-path parity (#426, #435) [status: complete]
**Goal:** Android redacts the FaultNotice message the way iOS does. The slow-handler warning names
the app's handler through a forwarding hook.
**Surface:** Backend
**HelpWanted:** no
**Design:** [`docs/superpowers/specs/2026-10-16-phase-17.4-design.md`](../superpowers/specs/2026-10-16-phase-17.4-design.md)
**Plan:** [`docs/superpowers/plans/2026-10-16-phase-17.4-fault-path-parity.md`](../superpowers/plans/2026-10-16-phase-17.4-fault-path-parity.md)
**Record:** [`docs/plans/2026-10-16-phase-17.4-record.md`](../plans/2026-10-16-phase-17.4-record.md)
**Completed:** 2026-10-16 · [PR #523](https://github.com/MarcelRoozekrans/BlazorNative/pull/523). Android writes no app text to logcat in a non-debuggable build, mirroring iOS's `.private`. That covers all 58 shell log sites, the pumped .NET lines and the shared JVM code's diagnostics, through one `BnShellLog` seam. A drift pin holds both shells' rules together. The slow-handler warning names the app's handler behind six Bn wrappers, through an internal hook; the delegate accessor is proven under NativeAOT for the bool instantiation. Naming a diagnostic never faults a dispatch. Executed subagent-driven, with a final review whose one Important finding was fixed. .NET 1332 → 1362, JVM 193 → 206, Android 242 → 243. #426 and #435 closed; #522 filed.

#### Phase 17.5: Test-infrastructure honesty (#454, #424, #458) [status: complete]
**Goal:** No local run can hang silently, test a stale native library, or fail with a bare message.
**Surface:** Infra
**HelpWanted:** no
**Design:** [`docs/superpowers/specs/2026-10-16-phase-17.5-design.md`](../superpowers/specs/2026-10-16-phase-17.5-design.md)
**Plan:** [`docs/superpowers/plans/2026-10-16-phase-17.5-test-infra-honesty.md`](../superpowers/plans/2026-10-16-phase-17.5-test-infra-honesty.md)
**Record:** [`docs/plans/2026-10-16-phase-17.5-record.md`](../plans/2026-10-16-phase-17.5-record.md)
**Completed:** 2026-10-17 · [PR #528](https://github.com/MarcelRoozekrans/BlazorNative/pull/528). The reference generator runs under one 5-minute deadline covering exit and end of file. A stall is a named failure that says whether a step was still running or a descendant held the output, never a silent hang. Node reuse is off, the likely fix, not proven at the time; #530 tracks the pipe holder, after the 2026-10-15 dumps showed node reuse was on. Phase 18.8 later proved the holder on Windows CI to be a reused MSBuild worker node, [record](../plans/2026-11-13-phase-18.8-record.md) section 2. Gradle declares the native runtime as an input of every task that loads it, the template's included. One `pollUntil` replaces 10 copies and names a destroyed Activity. The geolocation assertion carries a message. Executed subagent-driven; two node-reuse rulings were corrected against the dumps. .NET 1362 → 1372, Android 243 → 245. #454, #424 and #458 closed; #530 filed.

#### Phase 17.6: Audit and close [status: complete]
**Goal:** Run `audit-milestone` against the DoD on live evidence. **No tag**, per `CONVENTIONS.md`.
**Surface:** Docs
**HelpWanted:** no
**Design:** [`docs/superpowers/specs/2026-10-17-phase-17.6-design.md`](../superpowers/specs/2026-10-17-phase-17.6-design.md)
**Plan:** [`docs/superpowers/plans/2026-10-17-phase-17.6-audit.md`](../superpowers/plans/2026-10-17-phase-17.6-audit.md)
**Record:** [`docs/plans/2026-10-17-milestone-17-audit.md`](../plans/2026-10-17-milestone-17-audit.md)
**Completed:** 2026-10-17 · [PR #536](https://github.com/MarcelRoozekrans/BlazorNative/pull/536). Verdict **FAIL**. Items 1, 2, 3, 7 and 10 are MET; items 4, 5, 6, 8 and 9 are MET NARROWLY. Item 11, the pin standard, is NOT MET: 18 of 85 new pins have no recorded red, 26 pins have an anchor that no recorded mutation enters, and three register cells overstate. The 16.8 fallback, where the audit itself names the partials, is barred by item 11's own words. Tests were measured on `980abdbf`: Android 245/0, iOS 288/0, .NET 1372/0 in five local runs, and CI with .NET 1372/0 and JVM 206/0. 27 pins were re-redded on HEAD. #538 was filed as the gap scope, and #537 for a denied biometric prompt completing on main. Next: `plan-milestone-gaps`.


#### Phase 17.7: Pin-standard gaps [status: complete]
**Goal:** Close the 17.6 audit's item 11 gaps and #537, by owner decision on 2026-10-17. #538 is the scope.
- Record a mutation red for each of the 18 pins with none, and for each of the 26 pins whose anchor no recorded mutation enters. Fix any pin that will not red.
- Add a device pin for `MainActivity`'s `retire()` wiring, in the reference shell and the template.
- Correct the register cells at `docs/pin-standard.md` :547, :551, :553, :554 and :557.
- Fix the stale comment at `FaultNoticeTests.cs:408-412` and MILESTONE's "all #494 anchors redded" summary.
- **#537:** a denied biometric prompt completes its secure-storage request through the handler's background executor, as the success path does, and a pin proves it.

**Surface:** Mixed
**HelpWanted:** no
**Design:** [`docs/superpowers/specs/2026-10-17-phase-17.7-design.md`](../superpowers/specs/2026-10-17-phase-17.7-design.md)
**Plan:** [`docs/superpowers/plans/2026-10-17-phase-17.7-pin-gaps.md`](../superpowers/plans/2026-10-17-phase-17.7-pin-gaps.md)
**Record:** [`docs/plans/2026-10-17-phase-17.7-record.md`](../plans/2026-10-17-phase-17.7-record.md)
**Completed:** 2026-10-21 · [PR #545](https://github.com/MarcelRoozekrans/BlazorNative/pull/545).
- **#537:** a denied storage prompt completes on the secure-storage executor, pinned on both halves.
- **`retire()`:** proven on the device lane by a rotation pin.
- **Every M17 pin redded:** all 47 entries in audit §11c and §11d, plus the anchors that reviews found, have a recorded red. Two pins were reworked to be stronger.
- **Red standard:** RS1 is ratified by the owner.
- **Named limits:** two timing-shaped generator reds, and the 6 of 6 sampled `:116` red.
- **Counts:** Android 245 → 247.
- **Issues:** #537 and #538 were closed by the merge; #543, #544 and #551 were filed.

#### Phase 17.8: Re-audit and close [status: complete]
**Goal:** Re-audit all eleven DoD items on live evidence, as 16.8 did. On PASS or PASS WITH FINDINGS, run `complete-milestone`. **No tag**, per `CONVENTIONS.md`.
**Surface:** Docs
**HelpWanted:** no
**Design:** [`docs/superpowers/specs/2026-10-21-phase-17.8-design.md`](../superpowers/specs/2026-10-21-phase-17.8-design.md)
**Plan:** [`docs/superpowers/plans/2026-10-21-phase-17.8-reaudit.md`](../superpowers/plans/2026-10-21-phase-17.8-reaudit.md)
**Record:** [`docs/plans/2026-10-21-milestone-17-reaudit.md`](../plans/2026-10-21-milestone-17-reaudit.md)
**Completed:** 2026-10-22 · [PR #558](https://github.com/MarcelRoozekrans/BlazorNative/pull/558).
- **Verdict:** **FAIL.** Item 11 is NOT MET on #557: 13 assertion sites across 10 pins have no red under RS1, 7 anchors and 6 main assertions, and register cells `:499`, `:501`–`:502` and `:552` overclaim.
- **The re-derivation:** it built the population from git rather than from the audit's list, and found what 17.6 and 17.7 missed.
- **Owner ruling, 2026-10-22:** a pin's main assertions need their own red.
- **The other items:** items 1, 2, 3, 5, 7 and 10 are MET; items 4, 6, 8 and 9 are MET NARROWLY.
- **Tests:** CI .NET 1372/0 and JVM 206/0; Android 247/0; iOS 288/0.
- **Next:** 17.9, then 17.10.


#### Phase 17.9: Pin-standard gaps, second pass [status: complete]
**Goal:** Close #557, by owner decision on 2026-10-22.
- Record a red under RS1 for each of the 13 assertion sites the 17.8 re-audit found: 7 anchors and 6 main assertions, across 10 pins. A pin that will not red is reworked to be stronger, or the RS1 clause-3 argument is written for it.
- Correct the register cells that overclaim, `docs/pin-standard.md` `:499`, `:501`–`:502` and `:552`.
- Build the coverage check from git, not from an audit's list, so the 17.10 re-audit re-derives the same population.

**Surface:** Mixed
**HelpWanted:** no
**Design:** [`docs/superpowers/specs/2026-10-22-phase-17.9-design.md`](../superpowers/specs/2026-10-22-phase-17.9-design.md)
**Plan:** [`docs/superpowers/plans/2026-10-22-phase-17.9-pin-gaps-2.md`](../superpowers/plans/2026-10-22-phase-17.9-pin-gaps-2.md)
**Record:** [`docs/plans/2026-10-22-phase-17.9-record.md`](../plans/2026-10-22-phase-17.9-record.md)
**Completed:** 2026-10-22 · [PR #560](https://github.com/MarcelRoozekrans/BlazorNative/pull/560).
- **Coverage:** every assertion site of #557's 10 pins has a red that RS1 accepts: 29 sites, 17 on subject code and 12 on weakened detectors.
- **Fixture and seam reds:** no site rests on one any more. The order anchor's red is a renderer mutation that review found.
- **Register:** the overclaiming cells are corrected, and the named limits now quote 11 of 15.
- **Closed:** #557.

#### Phase 17.10: Re-audit and close [status: complete]
**Goal:** Re-audit all eleven DoD items on live evidence, as 17.8 did. On PASS or PASS WITH FINDINGS, run `complete-milestone`. **No tag**, per `CONVENTIONS.md`. M18 planning follows.
**Surface:** Docs
**HelpWanted:** no
**Design:** [`docs/superpowers/specs/2026-10-22-phase-17.10-design.md`](../superpowers/specs/2026-10-22-phase-17.10-design.md)
**Plan:** [`docs/superpowers/plans/2026-10-22-phase-17.10-reaudit.md`](../superpowers/plans/2026-10-22-phase-17.10-reaudit.md)
**Record:** [`docs/plans/2026-10-22-milestone-17-reaudit-2.md`](../plans/2026-10-22-milestone-17-reaudit-2.md)
**Completed:** 2026-10-22 · [PR #563](https://github.com/MarcelRoozekrans/BlazorNative/pull/563).
- **Verdict: FAIL.** The owner fixed item 11's site unit: every labelled anchor, plus the assertions that carry the claim in the test's name.
- **Item 11 NOT MET** under that unit, on #561:
  - 28 sites in 20 pins have no red.
  - 17.4's M5 has gone stale and no longer reds.
  - One red is a crash and one is a bare NPE.
  - Three register cells overclaim.
- **Deferred to M18:** the broader per-statement coverage, #562.
- **Item 2 MET NARROWLY** on a new CI flake, #564.


#### Phase 17.11: Pin-standard gaps, third pass [status: complete]
**Goal:** Close #561, by owner decision on 2026-10-22.
- Write item 11's site unit and the red standard RS1 into `docs/pin-standard.md` as a rule, so later audits grade against a fixed unit.
- Record an RS1 red for each of #561's 28 sites, including replacing the crash and NPE reds with assertion failures.
- Correct the overclaiming register cells, PS `:558`, `:552` and `:501`–`:502`.
- Re-run the three device reds taken before later edits: S2 `:102`, S3 `:114` and L1a `:88`.

**Surface:** Mixed
**HelpWanted:** no
**Design:** [`docs/superpowers/specs/2026-10-22-phase-17.11-design.md`](../superpowers/specs/2026-10-22-phase-17.11-design.md)
**Plan:** [`docs/superpowers/plans/2026-10-22-phase-17.11-pin-gaps-3.md`](../superpowers/plans/2026-10-22-phase-17.11-pin-gaps-3.md)
**Record:** [`docs/plans/2026-10-22-phase-17.11-record.md`](../plans/2026-10-22-phase-17.11-record.md)
**Completed:** 2026-10-22 · [PR #567](https://github.com/MarcelRoozekrans/BlazorNative/pull/567).
- **Rule written down:** `docs/pin-standard.md` "Grading a pin: sites and reds" now holds the owner's site unit, RS1, the own-assertion rule, and staleness checked against the red's own commit.
- **Fresh reds:** all 224 sites across the 87 M17 pins have a fresh red; 215 quote their own message, and the 17.12 re-audit quoted the other 9. A staleness sweep found 13 stale reds, and all were re-run.
- **Closed:** #561.

#### Phase 17.12: Re-audit and close [status: complete]
**Goal:** Re-audit M17 against the written site unit. On PASS or PASS WITH FINDINGS, run `complete-milestone`. **No tag**, per `CONVENTIONS.md`. M18 planning follows.
**Surface:** Docs
**HelpWanted:** no
**Design:** [`docs/superpowers/specs/2026-10-22-phase-17.12-design.md`](../superpowers/specs/2026-10-22-phase-17.12-design.md)
**Plan:** [`docs/superpowers/plans/2026-10-22-phase-17.12-reaudit.md`](../superpowers/plans/2026-10-22-phase-17.12-reaudit.md)
**Record:** [`docs/plans/2026-10-22-milestone-17-reaudit-3.md`](../plans/2026-10-22-milestone-17-reaudit-3.md)
**Completed:** 2026-10-24 · [PR #569](https://github.com/MarcelRoozekrans/BlazorNative/pull/569).
- **Verdict:** PASS WITH FINDINGS, graded against the written rule.
- **MET:** items 1, 2, 3, 5, 7 and 10.
- **MET NARROWLY:** items 4, 6 (#511), 8 (#522), 9 (#530) and 11 (#568).
- **Item 11:** every one of the 224 sites has a fresh, quoted red.

---

### ✅ Milestone 18 — Acknowledged Bugs  *(complete — 2026-10-24 to 2026-11-17)* [status: complete]
**Completed:** 2026-11-17 · verdict **PASS WITH FINDINGS**, [re-audit](../plans/2026-11-16-milestone-18-reaudit.md), PR #724. No tag, per `CONVENTIONS.md`.

**Goal:** Fix every bug M17 left acknowledged but unfixed, starting with the CI flakes so the suites are honest. No new features.
**Started:** 2026-10-24
**Design:** [`docs/superpowers/specs/2026-10-24-milestone-18-design.md`](../superpowers/specs/2026-10-24-milestone-18-design.md) · full scope, DoD and risks in [MILESTONE.md](MILESTONE.md).
**Closes:** #551, #564, #453, #444, #407, #500, #506, #511, #522, #543, #544, #401, #396, #530, #568.

#### Phase 18.1: CI flakes at their cause (#551, #564, #453, #444, #407) [status: complete]
**Goal:** Find and fix the cause of each Windows .NET flake and each device flake, so every later M18 PR gets clean CI. No fix raises a bound to hide a slow path.
**Surface:** Mixed
**HelpWanted:** no
**Design:** [`docs/superpowers/specs/2026-10-24-phase-18.1-design.md`](../superpowers/specs/2026-10-24-phase-18.1-design.md)
**Plan:** [`docs/superpowers/plans/2026-10-24-phase-18.1-flakes.md`](../superpowers/plans/2026-10-24-phase-18.1-flakes.md)
**Record:** [`docs/plans/2026-10-24-phase-18.1-record.md`](../plans/2026-10-24-phase-18.1-record.md)
**Completed:** 2026-10-30 · [PR #584](https://github.com/MarcelRoozekrans/BlazorNative/pull/584).
- **#564:** `BnLog` writes through a non-blocking sink, and its exit drains are pinned.
- **#551:** process waits stay off the test thread pool.
- **#453:** the iOS shell warms `LAContext` at boot.
- **#407:** the camera test names a recreation, and the emulator settles before the suite runs.
- **#444:** open by owner decision. The instrumentation caught a hit on 2026-10-28: the simulator's SpringBoard delayed `willPresent` by 11 s.
- **Filed:** #574 with upstream coverlet#2058, #575, #580 and #582.
- **Baselines:** .NET 1387, Android 249.

#### Phase 18.2: Fault attribution for queued work (#500) [status: complete]
**Goal:** A fault in a re-render or a `RunAfterDispatch` action is charged to the dispatch that queued it, by owner decision of 2026-10-24.
**Surface:** Backend
**HelpWanted:** no
**Design:** [`docs/superpowers/specs/2026-10-30-phase-18.2-design.md`](../superpowers/specs/2026-10-30-phase-18.2-design.md)
**Plan:** [`docs/superpowers/plans/2026-10-30-phase-18.2-queued-fault-attribution.md`](../superpowers/plans/2026-10-30-phase-18.2-queued-fault-attribution.md)
**Record:** [`docs/plans/2026-10-30-phase-18.2-record.md`](../plans/2026-10-30-phase-18.2-record.md)
**Completed:** 2026-10-31 · [PR #596](https://github.com/MarcelRoozekrans/BlazorNative/pull/596).
- **Queued actions:** `RunAfterDispatch` records its queuer, and a queued action's fault is charged to it.
- **Re-renders:** an inline segment is tagged by diffing Blazor's pending-render flag, and the renderer hears Blazor's `RenderingComponent` call, so a tagged render's fault is A's.
- **The Done trap:** A is held from its segment's entry until the window closes. This is deviation R10 from the design, listed with the others in the record's §6.
- **Faulted batches:** disposed components are pruned from the renderer's state.
- **Filed:** #593, a faulted batch's undelivered removes. Commented on #568 for the 17.1 cells.
- **Baselines:** .NET 1406, 19 new facts.

#### Phase 18.3: Secure-storage per-key ordering (#506) [status: complete]
**Goal:** On Android, same-key secure-storage requests queue behind a pending auth, and iOS is matched, by owner decision of 2026-10-24.
**Surface:** Mixed
**HelpWanted:** no
**Design:** [`docs/superpowers/specs/2026-10-31-phase-18.3-design.md`](../superpowers/specs/2026-10-31-phase-18.3-design.md)
**Plan:** [`docs/superpowers/plans/2026-10-31-phase-18.3-secure-storage-per-key.md`](../superpowers/plans/2026-10-31-phase-18.3-secure-storage-per-key.md)
**Record:** [`docs/plans/2026-10-31-phase-18.3-record.md`](../plans/2026-10-31-phase-18.3-record.md)
**Completed:** 2026-10-31 · [PR #599](https://github.com/MarcelRoozekrans/BlazorNative/pull/599).
- **The hold:** a secure-storage request that shows a biometric prompt holds its key on both shells, and a same-key request parks in a per-key queue until the prompt answers. Other keys keep flowing.
- **Android:** a pending prompt is denied on a destroy that is not a configuration change, and the main-thread gate denies at once on a destroyed or stopped Activity instead of hanging.
- **iOS:** `getWithAuth` takes the same hold, and the gate's answer hops onto the work queue.
- **Filed:** #600 and #601 (Android, owner decisions), #602, #603 and #604 (one-off device and runner flakes). #598 stays out of scope.
- **Baselines:** .NET 1406, JVM 206, Android 263, iOS 296.

#### Phase 18.4: Recreation during boot (#511, #601) [status: complete]
**Goal:** An Activity recreated before boot completes shows its page. Since the owner decision of 2026-10-31, the secure-storage hold also has one process-wide owner (#601).
**Surface:** Mixed
**HelpWanted:** no
**Design:** [`docs/superpowers/specs/2026-10-31-phase-18.4-design.md`](../superpowers/specs/2026-10-31-phase-18.4-design.md)
**Plan:** [`docs/superpowers/plans/2026-10-31-phase-18.4-recreation-during-boot.md`](../superpowers/plans/2026-10-31-phase-18.4-recreation-during-boot.md)
**Completed:** 2026-11-03

#### Phase 18.5: Slow-handler naming for bound inputs (#522) [status: complete]
**Goal:** Name the page and the wrapper's position, never a compiler lambda, by owner decision of 2026-10-24.
**Design:** [`docs/superpowers/specs/2026-11-04-phase-18.5-design.md`](../superpowers/specs/2026-11-04-phase-18.5-design.md)
**Plan:** [`docs/superpowers/plans/2026-11-10-phase-18.5-bind-handler-naming.md`](../superpowers/plans/2026-11-10-phase-18.5-bind-handler-naming.md)
**Completed:** 2026-11-10
**Surface:** Backend
**HelpWanted:** no

#### Phase 18.6: Test-suite honesty, part two (#543, #544) [status: complete]
**Goal:** A bounded host-call wait plus a Gradle per-test timeout, by owner decision of 2026-10-24, and in-turn `isFinishing` checks in the back tests.
**Design:** [`docs/superpowers/specs/2026-11-10-phase-18.6-design.md`](../superpowers/specs/2026-11-10-phase-18.6-design.md)
**Plan:** [`docs/superpowers/plans/2026-11-10-phase-18.6-test-suite-honesty.md`](../superpowers/plans/2026-11-10-phase-18.6-test-suite-honesty.md)
**Completed:** 2026-11-10
**Surface:** Infra
**HelpWanted:** no

#### Phase 18.7: Twin divergences (#401, #396) [status: complete]
**Goal:** The stderr level gate and unenrolled-device secure storage each get one documented behaviour on both shells, with a twin pin.
**Design:** [`docs/superpowers/specs/2026-11-11-phase-18.7-design.md`](../superpowers/specs/2026-11-11-phase-18.7-design.md)
**Plan:** [`docs/superpowers/plans/2026-11-11-phase-18.7-twin-divergences.md`](../superpowers/plans/2026-11-11-phase-18.7-twin-divergences.md)
**Completed:** 2026-11-11
**Surface:** Mixed
**HelpWanted:** no

#### Phase 18.8: The generator's pipe holder (#530) [status: complete]
**Goal:** Identify and fix what holds the reference generator's output pipe after `dotnet publish`.
**Design:** [`docs/superpowers/specs/2026-11-11-phase-18.8-design.md`](../superpowers/specs/2026-11-11-phase-18.8-design.md)
**Plan:** [`docs/superpowers/plans/2026-11-13-phase-18.8-pipe-holder.md`](../superpowers/plans/2026-11-13-phase-18.8-pipe-holder.md)
**Completed:** 2026-11-14
**Surface:** Infra
**HelpWanted:** no

#### Phase 18.9: The Windows dispatch bound (#564) [status: complete]
**Goal:** Find why a `FaultNoticeTests` dispatch misses its 1 s bound on the Windows CI runner and fix it at its cause, without raising the bound. Inserted 2026-11-14 by owner decision: fix the open DoD flakes before the audit.
**Design:** `docs/superpowers/specs/2026-11-14-phase-18.9-design.md`
**Plan:** `docs/superpowers/plans/2026-11-14-phase-18.9-dispatch-bound.md`
**Completed:** 2026-11-14
**Surface:** Backend
**HelpWanted:** no

#### Phase 18.10: iOS show completes when posted (#444) [status: complete]
**Goal:** An iOS `show` completes `Granted` once the request is handed to `UNUserNotificationCenter`, as Android's does after `notify`, so a SpringBoard presentation stall no longer delays it. A later `add` error is logged. A twin pin holds the parity. Owner decision 2026-11-14.
**Plan:** `docs/superpowers/plans/2026-11-14-phase-18.10-show-posted.md`
**Completed:** 2026-11-14
**Surface:** Backend
**HelpWanted:** no

#### Phase 18.11: Audit and close (#568) [status: complete]
**Goal:** Fix #568's cells, audit M18 against its DoD under the written grading rule, and close it. **No tag**, per `CONVENTIONS.md`.
**Design:** `docs/superpowers/specs/2026-11-14-phase-18.11-design.md`
**Plan:** `docs/superpowers/plans/2026-11-14-phase-18.11-audit.md`
**Completed:** 2026-11-15
**Record:** `docs/plans/2026-11-14-phase-18.11-record.md`
**Surface:** Docs
**HelpWanted:** no

#### Phase 18.12: #407's relaunch trigger at its cause (#718) [status: complete]
**Goal:** Find and fix what relaunches `MainActivity` right after the APK install in the Android lane, the open cause behind #407, and decide #580 (iOS cold `LAContext` over 40 s, left by #453) inside the phase. No bound is raised. Added 2026-11-15 by owner decision after the 18.11 audit graded DoD item 3 NOT MET.
**Plan:** `docs/superpowers/plans/2026-11-15-phase-18.12-relaunch-trigger.md`
**Record:** `docs/plans/2026-11-15-phase-18.12-record.md`
**Completed:** 2026-11-16
**Outcome (2026-11-16):** #718 not reproduced after 22 install runs, capture added to the main Android lane; #580 accepted after 10 iOS runs.
**Surface:** Infra
**HelpWanted:** no

#### Phase 18.13: Re-audit and close [status: complete]
**Goal:** Re-audit M18 against its DoD on HEAD after 18.12, as 17.12 did after 17.11, and close it if it passes. **No tag**, per `CONVENTIONS.md`.
**Plan:** `docs/superpowers/plans/2026-11-16-phase-18.13-reaudit.md`
**Completed:** 2026-11-17
**Record:** `docs/plans/2026-11-16-phase-18.13-record.md`
**Re-audit:** `docs/plans/2026-11-16-milestone-18-reaudit.md`
**Outcome (2026-11-16):** PASS WITH FINDINGS, 11 MET and 2 MET NARROWLY. Item 3 is graded against the owner's 2026-11-16 amendment; 27 sites staled by the 0.22.1 release were re-run.
**Surface:** Docs
**HelpWanted:** no

---

### 🔄 Milestone 19 — 1.0 Readiness and Performance  *(active — started 2026-11-17)* [status: active]

**Goal:** Answer with evidence whether BlazorNative can be 1.0 today: measure both shells against `v0.15.0` and fix real regressions, re-grade every 1.0 criterion including P3 on a real iPhone, clear M18's carry-over, then cut 1.0.0 or list what blocks it.
**Started:** 2026-11-17
**Design:** [`docs/superpowers/specs/2026-11-17-milestone-19-design.md`](../superpowers/specs/2026-11-17-milestone-19-design.md) · full scope, DoD and risks in [MILESTONE.md](MILESTONE.md).
**Carried in:** #575, #621, #600, #593, #711, #582, #716, #717, #562. #718 stays open as a recurrence watch.

#### Phase 19.1: Re-grade the 1.0 criteria [status: complete]
**Goal:** Re-check every row of the criteria file against HEAD, sweep the issues filed since 2026-07-24 for new blocker candidates, and publish an interim scoreboard.
**Design:** `docs/superpowers/specs/2026-11-17-phase-19.1-design.md`
**Plan:** `docs/superpowers/plans/2026-11-17-phase-19.1-criteria-regrade.md`
**Completed:** 2026-11-17
**Surface:** Docs
**HelpWanted:** no

#### Phase 19.2: Measurement harness [status: complete]
**Goal:** Add `Verbose`-gated timing marks on both shells and in .NET, external cold-boot scripts, a dispatch-only measurement workflow and the `v0.15.0` backport branch; prove the marks silent at `Warn`.
**Design:** `docs/superpowers/specs/2026-11-22-phase-19.2-design.md`
**Plan:** `docs/superpowers/plans/2026-11-22-phase-19.2-measurement-harness.md`
**Completed:** 2026-11-23
**Surface:** Infra
**HelpWanted:** no

#### Phase 19.3: Baseline run and report [status: complete]
**Goal:** Run HEAD and `v0.15.0` on the emulator and simulator lanes and an Android phone, publish the report, and name each real regression and the verdict data for #12, #13 and #575. iOS verdicts stay provisional until 19.7's iPhone pass.
**Plan:** `docs/superpowers/plans/2026-11-30-phase-19.3-baseline-run.md`
**Completed:** 2026-12-01
**Surface:** Docs
**HelpWanted:** no

#### Phase 19.4: Performance fixes [status: complete]
**Goal:** For each regression 19.3 called real, fix it and re-measure with the same harness, or record the owner's written acceptance on its issue; record a verdict on #12, #13 and #575, each fixed or kept as owner-accepted debt with its measured cost. iOS regressions are worked only after 19.7 confirms them.
**Plan:** `docs/superpowers/plans/2026-12-01-phase-19.4-performance-fixes.md`
**Completed:** 2026-12-02
**Surface:** Backend
**HelpWanted:** no

#### Phase 19.5: Android and batch correctness (#621, #600, #593) [status: complete]
**Goal:** Fix the orphaned secure-storage prompt denial and pin the biometrics completion on a stopped Activity, each with a pin that reds without the fix; for a faulted batch's dropped remove patches, the owner chooses a pinned fix or documenting the drop.
**Design:** `docs/superpowers/specs/2026-12-02-phase-19.5-design.md`
**Plan:** `docs/superpowers/plans/2026-12-02-phase-19.5-android-batch-correctness.md`
**Completed:** 2026-12-02
**Surface:** Backend
**HelpWanted:** no

#### Phase 19.6: CI and pin hygiene (#711, #582, #716, #717, #562, #765) [status: complete]
**Goal:** Close #711, #582, #716, #562 and #765, and bring #717 down to an owner-accepted remainder of structural pins.
**Design:** `docs/superpowers/specs/2026-12-03-phase-19.6-design.md`
**Plan:** `docs/superpowers/plans/2026-12-03-phase-19.6-ci-and-pin-hygiene.md`
**Completed:** 2026-12-04
**Surface:** Infra
**HelpWanted:** no

#### Phase 19.7: Real-iPhone session [status: active]
**Goal:** With a signed device build, an external maintainer runs P3's five acceptance items (APNs and universal links dropped, owner, 2026-11-22) and the iOS real-device perf pass on a real iPhone; record both and fix or file every finding.
*Corrected 2026-12-05 (19.7 design):* The owner has no Mac and no paid Apple Developer membership. The external maintainer who ran the September 2026 device test runs 19.7 on their own Mac and iPhone. P3 is MET from that run when all five items have evidence on the named HEAD and the owner signs off the record; the September run alone does not count. There are two sessions of 90 minutes.
**Design:** `docs/superpowers/specs/2026-12-05-phase-19.7-design.md`
**Plan:** `docs/superpowers/plans/2026-12-05-phase-19.7-real-iphone-session.md`
**Surface:** Infra
**HelpWanted:** no

#### Phase 19.8: API baseline drain (A5) [status: complete]
**Goal:** Move the shipped API from every `PublicAPI.Unshipped.txt` into `PublicAPI.Shipped.txt` in a release, then hold the baselines unchanged for one release cycle, so 19.9 can grade A5.
**Plan:** `docs/superpowers/plans/2026-12-04-phase-19.8-api-baseline-drain.md`
**Completed:** 2026-12-04
**Surface:** Infra
**HelpWanted:** no

#### Phase 19.9: The 1.0 decision [status: pending]
**Goal:** Re-grade the criteria file on the final head, audit M19, then either cut 1.0.0 through release-please with the owner or record the blocker list.
**Surface:** Docs
**HelpWanted:** no

---

### 🔮 Backlog / Future *(uncommitted — promote to a dated milestone when they approach)*

**Enterprise readiness** (old P7): OTA updates with delta + rollback, MD3 / iOS HIG
compliance defaults, legal compliance (SBOM, license audit, GDPR, export control, FIPS),
observability/analytics, performance-budget enforcement. **Also:** multi-window support,
Windows/macOS shells, WASM Component Model migration, BlazorNative Studio, the ZeroAlloc
deep integrations, a reference app. See BACKLOG.md "P7 — Enterprise readiness" + "Future /
exploratory".

---

## Notes

- **Capability before ecosystem** (2026-07-13 re-plan): M6 (layout) → M7 (components+razor)
  → M8 (ecosystem/publish) → M9 (platform breadth + real device) → M10 (hardening).
- M9's real-device iOS is gated on an **Apple Developer account** (user dependency).
- Each milestone closes with `audit-milestone` → `complete-milestone`. **The `→ tag vN.0`
  step this line used to carry is GONE from M9 onward** — Phase 8.6 retired the
  milestone-tag namespace (see the note at the top of this file). **A milestone closes on
  its audit**; that is what M8 did, and the tag was never what made a milestone complete.
