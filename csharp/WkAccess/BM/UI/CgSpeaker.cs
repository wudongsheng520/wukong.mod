using WkAccess.A11y;
using WkAccess.A11yMod;   // MenuGate（"游戏此刻能不能操作"的唯一真相源）、FThreading 在 WkAccess.A11y
using b1.EventDelDefine;

namespace WkAccess.BM.UI;

/// <summary>
/// 剧情 CG 状态 + 播报（2026-09-18 二次定稿：只认电影实例状态机自己的事件）。
///
/// 老办法（2026-08-10 ~ 2026-09-18）：CG 进入瞬间游戏会发一个 SetGamePause(UIAndBattleInput)
/// 瞬时暂停脉冲（3-5ms 立即恢复），靠它判"进 CG 了"。两个硬伤：
/// ① **只有开始没有结束**——CG 里导航线程照跑、声呐照响（2026-09-18 实机日志 07:10 那次 CG
///    里连叮两声，用户反馈严重影响听 CG）；② 脉冲本身很糙，别处也可能出现。
///
/// 第一版新办法（2026-09-18 上午）：改订阅 Evt_PlayMovieInstance（开始）/ Evt_MovieInstanceFinish（结束）。
/// 实机证明**只对了一半**：Evt_PlayMovieInstance 的语义是"某个交互/序列请求播放电影"，触发者只有
/// 打坐(BUIAMeditation)、土地庙(BUIARebirthPoint)、NPC(BUIAToolNpc)、任务序列(QuestNodeInstance_PlayLevelSequence)、
/// 动画通知(BAN_GSPlayLevelSequence)、蟋蟀小游戏、大圣装备/洗髓等入口（Cecil 全 DLL 扫描实锤）；
/// **剧情流程从 UI 的 SeqMediaPlayer（页面 58）播的过场，这些入口一个都不走** → 只有结束事件、
/// 没有开始事件：日志刷"收到没有对应开始的 CG 结束"，而导航在 CG 里照走照响
/// （2026-09-18 11:52 火焰山土地那段实机：11:52:53 CG 开始，声呐一直叮到 11:53:16 之后，
/// 11:58:17 才收到 seq=50107101 的"野结束"）。第五章 50105101/50106101/50107101/50107151/
/// 50107201/50107301/50250021/50309001 这批过场**开头事件一次都没发过**。
///
/// 现在（2026-09-18 定稿）：只认电影实例（MovieInstance）状态机自己的两个事件——它们由电影实例本体发，
/// 不管谁请求播放、走哪条路径都会发，而且天生成对（反编译实锤参数顺序一致）：
///   MovieInstance/MovieState_Idle.Enter     → Evt_NotifyMovieBegin(SequenceId, MovieId)
///   MovieInstance/MovieState_Finished.Enter → Evt_NotifyMovieEnd(SequenceId, MovieId)
/// 老的 Evt_PlayMovieInstance / Evt_MovieInstanceFinish 订阅**已按用户要求删除**，不留备用。
///
/// 记账用"集合"而不是计数（2026-09-18）：键 = (SequenceId, MovieId) 两个 int 拼成的 long，
/// 加/删都幂等——漏发/多发一边不会像计数那样越算越歪（老代码用计数就是被"野结束"逼出来的补丁）。
/// 只认第一段进、最后一段出，播报与导航闸门都不抖。
///
/// 对导航（用户 2026-09-18 定稿）：IsInCg 为真时 RouteFollower 跟随循环整轮静默（线程保活）
/// 且声呐挂起；CG 结束恢复，并对目标重新问一次路刷新路线（静默，不播报）——
/// 若 CG 里玩家已被送到目的地，恢复后第一轮按正常"到达"收尾。
/// 原先还有"战斗静默（CombatGate）照旧，两者互不影响"这一句——**2026-10-07 按盲人玩家反馈，
/// 战斗那道静默已整段撤掉**（战斗中导航/声呐照常），现在导航只剩 CG 这一道闸。
///
/// 播报（2026-10-17 定稿，2026-11-04 夜间改口径）：**只有游戏表认作"剧情过场"的才播「进入剧情CG」**，
/// 判据是游戏自己的过场表 <c>FUStMovieSequenceDesc.SequenceType == StorySequence</c>（见 <see cref="OnMovieBegin"/>）；
/// 土地庙上香、打坐、NPC 那类交互演出（<c>InteractorSequence</c>）一律不播——**不用维护任何 id 清单**。
/// 2026-10-13 那次"整条撤掉"是当时的权宜之计（与击败横幅 16 毫秒撞车，见 <see cref="OnMovieBegin"/>）；
/// 现在撞车由 <see cref="BannerHold"/> 的"横幅占用闸"从根上解决，所以这句恢复播报。
///
/// <para><b>2026-11-04 夜间改口径（用户原话「打 boss 都不念进入剧情CG」）</b>：
/// ① 打 boss 的**中段/收尾**过场不念——判据是过场表里 QA 写的中文备注
///    <c>FUStMovieSequenceDesc.SeqDesc</c>：转阶段（13 条，"一场 boss 战每掉一截血念一声"的根源：
///    实机 21:48–22:24 百眼魔君那 8 次 seq=40104151 全是它）、变身（红孩儿 → 夜叉王）、变熊（黑风二阶段）、
///    击破◯◯（击破靡道人、击破晦月魔君）、战胜◯◯、击败◯◯、阵亡；备注空着的再看资产名
///    （<c>MovieGraphPath</c> 含 <c>_die</c> / <c>_dead</c> / <c>battlewin</c>）。
///    **不用维护 id 清单**，判据是表里的数据。
/// ② 剩下的过场（章节开场、取经物、交任务那类）改**排队式开口**（<c>interrupt: false</c>）：
///    成就句、章节卡这类长句正在念时不会被掐断，最多把这句挤后一两秒。
///    这一条同时也挡住了"成就播报被『进入剧情CG』打断"（用户 11-04 报的问题）——根因就是本句原来是抢断式。</para>
///
/// <para><b>2026-11-06 夜间：把"开战前那一拍"要回来</b>（用户口径：「刚进入 boss 战斗前的那个剧情 CG
/// 播报还是要有的，不然盲人玩家不知道到底找到了 boss 没有，过场剧情和结束剧情那些播报可以不要」）。
/// 11-04 那刀切得太宽——「◯◯进战」「◯◯入场」跟"转阶段/击破"一起被静音，玩家走到 boss 跟前一声不出。
/// 现在按备注把 79 条拆成两半：<b>进战 36 + 入场 5 = 41 条恢复播报</b>（开场那一拍），
/// <b>转阶段 13 + 变身 1 + 变熊 1 + 击破 2 + 击败 8 + 战胜 14 + 阵亡 1 = 41 条继续静音</b>（中段/收尾）。
/// 实机证据：王灵官 16:19:51「王灵官_进战」CG → 16:20:03 才「进入战斗」；红孩儿 02:02:24「红孩儿进战」
/// → 02:02:39 才进战——这两个都是"人走到 boss 面前、开打之前"那一拍，正是用户要的信号。
/// 5 条「入场」里 4 条同理（杨戬战/毒敌大王/晦月魔君/土地公），**只有「黑风入场变熊」是二阶段变身**，
/// 被「变熊」二字挡住；顺带「变身夜叉王」也静音了（原先它会在一场战斗中段念一声）。
/// 唯一已知误念：「杨戬开法相四天王进战」（法相第二阶段开场）一场多一句，先留着——
/// 要收掉得加"已在战斗中就不念"的闸，这一轮没加（怕"走到 boss 跟前时还在打小怪"把真开场也吞了）。</para>
///
/// CG 结束不播报；不提示能否跳过。
/// 兜底：切场景复位 + 超时强制复位（防事件漏发把导航永久静默）。
///
/// 2026-09-20 实机修复（用户反馈"CG 里声呐照叮"）：**电影事件集挂在 GameState 上，随地图重建**——
/// 反编译实锤 `BGS_EventCollectionCS.Get` = `UGameplayStatics.GetGameState(WorldCtx)?.GameEventCollection`，
/// 而 GameState 每张地图一份、换图就是新对象。旧代码 `_subscribed` 一旦为真就永不重订（只有 mod 重载
/// 会经过 Stop() 清掉），所以**每换一次图就聋一次**：实机 07:24:46 重载（当时在花果山）→ 中途换 6 次图
/// → 07:46:23 与 07:47:27 两段过场（浮屠塔梅山画卷 → 隐梅山 End_B01）**一个 [Cg] 事件都没收到**
/// （连"没有对应开始的野结束"都没有）→ IsInCg 全程 false → 声呐 07:46:25/30/35/40/45 连叮五声，
/// 跟随循环还照常重新问路。对照实锤：`BGW_EventCollection.Get` 走 `BGWGameInstanceCS.GetObject`
/// （GameInstance 级，跨地图常驻），所以走 BGW 的击败/受击/预警订阅换图照常工作——mod 里只有本类
/// 用 GameState 级的 BGS，这正是它从 2026-09-18 上线起一直没被发现的原因。
/// 修法：① mod 重载之外，**换图也要退订**（SceneMonitor.PreLoadMap → OnSceneChanged）；
/// ② TryInit 每轮对一眼"手里这张还是当前世界的这张吗"，对象换了就自愈重订（订阅/退订与游戏的
/// 事件派发同在游戏线程，中间不会漏事件）。
/// </summary>
public static class CgSpeaker
{
    /// <summary>CG 进行中（volatile：导航跟随线程只读）。</summary>
    public static volatile bool IsInCg;

