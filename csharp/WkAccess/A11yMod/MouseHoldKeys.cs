using System.Runtime.InteropServices;
using UnrealEngine.InputCore;
using UnrealEngine.SlateCore;
using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.BM;
using WkAccess.BM.Navigation;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod;

/// <summary>
/// 键盘 <c>J</c> / <c>K</c> = 鼠标左键 / 右键的"按住与松开"（2026-10-03 用户键位表）：
/// 按 J 等于按住鼠标左键（轻攻击，按住即蓄力），松手就等于松开；K 同理是右键（重攻击）。
///
/// <para><b>这是往游戏里注入鼠标消息（<c>mouse_event</c>），不是模拟手柄</b>——游戏本来就认鼠标左键/右键，
/// 我们只是替键盘玩家把这两下"代按"出去。之所以要注入而不是找游戏的键盘键位：游戏键盘方案里
/// 轻重攻击本来就绑在鼠标上，没有对应的键盘键可借。</para>
///
/// <para><b>⚠ 2026-10-11：这两条键"写死"在本类里，不进键位表</b>（用户实机拍板）。
/// 当天"搬家"时曾把 J/K 收进 <see cref="KeyTable"/>、由 <see cref="KeyboardPoller"/> 统一派发，
/// 用户实机测出毛病后原话是：「j 和 k 要恢复到以前的写死逻辑，就是和没碰的那几个键一样……
/// 新的配置表路对模拟鼠标有 bug」。所以从那一刻起：
/// <b>键位表里根本没有 J/K 这两条</b>——既不可改、也不参与统一派发、不进配置文件；
/// 本类自己订游戏按键事件、自己认键、自己注入，与做键位表之前逐字一致。</para>
///
/// <para><b>为什么这对儿不跟着键盘表走</b>（用户结论，别凭印象改回去）：它是"按住 → 注入鼠标按下 /
/// 松开 → 注入鼠标松开"的<b>有状态一对儿</b>，跟"按一下"类功能不是一个形状；按住期间闸门翻转
/// （开菜单 / 进输入页 / 失焦）时还要靠 <see cref="RecheckGates"/> 补一个松开。
/// 真要再动这一块，先把 <c>[鼠标键]</c> 那几行日志收全，别凭手感改。</para>
///
/// <para><b>2026-10-10 性能改造（§四.7·7.2）：10ms 轮询线程整支删掉</b>，
/// 改订与 <see cref="KeyboardPoller"/> 同一对游戏事件
/// （<c>BGW_EventCollection.Evt_OnKeyDownEvent</c> / <c>Evt_OnKeyUpEvent</c>）：
/// 按下 → 过闸 → 注入 <c>DOWN</c>；松开 → 注入 <c>UP</c>。判据、日志、注入闸逐条照旧。</para>
///
/// <para><b>⚠ 2026-10-11 补的一道闸</b>：事件转发处<b>不做任何过滤</b>，系统长按自动重复会送来
/// 一串 KeyDown → 不去重就会每 ~50ms 重发一次"左键按下"（等于把蓄力反复重启）。
/// 旧轮询本来只在物理状态翻转那一下注入（<c>jNow &amp;&amp; !_jKey</c>），改事件驱动时把这半句抄丢了，
/// 现在用 <see cref="_jKey"/><see cref="_kKey"/>（与旧代码同名同义）补回按下沿。</para>
///
/// <para><b>原来那支线程多干的一件事，现在靠"闸的翻转点"补</b>：按住期间它每 10ms 复检闸门，
/// 闸一关就立刻补一个"松开"（闸关着还把左键按着 = 角色一直蓄力 / 视角乱转）。
/// 事件式没有"每拍"，所以 <see cref="RecheckGates"/> 由闸的翻转点调用：
/// ① 出游戏内 / 换图 → <c>GameState.SetScene</c>；② 输入型页面开/关 → SceneMonitor 的
/// <c>Evt_UIActived</c>；③ mod 自己的门（设置菜单/复查门/剧情菜单/传送确认框）→ 每一次键盘动作派发
/// （<see cref="KeyboardPoller"/> 的派发收尾）。它第一句就是"没替玩家按着就返回"，空闲零开销。
/// <b>刻意不加"按住期间 250ms 看门狗"</b>（§四.7·7.2 原文要求那一支）——
/// 用户"不写兜底"、闸的翻转点已覆盖、而"窗口不在前台"这条游戏自己会收尾
/// （失焦 flush 把进行中的动作收成 Completed，`b1\FInputActionProcessor.cs:102-109`）。</para>
///
/// <para><b>注入闸（少了这个会出事）</b>：
/// ①游戏窗口必须是前台窗口（<see cref="GameWindow.IsForeground"/>）——否则 J 会点到别人的窗口上去；
/// ②非游戏内（主菜单/加载）不注入；
/// ③背包/商店/修行/土地庙等输入型页面打开时不注入（那种页面里左键是"点界面"，会被误当成攻击）；
/// ④mod 自己的门（设置菜单/复查门/剧情菜单/传送确认框）开着时不注入；
/// ⑤按住期间闸关了 → 立刻补一个"松开"，绝不把左键卡在按下状态（卡住 = 角色一直蓄力/视角乱转）。</para>
///
/// <para><b><c>PageUp</c> / <c>PageDown</c> = 鼠标滚轮上 / 下</b>（2026-10-06 用户要求：战斗中换丹药格）。
/// 滚轮是"按一下滚一格"，没有按住/松开，走 <see cref="KeyTable"/> 的普通键位（事件驱动），
/// 入口还是 <see cref="WheelUp"/> / <see cref="WheelDown"/>。</para>
/// </summary>
internal static class MouseHoldKeys
{
    const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    const uint MOUSEEVENTF_LEFTUP = 0x0004;
    const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    /// <summary>滚轮事件标志（<c>mouse_event</c> 的 dwFlags）。</summary>
    const uint MOUSEEVENTF_WHEEL = 0x0800;
    /// <summary>一格滚轮的增量（Windows 固定 120）：正=向上滚（远离用户），负=向下滚。</summary>
    const int WHEEL_DELTA = 120;

