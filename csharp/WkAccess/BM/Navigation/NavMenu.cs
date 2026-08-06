using System.Collections.Generic;
using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.A11yMod;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 导航菜单（长按左光标）：
/// 长按左光标 → 列出 500 米内所有导航点（土地庙/打坐/Boss/头目），上下键选择，A 确认，
/// 之后每次短按左光标播报与目标的方向距离（持续导航）。B 键或再次长按退出。
/// </summary>
public static class NavMenu
{
    /// <summary>模式机：Selecting 仅用于坐标菜单（左键）。锁定不占模式——三个锁定槽完全独立。</summary>
    public enum Mode { Idle, Selecting }

    public static Mode CurrentMode { get; private set; } = Mode.Idle;

    static NavMenu()
    {
        // 到达目标 → 自动解锁对应锁定槽（跟随线程触发，纯内存赋值安全）
        RouteFollower.Arrived += name =>
        {
            if (_landmarkLock != null && _landmarkLock.Name == name) _landmarkLock = null;
            else if (_interactLock != null && _interactLock.Name == name) _interactLock = null;
        };
    }

    public class NavPoint
    {
        public string Name = "";
        public float X, Y, Z;
        public AActor? Actor;   // 动态目标（怪物/Boss）实时跟踪用
        public int InteractCounterAtLock = -1;   // 交互物锁定时的交互计数（-1=非交互物锁定）
    }

    static readonly List<NavPoint> _candidates = new();
    static int _sel;
    public const double NavRadius = 250.0;   // 坐标菜单列出范围（米，用户定稿：250 米）

    // ── 三个独立锁定槽（互不冲突：长按哪里锁定，就长按哪里解锁）──
    static NavPoint? _landmarkLock;   // 左键：坐标（土地庙/打坐等）
    static NavPoint? _enemyLock;      // 下键：怪物/Boss
    static NavPoint? _interactLock;   // LT：交互物

    public static bool IsLandmarkLocked => _landmarkLock != null;
    public static bool IsEnemyLocked => _enemyLock != null;
    public static bool IsInteractLocked => _interactLock != null;

    // ── XInputPoller 事件入口（均已在游戏线程）─────────────────

    /// <summary>教学序章地图（打二郎神）：导航全部静默透传，不干扰教学引导。</summary>
    static bool TutorialBlocked()
    {
        if (!GameState.IsTutorialMap) return false;
        A11yLog.Debug("[NavMenu] 守卫: 教学序章地图，导航静默");
        return true;
    }

    /// <summary>长按左光标：建筑已锁定→解锁（并停跟随）；否则锁定刚播报的建筑（土地庙/打坐点）。</summary>
    public static void OnLeftLongPress()
    {
        if (TutorialBlocked()) return;
        if (CurrentMode == Mode.Selecting)
        {
            Exit("退出导航");
            return;
        }
        if (_landmarkLock != null)
        {
            _landmarkLock = null;
            RouteFollower.Stop();
            Speak("已解锁");
            return;
        }
        LockBuilding();
    }

    /// <summary>长按上光标：Selecting→退出菜单；建筑已锁定→解锁（并停跟随）；Idle→打开建筑坐标菜单（罗列附近土地庙/打坐点）。</summary>
    public static void OnUpLongPress()
    {
        if (TutorialBlocked()) return;
        if (CurrentMode == Mode.Selecting)
        {
            Exit("退出导航");
            return;
        }
        if (_landmarkLock != null)
        {
            _landmarkLock = null;
            RouteFollower.Stop();
            Speak("已解锁");
            return;
        }
        OpenMenu();
    }

