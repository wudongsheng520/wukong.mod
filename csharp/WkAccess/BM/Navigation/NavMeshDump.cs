using System.Globalization;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using WkAccess.A11y;
using WkAccess.A11y.UE;
// 注意：本命名空间下 B1UI.GSUI.CultureInfo 与 System.Globalization.CultureInfo 同名，必须写全名。
using CultureInfo = System.Globalization.CultureInfo;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 导航网格救援包（Ctrl+D9，2026-09-14 深夜新增）。
///
/// <para>【为什么要它】pak 里烘好的 Recast 导航网格（<c>RecastNavMeshDataChunk</c>）是
/// UE 私有紧凑二进制，仓库两轮独立判定"纯离线解不开"（非 Detour 标准瓦片、非压缩、
/// 无魔数头）。所以改走"问运行中的游戏自己要"这条从没跑过的路。</para>
///
/// <para>按一次 Ctrl+D9 做三件事，**全程只读**（不移动、不生成、不改任何游戏状态）：</para>
/// <list type="number">
/// <item>【连通性探针】从玩家当前位置，沿"快活林→长生大道"直线每 25 米问一次游戏自己的
/// 寻路（<c>AIFuncLibForCS.FindPathToLocation</c>），记录每次返回几个点、路径终点离目标
/// 还有多远。再做 8 方向 × 3 半径的径向探测。**这一步直接回答"这段路游戏自己认不认"**。</item>
/// <item>【导航对象清单】枚举场景里所有导航相关 actor（RecastNavMesh / NavigationDataChunk /
/// GSNavigationChunkContainer 等），记下全名、类名、**原生对象地址**、数据块包围盒。</item>
/// <item>【原生内存导出】把 RecastNavMesh 对象的原生内存整块落盘，并把对象里发现的
/// 堆指针各跟一层。这是为了离线把 <c>FPImplRecastNavMesh → dtNavMesh</c>（顶点/多边形/
/// 邻接）挖出来——那层数据不在任何 UPROPERTY 里，只能读内存。</item>
/// </list>
///
/// <para>【产物】与 WkAccess.log 同目录的 <c>navdump\</c> 下：
/// <c>navdump_&lt;时间戳&gt;.txt</c>（清单）、<c>mem_*.bin</c>（原生内存块）、
/// <c>navdump_index_&lt;时间戳&gt;.tsv</c>（内存块索引）。全部内容同时打进 WkAccess.log。</para>
///
/// <para>【安全】读内存前一律先用 <c>VirtualQuery</c> 确认目标页已提交且可读，
/// 不可读就跳过——不会踩非法地址，不会崩游戏。</para>
/// </summary>
internal static class NavMeshDump
{
    const string Mark = "[NavDump] ";

    /// <summary>快活林（土地庙实测坐标）。</summary>
    static readonly FVector FastWood = new FVector(-113198f, -279016f, -30956f);
    /// <summary>长生大道（土地庙实测坐标）。</summary>
    static readonly FVector LongRoad = new FVector(-147704f, -236563f, -27722f);

    static bool _outResolved;
    static string? _outDir;

    /// <summary>
    /// mod 目录。**不能直接用 Assembly.Location**——B1CSharpLoader 是内存加载的，
    /// Location 是空字符串，Path.GetDirectoryName("") 会抛 ArgumentException（实测踩过）。
    /// 改为按候选路径探测，优先选含 bundled-paths.json / WkAccess.log 的那个目录。
    /// </summary>
    static string? OutDir
    {
        get
        {
            if (!_outResolved)
            {
                _outResolved = true;
                _outDir = ResolveModDir();
            }
            return _outDir;
        }
    }

    static string? ResolveModDir()
    {
        var cands = new List<string>();
        try
        {
            var loc = typeof(A11yLog).Assembly.Location;
            if (!string.IsNullOrEmpty(loc))
            {
                var d = Path.GetDirectoryName(loc);
                if (!string.IsNullOrEmpty(d)) cands.Add(d);
            }
        }
        catch { }
        string baseDir = ".";
        try { baseDir = AppDomain.CurrentDomain.BaseDirectory ?? "."; } catch { }
        try { cands.Add(Path.Combine(baseDir, Common.ModDir, ModName)); } catch { }
        cands.Add(Path.Combine(baseDir, "CSharpLoader", "Mods", ModName));
        cands.Add(Path.Combine(baseDir, ModName));
        cands.Add(baseDir);

        foreach (var c in cands)
        {
            if (string.IsNullOrEmpty(c)) continue;
            try
            {
                if (File.Exists(Path.Combine(c, "bundled-paths.json")) || File.Exists(Path.Combine(c, "WkAccess.log")))
                    return c;
            }
            catch { }
        }
        foreach (var c in cands)
        {
            if (string.IsNullOrEmpty(c)) continue;
            try { if (Directory.Exists(c)) return c; } catch { }
        }
        return null;
    }

