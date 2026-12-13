# 编译模组安装器（2026-12-13 建立；v1.5.0 起随正式版压缩包一起发）
#
# 用法（在仓库任意位置）:
#   powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\installer\build-installer.ps1
# 可选参数:
#   -OutFile <路径>   默认写 release\模组安装器.exe
#
# 它替代了旧的「卸载WkAccess-mod.exe」：一个 exe 同时管安装/更新与卸载，
# 玩家解压后只双击这一个（2026-12-13 用户需求）。旧卸载器的源码仍留在 tools\uninstaller\，
# 只作历史参考，不再随包发。
#
# 工具链与卸载器/打赏小程序完全一样（见 tools\uninstaller\build-uninstaller.ps1 的注释）：
#   · 用 .NET Framework 自带的 csc，不需要 dotnet SDK / NuGet / 联网；
#   · Program.cs 是**无 BOM 的 UTF-8**且有中文字面量 → 必须 /codepage:65001，
#     否则窗口和提示框全变乱码；
#   · csc（非 Roslyn）只支持 C# 5，源码里不许用字符串插值、?.、nameof 之类新语法；
#   · 产物是 net4.x 单文件 WinForms exe（几十 KB，无 .config、无额外依赖）。
#
# 产物的三个自测通道（打包前人工跑，见本文件末尾的提示）：
#   --probe=<文件>                         只找游戏目录，把找到的路径写进那个文件
#   --action=install  --game=<目录> --quiet 静默安装到指定目录（退出码 0/1）
#   --action=uninstall --game=<目录> --quiet 静默卸载（退出码 0/1）

param(
    [string]$OutFile
)
$ErrorActionPreference = 'Stop'

# 仓库根定位：从脚本所在目录向上找（含 GameDir 软链接的即仓库根）
$repo = $PSScriptRoot
while (-not (Test-Path (Join-Path $repo 'GameDir')) -and (Split-Path -Parent $repo) -ne $repo) {
    $repo = Split-Path -Parent $repo
}
if (-not (Test-Path (Join-Path $repo 'GameDir'))) { throw "找不到仓库根（应包含 GameDir 软链接）: $repo" }

$src = Join-Path $PSScriptRoot 'Program.cs'
if (-not (Test-Path $src)) { throw "找不到安装器源码: $src" }

if (-not $OutFile) { $OutFile = Join-Path $repo 'release\模组安装器.exe' }
$outDir = Split-Path -Parent $OutFile
if (-not (Test-Path $outDir)) { New-Item -ItemType Directory -Force -Path $outDir | Out-Null }

$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) {
    $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
if (-not (Test-Path $csc)) { throw "找不到 .NET Framework 自带的 csc.exe（%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\）" }

if (Test-Path $OutFile) {
    try { Remove-Item $OutFile -Force }
    catch { throw "旧 exe 删不掉（正开着？先关掉再编译）: $OutFile" }
}

# 清单参数的路径先算好再塞进数组：@() 里直接写 `'字符串' + (Join-Path ...)` 会被拆成两个元素
# （2026-12-13 踩过：csc 报 CS2005「/win32manifest: 选项缺少文件规范」）。
$manifestArg = '/win32manifest:' + (Join-Path $PSScriptRoot 'app.manifest')

$cscArgs = @(
    '/nologo',
    '/target:winexe',
    '/platform:anycpu',
    '/optimize+',
    '/codepage:65001',                 # 源码是无 BOM UTF-8，靠这个参数读中文
    '/r:System.dll',
    '/r:System.Core.dll',
    '/r:System.Drawing.dll',
    '/r:System.Windows.Forms.dll',
    $manifestArg,
    ('/out:' + $OutFile),
    $src
)
& $csc $cscArgs
if ($LASTEXITCODE -ne 0) { throw "安装器编译失败（csc exit code $LASTEXITCODE）" }
if (-not (Test-Path $OutFile)) { throw "编译没报错但没产物: $OutFile" }

$exe = Get-Item $OutFile
$md5 = (Get-FileHash $OutFile -Algorithm MD5).Hash
Write-Host ("  [i] 安装器编译完成: {0}  {1} 字节  MD5 {2}" -f $exe.Name, $exe.Length, $md5) -ForegroundColor DarkGray
Write-Host "  [i] 自测通道: --probe=<文件> | --action=install|uninstall --game=<目录> --quiet" -ForegroundColor DarkGray
