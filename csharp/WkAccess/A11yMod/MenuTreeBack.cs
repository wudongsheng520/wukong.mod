using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using WkAccess.A11y;

namespace WkAccess.A11yMod;

/// <summary>
/// 键盘版「菜单树退一层」= 照抄游戏 <c>FMenuHelper&lt;TMenuTag&gt;.TryBack()</c> 里那段循环，
/// 只去掉它开头那道人手闸（2026-10-06 用户选定"方案A"，详见
/// <c>docs/键盘键位表-20261003.md</c> §十九）。
///
/// <para><b>为什么不能直接调游戏那个方法</b>：<c>_decomp-b1ui/B1UI.GSUI/FMenuHelper.cs:577</c> 第一句就是
/// <c>if (FInputTypeTracker.CurInputType != EGSInputType.Gamepad) return false;</c> —— 这层"退子菜单"
/// 游戏只给手柄做。鼠标右键同样退不了：注入的这一下让游戏把当前输入设备记成"键鼠"，
/// 于是土地庙的 <c>UIShrineMain.OnUIActionBack</c>（<c>:705</c>）里 <c>TryBack()</c> 恒为 false，
/// 直接掉进下面"关掉整个土地庙"那一支（<c>:710-712</c>）—— 实机日志就是这个现象：
/// 退格注入的右键确实到了游戏（紧跟着一行 <c>[焦点回推] … 来源=输入触发</c>），但整个菜单被关了。</para>
///
/// <para><b>这段循环本身（<c>FMenuHelper.cs:583-597</c>，本类一字不差照抄，只在前面加了"看得见"这道闸）</b>：
/// 把 <c>_menus</c> 的档位反着遍历（先看最里面那一档），哪一档"有子菜单正开着"
/// （<c>BUI_Menu.GetIsChildActive()</c>）就对它调 <c>BUI_Menu.Back()</c>
/// ——<c>Back()</c> 就是 <c>ResetFocus()</c> = <c>GetActiveChild()?.SetFocusOn()</c>，把焦点还给那一档里
/// 当前选中的按钮；那个按钮一拿到焦点，<c>FMenuHelper</c> 当初挂的焦点事件就把它的子菜单收起来
/// （<c>FMenuHelper.cs:233-239</c>）。收完再把子菜单的滚动条推回顶部、刷新按钮状态 —— 与手柄那条路完全同款。</para>
///
/// <para><b>mod 加的闸（只有一道：看得见）</b>：游戏只在"当前该用哪套菜单"上做选择
/// （土地庙按 <c>DataStore.ShrineType</c> 分别问 <c>ShrineMenuHelper</c> / <c>TeleportMenuHelper</c>），
/// 而本类是"把页面上的菜单帮助类都试一遍"，所以必须先排掉**被藏起来的那一套**：
/// 切换主菜单/传送菜单走的是 <c>FMenuHelper.SetIsShow(false)</c>（<c>UIShrineMain.cs:593-608</c>），
/// 它只把菜单控件藏起来，**不会**清掉"子菜单还开着"那个状态。判据是整条父链上的可见性
/// （Collapsed/Hidden 都算看不见），读不到一律当看不见 —— 宁可不插手，也不去动一套看不见的菜单。
/// 另外只认"当前吃输入的那一页"（<c>GSUIPage.IsTopingUI()</c> + <c>IsCanInputUnderToping()</c>，
/// 与游戏 <c>OnUIActionBack</c> 里第一句同一把尺子）。</para>
///
/// <para><b>覆盖面</b>：全游戏只有四个 <c>FMenuHelper</c> 字段（<c>_decomp-b1ui</c> 实锤）——
/// 土地庙两个（<c>UIShrineMain.ShrineMenuHelper</c> / <c>TeleportMenuHelper</c>，页面 7）、
/// 申猴 <c>UINpcInteract._menuHelper</c>（页面 51）、复战/连战结算 <c>UIBossRushSettlement.FuncSelectMenuHelper</c>
/// （页面 92）。这四处都是"手柄 B 退一层"的写法，本类一处不漏地按同一口径接过来；
/// 其余页面本来就没有菜单树，退格照旧走原来的"注入鼠标右键"（等于游戏自己的返回）。</para>
///
/// <para><b>成功后补一声关闭音</b>：手柄 B 那条路上，这声 <c>EVT_ui_global_subinterface_close</c>
/// 是页面自己播的（<c>UIShrineMain.cs:707</c>、<c>UINpcInteract.cs:341</c>、
/// <c>UIBossRushSettlement.cs:278</c>）——我们替页面做了退层，就得把那声也补上，
/// 否则键盘玩家少了"子菜单收了"这个听觉反馈。类型是 internal，照
/// <c>BM/UI/SoundHintSpeaker.cs</c> 的做法按名字取；取不到只留一条警告，不影响退层。
/// 注：<c>PlayUISound</c> 上挂着 mod 自己的提示音钩子（SoundHintSpeaker），
/// 这个事件名不在它认的那几族里，不会被念出来。</para></summary>
internal static class MenuTreeBack
{
    /// <summary>游戏那个泛型帮助类的类型名（<c>FMenuHelper&lt;EShrineMenuTag&gt;</c> 这类）。
    /// 只按名字认：四个实例各自特化在不同标签枚举上，写不出一个共同的编译期类型。</summary>
    const string HelperTypeName = "FMenuHelper`1";

