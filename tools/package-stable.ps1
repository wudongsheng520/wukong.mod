# 稳定版打包脚本（2026-08-22 建立，替代手工拼包）
# 用法（在仓库根目录）:
#   Set-ExecutionPolicy -Scope Process Bypass -Force; .\tools\package-stable.ps1 -Version 9.21.1
#
# 本脚本自己构建稳定版 DLL（dotnet build -p:Stable=true）：
#   · 2026-10-02 起包里**不可能**再出现开发功能：战斗捕获（原 Ctrl+W）/ 全量单位清单导出 / 路线录制（原 Ctrl+E）/
#     真实轨迹录制（原 Ctrl+Y）/ 技能表同步（原 Ctrl+S）的文件与调用点已整块移出主线源码
#     （归档在分支 archive/dev-features-20261002），普通构建也不带；
#     -p:Stable=true 现在只剩一个作用——**不把这份 DLL 部署进游戏目录**（开发机的 mod 目录留着调试版）。
#     仍在主线的开发工具（路线录制 Ctrl+E / 真实轨迹录制 Ctrl+Y / 主线串链录制 Ctrl+F4 /
#     F4 性能录制）靠 csproj 里 `<ItemGroup Condition="'$(Stable)'=='true'">` 的 Compile Remove
#     整类排除，第 ⑨ 道自检再按类型名断言一遍（2026-11-29 追加 PerfRecorder）。
# 其余文件：加载器框架从游戏目录镜像（那是上游发过来的东西，仓库里没有）；
# NAudio 那 4 个 DLL 与 hrtf 数据从**仓库/本次构建输出**取（不再依赖游戏目录）；
# json/tsv/wav 数据文件从游戏目录取（清单从 csproj 的 None Include 派生）——本次构建会把它们
# 部署到游戏目录；2026-10-11 起招式表已从工程删除，包里只剩从游戏 pak 解出来的官方静态表。
#
# 产物: release\WkAccess-deploy-<Version>-stable.zip
# 结构（开箱即用，缺一不可）:
#   b1\Binaries\Win64\version.dll           加载器注入钩子（游戏更新可能清掉，必须随包）
#   b1\Binaries\Win64\Tolk.dll              语音引擎（同随包；Tolk 按进程目录搜索依赖）
#   b1\Binaries\Win64\nvdaControllerClient64.dll
#                                          读屏的桥——★ 2026-10-05 起**只随带 NVDA 这一份**。
#                                          保益（BoyCtrl-x64.dll）、争渡（ZDSRAPI_x64.dll）、
#                                          System Access（SAAPI64.dll）三份已整体移出发布包，
#                                          改由玩家按需自备（上游均未声明许可证；争渡官方也建议
#                                          第三方直接读它安装目录里那份；且保益那份实测在游戏
#                                          进程里崩过）。自备方法与取名规则见 licenses\来源说明.txt。
#                                          ★ 2026-11-29：换成 Tolk 2.0 的**整套**（用户拍板
#                                          「全套整个替换，一切以新 Tolk 为准」，随后又明确
#                                          「全盘接入这个 tolk」），上面"只带 NVDA"就此作废：
#                                          bin64 根现在随带 15 个文件（Tolk.dll + 12 个桥/引擎 DLL
#                                          + byctrl.conf + ZDSRAPI.ini + version.dll），清单仍从
#                                          csharp\WkAccess\runtime\ 现枚举，不手写。
#                                          Tolk.lib / Tolk.exp 在 runtime\ 里但**不下发**（C++ 链接期用）。
#                                          桥 DLL 必须落在 bin64 根：Tolk 按**纯文件名** LoadLibrary。
#   b1\Binaries\Win64\CSharpLoader\...      加载器框架（0Harmony/CSharpManager.bin/CSharpModBase.dll/Mono.Cecil x4/SharpDX x2）
#   b1\Binaries\Win64\CSharpLoader\b1cs.ini 玩家配置：Console=0（不弹黑窗口；仅控制台显示开关，不影响加载）
#   b1\Binaries\Win64\CSharpLoader\Mods\WkAccess\  mod 本体（DLL + 依赖 DLL + 数据文件 + hrtf + sounds\ 音效，
#                                          具体清单从 WkAccess.csproj 解析，不手写；不含玩家日志/坐标缓存/复查记录）
#   安装说明.txt / 更新日志.txt             来自 release\（打包前请先写好）
#   游戏键盘操作.txt / 模组键位操作.txt      玩家随时查键位用（★ 2026-12-13 起：拆成游戏侧 + 模组侧两份，
#                                          替代原来的单份「操作键位说明.txt」）；
#                                          同样来自 release\，脚本只保证"有、原样进、进得对"，
#                                          内容由玩家人工定稿，脚本不改一个字。
#   模组安装器.exe                          安装/更新 + 卸载一体的那个 exe（★ 2026-12-13 起随包，
#                                          替代原来的 卸载WkAccess-mod.exe）。源码在 tools\installer\，
#                                          本脚本第 ⓪-1 步**现场编译**，不拿现成 exe——保证玩家手里的
#                                          安装器跟 Program.cs 同源（旧卸载器那次的教训：游离在仓库外的
#                                          exe 名单漏了 ZDSRAPI_x64.dll，卸载后会在 bin64 根残留）。
#                                          玩家解压后只双击它：自己找游戏目录、自己搬文件、
#                                          要管理员权限时才弹 UAC（见 tools\installer\Program.cs 头注释）。
#   打赏.exe                                打赏小程序（★ 2026-12-11 起随包）。源码在 tools\donate\，
#                                          第 ⓪-2 步现场编译；两张收款码嵌在 exe 里，没有散图。
#                                          跟游戏无关，玩家想打赏就双击，不理它也不影响任何功能。
#   文件校验.txt                            本脚本按打包内容生成的 MD5 清单（完整性核对用）
#   licenses\                               第三方许可证 + 来源说明（2026-09-22 补）：
#                                           Tolk=LGPLv3、nvdaControllerClient=LGPLv2.1。
#                                           LGPL 随包分发二进制必须附许可证全文，放包根好找。
#
# 打完包自检（2026-09-21 加）：重新打开 zip 逐条目比大小 + MD5，再断言包里没有 5 个开发功能的类型名。
#   2026-09-28 加第三道：断言运行时数据文件一个不少（防"新加数据文件忘了补打包清单"）；
#   名单含 ypdh.wav 与 sounds\ 下随包的 wav（后者有才拷、才验）。
#   ★ 2026-10-04 重构：**清单不再手写**。随包的 mod 数据文件、依赖 DLL、bin64 挂钩、hrtf 数据源
#     一律现场从 WkAccess.csproj 解析出来（拷贝与自检用同一份派生结果），杜绝"csproj 加了、
#     脚本没加"这一类静默失效——此前已栽过两次：2026-09-28 漏 3 个 tsv/json（宝箱一览/稀罕材料/
#     过桥提示整组消失）、2026-10-02 漏 meditation-coords.bundled.json（打坐点概览退化成"不在这片区域"），
#     两次都是"开发机上文件一直在，本机永远测不出来"。要加文件只改 csproj 一处即可。
#   ★ 2026-10-04 同批：包根新增「操作键位说明.txt」（玩家提的：解压就能查键位，不必回群里问）。
#     脚本对它的规矩：release\ 下必须存在（缺了中止打包）、原样拷进包根、自检里断言在包里；
#     内容归玩家定稿，脚本不改一个字——玩家人工改完直接重新打包即可。
#   ★ 2026-12-13：那份拆成「游戏键盘操作.txt」+「模组键位操作.txt」（用户定稿，以后长期用这两份）。
#     规矩照旧：两份都必须在 release\ 下、原样进包、自检断言；旧的「操作键位说明.txt」不进包了
#     （文件保留在 release\，未删）。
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

