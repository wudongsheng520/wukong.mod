#if !WKA_STABLE
using System.Text;
using System.Threading;
using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.A11yMod;
using WkAccess.BM.Battle;
using WkAccess.BM.Navigation;
using WkAccess.BM.UI;

namespace WkAccess.BM.Diag;

/// <summary>
/// 主线串链录制器（开发工具，2026-10-15；方案见 <c>docs/第一章主线地图网-规划.md</c>）：
/// <c>Ctrl+F4</c> 开菜单选线路 → <c>回车</c> 开跑；<c>Ctrl+Shift+F4</c> 立刻停。
///
/// <para><b>干什么</b>：把当前章节的站点链（第一章＝<c>story.json</c> 的扁平 <c>route</c> 30 站；
/// 第 2~6 章＝<c>lines</c> 里的「主线 / 支线N」）按<b>相邻两站</b>切成段，逐段：
/// ① 跳过「这对相邻站已有内置路线」的段（口径 = <c>_tools/chapter1-chain-audit.js</c>：内置路线端点先找
/// 最近站、两端命中的站相邻即覆盖；详见 <see cref="MarkCovered"/>）
/// → ② 传送到第 i 站（沿用 <c>NavMenu.TryTeleportStation</c> 的<b>传送预加载</b>，用时间换稳定）
/// → ③ 落地后再等 2 秒 → ④ 对第 i+1 站发起<b>游戏自己的导航询问</b>
/// （<c>b1.AIFuncLibForCS.FindPathToLocation</c>，与怪物导航同一个函数）→ ⑤ 判截断 → ⑥ 即时落盘。</para>
///
/// <para><b>为什么不复用 <c>RouteFollower</c> 的寻路</b>：那条路会先撞内置路线、再做接力/续航，
/// 记下来的是"mod 采纳的路线"，不是"游戏对这两个点给的原样答案"。本工具要的正是后者
/// —— 原样问一次、原样落盘，交给人工审批后再决定哪几段固化成内置路线。</para>
///
/// <para><b>落盘</b>：mod 目录 <c>chain-record.jsonl</c>，一行一段（JSONL）。与 <c>Ctrl+E</c> 的
/// <c>route-record.jsonl</c> 分开：不混正常录制、也不会被 <c>Ctrl+Shift+E</c> 清空误删。
/// <b>每段跑完立刻落盘</b>——X&gt;0 区历史上崩过进程，崩了也能靠 <c>seq</c> 从断点续跑。</para>
///
/// <para><b>断点续跑</b>（规划 §4.4.4 拟采用口径）：选定线路后，若文件里已有这条线路的段，
/// 就从「第一条没有记录的段」开始，并播报「从第 N 段开始，前面 M 段已有记录」。</para>
///
/// <para><b>不做取舍</b>（规划 Q6）：没路的、截断的照记，跑完整理成汇总表交人工审批。
/// 本工具**只跑一趟**，不自动接力拼接（Q7：不往 NavMesh 边界点传送，虚空风险最小）。</para>
///
/// <para><b>稳定版</b>（<c>-p:Stable=true</c>）不编译本文件（csproj Compile Remove），玩家包里没有这两个键。</para>
/// </summary>
internal static class MainLineChainRecorder
{
    // ══ 判据常量（都照抄主线同口径，改了这里就等于改了线上行为，别随手动）══
    /// <summary>内置路线端点闸门：平面 50m（<c>RouteFollower.CacheMatchCm</c>）。</summary>
    const float EndpointMatchCm = 5000f;
    /// <summary>内置路线端点闸门：高差 5m（<c>RouteFollower.CacheMatchZCm</c>）。</summary>
    const float EndpointMatchZCm = 500f;
    /// <summary>截断判定：折线末点离目标超过 25m 就算截断（<c>RouteFollower.TruncatedCm</c>）。</summary>
    const float TruncatedCm = 2500f;
    /// <summary>落地判定：平面 200m 以内（<c>TeleportHelper.ArriveThresholdM</c> 同口径）。</summary>
    const float LandedCm = 20000f;
    /// <summary>落地判定前的最小等待：传送预载最少 2s + 前摇 0.8s + 落地核验，满打满算约 4.3s
    /// ——先等够 5s 再去比位置，免得"人本来就站在第 i 站旁边"时把还没搬人的那一瞬判成已落地。</summary>
    const int LandFloorMs = 5000;
    const int LandPollMs = 250;
    /// <summary>落地等待上限：预载最长 8s + 前摇 0.8 + 后摇 1.8 + 核验，30s 已经很宽松。</summary>
    const int LandTimeoutMs = 30000;
    /// <summary>落地之后再等 2 秒才问路（规划 Q13②：落地瞬间人还在下落/翻滚，问出来的路不作数）。</summary>
    const int AfterLandWaitMs = 2000;
    /// <summary>问不出路时原地重问 1 次的间隔（规划 Q13③）。</summary>
    const int QueryRetryWaitMs = 1500;
    /// <summary>等战斗 / 剧情 CG / 加载过去的轮询间隔与上限（规划 §4.4.2 末行）。</summary>
    const int GatePollMs = 1000;
    const int GateMaxWaitMs = 180000;
    /// <summary>等上一句念完的上限（开场白之后开跑前用，免得被"正在前往X"当场掐断）。</summary>
    const int SpeechWaitCapMs = 8000;

    // ══ 菜单态（全部只在游戏线程读写：按键回调走 KeyboardPoller → 游戏线程）══
    static bool _menuOpen;
    static int _chapterId;
    static string _chapterName = "";
    static List<StoryData.StoryLine> _lines = new();
    static int _sel;
    static List<Seg>? _menuSegs;   // 当前选中线路的段表（含跳过标记，菜单播报与开跑共用）

    // ══ 跑批态（后台线程读，游戏线程只在按键那一下写）══
    static volatile bool _running;
    static volatile bool _stop;

    /// <summary>串链菜单此刻开着没有（键位层分发用）。</summary>
    public static bool MenuOpen => _menuOpen;

    /// <summary>菜单开着或正在跑（键位层判"这一下归不归串链"用）。</summary>
    public static bool Busy => _menuOpen || _running;

