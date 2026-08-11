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
        }
        catch { }
        return "怪物";
    }
}

