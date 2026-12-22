param(
    [Parameter(Mandatory)] [string] $CT2,
    [Parameter(Mandatory)] [string] $SPM,
    [Parameter(Mandatory)] [string] $BuildDir,
    [Parameter(Mandatory)] [string] $OutputFile,
    [ValidateSet('en-zh','zh-en','both')] [string] $Direction = 'both',
    [string] $ModelCache = (Join-Path $BuildDir 'models')
)
$ErrorActionPreference = 'Stop'
if (Test-Path -LiteralPath $OutputFile) { throw '请使用新文件名。' }
$rev = '7f65fa5bcb2b6416c0e98fcc551c25663701db41'
$models = @{
    'en-zh' = @('opus-mt-small320d-opus100-joint32k-ft-money-coffee-ct2-int8',
        '8F6496ADFC930CBFECBE8281112197705C488FAB47D34B4829B06D7F478909AF',
        '343B24ACB98B80F65CDEBE97EB7CABD0ABB007B2B91914A7AA36D620D05C4221',
        'A7376685D270E95472699D936B99400F3ADBF03193FC0B2F32013A79F4624E8D',
        '3B4A99B20EF08DB686726C8A47AEBAB40ACA2F6B0C9F86E2781E742A267639DB')
    'zh-en' = @('opus-mt-tiny-zh-en-ct2-int8',
        '4244772990E30069563E3DDFB4AD6DC95BDFD2AC3DE667EA8858C9B0A8433FA8',
        '964E83CDD05F020CAC107A0A88F4C9657EFAE136B2FCDBB61DBA0033B007463F',
        'E5A74E48884ABA9F643C986B096106129EC9D94DF5ABEAE178425A470A7E3EBF',
        'E5528A5C3685D08F8868902D31FEBEB763EEA8519F9997F43B05964B02554640')
}
$entries = @{'STOffline.exe' = "$BuildDir\STOffline.exe"; 'README.md' = "$PSScriptRoot\README.md"}
foreach ($pair in $models.Keys) {
    if ($Direction -ne 'both' -and $Direction -ne $pair) { continue }
    $null = [IO.Directory]::CreateDirectory("$ModelCache\$pair")
    $i = 0
    foreach ($file in 'config.json','model.bin','shared_vocabulary.json','source.spm') {
        $path = "$ModelCache\$pair\$file"
        if (!(Test-Path -LiteralPath $path)) {
            Invoke-WebRequest "https://raw.githubusercontent.com/zhangrr/ios-translate/$rev/$($models[$pair][0])/$file" -OutFile $path
        }
        $i++
        if ((Get-FileHash -LiteralPath $path).Hash -ne $models[$pair][$i]) { throw "模型校验失败：$path" }
        $entries["$pair/$file"] = $path
    }
}
$third = "$CT2\third_party"
$licenses = @{
    CTranslate2=$CT2; SentencePiece=$SPM; protobuf="$SPM\third_party\protobuf-lite"
    ruy="$third\ruy"; cpuinfo="$third\ruy\third_party\cpuinfo"; clog="$third\ruy\third_party\cpuinfo\deps\clog"
    cpu_features="$third\cpu_features"; spdlog="$third\spdlog"
}
foreach ($key in $licenses.Keys) { $entries["licenses/$key.txt"] = "$($licenses[$key])\LICENSE" }
$entries['licenses/fmt.txt'] = "$third\spdlog\include\spdlog\fmt\bundled\fmt.license.rst"
dotnet build "$PSScriptRoot\STranslate.Plugin.Translate.Offline.csproj" -c Release -v quiet
if ($LASTEXITCODE) { throw '插件编译失败。' }
foreach ($name in 'icon.png','plugin.json','STranslate.Plugin.Translate.Offline.dll') {
    $entries[$name] = "$PSScriptRoot\artifacts\$name"
}
foreach ($path in $entries.Values) { if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "缺少文件：$path" } }
$zip = [IO.Compression.ZipFile]::Open($OutputFile, 'Create')
try {
    foreach ($entry in $entries.GetEnumerator()) {
        $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $entry.Value, $entry.Key)
    }
} finally { $zip.Dispose() }
Get-Item -LiteralPath $OutputFile | Select-Object Name,Length
