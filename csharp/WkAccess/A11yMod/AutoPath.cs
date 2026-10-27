using System.Diagnostics;
using WkAccess.A11y;
using WkAccess.BM.Battle;
using WkAccess.BM.Navigation;

namespace WkAccess.A11yMod;

/// <summary>
/// 自动转视角（原名「自动寻路」，2026-10-25 用户改名——它只转镜头、一步都不走，
/// 叫"寻路"会让人以为会自己走路；2026-10-24 用户需求，口径全在 docs\自动转视角-实施计划-20261024.md）：
/// <b>导航中、声呐信标在响时，镜头自动转到"叮"的方向，让"叮"永远落在正前方。</b>
///
/// <para><b>只转镜头，什么都不按</b>：不注入移动、不自动跳、不自动交互——这一版只替玩家做
/// "把镜头掰到信标那一边"这一件事（用户口径「不做自动走路」：送人下悬崖的风险太高）。</para>
///
/// <para><b>怎么转</b>：复用它旁边那套已经实机跑熟的镜头通道（<see cref="CameraTurnKeys"/> 的
/// 30ms 游戏线程节拍 + <c>APlayerController.AddYawInput</c> + 引擎那 ×2.5 的遗留缩放），
/// 转速取"方向键转镜头"那一档（110 × 2.5 = 275°/秒，转半圈约 0.65 秒）。<b>只写偏航</b>，
/// 俯仰一个字节都不动——跟的是"往哪走"，不是"看多高"。</para>
///
/// <para><b>瞄哪儿</b>：瞄<b>信标这一拍正在指的那个锚点</b>（<see cref="NavigationBeacon.TryGetAnchor"/>），
/// 也就是"叮"本身落在那儿的同一点——不是路线终点、不是下一个路径点。耳听的与镜头转的必须是同一个点，
/// 否则会出现"听见右前、镜头却往左"。锚点由信标自己按原有节奏（默认 500ms）一档一档往前挪
/// （约 5 米一档），所以镜头是<b>跟档</b>而不是每帧新算：目标不动时闭环把误差压进死区就停手。</para>
///
/// <para><b>什么时候退场</b>（用户逐条拍的五条，别自行加第六条）：</para>
/// <list type="number">
/// <item><b>进战斗</b> → 退出，播「转视角暂停」；总开关保持开，任何一次路线重算都恢复（播「转视角恢复」）；</item>
/// <item><b>原生锁定</b>（游戏自己的 <c>LockTargetActor</c> 非空：手动锁/技能自动锁/剧情强锁）→ 退出，
/// 播「转视角暂停」；<b>解锁后也不自动接回</b>，同样等路线重算——那期间镜头归游戏；</item>
/// <item><b>玩家自己转镜头</b>（方向键、鼠标/右摇杆、分号键视角回中）→ 退出，<b>不出声</b>，
/// 也是等路线重算才回来（不做"让路 N 秒自动接回"）；</item>
/// <item>页面/开关被挡住（开了菜单、窗口不在前台…）→ <b>只是不写镜头，不算退出</b>——
/// 玩家关掉菜单回来，它接着跟。</item>
/// <item><b>路线截断续航</b>（2026-10-26 用户加的第五条）：续航一开始就<b>静默退出</b>，
/// 这一次重规划<b>不算恢复</b>；重规划完按"新终点有没有往目标方向前进 5 米以上"定去留——
/// 前进了（<see cref="NoteTruncationContinued"/>）当场接回来接着转，没前进/没路（原地打转）就
/// <b>一直留在玩家手里</b>，等下一次续航再判。口径：「续航成功还是要及时转视角，失败了不准转」
/// ——老版本把续航也算恢复，于是走到截断处 1.4 秒内连甩三次镜头，还把玩家正转的镜头抢回去。</item>
/// </list>
///
/// <para><b>锁怪（非原生）之后一路待命，直到玩家按 Tab</b>（2026-10-27 用户口径，
/// 见 <see cref="_holdForTab"/>）：<c>GameTargetLock</c> 走强行锁定之前调
/// <see cref="NoteMonsterForcedLock"/> 落闸，这一段导航里任何重算（含续航成功）都不接回镜头；
/// 唯一出口是玩家按 Tab 重询（<see cref="OnPlayerRequestedRepath"/>，手柄左摇杆双击同一条）——
/// 「按 Tab 刷新、视角对准声呐，这算正常」。<b>只管锁怪</b>，锁建筑/交互物不经过这里。</para>
///
/// <para><b>"玩家自己在转镜头"是怎么认的</b>（计划 §6.1 风险 3：认不准就宁可多退出）：
/// 方向键好认（直接问键）；鼠标与右摇杆没有一处便宜又权威的读数，这里用<b>闭环残差</b>近似——
/// 每拍记下"我们这一拍喂了多少度"，下一拍量镜头实际转了多少，<b>多出来的部分</b>就是别人转的。
/// 单拍超过 <see cref="PlayerTurnDeg"/> 且<b>连续两拍同号</b>才算（防"游戏晚一帧才吃输入"那种
/// 一次性的正负跳变）；两条都满足 = 玩家至少在用 200°/s 的速度掰镜头，此时让位是对的。</para>
///
/// <para><b>开关</b>：设置菜单 →「导航辅助」→ 第一条「自动转视角」（<c>nav.autopath</c>，默认开；
/// <b>键名不改</b>——2026-10-25 只改了显示名，玩家以前存下的开关值照旧有效）。
/// 三条规矩（用户定）：① <b>声呐没开时它处于"关"的状态</b>（声呐是前提）；② 玩家在菜单里硬开、
/// 而声呐没开 → 只念一句「需开启声呐导航」、<b>依旧是关</b>；③ 声呐被关掉 → 它跟着变成关
/// （<b>要玩家再手动开一次</b>，不做"声呐回来它自己回来"）。</para>
///
/// <para><b>线程</b>：本类所有方法都在游戏线程上跑（<see cref="Step"/> 由 <see cref="CameraTurnKeys"/>
/// 那个 30ms 游戏线程节拍调用；通知来自 <c>RouteFollower</c>，它的每一拍 2026-10-12 起也在游戏线程上），
/// 所以字段不加锁。</para>
/// </summary>
internal static class AutoPath
{
    // ── 参数（初值见计划 §五；实机要调先看日志里的"误差/喂入"）────────────────────────

