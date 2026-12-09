using System.Runtime.InteropServices;
using System.Text;
using WkAccess.A11y;

// 调试版专有（2026-12-09）：只服务 F4 性能录制的 CSV 列；玩家版（WKA_STABLE）不编译资源监控代码。
// 开发版（-p:DevPerf=true，WKA_DEV_PERF）照调试版处理：F4 录制要这一列数据。
#if !WKA_STABLE || WKA_DEV_PERF
namespace WkAccess.BM.UI;

/// <summary>
/// NVIDIA 显卡读数（2026-12-01，用户：「N 卡的读取方式也全面对标一下 FurMark」）。
///
/// <para><b>FurMark 读 N 卡用的是两套驱动接口，各管一块、互不兜底</b>（实测于 2026-12-01，
/// RTX 4060 Laptop + 驱动 531.61 + FurMark 2.10.2，两者同时跑同一场景逐行对表）：
/// <list type="number">
/// <item><b>NVML</b>（<c>System32\nvml.dll</c>，随驱动安装）：
/// 占用 <c>nvmlDeviceGetUtilizationRates</c>、核心温度 <c>nvmlDeviceGetTemperature</c>、
/// 功耗 <c>nvmlDeviceGetPowerUsage</c>、显存 <c>nvmlDeviceGetMemoryInfo</c>、
/// 降频原因 <c>nvmlDeviceGetCurrentClocksThrottleReasons</c>（FurMark 不记这项，录制留着有用）。
/// FurMark 的 <c>gpu_usage / gpu_temp / gpu_power / vram_usage</c> 就是这四个，
/// 本机实测两边数字一致（46°C / 6~7W / 99~100%）。</item>
/// <item><b>NVAPI</b>（<c>System32\nvapi64.dll</c>，同一个驱动带的私有接口；
/// 用 <c>nvapi_QueryInterface</c> 按函数编号取地址，所以 FurMark 的监控插件里只看得见
/// <c>nvapi64.dll</c> + <c>nvapi_QueryInterface</c> 两个字符串）：核心/显存频率
/// <c>NvAPI_GPU_GetAllClockFrequencies</c>、热点与显存结温 <c>NvAPI_GPU_GetThermalSensors</c>。</item>
/// </list></para>
///
/// <para><b>为什么频率必须走 NVAPI</b>（本机实测，不是猜）：同样的负载下
/// <c>nvmlDeviceGetClockInfo</c> 在笔记本驱动上给出的是**恒定死值**——满载 100%、74W 时仍报 210MHz，
/// NVAPI 同一刻报 2550MHz，与 FurMark 的 <c>gpu_core_clock</c> 完全一致；
/// 显存那条同理（NVML 恒 8000，NVAPI 空闲 405 / 满载 8001）。
/// 换 NVAPI 之前，F4 录制里的 <c>gpu_mhz</c> 一列整段都是 210（2026-12-01 那两次录制就是），
/// 等于没有频率。</para>
///
/// <para><b>热点与显存结温</b>：NVML 没有任何导出能读这两项（驱动里连
/// <c>nvmlDeviceGetThermalSensors</c> 都不导出），NVAPI 的 <c>NvAPI_GPU_GetThermalSensors</c>
/// 一次给回 8 个内部温度通道（定点数，值 = 温度 × 256）。按芯片代数取通道（这是
/// LibreHardwareMonitor 多年对表后的结论）：RTX 40 系 → 热点 <c>[1]</c>、显存结温 <c>[7]</c>；
/// RTX 50 系/Blackwell → 热点已不再公开（<c>[1]</c> 变成核心温度），只取显存结温 <c>[2]</c>；
/// 其余（30 系及更早）→ 热点 <c>[1]</c>、显存结温 <c>[9]</c>。
/// 本机实测：热点 66.4°C / 显存结温 70.0°C，FurMark 同时刻 <c>gpu_hotspot</c> 63~67、
/// <c>vram_temp</c> 70~72，对得上。</para>
///
/// <para><b>两种卡都没有的、或者本机摸不到的东西，一律留 -1（读不到），绝不编数</b>：
/// 每个数都过合理性闸门（占用 0~100、温度 20~125°C、频率 100~5000MHz、功耗 1~1500W、显存 0~128GB）。
/// NVAPI 起不来（不是 N 卡 / 老驱动没有私有接口）时，只是频率与那两项温度读不到，
/// 占用/温度/功耗/显存照样有；NVML 起不来才是「N 卡读不到」。</para>
///
/// <para><b>不轮询</b>：只有 F4 性能录制每秒结算（<see cref="HardwareStats.ReadGpuStats"/>）时才读一次；
/// 两套上下文首次用到时建一次，<c>DeInit</c> 里收摊。
/// （2026-12-09 起 <c>Shift+F1</c> 硬件播报已删，本类只剩 F4 录制这条调用路。）</para>
/// </summary>
internal static class NvGpu
{
    const string T = "[硬件]";

