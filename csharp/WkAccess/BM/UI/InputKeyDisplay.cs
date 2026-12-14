using System.Collections;
using System.Text.RegularExpressions;
using b1.Plugins.GSInput;
using UnrealEngine.Plugins.EnhancedInput;
using WkAccess.A11y;
using WkAccess.BM.Locale;

namespace WkAccess.BM.UI;

/// <summary>
/// 教学引导文案里的“按键图标标记”→ **当前设备和当前按键**实际会显示出来的键名。
///
/// <para>照抄游戏自己的富文本规则（b1.NativePlugins 的 <c>GSInputRichTextBlock</c> 装饰器 →
/// <c>FInputIconTracker.TryGetInlineIcon</c>）：</para>
/// <list type="bullet">
/// <item><c>IA</c> 标记：按动作名结尾匹配当前映射，从 <c>FInputIconTracker.InputActionIconInfos</c>
/// 里取**当前输入图标类型**（键盘鼠标 / 当前手柄平台）下的键；1 个键念一个，2 个就是组合键，
/// 0 个或游戏不画图标（没有这个动作/这个设备没有键）就不出声。</item>
/// <item><c>KB</c> 标记：只有当前输入设备是键盘鼠标时游戏才画，其他设备删掉。</item>
/// <item><c>GP</c> 标记：只有当前输入设备是手柄时游戏才画，其他设备删掉。</item>
/// <item>无装饰器的裸写图标名（游戏本地化 <c>.All</c> 版就是这种）：动作名按同一张动作表取
/// 当前图标类型下的键，逗号分隔的候选只取第一个有键的（与 <c>TryGetInlineIcon</c> 同款）；
/// 真按键名（如 <c>Gamepad_FaceButton_Right</c>）只在当前输入设备与它相符时才念。</item>
/// </list>
///
/// <para><b>只做显示层这一件事</b>：不补游戏没画出来的键、不念动作英文名、不猜键位。
/// 只由教学横幅/引导弹窗在“文案要显示的那一刻”调用，不轮询、不起线程、不定时器；
/// 读的是游戏自己的当前映射缓存，所以玩家改键、切换手柄输入类型都会自动跟着变。</para>
/// </summary>
internal static class InputKeyDisplay
{
    static readonly Regex ActionTag = new Regex(@"<IA>([^<>]*)</>", RegexOptions.Compiled);
    static readonly Regex KeyboardTag = new Regex(@"<KB>([^<>]*)</>", RegexOptions.Compiled);
    static readonly Regex GamepadTag = new Regex(@"<GP>([^<>]*)</>", RegexOptions.Compiled);
    static readonly Regex SpacedComma = new Regex(@"[ \t]*[,，、][ \t]*", RegexOptions.Compiled);

    /// <summary>把文案里的 IA/KB/GP 按键标记与裸写图标名换成本刻游戏会显示的键名；查不到就删掉（不念）。</summary>
    public static string Resolve(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? "";
        string before = text!;
        string result = before;
        EGSInputType input = EGSInputType.None;
        var iconType = EGSInputIconType.None;
        IDictionary? actions = null;
        string diag = "";
        try
        {
            try { input = BGW_EnhancedInputMgrV2.GetCurrentInputType(); }
            catch (Exception ex) { diag += " inputErr=" + ex.GetType().Name; }

            // 临时诊断（2026-12-15）：已确认实机给的是裸写 .All；留到本次裸名解析实机验证通过后删掉。
            try
            {
                var mgr = BGW_EnhancedInputMgrV2.Get(GSG.Context);
                if (mgr == null) diag += " mgr=null";
                else
                {
                    var tracker = mgr.InputIconTracker;
                    if (tracker == null) diag += " tracker=null";
                    else
                    {
                        iconType = FInputIconTracker.GetInputIconType(input);
                        actions = ReflectCache.PropValue(tracker, "InputActionIconInfos") as IDictionary
                                  ?? ReflectCache.FieldValue(tracker, "<InputActionIconInfos>k__BackingField") as IDictionary;
                        if (actions == null) diag += " actions=null";
                    }
                }
            }
            catch (Exception ex) { diag += " trackerErr=" + ex.GetType().Name + ":" + ex.Message; }

            var s = ActionTag.Replace(text!, m => ResolveAction(m.Groups[1].Value, actions, iconType));
            s = KeyboardTag.Replace(s, m => input == EGSInputType.KeyboardMouse
                ? KeyNameLocale.TranslateDisplayedKey(m.Groups[1].Value) ?? ""
                : "");
            s = GamepadTag.Replace(s, m => input == EGSInputType.Gamepad
                ? KeyNameLocale.TranslateDisplayedKey(m.Groups[1].Value) ?? ""
                : "");
            // 实机本地化 .All 版本没有装饰器，只有裸动作名/裸按键名（2026-12-15 日志实锤）。
            s = KeyNameLocale.ReplaceBareInputIconRuns(s, run => ResolveBareRun(run, actions, iconType, input));
            result = s;
        }
        catch (Exception ex) { diag += " resolveErr=" + ex.GetType().Name + ":" + ex.Message; }
        A11yLog.Info($"[KeyDiag] input={input} icon={iconType} actions={(actions == null ? -1 : actions.Count)} diag={diag.Trim()} text={before} => {result}");
        return result;
    }

