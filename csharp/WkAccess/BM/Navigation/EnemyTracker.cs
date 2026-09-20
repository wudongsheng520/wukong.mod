using System.Collections.Generic;
using System.Reflection;
using b1.Protobuf.DataAPI;
using WkAccess.A11y;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 怪物/Boss 名字解析：
/// 1) CardDesc（影神图卡片表）的 CardIndexId 映射（全怪含小怪，进游戏时加载）；
/// 2) B2D 图鉴表查询（运行时可能为空）；
/// 3) 兜底"怪物"。
/// Boss 判定不在此处：统一走 BUC_UnitBarInfoData.BarType（EnvironmentScanner/RouteFollower/StoryData 同源，
/// 2026-08-09 移除血条池备用通道——GetEnemies 无消费方，且事件订阅可能不触发）。
/// </summary>
public static class EnemyTracker
{
    static bool _cardLoaded;

    // 图鉴名字缓存（影神图打开时抓取）
    static readonly Dictionary<int, string> _b2dCache = new();

    // 单位 ResID → 名字（从 CardDesc 的 CardIndexId 映射建立，全怪含小怪）
    static readonly Dictionary<int, string> _resIdToName = new();

    /// <summary>手工兜底名字表（2026-09-20）：影神图查不到的 Boss 单位。
    /// 起因（用户实测）：隐·梅山决战区（map 62，x≈80 万那套坐标）下键扫描/击败播报只会念
    /// 「Boss」「头目」——日志 `名字解析失败(Boss/精英): resId=1999`。原因：① 影神图 CardDesc 里
    /// 这几个单位没有挂到自己 ResID 的卡（「二郎显圣真君」那张卡的 index 绑在 b01 杨戬的 8000 上）；
    /// ② areas.json 里隐梅山一个登记点都没有，坐标兜底也兜不住 → 三级名字全空。
    /// 名字来源：官方关卡表 GMMapStaticDataLocal.json 的 ResId↔CategoryName + 游戏本地化字符串。
    /// 注意四条天王都写「四大天王」：游戏字符串里只存在「四大天王」（还有任务阶段
    /// 「四大天王开始/战胜四大天王」），**持国/增长/广目/多闻的单体名在游戏里根本不存在**
    /// （资产名 TAMER_hgs_chiguo/zengzhang/duowen/guangmu 只是英文资源名）——四个单位游戏自己就统一叫
    /// 「四大天王」，靠扫描报的距离区分。resId 全局唯一性已核：1990~1993/1996/1999/8001
    /// 全图只出现在 map 62；8002 被虎和鹰共用（名字定不了）故不收；8000 杨戬影神图能查到，不必收。
    /// 2026-09-20 二次补充（石中境 map 61，玩家打最终 boss 时又念 Boss）：7001「大圣残躯」/ 7401「石猿」
    /// —— 该图实体只有这两个；名字依据：`End_A02/BossRush/EndA02_BR_yuan.umap`＋`BR_lzshiyuan.umap`
    /// （yuan=石猿）、游戏中文字符串里「石猿」「大圣残躯」正好并列在**复战/连战可选对手名单**里
    /// （同段还有二郎神/寅虎/石敢当/毒敌大王…）、GM 调试表里 jsds 的开发名叫「僵尸大圣」。
    /// 只作**最后兜底**：游戏自己的卡片/图鉴/B2D 数据优先。</summary>
    static readonly Dictionary<int, string> _resIdFallback = new()
    {
        { 1990, "四大天王" },      // TAMER_hgs_zengzhang
        { 1991, "四大天王" },      // TAMER_hgs_duowen
        { 1992, "四大天王" },      // TAMER_hgs_chiguo
        { 1993, "四大天王" },      // TAMER_hgs_guangmu
        { 1996, "天兵" },          // TAMER_mgd_tianbing_04（决战区 40 个）
        { 1999, "二郎显圣真君" },   // TAMER_mgd_erlangshen_01（决战区二郎神；想听口语名「二郎神」改这里）
        { 8001, "哮天犬" },        // Tamer_mgd_xiaotian
        { 7001, "大圣残躯" },      // TAMER_mgd_jsds（石中境 map 61；开发名「僵尸大圣」，有 _P_2/_Sp 阶段变体）
        { 7401, "石猿" },          // TAMER_mgd_yuan（石中境 map 61；连战关卡 EndA02_BR_yuan / BR_lzshiyuan）
        // ── 2026-09-20 三次补充：复战/连战名单「补全」（用户要求） ──────────────────────────
        // 做法：`PakNav --dump "PBTable/Runtime/CardDesc"` 掏出影神图卡表（203 张卡 → 181 个 resId），
        // 再和官方表里所有 BRT(复战/连战触发点)+TAMER*BOSSRush 的 119 条对差集 → 下面这些就是
        // **没有影神图卡、复战/连战里必然念「Boss」**的。中文名依据 = GM 表 CategoryName 拼音
        // + 游戏复战名单/本地化词条（如 Xinggongxian→兴烘掀、Xiangongxing→掀烘兴、Huang Mei 03→黄眉）。
        // 未收（名字定不下来，宁可不写也别写错）：1008(Baiyi)、2017(Huanwuzhe)、3011(Fsys)、4407(Tudigong 01a)。
        { 1989, "二郎神" },        // BRT_mgd_erlangshen_duel（连战·二郎神；决战区那只 1999 记作二郎显圣真君）
        { 1024, "幽魂" },          // BRT_hfs_01_youhun
        { 2019, "黄袍员外" },      // TAMER_hfm_huangpaozhu（黄袍猪）
        { 3800, "黄眉" },          // TAMER_LYS_HuangMei_03
        { 4001, "急如火" },        // TAMER_hys_jiruhuo
        { 4005, "云里雾" },        // TAMER_hys_yunliwu
        { 4006, "雾里云" },        // TAMER_hys_wuliyun
        { 4019, "快如风" },        // TAMER_hys_kuairufeng_01
        { 4311, "靡道人" },        // TAMER_psd_daoshi_04
        { 4402, "兴烘掀" },        // TAMER_hys_xinggongxian
        { 4403, "掀烘兴" },        // TAMER_hys_xiangongxing
        { 5003, "猪八戒" },        // TAMER_PSD_ZhuBaJie_01B
        { 5005, "百眼魔君" },      // TAMER_PSD_BaiYanMoJun_01
        { 5100, "猪八戒" },        // TAMER_psd_zhubajie_02a（二阶段，游戏里血条仍叫猪八戒）
    };

