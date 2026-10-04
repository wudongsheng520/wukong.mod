using UnrealEngine.Plugins.EnhancedInput;   // ETriggerEvent（补丁要按名字收这个参数）
using WkAccess.A11y;                        // A11yLog
using WkAccess.A11y.UE;                     // BPS_PlayerInteractComp（借它所在的程序集按名字找目标类）
using WkAccess.BM.Battle;                   // CombatGate
using WkAccess.BM.Navigation;               // NavMenu
using WkAccess.BM.UI;                       // PlayerAttrMenu / ReviewMode
using b1.Plugins.GSInput;                   // EGSInputType（读"现在用的什么设备"）

namespace WkAccess.A11yMod.Patches;

/// <summary>棍式切换闸门（2026-10-04，用户需求）：手柄的**左/上/右 三个十字键**在**非战斗**时
/// 要"连续快速连按三下"才切棍式，战斗中恢复游戏原样（短按一下就切）。**一句播报都不加**——
/// 切成功游戏自己有音效（<c>EVT_hud_player_gunshi_qiehuan</c>，mod 从 2026-09-27 起就不念它）。
///
/// 由来：这三个键在 mod 里另有归属（右=交互物扫描、左=地标扫描、上=剧情导航菜单/长按退出），
/// 跑图时按它们是为了扫描，可游戏那头同一个键就是"切棍式"——按一下扫一下就顺手换了棍式，
/// 打架前才发现手里拿错了式子。用户 2026-10-04 的方案：非战斗要"刻意连按"，战斗里保持一手感。
/// <b>当天二改：两下 → 三下</b>。用户实机发现"连按两下"正好和 mod 的非战斗双击撞车——左/右十字
/// 双击本来就是"对应锁定目标的传送询问"（<c>NavMenu.OnLandmarkTeleportRequest</c> /
/// <c>OnInteractTeleportRequest</c>），于是切棍式的第二下会顺带弹出传送框。改成三下，
/// 与下键的召唤筋斗云（<see cref="CloudMoveGate"/>）同一套手势口径；并且为了让第三下真的救得回来，
/// 轮询线程那边把双击的传送询问**压后** <see cref="MultiPressInFlight"/> 落地再弹（见 XInputPoller）。
///
/// 拦在哪（照抄筋斗云闸门那套）：游戏自己的输入动作
/// <c>b1.BUIASwitchWeaponPoseBase.OnTriggerInputAction</c>——三个子类
/// （<c>Heavy</c>/<c>Prop</c>/<c>Poke</c> = 劈棍/立棍/戳棍）**都不 override 它**，
/// 只 override <c>GetStanceType()</c>，所以补丁挂在基类这一份上就正好覆盖这三键、
/// 不会牵连别的输入动作（这是能挂的前提，跟云键那条注释里的担心是同一件事）。
/// 它的原逻辑：GetOwner → 能不能收战斗输入 → <c>GetStanceType()</c> → <c>CanSwitchWeaponPose()</c>
/// → 成立就 <c>Evt_SwitchWeaponPoseByType.Invoke(stanceType)</c>。这里用前置补丁"放行/拦下"：
///   拦下（__result=false、不进原方法）= 不切棍式；放行 = 游戏原逻辑照跑，
///   "有没有学这个棍式 / 变身中 / 能不能收战斗输入"这些限制**全部照旧生效**，mod 一个都不绕过。
///
/// 为什么一次按键会进来两次：这个动作在数据库里对"按下沿"和"松开沿"各有一行描述
/// （<c>BGW_GameDB.GetDescByInputActionNameAndTriggerEvent</c> 按 ActionName+TriggerEvent 取行），
/// 于是同一下按键会调两次：一次 <c>Triggered</c>/<c>Started</c>（按下）、一次 <c>Completed</c>（松开），
/// 间隔就是按键时长（旧闸门实测 15~47ms）。两声都拦才真的不切（松开沿那下也在切棍式）。
/// 所以这里按"下"记账：<c>Completed</c> 归给正在进行的这一下（沿用它的判定），
/// 只有非 Completed 的调用才是新的一下（40ms 内算同一下的重复调用）。
///
/// 判定（逐键独立记账）：
///   ① 松开沿且这一下还在进行中（3 秒内）→ 沿用那一下的判定；
///   ② mod 的门开着（剧情菜单/传送确认/设置/回顾/属性菜单/输入型页面）→ 拦下（十字键归 mod）；
///   ③ 战斗中（<see cref="CombatGate"/>，脱战 1.5 秒粘滞）→ 放行，短按一下就切；
///   ④ 不是手柄（键盘 Z/X/C 等）→ 放行，键盘那三个键一个字不动；设备判定走
///      <c>BGW_EnhancedInputMgrV2.GetCurrentInputType()</c>（KeyFocusReclaim 同款读法）；
///   ⑤ 400ms 内按到第三下 → 放行切棍式；只按到第二下 → 拦下（等第三下）。
///   超时没按第三下就作废：不会"攒着半截手势"下次按一下突然生效。
///
/// 与轮询线程的握手（<see cref="GestureOpen"/> / <see cref="LastSwitchTick"/>）：手势进行中与刚切完的那一下，
/// XInputPoller 都不扫、不弹框（与下键招云同一套规矩：只听第 1 下的扫描结果 + 最后一下的切棍式音效）；
/// 非战斗双击左/右键本该立刻弹的"传送询问"则压后到手势落地再弹，第三下到了就整条作废。
///
/// 挂载方式与 <see cref="CloudMoveGate"/> 相同：目标类是 internal 且按名字找（编译期拿不到）。
/// 找不到目标类/方法/自己的 Prefix → 一条日志、什么都不挂，游戏里一切照旧。
/// 日志：**每次"按下沿"一行 Info**（松开沿不写、认不出的实例不写），核对脚本按 <c>[棍式闸门]</c> 捞。
/// </summary>
static class StanceSwitchGate
{
    const string BaseTypeName = "b1.BUIASwitchWeaponPoseBase";
    const string TargetMethodName = "OnTriggerInputAction";
    const string HeavyTypeName = "b1.BUIASwitchWeaponPoseHeavy";    // 劈棍
    const string PropTypeName = "b1.BUIASwitchWeaponPoseProp";      // 立棍
    const string PokeTypeName = "b1.BUIASwitchWeaponPosePoke";      // 戳棍

