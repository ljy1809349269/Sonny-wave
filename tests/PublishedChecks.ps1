# Smoke-test the actual published EXE, then use the corresponding win-x64
# assemblies from that publish with the detached, zero-gain playback tests.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidatePattern('^[a-fA-F0-9]{64}$')][string] $VerifiedHash,
    [ValidateRange(0,86400)][int] $Seconds = 0,
    [switch] $Candidate
)
$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $PSScriptRoot
. (Join-Path $project 'packaging\Tools.ps1')
$dotnet = Get-SonnyDotnet
$framework = 'net10.0-windows10.0.19041.0'
$tools = Join-Path $PSScriptRoot "bin\Release\$framework"
$output = Join-Path $project 'src\bin'
if ($Candidate) { $output = Join-Path $output (Get-SonnyCandidateFolder) }
$actual = Join-Path $output "Release\$framework\win-x64"
$exe = Join-Path $output 'standalone\Sonny wave.exe'
$testRoot = Join-Path $project '.check'
$case = Join-Path $testRoot ('published-' + [Guid]::NewGuid().ToString('N'))
$bin = Join-Path $case 'bin'
$art = Join-Path $case 'assets'
if ((Get-SonnyHash $exe) -ne $VerifiedHash) { throw 'Executable was changed.' }
$version = (Get-Item -LiteralPath $exe).VersionInfo.ProductVersion
$main = Join-Path $actual 'Sonny wave.dll'
$test = Join-Path $tools 'Sonny wave.dll'
if ((Get-Item -LiteralPath $main).VersionInfo.ProductVersion -ne $version -or
    (Get-Item -LiteralPath $test).VersionInfo.ProductVersion -ne $version) {
    throw 'Build tests and publish from the same revision.'
}
if ((Get-Item -LiteralPath $testRoot -Force).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw 'Linked test root.' }
Test-SonnyExecutable $exe
$null = [IO.Directory]::CreateDirectory($art)
Copy-Item -LiteralPath $tools -Destination $bin -Recurse
Copy-Item -LiteralPath (Join-Path $project 'assets\SeaGlass.png') -Destination $art
$hashes = @{}
foreach ($name in 'Sonny wave.dll','SonnyWave.Core.dll') {
    $source = Join-Path $actual $name
    $copy = Join-Path $bin $name
    $hashes[$name] = Get-SonnyHash $source
    Copy-Item -LiteralPath $source -Destination $copy -Force
    if ((Get-SonnyHash $copy) -ne $hashes[$name]) { throw "Unexpected $name" }
}
Write-Output "Published test $version / EXE $VerifiedHash / assemblies $($hashes['Sonny wave.dll']) $($hashes['SonnyWave.Core.dll'])"
$runner = Join-Path $bin 'WidgetChecks.dll'
Push-Location -LiteralPath $case
try {
    foreach ($check in '--release-gates','--quiet-audio','--hearts') {
        & $dotnet $runner $check
        if ($LASTEXITCODE) { throw "Published assemblies failed $check" }
    }
    if ($Seconds -gt 0) {
        & $dotnet $runner --rc-soak $Seconds
        if ($LASTEXITCODE) { throw 'Published assembly endurance failed.' }
    }
} finally {
    Pop-Location
}
if ((Get-SonnyHash $exe) -ne $VerifiedHash) { throw 'Executable changed during checks.' }
foreach ($name in $hashes.Keys) {
    if ((Get-SonnyHash (Join-Path $bin $name)) -ne $hashes[$name] -or
        (Get-SonnyHash (Join-Path $actual $name)) -ne $hashes[$name]) {
        throw "Assembly changed during checks: $name"
    }
}
Write-Output "OK packaged self-check, published modules, audio and release gates, seconds=$Seconds"