    /// <summary>死区：偏差 ≤ 3° 不动。信标约 5 米才前进一档，闭环在死区边上会有一点点抖，
    /// 3° 在听觉上听不出来（耳听定位的精度本来也在几度）。</summary>
    const float DeadzoneDeg = 3f;

    /// <summary>每拍最多消化剩余误差的一半。喂多了下一拍误差自然变小、自己往回走
    /// （与视角回中同一套道理），所以这个数只影响"跟得紧不紧"，不影响"准不准"。</summary>
    const float Gain = 0.5f;

    /// <summary>单拍最多算多少毫秒：游戏线程卡一下（加载/GC）不许一抬手就是半圈。</summary>
    const float MaxStepMs = 150f;

    /// <summary>状态/调参日志节流（与信标的诊断日志同口径，5 秒一行就够看）。</summary>
    const long LogMs = 5000;

    /// <summary>锚点最多"新鲜"多久：信标默认 500ms 一档，超过 3 秒没刷新（菜单开着、声呐被挂起、
    /// CG 停了一下）就<b>停止写镜头</b>——拿着一个过期的锚点硬转，等于闭着眼睛掰方向。
    /// 只停写、不算退出：锚点一回来就接着跟。</summary>
    const long AnchorStaleMs = 3000;

    /// <summary>锚点离人这么近（1 米内）就不转了：方位角在脚下会乱跳，而且这时候已经到跟前了，
    /// 收尾归到达判定（3 米）管。</summary>
    const float MinAnchorDistCm = 100f;

    /// <summary>"多出来的转动"单拍超过几度才怀疑玩家（≈ 200°/秒）。见类注释最后一段。</summary>
    const float PlayerTurnDeg = 6f;

    /// <summary>怀疑要连续几拍同号才算数（防一次性的正负跳变）。</summary>
    const int PlayerTurnTicks = 2;

    static readonly Stopwatch Clock = Stopwatch.StartNew();

    /// <summary>开关真值（设置项 <c>nav.autopath</c>，<b>默认开</b>）。唯一入口 <see cref="SetEnabled"/>
    /// （菜单）与 <see cref="SetEnabledFromConfig"/>（启动贴配置）——后者不校验声呐，
    /// 因为启动时两项的先后由注册表定，校验会误伤（见 <see cref="SanitizeAfterLoad"/>）。
    /// <para><b>为什么这里必须写 <c>= true</c></b>：WkConfig.json 里<b>没有这个键</b>时
    /// （全新安装、或从更老的版本升上来）<c>ApplyLoaded</c> 一句都不会调，字段初始值就是最终值——
    /// 全仓的开关都是这个套路（模块字段的初值 = 注册表里的 def）。写成 false 就是"默认关"，
    /// 与用户第 2 条口径（默认开启）相反。</para></summary>
    static bool _enabled = true;

