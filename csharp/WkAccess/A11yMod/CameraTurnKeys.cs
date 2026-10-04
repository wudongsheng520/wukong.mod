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
/// 每 30ms 一拍 ≈ 33 步/秒（点一下 ≈ 3 度，够做"微调朝向"）。游戏本体的键盘方案里方向键
/// **没有**任何绑定（用户 2026-09-21 实机确认），所以这一个键不会从游戏手里抢走什么；
/// ← → ↑ 在 mod 里也只有"门开着"的时候有活（菜单翻项/传送确认选边），门都会被下面的守卫挡住。</para>
///
/// <para><b>守卫（用户 2026-10-04 原话："只能在游戏的战斗主界面中生效……不要在浏览菜单
/// 或者跳焦点的时候触发了"）</b>——下面每一条都是"有一丝不该转的迹象就不转"：
/// <list type="number">
/// <item>开关关着（F3 →「界面显示」→「方向键转镜头」，默认开）；</item>
/// <item>非游戏内（主菜单/加载）；</item>
/// <item><b>战斗主界面（<see cref="EnPageID.BattleMainCon"/>）不在台上</b> —— 这是"只能在战斗主界面生效"那一句的字面落点；</item>
/// <item><b>游戏不在"游戏输入态"</b>（<c>Enhanced Input</c> 的 <c>InputModeTracker.InputMode != GameOnly</c>）
/// —— 这条抄的是游戏自己的判据（<c>GSUIPage</c> 里判断"界面在吃输入"用的同一句），
/// <c>UIOnly</c>/<c>UIAndGame</c> 就是"界面正在吃方向键"（浏览菜单、走焦点）。读不到这个值时不拿它当判据；</item>
/// <item><b>输入型页面开着</b>（背包/设置/修行/商店/土地庙/铸造/结算/影神图…）
/// —— 直接用 mod 那份用了两个月的清单 <see cref="EnvironmentScanSpeaker.IsInputPageBlocked"/>，
/// 不另起一份：方向键在那些页面里归游戏走焦点，"浏览菜单"就是被这一条挡住的；</item>
/// <item><b>另外几页也一并不转</b>（<see cref="ExtraMenuPages"/>）：确认框/三选一、剧情对话、
/// 死亡与跌落、大地图、拍照模式、QTE、章节影片、掉落与奖励弹窗 —— 这些页面上方向键也各有各的用处，
/// 或者镜头归演出；</item>
/// <item>mod 自己的门开着（设置菜单/复查门/属性菜单/剧情菜单·传送确认框）——这些不是游戏页面，上面两条挡不住；</item>
/// <item>剧情 CG 中（<see cref="CgSpeaker.IsInCg"/>）；</item>
/// <item>游戏窗口不在前台（跟 <see cref="MouseHoldKeys"/> 同款，免得在别人窗口里乱转镜头）。</item>
/// </list>
/// 闸关掉时不留任何状态：不像鼠标键那样需要"补松开"，镜头输入本来就是每拍现加的。</para>
///
/// <para><b>转不动的备选方案（留给实机排查）</b>：<c>AddYawInput</c> 是 UE 的正路
/// （写 <c>RotationInput</c>，由 <c>APlayerController::UpdateRotation</c> 每帧吃进去），
/// 万一这游戏的关卡/控制器把它绕过去了（实机表现为"按着方向键，日志里偏航度数一动不动"），
/// 就改用 <c>AController.SetControlRotation</c>（<see cref="TeleportHelper"/> 已实机验证过这条路
/// 能转镜头/角色）。判断依据是下面那两行对账日志：每 0.5 秒一次"偏航 X° → Y°"，
/// 松手时再总结一次；**度数在动 = 注入生效**，不动就是这条路被游戏绕过了，换 SetControlRotation。</para>
/// </summary>
internal static class CameraTurnKeys
{
    const int VK_LEFT = 0x25;
    const int VK_UP = 0x26;
    const int VK_RIGHT = 0x27;
    const int VK_DOWN = 0x28;

    /// <summary>轮询周期：30ms ≈ 33 步/秒。再密也只是把同一段位移切得更碎（镜头本身按帧平滑）。</summary>
    const int PollMs = 30;

    /// <summary>左右转的快慢（度/秒）：按住 1 秒 ≈ 转 1/3 圈，瞄一个方向的量级。</summary>
    const float YawDegPerSec = 110f;

    /// <summary>抬头低头快慢（度/秒）：比偏航慢一点，免得一按就顶到天/踩到地（引擎自己还有俯仰限位）。</summary>
    const float PitchDegPerSec = 65f;

    /// <summary>单拍最多算多少毫秒的位移：游戏线程卡一下（加载/GC）不许一次跳半圈。</summary>
    const float MaxStepMs = 150f;

    /// <summary>转着的时候每多少毫秒对一次账（偏航真的在动吗）。</summary>
    const long BurstLogMs = 500;

    /// <summary>闸挡住的日志节流（按着键一直挡着时别刷屏）。</summary>
    const long BlockedLogMs = 2000;

    /// <summary>总开关（F3 →「界面显示」→「方向键转镜头」；默认开，2026-10-04）。</summary>
    public static bool Enabled = true;

