using System.Diagnostics;
using System.Threading;
using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.A11yMod;
using WkAccess.BM.Navigation;

namespace WkAccess.BM.Battle;

/// <summary>
/// 战斗追踪（2026-10-08 用户需求；设置菜单 → 战斗辅助 → 战斗追踪，**默认关**）：
/// 开着的时候跑图，只要 ①<see cref="CombatGate.IsActive"/> 说"现在算一场战斗"、
/// ②战场上找得到 Boss，就每 3 秒安静地报一句 Boss 的血量、方位和距离
/// （「灵虚子，100%，右前方，12米」；血量是 2026-10-08 三改按用户要求加的，见下面那段）。
///
/// <para><b>为什么要单独开一个开关（用户原话的意思）</b>：原来是拿 <c>NavMenu</c> 那条"锁定怪雷达"
/// 顶这件事的——想让它报方位，就得先用按键锁一只怪，而 mod 的机制是**一锁怪就连带起导航**；
/// 用户要的只是"打 Boss 的时候自己知道 Boss 在哪"，不是"让 mod 替我做主带路"。
/// 那条雷达 2026-10-08 已整体撤掉（墓碑注释在 <c>NavMenu.cs</c> 的 <c>PollLockedTarget</c> 下面那段：
/// <c>// ── 锁定怪实时位置雷达：2026-09-22 加，2026-10-08 撤 ──</c>），
/// 这个开关就是它的替代品：**只读扫战场，不装锁槽、不起导航、不动锁定状态**。
/// 键盘 <c>\</c>（问锁定目标朝向）与 <c>Y</c>（问锁定目标血量，2026-10-15 由 <c>G</c> 挪来）那两条按键播报一字未动，
/// 本模块也不与它们共享任何状态——按不按键、锁没锁人，都不影响这边每 3 秒报一次。</para>
///
/// <para><b>判据（两条都取自游戏自己，不自己发明）</b>：
/// ① "在战斗里" = <see cref="CombatGate.IsActive"/> —— 全项目唯一的"这算不算一场战斗"判据
///    （Boss 战与普通小怪混战都算，含 1.5 秒脱战粘滞），跟筋斗云闸门读的是同一个值；
/// ② "这一场该念谁" = 敌人列表里**血条等阶最高的那只**（等阶一样再取平面最近的）。
///    等阶用游戏自己的 <c>BtlShare.EBGUBloodBarType</c>：妖王/终王 <c>BossBar</c> &gt;
///    头目/精英 <c>EliteBar</c>；小妖 <c>EnemyBar</c> 与血条没点亮的 <c>None</c> 不进播报
///    （小妖混战一句不念，老规矩）。条型判据与全项目同源（<c>AttackAlertMonitor.IsBigUnit</c>／
///    <c>DefeatSpeaker</c>／<c>StoryData</c>／<c>WorldEntityScanner</c> 都按 BossBar/EliteBar
///    判 Boss/头目级）。**2026-10-15 起环境单位先被剔掉**（<see cref="EnemyTracker.IsAmbientPrey"/>，
///    含占位空单位 1000/4191/1402、猎场猎物、机关大铁球）：它们跟 CombatGate／下键扫描用同一张表，
///    否则第六章花果山打螳螂那关的占位空单位（同为 `EliteBar`）离得近就会把话筒抢走、反复念「空单位」。
///    <c>BUC_UnitBarInfoData.PlayerInBossBattle</c>（＝游戏每帧同步的"HUD 顶部大血条正在显示"，
///    与 <see cref="CombatGate"/> 是同一个字段）现在只当**入场券**：带它的单位不必再问"在不在打"，
///    没带它的头目/精英必须 <see cref="WorldEntityScanner.IsUnitInBattle"/> 为真（免得把站在旁边、
///    还没招惹你的头目念出来）。转阶段换人（石猿 → 大圣残躯）照旧每跳重新扫，不假装从头到尾同一只。
///    2026-10-08 用户实机报"打青蛙没声"后补的那条仍旧有效：游戏**不点**头目/精英那档的
///    <c>PlayerInBossBattle</c>——青蛙「波里个浪」在游戏自己的单位表里就是 `NormalElite / EliteBar`
///    （`_extract/unit-names-dump.txt` resId 1013），那一场 13 次扫描一次都没扫到带标志的单位，
///    整场一声没出。头目同样是"要打的架"，用户眼里它也是 Boss，所以这一档必须收，靠的就是"正在交战"。</para>
///
/// <para><b>2026-10-08 晚二改：一场里不止一个单位带 Boss 战标志（用户实机：打金池长老）</b>。
/// 用户原话：*"我这边有很多小兵，名字就叫幽魂……也纳入了战斗追踪的范围，所以我们需要补一下，
/// 在一场战斗中，优先播报血条等阶最高的单位。"* 日志坐实：13:24:52～13:26:53 那一场里
/// 6 只幽魂**个个带 <c>PlayerInBossBattle</c>**，于是"取最近的带标志单位"每 3 秒在
/// 「幽魂（9 米）」和「金池长老（10 米）」之间来回跳，🎯 行刷了一屏、播报跟着换人。
/// 两家的档次在游戏自己的单位表里本来就分得清清楚楚（`_extract/unit-names-dump.txt`）：
/// 金池长老 resId <b>1023</b> = <c>FinalBoss / BossBar</c>，幽魂 resId <b>1024</b> =
/// <c>NormalBoss / EliteBar</c>。改成**先比血条等阶、再比距离**之后，这一场只会念金池长老，
/// 幽魂再近也抢不走话筒；等 Boss 死了只剩幽魂，头目档照样接得上（不会一声不吭）。
/// <b>坑记在这儿</b>：那条枚举声明成 <c>None, BossBar, EnemyBar, EliteBar, PlayerBar</c>，
/// 数值上头目(3)反而比妖王(1)大——必须自己写档次表（<see cref="BarRank"/>），别拿数值排大小。</para>
///
/// <para><b>2026-10-08 三改：加念血量百分比（用户原话）</b>：*"现在是播报：白衣秀士前方xx米，
/// 我需要加上血量，具体就是：白衣秀士56% 前方xx米"*。血量不是新读的——本跳 <see cref="Best"/>
/// 为了判等阶／交战状态本来就把那只单位的血条数据读了一遍，顺手把同一个结构里的
/// <c>BUC_UnitBarInfoData.BloodBarPercent</c> 也带走（<see cref="Pick.HpPercent"/>），
/// **不额外读第二次、不多一次枚举**。播报从此与按键那两处完全同模板——
/// <see cref="EnvironmentScanner.FormatAliveTarget"/> 本来就是「名字，血量百分比，方位，距离米」
/// （<c>G</c> 键问血量、<c>\</c> 键问方位走的都是它），这次只是把原先写死的 <c>-1f</c>
/// （＝"血量未知，这一段省略"）换成真实读数；**读不到就仍旧传 -1f**，退回改前那句
/// 「名字，方位，N米」，绝不编数字——"读不到"包括三种：血条数据为 null、读字段抛异常、
/// 以及**整条血条数据没被游戏点亮**（<c>BarType=None</c> 那类单位连血量也是 0 占位，
/// 照读会把一只正在打你的天兵念成"0%"，见 <see cref="BloodPercent"/>）。
/// 百分比口径与屏幕上那条血条同源（大血条/精英条都是它）。</para>
///
/// <para>不设距离门槛：血条亮着就是它在场上（大血条/精英条）。响不响"叮"见下面"刻意不做的"。</para>
///
/// <para><b>同一档里只报最近的那只</b>（连战里两个妖王一起上台）：人一次只能听一句，
/// 两只都念等于把 3 秒钟塞满，还分不出该往哪转。</para>
///
/// <para><b>性能（用户专门问过）</b>：开销就三样——读一个 volatile 布尔；遍历场景缓存里的敌人列表
/// （战斗里通常 1~2 个，实机日志 <c>[Scan] 怪物扫描: 敌人列表=1/2</c>）逐个读一次血条数据；
/// 算一次方位加距离。头两样 <see cref="CombatGate"/> 每秒都在做一遍，本模块 3 秒一遍
/// ＝给它加最多 1/3，而且**不开战一次都不跑**（第一道闸是 <see cref="Enabled"/>，
/// 第二道是 <see cref="CombatGate.IsActive"/>）。
///   · **不走** <c>GetEnemyActors(cached: false)</c> 那种全场景枚举当常规路径（那才是贵的：
///     <c>GetAllActorsOfClassList</c>）；只有"缓存里一只够格的都没有"时，才补一次最新枚举
///     确认是不是"刚冒出来还没进缓存"，节流 2 秒——与 <see cref="CombatGate"/> 那条兜底同一个套路，
///     战斗里缓存本来就由 CombatGate／AttackAlertMonitor 反复刷着，正常战斗一次都补不上。
///   · 判据在**同一个缓存列表上走一遍**：每只读一次血条数据（等阶 + Boss 战标志，没带标志的再问
///     一次"在不在打"）；同场有几只头目/小兵就多走几只，**不会多枚举一遍**。实机读数见
///     <see cref="EndFight"/> 那行"平均 X 毫秒/次"——2026-10-08 青蛙那场 13 次平均 3.2 毫秒/次。
///   · 名字**每场只解析一次**（<see cref="EnvironmentScanner.ResolveUnitName"/> 在没真名时
///     还会扫一遍当前地图的登记点，别每跳都扫）；
///   · 每场打完往日志写一行平均耗时，实机可对账（见 <see cref="EndFight"/>）。</para>
///
/// <para><b>跟大家抢话筒怎么办</b>：念之前问一句"现在有没有人在念"
/// （<see cref="A11yTolk.IsSpeaking"/>／<see cref="A11yTolk.IsLikelySpeaking"/>／
/// <see cref="PassiveSpeech.IsSpeaking"/>），有人念就**跳过这一跳**——不排队、不抢断。
/// 战利品掉落、「已击败 XXX」这些错过了不会重念，绝不能被这条定时播报掐掉；
/// 跳过只是少听一次方位，3 秒后还有下一次。出口走 <see cref="PassiveSpeech.Announce"/>
/// （哨子通道，"念完没有"由哨子确认）。设置菜单开着（全局静音闸）时同样不念；
/// mod 自己的剧情站点/传送确认菜单开着、或背包/商店这类输入型页面在台上时也不念
/// （照抄撤掉那条雷达的让位规矩，见 <see cref="Poll"/> 里那段）。</para>
///
/// <para><b>刻意不做的</b>：不响"叮"（那声是近距 HRTF 听声辩位，跟这条定时播报不是一回事）；
/// 不做快捷键（跟 <c>\</c>／<c>G</c> 不抢键，也免得战斗中误触）。
/// （原来这里还写着"不念血量百分比，那是 <c>G</c> 键的事"——2026-10-08 三改按用户要求改成念了，
/// 见上面那段；念法不是自己编的，就是 <c>G</c> 键同一个模板。）</para>
///
/// <para><b>⑩ 2026-11-05 改：念「我此刻正在打的这一只」</b>（用户实机：火焰山土地）。
/// 用户原话：「战场中是有两个怪物单位，以至于我不知道到底该打哪个单位，扣血的是哪个单位？
/// 战斗追踪在这场战斗里也出现了问题」；当天第一版按「谁在掉血」猜（比两跳的血量差），
/// 实机第二轮被否：「不对，还是有问题……能否改成播报我当前正在攻击的单位？」
/// <b>案情（日志绝证）</b>：本体「火焰山土地」21:36:53→21:39:14 血条一直 59% 不动；场上同时有
/// <b>4 只同名「阴阳鱼」</b>（22:08:20 那一跳扫描：28 米 89%、53／55／59 米各 100%）。
/// 掉血判据在这些分身之间来回跳，念出来的先后是「阴阳鱼 19%，2 米」→「阴阳鱼 89%，61 米」——
/// **名字一模一样、数字却天差地别**，听的人只会觉得播报坏了。根子在「掉血」≠「我在打它」：
/// 分身的血可能是别的东西扣的，玩家这一棍只落在其中一只身上。
/// <b>改法</b>：不再猜血量，直接读游戏自己的伤害事件（<c>Evt_BGW_BeHurt</c>，<see cref="BattleDamageMonitor"/>
/// 本来就订着它：攻击者＝玩家、被击者＝挨打的那只），把"这一下打在谁身上"记进
/// <see cref="_hits"/>；每跳只要有「最近 <see cref="HIT_HOLD_MS"/> 内被我打过、还活着」的单位就念它，
/// **一只都没打到才退回念等阶最高的那只**（如躲招、跑位这几跳）。同一次挥棍扫到几只时
/// 取「最近 <see cref="HIT_SPLASH_MS"/> 里吃伤害最多的那只」，免得 AoE 一秒换三个名字。
/// 念法与老口径一个字不差：`名字，血量%，方位，N米`，切换**不加任何说明句**（用户 2026-11-05
/// 当场否掉过前缀：「不要老是加一些冗余的播报，切换还要什么播报」；名字变了本身就是说明）。
/// **纯只读**：伤害事件只是旁听，不拦伤害、不改血量、不碰锁定与导航；采样只在内存里，脱战即清。
/// 日志里换人时一行 `👊 改念我正在攻击的: …`，本场汇总带「其中 N 次念的是我正在攻击的单位」。</para>
/// </summary>
public static class CombatTracker
{
    /// <summary>播报间隔（毫秒）：用户定的"每 3 秒一次"。</summary>
    const int INTERVAL_MS = 3000;

