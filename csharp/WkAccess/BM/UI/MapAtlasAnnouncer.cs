using System.Threading;
using WkAccess.A11y;

namespace WkAccess.BM.UI;

/// <summary>
/// 行旅图（大地图，<c>EnPageID.Map</c> = 87）的「切到哪张图」播报（2026-12-02 用户需求）。
///
/// <para><b>用户原话</b>：「还有就是切换到哪一张地图，这个也要适配一下，但播报不用太冗长」。
/// 两个待定项用户当天拍板：①切图时<b>名字变了念名字、名字没变念「第2张，共3张」</b>；
/// ②<b>打开地图的那一下也念一句当前图名</b>；③没解锁的图在播报后面补一句<b>「未解锁」</b>。</para>
///
/// <para><b>用户实测的操作口径（2026-12-02，比 Wiki 准）</b>：手柄 LB/RB＝在章节地图之间换
/// （第一回/第二回那种）；手柄 LT/RT＝同一章里换小地图；键盘 A/D＝换章节地图，
/// <c>W</c>/<c>S</c>、<c>Z</c>/<c>C</c>、↑/↓＝同一章里换小地图。</para>
///
/// <para><b>名字从哪来（反编译 <c>B1UI_GSE.Script.dll</c> 的 IL 实锤）</b>：
/// <c>UIMap.OnUIPageConstructImpl</c> 里按名字建了两个文本控件
/// （<c>ldstr "TxtNameList" / "TxtNameArea"</c> → <c>GSUIView.FindChildWidget</c> → <c>UTextBlock</c>）：
/// <list type="bullet">
/// <item><c>TxtNameList</c> ← <c>MapAtlasConfigDesc.AtlasName</c>，写点在
/// <c>OnChangeSubActiveTab</c>（<c>GameDBRuntime.GetMapAtlasConfigDesc(tab.Id).AtlasName</c>
/// → <c>GSLocalization.ToFText</c> → <c>UTextBlock.SetText</c>）——<b>图集名</b>，即"哪一张地图"。
/// 实测屏幕上就是「盘丝岭 / 小西天 / 黄风岭 / 黑风山 / 花果山 / 隐 · 梅山 / 隐 · 旧观音禅院」这一串。</item>
/// <item><c>TxtNameArea</c> ← <c>FUStRebirthAreaDesc.Name</c>，写点在 <c>OnChangeSelectedAreaId</c>——
/// <b>光标所在区域名</b>，跟着光标走，不能当"切到哪张图"的答案，只当名字读不到时的兜底。</item>
/// </list>
/// 图幅本身没有名字（<c>MapSpriteConfigDesc</c> 只有 <c>Id/MapAtlasId/ChapterId/Scale/Offset</c>，
/// 运行期导出 <c>map-names-dump.txt</c> 也确认了），所以小地图的名字由 <see cref="MapSheetNames"/>
/// 从<b>区域表</b>反推（取这张图幅里出现最多的庙区名：401→兰喜村、405→黄花观、406→隐·紫云山……）。
/// 念的时候拼成「图集名，小地图名」（不带 · 的空格已抹平、两者相同时只念一个）：
/// 屏幕上本来就只有图集名那一个大标题，小地图名是补充信息，拼起来正是"我在哪一章的哪一块"。
/// 拼出来跟上次一样（盘丝洞 402/403/404 三张同属盘丝洞）才退回张数：
/// <c>DSMap.MapSpriteIdx</c>（0 基，<c>SetMapSpriteIdx</c> 里 <c>Clamp(idx, 0, MapSpriteList.Count-1)</c> 实锤）
/// ＋ <c>MapSpriteCount</c>（= <c>MapSpriteList.Count</c>）。</para>
///
/// <para><b>「未解锁」判据</b>：<c>UIMap.GetWorkingMapUnlock()</c>（反编译实锤
/// ＝ <c>GetChapterMapUnlock(当前图幅所属章节)</c> ＝ 背包里有这一章的行旅图道具），
/// <b>也正是游戏画"未解锁"那块面板的开关</b>（<c>ChangeWorkingMapSpriteTrue</c> 第一句按它分支：
/// 假 → 显示 <c>NoneMapRoot</c>）。</para>
///
/// <para><b>事件源（零轮询）</b>：换图那一下游戏本来就走
/// <c>OnChangeMapSpriteIdx</c> / <c>OnChangeWorkingMapSprite</c>（图幅变）与
/// <c>OnChangeSubActiveTab</c>（图集名变），开图那一拍走 <c>DoUIAsTopingImpl</c>。
/// 钩子都在 <c>A11yMod\Patches\UIMap.cs</c>，本类自己不建任何周期任务。</para>
///
/// <para><b>为什么"页面开着没"不能用 <c>OnHideStart</c> 判（2026-12-02 首测踩的坑）</b>：
/// 实机日志里每按一次切图键，游戏都会先调一遍 <c>OnHideStart</c>（切图动画期间把地图藏起来），
/// 于是"隐藏＝关图"这个假设把每一次切图都当成"页面已经关了"直接吞掉——首测只有开图那一句响。
/// 现在改成<b>认页面实例</b>：<c>DoUIAsTopingImpl</c> 记下"这一张地图页实例已经开过口"，
/// 之后只有<b>同一个实例</b>发来的变化才算切图（页面构造期的数据驱动发生在 toping 之前，
/// 实例还对不上 → 天然被挡掉）；关图/重开由新实例接手掌管。</para>
///
/// <para><b>为什么等 <see cref="SettleMs"/> 毫秒</b>：一次切图会连发 3～4 个回调，且动画要半秒
/// （日志实测 <c>OnHideStart</c> 到 <c>SwitchMapSprite→True</c> 约 0.5 s）。当场读会读到过渡值
/// （实测读到 <c>序=0/4 → 0/1</c> 这类中间态），先念一句再念一句。所以回调只"记一笔 + 重挂一支
/// 一次性延时"，到点读最终值再跟上次比：名字变了念名字＞张数变了念「第x张，共y张」＞都没变就闭嘴。
/// 连按几下只念最后一下（每次都重置同一支延时），不排队念一串。</para>
///
/// <para><b>与守卫的关系</b>：同一批改动里 <c>EnvironmentScanSpeaker.BlockingPages</c> 加了
/// <c>EnPageID.Map</c>（地图页开着时 mod 的扫怪/扫建筑/朝向引导整段静默，键盘手柄一起；
/// 用户 2026-12-02 实机确认这一半生效）。本类不走那个闸——它只念图名，不碰世界扫描。</para>
/// </summary>
internal static class MapAtlasAnnouncer
{
    /// <summary>换图之后等多久再念（毫秒）。日志实测一次切图的回调与动画前后能拉开约 0.5 秒，
    /// 取 300 ms：既过了过渡态，又不至于让语音明显滞后于按键。</summary>
    const int SettleMs = 300;