    /// <summary>落盘目录（mod 目录下的 navdump\）。mod 目录解析不到时返回 null（只写日志）。</summary>
    static string? DumpDir
    {
        get
        {
            var d = OutDir;
            if (string.IsNullOrEmpty(d)) return null;
            return Path.Combine(d, "navdump");
        }
    }

    // ═══════════════════════════════════════════════════════════════════
    // 入口（Ctrl+D9）
    // ═══════════════════════════════════════════════════════════════════
    internal static void Dump()
    {
        var sb = new StringBuilder();
        try
        {
            string? dumpDir = DumpDir;
            if (dumpDir != null)
            {
                try { Directory.CreateDirectory(dumpDir); }
                catch (Exception dex) { A11yLog.Warning(Mark + "建目录失败(" + dex.Message + ")，只写日志"); dumpDir = null; }
            }
            string stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
            A11yTolk.Speak("开始导出导航网格，请站住别动几秒", interrupt: true);

            sb.AppendLine(Mark + "═══════════ 导航网格导出 " + stamp + " ═══════════");
            sb.AppendLine(Mark + "mod 目录 = " + (OutDir ?? "(解析失败)"));
            sb.AppendLine(Mark + "输出目录 = " + (dumpDir ?? "(不可用，只写日志)"));
            var player = WkUtils.GetControlledPawn();
            if (player != null && !player.IsDestroyed)
            {
                var p = player.GetActorLocation();
                string mapName = GameState.CurrentMapName ?? "";
                sb.AppendLine(Mark + string.Format(CultureInfo.InvariantCulture,
                    "玩家 world=({0:F1},{1:F1},{2:F1})  map={3}  {4}",
                    p.X, p.Y, p.Z, AreasData.MapIdFromMapName(mapName), mapName));
            }
            else sb.AppendLine(Mark + "玩家 = 取不到");

            // 先把清单部分写完（这套调用 TerrainDump 已在用，按键回调线程安全）
            DumpNavObjects(sb, stamp);

            // 探针要连问几十次寻路，放到后台线程跑，避免卡住游戏主线程
            var worker = new Thread(() =>
            {
                try
                {
                    int reach = ProbeConnectivity(sb);
                    Flush(sb, stamp);
                    A11yTolk.Speak(reach >= 0
                        ? "导航导出完成，沿路线最远连通 " + reach + " 米"
                        : "导航导出完成，但没有一条探测能连通", interrupt: true);
                }
                catch (Exception ex2)
                {
                    A11yLog.Error(Mark + "探针异常: " + ex2);
                    Flush(sb, stamp);
                    A11yTolk.Speak("导航导出出错", interrupt: true);
                }
            });
            worker.IsBackground = true;
            worker.Start();
            A11yTolk.Speak("开始探测导航，请站住别动大约十秒", interrupt: true);
        }
        catch (Exception ex)
        {
            A11yLog.Error(Mark + "异常: " + ex);
            A11yTolk.Speak("导航导出出错", interrupt: true);
        }
    }

