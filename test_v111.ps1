# 验收 v1.11：开烤前的确认窗口（取消不烤 / 确定才烤 / --auto 不弹窗）
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms
Add-Type -AssemblyName System.Drawing

Add-Type @"
using System;using System.Text;using System.Collections.Generic;using System.Runtime.InteropServices;
public class W {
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
  public static IntPtr FindClass(uint pid, string cls) {
    IntPtr f = IntPtr.Zero;
    EnumWindows(delegate(IntPtr h, IntPtr p) {
      uint id; GetWindowThreadProcessId(h, out id);
      if (id != pid || !IsWindowVisible(h)) return true;
      StringBuilder c = new StringBuilder(256); GetClassNameW(h, c, 256);
      if (c.ToString() == cls) { f = h; return false; }
      return true;
    }, IntPtr.Zero);
    return f;
  }
  public static string Path(IntPtr h) {
    StringBuilder c = new StringBuilder(256); GetClassNameW(h, c, 256); return c.ToString();
  }
  public static bool Visible(IntPtr h){ return IsWindowVisible(h); }
  public static object Acc(IntPtr h) { object o=null; try { AccessibleObjectFromWindow(h, 0xFFFFFFFC, ref IID, out o); } catch {} return o; }
  public static List<IntPtr> Kids(IntPtr top) {
    List<IntPtr> r = new List<IntPtr>();
    EnumChildWindows(top, delegate(IntPtr h, IntPtr p) { r.Add(h); return true; }, IntPtr.Zero);
    return r;
  }
}
"@

$out = 'C:\Users\32477\Documents\deepseek-harness\default-workspace\burnin'
$tmp = Join-Path $env:TEMP 'v111test'
$exe = Join-Path $tmp 'BurnIn.exe'
Get-Process BurnIn, furmark, prime95 -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 600
if (Test-Path $tmp) { Remove-Item $tmp -Recurse -Force }
New-Item -ItemType Directory -Force -Path $tmp | Out-Null
Copy-Item (Join-Path $out 'BurnIn.exe') $exe
if (Test-Path (Join-Path $env:LOCALAPPDATA 'BurnIn')) { "警告: 组件目录已存在" }

function AccInfo($h) {
    $a = [W]::Acc($h)
    if ($null -eq $a) { return $null }
    $role = -1; $name = ''; $val = ''
    try { $role = [int]$a.accRole(0) } catch { }
    try { $name = [string]$a.accName(0) } catch { }
    try { $val  = [string]$a.accValue(0) } catch { }
    [pscustomobject]@{ H = $h; Class = [W]::Path($h); Role = $role; Name = $name; Value = $val }
}
function FindBtn($top, $label) {
    foreach ($h in [W]::Kids($top)) {
        $i = AccInfo $h
        if ($null -ne $i -and $i.Role -eq 43 -and $i.Name -eq $label) { return $i }
    }
    return $null
}
function Engines { @(Get-Process furmark, prime95 -ErrorAction SilentlyContinue).Count }

# ============ A. 按「开始烤机」应弹确认窗口 ============
"===== A. 确认窗口 ====="
$p = Start-Process $exe -WorkingDirectory $tmp -PassThru
$main = [IntPtr]::Zero
$deadline = (Get-Date).AddSeconds(25)
while ((Get-Date) -lt $deadline -and $main -eq [IntPtr]::Zero) {
    Start-Sleep -Milliseconds 200
    $main = [W]::FindTitle([uint32]$p.Id, '烤机小工具')
}
if ($main -eq [IntPtr]::Zero) { throw '没找到主窗口' }
"主窗口: $([W]::Path($main)) 标题=$(AccInfo $main | ForEach-Object { $_.Name })"

$startBtn = FindBtn $main '开始烤机'
if ($null -eq $startBtn) { throw '没找到开始烤机按钮' }
"找到「开始烤机」按钮 (role=$($startBtn.Role))"

