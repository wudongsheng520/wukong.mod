using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.BM;
using WkAccess.BM.Locale;
using WkAccess.BM.Navigation;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod;

/// <summary>
/// 键盘方向键 = 转镜头（2026-10-04 用户需求，来源见下）。
///
/// <para><b>由来</b>：用户要求把参考包里「键盘方案」的"用方向键模拟镜头转动"接进本 mod。
/// 参考包（<c>E:\mod\黑神话悟空模组，增加修改器，全量接入更准确地图数据最终版</c>）里的
/// 旧 WkAccess.dll 确实带一段 <c>VirtualGamepadBridge</c>：靠外部 <c>VPad\虚拟手柄.exe</c>
/// + ViGEmBus 虚拟手柄驱动把方向键映射成右摇杆，从而转镜头。但那套东西**在这台机器上已经不存在**：
/// 包里没内嵌那份 payload（资源数 0，是段死代码）、磁盘上也没有 虚拟手柄.exe / xbox.ini /
/// ViGEmClient.dll。所以这里不照抄那条外部工具的路线，改成**在进程内直接调游戏自己的镜头输入接口**
/// —— <c>APlayerController.AddYawInput / AddPitchInput</c>（鼠标与右摇杆走的就是这两个函数），
/// 效果一样是"模拟镜头转动"，但不依赖任何外部 exe / 驱动，跟着 mod 一起热加载。</para>
///
/// <para><b>键位</b>：← → 左右转（偏航），↑ ↓ 抬头低头（俯仰）。按住连续转，松手就停，
/// 每 30ms 一拍 ≈ 33 拍/秒（点一下 ≈ 8 度：引擎还要再乘 2.5，见下面两个常数）。游戏本体的键盘方案里方向键
/// **没有**任何绑定（用户 2026-09-21 实机确认），所以这一个键不会从游戏手里抢走什么；
/// ← → ↑ 在 mod 里也只有"门开着"的时候有活（菜单翻项/传送确认选边），门都会被下面的守卫挡住。</para>
///
/// <para><b>守卫（用户 2026-10-04 原话："只能在游戏的战斗主界面中生效……不要在浏览菜单
/// 或者跳焦点的时候触发了"）</b>——下面每一条都是"有一丝不该转的迹象就不转"：
/// <list type="number">
/// <item>开关关着（F3 →「界面显示」→「方向键转镜头」，默认开）；</item>
/// <item>非游戏内（主菜单/加载）；</item>
/// <item><b>游戏不在"游戏输入态"</b>（<c>Enhanced Input</c> 的 <c>InputModeTracker.InputMode != GameOnly</c>）
/// —— 这条抄的是游戏自己的判据（<c>GSUIPage</c> 里判断"界面在吃输入"用的同一句），
/// <c>UIOnly</c>/<c>UIAndGame</c> 就是"界面正在吃方向键"（浏览菜单、走焦点）。读不到这个值时不拿它当判据；</item>
/// <item><b>战斗主界面（<see cref="EnPageID.BattleMainCon"/>）不在台上</b> —— 这是"只能在战斗主界面生效"那一句的字面落点；</item>
/// <item><b>输入型页面开着</b>（背包/设置/修行/商店/土地庙/铸造/结算/影神图…）
/// —— 直接用 mod 那份用了两个月的清单 <see cref="EnvironmentScanSpeaker.IsInputPageBlocked"/>，
/// 不另起一份：方向键在那些页面里归游戏走焦点，"浏览菜单"就是被这一条挡住的；</item>
/// <item><b>另外几页也一并不转</b>（<see cref="ExtraMenuPages"/>）：确认框/三选一/GM 确认、
/// 着色器编译确认、拍照模式、QTE、大地图 —— 这些页上方向键另有正经用处。
/// **演出与流程页（剧情/跌落/死亡/章节影片/演出播放器/片尾）刻意不在这里**：它们真吃输入时
/// 游戏自己的 <c>InputMode</c> 会变成 <c>UIOnly</c>（背包实测值），CG 另有 <see cref="CgSpeaker.IsInCg"/>；
/// 而它们**能常驻可见列表**——2026-10-04 首测被动画遮挡(49)、二测被剧情(3) 各焊死一次闸，
/// 详见 <see cref="ExtraMenuPages"/> 的注释；</item>
/// <item><b>自愈阀门</b>：万一还有没见过的常驻页挡着，累计挡满 <see cref="PageGiveUpMs"/> 就自动
/// 弃用那一页（见 <see cref="NoteBlockedPage"/>），不必再等一轮实机改代码；</item>
/// <item>mod 自己的门开着（设置菜单/复查门/属性菜单/剧情菜单·传送确认框）——这些不是游戏页面，上面两条挡不住；</item>
/// <item>剧情 CG 中（<see cref="CgSpeaker.IsInCg"/>）；</item>
/// <item>游戏窗口不在前台（跟 <see cref="MouseHoldKeys"/> 同款，免得在别人窗口里乱转镜头）。</item>
/// </list>
/// 闸关掉时不留任何状态：不像鼠标键那样需要"补松开"，镜头输入本来就是每拍现加的。</para>
///
/// <para><b>注入方式只有一条路</b>：<c>APlayerController.AddYawInput / AddPitchInput</c>
/// （UE 的正路：写 <c>RotationInput</c>，由 <c>APlayerController::UpdateRotation</c> 每帧吃进去，
/// 鼠标与右摇杆走的就是这条路）。2026-10-04 二测实机确认它认账（按住时日志里偏航度数跟着走）。
/// 原先这里还挂过一套"探针 + 自动切 <c>SetControlRotation</c> 兜底"，**同日用户要求去掉**——
/// 主路既然实测生效，那套探针就是多余的机关。判断"还灵不灵"回到日志本身：
/// 按住方向键时 `已转 X 秒：偏航 A° → B°` 那几行度数在动就是好的，一直不动才需要再想办法
/// （那时再上 <c>SetControlRotation</c>，<see cref="TeleportHelper"/> 已实机验证过它能把镜头转过去）。</para>
///
/// <para><b>灵敏度是 mod 写死的，与游戏设置里那条"视角灵敏度"无关（2026-10-04 用户问）</b>：
/// 游戏那条灵敏度调的是**鼠标/右摇杆轴值的大小**，作用点在玩家输入映射那一层（轴值 × 灵敏度），
/// 而我们是**从 <c>RotationInput</c> 那一层往里灌角度**，已经在它下游了——灵敏度、上下反转
/// 这些开关都碰不到我们。我们这一路只有引擎给 <c>AddYawInput/AddPitchInput</c> 乘的那一遍
/// 遗留缩放（偏航 <c>InputYawScale = 2.5</c>／俯仰 <c>InputPitchScale = -2.5</c>，实测坐实），所以：
/// 实际角速度 = <see cref="YawDegPerSec"/>/<see cref="PitchDegPerSec"/> × 2.5，两个常数就是唯一的调速旋钮。
/// 想让游戏那条灵敏度也管到键盘，得另外去读它的设置值再乘进来（用户要的话再加）。</para>
/// </summary>
internal static class CameraTurnKeys
{
    const int VK_LEFT = 0x25;
    const int VK_UP = 0x26;
    const int VK_RIGHT = 0x27;
    const int VK_DOWN = 0x28;

