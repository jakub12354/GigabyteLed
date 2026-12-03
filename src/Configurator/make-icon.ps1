# Generuje app.ico (16/24/32/48/64/256 px) - ciemny kafelek z trzema świecącymi strefami.
param([string]$Out = (Join-Path $PSScriptRoot 'app.ico'))
Add-Type -AssemblyName System.Drawing

function New-Frame([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $g.Clear([System.Drawing.Color]::Transparent)
    $r = [Math]::Max(2, $size * 0.22)
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $w = $size - 1
    $path.AddArc(0, 0, $r, $r, 180, 90); $path.AddArc($w - $r, 0, $r, $r, 270, 90)
    $path.AddArc($w - $r, $w - $r, $r, $r, 0, 90); $path.AddArc(0, $w - $r, $r, $r, 90, 90); $path.CloseFigure()
    $g.FillPath((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 28, 29, 33))), $path)

    $colors = @([System.Drawing.Color]::FromArgb(255, 255, 90, 0), [System.Drawing.Color]::FromArgb(255, 255, 140, 40), [System.Drawing.Color]::FromArgb(255, 255, 196, 120))
    $pad = $size * 0.16; $gap = $size * 0.05
    $zw = ($size - 2 * $pad - 2 * $gap) / 3
    $zh = $size * 0.30; $top = $size * 0.30
    for ($i = 0; $i -lt 3; $i++) {
        $x = $pad + $i * ($zw + $gap)
        $g.FillRectangle((New-Object System.Drawing.SolidBrush $colors[$i]), [float]$x, [float]$top, [float]$zw, [float]$zh)
    }
    # lightbar
    $g.FillRectangle((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(255, 255, 122, 26))), [float]$pad, [float]($size * 0.72), [float]($size - 2 * $pad), [float][Math]::Max(1, $size * 0.07))
    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    , $ms.ToArray()
}

$sizes = 16, 24, 32, 48, 64, 256
$frames = foreach ($s in $sizes) { , (New-Frame $s) }
$fs = [System.IO.File]::Create($Out)
$bw = New-Object System.IO.BinaryWriter $fs
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $d = $frames[$i]
    $bw.Write([byte]($s % 256)); $bw.Write([byte]($s % 256)); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([uint16]1); $bw.Write([uint16]32); $bw.Write([uint32]$d.Length); $bw.Write([uint32]$offset)
    $offset += $d.Length
}
foreach ($d in $frames) { $bw.Write($d) }
$bw.Dispose()
"zapisano $Out"
