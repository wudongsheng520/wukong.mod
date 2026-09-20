using System.Diagnostics;
using System.Reflection;
using System.Text;
using b1.Plugins.AkAudio;
using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.BM.Battle;
using WkAccess.BM.Navigation;
using WkAccess.BM.UI;

namespace WkAccess.BM.Diag;

/// <summary>
/// 战斗捕获内容侧（Ctrl+W 开关在 <see cref="CaptureLog"/>，2026-09-21 用户需求）。
/// 开关期间把"打怪/打 Boss 前后的一切"写进 <c>WkAccess-capture.log</c>：
///
/// ① 游戏音效（<b>本次排查的核心</b>）：挂钩游戏 UI 音效唯一入口 <c>B1UI.Script.GSUI.Util.GSUIAudioUtil</c>
///    的 6 个方法，记下 Wwise 事件名 + 调用方类.方法；再兜一层底层 <c>UAkGameplayStatics</c> 的
///    PostEvent/PostEventAtLocation/PostEventOnDummyObj（连事件资产名一起记）——掉落/拾取那类音效
///    在 C# UI 层没有调用点（UIMDropMain 里一条音频代码都没有），只挂 UI 入口会漏。
///    这样"那一声神秘音效"到底叫什么、谁放的，一抓就知道。
/// ② 教学引导：挂 <c>DSGuide.DoAUpdateNodeGuideState / DoAUpdateGroupGuideState</c>，拿节点 ID，
///    再用 <c>GameDBRuntime.GetGuideNodeDesc</c> 把标题/正文取出来（页 ID=65 那个"读不到文本"的
///    普通引导页，内容从这条链路能拿到——UI 控件树读不到不等于数据拿不到）。
/// ③ 掉落：挂 <c>DSDropMain.DoASetDropItem / DoASetDropTalentPoint / DoASetSpecialTips / DoASetDropMeditionID</c>，
///    直接读掉落数据结构（哪个物品 ID、多少个），不依赖控件文本。
/// ④ 击杀：<c>Evt_BGW_BeKilled</c> 的**全部**单位（含小怪——正常玩法里小怪静默不播报），
///    名字/ResID/血条类型/距离/是否环境生物。
/// ⑤ 快照：捕获期间每 2 秒一张"玩家状态 + 场上敌人清单"；进/脱战各补一张。
/// ⑥ 界面：捕获期间每个页面激活都记一行；已打开的"热页"（引导/掉落/奖励/提示）每秒做一次
///    全字段 + 控件树文本转储，连"晚绑定"（激活 6 秒后才填数据）也一起抓。
///
/// 所有入口第一行都是 <c>if (!CaptureLog.Enabled) return;</c>——不开捕获时开销为零。
/// </summary>
public static class CaptureProbe
{
    const int SNAP_MS = 2000;          // 快照间隔
    const int PAGE_DUMP_MS = 1000;     // 热页转储间隔
    const int SOUND_DEDUP_MS = 120;    // 同一个音效事件的去抖（同一帧可能重复发）
    const int MAX_ENEMY_LOGGED = 24;   // 一次快照最多列几个敌人
    const int MAX_FIELDS_PER_OBJ = 60; // 单个对象最多转储几个字段

    static int _lastSnapMs;
    static int _lastPageDumpMs;
    static string _lastSound = "";
    static int _lastSoundMs;
    static readonly Dictionary<string, int> _dumpRound = new();

    // ───────────────────────────── 开关 ─────────────────────────────

    /// <summary>Ctrl+W：开/关捕获（开时写一段环境头，关时写一段收尾）。</summary>
    public static void Toggle()
    {
        try
        {
            if (CaptureLog.Enabled)
            {
                WriteEnv("关闭前");
                CaptureLog.Stop("用户关闭");
                A11yLog.Warning("[Capture] ⚪ 捕获已关闭（Ctrl+W）");
                A11yTolk.Speak("捕获关闭", interrupt: true);
                return;
            }

            if (!CaptureLog.Start())
            {
                A11yTolk.Speak("捕获开启失败", interrupt: true);
                return;
            }
            _dumpRound.Clear();
            _lastSound = "";
            CaptureLog.Log("捕获", $"开启：mod={ModVersion} 文件={CaptureLog.FilePath}");
            WriteEnv("开启时");
            A11yLog.Warning($"[Capture] 🔴 捕获已开启（Ctrl+W 关闭）：{CaptureLog.FilePath}");
            A11yTolk.Speak("捕获开启", interrupt: true);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[Capture] 开关异常: {ex.Message}");
        }
    }

