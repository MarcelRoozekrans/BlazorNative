# Perf measurement scripts

`tools/BlazorNative.PerfReport` turns device logs holding `BNPERF` marks into `samples.csv` and
`summary.md`. It compares two sides, HEAD and the `v0.15.0` baseline. Phase 19.3's perf report is
built on its output.

## CLI

```
dotnet run --project tools/BlazorNative.PerfReport -- --input <dir> --out <dir> --min-runs 20
```

`--min-runs` defaults to 20. Once the arguments parse, an invocation first deletes `samples.csv` and
`summary.md` from `--out`, so an earlier invocation's files never survive it. An argument error (an
unknown argument, one without its value, a bad `--min-runs`, a missing `--input` or `--out`) exits 2
before that and leaves `--out` as it was. Exit codes:

| Code | Meaning |
|---|---|
| 0 | Success. |
| 1 | The data fails the run: a clock order violation, more than 5% of samples dropped, fewer samples than `--min-runs`, a malformed `BNPERF` line or a duplicate ruler, or a side with no logs. The files are still written, for debugging: a malformed file adds no samples, and every other file is still read. |
| 2 | Wrong invocation or input layout: a missing argument, a missing `meta.json`, a `.log` file not named `<kind>-<run>.log` or whose run number does not fit a 32-bit integer, a side directory name or a `meta.json` value with a comma, pipe, double quote or newline, or a `meta.json` whose root is not an object. No files are written. |

## Input layout

```
<input>/
  <side>/               one directory per side; its name becomes the `side` column
    meta.json           { "sdk": "10.0.100", "commit": "abc1234" }
    boot-<run>.log      one cold boot per file
    click-<run>.log     many serial clicks per file
```

The side directory's name, `sdk` and `commit` are non-empty strings without commas, pipes, double quotes or newlines:
both outputs write them unquoted. `<run>` is a number;
run 0 is warm-up. Two files with the same kind and run number (`boot-1.log` and `boot-01.log`) are an error, exit 2. A kind (`boot` or `click`) present for one side must be present for every side.

## Mark lines

A mark is `BNPERF <point> seq=<n> t=<ns>`, plus `id=<handlerId>` on `dispatch.enter` and
`dispatch.handler`, and on `dispatch.post` too: the id is required on all three dispatch points, and a
post without one is a malformed mark. The parser finds `BNPERF ` anywhere in a
line, so a logcat or os_log prefix is fine, and ignores every line without it. A line with the marker
that is not well formed fails the run, naming file and line. Points: `boot.start`, `boot.content`,
`dispatch.post`, `dispatch.enter`, `dispatch.handler`, `frame.recv`, `frame.applied`.

Boot logs may also hold Android's `Fully drawn <activity>: +<n>ms` line (`+1s234ms` and
`+1m2s3ms` parse too) and `TotalTime: <n>`.

## Pairing

Log position across points means nothing. On a device the .NET marks (`dispatch.enter`,
`dispatch.handler`) reach the log late: they go through the `BnPerfMarks` writer thread, then
`BnLog`'s queue, then stderr and the stderr pump. The shell marks are logged directly. So a .NET line
can land after the frame lines of its own click, or after the next click's post. Within ONE point, log
order is emit order, because each point has one writer. The parser therefore splits a click log's marks
by point, keeps each point's log order, and pairs by order and id:

- The k-th `dispatch.post` has an id X. It takes the next unused `dispatch.enter` with id X, and that
  enter takes the next unused `dispatch.handler` with id X, in per-point order filtered by X. If either
  is missing, the sample is dropped.
- When two of those points have unequal counts for an id, a mark is missing, and order alone would hand
  every later click its neighbour's marks. Then at most the difference in counts is skipped: a post or
  enter whose next partner is stamped at or after the next mark of its own point (of any id) has lost
  its partner, and a partner stamped before the current post or enter belongs to one that was lost.
  With equal counts nothing is skipped.
