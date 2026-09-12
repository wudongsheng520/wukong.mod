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
/// 地形高度场（2026-09-13 新增）：离线从游戏 pak 解出的地形顶点高度，运行时按世界坐标直查。
///
/// <para>【数据来源】pak 里每个 LandscapeComponent 内嵌一张 64x64 的 16bit 高度图
/// （HeightmapTexture）。离线工具把它拼成整张地形，见
/// <c>docs/地形高度图离线提取-实测成功.md</c>；生成工具 <c>E:\mod\landextract\TerrainPack</c>。</para>
///
/// <para>【高度解码】实测 <c>raw = (G&lt;&lt;8)|R</c>（BGRA8 里 byte1 当高字节）；四种拼法里它最平滑
/// （归一化粗糙度 0.033 vs 0.092）。Z 缩放实测：raw 0..65535 对应局部 0..100 世界单位。</para>
///
/// <para>【世界坐标】由关卡里地形 Actor 的 RootComponent0 变换推出
/// （world = Root + RotZ(Yaw)·(local·Scale)），存成仿射三元组 origin/v/u，
/// 因此旋转也精确——不同关卡的 Yaw 各不相同。</para>
///
/// <para>【为什么需要它】游戏自带的 FindPathToLocation 只在已加载 tile 内有效（跨区会截断成
/// 十几米），且拿不到"脚下多高 / 这里多陡 / 我在第几层"。有地形高度场后这些都能离线算。</para>
///
/// <para>【未归位关卡】origin/v/u 全为 0 时 <see cref="IsRegistered"/> 为 false：
/// 高度值的**相对**起伏仍然准确，但不能当世界 Z 用。按 Ctrl+D4 可以把当前坐标打进日志用于归位。</para>
/// </summary>
public static class TerrainHeight
{
    // ── 格式常量 ──
    const uint Magic = 0x315A4748;          // "HGZ1" 小端
    const short NoTerrain = -32768;

    sealed class Tile
    {
        public string Level;
        public int W, H, MinSX, MinSY, RawMin, RawMax;
        public double OriginX, OriginY, OriginZ;
        public double VX, VY, UX, UY;       // 沿 i / 沿 j 走一格的世界 XY 位移
        public double DzPerRaw;             // 世界 Z / raw
        public short[] Data;
        public bool Registered;
        public double Det;

        /// <summary>raw(i16) -> 世界 Z。</summary>
        public double ToWorldZ(int rawI16) => OriginZ + (rawI16 + 32768) * DzPerRaw;

        public bool TryRaw(int i, int j, out int raw)
        {
            raw = 0;
            if (i < 0 || j < 0 || i >= W || j >= H) return false;
            short v = Data[j * W + i];
            if (v == NoTerrain) return false;
            raw = v + 32768;
            return true;
        }

        /// <summary>世界 XY -> 格号 (i,j)，再取世界 Z。无地形/出界返回 false。</summary>
        public bool TryHeight(double wx, double wy, out double z)
        {
            z = 0;
            if (!Registered || Math.Abs(Det) < 1e-9) return false;
            double dx = wx - OriginX, dy = wy - OriginY;
            // 解 [V U] * (i,j)^T = (dx,dy)
            double fi = (dx * UY - dy * UX) / Det;
            double fj = (VX * dy - VY * dx) / Det;
            int i = (int)Math.Round(fi), j = (int)Math.Round(fj);
            if (!TryRaw(i, j, out var raw)) return false;
            z = ToWorldZ(raw - 32768);
            return true;
        }

        /// <summary>世界 XY -> 格号（浮点，供坡度用中心差分）。</summary>
        public bool TryGrid(double wx, double wy, out double fi, out double fj)
        {
            fi = fj = 0;
            if (!Registered || Math.Abs(Det) < 1e-9) return false;
            double dx = wx - OriginX, dy = wy - OriginY;
            fi = (dx * UY - dy * UX) / Det;
            fj = (VX * dy - VY * dx) / Det;
            return true;
        }

        /// <summary>该世界点是否落在这张地形的范围内（含 1 格容差）。</summary>
        public bool InBox(double wx, double wy)
        {
            if (!TryGrid(wx, wy, out var fi, out var fj)) return false;
            return fi >= -1 && fj >= -1 && fi <= W && fj <= H;
        }
    }

    static readonly object Lock = new object();
    static readonly Dictionary<string, Tile> Cache = new(StringComparer.OrdinalIgnoreCase);
    static readonly Dictionary<string, string> PathCache = new(StringComparer.OrdinalIgnoreCase);
    static bool _indexLoaded;
    static bool _dirMissing;

