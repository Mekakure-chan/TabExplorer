$ErrorActionPreference = 'Stop'
if (!(Test-Path -LiteralPath (Join-Path $PSScriptRoot 'TabWebP.dll'))) {throw 'TabWebP.dll が必要です。build-webp.ps1 を参照してください。'}
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$wpf = Join-Path (Split-Path $compiler) 'WPF'
$sources = @(Get-ChildItem (Join-Path $PSScriptRoot 'src') -Filter '*.cs' | ForEach-Object FullName)
$output = Join-Path $PSScriptRoot 'TabExplorer.exe'
& $compiler /nologo /codepage:65001 /target:winexe "/resource:$PSScriptRoot\src\MekakureWorks.jpg,MekakureWorks.jpg" /platform:x64 "/win32icon:$PSScriptRoot\src\Explorer.ico" /optimize+ "/win32manifest:$PSScriptRoot\src\app.manifest" "/out:$output" /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Xml.dll /r:System.Runtime.Serialization.dll /r:System.IO.Compression.dll /r:System.Management.dll /r:System.Security.dll /r:System.Xaml.dll "/r:$wpf\PresentationCore.dll" "/r:$wpf\WindowsBase.dll" $sources
if ($LASTEXITCODE -ne 0) { throw 'ビルドに失敗しました。' }
