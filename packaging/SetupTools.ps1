# The MSI uses the .NET Framework MSI bridge only at setup time. The player
# and the portable download do not depend on the bridge or the WiX tools.
# DTF 5 handles impersonated actions running under the Installer service.
# Keep its runtime separate from the WiX 4 command line tool.
[CmdletBinding()]
param([switch] $Offline)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$tools = Join-Path $root '.tools\wix\dtf-5.0.2'
foreach ($path in (Join-Path $root '.tools'),(Join-Path $root '.tools\wix'),$tools,(Join-Path $root '.check')) {
    if ((Test-Path -LiteralPath $path) -and (Get-Item -LiteralPath $path -Force).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
        throw 'Refusing redirected tools or scratch folder.'
    }
}
$null = [IO.Directory]::CreateDirectory($tools)
$stage = Join-Path $root ('.check\setup-tools-' + [Guid]::NewGuid().ToString('N'))
$ProgressPreference = 'SilentlyContinue'
function Install-SonnySetupTool([string] $Package,[string] $Digest,[string[]] $Files) {
    $version = '5.0.2'
    $file = "$Package.$version.nupkg"
    $archive = Join-Path $tools $file
    if (-not (Test-Path -LiteralPath $archive)) {
        if ($Offline) { throw "Missing offline package $file" }
        $null = [IO.Directory]::CreateDirectory($stage)
        $temp = Join-Path $stage $file
        Invoke-WebRequest -Uri "https://api.nuget.org/v3-flatcontainer/$Package/$version/$file" -OutFile $temp -TimeoutSec 120
        if ((Get-FileHash -LiteralPath $temp).Hash -ne $Digest) { throw 'Setup package checksum mismatch.' }
        [IO.File]::Move($temp,$archive)
    }
    if ((Get-Item -LiteralPath $archive -Force).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or
        (Get-FileHash -LiteralPath $archive).Hash -ne $Digest) { throw "Unexpected package $file" }
    $zip = [IO.Compression.ZipFile]::OpenRead($archive)
    try {
        foreach ($name in $Files) {
            $entry = $zip.GetEntry($name)
            if (!$entry) { throw "Missing setup tool $name" }
            $dest = Join-Path $tools $entry.Name
            if (-not (Test-Path -LiteralPath $dest)) {
                [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,$dest)
            }
            $infile = $entry.Open()
            $hash = [Security.Cryptography.SHA256]::Create()
            try { $expected = [BitConverter]::ToString($hash.ComputeHash($infile)).Replace('-','') }
            finally { $infile.Dispose(); $hash.Dispose() }
            if ((Get-Item -LiteralPath $dest -Force).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or
                (Get-FileHash -LiteralPath $dest).Hash -ne $expected) { throw "Changed setup tool $name" }
        }
    } finally { $zip.Dispose() }
}
Install-SonnySetupTool 'wixtoolset.dtf.customaction' '0E0A762DB83E9DEA9AADB1C0EC3CB80A8757CEF1EFCA6D579682ABC2FA7D779A' @(
    'tools/WixToolset.Dtf.MakeSfxCA.exe','tools/WixToolset.Dtf.MakeSfxCA.exe.config',
    'tools/WixToolset.Dtf.Compression.dll','tools/WixToolset.Dtf.Compression.Cab.dll',
    'tools/WixToolset.Dtf.Resources.dll','tools/x64/SfxCA.dll')
Install-SonnySetupTool 'wixtoolset.dtf.windowsinstaller' '9AFBC9C8F0DD5BCB82F50055B5FEFF036E8BF28BD7F3FA8BD6442347B610CCA9' @(
    'lib/net20/WixToolset.Dtf.WindowsInstaller.dll')
Write-Output 'OK setup tools 5.0.2 and pinned digests'