    /// <summary>NVML 返回码：0 = OK。</summary>
    const int NVML_OK = 0;

    /// <summary>NVML 温度传感器：0 = 整卡（NVML_TEMPERATURE_GPU）。</summary>
    const uint NVML_TEMPERATURE_GPU = 0;

    /// <summary>NVML 时钟域：0 = 图形核心，2 = 显存（<c>NVML_CLOCK_GRAPHICS / NVML_CLOCK_MEM</c>）。</summary>
    const uint NVML_CLOCK_GRAPHICS = 0;

    // ── NVAPI 函数编号（<c>nvapi_QueryInterface</c> 的入参；NVIDIA 私有编码，多年不变）──
    const uint NVAPI_Initialize = 0x0150E828;
    const uint NVAPI_EnumPhysicalGPUs = 0xE5AC921F;
    const uint NVAPI_GPU_GetAllClockFrequencies = 0xDCB616C3;
    const uint NVAPI_GPU_GetThermalSensors = 0x65FE3AAD;

    /// <summary>NVAPI 时钟域：0 = 图形核心，4 = 显存（<c>NvGpuPublicClockId</c>）。</summary>
    const int NVAPI_CLOCK_GRAPHICS = 0;
    const int NVAPI_CLOCK_MEMORY = 4;

    // ── NVAPI 两块缓冲（布局按 NVIDIA 头文件；用裸指针读写，别让结构体 marshal 猜）──
    /// <summary><c>NV_GPU_THERMAL_SENSORS</c> v2：version(4) + mask(4) + reserved[8](32) + temperatures[32](128)
    /// = 168 字节。温度是定点数：<b>值 / 256 = 摄氏度</b>。</summary>
    const int THERMAL_SIZE = 168;
    const int THERMAL_TEMPS_AT = 40;
    const int THERMAL_TEMP_COUNT = 32;

    /// <summary><c>NV_GPU_CLOCK_FREQUENCIES</c> v2：version(4) + reserved(4) + domains[32]{isPresent, kHz}
    /// = 264 字节。<c>isPresent</c> 的 bit0 = 这个域有效。</summary>
    const int CLOCKS_SIZE = 264;
    const int CLOCKS_DOMAINS_AT = 8;
    const int CLOCKS_DOMAIN_BYTES = 8;
    const int CLOCKS_DOMAIN_COUNT = 32;

    /// <summary>结构体版本号：低 16 位 = 结构体字节数，高 16 位 = 版本号（NVAPI 的规矩）。</summary>
    static uint NvapiVersion(int size, int version) => (uint)((size & 0xFFFF) | (version << 16));

    /// <summary>合理性闸门：超出当"读不到"（和 CPU 温度那条同一个口径，别给播报/录制塞假数）。</summary>
    const int TempMin = 20, TempMax = 125;
    const int ClockMin = 100, ClockMax = 5000;
    const int PowerMin = 1, PowerMax = 1500;
    const int VramMax = 131072;   // MB，128GB，够任何单卡