    static string FilePath => Path.Combine(
        AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName, "chain-record.jsonl");

    static string BundledPathFile => Path.Combine(
        AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName, "bundled-paths.json");

    /// <summary>mod 卸载 / 热重载：本轮的跑批立刻停（旧程序集不该继续传送玩家）。</summary>
    public static void Stop()
    {
        _running = false;
        _stop = true;
        _menuOpen = false;
        _menuSegs = null;
    }

    // ══════════════ 键位层入口（全部在游戏线程调用）══════════════

    /// <summary>Ctrl+F4：菜单开着 → 关菜单；正在跑 → 只提醒；否则开菜单（先报当前章节与线路表）。
    /// <para>2026-11-29：裸 <c>F4</c> 让给性能录制，这一对整体挪到 <c>Ctrl+F4</c> / <c>Ctrl+Shift+F4</c>
    /// （用户同日定「用 f4 吧」；两个都是调试版专有键，稳定包不含）。</para></summary>
    public static void OnHotkey()
    {
        try
        {
            if (_menuOpen) { CloseMenu(speak: "已关闭串链菜单"); return; }
            if (_running) { Speak("串链正在跑，按 Ctrl 加 Shift 加 F4 停止"); return; }
            OpenMenu();
        }
        catch (Exception ex) { A11yLog.Error($"[主线串链] Ctrl+F4 处理异常: {ex.Message}"); }
    }

    /// <summary>Ctrl+Shift+F4：立刻停当轮（已落盘的段保留）。</summary>
    public static void RequestStop()
    {
        try
        {
            if (!_running)
            {
                A11yLog.Info("[主线串链] Ctrl+Shift+F4：此刻没在跑");
                Speak("串链没在跑");
                return;
            }
            _stop = true;
            A11yLog.Warning("[主线串链] Ctrl+Shift+F4：收到停止请求（当轮停下，已落盘的段保留）");
            Speak("正在停止串链");
        }
        catch (Exception ex) { A11yLog.Error($"[主线串链] Ctrl+Shift+F4 处理异常: {ex.Message}"); }
    }

    /// <summary>↑：菜单上一条线路（菜单没开时返回 false，让给别的门）。</summary>
    public static bool HandleUp()
    {
        if (!_menuOpen || _lines.Count == 0) return false;
        _sel = (_sel - 1 + _lines.Count) % _lines.Count;
        RefreshMenuSegs();
        SpeakCurrentLine();
        return true;
    }

    /// <summary>↓：菜单下一条线路。</summary>
    public static bool HandleDown()
    {
        if (!_menuOpen || _lines.Count == 0) return false;
        _sel = (_sel + 1) % _lines.Count;
        RefreshMenuSegs();
        SpeakCurrentLine();
        return true;
    }

    /// <summary>回车：菜单开着就地开跑（返回 true = 这一下被吃掉了，世界里不锁目标）。
    /// 必须排在 <c>KeyBindings.OnEnterOrClearReview</c> 的"世界里锁定目标"那一支<b>之前</b>。</summary>
    public static bool HandleEnter()
    {
        if (!_menuOpen) return false;
        if (_lines.Count == 0 || _sel < 0 || _sel >= _lines.Count) return true;
        StartRun();
        return true;
    }

    /// <summary>退格：菜单开着 = 取消（返回 true 吃掉这一下，不再当"返回上一层"用）。</summary>
    public static bool HandleBackspace()
    {
        if (!_menuOpen) return false;
        CloseMenu(speak: "已取消");
        return true;
    }

    /// <summary>ESC：直接关掉这个门（返回 true = 这一下归串链菜单）。</summary>
    public static bool HandleEscape()
    {
        if (!_menuOpen) return false;
        CloseMenu(speak: "已关闭串链菜单");
        return true;
    }

    // ══════════════ 菜单 ══════════════

    static void OpenMenu()
    {
        // 别的门（设置菜单 / 复查门 / 剧情站点菜单 / 传送确认框）开着时不开：一片键盘上几扇门同时抢 ↑↓，
        // 用户会不知道在跟谁说话（与 F2/F3 的互斥口径一致）。
        if (ReviewMode.IsOpen || SettingsMenu.IsOpen || NavMenu.CurrentMode != NavMenu.Mode.Idle)
        {
            A11yLog.Info("[主线串链] Ctrl+F4 忽略：mod 的另一扇门正开着");
            return;
        }
        // 呼出闸与 F2/F3 同一份判据（只在战斗主界面能开）：主菜单/背包/土地庙/大地图那类一律不开。
        if (!MenuGate.CanOpenInBattle(out string why))
        {
            A11yLog.Info($"[主线串链] Ctrl+F4 忽略：{why}");
            return;
        }

        StoryData.TryLoad();
        AreasData.TryLoad();
        int chapter = StoryData.GetCurrentChapter();
        var ch = StoryData.GetChapter(chapter);
        if (ch == null)
        {
            A11yLog.Warning($"[主线串链] 认不出当前章节（判定值={chapter}）");
            Speak("认不出当前章节，跑不了串链");
            return;
        }
        var lines = StoryData.GetLines(ch);
        if (lines.Count == 0)
        {
            A11yLog.Warning($"[主线串链] 第{chapter}章 {ch.Name} 没有站点");
            Speak($"第{chapter}章{ch.Name}没有站点");
            return;
        }

        _chapterId = chapter;
        _chapterName = ch.Name;
        _lines = lines;
        _sel = 0;
        _menuOpen = true;
        RefreshMenuSegs();

        A11yLog.Info($"[主线串链] 菜单打开：第{chapter}章 {ch.Name} 共{lines.Count}条线路");
        var first = _lines[0];
        Speak($"检测到第{chapter}章{ch.Name}，共{lines.Count}条线路，1、{first.Name}，共{first.Route.Count}站"
              + SkipSuffix());
    }

    /// <summary>菜单关掉（不写任何记录、不动跑批）。</summary>
    static void CloseMenu(string speak)
    {
        _menuOpen = false;
        _menuSegs = null;
        A11yLog.Info("[主线串链] 菜单关闭");
        if (!string.IsNullOrEmpty(speak)) Speak(speak);
    }

