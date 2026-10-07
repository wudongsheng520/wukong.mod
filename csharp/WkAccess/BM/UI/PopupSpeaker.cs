using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.UI;

/// <summary>
/// 教学/技能习得弹窗朗读器（2026-08-10 新增）：
/// 覆盖 GuideNormal(65 普通引导，定身法教学弹窗实锤候选)/CommTipsBlock(40)/SimpleTips(50) 等
/// 阻塞式教学弹窗——画面停顿、挡住输入，文本如"定身法/法术/将手一指…/确定"。
/// 读取路径：页面实例字段反射——先按常见命名（TxtTitle/TxtDesc/TxtConfirm 等），
/// 再枚举 UWidget 字段兜底（不依赖具体命名），富文本标签清理。
/// 触发通道：SceneMonitor.OnEvtUIActived（即时）+ Poll（热重载兜底），与 GuidePopboxSpeaker 同款。
///
/// 2026-09-28（用户拍板"重构掉落物播报，换回第一个最原始的那个"）：**掉落朗读回退到最原始的面板路**——
/// 物品/灵蕴/精魄不再走"听音效取便签"（DropLedger 已整体删除），改回读 UIMDropMain 面板
/// （<see cref="CollectDropGains"/>，即 2026-09-21 停用的那套 HandleDropAnnounce）。
/// 同时按用户当天定的规矩补掉老版那个"被教学横幅整段饿死"的坑：**横幅在屏上就把话攒着不念，
/// 等横幅消失再念**（用户原话："排队到横幅消失后再念……不是等多少秒，而是横幅消失后"）。
/// </summary>
public static class PopupSpeaker
{
    /// <summary>候选教学弹窗页面（画面停顿阻塞输入）。
    /// DropSpecial(17) 技能/物品习得展示弹窗（定身法教学实锤 2026-08-10 日志）。
    /// MDropMain(16)/Award(42) 掉落/获得展示（开宝箱/采集时成对激活，2026-08-11 日志实锤）。</summary>
    static readonly HashSet<EnPageID> _popupPages = new()
    {
        EnPageID.MDropMain,       // 16 掉落主界面（开宝箱/采集获得物品时激活）
        EnPageID.Award,           // 42 获得/奖励展示（与 MDropMain 成对激活）
        EnPageID.DropSpecial,     // 17 特殊掉落/习得展示（定身法教学弹窗）
        EnPageID.GuideNormal,     // 65 普通引导
        EnPageID.CommTipsBlock,   // 40 阻塞式通用提示
        EnPageID.SimpleTips,      // 50 简单提示
        EnPageID.NewGamePlusGuide,// 84 二周目引导＝主菜单的「再入轮回」弹窗（2026-09-20 用户实测：
                                  //    打完结局回主菜单时弹，11:17:38 日志里是"未知页面激活 ID=84 /
                                  //    轮询发现未知顶层页面 UINewGamePlusGuide"）。
                                  //    ILSpy 实锤：UINewGamePlusGuide 是空壳子类（internal class
                                  //    UINewGamePlusGuide : UIGuidePopbox {}，零字段），文字全在基类
                                  //    UIGuidePopbox 的 private TxtTitle/TxtGuide/TxtInputGuide 里
                                  //    （private → 子类 GetField 找不到）→ 原 BuildText 只读子类自己的
                                  //    字段，恒空 → 一个字没念。现按继承链读（见 BuildText 第 ①步）
    };

    /// <summary>常见文本字段名（按标题→类型→正文→按钮顺序）。</summary>
    static readonly string[] _fieldNames =
    {
        "TxtTitle", "TxtName", "TxtType", "TxtSubTitle",
        "TxtDesc", "TxtContent", "TxtTips", "TxtGuide", "TxtInputGuide",
        "TxtConfirm", "TxtBtnName",
    };

    /// <summary>上次朗读/尝试的文本（2026-08-12 重写防重）：内容没变不重复朗读；
    /// 空 = 无内容/展示结束（下次内容出现重新朗读）。空文本/占位符不设防重——
    /// 教学弹窗内容晚绑定（探针实锤：DropSpecial 视图字段激活 6s 后才绑定、GuideNormal
    /// 激活 17s 后弹窗才显示），原 2s 重试预算超时即永久放弃 → 弹窗显示后永远不读；
    /// 现在 Poll 每 1s 持续重试直到内容绑定。</summary>
    static string? _lastSeenText;
    /// <summary>常驻显示页：恒在显示列表里，不是真实弹窗（MDropMain 掉落主界面/Award 获得展示，
    /// 开宝箱/采集时成对激活）。2026-08-12 修复：它们总被 GetAllShowingPage 先命中，
    /// 且在激活后覆盖 _lastActivatedId，导致真实弹窗（GuideNormal 教学引导等）在轮询/重试路径
    /// 永远排不上号读不到。</summary>
    static readonly HashSet<EnPageID> _residentPages = new() { EnPageID.MDropMain, EnPageID.Award };

    /// <summary>无文本弹窗页：不朗读、不占优先位（2026-08-12 修复）。
    /// AnimShowBlock(49) 是掉落/获得动画容器——激活后长时间留在显示列表且树内无文本
    /// （BuildText 恒空，17:07:48 激活时通知路径即验证），原被当作"真实弹窗"最高优先，
    /// 饿死 MDropMain 掉落朗读（17:07:48 激活 → 17:08:18 才轮到 MDropMain，延迟 30s）。</summary>
    static readonly HashSet<EnPageID> _noTextPages = new() { EnPageID.AnimShowBlock };

    /// <summary>最近激活的弹窗页 ID（Evt_UIActived 准确信号）。FindPopupPage 优先找它——
    /// 2026-08-12 修复：UIMDropMain/UIAward 常驻显示列表，遍历恒先命中它们，
    /// 真实弹窗（GuideNormal 教学引导等）永远排不上号读不到。</summary>
    static int? _lastActivatedId;
    /// <summary>最近激活的真实弹窗页 ID（非常驻页，2026-08-12 新增）——
    /// 常驻页 MDropMain/Award 与真实弹窗成对激活且在其后，覆盖 _lastActivatedId，
    /// 真实弹窗在重试/轮询路径必须优先找它。</summary>
    static int? _lastRealPopupId;

    /// <summary>页面激活事件通道（SceneMonitor.OnEvtUIActived 调用）。</summary>
    public static void NotifyPageActivated(EnPageID pageId)
    {
        if (!_popupPages.Contains(pageId)) return;
        if (_noTextPages.Contains(pageId)) return;   // 无文本动画容器：不占优先位（2026-08-12）
        _lastActivatedId = (int)pageId;   // 记录最近激活（FindPopupPage 优先找它）
        if (!_residentPages.Contains(pageId)) _lastRealPopupId = (int)pageId;   // 真实弹窗单独记录（2026-08-12：防常驻页覆盖）
        TryAnnounce();
    }

    /// <summary>内部高频轮询定时器（2026-08-12 修复）。原 Poll 由 SceneMonitor 的 2s 后备
    /// 定时器驱动——掉落物品 Show 窗口（~5.6s/件，探针实锤 ShowTime=5.6）与 DropSpecial
    /// 视图晚绑定（激活 ~6s 后才绑定，绑定后玩家常立即按确定关闭，绑定→关闭窗口实测 0.26s）
    /// 都是瞬态，2s 轮询大量错过（17:04 紫芝/龙胆采集全程未播报、定身法教学只读到"获得
    /// 定身法"）。改由本类自管 200ms 定时器（游戏线程），TryAnnounce 内容 diff 防重防刷屏。</summary>
    static System.Threading.Timer? _pollTimer;
    static bool _pollTimerRunning;
    static long _lastFullPollTick;      // 全量 TryAnnounce 节流（200ms）
    static long _lastDsBindCheckTick;   // DropSpecial 视图绑定快检节流（100ms）
    static long _lastEmptyTextDiagTick; // "页面在但读不到文本"诊断节流（3s，2026-09-20）
    /// <summary>空闲降频（2026-08-21 性能优化）：连续 10 次（2 秒）没找到弹窗 → 定时器
    /// 从 200ms 降到 1s；一旦出现弹窗立即切回 200ms。FindPopupPage 每次都要遍历所有
    /// 显示中的页面，空闲时纯属白干；有弹窗时的内容 diff 节奏完全不变。</summary>
    static bool _slowMode;
    static int _emptyMissCount;

    // ── 掉落面板朗读（2026-08-12 建，2026-09-21 停用，2026-09-28 回退重启 + 横幅让路）──
    /// <summary>已抓到的掉落键（"槽位索引|获得X×N" / "mid|…" / "spirit|…"）：槽位退场即移除，
    /// 槽位复用后同物品可再念。注意它记的是"**抓到了**"，不是"念了"——开口时机由待念队列另管。</summary>
    static readonly HashSet<string> _announcedDropKeys = new();
    /// <summary>待念队列：面板上抓到的新东西先攒这里。有横幅在屏上就压着，等横幅消失再一起念。</summary>
    static readonly List<string> _pendingDropSpeech = new();
    static long _pendingSince;              // 待念队列里第一件是什么时候攒上的（只给防哑巴保险用）
    static long _lastDropNameDiagTick;      // 掉落条目读不出名/枚举为空的诊断节流（5s）
    static long _lastHoldGuardLogTick;      // 防哑巴保险触发日志节流（3s）
    /// <summary>防哑巴保险：横幅压了这么久还压着就先念（正常路径永远走不到这里；
    /// 用户要的是"等横幅消失"，这条只是防"横幅判定卡住 → 掉落永远哑巴"）。</summary>
    const int DropHoldGuardMs = 20_000;

