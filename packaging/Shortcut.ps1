#Requires -Version 7.0
# Explicit, workspace-only shortcut creation and refresh. Never restart Explorer.
[CmdletBinding()]
param(
    [switch] $ExistingOnly,
    [string] $DesktopDirectory = [Environment]::GetFolderPath([Environment+SpecialFolder]::DesktopDirectory)
)
$ErrorActionPreference = 'Stop'
$project = Split-Path -Parent $PSScriptRoot
$program = Join-Path $project 'Sonny wave.exe'
$master = Join-Path $project 'assets\SonnyWave.ico'
$desktop = Get-Item -LiteralPath $DesktopDirectory -Force
if (-not $desktop.PSIsContainer -or $desktop.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
    throw 'Expected a local desktop directory.'
}
$path = Join-Path $desktop.FullName 'Sonny wave.lnk'
$existing = Test-Path -LiteralPath $path
if ($ExistingOnly -and !$existing) { return }
foreach ($file in $program,$master) {
    $item = Get-Item -LiteralPath $file -Force
    if ($item.PSIsContainer -or $item.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
        throw "Expected a local workspace file at $file."
    }
}
$assets = Split-Path -Parent $master
if ((Get-Item -LiteralPath $assets).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw 'Linked assets folder.' }
$hash = (Get-FileHash -LiteralPath $master -Algorithm SHA256).Hash
# Explorer can retain old pixels for an unchanged ICO path and index. Use a
# name derived from the artwork so it only changes when the artwork changes.
$icon = Join-Path $assets ('SonnyWave.Desktop-' + $hash.Substring(0,12) + '.ico')
if ($existing) {
    $file = Get-Item -LiteralPath $path -Force
    if ($file.PSIsContainer -or $file.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) {
        throw 'Existing shortcut is linked or invalid.'
    }
}
$shell = New-Object -ComObject WScript.Shell
$changed = $false
try {
    $link = $shell.CreateShortcut($path)
    try {
        if ($existing) {
            if ($link.TargetPath -ine $program -or $link.Arguments -or $link.WorkingDirectory -ine $project) {
                if ($ExistingOnly) { return }
                throw 'A different or customized desktop shortcut already uses this name.'
            }
            if ($ExistingOnly) {
                $prior = $link.IconLocation.Replace(', ',',')
                $owned = '^' + [regex]::Escape((Join-Path $assets 'SonnyWave.Desktop-')) + '[A-F0-9]{12}\.ico,0$'
                if ($prior -ine ($master+',0') -and $prior -notmatch $owned) { return }
                # The checked-out master can differ from the version being
                # restored. Never force the wrong artwork onto a managed link.
                if (-not ('SonnyWave.Distribution.IconResources' -as [type])) {
                    Add-Type -Path (Join-Path $PSScriptRoot 'IconResources.cs')
                }
                try {
                    $null = [SonnyWave.Distribution.IconResources]::Check($program,[IO.File]::ReadAllBytes($master))
                } catch [IO.InvalidDataException] {
                    # Rollback replaces the EXE but leaves the checked-out
                    # artwork alone. Reuse the previous immutable ICO only if
                    # its name and all its frames match the restored release.
                    $restored = $false
                    foreach ($old in Get-ChildItem -LiteralPath $assets -File -Filter 'SonnyWave.Desktop-*.ico') {
                        if ($old.Name -notmatch '^SonnyWave\.Desktop-[A-F0-9]{12}\.ico$' -or
                            $old.Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or $old.Length -gt 4MB) { continue }
                        $oldHash = (Get-FileHash -LiteralPath $old.FullName).Hash
                        if ($old.Name -ine ('SonnyWave.Desktop-' + $oldHash.Substring(0,12) + '.ico')) { continue }
                        try {
                            $null = [SonnyWave.Distribution.IconResources]::Check($program,[IO.File]::ReadAllBytes($old.FullName))
                        } catch [IO.InvalidDataException] { continue }
                        $hash = $oldHash
                        $icon = $old.FullName
                        $restored = $true
                        break
                    }
                    if (!$restored) { throw }
                }
            }
        } else {
            $link.TargetPath = $program
            $link.WorkingDirectory = $project
            $link.Description = '打开 Sonny wave 桌面音乐组件'
            $link.WindowStyle = 1
        }
        if (-not (Test-Path -LiteralPath $icon)) {
            $null = New-Item -ItemType HardLink -Path $icon -Target $master -ErrorAction Stop
        }
        if ((Get-Item -LiteralPath $icon -Force).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or
            (Get-FileHash -LiteralPath $icon -Algorithm SHA256).Hash -ne $hash) { throw 'Unexpected icon alias.' }
        if (-not $existing -or $link.IconLocation.Replace(', ',',') -ine ($icon+',0')) {
            $link.IconLocation = $icon+',0'
            $link.Save()
            $changed = $true
        }
    } finally { $null = [Runtime.InteropServices.Marshal]::ReleaseComObject($link) }
    $verify = $shell.CreateShortcut($path)
    try {
        if ($verify.TargetPath -ine $program -or $verify.WorkingDirectory -ine $project -or
            $verify.Arguments -or $verify.IconLocation.Replace(', ',',') -ine ($icon+',0')) {
            throw 'Shortcut verification failed.'
        }
    } finally { $null = [Runtime.InteropServices.Marshal]::ReleaseComObject($verify) }
} finally { $null = [Runtime.InteropServices.Marshal]::ReleaseComObject($shell) }

if (-not ('SonnyWave.ShortcutNotice' -as [type])) {
    Add-Type -Namespace SonnyWave -Name ShortcutNotice -MemberDefinition '
        [System.Runtime.InteropServices.DllImport("shell32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode,ExactSpelling=true)]
        public static extern void SHChangeNotify(int action, uint flags, string item, System.IntPtr unused);
    '
}
# The player EXE has a separate cache entry from its desktop shortcut.
if (-not ('SonnyWave.Distribution.ShellIcon' -as [type])) {
    Add-Type -Path (Join-Path $PSScriptRoot 'ShellIcon.cs')
}
[SonnyWave.Distribution.ShellIcon]::new($program).Refresh()
# SHCNF_PATHW | SHCNF_FLUSH. Update the linked icon and the one desktop item.
[SonnyWave.ShortcutNotice]::SHChangeNotify(0x2000,0x1005,$icon,[IntPtr]::Zero)
$eventCode = if ($existing) { 0x2000 } else { 0x2 }
[SonnyWave.ShortcutNotice]::SHChangeNotify($eventCode,0x1005,$path,[IntPtr]::Zero)
"OK desktop shortcut, changed=$changed, icon=$([IO.Path]::GetFileName($icon))"
