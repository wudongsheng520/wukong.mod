using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using WkAccess.A11y;

// 调试版专有：本类只服务 F4 性能录制（PerfRecorder）的 CSV 列，玩家版（-p:Stable=true，定义 WKA_STABLE）
// 整块不编译——2026-12-09 用户口径：玩家版不碰任何资源监控，占用/温度让玩家用读屏软件自带的监控看。
// 开发版（-p:DevPerf=true，WKA_DEV_PERF）要编译：F4 性能录制的 CSV 列全靠它（见 PerfRecorder 的 #if）。
#if !WKA_STABLE || WKA_DEV_PERF
namespace WkAccess.BM.UI;

/// <summary>
/// 硬件读数层（2026-11-28 起叫 <c>HardwareSpeaker</c> 并兼 <c>Shift+F1</c> 播报；
/// <b>2026-12-09 起只做读数、不播报，改名 <c>HardwareStats</c></b>——
/// 用户当时的口径：「大部分读屏软件有资源监控的效果，把 mod 里关于 Shift 的功能去掉，
/// 让玩家自己看自己电脑的资源占用和温度」，<c>Shift+F1</c> 硬件播报随之删除）。
/// 现在唯一的调用方是 <see cref="PerfRecorder"/>（F4 性能录制），它每秒结算一行 CSV 要这些数：
/// CPU 占用、CPU 温度、GPU 占用/温度/热点/显存/结温/功耗/频率/降频原因。
///
/// <para><b>各项数据的出处（都是系统/驱动自带的公开接口，不要管理员、不装第三方软件、不碰内核驱动）</b>：
/// <list type="bullet">
/// <item><b>CPU 占用</b>：内核 <c>GetSystemTimes</c>。录制方自己按前后两次的差分算这一秒的占用
/// （<see cref="ReadCpuTimesRaw"/>），就是任务管理器那个口径。</item>
/// <item><b>CPU 温度</b>：Windows 自带的「热区温度」性能计数器
/// <c>\Thermal Zone Information(*)\Temperature</c>（开尔文）。**实例名每台机器都不一样**
/// （本机是 <c>\_TZ.TZ01</c>，别的机器上见过 <c>\_TZ.THRM</c>），所以按通配符枚举、只认个数合理范围内的值，
/// 多热区时取最高的那个（CPU 区通常最热）。读数不在 20~110°C 之内一律当"读不到"，绝不写假数。</item>
/// <item><b>GPU</b>：**先看 N 卡，再看 A 卡**——
/// <b>N 卡</b>走 NVML（<c>nvml.dll</c>）+ NVAPI（<c>nvapi64.dll</c>），和 FurMark 完全同一套读法
/// （占用/温度/功耗/显存走 NVML，频率/热点/显存结温走 NVAPI），细节见 <see cref="NvGpu"/>；
/// <b>A 卡</b>走 AMD 驱动自带的 ADL（<c>atiadlxx.dll</c>），PMLog 一次拿整张传感器表，细节见 <see cref="AmdGpu"/>。
/// 两条都不通时各项一律 -1。</item>
/// </list>
/// 读一次的代价：NVML/NVAPI 几次调用约几微秒，热区计数器用一个常开查询时每次约 0.1 毫秒
/// （第一次建查询约 130 毫秒，发生在后台线程，不卡游戏）。</para>
///
/// <para><b>为什么不是"PredatorSense 那条路"</b>（2026-11-28 排查）：PredatorSense 是向 Acer 自己的
/// 服务（<c>ADESv2Svc</c>，<c>127.0.0.1:51779</c>）要 <c>GET_MONITOR_DATA</c>，底层是 Acer 驱动 + EC；
/// 那是厂商私有协议、只有 Acer 机器有，做进 mod 等于"只有 Predator 用户能用"。
/// 但它的 GPU 侧同样走 NVIDIA 驱动接口（<c>nvidia-smi</c> 底层即 NVML），所以这里读到的 GPU 占用 / 温度
/// **应当和它显示的基本一致**；CPU 温度它可能直接读 EC（更贴核心），这里走的是同一份固件数据的
/// 系统公开出口，**可能有几度差**。</para>
/// </summary>
public static class HardwareStats
{
    const string T = "[硬件]";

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
    static bool _loggedInventory;    // 传感器清单只打一次日志

    static bool _pdhTried, _pdhOk;
    static IntPtr _pdhQuery, _pdhCounter;

    // ── 对外（全部是 F4 性能录制用的）───────────────────────────────────────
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
        NvGpu.Stop();    // 显卡上下文各自收
        AmdGpu.Stop();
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
#endif
