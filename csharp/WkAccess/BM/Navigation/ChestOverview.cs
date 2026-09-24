using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Navigation;

/// <summary>一条宝箱/容器记录（离线清单的一行）+ 运行时解析结果。</summary>
public sealed class ChestEntry
{
    /// <summary>章节号（1..6，与 StoryData.GetCurrentChapter 同一套编号）。</summary>
    public int Chapter;
    /// <summary>分类：chapter=本章宝箱 / arena=战场宝箱 / special=特殊宝箱。</summary>
    public string Bucket = ChestOverview.BucketChapter;
    /// <summary>游戏内部子关卡名（如 HFS01_Item_Treasure_Forest），只进日志。</summary>
    public string Level = "";
    /// <summary>菜单里的显示名（区域中文名 / "赤髯龙战场" / "业缘洞天棺材"）。</summary>
    public string Name = "";
    /// <summary>存档持久表的主键（= BUS_GuidComp.UnitRandomGuid，见离线结论 §二）。</summary>
    public string Guid = "";
    public float X, Y, Z;

    // ── 运行时解析（BuildResolved 里填；同一 Entry 对象每次重建覆盖）──
    /// <summary>当前地图里的活体 actor（null = 这张图里没有它）。</summary>
    public AActor? Actor;
    /// <summary>是否在当前加载的地图里（有活体 = 铁定同图；没活体时由 MapBoundsProvider 按
    /// areas.json 登记 + 边界框判定，与剧情站传送同一个口径）。决定列表里说不说得清"在哪、多远"。</summary>
    public bool SameMap;
    /// <summary>是否已开/已领（持久状态 1 或 3）。</summary>
    public bool Done;
    /// <summary>两条路（活体 / 存档持久表）里读到过记录吗。false = 从没交互过，或**两条路都失效了**
    /// ——后者会让整章的箱子全报"未开"，是这套功能唯一需要盯的失败模式，所以单留一个标记进日志。</summary>
    public bool HasRecord;
    /// <summary>水平距离（米）；-1 = 不在本图/算不出。</summary>
    public double Distance = -1;
    /// <summary>方位角（0=正前，顺时针）；只有本图才有意义。</summary>
    public double Azimuth;
}

/// <summary>
/// 章节宝箱概览（2026-09-25 用户需求）：「本章还剩几个箱子没开、剩下在哪」。
///
/// 数据 = 打包携带的 chest-overview.tsv（176 行，从游戏 pak 的奖励掉落表离线对账出来的容器清单，
/// 含章节/分类/区域名/guid/坐标；对账过程见 _saves-probe/章节宝箱-离线结论.md）。
///
/// 状态判定**与右键扫描同一口径**（<see cref="EnvironmentScanner.IsInteractDone"/>）：
/// 持久状态 <c>BeforeInactive(1)</c> 或 <c>AfterInactive(3)</c> = 已开；<c>2</c>/<c>0</c> = 未开。
/// 那条口径是 2026-08-30 → 09-05 四轮实机修订出来的（探针实锤：拨浪鼓已摇=1、鼠村出口门已开=1、
/// 未开大门/未采集=2），**不要另立一套**。
///
/// 状态的两个来源（先活体、后持久表），这是本功能能做"整章"的关键：
///   ① 活体：当前地图的交互物 actor 按 guid 匹配 → 读它身上的 BUC_InteractData.InteractUnitStatePersistent
///      （与右键扫描读的是同一个字段，所以同一张图里概览与右键绝不会互相矛盾）；
///   ② 存档持久表：BIC_PersistentECSData.FindBUCDataByGuid(guid) —— 复活/读档时整张表都在内存里，
///      **没加载的地图也有记录**，所以能统计整章（一期只有当前地图是做不到"本章还剩几个"的）。
///      注意必须用 FindBUCDataByGuid（只读）：FindOrAllocBUCDataByGuid 会给没记录的目标凭空建一条，
///      那是写游戏存档数据，不能干。
/// 两处都没有记录 = 从没交互过 = 未开（离线交叉表里没开过的箱子就是缺记录或读 2）。
/// </summary>
public static class ChestOverview
{
    public const string BucketChapter = "chapter";
    public const string BucketArena = "arena";
    public const string BucketSpecial = "special";

