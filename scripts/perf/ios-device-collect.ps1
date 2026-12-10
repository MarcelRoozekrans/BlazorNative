<#
.SYNOPSIS
  Phase 19.7 iPhone collector: captures the BNPERF marks from the app's console on a real iPhone, over
  `xcrun devicectl ... --console`, or on a simulator for the dry run, and writes the logs
  tools/BlazorNative.PerfReport reads.

.DESCRIPTION
  Layout written, the same as ios-collect.ps1's (scripts/perf/README.md defines it), plus device.txt:
    <Out>/<Side>/boot-<run>.log   one cold boot per file
    <Out>/<Side>/click-<run>.log  one block of -Clicks taps per file
    <Out>/<Side>/meta.json        { "sdk", "commit" }, written for boot and click from -Sdk and -Commit
    <Out>/q1-<Side>-default.txt   q1 evidence, kept out of the side directory
    <Out>/q1-<Side>-verbose.txt
    <Out>/device.txt              model, iOS version, signing and charging, typed in once (or -FactsFile)

  Run numbers are 0..Runs. Run 0 is warm-up. -Run <k> collects exactly run k instead, so interleave.ps1
  can alternate the two sides one run at a time. A file that exists is never overwritten without -Force. A boot
  or click log appears only once its run has ended well, the app's stop included, so a failed run leaves none.

  The transport seam. Start-ConsoleCapture launches the app with its console attached and returns at once:
    device     xcrun devicectl device process launch --device <d> --console --terminate-existing
               --environment-variables <json> <bundle>
    simulator  xcrun simctl launch --terminate-running-process --stdout=<file> --stderr=<file> <d> <bundle>,
               with the environment passed as SIMCTL_CHILD_ variables. It returns once it prints
               "<bundle>: <pid>", and the capture then tails the two host files. They sit in a dot-folder
               of the run's -Out folder, <Out>/.bn-sim-console-<guid>, which the stop removes, and not under
               the host's temp folder: on macOS that is the per-user /var/folders/.../T, where simctl created
               neither file in CI (finding 23). A launch whose two files are both still missing after the
               Files bound fails, naming the folder. simctl creates the files and may replace them, so a tail
               reopens a path whose length says it holds another file, a heuristic that misses a
               replacement of the same length until it grows. No simctl client stays
               attached: in the CI dry run every simctl call hung once a long-lived
               `simctl launch --console-pty` had run, while ios-collect.ps1, which never attaches one,
               works on the same runners.
  The marks' route. Under OS_ACTIVITY_DT_MODE the shell's BnPerfMark writes each mark straight to fd 2, one
  `BNPERF ...` line per write, and no os_log record (finding 24, the owner's ruling of 2026-12-07). The os_log
  copy could not be the route: it is a debug-level record, which the DT-mode mirror drops unless debug is
  enabled for the io.blazornative subsystem (finding 22), and a phone has no way to enable it; the logging
  profile tried first is macOS only. Both sides carry the write: HEAD from phase 19.7, v0.15.0 from the
  backport's third commit. The .NET marks and lines were fd-2 text already. So the collector sets nothing up
  on the target. A q1 whose Verbose launch shows no mark at all names the likely cause.
  Both streams feed one buffer that holds only whole lines; Wait-ConsoleCapture polls it, and
  Stop-ConsoleCapture ends the capture and stops the app with Stop-App: on a device the capture first, on a
  simulator the app first, then the tails. A simctl or devicectl call that times out appends a filtered,
  bounded `ps` snapshot to its error, so the failure explains itself. Every xcrun call resolves its command
  through perf-common.ps1's Get-XcrunCommand, which the tests point at a fake through BN_PERF_XCRUN. Everything
  after the captured console, the line split, the completion checks and the writes, is shared.

  The device side is unproven until session 1. Nothing here has run against a real iPhone: the shapes of
  the JSON that `devicectl device info details`, `info apps` and `info processes` write are taken from
  Xcode's devicectl help, and that `devicectl --console` carries the app's fd 2 from what was measured on an
  iPhone in September 2026, before the pump stood aside. Session 1 is their first run, and the kit says so.

  Kinds:
    boot   launch PerfProbe at Verbose, wait 60 s, 180 s on a simulator, for exactly one boot.start then one
           boot.content, write. Get-TransportBounds names every bound and says why the simulator's are longer.
    click  launch PerfProbe at Verbose, ask the operator to tap "Click" -Clicks times, wait for every
           dispatch mark and the last click's frame.applied (Test-DeviceClickComplete), then a 5 s quiet
           window that restarts on every new line, up to 30 s, a bounded drain whose expiry is not a failure.
           The final buffer must still hold exactly -Clicks of each dispatch point, and every click the frame
           PerfReport pairs with it (Complete-ClickCapture); a surplus or missing mark refuses the block with the
           rerun command. Nothing is truncated or paired.
    q1     a default-level launch (no BN_LOG_LEVEL at all), -Q1Clicks taps (0 skips the prompt), a 20 s
           quiet window within 60 s, whose expiry is a violation, then Test-Q1DefaultConsole and two controls,
           that the app was running and that the
           console held at least one line from the app, on a device a line with the os_log mirror's
           <process>[<pid>:<tid>] prefix and on a simulator any line; then a Verbose launch that must show boot.start, boot.content,
           frame.recv and frame.applied.

  Redaction. Before anything is written the collector reads the target's name and UDID: from
  `devicectl device info details` on a device, from `simctl list devices --json` on a simulator. On a
  device it also reads the CoreDevice identifier and the coredevice.local hostnames, and the -Device value
  counts too. Every file goes through Write-RedactedLines, which replaces all of them with placeholders and
  refuses to write a file that still holds one. Its first call records device.txt, from a prompt or
  -FactsFile, and refuses a fact that redaction would change, such as a model that starts with the name.

  Requirements: pwsh 7, macOS with Xcode 15 or later (devicectl), and for the device transport an iPhone
  paired with the Mac, with the side's app installed. The boot and click kinds require -Sdk and -Commit.
#>
[CmdletBinding()]
param(
    [ValidateSet('device', 'simulator')][string]$Transport,
    [string]$Device,
    [string]$Bundle = 'io.blazornative.bnhost',
    [ValidateSet('head', 'v015')][string]$Side,
    [ValidateSet('boot', 'click', 'q1')][string]$Kind,
    [string]$Out,
    [ValidateRange(-1, [int]::MaxValue)][int]$Run = -1,
    [ValidateRange(1, [int]::MaxValue)][int]$Runs = 20,
    [ValidateRange(1, [int]::MaxValue)][int]$Clicks = 10,
    [ValidateRange(0, [int]::MaxValue)][int]$Q1Clicks = 3,
    [string]$Sdk,
    [string]$Commit,
    [switch]$Force,
    [string]$FactsFile
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

$script:PerfComponent = 'PerfProbe'

. (Join-Path $PSScriptRoot 'perf-common.ps1')

# ── Pure functions: no device, testable by dot-sourcing ─────────────────────

# The t= values of one point's marks, parsed as PerfReport's MarkLine does: the tokens after
# `BNPERF <point>`, the one whose key is t, a non-negative integer. A mark without one is skipped here;
# PerfReport fails the run on it.
function Get-MarkTimes {
    param([string[]]$Lines, [string]$Point)
    $times = New-Object System.Collections.Generic.List[long]
    foreach ($l in @($Lines)) {
        $m = [regex]::Match($l, 'BNPERF ' + [regex]::Escape($Point) + ' (.*)$')
        if (-not $m.Success) { continue }
        foreach ($tok in $m.Groups[1].Value.Split(' ', [System.StringSplitOptions]::RemoveEmptyEntries)) {
            if ($tok.StartsWith('t=', [System.StringComparison]::Ordinal)) {
                $v = 0L
                if ([long]::TryParse($tok.Substring(2), [System.Globalization.NumberStyles]::None, [System.Globalization.CultureInfo]::InvariantCulture, [ref]$v)) { $times.Add($v) }
                break
            }
        }
    }
    return , $times.ToArray()
}

# A device click block is complete when every click's dispatch.post, dispatch.enter and dispatch.handler is
# there exactly once and some frame.applied is later than the latest dispatch.handler: that is the last
# click's frame, the signal that the block has ended. Whether every click has its own frame is checked once the
# block has settled, by Complete-ClickCapture through Get-ClickFrameGap.
function Test-DeviceClickComplete {
    param([string[]]$Lines, [int]$Clicks)
    if (-not (Test-ClickLogComplete $Lines $Clicks)) { return $false }
    $handlers = Get-MarkTimes $Lines 'dispatch.handler'
    $applieds = Get-MarkTimes $Lines 'frame.applied'
    if ($handlers.Count -eq 0 -or $applieds.Count -eq 0) { return $false }
    $lastHandler = [long]::MinValue
    foreach ($t in $handlers) { if ($t -gt $lastHandler) { $lastHandler = $t } }
    foreach ($t in $applieds) { if ($t -gt $lastHandler) { return $true } }
    return $false
}

# One point's marks as { T, Id }, in log order, parsed as Get-MarkTimes parses t; Id is $null without an id=.
function Get-MarkTimeIds {
    param([string[]]$Lines, [string]$Point)
    $marks = New-Object System.Collections.Generic.List[object]
    foreach ($l in @($Lines)) {
        $m = [regex]::Match($l, 'BNPERF ' + [regex]::Escape($Point) + ' (.*)$')
        if (-not $m.Success) { continue }
        $t = $null; $id = $null
        foreach ($tok in $m.Groups[1].Value.Split(' ', [System.StringSplitOptions]::RemoveEmptyEntries)) {
            $v = 0L
            if ($null -eq $t -and $tok.StartsWith('t=', [System.StringComparison]::Ordinal) -and
                [long]::TryParse($tok.Substring(2), [System.Globalization.NumberStyles]::None, [System.Globalization.CultureInfo]::InvariantCulture, [ref]$v)) { $t = $v }
            elseif ($null -eq $id -and $tok.StartsWith('id=', [System.StringComparison]::Ordinal)) { $id = $tok.Substring(3) }
        }
        if ($null -ne $t) { $marks.Add([pscustomobject]@{ T = $t; Id = $id }) }
    }
    return , $marks.ToArray()
}

# What the first click of a complete block lacks of the frame PerfReport pairs with it, or $null when every click
# has one. PerfReport's Pairing.PairClicks takes the k-th dispatch.post's dispatch.handler by id, the k-th of that
# id, then needs exactly one frame.recv in [handler.t, next post.t) and a frame.applied in [recv.t, the earlier of
# the next recv.t and the next post.t). A click without them is a dropped sample. With one recv in the window,
# the next recv is at or after the next post, so that bound is the next post's t here. PerfReport's 5% limit is over
# all of a side's measured clicks, not per block: in session 2 that is 30, so one drop passes and a second
# fails the side after the collection has ended. So a block is accepted only when none of its clicks would drop.
function Get-ClickFrameGap {
    param([string[]]$Lines, [int]$Clicks)
    $posts = Get-MarkTimeIds $Lines 'dispatch.post'
    $handlers = Get-MarkTimeIds $Lines 'dispatch.handler'
    $recvs = Get-MarkTimes $Lines 'frame.recv'
    $applieds = Get-MarkTimes $Lines 'frame.applied'
    $seen = @{}
    for ($k = 0; $k -lt $posts.Count; $k++) {
        $n = $k + 1
        $id = [string]$posts[$k].Id
        $j = $(if ($seen.ContainsKey($id)) { $seen[$id] } else { 0 })
        $seen[$id] = $j + 1
        $same = @($handlers | Where-Object { [string]$_.Id -eq $id })
        if ($j -ge $same.Count) { return "click ${n}: no dispatch.handler with its id" }
        $handlerT = $same[$j].T
        $upper = $(if ($k + 1 -lt $posts.Count) { $posts[$k + 1].T } else { [long]::MaxValue })
        $inWindow = @(for ($i = 0; $i -lt $recvs.Count; $i++) { if ($recvs[$i] -ge $handlerT -and $recvs[$i] -lt $upper) { $i } })
        if ($inWindow.Count -eq 0) { return "click ${n}: no frame.recv after its dispatch.handler and before the next click" }
        if ($inWindow.Count -gt 1) { return "click ${n}: $($inWindow.Count) frame.recv marks after its dispatch.handler and before the next click" }
        $recvT = $recvs[$inWindow[0]]
        if (@($applieds | Where-Object { $_ -ge $recvT -and $_ -lt $upper }).Count -eq 0) { return "click ${n}: no frame.applied for its frame.recv" }
    }
    return $null
}

# The final check of a click block, on the buffer read after the quiet window. A tap that landed after the
# first acceptance, or a mark still missing, refuses the block: the surplus is never cut off or paired. So does a
# click whose frame PerfReport could not pair, see Get-ClickFrameGap.
function Complete-ClickCapture {
    param([string[]]$Lines, [int]$Clicks, [int]$Run)
    if (Test-ClickLogComplete $Lines $Clicks) {
        $gap = Get-ClickFrameGap $Lines $Clicks
        if ($null -eq $gap) { return , [string[]]@($Lines) }
        throw "click capture: $gap, so PerfReport would drop its sample; rerun this block with -Run $Run -Force"
    }
    foreach ($point in 'dispatch.post', 'dispatch.enter', 'dispatch.handler') {
        $n = Get-MarkCount $Lines $point
        if ($n -ne $Clicks) { throw "click capture: $n $point marks for $Clicks clicks; rerun this block with -Run $Run -Force" }
    }
    throw "click capture: no marks for $Clicks clicks; rerun this block with -Run $Run -Force"
}

# The message of a click block that never completed. A missed tap, a .NET mark seen twice and a last frame
# still missing all time out alike, so the per-point counts say which it was, with the console's last lines.
function Format-ClickTimeout {
    param([string[]]$Lines, [int]$Clicks, [int]$Run, [string]$Reason)
    $lines = @($Lines)
    $counts = foreach ($point in 'dispatch.post', 'dispatch.enter', 'dispatch.handler', 'frame.applied') { "$(Get-MarkCount $lines $point) $point" }
    $msg = "click capture: $(($Reason -split "`n")[0]); seen $($counts -join ', ') marks for $Clicks clicks"
    if ((Test-ClickLogComplete $lines $Clicks) -and -not (Test-DeviceClickComplete $lines $Clicks)) {
        $msg += "; the last click's frame.applied has not arrived"
    }
    $msg += "; rerun this block with -Run $Run -Force"
    if ($lines.Count -gt 0) { $msg += "`nlast console lines:`n" + ((@($lines) | Select-Object -Last 10) -join "`n") }
    return $msg
}

# How Stop-ConsoleCapture joins a stop failure to the error in flight. Get-CollectorExitCode reads it.
$script:StopFailedJoin = "`nand stopping the app afterwards failed: "

# The collector's exit code for a failure: 3 for a click block that was refused or timed out waiting for its
# taps, the one failure interleave.ps1 asks for again in place, and 1 for anything else, such as a run log
# that already exists, a capture that died or a devicectl error, which a retry with -Force must not paper over.
# A refusal whose app stop also failed is 1 too: the stop is a tool failure, and the retry would only fail it again.
function Get-CollectorExitCode {
    param([string]$Kind, [string]$Message)
    $m = [string]$Message
    if ($m.Contains($script:StopFailedJoin, [System.StringComparison]::Ordinal)) { return 1 }
    if ($Kind -eq 'click' -and $m.StartsWith('click capture: ', [System.StringComparison]::Ordinal)) { return 3 }
    return 1
}

# An error message as it may be printed: the -Device value, which may be an alias such as a CoreDevice id,
# an ECID or a partial name, replaced in any case, so a failing xcrun call cannot print it; and once the
# collector knows them, the device's name, UDID and other identifiers as in the files. A -Device shorter than 2 characters
# is left alone, as the identity guard does, so it cannot erase the message.
# The name and UDID go first, so a -Device that is the UDID still reads <udid>; the alias pass then skips
# the placeholders already written, so a short alias cannot cut into one.
function Format-Redacted {
    param([string]$Text)
    $ctx = Get-Variable -Name Ctx -Scope Script -ValueOnly -ErrorAction SilentlyContinue
    if ($null -ne $ctx) { $Text = (Remove-DeviceIdentity @($Text -split "`n") $ctx.Name $ctx.Udid (Get-CtxAliases $ctx)) -join "`n" }
    $dev = Get-Variable -Name Device -Scope Script -ValueOnly -ErrorAction SilentlyContinue
    if ($dev -and ([string]$dev).Length -ge 2) {
        $pattern = '(?<keep><device-name>|<udid>|<device>)|' + [regex]::Escape([string]$dev)
        $evaluator = [System.Text.RegularExpressions.MatchEvaluator]{ param($m) if ($m.Groups['keep'].Success) { $m.Value } else { '<device>' } }
        $Text = [regex]::Replace($Text, $pattern, $evaluator, [System.Text.RegularExpressions.RegexOptions]::IgnoreCase -bor [System.Text.RegularExpressions.RegexOptions]::CultureInvariant)
    }
    return $Text
}

# A file URL or path in one plain form, so the two devicectl lists compare alike: the scheme removed, any
# percent-encoding decoded, and the /private prefix of /private/var dropped, since iOS reaches /var through a
# link to /private/var and one list may name either.
function ConvertTo-PlainPath {
    param([string]$Url)
    $p = $Url
    if ($p.StartsWith('file://', [System.StringComparison]::OrdinalIgnoreCase)) { $p = $p.Substring(7) }
    $p = [System.Uri]::UnescapeDataString($p)
    if ($p.StartsWith('/private/', [System.StringComparison]::Ordinal)) { $p = $p.Substring(8) }
    return $p
}

# The pids of the processes whose executable lies under the app's install URL. `devicectl device info
# processes --json-output` lists result.runningProcesses[] with executable (a file URL) and
# processIdentifier. Both sides' executables are named BnHost, so the match is on the container's URL
# prefix only, bounded by a slash so the app directory cannot match a longer sibling's name.
# Returns the pids as plain pipeline output, so a caller wraps it as @(Get-AppPids ...): no match is an
# empty array, never a one-element array holding an empty one. Shape unproven until session 1.
function Get-AppPids {
    param([string]$ProcessesJson, [string]$AppUrl)
    $prefix = ConvertTo-PlainPath $AppUrl
    if (-not $prefix.EndsWith('/')) { $prefix += '/' }
    $doc = $ProcessesJson | ConvertFrom-Json
    $result = $doc.PSObject.Properties['result']
    if ($null -eq $result) { return }
    $list = $result.Value.PSObject.Properties['runningProcesses']
    if ($null -eq $list) { return }
    foreach ($p in @($list.Value)) {
        if ($null -eq $p) { continue }
        $exe = $p.PSObject.Properties['executable']
        $id = $p.PSObject.Properties['processIdentifier']
        if ($null -eq $exe -or $null -eq $id) { continue }
        if ((ConvertTo-PlainPath ([string]$exe.Value)).StartsWith($prefix, [System.StringComparison]::Ordinal)) { [int]$id.Value }
    }
}

# The install URL of a bundle from `devicectl device info apps --json-output`: result.apps[] with
# bundleIdentifier and url. $null when the bundle is not installed. Shape unproven until session 1.
function Get-AppUrl {
    param([string]$AppsJson, [string]$Bundle)
    $doc = $AppsJson | ConvertFrom-Json
    $result = $doc.PSObject.Properties['result']
    if ($null -eq $result -or $null -eq $result.Value.PSObject.Properties['apps']) { return $null }
    foreach ($a in @($result.Value.apps)) {
        if ($null -eq $a -or $null -eq $a.PSObject.Properties['bundleIdentifier'] -or $null -eq $a.PSObject.Properties['url']) { continue }
        if ([string]::Equals([string]$a.bundleIdentifier, $Bundle, [System.StringComparison]::Ordinal)) { return [string]$a.url }
    }
    return $null
}

# The device's name and UDID from `devicectl device info details --json-output`:
# result.deviceProperties.name and result.hardwareProperties.udid, and as Aliases the other identifiers it
# names when present: result.identifier, the CoreDevice id the kit passes as -Device, and the
# coredevice.local hostnames in result.connectionProperties, one of which is built from the device name.
# Shape unproven until session 1.
function Get-DeviceIdentity {
    param([string]$DetailsJson)
    $doc = $DetailsJson | ConvertFrom-Json
    try { $name = [string]$doc.result.deviceProperties.name; $udid = [string]$doc.result.hardwareProperties.udid }
    catch { throw "devicectl device info details has no result.deviceProperties.name or result.hardwareProperties.udid: $($_.Exception.Message)" }
    Assert-DeviceIdentity $name $udid
    $aliases = New-Object System.Collections.Generic.List[string]
    $id = $doc.result.PSObject.Properties['identifier']
    if ($null -ne $id -and $id.Value) { $aliases.Add([string]$id.Value) }
    $conn = $doc.result.PSObject.Properties['connectionProperties']
    if ($null -ne $conn -and $null -ne $conn.Value) {
        foreach ($key in 'potentialHostnames', 'localHostnames') {
            $hosts = $conn.Value.PSObject.Properties[$key]
            if ($null -eq $hosts) { continue }
            foreach ($h in @($hosts.Value)) { if ($h) { $aliases.Add([string]$h) } }
        }
    }
    return [pscustomobject]@{ Name = $name; Udid = $udid; Aliases = [string[]]$aliases.ToArray() }
}

# A context's aliases: its Aliases property, or none when it has no such property.
function Get-CtxAliases {
    param([object]$Ctx)
    if ($null -eq $Ctx) { return , [string[]]@() }
    $p = $Ctx.PSObject.Properties['Aliases']
    if ($null -eq $p -or $null -eq $p.Value) { return , [string[]]@() }
    return , [string[]]@($p.Value | ForEach-Object { [string]$_ })
}

# The simulator's name and UDID from `simctl list devices --json`: devices.<runtime>[] with name and udid.
function Get-SimulatorIdentity {
    param([string]$ListJson, [string]$Udid)
    $doc = $ListJson | ConvertFrom-Json
    foreach ($runtime in $doc.devices.PSObject.Properties) {
        foreach ($d in @($runtime.Value)) {
            if ($null -ne $d -and [string]::Equals([string]$d.udid, $Udid, [System.StringComparison]::OrdinalIgnoreCase)) {
                Assert-DeviceIdentity ([string]$d.name) ([string]$d.udid)
                return [pscustomobject]@{ Name = [string]$d.name; Udid = [string]$d.udid; Aliases = [string[]]@() }
            }
        }
    }
    throw "simctl list devices has no simulator $Udid"
}

# The app's launch environment, by name: OS_ACTIVITY_DT_MODE so os_log is mirrored to the console and the
# stderr pump stands aside, PerfProbe, and the level as the NAME Verbose, because BnLogLevel.fromName reads
# no digits. At the default level BN_LOG_LEVEL is $null: absent from devicectl's JSON, removed from simctl's.
function Get-DeviceLaunchEnv {
    param([bool]$VerboseLevel)
    $envVars = [ordered]@{ OS_ACTIVITY_DT_MODE = 'YES'; BN_LAUNCH_COMPONENT = $script:PerfComponent; BN_LOG_LEVEL = $null }
    if ($VerboseLevel) { $envVars['BN_LOG_LEVEL'] = 'Verbose' }
    return $envVars
}

# The command a capture runs: File, Args and Env, where an Env entry of $null is removed from the child. The
# simulator's launch writes the app's two streams to -StdoutFile and -StderrFile and returns.
function Get-CaptureCommand {
    param([string]$Transport, [string]$Device, [string]$Bundle, [System.Collections.IDictionary]$EnvVars, [string]$StdoutFile = '', [string]$StderrFile = '')
    $childEnv = [ordered]@{}
    if ($Transport -eq 'device') {
        $set = [ordered]@{}
        foreach ($k in $EnvVars.Keys) { if ($null -ne $EnvVars[$k]) { $set[$k] = [string]$EnvVars[$k] } }
        $json = ConvertTo-Json -InputObject $set -Compress
        $a = @('devicectl', 'device', 'process', 'launch', '--device', $Device, '--console', '--terminate-existing',
            '--environment-variables', $json, $Bundle)
    }
    elseif ($Transport -eq 'simulator') {
        foreach ($k in $EnvVars.Keys) { $childEnv["SIMCTL_CHILD_$k"] = $EnvVars[$k] }
        $a = @('simctl', 'launch', '--terminate-running-process', "--stdout=$StdoutFile", "--stderr=$StderrFile", $Device, $Bundle)
    }
    else { throw "unknown transport '$Transport'" }
    return [pscustomobject]@{ File = 'xcrun'; Args = [string[]]$a; Env = $childEnv }
}

# The likely cause when a Verbose capture holds no BNPERF mark at all; $null when any mark arrived, since a
# partial set is Test-Q1Verbose's to report. Under OS_ACTIVITY_DT_MODE the shell writes its marks straight to
# fd 2, finding 24, and .NET writes its Debug and Verbose lines there too. So when those .NET lines arrived, the
# level and the console both work, and the likely cause is an app built before the shell's fd-2 mark write;
# when they did not, the likely cause is the launch environment, which did not reach the app.
function Get-NoMarksHint {
    param([string]$Transport, [string[]]$Lines)
    if ((Get-MarkPoints @($Lines)).Count -gt 0) { return $null }
    $why = 'no BNPERF mark arrived at all at Verbose. Under OS_ACTIVITY_DT_MODE the shell writes each mark straight to fd 2, which the console carries.'
    $dotnet = @(@($Lines) | Where-Object { $_.Contains('[BN|D|') -or $_.Contains('[BN|V|') }).Count -gt 0
    if ($dotnet) {
        $rebuild = $(if ($Transport -eq 'device') { 'with scripts/ios-device/build.sh, then run q1 again' } else { 'and run the dry run again' })
        return "$why The app's .NET Debug or Verbose lines did arrive, so the level and the console work: the likely cause is an app built before the shell wrote its marks to fd 2. Rebuild the side, HEAD from phase 19.7 on and v015 from perf/v0.15.0-marks with its third 19.7 commit, $rebuild."
    }
    $how = $(if ($Transport -eq 'device') { "devicectl's --environment-variables" } else { 'the SIMCTL_CHILD_ variables of simctl launch' })
    return "$why No .NET Debug or Verbose line arrived either, so the likely cause is the launch environment: OS_ACTIVITY_DT_MODE=YES and BN_LOG_LEVEL=Verbose did not reach the app through $how."
}

# The lines of a default console that came from the app. On a device the capture is devicectl's own stdout and
# stderr, which hold devicectl's lines too, such as `Launched application with <bundle> bundle identifier.`, so
# a console of devicectl's lines alone read nothing from the app. Under OS_ACTIVITY_DT_MODE the app's os_log
# mirror names the process as `<process>[<pid>:<tid>]` followed by a space: every mirror line of the simulator
# dry runs 47708968365 and 47758890876 had it, as in `2026-12-07 05:56:28.779689+0000 BnHost[5017:19983]
# [UIKit App Config] ...`, and devicectl's lines name no pid. The mirror is written by the app's own process,
# so a phone is expected to give the same prefix; session 1 is its first run there. The simulator's two files
# hold only the app's streams, so every line counts there.
function Get-AppConsoleLines {
    param([string]$Transport, [string[]]$Lines)
    if ($Transport -ne 'device') { return @($Lines) }
    return @(@($Lines) | Where-Object { [string]$_ -match '(^|\s)[^\s\[\]]+\[\d+:[0-9a-fA-F]+\] ' })
}

# The pid `simctl launch` prints as `<bundle>: <pid>`, or $null when no line has that form for the bundle.
function Get-SimctlLaunchPid {
    param([string[]]$Lines, [string]$Bundle)
    foreach ($l in @($Lines)) {
        $m = [regex]::Match([string]$l, '^\s*' + [regex]::Escape($Bundle) + ':\s*(\d+)\s*$')
        if ($m.Success) { return [int]$m.Groups[1].Value }
    }
    return $null
}

# The lines of a `ps -axo pid,ppid,stat,etime,command` listing that concern the capture: simctl, devicectl,
# the app and CoreSimulator, at most $Max of them. Each is cut down to pid, ppid, stat, elapsed time and a
# name from a fixed list: the leftmost of xcrun, simctl, devicectl, BnHost, launchd_sim or CoreSimulatorService,
# also as com.apple.CoreSimulator.CoreSimulatorService, that stands in the command as a whole path component,
# at its start or after a slash and followed by a space or the end; any other command reads `<other>`. No
# text of the command itself is printed: its path and arguments can hold the host account's home directory,
# which may contain spaces, and other simulators' UDIDs, none of which Format-Redacted knows.
function Select-ToolProcessLines {
    param([string[]]$Lines, [int]$Max = 40)
    $picked = @(@($Lines) | Where-Object { $_ -match 'simctl|devicectl|BnHost|CoreSimulator' } | Select-Object -First $Max)
    $out = foreach ($l in $picked) {
        $m = [regex]::Match($l, '^\s*(\d+)\s+(\d+)\s+(\S+)\s+(\S+)\s+(.*)$')
        if (-not $m.Success) { continue }
        $name = [regex]::Match($m.Groups[5].Value, '(?:^|/)(xcrun|simctl|devicectl|BnHost|launchd_sim|CoreSimulatorService|com\.apple\.CoreSimulator\.CoreSimulatorService)(?=\s|$)')
        $label = $(if ($name.Success) { $name.Groups[1].Value } else { '<other>' })
        '{0} {1} {2} {3} {4}' -f $m.Groups[1].Value, $m.Groups[2].Value, $m.Groups[3].Value, $m.Groups[4].Value, $label
    }
    return , [string[]]@($out)
}

# Whether a simulator app the capture launched has ended, from the pids its launchd jobs hold now: running
# while its pid is listed, ended once a pid seen running is gone, and starting before it was first seen. A
# pid never seen is never called ended, so a job list the matcher cannot read leaves the wait to its timeout.
# A poll that failed, such as a launchctl list that timed out, is unknown: it says nothing about the app, so
# the caller keeps the state it had and keeps waiting under its own deadline.
function Get-SimulatorAppState {
    param([int]$AppPid, [int[]]$RunningPids, [bool]$SeenBefore, [bool]$PollFailed = $false)
    if ($PollFailed) { return 'unknown' }
    if (@($RunningPids) -contains $AppPid) { return 'running' }
    if ($SeenBefore) { return 'ended' }
    return 'starting'
}

# The q1 violations as stderr lines, printed as they are rather than as ErrorRecords that bury them: each one
# redacted and on one line, its own line breaks shown as ` | `, at most 20, then a count of the rest.
function Get-Q1ViolationLines {
    param([string[]]$Failures)
    $all = @($Failures)
    $out = New-Object System.Collections.Generic.List[string]
    foreach ($f in ($all | Select-Object -First 20)) { $out.Add('ios-device-collect: q1: ' + ((Format-Redacted $f) -replace '\r?\n', ' | ')) }
    if ($all.Count -gt 20) { $out.Add("ios-device-collect: q1: $($all.Count - 20) more violation(s) not shown") }
    return , [string[]]$out.ToArray()
}

# The collector's last words for a failure: the redacted line for stderr and the exit code.
function Get-CollectorFailure {
    param([string]$Kind, [string]$Message)
    return [pscustomobject]@{ Text = "ios-device-collect: $(Format-Redacted $Message)"; Code = (Get-CollectorExitCode $Kind $Message) }
}

# A diagnostic for a timed-out tool call: the matching processes at that moment. Bounded, and never throws.
# The error it is appended to goes through Format-Redacted before it is printed.
function Get-ToolProcessSnapshot {
    try {
        $r = Invoke-BoundedProcess 'ps' @('-axo', 'pid,ppid,stat,etime,command') 10
        $lines = Select-ToolProcessLines @($r.Stdout -split "\r?\n")
        if ($lines.Count -eq 0) { return 'processes at the timeout: none matching simctl, devicectl, BnHost or CoreSimulator' }
        return "processes at the timeout:`n" + ($lines -join "`n")
    }
    catch { return "processes at the timeout: unavailable: $($_.Exception.Message)" }
}

# The device facts from a file of `key: value` lines, the form Format-DeviceFacts writes.
function Read-DeviceFactsFile {
    param([string]$Path)
    $facts = @{ model = ''; ios = ''; signing = ''; charging = '' }
    foreach ($l in @(Get-Content -LiteralPath $Path)) {
        $m = [regex]::Match($l, '^\s*(model|ios|signing|charging)\s*:\s*(.*?)\s*$')
        if ($m.Success) { $facts[$m.Groups[1].Value] = $m.Groups[2].Value }
    }
    return $facts
}

# ── Writes: every file goes through Write-RedactedLines ─────────────────────

# The redacted line of the first BNPERF mark whose text, from `BNPERF ` to the end of the line, redaction
# changed, or $null when every mark survived it. A phone named like a mark's token, such as boot or seq, or a
# -Device alias that occurs in a t= value, would turn the mark into one PerfReport cannot read: a boot log
# without its boot.start, or a malformed mark that fails the run. Marks carry no identity, so none may change.
function Find-RedactedMark {
    param([string[]]$Lines, [string[]]$Redacted)
    $orig = @($Lines)
    for ($i = 0; $i -lt $orig.Count; $i++) {
        $o = [string]$orig[$i]
        $k = $o.IndexOf('BNPERF ', [System.StringComparison]::Ordinal)
        if ($k -lt 0) { continue }
        if (-not ([string]$Redacted[$i]).EndsWith($o.Substring($k), [System.StringComparison]::Ordinal)) { return [string]$Redacted[$i] }
    }
    return $null
}

# $Ctx is { Name, Udid, Aliases, OutDir, FactsFile }: the identity to redact, with the -Device value and the
# identifiers from Get-DeviceIdentity as Aliases, the output root that holds device.txt, and the facts file,
# or empty to prompt. With -Stage the file is written whole as <Path>.tmp and that path returned, for the caller
# to move into place once the run has ended well, see Close-RunCapture; without it the file is moved at once.
function Write-RedactedFile {
    param([string]$Path, [string[]]$Lines, [object]$Ctx, [switch]$Stage)
    $aliases = Get-CtxAliases $Ctx
    $red = Remove-DeviceIdentity @($Lines) $Ctx.Name $Ctx.Udid $aliases
    if (-not (Test-DeviceIdentityFree $red $Ctx.Name $Ctx.Udid $aliases)) {
        throw "refusing to write ${Path}: it still holds the device name or UDID after redaction"
    }
    $damaged = Find-RedactedMark @($Lines) $red
    if ($null -ne $damaged) {
        throw "refusing to write ${Path}: redaction changed a BNPERF mark, which PerfReport then could not read: '$damaged'. The phone's name or another of its identifiers, the -Device value included, occurs in the mark. Rename the phone under Settings > General > About > Name, for example to BnTest, or pass its CoreDevice identifier as -Device, then collect this run again."
    }
    $text = $(if ($red.Count -gt 0) { ($red -join "`n") + "`n" } else { '' })
    # Written beside the target and moved into place, so a log is either whole or absent: interleave's -Resume
    # counts a run as collected by its <kind>-<n>.log alone, and neither it nor the parser reads the .tmp.
    $tmp = "$Path.tmp"
    [System.IO.File]::WriteAllText($tmp, $text, (New-Object System.Text.UTF8Encoding($false)))
    if ($Stage) { return $tmp }
    [System.IO.File]::Move($tmp, $Path, $true)
}

# Records device.txt once per output directory, from -FactsFile or from the operator, validated first.
function Confirm-DeviceFacts {
    param([object]$Ctx)
    $path = Join-Path $Ctx.OutDir 'device.txt'
    if (Test-Path -LiteralPath $path) { return }
    if ($Ctx.FactsFile) {
        $f = Read-DeviceFactsFile $Ctx.FactsFile
        $err = Get-DeviceFactsError $f.model $f.ios $f.signing $f.charging
        if ($err) { throw "$($Ctx.FactsFile): $err" }
    }
    else {
        $err = 'no answer'
        for ($attempt = 1; $attempt -le 3 -and $err; $attempt++) {
            $f = @{
                model    = Read-Host 'iPhone model, as in Settings > General > About (for example iPhone 13)'
                ios      = Read-Host 'iOS version (for example 17.2)'
                signing  = Read-Host 'signing: free or paid'
                charging = Read-Host 'charging or battery'
            }
            $err = Get-DeviceFactsError $f.model $f.ios $f.signing $f.charging
            if ($err) { Write-Host "not recorded: $err" }
        }
        if ($err) { throw "device facts: $err" }
    }
    # From iOS 16 a phone's default name is "iPhone", the start of every model, so redaction would record
    # `model: <device-name> 15` and lose the model. A fact redaction would change is refused instead.
    $lines = Format-DeviceFacts $f.model $f.ios $f.signing $f.charging
    $red = Remove-DeviceIdentity $lines $Ctx.Name $Ctx.Udid (Get-CtxAliases $Ctx)
    for ($i = 0; $i -lt $lines.Count; $i++) {
        if (-not [string]::Equals($lines[$i], $red[$i], [System.StringComparison]::Ordinal)) {
            $key = ($lines[$i] -split ':')[0]
            throw "device facts: the $key fact holds the phone's name or one of its identifiers, so it would be recorded as '$($red[$i])'. Rename the phone for the session under Settings > General > About > Name, for example to BnTest, then rerun."
        }
    }
    Write-RedactedFile $path $lines $Ctx
}

# Write-RedactedFile after the facts are recorded; -Stage and the staged path it returns are Write-RedactedFile's.
function Write-RedactedLines {
    param([string]$Path, [string[]]$Lines, [object]$Ctx, [switch]$Stage)
    Confirm-DeviceFacts $Ctx
    return (Write-RedactedFile $Path @($Lines) $Ctx -Stage:$Stage)
}

# ── The console buffer ──────────────────────────────────────────────────────

# Each stream is read on its own task and its lines are assembled on their own, so a chunk of stdout and a
# chunk of stderr cannot splice into one line. Only a line ended by LF enters the shared buffer; a tail
# with no LF, half a mark when the capture is killed, never does.
$script:ConsoleBufferSource = @'
using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;

public sealed class BnConsoleBuffer
{
    private readonly object _gate = new object();
    private readonly StringBuilder _text = new StringBuilder();
    private long _lines;
    private readonly Task[] _pumps;
    private volatile bool _stopping;

    public BnConsoleBuffer(TextReader stdout, TextReader stderr)
    {
        _pumps = new[] { Pump(stdout), Pump(stderr) };
    }

    // Tails two files that another process appends to, until Stop is called and each is read to its end. A
    // path that does not exist yet is waited for. A path whose file is cut shorter than what was read, or
    // whose length says it holds another file, is opened again and read from its start: simctl creates the
    // files it is given, and may replace a file already at the path, which would leave a handle on the
    // orphan. Replaced says which replacement the length cannot see.
    public BnConsoleBuffer(string stdoutPath, string stderrPath)
    {
        _pumps = new[] { Tail(stdoutPath), Tail(stderrPath) };
    }

    public void Stop() { _stopping = true; }

    private void Take(char[] buf, int n, StringBuilder line)
    {
        for (int i = 0; i < n; i++)
        {
            line.Append(buf[i]);
            if (buf[i] != '\n') continue;
            lock (_gate) { _text.Append(line); _lines++; }
            line.Clear();
        }
    }

    private async Task Pump(TextReader reader)
    {
        var buf = new char[4096];
        var line = new StringBuilder();
        try
        {
            int n;
            while ((n = await reader.ReadAsync(buf, 0, buf.Length).ConfigureAwait(false)) > 0) Take(buf, n, line);
        }
        catch (Exception) { }
    }

    private async Task Tail(string path)
    {
        var buf = new char[4096];
        var line = new StringBuilder();
        FileStream fs = null;
        StreamReader reader = null;
        try
        {
            while (true)
            {
                bool last = _stopping;
                if (reader == null)
                {
                    fs = TryOpen(path);
                    if (fs != null) { reader = new StreamReader(fs, new UTF8Encoding(false), false); line.Clear(); }
                    else if (last) break;
                    else { await Task.Delay(100).ConfigureAwait(false); continue; }
                }
                int n = await reader.ReadAsync(buf, 0, buf.Length).ConfigureAwait(false);
                if (n > 0) { Take(buf, n, line); continue; }
                if (Replaced(fs, path)) { reader.Dispose(); reader = null; fs = null; continue; }
                if (last) break;
                await Task.Delay(100).ConfigureAwait(false);
            }
        }
        catch (Exception) { }
        finally { if (reader != null) reader.Dispose(); }
    }

    private static FileStream TryOpen(string path)
    {
        try { return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    // Whether to reopen the path: a heuristic on lengths, not a test of the file's identity, which .NET does not
    // expose on every OS. It is true when the handle has read past its file's end, so the file was cut shorter,
    // or when the length of the file at the path lies outside two reads of the handle's own length: a file that
    // is only appended to stays between them, so a length outside them is another file. The path's length is
    // read through a second handle rather than FileInfo, whose length on Windows can lag a file another process
    // is writing. What it misses: a replacement whose length equals what the handle holds goes unseen until it
    // grows past that, and is then read from its start; one that never grows past it is never read. A path with
    // no file, or one that cannot be opened, keeps the handle.
    private static bool Replaced(FileStream fs, string path)
    {
        long before = fs.Length;
        if (fs.Position > before) return true;
        long atPath;
        try
        {
            using (var other = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                atPath = other.Length;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
        long after = fs.Length;
        return atPath < before || atPath > after;
    }

    public string Snapshot() { lock (_gate) return _text.ToString(); }

    public long LineCount { get { lock (_gate) return _lines; } }

    public bool WaitPumps(int milliseconds) { return Task.WaitAll(_pumps, milliseconds); }
}
'@

function New-ConsoleBuffer {
    param([System.IO.TextReader]$Stdout, [System.IO.TextReader]$Stderr)
    if (-not ('BnConsoleBuffer' -as [type])) { Add-Type -TypeDefinition $script:ConsoleBufferSource -Language CSharp }
    return [BnConsoleBuffer]::new($Stdout, $Stderr)
}

# A buffer that tails the two files a simulator launch writes; Stop it, then WaitPumps, to read them to the end.
function New-FileConsoleBuffer {
    param([string]$StdoutPath, [string]$StderrPath)
    if (-not ('BnConsoleBuffer' -as [type])) { Add-Type -TypeDefinition $script:ConsoleBufferSource -Language CSharp }
    return [BnConsoleBuffer]::new([string]$StdoutPath, [string]$StderrPath)
}

# ── Transport functions: unproven on a device until session 1 ───────────────

# The bounds, in seconds, of the transport's slow calls and of the waits that poll through them, named once.
# Finding 21: simctl answers slowly while the app it launched floods the log. In CI run 47674339222, after a
# launch with OS_ACTIVITY_DT_MODE=YES and BN_LOG_LEVEL=Verbose, `simctl spawn launchctl list` took 14 s and
# `simctl terminate` 26 s, against 1 s each after a plain launch. So each simulator call, the launch, terminate
# and the launchctl and device-list queries, is bounded at 90 s, over three times the slowest measured call.
# Each wait that polls launchctl, the stop's confirmation and the mark and click waits, lasts 180 s, two whole
# polls, so one poll that runs to its bound cannot use the wait up. A device keeps its earlier bounds: Query is
# its devicectl JSON queries, and it has no Launch bound, since its capture is a long-lived devicectl process
# that Stop-ConsoleCapture ends. Files is how long a simulator launch that printed its pid may take to create
# its --stdout or --stderr file before the capture fails, finding 23; a device writes no file and has none.
function Get-TransportBounds {
    param([string]$Transport)
    if ($Transport -eq 'simulator') { return [pscustomobject]@{ Launch = 90; Terminate = 90; Query = 90; StopGrace = 180; MarkWait = 180; ClickWait = 180; Files = 30 } }
    return [pscustomobject]@{ Launch = $null; Terminate = 30; Query = 60; StopGrace = 10; MarkWait = 60; ClickWait = 120; Files = $null }
}

# One bounded xcrun call, its command from perf-common.ps1's Get-XcrunCommand; throws on a non-zero exit
# unless -AllowFail. Returns the output lines. A timeout throws with a snapshot of the simctl, devicectl, app
# and CoreSimulator processes appended, unless -NoSnapshot: a caller that discards the error, such as the
# simulator wait's app-state poll, would only spend up to the snapshot's 10 s past its own deadline.
function Invoke-Xcrun {
    param([string[]]$XcrunArgs, [int]$TimeoutSeconds = 30, [switch]$AllowFail, [hashtable]$EnvVars = @{}, [switch]$NoSnapshot)
    $x = Get-XcrunCommand $XcrunArgs
    try { $r = Invoke-BoundedProcess $x.File $x.Args $TimeoutSeconds $EnvVars }
    catch {
        if ($NoSnapshot -or $_.Exception.Message -notlike '*timed out after*') { throw }
        throw "$($_.Exception.Message)`n$(Get-ToolProcessSnapshot)"
    }
    $lines = @(($r.Stdout + "`n" + $r.Stderr) -split "\r?\n" | Where-Object { $_ -ne '' })
    if ($r.ExitCode -ne 0 -and -not $AllowFail) { throw "xcrun $($XcrunArgs -join ' ') failed with exit $($r.ExitCode)`n$($lines -join "`n")" }
    return , $lines
}

# A devicectl query whose answer is the file --json-output writes; returns the JSON text. -NoSnapshot is
# Invoke-Xcrun's.
function Invoke-DevicectlJson {
    param([string[]]$DevicectlArgs, [int]$TimeoutSeconds = (Get-TransportBounds 'device').Query, [switch]$NoSnapshot)
    $tmp = [System.IO.Path]::Combine([System.IO.Path]::GetTempPath(), 'bn-devicectl-' + [guid]::NewGuid().ToString('N') + '.json')
    try {
        Invoke-Xcrun (@('devicectl') + $DevicectlArgs + @('--json-output', $tmp)) $TimeoutSeconds -NoSnapshot:$NoSnapshot | Out-Null
        return [System.IO.File]::ReadAllText($tmp)
    }
    finally { if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp } }
}

function Get-TargetIdentity {
    param([string]$Transport, [string]$Device)
    if ($Transport -eq 'device') { return Get-DeviceIdentity (Invoke-DevicectlJson @('device', 'info', 'details', '--device', $Device)) }
    $json = (Invoke-Xcrun @('simctl', 'list', 'devices', '--json') (Get-TransportBounds 'simulator').Query) -join "`n"
    return Get-SimulatorIdentity $json $Device
}

# The pids of the bundle's running processes. Device: by install URL, see Get-AppPids. Simulator: the
# app's launchd jobs with a pid, through perf-common.ps1's Select-RunningAppJobs. Plain pipeline output,
# like Get-AppPids, so a caller wraps it as @(...). $TimeoutSeconds bounds the simulator's launchctl call, by
# default the simulator's Query bound, and -NoSnapshot goes to each xcrun call.
function Get-RunningAppPids {
    param([string]$Transport, [string]$Device, [string]$Bundle, [int]$TimeoutSeconds = (Get-TransportBounds 'simulator').Query, [switch]$NoSnapshot)
    if ($Transport -eq 'simulator') {
        $jobs = Select-RunningAppJobs (Invoke-Xcrun @('simctl', 'spawn', $Device, 'launchctl', 'list') $TimeoutSeconds -NoSnapshot:$NoSnapshot) $Bundle
        foreach ($j in @($jobs)) { [int](($j.Trim() -split '\s+')[0]) }
        return
    }
    $url = Get-AppUrl (Invoke-DevicectlJson @('device', 'info', 'apps', '--device', $Device, '--bundle-id', $Bundle) -NoSnapshot:$NoSnapshot) $Bundle
    if (-not $url) { throw "$Bundle is not installed on the device" }
    Get-AppPids (Invoke-DevicectlJson @('device', 'info', 'processes', '--device', $Device) -NoSnapshot:$NoSnapshot) $url
}

# Stops the bundle's app and confirms it is gone, on both transports. On a device --terminate-existing stops
# only the bundle being launched, and the capture's kill does not reach the app, so each pid under the app's
# container is terminated. On a simulator `simctl terminate` exits non-zero when nothing runs, and one that
# timed out may still have ended the app (the CI dry run saw it time out), so neither its exit nor its
# timeout decides, as in ios-collect.ps1 and interleave.ps1. Either way the running pids are then read again
# until none is left, for up to $GraceSeconds, by default the transport's StopGrace. Throws when the app is
# still running, with what terminate said, or when the last poll failed, with what it said. The terminate calls
# take the transport's Terminate bound. As in Wait-ConsoleCapture, a poll that fails or times out is unknown,
# not a failure of the stop, and takes no process snapshot, whose own 10 s would carry the wait past its
# grace; on a simulator each poll is bounded by the grace left, at most the Query bound, at least 1 s. A
# device's poll keeps its devicectl queries' own Query bound: its StopGrace, 10 s, is shorter than one query,
# and the device is unproven until session 1. The device check reads as gone when the pid matcher never
# matches, so Invoke-BootRun controls it with Assert-AppPidsFound on an app that is certainly running.
function Stop-App {
    param([string]$Transport, [string]$Device, [string]$Bundle, [int]$GraceSeconds = (Get-TransportBounds $Transport).StopGrace)
    $said = ''
    $bounds = Get-TransportBounds $Transport
    if ($Transport -eq 'simulator') {
        try { Invoke-Xcrun @('simctl', 'terminate', $Device, $Bundle) $bounds.Terminate -AllowFail | Out-Null }
        catch { $said = " (simctl terminate: $($_.Exception.Message))" }
    }
    else {
        foreach ($p in @(Get-RunningAppPids $Transport $Device $Bundle)) {
            Invoke-Xcrun @('devicectl', 'device', 'process', 'terminate', '--device', $Device, '--pid', "$p") $bounds.Terminate -AllowFail | Out-Null
        }
    }
    $clock = [System.Diagnostics.Stopwatch]::StartNew()
    while ($true) {
        $pollBound = [int][math]::Max(1, [math]::Ceiling([math]::Min($bounds.Query, $GraceSeconds - $clock.Elapsed.TotalSeconds)))
        $left = $null
        $pollError = ''
        try { $left = @(Get-RunningAppPids $Transport $Device $Bundle $pollBound -NoSnapshot) }
        catch { $pollError = $_.Exception.Message }
        if ($null -ne $left -and $left.Count -eq 0) { return }
        if ($clock.Elapsed.TotalSeconds -ge $GraceSeconds) {
            if ($null -eq $left) { throw "$Bundle not confirmed stopped within $GraceSeconds s of terminate: the last poll failed: $pollError$said" }
            throw "$Bundle still running after terminate: pids $($left -join ', ')$said"
        }
        Start-Sleep -Milliseconds 500
    }
}

# The positive control of Stop-App's device check. A boot whose marks have just arrived is certainly running,
# so the pid lookup must find it; a lookup that never matches would read every stop as done. The simulator's
# launchd job list needs no such control from the collector: interleave's ios lane judges its stops by it.
function Assert-AppPidsFound {
    param([string]$Transport, [string]$Device, [string]$Bundle)
    if ($Transport -ne 'device') { return }
    if (@(Get-RunningAppPids $Transport $Device $Bundle).Count -gt 0) { return }
    throw "pid matcher found no process for a running app: $Bundle printed its boot marks, but no process listed by devicectl device info processes lies under its install URL, so a stop could not be confirmed. Send this message with the bundle."
}

# Launches the app with its console attached and returns at once. Stdin is redirected and never written,
# so the console cannot take the operator's answers to a prompt. $CaptureRoot is the run's -Out folder, where
# a simulator capture keeps its two files; a device capture writes none. A simulator capture whose files do not
# appear within the Files bound is stopped, the app with it, and the start throws Wait-SimulatorCaptureFiles's
# error rather than returning a capture that would read nothing.
function Start-ConsoleCapture {
    param([string]$Transport, [string]$Device, [string]$Bundle, [System.Collections.IDictionary]$EnvVars, [string]$CaptureRoot)
    if ($Transport -eq 'simulator') {
        $cap = Start-SimulatorCapture $Device $Bundle $EnvVars $CaptureRoot
        try { Wait-SimulatorCaptureFiles $cap (Get-TransportBounds 'simulator').Files }
        catch { $missing = $_; Stop-ConsoleCapture $cap $missing; throw $missing }
        return $cap
    }
    $cmd = Get-CaptureCommand $Transport $Device $Bundle $EnvVars
    $x = Get-XcrunCommand $cmd.Args
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $x.File
    foreach ($a in $x.Args) { [void]$psi.ArgumentList.Add($a) }
    foreach ($k in $cmd.Env.Keys) {
        if ($null -eq $cmd.Env[$k]) { [void]$psi.Environment.Remove($k) }
        else { $psi.Environment[$k] = [string]$cmd.Env[$k] }
    }
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    $psi.StandardOutputEncoding = New-Object System.Text.UTF8Encoding($false)
    $psi.StandardErrorEncoding = New-Object System.Text.UTF8Encoding($false)
    $psi.RedirectStandardInput = $true
    $psi.UseShellExecute = $false
    $proc = [System.Diagnostics.Process]::Start($psi)
    $buffer = New-ConsoleBuffer $proc.StandardOutput $proc.StandardError
    return [pscustomobject]@{ Process = $proc; Buffer = $buffer; Transport = $Transport; Device = $Device; Bundle = $Bundle }
}

# The simulator's capture: the app's two streams go to two host files, and the launch itself is one bounded
# simctl call that returns with the pid. Nothing stays attached to the simulator, and nothing is set up on it
# first: the marks reach the --stderr file because the shell writes them to fd 2 under OS_ACTIVITY_DT_MODE,
# finding 24. The files go in $Root/.bn-sim-console-<guid>, $Root being the run's -Out folder, and the stop
# removes that folder. Finding 23: under GetTempPath(), which on macOS is the host's per-user
# /var/folders/.../T, simctl launch returned a pid and created neither file, so every capture read nothing; the
# same launch under the runner's work folder wrote 26 KB with the marks. A dot-folder, so an upload or a scan
# that skips hidden entries also skips a folder left by a killed run, and the next simulator capture into the same
# -Out folder removes it, before PerfReport can read it as a side. simctl creates the files, and
# may replace a file already at the path, so none is created beforehand and the tails open them only once
# the launch has returned, reading from the start; the tail also reopens a path whose length says it holds
# another file, see BnConsoleBuffer.Replaced for what that misses.
function Start-SimulatorCapture {
    param([string]$Device, [string]$Bundle, [System.Collections.IDictionary]$EnvVars, [string]$Root)
    if (-not $Root) { throw 'the simulator capture needs the run''s -Out folder for its files' }
    # A capture folder left by a collector that was killed before its stop would be read by PerfReport as a side
    # without meta.json, which fails the report. One collector at a time writes to an -Out folder, interleave's
    # calls are serial, so every such folder at this point is an orphan and goes. Only the names created below,
    # the prefix and a 32-digit hex guid, are capture folders; any other folder under -Out is left alone.
    foreach ($orphan in @(Get-ChildItem -LiteralPath $Root -Directory -Force -Filter '.bn-sim-console-*' -ErrorAction SilentlyContinue)) {
        if ($orphan.Name -cnotmatch '^\.bn-sim-console-[0-9a-f]{32}$') { continue }
        Remove-Item -LiteralPath $orphan.FullName -Recurse -Force
    }
    $dir = Join-Path $Root ('.bn-sim-console-' + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $dir | Out-Null
    $outFile = Join-Path $dir 'stdout.txt'
    $errFile = Join-Path $dir 'stderr.txt'
    try {
        $cmd = Get-CaptureCommand 'simulator' $Device $Bundle $EnvVars $outFile $errFile
        $childEnv = @{}
        foreach ($k in $cmd.Env.Keys) { $childEnv[$k] = $cmd.Env[$k] }
        $said = Invoke-Xcrun $cmd.Args (Get-TransportBounds 'simulator').Launch -EnvVars $childEnv
        $appPid = Get-SimctlLaunchPid $said $Bundle
        if ($null -eq $appPid) { throw "simctl launch printed no pid for ${Bundle}:`n$($said -join "`n")" }
    }
    catch {
        Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue
        throw
    }
    $buffer = New-FileConsoleBuffer $outFile $errFile
    return [pscustomobject]@{ Process = $null; Buffer = $buffer; Transport = 'simulator'; Device = $Device; Bundle = $Bundle; Dir = $dir; AppPid = $appPid; AppSeen = $false }
}

# Waits, for up to $Seconds, until a simulator launch has created its --stdout or --stderr file; throws when
# neither exists by then. Finding 23: a launch into a folder the simulated app cannot write still returns its
# pid, and the tails then wait on two missing files and read nothing, so q1's default launch looks quiet and its
# Verbose launch times out with no mark. This names the cause in one run instead. The message names the
# folder by its leaf, .bn-sim-console-<guid>, inside the run's -Out folder: the full path would carry the
# host's user and work folders into a CI log or a bundle.
function Wait-SimulatorCaptureFiles {
    param([object]$Cap, [int]$Seconds)
    $names = @('stdout.txt', 'stderr.txt')
    $clock = [System.Diagnostics.Stopwatch]::StartNew()
    while ($true) {
        foreach ($n in $names) { if (Test-Path -LiteralPath (Join-Path $Cap.Dir $n)) { return } }
        if ($clock.Elapsed.TotalSeconds -ge $Seconds) {
            throw "simctl wrote no --stdout/--stderr file under $(Split-Path -Leaf $Cap.Dir) in the run's -Out folder within $Seconds s of a launch that printed pid $($Cap.AppPid): the simulated app could not create them there, so the capture would read nothing"
        }
        Start-Sleep -Milliseconds 250
    }
}

# The capture's whole lines so far.
function Read-ConsoleCapture {
    param([object]$Cap)
    return , [string[]]@(Get-ConsoleLines $Cap.Buffer.Snapshot())
}

# Polls the capture until $Test accepts its lines, within $Seconds; throws naming $What, also when the
# capture ends first, with the console's last lines. On a device the capture ends with devicectl's process.
# On a simulator nothing stays attached, so the end is the launched pid leaving the app's launchd jobs, read
# through Get-SimulatorAppState: a crash during a click block is reported as such, exit 1, not as a refused
# block that interleave would ask for again. Each launchctl poll is bounded by what is left of the wait, at
# most the simulator's Query bound, rounded up to a whole second, rather than a fixed bound that could run
# well past the deadline; a
# poll that fails or times out is unknown and changes nothing, so it neither fails the run nor ends the wait.
# The poll takes no process snapshot at a timeout, since its error is dropped and the snapshot's own 10 s
# would carry the wait past its deadline.
function Wait-ConsoleCapture {
    param([object]$Cap, [scriptblock]$Test, [string]$What, [int]$Seconds)
    return , (Wait-ForLines {
            param($budget)
            $exited = $null -ne $Cap.Process -and $Cap.Process.HasExited
            $why = $(if ($exited) { "the console capture ended with exit $($Cap.Process.ExitCode)" } else { '' })
            $pidProp = $Cap.PSObject.Properties['AppPid']
            if (-not $exited -and $Cap.Transport -eq 'simulator' -and $null -ne $pidProp -and $pidProp.Value) {
                $polled = @()
                $pollFailed = $false
                try { $polled = @(Get-RunningAppPids 'simulator' $Cap.Device $Cap.Bundle ([math]::Min((Get-TransportBounds 'simulator').Query, $budget)) -NoSnapshot) }
                catch { $pollFailed = $true }
                $state = Get-SimulatorAppState $pidProp.Value $polled $Cap.AppSeen $pollFailed
                if ($state -eq 'running') { $Cap.AppSeen = $true }
                if ($state -eq 'ended') { $exited = $true; $why = "the app, pid $($pidProp.Value), exited"; $Cap.Buffer.Stop() }
            }
            if ($exited) { [void]$Cap.Buffer.WaitPumps(2000) }
            $lines = Read-ConsoleCapture $Cap
            if ($exited -and -not (& $Test $lines)) {
                throw "$why before $What`n$((@($lines) | Select-Object -Last 20) -join "`n")"
            }
            return , $lines
        } $Test $What $Seconds)
}

# Waits until no new line has arrived for $QuietSeconds, for at most $MaxSeconds. Returns whether it went quiet.
function Wait-ConsoleQuiet {
    param([object]$Cap, [int]$QuietSeconds, [int]$MaxSeconds)
    $total = [System.Diagnostics.Stopwatch]::StartNew()
    $quiet = [System.Diagnostics.Stopwatch]::StartNew()
    $seen = $Cap.Buffer.LineCount
    while ($total.Elapsed.TotalSeconds -lt $MaxSeconds) {
        Start-Sleep -Milliseconds 250
        $now = $Cap.Buffer.LineCount
        if ($now -ne $seen) { $seen = $now; $quiet.Restart() }
        elseif ($quiet.Elapsed.TotalSeconds -ge $QuietSeconds) { return $true }
    }
    return $false
}

# Ends a capture and stops the app. On a device the capture's process tree is killed first and its pumps
# drain: devicectl's console does not reach the app, which Stop-App ends by pid. On a simulator the app is
# stopped first, so its last lines reach the two files, and the tails are then read to their end and
# stopped; there is no capture process. Stop-App does not fail on a terminate timeout alone.
# It runs in a finally, where its own throw would replace the error in flight, such as the click refusal that
# names the rerun command. So a Stop-App failure is appended to $InFlight's message, and thrown alone only
# when nothing else failed.
function Stop-ConsoleCapture {
    param([object]$Cap, [object]$InFlight = $null)
    if ($null -eq $Cap) { return }
    $stopError = $null
    $appFirst = $Cap.Transport -eq 'simulator'
    if ($appFirst) {
        try { Stop-App $Cap.Transport $Cap.Device $Cap.Bundle } catch { $stopError = $_ }
    }
    if ($null -ne $Cap.Process) {
        try { if (-not $Cap.Process.HasExited) { $Cap.Process.Kill($true) } } catch { }
        try { [void]$Cap.Process.WaitForExit(10000) } catch { }
    }
    if ($null -ne $Cap.Buffer) {
        if ($appFirst) { $Cap.Buffer.Stop() }
        [void]$Cap.Buffer.WaitPumps(5000)
    }
    $dirProp = $Cap.PSObject.Properties['Dir']
    if ($null -ne $dirProp -and $dirProp.Value) { Remove-Item -LiteralPath $dirProp.Value -Recurse -Force -ErrorAction SilentlyContinue }
    if (-not $appFirst) {
        try { Stop-App $Cap.Transport $Cap.Device $Cap.Bundle } catch { $stopError = $_ }
    }
    if ($null -eq $stopError) { return }
    if ($null -eq $InFlight) { throw $stopError }
    throw "$($InFlight.Exception.Message)$($script:StopFailedJoin)$($stopError.Exception.Message)"
}

# ── Kinds ───────────────────────────────────────────────────────────────────

# The end of a boot or click run, in its finally: stops the capture and the app, then moves the run's staged log
# into place, or removes it when the stop failed. interleave's -Resume counts a run as collected by its
# <kind>-<n>.log alone, so a run that exits non-zero must leave none, even when only its stop failed. The log is
# staged as the run's last step, so a run that failed earlier has none.
function Close-RunCapture {
    param([object]$Cap, [object]$InFlight, [string]$Staged, [string]$Path)
    try { Stop-ConsoleCapture $Cap $InFlight }
    catch {
        if ($Staged) { Remove-Item -LiteralPath $Staged -Force -ErrorAction SilentlyContinue }
        throw
    }
    if ($Staged) { [System.IO.File]::Move($Staged, $Path, $true) }
}

function Invoke-BootRun {
    param([string]$SideDir, [int]$RunNumber)
    $path = Get-RunLogPath $SideDir 'boot' $RunNumber
    Stop-App $script:Transport $script:Device $script:Bundle
    $cap = $null
    $inFlight = $null
    $staged = ''
    try {
        $cap = Start-ConsoleCapture $script:Transport $script:Device $script:Bundle (Get-DeviceLaunchEnv $true) (Split-Path -Parent $SideDir)
        $lines = Wait-ConsoleCapture $cap { param($l) Test-BootConsoleComplete $l } 'exactly one boot.start, then exactly one boot.content' (Get-TransportBounds $script:Transport).MarkWait
        Assert-AppPidsFound $script:Transport $script:Device $script:Bundle
        $staged = Write-RedactedLines $path $lines $script:Ctx -Stage
    }
    catch { $inFlight = $_; throw }
    finally { Close-RunCapture $cap $inFlight $staged $path }
    Write-Host "boot run $RunNumber -> $path"
}

function Invoke-ClickRun {
    param([string]$SideDir, [int]$RunNumber)
    $path = Get-RunLogPath $SideDir 'click' $RunNumber
    $n = $script:Clicks
    Stop-App $script:Transport $script:Device $script:Bundle
    $cap = $null
    $inFlight = $null
    $staged = ''
    try {
        $cap = Start-ConsoleCapture $script:Transport $script:Device $script:Bundle (Get-DeviceLaunchEnv $true) (Split-Path -Parent $SideDir)
        Write-Host "Tap `"Click`" $n times, waiting for the count to change each time"
        try {
            [void](Wait-ConsoleCapture $cap { param($l) Test-DeviceClickComplete $l $n } `
                    "$n of each dispatch mark and the last click's frame.applied" ([math]::Max((Get-TransportBounds $script:Transport).ClickWait, 10 * $n)))
        }
        catch {
            # Only a timeout is a block to tap again; a capture that died is reported as it is.
            if (-not $_.Exception.Message.StartsWith('timed out after ', [System.StringComparison]::Ordinal)) { throw }
            throw (Format-ClickTimeout (Read-ConsoleCapture $cap) $n $RunNumber $_.Exception.Message)
        }
        # A drain, not a measurement: 5 s is longer than the .NET marks' writer thread and console delay, and a new
        # line restarts it. Its result is not enforced. A console that never goes quiet ends the wait at 30 s, by
        # when every mark of the accepted taps has had 30 s to arrive, and a tap after the acceptance has shown at
        # least its dispatch.post, which the final count refuses. A tap after the 30 s is missed either way.
        [void](Wait-ConsoleQuiet $cap 5 30)
        $lines = Complete-ClickCapture (Read-ConsoleCapture $cap) $n $RunNumber
        $staged = Write-RedactedLines $path $lines $script:Ctx -Stage
    }
    catch { $inFlight = $_; throw }
    finally { Close-RunCapture $cap $inFlight $staged $path }
    Write-Host "click run $RunNumber -> $path"
}

function Invoke-Q1 {
    param([string]$OutDir, [string]$SideName)
    $failures = New-Object System.Collections.Generic.List[string]
    Stop-App $script:Transport $script:Device $script:Bundle
    $cap = $null
    $inFlight = $null
    try {
        $cap = Start-ConsoleCapture $script:Transport $script:Device $script:Bundle (Get-DeviceLaunchEnv $false) $OutDir
        if ($script:Q1Clicks -gt 0) {
            Write-Host "Tap `"Click`" $($script:Q1Clicks) times, waiting for the count to change each time"
            [void](Read-Host 'Press Enter when done')
        }
        # The quietness is the measurement here, so it is enforced: a console that kept receiving lines for the
        # whole 60 s was read before it settled, and a line the taps caused could still be on its way.
        $quiet = Wait-ConsoleQuiet $cap 20 60
        # Nothing at the default level marks that the app ran, so the control is that it is still running.
        $running = @(Get-RunningAppPids $script:Transport $script:Device $script:Bundle)
        $default = Read-ConsoleCapture $cap
        Write-RedactedLines (Join-Path $OutDir "q1-$SideName-default.txt") $default $script:Ctx
        if (-not $quiet) { $failures.Add("the default launch's console never went quiet: lines kept arriving for 60 s with no 20 s gap, so it was read before it settled; q1-$SideName-default.txt shows what kept arriving") }
        if ($running.Count -eq 0) { $failures.Add("control failed: $($script:Bundle) was not running at the end of the default launch") }
        # The second control: the default console read something from the app, so its quietness is a measurement
        # and not an empty capture. Under OS_ACTIVITY_DT_MODE the OS mirrors at least one UIKit line at launch: the
        # simulator dry runs had it on both sides, and the September iPhone run saw one UIKit line arrive over
        # devicectl --console. On a device devicectl's own lines do not count, see Get-AppConsoleLines.
        if (@(Get-AppConsoleLines $script:Transport $default).Count -eq 0) {
            if ($script:Transport -eq 'device') { $failures.Add("control failed: no line of the default launch's console came from the app, none holds the os_log mirror's <process>[<pid>:<tid>], so its quietness proves nothing: devicectl's own lines are not the app's") }
            else { $failures.Add("control failed: the default launch's console held no line at all, so its quietness proves nothing: the capture read nothing") }
        }
        foreach ($f in (Test-Q1DefaultConsole $default)) { $failures.Add($f) }
        Stop-ConsoleCapture $cap
        $cap = $null

        $cap = Start-ConsoleCapture $script:Transport $script:Device $script:Bundle (Get-DeviceLaunchEnv $true) $OutDir
        $verbose = Read-ConsoleCapture $cap
        try { $verbose = Wait-ConsoleCapture $cap { param($l) (Test-Q1Verbose $l).Count -eq 0 } 'boot.start, boot.content, frame.recv and frame.applied at Verbose' (Get-TransportBounds $script:Transport).MarkWait }
        catch { $failures.Add($_.Exception.Message); $verbose = Read-ConsoleCapture $cap }
        Write-RedactedLines (Join-Path $OutDir "q1-$SideName-verbose.txt") $verbose $script:Ctx
        foreach ($f in (Test-Q1Verbose $verbose)) { $failures.Add($f) }
        $hint = Get-NoMarksHint $script:Transport $verbose
        if ($hint) { $failures.Add($hint) }

        if ($failures.Count -gt 0) {
            foreach ($l in (Get-Q1ViolationLines $failures.ToArray())) { [Console]::Error.WriteLine($l) }
            throw "q1 failed with $($failures.Count) violation(s)"
        }
    }
    catch { $inFlight = $_; throw }
    finally { Stop-ConsoleCapture $cap $inFlight }
    # Only after the final stop, whose failure would otherwise follow a pass in the transcript.
    Write-Host 'q1 passed: quiet at the default level, all four boot marks at Verbose'
}

# ── Main: skipped when dot-sourced ──────────────────────────────────────────

if ($MyInvocation.InvocationName -ne '.') {
    try {
        if ($PSVersionTable.PSVersion.Major -lt 7) { throw 'pwsh 7 is required: the script uses ProcessStartInfo.ArgumentList and Process.Kill with a process tree' }
        foreach ($required in 'Transport', 'Device', 'Side', 'Kind', 'Out') {
            if (-not (Get-Variable $required -ValueOnly)) { throw "-$required is required" }
        }
        $Transport = $Transport.ToLowerInvariant()
        $Kind = $Kind.ToLowerInvariant()
        $Side = $Side.ToLowerInvariant()
        $idErr = Test-SideId $Side $Bundle 'Bundle'
        if ($idErr) { throw $idErr }
        $script:Transport = $Transport; $script:Device = $Device; $script:Bundle = $Bundle
        $script:Clicks = $Clicks; $script:Q1Clicks = $Q1Clicks; $script:Force = [bool]$Force
        $Out = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($Out)
        if ($FactsFile) {
            $FactsFile = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($FactsFile)
            if (-not (Test-Path -LiteralPath $FactsFile)) { throw "-FactsFile $FactsFile does not exist" }
        }

        # The identity first: nothing is written before the collector knows what to redact.
        $identity = Get-TargetIdentity $Transport $Device
        $script:Ctx = [pscustomobject]@{ Name = $identity.Name; Udid = $identity.Udid; Aliases = [string[]](@($Device) + @($identity.Aliases)); OutDir = $Out; FactsFile = $FactsFile }

        $sideDir = Join-Path $Out $Side
        if ($Kind -ne 'q1') {
            foreach ($pair in @(@('Sdk', $Sdk), @('Commit', $Commit))) {
                $err = Test-MetaValue $pair[0] $pair[1]
                if ($err) { throw $err }
            }
            # meta.json is written by Initialize-SideDir, so its two values are checked here instead.
            if (-not (Test-DeviceIdentityFree @($Sdk, $Commit) $identity.Name $identity.Udid $script:Ctx.Aliases)) { throw '-Sdk or -Commit holds the device name, UDID or another of its identifiers' }
            $sideDir = Initialize-SideDir $sideDir $Kind (Get-RunList $Runs $Run) ([bool]$Force) ($Run -lt 0) $Sdk $Commit
        }
        else { New-Item -ItemType Directory -Force -Path $Out | Out-Null }

        # The facts are typed in at the start, not after the first run.
        Confirm-DeviceFacts $script:Ctx
        $runList = Get-RunList $Runs $Run
        switch ($Kind) {
            'boot'  { foreach ($r in $runList) { Invoke-BootRun $sideDir $r } }
            'click' { foreach ($r in $runList) { Invoke-ClickRun $sideDir $r } }
            'q1'    { Invoke-Q1 $Out $Side }
        }
    }
    catch {
        $failure = Get-CollectorFailure $Kind $_.Exception.Message
        [Console]::Error.WriteLine($failure.Text)
        exit $failure.Code
    }
}
