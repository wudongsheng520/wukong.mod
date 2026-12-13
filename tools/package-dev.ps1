# 开发版打包脚本（2026-12-09 建，按 package-stable.ps1 的规矩来，只差三处）
# 用法（仓库根目录）:
#   .\tools\package-dev.ps1 -Version 26.12.9.3 -OutDir C:\Users\32477\Downloads            # 全量开发版
#   .\tools\package-dev.ps1 -Version 26.12.9.5 -OutDir C:\Users\32477\Downloads -DevPerf    # 仅性能录制
#
# 两档开发版（由 -DevPerf 决定，差别只在构建参数与自检名单）：
#   · 全量：不带任何 -p 开关 → 四个开发功能齐全（路线录制 Ctrl+E / 真实轨迹录制 Ctrl+Y /
#     主线串链 Ctrl+F4 / F4 性能录制 Shift+F4 清理）。
#   · 仅性能录制（-DevPerf ⇒ 构建带 -p:DevPerf=true）：先按稳定版那套把开发功能整体排除，
#     只把 F4 / Shift+F4 那一支放回来——用户 2026-12-09 口径「相较于稳定版，只多一个 f4 和 shift+f4，
#     其他的开发功能都不要放进去，包括串联工具」。
#     第 ⑨ 道自检也分两套名单：这一档断言 PerfRecorder/HardwareStats/NvGpu/AmdGpu 必须**在**，
#     RouteRecorder/TrailRecorder/MainLineChainRecorder/ImcDumpOnce/MapNamesDumpOnce 必须**不在**。
#
# 与稳定版（tools\package-stable.ps1）的差别，只有这三处，其余刻意保持一字不差：
#   ① 构建不是稳定版那一套（见上），并且会**部署进游戏目录**（就是"游戏在用的那一份"）；
#   ② 第 ⑨ 道自检按档位断言类型名（稳定版是断言那几个开发类型不在）；
#   ③ 产物名 `-dev.zip`，输出到 -OutDir（默认桌面）而不是 release\。
# 其余全一样：bin64 挂钩从 csharp\WkAccess\runtime\ 枚举、加载器框架从游戏目录镜像、
# mod 数据文件/依赖 DLL/hrtf 清单从 WkAccess.csproj 现场解析（不手写）、
# 排除玩家数据（日志 / WkConfig.json / game-coords.json / *.jsonl 录制 / 复查记录.txt）、
# 生成 文件校验.txt、压缩后逐条目比大小 + MD5。
# 注意: 本文件必须保存为带 BOM 的 UTF-8（PowerShell 5.1 对无 BOM 的 UTF-8 按 GBK 解码）。

param(
    [Parameter(Mandatory=$true)][string]$Version,
    [string]$OutDir = '',
    # 2026-12-09：开发版分两档——
    #   不加这个开关 = 全量开发版（路线录制 Ctrl+E / 轨迹录制 Ctrl+Y / 主线串链 Ctrl+F4 / F4 性能录制）；
    #   加了 = 「仅性能录制」那一档（构建时带 -p:DevPerf=true：先把稳定版那一整套排除照旧套上，
    #         再把 F4 / Shift+F4 相关的几处单独放回来；用户口径「只多一个 f4 和 shift+f4，串联工具也不要」）。
    [switch]$DevPerf
)
$ErrorActionPreference = 'Stop'

$repo = (Get-Location).Path
while (-not (Test-Path (Join-Path $repo 'GameDir')) -and (Split-Path -Parent $repo) -ne $repo) {
    $repo = Split-Path -Parent $repo
}
if (-not (Test-Path (Join-Path $repo 'GameDir'))) { throw "找不到仓库根: $repo" }
if (-not $OutDir) { $OutDir = [Environment]::GetFolderPath('Desktop') }
if (-not (Test-Path $OutDir)) { throw "输出目录不存在: $OutDir" }

$game  = Join-Path $repo 'GameDir'
$bin64 = Join-Path $game 'b1\Binaries\Win64'
$stage = Join-Path $env:TEMP "WkAccess-deploy-$Version-dev-stage"
$zip   = Join-Path (Resolve-Path $OutDir).Path "WkAccess-deploy-$Version-dev.zip"
if (-not (Test-Path $bin64)) { throw "游戏目录不可用: $bin64" }