    /// <summary>开关切换（设置菜单走这里）。关掉 = 方向键立刻恢复"游戏里什么也不做"。</summary>
    public static void SetEnabled(bool on)
    {
        Enabled = on;
        A11yLog.Info($"[镜头键] 方向键转镜头：{(on ? "开" : "关")}");
    }

    /// <summary>mod 那份"输入型页面"清单（<see cref="EnvironmentScanSpeaker.IsInputPageBlocked"/>）之外的、
    /// 也一律不转的页面。两类：①方向键在这些页里有别的用处（确认框选按钮、大地图、拍照模式）；
    /// ②镜头归演出/流程（剧情对话、死亡跌落、QTE、章节影片、掉落与奖励展示）。
    /// 为什么用"黑名单 + 游戏自己的输入态"而不是"台上只许有 HUD"的白名单：白名单漏掉一个常驻 HUD
    /// （名字条、提示条那类）就是**整个功能在游戏里失效**，而黑名单漏掉一个弹窗，最坏也只是
    /// 在那一页里多转两下镜头（mod 吃不掉方向键，菜单操作本身不受影响）——两者代价不对称。</summary>
    static readonly HashSet<int> ExtraMenuPages = new()
    {
        (int)EnPageID.Confirm,                 // 27 确认弹窗（方向键选按钮）
        (int)EnPageID.ConfirmThree,            // 28 三选一
        (int)EnPageID.GMConfirm,               // 97 GM 确认
        (int)EnPageID.ShaderCompilingConfirm,  // 86 着色器编译确认
        (int)EnPageID.Story,                   // 3  剧情对话（镜头归演出）
        (int)EnPageID.FallDying,               // 8  跌落中
        (int)EnPageID.Death,                   // 9  死亡界面
        (int)EnPageID.MDropMain,               // 16 掉落/奖励弹窗
        (int)EnPageID.Award,                   // 42 奖励展示
        (int)EnPageID.AnimShowBlock,           // 49 演出遮挡（CG 期间出现）
        (int)EnPageID.ChapterMovie,            // 54 章节影片
        (int)EnPageID.SeqMediaPlayer,          // 58 演出播放器
        (int)EnPageID.TakePhoto,               // 68 拍照模式（方向键归拍照相机）
        (int)EnPageID.QTEInteract,             // 70 QTE 按键提示
        (int)EnPageID.EndCredits,              // 71 片尾
        (int)EnPageID.Map,                     // 87 大地图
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

    public static void Start()
    {
        if (_running) return;
        _running = true;
        _burst = false;
        _noControllerWarned = false;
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
                    A11yLog.Info($"[镜头键] 方向键按着但这一拍不转：{why}");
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
                A11yLog.Info($"[镜头键] 开始转镜头（{KeyText(left, right, up, down)}）基准偏航={_burstYaw0:F1}°");
            }

            float dtMs = nowMs - _lastApplyMs;
            _lastApplyMs = nowMs;
            if (dtMs < 0f) dtMs = 0f;
            if (dtMs > MaxStepMs) dtMs = MaxStepMs;
            float k = dtMs / 1000f;

            // 正负号：Yaw 正 = 往右转，Pitch 正 = 抬头（UE 口径；鼠标右移/上移同向）。
            if (left) pc.AddYawInput(-YawDegPerSec * k);
            if (right) pc.AddYawInput(YawDegPerSec * k);
            if (up) pc.AddPitchInput(PitchDegPerSec * k);
            if (down) pc.AddPitchInput(-PitchDegPerSec * k);

            if (nowMs - _lastLogMs >= BurstLogMs)
            {
                _lastLogMs = nowMs;
                float yawNow = YawOf(pc);
                A11yLog.Info($"[镜头键] 已转 {(nowMs - _burstStartMs) / 1000f:F1} 秒："
                             + $"偏航 {_burstYaw0:F1}° → {yawNow:F1}°（{yawNow - _burstYaw0:F1}°）");
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[镜头键] 转镜头异常: {ex.Message}");
        }
    }

    /// <summary>一轮收尾（松手，或中途被闸拦下）：把这一轮"到底转了多少度"记一行。
    /// 这一行是**实机排查的判据**：度数在动 = <c>AddYawInput</c> 生效；
    /// 一直是 0 = 这条路被游戏绕过了，改 SetControlRotation（见类注释末尾）。</summary>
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
            A11yLog.Info($"[镜头键] 本轮结束：转 {sec:F1} 秒，偏航 {_burstYaw0:F1}° → {yawNow:F1}°（共 {yawNow - _burstYaw0:F1}°）");
        }
        catch (Exception ex)
        {
            A11yLog.Debug($"[镜头键] 收尾对账失败: {ex.Message}");
        }
    }

    /// <summary>此刻能不能转（见类注释里那七条闸）。<paramref name="why"/> 是给日志用的中文理由。</summary>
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
            why = $"输入型页面开着（可见页面：{PageList(GameState.VisiblePages)}）";
            return false;
        }

        // 另外几页也一并不转（确认框/剧情对话/大地图/拍照/演出/掉落奖励…，见 ExtraMenuPages）
        foreach (var p in GameState.VisiblePages)
        {
            if (ExtraMenuPages.Contains(p))
            {
                why = $"台上有不该转镜头的页面：{PageName(p)}(ID={p})";
                return false;
            }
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
