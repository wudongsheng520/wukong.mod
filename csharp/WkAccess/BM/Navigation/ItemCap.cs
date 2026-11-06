using System.Collections.Concurrent;
using WkAccess.A11y;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 物品的**携带上限**（`ResB1.ItemDesc.CarryMax`，proto 字段 7）——2026-11-06 加，
/// 给「本章珍玩概览」和「本章酒类概览」数份数用。
///
/// <para><b>为什么读配表、不抄进 tsv</b>：上限是配表事实（珍玩 21 款 =3、19 款 =1；酒食 12 款 =3），
/// 离线再抄一份到清单里就多一个会过期的副本，而且两处（珍玩/酒食）会各写一遍。这里只做一次
/// 带缓存的查表。</para>
///
/// <para><b>0 / 读不到一律当 1</b>：游戏里 `CarryMax=0` 表示"不限量"（`PlayerBag.GetBagEquipEmptyPosNum`
/// 对它特判），但那只会出现在材料类上；珍玩/酒食的 40+29 件全是 1 或 3（`ItemDesc.flat.txt` 核过）。
/// 这里的用途是"拿满没有"，把 0 当 1 与"这件只可能有一份"同义，不会把没拿满的判成拿满，
/// 也不会因为配表改了 0 就报「还差负数个」。</para>
/// </summary>
public static class ItemCap
{
    /// <summary>读不到的 id 只打一次日志，别在菜单里每翻一条刷一行。</summary>
    static bool _warnedMissing;

    static readonly ConcurrentDictionary<int, int> _cache = new();

    /// <summary>这件东西最多能存几个（≥ 1）。查不到 = 1（不缓存，下次配表就绪了还会再试）。</summary>
    public static int Get(int itemId)
    {
        if (itemId <= 0) return 1;
        if (_cache.TryGetValue(itemId, out int cached)) return cached;
        try
        {
            var desc = GameDBRuntime.GetItemDesc(itemId);
            if (desc == null)
            {
                // 配表还没就绪（开局头几帧）／这件 id 不在物品表里：当 1，**不缓存**
                if (!_warnedMissing)
                {
                    _warnedMissing = true;
                    A11yLog.Info($"[ItemCap] 物品表里没有 item={itemId}（上限按 1 算，后续同类不再记）");
                }
                return 1;
            }
            int cap = desc.CarryMax > 0 ? desc.CarryMax : 1;
            _cache[itemId] = cap;
            return cap;
        }
        catch (Exception ex)
        {
            if (!_warnedMissing)
            {
                _warnedMissing = true;
                A11yLog.Info($"[ItemCap] 上限读取异常（上限按 1 算，后续同类不再记）: {ex.Message}");
            }
            return 1;
        }
    }

    /// <summary>多个 id 的上限之和（章级"这一回总共几件"用）。查不到的按 1 计。</summary>
    public static int Sum(IEnumerable<int> itemIds)
    {
        int sum = 0;
        foreach (int id in itemIds) sum += Get(id);
        return sum;
    }
}