# ⓪-1 构建模组安装器（★ 2026-12-13 起；替代 2026-10-04 加的卸载器）：包根那个"模组安装器.exe"
#      必须由 tools\installer\Program.cs 现场编译，不拿别处的现成 exe——历史上那个卸载器 exe
#      就是游离在仓库外的成品，名单里漏了 ZDSRAPI_x64.dll，玩家用完会残留一个 DLL（用户实机发现）。
#      现在源码进仓库、每次打包重编，不会再走散。旧的 tools\uninstaller\ 留作历史参考，不再随包发。
#      编译用 .NET Framework 自带的 csc，不依赖 dotnet SDK/NuGet（详见那个脚本的头注释）。
$instBuild = Join-Path $repo 'tools\installer\build-installer.ps1'
$instExe   = Join-Path $repo 'release\模组安装器.exe'
if (-not (Test-Path $instBuild)) { throw "找不到安装器编译脚本: $instBuild" }
& powershell -NoProfile -ExecutionPolicy Bypass -File $instBuild
if ($LASTEXITCODE -ne 0) { throw "安装器编译失败（exit code $LASTEXITCODE）" }
if (-not (Test-Path $instExe)) { throw "找不到安装器产物: $instExe" }

# ⓪-2 构建打赏小程序（★ 2026-12-11 加）：包根那个"打赏.exe"由 tools\donate\Program.cs 现场编译，
#      道理跟卸载器一样——包里那个 exe 必须跟源码同源，不拿别处的现成成品。
#      它把两张收款码嵌在 exe 里，发布不带散图。
$donateBuild = Join-Path $repo 'tools\donate\build-donate.ps1'
$donateExe   = Join-Path $repo 'release\打赏.exe'
if (-not (Test-Path $donateBuild)) { throw "找不到打赏小程序编译脚本: $donateBuild" }
& powershell -NoProfile -ExecutionPolicy Bypass -File $donateBuild
if ($LASTEXITCODE -ne 0) { throw "打赏小程序编译失败（exit code $LASTEXITCODE）" }
if (-not (Test-Path $donateExe)) { throw "找不到打赏小程序产物: $donateExe" }

