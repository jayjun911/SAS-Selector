# One-shot back-out of the 2026-12-13 rack-detailing + lit-art experiments.
#
# The two XAML changes are already reverted in the working tree, but the bitmap art and the published
# build still carry the experiment. This script restores the original 12/11 artwork, removes the
# experiment tooling, rebuilds + republishes the desktop app and reports the adb installation.
#
#   powershell -NoProfile -ExecutionPolicy Bypass -File tools\backout_glow_and_detail.ps1
#
# Open a NEW terminal first if the current one is wedged.

$ErrorActionPreference = 'Stop'
$root = 'C:\Code\SAS-Selector'
$skin = Join-Path $root 'assets\skin'
$orig = Join-Path $skin '_orig'
$mobile = Join-Path $root 'src\SasSelector.Mobile\Resources\Images'

Set-Location $root

# 1) original lit artwork (kept by the earlier alignment script)
foreach ($name in 'lamp-on', 'power-on') {
    $src = Join-Path $orig ($name + '.png')
    if (Test-Path -LiteralPath $src) {
        Copy-Item -LiteralPath $src -Destination (Join-Path $skin ($name + '.png')) -Force
        Write-Output ("restored desktop  {0}.png" -f $name)
    }
    else {
        Write-Output ("WARN: missing backup for {0}.png" -f $name)
    }
}

# 2) mobile mirrors the same originals (amber lamp / green button)
Copy-Item -LiteralPath (Join-Path $skin 'lamp-on.png')  -Destination (Join-Path $mobile 'lamp_on.png')  -Force
Copy-Item -LiteralPath (Join-Path $skin 'power-on.png') -Destination (Join-Path $mobile 'chain_on.png') -Force
Write-Output 'restored mobile   lamp_on.png / chain_on.png'

# 3) drop the experiment tooling, the backups and the gitignore entry they needed
Remove-Item -LiteralPath (Join-Path $root 'tools\rebuild_lit_assets.ps1') -Force -ErrorAction SilentlyContinue
Remove-Item -LiteralPath (Join-Path $root 'tools\preview_rack_detail.ps1') -Force -ErrorAction SilentlyContinue
Remove-Item -LiteralPath $orig -Recurse -Force -ErrorAction SilentlyContinue

$gitignore = Join-Path $root '.gitignore'
if (Test-Path -LiteralPath $gitignore) {
    $text = [IO.File]::ReadAllText($gitignore)
    $text = [Text.RegularExpressions.Regex]::Replace($text, "(\r?\n)?# lamp/power artwork backups produced by tools/rebuild_lit_assets\.ps1\r?\nassets/skin/_orig/\r?\n?", "`r`n")
    [IO.File]::WriteAllText($gitignore, $text, (New-Object Text.UTF8Encoding($false)))
}
Write-Output 'removed experiment tooling + backups'

# 4) rebuild + republish so publish\ui-scale matches the source again
dotnet build (Join-Path $root 'src\SasSelector.App\SasSelector.App.csproj') -c Release --nologo
dotnet publish (Join-Path $root 'src\SasSelector.App\SasSelector.App.csproj') -c Release -r win-x64 --self-contained true -o (Join-Path $root 'publish\ui-scale') --nologo
Write-Output 'desktop rebuilt + republished'

# 5) adb (installed outside PATH)
$adb = Join-Path $env:LOCALAPPDATA 'Android\Sdk\platform-tools\adb.exe'
if (Test-Path -LiteralPath $adb) {
    Write-Output ("adb: {0}" -f $adb)
    & $adb version
    & $adb devices
}
else {
    Write-Output 'adb not found at the usual SDK path'
}

Write-Output 'done - restart the app from publish\ui-scale\SAS-Selector.exe'
