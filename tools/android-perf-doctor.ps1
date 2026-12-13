#requires -Version 5.1
<#
.SYNOPSIS
    Reports (and optionally clears) the Android Mono debug properties that make every .NET app on the
    device catastrophically slow.

.DESCRIPTION
    `debug.mono.log` with the value `all` (or anything containing `gref`/`lref`/`assembly`) turns on
    Mono's global/local reference logging. Every Java view created at runtime then writes several log
    lines to logd, which is a *synchronous* socket write - startup goes from ~2s to 25-60s and the CPU
    is pinned at 100%. It is device wide, so Release/AOT builds are hit exactly the same.

    This was the real cause of the "MAUI view creation costs 0.3-0.5s per view" mystery on the Y700.

.EXAMPLE
    powershell -File tools/android-perf-doctor.ps1
    powershell -File tools/android-perf-doctor.ps1 -Clear
#>
param(
    [switch]$Clear
)

$adb = Join-Path $env:LOCALAPPDATA 'Android\Sdk\platform-tools\adb.exe'
if (-not (Test-Path $adb)) {
    $adb = 'adb'
}

$props = 'debug.mono.log', 'debug.mono.env', 'debug.mono.profile', 'mono.debug', 'debug.mono.max_grefc'
$dirty = $false

foreach ($name in $props) {
    $value = (& $adb shell getprop $name 2>$null)
    $value = if ($null -eq $value) { '' } else { ($value -join '').Trim() }

    if ($value -in @('', 'none', '[]')) {
        Write-Host ("  {0,-22} {1}" -f $name, '(empty)') -ForegroundColor DarkGray
        continue
    }

    $dirty = $true
    $bad = $name -eq 'debug.mono.log' -and $value -ne 'default'
    Write-Host ("  {0,-22} {1}" -f $name, $value) -ForegroundColor ($(if ($bad) { 'Red' } else { 'Yellow' }))
}

if ($dirty -and $Clear) {
    # `setprop name none` disables every Mono logging category; the value is read at process start,
    # so the app must be restarted afterwards (force-stop is enough, no reinstall needed).
    foreach ($name in $props) {
        & $adb shell "setprop $name none" | Out-Null
    }

    Write-Host ''
    Write-Host 'Cleared. Force-stop the app (or reboot) before measuring again.' -ForegroundColor Green
}
elseif ($dirty) {
    Write-Host ''
    Write-Host 'Mono debug logging is ON for the whole device - this alone explains a 10-30x slower startup.' -ForegroundColor Red
    Write-Host 'Run again with -Clear, then force-stop the app.' -ForegroundColor Yellow
}
else {
    Write-Host ''
    Write-Host 'Device is clean.' -ForegroundColor Green
}
