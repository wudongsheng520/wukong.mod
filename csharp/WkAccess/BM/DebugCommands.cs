using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.BM.Locale;
using WkAccess.BM.Navigation;
using WkAccess.BM.UI;
using UnrealEngine.Engine;
namespace WkAccess.BM;

/// <summary>
/// 调试信息打印函数集合。快捷键通过 KeyBindings 引用此处的函数。
/// </summary>
internal static class DebugCommands
{
    public static void PrintGameBuildInfo()
    {
        A11yLog.Debug($"[[Game Build Info]]");
        A11yLog.Debug($"    ExeName    : {FApp.GetProjectName()}-{BuildEnv.BuildEnginePath}-{FApp.GetBuildConfiguration()}");
        A11yLog.Debug($"    Version    : {GSVersionUtil.GetAppVersionWithRevision()}");
        A11yLog.Debug($"    BuildTime  : {BuildEnv.BuildTime}");
        A11yLog.Debug($"    Environment: {DebugConfig.Environment}");

        A11yLog.Debug($"    [[Source]]");
        A11yLog.Debug($"    Branch     : {BuildEnv.GitBranchName}");
        A11yLog.Debug($"    Commit     : {BuildEnv.GitVersion}");
        A11yLog.Debug($"    P4Version  : {BuildEnv.P4Version}");
        A11yLog.Debug($"    EngineP4   : {BuildEnv.BuildEngineP4Ver}");
    }

    public static void PrintModBuildInfo()
    {
        var asm = typeof(BuildInfo).Assembly;
        var meta = asm.GetCustomAttributes(false)
                      .OfType<System.Reflection.AssemblyMetadataAttribute>()
                      .ToDictionary(a => a.Key, a => a.Value);

        A11yLog.Debug($"[[Mod Build Info]]");
        A11yLog.Debug($"    Version : {ModVersion}");
        var hash = meta.TryGetValue("GitHash", out var h) ? h : "unknown";
        var dirty = meta.TryGetValue("IsDirty", out var d) && d == "true";
        A11yLog.Debug($"    GitHash : {hash}{(dirty ? "+dev" : "")}");
        A11yLog.Debug($"    Built   : {(meta.TryGetValue("BuildTime", out var t) ? t : "unknown")}");
        A11yLog.Debug($"    DLL     : {typeof(BuildInfo).Assembly.GetName().Name}.dll");
    }

    public static void PrintPlayerInfo()
    {
        var player = WkUtils.GetControlledPawn();
        if (player == null)
        {
            A11yLog.Error("Player not found");
            return;
        }
        A11yLog.Warning($"Player: {player}");
        var hp = BGUFunctionLibraryCS.GetAttrValue(player, EBGUAttrFloat.Hp);
        var hpMax = BGUFunctionLibraryCS.GetAttrValue(player, EBGUAttrFloat.HpMax);
        A11yLog.Warning($"HP: {hp}/{hpMax}");
    }

    /// <summary>
    /// 重置任务进度记录（Ctrl+D9）：清空 task_progress.txt，全部任务点恢复可导航。
    /// 用于开始新存档/换档时（完成标记是全局的，不区分存档）。
    /// </summary>
    public static void ResetTaskProgress()
    {
        TaskProgress.Reset();
        A11yTolk.Speak("任务进度已重置", true);
        A11yLog.Warning("[TaskProgress] 手动重置");
    }

