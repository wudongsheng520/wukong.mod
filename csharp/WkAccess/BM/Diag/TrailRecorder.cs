#if !WKA_STABLE
using System.Globalization;
using System.Text;
using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.BM.Navigation;

namespace WkAccess.BM.Diag;

/// <summary>
/// 真实轨迹录制器（开发工具，2026-09-25 用户方案）：<c>Ctrl+Z</c> 开/关，<c>Ctrl+Shift+Z</c> 清空全部轨迹
/// （2026-10-13 用户口径；**2026-10-19 用户要求整对从 <c>Ctrl+Y</c> / <c>Ctrl+Shift+Y</c> 挪到 <c>Z</c>**，
/// 原话「录制实时轨迹的那个功能又出问题了…你先把那个录制实时轨迹的功能移到 ctrl+z，ctrl+shift+z 是删除所有
/// 录制的轨迹」——键位定义在 <c>KeyBindings.cs</c> 的 <c>kb.diag.trailRecord</c> / <c>kb.diag.trailClear</c>）。
///
/// **干什么**：和"路线录制"（Ctrl+E，记的是 mod 问出来的导航路线）不同——这个记的是**玩家真实走过的位置**。
/// 打开后每 <see cref="SampleIntervalMs"/> 毫秒采一个玩家坐标（含朝向），直到再按 Ctrl+Z 关掉。
/// 目的：NavMesh 走不通/折线串层的地方（如盘丝洞那几层上下叠着的地图），让玩家自己走一遍、
/// 把真实轨迹录下来，事后照落点/转折固化成 <c>bundled-paths.json</c> 的接力点链或内置折线。
/// 跳跃也会被完整录下来：20Hz 采样，下落 16 米约 1 秒 → 十几个点的 Z 一路下降，落点一目了然。
///
/// **每行格式**（JSONL，一行一条；坐标 cm、角度 度、d=与上一点的三维距离 cm）：
/// <c>{"e":"start","time":"2026-09-25 20:11:03","map":"..."}</c>
/// <c>{"i":1,"ms":52,"x":124488.0,"y":-42997.0,"z":9253.0,"yaw":123.4,"d":0.0}</c>
/// <c>{"e":"map","ms":8412,"time":"...","map":"..."}</c>   （换图/传送时才写）
/// <c>{"e":"stop","time":"...","ms":96000,"points":1842,"lenM":178.7,"durS":96.0,"map":"..."}</c>
/// 时间对账：点上的 ms 是相对本次 start 的毫秒偏移，绝对时间 = start 的 time + ms。
///
/// **文件**：mod 目录 <c>trail-record.jsonl</c>（与 route-record.jsonl 分开，互不干扰）。
/// 缓冲写盘：每 100 点或每 2 秒落一次盘（不逐点写盘，避免 20Hz 的游戏线程文件 I/O）。
/// 站着不动不记点（位移 &lt; 5cm 跳过），所以文件里没有原地刷点的垃圾。
///
/// **稳定版**（<c>-p:Stable=true</c>）不编译本文件（csproj Compile Remove），玩家包里没有这两个键。
/// </summary>
internal static class TrailRecorder
{
    /// <summary>开关状态（True=正在录制）。</summary>
    public static bool Enabled { get; private set; }

    const int SampleIntervalMs = 50;      // 20 Hz 采样
    const double MinStepCm = 5.0;         // 与上一点位移小于这个数就不记（站着不动/原地微抖不刷点）
    const int FlushPoints = 100;          // 缓冲满 100 点落一次盘
    const int FlushMs = 2000;             // 或每 2 秒落一次盘
    const int MaxPoints = 300_000;        // 兜底上限（连续走约 4 小时），到顶自动停，防忘了关把盘写满

    static readonly object _bufLock = new();
    static readonly List<string> _buffer = new();
    static System.Threading.Timer? _timer;
    static int _inFlight;                 // 1=游戏线程上还有一个没消费的采样任务（防队列堆积）
    static long _skipped;                 // 因上一拍还没跑完而跳过的采样次数

    // 本次会话状态
    static int _points;
    static double _distCm;
    static DateTime _startTime;
    static bool _hasLast;
    static FVector _last;
    static string _lastMap = "";
    static long _lastFlushMs;
    static readonly System.Diagnostics.Stopwatch _clock = new System.Diagnostics.Stopwatch();

    static string FilePath => Path.Combine(
        AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName, "trail-record.jsonl");

    /// <summary>Ctrl+Z：开/关。开时新起一段（接着往文件后面追加，不覆盖以前的）。</summary>
    public static void Toggle()
    {
        if (Enabled) Stop();
        else Start();
    }