$loaderDst = Join-Path $stage 'b1\Binaries\Win64\CSharpLoader'
$modDst    = Join-Path $loaderDst 'Mods\WkAccess'

Remove-Item -Recurse -Force $stage -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path $modDst | Out-Null

# ① bin64 根: 注入钩子 + 语音引擎 + 各读屏桥 + 两份读屏配置
#    （2026-10-05 起曾"只随带 NVDA 这一份读屏桥"，2026-11-29 换成 Tolk 2.0 整套后作废）
#    不写死文件名：枚举仓库 csharp\WkAccess\runtime\ 下的 *.dll / *.ini / *.conf
#    （csproj 的 CopyToModsFolder 目标写的就是这一份），源头随仓库走，不依赖游戏目录里还剩什么。
$runtimeDir = Join-Path $repo 'csharp\WkAccess\runtime'
if (-not (Test-Path $runtimeDir)) { throw "找不到运行时挂钩目录: $runtimeDir" }
$runtimeHooks = @(Get-ChildItem $runtimeDir -File | Where-Object { $_.Extension -in '.dll', '.ini', '.conf' } | Sort-Object Name)
if ($runtimeHooks.Count -eq 0) { throw "runtime\ 下一个 DLL 都没有（应有 version.dll + Tolk.dll + nvdaControllerClient64.dll）: $runtimeDir" }
New-Item -ItemType Directory -Force -Path "$stage\b1\Binaries\Win64" | Out-Null
Copy-Item $runtimeHooks.FullName "$stage\b1\Binaries\Win64" -Force
Write-Host "  [i] bin64 根随包: $($runtimeHooks.Name -join ', ')" -ForegroundColor DarkGray

# ② 加载器框架
#    ★ 2026-12-13 加前提检查：这一段是从**游戏目录**镜像上游的加载器，仓库里没有原件。
#      如果玩家（或我们自己测卸载）刚把 mod 从游戏目录里卸掉了，这里会以一个难看的
#      "Cannot find path ... 0Harmony.dll" 中止，而且那时候已经浪费了一次构建。
#      现在先一口气把 9 个文件点一遍，缺哪个直接说清楚该干什么。
$loader = Join-Path $bin64 'CSharpLoader'
$loaderFiles = @('0Harmony.dll', 'CSharpManager.bin', 'CSharpModBase.dll',
                 'Mono.Cecil.dll', 'Mono.Cecil.Mdb.dll', 'Mono.Cecil.Pdb.dll',
                 'Mono.Cecil.Rocks.dll', 'SharpDX.dll', 'SharpDX.XInput.dll')
