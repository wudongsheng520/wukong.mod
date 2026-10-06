using System.Runtime.InteropServices;
using System.Threading;
using CSharpModBase.Input;
using WkAccess.A11y;

namespace WkAccess.A11yMod;

/// <summary>一条键位对某个修饰键的要求（<see cref="KeyboardPoller.Bind"/> 用）。</summary>
internal enum KeyMod
{
    /// <summary>不关心：按着也认、没按也认。裸键的默认值——这是本次修复的核心。</summary>
    Any = -1,
    /// <summary>必须没按着。</summary>
    No = 0,
    /// <summary>必须按着。</summary>
    Yes = 1,
}

/// <summary>
/// 键盘"按一下"类键位的统一轮询器（2026-10-06 深夜按用户要求新建：<b>键盘所有键位都改成 J/K 那条路子</b>）。
///
/// <para><b>为什么要换掉加载器那一套</b>。在此之前，本 mod 的键盘键位全部挂在
/// <c>Utils.RegisterKeyBind</c> 上，那套是加载器自己的线程每 10ms 跑一次
/// <c>KeyUtils.IsKeyDown</c>（内部是 <c>GetKeyState</c>），而且要求"修饰键<b>精确</b>相等"
/// （<c>_decomp-loader/CSharpManager.decompiled.cs</c> 的 <c>HandleKeys</c>：<c>item.Modifiers == modifiers</c>）。
/// 两条叠在一起就是用户报的"按第一下没反应、得按第二次"：只要 <c>Shift</c>（游戏里是疾跑）
/// 在那一拍被读成"还按着"，裸键那一条<b>整条不匹配、当场丢掉，而且一行日志都不留</b>。
/// 键盘玩家跑着找路、跑着扫怪，恰好就是一直按着 Shift 的场景。</para>
///
/// <para><b>现在怎么办</b>：与 <see cref="MouseHoldKeys"/> 的 J/K 同一条路子——
/// 自己起一个线程（10ms 一拍）读 <c>GetAsyncKeyState</c>：这是物理键状态，与消息队列无关，
/// 不会"慢半拍"；按下沿也由自己认（上一拍没按 + 这一拍按着 = 刚按下）。
/// 一个键只响一下，按住不连发（与加载器当年的 <c>IsPressed</c> 闩逐字一致）。</para>
///
/// <para><b>修饰键怎么判</b>：<c>Shift/Ctrl/Alt</c> 与主键在<b>同一拍、同一处</b>读，
/// 不存在"两个来源不一致"。裸键默认 <see cref="KeyMod.Any"/>——根本不看修饰键，
/// 按住 Shift 疾跑时按 G/H/Tab/F3/回车…照样认（<b>这就是这次要修的核心</b>）。
/// 只有"同一个键上有好几个动作"的地方才写死要求，例如 <c>回车</c>／<c>Shift+回车</c>／<c>Alt+回车</c>，
/// 谁都不敢含糊；<c>E</c> 要排掉 <c>Ctrl</c>，因为它跟开发键 <c>Ctrl+E</c> 共用一个键。</para>
///
/// <para><b>动作仍然排队到游戏线程</b>（<c>Utils.TryRunOnGameThread</c>，与加载器
/// <c>HotKeyItem.RunOnGameThread = true</c> 的默认行为逐字一致）：本类只负责"发现按下了"，
/// 绝不在自己的线程上直接碰游戏对象——那一路的线程亲和性是加载器给保证的，不能丢。</para>
///
/// <para><b>按下沿之外还补一手"极短轻敲"</b>：<c>GetAsyncKeyState</c> 的最低位意思是
/// "上次问过它之后按下过没有"，用来补捞"两次采样之间按下又松开"的轻敲
/// （手快或键程短时，整下可能落在一拍里）。只用在"此刻没按、上一拍也没按"的场合，
/// 而这一位每一拍都会被读掉，所以不会重复触发；万一实机上发现某键响两下，
/// 把 <see cref="CatchUltraShortTap"/> 置 false 即可整条关掉。</para>
///
/// <para><b>前台闸</b>：游戏窗口不在前台时一律不响应（与加载器当年的 <c>IsProgramFocused()</c> 同口径，
/// 免得在别的窗口里按回车、游戏里锁了个怪）。<b>但按键状态照常更新</b>，所以切出去按住、
/// 切回来松开不会补放一下。被这一道挡掉时只留一行日志（每个"失焦段"一行，不刷屏）。</para>
///
/// <para><b>日志</b>：每一下都留一行 Info —— <c>[键位] 按下: O（Shift=否 Ctrl=否 Alt=否）</c>；
/// 没匹配上任何绑定也留一行（老那套在这里是彻底静默的，正是"查不出问题"的原因）：
/// <c>[键位] O 按下但修饰键组合没有绑定（…），按设计什么都不做</c>。
/// 诊断口径不变：没有 <c>[键位]</c> 行 = 这一下没到 mod；有行 + "忽略" = 到了但被守卫挡了；有行 + 动作 = 正常。</para>
///
/// <para>按住/松开类（J/K 鼠标键、方向键转镜头）<b>不</b>在本类里：它们要的是"按住多久"，
/// 各有自己的轮询（<see cref="MouseHoldKeys"/>／<see cref="CameraTurnKeys"/>）。</para>
/// </summary>
internal static class KeyboardPoller
{
    /// <summary>轮询周期（毫秒）：10ms 与 J/K、与加载器当年同一个量级。</summary>
    const int PollMs = 10;

