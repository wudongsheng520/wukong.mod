# 稳定版打包脚本（2026-08-22 建立，替代手工拼包）
# 用法（在仓库根目录）:
#   Set-ExecutionPolicy -Scope Process Bypass -Force; .\tools\package-stable.ps1 -Version 9.21.1
#
# 本脚本自己构建稳定版 DLL（dotnet build -p:Stable=true）：
#   · 2026-10-02 起包里**不可能**再出现开发功能：战斗捕获（原 Ctrl+W）/ 全量单位清单导出 / 路线录制（原 Ctrl+E）/
#     真实轨迹录制（原 Ctrl+Y）/ 技能表同步（原 Ctrl+S）的文件与调用点已整块移出主线源码
#     （归档在分支 archive/dev-features-20261002），普通构建也不带；
#     -p:Stable=true 现在只剩一个作用——**不把这份 DLL 部署进游戏目录**（开发机的 mod 目录留着调试版）。
# 其余文件（加载器框架 / NAudio / json 数据 / hrtf / ypdh.wav）仍从游戏目录镜像：
# 游戏目录里的 attack-movesets.bundled.json 等是玩家实机跑出来的最新学习数据，比仓库副本新。
#
# 产物: release\WkAccess-deploy-<Version>-stable.zip
# 结构（开箱即用，缺一不可）:
#   b1\Binaries\Win64\version.dll           加载器注入钩子（游戏更新可能清掉，必须随包）
#   b1\Binaries\Win64\Tolk.dll              语音引擎（同随包；Tolk 按进程目录搜索依赖）
#   b1\Binaries\Win64\nvdaControllerClient64.dll / SAAPI64.dll
#                                          各家读屏的桥。2026-09-22 起不再随包保益的
#                                          BoyCtrl-x64.dll（上游未声明许可证；用 NVDA 时也不会加载）
#   b1\Binaries\Win64\CSharpLoader\...      加载器框架（0Harmony/CSharpManager.bin/CSharpModBase.dll/Mono.Cecil x4/SharpDX x2）
#   b1\Binaries\Win64\CSharpLoader\b1cs.ini 玩家配置：Console=0（不弹黑窗口；仅控制台显示开关，不影响加载）
#   b1\Binaries\Win64\CSharpLoader\Mods\WkAccess\  mod 本体（DLL+NAudio4+json+hrtf+ypdh.wav+3 个 tsv/json
#                                          数据文件+sounds\音效，不含玩家日志/坐标数据）
#   安装说明.txt / 更新日志.txt             来自 release\（打包前请先写好）
#   文件校验.txt                            本脚本按打包内容生成的 MD5 清单（完整性核对用）
#   licenses\                               第三方许可证 + 来源说明（2026-09-22 补）：
#                                           Tolk=LGPLv3、nvdaControllerClient=LGPLv2.1。
#                                           LGPL 随包分发二进制必须附许可证全文，放包根好找。
#
# 打完包自检（2026-09-21 加）：重新打开 zip 逐条目比大小 + MD5，再断言包里没有 5 个开发功能的类型名。
#   2026-09-28 加第三道：断言运行时数据文件一个不少（防"新加数据文件忘了补打包清单"）；
#   名单含 ypdh.wav 与 sounds\ 下随包的 wav（后者有才拷、才验）。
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

# ⓪-0 传送机制防回归闸门（2026-10-01）：09-30 那套「按住落点 / 清下落速度」已整体回退到
# 09-29「补踢 3 次」版（提交 2bc8186）。打包前扫一遍源码，命中即中止，防止把回退掉的代码打进包。
$guard = Join-Path $repo 'tools\guard-teleport.ps1'
if (Test-Path $guard) {
    & powershell -NoProfile -ExecutionPolicy Bypass -File $guard
    if ($LASTEXITCODE -ne 0) { throw '传送机制防回归闸门未通过（见上方 [GUARD] 输出），打包已中止' }
}

