# 编译打赏小程序（2026-12-11 建立）
#
# 用法（在仓库任意位置）:
#   powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\donate\build-donate.ps1
# 可选参数:
#   -OutFile <路径>   默认写 release\打赏.exe
#
# 工具链与卸载器完全一样（见 tools\uninstaller\build-uninstaller.ps1 的注释）：
#   · 用 .NET Framework 自带的 csc，不需要 dotnet SDK / NuGet / 联网；
#   · Program.cs 是**无 BOM 的 UTF-8**且有中文字面量 → 必须 /codepage:65001；
#   · csc（非 Roslyn）只支持 C# 5，源码里不许用字符串插值、?. 之类新语法；
#   · 两张收款码用 /resource 编进 exe，发布只有单个 exe，没有散图。
#
# 换收款码：直接覆盖同目录的 wechat.jpg / alipay.jpg（整张海报，别自己裁），再跑一遍本脚本。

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
if (-not (Test-Path $src)) { throw "找不到源码: $src" }
foreach ($img in 'wechat.jpg', 'alipay.jpg') {
    $p = Join-Path $PSScriptRoot $img
    if (-not (Test-Path $p)) { throw "找不到收款码图: $p" }
}

if (-not $OutFile) { $OutFile = Join-Path $repo 'release\打赏.exe' }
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
    ('/resource:' + (Join-Path $PSScriptRoot 'wechat.jpg') + ',WkDonate.wechat.jpg'),
    ('/resource:' + (Join-Path $PSScriptRoot 'alipay.jpg') + ',WkDonate.alipay.jpg'),
    ('/out:' + $OutFile),
    $src
)
& $csc $cscArgs
if ($LASTEXITCODE -ne 0) { throw "打赏小程序编译失败（csc exit code $LASTEXITCODE）" }
if (-not (Test-Path $OutFile)) { throw "编译没报错但没产物: $OutFile" }

$exe = Get-Item $OutFile
$md5 = (Get-FileHash $OutFile -Algorithm MD5).Hash
Write-Host ("  [i] 打赏小程序编译完成: {0}  {1} 字节  MD5 {2}" -f $exe.Name, $exe.Length, $md5) -ForegroundColor DarkGray