    /// <summary>热重载/卸载时兜底关掉（防文件句柄泄漏）。</summary>
    public static void Stop()
    {
        try
        {
            if (CaptureLog.Enabled) CaptureLog.Stop("mod 卸载");
            else CaptureLog.Flush();
        }
        catch { }
    }

    /// <summary>游戏线程每秒的捕获节拍（SceneMonitor.OnTick 调；未开启直接返回）。</summary>
    public static void OnTick()
    {
        try
        {
            if (!CaptureLog.Enabled) return;
            int now = Environment.TickCount;
            if (now - _lastSnapMs >= SNAP_MS) { _lastSnapMs = now; Snapshot(); }
            if (now - _lastPageDumpMs >= PAGE_DUMP_MS) { _lastPageDumpMs = now; DumpHotPages(); }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[Capture] OnTick 异常: {ex.Message}");
        }
    }

    // ───────────────────────────── 埋点：战斗 / 击杀 / 界面 ─────────────────────────────

    /// <summary>战斗闸门进出（CombatGate.SetActive 调）。</summary>
    public static void LogCombat(bool active, string kind)
    {
        if (!CaptureLog.Enabled) return;
        try
        {
            CaptureLog.Log("战斗", active ? $"⚔️ 进入战斗（{kind}）" : "🕊️ 战斗结束");
            if (active) Snapshot();
        }
        catch { }
    }

    /// <summary>被击杀事件（DefeatSpeaker.OnBeKilled 调，**所有单位**——正常玩法只播 Boss/头目）。</summary>
    public static void LogKill(AActor victim, AActor killer)
    {
        if (!CaptureLog.Enabled) return;
        try
        {
            int resId = (victim as BGUCharacterCS)?.GetResID() ?? 0;
            var bar = BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(victim);
            string name = Safe(() => EnvironmentScanner.ResolveUnitName(victim, out _), "?");
            string kname = killer == null || killer.IsDestroyed ? "?" : Safe(() => EnvironmentScanner.ResolveUnitName(killer, out _), "?");
            double dist = Dist(WkUtils.GetControlledPawn()?.GetActorLocation(), victim.GetActorLocation());
            CaptureLog.Log("击杀",
                $"被击杀={name} res={resId} 血条={bar?.BarType} 交战={bar?.IsInBattle} 环境生物={EnemyTracker.IsAmbientPrey(resId)} 距玩家={dist:F0}m 击杀者={kname} 经验={Xp()}");
        }
        catch (Exception ex) { CaptureLog.Log("击杀", $"记录异常: {ex.Message}"); }
    }

    /// <summary>页面激活/关闭（SceneMonitor.OnEvtUIActived 调，捕获时记全部页面）。</summary>
    public static void LogPage(int pageId, bool active)
    {
        if (!CaptureLog.Enabled) return;
        try { CaptureLog.Log("页面", $"{(active ? "激活" : "关闭")} {(EnPageID)pageId}(ID={pageId})"); }
        catch { }
    }

    // ───────────────────────────── 埋点：音效 / 教学 / 掉落（补丁回调） ─────────────────────────────

    /// <summary>游戏音效：记事件名 + 调用方。<paramref name="source"/> 区分"UI 音效入口"和"底层 Wwise 静态入口"。</summary>
    public static void LogSound(string? eventName, string source = "UI")
    {
        if (!CaptureLog.Enabled || string.IsNullOrEmpty(eventName)) return;
        try
        {
            int now = Environment.TickCount;
            if (eventName == _lastSound && now - _lastSoundMs < SOUND_DEDUP_MS) { _lastSoundMs = now; return; }
            _lastSound = eventName!;
            _lastSoundMs = now;
            CaptureLog.Log("音效", $"{source} event={eventName} 经验={Xp()} 调用方={Caller()}");
        }
        catch { }
    }