    /// <summary>单段 CG 超时（毫秒）：超过就强制复位，只写日志不播报。
    /// 2026-09-18 由 5 分钟放宽到 10 分钟——实机量到火焰山土地那段过场是 5 分 24 秒
    /// （11:52:53 页面 58 起来 → 11:58:17 结束事件），5 分钟的闸门会在 CG 最后 24 秒提前解除静默。
    /// 拉长只在"结束事件真漏发"时才有代价（导航多静默一会儿），正常 CG 都是成对事件立即解除。</summary>
    const int MaxCgMs = 600000;

    /// <summary>超时检查节流（毫秒）。</summary>
    const int PollIntervalMs = 15000;

    static readonly object Sync = new();
    /// <summary>正在放的 CG：键 = (SequenceId, MovieId) 合成 long（见 PairKey），值无意义。
    /// 用集合不用计数：加/删幂等，"没有对应开始的野结束"不会把还在放的 CG 提前判成结束。
    /// 2026-09-18 实机日志出现过"只有结束、没有开始"的 CG（seq=50107101 等，游戏从 UI 播放器播的那批），
    /// 单纯计数器会被这种"野结束"提前归零、把还在放的 CG 判成结束了。</summary>
    static readonly HashSet<long> _active = new();
    static long _lastBeginTick;
    static long _lastPollMs;
    static bool _warnedLong;   // 单段 CG 的"已持续 60 秒"提示只写一次（诊断用）
    static bool _nullLogged;   // "事件集暂不可用"只提示一次（诊断用）
    static bool _subscribed;
    static long _lastRebindLogMs;   // 换图重订日志节流（2026-09-20，防绑定层不缓存包装对象时刷屏）
    static BGS_GSEventCollection? _events;
    static Del_Void_IntInt? _onBegin;    // Evt_NotifyMovieBegin(SequenceId, MovieId)
    static Del_Void_IntInt? _onEnd;      // Evt_NotifyMovieEnd(SequenceId, MovieId)
    /// <summary>Evt_PlayMovieInstance(SequenceId, MovieInstance) —— 只记日志（2026-12-04）。
    /// 委托类型是游戏另造的 <c>Del_Void_PlayMovieInstance</c>（第二个参数不是 movie 号，而是实例对象）。</summary>
    static b1.EventDelDefine.Del_Void_PlayMovieInstance? _onPlay;
    /// <summary>Evt_MovieInstanceFinish(MovieInstanceIndex, MovieSequenceID) —— **只当橡皮擦**（2026-12-04）。
    /// 注意参数顺序与状态机那对**相反**：先实例号、后序列号。</summary>
    static Del_Void_IntInt? _onFinish;
    /// <summary>Evt_CurrentMovieNotifyEnd(SequenceId) —— 序列图里 NotifyPlayEnd 节点发的"这场戏到此为止"
    /// （2026-12-04 补，只当橡皮擦：把这个 seq 的账清掉）。</summary>
    static Del_Void_Int? _onCurrentEnd;
    static b1.EventDelDefine.Del_Void? _onTerminateAll;   // 全限定：Del_Void 在 B1UI.GSUI 里也有同名类型

