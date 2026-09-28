using System.Threading.Tasks;
using WkAccess.A11y;

namespace WkAccess.BM.UI;

/// <summary>
/// 物品记账本（2026-09-27）：数据侧**只记账、不出声**，给音效版 <see cref="SoundHintSpeaker"/> 当眼睛。
///
/// 由来（用户 2026-09-27 需求原话："之前的掉落物播报可以和音效几乎同步响起"）：要"东西到手"的播报
/// 跟游戏那声提示音**同时响**，又不许丢掉名字和数量。原来两条路各缺一半——
///   · 数据侧 <c>DropAnnouncer</c>（挂 DSDropMain.DoASetDropItem，2026-09-21 引入、09-27 撤掉）：
///     名字数量准，但它自己开口（抢断式），跟音效不对点，还爱打断别的播报；
///   · 纯音效版 <see cref="SoundHintSpeaker"/>：跟音效同步，但只认得出"有东西到手"，不知道是什么。
/// 这里把两者拼起来：本类把"获得X×N"这句话悄悄记在便签上（一个字都不念），
/// 音效版听到提示音就来取走念（同步路），或者放满 <see cref="FallbackMs"/> 还没人来取就兜底念
/// （保底路：那声音效我们不认识，或者这东西根本没提示音）。
///
/// 实机数据（2026-09-27 20:10 Ctrl+W 捕获，采龙胆，WkAccess-capture.log 实锤）：
///   20:10:30.258 [掉落] 获得 龙胆(ID=3206) ×2 袋子=BAG          ← 本类记账点
///   20:10:30.336 [音效] UI event=EVT_ui_hud_hint_itemsmall_drop  ← 音效版取走并念的点
/// 两者只差 **78 毫秒**，所以"等 1500 毫秒没人认领就兜底"足够判断那一声到底来没来。
///
/// 取件口（<see cref="SoundHintSpeaker"/> 调）：
///   · <see cref="ClaimItems"/>：普通物品便签（听到 EVT_ui_hud_hint_itemsmall_drop 时）；
///   · <see cref="ClaimMoney"/>：灵蕴便签（听到 EVT_ui_hud_hint_lingyun_drop 时，能带上数量）；
///   · 兜底走 <see cref="OnFallback"/> 回调——每条便签记下时排一个 1.5 秒的闹钟，响时若还没人取走就喊话。
///
/// 2026-09-28（用户拍板"方案二"）：**一声锣念一件**。原来是"一声锣把账上整批一次领走"，
/// 于是"东西进包"（数据，几毫秒内全到）和"锣"（HUD 提示音，Boss 奖励能拖十几二十秒）本就
/// 不同步的两种信号被压成了一句话，后面的锣再来就只剩空账本、听着像"响了几声锣却什么都没念"。
/// 用户实机原话："获得掉落物的播报和音效不同步……播报完后又响了几声锣"（毒敌大王，
/// WkAccess.log 12:08:39：4 件在 39.382–39.390 记账 → 39.821 一声锣把 4 件一起念了 →
/// 52.0 / 56.8 / 01.5 / 06.2 四声 itemmedium_drop_level02 空响）。
/// 现在改成：**一次锣只领一张便签（最早那张）**，听感就是"锣响一件、念一件"；同一批剩下的
/// 若迟迟没有锣来认领，仍由 1.5 秒兜底**整批**念掉（兜底那条腿保持"合一句"，不拆碎）。
/// 同一次爆发里几声锣挨得近（&lt; 250 毫秒）时，<see cref="SoundHintSpeaker"/> 的攒稿窗口
/// 照样把它们合成一句，所以小怪一两件掉落听起来跟以前一样。
/// </summary>
public static class DropLedger
{
    /// <summary>便签的兜底时限：记下之后这么久还没被音效认领 → 交给 <see cref="OnFallback"/> 念。</summary>
    public const int FallbackMs = 1500;

