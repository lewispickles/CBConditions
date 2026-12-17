# Generates src/WidgetMaster/Assets/app.ico (four widget tiles on a dark rounded square).
# Run with Windows PowerShell 5.1:  powershell -File tools\make-icon.ps1
Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'

$out = Join-Path $PSScriptRoot '..\src\WidgetMaster\Assets\app.ico'
New-Item -ItemType Directory -Force (Split-Path $out) | Out-Null

function New-RoundRect([single]$x, [single]$y, [single]$w, [single]$h, [single]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $p.AddArc($x, $y, 2*$r, 2*$r, 180, 90)
    $p.AddArc($x + $w - 2*$r, $y, 2*$r, 2*$r, 270, 90)
    $p.AddArc($x + $w - 2*$r, $y + $h - 2*$r, 2*$r, 2*$r, 0, 90)
    $p.AddArc($x, $y + $h - 2*$r, 2*$r, 2*$r, 90, 90)
    $p.CloseFigure()
    return $p
}

function New-IconPng([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([System.Drawing.Color]::Transparent)
    $s = $size / 256.0

    # Dark tile
    $pad = 8 * $s
    $bgPath = New-RoundRect $pad $pad ($size - 2*$pad) ($size - 2*$pad) (56 * $s)
    $bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.PointF 0,0), (New-Object System.Drawing.PointF $size,$size), ([System.Drawing.Color]::FromArgb(255,28,36,46)), ([System.Drawing.Color]::FromArgb(255,10,14,19))
    $g.FillPath($bg, $bgPath)

    # 2x2 widget tiles with a teal -> violet gradient; the top-left one is taller (like a widget column)
    $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush (New-Object System.Drawing.PointF (40*$s),(40*$s)), (New-Object System.Drawing.PointF (216*$s),(216*$s)), ([System.Drawing.Color]::FromArgb(255,94,234,212)), ([System.Drawing.Color]::FromArgb(255,167,139,250))
    $gap = 14 * $s; $x0 = 52 * $s; $y0 = 52 * $s; $w = (152 * $s - $gap) / 2; $r = 14 * $s
    $tiles = @(
        @($x0, $y0, $w, ($w * 1.25)),
        @(($x0 + $w + $gap), $y0, $w, ($w * 0.75)),
        @($x0, ($y0 + $w * 1.25 + $gap), $w, ($w * 0.75)),
        @(($x0 + $w + $gap), ($y0 + $w * 0.75 + $gap), $w, ($w * 1.25))
    )
    foreach ($t in $tiles) { $g.FillPath($grad, (New-RoundRect $t[0] $t[1] $t[2] $t[3] $r)) }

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
