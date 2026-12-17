# Generates src/CBConditions/Assets/app.ico (radio-wave glyph on a dark rounded tile).
# Run with Windows PowerShell 5.1:  powershell -File tools\make-icon.ps1
Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'

$out = Join-Path $PSScriptRoot '..\src\CBConditions\Assets\app.ico'
New-Item -ItemType Directory -Force (Split-Path $out) | Out-Null

function New-IconPng([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([System.Drawing.Color]::Transparent)
    $s = $size / 256.0

    # Rounded tile
    $r = 56 * $s; $pad = 8 * $s; $w = $size - 2 * $pad
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddArc($pad, $pad, 2*$r, 2*$r, 180, 90)
    $path.AddArc($pad + $w - 2*$r, $pad, 2*$r, 2*$r, 270, 90)
    $path.AddArc($pad + $w - 2*$r, $pad + $w - 2*$r, 2*$r, 2*$r, 0, 90)
    $path.AddArc($pad, $pad + $w - 2*$r, 2*$r, 2*$r, 90, 90)
    $path.CloseFigure()
    $bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.PointF 0,0), (New-Object System.Drawing.PointF $size,$size), ([System.Drawing.Color]::FromArgb(255,26,34,44)), ([System.Drawing.Color]::FromArgb(255,10,14,19))
    $g.FillPath($bg, $path)

    $teal = [System.Drawing.Color]::FromArgb(255,94,234,212)
    $cx = 128 * $s; $cy = 112 * $s

    # Waves either side of the antenna tip
    foreach ($i in 1..3) {
        $rad = (22 + 26 * $i) * $s
        $alpha = 255 - ($i - 1) * 60
        $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb($alpha, 94, 234, 212)), ([Math]::Max(1.5, 14 * $s))
        $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
        $g.DrawArc($pen, $cx - $rad, $cy - $rad, 2*$rad, 2*$rad, -40, 80)
        $g.DrawArc($pen, $cx - $rad, $cy - $rad, 2*$rad, 2*$rad, 140, 80)
    }

    # Antenna mast + base
    $mast = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255,241,245,249)), ([Math]::Max(1.5, 14 * $s))
    $mast.StartCap = 'Round'; $mast.EndCap = 'Round'
    $g.DrawLine($mast, $cx, $cy, $cx, 206 * $s)
    $g.DrawLine($mast, $cx - 30 * $s, 206 * $s, $cx + 30 * $s, 206 * $s)
    $tip = New-Object System.Drawing.SolidBrush $teal
    $d = 30 * $s
    $g.FillEllipse($tip, $cx - $d/2, $cy - $d/2, $d, $d)

    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    return ,$ms.ToArray()
}

$sizes = 16, 24, 32, 48, 64, 128, 256
$pngs = $sizes | ForEach-Object { ,(New-IconPng $_) }

$fs = [System.IO.File]::Create($out)
$bw = New-Object System.IO.BinaryWriter $fs
$bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $sz = $sizes[$i]; $len = $pngs[$i].Length
    $b = if ($sz -ge 256) { 0 } else { $sz }
    $bw.Write([byte]$b); $bw.Write([byte]$b); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([UInt16]1); $bw.Write([UInt16]32)
    $bw.Write([UInt32]$len); $bw.Write([UInt32]$offset)
    $offset += $len
}
foreach ($p in $pngs) { $bw.Write($p) }
$bw.Close()
Write-Host "Wrote $out"
