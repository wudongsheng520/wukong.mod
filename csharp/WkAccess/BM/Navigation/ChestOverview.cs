using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.BM.UI;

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
    /// <summary>菜单里的显示名（区域中文名 / "赤髯龙战场" / "沙门村-井底·疯虎洞棺材"）。</summary>
    public string Name = "";
    /// <summary>存档持久表的主键（= BUS_GuidComp.UnitRandomGuid，见离线结论 §二）。</summary>
    public string Guid = "";
    /// <summary>这只箱子**物理上在哪张关卡图**（tsv 第 9 列 `map`，与 areas.json 的 map / 传送同图判定同一套编号：
    /// 10 黑风山 / 11 隐·旧观音禅院 / 12 黑风山-尺木间 / 20 黄风岭 / 24 藏龙洞 / 25 斯哈里国 / 30 小西天 /
    /// 40 盘丝岭 / 50 火焰山 / 70 碧水洞 / 80 紫云山 / 98 花果山）。0 = 没有记录（如第 4 章"佛手虫战场"那只）。
    /// <para>来路 = 官方 actor 摆位表 `GMMapStaticData.json` 里这条 guid 所在的那张图，
    /// 由 <c>tools\gen-chest-maps.py</c> 生成；不是猜的、不是第三方数据。判"坐标兜底能不能用"要用它。</para></summary>
    public int LevelMapId;
    /// <summary>当前用来带路的坐标：活体在时是**活体实时坐标**，坐标兜底时是清单坐标（估算）。
    /// 没活体也没兜底时保持清单原值（此时不给带路，见 <see cref="ReferenceUsable"/>）。</summary>
    public float X, Y, Z;
    /// <summary>清单里那份坐标原值（官方 actor 摆位表的值，永不改写）——活体在时用它做误差巡检。</summary>
    public float StaticX, StaticY, StaticZ;

    // ── 运行时解析（BuildResolved 里填；同一 Entry 对象每次重建覆盖）──
    /// <summary>当前加载区域里的活体 actor（null = 这片区域现在没有它）。</summary>
    public AActor? Actor;
    /// <summary>游戏自己的名字（`InteractiveUnitCommDesc.Name`，与右键扫描**同一个字段、同一个解析**）：
    /// 有活体时念它，玩家才能把概览和"右键扫出来的那个"对上号。拿不到 = 空串。</summary>
    public string ObjName = "";
    /// <summary>是否在当前加载的这片区域里。**判据只有一条：枚举到了它的活体**。
    /// 2026-09-25 实机踩坑：原来还允许"按坐标/地图边界判同图"，结果站在赤髯龙战场（-92k,-20k）
    /// 时 15 个箱子里 12 个被判"本图"，站在隐·旧观音禅院时 9 个被判"本图"——而那两个图里
    /// 各只有 2 / 4 个交互物有 guid。黑风山的边界框盖住了整章坐标、按名字查图号又都指向 10，
    /// 于是别的子关卡的箱子被算成"就在 4 米外"，把人指向空地（用户实机走过去的正是这个）。
    /// 坐标在"子关卡之间空间重叠"的关卡（隐·旧观音禅院就是主寺的同坐标旧版）根本没法判归属，
    /// 所以只认活体。
    /// <para>2026-10-09：**这条判据不放宽**——"坐标可以用了"另开一个 <see cref="CoordsUsable"/>，
    /// 且它只认"清单里的图号 == 当前图号"。两者播报用词也不同（精确 / 估算）。</para></summary>
    public bool SameMap;
    /// <summary>是否已开（持久状态 `AfterInactive(3)`）。**只认 3**，见类注释。</summary>
    public bool Done;
    /// <summary>坐标兜底（2026-10-09 追加）：枚举不到活体，但**这只箱子记的图号 == 我当前所在图号**
    /// ⇒ 它就在这片区域里、只是所在的子关卡这会儿没加载（实机：站在黑风洞-见谛峰土地庙，
    /// 143 米外那只"黑风山·见谛峰"箱子所在的 `HFS01_Item_Treasure_Top` 没加载），
    /// 于是 x/y/z 用清单里那份坐标带路（口径 = **估算**，播报见 `ChestOverview.ItemText`）。
    /// <para><b>只有一条放行条件：图号相等</b>（与打坐点概览 `CoordsUsable` 同一条铁律）——
    /// 不同关卡的空间坐标会重叠（黑风山 10 与黄风岭 20 的 XY 范围大面积重叠，见谛峰那只箱子
    /// (-69961,41520) 同时落在两张图里；火焰山 50 与碧水洞 70 最近处也只差百余米），
    /// 拿别张图的坐标算"在你 300 米外"就是把人往空地指。当前图号判不出（=0）时**不放行**。</para></summary>
    public bool CoordsUsable;
    /// <summary>这一条**现在就能带路**：活体枚举到了（精确），或者坐标兜底可用（估算）。
    /// 面板导航/传送与 `ChestOverview.Usable` 认这一个。</summary>
    public bool ReferenceUsable => Actor != null || CoordsUsable;
    /// <summary>播报里要写"（估算）"吗：这一条的坐标不是从活体上读的。</summary>
    public bool EstimatedRef => Actor == null && CoordsUsable;
    /// <summary>两条路（活体 / 存档持久表）里读到过记录吗。false = 从没交互过，或**两条路都失效了**
    /// ——后者会让整章的箱子全报"未开"，是这套功能唯一需要盯的失败模式，所以单留一个标记进日志。</summary>
    public bool HasRecord;
    /// <summary>水平距离（米）；-1 = 去不了/算不出。本图（精确）与坐标兜底（估算）都算。</summary>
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
/// 状态判定（**2026-10-02 二次订正**）：看 **`InteractUnitStatePersistent` 与
/// `ActionGroupIDPersistent` 这一对儿**，不是只看 state。游戏存档只存这两个字段（`BUC_InteractData`
/// 的 `f1/f2`；`RewardDropID` 不进存档），所以"开没开"只能从这一对儿读出来。
///
/// **两种"已开"写法**（236 份存档全量对账 + 官方交互单位表 `interactive-comm-pb.txt` 交叉核对；
/// 复算方法见 docs\宝箱与稀罕材料-获取判据考证.md §三：导全量 BUC 记录 → 按 guid 聚合 (state, ag)
/// → 与官方表 `f10`（默认组）对账 → 逐容器定签名）：
///   ① 主流写法（清单 176 条里 **170 条**）：开完 `state` 落 `AfterInactive(3)`，`ag` 全程不变
///      （语料里同一个箱子在 `2`＝未开·可交互 ↔ `3`＝已开 之间来回，ag 一直是同一个默认组）。
///   ② 换组写法（清单里 5 条有换组证据）：开完 `state` 落 `1`（"交互后不可交互"没写进 state），
///      真凭据是 **`ag` 从默认组（`unitId*100+1`）换成了下一组**。
///      这 5 条里 4 条是战场宝箱（已改走 boss 死亡台账），**只有 1 条必须靠 ag 认**：
///      **沙门村-井底·疯虎洞棺材**（交互单位 2010「黄风庙棺材」，官方表 f10=201001）——
///      未开 = `ag=0`（本轮回没进过这张子图）或 `state=2/ag=201001`（进了、可交互）；
///      已开 = `state=1/ag=201002`。**它永远到不了 3**（236 份语料里 3 出现 0 次）。
///      ⇒ 上一版"只认 3"会让这口棺材**开完照旧念未开**（用户 2026-10-02 实机原话）。
///      互证（同一个存档位、同一个周目、state 一动没动）：开之前 2026-10-01 17:29 那份档是 `(1,0)`，
///      开完 2026-10-02 06:41:12 那份档是 `(1,201002)`，同一时刻日志里念的是「获得灵蕴×3600」。
///      "已开组"作为**例外表**写在代码里（<see cref="DoneByAg"/>，键 = guid 末段资产名，值 = 已开组 ID），
///      跟 <see cref="ArenaBossKey"/> 一个路子：例外一条一条带证据进表；
///      **不在表里的容器一律只认 3**（保守：宁可漏报已开，也绝不虚报已开）。
///
/// 2026-10-01 订正（见 docs\宝箱与稀罕材料-获取判据考证.md）：
/// 原来用 `EnvironmentScanner.IsInteractDone` 的「1 或 3 = 已开」，那是**错的**。
/// 官方枚举名（protobufdb-all.cs）：`0 默认 / 1 交互前不可交互 / 2 交互前可交互 / 3 交互后不可交互`。
/// `1` 是 `OnSendUpdateInteractGroup` 按交互组重算时**随手写进去的默认桶**
/// （`BUS_InteractCompImpl.cs:875-885`；没活体 actor 时甚至直接写存档 proto，
/// `BIS_InteractiveObjControlSystem.cs:41-79`），玩家什么都不用做它就会出现。
/// 而 `3` 全游戏**只有一个写入点**：`BUS_InteractCompImpl.cs:825-829`，
/// 一次性交互（`ResetAction == No`）跑完那一刻。
/// 312 份存档实测：一份「第一章00开篇、什么都没做」的档里 661 条 BUC 记录中 `3` 有 0 条、`1` 有 180 条。
/// ⇒ 旧口径让这几个"从来不是 3"的箱子**从开局第一秒就报「已开」**。
///
/// 战场宝箱的特殊处理（<see cref="ArenaBossKey"/>）：那 4 个箱子的交互位根本不携带"开过"信息，
/// 「开没开」只能问「本轮回这个 boss 死了没有」——走游戏自己的**死亡单位台账**
/// `BIC_GlobalActorData.GetActorAliveState(键)`（就是游戏 `FGuardCondition_UnitsDead` 用的那个）。
///
/// ★ 这条口径**不再和右键扫描的 `EnvironmentScanner.IsInteractDone` 共用**：
/// 那个还留着「1 或 3」，因为门/拨浪鼓这类机关的"已开"确实落在 1 上（团队实机探针）。
/// 两处不一致时**以概览为准**（概览是逐条对着存档状态表算的，不是启发式）。
///
/// 状态的两个来源（先活体、后持久表），这是本功能能做"整章"的关键：
///   ① 活体：当前地图的交互物 actor 按 guid 匹配 → 读它身上的 BUC_InteractData 那两个字段
///      （与右键扫描读的是同一个 actor）；
///   ② 存档持久表：BIC_PersistentECSData.FindBUCDataByGuid(guid, levelId, out buc) —— 复活/读档时整张表都在内存里，
///      **没加载的地图也有记录**（但注意：二周目重置后只有**进过的关卡**才有记录，见下方 ④）；
///      注意必须用 FindBUCDataByGuid（只读）：FindOrAllocBUCDataByGuid 会给没记录的目标凭空建一条，
///      那是写游戏存档数据，不能干。
/// 两处都没有记录 = 从没交互过 = 未开。
///
/// ★ 周目（2026-10-01 实证）：宝箱状态是**按本轮回**的——进轮回时 `BIC_PersistentECSData.ResetOnNewGamePlus()`
/// （`BIC_PersistentECSData.cs:97-122`）把整张 BUC 表逐条筛，只留配了
/// `PersistentDataDontResetOnNewGamePlus` 的；312 份存档实测白名单**恒为 7 条**（全是 `BP_JiuSpawner_*`
/// 之类的生成器），**宝箱一条都不在**。所以"记录在 = 本周目的状态"，不需要再乘周目号。
/// </summary>
public static class ChestOverview
{
    public const string BucketChapter = "chapter";
    public const string BucketArena = "arena";
    public const string BucketSpecial = "special";

