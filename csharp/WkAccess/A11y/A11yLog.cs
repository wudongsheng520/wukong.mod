using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace WkAccess.A11y;

/// <summary>
/// 日志系统：控制台输出 + 文件日志。
///
/// 文件日志默认写入 mod 所在文件夹下的 WkAccess.log，
/// 支持按级别过滤，启动时截断过大的日志文件 (阈值 5MB)。
///
/// 使用方式：
///   A11yLog.Init();                     // 控制台 + 文件日志初始化
///   A11yLog.Info(...) / Warning(...) / Error(...)
///   A11yLog.Deinit();                   // Mod 卸载时关闭文件
/// </summary>
public class A11yLog
{
    const string LOG_PREFIX = "A11y";
    /// <summary>当前日志文件名。</summary>
    const string LOG_FILE_NAME = "WkAccess.log";
    /// <summary>保留的历史日志份数（.1 ~ .5）。加上当前正在写的 WkAccess.log，盘上共 6 个文件。</summary>
    const int KEEP_LOG_FILES = 5;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetConsoleOutputCP(uint wCodePageID);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetConsoleCP(uint wCodePageID);
    [DllImport("kernel32.dll")]
    private static extern IntPtr GetStdHandle(int nStdHandle);
    const int STD_OUTPUT_HANDLE = -11;

    // ── 文件日志状态 ──
    const string DefaultModDir = "\0";           // 哨兵值：表示"使用默认 mod 目录"
    static readonly object _fileLock = new();
    static StreamWriter? _fileWriter;
    static LogType _fileMinLevel = LogType.Debug;
    // 2026-10-11 清理：这里原来还有一个 _filePath（"当前日志文件路径"），只在下面两处赋值、
    // 全仓没有任何一处读它（日志文件名在 OpenWriter 那一刻就定死了，后面不需要再回查），已删。
    /// <summary>500ms 定时冲刷（2026-08-27 性能优化：关 AutoFlush 后批量落盘，替代每行同步 flush）。
    /// <b>2026-10-12 性能改造 §0.4</b>：空缓冲时不再每 500 毫秒空敲一次盘——见 <see cref="_dirty"/>。</summary>
    static System.Threading.Timer? _flushTimer;
    /// <summary>缓冲区里有还没落盘的行（2026-10-12 §0.4）。只有真写过行才置位，
    /// <see cref="Flush"/> 落盘后清掉；空闲期（日志不动）那一支 500ms 表因此只做一次布尔判断。</summary>
    static volatile bool _dirty;
    /// <summary>是否有可用控制台句柄（GUI 宿主无控制台时 Console 写很慢，直接短路）。</summary>
    static bool _hasConsole;
    /// <summary>当前控制台颜色（换色缓存：颜色没变就不调 ForegroundColor/ResetColor，2026-08-27）。</summary>
    static ConsoleColor? _lastConsoleColor;

    #region Public API 公共API

    /// <summary>
    /// 初始化日志系统：设置控制台 UTF-8 编码，启动文件日志。
    /// 文件默认写入 mod 所在文件夹下的 WkAccess.log；每次启动轮换，最多保留
    /// <see cref="KEEP_LOG_FILES"/> 个（WkAccess.log + .1 + .2 ……），更旧的删除。
    /// </summary>
    /// <param name="fileLogDir">日志目录，默认使用 mod DLL 所在目录。设为空字符串禁用文件日志。</param>
    /// <param name="fileMinLevel">文件日志最低级别，默认 Debug（全部写入）</param>
    public static void Init(string? fileLogDir = DefaultModDir, LogType fileMinLevel = LogType.Debug)
    {
        SetConsoleCP(65001);
        SetConsoleOutputCP(65001);
        try { Console.OutputEncoding = Encoding.UTF8; } catch { }
        _hasConsole = HasConsoleHandle();

        if (string.IsNullOrEmpty(fileLogDir)) return;
        if (fileLogDir == DefaultModDir) fileLogDir = GetDefaultLogDir();

        _fileMinLevel = fileMinLevel;
        var filePath = Path.Combine(fileLogDir, LOG_FILE_NAME);
        try { Directory.CreateDirectory(fileLogDir); } catch { }
        RotateLogFiles(filePath);

        if (_hasConsole) Console.WriteLine($"[A11y] Log file: {filePath}");

        lock (_fileLock)
        {
            _fileWriter = TryOpenWriter(filePath);
            if (_fileWriter == null)
            {
                // 2026-10-05：热重载残留的上一份程序集还占着 WkAccess.log（Mono 卸载不掉程序集、
                // 它的 StreamWriter 句柄没关，实机撞到过：整场一条文件日志都没有），换文件名写。
                var alt = Path.Combine(fileLogDir, $"WkAccess-{DateTime.Now:yyyyMMdd-HHmmss}.log");
                _fileWriter = TryOpenWriter(alt);
                if (_fileWriter != null)
                {
                    if (_hasConsole) Console.WriteLine($"[A11y] 主日志被占用，本场改写: {alt}");
                    _fileWriter.WriteLine($"--- Session start @ {DateTime.Now:yyyy-MM-dd HH:mm:ss} ---"
                                          + $"（主日志被上一份实例占用，本场写 {Path.GetFileName(alt)}）");
                }
            }
            else
            {
                _fileWriter.WriteLine($"--- Session start @ {DateTime.Now:yyyy-MM-dd HH:mm:ss} ---");
            }
            _dirty = true;   // 上面那几行开场白也要落盘（2026-10-12 §0.4）
        }

        _flushTimer = new System.Threading.Timer(_ =>
        {
            try { Flush(); } catch { }
        }, null, 500, 500);
    }

