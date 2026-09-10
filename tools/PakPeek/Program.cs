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
using CUE4Parse.UE4.Assets.Objects.Properties;   // FPropertyTagType（--uprop 用）
using CUE4Parse.UE4.Objects;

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

// ---- 通用 PB 表解析: --pblist [名称片段] 列出 ResB1 表类型; --pb <类型名> [行过滤] 解析 .data 文件 ----
string[] pbAsms = { "Protobuf.RunTime", "GSE.ProtobufDB", "GSE.GSSdk", "GSE.Core", "GSE.GSNet", "GSE.OnlineBase" };
IEnumerable<Type> PbTypes()
{
    var seen = new HashSet<Assembly>();
    foreach (var an in pbAsms)
    {
        try { seen.Add(Assembly.Load(an)); } catch { }
    }
    foreach (var a in seen)
        foreach (var t in a.GetTypes())
            yield return t;
}
int pblIdx = Array.FindIndex(args, a => a == "--pblist");
if (pblIdx >= 0)
{
    string filter = pblIdx + 1 < args.Length && !args[pblIdx + 1].StartsWith("--") ? args[pblIdx + 1] : "";
    foreach (var t in PbTypes()
        .Where(t => t.GetProperty("Parser", BindingFlags.Public | BindingFlags.Static) != null
                 && t.GetProperty("List", BindingFlags.Public | BindingFlags.Instance) != null
                 && t.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
        .OrderBy(t => t.FullName))
        Console.WriteLine("  " + t.FullName);
    return;
}
int pbIdx = Array.FindIndex(args, a => a == "--pb");
if (pbIdx >= 0 && pbIdx < args.Length - 1)
{
    string typeName = args[pbIdx + 1];
    string? filter = pbIdx + 2 < args.Length && !args[pbIdx + 2].StartsWith("--") ? args[pbIdx + 2] : null;
    int maxPbRows = 60;
    int pbMaxIdx = Array.FindIndex(args, a => a == "--pbMax");
    if (pbMaxIdx >= 0 && pbMaxIdx < args.Length - 1 && int.TryParse(args[pbMaxIdx + 1], out int m)) maxPbRows = m;
    // 支持 <类型名>:<文件名变体>（如 FUStBuffDesc:NoneRuntime/FUStBuffDesc-Talent）解析 pak 内非默认文件名的表
    string fileVariant = "";
    if (typeName.Contains(':')) { var sp = typeName.Split(':'); typeName = sp[0]; fileVariant = sp[1]; }
    var t = PbTypes().FirstOrDefault(t => t.Name == "TB" + typeName
        && t.GetProperty("Parser", BindingFlags.Public | BindingFlags.Static) != null)
        ?? PbTypes().FirstOrDefault(t => t.Name == typeName
        && t.GetProperty("Parser", BindingFlags.Public | BindingFlags.Static) != null);
    if (t == null) { Console.WriteLine($"类型 {typeName}/TB{typeName} 未找到"); return; }
    var fname = fileVariant.Length > 0 ? fileVariant.Replace('/', '\\').Split('\\')[^1] : typeName + ".data";
    var key = all.Keys.FirstOrDefault(k => k.EndsWith("/" + fname, StringComparison.OrdinalIgnoreCase));
    if (key == null) { Console.WriteLine($"文件不存在: {fname}"); return; }
    var tmp = Path.Combine(auxDir, fname);
    try
    {
        try { prov.SaveAsset(key, tmp); Console.WriteLine("  读取方式: SaveAsset"); }
        catch (Exception ex1) { Console.WriteLine("  SaveAsset 失败: " + ex1.Message); File.WriteAllBytes(tmp, all[key].Read()); Console.WriteLine("  读取方式: GameFile.Read"); }
        var bytes = File.ReadAllBytes(tmp);
        var parser = t.GetProperty("Parser", BindingFlags.Public | BindingFlags.Static)!.GetValue(null)!;
        var msg = parser.GetType().GetMethod("ParseFrom", new[] { typeof(byte[]) })!.Invoke(parser, new object[] { bytes })!;
        var listProp = t.GetProperty("List", BindingFlags.Public | BindingFlags.Instance);
        Console.WriteLine($"== {typeName} ({tmp}) ==");
        if (listProp != null && listProp.GetValue(msg) is IEnumerable list)
        {
            int shown = 0;
            foreach (var item in list)
            {
                // 游戏定制版 Google.Protobuf 的 ToString 不打印字段 → 反射读公共属性
                var parts = new List<string>();
                foreach (var prop in item!.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
                {
                    if (prop.GetIndexParameters().Length > 0 || prop.Name is "Parser" or "Descriptor") continue;
                    object? v;
                    try { v = prop.GetValue(item); } catch { continue; }
                    if (v == null) continue;
                    string vs;
                    if (v is IEnumerable en && v is not string)
                    {
                        var sub = new List<string>();
                        foreach (var e in en) sub.Add(e == null ? "null" : FlattenProto(e));
                        vs = "[" + string.Join(",", sub.Take(20)) + "]";
                    }
                    else vs = FlattenProto(v);
                    if (vs.Length > 0) parts.Add(prop.Name + "=" + vs);
                }
                var s = string.Join("  ", parts);
                if (filter != null && !s.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
                Console.WriteLine("  " + s);
                if (++shown >= maxPbRows) { Console.WriteLine("  ...(截断)"); break; }
            }
        }
        else Console.WriteLine("  " + msg.ToString().Replace("\n", " | "));
    }
    catch (Exception ex) { Console.WriteLine($"{typeName} 失败: {ex.Message}"); }
    return;
}

/// <summary>protobuf 消息值打平：嵌套消息递归打印公共属性（"Id=1,Num=2"），标量原样。</summary>
static string FlattenProto(object? v)
{
    if (v == null) return "";
    var t = v.GetType();
    if (t.IsPrimitive || v is string || v is decimal or DateTime or float or double or bool
        || t.Namespace?.StartsWith("System") == true) return v.ToString() ?? "";
    var parts = new List<string>();
    try
    {
        foreach (var prop in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (prop.GetIndexParameters().Length > 0 || prop.Name is "Parser" or "Descriptor") continue;
            object? pv;
            try { pv = prop.GetValue(v); } catch { continue; }
            if (pv == null) continue;
            var pvs = pv is IEnumerable en && pv is not string
                ? "[" + string.Join(",", en.Cast<object?>().Take(20).Select(e => FlattenProto(e))) + "]"
                : FlattenProto(pv);
            if (pvs.Length > 0) parts.Add(prop.Name + "=" + pvs);
        }
    }
    catch { }
    return parts.Count > 0 ? string.Join(",", parts) : (v.ToString() ?? "");
}

// ---- 列目录: --ls <路径片段> 打印 pak 内匹配路径 ----
int lsIdx = Array.FindIndex(args, a => a == "--ls");
if (lsIdx >= 0 && lsIdx < args.Length - 1)
{
    string sub = args[lsIdx + 1];
    var hits = all.Keys.Where(p => p.Contains(sub, StringComparison.OrdinalIgnoreCase)).OrderBy(p => p, StringComparer.Ordinal).ToList();
    Console.WriteLine($"--ls \"{sub}\": {hits.Count} 个文件");
    foreach (var p in hits) Console.WriteLine("  " + p);
    return;
}

// ---- 原始字节抽字符串: --raw <文件名> [片段过滤] ----
int rawIdx = Array.FindIndex(args, a => a == "--raw");
if (rawIdx >= 0 && rawIdx < args.Length - 1)
{
    string fname = args[rawIdx + 1];
    string? filter = rawIdx + 2 < args.Length && !args[rawIdx + 2].StartsWith("--") ? args[rawIdx + 2] : null;
    var key = all.Keys.FirstOrDefault(k => k.EndsWith("/" + fname, StringComparison.OrdinalIgnoreCase));
    if (key == null) { Console.WriteLine($"文件不存在: {fname}"); return; }
    var tmp = Path.Combine(auxDir, fname);
    try { prov.SaveAsset(key, tmp); } catch { File.WriteAllBytes(tmp, all[key].Read()); }
    var bytes = File.ReadAllBytes(tmp);
    Console.WriteLine($"== {fname} ({bytes.Length} 字节) ==");
    var sb = new StringBuilder();
    var outList = new List<string>();
    for (int i = 0; i <= bytes.Length; i++)
    {
        bool printable = i < bytes.Length && (bytes[i] >= 0x20 && bytes[i] < 0x7F || bytes[i] >= 0x80);
        if (printable) sb.Append((char)bytes[i]);
        else if (sb.Length >= 4)
        {
            var s = sb.ToString();
            sb.Clear();
            if (filter == null || s.Contains(filter, StringComparison.OrdinalIgnoreCase)) outList.Add($"{i - s.Length - 1:X8}  {s}");
            if (outList.Count >= 200) break;
        }
        else sb.Clear();
    }
    foreach (var s in outList) Console.WriteLine("  " + s);
    return;
}


// ---- 资产属性透视: --uprop <路径片段> 打印匹配的非动画 uasset 顶层属性 ----
int upIdx = Array.FindIndex(args, a => a == "--uprop");
if (upIdx >= 0 && upIdx < args.Length - 1)
{
    string sub = args[upIdx + 1];
    var hits = all.Keys
        .Where(p => p.Contains(sub, StringComparison.OrdinalIgnoreCase)
                 && p.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
                 && !Path.GetFileName(p).StartsWith("AM_", StringComparison.OrdinalIgnoreCase))
        .OrderBy(p => p, StringComparer.Ordinal).ToList();
    Console.WriteLine($"--uprop \"{sub}\": {hits.Count} 个非动画资产");
    void DumpTag(string indent, string name, FPropertyTagType? tag, int depth)
    {
        if (depth > 6) { Console.WriteLine(indent + name + " = <太深>"); return; }
        switch (tag)
        {
            case StructProperty sf:   // 结构体值：Value=FScriptStruct（1.2.2 不暴露内部字段，打摘要）
                var vs = sf.Value?.ToString() ?? "null";
                if (vs.Length > 160) vs = vs.Substring(0, 160);
                Console.WriteLine($"{indent}{name} = {{struct {vs}}}");
                break;
            case ArrayProperty arr:   // 数组值：Value=UScriptArray，元素逐个递归
                Console.WriteLine($"{indent}{name} = [");
                int n = 0;
                foreach (var ep in arr.Value.Properties)
                {
                    if (++n > 12) { Console.WriteLine($"{indent}  ..."); break; }
                    DumpTag(indent + "  ", $"[{n}]", ep, depth + 1);
                }
                Console.WriteLine($"{indent}]");
                break;
            default:
                var v = tag?.ToString() ?? "null";
                if (v.Length > 160) v = v.Substring(0, 160);
                Console.WriteLine($"{indent}{name} = {v}");
                break;
        }
    }
    foreach (var path in hits.Take(15))
    {
        try
        {
            var pkg = prov.LoadPackageAsync(path).GetAwaiter().GetResult();
            Console.WriteLine($"### {path}");
            foreach (var obj in pkg.GetExports())
            {
                Console.WriteLine($"  -- 导出: {obj.Name} ({obj.ExportType})");
                foreach (var p in obj.Properties)
                    DumpTag("    ", p.Name.Text, p.Tag, 0);
            }
        }
        catch (Exception ex) { Console.WriteLine($"  {path}: 失败 {(ex.Message.Length > 140 ? ex.Message.Substring(0, 140) : ex.Message)}"); }
    }
    return;
}


// ---- 行旅图可走场: --maparea <关卡ID，如 40_2> 导出 GSMapAreaDetailData.MapAreaData ----
// 游戏自带「哪儿能走」的表（开发文档实测：值>0=可走，空气墙内无值）→ 离线拿盘丝岭四层可走场
int maIdx = Array.FindIndex(args, a => a == "--maparea");
if (maIdx >= 0 && maIdx < args.Length - 1)
{
    string id = args[maIdx + 1];
    Console.WriteLine($"== DA_MapArea_Detail_{id} ==");

    // 基础数据：原点/尺寸/比例（换算世界坐标用），顺带打印
    try
    {
        var pb = prov.LoadPackageAsync($"b1/Content/00Main/Design/MapArea/DA_MapArea_Base_{id}.uasset").GetAwaiter().GetResult();
        foreach (var o in pb.GetExports())
            foreach (var pp in o.Properties)
                Console.WriteLine($"  Base.{pp.Name.Text} = {pp.Tag}");
    }
    catch (Exception ex) { Console.WriteLine("  Base 读取失败: " + ex.Message); }

    try
    {
        var pkg = prov.LoadPackageAsync($"b1/Content/00Main/Design/MapArea/DA_MapArea_Detail_{id}.uasset").GetAwaiter().GetResult();
        var exp = pkg.GetExports().FirstOrDefault();
        if (exp == null) { Console.WriteLine("  资产为空"); return; }
        var mapProp = exp.Properties.FirstOrDefault(p => p.Name.Text == "MapAreaData");
        if (mapProp == null) { Console.WriteLine("  没有 MapAreaData 属性"); return; }

        object? tagObj = mapProp.Tag;
        object? mapVal = tagObj == null ? null : MemberOf(tagObj, "Value");
        Console.WriteLine($"  MapAreaData: tag={tagObj?.GetType().Name} value={mapVal?.GetType().FullName}");

        // 结构报告（结构不明时靠它认：属性和字段都列——CUE4Parse 的 UScriptMap 成员是字段不是属性）
        if (mapVal != null)
        {
            foreach (var pr in mapVal.GetType().GetProperties())
            {
                object? pv = null; try { pv = pr.GetValue(mapVal); } catch { }
                Console.WriteLine($"    属性 {pr.Name}: {pr.PropertyType.Name} -> {Describe(pv)}");
            }
            foreach (var fl in mapVal.GetType().GetFields())
            {
                object? fv = null; try { fv = fl.GetValue(mapVal); } catch { }
                Console.WriteLine($"    字段 {fl.Name}: {fl.FieldType.Name} -> {Describe(fv)}");
            }
        }

        // 抽 key/value：属性和字段里第一个"能枚举且非空"的集合
        var lines = new List<string>();
        if (mapVal != null)
        {
            var colls = new List<object>();
            foreach (var pr in mapVal.GetType().GetProperties())
            { try { var v = pr.GetValue(mapVal); if (v is System.Collections.IEnumerable && v is not string) colls.Add(v); } catch { } }
            foreach (var fl in mapVal.GetType().GetFields())
            { try { var v = fl.GetValue(mapVal); if (v is System.Collections.IEnumerable && v is not string) colls.Add(v); } catch { } }
            foreach (var coll in colls)
            {
                foreach (var item in (System.Collections.IEnumerable)coll)
                {
                    if (item == null) continue;
                    object? ko = MemberOf(item, "Key") ?? item;
                    object? vo = MemberOf(item, "Value");
                    lines.Add(ScalarOf(ko) + "\t" + ScalarOf(vo));
                }
                if (lines.Count > 0) break;
            }
        }

        Console.WriteLine($"  条目数: {lines.Count}");
        foreach (var l in lines.Take(5)) Console.WriteLine("    样本 " + l);
        foreach (var g in lines.Select(l => l.Split('\t').Last()).GroupBy(v => v).OrderByDescending(g => g.Count()).Take(8))
            Console.WriteLine($"    值 {g.Key}: {g.Count()}");

        if (lines.Count > 0)
        {
            string outFile = Path.Combine(outDir, $"maparea-{id}.txt");
            File.WriteAllLines(outFile, lines, new UTF8Encoding(false));   // 不带 BOM，方便后续脚本直读
            Console.WriteLine($"  已写出 {outFile}");
        }
    }
    catch (Exception ex) { Console.WriteLine("  读取失败: " + ex.Message); }
    return;
}

/// <summary>结构报告用的一行描述。</summary>
static string Describe(object? v)
{
    if (v == null) return "null";
    if (v is System.Collections.IEnumerable && v is not string) return $"集合({CountOf(v)})";
    return v.GetType().Name + "=" + ScalarOf(v);
}

/// <summary>按名字取成员值（属性优先，退回字段；取不到返回 null）。</summary>
static object? MemberOf(object o, string name)
{
    var t = o.GetType();
    var p = t.GetProperty(name);
    if (p != null) { try { return p.GetValue(o); } catch { } }
    var f = t.GetField(name);
    if (f != null) { try { return f.GetValue(o); } catch { } }
    return null;
}

/// <summary>把包装对象剥到标量（FPropertyTagType 套娃：Value/Item/Item1 一层层往下）。</summary>
static string ScalarOf(object? o)
{
    for (int i = 0; i < 6 && o != null; i++)
    {
        var t = o.GetType();
        if (t.IsPrimitive || o is string || o is decimal) return o.ToString() ?? "";
        var pv = t.GetProperty("Value") ?? t.GetProperty("Item") ?? t.GetProperty("Item1");
        if (pv == null) break;
        try { o = pv.GetValue(o); } catch { break; }
    }
    return o?.ToString() ?? "";
}

static int CountOf(object coll)
{
    int n = 0;
    try { foreach (var _ in (System.Collections.IEnumerable)coll) n++; } catch { }
    return n;
}

// ---- 单怪透视: --dump <名称片段> 打印每个动画的通知名与触发时刻(不写表) ----
int dumpIdx = Array.FindIndex(args, a => a == "--dump");if (dumpIdx >= 0 && dumpIdx < args.Length - 1)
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
            var durations = new List<string>();
            if (notifies != null)
                foreach (var fb in notifies)
                {
                    string nm = "?";
                    string dur = "";
                    if (fb != null)
                        foreach (var tp in fb.Properties)
                        {
                            if (tp.Name.Text == "NotifyName") nm = TagStr(tp.Tag).Split(' ')[0];
                            else if (tp.Name.Text is "Duration" or "EndTriggerTime") dur = TagStr(tp.Tag).Split(' ')[0];
                        }
                    names.Add(nm);
                    durations.Add(dur);
                }
            Console.WriteLine($"### {anim}  (通知 {names.Count} 个)");
            Console.WriteLine("  NotifyNames: " + string.Join(", ", names.Select((n, i) => $"{i}:{n}" + (durations[i].Length > 0 ? $"[dur:{durations[i]}]" : ""))));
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
            if (mergedWarns.Count == 0 || t - mergedWarns[^1] >= 0.06) mergedWarns.Add(t);   // 60ms：连招逐段红圈(段距 80~150ms)必须分段保留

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