- The click's frame is the one `frame.recv` with `handler.t <= recv.t < next post's t`. The last click
  has no upper bound. Zero or several such marks drop the sample. Its `frame.applied` is the first applied
  mark with `recv.t <= applied.t`, below both the next recv's t and the next post's t (the last click
  has neither bound). The next post is a bound because the clicks are serial: both measurement tests
  wait until the click's frame shows the new counter before the next click, so its `frame.applied` is
  stamped before the next `dispatch.post`. A frame with no such mark, as when its batch threw, drops
  that one sample. An applied mark is never taken from another recv's frame, nor from the next click's frame when its recv line
  was lost, and unequal numbers of `frame.recv` and `frame.applied` marks are not an error.
- In a boot log the first `boot.start` and the first `boot.content` are paired.

The triple is chosen by order and id, not by timestamp, so the clock check below still tests the
shared clock. The resync looks at timestamps only for as many occurrences as marks are missing, so a
real clock offset still fails every other click.

## Checks

- Every sample, warm-up included, must satisfy `dispatch.post <= dispatch.enter <= dispatch.handler`.
  One violation fails the run: it means the shell and .NET are not
  reading the same clock.
- Per side and metric (run 0 not counted), more than 5% dropped fails the run. Exactly 5% passes.
- `--min-runs` counts samples per side per metric, not run files. A side with fewer than `--min-runs`
  samples of `boot`, of `dispatch` (and so of every click metric), or of a ruler fails the run. Drops
  count against it.
- At most one `Fully drawn` and one `TotalTime` per boot log; more is an error naming the file. Once any
  boot log of a side with run above 0 has a ruler (warm-up alone does not count), a boot log with run above 0 and no such line is a dropped sample for
  that metric. Both sides must report the same rulers; neither side reporting them, as on iOS, is fine.
- `boot.content` must not precede `boot.start`.

## samples.csv

Columns, exactly: `side,sdk,commit,metric,part,run,value_ms`. Invariant culture, `.` decimal point,
no quoting. Run 0 rows are included, with `run=0`: it is warm-up, and every consumer must exclude it. `value_ms` has up to six decimals.

| metric | definition | parts |
|---|---|---|
| `boot` | `boot.content - boot.start` | `total` |
| `boot_fully_drawn` | Android `Fully drawn` line, in ms | `total` |
| `boot_total_time` | Android `TotalTime`, in ms | `total` |
| `dispatch` | `dispatch.handler - dispatch.post` | `total`, plus `lane` (`enter - post`) and `dotnet` (`handler - enter`) |
| `frame_apply` | `frame.applied - frame.recv` for the click's frame | `total` |
| `click_to_content` | `frame.applied - dispatch.post` | `total` |

`part` is `total` for every row without a split, so the column is never empty and a group-by on
`(side, metric, part)` needs no special case. `dispatch` has three part values: `total` is the sum of
`lane` and `dotnet`.

## summary.md

Lists each side's `sdk` and `commit`, then n, median, Q1, Q3 and IQR per side, metric and part, in
milliseconds with three decimals. Run 0 is excluded. Quartiles use linear interpolation, numpy's
default: for `[1,2,3,4,100]` the median is 3, Q1 2, Q3 4 and the IQR 2. A `Per process` section
follows: the number of processes per side and kind (each `<kind>-<run>.log` is one process, run 0
excluded, counted whether or not any of its samples paired), and for every click metric one median per run file, so a slow mode confined to some
processes is visible instead of averaged away. A last section lists the dropped samples per side and why.

## Collectors

Both collectors dot-source `scripts/perf/perf-common.ps1` from their own directory. It holds the pure
functions they share: the mark counts, `Test-Q1Verbose`, `Test-ClickLogComplete`, `Test-SideId`,
`Test-MetaValue`, the run list and path rules, `Get-SideWriteError`, `Invoke-BoundedProcess`, through which
every adb, xcrun and xcodebuild call runs with one deadline for its exit and both output pipes, and
`Select-RunningAppJobs`, which `interleave.ps1` uses.
`tests/BlazorNative.Runtime.Tests/PerfCollectorTests.cs` feeds each detector a passing input and planted
violations, through `BoundedScript`, in the required .NET lane.

`scripts/perf/android-collect.ps1` writes the layout above from an Android device or emulator, one kind per
call: `boot`, `click` or `q1`. It needs pwsh 7 (it uses the .NET Core APIs `ProcessStartInfo.ArgumentList` and `Process.Kill` with a process tree), adb on PATH, and a device that
accepts `logcat -G 16M`. `boot` and `click` require `-Sdk` and `-Commit` and write `meta.json` from them.
Each must be non-empty, with no commas, pipes, double quotes or newlines. Runs are numbered 0 to `-Runs`, run 0
being warm-up. A rerun after a failed collection must delete `<Out>/<Side>` first, or pass `-Force`. `-Force` deletes the side directory's existing `<kind>-<n>.log` files for the kind being collected, and nothing else, before writing, so no run above the new `-Runs` survives from an earlier collection. `-Runs` must be at least 1. `-Run <k>` collects exactly run `k` and ignores `-Runs`, so `perf.yml` can alternate the two sides one run at a time; with `-Force` it replaces only that run's file. Under `-Force` the logs a call replaces are deleted before `meta.json` is rewritten, so a collection that fails cannot leave another build's log under the new label. Before anything is written, every requested run's log must be absent unless `-Force` is passed, and when any `<kind>-<n>.log` of either kind will remain in the side directory, its `meta.json` must already name the same `-Sdk` and `-Commit`, so a call cannot relabel samples it did not collect. Failures go to stderr with exit 1. Every
adb call has a deadline, and any timeout or failed assertion exits 1. `q1` evidence goes to
`<Out>/q1-<side>-default.txt`, `-default-click.txt` and `-verbose.txt`, outside the side directory. Android's
`q1` is: a default launch, asserting no `BNPERF` line and no V, D or I line from a `BlazorNative*` tag, with
a control that the launch's `Fully drawn` line, for the selected package and activity, parsed as a logcat line of its own; then `PerfMeasurementTest`
for `-Q1Clicks` clicks (default 3) with `perfLevel=default`, through the click kind's `am instrument` and
logcat, asserting no `BNPERF` line and the same tag check, with the androidTest sources' own tags
(`BlazorNative.Test`, `BlazorNativeTest`) excluded and a control that the test's `Displayed` line parsed;
then a Verbose launch asserting the four boot marks. The app and its test package are force-stopped
afterwards, also when a step failed.

`scripts/perf/ios-collect.ps1` is the simulator counterpart, with the same layout, the same `-Sdk` and
`-Commit` rules, run numbering, refusal to overwrite (delete `<Out>/<Side>` or pass `-Force`), and
exit 1 on every failure. It needs pwsh 7, macOS with Xcode, and a booted simulator, and every `xcrun`
and `xcodebuild` call has a deadline. It enables debug persistence for the `io.blazornative` subsystem
and reads `log show --debug` over a window that starts before each run's launch; q1's default-level reads
add `--info`. Every launch passes `--terminate-running-process`.

- `boot` terminates the app and cold-launches it with `simctl launch`, passing
  `SIMCTL_CHILD_BN_LAUNCH_COMPONENT=PerfProbe` and `SIMCTL_CHILD_BN_LOG_LEVEL=Verbose`. The shell reads
  `BN_LAUNCH_COMPONENT` like `BN_LOG_LEVEL` (see `BnDeepLink.resolveLaunchComponent`), so no URL and no
  `Open in` sheet is involved. `blazornative://perf` still opens PerfProbe for manual runs.