    /// <summary>mod 所在目录（日志写这儿，性能录制文件也写这儿，2026-11-29）。
    /// 只问程序集位置，不依赖 <see cref="Init"/>，任何时候调用都安全。</summary>
    public static string ModDir => GetDefaultLogDir();

    /// <summary>检测进程是否有可用控制台输出句柄（无效/空句柄 = 无控制台）。</summary>
    static bool HasConsoleHandle()
    {
        try
        {
            var h = GetStdHandle(STD_OUTPUT_HANDLE);
            return h != IntPtr.Zero && h != new IntPtr(-1);
        }
        catch { return true; }   // 检测失败保守按有控制台处理
    }

    /// <summary>开一个日志写入器；开不了（路径被上一份程序集占着/无权限）返回 null（2026-10-05）。</summary>
    static StreamWriter? TryOpenWriter(string path)
    {
        try
        {
            return new StreamWriter(path, append: true, Encoding.UTF8)
            {
                AutoFlush = false   // 2026-08-27：关自动刷，改 500ms 定时批量落盘（Error 立即刷）
            };
        }
        catch { return null; }
    }

    /// <summary>立即冲刷文件缓冲（定时器/Deinit/Error 路径调用）。
    /// <b>2026-10-12 §0.4</b>：没有新行时连锁都不进（原来每 500 毫秒无条件 Flush 一次空缓冲）。</summary>
    public static void Flush()
    {
        try
        {
            if (!_dirty) return;   // 没新内容：空转期的定时器开销归零
            lock (_fileLock)
            {
                try { _fileWriter?.Flush(); _dirty = false; } catch { }
            }
        }
        catch { }
    }

    /// <summary>关闭文件日志（Mod 卸载时调用）。</summary>
    public static void Deinit()
    {
        try { _flushTimer?.Dispose(); } catch { }
        _flushTimer = null;
        lock (_fileLock)
        {
            if (_fileWriter != null)
            {
                try
                {
                    _fileWriter.WriteLine($"--- Session end @ {DateTime.Now:yyyy-MM-dd HH:mm:ss} ---");
                    _fileWriter.Flush();   // 最后一次冲刷（2026-08-27：关 AutoFlush 后必须手动刷）
                    _fileWriter.Close();
                }
                catch { }
                _fileWriter = null;
            }
        }
    }

    public static void Debug(string message) => Write(LogType.Debug, message);

    public static void Info(string message) => Write(LogType.Info, message);

    public static void Warning(string message) => Write(LogType.Warning, message);

    public static void Error(string message) => Write(LogType.Error, message);

    #endregion

    #region Write 核心写入

    static void Write(LogType type, string message)
    {
        if (string.IsNullOrEmpty(message)) return;

        var line = FormatLine(type, message, out var color);
        WriteToConsole(line, color);
        WriteToFile(type, line);
    }

    #endregion

    #region 格式化

    public enum LogType
    {
        Error,
        Warning,
        Info,
        Debug
    }

    static string FormatLine(LogType type, string text, out ConsoleColor color)
    {
        var ts = DateTime.Now.ToString("HH:mm:ss.fff");
        var level = type switch
        {
            LogType.Error => "E",
            LogType.Warning => "W",
            LogType.Info => "I",
            LogType.Debug => "D",
            _ => "?",
        };
        color = type switch
        {
            LogType.Error => ConsoleColor.Red,
            LogType.Warning => ConsoleColor.Yellow,
            LogType.Info => ConsoleColor.White,
            LogType.Debug => ConsoleColor.Gray,
            _ => ConsoleColor.DarkMagenta,
        };
        return $"{ts} [{level}] [{LOG_PREFIX}] {text}";
    }

    #endregion

    #region 控制台输出

    static void WriteToConsole(string message, ConsoleColor color)
    {
        if (!_hasConsole || string.IsNullOrEmpty(message)) return;   // 无控制台直接短路（2026-08-27）
        try
        {
            // 换色缓存：颜色没变就不调 ForegroundColor（避免每条 Set/Reset，2026-08-27）
            if (_lastConsoleColor != color)
            {
                Console.ForegroundColor = color;
                _lastConsoleColor = color;
            }
            Console.WriteLine(message);
        }
        catch { }   // 控制台异常不影响主流程
    }

