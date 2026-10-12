using WkAccess.A11y;
using WkAccess.A11y.UE;
using b1.EventDelDefine;   // 2026-10-12：Del_Param_APawn（"操控 pawn 变了"）

namespace WkAccess.BM.UI;

/// <summary>
/// 教学/技能习得弹窗朗读器（2026-08-10 新增）：
/// 覆盖 GuideNormal(65 普通引导，定身法教学弹窗实锤候选)/CommTipsBlock(40)/SimpleTips(50) 等
/// 阻塞式教学弹窗——画面停顿、挡住输入，文本如"定身法/法术/将手一指…/确定"。
/// 读取路径：页面实例字段反射——先按常见命名（TxtTitle/TxtDesc/TxtConfirm 等），
/// 再枚举 UWidget 字段兜底（不依赖具体命名），富文本标签清理。
/// 触发通道：SceneMonitor.OnEvtUIActived（即时）+ <b>2026-10-10 性能改造 §四.6·6.1 起</b>：
/// ① 白名单五页各自订数据 prop / 挂游戏自己的回调（内容一就位就念）；
/// ② 通用兜底路径只在"页面激活窗口表"里跑（激活后 20 秒内 200ms 一拍，过期关表）——
/// <b>原来那支无条件常驻的 200ms 定时器已整支删除</b>。
///
/// 2026-09-28（用户拍板"重构掉落物播报，换回第一个最原始的那个"）：**掉落朗读回退到最原始的面板路**——
/// 物品/灵蕴/精魄不再走"听音效取便签"（DropLedger 已整体删除），改回读 UIMDropMain 面板
/// （<see cref="CollectDropGains"/>，即 2026-09-21 停用的那套 HandleDropAnnounce）。
/// 同时按用户当天定的规矩补掉老版那个"被教学横幅整段饿死"的坑：**横幅在屏上就把话攒着不念，
/// 等横幅消失再念**（用户原话："排队到横幅消失后再念……不是等多少秒，而是横幅消失后"）。
/// 2026-10-10 只换"什么时候去看一眼面板"：敲门声 = 面板自己的数据 prop（<c>DSDropMain.DropItemData</c>），
/// 文本口径与开口时机一个字没改。
/// <b>2026-10-10 补</b>：数据 prop 那声敲门比"游戏把字写进槽位"早 0.1 秒（小件）/1.4 秒（精魄）
/// → 采集这类不弹页面的获得会整段哑巴（实机实锤）。现在多挂一路"字刚写完"的敲门
/// （<c>Patches\DropWidgets.cs</c> 钩三个部件的 <c>UpdateContent</c> 后置 →
/// <see cref="NotifyDropItemContentWritten"/>），三路敲门共用同一套读取与去重，只多不少。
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
    /// 现在由「页面激活窗口表」那 200ms 一拍（OnWindowTick → TryAnnounce）持续重试直到内容绑定
    /// （2026-10-10 §四.6·6.1：原来那支无条件常驻的 200ms FastPoll 已整支删除）。</summary>
    static string? _lastSeenText;
    /// <summary>常驻显示页：恒在显示列表里，不是真实弹窗（MDropMain 掉落主界面/Award 获得展示，
    /// 开宝箱/采集时成对激活）。2026-08-12 修复：它们总被 GetAllShowingPage 先命中，
    /// 且在激活后覆盖 _lastActivatedId，导致真实弹窗（GuideNormal 教学引导等）在兜底重试路径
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

    /// <summary>页面激活事件通道（SceneMonitor.OnEvtUIActived 调用）。2026-10-10 起它还兼两件事：
    /// ① 顺带对一次订阅（换图/新 GameInstance 后的重订点）；② 开/续"页面激活窗口表"——
    /// 窗口内才有 200ms 的通用兜底路径，没有页面激活时这支表根本不存在。
    /// <para><b>2026-10-12 收窄</b>：窗口只在"弹窗族页"激活时才开（原来任何页面激活都开 20 秒的表，
    /// 开背包/开设置也白开）；已经在窗口里的时候就只"续"——续之前复用同一个
    /// <see cref="IsPopupFamilyAtPage"/> 判据（见它自己的注释：弹窗关页那一刻必须放行，
    /// 否则"成对激活"的收尾那次会续不上）。</para></summary>
    public static void NotifyPageActivated(EnPageID pageId)
    {
        if (!_running) return;
        EnsureSubscriptions();
        if (IsPopupFamilyAtPage(pageId)) OpenActivationWindow();
        if (!_popupPages.Contains(pageId)) return;
        if (_noTextPages.Contains(pageId)) return;   // 无文本动画容器：不占优先位（2026-08-12）
        _lastActivatedId = (int)pageId;   // 记录最近激活（FindPopupPage 优先找它）
        if (!_residentPages.Contains(pageId)) _lastRealPopupId = (int)pageId;   // 真实弹窗单独记录（2026-08-12：防常驻页覆盖）
        TryAnnounce();
    }

    /// <summary>页面关闭（SceneMonitor.OnEvtUIActived 的 active=false 分支调用，
    /// 接线在 <c>BM/SceneMonitor.cs:344</c>）：横幅/弹窗一关就是"该念掉落的时候"
    /// （2026-09-28 用户定的规矩：等横幅消失才念，不是等多少秒）。
    /// 这条线没接上也不丢功能（窗口表与一次性 20 秒保险都会兜到），只是可能晚 ≤200ms 或最多 20 秒。
    /// 形参 <paramref name="pageId"/> 不参与判断——任何页面关掉都值得试着把攒着的话念出去。</summary>
    public static void NotifyPageClosed(EnPageID pageId)
    {
        try { if (_running) FlushPendingDropSpeech(); } catch { }
    }

    // ── 页面激活窗口表（2026-10-10 性能改造 §四.6·6.1）──
    // 原来本类自管一支**无条件常驻**的 200ms 定时器（FastPoll，全项目唯一）：Mod 一起来就跑，
    // 跟有没有弹窗无关。现在改成两条路：
    //   ① 白名单五页各自订自己的数据 / 挂游戏自己的回调 → 内容一就位就念（零延迟、零轮询）；
    //   ② 通用兜底路径 TryAnnounce()（负责白名单外的新弹窗 + 晚绑定重试）只在"刚有页面激活"的
    //      窗口里跑：任何页面激活即开窗，窗口内 200ms 一拍，**过期 20 秒就把表 Dispose 掉**——
    //      没有页面激活时这支表根本不存在（这才是"撤掉无条件轮询"的落点）。
    // 20 秒的依据：晚绑定实测最坏 17 秒（DropSpecial 视图字段激活后 ~6s 绑定、
    // GuideNormal 激活后 17s 才显示，见 :53-54 与 §四.6·6.1）。
    static System.Threading.Timer? _windowTimer;
    static long _windowUntil;           // 窗口截止时刻（Environment.TickCount）
    const int WindowMs = 20_000;
    const int WindowTickMs = 200;

    /// <summary>"页面在显示中但读不到文本"诊断：本次会话里已经记过的页面号（2026-10-12）。
    /// 原来按 3 秒节流，同一个页面（如教学页 ID=65，正文在官方引导表里、本页字段本来就是空的）
    /// 反复记同一句，实机 12 分钟记了 9 行——改成每个页面号只记一次，仍然抓得住
    /// "弹窗一字不念且日志无痕"那种真故障（2026-09-20 加这条诊断的起因）。</summary>
    static readonly HashSet<int> _emptyTextLogged = new();

    // ── 掉落：防哑巴保险改成"入队时起一支一次性 20 秒延时"（不是周期表）──
    static System.Threading.Timer? _dropGuardTimer;
    static long _lastDropNameDiagTick;      // 掉落条目读不出名/枚举为空的诊断节流（5s）
    static long _lastHoldGuardLogTick;      // 防哑巴保险触发日志节流（3s）
    static long _lastDropHookDiagTick;      // 部件内容钩子"响了却读不到"诊断节流（5s，2026-10-10）
    static bool _dropHookAliveLogged;       // 部件内容钩子首次生效的确认日志（只打一条，2026-10-10）
    static System.Threading.Timer? _dropCoalesceTimer;   // 一次性：同一次拾取里的几件攒成一句（2026-10-10）
    /// <summary>同一次拾取里几件先后写进槽位（小件每件一拍、约 16ms 一件）——攒这么久再开口，
    /// 与今天"面板一次读好几件 → 合成一句"的听感一致（采集一件时只晚 80ms，听不出来）。
    /// <b>只在真有东西攒着时起一次、念掉即 Dispose</b>，不是周期表（与那支已删的 200ms 常驻轮询无关）。</summary>
    const int DropCoalesceMs = 80;
    /// <summary>防哑巴保险：横幅压了这么久还压着就先念（正常路径永远走不到这里；
    /// 用户要的是"等横幅消失"，这条只是防"横幅判定卡住 → 掉落永远哑巴"）。</summary>
    const int DropHoldGuardMs = 20_000;

    // ── 进程级实例令牌（2026-10-10）：热重载时旧程序集的回调可能还挂在游戏的 prop 上
    // （BGW_EventCollection.OnShutdown 只在 CoreCLR 下清字段）→ 所有回调第一句都问一句
    // "槽位还是不是我"，不是就什么都不做（防"响两下"）。──
    const string SlotInstance = "WkAccess.PopupSpeaker.Instance";
    static readonly object _token = new();
    static bool _running;
    static bool IsSlotOwner()
    {
        try { return ReferenceEquals(AppDomain.CurrentDomain.GetData(SlotInstance), _token); }
        catch { return true; }
    }

    // ── (1) 打坐 + 升级：订游戏自己的三个进度 prop（2026-10-10）──
    // 一次订阅同时替掉原来的 MeditationCheck()（武装快照 + 轮询检测灵光点上升）与
    // LevelUpCheck()（轮询检测等级/灵光点上升）——那两套的状态（_medArmed/_medXp/_medLevel/
    // _medTalent/_levelBaseReady/_lastLevel/_lastTalent）全是为"轮询抓不到一帧瞬态"而生的，随轮询一起删。
    // 经验（XpBind）也订，但<b>只在 Reason.Value == 114（打坐）时动作</b>：非 114 的增量归
    // SoundHintSpeaker（它排掉了 114），两边分工、谁也不念两遍。
    static GSUIBiProp<int>? _levelProp, _talentProp, _xpProp;
    static GSUIBiProp<int>.ValueChangedHandler? _hLevel, _hTalent, _hXp;
    static System.Threading.Timer? _progressFlushTimer;   // 一次性：同一次奖励的几个部位攒成一句
    static string? _progXpPart, _progLevelPart, _progTalentPart;   // 本次待念的部位（经验/等级/灵光点）
    static string? _progressLogTag;      // "med"=打坐 / "level"=升级（日志口径沿用 [Meditation]/[LevelUp]）
    const int ProgressCoalesceMs = 60;   // 同一次奖励里几根 prop 先后到达 → 攒 60ms 合成一句

    // ── (2) 喝葫芦：订玩家属性容器上那条属性通知 ──
    // 判据与游戏自己一致（b1.UI\BI_GourdCS.cs:169 判 186 == AttrId 就是饮数）。
    // ⚠ 2026-10-12 改订对象：原来订的是**葫芦控件里那个 DS 容器**
    //（BI_GourdCS.cs:50 AttrContainer = B1GSUIActorMgr.Get(this).GetBattleData<DS_IBUC_AttrContainer>(…)
    // → DS_IBUC_AttrContainer.cs:27 Data.FloatAttrs.BindOnSetIdxValue）。盘上留着的六个会话日志里
    // 那条回调**一次都没来过**（既没有「播报: 回复生命X，剩余Y次」，也没有「跳过异常读数」——
    // 判据挡掉会留痕，什么都没留＝回调压根没响）。而锁血那条路
    //（BattleDamageMonitor.cs:195 取 BGU_DataUtil.GetReadOnlyData<BUC_AttrContainer>(玩家 pawn)
    // → BUC_AttrContainer.cs:283 订阅的是**同一个** FloatAttrs.OnSetIdxValue 事件）实机是活的：
    // 日志里有「钩子回调: attrId=…」（17 个不同 attrId）和 38 次「回满血量」。
    // 两条路取的容器在 b1\BGU_DataUtil.cs:43-46 是**同一个调用**，差别只可能在 actor——
    // 控件那次解析没拿到玩家本体。所以直接取玩家 pawn 的容器。
    // 2026-10-12 第二轮实机：热加载后仍然没播报。日志给的原因不是"订错对象"，是"订得太晚"——
    // 这一版的订阅只挂在"葫芦控件构造"一个时机上，而热加载时控件早就构造完了（本局 07:13:08 热加载，
    // 第一次「已订」是 07:19:46，中间六分半钟压根没订上；那段时间喝的葫芦对播报来说等于没发生）。
    // 修法：把"订一次"从独木桥改成挂在已有的对账点上——① Mod 启动/每次页面激活（EnsureSubscriptions）；
    // ② 游戏自己的两条"换 pawn"事件（变身进出/换角色/过场换人，都用载荷里那只 pawn）；③ 控件构造照旧保留。
    // 三处都只是"对一次账"，引用没变直接返回，没有定时器。
    static BUC_AttrContainer? _gourdContainer;
    static Action<int, float, float>? _gourdHandler;
    static System.Threading.Timer? _gourdTimer;    // 一次性：变化后 200ms 读回复量（不是周期表）
    static float _gourdPrevHp, _gourdPrevMp;       // "喝之前"的血/气力（变化那一拍抓）
    static int _gourdDrinkLeft;                    // 喝完之后剩余饮数
    static long _lastGourdSkipLogTick;             // 垃圾读数跳过日志节流（2026-09-09）
    /// <summary>饮数那条属性的编号（186）。<c>BI_GourdCS.cs:169</c> 自己判的是同一个数。</summary>
    const int GourdDrinkId = (int)EBGUAttrFloat.BloodBottomNum;
    /// <summary>本次订阅是否已经留过"回调真的到达"那一行（每次订上新容器清零）。
    /// 2026-10-12 加：这一版之前，回调入口一行日志都没有——"没订上"和"订上了但判据挡掉"
    /// 在日志里长得一模一样（都是什么都没有）。加这一行之后一眼能分清。</summary>
    static bool _gourdCallbackSeen;
    // ── 订游戏自己的"操控 pawn 变了"（变身/换角色/过场换人，2026-10-12）──
    // 换 pawn 就是换属性容器；光靠"控件构造 / 页面激活"那几次对账，换 pawn 那一刻可能正好
    // 不在对账点上（本例：控件那次构造落在过场里）。模式照 SkillCdMonitor.SubscribePawnChange。
    // ⚠ 2026-10-12 18:4x 定案（两轮"喝完没动静"，§十四）：**两条事件都订，并且一律用载荷里那只 pawn**。
    //   ① Evt_BPS_OnControlledPawnChange（Del_Param_APawn）：只在"游戏新生成一个 pawn 并 possess"时发
    //      （发点仅 BGUFuncLibPlayer.cs:43/72），但它在 BGUFinishSpawningActorAndECSBeginPlay **之后**发
    //      ⇒ 这一拍新 pawn 的数据最齐。17:5x 那一版丢开载荷去问 GetControlledPawn()，换回本体那一拍
    //      问到的还是刚交出去的那只 ⇒ 静默不重订，订阅留在旧容器尸体上（18:21:20.511 InteractTracker
    //      那行"操控 pawn 变了"证明这条事件当时确实发了）。
    //   ② Evt_OnControlledPawnChange_Local（Del_Param_Actor_Actor，载荷旧/新）：发点是控制器原生
    //      OnPossessedPawnChanged（BGP_PlayerControllerCS.cs:313 Bind → :458 Invoke），每次 pawn 指针
    //      变化都发，但**比①早**（Possess 先发生）⇒ 那一拍容器常常还没建好，会留一行"还没建好"，① 再来。
    static BPS_GSEventCollection? _gourdPawnCol;
    static Del_Param_APawn? _gourdPawnHandler;
    static Del_Param_Actor_Actor? _gourdPossessHandler;
    static bool _gourdPawnSubscribed;
    static APawn? _gourdPawnSeen;                  // 同一只 pawn 只留一行"换 pawn 了"（只节流日志）
    /// <summary>变化后等这么久再读血量/气力：治疗还没落地，同一拍读会读成 0（只报剩余）。</summary>
    const int GourdReplyDelayMs = 200;

    // ── 掉落面板朗读（2026-08-12 建，2026-09-21 停用，2026-09-28 回退重启 + 横幅让路）──
    /// <summary>已抓到的掉落键（"槽位索引|获得X×N" / "mid|…" / "spirit|…"）：槽位退场即移除，
    /// 槽位复用后同物品可再念。注意它记的是"**抓到了**"，不是"念了"——开口时机由待念队列另管。</summary>
    static readonly HashSet<string> _announcedDropKeys = new();
    /// <summary>待念队列：面板上抓到的新东西先攒这里。有横幅在屏上就压着，等横幅消失再一起念。</summary>
    static readonly List<string> _pendingDropSpeech = new();

    // ── (3) 掉落敲门声：订掉落面板自己的数据 prop（2026-10-10）──
    // 游戏自己的绑定见 B1UI.GSUI\UIMDropMain.cs:195 BindValueToCustom(DropMainData.DropItemData, OnDropItemChange)
    // 与 :199（SpecialTips）；prop 本身声明在 DSDropMain.cs:161 / :171（类型是 DSDropMain 的嵌套 GSAction 子类）。
    // ⚠ 敲门声只决定"什么时候去读面板"——文本一个字都不由它生成（见 DropKnock）。
    static GSUIPage? _dropPage;                    // 常驻的 UIMDropMain 实例
    static long _dropPropCheckTick;                // 掉落 prop 复查节流（2s，只在页面激活事件里走到）
    static GSUIBiProp<DSDropMain.ASetDropItem>? _dropItemDataProp;
    static GSUIBiProp<EDropSpecialTipsType>? _specialTipsProp;
    static GSUIBiProp<DSDropMain.ASetDropItem>.ValueChangedHandler? _hDropItemData;
    static GSUIBiProp<EDropSpecialTipsType>.ValueChangedHandler? _hSpecialTips;

    // ── (4) 弹窗正文：白名单页自己的数据 prop（订在各自页面构造钩子里，见 Patches\UI*.cs）──
    /// <summary>UICommTips 的提示数据：39/40/98 三个页面 ID 共用同一个 DSCommTips，
    /// 三支 prop（TipsData/BlockTipsData/GMTipsData）各订一次 → 用列表存。</summary>
    static readonly List<GSUIBiProp<DSTipsData>> _commTipsProps = new();
    static GSUIBiProp<DSTipsData>.ValueChangedHandler? _hCommTips;
    static GSUIBiProp<BUI_Widget>? _simpleTipsProp;
    static GSUIBiProp<BUI_Widget>.ValueChangedHandler? _hSimpleTips;
    static GSUIBiProp<DSGuide.AUpdateGroupGuideState>? _guideGroupProp;
    static GSUIBiProp<DSGuide.AUpdateNodeGuideState>? _guideNodeProp;
    static GSUIBiProp<DSGuide.AUpdateGroupGuideState>.ValueChangedHandler? _hGuideGroup;
    static GSUIBiProp<DSGuide.AUpdateNodeGuideState>.ValueChangedHandler? _hGuideNode;

    // ── (5) 补上白名单还缺的两支 prop（2026-10-12 收窄本项第三件）──
    // 目标：`DSAward.AwardList`（声明 _decomp-b1ui\B1UI.GSUI\DSAward.cs:54，写点 :80
    // DoASetAwardList，类型 GSUIBiProp<List<ItemOne>>）与 `DSDropSpecial.DropData`
    // （声明 DSDropSpecial.cs:32，写点 :46 DoASetDropData，类型 GSUIBiProp<ItemOne>）。
    // 这两支是"内容刚被写进数据"的敲门声，比"页面控件树里能读到字"早——所以订上它们之后，
    // 通用路（那支 20 秒窗口表）就只剩"真·未知弹窗"要兜了。
    //
    // ⚠ 为什么走反射而不是直接写 `GSUIBiProp<ItemOne>`：`ItemOne` 这个类型在本地两份反编译
    //   源码里都查不到（UIDropSpecial.cs 的注释里已经记过同一件事，见 Patches\UIDropSpecial.cs:14），
    //   写不出编译期类型实参。而 `GSUIBiProp<T>.OnValueChanged` 是**公开委托字段**
    //   （_decomp-b1ui\b1\GSUIBiProp.cs:7），所以照 GSDObject.cs:92 那套 Delegate.Combine 的
    //   口径，用反射往那个字段上 **Combine** 一个 `ValueChangedHandler` 委托即可——
    //   ⚠ 只能 Combine、不能直接 SetValue 覆盖：那个字段上已经挂着官方
    //   `BindValueToCustom` 留下的回调（UIAward.cs:49 / UIDropSpecial.cs:51），覆盖＝把游戏自己
    //   的 UI 刷新回调抹掉（本仓铁律：prop 只能 +=）。值类型 T 是什么在这里不影响回调
    //   （回调里一个字都不读参数，只是"有人在门上敲了一下"）。
    sealed class ContentPropBinding
    {
        public object Store = null!;          // DS 实例（退订时按它减）
        public System.Reflection.FieldInfo? Field;   // prop 字段（OnValueChanged 从它取现值）
        public Delegate? Handler;             // 订上去的那个委托（退订用同一个实例）
    }
    static readonly List<ContentPropBinding> _contentProps = new();
    static Type? _contentHandlerType;         // GSUIBiProp<>.ValueChangedHandler 的开放泛型定义（缓存）

    /// <summary>启动（SceneMonitor.Start 调用）。2026-10-10 起本类**没有常驻定时器**了：
    /// 这里只置令牌、清状态，并补订一次游戏 prop（世界还没起来就等下一次页面激活事件重试）。</summary>
    public static void Start()
    {
        _running = true;
        try { AppDomain.CurrentDomain.SetData(SlotInstance, _token); } catch { }
        _lastSeenText = null;
        // 热重载复位掉落朗读状态（旧程序集残留的键/待念队列不许接着用，2026-09-28）
        _announcedDropKeys.Clear();
        _pendingDropSpeech.Clear();
        _progXpPart = _progLevelPart = _progTalentPart = null;
        _progressLogTag = null;
        A11yLog.Info("[Popup] ✅ 弹窗朗读改为事件驱动（白名单五页订 prop / 挂游戏回调 + 页面激活窗口表；"
                     + "原来的无条件 200ms 定时器已删）");
        try { FThreading.RunOnGameThread(() => { try { EnsureSubscriptions(); } catch { } }); } catch { }
    }

    /// <summary>停止（SceneMonitor.Stop 调用，Mod 卸载/热重载）：停表 + 退订全部。</summary>
    public static void Stop()
    {
        _running = false;
        try { _windowTimer?.Dispose(); } catch { }
        _windowTimer = null;
        _windowUntil = 0;
        try { _dropGuardTimer?.Dispose(); } catch { }
        _dropGuardTimer = null;
        try { _dropCoalesceTimer?.Dispose(); } catch { }
        _dropCoalesceTimer = null;
        try { _progressFlushTimer?.Dispose(); } catch { }
        _progressFlushTimer = null;
        UnsubscribeProgress();
        UnsubscribeDropPanel();
        UnsubscribeCommTips();
        UnsubscribeSimpleTips();
        UnsubscribeGuide();
        UnsubscribePageContentProps();
        UnhookGourdContainer();
        UnsubscribeGourdPawnChange();
        try
        {
            if (ReferenceEquals(AppDomain.CurrentDomain.GetData(SlotInstance), _token))
                AppDomain.CurrentDomain.SetData(SlotInstance, null);
        }
        catch { }
    }

    // ─────────────── 页面激活窗口表（替掉原来的无条件 200ms 轮询）───────────────

    /// <summary>任何"弹窗族页"激活都开/续一次窗口：窗口内 200ms 一拍跑通用兜底路径，过期自动关表。
    /// 没有弹窗族页面激活时，这支表根本不存在（连 Timer 对象都没有）。
    /// 2026-10-12 收窄：开表前提从"任何页面"改成"弹窗族页面"（<see cref="IsPopupFamilyAtPage"/>）。</summary>
    static void OpenActivationWindow()
    {
        _windowUntil = Environment.TickCount + WindowMs;
        if (_windowTimer != null) return;   // 已在窗口里 → 只是把截止时刻往后推
        _windowTimer = new System.Threading.Timer(_ => OnWindowTick(), null, WindowTickMs, WindowTickMs);
        A11yLog.Debug($"[Popup] 页面激活窗口表开启（{WindowMs / 1000}s 无激活即自动关表）");
    }

    /// <summary>这一拍值不值得干活：<b>有没有弹窗族的页面在台上</b>。
    /// 判据一律走 <see cref="GameState.IsPageOpen"/>（纯托管账、锁内 HashSet 查询，不碰引擎）——
    /// 常驻页 <c>MDropMain</c>/<c>Award</c> 也算弹窗族（掉落槽位是瞬态，见 §四.6·6.1(3)），
    /// 它们恒在显示列表，所以这条闸不会把掉落面板的敲门声挡掉。</summary>
    static bool AnyPopupFamilyOpen()
    {
        try
        {
            foreach (var p in _popupPages)
                if (GameState.IsPageOpen((int)p)) return true;
        }
        catch { }
        return false;
    }

    /// <summary>这次页面事件该不该让它开/续窗口：事件里的页本身是弹窗族，
    /// <b>或者</b>此刻台上还留着弹窗族的页。
    /// <para>为什么"事件里的页本身"要单独放行：关页那一刻（<c>active=false</c>，
    /// <c>SceneMonitor.OnEvtUIActived</c>）正是"横幅消失才念掉落"的最准触发点
    /// （<see cref="NotifyPageClosed"/> 走的就是这条路）——那一拍台上的弹窗族页已经没了，
    /// 只看 <see cref="AnyPopupFamilyOpen"/> 会把这次续窗拦掉，常驻页与真实弹窗
    /// "成对激活"的收尾就断在这里。</para></summary>
    static bool IsPopupFamilyAtPage(EnPageID pageId)
        => _popupPages.Contains(pageId) || AnyPopupFamilyOpen();

    /// <summary>窗口内一拍（Timer 线程 → 游戏线程）：通用兜底 TryAnnounce + 掉落敲一下 +
    /// 待念队列检查（横幅走了就开口）。
    /// <para>2026-10-12：把上面的判据在窗口内也复用一次（第一道便宜闸，跑在投递之前）——
    /// 窗口期内玩家可能早把弹窗关掉去开背包了，那一拍就不必再往游戏线程上投。
    /// 这一道只挡"整支都没人看"的空转：<b>常驻页在台上就算有弹窗族</b>，所以掉落敲门声不受影响。</para></summary>
    static void OnWindowTick()
    {
        try
        {
            if (Environment.TickCount > _windowUntil)
            {
                try { _windowTimer?.Dispose(); } catch { }
                _windowTimer = null;
                A11yLog.Debug("[Popup] 页面激活窗口表已关（20s 无页面激活）");
                return;
            }
            if (!AnyPopupFamilyOpen() && !IsBannerShowing()) return;   // 没人看 → 这一拍不投递
            FThreading.RunOnGameThread(() =>
            {
                try
                {
                    if (!_running) return;
                    TryAnnounce();            // 通用兜底路径（白名单外的新弹窗 + 晚绑定重试）
                    DropKnock();              // 掉落：窗口内也看一眼面板（槽位显示是瞬态，见 §四.6·6.1(3)）
                    FlushPendingDropSpeech();
                }
                catch { }
            });
        }
        catch { }
    }

    // ─────────────── 页面"晚显示"钩子（2026-10-12，收窄本项的第三件）───────────────
    // 挂 GSUIPage.OnUILateShowImpl 后置（声明 _decomp-b1ui\GSE.GSUI\GSUIPage.cs:759，
    // 调用点 :501 —— 页面第 2 帧 OnInitWidget 之后），见 A11yMod\Patches\GSUIPageFocusAndLateShow.cs。
    // 命中弹窗族就先试读一次：通用路径原来最早也要等 200ms 那一拍，现在省掉这段延迟
    // （⚠ 白名单五页各自的 prop/钩子照旧是主路径，这一条只是"早看一眼"）。
    // 注意它够不着"实测 6~17 秒晚绑定"那种情况（页面第 2 帧就来），20 秒上界一个字没动。

    /// <summary>某个页面刚跑完 <c>OnUILateShowImpl</c>（页面第 2 帧）。命中弹窗族就立刻按通用路径试读一次，
    /// 并把本页的数据 prop 补订上（页 42/17 的 <c>AwardList</c>/<c>DropData</c>，见
    /// <see cref="SubscribePageContentProps"/>——那里说明为什么走反射）。</summary>
    public static void NotifyPageLateShown(GSUIPage? page)
    {
        try
        {
            if (!_running || page == null) return;
            var id = (EnPageID)page.PageID;
            if (!IsPopupFamilyAtPage(id)) return;
            SubscribePageContentProps(page);
            TryAnnounce();   // 第 2 帧读到内容的情况很少（多数是晚绑定）→ 读不到什么都不做，
                             // 交给刚订上的 prop、白名单页各自的钩子、以及那支窗口表。
        }
        catch { }
    }

    // ─────────────── 页 42/17 的数据 prop（补上白名单还缺的两支，2026-10-12）───────────────

    /// <summary>订这一页 DataStore 上的"内容 prop"。目前只认页 42（<c>UIAward</c>，字段
    /// <c>AwardData</c> → <c>AwardList</c>，<c>_decomp-b1ui\B1UI.GSUI\UIAward.cs:15/49</c>）
    /// 与页 17（<c>UIDropSpecial</c>，字段 <c>SpecialData</c> → <c>DropData</c>）。
    /// <para><c>DSAward</c> 是服务级单例（<c>UIAward.cs:38 GSG.DStoreSvc.GetDSAward()</c>），
    /// DS 换实例就退旧订新——照 <see cref="EnsureDropPanelSubscription"/> 的口径。</para></summary>
    static void SubscribePageContentProps(GSUIPage page)
    {
        try
        {
            string? storeField = (EnPageID)page.PageID switch
            {
                EnPageID.Award => "AwardData",
                EnPageID.DropSpecial => "SpecialData",
                _ => null,
            };
            if (storeField == null) return;

            var store = ReflectCache.FieldValue(page, storeField);
            if (store == null) return;
            if (_contentProps.Count > 0 && ReferenceEquals(_contentProps[0].Store, store)) return;   // 已订过这一份 DS

            UnsubscribePageContentProps();
            _contentHandlerType ??= typeof(GSUIBiProp<object>).GetNestedType("ValueChangedHandler");
            if (_contentHandlerType == null)
            {
                A11yLog.Warning("[Popup] 找不到 GSUIBiProp<>.ValueChangedHandler，Award/DropSpecial 内容敲门声没订上（本项无兜底，仅晚 ≤200ms）");
                return;
            }

            int n = 0;
            foreach (var f in store.GetType().GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
            {
                if (f.Name != "AwardList" && f.Name != "DropData") continue;
                var prop = f.GetValue(store);
                if (prop == null) continue;
                var propHandlerField = prop.GetType().GetField("OnValueChanged");
                if (propHandlerField == null) continue;
                var ht = _contentHandlerType.MakeGenericType(f.FieldType.GetGenericArguments()[0]);
                // ⚠ 别写 `this: null` 这种命名实参：语言版本不够（CS1026），传位置实参即可。
                var h = Delegate.CreateDelegate(ht, null, GetContentChangedMethod());
                // ⚠ Combine 而不是赋值：这一步必须保住官方自己的订阅（BindValueToCustom 也是 Combine）。
                var cur = propHandlerField.GetValue(prop) as Delegate;
                propHandlerField.SetValue(prop, Delegate.Combine(cur, h));
                _contentProps.Add(new ContentPropBinding { Store = store, Field = f, Handler = h });
                n++;
            }
            if (n > 0)
                A11yLog.Info($"[Popup] ✅ 已订 {store.GetType().Name} 的内容敲门声（{n} 支：{storeField}.AwardList/DropData）");
            else
                A11yLog.Warning($"[Popup] {store.GetType().Name} 上没找到 AwardList/DropData 字段，内容敲门声没订上（本项无兜底，仅晚 ≤200ms）");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[Popup] 订 Award/DropSpecial 内容 prop 失败（本项无兜底，仅晚 ≤200ms）: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>退订那两支内容 prop（卸载/换 DS/重订前；幂等）。</summary>
    static void UnsubscribePageContentProps()
    {
        foreach (var b in _contentProps)
        {
            try
            {
                var prop = b.Field?.GetValue(b.Store);
                var f = prop?.GetType().GetField("OnValueChanged");
                if (f == null || b.Handler == null) continue;
                var cur = f.GetValue(prop) as Delegate;
                if (cur == null) continue;
                f.SetValue(prop, Delegate.Remove(cur, b.Handler));
            }
            catch { }
        }
        _contentProps.Clear();
    }

    /// <summary>回调目标方法（<see cref="ContentPropChanged"/>）——它三个形参都是 <c>object</c>，
    /// 直接绑到任意 <c>ValueChangedHandler</c> 上（委托形参逆变，绑定时只按签名兼容匹配；
    /// 我们一个参数都不读，所以 T 是什么不影响）。</summary>
    static System.Reflection.MethodInfo GetContentChangedMethod()
        => typeof(PopupSpeaker).GetMethod(nameof(ContentPropChanged),
               System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;

    /// <summary>内容刚被写进 DS（页 42 的奖励列表 / 页 17 的特殊掉落）→ 立刻按通用路径读一次并念。
    /// 与白名单页各自的钩子（<c>Patches\UIAward.cs</c> / <c>Patches\UIDropSpecial.cs</c>）
    /// 同一个瞬间，重复叫不会重念（<see cref="TryAnnounce"/> 里有文本去重）。</summary>
    static void ContentPropChanged(object? reason, object? oldValue, object? newValue)
    {
        try { if (_running && IsSlotOwner()) NotifyPageContentReady(); }
        catch { }
    }

    // ─────────────── 订阅（一律 prop.OnValueChanged += handler；值相等不发 → 订时对账）───────────────

    /// <summary>换图 / 新 GameInstance 后的重订点（引用比对、幂等）。
    /// 调用点：<see cref="NotifyPageActivated"/>（每次页面激活都顺带对一次）与 <see cref="Start"/>。
    /// <para>2026-10-12 加葫芦两件：<b>订游戏自己那条"操控 pawn 变了"</b>（每次换 possess 的 pawn，
    /// 换 pawn 就是换容器；用的 <c>Evt_OnControlledPawnChange_Local</c>，见字段块里那段说明），
    /// 以及<b>顺带对一次葫芦容器</b>——原来只在"葫芦控件构造"那一刻订，热加载时控件早构造完了，
    /// 于是热加载后要一直等到下一次 HUD 重建才订得上（本局实测差六分半钟）。</para></summary>
    static void EnsureSubscriptions()
    {
        SubscribeProgress();
        EnsureDropPanelSubscription();
        SubscribeGourdPawnChange();
        HookGourdContainer();
    }

    // ── (1) 打坐 + 升级 ──────────────────────────────────────────────────────

    /// <summary>订等级 / 灵光点 / 经验三个 prop（打坐与升级共用一套）。
    /// <b>经验只订来认"打坐那一笔"</b>：非 114 的经验增量归 <c>SoundHintSpeaker.HookXpBind</c>
    /// （它自己在 <c>:455</c> 排掉了 114）→ 两边分工，谁也不念两遍。</summary>
    static void SubscribeProgress()
    {
        try
        {
            var level = GSG.GamePlayer?.Base?.LevelBind;                  // CommB1\DSRoleBase.cs:55
            if (level != null && !ReferenceEquals(level, _levelProp))
            {
                if (_levelProp != null && _hLevel != null) _levelProp.OnValueChanged -= _hLevel;
                _hLevel ??= OnLevelChanged;
                level.OnValueChanged += _hLevel;
                _levelProp = level;
                A11yLog.Info($"[Popup] ✅ 已订等级变化（当前 {level.Value}）");
            }

            var talent = GSG.GamePlayer?.Actor?.Progress?.TalenPointBind;   // CommB1\DSActorProgress.cs:33
            if (talent != null && !ReferenceEquals(talent, _talentProp))
            {
                if (_talentProp != null && _hTalent != null) _talentProp.OnValueChanged -= _hTalent;
                _hTalent ??= OnTalentPointChanged;
                talent.OnValueChanged += _hTalent;
                _talentProp = talent;
                A11yLog.Info($"[Popup] ✅ 已订灵光点变化（当前 {talent.Value}）");
            }

            var xp = GSG.GamePlayer?.Actor?.Progress?.XpBind;               // CommB1\DSActorProgress.cs:33
            if (xp != null && !ReferenceEquals(xp, _xpProp))
            {
                if (_xpProp != null && _hXp != null) _xpProp.OnValueChanged -= _hXp;
                _hXp ??= OnXpChanged;
                xp.OnValueChanged += _hXp;
                _xpProp = xp;
                A11yLog.Info($"[Popup] ✅ 已订经验变化（只认打坐那一笔；当前 {xp.Value}）");
            }
        }
        catch (Exception ex) { A11yLog.Warning($"[Popup] 订进度 prop 失败（下个页面激活事件会重试）: {ex.Message}"); }
    }

    static void UnsubscribeProgress()
    {
        try { if (_levelProp != null && _hLevel != null) _levelProp.OnValueChanged -= _hLevel; } catch { }
        try { if (_talentProp != null && _hTalent != null) _talentProp.OnValueChanged -= _hTalent; } catch { }
        try { if (_xpProp != null && _hXp != null) _xpProp.OnValueChanged -= _hXp; } catch { }
        _levelProp = null;
        _talentProp = null;
        _xpProp = null;
    }

    /// <summary>经验变化——<b>只认打坐那一笔（Reason.Value == 114）</b>。
    /// 非 114 的经验增量由 <c>SoundHintSpeaker.OnXpChanged</c> 念（它自己排掉了 114），
    /// 所以这里排掉非 114 不会漏、也不会重复。守卫照抄游戏 <c>UIMDropMain.OnExpChange</c>
    /// （<c>:219-234</c>）：<c>Reason.Value != 206</c>（绑定初始化/读档回填）、<c>114</c> 走打坐。
    /// ⚠ <c>105</c> 那条排除项属于灵光点支（<c>:238</c>），与 XpBind 无关，不要套到这里。</summary>
    static void OnXpChanged(ChangeReason reason, int oldValue, int newValue)
    {
        try
        {
            if (!_running || !IsSlotOwner()) return;
            if (!GameState.IsInGame) return;
            int r = reason?.Value ?? 0;
            if (r == 206) return;              // 绑定初始化/读档回填
            if (r != 114) return;              // 非打坐的经验增量归 SoundHintSpeaker
            if (newValue <= oldValue) return;  // 只认上升
            QueueProgressPart("med", $"获得经验{newValue - oldValue}");
        }
        catch (Exception ex) { A11yLog.Warning($"[Popup] 经验变化处理异常: {ex.Message}"); }
    }

    /// <summary>等级变化。守卫照抄游戏自己的 <c>UIMDropMain.OnLevelChange</c>
    /// （<c>B1UI.GSUI\UIMDropMain.cs:253-262</c>）：<c>Reason.Value != 206</c>（206 = 绑定初始化 /
    /// 读档回填，不是真变化）、旧值≠新值、只认上升。<c>Reason.Value == 114</c> = 打坐奖励
    /// （同一个数字游戏自己用在 <c>:223/:240/:257</c> 三处）。</summary>
    static void OnLevelChanged(ChangeReason reason, int oldValue, int newValue)
    {
        try
        {
            if (!_running || !IsSlotOwner()) return;
            if (!GameState.IsInGame) return;
            int r = reason?.Value ?? 0;
            if (r == 206) return;              // 绑定初始化/读档回填
            if (newValue <= oldValue) return;  // 只认上升（等级只升不减）
            QueueProgressPart(r == 114 ? "med" : "level", "等级提升");
        }
        catch (Exception ex) { A11yLog.Warning($"[Popup] 等级变化处理异常: {ex.Message}"); }
    }

    /// <summary>灵光点变化。守卫照抄游戏自己的 <c>UIMDropMain.OnTalenPointChange</c>
    /// （<c>:236-251</c>）：<c>!= 206</c>、旧值≠新值、<c>OldValue &lt;= NewValue</c>（只认上升），
    /// 灵光点这一支游戏还额外排掉 <c>105</c>（另一个会给灵光点的来源，游戏不让它进掉落面板）。</summary>
    static void OnTalentPointChanged(ChangeReason reason, int oldValue, int newValue)
    {
        try
        {
            if (!_running || !IsSlotOwner()) return;
            if (!GameState.IsInGame) return;
            int r = reason?.Value ?? 0;
            if (r == 206) return;              // 绑定初始化/读档回填
            if (r == 105) return;              // 游戏自己排掉的另一路灵光点来源
            if (newValue <= oldValue) return;  // 只认上升（灵光点单调递增）
            QueueProgressPart(r == 114 ? "med" : "level", $"灵光点 +{newValue - oldValue}");
        }
        catch (Exception ex) { A11yLog.Warning($"[Popup] 灵光点变化处理异常: {ex.Message}"); }
    }

    /// <summary>把本次奖励的部位攒起来：同一次奖励里经验/等级/灵光点几根 prop 会先后到达，
    /// 原来轮询是"同一拍一起读、拼成一句念"，这里用一支<b>一次性</b> 60ms 延时合成一句
    /// （文本与今天逐字一致：打坐=经验/灵光点/等级，升级=等级/灵光点，见 FlushProgress）。</summary>
    static void QueueProgressPart(string path, string part)
    {
        if (_progressLogTag != null && _progressLogTag != path) FlushProgress();   // 换了来源 → 先把旧的念掉
        _progressLogTag = path;
        if (part.StartsWith("获得经验", StringComparison.Ordinal)) _progXpPart = part;
        else if (part == "等级提升") _progLevelPart = part;
        else _progTalentPart = part;
        try { _progressFlushTimer?.Dispose(); } catch { }
        _progressFlushTimer = new System.Threading.Timer(_ =>
        {
            try { FThreading.RunOnGameThread(() => { try { if (_running) FlushProgress(); } catch { } }); } catch { }
        }, null, ProgressCoalesceMs, System.Threading.Timeout.Infinite);
    }

    /// <summary>念攒好的奖励文本。顺序按来源还原今天的两套口径：
    /// 打坐是"获得经验X／灵光点 +N／等级提升"（<c>MeditationCheck</c> 的 parts 顺序），
    /// 升级是"等级提升／灵光点 +N"（<c>LevelUpCheck</c> 的顺序）；日志前缀与播报通道也各自沿用
    /// （<c>[Meditation] 打坐奖励</c> / <c>[LevelUp] 播报</c>，都进复查记录 + 被动播报通道）。</summary>
    static void FlushProgress()
    {
        var xp = _progXpPart;
        var lv = _progLevelPart;
        var tp = _progTalentPart;
        _progXpPart = _progLevelPart = _progTalentPart = null;
        bool med = _progressLogTag == "med";
        _progressLogTag = null;

        var parts = new List<string>();
        if (med)
        {
            if (xp != null) parts.Add(xp);
            if (tp != null) parts.Add(tp);
            if (lv != null) parts.Add(lv);
        }
        else
        {
            if (lv != null) parts.Add(lv);
            if (tp != null) parts.Add(tp);
        }
        if (parts.Count == 0) return;

        var text = string.Join("，", parts);
        if (med) A11yLog.Info($"[Meditation] 打坐奖励: {text}");
        else A11yLog.Info($"[LevelUp] 播报: {text}");
        SpeechHistory.Add(text);   // 复查记录（Ctrl+L）：打坐奖励/升级都属于"获得"
        PassiveSpeech.Announce(text);
    }

    // ── (3) 掉落敲门声 ───────────────────────────────────────────────────────

    /// <summary>订掉落面板自己的两个数据 prop（常驻页 UIMDropMain 的 <c>DropMainData</c>）。
    /// 常驻页不是保活页，DS 随页面实例走 → 换了实例就退旧订新（每 2s 最多复查一次）。</summary>
    static void EnsureDropPanelSubscription()
    {
        try
        {
            // 已经订上 → 每 2 秒最多复查一次页面实例（换图/关页后 DS 会换，别订在死对象上）
            if (_dropItemDataProp != null && Environment.TickCount - _dropPropCheckTick < 2000) return;
            _dropPropCheckTick = Environment.TickCount;
            var page = FindDropPage();
            if (page == null) return;
            var ds = ReflectCache.FieldValue(page, "DropMainData");
            if (ds == null) return;
            var itemProp = ReflectCache.FieldValue(ds, "DropItemData") as GSUIBiProp<DSDropMain.ASetDropItem>;
            if (itemProp == null)
            {
                A11yLog.Warning("[Popup] 找不到 DSDropMain.DropItemData，掉落敲门声没订上（本项无兜底）");
                return;
            }
            _hDropItemData ??= OnDropItemDataChanged;
            if (ReferenceEquals(itemProp, _dropItemDataProp)) { _dropPage = page; return; }   // 还是同一张 DS
            UnsubscribeDropPanel();
            itemProp.OnValueChanged += _hDropItemData;
            _dropItemDataProp = itemProp;
            _dropPage = page;

            var tipsProp = ReflectCache.FieldValue(ds, "SpecialTips") as GSUIBiProp<EDropSpecialTipsType>;
            if (tipsProp != null)
            {
                _hSpecialTips ??= OnSpecialTipsChanged;
                tipsProp.OnValueChanged += _hSpecialTips;
                _specialTipsProp = tipsProp;
            }
            A11yLog.Info($"[Popup] ✅ 已订掉落敲门声（DSDropMain.DropItemData{(tipsProp != null ? " + SpecialTips" : "")}）");
        }
        catch (Exception ex) { A11yLog.Warning($"[Popup] 订掉落敲门声失败（下个页面激活事件重试）: {ex.Message}"); }
    }

    static void UnsubscribeDropPanel()
    {
        try { if (_dropItemDataProp != null && _hDropItemData != null) _dropItemDataProp.OnValueChanged -= _hDropItemData; } catch { }
        try { if (_specialTipsProp != null && _hSpecialTips != null) _specialTipsProp.OnValueChanged -= _hSpecialTips; } catch { }
        _dropItemDataProp = null;
        _specialTipsProp = null;
        _dropPage = null;
    }

    static void OnDropItemDataChanged(ChangeReason reason, DSDropMain.ASetDropItem oldValue, DSDropMain.ASetDropItem newValue)
    {
        try { if (_running && IsSlotOwner()) DropKnock(); }
        catch (Exception ex) { A11yLog.Warning($"[Popup] 掉落敲门声处理异常: {ex.Message}"); }
    }

    static void OnSpecialTipsChanged(ChangeReason reason, EDropSpecialTipsType oldValue, EDropSpecialTipsType newValue)
    {
        try { if (_running && IsSlotOwner()) DropKnock(); }
        catch (Exception ex) { A11yLog.Warning($"[Popup] 特殊提示敲门声处理异常: {ex.Message}"); }
    }

    // ── (4) 弹窗正文：白名单页自己的数据 prop（补丁在 Patches\UI*.cs 里调下面这些 Hook）──

    /// <summary>订 UICommTips 的一支提示数据（页 39/40/98 共用同一个 DSCommTips，三支都要订）。</summary>
    public static void HookCommTips(GSUIBiProp<DSTipsData>? prop)
    {
        try
        {
            if (prop == null) { A11yLog.Warning("[Popup] UICommTips 有一支提示 prop 没找到（本项无兜底）"); return; }
            if (_commTipsProps.Contains(prop)) return;   // 已订过这一支
            _hCommTips ??= OnCommTipsChanged;
            prop.OnValueChanged += _hCommTips;
            _commTipsProps.Add(prop);
            A11yLog.Info($"[Popup] ✅ 已订 UICommTips 提示数据（第 {_commTipsProps.Count} 支）");
        }
        catch (Exception ex) { A11yLog.Warning($"[Popup] 订 UICommTips 失败: {ex.Message}"); }
    }

    static void UnsubscribeCommTips()
    {
        foreach (var p in _commTipsProps)
        {
            try { if (_hCommTips != null) p.OnValueChanged -= _hCommTips; } catch { }
        }
        _commTipsProps.Clear();
    }

    static void OnCommTipsChanged(ChangeReason reason, DSTipsData oldValue, DSTipsData newValue)
    {
        try
        {
            if (!_running || !IsSlotOwner()) return;
            // 纯托管闸（廉价）：不在提示页上就不动作（DSTips/提示 DS 是共用的，别被别的页面带响）
            if (!GameState.IsPageOpen((int)EnPageID.CommTips)
                && !GameState.IsPageOpen((int)EnPageID.CommTipsBlock)
                && !GameState.IsPageOpen((int)EnPageID.GMCommTips)) return;
            NotifyPageContentReady();
        }
        catch { }
    }

    /// <summary>订 UISimpleTips 的焦点控件（DSTips 是服务级单例，会跟着别的页面变 → 靠纯托管闸过滤）。</summary>
    public static void HookSimpleTips(GSUIBiProp<BUI_Widget>? prop)
    {
        try
        {
            if (prop == null) { A11yLog.Warning("[Popup] UISimpleTips 的焦点 prop 没找到（本项无兜底）"); return; }
            if (ReferenceEquals(prop, _simpleTipsProp)) return;
            UnsubscribeSimpleTips();
            _hSimpleTips ??= OnSimpleTipsChanged;
            prop.OnValueChanged += _hSimpleTips;
            _simpleTipsProp = prop;
            A11yLog.Info("[Popup] ✅ 已订 UISimpleTips 焦点控件");
        }
        catch (Exception ex) { A11yLog.Warning($"[Popup] 订 UISimpleTips 失败: {ex.Message}"); }
    }

    static void UnsubscribeSimpleTips()
    {
        try { if (_simpleTipsProp != null && _hSimpleTips != null) _simpleTipsProp.OnValueChanged -= _hSimpleTips; } catch { }
        _simpleTipsProp = null;
    }

    static void OnSimpleTipsChanged(ChangeReason reason, BUI_Widget oldValue, BUI_Widget newValue)
    {
        try
        {
            if (!_running || !IsSlotOwner()) return;
            if (!GameState.IsPageOpen((int)EnPageID.SimpleTips)) return;   // 纯托管闸
            NotifyPageContentReady();
        }
        catch { }
    }

    /// <summary>订引导页（65 普通引导 / 84 再入轮回那一族）的引导状态。DSGuide 是服务级单例
    /// （<c>UIGuideBase.cs:51 GSG.DStoreSvc.GetDStore&lt;DSGuide&gt;()</c>）→ 订一次即可，
    /// 页面的书写由通用路径 <see cref="TryAnnounce"/> 负责。</summary>
    public static void HookGuide(GSUIBiProp<DSGuide.AUpdateGroupGuideState>? group,
                                 GSUIBiProp<DSGuide.AUpdateNodeGuideState>? node)
    {
        try
        {
            if (group != null && !ReferenceEquals(group, _guideGroupProp))
            {
                UnsubscribeGuide();
                _hGuideGroup ??= OnGuideChanged;
                group.OnValueChanged += _hGuideGroup;
                _guideGroupProp = group;
                A11yLog.Info("[Popup] ✅ 已订引导状态（组）");
            }
            if (node != null && !ReferenceEquals(node, _guideNodeProp))
            {
                _hGuideNode ??= OnGuideNodeChanged;
                node.OnValueChanged += _hGuideNode;
                _guideNodeProp = node;
                A11yLog.Info("[Popup] ✅ 已订引导状态（节点）");
            }
        }
        catch (Exception ex) { A11yLog.Warning($"[Popup] 订引导状态失败: {ex.Message}"); }
    }

    static void UnsubscribeGuide()
    {
        try { if (_guideGroupProp != null && _hGuideGroup != null) _guideGroupProp.OnValueChanged -= _hGuideGroup; } catch { }
        try { if (_guideNodeProp != null && _hGuideNode != null) _guideNodeProp.OnValueChanged -= _hGuideNode; } catch { }
        _guideGroupProp = null;
        _guideNodeProp = null;
    }

    static void OnGuideChanged(ChangeReason reason, DSGuide.AUpdateGroupGuideState oldValue, DSGuide.AUpdateGroupGuideState newValue)
    {
        try
        {
            if (!_running || !IsSlotOwner()) return;
            if (!GameState.IsPageOpen((int)EnPageID.GuideNormal)
                && !GameState.IsPageOpen((int)EnPageID.NewGamePlusGuide)) return;   // 纯托管闸
            NotifyPageContentReady();
        }
        catch { }
    }

    static void OnGuideNodeChanged(ChangeReason reason, DSGuide.AUpdateNodeGuideState oldValue, DSGuide.AUpdateNodeGuideState newValue)
    {
        try
        {
            if (!_running || !IsSlotOwner()) return;
            if (!GameState.IsPageOpen((int)EnPageID.GuideNormal)
                && !GameState.IsPageOpen((int)EnPageID.NewGamePlusGuide)) return;
            NotifyPageContentReady();
        }
        catch { }
    }

    /// <summary>白名单页"内容刚就位"（各页补丁调用）：立刻按通用路径读一次并念。
    /// 第一句是实例令牌判定——热重载后旧程序集残留的回调直接不干活（防"响两下"）。</summary>
    public static void NotifyPageContentReady()
    {
        if (!_running || !IsSlotOwner()) return;
        TryAnnounce();
    }

    /// <summary>订/对一次葫芦属性通知（幂等：引用没变直接返回）。
    /// 调用点三处，都是"世界变了"的那一刻，没有定时器：
    /// ① <c>EnsureSubscriptions</c>（Mod 启动 + 每次页面激活都顺带对一次）；
    /// ② 两条"换 pawn"事件（变身进出/换角色/过场换人，见下面字段块）；
    /// ③ <c>BI_GourdCS</c> 构造钩子（战斗 HUD 刚重建，见 <c>Patches\BIGourdCS.cs</c>）。
    /// 取玩家 pawn 的属性容器（与锁血同一条；游戏自己的血葫芦条也是订这个容器上的同一个事件）。
    /// <param name="pawn">事件载荷里的那只 pawn；不传就现问 <c>GetControlledPawn()</c>。</param>
    /// <param name="by">非空 = 这次是"换 pawn"事件叫来的：取不到容器要留一行（换 pawn 次数很少，
    /// 不会刷屏；这一行是 17:5x / 18:4x 两轮"喝了没动静"唯一缺的证据——静默返回分不出
    /// "事件没来"还是"来了但容器还没建好"）。</param></summary>
    public static void HookGourdContainer(APawn? pawn = null, string? by = null)
    {
        try
        {
            var player = pawn ?? WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed)
            {
                if (by != null) A11yLog.Info($"[Gourd] 换 pawn 了（{by}）但取不到玩家本体：这一次不重订");
                return;   // 还没就绪：等下一个时机
            }
            var container = BGU_DataUtil.GetReadOnlyData<BUC_AttrContainer>(player);
            if (container == null)
            {
                if (by != null) A11yLog.Info($"[Gourd] 换 pawn 了（{by}）但新 pawn 的属性容器还没建好：这一次不重订");
                return;
            }
            if (ReferenceEquals(container, _gourdContainer)) return;
            UnhookGourdContainer();
            _gourdHandler ??= OnGourdAttrChanged;
            container.BindOneValueChanged(_gourdHandler);
            _gourdContainer = container;
            _gourdCallbackSeen = false;   // 新订阅：第一条回调到达时留一行，证明这条通道真的通
            A11yLog.Info("[Gourd] ✅ 已订葫芦属性变化（饮数=BloodBottomNum，订在玩家属性容器上）");
        }
        catch (Exception ex) { A11yLog.Warning($"[Gourd] 订葫芦属性失败: {ex.Message}"); }
    }

    /// <summary>订游戏自己的"操控 pawn 变了"——**两条都订**（同一张集子、两个不同委托）：
    /// <list type="number">
    /// <item><c>Evt_BPS_OnControlledPawnChange</c>（<c>Del_Param_APawn</c>，载荷＝新 pawn）：
    ///   发点只有 <c>b1\BGUFuncLibPlayer.cs:43/72</c>（spawn 一个 pawn 再 possess），
    ///   但它在 <c>BGUFinishSpawningActorAndECSBeginPlay</c> **之后**发 ⇒ 领到的那一刻新 pawn 的数据是齐的。</item>
    /// <item><c>Evt_OnControlledPawnChange_Local</c>（<c>Del_Param_Actor_Actor</c>，载荷＝旧/新 pawn）：
    ///   发点是控制器原生 <c>OnPossessedPawnChanged</c>（<c>b1\BGP_PlayerControllerCS.cs:313</c> Bind → <c>:458</c> Invoke），
    ///   每次 pawn 指针变化都发，但它比①**早**（<c>Possess</c> 先发生，ECS begin play 与①在后）
    ///   ⇒ 这一拍取不到新容器是正常的，① 会再叫一次。</item>
    /// </list>
    /// 集子取法 <c>BPS_EventCollectionCS.GetLocal(world)</c>——<c>BPS_EventCollectionCS.cs:289</c> 经
    /// PlayerState 取的就是控制器那个 <c>EventCollection</c> 对象（两者同一个实例）。</summary>
    static void SubscribeGourdPawnChange()
    {
        if (_gourdPawnSubscribed) return;
        try
        {
            var world = WkUtils.GetWorld();
            if (world == null) return;              // 世界还没起来：等下次页面激活再对一次
            var col = BPS_EventCollectionCS.GetLocal(world);
            if (col == null) return;
            _gourdPawnHandler = OnGourdControlledPawnChange;
            col.Evt_BPS_OnControlledPawnChange += _gourdPawnHandler;          // ① 晚（ECS 已就绪）
            _gourdPossessHandler = OnGourdPossessChanged;
            col.Evt_OnControlledPawnChange_Local += _gourdPossessHandler;     // ② 早（每次 possess 都发）
            _gourdPawnCol = col;
            _gourdPawnSubscribed = true;
            A11yLog.Info("[Gourd] ✅ 已订操控 pawn 变化（两条：spawn 那条 + 每次 possess 都发那条）");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[Gourd] 订操控 pawn 变化失败（葫芦仍由启动/页面激活/控件构造三处对账）: {ex.Message}");
        }
    }

    /// <summary>退订"操控 pawn 变了"（卸载/热重载；幂等）。</summary>
    static void UnsubscribeGourdPawnChange()
    {
        try
        {
            if (_gourdPawnSubscribed && _gourdPawnCol != null)
            {
                if (_gourdPawnHandler != null) _gourdPawnCol.Evt_BPS_OnControlledPawnChange -= _gourdPawnHandler;
                if (_gourdPossessHandler != null) _gourdPawnCol.Evt_OnControlledPawnChange_Local -= _gourdPossessHandler;
            }
        }
        catch { }
        _gourdPawnCol = null;
        _gourdPawnHandler = null;
        _gourdPossessHandler = null;
        _gourdPawnSubscribed = false;
    }

    /// <summary>① 游戏"新生成并 possess 了一个 pawn"（发点 <c>BGUFuncLibPlayer.cs:43/72</c>，
    /// 在 ECS begin play 之后 ⇒ 这一拍数据最齐）。**用载荷里那只 pawn**：旧代码这里丢开载荷
    /// 去问 <c>GetControlledPawn()</c>，换回本体那一拍问到的还是刚交出去的那只 ⇒ 静默不重订，
    /// 订阅就留在了旧容器的尸体上（17:54:30 / 18:21:20 两次"喝完没动静"都是这么来的）。</summary>
    static void OnGourdControlledPawnChange(APawn pawn)
    {
        try
        {
            if (!_running || !IsSlotOwner()) return;
            if (pawn == null || pawn.IsDestroyed) return;
            const string by = "Evt_BPS_OnControlledPawnChange";
            NoteGourdPawnChange(by, pawn);
            HookGourdContainer(pawn, by);
        }
        catch { }
    }

    /// <summary>② 控制器每次换 possess（变身进出/换角色/过场换人）：也是当拍对一次容器。
    /// 它比①早，取不到容器很正常（会留一行，然后①再来）。</summary>
    static void OnGourdPossessChanged(AActor oldPawn, AActor newPawn)
    {
        try
        {
            if (!_running || !IsSlotOwner()) return;
            if (newPawn == null || newPawn.IsDestroyed) return;    // 退 possess：没有"新容器"这回事
            if (ReferenceEquals(newPawn, oldPawn)) return;
            var pawn = newPawn as APawn;
            if (pawn == null) return;
            const string by = "Evt_OnControlledPawnChange_Local";
            NoteGourdPawnChange(by, pawn);
            HookGourdContainer(pawn, by);
        }
        catch { }
    }

    /// <summary>同一只 pawn 只留一行"换 pawn 了"（两条事件都会来；换一次 pawn 不频繁）。
    /// 只节流日志，不节流重订——重订每次都真跑（幂等靠容器引用比对）。</summary>
    static void NoteGourdPawnChange(string by, APawn pawn)
    {
        if (ReferenceEquals(pawn, _gourdPawnSeen)) return;
        _gourdPawnSeen = pawn;
        A11yLog.Info($"[Gourd] 🔄 换 pawn（{by}）：对一次葫芦容器");
    }

    /// <summary>退订葫芦属性（卸载 / 换容器 / 换 pawn 时；幂等）。</summary>
    public static void UnhookGourdContainer()
    {
        try
        {
            if (_gourdContainer != null && _gourdHandler != null)
                _gourdContainer.UnBindOneValueChanged(_gourdHandler);
        }
        catch { }
        _gourdContainer = null;
        try { _gourdTimer?.Dispose(); } catch { }
        _gourdTimer = null;
    }

    /// <summary>场景切换/换玩家角色时作废葫芦订阅（SceneMonitor 调用，2026-09-09 建；
    /// 2026-10-10 起属性变化改订游戏自己的属性通知，2026-10-12 起订的是**玩家 pawn 的容器**，
    /// 这里只退订——容器挂在 pawn 上，换 pawn 就是换了容器）。
    /// 换图/换 pawn 瞬间新角色的属性绑定未就绪，BloodBottomNum 会读到垃圾值——2026-09-05
    /// 实测 -1、2026-09-09 实测 0（跨图传送土地庙时）→ 误判"喝了一口"播假"剩余X次"。
    /// （原来还要清一份"饮数基线"快照，随轮询表一起删了：现在判据是 prop 回调里的"饮数下降"。）</summary>
    public static void ResetGourdBaseline()
    {
        UnhookGourdContainer();
        A11yLog.Info("[Gourd] 场景切换/换角色：葫芦订阅作废，等新容器重建后重新订");
    }

    /// <summary>葫芦属性变化（属性容器回调，游戏线程：跑在游戏自己的属性表里 → 整体 try/catch）。
    /// 判据与原来轮询时逐字一致：<b>饮数下降</b>才算喝了一口（上升＝土地庙补充/葫芦升级，不算喝）；
    /// 垃圾读数（饮数&lt;0、血≤0＝属性未就绪）跳过。
    /// <b>回复量不能在变化这一拍读</b>（治疗还没落地会读成 0，只报剩余）→ 抓下"喝之前"的血/气力，
    /// 挂一支<b>一次性</b> 200ms 延时，到点再读、差分。</summary>
    static void OnGourdAttrChanged(int attrId, float oldValue, float newValue)
    {
        try
        {
            if (!_running || !IsSlotOwner()) return;

            // 到达确认（每次订上新容器只留一行）：2026-10-12 之前回调入口一行日志都没有，
            // "压根没订上"和"订上了但被判据挡掉"在日志里长得一样（都是什么都没有）→ 分不清。
            if (!_gourdCallbackSeen)
            {
                _gourdCallbackSeen = true;
                A11yLog.Info($"[Gourd] 📣 属性回调已到达（首条: attrId={attrId} {oldValue:F0}→{newValue:F0}，"
                             + $"饮数={GourdDrinkId}）——订阅是通的");
            }

            if (attrId != GourdDrinkId) return;   // 186=饮数（BI_GourdCS.cs:169 同款判定）
            if (!GameState.IsInGame) return;
            if (newValue >= oldValue) return;   // 上升/持平：补充或没喝，不算喝

            // ── 到这一行就是"真喝了一口"：下面每一条早退都留痕（原来这两条是静默返回）──
            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed)
            {
                A11yLog.Warning("[Gourd] 饮数下降（喝了一口）但取不到玩家本体，这一次不播");
                return;
            }
            float hp, mp;
            try
            {
                hp = BGUFunctionLibraryCS.GetAttrValue(player, EBGUAttrFloat.Hp);
                mp = BGUFunctionLibraryCS.GetAttrValue(player, EBGUAttrFloat.Mp);
            }
            catch (Exception ex)
            {
                A11yLog.Warning($"[Gourd] 饮数下降（喝了一口）但读不到血量/气力: {ex.GetType().Name}: {ex.Message}");
                return;
            }

            int drink = (int)System.Math.Round(newValue);
            // 饮数不可能为负：-1／0 是场景切换、玩家未就绪时的垃圾读数；血量 ≤ 0 同属未就绪。
            if (drink < 0 || hp <= 0f)
            {
                if (Environment.TickCount - _lastGourdSkipLogTick >= 5000)
                {
                    _lastGourdSkipLogTick = Environment.TickCount;
                    A11yLog.Info($"[Gourd] 跳过异常读数（属性未就绪）: drink={drink} hp={hp:F0} mp={mp:F0}");
                }
                return;
            }

            _gourdPrevHp = hp;
            _gourdPrevMp = mp;
            _gourdDrinkLeft = drink;
            try { _gourdTimer?.Dispose(); } catch { }
            _gourdTimer = new System.Threading.Timer(_ =>
            {
                try { FThreading.RunOnGameThread(() => { try { if (_running) FlushGourdDrink(); } catch { } }); } catch { }
            }, null, GourdReplyDelayMs, System.Threading.Timeout.Infinite);
        }
        catch (Exception ex) { A11yLog.Warning($"[Gourd] 属性变化处理异常: {ex.Message}"); }
    }

    /// <summary>一次性延时到点：读回复量并播报。文本口径与今天逐字一致——
    /// "回复生命X，回复气力Y，剩余Z次"（满血喝只报剩余；差值 ≤1 不算回复）。</summary>
    static void FlushGourdDrink()
    {
        try
        {
            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return;
            float hp, mp;
            try
            {
                hp = BGUFunctionLibraryCS.GetAttrValue(player, EBGUAttrFloat.Hp);
                mp = BGUFunctionLibraryCS.GetAttrValue(player, EBGUAttrFloat.Mp);
            }
            catch { return; }

            float hpDiff = hp - _gourdPrevHp;
            float mpDiff = mp - _gourdPrevMp;
            var parts = new List<string>();
            if (hpDiff > 1f) parts.Add($"回复生命{hpDiff:0}");
            if (mpDiff > 1f) parts.Add($"回复气力{mpDiff:0}");
            parts.Add($"剩余{_gourdDrinkLeft}次");
            var text = string.Join("，", parts);
            A11yLog.Info($"[Gourd] 播报: {text}");
            A11yTolk.Speak(text, interrupt: true);
        }
        catch { }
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
                //    原来靠它让"空闲降频"生效；2026-10-10 起没有轮询了，这一条仍然要留：
                //    常驻页无内容不算弹窗，通用路径才会早退（否则 BuildText 会把面板文字念两遍）。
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
    /// 2026-08-27 降频修复引入：常驻页恒在显示列表，无内容时视为无弹窗 → FindPopupPage 返回 null。
    /// 2026-10-10 起没有轮询了，这一条仍然要留：它同时是"掉落面板此刻有没有东西可抓"的判据。</summary>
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

    /// <summary>通用兜底路径：找弹窗页 → 读文本 → 念。返回值 = <b>这一拍真的把内容念出去了</b>。
    /// <para>2026-10-12 起返回 bool：给"晚显示那一帧先试读一次"（<see cref="NotifyPageLateShown"/>）当判据——
    /// 真读到并念了就不用再等 200ms 那一拍；读到空/占位符（晚绑定）照旧返回 false，窗口表接着重试。</para></summary>
    static bool TryAnnounce()
    {
        var page = FindPopupPage();
        if (page == null)
        {
            // 无弹窗 → 复位（展示结束；下次同样内容再出现要重新朗读，2026-08-12 用户反馈：
            // 连续采集同一种药材只读第一次）。原来这一步在 FastPoll 里，2026-10-10 起没有轮询了，
            // 就并回 TryAnnounce 自己。
            _lastSeenText = null;
            return false;
        }
        // 掉落组（UIMDropMain）不在这里读：由 <see cref="DropKnock"/> 单独负责
        // （2026-09-28 回退到最原始的面板路 + 横幅让路：横幅在屏上就把话攒着，等横幅消失再念）。
        // 这里保留早退：避免 BuildText 走通用字段兜底把面板文字又念一遍（重复播报）。
        if ((EnPageID)page.PageID == EnPageID.MDropMain) return false;
        var text = BuildText();
        if (string.IsNullOrEmpty(text))
        {
            // 无内容：展示结束（掉落组复位——同内容新掉落重新朗读，2026-08-12 用户反馈
            // 连续采集同药材只读第一次）或内容未绑定（教学弹窗晚绑定，窗口表下一拍再试）
            // 2026-09-20 追加诊断：白名单弹窗页"明明在显示却一直读不到文本"原来完全静默
            // （再入轮回弹窗一字不念、日志也没有任何痕迹）→ 留一条痕，便于区分
            // "页面没被兜底路径看见"与"看见了但字段读空"。
            // 2026-10-12：节流从"每 3 秒"改成"每个页面号一次"（上面那支 HashSet）。
            if (_emptyTextLogged.Add(page.PageID))   // 同一个页面号只记一次（2026-10-12）
            {
                A11yLog.Info($"[Popup] 页面 {page.GetType().Name} (ID={page.PageID}) 在显示中但未读到文本（字段/控件树皆空）");
            }
            _lastSeenText = null;
            return false;
        }
        // 内容未绑定：读到处设计器占位符（"标题"/"引导文本本本本"/DropSpecial 残留"名字名字"等）
        // → 不设防重，等窗口表下一拍重试（2026-08-12 重写：原 500ms×4 次重试预算不够 DropSpecial
        // 视图字段 6s 绑定，超时后永久防重 → 弹窗显示后永远不读）
        if (IsPlaceholder(text))
        {
            _lastSeenText = null;
            return false;
        }
        if (text == _lastSeenText) return false;   // 内容没变 → 不重读（防同一条反复念）
        // 界面提示去重（2026-09-27）：阻塞式提示页（ID=40）的文字两条路都能拿到——CommTipsSpeaker
        // 挂 GSB1UIUtil.ShowCommTips 拿的是**调用时的 FText 原话**（提示刚发出就念），本类读的是
        // 页面控件树（下一轮轮询才看到）。谁先念都会记在它那儿，这里问一句，防同一条念两遍。
        if (CommTipsSpeaker.WasJustAnnounced(text)) { _lastSeenText = text; return true; }
        _lastSeenText = text;
        A11yLog.Info($"[Popup] 朗读: {text}");
        // 复查记录（Ctrl+L）：只记"游戏自己冒出来的弹窗"（掉落面板/奖励/特殊掉落/教学弹窗等）。
        // 页面名、按键触发的详情朗读、喝葫芦回复都不走这里，按用户要求一律不记。
        SpeechHistory.Add(text);
        // 2026-10-07 改走被动播报通道：游戏自己弹出来的东西＝被抢断就再也听不到的"被动播报"
        PassiveSpeech.Announce(text);
        return true;
    }

    // ─────────────── 掉落面板朗读（2026-08-12 建 → 2026-09-21 停用 → 2026-09-28 回退重启）───────────────
    // 这一串就是 2026-09-21 随"改到数据侧"删掉的那套（git show 76503a0^:csharp/WkAccess/BM/UI/PopupSpeaker.cs），
    // 2026-09-28 用户拍板"换回第一个最原始的那个"原样捞回，只改了开口时机：
    // 原来抓到就念（横幅在屏上时会因 FindPopupPage 排在横幅后面而**整段不执行** ＝ 饿死），
    // 现在改成"抓"与"念"两步分开——抓不看 FindPopupPage（每 tick 都抓），念要等横幅消失。

    /// <summary>掉落"敲一下"（2026-10-10：由面板数据 prop 变化 / 窗口内每拍 / <b>部件内容写点</b>调用）：
    /// ① 抓（面板上有新东西就记进待念队列，一个字不念）；② 念（没有横幅挡着才开口）。
    /// **不依赖 FindPopupPage**——老版饿死就死在这一步。
    /// <b>敲门声只决定"什么时候去读面板"，文本一个字都不由它生成</b>（见 BuildDropItemKeys）。
    /// 返回值 = 面板上确实有在用内容（供 <see cref="NotifyDropItemContentWritten"/> 留诊断痕）。</summary>
    static bool DropKnock()
    {
        try
        {
            var page = _dropPage ?? FindDropPage();
            // 只在"面板上确实有在用内容"时抓（常驻页恒在显示列表，空转抓一遍会刷诊断日志）
            if (page != null && HasActiveDropContent(page))
            {
                CollectDropGains(page);
                ArmDropCoalesce();   // 攒 80ms 再开口（同一次拾取里的几件合成一句，见 DropCoalesceMs）
                return true;
            }
            FlushPendingDropSpeech();   // 面板没了也要走这一步（攒着的还得念）
        }
        catch { }
        return false;
    }

    /// <summary>「游戏刚把字写到掉落槽位上」这一钩的入口（<c>Patches\DropWidgets.cs</c> 挂
    /// <c>BI_DropItemCS</c> / <c>BI_DropMiddleItemCS</c> / <c>BI_DropSpiritCS.UpdateContent</c> 后置调用）。
    /// 它比面板数据 prop 那声敲门晚 0.1 秒（小件槽位）/ 1.4 秒（精魄）——<b>正是屏幕上真有字的那一刻</b>：
    /// 文本要等游戏自己把 <c>TxtName/TxtNum</c> 写完（<c>TickSmallItemList</c> / <c>TickSpiritList</c>），
    /// 数据 prop 那一下就早在这之前，所以光靠它读面板读个空（2026-10-09 采集无播报的根因）。
    /// <b>这里同样只决定"什么时候去读面板"，文本一个字都不由它生成。</b></summary>
    public static void NotifyDropItemContentWritten()
    {
        if (!_running || !IsSlotOwner()) return;
        if (!_dropHookAliveLogged)
        {
            _dropHookAliveLogged = true;
            A11yLog.Info("[Drop] ✅ 部件内容钩子生效（游戏往掉落槽位写字的那一刻来叫我们，掉落不再靠时机撞）");
        }
        if (DropKnock()) return;
        // 钩子响了却读不到在用内容：判据（槽位 ShowState=="Show" / 中件 ShowState / 精魄 CurItemID>0）
        // 与游戏写内容的时刻不一致 → 这件会漏报。节流 5 秒留一行痕（正常路径永远不打）。
        if (Environment.TickCount - _lastDropHookDiagTick < 5000) return;
        _lastDropHookDiagTick = Environment.TickCount;
        A11yLog.Warning("[Drop] 部件刚写完内容，但面板上读不到在用内容（ShowState/CurItemID 判据不成立）——这件可能漏报");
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
    /// 念和记同时发生，翻回来看到的顺序才和听到的一致。
    /// <paramref name="force"/> = true 时无视横幅先念（只给那支一次性 20 秒保险用）。</summary>
    static void FlushPendingDropSpeech(bool force = false)
    {
        if (_pendingDropSpeech.Count == 0) return;
        if (!force && IsBannerShowing()) return;   // 横幅还在屏上 → 压着，等它走（不是等多少秒）
        var text = string.Join("。", _pendingDropSpeech);
        _pendingDropSpeech.Clear();
        try { _dropGuardTimer?.Dispose(); } catch { }
        _dropGuardTimer = null;
        try { _dropCoalesceTimer?.Dispose(); } catch { }   // 攒稿表：话已经说出口了，表不用留
        _dropCoalesceTimer = null;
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
                if (_pendingDropSpeech.Count == 0) ArmDropGuard();   // 入队时起一次性 20 秒保险
                _pendingDropSpeech.Add(k.Substring(k.IndexOf('|') + 1));   // 剥掉"槽位索引|"前缀
            }
        }
        catch { }
    }

    /// <summary>防哑巴保险（2026-10-10 起是"入队时起一支一次性 20 秒延时"）：到点还压着就先念。
    /// 原来这一步靠每 200ms 的轮询里"比时间戳"，现在没有轮询了，改成一次性延时——
    /// 队列念掉时那支表会被 Dispose（见 FlushPendingDropSpeech）。</summary>
    static void ArmDropGuard()
    {
        try { _dropGuardTimer?.Dispose(); } catch { }
        _dropGuardTimer = new System.Threading.Timer(_ =>
        {
            try { FThreading.RunOnGameThread(() => { try { if (_running) ForceFlushPendingDropSpeech(); } catch { } }); } catch { }
        }, null, DropHoldGuardMs, System.Threading.Timeout.Infinite);
    }

    /// <summary>保险到点：无视横幅先念（正常路径永远走不到这里——用户要的是"等横幅消失"）。</summary>
    static void ForceFlushPendingDropSpeech()
    {
        if (_pendingDropSpeech.Count == 0) return;
        if (Environment.TickCount - _lastHoldGuardLogTick >= 3000)
        {
            _lastHoldGuardLogTick = Environment.TickCount;
            A11yLog.Warning($"[Popup] 掉落攒稿压了 {DropHoldGuardMs / 1000} 秒仍有横幅在屏上，先念（防哑巴保险）");
        }
        FlushPendingDropSpeech(true);
    }

    /// <summary>攒稿表：抓到新东西后起一支<b>一次性</b> 80ms 延时再开口（见 <see cref="DropCoalesceMs"/>），
    /// 好让同一次拾取里先后写进槽位的几件合成一句（今天面板一次读多件就是这个效果）。
    /// 队列本来就空（这一拍没抓到新的）→ 连表都不起。开口前仍要看横幅（<see cref="FlushPendingDropSpeech"/>）。</summary>
    static void ArmDropCoalesce()
    {
        if (_pendingDropSpeech.Count == 0) return;
        try { _dropCoalesceTimer?.Dispose(); } catch { }
        _dropCoalesceTimer = new System.Threading.Timer(_ =>
        {
            try { FThreading.RunOnGameThread(() => { try { if (_running) FlushPendingDropSpeech(); } catch { } }); } catch { }
        }, null, DropCoalesceMs, System.Threading.Timeout.Infinite);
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
                        // ——未绑定时 BuildText 结果为空，TryAnnounce 不设防重，窗口表持续重试到绑定）。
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
            // 掉落/获得展示（UIMDropMain）不在这里读：由 <see cref="DropKnock"/> 单独负责
            // （2026-09-28 回退到最原始的面板朗读），TryAnnounce 对 MDropMain 直接早退。
            // 此处仅 UIDropSpecial 的数据路径：
            // 数据/文本在视图（DropSpecial 字段 = VIDropSpecial）上——页面实例 CurItemID 恒 0
            // （F2 探针 2026-08-12 实证），视图 CurItemID=5101 才是真值。激活瞬间数据可能未就绪
            // → 空文本不设防重，窗口表持续重试。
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
    /// 2026-09-20：按键图标装饰器按引导弹窗朗读器同款处理——&lt;IA&gt;动作名&lt;/&gt; 整段删、
    /// &lt;KB&gt;/&lt;GP&gt; 翻成中文按键名（本类也读 UIGuidePopbox 子类弹窗，如"再入轮回"，
    /// 同一张官方引导表的文本格式；只剥标签会把 GSUIStart 这类内部动作名念出去）。
    /// 2026-10-08：合成一份——本类与 <see cref="GuidePopboxSpeaker.Clean"/> 原本各抄一套正则，
    /// 于是"裸写的图标名"两边都漏（教学横幅把 <c>IA_B1Sprint_GP,…</c> 念给玩家的同一个 bug）。
    /// 现在两处只有一份口径，改一处就够。</summary>
    static string Clean(string s) => GuidePopboxSpeaker.Clean(s);
}
