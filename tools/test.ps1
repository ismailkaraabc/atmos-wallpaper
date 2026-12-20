# Atmos sınama takımı: derler, ekrana dokunmayan sınamaları çalıştırır, her birini bir eşikle karşılaştırır.
# Bir sınama tutmazsa çıkış kodu 1'dir (yayından önce: powershell -ExecutionPolicy Bypass -File tools\test.ps1).
# Kendi sınama görselini üretir; kullanıcının masaüstüne, kitaplığına ve çalışan Atmos'a dokunmaz.
param([switch]$NoBuild, [int]$MinFps = 50)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$exe = Join-Path $root "AtmosTest.exe"
$work = Join-Path $env:TEMP ("AtmosTestRun-" + [guid]::NewGuid().ToString("N"))
$env:ATMOS_DATA = Join-Path $work "data"
New-Item -ItemType Directory -Force $work | Out-Null
New-Item -ItemType Directory -Force "$env:ATMOS_DATA\depth" | Out-Null
$results = New-Object System.Collections.ArrayList

function Add-Result([string]$name, [bool]$ok, [string]$detail) {
    [void]$results.Add([pscustomobject]@{ Test = $name; Result = $(if ($ok) { "ok" } else { "FAIL" }); Detail = $detail })
}
function Run-Atmos([string[]]$a, [int]$timeoutSec = 90) {
    $p = Start-Process -WindowStyle Hidden -FilePath $exe -ArgumentList $a -PassThru
    if (-not $p.WaitForExit($timeoutSec * 1000)) { $p.Kill(); return -999 }
    return $p.ExitCode
}

# 0) derleme
if (-not $NoBuild) {
    & powershell -NoProfile -ExecutionPolicy Bypass -File "$root\build.ps1" "AtmosTest.exe" | Out-Null
    Add-Result "build" ($LASTEXITCODE -eq 0 -and (Test-Path $exe)) "csc exit $LASTEXITCODE"
    if ($LASTEXITCODE -ne 0 -or -not (Test-Path $exe)) { $results | Format-Table -AutoSize; exit 1 }
}

