# Atmos simgesi: her boyut için ayrı çizilmiş kareler -> atmos.ico (PNG girişli)
# Tasarım: hurma turuncusu yuvarlatılmış kare, beyaz güneş, iki katmanlı koyu sırt (paralaks katmanları)
param([string]$Out = "$PSScriptRoot\..\atmos.ico", [string]$PreviewDir = "")
Add-Type -AssemblyName System.Drawing

function RoundRect([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $p = New-Object Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $p.AddArc($x, $y, $d, $d, 180, 90); $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90); $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure(); return $p
}

function Ridge([float]$s, [float[]]$ys, [float]$bottom) {
    # ys: 0..1 aralığında soldan sağa sırt yükseklikleri (yumuşak eğri)
    $p = New-Object Drawing.Drawing2D.GraphicsPath
    $pts = @()
    for ($i = 0; $i -lt $ys.Count; $i++) { $pts += New-Object Drawing.PointF(($s * $i / ($ys.Count - 1)), ($s * $ys[$i])) }
    $p.AddCurve($pts, 0.5)
    $p.AddLine($s, $s * $ys[-1], $s, $bottom); $p.AddLine($s, $bottom, 0, $bottom); $p.CloseFigure()
    return $p
}

function Draw([int]$s) {
    $b = New-Object Drawing.Bitmap $s, $s, ([Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [Drawing.Graphics]::FromImage($b)
    $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'
    $pad = if ($s -le 16) { 0 } elseif ($s -le 32) { 1 } else { [math]::Round($s * 0.04) }
    $r = [math]::Max(3, $s * 0.23)
    $tile = RoundRect $pad $pad ($s - 2 * $pad) ($s - 2 * $pad) $r
    $g.SetClip($tile)
    # zemin: sıcak turuncu, üstten hafif aydınlık
    $bg = New-Object Drawing.Drawing2D.LinearGradientBrush((New-Object Drawing.Point 0, 0), (New-Object Drawing.Point 0, $s), [Drawing.Color]::FromArgb(0xF2, 0x6A, 0x3D), [Drawing.Color]::FromArgb(0xD9, 0x48, 0x25))
    $g.FillRectangle($bg, 0, 0, $s, $s)
    # güneş
    $sunR = if ($s -le 16) { 2.6 } elseif ($s -le 24) { 3.4 } else { $s * 0.13 }
    $sx = $s * 0.66; $sy = $s * 0.34
    if ($s -le 16) { $sx = 10.5; $sy = 5.2 }
    $g.FillEllipse([Drawing.Brushes]::White, [float]($sx - $sunR), [float]($sy - $sunR), [float](2 * $sunR), [float](2 * $sunR))
    # arka sırt (açık mürdüm) ve ön sırt (koyu mürekkep)
    if ($s -le 16) {
        $back = Ridge $s @(0.62, 0.52, 0.60, 0.70, 0.62) $s
        $front = Ridge $s @(0.80, 0.74, 0.70, 0.78, 0.86) $s
    } else {
        $back = Ridge $s @(0.64, 0.50, 0.56, 0.66, 0.58, 0.62) $s
        $front = Ridge $s @(0.82, 0.74, 0.68, 0.72, 0.80, 0.86) $s
    }
    $g.FillPath((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(0x8E, 0x2E, 0x1E))), $back)
    $g.FillPath((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(0x1E, 0x1A, 0x17))), $front)
    $g.ResetClip()
    $g.Dispose()
    return $b
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$pngs = @()
foreach ($s in $sizes) {
    $bmp = Draw $s
    $ms = New-Object IO.MemoryStream
    $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png)
    $pngs += , @($s, $ms.ToArray())
    if ($PreviewDir) { $bmp.Save((Join-Path $PreviewDir "icon_$s.png"), [Drawing.Imaging.ImageFormat]::Png) }
    $bmp.Dispose()
}
# ICO dosyası: başlık + dizin + PNG verileri
$fs = New-Object IO.MemoryStream
$bw = New-Object IO.BinaryWriter($fs)
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$pngs.Count)
$offset = 6 + 16 * $pngs.Count
foreach ($p in $pngs) {
    $s = $p[0]; $data = $p[1]
    $bw.Write([byte]($(if ($s -ge 256) { 0 } else { $s }))); $bw.Write([byte]($(if ($s -ge 256) { 0 } else { $s })))
    $bw.Write([byte]0); $bw.Write([byte]0); $bw.Write([uint16]1); $bw.Write([uint16]32)
    $bw.Write([uint32]$data.Length); $bw.Write([uint32]$offset); $offset += $data.Length
}
foreach ($p in $pngs) { $bw.Write($p[1]) }
$bw.Flush()
[IO.File]::WriteAllBytes($Out, $fs.ToArray())
"atmos.ico: $($pngs.Count) boyut"