    /// <summary>教学引导节点状态更新（DSGuide 补丁回调）：节点 ID + 从官方表取的标题/正文。</summary>
    public static void LogGuideNode(int guideId, bool finish)
    {
        if (!CaptureLog.Enabled) return;
        try
        {
            var d = guideId > 0 ? GameDBRuntime.GetGuideNodeDesc(guideId) : null;
            if (d == null)
            {
                CaptureLog.Log("教学", $"引导节点={guideId} {(finish ? "完成" : "更新")}（表里查不到描述）");
                return;
            }
            CaptureLog.Log("教学",
                $"引导节点={guideId} {(finish ? "标记完成" : "出现/更新")} 标题={Q(d.GuideTitle)} 正文={Q(d.GuideDesc)} 按键={Q(d.InputAction)} 完成类型={d.FinishType}");
        }
        catch (Exception ex) { CaptureLog.Log("教学", $"节点={guideId} 读取异常: {ex.Message}"); }
    }

    /// <summary>教学引导组状态更新（DSGuide 补丁回调）。</summary>
    public static void LogGuideGroup(int groupId, bool finish)
    {
        if (!CaptureLog.Enabled) return;
        try
        {
            var g = groupId > 0 ? GameDBRuntime.GetGuideGroupDesc(groupId) : null;
            CaptureLog.Log("教学", $"引导组={groupId} {(finish ? "标记完成" : "出现/更新")} 数据={ValueText(g)}");
        }
        catch (Exception ex) { CaptureLog.Log("教学", $"组={groupId} 读取异常: {ex.Message}"); }
    }

    /// <summary>掉落物品（DSDropMain.ASetDropItem 补丁回调）：物品 ID/数量/袋子。</summary>
    public static void LogDropItem(int itemId, int num, string bag)
    {
        if (!CaptureLog.Enabled) return;
        try
        {
            var name = itemId <= 0 ? "?" : (itemId == 1002 ? "灵蕴" : Safe(() => BagItemTracker.ResolveItemName(itemId), "?"));
            CaptureLog.Log("掉落", $"获得 {name}(ID={itemId}) ×{num} 袋子={bag}");
        }
        catch { }
    }

    /// <summary>掉落灵光点（DSDropMain.ASetDropTalentPoint 补丁回调）。</summary>
    public static void LogDropTalentPoint(int num)
    {
        if (!CaptureLog.Enabled) return;
        CaptureLog.Log("掉落", $"获得灵光点 ×{num}（ASetDropTalentPoint）");
    }

    /// <summary>特殊掉落提示（DSDropMain.ASetSpecialTips 补丁回调）。</summary>
    public static void LogDropSpecialTips(int type)
    {
        if (!CaptureLog.Enabled) return;
        CaptureLog.Log("掉落", $"特殊掉落提示类型={type}（ASetSpecialTips）");
    }

    /// <summary>打坐掉落 ID（DSDropMain.ASetDropMeditionID 补丁回调）。</summary>
    public static void LogDropMeditation(int id)
    {
        if (!CaptureLog.Enabled) return;
        CaptureLog.Log("掉落", $"打坐掉落 ID={id}（ASetDropMeditionID）");
    }

    // ───────────────────────────── 快照 ─────────────────────────────

    /// <summary>玩家状态 + 场上敌人清单（2 秒一张，进战/脱战各补一张）。</summary>
    static void Snapshot()
    {
        try
        {
            var player = WkUtils.GetControlledPawn();
            var ploc = player?.GetActorLocation();
            var st = BattleStatusReader.ReadPlayerStatus();
            var pbar = player != null && !player.IsDestroyed ? BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(player) : null;
            CaptureLog.Log("状态",
                $"HP={st?.Hp:F0}/{st?.HpMax:F0} MP={st?.Mp:F0}/{st?.MpMax:F0} 棍势={st?.Stance:F0} " +
                $"等级={Safe(Level, "?")} 经验={Safe(Xp, "?")} 灵光点={Safe(Talent, "?")} " +
                $"战斗闸={CombatGate.IsActive} 玩家交战={pbar?.IsInBattle} Boss战标志={pbar?.PlayerInBossBattle} 位置={Fmt(ploc)}");

            var list = WorldEntityScanner.GetEnemyActors(cached: false);
            var sb = new StringBuilder();
            int shown = 0, total = 0;
            foreach (var a in list)
            {
                if (a == null || a.IsDestroyed) continue;
                total++;
                if (shown >= MAX_ENEMY_LOGGED) continue;
                shown++;
                if (sb.Length > 0) sb.Append(" | ");
                sb.Append(DescribeEnemy(a, ploc));
            }
            CaptureLog.Log("敌人", $"场上 {total} 个（列前 {shown}）：{(sb.Length == 0 ? "无" : sb.ToString())}");
        }
        catch (Exception ex) { CaptureLog.Log("状态", $"快照异常: {ex.Message}"); }
    }