    /// <summary>
    /// 任务引导（上键长按 / Ctrl+D0）：玩家 → 最近任务点（renwu/zhixian），启动实时路线跟随
    /// （NavMesh 寻路 + 弯道/进度/偏离播报，直到到达）。黑风山开局最近任务点 = 土地公（~220m）。
    /// 开关语义：跟随中再次触发 = 解锁停止。
    /// </summary>
    public static void GuideToTask()
    {
        A11yLog.Warning("[GuideToTask] 任务引导触发");
        System.Threading.ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                FThreading.RunOnGameThread(() =>
                {
                    try
                    {
                        // 跟随中 → 解锁停止（长按开关）
                        if (RouteFollower.IsFollowing)
                        {
                            RouteFollower.Stop();
                            A11yTolk.Speak("已解锁，停止导航", true);
                            A11yLog.Warning("[GuideToTask] 已解锁停止");
                            return;
                        }
                        var player = WkUtils.GetControlledPawn();
                        if (player == null || player.IsDestroyed)
                        {
                            A11yLog.Error("[GuideToTask] 玩家无效");
                            return;
                        }
                        var pos = player.GetActorLocation();
                        AreasData.TryLoad();

                        // ① 真实任务 NPC 优先：游戏交互列表（权威信号，坐标实时）。
                        // areas.json 的静态坐标是社区老数据（部分已失效/偏移，马面人申猴等中期 NPC
                        // 剧情未触发时不存在于游戏——静态点却还在，会带人去空地）。
                        // 游戏内枚举到的 TaskNpc = 当前剧情已触发的真实 NPC，位置直接用 actor 实时坐标。
                        AActor? npc = null;
                        double npcD = double.MaxValue;
                        foreach (var (actor, type) in InteractTracker.GetInteractables())
                        {
                            if (type != EInteractType.TaskNpc) continue;
                            if (actor == null || actor.IsDestroyed) continue;
                            var ap = actor.GetActorLocation();
                            double dx = ap.X - pos.X, dy = ap.Y - pos.Y, dz = ap.Z - pos.Z;
                            double d = dx * dx + dy * dy + dz * dz;
                            if (d < npcD)
                            {
                                npcD = d;
                                npc = actor;
                            }
                        }
                        if (npc != null)
                        {
                            var ap = npc.GetActorLocation();
                            string name = MatchNpcName(ap, pos);
                            A11yLog.Warning($"[GuideToTask] 目标=真实NPC {name} ({ap.X:F0},{ap.Y:F0},{ap.Z:F0})");
                            RouteFollower.StartFollowTo(name, "renwu", ap.X, ap.Y, ap.Z);
                            return;
                        }

                        // ② 无真实 NPC → 剧情点（zhixian）兜底（场景/剧情点无 actor 可枚举，如大钟）
                        var all = AreasData.GetNearby(pos.X, pos.Y, pos.Z, new[] { "zhixian" }, 5000);
                        var targets = all.Where(p => !TaskProgress.IsDone(TaskProgress.KeyOf(p.Name, p.X, p.Y, p.Z))).ToList();
                        if (targets.Count == 0)
                        {
                            A11yLog.Warning("[GuideToTask] 附近无真实任务NPC且无未完成剧情点");
                            A11yTolk.Speak("附近没有任务", true);
                            return;
                        }
                        var goal = targets[0];
                        A11yLog.Warning($"[GuideToTask] 目标=剧情点 {goal.Name} ({goal.X:F0},{goal.Y:F0},{goal.Z:F0})");
                        RouteFollower.StartFollowTo(goal.Name, goal.Category, goal.X, goal.Y, goal.Z);
                    }
                    catch (Exception ex)
                    {
                        A11yLog.Error($"[GuideToTask] 异常: {ex}");
                    }
                });
            }
            catch { }
        });
    }

    /// <summary>
    /// 给真实 NPC 匹配名字：找距 NPC 最近的 areas.json renwu 点（100m 内）用其名，
    /// 匹配不上播通用名"任务NPC"（静态坐标不可靠，仅用作取名）。
    /// </summary>
    static string MatchNpcName(UnrealEngine.Runtime.FVector npcPos, UnrealEngine.Runtime.FVector playerPos)
    {
        var pt = AreasData.GetNearest(npcPos.X, npcPos.Y, npcPos.Z, new[] { "renwu" }, 100);
        return string.IsNullOrEmpty(pt?.Name) ? "任务NPC" : pt.Name;
    }

    /// <summary>打印当前顶层页面的控件树（Ctrl+D2）</summary>
    public static void DumpTopPageWidgetTree()
    {
        try
        {
            var topPage = GSG.UIMgr?.GetStackTopUIPage();
            if (topPage == null)
            {
                A11yLog.Warning("[DebugCommands] 当前无顶层页面");
                return;
            }

            var root = topPage.GetRootBUIWidget();
            if (root == null || !root.IsValidLowLevel())
            {
                A11yLog.Warning("[DebugCommands] 顶层页面无 RootBUIWidget");
                return;
            }

            var pageId = topPage.PageID;
            var pageName = EnumLocale.Page((EnPageID)pageId);
            A11yLog.Warning($"=== 控件树: {pageName} (ID={pageId}) ===");
            UI.WidgetTreeDumper.DumpRecursive(root, indent: "", depth: 0, maxDepth: 12, log: A11yLog.Warning);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[DebugCommands] DumpTopPageWidgetTree 异常: {ex.Message}");
        }
    }
}