    /// <summary>同一下的重复调用去抖（旧闸门实测同一下会有 15~47ms 的第二次调用，这里取 40ms 只兜同拍重复）。</summary>
    const int DEDUP_MS = 40;
    /// <summary>连按窗口：相邻两下超过这个间隔就不算"连着按"（与 mod 手柄双击、筋斗云闸门同档 400ms）。</summary>
    const int MULTI_MS = 400;
    /// <summary>连按几下才放行（用户 2026-10-04 二改：三下，与召唤筋斗云同款手势）。</summary>
    const int PRESSES_NEEDED = 3;
    /// <summary>松开沿还算"这一下"的最长时间：按着不放超过 3 秒再松，那下松开沿当新的一下处理（=拦下）。</summary>
    const int HOLD_MAX_MS = 3000;

    /// <summary>一个键的记账（只在游戏线程读写；轮询线程只读 Count/LastPressAt 判断手势在不在进行中）。</summary>
    sealed class KeyState
    {
        /// <summary>最近一次"按下沿"（或只见到松开沿时的那次调用）的时刻，0=没有。</summary>
        public int LastPressAt;
        /// <summary>进行中的这一下的开始时刻（0=没有；只有按下沿才登记）。</summary>
        public int PressAt;
        /// <summary>进行中这一下的判定：true=放行。</summary>
        public bool Decision;
        /// <summary>连按计数（窗口内累加，超窗重新从 1 起）。</summary>
        public int Count;
    }

    /// <summary>三个键各自记账：0=劈棍、1=立棍、2=戳棍。</summary>
    static readonly KeyState[] _keys = { new KeyState(), new KeyState(), new KeyState() };
    static readonly string[] _keyNames = { "劈棍", "立棍", "戳棍" };

    static Type? _tHeavy;
    static Type? _tProp;
    static Type? _tPoke;

    /// <summary>最近一次"放行切棍式"的时刻（0=还没有）。轮询线程据此作废被压后的传送询问。</summary>
    static volatile int _lastSwitchAt;