    /// <summary>轮询周期：30ms ≈ 33 步/秒。再密也只是把同一段位移切得更碎（镜头本身按帧平滑）。</summary>
    const int PollMs = 30;

    /// <summary>左右转的快慢：<b>这是喂给引擎的输入值</b>，不是屏幕上的角速度——引擎自己还会乘一遍
    /// 遗留缩放 <c>InputYawScale = 2.5</c>，所以实际约 110 × 2.5 ≈ 275°/s
    /// （2026-10-04 二测日志实测：0.5 秒走 119°、0.4 秒走 110°）。想改快慢就改这个数。</summary>
    const float YawDegPerSec = 110f;

    /// <summary>抬头低头快慢：同上，是引擎输入值（实际约 65 × 2.5 ≈ 162°/s）。
    /// 注意引擎的俯仰遗留缩放是**负**的（<c>InputPitchScale = -2.5</c>），
    /// 所以下面 <c>AddPitchInput</c> 的符号要**反着写**（写负值才是抬头，2026-10-04 三测修正）。</summary>
    const float PitchDegPerSec = 65f;

    /// <summary>单拍最多算多少毫秒的位移：游戏线程卡一下（加载/GC）不许一次跳半圈。</summary>
    const float MaxStepMs = 150f;

    /// <summary>转着的时候每多少毫秒对一次账（偏航真的在动吗）。</summary>
    const long BurstLogMs = 500;

