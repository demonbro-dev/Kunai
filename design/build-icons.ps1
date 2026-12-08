<#
.SYNOPSIS
    把 design/kunai-icon.svg 光栅化成 Kunai 的全套 Windows/MSIX 图标资产。

.DESCRIPTION
    唯一母版是 design/kunai-icon.svg。本脚本负责：
      1. 用 Edge headless 把 SVG 渲染成 1024x1024 透明母版（-Render）；
      2. 按 Fluent / MSIX 要求的每一档尺寸，用高质量降采样链（逐次折半）出图；
      3. 按“底板内缩 / 无底板满铺”两种构图比例分别出 plated 与 unplated 资产；
      4. 组装多尺寸 AppIcon.ico（16~128 用 DIB 帧，256 用 PNG 帧）。

    尺寸、比例、清单都集中在下方 $Plan 里，改图后直接重跑即可。

.EXAMPLE
    pwsh -File design/build-icons.ps1 -Render
    需要在普通桌面会话下运行（Edge headless 依赖命名管道 IPC）。
#>
[CmdletBinding()]
param(
    [string]$SvgPath = (Join-Path $PSScriptRoot 'kunai-icon.svg'),
    [string]$AssetDir = (Join-Path (Split-Path $PSScriptRoot -Parent) 'Kunai\Assets'),
    [string]$MasterPath = (Join-Path $PSScriptRoot 'icon-master-1024.png'),
    [int]$MasterSize = 1024,
    [switch]$Render
)

$ErrorActionPreference = 'Stop'

# 不要用 Add-Type 加载：PS7 下会让 System.Drawing 出现两份同名类型（不同 ALC），
# 之后任何 [System.Drawing.Bitmap] 形参会走 TypeConverter 并抛 GDI+ 的 “Parameter is not valid”。
# 需要用到的类型按需解析，函数形参一律不加类型标注，交给动态绑定。
if (-not ('System.Drawing.Bitmap' -as [type])) {
    Add-Type -AssemblyName System.Drawing.Common
}

# SVG viewBox 里图形内容占的比例：48 网格中内容盒 36.6 -> 76.25%
$ContentRatio = 36.6 / 48.0

function Write-Step([string]$m) { Write-Host "==> $m" -ForegroundColor Cyan }

# ---------------------------------------------------------------- 母版渲染
function Render-Master {
    $edge = @(
        'C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe',
        'C:\Program Files\Microsoft\Edge\Application\msedge.exe',
        'C:\Program Files\Google\Chrome\Application\chrome.exe'
    ) | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $edge) { throw '找不到 Edge/Chrome，无法把 SVG 光栅化。' }
    if (-not (Test-Path $SvgPath)) { throw "母版 SVG 不存在: $SvgPath" }

    $svg = Get-Content $SvgPath -Raw
    $svg = $svg -replace 'width="48" height="48"', "width=`"$MasterSize`" height=`"$MasterSize`""
    $html = @"
<!doctype html><html><head><meta charset="utf-8"><style>
html,body{margin:0;padding:0;overflow:hidden;background:transparent}
svg{display:block}
</style></head><body>
$svg
</body></html>
"@
    $tmpHtml = Join-Path $env:TEMP ("kunai-master-{0}.html" -f [guid]::NewGuid().ToString('N'))
    $profile = Join-Path $env:TEMP ("kunai-edge-{0}" -f [guid]::NewGuid().ToString('N'))
    Set-Content -Path $tmpHtml -Value $html -Encoding UTF8
    if (Test-Path $MasterPath) { Remove-Item $MasterPath -Force }

    $url = 'file:///' + ($tmpHtml -replace '\\', '/')
    $edgeArgs = @(
        '--headless=new', '--no-sandbox', '--disable-gpu', '--disable-crash-reporter',
        '--hide-scrollbars', '--allow-file-access-from-files', '--force-device-scale-factor=1',
        "--window-size=$MasterSize,$MasterSize", '--default-background-color=00000000',
        "--screenshot=$MasterPath", "--user-data-dir=$profile", $url
    )
    Start-Process -FilePath $edge -ArgumentList $edgeArgs -Wait -NoNewWindow
    Remove-Item $tmpHtml -Force -ErrorAction SilentlyContinue
    Remove-Item $profile -Recurse -Force -ErrorAction SilentlyContinue
    if (-not (Test-Path $MasterPath)) { throw '渲染失败：没有生成母版 PNG。' }
}

