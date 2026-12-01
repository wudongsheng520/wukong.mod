using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using WkAccess.A11y;
using WkAccess.BM;
using WkAccess.BM.Navigation;

namespace WkAccess.A11yMod;

/// <summary>
/// 环境扫描播报编排：右键=交互物循环，下十字=怪物/Boss 循环。
/// 每次按键：重扫 → 播当前指针目标（HRTF 方位"叮" → 停顿 → TTS 名字）→ 指针步进（循环）。
/// 叮响期间每帧重算方位角（玩家转视角声音跟着动 = 转向确认）。
/// </summary>
public static class EnvironmentScanSpeaker
{
    /// <summary>播报代际（2026-08-11 扫描防顶替；2026-08-30 全 mod 共用改名 SpeechGen）：
    /// 每次扫描/导航播报自增；叮声循环/延迟播报任务捕获自己的代际，执行时发现
    /// "我已不是最新一次"（新扫描顶替/连按/双击取消）或 mod 已卸载 → 立刻闭嘴，
    /// 防叮声方位被旧扫描劫持、防延迟播报顺序错乱、防卸载后残留任务开口。</summary>
    public static volatile int SpeechGen;

    /// <summary>mod 生命周期标志：DeInit 置 false，残留后台任务据此退出。</summary>
    static volatile bool _alive = true;

    /// <summary>mod 重载/卸载时调用（ModMain.DeInit）。</summary>
    public static void Stop() => _alive = false;

    /// <summary>mod 初始化时调用（ModMain.Init）——热重载程序集复用静态字段，必须复位。</summary>
    public static void SetAlive() => _alive = true;

    /// <summary>取消当前扫描/导航播报（2026-08-30 双击传送时调用）：
    /// 作废所有挂起的延迟语音 + 立刻停掉正在响的叮声，
    /// 避免"第一下单击的叮声/念词"和"第二下双击的传送询问"打架。</summary>
    public static void CancelCurrentScan()
    {
        SpeechGen++;          // 作废挂起的延迟语音（扫描/朝向引导/锁定目标播报都校验它）
        SpatialBeep.Stop();   // 停掉正在响的叮声
    }

    /// <summary>右键：交互物循环（正向）。</summary>
    /// <param name="fromKeyboard">true = 这次是键盘键（O/U/I 与 Shift+…）进来的。只影响日志里那句"手柄/键盘"
    /// ——2026-10-03 加：日志文件最低级别是 Info（`ModMain` 里定的），原来的 Debug 触发日志根本写不进文件，
    /// 用户报"按了没反应"时无法分辨是手柄按的还是键盘按的。</param>
    public static void OnInteractScanKey(bool fromKeyboard = false) => ScanOnce(ScanKind.Interact, false, fromKeyboard);

    /// <summary>键盘 Shift+O：交互物反向循环（往回翻，2026-10-03 用户键位表）。</summary>
    public static void OnInteractScanKeyBack(bool fromKeyboard = false) => ScanOnce(ScanKind.Interact, true, fromKeyboard);

    /// <summary>下十字：怪物/Boss 循环（正向）。</summary>
    public static void OnEnemyScanKey(bool fromKeyboard = false) => ScanOnce(ScanKind.Enemy, false, fromKeyboard);

    /// <summary>键盘 Shift+I：怪物反向循环（往回翻）。</summary>
    public static void OnEnemyScanKeyBack(bool fromKeyboard = false) => ScanOnce(ScanKind.Enemy, true, fromKeyboard);

    /// <summary>左十字：建筑（土地庙/打坐点）循环（正向）。</summary>
    public static void OnBuildingScanKey(bool fromKeyboard = false) => ScanOnce(ScanKind.Building, false, fromKeyboard);

    /// <summary>键盘 Shift+U：建筑反向循环（往回翻）。</summary>
    public static void OnBuildingScanKeyBack(bool fromKeyboard = false) => ScanOnce(ScanKind.Building, true, fromKeyboard);

