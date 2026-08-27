$ErrorActionPreference = 'Continue'
$log = 'E:\mod\wukong.mod\tools\fix-dotnet-path-log.txt'
function Log($s) { [System.IO.File]::AppendAllText($log, $s + "`r`n") }
[System.IO.File]::WriteAllText($log, "=== run at " + (Get-Date -Format 'HH:mm:ss') + " ===`r`n")
$target = 'E:\dotnet10'
Log("target=[$target]")
$sys = [Environment]::GetEnvironmentVariable('Path', 'Machine')
Log("sysLen=$($sys.Length)")
Log("sysHead=[$($sys.Substring(0, [Math]::Min(50, $sys.Length)))]")
$backup = Join-Path $env:USERPROFILE '.dotnet-path-backup.txt'
[System.IO.File]::WriteAllText($backup, $sys)
Log("backup=$backup")
$entries = @($sys -split ';' | Where-Object { $_ -ne '' })
Log("entryCount=$($entries.Count)")
$entries = @($target) + @($entries | Where-Object { $_ -ne $target })
$joined = ($entries -join ';')
Log("newHead=[$($joined.Substring(0, [Math]::Min(50, $joined.Length)))]")
[Environment]::SetEnvironmentVariable('Path', $joined, 'Machine')
$new = [Environment]::GetEnvironmentVariable('Path', 'Machine')
Log("finalHead=[$($new.Substring(0, [Math]::Min(50, $new.Length)))]")
Log("containsTarget=$($new.Contains('E:\dotnet10'))")
[System.IO.File]::WriteAllText((Join-Path $env:TEMP 'fix-dotnet-path-result.txt'), $new)
