# 把一次烤机的 CSV 画成两张图：功耗 + 温度。用系统自带的 System.Drawing，不需要装库。
# 用法:  .\chart.ps1 -Csv <主表.csv> -Out <输出.png>
param(
  [Parameter(Mandatory=$true)][string]$Csv,
  [Parameter(Mandatory=$true)][string]$Out,
  [string]$Title = "双烤 180 秒  ·  i5-13500HX + RTX 4060 Laptop"
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

$rows = @()
foreach ($line in (Get-Content $Csv)) {
  if ($line -match '^#' -or $line -match '^time,') { continue }
  if ($line.Trim() -eq '') { continue }
  $f = $line -split ','
  $rows += ,([pscustomobject]@{
      t  = [double]$f[1]
      gp = if ($f[2] -ne '') { [double]$f[2] } else { $null }
      gt = if ($f[3] -ne '') { [double]$f[3] } else { $null }
      hs = if ($f[4] -ne '') { [double]$f[4] } else { $null }
      vr = if ($f[5] -ne '') { [double]$f[5] } else { $null }
      cp = if ($f[8] -ne '') { [double]$f[8] } else { $null }
      ct = if ($f[9] -ne '') { [double]$f[9] } else { $null }
  })
}
if ($rows.Count -eq 0) { throw "CSV 里没有数据行" }

$W = 1220; $H = 800
$bmp = New-Object System.Drawing.Bitmap $W, $H
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
$g.TextRenderingHint = [System.Drawing.Text.TextRenderingHint]::ClearTypeGridFit

$cBg     = [System.Drawing.Color]::FromArgb(26, 28, 32)
$cPanel  = [System.Drawing.Color]::FromArgb(34, 37, 43)
$cGrid   = [System.Drawing.Color]::FromArgb(58, 62, 70)
$cText   = [System.Drawing.Color]::FromArgb(228, 230, 235)
$cDim    = [System.Drawing.Color]::FromArgb(150, 156, 166)
$cGpu    = [System.Drawing.Color]::FromArgb(78, 161, 255)
$cCpu    = [System.Drawing.Color]::FromArgb(255, 169, 77)
$cHot    = [System.Drawing.Color]::FromArgb(255, 107, 107)
$cVram   = [System.Drawing.Color]::FromArgb(81, 207, 102)
$cAmber  = [System.Drawing.Color]::FromArgb(201, 162, 39)

$bgBrush = New-Object System.Drawing.SolidBrush $cBg
$g.FillRectangle($bgBrush, 0, 0, $W, $H)

$fTitle = New-Object System.Drawing.Font 'Microsoft YaHei UI', 19, ([System.Drawing.FontStyle]::Bold)
$fSub   = New-Object System.Drawing.Font 'Microsoft YaHei UI', 10.5
$fHead  = New-Object System.Drawing.Font 'Microsoft YaHei UI', 12, ([System.Drawing.FontStyle]::Bold)
$fTick  = New-Object System.Drawing.Font 'Microsoft YaHei UI', 9
$fNote  = New-Object System.Drawing.Font 'Microsoft YaHei UI', 9.5

$txtBrush = New-Object System.Drawing.SolidBrush $cText
$dimBrush = New-Object System.Drawing.SolidBrush $cDim
$panelBrush = New-Object System.Drawing.SolidBrush $cPanel

$g.DrawString($Title, $fTitle, $txtBrush, 42, 22)
$g.DrawString("每 1 秒一个采样点   ·   GPU 读数来自 FurMark 日志，CPU 功耗来自 Energy Meter", $fSub, $dimBrush, 44, 58)

$tMax = 0
foreach ($p in $rows) { if ($p.t -gt $tMax) { $tMax = $p.t } }
$tMax = [math]::Ceiling($tMax / 30) * 30
if ($tMax -le 0) { $tMax = 60 }

function New-Pen($color, $width, $dash) {
  $p = New-Object System.Drawing.Pen $color, $width
  if ($dash) { $p.DashStyle = [System.Drawing.Drawing2D.DashStyle]::Dash }
  return $p
}

function Draw-Panel {
  param($g, $x0, $y0, $pw, $ph, $ymin, $ymax, $yStep, $series, $unit, $head, $refVal, $refText)

  $g.FillRectangle($panelBrush, $x0, $y0, $pw, $ph)
  $g.DrawString($head, $fHead, $txtBrush, $x0, ($y0 - 26))

  # 横向网格 + Y 轴刻度
  $v = $ymin
  while ($v -le $ymax + 0.001) {
    $y = $y0 + $ph - (($v - $ymin) / ($ymax - $ymin)) * $ph
    $pen = New-Pen $cGrid 1 $false
    $g.DrawLine($pen, $x0, $y, ($x0 + $pw), $y)
    $pen.Dispose()
    $lbl = if ($yStep -lt 1) { $v.ToString('F1') } else { [string][int]$v }
    $sz = $g.MeasureString($lbl, $fTick)
    $g.DrawString($lbl, $fTick, $dimBrush, ($x0 - 10 - $sz.Width), ($y - $sz.Height / 2))
    $v += $yStep
  }

  # X 轴刻度
  $t = 0
  while ($t -le $tMax) {
    $x = $x0 + ($t / $tMax) * $pw
    $pen = New-Pen $cGrid 1 $false
    $g.DrawLine($pen, $x, $y0, $x, ($y0 + $ph))
    $pen.Dispose()
    $lbl = [string][int]$t
    $sz = $g.MeasureString($lbl, $fTick)
    $g.DrawString($lbl, $fTick, $dimBrush, ($x - $sz.Width / 2), ($y0 + $ph + 6))
    $t += 30
  }
  $g.DrawString("秒", $fTick, $dimBrush, ($x0 + $pw + 12), ($y0 + $ph + 6))

  # 参考线（红色虚线）
  if ($refVal -ne $null) {
    $y = $y0 + $ph - (($refVal - $ymin) / ($ymax - $ymin)) * $ph
    $pen = New-Pen $cHot 1.4 $true
    $g.DrawLine($pen, $x0, $y, ($x0 + $pw), $y)
    $pen.Dispose()
    $sz = $g.MeasureString($refText, $fNote)
    $g.DrawString($refText, $fNote, (New-Object System.Drawing.SolidBrush $cHot), ($x0 + $pw - $sz.Width - 8), ($y - $sz.Height - 2))
  }

  # 数据线
  foreach ($s in $series) {
    $pen = New-Pen $s.Color 2.2 $false
    $prev = $null
    foreach ($p in $rows) {
      $val = & $s.Get $p
      if ($val -eq $null) { $prev = $null; continue }
      $x = $x0 + ($p.t / $tMax) * $pw
      $y = $y0 + $ph - (([double]$val - $ymin) / ($ymax - $ymin)) * $ph
      if ($prev -ne $null) { $g.DrawLine($pen, $prev[0], $prev[1], $x, $y) }
      $prev = @($x, $y)
    }
    $pen.Dispose()
  }

  # 图例
  $lx = $x0 + 12
  foreach ($s in $series) {
    $pen = New-Pen $s.Color 3 $false
    $g.DrawLine($pen, $lx, ($y0 + 14), ($lx + 22), ($y0 + 14))
    $pen.Dispose()
    $g.DrawString($s.Name, $fNote, $txtBrush, ($lx + 28), ($y0 + 5))
    $lx += 28 + $g.MeasureString($s.Name, $fNote).Width + 22
  }

  # 单位
  $sz = $g.MeasureString($unit, $fTick)
  $g.DrawString($unit, $fTick, $dimBrush, ($x0 - 10 - $sz.Width), ($y0 - 20))
}

$seriesPower = @(
  @{ Name = 'GPU 功耗'; Color = $cGpu; Get = { param($p) $p.gp } },
  @{ Name = 'CPU 封装功耗'; Color = $cCpu; Get = { param($p) $p.cp } }
)
$seriesTemp = @(
  @{ Name = 'GPU 核心'; Color = $cGpu; Get = { param($p) $p.gt } },
  @{ Name = 'GPU 热点'; Color = $cHot; Get = { param($p) $p.hs } },
  @{ Name = '显存'; Color = $cVram; Get = { param($p) $p.vr } },
  @{ Name = 'CPU 温度'; Color = $cCpu; Get = { param($p) $p.ct } }
)

$x0 = 86; $pw = 1080
Draw-Panel $g $x0 108 $pw 240 0 180 60 $seriesPower 'W' '功耗（W）' 140 'TGP 140 W 硬件上限'
Draw-Panel $g $x0 424 $pw 240 30 100 20 $seriesTemp '°C' '温度（°C）' 100 '100 °C 降频线'

$g.DrawString("GPU 功耗中位 118 W（末段 122 W） · CPU 中位 54 W（末段 51 W） · 两者合计（末段）约 173 W · 全程未触温度墙", $fNote, $dimBrush, 44, 700)
$g.DrawString("GPU 核心 77 °C / 热点 88 °C / 显存 80 °C · CPU 71 °C，峰值 97.9 °C 仅一次", $fNote, $dimBrush, 44, 724)
$g.DrawString("数据：burnin_20261130_214658.csv   ·   Acer Predator PHN16-71", $fNote, $dimBrush, 44, 752)

$bmp.Save($Out, [System.Drawing.Imaging.ImageFormat]::Png)
$g.Dispose(); $bmp.Dispose()
Write-Output ("saved: " + $Out + "  (" + (Get-Item $Out).Length + " bytes)")
