# Draws assets\venus.ico. build.ps1 only needs the result.
param([string]$Preview)
$ErrorActionPreference = 'Stop'

# --- Icon: a purple gaming mouse on black, drawn per size so the small ones stay crisp.
Add-Type -AssemblyName System.Drawing
function New-Rounded($x, $y, $w, $h, $r) { $p = New-Object Drawing.Drawing2D.GraphicsPath; $d = 2 * $r; $p.AddArc($x, $y, $d, $d, 180, 90); $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90); $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90); $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90); $p.CloseFigure(); $p }
function New-Art($s) {
    $bmp = New-Object Drawing.Bitmap $s, $s, ([Drawing.Imaging.PixelFormat]::Format32bppArgb); $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'; $k = $s / 64.0
    $accent = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(178, 107, 255)); $dark = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(17, 17, 17))
    $g.FillPath($dark, (New-Rounded 0 0 $s $s (12 * $k)))
    $g.FillPath($accent, (New-Rounded (17 * $k) (8 * $k) (30 * $k) (48 * $k) (14.5 * $k)))
    if ($s -ge 32) { $g.FillRectangle($dark, 30.7 * $k, 8 * $k, 2.6 * $k, 20 * $k); $g.FillRectangle($dark, 17 * $k, 27 * $k, 30 * $k, 2.4 * $k) }
    $ww = if ($s -lt 32) { 8 } else { 9 }
    $g.FillPath($dark, (New-Rounded ((32 - $ww / 2) * $k) (13 * $k) ($ww * $k) (13 * $k) (3.5 * $k)))
    if ($s -ge 32) {
        $g.FillPath($accent, (New-Rounded (30 * $k) (15.5 * $k) (4 * $k) (8 * $k) (1.9 * $k)))
        foreach ($r in 0..3) { foreach ($c in 0..2) { $g.FillRectangle($dark, (22.2 + $c * 7.2) * $k, (32.6 + $r * 5) * $k, 5.2 * $k, 3.2 * $k) } }
    }
    $g.Dispose(); $bmp
}
$sizes = 16, 20, 24, 32, 40, 48, 64, 256
$imgs = foreach ($s in $sizes) {
    $a = New-Art $s; $ms = New-Object IO.MemoryStream
    if ($s -eq 256) { $a.Save($ms, [Drawing.Imaging.ImageFormat]::Png) }
    else {
        $bw = New-Object IO.BinaryWriter $ms; $mask = [int]([Math]::Ceiling($s / 32.0) * 4 * $s)
        foreach ($v in 40, $s, (2 * $s)) { $bw.Write([int]$v) }; $bw.Write([int16]1); $bw.Write([int16]32); foreach ($v in 0, ($s * $s * 4 + $mask), 0, 0, 0, 0) { $bw.Write([int]$v) }
        for ($y = $s - 1; $y -ge 0; $y--) { for ($x = 0; $x -lt $s; $x++) { $bw.Write([int]$a.GetPixel($x, $y).ToArgb()) } }
        $bw.Write((New-Object byte[] $mask))
    }
    , $ms.ToArray()
}
$o = New-Object IO.MemoryStream; $w = New-Object IO.BinaryWriter $o; foreach ($v in 0, 1, $sizes.Count) { $w.Write([int16]$v) }; $off = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) { $d = [byte]($sizes[$i] -band 255); $w.Write($d); $w.Write($d); foreach ($v in 0, 1, 32) { $w.Write([int16]$v) }; $w.Write([int]$imgs[$i].Length); $w.Write([int]$off); $off += $imgs[$i].Length }
foreach ($i in $imgs) { $w.Write([byte[]]$i) }
[IO.File]::WriteAllBytes("$PSScriptRoot\venus.ico", $o.ToArray()); "icon: $($o.Length) bytes"
if ($Preview) {
    $sheet = New-Object Drawing.Bitmap 540, 290; $g = [Drawing.Graphics]::FromImage($sheet); $g.Clear([Drawing.Color]::FromArgb(225, 228, 232)); $x = 10
    foreach ($s in 256, 64, 48, 32, 24, 16) { $g.DrawImage((New-Art $s), $x, 16, $s, $s); $x += $s + 14 }; $sheet.Save($Preview)
}
