using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using WkAccess.A11y;

namespace WkAccess.BM.UI;

/// <summary>
/// 硬件状态播报（2026-11-28，用户需求：`Shift+F1` 念「CPU 占用 / 温度、GPU 占用 / 温度」，
/// 原话「比如：cpu34%，温度80，gpu30%，温度55」，并要拿去和 PredatorSense 对表）。
///
/// <para><b>四项数据各自的出处（都是系统/驱动自带的公开接口，不要管理员、不装第三方软件、不碰内核驱动）</b>：
/// <list type="bullet">
/// <item><b>CPU 占用</b>：内核 <c>GetSystemTimes</c>。按一次键先拍一次基线，<see cref="CpuWindowMs"/> 毫秒后
/// 再拍一次，用「(kernel+user) 的增量里有多少不是 idle」算百分比——就是任务管理器那个口径。
/// 那半秒是**一次性延时**（<c>Task.Delay</c>），不是轮询、没有常驻线程。</item>
/// <item><b>CPU 温度</b>：Windows 自带的「热区温度」性能计数器
/// <c>\Thermal Zone Information(*)\Temperature</c>（开尔文）。**实例名每台机器都不一样**
/// （本机是 <c>\_TZ.TZ01</c>，别的机器上见过 <c>\_TZ.THRM</c>），所以按通配符枚举、只认个数合理范围内的值，
/// 多热区时取最高的那个（CPU 区通常最热）。读数不在 20~110°C 之内一律当"读不到"，绝不念假数。</item>
/// <item><b>GPU 占用 / 温度</b>：**先看 N 卡，再看 A 卡**——
/// <b>N 卡</b>走 NVML（<c>nvml.dll</c>）+ NVAPI（<c>nvapi64.dll</c>），和 FurMark 完全同一套读法
/// （占用/温度/功耗/显存走 NVML，频率/热点/显存结温走 NVAPI），细节见 <see cref="NvGpu"/>；
/// <b>A 卡</b>走 AMD 驱动自带的 ADL（<c>atiadlxx.dll</c>），PMLog 一次拿整张传感器表，细节见 <see cref="AmdGpu"/>。
/// 两条都不通（没有 N 卡也没有 A 卡驱动 / 核显）时念「GPU 读不到」；
/// 认出了卡但某个数没读到，就只念那一项「读不到」（不再整块哑掉）。</item>
/// </list>
/// 按一次键的代价：NVML/NVAPI 几次调用约几微秒，热区计数器用一个常开查询时每次约 0.1 毫秒
/// （第一次建查询约 130 毫秒，发生在后台线程，不卡游戏）。</para>
///
/// <para><b>为什么不是"PredatorSense 那条路"</b>（2026-11-28 排查）：PredatorSense 是向 Acer 自己的
/// 服务（<c>ADESv2Svc</c>，<c>127.0.0.1:51779</c>）要 <c>GET_MONITOR_DATA</c>，底层是 Acer 驱动 + EC；
/// 那是厂商私有协议、只有 Acer 机器有，做进 mod 等于"只有 Predator 用户能用"。
/// 但它的 GPU 侧同样走 NVIDIA 驱动接口（<c>nvidia-smi</c> 底层即 NVML），所以这里念的 GPU 占用 / 温度
/// **应当和它显示的基本一致**；CPU 温度它可能直接读 EC（更贴核心），这里走的是同一份固件数据的
/// 系统公开出口，**可能有几度差**——用户 2026-11-28 就是拿它来对表。</para>
/// </summary>
public static class HardwareSpeaker
{
    const string T = "[硬件]";

    /// <summary>CPU 占用窗口（毫秒）：按一次键等这么久再念，半秒够稳又不至于让人觉得"卡住了"。</summary>
    const int CpuWindowMs = 500;

    /// <summary>PDH 格式：双精度。</summary>
    const uint PDH_FMT_DOUBLE = 0x00000200u;
    /// <summary>PDH 返回：缓冲区不够（正常流程，先问一次大小）。</summary>
    const uint PDH_MORE_DATA = 0x800007D2u;