    /// <summary>"缓存里一只带标志的都没有"时，补一次最新全量枚举的最小间隔（毫秒）。
    /// 与 <see cref="CombatGate"/> 的 FRESH_BOSS_SCAN_MS 同值同理由：Boss 刚冒出来／转阶段换人时，
    /// 场景缓存（由 AttackAlertMonitor 每 3 秒刷）里可能还没有它，但绝不能每跳都全量枚举。</summary>
    const int FRESH_SCAN_MIN_MS = 2000;

    /// <summary>高差提示门槛（米，与 <c>NavMenu.SpeakTarget</c> 按键播报同款）：叠层地图上平面距离
    /// 会骗人（盘丝洞实测），差得多了补一句"目标在你正上方约N米"。</summary>
    const double VERTICAL_HINT_M = 3.0;

    // ── 2026-11-05 加：念"我此刻正在打的这一只"（见类注释 ⑩）────────────────────────
    /// <summary>"刚被我打过"还算数的时长（毫秒）。大于一个播报间隔（3 秒）＋一点余量：
    /// 挥棍一停就跳回 Boss 会让名字在两句之间来回切，4.5 秒刚好罩住"上一跳之后到这一跳"的空档。</summary>
    const int HIT_HOLD_MS = 4500;

    /// <summary>同一个窗口（毫秒）里被我一棍扫到几只时，按这段时间内**吃伤害最多**的那只算"正在打的"。
    /// 1.2 秒够容纳一次轻棍连段，又不至于把上一只的旧账带过来。</summary>
    const int HIT_SPLASH_MS = 1200;