    /// <summary>开图播报的去重窗口（毫秒）：同一拍里 <c>DoUIAsTopingImpl</c> 可能来两次
    /// （页面重新置顶），一秒内不重复念图名。</summary>
    const int OpenDedupMs = 1000;

    /// <summary>一次性延时（不是周期表；页面没开时根本不挂）。</summary>
    static System.Threading.Timer? _settle;

    /// <summary>已经"开过口"的地图页实例——只有它发来的变化才算切图（见类注释那条踩坑记录）。</summary>
    static GSUIPage? _openPage;

    /// <summary>开图播报的时刻（<see cref="OpenDedupMs"/> 用）。0 = 还没念过。</summary>
    static long _announcedAtMs;

    /// <summary>上次念过的图集名 / 图幅序号（0 基，-1=不知道）／图幅 id ／这一张解锁没。</summary>
    static string _lastName = "";
    static int _lastIdx = -1;
    static int _lastSprite = -1;
    static bool _lastLocked;

    // ── 入口（都由 UIMap 的补丁转发，游戏线程）────────────────────────

    /// <summary>地图页回到台上（开图那一拍）→ 念一句当前图名。</summary>
    public static void NotifyShown(GSUIPage page)
    {
        try
        {
            _openPage = page;

            long now = Environment.TickCount;
            bool tooSoon = _announcedAtMs != 0 && unchecked(now - _announcedAtMs) < OpenDedupMs;

            var state = Read(page);
            _lastName = state.Name;
            _lastIdx = state.Idx;
            _lastSprite = state.Sprite;
            _lastLocked = state.Locked;
            if (tooSoon) return;     // 同一拍重复置顶：基线更新了，但不重复念

            _announcedAtMs = now;
            if (state.Name.Length == 0)
            {
                // 名字读不到但这一张确实没解锁：至少说清"为什么地图是空的"
                if (state.Locked) Speak("地图未解锁");
                else A11yLog.Info("[行旅图] 开图：图集名读不到（TxtNameList/TxtNameArea 都空），本次不念");
                return;
            }
            Speak(state.Name, state.Locked);
        }
        catch (Exception ex) { A11yLog.Warning($"[行旅图] 开图播报异常（不影响游戏）: {ex.Message}"); }
    }

