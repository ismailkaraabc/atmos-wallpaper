# Tek komutla yayın: uygulama paketi (zip) ve kurulum dosyası. Çıktılar dist klasöründedir; GitHub Releases'e yüklenir.
# Kullanım: powershell -ExecutionPolicy Bypass -File tools\build-all.ps1 [-Version 1.1.1]
param([string]$Version = "1.1.1")
$ErrorActionPreference = "Stop"
foreach ($s in "make-release.ps1", "make-installer.ps1") {
    Write-Host "== $s"
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $PSScriptRoot $s) -Version $Version
    if ($LASTEXITCODE -ne 0) { throw "$s başarısız" }
}