    /// <summary>(SequenceId, MovieId) → 唯一键：两个 int 各占 long 的一半，不会撞。</summary>
    static long PairKey(int sequenceId, int movieId) => ((long)(uint)sequenceId << 32) | (uint)movieId;

    /// <summary>当前记账里的 (seq/movie) 清单（日志用；没有就给"无"）。</summary>
    static string ActiveIds()
    {
        lock (Sync)
        {
            if (_active.Count == 0) return "无";
            var sb = new System.Text.StringBuilder();
            foreach (long k in _active)
            {
                if (sb.Length > 0) sb.Append("、");
                sb.Append((int)(k >> 32)).Append('/').Append((int)(uint)k);
            }
            return sb.ToString();
        }
    }

    /// <summary>电影事件订上了没有（2026-10-12 性能改造 §0.3：供 2 秒心跳做"订上就不再每 2 秒重试"的闸）。</summary>
    public static bool Subscribed => _subscribed;

    /// <summary>订阅游戏电影事件（SceneMonitor 每轮调用；world = WkUtils.GetWorld()）。
    /// BGS 系列事件集与 BUS/BPS 同族：一串事件挂在 GameState（BGGGameStateCS.GameEventCollection）上。
    /// 2026-09-20：除"还没订上"外，还负责**换图自愈**——拿到的集合对象不是当初订阅的那个就退掉重订
    /// （见类注释：GameState 随地图重建，旧集合会变成哑巴）。</summary>
    public static void TryInit(UObject world)
    {
        try
        {
            var col = BGS_EventCollectionCS.Get(world);
            if (col == null)
            {
                if (!_nullLogged)   // 只提示一次，方便从日志判断"订阅到底成没成"
                {
                    _nullLogged = true;
                    A11yLog.Info("[Cg] 电影事件集暂不可用（BGS_EventCollectionCS.Get 返回空），下轮继续重试");
                }
                return;
            }
            if (_subscribed)
            {
                if (ReferenceEquals(col, _events)) return;   // 还是同一张集子，什么都不用做
                // 换图/新世界：旧集合已作废（事件不会再从它发出来），退订后重订到新集合。
                // 日志节流：万一某天绑定层不再缓存包装对象（每轮都返回新实例），这里会每轮重订，
                // 那种情况只留一行 5 秒一条的 Info，别刷屏。
                long now = (long)Environment.TickCount;
                if (now - _lastRebindLogMs > 5000) { _lastRebindLogMs = now; A11yLog.Info("[Cg] 电影事件集已更换（换图/新世界），退订旧集合并重新订阅"); }
                else A11yLog.Debug("[Cg] 电影事件集已更换，重新订阅");
                Unbind();
            }
            _onBegin = OnMovieBegin;
            _onEnd = OnMovieEnd;
            _onPlay = OnInstancePlay;
            _onFinish = OnInstanceFinish;
            _onCurrentEnd = OnCurrentMovieNotifyEnd;
            _onTerminateAll = OnTerminateAllMovies;
            col.Evt_NotifyMovieBegin += _onBegin;
            col.Evt_NotifyMovieEnd += _onEnd;
            col.Evt_PlayMovieInstance += _onPlay;
            col.Evt_MovieInstanceFinish += _onFinish;
            col.Evt_CurrentMovieNotifyEnd += _onCurrentEnd;
            col.Evt_TerminateAllMovies += _onTerminateAll;
            _events = col;
            _subscribed = true;
            A11yLog.Info("[Cg] ✅ 电影事件订阅完成（状态机：开始=NotifyMovieBegin / 结束=NotifyMovieEnd / 全部终止；"
                         + "另挂实例级 PlayMovieInstance（只记日志）/ MovieInstanceFinish（只当橡皮擦）/ CurrentMovieNotifyEnd（只当橡皮擦））");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[Cg] 电影事件订阅失败: {ex.Message}");
        }
    }

