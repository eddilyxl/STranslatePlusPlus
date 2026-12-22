param(
    [Parameter(Mandatory)] [string] $CT2,
    [Parameter(Mandatory)] [string] $SPM,
    [Parameter(Mandatory)] [string] $BuildDir
)
$ErrorActionPreference = 'Stop'
if (-not (Get-Command cl.exe -ErrorAction Ignore)) {
    $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
    $vs = if ($env:STOFFLINE_VS) { $env:STOFFLINE_VS } else { & $vswhere -utf8 -latest -products '*' -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath }
    $ms = (Get-ChildItem "$vs\VC\Tools\MSVC" -Directory | Sort-Object Name -Descending | Select-Object -First 1).FullName
    $sdk = "${env:ProgramFiles(x86)}\Windows Kits\10"
    $v = (Get-ChildItem "$sdk\Include" -Directory | Sort-Object Name -Descending | Select-Object -First 1).Name
    $env:PATH = "$ms\bin\Hostx64\x64;$sdk\bin\$v\x64;$vs\Common7\IDE\CommonExtensions\Microsoft\CMake\CMake\bin;$vs\Common7\IDE\CommonExtensions\Microsoft\CMake\Ninja;$env:PATH"
    $env:INCLUDE = "$ms\include;$sdk\Include\$v\ucrt;$sdk\Include\$v\shared;$sdk\Include\$v\um"
    $env:LIB = "$ms\lib\x64;$sdk\Lib\$v\ucrt\x64;$sdk\Lib\$v\um\x64"
}
cmake -G Ninja -S $PSScriptRoot -B $BuildDir "-DCT2:PATH=$CT2" "-DSPM:PATH=$SPM" -DCMAKE_BUILD_TYPE=Release '-DCMAKE_POLICY_VERSION_MINIMUM=3.5'
if ($LASTEXITCODE) { throw "CMake configure: $LASTEXITCODE" }
cmake --build $BuildDir --target STOffline -j 5
if ($LASTEXITCODE) { throw "Native build: $LASTEXITCODE" }
