using WkAccess.A11y;
using WkAccess.A11yMod;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 声呐信标（2026-09-03 接自"黑神话无障碍·信标导航版"反编译源码 NavigationBeacon.cs，清洗后照抄）：
/// 认弯道（≥30° 算弯，下一个弯道在 12m 内就把信标放到弯道点，否则直路前探 12m）、沿路径滚动前进（每走 1.8m 挪一步）、
/// 独立声道（SpatialBeep dedicated 播放器，不与扫描/攻击预警共享）、越远越闷（距离增益衰减）。
/// 替换 RouteFollower 旧"朝方向响一下"信标（Ctrl+A 开关）。
/// 可调常量先按大佬原样：BeaconPingIntervalMs=500（响一声间隔，2026-09-14 按用户要求由 1800 改为 500 = 半秒一次）、StraightLeadCm=1200（直路提前量）、
/// CornerLookaheadCm=1200（弯道探测距离）、AdvanceThresholdCm=180（滚动步距/弯道判定前探）。
///
/// <para><b>2026-10-09 新增"只在战斗主页面响"这层闸</b>（用户原话：「声呐信标和路标声呐一样，只能在战斗主界面中
/// 被触发」）：非战斗主页面（背包/土地庙/修行页/商店、mod 自己的门、剧情 CG）里一声都不叮，回到战斗主页面立刻恢复。
/// 判据与路标声呐的"响"共用 <c>MenuGate.OffBattleMain</c> 一份（不许各写一套），结果经 <see cref="RefreshUiGate"/>
/// 在游戏线程刷新成 volatile 快照给跟随线程读——详见那两个成员的注释。</para>
/// </summary>
internal static class NavigationBeacon
{
    private const float StraightLeadCm = 1200f;

    private const float CornerLookaheadCm = 1200f;

    private const float AdvanceThresholdCm = 180f;

    /// <summary>"这个顶点算急折"的门槛（2026-10-24 加，见 <see cref="ClampToBend"/>）。
    /// 定为 35°：直路前探 12 米在 30° 以内的缓弯够用，35° 以上再照 12 米切过去就会撞墙。</summary>
    private const float BendClampDeg = 35f;

    /// <summary>急折时瞄"拐点之后再往前这么多"。不能大：折角 52° 时，从拐点前 10 米瞄"拐点后 2 米"，
    /// 这条直线离拐点旁的门中线还有 2.07 米（门宽不到 1.8 米）——照样是撞门柱；瞄"拐点后 1 米"是 1.4 米，
    /// 到拐点前 4~5 米再看就已在门口正中。所以只取 1 米，留一点点提前量。</summary>
    private const float BendClampPastCm = 100f;

    private static int _beaconPingIntervalMs = 500;   // 响一声间隔（1800→500 于 2026-09-14 按用户要求 = 半秒一次；本分支基线为 9.11 稳定版）；设置菜单可调

    /// <summary>声呐响铃间隔（毫秒），设置菜单可调。</summary>
    public static int BeaconIntervalMs
    {
        get { lock (Sync) { return _beaconPingIntervalMs; } }
    }

    /// <summary>设置声呐响铃间隔（毫秒；设置菜单调用）。与 Update 内读取共用同一把锁，无撕裂。</summary>
    public static void SetBeaconIntervalMs(int ms)
    {
        lock (Sync) { _beaconPingIntervalMs = ms; }
        A11yLog.Info($"[NavigationBeacon] 响铃间隔改为 {ms}ms");
    }

    /// <summary>声呐导航音量（0~100，默认 100；设置菜单可调）。
    /// <para><b>2026-10-23 用户要求补</b>：这一路原来根本没有音量条，只有写死的距离地板 0.14，
    /// 玩家觉得太吵就只能整个关掉。0 = 彻底静音（此时连声道都不占）。</para>
    /// <para><b>真值只放一份</b>在 <see cref="SpatialBeep.BeaconVolume"/>，这里只做转发、<b>不另存副本</b>
    /// ——两份副本一旦不同步，就是"调了没反应"那一类 bug（路标声呐 2026-10-09 那次是另一种成因，
    /// 见 <see cref="SpatialBeep.UpdateMarkerAzimuth"/> 的说明）。</para></summary>
    public static int BeaconVolume => SpatialBeep.BeaconVolume;