    static string DataDir => Path.Combine(
        AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName, "data", "terrain");

    // ── 对外查询 ──

    /// <summary>该关卡的地形是否已加载且已归位（归位后才能当世界 Z 用）。</summary>
    public static bool IsRegistered(string level)
    {
        var t = Ensure(level);
        return t != null && t.Registered;
    }

    /// <summary>该关卡是否已有地形数据（不要求归位）。</summary>
    public static bool HasData(string level) => Ensure(level) != null;

    /// <summary>地形文件总数（诊断用）。</summary>
    public static int IndexCount
    {
        get { EnsurePathIndex(); lock (Lock) return PathCache.Count; }
    }

    /// <summary>
    /// 该 XY 无地形覆盖时，报告离最近的地形边界还有多少世界单位（供诊断）。
    /// 没找到任何地形返回 NaN。
    /// </summary>
    public static double NearestEdgeDistance(double wx, double wy, out string nearestTile, out string side)
    {
        nearestTile = null; side = null;
        double best = double.MaxValue;
        EnsurePathIndex();
        List<string> names;
        lock (Lock) names = new List<string>(PathCache.Keys);
        foreach (var n in names)
        {
            Tile t = null;
            lock (Lock) Cache.TryGetValue(n, out t);
            if (t == null) t = PeekHeader(n);
            if (t == null || !t.Registered) continue;
            if (Math.Abs(t.Det) < 1e-9) continue;
            double dx = wx - t.OriginX, dy = wy - t.OriginY;
            double fi = (dx * t.UY - dy * t.UX) / t.Det;
            double fj = (t.VX * dy - t.VY * dx) / t.Det;
            // 到 [0,W]x[0,H] 矩形外的距离（格）
            double ex = fi < 0 ? -fi : (fi > t.W ? fi - t.W : 0);
            double ey = fj < 0 ? -fj : (fj > t.H ? fj - t.H : 0);
            double d = Math.Sqrt(ex * ex + ey * ey);
            if (d < best)
            {
                best = d;
                nearestTile = t.Level;
                double lenV = Math.Sqrt(t.VX * t.VX + t.VY * t.VY);
                side = (d * (lenV > 1 ? lenV : 100.0)).ToString("F0", CultureInfo.InvariantCulture) + " 世界单位";
            }
        }
        if (nearestTile == null) return double.NaN;
        // 换算成世界单位
        double lv = 100.0;
        foreach (var n in names)
        {
            if (n != nearestTile) continue;
            Tile t = null;
            lock (Lock) Cache.TryGetValue(n, out t);
            if (t == null) t = PeekHeader(n);
            if (t != null) { double v = Math.Sqrt(t.VX * t.VX + t.VY * t.VY); if (v > 1) lv = v; }
            break;
        }
        return best * lv;
    }

    /// <summary>指定关卡、指定世界 XY 处的地面世界 Z。取不到返回 null。</summary>
    public static double? GetHeightAt(string level, double wx, double wy)
    {
        var t = Ensure(level);
        if (t == null) return null;
        return t.TryHeight(wx, wy, out var z) ? z : (double?)null;
    }

    /// <summary>当前关卡、指定世界 XY 处的地面世界 Z。</summary>
    public static double? GetHeightAtCurrent(double wx, double wy)
        => GetHeightAt(GameState.CurrentMapName, wx, wy);

    /// <summary>
    /// 当前关卡、指定 XY 处的坡度（度）。用相隔 2 格（约 200 世界单位 ≈ 2 米）的中心差分，
    /// 避免单格噪声。取不到返回 null。
    /// </summary>
    public static double? GetSlopeAtCurrent(double wx, double wy)
    {
        var t = Ensure(GameState.CurrentMapName);
        if (t == null || !t.Registered) return null;
        if (!t.TryGrid(wx, wy, out var fi, out var fj)) return null;
        int i = (int)Math.Round(fi), j = (int)Math.Round(fj);
        if (!t.TryRaw(i, j, out var c)) return null;
        if (!t.TryRaw(i + 2, j, out var ip)) ip = c;
        if (!t.TryRaw(i - 2, j, out var im)) im = c;
        if (!t.TryRaw(i, j + 2, out var jp)) jp = c;
        if (!t.TryRaw(i, j - 2, out var jm)) jm = c;
        // 每 2 格的 raw 变化 -> 世界高差
        double dzdi = (ip - im) * t.DzPerRaw / 4.0;
        double dzdj = (jp - jm) * t.DzPerRaw / 4.0;
        // 每格的世界水平步长
        double lenV = Math.Sqrt(t.VX * t.VX + t.VY * t.VY);
        double lenU = Math.Sqrt(t.UX * t.UX + t.UY * t.UY);
        if (lenV < 1e-6 || lenU < 1e-6) return null;
        double gx = dzdi / lenV, gy = dzdj / lenU;
        double grad = Math.Sqrt(gx * gx + gy * gy);
        return Math.Atan(grad) * 180.0 / Math.PI;
    }

