using System;
using System.Reflection;
using System.Threading.Tasks;
using b1.EventDelDefine;
using b1.Plugins.AkAudio;
using WkAccess.A11y;
using WkAccess.A11y.UE;   // WkUtils（2026-10-12 §3.5）
using WkAccess.A11yMod;

namespace WkAccess.BM.UI;

/// <summary>
/// 游戏 HUD 提示音 → 播报含义（2026-09-21 Ctrl+W 捕获实测定性）。
///
/// 起因：玩家打死小怪后听见一声"叮"，看不见 HUD 上的对应动效，不知道在提示什么。
/// 新存档连杀两只狼妖的捕获实锤（两次击杀完全一致）：
///   击杀 +0.04s  <c>EVT_ui_hud_hint_xp_gain</c>          经验到账
///   击杀 +0.10s  <c>EVT_ui_hud_hint_travelnote_drop</c>  游记（影神图）新增条目
///   击杀 +1.4s   <c>EVT_ui_hud_hint_lingyun_drop</c>     灵蕴掉落到账
///
/// 为什么必须按"运行时事件名"认：这一族 <c>EVT_ui_hud_hint_*</c> 只有教学提示/地图名/大件展示
/// 写在 C# UI 层里（B1UI_GSE.Script 反编译：UIGuideBase → <c>tutorial_tips_show</c>；
/// 全部 <c>hint_</c> 字面量 19 处），上面三个名字在**游戏全部 C# 程序集里都查不到字面量**
/// （逐 dll 找 UTF-16 字面量为证）——是别处（数据/原生侧）把字符串交给
/// <c>GSUIAudioUtil.PlayUISound</c> 的，静态枚举不出来，只能挂钩入口认名字。
///
/// 播报策略：同一瞬的多个提示音**合并成一句**。三个提示音里前两个只差 60ms，
/// 逐条播报会互相抢断（interrupt 下只会听见最后一条）；攒 250ms 一起念，
/// 用 queue 模式（interrupt:false）不抢断战斗播报——提示音是"信息"，不是"警报"。
///
/// 2026-09-21 02:09 曾被整体 revert（<c>b44e3db</c>，提交信息里没写原因），2026-09-27 按用户
/// 要求原样捞回（原文见 <c>git show 577d53a:csharp/WkAccess/BM/UI/SoundHintSpeaker.cs</c>）。
/// 同一天用户拍板"只留音效版"：数据侧的 <c>DropAnnouncer</c>（挂 DSDropMain.DoASetDropItem）
/// 整体撤掉、连文件一起移出仓库（历史里可取回：<c>git show 5736aca:csharp/WkAccess/BM/UI/DropAnnouncer.cs</c>）。
/// 于是原文里"灵蕴只做兜底"的那套去重（<c>NoteDropAnnounced</c> + 2 秒窗口）失去了来源，一并删除。
///
/// 2026-09-27 稍后曾短暂做过"音效发令 + 数据记账"（听到 <c>itemsmall_drop</c> 就取
/// <c>DropLedger</c> 的便签念，见历史版本）。**2026-09-28 用户拍板整体回退到最原始的面板朗读**：
/// 物品/灵蕴/精魄改回读 <c>UIMDropMain</c> 面板（<see cref="PopupSpeaker"/> 的 <c>CollectDropGains</c>），
/// 本条音效路**不再管到手播报**（这里再念一遍就是同一件东西念两遍）。
/// 那一整套（<c>DropLedger</c> 记账本 + 取便签 + 1.5 秒兜底）已整体删除，历史里可取回：
/// <c>git show 4e7749f:csharp/WkAccess/BM/UI/DropLedger.cs</c>。
/// 到手族那些音效名（itemsmall_drop / itemmedium_drop_* / itembig_show / bianshen_firstget…）
/// 继续列进"已知不念"，免得被当成未收录的名字记日志。
///
/// 2026-09-27 第三轮（用户需求原话："既然已经有了所有的音效和用途，那就先把获取播报和掉落物播报
/// 适配好，技能冷却这种界面播报最好也能适配好"）。这一轮做了三件事：
///
/// 【一】挂钩从 2 个入口扩到**全部 6 个音效入口**。原来只挂 <c>PlayUISound</c> /
///   <c>PlayUISoundNotPersistent</c> 两个（都是字符串首参），于是**大件到手**那一族漏了：
///   <c>VIDropSpecial</c> 走的是门 4 <c>PlayUISoundWithAkEvent(UAkAudioEvent, …)</c>
///   （反编译实锤：<c>GSUIAudioUtil.LoadBank("AkAudioEvent'…/EVT_ui_hud_hint_itembig_show…'")</c>
///   再 PostEvent），事件名在 <c>UAkAudioEvent.GetName()</c> 里、不在参数字符串里，
///   没挂这个门就只认得出 <c>itembig_show_p2</c>（那个走的是门 1），大件播报要等 1.5 秒兜底。
///   现在 6 个门（<c>PlayUISound</c> / <c>PlayUISoundNotPersistent</c> / <c>PlaySoundOnActor</c> /
///   <c>PostEventAtLocation</c> / <c>PlayUISoundWithCallBack</c>×2 / <c>PlayUISoundWithAkEvent</c>）
///   全挂，与 CaptureProbe 的抓法一致（<c>UAkGameplayStatics</c> 那三个底层入口仍只在 Ctrl+W 时挂，
///   不常开——常开没必要，UI 音效全走上面 6 个口子）。
///
/// 【二】到手族**名单**补全（名字全部来自 <c>docs/audio/events-by-category.tsv</c> 总表 +
///   <c>SFX/UI/HUD/</c> 目录清单，见 <c>docs/audio/README.md</c>）：
///     itemsmall_drop / itemmedium_drop_level01|02|03 / itemmedium_drop_quest
///     itembig_show / itembig_show_p2（大件展示=精魄/习得/贵重物）
///     bianshen_firstget（首次获得变身）
///     → 2026-09-27 当天是"取便签念"，**2026-09-28 起一律不念**（到手播报已回退到面板朗读）
///     itembig_disappear（收起）、talentpoint_gain（灵光点，PopupSpeaker 已按数值念过）→ 同样不念
///
/// 【三】界面/状态提示族（"技能冷却这种界面播报"）。原则：**只念游戏自己写了文案的**——
///   法力不足、气力不足、消耗不够这些，屏幕上就写着原话，由 <see cref="CommTipsSpeaker"/> 挂
///   <c>GSB1UIUtil.ShowCommTips</c> 直接念（FUStUIWordDesc 表实锤：ID931 = "{0}不足，无法施展"，
///   915=生命 / 916=法力 / 917=气力）；本类对那一族一个字都不念（只列进"已知"，不重复、也不抢）。
///
/// 【四】2026-09-27 用户拍板："那些我们自己加字的，只保留棍式，其他都不需要播报"，随后又补一句
///   "棍式切换也不要了"。于是"我们给词"的最后只留下棍势的**段数与满**：
///     · 留下（5 个名字）：gunshi_level1..4"棍势N段" / gunshi_max"棍势已满"；
///     · 撤掉（6 个名字，都只列进"已知不念"）：gunshi_qiehuan"棍势切换"、fashu_nocd"法术还在冷却"、
///       fashu_full"法力已满"、bianshen_full / bianshen_shuangtoushu_full"变身就绪"、xintiao"血量危急"。
///   撤掉的那些**界面文案一条都没有**（官方 UI 词表里搜「冷却/就绪/蓄满/心跳/危急/已满」全部 0 条，
///   屏幕上只有进度条、图标亮起、红屏——见 docs/audio/README.md 第 3.1 节），词是我们编的；
///   与其可能说错，不如不说。想恢复哪个就是把它的 case 从"已知不念"那组挪出来，
///   对照本文件的历史版本（每个词都在上面写清了）。
///
///   剩下的不认识的（<c>EVT_ui_hud_hint_</c> / <c>EVT_hud_player_</c> / <c>EVT_ui_hint_</c> /
///   <c>EVT_hud_hint_</c> / <c>EVT_ui_hud_</c> 五个前缀）继续"第一次见到就记一行"，
///   不用专门按 Ctrl+W 抓包，打一遍游戏日志自己就把名字交出来了。
///
/// 2026-10-12 性能改造（本类最后一支"经验订阅维护"轮询）：原来 <see cref="Tick"/> 挂在
/// <c>SceneMonitor</c> 的 2 秒后备表上（内部 1 秒节流），唯一做的事就是"换人/读档后重新订经验绑定"。
/// 现在改成**三条有实锤发点的通知**来叫（见 <see cref="OnPlayerReady"/> / <see cref="TryInit"/>）：
///   ① <c>Evt_OnPlayerPostLogin</c>（声明 <c>b1\BGW_EventCollection.cs:952</c>、发点
///      <c>b1.GameMode\BGG_GameModeB1.cs:212</c>、官方订阅 <c>b1\BGW_GameLifeTimeMgr.cs:145</c>）——
///      mod 侧接线在 <c>SceneMonitor.OnEvtPlayerPostLogin</c>（那个文件不归本次改造，见报告）；
///   ② <c>Evt_PlayerDelayBeginPlayFinished</c>（声明 <c>b1\BGW_EventCollection.cs:307</c>、
///      发点 <c>b1\BUS_MiscInitComp.cs:9</c>，最贴"读档完成/新角色就绪"）——本类自己订；
///   ③ <c>Evt_NotifyPossessEntityChanged</c>（声明 <c>b1\BGS_EventCollectionCS.cs:831</c>、
///      发点 <c>b1\BGUFuncLibPlayer.cs:44/:73</c>）——挂玩家 pawn / BGS 事件集，本类自己订。
/// 坑：事件来的那一刻 <c>GSG.GamePlayer?.Actor?.Progress?.XpBind</c> 可能还是 null →
/// 保留一次"读到 null 就下一帧再来一次"的**一次性**重试（<see cref="GameFrameTick.RegisterWindow"/>，
/// 不是周期表）。<see cref="Tick"/> 与 2 秒表上的调用整支删掉，方法签名先留着（加早退）。
/// </summary>
static class SoundHintSpeaker
{
    /// <summary>攒稿窗口：这期间内的提示音合成一句念。</summary>
    const int MergeWindowMs = 250;