    static void Start()
    {
        if (Enabled) return;
        Enabled = true;
        _points = 0;
        _distCm = 0;
        _hasLast = false;
        _lastMap = "";
        _skipped = 0;
        _inFlight = 0;
        _lastFlushMs = 0;
        _startTime = DateTime.Now;
        _clock.Restart();
        lock (_bufLock) _buffer.Clear();   // 防上次异常残留

        string map = MapName();
        _lastMap = map;
        AppendLine("{\"e\":\"start\",\"time\":\"" + Ts(_startTime) + "\",\"map\":\"" + Esc(map) + "\"}");
        Flush();   // 立刻落一行，便于当场确认文件在写

        try
        {
            _timer = new System.Threading.Timer(OnTimer, null, SampleIntervalMs, SampleIntervalMs);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[轨迹录制] 定时器启动失败: {ex.Message}");
            Enabled = false;
            return;
        }
        A11yLog.Info($"[轨迹录制] 开（Ctrl+Z 关 / Ctrl+Shift+Z 清空全部）→ {FilePath}");
        A11yTolk.Speak("开始录制轨迹", true);
    }

    /// <summary>Ctrl+Z 关（也由 mod 卸载/热重载调用）：落盘并停止。
    /// 热重载时传 <paramref name="speak"/>=false，免得卸载瞬间还开口。</summary>
    public static void Stop(bool speak = true)
    {
        if (!Enabled) return;
        StopCore("用户关闭", speak);
    }

    /// <summary>停止 + 写 stop 行 + 落盘（<paramref name="speak"/>=false 时不播报，供删除流程用）。</summary>
    static void StopCore(string reason, bool speak = true)
    {
        Enabled = false;
        try { _timer?.Dispose(); } catch { }
        _timer = null;

        long ms = _clock.ElapsedMilliseconds;
        double lenM = _distCm / 100.0;
        AppendLine("{\"e\":\"stop\",\"time\":\"" + Ts(DateTime.Now) + "\",\"ms\":" + ms
                   + ",\"points\":" + _points
                   + ",\"lenM\":" + F(lenM)
                   + ",\"durS\":" + F(ms / 1000.0)
                   + ",\"map\":\"" + Esc(MapName()) + "\"}");
        Flush();

        A11yLog.Info($"[轨迹录制] 关（{reason}）：{_points} 点｜{F(lenM)}m｜{F(ms / 1000.0)}s"
                     + (_skipped > 0 ? $"｜跳过采样 {_skipped} 次（游戏线程忙）" : ""));
        if (speak) A11yTolk.Speak($"停止录制轨迹，共{_points}点，{(int)Math.Round(lenM)}米", true);
    }

    /// <summary>Ctrl+Shift+Z：<b>清空全部轨迹</b>——把 trail-record.jsonl 整份删掉，
    /// 正在录就先停掉再清，播报清掉了几段、多少点。
    /// <para><b>为什么是"清空全部"</b>（2026-10-13 用户要求）：「录制实时轨迹那个 Ctrl+Shift+Y 的
    /// 清空所有刚录制的轨迹的功能没了，帮我加回来」。本条原叫 <c>DeleteLast</c>——只删"刚才那一段"、
    /// 要连按才清得空；用户口径是"清空所有"，所以整份清掉，一次到位。</para>
    /// <para><b>2026-10-13 挂过又撤掉的兜底别名 Shift+Y</b>：11:01:13.487 那条实机日志
    /// <c>「Y 按下但修饰键组合没有绑定（Shift=是 Ctrl=否 Alt=否）」</c> 说明严格组合 Ctrl+Shift+Y 会因为
    /// "Ctrl 那一拍没读到"而落空（修饰键是派发那一瞬间现读的，<c>KeyboardPoller.cs:251</c>，
    /// 同文件 <c>:257</c> 就是这条日志），当天为此给 <see cref="ClearAll"/> 再挂了一条只要求 Shift 的别名；
    /// 随后用户要求撤掉——裸 Shift+Y 少一道修饰键、更容易被顺手按到，而这一按是**不可撤销的整份清空**。
    /// <para><b>2026-10-19 换成 Ctrl+Shift+Z</b>（同上「又出问题了」那次）：键位改成 Z 之后，清空只剩
    /// <c>Ctrl+Shift+Z</c> 一条（<c>KeyBindings.cs</c> 的 <c>kb.diag.trailClear</c>）；万一以后又发现
    /// Ctrl 那一拍读不到，别再挂裸 Shift 别名，改成换成不带 Ctrl 的另一个独立键。</para></summary>
    public static void ClearAll()
    {
        bool wasRecording = Enabled;
        if (wasRecording) StopCore("清空前先停", speak: false);

        int segs = 0, points = 0;
        try
        {
            if (!File.Exists(FilePath))
            {
                A11yLog.Info("[轨迹录制] 清空：没有轨迹文件");
                A11yTolk.Speak("没有可清空的轨迹", true);
                return;
            }

            foreach (var line in File.ReadAllLines(FilePath))
            {
                if (line.IndexOf("\"e\":\"start\"", StringComparison.Ordinal) >= 0) segs++;
                else if (line.IndexOf("\"i\":", StringComparison.Ordinal) >= 0) points++;
            }

            File.Delete(FilePath);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[轨迹录制] 清空失败: {ex.Message}");
            A11yTolk.Speak("清空轨迹失败", true);
            return;
        }

        A11yLog.Info($"[轨迹录制] 已清空全部轨迹（{segs} 段 / {points} 点）{(wasRecording ? "，录制已停止" : "")}");
        A11yTolk.Speak(wasRecording
            ? $"已停止并清空全部轨迹，共{segs}段{points}点"
            : $"已清空全部轨迹，共{segs}段{points}点", true);
    }

