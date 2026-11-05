using WkAccess.A11y;

namespace WkAccess.BM.UI;

/// <summary>
/// 章节开头那张卡的播报（页 85 <c>UILoadingAdaptor</c>，2026-11-03 新增，
/// 计划见 <c>docs\屏幕文字播报-章节与成就-实施计划-20261103.md</c> §二）。
///
/// <para><b>口径（用户 2026-11-03 定稿）</b>：念「第四章，曲度紫鸳」——数字念中文、不用"回"；
/// 卡一出来就念；**每次出现都念**（读档重走、二周目再进同一章照念，不做"念过就不念"的记账）。</para>
///
/// <para><b>为什么不能读控件</b>：<c>VILocalizationName.UpdateChapterName</c> 里有一句
/// <c>if (chapterDesc != null &amp;&amp; IsNeedShow())</c>，而
/// <c>IsNeedShow() =&gt; !GSLocalization.IsZHCulture()</c> —— <b>中文客户端根本不往
/// <c>BI_Loading_Item_Name_1/2</c> 那两个文字控件里写字</b>，中文的"第X回 章名"是烧在章节插画里的图。
/// 所以章节名一律走游戏数据表（<c>GameDBRuntime.GetChapterDescByLevelId / GetChapterDesc</c>），
/// 控件里有没有字都无所谓。</para>
///
/// <para><b>主信号（2026-11-04 起）</b>：<c>VILocalizationName.UpdateChapterName(chapterId, isPreName)</c>
/// 的后置补丁（见 <c>ChapterCardPatch</c>）。页面 85 在淡入那一拍必调它，中文虽然因为
/// <c>IsNeedShow()</c> 不往控件里写字，<b>方法本身照样跑</b>，后置拿得到章节号——2026-11-03 夜里
/// 过第四章进第五章实机就是这条路响的（日志 <c>[章节卡] 页面兜底：章节=50</c>）。
/// 它跟"卡显示出来"是同一拍，最贴脸。</para>
///
/// <para><b>备路</b>：<c>Evt_UI_PlayLoadingAdaptor</c> 事件订阅。代码上它才是"放加载卡"的正牌通知
/// （唯一调用点 <c>b1\TeleportTemlate_NextChapterBase.cs</c>），但 2026-11-03 夜里那一次
/// <b>回调没进来</b>（只有订阅日志、没有回调日志），原因未坐实。留着不占成本：
/// 它若响了，两条都走「同一章 3 秒内只念一次」的去重，不会念两遍。</para>
///
/// <para><b>零轮询</b>：订上之后不再做任何周期性动作；订阅重试沿用
/// <c>SceneMonitor.Polling</c> 的退避闸（订上即停表，与 <c>CgSpeaker</c> 同一套）。
/// 本类没有定时器、没有 Tick。</para>
/// </summary>
public static class ChapterCardAnnouncer
{
    /// <summary>同一章的去重窗口（毫秒）：页面后置与事件两条路会先后到，窗口内只念一次。</summary>
    const int DuplicateWindowMs = 3000;

    static volatile bool _alive = true;
    static BGW_UIEventCollection? _events;
    static BGW_UIEventCollection.Del_UI_IntBoolAction? _onLoadingAdaptor;
    static int _lastChapterId = -1;
    static long _lastSpeakMs;

    /// <summary>备路事件订上了没有（供 SceneMonitor 的退避闸判断"订上即停表"；主路不靠它）。</summary>
    public static bool Subscribed => _events != null;

    /// <summary>Mod 启动 / 热重载后复位（旧程序集的静态状态由旧实例自己管）。</summary>
    public static void Start()
    {
        _alive = true;
        _lastChapterId = -1;
        _lastSpeakMs = 0;
    }

    /// <summary>热重载退订：旧程序集不再响应（事件集是游戏对象，不撤会叠着念）。</summary>
    public static void Stop()
    {
        _alive = false;
        Unsubscribe();
    }

    static void Unsubscribe()
    {
        try
        {
            if (_events != null && _onLoadingAdaptor != null)
                _events.Evt_UI_PlayLoadingAdaptor -= _onLoadingAdaptor;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[章节卡] 退订异常: {ex.GetType().Name}: {ex.Message}");
        }
        _events = null;
    }

