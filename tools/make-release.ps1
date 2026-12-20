# Atmos yayın paketi: derler, dist\Atmos-<sürüm>\ klasörünü kurar, zip'ler, SHA-256 hesaplar,
# kökteki version.json dosyasını günceller.
# Kullanım: powershell -ExecutionPolicy Bypass -File tools\make-release.ps1 -Version 1.2
param([Parameter(Mandatory = $true)][ValidatePattern('^\d+(\.\d+){1,3}$')][string]$Version, [string]$UpdateFrom = "1.0", [switch]$Force, [switch]$LocalOnly)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root

# 0) uygulamadaki sürüm bu sürümle aynı olmalı (güncelleme denetimi bunu karşılaştırır)
if ((Get-Content "$root\AtmosApp.cs" -Raw) -notmatch "public static readonly string Version = `"$([Regex]::Escape($Version))`";") {
    throw "AtmosApp.cs içindeki Version `"$Version`" değil — önce onu güncelle" }
# Program.cs'teki dosya sürümü de aynı olmalı: güncelleme, paketteki Atmos.exe'nin dosya sürümü version.json ile
# uyuşmazsa paketi reddeder (unutulursa yayınlanan güncelleme hiçbir bilgisayara kurulamaz)
$v4 = (($Version -split '\.') + @("0", "0", "0"))[0..3] -join "."
$prog = Get-Content "$root\Program.cs" -Raw
foreach ($attr in "AssemblyVersion", "AssemblyFileVersion") {
    if ($prog -notmatch "$attr\(`"$([Regex]::Escape($v4))`"\)") { throw "Program.cs içindeki $attr `"$v4`" değil — önce onu güncelle" } }
# yayınlanmış bir sürümün paketi yeniden üretilirse SHA-256 değişir ve version.json kurulu kopyaları bozuk pakete yönlendirir
if ((Test-Path "$root\dist\Atmos-$Version-update.zip") -and -not $Force) {
    throw "dist\Atmos-$Version-update.zip zaten var. Yayınlanmış bir sürümse sürüm numarasını artır; değilse -Force ver" }
if (git -C $root status --porcelain) { Write-Warning "Çalışma ağacında kaydedilmemiş değişiklik var: paket hiçbir commit ile birebir eşleşmeyecek" }

# 1) derle (çalışan Atmos.exe kilitli olabileceği için geçici adla)
& powershell -NoProfile -ExecutionPolicy Bypass -File "$root\build.ps1" "AtmosRelease.exe"
if ($LASTEXITCODE -ne 0 -or -not (Test-Path "$root\AtmosRelease.exe")) { throw "derleme başarısız" }

# 2) paket klasörü
$name = "Atmos-$Version-Windows-x64"
$dist = Join-Path $root "dist"
$stage = Join-Path $dist "Atmos-$Version"
if (Test-Path $stage) { Remove-Item -Recurse -Force $stage }
New-Item -ItemType Directory -Force $stage | Out-Null
Move-Item "$root\AtmosRelease.exe" "$stage\Atmos.exe" -Force
# yalnızca çalışma için gerekenler (node.exe / .js / node_modules artık kullanılmıyor)
New-Item -ItemType Directory -Force "$stage\depth" | Out-Null
# lama_fp32.onnx (208 MB): katmanlı derinlik için arka plan dolgusu
foreach ($f in "onnxruntime.dll", "model.onnx", "lama_fp32.onnx", "upscale_x2.onnx") { Copy-Item "$root\depth\$f" "$stage\depth\$f" }
Copy-Item "$root\release\BENIOKU.txt" "$stage\BENIOKU.txt"
Copy-Item "$root\THIRD-PARTY-NOTICES.txt" "$stage\THIRD-PARTY-NOTICES.txt"
Copy-Item "$root\LICENSE" "$stage\LICENSE.txt"
if (Test-Path "$root\release\licenses") { Copy-Item "$root\release\licenses" "$stage\licenses" -Recurse }

# 3) zip (klasör adıyla birlikte: açınca "Atmos-1.0" klasörü çıkar)
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = Join-Path $dist "$name.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
[IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip, [IO.Compression.CompressionLevel]::Optimal, $true)

# 4) özet
$sha = (Get-FileHash $zip -Algorithm SHA256).Hash
$bytes = (Get-Item $zip).Length
$size = "{0:N0} MB" -f ($bytes / 1MB)
"$name.zip  $size  SHA-256 $sha" | Tee-Object -FilePath (Join-Path $dist "$name.sha256.txt")

# 5) güncelleme paketi: yalnızca uygulama ve metin dosyaları (modeller değişmediği sürece kurulu sürüm bununla güncellenir)
$upd = Join-Path $dist "Atmos-$Version-update.zip"
if (Test-Path $upd) { Remove-Item $upd -Force }
$za = [IO.Compression.ZipFile]::Open($upd, [IO.Compression.ZipArchiveMode]::Create)
try {
    foreach ($f in "Atmos.exe", "BENIOKU.txt", "THIRD-PARTY-NOTICES.txt", "LICENSE.txt") {
        [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($za, (Join-Path $stage $f), $f, [IO.Compression.CompressionLevel]::Optimal) | Out-Null
    }
} finally { $za.Dispose() }
$updSha = (Get-FileHash $upd -Algorithm SHA256).Hash
"Atmos-$Version-update.zip  $((Get-Item $upd).Length) bytes  SHA-256 $updSha" | Tee-Object -FilePath (Join-Path $dist "Atmos-$Version-update.sha256.txt")

# 6) sürüm dosyası (uygulama depodaki version.json dosyasını okur). pkgFrom: bu paketle güncellenebilen en eski sürüm;
#    modeller ya da paket dışındaki dosyalar değiştiyse -UpdateFrom ile o sürüm verilir (eskiler indirme sayfasına yönlendirilir).
$enc = New-Object Text.UTF8Encoding($false)
$json = '{ "version": "' + $Version + '", "url": "https://github.com/ismailkaraabc/atmos-wallpaper/releases/latest", "released": "' + (Get-Date -Format "yyyy-MM-dd") + '", ' +
    '"pkg": "https://github.com/ismailkaraabc/atmos-wallpaper/releases/download/v' + $Version + '/Atmos-' + $Version + '-update.zip", "pkgSha256": "' + $updSha + '", "pkgFrom": "' + $UpdateFrom + '" }'
$manifest = if ($LocalOnly) { Join-Path $dist "version-$Version.json" } else { Join-Path $root "version.json" }
[IO.File]::WriteAllText($manifest, $json + "`n", $enc)
Write-Host "Tamam: $zip"
