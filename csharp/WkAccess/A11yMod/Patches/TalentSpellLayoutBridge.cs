using WkAccess.A11y;

namespace WkAccess.A11yMod.Patches;

/// <summary>
/// 法术整备页"确定键进法术列表"的补丁（2026-10-05 用户实机反馈后补）。
/// 机制、为什么、闸、日志口径见 <see cref="TalentSpellLayout"/> 的类注释。
///
/// <para><b>挂的是什么</b>：<c>UITalentMain.ActiveButton</c>（<c>_decomp-b1ui/B1UI.GSUI/UITalentMain.cs:1061</c>）
/// 的后置。这个方法是大格子被"确定"时游戏唯一要走的口子，而它在<b>法术整备视图里只给手柄写了动作</b>
/// （<c>:1065-1068</c>：把焦点送到"这一类当前已装备的那个法术"上），键盘这一支直接 <c>return</c>。
/// 后置里照手柄那一句给键盘补一份，手柄/天赋树/开关关着时一行不动。</para>
///
/// <para><b>为什么用名字找类型</b>：<c>UITalentMain</c> 是游戏程序集里的 <c>internal</c> 类，
/// 编译期拿不到，只能运行期按全名找（找不到只写一条日志、这条补丁不挂，其余照旧 ——
/// 与 <see cref="TalentNavBridge"/> 同款处理，绝不让它连累 mod 启动）。</para>
///
/// <para><b>为什么只看 <c>CurFocusType</c> 不接方法的参数</b>：游戏自己那句手柄分支用的就是
/// <c>CurFocusType</c>（<c>:1065-1067</c>），而它在焦点落到大格子上时就被
/// <c>UpdateLayoutFoldState</c>（<c>:826</c>）写好了 —— 与游戏同一个读法，少一个参数绑定的坑。</para>
/// </summary>
static class TalentSpellLayoutBridge
{
    /// <summary>挂补丁（ModMain.Init 在 PatchAll 之后调用）。</summary>
    public static void Apply(Harmony harmony)
    {
        try
        {
            var pageType = FindPageType();
            if (pageType == null)
            {
                A11yLog.Warning("[法术整备] 找不到 B1UI.GSUI.UITalentMain，确定键进法术列表这条补丁未挂（其余照旧）");
                return;
            }

            var target = AccessTools.Method(pageType, "ActiveButton");
            if (target == null)
            {
                A11yLog.Warning("[法术整备] 找不到 UITalentMain.ActiveButton，这条补丁未挂（其余照旧）");
                return;
            }
            var post = AccessTools.Method(typeof(TalentSpellLayoutBridge), nameof(Post_ActiveButton));
            if (post == null)
            {
                A11yLog.Warning("[法术整备] 找不到自身 Post_ActiveButton，这条补丁未挂");
                return;
            }

            harmony.Patch(target, postfix: new HarmonyMethod(post));
            A11yLog.Info("[法术整备] ✅ 已挂补丁：UITalentMain.ActiveButton"
                         + "（确定键把焦点送进法术列表；法术整备以外的视图、手柄操作时空转）");
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[法术整备] 挂补丁异常（降级为不挂）: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>找那个 internal 的页面类型，三层兜底（任何一层成功即返回）：
    /// ① 借同程序集里的公开基类 <see cref="UIRolePage"/> 当把手按全名取
    /// —— <c>typeof</c> 会强制把那个程序集加载进来，不怕"mod 初始化时它还没被加载"；
    /// ② Harmony 的全名查找；③ 已加载程序集里按简单名扫一遍。</summary>
    static Type? FindPageType()
    {
        try
        {
            var t = typeof(UIRolePage).Assembly.GetType("B1UI.GSUI.UITalentMain");
            if (t != null) return t;
        }
        catch { }

        try
        {
            var t = AccessTools.TypeByName("B1UI.GSUI.UITalentMain");
            if (t != null) return t;
        }
        catch { }

        try
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                Type[] types;
                try { types = asm.GetTypes(); } catch { continue; }
                foreach (var t in types)
                    if (t != null && t.Name == "UITalentMain") return t;
            }
        }
        catch { }
        return null;
    }

    /// <summary>大格子被确定（键盘：回车/空格）之后：这一页是法术整备、且此刻是键盘在用时，
    /// 照手柄那一句把焦点送进法术列表。天赋树视图、手柄操作时一声不响（那两条路游戏自己会走），
    /// 但"是法术整备页却没动手"时留一行原因 —— 下一轮实机就能一眼看出是哪条闸挡的。</summary>
    static void Post_ActiveButton(GSUIPage __instance)
    {
        try
        {
            if (!TalentSpellLayout.IsSpellConfigPage(__instance)) return;   // 天赋树（根基/棍法）视图：一个字不写
            if (!TalentSpellLayout.IsKeyboard()) return;                     // 手柄：游戏自己那句就在方法体里

            var type = ReflectCache.FieldValue(__instance, "CurFocusType");
            if (!KeyFocusFrame.Enabled || !KeyFocusReclaim.TwinEnabled)
            {
                A11yLog.Info("[法术整备] 确定键：开关关着（键盘焦点框 / 修行页键盘焦点），空转");
                return;
            }
            if (type == null || TalentSpellLayout.KbIcon(__instance, type) == null)
            {
                A11yLog.Info($"[法术整备] 确定键：当前类型 {type?.ToString() ?? "无"} 不在键盘字典里，空转");
                return;
            }
            TalentSpellLayout.EnterLayout(__instance, type, "回车进法术列表");
        }
        catch (Exception ex)
        {
            A11yLog.Debug($"[法术整备] 回车进列表处理异常: {ex.Message}");
        }
    }
}
