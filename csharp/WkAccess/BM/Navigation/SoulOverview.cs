using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Navigation;

/// <summary>一条精魄记录（soul-overview.tsv 的一行）+ 运行时状态。</summary>
public sealed class SoulEntry
{
    /// <summary>精魄物品 ID（`ItemDesc` / `SoulSkillDesc` 的 80xx 根 id，也是背包精魄列表里那个 id）。</summary>
    public int SoulId;
    /// <summary>第几回（1..6）。</summary>
    public int Chapter;
    /// <summary>精魄名（= 掉落它的头目名，离线从 `ItemDesc.Name` 抄进来）。</summary>
    public string Name = "";
    /// <summary>属于哪张关卡图（10/20/30/40/50/70/80，与 <see cref="MapBoundsProvider.CurrentMapId"/> 同一套编号）。</summary>
    public int MapId;
    /// <summary>掉落变体（那一只，不是型号）的世界坐标 —— 导航/传送用的就是它。</summary>
    public float X, Y, Z;
    /// <summary>菜单里念的锚点名（同图最近的土地庙，如"浮屠界-安身寺"）。
    /// 条目念成「××附近」，让玩家自己走到那一带，再按导航/传送。</summary>
    public string Anchor = "";
    /// <summary>锚点到这一只的直线距离（米）；-1 = 不念（坐标不在土地庙那套坐标系里，如疯虎的井底）。</summary>
    public int AnchorDist = -1;
    /// <summary>允不允许「传送」。0 = 只给「导航」（坐标与土地庙不同坐标系的那几个，
    /// 传送会把人物扔到世界另一角，见 tsv 生成脚本里的 MANUAL）。</summary>
    public bool TeleportAllowed = true;

    // ── 运行时（每次 BuildResolved / Summary 覆盖）──
    /// <summary>背包里已经有这个精魄（含 1~4 级：判据见 <see cref="SoulOverview"/> 类注释）。</summary>
    public bool Done;
    /// <summary>状态读到了吗。false = 背包/角色没就绪（菜单念「状态未知」，**不许**当成"没拿"）。</summary>
    public bool Known;
    /// <summary>这一只在不在当前这张关卡图里（判据只有一条：图号相同）。</summary>
    public bool Here;
    /// <summary>水平距离（米）；-1 = 不同图 / 算不出。</summary>
    public double Distance = -1;
    /// <summary>方位角（0 = 正前，顺时针）。</summary>
    public double Azimuth;
}

/// <summary>
/// 本章精魄概览：「这一回还有哪几个精魄没拿到、那一只在哪」。
///
/// 数据 = 随 mod 打包的 soul-overview.tsv（10 列、54 行，一精魄一行；离线对账出来的清单）。
/// 清单口径见 docs\精魄概览-调研与实施-20261105.md：
///   · 精魄物品ID(80xx) ← `SoulSkillDesc` ← `SoulSkillDropDesc`（54 条，一条一个精魄）；
///   · 掉落绑在**具体变体**（6 位单位 ID）上，不是"单位型号"——按型号抓会把普通小怪算进来
///     （隼居士：全图 8 只白头翁，只有 ExtendId=303002 那一只掉精魄）；
///   · 坐标 = 摆位表 `GMMapStaticDataLocal.json` 里 **ExtendId == 掉落变体** 的那一条，
///     54 个精魄 54 条坐标，一条一个（第二处摆位当年并进了备注，这里只用主坐标）。
///
/// 状态判据（2026-11-05 用户口径「可以用背包来参考当前的获取进度」）：**只认背包**。
/// 游戏自己的判据是 `CommB1.PlayerBag.IsOwnSoulSkillTree`（`PlayerBag.cs:1042`，按
/// `GetSoulSkillRootId` 比整棵树，1~4 级都算有），但那个方法挂在 `PlayerBag` 上、我们拿不到；
/// 这里读**同一份数据** `GSG.GamePlayer.Bag.SoulSkillList`（`DSRoleBag`，与酒/酒食同一入口）
/// 自己比根 id，见 <see cref="OwnedRoots"/>。精魄是**永久收集**（拿到就一直在，进轮回不清空，
/// 与酒同性质），所以不存在"材料那样被消耗掉、仪表往回跳"的问题。
/// 读不到背包（角色还没就绪）→ 状态未知，**不许**猜。
/// <para><b>不做「已击败未收取（拾遗）」这个状态</b>：土地庙拾遗页已经有
/// <c>BM/UI/SoulCollectAnnouncer.cs</c> 逐格朗读（2026-08-13 就做完了），概览再报一遍纯属重复。
/// 概览独有的价值是"这一回我**根本没打**的几个"——拾遗页只列"已经打死却没吸"的那些。</para>
///
/// 导航/传送走「静态坐标」（同 `RareMaterialOverview` 的酒行，`StaticCoordsOnly`）：
/// 精魄是头目，多数时候场上没有活体可枚举，只能按表坐标带路；锁定 actor 传 null。
/// 「传送」的准入 = <see cref="SoulEntry.TeleportAllowed"/> 且图号 == 当前图（跨图瞬移没有关卡加载，
/// 会把人丢到本图的同名坐标上）。
/// </summary>
public static class SoulOverview
{
    const string FileName = "soul-overview.tsv";

