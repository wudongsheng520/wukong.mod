using System.Threading.Tasks;
using b1.Plugins.GSInput;   // EGSInputType（判"这一下是手柄还是键鼠"用）
using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.A11yMod;
using WkAccess.BM.Battle;
using WkAccess.BM.Navigation;

namespace WkAccess.A11yMod.Patches;

/// <summary>筋斗云闸门（2026-09-19 用户方案 A，当日三改）：把游戏"召唤筋斗云"这个按键动作接管过来，
/// 只认"连按三下下键"这一种手势，其余下键一律拦下还给 mod（扫怪/锁怪）。
///
/// 由来：第六章十字键"下"=召唤筋斗云，而 mod 的扫怪/锁怪也在这键上 → 跑图按一下就飞起来。
/// 现在：单击下键=扫怪、长按=锁怪（一个字没改，跟手度不变），**连按三下下键=上云/落云**。
/// 一改是"双击"；三改按用户要求改成"三击"——双击太容易跟"快速翻两个怪"撞车，三击更刻意。
///
/// 拦在哪：游戏自己那层 C# 输入动作 b1.BUIAToggleCloudMove（跟切棍式那三个同一家族）。
/// 它的 OnTriggerInputAction 干完一堆检查（不在Boss挑战、角色是悟空、有筋斗云道具、能收战斗输入）
/// 之后只发一个 Evt_ToggleCloudMove 事件。这里用前置补丁"放行/拦截"：
///   - 前两下：记账 + 拦下（键还给 mod）；
///   - 400ms 内的第三下：放行，让游戏原逻辑自己跑（禁飞区/冷却/道具/战斗限制全都保留，
///     所以 mod 不需要自己调招云接口，也就不存在绕过游戏限制的风险）；
///   - 战斗中 / 菜单打开时 / 锁着"还活着"的怪 → 一律拦（那几种情况连按下键另有归属）。
///
/// 2026-09-20 反编译 BtlSvr.Main.dll 复核（结论：挂载点是**安全的**，别再怀疑）：
///   `internal class BUIAToggleCloudMove : BUInputActionTemplate` **自己 override 了**
///   OnTriggerInputAction，不是继承基类那一份——所以补丁只影响"招云"这一个输入动作，
///   不会牵连其它按键（这点很关键：若它没 override，按名字拿到的是基类方法，一挂就全键遭殃）。
///   原方法顺序：BossRush 直接 false → owner 必须是 ResID==10 的 BGCCharacterCS →
///   GetUnPersistentReadOnlyData&lt;BUC_CloudMoveData&gt;(character) 非空 →
///   CloudMoveItemId&gt;0 时用 character.GetController() 查 RoleDataHelper.HasItem →
///   最后才 Evt_ToggleCloudMove.Invoke()。这些限制在本闸门放行后**全部照旧生效**。
/// 为什么云键可以按"次数"判定：这个动作一次按键只会被调一次（否则游戏自己上云会瞬间上下云，
/// 早就坏了），所以"三次调用=三次按键"，三击判定天然成立；另加 DEDUP_MS 去抖兜底
/// （切棍式那边实测出现过同一下 15~47ms 的重复调用，云键同族，防一手）。
///
/// <b>2026-11-28 增加"只对手柄生效"这道分流</b>（玩家反馈：第六章用键盘召唤筋斗云要连按三次才上云；
///   用户判断「闸门用在手柄上没问题，但不应该用在键盘上」——判断正确，实锤在输入映射上）：
///   ① 根因：`IMC_Ride` 里 <b>键盘 `G` 与 `Gamepad_DPad_Down` 绑的是同一个动作</b>
///      `IA_B1RideMount`（`E:\mod\_tools\out-imc\IMC_Ride.json` 两条 Mapping，只有 `Key` 不同），
///      所以键盘按一下 `G` 与手柄按一下十字键下，走的是同一条 C# 输入动作 → 本闸门把键盘也一起拦了。
///   ② 但两边的冲突面完全不同：手柄十字键下同时是 mod 的扫怪/锁怪（不拦就会跑图一按就飞），
///      键盘那边 mod 的扫描是 `O`/`U`/`I`、锁定是回车、传送是 `Shift+回车`——**一根键都不重合**
///      （`G` 上 mod 一个绑定都没有，2026-10-15 已把"报锁定目标血量"从 `G` 挪到 `Y`）。
///      所以手势只该管手柄，键盘按一下就该走游戏原逻辑。
///   ③ 判据用游戏自己的"最近一次输入设备" `BGW_EnhancedInputMgrV2.GetCurrentInputType()`
///      （= `FInputTypeTracker.CurInputType`，由 `UInputPreProcEvent.OnInputTrigger` 在按键预处理里翻，
///      Slate 预处理早于 Enhanced Input 触发动作，所以这一下按的是哪个设备当场就能读到；不新增轮询）。
///   ④ 键鼠这一路**照旧播报**"上云/落云"（盯云状态的 `WatchCloudToggle` 同一份），否则键盘玩家丢了这句反馈；
///      并且**照旧保留 80ms 去抖**——这个动作"同一下会连调两声"是同族实测过的毛病，两声都放行会
///      上云紧接着落云（只是键鼠不记账、不需要三下）。
///
/// 静默（用户定的规矩）：连按手势**从第 2 下起静默**——只听第 1 下的扫怪结果 + 最后一下的上云/落云。
/// XInputPoller 在松开沿调 ConsumeCloudPress() 领牌子，领到就跳过那一下的扫怪播报。
///
/// 播报：放行后盯着云状态（EBGUSimpleState.CloudMove，mod 里 InvisibleMonitor 同款读法），
/// 状态一翻就念"上云/落云"；2.5 秒没动静念一句"没上云/没下云"（禁飞区/冷却中）。
/// 注意游戏机制：召唤/落云动画播完状态才翻，所以播报天然带一点延迟，不是 bug。
///
/// 挂载方式：目标类是 internal，编译期拿不到 → 按名字找类型挂补丁；
/// 找不到就什么都不做（游戏里一切照旧），只写日志。
/// </summary>
static class CloudMoveGate
{
    const string TargetTypeName = "b1.BUIAToggleCloudMove";
    const string TargetMethodName = "OnTriggerInputAction";
    const int MULTI_MS = 400;        // 连按窗口：相邻两下的间隔上限（与 mod 双击同档）
    const int DEDUP_MS = 80;         // 同一下的重复调用去抖（实测同一下会连调两声，间隔 15~47ms）
    const int PRESSES_NEEDED = 3;    // 连按几下才放行（用户定的三击手势）
    const int SKIP_SCAN_MS = 600;    // 放行后多久内、轮询线程该把这一下当"招云"而不是扫怪
    const int WATCH_MS = 2500;       // 放行后盯云状态多久（等召唤/落云动画播完）
    const int WATCH_STEP_MS = 120;

