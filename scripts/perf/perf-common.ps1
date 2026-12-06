<#
.SYNOPSIS
  Phase 19.2: the pure functions both collectors share, dot-sourced by android-collect.ps1, ios-collect.ps1
  and interleave.ps1 from their own directory. No device and no simulator. The side effects are the file
  system calls Get-RunLogPath, Get-SideWriteError, Remove-KindLogs and Initialize-SideDir make, the process
  Invoke-BoundedProcess starts for the collectors' tool calls, and the reads Wait-ForLines is handed.
  Phase 19.7 adds the pure helpers of the iPhone console collector: Get-ConsoleLines, Test-BootConsoleComplete,
  Test-Q1DefaultConsole, Get-DeviceFactsError, Format-DeviceFacts, Get-UsableAliases, Remove-DeviceIdentity
  and Test-DeviceIdentityFree. They read only their input.

.DESCRIPTION
  One copy, so the two collectors cannot drift. tests/BlazorNative.Runtime.Tests/PerfCollectorTests.cs feeds
  each detector a passing input and a planted violation through BoundedScript.

  Get-RunLogPath reads $script:Force. A dot-sourced function's $script: scope is the dot-sourcing script's,
  so it reads the collector's -Force.
#>

Set-StrictMode -Version 2.0

# The mark points present in a log: every `BNPERF <point> ` token.
function Get-MarkPoints {
    param([string[]]$Lines)
    $points = New-Object 'System.Collections.Generic.HashSet[string]'
    foreach ($l in $Lines) {
        $m = [regex]::Match($l, 'BNPERF (\S+) ')
        if ($m.Success) { [void]$points.Add($m.Groups[1].Value) }
    }
    return , $points
}

# Q1 Verbose: every required point must be present.
function Test-Q1Verbose {
    param([string[]]$Lines)
    $failures = New-Object System.Collections.Generic.List[string]
    $points = Get-MarkPoints $Lines
    foreach ($need in 'boot.start', 'boot.content', 'frame.recv', 'frame.applied') {
        if (-not $points.Contains($need)) { $failures.Add("no BNPERF $need at Verbose") }
    }
    return , $failures
}

function Test-LogHasMark {
    param([string[]]$Lines, [string]$Point)
    foreach ($l in $Lines) { if ($l -match ('BNPERF ' + [regex]::Escape($Point) + ' ')) { return $true } }
    return $false
}

function Get-MarkCount {
    param([string[]]$Lines, [string]$Point)
    $n = 0
    foreach ($l in $Lines) { if ($l -match ('BNPERF ' + [regex]::Escape($Point) + ' ')) { $n++ } }
    return $n
}

# A click log is complete when it holds each click's dispatch.post, dispatch.enter and dispatch.handler
# exactly once: a short count is a log not yet drained, and a long one a second transport or a stray
# dispatch, which the parser would pair with the wrong click.
function Test-ClickLogComplete {
    param([string[]]$Lines, [int]$Clicks)
    if ($Clicks -lt 1) { return $false }
    foreach ($point in 'dispatch.post', 'dispatch.enter', 'dispatch.handler') {
        if ((Get-MarkCount $Lines $point) -ne $Clicks) { return $false }
    }
    return $true
}

# The parser's meta.json rule: a non-empty string without commas, pipes, double quotes or newlines. Returns
# an error or $null.
function Test-MetaValue {
    param([string]$Name, [string]$Value)
    if ([string]::IsNullOrWhiteSpace($Value)) { return "-$Name is required for the boot and click kinds" }
    if ($Value.IndexOfAny([char[]]@(',', '|', '"', "`n", "`r")) -ge 0) { return "-$Name must not contain commas, pipes, double quotes or newlines" }
    return $null
}

