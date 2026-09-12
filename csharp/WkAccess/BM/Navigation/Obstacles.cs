using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using WkAccess.A11y;
// 注意：本命名空间下 B1UI.GSUI.CultureInfo 与 System.Globalization.CultureInfo 同名，必须写全名。
using CultureInfo = System.Globalization.CultureInfo;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 障碍物（2026-09-13 新增）：离线从游戏 pak 解出的"挡路的东西"在世界坐标里的包围盒。
///
/// <para>【数据来源】pak 里每个关卡的组件导出：BlockingVolume 的 BrushComponent（引擎空气墙）、
/// BoxComponent、CapsuleComponent、以及 StaticMeshComponent（建筑/石头/树，尺寸取自该
/// StaticMesh 资产 RenderData.Bounds）。生成工具 <c>E:\mod\landextract\ObsExtract2</c>。</para>
///
/// <para>【为什么需要】只有地形高度只能回答"这里多高、多陡"，回答不了"这里能不能过去"。
/// 空气墙在地形上完全看不出痕迹，但它就是走不过去。有了障碍物，配合地形高度才能算出
/// 真正的可走面。</para>
///
/// <para>【文件格式】<c>data/obstacles/&lt;关卡名&gt;.obsz</c>（gzip 压缩）：
/// <c>"OSZ2" | 关卡名 | i32 盒子数 | 盒子×(kind:u8 + 6×f32)</c>，
/// 盒子 = 世界轴对齐包围盒 (minX,minY,minZ,maxX,maxY,maxZ)。
/// kind: 1=空气墙 2=碰撞盒 3=胶囊 4=静态网格。</para>
///
/// <para>【精度说明】静态网格用的是模型整体包围盒（含树冠、枝叶），所以树会被算成一个大方块。
/// 这对"能不能过去"是**保守偏严**的：宁可多挡一点，也不要让盲人用户撞墙。
/// 空气墙和碰撞盒是精确的。</para>
/// </summary>
public static class Obstacles
{
    const uint Magic = 0x325A534F;      // "OSZ2"

    /// <summary>走不过去的门槛：盒子至少要挡住这么多世界单位的高度才算障碍（2 米）。</summary>
    public const double MinBlockHeight = 200.0;

    /// <summary>
    /// 尺寸上限（世界单位，2 公里）：超过这个跨度的盒子是天空盒、远景壳、地图底板这类
    /// "包住整张图的壳"，根本不是挡路的东西。
    ///
    /// 【为什么要卡这个】实测：实物盒子里有 577 个跨度 &gt; 1 公里、134 个 &gt; 5 公里，
    /// 最大 5 公里宽 —— 它们会把整张地图都判成"挡住"。
    /// 而真正的障碍物：空气墙最大 455 米、碰撞盒最大 405 米。
    /// 2 公里正好卡在两者中间。角色身位不到 2 米，这种尺寸按"能不能过去"没有分辨意义。
    /// </summary>
    public const double MaxSpan = 200000.0;

    /// <summary>
    /// 包围盒可信的尺寸上限（世界单位，30 米）。超过它就走"大物件"路线。
    ///
    /// 【为什么】包围盒对**小物件**是准的（石头、箱子、树干、矮墙），对**大物件**完全不靠谱：
    /// 实测一个 437×227 米、高 160 米的盒子是整座山体，山顶的土地庙在 XY 上落在它的
    /// AABB 内，于是"站在山顶"被判成"被挡住"——这是误判。
    ///
    /// 大物件（悬崖、山体、巨型岩壁）的遮挡，**地形高度场已经能反映出来**（高度差 + 坡度），
    /// 所以这里直接跳过、不重复判。这样两边都不丢：小物件精确挡，大物件交给地形。
    /// </summary>
    public const double BoxTrustSpan = 3000.0;

    public const byte KindVolume = 1;
    public const byte KindBox = 2;
    public const byte KindCapsule = 3;
    public const byte KindMesh = 4;