    /// <summary>"我打过谁"那张表的硬上限（只防极端场面：一次 AoE 扫到几十上百个东西时别让它涨起来）。
    /// 正常战斗里 4.5 秒内被我打过的单位不会超过十几只。</summary>
    const int HIT_TABLE_CAP = 64;

    /// <summary>战斗追踪开关（设置菜单／WkConfig.json 共用；**默认开**）。
    /// <para>2026-12-13（v1.5.0）从"默认关"改成"默认开"：用户口径"正式版的默认设置要和我自己
    /// 现在用的那套一样"，他存档里这条是 <c>true</c>。只动默认值，开关逻辑一字未改。</para></summary>
    public static bool Enabled = true;

    /// <summary>剧情 CG 期间静默（2026-12-05 用户要求：「进入剧情 cg 的状态下不能再播报了，影响玩家看
    /// boss 剧情；剧情结束后就恢复」）。
    /// <para><b>只由回调改，不轮询</b>：值来自 <c>CgSpeaker</c> 的电影实例事件——第一段 CG 开始时
    /// <see cref="SetCgMuted"/>(true)、最后一段结束（或全部终止／切图复位／超时兜底）时 (false)，
    /// 见 <c>CgSpeaker.NotifyCombatTracker</c>。本类的 3 秒定时器只读这个 bool，不自己判 CG。</para>
    /// <para><b>为什么不是"暂停定时器"</b>：CG 里战斗往往已经结束（打赢/转阶段），这三秒的记账
    /// （<see cref="_inFight"/>／扫描耗时）留着不动，CG 结束后第一跳照旧按当时的战场重新判，
    /// 不需要额外复位；停表再起反而多一份"起表时刻"的状态要维护。</para></summary>
    static volatile bool _cgMuted;

    static Timer? _timer;
    static bool _started;

    // ── 本场记账（只给日志/性能对账用，一个字节都不影响播报）──
    static bool _inFight;          // 上一跳在不在战斗里（用来认"这一场刚开打"）
    static int _scans;             // 本场扫了几次战场（含"没找到 Boss"的那些跳）
    static long _totalScanMs;      // 本场扫战场累计耗时（毫秒）
    static int _spoken;            // 本场真念出去了几跳（被让路/静音闸挡下的不算）
    static bool _silentLogged;     // 本场"没找到 Boss"那行日志是否已写（每场最多一行）
    static AActor? _boss;          // 本场认定的 Boss（名字缓存的钥匙：换人＝重新解析）
    static string _bossName = "";
    static long _lastFreshScanMs;  // 上次补全量枚举的时刻