- `click` runs `xcodebuild test-without-building -only-testing:BnHostTests/BnPerfMeasurementTests` with
  `TEST_RUNNER_PERF_CLICKS`, `TEST_RUNNER_PERF_LEVEL=Verbose` and `TEST_RUNNER_BN_LOG_LEVEL=Verbose`, needs `-DerivedData` from a
  build-for-testing, and waits for every click's `dispatch.post`, `dispatch.enter` and `dispatch.handler` before dumping.
  The PR lane skips that class. Its log is not the subsystem alone. .NET's Console is NSLog on iOS, and
  under XCTest no stderr pump runs on either side: both shells install it in
  `HostViewController.viewDidLoad` after the XCTest guard. So the .NET marks reach the unified log only as
  the app's own NSLog records, outside the subsystem. The click predicate takes the subsystem's `Perf`
  category for the shell marks and the app's non-subsystem records carrying `BNPERF ` for the .NET marks.
  It excludes the subsystem's `native` category, where a running pump relays NSLog's stderr copy, as it does
  in the boot and q1 launches. Each dispatch point must appear exactly once per click, or the run fails; a
  failed wait writes every `BNPERF` record of the window, with its subsystem and category, to
  `<Out>/click-diag-<side>-<run>.txt`.
- `q1` launches PerfProbe the same way and reads the whole launched process, not only the subsystem. It
  removes `SIMCTL_CHILD_BN_LOG_LEVEL` and `TEST_RUNNER_BN_LOG_LEVEL` from the child's environment at the default
  level, so a level set in the caller's environment cannot reach the default-level runs. It
  asserts no `BNPERF` line, no debug or info line from the subsystem, and no .NET line below Warn at the
  default level, with a control that the launched process logged. The .NET lines carry no level in the
  unified log: NSLog records them as the app's Default records and the stderr pump relays them as Default
  records of category `native`, so a record whose text holds `[BN|I|`, `[BN|D|` or `[BN|V|` is the
  violation. It then runs the measurement class for `-Q1Clicks` clicks (default 3) at the default level,
  reads the window with the click kind's predicate and asserts no `BNPERF` line, and reads the test host's
  whole window, `<Out>/q1-<side>-default-click-host.txt`, and asserts no `BNPERF` line and no .NET line below Warn there, with a
  control that it holds the host's records. Last, it asserts all four boot marks at Verbose. That the
  dispatch marks are present at Verbose is the click kind's exactly-once check. The q1 kind needs
  `-DerivedData` too.

