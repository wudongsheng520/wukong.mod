using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.BM.Navigation;

namespace WkAccess.BM.Battle;

/// <summary>
/// 战斗闸门（2026-08-21 用户需求，同日扩展）：原先玩家进入战斗期间禁用 左/上/右 三个辅助键，
/// 只保留下键（怪物扫描 + 锁定导航），避免战斗按键误触发辅助播报。
///
/// <para><b>2026-10-07（盲人玩家反馈）：「闸门」这一层整段撤掉</b>——玩家原话
/// 「移除战斗状态对声呐信标的限制和对扫描建筑和交互物的限制，扫描不需要多按一次按键」。
/// 键盘的 O/U 战斗静默、手柄左/上/右 的"先按一下武装"（含三击分支）、RouteFollower 跟随循环的
/// 战斗整轮静默（声呐跟着停）全部删除。现在战斗中与战斗外是同一套规矩。
/// <b>本类继续存在也继续跑</b>，理由只有一个：它是全项目"这算不算一场战斗"的唯一判据，
/// 现在有三处在读它——① <c>A11yMod/Patches/CloudMoveGate</c> 的"战斗中不招云/不落云"；
/// ② 诊断日志（进/出战斗各一行，供玩家反馈时对时间轴）；
/// ③ <see cref="CombatTracker"/>（「战斗追踪」，2026-10-08 加：进战斗且场上找得到 Boss 时
/// 每 3 秒报一次 Boss 的方位和距离）。
/// （③ 那个位置原来站的是 <c>NavMenu</c> 那条战斗中每 3 秒的锁定目标雷达——2026-10-08 用户要求撤掉
/// 「它得先锁一只怪、一锁就连带起导航，只想听方位不值当」，当天换成了不装锁槽、不起导航的
/// 「战斗追踪」，见 <c>NavMenu</c> 里那段墓碑注释。）
/// 想恢复旧闸门：照 git 历史里 2026-10-07 之前那版把各处的 <c>CombatGate.IsActive</c> 判定加回去
/// （测试对账表里也留着旧口径的验收条）。</para>
///
/// 覆盖两类战斗：Boss/头目战（PlayerInBossBattle）与普通小怪混战（IsInBattle）。
/// LT 已无 mod 绑定（交互物扫描/导航迁至右键）；LT+任意键组合静默是 XInputPoller 的
/// 独立机制，与战斗闸门无关、全天候生效。
///
/// 检测信号（游戏官方口径，反编译实锤 + docs/idea/hud-system-analysis.md）：
///   BUC_UnitBarInfoData.IsInBattle —— 每个战斗单位"仇恨交战"标志，游戏每帧维护
///   （BUS_UnitBarInfoComp.TickIsInBattle，OnUIPageTickImpl 内调用），小怪/Boss 同源。
///   BUC_UnitBarInfoData.PlayerInBossBattle —— 游戏每帧把玩家数据里的"是否 Boss 战"
///   （IsInBossBattle = HUD 顶部 Boss/头目 大血条正在显示）同步到每个战斗单位的血条数据上。
///   首选读玩家自己的标志；读不到则退一步扫场上怪物（WorldEntityScanner.GetEnemyActors，
///   已过滤尸体）：PlayerInBossBattle 任意单位带真 = Boss 战；IsInBattle 任意单位（含
///   EnemyBar 小怪）带真 = 普通交战。
///
/// 1.5 秒粘滞：脱战/仇恨丢失短暂抖动不误恢复按键（Boss 转阶段、小怪拉脱都覆盖）。
/// 2026-08-30：3 秒 → 1.5 秒（用户实测脱战恢复太慢）。
/// 2026-09-20 扩口径（第六章花果山"没血条的天兵"）：花果山的犬天兵（resId=1888）血条数据组件在，
/// 但整条数据没被游戏点亮（BarType=None、血量 0、IsInBattle=False），血条口径判敌判交战全失灵——
/// 打起来不进战斗、下键还说"附近没有怪物"。现在敌人列表补上游戏口径 BGUIsEnemyTeam/BGUIsUnitDead，
/// 交战判据补上 BGUIsUnitInBattle 兜底（探针实锤：犬天兵肉搏时=True，友方猪八戒也 True，
/// 所以它只当"是否在打"，敌我仍由列表保证）。1~5 章条型正常的单位行为一字未变。
/// 2026-08-22：进入战斗不再终止导航——NavMenu 只退菜单（OnCombatStarted），
/// RouteFollower 跟随循环看到本闸自行整轮静默（线程保活），脱战自动续上。
/// <b>两处都已在 2026-10-07 撤掉</b>（见类注释）；本类现在只负责"算不算一场战斗"这个事实本身。
/// 游戏线程轮询（SceneMonitor.OnTick 驱动，内部 1 秒节流）；IsActive 为 volatile，
/// 读它的都是游戏线程（CloudMoveGate / 诊断日志 / CombatTracker；2026-10-08 前还有 NavMenu 雷达）。
/// 进入/退出只写日志不播报——战斗正是要安静的时候。
///
/// 2026-09-19 豁免单位（第六章凤翅将军）：它一靠近游戏就进 Boss 战，可它根本不是"要打的架"
/// （骑上去抓触须的坐骑），战斗静默反而把抓它那几秒全废——右键要"两短一长"才锁得上，它早飞了。
/// 现在判战斗时把它排除：敌人 + 带交互数据 + 游戏名里带"蟋蟀"（游戏叫它"蟋蟀击杀点"）三条同时满足
/// 才算豁免；认不出来照旧按战斗算（宁慢不错）；混战（还有别的怪在打你）也照旧算战斗。
/// 2026-09-19 二改（首版实测无效）：首版把"只有蟋蟀带着 Boss 战标志"和"一个单位都没认领标志"
/// 一起返回，调用方看到这个值就走了"认不出 → 照旧算 Boss 战"的兜底，豁免被吃掉——日志里
/// 🦗 行和 ⚔️ 行打在同一毫秒就是铁证。现在认人结果分三态（Unknown/Real/ExemptOnly），
/// 只有蟋蟀 → 直接放行；真认不出时才兜底算战斗（唯一例外：身边 200 米内有蟋蟀 → 也算它干的）。
/// 每次判到"有单位带 Boss 战标志"还会按 10 秒节流写一行 🔎 诊断，把单位名和是否豁免记进日志。
/// 2026-09-20 环境生物豁免（用户实测：2.0 神之猎场猎物兔子/鹤/鹿/鸡/犀牛/乌龟）：这批生物有血条数据
/// 组件（于是进了敌人列表、下键也扫得到），但游戏里**打不了也打不着**，只丰富环境；它们一靠近
/// 就把 mod 推进小怪战斗闸门 → 跑图时 左/上/右 静默、导航被暂停。判据两条任一命中即豁免：
/// ① 已知猎物单位ID（EnemyTracker.IsAmbientPrey，4180~4185，精确）；② 游戏口径敌我
/// （BGUIsEnemyTeam(玩家,它)=false，通用）。真怪两条都不命中，行为一字不变。
/// 2026-09-29 机关单位豁免（用户实机：火焰山环道那个滚来滚去的大铁球 resId 4499）：它跟猎物相反，
/// **会打人**，但属于"沿路机关"——一路滚过来、人只要在道上就一直在交战圈里，闸门一进，
/// 导航被暂停，用户就是卡在"没法顺着导航冲过这段路"。于是把它一并放进
/// <see cref="EnemyTracker.IsAmbientPrey"/> 那张 ID 表（精确到单位ID，零误伤）：
/// 不计战斗、十字键与导航照常；它该撞你还是撞你（豁免的只是"算不算一场战斗"）。
/// </summary>
public static class CombatGate
{
    /// <summary>战斗进行中（volatile：XInputPoller 线程读，游戏线程写）。</summary>
    public static volatile bool IsActive;

