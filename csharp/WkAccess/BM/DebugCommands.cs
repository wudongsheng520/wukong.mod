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
    /// 探针（Ctrl+D3）：属性变化连续记录。
    /// 开启后每 100ms 采样玩家全部 Float 属性，任何变化（索引=EBGUAttrFloat 数值）打印
    /// `[AttrProbe] [索引] 旧值 -> 新值`。再按一次停止。
    /// 用途：锁定"棍势"属性——蓄力重击（快速涨满三段再清空）全程记录，涨落的索引即棍势。
    /// </summary>
    static volatile bool _probeRunning;
    static System.Threading.Thread? _probeThread;
    static readonly object _probeLock = new();
    static float[] _probeLast = System.Array.Empty<float>();

    public static void ToggleAttrProbe()
    {
        if (_probeRunning)
        {
            _probeRunning = false;
            _probeThread = null;
            lock (_probeLock) _probeLast = System.Array.Empty<float>();
            A11yLog.Warning("[AttrProbe] === 记录结束 ===");
            return;
        }
        _probeRunning = true;
        _probeThread = new System.Threading.Thread(ProbeLoop)
        {
            IsBackground = true,
            Name = "AttrProbe",
        };
        _probeThread.Start();
        A11yLog.Warning("[AttrProbe] === 开始记录（100ms 采样，蓄力重击/轻击后按 Ctrl+D3 停止）===");
    }

    static void ProbeLoop()
    {
        while (_probeRunning)
        {
            try
            {
                FThreading.RunOnGameThread(ProbeSnapshot);
            }
            catch { }
            System.Threading.Thread.Sleep(100);
        }
    }

    /// <summary>采样一次快照并与上次 diff（游戏线程内执行）。</summary>
    static void ProbeSnapshot()
    {
        try
        {
            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return;
            var attrs = BGU_DataUtil.GetReadOnlyData<b1.BUC_AttrContainer>(player);
            var list = attrs?.FloatAttrs;
            if (list == null) return;

            lock (_probeLock)
            {
                var cur = new float[list.Count];
                for (int i = 0; i < list.Count; i++)
                {
                    try { cur[i] = list[i]; } catch { }
                }
                var last = _probeLast;
                if (last.Length == cur.Length)
                {
                    for (int i = 0; i < cur.Length; i++)
                    {
                        if (System.Math.Abs(cur[i] - last[i]) > 0.01f)
                            A11yLog.Warning($"[AttrProbe] [{i}] {last[i]:F2} -> {cur[i]:F2}");
                    }
                }
                else
                {
                    A11yLog.Warning($"[AttrProbe] 列表长度变化: {last.Length} -> {cur.Length}");
                }
                _probeLast = cur;
            }
        }
        catch { }
    }

    /// <summary>
    /// 探针（Ctrl+D0）：路网寻路测试。
    /// 从玩家位置到最近的 boss/end 点跑 A*，打印路径摘要（长度/节点数/途经点）。
    /// 用途：验证 GridScanner 扫出的路网 + RouteSolver 寻路是否可用。
    /// </summary>
    public static void TestRoute()
    {
        A11yLog.Warning("[TestRoute] 路网寻路测试开始");
        System.Threading.ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                FThreading.RunOnGameThread(() =>
                {
                    try
                    {
                        var player = WkUtils.GetControlledPawn();
                        if (player == null || player.IsDestroyed)
                        {
                            A11yLog.Error("[TestRoute] 玩家无效");
                            return;
                        }
                        var pos = player.GetActorLocation();
                        var map = GameState.CurrentMapName;
                        var loaded = RouteSolver.Load(map);
                        if (!loaded)
                        {
                            A11yLog.Warning($"[TestRoute] 路网未加载（{map}），请先 Ctrl+D8 扫图");
                            A11yTolk.Speak("路网未加载，请先扫描地图", true);
                            return;
                        }
                        AreasData.TryLoad();
                        var targets = AreasData.GetNearby(pos.X, pos.Y, pos.Z, new[] { "boss", "end" }, 3000);
                        if (targets.Count == 0)
                        {
                            A11yLog.Warning("[TestRoute] 3km 内无 boss/end 目标");
                            return;
                        }
                        var goal = targets[0];
                        var r = RouteSolver.FindRoute(pos.X, pos.Y, pos.Z, goal.X, goal.Y, goal.Z);
                        if (!r.Found)
                        {
                            A11yLog.Warning($"[TestRoute] 未找到路径: {r.Error}");
                            A11yTolk.Speak($"未找到到{goal.Name}的路径", true);
                            return;
                        }
                        A11yLog.Warning($"[TestRoute] 目标={goal.Name} ({goal.Category}) 直距={System.Math.Sqrt(System.Math.Pow(goal.X - pos.X, 2) + System.Math.Pow(goal.Y - pos.Y, 2)) / 100f:F0}m 路径长={r.TotalCm / 100f:F0}m 节点={r.NodeIds.Count}");
                        var sb = new System.Text.StringBuilder("[TestRoute] 途经: ");
                        for (int i = 0; i < System.Math.Min(r.NodeIds.Count, 10); i++)
                            sb.Append($"({RouteSolver.NodeX(r.NodeIds[i]):F0},{RouteSolver.NodeY(r.NodeIds[i]):F0}) ");
                        A11yLog.Warning(sb.ToString());
                        A11yTolk.Speak($"到{goal.Name}的路径找到，全长{r.TotalCm / 100f:F0}米", true);
                    }
                    catch (Exception ex)
                    {
                        A11yLog.Error($"[TestRoute] 异常: {ex}");
                    }
                });
            }
            catch { }
        });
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
