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

# A microphone on a stand, struck out when $Muted.
function Draw-Mic($g, [int]$size, [System.Drawing.Color]$color, [float]$top, [float]$scale, [switch]$Muted, [System.Drawing.Color]$strike) {
    $s = $size * $scale
    $cx = $size / 2; $y = $size * $top
    $pen = New-Object System.Drawing.Pen($color, [Math]::Max(1.5, $size * 0.045)); $pen.LineJoin = 'Round'; $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
    $w = $s * 0.34; $h = $s * 0.56
    $g.DrawPath($pen, (New-RoundRect ($cx - $w / 2) $y $w $h ($w / 2 - 0.01)))
    $r = $s * 0.3
    $g.DrawArc($pen, $cx - $r, $y + $h * 0.62 - $r, $r * 2, $r * 2, 0, 180)
    $g.DrawLine($pen, $cx, $y + $h * 0.62 + $r, $cx, $y + $s * 0.98)
    $g.DrawLine($pen, $cx - $s * 0.16, $y + $s * 0.98, $cx + $s * 0.16, $y + $s * 0.98)
    if ($Muted) {
        $p = New-Object System.Drawing.Pen($strike, [Math]::Max(1.5, $size * 0.055)); $p.StartCap = 'Round'; $p.EndCap = 'Round'
        $g.DrawLine($p, $cx - $s * 0.42, $y + $s * 0.02, $cx + $s * 0.42, $y + $s * 0.94)
    }
}

# A sun: brightness.
function Draw-Sun($g, [int]$size, [System.Drawing.Color]$color, [float]$top, [float]$scale) {
    $s = $size * $scale
    $cx = $size / 2; $cy = $size * $top + $s / 2
    $pen = New-Object System.Drawing.Pen($color, [Math]::Max(1.5, $size * 0.045)); $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
    $r = $s * 0.2
    $g.DrawEllipse($pen, $cx - $r, $cy - $r, $r * 2, $r * 2)
    for ($i = 0; $i -lt 8; $i++) {
        $a = $i * [Math]::PI / 4
        $g.DrawLine($pen, $cx + [Math]::Cos($a) * $s * 0.32, $cy + [Math]::Sin($a) * $s * 0.32, $cx + [Math]::Cos($a) * $s * 0.46, $cy + [Math]::Sin($a) * $s * 0.46)
    }
}

