using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.A11yMod;
using WkAccess.BM.Battle;
using WkAccess.BM.Navigation;
using WkAccess.BM.UI;
using System.Threading;

namespace WkAccess.BM;

public static partial class SceneMonitor
{
    static Timer? _fallbackTimer;
    static bool _timerStarted;

    public static void StartFallbackTimer()
    {
        if (_timerStarted) return;
        _timerStarted = true;
        _fallbackTimer = new Timer(_ =>
        {
            try
            {
                FThreading.RunOnGameThread(() =>
                {
                    if (!_eventsSubscribed)
                    {
                        var world = WkUtils.GetWorld();
                        if (world != null)
                        {
                            TryInit(world);
                            // 键盘按键事件（2026-10-10 §四.7·7.1）：世界还没起来时 Start 那一次订不上，
                            // 这里补订；换图/新 GameInstance 后事件集换对象，TryInit 内部按引用比对重订
                            KeyboardPoller.TryInit(world);
                            MouseHoldKeys.TryInit(world);   // J/K 按住注入（§四.7·7.2，同一对事件）
                        }
                    }
                    OnTick(1.0f);
                });
            }
            catch (Exception ex)
            {
                A11yLog.Warning($"[SceneMonitor] 定时器回调异常: {ex.Message}");
            }
        }, null, 5000, 2000);
        A11yLog.Debug("[SceneMonitor] ⏱ 后备定时器已启动 (间隔 2s)");
    }

    static DateTime _lastUiCheck = DateTime.MinValue;
    static DateTime _lastFsmCheck = DateTime.MinValue;
    /// <summary>上次记录的未知顶层页面类名（去重，防轮询刷屏）。</summary>
    static string? _lastUnknownTop;