    /// <summary>退订当前事件集（不碰 CG 状态）。换图/卸载共用。</summary>
    static void Unbind()
    {
        try
        {
            if (_events != null)
            {
                if (_onBegin != null) _events.Evt_NotifyMovieBegin -= _onBegin;
                if (_onEnd != null) _events.Evt_NotifyMovieEnd -= _onEnd;
                if (_onPlay != null) _events.Evt_PlayMovieInstance -= _onPlay;
                if (_onFinish != null) _events.Evt_MovieInstanceFinish -= _onFinish;
                if (_onCurrentEnd != null) _events.Evt_CurrentMovieNotifyEnd -= _onCurrentEnd;
                if (_onTerminateAll != null) _events.Evt_TerminateAllMovies -= _onTerminateAll;
            }
        }
        catch { }
        _events = null;
        _onBegin = null;
        _onEnd = null;
        _onPlay = null;
        _onFinish = null;
        _onCurrentEnd = null;
        _onTerminateAll = null;
        _subscribed = false;
    }

    /// <summary>
    /// 换图（SceneMonitor 收到 PreLoadMap 时调用）：退订旧事件集 + CG 状态清零。
    /// 2026-09-20：旧事件集随 GameState 一起没了，不退订就会一直攥着一张哑巴集子（本类 2026-09-20 修复的根因）；
    /// 状态清零是因为旧图上的电影也随地图结束了，新的订阅由 SceneMonitor 每轮的 TryInit 自动补上。
    /// </summary>
    public static void OnSceneChanged(string reason)
    {
        bool wasSubscribed = _subscribed;
        Unbind();
        Reset(reason);
        if (wasSubscribed) A11yLog.Info($"[Cg] {reason}：电影事件集退订，等新地图的集子重新订阅（不再攥着旧图那张哑巴集子）");
    }

    /// <summary>退订并复位（mod 卸载/热重载）。</summary>
    public static void Stop()
    {
        Unbind();
        Reset("mod 卸载");
    }

