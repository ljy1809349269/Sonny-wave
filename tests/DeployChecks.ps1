# Exercise the actual workspace publisher without touching the live program.
# The tiny stand-in below never initializes the player, writes a profile or
# displays a window. It has a bounded lifetime even if the test is interrupted.
#Requires -Version 7.0
[CmdletBinding()]
param([switch] $Candidate)
$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $PSScriptRoot
. (Join-Path $project 'packaging\Tools.ps1')
$output = if ($Candidate) { "src\bin\$(Get-SonnyCandidateFolder)\standalone" } else { 'src\bin\standalone' }
$binary = Join-Path $project "$output\Sonny wave.exe"
$release = Get-SonnyHash $binary
$check = Join-Path $project '.check'
if ((Get-Item -LiteralPath $check -Force).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw 'Linked test directory.' }
$root = Join-Path $check ('deployment-' + [Guid]::NewGuid().ToString('N'))
$build = Join-Path $root $output
$tools = Join-Path $root 'packaging'
$null = [IO.Directory]::CreateDirectory($build)
$null = [IO.Directory]::CreateDirectory($tools)
Copy-Item -LiteralPath (Join-Path $project 'build.ps1') -Destination $root
foreach ($name in 'Tools.ps1','VersionSlot.cs','ShellIcon.cs','Shortcut.ps1','IconResources.cs') {
    Copy-Item -LiteralPath (Join-Path $project "packaging\$name") -Destination $tools
}
Copy-Item -LiteralPath $binary -Destination $build
$entry = Join-Path $root 'Sonny wave.exe'
$previous = Join-Path $root '.rollback\previous.bin'
$source = Join-Path $root 'StandIn.cs'
$inputText = @"
using System;
using System.IO;
using System.Threading;
static class StandIn
{
    static int Main()
    {
        string root = AppDomain.CurrentDomain.BaseDirectory;
        File.WriteAllText(Path.Combine(root, "running.flag"),"ready");
        for (int i = 0; i < 1000; ++i)
        {
            if (File.Exists(Path.Combine(root, "finish.flag"))) return 0;
            Thread.Sleep(100);
        }
        return 2;
    }
}
"@
[IO.File]::WriteAllText($source,$inputText)
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
Add-Type -AssemblyName System.Drawing
$oldArtwork = Join-Path $root 'fixture.ico'
$iconFile = [IO.File]::Create($oldArtwork)
try { [Drawing.SystemIcons]::Information.Save($iconFile) } finally { $iconFile.Dispose() }
& $compiler /nologo /target:winexe /platform:x64 /optimize+ "/win32icon:$oldArtwork" "/out:$entry" $source
if ($LASTEXITCODE) { throw 'Stand-in compilation failed.' }
$initial = Get-SonnyHash $entry
$hostProgram = Join-Path $PSHOME 'pwsh.exe'
$icons = Join-Path $root 'assets'
$desktop = Join-Path $root 'desktop'
$null = [IO.Directory]::CreateDirectory($icons)
$null = [IO.Directory]::CreateDirectory($desktop)
$newArtwork = Join-Path $project 'assets\SonnyWave.ico'
if (-not ('SonnyWave.Distribution.IconResources' -as [type])) {
    Add-Type -Path (Join-Path $project 'packaging\IconResources.cs')
}
$link = Join-Path $desktop 'Sonny wave.lnk'
function Set-SonnyFixtureIcon([string] $Artwork) {
    # Replace the ICO atomically as Icon.ps1 does. Overwriting it would also
    # change the bytes behind a previous artwork-specific hard link.
    $stage = Join-Path $icons 'next.ico'
    [IO.File]::Copy($Artwork,$stage)
    [IO.File]::Move($stage,(Join-Path $icons 'SonnyWave.ico'),$true)
}
function Test-SonnyDeploymentIcon([string] $Artwork, [string] $Prior) {
    $count = [SonnyWave.Distribution.IconResources]::Check($entry,[IO.File]::ReadAllBytes($Artwork))
    if ($count -lt 1) { throw 'Missing embedded icon frames.' }
    "OK all $count native icon frames match the expected artwork"
    $label = (Get-SonnyHash $Artwork).Substring(0,12)
    $aliasFile = Join-Path $icons "SonnyWave.Desktop-$label.ico"
    if ((Get-SonnyHash $aliasFile) -ne (Get-SonnyHash $Artwork)) { throw 'Shortcut artwork mismatch.' }
    $scope = @('-Player',$entry,'-Reference',$Artwork,'-Shortcut',$link)
    if ($Prior) { $scope += @('-PreviousArtwork',$Prior) }
    & $hostProgram -NoProfile -NonInteractive -File (Join-Path $PSScriptRoot 'ShellIconChecks.ps1') @scope
    if ($LASTEXITCODE -ne 0) { throw 'Deployed file list icon verification failed.' }
}
Set-SonnyFixtureIcon $oldArtwork
& (Join-Path $tools 'Shortcut.ps1') -DesktopDirectory $desktop -ExistingOnly
if (Test-Path -LiteralPath $link) { throw 'Publication must not recreate a deleted shortcut.' }
& (Join-Path $tools 'Shortcut.ps1') -DesktopDirectory $desktop
Test-SonnyDeploymentIcon $oldArtwork
Set-SonnyFixtureIcon $newArtwork
$log = Join-Path $root 'publish.log'
$errors = Join-Path $root 'publish-error.log'
$start = Join-Path $root 'running.flag'
$signal = Join-Path $root 'finish.flag'
$sentinel = Join-Path $root 'settings.json'
[IO.File]::WriteAllText($sentinel,'{"test":"never change"}')
$untouched = Get-SonnyHash $sentinel
$running = Start-Process -FilePath $entry -WorkingDirectory $root -WindowStyle Hidden -PassThru
try {
    $watch = [Diagnostics.Stopwatch]::StartNew()
    while (-not (Test-Path -LiteralPath $start)) {
        if ($running.HasExited -or $watch.Elapsed.TotalSeconds -gt 10) { throw 'Stand-in startup failed.' }
        Start-Sleep -Milliseconds 80
    }
    $argsList = @('-NoProfile','-NonInteractive','-File','.\build.ps1','-PreviousHash',$initial,'-VerifiedHash',$release,
        '-DesktopDirectory',('"' + $desktop + '"'))
    if ($Candidate) { $argsList += '-Candidate' }
    $publisher = Start-Process -FilePath $hostProgram -WorkingDirectory $root -WindowStyle Hidden -PassThru -ArgumentList $argsList -RedirectStandardOutput $log -RedirectStandardError $errors
    try {
        while (-not ((Test-Path -LiteralPath $log) -and (Select-String -LiteralPath $log -SimpleMatch -Quiet 'Waiting for this copy'))) {
            if ($publisher.HasExited -or $watch.Elapsed.TotalSeconds -gt 78) {
                throw ('Publisher failed to wait. ' + (Get-Content -LiteralPath $errors -Raw))
            }
            Start-Sleep -Milliseconds 100
        }
        if ($running.HasExited -or $publisher.HasExited -or (Get-SonnyHash $entry) -ne $initial -or (Test-Path -LiteralPath $previous)) {
            throw 'Replacement started while active.'
        }
        [IO.File]::WriteAllText($signal,'natural exit')
        if (-not $running.WaitForExit(6000) -or $running.ExitCode -ne 0) { throw 'Stand-in did not close.' }
        if (-not $publisher.WaitForExit(45000) -or $publisher.ExitCode -ne 0) {
            throw ('Post-exit publisher failed. ' + (Get-Content -LiteralPath $errors -Raw))
        }
    } finally { $publisher.Dispose() }
} finally {
    if (-not $running.HasExited) {
        [IO.File]::WriteAllText($signal,'release on error')
        $null = $running.WaitForExit(6000)
    }
    $running.Dispose()
}
if ((Get-SonnyHash $entry) -ne $release -or (Get-SonnyHash $previous) -ne $initial) { throw 'Publication mismatch.' }
Test-SonnyDeploymentIcon $newArtwork $oldArtwork
Test-SonnyExecutable $entry
# Use the same lookup as NotifyIcon in Widget. Updating the desktop .lnk
# cannot change the HICON already held by a running player.
$trayIcon = [Drawing.Icon]::ExtractAssociatedIcon($entry)
if (-not $trayIcon) { throw 'Missing tray icon.' }
try {
    $master = [Drawing.Icon]::new((Join-Path $project 'assets\SonnyWave.ico'),$trayIcon.Width,$trayIcon.Height)
    try {
        $want = $master.ToBitmap()
        $got = $trayIcon.ToBitmap()
        try {
            if ($got.Size -ne $want.Size) { throw 'Tray icon size does not match.' }
            for ($y=0; $y -lt $got.Height; ++$y) {
                for ($x=0; $x -lt $got.Width; ++$x) {
                    if ($got.GetPixel($x,$y).ToArgb() -ne $want.GetPixel($x,$y).ToArgb()) {
                        throw 'Deployed tray artwork does not match the release.'
                    }
                }
            }
            Write-Output "OK tray icon resolved from the deployed executable at $($got.Width) px"
        } finally { $want.Dispose(); $got.Dispose() }
    } finally { $master.Dispose() }
} finally { $trayIcon.Dispose() }
# A rollback restores the executable only. The project master stays new.
& (Join-Path $root 'build.ps1') -Rollback -DesktopDirectory $desktop | Out-Null
if ((Get-SonnyHash $entry) -ne $initial -or (Get-SonnyHash $previous) -ne $release -or (Get-SonnyHash $sentinel) -ne $untouched) {
    throw 'Rollback mismatch.'
}
Test-SonnyDeploymentIcon $oldArtwork $newArtwork
$shell = New-Object -ComObject WScript.Shell
try {
    $custom = $shell.CreateShortcut($link)
    try { $custom.IconLocation = $oldArtwork + ',0'; $custom.Save() }
    finally { $null = [Runtime.InteropServices.Marshal]::ReleaseComObject($custom) }
} finally { $null = [Runtime.InteropServices.Marshal]::ReleaseComObject($shell) }
$originalLink = Get-SonnyHash $link
& (Join-Path $tools 'Shortcut.ps1') -DesktopDirectory $desktop -ExistingOnly
if ((Get-SonnyHash $link) -ne $originalLink) { throw 'User-selected icon changed.' }
Write-Output 'OK no shortcut creation or custom icon replacement during automatic refresh'
Write-Output 'OK real publisher waited for normal process exit, verified deployment and rollback on isolated files'