    const string FileName = "chest-overview.tsv";

    static List<ChestEntry>? _all;
    static bool _loadFailed;

    /// <summary>分类中文名（菜单三个子项用）。</summary>
    public static string BucketName(string bucket) => bucket switch
    {
        BucketArena => "战场宝箱",
        BucketSpecial => "特殊宝箱",
        _ => "本章宝箱",
    };

    // ── 清单加载 ────────────────────────────────────────────────

    /// <summary>清单（懒加载，失败返回空表；只读，调用方不要改）。</summary>
    public static List<ChestEntry> All
    {
        get
        {
            if (_all != null) return _all;
            if (_loadFailed) return _all ?? new List<ChestEntry>();
            try
            {
                _all = Load();
                A11yLog.Info($"[ChestOverview] {FileName} 加载完成: {_all.Count} 个容器");
            }
            catch (Exception ex)
            {
                _loadFailed = true;   // 失败不再重试（与 AreasData 不同：这份是打包自带的静态清单，缺了就是装错了）
                A11yLog.Error($"[ChestOverview] {FileName} 加载失败: {ex.Message}");
                _all = new List<ChestEntry>();
            }
            return _all;
        }
    }

    static List<ChestEntry> Load()
    {
        var list = new List<ChestEntry>();
        var modDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName);
        var path = Path.Combine(modDir, FileName);
        if (!File.Exists(path))
        {
            A11yLog.Error($"[ChestOverview] {FileName} 不存在: {path}");
            return list;
        }

