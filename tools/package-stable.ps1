# 稳定版打包脚本（2026-08-22 建立，替代手工拼包）
# 用法（在仓库根目录）:
#   Set-ExecutionPolicy -Scope Process Bypass -Force; .\tools\package-stable.ps1 -Version 20260822
#
# 产物: release\WkAccess-deploy-<Version>-stable.zip
# 结构（开箱即用，缺一不可）:
#   b1\Binaries\Win64\version.dll           加载器注入钩子（游戏更新可能清掉，必须随包）
#   b1\Binaries\Win64\Tolk.dll              语音引擎（同随包；Tolk 按进程目录搜索依赖）
#   b1\Binaries\Win64\nvdaControllerClient64.dll / SAAPI64.dll / BoyCtrl-x64.dll
#   b1\Binaries\Win64\CSharpLoader\...      加载器框架（0Harmony/CSharpManager.bin/CSharpModBase.dll/Mono.Cecil x4/SharpDX x2）
#   b1\Binaries\Win64\CSharpLoader\b1cs.ini 玩家配置：Console=0（不弹黑窗口；仅控制台显示开关，不影响加载）
#   b1\Binaries\Win64\CSharpLoader\Mods\WkAccess\  mod 本体（DLL+NAudio4+json4+hrtf+ypdh.wav，不含玩家日志/坐标数据）
#   安装说明.txt / 更新日志.txt             来自 release\（打包前请先写好）
#
# 前置: 先跑过 csharp\build.ps1（会把最新 DLL + runtime 钩子部署进游戏目录）。
# 注意: 本文件必须保存为带 BOM 的 UTF-8（PowerShell 5.1 对无 BOM 的 UTF-8 按 GBK 解码，中文会把代码行吃掉）。

param(
    [Parameter(Mandatory=$true)][string]$Version
)
$ErrorActionPreference = 'Stop'

# 仓库根定位：从当前目录向上找（含 GameDir 软链接的即仓库根），不依赖 $PSScriptRoot
$repo = (Get-Location).Path
while (-not (Test-Path (Join-Path $repo 'GameDir')) -and (Split-Path -Parent $repo) -ne $repo) {
    $repo = Split-Path -Parent $repo
}
if (-not (Test-Path (Join-Path $repo 'GameDir'))) { throw "找不到仓库根（应包含 GameDir 软链接）: $repo" }

$game  = Join-Path $repo 'GameDir'                    # 软链接 -> 游戏安装根目录
$bin64 = Join-Path $game 'b1\Binaries\Win64'
$stage = Join-Path $repo "release\staging\WkAccess-deploy-$Version-stable"
$zip   = Join-Path $repo "release\WkAccess-deploy-$Version-stable.zip"

if (-not (Test-Path $bin64)) { throw "游戏目录不可用: $bin64（先确认 GameDir 软链接）" }

$loaderDst = Join-Path $stage 'b1\Binaries\Win64\CSharpLoader'
$modDst    = Join-Path $loaderDst 'Mods\WkAccess'

Remove-Item -Recurse -Force $stage -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path $modDst | Out-Null

# ① bin64 根: 注入钩子 + 语音四件套（本机由 csproj 构建目标从 runtime\ 补齐，这里直接镜像）
Copy-Item "$bin64\version.dll", "$bin64\Tolk.dll", "$bin64\nvdaControllerClient64.dll", "$bin64\SAAPI64.dll", "$bin64\BoyCtrl-x64.dll" "$stage\b1\Binaries\Win64"

# ② 加载器框架
$loader = Join-Path $bin64 'CSharpLoader'
Copy-Item "$loader\0Harmony.dll", "$loader\CSharpManager.bin", "$loader\CSharpModBase.dll", `
          "$loader\Mono.Cecil.dll", "$loader\Mono.Cecil.Mdb.dll", "$loader\Mono.Cecil.Pdb.dll", `
          "$loader\Mono.Cecil.Rocks.dll", "$loader\SharpDX.dll", "$loader\SharpDX.XInput.dll" $loaderDst

# ③ 玩家配置: Console=0（不弹黑色控制台；仅显示开关，不影响加载）
#    Develop=1（保留热重载）：玩家遇到 bug 时可按 Ctrl+F5 刷新 mod（开发者功能对玩家也有用，
#    2026-09-01 用户拍板保留）
@"
[Settings]
Develop=1
Console=0
EnableJit=1
"@ | Set-Content -Path "$loaderDst\b1cs.ini" -Encoding ASCII

# ④ mod 本体（剔除玩家数据: 日志/坐标缓存；ypdh.wav=导航提示叮声，可选随包）
$mod = Join-Path $loader 'Mods\WkAccess'
Copy-Item "$mod\WkAccess.dll", "$mod\NAudio.Core.dll", "$mod\NAudio.Wasapi.dll", "$mod\NAudio.WinMM.dll", `
          "$mod\NAudio.dll", "$mod\areas.json", "$mod\story.json", "$mod\bundled-paths.json", "$mod\bundled-marks.json", `
          "$mod\attack-movesets.bundled.json", "$mod\attack-skeletons.bundled.json", `
          "$mod\attack-warnings.bundled.json", "$mod\attack-waves.bundled.json", "$mod\shrine-coords.bundled.json", `
          "$mod\ypdh.wav" $modDst
Copy-Item "$mod\hrtf" "$modDst\hrtf" -Recurse

# ⑤ 玩家文档（release\ 下，打包前写好）
Copy-Item (Join-Path $repo 'release\安装说明.txt'), (Join-Path $repo 'release\更新日志.txt') $stage

# ⑥ 压缩
Remove-Item $zip -ErrorAction SilentlyContinue
Compress-Archive -Path "$stage\*" -DestinationPath $zip
Remove-Item -Recurse -Force $stage -ErrorAction SilentlyContinue

$z = Get-Item $zip
Write-Host "打包完成: $($z.FullName)  $([math]::Round($z.Length/1KB,1)) KB" -ForegroundColor Green