    /// <summary>游记条目认"最近这次击杀"的名字，超过这个时间就不敢认了。</summary>
    const int KillWindowMs = 3000;

    /// <summary>订经验绑定的节流（每帧的 Tick 内部节流到 1 秒一次）。</summary>
    const int TickMs = 1000;

    // ── 到手族（**2026-09-28 起只列名单、不出声**：到手播报已回退到 PopupSpeaker 面板朗读）──
    const string EvtXpGain = "EVT_ui_hud_hint_xp_gain";
    const string EvtTravelNoteDrop = "EVT_ui_hud_hint_travelnote_drop";
    /// <summary>灵蕴到账。**本类不念**（2026-09-28 起）——灵蕴走 UIMDropMain 的 DropMiddleItem 展示，
    /// 由 <see cref="PopupSpeaker"/> 的面板朗读念"获得灵蕴×N"；这里再干念一句"获得灵蕴"就是重复。</summary>
    const string EvtLingyunDrop = "EVT_ui_hud_hint_lingyun_drop";

    /// <summary>大件展示（精魄/法术习得/贵重物）：门 4 的 AkEvent 版与门 1 的字符串版各一个名字。
    /// 反编译实锤 <c>VIDropSpecial</c> 用 LoadBank + PlayUISoundWithAkEvent 播 itembig_show；
    /// 同名 <c>_p2</c> 走 PlayUISound（第二页/翻页展示）。</summary>
    const string EvtItembigShow = "EVT_ui_hud_hint_itembig_show";
    const string EvtItembigShowP2 = "EVT_ui_hud_hint_itembig_show_p2";