# "HDR" in a rounded box.
function Draw-Hdr($g, [int]$size, [System.Drawing.Color]$color, [float]$top, [float]$scale) {
    $s = $size * $scale
    $x = ($size - $s) / 2; $y = $size * $top
    $pen = New-Object System.Drawing.Pen($color, [Math]::Max(1.5, $size * 0.045)); $pen.LineJoin = 'Round'
    $h = $s * 0.62
    $g.DrawPath($pen, (New-RoundRect $x $y $s $h ($s * 0.1)))
    $font = New-Object System.Drawing.Font('Segoe UI', [float]($s * 0.27), [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
    $fmt = New-Object System.Drawing.StringFormat; $fmt.Alignment = 'Center'; $fmt.LineAlignment = 'Center'
    $g.TextRenderingHint = 'AntiAliasGridFit'
    $g.DrawString('HDR', $font, (New-Object System.Drawing.SolidBrush($color)), (New-Object System.Drawing.RectangleF($x, ($y + $h * 0.04), $s, $h)), $fmt)
}

# A monitor with an arrow coming into the screen from the left: input source.
function Draw-Input($g, [int]$size, [System.Drawing.Color]$color, [float]$top, [float]$scale) {
    Draw-Monitor $g $size $color $top $scale
    $s = $size * $scale
    $x = ($size - $s) / 2; $y = $size * $top; $sh = $s * 0.62
    $pen = New-Object System.Drawing.Pen($color, [Math]::Max(1.5, $size * 0.045)); $pen.StartCap = 'Round'; $pen.EndCap = 'Round'; $pen.LineJoin = 'Round'
    $cy = $y + $sh / 2
    $g.DrawLine($pen, $x - $s * 0.1, $cy, $x + $s * 0.58, $cy)
    $tip = [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF(($x + $s * 0.42), ($cy - $sh * 0.24))),
        (New-Object System.Drawing.PointF(($x + $s * 0.6), $cy)),
        (New-Object System.Drawing.PointF(($x + $s * 0.42), ($cy + $sh * 0.24))))
    $g.DrawLines($pen, $tip)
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
    # HDR: grey when off, white on blue when on
    Save-Image "key-hdr-off$sfx.png" $n { param($g, $n) $g.Clear($dark); Draw-Hdr $g $n $grey 0.2 0.56 }
    Save-Image "key-hdr-on$sfx.png" $n { param($g, $n) $g.Clear($blue); Draw-Hdr $g $n $white 0.2 0.56 }
    # Microphone: white when live, grey and struck out in amber when muted
    Save-Image "key-mic$sfx.png" $n { param($g, $n) $g.Clear($dark); Draw-Mic $g $n $white 0.12 0.48 }
    Save-Image "key-mic-muted$sfx.png" $n { param($g, $n) $g.Clear($dark); Draw-Mic $g $n $grey 0.12 0.48 -Muted -strike $amber }
    # Brightness
    Save-Image "key-brightness$sfx.png" $n { param($g, $n) $g.Clear($dark); Draw-Sun $g $n $white 0.1 0.52 }
    # Monitor input: grey when the monitor shows another input, white on blue when it shows this one
    Save-Image "key-input-off$sfx.png" $n { param($g, $n) $g.Clear($dark); Draw-Input $g $n $grey 0.16 0.5 }
    Save-Image "key-input-on$sfx.png" $n { param($g, $n) $g.Clear($blue); Draw-Input $g $n $white 0.16 0.5 }
}
# Icons on the Stream Deck+ dial's screen
foreach ($pair in @(@('', 72), @('@2x', 144))) {
    Save-Image "volume-dial$($pair[0]).png" $pair[1] { param($g, $n) Draw-Speaker $g $n $white 0.24 0.52 3 }
    Save-Image "brightness-dial$($pair[0]).png" $pair[1] { param($g, $n) Draw-Sun $g $n $white 0.2 0.6 }
}
foreach ($pair in @(@('', 20), @('@2x', 40))) {
    Save-Image "action$($pair[0]).png" $pair[1] { param($g, $n) Draw-Monitor $g $n $white 0.12 0.9 -Check -checkColor $white }
    Save-Image "rescue-action$($pair[0]).png" $pair[1] { param($g, $n) Draw-Monitor $g $n $white 0.12 0.9 }
    Save-Image "sound-action$($pair[0]).png" $pair[1] { param($g, $n) Draw-Speaker $g $n $white 0.08 0.84 }
    Save-Image "tv-action$($pair[0]).png" $pair[1] { param($g, $n) Draw-Tv $g $n $white 0.14 0.9 -Power }
    Save-Image "workspace-action$($pair[0]).png" $pair[1] { param($g, $n) Draw-Tiles $g $n $white 0.1 0.84 }
    Save-Image "volume-action$($pair[0]).png" $pair[1] { param($g, $n) Draw-Speaker $g $n $white 0.08 0.84 3 }
    Save-Image "hdr-action$($pair[0]).png" $pair[1] { param($g, $n) Draw-Hdr $g $n $white 0.18 1.0 }
    Save-Image "mic-action$($pair[0]).png" $pair[1] { param($g, $n) Draw-Mic $g $n $white 0.04 0.9 }
    Save-Image "brightness-action$($pair[0]).png" $pair[1] { param($g, $n) Draw-Sun $g $n $white 0.02 0.96 }
    Save-Image "input-action$($pair[0]).png" $pair[1] { param($g, $n) Draw-Input $g $n $white 0.12 0.84 }
}
foreach ($pair in @(@('', 28), @('@2x', 56))) {
    Save-Image "plugin$($pair[0]).png" $pair[1] { param($g, $n) Draw-Monitor $g $n $white 0.12 0.9 -Check -checkColor $white }
    Save-Image "category$($pair[0]).png" $pair[1] { param($g, $n) Draw-Monitor $g $n $white 0.12 0.9 }
}
Get-ChildItem $out | ForEach-Object { $_.Name }