    // ── 打坐奖励播报（2026-08-27 方案 A，老师改法）──
    // 背景：打坐奖励（经验/灵光点/等级）是"一帧瞬态"——UIMDropMain.MeditationDropData
    // 从填值到 Reset 不到一帧（16ms），轮询永远抓不到（实测日志数值全空实锤）；
    // 初版用 DropTalentPointNum 边缘检测，老师复核发现该字段只设不复位 + 值会重复
    // （两次打坐都是 +1），重新武装后读遗留值必误触发，第二次打坐必漏——弃用。
    // 现方案：打坐点报告时拍快照（经验/等级/灵光点）→ 轮询检测"灵光点增加"即触发
    // （灵光点单调递增、只有打坐/章节结算给，打架/上香不给，信号干净不残留不重复）
    // → 当前值减快照差值播报（只播实际变化的：经验/灵光点/升级，口径同 ChapterAward）。
    static bool _medArmed;
    static long _medArmedAt;
    static int _medXp, _medLevel, _medTalent;
    const int MeditationArmWindowMs = 300_000;   // 武装窗口：靠近打坐点后 5 分钟

    // ── 战斗升级播报（2026-08-28 老师方案）──
    // 轮询检测等级/灵光点上升即播报：等级只升不减、灵光点单调递增（升级/打坐/
    // 章节结算才给），边缘检测干净无"值重复"。基线首次进游戏建立不播报，
    // 热重载（Start）复位防误报。复用 FastPoll，不新增定时器。
    static bool _levelBaseReady;
    static int _lastLevel, _lastTalent;

    // ── 喝葫芦播报（2026-08-28 老师方案）──
    // 轮询检测葫芦剩余饮数（BloodBottomNum）下降 = 喝了一口（回土地庙/休息
    // 补充会上升，不算喝）→ 与上一轮血量/气力差值得回复量 → 播报
    // "回复生命X，回复气力Y，剩余Z次"（满血喝只报剩余）。泡制物效果
    // （HudEffectDesc）为第二步，本次不做。失败（异常）跳过本轮不动基线。
    static bool _gourdBaseReady;
    static int _lastBloodBottomNum;
    static float _lastHp, _lastMp;
    static long _lastGourdSkipLogTick;   // 垃圾读数跳过日志节流（2026-09-09）

    /// <summary>启动高频轮询（SceneMonitor.Start 调用）。</summary>
    public static void Start()
    {
        if (_pollTimerRunning) return;
        _pollTimerRunning = true;
        _slowMode = false;      // 热重载复位空闲降频状态（2026-08-21）
        _emptyMissCount = 0;
        _levelBaseReady = false;   // 热重载复位升级/葫芦基线（防旧基线误报，2026-08-28）
        _gourdBaseReady = false;
        // 热重载复位掉落朗读状态（旧程序集残留的键/待念队列不许接着用，2026-09-28）
        _announcedDropKeys.Clear();
        _pendingDropSpeech.Clear();
        _pendingSince = 0;
        _pollTimer = new System.Threading.Timer(_ =>
        {
            try
            {
                FThreading.RunOnGameThread(() =>
                {
                    try { FastPoll(); }
                    catch { }
                });
            }
            catch { }
        }, null, 200, 200);
        A11yLog.Info("[Popup] ⏱ 高频轮询已启动 (间隔 200ms)");
    }

    /// <summary>停止高频轮询（SceneMonitor.Stop 调用，Mod 卸载/热重载）。</summary>
    public static void Stop()
    {
        _pollTimerRunning = false;
        try { _pollTimer?.Dispose(); } catch { }
        _pollTimer = null;
    }

    /// <summary>高频轮询体：① 掉落面板（抓 + 等横幅走再念，2026-09-28 回退）；
    /// ② UIDropSpecial 视图绑定快检（100ms，轻量只读视图 TxtName，
    /// 命中即全量朗读——通用节流与绑定→关闭窗口同量级，相位不好就错过，快检补漏）；
    /// ③ 全量 TryAnnounce 按 200ms 节流（教学内容变化检测）。</summary>
    static void FastPoll()
    {
        MeditationCheck();   // 打坐奖励检测（武装中才动作，边缘检测 DropTalentPointNum）
        LevelUpCheck();      // 战斗升级检测（等级/灵光点上升即播报，2026-08-28）
        GourdDrinkCheck();   // 喝葫芦检测（饮数下降 + 血量/气力差分，2026-08-28）
        DropPoll();          // 掉落面板：每 tick 都看一眼（**不走 FindPopupPage**，横幅在也不耽误抓）
        var page = FindPopupPage();
        if (page == null)
        {
            _lastSeenText = null;   // 无弹窗 → 复位（下次内容出现重新朗读）
            // 空闲降频（2026-08-21）：连续 10 次（约 2 秒）没弹窗 → 轮询降到 1 秒
            if (!_slowMode && ++_emptyMissCount >= 10) SetPollInterval(1000);
            return;
        }
        _emptyMissCount = 0;
        if (_slowMode) SetPollInterval(200);   // 有弹窗 → 立即切回 200ms
        if (page.GetType().Name == "UIDropSpecial"
            && Environment.TickCount - _lastDsBindCheckTick >= 100)
        {
            _lastDsBindCheckTick = Environment.TickCount;
            if (IsDropSpecialViewBound(page))
            {
                TryAnnounce();
                return;
            }
        }
        if (Environment.TickCount - _lastFullPollTick >= 200)
        {
            _lastFullPollTick = Environment.TickCount;
            TryAnnounce();
        }
    }

    /// <summary>切换高频轮询间隔（游戏线程调用）。</summary>
    static void SetPollInterval(int ms)
    {
        _slowMode = ms >= 1000;
        try { _pollTimer?.Change(ms, ms); } catch { }
        A11yLog.Debug($"[Popup] 轮询间隔切换 → {ms}ms ({(ms >= 1000 ? "空闲降频" : "活跃检测")})");
    }

    /// <summary>打坐点报告时拍快照（InteractMonitor 调用）：记录当前经验/等级/灵光点。
    /// 打坐动画期间玩家锁定无其他经验来源，奖励在动画结束后结算，快照必在结算前。
    /// 2026-08-27 实测修复：打坐动画中交互目标闪动会重复报告（日志实锤 21:33:16/21:33:46
    /// 两次快照，第二次灵光点已是 1 = 奖励已结算），武装中不覆盖快照，防结算后污染。</summary>
    public static void ArmMeditationSnapshot()
    {
        if (_medArmed) return;   // 武装中不覆盖（防动画中重复报告污染快照）
        _medXp = ReadXp();
        _medLevel = ReadLevel();
        _medTalent = ReadTalentPoint();
        _medArmed = true;
        _medArmedAt = Environment.TickCount;
        A11yLog.Info($"[Meditation] 快照: 经验{_medXp} 等级{_medLevel} 灵光点{_medTalent}");
    }

    /// <summary>打坐奖励检测（FastPoll 每 tick 调用）：武装窗口内检测"灵光点增加"即触发。
    /// 2026-08-27 老师改法：灵光点单调递增、只有打坐/章节结算给（打架/上香不给），
    /// 不会残留、不会重复、污染不了；弃用 DropTalentPointNum（只设不复位 + 值重复，
    /// 重新武装后读遗留值必误触发、第二次打坐必漏——老师反编译实锤）。</summary>
    static void MeditationCheck()
    {
        if (!_medArmed) return;
        if (Environment.TickCount - _medArmedAt > MeditationArmWindowMs)
        {
            _medArmed = false;
            return;
        }
        try
        {
            int tpNow = ReadTalentPoint();
            if (tpNow <= _medTalent) return;   // 灵光点没增加 → 奖励还没到
            _medArmed = false;                 // 播完，等下次打坐点重新武装

            int xpNow = ReadXp(), levelNow = ReadLevel();
            int xpDelta = xpNow - _medXp, tpDelta = tpNow - _medTalent, lvDelta = levelNow - _medLevel;
            // 同步升级检测基线：打坐播报已含本次灵光点/等级变化，防 LevelUpCheck 下轮重复播（2026-08-28）
            _lastLevel = levelNow;
            _lastTalent = tpNow;
            var parts = new List<string>();
            if (xpDelta > 0) parts.Add($"获得经验{xpDelta}");
            if (tpDelta > 0) parts.Add($"灵光点 +{tpDelta}");
            if (lvDelta > 0) parts.Add("等级提升");
            if (parts.Count == 0)
            {
                // 异常兜底：灵光点增加但差值全 0（快照时机/读取异常），留日志排查
                A11yLog.Warning($"[Meditation] 触发但差值全 0: xp {_medXp}→{xpNow} tp {_medTalent}→{tpNow} lv {_medLevel}→{levelNow}");
                return;
            }
            var text = string.Join("，", parts);
            A11yLog.Info($"[Meditation] 打坐奖励: {text}");
            SpeechHistory.Add(text);   // 复查记录（Ctrl+L）：打坐奖励属于"获得"
            // 2026-10-07 改走被动播报通道：这是"游戏给的东西"，被抢断就没了，交给哨子保护
            // （非 NVDA 读屏 / 老 NVDA 自动照旧走 Tolk，见 PassiveSpeech 类注释）
            PassiveSpeech.Announce(text);
        }
        catch { }
    }