# ⓪ 传送机制防回归闸门（与稳定版同一道）
$guard = Join-Path $repo 'tools\guard-teleport.ps1'
if (Test-Path $guard) {
    & powershell -NoProfile -ExecutionPolicy Bypass -File $guard
    if ($LASTEXITCODE -ne 0) { throw '传送机制防回归闸门未通过，打包中止' }
}

# ⓪-0 构建开发版 DLL（不带 Stable，会部署进游戏目录 = 变成"游戏在用的那一份"）
try { $dotnet = (Get-Command dotnet -ErrorAction Stop).Source }
catch {
    $userDotnet = Join-Path $env:USERPROFILE '.dotnet\dotnet.exe'
    if (Test-Path $userDotnet) { $dotnet = $userDotnet } else { throw '未找到 dotnet SDK' }
}
$proj    = Join-Path $repo 'csharp\WkAccess\WkAccess.csproj'
$outDllDir = Join-Path $repo 'csharp\WkAccess\bin\Debug\net472'
$devDll  = Join-Path $outDllDir 'WkAccess.dll'
$buildArgs = @('-c', 'Debug', '-v', 'minimal')
if ($DevPerf) {
    $buildArgs += '-p:DevPerf=true'
    $flavor    = '开发版·仅性能录制'
    $buildWhy  = '带 -p:DevPerf=true：稳定版那套排除照旧，只把 F4 / Shift+F4 放回来'
} else {
    $flavor    = '全量开发版'
    $buildWhy  = '没有 -p:Stable / -p:DevPerf，四个开发功能齐全'
}
Write-Host "[BUILD] $flavor DLL（$buildWhy，会部署进游戏目录）..." -ForegroundColor Yellow
& $dotnet build $proj @buildArgs
if ($LASTEXITCODE -ne 0) { throw "开发版构建失败（exit code $LASTEXITCODE）" }
if (-not (Test-Path $devDll)) { throw "找不到构建产物: $devDll" }
$dllVer = (Get-Item $devDll).VersionInfo.FileVersion
if ($dllVer -ne $Version) { throw "DLL 版本号是 $dllVer，与 -Version $Version 不符（先改 BuildInfo.ModVersion）" }

# ⓪-1 卸载器（与稳定版同一份源码现场编译）
$uninstBuild = Join-Path $repo 'tools\uninstaller\build-uninstaller.ps1'
$uninstExe   = Join-Path $repo 'release\卸载WkAccess-mod.exe'
& powershell -NoProfile -ExecutionPolicy Bypass -File $uninstBuild
if ($LASTEXITCODE -ne 0) { throw '卸载器编译失败' }

$loaderDst = Join-Path $stage 'b1\Binaries\Win64\CSharpLoader'
$modDst    = Join-Path $loaderDst 'Mods\WkAccess'
Remove-Item -Recurse -Force $stage -ErrorAction SilentlyContinue
New-Item -ItemType Directory -Force -Path $modDst | Out-Null

# ① bin64 根：注入钩子 + 语音引擎 + 各读屏桥（枚举 runtime\）
$runtimeDir = Join-Path $repo 'csharp\WkAccess\runtime'
$runtimeHooks = @(Get-ChildItem $runtimeDir -File | Where-Object { $_.Extension -in '.dll', '.ini', '.conf' } | Sort-Object Name)
if ($runtimeHooks.Count -eq 0) { throw "runtime\ 下一个挂钩文件都没有: $runtimeDir" }
New-Item -ItemType Directory -Force -Path "$stage\b1\Binaries\Win64" | Out-Null
Copy-Item $runtimeHooks.FullName "$stage\b1\Binaries\Win64" -Force

# ② 加载器框架（从游戏目录镜像）
$loader = Join-Path $bin64 'CSharpLoader'
Copy-Item "$loader\0Harmony.dll", "$loader\CSharpManager.bin", "$loader\CSharpModBase.dll", `
          "$loader\Mono.Cecil.dll", "$loader\Mono.Cecil.Mdb.dll", "$loader\Mono.Cecil.Pdb.dll", `
          "$loader\Mono.Cecil.Rocks.dll", "$loader\SharpDX.dll", "$loader\SharpDX.XInput.dll" $loaderDst

