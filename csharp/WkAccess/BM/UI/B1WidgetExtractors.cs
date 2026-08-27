using WkAccess.A11y;
using WkAccess.A11y.UI;
using WkAccess.A11y.UE;
using WkAccess.BM;
using CommB1;

namespace WkAccess.BM.UI;

/// <summary>
/// 游戏特有控件文本提取器。通过 RegisterAll 注册到 UIScreenTextProvider。
/// </summary>
public static class B1WidgetExtractors
{
    public static void RegisterAll(Action<string, Func<UUserWidget, string?>> register)
    {
        register("BI_StartGame_C",            Extract_StartGame);
        register("BI_StartGameBtn_",          Extract_StartGameBtn);
        register("BI_ArchivesBtnV2_C",        Extract_ArchivesBtn);
        register("BI_FirstStartBtn_C",        Extract_FirstStartBtn);
        register("BI_SettingTab_C",           Extract_SettingTab);
        register("BI_SettingFixedItem_C",     Extract_SettingFixedItem);
        register("BI_SettingMenuItem_C",      Extract_SettingMenuItem);
        register("BI_ModeBtnItem_C",          Extract_ModeBtnItem);
        register("BI_SettingSliderItem_C",    Extract_SettingSliderItem);
        register("BI_SettingIconItem_C",      Extract_SettingIconItem);
        register("BI_SettingMainBtn_C",       Extract_SettingMainBtn);
        register("BI_SettingMenuBtn_C",       Extract_SettingMenuBtn);
        register("BI_SettingKeyItem_C",       Extract_SettingKeyItem);
        register("BI_ShrineMenuParent_C",     Extract_ShrineMenu);
        register("BI_ShrineMenuChild_C",      Extract_ShrineMenu);
        register("BI_SpellPanelTitle_Btn_C",  Extract_SpellPanelTitle);
        register("BI_TalentItem_",           Extract_TalentItem);
        register("BI_AbilityIcon_KB_Basic_C", Extract_AbilityIcon_KB);
        register("BI_AbilityIcon_KB_Advance_C",Extract_AbilityIcon_KB);
        register("BI_AbilityIcon_GP_Basic_C", Extract_AbilityIcon_GP);
        register("BI_AbilityIcon_GP_Advance_C",Extract_AbilityIcon_GP);
        register("BI_SkillIcon_",              Extract_SkillIcon);
        // 修行页=法术整备法术子条目（2026-08-15 聚焦探针实锤：BI_SkillChildNew_C 纯图无文本，
        // 聚焦时 DSLearnTalent.CurSelectedSpellId 实时更新 → 数据表 SpellDesc 解析名字/类型/穿戴状态）
        register("BI_SkillChildNew_C",        Extract_SpellChild);
        register("BI_InventoryItem_C",        Extract_InventoryItem);
        register("BI_EquipItem_C",            Extract_EquipItem);
        register("BI_EquipItem_Slot_C",       Extract_EquipItem);
        // 精魄槽/更换精魄条目（2026-08-14 聚焦探针实锤：披挂页精魄槽=BI_EquipItem_RZDSlot_C
        // 控件 BI_EquipSlotItem_7；更换精魄列表条目=BI_EquipItem_RZD_C。RZD=精魄，
        // 详情面板内精魄详情项=BI_RZDDetailItem_C。原未注册→提取为空静默/通用兜底误判装备）
        register("BI_EquipItem_RZDSlot_C",   Extract_EquipItem);
        register("BI_EquipItem_RZD_C",       Extract_EquipItem);
        register("BI_GearItem_Slot_C",        Extract_GearItem);
        register("BI_QuickItem_C",            Extract_QuickItem);
        register("BI_InteractIcon",           Extract_Interact);
        register("BI_ReconfirmBtn_C",          Extract_ReconfirmBtn);
        register("BUI_InputTipsOne",           Extract_InputTipsOne);
        register("BUI_InputActionIcon",        Extract_InputActionIcon);
        // 申猴页面（2026-08-13 探针实锤）
        register("BI_GearItem_Forge_C",        Extract_GearItemForge);    // 葫芦/酒升阶格子
        register("BI_WineDescItem_V2_C",       Extract_WineDescItem);     // 泡制页仙酿描述项
        register("BI_MaterialListItem_V2_C",   Extract_MaterialListItem); // 泡制页泡酒物槽
    }

    #region 设置菜单提取器

    static string? Extract_SettingTab(UUserWidget w)
    {
        var label = B1WidgetResolvers.FindTextByName(w, "TxtName");
        if (label != null) return $"标签页 - {label}";
        return UIScreenTextProvider.FindAnyText(w);
    }

    static string? Extract_SettingFixedItem(UUserWidget w)
    {
        var biBtn = GSUIUtil.FindChildWidget(w, "BI_Btn") as UUserWidget;
        if (biBtn == null) return null;

        var label = B1WidgetResolvers.FindTextByName(biBtn, "TxtName");
        var value = B1WidgetResolvers.FindTextByName(w, "TxtDesc");
        if (label != null && value != null) return $"多选按钮 - {label} - {value}";
        if (label != null) return $"多选按钮 - {label}";
        return UIScreenTextProvider.FindAnyText(w);
    }

    static string? Extract_SettingMenuItem(UUserWidget w)
    {
        var biBtn1 = GSUIUtil.FindChildWidget(w, "BI_Btn") as UUserWidget;
        if (biBtn1 == null) return null;

        var biBtn2 = GSUIUtil.FindChildWidget(biBtn1, "BI_Btn") as UUserWidget;
        var label = B1WidgetResolvers.FindTextByName(biBtn2, "TxtName");
        var value = B1WidgetResolvers.FindTextByName(biBtn1, "TxtDesc");
        if (label != null && value != null) return $"下拉框 - {label} - {value}";
        if (label != null) return $"下拉框 - {label}";
        return UIScreenTextProvider.FindAnyText(w);
    }

    static string? Extract_ModeBtnItem(UUserWidget w)
    {
        var label = UIScreenTextProvider.FindAnyText(w);
        if (label != null) return $"下拉项 - {label}";
        return null;
    }

    static string? Extract_SettingSliderItem(UUserWidget w)
    {
        var biBtn = GSUIUtil.FindChildWidget(w, "BI_Btn") as UUserWidget;
        if (biBtn == null) return null;

        var label = B1WidgetResolvers.FindTextByName(biBtn, "TxtName");
        if (label != null)
        {
            var biSlider = GSUIUtil.FindChildWidget(w, "BI_Slider") as UUserWidget;
            if (biSlider != null)
            {
                var value = B1WidgetResolvers.FindTextByName(biSlider, "TxtNum");
                if (value != null) return $"拖动条 - {label} - {value}";
                value = UIScreenTextProvider.FindAnyText(biSlider);
                if (value != null) return $"拖动条 - {label} - {value}";
            }
            return $"拖动条 - {label}";
        }
        return UIScreenTextProvider.FindAnyText(w);
    }

    static string? Extract_SettingIconItem(UUserWidget w)
    {
        var biBtn = GSUIUtil.FindChildWidget(w, "BI_Btn") as UUserWidget;
        if (biBtn == null) return null;

        var label = B1WidgetResolvers.FindTextByName(biBtn, "TxtName");
        if (label != null) return $"图标按钮 - {label}";
        return UIScreenTextProvider.FindAnyText(w);
    }

