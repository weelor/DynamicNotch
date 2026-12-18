$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$path = Join-Path $PSScriptRoot '..\src\Assets'
function New-RoundRect([float]$x,[float]$y,[float]$w,[float]$h,[float]$r){
    $shape = New-Object Drawing.Drawing2D.GraphicsPath
    $d = 2*$r
    $shape.AddArc($x,$y,$d,$d,180,90)
    $shape.AddArc(($x+$w-$d),$y,$d,$d,270,90)
    $shape.AddArc(($x+$w-$d),($y+$h-$d),$d,$d,0,90)
    $shape.AddArc($x,($y+$h-$d),$d,$d,90,90)
    $shape.CloseFigure()
    return $shape
}
function New-LogoBytes($size) {
    $bmp=[Drawing.Bitmap]::new($size,$size)
    $g=[Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode='AntiAlias'
    $g.ScaleTransform(($size/256),($size/256))
    $bounds=[Drawing.Rectangle]::new(0,0,256,256)
    $bg=[Drawing.Drawing2D.LinearGradientBrush]::new($bounds,[Drawing.Color]::FromArgb(131,229,255),[Drawing.Color]::FromArgb(99,58,224),55.0)
    $g.FillPath($bg,(New-RoundRect 5 5 246 246 60))
    $g.FillPath([Drawing.SolidBrush]::new([Drawing.Color]::FromArgb(70,0,0,59)),(New-RoundRect 25 84 206 100 50))
    $g.FillPath([Drawing.SolidBrush]::new([Drawing.Color]::FromArgb(9,10,19)),(New-RoundRect 24 76 208 100 50))
    $index=0
    foreach($height in 18,38,64,32,49,26,14){
        $color=[Drawing.Color]::FromArgb((110+$index*22),(230-$index*13),255)
        $g.FillPath([Drawing.SolidBrush]::new($color),(New-RoundRect (56+22*$index) (126-$height/2) 12 $height 6))
        $index++
    }
    $ms=[IO.MemoryStream]::new()
    $bmp.Save($ms,[Drawing.Imaging.ImageFormat]::Png)
    $g.Dispose(); $bmp.Dispose()
    return ,$ms.ToArray()
}
[IO.File]::WriteAllBytes((Join-Path $path 'Logo.png'),(New-LogoBytes 256))
$icons=@(16,24,32,48,64,128,256)
$writer=[IO.BinaryWriter]::new([IO.File]::Create((Join-Path $path 'DynamicNotch.ico')))
$writer.Write([int16]0); $writer.Write([int16]1); $writer.Write([int16]$icons.Count)
$offset=6+16*$icons.Count
$all=@()
foreach ($size in $icons) {
    $data=New-LogoBytes $size
    $all+=,$data
    $writer.Write([byte]($size%256)); $writer.Write([byte]($size%256)); $writer.Write([int16]0)
    $writer.Write([int16]1); $writer.Write([int16]32)
    $writer.Write([int]$data.Length); $writer.Write([int]$offset)
    $offset+=$data.Length
}
foreach ($data in $all) { $writer.Write([byte[]]$data) }
$writer.Close()