    // ── 2026-11-05：我此刻在打谁（见类注释 ⑩）──
    static readonly Dictionary<AActor, HitInfo> _hits = new();  // 玩家最近打过谁、打了多少（打不到就过期）
    static readonly List<AActor> _stale = new();                // 清表用的暂存（避免在 foreach 里动字典）
    static AActor? _hitTarget;      // 本场正在念的"我在打的那只"（名字缓存的钥匙）
    static string _hitName = "";
    static int _hitTicks;           // 本场念"我在打的这只"走了几跳（日志对账用）

    /// <summary>一条"我打过它"的记录：这一小段窗口里吃了多少伤害、最后一次是什么时候挨的。</summary>
    struct HitInfo
    {
        public float Dmg;
        public long Ms;
    }

    /// <summary>开关入口（设置菜单／启动贴 WkConfig.json 共用）。
    /// 关掉时把本场记账清干净（不算"这场打完了"，不写汇总日志）。</summary>
    public static void SetEnabled(bool on)
    {
        Enabled = on;
        if (!on) ResetFight();
    }

    /// <summary>CG 状态跳变（<c>CgSpeaker</c> 的电影事件直调，2026-12-05；**游戏线程**）。
    /// 只改一个 volatile 布尔——本模块下一次定时器到时自己看它，**不在这里停表/起表**（理由见
    /// <see cref="_cgMuted"/>）。CG 开始时正在念的那一句**不去掐**：被动通道只占着喇叭不到一秒，
    /// 硬掐会连别人的被动播报一起打断，而 CG 一开头本来就有「进入剧情CG」那句要念。</summary>
    public static void SetCgMuted(bool inCg)
    {
        if (_cgMuted == inCg) return;      // 只认跳变：多段 CG 连续开始也只记一行
        _cgMuted = inCg;
        if (inCg) A11yLog.Info("[CombatTracker] 进入剧情CG：战斗追踪静默（CG 结束自动恢复）");
        else A11yLog.Info("[CombatTracker] 剧情CG结束：战斗追踪恢复（下一跳照常播报）");
    }

    /// <summary>念的这只被击败了（<see cref="DefeatSpeaker"/> 转来，2026-10-12）：当场收工。
    /// <para>由来：战斗判定改成事件驱动之后，牯护院死后尸体还在敌人缓存里，本模块把它当
    /// "本场 Boss"又念了 21 秒方位——而"它被击败了"这件事 mod 在击杀那一毫秒就已经收到
    ///（<c>Evt_BGW_BeKilled</c>，击败播报就靠它），只是没人拿它来收工。</para>
    /// <para>只清"这一场念的是谁"，不结束整场：小怪还在打、或者又上来一只，下一跳照旧认人
    ///（<see cref="Best"/> 那边还会把血量 0 的尸体一起排掉，两道一起才保证不再念它）。</para></summary>
    public static void NotifyUnitKilled(AActor victim)
    {
        try
        {
            if (victim == null || _boss == null) return;
            if (!ReferenceEquals(victim, _boss)) return;
            _boss = null;
            _bossName = "";
            // 顺手把"这一场没扫到 Boss"那行诊断压掉：原因我们刚刚亲眼看到了（它被打死了），
            // 再写一行"小怪混战？血条数据没被点亮？"只会误导排查。击杀本身 DefeatSpeaker 已经记了。
            _silentLogged = true;
        }
        catch { }
    }

    /// <summary><b>玩家这一棍打在了谁身上</b>（<see cref="BattleDamageMonitor"/> 从游戏自己的
    /// <c>Evt_BGW_BeHurt</c> 转来，攻击者＝玩家时才调；游戏线程）。
    /// <para>这就是"我正在打的那只"的<b>唯一真凭据</b>：不是等阶、不是谁在掉血、也不是锁定目标，
    /// 而是伤害真的落在谁身上（见类注释 ⑩）。这里只记一笔账，不读任何 UE 字段、不做任何判断——
    /// 一秒钟十几下也不会卡；真正的挑选在下一跳 <see cref="Poll"/> 里做。</para>
    /// <para>攒账规则：距上次挨打不超过 <see cref="HIT_SPLASH_MS"/> 就把伤害累加（同一段连棍打在同一只身上），
    /// 超过就从这一下重新算（换了目标）。脱离战斗/切图时整张表由 <see cref="ResetFight"/> 清空。</para></summary>
    public static void NotePlayerHit(AActor? victim, float dmg)
    {
        try
        {
            if (!Enabled) return;
            if (victim == null || victim.IsDestroyed) return;
            if (!(dmg > 0f)) return;

            long now = Environment.TickCount;
            if (_hits.TryGetValue(victim, out var h) && now - h.Ms <= HIT_SPLASH_MS)
            {
                h.Dmg += dmg;
                h.Ms = now;
                _hits[victim] = h;
                return;
            }
            // 新的一笔：表满了先把过期/死掉的清掉，还满就不记账（正常战斗里 4.5 秒内打过的单位不会超过十几只）
            if (!_hits.ContainsKey(victim) && _hits.Count >= HIT_TABLE_CAP)
            {
                PruneHits(now);
                if (_hits.Count >= HIT_TABLE_CAP) return;
            }
            _hits[victim] = new HitInfo { Dmg = dmg, Ms = now };
        }
        catch { }
    }

    /// <summary>启动 3 秒一跳的定时器（<c>ModMain.Init</c> 调用；热重载会重新调一次）。
    /// 关着的时候回调第一句就 return：不投递游戏线程、不碰任何 UE 接口，等于零开销。</summary>
    public static void TryInit()
    {
        if (_started) return;
        _started = true;
        _timer = new Timer(_ =>
        {
            try
            {
                if (!Enabled) return;
                FThreading.RunOnGameThread(Poll);
            }
            catch { }
        }, null, INTERVAL_MS, INTERVAL_MS);
        A11yLog.Debug($"[CombatTracker] ⏱ 战斗追踪定时器已启动（{INTERVAL_MS}ms）");
    }

