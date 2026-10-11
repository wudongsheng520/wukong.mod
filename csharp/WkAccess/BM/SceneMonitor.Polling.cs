using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.A11yMod;
using WkAccess.A11yMod.Patches;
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
                            MouseHoldKeys.TryInit(world);   // J/K 按住注入自己那一条链
                            XInputPoller.TryInitKeyEvents(world);   // 手柄开关键（§四.7·7.3，同一对事件）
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

    static DateTime _lastFsmCheck = DateTime.MinValue;
    /// <summary>全局状态机钩子的命中次数（0 = 一次都没响过 → 每秒巡检照旧跑，绝不出现"没人判场景"）。
    /// 2026-10-12 性能改造 §六·决策 2。</summary>
    static int _fsmHookHits;
    static readonly DateTime _startedAt = DateTime.UtcNow;
    static bool _hookSilentLogged;

    /// <summary>全局状态机"换状态那一刻"（<c>GlobalFsmStatePatch</c> 的后置）→ 当拍重判一次场景。
    /// 这是 2026-10-12 起场景判定的<b>主驱动</b>，替掉原来每秒读一次 FSM 的那支巡检。
    /// <para>还没就绪（事件集/生命期管理器没拿到）时<b>不记命中</b>：让每秒巡检继续兜着，
    /// 直到真的判过一次场景为止。</para></summary>
    public static void NotifyFsmStateChanged()
    {
        if (_lifeTime == null) return;
        ApplyFsmScene();
        if (++_fsmHookHits == 1)
            A11yLog.Info("[SceneMonitor] ✅ 状态机钩子已命中（场景判定改成换状态当拍生效，每秒巡检退居兜底）");
    }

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

        // 教学/技能习得弹窗朗读（2026-08-10）：2026-10-10 性能改造 §四.6·6.1 把全项目唯一那支
        // 无条件常驻的 200ms 表整支删掉——五件事各自改订阅，通用兜底路径改成"页面激活窗口表"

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

        // ── 场景判定（2026-10-12 性能改造 §六·决策 2：改挂"状态切换那一刻"）──
        // 主驱动 = GlobalFsmStatePatch（游戏全局状态机 FreshActiveState 的后置）：
        // 换状态当拍就把新场景写出来，不再等最多 2 秒。
        // 这里的巡检只剩兜底两层：① 钩子没挂上 / 挂上了但一次都没命中 → 保持原来每秒一次；
        // ② 命中过之后 → 退成每 10 秒一次对账（万一哪一版游戏里钩子不再响，最多 10 秒自愈）。
        bool hookAlive = GlobalFsmStatePatch.Mounted && _fsmHookHits > 0;
        if ((now - _lastFsmCheck).TotalSeconds >= (hookAlive ? 10.0 : 1.0))
        {
            _lastFsmCheck = now;
            ApplyFsmScene();
            if (!hookAlive && !_hookSilentLogged && (now - _startedAt).TotalSeconds >= 60.0)
            {
                _hookSilentLogged = true;
                A11yLog.Warning("[SceneMonitor] ⚠ 状态机钩子 60 秒没命中过：场景仍在每秒巡检"
                                + "（挂是挂上了，但那一版游戏里它没响——把日志发我）");
            }
        }

        // 顶页巡检（3 秒）：2026-10-10 性能改造 §四.6·6.4 整支删除——
        // 关页清理改由 Evt_UIActived(active=false) 定向复查，补登记改由
        // GSUIPage 基类私有 OnUIPageConstruct 的后置补丁（GSUIPageConstructPatch）触发
        // （注意不是虚方法 OnUIPageConstructImpl：那个子类不一定会过，见补丁类注释）。
    }

    /// <summary>按当前全局状态机状态判一次场景（原来叫 <c>PollFsmState</c>——它本来就只是"读一次
    /// 状态再映射"，2026-10-12 起由"换状态那一刻"的钩子按需调用，读法一个字没改）。</summary>
    static void ApplyFsmScene()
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
            A11yLog.Warning($"[SceneMonitor] ApplyFsmScene 异常: {ex.Message}");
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

    // ── 顶页巡检（3 秒）的替代品：事件驱动，2026-10-10 §四.6·6.4 ──

    /// <summary>关页定向复查：这一个 pageId 是不是真的不在台面上了，是就摘账。
    /// 判据与原 3 秒巡检逐字相同（<c>GSUIPageOP.PageGraphRawIsUiPageShowIng</c>），
    /// 只是从"每 3 秒把所有开着的页问一遍"换成"谁关了问谁"。</summary>
    internal static void RecheckPageShowing(int pageId)
    {
        try
        {
            var pageOp = GSG.GSPageOP;
            if (pageOp == null) return;
            if (!pageOp.PageGraphRawIsUiPageShowIng(pageId)) GameState.RemovePageSilent(pageId);
        }
        catch { }
    }

    /// <summary>页面构造完成（<c>GSUIPage.OnUIPageConstruct</c> 后置补丁调用，见
    /// <c>A11yMod\Patches\GSUIPageConstruct.cs</c>）：补登记"热重载/页签切换后
    /// <c>Evt_UIActived</c> 没来"的页面。判据与原 3 秒巡检里那段 B1PageCache 查表逐字相同
    /// （C# 类名 → UE 类名 → B1PageCache），只是触发点从"每 3 秒看一次栈顶"
    /// 换成"这一页刚构造出来"。取的是页面自己的 <c>PageID</c>，比原来的"栈顶页 + 查表"更准。</summary>
    public static void NotifyPageConstructed(GSUIPage? page)
    {
        try
        {
            if (page == null || !_gsgAvailable) return;
            var cn = page.GetType().Name;
            var ueName = cn.StartsWith("UI") ? "BUI_" + cn.Substring(2) + "_C" : cn;
            if (B1PageCache.TryGetPageId(ueName, out var pid) && !GameState.VisiblePages.Contains(pid))
            {
                GameState.SetPageActive(pid, true);
                A11yLog.Debug($"[SceneMonitor] 页面构造补登记: {cn} (ID={pid})");
            }
        }
        catch { }
    }
}