    /// <summary>大件展示收起：纯动效收尾，没信息，已知不念（列进名单只为了别被记成"未收录"）。</summary>
    const string EvtItembigDisappear = "EVT_ui_hud_hint_itembig_disappear";

    /// <summary>灵光点获得：数值由 <see cref="PopupSpeaker"/> 的灵光点 prop 订阅念（"灵光点 +N"，
    /// 2026-10-10 §四.6·6.1 起订 TalenPointBind；原来那个 LevelUpCheck 轮询已删），
    /// 这里只列进名单不重复念。</summary>
    const string EvtTalentPointGain = "EVT_ui_hud_hint_talentpoint_gain";

    /// <summary>"有东西到手"那一族：实机见过 itemsmall_drop（采龙胆，20:10 捕获）与
    /// itemmedium_drop_level01（蜂山石髓，20:22 实机）。**按名字规律认，不写死档位**——
    /// 覆盖：itemsmall_drop / itemmedium_drop_level01|02|03 / itemmedium_drop_quest。
    /// 2026-09-28 起只用于"别把这些名字记成未收录"，不再触发任何念白。</summary>
    static bool IsItemDropHint(string e) =>
        e.StartsWith("EVT_ui_hud_hint_item", StringComparison.Ordinal) && e.Contains("_drop");

    /// <summary>首次获得变身：与"习得法术/变身"同一次到手（DropSpecial 那一套），
    /// 2026-09-28 起同样只列名单、不念（到手播报回退到面板）。</summary>
    const string EvtBianshenFirstGet = "EVT_ui_hud_hint_bianshen_firstget";

    /// <summary>教学提示条那一声：由 <see cref="GuideTipSpeaker"/> 挂 UI 显示时念，本类不管，
    /// 但列进"已知"，免得被当成未收录的名字记进日志。</summary>
    const string EvtTutorialTipsShow = "EVT_ui_hud_hint_tutorial_tips_show";

    // ── 界面/状态族（2026-09-27 起：只有棍势那组还念，其余全是"已知不念"）────────
    /// <summary>气力/法力不够施法（<c>UIManaged.OnAttrInsuff(Mp)</c> 实锤：先响这一声、再弹
    /// "法力不足，无法施展"）。**本类不念**——那句话由 <see cref="CommTipsSpeaker"/> 挂
    /// <c>ShowCommTips</c> 念游戏原文；这一声只是伴奏，列进名单免得被当成未收录。</summary>
    const string EvtFashuUnfull = "EVT_ui_hud_hint_fashu_unfull";

    /// <summary>**通用警告音**：<c>GSB1UIUtil.ShowCommTips</c> 里凡是 WarnTips 且 NeedAudio 的都会响它
    /// （<c>fashu_item_unfull</c> 字面量就在那个函数里，实锤），所以它本身**不带含义**
    /// （酒不够、背包不能用、买不了……全是这一声）。文案由 <see cref="CommTipsSpeaker"/> 念，本类不念。</summary>
    const string EvtFashuItemUnfull = "EVT_ui_hud_hint_fashu_item_unfull";

    /// <summary>法术还在冷却。**已知不念**（2026-09-27 用户拍板撤掉我们编的词）：
    /// 这一声没有任何界面文案可依（官方 UI 词表搜「冷却」0 条；全量本地化里那 2 处「冷却」都在
    /// 装备/天赋描述里），词是我们猜的，宁可不念也不说错。</summary>
    const string EvtFashuNoCd = "EVT_ui_hud_hint_fashu_nocd";

    /// <summary>法术/气力蓄满。**已知不念**（同上：接口文案 0 条，"法力已满"是我们编的）。</summary>
    const string EvtFashuFull = "EVT_hud_player_fashu_full";

    /// <summary>变身能量蓄满（两种变身各一个名字）。**已知不念**（"变身就绪"是我们编的）。</summary>
    const string EvtBianshenFull = "EVT_hud_player_bianshen_full";
    const string EvtBianshenShuangtoushuFull = "EVT_hud_player_bianshen_shuangtoushu_full";

    /// <summary>心跳（低于危险血量时的循环音）与它的停止音。**已知不念**（"血量危急"是我们编的；
    /// 屏幕上只有泛红 + 心跳声，没有任何字）。</summary>
    const string EvtXintiao = "EVT_ui_hud_xintiao";
    const string EvtXintiaoStop = "EVT_ui_hud_xintiao_stop";

    // ── 棍势族：仅剩"段数/满"两条还念（2026-09-27 用户拍板）──────────────────
    /// <summary>棍法/架势切换（劈棍↔立棍↔戳棍）。**已知不念**（2026-09-27 用户："棍式切换也不要了"）。
    /// 背景留档：实锤 <c>UIBattleMainCon.OnStanceChange</c> 订阅 <c>GamePlayer.Actor.Wear.StanceBind</c>，
    /// 值一变（非 UiInit）就播这一声、同时点亮 <c>BI_PlayerStickLevel_Pose</c> 那个圆点。
    /// 真要恢复，念"棍势切换"；想听出是哪一路棍法得另外订 <c>StanceBind</c>（这声本身不带该信息）。</summary>
    const string EvtGunshiQiehuan = "EVT_hud_player_gunshi_qiehuan";

