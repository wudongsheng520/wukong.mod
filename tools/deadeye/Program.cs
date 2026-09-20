using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DeadEye;

/// <summary>
/// WkAccess 死代码分析器：基于 Roslyn 语义模型，从入口（Mod 生命周期 + Harmony Patch 目标 + 公共 API）
/// 做可达性分析，报告不可达的私有/内部成员、只写未读字段等。
/// 用法: DeadEye.exe [源码目录] [输出路径]
/// </summary>
internal static class Program
{
    static string Src = @"E:\mod\wukong.mod\csharp\WkAccess";
    static string Out = @"E:\mod\wukong.mod\tools\deadeye\report.txt";

    const string GameDll = @"E:\mod\wukong.mod\csharp\B1CSharpLoader\GameDll";
    const string BinOut = @"E:\mod\wukong.mod\csharp\WkAccess\bin\Debug\net472";
    const string Nupkg = @"C:\Users\32477\.nuget\packages";
    const string Net472Ref = @"C:\Users\32477\.nuget\packages\microsoft.netframework.referenceassemblies.net472\1.0.3\build\.NETFramework\v4.7.2";
    const string SdkRoslyn = @"C:\Users\32477\.dotnet\sdk\8.0.425\Roslyn\bincore";

    static int Main(string[] args)
    {
        if (args.Length > 0) Src = args[0];
        if (args.Length > 1) Out = args[1];

        var files = Directory.GetFiles(Src, "*.cs", SearchOption.AllDirectories)
            .Where(f => f.IndexOf(@"\obj\", StringComparison.OrdinalIgnoreCase) < 0)
            .Where(f => f.IndexOf(@"\bin\", StringComparison.OrdinalIgnoreCase) < 0)
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var genMeta = Path.Combine(Src, @"obj\Debug\net472\BuildMeta.g.cs");
        if (File.Exists(genMeta)) files.Add(genMeta);

        var trees = new List<SyntaxTree>();
        var parseOpts = new CSharpParseOptions(LanguageVersion.Latest);
        foreach (var f in files)
            trees.Add(CSharpSyntaxTree.ParseText(File.ReadAllText(f), parseOpts, path: f));

        var refs = new List<MetadataReference>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var bad = new[] { "System.EnterpriseServices.Wrapper.dll", "System.EnterpriseServices.Thunk.dll" };
        void AddRef(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            if (bad.Contains(Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)) return;
            if (!seen.Add(Path.GetFileName(path))) return;
            try { refs.Add(MetadataReference.CreateFromFile(path)); }
            catch (Exception ex) { Console.Error.WriteLine($"[ref skip] {Path.GetFileName(path)}: {ex.Message}"); }
        }

        foreach (var f in Directory.GetFiles(Net472Ref, "*.dll")) AddRef(f);
        foreach (var f in Directory.GetFiles(Path.Combine(Net472Ref, "Facades"), "*.dll")) AddRef(f);
        foreach (var f in Directory.GetFiles(GameDll, "*.dll")) AddRef(f);
        foreach (var f in Directory.GetFiles(BinOut, "*.dll")) AddRef(f);
        foreach (var pkg in new[] { "system.memory", "lib.harmony", "sharpdx", "sharpdx.xinput", "b1csharploader.modbase", "naudio" })
        {
            var dir = Path.Combine(Nupkg, pkg);
            if (!Directory.Exists(dir)) continue;
            foreach (var f in Directory.GetFiles(dir, "*.dll", SearchOption.AllDirectories))
                if (f.IndexOf(@"\lib\", StringComparison.OrdinalIgnoreCase) >= 0 || f.IndexOf(@"\ref\", StringComparison.OrdinalIgnoreCase) >= 0)
                    AddRef(f);
        }
        AddRef(Path.Combine(SdkRoslyn, "Microsoft.CodeAnalysis.dll"));

        var comp = CSharpCompilation.Create("WkAccessAnalysis", trees, refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
                allowUnsafe: false, nullableContextOptions: NullableContextOptions.Enable));

        var errors = comp.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        Console.WriteLine($"文件: {trees.Count}  引用: {refs.Count}  编译错误: {errors.Count}");
        foreach (var e in errors.Take(30)) Console.WriteLine("  " + e.ToString());

        var engine = new Analysis(comp);
        var report = engine.Run();
        File.WriteAllText(Out, report, new UTF8Encoding(false));
        Console.WriteLine($"报告: {Out}  ({report.Length} 字符)");
        return 0;
    }

    internal sealed class Analysis
    {
        readonly CSharpCompilation _comp;
        readonly List<ISymbol> _all = new();
        readonly HashSet<ISymbol> _allSet = new(SymbolEqualityComparer.Default);
        readonly Dictionary<ISymbol, List<Ref>> _allRefs = new(SymbolEqualityComparer.Default);   // 全部引用
        readonly Dictionary<ISymbol, List<Ref>> _readRefs = new(SymbolEqualityComparer.Default);  // 只算"读取/调用"
        readonly Dictionary<ISymbol, List<Location>> _locs = new(SymbolEqualityComparer.Default);
        readonly HashSet<ISymbol> _roots = new(SymbolEqualityComparer.Default);
        readonly List<string> _notes = new();

        internal Analysis(CSharpCompilation comp) => _comp = comp;

        internal sealed class Ref
        {
            public ISymbol Target;
            public ISymbol From;
            public string Kind;
        }

        internal string Run()
        {
            var sb = new StringBuilder();
            foreach (var tree in _comp.SyntaxTrees) Collect(tree);
            ComputeReachability();

            var dead = _all.Where(s => !_roots.Contains(s) && !Reachable.Contains(s)).ToList();
            Console.WriteLine($"[diag] 声明总数={_all.Count} 入口={_roots.Count} 可达={Reachable.Count} 不可达={dead.Count}");
            foreach (var g in dead.GroupBy(d => d.Kind).OrderByDescending(g => g.Count()))
                Console.WriteLine($"[diag]   不可达 {g.Key,-12} = {g.Count()}");
            foreach (var g in _all.GroupBy(d => d.Kind).OrderByDescending(g => g.Count()))
                Console.WriteLine($"[diag]   全部   {g.Key,-12} = {g.Count()}   (其中可达 {g.Count(x => Reachable.Contains(x))})");
            foreach (var m in _all.OfType<IMethodSymbol>().Where(x => x.MethodKind == MethodKind.Ordinary).Take(5))
                Console.WriteLine($"[diag]   样例方法 {Short(m)} 可达={Reachable.Contains(m)} 引用数={(_allRefs.TryGetValue(m, out var rr) ? rr.Count : -1)} 位置={Loc(m)}");
            Console.WriteLine("[diag] 可达类型名: " + string.Join(", ",
                _all.OfType<INamedTypeSymbol>().Where(t => Reachable.Contains(t)).Select(t => t.Name).OrderBy(x => x)));
            foreach (var t in _all.OfType<INamedTypeSymbol>().Where(t => Reachable.Contains(t)).OrderBy(t => t.Name).Take(0))
            {
                var rl = _allRefs.TryGetValue(t, out var rr2) ? rr2 : new List<Ref>();
                Console.WriteLine($"[diag]   类型 {t.Name}: 引用数={rl.Count} 来源={string.Join(",", rl.Select(x => x.From == null ? "?" : Short(x.From) + "/" + x.Kind).Distinct().Take(6))}");
            }
            var writeOnly = _all.OfType<IFieldSymbol>()
                .Where(f => Reachable.Contains(f) && !f.IsImplicitlyDeclared
                            && _readRefs.TryGetValue(f, out var r) && r.Count > 0
                            && r.All(x => x.Kind == "Write"))
                .ToList();

            var deadMethods = dead.OfType<IMethodSymbol>()
                .Where(m => m.MethodKind is MethodKind.Ordinary or MethodKind.ExplicitInterfaceImplementation)
                .Where(m => !m.IsImplicitlyDeclared).ToList();
            var deadFields = dead.OfType<IFieldSymbol>().Where(f => !f.IsImplicitlyDeclared).ToList();
            var deadProps = dead.OfType<IPropertySymbol>().Where(p => !p.IsImplicitlyDeclared).ToList();
            var deadEvents = dead.OfType<IEventSymbol>().Where(e => !e.IsImplicitlyDeclared).ToList();
            var deadTypes = dead.OfType<INamedTypeSymbol>().Where(t => !t.IsImplicitlyDeclared).ToList();
            // 类型名全项目只出现一两次 = 除声明处外几乎没被点到（信息项，不一定是死代码）
            var thinTypes = _all.OfType<INamedTypeSymbol>().Where(t => !t.IsImplicitlyDeclared)
                .Select(t => (T: t, N: _allRefs.TryGetValue(t, out var l) ? l.Count : 0))
                .Where(x => x.N <= 1).OrderBy(x => Loc(x.T))
                .Select(x => $"{Loc(x.T)}  {Sig(x.T)}   全项目引用仅 {x.N} 次")
                .ToList();
            var deadParams = dead.OfType<IParameterSymbol>().Where(p =>
                p.ContainingSymbol is IMethodSymbol mm && mm.DeclaredAccessibility == Accessibility.Private
                && mm.MethodKind == MethodKind.Ordinary
                && !mm.GetAttributes().Any(a => (a.AttributeClass?.Name ?? "").StartsWith("Harmony"))
                && !mm.IsOverride).ToList();

            sb.AppendLine("================================================================");
            sb.AppendLine(" WkAccess 死代码可达性分析报告");
            sb.AppendLine($" 时间: {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            sb.AppendLine($" 源码文件: {_comp.SyntaxTrees.Count()}   待判定符号: {_all.Count}   不可达: {dead.Count}");
            sb.AppendLine("================================================================");

            Section(sb, "A. 不可达方法", deadMethods.OrderBy(Loc)
                .Select(m => $"{Loc(m)}  {Sig(m)}   [{RefSummary(m)}]"));
            Section(sb, "B. 不可达字段", deadFields.OrderBy(Loc)
                .Select(f => $"{Loc(f)}  {Sig(f)}   [{RefSummary(f)}]"));
            Section(sb, "C. 只写未读字段 (赋值了但从不读)", writeOnly.OrderBy(Loc)
                .Select(f => $"{Loc(f)}  {Sig(f)}   [{RefSummary(f)}]"));
            Section(sb, "D. 不可达属性", deadProps.OrderBy(Loc)
                .Select(p => $"{Loc(p)}  {Sig(p)}   [{RefSummary(p)}]"));
            Section(sb, "E. 不可达事件", deadEvents.OrderBy(Loc)
                .Select(e => $"{Loc(e)}  {Sig(e)}   [{RefSummary(e)}]"));
            Section(sb, "F. 不可达类型", deadTypes.OrderBy(Loc)
                .Select(t => $"{Loc(t)}  {Sig(t)}   [{RefSummary(t)}]"));
            Section(sb, "G. 私有方法里没用到的参数 (仅提示)", deadParams.OrderBy(Loc).Take(300)
                .Select(p => $"{Loc(p)}  {Sig(p)}"));

            // H. 对外可见但工程内零引用：删不掉（游戏/加载器/反射可能用），仅供人工判断
            bool PubVisible(ISymbol s) => s.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal
                                          or Accessibility.Protected or Accessibility.ProtectedOrInternal;
            bool HasAnyRef(ISymbol s) => _allRefs.TryGetValue(s, out var l) && l.Count > 0;
            var pubUnref = _all
                .Where(s => PubVisible(s) && !HasAnyRef(s) && !s.IsImplicitlyDeclared)
                .Where(s => s is IMethodSymbol { MethodKind: MethodKind.Ordinary } or IFieldSymbol or IPropertySymbol or IEventSymbol)
                .OrderBy(Loc)
                .Select(s => $"{Loc(s)}  {Sig(s)}   [对外可见, 工程内零引用]")
                .ToList();
            Section(sb, "H. 对外可见但工程内零引用 (删前须确认非反射/框架入口)", pubUnref);

            // I. 隐藏 static 候选：非 static 方法但从不触碰实例状态
            var staticCand = _all.OfType<IMethodSymbol>()
                .Where(m => !m.IsStatic && m.MethodKind == MethodKind.Ordinary
                            && m.DeclaredAccessibility == Accessibility.Private
                            && !m.IsImplicitlyDeclared
                            && m.ContainingType is { IsStatic: false }
                            && !m.ContainingType.AllInterfaces.Any()
                            && m.ContainingType.BaseType?.SpecialType == SpecialType.System_Object
                            && !m.GetAttributes().Any(a => (a.AttributeClass?.Name ?? "").StartsWith("Harmony"))
                            && m.Parameters.All(p => !p.Name.StartsWith("__") && !p.Name.StartsWith("___"))
                            && !m.IsOverride && !m.IsVirtual && !m.IsAbstract
                            && TouchesInstance(m) == false)
                .OrderBy(Loc)
                .Select(m => $"{Loc(m)}  {Sig(m)}   [不涉实例状态，可改 static]")
                .ToList();
            Section(sb, "I. 可改 static 的私有实例方法", staticCand);
            Section(sb, "J. 被引用≤1次的类型 (信息项)", thinTypes);

            var privInst = _all.OfType<IMethodSymbol>()
                .Where(m => !m.IsStatic && m.MethodKind == MethodKind.Ordinary && m.DeclaredAccessibility == Accessibility.Private)
                .ToList();
            Console.WriteLine($"[diag] 私有实例方法={privInst.Count}  其中不涉实例状态={privInst.Count(TouchesInstance)}");
            foreach (var m in privInst)
                Console.WriteLine($"[diag]   {Loc(m)} {Short(m)} 类型接口={m.ContainingType.AllInterfaces.Length} 基类={m.ContainingType.BaseType?.Name} 触碰实例={TouchesInstance(m)}");
            if (_notes.Count > 0)
            {
                sb.AppendLine();
                sb.AppendLine("---- 分析器备注 ----");
                foreach (var n in _notes.Distinct()) sb.AppendLine("  " + n);
            }
            return sb.ToString();
        }

        static void Section(StringBuilder sb, string title, IEnumerable<string> lines)
        {
            var list = lines.ToList();
            sb.AppendLine();
            sb.AppendLine($"### {title}  —— {list.Count} 项");
            foreach (var l in list) sb.AppendLine("  " + l);
        }

        string RefSummary(ISymbol s)
        {
            if (!_allRefs.TryGetValue(s, out var rs) || rs.Count == 0) return "全项目零引用";
            var byKind = rs.GroupBy(r => r.Kind).Select(g => $"{g.Key}×{g.Count()}");
            var froms = rs.Select(r => r.From == null ? "<无>" : Short(r.From)).Distinct().Take(4);
            return $"引用[{string.Join(",", byKind)}] ← {string.Join(", ", froms)}";
        }

        static string Short(ISymbol s) => s switch
        {
            IMethodSymbol m => (m.ContainingType?.Name ?? "?") + "." + m.Name,
            _ => (s.ContainingType?.Name is string ct ? ct + "." : "") + s.Name,
        };

        string Loc(ISymbol s)
        {
            if (!_locs.TryGetValue(s, out var ls) || ls.Count == 0) return "(无位置)           ";
            var span = ls[0].GetLineSpan();
            return $"{Path.GetFileName(span.Path),-28}:{span.StartLinePosition.Line + 1,-5}";
        }

        string Sig(ISymbol s)
        {
            switch (s)
            {
                case IMethodSymbol m:
                    var ps = string.Join(", ", m.Parameters.Select(p => p.Type.Name + " " + p.Name));
                    return $"{Vis(m)} {(m.IsStatic ? "static " : "")}{m.ReturnType.Name} {m.Name}({ps})";
                case IFieldSymbol f:
                    return $"{Vis(f)} {(f.IsStatic ? "static " : "")}{(f.IsConst ? "const " : f.IsReadOnly ? "readonly " : "")}{f.Type.Name} {f.Name}";
                case IPropertySymbol p:
                    return $"{Vis(p)} {(p.IsStatic ? "static " : "")}{p.Type.Name} {p.Name} {{ {(p.GetMethod != null ? "get; " : "")}{(p.SetMethod != null ? "set; " : "")}}}";
                case IEventSymbol e:
                    return $"{Vis(e)} event {e.Type.Name} {e.Name}";
                case INamedTypeSymbol t:
                    return $"{Vis(t)} {(t.IsStatic ? "static " : t.IsAbstract && !t.IsSealed ? "abstract " : t.IsSealed ? "sealed " : "")}{t.TypeKind.ToString().ToLowerInvariant()} {t.Name}";
                case IParameterSymbol par:
                    return $"{par.Type.Name} {par.Name}  (在 {Short(par.ContainingSymbol)})";
                default:
                    return s.ToDisplayString();
            }
        }

        static string Vis(ISymbol s) => s.DeclaredAccessibility switch
        {
            Accessibility.Private => "private",
            Accessibility.Internal => "internal",
            Accessibility.Protected => "protected",
            Accessibility.ProtectedAndInternal => "private protected",
            Accessibility.ProtectedOrInternal => "protected internal",
            _ => "public",
        };

        // ---------- 收集声明 + 引用图 ----------
        void Collect(SyntaxTree tree)
        {
            var model = _comp.GetSemanticModel(tree);
            var root = tree.GetRoot();

            foreach (var node in root.DescendantNodes())
            {
                switch (node)
                {
                    case BaseTypeDeclarationSyntax td: Declare(model.GetDeclaredSymbol(td), node); break;
                    case DelegateDeclarationSyntax dd: Declare(model.GetDeclaredSymbol(dd), node); break;
                    case MethodDeclarationSyntax md: Declare(model.GetDeclaredSymbol(md), node); break;
                    case ConstructorDeclarationSyntax cd: Declare(model.GetDeclaredSymbol(cd), node); break;
                    case DestructorDeclarationSyntax dz: Declare(model.GetDeclaredSymbol(dz), node); break;
                    case OperatorDeclarationSyntax od: Declare(model.GetDeclaredSymbol(od), node); break;
                    case ConversionOperatorDeclarationSyntax cod: Declare(model.GetDeclaredSymbol(cod), node); break;
                    case PropertyDeclarationSyntax pd: Declare(model.GetDeclaredSymbol(pd), node); break;
                    case IndexerDeclarationSyntax ix: Declare(model.GetDeclaredSymbol(ix), node); break;
                    case EventDeclarationSyntax ed: Declare(model.GetDeclaredSymbol(ed), node); break;
                    case EventFieldDeclarationSyntax efd:
                        foreach (var v in efd.Declaration.Variables) Declare(model.GetDeclaredSymbol(v), node);
                        break;
                    case FieldDeclarationSyntax fd:
                        foreach (var v in fd.Declaration.Variables) Declare(model.GetDeclaredSymbol(v), node);
                        break;
                    case EnumMemberDeclarationSyntax em: Declare(model.GetDeclaredSymbol(em), node); break;
                    case ParameterSyntax ps: Declare(model.GetDeclaredSymbol(ps), node); break;
                    case TypeParameterSyntax tp: Declare(model.GetDeclaredSymbol(tp), node); break;
                    case LocalFunctionStatementSyntax lf: Declare(model.GetDeclaredSymbol(lf), node); break;
                    case UsingDirectiveSyntax ud: Declare(model.GetDeclaredSymbol(ud), node); break;
                }
            }

            // 入口：Harmony Patch 类（构造时反射驱动）、ModMain，以及"由外部程序集定义的类型/接口"的宿主
            foreach (var cls in root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>())
            {
                var sym = model.GetDeclaredSymbol(cls) as INamedTypeSymbol;
                if (sym == null) continue;
                bool isPatch = sym.GetAttributes().Any(a => a.AttributeClass?.Name == "HarmonyPatch");
                bool isMain = sym.Name is "WkAccess" or "ModMain" or "BuildInfo";
                if (isPatch || isMain)
                {
                    _roots.Add(sym);
                    foreach (var m in sym.GetMembers()) _roots.Add(m is INamedTypeSymbol nt ? nt.OriginalDefinition : m);
                    continue;
                }

                // 实现了"外部程序集"里的接口 / 继承了外部基类 → 该类型可能被游戏或框架反射调用，整体当入口
                bool externalBoundary = false;
                foreach (var bt in sym.AllInterfaces)
                    if (bt.ContainingAssembly != null && bt.ContainingAssembly.Name != "WkAccessAnalysis") { externalBoundary = true; break; }
                for (var b = sym.BaseType; b != null && !externalBoundary; b = b.BaseType)
                    if (b.ContainingAssembly != null && b.ContainingAssembly.Name != "WkAccessAnalysis"
                        && b.SpecialType != SpecialType.System_Object) externalBoundary = true;
                if (externalBoundary)
                {
                    _roots.Add(sym);
                    foreach (var m in sym.GetMembers()) _roots.Add(m is INamedTypeSymbol nt3 ? nt3.OriginalDefinition : m);
                }
            }
        }

        void Declare(ISymbol s, SyntaxNode node)
        {
            if (s == null) return;
            if (s is INamedTypeSymbol nt) s = nt.OriginalDefinition;
            if (s is IMethodSymbol mm) s = mm.OriginalDefinition;
            if (!_locs.TryGetValue(s, out var ls)) { ls = new List<Location>(); _locs[s] = ls; }
            ls.Add(node.GetLocation());
            if (_allSet.Add(s)) _all.Add(s);
        }

        // ---------- 可达性 ----------
        HashSet<ISymbol> Reachable = new(SymbolEqualityComparer.Default);

        void ComputeReachability()
        {
            var queue = new Queue<ISymbol>();
            foreach (var r in _roots) if (Reachable.Add(r)) queue.Enqueue(r);
            foreach (var t in _all.OfType<INamedTypeSymbol>())
            {
                var cctor = t.StaticConstructors.FirstOrDefault();
                if (cctor != null && Reachable.Add(cctor)) queue.Enqueue(cctor);
            }

            while (queue.Count > 0)
            {
                var sym = queue.Dequeue();
                foreach (var r in ReferencesOf(sym))
                {
                    if (r.Target == null) continue;
                    if (Reachable.Add(r.Target)) queue.Enqueue(r.Target);
                }
            }
        }

        /// <summary>粗判：方法体里是否出现 this / 隐式实例成员引用。</summary>
        bool TouchesInstance(IMethodSymbol m)
        {
            foreach (var loc in Locations(m))
            {
                var tree = loc.SourceTree;
                if (tree == null) continue;
                var node = tree.GetRoot().FindNode(loc.SourceSpan, getInnermostNodeForTie: true);
                var decl = node?.AncestorsAndSelf().OfType<MethodDeclarationSyntax>().FirstOrDefault();
                if (decl?.Body == null) continue;
                var model = _comp.GetSemanticModel(tree);
                foreach (var n in decl.Body.DescendantNodes())
                {
                    if (n is ThisExpressionSyntax) return true;
                    if (n is BaseExpressionSyntax) return true;
                    if (n is IdentifierNameSyntax || n is MemberAccessExpressionSyntax)
                    {
                        var s = model.GetSymbolInfo(n).Symbol;
                        if (s == null) continue;
                        if (s.IsStatic) continue;
                        if (s is IFieldSymbol or IPropertySymbol or IEventSymbol or IMethodSymbol)
                        {
                            // 主表达式是 this 隐含（无限定标识符）或显式 this.X
                            if (n is IdentifierNameSyntax) return true;
                            if (n is MemberAccessExpressionSyntax ma && ma.Expression is ThisExpressionSyntax) return true;
                        }
                    }
                }
            }
            return false;
        }

        /// <summary>取某个符号声明处所引用的所有符号（含读/写/调用区分）。</summary>
        IEnumerable<Ref> ReferencesOf(ISymbol sym)
        {
            var spans = new List<(SyntaxNode Node, bool IsBodyOnly)>();
            foreach (var loc in Locations(sym))
            {
                var tree = loc.SourceTree;
                if (tree == null) continue;
                var node = tree.GetRoot().FindNode(loc.SourceSpan, getInnermostNodeForTie: true);
                if (node == null) continue;

                switch (sym)
                {
                    case IFieldSymbol:
                        {
                            var vd = node.AncestorsAndSelf().OfType<VariableDeclaratorSyntax>().FirstOrDefault();
                            if (vd?.Initializer != null) spans.Add((vd.Initializer.Value, false));
                            break;
                        }
                    case IPropertySymbol:
                        {
                            var pd = node.AncestorsAndSelf().OfType<PropertyDeclarationSyntax>().FirstOrDefault();
                            if (pd != null) spans.Add((pd, false));
                            break;
                        }
                    case IEventSymbol:
                        {
                            var ed = node.AncestorsAndSelf().OfType<EventDeclarationSyntax>().FirstOrDefault();
                            if (ed != null) spans.Add((ed, false));
                            break;
                        }
                    case IMethodSymbol m:
                        {
                            SyntaxNode decl = node.AncestorsAndSelf().OfType<MethodDeclarationSyntax>().FirstOrDefault()
                                           ?? (SyntaxNode)node.AncestorsAndSelf().OfType<ConstructorDeclarationSyntax>().FirstOrDefault()
                                           ?? (SyntaxNode)node.AncestorsAndSelf().OfType<LocalFunctionStatementSyntax>().FirstOrDefault()
                                           ?? (SyntaxNode)node.AncestorsAndSelf().OfType<AccessorDeclarationSyntax>().FirstOrDefault();
                            if (m.MethodKind is MethodKind.PropertyGet or MethodKind.PropertySet && decl != null)
                                decl = decl.AncestorsAndSelf().OfType<PropertyDeclarationSyntax>().FirstOrDefault() ?? decl;
                            if (decl != null) spans.Add((decl, false));
                            break;
                        }
                    case INamedTypeSymbol t:
                        {
                            foreach (var mem in t.GetMembers())
                            {
                                if (mem.IsImplicitlyDeclared) continue;
                                yield return new Ref { Target = mem is INamedTypeSymbol nt3 ? nt3.OriginalDefinition : mem, Kind = "Member", From = sym };
                            }
                            var td = node.AncestorsAndSelf().OfType<TypeDeclarationSyntax>().FirstOrDefault();
                            if (td != null) spans.Add((td, false));
                            break;
                        }
                    default:
                        spans.Add((node, false));
                        break;
                }
            }

            var models = new Dictionary<SyntaxTree, SemanticModel>();
            foreach (var (n, _) in spans)
            {
                var tree = n.SyntaxTree;
                if (!models.TryGetValue(tree, out var model)) { model = _comp.GetSemanticModel(tree); models[tree] = model; }
                foreach (var r in Walk(n, model, sym)) yield return r;
            }
        }

        IEnumerable<Location> Locations(ISymbol s)
            => _locs.TryGetValue(s, out var ls) ? ls : Enumerable.Empty<Location>();

        IEnumerable<Ref> Walk(SyntaxNode root, SemanticModel model, ISymbol owner)
        {
            foreach (var node in root.DescendantNodesAndSelf())
            {
                if (node is AttributeSyntax at)
                {
                    var ctor = model.GetSymbolInfo(at).Symbol;
                    if (ctor is IMethodSymbol cm) yield return Mk(cm, "Attr", owner);
                    var atype = model.GetTypeInfo(at).Type;
                    if (atype != null) yield return Mk(atype, "AttrType", owner);
                    continue;
                }

                if (node is ObjectCreationExpressionSyntax oc)
                {
                    var c = model.GetSymbolInfo(oc).Symbol;
                    if (c != null) yield return Mk(c, "New", owner);
                    var ty = model.GetTypeInfo(oc).Type;
                    if (ty != null) yield return Mk(ty, "Type", owner);
                    continue;
                }
                if (node is ImplicitObjectCreationExpressionSyntax ioc)
                {
                    var c = model.GetSymbolInfo(ioc).Symbol;
                    if (c != null) yield return Mk(c, "New", owner);
                    var ty = model.GetTypeInfo(ioc).Type;
                    if (ty != null) yield return Mk(ty, "Type", owner);
                    continue;
                }
                if (node is InvocationExpressionSyntax inv)
                {
                    var s = model.GetSymbolInfo(inv).Symbol;
                    if (s is IMethodSymbol) yield return Mk(s, "Call", owner);
                    continue;
                }
                if (node is TypeOfExpressionSyntax to)
                {
                    var ty = model.GetTypeInfo(to.Type).Type;
                    if (ty != null) yield return Mk(ty, "Typeof", owner);
                    continue;
                }
                if (node is BaseTypeSyntax bt)
                {
                    var ty = model.GetTypeInfo(bt.Type).Type;
                    if (ty != null) yield return Mk(ty, "Base", owner);
                    continue;
                }
                if (node is GenericNameSyntax gn)
                {
                    var s = model.GetSymbolInfo(gn).Symbol;
                    if (s is IMethodSymbol) { yield return Mk(s, "Call", owner); continue; }
                    if (s != null && !IsOwner(s, owner)) yield return Mk(s, "Read", owner);
                    continue;
                }
                if (node is MemberAccessExpressionSyntax ma)
                {
                    var s = model.GetSymbolInfo(ma).Symbol;
                    if (s is IMethodSymbol) { yield return Mk(s, "Call", owner); continue; }
                    if (s != null && !IsOwner(s, owner)) yield return Mk(s, "Read", owner);
                    continue;
                }
                if (node is AssignmentExpressionSyntax asg)
                {
                    var leftSym = model.GetSymbolInfo(asg.Left).Symbol;
                    if (leftSym is IFieldSymbol or IPropertySymbol or IEventSymbol)
                    {
                        bool compound = asg.Kind() != SyntaxKind.SimpleAssignmentExpression;
                        yield return Mk(leftSym, compound ? "Read" : "Write", owner);
                    }
                    continue;
                }
                if (node is PrefixUnaryExpressionSyntax pre)
                {
                    var lsym = model.GetSymbolInfo(pre.Operand).Symbol;
                    if (lsym is IFieldSymbol or IPropertySymbol) yield return Mk(lsym, "Write", owner);
                }
                if (node is PostfixUnaryExpressionSyntax post)
                {
                    var lsym = model.GetSymbolInfo(post.Operand).Symbol;
                    if (lsym is IFieldSymbol or IPropertySymbol) yield return Mk(lsym, "Write", owner);
                }

                if (node is SimpleNameSyntax sn)
                {
                    // 已经由父表达式处理过的名字，跳过避免重复
                    if (sn.Parent is MemberAccessExpressionSyntax pma && pma.Name == sn) continue;
                    if (sn.Parent is QualifiedNameSyntax || sn.Parent is AliasQualifiedNameSyntax) continue;
                    var s = model.GetSymbolInfo(sn).Symbol;
                    if (s is ILocalSymbol or IParameterSymbol or IRangeVariableSymbol or ITypeParameterSymbol) continue;
                    if (s is IMethodSymbol) { yield return Mk(s, "Call?", owner); continue; }
                    if (s == null) continue;
                    if (IsOwner(s, owner)) continue;
                    yield return Mk(s, "Read", owner);
                }
            }
        }

        static bool IsOwner(ISymbol s, ISymbol owner)
        {
            s = s is INamedTypeSymbol nt ? nt.OriginalDefinition : s is IMethodSymbol m ? m.OriginalDefinition : s;
            return SymbolEqualityComparer.Default.Equals(s, owner);
        }

        Ref Mk(ISymbol target, string kind, ISymbol from)
        {
            if (target is INamedTypeSymbol nt) target = nt.OriginalDefinition;
            if (target is IMethodSymbol m) target = m.OriginalDefinition;
            var r = new Ref { Target = target, Kind = kind, From = from };
            if (!_allRefs.TryGetValue(target, out var all)) { all = new List<Ref>(); _allRefs[target] = all; }
            all.Add(r);
            if (kind is not ("Write" or "Member"))
            {
                if (!_readRefs.TryGetValue(target, out var rd)) { rd = new List<Ref>(); _readRefs[target] = rd; }
                rd.Add(r);
            }
            return r;
        }
    }
}
