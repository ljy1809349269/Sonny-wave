#Requires -Version 7.0
# Use a fresh Shell consumer for each side of an update. An existing process
# can retain its own list pixels independently of the executable resources.
[CmdletBinding()]
param(
    [string] $Player = (Join-Path $PSScriptRoot '..\Sonny wave.exe'),
    [string] $Reference = (Join-Path $PSScriptRoot '..\assets\SonnyWave.ico'),
    [string] $Shortcut,
    [string] $PreviousArtwork
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
if (-not ('SonnyWave.Tests.ShellImages' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;

namespace SonnyWave.Tests
{
    public static class ShellImages
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct FileInfoW
        {
            public IntPtr Icon;
            public int Index;
            public uint Attributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern IntPtr SHGetFileInfoW(string path, uint attributes, out FileInfoW info, int size, uint flags);
        [DllImport("shell32.dll")]
        static extern int SHGetImageList(int size, ref Guid iid, out IntPtr list);
        [DllImport("comctl32.dll")]
        static extern IntPtr ImageList_GetIcon(IntPtr list, int index, uint style);
        [DllImport("user32.dll")]
        public static extern bool DestroyIcon(IntPtr icon);

        public static IntPtr Get(string path, int size)
        {
            FileInfoW info;
            if (SHGetFileInfoW(path, 0, out info, Marshal.SizeOf(typeof(FileInfoW)), 0x4000) == IntPtr.Zero)
                throw new InvalidOperationException("Cannot query system image index.");
            Guid iid = new Guid("46eb5926-582e-4017-9fdf-e8998daa0950");
            IntPtr list;
            Marshal.ThrowExceptionForHR(SHGetImageList(size, ref iid, out list));
            try
            {
                IntPtr image = ImageList_GetIcon(list, info.Index, 1);
                if (image == IntPtr.Zero) throw new InvalidOperationException("Missing system image.");
                return image;
            }
            finally { Marshal.Release(list); }
        }
    }
}
'@
}

function Read-SonnyShellBitmap([string] $Path, [int] $Size) {
    $handle = [SonnyWave.Tests.ShellImages]::Get($Path, $Size)
    try {
        $icon = [Drawing.Icon]::FromHandle($handle)
        try { return $icon.ToBitmap() } finally { $icon.Dispose() }
    } finally { $null = [SonnyWave.Tests.ShellImages]::DestroyIcon($handle) }
}

function Test-SonnyIconPixels($a, $b) {
    if ($a.Size -ne $b.Size) { return $false }
    for ($y = 0; $y -lt $a.Height; ++$y) {
        for ($x = 0; $x -lt $a.Width; ++$x) {
            $p = $a.GetPixel($x,$y)
            $q = $b.GetPixel($x,$y)
            if ($p.ToArgb() -eq $q.ToArgb()) { continue }
            # ICO and EXE can round transparent edges differently. Require
            # identical alpha and less than one premultiplied color step.
            if ($p.A -ne $q.A -or
                [math]::Abs([int]$p.R - $q.R) * $p.A -ge 255 -or
                [math]::Abs([int]$p.G - $q.G) * $p.A -ge 255 -or
                [math]::Abs([int]$p.B - $q.B) * $p.A -ge 255) { return $false }
        }
    }
    return $true
}

$target = (Get-Item -LiteralPath $Player).FullName
$art = (Get-Item -LiteralPath $Reference).FullName
if ($PreviousArtwork) {
    $fixture = [IO.Path]::GetRelativePath((Join-Path $PSScriptRoot '..\.check'),$target)
    if (!$Shortcut -or $fixture -notmatch '^deployment-[a-f0-9]{32}\\Sonny wave\.exe$') {
        throw 'Only a deployment fixture with an independent shortcut supports stale-cache diagnosis.'
    }
}
$stale = @()
$checked = foreach ($kind in 1,0,2,4) { # SHIL_SMALL, LARGE, EXTRALARGE, JUMBO
    $want = Read-SonnyShellBitmap $art $kind
    $got = $null
    try {
        if ($Shortcut) {
            $entry = Read-SonnyShellBitmap $Shortcut $kind
            try {
                if (!(Test-SonnyIconPixels $want $entry)) { throw "Shortcut differs at $($want.Width) px." }
            } finally { $entry.Dispose() }
        }
        $got = Read-SonnyShellBitmap $target $kind
        if (Test-SonnyIconPixels $want $got) {
            $got.Width
            continue
        }
        # A preloaded test path can retain the preceding release at extra-large
        # and jumbo sizes. Report that separately from the native resource,
        # small/large file rows and shortcut, which always have to match.
        if ($PreviousArtwork -and $kind -in 2,4) {
            $old = Read-SonnyShellBitmap $PreviousArtwork $kind
            try {
                if (Test-SonnyIconPixels $old $got) {
                    $stale += $got.Width
                    continue
                }
            } finally { $old.Dispose() }
        }
        throw "Shell icon differs at $($want.Width) px in $target."
    } finally {
        $want.Dispose()
        if ($got) { $got.Dispose() }
    }
}
if ($Shortcut) { "OK separately addressed shortcut at all four Shell sizes" }
if ($checked) { "OK Shell icon at $($checked -join ', ') px in $([IO.Path]::GetFileName($target))" }
if ($stale) {
    Write-Warning "Shell still returns the previous EXE icon at $($stale -join ', ') px in the warmed fixture. Only the shortcut is fully current."
}