    /// <summary>锁定刚播报的建筑（长按左十字）。</summary>
    static void LockBuilding()
    {
        var t = EnvironmentScanner.LastSpokenBuilding;
        if (t == null)
        {
            Speak("没有可锁定的建筑");
            return;
        }
        _landmarkLock = new NavPoint
        {
            Name = t.Name,
            X = t.Position.X,
            Y = t.Position.Y,
            Z = t.Position.Z,
            Actor = t.Actor,
        };
        A11yLog.Debug($"[NavMenu] 锁定建筑: {t.Name}");
        Speak($"已锁定，{t.Name}");
        // 锁定即启动 AI 完整跟随（弯道/进度/偏离/到达，起步播全长）
        RouteFollower.StartFollowTo(t.Name, t.Position.X, t.Position.Y, t.Position.Z);
    }

    /// <summary>长按下光标：怪物已锁定→解锁；否则锁定刚播报的怪物/Boss。</summary>
    public static void OnDownLongPress()
    {
        if (TutorialBlocked()) return;
        if (_enemyLock != null)
        {
            _enemyLock = null;
            Speak("已解锁");
            return;
        }
        LockEnemy();
    }

    /// <summary>长按 LT：交互物已锁定→解锁（并停跟随）；否则锁定刚播报的交互物。</summary>
    public static void OnInteractLongPress()
    {
        if (TutorialBlocked()) return;
        if (_interactLock != null)
        {
            _interactLock = null;
            RouteFollower.Stop();
            Speak("已解锁");
            return;
        }
        LockInteract();
    }

    /// <summary>锁定刚播报的怪物/Boss（长按下十字）。</summary>
    static void LockEnemy()
    {
        var t = EnvironmentScanner.LastSpokenEnemy;
        if (t == null)
        {
            Speak("请先短按选择目标");
            return;
        }
        var actor = t.Actor;
        if (actor != null && actor.IsDestroyed)
        {
            Speak("目标已消失");
            return;
        }
        _enemyLock = new NavPoint
        {
            Name = t.Name,
            X = t.Position.X, Y = t.Position.Y, Z = t.Position.Z,
            Actor = actor,
        };
        A11yLog.Debug($"[NavMenu] 锁定怪物: {_enemyLock.Name}");
        Speak("已锁定");
    }

    /// <summary>锁定刚播报的交互物（长按 LT）。</summary>
    static void LockInteract()
    {
        var t = EnvironmentScanner.LastSpokenInteract;
        if (t == null)
        {
            Speak("请先短按选择目标");
            return;
        }
        var actor = t.Actor;
        if (actor != null && actor.IsDestroyed)
        {
            Speak("目标已消失");
            return;
        }
        _interactLock = new NavPoint
        {
            Name = t.Name,
            X = t.Position.X, Y = t.Position.Y, Z = t.Position.Z,
            Actor = actor,
        };
        // 记录锁定时的交互计数：打开/拾取后计数变化 → 自动解锁
        try
        {
            var idata = BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(actor);
            if (idata != null) _interactLock.InteractCounterAtLock = idata.InteractCounter;
        }
        catch { }
        A11yLog.Debug($"[NavMenu] 锁定交互物: {_interactLock.Name} (InteractCounter={_interactLock.InteractCounterAtLock})");
        Speak("已锁定");
        // 锁定即启动 AI 完整跟随（弯道/进度/偏离/到达，起步播全长）
        RouteFollower.StartFollowTo(t.Name, t.Position.X, t.Position.Y, t.Position.Z);
    }

    /// <summary>锁定目标主动巡检（XInputPoller 周期性调用，游戏线程）：三个锁定槽各自检查死亡/被交互 → 自动解锁。</summary>
    public static void PollLockedTarget()
    {
        try
        {
            PollSlot(_landmarkLock, kind: "坐标");
            PollSlot(_enemyLock, kind: "怪物");
            PollSlot(_interactLock, kind: "交互物");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[NavMenu] 锁定巡检异常: {ex.Message}");
        }
    }

