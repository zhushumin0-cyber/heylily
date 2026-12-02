param([Parameter(Mandatory)][string]$Destination)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$sizes = @(16, 24, 32, 48, 64, 128)
$images = [System.Collections.Generic.List[byte[]]]::new()
foreach ($size in $sizes) {
    $bitmap = [Drawing.Bitmap]::new($size, $size, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    $memory = [IO.MemoryStream]::new()
    try {
        $graphics.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $graphics.ScaleTransform($size / 64.0, $size / 64.0)
        $base = [Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml('#183831'))
        $leaf = [Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml('#CCEDAD'))
        $stalk = [Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml('#7AC9A0'))
        try {
            $graphics.FillEllipse($base, 2, 2, 60, 60)
            $graphics.FillPolygon($leaf, [Drawing.PointF[]]@([Drawing.PointF]::new(32,11),[Drawing.PointF]::new(37,26),[Drawing.PointF]::new(53,32),[Drawing.PointF]::new(37,37),[Drawing.PointF]::new(32,51),[Drawing.PointF]::new(27,37),[Drawing.PointF]::new(11,32),[Drawing.PointF]::new(27,26)))
            $graphics.FillEllipse($stalk, 43, 16, 6, 6)
        } finally { $base.Dispose(); $leaf.Dispose(); $stalk.Dispose() }
        $bitmap.Save($memory, [Drawing.Imaging.ImageFormat]::Png)
        $images.Add($memory.ToArray())
    } finally { $memory.Dispose(); $graphics.Dispose(); $bitmap.Dispose() }
}
$stream = [IO.File]::Create($Destination)
$writer = [IO.BinaryWriter]::new($stream)
try {
    $writer.Write([uint16]0); $writer.Write([uint16]1); $writer.Write([uint16]$sizes.Count)
    $offset = 6 + 16 * $sizes.Count
    for ($i = 0; $i -lt $sizes.Count; $i++) {
        $writer.Write([byte]$sizes[$i]); $writer.Write([byte]$sizes[$i]); $writer.Write([byte]0); $writer.Write([byte]0)
        $writer.Write([uint16]1); $writer.Write([uint16]32); $writer.Write([uint32]$images[$i].Length); $writer.Write([uint32]$offset)
        $offset += $images[$i].Length
    }
    foreach ($image in $images) { $writer.Write($image) }
} finally { $writer.Dispose() }