    public static void OnTick(float deltaTime)
    {
        // 滑块界面检测（亮度调整）：2026-10-10 性能改造删掉这里的 Poll——
        // 改由 UIInitSetting.ShowBriAnim / ShowPbSettingAnim 两个后置补丁驱动（§四.6·6.3）
        // 页面提示检测（用户协议等固定流程页的进入播报）
        PageHintDetector.Poll();

        // 学习天赋页详情播报（进入时朗读面板内容）
        LearnTalentAnnouncer.Poll();

        // 弹窗引导自动朗读：2026-10-10 性能改造删掉这里的 Poll——
        // 改挂 UIGuidePopbox.UpdatePageContent 后置（正文刚写完就念，晚绑定不用再等，§四.6·6.2）

        // 教学/技能习得弹窗朗读（热重载兜底，2026-08-10）
        PopupSpeaker.Poll();

        // 土地庙商店页朗读（2026-08-11）：2026-10-10 性能改造删掉这里的 Poll——
        // 那支 200ms 表改成订 prop（ShopType/SecTabIdx/确认页 Goods|Num），见 §四.8

        // 土地庙拾遗=精魂收集 / 兵器铸造 / 装备铸造 / 精魂强化 / 根器（2026-10-10 性能改造 §四.6·6.5）：
        // 这五支 Poll 六改后只剩"补登记/收摊"（只比一个类名字符串），登记主线是各自的
        // Evt_UIActived 与页面构造钩子 → 从 2 秒节拍里整支摘掉

        // 种植页朗读（2026-09-10）：2026-10-10 性能改造删掉这里的 Poll——
        // 那支 100 ms 表不读任何 prop，结构自检 + 页名补播已改成进页时的一次性动作（§四.8）

        // 土地庙炼精=精魂强化页朗读（2026-08-16）：2026-10-10 起 Poll 已删（见上一条注释）

        // 炼丹-药方/炼丹主页朗读（2026-08-18）：2026-10-10 性能改造删掉这里的 Poll——
        // 那支 200ms 表改成订 TargetRecipeItem 的 prop（CanInput/ItemId/Num），
        // "属性提升"展示改钩 VIDropSpecial.UpdateContent，见 §四.8

        // 通关结算/章节奖励页朗读（2026-08-14）：⚠ 这一支 2 秒档**必须保留**——
        // 实测该页收不到 Evt_UIActived，位置判断只能靠它（见计划 §四.3 必须保留第 6 条）
        ChapterAwardAnnouncer.Poll();

        // Boss 挑战结算页（复战/连战，2026-10-08 用户报「连战打完停在结算页一声不吭」）
        BossRushSettlementAnnouncer.Poll();

        // 根器页朗读（2026-08-15）：2026-10-10 起 Poll 已删（见上一条注释）

        // 通用确认弹窗朗读（热重载兜底，2026-09-30）：重载时弹窗已经开着也能补念
        ConfirmSpeaker.Poll();

        // 原生坐标库收集（2026-08-13）：2 秒节流枚举当前场景土地庙坐标入库
        RebirthPointLibrary.PollCollect();

        // 版本谢礼界面格子物品朗读：2026-10-08 五改**移除**（原来这里是 2 秒兜底 Poll，
        // 页内还挂着 120ms 定时器）。现在改挂游戏自己的格子选中回调，见 EditionAwardPatch。

        // 键盘按键事件订阅对账（2026-10-10 §四.7·7.1）：换图/新 GameInstance 后事件集换对象，
        // 靠 TryInit 的引用比对重订；顺带在还没订上时重试（不产生任何引擎往返）

        // 敌人名字表（CardDesc 等）独立尝试加载，内部防重
        try
        {
            EnemyTracker.EnsureNameTables();
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[SceneMonitor] EnemyTracker 初始化失败: {ex.Message}");
        }

        // 战斗伤害事件监听（BBC 事件）独立尝试初始化，内部防重
        try
        {
            var world = WkUtils.GetWorld();
            if (world != null) BattleDamageMonitor.TryInit(world);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[SceneMonitor] BattleDamageMonitor 初始化失败: {ex.Message}");
        }

        // 攻击预警信号探针（Phase 0：全局起手/命中 + 单位级预警事件订阅，纯日志）
        try
        {
            var world = WkUtils.GetWorld();
            if (world != null) AttackAlertMonitor.TryInit(world);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[SceneMonitor] AttackAlertMonitor 初始化失败: {ex.Message}");
        }

        // 战斗状态轮询（2026-08-21；2026-10-07 起**不再挡任何按键**，只维护"现在算不算一场战斗"）：
        // 内部 1 秒节流，结果供筋斗云闸门（CloudMoveGate）、进/出战斗日志、
        // 战斗追踪（CombatTracker，它自己另有 3 秒定时器，只读 IsActive）三处用
        // （2026-10-08 前还有 NavMenu 那条锁怪雷达，雷达当天撤掉，需求改由战斗追踪承担）
        CombatGate.Poll();

        // 提示音播报（2026-09-27 捞回，原本 2026-09-21）：内部 1 秒节流，只做"维持经验绑定订阅"一件事
        SoundHintSpeaker.Tick();

        // 剧情 CG 状态（2026-09-18）：订阅游戏电影事件（开始/结束），失败下轮重试；内部防重
        try
        {
            var world = WkUtils.GetWorld();
            if (world != null) CgSpeaker.TryInit(world);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[SceneMonitor] CgSpeaker 初始化失败: {ex.Message}");
        }
        CgSpeaker.Poll();   // 超时兜底（内部 15 秒节流）：结束事件漏发时不至于把导航永久静默

        // 击败播报（2026-09-04 事件驱动）：订阅原生被击杀事件，无需轮询
        try
        {
            var world = WkUtils.GetWorld();
            if (world != null) DefeatSpeaker.TryInit(world);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[SceneMonitor] DefeatSpeaker 异常: {ex.Message}");
        }

        if (!_eventsSubscribed)
        {
            try
            {
                var world = WkUtils.GetWorld();
                if (world != null) TryInit(world);
            }
            catch (Exception ex)
            {
                A11yLog.Warning($"[SceneMonitor] OnTick 获取 World 失败: {ex.Message}");
            }
        }

        if (!_eventsSubscribed && _lifeTime == null) return;

        var now = DateTime.UtcNow;

        if ((now - _lastFsmCheck).TotalSeconds >= 1.0)
        {
            _lastFsmCheck = now;
            PollFsmState();
        }

        if ((now - _lastUiCheck).TotalSeconds >= 3.0)
        {
            _lastUiCheck = now;
            PollUiPages();
        }
    }