    // ═══════════════════════════════════════════════════════════════════
    // A) 连通性探针：问游戏自己的寻路，看它到底认不认这段路
    // ═══════════════════════════════════════════════════════════════════
    /// <returns>沿主线最远的"真连通"距离（米）；没有任何一条连通返回 -1。</returns>
    static int ProbeConnectivity(StringBuilder sb)
    {
        var player = WkUtils.GetControlledPawn();
        if (player == null || player.IsDestroyed) { sb.AppendLine(Mark + "探针跳过：取不到玩家"); return -1; }
        FVector p0 = player.GetActorLocation();

        sb.AppendLine();
        sb.AppendLine(Mark + "───── A) 连通性探针（问游戏自己的 NavMesh 寻路）─────");
        sb.AppendLine(Mark + "判据：返回路径点数>=2 且 路径终点距目标 <=25m 记为「真连通」；");
        sb.AppendLine(Mark + "     返回点数<2 = 完全无路；终点够不到 = 被截断/不可达。");

        int farthest = -1;

        // 目标点：站在快活林就探长生大道，站在长生大道就探快活林（同一个键双向都能用）
        bool atFastWood = Dist(p0, FastWood) <= Dist(p0, LongRoad);
        var away = atFastWood ? LongRoad : FastWood;
        string awayName = atFastWood ? "长生大道" : "快活林";
        sb.AppendLine(Mark + "玩家更像在：" + (atFastWood ? "快活林" : "长生大道") + "，探测目标 = " + awayName);

        // A1) 沿 玩家→对面端点 直线，每 25 米探一次
        double totalM = Dist(p0, away) / 100.0;
        sb.AppendLine(Mark + string.Format(CultureInfo.InvariantCulture,
            "A1) 主线方向：玩家 → {0}，直线 {1:F0} 米，每 25 米探一次", awayName, totalM));
        for (double d = 25; d <= Math.Min(totalM, 600); d += 25)
        {
            double t = d / totalM;
            var target = Lerp(p0, away, t);
            var r = PathProbe(player, p0, target);
            sb.AppendLine(Mark + string.Format(CultureInfo.InvariantCulture,
                "★主线 {0,5:F0}m 点数={1,-3} 终点距目标={2,8:F0}cm  {3}",
                d, r.points, r.endDist, Verdict(r)));
            if (r.points >= 2 && r.endDist <= 2500) farthest = (int)Math.Round(d);
            Thread.Sleep(40);
        }

        // A2) 径向：玩家四周 8 个方向 × 3 个半径，找导航网格的边界在哪
        sb.AppendLine(Mark + "A2) 径向探测（找这一带的导航网格边界）：");
        double[] radii = { 50, 100, 150, 300 };
        string[] dirName = { "北", "东北", "东", "东南", "南", "西南", "西", "西北" };
        foreach (var rad in radii)
        {
            var cells = new List<string>();
            for (int k = 0; k < 8; k++)
            {
                double ang = k * Math.PI / 4.0;
                var target = new FVector(
                    (float)(p0.X + Math.Sin(ang) * rad * 100.0),
                    (float)(p0.Y + Math.Cos(ang) * rad * 100.0),
                    p0.Z);
                var r = PathProbe(player, p0, target);
                bool good = r.points >= 2 && r.endDist <= 2500;
                cells.Add(dirName[k] + (good ? "✓" : (r.points < 2 ? "✗" : "~")));
                Thread.Sleep(30);
            }
            sb.AppendLine(Mark + string.Format(CultureInfo.InvariantCulture,
                "★径向 {0,4:F0}m  {1,-3}{2,-5}{3,-3}{4,-5}{5,-3}{6,-5}{7,-3}{8,-5}   （✓连得通  ✗无路  ~只连一半）",
                rad, cells[0], cells[1], cells[2], cells[3], cells[4], cells[5], cells[6], cells[7]));
        }
        return farthest;
    }

    struct ProbeResult { public int points; public double endDist; public string err; }

    static ProbeResult PathProbe(AActor player, FVector origin, FVector goal)
    {
        var res = new ProbeResult { points = 0, endDist = -1, err = null };
        FThreading.RunOnGameThread(() =>
        {
            try
            {
                var pts = AIFuncLibForCS.FindPathToLocation(player, origin, goal);
                if (pts != null && pts.Count > 0)
                {
                    res.points = pts.Count;
                    var e = pts[pts.Count - 1];
                    res.endDist = Math.Sqrt(
                        (e.X - goal.X) * (e.X - goal.X) +
                        (e.Y - goal.Y) * (e.Y - goal.Y) +
                        (e.Z - goal.Z) * (e.Z - goal.Z));
                }
            }
            catch (Exception ex) { res.err = ex.GetType().Name + ":" + ex.Message; }
        });
        return res;
    }

    static string Verdict(ProbeResult r)
    {
        if (r.err != null) return "异常 " + r.err;
        if (r.points < 2) return "无路径";
        if (r.endDist <= 2500) return "真连通 ✓";
        return "只连到半路（终点差 " + (r.endDist / 100).ToString("F0") + "m）";
    }

