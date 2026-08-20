using System.Reflection;
using System.Threading.Tasks;
using b1.Localization;
using WkAccess.A11y;

namespace WkAccess.BM.UI;

/// <summary>
/// 任务引导清单播报（2026-08-19 新增，2026-08-21 前山实测扩到教学提示条）：
/// 游戏在 HUD 上用「引导系统」提示玩家当前目标/下一步该干什么。
/// EGuideGroupType.Task → 屏幕任务清单（UIGuideQuest/页面66，如"锁定目标/切换锁定目标/
/// 施放技能/饮用葫芦"教学清单；节点经 CheckListNodeGuideList 增删，走节点事件）。
/// EGuideGroupType.Normal → 教学提示条（UIGuideNormal/页面65，如到达苍狼林前山的提示，
/// 实测：不产生节点事件，仅组激活≈12s 后自动完成 → 从组激活事件读表播报"提示：…"）。
/// 全部 HUD 引导更新汇聚到 GenAGuide 两个静态方法：
///   战斗数据 CheckListNodeGuideList/ProceedGroupGuideList 增删
///   → UIManaged.OnGuideNodeAdd/Remove → GenAGuide 派发 → DSGuide → UIGuideQuest 显示。
/// 本组件用 Harmony 补丁挂在这两个汇聚点，从表数据（GameDBRuntime.GetGuideNodeDesc）组装
/// 标题+描述朗读（富文本标签清理）——比读控件树更可靠（节点内容晚绑定/多条目同屏）。
/// 播报策略：
///   · Task 节点进入清单 → 播报"任务目标：标题。描述"（组激活时整组节点同帧入清单 → 450ms 合批成一条）
///   · Normal 组激活 → 播报"提示：标题。描述"（2026-08-21 起，接管页面65；PopupSpeaker 已移除该页）
///   · 节点/组完成 → 不播报（死亡回退也触发移除事件，播"已完成"会误报；回退后重入清单自动重播）
///   · 任务组全部完成 → 延迟确认播报"全部任务目标完成"（战斗数据 FinishedGroupGuideList
///     已收录该组才算真实完成；死亡回退仅移出进行列表 → 静默）
///   · 离开游戏场景/切换关卡 → 清空激活缓存，新关卡目标重建时重新播报（盲人玩家重新获得方向感）
/// 兜底：SceneMonitor.OnTick 每 2s 轮询当前清单补播（热重载/漏事件）。
/// 与 GuidePopboxSpeaker 分工：Pause 弹窗（页面67）由其负责——本组件不处理，避免重复朗读。
/// </summary>
public static class QuestGuideAnnouncer
{
    /// <summary>合成播报文本后回调（ModMain 订阅 → A11yTolk.Speak）。</summary>
    public static event Action<string>? OnAnnounce;

    static readonly object _gate = new object();

    /// <summary>当前已播报的清单节点（在屏）。完成/移除时清出；回退/换关卡后重入清单会重新播报。</summary>
    static readonly HashSet<int> _activeNodes = new();

    /// <summary>待合批的播报文本构造器（flush 时在游戏线程求值，保证战斗数据新鲜）。</summary>
    static List<Func<string?>> _pending = new();

    static volatile bool _alive;

    /// <summary>上次轮询所在关卡（关卡变化 → 清激活缓存，新关卡目标重建时重播）。</summary>
    static int _lastLevelId = int.MinValue;

    /// <summary>GetBattleData 反射缓存（兼容 1 参/2 参两版重载，防运行时 DLL 版本差异）。</summary>
    static MethodInfo? _getBattleData1;
    static MethodInfo? _getBattleData2;

    // ── 诊断状态（2026-08-21 桃儿坡首测无播报后加）：全量记录引导事件与三清单内容，
    //    事件按"节点id+状态"去重防刷屏；数据不可达按 30s 节流 ──

