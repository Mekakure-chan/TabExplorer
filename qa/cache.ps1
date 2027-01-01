param([string]$TestLocation=$env:TEMP,[string]$Benchmark)
$ErrorActionPreference='Stop'
$project=Split-Path $PSScriptRoot
$fixture=Join-Path (Resolve-Path -LiteralPath $TestLocation).Path ('TabExplorer-QA-'+[Guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($fixture)
try {
 $compiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
 $wpf=Join-Path (Split-Path $compiler) 'WPF'
 $sources=@((Get-ChildItem (Join-Path $project 'src') -Filter '*.cs').FullName)+@("$PSScriptRoot\CacheChecks.cs")
 $test=Join-Path $fixture 'CacheChecks.exe'
 & $compiler /nologo /codepage:65001 /target:exe /main:TabExplorer.CacheChecks /platform:x64 "/out:$test" /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Xml.dll /r:System.Runtime.Serialization.dll /r:System.IO.Compression.dll /r:System.Management.dll /r:System.Security.dll /r:System.Xaml.dll "/r:$wpf\PresentationCore.dll" "/r:$wpf\WindowsBase.dll" $sources
 if($LASTEXITCODE){throw 'compiler'}
 foreach($mode in 'cold','warm'){
  if($Benchmark){ & $test "$fixture\profile" $mode $Benchmark }else{ & $test "$fixture\profile" $mode }
  if($LASTEXITCODE){throw $mode}
 }
} finally {
 $resolved=(Get-Item -LiteralPath $fixture).FullName
 if($resolved -eq $fixture -and (Split-Path $resolved) -eq (Resolve-Path -LiteralPath $TestLocation).Path -and (Split-Path $resolved -Leaf) -match '^TabExplorer-QA-[0-9a-f]{32}$'){
  Remove-Item -LiteralPath $resolved -Recurse -Force
 }
}