    const int VK_SHIFT = 0x10;
    const int VK_CONTROL = 0x11;
    const int VK_MENU = 0x12;   // Alt

    /// <summary>极短轻敲补捞开关（见类注释；实机若见某键响两下，改成 false 即可）。</summary>
    public const bool CatchUltraShortTap = true;

    /// <summary>一个动作（同一按键上可以挂几条，靠修饰键区分）。</summary>
    sealed class Binding
    {
        public int Vk;
        public string Name = "";
        public Action Fn = delegate { };
        public KeyMod Shift = KeyMod.Any;
        public KeyMod Ctrl = KeyMod.Any;
        public KeyMod Alt = KeyMod.Any;
    }

    /// <summary>这一拍攒下的"要派发的键"（先全部采样完再派发，见 <see cref="Tick"/>）。</summary>
    struct Pending
    {
        public List<Binding> Binds;
        public int Vk;
        public bool Short;
    }

    static readonly object _lock = new();
    static readonly List<Binding> _all = new();                        // 只为开机那行汇总日志
    static readonly Dictionary<int, List<Binding>> _byVk = new();      // 键码 → 该键上的所有绑定
    static readonly Dictionary<int, bool> _prev = new();               // 键码 → 上一拍"按着没有"
    static readonly List<Pending> _pending = new();

    static volatile Thread? _thread;
    static volatile bool _running;
    static bool _warnedUnfocused;

    /// <summary>进程级槽位：放着"当前活着的那个键盘轮询线程"。
    /// <para>热重载（Ctrl+F5）时 Mono 卸不掉旧程序集，旧实例要是没走完 DeInit，它那个轮询线程会一直转、
    /// 拿同一批键去调<b>旧</b>实例的处理函数 —— 结果就是"按一下响两下"。
    /// （老那套靠加载器 <c>InputManager.Clear()</c> 把旧实例的键位表清空，天然没这个问题；
    /// 搬到自己的轮询以后，这一道必须自己管。）所以每次 Start 先把槽位盖成自己的线程，
    /// 旧线程每转一圈看一眼槽位：不是自己了就自行收工。取不到槽位（异常）时按"还是我"处理，绝不误杀。</para></summary>
    const string SlotThread = "WkAccess.KeyboardPoller.Thread";