    /// <summary>设置声呐导航音量（0~100；设置菜单调用）。</summary>
    public static void SetBeaconVolume(int percent)
    {
        SpatialBeep.SetBeaconVolume(percent);
        A11yLog.Info($"[NavigationBeacon] 音量改为 {SpatialBeep.BeaconVolume}%");
    }

    /// <summary>声呐音色下标（0 = 低沉，1 = 高亢；2026-10-27 加）。<b>真值只放一份</b>在
    /// <see cref="SpatialBeep.BeaconTone"/>，这里只做转发、不另存副本——与上面音量那条同一个理由：
    /// 两份副本一旦不同步，就是"调了没反应"那类 bug。</summary>
    public static int BeaconTone => SpatialBeep.BeaconTone;

    /// <summary>切换声呐音色（0 = 低沉，1 = 高亢；设置菜单调用）。
    /// <b>只换样本</b>：响铃间隔（<see cref="BeaconIntervalMs"/>）与音量（<see cref="BeaconVolume"/>）
    /// 都由本类和 <see cref="SpatialBeep"/> 各自独立读，所以切完这两条设置照样对着新音色生效。</summary>
    public static void SetBeaconTone(int index)
    {
        SpatialBeep.SetBeaconTone(index);
        A11yLog.Info($"[NavigationBeacon] 音色改为 {SpatialBeep.BeaconToneName}");
    }

    private static readonly object Sync = new object();

    /// <summary>声呐导航总开关（<c>nav.beacon</c>）。<b>2026-12-13（v1.5.0）起默认开</b>：
    /// 用户口径"正式版的默认设置要和我自己现在用的那套一样"，他存档里这条是 <c>true</c>。
    /// 读不到存档（全新安装、没有 <c>WkConfig.json</c>）时就走这个值。</summary>
    private static bool _enabled = true;

    private static float _anchorCm = -1f;

    private static float _lastProgressCm;

    private static long _lastPing;

    private static bool _hasRoute;

    private static bool _routeSuspended;

    /// <summary>此刻在不在战斗主页面（2026-10-09 用户口径：「声呐信标和路标声呐一样，只能在战斗主界面中被触发」）。
    /// <b>游戏线程写、跟随线程读</b>（volatile）：判据要碰页面清单与游戏输入态，而 <see cref="Update"/> 跑在
    /// RouteFollower 的跟随线程上（读 UE 接口有崩溃风险）→ 由那一趟<b>已有的</b>"取玩家坐标"投递在游戏线程顺手刷新
    /// （<see cref="RefreshUiGate"/>），这里只存结果。<b>默认 false = "还没确认过 → 不响"</b>（宁缺勿错；
    /// 实际也轮不到：Update 只在那一趟投递成功后才被调，见 RouteFollower 里 <c>if (hasPos)</c> 那句）。</summary>
    private static volatile bool _uiGateOpen;

    private static float _lastPlayerProgress;

    private static int _routeSignature;

    private static long _lastDiagnosticLog;

    // 急折收窄那行日志的节流与去重（2026-10-24）
    private static long _lastBendLog;
    private static float _lastBendTargetCm = -1f;

    // ── 自动转视角（2026-10-24）读的"信标这一拍瞄哪儿"快照 ──────────────────────────────
    //
    // 为什么要把锚点**公开一份**：自动转视角要转的是"和'叮'同一个点"，而"叮"落在哪儿只有这里知道
    // （窄桥走中线、平时按弯道/直路前探 12 米、还会随进度一档档往前挪）。让它自己再算一遍几何 =
    // 两份逻辑迟早分叉，分叉的症状就是"听见右前方、镜头却往左转"。
    //
    // 只发布"这一拍真正拿去出声的那一个点"（就在 PlaySampleDedicated 前面一步），所以
    // **有声必有锚点、锚点必与最近一声同源**；两次响铃之间锚点不动——正是用户要的"信标每次位移，
    // 镜头跟着走"（一档一档跟，不是每帧新算）。
    private static FVector _anchorPos;
    private static bool _hasAnchorPos;
    private static long _anchorPosMs;
    private static bool _anchorNarrow;

    public static bool IsEnabled
    {
        get
        {
            lock (Sync)
            {
                return _enabled;
            }
        }
    }

