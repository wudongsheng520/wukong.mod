// ImcDump —— 把《黑神话：悟空》pak 里的 EnhancedInput「输入映射上下文」(IMC_*.uasset) 摊平成可读文本。
//
// 为什么要它：GSUI（界面）动作名只存在于 IMC 资产里，DLL 里只有 GSUIActionEn 枚举和 OnInput* 处理函数，
//             「哪个键 → 哪个动作」这一层只能从 IMC 读出来。
//
// 用法:
//   E:\dotnet10\dotnet.exe run -c Release -- <名字过滤> [--json <输出文件>]
//   例:  ... -- IMC_BattleMap
//        ... -- IMC_GSUI
//        ... -- IMC                  # 全部
//
// 依赖:
//   - Wukong_Release.usmap（本目录，随仓库）
//   - oo2core_9_win64.dll（本目录，gitignore）——只有 Oodle 压缩的条目才需要；
//     缺它时那一类条目会报 "Oodle decompression failed"，其它条目照常能读（实测 IMC_BattleMap 可读）。
using System.Collections;
using System.Reflection;
using System.Text;
using System.Text.Json;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.MappingsProvider;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Assets.Objects.Properties;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Versions;

Console.OutputEncoding = Encoding.UTF8;

const string PakDir = @"E:\Steam\steamapps\common\BlackMythWukong\b1\Content\Paks";
const string AesKey = "A896068444F496956900542A215367688B49B19C2537FCD2743D8585BA1EB128";

string filter = args.FirstOrDefault(a => !a.StartsWith("--")) ?? "IMC";
string? jsonOut = null;
int ji = Array.FindIndex(args, a => a == "--json");
if (ji >= 0 && ji + 1 < args.Length) jsonOut = args[ji + 1];

string usmap = FindUp("Wukong_Release.usmap");
Console.WriteLine($"usmap: {usmap}");

var prov = new DefaultFileProvider(PakDir, SearchOption.TopDirectoryOnly, false, new VersionContainer(EGame.GAME_BlackMythWukong));
prov.Initialize();
prov.SubmitKey(new FGuid(), new FAesKey(AesKey));
prov.MappingsContainer = new FileUsmapTypeMappingsProvider(usmap);

var hits = prov.Files.Keys
    .Where(p => p.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)
             && Path.GetFileNameWithoutExtension(p).Contains(filter, StringComparison.OrdinalIgnoreCase))
    .OrderBy(p => p, StringComparer.Ordinal).ToList();
Console.WriteLine($"匹配资产: {hits.Count}");

var results = new List<object>();
int ok = 0, fail = 0;

foreach (var path in hits)
{
    string name = Path.GetFileNameWithoutExtension(path);
    try
    {
        var pkg = prov.LoadPackageAsync(path).GetAwaiter().GetResult();
        var maps = new List<object>();
        foreach (var obj in pkg.GetExports())
        {
            var prop = obj.Properties.FirstOrDefault(p => p.Name.Text == "Mappings");
            if (prop == null) continue;
            if (prop.Tag is not ArrayProperty arr) continue;
            int i = 0;
            foreach (var elem in arr.Value.Properties)
            {
                i++;
                var fields = new Dictionary<string, string>();
                Walk(elem, fields);
                maps.Add(new { idx = i, fields });
            }
        }
        ok++;
        Console.WriteLine($"### {name}  ({maps.Count} 条映射)");
        int n = 0;
        foreach (var m in maps)
        {
            var d = (Dictionary<string, string>)((dynamic)m).fields;
            n++;
            string a = d.TryGetValue("Action", out var av) ? av : "?";
            string k = d.TryGetValue("Key", out var kv) ? kv : "?";
            Console.WriteLine($"  [{n}] {k,-34} -> {a}");
            foreach (var extra in d)
                if (extra.Key != "Action" && extra.Key != "Key")
                    Console.WriteLine($"        {extra.Key} = {extra.Value}");
        }
        results.Add(new { asset = name, path, mappings = maps });
    }
    catch (Exception ex)
    {
        fail++;
        Console.WriteLine($"### {name}  <失败> {Short(ex.Message)}");
        results.Add(new { asset = name, path, error = Short(ex.Message) });
    }
}

Console.WriteLine($"\n完成: 成功 {ok} / 失败 {fail}（失败多为缺 oo2core_9_win64.dll 的 Oodle 条目）");

if (jsonOut != null)
{
    File.WriteAllText(jsonOut, JsonSerializer.Serialize(results, new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }), new UTF8Encoding(false));
    Console.WriteLine($"JSON 已写入: {jsonOut}");
}

// ---------- helpers ----------

static string Short(string s) => s.Length > 120 ? s[..120] : s;