    /// <summary>当前战斗层级（日志区分用）。</summary>
    enum CombatKind { None, Boss, Regular }

    /// <summary>脱战粘滞时长（毫秒）：最后确认交战超过此时长才恢复按键。
    /// 2026-08-30：3000 → 1500（用户实测脱战恢复太慢）。</summary>
    const int HYSTERESIS_MS = 1500;

    /// <summary>刷新节流（毫秒）：OnTick 每 2 秒驱动，节流后约 1 秒一次。</summary>
    const int POLL_INTERVAL_MS = 1000;

    /// <summary>Boss 战认人时，缓存列表认不出单位 → 要一次最新全量列表的最小间隔（2026-09-19）。
    /// 蟋蟀刚冒出来时场景缓存（3 秒一刷）里可能还没有它，但也不能每次轮询都全量枚举。</summary>
    const int FRESH_BOSS_SCAN_MS = 2000;

    /// <summary>豁免单位日志节流（毫秒）：蟋蟀在场时每 10 秒最多写一行，不刷屏。</summary>
    const int EXEMPT_LOG_INTERVAL_MS = 10000;

    /// <summary>"认不出是谁挑事"时，判定附近豁免单位（蟋蟀）的半径（米）。蟋蟀会飞、巡逻范围大，给得宽松。</summary>
    const double EXEMPT_NEARBY_RADIUS_M = 500.0;