# ⓪ 构建稳定版 DLL（关键：包里的 DLL 必须由源码现场构建，不能拿游戏目录里的调试版）
try { $dotnet = Get-Command dotnet -ErrorAction Stop }
catch {
    $userDotnet = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
    if (Test-Path $userDotnet) { $dotnet = Get-Item $userDotnet }
    else { throw '未找到 dotnet SDK（PATH 和 %USERPROFILE%\.dotnet 都没有）' }
}
$proj      = Join-Path $repo 'csharp\WkAccess\WkAccess.csproj'
$stableDll = Join-Path $repo 'csharp\WkAccess\bin\Debug\net472\WkAccess.dll'
Write-Host "[BUILD] 稳定版 DLL（-p:Stable=true，只是不部署进游戏目录）..." -ForegroundColor Yellow
& $dotnet build $proj -c Debug -p:Stable=true -v minimal
if ($LASTEXITCODE -ne 0) { throw "稳定版构建失败（exit code $LASTEXITCODE）" }
if (-not (Test-Path $stableDll)) { throw "找不到构建产物: $stableDll" }

$loaderDst = Join-Path $stage 'b1\Binaries\Win64\CSharpLoader'
$modDst    = Join-Path $loaderDst 'Mods\WkAccess'

Remove-Item -Recurse -Force $stage -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path $modDst | Out-Null

# ① bin64 根: 注入钩子 + 语音三件套（本机由 csproj 构建目标从 runtime\ 补齐，这里直接镜像）
#    2026-09-22 去掉了保益的 BoyCtrl-x64.dll（用户要求）：上游仓库没声明许可证，随包分发不合规；
#    玩家用 NVDA 时 Tolk 也不会加载它。要恢复保益支持，把该 DLL 放回 bin64 根即可。
Copy-Item "$bin64\version.dll", "$bin64\Tolk.dll", "$bin64\nvdaControllerClient64.dll", "$bin64\SAAPI64.dll" "$stage\b1\Binaries\Win64"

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

# ④ mod 本体（DLL 取刚构建的稳定版；数据文件取游戏目录最新镜像；剔除玩家数据: 日志/坐标缓存）
$mod = Join-Path $loader 'Mods\WkAccess'
Copy-Item $stableDll "$modDst\WkAccess.dll"
# 2026-10-02 补齐：meditation-coords.bundled.json（2026-10-01 新增的"打坐点坐标兜底表"）。
# 它跟下面那 3 个 tsv 是同一类隐患——csproj 的 CopyToModsFolder 有、打包清单没有，
# 结果是稳定包里"本章打坐点概览"在枚举不到活体 actor 时又退化成"不在这片区域"，
# 而开发机上文件一直在，本机永远测不出来。加文件时两处（拷贝 + 下面第 ⑨.5 节的自检名单）都要补。
Copy-Item "$mod\NAudio.Core.dll", "$mod\NAudio.Wasapi.dll", "$mod\NAudio.WinMM.dll", `
          "$mod\NAudio.dll", "$mod\areas.json", "$mod\meditation-coords.bundled.json", "$mod\story.json", "$mod\bundled-paths.json", "$mod\bundled-marks.json", `
          "$mod\attack-movesets.bundled.json", "$mod\attack-skeletons.bundled.json", `
          "$mod\attack-warnings.bundled.json", "$mod\shrine-coords.bundled.json", `
          "$mod\ypdh.wav" $modDst
# 2026-09-28 补齐：下列 3 个运行时数据文件此前漏拷，导致稳定包里"宝箱一览 / 稀罕材料一览 /
# 过桥提示"三个功能在玩家机器上静默失效（文件读不到 → 菜单整组不见）。开发机上这三个文件
# 一直存在，所以本机测试永远发现不了。改动本清单时请对照 WkAccess.csproj 的
# CopyToModsFolder 目标，两处必须一致（csproj 那份才是权威清单）。
Copy-Item "$mod\chest-overview.tsv", "$mod\rare-materials.tsv", "$mod\bundled-narrow.json" $modDst
Copy-Item "$mod\hrtf" "$modDst\hrtf" -Recurse

# 2026-09-28 补齐（同类隐患）：sounds\ 是"玩家可自行丢 wav 覆盖三类扫描音"的目录，由 mod 运行时
# 自动建立，所以它可能是个空目录（正常，本机现在就是空的）。此前打包脚本完全不看这个目录——
# 哪天往里面放了音效，发出去的稳定包会跟"漏 3 个 tsv"一样静默失效，而且第三道自检也拦不住。
# 现在：有 wav 才拷、才验（空目录不建，不往包里塞空目录）。
$soundFiles = @()
$soundsSrc = Join-Path $mod 'sounds'
if (Test-Path $soundsSrc) { $soundFiles = @(Get-ChildItem $soundsSrc -File -Filter *.wav) }
if ($soundFiles.Count -gt 0) {
    New-Item -ItemType Directory -Force -Path "$modDst\sounds" | Out-Null
    Copy-Item $soundFiles.FullName "$modDst\sounds"
    Write-Host "  [i] sounds\ 扫描音效随包: $($soundFiles.Count) 个" -ForegroundColor DarkGray
}