    static string? Extract_SettingMainBtn(UUserWidget w)
    {
        var label = B1WidgetResolvers.FindTextByName(w, "TxtName");
        if (label != null) return $"文本按钮 - {label}";
        return UIScreenTextProvider.FindAnyText(w);
    }

    static string? Extract_SettingMenuBtn(UUserWidget w)
    {
        var biBtn = GSUIUtil.FindChildWidget(w, "BI_Btn") as UUserWidget;
        if (biBtn != null)
            return Extract_SettingMainBtn(biBtn);
        return UIScreenTextProvider.FindAnyText(w);
    }

    static string? Extract_SettingKeyItem(UUserWidget w)
    {
        var biBtn = GSUIUtil.FindChildWidget(w, "BI_Btn") as UUserWidget;
        if (biBtn == null) return null;

        var label = B1WidgetResolvers.FindTextByName(biBtn, "TxtName");
        if (label == null) return UIScreenTextProvider.FindAnyText(w);

        var keyName = ReadKeyFromIconWidget(w);
        return $"按键配置 - {label} - {keyName}";
    }

    /// <summary>从控件树中查找 UGSInputActionIcon 并读取按键名</summary>
    static string ReadKeyFromIconWidget(UUserWidget w, string iconWidgetName = "ImgKeyIcon")
    {
        try
        {
            var iconWidget = GSUIUtil.FindChildWidget(w, iconWidgetName);
            var keyName = GSInputKeyReader.ReadKeyNameFromIcon(iconWidget);
            keyName = GSInputKeyReader.TranslateKeyName(keyName);
            if (!string.IsNullOrEmpty(keyName))
                return keyName!;
        }
        catch { }

        // Fallback: 尝试读 TxtKeyName 文本
        var txtKey = B1WidgetResolvers.FindTextByName(w, "TxtKeyName");
        if (!string.IsNullOrEmpty(txtKey) && txtKey != "W")
            return txtKey!;

        return "[??]";
    }

    #endregion

    #region 其他 UI 提取器

    static string? Extract_StartGame(UUserWidget w)
    {
        var text = UIScreenTextProvider.FindAnyText(w);

        try
        {
            var name = w.GetFName().ToString();
            if (name == "BI_StartGameBtn_0")
            {
                var root = w.GetOuter()?.GetOuter() as UUserWidget;
                if (root != null)
                {
                    var m = B1WidgetResolvers.FindTextByName(root, "TxtMainName");
                    var s = B1WidgetResolvers.FindTextByName(root, "TxtSubName");
                    if (m != null && s != null)
                        return $"{text} {m}: {s}";
                }
            }
        }
        catch { }

        return text;
    }
    static string? Extract_StartGameBtn(UUserWidget w) => UIScreenTextProvider.FindAnyText(w);
    static string? Extract_ArchivesBtn(UUserWidget w)
    {
        var parts = new[] {
            "存档",
            B1WidgetResolvers.FindTextByName(w, "TxtName"),
            B1WidgetResolvers.FindTextByName(w, "TxtDate"),
            B1WidgetResolvers.FindTextByName(w, "TxtTime"),
            B1WidgetResolvers.FindTextByName(w, "TxtPlayTimeTitle"),
            B1WidgetResolvers.FindTextByName(w, "TxtPlayTime"),
            B1WidgetResolvers.FindTextByName(w, "TxtLvTitle"),
            B1WidgetResolvers.FindTextByName(w, "TxtLv"),
        };
        var joined = string.Join(" ", parts.Where(p => p != null));
        if (joined.Length > 0) return joined;
        return UIScreenTextProvider.FindAnyText(w);
    }

    static string? Extract_ReconfirmBtn(UUserWidget w)
    {
        var text = UIScreenTextProvider.FindAnyText(w);
        if (text == null) return null;

        try
        {
            var fname = w.GetFName().ToString();
            if (fname == "Btn_Confirm" || fname.StartsWith("Btn_Confirm"))
            {
                var boxCon = w.GetParent();
                boxCon = boxCon?.GetParent();
                boxCon = boxCon?.GetParent();
                if (boxCon != null && boxCon.GetChildrenCount() > 1)
                {
                    var contentCon = boxCon.GetChildAt(1);
                    if (contentCon is UPanelWidget panel && panel.GetChildrenCount() > 0)
                    {
                        var txt = panel.GetChildAt(0);
                        if (txt != null)
                        {
                            var m = txt.GetType().GetMethod("GetText", System.Type.EmptyTypes);
                            var content = m?.Invoke(txt, null)?.ToString();
                            if (!string.IsNullOrEmpty(content))
                                return $"{text} {content}";
                        }
                    }
                }
            }
        }
        catch { }

        return text;
    }

    static string? Extract_FirstStartBtn(UUserWidget w) => UIScreenTextProvider.FindAnyText(w);
    static string? Extract_ShrineMenu(UUserWidget w)
    {
        var text = UIScreenTextProvider.FindAnyText(w);

        // 申猴菜单（2026-08-13）：聚焦项附页面级描述——TxtDesc 在页面根，随选中项更新
        // （"提升已有葫芦的品阶"等，探针实锤）。土地庙菜单复用同类控件但无此结构，不受影响。
        try
        {
            var top = GSG.UIMgr?.GetStackTopUIPage();
            if (top != null && top.GetType().Name == "UINpcInteract")
            {
                var desc = ReadPageRootText(top, "TxtDesc");
                if (!string.IsNullOrEmpty(desc))
                    return string.IsNullOrEmpty(text) ? desc : $"{text}，{desc}";
            }
        }
        catch { }

        return text;
    }

    /// <summary>读取页面根控件树内指定名文本（富文本剥标记）。
    /// 只搜根的直接子级：输入提示条 BI_InputRoot 里也有 TxtDesc（"确认/返回"），
    /// 深搜会先命中它 → 申猴菜单项全播"XX，确认"（2026-08-13 用户反馈）；
    /// 页面级描述（"提升已有葫芦的品阶"）是根的直接子级（探针实锤）。</summary>
    static string? ReadPageRootText(GSUIPage page, string childName)
    {
        try
        {
            UWidget? root = null;
            try { root = page.GetRootBUIWidget() as UWidget; } catch { }
            if (!(root is UPanelWidget panel)) return null;
            var n = panel.GetChildrenCount();
            for (int i = 0; i < n; i++)
            {
                var c = panel.GetChildAt(i);
                if (c == null || !c.IsValidLowLevel()) continue;
                if (c.GetFName().ToString() != childName) continue;
                var s = c.GetType().GetMethod("GetText", Type.EmptyTypes)?.Invoke(c, null)?.ToString();
                if (string.IsNullOrEmpty(s)) return null;
                // 富文本（GSRichScaleText）：取 txt 属性，剥 <...> 标记
                var m = System.Text.RegularExpressions.Regex.Match(s, "txt=\"([^\"]*)\"");
                if (m.Success && !string.IsNullOrEmpty(m.Groups[1].Value))
                    return m.Groups[1].Value;
                var cleaned = System.Text.RegularExpressions.Regex.Replace(s, "<[^>]+>", "");
                return !string.IsNullOrEmpty(cleaned) ? cleaned : s;
            }
        }
        catch { return null; }
        return null;
    }
    static string? Extract_SpellPanelTitle(UUserWidget w)
    {
        var name = B1WidgetResolvers.FindTextByName(w, "TxtName");
        if (name != null) return name;
        return UIScreenTextProvider.FindAnyText(w);
    }
    static string? Extract_TalentItem(UUserWidget w)
    {
        try
        {
            // 记录当前聚焦天赋（供 Y 键查看描述）
            BagItemTracker.UpdateFromTalentSlot(w);

            // 天赋 ID：父链容器名（常规天赋 TalentItemCon_{id}；变身/rank 是 Con_{idx} 无 id）
            var talentId = GetTalentItemId(w);
            if (talentId > 0)
                return BuildTalentText(talentId);

            // 变身/rank 天赋：CurSelectedTalent 是延迟写入（ActiveDelayEvent），此刻读是旧的。
            // 延迟补读补播正确名；此刻返回占位，避免读错名。
            ScheduleTalentCorrection();
            return "天赋";
        }
        catch { }
        return null;
    }