    static volatile bool _running;
    static bool _jKey;      // 事件说 J 还按着（= 旧轮询里"上一拍读到的物理状态"）
    static bool _kKey;
    static bool _jDown;     // mod 已经替玩家按下了左键、还没松开
    static bool _kDown;

    // ── 游戏事件订阅（J/K 自己这一条链；与 KeyboardPoller 那条各自独立）──
    static BGW_EventCollection? _events;
    static bool _subscribed;
    static b1.EventDelDefine.Del_Void_FKeyEvent? _onKeyDown;
    static b1.EventDelDefine.Del_Void_FKeyEvent? _onKeyUp;

    /// <summary>进程级槽位：放着"当前活着的那个实例的令牌"（热重载防双响）。</summary>
    const string SlotInstance = "WkAccess.MouseHoldKeys.Instance";
    static readonly object _token = new();

    static bool IsSlotOwner()
    {
        try { return ReferenceEquals(AppDomain.CurrentDomain.GetData(SlotInstance), _token); }
        catch { return true; }
    }

    public static void Start()
    {
        if (_running) return;
        _running = true;
        _jKey = _kKey = _jDown = _kDown = false;
        try { AppDomain.CurrentDomain.SetData(SlotInstance, _token); } catch { }
        A11yLog.Info("[鼠标键] ✅ 启动（J=鼠标左键、K=鼠标右键，按住/松开由本类自己订的按键事件驱动；"
                     + "这两条键写死在这里，不进键位表、不可改）");
        try { FThreading.RunOnGameThread(() => TryInit(WkUtils.GetWorld())); } catch { }
    }

    public static void Stop()
    {
        _running = false;
        Unbind();
        _jKey = _kKey = false;
        // 卸载/热重载时把按着的键松开，别把游戏的左键留在按下状态
        try
        {
            if (_jDown) { Inject(MOUSEEVENTF_LEFTUP, "左键松开(卸载)"); _jDown = false; }
            if (_kDown) { Inject(MOUSEEVENTF_RIGHTUP, "右键松开(卸载)"); _kDown = false; }
        }
        catch { }
        try
        {
            if (ReferenceEquals(AppDomain.CurrentDomain.GetData(SlotInstance), _token))
                AppDomain.CurrentDomain.SetData(SlotInstance, null);
        }
        catch { }
    }

    /// <summary>按键事件订上了没有（2026-10-12 性能改造 §0.3：供 2 秒心跳做闸）。</summary>
    public static bool Subscribed => _subscribed;

