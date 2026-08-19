# ─────────────────────────────────────────────────────────────
# check_env.ps1
# WkAccess mod —— 重装电脑后开发环境自检脚本
# 用法（在 wukong.mod 仓库根目录）：
#     powershell -ExecutionPolicy Bypass -File tools\check_env.ps1
# 输出：逐项 [OK]/[MISS]，MISS 的给修复提示。配套中文步骤见根目录《重装恢复指南.md》
# ─────────────────────────────────────────────────────────────
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
$repo = Split-Path -Parent $PSScriptRoot
$script:issues = 0

function Report($ok, $name, $detail) {
    if ($ok) { Write-Host ('[OK]   ' + $name + '  |  ' + $detail) -ForegroundColor Green }
    else {
        Write-Host ('[MISS] ' + $name + '  |  ' + $detail) -ForegroundColor Red
        $script:issues++
    }
}

Write-Host '=== WkAccess dev env check ===' -ForegroundColor Cyan
Write-Host ('Repo: ' + $repo)
Write-Host ''

# 1. git
$git = Get-Command git -ErrorAction SilentlyContinue
if ($null -ne $git) { Report $true 'Git installed' $git.Source }
else { Report $false 'Git installed' 'not found - install Git, then re-login your GitHub account' }

# 2. dotnet SDK
$dotver = $null
if (Get-Command dotnet -ErrorAction SilentlyContinue) { $dotver = (dotnet --version 2>$null | Select-Object -First 1) }
elseif (Test-Path "$env:USERPROFILE\.dotnet\dotnet.exe") { $dotver = (& "$env:USERPROFILE\.dotnet\dotnet.exe" --version 2>$null | Select-Object -First 1) }
elseif (Test-Path 'C:\Program Files\dotnet\dotnet.exe') { $dotver = (& 'C:\Program Files\dotnet\dotnet.exe' --version 2>$null | Select-Object -First 1) }
if ($null -ne $dotver) { Report $true 'dotnet SDK' ('version ' + $dotver) }
else { Report $false 'dotnet SDK' 'not found - install .NET SDK (build targets net472)' }

# 3. Env var B1_DIRECTORY (game folder)
$b1 = [Environment]::GetEnvironmentVariable('B1_DIRECTORY', 'User')
if ([string]::IsNullOrEmpty($b1)) { $b1 = [Environment]::GetEnvironmentVariable('B1_DIRECTORY', 'Machine') }
if ([string]::IsNullOrEmpty($b1)) {
    Report $false 'Env B1_DIRECTORY' 'not set - open a NEW powershell and run:  setx B1_DIRECTORY D:\Steam\steamapps\common\BlackMythWukong  (use YOUR game folder path)'
} elseif (-not (Test-Path $b1)) {
    Report $false 'Env B1_DIRECTORY' ('set to ' + $b1 + ' but that folder does not exist - fix the value')
} else {
    Report $true 'Env B1_DIRECTORY' $b1
}

# 4. Game installed (real exe)
$gameExe = $null
if (-not [string]::IsNullOrEmpty($b1) -and (Test-Path $b1)) {
    $p = Join-Path $b1 'b1\Binaries\Win64\b1-Win64-Shipping.exe'
    if (Test-Path $p) { $gameExe = $p }
}
if ($null -ne $gameExe) { Report $true 'Game installed (b1-Win64-Shipping.exe)' $gameExe }
else { Report $false 'Game installed (b1-Win64-Shipping.exe)' 'not found under B1_DIRECTORY - install/re-download the game from your Steam library, then re-check' }

# 5. GameDll references (needed to compile)
$gamedll = Join-Path $repo 'csharp\B1CSharpLoader\GameDll\b1.Native.dll'
if (Test-Path $gamedll) { Report $true 'GameDll refs (csharp\B1CSharpLoader\GameDll)' 'present' }
else { Report $false 'GameDll refs (csharp\B1CSharpLoader\GameDll)' 'MISSING - make this folder: copy from dev-zip / your U-disk backup, or re-extract via tools\extract_gamedll.py (see docs\b1GameDLL-doc\GameDll提取与构建环境.md)' }

# 6. Mod deployed into game dir (needed to RUN, not to compile)
$deployed = $null
if (-not [string]::IsNullOrEmpty($b1) -and (Test-Path $b1)) {
    $d = Join-Path $b1 'b1\Binaries\Win64\CSharpLoader\Mods\WkAccess\WkAccess.dll'
    if (Test-Path $d) { $deployed = $d }
}
if ($null -ne $deployed) { Report $true 'Mod deployed to game dir' $deployed }
else { Report $false 'Mod deployed to game dir' 'not deployed; build then copy, or unzip the package and copy its b1 folder into the game folder' }

Write-Host ''
if ($script:issues -eq 0) { Write-Host 'ALL OK - development environment is ready.' -ForegroundColor Green }
else { Write-Host ($script:issues.ToString() + ' item(s) need attention. Follow 重装恢复指南.md (repo root) for steps.') -ForegroundColor Yellow }