# The side and the app id must agree, so a baseline run can never measure HEAD's app: v015 needs an id
# ending in .v015 (the backport's suffix), head one that does not. -IdName names the collector's id
# parameter, Package on Android and Bundle on iOS. Returns the error, or null.
function Test-SideId {
    param([string]$Side, [string]$Id, [string]$IdName = 'Package')
    $kind = $IdName.ToLowerInvariant()
    if ([string]::IsNullOrWhiteSpace($Id)) { return "-$IdName must not be empty" }
    $suffixed = $Id.EndsWith('.v015', [System.StringComparison]::Ordinal)
    if ($Side -eq 'v015' -and -not $suffixed) { return "-Side v015 needs the backport's $kind id ending in .v015, got '$Id'" }
    if ($Side -eq 'head' -and $suffixed) { return "-Side head needs HEAD's $kind id, not the backport's '$Id'" }
    return $null
}

# The run numbers one call collects: 0..Runs, or exactly -Run when it is 0 or more.
function Get-RunList {
    param([int]$Runs, [int]$Run = -1)
    if ($Run -ge 0) { return , @($Run) }
    return , @(0..$Runs)
}

# The path for a run's log; throws when it exists, which is how a duplicate run number is refused.
function Get-RunLogPath {
    param([string]$SideDir, [string]$Kind, [int]$Run)
    $path = Join-Path $SideDir ('{0}-{1}.log' -f $Kind, $Run)
    if ((Test-Path -LiteralPath $path) -and -not $script:Force) {
        throw "refusing to overwrite ${path}: the parser rejects duplicate run numbers. Delete the side directory $SideDir, or pass -Force."
    }
    return $path
}

# Checks, before a boot or click collection writes anything, that it may write to the side directory.
# Without -Force, every requested run's log must be absent, so the call fails before meta.json is touched.
# meta.json labels every log in the directory, of every kind, so when any log will remain after this call,
# the meta.json already there must name the same -Sdk and -Commit: otherwise a -Force -Run call would
# relabel the samples it never touched. A log remains unless it is a requested run under -Force, or one of
# the kind's logs that -Force without -Run removes. Returns the error, or $null.
function Get-SideWriteError {
    param([string]$SideDir, [string]$Kind, [int[]]$RunList, [bool]$Force, [bool]$ReplaceKind, [string]$Sdk, [string]$Commit)
    $requested = @($RunList | ForEach-Object { '{0}-{1}.log' -f $Kind, $_ })
    if (-not $Force) {
        foreach ($name in $requested) {
            $path = Join-Path $SideDir $name
            if (Test-Path -LiteralPath $path) {
                return "refusing to overwrite ${path}: the parser rejects duplicate run numbers. Delete the side directory $SideDir, or pass -Force."
            }
        }
    }
    if (-not (Test-Path -LiteralPath $SideDir)) { return $null }
    $remaining = @(Get-ChildItem -LiteralPath $SideDir -File | Where-Object {
            $m = [regex]::Match($_.Name, '^([a-z]+)-\d+\.log$')
            $m.Success -and
            -not ($Force -and ($requested -contains $_.Name)) -and
            -not ($Force -and $ReplaceKind -and $m.Groups[1].Value -eq $Kind)
        })
    if ($remaining.Count -eq 0) { return $null }
    $metaPath = Join-Path $SideDir 'meta.json'
    if (-not (Test-Path -LiteralPath $metaPath)) {
        return "$SideDir holds $($remaining.Count) log(s) but no meta.json, so they cannot be shown to match -Sdk '$Sdk' -Commit '$Commit'. Delete the side directory."
    }
    $meta = Get-Content -LiteralPath $metaPath -Raw | ConvertFrom-Json
    $names = @($meta.PSObject.Properties.Name)
    $oldSdk = $(if ($names -contains 'sdk') { [string]$meta.sdk } else { '' })
    $oldCommit = $(if ($names -contains 'commit') { [string]$meta.commit } else { '' })
    if (-not [string]::Equals($oldSdk, $Sdk, [System.StringComparison]::Ordinal) -or
        -not [string]::Equals($oldCommit, $Commit, [System.StringComparison]::Ordinal)) {
        return "$metaPath records sdk '$oldSdk' and commit '$oldCommit', and $($remaining.Count) log(s) such as $($remaining[0].Name) would keep that label under -Sdk '$Sdk' -Commit '$Commit'. Delete the side directory to collect another build."
    }
    return $null
}

