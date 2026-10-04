using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading;
using HarmonyLib;

// 棍式切换闸门探针（2026-10-04）——**不用开游戏**就能验闸门挂得上、判定对不对。
//
// 它干的事：把**真游戏 DLL**（BtlSvr.Main.dll 里的 b1.BUIASwitchWeaponPoseBase）和
// **真 mod DLL**（csharp\WkAccess\bin\Debug\net472\WkAccess.dll）一起装进来，反射调
// b1.BUIASwitchWeaponPoseBase.OnTriggerInputAction 的公开入口 TriggerInputAction，
// 看真实返回值和 mod 自己写的 [棍式闸门] 日志行，对着下面这张表逐条判：
//   非战斗·手柄：第 1 下拦、同一下的松开沿也拦、120ms 后第 2 下放、第 2 下的松开沿放；
//   三个键各记各的（劈/立/戳互不干扰）；隔 600ms 再按算新的一下（拦）；
//   键盘（CurInputType=KeyboardMouse）一律放行；CombatGate.IsActive=true 时一律放行。
//
// 手法上唯一要绕的地方：真身要 GameInstance/玩家 pawn，裸进程里没有——
// 所以先挂一个"真身不跑"的桩前缀（priority=100 先跑、把 __result 报成 true），
// 再让 mod 的 StanceSwitchGate.Apply() 自己挂上去。桩不能用 priority=800：
// Harmony 前缀按 priority **升序**跑，800 会排在闸门后面把闸门写的 __result 盖回 true。
//
// 用法（仓库根目录）：
//   dotnet build csharp\WkAccess\WkAccess.csproj -c Debug          # 先有最新 DLL
//   dotnet build tools\gate-probe\gateprobe.csproj -c Release
//   tools\gate-probe\bin\Release\net472\gateprobe.exe              # 25 项全过 → 退出码 0
//
// 日志：闸门的 Info 行同时打在屏幕上，也落在 %TEMP%\stance-gate-probe\WkAccess.log。
// 这个探针**只读**游戏与 mod 的 DLL，不碰游戏目录、不写仓库。
static class Program
{
    static string Root
    {
        get
        {
            var d = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory);
            while (d != null && !Directory.Exists(Path.Combine(d.FullName, "csharp", "WkAccess"))) d = d.Parent;
            return d?.FullName ?? @"E:\mod\wukong.mod";
        }
    }

    static string ModBin => Path.Combine(Root, @"csharp\WkAccess\bin\Debug\net472");
    static string GameDll => Path.Combine(Root, @"csharp\B1CSharpLoader\GameDll");
    static readonly string[] AsmNames = { "BtlSvr.Main", "b1.Native", "b1.NativePlugins", "B1UI_GSE.Script" };
    static readonly Dictionary<string, Assembly> _asms = new Dictionary<string, Assembly>();

    static int _fails, _checks;
    static MethodInfo _entry;
    static Type _evT;
    static object[] _args;

    static Assembly Resolve(object s, ResolveEventArgs e)
    {
        var simple = new AssemblyName(e.Name).Name + ".dll";
        foreach (var dir in new[] { ModBin, GameDll })
        {
            var p = Path.Combine(dir, simple);
            if (File.Exists(p)) return Assembly.LoadFrom(p);
        }
        return null;
    }

    static Assembly Asm(string simple)
    {
        if (_asms.TryGetValue(simple, out var a)) return a;
        var p = Path.Combine(GameDll, simple + ".dll");
        a = File.Exists(p) ? Assembly.LoadFrom(p) : null;
        _asms[simple] = a;
        return a;
    }

    static Type FindType(string name)
    {
        foreach (var n in AsmNames)
        {
            try { var t = Asm(n)?.GetType(name, false); if (t != null) return t; }
            catch (Exception ex) { Trace($"       (查 {n} 抛异常: {ex.Message})"); }
        }
        return null;
    }

    static readonly List<string> TraceLog = new List<string>();
    static void Trace(string line)
    {
        Console.WriteLine(line);
        Console.Out.Flush();
        TraceLog.Add(line);
    }

    static void Check(string what, bool ok, string extra = "")
    {
        _checks++;
        if (!ok) _fails++;
        Trace((ok ? "  [OK]   " : "  [FAIL] ") + what + (extra.Length > 0 ? "   " + extra : ""));
    }

    static string Safe(Exception ex)
    {
        string t, m;
        try { t = ex.GetType().FullName; } catch { t = "?"; }
        try { m = ex.Message; } catch { m = "?"; }
        string st; try { st = ex.StackTrace ?? ""; } catch { st = "(栈打不出来)"; }
        return t + ": " + m + "\n" + st;
    }

    static string ReadShared(string path)
    {
        using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var sr = new StreamReader(fs))
            return sr.ReadToEnd();
    }

    /// <summary>桩：不跑真身，只把 __result 报成 true。priority=100 → 排在闸门（默认 400）前面。</summary>
    static bool Stub(object __instance, ref bool __result)
    {
        __result = true;
        return false;
    }

    static bool Call(object instance, int ev)
    {
        _args[2] = Enum.ToObject(_evT, ev);
        return (bool)_entry.Invoke(instance, _args);
    }

    static void Main()
    {
        try { Run(); }
        catch (Exception ex)
        {
            Trace("!!! 异常: " + Safe(ex));
            _fails++;
        }
        var dump = Path.Combine(Path.GetTempPath(), "stance-gate-probe", "harness-trace.txt");
        try { File.WriteAllLines(dump, TraceLog); } catch { }
        Trace($"\n结果：{_checks - _fails}/{_checks} 通过");
        Environment.Exit(_fails == 0 ? 0 : 1);
    }

    static void Run()
    {
        AppDomain.CurrentDomain.AssemblyResolve += Resolve;
        var logDir = Path.Combine(Path.GetTempPath(), "stance-gate-probe");
        try { if (Directory.Exists(logDir)) Directory.Delete(logDir, true); } catch { }
        Directory.CreateDirectory(logDir);

        Trace($"仓库={Root}");
        Trace($"mod DLL={ModBin}");
        Trace($"游戏 DLL={GameDll}");

        var baseT = FindType("b1.BUIASwitchWeaponPoseBase");
        Check("找到 b1.BUIASwitchWeaponPoseBase", baseT != null);
        if (baseT == null) { Trace("找不到目标类，后面没法验"); return; }
        Trace($"       程序集={baseT.Assembly.GetName().Name}  基类={baseT.BaseType}  可见性={(baseT.IsPublic ? "public" : "internal")}");

        var heavyT = FindType("b1.BUIASwitchWeaponPoseHeavy");
        var propT = FindType("b1.BUIASwitchWeaponPoseProp");
        var pokeT = FindType("b1.BUIASwitchWeaponPosePoke");
        Check("三个式子类都在（劈/立/戳）", heavyT != null && propT != null && pokeT != null);
        if (heavyT == null || propT == null || pokeT == null) return;

        var target = AccessTools.Method(baseT, "OnTriggerInputAction");
        Check("找到 OnTriggerInputAction（声明在基类）", target != null, "declaring=" + target?.DeclaringType?.FullName);
        var trigger = baseT.GetMethod("TriggerInputAction", BindingFlags.Public | BindingFlags.Instance);
        Check("找到公开入口 TriggerInputAction", trigger != null);
        if (target == null || trigger == null) return;
        Trace("       签名=" + trigger);

        _evT = target.GetParameters()[1].ParameterType;   // (int InputActionID, ETriggerEvent TriggerEvent, ref FInputActionValue, GSPredictionKey)
        Check("第 2 个参数是 ETriggerEvent", _evT.IsEnum, "实际=" + _evT.FullName);
        int evStarted = Convert.ToInt32(Enum.Parse(_evT, "Triggered"));
        int evCompleted = Convert.ToInt32(Enum.Parse(_evT, "Completed"));
        Trace($"       TriggerEvent 枚举={_evT.FullName}  Triggered={evStarted} Completed={evCompleted}");

        // ── 设备类型旋钮：BGW_EnhancedInputMgrV2.InputTypeTracker 的类型 → CurInputType 的静态后备字段 ──
        var mgrT = FindType("b1.BGW_EnhancedInputMgrV2");
        Check("找到 BGW_EnhancedInputMgrV2", mgrT != null);
        var trackerT = mgrT?.GetProperty("InputTypeTracker", BindingFlags.Public | BindingFlags.Instance)?.PropertyType;
        var curProp = trackerT?.GetProperty("CurInputType", BindingFlags.Public | BindingFlags.Static);
        var backing = trackerT?.GetField("<CurInputType>k__BackingField", BindingFlags.NonPublic | BindingFlags.Static);
        Check("拿到 FInputTypeTracker.CurInputType", curProp != null && backing != null, "类型=" + trackerT?.FullName);
        if (curProp == null || backing == null) return;
        var gsT = curProp.PropertyType;
        int gsGamepad = Convert.ToInt32(Enum.Parse(gsT, "Gamepad"));
        int gsKeyboard = Convert.ToInt32(Enum.Parse(gsT, "KeyboardMouse"));
        backing.SetValue(null, Enum.ToObject(gsT, gsGamepad));

        // ── 装桩 + 装 mod 的闸门 ──
        var harmony = new Harmony("harness.stance-gate");
        harmony.Patch(target, prefix: new HarmonyMethod(typeof(Program).GetMethod(nameof(Stub), BindingFlags.Static | BindingFlags.NonPublic))
        {
            priority = 100
        });

        var mod = Assembly.LoadFrom(Path.Combine(ModBin, "WkAccess.dll"));
        var logT = mod.GetType("WkAccess.A11y.A11yLog", true);
        var logTypeT = logT.GetNestedType("LogType", BindingFlags.Public);
        logT.GetMethod("Init", BindingFlags.Public | BindingFlags.Static)
             .Invoke(null, new object[] { logDir, Enum.Parse(logTypeT, "Debug") });

        var gateT = mod.GetType("WkAccess.A11yMod.Patches.StanceSwitchGate", true);
        Trace($"       闸门类={gateT.FullName}");
        gateT.GetMethod("Apply", BindingFlags.Public | BindingFlags.Static).Invoke(null, new object[] { harmony });
        logT.GetMethod("Flush", BindingFlags.Public | BindingFlags.Static).Invoke(null, null);

        _entry = trigger;
        var heavy = Activator.CreateInstance(heavyT, nonPublic: true);
        var prop = Activator.CreateInstance(propT, nonPublic: true);
        var poke = Activator.CreateInstance(pokeT, nonPublic: true);
        _args = new object[]
        {
            null,   // UGameInstance（真身被桩挡住，用不上）
            1,      // InputActionID
            Enum.ToObject(_evT, evStarted),
            null,   // FInputActionValue：闸门不读它
            null,   // GSPredictionKey：游戏自己也是传 null（它是类）
        };

        var combatT = mod.GetType("WkAccess.BM.Battle.CombatGate", true);
        var combatField = combatT.GetField("IsActive", BindingFlags.Public | BindingFlags.Static);
        Check("找到 CombatGate.IsActive（可写）", combatField != null);

        // ── 非战斗：第一下拦、第二下放 ──
        Trace("\n【非战斗 · 手柄】");
        Check("劈棍 按下沿（第1下）→ 拦下", Call(heavy, evStarted) == false);
        Check("劈棍 松开沿（同一下）→ 还是拦下", Call(heavy, evCompleted) == false);
        Thread.Sleep(120);
        Check("劈棍 再按一下（第2下）→ 放行", Call(heavy, evStarted) == true);
        Check("劈棍 第2下的松开沿 → 放行", Call(heavy, evCompleted) == true);

        Trace("\n【非战斗 · 三个键各记各的】");
        Check("立棍 第1下 → 拦下（不受劈棍那两下影响）", Call(prop, evStarted) == false);
        Check("戳棍 第1下 → 拦下", Call(poke, evStarted) == false);
        Thread.Sleep(120);
        Check("立棍 第2下 → 放行", Call(prop, evStarted) == true);

        Trace("\n【非战斗 · 超过连按窗口作废】");
        Thread.Sleep(600);
        Check("戳棍 隔 600ms 再按 → 拦下（不算连按两下）", Call(poke, evStarted) == false);

        Trace("\n【键盘】");
        backing.SetValue(null, Enum.ToObject(gsT, gsKeyboard));
        Check("键盘：单击一下 → 放行（原样，短按即切）", Call(heavy, evStarted) == true);
        Check("键盘：同一下的松开沿 → 放行", Call(heavy, evCompleted) == true);
        backing.SetValue(null, Enum.ToObject(gsT, gsGamepad));

        Trace("\n【战斗中】");
        combatField.SetValue(null, true);
        Check("战斗中：单击一下 → 放行", Call(heavy, evStarted) == true);
        Check("战斗中：松开沿 → 放行", Call(heavy, evCompleted) == true);
        combatField.SetValue(null, false);

        Trace("\n【日志核对】");
        logT.GetMethod("Flush", BindingFlags.Public | BindingFlags.Static).Invoke(null, null);
        var logFile = Path.Combine(logDir, "WkAccess.log");
        Check("日志文件已写出", File.Exists(logFile), logFile);
        var text = File.Exists(logFile) ? ReadShared(logFile) : "";
        Check("日志里有「已挂载」", text.Contains("[棍式闸门] ✅ 已挂载"));
        Check("日志里有「拦下」", text.Contains("拦下（非战斗要连按两下）"));
        Check("日志里有「放行切棍式」", text.Contains("放行切棍式"));
        Check("日志里有「战斗中，放行」", text.Contains("战斗中，放行"));
        Trace("\n──── 闸门日志原文 ────");
        foreach (var line in text.Split('\n'))
            if (line.Contains("[棍式闸门]")) Trace("   " + line.TrimEnd());
    }
}