# ---------------------------------------------------------------- 光栅工具
$script:Cache = @{}

# 逐次折半的高质量降采样，避免 1024 -> 16 一步跌下去糊成一团
function Get-Scaled($src, [int]$target) {
    if ($script:Cache.ContainsKey($target)) { return $script:Cache[$target] }
    $cur = $src
    $owned = $false
    while ($cur.Width -gt $target * 2) {
        $nw = [int][math]::Ceiling($cur.Width / 2.0)
        if ($nw -lt $target) { $nw = $target }
        $nxt = New-Object System.Drawing.Bitmap($nw, $nw, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
        $g = [System.Drawing.Graphics]::FromImage($nxt)
        $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
        $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
        $g.DrawImage($cur, 0, 0, $nw, $nw)
        $g.Dispose()
        if ($owned) { $cur.Dispose() }
        $cur = $nxt; $owned = $true
    }
    $out = New-Object System.Drawing.Bitmap($target, $target, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($out)
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::HighQuality
    $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
    $g.DrawImage($cur, 0, 0, $target, $target)
    $g.Dispose()
    if ($owned) { $cur.Dispose() }
    $script:Cache[$target] = $out
    return $out
}

# 在 W x H 透明画布上居中放置图形；$fillRatio 是“图形短边占画布短边的比例”
function Save-Composed($master, [int]$W, [int]$H, [double]$fillRatio, [string]$path) {
    $side = [math]::Min($W, $H)
    $artPx = RoundS ($side * $fillRatio / $ContentRatio)
    $art = Get-Scaled $master $artPx

    $bmp = New-Object System.Drawing.Bitmap($W, $H, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.Clear([System.Drawing.Color]::Transparent)
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
    $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
    $g.CompositingQuality = [System.Drawing.Drawing2D.CompositingQuality]::HighQuality
    $x = RoundS (($W - $artPx) / 2.0)
    $y = RoundS (($H - $artPx) / 2.0)
    $g.DrawImage($art, $x, $y, $artPx, $artPx)
    $g.Dispose()
    $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
}

# ---------------------------------------------------------------- ICO 组装
function Get-DibBytes($bmp) {
    $w = $bmp.Width; $h = $bmp.Height
    $rect = New-Object System.Drawing.Rectangle(0, 0, $w, $h)
    $bd = $bmp.LockBits($rect, [System.Drawing.Imaging.ImageLockMode]::ReadOnly,
                        [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $stride = $bd.Stride
    $buf = New-Object byte[] ($stride * $h)
    [System.Runtime.InteropServices.Marshal]::Copy($bd.Scan0, $buf, 0, $buf.Length)
    $bmp.UnlockBits($bd)

    $maskStride = [int]([math]::Floor(($w + 31) / 32) * 4)
    $ms = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter($ms)
    $bw.Write([int]40)                       # biSize
    $bw.Write([int]$w)                       # biWidth
    $bw.Write([int]($h * 2))                 # biHeight: XOR + AND
    $bw.Write([int16]1)                      # biPlanes
    $bw.Write([int16]32)                     # biBitCount
    $bw.Write([int]0)                        # biCompression = BI_RGB
    $bw.Write([int]($w * $h * 4 + $maskStride * $h))
    $bw.Write([int]0); $bw.Write([int]0)     # 分辨率
    $bw.Write([int]0); $bw.Write([int]0)     # 调色板
    for ($y = $h - 1; $y -ge 0; $y--) { $bw.Write($buf, $y * $stride, $w * 4) }  # 底行在前
    $bw.Write((New-Object byte[] ($maskStride * $h)), 0, $maskStride * $h)       # AND 掩码全 0
    $bw.Flush()
    $bytes = $ms.ToArray()
    $bw.Dispose(); $ms.Dispose()
    return $bytes
}

function Write-Ico([int[]]$sizes, $master, [string]$path) {
    $frames = @()
    foreach ($s in $sizes) {
        $bmp = Get-Scaled $master $s
        if ($s -ge 256) {
            $tmp = Join-Path $env:TEMP ("kunai-ico-{0}.png" -f $s)
            $bmp.Save($tmp, [System.Drawing.Imaging.ImageFormat]::Png)
            $frames += , @{ W = $s; H = $s; Bytes = [System.IO.File]::ReadAllBytes($tmp) }
            Remove-Item $tmp -Force
        }
        else {
            $frames += , @{ W = $s; H = $s; Bytes = (Get-DibBytes $bmp) }
        }
    }

    $ms = New-Object System.IO.MemoryStream
    $bw = New-Object System.IO.BinaryWriter($ms)
    $bw.Write([int16]0)                      # reserved
    $bw.Write([int16]1)                      # type = icon
    $bw.Write([int16]$frames.Count)
    $offset = 6 + 16 * $frames.Count
    foreach ($f in $frames) {
        $bw.Write([byte]($(if ($f.W -ge 256) { 0 } else { $f.W })))
        $bw.Write([byte]($(if ($f.H -ge 256) { 0 } else { $f.H })))
        $bw.Write([byte]0)                   # 颜色数
        $bw.Write([byte]0)                   # reserved
        $bw.Write([int16]1)                  # planes
        $bw.Write([int16]32)                 # bpp
        $bw.Write([int]$f.Bytes.Length)
        $bw.Write([int]$offset)
        $offset += $f.Bytes.Length
    }
    foreach ($f in $frames) { $bw.Write($f.Bytes, 0, $f.Bytes.Length) }
    $bw.Flush()
    [System.IO.File]::WriteAllBytes($path, $ms.ToArray())
    $bw.Dispose(); $ms.Dispose()
}

# ---------------------------------------------------------------- 资产清单
function RoundS([double]$v) { [int][math]::Round($v, [System.MidpointRounding]::AwayFromZero) }

# 比例：底板内缩(plated) 78%，无底板满铺(unplated) 92%，商店徽标 80%
$Plated = 0.78
$Unplated = 0.88
$StoreFill = 0.80

$ScaleDims = @{ 100 = 1.0; 125 = 1.25; 150 = 1.5; 200 = 2.0; 250 = 2.5; 300 = 3.0; 400 = 4.0 }
$TargetSizes = 16, 20, 24, 30, 32, 36, 40, 48, 60, 64, 72, 80, 96, 256
$IcoSizes = 16, 20, 24, 32, 40, 48, 64, 96, 128, 256

$Plan = New-Object System.Collections.Generic.List[object]
function Add-Asset([string]$name, [int]$w, [int]$h, [double]$fill) {
    $Plan.Add([pscustomobject]@{ Name = $name; W = $w; H = $h; Fill = $fill })
}

foreach ($k in $ScaleDims.Keys) {
    $f = $ScaleDims[$k]
    Add-Asset "Square44x44Logo.scale-$k.png"   (RoundS (44 * $f))  (RoundS (44 * $f))  $Plated
    Add-Asset "Square150x150Logo.scale-$k.png" (RoundS (150 * $f)) (RoundS (150 * $f)) $Plated
    Add-Asset "Wide310x150Logo.scale-$k.png"   (RoundS (310 * $f)) (RoundS (150 * $f)) $Plated
    Add-Asset "SplashScreen.scale-$k.png"      (RoundS (620 * $f)) (RoundS (300 * $f)) 0.50
    Add-Asset "StoreLogo.scale-$k.png"         (RoundS (50 * $f))  (RoundS (50 * $f))  $StoreFill
    Add-Asset "LockScreenLogo.scale-$k.png"    (RoundS (24 * $f))  (RoundS (24 * $f))  $Unplated
}
foreach ($s in $TargetSizes) {
    Add-Asset "Square44x44Logo.targetsize-$s.png"                 $s $s $Plated
    Add-Asset "Square44x44Logo.targetsize-$s`_altform-unplated.png"      $s $s $Unplated
    Add-Asset "Square44x44Logo.targetsize-$s`_altform-lightunplated.png" $s $s $Unplated
}

# ---------------------------------------------------------------- 执行
if ($Render -or -not (Test-Path $MasterPath)) {
    Write-Step "渲染母版 $MasterSize x $MasterSize -> $MasterPath"
    Render-Master
}

Write-Step '读取母版并检查 alpha'
$master = [System.Drawing.Image]::FromFile($MasterPath)
$corner = $master.GetPixel(2, 2)
$centre = $master.GetPixel([int]($master.Width / 2), [int]($master.Height / 2))
Write-Host ("    母版 {0}x{1}，左上角 alpha={2}，中心 alpha={3}" -f $master.Width, $master.Height, $corner.A, $centre.A)

Write-Step "生成 $($Plan.Count) 个 PNG 资产 -> $AssetDir"
if (-not (Test-Path $AssetDir)) { New-Item -ItemType Directory -Path $AssetDir -Force | Out-Null }
foreach ($a in $Plan) {
    Save-Composed $master $a.W $a.H $a.Fill (Join-Path $AssetDir $a.Name)
}
$master.Dispose()

Write-Step '组装 AppIcon.ico'
$icoPath = Join-Path $AssetDir 'AppIcon.ico'
$icoMaster = [System.Drawing.Image]::FromFile($MasterPath)
Write-Ico $IcoSizes $icoMaster $icoPath
$icoMaster.Dispose()

# 旧的未限定 StoreLogo.png 由 scale-100 取代，避免 qualifier 冲突
$stale = Join-Path $AssetDir 'StoreLogo.png'
if (Test-Path $stale) { Remove-Item $stale -Force; Write-Host '    已移除未限定的 StoreLogo.png' }

# ---------------------------------------------------------------- 校验图
# 用生成出来的真资产（不是 SVG）拼一张对照图：亮色 / 暗色 / 强调色三条背景带
function Write-ContactSheet([string]$path) {
    $files = @(
        'Square44x44Logo.targetsize-16_altform-unplated.png'
        'Square44x44Logo.targetsize-24_altform-unplated.png'
        'Square44x44Logo.targetsize-32.png'
        'Square44x44Logo.scale-100.png'
        'Square44x44Logo.targetsize-48.png'
        'Square44x44Logo.scale-200.png'
        'Square150x150Logo.scale-100.png'
        'Square44x44Logo.targetsize-256.png'
    )
    $imgs = @()
    foreach ($f in $files) {
        $full = Join-Path $AssetDir $f
        if (Test-Path $full) { $imgs += [System.Drawing.Image]::FromFile($full) }
    }
    $bandH = 280; $gap = 18; $pad = 20
    $w = 2 * $pad
    foreach ($i in $imgs) { $w += $i.Width + $gap }
    $h = $bandH * 3
    $bgs = @('#F3F3F3', '#1F1F1F', '#0078D4')

    $bmp = New-Object System.Drawing.Bitmap($w, $h, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.Clear([System.Drawing.Color]::White)
    $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::NearestNeighbor
    for ($b = 0; $b -lt 3; $b++) {
        $brush = New-Object System.Drawing.SolidBrush([System.Drawing.ColorTranslator]::FromHtml($bgs[$b]))
        $g.FillRectangle($brush, 0, $b * $bandH, $w, $bandH)
        $brush.Dispose()
        $x = $pad
        foreach ($i in $imgs) {
            $y = $b * $bandH + [int](($bandH - $i.Height) / 2)
            $g.DrawImage($i, $x, $y, $i.Width, $i.Height)
            $x += $i.Width + $gap
        }
    }
    $g.Dispose()
    $dir = Split-Path $path -Parent
    if (-not (Test-Path $dir)) { New-Item -ItemType Directory -Path $dir -Force | Out-Null }
    $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    foreach ($i in $imgs) { $i.Dispose() }
    return $path
}

Write-Step '生成资产校验图'
$sheet = Write-ContactSheet (Join-Path (Split-Path $PSScriptRoot -Parent) 'artifacts\icon-assets-sheet.png')
Write-Host "    $sheet"

Write-Host ''
Write-Host '完成。' -ForegroundColor Green
Write-Host ("资产数: {0} PNG + 1 ICO" -f $Plan.Count)