    const string FileName = "chest-overview.tsv";

    /// <summary>战场宝箱 → 它那只 boss 的场景物键（`UGuid.*`）。
    /// 这 4 个箱子的 `InteractUnitStatePersistent` **永远读 1、永远到不了 3**（312 份存档实测），
    /// 所以"开没开"只能等价成"本轮回这只 boss 死了没有"，读游戏自己的死亡单位台账
    /// `BIC_GlobalActorData.GetActorAliveState(键)`（游戏自己在 `FGuardCondition_UnitsDead` 里就是这么用的）。
    /// 键的来源：反编译状态机在成品存档里逐条核到（见 docs\宝箱与稀罕材料-获取判据考证.md）；
    /// **别凭名字猜第 5 条**，加之前先在同一份存档里核到键。
    /// 按 `Level`（子关卡名）索引，一个战场箱一个关卡。</summary>
    static readonly Dictionary<string, string> ArenaBossKey = new(StringComparer.Ordinal)
    {
        { "HFS_WoodDragon_01", "UGuid.HFS.WoodDragon" },              // 赤髯龙战场
        { "HFM_DustDragon_01", "UGuid.HFM.LiLong" },                  // 小骊龙战场
        { "LYS_Item_Jianlong", "UGuid.LYS.JianLong.Fight" },          // 青背龙战场
        { "PSD_Monster_FoShouChong", "UGuid.PSD.FSC01.foshouchong" }, // 佛手虫战场
    };