    // ── 状态 ────────────────────────────────────────────────────────────────
    static readonly object _lock = new();
    static bool _nvmlTried, _nvmlOk;
    static bool _nvapiTried, _nvapiOk;
    static string _names = "";
    static IntPtr _api;                          // nvapi64.dll 模块句柄
    static IntPtr _thermalBuf, _clocksBuf;
    static bool _loggedSource;
    static bool _loggedThermalFail;
    static int _thermalMask = -1;                // -1 = 还没探；0 = 这张卡没有内部温度通道

    static IntPtr[]? _gpuHandles;
    static uint _gpuHandleCount;

    /// <summary>热通道换算：当前芯片是 40 系 / 50 系 / 更早，决定取哪几个通道（见文件头）。</summary>
    static int _chip = ChipOther;
    const int ChipAda = 1, ChipBlackwell = 2, ChipOther = 0;

    /// <summary>委托挂在静态字段里，否则被 GC 收走就是野函数指针。</summary>
    static NvQueryInterface? _query;
    static NvInitialize? _initialize;
    static NvEnumPhysicalGpus? _enumGpus;
    static NvGetClockFrequencies? _getClocks;
    static NvGetThermalSensors? _getThermal;

    /// <summary>一次读数：<c>Known</c> = 认出这张 N 卡（哪怕某个数没读到）；各项 -1 = 读不到。</summary>
    internal struct Reading
    {
        public bool Known;
        public string Device;
        public int Usage;
        public int TempC;
        public int HotspotC;
        public int VramTempC;
        public int PowerW;
        public int ClockMhz;
        public int MemClockMhz;
        public int VramMb;
        public string Throttle;
    }

    // ── 对外 ───────────────────────────────────────────────────────────────
    /// <summary>读一次 N 卡。返回 <c>false</c> = 这台机器上没有可用的 N 卡（没 nvml.dll / NVML 初始化失败）。</summary>
    internal static bool TryRead(out Reading reading)
    {
        reading = Empty();

        lock (_lock)
        {
            try
            {
                if (!EnsureNvml()) return false;
                if (!PickBusiest(out IntPtr h, out int index)) return false;

                reading.Known = true;
                reading.Device = _names;

                // ① NVML 那几项（和 FurMark 同一个调用）
                if (NvmlGetUtilization(h, out NvmlUtilization util) == NVML_OK)
                    reading.Usage = Gate((int)util.Gpu, 0, 100);
                if (NvmlGetTemperature(h, NVML_TEMPERATURE_GPU, out uint t) == NVML_OK)
                    reading.TempC = Gate((int)t, TempMin, TempMax);
                if (NvmlGetPowerUsage(h, out uint mw) == NVML_OK)
                    reading.PowerW = Gate((int)(mw / 1000u), PowerMin, PowerMax);
                if (NvmlGetMemory(h, out NvmlMemory mem) == NVML_OK)
                {
                    reading.VramMb = Gate((int)(mem.Used / (1024UL * 1024UL)), 0, VramMax);
                }
                if (NvmlGetThrottleReasons(h, out ulong why) == NVML_OK)
                    reading.Throttle = DecodeThrottle(why);

                // ② NVAPI 那几项（频率 / 热点 / 显存结温）；起不来就只是这些读不到
                if (EnsureNvapi())
                {
                    ReadClockFrequencies(index, ref reading);
                    ReadThermalSensors(index, ref reading);
                }

                LogSourceOnce(reading);
                return true;
            }
            catch (Exception ex)
            {
                // 只留这一处网：驱动里没有某个导出时不至于把整次播报弄哑
                A11yLog.Warning($"{T} NVML/NVAPI 读取出错: {ex.GetType().Name}: {ex.Message} → N 卡这一路不参与");
                return false;
            }
        }
    }

