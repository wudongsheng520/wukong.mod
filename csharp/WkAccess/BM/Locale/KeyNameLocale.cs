using System.Text.RegularExpressions;

namespace WkAccess.BM.Locale;

/// <summary>
/// 按键图标纹理名 → 可读按键名 翻译。
/// 所有 GSInput 按键图标纹理的文本输出统一经此类。
/// 文案侧另有一件事在这里：<see cref="ScrubInputIconNames"/> 清掉引导/教学文案里残留的
/// 按键图标装饰器与裸写图标名（能换键的由 <see cref="WkAccess.BM.UI.InputKeyDisplay"/> 先处理；
/// 这里兜底删，绝不把内部英文念给玩家）。
/// </summary>
internal static class KeyNameLocale
{
    /// <summary>纹理名 → 可读按键名</summary>
    internal static readonly Dictionary<string, string> KeyNameMap = new()
    {
        // ── 键盘字母 ──
        { "Icon_Keyboard_A", "A键" },
        { "Icon_Keyboard_B", "B键" },
        { "Icon_Keyboard_C", "C键" },
        { "Icon_Keyboard_D", "D键" },
        { "Icon_Keyboard_E", "E键" },
        { "Icon_Keyboard_F", "F键" },
        { "Icon_Keyboard_G", "G键" },
        { "Icon_Keyboard_H", "H键" },
        { "Icon_Keyboard_I", "I键" },
        { "Icon_Keyboard_J", "J键" },
        { "Icon_Keyboard_K", "K键" },
        { "Icon_Keyboard_L", "L键" },
        { "Icon_Keyboard_M", "M键" },
        { "Icon_Keyboard_N", "N键" },
        { "Icon_Keyboard_O", "O键" },
        { "Icon_Keyboard_P", "P键" },
        { "Icon_Keyboard_Q", "Q键" },
        { "Icon_Keyboard_R", "R键" },
        { "Icon_Keyboard_S", "S键" },
        { "Icon_Keyboard_T", "T键" },
        { "Icon_Keyboard_U", "U键" },
        { "Icon_Keyboard_V", "V键" },
        { "Icon_Keyboard_W", "W键" },
        { "Icon_Keyboard_X", "X键" },
        { "Icon_Keyboard_Y", "Y键" },
        { "Icon_Keyboard_Z", "Z键" },

        // ── 键盘数字 ──
        { "Icon_Keyboard_0", "0键" },
        { "Icon_Keyboard_1", "1键" },
        { "Icon_Keyboard_2", "2键" },
        { "Icon_Keyboard_3", "3键" },
        { "Icon_Keyboard_4", "4键" },
        { "Icon_Keyboard_5", "5键" },
        { "Icon_Keyboard_6", "6键" },
        { "Icon_Keyboard_7", "7键" },
        { "Icon_Keyboard_8", "8键" },
        { "Icon_Keyboard_9", "9键" },

        // ── 键盘功能键 ──
        { "Icon_Keyboard_F1", "F1键" },
        { "Icon_Keyboard_F2", "F2键" },
        { "Icon_Keyboard_F3", "F3键" },
        { "Icon_Keyboard_F4", "F4键" },
        { "Icon_Keyboard_F5", "F5键" },
        { "Icon_Keyboard_F6", "F6键" },
        { "Icon_Keyboard_F8", "F8键" },
        { "Icon_Keyboard_F9", "F9键" },
        { "Icon_Keyboard_F10", "F10键" },
        { "Icon_Keyboard_F11", "F11键" },
        { "Icon_Keyboard_F12", "F12键" },

        // ── 键盘特殊键 ──
        { "Icon_Keyboard_Esc", "Esc键" },
        { "Icon_Keyboard_Escape", "Esc键" },
        { "Icon_Keyboard_Enter", "回车键" },
        { "Icon_Keyboard_Return", "回车键" },
        { "Icon_Keyboard_Space", "空格键" },
        { "Icon_Keyboard_SpaceBar", "空格键" },
        { "Icon_Keyboard_Tab", "Tab键" },
        { "Icon_Keyboard_Shift", "Shift键" },
        { "Icon_Keyboard_LeftShift", "左Shift键" },
        { "Icon_Keyboard_RightShift", "右Shift键" },
        { "Icon_Keyboard_Ctrl", "Ctrl键" },
        { "Icon_Keyboard_Control", "Ctrl键" },
        { "Icon_Keyboard_LeftControl", "左Ctrl键" },
        { "Icon_Keyboard_RightControl", "右Ctrl键" },
        { "Icon_Keyboard_Alt", "Alt键" },
        { "Icon_Keyboard_LeftAlt", "左Alt键" },
        { "Icon_Keyboard_RightAlt", "右Alt键" },
        { "Icon_Keyboard_Backspace", "退格键" },
        { "Icon_Keyboard_Delete", "Delete键" },
        { "Icon_Keyboard_Home", "Home键" },
        { "Icon_Keyboard_End", "End键" },
        { "Icon_Keyboard_PageUp", "PageUp键" },
        { "Icon_Keyboard_PageDown", "PageDown键" },
        { "Icon_Keyboard_Insert", "Insert键" },
        { "Icon_Keyboard_PrintScreen", "PrintScreen键" },
        { "Icon_Keyboard_CapsLock", "CapsLock键" },
        { "Icon_Keyboard_NumLock", "NumLock键" },
        { "Icon_Keyboard_ScrollLock", "ScrollLock键" },
        { "Icon_Keyboard_Pause", "Pause键" },

        // ── 方向键 ──
        { "Icon_Keyboard_Up", "方向上键" },
        { "Icon_Keyboard_Down", "方向下键" },
        { "Icon_Keyboard_Left", "方向左键" },
        { "Icon_Keyboard_Right", "方向右键" },

        // ── 鼠标 ──
        { "Icon_Keyboard_LMB", "鼠标左键" },
        { "Icon_Keyboard_LeftMouseButton", "鼠标左键" },
        { "Icon_Keyboard_RMB", "鼠标右键" },
        { "Icon_Keyboard_RightMouseButton", "鼠标右键" },
        { "Icon_Keyboard_MMB", "鼠标中键" },
        { "Icon_Keyboard_MiddleMouseButton", "鼠标中键" },
        { "Icon_Keyboard_MouseWheelUp", "滚轮上" },
        { "Icon_Keyboard_MouseWheelDown", "滚轮下" },

        // ── 小键盘 ──
        { "Icon_Keyboard_NumPad0", "小键盘0" },
        { "Icon_Keyboard_NumPad1", "小键盘1" },
        { "Icon_Keyboard_NumPad2", "小键盘2" },
        { "Icon_Keyboard_NumPad3", "小键盘3" },
        { "Icon_Keyboard_NumPad4", "小键盘4" },
        { "Icon_Keyboard_NumPad5", "小键盘5" },
        { "Icon_Keyboard_NumPad6", "小键盘6" },
        { "Icon_Keyboard_NumPad7", "小键盘7" },
        { "Icon_Keyboard_NumPad8", "小键盘8" },
        { "Icon_Keyboard_NumPad9", "小键盘9" },
        { "Icon_Keyboard_NumPadAdd", "小键盘加" },
        { "Icon_Keyboard_NumPadSubtract", "小键盘减" },
        { "Icon_Keyboard_NumPadMultiply", "小键盘乘" },
        { "Icon_Keyboard_NumPadDivide", "小键盘除" },
        { "Icon_Keyboard_NumPadDecimal", "小键盘点" },

        // ── Xbox 手柄 ──
        { "Icon_Xbox_A", "A键(手柄)" },
        { "Icon_Xbox_B", "B键(手柄)" },
        { "Icon_Xbox_X", "X键(手柄)" },
        { "Icon_Xbox_Y", "Y键(手柄)" },
        { "Icon_Xbox_LB", "LB键(手柄)" },
        { "Icon_Xbox_RB", "RB键(手柄)" },
        { "Icon_Xbox_LT", "LT键(手柄)" },
        { "Icon_Xbox_RT", "RT键(手柄)" },
        { "Icon_Xbox_LS", "左摇杆按下(手柄)" },
        { "Icon_Xbox_RS", "右摇杆按下(手柄)" },
        { "Icon_Xbox_LeftThumbstick", "左摇杆按下(手柄)" },
        { "Icon_Xbox_RightThumbstick", "右摇杆按下(手柄)" },
        { "Icon_Xbox_Dpad_Up", "十字键上(手柄)" },
        { "Icon_Xbox_Dpad_Down", "十字键下(手柄)" },
        { "Icon_Xbox_Dpad_Left", "十字键左(手柄)" },
        { "Icon_Xbox_Dpad_Right", "十字键右(手柄)" },
        { "Icon_Xbox_Start", "Start键(手柄)" },
        { "Icon_Xbox_Menu", "Menu键(手柄)" },
        { "Icon_Xbox_Back", "Back键(手柄)" },
        { "Icon_Xbox_View", "View键(手柄)" },

        // ── PS 手柄 ──
        { "Icon_PS_Cross", "叉键(PS手柄)" },
        { "Icon_PS_Circle", "圈键(PS手柄)" },
        { "Icon_PS_Square", "方键(PS手柄)" },
        { "Icon_PS_Triangle", "三角键(PS手柄)" },
        { "Icon_PS_L1", "L1键(PS手柄)" },
        { "Icon_PS_R1", "R1键(PS手柄)" },
        { "Icon_PS_L2", "L2键(PS手柄)" },
        { "Icon_PS_R2", "R2键(PS手柄)" },
        { "Icon_PS_L3", "L3键(PS手柄)" },
        { "Icon_PS_R3", "R3键(PS手柄)" },
        { "Icon_PS_Dpad_Up", "十字键上(PS手柄)" },
        { "Icon_PS_Dpad_Down", "十字键下(PS手柄)" },
        { "Icon_PS_Dpad_Left", "十字键左(PS手柄)" },
        { "Icon_PS_Dpad_Right", "十字键右(PS手柄)" },
        { "Icon_PS_Options", "Options键(PS手柄)" },
        { "Icon_PS_Share", "Share键(PS手柄)" },
        { "Icon_PS_Touchpad", "触摸板(PS手柄)" },

        // ── 通用手柄（容错） ──
        { "Icon_Gamepad_A", "A键(手柄)" },
        { "Icon_Gamepad_B", "B键(手柄)" },
        { "Icon_Gamepad_X", "X键(手柄)" },
        { "Icon_Gamepad_Y", "Y键(手柄)" },
        { "Icon_Gamepad_Up", "十字键上(手柄)" },
        { "Icon_Gamepad_Down", "十字键下(手柄)" },
        { "Icon_Gamepad_Left", "十字键左(手柄)" },
        { "Icon_Gamepad_Right", "十字键右(手柄)" },
    };

