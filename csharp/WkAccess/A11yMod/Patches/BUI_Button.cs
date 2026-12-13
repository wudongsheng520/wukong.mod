using WkAccess.A11y;
using WkAccess.A11y.UI;
using WkAccess.A11y.UE;
using WkAccess.A11yMod;
using WkAccess.BM;
using WkAccess.BM.UI;
namespace WkAccess.A11yMod.Patches;

[HarmonyPatch(typeof(BUI_Button), "OnAddedToFocusPath_Implementation")]
static class H_FocusEnter
{
    static void Postfix(BUI_Button __instance)
    {
        try
        {
            // 键盘焦点外观（2026-10-02，默认开）：键盘输入下游戏默认不给按钮画焦点框，
            // 这里按开关把"当前这个焦点控件"的键盘显示焦点类型改成"永远显示"。
            // 开关、风险边界、为什么改完要重算一次外观，见 KeyFocusFrame 类注释。
            KeyFocusFrame.Ensure(__instance);

            // 修行页 GP/KB 双树（2026-10-03）：焦点落在"躲在折叠祖先底下"的那棵树（GP）上时，
            // 当场换成同格的键盘侧控件。其余页面什么都不做（只有自带 KBItemDic 的页面会动），
            // 判据、闸、开关见 KeyFocusReclaim 类注释。
            KeyFocusReclaim.OnFocusEnter(__instance);

            // 法术整备页"进列表"的只读留痕（2026-10-05）：法术小格子拿到引擎焦点时留一行，
            // 用来分辨"焦点没进去"和"进去了但没朗读"（判据/闸见 TalentSpellLayout 类注释）。
            TalentSpellLayout.NoteFocusEnter(__instance);

            var gsid = __instance.GetGSID();
            if (gsid < 0) return;
            var cn = WkUtils.GetClassName(__instance);

            // 设置菜单里能改值的行（滑动条 / 左右切换 / 下拉）：记下控件与它当前的值。
            // 之后松开左/右那一下，由 SettingsRowSpeaker 读一次新值念出来
            //（不订阅游戏的 prop、不挂补丁，见该类注释）。
            SettingsRowSpeaker.NoteFocus(__instance, cn);

            // 商店商品格子 + 装备商店/披挂铸造格子（2026-08-16 起跳过昂贵文本提取；
            // 2026-08-27 改造：商品朗读从轮询改为聚焦事件驱动——ShopAnnouncer.NotifyCellFocus
            // 直接读 CurEntryItemObj → 商品名/价格/行列（GetIndexForItem 权威索引），
            // 聚焦链路不扒文本防双播；仍通知 Enqueue 让"背包分类检测"清理 tracker 残留）。
            // 炼丹格子（2026-08-18）：43 药方页格子 = BI_InventoryItem 前缀（BagTabAnnouncer 误判
            // "行囊"实锤）——2026-08-30 改聚焦事件驱动：AlchemyAnnouncer.NotifyCellFocus 即时播报
            // （药方名+行列+灰色"不可炼制"状态，消除 200ms 轮询延迟）；聚焦链路仍跳过文本提取防双播
            // （原轮询版格子播报已删）。44 炼丹主页的 BI_ElixirBtn 固定按钮走游戏 GS 导航，
            // 不触发本钩子，由 H_AlchemyElixirFocus 钩 OnGSButtonFocused 接管（2026-08-30，
            // 原 ElixirBtn 分支死代码已删）。
            // 装备铸造=披挂强化页格子（2026-09-10）：UIEquipBuild 打开时凡带 CurEntryItemObj 的
            // 聚焦项一律交 EquipBuildAnnouncer.NotifyCellFocus（名+行列，商店同款聚焦事件驱动，
            // 消除轮询延迟；v1 轮询版已退役只留兜底）。格子类名未知所以按页面+字段识别，
            // 必须在 isShopCell 之前判定（若格子复用 BI_EquipItem_Forge 等类名会先落到商店分支）。
            bool isEquipBuildCell = GameState.IsPageOpen((int)EnPageID.EquipBuild)
                                    && HasField(__instance, "CurEntryItemObj");
            // 种植页格子（2026-09-10）：UIFarm 打开时带条目字段的聚焦项交 FarmAnnouncer
            var isFarmCell = GameState.IsPageOpen((int)EnPageID.Farm)
                             && HasField(__instance, "CurEntryItemObj");
            var isAlchemyCell = (GameState.IsPageOpen((int)EnPageID.MedicineRecipe)
                                 || GameState.IsPageOpen((int)EnPageID.Alchemy))
                                && cn.StartsWith("BI_InventoryItem", StringComparison.Ordinal);
            var isShopCell = !isEquipBuildCell && !isFarmCell
                          && (cn.StartsWith("BI_InventoryItem_Shop", StringComparison.Ordinal)
                          || cn.StartsWith("BI_EquipItem_Forge", StringComparison.Ordinal));
            // 土地庙拾遗=精魂收集页格子（UISoulSkillCollect，2026-09-29 改聚焦驱动）：
            // 格子类名是 BI_EquipItem 系，不拦的话聚焦链路会落到通用装备提取器，恒出一句错的
            // "装备 (空)"（B1WidgetExtractors.cs:805，日志实锤 05:11:47：它和正确的
            // "蛇捕头，1个" 叠着念，还带 100ms 轮询延迟）。改法同商店/炼丹/披挂强化——格子播报
            // 交给本页 Announcer 在聚焦事件里即时完成（名字+数量+行列），聚焦链路不再扒文本
            // （下面 text 置空防双播）。行列只有聚焦链路拿得到控件，数量只有它读得到 ActiveItem，
            // 两边合在一处才齐。
            bool isSoulCollectCell = GameState.IsPageOpen((int)EnPageID.SoulSkillCollect)
                                     && HasField(__instance, "CurEntryItemObj");
            if (isEquipBuildCell)
                EquipBuildAnnouncer.NotifyCellFocus(__instance as UnrealEngine.UMG.UUserWidget);
            else if (isFarmCell)
                FarmAnnouncer.NotifyCellFocus(__instance as UnrealEngine.UMG.UUserWidget);
            else if (isShopCell)
                ShopAnnouncer.NotifyCellFocus(__instance as UnrealEngine.UMG.UUserWidget);
            else if (isAlchemyCell)
                AlchemyAnnouncer.NotifyCellFocus(__instance as UnrealEngine.UMG.UUserWidget);
            else if (isSoulCollectCell)
                SoulCollectAnnouncer.NotifyCellFocus(__instance as UnrealEngine.UMG.UUserWidget);
            var text = (isEquipBuildCell || isFarmCell || isShopCell || isAlchemyCell || isSoulCollectCell) ? null : UIScreenTextProvider.Extract(__instance as UnrealEngine.UMG.UUserWidget);

            // 土地庙炼精=精魂强化页（UISoulSkillStrength，2026-09-29）：格子原来只报精魄名，
            // 没有行列——这一页的格子控件由 BP 生成、类名不在 C# 侧（页面 UISoulSkillStrength
            // 的格子是 GSTileView BITileView + VIItemPanel ItemPanel，条目类名查不到），
            // 所以和披挂强化页同款思路：按"页面 + 带 CurEntryItemObj"识别，在聚焦链路拿到文本后
            // 统一补行列尾缀。不接管播报、只补尾缀，是为了保住原来的既有行为——
            // 首格吞掉（防打断页面名"精魂强化"）和重复抑制都还在 UIFocusBuffer 里按原样生效。
            bool isSoulStrengthCell = GameState.IsPageOpen((int)EnPageID.SoulSkillStrength)
                                      && HasField(__instance, "CurEntryItemObj");
            if (isSoulStrengthCell && text != null)
            {
                var pos = BagGridLocator.CellPosSuffix(
                    __instance as UnrealEngine.UMG.UUserWidget, "DSSoulSkillStrength");
                text += pos;
                // 留痕：一次按键一行（与商店格子那条同款），行列没定位到也能从日志看出来
                A11yLog.Info($"[SoulSkillStrength] 格子: {text}" + (pos == null ? "（行列未定位到）" : ""));
            }

            UIFocusTracker.NotifyEnter(gsid, cn, text);
        }
        catch (System.Exception ex)
        {
            A11yLog.Error($"[H_FocusEnter] {ex.Message}");
        }
    }

    /// <summary>聚焦项是否带列表条目字段（UIEquipBuild 格子识别用，2026-09-10）。</summary>
    static bool HasField(object o, string name)
    {
        try
        {
            var f = o.GetType().GetField(name,
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.FlattenHierarchy);
            return f != null;
        }
        catch { return false; }
    }
}

