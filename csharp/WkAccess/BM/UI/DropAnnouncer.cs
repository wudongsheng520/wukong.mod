using System.Threading.Tasks;
using WkAccess.A11y;

namespace WkAccess.BM.UI;

/// <summary>
/// 获得物品播报 **数据侧**（2026-09-21 用户拍板改法，治"东西到手 mod 一声不吭"）。
///
/// 由来：原来只有一条路——轮询读掉落面板（<c>UIMDropMain</c>）的槽位文本。这条路有个死结：
/// <see cref="PopupSpeaker"/> 的 <c>FindPopupPage()</c> 一次只挑**一个**页面，而教学横幅页
/// （<c>GuideNormal</c> ID=65）在一/二/三级优先里全中；掉落页是"常驻页"，只排第四级兜底
/// → 教学横幅只要在屏幕上，掉落播报就被活活饿死。用户实测（02:35 前山土地庙）：CG 结束一次给
/// 两件（缩地青符／翠松隐院图），两声提示锣都响了，mod 一个字没念，日志里连"尝试"都没有。
///
/// 现在改从**物品进包这个动作**上念：挂 <c>DSDropMain.DoASetDropItem</c>（ActionID 14001，
/// 掉落面板显示的数据就是它，所以覆盖面一致）。谁挡着都不影响，也顺带治了另外两个老毛病：
///   ① 面板没弹/被顶掉 → 漏播；
///   ② 同一种物品连着掉两次、第二次进同一个槽位 → 被防重键当成"已播过"（2026-09-21 dd8270f 补过）。
///
/// 数量口径：这里拿到的是**本次增量**（游戏自己的 <c>OldValue &lt;= NewValue</c> 闸门后面算的
/// <c>NewValue - OldValue</c>），比面板文本更可信——面板读到的数字疑似是"累计总数"
/// （实机见过"获得灵蕴×3575"而同时捕获到的掉落只有 ×29、×28）。
///
/// 合并：一次给好几件时（宝箱/结算/土地庙）几毫秒内会连发好几个事件，攒 <see cref="MERGE_MS"/>
/// 毫秒合成一句念，避免"获得X。获得Y。获得Z"一句一句蹦。
///
/// 名字：<see cref="BagItemTracker.ResolveItemName"/>（装备/物品/精魄都能解），精魄再走
/// <see cref="BagItemTracker.ResolveSoulSkillName"/> 兜底；灵蕴是货币（物品表里查不到）单独特判。
/// 名字解不出来的**不念**（念"物品8033"等于没念），但写一条 Warning 留痕，方便回头补。
///
/// 2026-09-22（用户拍板"先弄排队看看"）：念的那一下从"直接抢断"改成走 <see cref="SpeechQueue"/>
/// 排队线——"获得X"不再把正在念的弹窗/教学内容从中间截断。没人念时行为与原来一致。
///
/// 2026-09-23（用户拍板"恢复一获取就播报那个版本"）：**排队线拿掉，回到直接抢断式开口**。
/// 排队版的实测毛病（WkAccess.log 实锤）：14:48:21 掉的东西到 14:48:25 才念；14:52:02 那句
/// 排在 3 条后面，14:52:08 才念；14:52:04 补念又被抢断一次，直接"放弃"，整句没听着。
/// 掉落是"东西到手"的确认音，**晚念等同没念**（战斗里几秒后谁还记得刚捡了啥），
/// 所以宁可截断别人也要马上出声。代价：正在念的弹窗/教学会被这一句截断——这正是 09-22
/// 当初要治的事，用户权衡后选"掉落优先立刻出声"。其余排队线（击败/等级提升）不受影响。
/// </summary>
public static class DropAnnouncer
{
    const int MERGE_MS = 350;        // 同一批掉落的合并窗口
    const int MONEY_ITEM_ID = 1002;  // 灵蕴（货币，物品表里查不到名字）

    /// <summary>存活标志：Stop（mod 卸载/热重载）后旧代码不再开口、在途批次作废。</summary>
    static volatile bool _alive = true;
    static readonly object _lock = new object();
    static readonly List<string> _batch = new List<string>();
    /// <summary>批次代际：每进一件 +1，只有最后一件排的"延迟合并"任务负责念。</summary>
    static int _gen;