    /// <summary>便签最长留 10 秒（正常 1.5 秒就被取走了，这里只是防意外堆积）。</summary>
    const int StaleMs = 10000;

    const int MONEY_ITEM_ID = 1002;   // 灵蕴（货币，物品表里查不到名字，单独特判）

    struct Entry
    {
        public string Text;
        public bool Money;
        public int Tick;
    }

    /// <summary>存活标志：Stop（mod 卸载/热重载）后旧程序集不再记账、不再喊话。</summary>
    static volatile bool _alive = true;
    static readonly object _lock = new object();
    static readonly List<Entry> _pending = new List<Entry>();

    /// <summary>上一次成功取走便签的时刻（TickCount；<see cref="int.MinValue"/> = 还没取过）。
    /// 只为日志用：同一批物品"一件一声锣"时，后面那几声会取到空账本——用"刚刚才取过"
    /// 把"重复的锣"和"这件东西压根没走记账入口"分开（2026-09-27 用户实机反馈的那条
    /// "播报完又响了一声锣却没有任何播报"，日志里原来分不清是哪一种）。</summary>
    static int _lastClaimTick = int.MinValue;

    /// <summary>刚刚才取走过便签（默认 1.5 秒内）。</summary>
    public static bool ClaimedWithin(int windowMs = 1500)
        => _lastClaimTick != int.MinValue && Environment.TickCount - _lastClaimTick <= windowMs;

    /// <summary>兜底喊话口（<see cref="SoundHintSpeaker"/> 挂上，避免本类直接依赖播报细节）。</summary>
    public static Action<string>? OnFallback;

    /// <summary>挂补丁（ModMain.Init 在 PatchAll 之后调用）。挂不上只记警告：音效同步那条腿照常，
    /// 只是没有名字数量（物品到手会落到"没便签 → 不念"）。</summary>
    public static void Apply(Harmony harmony)
    {
        try
        {
            _alive = true;
            lock (_lock) _pending.Clear();
            var target = AccessTools.Method(typeof(DSDropMain), "DoASetDropItem");
            if (target == null)
            {
                A11yLog.Warning("[DropLedger] 找不到 DSDropMain.DoASetDropItem，物品记账未启用（名字/数量拿不到）");
                return;
            }
            var postfix = AccessTools.Method(typeof(DropLedger), nameof(PostfixDropItem));
            if (postfix == null)
            {
                A11yLog.Warning("[DropLedger] 找不到自身 Postfix，物品记账未启用");
                return;
            }
            harmony.Patch(target, postfix: new HarmonyMethod(postfix));
            A11yLog.Info("[DropLedger] ✅ 已挂载：物品进包只记账不出声（等提示音来取，1.5 秒没人取就兜底念）");
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[DropLedger] 挂载异常（物品记账未启用）: {ex.Message}");
        }
    }

    /// <summary>热重载/卸载：作废便签 + 断开兜底喊话口（旧程序集不再开口）。</summary>
    public static void Stop()
    {
        _alive = false;
        OnFallback = null;
        lock (_lock) _pending.Clear();
    }

    /// <summary>物品进包（DSDropMain 数据入口回调）：记便签，一个字都不念。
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
            if (text == null) return;          // 名字解不出来不念（已写 Warning 留痕）