    static string DescribeEnemy(AActor a, FVector? ploc)
    {
        try
        {
            int resId = (a as BGUCharacterCS)?.GetResID() ?? 0;
            var bar = BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(a);
            string name = Safe(() => EnvironmentScanner.ResolveUnitName(a, out _), "?");
            double dist = Dist(ploc, a.GetActorLocation());
            float hp = Safe(() => BGUFunctionLibraryCS.GetAttrValue(a, EBGUAttrFloat.Hp), -1f);
            float hpMax = Safe(() => BGUFunctionLibraryCS.GetAttrValue(a, EBGUAttrFloat.HpMax), -1f);
            bool dead = Safe(() => BGUFunctionLibraryCS.BGUIsUnitDead(a), false);
            return $"{name}(res={resId}) 血条={bar?.BarType} HP={hp:F0}/{hpMax:F0} 交战={WorldEntityScanner.IsUnitInBattle(a, bar)} " +
                   $"死={dead} 环境生物={EnemyTracker.IsAmbientPrey(resId)} Boss标志={bar?.PlayerInBossBattle} 距={dist:F0}m";
        }
        catch { return "?"; }
    }

    /// <summary>环境头（开关那一刻的地图/位置/玩家数值）。</summary>
    static void WriteEnv(string when)
    {
        try
        {
            var p = WkUtils.GetControlledPawn();
            var st = BattleStatusReader.ReadPlayerStatus();
            CaptureLog.Log("环境",
                $"{when}：地图={GameState.CurrentMapName} 关卡号={GameState.CurrentLevelId} 章节={GameState.CurrentChapter} " +
                $"教学序章={GameState.IsTutorialMap} 在游戏={GameState.IsInGame} 位置={Fmt(p?.GetActorLocation())} " +
                $"HP={st?.Hp:F0}/{st?.HpMax:F0} 等级={Safe(Level, "?")} 经验={Safe(Xp, "?")} 灵光点={Safe(Talent, "?")}");
        }
        catch (Exception ex) { CaptureLog.Log("环境", $"{when}：读取异常 {ex.Message}"); }
    }

    // ───────────────────────────── 界面转储 ─────────────────────────────

    /// <summary>把当前显示中的"热页"（引导/掉落/奖励/提示）全字段 + 控件树转储一遍。</summary>
    static void DumpHotPages()
    {
        try
        {
            var mgr = GSG.UIMgr;
            var pages = mgr?.GetAllShowingPage();
            if (pages == null) return;
            foreach (var p in pages)
            {
                if (p == null) continue;
                string tn;
                try { tn = p.GetType().Name; } catch { continue; }
                if (!IsHotPage(tn)) continue;
                int round = _dumpRound.TryGetValue(tn, out var c) ? c + 1 : 1;
                _dumpRound[tn] = round;
                if (round > 40) continue;   // 同一页最多转储 40 次（≈40 秒），防刷爆
                DumpPage(p, tn, round);
            }
        }
        catch { }
    }

    /// <summary>热页判据：名字里带引导/掉落/奖励/提示的页面（页 ID=65 普通引导、16 掉落、42 获得、
    /// 49 掉落动画容器、17 特殊掉落、50 简单提示、40 通用提示、67 弹窗引导等）。</summary>
    static bool IsHotPage(string typeName)
        => typeName.Contains("Guide") || typeName.Contains("Drop") || typeName.Contains("Award")
           || typeName.Contains("Tips") || typeName.Contains("AnimShowBlock");