    /// <summary>棍势蓄满（<c>SFX/UI/Hint/</c> 目录，与 HUD 目录下的棍势段数音同一族）。</summary>
    const string EvtGunshiMax = "EVT_ui_hint_gunshi_max";

    /// <summary>棍势段数音的**共同前缀**：<c>hud_player_gunshi_level1..4</c>。
    /// 依据：①名字直读；②同类命名在敌方也有——<c>EVT_enm_mgd_jsds_atk_gunshi_level01_done</c>
    /// （同一个"蓄到第 N 段"语义，官方资产清单实锤）；③这一族落在 <c>SFX/UI/HUD/</c> 里，
    /// 与 <c>BI_PlayerStickLevel_Prog</c>（棍势进度条控件）同一件事。</summary>
    const string EvtGunshiLevelPrefix = "EVT_hud_player_gunshi_level";

    /// <summary>这一族提示音的前缀：不认识的记一行日志，便于把新名字补进名单（不用专门抓包）。
    /// 覆盖：<c>ui_hud_hint_</c>（提示条音）、<c>hud_player_</c>（HUD 状态音）、<c>ui_hint_</c>（Hint 目录）、
    /// <c>hud_hint_</c>（教学横幅）、<c>ui_hud_</c>（心跳一类）、<c>ui_bossrush_</c>（连战失败/超时）。
    /// 前缀按官方资产目录 <c>SFX/UI/{HUD,Hint,boss_rush}/</c> 的清单挑的（docs/audio 那份表）——
    /// 不铺到全部 <c>EVT_*</c>：那样连 1.3 万条怪物音都会被记日志。</summary>
    static readonly string[] HintPrefixes =
    {
        "EVT_ui_hud_hint_", "EVT_hud_player_", "EVT_ui_hint_", "EVT_hud_hint_", "EVT_ui_hud_", "EVT_ui_bossrush_",
    };

    static readonly object _lock = new();
    static readonly List<string> _pending = new();
    static int _mergeGen;
    static volatile bool _alive = true;
    static int _tickAt;

    /// <summary>已经记过日志的"不认识的提示音"名字（同一个只记一次，防刷屏）。</summary>
    static readonly HashSet<string> _loggedUnknownHints = new HashSet<string>();

    static string? _lastKillName;
    static int _lastKillTick;

    static GSUIBiProp<int>? _xpBind;
    static GSUIBiProp<int>.ValueChangedHandler? _xpHandler;

    // ── 事件驱动：把"重新订经验绑定"挂到三条有实锤发点的通知上（2026-10-12）─────────
    // 依据见类头注（三处 file:line 都去反编译源码核过）。三条互不依赖：任意一条先到都能把订阅补上，
    // HookXpBind 内部本来就是"引用不等就重订"的幂等逻辑，重复叫不会订重。
    static bool _evtDriven;                    // 事件已接管（>=1 条订上）→ 老 2 秒路径早退
    static BGW_EventCollection? _gwEvents;     // Evt_PlayerDelayBeginPlayFinished 所在的事件集
    static bool _gwSubscribed;
    static b1.EventDelDefine.Del_Void? _onDelayBeginPlayFinished;   // 全限定：Del_Void 在 b1.EventDelDefine 与 B1UI.GSUI 里各有一个，写短名会 CS0104（同 CgSpeaker.cs:85 的坑）
    static AController? _playerEventsFor;           // 事件集是按哪个 player controller 取的（换 controller 就重订）
    static BGS_GSEventCollection? _playerColl;      // 真正订上的那个集合对象（BGS_EventCollectionCS.Get 的返回）
    static Del_Void_EntityEntity? _onPossessChanged;
    static bool _playerSubscribed;
    static GameFrameTick.Entry? _retryEntry;        // 一次性重试窗口（不是周期表）
    static bool _retryDoneLogged;                   // "事件到了但绑定还没就绪"只记一次

    /// <summary>事件已接管经验订阅（三条通知里至少订上一条）→ <see cref="Tick"/> 那支 2 秒兜底可早退。</summary>
    public static bool EventDriven => _evtDriven;

    // ───────────────────────────── 挂钩 ─────────────────────────────

