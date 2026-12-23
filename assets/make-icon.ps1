# Draws assets\padline.ico (the same logo as logo.svg, with bars snapped to whole pixels at every size).
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName PresentationCore, WindowsBase
function Color($hex) { [Windows.Media.ColorConverter]::ConvertFromString($hex) }
function Draw([int]$size) {
    $k = $size / 64
    $visual = New-Object Windows.Media.DrawingVisual
    $dc = $visual.RenderOpen()
    $back = New-Object Windows.Media.LinearGradientBrush (Color '#7BE0CF'), (Color '#2F9F8F'), 45
    $dc.DrawRoundedRectangle($back, $null, (New-Object Windows.Rect 0, 0, $size, $size), 15 * $k, 15 * $k)
    $ink = New-Object Windows.Media.SolidColorBrush (Color '#0D211D')
    $w = [Math]::Max(2, [Math]::Round(7 * $k)); $gap = [Math]::Max(1, [Math]::Round(4 * $k))
    $x = [Math]::Round(($size - 4 * $w - 3 * $gap) / 2 + 0.01)
    foreach ($bar in (11, 53), (11, 39), (14, 36), (19, 31)) {
        $top = [Math]::Round($bar[0] * $k); $bottom = [Math]::Round($bar[1] * $k)
        $r = if ($size -lt 24) { 0.5 } else { $w / 2 }
        $dc.DrawRoundedRectangle($ink, $null, (New-Object Windows.Rect $x, $top, $w, ($bottom - $top)), $r, $r)
        $x += $w + $gap
    }
    $dc.Close()
    $bitmap = New-Object Windows.Media.Imaging.RenderTargetBitmap $size, $size, 96, 96, ([Windows.Media.PixelFormats]::Pbgra32)
    $bitmap.Render($visual)
    $bitmap
}
function Png($bitmap) {
    $encoder = New-Object Windows.Media.Imaging.PngBitmapEncoder
    $encoder.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($bitmap))
    $m = New-Object IO.MemoryStream; $encoder.Save($m); , $m.ToArray()
}
function Dib($bitmap, [int]$size) {
    # Classic format for small sizes: straight alpha, rows from the bottom up, then an empty mask
    $straight = New-Object Windows.Media.Imaging.FormatConvertedBitmap $bitmap, ([Windows.Media.PixelFormats]::Bgra32), $null, 0
    $pixels = New-Object byte[] ($size * $size * 4)
    $straight.CopyPixels($pixels, $size * 4, 0)
    $m = New-Object IO.MemoryStream; $b = New-Object IO.BinaryWriter $m
    $b.Write([int]40); $b.Write([int]$size); $b.Write([int]($size * 2)); $b.Write([int16]1); $b.Write([int16]32)
    1..6 | ForEach-Object { $b.Write([int]0) }
    for ($y = $size - 1; $y -ge 0; $y--) { $b.Write($pixels, $y * $size * 4, $size * 4) }
    $b.Write((New-Object byte[] ([Math]::Ceiling($size / 32) * 4 * $size)))
    , $m.ToArray()
}
$sizes = 16, 20, 24, 32, 40, 48, 64, 256
$images = foreach ($s in $sizes) { $d = Draw $s; if ($s -eq 256) { , (Png $d) } else { , (Dib $d $s) } }
$out = New-Object IO.MemoryStream; $w = New-Object IO.BinaryWriter $out
$w.Write([int16]0); $w.Write([int16]1); $w.Write([int16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $w.Write([byte]($sizes[$i] % 256)); $w.Write([byte]($sizes[$i] % 256)); $w.Write([int16]0); $w.Write([int16]1); $w.Write([int16]32)
    $w.Write([int]$images[$i].Length); $w.Write([int]$offset); $offset += $images[$i].Length
}
foreach ($i in $images) { $w.Write([byte[]]$i) }
[IO.File]::WriteAllBytes("$PSScriptRoot\padline.ico", $out.ToArray())
[IO.File]::WriteAllBytes("$PSScriptRoot\logo.png", (Png (Draw 256)))
Write-Output "padline.ico: $($sizes -join ', ') px"