    /// <summary>三类扫描共用的编排（2026-10-03 从三段重复代码抽出来，顺手加反向）：
    /// 守卫 → 重扫 → 指针步进（正向/反向）→ 播报（HRTF 叮 + 名字）。
    /// 正向那三条与抽出前逐字等价：同样的空列表提示语、同样的异常兜底。
    /// 触发那行日志升到 Info 并写明"手柄/键盘"：这是排查"键到底到没到 mod"的第一证据
    /// （Info 以上才写文件，见 <see cref="ModMain"/> 里 A11yLog.Init 的 fileMinLevel）。</summary>
    static void ScanOnce(ScanKind kind, bool reverse, bool fromKeyboard)
    {
        string tag = kind == ScanKind.Enemy ? "怪物" : kind == ScanKind.Building ? "建筑" : "交互物";
        A11yLog.Info($"[EnvScan] {tag}扫描触发（{(reverse ? "反向" : "正向")}，{(fromKeyboard ? "键盘" : "手柄")}）");
        if (!CanScan()) return;
        try
        {
            int count;
            ScanTarget? t;
            if (kind == ScanKind.Interact)
            {
                count = EnvironmentScanner.ScanInteractables().Count;
                t = reverse ? EnvironmentScanner.PrevInteractTarget() : EnvironmentScanner.NextInteractTarget();
            }
            else if (kind == ScanKind.Enemy)
            {
                count = EnvironmentScanner.ScanEnemies().Count;
                t = reverse ? EnvironmentScanner.PrevEnemyTarget() : EnvironmentScanner.NextEnemyTarget();
            }
            else
            {
                count = EnvironmentScanner.ScanBuildings().Count;
                t = reverse ? EnvironmentScanner.PrevBuildingTarget() : EnvironmentScanner.NextBuildingTarget();
            }
            A11yLog.Debug($"[EnvScan] {tag}扫描到 {count} 个");
            if (count == 0)
            {
                A11yTolk.Speak(kind == ScanKind.Interact ? "附近没有可交互物品"
                                : kind == ScanKind.Enemy ? "附近没有怪物" : "附近没有建筑", interrupt: true);
                return;
            }
            if (t == null) return;
            SpeakTarget(t, kind);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[EnvScan] {tag}扫描异常: {ex.Message}");
        }
    }

    /// <summary>会阻挡扫描的输入型页面（菜单/背包/商店等）。HUD 常驻页（BattleMainCon/Interact/BloodBarList 等）不阻挡。</summary>
    static readonly HashSet<int> BlockingPages = new()
    {
        (int)EnPageID.Setting,        // 33
        (int)EnPageID.BagMain,        // 15
        (int)EnPageID.EquipMain,      // 14
        (int)EnPageID.TalentMain,     // 29
        (int)EnPageID.TravelNotesMain,// 55
        (int)EnPageID.RoleMain,       // 12
        (int)EnPageID.Death,          // 9
        (int)EnPageID.ShrineMain,     // 7
        (int)EnPageID.Shop,           // 25 土地庙商店（买卖列表，方向键移动光标，2026-08-11）
        (int)EnPageID.EquipShop,      // 26 装备商店
        (int)EnPageID.SoulSkillCollect, // 72 土地庙拾遗=精魂收集（方向键移动格子，2026-08-13）
        (int)EnPageID.EditionAward,   // 78 版本谢礼（格子移动用方向键，需拦截扫描防抢播报）
        // 申猴 NPC 页面（2026-08-13 适配）：菜单/升阶/泡制都吃方向键移动焦点，
        // 不拦截会在 UI 里触发扫怪扫建筑（用户实测反馈）
        (int)EnPageID.NpcInteract,    // 51 申猴菜单
        (int)EnPageID.HuluStrength,   // 75 葫芦升阶
        (int)EnPageID.WineStrength,   // 76 酒品升阶
        (int)EnPageID.SoakingMain,    // 41 泡制
        (int)EnPageID.WeaponBuild,    // 46 兵器铸造（方向键移动光标/武器树，2026-08-14 实测页面内左键会触发建筑扫描）
        (int)EnPageID.RoleWeaponBuild,// 47 角色兵器铸造（同兵器铸造）
        (int)EnPageID.EquipBuild,     // 48 装备铸造=披挂强化（方向键移动格子，2026-09-10）
        (int)EnPageID.Farm,           // 63 种植（方向键移动格子，2026-09-10）
        (int)EnPageID.SoulSkillStrength, // 73 土地庙炼精=精魂强化（方向键移动格子，2026-08-16）
        (int)EnPageID.ChapterAward,     // 53 通关结算/章节奖励（方向键移动奖励格子，2026-08-14）
        (int)EnPageID.LearnLegacyTalent, // 31 根器（方向键/摇杆移动强化选项，2026-08-15）
        // 土地庙挑战菜单（2026-09-20 用户实测）：复战/连战挑 Boss 时光标键（方向键）会触发
        // 扫怪/扫建筑播报，挡住。BossRushTime(93 计时) 是纯 HUD 计时器（只有 BossRushData/
        // TimeData/AnimTimeOutWarning 三个字段），**战斗中全程可见，绝不能挡**（挡了打架时
        // 下键扫怪就废了）；BossRushStartFight(95 开战) 同理先不挡，实测有干扰再加。
        (int)EnPageID.BossReChallengeMain, // 90 复战（挑对手列表）
        (int)EnPageID.BossIterationsMain,  // 91 连战（挑对手列表）
        (int)EnPageID.BossRushSettlement,  // 92 结算屏（FuncSelectMenuHelper 菜单，方向键移动）
        (int)EnPageID.BossIterationsAward, // 94 连战奖励（VIBossRushAward 奖励展示）
        (int)EnPageID.CollectionMain,      // 52 影神图（游记 → 影神图，方向键移动条目列表，2026-09-20）
        // 行旅图/大地图（2026-12-02 用户实测）：这一页的十字键上下＝切图幅、左右＝跳记号，
        // 上下键原来落到"上＝方向引导／下＝扫怪"上，在缩地传送列表里挑庙时被扫怪播报盖住。
        // 实测日志（同一天 01:57:38）：键盘 U 在地图开着时照样触发了建筑扫描——所以这页加进
        // "输入型页面"是**手柄与键盘一起解决**，不是只给十字键打补丁。
        // 该页来去干净（关图后不在置顶列表里，02:01:09 那一行可见），不会像 MapTips 那样残留挡死按键。
        (int)EnPageID.Map,                 // 87 行旅图/大地图
        // MapTips(32) 已移除：传送/开地图后的短暂提示页，不暂停游戏、不抢按键，
        // 残留会挡死 X 键查询和战斗预警（两次踩坑，2026-08-04）
    };