# The command line for one xcrun call: `xcrun` and $XcrunArgs, unless BN_PERF_XCRUN holds a JSON array of
# strings, an executable and its leading arguments, which then run in xcrun's place with $XcrunArgs after them.
# The override is the tests' seam: PerfCollectorTests point it at pwsh and a fake script, which runs on every
# OS, where a fake named xcrun on PATH runs only where the OS can start a script by its name. Every xcrun call
# in the collectors resolves its command here. Throws when the value is not such an array.
function Get-XcrunCommand {
    param([string[]]$XcrunArgs)
    $over = $env:BN_PERF_XCRUN
    if ([string]::IsNullOrEmpty($over)) { return [pscustomobject]@{ File = 'xcrun'; Args = [string[]]@($XcrunArgs) } }
    $words = New-Object System.Collections.Generic.List[string]
    $parsed = $null
    try { $parsed = ConvertFrom-Json -InputObject $over -NoEnumerate } catch { }
    $valid = $parsed -is [array] -and $parsed.Count -gt 0
    if ($valid) {
        foreach ($w in $parsed) {
            if ($w -isnot [string] -or $w -eq '') { $valid = $false; break }
            $words.Add($w)
        }
    }
    if (-not $valid) {
        throw "BN_PERF_XCRUN must be a JSON array of non-empty strings, an executable first, not: $over"
    }
    return [pscustomobject]@{ File = $words[0]; Args = [string[]]@(@($words.GetRange(1, $words.Count - 1)) + @($XcrunArgs)) }
}

# Runs a process with one deadline for its exit and for draining its stdout and stderr. A child that
# outlives the process can hold a redirected pipe open after the exit, and an unbounded wait on that pipe
# would hang the collector before its device cleanup. At the deadline the process tree is killed, best
# effort, and this throws. Returns ExitCode, Stdout and Stderr; judging the exit code is the caller's job.
# The deadline is one Stopwatch, started before the launch, for both waits. An -EnvVars entry whose value
# is $null removes that variable from the child's environment, so a value set in the collector's own
# environment cannot reach the child.
function Invoke-BoundedProcess {
    param([string]$File, [string[]]$ArgumentList, [int]$TimeoutSeconds = 30, [hashtable]$EnvVars = @{})
    $psi = New-Object System.Diagnostics.ProcessStartInfo
    $psi.FileName = $File
    foreach ($a in $ArgumentList) { [void]$psi.ArgumentList.Add($a) }
    foreach ($k in $EnvVars.Keys) {
        if ($null -eq $EnvVars[$k]) { [void]$psi.Environment.Remove($k) }
        else { $psi.Environment[$k] = [string]$EnvVars[$k] }
    }
    $psi.RedirectStandardOutput = $true
    $psi.RedirectStandardError = $true
    # Decoded as UTF-8 on every OS: left unset, Windows decodes with the console's code page, which turns a
    # character such as U+2026 into another one.
    $psi.StandardOutputEncoding = New-Object System.Text.UTF8Encoding($false)
    $psi.StandardErrorEncoding = New-Object System.Text.UTF8Encoding($false)
    $psi.UseShellExecute = $false
    $budgetMs = [long]$TimeoutSeconds * 1000
    $clock = [System.Diagnostics.Stopwatch]::StartNew()
    $proc = [System.Diagnostics.Process]::Start($psi)
    $outTask = $proc.StandardOutput.ReadToEndAsync()
    $errTask = $proc.StandardError.ReadToEndAsync()
    $what = "$File $($ArgumentList -join ' ')"
    if (-not $proc.WaitForExit([int][math]::Max(0, $budgetMs - $clock.ElapsedMilliseconds))) {
        try { $proc.Kill($true) } catch { }
        throw "$what timed out after ${TimeoutSeconds}s"
    }
    $left = [int][math]::Max(0, $budgetMs - $clock.ElapsedMilliseconds)
    if (-not [System.Threading.Tasks.Task]::WaitAll([System.Threading.Tasks.Task[]]@($outTask, $errTask), $left)) {
        try { $proc.Kill($true) } catch { }
        throw "$what timed out after ${TimeoutSeconds}s: it exited with $($proc.ExitCode), but a process it left running held its output open"
    }
    return [pscustomobject]@{ ExitCode = $proc.ExitCode; Stdout = $outTask.Result; Stderr = $errTask.Result }
}