    sealed class Layer
    {
        public string Level;
        public int Count;
        // 扁平数组，省内存也省 GC
        public byte[] Kind;
        public float[] MinX, MinY, MinZ, MaxX, MaxY, MaxZ;
        // 该关卡障碍物的世界 XY 包围盒（用于快速筛"这个层覆盖不覆盖该点"）
        public float Bx0, Bx1, By0, By1;
        // 空间索引：把世界 XY 按 1000 单位分格，存每格命中的盒子下标
        public double Cell = 1000.0;
        public double OriginX, OriginY;
        public int GX, GY;
        public int[][] Cells;
    }

    static readonly object Lock = new object();
    static readonly Dictionary<string, Layer> Cache = new Dictionary<string, Layer>(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, List<string>> TokenIndex = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, string> PathCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    static bool _indexLoaded;

    static string DataDir
    {
        get
        {
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName, "data", "obstacles");
        }
    }

    // ── 对外查询 ──

    /// <summary>该关卡有没有障碍物数据。</summary>
    public static bool HasData(string level) { return Ensure(level) != null; }

    /// <summary>障碍物文件总数（诊断用）。</summary>
    public static int IndexCount { get { EnsurePathIndex(); lock (Lock) { return PathCache.Count; } } }

    /// <summary>
    /// 诊断用：把该点附近的障碍物描述出来。
    /// margin 是"给身体留的余量"（世界单位），站立查询传玩家半径（约 40）。
    /// </summary>
    public static string Describe(double wx, double wy, double wz, double margin)
    {
        var layers = LayersFor(wx, wy);
        if (layers.Count == 0) return "无障碍物数据";
        var hits = new List<(Layer L, int b)>();
        foreach (var L in layers)
            foreach (var b in Query(L, wx, wy, margin))
                hits.Add((L, b));
        if (hits.Count == 0) return "附近没有障碍物（查了 " + layers.Count + " 个关卡）";
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < hits.Count && i < 6; i++)
        {
            var (L, b) = hits[i];
            double top = L.MaxZ[b], bot = L.MinZ[b];
            string rel = wz < bot ? "在上方 " + M(bot - wz) + " 米"
                       : wz > top ? "在下方 " + M(wz - top) + " 米"
                       : "★正好挡住";
            if (i > 0) sb.Append("；");
            sb.Append(KindName(L.Kind[b])).Append(' ').Append(rel);
        }
        if (hits.Count > 6) sb.Append("；还有 ").Append(hits.Count - 6).Append(" 个");
        return hits.Count + " 个（查了 " + layers.Count + " 个关卡：" + DescribeLevels(layers) + "）：" + sb;
    }

    /// <summary>
    /// 该点能不能站人。用玩家的"脚底高度"判断：
    /// 只要有一个障碍物的盒体在 (脚底, 脚底+身高) 区间内穿过该 XY，就算挡住。
    /// 没数据返回 null（表示"不知道"，不要当成"能走"）。
    /// </summary>
    public static bool? IsBlocked(double wx, double wy, double feetZ, double bodyRadius = 40.0, double bodyHeight = 170.0)
    {
        var layers = LayersFor(wx, wy);
        if (layers.Count == 0) return null;
        foreach (var L in layers)
            foreach (var b in Query(L, wx, wy, bodyRadius))
            {
                // 竖向重叠判定：障碍物跨过 [feetZ, feetZ+bodyHeight] 就算挡
                if (L.MaxZ[b] > feetZ + 5 && L.MinZ[b] < feetZ + bodyHeight) return true;
            }
        return false;
    }

    /// <summary>该点附近所有障碍物数量（供可走图生成用）。</summary>
    public static int CountNear(double wx, double wy, double margin)
    {
        int n = 0;
        foreach (var L in LayersFor(wx, wy)) n += Query(L, wx, wy, margin).Count;
        return n;
    }

    /// <summary>该点命中的关卡名（诊断用）。</summary>
    public static string LevelsAt(double wx, double wy)
    {
        var layers = LayersFor(wx, wy);
        return layers.Count == 0 ? "(无)" : DescribeLevels(layers);
    }

    // ── 多关卡聚合 ──

    /// <summary>
    /// 一个章节的障碍物散在十几个地形文件里（HFS01 的墙在 HFS01_Cave / HFS01_Start /
    /// HFS01_Bamboo / HFS01_Forest …），游戏里它们一起加载，所以必须全部算上，
    /// 否则会漏掉大量障碍物。这里按"关卡 token"（HFS01）把所有同前缀的层都拉出来，
    /// 再用世界 XY 包围盒筛出真正覆盖该点的。
    /// </summary>
    static List<Layer> LayersFor(double wx, double wy)
    {
        Cache_.Clear();
        EnsurePathIndex();
        string token = TokenOf(GameState.CurrentMapName);
        if (token.Length == 0) return Cache_;

        List<string> names;
        lock (Lock)
        {
            if (!TokenIndex.TryGetValue(token, out names))
            {
                names = new List<string>();
                foreach (var k in PathCache.Keys)
                    if (k.Equals(token, StringComparison.OrdinalIgnoreCase)
                        || k.StartsWith(token + "_", StringComparison.OrdinalIgnoreCase))
                        names.Add(k);
                TokenIndex[token] = names;
                A11yLog.Info("[Obstacles] token " + token + " 命中 " + names.Count + " 个障碍物文件");
            }
        }
        foreach (var n in names)
        {
            var L = Ensure(n);
            if (L == null) continue;
            if (wx < L.Bx0 || wx > L.Bx1 || wy < L.By0 || wy > L.By1) continue;
            Cache_.Add(L);
        }
        return Cache_;
    }

    [ThreadStatic] static List<Layer> _cacheTls;
    static List<Layer> Cache_ => _cacheTls ??= new List<Layer>(8);

    static string DescribeLevels(List<Layer> ls)
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < ls.Count && i < 4; i++)
        {
            if (i > 0) sb.Append('/');
            sb.Append(ls[i].Level);
        }
        if (ls.Count > 4) sb.Append(" 等 ").Append(ls.Count).Append(" 个");
        return sb.ToString();
    }

    /// <summary>从 "…/HFS01/HFS01_PersistentLevel" 取 token "HFS01"；取不到就返回原名。</summary>
    static string TokenOf(string level)
    {
        if (string.IsNullOrEmpty(level)) return "";
        try
        {
            int i = level.LastIndexOf('/');
            string t = i >= 0 ? level.Substring(i + 1) : level;
            int sep = t.IndexOf('_');
            if (sep >= 2) return t.Substring(0, sep);
            return t;
        }
        catch { return level; }
    }

    // ── 空间查询 ──

    static List<int> Query(Layer L, double wx, double wy, double margin)
    {
        var res = new List<int>();
        double x0 = wx - margin, x1 = wx + margin, y0 = wy - margin, y1 = wy + margin;
        int cx0 = (int)Math.Floor((x0 - L.OriginX) / L.Cell), cx1 = (int)Math.Floor((x1 - L.OriginX) / L.Cell);
        int cy0 = (int)Math.Floor((y0 - L.OriginY) / L.Cell), cy1 = (int)Math.Floor((y1 - L.OriginY) / L.Cell);
        for (int cy = cy0; cy <= cy1; cy++)
        {
            if (cy < 0 || cy >= L.GY) continue;
            for (int cx = cx0; cx <= cx1; cx++)
            {
                if (cx < 0 || cx >= L.GX) continue;
                var arr = L.Cells[cy * L.GX + cx];
                if (arr == null) continue;
                for (int k = 0; k < arr.Length; k++)
                {
                    int b = arr[k];
                    if (res.Contains(b)) continue;      // 同一盒子可能落在多个格
                    if (L.MaxX[b] < x0 || L.MinX[b] > x1) continue;
                    if (L.MaxY[b] < y0 || L.MinY[b] > y1) continue;
                    // 太扁的盒子（贴地薄片、装饰面片）不算障碍
                    if (L.MaxZ[b] - L.MinZ[b] < MinBlockHeight) continue;
                    res.Add(b);
                }
            }
        }
        return res;
    }

    static string KindName(byte k)
    {
        switch (k)
        {
            case KindVolume: return "空气墙";
            case KindBox: return "碰撞盒";
            case KindCapsule: return "柱状物";
            default: return "实物";
        }
    }

    static string M(double v) { return (v / 100.0).ToString("F1", CultureInfo.InvariantCulture); }

    // ── 加载 ──

    static Layer Ensure(string level)
    {
        if (string.IsNullOrEmpty(level)) return null;
        lock (Lock)
        {
            if (Cache.TryGetValue(level, out var hit)) return hit;
            var t = Load(level);
            Cache[level] = t;      // null 也缓存，免得每帧重试磁盘
            return t;
        }
    }

    /// <summary>关卡名 -> 候选文件名。游戏里的地图名是 "…/HFS01/HFS01_PersistentLevel"，
    /// 而障碍物文件按地形关卡名命名（如 HFS01_Forest），所以要展开去撞。</summary>
    static IEnumerable<string> Candidates(string level)
    {
        yield return level;
        string[] suffixes =
        {
            "_Forest", "_Start", "_Bamboo", "_Cave", "_Swamp", "_Mountaintop",
            "_Old_GYCY", "_Old_GYCY_YKX", "_Graybox_HFS", "_Map", "_map",
            "_Village_Map", "_Desert_Map", "_Temple_Map", "_Valley_Map", "_Start_Map",
            "_Cave_Map", "_MountainVillage_Map", "_SandSkiing_Map", "_XiaoXuMi_Map",
            "_PersistentLevel", "_01", "_02", "_03", "_04", "_05"
        };
        foreach (var s in suffixes) yield return level + s;
    }

    static Layer Load(string level)
    {
        try
        {
            if (!Directory.Exists(DataDir)) return null;
            EnsurePathIndex();

            string file = null;
            if (PathCache.TryGetValue(level, out var direct)) file = direct;
            else
                foreach (var cand in Candidates(level))
                {
                    if (PathCache.TryGetValue(cand, out var p)) { file = p; break; }
                }
            if (file == null) return null;

            byte[] bytes;
            using (var fs = File.OpenRead(file))
            using (var gz = new GZipStream(fs, CompressionMode.Decompress))
            using (var ms = new MemoryStream())
            {
                gz.CopyTo(ms);
                bytes = ms.ToArray();
            }
            using var br = new BinaryReader(new MemoryStream(bytes));
            if (br.ReadUInt32() != Magic) { A11yLog.Warning("[Obstacles] 格式不符: " + file); return null; }
            var L = new Layer { Level = br.ReadString() };
            int n = br.ReadInt32();
            if (n < 0 || n > 4_000_000) { A11yLog.Warning("[Obstacles] 盒子数异常 " + n + ": " + file); return null; }
            L.Count = n;
            L.Kind = new byte[n];
            L.MinX = new float[n]; L.MinY = new float[n]; L.MinZ = new float[n];
            L.MaxX = new float[n]; L.MaxY = new float[n]; L.MaxZ = new float[n];
            double loX = double.MaxValue, loY = double.MaxValue, hiX = double.MinValue, hiY = double.MinValue;
            for (int i = 0; i < n; i++)
            {
                L.Kind[i] = br.ReadByte();
                L.MinX[i] = br.ReadSingle(); L.MinY[i] = br.ReadSingle(); L.MinZ[i] = br.ReadSingle();
                L.MaxX[i] = br.ReadSingle(); L.MaxY[i] = br.ReadSingle(); L.MaxZ[i] = br.ReadSingle();
                if (L.MinX[i] < loX) loX = L.MinX[i];
                if (L.MinY[i] < loY) loY = L.MinY[i];
                if (L.MaxX[i] > hiX) hiX = L.MaxX[i];
                if (L.MaxY[i] > hiY) hiY = L.MaxY[i];
            }
            BuildIndex(L, loX, loY, hiX, hiY);
            L.Bx0 = (float)loX; L.Bx1 = (float)hiX; L.By0 = (float)loY; L.By1 = (float)hiY;

            A11yLog.Info(string.Format(CultureInfo.InvariantCulture,
                "[Obstacles] 加载 {0}: {1} 个盒子, {2}KB, 索引 {3}x{4}",
                L.Level, n, bytes.Length / 1024, L.GX, L.GY));
            return L;
        }
        catch (Exception ex)
        {
            A11yLog.Warning("[Obstacles] 加载失败 " + level + ": " + ex.Message);
            return null;
        }
    }

    static void BuildIndex(Layer L, double loX, double loY, double hiX, double hiY)
    {
        L.Cell = 1000.0;
        L.OriginX = loX; L.OriginY = loY;
        L.GX = (int)Math.Max(1, Math.Min(4000, Math.Floor((hiX - loX) / L.Cell) + 1));
        L.GY = (int)Math.Max(1, Math.Min(4000, Math.Floor((hiY - loY) / L.Cell) + 1));
        var tmp = new List<int>[L.GX * L.GY];
        for (int b = 0; b < L.Count; b++)
        {
            // 太扁的排除在索引外，查询时就不必再筛
            if (L.MaxZ[b] - L.MinZ[b] < MinBlockHeight) continue;
            // 天空盒 / 远景壳 / 地图底板：跨度超上限的一律不进索引
            if (L.MaxX[b] - L.MinX[b] > MaxSpan || L.MaxY[b] - L.MinY[b] > MaxSpan
                || L.MaxZ[b] - L.MinZ[b] > MaxSpan) continue;
            // 大物件（悬崖/山体/巨型岩壁）的包围盒不可信，不进索引——
            // 那种规模的遮挡交给地形高度场（高度差 + 坡度）判，避免"山顶被判成被挡住"
            double spanH = Math.Max(L.MaxX[b] - L.MinX[b], L.MaxY[b] - L.MinY[b]);
            if (spanH > BoxTrustSpan) continue;
            int cx0 = (int)Math.Floor((L.MinX[b] - L.OriginX) / L.Cell), cx1 = (int)Math.Floor((L.MaxX[b] - L.OriginX) / L.Cell);
            int cy0 = (int)Math.Floor((L.MinY[b] - L.OriginY) / L.Cell), cy1 = (int)Math.Floor((L.MaxY[b] - L.OriginY) / L.Cell);
            if (cx1 - cx0 > 200 || cy1 - cy0 > 200) continue;   // 异常巨大的盒子不进格索引
            for (int cy = Math.Max(0, cy0); cy <= Math.Min(L.GY - 1, cy1); cy++)
                for (int cx = Math.Max(0, cx0); cx <= Math.Min(L.GX - 1, cx1); cx++)
                {
                    int gi = cy * L.GX + cx;
                    (tmp[gi] ??= new List<int>()).Add(b);
                }
        }
        L.Cells = new int[tmp.Length][];
        for (int i = 0; i < tmp.Length; i++) if (tmp[i] != null) L.Cells[i] = tmp[i].ToArray();
    }

    /// <summary>热重载 / 换图后清空缓存。</summary>
    public static void Invalidate()
    {
        lock (Lock) { Cache.Clear(); }
    }

    static void EnsurePathIndex()
    {
        if (_indexLoaded) return;
        _indexLoaded = true;
        try
        {
            foreach (var f in Directory.GetFiles(DataDir, "*.obsz"))
                PathCache[Path.GetFileNameWithoutExtension(f)] = f;
            A11yLog.Info("[Obstacles] 障碍物索引: " + PathCache.Count + " 个关卡");
        }
        catch (Exception ex) { A11yLog.Warning("[Obstacles] 建索引失败: " + ex.Message); }
    }
}