    /// <summary>热区温度计数器（英文计数器名，<c>PdhAddEnglishCounter</c> 在中文系统上也能用）。</summary>
    const string ThermalZoneCounter = @"\Thermal Zone Information(*)\Temperature";

    /// <summary>开尔文换算：合理区间 20~110°C（超出当读不到，很多机器会给个恒定 300.0K 的假值）。</summary>
    const double KelvinMin = 273.15 + 20, KelvinMax = 273.15 + 110;

    // ── 状态 ────────────────────────────────────────────────────────────────
    static readonly object _lock = new();
    static int _seq;                 // 采样代际：连按时只有最后一次会念
    static bool _loggedInventory;    // 传感器清单只打一次日志

    static bool _pdhTried, _pdhOk;
    static IntPtr _pdhQuery, _pdhCounter;

    // ── 对外 ───────────────────────────────────────────────────────────────
    /// <summary>Shift+F1：念一行硬件状态（<see cref="A11yMod.KeyboardHotkeys.SpeakHardware"/> 调）。</summary>
    public static void SpeakCurrent()
    {
        int seq = ++_seq;
        var baseline = ReadCpuTimes();
        Task.Run(async () =>
        {
            try
            {
                await Task.Delay(CpuWindowMs).ConfigureAwait(false);
                if (seq != _seq) return;   // 又按了一次，这次作废

                var report = Build(baseline);
                if (seq != _seq) return;

                A11yLog.Info(report.Log);
                FThreading.RunOnGameThread(() =>
                {
                    if (seq != _seq) return;
                    A11yTolk.Speak(report.Text, interrupt: true);
                });
            }
            catch (Exception ex)
            {
                A11yLog.Warning($"{T} 采样异常: {ex.GetType().Name}: {ex.Message}");
            }
        });
    }

    // ── 性能录制（F4）用的读数（2026-11-29，见 BM/UI/PerfRecorder）──────────────
    /// <summary>性能录制用：直接拿一次 CPU 累计时间（录制方自己按前后两次的差算这一秒的占用）。</summary>
    public static bool ReadCpuTimesRaw(out long idle, out long kernel, out long user)
    {
        var t = ReadCpuTimes();
        idle = t.Idle;
        kernel = t.Kernel;
        user = t.User;
        return t.Valid;
    }

    /// <summary>性能录制用：CPU 温度（摄氏），第二个参数给出是用哪个热区读到的（日志对账用）。</summary>
    public static bool ReadCpuTempC(out double celsius, out string zone) => TryReadCpuTemp(out celsius, out zone);

    /// <summary>性能录制用：后台预热 PDH 与显卡那两套上下文（NVML/NVAPI）。第一次 <c>PdhOpenQuery</c>
    /// 约 130 毫秒、显卡接口首次初始化也要几十毫秒——那一笔落在游戏帧里会顶掉一帧，
    /// 所以开录时先在后台把上下文建好。这 0.2 秒里读到 -1 是正常的，不是坏了。</summary>
    public static void Warmup()
    {
        Task.Run(() =>
        {
            try
            {
                lock (_lock) { EnsurePdh(); }
                NvGpu.Warmup();   // 显卡那边有自己的锁（别把两把锁套起来）
                // 热区计数器要有两拍才有数：先收一次，一秒后录制方的第一次读才算得出来
                lock (_lock) { if (_pdhOk) PdhCollectQueryData(_pdhQuery); }
            }
            catch (Exception ex)
            {
                A11yLog.Warning($"{T} 预热异常: {ex.GetType().Name}: {ex.Message}");
            }
        });
    }