    /// <summary>订阅按键事件（SceneMonitor 每 2 秒对账调用；world = <c>WkUtils.GetWorld()</c>）。
    /// 与 <see cref="KeyboardPoller.TryInit"/> 同款：引用比对，换事件集就退掉重订。</summary>
    public static void TryInit(UObject? world)
    {
        if (!_running || world == null) return;
        try
        {
            var col = BGW_EventCollection.Get(world);
            if (col == null) return;
            if (_subscribed)
            {
                if (ReferenceEquals(col, _events)) return;
                Unbind();
            }
            _onKeyDown ??= OnKeyDown;
            _onKeyUp ??= OnKeyUp;
            col.Evt_OnKeyDownEvent += _onKeyDown;
            col.Evt_OnKeyUpEvent += _onKeyUp;
            _events = col;
            _subscribed = true;
            A11yLog.Info("[鼠标键] ✅ 按键事件订阅完成（J/K 的按下与松开都走本类这一条）");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[鼠标键] 按键事件订阅失败（下轮重试）: {ex.Message}");
        }
    }

    static void Unbind()
    {
        try
        {
            if (_events != null)
            {
                if (_onKeyDown != null) _events.Evt_OnKeyDownEvent -= _onKeyDown;
                if (_onKeyUp != null) _events.Evt_OnKeyUpEvent -= _onKeyUp;
            }
        }
        catch { }
        _events = null;
        _subscribed = false;
    }

    static void OnKeyDown(FKeyEvent e)
    {
        try
        {
            if (!_running) return;
            if (!IsSlotOwner())
            {
                Unbind();   // 热重载：槽位已是新实例 → 旧实例立刻摘掉自己
                return;
            }
            var key = UGSE_EngineFuncLib.GetInputKey(e);
            if (key.Equals(EKeys.J))
            {
                // 系统长按自动重复会送来一串 KeyDown：这一按已经处理过就直接丢
                // （不去重就会每 ~50ms 重发一次"左键按下" = 蓄力被反复重启）。
                if (_jKey) return;
                _jKey = true;
                if (!Allowed())
                {
                    A11yLog.Info("[鼠标键] 左键未按下：此刻不该注入（非游戏内／输入型页面／mod 的门开着／窗口不在前台）");
                    return;
                }
                Inject(MOUSEEVENTF_LEFTDOWN, "左键按下");
                _jDown = true;
            }
            else if (key.Equals(EKeys.K))
            {
                if (_kKey) return;
                _kKey = true;
                if (!Allowed())
                {
                    A11yLog.Info("[鼠标键] 右键未按下：此刻不该注入（非游戏内／输入型页面／mod 的门开着／窗口不在前台）");
                    return;
                }
                Inject(MOUSEEVENTF_RIGHTDOWN, "右键按下");
                _kDown = true;
            }
        }
        catch (Exception ex) { A11yLog.Warning($"[鼠标键] 按下处理异常: {ex.Message}"); }
    }

    static void OnKeyUp(FKeyEvent e)
    {
        try
        {
            if (!_running) return;
            var key = UGSE_EngineFuncLib.GetInputKey(e);
            if (key.Equals(EKeys.J))
            {
                _jKey = false;   // 松开沿：下一按才算新一下
                if (_jDown) { Inject(MOUSEEVENTF_LEFTUP, "左键松开"); _jDown = false; }
            }
            else if (key.Equals(EKeys.K))
            {
                _kKey = false;
                if (_kDown) { Inject(MOUSEEVENTF_RIGHTUP, "右键松开"); _kDown = false; }
            }
        }
        catch (Exception ex) { A11yLog.Warning($"[鼠标键] 松开处理异常: {ex.Message}"); }
    }

    /// <summary>闸门可能刚关了：替玩家按着的那一下立刻补松开（原来那支 10ms 线程干的活）。
    /// 由闸的翻转点调用（见类注释）；<b>没替玩家按着的时候第一句就返回，空闲零开销</b>。</summary>
    public static void RecheckGates()
    {
        try
        {
            if (!_jDown && !_kDown) return;
            if (Allowed()) return;
            if (_jDown) { Inject(MOUSEEVENTF_LEFTUP, "左键松开(闸关)"); _jDown = false; }
            if (_kDown) { Inject(MOUSEEVENTF_RIGHTUP, "右键松开(闸关)"); _kDown = false; }
        }
        catch { }
    }

