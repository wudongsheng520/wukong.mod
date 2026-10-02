using WkAccess.A11y;

namespace WkAccess.A11yMod;

/// <summary>
/// 临时诊断（2026-10-03，**验证完即撤**）：修行页（<c>UITalentMain</c>）图标控件的焦点朗读
/// 到底走到了哪一步、读到的是什么文本、又是被哪一道闸静默掉的。
///
/// <para><b>为什么要它</b>：2026-10-03 的实机日志已经证明"键盘侧孪生翻译"生效了
/// （<c>[焦点回推] … 键盘侧孪生（…回推后引擎焦点=True）</c>），但用户反馈这一页"依旧没有焦点"。
/// 剩下的差别只可能在**朗读**这一环：控件类是否注册了提取器、提取出来是不是空、
/// 是不是被 <c>TalentEntryDedup</c> 或去重窗口吃掉。这些都在 <see cref="UIFocusBuffer"/> 里，
/// 而那里的判断全走 <c>A11yLog.Debug</c>（日志文件里看不到）。所以这里只加**日志**：
/// 不读控件树、不轮询、不改任何判断，只在"修行页 + 图标类控件"这一种组合下多留一行。
/// 只记本页这几个类（<c>BI_AbilityIcon*</c>/<c>BI_SkillIcon*</c>/<c>BI_TalentItem*</c>/<c>BI_SkillChildNew*</c>），
/// 其余页面一个字节都不写。</para>
/// </summary>
internal static class TalentFocusDiag
{
    static string _lastLine = "";

    /// <summary>这一条焦点事件要不要留痕（修行页 + 图标类控件）。</summary>
    public static bool Armed(string className)
    {
        try
        {
            if (!IsTalentIcon(className)) return false;
            var top = GSG.UIMgr?.GetStackTopUIPage();
            return top != null && top.GetType().Name == "UITalentMain";
        }
        catch { return false; }
    }

    public static bool IsTalentIcon(string cn)
        => cn.StartsWith("BI_AbilityIcon", StringComparison.Ordinal)
        || cn.StartsWith("BI_SkillIcon", StringComparison.Ordinal)
        || cn.StartsWith("BI_TalentItem", StringComparison.Ordinal)
        || cn.StartsWith("BI_SkillChildNew", StringComparison.Ordinal);

    /// <summary>留一行：走到哪一步、哪个控件、文本是什么（<c>无</c>=提取为空）。</summary>
    public static void Note(string stage, int gsid, string className, string? text)
    {
        try
        {
            var line = $"[修行页朗读] {stage} {className}#{gsid} 文本={text ?? "无"}";
            if (line == _lastLine) return;              // 完全相同的连续行只留一条（防刷屏）
            _lastLine = line;
            A11yLog.Info(line);
        }
        catch { }
    }
}
