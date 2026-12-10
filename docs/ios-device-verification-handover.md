# Real-iPhone session kit (Phase 19.7)

This is the kit for two sessions on a real iPhone: a verification pass (1.0 criterion P3) and a
performance pass (the iPhone direction of the iOS perf metrics, issue #753). The project owner has
no Mac and no paid Apple account, so an external maintainer runs both on their own Mac and iPhone,
and the owner forwards this document to them.

Read [`website/docs/shells/ios.md`](../website/docs/shells/ios.md) for the shell itself. Everything
a device build needs is scripted, so this kit does not repeat the build steps.

> **Caution: the first device run of these scripts is session 1.**
> CI builds the iOS shell for the device unsigned and runs the collector against a simulator. It has
> never signed an app, installed one with `devicectl`, or captured a console from a phone. So the
> `devicectl` JSON shapes, the launch flag format, the perf marks arriving over the console, and
> signing are unproven until session 1 runs them. If a script fails on the phone, that is a finding: write down
> the message and send it with the bundle. The scripts print what to do about the failures they
> expect.

## Who runs it and why

You are an iOS developer with a Mac, an iPhone and an Apple ID. You do not need a paid Apple
Developer membership. The owner does not attend.

Why a real phone: the simulator has no camera sensor, no Secure Enclave, no GPS and no thermal or
background pressure, and it does not enforce a keychain access control. P3 has to be shown on
hardware. The perf pass answers whether the iOS regressions measured in CI also show on a phone.

## What the maintainer brings

| Item | Requirement | Why |
|---|---|---|
| Mac | macOS with a current Xcode that supports the iPhone's iOS version; XcodeGen; pwsh 7; the .NET 11 SDK from `global.json` at HEAD and the .NET 10 SDK `10.0.401` or a later `10.0.4xx` patch for the v0.15.0 side | builds, signing, `devicectl`, the collector |
| Apple team | any Apple ID with a team in Xcode. A free personal team is enough: two apps, and a 7-day profile, so build within 7 days of each session | signing |
| iPhone | iOS 17 or later (`devicectl` needs CoreDevice); Developer Mode on; Face ID or Touch ID enrolled; a working camera; Location Services on; charged, or on a charger for session 2 | the five items; perf |
| Device facts | model, iOS version, signing type (free or paid team), charging state, recorded in the session form, never the UDID or the device name | grading; the perf report |
| Device name | a name for the sessions that is not part of the model, such as `BnTest`, set under Settings > General > About > Name. The default name `iPhone` is the start of every model, and the collector refuses a model its redaction would change | redaction |
| Time | two sessions of 90 minutes, not necessarily the same day, each within the build's 7-day validity | time box |
| A cable | USB, or a paired network connection that `devicectl` reaches | `--console` |

## Before session 1: build both sides within 7 days

Clone the repository and check out the commit the owner names: P3 is graded on that commit, so
build and run both sessions from it, not from a later `main`. Run these from the repository root.
`ABCDE12345` stands for your team id: it lives in your shell and nowhere else. Never commit it, and
never paste it into an issue.

```sh
xcrun devicectl list devices            # note the Identifier of your iPhone: <id> below
scripts/ios-device/build.sh build --side head --team ABCDE12345 --device <id> --out artifacts/ios-device
scripts/ios-device/build.sh build --side v015 --team ABCDE12345 --device <id> --out artifacts/ios-device
```

What `build` does: publishes the sample for `ios-arm64`, checks the archive is a device slice,
builds `libyoga.a` for `iphoneos`, runs `xcodegen` and `xcodebuild`, signs, installs with
`devicectl`, and prints the signed app's entitlements. It fails when the keychain group still
reads `$(AppIdentifierPrefix)` or the archive is a simulator slice. The `v015` side builds a git
worktree of the baseline ref with that tree's own `global.json` SDK. Run `scripts/ios-device/build.sh -h`
for every flag.

- If `io.blazornative.bnhost` is registered to another team, add `--bundle-id <your.id>` for head.
  The v015 id must end in `.v015`.
- `$(AppIdentifierPrefix)` in `BnHost.device.entitlements` is a literal build variable. Do not type
  your team id in its place: the app identifier prefix in your profile is not always equal to the
  team id, and a wrong guess makes every keychain call fail with `errSecMissingEntitlement`
  (-34018). The script reads the expanded value from the signed app and fails when it is still the
  variable.
- On a free team the profile lasts 7 days. If a session starts later than that, rebuild first.
- If BnHost was ever installed on this phone, delete both BnHost apps before you build: touch and hold
  the icon, then Remove App, Delete App. An install over an app that is already there keeps its camera
  and location decisions, and items 1 and 3 of session 1 need the first prompt of each. A fresh install
  asks again.
- The build log names your signing identity. Do not send it. The files to keep are
  `entitlements-head.txt`, `entitlements-v015.txt`, `head-meta.json` and `v015-meta.json` in the
  `--out` folder. The two entitlements printouts hold your team id, in `application-identifier`,
  `com.apple.developer.team-identifier` and the keychain group's prefix: send them privately, never
  publicly. The owner's record redacts the team id.
- Each `*-meta.json` names the side's SDK and commit. Build from the clean checkout the owner names:
  with uncommitted changes the commit reads `<sha>-dirty-<8 hex>`, the hex from a hash of the
  tracked files' content, and the script warns. The report shows that label, so a dirty build is
  visible there. A file git does not track is not in the label: if you add a source file, `git add`
  it before you build, or a rebuild with it counts as the same build.

Both sides use 19.3's configuration: Debug shell, Release NativeAOT runtime. The first time the app
runs, trust the developer certificate on the phone (Settings, General, VPN and Device Management).

## How the perf marks reach the Mac

The collector launches the app with `OS_ACTIVITY_DT_MODE=YES`. Under that variable the app writes each
perf mark straight to its stderr, which `devicectl ... --console` carries to the Mac, so there is
nothing to install on the phone. Both sides do this: HEAD since phase 19.7, and v0.15.0 from the third
19.7 commit on `perf/v0.15.0-marks`, so build both sides from those trees. Session 1 checks early that
the marks arrive.

*Changed on 2026-12-07: this section used to ask you to install a debug logging profile. Apple documents
that profile type for macOS only, so the app now writes its marks to stderr instead (phase 19.7, findings 22
and 24 in the record). If you installed it, remove it under Settings > General > VPN & Device
Management.*

## Reaching a page

The app opens on the sample's home page, which lists the pages as buttons: Layout, Scroll, Image,
Image polish, List, Form controls, Modal, Geolocation, Notifications, Secure storage, Safe area and
Camera. Each page has a "← Back" button. The perf page, `PerfProbe`, is not in the menu.

Any page can also be launched directly by its name, which skips the menu. This is the same command the
collector uses. Put your head bundle id in place of `<head-bundle>` (default `io.blazornative.bnhost`):

```sh
xcrun devicectl device process launch --device <id> --terminate-existing \
  --environment-variables '{"BN_LAUNCH_COMPONENT":"BnCameraDemo"}' <head-bundle>
```

| Page | Menu button | Launch name |
|---|---|---|
| Camera | Camera | `BnCameraDemo` |
| Geolocation | Geolocation | `BnGeolocationDemo` |
| Secure storage | Secure storage | `BnSecureDemo` |
| Layout | Layout | `BnLayoutDemo` |
| Scroll | Scroll | `BnScrollDemo` |
| Image | Image | `BnImageDemo` |
| Perf probe | none | `PerfProbe` |

Without `--console` the command returns once the app has launched, and the app keeps running on the phone.
With `--console` it stays attached and prints the app's console until you stop it, which is only needed to
read logs. The collector attaches the console itself.

## Session 1 (90 minutes): P3 on HEAD

Budget 30 minutes for the build if you have not done it yet. Turn screen recording on, and capture
the evidence each item names. Anything not reached in 90 minutes is recorded as not done, not
squeezed in. For each item write PASS, FAIL or caveat, with the evidence slot filled.

Start with the session form. Write the device facts into `facts.txt` at the repository root, as
`key: value` lines: `model` as in Settings > General > About, `ios` a version such as 17.5,
`signing` either `free` or `paid`, and `charging` either `charging` or `battery`. Session 2 reads the
same file; its phone is on a charger, so set `charging: charging` before session 2.

```
model: iPhone 15
ios: 17.5
signing: free
charging: battery
```

Rename the phone for the sessions before you start, under Settings > General > About > Name, for
example to `BnTest`, unless its name is already not part of the model. The collector refuses to
record a model that contains the device name.

Then check that the perf marks reach the Mac, before item 1, so a route that does not work shows in
minutes and not in session 2. With the phone unlocked, run the collector's `q1` once against the head
side. Add `-Bundle <your.id>` if you used `--bundle-id` for
head:

```sh
pwsh scripts/perf/ios-device-collect.ps1 -Transport device -Device <id> -Side head -Kind q1 -Q1Clicks 0 \
  -Out perf-ios-device-check -FactsFile facts.txt
```

It launches the app twice, about a minute each, and must end with
`q1 passed: quiet at the default level, all four boot marks at Verbose`. If it reports
`no BNPERF mark arrived at all at Verbose`, the rest of that line names the likely cause: an app built
before the marks went to stderr, so rebuild the side with `scripts/ios-device/build.sh`, or a launch
environment that did not reach the app. Fix what it names and run the check again. If it still fails,
or fails with any other message, write the message down and send it with the bundle with the
`perf-ios-device-check/` folder; session 2 cannot measure without the marks. If it reports that no line
of the default launch's console came from the app, either only `devicectl`'s own lines arrived or the
app's lines have a shape other than the simulator-measured `<process>[<pid>:<tid>]` prefix, and the check
cannot tell which; send that too, with the `q1-head-default.txt` the check wrote, since that file shows
which it was and what the app's lines look like on a phone. This is the first time the collector runs on a phone.

1. **Camera.** Open the Camera page. Tap "Take Photo" and capture a photo from the real sensor. Check
   that the system permission prompt appears, that the captured image comes back into the app as a
   `BnImage`, and that a denial and a cancel each return a status and never hang or crash. "Check"
   reports whether a camera is available, not the permission state.
   iOS shows the permission prompt only once, and changing the permission in Settings does not bring
   it back. So deny on the first "Take Photo" and record the denial, then allow the camera under
   Settings > BnHost > Camera and take the successful photo. Both sides are named BnHost, so if two
   BnHost entries show in Settings, allow it on both. If no prompt appears, the app kept an earlier
   decision: delete both BnHost apps and run the two build commands again, as under "Before session 1",
   then start this item over.
   *Evidence: a recording of the capture, the denial and the cancel.*
2. **Face ID or Touch ID, and the secure-storage read side.** Open the Secure storage page. "Set" always
   stores an auth-bound secret. On a fresh install there is no secret yet, and "Unlock" would report
   `NotFound`, so tap "Set" first and check that it shows `status:Ok`. Then check that:
   - "Authenticate" shows the real Face ID or Touch ID prompt, and success shows `status:Authenticated`;
   - on "Authenticate", a cancel shows `status:Cancelled` and a failed match (fail the prompt on purpose)
     `status:Failed`, each with no hang. "Authenticate" reports the biometric status, which tells these apart;
   - "Unlock" with the prompt succeeds and returns the value;
   - on "Unlock", a cancel and a failed match each show `status:AuthFailed`, with no hang. Secure storage folds
     every refused prompt into `AuthFailed`;
   - "Get (plain)", a get without the prompt, is refused as `AuthFailed` and no value leaks;
   - "Delete" removes the secret; record what "Unlock" reports afterwards.

   If you can remove your enrolled biometrics, also tap "Set" with none
   enrolled: the status must be `Unavailable` and nothing is stored (issue #396). If it returns `Ok`
   instead, record exactly what you see. Do not do this if it means losing a biometric you need.
   Background: `requireAuth: true` means biometry on both shells, with no passcode fallback at the
   prompt; see `website/docs/migrating/auth-biometry.md`.
   *Evidence: a recording of each prompt outcome, and the status text the page shows for each,
   with any secret value blurred.*
3. **GPS.** Open the Geolocation page. Tap "Locate". Check that the location permission dialog appears,
   that a real fix comes back with plausible accuracy, and that a denial returns a status and no
   exception. "Check" reports the permission state without prompting. Location permission is also
   asked once: deny on the first prompt and record it, then allow location under
   Settings > BnHost > Location before the successful fix. If no dialog appears, reset it the same way
   as the camera's, by deleting both apps and building again.
   *Evidence: the dialog, the status, the accuracy figure. Blur or crop the coordinates.*
4. **Signing and provisioning.** Evidence is the build script's printout: the signed app's
   entitlements (`entitlements-head.txt`, which names the keychain group with its real prefix) and
   the signing type, free or paid. Note any capability that needed a specific entitlement.
5. **Thermal and background.** Background the app and return several times. Then launch `PerfProbe`
   by name, as below, and tap its "Click" button about once a second for five minutes; "Count: n"
   must keep up. Check there is no crash, that it resumes cleanly each time, and that
   CPU does not run away.
   *Evidence: Xcode's debug gauges or the Battery settings screen, plus a note of the phone's
   temperature state if it throttled.*

   ```sh
   xcrun devicectl device process launch --device <id> --terminate-existing \
     --environment-variables '{"BN_LAUNCH_COMPONENT":"PerfProbe"}' <head-bundle>
   ```

### Frame parity, if time remains

The layout pages must place things identically to the simulator. Open the Layout, Scroll and
Image pages on the phone (menu buttons, or launch names `BnLayoutDemo`, `BnScrollDemo` and
`BnImageDemo`) and compare each to its reference in
[`docs/assets/ios-device-kit/`](assets/ios-device-kit/): `layout.png`, `scroll.png`, `image.png`.
The references are 1206 × 2622 pixels, a 402 × 874-point screen at 3x. The pages fill the screen, so
on a phone of another size a column stretches or more rows come into view; that alone is not a
difference. Compare in points what the screen size does not change: the order of the elements, their
padding and gaps, the size of an element the page sizes itself, and its alignment to the edges. A
difference there is a real bug (a device-SDK Yoga build difference, a measurement path, or a
point-versus-pixel error). Note your phone's model, since its screen size decides what may differ.
*Evidence: one screenshot per page, taken the same way as the reference, with a note of any
difference.*

### Q1, the quiet Release build

The collector answers this in session 2 (its `q1` kind); the early check above runs the same `q1`
once. If you have time in session 1 and want to look yourself, see section 8 of
`website/docs/shells/ios.md` for how to see `Debug` and `Verbose`.

## Session 2 (90 minutes): the perf pass

Needs both sides installed (see above), `facts.txt` with
`charging: charging`, and the phone on a charger and unlocked. Set Auto-Lock to Never for the session (Settings > Display & Brightness >
Auto-Lock), since a locked phone ends a capture, and set it back afterwards. Do not use the phone
between prompts. The collector prompts for the device facts once if you do not pass a facts file.

```sh
pwsh scripts/perf/interleave.ps1 -Platform ios-device -Phases q1,boot,click -Runs 20 -Clicks 10 \
  -Device <id> -Out perf-ios-device \
  -HeadMeta artifacts/ios-device/head-meta.json -BaseMeta artifacts/ios-device/v015-meta.json \
  -FactsFile facts.txt
```

If you used `--bundle-id` for either side in the build, pass the same value as `-HeadBundle` or
`-BaseBundle`. The baseline id must end in `.v015`. Without them the collector uses the two default ids.

`-FactsFile` is the form from session 1. The command alternates the two sides one run at a time:
`q1` per side, 21 boots per side with run 0 as warm-up, and click blocks 0 to 3 of 10 taps each,
block 0 being the warm-up. Each side's `q1` asks you to tap `Click` three times and press Enter.
During a `click` block the script asks you to tap `Click` ten times, one tap at a time, slowly
enough that `Count: n` updates before the next tap.

A stray or missed tap refuses the block, and so does a tap whose frame did not arrive; the script asks
for the same block again at once: tap it again when asked. The collector's message names a rerun command; do not run it yourself, since the
script is already asking for the block again. After two refused retries of one block it stops. Whenever it stops, fix the
cause, then run the same command again with `-Resume` added at the end:

```sh
pwsh scripts/perf/interleave.ps1 ... same arguments as above ... -Resume
```

The script prints that command in full as its last line. `-Resume` keeps every boot and click run
already collected and carries on with the rest; `q1` runs again. If `q1` itself failed on one side, the
script still runs the other side's `q1` before it stops. Send each `q1` message with the bundle, then
collect the rest without it: the script then prints the same command
with `-Phases boot,click -Resume`, and that is the one to run. The printed line repeats your
`-Device` value, so leave it out of the failure message you send. `-Resume` continues only the build
that collected the runs already there: if you rebuild a side from another commit or other uncommitted
changes to tracked files to fix the cause, its meta.json names another build, the script refuses to
start, and you collect into a fresh folder instead, with a new `-Out`. A rebuild of the same commit with
no changes, or with the same changes, counts as the same build, and so does one that differs only in
files git does not track: `git add` a new file first. After a resume the first run of
each side has no fresh warm-up; that biases one run in 20 at most a little, and needs nothing from you.

When it finishes, from the repository root:

```sh
dotnet run --project tools/BlazorNative.PerfReport -- --input perf-ios-device --out perf-ios-device-report --min-runs 20
```

It must exit 0, with 30 click samples per side. If it refuses, send the folder and the message as
they are. The full collector contract is in `scripts/perf/README.md`, under "iPhone collector".

## Redaction rules

Nothing private from your phone goes into a public place: no GPS coordinates, faces, fingerprints,
secret values, device name or UDID, and no team id, profile, certificate or Apple ID.

- The collector redacts the device name, the UDID, the `<id>` you pass as `-Device` and the phone's
  `coredevice.local` hostnames in everything it writes in `perf-ios-device/`, and refuses to write a
  file that still holds one. That folder is safe to send as it is.
  Do not put a device name, UDID or team id in `-FactsFile`, `-Sdk` or `-Commit`.
- Recordings and screenshots are never committed. The owner's record carries redacted stills and log
  extracts only. Blur coordinates, secret values and anything that shows your home, your face or
  your name before you send them.
- The build log (`*-build.log`) names the signing identity, so it does not go in the bundle.

## How to send the bundle

Send it privately to the owner. Never attach it to a public issue or pull request. Contents:

- the session form: device facts and a PASS, FAIL or caveat for each of the five items, with its
  evidence;
- the recordings and screenshots, unedited except for the blurring above;
- `entitlements-head.txt`, `entitlements-v015.txt`, `head-meta.json` and `v015-meta.json`;
- the `perf-ios-device-check/` folder from session 1's early check, and the `perf-ios-device/` folder
  and the PerfReport output from session 2;
- the message of every script failure you hit, as printed.

The owner passes the bundle to the agent that writes the record.

## Landmines

- **The simulator hides the Secure Enclave.** A "worked in CI" for biometrics or auth-bound storage
  proves nothing until the device confirms it.
- **`errSecMissingEntitlement` (-34018)** on any secure-storage call means the keychain group has no
  resolved prefix. Check `entitlements-head.txt`, not the Swift code.
- **A simulator slice on a device** is a silent failure. `build.sh check-archive <path>` tells them
  apart, because `lipo` prints `arm64` for both.
- **The perf marks need `OS_ACTIVITY_DT_MODE` on a device.** It stands the stderr pump aside, so the
  app's stderr reaches the console, and the app then writes each mark there. The collector sets it.
  Other `Debug` and `Verbose` lines are a different matter: the console mirror drops them unless
  Debug is enabled for `io.blazornative`, which a phone offers no way to do. Section 8 of
  `website/docs/shells/ios.md` has the details. Corrected on 2026-12-06 and again on 2026-12-07: this
  kit first said the variable alone carried every Debug record, which a simulator run disproved
  (phase 19.7, finding 22), and then sent you a logging profile, which Apple documents for macOS only (finding 24).
- **Yoga is pinned and drift-tested.** Do not bump it while rebuilding for the device SDK.
- **Do not commit signing material.** Team id, profile and certificate stay local.
- **fd 2 is process-global.** If you add a crash reporter that claims stderr, the last writer wins
  and decides whose output survives.
