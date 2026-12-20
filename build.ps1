# Atmos Wallpaper - derleme betigi (Windows'taki hazir .NET Framework derleyicisi; ek indirme gerekmez)
$F = "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319"
if (-not (Test-Path "$F\csc.exe")) { $F = "$env:WINDIR\Microsoft.NET\Framework\v4.0.30319" }
$out = if ($args.Count -gt 0) { $args[0] } else { "Atmos.exe" }
Set-Location $PSScriptRoot
if (-not (Test-Path atmos.ico)) { & "$PSScriptRoot\tools\make-icon.ps1" -Out "$PSScriptRoot\atmos.ico" | Out-Null }
& "$F\csc.exe" /nologo /target:winexe /codepage:65001 /optimize+ /platform:x64 `
    /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:System.Xaml.dll /r:System.IO.Compression.dll `
    /r:"$F\WPF\PresentationFramework.dll" /r:"$F\WPF\PresentationCore.dll" /r:"$F\WPF\WindowsBase.dll" `
    /resource:Ui.xaml,Atmos.Ui.xaml /resource:Strings.txt,Atmos.Strings.txt /resource:atmos.ico,Atmos.atmos.ico `
    /win32icon:atmos.ico /win32manifest:app.manifest /out:$out `
    Program.cs VisualFilters.cs TopicArt.cs Studio.cs AtmosApp.cs AtmosApp.Topics.cs Library.cs Loc.cs Common.cs Images.cs GL.cs Depth.cs Motion.cs Ort.cs Live.cs Sources.cs Caption.cs Update.cs
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
if ($LASTEXITCODE -eq 0) { Write-Host "Tamam: $out olusturuldu." }
