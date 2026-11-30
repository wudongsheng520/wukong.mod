# 重新生成 payload.zip 并编译 BurnIn.exe
# 用法: 右键"使用 PowerShell 运行"，或在终端执行  .\build.ps1
#
# 注意：源素材目录 furmark\ 和 p95\ 已经删掉了（2026-11-30 清理 C 盘）。
#       脚本会自动退回到程序自己解压出来的那份（%LOCALAPPDATA%\BurnIn\bin），
#       只要程序刚跑过一次、或者窗口还开着，就能直接重新打包。
#       要拿全新版本时再按原样解压：
#         FurMark 2.10.2  ->  ..\furmark\FurMark_win64\
#         Prime95  31.06  ->  ..\p95\
#       具体文件清单见  ..\烤机工具-记录.md  第四节。
$ErrorActionPreference = 'Stop'

$here  = Split-Path -Parent $MyInvocation.MyCommand.Path
$root  = Split-Path -Parent $here
$fm    = Join-Path $root 'furmark\FurMark_win64'
$p95   = Join-Path $root 'p95'

# 源目录没了就退回程序解压出来的那份
$binFallback = Join-Path $env:LOCALAPPDATA 'BurnIn\bin'
if (-not (Test-Path $fm))  { $fm  = Join-Path $binFallback 'FurMark' }
if (-not (Test-Path $p95)) { $p95 = Join-Path $binFallback 'Prime95' }

# 两处都没有（程序正常退出会删掉解压出来的那份），就从现成的 exe 里把 payload 抠出来
if ((-not (Test-Path $fm)) -or (-not (Test-Path $p95))) {
  $existing = Join-Path $here 'BurnIn.exe'
  if (-not (Test-Path $existing)) { $existing = 'C:\Users\32477\Downloads\BurnIn.exe' }
  if (Test-Path $existing) {
    Write-Host "从现成的 exe 里解压组件: $existing"
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $asm = [System.Reflection.Assembly]::Load([System.IO.File]::ReadAllBytes($existing))
    $res = $asm.GetManifestResourceStream('BurnIn.payload.zip')
    if ($res) {
      $tmpZip = Join-Path $env:TEMP ('payload_' + [guid]::NewGuid().ToString('N') + '.zip')
      $fs = [System.IO.File]::Create($tmpZip)
      $res.CopyTo($fs); $fs.Close(); $res.Close()
      if (Test-Path $binFallback) { Remove-Item $binFallback -Recurse -Force -ErrorAction SilentlyContinue }
      [System.IO.Compression.ZipFile]::ExtractToDirectory($tmpZip, $binFallback)
      Remove-Item $tmpZip -Force
      $fm  = Join-Path $binFallback 'FurMark'
      $p95 = Join-Path $binFallback 'Prime95'
    }
  }
}

$stage = Join-Path $here 'payload'
$zip   = Join-Path $here 'payload.zip'
$csc   = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'

if (-not (Test-Path $csc)) { throw "找不到 C# 编译器: $csc" }
if (-not (Test-Path $fm))  { throw "找不到 FurMark 目录: $fm`n请先把 FurMark 2.10.2 解压到该位置（清单见 ..\烤机工具-记录.md）" }
if (-not (Test-Path $p95)) { throw "找不到 Prime95 目录: $p95`n请先把 Prime95 31.06 解压到该位置（清单见 ..\烤机工具-记录.md）" }

Write-Host '1/4 整理运行文件...'
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Force -Path "$stage\FurMark\libs\lua","$stage\FurMark\plugins","$stage\Prime95" | Out-Null

$fmFiles = @('furmark.exe','gxc_x64.dll','gxl_x64.dll','gpumagick_sdk_x64.dll','gui.gxl','g.dz','settings.lua','conf.xml','init0.xml','EULA.txt','help.txt','README.txt','credits.txt')
foreach ($f in $fmFiles) { Copy-Item (Join-Path $fm $f) "$stage\FurMark\" }
Copy-Item "$fm\libs\lua\*" "$stage\FurMark\libs\lua\"
Copy-Item "$fm\plugins\*"  "$stage\FurMark\plugins\"

$p95Files = @('prime95.exe','libcurl-x64.dll','libgmp-gw1.dll','libhwloc-15.dll','stress.txt','license.txt','readme.txt','undoc.txt')
foreach ($f in $p95Files) { Copy-Item (Join-Path $p95 $f) "$stage\Prime95\" }

Write-Host '2/4 打包...'
Add-Type -AssemblyName System.IO.Compression.FileSystem
if (Test-Path $zip) { Remove-Item $zip -Force }
[System.IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip, [System.IO.Compression.CompressionLevel]::Optimal, $false)

Write-Host '3/4 编译...'
& $csc /nologo /target:winexe /optimize+ /out:"$here\BurnIn.exe" `
  /resource:"$zip",BurnIn.payload.zip `
  /reference:System.dll /reference:System.Drawing.dll /reference:System.Windows.Forms.dll `
  /reference:System.IO.Compression.dll /reference:System.IO.Compression.FileSystem.dll `
  "$here\BurnIn.cs"
if ($LASTEXITCODE -ne 0) { throw "编译失败" }

Write-Host '4/4 清理中间文件...'
Remove-Item $stage -Recurse -Force
Remove-Item $zip -Force

$exe = Get-Item "$here\BurnIn.exe"
Write-Host ("完成: {0}  ({1:N1} MB)" -f $exe.FullName, ($exe.Length / 1MB))
