using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.A11yMod.Patches;   // GSUIPagePropWatch（2026-10-12 §3.2：订话头页 IsShowing）

namespace WkAccess.BM.UI;

/// <summary>
/// 学习天赋页（BUI_LearnTalent_C，页 30）播报器 — 进入页面时朗读详情面板：
/// 天赋/技能名、类型、冷却、消耗、神力消耗、描述。
///
/// <para><b>2026-10-12 改造</b>：原来靠 <c>SceneMonitor.OnTick</c> 那支 2 秒轮询 +
/// 内容没绑定时 500ms×4 次退避重试；现在改订游戏自己的 prop：</para>
/// <list type="bullet">
/// <item><b>进出页</b>：<c>GSUIPage.IsShowing</c>（声明 <c>_decomp-b1ui\GSE.GSUI\GSUIPage.cs:130</c>、
/// 写点 <c>:326</c>）——true 念一次、false 复位。订法见 <c>A11yMod\Patches\GSUIPagePropWatch.cs</c>。
/// 页 30 是 <c>IsKeepAlive:false</c>（<c>B1UI.GSUI\B1GSUIMgr.cs:45</c>），每次进都重新构造，钩子必响。</item>
/// <item><b>换格</b>：<c>DSSpellDetail.CurSelectedSpell</c>（声明
/// <c>B1UI.GSUI\DSSpellDetail.cs:286</c>、写点 <c>:364</c>）与 <c>CurSelectedTalent</c>
/// （<c>:284</c> / <c>:358</c>）。官方 handler <c>VISpellDetail.cs:804-859</c>
/// （<c>OnChangeCurSelectSpell</c>，绑在 <c>:213</c>）就是<b>写详情面板那几句文本</b>的地方，
/// 官方在 <c>VISpellDetail</c> 构造时先注册（<c>:212-213</c>，由 <c>UILearnTalent.cs:57</c> 的
/// <c>new VISpellDetail(...)</c> 触发）、mod 在页面构造后置里后注册 → 回调里读控件一定读到新值。</item>
/// <item><b>辅助</b>：<c>DSLearnTalent.CurSelectedSpellId</c>（<c>DSLearnTalent.cs:271</c>、
/// 写点 <c>:924</c>，带 <c>ForceInvoke:true</c>，同一格重复进页也会回调）。<b>只作辅助</b>：
/// <c>VISpellTypePanel.cs:412-416 OnFocusItem</c> 是"先发 id 再写文本"，
/// 单靠它会晚一拍；<c>:214-218 ShowSpellDetail</c> 才是"先写文本再发 id"。</item>
/// </list>
///
/// <para><b>兜底</b>：<see cref="Poll"/>（签名不变，SceneMonitor.OnTick 还在调）只在
/// prop 没订上时跑；页面没构造出来时由启动对账补订。</para>
///
/// <para><b>数据源</b>：详情面板文本控件（TxtName/TxtSpellType/TxtCd/TxtCost/TxtEnergy/描述滚动区）。</para>
/// </summary>
public static class LearnTalentAnnouncer
{
    /// <summary>学习页详情文本就绪时触发，由 A11yMod 层订阅并朗读</summary>
    public static event Action<string>? OnDetailReady;

    /// <summary>是否已改由 prop 驱动（页 30 的 IsShowing + DSSpellDetail 的两个选中 prop 都订上了）。
    /// 供 2 秒心跳做闸：true 时 <see cref="Poll"/> 自己直接返回，一拍都不跑。
    /// 页面销毁退订时把闸放回 false，避免"环境变了、prop 却没人订"这种静默失效。</summary>
    public static bool EventDriven => _eventDriven;

    // ── 状态 ──
    static bool _announced;          // 本次进页是否已经念过（IsShowing=true 那一下只念一次）
    static bool _eventDriven;
    static bool _showing;            // 页 30 此刻在不在台上
    static bool _startupReconciled;
    static int _recheckCount;        // 同一次进页的"面板还没就绪"兜底对账次数（最多 1 次）
    static GSUIPage? _page;
    static int _lastSpellId;         // 只作日志用：这次是哪一个法术/格子变了