    /// <summary>闸挡住的日志节流（按着键一直挡着时别刷屏）。</summary>
    const long BlockedLogMs = 2000;

    /// <summary>自愈阀门：某一页累计挡住方向键转镜头这么久 → 判定它是常驻显示页误挡，
    /// 本次运行不再拿它当闸。<b>为什么敢这么判</b>：真弹窗（确认框那类）不会有人按着方向键较劲 5 秒，
    /// 而常驻页会把闸一直焊死——2026-10-04 首测被「动画遮挡(49)」、二测被「剧情(3)」各焊死一次，
    /// 代价都是"整个功能不存在"。有了这道阀门，再遇到没见过的常驻页最多挡 5 秒就自己让开，
    /// 不用再等一轮实机改代码。</summary>
    const long PageGiveUpMs = 5000;

    /// <summary>总开关（F3 →「界面显示」→「方向键转镜头」；默认开，2026-10-04）。
    /// 只读 + 私有 setter：唯一入口是 <see cref="SetEnabled"/>（同 <c>KeyFocusReclaim.TwinEnabled</c> 的写法）。
    /// 关掉 = 方向键立刻恢复"游戏里什么也不做"，与加这个功能之前完全一致。</summary>
    public static bool Enabled { get; private set; } = true;

    /// <summary>开关切换（设置菜单走这里）。</summary>
    public static void SetEnabled(bool on)
    {
        Enabled = on;
        A11yLog.Info($"[镜头键] 方向键转镜头：{(on ? "开" : "关")}");
    }

    /// <summary>mod 那份"输入型页面"清单（<see cref="EnvironmentScanSpeaker.IsInputPageBlocked"/>，两个月实机养出来的）
    /// 之外的、也一律不转的页面。**只放两类**：①方向键在那页里真要用来选东西的弹窗（确认框那类）；
    /// ②玩家自己进、自己退的模式页（拍照、大地图、QTE）。语法上多写一页很容易，但**多写一页的代价
    /// 不是"多挡一下"，而是"这个功能整个不存在"**——见下面两条实机实录。
    ///
    /// <para><b>2026-10-04 首测：被「动画遮挡(49)」全灭。</b>这份清单原先还列着掉落主界面(16)、
    /// 获得展示(42)、动画遮挡(49)。日志一行行全是「台上有不该转镜头的页面：动画遮挡(ID=49)」——
    /// 它们是<b>常驻显示页，恒在可见列表里</b>（<c>PopupSpeaker</c> 2026-08-12 就记过：
    /// <c>_residentPages = MDropMain/Award</c>；<c>AnimShowBlock</c> 是"激活后长时间留在显示列表
    /// 且树内无文本"的掉落/获得动画容器），闸恒关 = 功能等于不存在。</para>
    ///
    /// <para><b>2026-10-04 二测：被「剧情(3)」全灭。</b>去掉那三页后进游戏第一次按方向键就转起来了，
    /// 但**开一次背包再回战斗界面就又不动了**：日志是
    /// 「台上有不该转镜头的页面：剧情(ID=3)｜台上：[交互提示(6),剧情(3),血条列表(5),战斗主界面(2),Name(11)]」
    /// —— 剧情(3) 也是<b>激活后常驻可见列表</b>的页（正常走路时它就在台上，游戏自己都没把它当输入页，
    /// 所以它不在 <c>BlockingPages</c> 里）。剧情/跌落/死亡/章节影片/演出播放器/片尾这一串
    /// <b>演出与流程页从清单里全部删掉</b>：它们真吃输入时游戏自己的 <c>InputMode</c> 会变成
    /// <c>UIOnly</c>（背包实测就是这个值，见下），CG 另有 <see cref="CgSpeaker.IsInCg"/> 兜着，
    /// 而它们一旦常驻，留在这里就是功能的全灭开关。</para>
    ///
    /// <para>另外加了自愈阀门 <see cref="NoteBlockedPage"/>：万一还有没见过的常驻页，
    /// 最多挡 5 秒就自动弃用该页，不必再等一轮实机改代码。</para>
    ///
    /// <para>为什么用"黑名单 + 游戏自己的输入态"而不是"台上只许有 HUD"的白名单：白名单漏掉一个常驻 HUD
    /// （名字条、提示条那类）同样是**整个功能在游戏里失效**，而黑名单漏掉一个弹窗，最坏也只是
    /// 在那一页里多转两下镜头（mod 吃不掉方向键，菜单操作本身不受影响）——两者代价不对称。</para></summary>
    static readonly HashSet<int> ExtraMenuPages = new()
    {
        (int)EnPageID.Confirm,                 // 27 确认弹窗（方向键选按钮）
        (int)EnPageID.ConfirmThree,            // 28 三选一
        (int)EnPageID.GMConfirm,               // 97 GM 确认
        (int)EnPageID.ShaderCompilingConfirm,  // 86 着色器编译确认
        (int)EnPageID.TakePhoto,               // 68 拍照模式（方向键归拍照相机）
        (int)EnPageID.QTEInteract,             // 70 QTE 按键提示
        (int)EnPageID.Map,                     // 87 大地图
        // 已删（都是"能常驻可见列表"的演出/流程页，或已在 BlockingPages 里）：
        //   Story(3) 剧情对话、FallDying(8) 跌落、Death(9) 死亡（BlockingPages 已有）、
        //   ChapterMovie(54) 章节影片、SeqMediaPlayer(58) 演出播放器、EndCredits(71) 片尾。
    };

