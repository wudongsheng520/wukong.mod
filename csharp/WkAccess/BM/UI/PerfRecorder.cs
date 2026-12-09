using System.Diagnostics;
using System.Text;
using WkAccess.A11y;
using WkAccess.A11yMod;
using WkAccess.BM.Battle;
// `B1UI.GSUI` 也有一个 CultureInfo（全局 using 带进来的），这里明确指向 BCL 那个
using CultureInfo = System.Globalization.CultureInfo;

// 调试版专有（与 Ctrl+E 路线录制、Ctrl+Z 轨迹录制、主线串链同一口径）：
// 稳定版（-p:Stable=true）定义 WKA_STABLE，本文件整块不编译——玩家包里连类型名都不该有。
// 2026-12-09 起多一档「开发版·仅性能录制」（-p:DevPerf=true，定义 WKA_STABLE + WKA_DEV_PERF）：
// 那一档照样排除路线录制/轨迹录制/串链，但把本文件（以及 HardwareStats/NvGpu/AmdGpu 和下面七处钩子）
// 放回来——用户口径「相较于稳定版，只多一个 F4 和 Shift+F4」。
#if !WKA_STABLE || WKA_DEV_PERF
namespace WkAccess.BM.UI;

/// <summary>
/// 性能录制（2026-11-29，用户需求：「按下某个按钮后开始不断收集 MOD 在游戏里的帧率和 CPU/GPU 的占用和温度，
/// 再按一次停止并生成一个文件，拿给你评估」）。
///
/// <para><b>键</b>：<c>F4</c> 开 / 关（<see cref="A11yMod.KeyboardHotkeys.TogglePerfRecord"/>）。</para>
///
/// <para><b>帧数从哪来</b>：和 <see cref="FpsSpeaker"/> 共用同一个每帧钩子
/// （<c>b1.BGW_EnhancedInputMgrV2.OnTickWithGroup</c> 那条，本来就每帧在跑），这里只多一个整数加法
/// 和一次 <see cref="Stopwatch"/> 比较——**没有定时器、没有线程、没有轮询**。</para>
///
/// <para><b>一秒一行</b>：走"整秒网格"（与 <c>Ctrl+F1</c> 实时播报同一套走法）：<c>elapsed ≥ 1.000 秒</c>
/// 就结算这一格，格点按整秒推进，卡一下也不会把后面的时间点拖歪。帧率 = 这一格的帧数 ÷ 整秒数
/// （一格就是一秒，所以帧数本身就是那一秒的 fps；分母不用实际毫秒，理由见 <see cref="Emit"/>）。</para>
///
/// <para><b>硬件从哪来</b>：CPU 占用 = 前后两次 <c>GetSystemTimes</c> 的差（任务管理器那个口径）、
/// CPU 温度 = Windows 热区温度计数器、GPU = NVML + NVAPI（占用/温度/热点/显存/功耗/频率/降频原因）—
/// 全部复用 <see cref="HardwareStats"/> 已经接好的系统接口，不装第三方软件、不要管理员、不碰驱动内核。
/// 一秒读一次（显卡接口微秒级、热区计数器约 0.1 毫秒），并且开录时先在后台把 PDH/显卡上下文预热好
/// （第一次建查询约 130 毫秒，落在游戏帧里会顶掉一帧）。</para>
///
/// <para><b>文件</b>：<c>&lt;mod 目录&gt;\WkAccess.perf-&lt;时间戳&gt;.csv</c>，UTF-8 带 BOM（Excel 双击就能开）。
/// 一行一秒，列见 <see cref="Header"/>；<c>note</c> 写上这一格被范围闸挡下的原因
/// （进菜单 / 土地庙 / 剧情 CG / 不在前台…），这样"这一格为什么掉帧"有据可查。
/// 每 <see cref="FlushRows"/> 行落一次盘、停止时再落一次——忘了停最多丢最近 30 秒。
/// 另外有一道保险：连录 <see cref="MaxMinutes"/> 分钟自动停（防忘了停）。</para>
///
/// <para><b>代价</b>：每帧一次加法 + 一次比较；每秒一次硬件读数 + 一行字符串 + 偶尔一次盘写。
/// 实测不到的扰动，但它自己也在被量：日志里每 30 行写一行 <c>[性能录制] 已录 N 行</c>，方便对账。</para>
/// </summary>
public static class PerfRecorder
{
    const string T = "[性能录制]";