    /// <summary>按天赋 ID 组装修行页天赋条目播报文本（名字 + 已学/未学 + 等级）。</summary>
    static string? BuildTalentText(int talentId)
    {
        var desc = GameDBRuntime.GetTalentSDesc(talentId);
        var name = B1WidgetResolvers.CleanEquipName(desc?.Name);
        if (name == null) return null;
        // 单级天赋（棍法/legacy，MaxLevel=1）只报"已学"；多级报"X级，最高Y级"
        int level = ReadTalentLevel(talentId);
        int maxLevel = desc?.MaxLevel ?? 0;
        if (level > 0 && maxLevel > 1)
            return $"{name}，已学，{level}级，最高{maxLevel}级";
        if (level > 0)
            return $"{name}，已学";
        return $"{name}，未学";
    }

    /// <summary>变身/rank 天赋延迟补播：150ms 后 CurSelectedTalent 已更新，再读正确名播报。</summary>
    static void ScheduleTalentCorrection()
    {
        System.Threading.Tasks.Task.Run(async () =>
        {
            try
            {
                await System.Threading.Tasks.Task.Delay(150);
                FThreading.RunOnGameThread(() =>
                {
                    try
                    {
                        var id = SpellBuildAnnouncer.GetCurSelectedTalentId();
                        if (id <= 0) return;
                        var text = BuildTalentText(id);
                        if (!string.IsNullOrEmpty(text))
                            A11yTolk.Speak(text!, interrupt: true);
                    }
                    catch { }
                });
            }
            catch { }
        });
    }

    /// <summary>
    /// 读取天赋当前已学等级（0=未学）。
    /// 常规天赋：PlayerActor.FindTalent(id).Level；棍法(legacy)天赋：GetProgress().LegacyList
    /// 里的 LegacyTalent.IsActive（单级，1=已学）。
    /// 注意：必须用 GamePlayer.ActorHelper(PlayerActor) 而非 Actor(DSRoleActor)——后者没有
    /// FindTalent/GetProgress，反射读 null 导致恒 0（2026-08-15 实锤）。
    /// </summary>
    static int ReadTalentLevel(int talentId)
    {
        try
        {
            var actor = GSG.GamePlayer?.ActorHelper;
            if (actor == null) return 0;

            // 1) 常规天赋：FindTalent(talentId).Level
            var talent = actor.FindTalent(talentId);
            if (talent != null && talent.Level > 0) return talent.Level;

            // 2) 棍法(legacy)天赋：LegacyList → TalentList → TalentId 匹配 → IsActive
            var progress = actor.GetProgress();
            if (progress?.LegacyList != null)
            {
                foreach (var legacy in progress.LegacyList)
                {
                    if (legacy?.TalentList == null) continue;
                    foreach (var lt in legacy.TalentList)
                    {
                        if (lt != null && lt.TalentId == talentId)
                            return lt.IsActive ? 1 : 0;
                    }
                }
            }
        }
        catch { }
        return 0;
    }

    /// <summary>
    /// 从天赋条目解析天赋 ID。
    /// 反编译实锤（VISpellTypePanel.AddTalentItem/AddTalentItemTrans）：
    /// - 常规天赋容器名 = "TalentItemCon_{id}"（id 直接可解析）
    /// - 变身/rank 天赋容器名 = "Con_{idx}"（idx 是序号，不含 id）→ 必须读条目 VITalentItem 的
    ///   DataStore(DSTalent).TalentId。
    /// 故先沿父链找 DataStore.TalentId（两类都可靠），再兜底容器名。
    /// </summary>
    static int GetTalentItemId(UUserWidget w)
    {
        var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                    | System.Reflection.BindingFlags.Instance;
        try
        {
            // 从 w 自身开始（w 可能就是 VITalentItem，别再漏掉），沿父链逐级查找
            UWidget? node = w;
            while (node != null && node.IsValidLowLevel())
            {
                // 方法1：VITalentItem.DataStore(DSTalent).TalentId（常规+变身天赋通用）
                try
                {
                    var ds = node.GetType().GetField("DataStore", flags)?.GetValue(node);
                    if (ds != null)
                    {
                        var tid = ds.GetType().GetField("TalentId", flags)?.GetValue(ds)
                                  ?? ds.GetType().GetProperty("TalentId")?.GetValue(ds);
                        if (tid is int id && id > 0) return id;
                    }
                }
                catch { }

                // 方法2：容器名 TalentItemCon_{id}（常规天赋兜底）
                var fname = node.GetFName().ToString();
                if (fname.StartsWith("TalentItemCon_"))
                {
                    if (int.TryParse(fname.Substring("TalentItemCon_".Length), out var cid))
                        return cid;
                }
                node = node.GetParent();
            }
        }
        catch { }
        return 0;
    }

    /// <summary>
    /// 修行页=法术整备顶部法术槽位图标聚焦播报（2026-08-15 重写）：
    /// 父链 SkillIconCon{N}_GP（N=1 基槽位号，探针实锤 Con1=奇术 Con4=变身）
    /// → SpellTypes[N-1] 类型 → Wear.SpellList 穿戴法术 → "奇术，已装备定身法"。
    /// 原实现（2026-08-10）对全部槽位硬编码"奇术X点"——4 号槽（变身）也播奇术，错误。
    /// 非 GP 布局（无 Con{N}_GP 父链）保持旧"奇术X点"占用灵光点兜底。
    /// </summary>
    static string? Extract_SkillIcon(UUserWidget w)
    {
        try
        {
            var top = GSG.UIMgr?.GetStackTopUIPage();
            if (top != null && top.GetType().Name == "UITalentMain")
            {
                // 槽位号：父链 SkillIconCon{N}_GP（N=1 基）
                UWidget? parent = w.GetParent();
                while (parent != null && parent.IsValidLowLevel())
                {
                    var fname = parent.GetFName().ToString();
                    if (fname.StartsWith("SkillIconCon") && fname.EndsWith("_GP"))
                    {
                        var numStr = fname.Substring("SkillIconCon".Length, fname.Length - "SkillIconCon".Length - "_GP".Length);
                        if (int.TryParse(numStr, out var slot))
                        {
                            var slotText = SpellBuildAnnouncer.GetSlotText(slot);
                            if (!string.IsNullOrEmpty(slotText)) return slotText;
                        }
                        break;
                    }
                    parent = parent.GetParent();
                }

                // 非槽位布局兜底（旧行为）：右侧神通（奇术）入口占用灵光点
                var spent = TalentOverviewSpeaker.GetSpent("QiShu");
                return spent.HasValue ? $"奇术{spent.Value}点" : "奇术";
            }

            var name = B1WidgetResolvers.FindTextByName(w, "TxtName");
            if (name != null) return $"技能 {name}";
            var any = UIScreenTextProvider.FindAnyText(w);
            if (any != null) return $"技能 {any}";
        }
        catch { }
        return null;
    }