    /// <summary>最近一次"要最新列表认 Boss"的时刻。</summary>
    static long _lastFreshBossScanMs;
    /// <summary>最近一次写"豁免单位"日志的时刻。</summary>
    static long _lastExemptLogMs;
    /// <summary>最近一次写"Boss 战标志单位"诊断日志的时刻。</summary>
    static long _lastDiagLogMs;

    /// <summary>小怪交战距离门槛（3D 米）：超过此距离的仇恨不计战斗。
    /// 用 3D（含高低差）是因为这个 bug 正是"独木桥下/水潭里"的高度差场景；阈值可调。</summary>
    const double COMBAT_ENGAGE_DISTANCE_M = 30.0;

    static long _lastSeenInBattleMs;
    static long _lastPollMs;
    static bool _prevActive;

    /// <summary>游戏线程轮询（SceneMonitor.OnTick 调用，内部自带节流与异常保护）。</summary>
    public static void Poll()
    {
        var now = (long)Environment.TickCount;
        if (now - _lastPollMs < POLL_INTERVAL_MS) return;
        _lastPollMs = now;
        try
        {
            if (!GameState.IsInGame)
            {
                _lastSeenInBattleMs = 0;
                SetActive(false, CombatKind.None);
                return;
            }

            var kind = ReadCombatKind();
            if (kind != CombatKind.None)
            {
                _lastSeenInBattleMs = now;
                SetActive(true, kind);
            }
            else if (IsActive && now - _lastSeenInBattleMs >= HYSTERESIS_MS)
            {
                SetActive(false, CombatKind.None);
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[CombatGate] 轮询异常: {ex.Message}");
        }
    }

    /// <summary>场景切换复位（PreLoadMap 时调用）：防交战标志跨图残留导致按键长期禁用。</summary>
    public static void Reset()
    {
        _lastSeenInBattleMs = 0;
        _lastPollMs = 0;
        SetActive(false, CombatKind.None);
    }

    /// <summary>读当前交战状态：Boss 战 / 普通小怪战（近身才计）/ 无。</summary>
    static CombatKind ReadCombatKind()
    {
        var player = WkUtils.GetControlledPawn();
        bool havePlayer = player != null && !player.IsDestroyed;

        // ① 玩家自己的 Boss 战标志（游戏每帧维护，最省事）。Boss 战不加距离门槛。
        //    2026-09-19：这个标志只说"你在 Boss 战里"，不说"跟谁打"——要认人得看场上单位（见 IsExemptFromCombat）。
        bool playerBossFlag = false;
        if (havePlayer)
        {
            var playerBar = BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(player);
            playerBossFlag = playerBar != null && playerBar.PlayerInBossBattle;
        }

        // ② 场上怪物：Boss 条/精英条 → Boss 战；交战（IsInBattle）且近身 → 小怪战。
        //    玩家 IsInBattle 只是"仇恨"标志，远处怪亮血条也会置位——必须加距离门槛，
        //    远处仇恨不算战斗（2026-08-30 修复：独木桥/悬崖边远处怪误禁键）。
        //    枚举用 cached=true（场景缓存由 AttackAlertMonitor 每 3 秒刷新，够新且省性能）。
        FVector? playerPos = havePlayer ? player.GetActorLocation() : (FVector?)null;
        foreach (var actor in WorldEntityScanner.GetEnemyActors(cached: true))
        {
            if (actor == null || actor.IsDestroyed) continue;
            var bar = BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(actor);
            if (bar != null && bar.PlayerInBossBattle) continue;   // Boss 战单位单独处理（见 ③，要认人）
            if (!playerPos.HasValue) continue;
            if (!IsInCombatRange(playerPos.Value, actor)) continue;
            // 交战判据（2026-09-20 扩口径）：血条数据的 IsInBattle 优先；第六章花果山那类
            // "血条数据整个没被游戏点亮"的天兵（BarType=None、血量 0、IsInBattle 恒 False）
            // 退到游戏自己的 BGUIsUnitInBattle 兜底。敌我仍由敌人列表保证：
            // 血条口径 + （血条失灵时）BGUIsEnemyTeam 游戏口径，见 WorldEntityScanner.IsHostileAlive。
            if (!WorldEntityScanner.IsUnitInBattle(actor, bar)) continue;
            if (IsExemptFromCombat(actor)) continue;   // 蟋蟀型（骑乘/特殊单位）：不算战斗
            return CombatKind.Regular;
        }

        // ③ Boss 战：认一下是谁在打——只有豁免单位（蟋蟀）挑起的，不算战斗（2026-09-19 用户需求）
        if (playerBossFlag)
        {
            switch (JudgeBossFight(allowFreshScan: true, logDiag: true))
            {
                case BossJudge.Real:
                    return CombatKind.Boss;
                case BossJudge.ExemptOnly:
                    // 2026-09-19 二改：以前这条和"认不出"共用返回值，结果豁免被兜底吃掉了
                    return CombatKind.None;
                default:
                    // 认不出是谁在挑事（标志只挂在玩家身上、场上没人认领）：宁慢不错 → 算 Boss 战。
                    // 唯一例外：身边就蹲着一只豁免单位（蟋蟀）→ 那就是它干的，不算战斗。
                    if (HasExemptNearby(playerPos)) return CombatKind.None;
                    return CombatKind.Boss;
            }
        }

        // ④ 玩家标志没亮，但场上有单位带着 Boss 战标志（标志同步少见滞后）→ 按单位判（不额外全量枚举）
        return JudgeBossFight(allowFreshScan: false, logDiag: false) == BossJudge.Real
            ? CombatKind.Boss : CombatKind.None;
    }

    /// <summary>Boss 战认人结果（2026-09-19 二改：三态——"只有蟋蟀"和"谁都没认出来"必须分开，
    /// 前者放行、后者照旧算战斗）。</summary>
    enum BossJudge
    {
        /// <summary>场上没有任何单位认领 Boss 战标志 → 不知道是谁挑的事。</summary>
        Unknown,
        /// <summary>有非豁免单位带着标志 → 真 Boss 战。</summary>
        Real,
        /// <summary>只有豁免单位（蟋蟀）带着标志 → 不算战斗。</summary>
        ExemptOnly,
    }

    /// <summary>Boss 战认人：场上有非豁免单位带着 Boss 战标志 → Real；只有豁免单位（蟋蟀）→ ExemptOnly；
    /// 一个单位都没认到 → Unknown。场景缓存里没人认领标志时，allowFreshScan=true 才要一次最新全量列表（节流 2 秒）。</summary>
    static BossJudge JudgeBossFight(bool allowFreshScan, bool logDiag)
    {
        var judge = ScanBossFlagUnits(WorldEntityScanner.GetEnemyActors(cached: true), logDiag);
        if (judge != BossJudge.Unknown) return judge;
        if (!allowFreshScan) return BossJudge.Unknown;
        long now = Environment.TickCount;
        if (now - _lastFreshBossScanMs < FRESH_BOSS_SCAN_MS) return BossJudge.Unknown;
        _lastFreshBossScanMs = now;
        return ScanBossFlagUnits(WorldEntityScanner.GetEnemyActors(cached: false), logDiag);
    }

    /// <summary>扫一遍列表里"带着 Boss 战标志"的单位。logDiag 时按 10 秒节流写一行诊断
    /// （把认到的单位名和是否豁免写进日志——这张表就是以后排查"到底谁在挑事"的唯一依据）。</summary>
    static BossJudge ScanBossFlagUnits(List<AActor> list, bool logDiag)
    {
        bool anyFlag = false, anyReal = false;
        string names = null;
        foreach (var actor in list)
        {
            if (actor == null || actor.IsDestroyed) continue;
            var bar = BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(actor);
            if (bar == null || !bar.PlayerInBossBattle) continue;
            anyFlag = true;
            bool exempt = IsExemptFromCombat(actor);
            if (!exempt) anyReal = true;
            if (logDiag)
            {
                var n = EnvironmentScanner.ResolveUnitName(actor, out _);
                if (string.IsNullOrEmpty(n)) n = actor.GetName();
                names = names == null ? $"{n}{(exempt ? "(豁免)" : "")}"
                                      : $"{names}, {n}{(exempt ? "(豁免)" : "")}";
            }
            if (anyReal) break;   // 已经确定是真 Boss 战，后面的名字不用再查
        }
        if (logDiag && anyFlag && ThrottleDiag())
            A11yLog.Info($"[CombatGate] 🔎 Boss 战标志单位: {names} → {(anyReal ? "判真 Boss 战" : "判豁免放行")}");
        if (anyReal) return BossJudge.Real;
        return anyFlag ? BossJudge.ExemptOnly : BossJudge.Unknown;
    }

    /// <summary>认不出是谁挑事时的兜底：方圆（默认 500 米内）有没有豁免单位（蟋蟀）。
    /// 蟋蟀会飞、巡逻范围大，半径给得宽松；只有"敌人 + 带交互数据 + 游戏名含蟋蟀"三合一的单位才算，
    /// 所以不会把别的 Boss 战误判成豁免。命中时按 10 秒节流写一行带距离的日志（方便以后调半径）。</summary>
    static bool HasExemptNearby(FVector? playerPos)
    {
        if (!playerPos.HasValue) return false;
        double r2 = EXEMPT_NEARBY_RADIUS_M * 100.0;
        r2 *= r2;
        foreach (var actor in WorldEntityScanner.GetEnemyActors(cached: true))
        {
            if (actor == null || actor.IsDestroyed) continue;
            if (!IsExemptFromCombat(actor)) continue;
            try
            {
                var p = actor.GetActorLocation();
                double dx = p.X - playerPos.Value.X, dy = p.Y - playerPos.Value.Y, dz = p.Z - playerPos.Value.Z;
                double d2 = dx * dx + dy * dy + dz * dz;
                if (d2 > r2) continue;
                if (ThrottleDiag())
                {
                    A11yLog.Info($"[CombatGate] 🦗 豁免单位在 {Math.Sqrt(d2) / 100.0:F0} 米内，且没人认领 Boss 战标志 → 判豁免放行");
                }
                return true;
            }
            catch { }
        }
        return false;
    }

    /// <summary>诊断日志节流（10 秒一行）。</summary>
    static bool ThrottleDiag()
    {
        long now = Environment.TickCount;
        if (now - _lastDiagLogMs < EXEMPT_LOG_INTERVAL_MS) return false;
        _lastDiagLogMs = now;
        return true;
    }

    /// <summary>战斗豁免单位（"不是要打的架"的单位 → 不计战斗）：
    /// ① 环境生物（2026-09-20，神之猎场猎物兔子等）：见 IsAmbientCreature；
    /// ② 骑乘/特殊杂交单位（2026-09-19 用户需求，第六章凤翅将军）：
    /// 它一靠近游戏就进 Boss 战 → 十字键左/上/右曾进战斗静默（2026-10-07 起战斗已不再静默任何键）、菜单被自动关、
    /// 导航因"战斗中"暂停——可它根本不是要打的架，是骑上去抓的坐骑，抓它那几秒钟全废。
    /// 判据两条同时满足（宁可漏豁免，不可错豁免）：
    ///   ⓐ 敌人 + 带交互数据（骑乘/剧情杂交单位的指纹；普通小怪没有交互数据）
    ///   ⓑ 游戏给它的名字里带"蟋蟀"（游戏自己叫它"蟋蟀击杀点"，这名字不在我们的数据文件里）
    /// 读不到名字/读不出交互数据 → 照旧算战斗。</summary>
    static bool IsExemptFromCombat(AActor actor)
    {
        try
        {
            // ① 环境生物（2026-09-20 用户实测：神之猎场猎物兔子/鹤/鹿/鸡/犀牛/乌龟）。
            //    它们有血条数据组件（所以进了敌人列表、下键扫得到），但游戏里打不了也打不着，
            //    只是丰富环境；mod 却因此进战斗闸门 → 跑图时 左/上/右 全静默、导航被暂停。
            if (IsAmbientCreature(actor, out var why))
            {
                LogExemptThrottled(why);
                return true;
            }
            // ② 骑乘/特殊杂交单位（蟋蟀，2026-09-19）：见下面的注释
            if (BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(actor) == null) return false;   // 先查便宜的那条
            var name = AreasData.NormalizeName(EnvironmentScanner.ResolveUnitName(actor, out _));
            if (string.IsNullOrEmpty(name) || !name.Contains("蟋蟀")) return false;
            long now = Environment.TickCount;
            if (now - _lastExemptLogMs > EXEMPT_LOG_INTERVAL_MS)
            {
                _lastExemptLogMs = now;
                A11yLog.Info($"[CombatGate] 🦗 {name} 是豁免单位（骑乘/特殊）：不计战斗，十字键照常可用");
            }
            return true;
        }
        catch { return false; }
    }

    /// <summary>环境生物判定（2026-09-20，神之猎场猎物）：三条判据任一命中即豁免。
    ///   ① 已知环境猎物单位ID（<see cref="EnemyTracker.IsAmbientPrey"/>）——精确，零误伤；
    ///   ② 游戏口径敌我：玩家和它**不在敌对阵营**（BGUFunctionLibraryCS.BGUIsEnemyTeam 为 false）
    ///      ——通用兜底，以后游戏再往地图上撒环境生物（鸟/兽/虫）也能自动认出来；
    ///   ③ 资产名里的物种词命中环境生物词表（<see cref="EnemyTracker.IsAmbientPreyByName"/>，
    ///      2026-09-23 补老鼠：同批猎物拿不到 resId、又被游戏挂了"敌对"旗，①②都认不出它）。
    /// 真怪（敌对阵营）两条都不命中 → 照旧算战斗，行为一字不变；玩家读不到/异常 → 也算战斗（宁慢不错）。</summary>
    static bool IsAmbientCreature(AActor actor, out string why)
    {
        why = "";
        try
        {
            int resId = (actor as BGUCharacterCS)?.GetResID() ?? 0;
            if (EnemyTracker.IsAmbientPrey(resId)) { why = "猎场猎物"; return true; }
            // 第二判据（2026-09-23 补老鼠）：拿不到 resId 的同批 2.0 猎场野生动物，按资产名认
            if (EnemyTracker.IsAmbientPreyByName(actor)) { why = "猎场野生动物"; return true; }

            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return false;
            if (!BGUFunctionLibraryCS.BGUIsEnemyTeam(player, actor)) { why = "非敌对阵营"; return true; }
        }
        catch { }
        return false;
    }

    /// <summary>环境生物豁免日志（10 秒节流）：把"念得出的名字 + 判据"记进日志，
    /// 以后调判据/查"谁在挑事"就看这几行。名字解析花钱，所以放节流之后。</summary>
    static void LogExemptThrottled(string why)
    {
        long now = Environment.TickCount;
        if (now - _lastExemptLogMs <= EXEMPT_LOG_INTERVAL_MS) return;
        _lastExemptLogMs = now;
        A11yLog.Info($"[CombatGate] 🐇 场上环境生物（{why}）：不计战斗，十字键/导航照常");
    }

    /// <summary>小怪是否近身交战（3D 距离 ≤ 门槛；UE 单位厘米 /100 = 米）。</summary>
    static bool IsInCombatRange(FVector playerPos, AActor enemy)
    {
        try
        {
            var p = enemy.GetActorLocation();
            double dx = p.X - playerPos.X;
            double dy = p.Y - playerPos.Y;
            double dz = p.Z - playerPos.Z;
            return Math.Sqrt(dx * dx + dy * dy + dz * dz) / 100.0 <= COMBAT_ENGAGE_DISTANCE_M;
        }
        catch { return false; }
    }

    /// <summary>闸门状态切换（只写日志，不播报——战斗中保持安静）。
    /// <b>2026-10-07 起不再挡任何东西</b>：原先这里还要 <c>NavMenu.OnCombatStarted()</c> 退菜单，
    /// 现在战斗中菜单照常可用（四个十字键都能按），那一句删除；"进战斗把扫怪指针回零"保留
    /// （那是手感优化，不是限制）。</summary>
    static void SetActive(bool active, CombatKind kind)
    {
        if (active == _prevActive) return;
        _prevActive = IsActive = active;
        if (active)
        {
            A11yLog.Info(kind == CombatKind.Boss
                ? "[CombatGate] ⚔️ 进入 Boss 战（2026-10-07 起不再禁用任何辅助键，只作日志/战斗判据）"
                : "[CombatGate] ⚔️ 进入战斗（小怪）（同上：不再禁用按键）");
            // 2026-09-22 用户需求：进战斗"刷新一次扫怪"——下键指针回零，战斗中第一下下键
            // 念的必定是距离最近的怪（跑图时按到一半的指针不会带进战斗）。
            EnvironmentScanner.ResetEnemyPointer();
            A11yLog.Info("[CombatGate] 扫怪指针已重置：下键从最近的怪开始");
        }
        else
        {
            A11yLog.Info("[CombatGate] 🕊️ 战斗结束（辅助键一直是可用的，本行只是对时间轴）");
        }
    }
}