# ⑤ 玩家文档（release\ 下，打包前写好）
Copy-Item (Join-Path $repo 'release\安装说明.txt'), (Join-Path $repo 'release\更新日志.txt') $stage

# ⑤.5 第三方许可证 + 来源说明（2026-09-22 补）：Tolk 是 LGPLv3、nvdaControllerClient 是
#     LGPLv2.1，随包分发二进制必须附许可证全文；放包根 licenses\，玩家解压就能看到。
#     不放 bin64（那是游戏目录，不塞杂文件）。源在 csharp\WkAccess\runtime\licenses\。
$licenses = Join-Path $repo 'csharp\WkAccess\runtime\licenses'
if (-not (Test-Path $licenses)) { throw "找不到许可证目录: $licenses（缺了它发布包不合规，不能打包）" }
Copy-Item $licenses $stage -Recurse

# ⑥ 生成 MD5 校验清单（跟着包一起发出去，谁都能核对文件完整性）
$staged = Get-ChildItem $stage -Recurse -File | Sort-Object FullName
$manifest = @(
    "WkAccess $Version 稳定版 文件校验清单（MD5）",
    "生成时间: $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')",
    "文件数  : $($staged.Count)",
    "核对方法: certutil -hashfile <文件名> MD5   （或 PowerShell: Get-FileHash <文件名> -Algorithm MD5）",
    ""
)
foreach ($f in $staged) {
    $rel = $f.FullName.Substring($stage.Length + 1)
    $manifest += ("{0}  {1}  {2}" -f (Get-FileHash $f.FullName -Algorithm MD5).Hash, $f.Length, $rel)
}
Set-Content -Path "$stage\文件校验.txt" -Value $manifest -Encoding UTF8

# ⑦ 压缩（压缩前先记住清单外的文件数，自检时要对上）
Remove-Item $zip -ErrorAction SilentlyContinue
Compress-Archive -Path "$stage\*" -DestinationPath $zip

# ⑧ 自检一：逐个条目重开 zip 比大小 + MD5（必须与 staging 源文件一致）
Add-Type -AssemblyName System.IO.Compression.FileSystem
$za = [System.IO.Compression.ZipFile]::OpenRead($zip)
$bad = New-Object System.Collections.ArrayList
$checked = 0
$dllBytes = $null
foreach ($e in $za.Entries) {
    if ($e.Length -eq 0) { continue }                       # 目录项
    $rel = $e.FullName -replace '/', '\'
    $src = Join-Path $stage $rel
    if (-not (Test-Path $src)) { [void]$bad.Add("缺源文件: $rel"); continue }
    $ms = New-Object System.IO.MemoryStream
    $es = $e.Open(); $es.CopyTo($ms); $es.Close()
    $bytes = $ms.ToArray(); $ms.Dispose()
    if ($bytes.Length -ne (Get-Item $src).Length) { [void]$bad.Add("大小不一致: $rel") }
    $h1 = [BitConverter]::ToString([System.Security.Cryptography.MD5]::Create().ComputeHash($bytes)) -replace '-', ''
    $h2 = (Get-FileHash $src -Algorithm MD5).Hash
    if ($h1 -ne $h2) { [void]$bad.Add("MD5 不一致: $rel") }
    if ($rel -like '*Mods\WkAccess\WkAccess.dll') { $dllBytes = $bytes }
    $checked++
}
$za.Dispose()
$stagedCount = $staged.Count + 1                             # +1 = 文件校验.txt
if ($checked -ne $stagedCount) { [void]$bad.Add("条目数不对: zip=$checked staging=$stagedCount") }