    /// <summary>CG 开始：记账 + 日志 + **按游戏表决定播不播**。
    /// 来源 = MovieInstance/MovieState_Idle.Enter（电影实例真的开始播那一步）。
    ///
    /// <para><b>播报判据（2026-10-17 定稿，用户要求：土地庙上香不播、其他游戏剧情要播）</b>：
    /// 查游戏自己的过场表 <c>BGW_GameDB.GetMovieSequenceDesc(sequenceId).SequenceType</c>，
    /// 只有 <c>BtlB1.ESequenceType.StorySequence</c> 才播「进入剧情CG」。这是**表里的数据**，
    /// 不是按 id 段猜、也不是按时间窗猜：
    /// · 土地庙上香那批是 <c>InteractorSequence</c>——seq 由 <c>BUIARebirthPoint</c> 自己造：
    ///   <c>关卡Id × 1000000 + (0 首次 / 1 之后)</c>（反编译实锤），表里对应资源是
    ///   <c>…/Sequence/RebirthPoint/…CMG_*_RebirthPoint_0000_00/01</c>；实机日志对得上：
    ///   05:41:12「土地庙，上香」→ seq=20000000/20000001（表里类型=2）。
    /// · 剧情过场是 <c>StorySequence</c>：同一份日志里 05:39:49「黄风庙井，跳入」→ seq=20220056
    ///   （表里类型=1，描述「龙在渊-入井见虎」）；拨浪鼓那段 seq=20220057（描述「龙在渊-小孩跳井」）同理。
    /// 枚举值来自游戏程序集元数据：<c>BtlB1.ESequenceType { None=0, StorySequence=1, InteractorSequence=2 }</c>。
    /// 全表 476 条里类型2 共 47 条，清一色是复活点/土地庙那类；剧情过场 420 条都是类型1。</para>
    ///
    /// <para><b>为什么 2026-10-13 撤过、现在又加回来</b>：那次击杀百眼魔君时本句与击败横幅
    /// （<c>DefeatBannerSpeaker</c>）相隔 <b>16 毫秒</b>、两个抢断式撞在同一拍必丢一句，实机结果
    /// 是横幅那句话一个字都没出来。当时的处置是把这一句整条撤掉——只治了一个症状。
    /// 2026-10-17 起横幅有了自己的"占用闸"（<see cref="BannerHold"/>）：横幅开口期间任何播报
    /// （包括本句）都被压住、念完再补念，所以这句可以放心恢复，不需要再为它开特例。</para>
    ///
    /// <para><b>2026-11-04 夜间的两条追加</b>（用户原话「打 boss 都不念进入剧情CG」）：
    /// ① 备注/资产名认出是"打 boss 的中段/收尾过场"→ 整句不念（判据见 <see cref="MidFightSceneReason"/>）；
    /// ② 其余过场改成**排队式**开口，不再抢断正在念的成就句/章节卡（本句原来 `interrupt: true`，
    ///    boss 战里每段过场一响就把别人的长句剪断，用户 11-04 报的"成就播报被进入剧情CG打断"就是它）。</para>
    ///
    /// <para><b>2026-11-06 夜间</b>：把"进战 36 + 入场 5"这 41 条开场过场从静音里放回来
    /// （判据见 <see cref="FightIntroWord"/>）——只有它们能让玩家知道"找到 boss 了"；转阶段/变身/收尾照旧静音。</para>
    ///
    /// <para>CG 状态判定、导航静默、声呐挂起、超时复位等一切照旧，本方法只改"播不播、怎么播"。</para></summary>
    static void OnMovieBegin(int sequenceId, int movieId)
    {
        bool first;
        int activeCount;
        lock (Sync)
        {
            _active.Add(PairKey(sequenceId, movieId));
            activeCount = _active.Count;
            _lastBeginTick = (long)Environment.TickCount;
            _warnedLong = false;
            first = activeCount == 1;   // 之前没有别的 CG 在放 → 这是第一段（只影响日志怎么写）
            IsInCg = true;
        }
        if (!first)
        {
            A11yLog.Info($"[Cg] 又一段 CG 开始（seq={sequenceId}, movie={movieId}，当前 {activeCount} 段在放）");
            return;
        }

        // 播不播由游戏表说了算（见方法注释）。查不到表（理论上不会：MovieInstance.Create 拿不到
        // 表就不会建实例、也就不会发这个事件）时按"不播"处理，只留一行日志说明，绝不猜。
        var info = DescOf(sequenceId);
        if (info.Kind != BtlB1.ESequenceType.StorySequence)
        {
            A11yLog.Info($"[Cg] 进入剧情CG（seq={sequenceId}, movie={movieId}，"
                         + $"表里类型={(info.Kind == null ? "查不到" : info.Kind.ToString())}）→ 不播报");
            return;
        }

        string head = $"[Cg] 进入剧情CG（seq={sequenceId}, movie={movieId}，备注=「{Short(info.Note)}」";

        // 2026-11-06 夜间：只有"打 boss 的中段/收尾"过场不念（转阶段/变身/变熊/击破/击败/战胜/阵亡）。
        string why = MidFightSceneReason(info.Note, info.Path);
        if (why.Length > 0)
        {
            A11yLog.Info($"{head}，{why} → 打 boss 的中段/收尾过场，不播报）");
            return;
        }

        // 2026-11-06 夜间：进战/入场 = 开打之前那一拍，**必须念**——盲人玩家靠它知道"找到 boss 了"。
        string intro = FightIntroWord(info.Note);
        if (intro.Length > 0)
        {
            A11yLog.Info($"{head}，备注含「{intro}」 → 打 boss 的开场过场，播报（找到了 boss））");
        }
        else
        {
            // 其余过场照念，但走排队式：绝不掐断正在念的成就句/章节卡（最多被挤后一两秒）。
            A11yLog.Info($"{head}，非 boss 战过场）→ 播报（排队式，不抢断）");
        }
        try { A11yTolk.Speak("进入剧情CG", interrupt: false); }
        catch (Exception ex) { A11yLog.Warning($"[Cg] 播报异常: {ex.Message}"); }
    }