# ③ 玩家配置（与稳定版同一份）
@"
[Settings]
Develop=1
Console=0
EnableJit=1
"@ | Set-Content -Path "$loaderDst\b1cs.ini" -Encoding ASCII

# ④ 从 csproj 解析清单（与稳定版同一份解析逻辑）
$projPath = $proj
$projDir = Split-Path -Parent $projPath
$csprojText = [System.IO.File]::ReadAllText($projPath, [System.Text.Encoding]::UTF8)
$dataFiles = New-Object System.Collections.ArrayList
foreach ($m in [regex]::Matches($csprojText, '<None\s+Include="([^"]+)"')) {
    $inc = $m.Groups[1].Value
    if ($inc -match '[*?]') { continue }
    if ($inc -match '^\.\.') { continue }
    [void]$dataFiles.Add($inc)
}
if ($dataFiles.Count -eq 0) { throw "没能从 csproj 解析出数据文件" }
$depDlls = @()
foreach ($m in [regex]::Matches($csprojText, '\$\(OutputPath\)\\([A-Za-z0-9_.]+\.dll)')) {
    $n = $m.Groups[1].Value
    if ($depDlls -notcontains $n) { $depDlls += $n }
}
if ($depDlls.Count -eq 0) { throw "没能从 csproj 解析出依赖 DLL 清单" }
$hrtfGlob = $null
foreach ($m in [regex]::Matches($csprojText, '<None\s+Include="((?:\.\.\\)+[^"]*\.wav)"')) { $hrtfGlob = $m.Groups[1].Value }
if (-not $hrtfGlob) { throw "没能从 csproj 解析出 HRTF 数据源" }
$hrtfSrcDir = Split-Path -Parent (Join-Path $projDir $hrtfGlob)
$hrtfFiles = @(Get-ChildItem $hrtfSrcDir -File -Filter *.wav | Sort-Object Name)
if ($hrtfFiles.Count -eq 0) { throw "HRTF 数据源里没有 wav: $hrtfSrcDir" }

$mod = Join-Path $loader 'Mods\WkAccess'
Copy-Item $devDll "$modDst\WkAccess.dll" -Force
$missingSrc = New-Object System.Collections.ArrayList
foreach ($f in $dataFiles) {
    $src = Join-Path $mod $f
    if (-not (Test-Path $src)) { [void]$missingSrc.Add($f); continue }
    Copy-Item $src $modDst -Force
}
if ($missingSrc.Count -gt 0) { throw ("游戏目录缺这些数据文件（先构建一次再打包）：`n  " + ($missingSrc -join "`n  ")) }
foreach ($n in $depDlls) {
    $src = Join-Path $outDllDir $n
    if (-not (Test-Path $src)) { throw "构建输出里没有依赖 DLL: $src" }
    Copy-Item $src $modDst -Force
}
New-Item -ItemType Directory -Force -Path "$modDst\hrtf" | Out-Null
Copy-Item $hrtfFiles.FullName "$modDst\hrtf" -Force

$soundFiles = @()
$soundsSrc = Join-Path $mod 'sounds'
if (Test-Path $soundsSrc) { $soundFiles = @(Get-ChildItem $soundsSrc -File -Filter *.wav) }
if ($soundFiles.Count -gt 0) {
    New-Item -ItemType Directory -Force -Path "$modDst\sounds" | Out-Null
    Copy-Item $soundFiles.FullName "$modDst\sounds"
}

# ⑤ 玩家文档 + 键位表（两份键位表原样拷，一个字节不改；★ 2026-12-13 起替代旧的操作键位说明.txt）
Copy-Item (Join-Path $repo 'release\安装说明.txt'), (Join-Path $repo 'release\更新日志.txt') $stage
$keydocs = @(
    (Join-Path $repo 'release\游戏键盘操作.txt'),
    (Join-Path $repo 'release\模组键位操作.txt')
)
foreach ($kd in $keydocs) {
    if (-not (Test-Path $kd)) { throw "找不到键位文档: $kd（放 release\ 下，打包前确认是玩家定稿的那份）" }
}
Copy-Item $keydocs $stage -Force

