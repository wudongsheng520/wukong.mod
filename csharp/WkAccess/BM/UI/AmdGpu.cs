using System.Runtime.InteropServices;
using WkAccess.A11y;

namespace WkAccess.BM.UI;

/// <summary>
/// AMD 显卡读数（2026-12-01，用户：「直接让 MOD 读 A 卡完全对标 FurMark，因为 FurMark 是经过足够多样本验证的」）。
///
/// <para><b>为什么这套接口可信</b>：FurMark 的监控插件读 A 卡走的也是这条路——AMD 驱动自带的 ADL
/// （<c>System32\atiadlxx.dll</c>），核心是 ADL2 的 <c>ADL2_New_QueryPMLogData_Get</c> 一次取回一整张传感器表。
/// 它和 N 卡的 <c>nvml.dll</c> 一个性质：驱动自带、用户态、不要管理员、不装驱动、不随 mod 分发
/// （这个 DLL 也**不能**打进包：私有组件、版本跟驱动走，错版本会崩且涉及版权）。</para>
///
/// <para><b>三档数据源，从好到差</b>：
/// <list type="number">
/// <item><b>PMLog</b>（<c>ADL2_New_QueryPMLogData_Get</c>，ADL 17.1 / 2020 年后的驱动）：一次拿整张表。
/// 占用 = 19（图形活动度，缺则 20 显存活动度）；温度 = 8（边缘）→ 28（GFX）→ 29（SoC）→ 27（热点）；
/// 功耗 = 73（整板）→ 23（ASIC）→ 30（GFX）；频率 = 1（GFXCLK）。
/// 每个传感器自带「这张卡到底有没有这个数」的标记，没有的跳过。</item>
/// <item><b>显存</b>：<c>ADL2_Adapter_DedicatedVRAMUsage_Get</c>（专用显存已用，MB），
/// 老驱动退 <c>ADL2_Adapter_VRAMUsage_Get</c>。</item>
/// <item><b>Overdrive6</b>（<c>ADL2_Overdrive6_CurrentStatus_Get</c> / <c>_Temperature_Get</c>，2012 年 GCN 起）：
/// PMLog 缺占用/温度时兜底；它只有这两个数，没有功耗/频率/显存。</item>
/// </list>
/// 三条问的是同一个报数员（驱动），所以能拿多少拿多少，缺的留 -1。</para>
///
/// <para><b>没有 A 卡机器可验（截至 2026-12-01）</b>：本文件按 AMD 官方 ADL SDK 写
/// （传感器编号见 <c>ADL_PMLOG_SENSORS</c>、表结构见 <c>ADLPMLogDataOutput</c>），
/// 每个数都过合理性闸门（占用 0~100、温度 20~110°C、频率 100~4000MHz、功耗 1~1500W、显存 0~128GB），
/// 不在范围内或接口回错一律当「读不到」，绝不给播报/录制塞假数。首次成功读数会在日志里写明来源与各项数值，
/// A 卡玩家反馈时照这一行看。</para>
///
/// <para><b>不轮询</b>：只有按 <c>Shift+F1</c>（<see cref="HardwareSpeaker.SpeakCurrent"/>）或
/// F4 性能录制每秒结算（<see cref="HardwareSpeaker.ReadGpuStats"/>）时才读一次；
/// ADL 上下文首次用到时建一次，<c>DeInit</c> 里销毁。</para>
/// </summary>
internal static class AmdGpu
{
    const string T = "[硬件]";

    /// <summary>ADL 返回码：0 = OK，其余一律当"这条路不通"。</summary>
    const int ADL_OK = 0;