    /// <summary>这句 seq 的过场表记录（一次取回类型/备注/资产名；查不到或异常只留日志、按"不播"处理）。</summary>
    static (BtlB1.ESequenceType? Kind, string Note, string Path) DescOf(int sequenceId)
    {
        try
        {
            var d = BGW_GameDB.GetMovieSequenceDesc(sequenceId);
            return (d?.SequenceType, d?.SeqDesc ?? "", d?.MovieGraphPath ?? "");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[Cg] 过场表查询异常 seq={sequenceId}: {ex.Message}");
            return (null, "", "");
        }
    }

    /// <summary><b>打 boss 的中段/收尾过场</b>判据（2026-11-04 晚间立，2026-11-06 夜间收窄）。
    ///
    /// <para>主判据 = 表里 QA 写的中文备注 <c>SeqDesc</c>：<c>转阶段</c>（13 条，一场战斗能念好几遍的那类）、
    /// <c>变身</c>（红孩儿 → 夜叉王）、<c>变熊</c>（黑风大王二阶段）、<c>击破</c>（2）、<c>击败</c>（8）、
    /// <c>战胜</c>（14）、<c>阵亡</c>（1）。实机两场对得上：
    /// 21:25:56 的 seq=80005030 备注「击破晦月魔君」、20:46:39 的 seq=80004030 备注「击破靡道人」。</para>
    ///
    /// <para>2026-11-06 夜间把 <c>进战</c> / <c>入场</c> 从这张表里**拿掉**（那两类是开打之前，
    /// 见 <see cref="FightIntroWord"/>）；同时补进 <c>变身</c> / <c>变熊</c>——原先「变身夜叉王」那种
    /// 战斗中段的变身 CG 会念一声（旧表只认"转阶段"三个字，漏了它）。</para>
    ///
    /// <para>兜底 = 资产名 <c>MovieGraphPath</c>（备注有空着的，如实测
    /// <c>CMG_pw_fenghu_battlewin_repeat</c>）含 <c>_die</c> / <c>_dead</c> / <c>battlewin</c>。</para>
    ///
    /// <para>返回非空串 = 是中段/收尾过场，串里写"哪条判据中的"（只进日志）。**不维护 id 清单**，
    /// 判据就是游戏表自己的数据；表里没写的过场照常念，最坏只是多听一句，不会剪断别人的话。</para></summary>
    static string MidFightSceneReason(string note, string? graphPath)
    {
        if (!string.IsNullOrEmpty(note))
        {
            foreach (string w in MidFightSceneWords)
                if (note.IndexOf(w, StringComparison.Ordinal) >= 0) return $"备注含「{w}」";
        }
        if (!string.IsNullOrEmpty(graphPath))
        {
            foreach (string t in MidFightScenePathTokens)
                if (graphPath!.IndexOf(t, StringComparison.OrdinalIgnoreCase) >= 0) return $"资产名含「{t}」";
        }
        return "";
    }

    /// <summary>备注里的"打 boss 的中段/收尾"字样（表里就是这套 QA 用词，见 <see cref="MidFightSceneReason"/>）。
    /// 顺序无关：<c>变身</c>/<c>变熊</c> 与 <c>入场</c> 同时出现的只有「黑风入场变熊」，先判中段即静音。</summary>
    static readonly string[] MidFightSceneWords = { "转阶段", "变身", "变熊", "击破", "击败", "战胜", "阵亡" };

    /// <summary><b>打 boss 的开场过场</b>判据（2026-11-06 夜间，用户口径：「刚进入 boss 战斗前的那个剧情 CG
    /// 播报还是要有的，不然盲人玩家不知道到底找到了 boss 没有」）。
    ///
    /// <para>表里就两类：<c>◯◯进战</c> 36 条（广智进战 / 灵虚子进战 / 红孩儿进战 / 王灵官_进战 …）、
    /// <c>◯◯入场</c> 5 条（杨戬战入场 / 土地公入场 / 毒敌大王入场 / 晦月魔君入场 / 黑风入场变熊）。
    /// 实机日志对得上：王灵官 16:19:51 进战 CG → 16:20:03 才「进入战斗」；红孩儿 02:02:24 进战 CG
    /// → 02:02:39 才进战——都是"人走到 boss 面前、开打之前"那一拍。</para>
    ///
    /// <para>「黑风入场变熊」虽是"入场"，却发生在黑风大王二阶段变身时——它先被
    /// <see cref="MidFightSceneReason"/> 的「变熊」挡掉，走不到这里，所以不必单独列外。</para>
    ///
    /// <para>返回命中的字样（只进日志）；返回空 = 不是开场过场。</para></summary>
    static string FightIntroWord(string note)
    {
        if (string.IsNullOrEmpty(note)) return "";
        foreach (string w in FightIntroWords)
            if (note.IndexOf(w, StringComparison.Ordinal) >= 0) return w;
        return "";
    }

    /// <summary>开场过场的备注字样（见 <see cref="FightIntroWord"/>）。</summary>
    static readonly string[] FightIntroWords = { "进战", "入场" };

    /// <summary>备注空着时的兜底：资产名里的战斗收尾字样。</summary>
    static readonly string[] MidFightScenePathTokens = { "_die", "_dead", "battlewin" };

