# C# Mod 构建脚本 (CSharpMods)
# 要求：.NET 8+ SDK (dotnet)
# 用法：双击或在终端中运行

$ErrorActionPreference = "Stop"
Push-Location $PSScriptRoot

# 检查 dotnet SDK（PATH 找不到时回退用户目录安装，如 %USERPROFILE%\.dotnet）
try {
    $dotnet = Get-Command dotnet -ErrorAction Stop
} catch {
    $userDotnet = Join-Path $env:USERPROFILE ".dotnet\dotnet.exe"
    if (Test-Path $userDotnet) {
        $dotnet = Get-Item $userDotnet
        Write-Host "[INFO] 使用用户目录 dotnet: $($dotnet.FullName)" -ForegroundColor Cyan
    } else {
        Write-Host "[ERROR] 未找到 dotnet SDK。请安装 .NET 8+ SDK:" -ForegroundColor Red
        Write-Host "        https://dotnet.microsoft.com/download"
        Pop-Location
        exit 1
    }
}

Write-Host "[INFO] dotnet SDK: $(& $dotnet --version)" -ForegroundColor Cyan

# ── 传送机制防回归闸门（2026-10-01，见 tools\guard-teleport.ps1）──
# 09-30 那套「按住落点 / 清下落速度」已按用户要求整体回退到 09-29「补踢 3 次」版（提交 2bc8186）；
# 这里在编译前扫一遍源码，命中即中止构建，防止以后被脚本/合并/误操作又带回 Mod 里。
$guard = Join-Path (Split-Path -Parent $PSScriptRoot) 'tools\guard-teleport.ps1'
if (Test-Path $guard) {
    & powershell -NoProfile -ExecutionPolicy Bypass -File $guard
    if ($LASTEXITCODE -ne 0) {
        Write-Host "[FAIL] 传送机制防回归闸门未通过，构建已中止（原因见上方 [GUARD] 输出）" -ForegroundColor Red
        Pop-Location
        exit 1
    }
}

# 编译解决方案（包含 WkAccess 等所有 C# Mod 项目）
Write-Host "[BUILD] dotnet build CSharpMods.sln ..." -ForegroundColor Yellow
& $dotnet build CSharpMods.sln

if ($LASTEXITCODE -eq 0) {
    Write-Host "[DONE] 编译成功" -ForegroundColor Green
} else {
    Write-Host "[FAIL] 编译失败 (exit code: $LASTEXITCODE)" -ForegroundColor Red
}

Pop-Location
exit $LASTEXITCODE
