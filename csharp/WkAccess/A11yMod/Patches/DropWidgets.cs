using System.Reflection;
using WkAccess.A11y;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod.Patches;

/// <summary>
/// 掉落面板三个部件（<c>UIMDropMain</c> 上的小件槽位 / 中件 / 精魄）的
/// 「游戏刚把字写到屏幕上」钩子（2026-10-10 性能改造 §四.6·6.1(3) 补完）。
///
/// <para><b>为什么要有这一钩</b>：面板上的文本不是数据一到就写好的——小件槽位的
/// <c>UpdateContent</c> 要等 <c>UIMDropMain.TickSmallItemList</c> 过了
/// <c>DropMainData.FirstShowDelayTime</c>（默认 0.1 秒）才被调
/// （<c>_decomp-b1ui\B1UI.GSUI\UIMDropMain.cs:682-741</c>，调用点 <c>:736</c>），
/// 精魄更晚（<c>:823</c> 起算 <c>MinShowTime - FirstShowDelayTime</c>，默认 1.5-0.1=1.4 秒，
/// 写点在 <c>TickSpiritList</c> <c>:678</c>）。而"掉落敲门声"订的是面板数据 prop
/// （<c>DSDropMain.DropItemData</c>）——那一下比写字早 0.1 / 1.4 秒，此刻读面板读个空；
/// 没有页面激活时又没有第二次机会，于是采集 / 开箱这类不弹页面的获得会整段哑巴
/// （2026-10-09 实机：14:53 连着两次采集全无播报）。</para>
///
/// <para><b>做法</b>：挂游戏自己"把物品名与数量写进控件"的方法<b>后置</b>——它一返回，屏幕上就有字了：
/// 小件 <c>BI_DropItemCS.UpdateContent(ItemOne, EItemTag)</c>（<c>paknav\…\b1.UI\BI_DropItemCS.cs:154-201</c>，
/// <c>:180/:188</c> 写数量与名字、<c>:198</c> 置 <c>ShowState=Show</c>）、
/// 中件 <c>BI_DropMiddleItemCS.UpdateContent()</c>（<c>:125-190</c>；基类 <c>BI_DropAdvanceCS.DoShowIn</c>
/// <c>:82-83</c> 先置 Show 再调它）、精魄 <c>BI_DropSpiritCS.UpdateContent(ItemOne, int)</c>
/// （<c>:159-193</c>，<c>:192</c> 置 Show）。<b>钩子只决定"什么时候去读面板"，文本一个字都不由它生成</b>
/// ——读的还是 <c>PopupSpeaker</c> 那套面板槽位读取（<c>CollectDropGains</c>），输出与今天逐字一致。</para>
///
/// <para><b>为什么不写形参类型</b>：<c>ItemOne</c> 这个类型本地反编译里找不到、Mod 编译期也引不到
/// （同 <see cref="UIDropSpecialPatch"/> 的说明）→ 目标方法在运行期按「名字 + 形参个数 + 首参类型名」
/// 找，不写 <c>typeof(ItemOne)</c>。注意 <c>BI_DropItemCS.UpdateContent</c> 有两个重载，
/// <b>只挂收 <c>ItemOne</c> 的那个</b>（另一个 <c>(FItemWithTag, bool)</c> 只是转手调它，
/// 两个都挂就是同一个瞬间响两下）。</para>
///
/// <para>挂法照 <see cref="BIGourdPatch"/>：自己 try/catch，挂不上只写一行警告
/// （少了它，掉落只剩"数据 prop 太早 + 页面激活窗口表 20 秒"两个都不对的时机）。</para>
/// </summary>
internal static class DropWidgetsPatch
{
    public static void Apply(Harmony harmony)
    {
        bool ok = Hook(harmony, typeof(BI_DropItemCS), "UpdateContent", 2, "ItemOne", "小件槽位");
        ok &= Hook(harmony, typeof(BI_DropMiddleItemCS), "UpdateContent", 0, null, "中件（灵蕴大额/特殊物品）");
        ok &= Hook(harmony, typeof(BI_DropSpiritCS), "UpdateContent", 2, "ItemOne", "精魄");
        A11yLog.Info(ok
            ? "[Drop] ✅ 已挂掉落面板三个部件的内容写点（字一上屏就读面板，掉落不再靠时机撞）"
            : "[Drop] ⚠ 有钩子没挂上 → 那一路的获得可能哑巴（本项无兜底）；把上面几行日志发我");
    }

    static bool Hook(Harmony harmony, Type widgetType, string targetName, int paramCount,
                     string? firstParamTypeName, string label)
    {
        try
        {
            var target = FindMethod(widgetType, targetName, paramCount, firstParamTypeName);
            if (target == null)
            {
                var shape = firstParamTypeName == null ? $"{paramCount} 个" : $"{paramCount} 个、首参 {firstParamTypeName}";
                A11yLog.Warning($"[Drop] 找不到 {widgetType.Name}.{targetName}（形参 {shape}），钩子「{label}」未挂");
                return false;
            }
            var postfix = AccessTools.Method(typeof(DropWidgetsPatch), nameof(H_ContentWritten));
            if (postfix == null) { A11yLog.Warning($"[Drop] 找不到自身 {nameof(H_ContentWritten)}，钩子「{label}」未挂"); return false; }
            harmony.Patch(target, postfix: new HarmonyMethod(postfix));
            A11yLog.Info($"[Drop] ✅ 已挂：{widgetType.Name}.{targetName}（{label}）");
            return true;
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[Drop] 挂 {widgetType.Name}.{targetName} 异常（钩子「{label}」降级为不挂）: {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    /// <summary>按「名字 + 形参个数 + 首参类型名」在<b>本类声明</b>的方法里找
    /// （不写 <c>ItemOne</c> 这类编译期引不到的类型；<c>DeclaredOnly</c> 是为了让
    /// 中件那个 <c>protected override UpdateContent()</c> 精确命中它自己的重写）。</summary>
    static MethodInfo? FindMethod(Type type, string name, int paramCount, string? firstParamTypeName)
    {
        foreach (var m in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic
                                          | BindingFlags.Instance | BindingFlags.DeclaredOnly))
        {
            if (m.Name != name) continue;
            var ps = m.GetParameters();
            if (ps.Length != paramCount) continue;
            if (firstParamTypeName != null && ps[0].ParameterType.Name != firstParamTypeName) continue;
            return m;
        }
        return null;
    }

    /// <summary>部件刚把内容写完（跑在游戏线程，与游戏自己写控件同一拍）→ 立刻读一次面板。
    /// 三个部件共用这一个后置：入口里只做"什么时候读"，读什么、念什么都在
    /// <see cref="PopupSpeaker"/> 里，与原来逐字一致。</summary>
    static void H_ContentWritten()
    {
        try { PopupSpeaker.NotifyDropItemContentWritten(); }
        catch (Exception ex) { A11yLog.Error($"[Drop] 部件内容钩子异常: {ex.GetType().Name}: {ex.Message}"); }
    }
}