    static void DumpPage(object page, string typeName, int round)
    {
        try
        {
            CaptureLog.Log("界面", $"───── {typeName} 转储（第 {round} 次） ─────");
            if (page is UUserWidget uw) DumpWidgetTree(uw, "根", 0, 14);
            DumpFields(page, "页", 0);
        }
        catch (Exception ex) { CaptureLog.Log("界面", $"{typeName} 转储异常: {ex.Message}"); }
    }

    /// <summary>递归转储对象字段（只递归一层数据对象 DS*/GSD*；UE 包装类只记类型名）。</summary>
    static void DumpFields(object? obj, string path, int depth)
    {
        if (obj == null || depth > 2) return;
        try
        {
            var t = obj.GetType();
            var ns = t.Namespace ?? "";
            if (ns.StartsWith("UnrealEngine")) return;
            var fields = ReflectCache.InstanceFields(t);
            if (fields == null) return;
            int n = 0;
            foreach (var f in fields)
            {
                if (n++ >= MAX_FIELDS_PER_OBJ) { CaptureLog.Log("界面", $"{path}.…（字段多于 {MAX_FIELDS_PER_OBJ} 个，截断）"); break; }
                object? v;
                try { v = f.GetValue(obj); } catch { continue; }
                CaptureLog.Log("界面", $"{path}.{f.Name} = {ValueText(v)}");
                if (v != null && depth < 2 && !(v is UObject) && !(v is string) && IsDataObject(v.GetType()))
                    DumpFields(v, $"{path}.{f.Name}", depth + 1);
            }
        }
        catch { }
    }

    static bool IsDataObject(Type t)
    {
        var n = t.Name;
        return n.StartsWith("DS") || n.StartsWith("GSD") || n.StartsWith("GenA")
               || (t.Namespace ?? "").StartsWith("B1UI.GSUI");
    }

    static void DumpWidgetTree(UWidget w, string path, int depth, int maxDepth)
    {
        if (w == null || depth > maxDepth) return;
        try
        {
            if (!w.IsValidLowLevel()) return;
            string name = Safe(() => w.GetName(), "?");
            string vis = Safe(() => w.GetVisibility().ToString(), "?");
            var text = ReadWidgetText(w);
            if (!string.IsNullOrEmpty(text))
                CaptureLog.Log("界面", $"控件 {path}/{name}[{w.GetType().Name}/{vis}] = {Q(text!)}");
            else if (depth <= 2 && w is UUserWidget)
                CaptureLog.Log("界面", $"控件 {path}/{name}[{w.GetType().Name}/{vis}]");

            if (w is UUserWidget uw)
            {
                var r = WidgetTreeDumper.GetWidgetTreeRoot(uw);
                if (r != null) DumpWidgetTree(r, $"{path}/{name}", depth + 1, maxDepth);
            }
            else if (w is UPanelWidget panel)
            {
                int cnt = 0;
                try { cnt = panel.GetChildrenCount(); } catch { }
                for (int i = 0; i < cnt && i < 40; i++)
                {
                    UWidget? child = null;
                    try { child = panel.GetChildAt(i); } catch { }
                    if (child != null) DumpWidgetTree(child, $"{path}/{name}", depth + 1, maxDepth);
                }
            }
        }
        catch { }
    }

    /// <summary>控件文本（UTextBlock.GetText / 任意带无参 GetText 的控件，富文本也走这条）。</summary>
    static string? ReadWidgetText(UWidget w)
    {
        try
        {
            if (w is UTextBlock tb) return tb.GetText()?.ToString();
            var m = w.GetType().GetMethod("GetText", Type.EmptyTypes);
            if (m != null && m.ReturnType != typeof(void))
            {
                var s = m.Invoke(w, null)?.ToString();
                if (!string.IsNullOrEmpty(s)) return s;
            }
        }
        catch { }
        return null;
    }

    // ───────────────────────────── 音效挂钩 ─────────────────────────────