    /// <summary>热重载/卸载（<c>ModMain.DeInit</c> 调用）：停定时器并清状态，旧程序集不再开口。
    /// <see cref="Enabled"/> 一并归假——新实例会照 WkConfig.json 把用户设的值贴回来。</summary>
    public static void Stop()
    {
        _started = false;
        Enabled = false;
        try { _timer?.Dispose(); } catch { }
        _timer = null;
        ResetFight();
    }

    /// <summary>一跳（**游戏线程**，由上面的定时器投递进来；内部自带异常保护）。
    /// 顺序就是四道闸：开关开着 → 不在剧情 CG 里 → 在游戏里且在战斗中 → 扫得到 Boss；任一不成立就安静退出。</summary>
    public static void Poll()
    {
        try
        {
            if (!Enabled) return;
            // 2026-12-05 用户要求：剧情 CG 期间一声不念（影响看 boss 剧情），CG 结束自动恢复。
            // 只看回调维护的旗子——本方法不查 CgSpeaker、更不轮询电影状态（见 _cgMuted）。
            if (_cgMuted) return;
            if (!GameState.IsInGame) { EndFight(); return; }
            if (!CombatGate.IsActive) { EndFight(); return; }   // 不在战斗：不念，连扫都不扫
            if (!_inFight)
            {
                // 这一场刚开打：记账清零（上一场的平均耗时已在 EndFight 里写过日志）
                _inFight = true;
                _scans = 0; _totalScanMs = 0; _spoken = 0; _silentLogged = false;
                _boss = null; _bossName = "";
            }

            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return;
            var playerPos = player.GetActorLocation();

            var sw = Stopwatch.StartNew();
            var pick = FindBoss(playerPos);
            sw.Stop();
            _scans++;
            _totalScanMs += sw.ElapsedMilliseconds;

            var boss = pick.Actor;
            if (boss == null)
            {
                // 小怪混战（或者血条数据整条没被游戏点亮，第六章花果山天兵那类）→ 这一场不念。
                // 每场只写一行：用户报"打 Boss 没声"时，这行就是第一个要看的地方。
                if (!_silentLogged)
                {
                    _silentLogged = true;
                    A11yLog.Info("[CombatTracker] 这一场没扫到 Boss/头目级单位（小怪混战？血条数据没被点亮？）→ 本场不播报");
                }
                return;
            }

            // Boss 换人（第一次认出来／转阶段换了只）→ 名字重新解析一次，并留一行日志。
            // 这行同时记下凭什么念它：血条等阶 + 带没带 Boss 战标志 + 这一场各档候选几只
            //（2026-10-08 晚金池长老那场"幽魂抢话筒"就是靠这行对出来的），供以后排查。
            if (!ReferenceEquals(boss, _boss))
            {
                _boss = boss;
                _bossName = ResolveBossName(boss);
                A11yLog.Info($"[CombatTracker] 🎯 本场 Boss：{_bossName}（{TierWord(pick)}，{pick.Summary()}）");
            }

            FVector bossPos;
            try { bossPos = boss.GetActorLocation(); } catch { return; }

            // ── 2026-11-05：先问"我这一两秒在打谁"，一只都没打到才退回念等阶最高的那只 ─────────
            //    起因（用户实机 21:35–21:40 火焰山土地那一场）：本体血条从 21:36:53 到 21:39:14
            //    一直 59%（2 分 21 秒没动），真正在掉血的是场上 4 只同名的阴阳鱼。第一版按
            //    "谁在掉血"猜，实机第二轮就露馅：22:08:27 念「阴阳鱼 19%，2 米」，九秒后
            //    22:08:36 又念「阴阳鱼 89%，61 米」——名字一样、数字天差地别。现在改成问游戏自己
            //    "这一棍实际打在了谁身上"（<see cref="NotePlayerHit"/>）。见类注释 ⑩。
            long nowMs = Environment.TickCount;
            var attack = FindAttackTarget(playerPos, nowMs, out float attackHp, out double attackDist);

            string text;
            if (attack != null)
            {
                if (!ReferenceEquals(attack, _hitTarget))
                {
                    _hitTarget = attack;
                    _hitName = ResolveBossName(attack);
                    A11yLog.Info($"[CombatTracker] 👊 改念我正在攻击的: {_hitName}（{attackHp:F0}%，{attackDist:F0}米）");
                }
                FVector ap;
                try { ap = attack.GetActorLocation(); } catch { return; }
                text = EnvironmentScanner.FormatAliveTarget(_hitName, attackHp,
                    EnvironmentScanner.AzimuthToWord(EnvironmentScanner.RecalcAzimuth(ap)), attackDist);
                double dzA = (ap.Z - playerPos.Z) / 100.0;
                if (Math.Abs(dzA) >= VERTICAL_HINT_M)
                    text += $"，目标在你正{(dzA > 0 ? "上方" : "下方")}约{Math.Abs(dzA):F0}米";
            }
            else
            {
                _hitTarget = null;      // 这几跳没打人（躲招/跑位/刚开打）→ 回到老口径
                _hitName = "";
                double dist = HorizontalDistance(playerPos, bossPos);
                text = EnvironmentScanner.FormatAliveTarget(_bossName, pick.HpPercent,
                    EnvironmentScanner.AzimuthToWord(EnvironmentScanner.RecalcAzimuth(bossPos)), dist);
                double dzM = (bossPos.Z - playerPos.Z) / 100.0;
                if (Math.Abs(dzM) >= VERTICAL_HINT_M)
                    text += $"，目标在你正{(dzM > 0 ? "上方" : "下方")}约{Math.Abs(dzM):F0}米";
            }

            // 菜单让位（照抄撤掉那条雷达的规矩）：mod 自己的剧情站点/传送确认菜单开着，
            // 或当前是背包/商店这类输入型页面 → 这一跳不念。菜单朗读是"你要的反馈"，
            // 别在人家翻站点名的时候从旁边插一句方位。（设置菜单那一路由全局静音闸挡，见 QuietEnough。）
            if (NavMenu.CurrentMode != NavMenu.Mode.Idle || EnvironmentScanSpeaker.IsInputPageBlocked())
            {
                A11yLog.Debug($"[CombatTracker] 菜单/输入型页面开着 → 跳过这一跳: \"{text}\"");
                return;
            }

            if (!QuietEnough())
            {
                A11yLog.Debug($"[CombatTracker] 有人正在念 → 跳过这一跳（不排队、不抢断）: \"{text}\"");
                return;
            }
            PassiveSpeech.Announce(text);
            _spoken++;
            if (attack != null) _hitTicks++;   // 真念出去了才算（被让路/静音挡下的不计，与 _spoken 同口径）
            A11yLog.Debug($"[CombatTracker] 第 {_spoken} 跳（扫战场 {sw.ElapsedMilliseconds}ms）: {text}");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[CombatTracker] 轮询异常: {ex.Message}");
        }
    }