    static void PollFsmState()
    {
        try
        {
            if (_lifeTime == null) return;

            if (_lifeTime.IsInFSMState(SGI_Global.MainMenu))
                UpdateScene(GameState.GameScene.MainMenu);
            else if (_lifeTime.IsInFSMState(SGI_Global.InBattleStandAlone))
            {
                UpdateScene(GameState.GameScene.InGame);
                TryBackfillMapName();
            }
            else if (_lifeTime.IsInFSMState(SGI_Global.WaitGameStart))
                UpdateScene(GameState.GameScene.Startup);
            else if (_lifeTime.IsInFSMState(SGI_Global.WXLogin))
                UpdateScene(GameState.GameScene.LogIn);
            else if (_lifeTime.IsInTravelLevel())
                UpdateScene(GameState.GameScene.Loading);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[SceneMonitor] PollFsmState 异常: {ex.Message}");
        }
    }

    /// <summary>
    /// 后备补地图名：教学关卡（新游戏流程）不触发 PreLoadMap 事件，
    /// 从世界对象直接读关卡包名（如 MGD_PersistentLevel），保证教学守卫（IsTutorialMap）生效。
    /// </summary>
    static void TryBackfillMapName()
    {
        try
        {
            if (!string.IsNullOrEmpty(GameState.CurrentMapName)) return;
            var world = WkUtils.GetWorld();
            if (world == null) return;
            string? name = null;
            try { name = world.GetOutermost()?.GetName(); } catch { }
            if (string.IsNullOrEmpty(name) || name.IndexOf("Transient", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                name = world.GetName();
            }
            if (string.IsNullOrEmpty(name)) return;
            GameState.SetMapName(name);
            A11yLog.Info($"[SceneMonitor] 后备读取地图名: {name}");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[SceneMonitor] 后备地图名读取异常: {ex.Message}");
        }
    }

    static void PollUiPages()
    {
        if (!_gsgAvailable) return;

        GSUIPageOP? pageOp;
        try
        {
            pageOp = GSG.GSPageOP;
            if (pageOp == null) return;
        }
        catch
        {
            return;
        }

        foreach (var pageId in GameState.VisiblePages.ToList())
        {
            try
            {
                if (!pageOp.PageGraphRawIsUiPageShowIng(pageId))
                    GameState.RemovePageSilent(pageId);
            }
            catch
            {
                // 单个页面查询异常不影响其他页面
            }
        }

        // 兜底补充（2026-08-10 修复）：热重载/页签切换后 Evt_UIActived 可能不触发，
        // 顶层页面不在 VisiblePages → 输入守卫失效（修行页方向键误触发怪物扫描"附近没有怪物"）。
        // 主路径是 BagTabAnnouncer 分类切换即时注册；这里兜底异常场景（3 秒周期）。
        try
        {
            var top = GSG.UIMgr?.GetStackTopUIPage();
            if (top == null) return;

            // 未知页面记录（新弹窗排查，2026-08-10）：不在已识别列表 → Info 日志；
            // 与上次记录不同才打，防 3 秒轮询刷屏
            var topId = top.PageID;
            if (!_knownPages.Contains((EnPageID)topId))
            {
                var topCn = top.GetType().Name;
                if (topCn != _lastUnknownTop)
                {
                    _lastUnknownTop = topCn;
                    A11yLog.Info($"[SceneMonitor] 🔔 轮询发现未知顶层页面: {topCn} (ID={topId}) ← 新弹窗候选");
                }
            }

            var cn = top.GetType().Name;
            // C# 类名（UITalentMain）→ UE 类名（BUI_TalentMain_C），直接匹配 B1PageCache 映射表
            var ueName = cn.StartsWith("UI") ? "BUI_" + cn.Substring(2) + "_C" : cn;
            if (B1PageCache.TryGetPageId(ueName, out var pid) && !GameState.VisiblePages.Contains(pid))
            {
                GameState.SetPageActive(pid, true);
                A11yLog.Debug($"[SceneMonitor] 轮询补充页面: {cn} (ID={pid})");
            }
        }
        catch
        {
            // 兜底补充失败不影响主流程
        }
    }
}
