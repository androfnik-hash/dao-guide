# Original DAO Guide icon. Draw in a 256-unit coordinate system; each embedded ICO frame is rendered at 4x.
param([string]$Output = (Join-Path $PSScriptRoot '../src/DaoGuide/Assets/DaoGuide.ico'))
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
function Point([float]$x,[float]$y) { [Drawing.PointF]::new($x,$y) }
function Color([string]$hex) { [Drawing.ColorTranslator]::FromHtml($hex) }
function Render([int]$size) {
    $bmp = [Drawing.Bitmap]::new($size*4,$size*4,[Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode=[Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode=[Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([Drawing.Color]::Transparent)
    $g.ScaleTransform($size*4/256.0,$size*4/256.0)
    $shield=[Drawing.Drawing2D.GraphicsPath]::new()
    $shield.AddBezier((Point 128 10),(Point 160 32),(Point 197 38),(Point 224 40))
    $shield.AddLine((Point 224 40),(Point 216 135))
    $shield.AddBezier((Point 216 135),(Point 209 188),(Point 165 222),(Point 128 246))
    $shield.AddBezier((Point 128 246),(Point 91 222),(Point 47 188),(Point 40 135))
    $shield.AddLine((Point 40 135),(Point 32 40))
    $shield.AddBezier((Point 32 40),(Point 59 38),(Point 96 32),(Point 128 10))
    $shield.CloseFigure()
    $wine=[Drawing.Drawing2D.LinearGradientBrush]::new([Drawing.RectangleF]::new(0,0,256,256),(Color '#6E202C'),(Color '#2D1119'),90.0)
    $gold=[Drawing.Pen]::new((Color '#D9B66F'),12)
    $gold.LineJoin=[Drawing.Drawing2D.LineJoin]::Round
    $g.FillPath($wine,$shield)
    $g.DrawPath($gold,$shield)
    # Thick two-page silhouette stays recognizable at 16 pixels.
    $pageBrush=[Drawing.SolidBrush]::new((Color '#EDE1BF'))
    $left=[Drawing.Drawing2D.GraphicsPath]::new()
    $left.AddLine((Point 60 81),(Point 60 153))
    $left.AddBezier((Point 60 153),(Point 82 150),(Point 104 154),(Point 123 171))
    $left.AddLine((Point 123 171),(Point 123 98))
    $left.AddBezier((Point 123 98),(Point 105 85),(Point 82 78),(Point 60 81))
    $left.CloseFigure()
    $right=[Drawing.Drawing2D.GraphicsPath]::new()
    $right.AddLine((Point 196 81),(Point 196 153))
    $right.AddBezier((Point 196 153),(Point 174 150),(Point 152 154),(Point 133 171))
    $right.AddLine((Point 133 171),(Point 133 98))
    $right.AddBezier((Point 133 98),(Point 151 85),(Point 174 78),(Point 196 81))
    $right.CloseFigure()
    $g.FillPath($pageBrush,$left); $g.FillPath($pageBrush,$right)
    if($size -ge 32) {
        $ink=[Drawing.Pen]::new((Color '#7C6048'),4)
        foreach($y in @(99,115,131)){
            $g.DrawBezier($ink,(Point 73 $y),(Point 88 $y),(Point 104 ($y+6)),(Point 111 ($y+10)))
            $g.DrawBezier($ink,(Point 183 $y),(Point 168 $y),(Point 152 ($y+6)),(Point 145 ($y+10)))
        }
        $ink.Dispose()
    }
    $g.Dispose(); $shield.Dispose();$wine.Dispose();$gold.Dispose();$left.Dispose();$right.Dispose();$pageBrush.Dispose()
    $small=[Drawing.Bitmap]::new($size,$size,[Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $draw=[Drawing.Graphics]::FromImage($small)
    $draw.InterpolationMode=[Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $draw.DrawImage($bmp,0,0,$size,$size)
    $draw.Dispose();$bmp.Dispose()
    $stream=[IO.MemoryStream]::new()
    $small.Save($stream,[Drawing.Imaging.ImageFormat]::Png);$small.Dispose()
    $bytes=$stream.ToArray();$stream.Dispose()
    return ,$bytes
}
$sizes=@(16,24,32,48,64,128,256)
$frames=@(foreach($size in $sizes){ ,(Render $size) })
$stream=[IO.File]::Open($Output,[IO.FileMode]::Create)
$writer=[IO.BinaryWriter]::new($stream)
try {
    $writer.Write([uint16]0);$writer.Write([uint16]1);$writer.Write([uint16]$sizes.Count)
    $offset=6+16*$sizes.Count
    for($i=0;$i -lt $sizes.Count;$i++){
        $dimension=[byte]($sizes[$i]%256)
        $writer.Write($dimension);$writer.Write($dimension);$writer.Write([byte]0);$writer.Write([byte]0)
        $writer.Write([uint16]1);$writer.Write([uint16]32)
        $writer.Write([uint32]$frames[$i].Length);$writer.Write([uint32]$offset)
        $offset+=$frames[$i].Length
    }
    foreach($frame in $frames){$writer.Write([byte[]]$frame)}
} finally {$writer.Dispose();$stream.Dispose()}