    #endregion

    #region 文件输出

    static void WriteToFile(LogType type, string line)
    {
        if (_fileWriter == null) return;
        if (type > _fileMinLevel) return;

        try
        {
            lock (_fileLock)
            {
                _fileWriter?.WriteLine(line);
                _dirty = true;   // 2026-10-12 §0.4：有内容才让 500ms 表真去敲盘

                // Error 立即落盘（关键日志不丢）；其余由 500ms 定时冲刷批量写（2026-08-27）
                if (type == LogType.Error)
                {
                    _fileWriter?.Flush();
                    _dirty = false;
                }
                // 2026-09-30：原来这里每 200 行查一次文件大小、超 5MB 就把末尾 1MB
                // 读出来整份重写（游戏线程上的同步读+写，周期性卡顿）。改成启动时轮换后，
                // 写入路径不再有任何文件大小检查。
            }
        }
        catch { }   // 磁盘异常不影响游戏线程（2026-08-27）
    }

    /// <summary>
    /// 启动时轮换日志：把现有 WkAccess.log 挪成 .1，原 .1 挪成 .2 …… 超过
    /// <see cref="KEEP_LOG_FILES"/> 个的删掉。这样每次启动拿到一份干净的新文件，
    /// 写入路径不需要再做"读末尾再整份重写"的大小裁剪（那是游戏线程上的卡顿源）。
    ///
    /// 2026-09-30 修的坑：原来直接用 <c>File.Move</c> 顺移，而**目标文件已存在时
    /// File.Move 会直接抛异常**（它不覆盖）。于是从第二次启动起 .1~.5 都在，
    /// ② 的第一趟就抛、.1 永远腾不出来，③ 也抛 —— 整条链从那一刻起彻底卡死、只涨不轮换：
    /// 实机 WkAccess.log 里堆了 **35 次会话**（一直回溯到 06:48，而 .1 停在 06:48）。
    /// 现在每步先删目标再移；删/移失败仍按原样退化为追加。
    /// </summary>
    static void RotateLogFiles(string filePath)
    {
        try
        {
            // ① 先删掉所有序号 > KEEP_LOG_FILES 的历史文件（含早前版本可能留下的残留，
            //    比如旧机制留下的 .6/.7…），否则它们的槽位不会被顺移覆盖，会一直堆在盘上。
            for (int i = KEEP_LOG_FILES + 1; i <= KEEP_LOG_FILES + 24; i++)
            {
                try { if (File.Exists($"{filePath}.{i}")) File.Delete($"{filePath}.{i}"); } catch { }
            }

            // ② 从最老的往新的顺移（倒序，避免互相覆盖）
            for (int i = KEEP_LOG_FILES - 1; i >= 1; i--)
                MoveOver($"{filePath}.{i}", $"{filePath}.{i + 1}");

            // ③ 当前日志挪成 .1，本次启动从空文件开始
            MoveOver(filePath, $"{filePath}.1");
        }
        catch
        {
            // 轮换失败不影响本次启动：退化为继续往当前文件追加（下次启动再试）
        }
    }

    /// <summary>把 <paramref name="from"/> 挪到 <paramref name="to"/>，目标已存在先删掉
    /// （File.Move 不覆盖——这就是 2026-09-30 那条"轮换卡死"的根因）。源文件不存在就什么都不做；
    /// 被旧程序集残留的 StreamWriter 占着时抛异常，在这里吞掉、由调用方退化为追加。</summary>
    static void MoveOver(string from, string to)
    {
        try
        {
            if (!File.Exists(from)) return;
            if (File.Exists(to)) File.Delete(to);
            File.Move(from, to);
        }
        catch { }
    }

    /// <summary>获取默认日志目录：mod DLL 所在目录（Release）/ CSharpLoader/Mods/（Develop）。</summary>
    static string GetDefaultLogDir()
    {
        var loc = typeof(A11yLog).Assembly.Location;
        if (!string.IsNullOrEmpty(loc))
            return Path.GetDirectoryName(loc) ?? ".";
        // Develop mode: assembly in-memory, construct path from mod directory
        var baseDir = AppDomain.CurrentDomain.BaseDirectory ?? ".";
        var modsDir = Path.Combine(baseDir, Common.ModDir);
        if (Directory.Exists(modsDir))
        {
            var name = typeof(A11yLog).Assembly.GetName().Name ?? "";
            // Strip timestamp suffix added by CSharpManager in Develop mode
            foreach (var dir in Directory.GetDirectories(modsDir))
            {
                var dirName = Path.GetFileName(dir);
                if (name.StartsWith(dirName, StringComparison.OrdinalIgnoreCase))
                    return dir;
            }
        }
        return baseDir;
    }

    #endregion
}