    /// <summary>挂补丁（ModMain.Init 在 PatchAll 之后调用）。</summary>
    public static void Apply(Harmony harmony)
    {
        try
        {
            var type = FindType(BaseTypeName);
            if (type == null)
            {
                A11yLog.Warning($"[棍式闸门] 找不到 {BaseTypeName}，闸门未启用（游戏里一切照旧）");
                return;
            }
            var target = AccessTools.Method(type, TargetMethodName);
            if (target == null)
            {
                A11yLog.Warning($"[棍式闸门] 找不到 {BaseTypeName}.{TargetMethodName}，闸门未启用");
                return;
            }
            _tHeavy = FindType(HeavyTypeName);
            _tProp = FindType(PropTypeName);
            _tPoke = FindType(PokeTypeName);
            if (_tHeavy == null || _tProp == null || _tPoke == null)
            {
                A11yLog.Warning($"[棍式闸门] 三个式子类没找齐（劈={_tHeavy != null} 立={_tProp != null} 戳={_tPoke != null}），闸门未启用");
                return;
            }
            var prefix = AccessTools.Method(typeof(StanceSwitchGate), nameof(Prefix));
            if (prefix == null)
            {
                A11yLog.Warning("[棍式闸门] 找不到自身 Prefix，闸门未启用");
                return;
            }
            harmony.Patch(target, prefix: new HarmonyMethod(prefix));
            A11yLog.Info($"[棍式闸门] ✅ 已挂载：{TargetMethodName}（非战斗连按三下才切棍式；战斗中短按即可；键盘那三个键不受影响）");
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[棍式闸门] 挂载异常（闸门未启用）: {ex.Message}");
        }
    }

    /// <summary>找目标类：优先用"已有补丁打过的同一个程序集"（btlSvr.Main.dll），退一步全 AppDomain 按名字找。</summary>
    static Type? FindType(string name)
    {
        try
        {
            var t = typeof(BPS_PlayerInteractComp).Assembly.GetType(name, throwOnError: false);
            if (t != null) return t;
        }
        catch { }
        try { return AccessTools.TypeByName(name); }
        catch { return null; }
    }

    /// <summary>手势作废（守卫挡住 / 放行走原样时调）：别把半截手势带到下一次。
    /// 注意不清 <see cref="_lastSwitchAt"/>：那是"确实切过一次"的历史事实，轮询线程还要用它。</summary>
    static void Reset()
    {
        foreach (var k in _keys)
        {
            k.LastPressAt = 0;
            k.PressAt = 0;
            k.Decision = false;
            k.Count = 0;
        }
    }

    /// <summary>这一下是哪把式子（按实例的运行时类型分辨，不猜方向键）。认不出来返回 -1。</summary>
    static int KeyOf(object instance)
    {
        if (instance == null) return -1;
        var t = instance.GetType();
        if (t == _tHeavy) return 0;
        if (t == _tProp) return 1;
        if (t == _tPoke) return 2;
        return -1;
    }

    /// <summary>mod 的门开着吗（门开着时十字键归 mod，一律不许切棍式）。
    /// 口径与键盘侧 <c>KeyboardHotkeys.ModDoorOpen</c> 一致，另加属性菜单与游戏的输入型页面。</summary>
    static bool ModDoorOpen()
    {
        try
        {
            if (SettingsMenu.IsOpen || ReviewMode.IsOpen || PlayerAttrMenu.IsOpen) return true;
            if (NavMenu.CurrentMode != NavMenu.Mode.Idle) return true;
            return EnvironmentScanSpeaker.IsInputPageBlocked();
        }
        catch { return false; }   // 读不到就当没开：后面还有游戏自己的输入守卫兜着
    }

    /// <summary>现在用的是手柄吗（键盘那三个棍式键不受本闸门影响）。读不到按"不是"处理（=放行，绝不误拦）。</summary>
    static bool IsGamepad()
    {
        try { return BGW_EnhancedInputMgrV2.GetCurrentInputType() == EGSInputType.Gamepad; }
        catch { return false; }
    }

    /// <summary>最近一次"放行切棍式"的时刻（0=还没有；Environment.TickCount 口径）。轮询线程用。</summary>
    public static int LastSwitchTick => _lastSwitchAt;