    /// <summary>日志里截短备注（表里个别备注很长，一行日志装不下）。</summary>
    static string Short(string? s, int n = 24)
        => string.IsNullOrEmpty(s) ? "无" : (s!.Length > n ? s.Substring(0, n) + "…" : s);

    /// <summary>CG 结束：不播报（用户要求），只在最后一段退出时解除导航静默。
    /// 来源 = MovieInstance/MovieState_Finished.Enter（参数顺序与开始事件一致）。
    /// 没收到过开始事件的"野结束"不改状态，只记一行日志。</summary>
    static void OnMovieEnd(int sequenceId, int movieId)
    {
        bool known, last;
        int activeCount;
        lock (Sync)
        {
            known = _active.Remove(PairKey(sequenceId, movieId));
            activeCount = _active.Count;
            last = activeCount == 0;
            if (activeCount == 0) { IsInCg = false; _warnedLong = false; }
        }
        if (last) A11yLog.Info($"[Cg] 剧情CG结束（seq={sequenceId}, movie={movieId}）");
        else if (!known) A11yLog.Info($"[Cg] 收到没有对应开始的 CG 结束（seq={sequenceId}, movie={movieId}），不影响 CG 状态（当前在放 {activeCount} 段）");
        else A11yLog.Info($"[Cg] 一段 CG 结束（seq={sequenceId}, movie={movieId}），还剩 {activeCount} 段");
    }

    /// <summary><b>序列结束通知（Evt_CurrentMovieNotifyEnd，2026-12-04 补）——只当橡皮擦</b>：
    /// 这是序列图里的 <c>BSN_NotifyPlayEnd</c> 节点发的"这场戏到此为止"（游戏自己的
    /// <c>BGS_MovieSystem</c> 也订它做收尾）。被停掉/跳过、不走 Finished 的过场，只有它能报个信。
    /// 载荷只有一个序列号，所以按 seq 把账里同序列的电影一起清掉（同一序列同时只放一个实例）。</summary>
    static void OnCurrentMovieNotifyEnd(int sequenceId)
    {
        int erased = 0;
        int activeCount;
        bool last;
        lock (Sync)
        {
            var drop = new System.Collections.Generic.List<long>();
            foreach (long k in _active)
                if ((int)(k >> 32) == sequenceId) drop.Add(k);
            foreach (long k in drop) { _active.Remove(k); erased++; }
            activeCount = _active.Count;
            last = erased > 0 && activeCount == 0;
            if (last) { IsInCg = false; _lastBeginTick = 0; _warnedLong = false; }
        }
        if (erased == 0)
        {
            A11yLog.Info($"[Cg] 序列结束通知（seq={sequenceId}）——账里没有它的电影，忽略（当前 {activeCount} 段：{ActiveIds()}）");
            return;
        }
        if (last)
            A11yLog.Warning($"[Cg] 序列结束通知（seq={sequenceId}）擦掉了 CG 残留：状态清零，导航/声呐/自动转视角恢复");
        else
            A11yLog.Warning($"[Cg] 序列结束通知（seq={sequenceId}）擦掉了一段，还剩 {activeCount} 段");
    }

    /// <summary><b>用"玩家的动作"当触发，核对一次 CG 状态是不是残留（2026-12-04，用户明确不要定时轮询）。</b>
    ///
    /// <para>只在玩家真的干了一件"只有游戏能玩时才做得成"的事时调用（发起导航 / 算出路线 / 按回车锁目标），
    /// 平时一次都不跑。判据用 <see cref="MenuGate.CanOpenInBattle"/>：战斗主界面在台上 ＋ 没有输入型页面 ＋
    /// 输入态 GameOnly —— 真在放 CG 时它一定为假，所以不会把还在放的过场误判成结束。</para></summary>
    public static void NoteUserIntent(string what)
    {
        if (!IsInCg) return;
        try
        {
            FThreading.RunOnGameThread(() =>
            {
                if (!IsInCg) return;
                if (!MenuGate.CanOpenInBattle(out _)) return;
                string ids = ActiveIds();
                A11yLog.Warning($"[Cg] 玩家{what}、游戏此刻也能操作 → 判 CG 结束通知漏发（残留 {ids}），清掉 CG 状态，导航/声呐/自动转视角恢复");
                Reset($"玩家{what}、游戏可操作");
            });
        }
        catch (Exception ex) { A11yLog.Warning($"[Cg] 按意图对账异常: {ex.Message}"); }
    }

    /// <summary>游戏一次性终止全部电影（切场景/异常收尾）：直接清零，不留残影。</summary>
    static void OnTerminateAllMovies()
    {
        int was;
        lock (Sync) { was = _active.Count; _active.Clear(); IsInCg = false; _lastBeginTick = 0; _warnedLong = false; }
        if (was > 0) A11yLog.Info($"[Cg] 电影全部终止（原有 {was} 段 CG），CG 状态清零");
    }