    /// <summary>本场选中的那只 + 记账（只给日志/排查用，一个字节都不影响播报）。</summary>
    struct Pick
    {
        /// <summary>选中的单位（一只够格的都没有时是 null）。</summary>
        public AActor? Actor;
        /// <summary>它的血条等阶（<see cref="BarRank"/> 的值：3＝妖王/终王，2＝头目/精英）。</summary>
        public int Tier;
        /// <summary>它的血条条型是不是没被游戏点亮（<c>None</c>）——这种按头目档收下，日志里要分得清。</summary>
        public bool Unlit;
        /// <summary>它的血量百分比（0~100；读不到时 -1＝播报里省略这一段，不编数字）。</summary>
        public float HpPercent;
        /// <summary>它带没带 Boss 战标志（<c>PlayerInBossBattle</c>；只给日志用）。</summary>
        public bool ByFlag;
        /// <summary>这一场够格的妖王/终王几只（只给日志用）。</summary>
        public int BossCount;
        /// <summary>这一场够格的头目/精英几只（只给日志用）。</summary>
        public int EliteCount;
        /// <summary>这一场够格的"条型没点亮但带着 Boss 战标志"几只（只给日志用）。</summary>
        public int UnknownCount;

        /// <summary>本场候选摘要，例如「候选 7 只＝妖王 1／头目 6」；一只都没有时是「候选 0 只」。
        /// 跟前面的 🎯 名字写在同一行，用户一眼就能看出"这一场是不是有小兵在抢话筒"。</summary>
        public string Summary()
        {
            int n = BossCount + EliteCount + UnknownCount;
            if (n == 0) return "候选 0 只";
            string s = $"候选 {n} 只＝妖王 {BossCount}";
            if (EliteCount > 0) s += $"／头目 {EliteCount}";
            if (UnknownCount > 0) s += $"／条型没点亮 {UnknownCount}";
            return s;
        }
    }

    /// <summary>找这一场该念的那只：**先比血条等阶（妖王 &gt; 头目），等阶一样再比平面距离**
    /// （见类注释 ②）。缓存里一只够格的都没有、又离上次补枚举够久了 → 补一次最新全量枚举再找一遍。
    /// **纯只读**：不写任何锁定槽、不改游戏状态、不碰导航。</summary>
    static Pick FindBoss(FVector playerPos)
    {
        var pick = Best(WorldEntityScanner.GetEnemyActors(cached: true), playerPos);
        if (pick.Actor != null) return pick;

        long now = Environment.TickCount;
        if (now - _lastFreshScanMs < FRESH_SCAN_MIN_MS) return pick;
        _lastFreshScanMs = now;
        return Best(WorldEntityScanner.GetEnemyActors(cached: false), playerPos);
    }

    /// <summary>列表里最该念的那只：等阶高的压等阶低的，同一档取平面最近（与播报同一个距离口径）。
    /// 一只够格的都没有就返回空 <see cref="Pick"/>。尸体不用管：敌人列表在
    /// <see cref="WorldEntityScanner"/> 那一层就按血量排掉了，而血条数据的 <c>IsDead</c> 标志实测
    /// 不可靠（见那边的注释），所以这里不拿它当判据。</summary>
    static Pick Best(List<AActor> list, FVector playerPos)
    {
        var best = new Pick();
        double bestDist = double.MaxValue;
        foreach (var actor in list)
        {
            if (actor == null || actor.IsDestroyed) continue;
            var bar = BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(actor);
            if (bar == null) continue;

            // 2026-10-15：环境单位不当"本场该念的那只"——跟 CombatGate / 下键扫描用同一张表
            // （EnemyTracker.IsAmbientPrey，含占位空单位 1000/4191/1402、猎场猎物、机关大铁球）。
            // 起因：第六章花果山打螳螂那关的占位空单位也是 `EliteBar`，跟螳螂「碧臂螂」(4713) **同档**，
            // 同档比距离（见 Best 的排序）→ 它离玩家近就会把话筒抢走，战斗中反复念「空单位」。
            // 下键已经不列它了，这里不滤掉就自相矛盾。
            int resId = (actor as BGUCharacterCS)?.GetResID() ?? 0;
            if (EnemyTracker.IsAmbientPrey(resId) || EnemyTracker.IsAmbientPreyByName(actor)) continue;

            bool flag;
            try { flag = bar.PlayerInBossBattle; } catch { flag = false; }

            int rank = BarRank(bar);
            if (rank < 0) continue;         // 玩家条（PlayerBar）：不是要打的怪，直接跳
            bool unlit = rank == 0;
            if (unlit)
            {
                // 条型没点亮（None）但游戏说"你在 Boss 战里"：第六章花果山天兵那类单位就长这样。
                // 认不出档次先按头目这一档收下——宁可不漏念、别让整场一声不吭；它跟头目同档
                //（同档就比距离）、比妖王低一档，所以妖王在场时抢不走话筒。
                if (!flag) continue;
            }
            else if (rank < 2) continue;    // 小妖（EnemyBar）不进播报：小怪混战一句不念，老规矩

            // 2026-10-12：刚死的尸体不算。敌人缓存里死亡单位还会留一会儿（实机牯护院 06:39:55
            // 被打死、06:40:17 才从缓存里消失，中间 21 秒它一直被当成"本场 Boss"反复念方位）。
            // 血条被点亮的单位血量读成 0 就是死了/正在死 → 直接跳过；条型没点亮（None）的**不走这条**
            // （那类单位血量和条型是一起没点亮的，0 是常态，见 BloodPercent 的注释）。
            if (!unlit && BloodPercent(bar) <= 0f) continue;

            // 带 Boss 战标志的不必再问"在不在打"（标志本身就说明这一场 Boss 战正在打）；
            // 没带标志的头目/精英必须正在交战，免得把站在旁边、还没招惹你的头目念出来。
            if (!flag && !WorldEntityScanner.IsUnitInBattle(actor, bar)) continue;

            double d;
            try { d = HorizontalDistance(playerPos, actor.GetActorLocation()); } catch { continue; }

            if (unlit) best.UnknownCount++;
            else if (rank == 3) best.BossCount++;
            else best.EliteCount++;

            int tier = unlit ? 2 : rank;
            if (best.Actor == null || tier > best.Tier || (tier == best.Tier && d < bestDist))
            {
                best.Actor = actor;
                best.Tier = tier;
                best.Unlit = unlit;
                best.ByFlag = flag;
                best.HpPercent = BloodPercent(bar);
                bestDist = d;
            }
        }
        return best;
    }