    /// <summary>收摊（<c>HardwareStats.Stop</c> 调，热重载防句柄/上下文泄漏）。</summary>
    internal static void Stop()
    {
        lock (_lock)
        {
            try { if (_nvmlOk) NvmlShutdown(); } catch { }
            _nvmlOk = false;
            _nvmlTried = false;
            FreeBuffers();
            _nvapiOk = false;
            _nvapiTried = false;
            _api = IntPtr.Zero;
            _query = null;
            _initialize = null;
            _enumGpus = null;
            _getClocks = null;
            _getThermal = null;
            _gpuHandles = null;
            _gpuHandleCount = 0;
            _names = "";
            _loggedSource = false;
            _loggedThermalFail = false;
            _thermalMask = -1;
            _chip = ChipOther;
        }
    }

    /// <summary>性能录制开录时在后台把两套上下文建好（NVML 首次初始化几十毫秒、
    /// NVAPI 首次 LoadLibrary 也要时间，落进游戏帧里会顶掉一帧）。</summary>
    internal static void Warmup()
    {
        lock (_lock)
        {
            try
            {
                if (!EnsureNvml()) return;
                EnsureNvapi();
            }
            catch (Exception ex)
            {
                A11yLog.Warning($"{T} 显卡读数预热异常: {ex.GetType().Name}: {ex.Message}");
            }
        }
    }

    // ── NVML ───────────────────────────────────────────────────────────────
    /// <summary>挑「当前最忙的那张 N 卡」（游戏在跑时那张就是它）；都一样忙就用第 0 张。
    /// 同时给出索引——NVAPI 的物理 GPU 句柄是同一张卡、同一顺序，频率/温度要按索引对上去。</summary>
    static bool PickBusiest(out IntPtr handle, out int index)
    {
        handle = IntPtr.Zero;
        index = -1;
        if (NvmlGetCount(out uint count) != 0 || count == 0) return false;

        int bestUse = -1;
        for (uint i = 0; i < count; i++)
        {
            if (NvmlGetHandle(i, out IntPtr h) != 0) continue;
            if (NvmlGetUtilization(h, out NvmlUtilization u) != 0) continue;
            int pct = (int)u.Gpu;
            if (pct > bestUse) { bestUse = pct; handle = h; index = (int)i; }
        }
        return handle != IntPtr.Zero;
    }

