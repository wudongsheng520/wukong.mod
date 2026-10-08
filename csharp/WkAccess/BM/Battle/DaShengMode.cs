using System.Threading.Tasks;
using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Battle;

/// <summary>
/// 大圣模式常驻（2026-10-01 用户需求；方案见 <c>docs/大圣模式常驻-实施计划.md</c>）：
/// 设置菜单「战斗辅助」里多一个开关，开着的时候**不限地图、不限时长、不查六根**，
/// 只保留游戏自己那条准入 —— 穿齐那 5 件神珍大圣套（含如意金箍棒）。
///
/// ── 原理（反编译 b1.BUS_QiTianDaShengComp 实锤）──
/// 原版的三条限制全挤在一个私有小方法 <c>IsInHGSLevel()</c>（「我是不是在花果山」）上：
///   · 地图限制：它就是这个判断本身；
///   · 60 秒计时：<c>OnTickWithGroup</c> 里那段计时**整段包在 <c>if (!IsInHGSLevel())</c> 里** → 恒为 true 就永远进不去；
///   · 额外要六根：<c>CheckCanKeepDaShengMode()</c> 分两支，「在花果山」那一支**只查装备、不查六根**。
/// 所以补丁只做一件事：开关开着时让它回答「是」（见 A11yMod/Patches/QiTianDaSheng.cs）。
/// 本类只管三件事：开关真值、要不要提示「没穿齐」、补丁到底活没活（防被 JIT 内联绕过）。
///
/// ── 明确不做 ──
/// 不碰棍法输入、不改数值、不加 pak、不抢 ECS 组件；**准入判定仍然由游戏自己做**，
/// 本类的装备检查只用来决定要不要念那句提示，不参与放行。
///
/// ── 性能 ──
/// 补丁那条路每帧只多一层跳转 + 读一个 <see cref="Enabled"/>（静态 bool，纳秒级），
/// 不加任何轮询器/定时器；装备检查只在用户按开关那一刻跑一次。
/// 意外收益：原版在**非花果山**的大圣模式里每帧都要查一次配置表，补丁后那段被跳过，反而更省。
/// </summary>
public static class DaShengMode
{
    /// <summary>准入要求的那 5 件。来源：官方配置表 <c>FUStTransQiTianDaShengConfigDesc</c> 的
    /// <c>RelatedEquipIDList</c> 原文（两行配置完全一样）——
    /// 凤翅紫金冠 / 锁子黄金甲 / 点翠飞龙釬 / 藕丝步云履 / 如意金箍棒，全部是 6 神珍。
    /// 序章那套**同名凡品**（10501~10504）压根不在这个列表里，所以「要最高品阶」这条
    /// 已经被 ID 本身隐含，不需要再比品阶。</summary>
    static readonly int[] RequiredEquipIds = { 12001, 12002, 12003, 12004, 15002 };

    /// <summary>补丁真的被调用过（每次开开关后 2 秒内没等到它 = 大概率被 JIT 内联吃掉了）。</summary>
    static volatile bool _patchHit;

    /// <summary>开关真值。补丁每帧读它，默认关。</summary>
    static volatile bool _enabled;

    /// <summary>开关真值（只读）。默认关：重启后不接管任何东西。</summary>
    public static bool Enabled => _enabled;

    // 2026-10-08 清理：PatchHit 只读口全仓无人调（"补丁活没活"的校验在 VerifyAfterEnable 里
    // 直接读 _patchHit），已删；NotePatchHit 与 _patchHit 照旧。

    /// <summary>开关入口（设置菜单共用；落盘与「大圣模式：开启／关闭」那句播报由
    /// <c>SettingsRegistry.SetBool</c> 统一负责，这里不再重复念）。
    /// 开的时候顺手起一个一次性的校验任务：先看套装齐没齐，再看补丁活没活。</summary>
    public static void SetEnabled(bool on)
    {
        _enabled = on;
        if (!on) return;
        VerifyAfterEnable();
    }

    /// <summary>冷启动/热重载时把 WkConfig.json 里的值贴回来（2026-10-01 修）——**只设真值，不跑校验**。
    ///
    /// 为什么必须和 <see cref="SetEnabled"/> 分开：那两句提示（「需完整大圣套装」「大圣模式不可用（已跳过）」）
    /// 是给"用户此刻在菜单里按开"准备的，判据都要求**人已经在关卡里**（读得到身上装备、游戏那个组件真在 tick）。
    /// 而贴配置发生在进游戏之前（主菜单 / 启动加载条），于是每次开游戏都误报两声：
    ///   ① 250ms 后 `GSG.GamePlayer == null` → <see cref="IsSetComplete"/> 返回"不齐" → 念「需完整大圣套装」；
    ///   ② 2 秒后补丁当然没被调用过 → 念「大圣模式不可用（已跳过）」，还把开关说成无效（其实人压根不在关卡里）。
    /// 实机日志（2026-09-30 11:25，用户报"一进游戏/出加载条就播这句"）：
    ///   Init 11:24:59.320 → 贴配置 11:25:03.400 → 11:25:05.751 打出「补丁已挂但 2 秒内从未被调用」。
    /// 贴配置这条路本来就不播报（见 <c>SettingsRegistry.ApplyLoaded</c>），提示只在用户手按开关时才该出现。</summary>
    public static void ApplyFromConfig(bool on) => _enabled = on;