# sınama görseli ve derinlik haritası (üretilir: depoda görsel taşımaya gerek yok)
Add-Type -AssemblyName System.Drawing
$photo = Join-Path $work "photo.png"; $depth = Join-Path $work "depth.png"
$bmp = New-Object System.Drawing.Bitmap 1920, 1080
$g = [System.Drawing.Graphics]::FromImage($bmp)
$rect = New-Object System.Drawing.Rectangle 0, 0, 1920, 1080
$br = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(30, 60, 120)), ([System.Drawing.Color]::FromArgb(230, 180, 90)), 90
$g.FillRectangle($br, $rect)
$rnd = New-Object System.Random 7
for ($i = 0; $i -lt 60; $i++) {
    $c = [System.Drawing.Color]::FromArgb($rnd.Next(256), $rnd.Next(256), $rnd.Next(256))
    $b2 = New-Object System.Drawing.SolidBrush $c
    $g.FillEllipse($b2, $rnd.Next(1900), $rnd.Next(1060), 40 + $rnd.Next(160), 40 + $rnd.Next(160)); $b2.Dispose()
}
$g.Dispose(); $bmp.Save($photo, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
$bmp = New-Object System.Drawing.Bitmap 480, 270
$g = [System.Drawing.Graphics]::FromImage($bmp)
$rect = New-Object System.Drawing.Rectangle 0, 0, 480, 270
$br = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::Black), ([System.Drawing.Color]::White), 90
$g.FillRectangle($br, $rect); $g.Dispose(); $bmp.Save($depth, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()

# Build a private fixture with enough images for the list synchronization test.
$md5 = [Security.Cryptography.MD5]::Create()
$items = foreach ($i in 1..5) {
    $file = Join-Path $work "sample$i.png"
    Copy-Item -LiteralPath $photo -Destination $file
    $raw = $file.ToLowerInvariant() + "|" + (Get-Item -LiteralPath $file).LastWriteTimeUtc.Ticks
    $key = [BitConverter]::ToString($md5.ComputeHash([Text.Encoding]::UTF8.GetBytes($raw))).Replace("-","").Substring(0,20)
    Copy-Item -LiteralPath $depth -Destination "$env:ATMOS_DATA\depth\$($key)_g.png"
    @{Path=$file;Source="mountains"}
}
$md5.Dispose()
@{Items=$items;Language="tr";OnboardingDone=$true} | ConvertTo-Json -Depth 5 | Set-Content "$env:ATMOS_DATA\atmos.json" -Encoding UTF8

# 1) saf karar işlevleri
$out = Join-Path $work "logic.txt"
$code = Run-Atmos @("--logic-test", "`"$out`"")
Add-Result "logic" ($code -eq 0) $(if (Test-Path $out) { (Get-Content $out -TotalCount 1) + (@(Get-Content $out | Where-Object { $_ -like "FAIL*" }) -join "; ") } else { "no output, exit $code" })

# 2) çeviriler
$out = Join-Path $work "i18n.txt"
$code = Run-Atmos @("--i18n-check", "`"$out`"")
Add-Result "i18n" ($code -eq 0) $(if (Test-Path $out) { Get-Content $out -TotalCount 1 } else { "no output, exit $code" })

# 3) tek kare: çıktı var mı, boş (tek renk) değil mi, fare konumu görüntüyü değiştiriyor mu
function Get-Spread([string]$png) {
    $b = New-Object System.Drawing.Bitmap $png
    try {
        $min = 255; $max = 0
        for ($y = 40; $y -lt $b.Height; $y += 97) { for ($x = 40; $x -lt $b.Width; $x += 131) {
            $v = $b.GetPixel($x, $y).G; if ($v -lt $min) { $min = $v }; if ($v -gt $max) { $max = $v } } }
        return $max - $min
    } finally { $b.Dispose() }
}
function Get-Diff([string]$p1, [string]$p2) {
    $a = New-Object System.Drawing.Bitmap $p1; $b = New-Object System.Drawing.Bitmap $p2
    try {
        $n = 0; $d = 0
        for ($y = 40; $y -lt $a.Height; $y += 53) { for ($x = 40; $x -lt $a.Width; $x += 71) {
            $n++; if ([Math]::Abs($a.GetPixel($x, $y).G - $b.GetPixel($x, $y).G) -gt 8) { $d++ } } }
        return [int](100 * $d / $n)
    } finally { $a.Dispose(); $b.Dispose() }
}
$f1 = Join-Path $work "frame_left.png"; $f2 = Join-Path $work "frame_right.png"
[void](Run-Atmos @("--frame", "`"$photo`"", "`"$depth`"", "`"$f1`"", "cam=1,mx=-1,my=0", "2"))
[void](Run-Atmos @("--frame", "`"$photo`"", "`"$depth`"", "`"$f2`"", "cam=1,mx=1,my=0", "2"))
if ((Test-Path $f1) -and (Test-Path $f2)) {
    $spread = Get-Spread $f1; $diff = Get-Diff $f1 $f2
    Add-Result "frame: not blank" ($spread -gt 60) "brightness spread $spread (min 60)"
    Add-Result "frame: parallax moves the image" ($diff -ge 3) "$diff % of sampled pixels differ between cursor left and right (min 3)"
} else { Add-Result "frame" $false "no output image" }

# 4) canlı çizim (ekran dışında): hata yok, kare hızı eşiğin üstünde, görsel değişirken takılma yok
foreach ($mode in 1..5) {
    $frames = foreach ($time in 2,5) {
        $file = Join-Path $work "weather-$mode-$time.png"
        $exitCode = Run-Atmos @("--frame", "`"$photo`"", "`"$depth`"", "`"$file`"", "cam=0,weather=$mode", "$time")
        if ($exitCode -eq 0 -and (Test-Path $file)) { (Get-FileHash $file).Hash }
    }
    Add-Result "weather $mode" (@($frames).Count -eq 2 -and $frames[0] -ne $frames[1]) "static camera, two times"
}
$live = Join-Path $work "live.png"
$code = Run-Atmos @("--live-test", "`"$photo`"", "`"$depth`"", "`"$live`"", "screens=6000:0:1920:1080,sec=8,cam=1,fake=1,change=4") 60
$txt = "$live.txt"
if (Test-Path $txt) {
    $t = Get-Content $txt -Raw
    $err = if ($t -match "error=(\S+)") { $Matches[1] } else { "?" }
    $fps = if ($t -match "fps=([\d\.,]+)") { [double]($Matches[1] -replace ",", ".") } else { 0 }
    $max = if ($t -match "max=([\d\.,]+)") { [double]($Matches[1] -replace ",", ".") } else { 9999 }
    Add-Result "live: no renderer error" ($err -eq "-") "error=$err"
    Add-Result "live: frame rate while the cursor moves" ($fps -ge $MinFps) "$fps fps (min $MinFps)"
    Add-Result "live: longest frame gap during an image change" ($max -le 100) "$max ms (max 100)"
} else { Add-Result "live" $false "no output, exit $code" }

# 5) arayüz: liste eşitleme sınaması ve eşzamansız önizleme (pencere ekran dışında açılır)
$shot = Join-Path $work "ui.png"
$code = Run-Atmos @("--ui-test", "NavStudio", "4", "offscreen", "shot=`"$shot`"", "asyncpv", "synctest", "studiotest") 60
$txt = "$shot.txt"
if (Test-Path $txt) {
    $t = Get-Content $txt -Raw
    Add-Result "ui: presets, focus and metadata" ($t -match "tools=ok") $t
    Add-Result "ui: list sync" ($t -match "sync=ok") $(if ($t -match "sync=([^\r\n]{0,60})") { "sync=" + $Matches[1] } else { "no sync line" })
    Add-Result "ui: preview loaded" ($t -match "pvLoads=[1-9]") $(if ($t -match "pvLoads=(\d+)") { "pvLoads=" + $Matches[1] } else { "no pvLoads" })
} else { Add-Result "ui" $false "no output, exit $code" }

$results | Format-Table -AutoSize -Wrap
$bad = @($results | Where-Object { $_.Result -ne "ok" }).Count
Write-Host ("{0} sınama, {1} başarısız. Çıktılar: {2}" -f $results.Count, $bad, $work)
exit $(if ($bad -eq 0) { 0 } else { 1 })
