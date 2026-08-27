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
    const long MAX_FILE_SIZE = 5 * 1024 * 1024;   // 5 MB，超过则截断
    const long KEEP_FILE_SIZE = 1 * 1024 * 1024;   // 保留 1 MB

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
    static string? _filePath;                    // 当前日志文件路径（周期尺寸检查用）
    static int _linesSinceSizeCheck;
    /// <summary>500ms 定时冲刷（2026-08-27 性能优化：关 AutoFlush 后批量落盘，替代每行同步 flush）。</summary>
    static System.Threading.Timer? _flushTimer;
    /// <summary>是否有可用控制台句柄（GUI 宿主无控制台时 Console 写很慢，直接短路）。</summary>
    static bool _hasConsole;
    /// <summary>当前控制台颜色（换色缓存：颜色没变就不调 ForegroundColor/ResetColor，2026-08-27）。</summary>
    static ConsoleColor? _lastConsoleColor;

    #region Public API 公共API

    /// <summary>
    /// 初始化日志系统：设置控制台 UTF-8 编码，启动文件日志。
    /// 文件默认写入 mod 所在文件夹下的 WkAccess.log，超过 5MB 自动截断保留末尾 1MB。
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
        var filePath = Path.Combine(fileLogDir, "WkAccess.log");
        _filePath = filePath;
        try { Directory.CreateDirectory(fileLogDir); } catch { }
        ManageFileSize(filePath);

        if (_hasConsole) Console.WriteLine($"[A11y] Log file: {filePath}");

        lock (_fileLock)
        {
            _fileWriter = new StreamWriter(filePath, append: true, Encoding.UTF8)
            {
                AutoFlush = false   // 2026-08-27：关自动刷，改 500ms 定时批量落盘（Error 立即刷）
            };
            _fileWriter.WriteLine($"--- Session start @ {DateTime.Now:yyyy-MM-dd HH:mm:ss} ---");
        }

        _flushTimer = new System.Threading.Timer(_ =>
        {
            try { Flush(); } catch { }
        }, null, 500, 500);
    }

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

    /// <summary>运行时切换文件日志级别（排查时开 Debug，平时 Info）。</summary>
    public static void SetFileLevel(LogType level) => _fileMinLevel = level;

    /// <summary>立即冲刷文件缓冲（定时器/Deinit/Error 路径调用）。</summary>
    public static void Flush()
    {
        try
        {
            lock (_fileLock)
            {
                try { _fileWriter?.Flush(); } catch { }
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
        Off,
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

                // Error 立即落盘（关键日志不丢）；其余由 500ms 定时冲刷批量写（2026-08-27）
                if (type == LogType.Error) _fileWriter?.Flush();

                // 周期尺寸检查（2026-08-09 修复：原只在启动时裁剪，长会话无限增长）：
                // 每 200 行看一眼，超限则关闭写入器 → 裁剪 → 重新打开（避免与打开句柄冲突）
                if (++_linesSinceSizeCheck >= 200 && _filePath != null && _fileWriter != null)
                {
                    _linesSinceSizeCheck = 0;
                    try
                    {
                        if (new FileInfo(_filePath).Length > MAX_FILE_SIZE)
                        {
                            _fileWriter.Close();
                            _fileWriter = null;
                            ManageFileSize(_filePath);
                            _fileWriter = new StreamWriter(_filePath, append: true, Encoding.UTF8) { AutoFlush = false };
                            _fileWriter.WriteLine($"--- 日志已截断 @ {DateTime.Now:yyyy-MM-dd HH:mm:ss} ---");
                        }
                    }
                    catch
                    {
                        // 截断失败不影响主流程（下次检查重试）
                    }
                }
            }
        }
        catch { }   // 磁盘异常不影响游戏线程（2026-08-27）
    }

    /// <summary>
    /// 文件超过 MAX_FILE_SIZE 时，保留末尾 KEEP_FILE_SIZE 字节。
    /// 用简单读取-截断-重写的方式，不依赖第三方库。
    /// </summary>
    static void ManageFileSize(string filePath)
    {
        if (!File.Exists(filePath)) return;

        try
        {
            var fi = new FileInfo(filePath);
            if (fi.Length <= MAX_FILE_SIZE) return;

            // 保留末尾 KEEP_FILE_SIZE 字节
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
            var keep = Math.Min(KEEP_FILE_SIZE, fs.Length);
            fs.Seek(-keep, SeekOrigin.End);
            var buf = new byte[keep];
            _ = fs.Read(buf, 0, buf.Length);

            // 跳过第一行（可能被截断），写入新文件
            var text = Encoding.UTF8.GetString(buf);
            var firstNewline = text.IndexOf('\n');
            if (firstNewline > 0) text = text.Substring(firstNewline + 1);

            File.WriteAllText(filePath, $"[日志截断 — 保留最近条目]\n{text}", Encoding.UTF8);
        }
        catch
        {
            // 截断失败不影响主流程
        }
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
