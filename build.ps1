# Builds GhostCoach.exe with the C# compiler that ships with Windows (.NET Framework 4.8). No installs needed.
$ErrorActionPreference = "Stop"
$fw  = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319"
$wpf = "$fw\WPF"
$out = Join-Path $PSScriptRoot "GhostCoach.exe"
$src = Get-ChildItem (Join-Path $PSScriptRoot "src") -Filter *.cs | ForEach-Object { $_.FullName }
$refs = @(
  "$wpf\PresentationFramework.dll", "$wpf\PresentationCore.dll", "$wpf\WindowsBase.dll", "$fw\System.Xaml.dll",
  "$fw\System.Net.Http.dll", "$fw\System.Web.Extensions.dll", "$fw\System.Security.dll", "$fw\System.Core.dll",
  "$fw\System.IO.Compression.dll", "$fw\System.IO.Compression.FileSystem.dll",
  "$wpf\System.Speech.dll",
  # Windows Runtime, for the modern (OneCore) voices
  "$fw\System.Runtime.dll",
  "$env:windir\System32\WinMetadata\Windows.Foundation.winmd", "$env:windir\System32\WinMetadata\Windows.Media.winmd",
  "$env:windir\System32\WinMetadata\Windows.Storage.winmd"
) | ForEach-Object { "/r:$_" }
& "$fw\csc.exe" /nologo /optimize+ /target:winexe /platform:x64 /out:$out @refs @src
if ($LASTEXITCODE -ne 0) { throw "Build failed" }
Write-Host "Built $out"
