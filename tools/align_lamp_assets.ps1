Add-Type -AssemblyName System.Drawing

function Get-RowMeans([System.Drawing.Bitmap]$im) {
    $rows = New-Object 'double[]' $im.Height
    for ($y = 0; $y -lt $im.Height; $y++) {
        $s = 0.0
        for ($x = 0; $x -lt $im.Width; $x++) {
            $q = $im.GetPixel($x, $y)
            $s += ($q.R + $q.G + $q.B) / 3.0
        }
        $rows[$y] = $s / $im.Width
    }
    return $rows
}

function Get-TopEdge($rows, $from, $to) {
    $best = 0.0; $bestY = $from
    for ($y = $from + 1; $y -lt $to; $y++) {
        $g = [Math]::Abs($rows[$y] - $rows[$y - 1])
        if ($g -gt $best) { $best = $g; $bestY = $y }
    }
    return $bestY
}

# Aligns the lit artwork so its plate sits exactly where the off artwork's plate is.
function Align-Asset($onPath, $offPath, $outPath) {
    $off = [System.Drawing.Bitmap]::FromFile((Resolve-Path $offPath))
    $on = [System.Drawing.Bitmap]::FromFile((Resolve-Path $onPath))

    $offRows = Get-RowMeans $off
    $onRows = Get-RowMeans $on
    $edgeOff = Get-TopEdge $offRows 4 ([int]($off.Height * 0.6))
    $edgeOn = Get-TopEdge $onRows 4 ([int]($on.Height * 0.6))

    # Normalise to the off canvas height before comparing (power-on ships at a different size).
    $scale = $off.Height / $on.Height
    # Move the lit plate DOWN by the difference so both top edges coincide.
    $shift = [int][Math]::Round($edgeOff - ($edgeOn * $scale))
    Write-Output "$([IO.Path]::GetFileName($onPath)): edge=$edgeOn (scaled $([int]($edgeOn*$scale))) vs off edge=$edgeOff -> shift=$shift"

    $canvas = New-Object System.Drawing.Bitmap($off.Width, $off.Height)
    $g = [System.Drawing.Graphics]::FromImage($canvas)
    $g.Clear($on.GetPixel(0, 0))
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    # Move the lit plate down by $shift so it sits on the same baseline as the unlit one.
    $g.DrawImage($on, (New-Object System.Drawing.Rectangle(0, $shift, $off.Width, $off.Height)))
    $g.Dispose()

    $tmp = "$outPath.tmp.png"
    $canvas.Save($tmp, [System.Drawing.Imaging.ImageFormat]::Png)
    $canvas.Dispose()
    $on.Dispose()
    $off.Dispose()

    Move-Item -LiteralPath $tmp -Destination $outPath -Force
}

$root = 'C:\Code\SAS-Selector\assets\skin'
if (-not (Test-Path "$root\_orig")) { New-Item -ItemType Directory -Path "$root\_orig" | Out-Null }
Copy-Item "$root\lamp-on.png" "$root\_orig\lamp-on.png" -Force
Copy-Item "$root\power-on.png" "$root\_orig\power-on.png" -Force

Align-Asset "$root\lamp-on.png" "$root\lamp-off.png" "$root\lamp-on.png"
Align-Asset "$root\power-on.png" "$root\power-off.png" "$root\power-on.png"

foreach ($n in 'lamp-on.png', 'lamp-off.png', 'power-on.png', 'power-off.png') {
    $im = [System.Drawing.Bitmap]::FromFile("$root\$n")
    Write-Output "$n now $($im.Width)x$($im.Height)"
    $im.Dispose()
}