    /// <summary>挂游戏 UI 音效入口。目标类是 internal（PatchAll 挂不上），跟 CloudMoveGate/
    /// CaptureProbe 一样按名字挂；挂不上只记警告，不影响 mod 其它功能。
    /// 6 个入口的签名与抓法照抄 CaptureProbe.PatchAudio（那边是 Ctrl+W 抓包时才挂，
    /// 这边是常开）：5 个字符串首参的重载 + 1 个 <c>UAkAudioEvent</c> 首参的重载（门 4）。</summary>
    public static void Apply(Harmony harmony)
    {
        _alive = true;
        lock (_lock) { _pending.Clear(); _loggedUnknownHints.Clear(); }
        int n = 0;
        try
        {
            var t = AccessTools.TypeByName("B1UI.Script.GSUI.Util.GSUIAudioUtil");
            if (t == null)
            {
                A11yLog.Warning("[SoundHint] 找不到 GSUIAudioUtil，提示音播报未启用");
                return;
            }
            // 5 个"事件名在第一个字符串参数里"的入口
            var prefix = new HarmonyMethod(AccessTools.Method(typeof(SoundHintSpeaker), nameof(H_PlayUISound)));
            var sigs = new Type[][]
            {
                new[] { typeof(string) },                                                                  // 门 1/2 PlayUISound / PlayUISoundNotPersistent
                new[] { typeof(string), typeof(AActor) },                                                  // 门 3 PlaySoundOnActor
                new[] { typeof(string), typeof(FVector), typeof(FRotator) },                                // 门 5 PostEventAtLocation
                new[] { typeof(string), typeof(List<EAkCallbackType>), typeof(FOnAkPostEventCallback) },    // 门 6 PlayUISoundWithCallBack
                new[] { typeof(string), typeof(FOnAkPostEventCallback) },                                   // 门 6 重载
            };
            var names = new[] { "PlayUISound", "PlayUISoundNotPersistent", "PlaySoundOnActor", "PostEventAtLocation", "PlayUISoundWithCallBack" };
            foreach (var sig in sigs)
            {
                foreach (var name in names)
                {
                    MethodInfo? m = null;
                    try { m = AccessTools.Method(t, name, sig); } catch { }
                    if (m == null) continue;
                    try { harmony.Patch(m, prefix: prefix); n++; }
                    catch (Exception ex) { A11yLog.Warning($"[SoundHint] 挂 {name}({sig.Length}参) 失败: {ex.Message}"); }
                }
            }

            // 门 4：事件名在 UAkAudioEvent 资产里（大件到手 itembig_show 走这条，是这一轮补的重点）
            try
            {
                var m4 = AccessTools.Method(t, "PlayUISoundWithAkEvent",
                    new[] { typeof(UAkAudioEvent), typeof(List<EAkCallbackType>), typeof(FOnAkPostEventCallback) });
                if (m4 != null)
                {
                    var p4 = new HarmonyMethod(AccessTools.Method(typeof(SoundHintSpeaker), nameof(H_AkEvent)));
                    harmony.Patch(m4, prefix: p4);
                    n++;
                }
                else A11yLog.Warning("[SoundHint] 找不到 PlayUISoundWithAkEvent，大件展示音（itembig_show）不同步");
            }
            catch (Exception ex) { A11yLog.Warning($"[SoundHint] 挂 PlayUISoundWithAkEvent 失败: {ex.Message}"); }
        }
        catch (Exception ex) { A11yLog.Warning($"[SoundHint] 音效入口挂载异常: {ex.Message}"); }
        A11yLog.Info($"[SoundHint] ✅ 提示音播报挂钩完成：音效入口 {n} 个（现在只念经验/游记/棍势；物品到走在面板那边）");
    }

    /// <summary>热重载/卸载：退订经验绑定 + 退订三条通知 + 作废在途攒稿与一次性重试窗口。</summary>
    public static void Stop()
    {
        _alive = false;
        _mergeGen++;
        lock (_lock) _pending.Clear();
        UnhookXpBind();
        UnsubscribeReadyEvents();
        _retryEntry = null;     // 一次性重试窗口：登记项的令牌放掉即可（GameFrameTick.Reset 会整表清空）
        _retryDoneLogged = false;   // 热重载复位：新实例可以再留一次"通知到了但绑定还没就绪"的痕
        _evtDriven = false;     // 热重载复位：新实例重新按"先订事件"那条路走一遍
        _lastKillName = null;
    }

    /// <summary>音效入口前置（门 1/2/3/5/6）：第一个参数就是事件名。
    /// 每次 UI 音效都走这里，未命中任何一族立刻返回，保持零开销。</summary>
    static void H_PlayUISound(object[] __args)
    {
        try
        {
            if (__args == null || __args.Length == 0 || __args[0] is not string e || e.Length == 0) return;
            Handle(e);
        }
        catch (Exception ex) { A11yLog.Warning($"[SoundHint] 提示音处理异常: {ex.Message}"); }
    }

    /// <summary>音效入口前置（门 4）：事件名不在参数里，在 <c>UAkAudioEvent</c> 资产名上
    /// （CaptureProbe.PrefixAkEvent 同款取法）。</summary>
    static void H_AkEvent(object[] __args)
    {
        try
        {
            if (__args == null || __args.Length == 0 || __args[0] is not UAkAudioEvent ev) return;
            string? name = null;
            try { name = ev.GetName(); } catch { }
            if (string.IsNullOrEmpty(name)) return;
            Handle(name!);
        }
        catch (Exception ex) { A11yLog.Warning($"[SoundHint] 大件展示音处理异常: {ex.Message}"); }
    }