    // ── 订着的 prop（退订要拿同一个委托实例，故存字段）──
    static GSUIBiProp<bool>? _showingProp;
    static GSUIBiProp<DSTalent>? _talentProp;
    static GSUIBiProp<DSSpell>? _spellProp;
    static GSUIBiProp<int>? _talentStoreSpellIdProp;

    static readonly GSUIBiProp<bool>.ValueChangedHandler _hShowing = HandleShowingChanged;
    static readonly GSUIBiProp<DSTalent>.ValueChangedHandler _hTalent = HandleTalentChanged;
    static readonly GSUIBiProp<DSSpell>.ValueChangedHandler _hSpell = HandleSpellChanged;
    static readonly GSUIBiProp<int>.ValueChangedHandler _hTalentStoreSpellId = HandleSpellIdChanged;

    /// <summary>页面激活事件通道（SceneMonitor.OnEvtUIActived 调用）。2026-10-12 起是备胎：
    /// 主驱动是 <c>IsShowing</c>，两条腿同一句话由 <c>_announced</c> 去重，谁先到都行。</summary>
    public static void NotifyPageActivated(EnPageID pageId)
    {
        if (pageId != EnPageID.LearnTalent) return;
        TryAnnounce(announce: true);
    }

    /// <summary>轮询兜底（SceneMonitor.OnTick 调用）：热重载后已在页面时补播；离开后复位。
    /// 2026-10-12：prop 订上之后这条腿整支早退，只留作"订不上"的兜底。</summary>
    public static void Poll()
    {
        if (_eventDriven) return;   // prop 已在主驱动，这条腿不再读栈顶页
        try
        {
            var topPage = GSG.UIMgr?.GetStackTopUIPage();
            if (topPage == null) return;

            if (topPage.GetType().Name == "BUI_LearnTalent_C")
            {
                TryAnnounce(announce: true);
            }
            else
            {
                _announced = false;
            }
        }
        catch
        {
        }
    }

    // ── 补丁转发（A11yMod\Patches\PageShowPropPatch.cs）──────────────────────

