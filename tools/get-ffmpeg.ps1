# Downloads an LGPL ffmpeg build into tools\ffmpeg (gitignored).
# Used locally and by CI before publish; the app also finds ffmpeg on PATH.
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$dest = Join-Path $root 'tools\ffmpeg'
New-Item -ItemType Directory -Force $dest | Out-Null
if (Test-Path (Join-Path $dest 'ffmpeg.exe')) {
    Write-Host 'ffmpeg already present'
    exit 0
}
$url = 'https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-lgpl.zip'
$zip = Join-Path $env:TEMP 'ffmpeg-lgpl.zip'
Write-Host "Downloading $url"
Invoke-WebRequest -Uri $url -OutFile $zip
$hash = (Get-FileHash $zip -Algorithm SHA256).Hash
Write-Host "SHA256 $hash"
Expand-Archive $zip -DestinationPath (Join-Path $env:TEMP 'ffmpeg-lgpl') -Force
$exe = Get-ChildItem (Join-Path $env:TEMP 'ffmpeg-lgpl') -Recurse -Filter 'ffmpeg.exe' | Select-Object -First 1
if (-not $exe) { throw 'ffmpeg.exe not found in archive' }
Copy-Item $exe.FullName (Join-Path $dest 'ffmpeg.exe') -Force
@"
FFmpeg (LGPL build) is used as a separate process for FM radio stream decoding.
Source: https://github.com/BtbN/FFmpeg-Builds (win64-lgpl)
License: GNU Lesser General Public License v2.1 or later.
FFmpeg source code: https://ffmpeg.org/download.html
Archive SHA256 at download time: $hash
"@ | Set-Content (Join-Path $dest 'FFMPEG-NOTICE.txt') -Encoding UTF8
Write-Host "Installed to $dest"
