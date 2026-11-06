using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Navigation;

/// <summary>一条珍玩记录（zhenwan-overview.tsv 的一行）+ 运行时状态。</summary>
public sealed class ZhenwanEntry
{
    /// <summary>珍玩物品 ID（`ItemDesc` 的 160xx，也是背包 `ItemList` 里那个 id）。</summary>
    public int ItemId;
    /// <summary>第几回（1..6）。</summary>
    public int Chapter;
    /// <summary>珍玩名（离线从 `ItemDesc.f2` 抄进来）。</summary>
    public string Name = "";
    /// <summary>获取方式类别：`boss`/`chest`/`shop` = 可导航；`farm`/`cond`/`rush`/`dlc` = 只给一句提示
    /// （判据见 <see cref="ZhenwanOverview.Navigable"/>）。</summary>
    public string Kind = "";
    /// <summary>属于哪张关卡图（10/20/30/40/50/70/80/98，与 <see cref="MapBoundsProvider.CurrentMapId"/>
    /// 同一套编号）；只提示的条目 = 0（没有坐标，也就无所谓"在不在本图"）。</summary>
    public int MapId;
    /// <summary>导航/传送用的世界坐标（只提示的条目不用）。</summary>
    public float X, Y, Z;
    /// <summary>菜单里念的锚点名（同图最近的土地庙，如"浮屠界-上层"；宝箱类沿用宝箱概览的同一串字）。
    /// 可导航的念成「××附近」；只提示的念成地点本身（「极乐谷·罪业塔林」）。</summary>
    public string Anchor = "";
    /// <summary>锚点到这一处的直线距离（米）；-1 = 不念。**只作核对用**，菜单里念的是现算距离。</summary>
    public int AnchorDist = -1;
    /// <summary>允不允许「传送」：0 = 只给「导航」（只提示的四类恒为 0）。</summary>
    public bool TeleportAllowed = true;
    /// <summary>只提示条目的定稿文案（一句话，见 docs\珍玩概览-调研与实施-20261106.md §5.3）。
    /// 可导航的条目为空。</summary>
    public string Hint = "";

    /// <summary>这一条能不能带路（有坐标的那三类）。</summary>
    public bool Navigable => ZhenwanOverview.Navigable(Kind);

    // ── 运行时（每次 BuildResolved / Summary 覆盖）──
    /// <summary>**拿满了**（份数 ≥ <see cref="Cap"/>）。2026-11-06 判据修正后这个词的语义变了：
    /// 以前是"有就行"，现在是"这一件能拿的几个都拿齐了"——排序、动作、「已获取」都跟着它走。</summary>
    public bool Done;
    /// <summary>这一件最多能存几个（`ItemDesc.CarryMax`，见 <see cref="ItemCap"/>；读不到 = 1）。</summary>
    public int Cap = 1;
    /// <summary>手里有几份（行囊装备列表里的条数 + 戴着且不在行囊里的那几件）。0 = 没拿过。</summary>
    public int Got;
    /// <summary>状态读到了吗。false = 背包/角色没就绪（菜单念「状态未知」，**不许**当成"没拿到"）。</summary>
    public bool Known;
    /// <summary>这一处在不在当前这张关卡图里（判据只有一条：图号相同）。</summary>
    public bool Here;
    /// <summary>水平距离（米）；-1 = 不同图 / 算不出 / 只提示。</summary>
    public double Distance = -1;
    /// <summary>方位角（0 = 正前，顺时针）。</summary>
    public double Azimuth;
}