    // ═══════════════════════════════════════════════════════════════════
    // B) 导航对象清单 + 属性 + 原生内存
    // ═══════════════════════════════════════════════════════════════════
    static void DumpNavObjects(StringBuilder sb, string stamp)
    {
        sb.AppendLine();
        sb.AppendLine(Mark + "───── B) 导航对象清单 + 属性 + 原生内存 ─────");

        var world = WkUtils.GetWorld();
        if (world == null) { sb.AppendLine(Mark + "World 不可用，跳过 B"); return; }
        List<AActor>? actors = null;
        try { actors = world.GetAllActorsOfClassList<AActor>(); } catch (Exception ex) { sb.AppendLine(Mark + "枚举失败: " + ex.Message); }
        if (actors == null) { sb.AppendLine(Mark + "枚举不可用，跳过 B"); return; }

        var index = new List<string>();
        string[] keys = { "RecastNavMesh", "NavMesh", "NavigationData", "NavigationSystem", "GSNavigation" };
        int navFound = 0, memOk = 0;

        foreach (var a in actors)
        {
            if (a == null || a.IsDestroyed) continue;
            string cls = "", nm = "";
            try { cls = a.GetClass()?.GetName() ?? ""; nm = a.GetName() ?? ""; } catch { }
            string full = nm + "|" + cls;
            bool hit = false;
            foreach (var k in keys) if (full.IndexOf(k, StringComparison.OrdinalIgnoreCase) >= 0) { hit = true; break; }
            if (!hit) continue;

            navFound++;
            IntPtr addr = GetAddr(a);
            sb.AppendLine(Mark + string.Format(CultureInfo.InvariantCulture,
                "★对象 #{0} name={1} class={2} addr=0x{3:X}", navFound, nm, cls, addr.ToInt64()));

            // 数据块包围盒（NavigationDataChunkActor 的关键属性）
            foreach (var bn in new[] { "DataChunkActorBounds", "Bounds", "NavMeshBounds", "BuildBounds" })
            {
                object bv = GetMember(a, bn);
                if (bv == null) continue;
                sb.AppendLine(Mark + "     " + bn + " = " + DescribeBox(bv));
            }

            // 全部托管属性（RecastNavMesh 的 62 个配置项就在这——离线解码瓦片要用）
            DumpProps(sb, a, navFound);

            // 原生内存
            if (addr != IntPtr.Zero)
            {
                memOk += DumpMemAndChase(sb, "obj" + navFound, addr, 0x10000, index);
            }
            else sb.AppendLine(Mark + "     原生地址取不到（UObject.Address 不可用）");
        }
        sb.AppendLine(Mark + string.Format(CultureInfo.InvariantCulture,
            "导航相关 actor 共 {0} 个，成功导出内存 {1} 块", navFound, memOk));

        if (index.Count > 0 && DumpDir != null)
        {
            string p = Path.Combine(DumpDir, "navdump_index_" + stamp + ".tsv");
            try
            {
                File.WriteAllText(p, "label\taddr\tsize\tfile\n" + string.Join("\n", index), new UTF8Encoding(false));
                sb.AppendLine(Mark + "内存块索引 → " + p);
            }
            catch (Exception ex) { sb.AppendLine(Mark + "写索引失败: " + ex.Message); }
        }
    }