    // ── 采样 ────────────────────────────────────────────────────────────────

    /// <summary>定时器回调（线程池线程）：投一个采样任务到游戏线程，上一拍还没跑完就跳过这一拍。</summary>
    static void OnTimer(object? _)
    {
        if (!Enabled) return;
        try
        {
            if (System.Threading.Interlocked.CompareExchange(ref _inFlight, 1, 0) != 0)
            {
                _skipped++;
                return;
            }
            FThreading.RunOnGameThread(() =>
            {
                try { Sample(); }
                catch (Exception ex) { A11yLog.Warning($"[轨迹录制] 采样异常: {ex.Message}"); }
                finally { System.Threading.Interlocked.Exchange(ref _inFlight, 0); }
            });
        }
        catch
        {
            System.Threading.Interlocked.Exchange(ref _inFlight, 0);
        }
    }

    /// <summary>游戏线程上采一个点（读不到玩家/没动/到上限时不写）。</summary>
    static void Sample()
    {
        if (!Enabled) return;

        var pawn = WkUtils.GetControlledPawn();
        if (pawn == null || pawn.IsDestroyed) return;
        var p = pawn.GetActorLocation();

        if (_hasLast)
        {
            double dx = p.X - _last.X, dy = p.Y - _last.Y, dz = p.Z - _last.Z;
            if (Math.Sqrt(dx * dx + dy * dy + dz * dz) < MinStepCm) return;   // 没动：不记
        }

        if (_points >= MaxPoints)
        {
            A11yLog.Warning($"[轨迹录制] 已达上限 {MaxPoints} 点，自动停止");
            StopCore("达上限", speak: false);
            A11yTolk.Speak("轨迹已达上限，已自动停止", true);
            return;
        }

        long ms = _clock.ElapsedMilliseconds;
        double seg = _hasLast ? Dist(_last, p) : 0;
        _distCm += seg;
        _points++;

        string map = MapName();
        if (!string.Equals(map, _lastMap, StringComparison.Ordinal))
        {
            _lastMap = map;
            AppendLine("{\"e\":\"map\",\"ms\":" + ms + ",\"time\":\"" + Ts(DateTime.Now)
                       + "\",\"map\":\"" + Esc(map) + "\"}");
        }

        double yaw = 0;
        try { yaw = PathGuidance.GetPlayerYaw(); } catch { }

        AppendLine("{\"i\":" + _points + ",\"ms\":" + ms
                   + ",\"x\":" + F(p.X) + ",\"y\":" + F(p.Y) + ",\"z\":" + F(p.Z)
                   + ",\"yaw\":" + F(yaw) + ",\"d\":" + F(seg) + "}");

        _last = p;
        _hasLast = true;

        if (_points % FlushPoints == 0 || ms - _lastFlushMs >= FlushMs)
        {
            _lastFlushMs = ms;
            Flush();
        }
    }

    // ── 写盘 / 工具 ─────────────────────────────────────────────────────────

    static void AppendLine(string line)
    {
        lock (_bufLock) _buffer.Add(line);
    }

    /// <summary>把缓冲区落盘（增量追加，不覆盖以前的段）。</summary>
    static void Flush()
    {
        string[] batch;
        lock (_bufLock)
        {
            if (_buffer.Count == 0) return;
            batch = _buffer.ToArray();
            _buffer.Clear();
        }
        try
        {
            File.AppendAllText(FilePath, string.Join("\n", batch) + "\n", new UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[轨迹录制] 写盘失败: {ex.Message}");
        }
    }

    /// <summary>当前关卡包名（拿不到就空串）。</summary>
    static string MapName()
    {
        try { return GameState.CurrentMapName ?? ""; }
        catch { return ""; }
    }

    static double Dist(FVector a, FVector b)
    {
        double dx = b.X - a.X, dy = b.Y - a.Y, dz = b.Z - a.Z;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    static string Ts(DateTime t) => t.ToString("yyyy-MM-dd HH:mm:ss");

    // 注意：不能写裸 CultureInfo —— B1UI.GSUI 里也有同名类型（全局 using），必须全限定（同 RouteRecorder）
    static string F(double v) => v.ToString("F1", System.Globalization.CultureInfo.InvariantCulture);

    static string Esc(string s) =>
        string.IsNullOrEmpty(s) ? "" : s.Replace("\\", "\\\\").Replace("\"", "\\\"");
}
#endif