    /// <summary>事件日志去重（会话内每个"节点id+状态"只打一次）。</summary>
    static readonly HashSet<string> _loggedEvents = new();

    /// <summary>数据不可达诊断节流（30s）。</summary>
    static long _lastDiagTick;

    /// <summary>上次记录的三清单快照（内容变化才打）。</summary>
    static string _lastListSnapshot = "";

    public static void SetAlive() => _alive = true;

    public static void Stop()
    {
        _alive = false;
        lock (_gate)
        {
            _activeNodes.Clear();
            _pending.Clear();
        }
    }

    /// <summary>引导节点状态变化（补丁入口）：新增=播报，完成=清缓存。全部事件先落日志（去重）。</summary>
    public static void OnNodeState(int guideId, bool isFinish)
    {
        if (!_alive) return;
        try
        {
            var group = GameDBRuntime.GetGuideGroupDescByNodeId(guideId);
            if (group == null)
            {
                LogEventOnce($"n{guideId}:{isFinish}:nogroup",
                    $"[QuestGuide] 节点事件 guideId={guideId} finish={isFinish} → 表里查不到该节点/所属组");
                return;
            }
            var gtype = group.GuideGroupType;
            LogEventOnce($"n{guideId}:{isFinish}",
                $"[QuestGuide] 节点事件 guideId={guideId} finish={isFinish} 组={group.ID} 类型={gtype}");

            // 仅任务清单（Task）；Normal 教学提示由 PopupSpeaker、Pause 弹窗由 GuidePopboxSpeaker 负责
            if (gtype != EGuideGroupType.Task) return;

            // 完成：直接清出缓存（不播报，见文件头说明）
            if (isFinish)
            {
                lock (_gate) _activeNodes.Remove(guideId);
                return;
            }

            // 先解析文本再入缓存：表未就绪（node=null）时不缓存，Poll 稍后重试——
            // 反了会导致节点被缓存却从未播报（2026-08-21 修复）
            var node = GameDBRuntime.GetGuideNodeDesc(guideId);
            if (node == null) return;
            // 2026-08-21 修复：表里存的是本地化键（如 FUStGuideNodeDesc.101701.GuideTitle），
            // 必须走游戏同款 ToFText/ToFTextRemoveRichDynamic 解析成中文，否则播出一串键名
            var title = Clean(node.GuideTitle.ToFText().ToString());
            var desc = Clean(node.GuideDesc.ToFTextRemoveRichDynamic().ToString());
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(title)) parts.Add(title);
            if (!string.IsNullOrEmpty(desc) && desc != title) parts.Add(desc);
            if (parts.Count == 0) return;

            lock (_gate)
            {
                if (!_activeNodes.Add(guideId)) return;
            }

            var text = $"任务目标：{string.Join("。", parts)}";
            A11yLog.Info($"[QuestGuide] 节点 {guideId} 进入清单: {text}");
            Queue(() => text);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[QuestGuide] OnNodeState 异常: {ex.Message}");
        }
    }

    /// <summary>引导组状态变化（补丁入口）：任务组完成 → 延迟确认播报（见 QueueGroupFinish）。</summary>
    public static void OnGroupState(int groupId, bool isFinish)
    {
        if (!_alive) return;
        try
        {
            var group = GameDBRuntime.GetGuideGroupDesc(groupId);
            if (group == null)
            {
                LogEventOnce($"g{groupId}:{isFinish}:nogroup",
                    $"[QuestGuide] 组事件 groupId={groupId} finish={isFinish} → 表里查不到该组");
                return;
            }
            LogEventOnce($"g{groupId}:{isFinish}",
                $"[QuestGuide] 组事件 groupId={groupId} finish={isFinish} 类型={group.GuideGroupType}");

            switch (group.GuideGroupType)
            {
                case EGuideGroupType.Task:
                    if (isFinish) QueueGroupFinish(groupId);
                    break;
                case EGuideGroupType.Normal:
                    // 教学提示条（2026-08-21 前山实测：Normal 组激活≈12s 后自动完成，
                    // 不产生节点事件，只能从组激活事件读表播报）
                    if (isFinish) RemoveGroupFromCache(group);
                    else AnnounceGroupNodes(group, "提示");
                    break;
                // Pause 带图弹窗由 GuidePopboxSpeaker 负责，Always 由专属 UI 负责
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[QuestGuide] OnGroupState 异常: {ex.Message}");
        }
    }

    /// <summary>轮询兜底（SceneMonitor.OnTick 调用，2s 周期）：
    /// 1) 不在游戏内 → 清空激活缓存（传送/回主菜单后清单重建会重播）；
    /// 2) 关卡变化 → 清空激活缓存（新关卡目标重建时重播）；
    /// 3) 在游戏内 → 对当前清单节点补播（热重载后已在清单的节点没有新增事件）。</summary>
    public static void Poll()
    {
        if (!_alive) return;
        try
        {
            if (GameState.CurrentScene != GameState.GameScene.InGame)
            {
                lock (_gate) _activeNodes.Clear();
                return;
            }

            var levelId = GameState.CurrentLevelId;
            if (levelId != _lastLevelId)
            {
                _lastLevelId = levelId;
                lock (_gate) _activeNodes.Clear();
            }

            var data = GetPlayerGuideData();
            if (data == null)
            {
                DiagThrottled("[QuestGuide] Poll 战斗数据不可达（B1GSUIActorMgr/反射/invoke 失败）——若补丁通道也始终无事件，说明游戏未派发引导更新");
                return;
            }

            // 三清单快照：内容变化才打（每次引导推进都会变），桃儿坡排查关键证据
            try
            {
                var snap = $"check=[{SnapIds(data.CheckListNodeGuideList)}] " +
                           $"proceed=[{SnapIds(data.ProceedGroupGuideList)}] " +
                           $"finished=[{SnapIds(data.FinishedGroupGuideList)}]";
                if (snap != _lastListSnapshot)
                {
                    _lastListSnapshot = snap;
                    A11yLog.Info($"[QuestGuide] 三清单快照: {snap}");
                }
            }
            catch { }

            if (data.CheckListNodeGuideList == null) return;
            foreach (var id in data.CheckListNodeGuideList)
                OnNodeState(id, isFinish: false);
        }
        catch
        {
            // 战斗数据暂不可用：静默（补丁通道仍在工作）
        }
    }

    /// <summary>按需组装当前任务清单文本（F2 键用）：从战斗数据读当前清单节点，
    /// 组装"当前任务目标：A。下一目标：B……"。也是测试排查通道——
    /// 自动播报没触发时按 F2 核对清单里到底有什么。返回 null = 当前没有任务目标。</summary>
    public static string? BuildCurrentChecklistText()
    {
        try
        {
            var data = GetPlayerGuideData();
            if (data == null || data.CheckListNodeGuideList == null) return null;

            var parts = new List<string>();
            foreach (var id in data.CheckListNodeGuideList)
            {
                try
                {
                    var group = GameDBRuntime.GetGuideGroupDescByNodeId(id);
                    if (group == null || group.GuideGroupType != EGuideGroupType.Task) continue;
                    var node = GameDBRuntime.GetGuideNodeDesc(id);
                    if (node == null) continue;
                    var title = Clean(node.GuideTitle.ToFText().ToString());
                    var desc = Clean(node.GuideDesc.ToFTextRemoveRichDynamic().ToString());
                    var item = title;
                    if (!string.IsNullOrEmpty(desc) && desc != title) item += "。" + desc;
                    if (!string.IsNullOrEmpty(item)) parts.Add(item);
                }
                catch { }
            }
            if (parts.Count == 0) return null;
            return "当前任务目标：" + string.Join("。下一目标：", parts);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>教学提示条（Normal 组）：组激活时把表内全部节点组装成"提示：标题。描述"播报。</summary>
    static void AnnounceGroupNodes(FUStGuideGroupDesc group, string prefix)
    {
        try
        {
            foreach (var nodeId in group.GuideId)
            {
                try
                {
                    var node = GameDBRuntime.GetGuideNodeDesc(nodeId);
                    if (node == null) continue;
                    lock (_gate)
                    {
                        if (!_activeNodes.Add(nodeId)) continue;   // 防重
                    }
                    var title = Clean(node.GuideTitle.ToFText().ToString());
                    var desc = Clean(node.GuideDesc.ToFTextRemoveRichDynamic().ToString());
                    var parts = new List<string>();
                    if (!string.IsNullOrEmpty(title)) parts.Add(title);
                    if (!string.IsNullOrEmpty(desc) && desc != title) parts.Add(desc);
                    if (parts.Count == 0) continue;
                    var text = $"{prefix}：{string.Join("。", parts)}";
                    A11yLog.Info($"[QuestGuide] 组 {group.ID} 节点 {nodeId} 提示条: {text}");
                    Queue(() => text);
                }
                catch { }
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[QuestGuide] AnnounceGroupNodes 异常: {ex.Message}");
        }
    }

    /// <summary>Normal 组完成：把组内节点清出缓存（死亡回退后重激活会重播）。</summary>
    static void RemoveGroupFromCache(FUStGuideGroupDesc group)
    {
        try
        {
            lock (_gate)
            {
                foreach (var nodeId in group.GuideId) _activeNodes.Remove(nodeId);
            }
        }
        catch { }
    }

    /// <summary>任务组完成确认：死亡回退也会把组移出进行列表（ProceedGroupGuideList），
    /// 只有进入 FinishedGroupGuideList 才是真实完成——flush 时（450ms 后）在游戏线程复查。</summary>
    static void QueueGroupFinish(int groupId)
    {
        Queue(() =>
        {
            try
            {
                var data = GetPlayerGuideData();
                var finished = data?.FinishedGroupGuideList;
                if (finished != null && finished.Contains(groupId))
                {
                    A11yLog.Info($"[QuestGuide] 任务组 {groupId} 全部完成");
                    return "全部任务目标完成";
                }
            }
            catch { }
            return null;
        });
    }

    /// <summary>读取引导战斗数据。运行时 BtlSvr.Main 的 GetBattleData 存在 1 参/2 参两版重载
    /// （UI 代码调用 1 参、参考 DLL 仅见 2 参）——反射探测兼容，避免 MissingMethodException。</summary>
    static DS_IBGC_PlayerGuideData? GetPlayerGuideData()
    {
        try
        {
            var mgr = B1GSUIActorMgr.Get(GSG.Context);
            if (mgr == null) return null;

            if (_getBattleData1 == null && _getBattleData2 == null)
            {
                _getBattleData1 = typeof(B1GSUIActorMgr).GetMethod("GetBattleData", new[] { typeof(B1ActorTag) });
                _getBattleData2 = typeof(B1GSUIActorMgr).GetMethod("GetBattleData", new[] { typeof(B1ActorTag), typeof(bool) });
            }

            if (_getBattleData1 != null)
                return _getBattleData1.MakeGenericMethod(typeof(DS_IBGC_PlayerGuideData))
                    .Invoke(mgr, new object[] { B1ActorTag.GameState }) as DS_IBGC_PlayerGuideData;
            if (_getBattleData2 != null)
                return _getBattleData2.MakeGenericMethod(typeof(DS_IBGC_PlayerGuideData))
                    .Invoke(mgr, new object[] { B1ActorTag.GameState, true }) as DS_IBGC_PlayerGuideData;
        }
        catch { }
        return null;
    }

    /// <summary>事件日志去重：会话内每个事件键只打一次。</summary>
    internal static void LogEventOnce(string key, string message)
    {
        lock (_gate)
        {
            if (!_loggedEvents.Add(key)) return;
        }
        A11yLog.Info(message);
    }

    /// <summary>诊断节流（30s 内同类只打一次）。</summary>
    static void DiagThrottled(string message)
    {
        var now = Environment.TickCount;
        if (now - _lastDiagTick < 30000) return;
        _lastDiagTick = now;
        A11yLog.Warning(message);
    }

    /// <summary>清单 → "1,2,3" 诊断串（不可枚举/异常 → "?" / "null"）。</summary>
    static string SnapIds(object? list)
    {
        try
        {
            if (list is not System.Collections.IEnumerable e) return "null";
            return string.Join(",", e.Cast<int>());
        }
        catch
        {
            return "?";
        }
    }

    /// <summary>450ms 合批：同帧连续播报合并为一条，避免 interrupt 打断前一条只剩最后一句。</summary>
    static void Queue(Func<string?> textBuilder)
    {
        bool first;
        lock (_gate)
        {
            first = _pending.Count == 0;
            _pending.Add(textBuilder);
        }
        if (!first) return;

        Task.Run(async () =>
        {
            try
            {
                await Task.Delay(450);
                List<Func<string?>> batch;
                lock (_gate)
                {
                    batch = _pending;
                    _pending = new List<Func<string?>>();
                }
                FThreading.RunOnGameThread(() => Flush(batch));
            }
            catch (Exception ex)
            {
                A11yLog.Error($"[QuestGuide] 合批调度异常: {ex.Message}");
            }
        });
    }

    static void Flush(List<Func<string?>> batch)
    {
        if (!_alive) return;
        try
        {
            var parts = new List<string>();
            var seen = new HashSet<string>();
            foreach (var builder in batch)
            {
                string? text = null;
                try { text = builder(); } catch { }
                if (string.IsNullOrEmpty(text) || !seen.Add(text!)) continue;
                parts.Add(text!.TrimEnd('。'));
            }
            if (parts.Count == 0) return;
            var joined = string.Join("。", parts);
            A11yLog.Info($"[QuestGuide] 播报: {joined}");
            OnAnnounce?.Invoke(joined);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[QuestGuide] Flush 异常: {ex.Message}");
        }
    }

    /// <summary>清理富文本标签（&lt;IA&gt;按键图标等）与动作名泄漏（与 GuidePopboxSpeaker 同款）。</summary>
    static string Clean(string s)
    {
        s = System.Text.RegularExpressions.Regex.Replace(s, @"</?[A-Za-z0-9_]*>", "");
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\bB\d+[A-Za-z0-9]*\b", "");
        s = System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim();
        return s;
    }
}

// ── Harmony 补丁：挂在游戏 HUD 引导更新的唯一汇聚点 ──

[HarmonyPatch(typeof(GenAGuide), nameof(GenAGuide.UpdateNodeGuideState))]
static class H_GuideNodeState
{
    static void Postfix(int NewGuideID, bool NewIsFinish, string Source)
    {
        try
        {
            QuestGuideAnnouncer.LogEventOnce($"src-node:{Source}", $"[QuestGuide] 节点事件来源: {Source}");
            QuestGuideAnnouncer.OnNodeState(NewGuideID, NewIsFinish);
        }
        catch (Exception ex) { A11yLog.Error($"[H_GuideNodeState] 异常: {ex.Message}"); }
    }
}

[HarmonyPatch(typeof(GenAGuide), nameof(GenAGuide.UpdateGroupGuideState))]
static class H_GuideGroupState
{
    static void Postfix(int NewGroupID, bool NewIsFinish, string Source)
    {
        try
        {
            QuestGuideAnnouncer.LogEventOnce($"src-group:{Source}", $"[QuestGuide] 组事件来源: {Source}");
            QuestGuideAnnouncer.OnGroupState(NewGroupID, NewIsFinish);
        }
        catch (Exception ex) { A11yLog.Error($"[H_GuideGroupState] 异常: {ex.Message}"); }
    }
}