`BN_LOG_LEVEL` takes the name `Verbose`, not a digit: `BnLogLevel.fromName` reads names only.

### Side and app id

Each side is installed under its own app id, so both stay installed on one device and runs alternate
without a reinstall. The backport branch adds the `.v015` suffix:

| `-Side` | Android `-Package` | iOS `-Bundle` |
|---|---|---|
| `head` | `io.blazornative.shell` (the default) | `io.blazornative.bnhost` (the default) |
| `v015` | `io.blazornative.shell.v015` | `io.blazornative.bnhost.v015` |

Both collectors refuse a mismatch with exit 1 before they create any directory: `-Side v015` with an id
that does not end in `.v015`, or `-Side head` with one that does (`Test-SideId`). The defaults are HEAD's
ids, so a `v015` run must pass its id explicitly; without the check it would silently measure HEAD's app.

### Interleaving and load

`scripts/perf/interleave.ps1` drives one collector for both sides, alternating which side goes first per
run or block, and stops the other side's app before every call. Once both sides are read, it stops both
apps at the end, also when a collection failed; a failure stopping one does not skip the other, and the
collection's error is the one reported. Click blocks are 5 clicks by default
(`-Clicks`), and there are `ceil(Runs / Clicks) + 1` blocks after the warm-up block 0, so `runs=20` gives
25 samples per side from 5 measured processes. Before every collector call it appends one line to
`<Out>/load.txt`: the UTC time, side, kind, run, and the host's load average, `/proc/loadavg` on Linux and
`sysctl -n vm.loadavg` on macOS. Windows has no load average, and none is made up from CPU use, so a Windows
host writes `load=unavailable: no load average on Windows`. Any other `unavailable` reason is collapsed to one
line of at most 200 characters, so every entry stays one line. The parser ignores files at the root of `<Out>`.

### iPhone collector