    /// <summary>挂补丁（ModMain.Init 在 PatchAll 之后调用）。</summary>
    public static void Apply(Harmony harmony)
    {
        try
        {
            _alive = true;
            lock (_lock) { _batch.Clear(); _gen++; }
            var target = AccessTools.Method(typeof(DSDropMain), "DoASetDropItem");
            if (target == null)
            {
                A11yLog.Warning("[Drop] 找不到 DSDropMain.DoASetDropItem，获得物品播报未启用（回退：仍由弹窗路径念）");
                return;
            }
            var postfix = AccessTools.Method(typeof(DropAnnouncer), nameof(PostfixDropItem));
            if (postfix == null)
            {
                A11yLog.Warning("[Drop] 找不到自身 Postfix，获得物品播报未启用");
                return;
            }
            harmony.Patch(target, postfix: new HarmonyMethod(postfix));
            A11yLog.Info("[Drop] ✅ 已挂载：物品进包即播报（不再依赖掉落面板，面板被教学页顶掉也照念）");
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[Drop] 挂载异常（获得物品播报未启用）: {ex.Message}");
        }
    }

    /// <summary>物品进包（DSDropMain 数据入口回调）：入批，MERGE_MS 后合成一句念。
    /// 参数用 <c>__args</c> 位置取（与 CaptureProbe 同款，不依赖形参名）。</summary>
    static void PostfixDropItem(object[] __args)
    {
        try
        {
            if (!_alive || __args == null || __args.Length == 0) return;
            if (__args[0] is not DSDropMain.ASetDropItem a) return;
            var it = a.TargetItemData;
            int id = it.Item.Id, num = it.Item.Num;
            if (id <= 0 || num <= 0) return;   // 花掉/内部刷新不发（游戏侧 Old<=New 已挡一层，这里再挡一层）
            var text = Format(id, num);
            if (text == null) return;
            int gen;
            lock (_lock) { _batch.Add(text); gen = ++_gen; }
            FlushSoon(gen);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[Drop] 入批异常: {ex.Message}");
        }
    }

    /// <summary>延迟合并：MERGE_MS 后如果没更新的批次，就把攒下的几件一起念。</summary>
    static void FlushSoon(int gen)
    {
        Task.Run(async () =>
        {
            try
            {
                await Task.Delay(MERGE_MS);
                string? text = null;
                lock (_lock)
                {
                    if (gen != _gen) return;      // 后面还有更新的一批，交给它念（避免念半截）
                    if (_batch.Count == 0) return;
                    text = string.Join("。", _batch);
                    _batch.Clear();
                }
                if (!_alive || string.IsNullOrEmpty(text)) return;
                A11yLog.Info($"[Drop] 朗读: {text}");
                // 复查记录（Ctrl+L）：记"当时真念出去的那一句"（合并后的整句算一条）
                SpeechHistory.Add(text);
                // 2026-09-23 用户拍板"恢复一获取就播报那个版本"：从排队线拿回来，直接抢断式开口。
                // 掉落是确认音，必须当场出声；排队等几秒、等到被抢断丢掉，听感上就是"没播"。
                // 代价（已知并接受）：会把正在念的弹窗/教学从中间截断。原来包的 FThreading.RunOnGameThread
                // 是给 Tolk 让到游戏线程（Tolk 调用其实不限线程，但保持与原版一致，不多动）。
                FThreading.RunOnGameThread(() =>
                {
                    try { if (_alive) A11yTolk.Speak(text!, interrupt: true); } catch { }
                });
            }
            catch { }
        });
    }

    /// <summary>「获得名字×数量」。数量 1 也带上（2026-08-12 用户反馈：只念"获得龙胆"听不出漏没漏数量）；
    /// 装备/法术这类不成堆的（物品表里没有的）省掉 ×1。</summary>
    static string? Format(int itemId, int num)
    {
        if (itemId == MONEY_ITEM_ID) return $"获得灵蕴×{num}";
        var name = ResolveName(itemId);
        if (string.IsNullOrEmpty(name))
        {
            A11yLog.Warning($"[Drop] 物品 {itemId}（×{num}）名字解不出来，本次不念");
            // 复查记录兜底（2026-09-21 用户要求）：念不出来也要留一笔，翻记录时至少知道当时漏了东西
            SpeechHistory.Add($"获得未知物品×{num}");
            return null;
        }
        return (num > 1 || IsStackable(itemId)) ? $"获得{name}×{num}" : $"获得{name}";
    }

    static string? ResolveName(int itemId)
    {
        try
        {
            var n = BagItemTracker.ResolveItemName(itemId);
            if (!string.IsNullOrEmpty(n)) return n;
        }
        catch { }
        try { return BagItemTracker.ResolveSoulSkillName(itemId); } catch { return null; }
    }

    /// <summary>是不是成堆的物品（材料/道具：物品表里有 = 面板会带 ×N）。装备/法术/酒这类不成堆。</summary>
    static bool IsStackable(int itemId)
    {
        try { return GameDBRuntime.GetItemDesc(itemId) != null; } catch { return false; }
    }

    /// <summary>热重载/卸载：作废在途批次，旧代码不再开口。</summary>
    public static void Stop()
    {
        _alive = false;
        lock (_lock) { _batch.Clear(); _gen++; }
    }
}
