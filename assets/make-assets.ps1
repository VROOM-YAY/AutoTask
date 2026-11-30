# Builds AutoTask.ico and logo.png from icon.png (run once, or after changing icon.png).
Add-Type -AssemblyName System.Drawing
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$src = New-Object System.Drawing.Bitmap (Join-Path $here 'icon.png')

function Resize-Bitmap([System.Drawing.Bitmap]$img, [int]$size) {
    $out = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($out)
    $g.InterpolationMode = 'HighQualityBicubic'
    $g.PixelOffsetMode = 'HighQuality'
    $g.SmoothingMode = 'HighQuality'
    $g.CompositingMode = 'SourceCopy'
    $g.Clear([System.Drawing.Color]::Transparent)
    $g.DrawImage($img, (New-Object System.Drawing.Rectangle 0, 0, $size, $size))
    $g.Dispose()
    return $out
}

function Get-DibEntry([System.Drawing.Bitmap]$bmp) {
    $s = $bmp.Width
    $maskRow = [int]([math]::Ceiling($s / 32.0) * 4)
    $ms = New-Object System.IO.MemoryStream
    $w = New-Object System.IO.BinaryWriter $ms
    $w.Write([int]40); $w.Write([int]$s); $w.Write([int]($s * 2)); $w.Write([int16]1); $w.Write([int16]32)
    $w.Write([int]0); $w.Write([int]($s * $s * 4)); $w.Write([int]0); $w.Write([int]0); $w.Write([int]0); $w.Write([int]0)
    for ($y = $s - 1; $y -ge 0; $y--) {
        for ($x = 0; $x -lt $s; $x++) {
            $c = $bmp.GetPixel($x, $y)
            $w.Write([byte]$c.B); $w.Write([byte]$c.G); $w.Write([byte]$c.R); $w.Write([byte]$c.A)
        }
    }
    for ($y = 0; $y -lt $s; $y++) {
        $row = New-Object byte[] $maskRow
        for ($x = 0; $x -lt $s; $x++) {
            if ($bmp.GetPixel($x, $s - 1 - $y).A -lt 128) { $i = $x -shr 3; $row[$i] = $row[$i] -bor (0x80 -shr ($x % 8)) }
        }
        $w.Write($row)
    }
    $w.Flush()
    return $ms.ToArray()
}

$sizes = 16, 24, 32, 48, 64, 128, 256
$entries = @()
foreach ($size in $sizes) {
    $bmp = Resize-Bitmap $src $size
    if ($size -eq 256) {
        $ms = New-Object System.IO.MemoryStream
        $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
        $data = $ms.ToArray()
    } else {
        $data = Get-DibEntry $bmp
    }
    $bmp.Dispose()
    $entries += , @($size, $data)
}

$out = New-Object System.IO.MemoryStream
$w = New-Object System.IO.BinaryWriter $out
$w.Write([int16]0); $w.Write([int16]1); $w.Write([int16]$entries.Count)
$offset = 6 + 16 * $entries.Count
foreach ($e in $entries) {
    $dim = if ($e[0] -ge 256) { 0 } else { $e[0] }
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([int16]1); $w.Write([int16]32); $w.Write([int]$e[1].Length); $w.Write([int]$offset)
    $offset += $e[1].Length
}
foreach ($e in $entries) { $w.Write([byte[]]$e[1]) }
$w.Flush()
[IO.File]::WriteAllBytes((Join-Path $here 'AutoTask.ico'), $out.ToArray())

$logo = Resize-Bitmap $src 128
$logo.Save((Join-Path $here 'logo.png'), [System.Drawing.Imaging.ImageFormat]::Png)
$logo.Dispose()
$src.Dispose()
'assets built'