    /// <summary>成功后补的那声"子界面关闭"（页面自己播的就是这一声）。</summary>
    const string CloseSoundEvent = "EVT_ui_global_subinterface_close";

    /// <summary>沿父链找"被藏起来的祖先"最多看几层（防控件树成环时走不出来，与 KeyFocusReclaim 同款）。</summary>
    const int MaxParentHops = 16;

    /// <summary>页面类型 → 它身上的 FMenuHelper 字段（类型运行期固定，按类型缓存）。
    /// 用 ConcurrentDictionary：退格回调在加载器的按键线程上，别处若也调也是安全的。</summary>
    static readonly ConcurrentDictionary<Type, FieldInfo[]> HelperFields = new();

    /// <summary>关闭音的反射句柄（只探一次）。</summary>
    static MethodInfo? _closeSound;
    static bool _closeSoundProbed;

    /// <summary>试一次「菜单树退一层」。成功（真的退掉一层）返回 true，
    /// <paramref name="detail"/> 只进日志；没得退（页面上没有菜单树 / 没有子菜单开着）返回 false，
    /// 调用方按原样去发鼠标右键。</summary>
    public static bool TryBack(out string detail)
    {
        detail = "";
        try
        {
            var pages = GSG.UIMgr?.GetAllShowingPage();
            if (pages == null) return false;
            foreach (var page in pages)
            {
                if (page == null) continue;
                var fields = FieldsOf(page.GetType());
                if (fields.Length == 0) continue;                       // 绝大多数页面：没有菜单树，直接跳过
                if (!OnTop(page)) continue;                             // 不是"当前吃输入的那一页"
                if (TryBackPage(page, fields, out detail)) return true;
            }
        }
        catch (Exception ex) { A11yLog.Debug($"[返回键] 菜单树退层异常: {ex.Message}"); }
        return false;
    }

    // ── 找页面上所有菜单帮助类，逐个试 ────────────────────────────────────────────

