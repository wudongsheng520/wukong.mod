# 验收「复制数据」按钮；同时采集烤机过程中的 CPU 频率计数器（为汇报用）
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing

Add-Type @"
using System;using System.Text;using System.Collections.Generic;using System.Runtime.InteropServices;
public class C1 {
  public delegate bool CB(IntPtr h, IntPtr p);
  [DllImport("user32.dll")] static extern bool EnumWindows(CB cb, IntPtr p);
  [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr h, CB cb, IntPtr p);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetClassNameW(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
  [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L,T,Rr,B; }
  [DllImport("oleacc.dll")] static extern int AccessibleObjectFromWindow(IntPtr hwnd, uint id, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
  static Guid IID = new Guid("618736E0-3C3D-11CF-810C-00AA00389B71");
  public static IntPtr FindTitle(uint pid, string prefix) {
    IntPtr f = IntPtr.Zero;
    EnumWindows(delegate(IntPtr h, IntPtr p) {
      uint id; GetWindowThreadProcessId(h, out id);
      if (id != pid || !IsWindowVisible(h)) return true;
      StringBuilder t = new StringBuilder(512); GetWindowTextW(h, t, 512);
      if (t.ToString().StartsWith(prefix)) { f = h; return false; }
      return true;
    }, IntPtr.Zero);
    return f;
  }
  public static bool Visible(IntPtr h){ return IsWindowVisible(h); }
  public static object Acc(IntPtr h) { object o=null; try { AccessibleObjectFromWindow(h, 0xFFFFFFFC, ref IID, out o); } catch {} return o; }
  public static List<string> Kids(IntPtr top) {
    List<string> r = new List<string>();
    EnumChildWindows(top, delegate(IntPtr h, IntPtr p) {
      StringBuilder c = new StringBuilder(256); GetClassNameW(h, c, 256);
      r.Add(h.ToInt64().ToString() + "|" + c.ToString()); return true;
    }, IntPtr.Zero);
    return r;
  }
}
"@

$out = 'C:\Users\32477\Documents\deepseek-harness\default-workspace\burnin'
$exe = Join-Path $env:TEMP 'v19test\BurnIn.exe'
Get-Process BurnIn, furmark, prime95 -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 500

# ---------- 0. 空闲时的 CPU 频率基线 ----------
$cpu = Get-CimInstance Win32_Processor | Select-Object -First 1
"CPU: $($cpu.Name)"
"     标称(CurrentClockSpeed)=$($cpu.CurrentClockSpeed) MHz   最大(MaxClockSpeed)=$($cpu.MaxClockSpeed) MHz"
function FreqNow {
    $p = Get-CimInstance Win32_PerfFormattedData_Counters_ProcessorInformation |
         Where-Object { $_.Name -eq '_Total' } | Select-Object -First 1
    if ($null -eq $p) { return $null }
    $f = $p.ProcessorFrequency * $p.PercentProcessorPerformance / 100.0
    [pscustomobject]@{
        Pct        = $p.PercentProcessorPerformance
        PctMax     = $p.PercentofMaximumFrequency
        BaseMHz    = $p.ProcessorFrequency
        MHz        = [math]::Round($f, 0)
    }
}
"空闲: " + ((FreqNow | Format-List | Out-String).Trim() -replace "`r?`n", ' | ')

# ---------- 1. 烤机 ----------
$p = Start-Process $exe -WorkingDirectory (Split-Path $exe) -ArgumentList '--auto','both','60' -PassThru
"烤机启动 $(Get-Date -Format HH:mm:ss) pid=$($p.Id)"
$samples = @()
$dlg = [IntPtr]::Zero
$deadline = (Get-Date).AddSeconds(200)
$nextSample = (Get-Date).AddSeconds(12)
while ((Get-Date) -lt $deadline) {
    Start-Sleep -Milliseconds 400
    if ((Get-Date) -ge $nextSample -and $dlg -eq [IntPtr]::Zero) {
        $f = FreqNow
        if ($null -ne $f) { $samples += $f; "  采样 $($samples.Count): 性能比=$($f.Pct)% 相对最大=$($f.PctMax)% 标称=$($f.BaseMHz)MHz -> $($f.MHz)MHz" }
        $nextSample = (Get-Date).AddSeconds(12)
    }
    if ($p.HasExited) { break }
    $dlg = [C1]::FindTitle([uint32]$p.Id, '烤机结果')
    if ($dlg -ne [IntPtr]::Zero) { break }
}
if ($dlg -eq [IntPtr]::Zero) { throw "没等到结果窗口 exited=$($p.HasExited)" }
"结果窗口 $(Get-Date -Format HH:mm:ss)"
"烤机中频率统计: 最低 $((($samples | Measure-Object MHz -Minimum).Minimum)) MHz / 最高 $((($samples | Measure-Object MHz -Maximum).Maximum)) MHz / 平均 $([math]::Round((($samples | Measure-Object MHz -Average).Average),0)) MHz"

# ---------- 2. 按钮 ----------
"`n---- 结果窗口的按钮 ----"
$copyAcc = $null
foreach ($it in [C1]::Kids($dlg)) {
    $parts = $it -split '\|', 2
    $a = [C1]::Acc([IntPtr][int64]$parts[0]); if ($null -eq $a) { continue }
    $r = $null; $n = $null
    try { $r = [int]$a.accRole(0) } catch { }
    try { $n = [string]$a.accName(0) } catch { }
    if ($r -eq 43) {
        "  按钮: '$n'"
        if ($n -eq '复制数据') { $copyAcc = $a }
    }
}
if ($null -eq $copyAcc) { throw '没找到复制数据按钮' }

# ---------- 3. 按一下「复制数据」（模拟读屏软件/键盘操作） ----------
Set-Clipboard -Value ''
$copyAcc.accDoDefaultAction(0)
Start-Sleep -Milliseconds 300
$btnName = [string]$copyAcc.accName(0)
$clip = Get-Clipboard -Raw
"按下后按钮名字变成: '$btnName'"
"剪贴板长度: $($clip.Length) 字符"
"剪贴板前 3 行:"
($clip -split "`r?`n" | Select-Object -First 3) | ForEach-Object { "  |$_" }
Start-Sleep -Milliseconds 1600
"1.6 秒后按钮名字恢复为: '$([string]$copyAcc.accName(0))'"

# ---------- 4. 截图 ----------
[C1]::SetForegroundWindow($dlg) | Out-Null
Start-Sleep -Milliseconds 600
$rc = New-Object C1+RECT
[C1]::GetWindowRect($dlg, [ref]$rc) | Out-Null
$bmp = New-Object System.Drawing.Bitmap(($rc.Rr - $rc.L), ($rc.B - $rc.T))
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.CopyFromScreen($rc.L, $rc.T, 0, 0, $bmp.Size); $g.Dispose()
$png = Join-Path $out 'ui_v20_result.png'
$bmp.Save($png, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
"截图: $png"

# ---------- 5. Esc 关闭 ----------
[System.Windows.Forms.SendKeys]::SendWait('{ESC}')
Start-Sleep -Milliseconds 1000
$still = [C1]::Visible($dlg)
"Esc 之后还在吗: $still"
if ($still) { [C1]::PostMessageW($dlg, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null }
if (-not $p.WaitForExit(40000)) { $p.Kill() }
"exit=$($p.ExitCode)  组件残留=$(Test-Path (Join-Path $env:LOCALAPPDATA 'BurnIn'))"