    /// <summary>已知设备类型标记 → 中文设备名</summary>
    internal static readonly Dictionary<string, string> DeviceLabels = new()
    {
        { "Keyboard", "" },
        { "Xbox", "(手柄)" },
        { "PS", "(PS手柄)" },
        { "Gamepad", "(手柄)" },
    };

    /// <summary>引导文案 &lt;KB&gt;…&lt;/&gt; / &lt;GP&gt;…&lt;/&gt; 装饰器里的原始键名 → 中文按键名。
    /// 数据实锤：pak 官方引导表 FUStGuideNodeDesc 全表出现过的键名是
    /// W/S/A/D（键盘）与 Gamepad_Left2D / Left2D / Gamepad_FaceButton_Right（手柄，后者＝B＝闪身/翻滚）；
    /// 其余按 UE 标准 FKey 名补全（面键/肩键/扳机/摇杆/十字键/Start/Back）。
    /// 注意：引导文案里的按键图标**不止**这两种装饰器写法——还有大量"裸写"的动作名（2026-10-08 实锤），
    /// 那批由 <see cref="ScrubInputIconNames"/> 处理，两条路都要走。</summary>
    internal static readonly Dictionary<string, string> InputKeyMap = new()
    {
        // ── 手柄（UE 标准 FKey 名）──
        { "Gamepad_FaceButton_Bottom", "A键(手柄)" },
        { "Gamepad_FaceButton_Right", "B键(手柄)" },
        { "Gamepad_FaceButton_Left", "X键(手柄)" },
        { "Gamepad_FaceButton_Top", "Y键(手柄)" },
        { "Gamepad_LeftShoulder", "LB键(手柄)" },
        { "Gamepad_RightShoulder", "RB键(手柄)" },
        { "Gamepad_LeftTrigger", "LT键(手柄)" },
        { "Gamepad_RightTrigger", "RT键(手柄)" },
        { "Gamepad_LeftThumbstick", "左摇杆按下(手柄)" },
        { "Gamepad_RightThumbstick", "右摇杆按下(手柄)" },
        { "Gamepad_Left2D", "左摇杆(手柄)" },
        { "Left2D", "左摇杆(手柄)" },
        { "Gamepad_Right2D", "右摇杆(手柄)" },
        { "Right2D", "右摇杆(手柄)" },
        { "Gamepad_DPad_Up", "十字键上(手柄)" },
        { "Gamepad_DPad_Down", "十字键下(手柄)" },
        { "Gamepad_DPad_Left", "十字键左(手柄)" },
        { "Gamepad_DPad_Right", "十字键右(手柄)" },
        { "Gamepad_Special_Right", "Start键(手柄)" },
        { "Gamepad_Special_Left", "Back键(手柄)" },

        // ── 键盘（引导表里给的是裸键名或 UE 名）──
        { "SpaceBar", "空格键" },
        { "Space", "空格键" },
        { "One", "1键" },
        { "Two", "2键" },
        { "Three", "3键" },
        { "Four", "4键" },
        { "Five", "5键" },
        { "Six", "6键" },
        { "Seven", "7键" },
        { "Eight", "8键" },
        { "Nine", "9键" },
        { "Zero", "0键" },
        { "BackSpace", "退格键" },
        { "LeftShift", "左Shift键" },
        { "LeftControl", "左Ctrl键" },
        { "LeftAlt", "左Alt键" },
        { "Enter", "回车键" },
        { "Escape", "Esc键" },
        { "Tab", "Tab键" },
    };