    /// <summary>CSV 表头（改列必须同时改 <see cref="Emit"/> 的拼装，顺序一一对应）。
    /// <c>combat</c> = 这一格在不在战斗里（<see cref="Battle.CombatGate.IsActive"/>，Boss 与小怪都算）。
    /// <c>gpu_hotspot / vram_temp</c> = 热点 / 显存结温（N 卡 NVAPI、A 卡 PMLog 27；读不到写 -1），
    /// <c>vram_mhz</c> = 显存有效频率（与 FurMark 的 <c>vram_clock</c> 同口径）。</summary>
    const string Header =
        "time,frames,window_ms,fps,max_ms,cpu_pct,cpu_temp,gpu_pct,gpu_temp,gpu_hotspot,vram_temp,vram_mb,gpu_w,gpu_mhz,vram_mhz,throttle,combat,note";

    /// <summary>每多少行落一次盘（一行一秒，30 行 = 30 秒）。</summary>
    const int FlushRows = 30;

    /// <summary>保险：连录这么久自动停（分钟）。</summary>
    const int MaxMinutes = 120;

    /// <summary>一个整秒 = 多少个 <see cref="Stopwatch"/> tick（取本机频率，不写死）。</summary>
    static readonly long OneSec = Stopwatch.Frequency;

    /// <summary>走针：开录那一刻重启，之后只读不重启（重启就漂了）。</summary>
    static readonly Stopwatch _sw = Stopwatch.StartNew();

    static bool _on;
    static StreamWriter? _w;
    static string _path = "";
    static DateTime _start;

    static int _frames;          // 本格已数帧数
    static long _windowTicks;    // 本格起点（以 _sw.ElapsedTicks 记）
    static double _maxDelta;     // 本格最大单帧秒数（卡顿证据）
    static bool _gap;            // 本格里出现过 >1 秒的超长帧

    static bool _cpuBaseOk;      // 上一次 CPU 累计时间是否可用
    static long _lastIdle, _lastKernel, _lastUser;

    static int _rows;            // 已写行数（落盘节奏 + 日志对账）
    static int _sinceFlush;

    // 汇总（停止时念一句，省得用户还得开文件才知道大概）
    static int _n; static double _sumFps; static double _minFps = double.MaxValue;
    static int _nCpu; static double _sumCpu;
    static int _nGpu; static double _sumGpu;
    static double _maxCpuTemp = -1, _maxGpuTemp = -1;

    // ── 对外 ───────────────────────────────────────────────────────────────
    /// <summary>F4：开 / 关录制（<see cref="A11yMod.KeyboardHotkeys.TogglePerfRecord"/> 调）。
    /// 开：建文件并念「性能录制开始」；关：落盘收尾并念一句汇总。</summary>
    public static void Toggle()
    {
        if (_on) StopCore(speak: true);
        else StartCore();
    }

