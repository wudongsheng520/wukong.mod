using System.Runtime.InteropServices;
using System.Threading;
using UnrealEngine.InputCore;
using WkAccess.A11y;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod;

/// <summary>
/// <b>改键态（"等下一个键"）</b>：设置菜单里在某个键位条目上按回车 → 进这个态，
/// 下一个键就是新键；按退格/ESC 取消，一个字节都不改。
///
/// <para><b>谁在听</b>：<see cref="KeyboardPoller"/> 的按下回调把每一个键先送到这里
/// （<see cref="TryKeyDown"/> 的哨兵是"改键态开着吗"，<b>开着就吞掉，别的键位一律静默</b>——
/// 不然玩家想绑 <c>O</c>，一按 <c>O</c> 扫描先响了）。鼠标键与手柄键压根不走这条链，
/// 所以"只收键盘键"天然成立；只在玩家按了鼠标/手柄时由 <c>MouseHoldKeys</c> 来问一句
/// （<see cref="TryAnnounceEditing"/>），补一句"只支持键盘键"。</para>
///
/// <para><b>规矩（用户 2026-10-11 定稿、2026-12-13 改了一条，见 <c>docs/键位自定义-实施计划.md</c> §二、§四）</b>：
/// ① 最多一个修饰键（Shift/Ctrl/Alt 任选其一 + 一个主键，三键组合不收）；
/// ② 修饰键单独按不算主键，提示"请再按一个主键"、仍在改键态；
/// ③ 按到表外的键 → "这个键暂不支持"，仍在改键态；
/// ④ 成功 = 立刻生效 + 立刻落盘，播报只有一句「功能名 + 新键」；
/// ⑤ <b>绑到别人已经占着的键位组合 → 拦下来</b>，念"某某键，某某功能在用，换个键"，仍停在改键态
/// （2026-12-13 用户改的口径：一个键位组合只归一个功能，先占着的"暂时定死"；原来是照存不拦、只补半句"重复"）；
/// ⑥ 按住型（<c>J</c>/<c>K</c>）成功台词照旧念功能名，玩家是<b>按下那一刻</b>听见的（不在松开时念）。</para>
/// </summary>
internal static class KeyCapture
{
    const int VK_SHIFT = 0x10;
    const int VK_CONTROL = 0x11;
    const int VK_MENU = 0x12;   // Alt

    /// <summary>改键成功后干什么（参数：新键、Shift/Ctrl/Alt 是不是要一起按）。
    /// 由设置菜单在进态那一刻挂上（存档、播报都归调用方）。</summary>
    public delegate void Done(FKey key, bool shift, bool ctrl, bool alt);

    static int _active;          // 1 = 改键态开着（Interlocked 用）
    static int _pendingMod;      // 只按了修饰键时的收键口（1=Shift 2=Ctrl 3=Alt），0 = 还没按
    static int _pressSeen;       // 这一按是否已经处理/播报过（鼠标手柄的"只支持键盘键"只念一次）
    static Done? _onDone;

    /// <summary>此刻正在改哪一条（条目播报里要用；不在改键态返回 null）。</summary>
    public static string? EditingId { get; set; }

    /// <summary>此刻是不是在等下一个键（拨给外面用的只有"要不要让路"这一类判断）。</summary>
    public static bool IsActive => Volatile.Read(ref _active) == 1;

    /// <summary>进改键态。已经在改键态时再按一次回车 = 退出改键态（不写任何东西）。</summary>
    public static void Begin(string entryName, string entryId, Done onDone)
    {
        if (IsActive)
        {
            Cancel();
            Speak("已取消改键");
            return;
        }
        EditingId = entryId;
        _onDone = onDone;
        _pendingMod = 0;
        _pressSeen = 0;
        Volatile.Write(ref _active, 1);
        A11yLog.Info($"[改键] 进入改键态：{entryName}（等下一个键；退格/ESC 取消）");
        A11yTolk.Speak("正在编辑，按对应键更改，退格取消", interrupt: true, bypassSuppress: true);
    }

    /// <summary>退出改键态（退格、ESC，或菜单被关掉）。不写配置、不播报（取消话由调用方说）。</summary>
    public static void Cancel()
    {
        if (!IsActive) return;
        Volatile.Write(ref _active, 0);
        _onDone = null;
        _pendingMod = 0;
        _pressSeen = 0;
        EditingId = null;
        A11yLog.Info("[改键] 退出改键态（未改任何键）");
    }