    /// <summary>战斗升级检测（FastPoll 每 tick 调用）：等级/灵光点上升即播报。
    /// 2026-08-28 老师方案：等级只升不减、灵光点单调递增（升级/打坐/章节结算才给），
    /// 边缘检测干净。首次进游戏只建基线不播报；读失败（等级 &lt;= 0）跳过本轮不动
    /// 基线，防失败值 0 污染后下轮误报。</summary>
    static void LevelUpCheck()
    {
        if (!GameState.IsInGame) return;
        int level = ReadLevel();
        int talent = ReadTalentPoint();
        if (!_levelBaseReady)
        {
            if (level <= 0) return;   // 首次读失败（玩家不可用），等下一轮
            _lastLevel = level;
            _lastTalent = talent;
            _levelBaseReady = true;
            return;
        }
        if (level <= 0) return;   // 读失败：不动基线
        var parts = new List<string>();
        if (level > _lastLevel)
        {
            parts.Add("等级提升");
            _lastLevel = level;
        }
        if (talent > _lastTalent)
        {
            parts.Add($"灵光点 +{talent - _lastTalent}");
            _lastTalent = talent;
        }
        if (parts.Count == 0) return;
        var text = string.Join("，", parts);
        A11yLog.Info($"[LevelUp] 播报: {text}");
        SpeechHistory.Add(text);   // 复查记录（Ctrl+L）：升级/灵光点属于"获得"
        // 2026-09-23 曾改走排队线；2026-10-01 用户拍板「不排队了」→ 回到抢断式直接开口。
        // 原因：排队线的"被抢断就整句补念一次"会把同一句念两遍（实机见 BM\Battle\DefeatSpeaker.cs
        // 的说明），而升级/灵光点在本 mod 里是"获得"类播报，重复听感比偶尔被掐更烦。
        // 2026-10-07 改走被动播报通道：还是"一次就是一次"，只是改由哨子说什么时候轮下一条。
        PassiveSpeech.Announce(text);
    }

    /// <summary>场景切换/换玩家角色时作废葫芦基线（SceneMonitor 调用，2026-09-09）：
    /// 切图/换 pawn 瞬间新角色的属性绑定未就绪，BloodBottomNum 会读到垃圾值——2026-09-05
    /// 实测 -1、2026-09-09 实测 0（跨图传送土地庙时），旧基线仍在 → 误判"喝了一口"
    /// 播假"剩余X次"。作废后由下一口有效读数静默重建基线（基线建立从不播报），
    /// 垃圾值只会被吸收，不再触发误报。</summary>
    public static void ResetGourdBaseline()
    {
        _gourdBaseReady = false;
        A11yLog.Info("[Gourd] 场景切换/换角色：葫芦基线作废，等待重建");
    }

    /// <summary>喝葫芦检测（FastPoll 每 tick 调用）：剩余饮数下降 = 喝了一口 →
    /// 与上一轮血量/气力差值得回复量 → 播报"回复生命X，回复气力Y，剩余Z次"。
    /// 2026-08-28 老师方案：饮数上升（土地庙/休息补充、葫芦升级）不算喝，只更新
    /// 基线；满血喝（差值 &lt;= 1）不报回复只报剩余；读取异常跳过本轮不动基线。</summary>
    static void GourdDrinkCheck()
    {
        if (!GameState.IsInGame) return;
        var player = WkUtils.GetControlledPawn();
        if (player == null || player.IsDestroyed) return;
        int drink;
        float hp, mp;
        try
        {
            drink = (int)System.Math.Round(BGUFunctionLibraryCS.GetAttrValue(player, EBGUAttrFloat.BloodBottomNum));
            hp = BGUFunctionLibraryCS.GetAttrValue(player, EBGUAttrFloat.Hp);
            mp = BGUFunctionLibraryCS.GetAttrValue(player, EBGUAttrFloat.Mp);
        }
        catch { return; }
        // 饮数不可能为负：-1 = 场景切换/玩家未就绪时 BloodBottomNum 读取失败，
        // 跳过本轮且不动基线，防止切场景误报"剩余-1次"（2026-09-05）
        // 2026-09-09 增补：血量 ≤ 0 同属属性未就绪的垃圾读数——换 pawn 瞬间血条也未同步，
        // 实测切图误报"剩余0次"时 drink=0 且 hp=0（Hp 先同步饮数未同步的边角态由血条守卫兜住）。
        // 活人血量必 > 0（倒地即死亡流程走不到这），真喝葫芦血量必 > 0，此守卫不误伤真实播报。
        if (drink < 0 || hp <= 0f)
        {
            // 跳过日志节流 5s：切换瞬间可能连续多轮垃圾读数，防刷屏
            if (Environment.TickCount - _lastGourdSkipLogTick >= 5000)
            {
                _lastGourdSkipLogTick = Environment.TickCount;
                A11yLog.Info($"[Gourd] 跳过异常读数（属性未就绪）: drink={drink} hp={hp:F0} mp={mp:F0}");
            }
            return;
        }
        if (!_gourdBaseReady)
        {
            _lastBloodBottomNum = drink;
            _lastHp = hp;
            _lastMp = mp;
            _gourdBaseReady = true;
            return;
        }
        if (drink >= _lastBloodBottomNum)
        {
            // 上升/持平：补充或没喝，基线跟随（喝后下一口才能正确差分）
            _lastBloodBottomNum = drink;
            _lastHp = hp;
            _lastMp = mp;
            return;
        }
        // 饮数下降 = 喝了一口
        float hpDiff = hp - _lastHp;
        float mpDiff = mp - _lastMp;
        _lastBloodBottomNum = drink;
        _lastHp = hp;
        _lastMp = mp;
        var parts = new List<string>();
        if (hpDiff > 1f) parts.Add($"回复生命{hpDiff:0}");
        if (mpDiff > 1f) parts.Add($"回复气力{mpDiff:0}");
        parts.Add($"剩余{drink}次");
        var text = string.Join("，", parts);
        A11yLog.Info($"[Gourd] 播报: {text}");
        A11yTolk.Speak(text, interrupt: true);
    }

    // ── 玩家属性读取（打坐快照/差值用；读取路径与游戏 UI 同源，反编译实锤 2026-08-27：
    // GamePlayer.Actor.Progress.XpBind/TalenPointBind、GamePlayer.Base.LevelBind）──
    static int ReadXp()
    {
        try { return GSG.GamePlayer?.Actor?.Progress?.XpBind?.Value ?? 0; }
        catch { return 0; }
    }

    static int ReadLevel()
    {
        try { return GSG.GamePlayer?.Base?.LevelBind?.Value ?? 0; }
        catch { return 0; }
    }

    static int ReadTalentPoint()
    {
        try { return GSG.GamePlayer?.Actor?.Progress?.TalenPointBind?.Value ?? 0; }
        catch { return 0; }
    }

    /// <summary>单页面全量转储：常见文本字段/全字段枚举/掉落槽位/中件/精魄/Award 数据/控件树文本，
    /// 逐行写日志（不打朗读，不干扰正常播报）。</summary>

    /// <summary>UIDropSpecial 视图绑定检测：视图字段 TxtName 从占位（"名字名字"）变为真实
    /// 物品名即视为绑定完成（探针实锤：激活瞬间占位，~6s 后绑定；绑定前不朗读防残留垃圾）。
    /// 2026-08-12 修复：原 `vi is UUserWidget` 类型检查恒失败 → 绑定检测恒 false、视图文本
    /// 从未朗读；改纯反射读取（ReadFieldText 不依赖 vi 的具体类型）。</summary>
    static bool IsDropSpecialViewBound(GSUIPage page)
    {
        try
        {
            var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                        | System.Reflection.BindingFlags.Instance;
            var vi = ReflectCache.FieldValue(page, "DropSpecial");
            if (vi == null) return false;
            var vName = ReadFieldText(vi, flags, "TxtName");
            if (string.IsNullOrEmpty(vName) || vName.Contains("名字名字")) return false;
            return true;
        }
        catch { return false; }
    }

    /// <summary>轮询兜底（SceneMonitor.OnTick 每秒调用）：热重载后已在页面时补播；离开后复位。
    /// 掉落朗读（UIMDropMain 常驻页无激活事件）与教学弹窗晚绑定（视图字段 6s 后才填充）
    /// 都靠 Poll 持续重试——TryAnnounce 用内容 diff 防重，无内容时静默。
    /// 2026-08-12 追加：高频轮询由本类 Start() 自管（200ms），此方法保留仅为与
    /// SceneMonitor.OnTick 的既有调用兼容（2s 兜底，不影响主路径）。</summary>
    public static void Poll()
    {
        try
        {
            FastPoll();
        }
        catch { }
    }