    public static void SetEnabled(bool enabled)
    {
        lock (Sync)
        {
            _enabled = enabled;
            if (!enabled)
            {
                _lastPing = 0L;
                SpatialBeep.StopDedicated();
                _hasAnchorPos = false;   // 自动转视角：没声呐就没有锚点可跟
            }
            else
            {
                _lastPing = 0L;
                _routeSuspended = false;
            }
        }
        A11yLog.Info(enabled ? "[NavigationBeacon] 音频导航已开启" : "[NavigationBeacon] 音频导航已关闭");
        // 2026-10-24：声呐是「自动转视角」的前提，关掉它自动转视角跟着关（用户口径第 5 条：
        // 要玩家再手动开一次，不做"声呐回来它自己回来"）。菜单与 Alt+\ 两条路都经过这里，
        // 所以挂在这一个点上，不需要两个调用方各记一遍。
        AutoPath.OnBeaconChanged(enabled);
    }

    public static void ResetRoute()
    {
        lock (Sync)
        {
            _anchorCm = -1f;
            _lastProgressCm = 0f;
            _hasRoute = false;
            _routeSuspended = false;
            _lastPlayerProgress = 0f;
            _routeSignature = 0;
            _lastPing = 0L;
            _lastDiagnosticLog = 0L;
            _lastBendTargetCm = -1f;   // 换了路线，急折日志重新记一次
            _hasAnchorPos = false;   // 自动转视角：换了路线，旧锚点立刻作废（等第一声重新锚定）
        }
    }

    public static void Stop()
    {
        SetEnabled(false);
    }

    public static void SuspendRoute()
    {
        lock (Sync)
        {
            _anchorCm = -1f;
            _lastProgressCm = 0f;
            _hasRoute = false;
            _routeSuspended = true;
            _lastPlayerProgress = 0f;
            _lastPing = 0L;
            _hasAnchorPos = false;   // 自动转视角：路线挂起 = 没有锚点，不算退出（挂起结束自动重锚定）
            SpatialBeep.StopDedicated();
        }
    }

    /// <summary>取"信标这一拍瞄的那个点"（自动转视角用，2026-10-24）。
    /// 返回 false = 还没有锚点（没导航/没开声呐/刚重置/页面闸关着）。
    /// <c>ageMs</c> 是这个锚点多久以前算的——调用方拿它判"太旧了就别硬转"。
    /// <c>narrow</c> = 这一点是窄桥中线（只给日志看）。</summary>
    public static bool TryGetAnchor(out FVector pos, out long ageMs, out bool narrow)
    {
        lock (Sync)
        {
            pos = _anchorPos;
            narrow = _anchorNarrow;
            long now = DateTime.UtcNow.Ticks / 10000;
            ageMs = _hasAnchorPos ? now - _anchorPosMs : long.MaxValue;
            return _hasAnchorPos;
        }
    }

    /// <summary>锚点还新鲜吗（自动转视角每拍的"值不值得动手"判据之一，见 <c>AutoPath.Armed</c>）。
    /// 只读一把短锁、不拷任何列表——镜头泵 33 拍/秒调它，必须便宜。</summary>
    public static bool HasFreshAnchor(long maxAgeMs)
    {
        lock (Sync)
        {
            if (!_hasAnchorPos) return false;
            return DateTime.UtcNow.Ticks / 10000 - _anchorPosMs <= maxAgeMs;
        }
    }

    /// <summary>发布"这一拍拿去出声的那个点"（只能在 <see cref="Update"/> 里、紧挨着
    /// <c>PlaySampleDedicated</c> 之前调——保证有声必有锚点，且与最近一声是同一个点）。</summary>
    private static void PublishAnchor(FVector pos, bool narrow)
    {
        lock (Sync)
        {
            _anchorPos = pos;
            _hasAnchorPos = true;
            _anchorNarrow = narrow;
            _anchorPosMs = DateTime.UtcNow.Ticks / 10000;
        }
    }

