# Draws the app icon (two overlapping monitors, one per profile) and writes
# src/DisplayDeck/Assets/app.ico, a 256 px Assets/app.png for in-app images, and docs/icon.png for the README.
# Run from the repo root:  pwsh tools/make-icon.ps1
Add-Type -AssemblyName System.Drawing
$ErrorActionPreference = 'Stop'

function New-RoundRect([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $p = [System.Drawing.Drawing2D.GraphicsPath]::new()
    $d = 2 * $r
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    $p
}

function C([string]$hex) { [System.Drawing.ColorTranslator]::FromHtml($hex) }

# One monitor in 256-unit design space. $small simplifies for tiny sizes.
function Draw-Monitor($g, [float]$x, [float]$y, [float]$w, [float]$h, [string]$top, [string]$bottom, [bool]$stand, [bool]$small) {
    $r = [Math]::Max(6, $h * 0.13)
    $bezel = New-RoundRect $x $y $w $h $r
    $g.FillPath([System.Drawing.SolidBrush]::new((C '#2B303B')), $bezel)
    $g.DrawPath([System.Drawing.Pen]::new((C '#5B6577'), ($small ? 8 : 4)), $bezel)
    $inset = $small ? 12 : 11
    $sx = $x + $inset; $sy = $y + $inset; $sw = $w - 2 * $inset; $sh = $h - 2 * $inset
    $screen = New-RoundRect $sx $sy $sw $sh ([Math]::Max(3, $r - $inset * 0.6))
    $grad = [System.Drawing.Drawing2D.LinearGradientBrush]::new(
        [System.Drawing.PointF]::new($sx, $sy), [System.Drawing.PointF]::new($sx + $sw, $sy + $sh), (C $top), (C $bottom))
    $g.FillPath($grad, $screen)
    if (-not $small) {
        # soft highlight across the top-left of the screen
        $hl = [System.Drawing.Drawing2D.GraphicsPath]::new()
        $hl.AddPolygon([System.Drawing.PointF[]]@(
            [System.Drawing.PointF]::new($sx, $sy), [System.Drawing.PointF]::new($sx + $sw * 0.55, $sy),
            [System.Drawing.PointF]::new($sx + $sw * 0.30, $sy + $sh), [System.Drawing.PointF]::new($sx, $sy + $sh)))
        $old = $g.Clip; $g.SetClip($screen)
        $g.FillPath([System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(36, 255, 255, 255)), $hl)
        $g.Clip = $old
    }
    if ($stand) {
        $cx = $x + $w / 2
        $neckW = $w * 0.15; $neckH = $small ? 20 : 22
        $g.FillRectangle([System.Drawing.SolidBrush]::new((C '#5B6577')), $cx - $neckW / 2, $y + $h, $neckW, $neckH)
        $baseW = $w * 0.52; $baseH = $small ? 16 : 14
        $base = New-RoundRect ($cx - $baseW / 2) ($y + $h + $neckH - 2) $baseW $baseH ($baseH / 2)
        $g.FillPath([System.Drawing.SolidBrush]::new((C '#5B6577')), $base)
    }
}

function Render([int]$size) {
    $bmp = [System.Drawing.Bitmap]::new($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'; $g.CompositingQuality = 'HighQuality'
    $g.Clear([System.Drawing.Color]::Transparent)
    $g.ScaleTransform($size / 256.0, $size / 256.0)
    $small = $size -le 24
    if ($small) {
        # Tiny sizes: the same two monitors, larger and with fewer details.
        Draw-Monitor $g 4 18 156 116 '#C4B5FD' '#7C3AED' $false $true
        Draw-Monitor $g 70 74 182 136 '#7DD3FC' '#0067C0' $true $true
    } else {
        Draw-Monitor $g 12 30 160 112 '#C4B5FD' '#7C3AED' $false $false
        Draw-Monitor $g 66 78 180 132 '#7DD3FC' '#0067C0' $true $false
    }
    $g.Dispose()
    $bmp
}

$root = Split-Path $PSScriptRoot -Parent
$assets = Join-Path $root 'src/DisplayDeck/Assets'
New-Item -ItemType Directory -Force $assets | Out-Null

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$pngs = foreach ($s in $sizes) {
    $b = Render $s
    $ms = [System.IO.MemoryStream]::new()
    $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    if ($s -eq 256) {
        $b.Save((Join-Path $root 'docs/icon.png'), [System.Drawing.Imaging.ImageFormat]::Png)
        # WPF shows an .ico's first (16 px) image when scaled, so in-app images use this PNG.
        $b.Save((Join-Path $assets 'app.png'), [System.Drawing.Imaging.ImageFormat]::Png)
    }
    $b.Dispose()
    , $ms.ToArray()
}

# ICO container with PNG-compressed entries (supported since Windows Vista).
$out = [System.IO.MemoryStream]::new()
$w = [System.IO.BinaryWriter]::new($out)
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $len = $pngs[$i].Length
    $w.Write([byte]($s -ge 256 ? 0 : $s)); $w.Write([byte]($s -ge 256 ? 0 : $s))
    $w.Write([byte]0); $w.Write([byte]0); $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$len); $w.Write([uint32]$offset)
    $offset += $len
}
foreach ($p in $pngs) { $w.Write($p) }
$w.Flush()
[System.IO.File]::WriteAllBytes((Join-Path $assets 'app.ico'), $out.ToArray())
"Wrote $(Join-Path $assets 'app.ico') and docs/icon.png"