    /// <summary>「换交互组」型容器 → 它**开过以后**的 `ActionGroupIDPersistent`（"已开组"）。
    /// 这类容器开完 `state` 会落 `1`（跟"没进过这张图"长得一样），凭据只有交互组。
    /// 键 = guid 的资产名段（末段，如 `HFM_Coffin_C_1`）。依据见类注释「两种已开写法」：
    /// 语料 236 份存档的逐容器签名 + 官方交互单位表 `f10`（默认组）对账 + 用户实机开箱前后同档互证。
    /// **别凭猜加第 2 条**（口径同 <see cref="ArenaBossKey"/>）：加之前先在语料里核出"未开/已开"两组值，
    /// 并确认已开组 ≠ 默认组（`unitId*100+1`）。</summary>
    static readonly Dictionary<string, int> DoneByAg = new(StringComparer.Ordinal)
    {
        // 沙门村-井底·疯虎洞棺材（关卡 HFM_HouHu_Cave01，交互单位 2010「黄风庙棺材」，默认组 201001）：
        // 未开 = ag 0 或 (state2, ag201001)；已开 = (state1, ag201002)。236 份语料里 state 从没到过 3。
        { "HFM_Coffin_C_1", 201002 },
    };

    /// <summary>这条记录"已开"要认的交互组 ID（0 = 只认 state==3）。guid 末段是资产名。</summary>
    static int DoneAgOf(string guid)
    {
        int i = guid.LastIndexOf('-');
        var asset = i >= 0 && i + 1 < guid.Length ? guid.Substring(i + 1) : guid;
        return DoneByAg.TryGetValue(asset, out var v) ? v : 0;
    }