    /// <summary>诊断用：当前关卡地形的概况。</summary>
    public static string Describe(string level)
    {
        if (string.IsNullOrEmpty(level)) return "关卡名为空";
        var t = Ensure(level);
        if (t == null) return "无地形数据（" + level + "）";
        return string.Format(CultureInfo.InvariantCulture,
            "{0}: {1}x{2} 顶点, 世界起点 ({3:F0},{4:F0},{5:F1}), 世界尺寸 {6:F0}x{7:F0}, raw {8}..{9}, {10}",
            t.Level, t.W, t.H, t.OriginX, t.OriginY, t.OriginZ,
            (t.W - 1) * Math.Sqrt(t.VX * t.VX + t.VY * t.VY),
            (t.H - 1) * Math.Sqrt(t.UX * t.UX + t.UY * t.UY),
            t.RawMin, t.RawMax, t.Registered ? "已归位" : "未归位（高度不可当世界Z用）");
    }

    /// <summary>
    /// ★推荐入口：在**所有**已加载地形里找 (wx,wy) 处地面 Z，取"最接近 hintZ"的那个。
    ///
    /// <para>为什么需要 hintZ：一个 XY 会同时落在多张重叠地形上（World Partition 的不同格子、
    /// <summary>不同精度档、以及 *_GrayBox_* 开发用碰撞档，实测最多 21 张重叠）。读单个文件会随机
    /// 撞上一张错的。玩家真实高度 hintZ 是最强的消歧依据——实测把命中率翻倍（4/49 → 8/49）。</para>
    /// </summary>
    /// <param name="wx">世界 X</param>
    /// <param name="wy">世界 Y</param>
    /// <param name="hintZ">消歧用的参考高度（传玩家当前 Z）</param>
    /// <param name="picked">命中的地形名（诊断用）</param>
    /// <param name="candidates">同时命中的地形数（诊断用）</param>
    public static double? GetHeightBest(double wx, double wy, double hintZ, out string picked, out int candidates)
    {
        picked = null; candidates = 0;
        double? best = null; double bestD = double.MaxValue;
        foreach (var t in CandidateTiles(wx, wy))
        {
            if (!t.TryHeight(wx, wy, out var z)) continue;
            candidates++;
            double d = Math.Abs(z - hintZ);
            if (d < bestD) { bestD = d; best = z; picked = t.Level; }
        }
        return best;
    }

    /// <summary>
    /// 只加载"可能覆盖该点"的地形：先从文件头读包围盒（几 KB），筛掉不相干的再全量加载。
    /// 258 张地形全量进内存约 340MB，游戏进程受不起——必须先筛。
    /// </summary>
    static IEnumerable<Tile> CandidateTiles(double wx, double wy)
    {
        EnsurePathIndex();
        List<string> names;
        lock (Lock) names = new List<string>(PathCache.Keys);

        foreach (var n in names)
        {
            Tile loaded = null;
            lock (Lock) Cache.TryGetValue(n, out loaded);
            if (loaded != null)
            {
                if (loaded.Registered && loaded.InBox(wx, wy)) yield return loaded;
                continue;
            }
            // 未加载：先读头部拿包围盒（几 KB），命中才全量加载
            var head = PeekHeader(n);
            if (head == null || !head.Registered || !head.InBox(wx, wy)) continue;
            var t = Ensure(n);
            if (t != null && t.Registered) yield return t;
        }
    }