    /// <summary>&lt;KB&gt;/&lt;GP&gt; 装饰器内容 → 可朗读文本（游戏 UI 画的是按键图标，内容不是给玩家看的文本）。
    /// 认得 → 中文按键名；单个字母/数字（W、1）→ "W键"；含中日韩字符（万一被当普通文本包起来）→ 原样返回；
    /// 其余纯英文图标名 → ""（调用方整段删，绝不把英文念给玩家）。</summary>
    internal static string TranslateInputKeyName(string? raw)
    {
        var k = (raw ?? "").Trim();
        if (k.Length == 0) return "";
        if (InputKeyMap.TryGetValue(k, out var name)) return name;
        if (k.Length == 1 && char.IsLetterOrDigit(k[0])) return char.ToUpperInvariant(k[0]) + "键";
        foreach (var ch in k) if (ch >= '\u2e80') return k;
        return "";
    }

    /// <summary>游戏键名（按键映射里 FKey 的 ToString，如 RightMouseButton / LeftShift / Gamepad_RightTrigger）
    /// → 可朗读按键名。先走 <see cref="InputKeyMap"/>，再退回按图标纹理名建的那张 <see cref="KeyNameMap"/>
    /// （鼠标键、功能键等只在后一张表里）。查不到返回 null——调用方不念，绝不猜。</summary>
    internal static string? TranslateDisplayedKey(string? rawKeyName)
    {
        var k = (rawKeyName ?? "").Trim();
        if (k.Length == 0) return null;
        var named = TranslateInputKeyName(k);
        if (named.Length > 0) return named;
        if (KeyNameMap.TryGetValue("Icon_Keyboard_" + k, out var kb)) return kb;
        return null;
    }

