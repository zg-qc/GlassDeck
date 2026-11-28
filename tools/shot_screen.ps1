param([string]$Out='D:\GlassDeck\cache\screen.png', [int]$W=1200)
Add-Type -AssemblyName System.Drawing
$b = New-Object Drawing.Bitmap 1920,1080
$g = [Drawing.Graphics]::FromImage($b)
$g.CopyFromScreen(0,0,0,0,(New-Object Drawing.Size 1920,1080))
$g.Dispose()
$h = [int](1080*$W/1920)
$s = New-Object Drawing.Bitmap $W,$h
$gg = [Drawing.Graphics]::FromImage($s)
$gg.InterpolationMode = 'HighQualityBicubic'
$gg.DrawImage($b,0,0,$W,$h)
$gg.Dispose()
$s.Save($Out,[Drawing.Imaging.ImageFormat]::Png)
$s.Dispose(); $b.Dispose()
"ok"