    /// <summary>查找正在显示的教学弹窗页面实例。
    /// 2026-08-11 修复：DropSpecial 等弹窗不在页面栈（栈顶是战斗主界面），必须用 GetAllShowingPage
    /// 遍历所有显示中的页面（探针实锤：弹窗打开时 GetStackTopUIPage 返回 UIBattleMainCon）。
    /// 2026-08-12 修复：优先返回"最近激活"的弹窗页（事件通道的准确信号）——常驻页
    /// UIMDropMain/UIAward 恒在显示列表，按遍历顺序会抢在所有真实弹窗前面，导致读不到。
    /// 2026-08-12 追加：真实弹窗（非 MDropMain/Award）最高优先——常驻页激活成对晚到，
    /// 会覆盖 _lastActivatedId 把真实弹窗挤掉；真实弹窗兜底遍历也跳过常驻页。
    /// 2026-08-12 追加：无文本页（AnimShowBlock 动画容器）全部路径跳过——它激活后长时间
    /// 留在显示列表且无文本，抢在 MDropMain 前面会让掉落朗读延迟到它离开列表为止。</summary>
    static GSUIPage? FindPopupPage()
    {
        try
        {
            var mgr = GSG.UIMgr;
            if (mgr == null) return null;
            var pages = mgr.GetAllShowingPage();
            if (pages != null)
            {
                // 1) 最高优先：最近激活的真实弹窗（非 MDropMain/Award，还在显示中才算）
                if (_lastRealPopupId.HasValue)
                {
                    foreach (var p in pages)
                    {
                        if (p != null && p.PageID == _lastRealPopupId.Value
                            && !_noTextPages.Contains((EnPageID)p.PageID)) return p;
                    }
                }
                // 2) 其次：最近激活的弹窗页——跳过常驻页（2026-08-12 实测：MDropMain/Award
                //    恒在显示列表且成对激活，最后激活的是 Award，_lastActivatedId 命中它则
                //    恒返回空文本的 Award，掉落朗读（数据在 MDropMain）永远轮不到 → 饿死，
                //    日志现象：采集紫芝全程无播报。常驻页走 4) 兜底。
                if (_lastActivatedId.HasValue)
                {
                    foreach (var p in pages)
                    {
                        if (p == null) continue;
                        if (_noTextPages.Contains((EnPageID)p.PageID)) continue;
                        if (_residentPages.Contains((EnPageID)p.PageID)) continue;
                        if (p.PageID == _lastActivatedId.Value) return p;
                    }
                }
                // 3) 兜底：遍历第一个非常驻弹窗页（防常驻页抢走真实弹窗）
                foreach (var p in pages)
                {
                    if (p == null) continue;
                    if (_noTextPages.Contains((EnPageID)p.PageID)) continue;
                    if (_popupPages.Contains((EnPageID)p.PageID) && !_residentPages.Contains((EnPageID)p.PageID)) return p;
                }
                // 4) 兜底：遍历任意弹窗页（常驻页——拾取朗读事件路径兜底）。
                //    优先 MDropMain：掉落物品数据在它上面（DropItemList），Award 恒空——
                //    若先命中 Award 则掉落朗读永远读不到（2026-08-12 实测：采集紫芝全程无播报）
                //    2026-08-27 修复降频失效（老师核实确认的 bug）：MDropMain/Award 恒在显示列表，
                //    无在用掉落内容时视为无弹窗（continue）→ FindPopupPage 返回 null →
                //    FastPoll 的"连续 10 次没弹窗 → 降到 1s"（_emptyMissCount）才能真正触发。
                foreach (var p in pages)
                {
                    if (p == null) continue;
                    if (_noTextPages.Contains((EnPageID)p.PageID)) continue;
                    if ((EnPageID)p.PageID == EnPageID.MDropMain && _popupPages.Contains((EnPageID)p.PageID))
                    {
                        if (HasActiveDropContent(p)) return p;
                        continue;   // 常驻页无掉落内容 = 无弹窗（降频可生效）
                    }
                }
                foreach (var p in pages)
                {
                    if (p == null) continue;
                    if (_noTextPages.Contains((EnPageID)p.PageID)) continue;
                    if (_popupPages.Contains((EnPageID)p.PageID))
                    {
                        if (_residentPages.Contains((EnPageID)p.PageID))
                        {
                            if (HasActiveDropContent(p)) return p;   // 常驻页有内容才算弹窗（2026-08-27）
                            continue;
                        }
                        return p;
                    }
                }
            }
            // 兜底：栈顶（普通弹窗在栈内的情况）
            var top = mgr.GetStackTopUIPage();
            if (top != null && _popupPages.Contains((EnPageID)top.PageID)
                && !_noTextPages.Contains((EnPageID)top.PageID)) return top;
        }
        catch { }
        return null;
    }

    /// <summary>常驻掉落页（UIMDropMain/UIAward）是否有在用掉落内容（轻量检查，无副作用）。
    /// 2026-08-27 降频修复：常驻页恒在显示列表，无内容时视为无弹窗 → FindPopupPage 返回 null
    /// → FastPoll 的空闲降频（连续 10 次没弹窗降到 1s）才能真正触发。</summary>
    static bool HasActiveDropContent(GSUIPage page)
    {
        try
        {
            var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                        | System.Reflection.BindingFlags.Instance;
            // 掉落组：任一槽位在用（ShowState=="Show" 或 IsShow）
            var list = EnumerateFieldList(page, flags, "DropItemList");
            foreach (var e in list)
            {
                if (e is not UnrealEngine.UMG.UWidget ew || !ew.IsValidLowLevel()) continue;
                if (ReadFieldText(ew, flags, "ShowState") == "Show") return true;
                if (ReadBoolField(ew, flags, "IsShow")) return true;
            }
            // 中件掉落（灵蕴大额/特殊物品）
            var mid = ReflectCache.FieldValue(page, "DropMiddleItem");
            if (mid != null && ReadFieldTextHierarchy(mid, flags, "ShowState") == "Show") return true;
            // 精魄
            var sp = ReflectCache.FieldValue(page, "SpiritItem");
            if (sp != null && ReadIntField(sp, flags, "CurItemID") > 0) return true;
        }
        catch { }
        return false;
    }

    static void TryAnnounce()
    {
        var page = FindPopupPage();
        if (page == null) return;
        // 掉落组（UIMDropMain）不在这里读：由 <see cref="DropPoll"/> 单独负责
        // （2026-09-28 回退到最原始的面板路 + 横幅让路：横幅在屏上就把话攒着，等横幅消失再念）。
        // 这里保留早退：避免 BuildText 走通用字段兜底把面板文字又念一遍（重复播报）。
        if ((EnPageID)page.PageID == EnPageID.MDropMain) return;
        var text = BuildText();
        if (string.IsNullOrEmpty(text))
        {
            // 无内容：展示结束（掉落组复位——同内容新掉落重新朗读，2026-08-12 用户反馈
            // 连续采集同药材只读第一次）或内容未绑定（教学弹窗晚绑定，Poll 下轮再试）
            // 2026-09-20 追加诊断：白名单弹窗页"明明在显示却一直读不到文本"原来完全静默
            // （再入轮回弹窗一字不念、日志也没有任何痕迹）→ 节流 3s 留一条痕，便于区分
            // "页面没被轮询看见"与"看见了但字段读空"。
            if (Environment.TickCount - _lastEmptyTextDiagTick >= 3000)
            {
                _lastEmptyTextDiagTick = Environment.TickCount;
                A11yLog.Info($"[Popup] 页面 {page.GetType().Name} (ID={page.PageID}) 在显示中但未读到文本（字段/控件树皆空）");
            }
            _lastSeenText = null;
            return;
        }
        // 内容未绑定：读到处设计器占位符（"标题"/"引导文本本本本"/DropSpecial 残留"名字名字"等）
        // → 不设防重，等 Poll 重试（2026-08-12 重写：原 500ms×4 次重试预算不够 DropSpecial
        // 视图字段 6s 绑定，超时后永久防重 → 弹窗显示后永远不读）
        if (IsPlaceholder(text))
        {
            _lastSeenText = null;
            return;
        }
        if (text == _lastSeenText) return;   // 内容没变 → 不重读（防轮询刷屏）
        // 界面提示去重（2026-09-27）：阻塞式提示页（ID=40）的文字两条路都能拿到——CommTipsSpeaker
        // 挂 GSB1UIUtil.ShowCommTips 拿的是**调用时的 FText 原话**（提示刚发出就念），本类读的是
        // 页面控件树（下一轮轮询才看到）。谁先念都会记在它那儿，这里问一句，防同一条念两遍。
        if (CommTipsSpeaker.WasJustAnnounced(text)) { _lastSeenText = text; return; }
        _lastSeenText = text;
        A11yLog.Info($"[Popup] 朗读: {text}");
        // 复查记录（Ctrl+L）：只记"游戏自己冒出来的弹窗"（掉落面板/奖励/特殊掉落/教学弹窗等）。
        // 页面名、按键触发的详情朗读、喝葫芦回复都不走这里，按用户要求一律不记。
        SpeechHistory.Add(text);
        // 2026-10-07 改走被动播报通道：游戏自己弹出来的东西＝被抢断就再也听不到的"被动播报"
        PassiveSpeech.Announce(text);
    }

    // ─────────────── 掉落面板朗读（2026-08-12 建 → 2026-09-21 停用 → 2026-09-28 回退重启）───────────────
    // 这一串就是 2026-09-21 随"改到数据侧"删掉的那套（git show 76503a0^:csharp/WkAccess/BM/UI/PopupSpeaker.cs），
    // 2026-09-28 用户拍板"换回第一个最原始的那个"原样捞回，只改了开口时机：
    // 原来抓到就念（横幅在屏上时会因 FindPopupPage 排在横幅后面而**整段不执行** ＝ 饿死），
    // 现在改成"抓"与"念"两步分开——抓不看 FindPopupPage（每 tick 都抓），念要等横幅消失。

