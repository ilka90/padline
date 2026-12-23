# Builds dist\PadlineApo.dll. Needs g++ for x64, for example from https://github.com/skeeto/w64devkit
param([string]$Gxx = 'g++')
$ErrorActionPreference = 'Stop'
$dist = "$PSScriptRoot\..\dist"
New-Item -ItemType Directory -Force $dist | Out-Null
$common = '-std=c++17', '-O2', '-Wall', '-Wextra', '-Wno-cast-function-type', '-static', '-s'
& $Gxx $common -shared '-Wl,--dynamicbase,--nxcompat' -o "$dist\PadlineApo.dll" "$PSScriptRoot\PadlineApo.cpp" "$PSScriptRoot\PadlineApo.def" -lole32 -luuid
if ($LASTEXITCODE -ne 0) { exit 1 }
Write-Output 'Built dist\PadlineApo.dll'