    /// <summary>页 30 构造好了（构造后置钩子）：订 <c>IsShowing</c> 与 <c>DSSpellDetail</c> 的两个选中 prop。
    /// 同一次会话里重复调只订一次（<c>_subscribed</c> 闸）。</summary>
    public static void NotifyPageBuilt(GSUIPage? page)
    {
        try
        {
            if (page == null || page.PageID != (int)EnPageID.LearnTalent) return;
            _page = page;
            if (_subscribed) return;

            _showingProp = page.IsShowing;
            _showingProp.OnValueChanged += _hShowing;       // 只能 +=（官方用 Delegate.Combine）

            // 主订：DSSpellDetail 两个选中项（这条腿的 handler 里文本已经写好）
            var store = GetSpellDetailStore();
            if (store != null)
            {
                _spellProp = store.CurSelectedSpell;
                _talentProp = store.CurSelectedTalent;
                _spellProp.OnValueChanged += _hSpell;
                _talentProp.OnValueChanged += _hTalent;
            }

            // 辅助：DSLearnTalent.CurSelectedSpellId（页面 DataStore 里那个 prop）
            _talentStoreSpellIdProp = ResolveTalentStoreProp(page);

            _subscribed = true;
            _eventDriven = true;   // 主驱动已就位 → 2 秒兜底那支（Poll）整支早退
            A11yLog.Info($"[LearnTalent] ✅ 已订：页 30 IsShowing + DSSpellDetail.CurSelectedSpell/CurSelectedTalent"
                         + $" + DSLearnTalent.CurSelectedSpellId（store={store != null} 辅助={_talentStoreSpellIdProp != null}）");

            // 坑①（GSUIBiProp.cs:18-34 值不变不回调）：订上时自己读一次，补"进页前就已经选好"那一路。
            // 注意此刻游戏还没跑 OnActiveShowingChange(true)（GSUIPage.cs:419 在构造后置之后），
            // 所以这里读到的一般是 false —— 真正的"进页"由 :419 那次回调送到（那一路带兜底对账）。
            _showing = page.IsShowing.Value;
            if (_showing)
            {
                _recheckCount = 0;
                TryAnnounce(announce: true, allowRecheck: true);
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[LearnTalent] 订详情 prop 异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>页 30 销毁（页 30 是 <c>IsKeepAlive:false</c>，关了必走）：退订。</summary>
    public static void NotifyPageTornDown(GSUIPage? page)
    {
        try
        {
            if (page == null || page.PageID != (int)EnPageID.LearnTalent) return;
            Unsubscribe();
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[LearnTalent] 退订详情 prop 异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>热重载/启动对账（补丁 Apply 里调，一次性）：Mod 起来时页已经在页账里 → 直接补订。
    /// 否则那一页的构造事件早就过去了，得等下一次进页才恢复。</summary>
    public static void ReconcileOnStartup()
    {
        if (_startupReconciled) return;
        _startupReconciled = true;
        try
        {
            var page = GSUIPagePropWatch.FindPage((int)EnPageID.LearnTalent);
            if (page == null) return;
            A11yLog.Info("[LearnTalent] 启动对账：学习天赋页已在页账里，补订其 prop");
            NotifyPageBuilt(page);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[LearnTalent] 启动对账异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>mod 卸载/重载 → 退订、恢复干净。</summary>
    public static void Stop() => Unsubscribe();

    // ── prop 回调 ──────────────────────────────────────────────────────────

    /// <summary>IsShowing 变了：进页 → 念一次；离页 → 退订 + 复位（下次进页重新念）。</summary>
    static void HandleShowingChanged(ChangeReason reason, bool oldValue, bool newValue)
    {
        try
        {
            _showing = newValue;
            if (newValue)
            {
                _recheckCount = 0;   // 这一次进页的兜底对账额度
                TryAnnounce(announce: true, allowRecheck: true);
                return;
            }
            _announced = false;
            _recheckCount = 0;
            Unsubscribe();
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[LearnTalent] IsShowing 回调异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>当前选中法术变了（<c>DSSpellDetail.CurSelectedSpell</c>；官方 handler 已经写完面板）。</summary>
    static void HandleSpellChanged(ChangeReason reason, DSSpell oldValue, DSSpell newValue)
    {
        try { _lastSpellId = newValue?.SpellId?.Value ?? 0; }
        catch { }
        OnDetailPropChanged(reason, "CurSelectedSpell");
    }

    /// <summary>当前选中天赋变了（<c>DSSpellDetail.CurSelectedTalent</c>；变身/rank 天赋条目走这条）。</summary>
    static void HandleTalentChanged(ChangeReason reason, DSTalent oldValue, DSTalent newValue)
        => OnDetailPropChanged(reason, "CurSelectedTalent");

    /// <summary>辅助腿：<c>DSLearnTalent.CurSelectedSpellId</c>（<c>ForceInvoke:true</c>，同格重复进也回调）。</summary>
    static void HandleSpellIdChanged(ChangeReason reason, int oldValue, int newValue)
    {
        _lastSpellId = newValue;
        OnDetailPropChanged(reason, "CurSelectedSpellId");
    }

    /// <summary>选中项变了 → 按老办法读一次详情面板念出来。
    /// <para>⚠ 只挡 <c>UiInit</c>：官方 <c>BindValueToCustom</c> 订完会立刻发一次
    /// <c>UiInit</c> 对账（<c>GSDObject.cs:102</c>），那一下面板还没写文本；而进页时
    /// <c>GenASpellDetail.SetCurSelectedTalent(null)</c> 用 <c>UiClick</c> 发（<c>VISpellDetail.cs:834</c>），
    /// 是<b>合法</b>的"格子变了"，必须念（<c>_announced</c> 会把紧随其后的进页那一次吞掉）。</para>
    /// <para>判 UiInit 用引用比对：<c>ChangeReason</c> 是<b>类</b>不是枚举
    /// （<c>_decomp-b1ui\b1\ChangeReason.cs:5 public class ChangeReason</c>，
    /// <c>:19 public static readonly ChangeReason UiInit</c>），官方那几处对账发的就是这一个静态实例
    /// （<c>GSDObject.cs:102/125</c>、<c>BindDStore.cs:67</c>）。</para>
    /// <para>不在页面上（<c>_showing</c> 为 false）时不开口：那个值不是玩家看着时变的。</para></summary>
    static void OnDetailPropChanged(ChangeReason reason, string source)
    {
        try
        {
            if (ReferenceEquals(reason, ChangeReason.UiInit)) return;
            if (!_showing) return;
            A11yLog.Info($"[LearnTalent] 选中项变化（{source}，spellId={_lastSpellId}）");
            TryAnnounce(announce: true);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[LearnTalent] 选中项回调异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    // ── 订/退订 ────────────────────────────────────────────────────────────

    static bool _subscribed;

    static void Unsubscribe()
    {
        try { if (_showingProp != null) _showingProp.OnValueChanged -= _hShowing; } catch { }
        try { if (_spellProp != null) _spellProp.OnValueChanged -= _hSpell; } catch { }
        try { if (_talentProp != null) _talentProp.OnValueChanged -= _hTalent; } catch { }
        try { if (_talentStoreSpellIdProp != null) _talentStoreSpellIdProp.OnValueChanged -= _hTalentStoreSpellId; } catch { }
        _showingProp = null;
        _spellProp = null;
        _talentProp = null;
        _talentStoreSpellIdProp = null;
        _subscribed = false;
        _eventDriven = false;   // 订没了 → 2 秒兜底那支重新顶上
        _showing = false;
        _recheckCount = 0;
        _page = null;
    }

    /// <summary>详情 store 单例（<c>ShareDStoreRef&lt;DSSpellDetail&gt;</c>，官方建/销毁都过它，
    /// 见 <c>GSE.GSUI\ShareDStoreRef.cs:14-45</c>；页 30 构造时 <c>UILearnTalent.cs:57</c>
    /// 就 <c>new VISpellDetail</c> 把它顶起来了，所以构造后置里拿得到）。</summary>
    static DSSpellDetail? GetSpellDetailStore()
    {
        try { return ShareDStoreRef<DSSpellDetail>.GetRefInstance().GetInstance(); }
        catch { return null; }
    }

    /// <summary>页 30 的 DataStore（<c>UILearnTalent</c> 的私有字段 <c>DataStore : DSLearnTalent</c>，
    /// <c>B1UI.GSUI\UILearnTalent.cs:19</c>；类本身 internal，所以按名字取字段、按公开类型投影）。</summary>
    static GSUIBiProp<int>? ResolveTalentStoreProp(GSUIPage page)
    {
        try
        {
            var ds = page.GetType().GetField("DataStore", _flags)?.GetValue(page);
            if (ds is DSLearnTalent learn) return learn.CurSelectedSpellId;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[LearnTalent] 取 DSLearnTalent.CurSelectedSpellId 失败（辅助腿不挂）: {ex.GetType().Name}: {ex.Message}");
        }
        return null;
    }

    // ── 读文本/播报（判据一个字没改，只是触发点从轮询改成 prop）────────────

    /// <summary>读一次详情面板并播报（<paramref name="announce"/>=false 时只对账"已经念过"这个账）。
    ///
    /// <para>2026-08-11 的教训保留：<b>先取文本、再置 <c>_announced</c></b>——先置位会把
    /// "页面打开瞬间详情还没写"那一句永久吞掉。2026-10-12：原来"空/占位 → 500ms×4 次退避重读"
    /// 的<b>循环</b>改成一次性的 <see cref="ScheduleRecheck"/>：主触发点已经是"官方 handler
    /// 刚写完面板"那一下（<c>VISpellDetail.cs:804-859</c>），正常路径一次都不用等；
    /// 只有进页那一拍面板还没就绪时才补一次 500ms 对账（原来那套兜底的等价物，不再有 4 连拍）。</para>
    /// </summary>
    static void TryAnnounce(bool announce, bool allowRecheck = false)
    {
        if (_announced) return;

        var text = BuildDetailText();
        if (string.IsNullOrEmpty(text) || IsPlaceholder(text))
        {
            if (announce)
                A11yLog.Info("[LearnTalent] 详情面板还没写到可念的内容（占位/空），等下一次选中项变化");
            _announced = true;   // 账照样记下，省得同一拍反复读
            if (allowRecheck && ++_recheckCount < 2) ScheduleRecheck();
            return;
        }

        _announced = true;
        if (!announce) return;

        A11yLog.Info($"[LearnTalent] 详情: {text}");
        OnDetailReady?.Invoke(text);
    }

    /// <summary>一次性兜底对账（500ms 后回游戏线程再读一次；同一次进页最多一次）。
    /// 参照 <c>ChapterAwardAnnouncer</c> 的延时任务写法（<c>Task.Delay</c> +
    /// <c>FThreading.RunOnGameThread</c>），不是轮询。</summary>
    static void ScheduleRecheck()
    {
        System.Threading.Tasks.Task.Run(async () =>
        {
            try
            {
                await System.Threading.Tasks.Task.Delay(500);
                FThreading.RunOnGameThread(() =>
                {
                    try
                    {
                        var page = ResolveLearnTalentPage();
                        if (page == null) return;                 // 已经离开这一页 → 放弃
                        if (!page.IsShowing.Value) return;        // 页已关（IsShowing=false）→ 放弃
                        _announced = false;                       // 复查一次
                        TryAnnounce(announce: true);
                    }
                    catch { }
                });
            }
            catch { }
        });
    }

    static readonly System.Reflection.BindingFlags _flags =
        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic
        | System.Reflection.BindingFlags.Instance;

    /// <summary>要读详情面板的那一页：优先构造钩子给我的实例（<c>_page</c>，最准），
    /// 没拿到时才按老的类名判据从栈顶找（<c>BUI_LearnTalent_C</c>）。</summary>
    static GSUIPage? ResolveLearnTalentPage()
    {
        try
        {
            if (_page != null && _page.PageID == (int)EnPageID.LearnTalent) return _page;
            var top = GSG.UIMgr?.GetStackTopUIPage();
            if (top != null && top.GetType().Name == "BUI_LearnTalent_C") return top;
        }
        catch { }
        return null;
    }

    /// <summary>占位文本特征：UMG 设计器默认占位（标题/引导文本本本本/Text Block/None）。</summary>
    static bool IsPlaceholder(string text)
    {
        return text.Contains("引导文本") || text.Contains("Text Block")
               || text.Contains("None") || text.Trim() == "标题";
    }

    /// <summary>从学习页详情面板组装播报文本</summary>
    static string? BuildDetailText()
    {
        try
        {
            var topPage = ResolveLearnTalentPage();
            if (topPage == null) return null;
            var root = topPage.GetRootBUIWidget();
            if (root == null || !root.IsValidLowLevel()) return null;

            string name = ReadChildText(root, "TxtName") ?? "";
            string type = ReadChildText(root, "TxtSpellType") ?? "";
            string cd = ReadChildText(root, "TxtCd") ?? "";
            string cost = ReadChildText(root, "TxtCost") ?? "";
            // 2026-10-12 顺手修一处死读：这里原来写 "TxtEnergyCost"，控件真名是 "TxtEnergy"
            // （反编译 B1UI.GSUI\VISpellDetail.cs:51 声明、:146 FindChildWidget("TxtEnergy")、
            // :868/:900 写它；全源码搜不到 TxtEnergyCost）→ 这一项原来一直是空的。
            // 同面板的 SpellBuildAnnouncer 用的就是正确名字（见该类文件头第 20-21 行）。
            string energy = ReadChildText(root, "TxtEnergy") ?? "";
            // 描述剥富文本/输入动作 token（棍法描述漏 "B1HeavyAttack" 等英文，2026-08-15）
            string desc = B1WidgetResolvers.CleanRichText(ReadDescText(root)) ?? "";

            var parts = new List<string>();
            if (!string.IsNullOrEmpty(name)) parts.Add(name);
            if (!string.IsNullOrEmpty(type)) parts.Add(type);
            if (!string.IsNullOrEmpty(cd)) parts.Add($"冷却{cd}");
            if (!string.IsNullOrEmpty(cost)) parts.Add($"消耗{cost}");
            if (!string.IsNullOrEmpty(energy)) parts.Add($"神力消耗{energy}");

            var head = string.Join("，", parts);
            if (!string.IsNullOrEmpty(desc))
                return $"{head}。{desc}";
            return string.IsNullOrEmpty(head) ? null : head;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>按名称读取子文本控件内容</summary>
    static string? ReadChildText(UnrealEngine.UMG.UWidget root, string childName)
    {
        try
        {
            var w = WidgetTreeDumper.FindChildByName(root, childName);
            if (w == null || !w.IsValidLowLevel()) return null;
            return ReadTextReflect(w);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>读取详情面板描述（DescCon_Spell 滚动区内的文本）</summary>
    static string? ReadDescText(UnrealEngine.UMG.UWidget root)
    {
        try
        {
            var con = WidgetTreeDumper.FindChildByName(root, "DescCon_Spell");
            if (con == null || !con.IsValidLowLevel()) return null;
            return FindFirstTextRecursive(con, depth: 0, maxDepth: 8);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>递归查找第一个有文本的控件（滚动区内的描述文本）</summary>
    static string? FindFirstTextRecursive(UnrealEngine.UMG.UWidget widget, int depth, int maxDepth)
    {
        if (depth > maxDepth || widget == null || !widget.IsValidLowLevel()) return null;
        try
        {
            var deref = WidgetTreeDumper.Dereference(widget);
            if (deref != widget) return FindFirstTextRecursive(deref!, depth + 1, maxDepth);

            var cn = WkUtils.GetClassName(widget);
            if (cn is "TextBlock" or "GSScaleText" or "GSRichScaleText" or "RichTextBlock"
                or "GSInputRichTextBlock" or "UTextBlock")
            {
                var text = ReadTextReflect(widget);
                if (!string.IsNullOrEmpty(text)) return text;
            }

            if (widget is UnrealEngine.UMG.UPanelWidget panel)
            {
                var cc = panel.GetChildrenCount();
                for (int i = 0; i < cc; i++)
                {
                    var found = FindFirstTextRecursive(panel.GetChildAt(i), depth + 1, maxDepth);
                    if (!string.IsNullOrEmpty(found)) return found;
                }
            }
        }
        catch { }
        return null;
    }

    /// <summary>反射读取文本控件内容</summary>
    static string? ReadTextReflect(UnrealEngine.UMG.UWidget widget)
    {
        try
        {
            var m = widget.GetType().GetMethod("GetText", Type.EmptyTypes);
            var s = m?.Invoke(widget, null)?.ToString();
            if (!string.IsNullOrEmpty(s)) return s;
            var p = widget.GetType().GetProperty("Text");
            s = p?.GetValue(widget)?.ToString();
            if (!string.IsNullOrEmpty(s)) return s;
        }
        catch { }
        return null;
    }
}
