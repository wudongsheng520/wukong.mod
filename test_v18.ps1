# v1.8 自动验收：跑一轮 60 秒双烤，用 MSAA（NVDA/讲述人真正调用的接口）读窗口内容
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms

Add-Type @"
using System;
using System.Text;
using System.Collections.Generic;
using System.Runtime.InteropServices;

public class A11y
{
    public delegate bool CB(IntPtr h, IntPtr p);
    [DllImport("user32.dll")] static extern bool EnumWindows(CB cb, IntPtr p);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr h, CB cb, IntPtr p);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("oleacc.dll")] static extern int AccessibleObjectFromWindow(IntPtr hwnd, uint id, ref Guid iid,
        [MarshalAs(UnmanagedType.IUnknown)] out object ppv);

    static Guid IID_IAccessible = new Guid("618736E0-3C3D-11CF-810C-00AA00389B71");

    public static IntPtr FindTitle(uint pid, string prefix)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows(delegate(IntPtr h, IntPtr p) {
            uint id; GetWindowThreadProcessId(h, out id);
            if (id != pid || !IsWindowVisible(h)) return true;
            StringBuilder t = new StringBuilder(512); GetWindowTextW(h, t, 512);
            if (t.ToString().StartsWith(prefix)) { found = h; return false; }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    public static string Title(IntPtr h)
    {
        StringBuilder t = new StringBuilder(512); GetWindowTextW(h, t, 512); return t.ToString();
    }

    public static bool Visible(IntPtr h) { return IsWindowVisible(h); }

    public static List<string> Ids(IntPtr top)
    {
        List<string> r = new List<string>();
        EnumChildWindows(top, delegate(IntPtr h, IntPtr p) {
            StringBuilder c = new StringBuilder(256); GetClassNameW(h, c, 256);
            r.Add(h.ToInt64().ToString() + "|" + c.ToString());
            return true;
        }, IntPtr.Zero);
        return r;
    }

    public static object Acc(IntPtr h)
    {
        object o = null;
        try { AccessibleObjectFromWindow(h, 0xFFFFFFFC, ref IID_IAccessible, out o); } catch { }
        return o;
    }
}
"@

$ROLES = @{ 41 = '文字(静态文本)'; 42 = '文字(可编辑/文本)'; 43 = '按钮'; 46 = '组合框'; 48 = '进度条';
            18 = '对话框'; 16 = '面板'; 10 = '客户区'; 9 = '窗口'; 20 = '组' }
$out = 'C:\Users\32477\Documents\deepseek-harness\default-workspace\burnin'
$exe = Join-Path $env:TEMP 'v18test\BurnIn.exe'

Get-Process BurnIn, furmark, prime95 -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 600

$p = Start-Process $exe -WorkingDirectory (Split-Path $exe) -ArgumentList '--auto', 'both', '60' -PassThru
"pid=$($p.Id) 启动 $(Get-Date -Format HH:mm:ss)  参数: --auto both 60"

$dlg = [IntPtr]::Zero
$deadline = (Get-Date).AddSeconds(200)
while ((Get-Date) -lt $deadline) {
    Start-Sleep -Milliseconds 500
    if ($p.HasExited) { break }
    $dlg = [A11y]::FindTitle([uint32]$p.Id, '烤机结果')
    if ($dlg -ne [IntPtr]::Zero) { break }
}
if ($dlg -eq [IntPtr]::Zero) { throw "没等到结果窗口（exited=$($p.HasExited)）" }
"结果窗口出现 $(Get-Date -Format HH:mm:ss)  标题: $([A11y]::Title($dlg))"

# ---------- 用 MSAA 逐个控件读 ----------
"`n===== 结果窗口：读屏软件能拿到的内容 ====="
foreach ($item in [A11y]::Ids($dlg)) {
    $parts = $item -split '\|', 2
    $h = [IntPtr][int64]$parts[0]
    $cls = $parts[1]
    $acc = [A11y]::Acc($h)
    if ($null -eq $acc) { "  [$cls] 没有 MSAA 对象"; continue }
    $role = 0; $name = ''; $val = ''; $st = 0
    try { $role = [int]$acc.accRole(0) } catch { }
    try { $name = [string]$acc.accName(0) } catch { }
    try { $val = [string]$acc.accValue(0) } catch { }
    try { $st = [int]$acc.accState(0) } catch { }
    $rn = if ($ROLES.ContainsKey($role)) { $ROLES[$role] } else { "role=$role" }
    $flags = @()
    if ($st -band 0x00100000) { $flags += '可聚焦' }
    if ($st -band 0x00000004) { $flags += '有焦点' }
    if ($st -band 0x00000040) { $flags += '只读' }
    if ($st -band 0x00008000) { $flags += '不可见' }
    "  {0,-18} 名字='{1}'  值长={2}  [{3}] {4}" -f $rn, $name.Replace("`r", ' ').Replace("`n", ' '), $val.Length, ($flags -join ','), $cls
}

# ---------- 正文原文 ----------
$body = $null
foreach ($item in [A11y]::Ids($dlg)) {
    $parts = $item -split '\|', 2
    $h = [IntPtr][int64]$parts[0]
    $acc = [A11y]::Acc($h)
    if ($null -eq $acc) { continue }
    try { if ([string]$acc.accName(0) -eq '本次烤机数据') { $body = $acc; break } } catch { }
}
if ($null -eq $body) { throw '正文文本框没暴露给 MSAA —— 读屏软件读不到' }
"`n===== 读屏软件念出来的正文（accValue）====="
[string]$body.accValue(0)
"===== 正文结束 ====="
"正文状态: " + $(if (([int]$body.accState(0) -band 4)) { '拿到键盘焦点了' } else { '没有焦点' })

# ---------- 主窗口的三个读数 ----------
"`n===== 主窗口读数（烤完后的最终值）====="
$main = [A11y]::FindTitle([uint32]$p.Id, '烤机小工具')
foreach ($item in [A11y]::Ids($main)) {
    $parts = $item -split '\|', 2
    $h = [IntPtr][int64]$parts[0]
    $acc = [A11y]::Acc($h)
    if ($null -eq $acc) { continue }
    $role = 0; $name = ''; $val = ''
    try { $role = [int]$acc.accRole(0) } catch { }
    try { $name = [string]$acc.accName(0) } catch { }
    try { $val = [string]$acc.accValue(0) } catch { }
    if ($role -eq 42 -or $name -match '读数|进度|状态') {
        $rn = if ($ROLES.ContainsKey($role)) { $ROLES[$role] } else { "role=$role" }
        "  [{0}] 名字='{1}' 值='{2}'" -f $rn, $name, ($val -replace "`r?`n", ' ')
    }
}

# ---------- 截图 ----------
[A11y]::SetForegroundWindow($dlg) | Out-Null
Start-Sleep -Milliseconds 800
Add-Type @"
using System;using System.Runtime.InteropServices;
public class R { [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L,T,Rr,B; }
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r); }
"@
$rc = New-Object R+RECT
[R]::GetWindowRect($dlg, [ref]$rc) | Out-Null
$w = $rc.Rr - $rc.L; $h2 = $rc.B - $rc.T
$bmp = New-Object System.Drawing.Bitmap($w, $h2)
$g = [System.Drawing.Graphics]::FromImage($bmp)
$g.CopyFromScreen($rc.L, $rc.T, 0, 0, $bmp.Size)
$g.Dispose()
$png = Join-Path $out 'ui_v18_result.png'
$bmp.Save($png, [System.Drawing.Imaging.ImageFormat]::Png)
$bmp.Dispose()
"`n截图: $png  (${w}x${h2})"