    /// <summary>重算当前线路的段表（含跳过标记）——菜单播报"待录几段"与开跑共用同一份。</summary>
    static void RefreshMenuSegs()
    {
        try
        {
            _menuSegs = BuildSegments(_lines[_sel].Route, CurrentMapSeg(), PlayerPos());
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[主线串链] 段表计算失败: {ex.Message}");
            _menuSegs = null;
        }
    }

    /// <summary>当前线路的播报：「2、主线，共49站，待录46段（跳过3段）」。</summary>
    static void SpeakCurrentLine()
    {
        if (_sel < 0 || _sel >= _lines.Count) return;
        var line = _lines[_sel];
        Speak($"{_sel + 1}、{line.Name}，共{line.Route.Count}站" + SkipSuffix());
    }

    /// <summary>",待录N段（跳过M段）"。</summary>
    static string SkipSuffix()
    {
        var segs = _menuSegs;
        if (segs == null || segs.Count == 0) return "";
        int skip = 0;
        foreach (var s in segs) if (s.Skip) skip++;
        return $"，待录{segs.Count - skip}段，跳过{skip}段";
    }

    // ══════════════ 跑批 ══════════════

    /// <summary>回车确认：把当前线路交给后台跑批线程（游戏线程只做"交接"这一下）。</summary>
    static void StartRun()
    {
        var line = _lines[_sel];
        var stations = new List<StoryData.StoryStation>(line.Route);
        var segs = _menuSegs ?? BuildSegments(stations, CurrentMapSeg(), PlayerPos());

        _menuOpen = false;
        _menuSegs = null;
        if (_running)
        {
            A11yLog.Warning("[主线串链] 已经有一轮在跑，忽略这次开跑");
            Speak("串链已经在跑了");
            return;
        }
        _running = true;
        _stop = false;

        int chapterId = _chapterId;
        string chapterName = _chapterName;
        string lineName = line.Name;
        string mapSeg = CurrentMapSeg();
        A11yLog.Warning($"[主线串链] 开跑：第{chapterId}章 {chapterName} / {lineName}，共{segs.Count}段 → {FilePath}");
        System.Threading.Tasks.Task.Run(() => RunLoop(chapterId, chapterName, lineName, segs, mapSeg));
    }

    /// <summary>跑批主循环（后台线程；所有 UE 接口都经 <see cref="FThreading.RunOnGameThread"/>）。</summary>
    static void RunLoop(int chapterId, string chapterName, string lineName, List<Seg> segs, string mapSeg)
    {
        int ok = 0, trunc = 0, noPath = 0, tpFail = 0, resFail = 0, skipped = 0, wrote = 0;
        try
        {
            // 断点续跑：从"第一条既没被跳过、也还没有记录"的段开始。
            // 跳过标记的那些段永远不会有记录，必须一起跳过——不然第 10 段（跳过）会让起点停在第 10 段，
            // 接着把已经有记录的第 11 段再录一遍（重复行）。
            var done = LoadDoneSeqs(chapterId, lineName);
            int start = 0;
            while (start < segs.Count && (segs[start].Skip || done.Contains(segs[start].Seq))) start++;

            int skipTotal = 0;
            foreach (var s in segs) if (s.Skip) skipTotal++;

            if (start >= segs.Count)
            {
                Speak($"这条线路没有待录的段了，已有记录{done.Count}段，跳过{skipTotal}段");
                A11yLog.Warning($"[主线串链] 没有待录的段（已有记录{done.Count}段 / 跳过{skipTotal}段），直接收工");
                return;
            }
            if (start > 0)
                A11yLog.Warning($"[主线串链] 断点续跑：从第{start + 1}段开始（前面{start}段已有记录）");

            Speak($"开始跑主线串链，第{chapterId}章{chapterName}，{lineName}，共{segs.Count}段，"
                  + $"跳过{skipTotal}段，待录{segs.Count - skipTotal}段"
                  + (start > 0 ? $"，从第{start + 1}段开始，前面{start}段已有记录" : "，从第1段开始"));
            WaitSpeechIdle(SpeechWaitCapMs);

            for (int k = start; k < segs.Count; k++)
            {
                if (_stop) break;
                var seg = segs[k];
                if (seg.Skip)
                {
                    skipped++;
                    A11yLog.Info($"[主线串链] 第{seg.Seq}段跳过（{seg.SkipWhy}）：{seg.From.Name} → {seg.To.Name}");
                    continue;
                }
                var result = RunSegment(seg, chapterId, lineName, out int wroteOne);
                wrote += wroteOne;
                switch (result)
                {
                    case "ok": ok++; break;
                    case "truncated": trunc++; break;
                    case "no-path": noPath++; break;
                    case "teleport-fail": tpFail++; break;
                    case "resolve-fail": resFail++; break;
                    case "stopped": break;   // Ctrl+Shift+F4 打断：不计入任何一档（这一段的记录本来就没写）
                    default: resFail++; break;
                }
            }

            string summary = _stop
                ? $"串链已停止。本次成功{ok}段，截断{trunc}段，没路{noPath}段，传不过去{tpFail}段，解析不到{resFail}段"
                : $"串链跑完。成功{ok}段，截断{trunc}段，没路{noPath}段，传不过去{tpFail}段，解析不到{resFail}段";
            A11yLog.Warning($"[主线串链] {summary}（跳过{skipped}段，本次写盘{wrote}行）→ {FilePath}");
            WriteSummaryLine(chapterId, lineName, summary, ok, trunc, noPath, tpFail, resFail, skipped, wrote);
            Speak(summary);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[主线串链] 跑批异常: {ex.GetType().Name}: {ex.Message}");
            Speak("串链出错，已停");
        }
        finally
        {
            _running = false;
            _stop = false;
        }
    }