    /// <summary>触发条件：游戏内 + 无输入型 UI 打开（HUD 常驻页不挡）+ 非教学序章地图。</summary>
    static bool CanScan()
    {
        if (!GameState.IsInGame)
        {
            A11yLog.Debug("[EnvScan] 守卫: 非游戏内");
            return false;
        }
        if (GameState.IsTutorialMap)
        {
            A11yLog.Debug("[EnvScan] 守卫: 教学序章地图，扫描静默透传");
            return false;
        }
        if (IsInputPageBlocked())
        {
            A11yLog.Debug("[EnvScan] 守卫: 输入型页面打开");
            return false;
        }
        return true;
    }

    /// <summary>是否有输入型页面打开（菜单/背包等，扫描与按键拦截均需检查）。</summary>
    public static bool IsInputPageBlocked()
    {
        foreach (var p in GameState.VisiblePages)
        {
            if (BlockingPages.Contains(p)) return true;
        }
        return false;
    }

    /// <summary>播报一个目标：HRTF 扫描音（动态方位，音色按扫描类型分，计划 §5.1）→ 0.3s → TTS 名字。
    /// kind = 本次扫描类型（怪/建筑/交互物），决定响哪个音色、用哪一档音量。</summary>
    static void SpeakTarget(ScanTarget t, ScanKind kind)
    {
        int gen = ++SpeechGen;   // 本次扫描代际：连按时旧代际任务全部作废

        // PlayScan 返回 false = 没响（该类音量为 0 或引擎没就绪）→ 不起"跟方位"循环：
        // 空转会把别人的叮声拖到自己这个方位上（2026-09-23 M2）。
        if (SpatialBeep.PlayScan(kind, t.Azimuth, t.Distance))
        {
            // 叮：约 1 秒，期间每 50ms 重算方位（转视角声音跟着动）。
            // 2026-10-12 性能改造 §4.4：原来是 Task.Run 里一支"900 毫秒 / 每 50ms"的循环，
            // 每一拍还要 FThreading.RunOnGameThread 投一趟游戏线程——现在登记到游戏每帧泵上按
            // 50ms 节流，本来就在游戏线程上（投递与后台线程都省掉）；窗口 900 毫秒到点自动摘表。
            var targetPos = t.Position;
            GameFrameTick.RegisterWindow("[扫描叮声] 方位跟随（50ms，窗口 900ms）", 50, 900, () =>
            {
                // 已被新扫描顶替 / mod 已卸载 → 立刻摘表闭嘴（防旧叮声劫持新方位，2026-08-11）
                if (gen != SpeechGen || !_alive)
                {
                    return;
                }
                double az = EnvironmentScanner.RecalcAzimuth(targetPos);
                SpatialBeep.UpdateAzimuth(az, t.Distance);
            });
        }

        // 停顿后播报名字（主线程）。活物统一格式：名字，血量%，方位，距离米
        // （交互物 HealthPercent=-1 自动省略血量段）
        var dir = EnvironmentScanner.AzimuthToWord(t.Azimuth);
        var name = EnvironmentScanner.FormatAliveTarget(t.Name, t.HealthPercent, dir, t.Distance);
        Task.Run(async () =>
        {
            try
            {
                await Task.Delay(300);
                // 已被新扫描顶替 / mod 已卸载 → 不播（防延迟播报顺序错乱/卸载残留，2026-08-11）
                if (gen != SpeechGen || !_alive) return;
                FThreading.RunOnGameThread(() =>
                {
                    try
                    {
                        A11yTolk.Speak(name, interrupt: true);
                    }
                    catch (Exception ex)
                    {
                        A11yLog.Error($"[EnvScan] 播报异常: {ex.Message}");
                    }
                });
            }
            catch { }
        });
    }
}