# ---------- 只用键盘：Esc 关闭 ----------
Start-Sleep -Milliseconds 1200
"按 Esc 之前正文有焦点吗: " + $(if (([int]$body.accState(0) -band 4)) { '有' } else { '没有' })
[A11y]::SetForegroundWindow($dlg) | Out-Null
Start-Sleep -Milliseconds 400
[System.Windows.Forms.SendKeys]::SendWait('{ESC}')
Start-Sleep -Milliseconds 1000
$still = [A11y]::Visible($dlg)
"SendKeys 发 Esc 之后窗口还在吗: $still"
if ($still) {
    "  （前台窗口没切成它，改成直接给窗口发 WM_KEYDOWN VK_ESCAPE）"
    [A11y]::PostMessageW($dlg, 0x0100, [IntPtr]0x1B, [IntPtr]::Zero) | Out-Null
    [A11y]::PostMessageW($dlg, 0x0101, [IntPtr]0x1B, [IntPtr]::Zero) | Out-Null
    Start-Sleep -Milliseconds 1000
    $still = [A11y]::Visible($dlg)
    "直接发 Esc 之后窗口还在吗: $still"
}
if ($still) { [A11y]::PostMessageW($dlg, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null; '退回 WM_CLOSE' }

if (-not $p.WaitForExit(40000)) { $p.Kill(); '进程没退出，强杀' }
"exit=$($p.ExitCode)"

"`n===== results 目录 ====="
Get-ChildItem (Join-Path (Split-Path $exe) 'results') | Sort-Object LastWriteTime |
    Select-Object Name, Length | Format-Table -AutoSize
"LOCALAPPDATA\BurnIn 还在吗: $(Test-Path (Join-Path $env:LOCALAPPDATA 'BurnIn'))"