    /// <summary>本次导航里已经退出（进战斗/原生锁定/玩家转镜头）。<b>只有路线重算能清</b>
    /// （<see cref="OnRouteRecomputed"/>），这就是"解锁后不自动接回"那条口径的落点。</summary>
    static bool _paused;
    /// <summary>这次"退出"是不是因为进战斗（2026-10-26）：只有它可以脱战后自动恢复。</summary>
    static bool _pausedByCombat;

    /// <summary>「截断续航」的重规划正在跑（2026-10-26）：这期间 <see cref="OnRouteRecomputed"/>
    /// <b>不算恢复</b>——接不接回镜头由续航结束后那次 <see cref="NoteTruncationContinued"/> 一个人定，
    /// 否则又变回"每次续航都把镜头抢回来"。
    /// <para>只在 <see cref="NoteRouteTruncated"/> 与 <see cref="NoteTruncationContinued"/> 之间为真，
    /// 两头都会被清（导航收工/开关变动也清，防热重载后卡在"永不恢复"）。</para></summary>
    static bool _truncationPending;

    /// <summary><b>「锁怪（非原生锁定）之后，镜头先还给玩家，等 Tab 才接回」</b>（2026-10-27 用户口径）。
    ///
    /// <para><b>为什么要这道闸</b>：锁怪那条路上原来会「先自动把镜头转过去、再重试原生锁定」
    /// （<c>CameraTurnKeys.SeekTo</c>，275°/秒、最多 2 秒）。那一段已按用户口径整段撤掉
    /// （「非原生锁定的话都不准转镜头，给出规划路线就好」）；<b>但光撤它不够</b>——强行锁定会
    /// 立刻起导航，本类在装锁后 97~200 毫秒内就会自己接管镜头（实机日志 10:23:15.625 装锁 /
    /// 15.689 重算 / 15.722 接管）。所以装锁前先落这道闸：这一段导航里<b>任何</b>重算都不接回镜头
    /// ——启程那次、偏离重规划、<b>截断续航成功那次</b>都不算。</para>
    ///
    /// <para><b>唯一的出口是玩家按 Tab 重询路线</b>（<see cref="OnPlayerRequestedRepath"/>；
    /// 手柄左摇杆双击走同一条）。用户口径：「按 Tab 刷新、自动转视角把视角对准声呐，这算正常」。</para>
    ///
    /// <para><b>只管锁怪</b>：锁建筑/交互物走 <c>NavMenu.ToggleScannedBuilding/ToggleScannedInteract</c>，
    /// 压根不调 <see cref="NoteMonsterForcedLock"/>，那两条路一个字节不改。</para></summary>
    static bool _holdForTab;

    /// <summary>落闸之前 <see cref="_paused"/> 是什么样（装锁失败要原样还回去，别把别人的退出状态冲掉）。</summary>
    static bool _pausedBeforeHold;

    /// <summary>"锁怪待命期间这次重算不算恢复"只记一行日志（重算一段导航里可能来好几次）。</summary>
    static bool _holdLogged;

    /// <summary>落闸之后<b>紧接着的那一次</b>「开始导航」就是这次锁怪自己的起程，得放它过去；
    /// 之后的任何一次开始导航都说明玩家改主意了（换了锁建筑/交互物、菜单选了个剧情站…），
    /// 那一下就把「锁怪待命」结算掉——<b>不许影响别的导航</b>（用户口径：只管锁怪）。
    /// 见 <see cref="OnNavigationStarting"/>。</summary>
    static bool _holdAwaitsStart;

    /// <summary>上一拍真的在接管（日志状态用；"接管/退出"各记一次，不每拍刷）。</summary>
    static bool _engaged;

    /// <summary>这一整段导航已经念过「转视角暂停」没有（用户口径：同一段导航里只念一次，
    /// 战斗与原生锁定两个原因撞车、或反复进出战斗都不重复念）。导航收工/开关变动时才清。</summary>
    static bool _pauseSpoke;

    static long _prevMs;
    static float _prevYaw;
    /// <summary>上一拍有没有量过镜头偏航（退出后、刚接管时都为 false，避免拿"隔了很久的旧值"当基准）。</summary>
    static bool _prevYawSet;
    /// <summary>上一拍喂进去的角度（<b>×2.5 之后</b>，即预计屏幕上会转多少度）——闭环残差判"玩家在转"用。</summary>
    static float _fedDeg;
    static int _turnSuspect;
    static int _turnSign;
    static long _logMs;

    /// <summary>开关此刻是开是关（设置菜单/日志读它）。</summary>
    public static bool Enabled => _enabled;

    /// <summary>声呐开着没有——「自动转视角」能不能被打开的唯一前提（第 3、4 条）。
    /// 设置菜单拿它做否决（开着才播「需开启声呐导航」），模块自己不再另判一次。</summary>
    public static bool CanEnable => NavigationBeacon.IsEnabled;

