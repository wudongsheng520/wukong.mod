using Mono.Cecil;
using Mono.Cecil.Cil;

// 通用探针：在 GameDll 中按关键字找类型，dump 字段/属性/方法签名。
// 用法:
//   dotnet run -- <关键字> [dll名过滤] [--il] [--dump] [--refs] [<GameDll目录>]
//   --il     : 额外 dump 方法体内的字符串字面量和被调用方法名
//   --dump   : dump 所有类型名（忽略关键字，配合 dll 过滤用）
//   --refs   : 扫描所有方法体，找"调用/引用含关键字的方法"的位置（调用方）
//   末位可选参数 <GameDll目录>：覆盖默认路径（2026-08-12 支持本地路径）
if (args.Length == 0)
{
    Console.WriteLine("用法: dotnet run -- <关键字> [dll名过滤] [--il|--dump|--refs] [<GameDll目录>]");
    return;
}
string keyword = args[0];
string? dllFilter = args.FirstOrDefault(a => !a.StartsWith("--") && a != keyword);
string? dllDirArg = args.LastOrDefault(a => !a.StartsWith("--") && a != keyword && a != dllFilter);
string dllDir = dllDirArg ?? @"E:\kaifa\BlackMyth-A11y\csharp\B1CSharpLoader\GameDll";
bool refsMode = args.Contains("--refs");
bool dumpIl = args.Contains("--il");
bool dumpDisasm = args.Contains("--disasm");
bool dumpAll = args.Contains("--dump");

if (refsMode)
{
    foreach (var dll in Directory.GetFiles(dllDir, "*.dll"))
    {
        if (dllFilter != null && !Path.GetFileName(dll).Contains(dllFilter, StringComparison.OrdinalIgnoreCase)) continue;
        AssemblyDefinition asm;
        try { asm = AssemblyDefinition.ReadAssembly(dll); }
        catch { continue; }
        ScanRefsRecursive(asm.MainModule.Types, Path.GetFileName(dll));
        asm.Dispose();
    }
    return;
}

foreach (var dll in Directory.GetFiles(dllDir, "*.dll"))
{
    if (dllFilter != null && !Path.GetFileName(dll).Contains(dllFilter, StringComparison.OrdinalIgnoreCase)) continue;
    AssemblyDefinition asm;
    try { asm = AssemblyDefinition.ReadAssembly(dll); }
    catch { continue; }

    DumpTypeRecursive(asm.MainModule.Types, 0, Path.GetFileName(dll));
    asm.Dispose();
}

void DumpTypeRecursive(IEnumerable<TypeDefinition> types, int depth, string dllName)
{
    foreach (var t in types)
    {
        bool hit = dumpAll || t.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase)
                            || t.FullName.Contains(keyword, StringComparison.OrdinalIgnoreCase);
        if (hit && depth == 0) Console.WriteLine($"┌─ {dllName}");
        if (hit)
        {
            Console.WriteLine($"=== {t.FullName} (vis={Vis(t)}, base={t.BaseType?.FullName}, static={(t.IsAbstract && t.IsSealed)}, enum={t.IsEnum}) ===");
            foreach (var f in t.Fields)
                Console.WriteLine($"  F {(f.IsPublic ? "public" : f.IsAssembly ? "internal" : f.IsPrivate ? "private" : "other")} {FormatType(f.FieldType)} {f.Name} = {(f.HasConstant ? f.Constant : "")}");
            foreach (var p in t.Properties)
                Console.WriteLine($"  P {FormatType(p.PropertyType)} {p.Name}");
            foreach (var m in t.Methods)
            {
                var ps = string.Join(",", m.Parameters.Select(p => $"{FormatType(p.ParameterType)} {p.Name}"));
                Console.WriteLine($"  M {(m.IsPublic ? "public" : m.IsAssembly ? "internal" : m.IsPrivate ? "private" : "other")} {(m.IsStatic ? "static " : "")}{FormatType(m.ReturnType)} {m.Name}({ps})");
                if (dumpIl && m.HasBody)
                {
                    var strs = m.Body.Instructions.Where(i => i.OpCode == OpCodes.Ldstr)
                        .Select(i => (string)i.Operand).Distinct().Take(200).ToList();
                    var calls = m.Body.Instructions.Where(i => i.OpCode == OpCodes.Call || i.OpCode == OpCodes.Callvirt)
                        .Select(i => i.Operand as MethodReference)
                        .Where(mr => mr != null)
                        .Select(mr => FormatType(mr!.DeclaringType) + "." + mr.Name)
                        .Distinct().Take(60).ToList();
                    if (strs.Count > 0) Console.WriteLine($"      ldstr: {string.Join(" | ", strs)}");
                    if (calls.Count > 0) Console.WriteLine($"      calls: {string.Join(", ", calls)}");
                }
                if (dumpDisasm && m.HasBody)
                {
                    Console.WriteLine($"      --- IL {m.Name} ---");
                    foreach (var ins in m.Body.Instructions)
                        Console.WriteLine($"        {ins.Offset:X4} {ins.OpCode.Name,-12} {FormatOperand(ins.Operand)}");
                }
            }
        }
        if (t.HasNestedTypes) DumpTypeRecursive(t.NestedTypes, depth + 1, dllName);
    }
}

void ScanRefsRecursive(IEnumerable<TypeDefinition> types, string dllName)
{
    foreach (var t in types)
    {
        foreach (var m in t.Methods)
        {
            if (m == null || !m.HasBody) continue;
            foreach (var instr in m.Body.Instructions)
            {
                if (instr.Operand is MethodReference mr &&
                    (mr.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase) ||
                     mr.DeclaringType?.Name.Contains(keyword, StringComparison.OrdinalIgnoreCase) == true))
                {
                    Console.WriteLine($"{dllName}: {t.FullName}.{m.Name} → {mr.DeclaringType?.Name}.{mr.Name}");
                }
            }
        }
        if (t.HasNestedTypes) ScanRefsRecursive(t.NestedTypes, dllName);
    }
}

string Vis(TypeDefinition t)
    => t.IsPublic || t.IsNestedPublic ? "public"
     : t.IsNotPublic || t.IsNestedAssembly ? "internal"
     : t.IsNestedPrivate ? "private"
     : t.IsNestedFamily ? "protected"
     : "other";

string FormatType(TypeReference tr)
{
    if (tr is GenericInstanceType gi)
        return $"{tr.Name}<{string.Join(",", gi.GenericArguments.Select(FormatType))}>";
    return tr.FullName;
}

string FormatOperand(object? op)
{
    switch (op)
    {
        case null: return "";
        case string s: return "\"" + s + "\"";
        case MethodReference mr: return FormatType(mr.DeclaringType) + "." + mr.Name;
        case FieldReference fr: return FormatType(fr.DeclaringType) + "." + fr.Name;
        case Instruction ins: return "IL_" + ins.Offset.ToString("X4");
        default: return op.ToString() ?? "";
    }
}