    static volatile Thread? _thread;
    static volatile bool _running;
    /// <summary>这一轮"手还按着、已经转过"（轮询线程据此决定松手后要不要再跑一趟游戏线程收尾）。</summary>
    static volatile bool _burst;
    static int _pid;

    static readonly Stopwatch Clock = Stopwatch.StartNew();
    static long _lastApplyMs;      // 上一拍加位移的时刻（只在游戏线程读写）
    static long _burstStartMs;     // 本轮起手时刻
    static long _lastLogMs;        // 上一行对账日志的时刻
    static float _burstYaw0;       // 本轮起手时的偏航（对账基准）
    static long _blockedLogMs;     // 上一行"被闸挡住"日志的时刻
    static bool _noControllerWarned;

    /// <summary>本轮起手时的俯仰（收尾对账日志用）。</summary>
    static float _burstPitch0;

    /// <summary>额外页面各自累计挡了多少毫秒（自愈阀门的用量表，见 <see cref="PageGiveUpMs"/>）。</summary>
    static readonly Dictionary<int, long> _blockedPageMs = new();
    /// <summary>已被阀门判定为"常驻页误挡"、本次运行不再当闸的页面（<see cref="Start"/> 时清空）。</summary>
    static readonly HashSet<int> _autoUnblocked = new();

    public static void Start()
    {
        if (_running) return;
        _running = true;
        _burst = false;
        _noControllerWarned = false;
        _blockedPageMs.Clear();
        _autoUnblocked.Clear();
        try { _pid = Process.GetCurrentProcess().Id; } catch { _pid = 0; }
        _thread = new Thread(Loop) { IsBackground = true, Name = "CameraTurnKeys" };
        _thread.Start();
        A11yLog.Info("[镜头键] ✅ 启动（游戏内战斗主界面：← → 左右转镜头，↑ ↓ 抬头低头，按住连续转）");
    }

    public static void Stop()
    {
        _running = false;
        _thread = null;
        _burst = false;   // 镜头输入是每拍现加的，停轮询即可，不需要"补松开"
    }

    static void Loop()
    {
        var me = Thread.CurrentThread;
        while (_running && ReferenceEquals(me, _thread))
        {
            try
            {
                // 没按键、也没有没结账的一轮 → 这一拍什么都不做：
                // 过闸要拷一份可见页面快照（GameState.VisiblePages 内部 ToArray + 锁），
                // 30ms 空转会把游戏线程的页面锁白抢 33 次/秒（同 MouseHoldKeys 的省法）。
                if (AnyArrowDown() || _burst)
                {
                    try { FThreading.RunOnGameThread(Tick); } catch { }
                }
            }
            catch (Exception ex)
            {
                A11yLog.Warning($"[镜头键] 轮询异常: {ex.Message}");
            }
            Thread.Sleep(PollMs);
        }
    }