    /// <summary>刷新"此刻在不在战斗主页面"这层闸（<b>只能在游戏线程调</b>，判据本身见
    /// <see cref="MenuGate.OffBattleMain"/>——与路标声呐的"响"是逐字同一份）。
    ///
    /// <para><b>用户口径（2026-10-09）</b>：「声呐信标和路标声呐一样，只能在战斗主界面中被触发」——
    /// 非战斗主页面（背包/土地庙/修行页/商店、mod 自己的门、剧情 CG）里<b>一声都不叮</b>，
    /// 回到战斗主页面立刻恢复（<see cref="Update"/> 只在闸开着时才干活）。</para>
    ///
    /// <para>由 <c>RouteFollower</c> 跟随循环里<b>那趟已有的</b>游戏线程投递（取玩家坐标那次，200ms 一拍）调用
    /// ——一次投递都不多花；<b>只在换状态那一拍写日志</b>（进/出各一行，供实机对账），不刷屏。
    /// 关闸时连正在响的那一声一起掐掉（与 CG 挂起同款，别让"叮"盖在菜单播报上）。</para></summary>
    public static void RefreshUiGate()
    {
        bool open = !MenuGate.OffBattleMain(out string why);
        bool was = _uiGateOpen;
        _uiGateOpen = open;
        // 状态一律记着（哪怕这一路没开）：开关是随时会被按的，留个陈旧值就会在"刚开声呐"那一瞬间
        // 按旧状态出声。写日志与掐声只管"这一路开着"的时候——没开声呐时日志里不该刷暂停/恢复。
        if (open == was) return;
        if (!IsEnabled) return;
        if (open)
        {
            A11yLog.Info("[NavigationBeacon] 回到战斗主页面：声呐恢复");
        }
        else
        {
            A11yLog.Info($"[NavigationBeacon] 非战斗主页面（{why}）：声呐暂停（回战斗主页面自动恢复）");
            try { SpatialBeep.StopDedicated(); } catch { }
        }
    }