# Polls until $Test accepts what $Read returns, under one Stopwatch deadline of $Seconds; throws naming
# $What at the deadline. $Read gets the budget left, in whole seconds rounded up, as its own timeout, and a
# pause between reads is capped at what is left, so a slow read cannot carry the wait far past $Seconds.
function Wait-ForLines {
    param([scriptblock]$Read, [scriptblock]$Test, [string]$What, [int]$Seconds)
    $waitBudgetMs = [long]$Seconds * 1000
    $waitClock = [System.Diagnostics.Stopwatch]::StartNew()
    while (($waitLeft = $waitBudgetMs - $waitClock.ElapsedMilliseconds) -gt 0) {
        $readLines = & $Read ([int][math]::Ceiling($waitLeft / 1000.0))
        if (& $Test $readLines) { return , $readLines }
        $waitLeft = $waitBudgetMs - $waitClock.ElapsedMilliseconds
        if ($waitLeft -le 0) { break }
        Start-Sleep -Milliseconds ([int][math]::Min(500, $waitLeft))
    }
    throw "timed out after ${Seconds}s waiting for $What"
}

# Under -Force: removes the side directory's <kind>-<n>.log files for the kind being collected, and nothing
# else, so a run above the new -Runs cannot survive from an earlier collection.
function Remove-KindLogs {
    param([string]$SideDir, [string]$Kind)
    if (-not (Test-Path -LiteralPath $SideDir)) { return }
    foreach ($f in Get-ChildItem -LiteralPath $SideDir -File) {
        if ($f.Name -match ('^' + [regex]::Escape($Kind) + '-\d+\.log$')) { Remove-Item -LiteralPath $f.FullName }
    }
}

# Prepares the side directory for a boot or click collection and returns its absolute path, resolved from
# PowerShell's location, which a .NET file call does not follow. It refuses through Get-SideWriteError
# before anything is written. Under -Force it removes the logs this call replaces before meta.json takes
# the new -Sdk and -Commit: the kind's logs with -ReplaceKind, and the requested runs' logs always, so a
# collection that fails cannot leave a log of another build under the new label. Get-SideWriteError has
# already shown that every log that remains matches that label. meta.json is UTF-8 without a BOM.
function Initialize-SideDir {
    param([string]$SideDir, [string]$Kind, [int[]]$RunList, [bool]$Force, [bool]$ReplaceKind, [string]$Sdk, [string]$Commit)
    $SideDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($SideDir)
    # ValidateSet matches case-insensitively, so a caller's Boot must still name the boot-<n>.log files.
    $Kind = $Kind.ToLowerInvariant()
    $err = Get-SideWriteError $SideDir $Kind $RunList $Force $ReplaceKind $Sdk $Commit
    if ($err) { throw $err }
    New-Item -ItemType Directory -Force -Path $SideDir | Out-Null
    if ($Force) {
        if ($ReplaceKind) { Remove-KindLogs $SideDir $Kind }
        foreach ($r in $RunList) {
            $old = Join-Path $SideDir ('{0}-{1}.log' -f $Kind, $r)
            if (Test-Path -LiteralPath $old) { Remove-Item -LiteralPath $old }
        }
    }
    $meta = [ordered]@{ sdk = $Sdk; commit = $Commit } | ConvertTo-Json
    [System.IO.File]::WriteAllText((Join-Path $SideDir 'meta.json'), $meta, (New-Object System.Text.UTF8Encoding($false)))
    return $SideDir
}