    /// <summary>订阅游戏 UI 事件集（SceneMonitor 每轮按退避闸调用；订上之后闸停表）。
    /// 与 CgSpeaker 同款：换 GameInstance（对象引用变了）就退订重订。</summary>
    public static void TryInit(UObject world)
    {
        try
        {
            var col = BGW_UIEventCollection.Get(world);
            if (col == null) return;                 // 世界还没就绪，退避闸会再来
            if (ReferenceEquals(col, _events)) return;   // 还是同一张集子

            Unsubscribe();                           // 换了对象：旧集子已作废
            _onLoadingAdaptor ??= OnPlayLoadingAdaptor;
            col.Evt_UI_PlayLoadingAdaptor += _onLoadingAdaptor;
            _events = col;
            A11yLog.Info("[章节卡] ✅ 已订 Evt_UI_PlayLoadingAdaptor（下一章传送的加载卡）");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[章节卡] 订阅异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>游戏发出"放加载卡"那一拍（levelId = 目标关卡，isFadeIn = 真表示"卡出现"）。</summary>
    static void OnPlayLoadingAdaptor(int levelId, bool isFadeIn, Action callback)
    {
        if (!_alive) return;
        try
        {
            if (!isFadeIn) return;   // 淡出那一拍不念
            AnnounceByLevel(levelId, "加载卡事件");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[章节卡] 事件处理异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>主入口：页面 85 填章节名那一拍（补丁 <c>ChapterCardPatch</c>）。
    /// <paramref name="isPreName"/> 为真那次（"第X回"）不处理，只认写章名那一次。</summary>
    public static void NotifyChapterNameSet(int chapterId, bool isPreName)
    {
        if (!_alive || isPreName) return;
        try
        {
            var d = GameDBRuntime.GetChapterDesc(chapterId);
            if (d == null)
            {
                A11yLog.Info($"[章节卡] 章节 {chapterId} 查不到章表，不播");
                return;
            }
            AnnounceCore(d.Id, DescText.Read(d, "ChapterName"), "章节卡");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[章节卡] 页面后置异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    static void AnnounceByLevel(int levelId, string source)
    {
        try
        {
            var d = GameDBRuntime.GetChapterDescByLevelId(levelId);
            if (d == null)
            {
                A11yLog.Info($"[章节卡] 关卡 {levelId} 查不到章节（{source}），不播");
                return;
            }
            AnnounceCore(d.Id, DescText.Read(d, "ChapterName"), $"{source}（关卡={levelId}）");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[章节卡] 查章表异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    static void AnnounceCore(int chapterId, string chapterName, string source)
    {
        int now = Environment.TickCount;
        if (chapterId == _lastChapterId && now - _lastSpeakMs < DuplicateWindowMs) return;

        string text = Wording(chapterId, chapterName);
        if (string.IsNullOrEmpty(text))
        {
            A11yLog.Info($"[章节卡] 章节 {chapterId} 念不出名字（表里为空），不播");
            return;
        }

        _lastChapterId = chapterId;
        _lastSpeakMs = now;
        A11yLog.Info($"[章节卡] {source}：章节={chapterId}，章名=「{chapterName}」→ 念「{text}」");
        A11yTolk.Speak(text, interrupt: true);
    }

    /// <summary>念法（用户口径）：「第四章，曲度紫鸳」；序章单独一句。</summary>
    static string Wording(int chapterId, string chapterName)
    {
        if (chapterId <= 1)
            return string.IsNullOrEmpty(chapterName) ? "序章" : $"序章，{chapterName}";

        int n = chapterId / 10;
        if (n <= 0) return "";   // 认不出第几章就不猜
        string num = CnNumber(n);
        return string.IsNullOrEmpty(chapterName) ? $"第{num}章" : $"第{num}章，{chapterName}";
    }

    static string CnNumber(int n) => n switch
    {
        1 => "一",
        2 => "二",
        3 => "三",
        4 => "四",
        5 => "五",
        6 => "六",
        7 => "七",
        8 => "八",
        9 => "九",
        10 => "十",
        _ => n.ToString(System.Globalization.CultureInfo.InvariantCulture),
    };
}