    static void PollSlot(NavPoint? t, string kind)
    {
        if (t == null || t.Actor == null) return;   // 静态坐标目标（土地庙等）：无自动解锁
        try
        {
            var actor = t.Actor;
            if (actor.IsDestroyed)
            {
                UnlockSlot(t);
                Speak($"{t.Name}已消失");
                return;
            }
            var bar = BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(actor);
            if (bar != null)
            {
                if (bar.IsDead)
                {
                    UnlockSlot(t);
                    Speak("目标已被击败");
                    return;
                }
            }
            else
            {
                var idata = BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(actor);
                bool interacted = false;
                if (idata == null)
                {
                    // 交互物：被交互后数据组件消失（拾取类可能直接销毁，已在上方 IsDestroyed 覆盖）
                    interacted = true;
                }
                else if (t.InteractCounterAtLock >= 0 && idata.InteractCounter != t.InteractCounterAtLock)
                {
                    // 宝箱/常驻类：打开后组件还在，靠交互计数变化识别
                    interacted = true;
                }
                else
                {
                    // 采集物/宝箱：被采集/打开后 Actor 被隐藏到远处（位置偏离锁定点），其余信号不变
                    var type = idata.InteractiveUnitCommDesc?.InteractType;
                    if (type is EInteractType.Collection or EInteractType.StandardObj or EInteractType.StrangeBox)
                    {
                        var p = actor.GetActorLocation();
                        double dx = p.X - t.X, dy = p.Y - t.Y;
                        if (System.Math.Sqrt(dx * dx + dy * dy) / 100.0 > 50.0) interacted = true;
                    }
                }
                if (interacted)
                {
                    A11yLog.Info($"[NavMenu] 交互物自动解锁: {t.Name} (类型={(idata?.InteractiveUnitCommDesc?.InteractType).ToString()})");
                    UnlockSlot(t);
                    Speak("该物品已交互，解锁");
                }
            }
        }
        catch { }
    }

    /// <summary>按引用解锁对应锁定槽。</summary>
    static void UnlockSlot(NavPoint? t)
    {
        if (t == null) return;
        if (_landmarkLock == t) _landmarkLock = null;
        if (_enemyLock == t) _enemyLock = null;
        if (_interactLock == t) _interactLock = null;
    }

    /// <summary>未锁定双击左键：播报最近建筑的直线方位+距离（到达后精确定位，不用循环从头听）。</summary>
    public static void OnLeftDoublePress()
    {
        if (TutorialBlocked()) return;
        if (CurrentMode == Mode.Selecting)
        {
            SpeakCurrent();
            return;
        }
        if (_landmarkLock != null)
        {
            // 锁定中双击 = 路线偏移引导
            RouteFollower.SpeakHeadingGuide();
            return;
        }
        // 取消挂起的循环播报（旧叮/延迟 TTS 会顶掉本播报）
        EnvironmentScanSpeaker.CancelPendingAnnounce();
        var list = EnvironmentScanner.ScanBuildings();
        if (list.Count == 0)
        {
            Speak("附近没有建筑");
            return;
        }
        var t = list[0];   // 近→远排序，第一个 = 最近
        var dir = EnvironmentScanner.AzimuthToWord(t.Azimuth);
        var text = EnvironmentScanner.FormatAliveTarget(t.Name, -1f, dir, t.Distance);
        A11yLog.Info($"[NavMenu] 双击最近建筑: {text}");
        // 完整播报流程：叮（最近建筑方位）+ 延迟 TTS，方位与语音一致
        EnvironmentScanSpeaker.SpeakTarget(t);
    }

    /// <summary>短按左光标：Selecting→重播当前项；坐标已锁定→路线偏移引导；Idle→建筑循环播报。</summary>
    public static void OnShortPress()
    {
        if (CurrentMode == Mode.Selecting)
        {
            SpeakCurrent();
            return;
        }
        if (_landmarkLock != null)
        {
            // 已锁定建筑（跟随中）：相机朝向相对路线的偏移引导（偏左/偏右/走反/直行）
            RouteFollower.SpeakHeadingGuide();
            return;
        }
        EnvironmentScanSpeaker.OnBuildingScanKey();
    }

    /// <summary>锁定中短按 LT：路线偏移引导（跟随中）。</summary>
    public static void SpeakInteractLocked()
    {
        RouteFollower.SpeakHeadingGuide();
    }