    /// <summary>改键态里的每一个按下：<b>返回真 = 这一下已经归改键管、外面什么都别做</b>。</summary>
    public static bool TryKeyDown(FKey key)
    {
        if (!IsActive) return false;
        _pressSeen = 1;

        if (ModOf(key) != 0) { _pendingMod = ModOf(key); return true; }   // 只按了修饰键：继续等主键

        // 退格 / ESC = **取消改键**（2026-10-11 计划 §二 定稿：退格取消回列表、ESC 第一下取消、
        // 第二下才关菜单）。2026-12-13 补上实现：这两颗键以前会一路走到下面"当新键用"，
        // 撞键拦截上来之后更会被念成"Esc键，Esc在用，换个键"，所以必须在收键口第一道就认成取消。
        if (key.Equals(EKeys.BackSpace) || key.Equals(EKeys.Escape))
        {
            bool esc = key.Equals(EKeys.Escape);
            Cancel();
            Speak("已取消改键");
            A11yLog.Info($"[改键] {(esc ? "ESC" : "退格")} 取消改键（不写任何东西）");
            return true;
        }

        bool shift = Held(VK_SHIFT), ctrl = Held(VK_CONTROL), alt = Held(VK_MENU);
        if (_pendingMod != 0)   // 先按了修饰键、又按主键：这一次主键要按着那个修饰键才算
        {
            shift = _pendingMod == 1; ctrl = _pendingMod == 2; alt = _pendingMod == 3;
        }

        var editable = KeyTable.KeyFromName(KeyTable.KeyName(key));
        if (editable == null)
        {
            // 表外的键（本仓库 USharp 封装没给 EKeys 常量的那些）：不写、不退态，让玩家再按一个
            Speak("这个键暂不支持，请再按一个键");
            return true;
        }

        // ⑤ 撞键一律拦下（2026-12-13 用户拍板：一个键/组合键只归一个功能，"暂时定死"，
        // 别的功能再想用它就拦下来并说清楚是谁在用）。判据是 FirstOverlap 的"能不能同时命中"，
        // 不只是"一模一样"——会被先登记那条盖住的（例如裸键吃掉 Ctrl+组合键）也算撞。
        // 拦下时**不退出改键态、不写配置**（和"只按了修饰键""表外的键"同一类处理）。
        var shiftReq = shift ? KeyTable.Req.Yes : KeyTable.Req.No;
        var ctrlReq = ctrl ? KeyTable.Req.Yes : KeyTable.Req.No;
        var altReq = alt ? KeyTable.Req.Yes : KeyTable.Req.No;
        var dup = KeyTable.FirstOverlap(EditingId ?? "", editable.Value, shiftReq, ctrlReq, altReq);
        if (dup != null)
        {
            Speak($"{KeyTable.Describe(editable.Value, shiftReq, ctrlReq, altReq)}，{dup.Name}在用，换个键");
            A11yLog.Info($"[改键] 拒绝：{KeyTable.Describe(editable.Value, shiftReq, ctrlReq, altReq)} "
                         + $"已被 {dup.Name}（{dup.Id}）占用");
            return true;
        }

        // 先把改键态关掉再回调：回调里要播报成功台词，而"改键态开着"这几个字不该出现在台词之外
        var cb = _onDone;
        _onDone = null;
        EditingId = null;
        Volatile.Write(ref _active, 0);
        _pendingMod = 0;

        try { cb?.Invoke(editable.Value, shift, ctrl, alt); }
        catch (Exception ex) { A11yLog.Error($"[改键] 新键应用失败: {ex.Message}"); Speak("改键失败"); }
        return true;
    }

    /// <summary>玩家按了不走的键（鼠标左右键、手柄键）时补一句"只支持键盘键"，
    /// 仍在改键态继续等；同一次按下只念一次（不刷屏）。</summary>
    public static void TryAnnounceEditing()
    {
        if (!IsActive || _pressSeen != 0) return;
        _pressSeen = 1;
        A11yLog.Info("[改键] 收到鼠标键或手柄键（本功能只收键盘键）");
        Speak("只支持键盘键");
    }

    /// <summary>按下沿复位（松开时调）：让"下一次按下"能再报一次失败提示。</summary>
    public static void ClearPress() { _pressSeen = 0; }

    static int ModOf(FKey key)
        => key.Equals(EKeys.LeftShift) || key.Equals(EKeys.RightShift) ? 1
         : key.Equals(EKeys.LeftControl) || key.Equals(EKeys.RightControl) ? 2
         : key.Equals(EKeys.LeftAlt) || key.Equals(EKeys.RightAlt) ? 3
         : 0;

    static bool Held(int vk)
    {
        try { return (GetAsyncKeyState(vk) & 0x8000) != 0; }
        catch { return false; }
    }

    static void Speak(string text) => A11yTolk.Speak(text, interrupt: true, bypassSuppress: true);

    [DllImport("user32.dll")]
    static extern short GetAsyncKeyState(int vKey);
}