    /// <summary>性能录制用：一次把 GPU 那些数拿全（占用/温度/热点/显存/显存结温/功耗/频率/降频原因）。
    /// N 卡五项来自 NVML、三项来自 NVAPI（见 <see cref="NvGpu"/>）；A 卡来自 PMLog（见 <see cref="AmdGpu"/>），
    /// 只有"降频原因"和"显存结温"没有对等口径，留空/留 -1。</summary>
    public static GpuStats ReadGpuStats()
    {
        if (NvGpu.TryRead(out NvGpu.Reading nv) && nv.Known)
        {
            return new GpuStats
            {
                Known = true,
                Usage = nv.Usage,
                TempC = nv.TempC,
                HotspotC = nv.HotspotC,
                VramTempC = nv.VramTempC,
                VramMb = nv.VramMb,
                PowerW = nv.PowerW,
                ClockMhz = nv.ClockMhz,
                MemClockMhz = nv.MemClockMhz,
                Throttle = nv.Throttle,
                Device = nv.Device,
            };
        }

        if (AmdGpu.TryRead(out AmdGpu.Reading amd) && amd.Known)
        {
            return new GpuStats
            {
                Known = true,
                Usage = amd.Usage,
                TempC = amd.TempC,
                HotspotC = amd.HotspotC,
                VramTempC = -1,        // A 卡的 PMLog 表里没有显存结温这一项
                VramMb = amd.VramMb,
                PowerW = amd.PowerW,
                ClockMhz = amd.ClockMhz,
                MemClockMhz = -1,      // 同上：表里没有显存频率
                Throttle = "",         // AMD 没有和 NVML 降频位图对等的公开口径
                Device = "",
            };
        }

        return new GpuStats
        {
            Usage = -1, TempC = -1, HotspotC = -1, VramTempC = -1, VramMb = -1,
            PowerW = -1, ClockMhz = -1, MemClockMhz = -1, Throttle = "", Device = "",
        };
    }

    /// <summary>收摊（<c>ModMain.DeInit</c> 调，热重载防句柄泄漏）：关 PDH 查询、关 NVML/NVAPI、关 ADL。</summary>
    public static void Stop()
    {
        _seq++;   // 作废还在路上的采样
        lock (_lock)
        {
            if (_pdhQuery != IntPtr.Zero)
            {
                try { PdhCloseQuery(_pdhQuery); } catch { }
                _pdhQuery = IntPtr.Zero;
                _pdhCounter = IntPtr.Zero;
                _pdhTried = false;
                _pdhOk = false;
            }
        }
        NvGpu.Stop();    // 显卡上下文各自收，别和采样线程抢锁
        AmdGpu.Stop();
    }

    // ── 组装 ───────────────────────────────────────────────────────────────
    readonly struct Report
    {
        public readonly string Text;
        public readonly string Log;
        public Report(string text, string log) { Text = text; Log = log; }
    }

    static Report Build(CpuTimes baseline)
    {
        // ① CPU 占用（窗口增量）
        int cpuPct = -1;
        var now = ReadCpuTimes();
        string cpuMs = "读不到";
        if (baseline.Valid && now.Valid)
        {
            double dIdle = now.Idle - baseline.Idle;
            double dTotal = (now.Kernel - baseline.Kernel) + (now.User - baseline.User);
            if (dTotal > 0)
            {
                cpuPct = (int)Math.Round(100.0 * (1.0 - dIdle / dTotal));
                if (cpuPct < 0) cpuPct = 0;
                if (cpuPct > 100) cpuPct = 100;
                cpuMs = $"{CpuWindowMs} 毫秒窗口";
            }
        }

        // ② CPU 温度（热区计数器）
        bool cpuTempOk = TryReadCpuTemp(out double cpuTempC, out string cpuZone);
        string cpuTempText = cpuTempOk ? $"{cpuTempC:F0}" : "读不到";

        // ③ GPU 占用 / 温度（N 卡 NVML+NVAPI；不是 N 卡就换 A 卡的 ADL）
        GpuReading gpu = ReadGpu();

        // ④ 念法：用户 2026-11-28 给的样板「cpu34%，温度80，gpu30%，温度55」
        var parts = new List<string>(4)
        {
            cpuPct >= 0 ? $"CPU {cpuPct}%" : "CPU 占用读不到",
            $"温度 {cpuTempText}",
        };
        if (gpu.Known)
        {
            // 认出了显卡：占用和温度各念各的（A 卡可能只有占用、没有温度）
            parts.Add(gpu.Usage >= 0 ? $"GPU {gpu.Usage}%" : "GPU 占用读不到");
            parts.Add(gpu.TempC >= 0 ? $"温度 {gpu.TempC}" : "温度读不到");
        }
        else
        {
            parts.Add("GPU 读不到");
        }
        string text = string.Join("，", parts);

        // ⑤ 日志：把原始读数与来源都记下来（用户要拿去和 PredatorSense 对表；玩家反馈也能定位）
        var log = new StringBuilder();
        log.Append($"{T} 播报：{text}｜");
        log.Append(cpuPct >= 0 ? $"CPU {cpuPct}%（{cpuMs}）" : "CPU 占用读不到");
        log.Append(cpuTempOk ? $"、温度 {cpuTempC:F1}°C（热区 {cpuZone}）" : "、温度读不到（这台机器没有可用的热区读数）");
        if (gpu.Known)
        {
            string dev = string.IsNullOrEmpty(gpu.Device) ? "" : " / " + gpu.Device;
            log.Append($"｜GPU {(gpu.Usage >= 0 ? gpu.Usage + "%" : "占用读不到")}、"
                     + $"温度 {(gpu.TempC >= 0 ? gpu.TempC + "°C" : "读不到")}（{gpu.Source}{dev}）");
        }
        else
        {
            log.Append("｜GPU 读不到（没有 nvml.dll，也没有可用的 atiadlxx.dll）");
        }
        return new Report(text, log.ToString());
    }