    /// <summary>这一页的菜单树里挑一个"有子菜单正开着"的档位退一层。成功返回 true 并填好日志说明。</summary>
    static bool TryBackPage(GSUIPage page, FieldInfo[] fields, out string detail)
    {
        detail = "";
        foreach (var f in fields)
        {
            object? helper;
            try { helper = f.GetValue(page); } catch { continue; }
            if (helper == null) continue;

            var ht = helper.GetType();
            if (!(ReflectCache.Field(ht, "_menus")?.GetValue(helper) is IDictionary menus) || menus.Count == 0) continue;
            var boxes = ReflectCache.Field(ht, "_scrollBoxes")?.GetValue(helper) as IDictionary;

            if (!TryBackHelper(helper, menus, boxes, out string tagText)) continue;

            detail = $"菜单树退一层（页面={page.GetType().Name}，菜单字段={f.Name}，退的档位={tagText}）";
            PlayCloseSound();
            // 焦点交还：游戏那句"引擎焦点回推"原本只写给手柄（见 KeyFocusReclaim 类注释），
            // 而这一下没有产生任何游戏输入事件，所以这里主动补一次（开关关着 / 焦点健康时它自己空转）。
            KeyFocusReclaim.Try(page, "退格退一层");
            return true;
        }
        return false;
    }

    /// <summary>照抄 <c>FMenuHelper.TryBack()</c> 的循环（<c>FMenuHelper.cs:583-597</c>）。</summary>
    static bool TryBackHelper(object helper, IDictionary menus, IDictionary? boxes, out string tagText)
    {
        tagText = "";
        var keys = new List<object>();
        foreach (var k in menus.Keys) keys.Add(k);
        keys.Reverse();                                     // 游戏就是反着遍历（先看最里面那一档）

        foreach (var tag in keys)
        {
            if (!(menus[tag] is UWidget menu)) continue;
            if (Hidden(menu)) continue;                     // mod 加的闸：被藏起来的另一套菜单不算
            if (!GetIsChildActive(menu)) continue;

            if (!Back(menu)) continue;                      // BUI_Menu.Back() = 把焦点还给那一档里当前选中的按钮
            ScrollTop(boxes == null ? null : SafeIndex(boxes, SubTag(menus, tag)));
            UpdateBtnState(helper);
            tagText = $"{tag}";
            return true;
        }
        return false;
    }

    // ── 反射调用游戏那几个成员（句柄走 ReflectCache，一次取好一直用）────────────────

    static bool GetIsChildActive(UWidget menu)
    {
        try { return ReflectCache.Method(menu.GetType(), "GetIsChildActive", flatten: true)?.Invoke(menu, null) is bool b && b; }
        catch (Exception ex) { A11yLog.Debug($"[返回键] 读子菜单状态异常: {ex.Message}"); return false; }
    }

    static bool Back(UWidget menu)
    {
        try
        {
            var m = ReflectCache.Method(menu.GetType(), "Back", flatten: true);
            if (m == null) { A11yLog.Debug("[返回键] 找不到 BUI_Menu.Back，这一档退不了"); return false; }
            m.Invoke(menu, null);
            return true;
        }
        catch (Exception ex) { A11yLog.Debug($"[返回键] 子菜单退层调用异常: {ex.Message}"); return false; }
    }

    static void UpdateBtnState(object helper)
    {
        try { ReflectCache.Method(helper.GetType(), "UpdateBtnState", flatten: true)?.Invoke(helper, new object[] { false }); }
        catch (Exception ex) { A11yLog.Debug($"[返回键] 刷新菜单按钮状态异常: {ex.Message}"); }
    }

    static void ScrollTop(object? box)
    {
        if (box == null) return;
        try { ReflectCache.Method(box.GetType(), "SetScrollOffset", flatten: true)?.Invoke(box, new object[] { 0f }); }
        catch (Exception ex) { A11yLog.Debug($"[返回键] 子菜单滚动条复位异常: {ex.Message}"); }
    }

    /// <summary>照抄 <c>FMenuHelper.GetSubMenuTag</c>：档位是枚举，子菜单就是"数值 +1"的那一档。</summary>
    static object? SubTag(IDictionary menus, object tag)
    {
        int num;
        try { num = Convert.ToInt32(tag); } catch { return null; }
        foreach (var k in menus.Keys)
        {
            try { if (Convert.ToInt32(k) == num + 1) return k; } catch { }
        }
        return null;
    }

