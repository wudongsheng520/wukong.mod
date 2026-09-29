using WkAccess.A11y;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 声呐信标（2026-09-03 接自"黑神话无障碍·信标导航版"反编译源码 NavigationBeacon.cs，清洗后照抄）：
/// 认弯道（≥30° 算弯，下一个弯道在 12m 内就把信标放到弯道点，否则直路前探 12m）、沿路径滚动前进（每走 1.8m 挪一步）、
/// 独立声道（SpatialBeep dedicated 播放器，不与扫描/攻击预警共享）、越远越闷（距离增益衰减）。
/// 替换 RouteFollower 旧"朝方向响一下"信标（Ctrl+A 开关）。
/// 可调常量先按大佬原样：BeaconPingIntervalMs=500（响一声间隔，2026-09-14 按用户要求由 1800 改为 500 = 半秒一次）、StraightLeadCm=1200（直路提前量）、
/// CornerLookaheadCm=1200（弯道探测距离）、AdvanceThresholdCm=180（滚动步距/弯道判定前探）。
/// </summary>
internal static class NavigationBeacon
{
    private const float StraightLeadCm = 1200f;

    private const float CornerLookaheadCm = 1200f;

    private const float AdvanceThresholdCm = 180f;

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

    private static readonly object Sync = new object();

    private static bool _enabled;

    private static float _anchorCm = -1f;

    private static float _lastProgressCm;

    private static long _lastPing;

    private static bool _hasRoute;

    private static bool _routeSuspended;

    private static float _lastPlayerProgress;

    private static int _routeSignature;

    private static long _lastDiagnosticLog;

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
            }
            else
            {
                _lastPing = 0L;
                _routeSuspended = false;
            }
        }
        A11yLog.Info(enabled ? "[NavigationBeacon] 音频导航已开启" : "[NavigationBeacon] 音频导航已关闭");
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
            SpatialBeep.StopDedicated();
        }
    }

    public static void Update(IReadOnlyList<FVector> path, IReadOnlyList<float> cumulative, float walkedCm, FVector player, double yaw, FVector fallbackGoal)
    {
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
        double num8 = NormalizeClockwise(Math.Atan2(b.Y - player.Y, b.X - player.X) * 180.0 / Math.PI - yaw);
        double num9 = DistanceCm(player, b) / 100.0;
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

    private static double DistanceCm(FVector a, FVector b)
    {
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