    static bool EnsureNvml()
    {
        if (_nvmlTried) return _nvmlOk;
        _nvmlTried = true;
        try
        {
            if (NvmlInit() != 0)
            {
                A11yLog.Info($"{T} NVML 初始化失败（多半不是 N 卡，或驱动没装）→ N 卡这一路不参与");
                return false;
            }
            if (NvmlGetCount(out uint count) != 0 || count == 0)
            {
                A11yLog.Info($"{T} NVML 看不到显卡 → N 卡这一路不参与");
                NvmlShutdown();
                return false;
            }
            var names = new StringBuilder();
            for (uint i = 0; i < count; i++)
            {
                if (NvmlGetHandle(i, out IntPtr h) != 0) continue;
                var sb = new StringBuilder(96);
                if (NvmlGetName(h, sb, (uint)sb.Capacity) == 0)
                {
                    string n = sb.ToString();
                    names.Append($"#{i}={n}  ");
                    if (_chip == ChipOther) _chip = ChipOf(n);
                }
            }
            _names = names.ToString().Trim();
            _nvmlOk = true;
            A11yLog.Info($"{T} ✅ NVML 可用（{count} 张卡：{_names}），占用/温度/功耗/显存走它");
            return true;
        }
        catch (DllNotFoundException)
        {
            A11yLog.Info($"{T} 找不到 nvml.dll（不是 N 卡 / 没装 NVIDIA 驱动）→ N 卡这一路不参与");
            return false;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"{T} NVML 初始化异常: {ex.GetType().Name}: {ex.Message} → N 卡这一路不参与");
            return false;
        }
    }

    /// <summary>按显卡名字判断代数（热通道编号随代数变，见文件头）。</summary>
    static int ChipOf(string name)
    {
        if (name.IndexOf("RTX 50", StringComparison.OrdinalIgnoreCase) >= 0 ||
            name.IndexOf("Blackwell", StringComparison.OrdinalIgnoreCase) >= 0) return ChipBlackwell;
        if (name.IndexOf("RTX 40", StringComparison.OrdinalIgnoreCase) >= 0) return ChipAda;
        return ChipOther;
    }

    /// <summary>把 NVML 的降频原因位图翻成人话（只翻会真影响帧率的那几个；一个都没有就空串）。
    /// 位定义见 NVML 的 <c>nvmlClocksThrottleReason*</c>。</summary>
    static string DecodeThrottle(ulong bits)
    {
        var sb = new StringBuilder();
        if ((bits & 0x4) != 0) sb.Append("功耗墙");        // SwPowerCap
        if ((bits & 0x8) != 0) { if (sb.Length > 0) sb.Append('/'); sb.Append("硬件降速"); }       // HwSlowdown
        if ((bits & 0x20) != 0) { if (sb.Length > 0) sb.Append('/'); sb.Append("软件温度降频"); }  // SwThermalSlowdown
        if ((bits & 0x40) != 0) { if (sb.Length > 0) sb.Append('/'); sb.Append("硬件温度降频"); }  // HwThermalSlowdown
        if ((bits & 0x80) != 0) { if (sb.Length > 0) sb.Append('/'); sb.Append("电源制动"); }      // HwPowerBrakeSlowdown
        if (sb.Length > 0) return sb.ToString();
        // 只有"空闲/应用时钟"这类不影响帧率的位：当作没降频；别的未知位原样带上，方便以后对表
        return bits == 0 || bits == 0x1 || bits == 0x2 ? "" : "0x" + bits.ToString("X");
    }

    // ── NVAPI ──────────────────────────────────────────────────────────────
    /// <summary>起 NVAPI（私有接口，全靠 <c>nvapi_QueryInterface</c> 按编号取函数地址）。
    /// 起不来不影响 NVML 那几项，只是频率/热点/显存结温读不到。</summary>
    static bool EnsureNvapi()
    {
        if (_nvapiTried) return _nvapiOk;
        _nvapiTried = true;
        try
        {
            _api = LoadLibraryW("nvapi64.dll");
            if (_api == IntPtr.Zero)
            {
                A11yLog.Info($"{T} 找不到 nvapi64.dll → 频率/热点/显存结温读不到（其余照常）");
                return false;
            }
            IntPtr qi = GetProcAddress(_api, "nvapi_QueryInterface");
            if (qi == IntPtr.Zero)
            {
                A11yLog.Info($"{T} nvapi64.dll 里没有 nvapi_QueryInterface → 频率/热点/显存结温读不到");
                return false;
            }
            _query = (NvQueryInterface)Marshal.GetDelegateForFunctionPointer(qi, typeof(NvQueryInterface));
            _initialize = Bind<NvInitialize>(NVAPI_Initialize, "NvAPI_Initialize");
            _enumGpus = Bind<NvEnumPhysicalGpus>(NVAPI_EnumPhysicalGPUs, "NvAPI_EnumPhysicalGPUs");
            _getClocks = Bind<NvGetClockFrequencies>(NVAPI_GPU_GetAllClockFrequencies, "NvAPI_GPU_GetAllClockFrequencies");
            _getThermal = Bind<NvGetThermalSensors>(NVAPI_GPU_GetThermalSensors, "NvAPI_GPU_GetThermalSensors");
            if (_initialize == null || _enumGpus == null)
            {
                A11yLog.Info($"{T} NVAPI 缺基础函数 → 频率/热点/显存结温读不到");
                return false;
            }
            int rc = _initialize();
            if (rc != 0)
            {
                A11yLog.Info($"{T} NVAPI 初始化返回 {rc} → 频率/热点/显存结温读不到（其余照常）");
                return false;
            }
            var handles = new IntPtr[64];
            if (_enumGpus(handles, out uint count) != 0 || count == 0)
            {
                A11yLog.Info($"{T} NVAPI 枚举不到物理 GPU → 频率/热点/显存结温读不到（其余照常）");
                return false;
            }
            _gpuHandles = handles;
            _gpuHandleCount = count;
            _nvapiOk = true;
            A11yLog.Info($"{T} ✅ NVAPI 可用（nvapi64.dll），频率/热点/显存结温走它"
                         + (_getClocks == null ? "（这个驱动没有 GetAllClockFrequencies → 频率读不到）" : "")
                         + (_getThermal == null ? "（这个驱动没有 GetThermalSensors → 热点/显存结温读不到）" : ""));
            return true;
        }
        catch (Exception ex)
        {
            A11yLog.Info($"{T} NVAPI 不可用: {ex.GetType().Name}: {ex.Message} → 频率/热点/显存结温读不到");
            return false;
        }
    }

    static TDel? Bind<TDel>(uint id, string what) where TDel : Delegate
    {
        try
        {
            IntPtr fp = _query!(id);
            if (fp == IntPtr.Zero)
            {
                A11yLog.Info($"{T} 这个驱动没有 {what}（0x{id:X8}）");
                return null;
            }
            return (TDel)Marshal.GetDelegateForFunctionPointer(fp, typeof(TDel));
        }
        catch { return null; }
    }

    /// <summary>按索引把 NVAPI 的物理 GPU 句柄取出来（和 NVML 同一张卡、同一顺序；枚举一次就缓存）。</summary>
    static IntPtr NvapiGpu(int index)
    {
        var handles = _gpuHandles;
        if (handles == null || index < 0 || index >= _gpuHandleCount) return IntPtr.Zero;
        return handles[index];
    }

    /// <summary>核心/显存频率（<c>NvAPI_GPU_GetAllClockFrequencies</c>）。
    /// 显存报成 <b>GDDR 有效频率 = 实际 × 2</b>，和 FurMark 的 <c>vram_clock</c> 一个口径
    /// （本机实测：NVAPI 8001MHz → FurMark 16003）。</summary>
    static void ReadClockFrequencies(int index, ref Reading r)
    {
        if (_getClocks == null) return;
        IntPtr gpu = NvapiGpu(index);
        if (gpu == IntPtr.Zero) return;

        if (_clocksBuf == IntPtr.Zero) _clocksBuf = Marshal.AllocHGlobal(CLOCKS_SIZE);
        for (int i = 0; i < CLOCKS_SIZE; i++) Marshal.WriteByte(_clocksBuf, i, 0);
        Marshal.WriteInt32(_clocksBuf, 0, (int)NvapiVersion(CLOCKS_SIZE, 2));

        if (_getClocks(gpu, _clocksBuf) != 0) return;

        int gfxKhz = ClockDomain(NVAPI_CLOCK_GRAPHICS);
        if (gfxKhz > 0) r.ClockMhz = Gate(gfxKhz / 1000, ClockMin, ClockMax);

        int memKhz = ClockDomain(NVAPI_CLOCK_MEMORY);
        if (memKhz > 0) r.MemClockMhz = Gate(memKhz / 1000 * 2, ClockMin, ClockMax * 4);
    }

    static int ClockDomain(int domain)
    {
        if (domain < 0 || domain >= CLOCKS_DOMAIN_COUNT) return -1;
        int at = CLOCKS_DOMAINS_AT + domain * CLOCKS_DOMAIN_BYTES;
        int present = Marshal.ReadInt32(_clocksBuf, at);
        if ((present & 1) == 0) return -1;
        int khz = Marshal.ReadInt32(_clocksBuf, at + 4);
        return khz > 0 ? khz : -1;
    }

    /// <summary>热点 / 显存结温（<c>NvAPI_GPU_GetThermalSensors</c>）。
    /// 温度是定点数：<b>值 / 256 = °C</b>；通道编号随代数变（见文件头）。
    /// <para>入参 <c>mask</c> 必须先协商好：直接传 0 调用虽然"成功"，但驱动一个通道也不填
    /// （本机实测：0 时 8 个通道全 0；传 0xFF 才有数）。FurMark 的监控插件与
    /// LibreHardwareMonitor 都是先逐位试探、拿到这张卡支持的通道位图再读——这里照做，
    /// 位图只探一次。</para></summary>
    static void ReadThermalSensors(int index, ref Reading r)
    {
        if (_getThermal == null) return;
        IntPtr gpu = NvapiGpu(index);
        if (gpu == IntPtr.Zero) return;

        int mask = ThermalMask(gpu);
        if (mask == 0) return;

        if (ThermalCall(gpu, mask) != 0)
        {
            if (!_loggedThermalFail)
            {
                _loggedThermalFail = true;
                A11yLog.Info($"{T} NVAPI 热点/显存结温读不到（GetThermalSensors 调用失败）→ 这两项留 -1");
            }
            return;
        }

        int hotspotCh = _chip == ChipBlackwell ? -1 : 1;
        int vramCh = _chip == ChipAda ? 7 : _chip == ChipBlackwell ? 2 : 9;

        if (hotspotCh >= 0) r.HotspotC = Channel(hotspotCh);
        r.VramTempC = Channel(vramCh);
    }

    /// <summary>一次实际的 <c>GetThermalSensors</c> 调用：先把缓冲清零、填版本号和通道位图。</summary>
    static int ThermalCall(IntPtr gpu, int mask)
    {
        if (_thermalBuf == IntPtr.Zero) _thermalBuf = Marshal.AllocHGlobal(THERMAL_SIZE);
        for (int i = 0; i < THERMAL_SIZE; i++) Marshal.WriteByte(_thermalBuf, i, 0);
        Marshal.WriteInt32(_thermalBuf, 0, (int)NvapiVersion(THERMAL_SIZE, 2));
        Marshal.WriteInt32(_thermalBuf, 4, mask);
        return _getThermal!(gpu, _thermalBuf);
    }

    /// <summary>探出这张卡支持的温度通道位图（逐位试，第一位调不通就停，位图 = 它下面的那些位）。
    /// 只探一次，结果缓存；驱动给 0 就是"这台机器不给内部温度"。</summary>
    static int ThermalMask(IntPtr gpu)
    {
        if (_thermalMask >= 0) return _thermalMask;
        _thermalMask = 0;
        for (int bit = 0; bit < 32; bit++)
        {
            int m = 1 << bit;
            if (ThermalCall(gpu, m) != 0) { _thermalMask = m - 1; break; }
        }
        if (_thermalMask == 0)
            A11yLog.Info($"{T} 这张 N 卡不提供内部温度通道（NVAPI GetThermalSensors）→ 热点/显存结温读不到");
        return _thermalMask;
    }

    static int Channel(int ch)
    {
        if (ch < 0 || ch >= THERMAL_TEMP_COUNT) return -1;
        int raw = Marshal.ReadInt32(_thermalBuf, THERMAL_TEMPS_AT + ch * 4);
        if (raw <= 0) return -1;
        return Gate(raw / 256, TempMin, TempMax);
    }

    static void FreeBuffers()
    {
        try { if (_thermalBuf != IntPtr.Zero) Marshal.FreeHGlobal(_thermalBuf); } catch { }
        _thermalBuf = IntPtr.Zero;
        try { if (_clocksBuf != IntPtr.Zero) Marshal.FreeHGlobal(_clocksBuf); } catch { }
        _clocksBuf = IntPtr.Zero;
    }

    // ── 杂项 ───────────────────────────────────────────────────────────────
    static Reading Empty() => new()
    {
        Known = false,
        Device = "",
        Usage = -1,
        TempC = -1,
        HotspotC = -1,
        VramTempC = -1,
        PowerW = -1,
        ClockMhz = -1,
        MemClockMhz = -1,
        VramMb = -1,
        Throttle = "",
    };

    /// <summary>合理性闸门：区间内才认，否则当读不到。</summary>
    static int Gate(int v, int min, int max) => v >= min && v <= max ? v : -1;

    /// <summary>首次成功读数记一行"来源 + 各项数值"，N 卡玩家反馈时照这行看（也方便和 FurMark 对表）。</summary>
    static void LogSourceOnce(Reading r)
    {
        if (_loggedSource) return;
        _loggedSource = true;
        A11yLog.Info($"{T} N 卡读数来源：NVML（占用/温度/功耗/显存）+ NVAPI（频率/热点/显存结温）"
                     + $"（占用 {(r.Usage >= 0 ? r.Usage + "%" : "读不到")}"
                     + $"，温度 {(r.TempC >= 0 ? r.TempC + "°C" : "读不到")}"
                     + $"，热点 {(r.HotspotC >= 0 ? r.HotspotC + "°C" : "读不到")}"
                     + $"，显存结温 {(r.VramTempC >= 0 ? r.VramTempC + "°C" : "读不到")}"
                     + $"，功耗 {(r.PowerW >= 0 ? r.PowerW + "W" : "读不到")}"
                     + $"，频率 {(r.ClockMhz >= 0 ? r.ClockMhz + "MHz" : "读不到")}"
                     + $"，显存频率 {(r.MemClockMhz >= 0 ? r.MemClockMhz + "MHz" : "读不到")}"
                     + $"，显存 {(r.VramMb >= 0 ? r.VramMb + "MB" : "读不到")}）");
    }

    // ── P/Invoke ──────────────────────────────────────────────────────────
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr LoadLibraryW(string fileName);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
    static extern IntPtr GetProcAddress(IntPtr module, string procName);

    [DllImport("nvml.dll", EntryPoint = "nvmlInit_v2")]
    static extern int NvmlInit();

    [DllImport("nvml.dll", EntryPoint = "nvmlShutdown")]
    static extern int NvmlShutdown();

    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetCount_v2")]
    static extern int NvmlGetCount(out uint count);

    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetHandleByIndex_v2")]
    static extern int NvmlGetHandle(uint index, out IntPtr device);

    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetUtilizationRates")]
    static extern int NvmlGetUtilization(IntPtr device, out NvmlUtilization utilization);

    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetTemperature")]
    static extern int NvmlGetTemperature(IntPtr device, uint sensorType, out uint temperature);

    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetName", CharSet = CharSet.Ansi)]
    static extern int NvmlGetName(IntPtr device, StringBuilder name, uint length);

    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetMemoryInfo")]
    static extern int NvmlGetMemory(IntPtr device, out NvmlMemory memory);

    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetPowerUsage")]
    static extern int NvmlGetPowerUsage(IntPtr device, out uint milliwatts);

    [DllImport("nvml.dll", EntryPoint = "nvmlDeviceGetCurrentClocksThrottleReasons")]
    static extern int NvmlGetThrottleReasons(IntPtr device, out ulong reasons);

    // NVAPI 的入口都是 nvapi_QueryInterface 取出来的裸函数指针，这里只声明形状
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate IntPtr NvQueryInterface(uint id);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int NvInitialize();

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int NvEnumPhysicalGpus([Out] IntPtr[] handles, out uint count);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int NvGetClockFrequencies(IntPtr gpu, IntPtr buffer);

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate int NvGetThermalSensors(IntPtr gpu, IntPtr buffer);

    [StructLayout(LayoutKind.Sequential)]
    struct NvmlUtilization
    {
        public uint Gpu;
        public uint Memory;
    }

    /// <summary><c>nvmlMemory_t</c>：总/闲/用三个 ulong（字节）。</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct NvmlMemory
    {
        public ulong Total;
        public ulong Free;
        public ulong Used;
    }
}
#endif
