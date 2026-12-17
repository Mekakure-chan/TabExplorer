# Run from an x64 MSVC developer shell. The normal build uses the bundled DLL.
param([Parameter(Mandatory=$true)][string]$Archive)
$ErrorActionPreference = 'Stop'
# https://storage.googleapis.com/downloads.webmproject.org/releases/webp/libwebp-1.6.0-windows-x64.zip
if ((Get-FileHash -LiteralPath $Archive).Hash -ne '48886F506B21F62E4661F0F4CBFCA19800897C385128E8902542D29A950C93F1') { throw 'Unexpected libwebp archive' }
$work = Join-Path $env:TEMP ('TabWebP-' + [Guid]::NewGuid().ToString('N'))
Expand-Archive -LiteralPath $Archive -DestinationPath $work
$package = Join-Path $work 'libwebp-1.6.0-windows-x64'
Push-Location $work
try {
    & cl.exe /nologo /O2 /W4 /MT /LD /std:c11 /guard:cf "/I$package\include" "$PSScriptRoot\src\TabWebP.c" /link /MACHINE:X64 /OPT:REF /OPT:ICF /DYNAMICBASE /NXCOMPAT /OUT:TabWebP.dll "$package\lib\libwebp.lib" "$package\lib\libwebpdemux.lib"
    if ($LASTEXITCODE) {throw 'Decoder build failed'}
    Copy-Item -LiteralPath .\TabWebP.dll -Destination $PSScriptRoot -Force
} finally { Pop-Location }