    /// <summary><b>实例级"开始"（Evt_PlayMovieInstance）——只记日志，一个字都不记账。</b>
    ///
    /// <para>2026-12-04 挂上来的（实机事故：第五章「火燎二关 → 丹灶谷-谷口」跳崖那段之后，
    /// <c>seq=50309001</c> 只来 NotifyMovieBegin、Never NotifyMovieEnd，`IsInCg` 卡满 10 分钟，
    /// 导航/声呐/自动转视角全哑）。这一条<b>不能</b>当开始用：2026-09-18 实机证明它会在
    /// "UI 的 SeqMediaPlayer（页 58）播的剧情过场"上<b>漏发开始</b>，拿它记账就会凭空多出假的"正在放 CG"。
    /// 现在它只负责在日志里留个时间戳，方便和下面那条"实例结束"对上号。</para></summary>
    static void OnInstancePlay(int sequenceId, b1.MovieInstance instance)
    {
        int movieId = -1;
        try { if (instance != null) movieId = instance.MovieId; } catch { }
        A11yLog.Info($"[Cg] 实例事件-开始（seq={sequenceId}, movie={movieId}）——只记日志，不记账");
    }

    /// <summary><b>实例级"结束"（Evt_MovieInstanceFinish）——只当橡皮擦：收到就按 (seq, movie) 把账里那条删掉，
    /// 绝不新增。</b>
    ///
    /// <para>为什么需要它：状态机的"结束"只从 <c>MovieState_Finished</c> 那一下发，而被<b>停掉</b>的过场
    /// （<c>MovieState_Stopping</c> / <c>PointAStop</c> / <c>Skipping</c> / <c>ExceptionProcess</c>，
    /// 例如 2026-12-04 那次"跳崖落地时换地图分块"）不走 Finished，于是那条记录永远删不掉。
    /// 实例级这条事件是另一处代码发的（<c>MovieInstance:OnSequencePlayStopped</c> 一侧），覆盖面不同。</para>
    ///
    /// <para>为什么"只删不加"是安全的：账是<b>集合</b>（键 = seq/movie 两个 int），删一个不存在的键就是空操作；
    /// 删错了最多是"少停一次 CG"（声呐早响一声），不会把不该停的停掉。反过来若拿它当开始，
    /// 会因为"漏发开始"而凭空多出假记录——所以只许删。</para></summary>
    static void OnInstanceFinish(int movieInstanceIndex, int movieSequenceId)
    {
        // 参数顺序与状态机那对相反：这个事件先给实例号、后给序列号（2026-12-04 反编译核对过）
        long key = PairKey(movieSequenceId, movieInstanceIndex);
        bool removed;
        int activeCount;
        bool last;
        lock (Sync)
        {
            removed = _active.Remove(key);
            activeCount = _active.Count;
            last = removed && activeCount == 0;
            if (last) { IsInCg = false; _lastBeginTick = 0; _warnedLong = false; }
        }
        string ids = $"(seq={movieSequenceId}, movie={movieInstanceIndex})";
        if (!removed)
        {
            A11yLog.Info($"[Cg] 实例事件-结束{ids}——账里没有这条，忽略（当前 {activeCount} 段；在放 {ActiveIds()}）");
            return;
        }
        if (last)
            A11yLog.Warning($"[Cg] 实例结束事件擦掉了残留{ids}：CG 状态清零，导航/声呐/自动转视角恢复");
        else
            A11yLog.Warning($"[Cg] 实例结束事件擦掉一段{ids}，还剩 {activeCount} 段");
    }

    /// <summary>复位（切场景 / mod 卸载 / 超时兜底）：直接清零，不播报。</summary>
    public static void Reset(string reason)
    {
        int was;
        lock (Sync) { was = _active.Count; _active.Clear(); IsInCg = false; _lastBeginTick = 0; _warnedLong = false; }
        if (was > 0) A11yLog.Info($"[Cg] CG 状态复位（{reason}，原有 {was} 段）");
    }

    /// <summary>超时兜底（SceneMonitor.OnTick 每轮调用，内部节流）：万一结束事件没来，
    /// 别把导航永久静默在 CG 状态里（只写日志、不播报）。</summary>
    public static void Poll()
    {
        long now = (long)Environment.TickCount;
        if (now - _lastPollMs < PollIntervalMs) return;
        _lastPollMs = now;
        if (!IsInCg) return;
        long begin;
        bool warned;
        lock (Sync) { begin = _lastBeginTick; warned = _warnedLong; }
        if (begin == 0) return;
        long held = now - begin;
        if (held >= 60000 && !warned)
        {
            lock (Sync) _warnedLong = true;
            // 长过场是正常的（章节收尾 CG 能到两三分钟）；这行只是给排查留证据（2026-12-04 起带上残留的 seq/movie）
            A11yLog.Info($"[Cg] CG 状态已持续 60 秒（残留 {ActiveIds()}；若是长过场属正常；若画面早没在放 CG，请把这行日志反馈）");
        }
        if (held >= MaxCgMs) Reset($"超时 {MaxCgMs / 1000} 秒没收到结束事件");
    }
}