    /// <summary>现在有没有"已经按到第 2 下、还在连按窗口内"的手势（=这一串很可能正按第三下切棍式）。
    /// <para>轮询线程用两处：① 非战斗双击左/右键本该立刻弹的"传送询问"要压后到它落地才弹
    /// （不然切棍式的第 2 下会顺带弹框——用户 2026-10-04 实测的冲突）；② 手势中间那一下不扫、不播报
    /// （与下键招云"第 2 下起静默"同款，第 1 下照常）。</para>
    /// <para>它只看"有没有"，不区分是哪把式子——哪个式子对应哪个十字方向，闸门这层看不出来（只认实例类型），
    /// 但轮询线程要的也正是"这一串是不是在手势里"，不需要方向。</para></summary>
    public static bool GestureOpen
    {
        get
        {
            int now = Environment.TickCount;
            for (int i = 0; i < _keys.Length; i++)
            {
                var k = _keys[i];
                if (k.Count >= 2 && k.LastPressAt != 0 && unchecked(now - k.LastPressAt) <= MULTI_MS) return true;
            }
            return false;
        }
    }

    /// <summary>棍式切换动作前置：非战斗只放行"连按三下的第三下"，其余拦掉（键还给 mod）。</summary>
    static bool Prefix(object __instance, ETriggerEvent TriggerEvent, ref bool __result)
    {
        try
        {
            int key = KeyOf(__instance);
            if (key < 0) return true;                     // 认不出的实例：绝不乱拦（多一份残留/新子类也不怕）

            var st = _keys[key];
            int now = Environment.TickCount;
            bool isRelease = TriggerEvent == ETriggerEvent.Completed;

            // ① 松开沿：属于"进行中的那一下"→ 沿用它的判定。
            //    必须先于守卫看：免得"按下时拦、松开时放"，那一松手反而把式子切了。
            if (isRelease && st.PressAt != 0 && unchecked(now - st.PressAt) <= HOLD_MAX_MS)
            {
                if (!st.Decision) { __result = false; return false; }
                return true;
            }

            // ② mod 的门开着：十字键归 mod（菜单里翻站/选确认框不该顺手换棍式）
            if (ModDoorOpen())
            {
                Reset();
                if (!isRelease) A11yLog.Info($"[棍式闸门] {_keyNames[key]}：mod 的门开着，拦下");
                __result = false;
                return false;
            }

            // ③ 战斗中：恢复游戏原样（短按一下就切，一手感不变）
            if (CombatGate.IsActive)
            {
                Reset();
                if (!isRelease) A11yLog.Info($"[棍式闸门] {_keyNames[key]}：战斗中，放行（短按即可）");
                return true;
            }

            // ④ 不是手柄（键盘 Z/X/C 等）：一律放行，键盘那三个键一个字不动
            if (!IsGamepad())
            {
                Reset();
                return true;
            }

            // ⑤ 同一下的重复调用（按下沿的重复、或只有松开沿的口子连调两次）：沿用这一下的判定，不计数。
            //    注意不重置 Count：手势计数归第 ⑥ 步，重复调用掺进来会把三下数成四下。
            if (st.LastPressAt != 0 && unchecked(now - st.LastPressAt) <= DEDUP_MS)
            {
                if (!isRelease) st.PressAt = now;         // 同一下的按下沿：把"这一下"的起点往后捎一点
                st.LastPressAt = now;
                if (!st.Decision) { __result = false; return false; }
                return true;
            }

            // ⑥ 新的一下：窗口内的第三下 → 放行切棍式；前两下 → 拦下（等第三下）
            st.Count = (st.LastPressAt != 0 && unchecked(now - st.LastPressAt) <= MULTI_MS) ? st.Count + 1 : 1;
            st.LastPressAt = now;
            st.PressAt = isRelease ? 0 : now;
            st.Decision = st.Count >= PRESSES_NEEDED;
            if (st.Decision)
            {
                st.Count = 0;                        // 手势完成，重新起算
                _lastSwitchAt = now;                 // 轮询线程据此静默这一下、并把压后的传送询问作废
                A11yLog.Info($"[棍式闸门] {_keyNames[key]}：第 {PRESSES_NEEDED} 下，放行切棍式");
                return true;
            }
            if (!isRelease) A11yLog.Info($"[棍式闸门] {_keyNames[key]}：第 {st.Count} 下，拦下（非战斗要连按三下）");
            __result = false;
            return false;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[棍式闸门] 判定异常，放行走原逻辑: {ex.Message}");
            return true;
        }
    }
}