    /// <summary>"汉字类"字符（汉字 + 中文标点 + 全角符号）：用来判断图标名/空格是不是夹在中文里。</summary>
    const string CjkClass = @"\u2e80-\u9fff\u3000-\u303f\uff00-\uffef";

    /// <summary>裸图标名——没有 &lt;IA&gt;/&lt;KB&gt;/&lt;GP&gt; 装饰器包着、直接写在文案里的按键图标名。
    /// 三种形态，全部有官方表实据：
    ///   ① 含下划线的内部名：<c>IA_B1Sprint_GP</c> / <c>B1Roll_KB</c> / <c>Gamepad_FaceButton_Right</c> / <c>Roll_GP</c>；
    ///   ② B1/GSUI/Icon 前缀的动作名：<c>B1HeavyAttack</c> / <c>GSUIStart</c> / <c>B1SwitchWeaponPosePoke</c>；
    ///   ③ 紧贴汉字的真驼峰动作名：<c>HeavyAttack重击</c> / <c>LightAttack轻击</c>
    ///      （要求"小写字母之后还有大写"，所以 BIOS / CPU / Cookie / Game / SSL / HDR 这类正常英文不会被误伤）。</summary>
    const string BareIconToken =
        @"(?:[A-Za-z0-9]*_[A-Za-z0-9_]*"
        + @"|(?:B\d|GSUI|Icon)[A-Za-z0-9_]*"
        + @"|[A-Za-z][A-Za-z0-9]*[a-z][A-Za-z0-9]*[A-Z][A-Za-z0-9]*(?=[" + CjkClass + @"])"
        + @")";