    static bool IsSlotOwner(Thread me)
    {
        try { return ReferenceEquals(AppDomain.CurrentDomain.GetData(SlotThread), me); }
        catch { return true; }
    }

    /// <summary>登记一条"按一下"键位。<b>只在 <see cref="Start"/> 之前调用</b>（<see cref="KeyBindings.RegisterAll"/> 里那一批）。
    /// 同一个键可以登记多条，靠 <paramref name="shift"/>/<paramref name="ctrl"/>/<paramref name="alt"/> 区分，
    /// 派发时从上往下取第一条匹配的。</summary>
    /// <param name="key">加载器那套 Win32 键码枚举（值就是 VK，如 <c>Key.F3</c>=114、<c>Key.OEM_5</c>=220）。</param>
    /// <param name="name">日志里怎么称呼它（"回车"／"Shift+回车"）。</param>
    /// <param name="fn">动作（会被排队到游戏线程执行）。</param>
    public static void Bind(Key key, string name, Action fn,
                            KeyMod shift = KeyMod.Any, KeyMod ctrl = KeyMod.Any, KeyMod alt = KeyMod.Any)
    {
        int vk = (int)key;
        lock (_lock)
        {
            if (!_byVk.TryGetValue(vk, out var list))
            {
                list = new List<Binding>();
                _byVk[vk] = list;
            }
            var b = new Binding { Vk = vk, Name = name, Fn = fn, Shift = shift, Ctrl = ctrl, Alt = alt };
            list.Add(b);
            _all.Add(b);
        }
    }

    public static void Start()
    {
        if (_running) return;
        lock (_lock)
        {
            _prev.Clear();
            foreach (var vk in _byVk.Keys) _prev[vk] = false;
        }
        _warnedUnfocused = false;
        _running = true;
        _thread = new Thread(Loop) { IsBackground = true, Name = "KeyboardPoller" };
        // 先占槽位再启动（顺序不能反：新线程一跑起来就会问"槽位是不是我"，反了它会当场自杀）
        try { AppDomain.CurrentDomain.SetData(SlotThread, _thread); } catch { }
        _thread.Start();

        // 开机留一行：绑了哪些键、几路绑定（实机若某个键没反应，先看这里有没有它）
        var sb = new System.Text.StringBuilder();
        foreach (var b in _all)
        {
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(b.Name);
        }
        A11yLog.Info($"[键位] ✅ 键盘轮询启动：{_byVk.Count} 个键 / {_all.Count} 路绑定，{PollMs}ms 一拍，"
                     + "GetAsyncKeyState + 自己认按下沿（与 J/K 同一条路子；加载器键位已全部撤掉，不会双触发）");
        A11yLog.Info("[键位] 轮询绑定: " + sb);
    }

    public static void Stop()
    {
        _running = false;
        var t = _thread;
        _thread = null;
        // 槽位还指着自己就放掉（旧线程看到槽位不是自己就会自行收工；置 null 同样算"不是自己"）
        try { if (ReferenceEquals(AppDomain.CurrentDomain.GetData(SlotThread), t)) AppDomain.CurrentDomain.SetData(SlotThread, null); } catch { }
        // 只等它退出这一轮（最多 50ms），绝不在卸载路径上卡住游戏线程
        try { t?.Join(50); } catch { }
    }

    /// <summary>此刻物理按住的 Ctrl（复查门内"Ctrl+回车=清空"要问的就是这一下）。</summary>
    public static bool CtrlHeld() => KeyDown(VK_CONTROL);

    /// <summary>此刻物理按住的 Shift。</summary>
    public static bool ShiftHeld() => KeyDown(VK_SHIFT);

    /// <summary>此刻物理按住的 Alt。</summary>
    public static bool AltHeld() => KeyDown(VK_MENU);