        var lines = File.ReadAllLines(path, System.Text.Encoding.UTF8);
        bool header = true;
        int bad = 0;
        foreach (var raw in lines)
        {
            // 第一行是表头；顺带吃掉可能的 BOM（写到磁盘的工具不该加，但不值得因为这个整表报废）
            var line = header ? raw.TrimStart('\uFEFF') : raw;
            if (header) { header = false; continue; }
            if (string.IsNullOrWhiteSpace(line)) continue;
            var f = line.Split('\t');
            if (f.Length < 8) { bad++; continue; }
            try
            {
                list.Add(new ChestEntry
                {
                    Chapter = int.Parse(f[0], System.Globalization.CultureInfo.InvariantCulture),
                    Bucket = f[1],
                    Level = f[2],
                    Name = f[3],
                    Guid = f[4],
                    X = float.Parse(f[5], System.Globalization.CultureInfo.InvariantCulture),
                    Y = float.Parse(f[6], System.Globalization.CultureInfo.InvariantCulture),
                    Z = float.Parse(f[7], System.Globalization.CultureInfo.InvariantCulture),
                });
            }
            catch { bad++; }
        }
        if (bad > 0) A11yLog.Warning($"[ChestOverview] {FileName} 有 {bad} 行解析失败（已跳过）");
        return list;
    }

    /// <summary>该分类下这一章有多少个容器（不查状态，给"本回有没有"用）。</summary>
    public static int CountIn(int chapter, string bucket)
    {
        int n = 0;
        foreach (var e in All) if (e.Chapter == chapter && e.Bucket == bucket) n++;
        return n;
    }

    // ── 运行时解析（状态 + 是否当前地图 + 距离方位）──────────────

    // 当前地图的 交互物 guid → actor 索引（重建时机：地图名变了 / 强制要求刷新）。
    static Dictionary<string, AActor>? _liveByGuid;
    static string _liveMapName = "";
    static bool _warnedLookup;

    /// <summary>世界枚举一次，建立本图交互物的 guid→actor 索引（复用 WorldEntityScanner 的全量枚举）。</summary>
    static void EnsureLiveIndex(bool force)
    {
        string map = "";
        try { map = WkUtils.GetWorld()?.GetName() ?? ""; } catch { }
        if (!force && _liveByGuid != null && _liveMapName == map) return;

        var idx = new Dictionary<string, AActor>(StringComparer.Ordinal);
        int noGuid = 0;
        try
        {
            foreach (var a in WorldEntityScanner.GetInteractableActors())
            {
                try
                {
                    if (a == null || a.IsDestroyed) continue;
                    var g = BGUFuncLibSceneObj.BGUGetFinalGuidByComponent(a);
                    if (string.IsNullOrEmpty(g)) { noGuid++; continue; }
                    if (!idx.ContainsKey(g)) idx[g] = a;
                }
                catch { }
            }
        }
        catch (Exception ex) { A11yLog.Warning($"[ChestOverview] 本图交互物枚举异常: {ex.Message}"); }

        _liveByGuid = idx;
        _liveMapName = map;
        A11yLog.Info($"[ChestOverview] 本图交互物索引: 地图[{map}] {idx.Count} 个带 guid"
                     + (noGuid > 0 ? $"（{noGuid} 个取不到 guid，已跳过）" : ""));
    }

    /// <summary>解析一条记录：是否本图、活体、开关状态、距离方位。玩家位置读不到时也能给出状态。
    /// needMap=false（只数个数时）跳过地图判定——MapBoundsProvider 每次都会写一行 [MapCheck] 日志，
    /// 第 1 层翻三项就把日志刷满了。</summary>
    static void Resolve(ChestEntry e, FVector? playerPos, bool needMap)
    {
        e.Actor = null;
        e.SameMap = false;
        e.Distance = -1;
        e.Azimuth = 0;
        e.HasRecord = false;

        int? state = null;
        try
        {
            // ① 本图活体（与右键扫描同源：同一个 actor、同一个字段）
            EnsureLiveIndex(force: false);
            if (_liveByGuid != null && _liveByGuid.TryGetValue(e.Guid, out var a) && a != null && !a.IsDestroyed)
            {
                e.Actor = a;
                e.SameMap = true;
                var d = BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(a);
                if (d != null) state = (int)d.InteractUnitStatePersistent;
            }

            var world = WkUtils.GetWorld();
            if (world == null) { e.HasRecord = state != null; e.Done = state == 1 || state == 3; return; }

            // ② 兜底找活体（世界枚举里没有：可能没挂 BUS_GuidComp，走游戏自己的 guid→actor 表）
            if (e.Actor == null)
            {
                var a2 = BGU_DataUtil.GetActorByGuid(world, e.Guid);
                if (a2 != null && !a2.IsDestroyed)
                {
                    e.Actor = a2;
                    e.SameMap = true;
                    var d2 = BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(a2);
                    if (d2 != null) state = (int)d2.InteractUnitStatePersistent;
                }
            }

            // ③ 存档持久表（整章都在，含没加载的地图）。**只读查询**：FindOrAlloc 会凭空建记录，禁用。
            if (state == null)
            {
                var pes = BGU_DataUtil.GetGameInstanceReadonlyData<BIC_PersistentECSData, BIC_PersistentECSData>(world);
                if (pes != null && pes.FindBUCDataByGuid(e.Guid, 0, out var buc)
                    && buc != null && buc.BUCInteractData != null)
                {
                    state = buc.BUCInteractData.InteractUnitStatePersistent;
                }
            }
        }
        catch (Exception ex)
        {
            if (!_warnedLookup)
            {
                _warnedLookup = true;   // 只记一次，别刷屏
                A11yLog.Error($"[ChestOverview] 状态读取异常（后续同类只记一次）: {ex.Message}");
            }
        }

        // 没有记录 = 从没交互过 = 未开（口径同 EnvironmentScanner.IsInteractDone：1/3 已开，2/0 未开）
        e.HasRecord = state != null;
        e.Done = state == 1 || state == 3;

        // 不在本图的还要再问一次地图口径（与剧情站传送**完全同一个调用**）：
        //   ① 有活体 → 铁定本图（上面已置 true）；
        //   ② 没活体（子关卡没加载 / 目标在别的地图）→ 交给 MapBoundsProvider：先按 areas.json 登记判图，
        //      判不出再退回边界框。**刻意不自己发明一套"子关卡名前缀"判图**——猜错会把盲人传进未加载的
        //      区域（摔下去），而这条路径是剧情传送长期在跑、用户认过的（Boss 未出生时 actor 也是空，
        //      全靠这里兜住同图判定）。
        if (needMap && !e.SameMap)
        {
            try { e.SameMap = MapBoundsProvider.IsSameMap(new FVector(e.X, e.Y, e.Z), e.Name, false); }
            catch { }
        }

        if (!needMap) return;   // 只数个数：距离方位没必要算

        // 距离方位（只对本图有意义）
        if (e.Actor != null)
        {
            try
            {
                var p = e.Actor.GetActorLocation();
                e.X = p.X; e.Y = p.Y; e.Z = p.Z;   // 活体坐标优先（比 pak 里的静态坐标新）
            }
            catch { }
        }
        if (playerPos != null)
        {
            double dx = e.X - playerPos.Value.X, dy = e.Y - playerPos.Value.Y;
            e.Distance = Math.Sqrt(dx * dx + dy * dy) / 100.0;
            try { e.Azimuth = EnvironmentScanner.RecalcAzimuth(new FVector(e.X, e.Y, e.Z)); } catch { }
        }
    }

    /// <summary>取这一章这一类的全部记录，解析好状态/距离并排好序（未开在前、本图在前、近的在前）。
    /// 每次调用都重新解析（菜单每次进列表调一次，距离是进列表那一刻的实况）。</summary>
    public static List<ChestEntry> BuildResolved(int chapter, string bucket)
    {
        var list = new List<ChestEntry>();
        foreach (var e in All) if (e.Chapter == chapter && e.Bucket == bucket) list.Add(e);
        if (list.Count == 0) return list;

        FVector? playerPos = null;
        try
        {
            var pawn = WkUtils.GetControlledPawn();
            if (pawn != null && !pawn.IsDestroyed) playerPos = pawn.GetActorLocation();
        }
        catch { }

        EnsureLiveIndex(force: true);   // 进列表强制重枚举：子关卡是流式加载的，缓存的索引可能少了刚进来的箱子
        foreach (var e in list) Resolve(e, playerPos, needMap: true);
        list.Sort(CompareEntries);

        int done = 0, same = 0, noRec = 0;
        foreach (var e in list) { if (e.Done) done++; if (e.SameMap) same++; if (!e.HasRecord) noRec++; }
        A11yLog.Info($"[ChestOverview] 第{chapter}章 {BucketName(bucket)}: 共{list.Count} 已开{done} 未开{list.Count - done}"
                     + $" 本图{same} 无记录{noRec}");
        // 唯一需要盯的失败模式：两条路都读不到 → 整章会全报"未开"（会让盲人白跑一趟）。
        // 出现这行就说明持久表接口没读到，得回头看日志里"本图交互物索引"那行的数字。
        if (noRec == list.Count && list.Count > 0)
            A11yLog.Warning($"[ChestOverview] 第{chapter}章 {BucketName(bucket)}: {list.Count} 个**一条记录都没读到**"
                            + "（活体与存档持久表两条路都空）→ 本次概览会全部报未开，请把日志发回来");
        return list;
    }

    /// <summary>这一章这一类的「已开 / 总数」（设置菜单第 1 层的值文本用）。</summary>
    public static (int Done, int Total) Summary(int chapter, string bucket)
    {
        int total = 0, done = 0, noRec = 0;
        try
        {
            FVector? playerPos = null;
            try
            {
                var pawn = WkUtils.GetControlledPawn();
                if (pawn != null && !pawn.IsDestroyed) playerPos = pawn.GetActorLocation();
            }
            catch { }
            EnsureLiveIndex(force: false);
            foreach (var e in All)
            {
                if (e.Chapter != chapter || e.Bucket != bucket) continue;
                Resolve(e, playerPos, needMap: false);
                total++;
                if (e.Done) done++;
                if (!e.HasRecord) noRec++;
            }
            if (total > 0 && noRec == total)
                A11yLog.Warning($"[ChestOverview] 第{chapter}章 {BucketName(bucket)}: {total} 个**一条记录都没读到**"
                                + "（活体与存档持久表两条路都空）→ 本次概览会全部报未开，请把日志发回来");
        }
        catch (Exception ex) { A11yLog.Warning($"[ChestOverview] 统计异常: {ex.Message}"); }
        return (done, total);
    }

    /// <summary>未开在前 → 本图在前（近→远）→ 名字/关卡/guid 兜底（保证顺序稳定可预期）。</summary>
    static int CompareEntries(ChestEntry a, ChestEntry b)
    {
        if (a.Done != b.Done) return a.Done ? 1 : -1;
        if (a.SameMap != b.SameMap) return a.SameMap ? -1 : 1;
        if (a.SameMap && b.SameMap)
        {
            int c = a.Distance.CompareTo(b.Distance);
            if (c != 0) return c;
        }
        int n = string.CompareOrdinal(a.Name, b.Name);
        if (n != 0) return n;
        n = string.CompareOrdinal(a.Level, b.Level);
        if (n != 0) return n;
        return string.CompareOrdinal(a.Guid, b.Guid);
    }

    // ── 播报文本 ────────────────────────────────────────────────

    /// <summary>列表里一条的播报：「第X个，共Y个，区域/名，方位，距离，已开/未开」。
    /// 不在本图的念「不在当前地图」——这样"剩下的箱子在别的图"是听得出来的，
    /// 不会让人对着"未开"却找不到。</summary>
    public static string ItemText(ChestEntry e, int index, int total)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append("第").Append(index + 1).Append("个，共").Append(total).Append("个，").Append(e.Name);
        if (e.SameMap && e.Distance >= 0)
        {
            sb.Append('，').Append(EnvironmentScanner.AzimuthToWord(e.Azimuth));
            int m = (int)Math.Round(e.Distance);
            if (m > 0) sb.Append('，').Append(m).Append('米');
            else sb.Append('，').Append("就在脚下");
        }
        else
        {
            sb.Append('，').Append("不在当前地图");
        }
        sb.Append('，').Append(e.Done ? "已开" : "未开");
        return sb.ToString();
    }

    /// <summary>进列表时的摘要：「共Y个，已开D个，未开N个」；空列表时给"为什么进不去"。</summary>
    public static string Header(int chapter, string bucket, List<ChestEntry> list)
    {
        if (list.Count == 0)
            return chapter <= 0 ? "不知道现在在第几章" : $"这一回没有{BucketName(bucket)}";
        int done = 0;
        foreach (var e in list) if (e.Done) done++;
        return $"共{list.Count}个，已开{done}个，未开{list.Count - done}个";
    }

    // ── 导航 / 传送（走 NavMenu 的交互锁那一套，与右键锁定同源）────

    /// <summary>导航到这条宝箱：锁定交互槽并开始跟随。不在当前地图 → 已播报原因并返回 false。</summary>
    public static bool TryNavigate(ChestEntry e)
    {
        if (!Usable(e, "导航")) return false;
        return NavMenu.TryLockInteractPoint(DisplayName(e), e.X, e.Y, e.Z, e.Actor);
    }

    /// <summary>传送到这条宝箱：同图才传（跨图没有关卡加载，坐标瞬移会把人丢到本图的对应坐标上）。</summary>
    public static bool TryTeleport(ChestEntry e)
    {
        if (!Usable(e, "传送")) return false;
        return NavMenu.TryTeleportInteractPoint(DisplayName(e), e.X, e.Y, e.Z, e.Actor);
    }

    /// <summary>能不能去：必须在当前地图。不在就给一句能让人接下去的话（去别的图得走剧情站点/土地庙）。
    /// 直接用列表构建时算好的 <see cref="ChestEntry.SameMap"/>（进列表到按回车之间只有几秒，玩家没换图），
    /// 不重复调 MapBoundsProvider——那个函数每次都写一行 [MapCheck] 日志，几十个箱子会把日志刷满。</summary>
    static bool Usable(ChestEntry e, string action)
    {
        if (e.SameMap) return true;
        A11yLog.Info($"[ChestOverview] {action}跳过（不在本图）: {e.Name} 图[{e.Level}]");
        A11yTolk.Speak($"它在{e.Name}，不在你现在这张图，用剧情站点过去", interrupt: true, bypassSuppress: true);
        return false;
    }

    /// <summary>导航/传送时念的名字：已开的补一句，免得对着开过的箱子还带路。</summary>
    static string DisplayName(ChestEntry e) => e.Done ? e.Name + "（已开过）" : e.Name;
}
