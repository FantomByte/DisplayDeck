# Draws the Stream Deck plugin images into src/DisplayDeck/StreamDeck/images.
# Run from the repository root: pwsh tools/make-streamdeck-images.ps1
Add-Type -AssemblyName System.Drawing
$out = Join-Path $PSScriptRoot '..\src\DisplayDeck\StreamDeck\images'
New-Item -ItemType Directory -Force $out | Out-Null
$out = (Resolve-Path $out).Path

function New-RoundRect([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $p.AddArc($x, $y, $d, $d, 180, 90); $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90); $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure(); $p
}

# A monitor glyph centred in the upper part of a square, scaled to $size.
function Draw-Monitor($g, [int]$size, [System.Drawing.Color]$color, [float]$top, [float]$scale, [switch]$Check, [System.Drawing.Color]$checkColor) {
    $s = $size * $scale
    $x = ($size - $s) / 2; $y = $size * $top
    $pen = New-Object System.Drawing.Pen($color, [Math]::Max(1.5, $size * 0.045))
    $pen.LineJoin = 'Round'
    $sh = $s * 0.62
    $g.DrawPath($pen, (New-RoundRect $x $y $s $sh ($s * 0.08)))
    $cx = $size / 2
    $g.DrawLine($pen, $cx, $y + $sh, $cx, $y + $sh + $s * 0.14)
    $g.DrawLine($pen, $cx - $s * 0.22, $y + $sh + $s * 0.16, $cx + $s * 0.22, $y + $sh + $s * 0.16)
    if ($Check) {
        $cp = New-Object System.Drawing.Pen($checkColor, [Math]::Max(1.5, $size * 0.06)); $cp.StartCap = 'Round'; $cp.EndCap = 'Round'; $cp.LineJoin = 'Round'
        $pts = [System.Drawing.PointF[]]@(
            (New-Object System.Drawing.PointF(($x + $s * 0.30), ($y + $sh * 0.52))),
            (New-Object System.Drawing.PointF(($x + $s * 0.44), ($y + $sh * 0.70))),
            (New-Object System.Drawing.PointF(($x + $s * 0.72), ($y + $sh * 0.30))))
        $g.DrawLines($cp, $pts)
    }
}

# A speaker with sound waves going right, centred in the upper part of a square.
function Draw-Speaker($g, [int]$size, [System.Drawing.Color]$color, [float]$top, [float]$scale, [int]$waves = 2) {
    $s = $size * $scale
    $x = ($size - $s) / 2; $y = $size * $top
    $b = New-Object System.Drawing.SolidBrush($color)
    $pts = [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF(($x), ($y + $s * 0.32))),
        (New-Object System.Drawing.PointF(($x + $s * 0.2), ($y + $s * 0.32))),
        (New-Object System.Drawing.PointF(($x + $s * 0.46), ($y + $s * 0.1))),
        (New-Object System.Drawing.PointF(($x + $s * 0.46), ($y + $s * 0.9))),
        (New-Object System.Drawing.PointF(($x + $s * 0.2), ($y + $s * 0.68))),
        (New-Object System.Drawing.PointF(($x), ($y + $s * 0.68))))
    $g.FillPolygon($b, $pts)
    $pen = New-Object System.Drawing.Pen($color, [Math]::Max(1.5, $size * 0.045)); $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
    for ($i = 1; $i -le $waves; $i++) {
        $r = $s * (0.16 + 0.17 * $i)
        $g.DrawArc($pen, $x + $s * 0.46 - $r, $y + $s * 0.5 - $r, $r * 2, $r * 2, -45, 90)
    }
}

# A wide TV on short feet, with a power symbol when $Power.
function Draw-Tv($g, [int]$size, [System.Drawing.Color]$color, [float]$top, [float]$scale, [switch]$Power) {
    $s = $size * $scale
    $x = ($size - $s) / 2; $y = $size * $top
    $pen = New-Object System.Drawing.Pen($color, [Math]::Max(1.5, $size * 0.045)); $pen.LineJoin = 'Round'; $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
    $sh = $s * 0.58
    $g.DrawPath($pen, (New-RoundRect $x $y $s $sh ($s * 0.05)))
    $g.DrawLine($pen, $x + $s * 0.2, $y + $sh, $x + $s * 0.14, $y + $sh + $s * 0.1)
    $g.DrawLine($pen, $x + $s * 0.8, $y + $sh, $x + $s * 0.86, $y + $sh + $s * 0.1)
    if ($Power) {
        $r = $sh * 0.24; $cx = $size / 2; $cy = $y + $sh / 2 + $r * 0.1
        $g.DrawArc($pen, $cx - $r, $cy - $r, $r * 2, $r * 2, -60, 300)
        $g.DrawLine($pen, $cx, $cy - $r * 1.25, $cx, $cy - $r * 0.15)
    }
}

# Four tiles: a workspace layout.
function Draw-Tiles($g, [int]$size, [System.Drawing.Color]$color, [float]$top, [float]$scale) {
    $s = $size * $scale
    $x = ($size - $s) / 2; $y = $size * $top
    $pen = New-Object System.Drawing.Pen($color, [Math]::Max(1.5, $size * 0.045)); $pen.LineJoin = 'Round'
    $gap = $s * 0.1; $w = ($s - $gap) / 2; $h = ($s * 0.72 - $gap) / 2
    $g.DrawPath($pen, (New-RoundRect $x $y $w ($h * 2 + $gap) ($s * 0.05)))
    $g.DrawPath($pen, (New-RoundRect ($x + $w + $gap) $y $w $h ($s * 0.05)))
    $g.DrawPath($pen, (New-RoundRect ($x + $w + $gap) ($y + $h + $gap) $w $h ($s * 0.05)))
}