    /// <summary>
    /// 修行页=法术整备法术子条目聚焦播报（2026-08-15 适配）：
    /// 子条目纯图无文本（探针实锤），聚焦时 DSLearnTalent.CurSelectedSpellId 实时更新，
    /// 播"法术名，类型，已装备/未装备"。
    /// </summary>
    static string? Extract_SpellChild(UUserWidget w)
    {
        try
        {
            var top = GSG.UIMgr?.GetStackTopUIPage();
            if (top != null && top.GetType().Name == "UITalentMain")
                return SpellBuildAnnouncer.GetChildText();
        }
        catch { }
        return null;
    }

    static string? Extract_AbilityIcon_KB(UUserWidget w)
    {
        try
        {
            UWidget? parent = w.GetParent();
            while (parent != null && parent.IsValidLowLevel())
            {
                if (parent.GetFName().ToString() == "LeftRoot"
                    && parent is UPanelWidget leftRoot
                    && leftRoot.GetChildrenCount() > 0)
                {
                    var contentRoot = leftRoot.GetChildAt(0);
                    if (contentRoot is UPanelWidget crPanel && crPanel.GetChildrenCount() >= 4)
                    {
                        var getText = new Func<UWidget?, string?>(widget =>
                        {
                            if (widget == null || !widget.IsValidLowLevel()) return null;
                            var m = widget.GetType().GetMethod("GetText", Type.EmptyTypes);
                            return m?.Invoke(widget, null)?.ToString();
                        });
                        var title = getText(crPanel.GetChildAt(0));
                        var typeTitle = getText(crPanel.GetChildAt(2));
                        if (!string.IsNullOrEmpty(title) && !string.IsNullOrEmpty(typeTitle))
                            return $"{title}：{typeTitle}";
                        if (!string.IsNullOrEmpty(title))
                            return title;
                    }
                    break;
                }
                parent = parent.GetParent();
            }
        }
        catch { }
        return null;
    }
    static string? Extract_AbilityIcon_GP(UUserWidget w)
    {
        try
        {
            // 主界面入口聚焦播报：根基/棍法 + 该入口占用灵光点（2026-08-10 用户定稿格式"根基X点"）
            var cn = w.GetClass().GetFName().ToString();
            bool isAdvance = cn.Contains("_Advance");
            var name = isAdvance ? "棍法" : "根基";
            var key = isAdvance ? "Advanced" : "Base";
            var spent = TalentOverviewSpeaker.GetSpent(key);
            return spent.HasValue ? $"{name}{spent.Value}点" : name;
        }
        catch { }
        return null;
    }
    static string? Extract_InventoryItem(UUserWidget w)
    {
        try
        {
            // 行囊网格布局观察（2026-08-27 待用户实测定列数）：行囊格子是 TileView
            // 虚拟化列表，静态看不到每行几格 → 聚焦时记录控件树信息供推算
            if (GameState.IsPageOpen((int)EnPageID.BagMain))
                DumpBagGrid(w);

            // 记录当前聚焦物品（供 Y 键查看描述使用）
            BagItemTracker.UpdateFromSlot(w);

            var num = B1WidgetResolvers.FindTextByName(w, "TxtNum");
            var itemId = BagItemTracker.CurrentItemId;
            // 行囊页网格布局播报（2026-08-27）：物品格"物品名 xN，X行Y格，共四格"；
            // 空格子"空，X行Y格，共四格"。定位失败回退原播报。
            if (GameState.IsPageOpen((int)EnPageID.BagMain))
            {
                var loc = BagGridLocator.LocateFocused(w);
                if (loc != null)
                {
                    var pos = $"{loc.Value.Row}行{loc.Value.Col}格，共{loc.Value.Cols}格";
                    if (itemId > 0)
                    {
                        var itemName = BagItemTracker.ResolveItemName(itemId);
                        if (itemName != null) return $"{itemName} x{num}，{pos}";
                        return $"[??] x{num}，{pos}";
                    }
                    return $"空，{pos}";
                }
            }
            if (itemId > 0)
            {
                var itemName = BagItemTracker.ResolveItemName(itemId);
                if (itemName != null)
                    return $"{itemName} x{num}";
            }
            if (string.IsNullOrEmpty(num) || num == "0") return "空";
            return $"[??] x{num}";
        }
        catch { }
        return UIScreenTextProvider.FindAnyText(w) ?? "空";
    }

    static long _lastBagGridDumpTick;
    static bool _bagEntryFieldsLogged;