    /// <summary>掉落面板轮询（FastPoll 每 tick 调）：① 抓（面板上有新东西就记进待念队列，一个字不念）；
    /// ② 念（没有横幅挡着才开口）。**不依赖 FindPopupPage**——老版饿死就死在这一步。</summary>
    static void DropPoll()
    {
        try
        {
            var page = FindDropPage();
            // 只在"面板上确实有在用内容"时抓（常驻页恒在显示列表，空转抓一遍会刷诊断日志）
            if (page != null && HasActiveDropContent(page)) CollectDropGains(page);
            FlushPendingDropSpeech();   // 面板没了也要走这一步（攒着的还得念）
        }
        catch { }
    }

    /// <summary>找常驻的掉落页 UIMDropMain(16) 实例（它恒在显示列表里，不靠激活事件）。</summary>
    static GSUIPage? FindDropPage()
    {
        try
        {
            var pages = GSG.UIMgr?.GetAllShowingPage();
            if (pages == null) return null;
            foreach (var p in pages)
            {
                if (p == null) continue;
                if ((EnPageID)p.PageID == EnPageID.MDropMain) return p;
            }
        }
        catch { }
        return null;
    }

    /// <summary>屏幕上有没有"真横幅/真弹窗"在显示（教学横幅 GuideNormal、阻塞提示、习得卡片、
    /// 再入轮回引导……）。常驻页（掉落/奖励页）与无文本动画容器不算——它们恒在列表里。
    /// 掉落要念的话就等它消失（2026-09-28 用户定的规矩）。</summary>
    static bool IsBannerShowing()
    {
        try
        {
            var pages = GSG.UIMgr?.GetAllShowingPage();
            if (pages == null) return false;
            foreach (var p in pages)
            {
                if (p == null) continue;
                var id = (EnPageID)p.PageID;
                if (!_popupPages.Contains(id)) continue;
                if (_residentPages.Contains(id)) continue;   // 掉落/奖励常驻页不算横幅
                if (_noTextPages.Contains(id)) continue;     // 无文本动画容器不算
                return true;
            }
        }
        catch { }
        return false;
    }

    /// <summary>把待念队列念出去（横幅消失后）。攒着不念的这段时间里，复查记录（Ctrl+L）也一起压后——
    /// 念和记同时发生，翻回来看到的顺序才和听到的一致。</summary>
    static void FlushPendingDropSpeech()
    {
        if (_pendingDropSpeech.Count == 0) return;
        if (IsBannerShowing())
        {
            // 横幅还在屏上 → 压着，等它走（不是等多少秒）
            if (Environment.TickCount - _pendingSince < DropHoldGuardMs) return;
            if (Environment.TickCount - _lastHoldGuardLogTick >= 3000)   // 防哑巴保险（正常走不到）
            {
                _lastHoldGuardLogTick = Environment.TickCount;
                A11yLog.Warning($"[Popup] 掉落攒稿压了 {DropHoldGuardMs / 1000} 秒仍有横幅在屏上，先念（防哑巴保险）");
            }
        }
        var text = string.Join("。", _pendingDropSpeech);
        _pendingDropSpeech.Clear();
        _pendingSince = 0;
        A11yLog.Info($"[Popup] 朗读: {text}");
        SpeechHistory.Add(text);
        // 2026-10-07 改走被动播报通道：掉落整段攒在这儿一起念，最怕的就是刚开口被别的播报抢断
        // （2026-09-23 实机：开口 23 毫秒后被「已击败」掐掉）。走哨子后它念完才轮到下一条被动播报。
        PassiveSpeech.Announce(text);
    }

    /// <summary>面板抓取（原 HandleDropAnnounce，2026-09-28 回退时拆成"抓"与"念"两步）：
    /// 只记新增物品；槽位播完退场（物品减少）不重记；槽位未在用（Min/HideComplete）时移除其键，
    /// 槽位复用后同物品可再记（连续采同种药材场景）。全空时集合自然清空。</summary>
    static void CollectDropGains(GSUIPage page)
    {
        try
        {
            var keys = BuildDropItemKeys(page);
            if (keys.Count == 0) return;   // 无在用槽位（_announcedDropKeys 已在 BuildDropItemKeys 内清理）
            foreach (var k in keys)
            {
                if (!_announcedDropKeys.Add(k)) continue;   // 已抓过 → 跳过（Add 返回 false）
                if (_pendingDropSpeech.Count == 0) _pendingSince = Environment.TickCount;
                _pendingDropSpeech.Add(k.Substring(k.IndexOf('|') + 1));   // 剥掉"槽位索引|"前缀
            }
        }
        catch { }
    }

    /// <summary>读取 UIMDropMain 当前在用槽位的掉落键列表（"槽位索引|获得名×N"）。
    /// 2026-08-12 从 BuildText 的 UIMDropMain 分支抽出，供掉落组独立防重使用；
    /// 未在用槽位（Min/HideComplete）同时从 _announcedDropKeys 移除对应键。</summary>
    static List<string> BuildDropItemKeys(GSUIPage page)
    {
        var keys = new List<string>();
        try
        {
            var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                        | System.Reflection.BindingFlags.Instance;
            var list = EnumerateFieldList(page, flags, "DropItemList");
            // 2026-08-14 诊断：DropItemList 枚举为空（字段名变化/结构不同）时留痕——
            // 仙藤采摘无播报排查：枚举为空 = 掉落数据在别的字段/路径（UIDropSpecial 等），
            // 与"槽位未 Show"是两种原因，日志区分便于定位。
            if (list.Count == 0)
            {
                if (Environment.TickCount - _lastDropNameDiagTick > 5000)
                {
                    _lastDropNameDiagTick = Environment.TickCount;
                    A11yLog.Warning($"[Popup] UIMDropMain DropItemList 枚举为空（掉落数据可能走其他展示路径）");
                }
            }
            for (int i = 0; i < list.Count; i++)
            {
                var e = list[i];
                if (e is not UnrealEngine.UMG.UWidget ew || !ew.IsValidLowLevel())
                {
                    RemoveKeyByPrefix($"s{i}|");
                    continue;
                }
                // 池中槽位复用，只读在用条目（探针实锤 2026-08-12：在用槽位 ShowState="Show"，
                // 未用槽位 "Min"、播完 "HideComplete"；IsShow 字段未实测可靠）
                var state = ReadFieldText(ew, flags, "ShowState");
                if (state != "Show" && !ReadBoolField(ew, flags, "IsShow"))
                {
                    // 槽位未在用/播完：移除该槽位的已抓键（复用后重新播报——
                    // 连续采同种药材：上一件播完清键，新掉落同物品可再播）
                    // 2026-09-28 修：键的实际格式是 "s{槽位}|{获得名×N}"（见本方法 keys.Add），
                    // 原来按 "s{槽位}" 精确删永远匹配不上 → 键只进不出（集合无限膨胀）+ 槽位复用后
                    // 同物品不再播报。改按前缀删（"s1|" 不会误伤 "spirit|" 等其它前缀）。
                    RemoveKeyByPrefix($"s{i}|");
                    continue;
                }
                // 2026-08-14 诊断：槽位状态异常（非 Show/Min/HideComplete 的未知值）也要留痕——
                // 仙藤采摘无播报排查：若状态是未知字符串（"None"/空等），这里静默跳过会让人
                // 以为掉落没发生；打一条 5 秒节流日志便于定位。
                if (state != "Show" && state != "Min" && state != "HideComplete")
                {
                    if (Environment.TickCount - _lastDropNameDiagTick > 5000)
                    {
                        _lastDropNameDiagTick = Environment.TickCount;
                        A11yLog.Warning($"[Popup] 掉落槽位状态异常: State='{state}' IsShow={ReadBoolField(ew, flags, "IsShow")} CurItemID={ReadIntField(ew, flags, "CurItemID")}（未知状态，按在用处理）");
                    }
                }
                var nm = ReadFieldText(ew, flags, "TxtName");
                if (string.IsNullOrEmpty(nm))
                {
                    int id = ReadIntField(ew, flags, "CurItemID");
                    if (id > 0) nm = BagItemTracker.ResolveItemName(id);
                }
                if (string.IsNullOrEmpty(nm))
                {
                    // 2026-08-12 诊断：在用条目读不出物品名（采集"土地婆炼丹材料"未播报排查）
                    if (Environment.TickCount - _lastDropNameDiagTick > 5000)
                    {
                        _lastDropNameDiagTick = Environment.TickCount;
                        A11yLog.Warning($"[Popup] 掉落条目读不出物品名: State={state} IsShow={ReadBoolField(ew, flags, "IsShow")} CurItemID={ReadIntField(ew, flags, "CurItemID")}");
                    }
                    continue;
                }
                // 数量：TxtNum 文本（"×2"/"2"）优先，读不到用 AllIncreaseNum 兜底；
                // 数量为 1 也播报（×1）——2026-08-12 用户反馈：掉 1 颗时只念"获得龙胆"，
                // 听不出是否漏报数量
                string? num = null;
                var numTxt = ReadFieldText(ew, flags, "TxtNum");
                if (!string.IsNullOrEmpty(numTxt)) num = numTxt;
                else
                {
                    float inc = ReadFloatField(ew, flags, "AllIncreaseNum");
                    if (inc > 0) num = inc.ToString("0.##");
                }
                string text;
                if (num != null)
                {
                    // 清理"×"/"x"前缀后统一拼"×N"（TxtNum 可能自带乘号，原拼接出"××2"）
                    var n = num.Trim().TrimStart('×', 'x', 'X');
                    text = n.Length > 0 ? $"获得{nm}×{n}" : $"获得{nm}";
                }
                else
                {
                    text = $"获得{nm}";
                }
                keys.Add($"s{i}|{text}");
            }

            // ── 中件/精魄掉落（2026-08-14 补）：开宝箱等获得灵蕴大额/特殊物品走
            // DropMiddleItem（GainPerformance=Small）、精魄走 SpiritItem（ItemType==1），
            // 原只读 DropItemList（GainPerformance=Min）→ 宝箱/精魄掉落漏报。──
            AddMiddleDropKey(page, flags, keys);
            AddSpiritDropKey(page, flags, keys);
        }
        catch { }
        return keys;
    }