/// <summary>
/// 本章珍玩概览：「这一回还有哪几个珍玩没拿到、在哪儿、怎么拿」。
///
/// 数据 = 随 mod 打包的 zhenwan-overview.tsv（12 列、40 行，一件珍玩一行）。
/// 清单口径与生成方式见 docs\珍玩概览-调研与实施-20261106.md：
///   · 珍玩 = `EquipDesc.f2 == 7`（Accessory 槽，游戏里 40 件，id 连号 16001~16040）；
///   · 26 件可导航 —— 宝箱 11（坐标 = `chest-final.tsv` 里 rewardDropId 92xxx 对出来的那一行）、
///     boss 13、商店 2；14 件只给一句提示（概率刷怪 8 / 特殊条件 2 / 连战 3 / 豪华版 1）。
///
/// 状态判据（2026-11-06 晚**修正**）：**背包装备列表 `Bag.EquipList`（`RoleEquip{EquipId,Uid}`）
/// ∪ 已装备但不在行囊里的那几件**。珍玩是**装备**、不是道具——`PlayerBag.AddNewEquip()` 往
/// `mData.EquipList` 里加，游戏自己判"有没有这件装备"的 `RoleDataHelper.HasEquip()` 扫的也是
/// `Bag.EquipList`，`GetBagItemNum()` 遇到 `ItemType.Equip` 更是直接转去 `GetBagEquipNumByEquipId()`；
/// **16xxx 永远不会出现在 `ItemList` 里**（第一版读 `ItemList`，于是只有"正戴着的那几件"算已获取，
/// 「还差 K 个」整片虚高，见 docs\珍玩与酒食-按件计数-计划-20261106.md §二）。
/// 珍玩是**永久收集**（不吃、不当材料、不交任务、游戏里也没有卖出/兑换），所以能像精魄那样拿背包当判据；
/// 与稀罕材料正好相反（材料会被消耗，所以那边背包永不改判据，见 `RareMaterialOverview` 类型注释 ⑥）。
///
/// 份数口径（同一次改动）：同一个 `EquipId` 在 `EquipList` 里可以有多条（每件一个 `Uid`），
/// 数条数就是份数；上限取 `ItemDesc.CarryMax`（21 款是 3、19 款是 1，见 <see cref="ItemCap"/>）。
/// **戴着的那几件按 `Uid` 去重**——`TryWearEquip` 不删行囊那一条，两份直接相加会重复计数；
/// 万一日志显示反过来（装上就移出行囊），按 Uid 合并两种情形都对。
/// 两份都读不到 → 「状态未知」，**绝不猜成未获取**（第 1 层照此念「背包没读到」）。
///
/// 导航/传送走「静态坐标」（同 <see cref="SoulOverview"/>）：boss 与只提示的那几类大多没有可站的活体，
/// 按表坐标带路；「传送」的准入 = <see cref="ZhenwanEntry.TeleportAllowed"/> 且图号 == 当前图
/// （跨图瞬移没有关卡加载，会把人丢到本图的同名坐标上）。
///
/// <para><b>2026-11-06 用户口径（原话）</b>：「对于那些没办法导航的，玩家回车点进这个珍玩条目的时候
/// 该说什么」——只说三样（打谁/在哪/什么条件），一句话，不解释"为什么没有导航"；
/// 回车**念完就留在菜单里**（<see cref="Explain"/>，机制见 `MenuListItem.Explain`）。</para>
/// </summary>
public static class ZhenwanOverview
{
    const string FileName = "zhenwan-overview.tsv";

    // 固定列数（改列号 = 全部错位）
    const int ColumnCount = 12;

    // 获取方式类别（tsv 的 kind 列）
    public const string KindBoss = "boss";
    public const string KindChest = "chest";
    public const string KindShop = "shop";
    public const string KindFarm = "farm";
    public const string KindCond = "cond";
    public const string KindRush = "rush";
    public const string KindDlc = "dlc";

    /// <summary>能带路的三类。其余（farm/cond/rush/dlc）只给一句提示，不挂「导航」。 </summary>
    public static bool Navigable(string kind)
        => kind == KindBoss || kind == KindChest || kind == KindShop;

    /// <summary>只提示条目的类别词（念在条目文字里，玩家一听就知道"这类没有导航是正常的"）：
    /// 「概率掉落」「特定条件」「连战奖励」「豪华版赠送」。</summary>
    public static string KindWord(string kind) => kind switch
    {
        KindFarm => "概率掉落",
        KindCond => "特定条件",
        KindRush => "连战奖励",
        KindDlc => "豪华版赠送",
        _ => "",
    };