    // ── PMLog 传感器编号（AMD 官方 ADL SDK 的 ADL_PMLOG_SENSORS 枚举）────────────
    const int PMLOG_CLK_GFXCLK = 1;            // 图形核心频率（MHz）
    const int PMLOG_TEMPERATURE_EDGE = 8;      // 核心边缘温度（°C）——和 NVML 的"整卡温度"同一口径
    const int PMLOG_INFO_ACTIVITY_GFX = 19;    // GPU 图形活动度（%）
    const int PMLOG_INFO_ACTIVITY_MEM = 20;    // 显存活动度（%），图形那条缺时兜底
    const int PMLOG_ASIC_POWER = 23;           // ASIC 功耗（W）
    const int PMLOG_TEMPERATURE_HOTSPOT = 27;  // 热点/结温（°C），边缘和 GFX 都缺时才用它
    const int PMLOG_TEMPERATURE_GFX = 28;      // GFX 温度（°C），APU 上常见
    const int PMLOG_TEMPERATURE_SOC = 29;      // SoC 温度（°C），APU 上常见
    const int PMLOG_GFX_POWER = 30;            // GFX 功耗（W）
    const int PMLOG_BOARD_POWER = 73;          // 整板功耗（W，ADL 17.1 起、RX 7000 那代开始有）

    /// <summary><c>ADLPMLogDataOutput</c>：<c>int size</c> + <c>ADLSingleSensorData[256]</c>
    /// （每个 = <c>int supported; int value;</c>），共 4 + 256×8 = 2052 字节。调用前必须把 size 填成它。
    /// 实际分配时**多留 512 字节余量**：万一将来驱动的传感器槽位比 SDK 这份多，也写不出我们这块内存
    /// （宁可多占半 K，也不要让驱动越界写坏堆）。</summary>
    const int PMLOG_SENSORS = 256;
    const int PMLOG_SIZE = 4 + PMLOG_SENSORS * 8;
    const int PMLOG_SLACK = 512;

    /// <summary>合理性闸门：超出当"读不到"（和 CPU 温度那条同一个口径，别给播报/录制塞假数）。</summary>
    const int TempMin = 20, TempMax = 110;
    const int HotspotMax = 125;
    const int ClockMin = 100, ClockMax = 4000;
    const int PowerMin = 1, PowerMax = 1500;
    const int VramMax = 131072;   // MB，128GB，够任何单卡

    // ── 状态 ────────────────────────────────────────────────────────────────
    static readonly object _lock = new();
    static bool _tried, _ok;
    static IntPtr _ctx = IntPtr.Zero;
    static IntPtr _pmlogBuf = IntPtr.Zero;
    static int _adapterCount;
    static bool _loggedFail, _loggedSource;

    /// <summary>各条路"这个驱动有没有这个导出"的探测结果（只探一次）。</summary>
    static bool _pmlogTried, _pmlogOk, _od6Tried, _od6Ok;
    static bool _vramTried, _vramOk, _vramOldTried, _vramOldOk;

    /// <summary>回调委托挂在静态字段里，否则被 GC 收走就是野函数指针。</summary>
    static AdlMalloc? _mallocKeepAlive;
    static UcrtMalloc? _ucrtMalloc;

    /// <summary>一次读数：<c>Known</c> = 认出这张 A 卡（哪怕某个数没读到）；各项 -1 = 读不到。</summary>
    internal struct Reading
    {
        public bool Known;
        public int Usage;
        public int TempC;
        public int PowerW;
        public int ClockMhz;
        public int VramMb;
        public string Source;
    }