string FindUp(string name)
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    for (int i = 0; i < 8 && dir != null; i++, dir = dir.Parent)
    {
        var p = Path.Combine(dir.FullName, name);
        if (File.Exists(p)) return p;
    }
    // 并列工具目录（usmap 放在 PakPeek 下，随仓库提交，不重复拷贝）
    foreach (var sibling in new[] { @"E:\mod\tools\PakPeek\", @"E:\mod\csharp\B1CSharpLoader\GameDll\" })
    {
        var p = Path.Combine(sibling, name);
        if (File.Exists(p)) return p;
    }
    return name;
}

// 把一条映射（FEnhancedActionKeyMapping 结构）摊平成 字段名 → 值
void Walk(object? node, Dictionary<string, string> into, string prefix = "", int depth = 0)
{
    if (node == null || depth > 6) return;

    List<FPropertyTag>? props = node is FPropertyTagType t ? GetPropertiesOfTag(t) : GetProperties(node);

    if (props != null && props.Count > 0)
    {
        foreach (var p in props)
        {
            string nm = prefix.Length == 0 ? p.Name.Text : prefix + "." + p.Name.Text;

            if (p.Tag is ArrayProperty ap)
            {
                int i = 0;
                foreach (var e in ap.Value.Properties)
                {
                    i++;
                    Walk(e, into, $"{nm}[{i}]", depth + 1);
                    if (i >= 16) break;
                }
                if (i == 0) into[nm] = "[]";
                continue;
            }

            var inner = GetPropertiesOfTag(p.Tag);
            if (inner != null && inner.Count > 0)
                Walk(p.Tag, into, nm, depth + 1);
            else
                into[nm] = ValueOf(p.Tag);
        }
        return;
    }

    if (node is FPropertyTagType leaf)
        into[prefix.Length == 0 ? "(value)" : prefix] = ValueOf(leaf);
}

List<FPropertyTag>? GetProperties(object node)
{
    if (node is FPropertyTag pt) return GetPropertiesOfTag(pt.Tag);

    var t = node.GetType();
    object? val = null;
    var pi = t.GetProperty("Properties", BindingFlags.Public | BindingFlags.Instance);
    if (pi != null) val = pi.GetValue(node);
    if (val == null)
    {
        var fi = t.GetField("Properties", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        if (fi != null) val = fi.GetValue(node);
    }
    if (val is IEnumerable en)
    {
        var list = new List<FPropertyTag>();
        foreach (var x in en) if (x is FPropertyTag f) list.Add(f);
        if (list.Count > 0) return list;
    }
    return null;
}

List<FPropertyTag>? GetPropertiesOfTag(FPropertyTagType? tag)
{
    if (tag is not StructProperty sp || sp.Value == null) return null;
    var st = StructTypeOf(sp);
    if (st != null)
    {
        var p = GetProperties(st);
        if (p != null) return p;
    }
    return GetProperties(sp.Value);
}

// StructProperty.Value 是 FScriptStruct 包装，真正的结构体在它的 StructType 字段里
object? StructTypeOf(StructProperty sp)
{
    if (sp.Value == null) return null;
    var fi = sp.Value.GetType().GetField("StructType",
        BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
    return fi?.GetValue(sp.Value);
}

// 定型结构（如 FKey）：不是 FStructFallback，直接反射它的简单成员
string DescribeTypedStruct(StructProperty sp)
{
    var st = StructTypeOf(sp) ?? sp.Value;
    if (st == null) return "null";
    var parts = new List<string>();
    var t = st.GetType();
    foreach (var p in t.GetProperties(BindingFlags.Public | BindingFlags.Instance))
    {
        if (p.GetIndexParameters().Length > 0) continue;
        try
        {
            var v = p.GetValue(st);
            if (v == null) continue;
            var s = v.ToString();
            if (s != null && s.Length < 80) parts.Add($"{p.Name}={s}");
        }
        catch { }
    }
    foreach (var f in t.GetFields(BindingFlags.Public | BindingFlags.Instance))
    {
        try
        {
            var v = f.GetValue(st);
            if (v == null) continue;
            var s = v.ToString();
            if (s != null && s.Length < 80) parts.Add($"{f.Name}={s}");
        }
        catch { }
    }
    return parts.Count > 0 ? string.Join(", ", parts) : (st.ToString() ?? "null");
}

string ValueOf(FPropertyTagType? tag)
{
    if (tag == null) return "null";
    if (tag is ObjectProperty op) return NameOfIndex(op.Value);
    if (tag is NameProperty np) return np.Value.Text;
    if (tag is BoolProperty bp) return bp.Value.ToString();
    if (tag is StructProperty sp2)
        return DescribeTypedStruct(sp2);
    if (tag is EnumProperty ep) return ep.Value.Text;
    try { return tag.ToString() ?? "null"; } catch { return "<err>"; }
}

string NameOfIndex(object? v)
{
    if (v == null) return "null";
    var t = v.GetType();
    foreach (var nm in new[] { "Name", "ObjectName" })
    {
        var p = t.GetProperty(nm, BindingFlags.Public | BindingFlags.Instance);
        if (p?.GetValue(v) is string s && s.Length > 0) return Trim(s);
    }
    foreach (var nm in new[] { "ResolvedObject", "Object" })
    {
        var p = t.GetProperty(nm, BindingFlags.Public | BindingFlags.Instance);
        var inner = p?.GetValue(v);
        if (inner != null)
        {
            var ip = inner.GetType().GetProperty("Name", BindingFlags.Public | BindingFlags.Instance);
            if (ip?.GetValue(inner) is string s2 && s2.Length > 0) return Trim(s2);
            return Trim(inner.ToString() ?? "?");
        }
    }
    return Trim(v.ToString() ?? "?");
}

string Trim(string s)
{
    if (s.Contains('.')) s = s[(s.LastIndexOf('.') + 1)..];
    if (s.Contains('/')) s = s[(s.LastIndexOf('/') + 1)..];
    return s;
}
