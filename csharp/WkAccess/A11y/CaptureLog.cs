namespace WkAccess.A11y;

/// <summary>
/// 战斗捕获日志（Ctrl+W，2026-09-21 用户需求）——用户要的"补货开关"：
/// 打怪/打 Boss 之前手动按开，打完自己按关，期间把战斗前后的一切写进独立文件
/// <c>WkAccess-capture.log</c>（不混主日志）。
///
/// **为什么独立文件**：主日志超 5MB 会截断（只留末尾 1MB），捕获量大、又必须整段留着复盘；
/// 分开写也能让"这一把抓下来的东西"一眼找到，不用在几万行主日志里刨。
///
/// **抓什么**（内容侧见 <c>BM/Diag/CaptureProbe.cs</c>）：游戏音效事件名（Wwise 事件名 + 调用方）、
/// 教学引导节点（DSGuide 节点 ID + 标题/正文）、掉落物品（DSDropMain 掉的是什么/多少个）、
/// 被击杀单位（含小怪：名字/ResID/血条类型/距离）、敌人与玩家状态快照（2 秒一张）、
/// 界面页面的全字段 + 控件树文本转储。
///
/// **目的**（用户原话）：先搞清楚"打死怪几秒后响的那一声游戏音效到底在提示什么"，
/// 以后好让 mod 在同一个音效再响的时候直接把内容播出来。
///
/// 容量 / 自停：写入超 12MB 时只保留末尾 3MB；开启满 20 分钟自动关闭（防忘关写爆磁盘）。
/// 线程：写盘加锁 + 500ms 定时冲刷（与 A11yLog 同款，AutoFlush 关）。
/// </summary>
public static class CaptureLog
{
    /// <summary>捕获中（volatile：游戏线程写、键盘线程/定时器读）。</summary>
    public static volatile bool Enabled;

    /// <summary>开启多久自动关闭（毫秒）。</summary>
    public const int AutoOffMs = 20 * 60 * 1000;

    /// <summary>超过这个大小就截断。</summary>
    const long TrimBytes = 12L * 1024 * 1024;
    /// <summary>截断时保留的末尾大小。</summary>
    const long KeepBytes = 3L * 1024 * 1024;

    static readonly object _lock = new();
    static StreamWriter? _w;
    static string? _path;
    static System.Threading.Timer? _timer;
    static int _startTick;
    static long _written;

    /// <summary>本次捕获已写行数。</summary>
    public static long Lines { get; private set; }

    /// <summary>捕获文件路径（未 Init 时为 null）。</summary>
    public static string? FilePath => _path;

    /// <summary>设置捕获文件路径（ModMain.Init 调一次；目录 = mod 所在目录）。</summary>
    public static void Init(string modDir)
    {
        try { _path = Path.Combine(modDir, "WkAccess-capture.log"); }
        catch { _path = null; }
    }

    /// <summary>开捕获。返回 false = 打不开文件（已写主日志警告）。</summary>
    public static bool Start()
    {
        if (Enabled) return true;
        try
        {
            var path = _path;
            if (string.IsNullOrEmpty(path)) return false;
            try { Directory.CreateDirectory(Path.GetDirectoryName(path!) ?? "."); } catch { }
            TrimIfTooBig(path!);

            lock (_lock)
            {
                _w = new StreamWriter(path!, append: true, System.Text.Encoding.UTF8) { AutoFlush = false };
                _w.WriteLine($"=== 捕获开始 @ {DateTime.Now:yyyy-MM-dd HH:mm:ss} ===");
                _written = 0;
                Lines = 0;
            }
            Enabled = true;
            _startTick = Environment.TickCount;
            _timer?.Dispose();
            _timer = new System.Threading.Timer(_ => Tick(), null, 500, 500);
            return true;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[Capture] 开启失败: {ex.Message}");
            Enabled = false;
            return false;
        }
    }

    /// <summary>关捕获（写结束行并关闭文件）。</summary>
    public static void Stop(string why)
    {
        Enabled = false;
        try { _timer?.Dispose(); } catch { }
        _timer = null;
        lock (_lock)
        {
            try
            {
                if (_w != null)
                {
                    _w.WriteLine($"=== 捕获结束 @ {DateTime.Now:yyyy-MM-dd HH:mm:ss}（{why}，本次共 {Lines} 行）===");
                    _w.Flush();
                    _w.Close();
                }
            }
            catch { }
            _w = null;
        }
    }

    /// <summary>写一行捕获内容（未开启时直接返回，零开销）。</summary>
    public static void Log(string tag, string msg)
    {
        if (!Enabled || string.IsNullOrEmpty(msg)) return;
        try
        {
            lock (_lock)
            {
                if (_w == null) return;
                var line = $"{DateTime.Now:HH:mm:ss.fff} [{tag}] {msg}";
                _w.WriteLine(line);
                _written += line.Length + 2;
                Lines++;
            }
        }
        catch { }
    }

    /// <summary>立即冲刷（定时器 / 关闭前调）。</summary>
    public static void Flush()
    {
        try { lock (_lock) { try { _w?.Flush(); } catch { } } } catch { }
    }

    static void Tick()
    {
        try
        {
            Flush();
            if (!Enabled) return;

            // 超时自动关（防忘关把文件写爆）
            if (Environment.TickCount - _startTick >= AutoOffMs)
            {
                Log("捕获", $"已开启 {AutoOffMs / 60000} 分钟，自动关闭（防忘关）");
                Stop("超时自动关闭");
                FThreading.RunOnGameThread(() =>
                {
                    try { A11yTolk.Speak("捕获已自动关闭", interrupt: true); } catch { }
                });
                return;
            }

            // 太大就截断续写（保留末尾，便于一眼看最近的战斗）
            if (_written > TrimBytes) Rollover();
        }
        catch { }
    }

    /// <summary>文件过大：关掉 → 只留末尾 → 续写。</summary>
    static void Rollover()
    {
        var path = _path;
        lock (_lock)
        {
            try { _w?.Flush(); _w?.Close(); } catch { }
            _w = null;
        }
        if (string.IsNullOrEmpty(path)) { Enabled = false; return; }
        TrimIfTooBig(path!);
        lock (_lock)
        {
            try
            {
                _w = new StreamWriter(path!, append: true, System.Text.Encoding.UTF8) { AutoFlush = false };
                _w.WriteLine($"=== 捕获续写 @ {DateTime.Now:HH:mm:ss}（前文超过 12MB，已只留末尾 3MB）===");
                _written = 0;
            }
            catch { }
        }
    }

    /// <summary>文件超限时只保留末尾 KeepBytes（从行首对齐，避免截出半个 UTF-8 字符）。</summary>
    static void TrimIfTooBig(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length <= TrimBytes) return;
            var bytes = File.ReadAllBytes(path);
            int start = (int)Math.Max(0, bytes.Length - KeepBytes);
            while (start < bytes.Length && bytes[start] != (byte)'\n') start++;
            if (start < bytes.Length) start++;
            var tail = new byte[bytes.Length - start];
            Buffer.BlockCopy(bytes, start, tail, 0, tail.Length);
            File.WriteAllBytes(path, tail);
        }
        catch { }
    }
}