`scripts/perf/ios-device-collect.ps1` collects the same layout from a real iPhone, over
`xcrun devicectl device process launch --console`, or from a simulator for a dry run with
`-Transport simulator`. The simulator transport launches with `xcrun simctl launch
--terminate-running-process --stdout=<file> --stderr=<file>`, which returns once it prints
`<bundle>: <pid>`, and then tails the two files. They go in `<Out>/.bn-sim-console-<guid>`, a dot-folder of
the run's `-Out` folder that the stop removes. They do not go under the host's temp folder: on macOS that is the
per-user `/var/folders/.../T`, and there simctl returned a pid but created neither file, so the capture read
nothing (finding 23, CI runs 47695184957 and 47703058206). A launch whose two files are both still missing
after 30 s fails with `simctl wrote no --stdout/--stderr file under .bn-sim-console-<guid> in the run's -Out folder ...`,
and the app is stopped. The message names the folder by its leaf only, so no host path reaches a log. A
folder left behind by a killed collector would read to PerfReport as a side without `meta.json`, a failure that
names it, so the next simulator capture into the same `-Out` folder removes every such folder before it makes
its own: one collector at a time writes there. A killed run that is never resumed leaves it; delete it. simctl creates them and may replace a file already at
the path, so none is created beforehand, and a tail waits for a missing file and rereads a file cut shorter.
It also reopens a path whose file's length lies outside what the open handle could have reached by appending.
That is a heuristic on lengths, not a test of identity: a replacement of the same length is missed until it
grows, and is then read from its start, and one that never grows is never read. No simctl client stays
attached: in the CI dry run every simctl call hung after a capture through `simctl launch --console-pty`. With nothing attached, the app's
end is its pid leaving the launchd job list, once that pid has been seen there; a crash then fails the run as
`the app, pid <n>, exited before ...`, exit 1, and is not retried as a refused block. Each launchd poll is
bounded by what is left of the wait, and a poll that fails or times out is treated as unknown: the wait goes
on to its own deadline. That poll takes no `ps` snapshot, since its error is dropped. simctl answers slowly
while a Verbose app floods the log: CI run 47674339222 measured `launchctl list` at 14 s and `simctl
terminate` at 26 s, against 1 s each after a plain launch. So on a simulator every simctl call is bounded at
90 s and every wait that polls through one, the stop's confirmation and the boot and q1 marks, at 180 s.
The click marks wait 180 s or 10 s per click, whichever is longer, so 300 s for `-Clicks 30`; on a
device the same rule starts from 120 s. The stop's confirmation polls as the waits do: each simulator
poll is bounded by the grace left, at most 90 s and at least 1 s, takes no `ps` snapshot, and a poll that fails is unknown, so a slow or failed
poll cannot end the stop early or carry it far past its 180 s; a stop whose last poll failed says what that
poll said. A device keeps its bounds. `Get-TransportBounds` names them all. A `simctl` or
`devicectl` call that times out appends the matching `ps` lines, for simctl, devicectl, the app and
CoreSimulator, to its error, each cut to pid, ppid, state, elapsed time and a name from a fixed list (xcrun,
simctl, devicectl, BnHost, launchd_sim, CoreSimulatorService) or `<other>`, so no text of the command, such as
a home directory with or without spaces or another simulator's UDID, is printed. A failed q1 prints each
violation as one redacted line on stderr, `ios-device-collect: q1: <violation>`, with its own line breaks
shown as ` | `. It needs pwsh 7, a Mac with Xcode 15 or later, and for the device transport an
iPhone paired with the Mac that has the side's app installed under its own bundle id (see Side and app
id). Its `-Sdk`, `-Commit`, run numbering and `-Force` rules are the other collectors', and `-Side v015`
needs a bundle id ending in `.v015`. Every `xcrun` call has a deadline. The collectors run xcrun through
`Get-XcrunCommand` in `perf-common.ps1`: `BN_PERF_XCRUN`, a JSON array of an executable and its leading
arguments, replaces it, and PerfCollectorTests use it to run a fake through pwsh on every OS.

