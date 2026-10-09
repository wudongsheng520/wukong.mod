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
    /// <summary>法术槽位播报留痕的去重键（2026-10-10）：同槽位同文本只写一行日志。
    /// 只在**提取器真的被调用**时写 —— 同入口反复聚焦会被上游
    /// <see cref="TalentEntryDedup"/> 静默掉，所以这里天然不刷屏。</summary>
    static string? _lastSpellSlotLog;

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
        // BI_ReconfirmBtn_C（确认弹窗按钮）**2026-09-30 已退役**：老焦点提取器（题面拼在按钮名后面）
        // 由 BM/UI/ConfirmSpeaker.cs 页面级直读 DSConfirm 取代，原代码与 Lua 原版留档在
        // docs/archive-ue4ss/确认弹窗朗读-老焦点提取器.md。此处不再注册——
        // 未注册的控件类走 UIScreenTextProvider 通用兜底，仍会念出按钮名（切换反馈就靠这一声）。
        register("BUI_InputTipsOne",           Extract_InputTipsOne);
        register("BUI_InputActionIcon",        Extract_InputActionIcon);
        // 申猴页面（2026-08-13 探针实锤）
        register("BI_GearItem_Forge_C",        Extract_GearItemForge);    // 葫芦/酒升阶格子
        register("BI_WineDescItem_V2_C",       Extract_WineDescItem);     // 泡制页仙酿描述项
        register("BI_MaterialListItem_V2_C",   Extract_MaterialListItem); // 泡制页泡酒物槽
        // 土地庙挑战菜单（复战 ID90 / 连战 ID91，2026-09-20 焦点驱动）：
        // 难度/禁制的文字不在焦点条目自身（原来只念得出「长按开启挑战」或干脆空），
        // 改由焦点事件直读条目内控件 + 文案表/数据表，撤掉原 200ms 轮询
        // （用户实测：轮询的焦点不是游戏自己的，跟手度差、易出 bug）
        register("BI_BossRush_LevelBtn",       Extract_BossRushLevelBtn);    // 复战难度条目 BI_Difficulty_{id}
        register("BI_BossRush_DebuffBtn",      Extract_BossRushDebuffBtn);   // 连战禁制条目 BI_BossRush_DebuffBtn_{id}
    }

    #region 设置菜单提取器

    // 2026-09-29（用户拍板）：设置菜单各项**撤掉类型词前缀**，只念「名字（- 值）」。
    // 由来：这页朗读最早是 Lua 版（ue4ss/.../UIHooks/SettingMenu.lua，作者 inkydragon），
    // 原格式是「名字 + 类型 + 值」（如「水平视角翻转 左右单项选择 关闭」），标签页只念名字；
    // 移植到 C# 时翻成了「类型 - 名字 - 值」，还给标签页新加了「标签页 - 」前缀。
    // 盲人用户手柄逐项翻时的实测：标签页 / 多选按钮 / 拖动条 / 下拉框 / 下拉项 / 图标按钮 /
    // 文本按钮 / 按键配置这些类型词全是噪音，名字+值已经够听；且「多选按钮」一词本身也不准
    // （它是左右切换的开关，不是多选）。用户先只点了标签页与多选按钮，随即追加「就是那些
    // 什么图标按钮、拖动条、下拉框之类的全都修了吧」——故本区整块统一，不再逐个保留。
    // 全仓只有本文件在拼这几个词，没有任何模块按它们做判断（删前缀无副作用）。
    // 判空一律用 IsNullOrEmpty 而不是 != null：FindTextByName 碰到空 UTextBlock 会返回 ""，
    // 照原样 return 就会从"念个前缀"退化成"一声不吭"，还跳过 FindAnyText 兜底。
    static string? Extract_SettingTab(UUserWidget w)
    {
        var label = B1WidgetResolvers.FindTextByName(w, "TxtName");
        if (!string.IsNullOrEmpty(label)) return label;
        return UIScreenTextProvider.FindAnyText(w);
    }

    static string? Extract_SettingFixedItem(UUserWidget w)
    {
        var biBtn = GSUIUtil.FindChildWidget(w, "BI_Btn") as UUserWidget;
        if (biBtn == null) return null;

        var label = B1WidgetResolvers.FindTextByName(biBtn, "TxtName");
        var value = B1WidgetResolvers.FindTextByName(w, "TxtDesc");
        // 值读不到就只念名字，别念出个孤零零的破折号；名字也读不到才退回 FindAnyText。
        if (!string.IsNullOrEmpty(label) && !string.IsNullOrEmpty(value)) return $"{label} - {value}";
        if (!string.IsNullOrEmpty(label)) return label;
        return UIScreenTextProvider.FindAnyText(w);
    }

    static string? Extract_SettingMenuItem(UUserWidget w)
    {
        var biBtn1 = GSUIUtil.FindChildWidget(w, "BI_Btn") as UUserWidget;
        if (biBtn1 == null) return null;

        var biBtn2 = GSUIUtil.FindChildWidget(biBtn1, "BI_Btn") as UUserWidget;
        var label = B1WidgetResolvers.FindTextByName(biBtn2, "TxtName");
        var value = B1WidgetResolvers.FindTextByName(biBtn1, "TxtDesc");
        if (!string.IsNullOrEmpty(label) && !string.IsNullOrEmpty(value)) return $"{label} - {value}";
        if (!string.IsNullOrEmpty(label)) return label;
        return UIScreenTextProvider.FindAnyText(w);
    }

    static string? Extract_ModeBtnItem(UUserWidget w)
    {
        // 原念「下拉项 - {名字}」，撤前缀后与通用兜底同义，直接取控件里第一段文本。
        return UIScreenTextProvider.FindAnyText(w);
    }

    static string? Extract_SettingSliderItem(UUserWidget w)
    {
        var biBtn = GSUIUtil.FindChildWidget(w, "BI_Btn") as UUserWidget;
        if (biBtn == null) return null;

        var label = B1WidgetResolvers.FindTextByName(biBtn, "TxtName");
        if (!string.IsNullOrEmpty(label))
        {
            var biSlider = GSUIUtil.FindChildWidget(w, "BI_Slider") as UUserWidget;
            if (biSlider != null)
            {
                var value = B1WidgetResolvers.FindTextByName(biSlider, "TxtNum");
                if (!string.IsNullOrEmpty(value)) return $"{label} - {value}";
                value = UIScreenTextProvider.FindAnyText(biSlider);
                if (!string.IsNullOrEmpty(value)) return $"{label} - {value}";
            }
            return label;
        }
        return UIScreenTextProvider.FindAnyText(w);
    }

    static string? Extract_SettingIconItem(UUserWidget w)
    {
        var biBtn = GSUIUtil.FindChildWidget(w, "BI_Btn") as UUserWidget;
        if (biBtn == null) return null;

        var label = B1WidgetResolvers.FindTextByName(biBtn, "TxtName");
        if (!string.IsNullOrEmpty(label)) return label;
        return UIScreenTextProvider.FindAnyText(w);
    }

    static string? Extract_SettingMainBtn(UUserWidget w)
    {
        var label = B1WidgetResolvers.FindTextByName(w, "TxtName");
        if (!string.IsNullOrEmpty(label))
        {
            // 按键配置行的焦点有时落在"行里的内层按钮"上（不是行根），名字从这里出、
            // 键位得回到行根去读（2026-10-05）。其它设置行的行根没有 ImgKeyIcon，
            // 一路查不到就直接返回名字——行为与改动前完全一致。
            var key = TryReadBoundKeyFromOwnerRow(w, label!);
            if (!string.IsNullOrEmpty(key)) return $"{label} - {key}";
            return label;
        }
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
        if (string.IsNullOrEmpty(label)) return UIScreenTextProvider.FindAnyText(w);

        var key = TryReadKeyNameFromKeyIcon(w, out var diag, out var hasIcon);
        if (string.IsNullOrEmpty(key)) key = ReadKeyFallback(w);
        if (hasIcon)
            A11yLog.Info($"[设置按键] {label} → {(string.IsNullOrEmpty(key) ? "读不到键位" : key)}（{diag}）");
        return string.IsNullOrEmpty(key) ? label : $"{label} - {key}";
    }

    /// <summary>
    /// 读"当前这一行绑的是哪个键"（2026-10-05 新增，按键配置行专用）。
    ///
    /// <para><b>为什么必须这么读：</b>这一页的键位<b>不是文本，也不是 Brush 上的贴图</b>。
    /// 游戏自己的视图 <c>VISettingKeyConfigItem.OnChangeKey</c> 是这么干的——
    /// <c>ImgKeyIcon.GetDynamicMaterial().SetTextureParameterValue("MainTex", 键帽贴图)</c>
    /// （实锤：B1UI.GSUI.GSUIView.MatParaNameMainTex = new FName("MainTex")）。
    /// 也就是说"现在绑的是哪个键"只存在于那个<b>动态材质的贴图参数</b>里：
    /// <c>Brush.ResourceObject</c> 拿到的是材质本身（所以旧代码读出英文材质名或读空，
    /// 最后退回 <c>[??]</c>），行里那个文本控件 <c>TxtKeyName</c> 是蓝图设计期占位符
    /// （Lua 年代读到的固定 "W" 就是它，故本条路彻底不用）。</para>
    ///
    /// <para>贴图资源名形如 <c>Icon_Keyboard_W</c>，翻中文交给
    /// <see cref="GSInputKeyReader"/>（表在 <c>KeyNameLocale.KeyNameMap</c>，键盘/鼠标/手柄都齐）。</para>
    /// </summary>
    /// <param name="rowWidget">按键配置行的行根控件（键帽图是它自己 WidgetTree 里的孩子）</param>
    /// <param name="diag">诊断串：写进 Info 日志，实机一眼看出卡在哪一步</param>
    /// <param name="hasIcon">这一行到底有没有 ImgKeyIcon（没有=不是按键配置行）</param>
    static string? TryReadKeyNameFromKeyIcon(UUserWidget rowWidget, out string diag, out bool hasIcon)
    {
        hasIcon = false;
        diag = "没有 ImgKeyIcon";
        try
        {
            // 注：GSUIUtil.FindChildWidget 就是 UGSE_UMGFuncLib.GetWidgetFromName，只在
            // 该控件自己的 WidgetTree 里找（不穿透嵌套的 UUserWidget），所以这里只会命中
            // 本行的键帽图，不会串到别的行去。
            var icon = GSUIUtil.FindChildWidget(rowWidget, "ImgKeyIcon");
            if (icon == null) return null;
            hasIcon = true;

            if (icon is not UImage img)
            {
                diag = $"ImgKeyIcon 不是 UImage（{WkUtils.GetClassName(icon)}）";
                return null;
            }

            var mat = img.GetDynamicMaterial();
            if (mat == null) { diag = "ImgKeyIcon 没有动态材质"; return null; }

            string? raw = null, other = null;
            foreach (var tex in mat.TextureParameterValues)
            {
                if (tex.ParameterValue == null) continue;
                var pname = tex.ParameterInfo.Name.ToString();
                var tname = tex.ParameterValue.GetName();
                if (other == null) other = $"{pname}={tname}";
                if (pname == "MainTex") { raw = tname; break; }
            }

            if (string.IsNullOrEmpty(raw))
            {
                diag = other == null ? "动态材质里没有贴图参数" : $"动态材质里没有 MainTex（只有 {other}）";
                return null;
            }

            var cn = GSInputKeyReader.TranslateKeyName(raw);
            if (string.IsNullOrEmpty(cn)) { diag = $"MainTex={raw}（翻不成中文）"; return null; }
            diag = $"MainTex={raw} → {cn}";
            return cn;
        }
        catch (Exception ex) { diag = "读键帽贴图异常: " + ex.Message; return null; }
    }

    /// <summary>
    /// 焦点落在"按键配置行里的内层按钮"上时，回到行根读键位（2026-10-05）。
    /// 只认<b>同一行</b>：行根里那个 BI_Btn 的 TxtName 必须跟当前念的名字一致，
    /// 否则宁可不念（防串到隔壁行）。读不到键位就返回 null，调用方退回只念名字。
    /// </summary>
    static string? TryReadBoundKeyFromOwnerRow(UUserWidget innerBtn, string label)
    {
        try
        {
            if (innerBtn.GetOuter() is not UUserWidget row) return null;

            var biBtn = GSUIUtil.FindChildWidget(row, "BI_Btn") as UUserWidget;
            var rowLabel = biBtn != null ? B1WidgetResolvers.FindTextByName(biBtn, "TxtName") : null;
            if (string.IsNullOrEmpty(rowLabel) || rowLabel != label) return null;

            var key = TryReadKeyNameFromKeyIcon(row, out var diag, out var hasIcon);
            if (!hasIcon) return null;   // 不是按键配置行：一声不吭，保持原行为
            A11yLog.Info($"[设置按键] {label} → {(string.IsNullOrEmpty(key) ? "读不到键位" : key)}"
                       + $"（焦点在内层按钮，已回行根读；{diag}）");
            return key;
        }
        catch (Exception ex)
        {
            A11yLog.Info($"[设置按键] 回行根读键位异常: {ex.Message}");
            return null;
        }
    }

    /// <summary>老路兜底（Brush / 控件名 / TxtKeyName 文本）。只认"看着像中文键名"的结果：
    /// 材质名一类的英文垃圾不念（原先会念出英文材质名或 <c>[??]</c>）。</summary>
    static string? ReadKeyFallback(UUserWidget w)
    {
        try
        {
            var old = ReadKeyFromIconWidget(w);
            if (!string.IsNullOrEmpty(old) && old != "[??]" && old.Any(ch => ch >= '\u2e80'))
                return old;
        }
        catch { }

        try
        {
            var txt = B1WidgetResolvers.FindTextByName(w, "TxtKeyName");
            // "W" 是蓝图设计期占位符（见 TryReadKeyNameFromKeyIcon 注释），当没有
            if (!string.IsNullOrEmpty(txt) && txt != "W") return txt;
        }
        catch { }

        return null;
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

    // BI_ReconfirmBtn_C 的 Extract_ReconfirmBtn（老方案：焦点事件上把题面拼在按钮名后面）
    // 已于 2026-09-30 退役删除，原样代码 + Lua 原版见
    // docs/archive-ue4ss/确认弹窗朗读-老焦点提取器.md。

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
    ///
    /// <para><b>2026-10-10 用户："另一边的法术那边的焦点也要适配，别漏了"</b> —— 复核结论：
    /// <b>这一条本来就是通的</b>，GP/KB 两棵树走的是同一个槽位号、同一个
    /// <c>SpellBuildAnnouncer.GetSlotText</c>，句子末尾那段"已用N点"由它拼
    /// （同一类天赋**已花掉**的灵光点，与本事区"根基/棍法"同一条数据，2026-10-11 加）。
    /// 本轮只加了一行**实机对账日志**（同槽位同文本一行），这样用户翻一遍法术槽位，
    /// 日志里就能直接看到那四句里到底有没有点数，不必再回头猜。</para>
    /// </summary>
    static string? Extract_SkillIcon(UUserWidget w)
    {
        try
        {
            var top = GSG.UIMgr?.GetStackTopUIPage();
            if (top != null && top.GetType().Name == "UITalentMain")
            {
                // 槽位号：父链 SkillIconCon{N}_GP（手柄/鼠标那棵）**或** _KB（键盘那棵，2026-10-03 补）。
                // 以前只认 _GP，键盘那棵的四个图标全落到下面写死的"奇术X点"兜底上 ——
                // 四格报同一句话，被"同一句话不重复"那条闸吃掉，实机表现就是
                // "焦点过去了、音效也有，就是不朗读"。两棵树用的是同一个槽位号
                // （UITalentMain 里同一个循环、同一个 ShortcutSpellList），所以 GetSlotText(slot) 通用。
                UWidget? parent = w.GetParent();
                while (parent != null && parent.IsValidLowLevel())
                {
                    var fname = parent.GetFName().ToString();
                    if (fname.StartsWith("SkillIconCon")
                        && (fname.EndsWith("_GP") || fname.EndsWith("_KB")))
                    {
                        var mid = fname.Substring("SkillIconCon".Length);
                        mid = mid.Substring(0, mid.Length - 3);     // 去掉 "_GP" / "_KB"
                        if (int.TryParse(mid, out var slot))
                        {
                            var slotText = SpellBuildAnnouncer.GetSlotText(slot);
                            if (!string.IsNullOrEmpty(slotText))
                            {
                                // 实机对账留痕（2026-10-10）：法术这边（KB 树也走同一条）念出去的整句里
                                // 到底有没有"已用N点"。同槽位同文本只写一行，不刷屏。
                                if (_lastSpellSlotLog != $"{slot}|{slotText}")
                                {
                                    _lastSpellSlotLog = $"{slot}|{slotText}";
                                    A11yLog.Info($"[修行页] 法术槽位{slot}聚焦: 念「{slotText}」");
                                }
                                return slotText;
                            }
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
    /// 修行页=法术整备法术子条目聚焦播报（2026-08-15 适配；2026-09 修复"播报反了"）：
    /// 子条目纯图无文本，名字依赖 DSSpellDetail.CurSelectedSpell / 详情面板 TxtName，
    /// 但游戏用 ActiveDelayEvent 延迟写入（VISpellTypePanel/VISpellChild 聚焦链），
    /// 焦点回调里同步读会拿到上一格的旧名 → 播报反了。
    /// 改为：焦点时先返回占位"法术"，150ms 后延迟补读补播正确名（同 ScheduleTalentCorrection）。
    /// </summary>
    static string? Extract_SpellChild(UUserWidget w)
    {
        try
        {
            var top = GSG.UIMgr?.GetStackTopUIPage();
            if (top != null && top.GetType().Name == "UITalentMain")
            {
                ScheduleSpellChildCorrection();
                return "法术";
            }
        }
        catch { }
        return null;
    }

    /// <summary>法术子条目延迟补播：150ms 后 CurSelectedSpell/TxtName 已更新，再读正确名播报。</summary>
    static void ScheduleSpellChildCorrection()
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
                        if (!SpellBuildAnnouncer.IsSpellConfigView()) return;   // 页面已切走/切视图则放弃
                        var text = SpellBuildAnnouncer.GetChildText();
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
    /// 修行页左侧「本事」区两个入口（根基/棍法）的聚焦播报文本 —— 这一页 GP/KB 两棵树共用一句。
    ///
    /// <para><b>形如 <c>BI_AbilityIcon_KB_Basic_C</c> 的两个图标本身一个字都没有</b>
    /// （控件树实锤：<c>BUI_TalentMain_C</c> 的 <c>AbilityIcon1_KB</c>/<c>AbilityIcon2_KB</c>
    /// 底下只有 <c>HoverRoot</c>／<c>ImgItem</c>/<c>ImgHitArea</c>/<c>ImgRedPoint</c>/<c>FocusWidget</c>，
    /// 没有任何文本控件），名字只能另有来源：
    /// ① 页面左侧看板 —— <c>LeftRoot</c> → <c>ContentAbilityRoot</c> 的
    /// <c>[0] TxtAbilityTitle</c>（"本事"，**蓝图里写死的静态文本**，全页只有
    /// <c>TxtAbilityTypeTitle</c>/<c>TxtAbilityTypeDesc</c> 会被 <c>UITalentMain.UpdateFocusState</c>
    /// （<c>:1041-1048</c>）按当前类型改写，反编译全仓搜不到任何一处写 <c>TxtAbilityTitle</c>）；
    /// ② 图标控件自己的**类名**（<c>..._Basic_C</c>＝根基 / <c>..._Advance_C</c>＝棍法，
    /// 与左手柄树那两个图标同款命名，2026-08-10 起就这么用）。</para>
    ///
    /// <para><b>本条要修的问题（2026-10-10 用户）</b>：这一页**键盘**（KB 树）翻到这两个入口时
    /// 只念得出「本事：根基」这种分类名，**听不到这一分类占用了多少灵光点**；手柄那棵树一直念的是
    /// 「根基3点」。根因就是 KB 那一支以前只取看板上的两段文字、从没取过点数
    /// （<c>DSLearnTalent.LearnSpellPointTotalNumDic</c> 里那一类**已花掉**的灵光点，
    /// 与手柄同一条数据，见 <see cref="TalentOverviewSpeaker.GetSpent"/>）。
    /// 现在两棵树都走这里：**看板名（本事＋根基/棍法）＋ 空格 ＋ 占用点数**，
    /// 与屏幕上的排布逐字对应（用户 2026-10-10 定稿："本事根基 3点"）。
    /// 点数是**追加**的，读不到时退回只念看板名，一个字都不会比原来少。</para>
    ///
    /// <para>为什么看板走 <c>TxtAbilityTypeTitle</c> 反向名：这一页的 <c>TxtAbilityTitle</c> 正是
    /// 被<strong>通用兜底</strong>挑走的那个（<c>UIScreenTextProvider.FindAnyText</c> 的候选名列表里
    /// "TxtAbilityTitle" 排在 "TxtAbilityTypeTitle" 前面），所以 KB 这条路以前才只念得出「本事」——
    /// 这里不再"找页面上第一段文字"，而是**点名**要那两段。
    /// 念名的那半句还有一道对账闸：看板上的类型名必须与这一格的**类名**对得上
    /// （<c>..._Basic_C</c>＝根基 / <c>..._Advance_C</c>＝棍法），
    /// 对不上（读到上一格的残留）就只念类名那半句 —— 宁可少念两个字，绝不把名字念反。</para>
    /// </summary>
    static string? BuildAbilityEntryText(UUserWidget w)
    {
        try
        {
            // 类名定"这是两根里的哪一根"（不依赖页面上任何可能滞后的文本）
            var cn = w.GetClass().GetFName().ToString();
            bool isAdvance = cn.Contains("_Advance");
            string name = isAdvance ? "棍法" : "根基";
            string key = isAdvance ? "Advanced" : "Base";

            // 看板名（本事 ＋ 根基/棍法）：页面树上按名取，取不到才退回按类名拼
            var page = GSG.UIMgr?.GetStackTopUIPage();
            var root = page?.GetRootBUIWidget();
            string? title = B1WidgetResolvers.FindTextByName(root, "TxtAbilityTitle");
            string? typeTitle = B1WidgetResolvers.FindTextByName(root, "TxtAbilityTypeTitle");
            string shown;
            if (!string.IsNullOrEmpty(title) && !string.IsNullOrEmpty(typeTitle)
                && typeTitle!.IndexOf(name, StringComparison.Ordinal) >= 0)
            {
                // 看板那一段**必须与这一格的类名对得上**才算数：万一读到的还是上一格的残留
                // （另一棵树刚聚焦过），照抄就会把名字念反 —— 这种时候宁可只念类名那半句。
                shown = $"{title}{typeTitle}";
            }
            else
            {
                shown = name;
                A11yLog.Debug($"[修行页] 左侧看板名没读全或与这一格对不上（本事={(title ?? "（空）")}，"
                              + $"类型={(typeTitle ?? "（空）")}，这一格={name}），按类名念「{name}」");
            }

            // 该分类已占用的灵光点（读 0 时 GetSpent 会安排一次延迟确认，值变了才补播）
            var spent = TalentOverviewSpeaker.GetSpent(key);
            string text = spent.HasValue ? $"{shown} {spent.Value}点" : shown;

            // 实机对账留痕：这一句念出去了没有、点数是几个（只进日志，不参与判断）
            A11yLog.Info($"[修行页] 本事区入口聚焦({(isAdvance ? "棍法" : "根基")}#{cn}): 念「{text}」");
            return text;
        }
        catch { }
        return null;
    }

    /// <summary>修行页＝本事区键盘侧（KB 树）入口聚焦：
    /// 「本事根基 3点 / 本事棍法 5点」（2026-10-10 用户定稿；以前只念「本事：根基」不含点数）。</summary>
    static string? Extract_AbilityIcon_KB(UUserWidget w) => BuildAbilityEntryText(w);

    /// <summary>修行页＝本事区手柄侧（GP 树）入口聚焦：与键盘侧同一句
    /// （以前念「根基3点」，2026-10-10 起与键盘侧统一成「本事根基 3点」）。</summary>
    static string? Extract_AbilityIcon_GP(UUserWidget w) => BuildAbilityEntryText(w);
    static string? Extract_InventoryItem(UUserWidget w)
    {
        try
        {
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
    /// 有物品 → 名字 + 行列；空格子 → "空" + 行列（2026-08-29 加行列，格式与行囊/商店一致）。</summary>
    static string? Extract_GearItemForge(UUserWidget w)
    {
        try
        {
            var ds = BagItemTracker.TryGetEntryDataStore(w);
            var itemId = BagItemTracker.TryGetIdFromDataStore(ds);
            // 行列：按葫芦页/酒页各自持有的 DataStore 认领 TileView（2026-08-29）
            string? pos = null;
            if (GameState.IsPageOpen((int)EnPageID.HuluStrength)
                || GameState.IsPageOpen((int)EnPageID.WineStrength))
            {
                var loc = BagGridLocator.LocateFocusedIn(w, "DSHuluStrength", "DSWineStrength");
                if (loc != null) pos = $"{loc.Value.Row}行{loc.Value.Col}格，共{loc.Value.Cols}格";
            }
            if (itemId > 0)
            {
                BagItemTracker.UpdateFromEquipEntry(itemId);
                var itemName = B1WidgetResolvers.ResolveEquipNameById(itemId)
                               ?? BagItemTracker.ResolveItemName(itemId);
                if (itemName != null) return pos == null ? itemName : $"{itemName}，{pos}";
                return pos == null ? "升阶物品 [??]" : $"升阶物品 [??]，{pos}";
            }
            if (ds != null) return pos == null ? "空" : $"空，{pos}";
            return UIScreenTextProvider.FindAnyText(w) ?? (pos == null ? "空" : $"空，{pos}");
        }
        catch { }
        return UIScreenTextProvider.FindAnyText(w) ?? "空";
    }

    /// <summary>泡制页泡酒物槽（BI_MaterialListItem_V2_C，TileView 动态条目）：
    /// 行囊同款 DataStore 链路。有物品 → 名字 + 效果 + 行列；空格子 → "空" + 行列
    /// （2026-08-29 加行列；2026-08-30 补泡酒物效果——之前只报名字缺效果）。</summary>
    static string? Extract_MaterialListItem(UUserWidget w)
    {
        try
        {
            var ds = BagItemTracker.TryGetEntryDataStore(w);
            var itemId = BagItemTracker.TryGetIdFromDataStore(ds);
            // 行列：泡制页持有 DSSoakingMain（2026-08-29；更换子视图的列表条目同款适用）
            string? pos = null;
            if (GameState.IsPageOpen((int)EnPageID.SoakingMain))
            {
                var loc = BagGridLocator.LocateFocusedIn(w, "DSSoakingMain");
                if (loc != null) pos = $"{loc.Value.Row}行{loc.Value.Col}格，共{loc.Value.Cols}格";
            }
            if (itemId > 0)
            {
                BagItemTracker.UpdateFromDataStore(ds, itemId);
                var itemName = BagItemTracker.ResolveItemName(itemId);
                if (!string.IsNullOrEmpty(itemName))
                {
                    var effect = BagItemTracker.ResolveItemEffectDesc(itemId);
                    var text = string.IsNullOrEmpty(effect) ? itemName : $"{itemName}，{effect}";
                    return pos == null ? text : $"{text}，{pos}";
                }
                return UIScreenTextProvider.FindAnyText(w) ?? (pos == null ? "泡酒物 [??]" : $"泡酒物 [??]，{pos}");
            }
            if (ds != null) return pos == null ? "空" : $"空，{pos}";
            return UIScreenTextProvider.FindAnyText(w) ?? (pos == null ? "空" : $"空，{pos}");
        }
        catch { }
        return UIScreenTextProvider.FindAnyText(w) ?? "空";
    }

    /// <summary>泡制页当前仙酿描述项（2026-08-30 直路改造）：先走格子 DataStore → 酒 ID →
    /// 名字 + 效果；控件不一定是 TileView 列表条目，拿不到条目 ID 再回退整树文本兜底。</summary>
    static string? Extract_WineDescItem(UUserWidget w)
    {
        try
        {
            // 直路：格子 DataStore → 酒 ID → 名字 + 效果（与下格泡酒物同款链路）
            var ds = BagItemTracker.TryGetEntryDataStore(w);
            var itemId = BagItemTracker.TryGetIdFromDataStore(ds);
            if (itemId > 0)
            {
                var itemName = BagItemTracker.ResolveItemName(itemId)
                               ?? BagItemTracker.ResolveEquipName(itemId);
                if (!string.IsNullOrEmpty(itemName))
                {
                    var effect = BagItemTracker.ResolveItemEffectDesc(itemId);
                    return string.IsNullOrEmpty(effect) ? itemName : $"{itemName}，{effect}";
                }
            }
            // 兜底：老路整树文本（拿不到条目 ID 时仍能出声）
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

    #region 土地庙挑战菜单（复战/连战，2026-09-20 焦点驱动）

    /// <summary>复战难度条目（实例名 `BI_Difficulty_{id}`，控件类 `BI_BossRush_LevelBtn_{1,2,3}_C`）聚焦播报。
    /// 用户实测：按 A 进「难度」后上下挑难度只念得出按钮自己的「长按开启挑战」，难度名/说明全丢。
    /// 反编译实锤（UIBossReChallengeMain / DSBossReChallengeMain / VIBossRushDifficulty）：
    /// · 难度只有 3 档：`for (i = 1; i &lt; 4; i++) DifficultyDataList.Add(new DSLongPressBtnV2(i,
    ///   GetUIWordDescFText((EUIWordID)(2247 + i - 1))))` → 难度名 = UIWord(2247+id-1) = BOSS_RECHALLENGE_DIFFICULTY_{id}
    /// · 难度说明 = 条目内 TxtDifficultyDesc，构造时 SetText(UIWord(2317+id-1)) = ..._DESC_{id}（静态）
    /// · 已通关 = MarkerDefeated 可见（UpdateContent：PassedMaxLevel >= GetId()）
    /// · id 取法：条目实例名后缀 → 兜底数据层 `MainData.ReChallengeLevel`（游戏的聚焦回调里
    ///   `MainData.ReChallengeLevel = (EReChallengeLevel)BtnBase.Id.Value` 是同步赋值，焦点回调里已是新值）。
    /// 难度名/说明直接读文案表，不依赖条目里到底叫什么控件名（用户实测通用兜底只认得出 TxtName）。</summary>
    static string? Extract_BossRushLevelBtn(UUserWidget w)
    {
        try
        {
            var item = FindNamedItem(w, "BI_Difficulty_", out var id);
            var owner = item as UUserWidget ?? w;   // 条目根（找不到命名的条目就退回焦点控件自己）
            if (id <= 0) id = PageDataInt("UIBossReChallengeMain", "ReChallengeLevel");   // 兜底：数据层当前难度

            var parts = new List<string>();
            if (id > 0 && id <= 8)
            {
                var title = WordText(2247 + id - 1);
                if (title != null) parts.Add(title);
            }
            // 说明优先读文案表（与游戏 SetText 同源同下标），表里没有才退回条目控件
            var desc = (id > 0 && id <= 8 ? WordText(2317 + id - 1) : null)
                       ?? B1WidgetResolvers.FindTextByName(owner, "TxtDifficultyDesc");
            if (!string.IsNullOrEmpty(desc)) parts.Add(desc!);
            if (IsShown(GSUIUtil.FindChildWidget(owner, "MarkerDefeated"))) parts.Add("已通关");
            // 按钮自身的「长按开启挑战」放最后：这是唯一能开打的操作提示
            var hint = B1WidgetResolvers.FindTextByName(owner, "TxtName");
            if (!string.IsNullOrEmpty(hint) && !parts.Contains(hint!)) parts.Add(hint!);
            if (parts.Count > 0) return string.Join("，", parts);
            return UIScreenTextProvider.FindAnyText(w);
        }
        catch { }
        return null;
    }

    /// <summary>连战禁制条目（控件类 `BI_BossRush_DebuffBtn_C`，实例名 `BI_BossRush_DebuffBtn_{id}`）聚焦播报。
    /// 用户实测：光标移到禁制上完全没有播报（通用兜底也读不出东西——条目的唯一文本 TxtDebuffLevel
    /// 不在 FindAnyText 的控件名清单里）。禁制名/说明不在焦点条目自身：游戏写在页面控件上。
    /// 反编译实锤（UIBossIterationsMain / VIBossIterationsDebuffItem / GenABossIterationsMain）：
    /// · 聚焦回调 `OnGSButtonFocused → SetFocusDebuffId(Desc.Id)`（第三参 Reason 默认 UiClick，不是 UiInit）
    ///   → `OnChangeFocusDebuffId` 同帧把 TxtDebuffDescTitle 设成 DebuffName、TxtDifficultyDesc 设成 DebuffDesc
    ///   （`GameDBRuntime.GetBossRushDebuffDesc(NewValue)`）；BUI_Button.OnAddedToFocusPath 里先
    ///   SetFocusOn 再返回，所以焦点回调里读到的一定是当前项（旧轮询日志也证明这两个字段在聚焦时就被写好）。
    /// · 点数在条目自己的 TxtDebuffLevel（ctor：SetText(DebuffScore)）。
    /// · 选中态：`VIBossIterationsDebuffItem.UpdateSelected(bool)` → `SwitchButtonStat(选中 ? Normal : Lock)`；
    ///   权威来源是页面 `CrossData.BossIterationsDebuffList`（GSUIBiList&lt;int&gt;，OnAdd/OnRemove 维护）。
    /// 因此**不依赖 id 也能念全**（名字/说明/点数/选中态各有一条 id 无关的取法），id 只用于兜底查表。</summary>
    static string? Extract_BossRushDebuffBtn(UUserWidget w)
    {
        try
        {
            var page = FindPageByType("UIBossIterationsMain");
            var item = FindNamedItem(w, "BI_BossRush_DebuffBtn_", out var nameId) as UUserWidget ?? w;
            // id 三条来源，按可信度排：
            // ① 页面 DebuffItemDic（id → 条目视图）里"这个焦点控件是哪一条"——字典 key 就是 Desc.Id，
            //    与游戏自身同源，且不看时序（按钮状态/数据层字段可能比焦点事件晚一拍）
            // ② 控件实例名后缀 BI_BossRush_DebuffBtn_{id}
            // ③ 数据层 MainData.FocusDebuffId（游戏聚焦回调里写，若走 GFlux 派发可能有延迟）
            var viewId = DebuffIdByView(page, w);
            var dataId = PageDataInt(page, "MainData", "FocusDebuffId");
            var id = viewId > 0 ? viewId : (nameId > 0 ? nameId : dataId);
            var row = id > 0 ? GameDBRuntime.GetBossRushDebuffDesc(id) : null;

            // 名字/说明：优先数据表（id 精确、无时序问题；表字段是本地化 key，要解析成中文），
            // 解析不出来（还是 key/空）才退回页面控件文本（游戏 OnChangeFocusDebuffId 写的，可能晚一拍）
            var pageName = PageText(page, "TxtDebuffDescTitle");
            var pageDesc = PageText(page, "TxtDifficultyDesc");
            var name = B1WidgetResolvers.ResolveLocKey(row?.DebuffName);
            var desc = B1WidgetResolvers.ResolveLocKey(row?.DebuffDesc);
            if (string.IsNullOrEmpty(name) || B1WidgetResolvers.LooksLikeLocKey(name)) name = pageName;
            if (string.IsNullOrEmpty(desc) || B1WidgetResolvers.LooksLikeLocKey(desc)) desc = pageDesc;
            name = B1WidgetResolvers.ResolveLocKey(name);
            desc = B1WidgetResolvers.ResolveLocKey(desc);

            // 点数：数据表 DebuffScore，取不到用条目自带的 TxtDebuffLevel（深查找：控件可能嵌在面板里）
            var itemScore = WidgetText(WidgetTreeDumper.FindChildByName(item, "TxtDebuffLevel"));
            var score = row != null && row.DebuffScore > 0 ? row.DebuffScore : ParseInt(itemScore);

            // 名字/说明/点数/选中态（用户要求末尾带「已选中/未选中」）
            var head = string.IsNullOrEmpty(name) ? "禁制" : $"禁制：{CleanWs(name)}";
            if (score > 0) head += $"，{score}点";

            var parts = new List<string> { head };
            var body = CleanWs(B1WidgetResolvers.CleanRichText(desc));
            if (!string.IsNullOrEmpty(body)) parts.Add(body!);
            var sel = DebuffSelected(page, id) ?? StatSelected(w);
            if (sel.HasValue) parts.Add(sel.Value ? "已选中" : "未选中");

            var text = string.Join("。", parts);
            if (!string.IsNullOrEmpty(name) || score > 0) return text;

            // 全空：留一条诊断（正常朗读不打日志），下次实机可直接定位是哪一层断了
            A11yLog.Info($"[BossIterations] 禁制聚焦读不到内容: class={WkUtils.GetClassName(w)}"
                + $" fname={FNameOf(w)} viewId={viewId} nameId={nameId} dataId={dataId}"
                + $" page={(page == null ? "null" : page.GetType().Name)}"
                + $" stat={(w as BUI_Button)?.GSButtonStat}");
            return UIScreenTextProvider.FindAnyText(w);
        }
        catch (Exception ex) { A11yLog.Info($"[BossIterations] 禁制聚焦异常: {ex.Message}"); }
        return null;
    }

    /// <summary>焦点控件 → 禁制 id：页面 `DebuffItemDic`（Dictionary&lt;int,VIBossIterationsDebuffItem&gt;，
    /// key 就是游戏用的 Desc.Id）里找"按钮就是这个焦点控件"的那一条。与游戏自身同源，且不看时序
    /// （数据层 FocusDebuffId / 页面文本可能比焦点事件晚一拍，这正是 a→b→a 播报错位的原因）。
    /// 匹配用控件的 GSID（框架稳定 id）；GSID 拿不到就退回引用相等。</summary>
    static int DebuffIdByView(object? page, UWidget w)
    {
        if (page == null) return 0;
        try
        {
            var dic = ReflectCache.FieldValue(page, "DebuffItemDic") as System.Collections.IDictionary;
            if (dic == null) return 0;
            var gsid = Gsid(w);
            foreach (System.Collections.DictionaryEntry e in dic)
            {
                var view = e.Value;
                var btn = ReflectCache.FieldValue(view, "MainButton") ?? ReflectCache.FieldValue(view, "RootUserWidget");
                if (btn is not UWidget bw) continue;
                if (gsid >= 0 && Gsid(bw) == gsid) return Convert.ToInt32(e.Key);
                if (ReferenceEquals(bw, w)) return Convert.ToInt32(e.Key);
            }
        }
        catch { }
        return 0;
    }

    /// <summary>控件 GSID（拿不到返回 -1）。</summary>
    static int Gsid(UWidget? w)
    {
        try
        {
            if (w == null) return -1;
            var m = ReflectCache.Method(w.GetType(), "GetGSID");
            var v = m?.Invoke(w, null);
            return v is int i ? i : -1;
        }
        catch { return -1; }
    }

    /// <summary>禁制是否已挂（数据层权威）：页面 `CrossData.BossIterationsDebuffList`（GSUIBiList&lt;int&gt;，
    /// 由 OnAddDebuffList/OnRemoveDebuffList 维护）。id 取不到或读不到列表返回 null（不念状态，不瞎猜）。</summary>
    static bool? DebuffSelected(object? page, int id)
    {
        if (page == null || id <= 0) return null;
        try
        {
            var cross = ReflectCache.FieldValue(page, "CrossData");
            var listObj = ReflectCache.FieldValue(cross, "BossIterationsDebuffList");
            if (ReflectCache.PropValue(listObj, "ValueList") is List<int> ids) return ids.Contains(id);
        }
        catch { }
        return null;
    }

    /// <summary>禁制是否已挂（控件兜底）：`VIBossIterationsDebuffItem.UpdateSelected(bool)`
    /// → `SwitchButtonStat(选中 ? Normal : Lock)`。</summary>
    static bool? StatSelected(UWidget w)
    {
        try
        {
            if (w is BUI_Button b)
            {
                var st = b.GSButtonStat;
                if (st == ButtonStat.Normal) return true;
                if (st == ButtonStat.Lock) return false;
            }
        }
        catch { }
        return null;
    }

    /// <summary>按类型名找正在显示的页面（GetAllShowingPage 优先，兜底栈顶）。
    /// 挑战页的难度/禁制面板都在页面自己的子控件里，但栈顶未必就是这个页面，
    /// 只认 GetStackTopUIPage 会读不到（2026-09-20 连战静默的排查点之一）。</summary>
    static GSUIPage? FindPageByType(string typeName)
    {
        try
        {
            var mgr = GSG.UIMgr;
            if (mgr == null) return null;
            var pages = mgr.GetAllShowingPage();
            if (pages != null)
                foreach (var p in pages)
                    if (p != null && p.GetType().Name == typeName) return p;
            var top = mgr.GetStackTopUIPage();
            if (top != null && top.GetType().Name == typeName) return top;
        }
        catch { }
        return null;
    }

    /// <summary>页面字段里的文本控件取值（UTextBlock / 通用 GetText / Text 属性 / 裸字符串）。</summary>
    static string? PageText(object? page, string fieldName)
    {
        if (page == null) return null;
        try { return WidgetText(ReflectCache.FieldValue(page, fieldName)); }
        catch { return null; }
    }

    /// <summary>控件/值 → 文本（UTextBlock / GetText / Text 属性 / 裸字符串）。</summary>
    static string? WidgetText(object? v)
    {
        if (v == null) return null;
        try
        {
            if (v is UTextBlock tb) return CleanWs(tb.GetText()?.ToString());
            if (v is UWidget uw && uw.IsValidLowLevel())
            {
                var m = ReflectCache.Method(uw.GetType(), "GetText");
                var s = m?.Invoke(uw, null)?.ToString();
                if (!string.IsNullOrEmpty(s)) return CleanWs(s);
                var p = ReflectCache.Prop(uw.GetType(), "Text");
                s = p?.GetValue(uw)?.ToString();
                if (!string.IsNullOrEmpty(s)) return CleanWs(s);
            }
            if (v is string str) return CleanWs(str);
        }
        catch { }
        return null;
    }

    /// <summary>挑战页页面文本读取入口（连战禁制勾选播报取禁制名用）。</summary>
    internal static string? BossRushPageText(string pageTypeName, string fieldName)
        => PageText(FindPageByType(pageTypeName), fieldName);

    /// <summary>影神图页面当前卡片 ID（Y 键详情兜底；正常走 GSG.DStoreSvc 的 DSCollectionComm.FocusUnitId）。</summary>
    internal static int CollectionPageUnitId()
        => PageDataInt(FindPageByType("UICollectionMain"), "DataStore", "UnitId");

    /// <summary>影神图页面是否正在显示：Y 键按下那一刻实时查 UIMgr（和 ChapterAwardAnnouncer.IsCurrentPage
    /// 同思路），不依赖 Evt_UIActived 的打开状态——热重载后事件不会再补发，靠状态会漏。
    /// 要页面自己说 IsActiveShowing/IsShowing 才算，避免已关闭页面的残留对象误判。</summary>
    internal static bool IsCollectionPageShowing()
    {
        var page = FindPageByType("UICollectionMain");
        if (page == null) return false;
        try { if (page.IsActiveShowing()) return true; } catch { }
        try { return page.IsShowing.Value; } catch { return false; }
    }

    /// <summary>取控件实例名（诊断用）。</summary>
    static string FNameOf(UWidget? w)
    {
        try { return w == null ? "null" : w.GetFName().ToString(); } catch { return "?"; }
    }

    /// <summary>数字文本 → int（"3" / "3点" / 富文本都吃）。</summary>
    static int ParseInt(string? s)
    {
        if (string.IsNullOrEmpty(s)) return 0;
        try
        {
            var m = System.Text.RegularExpressions.Regex.Match(s!, @"\d+");
            return m.Success && int.TryParse(m.Value, out var v) ? v : 0;
        }
        catch { return 0; }
    }

    /// <summary>去掉所有空白（多行文案 + 中文朗读都不需要空白/换行）。</summary>
    static string? CleanWs(string? s)
    {
        if (string.IsNullOrEmpty(s)) return null;
        try
        {
            var r = System.Text.RegularExpressions.Regex.Replace(s!, @"\s+", "");
            return string.IsNullOrEmpty(r) ? null : r;
        }
        catch { return s; }
    }

    /// <summary>沿控件自身→父链找名为 `前缀{数字}` 的条目控件（反编译实锤：难度条目 =
    /// FindChildUserWidget($"BI_Difficulty_{Id}")、禁制条目 = $"BI_BossRush_DebuffBtn_{Id}"）。
    /// 命中即返回该控件（读它的子控件=读本条目的数据，不会误读同级其它条目），id 从名字取。
    /// 名字取不到（布局不是条目根时）返回 null、id=0，由调用方兜底。</summary>
    static UWidget? FindNamedItem(UWidget? w, string prefix, out int id)
    {
        id = 0;
        try
        {
            var node = w;
            while (node != null && node.IsValidLowLevel())
            {
                var n = node.GetFName().ToString();
                if (n.StartsWith(prefix, StringComparison.Ordinal)
                    && int.TryParse(n.Substring(prefix.Length), out var v) && v > 0)
                {
                    id = v;
                    return node;
                }
                node = node.GetParent();
            }
        }
        catch { }
        return null;
    }

    /// <summary>兜底：挑战页数据层取整数值（页面 + 存储字段 + 字段名）。字段可能是 GSUIBiProp 包装
    /// （如 `FocusDebuffId`），也可能是**普通字段**（如 `EReChallengeLevel ReChallengeLevel`
    /// ——2026-09-20 实锤：BiPropValue 读普通字段恒 null，必须回退原值，否则难度名永远取不到）。
    /// 焦点回调与游戏自身的 OnGSButtonFocused 同帧（BUI_Button.OnAddedToFocusPath 内先
    /// SetFocusOn → 触发该事件），所以这里读到的就是当前项。</summary>
    static int PageDataInt(object? page, string dataField, string fieldName)
    {
        try
        {
            if (page == null) return 0;
            var main = ReflectCache.FieldValue(page, dataField);
            var raw = ReflectCache.FieldValue(main, fieldName);
            var v = ReflectCache.BiPropValue(raw) ?? raw;   // BI 属性解包；普通字段/枚举直接用原值
            if (v == null) return 0;
            return v is int i ? i : Convert.ToInt32(v);
        }
        catch { return 0; }
    }

    /// <summary>兜底：按页面类型名取数据层整数（复战难度用）。</summary>
    static int PageDataInt(string pageTypeName, string fieldName)
        => PageDataInt(FindPageByType(pageTypeName), "MainData", fieldName);

    /// <summary>UIWord 文案表取词（游戏自己的 UI 文案，与 GSB1UIUtil.GetUIWordDescFText 同源）。
    /// 去掉换行/空白：难度说明是多行文案，直接念会把换行当停顿。</summary>
    static string? WordText(int wordId)
    {
        try
        {
            var s = GSB1UIUtil.GetUIWordDescFText((EUIWordID)wordId)?.ToString();
            if (string.IsNullOrEmpty(s)) return null;
            s = System.Text.RegularExpressions.Regex.Replace(s!, @"\s+", "");
            return string.IsNullOrEmpty(s) ? null : s;
        }
        catch { return null; }
    }

    /// <summary>控件是否可见（Collapsed/Hidden 视为不可见）。</summary>
    static bool IsShown(UWidget? w)
    {
        try
        {
            if (w == null || !w.IsValidLowLevel()) return false;
            var v = w.GetVisibility();
            return v != ESlateVisibility.Collapsed && v != ESlateVisibility.Hidden;
        }
        catch { return false; }
    }

    #endregion
}