    /// <summary>2026-11-05 加（见类注释 ⑩）：这一跳"我"正在打的是谁——只从
    /// <see cref="_hits"/>（游戏伤害事件攒的账）里挑，不去猜血量、不看锁定、不看等阶。
    /// <para>挑法：先按"最后一下是不是还热"（<see cref="HIT_SPLASH_MS"/> 之内）分层，热的优先；
    /// 同层比这一小段里吃的伤害（一棍扫到几只时，吃得多的是主目标）；伤害相同比谁挨得晚。
    /// 全都不热了，就比谁挨的最后一下最新——**4.5 秒（<see cref="HIT_HOLD_MS"/>）之内都算"还在打它"**，
    /// 这样挥棍一停不会立刻跳回 Boss，名字也不会在两句之间来回切。</para>
    /// <para>过期的、已经销毁的、环境单位（占位空单位/猎物/机关）一律清掉或跳过（跟 <see cref="Best"/>
    /// 用同一张表）。血条点着却读到 0% 的当作尸体跳过；条型没点亮（<c>None</c>）的照收，
    /// 血量给 -1（播报里省略百分比，见 <see cref="BloodPercent"/>）。一只都没有返回 null。
    /// **纯只读**：不碰锁定、导航、血条。</para></summary>
    static AActor? FindAttackTarget(FVector playerPos, long nowMs, out float pct, out double dist)
    {
        pct = -1f;
        dist = 0;
        PruneHits(nowMs);

        AActor? best = null;
        double bestDist = double.MaxValue;
        float bestDmg = -1f;
        long bestMs = 0;
        bool bestRecent = false;

        foreach (var kv in _hits)
        {
            var actor = kv.Key;
            if (actor.IsDestroyed) continue;

            int resId = (actor as BGUCharacterCS)?.GetResID() ?? 0;
            if (EnemyTracker.IsAmbientPrey(resId) || EnemyTracker.IsAmbientPreyByName(actor)) continue;

            var bar = BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(actor);
            if (bar == null) continue;
            float hp = BloodPercent(bar);
            bool unlit = BarRank(bar) == 0;
            if (!unlit && hp < 0f) continue;   // 条点亮着却 0%：已经死了/正在死，别念

            double d;
            try { d = HorizontalDistance(playerPos, actor.GetActorLocation()); } catch { continue; }

            bool recent = nowMs - kv.Value.Ms <= HIT_SPLASH_MS;
            float dmg = kv.Value.Dmg;
            bool take;
            if (best == null) take = true;
            else if (recent != bestRecent) take = recent;
            else if (recent) take = dmg > bestDmg || (dmg == bestDmg && kv.Value.Ms > bestMs);
            else take = kv.Value.Ms > bestMs || (kv.Value.Ms == bestMs && d < bestDist);

            if (!take) continue;
            best = actor;
            bestRecent = recent;
            bestDmg = dmg;
            bestMs = kv.Value.Ms;
            bestDist = d;
            pct = unlit ? -1f : hp;
            dist = d;
        }
        return best;
    }

    /// <summary>把"我打过谁"那张表里过期的、已经销毁的条目清掉（只清不做别的）。
    /// 一趟只在 <see cref="Poll"/>（3 秒一次）或表满时跑，条数是个位数到十几，开销可忽略。</summary>
    static void PruneHits(long nowMs)
    {
        _stale.Clear();
        foreach (var kv in _hits)
        {
            var a = kv.Key;
            if (a.IsDestroyed || nowMs - kv.Value.Ms > HIT_HOLD_MS) _stale.Add(a);
        }
        for (int i = 0; i < _stale.Count; i++) _hits.Remove(_stale[i]);
        _stale.Clear();
    }

    /// <summary>血条等阶：妖王/终王（<c>BossBar</c>）= 3 &gt; 头目/精英（<c>EliteBar</c>）= 2 &gt;
    /// 小妖（<c>EnemyBar</c>）= 1 &gt; 血条没点亮（<c>None</c>）= 0 &gt; 玩家条（<c>PlayerBar</c>）= -1
    /// （玩家条不是怪，调用方直接跳过）。
    /// **别拿 <c>BtlShare.EBGUBloodBarType</c> 的数值当大小**：游戏那条枚举声明成
    /// <c>None, BossBar, EnemyBar, EliteBar, PlayerBar</c>，数值上头目(3)反而比妖王(1)大，
    /// 照数值排会把头目排到妖王前面。档位顺序只是 mod 读这个游戏字段时定的比较规则，
    /// 不是 mod 自己编的血条类型。</summary>
    static int BarRank(BUC_UnitBarInfoData bar)
    {
        try
        {
            switch (bar.BarType)
            {
                case BtlShare.EBGUBloodBarType.BossBar: return 3;     // 妖王/终王
                case BtlShare.EBGUBloodBarType.EliteBar: return 2;    // 头目/精英
                case BtlShare.EBGUBloodBarType.EnemyBar: return 1;    // 小妖
                case BtlShare.EBGUBloodBarType.PlayerBar: return -1;  // 玩家/友方条：不是怪
                default: return 0;                                    // None：血条数据没被游戏点亮
            }
        }
        catch { return 0; }
    }