    // ── 对外 ───────────────────────────────────────────────────────────────
    /// <summary>读一次 A 卡（占用/温度/功耗/频率/显存）。<c>false</c> = 这台机器上没有可用的 A 卡读数。</summary>
    internal static bool TryRead(out Reading reading)
    {
        reading = default;
        reading.Usage = -1;
        reading.TempC = -1;
        reading.PowerW = -1;
        reading.ClockMhz = -1;
        reading.VramMb = -1;
        reading.Source = "";

        lock (_lock)
        {
            if (!EnsureAdl()) return false;
            try
            {
                // 逐个适配器试（不调 AdapterInfo 认卡，见文件头）；谁最忙就是游戏在用的那张
                int bestScore = -1;
                Reading best = default;

                for (int i = 0; i < _adapterCount; i++)
                {
                    int usage = -1, temp = -1, power = -1, clock = -1;
                    bool pmlog = ReadPmlog(i, ref usage, ref temp, ref power, ref clock);

                    // PMLog 缺占用或温度才去问老路（老路只有这两个数）
                    bool od6 = false;
                    if (usage < 0 || temp < 0)
                    {
                        int u2 = -1, t2 = -1;
                        od6 = ReadOd6(i, ref u2, ref t2);
                        if (usage < 0) usage = u2;
                        if (temp < 0) temp = t2;
                    }

                    int vram = ReadVram(i);
                    if (!pmlog && !od6 && vram < 0) continue;

                    int score = usage >= 0 ? usage : 0;
                    if (score > bestScore)
                    {
                        bestScore = score;
                        best = new Reading
                        {
                            Known = true,
                            Usage = usage,
                            TempC = temp,
                            PowerW = power,
                            ClockMhz = clock,
                            VramMb = vram,
                            Source = pmlog && od6 ? "AMD PMLog+OD6" : (pmlog ? "AMD PMLog" : "AMD OD6"),
                        };
                    }
                }

                if (bestScore < 0)
                {
                    if (!_loggedFail)
                    {
                        _loggedFail = true;
                        A11yLog.Info($"{T} ADL 起来了，但 {_adapterCount} 个适配器都没给出 A 卡读数（多半是 N 卡机器上 ADL 也报了适配器）→ A 卡这一路不参与");
                    }
                    return false;
                }

                reading = best;
                LogSourceOnce(reading);
                return true;
            }
            catch (Exception ex)
            {
                // 只留这一处网：驱动里没有某个导出时不至于把整次播报弄哑
                A11yLog.Warning($"{T} ADL 读取出错: {ex.GetType().Name}: {ex.Message} → A 卡这一路不参与");
                return false;
            }
        }
    }

    /// <summary>收摊（<c>HardwareSpeaker.Stop</c> 调，热重载防上下文泄漏）。</summary>
    internal static void Stop()
    {
        lock (_lock)
        {
            try { if (_ctx != IntPtr.Zero) ADL2_Main_Control_Destroy(_ctx); } catch { }
            _ctx = IntPtr.Zero;
            if (_pmlogBuf != IntPtr.Zero)
            {
                try { Marshal.FreeHGlobal(_pmlogBuf); } catch { }
                _pmlogBuf = IntPtr.Zero;
            }
            _ok = false;
            _tried = false;
            _adapterCount = 0;
            _loggedFail = false;
            _loggedSource = false;
            _pmlogTried = _pmlogOk = _od6Tried = _od6Ok = false;
            _vramTried = _vramOk = _vramOldTried = _vramOldOk = false;
            _mallocKeepAlive = null;
        }
    }

    // ── 三档读法 ───────────────────────────────────────────────────────────
    /// <summary>新路：PMLog 一整张传感器表（占用/温度/功耗/频率一次拿）。
    /// <para>两处已知坑都在这里挡住：① 有人的驱动里**根本没有这个导出**
    /// （"ADL2_New_QueryPMLogData_Get is missing from ADL shared library"），所以先 <c>GetProcAddress</c>
    /// 探一下再调，不去赌异常；② 18.1 的 SDK 已把它标成 deprecated，将来换掉也不奇怪——
    /// 整段包 try/catch，失败只是"这条路不通"，不影响老路。</para></summary>
    static bool ReadPmlog(int adapterIndex, ref int usage, ref int temp, ref int power, ref int clock)
    {
        if (!Probe("ADL2_New_QueryPMLogData_Get", ref _pmlogTried, ref _pmlogOk, "新路 PMLog")) return false;
        try
        {
            if (_pmlogBuf == IntPtr.Zero) _pmlogBuf = Marshal.AllocHGlobal(PMLOG_SIZE + PMLOG_SLACK);
            Marshal.WriteInt32(_pmlogBuf, 0, PMLOG_SIZE);   // 结构体第一个字段 size 必须填对

            if (ADL2_New_QueryPMLogData_Get(_ctx, adapterIndex, _pmlogBuf) != ADL_OK) return false;

            if (usage < 0) usage = Gate(Sensor(PMLOG_INFO_ACTIVITY_GFX), 0, 100);
            if (usage < 0) usage = Gate(Sensor(PMLOG_INFO_ACTIVITY_MEM), 0, 100);
            if (temp < 0) temp = Gate(Sensor(PMLOG_TEMPERATURE_EDGE), TempMin, TempMax);
            if (temp < 0) temp = Gate(Sensor(PMLOG_TEMPERATURE_GFX), TempMin, TempMax);
            if (temp < 0) temp = Gate(Sensor(PMLOG_TEMPERATURE_SOC), TempMin, TempMax);
            if (temp < 0) temp = Gate(Sensor(PMLOG_TEMPERATURE_HOTSPOT), TempMin, HotspotMax);
            if (power < 0) power = PowerFromSensors();
            if (clock < 0) clock = Gate(Sensor(PMLOG_CLK_GFXCLK), ClockMin, ClockMax);

            return usage >= 0 || temp >= 0 || power >= 0 || clock >= 0;
        }
        catch (Exception ex)
        {
            _pmlogOk = false;
            A11yLog.Warning($"{T} PMLog 读取出错（{ex.GetType().Name}）→ 退老路 Overdrive6");
            return false;
        }
    }