    /// <summary>换图幅 / 换图集（含换章节）：只记一笔并重挂一次性延时，到点再决定念什么。</summary>
    public static void NotifyMaybeChanged(GSUIPage page)
    {
        try
        {
            // 页面构造期的数据驱动发生在 toping 之前：那时实例还没"开口"，一律不当事
            if (!ReferenceEquals(page, _openPage)) return;
            _openPage = page;
            if (_settle == null)
                _settle = new System.Threading.Timer(_ =>
                {
                    try { FThreading.RunOnGameThread(Settle); } catch { }
                }, null, SettleMs, System.Threading.Timeout.Infinite);
            else
                _settle.Change(SettleMs, System.Threading.Timeout.Infinite);
        }
        catch (Exception ex) { A11yLog.Warning($"[行旅图] 换图攒稿异常（不影响游戏）: {ex.Message}"); }
    }

    /// <summary>热重载/卸载：把待跑的延时放掉（旧程序集不许再开口）。</summary>
    public static void Stop()
    {
        try { _settle?.Dispose(); } catch { }
        _settle = null;
        _openPage = null;
        _announcedAtMs = 0;
        _lastName = "";
        _lastIdx = -1;
        _lastSprite = -1;
        _lastLocked = false;
    }

    // ── 延时到点：读当前值 → 跟上一次念过的比 → 决定念什么 ────────────────

    /// <summary>一次性延时到点（游戏线程）。</summary>
    static void Settle()
    {
        try
        {
            var page = _openPage;
            if (page == null) return;

            var state = Read(page);
            if (DiagOn) DiagLog("Settle", page, state);

            if (state.Name.Length == 0)
            {
                if (state.Locked && !_lastLocked)
                {
                    Speak("地图未解锁");
                    _lastLocked = true;
                }
                return;
            }

            if (state.Name != _lastName)
            {
                Speak(state.Name, state.Locked);
            }
            else if (state.Sprite != _lastSprite && state.Count > 1 && state.Idx >= 0)
            {
                Speak($"第{state.Idx + 1}张，共{state.Count}张", state.Locked);
            }
            else
            {
                A11yLog.Info($"[行旅图] 换图结算：名字没变、图幅 id 也没变"
                             + $"（{state.Name} 第{state.Idx + 1}/{state.Count} 张 图={state.Sprite}"
                             + $"{(state.Locked ? "，未解锁" : "")}）→ 不念");
            }

            // 不管念没念，基线一律更新成"此刻这一张"：下一次比较才是对的
            _lastName = state.Name;
            _lastIdx = state.Idx;
            _lastSprite = state.Sprite;
            _lastLocked = state.Locked;
        }
        catch (Exception ex) { A11yLog.Warning($"[行旅图] 换图播报异常（不影响游戏）: {ex.Message}"); }
    }