    /// <summary>跑一段（第 i 站 → 第 i+1 站）。返回结果枚举值；<paramref name="wrote"/> = 写了几行（0/1）。</summary>
    static string RunSegment(Seg seg, int chapterId, string lineName, out int wrote)
    {
        wrote = 0;
        var from = seg.From;
        var to = seg.To;

        // 上一条播报可能还在念——等它念完再开始传送（传送那边是打断式播报，会把结果句掐掉）
        WaitSpeechIdle(3000);
        if (_stop) return "stopped";

        // ── ① 解析起点站（四层兜底，与菜单锁定同一段代码）──
        var rf = Resolve(from);
        if (rf == null)
        {
            A11yLog.Warning($"[主线串链] 第{seg.Seq}段：起点站解析不到坐标 {from.Name}");
            Speak($"第{seg.Seq}段，{from.Name}解析不到坐标，跳过");
            WriteRecord(seg, chapterId, lineName, "resolve-fail", "起点站解析不到", null, "", null, "", null, "", 0, 0);
            wrote = 1;
            return "resolve-fail";
        }

        // ── ② 传送到第 i 站（复用 NavMenu 那套：TeleportHelper + TeleportPreloader 预载）──
        bool tp = false;
        FThreading.RunOnGameThread(() =>
        {
            try { tp = NavMenu.TryTeleportStation(from); }
            catch (Exception ex) { A11yLog.Warning($"[主线串链] 传送调用异常: {ex.Message}"); }
        });
        if (!tp)
        {
            A11yLog.Warning($"[主线串链] 第{seg.Seq}段：传不到起点站 {from.Name}（跨图/解析不到）");
            Speak($"第{seg.Seq}段，{from.Name}传不过去，跳过");
            WriteRecord(seg, chapterId, lineName, "teleport-fail", "传不到起点站（跨图/解析不到）",
                        rf.Pos, SrcOf(from, rf), null, "", null, "", 0, 0);
            wrote = 1;
            return "teleport-fail";
        }

        // ── ③ 等落地稳定（预载 2~8 秒 + 搬人 + 核验），落地后再等 2 秒 ──
        if (!WaitLanding(rf.Pos))
        {
            A11yLog.Warning($"[主线串链] 第{seg.Seq}段：传送落地超时（{LandTimeoutMs / 1000}s）{from.Name}");
            Speak($"第{seg.Seq}段，落不了地，跳过");
            WriteRecord(seg, chapterId, lineName, "teleport-fail", "传送落地超时", rf.Pos, SrcOf(from, rf),
                        null, "", null, "", 0, 0);
            wrote = 1;
            return "teleport-fail";
        }
        if (!SleepCancelable(AfterLandWaitMs)) return "stopped";

        // ── ④ 解析终点站（此刻人就站在起点站，最近点/活体都更准）──
        var rt = Resolve(to);
        if (rt == null)
        {
            A11yLog.Warning($"[主线串链] 第{seg.Seq}段：终点站解析不到坐标 {to.Name}");
            Speak($"第{seg.Seq}段，{to.Name}解析不到坐标，跳过");
            WriteRecord(seg, chapterId, lineName, "resolve-fail", "终点站解析不到",
                        rf.Pos, SrcOf(from, rf), null, "", null, "", 0, 0);
            wrote = 1;
            return "resolve-fail";
        }

        // ── ⑤ 等战斗 / 剧情 CG / 加载过去，再问路（问不出路原地重问 1 次）──
        WaitGates();
        var origin = PlayerPos();
        if (origin == null)
        {
            A11yLog.Warning($"[主线串链] 第{seg.Seq}段：读不到玩家坐标");
            Speak($"第{seg.Seq}段，读不到玩家坐标，跳过");
            WriteRecord(seg, chapterId, lineName, "resolve-fail", "读不到玩家坐标",
                        rf.Pos, SrcOf(from, rf), rt.Pos, SrcOf(to, rt), null, "", 0, 0);
            wrote = 1;
            return "resolve-fail";
        }

        List<FVector>? path = null;
        string mode = "";
        for (int attempt = 1; attempt <= 2 && path == null; attempt++)
        {
            if (_stop) return "stopped";
            path = QueryPath(origin.Value, rt.Pos, out mode);
            if (path == null && attempt == 1)
            {
                A11yLog.Info($"[主线串链] 第{seg.Seq}段：第一次没问出路，原地重问 1 次");
                if (!SleepCancelable(QueryRetryWaitMs)) return "stopped";
                WaitGates();
                origin = PlayerPos() ?? origin;
            }
        }

        double gapM = Dist2D(rf.Pos, rt.Pos) / 100.0;

        // ── ⑥ 没路：记一行 + 播报 + 继续下一段（Q13④）──
        if (path == null)
        {
            A11yLog.Warning($"[主线串链] 第{seg.Seq}段没路：{from.Name} → {to.Name}（平面{gapM:F0}m）");
            Speak($"第{seg.Seq}段，{from.Name}到{to.Name}，没路");
            WriteRecord(seg, chapterId, lineName, "no-path", "两次问路都没路径",
                        rf.Pos, SrcOf(from, rf), rt.Pos, SrcOf(to, rt), null, mode, gapM, 0);
            wrote = 1;
            return "no-path";
        }

        // ── ⑦ 判截断（折线末点离目标 > 25m）→ 落盘 ──
        var last = path[path.Count - 1];
        double endToGoalM = Dist2D(last, rt.Pos) / 100.0;
        bool truncated = endToGoalM * 100.0 > TruncatedCm;
        double lenM = LenM(path);
        string result = truncated ? "truncated" : "ok";
        A11yLog.Warning($"[主线串链] 第{seg.Seq}段{(truncated ? "截断" : "成功")}：{from.Name} → {to.Name}"
                        + $"｜平面{gapM:F0}m 折线{lenM:F0}m 点{path.Count} 终点距目标{endToGoalM:F0}m 模式{mode}");
        if (truncated)
            Speak($"第{seg.Seq}段，{from.Name}到{to.Name}，截断，终点距目标{(int)System.Math.Round(endToGoalM)}米");
        else
            Speak($"第{seg.Seq}段，{from.Name}到{to.Name}，成功，全长{(int)System.Math.Round(lenM)}米");

        WriteRecord(seg, chapterId, lineName, result, truncated ? $"终点距目标{endToGoalM:F0}米" : "",
                    rf.Pos, SrcOf(from, rf), rt.Pos, SrcOf(to, rt), path, mode, gapM, endToGoalM);
        wrote = 1;
        return result;
    }

