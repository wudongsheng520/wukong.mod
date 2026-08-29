// 死代码扫描器：加载 WkAccess.dll，统计每个类型成员（方法/字段/属性）的引用次数。
// 引用来源：① 方法体 IL 中的 MethodRef/FieldRef/PropertyRef ② 字符串字面量（反射安全网，
// 防 GetMethod("X")/nameof(X)/Harmony 属性字符串 被误判）。
// 用法: dotnet run -- <dll路径>
using System;
using System.Collections.Generic;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

string dllPath = args.Length > 0 ? args[0] : @"E:\kaifa\BlackMyth-A11y\csharp\WkAccess\bin\Debug\net472\WkAccess.dll";
var asm = AssemblyDefinition.ReadAssembly(dllPath);

// 收集本程序集类型名集合（判断引用是否为程序集内部类型）
var ownTypes = new HashSet<string>(StringComparer.Ordinal);
foreach (var t in asm.MainModule.Types) CollectNames(t, ownTypes);

// WkAccess 自身定义的成员名（只对这些报死代码）
var ownMethods = new HashSet<string>(StringComparer.Ordinal);
var ownFields = new HashSet<string>(StringComparer.Ordinal);
var ownProps = new HashSet<string>(StringComparer.Ordinal);
foreach (var t in asm.MainModule.Types) CollectOwnMembers(t);

void CollectOwnMembers(TypeDefinition t)
{
    if (!ownTypes.Contains(t.Name)) return;
    foreach (var m in t.Methods) if (!m.IsConstructor && !m.IsGetter && !m.IsSetter && !m.IsAddOn && !m.IsRemoveOn) ownMethods.Add(m.Name);
    foreach (var f in t.Fields) ownFields.Add(f.Name);
    foreach (var p in t.Properties) ownProps.Add(p.Name);
    if (t.HasNestedTypes) foreach (var nt in t.NestedTypes) CollectOwnMembers(nt);
}

// 统计: 成员名 -> 引用次数（方法名/字段名/属性名分开统计）
var methodRefs = new Dictionary<string, int>(StringComparer.Ordinal);
var fieldRefs = new Dictionary<string, int>(StringComparer.Ordinal);
var propRefs = new Dictionary<string, int>(StringComparer.Ordinal);
var stringLiterals = new Dictionary<string, int>(StringComparer.Ordinal);

foreach (var t in asm.MainModule.Types) ScanType(t);

void ScanType(TypeDefinition t)
{
    foreach (var m in t.Methods)
        if (m.HasBody) ScanBody(m.Body);
    if (t.HasNestedTypes) foreach (var nt in t.NestedTypes) ScanType(nt);
}

void ScanBody(MethodBody body)
{
    foreach (var ins in body.Instructions)
    {
        if (ins.Operand is MethodReference mr) Inc(methodRefs, mr.Name);
        else if (ins.Operand is FieldReference fr) Inc(fieldRefs, fr.Name);
        else if (ins.Operand is PropertyReference pr) Inc(propRefs, pr.Name);
        else if (ins.Operand is string s && s.Length > 0) Inc(stringLiterals, s);
        else if (ins.Operand is Instruction[]) { /* 无 */ }
    }
    // 异常处理器里的变量不算引用
}

void CollectNames(TypeDefinition t, HashSet<string> set)
{
    set.Add(t.Name);
    if (t.HasNestedTypes) foreach (var nt in t.NestedTypes) CollectNames(nt, set);
}

void Inc(Dictionary<string, int> d, string k)
{
    d.TryGetValue(k, out var v);
    d[k] = v + 1;
}

// ── 输出 ──
WriteLine($"[DEBUG] 方法ref={methodRefs.Count} 字段ref={fieldRefs.Count} 属性ref={propRefs.Count} 字符串={stringLiterals.Count} 内部类型={ownTypes.Count}");
var skipNames = new HashSet<string>(StringComparer.Ordinal)
{
    // 编译器生成的成员
    "get_", "set_", "add_", "remove_", "Invoke", "MoveNext", "Dispose",
    ".ctor", ".cctor", "Main", "<Module>", "GetType", "ToString",
    // 与游戏交互的既有泛用方法（引用在游戏侧/框架侧，字符串里未必有）
    "Init", "DeInit", "RegisterAll", "NotifyEnter", "NotifyLeave", "OnTick",
    "Update", "Extract", "Register", "GetItemId", "GetEquipId", "Equals",
};

void Dump(ICollection<KeyValuePair<string, int>> dict, string kind, HashSet<string> own, HashSet<string> defined)
{
    var low = dict.Where(kv => kv.Value == 0
        && defined.Contains(kv.Key)
        && !skipNames.Contains(kv.Key)
        && kv.Key != "<Module>").ToList();
    if (low.Count == 0) { WriteLine($"[{kind}] 无低引用"); return; }
    WriteLine($"[{kind}] 低引用候选 ({low.Count}):  refs / 字符串字面量引用 / 名称");
    foreach (var kv in low.OrderBy(k => k.Value))
    {
        var sl = stringLiterals.TryGetValue(kv.Key, out var n) ? $"str={n}" : "str=0";
        WriteLine($"   {kv.Value}  {sl}  {kv.Key}");
    }
}

void WriteLine(string s) => Console.WriteLine(s);

Dump(methodRefs, "方法", ownTypes, ownMethods);
Dump(fieldRefs, "字段", ownTypes, ownFields);
Dump(propRefs, "属性", ownTypes, ownProps);

Console.WriteLine("-- 字符串字面量中含内部成员名的（反射引用，勿删）--");
foreach (var sl in stringLiterals.OrderBy(kv => kv.Key))
{
    if (ownTypes.Contains(sl.Key) || sl.Key.StartsWith("BI_") || sl.Key.StartsWith("BUI_")
        || sl.Key.StartsWith("Txt") || sl.Key.StartsWith("Get") || sl.Key.StartsWith("On")
        || sl.Key.StartsWith("Evt") || sl.Key.Contains("_Implementation"))
    {
        Console.WriteLine($"   {sl.Key} x{sl.Value}");
    }
}