    // 固定列数（改列号 = 全部错位）
    const int ColumnCount = 10;
    static List<SoulEntry>? _all;
    static bool _loadFailed;
    static bool _warnedBag;
    static string _lastBagSig = "";

    /// <summary>清单（懒加载，失败返回空表；只读，调用方不要改）。</summary>
    public static List<SoulEntry> All
    {
        get
        {
            if (_all != null) return _all;
            if (_loadFailed) return _all ?? new List<SoulEntry>();
            try
            {
                _all = Load();
                A11yLog.Info($"[SoulOverview] {FileName} 加载完成: {_all.Count} 个精魄");
            }
            catch (Exception ex)
            {
                _loadFailed = true;   // 打包自带的静态清单，缺了就是装错了，不再重试
                A11yLog.Error($"[SoulOverview] {FileName} 加载失败: {ex.Message}");
                _all = new List<SoulEntry>();
            }
            return _all;
        }
    }

    static List<SoulEntry> Load()
    {
        var list = new List<SoulEntry>();
        var modDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName);
        var path = Path.Combine(modDir, FileName);
        if (!File.Exists(path))
        {
            A11yLog.Error($"[SoulOverview] {FileName} 不存在: {path}");
            return list;
        }

        var lines = File.ReadAllLines(path, System.Text.Encoding.UTF8);
        bool header = true;
        int bad = 0;
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        foreach (var raw in lines)
        {
            // 第一行是表头；顺带吃掉可能的 BOM
            var line = header ? raw.TrimStart('\uFEFF') : raw;
            if (header) { header = false; continue; }
            if (string.IsNullOrWhiteSpace(line)) continue;
            var f = line.Split('\t');
            if (f.Length < ColumnCount) { bad++; continue; }
            try
            {
                list.Add(new SoulEntry
                {
                    SoulId = int.Parse(f[0], culture),
                    Chapter = int.Parse(f[1], culture),
                    Name = f[2],
                    MapId = int.Parse(f[3], culture),
                    X = float.Parse(f[4], culture),
                    Y = float.Parse(f[5], culture),
                    Z = float.Parse(f[6], culture),
                    Anchor = f[7],
                    AnchorDist = string.IsNullOrWhiteSpace(f[8]) ? -1 : int.Parse(f[8], culture),
                    TeleportAllowed = string.IsNullOrWhiteSpace(f[9]) || f[9].Trim() != "0",
                });
            }
            catch { bad++; }
        }
        if (bad > 0) A11yLog.Warning($"[SoulOverview] {FileName} 有 {bad} 行解析失败（已跳过）");
        return list;
    }

    // ── 状态 ────────────────────────────────────────────────────

    // 精魄 id → 树的根 id（`GameDBRuntime.GetSoulSkillRootId`；拿到 81xx/82xx 这些升级级时折回 80xx）。
    // 缓存：菜单里翻一格就会问一次，重算没意义（这张表是静态的）。
    static Dictionary<int, int>? _rootOf;

    static int RootOf(int soulId)
    {
        if (soulId <= 0) return 0;
        _rootOf ??= new Dictionary<int, int>();
        if (_rootOf.TryGetValue(soulId, out int cached)) return cached;
        int root = soulId;
        try { root = GameDBRuntime.GetSoulSkillRootId(soulId); } catch { root = soulId; }
        if (root <= 0) root = soulId;
        _rootOf[soulId] = root;
        return root;
    }

    /// <summary>背包里已拥有的精魄树根 id 集合。
    /// 与游戏自己那个判据等价（`CommB1\PlayerBag.cs:1042` `IsOwnSoulSkillTree`）：
    /// 遍历 <c>DSRoleBag.SoulSkillList</c>，把每条的 id 折成根 id 再比 —— `PlayerBag` 里那个方法
    /// 挂在 `CommB1.PlayerBag` 上（我们拿不到那个对象），但**数据是同一份**
    /// （`GSG.GamePlayer.Bag` = `DSRoleBag`，见 <c>RareMaterialOverview.ResolveWineBag</c> 同样读 `Bag`）。
    /// <para>返回 null = 背包/角色还没就绪（菜单念「状态未知」，**不猜**）；返回空集合 = 读到了、
    /// 一个精魄都没有（确定未获取）——这两种情况必须分开。</para></summary>
    static HashSet<int>? OwnedRoots()
    {
        try
        {
            var bag = GSG.GamePlayer?.Bag;
            if (bag == null) return null;
            var list = bag.SoulSkillList.Protobuf;   // RepeatedField<RoleSoulSkill>：只读遍历，不建 UI 镜像
            if (list == null) return null;
            var set = new HashSet<int>();
            var ids = new List<int>();
            for (int i = 0; i < list.Count; i++)
            {
                var s = list[i];
                if (s == null || s.SoulSkillId <= 0) continue;
                set.Add(RootOf(s.SoulSkillId));
                ids.Add(s.SoulSkillId);
            }
            // 日志只在这个名单**变了**的时候打一行：菜单里翻一条就会问一次背包，
            // 每次都快照一遍会把日志刷满（本仓的日志口径是"变化才记"）。
            string sig = string.Join(",", ids);
            if (sig != _lastBagSig)
            {
                _lastBagSig = sig;
                A11yLog.Info($"[SoulOverview] 背包精魄 {set.Count} 树（原始 id: {sig}）");
            }
            return set;
        }
        catch (Exception ex)
        {
            if (!_warnedBag)
            {
                _warnedBag = true;   // 只记一次，别刷屏
                A11yLog.Error($"[SoulOverview] 背包精魄读取异常（后续同类只记一次）: {ex.Message}");
            }
            return null;
        }
    }

    static void ResolveStatus(SoulEntry e, HashSet<int>? owned)
    {
        if (owned == null) { e.Known = false; e.Done = false; return; }
        e.Known = true;
        e.Done = owned.Contains(RootOf(e.SoulId));
    }

    static FVector? PlayerPos()
    {
        try
        {
            var pawn = WkUtils.GetControlledPawn();
            if (pawn != null && !pawn.IsDestroyed) return pawn.GetActorLocation();
        }
        catch { }
        return null;
    }

    /// <summary>解析一只：状态、在不在本图、方位距离。</summary>
    static void Resolve(SoulEntry e, FVector? playerPos, HashSet<int>? owned)
    {
        ResolveStatus(e, owned);

        e.Here = false;
        e.Distance = -1;
        e.Azimuth = 0;
        int cur = 0;
        try { cur = MapBoundsProvider.CurrentMapId(); } catch { cur = 0; }
        e.Here = cur > 0 && cur == e.MapId;

        if (e.Here && playerPos != null)
        {
            try
            {
                double dx = e.X - playerPos.Value.X, dy = e.Y - playerPos.Value.Y;
                e.Distance = Math.Sqrt(dx * dx + dy * dy) / 100.0;
                e.Azimuth = EnvironmentScanner.RecalcAzimuth(new FVector(e.X, e.Y, e.Z));
            }
            catch { }
        }
    }

    // ── 菜单第 1 层：这一回的进度 ────────────────────────────────

    /// <summary>这一回的精魄进度：共几个 / 已获取几个 / 还差几个（未知单独报）。</summary>
    public static (int Done, int Total, int Unknown) Summary(int chapter)
    {
        int total = 0, done = 0, unknown = 0;
        try
        {
            if (chapter <= 0) return (0, 0, 0);
            var owned = OwnedRoots();     // 一趟读一次背包，别在 54 只身上各读一遍
            foreach (var e in All)
            {
                if (e.Chapter != chapter) continue;
                ResolveStatus(e, owned);
                total++;
                if (e.Done) done++;
                if (!e.Known) unknown++;
            }
        }
        catch (Exception ex) { A11yLog.Warning($"[SoulOverview] 统计异常: {ex.Message}"); }
        return (done, total, unknown);
    }

    /// <summary>第 2 层：这一回的精魄列表，解析好状态/距离并排好序
    /// （未获取在前 → 本图在前 → 近的在前 → 清单顺序兜底）。
    /// 每次调用都重新解析（菜单每次进列表调一次，距离是进列表那一刻的实况）。</summary>
    public static List<SoulEntry> BuildResolved(int chapter)
    {
        var list = new List<SoulEntry>();
        if (chapter <= 0) return list;
        foreach (var e in All) if (e.Chapter == chapter) list.Add(e);
        if (list.Count == 0) return list;

        FVector? playerPos = PlayerPos();
        var owned = OwnedRoots();
        foreach (var e in list) Resolve(e, playerPos, owned);
        list.Sort(Compare);

        int done = 0, here = 0, unknown = 0;
        foreach (var e in list) { if (e.Done) done++; if (e.Here) here++; if (!e.Known) unknown++; }
        A11yLog.Info($"[SoulOverview] 第{chapter}回: 共{list.Count}个 已获取{done} 本区域{here} 状态未知{unknown}");
        if (unknown == list.Count)
            A11yLog.Warning($"[SoulOverview] 第{chapter}回: {list.Count} 个**背包一个都没读到** → 本次概览会全部报状态未知，请把日志发回来");
        return list;
    }

    /// <summary>未获取在前 → 本图在前（近→远）→ 清单顺序（soulid 升序，保证顺序稳定可预期）。</summary>
    static int Compare(SoulEntry a, SoulEntry b)
    {
        if (a.Done != b.Done) return a.Done ? 1 : -1;
        if (a.Here != b.Here) return a.Here ? -1 : 1;
        if (a.Here && b.Here)
        {
            int c = a.Distance.CompareTo(b.Distance);
            if (c != 0) return c;
        }
        return a.SoulId.CompareTo(b.SoulId);
    }

    // ── 播报文本 ────────────────────────────────────────────────

    /// <summary>列表里一个精魄的播报：
    ///   未获取、在本图：「第1个，共14个，隼居士，浮屠界-安身寺附近，前方，275米，未获取」
    ///   未获取、不在这片：「第1个，共14个，幽魂，苍狼林-林外附近，不在这片区域，未获取」
    ///   已获取：「第9个，共14个，幽魂，已获取」（**不念地点/距离**——没东西可去了）
    ///   读不到背包：「…，状态未知」
    /// **不念原始坐标数字**（26203,-10746,-13448 这种念出来没法用），坐标只喂导航/传送；
    /// 地点由锚点（同图最近的土地庙）负责，方位距离现算。
    /// **不念"怎么打/要什么前置"**（2026-11-05 用户口径：玩家自己会去查攻略，别塞冗余备注）。</summary>
    public static string ItemText(SoulEntry e, int index, int total)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append("第").Append(index + 1).Append("个，共").Append(total).Append("个，").Append(e.Name);
        if (e.Known && e.Done)
        {
            sb.Append("，已获取");
            return sb.ToString();     // 拿到了就不说地点，与稀罕材料/宝箱口径一致
        }
        if (!string.IsNullOrEmpty(e.Anchor)) sb.Append('，').Append(e.Anchor).Append("附近");
        if (e.Here && e.Distance >= 0)
        {
            sb.Append('，').Append(EnvironmentScanner.AzimuthToWord(e.Azimuth));
            int m = (int)Math.Round(e.Distance);
            sb.Append('，').Append(m > 0 ? m + "米" : "就在脚下");
        }
        else
        {
            sb.Append("，不在这片区域");
        }
        sb.Append('，').Append(e.Known ? "未获取" : "状态未知");
        return sb.ToString();
    }

    /// <summary>进列表时的摘要：「共14个，已获取3个，还差11个」（状态未知单独报，不并进"还差"）。</summary>
    public static string Header(int chapter, List<SoulEntry> list)
    {
        if (list.Count == 0)
            return chapter <= 0 ? "不知道现在在第几回" : "这一回没有精魄";
        int done = 0, unknown = 0, here = 0;
        foreach (var e in list) { if (e.Done) done++; if (!e.Known) unknown++; if (e.Here) here++; }
        var text = $"共{list.Count}个，已获取{done}个";
        int rest = list.Count - done - unknown;
        if (rest > 0) text += $"，还差{rest}个";
        if (unknown > 0) text += $"，{unknown}个状态未知";
        if (here > 0) text += $"，其中{here}个在这片区域";
        return text;
    }

    // ── 导航 / 传送（走 NavMenu 的交互锁那一套）────────────────────

    /// <summary>导航到这一只：按**静态坐标**锁定并开始跟随（actor 传 null——头目通常不在场上，
    /// 带活体会被「开箱/拾取自动解锁」巡检误判，与酒行同一个坑）。</summary>
    public static bool TryNavigate(SoulEntry e)
    {
        if (!Usable(e, "导航")) return false;
        return NavMenu.TryLockInteractPoint(NavName(e), e.X, e.Y, e.Z, null);
    }

    /// <summary>传送到这一只：同图才传（跨图没有关卡加载，坐标瞬移会把人丢到本图的同名坐标上）。
    /// 坐标与土地庙不同坐标系的那几个（tsv 里 teleport=0）不给传送——那一传就扔到世界另一角。</summary>
    public static bool TryTeleport(SoulEntry e)
    {
        if (!e.TeleportAllowed)
        {
            A11yLog.Info($"[SoulOverview] 传送跳过（这一只的坐标不在土地庙坐标系里，只给导航）: {e.Name}");
            A11yTolk.Speak($"{e.Name}这一只别直接传送，用导航过去", interrupt: true, bypassSuppress: true);
            return false;
        }
        if (!Usable(e, "传送")) return false;
        // trustedCoords: 同图这一条我们自己已经按图号核过了（见 Resolve），别让 NavMenu 再按点名猜
        return NavMenu.TryTeleportInteractPoint(NavName(e), e.X, e.Y, e.Z, null, trustedCoords: true);
    }

    static string NavName(SoulEntry e) => e.Done ? e.Name + "（已获取）" : e.Name;

    /// <summary>能不能去：已获取的直接拦下（没东西可去，说"先过去"等于把人往外指）；
    /// 不同图的给一句能接下去的话「不在这一片，先去××附近」。**绝不猜**——图号相同才算同图。</summary>
    static bool Usable(SoulEntry e, string action)
    {
        if (e.Known && e.Done)
        {
            A11yLog.Info($"[SoulOverview] {action}跳过（已获取）: {e.Name} soul={e.SoulId}");
            A11yTolk.Speak($"{e.Name}已经拿到了", interrupt: true, bypassSuppress: true);
            return false;
        }
        if (e.Here) return true;
        A11yLog.Info($"[SoulOverview] {action}跳过（不在这片区域）: {e.Name} 图{e.MapId}");
        A11yTolk.Speak($"不在这一片，先去{e.Anchor}附近", interrupt: true, bypassSuppress: true);
        return false;
    }
}