    public static void Update(IReadOnlyList<FVector> path, IReadOnlyList<float> cumulative, float walkedCm, FVector player, double yaw, FVector fallbackGoal)
    {
        // 只在战斗主页面响（2026-10-09 用户口径，见 RefreshUiGate）：非战斗主页面里一声不叮——
        // 连锚点都不推进（那一拍人也不会挪窝），回到战斗主页面立刻恢复：_lastPing 停在暂停前那一刻，
        // 回来后第一拍就满足间隔、马上响一声（不让用户干等一个间隔）。
        // 放在最前面（窄桥居中那一段也在它后面）：这一条管的是"这一路此刻该不该出声"，
        // 与"指哪儿"（窄桥中线 / 路线拐点）是两件事，先闸后算。
        if (!_uiGateOpen) return;

        // 窄桥居中（2026-09-26 蛛丝桥）：站在关卡数据里登记过的窄桥上时，信标不指路线拐点，而是钉在
        // "桥面中线前方 3.5 米"那一点——人偏左，叮声就落在右耳，主动朝叮声回中＝走在桥面中线上。
        // 这是"防掉桥"的关键：老逻辑（弯道/直路前探 12 米）只会告诉你往哪走，不会告诉你偏了多少。
        // 只认 NarrowCenterline 里登记的中线（数据在 bundled-narrow.json；2026-09-30 更正：原先
        // 记的是 bundled-paths.json 的 narrow:true 条目，该键已不存在），别处一律走老逻辑。
        if (NarrowCenterline.TryAnchor(out FVector narrowAnchor))
        {
            lock (Sync)
            {
                if (!_enabled || _routeSuspended) return;
                long ntick = DateTime.UtcNow.Ticks / 10000;
                if (ntick - _lastPing < _beaconPingIntervalMs) return;
                _lastPing = ntick;
                _hasRoute = false;    // 离开窄桥后重新锚定，别拿窄桥期间的旧锚点续上
                _anchorCm = -1f;
                _lastPlayerProgress = 0f;
            }
            double narrowAz = NormalizeClockwise(Math.Atan2(narrowAnchor.Y - player.Y, narrowAnchor.X - player.X) * 180.0 / Math.PI - yaw);
            double narrowDist = DistanceCm(player, narrowAnchor) / 100.0;
            PublishAnchor(narrowAnchor, narrow: true);   // 自动转视角：桥上跟的就是"桥面中线前方 3.5 米"这一点
            SpatialBeep.PlaySampleDedicated(narrowAz, narrowDist);
            lock (Sync)
            {
                long nlog = DateTime.UtcNow.Ticks / 10000;
                if (nlog - _lastDiagnosticLog >= 5000)
                {
                    _lastDiagnosticLog = nlog;
                    A11yLog.Info($"[NavigationBeacon] 窄桥居中: azimuth={narrowAz:F0}, distance={narrowDist:F1}m, 横向偏量={NarrowCenterline.OffsetCm / 100f:F1}m");
                }
            }
            return;
        }
        int num = BuildRouteSignature(path);
        float num2;
        float num3;
        float num4;
        lock (Sync)
        {
            if (!_enabled || _routeSuspended || path == null || cumulative == null || path.Count < 2 || cumulative.Count != path.Count)
            {
                return;
            }
            if (_routeSignature != num)
            {
                _routeSignature = num;
                _anchorCm = -1f;
                _hasRoute = false;
                _lastPlayerProgress = 0f;
            }
            float val = Math.Max(0f, walkedCm);
            num2 = (_lastPlayerProgress = Math.Max(_lastPlayerProgress, val));
            if (!_hasRoute || _anchorCm < 0f)
            {
                _lastProgressCm = num2;
                _anchorCm = NextBeaconProgress(path, cumulative, num2);
                _hasRoute = true;
            }
            else
            {
                _lastProgressCm = num2;
            }
            num3 = cumulative[cumulative.Count - 1];
            num4 = Math.Min(_anchorCm, num3);
            while (num4 < num3 - 1f && num2 >= num4 - AdvanceThresholdCm)
            {
                float num5 = NextBeaconProgress(path, cumulative, Math.Max(num2, num4 + 1f));
                if (num5 <= num4 + 1f)
                {
                    break;
                }
                num4 = (_anchorCm = Math.Min(num5, num3));
            }
            long num6 = DateTime.UtcNow.Ticks / 10000;
            int num7 = _beaconPingIntervalMs;
            if (num6 - _lastPing < num7)
            {
                return;
            }
            _lastPing = num6;
        }
        FVector b = Interpolate(path, cumulative, num4);
        if (DistanceCm(player, b) <= 500.0 && num4 < num3 - 1f)   // 距信标 ≤5m 视为到达该锚点，直接推进下一个（到达判定距离，保留字面量）
        {
            lock (Sync)
            {
                if (_enabled && Math.Abs(_anchorCm - num4) < 1f)
                {
                    _lastProgressCm = Math.Max(_lastProgressCm, num2);
                    _anchorCm = NextBeaconProgress(path, cumulative, Math.Max(num2, num4 + 1f));
                }
                num4 = Math.Min(_anchorCm, num3);
            }
            b = Interpolate(path, cumulative, num4);
        }
        // 2026-10-24：12 米前探点要是指到了"急折拐点的另一边"，就是让人走直线切过去（撞门柱/撞墙）。
        // 这一步只改"这一拍指哪儿"，不动 _anchorCm 那套滚动状态——所以既不会打乱进度推进，
        // 也不会在拐点处来回跳（见 ClampToBend 注释里的实测数字）。
        b = ClampToBend(path, cumulative, player, b, num4);
        double num8 = NormalizeClockwise(Math.Atan2(b.Y - player.Y, b.X - player.X) * 180.0 / Math.PI - yaw);
        double num9 = DistanceCm(player, b) / 100.0;
        PublishAnchor(b, narrow: false);   // 自动转视角：与这一声"叮"完全同一个点（计划 §三"瞄准点"）
        SpatialBeep.PlaySampleDedicated(num8, num9);
        lock (Sync)
        {
            long num10 = DateTime.UtcNow.Ticks / 10000;
            // 2026-09-28 降为 Debug：实测 981 条、占整份日志 5.6%，属开发留痕（fileMinLevel=Info，
            // 文件日志不再收录）。⚠️ 注意这个 5000ms 只是**日志**节流，与出声无关——
            // 真正的"叮"由上面 _beaconPingIntervalMs（默认 500ms）控制，两者是分开的，别混。
            if (num10 - _lastDiagnosticLog >= 5000)
            {
                _lastDiagnosticLog = num10;
                A11yLog.Debug($"[NavigationBeacon] beacon emitted: azimuth={num8:F0}, distance={num9:F1}m, progress={num2 / 100f:F0}m/{num3 / 100f:F0}m");
            }
        }
    }

    private static int BuildRouteSignature(IReadOnlyList<FVector> path)
    {
        int num = path.Count;
        for (int i = 0; i < path.Count; i++)
        {
            FVector val = path[i];
            num = num * 31 + (int)Math.Round(val.X / 10f);
            num = num * 31 + (int)Math.Round(val.Y / 10f);
            num = num * 31 + (int)Math.Round(val.Z / 10f);
        }
        return num;
    }