# Pure: the simulator's `launchctl list` lines (PID, status, label) of the app's jobs whose PID column is a
# number. A UIKit app's label is UIKitApplication:<bundle id>[<hex>][...], so the bracket after the id keeps
# io.blazornative.bnhost from matching io.blazornative.bnhost.v015.
function Select-RunningAppJobs {
    param([string[]]$Lines, [string]$BundleId)
    $label = 'UIKitApplication:' + [regex]::Escape($BundleId) + '\['
    return @($Lines | Where-Object { $_ -match ('^\s*\d+\s+\S+\s+' + $label) })
}

# Task 19.3: the phone wrapper's pure checks. The artifacts build-android-arm64 in perf.yml uploads, one per
# side, in the order the wrapper downloads them: head first, then v015. One list gives the artifact name and
# its side, so the wrapper has no second table. PerfCollectorTests pins the names to perf.yml and the
# shape, a flat array the wrapper's @() keeps at two elements, which a `return , @(...)` would nest into one.
function Get-PhoneArtifacts {
    return @(
        [pscustomobject]@{ Name = 'perf-apk-arm64-head'; Side = 'head' },
        [pscustomobject]@{ Name = 'perf-apk-arm64-v015'; Side = 'v015' })
}

# The phone must run arm64-v8a code: the shells carry only the arm64 runtime. $AbiList is the comma-separated
# ro.product.cpu.abilist. Returns the error, or $null.
function Test-PhoneAbiList {
    param([string]$AbiList)
    $abis = @(([string]$AbiList).Split(',') | ForEach-Object { $_.Trim() })
    if ($abis -contains 'arm64-v8a') { return $null }
    return "the phone's ABI list '$AbiList' does not hold arm64-v8a, so the arm64 APKs cannot load on it"
}

# A downloaded side directory is usable when it holds app.apk, test.apk and a meta.json with a valid sdk and
# commit (the rule the parser applies, Test-MetaValue). Returns the error, or $null.
function Test-PhoneArtifactDir {
    param([string]$Dir, [string]$Side)
    foreach ($f in 'app.apk', 'test.apk', 'meta.json') {
        if (-not (Test-Path -LiteralPath (Join-Path $Dir $f) -PathType Leaf)) { return "side ${Side}: $f is missing from $Dir" }
    }
    try { $meta = Get-Content -LiteralPath (Join-Path $Dir 'meta.json') -Raw | ConvertFrom-Json }
    catch { return "side ${Side}: meta.json is not valid JSON: $($_.Exception.Message)" }
    foreach ($k in 'sdk', 'commit') {
        $value = $null
        if ($null -ne $meta -and $meta.PSObject.Properties.Name -contains $k) { $value = [string]$meta.$k }
        $err = Test-MetaValue $k $value
        if ($err) { return "side ${Side}: meta.json $k is bad: $err" }
    }
    return $null
}

# An unavailable reason as one line: CR, LF and whitespace runs collapse to one space, and the text is capped
# at $Max characters, so an unexpected error can never break load.txt's one-line-per-entry format.
function Format-UnavailableReason {
    param([string]$Reason, [int]$Max = 200)
    $one = ([regex]::Replace([string]$Reason, '\s+', ' ')).Trim()
    if ($one.Length -eq 0) { $one = 'unknown' }
    if ($one.Length -gt $Max) { $one = $one.Substring(0, $Max).TrimEnd() + '...' }
    return "unavailable: $one"
}

function Get-HostPlatform {
    # Windows PowerShell 5.1 (Desktop) is Windows only and has no $IsWindows or $IsMacOS, which StrictMode
    # makes an error; the variables are read only on PowerShell 6+.
    if ($PSVersionTable.PSEdition -eq 'Desktop') { return 'windows' }
    if ($IsWindows) { return 'windows' }
    if ($IsMacOS) { return 'macos' }
    return 'linux'
}

