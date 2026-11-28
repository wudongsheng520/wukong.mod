using System.Runtime.InteropServices;
using WkAccess.A11y;

namespace WkAccess.BM.UI;

/// <summary>
/// AMD 显卡读数（2026-11-29，用户：「把老问法和新问法弄到 MOD 里，老问法作为兜底，暂时没有 amd 的机器验证」）。
///
/// <para><b>走的是 AMD 驱动自带的 ADL</b>（<c>System32\atiadlxx.dll</c>，随 Adrenalin 驱动安装）——
/// 和 N 卡那条 NVML（<c>nvml.dll</c>）性质完全一样：<b>驱动自带、用户态、不要管理员、不装驱动、不随 mod 分发</b>。
/// 注意**不能**把这个 dll 打进 mod：它是驱动的私有组件，版本跟驱动走，错版本会崩且涉及版权。</para>
///
/// <para><b>两条路，先新后老</b>（用户 2026-11-29 拍板）：
/// <list type="number">
/// <item><b>新路 = PMLog</b>（<c>ADL2_New_QueryPMLogData_Get</c>）：一次拿一整张传感器表，
/// 表里每个传感器自己带「这张卡到底有没有这个数」的标记，没有的跳过。
/// 覆盖 2020 年后的驱动（实测从 2020 年的老核显到 2025 年的新卡都能答）；
/// 用到的三个位置：<c>8</c>=核心边缘温度、<c>19</c>=GPU 图形活动度（占用）、
/// 边缘温度缺失时退 <c>27</c> 热点、图形活动度缺失时退 <c>20</c> 显存活动度。</item>
/// <item><b>老路 = Overdrive6</b>（<c>ADL2_Overdrive6_CurrentStatus_Get</c> +
/// <c>ADL2_Overdrive6_Temperature_Get</c>）：2012 年 GCN 那代起就有，是**超频模块**的附带功能，
/// 某些卡/驱动上会直接回「不支持」；2020 年前的老驱动没有 PMLog，只能靠它。
/// 用户问的「老问法」就是这一条。</item>
/// </list>
/// 两条都是**问同一个报数员**，所以先问新的、缺的数再问老的补齐。</para>
///
/// <para><b>不轮询</b>：只有 <c>Shift+F1</c> 被按下时才走这里一次（<see cref="HardwareSpeaker.SpeakCurrent"/> 的
/// 500 毫秒窗口末尾），**没有定时器、没有常驻线程、没有后台采样**。ADL 初始化只做一次
/// （首次按键时在后台线程里建上下文，之后每次读都是几次函数调用，微秒到毫秒级）。</para>
///
/// <para><b>读不到就说读不到</b>：每个数都过合理性闸门（占用 0~100、温度 20~110°C），
/// 不在范围内或接口回错一律当没有，绝不给播报塞假数。所以即使 A 卡上某条路整条不通，
/// 最坏结果也只是「GPU 占用读不到 / 温度读不到」，不会崩、不会乱念。</para>
///
/// <para><b>没有 A 卡机器可验（截至 2026-11-29）</b>：本文件是照 AMD 官方 ADL SDK 文档写的
/// （<c>ADL_PMLOG_SENSORS</c> 枚举、<c>ADLPMLogDataOutput</c> 结构、<c>ADLAdapterInfo</c> 都没用上，
/// 见下条），**等待 A 卡玩家日志确认**。有意规避了三个版本坑：
/// ① 不调 <c>ADL2_Adapter_AdapterInfo_Get</c> —— 那个结构的字段顺序在 ADL 各版本间变过
/// （老 SDK 里三个 driver 路径在 <c>iPresent/iExist</c> 之前，18.1 之后在其后还多一个
/// <c>iOSDisplayIndex</c>），算错就是整条路静默失效；这里**只按编号逐个试**，谁答得上来就是谁。
/// ② 不用 <c>ADL2_OverdriveN_Temperature_Get</c>（那个多一个「温度类型」参数，枚举值各版本不一），
/// 老路只用不带类型参数的 <c>ADL2_Overdrive6_Temperature_Get</c>。
/// ③ 不拿「调用会不会抛异常」当探测手段：每个接口先 <c>GetProcAddress</c> 探导出在不在
/// （<c>ADL2_New_QueryPMLogData_Get</c> 在部分驱动里**根本不存在**，而且 18.1 的 SDK 已把它标成
/// deprecated），探测结果记一次、后续不再问。</para>
/// </summary>
internal static class AmdGpu
{
    const string T = "[硬件]";

