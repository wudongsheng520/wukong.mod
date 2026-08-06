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
                        var all = AreasData.GetNearby(pos.X, pos.Y, pos.Z, new[] { "renwu", "zhixian" }, 5000);
                        // 跳过已完成任务点（剧情推进后 NPC 消失，静态地图点仍在——到达过的点标记完成）
                        var targets = all.Where(p => !TaskProgress.IsDone(TaskProgress.KeyOf(p.Name, p.X, p.Y, p.Z))).ToList();
                        if (targets.Count == 0)
                        {
                            if (all.Count > 0)
                            {
                                A11yLog.Warning("[GuideToTask] 附近任务点均已完成");
                                A11yTolk.Speak("附近任务点已完成。如开始新存档，按 Ctrl 加数字九重置任务进度", true);
                            }
                            else
                            {
                                A11yLog.Warning("[GuideToTask] 5km 内无任务点");
                                A11yTolk.Speak("附近没有任务点", true);
                            }
                            return;
                        }
                        // 目标选择：主线(zhixian)优先，renwu 仅当极近(<150m)时插队（眼前的先做）。
                        // 背景：土地公完成后若纯按距离会导去中期 NPC（马面人 307m/申猴 522m，剧情未触发=空地），
                        // 而实际剧情线是"黑风山大钟"等 zhixian 点。
                        var goal = SelectGoal(pos, targets);
                        A11yLog.Warning($"[GuideToTask] 目标={goal.Name} ({goal.Category}) ({goal.X:F0},{goal.Y:F0},{goal.Z:F0})");
                        // 启动实时路线跟随（NavMesh 寻路 + 持续播报）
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
    /// 任务目标选择：主线（zhixian）优先；renwu 仅当距玩家 &lt;150m 时插队（眼前的先做）。
    /// targets 已按距离升序。返回 null=不应发生（调用前已判空）。
    /// </summary>
    static AreasData.Point? SelectGoal(UnrealEngine.Runtime.FVector pos, List<AreasData.Point> targets)
    {
        AreasData.Point? nearRenwu = null;
        AreasData.Point? zhi = null;
        double nearD = double.MaxValue;
        foreach (var p in targets)
        {
            if (p.Category == "zhixian")
            {
                if (zhi == null) zhi = p;
                continue;
            }
            double dx = p.X - pos.X, dy = p.Y - pos.Y;
            double d = Math.Sqrt(dx * dx + dy * dy);
            if (d < 15000.0 && d < nearD)
            {
                nearD = d;
                nearRenwu = p;
            }
        }
        return nearRenwu ?? zhi ?? targets[0];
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
