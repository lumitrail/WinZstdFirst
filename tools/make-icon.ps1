# 프로그램 아이콘(app.ico, app.png)을 다시 만든다. 도형이 단순해서 SVG 변환기 없이 GDI+로 직접 그린다.
# 원본 도안: docs/icon-candidates/C2-zst-navy-outline.svg (좌표계 120x120)
# 실행: powershell.exe -NoProfile -ExecutionPolicy Bypass -File tools\make-icon.ps1
#   (System.Drawing이 필요해서 Windows PowerShell 5.1로 실행한다)
param([string]$OutDir = (Join-Path $PSScriptRoot '..\src\WinZstdFirst.App\Assets'))

Add-Type -AssemblyName System.Drawing

function New-RoundRect([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = 2 * $r
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}

function New-Brush([string]$hex) { New-Object System.Drawing.SolidBrush ([System.Drawing.ColorTranslator]::FromHtml($hex)) }

# 글자는 32px 이하에서 뭉개지므로 작은 크기는 글자 없이 그린다.
function New-IconBitmap([int]$size, [bool]$withText) {
    $bmp = New-Object System.Drawing.Bitmap $size, $size, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.Clear([System.Drawing.Color]::Transparent)
    $g.ScaleTransform($size / 120.0, $size / 120.0)

    $navy = New-Brush '#2A2470'
    $g.FillPolygon($navy, [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF 46, 6), (New-Object System.Drawing.PointF 74, 6), (New-Object System.Drawing.PointF 60, 24)))
    $g.FillPolygon($navy, [System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF 46, 114), (New-Object System.Drawing.PointF 74, 114), (New-Object System.Drawing.PointF 60, 96)))

    $g.FillPath((New-Brush '#3B9BF5'), (New-RoundRect 12 28 96 20 10))
    $g.FillPath((New-Brush '#5B74EE'), (New-RoundRect 12 50 96 20 10))
    $g.FillPath((New-Brush '#7B4FE0'), (New-RoundRect 12 72 96 20 10))

    if ($withText) {
        $family = New-Object System.Drawing.FontFamily 'Segoe UI Black'
        $path = New-Object System.Drawing.Drawing2D.GraphicsPath
        $path.AddString('ZST', $family, [int][System.Drawing.FontStyle]::Regular, 42.0,
            (New-Object System.Drawing.PointF 0, 0), [System.Drawing.StringFormat]::GenericTypographic)
        # 가로는 가운데(x=60), 글자 아랫변은 y=75에 맞춘다.
        $b = $path.GetBounds()
        $m = New-Object System.Drawing.Drawing2D.Matrix
        $m.Translate(60 - ($b.X + $b.Width / 2), 75 - ($b.Y + $b.Height))
        $path.Transform($m)

        $pen = New-Object System.Drawing.Pen ([System.Drawing.ColorTranslator]::FromHtml('#2A2470')), 3
        $pen.LineJoin = [System.Drawing.Drawing2D.LineJoin]::Round
        $g.DrawPath($pen, $path)   # 테두리를 먼저 그리고
        $g.FillPath([System.Drawing.Brushes]::White, $path)   # 흰 글자를 위에 덮는다
    }

    $g.Dispose()
    return $bmp
}

function Get-PngBytes($bmp) {
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    return , $ms.ToArray()
}

# ICO 안의 전통적인 비트맵(DIB) 형식. 256px 미만은 PNG 대신 이 형식으로 넣어야 옛 프로그램도 읽는다.
# 구조: BITMAPINFOHEADER(40바이트, 높이는 2배로 적음) + BGRA 픽셀(아래 줄부터) + 1비트 마스크(전부 0)
function Get-DibBytes($bmp) {
    $size = $bmp.Width
    $rect = New-Object System.Drawing.Rectangle 0, 0, $size, $size
    $data = $bmp.LockBits($rect, [System.Drawing.Imaging.ImageLockMode]::ReadOnly, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $pixels = New-Object byte[] ($size * $size * 4)
    for ($y = 0; $y -lt $size; $y++) {
        $src = [IntPtr]($data.Scan0.ToInt64() + $y * $data.Stride)
        [System.Runtime.InteropServices.Marshal]::Copy($src, $pixels, ($size - 1 - $y) * $size * 4, $size * 4)
    }
    $bmp.UnlockBits($data)

    $maskRow = [int]([Math]::Ceiling($size / 32.0) * 4)
    $ms = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter $ms
    $bw.Write([uint32]40); $bw.Write([int32]$size); $bw.Write([int32]($size * 2))
    $bw.Write([uint16]1); $bw.Write([uint16]32); $bw.Write([uint32]0)
    $bw.Write([uint32]($pixels.Length + $maskRow * $size))
    $bw.Write([int32]0); $bw.Write([int32]0); $bw.Write([uint32]0); $bw.Write([uint32]0)
    $bw.Write($pixels)
    $bw.Write((New-Object byte[] ($maskRow * $size)))
    $bw.Flush()
    return , $ms.ToArray()
}

New-Item -ItemType Directory -Force $OutDir | Out-Null

# 16~32px: 글자 없음(탐색기 목록, 작업 표시줄). 40px 이상: 글자 있음.
$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$images = foreach ($s in $sizes) {
    $bmp = New-IconBitmap $s ($s -ge 40)
    if ($s -ge 256) { , (Get-PngBytes $bmp) } else { , (Get-DibBytes $bmp) }
}

# ICO 파일: 머리(6바이트) + 항목 표(항목당 16바이트) + PNG 데이터들
$out = New-Object System.IO.MemoryStream
$w = New-Object System.IO.BinaryWriter $out
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $dim = if ($sizes[$i] -ge 256) { 0 } else { $sizes[$i] }   # 256은 0으로 적는다
    $w.Write([byte]$dim); $w.Write([byte]$dim); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32)
    $w.Write([uint32]$images[$i].Length); $w.Write([uint32]$offset)
    $offset += $images[$i].Length
}
foreach ($img in $images) { $w.Write($img) }
$w.Flush()
[System.IO.File]::WriteAllBytes((Join-Path $OutDir 'app.ico'), $out.ToArray())

# 알림용 PNG(글자 있음)와 눈으로 확인할 미리 보기
[System.IO.File]::WriteAllBytes((Join-Path $OutDir 'app.png'), (Get-PngBytes (New-IconBitmap 256 $true)))
"app.ico ($($sizes -join ', ')px), app.png -> $((Resolve-Path $OutDir).Path)"
