using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using WkAccess.A11y;
using WkAccess.BM;
using WkAccess.BM.Navigation;

namespace WkAccess.A11yMod;

/// <summary>
/// 环境扫描播报编排：LT=交互物循环，下十字=怪物/Boss 循环。
/// 每次按键：重扫 → 播当前指针目标（HRTF 方位"叮" → 停顿 → TTS 名字）→ 指针步进（循环）。
/// 叮响期间每帧重算方位角（玩家转视角声音跟着动 = 转向确认）。
/// </summary>
public static class EnvironmentScanSpeaker
{
    /// <summary>LT：交互物循环。</summary>
    public static void OnInteractScanKey()
    {
        A11yLog.Debug("[EnvScan] LT 按键触发");
        if (!CanScan()) return;
        try
        {
            var targets = EnvironmentScanner.ScanInteractables();
            A11yLog.Debug($"[EnvScan] 交互物扫描到 {targets.Count} 个");
            if (targets.Count == 0)
            {
                A11yTolk.Speak("附近没有可交互物品", interrupt: true);
                return;
            }
            var t = EnvironmentScanner.NextInteractTarget();
            if (t == null) return;
            SpeakTarget(t);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[EnvScan] 交互物扫描异常: {ex.Message}");
        }
    }

    /// <summary>下十字：怪物/Boss 循环。</summary>
    public static void OnEnemyScanKey()
    {
        A11yLog.Debug("[EnvScan] 下十字按键触发");
        if (!CanScan()) return;
        try
        {
            var targets = EnvironmentScanner.ScanEnemies();
            A11yLog.Debug($"[EnvScan] 怪物扫描到 {targets.Count} 个");
            if (targets.Count == 0)
            {
                A11yTolk.Speak("附近没有怪物", interrupt: true);
                return;
            }
            var t = EnvironmentScanner.NextEnemyTarget();
            if (t == null) return;
            SpeakTarget(t);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[EnvScan] 怪物扫描异常: {ex.Message}");
        }
    }

    /// <summary>左十字：建筑（土地庙/打坐点）循环。</summary>
    public static void OnBuildingScanKey()
    {
        A11yLog.Debug("[EnvScan] 左十字按键触发");
        if (!CanScan()) return;
        try
        {
            var targets = EnvironmentScanner.ScanBuildings();
            A11yLog.Debug($"[EnvScan] 建筑扫描到 {targets.Count} 个");
            if (targets.Count == 0)
            {
                A11yTolk.Speak("附近没有建筑", interrupt: true);
                return;
            }
            var t = EnvironmentScanner.NextBuildingTarget();
            if (t == null) return;
            SpeakTarget(t);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[EnvScan] 建筑扫描异常: {ex.Message}");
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

    /// <summary>播报序号：新播报会使旧播报的延迟 TTS/HRTF 失效（防吞播报/顶播报）。</summary>
    static long _announceSeq;

    /// <summary>取消所有挂起的延迟播报（双击快捷播报前调用，防旧的循环播报顶掉新播报）。</summary>
    public static void CancelPendingAnnounce() => Interlocked.Increment(ref _announceSeq);

    /// <summary>播报一个目标（完整流程）：HRTF"叮"（动态方位）→ 0.3s → TTS 名字。</summary>
    public static void SpeakTarget(ScanTarget t)
    {
        long seq = Interlocked.Increment(ref _announceSeq);
        if (SpatialBeep.IsReady)
        {
            // 叮：约 1 秒，期间每 50ms 重算方位（转视角声音跟着动）
            var targetPos = t.Position;
            SpatialBeep.Play(t.Azimuth, t.Distance);
            Task.Run(() =>
            {
                try
                {
                    var sw = Stopwatch.StartNew();
                    while (sw.ElapsedMilliseconds < 900)
                    {
                        if (Interlocked.Read(ref _announceSeq) != seq) return;   // 被新播报取代，提前结束
                        double az = EnvironmentScanner.RecalcAzimuth(targetPos);
                        SpatialBeep.UpdateAzimuth(az, t.Distance);
                        Thread.Sleep(50);
                    }
                }
                catch { }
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
                if (Interlocked.Read(ref _announceSeq) != seq) return;   // 被更新的播报取代，不再出声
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