    /// <summary>Shift+F4：清理全部性能录制文件（2026-12-05 用户要求：「加一个 shift+f4，按下后是清理性能记录」；
    /// 问「性能录制记录是有文件的吧」——有，就是 mod 目录下这些 <c>WkAccess.perf-&lt;时间戳&gt;.csv</c>）。
    /// <para><b>删什么</b>：<c>&lt;mod 目录&gt;\WkAccess.perf-*.csv</c>，一个不落。mod 目录里还躺着日志、
    /// 坐标缓存、轨迹/路线录制、hrtf 与音效，**只认这一个文件名前缀**，别的文件一个都不碰。</para>
    /// <para><b>正在录的那份</b>：先按"停录"收尾（否则文件被 <see cref="StreamWriter"/> 的写句柄占着，
    /// Windows 上删不掉），再一起删掉；念的话里会说"顺带停了录制"，免得你以为还在录。</para>
    /// <para><b>为什么挂在 Shift+F4</b>：删文件不可撤销，与 <c>Ctrl+Shift+Z</c> 清轨迹同一思路——
    /// 不可撤销的动作别裸按；裸 <c>F4</c> 仍是开/关录制，界面上的四组修饰键各写死，谁也吃不掉谁。</para></summary>
    public static void ClearAll()
    {
        bool wasOn = _on;
        if (wasOn) StopCore(speak: false);   // 先关写句柄，否则删不掉正在写的这份

        int n = 0;
        long bytes = 0;
        try
        {
            foreach (string f in Directory.GetFiles(A11yLog.ModDir, "WkAccess.perf-*.csv"))
            {
                try
                {
                    bytes += new FileInfo(f).Length;
                    File.Delete(f);
                    n++;
                }
                catch (Exception ex)
                {
                    A11yLog.Warning($"{T} 删 {Path.GetFileName(f)} 失败: {ex.GetType().Name}: {ex.Message}");
                }
            }
        }
        catch (Exception ex)
        {
            A11yLog.Error($"{T} 清理失败: {ex.GetType().Name}: {ex.Message}");
            A11yTolk.Speak("清理失败，请看日志", interrupt: true, bypassBannerHold: true);
            return;
        }

        string size = n > 0 ? $"（{bytes / 1048576.0:F1} MB）" : "";
        A11yLog.Info($"{T} Shift+F4 清理：删掉 {n} 个录制文件{size}"
                     + (wasOn ? "；原本在录，已顺带停录" : ""));
        if (n == 0)
        {
            A11yTolk.Speak("没有性能录制记录", interrupt: true, bypassBannerHold: true);
            return;
        }
        A11yTolk.Speak($"已清理 {n} 个性能录制文件" + (wasOn ? "，录制已停" : ""),
                       interrupt: true, bypassBannerHold: true);
    }

    /// <summary>每帧一次（<see cref="FpsSpeaker.OnFrame"/> 转进来）。关着就是一次布尔判断。</summary>
    public static void OnFrame(float delta)
    {
        if (!_on) return;

        if (delta > 1f) _gap = true;   // 加载/切图/暂停回来：这一格记下来，别当成"帧率低"
        else _frames++;
        if (delta > _maxDelta) _maxDelta = delta;

        long elapsed = _sw.ElapsedTicks - _windowTicks;
        if (elapsed < OneSec) return;

        // 按"整秒数"推进格点（不是"写完再等一秒"）：卡顿之后时间点也不会越走越歪
        long steps = elapsed / OneSec;
        _windowTicks += steps * OneSec;
        Emit(steps);
    }

    /// <summary>收摊（<c>ModMain.DeInit</c> 调，热重载/退出游戏时）：停录、落盘、不念。</summary>
    public static void Stop() => StopCore(speak: false);

