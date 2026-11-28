using System.Text;
using WkAccess.A11y;
using WkAccess.A11yMod.Patches;

namespace WkAccess.BM.UI;

/// <summary>
/// 登录公告页（页 61 <c>UILoginNotice</c>）——只认「存档标记」那一屏（2026-11-28）。
///
/// <para><b>为什么要有这个</b>：首次启动流程里，用户协议页（页 62，<see cref="AgreementPolicyScroller"/>
/// 管着）走完之后，游戏紧接着弹页 61 这个"公告轮播"：健康游戏忠告 → 品牌 Logo →（免责声明，空壳）
/// → <b>存档标记</b>。前几屏自己播完就过，不用按键；<b>只有存档标记那屏会停住等确定</b>
/// （<c>_decomp-b1ui\B1UI.GSUI\VILoginNotice.cs:18</c>
/// <c>WaitConfirmList = { ArchiveMark }</c>，只它进"等确认"分支，认 <c>Confirm</c> 键与那个
/// <c>BI_InputAgree</c> 按钮；其余公告按 <c>LoginNoticeIsCanSkip</c> 自动跳过，
/// <c>UILoginNotice.cs:101</c> 还专门把 <c>ArchiveMark</c> 排除在可跳过之外）。
/// 这屏对盲人玩家是纯静音的死等——所以这里补一句"按 e 键确认"。</para>
///
/// <para><b>只播那一次</b>：页 61 在<b>每次</b>启动都会为 Logo 那屏开一次（<c>FSMState_GI_Loading_ShowLogoInStartGame.cs:16</c>），
/// 存档标记那屏则只在新机器第一次启动时开一次（<c>FSMState_GI_Loading_ShowArchiveMarkInStartGame.cs:16</c>
/// 用 <c>GetArchiveMarkFinish()</c> 挡着，进页就 <c>SetArchiveMarkFinish(true)</c>，写进
/// <c>GameUserSettings.ini</c> 的 <c>ArchiveMarkFinish</c>）。所以不能"页 61 一开就念"——
/// 那会在每次启动的 Logo 屏上念一句"按 e 确认"，是句假话。这里<b>先看这一屏装的是哪份公告</b>，
/// 只有装着 <c>ArchiveMark</c> 才播。</para>
///
/// <para><b>怎么认</b>：等 <c>SettleMs</c> 之后读游戏自己那份表——<c>UILoginNotice.DataStore</c>
/// （<c>UILoginNotice.cs:12</c>）→ <c>DSLoginNotice.NoticeList</c>（<c>DSLoginNotice.cs:32</c>，本屏的
/// <c>GSUIBiProp&lt;List&lt;EnLoginNoticeState&gt;&gt;</c>）。为什么要等：两屏的写入口都是
/// "<c>ShowPage(61)</c> 然后 <c>SetNoticeList(...)</c>"，页面激活事件先到、表后到，当场读只会读到空。
/// 延时是<b>一次性</b>的（<see cref="System.Threading.Timer"/> 到点即止），不是轮询。</para>
///
/// <para><b>只说话，不接管按键</b>：这屏一个 <c>Confirm</c> 就过，游戏自己会处理，
/// 我们不需要像协议页那样替他滚/替他按——播报到位，玩家按 E 就行。</para>
/// </summary>
public static class LoginNoticeAnnouncer
{
    const string T = "[登录公告]";

    /// <summary>页 61 = <c>EnPageID.LoginNotice</c>（注册处 <c>B1GSUIMgr.cs:76</c>，
    /// <c>UILoginNotice</c>，<c>IsKeepAlive:false</c> → 每次进都是新实例）。</summary>
    static readonly int PageId = (int)EnPageID.LoginNotice;

    /// <summary>等游戏把 <c>NoticeList</c> 写进去（页面激活事件先于 <c>SetNoticeList</c>）。</summary>
    const int SettleMs = 400;

    /// <summary>存档标记那屏的枚举名（<c>EnLoginNoticeState.ArchiveMark</c>，<c>EnLoginNoticeState.cs:9</c>）。
    /// 只拿来比字符串，不引游戏枚举——不依赖那套类型在本仓能否引用。</summary>
    const string ArchiveMark = "ArchiveMark";