    /// <summary>锁定中短按下键：播报锁定怪物/Boss 导航。</summary>
    public static void SpeakEnemyLocked() => SpeakTarget(_enemyLock);

    /// <summary>菜单上键（仅 Selecting）。</summary>
    public static void OnUp()
    {
        if (CurrentMode != Mode.Selecting) return;
        _sel = (_sel - 1 + _candidates.Count) % _candidates.Count;
        SpeakCurrent();
    }

    /// <summary>菜单下键（仅 Selecting）。</summary>
    public static void OnDown()
    {
        if (CurrentMode != Mode.Selecting) return;
        _sel = (_sel + 1) % _candidates.Count;
        SpeakCurrent();
    }

    /// <summary>确认键（仅 Selecting）：锁定选中的坐标（左键槽）并启动 AI 跟随。</summary>
    public static void OnConfirm()
    {
        if (CurrentMode != Mode.Selecting || _candidates.Count == 0) return;
        _landmarkLock = _candidates[_sel];
        _candidates.Clear();
        _sel = 0;
        CurrentMode = Mode.Idle;
        A11yLog.Debug($"[NavMenu] 锁定坐标: {_landmarkLock.Name}");
        Speak($"已锁定，{_landmarkLock.Name}");
        RouteFollower.StartFollowTo(_landmarkLock.Name, _landmarkLock.X, _landmarkLock.Y, _landmarkLock.Z);
    }

    // ── 内部实现 ──────────────────────────────────────────────

    static void OpenMenu()
    {
        try
        {
            var playerPos = WkUtils.GetControlledPawn()?.GetActorLocation();
            if (playerPos == null)
            {
                Speak("无法获取玩家位置");
                return;
            }

            _candidates.Clear();
            var seen = new HashSet<(int, int)>();

            // 坐标菜单：只用游戏实时 actor（areas.json 静态坐标已全部弃用——社区老数据错位）
            foreach (var actor in WorldEntityScanner.GetLandmarkActors())
            {
                try
                {
                    if (actor == null || actor.IsDestroyed) continue;
                    var pos = actor.GetActorLocation();
                    double dx = pos.X - playerPos.Value.X;
                    double dy = pos.Y - playerPos.Value.Y;
                    double dist = System.Math.Sqrt(dx * dx + dy * dy) / 100.0;
                    if (dist > NavRadius) continue;
                    var key = ((int)(pos.X / 500), (int)(pos.Y / 500));
                    if (!seen.Add(key)) continue;
                    _candidates.Add(new NavPoint { Name = "土地庙", X = pos.X, Y = pos.Y, Z = pos.Z });
                }
                catch { }
            }

            if (_candidates.Count == 0)
            {
                Speak("两百五十米内没有可导航点");
                return;
            }
            _sel = 0;
            CurrentMode = Mode.Selecting;
            A11yLog.Debug($"[NavMenu] 坐标菜单打开: {_candidates.Count} 项");
            Speak($"坐标选择，共{_candidates.Count}项");
            SpeakCurrent();
        }
        catch (System.Exception ex)
        {
            A11yLog.Error($"[NavMenu] 打开菜单异常: {ex.Message}");
            Exit("菜单打开失败");
        }
    }

    static void SpeakCurrent()
    {
        if (_candidates.Count == 0) return;
        var p = _candidates[_sel];
        var playerPos = WkUtils.GetControlledPawn()?.GetActorLocation();
        double dist = 0;
        float hpPct = -1f;
        if (playerPos != null)
        {
            float tx = p.X, ty = p.Y;
            if (p.Actor != null && !p.Actor.IsDestroyed)
            {
                var pos = p.Actor.GetActorLocation();
                tx = pos.X; ty = pos.Y;
                // 活物目标（怪物/Boss）实时读血量百分比
                var bar = BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(p.Actor);
                if (bar != null) hpPct = bar.BloodBarPercent * 100f;
            }
            double dx = tx - playerPos.Value.X, dy = ty - playerPos.Value.Y;
            dist = System.Math.Sqrt(dx * dx + dy * dy) / 100.0;
        }
        // 选择项格式：第X项，名字，血量%，距离米（不带方位，选目标不需要）
        var text = $"第{_sel + 1}项，{EnvironmentScanner.FormatAliveTarget(p.Name, hpPct, null, dist)}";
        Speak(text);
    }