# The host's load average as one line: /proc/loadavg on Linux, vm.loadavg on macOS. Windows has no load
# average and none is faked from CPU use: the 1-minute field is what H1 reads, so it says so. Never throws:
# a missing sample is written as `unavailable` with a one-line reason, and does not stop a collection.
# -Platform is windows, macos or linux, defaulting to the host's, so a fact reaches each branch anywhere.
function Get-LoadSample {
    param([string]$Platform = (Get-HostPlatform))
    try {
        if ($Platform -eq 'windows') { return 'unavailable: no load average on Windows' }
        if (Test-Path -LiteralPath '/proc/loadavg') { return (Get-Content -LiteralPath '/proc/loadavg' -TotalCount 1).Trim() }
        $out = & sysctl -n vm.loadavg 2>&1
        if ($LASTEXITCODE -eq 0) { return ((@($out) -join ' ').Trim()) }
        return Format-UnavailableReason "sysctl exit $LASTEXITCODE"
    }
    catch { return Format-UnavailableReason $_.Exception.Message }
}

# ── Phase 19.7: the iPhone console collector's pure helpers ─────────────────────────────────────────

# A console capture as lines: CR removed, split on LF, empty lines dropped. A capture killed mid-line leaves
# a final fragment with no terminating newline, which may be half a BNPERF mark, and PerfReport fails a whole
# run on a malformed mark, so that fragment is dropped, not kept.
# Returns the lines as plain pipeline output, so a caller wraps it as @(Get-ConsoleLines ...): zero lines
# is an empty result (Count 0), one line is a one-element array, never a nested array.
function Get-ConsoleLines {
    param([string]$Text)
    if ([string]::IsNullOrEmpty($Text)) { return }
    $parts = @($Text.Replace("`r", '').Split("`n"))
    # Split leaves the text after the last LF as the final element: empty when the text was terminated.
    if ($parts.Count -le 1) { return }
    foreach ($part in $parts[0..($parts.Count - 2)]) { if ($part.Length -gt 0) { $part } }
}

# The boot console is complete with exactly one boot.start and exactly one boot.content, the start first.
function Test-BootConsoleComplete {
    param([string[]]$Lines)
    $start = -1; $content = -1; $starts = 0; $contents = 0
    for ($i = 0; $i -lt @($Lines).Count; $i++) {
        if ($Lines[$i] -match 'BNPERF boot\.start\b') { $starts++; if ($start -lt 0) { $start = $i } }
        if ($Lines[$i] -match 'BNPERF boot\.content\b') { $contents++; if ($content -lt 0) { $content = $i } }
    }
    return ($starts -eq 1 -and $contents -eq 1 -and $start -lt $content)
}

# Q1 at the default level: no BNPERF mark and no I, D or V .NET line may reach the console.
function Test-Q1DefaultConsole {
    param([string[]]$Lines)
    $failures = New-Object System.Collections.Generic.List[string]
    foreach ($l in @($Lines)) {
        if ($l -match '\bBNPERF\b') { $failures.Add("BNPERF line at the default level: $l") }
        foreach ($level in 'I', 'D', 'V') {
            if ($l.Contains("[BN|$level|")) { $failures.Add("$level .NET line at the default level: $l") }
        }
    }
    return , $failures
}

# The device facts the operator types in, validated as one form. $null means valid, else the first problem.
function Get-DeviceFactsError {
    param([string]$Model, [string]$IosVersion, [string]$Signing, [string]$Charging)
    $fields = [ordered]@{ model = $Model; ios = $IosVersion; signing = $Signing; charging = $Charging }
    foreach ($k in $fields.Keys) {
        $v = [string]$fields[$k]
        if ([string]::IsNullOrWhiteSpace($v)) { return "device fact '$k' is empty" }
        if ($v -match '[,|"\r\n]') { return "device fact '$k' holds a comma, pipe, double quote or newline" }
    }
    if ($IosVersion -notmatch '^\d+(\.\d+){0,2}$') { return "device fact 'ios' is not a version like 17.2: $IosVersion" }
    $major = 0
    if (-not [int]::TryParse(($IosVersion -split '\.')[0], [ref]$major)) { return "device fact 'ios' has a major version out of range: $IosVersion" }
    if ($major -lt 17) { return "device fact 'ios' is below 17: $IosVersion" }
    if ($Signing -cnotin 'free', 'paid') { return "device fact 'signing' is not free or paid: $Signing" }
    if ($Charging -cnotin 'charging', 'battery') { return "device fact 'charging' is not charging or battery: $Charging" }
    return $null
}