    static void DumpProps(StringBuilder sb, object o, int idx)
    {
        var t = o.GetType();
        int n = 0;
        foreach (var p in t.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
        {
            if (p.GetIndexParameters().Length != 0) continue;
            object v; string err = null;
            try { v = p.GetValue(o); } catch (Exception ex) { v = null; err = ex.GetType().Name; }
            n++;
            if (n > 400) { sb.AppendLine(Mark + "     （属性超过 400 个，截断）"); break; }
            sb.AppendLine(Mark + string.Format(CultureInfo.InvariantCulture,
                "     P {0} = {1}", p.Name, err != null ? "!" + err : DescribeVal(v)));
        }
        sb.AppendLine(Mark + "     托管属性共 " + n + " 个（类型 " + t.FullName + "）");
    }

    static string DescribeVal(object? v)
    {
        if (v == null) return "null";
        if (v is string s) return "\"" + s + "\"";
        if (v is bool || v is int || v is long || v is float || v is double || v is byte)
            return Convert.ToString(v, CultureInfo.InvariantCulture) ?? "";
        var vt = v.GetType();
        if (vt.IsEnum) return v.ToString() ?? "";
        // FVector / FRotator / FBox 之类结构体：把所有数值字段列出来
        if (vt.IsValueType)
        {
            var parts = new List<string>();
            foreach (var f in vt.GetFields(BindingFlags.Public | BindingFlags.Instance))
            {
                object fv; try { fv = f.GetValue(v); } catch { continue; }
                if (fv is float ff) parts.Add(f.Name + "=" + ff.ToString("F2", CultureInfo.InvariantCulture));
                else if (fv is double dd) parts.Add(f.Name + "=" + dd.ToString("F2", CultureInfo.InvariantCulture));
                else if (fv is int || fv is bool || fv is byte) parts.Add(f.Name + "=" + fv);
            }
            if (parts.Count > 0) return "{" + string.Join(", ", parts) + "}";
        }
        try
        {
            var e = v as System.Collections.IEnumerable;
            if (e != null)
            {
                int c = 0; foreach (var _ in e) { c++; if (c > 1000000) break; }
                return "<" + vt.Name + " n=" + c + ">";
            }
        }
        catch { }
        return "<" + vt.Name + ">";
    }

    static string DescribeBox(object bv)
    {
        var t = bv.GetType();
        var mn = GetMember(bv, "Min"); var mx = GetMember(bv, "Max");
        if (mn != null && mx != null)
        {
            string S(object v) => v is FVector f
                ? string.Format(CultureInfo.InvariantCulture, "({0:F0},{1:F0},{2:F0})", f.X, f.Y, f.Z)
                : DescribeVal(v);
            return "Min=" + S(mn) + " Max=" + S(mx);
        }
        return DescribeVal(bv) + " " + t.Name;
    }

    // ── 原生内存读取（VirtualQuery 保底，绝不踩非法页）──
    [StructLayout(LayoutKind.Sequential)]
    struct MEMORY_BASIC_INFORMATION
    {
        public IntPtr BaseAddress;
        public IntPtr AllocationBase;
        public uint AllocationProtect;
        public IntPtr RegionSize;
        public uint State;
        public uint Protect;
        public uint Type;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr VirtualQuery(IntPtr lpAddress, out MEMORY_BASIC_INFORMATION lpBuffer, IntPtr dwLength);

    const uint MEM_COMMIT = 0x1000;
    const uint PAGE_NOACCESS = 0x01;
    const uint PAGE_GUARD = 0x100;

    static bool IsPageReadable(IntPtr addr, int len)
    {
        if (addr == IntPtr.Zero) return false;
        long a = addr.ToInt64();
        if (a < 0x10000) return false;
        try
        {
            int sz = Marshal.SizeOf(typeof(MEMORY_BASIC_INFORMATION));
            if (VirtualQuery(addr, out var mbi, (IntPtr)sz) == IntPtr.Zero) return false;
            if (mbi.State != MEM_COMMIT) return false;
            uint prot = mbi.Protect;
            if ((prot & PAGE_NOACCESS) != 0 || (prot & PAGE_GUARD) != 0) return false;
            long end = mbi.BaseAddress.ToInt64() + mbi.RegionSize.ToInt64();
            return a + len <= end;
        }
        catch { return false; }
    }

    /// <summary>
    /// 逐 4KB 页探测可读长度。**不能要求整块 64KB 都落在同一个 VirtualQuery 区域里**——
    /// 堆块的区域往往小于 64KB，那样会整块判成"不可读"（第一版实测：35 个对象 0 块成功）。
    /// </summary>
    static int ReadablePrefix(IntPtr addr, int len)
    {
        const int PAGE = 0x1000;
        int got = 0;
        while (got < len)
        {
            int chunk = Math.Min(PAGE, len - got);
            if (!IsPageReadable((IntPtr)(addr.ToInt64() + got), chunk)) break;
            got += chunk;
        }
        return got;
    }

    static byte[]? ReadMem(IntPtr addr, int len)
    {
        int ok = ReadablePrefix(addr, len);
        if (ok < 0x400) return null;
        var buf = new byte[ok];
        try { Marshal.Copy(addr, buf, 0, ok); return buf; }
        catch { return null; }
    }

    /// <summary>导出一块内存，并把块内发现的堆指针各跟一层。<returns>成功块数</returns></summary>
    static int DumpMemAndChase(StringBuilder sb, string label, IntPtr addr, int len, List<string> index)
    {
        int ok = 0;
        var buf = ReadMem(addr, len);
        if (buf == null)
        {
            sb.AppendLine(Mark + "     内存 " + label + " @0x" + addr.ToInt64().ToString("X") + " 不可读，跳过");
            return 0;
        }
        Save(label, addr, buf, index);
        sb.AppendLine(Mark + "     内存 " + label + " @0x" + addr.ToInt64().ToString("X") + " " + len + " 字节 ✓");
        ok++;

        // 一级指针跟随：前 16KB 里对齐的堆指针
        var seen = new HashSet<long>();
        int chase = 0;
        int scan = Math.Min(buf.Length, 0x4000);
        for (int off = 0; off + 8 <= scan && chase < 24; off += 8)
        {
            long v = BitConverter.ToInt64(buf, off);
            if (v < 0x10000 || v > 0x7FFFFFFFFFFF) continue;
            if ((v & 7) != 0) continue;
            if (addr.ToInt64() >= v && addr.ToInt64() < v + len) continue;   // 指向自己这块
            if (!seen.Add(v)) continue;
            var child = ReadMem((IntPtr)v, 0x10000);
            if (child == null) continue;
            chase++;
            string cl = label + "_p" + chase;
            Save(cl, (IntPtr)v, child, index);
            sb.AppendLine(Mark + "       └ " + cl + " @0x" + v.ToString("X") + "（来自 " + label + " +0x" + off.ToString("X") + "）✓");
            ok++;
        }
        sb.AppendLine(Mark + "     " + label + " 内跟到 " + chase + " 个可读指针");
        return ok;
    }

    static void Save(string label, IntPtr addr, byte[] data, List<string> index)
    {
        var dir = DumpDir;
        if (dir == null) { index.Add(label + "\t0x" + addr.ToInt64().ToString("X") + "\t" + data.Length + "\t(目录不可用)"); return; }
        try
        {
            string f = Path.Combine(dir, "mem_" + label + "_0x" + addr.ToInt64().ToString("X") + ".bin");
            File.WriteAllBytes(f, data);
            index.Add(label + "\t0x" + addr.ToInt64().ToString("X") + "\t" + data.Length + "\t" + f);
        }
        catch (Exception ex) { A11yLog.Warning(Mark + "写 " + label + " 失败: " + ex.Message); }
    }

    // ── 小工具 ──
    static IntPtr GetAddr(object o)
    {
        if (o == null) return IntPtr.Zero;
        var t = o.GetType();
        try
        {
            var p = t.GetProperty("Address", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (p != null && p.PropertyType == typeof(IntPtr))
            {
                var v = p.GetValue(o);
                if (v is IntPtr ip && ip != IntPtr.Zero) return ip;
            }
            var m = t.GetMethod("GetAddress", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, Type.EmptyTypes, null);
            if (m != null && m.ReturnType == typeof(IntPtr))
            {
                var v = m.Invoke(o, null);
                if (v is IntPtr ip2 && ip2 != IntPtr.Zero) return ip2;
            }
            var f = t.GetField("Address", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (f != null && f.FieldType == typeof(IntPtr))
            {
                var v = f.GetValue(o);
                if (v is IntPtr ip3) return ip3;
            }
        }
        catch { }
        return IntPtr.Zero;
    }

    static object GetMember(object o, string name)
    {
        if (o == null) return null;
        var t = o.GetType();
        try
        {
            var p = t.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (p != null && p.GetIndexParameters().Length == 0) return p.GetValue(o);
            var f = t.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (f != null) return f.GetValue(o);
        }
        catch { }
        return null;
    }

    static double Dist(FVector a, FVector b)
    {
        double dx = a.X - b.X, dy = a.Y - b.Y, dz = a.Z - b.Z;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    static FVector Lerp(FVector a, FVector b, double t)
        => new FVector((float)(a.X + (b.X - a.X) * t),
                       (float)(a.Y + (b.Y - a.Y) * t),
                       (float)(a.Z + (b.Z - a.Z) * t));

    static void Flush(StringBuilder sb, string stamp)
    {
        string text = sb.ToString();
        // 先无条件把全文打进日志（这是最可靠的产出，不依赖任何目录）
        foreach (var line in text.Split('\n'))
        {
            var s = line.TrimEnd();
            if (s.Length > 0) A11yLog.Info(s);
        }
        var dir = DumpDir;
        if (dir == null) { A11yLog.Warning(Mark + "目录不可用，只写了日志"); return; }
        string p = Path.Combine(dir, "navdump_" + stamp + ".txt");
        try
        {
            File.WriteAllText(p, text, new UTF8Encoding(false));
            A11yLog.Info(Mark + "已写 " + p);
        }
        catch (Exception ex) { A11yLog.Warning(Mark + "写文件失败(" + ex.Message + ")，内容已在日志里"); }
    }
}
