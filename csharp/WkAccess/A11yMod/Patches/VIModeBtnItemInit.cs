using WkAccess.A11y;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod.Patches;

/// <summary>
/// 设置 →「语言」下拉列表的行号登记（2026-12-09）。
///
/// <para><b>为什么要钩建行</b>：这一页的 15 行只显示国旗、<b>没有文字</b>（游戏自己的
/// <c>VIModeBtnItem.InitDataStore</c> 在 <c>IsImage == true</c> 时根本没调用过
/// <c>TxtName.SetText</c>），行里唯一能当"这是第几项"用的东西就是建行时传进来的
/// <c>ConfigFixedItem.ConfigId</c>。<c>BUI_Button</c> 身上没有任何公开的"读 GSID/序号"口
/// （索引类字段全是蓝图私有字段），所以只能在这一刻记一笔。</para>
///
/// <para><b>只登记图片模式的行</b>：<c>IsImage</c> 全设置菜单只有「语言」为真
/// （<c>VISettingMenuPage.InitDataStore</c> 里 <c>IsImage = (SettingType == 8)</c>），
/// 别的页面（分辨率 / 显示模式 / 画质 / 语音语言）走不到这里，零开销、零影响。</para>
///
/// <para><b>不轮询</b>：两个钩子都是游戏自己的事件——建行（一页 15 次）和页面数据就位
/// （<c>VISettingMenuPage.InitDataStore</c> 前缀，清表用）。没有定时器、没有每帧检查。</para>
///
/// <para><b>为什么用 Apply 挂而不是 [HarmonyPatch]</b>：挂没挂上要能留痕（用户是读屏用户，
/// 排查全靠日志），失败时只写一行警告、游戏照旧，绝不能因为朗读辅助把设置菜单弄挂。
/// 挂法照 <c>InitSettingPatch</c>。</para>
/// </summary>
internal static class VIModeBtnItemInitPatch
{
    const string ViewTypeName = "B1UI.GSUI.VIModeBtnItem";
    const string PageTypeName = "B1UI.GSUI.VISettingMenuPage";

    /// <summary>挂补丁（ModMain.Init 在 PatchAll 之后调用）。</summary>
    public static void Apply(Harmony harmony)
    {
        bool ok = Hook(harmony, ViewTypeName, "InitDataStore", nameof(H_RememberRow), "建行登记行号");
        ok &= Hook(harmony, PageTypeName, "InitDataStore", nameof(H_PageDataReady), "页面重开时清表", prefix: true);
        A11yLog.Info(ok
            ? $"[语言列表] ✅ 已挂 {ViewTypeName}.InitDataStore（登记行号）+ {PageTypeName}.InitDataStore（清表）"
            : "[语言列表] ⚠ 有钩子没挂上（见上面各行）→ 这页会自动退回「按兄弟次序排行号」，功能仍可用；把上面几行日志发我");
    }

    static bool Hook(Harmony harmony, string typeName, string methodName, string hookName, string label,
                     bool prefix = false)
    {
        try
        {
            var type = LanguageListReader.GameType(typeName);
            if (type == null)
            {
                A11yLog.Warning($"[语言列表] 找不到类型 {typeName}，钩子「{label}」未挂");
                return false;
            }
            var target = AccessTools.Method(type, methodName);
            if (target == null)
            {
                A11yLog.Warning($"[语言列表] 找不到 {typeName}.{methodName}，钩子「{label}」未挂");
                return false;
            }
            var hook = AccessTools.Method(typeof(VIModeBtnItemInitPatch), hookName);
            if (hook == null)
            {
                A11yLog.Warning($"[语言列表] 找不到自身 {hookName}，钩子「{label}」未挂");
                return false;
            }
            harmony.Patch(target, prefix: prefix ? new HarmonyMethod(hook) : null,
                                  postfix: prefix ? null : new HarmonyMethod(hook));
            return true;
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[语言列表] 挂 {typeName}.{methodName} 异常（钩子「{label}」降级为不挂）: "
                          + $"{ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    /// <summary>建行后置：<c>InitDataStore(ConfigFixedItem InDataStore, DSConfigMenuItemData, bool IsImage)</c>。
    /// 只在 <c>IsImage</c>（＝语言这一页）时把「按钮 → 行号」记下。
    /// 异常一律吞掉只记一行：这里出问题最多是这一页退回兜底，绝不能让 UI 建行失败。
    /// <para><c>__instance</c> 用 <c>object</c> 接：视图类 <c>VIModeBtnItem</c> 是 internal，
    /// 编译期引用不到它的类型名。</para></summary>
    static void H_RememberRow(object __instance,
                              B1UI.GSUI.ConfigFixedItem InDataStore, bool IsImage)
    {
        try
        {
            if (!IsImage) return;
            if (InDataStore == null || __instance == null) return;

            var btn = GetButton(__instance);
            if (btn == null) return;

            LanguageListReader.Remember(btn, InDataStore.ConfigId);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[语言列表] 登记行号异常（这一行退回兜底）: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>取这一行自己的按钮（视图的 <c>GetBUIButton()</c>，public，但类是 internal → 反射调）。
    /// 返回值类型 <c>b1.UI.Comm.BUI_Button</c> 是 public，能直接转型。</summary>
    static BUI_Button? GetButton(object view)
    {
        try
        {
            var m = view.GetType().GetMethod("GetBUIButton", Type.EmptyTypes);
            return m?.Invoke(view, null) as BUI_Button;
        }
        catch { return null; }
    }

    /// <summary>页面数据就位<b>之前</b>清表：<c>VISettingMenuPage.InitDataStore</c> 里紧接着就按新数据
    /// 重建行（后缀清会把刚登记的表清掉，所以必须用前缀）。
    /// <para><b>为什么任何下拉页打开都清、不只清语言页</b>：控件原生指针会被后打开的页回收复用，
    /// 留着上一页的登记可能被"认错人"。全清最省心，而且语言页自己的 15 行紧接着就会重建登记。
    /// 这里只清一张最多 15 条的小表，不读任何控件、不念任何话。</para></summary>
    static void H_PageDataReady(B1UI.GSUI.DSConfigData InDataStore)
    {
        try
        {
            if (InDataStore == null) return;
            LanguageListReader.Reset();
        }
        catch { }
    }
}