$loaderMissing = @()
foreach ($n in $loaderFiles) { if (-not (Test-Path (Join-Path $loader $n))) { $loaderMissing += $n } }
if ($loaderMissing.Count -gt 0) {
    throw ("游戏目录里没有加载器框架（这些文件不在 " + $loader + "）：`n  " + ($loaderMissing -join "`n  ") +
           "`n打包脚本要从游戏目录镜像上游的加载器，仓库里没有原件。`n" +
           "  处理办法：把压缩包里的 b1 先装/解压进游戏目录（或跑一次 tools\installer 里编出来的安装器），再打包。")
}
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

# ④ mod 本体（DLL 取刚构建的稳定版；清单从 csproj 派生；剔除玩家数据: 日志/坐标缓存/复查记录）
$mod = Join-Path $loader 'Mods\WkAccess'

# ── ④.0 从 WkAccess.csproj 解析"必须随包的东西"（唯一权威来源，改文件只改 csproj）──────────
$projPath = Join-Path $repo 'csharp\WkAccess\WkAccess.csproj'
if (-not (Test-Path $projPath)) { throw "找不到工程文件: $projPath" }
$projDir = Split-Path -Parent $projPath
$csprojText = [System.IO.File]::ReadAllText($projPath, [System.Text.Encoding]::UTF8)

# ④.0-a mod 目录数据文件：<None Include="X"> 里非通配、非仓库外相对路径的那些
$dataFiles = New-Object System.Collections.ArrayList
foreach ($m in [regex]::Matches($csprojText, '<None\s+Include="([^"]+)"')) {
    $inc = $m.Groups[1].Value
    if ($inc -match '[*?]') { continue }     # sounds\*.wav 这类通配（玩家可选音效）单独处理
    if ($inc -match '^\.\.') { continue }    # HRTF 源在 tools\ 下，单独处理
    [void]$dataFiles.Add($inc)
}
if ($dataFiles.Count -eq 0) { throw "没能从 csproj 解析出任何数据文件（脚本与工程结构脱节了）: $projPath" }

# ④.0-b 依赖 DLL：csproj 的 CopyToModsFolder 里写死的 $(OutputPath)\xxx.dll
$depDlls = @()
foreach ($m in [regex]::Matches($csprojText, '\$\(OutputPath\)\\([A-Za-z0-9_.]+\.dll)')) {
    $n = $m.Groups[1].Value
    if ($depDlls -notcontains $n) { $depDlls += $n }
}
if ($depDlls.Count -eq 0) { throw "没能从 csproj 解析出依赖 DLL 清单（NAudio 那 4 个）: $projPath" }

# ④.0-c HRTF 数据源：csproj 里 <None Include="..\..\tools\...\*.wav" Link="hrtf\...">
$hrtfGlob = $null
foreach ($m in [regex]::Matches($csprojText, '<None\s+Include="((?:\.\.\\)+[^"]*\.wav)"')) { $hrtfGlob = $m.Groups[1].Value }
if (-not $hrtfGlob) { throw "没能从 csproj 解析出 HRTF 数据源（hrtf\ 那条 None Include）: $projPath" }
$hrtfSrcDir = Split-Path -Parent (Join-Path $projDir $hrtfGlob)
if (-not (Test-Path $hrtfSrcDir)) { throw "HRTF 数据源目录不存在: $hrtfSrcDir" }
$hrtfFiles = @(Get-ChildItem $hrtfSrcDir -File -Filter *.wav | Sort-Object Name)
if ($hrtfFiles.Count -eq 0) { throw "HRTF 数据源里没有 wav: $hrtfSrcDir" }

Copy-Item $stableDll "$modDst\WkAccess.dll" -Force