    /// <summary>按事件名分支：认得的念一句，不认得的记一行。
    /// 2026-09-28 起"东西到手"那一族（含大件展示、灵蕴）**一个字都不念**——到手播报已整体回退到
    /// <see cref="PopupSpeaker"/> 的面板朗读，这里再念就是同一件东西念两遍；见类头注。</summary>
    static void Handle(string e)
    {
        switch (e)
        {
            case EvtXpGain:
                // 经验主路径是 XpBind 变更回调（带精确增量）；这里只在绑定还没订上时兜底
                if (_xpBind == null) Queue("获得经验");
                break;

            case EvtTravelNoteDrop:
                QueueTravelNote();
                break;

            case EvtLingyunDrop:
                // 灵蕴到账。2026-09-28 起本类不念——灵蕴走面板的 DropMiddleItem 展示，
                // 由 PopupSpeaker 念"获得灵蕴×N"（带数量），这里再干念一句就是重复。
                break;

            case EvtFashuUnfull:
            case EvtFashuItemUnfull:
                // 法力不足/通用警告这类"有界面文案"的：文案由 CommTipsSpeaker 念游戏原话，
                // 本类一个字都不念（原来在这里给 fashu_unfull 编过一句兜底词，2026-09-27 按用户
                // 要求撤掉——不自作主张加台词）。
                break;

            case EvtFashuNoCd:      // "法术还在冷却"：词是我们猜的，撤
            case EvtFashuFull:      // "法力已满"：同上
            case EvtBianshenFull:   // "变身就绪"：同上
            case EvtBianshenShuangtoushuFull:
            case EvtXintiao:        // "血量危急"：同上
            case EvtGunshiQiehuan:  // "棍势切换"：同上（2026-09-27 用户后来也不要了）
            case EvtXintiaoStop:
            case EvtItembigDisappear:
            case EvtTalentPointGain:
            case EvtTutorialTipsShow:
                break;   // 已知、不念（理由见各常量注释）

            // ── 棍势族：仅剩段数与满这两条还念 ──
            case EvtGunshiMax:
                Queue("棍势已满");
                break;

            default:
                if (e.StartsWith(EvtGunshiLevelPrefix, StringComparison.Ordinal))
                {
                    // 蓄力棍势到第 N 段（1..4）：名字尾部就是段数，读出来比写死四条 case 稳
                    var tail = e.Substring(EvtGunshiLevelPrefix.Length);
                    if (tail.Length == 1 && tail[0] >= '1' && tail[0] <= '4')
                    {
                        Queue($"棍势{tail}段");
                        break;
                    }
                }
                break;
        }

        // ② 这一族里还不认识的名字 → 记一行（同一个只记一次）：游戏哪天冒出新的提示音，
        //    日志自己就把名字交出来了，不用专门按 Ctrl+W 去抓。
        //    落不到名单的音效不耽误出声——记账本的 1.5 秒兜底照念，只是不同步。
        if (IsHintFamily(e) && !IsKnownHint(e))
        {
            bool first;
            lock (_lock) first = _loggedUnknownHints.Add(e);
            if (first) A11yLog.Info($"[SoundHint] 发现未收录的提示音: {e}（先记名字；有清单后按需补进名单）");
        }
    }

    /// <summary>这一族（三族五个前缀）里的名字。</summary>
    static bool IsHintFamily(string e)
    {
        foreach (var p in HintPrefixes)
            if (e.StartsWith(p, StringComparison.Ordinal)) return true;
        return false;
    }

    /// <summary>名单内（已收录、或已知由别的类负责）的提示音：只有名单外的才会被日志记一笔。</summary>
    static bool IsKnownHint(string e) =>
        e == EvtXpGain || e == EvtTravelNoteDrop || e == EvtLingyunDrop || e == EvtTutorialTipsShow
        || e == EvtItembigShow || e == EvtItembigShowP2 || e == EvtItembigDisappear
        || e == EvtBianshenFirstGet
        || e == EvtTalentPointGain
        || e == EvtFashuUnfull || e == EvtFashuItemUnfull || e == EvtFashuNoCd || e == EvtFashuFull
        || e == EvtBianshenFull || e == EvtBianshenShuangtoushuFull
        || e == EvtGunshiQiehuan || e == EvtGunshiMax || e == EvtXintiao || e == EvtXintiaoStop
        || e.StartsWith(EvtGunshiLevelPrefix, StringComparison.Ordinal)
        || IsItemDropHint(e);

    // ───────────────────────────── 外部喂进来的事实 ─────────────────────────────

    /// <summary>击杀事实（DefeatSpeaker 调，含小怪）：游记条目要认最近这次击杀的名字。</summary>
    public static void NoteKill(string name)
    {
        _lastKillName = name;
        _lastKillTick = Environment.TickCount;
    }

    /// <summary>每次世界就绪时叫一次（<c>SceneMonitor.OnTick</c> 里 <c>world != null</c> 那条路）：
    /// 订"读档完成/新角色就绪"与"玩家 pawn 换了"两条通知（引用比对、幂等）。
    /// <para>2026-10-12 之前这里是 <see cref="Tick"/> 每 2 秒（内部 1 秒节流）跑一次维护；
    /// 现在维护本身由下面那些事件叫，这个入口只剩"订通知"一件事，而且已经在 2 秒表上——
    /// 不新增任何线程/表。三条通知都订上之后 <see cref="EventDriven"/> 为真，
    /// 上层那支 2 秒心跳可以据此跳过 <see cref="Tick"/>（接线在上层，本类只留属性）。</para></summary>
    public static void TryInit(UObject? world)
    {
        if (!_alive) return;
        SubscribeReadyEvents(world);
    }

    /// <summary>每帧调用（原来内部 1 秒节流、只为"换人/读档后重新订经验绑定"）。
    /// <b>2026-10-12 起这件事改成事件驱动</b>（见类头注与 <see cref="OnPlayerReady"/>）：
    /// 事件接管之后本方法整支早退，什么都不做；方法签名保留是因为
    /// <c>SceneMonitor.Polling.cs:161</c> 还在调它（调用点的删除由上层做）。
    /// 万一三条通知一条都没订上（游戏改了事件名），这里就是退路——照老办法 1 秒节流重订一次。</summary>
    public static void Tick()
    {
        try
        {
            if (_evtDriven) return;          // 事件已接管：不再每秒问一次
            if (!GameState.IsInGame) return;
            int now = Environment.TickCount;
            if (now - _tickAt < TickMs) return;
            _tickAt = now;
            HookXpBind();
        }
        catch { }
    }

