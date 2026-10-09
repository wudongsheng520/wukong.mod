using System.Text.RegularExpressions;
using BtlB1;
using WkAccess.A11y;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 手柄「输入类型」识别（2026-10-06 用户要求"类型一/类型二都要能切，mod 自己认当前是哪档"）。
/// <para>游戏设置里的「输入类型」只有两档（<c>ECustomizedInputType</c>：<c>None/TypeA/TypeB</c>，
/// 设置界面的 ConfigId = <c>(int)Type - 1</c>，见 <c>B1UI.GSUI.DSSettingInput</c>）：
/// <b>类型一</b>（<c>TypeA</c>，资产里 MH 那套映射：面键攻击、RT 交互）、
/// <b>类型二</b>（<c>TypeB</c>，DS 那套：肩键攻击、X 交互）——
/// mod 2026-10-06 之前只支持类型二（<c>release\操作键位说明.txt</c> 那句"手柄【仅限输入类型二】"就是它）。
/// 两档的差异只落在少数几个键上，<see cref="XInputPoller"/> 顶部注释列了 mod 侧按类型分叉的三处。</para>
/// <para><b>权威来源</b>：<c>BGW_SettingMgrV2.Get(ctx).EnhancedInput.CustomizedInputType</c> ——
/// 游戏自己在设置界面切的就是这个值（<c>b1.FInputSettingTracker.FGamepadTracker.ToggleCustomizedInputType</c>）；
/// 它也可能还是 <c>None</c>（设置还没载入，游戏自己会退回资产默认值 TypeA）。
/// 读它要碰 UE 对象 → 只能在游戏线程读，所以由 <see cref="RefreshNow"/> 在
/// <c>FGamepadTracker.Apply()</c> 的后置钩子里刷新（2026-10-10 §四.5·5.3 之前是每秒巡检），结果缓存在这里。</para>
/// <para><b>兜底</b>：存档 <c>%LOCALAPPDATA%\b1\Saved\Config\Windows\GameUserSettings.ini</c> 里
/// <c>UISettingData=(…("GamepadInputType","0")…)</c>（0=类型一、1=类型二，与设置界面的 ConfigId 同源）。
/// 纯文件读，任何线程都能调，只在"游戏对象还没读到"之前用（主菜单/加载阶段），
/// 见 <see cref="LoadFallbackFromIni"/>。</para>
/// <para><b>两路都读不到时按类型二算</b>：那是 mod 一直支持的那档，识别失败不该把老用户的手感搞乱。</para>
/// </summary>
public static class GamepadScheme
{
    // 2026-10-11 清理：这里原来有一个 TRIGGER_THRESHOLD 常量（供已删除的每秒 GamepadScheme.Poll
    // 判扳机用），全仓零引用——扳机阈值现在只有 XInputPoller 里那一份（那边读 bLeftTrigger/bRightTrigger）。

    // 0 = 还没从游戏对象读到过；1 = 类型一（TypeA）；2 = 类型二（TypeB）
    static volatile int _kind;
    static int _iniKind;          // 启动时从存档 ini 读到的兜底档位（0 = 没读到）

    /// <summary>当前是不是类型一（MH 那套：RT 交互 + RT 是法术/技能组合键）。</summary>
    public static bool IsTypeA => Kind() == 1;

    // 2026-10-08 清理：IsTypeB／CurrentKind 两个只读口全仓无人调（判定一律走 IsTypeA 与
    // Describe(kind)），已删；Kind() 仍是唯一档位来源。

    static int Kind()
    {
        int k = _kind;
        if (k != 0) return k;
        k = _iniKind;
        return k != 0 ? k : 2;   // 两路都没读到 → 按类型二（老口径）
    }

    /// <summary>档位的可读说法（日志/排查用）：连"这档跟 mod 有关的键是哪几个"一起说清。</summary>
    public static string Describe(int kind)
        => kind == 1
            ? "类型一（交互键=RT，法术/技能/法宝的组合键=RT，播报状态=RB 疾奔键，LT 只做棍花/技能）"
            : "类型二（交互键=X，法术/技能组合键=LT，播报状态=X）";

    /// <summary>启动时调一次（任何线程都行）：先按存档 ini 定下兜底档位，
    /// 免得"刚进游戏头一秒"（游戏对象还没读到）mod 用错口径。</summary>
    public static void LoadFallbackFromIni()
    {
        try
        {
            var path = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "b1", "Saved", "Config", "Windows", "GameUserSettings.ini");
            if (!File.Exists(path)) return;

            // UISettingData=(("MainDisplay", "0"),…,("GamepadInputType", "1"),("GamepadInputSwitch", "0"),…)
            var m = Regex.Match(File.ReadAllText(path), "\\(\"GamepadInputType\"\\s*,\\s*\"(\\d+)\"\\)");
            if (!m.Success) return;

            _iniKind = m.Groups[1].Value == "0" ? 1 : 2;
            A11yLog.Info($"[输入类型] 存档兜底：{Describe(_iniKind)}");
        }
        catch (Exception ex)
        {
            A11yLog.Debug($"[输入类型] 存档兜底读取失败（不致命，游戏对象那条路照走）: {ex.Message}");
        }
    }

    /// <summary>游戏线程调（<b>2026-10-10 性能改造 §四.5·5.3：不再是每秒巡检，改由游戏通知触发</b>——
    /// <c>FInputSettingTracker.FGamepadTracker.Apply()</c> 后置补丁调用本方法，见
    /// <c>A11yMod\Patches\FInputSettingTracker.cs</c>）。游戏里两个写路径
    /// （<c>ResumeToDefault</c> :652-657 与 <c>ToggleCustomizedInputType</c> :659-671）都是
    /// "先改 <c>SettingMgr.EnhancedInput.CustomizedInputType</c>、再调 <c>Apply()</c>"，
    /// 而后置补丁一定看到新档位 → 当拍换口径。
    /// 读一次权威值；档位变了留一行 Info 日志（用户听感变化时能对上）。</summary>
    public static void RefreshNow()
    {
        try
        {
            var ctx = GSG.Context;
            if (ctx == null) return;   // 主菜单/加载中：保持上一次的判定
            var live = BGW_SettingMgrV2.Get(ctx)?.EnhancedInput?.CustomizedInputType;
            int kind = live == ECustomizedInputType.TypeA ? 1
                     : live == ECustomizedInputType.TypeB ? 2
                     : 0;   // None（还没载入）→ 不猜，保持上一档
            if (kind == 0) return;

            if (_kind != kind)
            {
                _kind = kind;
                A11yLog.Info($"[输入类型] 识别为 {Describe(kind)}");
            }
        }
        catch (Exception ex)
        {
            A11yLog.Debug($"[输入类型] 读取失败（保持上一次判定）: {ex.Message}");
        }
    }
}