    /// <summary>一次 GPU 读数。<c>Known</c> = 认出了显卡（哪怕某个数没读到）；数值 -1 = 读不到。</summary>
    struct GpuReading
    {
        public bool Known;
        public int Usage;
        public int TempC;
        public string Source;
        public string Device;
    }

    /// <summary>性能录制要的那一串 GPU 读数（见 <see cref="ReadGpuStats"/>）。
    /// <c>Known</c> = 认出了显卡；各项 -1 / 空串 = 这一项读不到。</summary>
    public struct GpuStats
    {
        public bool Known;
        public int Usage;
        public int TempC;
        public int HotspotC;      // 热点（N 卡 NVAPI；A 卡 PMLog 27）
        public int VramTempC;     // 显存结温（N 卡 NVAPI；A 卡没有）
        public int VramMb;
        public int PowerW;
        public int ClockMhz;      // 核心频率（N 卡 NVAPI；A 卡 PMLog 1）
        public int MemClockMhz;   // 显存有效频率（N 卡 NVAPI ×2；A 卡没有）
        public string Throttle;
        public string Device;
    }

    // ── GPU ────────────────────────────────────────────────────────────────
    /// <summary>先 N 卡（NVML+NVAPI），不是 N 卡再试 A 卡（ADL）。两条都不通才返回 <c>Known=false</c>。</summary>
    static GpuReading ReadGpu()
    {
        if (NvGpu.TryRead(out NvGpu.Reading nv) && nv.Known)
        {
            return new GpuReading
            {
                Known = true,
                Usage = nv.Usage,
                TempC = nv.TempC,
                Source = "NVML + NVAPI",
                Device = nv.Device,
            };
        }

        if (AmdGpu.TryRead(out AmdGpu.Reading amd) && amd.Known)
        {
            return new GpuReading
            {
                Known = true,
                Usage = amd.Usage,
                TempC = amd.TempC,
                Source = "AMD PMLog",
                Device = "",
            };
        }

        return new GpuReading { Usage = -1, TempC = -1, Source = "", Device = "" };
    }

    // ── CPU 占用 ───────────────────────────────────────────────────────────
    readonly struct CpuTimes
    {
        public readonly long Idle, Kernel, User;
        public readonly bool Valid;
        public CpuTimes(long idle, long kernel, long user, bool valid)
        { Idle = idle; Kernel = kernel; User = user; Valid = valid; }
    }

    static CpuTimes ReadCpuTimes()
    {
        try
        {
            if (GetSystemTimes(out long idle, out long kernel, out long user))
                return new CpuTimes(idle, kernel, user, true);
        }
        catch (Exception ex) { A11yLog.Warning($"{T} GetSystemTimes 失败: {ex.Message}"); }
        return new CpuTimes(0, 0, 0, false);
    }

