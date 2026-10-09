using WkAccess.A11y;

namespace WkAccess.BM.UI;

/// <summary>
/// 修行页（BUI_TalentMain_C）灵光点播报（2026-08-10 定稿；<b>2026-10-11 概览改成读数据</b>）：
/// 1) 进入修行页 → 播报<b>当前可用</b>灵光点（余额，不是累计总数）——读
///    <c>GSG.GamePlayer.Actor.Progress.TalenPointBind</c>，<b>不再读页面上的文本控件</b>。
///    为什么改：读控件要求"页面已经上屏"——土地庙那条路是页面先上屏、激活事件才播报（读得到），
///    背包那条路是"页签值先变、页面等切换动画走完才上屏"就在播报（读不到，且页面真上屏时
///    已被当成"早就在背包里"不再补念）。改读数据后与页面在不在屏幕上无关，两个入口一致。
///    触发点仍是 <c>ModMain.OnBagTabEnter</c>（页签名 = 修行）；
/// 2) 聚焦主界面入口（根基/棍法）→ 播报该入口占用灵光点（<c>B1WidgetExtractors</c> 调 <see cref="GetSpent"/>）；
///    四个法术槽位（奇术/身法/毫毛/变身）的"已用N点"由 <c>SpellBuildAnnouncer.GetSlotText</c> 拼（2026-10-11 新增）。
/// 数据源（反编译实锤）：可用点数 = <c>CommB1\DSActorProgress.TalenPointBind</c>
/// （游戏把它绑到修行页那个数字上：<c>b1ui\B1UI.GSUI\UITalentMain.cs:392</c>，回调 <c>:1085-1089</c>；
/// 加减语义 = <c>CommB1\PlayerActor.cs:1419-1428</c>：获得 <c>+=</c>、学天赋 <c>-=</c>、不够就拒）；
/// 各入口/各法术类型已用点数 = <c>DSLearnTalent.LearnSpellPointTotalNumDic[SpellType]</c>
/// （值类型为 GSUIBiProp`1 绑定包装，非裸 int，需 Value 属性 / MValue 字段解包）。
/// </summary>
public static class TalentOverviewSpeaker
{
    /// <summary>mod 生命周期标志（2026-08-11）：DeInit 置 false，延迟修正任务据此放弃执行，
    /// 防 mod 卸载/重载后残留任务开口播报。</summary>
    static volatile bool _alive = true;

    /// <summary>入口修正任务去重（2026-08-11）：反复聚焦同一入口会排队多个 800ms 修正任务，
    /// 每个都 interrupt 播同一句还掐断新播报——同入口 1.5s 内只允许一个待执行修正。</summary>
    static readonly Dictionary<string, long> _lastRetryAt = new();

    /// <summary>mod 重载/卸载时调用（ModMain.DeInit）。</summary>
    public static void Stop() => _alive = false;

    /// <summary>mod 初始化时调用（ModMain.Init）——热重载程序集复用静态字段，必须复位。</summary>
    public static void SetAlive()
    {
        _alive = true;
        _lastRetryAt.Clear();
    }

    /// <summary>组装修行页概览文本：只播<b>当前可用</b>灵光点（2026-10-11 起读数据）。
    /// 读到什么播什么：数据源永远是最新余额，没有"页面刚打开是占位 0"这回事，所以原来那段
    /// "读到 0 就 800ms 后补播一次"整块删掉（真 0 就是真 0，补播只会白等 0.8 秒再念一遍）。</summary>
    public static string? BuildOverview()
    {
        try
        {
            var text = TryBuild();
            if (string.IsNullOrEmpty(text)) return null;
            A11yLog.Info($"[TalentOverview] 概览: {text}");
            return text;
        }
        catch
        {
            return null;
        }
    }

    static string? TryBuild()
    {
        try
        {
            var sp = ReadAvailablePoint();
            if (!sp.HasValue) return null;
            return $"修行，灵光点{sp.Value}";
        }
        catch
        {
            return null;
        }
    }

    /// <summary><b>当前可用</b>灵光点（余额、能拿去学天赋的那个数，不是历史累计总数）。
    /// 来源 = 游戏自己给修行页那个数字用的绑定属性 <c>GSG.GamePlayer.Actor.Progress.TalenPointBind</c>；
    /// 加减语义见类注释（PlayerActor.cs:1419-1428）。玩家/进度还没就绪时返回 null（调用方不播点数）。</summary>
    public static int? ReadAvailablePoint()
    {
        try
        {
            var prop = GSG.GamePlayer?.Actor?.Progress?.TalenPointBind;   // CommB1\DSActorProgress.cs:33
            return prop?.Value;
        }
        catch { return null; }
    }