    /// <summary>中件掉落键（DropMiddleItem：GainPerformance=Small 的单件展示——灵蕴大额/特殊物品，
    /// 2026-08-14 补：开宝箱获得灵蕴等走此通道，原只读 DropItemList 漏报）。
    /// 展示中（ShowState==Show）读 CurItemData（ItemOne 的 id_/num_），未展示时移除其键。</summary>
    static void AddMiddleDropKey(GSUIPage page, System.Reflection.BindingFlags flags, List<string> keys)
    {
        try
        {
            var mid = ReadField(page, flags, "DropMiddleItem");
            if (mid == null) { RemoveKeyByPrefix("mid|"); return; }

            // ShowState 在基类 BI_DropAdvanceCS（protected），沿继承链读
            var state = ReadFieldTextHierarchy(mid, flags, "ShowState");
            if (state != "Show") { RemoveKeyByPrefix("mid|"); return; }

            var cur = ReadField(mid, flags, "CurItemData");   // ItemOne 结构体（装箱）
            int id = ReadIntField(cur, flags, "id_");
            if (id <= 0) { RemoveKeyByPrefix("mid|"); return; }
            int num = ReadIntField(cur, flags, "num_");

            var nm = BagItemTracker.ResolveItemName(id);
            if (string.IsNullOrEmpty(nm)) { RemoveKeyByPrefix("mid|"); return; }

            keys.Add($"mid|{BuildGainText(nm!, num)}");
        }
        catch { }
    }

    /// <summary>精魄掉落键（SpiritItem：ItemType==1 精魄，2026-08-14 补）。
    /// 读 CurItemID（Reset 时清 0，非 0 即展示中）→ 精魄名 + AllIncreaseNum 累计数量。</summary>
    static void AddSpiritDropKey(GSUIPage page, System.Reflection.BindingFlags flags, List<string> keys)
    {
        try
        {
            var sp = ReadField(page, flags, "SpiritItem");
            if (sp == null) { RemoveKeyByPrefix("spirit|"); return; }

            int id = ReadIntField(sp, flags, "CurItemID");
            if (id <= 0) { RemoveKeyByPrefix("spirit|"); return; }

            var nm = BagItemTracker.ResolveSoulSkillName(id) ?? BagItemTracker.ResolveItemName(id);
            if (string.IsNullOrEmpty(nm)) { RemoveKeyByPrefix("spirit|"); return; }

            int num = (int)ReadFloatField(sp, flags, "AllIncreaseNum");
            keys.Add($"spirit|{BuildGainText(nm!, num)}");
        }
        catch { }
    }

    /// <summary>获得文本：数量&gt;1 拼"×N"，否则只报"获得名字"（与 DropItemList 分支同语义）。</summary>
    static string BuildGainText(string name, int num)
        => num > 1 ? $"获得{name}×{num}" : $"获得{name}";

    /// <summary>按前缀移除已抓键（中件/精魄展示结束时清键，下次同物品可再记）。</summary>
    static void RemoveKeyByPrefix(string prefix)
    {
        try
        {
            var toRemove = new List<string>();
            foreach (var k in _announcedDropKeys)
                if (k.StartsWith(prefix, StringComparison.Ordinal)) toRemove.Add(k);
            foreach (var k in toRemove) _announcedDropKeys.Remove(k);
        }
        catch { }
    }

    /// <summary>沿继承链取字段**原始值**（2026-09-20）：ReflectCache.FieldValue 只查对象自身类型，
    /// private 基类字段取不到（`Type.GetField` 不返回基类 private）——UINewGamePlusGuide 这类
    /// "空壳子类 + 基类持 private 字段"的页面必须逐层 BaseType 找 FieldInfo。
    /// 找不到返回 null。</summary>
    static object? FieldValueHierarchy(object? obj, string name)
    {
        if (obj == null) return null;
        try
        {
            for (var t = obj.GetType(); t != null; t = t.BaseType)
            {
                var f = ReflectCache.Field(t, name);
                if (f == null) continue;
                return f.GetValue(obj);
            }
        }
        catch { }
        return null;
    }

    /// <summary>控件是否"没在显示"（Collapsed/Hidden，2026-09-20）。非 UWidget / 读不到可见性时
    /// 一律按"在显示"处理（放行），避免误吞真实文本。</summary>
    static bool IsWidgetHidden(object? v)
    {
        if (v is not UnrealEngine.UMG.UWidget w || !w.IsValidLowLevel()) return false;
        try
        {
            var vis = w.GetVisibility();
            return vis == UnrealEngine.UMG.ESlateVisibility.Collapsed
                   || vis == UnrealEngine.UMG.ESlateVisibility.Hidden;
        }
        catch { return false; }
    }

    /// <summary>沿继承链按字段名读文本（2026-08-14：BI_DropMiddleItemCS.ShowState 声明在基类
    /// BI_DropAdvanceCS，GetField 默认不搜基类 → 逐层 BaseType 查找；每层类型走 ReflectCache 缓存）。</summary>
    static string? ReadFieldTextHierarchy(object? obj, System.Reflection.BindingFlags flags, string name)
    {
        try
        {
            for (var t = obj?.GetType(); t != null; t = t.BaseType)
            {
                var f = ReflectCache.Field(t, name);
                if (f == null) continue;
                var v = f.GetValue(obj);
                if (v is UnrealEngine.UMG.UTextBlock tb) return tb.GetText()?.ToString();
                if (v is UnrealEngine.UMG.UWidget w && w.IsValidLowLevel()) return ReadWidgetText(w);
                if (v is UObject) return null;
                var s = v?.ToString();
                if (!string.IsNullOrEmpty(s)) return s;
            }
        }
        catch { }
        return null;
    }

    /// <summary>占位文本特征：UMG 设计器默认占位（标题/引导文本本本本/Text Block/None）。</summary>
    static bool IsPlaceholder(string text)
    {
        return text.Contains("引导文本") || text.Contains("Text Block")
               || text.Contains("None") || text.Trim() == "标题";
    }

