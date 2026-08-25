// PakPeek —— 《黑神话：悟空》pak 解包 → 攻击骨架 / 弹波时刻表提取器（2026-08-26 全怪物化）
//
// 用法:
//   E:\dotnet10\dotnet.exe run -c Release -- --list        # 只枚举动画清单与原型分布(不解析,秒级)
//   E:\dotnet10\dotnet.exe run -c Release --               # 全量提取(默认 4 并行)
//   E:\dotnet10\dotnet.exe run -c Release -- --seq         # 串行(排查解析异常时用)
//   ... --out <目录>                                        # 覆盖默认输出目录
//
// 输出(默认 <仓库根>/csharp/WkAccess):
//   attack-skeletons.bundled.json  判定框时刻表 JSONL {"k":"AM_动画名","v":"t1:t2:..."} (250ms 合并)
//   attack-waves.bundled.json      弹波时刻表 JSONL (60ms 合并)
//   _extract/attack-coverage.txt   按原型(怪物)的覆盖统计
//   _extract/extract-failures.txt  解析失败明细
//
// 依赖:
//   - 本目录 Wukong_Release.usmap(随仓库提交)
//   - 本目录 oo2core_9_win64.dll(游戏/开源 Oodle 解压库,gitignore,不入库)
//   - 游戏 Paks 目录 + AES key(硬编码于下,机器相关处见 README)
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Versions;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.Compression;
using CUE4Parse.MappingsProvider;
using CUE4Parse.UE4.Assets.Objects;

string TagStr(object? tag) { try { return tag?.ToString() ?? "null"; } catch { return "<err>"; } }

List<FStructFallback?>? GetStructArray(object? tag, string fieldName = "StructType")
{
    if (tag == null) return null;
    var sa = tag.GetType().GetProperty("Value")?.GetValue(tag);
    if (sa == null) return null;
    var fld = sa.GetType().GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.FlattenHierarchy)
        .FirstOrDefault(f => f.Name == "Properties");
    var list = fld?.GetValue(sa) as IEnumerable;
    if (list == null) return null;
    var result = new List<FStructFallback?>();
    foreach (var sp in list)
    {
        var val = sp?.GetType().GetProperty("Value")?.GetValue(sp);
        FStructFallback? fb = null;
        if (val != null)
        {
            var sf = val.GetType().GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.FlattenHierarchy)
                .FirstOrDefault(f => f.Name == fieldName);
            fb = sf?.GetValue(val) as FStructFallback;
        }
        result.Add(fb);
    }
    return result;
}

// ---- 参数 ----
bool listOnly = args.Contains("--list", StringComparer.OrdinalIgnoreCase);
bool seqMode = args.Contains("--seq", StringComparer.OrdinalIgnoreCase);
string outDir = @"E:\mod\wukong.mod\csharp\WkAccess";
for (int i = 0; i < args.Length - 1; i++)
    if (args[i] == "--out") outDir = args[i + 1];
string auxDir = Path.Combine(outDir, "_extract");
Directory.CreateDirectory(auxDir);

// ---- 依赖自举: 从运行目录向上找 usmap / oodle ----
string FindUp(string name)
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    for (int i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
    {
        var p = Path.Combine(dir.FullName, name);
        if (File.Exists(p)) return p;
    }
    return name;
}

Console.OutputEncoding = Encoding.UTF8;
string usmapPath = FindUp("Wukong_Release.usmap");
string oodlePath = FindUp("oo2core_9_win64.dll");
try { if (File.Exists(oodlePath)) OodleHelper.Initialize(oodlePath); else Console.WriteLine("警告: 未找到 oo2core_9_win64.dll, 解压可能失败"); }
catch (Exception ex) { Console.WriteLine("Oodle 初始化失败: " + ex.Message); }

var prov = new DefaultFileProvider(@"E:\Steam\steamapps\common\BlackMythWukong\b1\Content\Paks",
    SearchOption.TopDirectoryOnly, false, new VersionContainer(EGame.GAME_BlackMythWukong));
prov.Initialize();
prov.SubmitKey(new FGuid(), new FAesKey("A896068444F496956900542A215367688B49B19C2537FCD2743D8585BA1EB128"));
prov.MappingsContainer = new FileUsmapTypeMappingsProvider(usmapPath);