    /// <summary>功耗：整板(73) → ASIC(23) → GFX(30)，第一个在合理区间里的就是它。
    /// 个别驱动把瓦数报成毫瓦（五位数），这里按 &gt;=2000 折算回瓦。</summary>
    static int PowerFromSensors()
    {
        int[] ids = { PMLOG_BOARD_POWER, PMLOG_ASIC_POWER, PMLOG_GFX_POWER };
        foreach (int id in ids)
        {
            int v = Sensor(id);
            if (v <= 0) continue;
            if (v >= 2000) v /= 1000;
            if (v >= PowerMin && v <= PowerMax) return v;
        }
        return -1;
    }

    /// <summary>显存：专用显存已用（MB）。新接口没有就退老接口；两者都不行留 -1。</summary>
    static int ReadVram(int adapterIndex)
    {
        if (Probe("ADL2_Adapter_DedicatedVRAMUsage_Get", ref _vramTried, ref _vramOk, "专用显存用量"))
        {
            try
            {
                if (ADL2_Adapter_DedicatedVRAMUsage_Get(_ctx, adapterIndex, out int mb) == ADL_OK
                    && mb >= 0 && mb <= VramMax) return mb;
            }
            catch { }
        }
        if (Probe("ADL2_Adapter_VRAMUsage_Get", ref _vramOldTried, ref _vramOldOk, "显存用量（老接口）"))
        {
            try
            {
                if (ADL2_Adapter_VRAMUsage_Get(_ctx, adapterIndex, out int mb) == ADL_OK
                    && mb >= 0 && mb <= VramMax) return mb;
            }
            catch { }
        }
        return -1;
    }

    /// <summary>老路：Overdrive6 两句（2012 年 GCN 起；PMLog 缺占用/温度时补齐）。</summary>
    static bool ReadOd6(int adapterIndex, ref int usage, ref int temp)
    {
        if (!Probe("ADL2_Overdrive6_CurrentStatus_Get", ref _od6Tried, ref _od6Ok, "老路 Overdrive6")) return false;
        bool any = false;
        try
        {
            if (ADL2_Overdrive6_CurrentStatus_Get(_ctx, adapterIndex, out Od6Status st) == ADL_OK
                && st.ActivityPercent >= 0 && st.ActivityPercent <= 100)
            {
                if (usage < 0) usage = st.ActivityPercent;
                any = true;
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"{T} Overdrive6 占用读取出错（{ex.GetType().Name}）");
        }

        if (temp < 0)
        {
            try
            {
                if (ADL2_Overdrive6_Temperature_Get(_ctx, adapterIndex, out int t) == ADL_OK
                    && t >= TempMin && t <= TempMax)
                {
                    temp = t;
                    any = true;
                }
            }
            catch (Exception ex)
            {
                A11yLog.Warning($"{T} Overdrive6 温度读取出错（{ex.GetType().Name}）");
            }
        }
        return any;
    }