            int now = Environment.TickCount;
            lock (_lock)
            {
                _pending.RemoveAll(e => now - e.Tick > StaleMs);   // 防意外堆积（正常走不到这里）
                _pending.Add(new Entry { Text = text, Money = id == MONEY_ITEM_ID, Tick = now });
            }
            // 每张便签各排一个闹钟（原来是每"批"一个，只有第一张记下时才排）。
            // 改成一签一钟（2026-09-28 方案二）：一声锣只领走一张，后面几张可能本来就来得晚，
            // "只有第一张排钟"会让它们错过自己那班车、一直没人认领（旧写法下第二批货甚至可能
            // 到 StaleMs 被静默清掉）。现在每张都有自己的 1.5 秒：先到点的闹钟把当时
            // 已过期的一起念掉（正常只有最早那个闹钟能取到东西，后面的取到空账本就静默返回）。
            // 记一行痕：事后要区分"这声锣是重复的"还是"真漏了东西"，对数最直接。
            A11yLog.Info($"[DropLedger] 记账: {text}");
            ScheduleFallback();
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[DropLedger] 记账异常: {ex.Message}");
        }
    }

    /// <summary>兜底闹钟：1.5 秒后若这批便签还躺在那儿（没人来取 = 那声音效不认识/没有音效）→ 喊话。</summary>
    static void ScheduleFallback()
    {
        Task.Run(async () =>
        {
            try
            {
                await Task.Delay(FallbackMs);
                if (!_alive) return;
                var text = ClaimExpired(FallbackMs);
                if (text == null) return;       // 已经被音效那条腿取走了（正常情况）
                A11yLog.Info($"[DropLedger] 兜底朗读（没有音效认领）: {text}");
                OnFallback?.Invoke(text);
            }
            catch { }
        });
    }

    /// <summary>取走一张普通物品便签（收到 EVT_ui_hud_hint_itemsmall_drop 时调）：**只取最早那张**。
    /// 没有则 null。</summary>
    public static string? ClaimItems() => Claim(money: false, olderThanMs: -1, one: true);

    /// <summary>取走一张灵蕴便签（收到 EVT_ui_hud_hint_lingyun_drop 时调）：**只取最早那张**。
    /// 没有则 null。</summary>
    public static string? ClaimMoney() => Claim(money: true, olderThanMs: -1, one: true);

    /// <summary>兜底取件：把放了超过 <paramref name="olderThanMs"/> 毫秒还没人认领的便签**整批**取走
    /// （不分种类，一起念一句）。</summary>
    public static string? ClaimExpired(int olderThanMs) => Claim(null, olderThanMs, one: false);

    /// <summary>取便签。<paramref name="money"/> 为 null = 不分种类；<paramref name="olderThanMs"/> 为负 = 不看年龄；
    /// <paramref name="one"/> = 只取**最早的一张**（一声锣念一件），false = 把够条件的全取走（兜底那条腿）。
    /// 取走的从账本上划掉（同一张不会被念两遍）。返回按进包顺序拼好的一句，没取到则 null。</summary>
    static string? Claim(bool? money, int olderThanMs, bool one)
    {
        try
        {
            int now = Environment.TickCount;
            List<string>? got = null;
            lock (_lock)
            {
                // 从最早那张往后扫：`one` 时取到第一张就走，剩下的留给后面的锣。
                for (int i = 0; i < _pending.Count; i++)
                {
                    var e = _pending[i];
                    if (money.HasValue && e.Money != money.Value) continue;
                    if (olderThanMs >= 0 && now - e.Tick < olderThanMs) continue;
                    (got ??= new List<string>()).Add(e.Text);
                    _pending.RemoveAt(i);
                    if (one) break;
                    i--;   // 划掉一张，后面的往前挪了一格
                }
                if (got != null && got.Count > 0) _lastClaimTick = now;   // 取走过 → 记时刻（日志用）
            }
            return got == null ? null : string.Join("。", got);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[DropLedger] 取便签异常: {ex.Message}");
            return null;
        }
    }

    /// <summary>「获得名字×数量」。数量 1 也带上（2026-08-12 用户反馈：只念"获得龙胆"听不出漏没漏数量）；
    /// 装备/法术这类不成堆的（物品表里没有的）省掉 ×1。</summary>
    static string? Format(int itemId, int num)
    {
        if (itemId == MONEY_ITEM_ID) return $"获得灵蕴×{num}";
        var name = ResolveName(itemId);
        if (string.IsNullOrEmpty(name))
        {
            A11yLog.Warning($"[DropLedger] 物品 {itemId}（×{num}）名字解不出来，本次不念");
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
}