// ---- 枚举: 全 pak 所有 AM_ 动画(不限原型/章节 → 覆盖全游戏) ----
var all = prov.Files;
var montages = all.Values
    .Select(f => f.Path)
    .Where(p => p.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
             && Path.GetFileName(p).StartsWith("AM_", StringComparison.OrdinalIgnoreCase))
    .Distinct(StringComparer.OrdinalIgnoreCase)
    .OrderBy(p => p, StringComparer.Ordinal)
    .ToList();
Console.WriteLine($"AM_ 动画总数: {montages.Count} (pak 内文件总数 {all.Count})");

// ---- 原型名: 取 Montage 目录上一级文件夹(如 GYCY_YanJianXi) ----
string ArchetypeOf(string path)
{
    var dir = path.Substring(0, Math.Max(0, path.LastIndexOf('/')));
    var parts = dir.Split('/', StringSplitOptions.RemoveEmptyEntries);
    for (int i = parts.Length - 1; i >= 0; i--)
        if (parts[i].Equals("Montage", StringComparison.OrdinalIgnoreCase) && i > 0)
            return parts[i - 1];
    return parts.Length > 0 ? parts[^1] : "?";
}

// 受击/死亡动画(带判定框模板, 播放时敌方非攻击态, 出表无用且可能误配 → 跳过)
bool IsHurtOrDie(string name) =>
    name.IndexOf("_bh_", StringComparison.OrdinalIgnoreCase) >= 0 ||
    name.IndexOf("_die_", StringComparison.OrdinalIgnoreCase) >= 0;