    /// <summary>挂捕获补丁（ModMain.Init 在 PatchAll 之后调）。音效入口类是 internal，只能按名字找；
    /// 教学/掉落入口虽然公开，也走同一条"逐个挂、失败只记警告"的路——不让任一入口挂不上而拖垮整个 mod。</summary>
    public static void ApplyPatches(Harmony harmony)
    {
        int audio = PatchAudio(harmony);
        int data = PatchData(harmony);
        A11yLog.Info($"[Capture] ✅ 捕获挂钩完成：音效入口 {audio} 个、教学/掉落数据入口 {data} 个（Ctrl+W 开关）");
    }

    /// <summary>挂游戏 UI 音效入口（GSUIAudioUtil 的 6 个方法：记录 Wwise 事件名 + 调用方）。</summary>
    static int PatchAudio(Harmony harmony)
    {
        try
        {
            var t = AccessTools.TypeByName("B1UI.Script.GSUI.Util.GSUIAudioUtil");
            if (t == null)
            {
                A11yLog.Warning("[Capture] 找不到 GSUIAudioUtil，音效捕获未启用（其余捕获照常）");
                return 0;
            }
            var prefix = AccessTools.Method(typeof(CaptureProbe), nameof(PrefixSound));
            if (prefix == null) return 0;
            var hm = new HarmonyMethod(prefix);

            var sigs = new Type[][]
            {
                new[] { typeof(string) },                                                   // PlayUISound / PlayUISoundNotPersistent
                new[] { typeof(string), typeof(AActor) },                                    // PlaySoundOnActor
                new[] { typeof(string), typeof(FVector), typeof(FRotator) },                 // PostEventAtLocation
                new[] { typeof(string), typeof(List<EAkCallbackType>), typeof(FOnAkPostEventCallback) },   // PlayUISoundWithCallBack
                new[] { typeof(string), typeof(FOnAkPostEventCallback) },                    // PlayUISoundWithCallBack 重载
            };
            var names = new[] { "PlayUISound", "PlayUISoundNotPersistent", "PlaySoundOnActor", "PostEventAtLocation", "PlayUISoundWithCallBack" };

            int n = 0;
            foreach (var sig in sigs)
            {
                foreach (var name in names)
                {
                    MethodInfo? m = null;
                    try { m = AccessTools.Method(t, name, sig); } catch { }
                    if (m == null) continue;
                    try { harmony.Patch(m, prefix: hm); n++; }
                    catch (Exception ex) { A11yLog.Warning($"[Capture] 音效入口 {name}({sig.Length}参) 挂载失败: {ex.Message}"); }
                }
            }

            // 底层兜底：C# 侧所有 Wwise 事件都从 UAkGameplayStatics 的这三个静态方法走
            // （掉落/拾取那类音效在 C# UI 层没有调用点——UIMDropMain 里一条音频代码都没有，
            //  所以只挂 UI 入口会漏；这里连资产名一起记，尽量把"那一声"抓全）。
            var akPrefix = new HarmonyMethod(AccessTools.Method(typeof(CaptureProbe), nameof(PrefixAkEvent)));
            n += PatchPrefix(harmony, typeof(UAkGameplayStatics), "PostEventOnDummyObj",
                new[] { typeof(UAkAudioEvent), typeof(string) }, akPrefix);
            n += PatchPrefix(harmony, typeof(UAkGameplayStatics), "PostEventAtLocation",
                new[] { typeof(UAkAudioEvent), typeof(FVector), typeof(FRotator), typeof(string), typeof(UObject) }, akPrefix);
            n += PatchPrefix(harmony, typeof(UAkGameplayStatics), "PostEvent",
                new[] { typeof(UAkAudioEvent), typeof(AActor), typeof(int), typeof(FOnAkPostEventCallback), typeof(bool), typeof(string) }, akPrefix);
            return n;
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[Capture] 音效挂载异常: {ex.Message}");
            return 0;
        }
    }

    /// <summary>挂教学引导 / 掉落数据入口（页面 ID=65 那个读不出文字的引导页，数据侧从这里拿）。</summary>
    static int PatchData(Harmony harmony)
    {
        int n = 0;
        n += PatchPostfix(harmony, typeof(DSGuide), "DoAUpdateNodeGuideState", nameof(PostfixGuideNode));
        n += PatchPostfix(harmony, typeof(DSGuide), "DoAUpdateGroupGuideState", nameof(PostfixGuideGroup));
        n += PatchPostfix(harmony, typeof(DSDropMain), "DoASetDropItem", nameof(PostfixDropItem));
        n += PatchPostfix(harmony, typeof(DSDropMain), "DoASetDropTalentPoint", nameof(PostfixDropTalentPoint));
        n += PatchPostfix(harmony, typeof(DSDropMain), "DoASetSpecialTips", nameof(PostfixDropSpecialTips));
        n += PatchPostfix(harmony, typeof(DSDropMain), "DoASetDropMeditionID", nameof(PostfixDropMeditation));
        return n;
    }