    static bool _pending;   // 已经挂了一支待判定的延时（同一屏重复通知不再挂第二支）
    static bool _stopped;   // mod 卸载/热重载：到点了也不再开口
    static System.Threading.Timer? _timer;

    /// <summary>页面激活通知（<c>SceneMonitor.OnEvtUIActived</c> 的 active 分支调用）。</summary>
    public static void NotifyPageActivated(EnPageID pageId)
    {
        if (pageId != EnPageID.LoginNotice) return;
        Schedule();
    }

    /// <summary>停止（mod 卸载/热重载，<c>ModMain.DeInit</c> 调）：把待判定的延时摘掉。</summary>
    public static void Stop()
    {
        _stopped = true;
        _pending = false;
        try { _timer?.Dispose(); } catch { }
        _timer = null;
    }

    /// <summary>挂一支<b>一次性</b>延时（到点判定一次就结束，没有周期）。</summary>
    static void Schedule()
    {
        if (_stopped || _pending) return;
        _pending = true;
        try
        {
            try { _timer?.Dispose(); } catch { }
            _timer = new System.Threading.Timer(_ =>
            {
                // 播报要在游戏线程上做（其余播报器同款走法，见 FarmAnnouncer.ScheduleOpenName）
                try { FThreading.RunOnGameThread(Decide); }
                catch { }
            }, null, SettleMs, System.Threading.Timeout.Infinite);
        }
        catch (Exception ex)
        {
            _pending = false;
            A11yLog.Warning($"{T} 起延时异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>到点了：看这一屏装的是哪份公告，是存档标记就播报。</summary>
    static void Decide()
    {
        _pending = false;
        if (_stopped) return;
        try
        {
            var page = GSUIPagePropWatch.FindPage(PageId);
            if (page == null)
            {
                A11yLog.Warning($"{T} 页 {PageId} 激活了，但游戏页账里取不到实例，本次不播");
                return;
            }

            bool isArchiveMark = IsArchiveMarkScreen(page, out string notices);
            if (!isArchiveMark)
            {
                // 健康忠告/Logo 那屏（每次启动都有）：它自己 6 秒左右播完就走，不用玩家按任何键。
                A11yLog.Info($"{T} 本次不是存档标记那屏（公告表：{notices}）→ 不播报");
                return;
            }

            A11yLog.Info($"{T} 存档标记那屏（公告表：{notices}）→ 播报“按 e 键确认”");
            A11yTolk.Speak("登录公告页面，按e键确认。", interrupt: true);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"{T} 判定异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>这一屏是不是「存档标记」那屏：读 <c>DataStore.NoticeList</c> 的枚举表，
    /// 看有没有 <c>ArchiveMark</c>。两屏的表形状不同（<c>HealthAdvice,Logo</c> / <c>ArchiveMark</c>），
    /// 一读就分得开。<paramref name="trace"/> 原样带出去写日志，读不到/读空时日志里一眼能看见。</summary>
    static bool IsArchiveMarkScreen(GSUIPage page, out string trace)
    {
        trace = "（读不到 DataStore）";
        try
        {
            object? ds = ReflectCache.FieldValue(page, "DataStore", flatten: true);
            if (ds == null) return false;

            object? prop = ReflectCache.FieldValue(ds, "NoticeList", flatten: true);
            if (prop == null) { trace = "（读不到 NoticeList）"; return false; }

            if (ReflectCache.BiPropValue(prop) is not System.Collections.IEnumerable items)
            {
                trace = "（NoticeList 不是表）";
                return false;
            }

            var sb = new StringBuilder();
            bool found = false;
            foreach (var item in items)
            {
                if (sb.Length > 0) sb.Append(',');
                string name = item?.ToString() ?? "?";
                sb.Append(name);
                if (name == ArchiveMark) found = true;
            }
            trace = sb.Length > 0 ? sb.ToString() : "（空）";
            return found;
        }
        catch (Exception ex)
        {
            trace = $"（读表异常 {ex.GetType().Name}）";
            return false;
        }
    }
}
