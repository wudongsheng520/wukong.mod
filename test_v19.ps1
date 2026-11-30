# v1.9 验收：跑一轮 60 秒双烤，看结果窗口正文和各项名字现在念什么
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Windows.Forms

Add-Type @"
using System;using System.Text;using System.Collections.Generic;using System.Runtime.InteropServices;
public class V9 {
  public delegate bool CB(IntPtr h, IntPtr p);
  [DllImport("user32.dll")] static extern bool EnumWindows(CB cb, IntPtr p);
  [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr h, CB cb, IntPtr p);
  [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetWindowTextW(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetClassNameW(IntPtr h, StringBuilder s, int n);
  [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern bool PostMessageW(IntPtr h, uint m, IntPtr w, IntPtr l);
  [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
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

$exe = Join-Path $env:TEMP 'v18test\BurnIn.exe'
Get-Process BurnIn, furmark, prime95 -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 500

$p = Start-Process $exe -WorkingDirectory (Split-Path $exe) -ArgumentList '--auto','both','60' -PassThru
"pid=$($p.Id) 启动 $(Get-Date -Format HH:mm:ss)"
$dlg=[IntPtr]::Zero
$deadline=(Get-Date).AddSeconds(200)
while((Get-Date) -lt $deadline){
  Start-Sleep -Milliseconds 500
  if($p.HasExited){ break }
  $dlg=[V9]::FindTitle([uint32]$p.Id,'烤机结果')
  if($dlg -ne [IntPtr]::Zero){ break }
}
if($dlg -eq [IntPtr]::Zero){ throw "没等到结果窗口 exited=$($p.HasExited)" }
"结果窗口 $(Get-Date -Format HH:mm:ss)"

$body=$null
foreach($it in [V9]::Kids($dlg)){
  $parts=$it -split '\|',2
  $cls=$parts[1] -replace 'WindowsForms10\.','' -replace '\.app\.0\.34f5582_r6_ad1',''
  $a=[V9]::Acc([IntPtr][int64]$parts[0]); if($null -eq $a){continue}
  $r=$null;$n=$null;$v=$null;$st=$null
  try{ $r=[int]$a.accRole(0) }catch{}
  try{ $n=[string]$a.accName(0) }catch{}
  try{ $v=[string]$a.accValue(0) }catch{}
  try{ $st=[int]$a.accState(0) }catch{}
  "  [{0}] role={1} 名字='{2}' 值长={3}" -f $cls,$r,$n,$v.Length
  if($r -eq 42 -and $v.Length -gt 100){ $body=$a }
}
if($null -eq $body){ throw '正文没暴露给 MSAA' }
"`n---- 结果窗口正文（读屏软件念的原文）----"
[string]$body.accValue(0)
"---- 结束 ----"
"`n按 Esc 关窗口..."
[V9]::SetForegroundWindow($dlg) | Out-Null
Start-Sleep -Milliseconds 500
[System.Windows.Forms.SendKeys]::SendWait('{ESC}')
Start-Sleep -Milliseconds 1000
$still=[V9]::Visible($dlg)
"Esc 之后还在吗: $still"
if($still){ [V9]::PostMessageW($dlg,0x0010,[IntPtr]::Zero,[IntPtr]::Zero) | Out-Null; '退回 WM_CLOSE' }
if(-not $p.WaitForExit(40000)){ $p.Kill(); '强杀' }
"exit=$($p.ExitCode)  组件残留=$(Test-Path (Join-Path $env:LOCALAPPDATA 'BurnIn'))"
Get-ChildItem (Join-Path (Split-Path $exe) 'results') | Select-Object Name,Length | Format-Table -AutoSize