    // ── 诊断（2026-12-02 排查用，定案后关掉）─────────────────────────

    /// <summary>诊断开关：2026-12-02 排查"切图不播报／名字从哪来"时打开，当天定案后关闭。
    /// 要再查一次就改成 true（日志里每次回调一行 <c>[行旅图·诊断]</c>）。
    /// 故意不用 <c>const</c>：常量会让编译器把诊断语句判成"无法访问的代码"（CS0162）。</summary>
    static readonly bool DiagOn = false;

    /// <summary>诊断一行：哪个回调跑了 + 此刻读到的名字/区域/序号/张数/解锁 + 两个图号。</summary>
    public static void Diag(string tag, GSUIPage page) => DiagLog(tag, page, Read(page));

    static void DiagLog(string tag, GSUIPage page, PageState s)
    {
        try
        {
            var ds = ReflectCache.FieldValue(page, "DataStore");
            var widget = ReflectCache.FieldValue(page, "MapWidgetDStore");
            string list = "?";
            try
            {
                if (ReflectCache.FieldValue(ds, "MapSpriteList") is List<int> l)
                    list = string.Join(",", l);
            }
            catch { }
            A11yLog.Info($"[行旅图·诊断] {tag}：名字=[{s.Name}] 图集名=[{s.Atlas}] 小图名=[{s.Sheet}]"
                         + $" 区域=[{ReadText(page, "TxtNameArea")}]"
                         + $" 序={s.Idx}/{s.Count} 图={s.Sprite} 列表=[{list}] 解锁={!s.Locked}"
                         + $" 图集=[{AtlasNameOf(s.Sprite)}] 显示图={ReadBiInt(widget, "MapSpriteId")}"
                         + $" 索引值={ReadBiInt(ds, "MapSpriteIdx")}");
        }
        catch (Exception ex) { A11yLog.Warning($"[行旅图·诊断] {tag} 读值异常: {ex.Message}"); }
    }

    /// <summary>图幅 id → 它所属图集的英文/原始名（<c>GameDBRuntime.GetMapSpriteConfigDesc(id).MapAtlasId</c>
    /// → <c>GetMapAtlasConfigDesc(atlasId).AtlasName</c>）。只用于诊断：看清"小地图"到底换了图集还是只换了图幅。</summary>
    static string AtlasNameOf(int spriteId)
    {
        try
        {
            if (spriteId < 0) return "";
            var spriteDesc = GameDBRuntime.GetMapSpriteConfigDesc(spriteId);
            if (spriteDesc == null) return "";
            var atlasDesc = GameDBRuntime.GetMapAtlasConfigDesc(spriteDesc.MapAtlasId);
            return atlasDesc?.AtlasName ?? "";
        }
        catch { return ""; }
    }

    // ── 读值 ───────────────────────────────────────────────────────

    /// <summary>一行要念的东西：拼好的名字（图集名＋小地图名）＋ 图幅在列表里的序号/总数 ＋
    /// 图幅 id ＋ 解锁没。另留 <see cref="Atlas"/> / <see cref="Sheet"/> 两个原料给诊断看。</summary>
    readonly struct PageState
    {
        public readonly string Name;
        public readonly string Atlas;
        public readonly string Sheet;
        public readonly int Idx;
        public readonly int Count;
        public readonly int Sprite;
        public readonly bool Locked;
        public PageState(string name, string atlas, string sheet, int idx, int count, int sprite, bool locked)
        {
            Name = name; Atlas = atlas; Sheet = sheet;
            Idx = idx; Count = count; Sprite = sprite; Locked = locked;
        }
    }