    // ───────────────────── 事件驱动：登录 / 读档完成 / 换玩家 pawn ─────────────────────
    // 依据（逐条去反编译源码核过 file:line）：
    //   · Evt_OnPlayerPostLogin          声明 b1\BGW_EventCollection.cs:952（Del_Void）
    //                                    发点 b1.GameMode\BGG_GameModeB1.cs:212
    //                                    官方订阅 b1\BGW_GameLifeTimeMgr.cs:145
    //   · Evt_PlayerDelayBeginPlayFinished 声明 b1\BGW_EventCollection.cs:307（Del_Void）
    //                                    发点 b1\BUS_MiscInitComp.cs:9
    //                                    官方订阅 b1\BIS_StateMachineManager.cs:118
    //   · Evt_NotifyPossessEntityChanged 声明 b1\BGS_EventCollectionCS.cs:831（Del_Void_EntityEntity）
    //                                    发点 b1\BGUFuncLibPlayer.cs:44 / :73
    // 三条都只是"叫我们一声"，真正干活的是幂等的 HookXpBind。

    /// <summary>玩家登录完成（<c>Evt_OnPlayerPostLogin</c>）。<b>接线需要上层加一行</b>：
    /// <c>SceneMonitor.OnEvtPlayerPostLogin</c> 里调 <c>SoundHintSpeaker.OnPlayerReady();</c>
    /// （那个文件不归本次改造）。本类自己订阅不到它——那个事件集由 <c>SceneMonitor</c> 持有，
    /// 而本类不做多余的重复订阅（同一条事件两处订＝两遍回调）。</summary>
    public static void OnPlayerReady()
    {
        try
        {
            if (!_alive) return;
            RetryXpBindSoon("登录完成");
        }
        catch (Exception ex) { A11yLog.Warning($"[SoundHint] 登录完成后的经验订阅异常: {ex.Message}"); }
    }

    /// <summary>订两条本类自己管得着的通知（幂等，引用比对；换 GameInstance/换 controller 时自愈重订）。</summary>
    static void SubscribeReadyEvents(UObject? world)
    {
        // ① Evt_PlayerDelayBeginPlayFinished（GameInstance 级事件集，跨地图常驻）
        try
        {
            var ev = BGW_EventCollection.Get(world);
            if (ev != null)
            {
                if (!ReferenceEquals(ev, _gwEvents))
                {
                    if (_gwSubscribed && _gwEvents != null && _onDelayBeginPlayFinished != null)
                        try { _gwEvents.Evt_PlayerDelayBeginPlayFinished -= _onDelayBeginPlayFinished; } catch { }
                    _onDelayBeginPlayFinished ??= () => OnReadySignal("读档完成");
                    ev.Evt_PlayerDelayBeginPlayFinished += _onDelayBeginPlayFinished;
                    _gwEvents = ev;
                    _gwSubscribed = true;
                    _evtDriven = true;
                    A11yLog.Info("[SoundHint] ✅ 已订 Evt_PlayerDelayBeginPlayFinished（读档完成/新角色就绪 → 重订经验绑定）");
                }
            }
        }
        catch (Exception ex) { A11yLog.Warning($"[SoundHint] 订 Evt_PlayerDelayBeginPlayFinished 失败: {ex.Message}"); }

        // ② Evt_NotifyPossessEntityChanged（玩家 pawn 换了：换角色/复活/传送换 pawn）
        try
        {
            var pc = WkUtils.GetPlayerController();
            if (pc != null)
            {
                var col = BGS_EventCollectionCS.Get(pc);
                if (col != null && (!ReferenceEquals(pc, _playerEventsFor) || !ReferenceEquals(col, _playerColl)))
                {
                    if (_playerSubscribed && _playerColl != null && _onPossessChanged != null)
                        try { _playerColl.Evt_NotifyPossessEntityChanged -= _onPossessChanged; } catch { }
                    _onPossessChanged ??= (a, b) => OnReadySignal("换角色/换 pawn");
                    col.Evt_NotifyPossessEntityChanged += _onPossessChanged;
                    _playerEventsFor = pc;
                    _playerColl = col;
                    _playerSubscribed = true;
                    _evtDriven = true;
                    A11yLog.Info("[SoundHint] ✅ 已订 Evt_NotifyPossessEntityChanged（玩家 pawn 变化 → 重订经验绑定）");
                }
            }
        }
        catch (Exception ex) { A11yLog.Warning($"[SoundHint] 订 Evt_NotifyPossessEntityChanged 失败: {ex.Message}"); }
    }

    /// <summary>退订两条通知（卸载 / 热重载；幂等）。</summary>
    static void UnsubscribeReadyEvents()
    {
        try
        {
            if (_gwSubscribed && _gwEvents != null && _onDelayBeginPlayFinished != null)
                _gwEvents.Evt_PlayerDelayBeginPlayFinished -= _onDelayBeginPlayFinished;
        }
        catch { }
        try
        {
            if (_playerSubscribed && _playerColl != null && _onPossessChanged != null)
                _playerColl.Evt_NotifyPossessEntityChanged -= _onPossessChanged;
        }
        catch { }
        _gwEvents = null; _gwSubscribed = false;
        _playerEventsFor = null; _playerColl = null; _playerSubscribed = false;
    }

    /// <summary>三条通知的公共落点：先当场试一次订经验；读到 null（换人/读档那一拍 Progress 还没建好）
    /// 就开一个<b>一次性</b>的重试窗口，逐帧再试，订上即收工。</summary>
    static void OnReadySignal(string why)
    {
        try
        {
            if (!_alive) return;
            RetryXpBindSoon(why);
        }
        catch (Exception ex) { A11yLog.Warning($"[SoundHint] 通知处理异常（{why}）: {ex.Message}"); }
    }