function Format-DeviceFacts {
    param([string]$Model, [string]$IosVersion, [string]$Signing, [string]$Charging)
    return @("model: $Model", "ios: $IosVersion", "signing: $Signing", "charging: $Charging")
}

# An identity shorter than 2 characters would erase or flag nearly every line, so it is refused.
function Assert-DeviceIdentity {
    param([string]$DeviceName, [string]$Udid)
    if ($null -eq $DeviceName -or $DeviceName.Length -lt 2) { throw 'the device name is empty or shorter than 2 characters' }
    if ($null -eq $Udid -or $Udid.Length -lt 2) { throw 'the UDID is empty or shorter than 2 characters' }
}

# The extra identifiers a device is known by besides its name and UDID: the -Device value, the CoreDevice
# identifier and its coredevice.local hostnames. Each is matched case-insensitively; one shorter than 2
# characters is left out, as the identity guard refuses such a name, so it cannot erase every line.
function Get-UsableAliases {
    param([string[]]$Aliases)
    $seen = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
    $out = foreach ($a in @($Aliases)) { if ($null -ne $a -and $a.Length -ge 2 -and $seen.Add($a)) { $a } }
    # Longest first, so a hostname is replaced whole before a shorter alias inside it can match.
    return , [string[]]@($out | Sort-Object -Property Length -Descending)
}

# Literal redaction: the name as typed (ordinal), the UDID in any case, and each alias in any case as <device>.
# Regex characters in any of them are data.
function Remove-DeviceIdentity {
    param([string[]]$Lines, [string]$DeviceName, [string]$Udid, [string[]]$Aliases = @())
    Assert-DeviceIdentity $DeviceName $Udid
    # One pass over the original line, so a replacement is never searched again: the name is matched
    # case-sensitively, the UDID and the aliases case-insensitively, through one alternation of the escaped
    # literals. At one position the name and the UDID are tried first, so a -Device that is the UDID reads <udid>.
    $pattern = '(?<n>(?-i:' + [regex]::Escape($DeviceName) + '))|(?<u>(?i:' + [regex]::Escape($Udid) + '))'
    $usable = Get-UsableAliases $Aliases
    if ($usable.Count -gt 0) { $pattern += '|(?<a>(?i:' + (($usable | ForEach-Object { [regex]::Escape($_) }) -join '|') + '))' }
    $evaluator = [System.Text.RegularExpressions.MatchEvaluator]{ param($m) if ($m.Groups['n'].Success) { '<device-name>' } elseif ($m.Groups['u'].Success) { '<udid>' } else { '<device>' } }
    $out = foreach ($l in @($Lines)) { [regex]::Replace($l, $pattern, $evaluator, [System.Text.RegularExpressions.RegexOptions]::CultureInvariant) }
    return , [string[]]@($out)
}

# True when no line holds the name, the UDID or an alias once the redaction placeholders are removed, so a
# device named like a placeholder word passes after it is redacted.
function Test-DeviceIdentityFree {
    param([string[]]$Lines, [string]$DeviceName, [string]$Udid, [string[]]$Aliases = @())
    Assert-DeviceIdentity $DeviceName $Udid
    $usable = Get-UsableAliases $Aliases
    foreach ($l in @($Lines)) {
        $x = $l.Replace('<device-name>', '').Replace('<udid>', '').Replace('<device>', '')
        if ($x.Contains($DeviceName)) { return $false }
        if ($x.IndexOf($Udid, [System.StringComparison]::OrdinalIgnoreCase) -ge 0) { return $false }
        foreach ($a in $usable) { if ($x.IndexOf($a, [System.StringComparison]::OrdinalIgnoreCase) -ge 0) { return $false } }
    }
    return $true
}