    /// <summary>本轮已连按几下（0=没有进行中的手势）。只在游戏线程读写。</summary>
    static int _pressCount;
    /// <summary>上一下按下时刻。</summary>
    static int _lastPressAt;
    /// <summary>最近一次"该掐掉扫怪"的时刻（0=没有）：手势的第 2 下与放行的第 3 下各挂一次，
    /// 轮询线程在松开沿一次性消费。</summary>
    static int _suppressAt;
    /// <summary>上面那一次是不是"放行的招云那下"（false = 手势中间那下）。</summary>
    static bool _suppressIsFire;
    /// <summary>看门循环代际：每次招云/落云递增，旧循环看到代际变了就自行退出。</summary>
    static int _watchSeq;

    /// <summary>挂补丁（ModMain.Init 在 PatchAll 之后调用）。</summary>
    public static void Apply(Harmony harmony)
    {
        try
        {
            var type = FindTargetType();
            if (type == null)
            {
                A11yLog.Warning($"[CloudMoveGate] 找不到 {TargetTypeName}，筋斗云闸门未启用（游戏里一切照旧）");
                return;
            }
            var target = AccessTools.Method(type, TargetMethodName);
            if (target == null)
            {
                A11yLog.Warning($"[CloudMoveGate] 找不到 {TargetTypeName}.{TargetMethodName}，筋斗云闸门未启用");
                return;
            }
            var prefix = AccessTools.Method(typeof(CloudMoveGate), nameof(Prefix));
            if (prefix == null)
            {
                A11yLog.Warning("[CloudMoveGate] 找不到自身 Prefix，筋斗云闸门未启用");
                return;
            }
            harmony.Patch(target, prefix: new HarmonyMethod(prefix));
            A11yLog.Info("[CloudMoveGate] ✅ 已挂载：手柄连按三下下键=上云/落云（单击扫怪、长按锁怪不受影响）；"
                         + "键鼠（G）不套手势、按一下就放行");
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[CloudMoveGate] 挂载异常（筋斗云闸门未启用）: {ex.Message}");
        }
    }

    /// <summary>找目标类：优先用"已有补丁打过的同一个程序集"（btlSvr.Main.dll），退一步全 AppDomain 按名字找。</summary>
    static Type? FindTargetType()
    {
        try
        {
            var t = typeof(BPS_PlayerInteractComp).Assembly.GetType(TargetTypeName, throwOnError: false);
            if (t != null) return t;
        }
        catch { }
        try { return AccessTools.TypeByName(TargetTypeName); }
        catch { return null; }
    }

    /// <summary>手势作废（守卫挡住时调）：计数清零，别把半截手势带到下一次。</summary>
    static void ResetGesture()
    {
        _pressCount = 0;
        _suppressAt = 0;
        _suppressIsFire = false;
    }

