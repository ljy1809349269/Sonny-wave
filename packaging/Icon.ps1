#Requires -Version 7.0
# Package the transparent artwork without changing its colors or composition.
# Windows uses 32-bit DIB frames at small sizes and lossless PNG at 64 and up.
[CmdletBinding()]
param(
    [switch] $Write,
    [string[]] $Executable
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName PresentationCore
$project = Split-Path -Parent $PSScriptRoot
$master = Join-Path $project 'assets\SonnyWave.png'
$target = Join-Path $project 'assets\SonnyWave.ico'
$sizes = @(16,20,24,28,32,40,48,56,64,72,80,96,128,160,192,256)
$source = [Drawing.Bitmap]::new($master)
$frames = [Collections.Generic.List[byte[]]]::new()
try {
    if ($source.Width -ne $source.Height -or $source.Width -lt 256) { throw 'A square high-resolution master is required.' }
    foreach ($size in $sizes) {
        $frame = [Drawing.Bitmap]::new($size, $size, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $stream = [IO.MemoryStream]::new()
        $writer = [IO.BinaryWriter]::new($stream)
        try {
            $g = [Drawing.Graphics]::FromImage($frame)
            try {
                $g.CompositingMode = [Drawing.Drawing2D.CompositingMode]::SourceCopy
                $g.CompositingQuality = [Drawing.Drawing2D.CompositingQuality]::HighQuality
                $g.InterpolationMode = [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
                $g.PixelOffsetMode = [Drawing.Drawing2D.PixelOffsetMode]::HighQuality
                $g.DrawImage($source, [Drawing.Rectangle]::new(0,0,$size,$size))
            } finally { $g.Dispose() }
            if ($frame.GetPixel(0,0).A -gt 4 -or $frame.GetPixel($size/2,$size/2).A -lt 225) {
                throw "Transparency check failed at $size."
            }
            if ($size -ge 64) {
                $frame.Save($stream,[Drawing.Imaging.ImageFormat]::Png)
            } else {
                $stride = [int][Math]::Ceiling($size / 32.0) * 4
                $writer.Write([int]40)
                $writer.Write([int]$size)
                $writer.Write([int](2*$size))
                $writer.Write([uint16]1)
                $writer.Write([uint16]32)
                $writer.Write([int]0)
                $writer.Write([int](4*$size*$size))
                for ($k=0; $k -lt 4; ++$k) { $writer.Write([int]0) }
                $mask = [byte[]]::new($size*$stride)
                for ($y=$size-1; $y -ge 0; --$y) {
                    for ($x=0; $x -lt $size; ++$x) {
                        $pixel = $frame.GetPixel($x,$y)
                        $writer.Write([int]$pixel.ToArgb())
                        if ($pixel.A -eq 0) {
                            $byte = ($size-1-$y)*$stride + ($x -shr 3)
                            $mask[$byte] = $mask[$byte] -bor (128 -shr ($x % 8))
                        }
                    }
                }
                $writer.Write($mask)
            }
            $writer.Flush()
            $frames.Add($stream.ToArray())
        } finally { $writer.Dispose(); $stream.Dispose(); $frame.Dispose() }
    }
} finally { $source.Dispose() }
$icon = [IO.MemoryStream]::new()
$writer = [IO.BinaryWriter]::new($icon)
try {
    $writer.Write([uint16]0)
    $writer.Write([uint16]1)
    $writer.Write([uint16]$frames.Count)
    $offset = 6 + 16 * $frames.Count
    for ($i=0; $i -lt $frames.Count; ++$i) {
        $edge = [byte]($sizes[$i] % 256)
        $writer.Write($edge)
        $writer.Write($edge)
        $writer.Write([uint16]0)
        $writer.Write([uint16]1)
        $writer.Write([uint16]32)
        $writer.Write([int]$frames[$i].Length)
        $writer.Write([int]$offset)
        $offset += $frames[$i].Length
    }
    foreach ($frame in $frames) { $writer.Write($frame) }
    $writer.Flush()
    $bytes = $icon.ToArray()
    $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes))
} finally { $writer.Dispose(); $icon.Dispose() }
if ($Write) {
    $temp = Join-Path (Split-Path -Parent $target) ([Guid]::NewGuid().ToString('N')+'.ico')
    try {
        [IO.File]::WriteAllBytes($temp,$bytes)
        if (Test-Path -LiteralPath $target) {
            if ((Get-Item -LiteralPath $target).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint)) { throw 'Linked target.' }
            [IO.File]::Replace($temp,$target,[System.Management.Automation.Language.NullString]::Value)
        } else { [IO.File]::Move($temp,$target) }
    } finally { if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp } }
}
if ((Get-FileHash -LiteralPath $target).Hash -ne $hash) { throw 'The icon differs from its master. Run Icon.ps1 -Write to refresh.' }
# Icon(path,256,256) in System.Drawing can select a 192px neighbor
# because 256 is encoded as zero. Inspect all frames through the Windows codec.
$decoder = [Windows.Media.Imaging.IconBitmapDecoder]::new([uri]$target,
    [Windows.Media.Imaging.BitmapCreateOptions]::PreservePixelFormat,
    [Windows.Media.Imaging.BitmapCacheOption]::OnLoad)
if ($decoder.Frames.Count -ne $sizes.Count) { throw 'Unexpected frame count.' }
foreach ($edge in $sizes) {
    $matchesAtSize = @($decoder.Frames | Where-Object { $_.PixelWidth -eq $edge -and $_.PixelHeight -eq $edge })
    if ($matchesAtSize.Count -ne 1 -or $matchesAtSize[0].Format.BitsPerPixel -ne 32) { throw "Failed ICO readback at $edge." }
}
"OK transparent icon sizes $($sizes -join ', ') SHA-256 $hash"
if ($Executable) {
    if (-not ('SonnyWave.Distribution.IconResources' -as [type])) {
        Add-Type -Path (Join-Path $PSScriptRoot 'IconResources.cs')
    }
    foreach ($file in $Executable) {
        $nativePath = (Get-Item -LiteralPath $file).FullName
        $count = [SonnyWave.Distribution.IconResources]::Check($nativePath, $bytes)
        if ($count -ne $sizes.Count) { throw "Missing icon frames in $nativePath." }
        "OK $count matching native icon frames in $([IO.Path]::GetFileName($nativePath))"
    }
}