function Save-Image([string]$name, [int]$size, [scriptblock]$draw) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.Clear([System.Drawing.Color]::Transparent)
    & $draw $g $size
    $g.Dispose()
    $bmp.Save((Join-Path $out $name), [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
}

$blue = [System.Drawing.Color]::FromArgb(255, 0, 120, 212)
$dark = [System.Drawing.Color]::FromArgb(255, 30, 30, 30)
$grey = [System.Drawing.Color]::FromArgb(255, 150, 150, 150)
$white = [System.Drawing.Color]::White
$amber = [System.Drawing.Color]::FromArgb(255, 230, 150, 40)

foreach ($pair in @(@('', 72), @('@2x', 144))) {
    $sfx = $pair[0]; $n = $pair[1]
    # Key, not active: dark with a grey monitor
    Save-Image "key-off$sfx.png" $n { param($g, $n) $g.Clear($dark); Draw-Monitor $g $n $grey 0.16 0.5 }
    # Key, active: accent blue with a white monitor and a check mark
    Save-Image "key-on$sfx.png" $n { param($g, $n) $g.Clear($blue); Draw-Monitor $g $n $white 0.16 0.5 -Check -checkColor $white }
    # Sound follows the window: grey speaker when off, white on blue when on
    Save-Image "key-sound-off$sfx.png" $n { param($g, $n) $g.Clear($dark); Draw-Speaker $g $n $grey 0.14 0.46 }
    Save-Image "key-sound-on$sfx.png" $n { param($g, $n) $g.Clear($blue); Draw-Speaker $g $n $white 0.14 0.46 }
    # Rescue key: dark with an amber monitor and a return arrow
    Save-Image "key-rescue$sfx.png" $n {
        param($g, $n) $g.Clear($dark); Draw-Monitor $g $n $amber 0.16 0.5
        # a small house inside the screen: "go home"
        $p = New-Object System.Drawing.Pen($amber, [Math]::Max(1.5, $n * 0.045)); $p.LineJoin = 'Round'
        $cx = $n / 2; $top = $n * 0.235; $w = $n * 0.2; $h = $n * 0.17
        $roof = [System.Drawing.PointF[]]@(
            (New-Object System.Drawing.PointF(($cx - $w * 0.62), ($top + $h * 0.45))),
            (New-Object System.Drawing.PointF($cx, $top)),
            (New-Object System.Drawing.PointF(($cx + $w * 0.62), ($top + $h * 0.45))))
        $g.DrawLines($p, $roof)
        $g.DrawRectangle($p, $cx - $w * 0.42, $top + $h * 0.42, $w * 0.84, $h * 0.62)
    }
    # TV power: grey when off, white on blue when on
    Save-Image "key-tv-off$sfx.png" $n { param($g, $n) $g.Clear($dark); Draw-Tv $g $n $grey 0.18 0.56 -Power }
    Save-Image "key-tv-on$sfx.png" $n { param($g, $n) $g.Clear($blue); Draw-Tv $g $n $white 0.18 0.56 -Power }
    # Workspace
    Save-Image "key-workspace$sfx.png" $n { param($g, $n) $g.Clear($dark); Draw-Tiles $g $n $blue 0.16 0.5 }
    # Volume key: speaker, struck out in amber when muted
    Save-Image "key-volume$sfx.png" $n { param($g, $n) $g.Clear($dark); Draw-Speaker $g $n $white 0.14 0.46 3 }
    Save-Image "key-volume-muted$sfx.png" $n {
        param($g, $n) $g.Clear($dark); Draw-Speaker $g $n $grey 0.14 0.46 0
        $p = New-Object System.Drawing.Pen($amber, [Math]::Max(1.5, $n * 0.05)); $p.StartCap = 'Round'; $p.EndCap = 'Round'
        $g.DrawLine($p, $n * 0.56, $n * 0.28, $n * 0.74, $n * 0.46); $g.DrawLine($p, $n * 0.74, $n * 0.28, $n * 0.56, $n * 0.46)
    }
}
# Icon on the Stream Deck+ dial's screen
foreach ($pair in @(@('', 72), @('@2x', 144))) {
    Save-Image "volume-dial$($pair[0]).png" $pair[1] { param($g, $n) Draw-Speaker $g $n $white 0.24 0.52 3 }
}
foreach ($pair in @(@('', 20), @('@2x', 40))) {
    Save-Image "action$($pair[0]).png" $pair[1] { param($g, $n) Draw-Monitor $g $n $white 0.12 0.9 -Check -checkColor $white }
    Save-Image "rescue-action$($pair[0]).png" $pair[1] { param($g, $n) Draw-Monitor $g $n $white 0.12 0.9 }
    Save-Image "sound-action$($pair[0]).png" $pair[1] { param($g, $n) Draw-Speaker $g $n $white 0.08 0.84 }
    Save-Image "tv-action$($pair[0]).png" $pair[1] { param($g, $n) Draw-Tv $g $n $white 0.14 0.9 -Power }
    Save-Image "workspace-action$($pair[0]).png" $pair[1] { param($g, $n) Draw-Tiles $g $n $white 0.1 0.84 }
    Save-Image "volume-action$($pair[0]).png" $pair[1] { param($g, $n) Draw-Speaker $g $n $white 0.08 0.84 3 }
}
foreach ($pair in @(@('', 28), @('@2x', 56))) {
    Save-Image "plugin$($pair[0]).png" $pair[1] { param($g, $n) Draw-Monitor $g $n $white 0.12 0.9 -Check -checkColor $white }
    Save-Image "category$($pair[0]).png" $pair[1] { param($g, $n) Draw-Monitor $g $n $white 0.12 0.9 }
}
Get-ChildItem $out | ForEach-Object { $_.Name }
