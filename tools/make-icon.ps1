# Builds the program icon and the start-page logo from assets\logo-source.png (the round emblem on black).
# The emblem is found automatically, its black background is turned white (-Background black keeps it), it is cut
# out as a circle (transparent outside), and written as:
#   assets\csi-bastionbrowser.ico   multi-size icon (16-256 px) for the .exe, title bar and taskbar
#   assets\logo-256.png             start-page logo (embedded into the program by build.ps1; shown at any size)
# Run it again after replacing logo-source.png, then build.
param([string]$Source = (Join-Path $PSScriptRoot '..\assets\logo-source.png'), [ValidateSet('white', 'black')][string]$Background = 'white')
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -ReferencedAssemblies System.Drawing -TypeDefinition @"
using System; using System.Drawing; using System.Drawing.Imaging; using System.Runtime.InteropServices;
public static class LogoRecolor {
    // Near-black background -> white. Only the darkest pixels change (with a soft ramp for smooth edges), so the
    // emblem's own dark navy lettering and shield keep their colour.
    public static Bitmap WhiteBackground(Bitmap src) {
        var bmp = new Bitmap(src.Width, src.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp)) g.DrawImage(src, 0, 0, src.Width, src.Height);
        var d = bmp.LockBits(new Rectangle(0, 0, bmp.Width, bmp.Height), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        var px = new byte[d.Stride * d.Height]; Marshal.Copy(d.Scan0, px, 0, px.Length);
        const int lo = 40, hi = 95;   // sum of R+G+B: below lo = background, above hi = emblem, ramp in between
        for (int i = 0; i < px.Length; i += 4) {
            int b = px[i], gr = px[i + 1], r = px[i + 2], s = r + gr + b;
            if (s >= hi) continue;
            double t = s <= lo ? 0 : (s - lo) / (double)(hi - lo);   // 0 = pure background, 1 = emblem colour
            // At the edge, blend from white towards the emblem colour the pixel is fading into (scaled up to full strength).
            double k = s > 0 ? Math.Min(1.0, 121.0 / s) : 0;
            px[i]     = (byte)Math.Round(255 * (1 - t) + Math.Min(255, b * k) * t);
            px[i + 1] = (byte)Math.Round(255 * (1 - t) + Math.Min(255, gr * k) * t);
            px[i + 2] = (byte)Math.Round(255 * (1 - t) + Math.Min(255, r * k) * t);
        }
        Marshal.Copy(px, 0, d.Scan0, px.Length); bmp.UnlockBits(d);
        return bmp;
    }
}
"@
$assets = Join-Path $PSScriptRoot '..\assets'
$orig = [Drawing.Bitmap]::FromFile((Resolve-Path $Source))

# Find the emblem: the bounding box of everything clearly brighter than the black background.
$minX = $orig.Width; $minY = $orig.Height; $maxX = 0; $maxY = 0
for ($y = 0; $y -lt $orig.Height; $y += 2) {
    for ($x = 0; $x -lt $orig.Width; $x += 2) {
        $c = $orig.GetPixel($x, $y)
        if (($c.R + $c.G + $c.B) -gt 120) { if ($x -lt $minX) { $minX = $x }; if ($x -gt $maxX) { $maxX = $x }; if ($y -lt $minY) { $minY = $y }; if ($y -gt $maxY) { $maxY = $y } }
    }
}
$cx = ($minX + $maxX) / 2; $cy = ($minY + $maxY) / 2
$r = [Math]::Max($maxX - $minX, $maxY - $minY) / 2 + 3
$crop = New-Object Drawing.RectangleF ($cx - $r), ($cy - $r), (2 * $r), (2 * $r)
$src = if ($Background -eq 'white') { [LogoRecolor]::WhiteBackground($orig) } else { $orig }
Write-Host ("Emblem: centre {0:N0},{1:N0} radius {2:N0}" -f $cx, $cy, $r)

function New-Round([int]$size) {
    # Scale the emblem square down in high quality, then keep only the circle (anti-aliased edge).
    $sq = New-Object Drawing.Bitmap $size, $size
    $g = [Drawing.Graphics]::FromImage($sq)
    $g.InterpolationMode = 'HighQualityBicubic'; $g.PixelOffsetMode = 'HighQuality'; $g.SmoothingMode = 'AntiAlias'
    $g.Clear($(if ($Background -eq 'white') { [Drawing.Color]::White } else { [Drawing.Color]::Black }))
    $g.DrawImage($src, (New-Object Drawing.RectangleF 0, 0, $size, $size), $crop, [Drawing.GraphicsUnit]::Pixel)
    $g.Dispose()
    $out = New-Object Drawing.Bitmap $size, $size
    $g = [Drawing.Graphics]::FromImage($out)
    $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'; $g.Clear([Drawing.Color]::Transparent)
    $tb = New-Object Drawing.TextureBrush $sq
    $g.FillEllipse($tb, 0, 0, $size, $size)
    $tb.Dispose(); $g.Dispose(); $sq.Dispose()
    return $out
}

function Get-Png($bmp) { $ms = New-Object IO.MemoryStream; $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png); return , $ms.ToArray() }

# Icon: PNG-compressed entries (Windows Vista and later).
$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$pngs = @()
foreach ($s in $sizes) { $b = New-Round $s; $pngs += , (Get-Png $b); $b.Dispose() }
$ico = Join-Path $assets 'csi-bastionbrowser.ico'
$fs = [IO.File]::Create($ico); $bw = New-Object IO.BinaryWriter $fs
$bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $d = if ($s -ge 256) { 0 } else { $s }
    $bw.Write([byte]$d); $bw.Write([byte]$d); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([UInt16]1); $bw.Write([UInt16]32); $bw.Write([UInt32]$pngs[$i].Length); $bw.Write([UInt32]$offset)
    $offset += $pngs[$i].Length
}
foreach ($png in $pngs) { $bw.Write($png) }
$bw.Close()

$logo = New-Round 256
$logo.Save((Join-Path $assets 'logo-256.png'), [Drawing.Imaging.ImageFormat]::Png); $logo.Dispose()
$src.Dispose(); if ($src -ne $orig) { $orig.Dispose() }
Write-Host "Written: $ico and assets\logo-256.png"