    /// <summary>此刻值不值得让镜头泵跑一趟：开关开、本次导航没退出、声呐开着、正在导航、锚点新鲜。
    /// <para>这个判断只读几个 bool（外加信标一把短锁），<b>不拷页面清单</b>——镜头泵 33 拍/秒，
    /// 没导航的时候让它一眼就过（与"没按方向键就空转"那个省法是同一个道理）。</para></summary>
    public static bool Armed
        => _enabled && !_paused
           && NavigationBeacon.IsEnabled
           && RouteFollower.IsFollowing
           && NavigationBeacon.HasFreshAnchor(AnchorStaleMs);

    /// <summary>设置菜单开/关（<c>nav.autopath</c>）。返回 false = 这一下没开成（声呐没开）。
    /// <para>菜单那条路的"驳回话术"由注册表的否决钩子播（「需开启声呐导航」），这里只改状态+日志——
    /// 免得同一句话播两遍（<see cref="SettingsRegistry.SetBool"/> 被驳回时不再播"名称：关"）。</para></summary>
    public static bool SetEnabled(bool on)
    {
        if (on && !CanEnable)
        {
            _enabled = false;
            ClearRuntime();
            A11yLog.Info("[自动转视角] 打不开：声呐导航没开（声呐是前提，先开声呐）");
            return false;
        }
        _enabled = on;
        ClearRuntime();
        A11yLog.Info($"[自动转视角] 开关：{(on ? "开" : "关")}");
        return true;
    }

    /// <summary>启动时贴配置用（<b>不校验声呐</b>）：注册表先按条目顺序贴配置，
    /// 「自动转视角」排在「声呐导航」前面，此刻声呐还是默认值——在这里校验会把"两个都开着"的存档误关掉。
    /// 真正的把关放到 <see cref="SanitizeAfterLoad"/>（全部贴完之后跑一次）。</summary>
    public static void SetEnabledFromConfig(bool on)
    {
        _enabled = on;
        ClearRuntime();
        A11yLog.Info($"[自动转视角] 配置值：{(on ? "开" : "关")}");
    }

    /// <summary>贴完配置后的收尾（<see cref="SettingsRegistry.Init"/> 末尾调一次）：配置里开着、
    /// 但声呐是关的 → 本次维持关闭（第 3 条"声呐没开时它处于关的状态"）。
    /// <b>只改内存、不回落盘</b>：这里不是玩家的操作，写进 WkConfig.json 会把"临时关了声呐"
    /// 变成"永久关掉自动转视角"。</summary>
    public static void SanitizeAfterLoad()
    {
        if (!_enabled || CanEnable) return;
        _enabled = false;
        ClearRuntime();
        A11yLog.Info("[自动转视角] 配置里开着，但声呐导航没开 → 本次维持关闭（开声呐之后要手动再开它）");
    }

    /// <summary>声呐开关变了（<see cref="NavigationBeacon.SetEnabled"/> 调，菜单与 Alt+\ 两条路都经过）。
    /// 关掉 → 自动转视角跟着关（第 5 条：<b>要玩家再手动开一次</b>；同样只改内存不落盘）。</summary>
    public static void OnBeaconChanged(bool on)
    {
        if (on || !_enabled) return;
        _enabled = false;
        ClearRuntime();
        A11yLog.Info("[自动转视角] 声呐关了 → 自动转视角跟着关（要再开得手动开一次）");
    }

    /// <summary>路线重算成功（<c>RouteFollower.ComputeRoute</c> 每成功一次都调）：这是<b>唯一的恢复入口</b>
    /// ——新导航、刷新路线、偏离重规划、换乘下一段…全都算。
    /// 只有"确实退出过"那一次才播「转视角恢复」（同一段导航里连续刷新路线不重复念）。
    /// <para>战斗中还念「转视角恢复」没意义（下一拍立刻又退出去），所以那一下只记账不出声——
    /// 真的恢复了，接管的第一行日志会说话。</para>
    /// <para><b>「截断续航」是例外</b>（2026-10-26 用户口径）：续航自己的那次重算走
    /// <see cref="NoteRouteTruncated"/> 打的标记，这里直接不认，去留由续航结束后判。</para>
    /// <para><b>「锁怪待 Tab」也是例外</b>（2026-10-27 用户口径，见 <see cref="_holdForTab"/>）：
    /// 这一段导航里任何重算都不接回镜头，只有玩家按 Tab（<see cref="OnPlayerRequestedRepath"/>）才算。</para></summary>
    public static void OnRouteRecomputed(string mode)
    {
        // 锁怪待命：装锁那次重算、偏离重规划、换乘下一段…全都不许把镜头拿回来（用户口径：必须按 Tab）
        if (_holdForTab)
        {
            if (!_holdLogged)
            {
                _holdLogged = true;
                A11yLog.Info($"[自动转视角] 锁怪待命：这次重算（{mode}）不接回镜头，等你按 Tab 重询");
            }
            return;
        }
        if (_truncationPending) return;   // 截断续航的重算：等 NoteTruncationContinued 裁决
        Resume(mode);
    }

