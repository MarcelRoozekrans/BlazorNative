# Scratch-only (19.6 Task 10): apply each mutant alone, run its Gradle filter, record, revert.
# scratch/mutants.txt lines: ID|filter[,filter...]|repeat   (ID BASE = no patch)
$ErrorActionPreference = 'Continue'
$root = (git rev-parse --show-toplevel)
Set-Location $root
$dll = Join-Path $root 'samples/BlazorNative.SampleApp/bin/Release/net10.0/win-x64/publish/BlazorNative.Runtime.dll'
$di = Get-Item $dll
Write-Host "DLLSTAMP $($di.LastWriteTimeUtc.ToString('o')) size=$($di.Length) now=$((Get-Date).ToUniversalTime().ToString('o')) head=$(git rev-parse HEAD) headtime=$(git log -1 --format=%cI)"
$out = Join-Path $root 'scratch-results'
New-Item -ItemType Directory -Force $out | Out-Null
$lines = Get-Content (Join-Path $root 'scratch/mutants.txt') | Where-Object { $_ -and -not $_.StartsWith('#') }
foreach ($line in $lines) {
  $id, $filters, $repeat = $line.Split('|')
  if (-not $repeat) { $repeat = 1 }
  $patch = Join-Path $root "scratch/mutants/$id.patch"
  for ($k = 1; $k -le [int]$repeat; $k++) {
    $tag = "$id#$k"
    if ($id -ne 'BASE' -and $id -notlike 'COMMITTED*') {
      git apply --verbose $patch
      if ($LASTEXITCODE -ne 0) { Write-Host "RESULT $tag APPLYFAIL"; continue }
    }
    Push-Location src/BlazorNative.Jni
    Remove-Item build/test-results/testDebugUnitTest -Recurse -Force -ErrorAction SilentlyContinue
    $targs = @(); foreach ($f in $filters.Split(',')) { $targs += '--tests'; $targs += $f }
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    .\gradlew.bat testDebugUnitTest @targs 2>&1 | Tee-Object -FilePath (Join-Path $out "$tag.log") | Select-Object -Last 40
    $gexit = $LASTEXITCODE
    $sw.Stop()
    $xmls = @(Get-ChildItem build/test-results/testDebugUnitTest/*.xml -ErrorAction SilentlyContinue)
    Write-Host "RUN $tag gradleExit=$gexit xmls=$($xmls.Count) seconds=$([int]$sw.Elapsed.TotalSeconds)"
    if ($xmls.Count -eq 0) { Write-Host "RESULT $tag NOXML (compile failure?)" }
    $d = Join-Path $out $tag; New-Item -ItemType Directory -Force $d | Out-Null
    foreach ($x in $xmls) {
      Copy-Item $x $d
      foreach ($c in ([xml](Get-Content $x -Raw)).testsuite.testcase) {
        $fail = $c.failure; if (-not $fail) { $fail = $c.error }
        if ($fail) {
          $text = if ($fail.'#text') { $fail.'#text' } else { "$fail" }
          $msg = ($fail.message -split "`n")[0]
          $simple = ($c.classname -split '\.')[-1]
          $frame = ($text -split "`n" | Where-Object { $_ -match "$simple\.kt:\d+" } | Select-Object -First 1)
          Write-Host "RESULT $tag FAIL $($c.classname).$($c.name) :: $msg :: $($frame.Trim())"
        } elseif ($c.skipped) {
          Write-Host "RESULT $tag SKIP $($c.classname).$($c.name)"
        } else {
          Write-Host "RESULT $tag PASS $($c.classname).$($c.name)"
        }
      }
    }
    Pop-Location
    if ($id -ne 'BASE' -and $id -notlike 'COMMITTED*') {
      git apply -R $patch
      if ($LASTEXITCODE -ne 0) { Write-Host "RESULT $tag REVERTFAIL"; git checkout -- src templates }
    }
    $dirty = git status --porcelain -- src templates
    if ($dirty) { Write-Host "DIRTY after $tag : $dirty" }
  }
}
Write-Host "LOOP DONE"