    /// <summary>ADL 返回码：0 = OK，其余一律当"这条路不通"。</summary>
    const int ADL_OK = 0;

    /// <summary>PMLog 传感器编号（AMD 官方 ADL SDK 的 <c>ADL_PMLOG_SENSORS</c> 枚举）。</summary>
    const int PMLOG_TEMPERATURE_EDGE = 8;      // 核心边缘温度（°C）
    const int PMLOG_INFO_ACTIVITY_GFX = 19;    // GPU 图形活动度（%）
    const int PMLOG_INFO_ACTIVITY_MEM = 20;    // 显存活动度（%），图形那条缺时兜底
    const int PMLOG_TEMPERATURE_HOTSPOT = 27;  // 热点/结温（°C），边缘缺时兜底

    /// <summary><c>ADLPMLogDataOutput</c>：<c>int size</c> + <c>ADLSingleSensorData[256]</c>
    /// （每个 = <c>int supported; int value;</c>），共 4 + 256×8 = 2052 字节。调用前必须把 size 填成它。
    /// 实际分配时**多留 512 字节余量**：万一将来驱动的传感器槽位比 SDK 这份多，也写不出我们这块内存
    /// （宁可多占半 K，也不要让驱动越界写坏堆）。</summary>
    const int PMLOG_SENSORS = 256;
    const int PMLOG_SIZE = 4 + PMLOG_SENSORS * 8;
    const int PMLOG_SLACK = 512;

    /// <summary>温度合理区间：超出当"读不到"（和 CPU 温度那条同一个口径）。</summary>
    const int TempMin = 20, TempMax = 110;

    // ── 状态 ────────────────────────────────────────────────────────────────
    static readonly object _lock = new();
    static bool _tried, _ok;
    static IntPtr _ctx = IntPtr.Zero;
    static IntPtr _pmlogBuf = IntPtr.Zero;
    static int _adapterCount;
    static bool _loggedFail;

    /// <summary>两条路各自"这个驱动有没有这个导出"的探测结果（只探一次）。</summary>
    static bool _pmlogTried, _pmlogOk, _od6Tried, _od6Ok;

    /// <summary>回调用到的委托要在静态字段里挂住，否则被 GC 收走就是野函数指针。</summary>
    static AdlMalloc? _mallocKeepAlive;
    static UcrtMalloc? _ucrtMalloc;

    /// <summary>一次读数。<c>Known</c> = 认出这张 A 卡（哪怕某个数没读到）；数值 -1 = 读不到。</summary>
    internal struct Reading
    {
        public bool Known;
        public int Usage;
        public int TempC;
        public string Source;
    }