    /// <summary>入口占用点数（入口聚焦播报用）：读 DataStore.LearnSpellPointTotalNumDic[key]。
    /// key: Base=根基 / Advanced=棍法 / QiShu=奇术。
    /// 立即返回读数（2026-08-10 恢复：不静默等待，恒 0 的新存档不该延迟）；
    /// 读到 0 时安排延迟确认，值变了才补播修正（页面刚开字典可能未填充）。</summary>
    public static int? GetSpent(string key)
    {
        var spent = ReadSpent(key);
        if (spent == 0) ScheduleSpentRetry(key);
        return spent;
    }

    /// <summary>只读，<b>不</b>安排"读到 0 就 800ms 后补播"（2026-10-11）：
    /// 法术槽位那四格要把点数拼进一句完整的话里（"奇术，已装备定身法，对应1键，已用3点"），
    /// 事后单独冒一句"奇术3点"会打断刚念完的整句。key = SpellType 名（QiShu/ShenFa/HaoMao/BianShen）。</summary>
    public static int? PeekSpent(string key) => ReadSpent(key);

    static int? ReadSpent(string key)
    {
        try
        {
            var topPage = GSG.UIMgr?.GetStackTopUIPage();
            if (topPage == null) return null;
            if (topPage.GetType().Name != "UITalentMain") return null;
            var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                        | System.Reflection.BindingFlags.Instance;
            var ds = topPage.GetType().GetField("DataStore", flags)?.GetValue(topPage);
            if (ds == null) return null;
            var dic = ds.GetType().GetField("LearnSpellPointTotalNumDic", flags)?.GetValue(ds)
                      as System.Collections.IDictionary;
            if (dic == null) return null;
            foreach (System.Collections.DictionaryEntry e in dic)
            {
                if (string.Equals(e.Key?.ToString(), key, StringComparison.Ordinal))
                    return ExtractBiPropInt(e.Value);
            }
            return 0;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>GSUIBiProp`1（UI 绑定属性包装）解包：值是 int 直接返回；否则读 Value 属性 / MValue 字段。
    /// 反编译 B1UI.Script.dll 实锤 2026-08-14：真实字段名为 MValue（旧代码 m_value 是错的，靠 Value 属性兜住）。</summary>
    static int? ExtractBiPropInt(object? v)
    {
        if (v == null) return null;
        if (v is int iv) return iv;
        try
        {
            var p = v.GetType().GetProperty("Value");
            var pv = p?.GetValue(v);
            if (pv is int pi) return pi;
            var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                        | System.Reflection.BindingFlags.Instance;
            var f = v.GetType().GetField("MValue", flags);
            var fv = f?.GetValue(v);
            if (fv is int fi) return fi;
        }
        catch { }
        return null;
    }

    /// <summary>读到 0 时延迟确认，值变了才补播修正（真 0 点不补播，避免双播）。
    /// 2026-08-11：同入口 1.5s 内只排一个修正任务（反复聚焦入口不再排队刷屏）；mod 卸载后放弃。</summary>
    static void ScheduleSpentRetry(string key)
    {
        long now = Environment.TickCount;
        lock (_lastRetryAt)
        {
            if (_lastRetryAt.TryGetValue(key, out var last) && now - last < 1500) return;
            _lastRetryAt[key] = now;
        }
        System.Threading.Tasks.Task.Run(async () =>
        {
            try
            {
                await System.Threading.Tasks.Task.Delay(800);
                FThreading.RunOnGameThread(() =>
                {
                    if (!_alive) return;   // mod 已卸载：放弃修正（2026-08-11）
                    var v = ReadSpent(key);
                    if (v.HasValue && v.Value != 0)
                    {
                        var cn = key switch
                        {
                            "Base" => "根基",
                            "Advanced" => "棍法",
                            "QiShu" => "奇术",
                            _ => key,
                        };
                        A11yLog.Info($"[TalentOverview] 入口修正: {cn}{v.Value}点");
                        A11yTolk.Speak($"{cn}{v.Value}点", interrupt: true);
                    }
                });
            }
            catch { }
        });
    }
}
