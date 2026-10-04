# 编译卸载器（2026-10-04 建立；26.10.4.3 起随稳定版压缩包一起发）
#
# 用法（在仓库任意位置）:
#   powershell -NoProfile -ExecutionPolicy Bypass -File .\tools\uninstaller\build-uninstaller.ps1
# 可选参数:
#   -OutFile <路径>   默认写 release\卸载WkAccess-mod.exe
#
# 为什么单独一个脚本、而不是塞进 package-stable.ps1：
#   package-stable.ps1 只管"把已经存在的东西装进包"，编译这件事归各自源码目录。
#   打包脚本会调用本脚本（第 ⑤.7 步），所以玩家拿到的 exe 一定跟 Program.cs 同源，
#   不会出现"源码改了、包里还是旧 exe"。
#
# 工具链：
#   · 用 .NET Framework 自带的 csc（%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe），
#     不需要 dotnet SDK、不需要 NuGet、不需要联网；
#   · Program.cs 是**无 BOM 的 UTF-8**且含中文字面量 → 必须带 /codepage:65001，
#     否则弹窗全变乱码（csc 默认按系统 ANSI 代码页读源码）；
#   · csc（非 Roslyn）只支持 C# 5：Program.cs 里不许用字符串插值、?.、表达式体成员等新语法；
#   · 产物是 net4.x 单文件 WinForms exe（约 10KB，无 .config、无额外依赖）。
#
# 产物核对：脚本自己打印大小 + MD5，打包脚本再按包内清单逐个比一次。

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
if (-not (Test-Path $src)) { throw "找不到卸载器源码: $src" }

if (-not $OutFile) { $OutFile = Join-Path $repo 'release\卸载WkAccess-mod.exe' }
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
    ('/out:' + $OutFile),
    $src
)
& $csc $cscArgs
if ($LASTEXITCODE -ne 0) { throw "卸载器编译失败（csc exit code $LASTEXITCODE）" }
if (-not (Test-Path $OutFile)) { throw "编译没报错但没产物: $OutFile" }

$exe = Get-Item $OutFile
$md5 = (Get-FileHash $OutFile -Algorithm MD5).Hash
Write-Host ("  [i] 卸载器编译完成: {0}  {1} 字节  MD5 {2}" -f $exe.Name, $exe.Length, $md5) -ForegroundColor DarkGray