    /// <summary>这个驱动到底有没有导出某个接口（只探一次，结果记住）。</summary>
    static bool Probe(string export, ref bool tried, ref bool ok, string what)
    {
        if (tried) return ok;
        tried = true;
        IntPtr h = GetModuleHandleW("atiadlxx.dll");
        if (h == IntPtr.Zero) return false;   // 理论上不会：ADL 上下文都建起来了才走到这
        ok = GetProcAddress(h, export) != IntPtr.Zero;
        if (!ok) A11yLog.Info($"{T} 这个驱动里没有 {what} 的接口（{export}）→ 这条路不通");
        return ok;
    }

    /// <summary>取表里第 <paramref name="id"/> 号传感器的原始值；驱动说"这张卡没有"就给 -1。</summary>
    static int Sensor(int id)
    {
        if (_pmlogBuf == IntPtr.Zero || id < 0 || id >= PMLOG_SENSORS) return -1;
        int at = 4 + id * 8;
        if (Marshal.ReadInt32(_pmlogBuf, at) == 0) return -1;   // supported = 0
        return Marshal.ReadInt32(_pmlogBuf, at + 4);
    }

    /// <summary>合理性闸门：区间内才认，否则当读不到。</summary>
    static int Gate(int v, int min, int max) => v >= min && v <= max ? v : -1;

    /// <summary>首次成功读数记一行"来源 + 各项数值"，A 卡玩家反馈时照这行看。</summary>
    static void LogSourceOnce(Reading r)
    {
        if (_loggedSource) return;
        _loggedSource = true;
        A11yLog.Info($"{T} A 卡读数来源：{r.Source}"
                     + $"（占用 {(r.Usage >= 0 ? r.Usage + "%" : "读不到")}"
                     + $"、温度 {(r.TempC >= 0 ? r.TempC + "°C" : "读不到")}"
                     + $"、功耗 {(r.PowerW >= 0 ? r.PowerW + "W" : "读不到")}"
                     + $"、频率 {(r.ClockMhz >= 0 ? r.ClockMhz + "MHz" : "读不到")}"
                     + $"、显存 {(r.VramMb >= 0 ? r.VramMb + "MB" : "读不到")}）");
    }