The device transport's first run is session 1. The shapes of the JSON that `devicectl device info
details`, `info apps` and `info processes` write, the flag format, and the console's mirror line format
are taken from Xcode's help and from what `OS_ACTIVITY_DT_MODE` is documented to do. None of it has run
against an iPhone yet, so none of it is proven until session 1 has run it.

Kinds, one per call:

- `boot` launches PerfProbe at Verbose and waits 60 s, 180 s on a simulator, for exactly one `boot.start` and
  one `boot.content`.
- `click` launches PerfProbe at Verbose and asks the operator to tap `Click` `-Clicks` times. The wait ends
  once every dispatch mark and the last click's `frame.applied` have arrived, then a 5 s quiet window drains
  the late .NET marks. That window is bounded at 30 s and best-effort: a console that never goes quiet ends it
  at 30 s, by when the accepted taps' marks have had 30 s to arrive and a later tap has shown at least its
  `dispatch.post`. Any surplus or missing mark refuses the block, and so does a click without the frame
  PerfReport pairs with it: exactly one `frame.recv` after its `dispatch.handler` and before the next click's
  `dispatch.post`, and a `frame.applied` for it. PerfReport would drop that click's sample, and its 5% limit is
  over all of a side's measured clicks, 30 in session 2, so a second drop anywhere in a side would fail the
  report after the session. Nothing is truncated or paired.
- `q1` launches at the default level, with `-Q1Clicks` taps (default 3, `0` skips the prompt) and a 20 s
  quiet window within 60 s, which is enforced: the quietness is the measurement, so a console that never goes
  quiet is a violation. It asserts the console holds no `BNPERF` line and no .NET line below Warn, with two
  controls: that the app ran, and that the console held at least one line from the app, so an empty capture
  cannot pass as quiet. On a device the console also holds `devicectl`'s own lines, so there only a line with
  the `os_log` mirror's `<process>[<pid>:<tid>]` counts, the prefix of every mirror line the simulator dry runs
  measured; on a simulator any line counts. Then it launches at Verbose and asserts all four boot marks.

Launch environment: `boot` and `click` pass `OS_ACTIVITY_DT_MODE=YES`, `BN_LOG_LEVEL=Verbose` (the name,
never a digit) and `BN_LAUNCH_COMPONENT=PerfProbe`. Under `OS_ACTIVITY_DT_MODE` the stderr pump stands aside
and the shell's `BnPerfMark` writes each mark straight to fd 2, one `BNPERF ...` line per write, and no
`os_log` record, so the console carries exactly one copy (phase 19.7, finding 24). The `os_log` mirror that
the variable also turns on drops a debug-level record unless debug is enabled for `io.blazornative`
(finding 22), and a phone offers no way to enable it. Both sides write their marks this way: HEAD from
phase 19.7, v0.15.0 from the third 19.7 commit on `perf/v0.15.0-marks`. The collector sets nothing up on
the target. A `q1` whose Verbose launch shows no mark at all adds a violation that names the likely cause: an
app built before the fd-2 write when .NET Debug or Verbose lines did arrive, the launch environment when
they did not. The default-level `q1` launch leaves `BN_LOG_LEVEL` out entirely. On the
simulator transport the variables go in as `SIMCTL_CHILD_` ones.

Output is the layout above, `<Out>/<side>/boot-<n>.log`, `click-<n>.log` and `meta.json`, plus two files at the
root of `<Out>`, which the parser ignores: `q1-<side>-default.txt` and `q1-<side>-verbose.txt`, and `device.txt`.
`device.txt` records the model, iOS version, signing and charging state, typed in once at the first call or read
from `-FactsFile`.

Redaction: the collector reads the device's name and UDID before it writes anything, and on a device also
the CoreDevice identifier and the `coredevice.local` hostnames from `devicectl device info details`; the
`-Device` value counts too. Every file it writes has all of them replaced by placeholders, `<device-name>`,
`<udid>` and `<device>`. A file that still holds one is refused, not written, and the collector's error
messages are redacted too, as is a failed stop that `interleave.ps1` reports. The match is literal; the
name is case-sensitive and the rest are not. An empty or one-character name or UDID throws, and an alias
that short is ignored. A device fact that redaction would change, such as `model: iPhone 15` on a phone
named `iPhone`, is refused, naming the rename under Settings > General > About > Name. So is a file in which
redaction would change a `BNPERF` mark, from `BNPERF` to the end of its line: a phone named like a mark's
token, such as `boot` or `seq`, or a `-Device` alias found in a `t=` value, would leave a mark PerfReport
cannot read. Do not put a device name, UDID or team id in `-Sdk`, `-Commit` or `-FactsFile`.

Failures name what to do:

- `click capture: <reason>; seen N dispatch.post, ... marks for K clicks; rerun this block with -Run <n> -Force`:
  a tap was missed or doubled, or the last frame did not arrive; exit 3. Run alone, run that block again
  with the command shown. Under `interleave.ps1` do not: it asks for the block again itself.
- `click capture: click <k>: no frame.recv ...`, `... frame.recv marks ...` or `... no frame.applied for its
  frame.recv, so PerfReport would drop its sample; rerun this block with -Run <n> -Force`: every tap arrived,
  but one click's frame cannot be paired; exit 3, asked for again the same way.
- `the console capture ended with exit <code> before <what>`: the app or the capture died, and the last
  console lines follow. Check the device is unlocked and connected, then rerun.
- `<bundle> still running after terminate`: the app would not stop. Close it on the phone and rerun. On a
  simulator a `simctl terminate` that times out does not fail the stop by itself; the launchd job list
  afterwards decides, and the message quotes what terminate said.
- `pid matcher found no process for a running app`: a boot's marks arrived, but no process from
  `devicectl device info processes` lies under the app's install URL, so a stop could not be confirmed.
  Report it with the message; the matcher compares paths with `file://`, `/private` and percent-encoding
  removed.
- `refusing to write <path>: it still holds the device name or UDID after redaction`: nothing was written
  for that file; report it as a bug.
- `refusing to write <path>: redaction changed a BNPERF mark`: the phone's name or another identifier occurs
  in a mark. Rename the phone, or pass its CoreDevice identifier as `-Device`, then collect the run again.

Session 2 command, which interleaves both sides on one iPhone:

```
interleave.ps1 -Platform ios-device -Phases q1,boot,click -Runs 20 -Clicks 10
```

`-Device`, `-Out`, `-HeadMeta` and `-BaseMeta` are required as for the other platforms.

`interleave.ps1 -Platform ios-device -Device <id>` takes `-Transport device` (the default) or `simulator`,
`-HeadBundle` and `-BaseBundle` (defaulting to the two bundle ids above, with `Test-SideId`'s `.v015` rule
applied), `-Q1Clicks` and `-FactsFile`, and forwards them. That gives 21 boots per side, run 0 the warm-up,
and click blocks 0 to 3 of 10 taps each, so `PerfReport` gets 30 click samples per side against
`--min-runs 20`. Before every collector call it stops the other side's app with the collector's own
`Stop-App`, which reads the running pids again after terminating and throws while the app is still
listed, and a failed stop ends the run naming the side. On a device that check is only as good as the pid
matcher, so every boot run first requires the matcher to find the app it just launched.

A refused `click` block on `ios-device`, a stray, missed or doubled tap or a tap timeout, makes the collector
exit 3, and only that exit is asked for again in place: the same block with `-Force`, up to two more times.
interleave asks for the block itself, so the operator does not run the collector's printed rerun command. Any
other failure, such as a run log that already exists, a capture that died or a `devicectl` error, exits 1
and is not retried. Such a failure, or a third refusal, stops the script, which prints the command that
continues: the same command with `-Resume` added. `-Resume` skips each boot or click run whose
`<kind>-<n>.log` is already in `<Out>/<side>` and keeps the alternation for the rest. A failed run wrote no
log: the collector writes each boot or click log to a `.tmp` and moves it into place only after the run has
ended well, the app's stop included, so a run is either collected whole or collected again. A skipped run
never reaches the collector, which is where a side's `meta.json` is compared with `-Sdk` and `-Commit`, so
`-Resume` first compares each side's `meta.json` in `<Out>` with `-HeadMeta` and `-BaseMeta` and refuses to
start when one names another build, such as a side rebuilt and reinstalled during the recovery: collect that
build into a fresh `-Out`. `scripts/ios-device/build.sh` writes `commit` as the tree's 12-character short SHA,
and when tracked files differ from `HEAD` as `<sha>-dirty-<8 hex>`, the hex from the git tree id of the
tracked files' content, which git's diff settings cannot change. So a rebuild from other uncommitted
changes of the same commit names another build, and a rebuild of the same commit and content the same
one. Files git does not track are not in the label, since the baseline worktree does not ignore every file
the build writes there; `git add` a new source file before building. A side's run logs with no `meta.json`
beside them are refused the same way, since
nothing shows which build wrote them. `q1` writes no run log, so it runs again; when `q1`'s collector itself
failed, the other side's `q1` still runs before the script stops, so each side has its `q1`, and the printed
command drops `q1` from `-Phases`, since it would fail first again. A failure before `q1`'s
collector ran, such as stopping the other side's app, keeps `q1`. The printed command
repeats the `-Device` value as typed.

After a resume the first run of each side has no warm-up of its own before it. The bias is small: each
boot is a cold launch whatever came before, the few minutes before a resume rarely let the phone's
caches go cold, and one run among 20 moves a side's median little. A resume does
not add a discarded launch.

## Phone run

`scripts/perf/phone-run.ps1` is the one-command pass for a real Android phone. It downloads the arm64 APKs
a `perf.yml` run built for both sides, installs them, runs `interleave.ps1` (`q1,boot,click`, 30 runs) and
PerfReport, and writes `device.txt`. The session that prepared it never touches the phone: the owner runs it.

The wrapper's device steps, steps 3 to 7 in `phone-run.ps1`, have never run against a phone: device selection and the `arm64-v8a` check, the uninstall, install and battery whitelist, the `interleave.ps1` call, PerfReport and `device.txt`. Task 4's dry run stopped at `PHONE RUN FAILED: no device attached`, and the 19.3 phone passes ran `interleave.ps1` directly, outside the wrapper. Tracked in #754. Treat the first pass through it as the proof, and fix whatever breaks.

### Prerequisites

- pwsh 7, `adb` on PATH, `gh` logged in (`gh auth status`), the .NET SDK 11.
- A clone checked out at the run's head commit (the run's `head_sha`), so PerfReport and the scripts match
  the APKs.
- The id of a `perf.yml` run whose `build-android-arm64 head` and `build-android-arm64 v015` jobs passed.