    /// <summary>血量百分比（0~100；读不出来时回 -1＝播报里省略这一段，不编数字）。
    /// 与 <c>NavMenu.SpeakTarget</c>（<c>G</c> 键／<c>\</c> 键那两处）同一个字段、同一个换算
    /// （<c>BloodBarPercent * 100f</c>）。只是把已经读出来的那份额血条数据里再取一个字段，
    /// 不产生任何额外开销。
    /// <para><b>为什么非正值一律当"读不到"</b>：血条数据整条没被游戏点亮的单位（<c>BarType=None</c>，
    /// 第六章花果山天兵那类，本模块按头目档收下）**血量和条型是一起没点亮的**——
    /// <c>WorldEntityScanner</c> 里记着实测（resId 1888 犬天兵：<c>BarType=None</c>、
    /// <c>BloodBarPercent=0</c>、<c>IsInBattle=False</c>、<c>IsDead=False</c>）。照读就会把一只
    /// 正在打你的活单位念成"0%"——那是编数字；真 0%（正好这一跳死掉的）省掉这一段也不损失什么，
    /// 下一秒它就从敌人列表里没了。所以要的是"读到的正数才念"。</para></summary>
    static float BloodPercent(BUC_UnitBarInfoData bar)
    {
        try
        {
            float v = bar.BloodBarPercent * 100f;
            return v > 0f ? v : -1f;
        }
        catch { return -1f; }
    }

    /// <summary>日志里那一小句"凭什么念它"：档次词 + 带没带 Boss 战标志（只给日志用）。</summary>
    static string TierWord(Pick pick)
    {
        string tier = pick.Unlit ? "条型没点亮（游戏只说在 Boss 战里）"
                    : pick.Tier == 3 ? "妖王血条 BossBar"
                    : "头目/精英血条 EliteBar";
        return pick.ByFlag ? $"{tier}，带 Boss 战标志" : $"{tier}，没带标志但正在交战";
    }

    /// <summary>Boss 叫什么：走扫描那条同款口径（影神图卡表 → 交互真名 → 地图登记点兜底；
    /// 三级都空时给游戏自己的等级兜底词 妖王／头目／小妖，见
    /// <see cref="EnvironmentScanner.ResolveUnitName"/>）——**名字必须来自游戏自己的文本，绝不自己发明**。
    /// 解析异常／读不出就照实念"目标"。每场只调一次（它是本模块最贵的一步）。</summary>
    static string ResolveBossName(AActor boss)
    {
        try
        {
            var n = EnvironmentScanner.ResolveUnitName(boss, out _);
            return string.IsNullOrWhiteSpace(n) ? "目标" : n;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[CombatTracker] Boss 名字解析异常: {ex.Message}");
            return "目标";
        }
    }

    /// <summary>现在够不够安静（够安静才开口）。四条任一命中就跳过这一跳：
    ///   · <see cref="A11yTolk.Suppressed"/>：设置菜单开着（全局静音闸），这会儿本来就不该有战斗播报；
    ///   · <see cref="A11yTolk.IsSpeaking"/>：读屏自报在念（SAPI 一类驱动才真返回，NVDA 恒 false）；
    ///   · <see cref="A11yTolk.IsLikelySpeaking"/>：按字数自估"上一句还没念完"——NVDA 下问不到真话，
    ///     这一条是让路的另一半（也是 2026-09-22 那条雷达用过的同一招）；
    ///   · <see cref="PassiveSpeech.IsSpeaking"/>：被动播报通道占着喇叭（掉落／已击败／奖励…）。</summary>
    static bool QuietEnough()
    {
        try { if (A11yTolk.Suppressed) return false; } catch { }
        try { if (A11yTolk.IsSpeaking()) return false; } catch { }
        try { if (A11yTolk.IsLikelySpeaking) return false; } catch { }
        try { if (PassiveSpeech.IsSpeaking) return false; } catch { }
        return true;
    }

    /// <summary>这一场打完（脱战／切图／关开关）：往日志写一行本场读数，然后清零。
    /// 这行就是"战斗追踪到底费不费机器"的实机证据——平均每次扫战场多少毫秒，用户自己能看。</summary>
    static void EndFight()
    {
        if (_scans > 0)
        {
            A11yLog.Info($"[CombatTracker] 本场扫战场 {_scans} 次（播报 {_spoken} 次"
                         + (_hitTicks > 0 ? $"，其中 {_hitTicks} 次念的是我正在攻击的单位" : "")
                         + $")，平均 {_totalScanMs / (double)_scans:F1} 毫秒/次"
                         + "（每次＝遍历敌人缓存＋读血条数据＋算方位距离）");
        }
        ResetFight();
    }

    static void ResetFight()
    {
        _inFight = false;
        _scans = 0;
        _totalScanMs = 0;
        _spoken = 0;
        _silentLogged = false;
        _boss = null;
        _bossName = "";
        // 2026-11-05：打过谁的账也一并清（不然上一场的伤害会被当成"这一场我在打它"）
        _hits.Clear();
        _stale.Clear();
        _hitTarget = null;
        _hitName = "";
        _hitTicks = 0;
    }

    /// <summary>水平距离（米）：UE 单位是厘米。**不用 3D**——与按键播报同口径，
    /// 高差由上面那句"正上方／正下方"单独补（不然叠层地图上"右方 2 米"会骗人）。</summary>
    static double HorizontalDistance(FVector a, FVector b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y;
        return Math.Sqrt(dx * dx + dy * dy) / 100.0;
    }
}