    /// <summary>导航播报：锁定目标的方向/距离/血量（近距 HRTF 叮）。各锁定槽短按各自键调用。</summary>
    static void SpeakTarget(NavPoint? target)
    {
        if (target == null) return;
        var playerPos = WkUtils.GetControlledPawn()?.GetActorLocation();
        if (playerPos == null)
        {
            Speak("无法获取玩家位置");
            return;
        }

        // 动态目标（怪物/Boss）：实时取位置，死亡/消失则提示（解锁由 PollLockedTarget 巡检处理）
        double tx = target.X, ty = target.Y, tz = target.Z;
        float hpPct = -1f;
        if (target.Actor != null)
        {
            if (target.Actor.IsDestroyed)
            {
                Speak("目标已消失");
                return;
            }
            var bar = BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(target.Actor);
            if (bar != null)
            {
                if (bar.IsDead)
                {
                    Speak("目标已被击败");
                    return;
                }
                hpPct = bar.BloodBarPercent * 100f;
            }
            var p = target.Actor.GetActorLocation();
            tx = p.X; ty = p.Y; tz = p.Z;
        }

        double dx = tx - playerPos.Value.X;
        double dy = ty - playerPos.Value.Y;
        double dist = System.Math.Sqrt(dx * dx + dy * dy) / 100.0;
        double az = CalcAzimuth(playerPos.Value, (float)tx, (float)ty);
        var dir = EnvironmentScanner.AzimuthToWord(az);
        var text = EnvironmentScanner.FormatAliveTarget(target.Name, hpPct, dir, dist);

        // 近距播 HRTF 方位"叮"（靠近目标时听声辩位；远处只播报文字）
        if (SpatialBeep.IsReady && dist < 100)
        {
            var targetPos = new FVector((float)tx, (float)ty, (float)tz);
            SpatialBeep.Play(az, dist);
            System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    while (sw.ElapsedMilliseconds < 900)
                    {
                        double a = EnvironmentScanner.RecalcAzimuth(targetPos);
                        SpatialBeep.UpdateAzimuth(a, dist);
                        System.Threading.Thread.Sleep(50);
                    }
                }
                catch { }
            });
        }

        // 停顿后播报文字（游戏线程）
        System.Threading.Tasks.Task.Run(async () =>
        {
            try
            {
                await System.Threading.Tasks.Task.Delay(300);
                FThreading.RunOnGameThread(() => Speak(text));
            }
            catch { }
        });
    }

    static double CalcAzimuth(FVector playerPos, float tx, float ty)
    {
        double dx = tx - playerPos.X;
        double dy = ty - playerPos.Y;
        double az = System.Math.Atan2(dy, dx) * 180.0 / System.Math.PI;
        double yaw = GetPlayerYaw();
        double rel = az - yaw;
        rel = ((rel % 360) + 360) % 360;
        return rel;
    }

    static double GetPlayerYaw()
    {
        try
        {
            var world = WkUtils.GetWorld();
            var controller = UGSE_EngineFuncLib.GetFirstLocalPlayerController(world);
            if (controller == null) return 0;
            return controller.GetControlRotation().Yaw;
        }
        catch { return 0; }
    }

    static void Exit(string msg)
    {
        CurrentMode = Mode.Idle;
        _candidates.Clear();
        A11yLog.Debug($"[NavMenu] 退出: {msg}");
        Speak(msg);
    }

    static void Speak(string text)
    {
        try
        {
            A11yTolk.Speak(text, interrupt: true);
        }
        catch (System.Exception ex)
        {
            A11yLog.Error($"[NavMenu] 播报异常: {ex.Message}");
        }
    }
}