    /// <summary>这个子关卡是不是"战场宝箱"（钥匙 = <see cref="ArenaBossKey"/> 的键，即 tsv 的 <c>lv</c> 列）。
    /// 给"稀罕材料概览"复用（2026-10-12 实机修）：那 4 个箱子的交互状态永远读 1、到不了 3，
    /// 那边的 `SetInteractState` 只认 3 ⇒ 会一直报「未获取」，与这边的「已开」当场打架
    /// （用户实机：开箱拿到摇山爪后，材料说未获取、宝箱说已开）。
    /// 两处必须共用这一份键表，不许各写一套（键的来路见 <see cref="ArenaBossKey"/> 注释）。</summary>
    public static bool IsArenaLevel(string level) => ArenaBossKey.ContainsKey(level);

    /// <summary>战场宝箱的"开没开"判据 = 本轮回那只 boss 死了没有（死亡单位台账）。
    /// 台账读不到 → null（调用方自行决定保守口径：**不许**当成"没死"）。</summary>
    public static bool? ArenaChestDone(UObject? world, string level)
        => ArenaBossKey.TryGetValue(level, out var key) ? EnvironmentScanner.IsUnitDead(world, key) : null;

    /// <summary>非战场容器的"已开"判据 = <c>state == AfterInactive(3)</c> **或** 交互组等于该容器的"已开组"。
    /// <para><b>给"稀罕材料概览"复用</b>（2026-10-12）：那边原来只认 <c>state == 3</c>，与宝箱概览
    /// 两套口径 ⇒ 对"换交互组"型容器会漏报已开（同一份存档两个说法）。
    /// 两个换组型来源现已覆盖：战场宝箱（本类 <see cref="ArenaBossKey"/>，走 boss 台账）
    /// 与棺材那类（<see cref="DoneByAg"/>，本方法管）。</para>
    /// <para>判据本体与读状态那段（<c>e.Done = state == 3 || doneByAg</c>）**必须一致**，
    /// 别在这里另写一套。<paramref name="ag"/> = <c>ActionGroupIDPersistent</c>。</para></summary>
    public static bool InteractDone(string guid, int state, int ag)
    {
        if (state == 3) return true;
        int wantAg = DoneAgOf(guid);
        return wantAg > 0 && ag == wantAg;
    }