    /// <summary>截断续航开始（<c>RouteFollower</c> 在重规划<b>之前</b>调）：静默退场——不出声、
    /// 不念「转视角暂停」，镜头立刻还给玩家；紧接的那次重规划也不许把镜头拿回来。
    /// <para>为什么要先退：新路线的锚点跟老路线常常差几十度，跟着它转就是"走到截断处镜头连甩"，
    /// 而且玩家这时候往往正在自己掰镜头。</para></summary>
    public static void NoteRouteTruncated()
    {
        _truncationPending = true;
        if (!_enabled) return;
        Exit("路线截断续航（先不跟，等这次重规划的结果）", speak: false);
    }

    /// <summary>截断续航的重规划结束（<c>RouteFollower</c> 算完新终点离目标多远之后调）。
    /// <paramref name="progressed"/> = 新终点比旧终点往目标方向前进了 5 米以上（与续航计数
    /// <c>EndReplanProgressCm</c> 同一把尺子）；<paramref name="endGapM"/> 只给日志看。
    /// <para>成功 → 当场接回来接着转（用户口径「续航成功还是要及时转视角」）；
    /// 失败（没路 / 原地打转）→ 镜头继续留在玩家手里，等下一次续航再判。</para></summary>
    public static void NoteTruncationContinued(bool progressed, double endGapM)
    {
        _truncationPending = false;
        // 锁怪待命：续航成功也不接回（否则镜头会在玩家没按 Tab 的情况下被拿走）
        if (_holdForTab)
        {
            if (progressed)
                A11yLog.Info($"[自动转视角] 截断续航有进展（新终点距目标 {endGapM:F0}m），但这一段锁怪待命 → 镜头仍留给玩家");
            return;
        }
        if (!_enabled) return;
        if (!progressed)
        {
            A11yLog.Info($"[自动转视角] 截断续航没进展（终点仍离目标 {endGapM:F0}m）→ 镜头继续留给玩家");
            return;
        }
        A11yLog.Info($"[自动转视角] 截断续航有进展（新终点距目标 {endGapM:F0}m）→ 接回镜头");
        Resume("截断续航成功");
    }

    /// <summary>锁怪走了<b>非原生</b>那条路（强行锁定）<b>之前</b>调一次：镜头当场还给玩家，
    /// 这一段导航里谁也别想把它拿回去，等玩家按 Tab（见 <see cref="_holdForTab"/>）。
    /// <para><b>为什么要在装锁之前调</b>：装锁（<c>NavMenu.ForceLockEnemy</c>）会同步起导航、
    /// 触发一次路线重算，本类下一拍就会接管——抢在后面落闸就晚了（实机只隔 97 毫秒）。</para>
    /// <para>静默：不念「转视角暂停」（用户口径「不用加任何奇怪的播报」）。</para></summary>
    public static void NoteMonsterForcedLock()
    {
        _pausedBeforeHold = _paused;
        _holdForTab = true;
        _holdLogged = false;
        _holdAwaitsStart = true;   // 紧接的那一次「开始导航」是它自己的起程，放过去
        _paused = true;              // Armed 立刻变假：这一拍起不再写镜头
        _pausedByCombat = false;     // 不是"进战斗"退的，脱战自动恢复那条不许碰它
        _engaged = false;
        _prevYawSet = false;
        _fedDeg = 0f;
        _turnSuspect = 0;
        _pauseSpoke = true;          // 静默退场：别再把「转视角暂停」念出来
        A11yLog.Info("[自动转视角] 锁怪（非原生）→ 镜头先不动，等你按 Tab 重询再对准声呐");
    }

    /// <summary>锁槽没装上（这一下锁怪失败）：把 <see cref="NoteMonsterForcedLock"/> 那道闸撤掉，
    /// 免得把下一段导航的镜头也焊死。<b>装锁失败前不会起导航</b>（<c>ForceLockEnemy</c> 的两个守卫
    /// 都在起导航之前返回 false），所以这里只是把状态原样还回去。</summary>
    public static void ReleaseMonsterForcedLock()
    {
        if (!_holdForTab) return;
        _holdForTab = false;
        _holdLogged = false;
        _holdAwaitsStart = false;
        _paused = _pausedBeforeHold;
        _engaged = false;
        _prevYawSet = false;
        _fedDeg = 0f;
        _turnSuspect = 0;
        A11yLog.Info("[自动转视角] 锁怪没装上 → 撤掉「等 Tab」的闸（镜头状态原样还回）");
    }