    /// <summary>进游戏时主动加载名字表（避免首次扫描才加载导致第一只怪没名字）。
    /// 2026-08-11 修复：只有成功解析出文件才置位——原"先置位后加载"在文件系统未就绪
    /// （加载早期调用）时首次失败后名字表永久缺失，所有怪回退"怪物"/"Boss"。</summary>
    public static void EnsureNameTables()
    {
        if (_cardLoaded) return;
        try
        {
            if (LoadCardDesc()) _cardLoaded = true;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[EnemyTracker] 名字表加载异常: {ex.Message}");
        }
    }

    /// <summary>读取 CardDesc.data / TBCardDesc.data（影神图卡片）→ ResID→名字 映射（全怪含小怪）。
    /// 返回 true = 至少一个文件成功解析。</summary>
    static bool LoadCardDesc()
    {
        bool anyLoaded = false;
        foreach (var fname in new[] { "CardDesc.data", "TBCardDesc.data" })
        {
            try
            {
                var cbytes = new List<byte>();
                if (UGSE_FileFuncLib.LoadFileToArray("../../../b1/Content/00Main/PBTable/Runtime/" + fname, out cbytes) && cbytes != null && cbytes.Count > 0)
                {
                    var table = ResB1.TBCardDesc.Parser.ParseFrom(cbytes.ToArray());
                    foreach (var c in table.List)
                    {
                        if (string.IsNullOrEmpty(c.UnitName)) continue;
                        lock (_b2dCache)
                        {
                            _b2dCache[c.Id] = c.UnitName;
                            // CardIndexId = 单位 ResID*100 + 变体号 → 名字映射（全怪）
                            foreach (var idx in c.CardIndexId)
                            {
                                if (idx > 0) _resIdToName[idx / 100] = c.UnitName;
                            }
                        }
                    }
                    anyLoaded = true;
                    A11yLog.Info($"[EnemyTracker] {fname} 加载: {table.List.Count} 卡片, ResID映射累计: {_resIdToName.Count} 条");
                    // 2026-08-11 修复：不再 return——CardDesc.data 与 TBCardDesc.data 两个文件
                    // 都要加载合并（幽魂等头目卡片可能只在 TBCardDesc.data，只读第一个会漏）
                }
            }
            catch (Exception ex)
            {
                A11yLog.Warning($"[EnemyTracker] CardDesc 读取失败({fname}): {ex.Message}");
            }
        }
        return anyLoaded;
    }