    static PageState Read(GSUIPage page)
    {
        var atlas = ReadText(page, "TxtNameList");
        if (atlas.Length == 0) atlas = ReadText(page, "TxtNameArea");

        var ds = ReflectCache.FieldValue(page, "DataStore");
        int sprite = ReadBiInt(ds, "WorkingMapSprite");
        var sheet = MapSheetNames.For(sprite);

        // 序号与总数从 MapSpriteList 自己算：实机日志证明游戏切小地图时 MapSpriteIdx 一直停在 0
        // （切图走的是 TrySetMapSpriteId → 按 id 找下标，映射到 0 基下标后才写 MapSpriteIdx，
        //  但观测到的值始终是 0），而 MapSpriteList 里一定有当前这张图（TrySetMapSpriteId 就是在它里面找的）。
        int idx = -1, count = -1;
        try
        {
            if (ReflectCache.FieldValue(ds, "MapSpriteList") is List<int> list && list.Count > 0)
            {
                count = list.Count;
                idx = list.IndexOf(sprite);
            }
        }
        catch { }
        if (count <= 0) count = ReadBiInt(ds, "MapSpriteCount");
        if (idx < 0) idx = ReadBiInt(ds, "MapSpriteIdx");

        return new PageState(Compose(atlas, sheet), atlas, sheet, idx, count, sprite, !ReadWorkingMapUnlock(page));
    }

    /// <summary>「图集名，小地图名」：两个相同只念一个，缺哪个念另一个。
    /// <b>隐·开头的（隐藏地图）只念它自己</b>——数据里「隐 · 紫云山」这张图幅挂在图集 4003「盘丝岭」下，
    /// 拼成"盘丝岭，隐·紫云山"听着像自相矛盾，而玩家/屏幕上认的就是「隐·紫云山」这个名字。
    /// 顺手把名字里「 · 」两侧的空格抹平（数据写的是"隐 · 紫云山"，念出来不该带停顿的空隙）。</summary>
    static string Compose(string atlas, string sheet)
    {
        atlas = Tidy(atlas);
        sheet = Tidy(sheet);
        if (sheet.Length == 0) return atlas;
        if (atlas.Length == 0) return sheet;
        if (sheet == atlas) return atlas;
        if (sheet.StartsWith("隐·", StringComparison.Ordinal)) return sheet;
        return atlas + "，" + sheet;
    }

    static string Tidy(string s)
    {
        if (s.Length == 0) return s;
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\s*·\s*", "·");
        return s.Trim();
    }

    /// <summary>当前这一张解锁没（<c>UIMap.GetWorkingMapUnlock()</c>）。
    /// <b>读不到一律当"已解锁"</b>：宁可不加那句话，也不能对着能看的地图说"未解锁"。</summary>
    static bool ReadWorkingMapUnlock(GSUIPage page)
    {
        try
        {
            var m = ReflectCache.Method(page.GetType(), "GetWorkingMapUnlock");
            if (m == null) return true;
            return m.Invoke(page, null) is bool b && b;
        }
        catch { return true; }
    }

    /// <summary>读页面上的文本控件（<c>TxtNameList</c>/<c>TxtNameArea</c> 都是 <c>UTextBlock</c>，反编译实锤）。</summary>
    static string ReadText(object page, string fieldName)
    {
        try
        {
            if (ReflectCache.FieldValue(page, fieldName) is not UTextBlock tb) return "";
            return tb.GetText()?.ToString()?.Trim() ?? "";
        }
        catch { return ""; }
    }

    /// <summary>读 <c>GSUIBiProp&lt;int&gt;</c> 的值（<see cref="ReflectCache.BiPropValue"/> 已封好 Value/MValue 两条路）。</summary>
    static int ReadBiInt(object? ds, string fieldName)
    {
        try { return ReflectCache.BiPropValue(ReflectCache.FieldValue(ds, fieldName)) is int v ? v : -1; }
        catch { return -1; }
    }

    /// <summary>念一句：<paramref name="locked"/> = 这一张还没解锁 → 后面补一句「未解锁」。</summary>
    static void Speak(string core, bool locked = false)
    {
        string text = locked ? core + "，未解锁" : core;
        A11yLog.Info($"[行旅图] 播报：{text}");
        A11yTolk.Speak(text, interrupt: true);
    }
}