    static void Loop()
    {
        var me = Thread.CurrentThread;
        while (_running && ReferenceEquals(me, _thread) && IsSlotOwner(me))
        {
            try { Tick(); }
            catch (Exception ex) { A11yLog.Warning($"[键位] 轮询异常: {ex.Message}"); }
            Thread.Sleep(PollMs);
        }
        if (!IsSlotOwner(me))
        {
            // 槽位被热重载的新实例拿走了：旧线程在这里收工（日志句柄可能已经关了，兜住异常）
            try { A11yLog.Info("[键位] 本实例的键盘轮询已被热重载的新实例接管，自行退出"); } catch { }
        }
    }

    /// <summary>一拍：先把所有键采样完（并推平 <see cref="_prev"/>），再逐个派发。
    /// 分两趟是为了"派发时万一卡住（排队到游戏线程那一下要是同步的），也不会让别的键
    /// 因为状态没更新而丢掉按下沿"。</summary>
    static void Tick()
    {
        bool shift = KeyDown(VK_SHIFT);
        bool ctrl = KeyDown(VK_CONTROL);
        bool alt = KeyDown(VK_MENU);
        bool focused = GameWindow.IsForeground();
        if (focused) _warnedUnfocused = false;

        _pending.Clear();
        foreach (var kv in _byVk)
        {
            int vk = kv.Key;
            short st = GetAsyncKeyState(vk);
            bool now = (st & 0x8000) != 0;
            bool was = _prev.TryGetValue(vk, out bool p) && p;
            _prev[vk] = now;

            bool edge = now && !was;                                        // 常规按下沿
            if (!edge && !now && !was && CatchUltraShortTap) edge = (st & 0x0001) != 0;   // 极短轻敲
            if (!edge) continue;

            if (!focused)
            {
                if (!_warnedUnfocused)
                {
                    _warnedUnfocused = true;
                    A11yLog.Info($"[键位] 游戏窗口不在前台，键盘键位一律不响应（被挡下的那一下是 {kv.Value[0].Name}）");
                }
                continue;
            }
            _pending.Add(new Pending { Binds = kv.Value, Vk = vk, Short = !now });
        }

        for (int i = 0; i < _pending.Count; i++)
        {
            var p = _pending[i];
            Dispatch(p.Binds, p.Vk, shift, ctrl, alt, p.Short);
        }
    }

    static void Dispatch(List<Binding> list, int vk, bool shift, bool ctrl, bool alt, bool shortTap)
    {
        Binding? hit = null;
        for (int i = 0; i < list.Count; i++)
        {
            var b = list[i];
            if (Ok(b.Shift, shift) && Ok(b.Ctrl, ctrl) && Ok(b.Alt, alt)) { hit = b; break; }
        }

        if (hit == null)
        {
            // 老那套在这里是"悄悄丢掉"（不匹配就不响、也不记），用户报"按了没反应"时查不出来。
            // 现在一律留痕：这一行出现 = 键到 mod 了，只是这个修饰键组合没绑动作。
            A11yLog.Info($"[键位] {(Key)vk} 按下但修饰键组合没有绑定（{Mods(shift, ctrl, alt)}），按设计什么都不做");
            return;
        }

        A11yLog.Info($"[键位] 按下: {hit.Name}{(shortTap ? "（极短轻敲）" : "")}（{Mods(shift, ctrl, alt)}）");
        try { Utils.TryRunOnGameThread(hit.Fn); }
        catch (Exception ex) { A11yLog.Error($"[键位] {hit.Name} 排队到游戏线程失败: {ex.Message}"); }
    }

    static bool Ok(KeyMod want, bool held) => want == KeyMod.Any || (want == KeyMod.Yes) == held;

    static string Mods(bool shift, bool ctrl, bool alt)
        => $"Shift={(shift ? "是" : "否")} Ctrl={(ctrl ? "是" : "否")} Alt={(alt ? "是" : "否")}";

    static bool KeyDown(int vk)
    {
        try { return (GetAsyncKeyState(vk) & 0x8000) != 0; }
        catch { return false; }
    }

    [DllImport("user32.dll")]
    static extern short GetAsyncKeyState(int vKey);
}
