#Requires -Version 7.0
[CmdletBinding()]
param([Parameter(Mandatory)][string]$OutputDirectory,
      [string]$PlatformSource = (Join-Path $PSScriptRoot 'SetupPlatform.cs'),
      [string]$ProbeSource)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'Tools.ps1')
$project=Split-Path -Parent $PSScriptRoot
$folder=[IO.Path]::GetFullPath($OutputDirectory)
$check=[IO.Path]::GetFullPath((Join-Path $project '.check'))
if (!$folder.StartsWith($check+'\',[StringComparison]::OrdinalIgnoreCase)) { throw 'Use a fresh setup staging directory in .check' }
if (Test-Path -LiteralPath $folder) { throw 'Setup output folder already exists.' }
& (Join-Path $PSScriptRoot 'SetupTools.ps1') -Offline
$null=[IO.Directory]::CreateDirectory($folder)
$dtf=Join-Path $project '.tools\wix\dtf-5.0.2'
$dotnet = Get-SonnyDotnet
$sdk=(& $dotnet --version)
$csc=Join-Path (Split-Path -Parent $dotnet) "sdk\$sdk\Roslyn\bincore\csc.dll"
$clr=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$runtime=Join-Path $folder 'WixToolset.Dtf.WindowsInstaller.dll'
Copy-Item -LiteralPath (Join-Path $dtf 'WixToolset.Dtf.WindowsInstaller.dll') -Destination $runtime
$config=Join-Path $PSScriptRoot 'CustomAction.config'
$inputs=@('ProfileStorage','ProfileFiles','StartupEntry','RemoveProfile','SetupActions','SetupModel','SetupWindow') |
    ForEach-Object {Join-Path $PSScriptRoot "$_.cs"}
$arguments=@('/nologo','/noconfig','/nostdlib+','/langversion:latest','/optimize+','/deterministic','/platform:x64',
    '/utf8output','/codepage:65001','/warnaserror+',"/reference:$runtime",('/resource:'+(Join-Path $project 'assets\SonnyWave.ico')+',SonnyWave.Icon'))
foreach($ref in 'mscorlib','System','System.Core','System.Xml','System.Drawing','System.Xaml','System.Windows.Forms','Microsoft.CSharp','WPF\WindowsBase','WPF\PresentationFramework','WPF\PresentationCore'){
    $arguments+=('/reference:'+(Join-Path $clr "$ref.dll"))
}
$assembly=Join-Path $folder 'SonnySetup.dll'
& $dotnet $csc @arguments /target:library "/out:$assembly" @inputs $PlatformSource
if ($LASTEXITCODE) { throw 'Setup action compilation failed.' }
$actions=Join-Path $folder 'SonnySetup.CA.dll'
& (Join-Path $dtf 'WixToolset.Dtf.MakeSfxCA.exe') $actions (Join-Path $dtf 'SfxCA.dll') $assembly $runtime $config
if ($LASTEXITCODE -or !(Test-Path -LiteralPath $actions)) {throw 'Failed to package installer actions.'}
if ($ProbeSource) {
    $probe=Join-Path $folder 'SetupProbe.exe'
    & $dotnet $csc @arguments /target:exe "/out:$probe" @inputs $PlatformSource $ProbeSource
    if ($LASTEXITCODE) {throw 'Setup probe compilation failed.'}
    Copy-Item -LiteralPath $config -Destination ($probe+'.config')
}