### Phone setup

1. Developer options on, USB debugging on, and the RSA prompt accepted for this PC.
2. Stay awake while charging on.
3. Screen unlocked, on charge, and nothing else running.

The wrapper is meant to take care of the rest on the phone, though this has not yet run on one (#754). It uninstalls earlier builds of the four packages
(`io.blazornative.shell`, `io.blazornative.shell.test`, `io.blazornative.shell.v015`,
`io.blazornative.shell.v015.test`) before it installs, because `adb install -r` fails across debug keys with
`INSTALL_FAILED_UPDATE_INCOMPATIBLE`. After the install it runs `adb shell dumpsys deviceidle whitelist +<package>`
for all four, which takes them out of battery optimisation, and fails if any call fails. You need not set
either by hand. The uninstall removes those apps' data from the phone.

The phone must report `arm64-v8a` in `ro.product.cpu.abilist`; the wrapper refuses one that does not.

### The command

```
pwsh scripts/perf/phone-run.ps1 -RunId <id>
```

Optional: `-Serial <adb serial>` when more than one device is attached (without it, two devices fail the
run), and `-Out <dir>` (default `./perf-phone-<id>`). The wrapper builds PerfReport first and refuses an
`-Out` that already exists and is not empty.

### Expected duration

The only phone timings are the owner's two 19.3 passes, which ran `interleave.ps1` directly with the `boot`
and `click` phases at `-Runs 20`, without q1 and outside the wrapper. In their `load.txt`
(`docs/plans/perf-data/2026-11-30-phase-19.3/phone/pass-*/load.txt`), the first boot line to the last
click-process line runs from 18:16:49 to 18:18:42 in pass 1 and from 18:22:12 to 18:24:06 in pass 2,
1 min 53 s and 1 min 54 s at 20 runs. That leaves out the last click process, which starts at that last line, and the
install. The emulator's figure: the Collect step of the `emulator` job in perf.yml run 45211320588 took
7 min 43 s at `runs=20` with all three phases. Expect the wrapper's 30 runs with q1 to take longer than the
owner's passes, plus the download, uninstall and installs. Record the real time from the first wrapper run.

### What to send back

The whole `<Out>` folder: `data/` (the logs and `load.txt`), `report/`, `apk/*/meta.json` and `device.txt`.

### Failures

The last line says which way it went: `PHONE RUN PASSED: <out>` or `PHONE RUN FAILED: <reason>`. The reason
names the step: a missing tool, the PerfReport build, a download or artifact check, the device (none attached,
several attached, no arm64-v8a), an uninstall, an install, the battery whitelist, `interleave.ps1` or PerfReport.
`PerfReport exited with N` means the gate failed, because the build is checked before any phone step.

A failed run leaves its `-Out` behind, and the wrapper refuses to start in a folder that is not empty
(`PHONE RUN FAILED: <out> exists; pass a new -Out or remove it`): a run is repeated whole, never spliced. Fix
the cause, then run again with a new `-Out` or after removing the old folder. Do not rerun with a weaker
check: no lower `-Runs`, no skipped phase and no edited `meta.json`. A gate failure (PerfReport exits 1) is a
result too: send the folder back as it is.

## Cost harness

`tests/BlazorNative.PerfBench` is phase 19.3's .NET cost harness for #12, #13 and #575. It runs on a host, not
on a device, and measures HEAD only.

```
dotnet run --project tests/BlazorNative.PerfBench -c Release -- --out <dir>
dotnet run --project tests/BlazorNative.PerfBench -c Release -- --count-scale
```

`--out <dir>` runs every case and writes `<dir>/bench.csv`, `<dir>/bench.md` and `<dir>/hop-samples.csv` (the #575 cases' per-repetition timings and pair order). `--count-scale` only counts
the realistic scale from the sample app and prints it; every full run does that count first. Run it in
Release on a quiet host. The exit codes, as the header of `Program.cs` documents them:

- 0: every case ran and every setup check passed.
- 1: a setup check failed. That case prints no numbers, and the others still run. A Debug build also exits 1.
- 2: bad arguments.
- 3: the whole bench passed its 10-minute deadline.
- 4: an unexpected error in a case or while writing the output. The output may be missing or partial.

`--count-scale` uses the same codes: 0 counted, 1 the count's setup check failed, 3 the deadline passed and
4 an unexpected error.
