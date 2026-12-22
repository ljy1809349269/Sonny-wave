# Optional, developer-only bootstrap. No installer, PATH, registry or global tool changes.
[CmdletBinding()]
param([switch] $Packaging, [switch] $Offline)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$root = Split-Path -Parent $PSScriptRoot
$toolsPath = Join-Path $root '.tools'
$stage = Join-Path $root ('.check\prepare-' + [Guid]::NewGuid().ToString('N'))
$sdk = '10.0.405'
$version = '4.0.6'

function Get-SonnyArtifact([string] $Url, [string] $File, [string] $Digest) {
    if ($Offline) { throw "Missing local tool ($File) in offline mode." }
    $null = [IO.Directory]::CreateDirectory($stage)
    $dest = Join-Path $stage $File
    Invoke-WebRequest $Url -UseBasicParsing -TimeoutSec 900 -OutFile $dest
    $algorithm = if ($Digest.Length -eq 128) { 'SHA512' } else { 'SHA256' }
    if ((Get-FileHash -LiteralPath $dest -Algorithm $algorithm).Hash -ne $Digest) {
        throw "Rejected download ($File)."
    }
    return $dest
}

$runtime = Join-Path $toolsPath 'dotnet'
$dotnet = Join-Path $runtime 'dotnet.exe'
$null = [IO.Directory]::CreateDirectory($toolsPath)
foreach ($directory in @($toolsPath, $runtime, (Join-Path $toolsPath 'wix'), (Join-Path $root '.check'))) {
    if ((Test-Path -LiteralPath $directory) -and
        (Get-Item -LiteralPath $directory -Force).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
        throw 'Choose a workspace without redirected tool directories.'
    }
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
if (-not (Test-Path -LiteralPath $runtime)) {
    $file = "dotnet-sdk-$sdk-win-x64.zip"
    $archive = Get-SonnyArtifact "https://builds.dotnet.microsoft.com/dotnet/Sdk/$sdk/$file" $file '0f6f74b00a3a610520f722ae54ef00fdd5039df797eae23f42ed705a0d7d156759ca4aedbf888f5039d60d75e9a547e330e03e3f73a567a06c519fb09237c282'
    [IO.Compression.ZipFile]::ExtractToDirectory($archive, $runtime)
}
if ((Get-AuthenticodeSignature -LiteralPath $dotnet).Status -ne 'Valid' -or (& $dotnet --version) -ne $sdk) {
    throw 'Unexpected workspace .NET SDK. No files will be overwritten.'
}
Write-Output "OK .NET SDK $sdk"
if (-not $Packaging) { return }

$wixRoot = Join-Path $toolsPath 'wix'
$wix = Join-Path $wixRoot 'wix.exe'
$ui = Join-Path $wixRoot 'WixToolset.UI.wixext.dll'
$toolHash = 'A94DD42AE1FB56B32DA180E2173CEDA4F0D10B4C8871C5EE59ECB502131A1EB6'
if (-not (Test-Path -LiteralPath $wixRoot)) {
    $file = "wix.$version.nupkg"
    $archive = Get-SonnyArtifact "https://api.nuget.org/v3-flatcontainer/wix/$version/$file" $file $toolHash
    $config = Join-Path $stage 'NuGet.Config'
    [IO.File]::WriteAllText($config,'<configuration><packageSources><clear/><add key="verified" value="."/></packageSources></configuration>')
    & $dotnet tool install wix --tool-path $wixRoot --configfile $config --version $version
    if ($LASTEXITCODE) { throw 'WiX installation failed.' }
}
$source = Join-Path $wixRoot ".store\wix\$version\wix\$version\wix.$version.nupkg"
if (-not (Test-Path -LiteralPath $wix) -or (Get-FileHash -LiteralPath $source).Hash -ne $toolHash) { throw 'Unexpected WiX source.' }
if (-not (Test-Path -LiteralPath $ui)) {
    $file = "wixtoolset.ui.wixext.$version.nupkg"
    $archive = Get-SonnyArtifact "https://api.nuget.org/v3-flatcontainer/wixtoolset.ui.wixext/$version/$file" $file 'E92C4DDAC5D17F5360291AB856C676E19FD92AF14DAFFB5D5D4B8E1E9C716B47'
    $zip = [IO.Compression.ZipFile]::OpenRead($archive)
    try {
        [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry('wixext4/WixToolset.UI.wixext.dll'),$ui)
    } finally { $zip.Dispose() }
}
if ((Get-FileHash -LiteralPath $ui).Hash -ne 'BBE4A8A9BF934EF1BF87A7CFB54AEEB6953BE7313ECB800D2BBF3C403BF21361') {
    throw 'Unexpected WiX UI extension.'
}
Write-Output "OK WiX and UI $version"
& (Join-Path $PSScriptRoot 'SetupTools.ps1') -Offline:$Offline
if (Test-Path -LiteralPath $stage) { Write-Output "Verified tool downloads in $stage" }