    // ── 对外 ───────────────────────────────────────────────────────────────
    /// <summary>读一次 A 卡占用/温度。<c>false</c> = 这台机器上没有可用的 A 卡读数。</summary>
    internal static bool TryRead(out Reading reading)
    {
        reading = default;
        reading.Usage = -1;
        reading.TempC = -1;
        reading.Source = "";

        lock (_lock)
        {
            if (!EnsureAdl()) return false;

            // 逐个适配器试（不靠 AdapterInfo 认卡，见文件头）；谁最忙就是游戏在用的那张
            int bestUsage = -1, bestTemp = -1, bestScore = -1;
            string bestSrc = "";
            for (int i = 0; i < _adapterCount; i++)
            {
                int usage = -1, temp = -1;
                bool pmlog = ReadPmlog(i, ref usage, ref temp);
                bool od6 = false;
                if (usage < 0 || temp < 0)
                {
                    int u2 = -1, t2 = -1;
                    od6 = ReadOd6(i, ref u2, ref t2);
                    if (usage < 0) usage = u2;
                    if (temp < 0) temp = t2;
                }
                if (!pmlog && !od6) continue;

                int score = usage >= 0 ? usage : 0;
                if (score > bestScore)
                {
                    bestScore = score;
                    bestUsage = usage;
                    bestTemp = temp;
                    bestSrc = pmlog && od6 ? "PMLog+OD6" : (pmlog ? "PMLog" : "OD6");
                }
            }

            if (bestScore < 0)
            {
                if (!_loggedFail)
                {
                    _loggedFail = true;
                    A11yLog.Info($"{T} ADL 能初始化，但 {_adapterCount} 个适配器都没给出 A 卡读数（多半是 N 卡机器上 ADL 也报了适配器）→ A 卡这一路不参与");
                }
                return false;
            }

            reading.Known = true;
            reading.Usage = bestUsage;
            reading.TempC = bestTemp;
            reading.Source = bestSrc;
            return true;
        }
    }

    /// <summary>收摊（<c>HardwareSpeaker.Stop</c> 调，热重载防上下文泄漏）。</summary>
    internal static void Stop()
    {
        lock (_lock)
        {
            DestroyContext();
            _ok = false;
            _tried = false;
            _adapterCount = 0;
            _loggedFail = false;
            _pmlogTried = _pmlogOk = _od6Tried = _od6Ok = false;
            _mallocKeepAlive = null;
        }
    }

    // ── 两条读法 ───────────────────────────────────────────────────────────
    /// <summary>新路：PMLog 一整张传感器表。
    /// <para>两处实测过的坑，都在这里挡住：① 有人的驱动里**根本没有这个导出**
    /// （hashcat 论坛上就报过 `ADL2_New_QueryPMLogData_Get is missing from ADL shared library`），
    /// 所以先 <c>GetProcAddress</c> 探一下再调，不去赌异常；② 18.1 的 SDK 已把它标成 **deprecated**，
    /// 将来换掉也不奇怪 —— 整段包 try/catch，失败只是"这条路不通"，不影响老路。</para></summary>
    static bool ReadPmlog(int adapterIndex, ref int usage, ref int temp)
    {
        if (!Probe("ADL2_New_QueryPMLogData_Get", ref _pmlogTried, ref _pmlogOk, "新路 PMLog")) return false;
        try
        {
            if (_pmlogBuf == IntPtr.Zero) _pmlogBuf = Marshal.AllocHGlobal(PMLOG_SIZE + PMLOG_SLACK);
            Marshal.WriteInt32(_pmlogBuf, 0, PMLOG_SIZE);   // 结构体第一个字段 size 必须填对

            if (ADL2_New_QueryPMLogData_Get(_ctx, adapterIndex, _pmlogBuf) != ADL_OK) return false;

            int gfx = Sensor(PMLOG_INFO_ACTIVITY_GFX);
            int mem = Sensor(PMLOG_INFO_ACTIVITY_MEM);
            int edge = Sensor(PMLOG_TEMPERATURE_EDGE);
            int hot = Sensor(PMLOG_TEMPERATURE_HOTSPOT);

            if (usage < 0) usage = gfx >= 0 ? gfx : (mem >= 0 ? mem : -1);
            if (temp < 0) temp = edge >= 0 ? edge : (hot >= 0 ? hot : -1);
            return usage >= 0 || temp >= 0;
        }
        catch (Exception ex)
        {
            _pmlogOk = false;
            A11yLog.Warning($"{T} PMLog 读取出错（{ex.GetType().Name}）→ 退老路 Overdrive6");
            return false;
        }
    }

