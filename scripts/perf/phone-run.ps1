<#
.SYNOPSIS
  Phase 19.3: the owner's one-command phone pass. Downloads the arm64 APKs a perf.yml run built, installs both
  sides on an Android phone over USB, runs interleave.ps1 (q1, boot, click; 30 runs) and PerfReport.

.DESCRIPTION
  Needs pwsh 7, gh (logged in), adb, the .NET SDK and a clone at the run's head commit. The last line is
  `PHONE RUN PASSED: <out>` or `PHONE RUN FAILED: <reason>`; the exit code is 0 only when PerfReport exits 0.
  A failure is never worked around: fix the cause and run again, with the same checks.

  .\scripts\perf\phone-run.ps1 -RunId 1234567890 [-Serial <adb serial>] [-Out <dir>]
#>
param(
    [Parameter(Mandatory)][long]$RunId,
    [string]$Serial,
    [string]$Out
)

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot 'perf-common.ps1')

function Stop-PhoneRun {
    param([string]$Reason)
    Write-Host "PHONE RUN FAILED: $Reason"
    exit 1
}

function Invoke-Adb {
    param([string]$Serial, [string[]]$AdbArgs, [int]$TimeoutSeconds = 120)
    $a = if ($Serial) { @('-s', $Serial) + $AdbArgs } else { $AdbArgs }
    return Invoke-BoundedProcess 'adb' $a $TimeoutSeconds
}

try {
    $repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
    if (-not $Out) { $Out = "./perf-phone-$RunId" }
    New-Item -ItemType Directory -Force -Path $Out | Out-Null
    $Out = (Resolve-Path -LiteralPath $Out).Path

    # 1. Tools.
    if ($PSVersionTable.PSVersion.Major -lt 7) { Stop-PhoneRun "pwsh 7 is required, this is $($PSVersionTable.PSVersion)" }
    foreach ($tool in 'gh', 'adb') {
        if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) { Stop-PhoneRun "$tool is not on PATH" }
    }

    # 2. The artifacts of both sides.
    $sides = @{ 'perf-apk-arm64-head' = 'head'; 'perf-apk-arm64-v015' = 'v015' }
    foreach ($name in @(Get-PhoneArtifactNames)) {
        $side = $sides[$name]
        $dir = Join-Path $Out "apk/$side"
        $r = Invoke-BoundedProcess 'gh' @('run', 'download', "$RunId", '-n', $name, '-D', $dir) 600
        if ($r.ExitCode -ne 0) { Stop-PhoneRun "gh run download $RunId -n $name failed with exit $($r.ExitCode): $($r.Stderr.Trim())" }
        $err = Test-PhoneArtifactDir $dir $side
        if ($err) { Stop-PhoneRun $err }
    }

    # 3. The device.
    $devs = Invoke-Adb '' @('devices')
    if ($devs.ExitCode -ne 0) { Stop-PhoneRun "adb devices failed with exit $($devs.ExitCode): $($devs.Stderr.Trim())" }
    $attached = @($devs.Stdout -split "`r?`n" | Select-Object -Skip 1 | Where-Object { $_ -match '^\S+\s+device\b' } | ForEach-Object { ($_ -split '\s+')[0] })
    if ($Serial) {
        if ($attached -notcontains $Serial) { Stop-PhoneRun "device $Serial is not attached and authorised (adb devices lists: $($attached -join ', '))" }
    }
    else {
        if ($attached.Count -eq 0) { Stop-PhoneRun 'no device attached' }
        if ($attached.Count -gt 1) { Stop-PhoneRun "more than one device attached ($($attached -join ', ')); pass -Serial" }
        $Serial = $attached[0]
    }
    $abi = Invoke-Adb $Serial @('shell', 'getprop', 'ro.product.cpu.abilist')
    if ($abi.ExitCode -ne 0) { Stop-PhoneRun "getprop ro.product.cpu.abilist failed with exit $($abi.ExitCode): $($abi.Stderr.Trim())" }
    $abiErr = Test-PhoneAbiList $abi.Stdout.Trim()
    if ($abiErr) { Stop-PhoneRun $abiErr }

    # 4. Install both sides, then check the installed ids.
    $packages = @{ head = 'io.blazornative.shell'; v015 = 'io.blazornative.shell.v015' }
    foreach ($side in 'head', 'v015') {
        foreach ($apk in 'app.apk', 'test.apk') {
            $path = Join-Path $Out "apk/$side/$apk"
            $r = Invoke-Adb $Serial @('install', '-r', $path) 300
            if ($r.ExitCode -ne 0 -or $r.Stdout -notmatch 'Success') {
                Stop-PhoneRun "adb install -r $path failed with exit $($r.ExitCode): $($r.Stdout.Trim()) $($r.Stderr.Trim())"
            }
        }
    }
    $listed = Invoke-Adb $Serial @('shell', 'pm', 'list', 'packages')
    if ($listed.ExitCode -ne 0) { Stop-PhoneRun "pm list packages failed with exit $($listed.ExitCode): $($listed.Stderr.Trim())" }
    $installed = @($listed.Stdout -split "`r?`n" | ForEach-Object { $_.Trim() -replace '^package:', '' })
    foreach ($side in 'head', 'v015') {
        $pkg = $packages[$side]
        $idErr = Test-SideId $side $pkg 'Package'
        if ($idErr) { Stop-PhoneRun $idErr }
        foreach ($id in $pkg, "$pkg.test") {
            if ($installed -notcontains $id) { Stop-PhoneRun "side ${side}: $id is not installed after adb install" }
        }
    }

    # 5. The measurement.
    $data = Join-Path $Out 'data'
    & pwsh -NoProfile -File (Join-Path $PSScriptRoot 'interleave.ps1') -Platform android -Phases q1,boot,click -Runs 30 `
        -HeadMeta (Join-Path $Out 'apk/head/meta.json') -BaseMeta (Join-Path $Out 'apk/v015/meta.json') -Out $data -Serial $Serial
    if ($LASTEXITCODE -ne 0) { Stop-PhoneRun "interleave.ps1 failed with exit $LASTEXITCODE" }

    # 6. The report.
    & dotnet run --project (Join-Path $repo 'tools/BlazorNative.PerfReport') -c Release -- --input $data --out (Join-Path $Out 'report') --min-runs 30
    $reportExit = $LASTEXITCODE

    # 7. The device description, written whatever the report said.
    $lines = @()
    foreach ($q in @(@('model', 'getprop', 'ro.product.model'), @('android', 'getprop', 'ro.build.version.release'))) {
        $v = Invoke-Adb $Serial @('shell', $q[1], $q[2])
        $lines += "$($q[0]): $($v.Stdout.Trim())"
    }
    $bat = Invoke-Adb $Serial @('shell', 'dumpsys', 'battery')
    $lines += 'battery:'
    $lines += ($bat.Stdout -split "`r?`n" | ForEach-Object { '  ' + $_.TrimEnd() })
    [System.IO.File]::WriteAllText((Join-Path $Out 'device.txt'), (($lines -join "`n") + "`n"), (New-Object System.Text.UTF8Encoding($false)))

    if ($reportExit -ne 0) { Stop-PhoneRun "PerfReport exited with $reportExit" }
    Write-Host "PHONE RUN PASSED: $Out"
    exit 0
}
catch {
    Stop-PhoneRun $_.Exception.Message
}