    private static float NextBeaconProgress(IReadOnlyList<FVector> path, IReadOnlyList<float> cumulative, float progress)
    {
        float num = cumulative[cumulative.Count - 1];
        if (progress >= num)
        {
            return num;
        }
        float num2 = NextCornerProgress(path, cumulative, progress);
        if (num2 < float.MaxValue && num2 <= progress + CornerLookaheadCm)
        {
            return Math.Min(num2, num);
        }
        return Math.Min(progress + StraightLeadCm, num);
    }

    private static float NextCornerProgress(IReadOnlyList<FVector> path, IReadOnlyList<float> cumulative, float progress)
    {
        for (int i = 1; i < path.Count - 1; i++)
        {
            if (!(cumulative[i] <= progress + AdvanceThresholdCm))
            {
                FVector val = path[i];
                float y = val.Y;
                val = path[i - 1];
                double y2 = y - val.Y;
                val = path[i];
                float x = val.X;
                val = path[i - 1];
                double num = Math.Atan2(y2, x - val.X) * 180.0 / Math.PI;
                val = path[i + 1];
                float y3 = val.Y;
                val = path[i];
                double y4 = y3 - val.Y;
                val = path[i + 1];
                float x2 = val.X;
                val = path[i];
                double num2;
                for (num2 = Math.Atan2(y4, x2 - val.X) * 180.0 / Math.PI - num; num2 > 180.0; num2 -= 360.0)
                {
                }
                for (; num2 < -180.0; num2 += 360.0)
                {
                }
                if (Math.Abs(num2) >= 30.0)   // 弯道判定：方向变化 ≥30° 算弯（弯道夹角，保留字面量）
                {
                    return cumulative[i];
                }
            }
        }
        return float.MaxValue;
    }

    /// <summary>把"这一拍要指的点"从 12 米前探拉回到即将经过的急折拐点之后（2026-10-24）。
    ///
    /// <para><b>为什么加</b>：2026-10-24 10:49 用户在浮屠界下层的楼梯口卡住（(96048,57144,-40312)，
    /// 距目标还有八百多米）。那里路线折 <b>52.2°</b>（折点 (96273,57418)，人离折点 3.55 米），
    /// 而信标按"直路前探 12 米"把锚点放在折点之后 11 米处；把这条直线量出来：
    /// 距牢门中线只有 <b>0.28 米</b>、距左门柱 0.54 米。人 6 m/s 冲过去 = 切角 = 撞门柱，
    /// 于是原地打滑——11:09:21~11:13:49 的日志正好是"自动转视角每一拍 误差 -3°~+3°、锚点距 8~17m"，
    /// 即镜头瞄得准准的，瞄的却是那根门柱。</para>
    ///
    /// <para><b>为什么不用进度</b>：24.7 那版拿"已走里程"去比拐点，而投影在折角处会跳到下一段，
    /// 里程一越过去就判成"拐点已过" → 那版等于没生效（用户「没卵用」）。这里改成从
    /// <b>最近的那一段</b>往后数顶点，与进度无关：折角前 4 个顶点内、且折角比当前前探点更近，
    /// 就把指向收到"折点之后再往前 1 米"（瞄太远仍是切角，见 <see cref="BendClampPastCm"/>）。</para>
    ///
    /// <para><b>只改指向</b>：返回的就是这一拍拿去出声、给自动转视角转镜头的那个点；
    /// <c>_anchorCm</c> 那套滚动推进一个字节都不动，所以到达判定、下一档前探、窄桥中线都不受牵连。
    /// 缓弯（&lt;<see cref="BendClampDeg"/>）与折点比当前前探点还远的情况一律原样返回。</para></summary>
    private static FVector ClampToBend(IReadOnlyList<FVector> path, IReadOnlyList<float> cumulative,
                                      FVector player, FVector lead, float leadProgressCm)
    {
        int n = path.Count;
        if (n < 3) return lead;

        // ① 找离人最近的那一段（平面距离；折角判定本来就只在 XY 上做）
        int near = 0;
        double bestD2 = double.MaxValue;
        for (int i = 0; i < n - 1; i++)
        {
            double ax = path[i].X, ay = path[i].Y;
            double dx = path[i + 1].X - ax, dy = path[i + 1].Y - ay;
            double len2 = dx * dx + dy * dy;
            double t = len2 <= 0.0001 ? 0.0 : ((player.X - ax) * dx + (player.Y - ay) * dy) / len2;
            if (t < 0.0) t = 0.0; else if (t > 1.0) t = 1.0;
            double qx = ax + dx * t, qy = ay + dy * t;
            double d2 = (player.X - qx) * (player.X - qx) + (player.Y - qy) * (player.Y - qy);
            if (d2 < bestD2) { bestD2 = d2; near = i; }
        }

        double leadD = Math.Sqrt((lead.X - player.X) * (lead.X - player.X) + (lead.Y - player.Y) * (lead.Y - player.Y));

        // ② 从最近那一段的末端往后看 4 个顶点：碰到急折且比当前前探点更近 → 收到折点之后
        for (int k = near + 1; k < n - 1 && k <= near + 4; k++)
        {
            double a1 = Math.Atan2(path[k].Y - path[k - 1].Y, path[k].X - path[k - 1].X) * 180.0 / Math.PI;
            double a2 = Math.Atan2(path[k + 1].Y - path[k].Y, path[k + 1].X - path[k].X) * 180.0 / Math.PI;
            double def = a2 - a1;
            while (def > 180.0) def -= 360.0;
            while (def < -180.0) def += 360.0;
            if (Math.Abs(def) < BendClampDeg) continue;

            double vd = Math.Sqrt((path[k].X - player.X) * (path[k].X - player.X)
                                + (path[k].Y - player.Y) * (path[k].Y - player.Y));
            if (vd >= leadD) break;      // 折点还在前探点之外：这一拍照原样（下一拍再收）

            float total = cumulative[n - 1];
            float target = cumulative[k] + BendClampPastCm;
            if (target > total) target = total;
            if (target <= cumulative[k]) target = Math.Min(total, cumulative[k] + 50f);

            FVector clamped = Interpolate(path, cumulative, target);
            LogBendClamp(def, vd, cumulative[k], leadProgressCm, target);
            return clamped;
        }

        return lead;
    }