# ⑤.5 许可证
Copy-Item (Join-Path $repo 'csharp\WkAccess\runtime\licenses') $stage -Recurse

# ⑤.7 卸载器
Copy-Item $uninstExe $stage -Force

# ⑥ 文件校验清单
$staged = Get-ChildItem $stage -Recurse -File | Sort-Object FullName
$note = if ($DevPerf) {
    '除稳定版全部内容外，只多 F4（性能录制开/关）与 Shift+F4（清理性能记录）；不含路线录制/轨迹录制/主线串链'
} else {
    '含路线录制 Ctrl+E / 真实轨迹录制 Ctrl+Y / 主线串链录制 Ctrl+F4 / F4 性能录制'
}
$manifest = @(
    "WkAccess $Version $flavor 文件校验清单（MD5）",
    "生成时间: $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss')",
    "文件数  : $($staged.Count)",
    "说明    : $note",
    ""
)
foreach ($f in $staged) {
    $rel = $f.FullName.Substring($stage.Length + 1)
    $manifest += ("{0}  {1}  {2}" -f (Get-FileHash $f.FullName -Algorithm MD5).Hash, $f.Length, $rel)
}
Set-Content -Path "$stage\文件校验.txt" -Value $manifest -Encoding UTF8

# ⑦ 压缩
Remove-Item $zip -ErrorAction SilentlyContinue
Compress-Archive -Path "$stage\*" -DestinationPath $zip

# ⑧ 自检一：逐条目重开 zip 比大小 + MD5
Add-Type -AssemblyName System.IO.Compression.FileSystem
$za = [System.IO.Compression.ZipFile]::OpenRead($zip)
$bad = New-Object System.Collections.ArrayList
$checked = 0
$dllBytes = $null
foreach ($e in $za.Entries) {
    if ($e.Length -eq 0) { continue }
    $rel = $e.FullName -replace '/', '\'
    $src = Join-Path $stage $rel
    if (-not (Test-Path $src)) { [void]$bad.Add("缺源文件: $rel"); continue }
    $ms = New-Object System.IO.MemoryStream
    $es = $e.Open(); $es.CopyTo($ms); $es.Close()
    $bytes = $ms.ToArray(); $ms.Dispose()
    if ($bytes.Length -ne (Get-Item $src).Length) { [void]$bad.Add("大小不一致: $rel") }
    $h1 = [BitConverter]::ToString([System.Security.Cryptography.MD5]::Create().ComputeHash($bytes)) -replace '-', ''
    if ($h1 -ne (Get-FileHash $src -Algorithm MD5).Hash) { [void]$bad.Add("MD5 不一致: $rel") }
    if ($rel -like '*Mods\WkAccess\WkAccess.dll') { $dllBytes = $bytes }
    $checked++
}
$za.Dispose()
if ($checked -ne ($staged.Count + 1)) { [void]$bad.Add("条目数不对: zip=$checked staging=$($staged.Count + 1)") }

# ⑨ 自检二（与稳定版相反）：四个开发功能类型**必须**在包里
if ($null -eq $dllBytes) { [void]$bad.Add('zip 里没有 WkAccess.dll') }
else {
    $latin = [System.Text.Encoding]::GetEncoding(28591).GetString($dllBytes)
    $expectTypes = if ($DevPerf) { @('PerfRecorder', 'HardwareStats', 'NvGpu', 'AmdGpu') }
                   else { @('RouteRecorder', 'TrailRecorder', 'MainLineChainRecorder', 'PerfRecorder') }
    foreach ($need in $expectTypes) {
        if (-not $latin.Contains($need)) { [void]$bad.Add("这一档少了必备的类型: $need") }
    }
    $forbidTypes = if ($DevPerf) { @('RouteRecorder', 'TrailRecorder', 'MainLineChainRecorder', 'ImcDumpOnce', 'MapNamesDumpOnce') }
                   else { @() }
    foreach ($no in $forbidTypes) {
        if ($latin.Contains($no)) { [void]$bad.Add("这一档不该有的开发功能: $no") }
    }
}