    static object? SafeIndex(IDictionary dict, object? key)
    {
        if (key == null) return null;
        try { return dict.Contains(key) ? dict[key] : null; } catch { return null; }
    }

    // ── 判据 ────────────────────────────────────────────────────────────────────

    /// <summary>这一页是不是"当前吃输入的那一页"：栈顶本页（或栈顶页声明的依赖页）、输入没被挡。
    /// 与游戏 <c>OnUIActionBack</c> 第一句 <c>if (!IsCanInputUnderToping()) return;</c> 同一把尺子
    /// —— 手柄在这一刻按 B 什么都不会发生，键盘也就什么都不做（退层与发右键都不做）。</summary>
    static bool OnTop(GSUIPage page)
    {
        try { return page.IsTopingUI() && page.IsCanInputUnderToping(); } catch { return false; }
    }

    /// <summary>控件在整条父链上是不是被藏起来了（自己或任一祖先 Collapsed/Hidden）。
    /// 读不到一律当"看不见"（保守，宁可不插手）。</summary>
    static bool Hidden(UWidget? w)
    {
        try
        {
            if (w == null || !w.IsValidLowLevel()) return true;
            if (Collapsed(w)) return true;
            var parent = w.GetParent();
            for (int i = 0; i < MaxParentHops && parent != null; i++)
            {
                if (!parent.IsValidLowLevel()) break;
                if (Collapsed(parent)) return true;
                parent = parent.GetParent();
            }
            return false;
        }
        catch { return true; }
    }

    static bool Collapsed(UWidget w)
    {
        var v = w.GetVisibility();
        return v == ESlateVisibility.Collapsed || v == ESlateVisibility.Hidden;
    }

    /// <summary>页面身上所有 <c>FMenuHelper&lt;…&gt;</c> 字段（按类型算一次，之后一直用）。</summary>
    static FieldInfo[] FieldsOf(Type pageType) => HelperFields.GetOrAdd(pageType, ComputeFields);

    static FieldInfo[] ComputeFields(Type pageType)
    {
        try
        {
            var list = new List<FieldInfo>();
            var all = ReflectCache.InstanceFields(pageType);
            if (all != null)
            {
                foreach (var f in all)
                {
                    var ft = f.FieldType;
                    if (!ft.IsGenericType) continue;
                    if (ft.GetGenericTypeDefinition().Name != HelperTypeName) continue;
                    list.Add(f);
                }
            }
            return list.ToArray();
        }
        catch { return new FieldInfo[0]; }
    }

    // ── 补那声"子界面关闭" ──────────────────────────────────────────────────────

    /// <summary>播游戏那句关闭音（best-effort：取不到句柄就只留一条警告）。</summary>
    static void PlayCloseSound()
    {
        try
        {
            var m = CloseSoundMethod();
            m?.Invoke(null, new object[] { CloseSoundEvent });
        }
        catch (Exception ex) { A11yLog.Debug($"[返回键] 子菜单关闭音播放失败: {ex.Message}"); }
    }

    static MethodInfo? CloseSoundMethod()
    {
        if (_closeSoundProbed) return _closeSound;
        _closeSoundProbed = true;
        try
        {
            var t = AccessTools.TypeByName("B1UI.Script.GSUI.Util.GSUIAudioUtil");
            if (t == null)
            {
                A11yLog.Warning("[返回键] 找不到 GSUIAudioUtil，子菜单退层的关闭音不补（其余照旧）");
                return null;
            }
            _closeSound = AccessTools.Method(t, "PlayUISound", new[] { typeof(string) });
            if (_closeSound == null)
                A11yLog.Warning("[返回键] 找不到 GSUIAudioUtil.PlayUISound(string)，子菜单退层的关闭音不补（其余照旧）");
        }
        catch (Exception ex) { A11yLog.Warning($"[返回键] 取 GSUIAudioUtil 句柄异常（关闭音不补）: {ex.Message}"); }
        return _closeSound;
    }
}