    /// <summary>裸写图标名的一段（正则已把连续的一串一起交过来）：空白分隔的几组各算一处，
    /// 每组里逗号分隔的是候选，取第一个当前设备真有键的；完全查不到就删掉。</summary>
    static string ResolveBareRun(string run, IDictionary? actions, EGSInputIconType iconType, EGSInputType input)
    {
        try
        {
            // 逗号两侧的空格收掉，避免把“A, B”拆成两处；随后按空白分组。
            var normalized = SpacedComma.Replace(run.Trim(), ",");
            var parts = new List<string>();
            foreach (var group in normalized.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries))
            {
                foreach (var candidate in group.Split(','))
                {
                    var token = candidate.Trim();
                    if (token.Length == 0) continue;
                    var key = ResolveAction(token, actions, iconType);
                    if (key.Length == 0) key = ResolveDirectKey(token, input);
                    if (key.Length == 0) continue;
                    if (parts.Count == 0 || parts[parts.Count - 1] != key) parts.Add(key);
                    break;   // 同一处（一个动作标签/一组逗号候选）只显示游戏会画的那一个键
                }
            }
            return string.Concat(parts);
        }
        catch { return ""; }
    }

    /// <summary>裸写真按键名（如 Gamepad_FaceButton_Right）转成键名；只认当前设备那一类，
    /// 设备不符就删，不把另一台设备的键念出来。</summary>
    static string ResolveDirectKey(string token, EGSInputType input)
    {
        if (input != EGSInputType.Gamepad && input != EGSInputType.KeyboardMouse) return "";
        try
        {
            var label = KeyNameLocale.TranslateDisplayedKey(token);
            if (string.IsNullOrEmpty(label)) return "";
            bool gamepadKey = label!.IndexOf("手柄", StringComparison.Ordinal) >= 0;
            if (gamepadKey) return input == EGSInputType.Gamepad ? label : "";
            return input == EGSInputType.KeyboardMouse ? label : "";
        }
        catch { return ""; }
    }

    /// <summary>照游戏 <c>TryGetInlineIcon</c> 的 IA 分支：逗号分隔的动作名逐个试，
    /// 找到当前图标类型下有 1/2 个键的那个就返回键名；没有就返回空。</summary>
    static string ResolveAction(string rawTagList, IDictionary? actions, EGSInputIconType iconType)
    {
        if (actions == null)
        {
            A11yLog.Info($"[KeyDiag] IA 无按键表: {rawTagList}");
            return "";
        }
        try
        {
            foreach (var raw in rawTagList.Split(','))
            {
                var tag = raw.Trim();
                if (tag.Length == 0) continue;
                bool matched = false;
                foreach (DictionaryEntry entry in actions)
                {
                    if (!(entry.Key is UInputAction action)) continue;
                    string name;
                    try { name = action.GetName() ?? ""; } catch { continue; }
                    if (!name.EndsWith(tag, StringComparison.Ordinal)) continue;
                    matched = true;
                    if (!(entry.Value is FInputActionIconInfo info))
                    {
                        A11yLog.Info($"[KeyDiag] IA {tag} 匹配 {name}，但图标信息类型不对");
                        continue;
                    }
                    if (!info.TryGetKeyIconInfo(iconType, out var keys) || keys == null)
                    {
                        A11yLog.Info($"[KeyDiag] IA {tag} 匹配 {name}，但 {iconType} 取不到键");
                        continue;
                    }
                    if (keys.Count == 1)
                    {
                        A11yLog.Info($"[KeyDiag] IA {tag} 匹配 {name}，1 键 {keys[0].KeyName}");
                        return KeyNameLocale.TranslateDisplayedKey(keys[0].KeyName) ?? "";
                    }
                    if (keys.Count == 2)
                    {
                        A11yLog.Info($"[KeyDiag] IA {tag} 匹配 {name}，2 键 {keys[0].KeyName}+{keys[1].KeyName}");
                        var a = KeyNameLocale.TranslateDisplayedKey(keys[0].KeyName);
                        var b = KeyNameLocale.TranslateDisplayedKey(keys[1].KeyName);
                        if (a == null || b == null) return "";
                        return a + "加" + b;
                    }
                    A11yLog.Info($"[KeyDiag] IA {tag} 匹配 {name}，键数={keys.Count}");
                }
                if (!matched) A11yLog.Info($"[KeyDiag] IA {tag} 没匹配到动作");
            }
        }
        catch { }
        return "";
    }
}
