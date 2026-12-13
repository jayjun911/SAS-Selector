param(
    [string]$SourcePath = (Join-Path $PSScriptRoot "sas-selector-icon_2230.png"),
    [string]$OutIcoPath = (Join-Path $PSScriptRoot "app.ico"),
    [string]$OutPreviewPng = (Join-Path $PSScriptRoot "app-256.png")
)

Add-Type -AssemblyName System.Drawing

$outDir = Split-Path -Parent $OutIcoPath
if (-not (Test-Path $outDir)) { New-Item -ItemType Directory -Path $outDir -Force | Out-Null }

$src = [System.Drawing.Bitmap]::FromFile($SourcePath)
try {
    $w = $src.Width
    $h = $src.Height

    # Detect non-white bezel bounding box
    $minX = $w; $minY = $h; $maxX = 0; $maxY = 0
    for ($y = 0; $y -lt $h; $y += 2) {
        for ($x = 0; $x -lt $w; $x += 2) {
            $c = $src.GetPixel($x, $y)
            if ($c.R -lt 235 -or $c.G -lt 235 -or $c.B -lt 235) {
                if ($x -lt $minX) { $minX = $x }
                if ($x -gt $maxX) { $maxX = $x }
                if ($y -lt $minY) { $minY = $y }
                if ($y -gt $maxY) { $maxY = $y }
            }
        }
    }

    $cropW = $maxX - $minX + 1
    $cropH = $maxY - $minY + 1
    # Inset slightly inside detected bezel edges so no outer white fringe enters the icon
    $trim = 8.0
    $srcRect = New-Object System.Drawing.RectangleF(($minX + $trim), ($minY + $trim), ($cropW - $trim * 2.0), ($cropH - $trim * 2.0))

    # Create 256x256 master with rounded bezel transparency
    $master = New-Object System.Drawing.Bitmap(256, 256, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($master)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)

    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $r = 34.0
    $d = $r * 2.0
    $pad = 2.0
    $sz = 256.0 - ($pad * 2.0)
    $path.AddArc($pad, $pad, $d, $d, 180, 90)
    $path.AddArc($pad + $sz - $d, $pad, $d, $d, 270, 90)
    $path.AddArc($pad + $sz - $d, $pad + $sz - $d, $d, $d, 0, 90)
    $path.AddArc($pad, $pad + $sz - $d, $d, $d, 90, 90)
    $path.CloseFigure()

    $g.SetClip($path)
    $destRect = New-Object System.Drawing.RectangleF($pad, $pad, $sz, $sz)
    $g.DrawImage($src, $destRect, $srcRect, [System.Drawing.GraphicsUnit]::Pixel)
    $g.ResetClip()

    # Subtle outer border stroke for crispness on dark & light taskbars
    $pen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(70, 255, 255, 255), 1.5)
    $g.DrawPath($pen, $path)
    $pen.Dispose()
    $path.Dispose()
    $g.Dispose()

    $master.Save($OutPreviewPng, [System.Drawing.Imaging.ImageFormat]::Png)

    $sizes = @(256, 128, 64, 48, 32, 24, 16)
    $frames = New-Object System.Collections.Generic.List[byte[]]

    foreach ($s in $sizes) {
        $bmp = New-Object System.Drawing.Bitmap($s, $s, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $bg = [System.Drawing.Graphics]::FromImage($bmp)
        $bg.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $bg.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $bg.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $bg.Clear([System.Drawing.Color]::Transparent)
        $bg.DrawImage($master, 0, 0, $s, $s)
        $bg.Dispose()

        $ms = New-Object System.IO.MemoryStream
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        $frames.Add($ms.ToArray())
        $ms.Dispose()
        $bmp.Dispose()
    }
    $master.Dispose()

    # Write standard multi-resolution ICO with PNG-encoded payloads
    $fs = [System.IO.File]::Create($OutIcoPath)
    $bw = New-Object System.IO.BinaryWriter($fs)
    $bw.Write([uint16]0) # Reserved
    $bw.Write([uint16]1) # Type: 1 = ICO
    $bw.Write([uint16]$sizes.Count)

    $offset = 6 + (16 * $sizes.Count)
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $s = $sizes[$i]
        $data = $frames[$i]
        $dimByte = if ($s -ge 256) { [byte]0 } else { [byte]$s }
        $bw.Write($dimByte)            # Width
        $bw.Write($dimByte)            # Height
        $bw.Write([byte]0)             # Color count
        $bw.Write([byte]0)             # Reserved
        $bw.Write([uint16]1)           # Planes
        $bw.Write([uint16]32)          # Bit count
        $bw.Write([uint32]$data.Length)# Bytes in res
        $bw.Write([uint32]$offset)     # Image offset
        $offset += $data.Length
    }
    foreach ($data in $frames) {
        $bw.Write($data)
    }
    $bw.Flush()
    $bw.Dispose()
    $fs.Dispose()

    Write-Output "Generated $OutIcoPath ($($sizes -join ', ')px) from crop ${cropW}x${cropH} at ($minX,$minY)"
}
finally {
    $src.Dispose()
}