    /// <summary>组装弹窗文本：① 按名字读常见字段 → ② 枚举 UWidget 字段兜底 → ③ WidgetTree 递归兜底（文本在深层容器时）。
    /// 清理富文本后拼接；去重（同文本只读一次）。</summary>
    static string? BuildText()
    {
        try
        {
            var topPage = FindPopupPage();
            if (topPage == null) return null;

            var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                        | System.Reflection.BindingFlags.Instance;
            var parts = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);

            // 1) 按常见命名读（找不到再沿继承链逐层找，2026-09-20）：
            //    弹窗常写成"空壳子类 + 基类持字段"（实锤：UINewGamePlusGuide : UIGuidePopbox 零字段，
            //    TxtTitle/TxtGuide/TxtInputGuide 全在基类且是 private）。ReflectCache.FieldValue 走
            //    Type.GetField，private 基类字段不会被返回 → 子类页面恒读空、一个字不念。
            //    逐层 BaseType 拿 FieldInfo 就能读到（与 ReadFieldTextHierarchy 同法）。
            foreach (var fn in _fieldNames)
            {
                // 折叠/隐藏的控件＝本次没显示 → 不念。防"页面复用残留"：UIGuidePopbox 复用同一个
                // 页面实例，本次节点若没有按键引导（InputAction 空），游戏只把 TxtInputGuide
                // Collapsed 掉、**不清文本**（ILSpy 实锤 UpdatePageContent）——照读会念出上一次
                // 弹窗的旧串。「再入轮回」节点正好没有 InputAction（FUStGuideNodeDesc 实锤）。
                if (IsWidgetHidden(FieldValueHierarchy(topPage, fn))) continue;
                var t = ReadFieldText(topPage, flags, fn)
                        ?? ReadFieldTextHierarchy(topPage, flags, fn);
                if (!string.IsNullOrEmpty(t)) AddPart(parts, seen, t!);
            }

            // 2) 枚举所有 UWidget 字段读文本（跳过已读字段，防装饰文本刷屏限制长度；
            //    字段表按类型缓存，2026-08-27）
            var allFields = ReflectCache.InstanceFields(topPage.GetType());
            if (allFields != null)
            {
                foreach (var f in allFields)
                {
                    object? v = null;
                    try { v = f.GetValue(topPage); } catch { continue; }
                    if (v is not UnrealEngine.UMG.UWidget w || w == null || !w.IsValidLowLevel()) continue;
                    var t = ReadWidgetText(w);
                    if (string.IsNullOrEmpty(t)) continue;
                    AddPart(parts, seen, t!);
                }
            }

            // 2.5) UIDropSpecial 特例：真实文本在视图（DropSpecial 字段 = VIDropSpecial）的字段里——
            //      （2026-08-12 实测修正：视图字段 TxtName=物品名/TxtType=类型/TxtDetail=描述，
            //      定身法教学弹窗实测：绑定前 TxtName="名字名字"占位/TxtDetail=上一物品残留
            //      "每秒额外回复2点体力"，绑定后 TxtName="定身法"/TxtDetail="将手一指，便将对手
            //      定在原地，动弹不得"——字段才是真实文字；视图控件树拿不到根（GetRootWidget/
            //      WidgetTree 反射恒 null，F2 探针 2026-08-12 实证），树内"确定"按钮暂不可读）
            if (topPage.GetType().Name == "UIDropSpecial")
            {
                try
                {
                    var vi = ReflectCache.FieldValue(topPage, "DropSpecial");
                    if (vi != null)
                    {
                        // 视图字段文本（2026-08-12 实锤：激活瞬间是上一物品残留+占位符，
                        // 绑定后才是当前物品；TxtName 占位"名字名字"= 未绑定，整段跳过防残留垃圾
                        // ——未绑定时 BuildText 结果为空，TryAnnounce 不设防重，Poll 持续重试到绑定）。
                        // 2026-08-12 修复：原 `vi is UUserWidget` 类型检查从未成立（F2 探针实证
                        // IsUserWidget=False 且 IsValid=False，但字段反射读取正常），改纯反射读取
                        var vName = ReadFieldText(vi, flags, "TxtName");
                        if (vName != null && !vName.Contains("名字名字"))
                        {
                            var vType = ReadFieldText(vi, flags, "TxtType");
                            var vDetail = ReadFieldText(vi, flags, "TxtDetail");
                            if (!string.IsNullOrEmpty(vName)) AddPart(parts, seen, vName!);
                            if (!string.IsNullOrEmpty(vType)) AddPart(parts, seen, vType!);
                            if (!string.IsNullOrEmpty(vDetail)) AddPart(parts, seen, vDetail!);
                        }
                    }
                }
                catch (Exception ex) { A11yLog.Warning($"[Popup] 视图字段枚举异常: {ex.Message}"); }
            }

            // 2.6) UIGuideNormal（普通引导教学弹窗）特例：页面字段只有 GuideItemRef(UUserWidget)/
            //      GuideItemDic(字典，值为视图控件)，常见字段命名读不到、页面控件树里也没有——
            //      真实文本在引导条目控件的控件树里（2026-08-12 实锤：教学弹窗从未朗读成功，
            //      日志恒为"页面打开但未读到文本: UIGuideNormal"，如"重棍蓄力/定身法"教学）。
            //      GuideItemRef 指向当前显示的条目；GuideItemDic 覆盖全部条目（含未显示的），逐一遍历。
            if (topPage.GetType().Name == "UIGuideNormal")
            {
                try
                {
                    var refV = ReflectCache.FieldValue(topPage, "GuideItemRef");
                    if (refV is UnrealEngine.UMG.UUserWidget item && item.IsValidLowLevel())
                    {
                        var root = WidgetTreeDumper.GetWidgetTreeRoot(item);
                        if (root != null && root.IsValidLowLevel())
                            DumpTreeTexts(root, 0, 14, parts, seen);
                    }
                    var dicV = ReflectCache.FieldValue(topPage, "GuideItemDic");
                    if (dicV is System.Collections.IDictionary dic)
                    {
                        foreach (var v in dic.Values)
                        {
                            if (v is UnrealEngine.UMG.UUserWidget uvw && uvw.IsValidLowLevel())
                            {
                                var r = WidgetTreeDumper.GetWidgetTreeRoot(uvw);
                                if (r != null && r.IsValidLowLevel())
                                    DumpTreeTexts(r, 0, 14, parts, seen);
                            }
                            else if (v is UnrealEngine.UMG.UWidget w && w.IsValidLowLevel())
                            {
                                var t = ReadWidgetText(w);
                                if (!string.IsNullOrEmpty(t)) AddPart(parts, seen, t!);
                            }
                        }
                    }
                    // 字典可能是游戏包装（GSUIBiList 等）：枚举 Values/Value/List/ItemList 属性兜底
                    else if (dicV != null)
                    {
                        foreach (var pn in new[] { "Values", "Value", "List", "ItemList" })
                        {
                            var inner = ReflectCache.PropValue(dicV, pn);
                            if (inner is not System.Collections.IEnumerable ien || inner is string) continue;
                            foreach (var e in ien)
                            {
                                if (e is not UnrealEngine.UMG.UWidget ew || !ew.IsValidLowLevel()) continue;
                                if (ew is UnrealEngine.UMG.UUserWidget euvw)
                                {
                                    var r = WidgetTreeDumper.GetWidgetTreeRoot(euvw);
                                    if (r != null && r.IsValidLowLevel())
                                        DumpTreeTexts(r, 0, 14, parts, seen);
                                }
                                else
                                {
                                    var t = ReadWidgetText(ew);
                                    if (!string.IsNullOrEmpty(t)) AddPart(parts, seen, t!);
                                }
                            }
                            break;
                        }
                    }
                }
                catch { }
            }

            // 2.7) 特殊掉落/习得展示数据读取（UIDropSpecial 专用，2026-08-11 用户需求）。
            // 掉落/获得展示（UIMDropMain）不在这里读：由 <see cref="DropPoll"/> 单独负责
            // （2026-09-28 回退到最原始的面板朗读），TryAnnounce 对 MDropMain 直接早退。
            // 此处仅 UIDropSpecial 的数据路径：
            // 数据/文本在视图（DropSpecial 字段 = VIDropSpecial）上——页面实例 CurItemID 恒 0
            // （F2 探针 2026-08-12 实证），视图 CurItemID=5101 才是真值。激活瞬间数据可能未就绪
            // → 空文本不设防重，Poll 持续重试。
            try
            {
                var pageName = topPage.GetType().Name;
                if (pageName == "UIDropSpecial")
                {
                    object? vi = ReflectCache.FieldValue(topPage, "DropSpecial");

                    // UIDropSpecial：视图已绑定（真实卡片文本）时跳过数据路径——数据路径拼
                    // "获得XX"与卡片名重复（"获得定身法。定身法…"），绑定后只读卡片文本本身
                    // （2026-08-12）；未绑定（晚绑定窗口）时数据路径兜底，玩家至少听到"获得XX"。
                    bool dsViewBound = IsDropSpecialViewBound(topPage);

                    // ② 特殊掉落（SpecialItemList：物品 ID 列表，页面或视图字段）
                    if (!dsViewBound)
                    {
                        var spList = EnumerateFieldList(topPage, flags, "SpecialItemList");
                        if (spList.Count == 0 && vi != null) spList = EnumerateFieldList(vi, flags, "SpecialItemList");
                        foreach (var e in spList)
                        {
                            int id = ReadIntField(e, flags, "ItemId");
                            if (id <= 0) id = ReadIntField(e, flags, "_ItemId");
                            if (id <= 0) id = ReadIntField(e, flags, "Id");
                            if (id > 0)
                            {
                                var nm = BagItemTracker.ResolveItemName(id);
                                if (!string.IsNullOrEmpty(nm)) AddPart(parts, seen, $"获得{nm}");
                            }
                        }

                        // ③ 当前物品（UIDropSpecial 视图 CurItemID 兜底）
                        int curId = ReadIntField(topPage, flags, "CurItemID");
                        if (curId <= 0 && vi != null) curId = ReadIntField(vi, flags, "CurItemID");
                        if (curId > 0)
                        {
                            var nm = BagItemTracker.ResolveItemName(curId);
                            if (!string.IsNullOrEmpty(nm))
                            {
                                int num2 = ReadIntField(topPage, flags, "CurItemNum");
                                if (num2 <= 0 && vi != null) num2 = ReadIntField(vi, flags, "CurItemNum");
                                AddPart(parts, seen, num2 > 1 ? $"获得{nm}×{num2}" : $"获得{nm}");
                            }
                        }
                    }
                }
                if (pageName == "UIAward")
                {
                    foreach (var e in EnumerateFieldList(topPage, flags, "ItemList"))
                    {
                        int id = ReadIntField(e, flags, "ItemId");
                        if (id <= 0) id = ReadIntField(e, flags, "_ItemId");
                        if (id <= 0) id = ReadIntField(e, flags, "Id");
                        if (id > 0)
                        {
                            var nm = BagItemTracker.ResolveItemName(id);
                            if (!string.IsNullOrEmpty(nm)) AddPart(parts, seen, $"获得{nm}");
                        }
                    }
                    // AwardData.AwardList（GSUIBiProp 包装，值可能是 List）——解包遍历
                    var award = ReflectCache.FieldValue(topPage, "AwardData");
                    var awardList = ReflectCache.FieldValue(award, "AwardList");
                    var awardListVal = ReflectCache.PropValue(awardList, "Value");
                    if (awardListVal is System.Collections.IEnumerable aen)
                    {
                        foreach (var e in aen)
                        {
                            int id = ReadIntField(e, flags, "ItemId");
                            if (id <= 0) id = ReadIntField(e, flags, "_ItemId");
                            if (id <= 0) id = ReadIntField(e, flags, "Id");
                            if (id > 0)
                            {
                                var nm = BagItemTracker.ResolveItemName(id);
                                if (!string.IsNullOrEmpty(nm)) AddPart(parts, seen, $"获得{nm}");
                            }
                        }
                    }
                }
            }
            catch { }

            // 3) WidgetTree 递归兜底：文本控件可能在页面深层容器里（探针实锤：页面实例字段多为
            //    UCanvasPanel 容器，文本在 WidgetTree 深层——DropSpecial 教学弹窗读不到就是这原因，2026-08-11）
            try
            {
                var root = topPage.GetRootBUIWidget();
                if (root != null && root.IsValidLowLevel())
                    DumpTreeTexts(root, 0, 14, parts, seen);
            }
            catch { }

            var text = string.Join("。", parts);
            return string.IsNullOrEmpty(text) ? null : text;
        }
        catch
        {
            return null;
        }
    }

    static void AddPart(List<string> parts, HashSet<string> seen, string t)
    {
        var c = Clean(t).TrimEnd('。');   // 2026-08-12：去尾部句号——正文已"。"结尾时 join 不再出"。。"
        if (string.IsNullOrEmpty(c) || c == "Text Block" || c == "None") return;
        if (IsPlaceholderPiece(c)) return;   // 2026-08-12：部件级占位符过滤（"名字名字"/"类型"等设计器占位，混在真实文本里也要滤掉）
        if (!seen.Add(c)) return;
        parts.Add(c);
    }

    /// <summary>设计器占位文本部件（不朗读）：控件默认文本/测试占位（2026-08-12 拾取窗口实锤：
    /// 物品名占位"名字名字"、类型占位"类型"、富文本测试"注音测试"）。</summary>
    static bool IsPlaceholderPiece(string c)
    {
        return c == "名字名字" || c == "类型" || c.Contains("注音测试")
            || c == "标题" || c == "引导文本";
    }

    /// <summary>WidgetTree 递归收集文本（穿透 UserWidget.WidgetTree），最多 14 层。</summary>
    static void DumpTreeTexts(UnrealEngine.UMG.UWidget w, int depth, int maxDepth, List<string> parts, HashSet<string> seen)    {
        if (w == null || !w.IsValidLowLevel() || depth > maxDepth) return;
        try
        {
            var t = ReadWidgetText(w);
            if (!string.IsNullOrEmpty(t)) AddPart(parts, seen, t!);

            if (w is UnrealEngine.UMG.UUserWidget uw)
            {
                var r = WidgetTreeDumper.GetWidgetTreeRoot(uw);
                if (r != null) DumpTreeTexts(r, depth + 1, maxDepth, parts, seen);
            }
            else if (w is UnrealEngine.UMG.UPanelWidget panel)
            {
                int n = panel.GetChildrenCount();
                for (int i = 0; i < n && i < 80; i++)
                    DumpTreeTexts(panel.GetChildAt(i), depth + 1, maxDepth, parts, seen);
            }
        }
        catch { }
    }

    /// <summary>反射读 Int32 字段（含 GSUIBiProp 包装解包；句柄走 ReflectCache 缓存，2026-08-27）。</summary>
    static int ReadIntField(object? obj, System.Reflection.BindingFlags flags, string name)
    {
        if (obj == null) return 0;
        try
        {
            var v = ReflectCache.FieldValue(obj, name);
            if (v is int iv) return iv;
            if (v != null)
            {
                var bv = ReflectCache.BiPropValue(v);
                if (bv is int biv) return biv;
                var m = ReflectCache.Method(v.GetType(), "GetValue");
                if (m?.Invoke(v, null) is int mv) return mv;
            }
        }
        catch { }
        return 0;
    }

    /// <summary>反射读 Bool 字段（含 GSUIBiProp 包装解包），读不到返回 false。</summary>
    static bool ReadBoolField(object? obj, System.Reflection.BindingFlags flags, string name)
    {
        if (obj == null) return false;
        try
        {
            var v = ReflectCache.FieldValue(obj, name);
            if (v is bool bv) return bv;
            if (v != null && ReflectCache.BiPropValue(v) is bool pbv) return pbv;
        }
        catch { }
        return false;
    }

    /// <summary>反射读字段原始值（不解析文本/不拆 GSUIBiProp；句柄走 ReflectCache 缓存）。
    /// 2026-09-28 从 76503a0^ 捞回（掉落面板朗读要用，flags 参数为与原调用点一致而保留）。</summary>
    static object? ReadField(object? obj, System.Reflection.BindingFlags flags, string name)
        => ReflectCache.FieldValue(obj, name);

    /// <summary>反射读 Float 字段（含 GSUIBiProp 包装解包），读不到返回 0。
    /// 2026-09-28 从 76503a0^ 捞回（掉落面板的 AllIncreaseNum 数量兜底要用）。</summary>
    static float ReadFloatField(object? obj, System.Reflection.BindingFlags flags, string name)
    {
        if (obj == null) return 0;
        try
        {
            var v = ReflectCache.FieldValue(obj, name);
            if (v is float fv) return fv;
            if (v != null && ReflectCache.BiPropValue(v) is float pfv) return pfv;
        }
        catch { }
        return 0;
    }

    /// <summary>枚举对象上的列表字段（字段值可能是 List 或 GSUIBiList 包装；解包句柄走 ReflectCache）。</summary>
    static List<object> EnumerateFieldList(object? obj, System.Reflection.BindingFlags flags, string name)
    {
        var result = new List<object>();
        if (obj == null) return result;
        try
        {
            var v = ReflectCache.FieldValue(obj, name);
            if (v is System.Collections.IEnumerable en && v is not string)
            {
                foreach (var e in en)
                {
                    if (e != null) result.Add(e);
                }
                return result;
            }
            // GSUIBiList`1 包装：取 ValueList 属性（公开）/ MValueList 字段（私有）——
            // 反编译 B1UI.Script.dll 实锤 2026-08-14；旧 Value/List/ItemList 属性名不存在，
            // 按旧名解包恒空（与葫芦升阶材料"列表空"同根因）。
            if (v != null)
            {
                var inner = ReflectCache.PropValue(v, "ValueList")
                            ?? ReflectCache.FieldValue(v, "MValueList");
                if (inner is System.Collections.IEnumerable ien0 && inner is not string)
                {
                    foreach (var e in ien0)
                    {
                        if (e != null) result.Add(e);
                    }
                    return result;
                }
                foreach (var pn in new[] { "Value", "List", "ItemList" })
                {
                    inner = ReflectCache.PropValue(v, pn);
                    if (inner is System.Collections.IEnumerable ien && inner is not string)
                    {
                        foreach (var e in ien)
                        {
                            if (e != null) result.Add(e);
                        }
                        return result;
                    }
                }
            }
        }
        catch { }
        return result;
    }

    static string? ReadFieldText(object page, System.Reflection.BindingFlags flags, string name)
    {
        try
        {
            var v = ReflectCache.FieldValue(page, name);
            if (v is UnrealEngine.UMG.UTextBlock tb) return tb.GetText()?.ToString();
            if (v is UnrealEngine.UMG.UWidget w && w.IsValidLowLevel()) return ReadWidgetText(w);
            // UE 对象（未读到文本）：ToString 是类名无意义，不返回（2026-08-10 修复：防类名当文本播）
            if (v is UObject) return null;
            return v?.ToString();
        }
        catch { }
        return null;
    }

    static string? ReadWidgetText(UnrealEngine.UMG.UWidget w)
    {
        try
        {
            if (w is UnrealEngine.UMG.UTextBlock tb)
            {
                var s = tb.GetText()?.ToString();
                if (!string.IsNullOrEmpty(s) && s != "Text Block") return s;
            }
            var m = ReflectCache.Method(w.GetType(), "GetText");
            var t = m?.Invoke(w, null)?.ToString();
            if (!string.IsNullOrEmpty(t) && t != "Text Block") return t;
            var p = ReflectCache.Prop(w.GetType(), "Text");
            t = p?.GetValue(w)?.ToString();
            if (!string.IsNullOrEmpty(t) && t != "Text Block") return t;
            // GSScaleText/GSRichScaleText：GetText/Text 属性为空，内容在 Content 字段
            var cv = ReflectCache.FieldValue(w, "Content");
            t = cv?.ToString();
            if (!string.IsNullOrEmpty(t) && t != "None") return t;
        }
        catch { }
        return null;
    }

    /// <summary>清理富文本标签（&lt;IA&gt;xxx&lt;/&gt;、&lt;zhy id="ia" txt="..."&gt; 等，含属性）与多余空白（换行合并为空格）。
    /// 2026-08-12 修复：原正则不匹配带属性标签，拾取窗口朗读残留 &lt;zhy id="ia" txt="注音测试"&gt;。
    /// 2026-09-20：按键图标装饰器按 GuidePopboxSpeaker 同款处理——&lt;IA&gt;动作名&lt;/&gt; 整段删、
    /// &lt;KB&gt;/&lt;GP&gt; 翻成中文按键名（本类也读 UIGuidePopbox 子类弹窗，如"再入轮回"，
    /// 同一张官方引导表的文本格式；只剥标签会把 GSUIStart 这类内部动作名念出去）。</summary>
    static string Clean(string s)
    {
        s = System.Text.RegularExpressions.Regex.Replace(s, @"<IA>[A-Za-z0-9_, ]*</>", "");
        s = System.Text.RegularExpressions.Regex.Replace(s, @"<KB>([^<>]*)</>",
                m => Locale.KeyNameLocale.TranslateInputKeyName(m.Groups[1].Value));
        s = System.Text.RegularExpressions.Regex.Replace(s, @"<GP>([^<>]*)</>",
                m => Locale.KeyNameLocale.TranslateInputKeyName(m.Groups[1].Value));
        s = System.Text.RegularExpressions.Regex.Replace(s, @"</?[A-Za-z0-9_]+(\s+[^>]*)?>", "");
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim();
        return s;
    }
}
