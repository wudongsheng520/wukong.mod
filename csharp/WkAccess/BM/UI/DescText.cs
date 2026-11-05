namespace WkAccess.BM.UI;

/// <summary>
/// 数据表一行里取一个文字字段（2026-11-04 新增）。
///
/// <para><b>为什么单独拎一个</b>：<c>ResB1.ChapterDesc.ChapterName</c>、
/// <c>ResB1.AchievementDesc.Name</c> 这些字段在游戏程序集里就是 <c>string</c>
/// （protobuf 生成的类型，ILSpy 反编译实锤）。2026-11-03 的首版以为它们是本地化结构、
/// 统一去调反射版 <c>ToFText()</c>——反射在 <c>string</c> 上找不到这个方法、静默返回空串，
/// 于是 2026-11-03 夜里那次过章只念出「第五章」、章名丢了（实机日志实锤）。
/// 但它们也不都是成品文本：**成就名那一列存的是本地化 key**。</para>
///
/// <para>取到 <c>string</c> 之后还要分两种：<b>表里存的可能是本地化 key</b>
/// （如 <c>AchievementDesc.38.Name</c>，2026-11-04 实机念出这串原文才发现；
/// 章表那一列是成品中文「日落红尘」），所以要过一道
/// <see cref="B1WidgetResolvers.ResolveLocKey"/>：看着像 key 才去查表，查不出来就返回空、
/// 由调用方记"查不到名字"——<b>宁可这一句不念，也不把 key 当成人话念出来</b>。</para>
///
/// <para>2026-11-04 第一次修只把 <c>string</c> 原样返回，成就那条于是念成了
/// 「成就达成：AchievementDesc.38.Name」——本文件补上 key 解析。</para>
/// </summary>
internal static class DescText
{
    /// <summary>按属性名或字段名取文字（protobuf 生成的是属性；包装类型也可能是字段）。</summary>
    public static string Read(object? row, string memberName)
    {
        if (row == null) return "";
        try
        {
            var t = row.GetType();
            object? val = t.GetProperty(memberName)?.GetValue(row);
            if (val == null) val = t.GetField(memberName)?.GetValue(row);
            if (val == null) return "";

            if (val is string s) return FromString(s);   // protobuf 生成的表字段都是这条

            var toFText = val.GetType().GetMethod("ToFText", Type.EmptyTypes);
            if (toFText != null)
                return toFText.Invoke(val, null)?.ToString() ?? "";

            return val.ToString() ?? "";
        }
        catch
        {
            return "";
        }
    }

    /// <summary>成品中文原样返回；本地化 key（ASCII 点分串）查表；查不出来返回空。</summary>
    static string FromString(string s)
    {
        if (!B1WidgetResolvers.LooksLikeLocKey(s)) return s;
        var resolved = B1WidgetResolvers.ResolveLocKey(s) ?? "";
        // 解析完还像 key ⇒ 查表失败，别念 key
        return B1WidgetResolvers.LooksLikeLocKey(resolved) ? "" : resolved;
    }
}
