param([string]$TestLocation = $env:TEMP, [switch]$KeepFixture, [ValidateRange(0,30)][int]$DailyUseMinutes = 0, [string]$ScreenshotPath, [switch]$Offscreen)
$ErrorActionPreference = 'Stop'
$project = Split-Path $PSScriptRoot
$parent = (Resolve-Path -LiteralPath $TestLocation).Path
$leaf = 'TabExplorer-QA-' + [guid]::NewGuid().ToString('N')
$fixture = Join-Path $parent $leaf
[void][IO.Directory]::CreateDirectory($fixture)
$marker = Join-Path $fixture '.tabexplorer-qa'
[IO.File]::WriteAllText($marker,$leaf)
try {
    $compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    $wpf = Join-Path (Split-Path $compiler) 'WPF'
    $sources = @((Get-ChildItem (Join-Path $project 'src') -Filter '*.cs').FullName) + @((Get-ChildItem $PSScriptRoot -Filter '*.cs').FullName)
    $test = Join-Path $fixture 'Check.exe'
    Copy-Item -LiteralPath (Join-Path $project 'TabExplorer.exe.config') -Destination ($test + '.config')
    Copy-Item -LiteralPath (Join-Path $project 'TabWebP.dll') -Destination $fixture
    & $compiler /nologo /codepage:65001 /target:exe "/resource:$project\src\MekakureWorks.jpg,MekakureWorks.jpg" /main:TabExplorer.Check /platform:x64 "/win32manifest:$project\src\app.manifest" "/out:$test" /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Xml.dll /r:System.Runtime.Serialization.dll /r:System.IO.Compression.dll /r:System.Management.dll /r:System.Security.dll /r:System.Xaml.dll "/r:$wpf\PresentationCore.dll" "/r:$wpf\WindowsBase.dll" $sources
    if($LASTEXITCODE -ne 0){ throw 'テストをビルドできません。' }
    $app = Join-Path $project 'TabExplorer.exe'
    $stdout = Join-Path $fixture 'stdout.txt'
    $stderr = Join-Path $fixture 'stderr.txt'
    $start = New-Object Diagnostics.ProcessStartInfo
    $start.FileName = $test
    $start.Arguments = '"' + $fixture + '" "' + $app + '" ' + $DailyUseMinutes
    if($Offscreen){
        if($ScreenshotPath){ throw 'Offscreen cannot capture a desktop screenshot.' }
        $start.Arguments += ' --offscreen'
    }
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    $start.StandardOutputEncoding = $start.StandardErrorEncoding = [Text.Encoding]::UTF8
    $proc = [Diagnostics.Process]::Start($start)
    try {
        $output = $proc.StandardOutput.ReadToEndAsync()
        $errors = $proc.StandardError.ReadToEndAsync()
        $finished = $proc.WaitForExit(125000 + $DailyUseMinutes * 60000)
        if(!$finished){ $proc.Kill(); $proc.WaitForExit() }
        $exitCode = $proc.ExitCode
        [IO.File]::WriteAllText($stdout, $output.GetAwaiter().GetResult(), [Text.Encoding]::UTF8)
        [IO.File]::WriteAllText($stderr, $errors.GetAwaiter().GetResult(), [Text.Encoding]::UTF8)
    } finally {
        $proc.Dispose()
    }
    Get-Content -Encoding UTF8 -LiteralPath $stdout
    Get-Content -Encoding UTF8 -LiteralPath $stderr
    if(!$finished){ throw 'GUIテストがタイムアウトしました。' }
    if($ScreenshotPath -and (Test-Path -LiteralPath (Join-Path $fixture 'window.png'))){
        Copy-Item -LiteralPath (Join-Path $fixture 'window.png') -Destination $ScreenshotPath
    }
    if($exitCode -ne 0){ throw "テスト終了コード $exitCode" }
} finally {
    if($KeepFixture){ Write-Output $fixture }
    elseif((Test-Path -LiteralPath $marker) -and [IO.File]::ReadAllText($marker) -eq $leaf){
        $resolved = (Resolve-Path -LiteralPath $fixture).Path
        if([IO.Path]::GetFullPath((Join-Path $parent $leaf)) -eq $resolved -and (Split-Path $resolved -Leaf) -eq $leaf){
            Remove-Item -LiteralPath $resolved -Recurse -Force
        }
    }
}