    // ══════════════ 段表与跳过判定 ══════════════

    /// <summary>链上一段。</summary>
    class Seg
    {
        public int Seq;                              // 1 起（= 链上第几段，也是断点续跑的键）
        public StoryData.StoryStation From = new();
        public StoryData.StoryStation To = new();
        public bool Skip;                            // 这对相邻站已有内置路线 → 不传送不问路
        public string SkipWhy = "";
    }

    /// <summary>把站链切成"相邻两站"的段，并标出已有内置路线的那些（判定用站点登记坐标，与审计脚本同口径）。
    /// 任一站没有静态坐标 → 判不了覆盖，按"待录"处理（宁可多录一段，也不能漏录）。</summary>
    static List<Seg> BuildSegments(List<StoryData.StoryStation> stations, string mapSeg, FVector? playerPos)
    {
        var segs = new List<Seg>();
        var coords = new List<FVector?>(stations.Count);
        for (int i = 0; i < stations.Count; i++) coords.Add(StaticPos(stations[i], playerPos));
        for (int i = 0; i + 1 < stations.Count; i++)
            segs.Add(new Seg { Seq = i + 1, From = stations[i], To = stations[i + 1] });

        MarkCovered(segs, coords, mapSeg);

        for (int i = 0; i < segs.Count; i++)
            if (!segs[i].Skip && (!coords[i].HasValue || !coords[i + 1].HasValue))
                A11yLog.Info($"[主线串链] 第{segs[i].Seq}段（{segs[i].From.Name} → {segs[i].To.Name}）"
                             + "站点缺静态坐标，覆盖判不了，按待录处理");
        return segs;
    }

    /// <summary>把「该相邻站对已有内置路线」的段标出来。
    ///
    /// <para><b>口径 = <c>_tools/chapter1-chain-audit.js</c>（也就是规划 Q4 那张表）</b>：
    /// 内置路线的<b>每个端点先找"最近的站"</b>（平面 ≤50m 且高差 ≤5m，按平面距离取最小），
    /// 两端命中的站<b>相邻</b>才算覆盖这一段。</para>
    ///
    /// <para><b>为什么不用"拿站点去撞路线端点"那个更直觉的写法</b>：黑风山隐藏关
    /// （<c>HFS01_Old_GYCY_YKX</c>，第 23/24/25 站）与主图<b>坐标空间重叠</b>，那样写会让
    /// #24 旧观音禅院-正殿 / #25 金池长老假命中主图观音禅院那条「条6」，把该录的 24→25 段
    /// 误判成"已有路线"跳掉（2026-10-15 离线模拟实测到过）。先取"最近站"就自然把重叠的那一处排除
    /// ——真站的端点距离永远更近（条6 两端落在 #11/#10 只有 0~2m）。</para>
    ///
    /// <para><b>方向</b>：端点命中的方向与链同向 = 覆盖；反向还要看 <c>oneway</c>
    /// （与 <c>RouteFollower.TryCacheRoute</c> 同款闸门：单向路线「一路往下跳」那种反向不算可用）。
    /// <b>跨站路线不算覆盖</b>（区间跨过 1 段以上，如条1 白雾泽↔广谋跨过第 19 站）——规划 Q4 定的：
    /// 只跳"相邻站对本身已有路线"的那 3 段。</para></summary>
    static void MarkCovered(List<Seg> segs, List<FVector?> coords, string mapSeg)
    {
        foreach (var e in Paths())
        {
            if (!string.IsNullOrEmpty(mapSeg) && MapSeg(e.Map) != mapSeg) continue;
            if (e.Points.Count < 2 && e.Relays.Count < 2) continue;
            int a = NearestStation(coords, e.From);
            int b = NearestStation(coords, e.To);
            if (a < 0 || b < 0 || a == b) continue;
            int lo = System.Math.Min(a, b);
            int hi = System.Math.Max(a, b);
            if (hi - lo != 1) continue;   // 跨站路线：不算覆盖（Q4）
            string who = $"「{Head(e.Note)}」";
            if (a < b)
            {
                if (!segs[lo].Skip) { segs[lo].Skip = true; segs[lo].SkipWhy = $"相邻已有内置路线（链上同向 {who}）"; }
            }
            else if (!e.OneWay)
            {
                if (!segs[lo].Skip) { segs[lo].Skip = true; segs[lo].SkipWhy = $"相邻已有内置路线（反向可用 {who}）"; }
            }
            else
            {
                A11yLog.Info($"[主线串链] 单向内置路线 {who} 在链上是反向（第{lo + 1}段），反向爬不了，这一段照录");
            }
        }
    }

    /// <summary>离这个点最近的站下标（平面 ≤50m 且高差 ≤5m，按平面距离取最小；没有命中返回 -1）。
    /// 与审计脚本的 <c>nearStation()</c> 逐字同口径。</summary>
    static int NearestStation(List<FVector?> coords, FVector p)
    {
        int best = -1;
        double bestD = double.MaxValue;
        for (int i = 0; i < coords.Count; i++)
        {
            var c = coords[i];
            if (!c.HasValue) continue;
            double d = Dist2D(c.Value, p);
            if (d > EndpointMatchCm) continue;
            if (System.Math.Abs(c.Value.Z - p.Z) > EndpointMatchZCm) continue;
            if (d < bestD) { bestD = d; best = i; }
        }
        return best;
    }

