using WkAccess.A11y;
using WkAccess.BM.Navigation;

namespace WkAccess.A11yMod.Patches;

/// <summary>
/// 手柄「输入类型」（类型一/类型二）的档位识别（2026-10-10 性能改造 §四.5·5.3）。
///
/// <para><b>原来</b>：XInputPoller 的 33ms 循环每 30 拍（≈1 秒）投一趟
/// <c>GamepadScheme.Poll</c> 到游戏线程读权威档位——切一档最迟一秒才换口径。</para>
///
/// <para><b>现在</b>：挂 <c>FInputSettingTracker.FGamepadTracker.Apply()</c> 后置。反编译实锤
/// （<c>b1\FInputSettingTracker.cs</c>）：两个写路径
/// <c>ResumeToDefault()</c>（:652-657）与 <c>ToggleCustomizedInputType(...)</c>（:659-671）
/// 都是<b>先改</b> <c>SettingMgr.EnhancedInput.CustomizedInputType</c>、<b>再调</b> <c>Apply()</c>；
/// <c>Apply()</c>（:598-626）体内只<b>读</b>该值（读点 :617）→ 后置补丁一定看到新档位。</para>
///
/// <para><b>为什么显式指定嵌套类型</b>：同一个文件里有<b>两个</b> <c>Apply()</c>——
/// <c>:400 public void Apply()</c> 属于 <c>FKeyboardTracker</c>（键鼠那套，与本项无关），
/// 要挂的是 :598 那个 <c>FGamepadTracker.Apply</c>（嵌套类 :476）。
/// 另有四个调用者（构造 :575、ResumeToDefault :656、ToggleCustomizedInputType :669、
/// ToggleDetailGamepadInput :719），都会顺带刷新一次，无害（幂等、只读一次）。</para>
///
/// <para>挂法照 <see cref="WeaponBuildPatch"/>：自己 try/catch，挂不上只写一行警告。
/// 注意：本项<b>没有</b>退路（用户 2026-10-10 明确"不用兜底"）——挂不上时档位就停在
/// 启动 ini 兜底那一档，日志里会点名。</para>
/// </summary>
internal static class InputSettingTrackerPatch
{
    /// <summary>钩子是否挂上了。</summary>
    public static bool Mounted { get; private set; }

    /// <summary>挂补丁（ModMain.Init 在 PatchAll 之后调用）。</summary>
    public static void Apply(Harmony harmony)
    {
        Mounted = HookApply(harmony);
        A11yLog.Info(Mounted
            ? "[输入类型] ✅ 已挂 FGamepadTracker.Apply（切档当拍换口径，不再每秒巡检）"
            : "[输入类型] ⚠ FGamepadTracker.Apply 没挂上 → 档位只按启动时的存档兜底那一档，"
              + "设置里切档要重进游戏才生效（把上面那行日志发我）");
    }

    static bool HookApply(Harmony harmony)
    {
        try
        {
            var target = AccessTools.Method(typeof(FInputSettingTracker.FGamepadTracker), "Apply", Type.EmptyTypes);
            if (target == null)
            {
                A11yLog.Warning("[输入类型] 找不到 FGamepadTracker.Apply（无参私有方法）");
                return false;
            }
            var postfix = AccessTools.Method(typeof(InputSettingTrackerPatch), nameof(H_Apply));
            if (postfix == null)
            {
                A11yLog.Warning("[输入类型] 找不到自身 H_Apply");
                return false;
            }
            harmony.Patch(target, postfix: new HarmonyMethod(postfix));
            A11yLog.Info("[输入类型] ✅ 已挂：FInputSettingTracker.FGamepadTracker.Apply()");
            return true;
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[输入类型] 挂 FGamepadTracker.Apply 异常: {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    /// <summary>Apply() 跑完（新档位已写进 SettingMgr）→ 立刻重读一次权威值。</summary>
    static void H_Apply() => GamepadScheme.RefreshNow();
}