    // ── CPU 温度（PDH 热区计数器）───────────────────────────────────────────
    /// <summary>读一个可信的热区温度。多热区取最高值；读数不在合理区间就当没有。</summary>
    static bool TryReadCpuTemp(out double celsius, out string zone)
    {
        celsius = 0;
        zone = "";
        lock (_lock)
        {
            if (!EnsurePdh()) return false;

            if (PdhCollectQueryData(_pdhQuery) != 0) return false;

            uint size = 0, count = 0;
            uint st = PdhGetFormattedCounterArray(_pdhCounter, PDH_FMT_DOUBLE, ref size, ref count, IntPtr.Zero);
            if (st != PDH_MORE_DATA || size == 0 || count == 0) return false;

            IntPtr buf = Marshal.AllocHGlobal((int)size);
            try
            {
                st = PdhGetFormattedCounterArray(_pdhCounter, PDH_FMT_DOUBLE, ref size, ref count, buf);
                if (st != 0) return false;

                double bestK = double.NaN;
                string bestName = "";
                var inventory = new StringBuilder();
                for (int i = 0; i < count; i++)
                {
                    var item = Marshal.PtrToStructure<TempItem>(IntPtr.Add(buf, i * TempItem.Size));
                    string name = item.Name == IntPtr.Zero ? "?" : (Marshal.PtrToStringUni(item.Name) ?? "?");
                    bool plausible = item.Status == 0 && item.Value >= KelvinMin && item.Value <= KelvinMax;
                    if (!_loggedInventory) inventory.Append($"{name}={(plausible ? item.Value.ToString("F1") + "K" : "无效 " + item.Value.ToString("F1"))} ");
                    if (!plausible) continue;
                    if (double.IsNaN(bestK) || item.Value > bestK) { bestK = item.Value; bestName = name; }
                }

                if (!_loggedInventory)
                {
                    _loggedInventory = true;
                    A11yLog.Info($"{T} 热区温度计数器可用，实例：{inventory}（共 {count} 个；取最高的有效值）");
                }

                if (double.IsNaN(bestK)) return false;
                celsius = bestK - 273.15;
                zone = bestName;
                return true;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
    }

    /// <summary>建/复用那个常开的 PDH 查询（第一次约 130 毫秒，之后每次 0.1 毫秒级）。</summary>
    static bool EnsurePdh()
    {
        if (_pdhTried) return _pdhOk;
        _pdhTried = true;
        try
        {
            if (PdhOpenQuery(null, IntPtr.Zero, out _pdhQuery) != 0)
            {
                A11yLog.Warning($"{T} PDH 打开查询失败 → CPU 温度读不到");
                return false;
            }
            if (PdhAddEnglishCounter(_pdhQuery, ThermalZoneCounter, IntPtr.Zero, out _pdhCounter) != 0)
            {
                A11yLog.Warning($"{T} 这台机器没有「热区温度」计数器（{ThermalZoneCounter}）→ CPU 温度读不到");
                PdhCloseQuery(_pdhQuery);
                _pdhQuery = IntPtr.Zero;
                return false;
            }
            _pdhOk = true;
            return true;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"{T} PDH 初始化异常: {ex.GetType().Name}: {ex.Message} → CPU 温度读不到");
            return false;
        }
    }

    // ── P/Invoke ──────────────────────────────────────────────────────────
    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetSystemTimes(out long idleTime, out long kernelTime, out long userTime);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    static extern uint PdhOpenQuery(string? dataSource, IntPtr userData, out IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    static extern uint PdhAddEnglishCounter(IntPtr query, string path, IntPtr userData, out IntPtr counter);

    [DllImport("pdh.dll")]
    static extern uint PdhCollectQueryData(IntPtr query);

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    static extern uint PdhGetFormattedCounterArray(IntPtr counter, uint format,
                                                  ref uint bufferSize, ref uint itemCount, IntPtr buffer);

    [DllImport("pdh.dll")]
    static extern uint PdhCloseQuery(IntPtr query);

    /// <summary><c>PDH_FMT_COUNTERVALUE_ITEM_DOUBLE</c>：x64 下 szName(8) → CStatus(4+4 对齐) → double(8)，
    /// 共 24 字节。用显式布局钉死偏移，别让编译器自作主张。</summary>
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    struct TempItem
    {
        public const int Size = 24;
        [FieldOffset(0)] public IntPtr Name;
        [FieldOffset(8)] public uint Status;
        [FieldOffset(16)] public double Value;
    }
}