    /// <summary>这个 guid 是不是"换交互组"型容器（已开凭据在交互组上、不在 state 上）。
    /// 供调用方决定要不要去读 <c>ActionGroupIDPersistent</c>、以及日志要不要留痕。</summary>
    public static bool IsAgContainer(string guid) => DoneAgOf(guid) > 0;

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
            ChestEntry? added = null;
            try
            {
                added = new ChestEntry
                {
                    Chapter = int.Parse(f[0], System.Globalization.CultureInfo.InvariantCulture),
                    Bucket = f[1],
                    Level = f[2],
                    Name = f[3],
                    Guid = f[4],
                    X = float.Parse(f[5], System.Globalization.CultureInfo.InvariantCulture),
                    Y = float.Parse(f[6], System.Globalization.CultureInfo.InvariantCulture),
                    Z = float.Parse(f[7], System.Globalization.CultureInfo.InvariantCulture),
                };
            }
            catch { }
            // 第 9 列 = 这只箱子在哪张关卡图（gen-chest-maps.py 从官方 actor 摆位表生成）。
            // 两种"没有"都容得下：老格式只有 8 列、或这一格是空的（如第 4 章"佛手虫战场"那只
            // 官方表里没有记录）→ 都是 0 = 不放行坐标兜底，行为与从前一致。
            if (added != null && f.Length > 8 && f[8].Length > 0)
            {
                try { added.LevelMapId = int.Parse(f[8], System.Globalization.CultureInfo.InvariantCulture); }
                catch { }
            }
            if (added != null)
            {
                added.StaticX = added.X; added.StaticY = added.Y; added.StaticZ = added.Z;
                list.Add(added);
            }
            else bad++;
        }
        if (bad > 0) A11yLog.Warning($"[ChestOverview] {FileName} 有 {bad} 行解析失败（已跳过）");
        return list;
    }

    // 2026-09-26 清理：删掉 CountIn(chapter, bucket)——只数总数、不查开关状态，而设置菜单第 1 层
    // 念的是"已开 D/T"，走的是 Summary();全仓库零调用。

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

    /// <summary>解析一条记录：是否在这片区域、活体、开关状态、距离方位、游戏自己的名字。
    /// 玩家位置读不到时也能给出状态。<paramref name="curMapId"/> = 当前所在关卡图号
    /// （判"坐标兜底能不能用"用，见 <see cref="ChestEntry.CoordsUsable"/>）。</summary>
    static void Resolve(ChestEntry e, FVector? playerPos, int curMapId)
    {
        e.Actor = null;
        e.ObjName = "";
        e.SameMap = false;
        // 坐标兜底放行条件：清单里有这只箱子的图号，且**就是我现在所在的图**（判不出当前图 → 不放行）
        e.CoordsUsable = e.LevelMapId > 0 && curMapId > 0 && e.LevelMapId == curMapId;
        e.Distance = -1;
        e.Azimuth = 0;
        e.HasRecord = false;

        int? state = null;
        int ag = 0;              // ActionGroupIDPersistent：少数容器（棺材那类）靠它认"开过"，见类注释
        UObject? world = null;   // 出了 try 还要用（战场宝箱问 boss 死亡台账）
        try
        {
            // ① 本区域活体（与右键扫描同源：同一个 actor、同一个字段）
            EnsureLiveIndex(force: false);
            if (_liveByGuid != null && _liveByGuid.TryGetValue(e.Guid, out var a) && a != null && !a.IsDestroyed)
            {
                e.Actor = a;
                e.SameMap = true;
                var d = BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(a);
                if (d != null)
                {
                    state = (int)d.InteractUnitStatePersistent;
                    ag = d.ActionGroupIDPersistent;
                    e.ObjName = SafeObjectName(d);
                }
            }

            world = WkUtils.GetWorld();
            if (world == null)
            {
                // 没有 world：活体那条路已经查完了，坐标兜底不受影响（清单坐标是静态的）
                FinishCoords(e, playerPos);
                e.HasRecord = state != null; e.Done = state == 3; return;
            }

            // ② 兜底找活体（世界枚举里没有：可能没挂 BUS_GuidComp，走游戏自己的 guid→actor 表）
            if (e.Actor == null)
            {
                var a2 = BGU_DataUtil.GetActorByGuid(world, e.Guid);
                if (a2 != null && !a2.IsDestroyed)
                {
                    e.Actor = a2;
                    e.SameMap = true;
                    var d2 = BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(a2);
                    if (d2 != null)
                    {
                        state = (int)d2.InteractUnitStatePersistent;
                        ag = d2.ActionGroupIDPersistent;
                        e.ObjName = SafeObjectName(d2);
                    }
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
                    ag = buc.BUCInteractData.ActionGroupIDPersistent;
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

        // 判据 = (`InteractUnitStatePersistent`, `ActionGroupIDPersistent`) 这一对儿，见类注释「两种已开写法」：
        //   ① 绝大多数容器（清单里 170/176）开完 state 落 `AfterInactive(3)` → 认 3；
        //   ② 少数容器（棺材那类）开完是**换交互组 + state 落 1**，永远到不了 3 → 认"已开组"。
        // 没有记录 = 从没交互过 = 未开（口径：1 是"此刻这个交互组不可交互"的默认桶，单独一个 1 不算开）。
        int wantAg = DoneAgOf(e.Guid);   // 0 = 这个容器不走换组机制，只认 state==3
        bool doneByAg = wantAg > 0 && ag == wantAg;
        e.HasRecord = state != null;
        e.Done = state == 3 || doneByAg;
        if (wantAg > 0)   // 走换组机制的容器逐条留痕（这类容器的 state 长得跟"没开"一样，必须能复盘）
            A11yLog.Info($"[ChestOverview] 交互组判据: {e.Name} state={(state.HasValue ? state.Value.ToString() : "无记录")}"
                         + $" ag={ag} 已开组={wantAg} → {(e.Done ? "已开" : "未开")}");

        // 战场宝箱：交互位不携带"开过"信息（永远是 1），改成问「本轮回这只 boss 死了没有」。
        // 台账读不到时保留上面按 3 算的结果（宁可保守报未开，也不虚报已开）。
        if (e.Bucket == BucketArena && ArenaBossKey.TryGetValue(e.Level, out var bossKey))
        {
            bool? dead = EnvironmentScanner.IsUnitDead(world, bossKey);
            if (dead.HasValue)
            {
                e.Done = dead.Value;
                e.HasRecord = true;
                A11yLog.Info($"[ChestOverview] 战场宝箱按 boss 死亡台账判定: {e.Name} "
                             + $"boss={bossKey} → {(dead.Value ? "已击败(箱可拿)" : "未击败")}");
            }
        }

        // 距离方位：活体优先（精确）；活体不在才用清单坐标，且**只在本图时用**（估算）。
        // 2026-09-25 踩坑：早先"有坐标就算"把别的子关卡的箱子算成"就在 4 米外"，把人指向空地
        // （见 SameMap 注释）——现在的闸门是"清单里的图号 == 当前图号"，不是"有坐标"。
        FinishCoords(e, playerPos);
    }

    /// <summary>定下这一条最终用的坐标，并算距离方位。
    /// <para>口径：① 有活体 → 用活体实时坐标（精确，也是清单坐标的互证）；
    /// ② 没活体但 <see cref="ChestEntry.CoordsUsable"/> → 用清单坐标（**估算**：这只箱子所在的
    /// 子关卡这会儿没加载，坐标是官方摆位表里的静态值）；③ 都不行 → 不填坐标、不算距离（Distance=-1）。</para>
    /// <para>跨图的坐标**一个字都不念**：那些关卡的空间坐标与本图重叠，算出来就是把人往空地指。</para></summary>
    static void FinishCoords(ChestEntry e, FVector? playerPos)
    {
        if (e.Actor != null)
        {
            try
            {
                var p = e.Actor.GetActorLocation();
                e.X = p.X; e.Y = p.Y; e.Z = p.Z;   // 活体坐标优先（比清单里的静态坐标新）
                CheckCoordDrift(e);
            }
            catch { e.Actor = null; e.SameMap = false; }   // 取不到位置就别当活体（否则导航会指向 0,0,0）
        }
        else if (e.CoordsUsable)
        {
            e.X = e.StaticX; e.Y = e.StaticY; e.Z = e.StaticZ;   // 估算：清单坐标
        }

        // 距离方位：本图（精确或估算）才算
        if (playerPos == null || !(e.SameMap || e.CoordsUsable)) return;
        try
        {
            double dx = e.X - playerPos.Value.X, dy = e.Y - playerPos.Value.Y;
            e.Distance = Math.Sqrt(dx * dx + dy * dy) / 100.0;
            e.Azimuth = EnvironmentScanner.RecalcAzimuth(new FVector(e.X, e.Y, e.Z));
        }
        catch { }
    }

    /// <summary>误差巡检（2026-10-09）：活体在时以活体为准，顺手对一下清单坐标的账（同一只箱子只记一次，
    /// 免得菜单每翻一项刷一行）。水平偏差 &gt;30 米 = 清单里的坐标配错了箱子，或游戏改过摆位，
    /// 那就该重新生成 chest-overview.tsv；1~30 米属正常（清单记的是 actor 原点，活体会被开箱动画/传送挪动）。</summary>
    static readonly HashSet<string> _driftLogged = new(StringComparer.Ordinal);

    static void CheckCoordDrift(ChestEntry e)
    {
        try
        {
            double dx = e.X - e.StaticX, dy = e.Y - e.StaticY;
            double h = Math.Sqrt(dx * dx + dy * dy) / 100.0;
            if (h <= 30.0 || !_driftLogged.Add(e.Guid)) return;
            A11yLog.Warning($"[ChestOverview] 清单坐标与实测不符: {e.Name} 实测({e.X:F0},{e.Y:F0},{e.Z:F0})"
                            + $" 清单({e.StaticX:F0},{e.StaticY:F0},{e.StaticZ:F0}) 水平差{h:F0}米"
                            + " → 请重新生成 chest-overview.tsv");
        }
        catch { }
    }

    /// <summary>活体身上游戏自己的名字（与右键扫描同一个字段、同一套解析）。空串 = 拿不到，
    /// 调用方回退区域名。开发占位名（"××测试"）与土地庙（"复活点"）不要——前者没法认，
    /// 后者本来就不该出现在这个清单里（判据同 EnvironmentScanner.ResolveInteractName）。</summary>
    static string SafeObjectName(BUC_InteractData d)
    {
        try
        {
            if (d.InteractiveUnitCommDesc == null) return "";
            // 显式 null 判断（net472 的 string.IsNullOrEmpty 没有 NotNullWhen 标注，
            // 用它会留一条 CS8602 可空警告——这个仓库的口径是"新增代码零警告"）
            var n = B1WidgetResolvers.ResolveFText(d.InteractiveUnitCommDesc.Name);
            if (n == null || n.Length == 0) return "";
            if (n == "复活点") return "";
            if (n.Contains("测试")) return "";
            return n;
        }
        catch { return ""; }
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
        int curMap = MapBoundsProvider.CurrentMapId();   // 当前图（判坐标兜底能不能用、也是日志里对账的关键数）
        foreach (var e in list) Resolve(e, playerPos, curMap);
        list.Sort(CompareEntries);

        int done = 0, here = 0, noRec = 0, est = 0;
        foreach (var e in list)
        {
            if (e.Done) done++;
            if (e.SameMap) here++;
            else if (e.CoordsUsable) est++;
            if (!e.HasRecord) noRec++;
        }
        A11yLog.Info($"[ChestOverview] 第{chapter}章 {BucketName(bucket)}: 共{list.Count} 已开{done} 未开{list.Count - done}"
                     + $" 本区域{here} 坐标兜底{est} 当前图[{curMap}] 无记录{noRec}");
        // 唯一需要盯的失败模式：两条路都读不到 → 整章会全报"未开"（会让盲人白跑一趟）。
        // 出现这行就说明持久表接口没读到，得回头看日志里"本图交互物索引"那行的数字。
        if (noRec == list.Count && list.Count > 0)
            A11yLog.Warning($"[ChestOverview] 第{chapter}章 {BucketName(bucket)}: {list.Count} 个**一条记录都没读到**"
                            + "（活体与存档持久表两条路都空）→ 本次概览会全部报未开，请把日志发回来");
        // 本区域一个都没有：多半是刚进一张子图，别让人以为功能坏了（能兜底的会逐条念"约X米（估算）"）
        if (here == 0 && list.Count > 0)
            A11yLog.Info($"[ChestOverview] 第{chapter}章 {BucketName(bucket)}: 这片区域里一个都没有"
                         + $"（子关卡没加载 / 都在其它区域），其中{est}个可按坐标兜底带路");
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
            int curMap = MapBoundsProvider.CurrentMapId();   // 与 BuildResolved 同一口径（只是这里不强制重枚举）
            foreach (var e in All)
            {
                if (e.Chapter != chapter || e.Bucket != bucket) continue;
                Resolve(e, playerPos, curMap);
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

    /// <summary>未开在前 → 能带路的在前（枚举到活体的精确口径 + 坐标兜底的估算口径都算，两者都近→远）
    /// → 名字/关卡/guid 兜底（保证顺序稳定可预期）。</summary>
    static int CompareEntries(ChestEntry a, ChestEntry b)
    {
        if (a.Done != b.Done) return a.Done ? 1 : -1;
        if (a.ReferenceUsable != b.ReferenceUsable) return a.ReferenceUsable ? -1 : 1;
        if (a.ReferenceUsable && b.ReferenceUsable)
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

    /// <summary>念这一条在清单里的名字：有活体就用游戏自己的名字（和右键扫描念的一字不差，
    /// 玩家才能对上号），后面跟区域名帮助区分同名物件（隐·旧观音禅院里有两个都叫「棺材01」，
    /// 一个开了一个没开——2026-09-25 用户实机就是被这个绕住的）；拿不到名字就只念区域名。</summary>
    public static string DisplayName(ChestEntry e)
        => string.IsNullOrEmpty(e.ObjName) ? e.Name : $"{e.ObjName}（{e.Name}）";

    /// <summary>列表里一条的播报（三种口径）：
    ///   在这片区域（精确）：「第X个，共Y个，棺材01（隐·旧观音禅院），后方，4米，未开」
    ///   坐标兜底（估算，2026-10-09）：「第X个，共Y个，黑风山·见谛峰，右前，约143米（估算），未开」
    ///   去不了：「第X个，共Y个，隐·旧观音禅院，不在这片区域，未开」
    /// **去不了的不念方位距离**——那坐标是子关卡里的静态值，跨子关卡不可比，念出来就是把人往空地指
    /// （2026-09-25 实机踩坑）。坐标兜底那条只在本图内用（见 <see cref="ChestEntry.CoordsUsable"/>），
    /// 所以"约X米（估算）"一定是在**同一张图的空间里**，可以照着走。</summary>
    public static string ItemText(ChestEntry e, int index, int total)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append("第").Append(index + 1).Append("个，共").Append(total).Append("个，").Append(DisplayName(e));
        if (e.SameMap && e.Distance >= 0)
        {
            sb.Append('，').Append(EnvironmentScanner.AzimuthToWord(e.Azimuth));
            int m = (int)Math.Round(e.Distance);
            if (m > 0) sb.Append('，').Append(m).Append('米');
            else sb.Append('，').Append("就在脚下");
        }
        else if (e.EstimatedRef)
        {
            if (e.Distance >= 0)
            {
                sb.Append('，').Append(EnvironmentScanner.AzimuthToWord(e.Azimuth));
                int m = (int)Math.Round(e.Distance);
                if (m > 0) sb.Append('，').Append("约").Append(m).Append("米（估算）");
                else sb.Append('，').Append("就在脚下（估算）");
            }
            else sb.Append('，').Append("就在这片区域（估算）");
        }
        else
        {
            sb.Append('，').Append("不在这片区域");
        }
        sb.Append('，').Append(e.Done ? "已开" : "未开");
        return sb.ToString();
    }

    /// <summary>进列表时的摘要：「共Y个，已开D个，未开N个」，能带路的话再接两笔：
    /// 「其中H个在这片区域」/「另有E个可按坐标估算带路」。
    /// **一条都去不了时不播报这件事**（2026-09-25 用户要求）——那是句废话：
    /// 每条自己会念「不在这片区域」，摘要再补一句只是多占耳朵。空列表时给"为什么进不去"。</summary>
    public static string Header(int chapter, string bucket, List<ChestEntry> list)
    {
        if (list.Count == 0)
            return chapter <= 0 ? "不知道现在在第几章" : $"这一回没有{BucketName(bucket)}";
        int done = 0, here = 0, est = 0;
        foreach (var e in list)
        {
            if (e.Done) done++;
            if (e.SameMap) here++;
            else if (e.EstimatedRef) est++;
        }
        var s = $"共{list.Count}个，已开{done}个，未开{list.Count - done}个";
        if (here > 0) s += $"，其中{here}个在这片区域";
        if (est > 0) s += $"，另有{est}个可按坐标估算带路";
        return s;
    }

    // ── 导航 / 传送（走 NavMenu 的交互锁那一套，与右键锁定同源）────

    /// <summary>导航到这条宝箱：锁定交互槽并开始跟随。不在这片区域 → 已播报原因并返回 false。</summary>
    public static bool TryNavigate(ChestEntry e)
    {
        if (!Usable(e, "导航")) return false;
        return NavMenu.TryLockInteractPoint(NavName(e), e.X, e.Y, e.Z, e.Actor);
    }

    /// <summary>传送到这条宝箱：去得了才传（跨图没有关卡加载，坐标瞬移会把人丢到本图的对应坐标上）。
    /// 坐标兜底（估算）时目标没有活体，但**图号已经核对过是同图**，所以把坐标标成可信交给
    /// <see cref="NavMenu.TryTeleportInteractPoint"/>——不然它认不出"黑风山·见谛峰"这种点名，
    /// 会退回老边界框逻辑乱判（同 <see cref="MeditationOverview.TryTeleport"/> 那条注释）。</summary>
    public static bool TryTeleport(ChestEntry e)
    {
        if (!Usable(e, "传送")) return false;
        return NavMenu.TryTeleportInteractPoint(NavName(e), e.X, e.Y, e.Z, e.Actor,
                                                trustedCoords: e.Actor == null && e.CoordsUsable);
    }

    /// <summary>导航/传送时念的名字：已开的补一句，免得对着开过的箱子还带路。</summary>
    static string NavName(ChestEntry e) => e.Done ? DisplayName(e) + "（已开过）" : DisplayName(e);

    /// <summary>能不能去：① 这片区域里枚举到了活体（精确口径，<see cref="ChestEntry.SameMap"/>）；
    /// ② 或者清单里有它的图号、且**就是我现在所在的图**（估算口径，<see cref="ChestEntry.CoordsUsable"/>）。
    /// 都不行就给一句能让人接下去的话：先到那片区域（剧情站点/土地庙传送），到了再打开概览就能带路。
    /// 这里不重复调 MapBoundsProvider：图号是进列表时判的，而且那个函数对子关卡重叠的关卡
    /// （隐·旧观音禅院）本来就判不准——它会把主寺的箱子判成同图。</summary>
    static bool Usable(ChestEntry e, string action)
    {
        if (e.SameMap) return true;
        if (e.CoordsUsable)
        {
            A11yLog.Info($"[ChestOverview] {action}走坐标兜底（估算）: {e.Name} 图[{e.Level}]"
                         + $" 清单图[{e.LevelMapId}] @({e.X:F0},{e.Y:F0},{e.Z:F0})");
            return true;
        }
        A11yLog.Info($"[ChestOverview] {action}跳过（不在这片区域）: {e.Name} 图[{e.Level}]"
                     + $" 清单图[{e.LevelMapId}] 当前图[{MapBoundsProvider.CurrentMapId()}]");
        // 顺手把"怎么才能去"教一遍：先到那片区域（剧情站点/土地庙传送），到了再打开概览，它就成了能带路的本区域目标
        A11yTolk.Speak($"它在{e.Name}，不在这片区域；先过去，到了再打开概览就能带路",
                       interrupt: true, bypassSuppress: true);
        return false;
    }
}