    /// <summary>
    /// 行囊格子布局观察日志（2026-08-27 待用户实测定列数；节流 3s）：
    /// 记录格子控件树层级、兄弟数、条目数据对象类型字段，以及 TileView 首行信息，
    /// 供推算每行几格。
    /// </summary>
    static void DumpBagGrid(UUserWidget w)
    {
        try
        {
            long now = Environment.TickCount;
            if (now - _lastBagGridDumpTick < 3000) return;
            _lastBagGridDumpTick = now;

            var sb = new System.Text.StringBuilder();
            sb.Append($"[BagGrid] 格子 {w.GetFName()} 类 {w.GetType().Name}");
            // 聚焦格子屏幕几何（FlattenHierarchy 才能找到基类方法）：位置+尺寸 → 行列
            try
            {
                var bf = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                         | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.FlattenHierarchy;
                var geoM = w.GetType().GetMethod("GetCachedGeometry", bf);
                var geo = geoM?.Invoke(w, null);
                if (geo != null)
                {
                    foreach (var mn in new[] { "GetLocalSize", "GetAbsolutePosition", "GetAbsoluteSize", "GetSize" })
                    {
                        var m = geo.GetType().GetMethod(mn, Type.EmptyTypes);
                        if (m != null) { try { sb.Append($" | 格子.{mn}={m.Invoke(geo, null)}"); } catch { } }
                    }
                }
            }
            catch { }
            var p = w.GetParent();
            if (p != null && p.IsValidLowLevel())
            {
                sb.Append($" | 父 {p.GetFName()} 类 {p.GetType().Name} 子数 {p.GetChildrenCount()}");
                var gp = p.GetParent();
                if (gp != null && gp.IsValidLowLevel())
                    sb.Append($" | 祖父 {gp.GetFName()} 类 {gp.GetType().Name} 子数 {gp.GetChildrenCount()}");
            }
            // 条目数据对象字段（一次性记录，找行/列/索引字段线索）
            if (!_bagEntryFieldsLogged)
            {
                _bagEntryFieldsLogged = true;
                try
                {
                    var entryField = w.GetType().GetField("CurEntryItemObj",
                        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                    var entry = entryField?.GetValue(w);
                    if (entry != null)
                        sb.Append($" | 条目类型 {entry.GetType().Name} 字段[{string.Join("/", entry.GetType().GetFields(
                            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                            .Select(f => f.Name).Take(25))}]");
                }
                catch { }
            }
            // 沿父链找 TileView，尝试读首行号（GetFirstLine 反射调用，失败跳过）
            var parent = p;
            for (var tv = parent; tv != null && tv.IsValidLowLevel(); tv = tv.GetParent())
            {
                if (tv.GetType().Name.IndexOf("TileView", StringComparison.OrdinalIgnoreCase) < 0) continue;
                try
                {
                    var m = tv.GetType().GetMethod("GetFirstLine", Type.EmptyTypes);
                    var v = m?.Invoke(tv, null);
                    sb.Append($" | TileView 首行={v}");
                }
                catch { }
                break;
            }
            // 从页面根找 TileView 实例，dump 布局关键数据（2026-08-27 定列数用）：
            // 条目宽/高/间距 + 可视宽度 → 列数 = (W+spacing)/(ew+spacing)；顺带 dump 全部方法名（一次性）
            DumpTileView(sb, w);
            // 行囊数据层（DSBagMain.ItemPanelDS）：LinePosList=每行起始索引 / ActiveItem=激活索引
            DumpItemPanel(sb, w);
            A11yLog.Info(sb.ToString());
        }
        catch { }
    }

    static void DumpItemPanel(System.Text.StringBuilder sb, UUserWidget w)
    {
        try
        {
            var mgr = GSG.UIMgr;
            if (mgr == null) return;
            var pages = mgr.GetAllShowingPage();
            if (pages == null) return;
            var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                        | System.Reflection.BindingFlags.Instance;
            foreach (var pg in pages)
            {
                if (pg == null) continue;
                foreach (var f in pg.GetType().GetFields(flags))
                {
                    object? v = null;
                    try { v = f.GetValue(pg); } catch { continue; }
                    if (v == null) continue;
                    var tn = v.GetType().Name;
                    if (tn != "DSBagMain") continue;
                    sb.Append($" | 数据层字段={f.Name} 类={tn}");
                    var ipF = v.GetType().GetField("ItemPanelDS", flags);
                    var ip = ipF?.GetValue(v);
                    if (ip == null) break;
                    sb.Append($" | ItemPanel类={ip.GetType().Name}");
                    // LinePosList：每行起始索引（GSUIBiProp 包装）
                    var lpl = ip.GetType().GetField("LinePosList", flags)?.GetValue(ip);
                    var lplv = ReadBiPropValue(lpl);
                    AppendListInfo(sb, "LinePosList", lplv);
                    // 激活条目索引
                    foreach (var fn in new[] { "ActiveItem", "InnerActiveItem", "ShouldActiveItem" })
                    {
                        var av = ReadBiPropValue(ip.GetType().GetField(fn, flags)?.GetValue(ip));
                        if (av != null) sb.Append($" | {fn}={av}");
                    }
                    // 空格子索引/列表（聚焦空格子时定位行列用）
                    try
                    {
                        var nii = ip.GetType().GetField("NoneItemIdx", flags)?.GetValue(ip);
                        if (nii != null) sb.Append($" | NoneItemIdx={nii}");
                        var nil = ip.GetType().GetField("NoneItemList", flags)?.GetValue(ip);
                        AppendListInfo(sb, "NoneItemList", ReadBiPropValue(nil));
                    }
                    catch { }
                    // ItemList 总数 + 聚焦数据索引
                    var il = ip.GetType().GetField("ItemList", flags)?.GetValue(ip);
                    var ilv = ReadBiPropValue(il);
                    AppendListInfo(sb, "ItemList", ilv);
                    if (ilv != null)
                    {
                        var cnt = TryGetCount(ilv);
                        var target = BagItemTracker.TryGetEntryDataStore(w);
                        if (cnt.HasValue && cnt > 0 && target != null)
                            sb.Append($" | 聚焦数据索引={FindIndex(ilv, target, cnt.Value)}");
                        // 子列表结构（一次性）
                        if (!_itemListStructureLogged)
                        {
                            _itemListStructureLogged = true;
                            try
                            {
                                var itemProp = ilv.GetType().GetProperty("Item");
                                var first = itemProp?.GetValue(ilv, new object[] { 0 });
                                if (first != null)
                                {
                                    sb.Append($" | 子列表类型={first.GetType().Name}");
                                    var ic = TryGetCount(first);
                                    if (ic.HasValue) sb.Append($" | 首子列表数={ic}");
                                    var iip = first.GetType().GetProperty("Item");
                                    var fe = iip?.GetValue(first, new object[] { 0 });
                                    if (fe != null) sb.Append($" | 首元素={fe} 类={fe.GetType().Name}");
                                }
                            }
                            catch { }
                        }
                    }
                    return;
                }
            }
        }
        catch { }
    }

    static object? ReadBiPropValue(object? prop)
    {
        if (prop == null) return null;
        try
        {
            var p = prop.GetType().GetProperty("Value");
            if (p != null) { try { return p.GetValue(prop); } catch { } }
            var f = prop.GetType().GetField("MValue",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            if (f != null) { try { return f.GetValue(prop); } catch { } }
        }
        catch { }
        return null;
    }

    static void AppendListInfo(System.Text.StringBuilder sb, string name, object? v)
    {
        if (v == null) { sb.Append($" | {name}=null"); return; }
        var c = TryGetCount(v);
        sb.Append($" | {name}类型={v.GetType().Name}");
        if (!c.HasValue) { sb.Append($" | {name}={v}"); return; }
        sb.Append($" | {name}数={c}");
        if (c > 0 && c <= 40)
        {
            try
            {
                var itemProp = v.GetType().GetProperty("Item");
                var parts = new List<string>();
                for (int i = 0; i < c.Value; i++)
                {
                    object? e = null;
                    try { e = itemProp?.GetValue(v, new object[] { i }); } catch { break; }
                    parts.Add(e?.ToString() ?? "null");
                }
                sb.Append($" | {name}=[{string.Join("/", parts)}]");
            }
            catch { }
        }
    }

    static bool _tileViewMethodsLogged;
    static bool _itemListStructureLogged;

    // FlattenHierarchy：USharp 包装类方法/字段常声明在基类，GetMethod/GetField 默认不搜基类
    static readonly System.Reflection.BindingFlags _flagsFlat =
        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
        | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.FlattenHierarchy;

    /// <summary>通用取容器元素数（b1 包装容器：Num/Count/Length 属性或方法）</summary>
    static int? TryGetCount(object? o)
    {
        if (o == null) return null;
        try
        {
            var t = o.GetType();
            foreach (var mn in new[] { "Num", "Count", "Length" })
            {
                var p = t.GetProperty(mn);
                if (p != null) { try { return Convert.ToInt32(p.GetValue(o)); } catch { } }
                var m = t.GetMethod(mn, Type.EmptyTypes);
                if (m != null) { try { return Convert.ToInt32(m.Invoke(o, null)); } catch { } }
            }
        }
        catch { }
        return null;
    }

    /// <summary>在容器里找目标数据对象的索引（引用相等，回退 ToString/条目 DataStore 字段匹配；
    /// 外层元素为嵌套容器时递归内层）</summary>
    static int FindIndex(object list, object? target, int count)
    {
        try
        {
            var itemProp = list.GetType().GetProperty("Item");
            var ts = target?.ToString();
            for (int i = 0; i < count && i < 1000; i++)
            {
                object? e = null;
                try { e = itemProp?.GetValue(list, new object[] { i }); } catch { return -1; }
                if (e == null) continue;
                if (ReferenceEquals(e, target)) return i;
                if (ts != null && e.ToString() == ts) return i;
                try
                {
                    var ds = e.GetType().GetField("DataStore",
                        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.GetValue(e);
                    if (ReferenceEquals(ds, target)) return i;
                }
                catch { }
                var innerCount = TryGetCount(e);
                if (innerCount.HasValue && innerCount > 0)
                {
                    var innerIdx = FindIndex(e, target, innerCount.Value);
                    if (innerIdx >= 0) return i;
                }
            }
        }
        catch { }
        return -1;
    }

    static void DumpTileView(System.Text.StringBuilder sb, UUserWidget w)
    {
        try
        {
            var mgr = GSG.UIMgr;
            if (mgr == null) return;
            var pages = mgr.GetAllShowingPage();
            if (pages == null) return;
            var flags = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                        | System.Reflection.BindingFlags.Instance;
            foreach (var pg in pages)
            {
                if (pg == null) continue;
                foreach (var f in pg.GetType().GetFields(flags))
                {
                    object? v = null;
                    try { v = f.GetValue(pg); } catch { continue; }
                    if (v == null || v is not UnrealEngine.UMG.UWidget uw2 || !uw2.IsValidLowLevel()) continue;
                    if (uw2.GetType().Name.IndexOf("TileView", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    sb.Append($" | TV字段={f.Name} 类={uw2.GetType().Name}");
                    foreach (var mn in new[] { "GetFirstLine", "GetEntryWidth", "GetEntryHeight", "GetChildrenCount" })
                    {
                        var m = uw2.GetType().GetMethod(mn, Type.EmptyTypes);
                        if (m != null) { try { sb.Append($" | {mn}={m.Invoke(uw2, null)}"); } catch { } }
                    }
                    // 列数/行数/列表总数（2026-08-27 定行列权威数据；FlattenHierarchy 找基类方法）
                    foreach (var mn in new[] { "GetColumnNum", "GetRowNum", "GetNumItems" })
                    {
                        var m = uw2.GetType().GetMethod(mn, _flagsFlat);
                        if (m != null) { try { sb.Append($" | {mn}={m.Invoke(uw2, null)}"); } catch { } }
                    }
                    // 聚焦条目在网格列表里的索引（游戏自身导航用 GetIndexForItem，权威索引）
                    try
                    {
                        var eo = w.GetType().GetField("CurEntryItemObj", _flagsFlat)?.GetValue(w);
                        if (eo != null)
                        {
                            foreach (var m in uw2.GetType().GetMethods(_flagsFlat))
                            {
                                if (m.Name != "GetIndexForItem" || m.GetParameters().Length != 1) continue;
                                try { sb.Append($" | GetIndexForItem={m.Invoke(uw2, new[] { eo })}"); } catch { }
                                break;
                            }
                        }
                    }
                    catch { }
                    var sp = uw2.GetType().GetProperty("EntrySpacing");
                    if (sp != null) { try { sb.Append($" | EntrySpacing={sp.GetValue(uw2)}"); } catch { } }
                    // 滚动参数（可能直接含列数）/ 条目尺寸 / 内部面板 / 可视条目数 / 列表总数
                    try
                    {
                        var spProp = uw2.GetType().GetProperty("ScrollParams");
                        var spv = spProp?.GetValue(uw2);
                        if (spv != null)
                        {
                            sb.Append($" | ScrollParams类={spv.GetType().Name}");
                            foreach (var f2 in spv.GetType().GetFields(flags))
                            {
                                object? v2 = null;
                                try { v2 = f2.GetValue(spv); } catch { continue; }
                                if (v2 != null) sb.Append($" | SP.{f2.Name}={v2}");
                            }
                            foreach (var p2 in spv.GetType().GetProperties(flags))
                            {
                                if (p2.GetIndexParameters().Length > 0) continue;
                                object? v3 = null;
                                try { v3 = p2.GetValue(spv); } catch { continue; }
                                if (v3 != null) sb.Append($" | SP.{p2.Name}={v3}");
                            }
                        }
                    }
                    catch { }
                    try
                    {
                        var isProp = uw2.GetType().GetProperty("ItemSize");
                        if (isProp != null) sb.Append($" | ItemSize={isProp.GetValue(uw2)}");
                    }
                    catch { }
                    try
                    {
                        var tvp = uw2.GetType().GetProperty("TileViewPanel");
                        var panel = tvp?.GetValue(uw2);
                        if (panel != null)
                        {
                            sb.Append($" | Panel类={panel.GetType().Name}");
                            var bf = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
                                     | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.FlattenHierarchy;
                            var gcM = panel.GetType().GetMethod("GetChildrenCount", bf);
                            if (gcM != null) { try { sb.Append($" | Panel子数={gcM.Invoke(panel, null)}"); } catch { } }
                            var caM = panel.GetType().GetMethod("GetChildAt", new[] { typeof(int) });
                            if (caM != null)
                            {
                                try
                                {
                                    var parts = new List<string>();
                                    var cntObj = gcM?.Invoke(panel, null);
                                    int pc = cntObj is int pci ? pci : 0;
                                    for (int i = 0; i < pc && i < 20; i++)
                                    {
                                        var child = caM.Invoke(panel, new object[] { i });
                                        if (child is UnrealEngine.UMG.UWidget cw && cw.IsValidLowLevel())
                                            parts.Add(cw.GetFName().ToString());
                                    }
                                    sb.Append($" | Panel子项=[{string.Join("/", parts)}]");
                                }
                                catch { }
                            }
                            var szM = panel.GetType().GetMethod("GetCachedGeometry", bf);
                            var geo = szM?.Invoke(panel, null);
                            var lszM = geo?.GetType().GetMethod("GetLocalSize");
                            var lsz = lszM?.Invoke(geo, null);
                            if (lsz != null) sb.Append($" | Panel尺寸={lsz}");
                            var absM = geo?.GetType().GetMethod("GetAbsolutePosition");
                            var abs = absM?.Invoke(geo, null);
                            if (abs != null) sb.Append($" | Panel位置={abs}");
                        }
                    }
                    catch { }
                    // 滚动偏移（像素/条目）
                    try
                    {
                        var soM = uw2.GetType().GetMethod("GetScrollOffset");
                        var so = soM?.Invoke(uw2, null);
                        if (so != null) sb.Append($" | ScrollOffset={so}");
                    }
                    catch { }
                    try
                    {
                        var gdM = uw2.GetType().GetMethod("GetDisplayedEntryWidgets");
                        var gd = gdM?.Invoke(uw2, null);
                        if (gd != null)
                        {
                            sb.Append($" | 可视条目类型={gd.GetType().Name}");
                            var n = TryGetCount(gd);
                            if (n.HasValue) sb.Append($" | 可视条目={n}");
                        }
                    }
                    catch { }
                    // 列表总数 + 当前聚焦格子数据在列表中的索引（2026-08-27 定列数核心）：
                    // 用户移动光标时索引序列（0,1,2,3 或 0,4,8…）直接实锤每行几格
                    try
                    {
                        var glM = uw2.GetType().GetMethod("GetListItems");
                        var gl = glM?.Invoke(uw2, null);
                        if (gl != null)
                        {
                            sb.Append($" | 列表类型={gl.GetType().Name}");
                            var target = BagItemTracker.TryGetEntryDataStore(w);
                            var total = TryGetCount(gl);
                            if (total.HasValue) sb.Append($" | 列表总数={total}");
                            if (total.HasValue && target != null)
                            {
                                var idx = FindIndex(gl, target, total.Value);
                                sb.Append($" | 聚焦索引={idx}");
                            }
                        }
                    }
                    catch { }
                    if (!_tileViewMethodsLogged)
                    {
                        _tileViewMethodsLogged = true;
                        var names = string.Join("/", uw2.GetType().GetMethods(flags).Select(m2 => m2.Name).Where(n => n.Length < 40).Distinct().Take(60));
                        A11yLog.Info($"[BagGrid] TileView 方法名: {names}");
                    }
                    return;
                }
            }
        }
        catch { }
    }

    static string? Extract_QuickItem(UUserWidget w)
    {
        try
        {
            // 记录当前聚焦随身之物（供 Y 键查看描述）
            BagItemTracker.UpdateFromQuickSlot(w);

            var num = B1WidgetResolvers.FindTextByName(w, "TxtNum");

            var pos = B1WidgetResolvers.GetQuickItemPosition(w) - 1;
            if (pos >= 0)
            {
                var itemName = B1WidgetResolvers.ResolveQuickItemNameByPos(pos);
                // 行囊页随身物品结构观察（2026-08-27 用户实测：行囊底部一行 4 格，无葫芦）
                if (GameState.IsPageOpen((int)EnPageID.BagMain) && !GameState.IsPageOpen((int)EnPageID.EquipMain))
                    A11yLog.Info($"[BagGrid] 随身物品 pos={pos} 类={w.GetType().Name} 名={w.GetFName()} 物品={itemName}");
                // 披挂页第四行随身物品（2026-08-27）：随身物品槽位约定索引 14~17，
                // 行内第 2~5 格（第 1 格是葫芦）→ "随身物品：丹药，四行二格，共五格"。
                // 行囊随身页签等其他页面保持原逻辑。
                if (GameState.IsPageOpen((int)EnPageID.EquipMain))
                {
                    var qidx = 14 + pos;
                    // 方向键尾缀（2026-08-27 用户实机确认：随身之物从左往右 = 上/右/下/左，
                    // 战斗里 LT+该方向键直接用这格物品——盲人玩家听完播报即可盲操）
                    var dirText = EquipLayout.ShortcutDirection(pos) is { } d ? $"，对应{d}键" : "";
                    if (itemName != null)
                        return $"{EquipLayout.SlotName(qidx)}：{itemName}，{EquipLayout.PositionText(qidx)}{dirText}";
                    return $"{EquipLayout.SlotName(qidx)}（空），{EquipLayout.PositionText(qidx)}{dirText}";
                }
                // 行囊页底部随身行（2026-08-27 用户实锤：16 格物品区 4 行 + 底部随身行
                // = 第 5 行，一行四格，无葫芦）→ "随身物品：避凶药，五行一格，共四格"。
                // 方向键尾缀：与披挂页同一套 Position 0~3（2026-08-27 用户实机确认左→右上/右/下/左）
                if (GameState.IsPageOpen((int)EnPageID.BagMain))
                {
                    var dirText = EquipLayout.ShortcutDirection(pos) is { } d ? $"，对应{d}键" : "";
                    if (itemName != null)
                        return $"随身物品：{itemName}，五行{pos + 1}格，共四格{dirText}";
                    return $"随身物品（空），五行{pos + 1}格，共四格{dirText}";
                }
                if (itemName != null)
                    return $"{itemName} x{num}";
                return "随身之物 (空)";
            }

            var empty = string.IsNullOrEmpty(num) || num == "0";
            if (empty) return "随身之物 (空)";
            return $"随身之物 [??] x{num}";
        }
        catch { }
        return UIScreenTextProvider.FindAnyText(w) ?? "随身之物 [??]";
    }

    static string? Extract_GearItem(UUserWidget w)
    {
        try
        {
            // 记录当前聚焦珍玩槽（供 Y 键查看描述）
            BagItemTracker.UpdateFromEquipSlot(w);

            var name = w.GetFName().ToString();
            if (string.IsNullOrEmpty(name) || name.Contains("Default"))
                return "珍玩 [??]";

            string? slotLabel = name switch
            {
                "BI_EquipSlotItem_8" => "老葫芦",
                "BI_EquipSlotItem_9" => "珍玩·一",
                "BI_EquipSlotItem_10" => "珍玩·二",
                _ => null
            };

            var idx = B1WidgetResolvers.ParseSlotIndex(name);
            if (idx >= 0)
            {
                var itemName = B1WidgetResolvers.ResolveEquipName(idx);
                // 披挂页槽位布局播报（2026-08-27）："葫芦：老葫芦，四行一格，共五格"。
                // 非披挂页保持原逻辑（slotLabel 兜底）。
                if (GameState.IsPageOpen((int)EnPageID.EquipMain))
                {
                    if (itemName != null)
                        return $"{EquipLayout.SlotName(idx)}：{itemName}，{EquipLayout.PositionText(idx)}";
                    return $"{EquipLayout.SlotName(idx)}（空），{EquipLayout.PositionText(idx)}";
                }
                if (itemName != null)
                    return slotLabel != null ? $"{slotLabel} - {itemName}" : itemName;
                return slotLabel != null ? $"{slotLabel} (空)" : "珍玩 (空)";
            }

            return slotLabel != null ? $"{slotLabel} [??]" : $"珍玩 [??]";
        }
        catch { }
        return "珍玩 [??]";
    }

    static string? Extract_EquipItem(UUserWidget w)
    {
        try
        {
            // 记录当前聚焦装备槽（供 Y 键查看描述）
            BagItemTracker.UpdateFromEquipSlot(w);

            var name = w.GetFName().ToString();
            if (string.IsNullOrEmpty(name) || name.Contains("Default"))
                return "装备 [??]";

            // 仅当控件名是"BI_EquipSlotItem_N"格式（槽位）时按槽位解析；
            // "BI_EquipItem_C_2147309225" 等动态条目实例编号不是槽位号（ParseSlotIndex 会误解析大数字）
            var idx = name.Contains("SlotItem_") ? B1WidgetResolvers.ParseSlotIndex(name) : -1;
            if (idx >= 0)
            {
                // 披挂页（EquipMain）槽位布局播报（2026-08-27）：
                // "武器：柳木棍，一行一格，共三格"。非披挂页（炼精/泡制/拾遗等复用
                // BI_EquipItem 系类名）保持原样，不带布局。
                var inEquipPage = GameState.IsPageOpen((int)EnPageID.EquipMain);
                // 精魄槽（EEquipSlotType.SoulSkill=7，法宝旁，2026-08-14 适配）：
                // 数据在 Wear.WearSoulSkill，不走 EquipList → 独立解析
                if (idx == (int)EEquipSlotType.SoulSkill)
                {
                    BagItemTracker.UpdateFromSoulSkillSlot(w);
                    var soulName = BagItemTracker.ResolveSoulSkillName(BagItemTracker.CurrentSoulSkillId);
                    if (soulName != null)
                        return inEquipPage ? $"{EquipLayout.SlotName(idx)}：{soulName}，{EquipLayout.PositionText(idx)}" : soulName;
                    return inEquipPage ? $"{EquipLayout.SlotName(idx)}（空），{EquipLayout.PositionText(idx)}" : "精魄 (空)";
                }
                var itemName = B1WidgetResolvers.ResolveEquipName(idx);
                if (itemName != null)
                    return inEquipPage ? $"{EquipLayout.SlotName(idx)}：{itemName}，{EquipLayout.PositionText(idx)}" : itemName;
                return inEquipPage ? $"{EquipLayout.SlotName(idx)}（空），{EquipLayout.PositionText(idx)}" : "装备 (空)";
            }

            // 二级替换页/列表条目（BI_EquipItem_C 等 VIBagItem 系）：行囊同款链路
            // 条目控件 → CurEntryItemObj(UserObjectListEntryParams) → DataStore
            // （DSEquipSlot → EquipSlot(DSRoleEquip) → EquipId / DSRoleEquip / DSAccessoryProp.Id）→ 装备表名字
            var ds = BagItemTracker.TryGetEntryDataStore(w);
            var itemId = BagItemTracker.TryGetIdFromDataStore(ds);
            if (itemId > 0)
            {
                // 精魄条目（更换精魄列表，2026-08-14 适配）：精魄走 SoulSkillDesc/物品表，
                // 不走 GetEquipDesc → 独立解析（原走 UpdateFromEquipEntry 致 Y 键无描述）
                if (ds?.GetType().Name == "DSRoleSoulSkill"
                    || GameDBRuntime.GetSoulSkillDesc(itemId) != null)
                {
                    BagItemTracker.UpdateFromSoulSkillEntry(itemId);
                    var soulName = BagItemTracker.ResolveSoulSkillName(itemId);
                    if (soulName != null) return soulName;
                    return "精魄 [??]";
                }
                // 记录条目装备 ID（供 Y 键描述；2026-08-09 修复：动态条目槽位解析拿不到 ID）
                BagItemTracker.UpdateFromEquipEntry(itemId);
                var itemName = B1WidgetResolvers.ResolveEquipNameById(itemId);
                if (itemName == null)
                    itemName = BagItemTracker.ResolveItemName(itemId);
                if (itemName != null)
                    return itemName;
                return "装备 [??]";
            }
            // 有数据对象但无 ID = 空格子
            if (ds != null)
                return "装备 (空)";

            return $"装备 {name} [??]";
        }
        catch { }
        return "装备 [??]";
    }
    static string? Extract_Interact(UUserWidget w)
    {
        var item = B1WidgetResolvers.FindTextByName(w, "TxtItem");
        var tips = B1WidgetResolvers.FindTextByName(w, "TxtTips");
        if (item != null && tips != null) return $"交互 - {item} - {tips}";
        if (item != null) return $"交互 - {item}";
        if (tips != null) return $"交互 - {tips}";
        return UIScreenTextProvider.FindAnyText(w);
    }

    static string? Extract_InputTipsOne(UUserWidget w)
    {
        var desc = B1WidgetResolvers.FindTextByName(w, "TxtDesc");
        var keyName = GSInputKeyReader.TranslateKeyName(ReadKeyFromIconWidget(w, "InputIcon"));

        if (!string.IsNullOrEmpty(keyName) && !string.IsNullOrEmpty(desc))
            return $"按键 {keyName}: {desc}";
        if (!string.IsNullOrEmpty(desc))
            return desc;
        if (!string.IsNullOrEmpty(keyName))
            return $"按键 {keyName}";
        return null;
    }

    static string? Extract_InputActionIcon(UUserWidget w)
    {
        var name = B1WidgetResolvers.FindTextByName(w, "TxtName");
        var iconWidget = GSUIUtil.FindChildWidget(w, "InputIcon");
        var keyName = GSInputKeyReader.ReadKeyNameFromIcon(iconWidget);
        keyName = GSInputKeyReader.TranslateKeyName(keyName);

        if (!string.IsNullOrEmpty(keyName) && !string.IsNullOrEmpty(name))
            return $"按键 {keyName}: {name}";
        if (!string.IsNullOrEmpty(name))
            return name;
        if (!string.IsNullOrEmpty(keyName))
            return $"按键 {keyName}";
        return UIScreenTextProvider.FindAnyText(w);
    }

    /// <summary>葫芦/酒升阶格子（申猴页，TileView 动态条目）：行囊同款 DataStore 链路。
    /// 有物品 → 名字（记录供 Y 键详情）；空格子 → "空"（探针实锤：空格子提取文本为空不播）。</summary>
    static string? Extract_GearItemForge(UUserWidget w)
    {
        try
        {
            var ds = BagItemTracker.TryGetEntryDataStore(w);
            var itemId = BagItemTracker.TryGetIdFromDataStore(ds);
            if (itemId > 0)
            {
                BagItemTracker.UpdateFromEquipEntry(itemId);
                var itemName = B1WidgetResolvers.ResolveEquipNameById(itemId);
                if (itemName == null) itemName = BagItemTracker.ResolveItemName(itemId);
                if (itemName != null) return itemName;
                return "升阶物品 [??]";
            }
            if (ds != null) return "空";
            return UIScreenTextProvider.FindAnyText(w) ?? "空";
        }
        catch { }
        return UIScreenTextProvider.FindAnyText(w) ?? "空";
    }

    /// <summary>泡制页泡酒物槽（BI_MaterialListItem_V2_C，TileView 动态条目）：
    /// 行囊同款 DataStore 链路。有物品 → 名字（记录供 Y 键详情）；空格子 → "空"。</summary>
    static string? Extract_MaterialListItem(UUserWidget w)
    {
        try
        {
            var ds = BagItemTracker.TryGetEntryDataStore(w);
            var itemId = BagItemTracker.TryGetIdFromDataStore(ds);
            if (itemId > 0)
            {
                BagItemTracker.UpdateFromDataStore(ds, itemId);
                var itemName = BagItemTracker.ResolveItemName(itemId);
                if (!string.IsNullOrEmpty(itemName)) return itemName;
                return UIScreenTextProvider.FindAnyText(w) ?? "泡酒物 [??]";
            }
            if (ds != null) return "空";
            return UIScreenTextProvider.FindAnyText(w) ?? "空";
        }
        catch { }
        return UIScreenTextProvider.FindAnyText(w) ?? "空";
    }

    /// <summary>泡制页当前仙酿描述项：内部控件名探针未能展开（动态数据），递归收集树内全部文本。</summary>
    static string? Extract_WineDescItem(UUserWidget w)
    {
        try
        {
            var root = WidgetTreeDumper.GetWidgetTreeRoot(w);
            if (root == null) return UIScreenTextProvider.FindAnyText(w);
            var parts = new List<string>();
            CollectAllTexts(root, parts, 0);
            if (parts.Count > 0) return string.Join("，", parts.Take(5));
            return UIScreenTextProvider.FindAnyText(w);
        }
        catch { }
        return null;
    }

    /// <summary>递归收集树内全部文本（富文本取 txt 属性/剥标记，深度与条数受限防刷屏）。</summary>
    static void CollectAllTexts(UWidget? node, List<string> parts, int depth)
    {
        if (node == null || !node.IsValidLowLevel() || depth > 8 || parts.Count >= 8) return;
        try
        {
            var s = node.GetType().GetMethod("GetText", Type.EmptyTypes)?.Invoke(node, null)?.ToString();
            if (!string.IsNullOrEmpty(s) && s != "None")
            {
                var m = System.Text.RegularExpressions.Regex.Match(s, "txt=\"([^\"]*)\"");
                if (m.Success && !string.IsNullOrEmpty(m.Groups[1].Value))
                    s = m.Groups[1].Value;
                var cleaned = System.Text.RegularExpressions.Regex.Replace(s, "<[^>]+>", "");
                if (!string.IsNullOrEmpty(cleaned)) parts.Add(cleaned);
            }
        }
        catch { }
        if (node is UPanelWidget panel)
        {
            var n = panel.GetChildrenCount();
            for (int i = 0; i < n; i++)
            {
                try { CollectAllTexts(panel.GetChildAt(i), parts, depth + 1); }
                catch { }
            }
        }
    }

    #endregion
}