# ⑨.5 自检三：运行时文件一个不少 + 不许混进玩家数据
$za2 = [System.IO.Compression.ZipFile]::OpenRead($zip)
$present = @{}
foreach ($e in $za2.Entries) { $present[$e.FullName -replace '/', '\'] = $true }
$za2.Dispose()
$missingData = New-Object System.Collections.ArrayList
foreach ($f in $dataFiles) {
    $rel = "b1\Binaries\Win64\CSharpLoader\Mods\WkAccess\$f"
    if (-not $present.ContainsKey($rel)) { $missingData += $f }
}
foreach ($rf in $runtimeHooks) {
    $rel = "b1\Binaries\Win64\$($rf.Name)"
    if (-not $present.ContainsKey($rel)) { $missingData += "bin64\$($rf.Name)" }
}
$hrtfInZip = @($present.Keys | Where-Object { $_ -like 'b1\Binaries\Win64\CSharpLoader\Mods\WkAccess\hrtf\*.wav' })
if ($hrtfInZip.Count -ne $hrtfFiles.Count) { $missingData += "hrtf 数量不对（$($hrtfInZip.Count)/$($hrtfFiles.Count)）" }
foreach ($sf in $soundFiles) {
    $rel = "b1\Binaries\Win64\CSharpLoader\Mods\WkAccess\sounds\$($sf.Name)"
    if (-not $present.ContainsKey($rel)) { $missingData += "sounds\$($sf.Name)" }
}
foreach ($lf in Get-ChildItem (Join-Path $repo 'csharp\WkAccess\runtime\licenses') -File -Recurse) {
    $rel = 'licenses\' + $lf.FullName.Substring((Join-Path $repo 'csharp\WkAccess\runtime\licenses').Length + 1)
    if (-not $present.ContainsKey($rel)) { $missingData += $rel }
}
if (-not $present.ContainsKey('b1\Binaries\Win64\CSharpLoader\b1cs.ini')) { $missingData += 'CSharpLoader\b1cs.ini' }
foreach ($kd in '游戏键盘操作.txt', '模组键位操作.txt') {
    if (-not $present.ContainsKey($kd)) { $missingData += "$kd（包根）" }
}
if (-not $present.ContainsKey('卸载WkAccess-mod.exe')) { $missingData += '卸载WkAccess-mod.exe（包根）' }
if ($missingData.Count -gt 0) {
    $missingData | ForEach-Object { Write-Host "  [X] 包内缺少: $_" -ForegroundColor Red }
    throw "自检失败：缺 $($missingData.Count) 个文件"
}
$forbiddenData = @($present.Keys | Where-Object { $_ -like '*.log' -or $_ -like '*.log.*' -or $_ -like '*.jsonl' -or
                                                 $_ -like '*WkConfig.json' -or $_ -like '*game-coords.json' -or $_ -like '*复查记录*' -or $_ -like '*.perf-*.csv' })
if ($forbiddenData.Count -gt 0) {
    $forbiddenData | ForEach-Object { Write-Host "  [X] 包里混进了玩家数据: $_" -ForegroundColor Red }
    throw "自检失败：包内有 $($forbiddenData.Count) 个玩家数据文件"
}

Remove-Item -Recurse -Force $stage -ErrorAction SilentlyContinue
$z = Get-Item $zip
Write-Host "$flavor 打包完成: $($z.FullName)  $([math]::Round($z.Length/1KB,1)) KB" -ForegroundColor Green
Write-Host "  自检通过: 条目 $checked 个（逐个比大小 + MD5）；类型核对: 有 $($expectTypes -join '/')；无 $($forbidTypes -join '/')" -ForegroundColor Green
Write-Host "  DLL 版本: $dllVer   MD5: $((Get-FileHash $devDll -Algorithm MD5).Hash)" -ForegroundColor Green
foreach ($kd in $keydocs) {
    Write-Host "  包根文档: $([System.IO.Path]::GetFileName($kd))（MD5 $((Get-FileHash $kd -Algorithm MD5).Hash)）" -ForegroundColor Green
}