# ④-a 数据文件：从游戏目录取（清单派生自 csproj 的 None Include；2026-10-11 起招式表已删除，只剩官方静态表）
$missingSrc = New-Object System.Collections.ArrayList
foreach ($f in $dataFiles) {
    $src = Join-Path $mod $f
    if (-not (Test-Path $src)) { [void]$missingSrc.Add($f); continue }
    Copy-Item $src $modDst -Force
}
if ($missingSrc.Count -gt 0) {
    throw ("游戏目录里缺这些运行时数据文件（先构建一次让 csproj 把它们部署到游戏目录，再打包）：`n  " +
           ($missingSrc -join "`n  "))
}

# ④-b 依赖 DLL：从本次构建输出取（与 WkAccess.dll 同一批构建，不依赖游戏目录里那份是不是旧版）
$outDir = Join-Path $repo 'csharp\WkAccess\bin\Debug\net472'
foreach ($n in $depDlls) {
    $src = Join-Path $outDir $n
    if (-not (Test-Path $src)) { throw "构建输出里没有依赖 DLL: $src（csproj 的 PackageReference 改了？）" }
    Copy-Item $src $modDst -Force
}

# ④-c HRTF：从仓库数据源（与 csproj 同源）整份拷，数量留给自检核对
New-Item -ItemType Directory -Force -Path "$modDst\hrtf" | Out-Null
Copy-Item $hrtfFiles.FullName "$modDst\hrtf" -Force

