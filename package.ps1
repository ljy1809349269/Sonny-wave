[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^[A-Fa-f0-9]{64}$')][string] $VerifiedHash,
    [switch] $Release
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'packaging\Tools.ps1')
Push-Location -LiteralPath $PSScriptRoot
$oldRoll = $env:DOTNET_ROLL_FORWARD
$oldRoot = $env:DOTNET_ROOT
try {
    $payload = Join-Path $PSScriptRoot 'src\bin\standalone\Sonny wave.exe'
    $entry = 'Sonny wave.exe'
    $hash = Get-SonnyHash $payload
    if ($hash -ne $VerifiedHash) { throw 'The verified executable changed.' }
    $version = (Get-Item -LiteralPath $payload).VersionInfo.ProductVersion.Split('+')[0]
    if ($Release -and $version -notmatch '^\d+\.\d+\.\d+$') { throw 'Only stable builds can be promoted.' }
    $wix = Join-Path $PSScriptRoot '.tools\wix\wix.exe'
    $ui = Join-Path $PSScriptRoot '.tools\wix\WixToolset.UI.wixext.dll'
    if ((Get-SonnyHash $ui) -ne 'BBE4A8A9BF934EF1BF87A7CFB54AEEB6953BE7313ECB800D2BBF3C403BF21361') { throw 'Unexpected WiX UI extension.' }
    # A changed master must never ship next to a previously built EXE.
    & (Join-Path $PSScriptRoot 'packaging\Icon.ps1') -Executable $payload
    Test-SonnyExecutable $payload
    $sandbox = Join-Path $PSScriptRoot ('.check\dist-' + [Guid]::NewGuid().ToString('N'))
    $stage = Join-Path $sandbox 'package'
    $null = [IO.Directory]::CreateDirectory($stage)
    $zipFile = Join-Path $stage 'Sonny wave.zip'
    $installer = Join-Path $stage 'Sonny wave.msi'
    $manifest = Join-Path $stage 'SHA256SUMS.txt'
    $short = $version.Split('-')[0]
    $env:DOTNET_ROOT = Split-Path -Parent (Get-SonnyDotnet)
    $env:DOTNET_ROLL_FORWARD = 'Major'
    if ((& $wix --version) -notlike '4.0.6*') { throw 'Unexpected WiX build.' }
    $setup = Join-Path $sandbox 'setup'
    & (Join-Path $PSScriptRoot 'packaging\BuildSetup.ps1') -OutputDirectory $setup -ProbeSource (Join-Path $PSScriptRoot 'packaging\SetupChecks.cs')
    & (Join-Path $setup 'SetupProbe.exe') (Join-Path $sandbox 'setup-checks') $short
    if ($LASTEXITCODE) { throw 'Setup dialog or shortcut checks failed.' }
    $actions = Join-Path $setup 'SonnySetup.CA.dll'
    & $wix build packaging/SonnyWave.wxs -arch x64 -culture zh-CN -ext $ui -d "ProductVersion=$short" -d "Payload=$payload" -d "SetupActions=$actions" -pdbtype none -intermediateFolder (Join-Path $sandbox 'wix') -o $installer
    if ($LASTEXITCODE) { throw 'MSI build failed.' }
    # ICE91 describes a possible per-machine installation. This package deliberately
    # supports a single user. Keep the informational warning visible, check scope below.
    & $wix msi validate $installer -intermediateFolder (Join-Path $sandbox 'validate')
    if ($LASTEXITCODE) { throw 'MSI validation failed.' }
    & (Join-Path $PSScriptRoot 'packaging\CheckMsi.ps1') -Installer $installer -ExpectedVersion $short
    $unpack = Join-Path $sandbox 'unpacked'
    & $wix msi decompile $installer -x $unpack -o (Join-Path $sandbox 'readback.wxs') -intermediateFolder (Join-Path $sandbox 'dump')
    if ($LASTEXITCODE -or (Get-SonnyHash (Join-Path $unpack 'File\PlayerExe')) -ne $hash) {
        throw 'MSI does not contain the exact verified build.'
    }
    $iconHash = Get-SonnyHash (Join-Path $PSScriptRoot 'assets\SonnyWave.ico')
    foreach ($resource in 'Binary\PlayerIcon','Icon\SonnyIcon') {
        if ((Get-SonnyHash (Join-Path $unpack $resource)) -ne $iconHash) { throw 'MSI icon mismatch.' }
    }
    if ((Get-SonnyHash (Join-Path $unpack 'Binary\SetupCode')) -ne (Get-SonnyHash $actions)) {
        throw 'MSI setup code mismatch.'
    }
    Write-Output 'OK install dialog and Start menu icon resources'
    $env:DOTNET_ROLL_FORWARD = $oldRoll
    $env:DOTNET_ROOT = $oldRoot

    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::Open($zipFile,[IO.Compression.ZipArchiveMode]::Create)
    try {
        $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$payload,$entry)
        $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,(Join-Path $PSScriptRoot 'packaging\Readme.txt'),'Readme.txt')
        $notices = @(Get-ChildItem -LiteralPath assets,assets\RuntimeNotices -Filter '*-*.txt' -File|Sort-Object Name)
        if ($notices.Count -ne 8) { throw 'Missing license texts.' }
        foreach ($item in $notices) {
            $null = [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip,$item.FullName,('Notices/'+$item.Name))
        }
    } finally { $zip.Dispose() }
    $image = Join-Path $sandbox 'portable'
    [IO.Compression.ZipFile]::ExtractToDirectory($zipFile,$image)
    $readback = Join-Path $image $entry
    if ((Get-SonnyHash $readback) -ne $hash -or (Get-SonnyHash $payload) -ne $hash) { throw 'ZIP verification failed.' }
    foreach ($item in $notices) {
        if ((Get-SonnyHash (Join-Path $image ('Notices\'+$item.Name))) -ne (Get-SonnyHash $item.FullName)) { throw 'Notice mismatch.' }
    }
    Test-SonnyExecutable $readback
    $msiHash=Get-SonnyHash $installer
    $zipHash=Get-SonnyHash $zipFile
    [IO.File]::WriteAllLines($manifest,[string[]]@("$hash  $entry","$zipHash  Sonny wave.zip","$msiHash  Sonny wave.msi"),[Text.Encoding]::ASCII)
    $runner = Join-Path $PSScriptRoot 'tests\bin\Release\net10.0-windows10.0.19041.0\WidgetChecks.dll'
    if (-not (Test-Path -LiteralPath $runner)) { throw 'Run verify.ps1 before packaging.' }
    $dotnet = Get-SonnyDotnet
    & $dotnet $runner --package-cycle $stage
    if ($LASTEXITCODE) { throw 'Isolated install and version switch failed.' }
    Write-Output "OK packaged $version / paired MSI and ZIP / executable SHA-256 $hash"
    if ($Release) {
        $delivery = Join-Path $PSScriptRoot 'release'
        $null=[IO.Directory]::CreateDirectory($delivery)
        if ((Get-Item -LiteralPath $delivery -Force).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw 'Linked release directory.' }
        $names = @('Sonny wave.msi','Sonny wave.zip','SHA256SUMS.txt')
        $known=Join-Path $delivery 'SHA256SUMS.txt'
        foreach ($name in $names) {
            $file=Join-Path $delivery $name
            if (-not (Test-Path -LiteralPath $file)) { continue }
            if ((Get-Item -LiteralPath $file -Force).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw 'Linked output.' }
            if ($name -ne 'SHA256SUMS.txt' -and
                (-not (Test-Path -LiteralPath $known) -or
                 ((Get-SonnyHash $file)+'  '+$name) -notin [IO.File]::ReadAllLines($known))) {
                throw 'Existing delivery is unrecognized.'
            }
        }
        foreach ($name in $names) {
            $source = Join-Path $stage $name
            $destination = Join-Path $delivery $name
            $expected = Get-SonnyHash $source
            if (Test-Path -LiteralPath $destination) {
                [IO.File]::Replace($source,$destination,[System.Management.Automation.Language.NullString]::Value)
            } else { [IO.File]::Move($source,$destination) }
            if ((Get-SonnyHash $destination) -ne $expected) { throw 'Release readback failed.' }
        }
        Write-Output 'OK release/Sonny wave.msi, release/Sonny wave.zip and release/SHA256SUMS.txt'
    } else {
        Write-Output "Verified local candidate at $stage"
    }
} finally {
    $env:DOTNET_ROLL_FORWARD = $oldRoll
    $env:DOTNET_ROOT = $oldRoot
    Pop-Location
}