    /// <summary>只读文件头（W/H/origin/v/u/dz），不读像素数据。</summary>
    static Tile PeekHeader(string level)
    {
        try
        {
            EnsurePathIndex();
            if (!PathCache.TryGetValue(level, out var file)) return null;
            using var fs = File.OpenRead(file);
            using var gz = new GZipStream(fs, CompressionMode.Decompress);
            // 头部 = 4(magic) + 4*4(W,H,MinSX,MinSY) + 4*2(rawMin,rawMax) + 8*8(originXYZ,V,U,dz) = 92 字节
            var head = new byte[92];
            int got = 0;
            while (got < head.Length)
            {
                int r = gz.Read(head, got, head.Length - got);
                if (r <= 0) break;
                got += r;
            }
            if (got < head.Length) return null;
            using var br = new BinaryReader(new MemoryStream(head));
            if (br.ReadUInt32() != Magic) return null;
            var t = new Tile { Level = level };
            t.W = br.ReadInt32(); t.H = br.ReadInt32();
            t.MinSX = br.ReadInt32(); t.MinSY = br.ReadInt32();
            t.RawMin = br.ReadInt32(); t.RawMax = br.ReadInt32();
            t.OriginX = br.ReadDouble(); t.OriginY = br.ReadDouble(); t.OriginZ = br.ReadDouble();
            t.VX = br.ReadDouble(); t.VY = br.ReadDouble();
            t.UX = br.ReadDouble(); t.UY = br.ReadDouble();
            t.DzPerRaw = br.ReadDouble();
            t.Det = t.VX * t.UY - t.VY * t.UX;
            t.Registered = (Math.Abs(t.VX) + Math.Abs(t.VY) + Math.Abs(t.UX) + Math.Abs(t.UY)) > 1e-6
                           && Math.Abs(t.Det) > 1e-9;
            return t;
        }
        catch { return null; }
    }

    /// <summary>热重载 / 换图后清空缓存。</summary>
    public static void Invalidate()
    {
        lock (Lock) { Cache.Clear(); }
    }

    // ── 加载 ──

    static Tile Ensure(string level)
    {
        if (string.IsNullOrEmpty(level)) return null;
        lock (Lock)
        {
            if (Cache.TryGetValue(level, out var hit)) return hit;
            var t = Load(level);
            Cache[level] = t;   // null 也缓存：免得每帧重试磁盘
            return t;
        }
    }

    /// <summary>关卡名 -> 候选文件名（地形文件按关卡命名，如 HFS01_Forest.hgtz）。</summary>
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

    static Tile Load(string level)
    {
        try
        {
            if (!Directory.Exists(DataDir))
            {
                if (!_dirMissing) { _dirMissing = true; A11yLog.Info("[Terrain] 无地形数据目录: " + DataDir); }
                return null;
            }
            EnsurePathIndex();

            string file = null;
            if (PathCache.TryGetValue(level, out var direct)) file = direct;
            else
                foreach (var cand in Candidates(level))
                    if (PathCache.TryGetValue(cand, out var p)) { file = p; break; }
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
            if (br.ReadUInt32() != Magic) { A11yLog.Warning("[Terrain] 格式不符: " + file); return null; }

            var t = new Tile { Level = Path.GetFileNameWithoutExtension(file) };
            t.W = br.ReadInt32(); t.H = br.ReadInt32();
            t.MinSX = br.ReadInt32(); t.MinSY = br.ReadInt32();
            t.RawMin = br.ReadInt32(); t.RawMax = br.ReadInt32();
            t.OriginX = br.ReadDouble(); t.OriginY = br.ReadDouble(); t.OriginZ = br.ReadDouble();
            t.VX = br.ReadDouble(); t.VY = br.ReadDouble();
            t.UX = br.ReadDouble(); t.UY = br.ReadDouble();
            t.DzPerRaw = br.ReadDouble();
            long n = (long)t.W * t.H;
            t.Data = new short[n];
            for (long i = 0; i < n; i++) t.Data[i] = br.ReadInt16();

            t.Det = t.VX * t.UY - t.VY * t.UX;
            // 归位判据：位移三元组非零（未归位的文件这里全 0）
            t.Registered = (Math.Abs(t.VX) + Math.Abs(t.VY) + Math.Abs(t.UX) + Math.Abs(t.UY)) > 1e-6
                           && Math.Abs(t.Det) > 1e-9;
            t.DzPerRaw = t.DzPerRaw > 1e-12 ? t.DzPerRaw : 100.0 / 65535.0;

            A11yLog.Info(string.Format(CultureInfo.InvariantCulture,
                "[Terrain] 加载 {0}: {1}x{2} 顶点 {3}KB {4}",
                t.Level, t.W, t.H, bytes.Length / 1024, t.Registered ? "已归位" : "未归位"));
            return t;
        }
        catch (Exception ex)
        {
            A11yLog.Warning("[Terrain] 加载失败 " + level + ": " + ex.Message);
            return null;
        }
    }

    static void EnsurePathIndex()
    {
        if (_indexLoaded) return;
        _indexLoaded = true;
        try
        {
            foreach (var f in Directory.GetFiles(DataDir, "*.hgtz"))
                PathCache[Path.GetFileNameWithoutExtension(f)] = f;
            A11yLog.Info("[Terrain] 地形索引: " + PathCache.Count + " 张");
        }
        catch (Exception ex) { A11yLog.Warning("[Terrain] 建索引失败: " + ex.Message); }
    }
}
