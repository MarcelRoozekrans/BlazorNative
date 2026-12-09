<#
.SYNOPSIS
  Phase 19.2 interleaver: drives android-collect.ps1, ios-collect.ps1 or ios-device-collect.ps1 for HEAD and the v0.15.0 baseline,
  alternating the two sides one run at a time, on one device. perf.yml calls it.

.DESCRIPTION
  Phases, in the order given by -Phases (comma-separated):
    q1     the collector's q1 kind for head, then v015.
    boot   runs 0..Runs, one collector call per side per run, with -Run <k>. Run 0 is each side's warm-up.
           The side that goes first alternates by run, so neither side always follows the other.
    click  blocks 0..Blocks of -Clicks serial clicks each, one collector call per side per block, alternating the
           same way. Block 0 is the warm-up. Blocks = ceil(Runs / Clicks) + 1: enough for Runs samples per side
           after the warm-up, plus one spare block so that a single dropped sample (the parser allows up to 5%)
           does not take a side below --min-runs. -Clicks defaults to 5, so runs=20 gives 5 measured processes
           per side, not 3: each block is one test process, and a slow mode confined to some processes needs
           several of them to show in the parser's per-process medians.

  Load: before every collector call one line goes to <Out>/load.txt: the UTC time, the side, the kind, the run
  or block, and the host's load average, `/proc/loadavg` on the Android runner, `sysctl -n vm.loadavg` on
  macOS, and on Windows the line `unavailable: no load average on Windows`. The parser ignores files at the root of <Out>; the file is evidence for reading the per-process medians.

  Each side's run numbers are unique per kind, so the collectors' refusal to overwrite never fires, and the parser
  sees boot-0..boot-Runs and click-0..click-Blocks per side.

  Isolation: logcat is not filtered by pid, and the simulator log window is not filtered by process, so before every
  collector call the OTHER side's app (and on Android its test package) is stopped. The two apps never run at
  Verbose together.

  Each side is described by a meta.json from the build job ({ "sdk", "commit" }), passed as -HeadMeta and
  -BaseMeta; the collector writes it into <Out>/<side>/meta.json for the parser.

  Any collector failure stops the script with exit 1, naming the side, kind and run, and prints the command
  that continues the collection: the same command with -Resume added. -Resume skips every boot or click run
  whose <kind>-<run>.log is already in <Out>/<side>, and keeps the alternation for the rest. A failed run
  writes no log, so it is collected again. q1 writes no run log, so it runs again too. A skipped run is never
  shown to the collector, which is where a side's meta.json is compared with -Sdk and -Commit, so -Resume first
  compares each side's meta.json in <Out> with -HeadMeta and -BaseMeta, and refuses to start when one names
  another build: a rebuilt side is collected into a fresh -Out.

  On ios-device a refused click block, a stray, missed or doubled tap, is asked for again in place: the same
  block, with -Force, up to two more times, before the script stops. The collector marks that failure with
  exit 3; any other exit is not retried. When q1's collector itself failed, the other side's q1 still runs
  before the script stops, so each side has its q1, and the printed command also drops q1 from -Phases, since a
  resume would run the failing q1 first again; when the failure came before q1's collector ran, such as
  stopping the other side, q1 stays.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('android', 'ios', 'ios-device')][string]$Platform,
    # Comma-separated, because `pwsh -File` passes an array argument as one string: q1,boot,click.
    [Parameter(Mandatory)][string]$Phases,
    [Parameter(Mandatory)][string]$Out,
    [Parameter(Mandatory)][string]$HeadMeta,
    [Parameter(Mandatory)][string]$BaseMeta,
    [ValidateRange(1, [int]::MaxValue)][int]$Runs = 20,
    [ValidateRange(1, [int]::MaxValue)][int]$Clicks = 5,
    # Android
    [string]$Serial,
    # iOS
    [string]$Udid,
    [string]$HeadProject,
    [string]$BaseProject,
    [string]$HeadDerivedData,
    [string]$BaseDerivedData,
    # iOS device: -Device is the devicectl identifier, or the simulator's UDID with -Transport simulator.
    [string]$Device,
    [ValidateSet('device', 'simulator')][string]$Transport = 'device',
    [string]$HeadBundle = 'io.blazornative.bnhost',
    [string]$BaseBundle = 'io.blazornative.bnhost.v015',
    [ValidateRange(0, [int]::MaxValue)][int]$Q1Clicks = 3,
    [string]$FactsFile,
    [switch]$Resume
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