    /// <summary>站点登记坐标（只吃"静态"那几层，与 <c>_tools/chapter1-chain-audit.js</c> 同源）：
    /// story.json 自带 x/y/z → areas.json 分类点 → areas.json 任意点。
    /// <b>不含活体、不含 game-coords 原生坐标库</b>——覆盖判定的目的只是"这段要不要录"，
    /// 判不出来就当待录（多录无害，漏录有害）。</summary>
    static FVector? StaticPos(StoryData.StoryStation st, FVector? playerPos)
    {
        if (st.Pos.HasValue) return st.Pos.Value;
        try
        {
            AreasData.TryLoad();
            float px = playerPos?.X ?? 0f, py = playerPos?.Y ?? 0f, pz = playerPos?.Z ?? 0f;
            var cats = st.Kind switch
            {
                "shrine" => new[] { "teleport" },
                "boss" => new[] { "boss", "toumu" },
                "npc" => new[] { "renwu" },
                "interact" => new[] { "zhixian" },
                _ => null,
            };
            var p = cats != null ? AreasData.FindNearestPointByName(st.Name, cats, px, py, pz) : null;
            if (p == null) p = AreasData.FindNearestPointByName(st.Name, null, px, py, pz);
            if (p == null)
            {
                foreach (var alt in st.AlsoAt)
                {
                    if (string.IsNullOrEmpty(alt)) continue;
                    p = AreasData.FindNearestPointByName(alt, null, px, py, pz);
                    if (p != null) break;
                }
            }
            if (p == null) return null;
            var pos = new FVector(p.X, p.Y, p.Z);
            // 同名点跨章兜底（"打坐点""土地庙"这类名字每章都有）：取最近的那个之后再做一次粗筛，
            // 离玩家 50 公里以上的当成别的图，宁可不判覆盖。
            if (playerPos.HasValue && Dist2D(pos, playerPos.Value) > 5_000_000f)
            {
                A11yLog.Info($"[主线串链] {st.Name} 静态坐标离玩家过远（{Dist2D(pos, playerPos.Value) / 100f:F0}m），"
                             + "判为别的图，不参与覆盖判定");
                return null;
            }
            return pos;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[主线串链] {st.Name} 静态坐标解析失败: {ex.Message}");
            return null;
        }
    }

    // ══════════════ 内置路线文件（只读，自己解析，不动 RouteFollower 的私有表）══════════════

    class PathEntry
    {
        public string Map = "";
        public string Note = "";
        public FVector From, To;
        public List<FVector> Points = new();
        public List<FVector> Relays = new();
        public bool OneWay;
    }

    static List<PathEntry>? _paths;

    static List<PathEntry> Paths()
    {
        if (_paths != null) return _paths;
        _paths = ParsePaths();
        return _paths;
    }

    /// <summary>解析 bundled-paths.json（结构照抄 <c>RouteFollower.ParsePathFile</c>，含 relays / oneway）。</summary>
    static List<PathEntry> ParsePaths()
    {
        var result = new List<PathEntry>();
        try
        {
            if (!File.Exists(BundledPathFile))
            {
                A11yLog.Warning($"[主线串链] bundled-paths.json 不存在: {BundledPathFile}");
                return result;
            }
            var text = File.ReadAllText(BundledPathFile, Encoding.UTF8);
            var arr = new AreasData.JsonParser(text).ParseArray();
            foreach (var obj in arr)
            {
                if (obj is not Dictionary<string, object> od) continue;
                var e = new PathEntry();
                foreach (var kv in od)
                {
                    switch (kv.Key)
                    {
                        case "map": e.Map = kv.Value as string ?? ""; break;
                        case "note": e.Note = kv.Value as string ?? ""; break;
                        case "oneway": e.OneWay = kv.Value is bool ow && ow; break;
                        case "from": if (Vec(kv.Value) is FVector f) e.From = f; break;
                        case "to": if (Vec(kv.Value) is FVector t) e.To = t; break;
                        case "points": e.Points = VecList(kv.Value); break;
                        case "relays": e.Relays = VecList(kv.Value); break;
                    }
                }
                if (e.Map.Length > 0 && (e.Points.Count >= 3 || e.Relays.Count >= 2)) result.Add(e);
            }
            A11yLog.Info($"[主线串链] 内置路线读取: {result.Count} 条");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[主线串链] bundled-paths.json 解析失败: {ex.Message}");
        }
        return result;
    }

    static FVector? Vec(object v)
    {
        if (v is not Dictionary<string, object> od) return null;
        double x = 0, y = 0, z = 0;
        foreach (var kv in od)
        {
            switch (kv.Key)
            {
                case "x": x = Num(kv.Value); break;
                case "y": y = Num(kv.Value); break;
                case "z": z = Num(kv.Value); break;
            }
        }
        return new FVector((float)x, (float)y, (float)z);
    }

    static List<FVector> VecList(object v)
    {
        var list = new List<FVector>();
        if (v is not List<object> arr) return list;
        foreach (var item in arr)
            if (Vec(item) is FVector p) list.Add(p);
        return list;
    }

    static double Num(object v)
    {
        if (v is long l) return l;
        if (v is double d) return d;
        if (v is int i) return i;
        return 0;
    }

    /// <summary>关卡包名的短代号（"/Game/00Main/Maps/HFS01/HFS01_PersistentLevel" → "HFS01"）。</summary>
    static string MapSeg(string map)
    {
        if (string.IsNullOrEmpty(map)) return "";
        const string token = "/Maps/";
        int i = map.IndexOf(token, StringComparison.OrdinalIgnoreCase);
        if (i < 0) return map;
        i += token.Length;
        int j = map.IndexOf('/', i);
        return j > i ? map.Substring(i, j - i) : map.Substring(i);
    }

    static string CurrentMapSeg() => MapSeg(GameState.CurrentMapName);

    // ══════════════ 站点点：解析 / 寻路 / 位置（全部经游戏线程）══════════════

    /// <summary>解析站点（四层兜底，与菜单锁定同一段代码）；解析不到返回 null。</summary>
    static StoryData.StationResolve? Resolve(StoryData.StoryStation st)
    {
        StoryData.StationResolve? res = null;
        FThreading.RunOnGameThread(() =>
        {
            try
            {
                var p = WkUtils.GetControlledPawn();
                if (p == null || p.IsDestroyed) return;
                var pp = p.GetActorLocation();
                res = StoryData.ResolveStation(st, pp.X, pp.Y, pp.Z);
            }
            catch (Exception ex) { A11yLog.Warning($"[主线串链] 解析站点异常（{st.Name}）: {ex.Message}"); }
        });
        return res;
    }