    static List<ZhenwanEntry>? _all;
    static bool _loadFailed;
    static bool _warnedBag;
    static string _lastOwnedSig = "";

    /// <summary>清单（懒加载，失败返回空表；只读，调用方不要改）。</summary>
    public static List<ZhenwanEntry> All
    {
        get
        {
            if (_all != null) return _all;
            if (_loadFailed) return _all ?? new List<ZhenwanEntry>();
            try
            {
                _all = Load();
                A11yLog.Info($"[ZhenwanOverview] {FileName} 加载完成: {_all.Count} 件珍玩");
            }
            catch (Exception ex)
            {
                _loadFailed = true;   // 打包自带的静态清单，缺了就是装错了，不再重试
                A11yLog.Error($"[ZhenwanOverview] {FileName} 加载失败: {ex.Message}");
                _all = new List<ZhenwanEntry>();
            }
            return _all;
        }
    }

    static List<ZhenwanEntry> Load()
    {
        var list = new List<ZhenwanEntry>();
        var modDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName);
        var path = Path.Combine(modDir, FileName);
        if (!File.Exists(path))
        {
            A11yLog.Error($"[ZhenwanOverview] {FileName} 不存在: {path}");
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
                var e = new ZhenwanEntry
                {
                    ItemId = int.Parse(f[0], culture),
                    Chapter = int.Parse(f[1], culture),
                    Name = f[2],
                    Kind = f[3],
                    MapId = string.IsNullOrWhiteSpace(f[4]) ? 0 : int.Parse(f[4], culture),
                    // 只提示的条目 x/y/z 留空（没有坐标可言）
                    X = Float(f[5], culture), Y = Float(f[6], culture), Z = Float(f[7], culture),
                    Anchor = f[8],
                    AnchorDist = string.IsNullOrWhiteSpace(f[9]) ? -1 : int.Parse(f[9], culture),
                    TeleportAllowed = !string.IsNullOrWhiteSpace(f[10]) && f[10].Trim() != "0",
                    Hint = f[11],
                };
                if (e.ItemId <= 0 || e.Name.Length == 0) { bad++; continue; }
                list.Add(e);
            }
            catch { bad++; }
        }
        if (bad > 0) A11yLog.Warning($"[ZhenwanOverview] {FileName} 有 {bad} 行解析失败（已跳过）");

        // 加载完核一遍口径：40 件、每回几件（日志里能一眼看出表是不是被截了）
        int nav = 0;
        foreach (var e in list) if (e.Navigable) nav++;
        A11yLog.Info($"[ZhenwanOverview] 可导航 {nav} 件 / 只提示 {list.Count - nav} 件");
        return list;
    }

    static float Float(string s, System.IFormatProvider culture)
        => string.IsNullOrWhiteSpace(s) ? 0f : float.Parse(s, culture);

    // ── 状态 ────────────────────────────────────────────────────

    /// <summary>已拥有的珍玩 **id → 份数**。
    /// <para><b>两份合起来</b>：① 行囊装备列表 `Bag.EquipList`（`RoleEquip{EquipId,Uid}`，同 id 累加）；
    /// ② 正装备着的 `Actor.Wear.WearAccessory.Accessorylist`（`Id`/`Uid`）——**只收 Uid 不在①里的**，
    /// 否则戴着的那件会被数两遍（`TryWearEquip` 不删行囊那一条）。</para>
    /// <para>返回 null = 两份都读不到（角色还没就绪 / 不在游戏里）：菜单念「状态未知」，**不猜**；
    /// 返回空字典 = 读到了、一件珍玩都没有（确定未获取）——这两种情况必须分开。</para></summary>
    static Dictionary<int, int>? OwnedCounts()
    {
        var counts = new Dictionary<int, int>();
        var bagUids = new HashSet<ulong>();
        var bagLog = new List<string>();
        var wearLog = new List<int>();
        bool bagRead = false, wearRead = false;

        // ① 行囊装备列表（**不是** ItemList：16xxx 是装备，永远不会进道具列表）
        try
        {
            var ctrl = WkUtils.GetPlayerController();
            var role = ctrl != null ? BGU_DataUtil.GetReadOnlyData<BPC_PlayerRoleData>(ctrl) : null;
            var bag = role?.RoleData?.RoleCs?.Bag;
            var equips = bag?.EquipList;   // ReadOnlyRoleEquipList：Count + this[i]{EquipId,Uid,HistoryIdList}
            if (equips != null)
            {
                bagRead = true;
                for (int i = 0; i < equips.Count; i++)
                {
                    var it = equips[i];
                    if (it == null) continue;
                    ulong uid = unchecked((ulong)it.Uid);
                    if (uid != 0) bagUids.Add(uid);
                    if (!IsZhenwanId(it.EquipId)) continue;
                    counts.TryGetValue(it.EquipId, out int c);
                    counts[it.EquipId] = c + 1;
                    bagLog.Add(it.EquipId + (uid == 0 ? "" : "#" + uid));
                }
            }
        }
        catch (Exception ex)
        {
            if (!_warnedBag)
            {
                _warnedBag = true;   // 只记一次，别刷屏
                A11yLog.Error($"[ZhenwanOverview] 行囊装备列表读取异常（后续同类只记一次）: {ex.Message}");
            }
        }

        // ② 已装备（珍玩 5 个槽）；Uid 已在①里的跳过，别重复计数
        try
        {
            var acc = GSG.GamePlayer?.Actor?.Wear?.WearAccessory?.Accessorylist;
            if (acc != null)
            {
                wearRead = true;
                foreach (var a in acc.ValueList)
                {
                    if (a == null || a.Id <= 0) continue;
                    if (!IsZhenwanId(a.Id)) continue;
                    ulong uid = unchecked((ulong)a.Uid);
                    if (uid != 0 && bagUids.Contains(uid)) continue;
                    counts.TryGetValue(a.Id, out int c);
                    counts[a.Id] = c + 1;
                    wearLog.Add(a.Id);
                }
            }
        }
        catch (Exception ex)
        {
            if (!_warnedBag)
            {
                _warnedBag = true;
                A11yLog.Error($"[ZhenwanOverview] 已装备珍玩读取异常（后续同类只记一次）: {ex.Message}");
            }
        }

        if (!bagRead && !wearRead) return null;

        // 日志只在这个名单**变了**的时候打一行（菜单里翻一条就会问一次背包，每次都打会刷满）
        var sigParts = new List<string>(counts.Count);
        foreach (var kv in counts) sigParts.Add(kv.Key + ":" + kv.Value);
        sigParts.Sort(StringComparer.Ordinal);
        string sig = string.Join(",", sigParts);
        if (sig != _lastOwnedSig)
        {
            _lastOwnedSig = sig;
            int pieces = 0;
            foreach (var kv in counts) pieces += kv.Value;
            bagLog.Sort(StringComparer.Ordinal);
            wearLog.Sort();
            A11yLog.Info($"[ZhenwanOverview] 已拥有 {counts.Count} 款 / {pieces} 件（装备列表 "
                         + $"{(bagLog.Count == 0 ? "无" : string.Join(",", bagLog))}；戴着 "
                         + $"{(wearLog.Count == 0 ? "无" : string.Join(",", wearLog))}）");
        }
        return counts;
    }

    /// <summary>是不是珍玩 id（16001~16040）。用区间而不是查清单：清单可能还没加载完，
    /// 而这个区间就是珍玩整段（`EquipDesc.f2==7` 的 40 行连号，2026-11-06 核过）。</summary>
    public const int IdMin = 16001;
    public const int IdMax = 16040;
    static bool IsZhenwanId(int id) => id >= IdMin && id <= IdMax;

    /// <summary>解析一条的状态：份数、上限、拿满没有。**读不到就只报未知**，不猜成未获取。</summary>
    static void ResolveStatus(ZhenwanEntry e, Dictionary<int, int>? owned)
    {
        e.Cap = ItemCap.Get(e.ItemId);
        if (owned == null) { e.Known = false; e.Done = false; e.Got = 0; return; }
        e.Known = true;
        owned.TryGetValue(e.ItemId, out int got);
        e.Got = got;
        // 拿满 = 份数够了。配表要是哪天把上限调小，这里只会更早报「已获取」，不会报负数
        e.Done = got >= e.Cap;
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

    /// <summary>解析一条：状态、在不在本图、方位距离。</summary>
    static void Resolve(ZhenwanEntry e, FVector? playerPos, Dictionary<int, int>? owned)
    {
        ResolveStatus(e, owned);

        e.Here = false;
        e.Distance = -1;
        e.Azimuth = 0;
        if (!e.Navigable || e.MapId <= 0) return;   // 只提示的条目没有坐标，不参与"在不在本图"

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

    /// <summary>这一回的珍玩进度：共几**款** / 拿满几款 / 状态未知几款。
    /// 章级（第 1 层与列表 Header）**一律按款**，件数只在条目里报（用户 2026-11-06 口径「两套数字」）。</summary>
    public static (int Done, int Total, int Unknown) Summary(int chapter)
    {
        int total = 0, done = 0, unknown = 0;
        try
        {
            if (chapter <= 0) return (0, 0, 0);
            var owned = OwnedCounts();     // 一趟读一次，别在 40 件身上各读一遍
            foreach (var e in All)
            {
                if (e.Chapter != chapter) continue;
                ResolveStatus(e, owned);
                total++;
                if (e.Done) done++;
                if (!e.Known) unknown++;
            }
        }
        catch (Exception ex) { A11yLog.Warning($"[ZhenwanOverview] 统计异常: {ex.Message}"); }
        return (done, total, unknown);
    }

    /// <summary>第 2 层：这一回的珍玩列表，解析好状态/距离并排好序
    /// （没拿满的在前 → 本图在前 → 近→远 → id 升序）。
    /// 每次调用都重新解析（菜单每次进列表调一次，距离是进列表那一刻的实况）。</summary>
    public static List<ZhenwanEntry> BuildResolved(int chapter)
    {
        var list = new List<ZhenwanEntry>();
        if (chapter <= 0) return list;
        foreach (var e in All) if (e.Chapter == chapter) list.Add(e);
        if (list.Count == 0) return list;

        FVector? playerPos = PlayerPos();
        var owned = OwnedCounts();
        foreach (var e in list) Resolve(e, playerPos, owned);
        list.Sort(Compare);

        int done = 0, here = 0, unknown = 0, gotAll = 0, capAll = 0;
        foreach (var e in list)
        {
            if (e.Done) done++;
            if (e.Here) here++;
            if (!e.Known) unknown++;
            gotAll += e.Got;
            capAll += e.Cap;
        }
        A11yLog.Info($"[ZhenwanOverview] 第{chapter}回: 共{list.Count}款（拿齐{capAll}件）"
                     + $" 拿满{done}款 已拥有{gotAll}件 本区域{here} 状态未知{unknown}");
        if (unknown == list.Count)
            A11yLog.Warning($"[ZhenwanOverview] 第{chapter}回: {list.Count} 款**背包一件都没读到** "
                            + "→ 本次概览会全部报状态未知，请把日志发回来");
        return list;
    }

    /// <summary>未获取在前 → 本图在前（近→远）→ id 升序（保证顺序稳定可预期）。</summary>
    static int Compare(ZhenwanEntry a, ZhenwanEntry b)
    {
        if (a.Done != b.Done) return a.Done ? 1 : -1;
        if (a.Here != b.Here) return a.Here ? -1 : 1;
        if (a.Here && b.Here)
        {
            int c = a.Distance.CompareTo(b.Distance);
            if (c != 0) return c;
        }
        return a.ItemId.CompareTo(b.ItemId);
    }

    // ── 播报文本 ────────────────────────────────────────────────

    /// <summary>列表里一件珍玩的播报：
    ///   可导航、在本图、没拿过：「第1个，共10个，猫睛宝串，苍狼林-林外附近，前方，130米，未获取」
    ///   可导航、不在这片、没拿过：「第2个，共10个，细磁茶盂，浮屠界-上层附近，不在这片区域，未获取」
    ///   只提示（有地点）、没拿过：「第4个，共10个，兽与佛，极乐谷·罪业塔林，概率掉落，未获取」
    ///   只提示（无地点）、没拿过：「第7个，共10个，石虎节，连战奖励，未获取」
    ///   **拿了一部分**：「第3个，共10个，猫睛宝串，苍狼林-林外附近，前方，130米，已获取1个，还差2个」
    ///     （地点/距离照念、导航照给——概率掉落的还得回去刷，用户 2026-11-06 第 2 条）
    ///   拿满：「第9个，共10个，幽魂，已获取」（**不念地点/距离**——没东西可去了）
    ///   读不到背包：「…，状态未知」
    /// **不念原始坐标数字**（念出来没法用），坐标只喂导航/传送；
    /// **不念"怎么打/要什么前置"**（那是回车后那句提示的事）；
    /// **不念"拿满了"**（用户原话「不用加那些冗余的什么拿满了之类的」）。
    /// 第 1 个「个」是**款**（共10个 = 这一回有 10 款），条目里再报**件**——两套数字，用户认了。</summary>
    public static string ItemText(ZhenwanEntry e, int index, int total)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append("第").Append(index + 1).Append("个，共").Append(total).Append("个，").Append(e.Name);
        if (e.Known && e.Done)
        {
            sb.Append("，已获取");
            return sb.ToString();
        }
        if (e.Navigable)
        {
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
        }
        else
        {
            // 只提示的：地点 + 类别词（「概率掉落」「连战奖励」…），地点是 tsv 里那串字，不加"附近"
            if (!string.IsNullOrEmpty(e.Anchor)) sb.Append('，').Append(e.Anchor);
            string word = KindWord(e.Kind);
            if (word.Length > 0) sb.Append('，').Append(word);
        }
        sb.Append('，').Append(StatusTail(e));
        return sb.ToString();
    }

    /// <summary>条目末尾那个状态词。三种：
    ///   读不到 → 「状态未知」；
    ///   0 份 → 「未获取」（**不报上限**，用户 2026-11-06 第 1 条）；
    ///   1 ≤ 份数 &lt; 上限 → 「已获取1个，还差2个」；
    ///   （拿满那种在 <see cref="ItemText"/> 开头就 return 了，走不到这里。）</summary>
    static string StatusTail(ZhenwanEntry e)
    {
        if (!e.Known) return "状态未知";
        if (e.Got <= 0) return "未获取";
        int cap = e.Cap > 0 ? e.Cap : 1;
        int rest = cap - e.Got;
        if (rest <= 0) return "已获取";
        return $"已获取{e.Got}个，还差{rest}个";
    }

    /// <summary>进列表时的摘要：「共10个，已获取3个，还差7个」——**三个数都是款**
    /// （"已获取"= 拿满那几款；拿了一份但没拿满的仍算"还差"）。件数只在条目里念。
    /// 状态未知单独报，不并进"还差"。</summary>
    public static string Header(int chapter, List<ZhenwanEntry> list)
    {
        if (list.Count == 0)
            return chapter <= 0 ? "不知道现在在第几回" : "这一回没有珍玩";
        int done = 0, unknown = 0, here = 0;
        foreach (var e in list) { if (e.Done) done++; if (!e.Known) unknown++; if (e.Here) here++; }
        var text = $"共{list.Count}个，已获取{done}个";
        int rest = list.Count - done - unknown;
        if (rest > 0) text += $"，还差{rest}个";
        if (unknown > 0) text += $"，{unknown}个状态未知";
        if (here > 0) text += $"，其中{here}个在这片区域";
        return text;
    }

    /// <summary>回车念的那一句（只提示的四类）。
    /// <para><b>不随"已获取"改写</b>：与稀罕材料的酒食行同一条例外（2026-10-11 椰子酒那个坑）——
    /// `16008 风铎` 是豪华版开局自带（Done 从第一天起就是 true），但"豪华版自带，游戏里拿不到"
    /// 这句正是要让人听见的那句；被"已获取"拦掉就变成了"风铎已经拿到了"，
    /// 玩家会以为游戏里还有别的拿法。</para></summary>
    public static string Explain(ZhenwanEntry e)
    {
        if (!string.IsNullOrEmpty(e.Hint)) return e.Hint;
        return $"{e.Name}这件概览带不了路，自己找一下";
    }

    /// <summary>已经拿到的那一条，回车念的话（2026-11-06 验收口径：已获取的不给「导航」，
    /// 念一句「××已经拿到了」就留在列表里）。导航里 <see cref="Usable"/> 那一支是同一句话，
    /// 两处共用一份措辞。</summary>
    public static string DoneNote(ZhenwanEntry e) => $"{e.Name}已经拿到了";

    // ── 导航 / 传送（走 NavMenu 的交互锁那一套）────────────────────

    /// <summary>导航到这一处：按**静态坐标**锁定并开始跟随（actor 传 null——boss 与宝箱大多不在场上，
    /// 带活体会被「开箱/拾取自动解锁」巡检误判，与酒后同一个坑）。</summary>
    public static bool TryNavigate(ZhenwanEntry e)
    {
        if (!Usable(e, "导航")) return false;
        return NavMenu.TryLockInteractPoint(NavName(e), e.X, e.Y, e.Z, null);
    }

    /// <summary>传送到这一处：同图才传（跨图没有关卡加载，坐标瞬移会把人丢到本图的同名坐标上）。
    /// tsv 里 teleport=0 的不给传送。</summary>
    public static bool TryTeleport(ZhenwanEntry e)
    {
        if (!e.TeleportAllowed)
        {
            A11yLog.Info($"[ZhenwanOverview] 传送跳过（这条只给导航）: {e.Name}");
            A11yTolk.Speak($"{e.Name}这一处别直接传送，用导航过去", interrupt: true, bypassSuppress: true);
            return false;
        }
        if (!Usable(e, "传送")) return false;
        // trustedCoords: 同图这一条我们自己已经按图号核过了（见 Resolve），别让 NavMenu 再按点名猜
        return NavMenu.TryTeleportInteractPoint(NavName(e), e.X, e.Y, e.Z, null, trustedCoords: true);
    }

    static string NavName(ZhenwanEntry e) => e.Done ? e.Name + "（已获取）" : e.Name;

    /// <summary>能不能去：已获取的直接拦下（没东西可去，说"先过去"等于把人往外指）；
    /// 不同图的给一句能接下去的话「不在这一片，先去××附近」。**绝不猜**——图号相同才算同图。</summary>
    static bool Usable(ZhenwanEntry e, string action)
    {
        if (e.Known && e.Done)
        {
            A11yLog.Info($"[ZhenwanOverview] {action}跳过（已获取）: {e.Name} item={e.ItemId}");
            A11yTolk.Speak(DoneNote(e), interrupt: true, bypassSuppress: true);
            return false;
        }
        if (e.Here) return true;
        A11yLog.Info($"[ZhenwanOverview] {action}跳过（不在这片区域）: {e.Name} 图{e.MapId}");
        A11yTolk.Speak($"不在这一片，先去{e.Anchor}附近", interrupt: true, bypassSuppress: true);
        return false;
    }
}