    // ── 开 / 停 ────────────────────────────────────────────────────────────
    static void StartCore()
    {
        try
        {
            _path = Path.Combine(A11yLog.ModDir,
                                 $"WkAccess.perf-{DateTime.Now:yyyyMMdd-HHmmss}.csv");
            _w = new StreamWriter(_path, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true))
            {
                AutoFlush = false,
            };
            _w.WriteLine($"# WkAccess 性能录制  开始 {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            _w.WriteLine("# 一行 = 一个整秒：fps = frames ÷ (window_ms ÷ 1000)，window_ms 恒定 1000（卡顿后可能 2000/3000）；"
                       + "cpu_pct = 这一秒的平均占用；cpu_temp / gpu_* = 这一秒末的读数；max_ms = 这一秒最长的一帧；"
                       + "note = 这一格被范围闸挡下的原因。读不到的数值一律 -1");
            _w.WriteLine(Header);

            _start = DateTime.Now;
            _rows = 0;
            _sinceFlush = 0;
            _frames = 0;
            _windowTicks = 0;
            _maxDelta = 0;
            _gap = false;
            _n = 0;
            _sumFps = 0;
            _minFps = double.MaxValue;
            _nCpu = 0;
            _sumCpu = 0;
            _nGpu = 0;
            _sumGpu = 0;
            _maxCpuTemp = -1;
            _maxGpuTemp = -1;

            _sw.Restart();
            _cpuBaseOk = HardwareStats.ReadCpuTimesRaw(out _lastIdle, out _lastKernel, out _lastUser);
            HardwareStats.Warmup();   // PDH/显卡第一次建上下文要百来毫秒，先在后台建好

            _on = true;
            A11yLog.Info($"{T} 开始：{_path}");
            A11yTolk.Speak("性能录制开始", interrupt: true, bypassBannerHold: true);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"{T} 开录失败: {ex.GetType().Name}: {ex.Message}");
            CloseQuietly();
            _on = false;
            A11yTolk.Speak("性能录制开不了，请看日志", interrupt: true);
        }
    }

    static void StopCore(bool speak)
    {
        if (!_on)
        {
            if (speak) A11yTolk.Speak("没在录制", interrupt: true);
            return;
        }
        _on = false;

        double sec = Math.Max(0, (DateTime.Now - _start).TotalSeconds);
        double avg = _n > 0 ? _sumFps / _n : 0;
        double min = _n > 0 ? _minFps : 0;

        try
        {
            Flush();
            _w?.WriteLine($"# 结束 {DateTime.Now:yyyy-MM-dd HH:mm:ss}  共 {_rows} 行 / {sec:F0} 秒");
        }
        catch (Exception ex) { A11yLog.Warning($"{T} 收尾写盘异常: {ex.GetType().Name}: {ex.Message}"); }
        finally { CloseQuietly(); }

        A11yLog.Info($"{T} 结束：{_rows} 行 / {sec:F0} 秒，"
                     + (_n > 0 ? $"平均 {avg:F1} 帧、最低 {min:F0} 帧" : "没有有效格")
                     + (_nCpu > 0 ? $"、CPU 平均 {_sumCpu / _nCpu:F0}%（最高温 {_maxCpuTemp:F0}°C）" : "")
                     + (_nGpu > 0 ? $"、GPU 平均 {_sumGpu / _nGpu:F0}%（最高温 {_maxGpuTemp:F0}°C）" : "")
                     + $"｜{_path}");

        if (!speak) return;
        if (_n == 0)
        {
            A11yTolk.Speak("录制结束，没有有效数据", interrupt: true, bypassBannerHold: true);
            return;
        }
        A11yTolk.Speak($"录制结束，{sec:F0} 秒，平均 {avg:F0} 帧，最低 {min:F0} 帧",
                       interrupt: true, bypassBannerHold: true);
    }

    static void CloseQuietly()
    {
        try { _w?.Flush(); } catch { }
        try { _w?.Dispose(); } catch { }
        _w = null;
    }

    static void Flush()
    {
        try { _w?.Flush(); } catch (Exception ex) { A11yLog.Warning($"{T} 落盘异常: {ex.Message}"); }
        _sinceFlush = 0;
    }

    // ── 结算一格 ───────────────────────────────────────────────────────────
    /// <summary>结算一格。<paramref name="steps"/> = 这一格跨了几个整秒（通常 1，卡顿后可能是 2、3）。
    /// <para><b>为什么 fps 用 frames ÷ steps 而不是 frames ÷ 实际窗口毫秒</b>（2026-11-29 实机对表后改的口径）：
    /// 计数区间是从"上一次结算那一帧"到"这一次结算那一帧"，正好是 <c>steps</c> 个整秒（格点按整秒推进）；
    /// 而结算发生在过点后的第一帧，那一刻已经又过了 0~17 毫秒——拿它当分母等于每格多算 1.4%，
    /// 60 帧的满帧会被写成 59.2（第一份实录里就这么写着，对表时才发现）。所以窗口一律按整秒记，
    /// fps = 帧数 ÷ 整秒数；真实抖动看 <c>max_ms</c>（这一格最长的一帧）。</para></summary>
    static void Emit(long steps)
    {
        try
        {
            int frames = _frames;
            double maxMs = _maxDelta * 1000.0;
            bool gap = _gap;
            _frames = 0;
            _maxDelta = 0;
            _gap = false;

            double ms = steps * 1000.0;
            double fps = steps > 0 ? frames / (double)steps : 0;

            // ① CPU 占用：这一格内两次 GetSystemTimes 的差（与任务管理器同一口径）
            int cpuPct = -1;
            if (HardwareStats.ReadCpuTimesRaw(out long idle, out long kernel, out long user))
            {
                if (_cpuBaseOk)
                {
                    double dIdle = idle - _lastIdle;
                    double dTotal = (kernel - _lastKernel) + (user - _lastUser);
                    if (dTotal > 0)
                    {
                        cpuPct = (int)Math.Round(100.0 * (1.0 - dIdle / dTotal));
                        if (cpuPct < 0) cpuPct = 0;
                        if (cpuPct > 100) cpuPct = 100;
                    }
                }
                _lastIdle = idle;
                _lastKernel = kernel;
                _lastUser = user;
                _cpuBaseOk = true;
            }

            // ② CPU 温度（热区计数器）
            double cpuTemp = -1;
            if (HardwareStats.ReadCpuTempC(out double ct, out _)) cpuTemp = ct;

            // ③ GPU：占用 / 温度 / 热点 / 显存 / 显存结温 / 功耗 / 频率 / 降频原因
            //    （N 卡 NVML+NVAPI；A 卡 ADL2 PMLog 少"显存结温/显存频率/降频原因"三项，留 -1 / 空）
            var gpu = HardwareStats.ReadGpuStats();

            // ④ 备注：这一格为什么不在"战斗主界面"（和 Ctrl+F1 那条闸逐字同一份判据）
            string note = "";
            if (!GameWindow.IsForeground()) note = "不在前台";
            else if (!GameState.IsInGame) note = "非游戏内";
            else if (MenuGate.OffBattleMain(out string why)) note = why;
            if (gap) note = note.Length > 0 ? note + "/长帧" : "长帧";
            note = note.Replace(',', '/');

            // ⑤ 汇总（只算正常格：一格一个整秒；跨多秒的长格另算）
            if (fps > 0 && steps == 1)
            {
                _n++;
                _sumFps += fps;
                if (fps < _minFps) _minFps = fps;
            }
            if (cpuPct >= 0) { _nCpu++; _sumCpu += cpuPct; }
            if (gpu.Usage >= 0) { _nGpu++; _sumGpu += gpu.Usage; }
            if (cpuTemp > _maxCpuTemp) _maxCpuTemp = cpuTemp;
            if (gpu.TempC > _maxGpuTemp) _maxGpuTemp = gpu.TempC;

            // ⑥ 落一行
            var sb = new StringBuilder(112);
            sb.Append(DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture)).Append(',');
            sb.Append(frames).Append(',');
            sb.Append(ms.ToString("F0", CultureInfo.InvariantCulture)).Append(',');
            sb.Append(fps.ToString("F1", CultureInfo.InvariantCulture)).Append(',');
            sb.Append(maxMs.ToString("F1", CultureInfo.InvariantCulture)).Append(',');
            AppendInt(sb, cpuPct);
            AppendInt(sb, (int)Math.Floor(cpuTemp));
            AppendInt(sb, gpu.Usage);
            AppendInt(sb, gpu.TempC);
            AppendInt(sb, gpu.HotspotC);
            AppendInt(sb, gpu.VramTempC);
            AppendInt(sb, gpu.VramMb);
            AppendInt(sb, gpu.PowerW);
            AppendInt(sb, gpu.ClockMhz);
            AppendInt(sb, gpu.MemClockMhz);
            sb.Append(gpu.Throttle ?? "").Append(',');
            sb.Append(CombatGate.IsActive ? 1 : 0).Append(',');
            sb.Append(note);

            _w?.WriteLine(sb.ToString());
            _rows++;
            _sinceFlush++;
            if (_sinceFlush >= FlushRows)
            {
                Flush();
                A11yLog.Info($"{T} 已录 {_rows} 行（最近 {FlushRows} 秒：平均 "
                             + (_n > 0 ? $"{_sumFps / _n:F1}" : "-") + " 帧）");
            }

            // ⑦ 保险：录太久了就自己停（防止忘了停把文件撑到几十万行）
            if ((DateTime.Now - _start).TotalMinutes >= MaxMinutes)
            {
                A11yLog.Info($"{T} 已满 {MaxMinutes} 分钟，自动停止");
                StopCore(speak: true);
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"{T} 结算异常: {ex.GetType().Name}: {ex.Message}");
            StopCore(speak: false);   // 写不进去就别装死在游戏帧里，停掉并留日志
        }
    }

    /// <summary>追加一个整数 + 逗号；<c>-1</c> 表示这一项读不到（照写 -1，分析时按缺失处理）。</summary>
    static void AppendInt(StringBuilder sb, int v)
    {
        sb.Append(v >= 0 ? v.ToString(CultureInfo.InvariantCulture) : "-1").Append(',');
    }
}
#endif