    /// <summary><b>玩家主动重询路线</b>（Tab / 手柄左摇杆双击）——「锁怪待 Tab」唯一的出口。
    /// 由 <c>RouteFollower.RequestRepath</c> 调；剧情 CG 结束那种"静默自动重询"是内部直接置旗子，
    /// 不经过这里，所以不会把镜头偷偷拿回去。
    /// <para>用户口径：「按 Tab 刷新，自动转视角把视角对准声呐，这属于正常情况」。</para></summary>
    public static void OnPlayerRequestedRepath()
    {
        if (!_holdForTab) return;
        _holdForTab = false;
        _holdLogged = false;
        _holdAwaitsStart = false;
        A11yLog.Info("[自动转视角] 玩家按 Tab 重询 → 解除锁怪待命，镜头接回来跟信标");
        Resume("玩家重询路线");
    }

    /// <summary><b>任何一次「开始导航」都会先叫这一声</b>（<c>RouteFollower.StartFollowTo</c> 的第一行）。
    /// <para>「锁怪待命」只属于那一次锁怪带起来的那段导航：紧接着的第一次开始导航是它自己的起程，放过去；
    /// 之后再有人开始导航，就说明玩家换了目标（锁建筑 / 锁交互物 / 菜单选了个剧情站 / 宝箱概览导航…），
    /// 那一下必须把待命结算掉——<b>否则别的导航会被这段待命连累、镜头不跟信标</b>
    /// （用户口径：只管锁怪，锁建筑和交互物不受影响）。</para></summary>
    public static void OnNavigationStarting()
    {
        if (!_holdForTab) return;
        if (_holdAwaitsStart) { _holdAwaitsStart = false; return; }   // 就是落闸那次锁自己的起程
        _holdForTab = false;
        _holdLogged = false;
        A11yLog.Info("[自动转视角] 换成另一段导航（换目标/锁建筑/锁交互物/剧情站）→ 锁怪待命结束");
    }

    /// <summary>把镜头拿回来接着跟（<see cref="OnRouteRecomputed"/> 与续航成功共用的出口）。
    /// 没退出过就什么也不做——所以不会重复念「转视角恢复」。</summary>
    static void Resume(string why)
    {
        if (!_paused) return;
        _paused = false;
        _prevYawSet = false;   // 丢过镜头：下一拍只记账不喂（别拿隔了很久的旧偏航当基准）
        _turnSuspect = 0;
        A11yLog.Info($"[自动转视角] 恢复（{why}）");
        if (_enabled && NavigationBeacon.IsEnabled && !CombatGate.IsActive) Speak("转视角恢复");
    }

    /// <summary>导航结束（到达/失败/被解除）：把运行时状态清掉，不出声。
    /// 开关与"退出"标记都不动——下一次导航的第一次路线重算会把 <c>_paused</c> 清掉；
    /// 但"本段已念过转视角暂停"这个记账要清（下一段导航重新允许念一次）。</summary>
    public static void OnRouteStopped()
    {
        _engaged = false;
        _prevYawSet = false;
        _turnSuspect = 0;
        _pauseSpoke = false;
        _truncationPending = false;   // 续航半路被收工也不许卡在"永不恢复"
        _holdForTab = false;          // 这一段导航收工 → "锁怪待 Tab"跟着结算（下一段照旧）
        _holdLogged = false;
        _holdAwaitsStart = false;
    }

    /// <summary>玩家自己把镜头转走了（第 9 条）：立刻退出，<b>不出声</b>，等路线重算。
    /// 调用点：① 镜头泵发现他按了方向键；② 镜头泵的闭环残差判定；③ 按分号键视角回中。
    /// <c>how</c> 是给日志看的由头。</summary>
    public static void NotePlayerTurnedCamera(string how)
    {
        if (!_enabled || _paused) return;
        Exit($"玩家转镜头（{how}）", speak: false);
    }

    /// <summary>mod 启动/热重载时清运行时状态（不动开关：开关的值来自配置）。</summary>
    public static void ResetRuntime() => ClearRuntime();