    /// <summary>玩家当前位置（读不到返回 null）。</summary>
    static FVector? PlayerPos()
    {
        FVector? pos = null;
        FThreading.RunOnGameThread(() =>
        {
            try
            {
                var p = WkUtils.GetControlledPawn();
                if (p != null && !p.IsDestroyed) pos = p.GetActorLocation();
            }
            catch { }
        });
        return pos;
    }

    /// <summary>问路（游戏自己的导航函数，与怪物导航同一个）：返回路径点，null = 无路径。
    /// 与 <c>RouteFollower.ComputePathOnly</c> 同款调用，但**不碰内置路线、不接力、不备援**
    /// —— 要的就是"游戏对这两个点给的原样答案"。</summary>
    static List<FVector>? QueryPath(FVector origin, FVector goal, out string mode)
    {
        List<FVector>? result = null;
        string m = "";
        FThreading.RunOnGameThread(() =>
        {
            try
            {
                var player = WkUtils.GetControlledPawn();
                if (player == null || player.IsDestroyed) return;
                var pts = b1.AIFuncLibForCS.FindPathToLocation(
                    player, new FVector(origin.X, origin.Y, origin.Z), new FVector(goal.X, goal.Y, goal.Z));
                if (pts != null && pts.Count >= 2)
                {
                    var copy = new List<FVector>(pts.Count);
                    foreach (var p in pts) copy.Add(p);
                    result = copy;
                    m = "NavMesh";
                }
                else
                {
                    A11yLog.Info("[主线串链] NavMesh 未返回路径（跨区域/网格未加载/目标不在网格上）");
                }
            }
            catch (Exception ex) { A11yLog.Warning($"[主线串链] 寻路异常: {ex.Message}"); }
        });
        mode = m;
        return result;
    }

    /// <summary>等落地：先等够 <see cref="LandFloorMs"/>（预载+搬人最早也就 4s 出头），
    /// 再等"人真的到了目标 200m 以内"；超时返回 false。</summary>
    static bool WaitLanding(FVector target)
    {
        long t0 = Environment.TickCount;
        while (!_stop)
        {
            long el = unchecked(Environment.TickCount - t0);
            if (el >= LandFloorMs)
            {
                var p = PlayerPos();
                if (p.HasValue && Dist2D(p.Value, target) <= LandedCm) return true;
            }
            if (el >= LandTimeoutMs) return false;
            Sleep(LandPollMs);
        }
        return false;
    }

    /// <summary>遇战斗 / 剧情 CG / 加载中：等它过去再继续（规划 §4.4.2 末行；不硬问）。</summary>
    static void WaitGates()
    {
        long t0 = Environment.TickCount;
        bool spoke = false;
        while (!_stop)
        {
            bool blocked = !GameState.IsInGame || CgSpeaker.IsInCg || CombatGate.IsActive;
            if (!blocked) return;
            long el = unchecked(Environment.TickCount - t0);
            if (el >= GateMaxWaitMs)
            {
                A11yLog.Warning($"[主线串链] 等战斗/剧情/加载超过 {GateMaxWaitMs / 1000}s，照问不误");
                return;
            }
            if (!spoke && el >= 5000)
            {
                spoke = true;
                A11yLog.Info("[主线串链] 战斗/剧情/加载中，等着");
                Speak("战斗或剧情中，等一下再问路");
            }
            Sleep(GatePollMs);
        }
    }

    /// <summary>睡一会儿（可被 Ctrl+Shift+F4 打断）；返回 false = 收到停止请求。</summary>
    static bool SleepCancelable(int ms)
    {
        long t0 = Environment.TickCount;
        while (!_stop && unchecked(Environment.TickCount - t0) < ms) Sleep(100);
        return !_stop;
    }

    static void Sleep(int ms)
    {
        try { Thread.Sleep(ms); } catch { }
    }

    /// <summary>等上一句念完（NVDA 的 IsSpeaking 恒 false，走"按字数估时"那条：IsLikelySpeaking）。</summary>
    static void WaitSpeechIdle(int capMs)
    {
        long t0 = Environment.TickCount;
        while (!_stop && A11yTolk.IsLikelySpeaking && unchecked(Environment.TickCount - t0) < capMs)
            Sleep(150);
    }

    // ══════════════ 落盘 ══════════════