    /// <summary>一串裸图标名（空格或逗号分隔，官方表里成串出现，如
    /// <c>IA_B1Sprint_GP,IA_B1Sprint_Trigger_GP,B1Sprint_KB</c>）：
    /// 图标名**之间**的分隔空白/逗号一起删净（不留孤零零的逗号），前后的空白也收掉。
    ///
    /// <para>2026-10-08 修：这里**故意不吞"末尾那个逗号"**。官方文案里裸图标名后面跟逗号的共 12 处
    /// （全量核对），其中 10 处是句读逗号（<c>轻棍衔接重棍B1HeavyAttack，消耗一段棍势</c>），
    /// 吞掉会念成"衔接重棍消耗"、丢一个停顿；另外 2 处是图标名之间的分隔逗号，由上面的重复段吃掉。
    /// 所以末尾只收空白。</para></summary>
    const string BareIconRun =
        @"[ \t]*(?<![A-Za-z0-9_])" + BareIconToken
        + @"(?:[ \t]*[,，、]?[ \t]*" + BareIconToken + @")*[ \t]*";

    /// <summary>把"按键图标"处理成人话（教学横幅/弹窗引导/通用弹窗/确认弹窗共用同一份口径）：
    /// 带装饰器的按键名翻中文，带装饰器的动作名与**裸写**的图标名一律删，再收掉留下的空格与逗号。
    ///
    /// <para>2026-10-08 修（用户反馈"教学播报有些问题，有莫名其妙的英文"）：
    /// 实机日志 <c>[GuideTip] 朗读: 教学：IA_B1Sprint_GP,IA_B1Sprint_Trigger_GP,B1Sprint_KB 疾奔</c>（疾奔教学），
    /// 另有 <c>教学：锁定。B1CameraLock锁定敌人</c>、<c>教学：B1Roll_KB Gamepad_FaceButton_Right 连续翻滚可扑灭火势</c>。
    /// 根因：老口径只认 &lt;IA&gt; 装饰器（而且那正则有字符集漏洞、连 <c>IA_B1Sprint_GP</c> 都匹配不上），
    /// 但官方引导文案里图标名**两种写法都有**，裸写的那批从头到尾是念给玩家听的。</para>
    ///
    /// <para>实据（pakdata 官方 <c>zh_Game.locres</c> 全量解析 = "" 表 1110 条 + <c>StringKVMapDesc</c> 38822 条，
    /// 去掉空值后 39926 段逐段核对）：会被本方法改动的段 768 条，**丢汉字的段 0 条**
    /// （<c>&lt;KB&gt;W&lt;/&gt;</c> → "W键" 这类是新增的中文键名，不算丢字）；含图标名的段 203 条，
    /// 改完只剩 5 段还带连续拉丁字母，而且都是正常内容（AMD/DLSS 品牌名、一条 uasset 资源路径）；
    /// 正常英文（BIOS/CPU/Cookie/Game Science/HDR…）原样保住。</para>
    ///
    /// <para>取值提醒：官方同一段文案常有两个变体——带装饰器的 <c>X</c>（如
    /// <c>FUStGuideNodeDesc.130301.GuideDesc</c> = <c>&lt;IA&gt;B1CameraLock&lt;/&gt;锁定敌人</c>）
    /// 和不带装饰器的 <c>X.All</c>（= <c>B1CameraLock锁定敌人</c>）。实机（游戏 ToFText / 引导表朗读）
    /// 拿到的是 <c>.All</c> 那一版，所以裸写规则是主路径，不是兜底。</para>
    /// </summary>
    internal static string ScrubInputIconNames(string? s)
    {
        if (string.IsNullOrEmpty(s)) return s ?? "";
        try
        {
            // ① <KB>W</> / <GP>Gamepad_FaceButton_Right</>：写的是**真按键名** → 翻中文按键名（认不得 → 空）
            s = Regex.Replace(s, @"<(?:KB|GP)>([^<>]*)</>", m => TranslateInputKeyName(m.Groups[1].Value));
            // ② <IA>…</> / <IAAS>…</>：写的是**动作名**（或逗号分隔的图标清单）→ 不猜按键，整段删
            //    （官方表全量核对：这两种标签里没有中文，删了不丢文案）
            s = Regex.Replace(s, @"<(?:IA|IAAS)>[^<>]*</>", "");
            // ③ 裸写的图标名：成串出现，连分隔空白/逗号一起删
            s = Regex.Replace(s, BareIconRun, "");
            // ④ 收尾：删图标名留下的连续逗号，以及"两个汉字之间"的空格（那是图标占位的残留，
            //    不是文案本身的空格——官方表里中文正文不会用空格断词）
            s = Regex.Replace(s, @"[ \t]*[,，、](?:[ \t]*[,，、])+[ \t]*", "");
            s = Regex.Replace(s, @"^[ \t]*[,，、;；]+[ \t]*", "");
            s = Regex.Replace(s, @"(?<=[" + CjkClass + @"])[ \t]+(?=[" + CjkClass + @"])", "");
            return s;
        }
        catch { return s ?? ""; }
    }