Write-Host ("  [i] mod 目录随包: 依赖 DLL {0} 个 + 数据文件 {1} 个 + hrtf {2} 个" -f `
            $depDlls.Count, $dataFiles.Count, $hrtfFiles.Count) -ForegroundColor DarkGray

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

# ⑤.2 键位文档：游戏键盘操作.txt + 模组键位操作.txt（2026-12-13 用户定稿，长期用的就是这两份）
#      原来是单份「操作键位说明.txt」，本次拆成游戏侧/模组侧两份：
#        · 游戏键盘操作.txt —— 游戏自带的默认键位（设置 → 键盘与鼠标 那一页），外加模组占用的键
#        · 模组键位操作.txt —— 模组自己的全部键位（原「操作键位说明.txt」的内容，改名）
#      两份都由用户手工定稿，脚本**只做三件事**：
#      ① 必须都存在，缺一个直接中止（宁可打不出包，也不发一个没有键位表的包）；
#      ② 原样拷进包（不转码、不改行尾、不动内容）——注意它俩不进 git（release\ 整目录被忽略），
#        换机器打包要先把这两份放进 release\；
#      ③ 第 ⑨.5 步自检断言两份都在包里（并逐个条目比 MD5，第 ⑧ 步已覆盖）。
#      ★ 2026-12-13 起不再打包旧的「操作键位说明.txt」（文件本身留在 release\ 没动，只是不进包）。
$keydocs = @(
    (Join-Path $repo 'release\游戏键盘操作.txt'),
    (Join-Path $repo 'release\模组键位操作.txt')
)
foreach ($kd in $keydocs) {
    if (-not (Test-Path $kd)) { throw "找不到键位文档: $kd（放 release\ 下，打包前确认是玩家定稿的那份）" }
}
Copy-Item $keydocs $stage -Force

# ⑤.5 第三方许可证 + 来源说明（2026-09-22 补）：Tolk 是 LGPLv3、nvdaControllerClient 是
#     LGPLv2.1，随包分发二进制必须附许可证全文；放包根 licenses\，玩家解压就能看到。
#     不放 bin64（那是游戏目录，不塞杂文件）。源在 csharp\WkAccess\runtime\licenses\。
$licenses = Join-Path $repo 'csharp\WkAccess\runtime\licenses'
if (-not (Test-Path $licenses)) { throw "找不到许可证目录: $licenses（缺了它发布包不合规，不能打包）" }
Copy-Item $licenses $stage -Recurse

# ⑤.7 模组安装器（★ 2026-12-13 起；替代原来的卸载器）：第 ⓪-1 步刚编译出来的那个 exe，放包根。
#      玩家解压后只双击这一个：它自己找游戏目录（正版/破解版同一套判据）、自己搬 b1\ 里的文件，
#      同一窗口里还能卸载。要管理员权限时才弹 UAC（清单是 asInvoker）。
#      第 ⑨.5 步自检断言它在包里（第 ⑧ 步已逐个比过 MD5）。
Copy-Item $instExe $stage -Force

# ⑤.8 打赏小程序（★ 2026-12-11 起随包）：第 ⓪-2 步刚编译出来的那个 exe，放包根。
#      它是个独立小窗口，跟游戏无关，玩家想打赏就双击，不想理它放着也不影响任何功能。
Copy-Item $donateExe $stage -Force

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
    # 2026-10-15 追加 MainLineChainRecorder（主线串链录制，F4/Shift+F4，第一章「主线地图网」的采集工具）
    # 2026-11-29 追加 PerfRecorder（F4 性能录制，一秒一行 CSV；用户归为开发功能，稳定版不含）
    # 2026-12-11 追加 SummonKeeper（群殴模式 + 查询毛猴数量）与 InvisibleMonitor（隐身）——
    #            两者都是 v1.0.0 正式版不要的"花哨"功能，整份文件编译期排除。
    foreach ($forbidden in 'CaptureProbe', 'CaptureLog', 'UnitTableDump', 'RouteRecorder', 'TrailRecorder', 'SkillTableSyncer', 'MainLineChainRecorder', 'PerfRecorder', 'SummonKeeper', 'InvisibleMonitor') {
        if ($latin.Contains($forbidden)) { [void]$bad.Add("稳定包里混进了开发功能: $forbidden") }
    }

    # 2026-12-11（v1.0.0）加的一道：按**配置键**断言四样"花哨"功能真的没编进来。
    # 为什么还要查一遍（上面已经查了类型名）：秒怪没有独立类型，它的证据只有
    # `battle.oneHitKill` 这个键；这几条键也是玩家可见面的证据（配置键在 = 菜单条目在）。
    foreach ($forbidden in 'battle.oneHitKill', 'battle.invisible', 'battle.summonKeeper', 'battle.queryMonkeys') {
        if ($latin.Contains($forbidden)) { [void]$bad.Add("稳定包里还有已下线的开关: $forbidden") }
    }
}

if ($bad.Count -gt 0) {
    $bad | ForEach-Object { Write-Host "  [X] $_" -ForegroundColor Red }
    throw "打包自检失败（$($bad.Count) 项）"
}

# ⑨.5 自检三：必需的运行时文件一个都不能少（2026-09-28 加；2026-10-04 起名单从 csproj 派生）──
# 教训：chest-overview.tsv / rare-materials.tsv / bundled-narrow.json（09-28）、
# meditation-coords.bundled.json（10-02）都曾"csproj 加了、打包清单没加" → 发出去的包缺文件，
# 对应功能在玩家机器上静默失效（读不到文件不报错不闪退），而开发机文件齐全，本机永远测不出来。
# 现在这份名单与第 ④ 步拷贝用的是同一份派生结果（$dataFiles / $runtimeHooks / $hrtfFiles），
# 结构上不可能再对不上；真要漏只可能是 csproj 自己漏（那就该在 csproj 里补）。
$missingData = New-Object System.Collections.ArrayList
$za2 = [System.IO.Compression.ZipFile]::OpenRead($zip)
$present = @{}
foreach ($e in $za2.Entries) { $present[$e.FullName -replace '/', '\'] = $true }
$za2.Dispose()
foreach ($f in $dataFiles) {
    $rel = "b1\Binaries\Win64\CSharpLoader\Mods\WkAccess\$f"
    if (-not $present.ContainsKey($rel)) { $missingData += $f }
}
foreach ($rf in $runtimeHooks) {
    $rel = "b1\Binaries\Win64\$($rf.Name)"
    if (-not $present.ContainsKey($rel)) { $missingData += "bin64\$($rf.Name)" }
}
$hrtfInZip = @($present.Keys | Where-Object { $_ -like 'b1\Binaries\Win64\CSharpLoader\Mods\WkAccess\hrtf\*.wav' })
if ($hrtfInZip.Count -ne $hrtfFiles.Count) {
    $missingData += "hrtf\ 数量不对（包内 $($hrtfInZip.Count) / 数据源 $($hrtfFiles.Count)）"
}
# sounds\ 下随包的 wav 也要逐个验（列在 $soundFiles 里的就是打算发出去的，少一个就是漏）
foreach ($sf in $soundFiles) {
    $rel = "b1\Binaries\Win64\CSharpLoader\Mods\WkAccess\sounds\$($sf.Name)"
    if (-not $present.ContainsKey($rel)) { $missingData += "sounds\$($sf.Name)" }
}
# 第三方许可证（LGPL 随包分发必须附全文）与玩家配置
foreach ($lf in Get-ChildItem $licenses -File -Recurse) {
    $rel = 'licenses\' + $lf.FullName.Substring($licenses.Length + 1)
    if (-not $present.ContainsKey($rel)) { $missingData += $rel }
}
if (-not $present.ContainsKey('b1\Binaries\Win64\CSharpLoader\b1cs.ini')) { $missingData += 'CSharpLoader\b1cs.ini' }
# 包根文档：两份键位表（2026-12-13 起：游戏键盘操作 + 模组键位操作，替代旧的单份操作键位说明）
foreach ($kd in '游戏键盘操作.txt', '模组键位操作.txt') {
    if (-not $present.ContainsKey($kd)) { $missingData += "$kd（包根）" }
}
# 包根工具：模组安装器（★ 2026-12-13 起必须随包；它是玩家唯一的操作入口，
# 漏了它 = 玩家又得自己复制文件夹，等于这版白做）
if (-not $present.ContainsKey('模组安装器.exe')) { $missingData += '模组安装器.exe（包根）' }
# 包根工具：打赏小程序（★ 2026-12-11 起必须随包）
if (-not $present.ContainsKey('打赏.exe')) { $missingData += '打赏.exe（包根）' }
if ($missingData.Count -gt 0) {
    $missingData | ForEach-Object { Write-Host "  [X] 包内缺少运行时文件: $_（对应功能在玩家机器上会静默失效）" -ForegroundColor Red }
    throw "打包自检失败：缺 $($missingData.Count) 个运行时文件（见上方清单）"
}
if ($present.ContainsKey('b1\Binaries\Win64\CSharpLoader\Mods\WkAccess\WkAccess.log')) {
    Write-Host "  [!] 包内含 WkAccess.log（玩家日志不该随包发出，请检查 staging 来源）" -ForegroundColor DarkYellow
}

Remove-Item -Recurse -Force $stage -ErrorAction SilentlyContinue
$z = Get-Item $zip
Write-Host "打包完成: $($z.FullName)  $([math]::Round($z.Length/1KB,1)) KB" -ForegroundColor Green
Write-Host "  自检通过: 条目 $checked 个（逐个比对大小 + MD5）；无 CaptureProbe/CaptureLog/UnitTableDump/RouteRecorder/TrailRecorder/SkillTableSyncer/MainLineChainRecorder/PerfRecorder/SummonKeeper/InvisibleMonitor，也无 battle.oneHitKill / battle.invisible / battle.summonKeeper / battle.queryMonkeys 四个已下线的开关" -ForegroundColor Green
Write-Host "  DLL MD5 : $((Get-FileHash $stableDll -Algorithm MD5).Hash)" -ForegroundColor Green
foreach ($kd in $keydocs) {
    Write-Host "  包根文档: $([System.IO.Path]::GetFileName($kd))（MD5 $((Get-FileHash $kd -Algorithm MD5).Hash)）" -ForegroundColor Green
}
Write-Host "  包根工具: 模组安装器.exe（$((Get-Item $instExe).Length) 字节，MD5 $((Get-FileHash $instExe -Algorithm MD5).Hash)）" -ForegroundColor Green
Write-Host "  包根工具: 打赏.exe（$((Get-Item $donateExe).Length) 字节，MD5 $((Get-FileHash $donateExe -Algorithm MD5).Hash)）" -ForegroundColor Green