    // ── PageUp / PageDown = 鼠标滚轮上 / 下（战斗中换丹药格，2026-10-06）──────────

    /// <summary>PageUp：替玩家向上滚一格 = 丹药栏往前换一格
    /// （游戏侧 <c>axis1D &gt; 0</c> → 格号 -1，见 <c>VIMShortcutItem.OnInputMouseScroll</c>）。</summary>
    public static void WheelUp() => InjectWheel(WHEEL_DELTA, "滚轮上（PageUp）");

    /// <summary>PageDown：替玩家向下滚一格 = 丹药栏往后换一格（<c>axis1D &lt; 0</c> → 格号 +1）。</summary>
    public static void WheelDown() => InjectWheel(-WHEEL_DELTA, "滚轮下（PageDown）");

    /// <summary>注入一格滚轮（键盘事件回调里调）。闸里那句"战斗主界面在不在台上"要碰游戏对象，
    /// 按仓库规矩一律排队到游戏线程上做（与 <c>CameraTurnKeys</c> 每一拍同一套做法）；
    /// 滚轮本身不挑线程，但跟闸放一起更省事，也不差这一帧。</summary>
    static void InjectWheel(int delta, string what)
    {
        try { FThreading.RunOnGameThread(() => InjectWheelOnGameThread(delta, what)); }
        catch (Exception ex) { A11yLog.Warning($"[鼠标键] {what} 排队失败: {ex.Message}"); }
    }

    /// <summary>游戏线程上真正干活：过闸 → 注入一格滚轮。
    /// 闸比 J/K 多一条"战斗主界面在台上"（滚轮在战斗里只用来换丹药格，过场或异常界面里滚出一下没人认）；
    /// 过不了闸只写一行日志、不注入。</summary>
    static void InjectWheelOnGameThread(int delta, string what)
    {
        try
        {
            if (!Allowed())
            {
                A11yLog.Info($"[鼠标键] {what} 未注入：此刻不该注入"
                             + "（非游戏内／输入型页面／mod 的门开着／窗口不在前台）");
                return;
            }
            if (!GameState.IsBattleMainShowing)
            {
                A11yLog.Info($"[鼠标键] {what} 未注入：不在战斗主界面");
                return;
            }
            mouse_event(MOUSEEVENTF_WHEEL, 0, 0, (uint)delta, UIntPtr.Zero);
            // Info 级（不是 Debug）：用户报"PageUp 按了没反应"时，有这一行 = 滚轮发出去了、
            // 没有 = 被上面的闸挡了（挡的原因也在日志里）。
            A11yLog.Info($"[鼠标键] {what} 已注入（换丹药格）");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[鼠标键] {what} 注入失败: {ex.Message}");
        }
    }

    /// <summary>此刻能不能注入（见类注释里那五条闸）。
    /// 2026-12-14 起 <see cref="RightSideKeys"/> 也调这一个（用户要求"右侧键和 J/K 同等待遇"），
    /// 闸改了这一处两边一起变，不会各写一份走偏。</summary>
    internal static bool Allowed()
    {
        if (!GameState.IsInGame) return false;
        if (EnvironmentScanSpeaker.IsInputPageBlocked()) return false;
        if (SettingsMenu.IsOpen || ReviewMode.IsOpen) return false;
        if (NavMenu.CurrentMode != NavMenu.Mode.Idle) return false;
        return GameWindow.IsForeground();
    }

    static void Inject(uint flag, string what)
    {
        try
        {
            mouse_event(flag, 0, 0, 0, UIntPtr.Zero);
            // Info 级（不是 Debug）：日志文件最低级别是 Info，用户报"J 按了没反应"时，
            // 有这一行 = 注入成功发出去了、没有 = 被闸挡了（闸的判定在 Allowed 里）。
            A11yLog.Info($"[鼠标键] {what}（J/K 注入鼠标消息）");
        }
        catch (Exception ex) { A11yLog.Warning($"[鼠标键] {what} 注入失败: {ex.Message}"); }
    }

    [DllImport("user32.dll")]
    static extern void mouse_event(uint dwFlags, uint dx, uint dy, uint dwData, UIntPtr dwExtraInfo);
}
