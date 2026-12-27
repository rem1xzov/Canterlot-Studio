$ErrorActionPreference="Stop"
Add-Type -AssemblyName PresentationCore,WindowsBase,PresentationFramework
$geometry=[Windows.Media.Geometry]::Parse(([xml](Get-Content assets/Wing.svg -Raw)).svg.path.d)
$out=[IO.BinaryWriter]::new([IO.File]::Create("$pwd/assets/studio.ico"))
$sizes=16,24,32,48,64,128,256
$out.Write([int]65536);$out.Write([int16]$sizes.Count)
$offset=6+16*$sizes.Count
$frames=foreach($n in $sizes){
 $v=[Windows.Media.DrawingVisual]::new()
 $c=$v.RenderOpen()
 $c.PushTransform([Windows.Media.ScaleTransform]::new($n/48,$n/48))
 $c.DrawRoundedRectangle([Windows.Media.SolidColorBrush]::new([Windows.Media.ColorConverter]::ConvertFromString('#17151E')),$null,[Windows.Rect]::new(0,0,48,48),12,12)
 $c.PushTransform([Windows.Media.TranslateTransform]::new(5,10))
 $c.DrawGeometry([Windows.Media.SolidColorBrush]::new([Windows.Media.ColorConverter]::ConvertFromString('#F184AA')),$null,$geometry)
 $c.Close()
 $b=[Windows.Media.Imaging.RenderTargetBitmap]::new($n,$n,96,96,[Windows.Media.PixelFormats]::Pbgra32)
 $b.Render($v)
 $e=[Windows.Media.Imaging.PngBitmapEncoder]::new()
 $e.Frames.Add([Windows.Media.Imaging.BitmapFrame]::Create($b))
 $m=[IO.MemoryStream]::new();$e.Save($m)
 $out.Write([int](257*($n%256)));$out.Write([int]2097153);$out.Write([int]$m.Length);$out.Write([int]$offset)
 $offset+=$m.Length
 $m
}
foreach($m in $frames){$out.Write($m.ToArray());$m.Dispose()}
$out.Dispose()