    static int PatchPostfix(Harmony harmony, Type type, string methodName, string postfixName)
    {
        try
        {
            var target = AccessTools.Method(type, methodName);
            if (target == null)
            {
                A11yLog.Warning($"[Capture] 找不到 {type.Name}.{methodName}（该数据入口未挂）");
                return 0;
            }
            var postfix = AccessTools.Method(typeof(CaptureProbe), postfixName);
            if (postfix == null) return 0;
            harmony.Patch(target, postfix: new HarmonyMethod(postfix));
            return 1;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[Capture] 挂 {type.Name}.{methodName} 失败: {ex.Message}");
            return 0;
        }
    }

    static int PatchPrefix(Harmony harmony, Type type, string methodName, Type[] sig, HarmonyMethod prefix)
    {
        try
        {
            var target = AccessTools.Method(type, methodName, sig);
            if (target == null)
            {
                A11yLog.Warning($"[Capture] 找不到 {type.Name}.{methodName}/{sig.Length}参（该音效入口未挂）");
                return 0;
            }
            harmony.Patch(target, prefix: prefix);
            return 1;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[Capture] 挂 {type.Name}.{methodName} 失败: {ex.Message}");
            return 0;
        }
    }

    /// <summary>音效入口前置补丁：只记第一个参数（事件名）。用 <c>__args</c> 取参不按形参名绑定——
    /// 6 个挂载点的首参都是 eventName，位置取法最稳（形参名对不上会整批挂载失败）。</summary>
    static void PrefixSound(object[] __args)
    {
        if (__args == null || __args.Length == 0) return;
        if (__args[0] is string name) LogSound(name, "UI");
    }

    /// <summary>底层 Wwise 入口前置补丁（UAkGameplayStatics）：参数里挑事件名（字符串），
    /// 没有名字就记事件资产名——掉落/拾取那类不走 UI 音效入口的音效靠这条兜住。</summary>
    static void PrefixAkEvent(object[] __args)
    {
        if (!CaptureLog.Enabled || __args == null || __args.Length == 0) return;
        string? name = null, asset = null;
        foreach (var a in __args)
        {
            if (name == null && a is string s && !string.IsNullOrEmpty(s)) name = s;
            if (asset == null && a is UAkAudioEvent ev)
            {
                try { asset = ev.GetName(); } catch { }
            }
        }
        if (name != null) LogSound(name, "底层");
        else if (!string.IsNullOrEmpty(asset)) LogSound(asset, "底层资产");
    }

    /// <summary>教学引导节点状态更新（节点 ID + 官方表里的标题/正文）。</summary>
    static void PostfixGuideNode(object[] __args)
    {
        if (__args == null || __args.Length == 0 || __args[0] is not DSGuide.AUpdateNodeGuideState a) return;
        LogGuideNode(a.TargetGuideID, a.TargetIsFinish);
    }

    /// <summary>教学引导组状态更新。</summary>
    static void PostfixGuideGroup(object[] __args)
    {
        if (__args == null || __args.Length == 0 || __args[0] is not DSGuide.AUpdateGroupGuideState a) return;
        LogGuideGroup(a.TargetGroupID, a.TargetIsFinish);
    }

    /// <summary>掉落物品（物品 ID/数量/袋子，不依赖控件文本绑定）。</summary>
    static void PostfixDropItem(object[] __args)
    {
        if (__args == null || __args.Length == 0 || __args[0] is not DSDropMain.ASetDropItem a) return;
        var it = a.TargetItemData;
        LogDropItem(it.Item.Id, it.Item.Num, it.Tag.ToString());
    }

