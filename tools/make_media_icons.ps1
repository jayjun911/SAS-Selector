# Generates transparent Material-style media icons from the mockup crops.
#   assets/skin-temp/mockup/{play,pause,prev,next}.png  ->  src/SasSelector.Mobile/Resources/Images/media_*.png
# The crops carry the panel's gray tint as background; the key below turns that background (and the
# dark glyph inside the white play/pause circle) transparent, so the icon adopts whatever tint the
# panel/bar has at runtime.
param(
    [string]$SourceDir = (Join-Path $PSScriptRoot '..\assets\skin-temp\mockup'),
    [string]$TargetDir = (Join-Path $PSScriptRoot '..\src\SasSelector.Mobile\Resources\Images'),
    [int]$Size = 96
)

Add-Type -AssemblyName System.Drawing

# name -> whether the icon is a filled white circle (glyph punched out) or a bare glyph
$icons = [ordered]@{
    'play.png'  = @{ out = 'media_play.png';  circle = $true }
    'pause.png' = @{ out = 'media_pause.png'; circle = $true }
    'prev.png'  = @{ out = 'media_prev.png';  circle = $false }
    'next.png'  = @{ out = 'media_next.png';  circle = $false }
}

function Test-Background([System.Drawing.Color]$c) {
    # The tint is neutral gray around 90/89/95 (never pure white / pure black).
    if ([math]::Abs($c.R - $c.G) -le 10 -and [math]::Abs($c.G - $c.B) -le 14) {
        $lum = ($c.R + $c.G + $c.B) / 3
        return ($lum -ge 60 -and $lum -le 130)
    }
    return $false
}

foreach ($entry in $icons.GetEnumerator()) {
    $srcPath = Join-Path $SourceDir $entry.Key
    if (-not (Test-Path $srcPath)) { Write-Warning "missing $srcPath"; continue }

    $src = [System.Drawing.Bitmap]::FromFile((Resolve-Path $srcPath))
    $w = $src.Width; $h = $src.Height

    # 1) build an alpha mask: white glyph = opaque, background and dark glyph interior = transparent
    $mask = New-Object 'bool[,]' $w, $h
    $minX = $w; $minY = $h; $maxX = -1; $maxY = -1
    for ($y = 0; $y -lt $h; $y++) {
        for ($x = 0; $x -lt $w; $x++) {
            $c = $src.GetPixel($x, $y)
            $keep = $false
            if (-not (Test-Background $c)) {
                $lum = ($c.R + $c.G + $c.B) / 3
                # white glyph (and the white circle of play/pause) stays; the dark glyph inside
                # the circle is punched out, exactly like Material's filled play button
                $keep = ($lum -ge 150)
            }
            $mask[$x, $y] = $keep
            if ($keep) {
                if ($x -lt $minX) { $minX = $x }
                if ($y -lt $minY) { $minY = $y }
                if ($x -gt $maxX) { $maxX = $x }
                if ($y -gt $maxY) { $maxY = $y }
            }
        }
    }

    if ($maxX -lt 0) { Write-Warning "no glyph found in $($entry.Key)"; $src.Dispose(); continue }

    # 2) square crop around the glyph, small padding, then scale to $Size
    $cx = ($minX + $maxX) / 2.0
    $cy = ($minY + $maxY) / 2.0
    $side = [math]::Max($maxX - $minX, $maxY - $minY) * 1.06
    $left = [int][math]::Max(0, [math]::Floor($cx - $side / 2))
    $top = [int][math]::Max(0, [math]::Floor($cy - $side / 2))
    $right = [int][math]::Min($w, [math]::Ceiling($cx + $side / 2))
    $bottom = [int][math]::Min($h, [math]::Ceiling($cy + $side / 2))

    $square = New-Object System.Drawing.Bitmap ($right - $left), ($bottom - $top), ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    for ($y = 0; $y -lt $square.Height; $y++) {
        for ($x = 0; $x -lt $square.Width; $x++) {
            $sx = $left + $x; $sy = $top + $y
            if ($sx -lt $w -and $sy -lt $h -and $mask[$sx, $sy]) {
                $square.SetPixel($x, $y, [System.Drawing.Color]::FromArgb(255, 255, 255, 255))
            }
        }
    }

    $out = New-Object System.Drawing.Bitmap $Size, $Size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($out)
    $g.InterpolationMode = 'HighQualityBicubic'
    $g.PixelOffsetMode = 'HighQuality'
    $g.DrawImage($square, 0, 0, $Size, $Size)
    $g.Dispose()
    $square.Dispose()
    $src.Dispose()

    $target = Join-Path (Resolve-Path $TargetDir) $entry.Value.out
    $out.Save($target, [System.Drawing.Imaging.ImageFormat]::Png)
    $out.Dispose()
    Write-Host ("{0} -> {1} ({2}x{2})" -f $entry.Key, $entry.Value.out, $Size)
}
