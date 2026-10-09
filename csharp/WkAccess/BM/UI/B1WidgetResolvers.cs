using CommB1;
using b1.Localization;

namespace WkAccess.BM.UI;

/// <summary>
/// 控件树导航辅助 — 供 B1WidgetExtractors 内部使用。
/// </summary>
internal static class B1WidgetResolvers
{
    /// <summary>在指定根控件下按名称查找文本控件并返回其文本。</summary>
    public static string? FindTextByName(UUserWidget? root, string childName)
    {
        if (root == null || !root.IsValidLowLevel()) return null;
        try
        {
            var w = GSUIUtil.FindChildWidget(root, childName);
            if (w == null || !w.IsValidLowLevel()) return null;
            if (w is UTextBlock tb)
                return tb.GetText()?.ToString();
            var m = w.GetType().GetMethod("GetText", Type.EmptyTypes);
            if (m != null)
            {
                var t = m.Invoke(w, null)?.ToString();
                if (!string.IsNullOrEmpty(t)) return t;
            }
            // Text 属性 fallback（GSRichScaleText 等）
            var textProp = w.GetType().GetProperty("Text");
            if (textProp != null)
            {
                var t = textProp.GetValue(w)?.ToString();
                if (!string.IsNullOrEmpty(t)) return t;
            }
            // GSScaleText/GSRichScaleText：文本在 Content 字段（FText，Content_TextCached）——GetText/Text 属性为空
            var contentField = w.GetType().GetField("Content",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            if (contentField != null)
            {
                var cv = contentField.GetValue(w);
                var t = cv?.ToString();
                if (!string.IsNullOrEmpty(t) && t != "None") return t;
            }
            if (w is UUserWidget uw)
            {
                var p = uw.GetType().GetProperty("Content");
                if (p?.GetValue(uw) is UTextBlock tb2)
                    return tb2.GetText()?.ToString();
            }
        }
        catch { }
        return null;
    }

    /// <summary>清理 EquipName：占位符检测 + ToFText 解析本地化</summary>
    public static string? CleanEquipName(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return null;
        if (raw!.Contains("名字名字")) return null;
        try
        {
            var text = raw.ToFText().ToString();
            if (string.IsNullOrEmpty(text) || text.Contains("名字名字")) return null;
            var cleaned = System.Text.RegularExpressions.Regex.Replace(text, "<[^>]+>", "");
            return string.IsNullOrEmpty(cleaned) ? null : cleaned;
        }
        catch { return raw; }
    }

    /// <summary>
    /// 将 protobuf 本地化 key（如 "FUStInteractionMappingDesc.100901.InteractName"）
    /// 解析为显示文本（如 "上香"）。内部调用 ToFText().ToString()。
    /// </summary>
    public static string? ResolveFText(string? raw)
    {
        return CleanEquipName(raw);
    }

    /// <summary>
    /// 只在"看起来是本地化 key"时才解析：ASCII 点分串（如 "BossRushDebuffDesc.3.DebuffName"）→ 中文；
    /// 已经是中文/普通文本的原样返回。2026-09-20 实锤：连战禁制表字段 `DebuffName`/`DebuffDesc` 是 key，
    /// 直接念会读出 "BossRushDebuffDesc.3.DebuffName"；而控件里（游戏 ToFText 过）已经是中文，
    /// 对中文再走一遍 ToFText 有风险（不在本地化表里的 key 会解析成空——SpellBuildAnnouncer 探针实锤）。
    /// </summary>
    public static string? ResolveLocKey(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return null;
        try
        {
            if (!LooksLikeLocKey(raw)) return raw;
            var s = ResolveFText(raw);
            return string.IsNullOrEmpty(s) ? raw : s;
        }
        catch { return raw; }
    }

    /// <summary>是否形如本地化 key（ASCII 点分串，如 "BossRushDebuffDesc.3.DebuffName"）。
    /// 用来判断 ResolveLocKey 是不是没解析成功（解析不了会原样返回 key → 得换别的数据源）。</summary>
    public static bool LooksLikeLocKey(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return false;
        try { return System.Text.RegularExpressions.Regex.IsMatch(raw!, @"^[A-Za-z0-9_]+(\.[A-Za-z0-9_]+)+$"); }
        catch { return false; }
    }

    /// <summary>
    /// 清理描述类富文本：剥 &lt;...&gt; 富文本标签（游戏 AllRichRegex=&lt;[^&lt;&gt;]+&gt;|&lt;/&gt;）、
    /// 剥 {} / [] 占位符、剥 "B1Xxx" 输入动作 token（棍法/技能描述里的按键图标标记，
    /// 游戏用 UGSInputRichTextBlock 渲染成图标，直接读文本会漏出 "B1HeavyAttack" 等英文枚举名）。
    ///
    /// <para>2026-10-08 修（用户反馈"有莫名其妙的英文"）：先过一遍
    /// <see cref="Locale.KeyNameLocale.ScrubInputIconNames"/>，再走下面这套老规则。
    /// 原因：老规则是把 &lt;...&gt; 整段剥掉，遇到 <c>&lt;IA&gt;B1Spell_QS&lt;/&gt;</c> 会留下残渣 <c>_QS</c>、
    /// 遇到 <c>&lt;KB&gt;W&lt;/&gt;</c> 只留下光秃秃的 W（全量语料实锤：<c>按_QS使出定身法</c>、
    /// <c>棍花时W_2D向前移动</c>、<c>&lt;IAAS&gt;Spell_Chord&lt;/&gt;</c> → <c>长按_键</c>），
    /// 这些残渣会直接念给玩家听。统一口径那个方法认得 &lt;KB&gt;/&lt;GP&gt;/&lt;IA&gt;/&lt;IAAS&gt; 与裸写图标名，
    /// 顺带把键名翻成中文（<c>B键(手柄)</c>）。老规则保留当兜底（还有别的富文本标记）。</para>
    /// </summary>
    public static string? CleanRichText(string? raw)
    {
        if (string.IsNullOrEmpty(raw)) return null;
        try
        {
            var s = Locale.KeyNameLocale.ScrubInputIconNames(raw);   // 按键图标统一口径（先修残渣）
            s = System.Text.RegularExpressions.Regex.Replace(s, "<[^<>]*>|</>", "");
            s = System.Text.RegularExpressions.Regex.Replace(s, "\\{[^{}]*\\}", "");
            s = System.Text.RegularExpressions.Regex.Replace(s, "\\[[^\\[\\]]*\\]", "");
            // 输入动作 token（游戏用 UGSInputRichTextBlock 渲染成图标，直读漏英文枚举名）：
            //   "B1SwitchWeaponPoseProp" 带 B1 前缀；"LightAttack"/"HeavyAttack" 裸 PascalCase。
            s = System.Text.RegularExpressions.Regex.Replace(s, "B1[A-Za-z][A-Za-z0-9]*", "");
            s = System.Text.RegularExpressions.Regex.Replace(s, "[A-Z][a-z][A-Za-z]*", "");
            s = System.Text.RegularExpressions.Regex.Replace(s, "\\s+", " ").Trim();
            return string.IsNullOrEmpty(s) ? null : s;
        }
        catch { return raw; }
    }

    /// <summary>从控件树确定 QuickItem 的位置（在同级兄弟中的序号）</summary>
    public static int GetQuickItemPosition(UUserWidget w)
    {
        try
        {
            var parent = w.GetParent();
            if (parent != null)
            {
                var count = parent.GetChildrenCount();
                for (int i = 0; i < count; i++)
                {
                    if (parent.GetChildAt(i) == w)
                        return i;
                }
            }
        }
        catch { }
        return -1;
    }

    /// <summary>从快捷物品数据解析物品名</summary>
    public static string? ResolveQuickItemNameByPos(int position)
    {
        try
        {
            if (GSG.GamePlayer == null) return null;
            if (position < 0) return null;
            foreach (var s in GSG.GamePlayer.Actor.Wear.ShortcutsList.ValueList)
            {
                if (s.Position == position && s.ItemId > 0)
                {
                    var desc = GameDBRuntime.GetItemDesc(s.ItemId);
                    return CleanEquipName(desc?.Name);
                }
            }
        }
        catch { }
        return null;
    }

    /// <summary>从玩家装备数据解析物品名（绕过 UI 时序问题）</summary>
    public static string? ResolveEquipName(int slotIdx)
    {
        try
        {
            var slotType = (EEquipSlotType)slotIdx;
            if (GSG.GamePlayer == null) return null;

            // 珍玩（饰品）槽：不在 Wear.EquipList，独立存于 Wear.WearAccessory.Accessorylist，
            // 槽位 Pos = slotIdx - 9（游戏 UIEquipMain.UpdateCurSelectedAccessorySlotId 同款映射）
            if (slotType >= EEquipSlotType.EquipAccessory && slotType < EEquipSlotType.QuickItem)
            {
                var accPos = slotIdx - 9;
                foreach (var a in GSG.GamePlayer.Actor.Wear.WearAccessory.Accessorylist.ValueList)
                {
                    if (a.Pos == accPos)
                    {
                        var accDesc = GameDBRuntime.GetEquipDesc(a.Id);
                        return CleanEquipName(accDesc?.EquipName);
                    }
                }
                return null;
            }

            var position = DSEquipMain.GetEquipTypeBySlotType(slotType);
            var wearList = GSG.GamePlayer.Actor.Wear.EquipList.ValueList;
            foreach (var w in wearList)
            {
                if (w.Position == position)
                {
                    var desc = GameDBRuntime.GetEquipDesc(w.Id);
                    return CleanEquipName(desc?.EquipName);
                }
            }
        }
        catch { }
        return null;
    }

    /// <summary>按装备 ID 直接解析名字（二级替换页条目用：GetItemId → GetEquipDesc）。</summary>
    public static string? ResolveEquipNameById(int equipId)
    {
        try
        {
            var desc = GameDBRuntime.GetEquipDesc(equipId);
            return CleanEquipName(desc?.EquipName);
        }
        catch { return null; }
    }

    /// <summary>从 slot FName 解析索引（"BI_EquipSlotItem_5" → 5）</summary>
    public static int ParseSlotIndex(string fname)
    {
        var i = fname.LastIndexOf('_');
        if (i >= 0 && int.TryParse(fname.Substring(i + 1), out var idx))
            return idx;
        return -1;
    }
}
