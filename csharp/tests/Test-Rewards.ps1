#requires -Version 7.0
[CmdletBinding()]
param(
    [string]$GameRefs = "$PSScriptRoot/../B1CSharpLoader/GameDll",
    [string]$Rows = "$PSScriptRoot/reward-drops.tsv",
    [Parameter(Mandatory)][string]$GameBinary,
    [string]$Mod = "$PSScriptRoot/../WkAccess/bin/Release/net472",
    [string]$Loader = "$PSScriptRoot/../WkAccess/bin/Release/net472"
)
$ErrorActionPreference = 'Stop'
$refs = (Resolve-Path $GameRefs).ProviderPath
$bin = (Resolve-Path $Mod).ProviderPath
$loaderDir = (Resolve-Path $Loader).ProviderPath
$stage = Join-Path $PSScriptRoot 'obj/loot'
[void][IO.Directory]::CreateDirectory($stage)
$exe = Join-Path $stage 'RewardTest.exe'
& "$env:WINDIR/Microsoft.NET/Framework64/v4.0.30319/csc.exe" /nologo /platform:x64 /warnaserror+ "/out:$exe" "/r:$bin/WkAccess.dll" "/r:$loaderDir/0Harmony.dll" "/r:$refs/Protobuf.RunTime.dll" "/r:$refs/Google.Protobuf.dll" "$PSScriptRoot\RewardTest.cs"
if ($LASTEXITCODE) { throw 'Test compilation failed' }
& $exe $refs $loaderDir $bin (Resolve-Path $Rows).ProviderPath (Resolve-Path $GameBinary).ProviderPath
if ($LASTEXITCODE) { throw "Test failure $LASTEXITCODE" }