    /// <summary>轮询线程用：这一下下键松开是不是"连按招云手势"的一部分（第 2 下或第 3 下）→ 是就跳过扫怪。
    /// isCloudFire 区分是"放行的招云那下"（true，可以顺带掐掉前一下挂起的叮声/念词）
    /// 还是"手势中间那下"（false，**不许**掐——用户要的是"只听第 1 下的扫怪 + 最后一下的上云"，
    /// 中间那下把第 1 下的播报掐了，就变成什么都没听见）。
    /// 一次性消费——同一个记录只跳过一次扫怪。</summary>
    public static bool ConsumeCloudPress(out bool isCloudFire)
    {
        isCloudFire = false;
        int at = _suppressAt;
        if (at == 0) return false;
        _suppressAt = 0;
        bool fire = _suppressIsFire;
        _suppressIsFire = false;
        if (Environment.TickCount - at > SKIP_SCAN_MS) return false;   // 太久以前的事，跟这一下无关
        isCloudFire = fire;
        A11yLog.Debug($"[CloudMoveGate] 下键连按招云：跳过本次扫怪（{(fire ? "放行的第 3 下" : "手势中间那下")}）");
        return true;
    }

    /// <summary>游戏自己记的"最近一次输入设备"（<c>BGW_EnhancedInputMgrV2.GetCurrentInputType()</c>
    /// → <c>FInputTypeTracker.CurInputType</c>，由 <c>UInputPreProcEvent.OnInputTrigger</c> 在按键预处理
    /// 阶段就翻好，早于输入动作触发；**不是轮询，是就地读一个静态属性**）。
    /// 只有明确是 <c>Gamepad</c> 才算手柄：键鼠与 <c>None</c>（非 Windows 平台）都按"不是手柄"放行
    /// ——键盘上这根键是游戏自己的 `G`，mod 一根都没占，放行最多回到游戏原样，不会卡住任何流程。
    /// 只有读设备本身抛异常时退回"按手柄处理"（这个读属性不会抛，属于真出意外）：
    /// 宁可键盘要三下，也别让手柄十字键下在跑图时一下就把云招起来。</summary>
    static EGSInputType CurrentInputType()
    {
        try { return BGW_EnhancedInputMgrV2.GetCurrentInputType(); }
        catch (Exception ex)
        {
            A11yLog.Warning($"[CloudMoveGate] 读输入设备失败，按手柄处理: {ex.Message}");
            return EGSInputType.Gamepad;
        }
    }

