using System.Text;

namespace WkAccess.A11y;

/// <summary>
/// 复查播报记录（2026-09-21 用户方案；2026-10-02 起入口 = F3 设置菜单首页 →「复查记录」→ 回车，
/// 原 Ctrl+L 键已按用户要求撤掉）。
///
/// 由来：掉落/教学/弹窗的播报经常被后来的播报抢断——玩家打完 boss 以为领完了，转头去扫周围，
/// 这时"获得X"才冒出来，前半句已经没了；事后想问"这波到底得了什么"没处查。
/// 这里把**当时真念出去的那一句**攒起来，随时能翻回去听。
///
/// 记什么（用户拍板，别的都不记）：
///   ① 掉落（<see cref="WkAccess.BM.UI.PopupSpeaker"/> 读 UIMDropMain 面板念的"获得X×N"；
///      2026-09-28 回退到最原始的面板路，中途的数据侧 DropAnnouncer / 记账本 DropLedger 都已删除）
///   ② 教学（横幅 <see cref="WkAccess.BM.UI.GuideTipSpeaker"/> + 图文弹窗 GuidePopboxSpeaker）
///   ③ 游戏自己冒出来的弹窗 + 打坐奖励 + 升级（都在 PopupSpeaker 里）
/// 不记：扫描、导航、交互提示（上香/宝箱/采集物）、页面名、喝葫芦回复、危险/击杀播报——
/// 那些是"当下型"（只描述你此刻眼前的样子），记历史全是噪音，站在土地庙前来回横跳就能刷爆。
///
/// 落盘：mod 目录下 <see cref="FILE_NAME"/>，一行一条纯文本，**每条"打开→写一行→关掉"**：
///   好处 1：程序不长期占着文件，你随时能在资源管理器里删掉它；
///   好处 2：热重载（Ctrl+F5）甚至卸载重装 mod，记录都还在（下次 Init 自动读回来）。
/// 上限 <see cref="MAX_ENTRIES"/> 条，超了开机时裁掉最老的（先写临时文件再替换，防中途崩了整份丢）。
///
/// 一条 = 当时念出去的那一句（掉落那 350ms 合并成一句的算一条），这样"我漏听了哪句"能对上。
/// <see cref="DEDUP_MS"/> 内同内容只留一条（同一个教学反复触发不刷屏）。
/// </summary>
public static class SpeechHistory
{
    public const string FILE_NAME = "复查记录.txt";
    const int MAX_ENTRIES = 2000;
    const int DEDUP_MS = 5000;

    /// <summary>带 BOM 的 UTF-8：记事本/读屏打开中文不乱码。</summary>
    static readonly Encoding Utf8 = new UTF8Encoding(true);
    static readonly object _lock = new object();
    static readonly List<string> _items = new List<string>();

    static string? _path;
    static string? _lastText;      // 5 秒去重用
    static int _lastAt;
    static bool _writeWarned;      // 写盘失败只提示一次（防刷日志）
    static volatile bool _alive = true;

    /// <summary>开机/热重载：定位文件 → 读回历史。dir = mod 目录。</summary>
    public static void Init(string dir)
    {
        _alive = true;
        string? path;
        lock (_lock)
        {
            _items.Clear();
            _lastText = null;
            _lastAt = 0;
            _writeWarned = false;
            _path = string.IsNullOrEmpty(dir) ? null : Path.Combine(dir, FILE_NAME);
            path = _path;
        }
        if (path == null) return;
        Load(path);
    }

    static void Load(string path)
    {
        string[] lines;
        try
        {
            if (!File.Exists(path))
            {
                A11yLog.Info($"[Review] 记录文件还没建（本次从空开始）: {path}");
                return;
            }
            lines = File.ReadAllLines(path, Encoding.UTF8);   // BOM 自动识别
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[Review] 记录文件读取失败（本次从空开始）: {ex.Message}");
            return;
        }

        var kept = new List<string>();
        foreach (var l in lines)
        {
            if (string.IsNullOrWhiteSpace(l)) continue;
            kept.Add(l.Trim());
        }
        bool trimmed = kept.Count > MAX_ENTRIES;
        if (trimmed) kept.RemoveRange(0, kept.Count - MAX_ENTRIES);

        lock (_lock)
        {
            _items.Clear();
            _items.AddRange(kept);
        }
        if (trimmed) Trim(path, kept);
        A11yLog.Info($"[Review] 复查记录已载入 {kept.Count} 条: {path}");
    }

    /// <summary>超上限裁剪：先写临时文件再替换（崩在半路也不会把整份记录弄丢）。</summary>
    static void Trim(string path, List<string> kept)
    {
        var tmp = path + ".tmp";
        try
        {
            File.WriteAllLines(tmp, kept, Utf8);
            if (File.Exists(path)) File.Replace(tmp, path, null);
            else File.Move(tmp, path);
            A11yLog.Info($"[Review] 记录超过 {MAX_ENTRIES} 条，已裁掉最老的");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[Review] 记录裁剪失败（不影响新记录追加）: {ex.Message}");
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    /// <summary>记一条（在"决定念什么"之后调用，任何线程都可能调）。空文本自动忽略。</summary>
    public static void Add(string? text)
    {
        if (!_alive || string.IsNullOrEmpty(text)) return;
        var t = text!.Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (t.Length == 0) return;

        int now = Environment.TickCount;
        lock (_lock)
        {
            if (_path == null) return;
            if (t == _lastText && now - _lastAt < DEDUP_MS) return;   // 同内容 5 秒内只留一条
            _lastText = t;
            _lastAt = now;

            _items.Add(t);
            if (_items.Count > MAX_ENTRIES) _items.RemoveRange(0, _items.Count - MAX_ENTRIES);

            try { File.AppendAllText(_path, t + Environment.NewLine, Utf8); }
            catch (Exception ex)
            {
                if (!_writeWarned)
                {
                    _writeWarned = true;
                    A11yLog.Warning($"[Review] 记录写盘失败（后续不再重复提示）: {ex.Message}");
                }
            }
        }
        A11yLog.Debug($"[Review] 记录: {t}");
    }

    /// <summary>清空（原 <c>Ctrl+Shift+L</c>；2026-10-02 起由复查门内 <c>Ctrl+回车</c> 调用，
    /// 见 <see cref="WkAccess.BM.UI.ReviewMode.ClearAll"/>）：内存清掉 + **文件删掉**。返回清掉的条数。</summary>
    public static int Clear()
    {
        int n;
        string? path;
        lock (_lock)
        {
            n = _items.Count;
            _items.Clear();
            _lastText = null;
            _lastAt = 0;
            path = _path;
        }
        try { if (path != null && File.Exists(path)) File.Delete(path); }
        catch (Exception ex) { A11yLog.Warning($"[Review] 记录文件删除失败: {ex.Message}"); }
        A11yLog.Info($"[Review] 记录已清空（{n} 条）");
        return n;
    }

    public static int Count { get { lock (_lock) return _items.Count; } }

    /// <summary>按索引取条目（0 = 最旧，Count-1 = 最新）。越界返回 null。</summary>
    public static string? GetAt(int index)
    {
        lock (_lock)
        {
            if (index < 0 || index >= _items.Count) return null;
            return _items[index];
        }
    }

    /// <summary>记录文件路径（诊断用）。</summary>
    public static string? FilePath { get { lock (_lock) return _path; } }

    /// <summary>热重载/卸载：旧程序集不再记录（防旧回调继续写）。**文件保留**。</summary>
    public static void Stop()
    {
        _alive = false;
        lock (_lock)
        {
            _items.Clear();
            _path = null;
        }
    }
}
