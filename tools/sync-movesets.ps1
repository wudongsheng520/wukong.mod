# 把游戏目录里 mod 实时更新的内置招式表同步回仓库（提交 git 前运行一次）。
# 用法: pwsh -File tools\sync-movesets.ps1   （仓库根目录下执行）
$scriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$repoRoot = Resolve-Path (Join-Path $scriptDir '..')
$src = Join-Path $repoRoot 'GameDir\b1\Binaries\Win64\CSharpLoader\Mods\WkAccess\attack-movesets.bundled.json'
$dst = Join-Path $repoRoot 'csharp\WkAccess\attack-movesets.bundled.json'
if (-not (Test-Path $src)) { Write-Host "未找到游戏目录招式表: $src"; exit 1 }
$srcText = Get-Content $src -Encoding UTF8 -Raw
if (Test-Path $dst) {
    $dstText = Get-Content $dst -Encoding UTF8 -Raw
    if ($srcText.Trim() -eq $dstText.Trim()) { Write-Host '招式表无变化，无需同步'; exit 0 }
}
[System.IO.File]::WriteAllText($dst, $srcText, (New-Object System.Text.UTF8Encoding($false)))
Write-Host "已同步招式表 → $dst"
