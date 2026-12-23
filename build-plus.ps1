param(
    [string]$Version = '2.0.10-plus.11',
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'publish'),
    [string]$Dotnet = 'dotnet'
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ($Version -notmatch '^\d+\.\d+\.\d+(?:-[A-Za-z0-9.-]+)?$') {
    throw 'Version must be a SemVer value without a v prefix.'
}
$packageName = "STranslatePlusPlus-$Version-win-x64"
$packagePath = Join-Path $OutputDirectory $packageName
$zipPath = Join-Path $OutputDirectory "$packageName.zip"
if ((Test-Path -LiteralPath $packagePath) -or (Test-Path -LiteralPath $zipPath)) {
    throw 'Release output already exists. Use a new version or OutputDirectory.'
}

function Invoke-Dotnet {
    & $Dotnet @args
    if ($LASTEXITCODE -ne 0) { throw "dotnet failed with exit code $LASTEXITCODE" }
}

Push-Location $PSScriptRoot
try {
    Invoke-Dotnet build src/STranslate.slnx -c Release --nologo
    Invoke-Dotnet test src/Tests/STranslate.Tests/STranslate.Tests.csproj -c Release --no-build --no-restore --nologo

    $hostDirectory = Join-Path $PSScriptRoot 'src/.artifacts/Release'
    $pluginProject = Join-Path $PSScriptRoot 'extensions/AzureSpeech/STranslate.Plugin.Tts.AzureSpeech.csproj'
    Invoke-Dotnet build $pluginProject -c Release "-p:STranslateHostDirectory=$hostDirectory" --nologo
    Invoke-Dotnet run --project extensions/AzureSpeech/Tests/Tests.csproj -c Release "-p:STranslateHostDirectory=$hostDirectory" --no-launch-profile

    Invoke-Dotnet publish src/STranslate/STranslate.csproj -c Release -r win-x64 --self-contained true '-p:PublishSingleFile=false' -o $packagePath --nologo
    $plugins = Join-Path $packagePath 'Plugins'
    New-Item -ItemType Directory -Path $plugins | Out-Null
    $projects = @(Get-ChildItem -LiteralPath 'src/Plugins' -Directory -Filter 'STranslate.Plugin.*' | Where-Object {
        $_.Name -notmatch 'Offline|离线' -and (Test-Path -LiteralPath (Join-Path $_.FullName "$($_.Name).csproj") -PathType Leaf)
    })
    if (!$projects.Count) { throw 'No built-in plugins found.' }
    foreach ($project in $projects) {
        $path = Join-Path $hostDirectory "Plugins/$($project.Name)"
        foreach ($file in @('plugin.json', "$($project.Name).dll")) {
            if (!(Test-Path -LiteralPath (Join-Path $path $file) -PathType Leaf)) { throw "Missing plugin file: $path/$file" }
        }
        foreach ($entry in @(Get-Item -LiteralPath $path) + @(Get-ChildItem -LiteralPath $path -Force -Recurse)) {
            if (($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
                $entry.Name -match 'Offline|离线|\.spkg$' -or
                ($entry.Name -eq 'plugin.json' -and $entry.DirectoryName -ne $path) -or
                ($entry.PSIsContainer -and $entry.FullName -ne $path -and $entry.Name -like 'STranslate.Plugin.*')) {
                throw "Unexpected plugin output: $entry"
            }
        }
        Copy-Item -LiteralPath $path -Destination $plugins -Recurse
    }
    $pluginDirectory = Join-Path $packagePath 'Plugins/STranslate.Plugin.Tts.AzureSpeech'
    New-Item -ItemType Directory -Path $pluginDirectory | Out-Null
    foreach ($file in @('STranslate.Plugin.Tts.AzureSpeech.dll', 'STranslate.Plugin.Tts.AzureSpeech.deps.json', 'plugin.json', 'icon.png', 'NAudio.Core.dll', 'NAudio.WinMM.dll')) {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot "extensions/AzureSpeech/artifacts/$file") -Destination $pluginDirectory
    }
    New-Item -ItemType Directory -Path (Join-Path $packagePath 'PortableConfig') | Out-Null
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'LICENSE') -Destination $packagePath

    $versionInfo = [System.Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $packagePath 'STranslate.dll'))
    if ($versionInfo.ProductVersion -ne $Version) { throw 'Package version does not match source assembly version.' }
    $runtimeConfig = Get-Content -LiteralPath (Join-Path $packagePath 'STranslate.runtimeconfig.json') -Raw | ConvertFrom-Json
    if (-not $runtimeConfig.runtimeOptions.includedFrameworks) { throw 'Package is not self-contained.' }
    foreach ($framework in $runtimeConfig.runtimeOptions.includedFrameworks) {
        if ([version]$framework.version -lt [version]'10.0.16') { throw "Unpatched runtime: $($framework.name) $($framework.version)" }
    }
    if ((Get-ChildItem -LiteralPath (Join-Path $packagePath 'PortableConfig') -Force | Measure-Object).Count -ne 0) {
        throw 'PortableConfig must be empty before packaging.'
    }
    foreach ($requiredFile in @('STranslate.exe', 'STranslate.Plugin.dll', 'hostfxr.dll', 'coreclr.dll', 'z_stranslate_host.exe', 'LICENSE')) {
        if (-not (Test-Path -LiteralPath (Join-Path $packagePath $requiredFile))) { throw "Missing package file: $requiredFile" }
    }

    foreach ($entry in Get-ChildItem -LiteralPath $packagePath -Force -Recurse) {
        if (($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            $entry.Name -match 'Offline|离线|\.(spkg|dpapi|log|db|sqlite3?|pdb|pfx|pem|key|onnx)$|^(\.env.*|ServiceSettings\.json|HotkeySettings\.json|Settings\.json)$') {
            throw "Unexpected file in public package: $entry"
        }
    }
    Compress-Archive -LiteralPath $packagePath -DestinationPath $zipPath
    $pluginVersion = (Get-Content -LiteralPath (Join-Path $pluginDirectory 'plugin.json') -Raw | ConvertFrom-Json).Version
    $pluginPackage = Join-Path $OutputDirectory "AzureSpeech-$pluginVersion.spkg"
    $pluginZip = Join-Path $OutputDirectory "AzureSpeech-$pluginVersion.zip"
    if ((Test-Path -LiteralPath $pluginPackage) -or (Test-Path -LiteralPath $pluginZip)) { throw 'Plugin package already exists.' }
    Compress-Archive -Path (Join-Path $pluginDirectory '*') -DestinationPath $pluginZip
    Move-Item -LiteralPath $pluginZip -Destination $pluginPackage
    $assets = @($zipPath, $pluginPackage)
    $checksumPath = Join-Path $OutputDirectory "SHA256SUMS-$Version.txt"
    $assets | ForEach-Object {
        $hash = Get-FileHash -LiteralPath $_ -Algorithm SHA256
        '{0}  {1}' -f $hash.Hash.ToLowerInvariant(), [System.IO.Path]::GetFileName($_)
    } | Set-Content -LiteralPath $checksumPath -Encoding utf8
    Write-Output "Portable package: $zipPath"
    Write-Output "Plugin package: $pluginPackage"
    Write-Output "SHA256 manifest: $checksumPath"
}
finally {
    Pop-Location
}
