@echo off
rem 一键构建 + 自动部署到游戏 mod 目录（构建后 csproj 自动复制到 GameDir\b1\...\Mods\WkAccess）
cd /d "%~dp0csharp"
powershell -NoProfile -ExecutionPolicy Bypass -File build.ps1
if %errorlevel% equ 0 (
    echo.
    echo [OK] 构建成功，已自动部署到游戏 mod 目录
) else (
    echo.
    echo [FAIL] 构建失败，见上方错误
)
pause
