param([Parameter(Mandatory=$true)][string]$SumiProject)
$ErrorActionPreference='Stop'
$homeDir=Split-Path $PSScriptRoot
$bundle=Join-Path $homeDir 'Sumi'
$env:NODE_PATH=Join-Path $SumiProject 'node_modules'
& "$env:NODE_PATH\.bin\esbuild.cmd" "$PSScriptRoot\run.js" --bundle --minify --platform=browser "--outfile=$bundle\web\run.js"
if($LASTEXITCODE){throw "JS build failed"}
& "$env:WINDIR\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:exe /codepage:65001 /platform:x64 /optimize+ "/out:$bundle\SumiWorker.exe" /r:System.Windows.Forms.dll /r:System.Drawing.dll "/r:$bundle\Microsoft.Web.WebView2.Core.dll" "$PSScriptRoot\Worker.cs"
if($LASTEXITCODE){throw "Worker build failed"}