    /// <summary>一拍的闭环（由 <see cref="CameraTurnKeys"/> 的 30ms 泵在<b>所有闸都过了之后</b>调用）。
    /// <returns>true = 这一拍镜头归它（调用方别再让方向键写镜头）；false = 它没东西可跟
    /// （没有锚点/锚点太旧），调用方接着走原来的方向键那条路。</returns>
    /// <para>每拍的顺序（计划 §4.4）：① 战斗/原生锁定 → 退出；② 取锚点，没有/过期 → 不管；
    /// ③ 算误差（瞄点 − 当前偏航）；④ 先判"玩家是不是在转"（残差）；⑤ 死区外按 275°/s 上限喂一段；
    /// ⑥ 5 秒一行状态日志。</para></summary>
    public static bool Step(APlayerController pc, AActor pawn)
    {
        try
        {
            long now = Clock.ElapsedMilliseconds;

            // ⓪ 2026-10-26：**因为"进战斗"退出的，脱战了要自己回来**。
            // 老口径是"退出后只等路线重算"——可实机出现过战斗闸门一直挂着（敌人缓存里一只
            // 已经消失的牛力士还在报交战），于是镜头永远不回来，翻设置里的开关也没用
            // （开关会清 _paused，但下一拍又被战斗闸门退掉）。
            // 现在闸门那边是靠游戏自己的"单位脱战/死亡/消失"通知落闸（CombatGate 里那段长注释），
            // 这里只要读一次字段：战斗一结束就把因战斗退出的那一次收回来。**没有周期核对**。
            if (_paused && _pausedByCombat && !CombatGate.IsActive)
            {
                _paused = false;
                _pausedByCombat = false;
                A11yLog.Info("[自动转视角] 恢复（脱战）");
                Speak("转视角恢复");
            }

            // ① 进战斗就退（第 6 条）：战斗中镜头要留给玩家看敌人，拽着它对信标是帮倒忙。
            //    2026-10-26：只读 CombatGate.IsActive 这个 volatile 字段（闸门由游戏事件维护），
            //    本类不做任何"定期核对"——事件驱动那套是 2026-10-12 特意退掉全场枚举换来的。
            if (CombatGate.IsActive) { Exit("进战斗", speak: true); return true; }

            // ① 原生锁定就退（第 12 条）：镜头已经被游戏拿走了，再写就是两股力打架；
            //    解锁之后也不接回（要等路线重算）——判据与「视角回中」同一个函数，一处口径。
            string? locked = CameraTurnKeys.NativeLockName(pawn);
            if (locked != null) { Exit($"原生锁定（{locked}）", speak: true); return true; }

            // ② 信标这一拍指哪儿（没有锚点 = 信标没在响，这一拍不写任何镜头输入）
            if (!NavigationBeacon.TryGetAnchor(out FVector anchor, out long ageMs, out bool narrow)) return false;
            if (ageMs > AnchorStaleMs) return false;

            var me = pawn.GetActorLocation();
            double dx = anchor.X - me.X, dy = anchor.Y - me.Y;
            double flat = Math.Sqrt(dx * dx + dy * dy);
            float yaw = YawOf(pc);

            // ③ 先把"玩家有没有自己转"判掉（用上一拍的账），再决定这一拍喂多少。
            //    位置在算误差之前：判"玩家在转"只看镜头转动量，与锚点无关。
            bool turned = CheckPlayerTurn(now, yaw);
            float dtMs = now - _prevMs;
            _prevYaw = yaw;
            _prevYawSet = true;
            _prevMs = now;
            if (turned) return true;

            if (flat < MinAnchorDistCm) { _fedDeg = 0f; return true; }   // 到跟前了：交给到达判定

            float bearing = (float)(Math.Atan2(dy, dx) * 180.0 / Math.PI);
            float err = Wrap180(bearing - yaw);

            if (!_engaged)
            {
                _engaged = true;
                _logMs = now;
                A11yLog.Info($"[自动转视角] 接管：跟信标｜锚点距 {flat / 100f:F0}m，误差 {err:F0}°"
                             + $"（{(narrow ? "窄桥中线" : "路线点")}）");
            }

            // ⑤ 死区：够了就别动（闭环在边上抖起来比不转更难受）
            if (Math.Abs(err) <= DeadzoneDeg)
            {
                _fedDeg = 0f;
                LogTick(now, err, 0f, flat, narrow);
                return true;
            }

            if (dtMs <= 0f || dtMs > MaxStepMs)   // 第一拍/卡顿后的那一拍：只记账不喂（避免一次跳半圈）
            {
                _fedDeg = 0f;
                LogTick(now, err, 0f, flat, narrow);
                return true;
            }

            float dtSec = dtMs / 1000f;
            float capDeg = CameraTurnKeys.AutoSpeedDegPerSec * dtSec;         // 与方向键同速（275°/s）
            float stepDeg = Math.Min(Math.Abs(err) * Gain, capDeg);
            if (stepDeg < 0.05f) { _fedDeg = 0f; LogTick(now, err, 0f, flat, narrow); return true; }

            // 引擎给 AddYawInput 再乘 2.5（见 CameraTurnKeys 类注释），所以喂"角度 ÷ 2.5"。
            // 偏航正 = 往右转，与方向键那条路同一个口径。
            pc.AddYawInput(Math.Sign(err) * stepDeg / CameraTurnKeys.EngineInputScale);
            _fedDeg = Math.Sign(err) * stepDeg;
            LogTick(now, err, _fedDeg, flat, narrow);
            return true;
        }
        catch (Exception ex)
        {
            Exit($"异常：{ex.Message}", speak: false);
            return true;
        }
    }

