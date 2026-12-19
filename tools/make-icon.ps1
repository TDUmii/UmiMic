$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
function Write-MicIcon([string]$FileName, [string]$Background, [string]$Ink) {
    $sizes = @(16,20,24,32,40,48,64,96,128,256)
    $images = [Collections.Generic.List[byte[]]]::new()
    foreach ($size in $sizes) {
        $bmp = [Drawing.Bitmap]::new($size,$size,[Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $g = [Drawing.Graphics]::FromImage($bmp)
        $g.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $g.PixelOffsetMode = [Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $g.ScaleTransform($size / 128.0, $size / 128.0)
        $shape = [Drawing.Drawing2D.GraphicsPath]::new()
        $shape.AddArc(2,2,62,62,180,90)
        $shape.AddArc(64,2,62,62,270,90)
        $shape.AddArc(64,64,62,62,0,90)
        $shape.AddArc(2,64,62,62,90,90)
        $shape.CloseFigure()
        $paint = [Drawing.SolidBrush]::new([Drawing.ColorTranslator]::FromHtml($Background))
        $g.FillPath($paint,$shape)
        $p = [Drawing.Pen]::new([Drawing.ColorTranslator]::FromHtml($Ink),10.5)
        $p.StartCap = $p.EndCap = [Drawing.Drawing2D.LineCap]::Round
        $heights = @(12,43,72,37,15)
        for ($i=0;$i -lt 5;$i++) {
            $x = [single](25+19.5*$i)
            $g.DrawLine($p,$x,[single](64-$heights[$i]/2),$x,[single](64+$heights[$i]/2))
        }
        $ms = [IO.MemoryStream]::new()
        $bmp.Save($ms,[Drawing.Imaging.ImageFormat]::Png)
        $images.Add($ms.ToArray())
        $ms.Dispose(); $p.Dispose(); $paint.Dispose(); $shape.Dispose(); $g.Dispose(); $bmp.Dispose()
    }
    $path = Join-Path $root "assets\$FileName.ico"
    $file = [IO.BinaryWriter]::new([IO.File]::Create($path))
    try {
        $file.Write([UInt16]0); $file.Write([UInt16]1); $file.Write([UInt16]$sizes.Count)
        $start = 6 + 16*$sizes.Count
        for($i=0;$i -lt $sizes.Count;$i++) {
            $file.Write([byte]($sizes[$i]%256)); $file.Write([byte]($sizes[$i]%256))
            $file.Write([UInt16]0); $file.Write([UInt16]1); $file.Write([UInt16]32)
            $file.Write([int]$images[$i].Length); $file.Write([int]$start)
            $start += $images[$i].Length
        }
        foreach ($img in $images) { $file.Write([byte[]]$img) }
    } finally { $file.Dispose() }
}
Write-MicIcon 'UmiMic' '#5CE7B6' '#0C2924'
Write-MicIcon 'Off' '#596573' '#F0F4F7'