    /// <summary>写一行段记录（JSONL）。每段跑完立刻写——X&gt;0 区历史上崩过进程，靠它续跑。</summary>
    static void WriteRecord(Seg seg, int chapterId, string lineName, string result, string note,
                            FVector? fromPos, string fromSrc, FVector? toPos, string toSrc,
                            List<FVector>? path, string mode, double gapM, double endToGoalM)
    {
        try
        {
            var sb = new StringBuilder(256 + (path?.Count ?? 0) * 48);
            sb.Append("{\"seq\":").Append(seg.Seq)
              .Append(",\"time\":\"").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")).Append('"')
              .Append(",\"chapter\":").Append(chapterId)
              .Append(",\"line\":\"").Append(Esc(lineName)).Append('"')
              .Append(",\"map\":\"").Append(Esc(GameState.CurrentMapName)).Append('"')
              .Append(",\"fromName\":\"").Append(Esc(seg.From.Name)).Append('"')
              .Append(",\"fromPos\":").Append(VecJson(fromPos))
              .Append(",\"fromSrc\":\"").Append(Esc(fromSrc)).Append('"')
              .Append(",\"fromReg\":").Append(VecJson(seg.From.Pos))
              .Append(",\"toName\":\"").Append(Esc(seg.To.Name)).Append('"')
              .Append(",\"toPos\":").Append(VecJson(toPos))
              .Append(",\"toSrc\":\"").Append(Esc(toSrc)).Append('"')
              .Append(",\"toReg\":").Append(VecJson(seg.To.Pos))
              .Append(",\"gapM\":").Append(F(gapM))
              .Append(",\"result\":\"").Append(Esc(result)).Append('"')
              .Append(",\"mode\":\"").Append(Esc(mode)).Append('"')
              .Append(",\"lenM\":").Append(F(path != null ? LenM(path) : 0))
              .Append(",\"endToGoalM\":").Append(F(endToGoalM))
              .Append(",\"note\":\"").Append(Esc(note)).Append('"')
              .Append(",\"points\":[");
            if (path != null)
            {
                for (int i = 0; i < path.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append(VecJson(path[i]));
                }
            }
            sb.Append("]}");
            sb.Append('\n');
            File.AppendAllText(FilePath, sb.ToString(), new UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[主线串链] 写盘失败: {ex.Message}");
        }
    }

    /// <summary>本轮收尾的汇总行（带 <c>"e":"summary"</c> 标记、没有 seq，续跑扫描会忽略它）。</summary>
    static void WriteSummaryLine(int chapterId, string lineName, string summary,
                                 int ok, int trunc, int noPath, int tpFail, int resFail, int skipped, int wrote)
    {
        try
        {
            var sb = new StringBuilder(256);
            sb.Append("{\"e\":\"summary\",\"time\":\"").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")).Append('"')
              .Append(",\"chapter\":").Append(chapterId)
              .Append(",\"line\":\"").Append(Esc(lineName)).Append('"')
              .Append(",\"map\":\"").Append(Esc(GameState.CurrentMapName)).Append('"')
              .Append(",\"ok\":").Append(ok)
              .Append(",\"truncated\":").Append(trunc)
              .Append(",\"noPath\":").Append(noPath)
              .Append(",\"teleportFail\":").Append(tpFail)
              .Append(",\"resolveFail\":").Append(resFail)
              .Append(",\"skipped\":").Append(skipped)
              .Append(",\"wrote\":").Append(wrote)
              .Append(",\"text\":\"").Append(Esc(summary)).Append('"')
              .Append("}\n");
            File.AppendAllText(FilePath, sb.ToString(), new UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[主线串链] 写汇总行失败: {ex.Message}");
        }
    }

    /// <summary>已录段号（断点续跑用）：只认 chapter + line 都对得上的那些行。</summary>
    static HashSet<int> LoadDoneSeqs(int chapterId, string lineName)
    {
        var set = new HashSet<int>();
        try
        {
            if (!File.Exists(FilePath)) return set;
            foreach (var raw in File.ReadAllLines(FilePath, Encoding.UTF8))
            {
                var line = raw.Trim();
                if (line.Length == 0) continue;
                if ((int)ExtractNum(line, "\"chapter\":") != chapterId) continue;
                if (ExtractStr(line, "\"line\":") != lineName) continue;
                int seq = (int)ExtractNum(line, "\"seq\":");
                if (seq > 0) set.Add(seq);
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[主线串链] 读断点失败（当没有记录）: {ex.Message}");
        }
        return set;
    }

    /// <summary>取 <c>"key":123</c> 里的整数（0 = 没有/解析不出来）。</summary>
    static double ExtractNum(string line, string key)
    {
        int i = line.IndexOf(key, StringComparison.Ordinal);
        if (i < 0) return 0;
        i += key.Length;
        int j = i;
        while (j < line.Length && (char.IsDigit(line[j]) || line[j] == '-' || line[j] == '.')) j++;
        if (j <= i) return 0;
        return double.TryParse(line.Substring(i, j - i), System.Globalization.NumberStyles.Float,
                               System.Globalization.CultureInfo.InvariantCulture, out double v) ? v : 0;
    }

    /// <summary>取 <c>"key":"文本"</c> 里的文本（不处理转义——只用来比线路名）。</summary>
    static string ExtractStr(string line, string key)
    {
        int i = line.IndexOf(key, StringComparison.Ordinal);
        if (i < 0) return "";
        i += key.Length;
        if (i >= line.Length || line[i] != '"') return "";
        i++;
        int j = line.IndexOf('"', i);
        return j > i ? line.Substring(i, j - i) : "";
    }

    // ══════════════ 小工具 ══════════════

    /// <summary>坐标来源层（供汇总表对账）：活体 / 静态兜底（可能不准）/ 站点自带坐标 / 静态坐标。</summary>
    static string SrcOf(StoryData.StoryStation st, StoryData.StationResolve res)
    {
        if (res.Actor != null) return "活体";
        if (res.CoordsFallback) return "静态兜底";
        if (st.Pos.HasValue) return "站点自带坐标";
        return "静态坐标";
    }

    static string VecJson(FVector? p)
        => p.HasValue ? "{\"x\":" + F(p.Value.X) + ",\"y\":" + F(p.Value.Y) + ",\"z\":" + F(p.Value.Z) + "}" : "null";

    // 注意：不能写裸 CultureInfo —— B1UI.GSUI 里也有同名类型（全局 using），必须全限定
    static string F(double v) => v.ToString("F1", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>折线全长（米，一位小数）。</summary>
    static double LenM(List<FVector> pts)
    {
        double total = 0;
        for (int i = 1; i < pts.Count; i++)
        {
            double dx = pts[i].X - pts[i - 1].X, dy = pts[i].Y - pts[i - 1].Y, dz = pts[i].Z - pts[i - 1].Z;
            total += System.Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }
        return total / 100.0;
    }

    /// <summary>平面距离（cm）。</summary>
    static double Dist2D(FVector a, FVector b)
    {
        double dx = a.X - b.X, dy = a.Y - b.Y;
        return System.Math.Sqrt(dx * dx + dy * dy);
    }

    /// <summary>日志/播报里用的短说明（note 太长：截到 18 个字）。</summary>
    static string Head(string note)
    {
        if (string.IsNullOrEmpty(note)) return "无备注";
        int colon = note.IndexOf('：');
        string head = colon > 0 ? note.Substring(0, colon) : note;
        return head.Length > 18 ? head.Substring(0, 18) : head;
    }

    /// <summary>播报（打断式：按键反馈要跟手，与 TeleportHelper 同口径）。</summary>
    static void Speak(string text)
    {
        try { A11yTolk.Speak(text, interrupt: true); }
        catch (Exception ex) { A11yLog.Warning($"[主线串链] 播报异常: {ex.Message}"); }
    }

    static string Esc(string s) =>
        string.IsNullOrEmpty(s) ? "" : s.Replace("\\", "\\\\").Replace("\"", "\\\"");
}
#endif