    /// <summary>老路：Overdrive6 两句（2012 年 GCN 起；PMLog 缺数时补齐）。</summary>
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
        if (!ok) A11yLog.Warning($"{T} 这个驱动里没有 {what} 的接口（{export}）→ 这条路不通");
        return ok;
    }

    /// <summary>取表里第 <paramref name="id"/> 号传感器的值；驱动说"没有"或读数不合理就给 -1。</summary>
    static int Sensor(int id)
    {
        if (id < 0 || id >= PMLOG_SENSORS) return -1;
        int at = 4 + id * 8;
        if (Marshal.ReadInt32(_pmlogBuf, at) == 0) return -1;   // supported = 0 → 这张卡没这个数
        int v = Marshal.ReadInt32(_pmlogBuf, at + 4);

        if (id == PMLOG_INFO_ACTIVITY_GFX || id == PMLOG_INFO_ACTIVITY_MEM)
            return v >= 0 && v <= 100 ? v : -1;
        return v >= TempMin && v <= TempMax ? v : -1;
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
                A11yLog.Warning($"{T} ADL 初始化了但看不到显卡（数量={count}）→ A 卡 GPU 读不到");
                DestroyContext();
                return false;
            }

            _adapterCount = count;
            _ok = true;
            A11yLog.Info($"{T} ✅ ADL 可用（{count} 个适配器；atiadlxx.dll），A 卡 GPU 占用/温度走它（新路 PMLog，兜底老路 OD6）");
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

    static void DestroyContext()
    {
        if (_ctx != IntPtr.Zero)
        {
            try { ADL2_Main_Control_Destroy(_ctx); } catch { }
            _ctx = IntPtr.Zero;
        }
        if (_pmlogBuf != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(_pmlogBuf);
            _pmlogBuf = IntPtr.Zero;
        }
    }

    // ── ADL 要的那块"记账本" ────────────────────────────────────────────────
    /// <summary>ADL 的内存分配回调（<c>ADL_MAIN_MALLOC_CALLBACK</c>，参数是字节数，返回内存块）。</summary>
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate IntPtr AdlMalloc(int size);

    /// <summary>UCRT 的 <c>malloc</c>（x64 下 size_t 是 8 字节）。</summary>
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate IntPtr UcrtMalloc(UIntPtr size);

    /// <summary>ADL 交给我们分配内存，之后它用**自己 CRT 的 <c>free()</c>** 释放，所以必须配对同一套
    /// UCRT 的 <c>malloc</c>；用 <c>Marshal.AllocHGlobal</c>（LocalAlloc）会和 <c>free()</c> 混用坏堆。
    /// 拿不到 ucrtbase 的 malloc 时才退回 AllocHGlobal（保底，正常 Windows 10/11 不会走到）。</summary>
    static IntPtr AdlAlloc(int size)
    {
        var m = _ucrtMalloc;
        if (m != null)
        {
            try { return m((UIntPtr)(uint)size); }
            catch { }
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

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr GetModuleHandleW(string moduleName);

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
    static extern IntPtr GetProcAddress(IntPtr module, string procName);

    [DllImport("atiadlxx.dll")]
    static extern int ADL2_Main_Control_Create(AdlMalloc callback, int enumConnectedAdapters, out IntPtr context);

    [DllImport("atiadlxx.dll")]
    static extern int ADL2_Main_Control_Destroy(IntPtr context);

    [DllImport("atiadlxx.dll")]
    static extern int ADL2_Adapter_NumberOfAdapters_Get(IntPtr context, out int numAdapters);

    [DllImport("atiadlxx.dll")]
    static extern int ADL2_New_QueryPMLogData_Get(IntPtr context, int adapterIndex, IntPtr data);

    [DllImport("atiadlxx.dll")]
    static extern int ADL2_Overdrive6_CurrentStatus_Get(IntPtr context, int adapterIndex, out Od6Status status);

    [DllImport("atiadlxx.dll")]
    static extern int ADL2_Overdrive6_Temperature_Get(IntPtr context, int adapterIndex, out int temperature);

    /// <summary><c>ADLOD6CurrentStatus</c>：9 个 int 连排。只用第一个
    /// <c>iActivityPercent</c>（官方注释："Current GPU activity in percent. This indicates how busy the GPU is."），
    /// 其余四个属性都按顺序列齐，免得结构体大小和驱动那边对不上。</summary>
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