$t0 = Get-Date
# 不能等 accDoDefaultAction 返回：主线程会停在模态框里，跨进程调用要等框关掉才返回
[W]::PostMessageW($startBtn.H, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null   # BM_CLICK
$dlg = [IntPtr]::Zero
$deadline = (Get-Date).AddSeconds(10)
while ((Get-Date) -lt $deadline -and $dlg -eq [IntPtr]::Zero) {
    Start-Sleep -Milliseconds 150
    $dlg = [W]::FindClass([uint32]$p.Id, '#32770')
}
if ($dlg -eq [IntPtr]::Zero) { throw '按下开始后没有弹出确认窗口' }
"弹窗耗时: $([int]((Get-Date) - $t0).TotalMilliseconds) ms"

$dlgAcc = AccInfo $dlg
"窗口类=#32770  role=$($dlgAcc.Role)  标题='$($dlgAcc.Name)'"
"---- 窗口里的文字（读屏软件读到的内容）----"
$texts = @()
foreach ($h in [W]::Kids($dlg)) {
    $i = AccInfo $h
    if ($null -eq $i) { continue }
    if (($i.Role -eq 41 -or $i.Role -eq 42) -and $i.Name.Length -gt 0) { $texts += $i.Name }
    "{0,-8} role={1,-3} class={2,-14} name='{3}'" -f '', $i.Role, $i.Class, $i.Name
}
"---- 按钮 ----"
$okBtn = FindBtn $dlg '确定'
$noBtn = FindBtn $dlg '取消'
"确定按钮: $(if ($okBtn) { '有' } else { '无' })    取消按钮: $(if ($noBtn) { '有' } else { '无' })"
if ($null -eq $okBtn -or $null -eq $noBtn) { throw '按钮不是「确定/取消」' }
if (($texts -join '') -notlike '*手动切换窗口*') { throw "正文不对: $($texts -join ' | ')" }

# 截图
Add-Type -AssemblyName Microsoft.VisualBasic
[Microsoft.VisualBasic.Interaction]::AppActivate($p.Id) | Out-Null
Start-Sleep -Seconds 2
$rc = New-Object W+RECT
[W]::GetWindowRect($dlg, [ref]$rc) | Out-Null
$bmp = New-Object System.Drawing.Bitmap(($rc.Rr - $rc.L), ($rc.B - $rc.T))
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.CopyFromScreen($rc.L, $rc.T, 0, 0, $bmp.Size); $g.Dispose()
$png = Join-Path $out 'ui_v111_confirm.png'
$bmp.Save($png, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
"截图: $png"
[W]::SetForegroundWindow($main) | Out-Null

# ============ B. 点「取消」→ 不开烤 ============
"`n===== B. 取消 ====="
$noBtnAcc = [W]::Acc($noBtn.H)
$noBtnAcc.accDoDefaultAction(0)
Start-Sleep -Milliseconds 1200
"窗还在吗: $([W]::Visible($dlg))"
"引擎进程数: $(Engines)"
$busyCheck = FindBtn $main '开始烤机'
"开始按钮还是「开始烤机」: $($null -ne $busyCheck)"
if ([W]::Visible($dlg)) { throw '点取消后窗口没关' }
if ((Engines) -ne 0) { throw '按取消之后居然开始烤了' }

# ============ C. 点「确定」→ 开烤 ============
"`n===== C. 确定 ====="
[W]::PostMessageW($busyCheck.H, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null
$dlg2 = [IntPtr]::Zero
$deadline = (Get-Date).AddSeconds(10)
while ((Get-Date) -lt $deadline -and $dlg2 -eq [IntPtr]::Zero) {
    Start-Sleep -Milliseconds 150
    $dlg2 = [W]::FindClass([uint32]$p.Id, '#32770')
}
if ($dlg2 -eq [IntPtr]::Zero) { throw '第二次没弹窗' }
$ok2 = FindBtn $dlg2 '确定'
([W]::Acc($ok2.H)).accDoDefaultAction(0)
$eng = 0
$deadline = (Get-Date).AddSeconds(40)
while ((Get-Date) -lt $deadline -and $eng -eq 0) {
    Start-Sleep -Milliseconds 400
    $eng = Engines
}
"点确定后引擎进程数: $eng"
if ($eng -eq 0) { throw '点确定后没开烤' }
"默认模式（单烤 CPU 还是双烤）看引擎: $(Get-Process furmark, prime95 -ErrorAction SilentlyContinue | Select-Object -ExpandProperty ProcessName | Sort-Object -Unique)"
Start-Sleep -Milliseconds 800

# ============ D. 关掉主窗口 ============
"`n===== D. 关闭 ====="
[W]::PostMessageW($main, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null
if (-not $p.WaitForExit(60000)) { $p.Kill(); throw '关闭超时' }
Start-Sleep -Milliseconds 1500
"exit=$($p.ExitCode)  组件残留=$(Test-Path (Join-Path $env:LOCALAPPDATA 'BurnIn'))  残留引擎=$(Engines)"

# ============ E. --auto 不弹确认窗口 ============
"`n===== E. --auto 模式（自动化测试用，不该弹窗）====="
$p2 = Start-Process $exe -WorkingDirectory $tmp -ArgumentList '--auto','gpu','60' -PassThru
$m2 = [IntPtr]::Zero
$deadline = (Get-Date).AddSeconds(25)
while ((Get-Date) -lt $deadline -and $m2 -eq [IntPtr]::Zero) {
    Start-Sleep -Milliseconds 200
    $m2 = [W]::FindTitle([uint32]$p2.Id, '烤机小工具')
}
$popup = [IntPtr]::Zero
$e2 = 0
$deadline = (Get-Date).AddSeconds(30)
while ((Get-Date) -lt $deadline) {
    Start-Sleep -Milliseconds 300
    $popup = [W]::FindClass([uint32]$p2.Id, '#32770')
    if ($popup -ne [IntPtr]::Zero) { break }
    $e2 = Engines
    if ($e2 -gt 0) { break }
}
"弹出确认窗口: $($popup -ne [IntPtr]::Zero)   引擎进程数: $e2"
if ($popup -ne [IntPtr]::Zero) { throw '--auto 也弹窗了' }
if ($e2 -eq 0) { throw '--auto 没开烤' }
[W]::PostMessageW($m2, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null
if (-not $p2.WaitForExit(60000)) { $p2.Kill(); throw 'auto 关闭超时' }
Start-Sleep -Milliseconds 1200
"exit=$($p2.ExitCode)  组件残留=$(Test-Path (Join-Path $env:LOCALAPPDATA 'BurnIn'))  残留引擎=$(Engines)"

"`n全部通过"