    /// <summary>游戏线程上的每一拍：读键 → 过闸 → 往玩家控制器里加一段转动输入。
    /// 键是**在游戏线程上重读一遍**的：从轮询线程排队过来可能已经过了几十毫秒，
    /// 拿旧状态去转会在松手后多转一点点。</summary>
    static void Tick()
    {
        try
        {
            bool left = KeyDown(VK_LEFT), right = KeyDown(VK_RIGHT);
            bool up = KeyDown(VK_UP), down = KeyDown(VK_DOWN);

            if (!left && !right && !up && !down) { EndBurst(); return; }   // 松手：结账

            if (!Allowed(out string why))
            {
                EndBurst();
                long nowBlocked = Clock.ElapsedMilliseconds;
                if (nowBlocked - _blockedLogMs >= BlockedLogMs)
                {
                    _blockedLogMs = nowBlocked;
                    A11yLog.Info($"[镜头键] 方向键按着但这一拍不转：{why}"
                                 + $"｜台上：[{PageList(GameState.VisiblePages)}]");
                }
                return;
            }

            var pc = WkUtils.GetPlayerController() as APlayerController;
            if (pc == null)
            {
                EndBurst();
                if (!_noControllerWarned)
                {
                    _noControllerWarned = true;
                    A11yLog.Warning("[镜头键] 拿不到玩家控制器（APlayerController），这一轮不转");
                }
                return;
            }
            _noControllerWarned = false;

            long nowMs = Clock.ElapsedMilliseconds;
            if (!_burst)
            {
                _burst = true;
                _burstStartMs = nowMs;
                _lastLogMs = nowMs;
                _lastApplyMs = nowMs;          // 起手这拍 dt=0：不许把"上一轮结束到现在"的空白算进来
                _burstYaw0 = YawOf(pc);
                _burstPitch0 = PitchOf(pc);
                A11yLog.Info($"[镜头键] 开始转镜头（{KeyText(left, right, up, down)}）基准偏航={_burstYaw0:F1}°"
                             + $"｜台上：[{PageList(GameState.VisiblePages)}]");
            }

            float dtMs = nowMs - _lastApplyMs;
            _lastApplyMs = nowMs;
            if (dtMs < 0f) dtMs = 0f;
            if (dtMs > MaxStepMs) dtMs = MaxStepMs;
            float k = dtMs / 1000f;

            // 正负号：偏航正 = 往右转（UE 口径）。俯仰**反着写**：引擎的 InputPitchScale = -2.5
            // 会把符号翻过来，所以"按 ↑ 抬头"要写成 AddPitchInput(-…)（2026-10-04 三测修正）。
            if (left) pc.AddYawInput(-YawDegPerSec * k);
            if (right) pc.AddYawInput(YawDegPerSec * k);
            if (up) pc.AddPitchInput(-PitchDegPerSec * k);   // 引擎乘 -2.5 之后 = 抬头
            if (down) pc.AddPitchInput(PitchDegPerSec * k);  // 引擎乘 -2.5 之后 = 低头

            if (nowMs - _lastLogMs >= BurstLogMs)
            {
                _lastLogMs = nowMs;
                float yawNow = YawOf(pc);
                A11yLog.Info($"[镜头键] 已转 {(nowMs - _burstStartMs) / 1000f:F1} 秒："
                             + $"偏航 {Wrap180(_burstYaw0):F1}° → {Wrap180(yawNow):F1}°（{AngleDiff(yawNow, _burstYaw0):F1}°）");
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[镜头键] 转镜头异常: {ex.Message}");
        }
    }

    /// <summary>一轮收尾（松手，或中途被闸拦下）：把这一轮"到底转了多少度"记一行。
    /// 这一行是**实机排查的判据**：度数在动 = 注入生效；一直是 0 = 得往
    /// "镜头被演出/锁定接管"或"引擎不吃 AddYawInput"那边查。</summary>
    static void EndBurst()
    {
        if (!_burst) return;
        _burst = false;
        try
        {
            var pc = WkUtils.GetPlayerController() as APlayerController;
            if (pc == null) return;
            float sec = (Clock.ElapsedMilliseconds - _burstStartMs) / 1000f;
            float yawNow = YawOf(pc);
            float pitchNow = PitchOf(pc);
            A11yLog.Info($"[镜头键] 本轮结束：转 {sec:F1} 秒，"
                         + $"偏航 {Wrap180(_burstYaw0):F1}° → {Wrap180(yawNow):F1}°（{AngleDiff(yawNow, _burstYaw0):F1}°）、"
                         + $"俯仰 {Wrap180(_burstPitch0):F1}° → {Wrap180(pitchNow):F1}°（{Wrap180(pitchNow - _burstPitch0):F1}°）");
        }
        catch (Exception ex)
        {
            A11yLog.Debug($"[镜头键] 收尾对账失败: {ex.Message}");
        }
    }

    /// <summary>额外页面挡住一拍时的记账（<b>自愈阀门</b>）：同一页累计挡住
    /// <see cref="PageGiveUpMs"/> 毫秒就判定"这不是弹窗，是常驻显示页"，本次运行不再拿它当闸
    /// （只在那一页上失效，别的页照挡）。返回 true = 刚弃用这一页（调用方这一拍就放行）；
    /// 返回 false = 还没攒够，继续挡。</summary>
    static bool NoteBlockedPage(int pageId)
    {
        long acc;
        _blockedPageMs.TryGetValue(pageId, out acc);
        acc += PollMs;                       // 轮询只在按着键时走这一拍，按一拍 30ms 记
        _blockedPageMs[pageId] = acc;
        if (acc < PageGiveUpMs) return false;
        _autoUnblocked.Add(pageId);
        A11yLog.Warning($"[镜头键] {PageName(pageId)}(ID={pageId}) 累计挡住方向键 {acc / 1000.0:F0} 秒"
                        + " → 判定为常驻显示页误挡：本次运行不再拿它当闸（热重载或重启后重新试）");
        return true;
    }

    /// <summary>两个偏航角之间的最短夹角（处理 179° ↔ -179° 那种绕圈）。</summary>
    static float AngleDiff(float a, float b) => Wrap180(a - b);

    /// <summary>把角度折到 (-180,180]，只为日志好读（引擎的偏航/俯仰读数会绕圈，
    /// 二测日志里那个"俯仰 45.0° → 340.0°"就是绕圈读数，不是真转了一圈）。</summary>
    static float Wrap180(float deg)
    {
        deg %= 360f;
        if (deg > 180f) deg -= 360f;
        if (deg <= -180f) deg += 360f;
        return deg;
    }

    /// <summary>此刻能不能转（闸表见类注释，顺序与那里一一对应）。
    /// <paramref name="why"/> 是给日志用的中文理由。</summary>
    static bool Allowed(out string why)
    {
        why = "";
        if (!Enabled) { why = "开关关着"; return false; }
        if (!GameState.IsInGame) { why = "非游戏内（主菜单/加载）"; return false; }

        // 游戏自己的"输入态"判据（同 KeyFocusReclaim.IsUiInputMode 抄的那一句 GSUIPage.cs:199）：
        // GameOnly = 游戏在吃输入；UIOnly / UIAndGame = 界面在吃输入（菜单/背包/走焦点）。
        // 读不到（还没初始化/取不到上下文）→ 不拿它当判据，交给下面几道闸。
        var mode = CurrentInputMode();
        if (mode.HasValue && mode.Value != EGSInputMode.GameOnly)
        {
            why = $"界面在吃输入（InputMode={mode.Value}）";
            return false;
        }

        // 战斗主界面在不在台上：优先用 mod 自己那本账（事件 + 3 秒轮询维护的可见页面），
        // 查不到再问游戏一次（热重载后 HUD 页可能没走过激活事件，只靠账本会误判"不在台上"）。
        if (!GameState.IsPageOpen((int)EnPageID.BattleMainCon) && !BattleMainShowing())
        {
            why = "战斗主界面不在台上";
            return false;
        }

        // 输入型页面（背包/设置/修行/商店/土地庙…）：用 mod 自己那份用了两个月的清单，
        // 不另起一份——方向键在那些页里归游戏走焦点，这正是用户说的"浏览菜单/跳焦点时别触发"。
        if (EnvironmentScanSpeaker.IsInputPageBlocked())
        {
            why = "输入型页面开着（背包/设置/修行/商店/土地庙那类）";
            return false;
        }

        // 另外几页也一并不转（确认框/大地图/拍照/QTE…，见 ExtraMenuPages）
        foreach (var p in GameState.VisiblePages)
        {
            if (!ExtraMenuPages.Contains(p)) continue;
            if (_autoUnblocked.Contains(p)) continue;   // 阀门已弃用这一页：本次运行不再当闸
            if (NoteBlockedPage(p)) continue;           // 刚攒够：判定常驻页误挡，这一拍起放行
            why = $"台上有不该转镜头的页面：{PageName(p)}(ID={p})";
            return false;
        }

        if (SettingsMenu.IsOpen || ReviewMode.IsOpen || PlayerAttrMenu.IsOpen)
        {
            why = "mod 自己的门开着（设置菜单/复查/属性菜单）";
            return false;
        }
        if (NavMenu.CurrentMode != NavMenu.Mode.Idle)
        {
            why = "剧情菜单或传送确认框开着";
            return false;
        }
        if (CgSpeaker.IsInCg) { why = "剧情 CG 中"; return false; }
        if (!GameForeground()) { why = "游戏窗口不在前台"; return false; }
        return true;
    }

    /// <summary>问游戏一次"战斗主界面这一页现在显示着吗"（mod 账本查不到时的兜底）。</summary>
    static bool BattleMainShowing()
    {
        try
        {
            var pageOp = GSG.GSPageOP;
            if (pageOp == null) return false;
            return pageOp.PageGraphRawIsUiPageShowIng((int)EnPageID.BattleMainCon);
        }
        catch { return false; }
    }

    /// <summary>游戏此刻的输入态（Enhanced Input 的 <c>InputModeTracker.InputMode</c>）。
    /// 取不到返回 null —— 调用方按"读不到就不拿它当判据"处理（与 <c>KeyFocusReclaim.IsUiInputMode</c>
    /// 的取舍一致：那边读不到也返回 false，即"不算界面输入态"）。</summary>
    static EGSInputMode? CurrentInputMode()
    {
        try
        {
            var ctx = GSG.Context;
            if (ctx == null) return null;
            return BGW_EnhancedInputMgrV2.Get(ctx)?.InputModeTracker?.InputMode;
        }
        catch { return null; }
    }

    /// <summary>游戏窗口（UnrealWindow，属于本进程）是不是前台窗口。</summary>
    static bool GameForeground()
    {
        try
        {
            var h = GetForegroundWindow();
            if (h == IntPtr.Zero) return false;
            GetWindowThreadProcessId(h, out uint pid);
            return _pid != 0 && pid == (uint)_pid;
        }
        catch { return false; }
    }

    static bool AnyArrowDown()
        => KeyDown(VK_LEFT) || KeyDown(VK_RIGHT) || KeyDown(VK_UP) || KeyDown(VK_DOWN);

    static bool KeyDown(int vk)
    {
        try { return (GetAsyncKeyState(vk) & 0x8000) != 0; }
        catch { return false; }
    }

    static float YawOf(APlayerController pc)
    {
        try { return pc.GetControlRotation().Yaw; } catch { return 0f; }
    }

    static float PitchOf(APlayerController pc)
    {
        try { return pc.GetControlRotation().Pitch; } catch { return 0f; }
    }

    static string KeyText(bool left, bool right, bool up, bool down)
    {
        var parts = new List<string>(4);
        if (left) parts.Add("←");
        if (right) parts.Add("→");
        if (up) parts.Add("↑");
        if (down) parts.Add("↓");
        return string.Join("+", parts);
    }

    /// <summary>页面中文名（<see cref="EnumLocale.Page"/> 没收录的会退化成英文枚举名，够排查用）。</summary>
    static string PageName(int id)
    {
        try { return EnumLocale.Page((EnPageID)id); } catch { return "?"; }
    }

    /// <summary>可见页面清单（日志用，最多列 6 个；"哪一页挡的"从这一行就能看出来）。</summary>
    static string PageList(int[] pages)
    {
        if (pages.Length == 0) return "无";
        var sb = new System.Text.StringBuilder();
        int n = Math.Min(pages.Length, 6);
        for (int i = 0; i < n; i++)
        {
            if (i > 0) sb.Append(',');
            sb.Append(PageName(pages[i])).Append('(').Append(pages[i]).Append(')');
        }
        if (pages.Length > n) sb.Append(",…");
        return sb.ToString();
    }

    [DllImport("user32.dll")]
    static extern short GetAsyncKeyState(int vKey);

    [DllImport("user32.dll")]
    static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
}