    // ── 初始化 ─────────────────────────────────────────────────────────────
    static bool EnsureAdl()
    {
        if (_tried) return _ok;
        _tried = true;
        try
        {
            ResolveUcrtMalloc();
            _mallocKeepAlive = AdlAlloc;

            int rc = ADL2_Main_Control_Create(_mallocKeepAlive, 1, out _ctx);
            if (rc != ADL_OK || _ctx == IntPtr.Zero)
            {
                _ctx = IntPtr.Zero;
                A11yLog.Warning($"{T} ADL 初始化失败（返回 {rc}）→ A 卡 GPU 读不到（N 卡不受影响）");
                return false;
            }

            if (ADL2_Adapter_NumberOfAdapters_Get(_ctx, out int count) != ADL_OK || count <= 0)
            {
                A11yLog.Warning($"{T} ADL 看不到显卡（数量={count}）→ A 卡 GPU 读不到");
                ADL2_Main_Control_Destroy(_ctx);
                _ctx = IntPtr.Zero;
                return false;
            }

            _adapterCount = count;
            _ok = true;
            A11yLog.Info($"{T} ✅ ADL 可用（{count} 个适配器；atiadlxx.dll），A 卡走 ADL2 PMLog"
                         + "（占用/温度/功耗/频率/显存），PMLog 不通再退 Overdrive6");
            return true;
        }
        catch (DllNotFoundException)
        {
            A11yLog.Info($"{T} 找不到 atiadlxx.dll（不是 A 卡 / 没装 AMD 驱动）→ A 卡这一路不参与");
            return false;
        }
        catch (EntryPointNotFoundException)
        {
            A11yLog.Warning($"{T} atiadlxx.dll 里没有 ADL2 接口（驱动太老）→ A 卡 GPU 读不到");
            return false;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"{T} ADL 初始化异常: {ex.GetType().Name}: {ex.Message} → A 卡 GPU 读不到");
            return false;
        }
    }

    // ── ADL 要的那块"记账本" ────────────────────────────────────────────────
    /// <summary>ADL 的内存分配回调（<c>ADL_MAIN_MALLOC_CALLBACK</c>：参数是字节数，返回内存块）。
    /// 这是 ADL2 起步的**强制**要求，不是兜底。</summary>
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate IntPtr AdlMalloc(int size);

    /// <summary>UCRT 的 <c>malloc</c>（x64 下 size_t 是 8 字节）。</summary>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate IntPtr UcrtMalloc(UIntPtr size);

    /// <summary>ADL 之后用**它自己 CRT 的 <c>free()</c>** 释放这块内存，所以必须配对同一套 UCRT 的
    /// <c>malloc</c>；用 <c>Marshal.AllocHGlobal</c>（LocalAlloc）会和 <c>free()</c> 混用坏堆。
    /// 拿不到 ucrtbase 的 malloc 时才退回 AllocHGlobal（保底，正常 Windows 10/11 不会走到）。</summary>
    static IntPtr AdlAlloc(int size)
    {
        var m = _ucrtMalloc;
        if (m != null)
        {
            try { return m((UIntPtr)(uint)size); } catch { }
        }
        return Marshal.AllocHGlobal(size);
    }

    static void ResolveUcrtMalloc()
    {
        if (_ucrtMalloc != null) return;
        try
        {
            IntPtr h = LoadLibraryW("ucrtbase.dll");
            if (h == IntPtr.Zero) return;
            IntPtr p = GetProcAddress(h, "malloc");
            if (p == IntPtr.Zero) return;
            _ucrtMalloc = (UcrtMalloc)Marshal.GetDelegateForFunctionPointer(p, typeof(UcrtMalloc));
        }
        catch { }
    }

    // ── P/Invoke ──────────────────────────────────────────────────────────
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr LoadLibraryW(string fileName);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr GetModuleHandleW(string moduleName);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
    static extern IntPtr GetProcAddress(IntPtr module, string procName);

    [DllImport("atiadlxx.dll")]
    static extern int ADL2_Main_Control_Create(AdlMalloc callback, int enumConnectedAdapters, out IntPtr context);

    [DllImport("atiadlxx.dll")]
    static extern int ADL2_Main_Control_Destroy(IntPtr context);

    [DllImport("atiadlxx.dll")]
    static extern int ADL2_Adapter_NumberOfAdapters_Get(IntPtr context, out int numAdapters);

    /// <summary>PMLog：第三个参数是 <c>ADLPMLogDataOutput*</c>（size + 256 个 sensor）。
    /// 用裸指针传，避免结构体 marshal 在 ADL 版本间对不上。</summary>
    [DllImport("atiadlxx.dll")]
    static extern int ADL2_New_QueryPMLogData_Get(IntPtr context, int adapterIndex, IntPtr output);

    [DllImport("atiadlxx.dll")]
    static extern int ADL2_Adapter_DedicatedVRAMUsage_Get(IntPtr context, int adapterIndex, out int vramUsageInMB);

    [DllImport("atiadlxx.dll")]
    static extern int ADL2_Adapter_VRAMUsage_Get(IntPtr context, int adapterIndex, out int vramUsageInMB);

    [DllImport("atiadlxx.dll")]
    static extern int ADL2_Overdrive6_CurrentStatus_Get(IntPtr context, int adapterIndex, out Od6Status status);

    [DllImport("atiadlxx.dll")]
    static extern int ADL2_Overdrive6_Temperature_Get(IntPtr context, int adapterIndex, out int temperature);

    /// <summary><c>ADLOD6CurrentStatus</c>：9 个 int 连排。只用第一个 <c>iActivityPercent</c>
    /// （官方注释："Current GPU activity in percent. This indicates how busy the GPU is."），
    /// 其余字段照着官方结构列齐，免得结构体大小和驱动那边对不上。</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct Od6Status
    {
        public int ActivityPercent;
        public int CurrentBusLanes;
        public int CurrentBusSpeed;
        public int CurrentPerformanceLevel;
        public int EngineClock;
        public int ExtMask;
        public int ExtValue;
        public int MaximumBusLanes;
        public int MemoryClock;
    }
}
