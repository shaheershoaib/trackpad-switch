# Draws assets/TrackpadSwitch.ico and assets/icon.png: a trackpad with a switch arrow on it.
Add-Type -AssemblyName System.Drawing
$out = Join-Path (Split-Path $PSScriptRoot) 'assets'
New-Item -ItemType Directory -Force $out | Out-Null

function New-Rounded([single]$x, [single]$y, [single]$w, [single]$h, [single]$d) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $p.AddArc($x, $y, $d, $d, 180, 90); $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90); $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure(); return $p
}

function New-Picture([int]$s) {
    $bmp = New-Object System.Drawing.Bitmap $s, $s
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'
    $u = $s / 32.0
    $pad = New-Rounded (2 * $u) (5 * $u) (28 * $u) (22 * $u) (8 * $u)
    $fill = New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::FromArgb(246, 246, 248))
    $edge = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(96, 96, 104)), (1.6 * $u)
    $g.FillPath($fill, $pad); $g.DrawPath($edge, $pad)
    # Two opposite arrows: the trackpad moves back and forth.
    $ink = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(64, 64, 72)), (2.2 * $u)
    $ink.StartCap = 'Round'; $ink.EndCap = 'Round'; $ink.LineJoin = 'Round'
    $g.DrawLines($ink, [System.Drawing.PointF[]]@([System.Drawing.PointF]::new(9 * $u, 13 * $u), [System.Drawing.PointF]::new(23 * $u, 13 * $u), [System.Drawing.PointF]::new(20 * $u, 10 * $u)))
    $g.DrawLines($ink, [System.Drawing.PointF[]]@([System.Drawing.PointF]::new(23 * $u, 19 * $u), [System.Drawing.PointF]::new(9 * $u, 19 * $u), [System.Drawing.PointF]::new(12 * $u, 22 * $u)))
    $g.Dispose()
    return $bmp
}

$images = foreach ($s in 16, 20, 24, 32, 48, 64, 256) {
    $b = New-Picture $s
    $m = New-Object System.IO.MemoryStream
    $b.Save($m, [System.Drawing.Imaging.ImageFormat]::Png)
    if ($s -eq 256) { $b.Save((Join-Path $out 'icon.png'), [System.Drawing.Imaging.ImageFormat]::Png) }
    [pscustomobject]@{ Size = $s; Bytes = $m.ToArray() }
}
$w = New-Object System.IO.BinaryWriter ([System.IO.File]::Create((Join-Path $out 'TrackpadSwitch.ico')))
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$images.Count)
$offset = 6 + 16 * $images.Count
foreach ($i in $images) {
    $w.Write([byte]($i.Size % 256)); $w.Write([byte]($i.Size % 256)); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$i.Bytes.Length); $w.Write([uint32]$offset)
    $offset += $i.Bytes.Length
}
foreach ($i in $images) { $w.Write([byte[]]$i.Bytes) }
$w.Close()