    /// <summary>把文案里的裸写图标名（<see cref="BareIconRun"/>）交给调用方解析。
    /// 只负责定位“哪一段是图标名”；具体换成什么键由调用方决定（需要游戏动作表/当前设备）。
    /// <see cref="ScrubInputIconNames"/> 仍会在后面删掉调用方认不出的残留。</summary>
    internal static string ReplaceBareInputIconRuns(string? s, Func<string, string> resolveRun)
    {
        if (string.IsNullOrEmpty(s)) return s ?? "";
        try { return Regex.Replace(s, BareIconRun, m => resolveRun(m.Value)); }
        catch { return s ?? ""; }
    }

    /// <summary>控件名 → 中文按键名（GSInputActionIcon 的 FName）</summary>
    internal static string? MapWidgetName(string? widgetName)
        => widgetName switch
        {
            "InputA" => "A键(手柄)",
            "InputB" => "B键(手柄)",
            "InputX" => "X键(手柄)",
            "InputY" => "Y键(手柄)",
            "InputLB" => "LB键(手柄)",
            "InputRB" => "RB键(手柄)",
            "InputLT" => "LT键(手柄)",
            "InputRT" => "RT键(手柄)",
            "InputLS" => "左摇杆按下(手柄)",
            "InputRS" => "右摇杆按下(手柄)",
            "InputR3" => "右摇杆按下(手柄)",
            "InputVUGp" => "左摇杆(手柄)",
            "InputVUKb" => "方向键(键盘)",
            "InputVDGp" => "十字键(手柄)",
            "InputVDKb" => "方向键(键盘)",
            "InputUp" => "方向上键",
            "InputDown" => "方向下键",
            "InputLeft" => "方向左键",
            "InputRight" => "方向右键",
            "InputIcon" => null,
            _ => null
        };

    /// <summary>占位控件名（蓝图默认命名，不是真实按键；读取失败回退到这类名字时调用方应跳过）。
    /// 2026-08-13 拾遗页 F1 实测：确认/返回图标纹理读不到，回退 FName 就是 "InputIcon"。</summary>
    internal static bool IsKeyPlaceholder(string name)
        => name is "InputIcon" or "ImgKeyIcon";
}