# perf-common.ps1 holds Select-RunningAppJobs, the pure half of Stop-Side on iOS, where PerfCollectorTests reach it.
. (Join-Path $PSScriptRoot 'perf-common.ps1')

function Read-Meta {
    param([string]$Path)
    $m = Get-Content -LiteralPath $Path -Raw | ConvertFrom-Json
    if ([string]::IsNullOrWhiteSpace([string]$m.sdk) -or [string]::IsNullOrWhiteSpace([string]$m.commit)) {
        throw "${Path}: sdk and commit must both be set"
    }
    return $m
}

# The order of the two sides for run or block $Index: head first on even, v015 first on odd.
function Get-SideOrder {
    param([object[]]$Sides, [int]$Index)
    if ($Index % 2 -eq 0) { return , @($Sides[0], $Sides[1]) }
    return , @($Sides[1], $Sides[0])
}

function Get-ClickBlocks {
    param([int]$Runs, [int]$Clicks)
    return [int][math]::Ceiling($Runs / $Clicks) + 1
}

# Get-LoadSample, the host's load average as one line, is in perf-common.ps1, where PerfCollectorTests reach it.

function Write-LoadSample {
    param([string]$Label)
    $line = '{0} {1} load={2}' -f (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ', [System.Globalization.CultureInfo]::InvariantCulture), $Label, (Get-LoadSample)
    Add-Content -LiteralPath (Join-Path $Out 'load.txt') -Value $line -Encoding UTF8
}

# Every tool call goes through perf-common.ps1's Invoke-BoundedProcess, so a hung adb or simctl cannot
# hang the cleanup.
function Stop-Side {
    param([object]$Side, [int]$GraceSeconds = 10)
    if ($Platform -eq 'android') {
        foreach ($pkg in $Side.Id, "$($Side.Id).test") {
            $r = Invoke-BoundedProcess 'adb' @('-s', $Serial, 'shell', 'am', 'force-stop', $pkg) 30
            if ($r.ExitCode -ne 0) { throw "adb am force-stop $pkg failed with exit $($r.ExitCode): $($r.Stderr.Trim())" }
        }
    }
    elseif ($Platform -eq 'ios-device') {
        # Stop-App is the collector's own. It terminates the app, by pid on a device and with simctl terminate
        # on a simulator, then reads the running pids again until the app is gone, or throws.
        # The collector's parameters (Transport, Device, Bundle, Side, ...) are variables of whatever scope
        # dot-sources it, and PowerShell variable names are case-insensitive, so a local named $bundle or
        # $transport here would be rebound to the collector's defaults. The dot-source therefore runs in a
        # child scope whose own parameters share no name with the collector's.
        # The collector's error names the xcrun command, --device value included, and devicectl's output may
        # name the phone, and this script prints it as it is. So in that child scope the device's identity is
        # read first, once, into $script:Ctx, where the collector's own Format-Redacted finds it, and the
        # error is redacted before it leaves. When the identity cannot be read, only -Device is redacted.
        $stopCollector = Join-Path $PSScriptRoot 'ios-device-collect.ps1'
        try {
            & {
                param($stopVia, $stopTarget, $stopApp, $stopScript)
                . $stopScript
                try {
                    if ($stopVia -eq 'device' -and $null -eq (Get-Variable -Name Ctx -Scope Script -ValueOnly -ErrorAction SilentlyContinue)) {
                        try {
                            $known = Get-TargetIdentity $stopVia $stopTarget
                            $script:Ctx = [pscustomobject]@{ Name = $known.Name; Udid = $known.Udid; Aliases = [string[]](@($stopTarget) + @($known.Aliases)) }
                        }
                        catch { }
                    }
                    Stop-App -Transport $stopVia -Device $stopTarget -Bundle $stopApp
                }
                catch { throw (Format-Redacted $_.Exception.Message) }
            } $Transport $Device $Side.Id $stopCollector
        }
        catch { throw "stopping the $($Side.Name) side ($($Side.Id)) failed: $($_.Exception.Message)" }
    }
    else {
        # terminate exits non-zero when the app is not running, which is the state wanted, and a terminate
        # that timed out may still have ended it, so neither outcome decides. What is checked is the state:
        # no running launchd job for the app afterwards.
        try {
            $x = Get-XcrunCommand @('simctl', 'terminate', $Udid, $Side.Id)
            $t = Invoke-BoundedProcess $x.File $x.Args 15
            $said = "exit $($t.ExitCode) $($t.Stderr.Trim())"
        }
        catch { $said = $_.Exception.Message }
        # A short grace for launchd to reap the job.
        $clock = [System.Diagnostics.Stopwatch]::StartNew()
        do {
            $running = Get-RunningAppJobs $Side.Id
            if ($running.Count -eq 0) { break }
            Start-Sleep -Milliseconds 250
        } while ($clock.Elapsed.TotalSeconds -lt $GraceSeconds)
        if ($running.Count -gt 0) {
            throw "$($Side.Id) is still running after simctl terminate ($said): $($running -join ' | ')"
        }
    }
}

# The simulator's launchd jobs for the app that have a pid; perf-common.ps1's Select-RunningAppJobs picks them.
function Get-RunningAppJobs {
    param([string]$BundleId)
    $x = Get-XcrunCommand @('simctl', 'spawn', $Udid, 'launchctl', 'list')
    $r = Invoke-BoundedProcess $x.File $x.Args 30
    if ($r.ExitCode -ne 0) { throw "simctl spawn launchctl list failed with exit $($r.ExitCode): $($r.Stderr.Trim())" }
    return , @(Select-RunningAppJobs @($r.Stdout -split "\r?\n") $BundleId)
}

# Runs $Body, then $Stop for every side, also when $Body failed, so a failed collection does not leave
# either app running. A failure stopping one side does not skip the other. $Body's error is rethrown
# first, so a cleanup failure cannot replace it; with no $Body error, the first stop error is thrown.
function Invoke-WithSideCleanup {
    param([object[]]$Sides, [scriptblock]$Body, [scriptblock]$Stop)
    $bodyError = $null
    try { & $Body } catch { $bodyError = $_ }
    $stopError = $null
    foreach ($s in $Sides) {
        try { & $Stop $s }
        catch {
            [Console]::Error.WriteLine("interleave: stopping a side failed: $($_.Exception.Message)")
            if ($null -eq $stopError) { $stopError = $_ }
        }
    }
    if ($null -ne $bodyError) { throw $bodyError }
    if ($null -ne $stopError) { throw $stopError }
}

# The collector script and its arguments for one call; pure, so PerfCollectorTests can pin them.
function Get-CollectorArgs {
    param([object]$Side, [string]$Kind, [int]$Run = -1)
    $a = @('-Side', $Side.Name, '-Kind', $Kind, '-Out', $Out)
    if ($Platform -eq 'android') {
        $collector = Join-Path $PSScriptRoot 'android-collect.ps1'
        $a += @('-Serial', $Serial, '-Package', $Side.Id)
    }
    elseif ($Platform -eq 'ios-device') {
        $collector = Join-Path $PSScriptRoot 'ios-device-collect.ps1'
        $a += @('-Transport', $Transport, '-Device', $Device, '-Bundle', $Side.Id)
    }
    else {
        $collector = Join-Path $PSScriptRoot 'ios-collect.ps1'
        $a += @('-Udid', $Udid, '-Bundle', $Side.Id, '-Project', $Side.Project, '-DerivedData', $Side.DerivedData)
    }
    if ($Kind -ne 'q1') { $a += @('-Sdk', $Side.Meta.sdk, '-Commit', $Side.Meta.commit, '-Run', "$Run") }
    if ($Kind -eq 'click') { $a += @('-Clicks', "$Clicks") }
    if ($Platform -eq 'ios-device') {
        if ($Kind -eq 'q1') { $a += @('-Q1Clicks', "$Q1Clicks") }
        if ($FactsFile) { $a += @('-FactsFile', $FactsFile) }
    }
    return [pscustomobject]@{ Collector = $collector; Args = $a }
}

# Whether -Resume may skip a call: a boot or click run whose log is already in <Out>/<side>. q1 writes no
# run log, so it is never skipped.
function Test-RunCollected {
    param([object]$Side, [string]$Kind, [int]$Run)
    if ($Kind -eq 'q1' -or $Run -lt 0) { return $false }
    return (Test-Path -LiteralPath (Join-Path (Join-Path $Out $Side.Name) ('{0}-{1}.log' -f $Kind, $Run)))
}

# Under -Resume, the error when <Out>/<side>/meta.json names a build other than the side's -HeadMeta or -BaseMeta,
# or $null when it names the same one. -Resume skips a run by its log alone, before the collector compares
# meta.json, so a side rebuilt and reinstalled during a recovery would otherwise keep the old build's runs under
# the old label beside the new build's q1 evidence. A missing meta.json passes only while the side holds no run
# log, as the collector's own Get-SideWriteError rules: saved runs with no label could be any build's, and when
# every run is saved no collector runs to write one, so PerfReport would refuse the side.
function Get-ResumeMetaError {
    param([object]$Side)
    $sideDir = Join-Path $Out $Side.Name
    $path = Join-Path $sideDir 'meta.json'
    if (-not (Test-Path -LiteralPath $path)) {
        if (-not (Test-Path -LiteralPath $sideDir)) { return $null }
        $logs = @(Get-ChildItem -LiteralPath $sideDir -File | Where-Object { $_.Name -match '^[a-z]+-\d+\.log$' })
        if ($logs.Count -eq 0) { return $null }
        return "-Resume refused: $sideDir holds $($logs.Count) run log(s) but no meta.json, so they cannot be shown to come from the $($Side.Name) side's build, sdk '$($Side.Meta.sdk)' and commit '$($Side.Meta.commit)'; collect this build into a fresh -Out."
    }
    $m = Get-Content -LiteralPath $path -Raw | ConvertFrom-Json
    $names = @($m.PSObject.Properties.Name)
    $sdk = $(if ($names -contains 'sdk') { [string]$m.sdk } else { '' })
    $commit = $(if ($names -contains 'commit') { [string]$m.commit } else { '' })
    if ([string]::Equals($sdk, [string]$Side.Meta.sdk, [System.StringComparison]::Ordinal) -and
        [string]::Equals($commit, [string]$Side.Meta.commit, [System.StringComparison]::Ordinal)) { return $null }
    return "-Resume refused: $path records sdk '$sdk' and commit '$commit', but the $($Side.Name) side's build is now sdk '$($Side.Meta.sdk)' and commit '$($Side.Meta.commit)'. -Resume continues only the build whose runs are already there; collect this build into a fresh -Out."
}

# The collector as a child process; the caller reads $LASTEXITCODE. Its own function, so PerfCollectorTests
# can stand in for the process. The output is not captured, so the collector's prompts reach the operator.
function Invoke-CollectorProcess {
    param([string]$Collector, [string[]]$CollectorArgs)
    & pwsh -NoProfile -File $Collector @CollectorArgs
}

# One collector call. On ios-device a refused click block is asked for again in place with -Force, up to two
# more times: the operator taps the same block again, and a rerun cannot be refused as a duplicate.
function Invoke-Collector {
    param([object]$Side, [object]$Other, [string]$Kind, [int]$Run = -1)
    $label = "$($Side.Name) $Kind$(if ($Run -ge 0) { " run $Run" })"
    if ($Resume -and (Test-RunCollected $Side $Kind $Run)) {
        Write-Host "${label}: collected already, skipped under -Resume"
        return
    }
    $retries = $(if ($Platform -eq 'ios-device' -and $Kind -eq 'click') { 2 } else { 0 })
    for ($attempt = 0; ; $attempt++) {
        Stop-Side $Other
        $call = Get-CollectorArgs $Side $Kind $Run
        $a = @($call.Args)
        if ($attempt -gt 0) { $a += '-Force' }
        Write-LoadSample $label
        Write-Host "::group::$label"
        $started = Get-Date
        Invoke-CollectorProcess $call.Collector $a
        $code = $LASTEXITCODE
        Write-Host ("{0} finished in {1:n1}s with exit {2}" -f $label, ((Get-Date) - $started).TotalSeconds, $code)
        Write-Host '::endgroup::'
        if ($code -eq 0) { return }
        # Exit 3 is the collector's mark for a refused click block; anything else is not a tap to redo.
        if ($code -ne 3 -or $attempt -ge $retries) { break }
        Write-Host "$label was refused: interleave asks for this block again, retry $($attempt + 1) of ${retries}. Do not run the rerun command the collector printed yourself; tap Click when asked."
    }
    # The kind whose collector ran and failed, for Get-StopLines: a failure before the collector, such as stopping
    # the other side, leaves it unset, so a q1 that never ran is not dropped from the resume command.
    $script:FailedKind = $Kind
    if ($code -eq 3 -and $retries -gt 0) {
        throw "$label failed with exit $code after $retries retries in place; to continue, run the same interleave.ps1 command again with -Resume added"
    }
    throw "$label failed with exit $code"
}

# The command that continues a stopped collection: this script with the same arguments and -Resume, quoted
# for a POSIX shell, the kit's. -ScriptPath is printed as given. -SkipPhase q1 drops q1 from -Phases: q1 is
# never skipped by -Resume, so after q1 itself failed the plain resume would stop at the same place.
function Get-ResumeCommand {
    param([string]$ScriptPath, [System.Collections.IDictionary]$Bound, [string]$SkipPhase = '')
    $parts = New-Object System.Collections.Generic.List[string]
    foreach ($p in 'pwsh', '-NoProfile', '-File', (Format-ShellArg $ScriptPath)) { $parts.Add($p) }
    foreach ($k in $Bound.Keys) {
        if ($k -eq 'Resume') { continue }
        $v = $Bound[$k]
        if ($v -is [System.Management.Automation.SwitchParameter]) {
            if ($v.IsPresent) { $parts.Add("-$k") }
            continue
        }
        if ($k -eq 'Phases' -and $SkipPhase) {
            $kept = @(([string]$v -split ',') | ForEach-Object { $_.Trim() } | Where-Object { $_ -and $_ -ne $SkipPhase })
            if ($kept.Count -gt 0) { $v = $kept -join ',' }
        }
        $parts.Add("-$k")
        $parts.Add((Format-ShellArg ([string]$v)))
    }
    $parts.Add('-Resume')
    return $parts -join ' '
}

# What the script prints when it stops: the failure, and once collection began, how to go on. $FailedPhase is the
# kind whose collector ran and failed, empty for any other failure. After q1's collector failed the command drops
# q1, and when q1 was the only phase asked for, nothing remains, which it says.
function Get-StopLines {
    param([string]$Message, [bool]$Collecting, [string]$FailedPhase, [string]$ScriptPath, [System.Collections.IDictionary]$Bound)
    $lines = New-Object System.Collections.Generic.List[string]
    $lines.Add("interleave: $Message")
    if (-not $Collecting) { return , $lines.ToArray() }
    if ($FailedPhase -eq 'q1') {
        $rest = @(([string]$Bound['Phases'] -split ',') | ForEach-Object { $_.Trim() } | Where-Object { $_ -and $_ -ne 'q1' })
        if ($rest.Count -eq 0) {
            $lines.Add('interleave: q1 itself failed and was the only phase asked for, so nothing remains to collect: send its message above with the bundle.')
        }
        else {
            $lines.Add('interleave: q1 itself failed: send its message above with the bundle, then collect the rest without it.')
            $lines.Add("interleave: to continue without q1, run: $(Get-ResumeCommand $ScriptPath $Bound 'q1')")
        }
    }
    else {
        $lines.Add("interleave: to continue where this stopped, run: $(Get-ResumeCommand $ScriptPath $Bound)")
    }
    return , $lines.ToArray()
}

# One argument for a POSIX shell: as it is when it holds only safe characters, else single-quoted.
function Format-ShellArg {
    param([string]$Value)
    if ($Value -match '^[A-Za-z0-9_./:,=@+-]+$') { return $Value }
    return "'" + $Value.Replace("'", "'\''") + "'"
}

if ($MyInvocation.InvocationName -ne '.') {
    try {
        if ($Platform -eq 'android' -and -not $Serial) { throw '-Serial is required on android' }
        if ($Platform -eq 'ios') {
            foreach ($n in 'Udid', 'HeadProject', 'BaseProject', 'HeadDerivedData', 'BaseDerivedData') {
                if (-not (Get-Variable $n -ValueOnly)) { throw "-$n is required on ios" }
            }
        }
        if ($Platform -eq 'ios-device') {
            if (-not $Device) { throw '-Device is required on ios-device' }
            foreach ($pair in @(@('head', $HeadBundle), @('v015', $BaseBundle))) {
                $idErr = Test-SideId $pair[0] $pair[1] 'Bundle'
                if ($idErr) { throw $idErr }
            }
        }
        $ids = if ($Platform -eq 'android') { @('io.blazornative.shell', 'io.blazornative.shell.v015') } elseif ($Platform -eq 'ios-device') { @($HeadBundle, $BaseBundle) } else { @('io.blazornative.bnhost', 'io.blazornative.bnhost.v015') }
        $head = [pscustomobject]@{ Name = 'head'; Id = $ids[0]; Meta = (Read-Meta $HeadMeta); Project = $HeadProject; DerivedData = $HeadDerivedData }
        $base = [pscustomobject]@{ Name = 'v015'; Id = $ids[1]; Meta = (Read-Meta $BaseMeta); Project = $BaseProject; DerivedData = $BaseDerivedData }
        $sides = @($head, $base)
        New-Item -ItemType Directory -Force -Path $Out | Out-Null
        if ($Resume) {
            foreach ($metaSide in $sides) {
                $metaErr = Get-ResumeMetaError $metaSide
                if ($metaErr) { throw $metaErr }
            }
        }

        $collecting = $true
        Invoke-WithSideCleanup $sides {
            foreach ($phase in @($Phases -split ',' | ForEach-Object { $_.Trim() } | Where-Object { $_ })) {
                switch ($phase) {
                    'q1' {
                        # q1 is evidence per side, and a resume after q1's collector failed drops q1, so the
                        # other side's q1 still runs when the first side's collector failed. Any other failure,
                        # such as stopping a side, stops here as everywhere else.
                        $q1Errors = New-Object System.Collections.Generic.List[string]
                        foreach ($pair in @(@($head, $base), @($base, $head))) {
                            $script:FailedKind = $null
                            try { Invoke-Collector $pair[0] $pair[1] 'q1' }
                            catch {
                                if ([string]$script:FailedKind -ne 'q1') { throw }
                                $q1Errors.Add($_.Exception.Message)
                            }
                        }
                        if ($q1Errors.Count -gt 0) {
                            $script:FailedKind = 'q1'
                            throw ($q1Errors -join '; ')
                        }
                    }
                    'boot' {
                        foreach ($r in 0..$Runs) {
                            $order = Get-SideOrder $sides $r
                            Invoke-Collector $order[0] $order[1] 'boot' $r
                            Invoke-Collector $order[1] $order[0] 'boot' $r
                        }
                    }
                    'click' {
                        $blocks = Get-ClickBlocks $Runs $Clicks
                        Write-Host "click: $blocks blocks of $Clicks clicks per side after the warm-up block 0"
                        foreach ($b in 0..$blocks) {
                            $order = Get-SideOrder $sides $b
                            Invoke-Collector $order[0] $order[1] 'click' $b
                            Invoke-Collector $order[1] $order[0] 'click' $b
                        }
                    }
                    default { throw "unknown phase '$phase': expected q1, boot or click" }
                }
            }
        } { param($s) Stop-Side $s }
    }
    catch {
        # Printed on the operator's own terminal only: a resume line repeats the -Device value as typed.
        $self = [System.IO.Path]::GetRelativePath((Get-Location).Path, $PSCommandPath)
        $began = [bool](Get-Variable -Name collecting -ValueOnly -ErrorAction SilentlyContinue)
        $failedPhase = [string](Get-Variable -Name FailedKind -Scope Script -ValueOnly -ErrorAction SilentlyContinue)
        foreach ($l in (Get-StopLines $_.Exception.Message $began $failedPhase $self $PSBoundParameters)) { [Console]::Error.WriteLine($l) }
        exit 1
    }
}