    /// <summary>影神图（图鉴）打开时抓取 B2D 表（补充已解锁的图鉴条目）。</summary>
    public static void CaptureB2DFromUI()
    {
        try
        {
            var all = BGW_GameDB.GetAllB2DUnitCommDesc();
            if (all == null || all.Count == 0) return;
            lock (_b2dCache)
            {
                foreach (var kv in all)
                {
                    if (kv.Value != null && !string.IsNullOrEmpty(kv.Value.Name))
                        _b2dCache[kv.Key] = kv.Value.Name;
                }
            }
            A11yLog.Debug($"[EnemyTracker] 图鉴缓存: {_b2dCache.Count} 条");
        }
        catch { }
    }

    /// <summary>敌人名字（AActor 入口）：BGUCharacterCS → 反射 ResID → 缓存/表 → "怪物"。</summary>
    public static string ResolveEnemyName(AActor actor)
    {
        try
        {
            var unit = actor as BGUCharacterCS;
            if (unit != null) return ResolveEnemyName(unit);

            // 反射兜底：从 actor 类型上找 ResID 属性/字段
            int resId = ReadResIdByReflection(actor);
            if (resId > 0)
            {
                lock (_resIdToName)
                {
                    if (_resIdToName.TryGetValue(resId, out var n) && !string.IsNullOrEmpty(n)) return n;
                }
                var comm = BGW_GameDB.GetB2DUnitCommDesc(resId);
                if (comm != null && !string.IsNullOrEmpty(comm.Name)) return comm.Name;
                if (_resIdFallback.TryGetValue(resId, out var fb0) && !string.IsNullOrEmpty(fb0)) return fb0;
            }
        }
        catch { }
        return "怪物";
    }

    /// <summary>反射读取 actor 上的 ResID（属性优先，字段兜底，遍历继承链）。</summary>
    static int ReadResIdByReflection(AActor actor)
    {
        try
        {
            var t = actor.GetType();
            while (t != null)
            {
                var p = t.GetProperty("ResID", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (p != null)
                {
                    var v = p.GetValue(actor, null);
                    if (v is int i) return i;
                }
                var f = t.GetField("ResID", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (f != null)
                {
                    var v = f.GetValue(actor);
                    if (v is int i) return i;
                }
                t = t.BaseType;
            }
        }
        catch { }
        return 0;
    }

    /// <summary>敌人名字（单位入口）：缓存 → B2D → "怪物"。</summary>
    public static string ResolveEnemyName(BGUCharacterCS? unit)
    {
        try
        {
            if (unit == null) return "怪物";
            int resId = unit.GetResID();

            // 1) CardDesc 映射（全怪含小怪）
            lock (_resIdToName)
            {
                if (_resIdToName.TryGetValue(resId, out var n) && !string.IsNullOrEmpty(n)) return n;
            }
            // 2) 图鉴缓存（影神图打开时抓取）
            lock (_b2dCache)
            {
                if (_b2dCache.TryGetValue(resId, out var cached) && !string.IsNullOrEmpty(cached)) return cached;
            }
            // 3) B2D 表查询
            var comm = BGW_GameDB.GetB2DUnitCommDesc(resId);
            if (comm != null && !string.IsNullOrEmpty(comm.Name)) return comm.Name;
            // 4) 手工兜底（2026-09-20）：游戏数据三级全空时，按单位ID念名字（隐梅山决战区四大天王/二郎神等）
            if (_resIdFallback.TryGetValue(resId, out var fb) && !string.IsNullOrEmpty(fb)) return fb;
        }
        catch { }
        return "怪物";
    }
}