    /// <summary>补丁命中留痕（游戏线程每个大圣模式判定都会调，稳态只多一次 volatile 读）。</summary>
    public static void NotePatchHit()
    {
        if (_patchHit) return;
        _patchHit = true;
        A11yLog.Info("[大圣模式] 补丁已命中 IsInHGSLevel");
    }

    /// <summary>身上是不是真有那 5 件（**只用来决定要不要念「需完整大圣套装」**）。
    /// **必须在游戏线程调用**。读不到（不在游戏里 / 玩家对象还没建好 / 字段形态变了）
    /// 一律当「不齐」—— 宁可多提示一次，也绝不误报「已开启」。</summary>
    public static bool IsSetComplete()
    {
        try
        {
            if (GSG.GamePlayer == null) return false;
            var wearList = GSG.GamePlayer.Actor.Wear.EquipList.ValueList;
            if (wearList == null) return false;
            foreach (var want in RequiredEquipIds)
            {
                bool found = false;
                foreach (var worn in wearList)
                {
                    // 武器也在 EquipList 里（EquipPosition.Weapon），所以如意金箍棒查得到
                    if (worn != null && worn.Id == want) { found = true; break; }
                }
                if (!found) return false;
            }
            return true;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[大圣模式] 读身上装备失败，按「不齐」处理: {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    // ── 开开关后的一次性校验（不是轮询，跑完就结束）────────────────────────────
    // 只做两件事，都必须等一小会儿才有意义：
    //  · 套装提示要**排在**设置菜单那句「大圣模式：开启」后面（那句是 SetBool 同步念的），
    //    所以等 250ms 再开口，免得两句话打架；
    //  · 「补丁活没活」只能等游戏真去调那个方法才知道 —— 等下给两个游戏帧的时间。

    /// <summary>等菜单念完「大圣模式：开启」再补提示的间隔。</summary>
    const int SET_HINT_DELAY_MS = 250;

    /// <summary>开开关后等多久还没等到补丁命中，就认定它没生效。</summary>
    const int PATCH_ALIVE_DELAY_MS = 2000;

    static void VerifyAfterEnable()
    {
        try
        {
            Task.Run(async () =>
            {
                try
                {
                    // ① 没穿齐就补一句「需完整大圣套装」。
                    //    注意：开关**仍然是开**——回头穿上套装，游戏下一帧自己就会变（那一刻不播，用户第 3 条决定）。
                    await Task.Delay(SET_HINT_DELAY_MS);
                    if (!_enabled) return;
                    FThreading.RunOnGameThread(() =>
                    {
                        try
                        {
                            if (!_enabled) return;          // 用户已经关掉了 / 热重载过了
                            // 不在关卡里（主菜单/加载条）读不到身上装备，这时候说"不齐"是误报 —— 直接闭嘴（2026-10-01 修）
                            if (!GameState.IsInGame) return;
                            if (IsSetComplete()) return;
                            A11yTolk.Speak("需完整大圣套装", interrupt: false, bypassSuppress: true);
                        }
                        catch { }
                    });

                    // ② 补丁从未命中 = 那个方法太短，被 JIT 内联进调用处了（实施计划 6.1 风险 1）。
                    //    这时开关是"空转"的，必须让用户知道，而不是干等一个没反应的功能。
                    await Task.Delay(PATCH_ALIVE_DELAY_MS);
                    if (!_enabled || _patchHit) return;
                    FThreading.RunOnGameThread(() =>
                    {
                        try
                        {
                            if (!_enabled || _patchHit) return;
                            // "两秒没被调用"只有在关卡里才说明补丁没生效：主菜单/启动加载条上
                            // 游戏根本不跑那套判定，这时下结论就是误报（2026-10-01 修）
                            if (!GameState.IsInGame) return;
                            A11yLog.Warning("[大圣模式] 补丁已挂但 2 秒内从未被调用 —— 可能被 JIT 内联绕过，"
                                            + "开关实际无效（见 docs/大圣模式常驻-实施计划.md 6.1 风险 1 / 6.3 备选方案乙）");
                            A11yTolk.Speak("大圣模式不可用（已跳过）", interrupt: true, bypassSuppress: true);
                        }
                        catch { }
                    });
                }
                catch { }
            });
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[大圣模式] 校验任务启动失败: {ex.GetType().Name}: {ex.Message}");
        }
    }
}