    /// <summary>急折收窄的日志（3 秒节流、且只在锚点真的换了个地方时记）——实机对账就看这一行。</summary>
    private static void LogBendClamp(double def, double vertexDistCm, float vertexProgressCm, float leadProgressCm, float targetCm)
    {
        lock (Sync)
        {
            long now = DateTime.UtcNow.Ticks / 10000;
            if (now - _lastBendLog < 3000) return;
            if (Math.Abs(targetCm - _lastBendTargetCm) < 100f) return;
            _lastBendLog = now;
            _lastBendTargetCm = targetCm;
        }
        A11yLog.Info($"[NavigationBeacon] 急折收窄：折角 {def:F0}°、折点在前方 {vertexDistCm / 100f:F1}m（沿线 {vertexProgressCm / 100f:F0}m），"
                   + $"前探点由 {leadProgressCm / 100f:F0}m 收到 {targetCm / 100f:F0}m");
    }

    private static double DistanceCm(FVector a, FVector b)    {
        double num = b.X - a.X;
        double num2 = b.Y - a.Y;
        double num3 = b.Z - a.Z;
        return Math.Sqrt(num * num + num2 * num2 + num3 * num3);
    }

    private static FVector Interpolate(IReadOnlyList<FVector> path, IReadOnlyList<float> cumulative, float distance)
    {
        int i;
        for (i = 0; i < cumulative.Count - 2 && cumulative[i + 1] < distance; i++)
        {
        }
        float num = cumulative[i + 1] - cumulative[i];
        if (num <= 1f)
        {
            return path[i + 1];
        }
        float num2 = Math.Max(0f, Math.Min(1f, (distance - cumulative[i]) / num));
        FVector val = path[i];
        float x = val.X;
        val = path[i + 1];
        float x2 = val.X;
        val = path[i];
        double num3 = x + (x2 - val.X) * num2;
        val = path[i];
        float y = val.Y;
        val = path[i + 1];
        float y2 = val.Y;
        val = path[i];
        double num4 = y + (y2 - val.Y) * num2;
        val = path[i];
        float z = val.Z;
        val = path[i + 1];
        float z2 = val.Z;
        val = path[i];
        return new FVector(num3, num4, (double)(z + (z2 - val.Z) * num2));
    }

    

    private static double NormalizeClockwise(double degrees)
    {
        degrees %= 360.0;
        if (degrees < 0.0)
        {
            degrees += 360.0;
        }
        return degrees;
    }
}