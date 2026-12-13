# Atmos kurulum dosyası: dist\Atmos-<sürüm>\ klasöründen (önce tools\make-release.ps1) tek bir AtmosSetup-<sürüm>.exe üretir.
# İçinde: payload.zip (+ SHA-256), Uninstall.exe, logo. Ek araç gerekmez (Windows'taki .NET Framework derleyicisi).
param([string]$Version = "1.1.1")
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
$F = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
if (-not (Test-Path "$F\csc.exe")) { $F = "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319" }
$stage = Join-Path $root "dist\Atmos-$Version"
if (-not (Test-Path "$stage\Atmos.exe")) { throw "önce tools\make-release.ps1 çalıştır: $stage yok" }
$obj = Join-Path $root "dist\obj"
New-Item -ItemType Directory -Force $obj | Out-Null
# Setup.cs'e sürüm damgası (kaynak dosya değişmez; obj\ içindeki kopya derlenir)
$enc0 = New-Object Text.UTF8Encoding($false)
$cs = [IO.File]::ReadAllText((Join-Path $PSScriptRoot "setup\Setup.cs"), $enc0)
$v4 = (($Version.Split('.') + @('0', '0', '0', '0'))[0..3]) -join '.'
$cs = [Regex]::Replace($cs, 'public const string Version = "[^"]*";', "public const string Version = `"$Version`";")
$cs = [Regex]::Replace($cs, 'Assembly(File)?Version\("[^"]*"\)', { param($m) "Assembly$($m.Groups[1].Value)Version(`"$v4`")" })
$src = Join-Path $obj "Setup.cs"
[IO.File]::WriteAllText($src, $cs, $enc0)
$man = Join-Path $PSScriptRoot "setup\setup.manifest"
$ico = Join-Path $root "atmos.ico"
$logo = Join-Path $PSScriptRoot "setup\logo.png"
$refs = @("/r:System.Windows.Forms.dll", "/r:System.Drawing.dll", "/r:System.IO.Compression.dll", "/r:Microsoft.VisualBasic.dll")

# 1) içerik paketi (klasör adı olmadan)
Add-Type -AssemblyName System.IO.Compression.FileSystem
$payload = Join-Path $obj "payload.zip"
if (Test-Path $payload) { Remove-Item $payload -Force }
[IO.Compression.ZipFile]::CreateFromDirectory($stage, $payload, [IO.Compression.CompressionLevel]::Optimal, $false)
$sha = (Get-FileHash $payload -Algorithm SHA256).Hash
[IO.File]::WriteAllText((Join-Path $obj "payload.sha256"), $sha)

# 2) kaldırıcı (payload'suz aynı kaynak)
& "$F\csc.exe" /nologo /target:winexe /codepage:65001 /optimize+ $refs "/win32icon:$ico" "/win32manifest:$man" "/resource:$logo,logo.png" "/out:$obj\Uninstall.exe" $src
if ($LASTEXITCODE -ne 0) { throw "kaldırıcı derlenemedi" }

# 3) kurulum
$out = Join-Path $root "dist\AtmosSetup-$Version.exe"
& "$F\csc.exe" /nologo /target:winexe /codepage:65001 /optimize+ $refs "/win32icon:$ico" "/win32manifest:$man" `
    "/resource:$logo,logo.png" "/resource:$payload,payload.zip" "/resource:$obj\payload.sha256,payload.sha256" "/resource:$obj\Uninstall.exe,uninstall.exe" `
    "/out:$out" $src
if ($LASTEXITCODE -ne 0) { throw "kurulum derlenemedi" }

$h = (Get-FileHash $out -Algorithm SHA256).Hash
$sizeText = "{0:N0} MB" -f ((Get-Item $out).Length / 1MB)
"AtmosSetup-$Version.exe  $sizeText  SHA-256 $h" | Tee-Object -FilePath (Join-Path $root "dist\AtmosSetup-$Version.sha256.txt")