// ---- 单怪透视: --dump <名称片段> 打印每个动画的通知名与触发时刻(不写表) ----
int dumpIdx = Array.FindIndex(args, a => a == "--dump");
if (dumpIdx >= 0 && dumpIdx < args.Length - 1)
{
    string sub = args[dumpIdx + 1];
    var sel = montages.Where(p => Path.GetFileNameWithoutExtension(p).IndexOf(sub, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
    Console.WriteLine($"--dump \"{sub}\": {sel.Count} 个动画");
    foreach (var path in sel)
    {
        var anim = Path.GetFileNameWithoutExtension(path);
        try
        {
            var obj = prov.SafeLoadPackageObjectAsync(path, anim).GetAwaiter().GetResult();
            if (obj == null) { Console.WriteLine($"{anim}: <空>"); continue; }
            var notifies = GetStructArray(obj.Properties.FirstOrDefault(p => p.Name.Text == "Notifies")?.Tag);
            var markers = GetStructArray(obj.Properties.FirstOrDefault(p => p.Name.Text == "BranchingPointMarkers")?.Tag);
            var names = new List<string>();
            if (notifies != null)
                foreach (var fb in notifies)
                {
                    string nm = "?";
                    if (fb != null)
                        foreach (var tp in fb.Properties)
                            if (tp.Name.Text == "NotifyName") { nm = TagStr(tp.Tag).Split(' ')[0]; break; }
                    names.Add(nm);
                }
            Console.WriteLine($"### {anim}  (通知 {names.Count} 个)");
            Console.WriteLine("  NotifyNames: " + string.Join(", ", names.Select((n, i) => $"{i}:{n}")));
            if (markers != null)
                foreach (var mb in markers)
                {
                    if (mb == null) continue;
                    double t = -1; int idx = -1;
                    foreach (var tp in mb.Properties)
                    {
                        string nm = tp.Name.Text;
                        string v = TagStr(tp.Tag);
                        if (nm == "TriggerTime") double.TryParse(v.Split(' ')[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out t);
                        else if (nm is "NotifyIndex" or "NotifyEventIndex") int.TryParse(v.Split(' ')[0], out idx);
                    }
                    if (t >= 0)
                        Console.WriteLine($"  t={t.ToString("F3", System.Globalization.CultureInfo.InvariantCulture)} → {(idx >= 0 && idx < names.Count ? names[idx] : $"索引{idx}")}");
                }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"{anim}: 失败 {(ex.Message.Length > 160 ? ex.Message.Substring(0, 160) : ex.Message)}");
        }
    }
    return;
}

if (listOnly)
{
    var byArch = montages.GroupBy(ArchetypeOf).OrderBy(g => g.Key, StringComparer.Ordinal).ToList();
    var sb = new StringBuilder();
    foreach (var g in byArch)
    {
        sb.AppendLine($"{g.Key}\t{g.Count()}");
        foreach (var p in g) sb.AppendLine("  " + p);
    }
    File.WriteAllText(Path.Combine(auxDir, "montages-all.txt"), sb.ToString(), new UTF8Encoding(false));
    Console.WriteLine($"清单已写: {Path.Combine(auxDir, "montages-all.txt")}");
    Console.WriteLine($"原型数: {byArch.Count}");
    foreach (var g in byArch) Console.WriteLine($"  {g.Key}: {g.Count()}");
    return;
}

// ---- 全量提取 ----
var results = new ConcurrentBag<(string Path, string Anim, string Archetype, List<double> Sweeps, List<double> Waves, List<double> Warns, bool Ok)>();
var failures = new ConcurrentBag<(string Path, string Msg)>();
var notifyCensus = new ConcurrentDictionary<string, int>();
int done = 0;

var options = new ParallelOptions { MaxDegreeOfParallelism = seqMode ? 1 : 4 };
Parallel.ForEach(montages, options, path =>
{
    var anim = Path.GetFileNameWithoutExtension(path);
    try
    {
        var obj = prov.SafeLoadPackageObjectAsync(path, anim).GetAwaiter().GetResult();
        if (obj == null) { failures.Add((path, "对象为空")); Interlocked.Increment(ref done); return; }
        var notifies = GetStructArray(obj.Properties.FirstOrDefault(p => p.Name.Text == "Notifies")?.Tag);
        var markers = GetStructArray(obj.Properties.FirstOrDefault(p => p.Name.Text == "BranchingPointMarkers")?.Tag);

        var names = new List<string>();
        if (notifies != null)
            foreach (var fb in notifies)
            {
                string nm = "?";
                if (fb != null)
                    foreach (var tp in fb.Properties)
                        if (tp.Name.Text == "NotifyName") { nm = TagStr(tp.Tag).Split(' ')[0]; break; }
                names.Add(nm);
            }
        foreach (var nm in names) notifyCensus.AddOrUpdate(nm, 1, (_, c) => c + 1);

        var sweeps = new List<double>();
        var waves = new List<double>();
        var warns = new List<double>();
        if (markers != null)
        {
            foreach (var mb in markers)
            {
                if (mb == null) continue;
                double t = -1; int idx = -1;
                foreach (var tp in mb.Properties)
                {
                    string nm = tp.Name.Text;
                    string v = TagStr(tp.Tag);
                    if (nm == "TriggerTime") double.TryParse(v.Split(' ')[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out t);
                    else if (nm is "NotifyIndex" or "NotifyEventIndex") int.TryParse(v.Split(' ')[0], out idx);
                }
                if (t >= 0 && idx >= 0 && idx < names.Count)
                {
                    if (names[idx] == "BANS_GSSweepCheck") sweeps.Add(t);
                    else if (names[idx] == "BANS_GSSpawnBullets") waves.Add(t);
                    else if (names[idx] == "BANS_GSAttackWarnning") warns.Add(t);
                }
            }
        }

        var mergedSweeps = new List<double>();
        foreach (var t in sweeps.OrderBy(x => x))
            if (mergedSweeps.Count == 0 || t - mergedSweeps[^1] >= 0.25) mergedSweeps.Add(t);
        var mergedWaves = new List<double>();
        foreach (var t in waves.OrderBy(x => x))
            if (mergedWaves.Count == 0 || t - mergedWaves[^1] >= 0.06) mergedWaves.Add(t);
        var mergedWarns = new List<double>();
        foreach (var t in warns.OrderBy(x => x))
            if (mergedWarns.Count == 0 || t - mergedWarns[^1] >= 0.25) mergedWarns.Add(t);

        results.Add((path, anim, ArchetypeOf(path), mergedSweeps, mergedWaves, mergedWarns, true));
    }
    catch (Exception ex)
    {
        failures.Add((path, ex.Message.Length > 200 ? ex.Message.Substring(0, 200) : ex.Message));
    }
    var n = Interlocked.Increment(ref done);
    if (n % 100 == 0) Console.WriteLine($"  ...{n}/{montages.Count} (失败 {failures.Count})");
});

// ---- 输出(按路径排序保证可复现/可对比) ----
var ordered = results.OrderBy(r => r.Path, StringComparer.Ordinal).ToList();
var skelSb = new StringBuilder();
var waveSb = new StringBuilder();
var warnSb = new StringBuilder();
int skelRows = 0, waveRows = 0, warnRows = 0;
foreach (var r in ordered)
{
    if (!r.Ok || IsHurtOrDie(r.Anim)) continue;
    if (r.Sweeps.Count > 0)
    {
        skelSb.AppendLine("{\"k\":\"" + r.Anim + "\",\"v\":\"" + string.Join(":", r.Sweeps.Select(t => t.ToString("F3", System.Globalization.CultureInfo.InvariantCulture))) + "\"}");
        skelRows++;
    }
    if (r.Waves.Count > 0)
    {
        waveSb.AppendLine("{\"k\":\"" + r.Anim + "\",\"v\":\"" + string.Join(":", r.Waves.Select(t => t.ToString("F3", System.Globalization.CultureInfo.InvariantCulture))) + "\"}");
        waveRows++;
    }
    if (r.Warns.Count > 0)
    {
        warnSb.AppendLine("{\"k\":\"" + r.Anim + "\",\"v\":\"" + string.Join(":", r.Warns.Select(t => t.ToString("F3", System.Globalization.CultureInfo.InvariantCulture))) + "\"}");
        warnRows++;
    }
}

string skelPath = Path.Combine(outDir, "attack-skeletons.bundled.json");
string wavePath = Path.Combine(outDir, "attack-waves.bundled.json");
// 失败防护: 结果为空时绝不覆写旧表(曾把好表写成 0 字节)
if (skelRows > 0) { File.WriteAllText(skelPath, skelSb.ToString(), new UTF8Encoding(false)); Console.WriteLine($"骨架表 {skelRows} 行 → {skelPath} ({new FileInfo(skelPath).Length} 字节)"); }
else Console.WriteLine($"骨架表为空 → 未覆写 {skelPath}（保护）");
if (waveRows > 0) { File.WriteAllText(wavePath, waveSb.ToString(), new UTF8Encoding(false)); Console.WriteLine($"弹波表 {waveRows} 行 → {wavePath} ({new FileInfo(wavePath).Length} 字节)"); }
else Console.WriteLine($"弹波表为空 → 未覆写 {wavePath}（保护）");
string warnPath = Path.Combine(outDir, "attack-warnings.bundled.json");
if (warnRows > 0) { File.WriteAllText(warnPath, warnSb.ToString(), new UTF8Encoding(false)); Console.WriteLine($"预警表 {warnRows} 行 → {warnPath} ({new FileInfo(warnPath).Length} 字节)"); }
else Console.WriteLine($"预警表为空 → 未覆写 {warnPath}（保护）");

// ---- 覆盖统计 ----
var covSb = new StringBuilder();
covSb.AppendLine($"# 攻击覆盖统计 生成时间 {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
covSb.AppendLine($"# AM_ 动画总数 {montages.Count} | 解析失败 {failures.Count} | 骨架 {skelRows} 行 | 弹波 {waveRows} 行 | 预警 {warnRows} 行");
covSb.AppendLine();
foreach (var g in ordered.GroupBy(r => r.Archetype).OrderBy(g => g.Key, StringComparer.Ordinal))
{
    var ok = g.Where(r => r.Ok && !IsHurtOrDie(r.Anim)).ToList();
    covSb.AppendLine($"{g.Key}\t动画{g.Count()}\t骨架{ok.Count(r => r.Sweeps.Count > 0)}\t弹波{ok.Count(r => r.Waves.Count > 0)}\t预警{ok.Count(r => r.Warns.Count > 0)}");
}
File.WriteAllText(Path.Combine(auxDir, "attack-coverage.txt"), covSb.ToString(), new UTF8Encoding(false));
File.WriteAllLines(Path.Combine(auxDir, "notify-names.txt"),
    notifyCensus.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Value}\t{kv.Key}"), new UTF8Encoding(false));
Console.WriteLine($"通知类普查 → notify-names.txt ({notifyCensus.Count} 种)");
if (failures.Count > 0)
{
    File.WriteAllLines(Path.Combine(auxDir, "extract-failures.txt"), failures.Select(f => f.Path + "\t" + f.Msg), new UTF8Encoding(false));
    Console.WriteLine($"失败明细 → extract-failures.txt ({failures.Count} 条)");
}
Console.WriteLine($"完成: 成功解析 {ordered.Count(r => r.Ok)}/{montages.Count}, 失败 {failures.Count}, 骨架行 {skelRows}, 弹波行 {waveRows}, 预警行 {warnRows}");