    /// <summary>订一次经验绑定；读到 null 就挂一支一次性重试窗口（100ms × 最多 2 秒，
    /// 跑在游戏线程上；订上或到点自己摘表，<b>不是周期表</b>）。
    /// 为什么必须重试：事件来的那一刻新角色的 <c>Progress.XpBind</c> 往往还没建好，
    /// 只试一次就丢掉的话这一局的"获得经验"整段哑巴。</summary>
    static void RetryXpBindSoon(string why)
    {
        HookXpBind();                       // 先按老办法当场试一次
        if (_xpBind != null) return;        // 订上了，收工
        if (_retryEntry != null) return;    // 已经有一个重试窗口在跑
        if (!_retryDoneLogged)
        {
            _retryDoneLogged = true;
            A11yLog.Info($"[SoundHint] 通知到了（{why}）但经验绑定还没就绪 → 开一次性重试窗口（最多 2 秒，逐帧）");
        }
        long untilMs = Environment.TickCount + 2000;
        _retryEntry = GameFrameTick.Register("SoundHint 经验绑定重试", 100, () =>
        {
            try
            {
                if (!_alive || Environment.TickCount - untilMs >= 0)
                {
                    GameFrameTick.Unregister(_retryEntry); _retryEntry = null; return;
                }
                HookXpBind();
                if (_xpBind != null) { GameFrameTick.Unregister(_retryEntry); _retryEntry = null; }
            }
            catch { }
        });
    }

    // ───────────────────────────── 经验：订游戏自己的绑定 ─────────────────────────────

    /// <summary>订经验绑定。游戏自己就是这么用的（B1UI_GSE.Script 反编译实锤：
    /// <c>UIMDropMain.OnExpProgMgr</c> → <c>BindValueToCustom(GSG.GamePlayer.Actor.Progress.XpBind, OnExpChange)</c>，
    /// 回调带 (原因, 旧值, 新值)）——直接拿精确增量，不用自己存基线猜。
    /// 换角色/读档后 GamePlayer 换实例、绑定跟着换 → 每次对不上就重订（先退旧的，
    /// 防旧实例上残留回调指向已卸载的程序集）。</summary>
    static void HookXpBind()
    {
        try
        {
            var b = GSG.GamePlayer?.Actor?.Progress?.XpBind;
            if (b == null || ReferenceEquals(b, _xpBind)) return;
            UnhookXpBind();
            _xpHandler ??= OnXpChanged;
            b.OnValueChanged += _xpHandler;
            _xpBind = b;
            A11yLog.Info($"[SoundHint] ✅ 已订经验变更（当前经验 {b.Value}）");
        }
        catch (Exception ex) { A11yLog.Warning($"[SoundHint] 订经验变更失败: {ex.Message}"); }
    }

    static void UnhookXpBind()
    {
        try { if (_xpBind != null && _xpHandler != null) _xpBind.OnValueChanged -= _xpHandler; } catch { }
        _xpBind = null;
    }

    /// <summary>经验到账。过滤两种"不算获得经验"的原因码（沿用游戏自己的判断）：
    /// 206 = 绑定初始化/读档回填（一进游戏就把存档经验当"获得"报一遍），
    /// 114 = 打坐（打坐奖励由 PopupSpeaker 单独播报，别重复念）。
    /// 新值不升（升级清零一类）也不当获得播。整个回调裹 try/catch——它跑在游戏的
    /// SetValue 里，抛出去会把游戏 UI 更新带崩。
    ///
    /// 口径（2026-09-28 用户）：<b>只念本次增量，不念累计值</b>——原话
    /// "可以播报获得 xxx 经验，但不用播报共 xxxx 经验，太冗长"，于是原来那句
    /// "获得经验X，共Y"里的"，共Y"整段去掉，<c>newValue</c> 不再参与拼串（仍参与
    /// 上面两处判断：新值不升就不算获得）。数字来源不变：游戏自己的
    /// <c>Progress.XpBind</c> 回调，X = 新值 − 旧值。</summary>
    static void OnXpChanged(ChangeReason reason, int oldValue, int newValue)
    {
        try
        {
            if (!_alive) return;
            int r = reason?.Value ?? 0;
            if (r == 206 || r == 114) return;
            if (newValue <= oldValue) return;
            Queue($"获得经验{newValue - oldValue}");
        }
        catch (Exception ex) { A11yLog.Warning($"[SoundHint] 经验播报异常: {ex.Message}"); }
    }

    // ───────────────────────────── 攒稿 + 播报 ─────────────────────────────

    static void QueueTravelNote()
    {
        string text = Environment.TickCount - _lastKillTick <= KillWindowMs && !string.IsNullOrEmpty(_lastKillName)
            ? $"游记新增：{_lastKillName}"
            : "游记有新条目";
        Queue(text);
    }

    static void Queue(string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        lock (_lock) _pending.Add(text);
        int gen = ++_mergeGen;
        Task.Run(async () =>
        {
            try
            {
                await Task.Delay(MergeWindowMs);
                if (gen != _mergeGen || !_alive) return;   // 被后来的提示音续上 / mod 已卸载
                Flush();
            }
            catch { }
        });
    }

    static void Flush()
    {
        string text;
        lock (_lock)
        {
            if (_pending.Count == 0) return;
            text = string.Join("。", _pending);
            _pending.Clear();
        }
        FThreading.RunOnGameThread(() =>
        {
            try
            {
                if (!_alive) return;
                A11yLog.Info($"[SoundHint] 播报: {text}");
                A11yTolk.Speak(text, interrupt: false);
            }
            catch (Exception ex) { A11yLog.Warning($"[SoundHint] 播报异常: {ex.Message}"); }
        });
    }
}
