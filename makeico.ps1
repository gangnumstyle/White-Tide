Add-Type -AssemblyName System.Drawing
# Builds whitetide.ico (all Windows icon sizes) from icon.png
$src = Join-Path $PSScriptRoot 'icon.png'
$dest = Join-Path $PSScriptRoot 'whitetide.ico'
$sizes = @(256,128,64,48,32,16)
$bmp = [System.Drawing.Bitmap]::FromFile($src)
$icons = @()
foreach($s in $sizes){
  $thumb = New-Object System.Drawing.Bitmap $s,$s
  $g = [System.Drawing.Graphics]::FromImage($thumb)
  $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
  $g.Clear([System.Drawing.Color]::Transparent)
  $g.DrawImage($bmp,0,0,$s,$s)
  $g.Dispose()
  $ms = New-Object System.IO.MemoryStream
  $thumb.Save($ms,[System.Drawing.Imaging.ImageFormat]::Png)
  $icons += ,@{Size=$s;Bytes=$ms.ToArray()}
  $ms.Dispose(); $thumb.Dispose()
}
$bmp.Dispose()
$fs = [System.IO.File]::Open($dest,[System.IO.FileMode]::Create)
$bw = New-Object System.IO.BinaryWriter($fs)
$bw.Write([uint16]0); $bw.Write([uint16]1); $bw.Write([uint16]$icons.Count)
$offset = 6 + (16 * $icons.Count)
foreach($ico in $icons){
  $sz = $ico.Size; if($sz -eq 256){$b=0}else{$b=$sz}
  $bw.Write([byte]$b); $bw.Write([byte]$b); $bw.Write([byte]0); $bw.Write([byte]0)
  $bw.Write([uint16]1); $bw.Write([uint16]32)
  $bw.Write([uint32]$ico.Bytes.Length); $bw.Write([uint32]$offset)
  $offset += $ico.Bytes.Length
}
foreach($ico in $icons){ $bw.Write($ico.Bytes) }
$bw.Close(); $fs.Close()
Write-Output "ok"
