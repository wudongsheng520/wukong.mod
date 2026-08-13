using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.UI;

/// <summary>
/// 修行页（BUI_TalentMain_C）灵光点播报（2026-08-10 定稿）：
/// 1) 进入修行页 → 播报灵光点剩余量（读 TxtSp 文本控件，ModMain.OnBagTabEnter 组装；
///    土地庙/背包两个入口聚焦控件类名一致，均触发）；
/// 2) 聚焦主界面入口（根基/棍法/奇术）→ 播报该入口占用灵光点（B1WidgetExtractors 调用 GetSpent）。
/// 数据源（探针实锤）：页面 DataStore(DSLearnTalent).LearnSpellPointTotalNumDic，
/// 值类型为 GSUIBiProp`1 绑定包装（非裸 int，需 Value 属性 / MValue 字段解包）。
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

    /// <summary>组装修行页概览文本：只播灵光点剩余量。</summary>
    /// <summary>组装修行页概览文本：只播灵光点剩余量。
    /// 守卫：仅 UITalentMain 顶层页面生效（防误读其他页面的 TxtSp）。
    /// 立即播报（2026-08-10 恢复）：读到什么播什么，不静默等待——延迟确认会让
    /// 恒 0 的新存档每次白等 0.8 秒；仅当读到 0 且 800ms 后值变了（页面打开瞬间占位 0）才补播修正。</summary>
    public static string? BuildOverview()
    {
        try
        {
            var text = TryBuild();
            if (string.IsNullOrEmpty(text)) return null;

            if (text != "修行，灵光点0")
            {
                A11yLog.Info($"[TalentOverview] 概览: {text}");
                return text;
            }

            // 读到 0：可能是页面打开瞬间的占位 0 → 延迟确认，值变了才补播修正（真 0 不补，避免双播）
            var first = text;
            System.Threading.Tasks.Task.Run(async () =>
            {
                try
                {
                    await System.Threading.Tasks.Task.Delay(800);
                    FThreading.RunOnGameThread(() =>
                    {
                        if (!_alive) return;   // mod 已卸载：放弃修正（2026-08-11）
                        var retry = TryBuild();
                        if (!string.IsNullOrEmpty(retry) && retry != first)
                        {
                            A11yLog.Info($"[TalentOverview] 未就绪修正: {retry}");
                            A11yTolk.Speak(retry!, interrupt: true);
                        }
                    });
                }
                catch { }
            });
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
            var topPage = GSG.UIMgr?.GetStackTopUIPage();
            if (topPage == null) return null;
            if (topPage.GetType().Name != "UITalentMain") return null;   // 守卫：非修行页
            var root = topPage.GetRootBUIWidget();
            if (root == null || !root.IsValidLowLevel()) return null;

            var sp = ReadChildText(root, "TxtSp");
            if (string.IsNullOrEmpty(sp)) return null;
            sp = sp!.Trim();   // 文本可能带换行/空格（2026-08-10：导致"灵光点0"判断失败重复播报）
            return $"修行，灵光点{sp}";
        }
        catch
        {
            return null;
        }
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

    /// <summary>按名称读取子文本控件内容（与 LearnTalentAnnouncer 同款链路）</summary>
    static string? ReadChildText(UnrealEngine.UMG.UWidget root, string childName)
    {
        try
        {
            var w = WidgetTreeDumper.FindChildByName(root, childName);
            if (w == null || !w.IsValidLowLevel()) return null;
            return ReadTextFull(w);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>完整文本读取链路：GetText → Text 属性 → Content 字段（GSScaleText/GSRichScaleText）</summary>
    static string? ReadTextFull(UnrealEngine.UMG.UWidget widget)
    {
        try
        {
            if (widget is UTextBlock tb)
            {
                var s = tb.GetText()?.ToString();
                if (!string.IsNullOrEmpty(s) && s != "Text Block") return s;
            }
            var m = widget.GetType().GetMethod("GetText", Type.EmptyTypes);
            var t = m?.Invoke(widget, null)?.ToString();
            if (!string.IsNullOrEmpty(t) && t != "Text Block") return t;
            var p = widget.GetType().GetProperty("Text");
            t = p?.GetValue(widget)?.ToString();
            if (!string.IsNullOrEmpty(t) && t != "Text Block") return t;
            // GSScaleText/GSRichScaleText：GetText/Text 属性为空，内容在 Content 字段
            var f = widget.GetType().GetField("Content",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                | System.Reflection.BindingFlags.Instance);
            var cv = f?.GetValue(widget);
            t = cv?.ToString();
            if (!string.IsNullOrEmpty(t) && t != "None") return t;
        }
        catch { }
        return null;
    }
}