    /// <summary>闭环残差判"玩家自己在转镜头"（算法与取舍见类注释最后一段）。
    /// 返回 true = 这一拍已经判定玩家在转、并且已经退出。</summary>
    static bool CheckPlayerTurn(long now, float yawNow)
    {
        if (!_prevYawSet) { _turnSuspect = 0; return false; }
        if (now - _prevMs > MaxStepMs) { _turnSuspect = 0; return false; }   // 卡顿/刚接管：这一拍不作数

        float observed = Wrap180(yawNow - _prevYaw);
        float extra = observed - _fedDeg;
        if (Math.Abs(extra) <= PlayerTurnDeg) { _turnSuspect = 0; return false; }

        int sign = Math.Sign(extra);
        if (sign == _turnSign) _turnSuspect++;
        else { _turnSign = sign; _turnSuspect = 1; }
        if (_turnSuspect < PlayerTurnTicks) return false;

        Exit($"玩家转镜头（多转了 {extra:F0}°，连 {_turnSuspect} 拍同向，应是鼠标/右摇杆）", speak: false);
        return true;
    }

    /// <summary>退出接管（第 6、9、12 条）：标记 + 一行日志；<c>speak</c> 为真时播「转视角暂停」
    /// （战斗与原生锁定两条路要出声，玩家转镜头不出声；同一段导航里只念一次）。
    /// <para>"退出"不等于"关开关"：开关还是开着的，只是这段导航不再抢镜头，
    /// 下一次路线重算（<see cref="OnRouteRecomputed"/>）自动回来。</para></summary>
    static void Exit(string reason, bool speak)
    {
        _paused = true;
        _pausedByCombat = reason == "进战斗";   // 只有这一种"退出"脱战后能自己回来（2026-10-26）
        _engaged = false;
        _prevYawSet = false;
        _fedDeg = 0f;
        _turnSuspect = 0;
        A11yLog.Info($"[自动转视角] 退出（{reason}）");
        if (!speak || _pauseSpoke) return;
        _pauseSpoke = true;
        Speak("转视角暂停");
    }

    /// <summary>5 秒一行状态日志：误差、这一拍喂了多少、锚点多远、是不是窄桥。
    /// 实机调参（转速/死区/增益）只能靠它——"叮"在正前方没有，听比看粗得多。</summary>
    static void LogTick(long now, float err, float fedDeg, double flat, bool narrow)
    {
        if (now - _logMs < LogMs) return;
        _logMs = now;
        A11yLog.Info($"[自动转视角] 接管中：误差={err:F0}° 喂入={fedDeg:F1}° 锚点距={flat / 100f:F0}m"
                     + $"{(narrow ? " 窄桥" : "")}");
    }

    /// <summary>把运行时状态归零（不播报、不打印；退出/重开/重载都走它）。</summary>
    static void ClearRuntime()
    {
        _paused = false;
        _pausedByCombat = false;
        _engaged = false;
        _prevYawSet = false;
        _fedDeg = 0f;
        _turnSuspect = 0;
        _prevMs = 0L;
        _pauseSpoke = false;   // 开关动过/重载过 = 新的一段，允许再念一次「转视角暂停」
        _truncationPending = false;
        _holdForTab = false;   // 2026-10-27：锁怪待命也跟着清（热重载/关开关后不卡在"永不恢复"）
        _holdLogged = false;
        _holdAwaitsStart = false;
    }

    static void Speak(string text)
    {
        try { A11yTolk.Speak(text, interrupt: false); }
        catch (Exception ex) { A11yLog.Warning($"[自动转视角] 播报异常: {ex.Message}"); }
    }

    static float YawOf(APlayerController pc)
    {
        try { return pc.GetControlRotation().Yaw; } catch { return 0f; }
    }

    /// <summary>折到 (-180,180]（与 CameraTurnKeys 那份同口径；两处各自私有一份，免得为一个 3 行函数开接口）。</summary>
    static float Wrap180(float deg)
    {
        deg %= 360f;
        if (deg > 180f) deg -= 360f;
        if (deg <= -180f) deg += 360f;
        return deg;
    }
}