    /// <summary>灵光点掉落。</summary>
    static void PostfixDropTalentPoint(object[] __args)
    {
        if (__args == null || __args.Length == 0 || __args[0] is not DSDropMain.ASetDropTalentPoint a) return;
        LogDropTalentPoint(a.TargetDropTalentPointNum);
    }

    /// <summary>特殊掉落提示。</summary>
    static void PostfixDropSpecialTips(object[] __args)
    {
        if (__args == null || __args.Length == 0 || __args[0] is not DSDropMain.ASetSpecialTips a) return;
        LogDropSpecialTips((int)a.TargetSpecialTips);
    }

    /// <summary>打坐掉落 ID。</summary>
    static void PostfixDropMeditation(object[] __args)
    {
        if (__args == null || __args.Length == 0 || __args[0] is not DSDropMain.ASetDropMeditionID a) return;
        LogDropMeditation(a.TargetDropMeditionID);
    }

    /// <summary>找"是谁要求放这个音效"：跳过游戏音频工具类和补丁自身，取第一个业务调用方。</summary>
    static string Caller()
    {
        try
        {
            var st = new StackTrace(false);
            int frames = st.FrameCount;
            for (int i = 0; i < frames && i < 14; i++)
            {
                var m = st.GetFrame(i)?.GetMethod();
                var t = m?.DeclaringType;
                if (m == null || t == null) continue;
                var full = t.FullName ?? t.Name;
                if (full.Contains("GSUIAudioUtil") || full.Contains("CaptureProbe")
                    || full.StartsWith("HarmonyLib") || full.StartsWith("System.Diagnostics")) continue;
                return $"{t.Name}.{m.Name}";
            }
        }
        catch { }
        return "?";
    }

    // ───────────────────────────── 小工具 ─────────────────────────────

    static string Level() { try { return (GSG.GamePlayer?.Base?.LevelBind?.Value ?? 0).ToString(); } catch { return "?"; } }
    static string Xp() { try { return (GSG.GamePlayer?.Actor?.Progress?.XpBind?.Value ?? 0).ToString(); } catch { return "?"; } }
    static string Talent() { try { return (GSG.GamePlayer?.Actor?.Progress?.TalenPointBind?.Value ?? 0).ToString(); } catch { return "?"; } }

    static double Dist(FVector? a, FVector b)
    {
        if (!a.HasValue) return -1;
        double dx = a.Value.X - b.X, dy = a.Value.Y - b.Y, dz = a.Value.Z - b.Z;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz) / 100.0;   // UE 单位(cm) → 米
    }

    static string Fmt(FVector? v) => v.HasValue ? $"({v.Value.X:F0},{v.Value.Y:F0},{v.Value.Z:F0})" : "?";

    static string Q(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "(空)";
        var t = s!.Replace("\r", " ").Replace("\n", " ");
        return t.Length > 220 ? $"\"{t.Substring(0, 220)}…\"" : $"\"{t}\"";
    }

    static string ValueText(object? v)
    {
        try
        {
            if (v == null) return "null";
            if (v is string s) return Q(s);
            if (v is bool b) return b ? "True" : "False";
            if (v is int || v is long || v is float || v is double || v is uint || v is short || v is byte) return v.ToString() ?? "";
            if (v is UTextBlock tb) return $"文本:{Q(tb.GetText()?.ToString())}";
            if (v is UWidget w)
            {
                var t = ReadWidgetText(w);
                return t == null ? $"{w.GetType().Name}" : $"{w.GetType().Name} 文本:{Q(t)}";
            }
            var biv = ReflectCache.BiPropValue(v);
            if (biv != null && !ReferenceEquals(biv, v)) return $"{v.GetType().Name}(Value={ValueText(biv)})";
            var pv = ReflectCache.PropValue(v, "Value");
            if (pv != null && !ReferenceEquals(pv, v)) return $"{v.GetType().Name}(Value={ValueText(pv)})";
            var str = v.ToString();
            if (string.IsNullOrEmpty(str) || str == v.GetType().FullName) return v.GetType().Name;
            return str!.Length > 200 ? str.Substring(0, 200) + "…" : str;
        }
        catch { return "?"; }
    }

    static T Safe<T>(Func<T> f, T fallback) { try { return f(); } catch { return fallback; } }
}