    /// <summary>招云动作前置：只放行"连按三下的第三下"，其余一律拦掉（键还给 mod）。</summary>
    static bool Prefix(ref bool __result)
    {
        try
        {
            // ★ 键鼠不套手势（2026-11-28）：键盘 G 与手柄十字键下是同一个动作 IA_B1RideMount，
            // 但键盘跟 mod 的扫怪/锁怪一根键都不重合 → 按一下就交给游戏原逻辑（播报照旧）。
            var device = CurrentInputType();
            if (device != EGSInputType.Gamepad)
            {
                ResetGesture();   // 别把半截手柄手势留给下一次
                // 同一下的重复调用照旧去抖：这个动作"同一下会连调两声"是切棍式那边实测过的同族毛病
                // （间隔 15~47ms）。放行后两声都会翻一次云状态 → 上云紧接着落云，所以第二声必须拦。
                // 尺子与手柄那条同一把（DEDUP_MS），只是不记账、不需要三下。
                int nowKb = Environment.TickCount;
                if (_lastPressAt != 0 && nowKb - _lastPressAt < DEDUP_MS)
                {
                    A11yLog.Info($"[CloudMoveGate] 键鼠招云 {nowKb - _lastPressAt}ms 内的重复调用，去抖不计");
                    __result = false;
                    return false;
                }
                _lastPressAt = nowKb;
                if (TryReadOnCloud(out bool kbBefore))
                {
                    A11yLog.Info($"[CloudMoveGate] 键鼠触发招云（设备={device}）→ 不套三击手势，直接放行");
                    WatchCloudToggle(kbBefore);
                }
                else
                {
                    A11yLog.Info($"[CloudMoveGate] 键鼠触发招云（设备={device}）→ 直接放行（云状态读不到，本次不播报）");
                }
                return true;
            }

            // 菜单/传送确认开着：十字键归 mod（菜单里装聋），不给招云
            if (NavMenu.CurrentMode != NavMenu.Mode.Idle)
            {
                ResetGesture();
                __result = false;
                return false;
            }
            // 输入型页面（背包/修行/设置等）：不招云
            if (EnvironmentScanSpeaker.IsInputPageBlocked())
            {
                ResetGesture();
                __result = false;
                return false;
            }
            // 战斗中不招云：游戏自己也会拒并弹提示，这里先拦住，免得误按出声
            if (CombatGate.IsActive)
            {
                ResetGesture();
                __result = false;
                return false;
            }
            // 锁着"还活着的怪" → 这一下双击归"怪物传送询问"（用户 2026-09-19 选的方案 A：这条不改），云不放行。
            // 锁的目标已经死了/没了 → 让位给招云（不然打完一只小怪就飞不起来了）
            if (NavMenu.EnemyLockUsable)
            {
                ResetGesture();
                __result = false;
                return false;
            }

            int now = Environment.TickCount;

            // 同一下的重复调用去抖：不计数、也不刷新"上一下"时刻。
            // 注意**不能**写成 `_pressCount > 0 && …`：放行后计数已清零，那种写法会把
            // "第 3 下的重复调用"当成新手势的第 1 下，下一次真三击只需再按两下 → 提前招云。
            if (_lastPressAt != 0 && now - _lastPressAt < DEDUP_MS)
            {
                A11yLog.Info($"[CloudMoveGate] 下键 {now - _lastPressAt}ms 内的重复调用，去抖不计");
                __result = false;
                return false;
            }

            _pressCount = (_pressCount > 0 && now - _lastPressAt <= MULTI_MS) ? _pressCount + 1 : 1;
            _lastPressAt = now;

            if (_pressCount >= PRESSES_NEEDED)
            {
                // 第三下：放行，让游戏原逻辑跑（禁飞区/冷却/道具/战斗限制全保留）
                _pressCount = 0;          // 手势完成，重新起算
                _suppressAt = now;        // 这一下的松开不扫怪
                _suppressIsFire = true;   // 而且这一下就是"招云那下"，可以掐掉前一下挂起的播报
                if (TryReadOnCloud(out bool before))
                {
                    A11yLog.Info($"[CloudMoveGate] 连按三下：放行招云/落云（当前在云上={before}）");
                    WatchCloudToggle(before);
                }
                else
                {
                    A11yLog.Info("[CloudMoveGate] 连按三下：放行招云/落云（云状态读不到，本次不播报）");
                }
                return true;
            }

            // 未满三下：拦下（键还给 mod）。第 1 下照常扫怪；从第 2 下起进入手势，松开沿也该静默
            _suppressAt = (_pressCount >= 2) ? now : 0;
            _suppressIsFire = false;
            if (_pressCount >= 2)
                A11yLog.Info($"[CloudMoveGate] 下键第 {_pressCount} 下：继续拦（满三下才招云）");
            __result = false;
            return false;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[CloudMoveGate] 判定异常，放行走原逻辑: {ex.Message}");
            return true;
        }
    }

    /// <summary>读"现在在不在云上"（必须在游戏线程调）。读不到（玩家没就绪）返回 false。</summary>
    static bool TryReadOnCloud(out bool onCloud)
    {
        onCloud = false;
        try
        {
            var p = WkUtils.GetControlledPawn();
            if (p == null || p.IsDestroyed) return false;
            onCloud = BGUFunctionLibraryCS.BGUHasUnitSimpleState(p, EBGUSimpleState.CloudMove);
            return true;
        }
        catch { return false; }
    }

    /// <summary>放行之后盯云状态：翻了就念"上云/落云"，2.5 秒没翻念"没上云/没下云"。
    /// 游戏机制：召唤/落云动画播完状态才翻，所以播报天生带一点延迟。</summary>
    static void WatchCloudToggle(bool before)
    {
        int seq = ++_watchSeq;
        Task.Run(async () =>
        {
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (sw.ElapsedMilliseconds < WATCH_MS && seq == _watchSeq)
                {
                    await Task.Delay(WATCH_STEP_MS);
                    FThreading.RunOnGameThread(() =>
                    {
                        try
                        {
                            if (seq != _watchSeq) return;
                            if (!TryReadOnCloud(out bool now) || now == before) return;
                            _watchSeq++;   // 收工（同时作废可能存在的旧循环）
                            A11yLog.Info($"[CloudMoveGate] 云状态翻转: {before} → {now}");
                            A11yTolk.Speak(now ? "上云" : "落云", interrupt: true);
                        }
                        catch { }
                    });
                }
                // 2.5 秒没翻：多半是禁飞区/冷却中，给一句短反馈（读不到状态就不吭声）
                if (seq == _watchSeq)
                {
                    _watchSeq++;
                    A11yLog.Info($"[CloudMoveGate] 招云后 {WATCH_MS}ms 云状态没翻（禁飞区/冷却/其它限制）");
                    FThreading.RunOnGameThread(() => A11yTolk.Speak(before ? "没下云" : "没上云", interrupt: true));
                }
            }
            catch (Exception ex) { A11yLog.Warning($"[CloudMoveGate] 云状态看门异常: {ex.Message}"); }
        });
    }
}