# ⑨ 自检二：包里绝不能出现开发功能（类型名在 .NET 元数据里是 UTF-8 字节串，直接搜字节就能查）。
#    2026-10-02 起这 5 个开发功能已从主线源码整体删除（归档在分支 archive/dev-features-20261002），
#    所以这一道从"验证 Stable 开关生效"变成了**回归护栏**：防以后手滑把开发代码拷回主线又打进包。
if ($null -eq $dllBytes) { [void]$bad.Add('zip 里没有 WkAccess.dll') }
else {
    $latin = [System.Text.Encoding]::GetEncoding(28591).GetString($dllBytes)
    # 名单 = 已移出主线的全部 5 个文件对应的类型名
    # （UnitTableDump=全量单位清单导出、RouteRecorder=路线录制、TrailRecorder=真实轨迹录制、SkillTableSyncer=技能表同步）
    foreach ($forbidden in 'CaptureProbe', 'CaptureLog', 'UnitTableDump', 'RouteRecorder', 'TrailRecorder', 'SkillTableSyncer') {
        if ($latin.Contains($forbidden)) { [void]$bad.Add("稳定包里混进了开发功能: $forbidden") }
    }
}

if ($bad.Count -gt 0) {
    $bad | ForEach-Object { Write-Host "  [X] $_" -ForegroundColor Red }
    throw "打包自检失败（$($bad.Count) 项）"
}

# ⑨.5 自检三：运行时数据文件一个都不能少（2026-09-28 加）─────────────────────────
# 教训：chest-overview.tsv / rare-materials.tsv / bundled-narrow.json 是 09-25~09-28 陆续
# 加进 mod 的，当初打包脚本的清单没跟着补 → 发出去的包缺这 3 个文件，对应功能在玩家机器上
# 静默失效（读不到文件 → 菜单整组不见，不报错不闪退），开发机上文件齐全所以本机永远测不出来。
# 下面这份名单是"玩家必须有、缺了就是功能缺失"的数据文件；每加一个新数据文件，
# 这里和 WkAccess.csproj 的 CopyToModsFolder 目标都要各补一行。
$missingData = New-Object System.Collections.ArrayList
$requiredData = @(
    'areas.json', 'story.json',
    'meditation-coords.bundled.json',           # 2026-10-02 补：打坐点坐标兜底表（同一天新加）
    'bundled-paths.json', 'bundled-marks.json', 'bundled-narrow.json',
    'attack-movesets.bundled.json', 'attack-skeletons.bundled.json', 'attack-warnings.bundled.json',
    'shrine-coords.bundled.json',
    'chest-overview.tsv', 'rare-materials.tsv',
    'ypdh.wav'                                  # 2026-09-28 补：导航自定义"叮"音效，此前会拷但不验
)
$za2 = [System.IO.Compression.ZipFile]::OpenRead($zip)
$present = @{}
foreach ($e in $za2.Entries) { $present[$e.FullName -replace '/', '\'] = $true }
$za2.Dispose()
foreach ($f in $requiredData) {
    $rel = "b1\Binaries\Win64\CSharpLoader\Mods\WkAccess\$f"
    if (-not $present.ContainsKey($rel)) { $missingData += $f }
}
# sounds\ 下随包的 wav 也要逐个验（列在 $soundFiles 里的就是打算发出去的，少一个就是漏）
foreach ($sf in $soundFiles) {
    $rel = "b1\Binaries\Win64\CSharpLoader\Mods\WkAccess\sounds\$($sf.Name)"
    if (-not $present.ContainsKey($rel)) { $missingData += "sounds\$($sf.Name)" }
}
if ($missingData.Count -gt 0) {
    $missingData | ForEach-Object { Write-Host "  [X] 包内缺少运行时数据文件: $_（对应功能在玩家机器上会静默失效）" -ForegroundColor Red }
    throw "打包自检失败：缺 $($missingData.Count) 个运行时数据文件（见上方清单）"
}
if ($present.ContainsKey('b1\Binaries\Win64\CSharpLoader\Mods\WkAccess\WkAccess.log')) {
    Write-Host "  [!] 包内含 WkAccess.log（玩家日志不该随包发出，请检查 staging 来源）" -ForegroundColor DarkYellow
}

Remove-Item -Recurse -Force $stage -ErrorAction SilentlyContinue
$z = Get-Item $zip
Write-Host "打包完成: $($z.FullName)  $([math]::Round($z.Length/1KB,1)) KB" -ForegroundColor Green
Write-Host "  自检通过: 条目 $checked 个（逐个比对大小 + MD5）；无 CaptureProbe/CaptureLog/UnitTableDump/RouteRecorder/TrailRecorder/SkillTableSyncer" -ForegroundColor Green
Write-Host "  DLL MD5 : $((Get-FileHash $stableDll -Algorithm MD5).Hash)" -ForegroundColor Green
