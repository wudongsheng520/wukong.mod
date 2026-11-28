using System.Runtime.InteropServices;
using WkAccess.A11y;

namespace WkAccess.BM.UI;

/// <summary>
/// AMD 显卡读数（2026-11-29）：走 AMD 驱动自带的 ADL（<c>System32\atiadlxx.dll</c>，随 Adrenalin 安装）——
/// 和 N 卡的 <c>nvml.dll</c> 一个性质：驱动自带、用户态、不要管理员、不装驱动、不随 mod 分发
/// （这个 dll 也**不能**打进包：私有组件、版本跟驱动走，错版本会崩且涉及版权）。
///
/// <para><b>只走一条路：老问法 Overdrive6</b>（用户 2026-11-29 拍板「不用新问法了，全部先只用老问法吧，
/// 到时候有玩家反馈再说」）：<c>ADL2_Overdrive6_CurrentStatus_Get</c> 拿 <c>iActivityPercent</c>（占用 %），
/// <c>ADL2_Overdrive6_Temperature_Get</c> 拿温度（°C）。2012 年 GCN 那代就有；
/// 它是**超频模块**的附带功能，某些卡/驱动会回「不支持」——那就念「读不到」，等玩家反馈再补新问法。</para>
///
/// <para><b>不轮询</b>：只有按 <c>Shift+F1</c> 才读一次；ADL 连接首次按键时建一次，<c>DeInit</c> 里销毁。</para>
///
/// <para><b>没有 A 卡机器可验（截至 2026-11-29）</b>：所以只用最小的一套接口，顺手绕开两个已知的版本坑：
/// 不调 <c>ADL2_Adapter_AdapterInfo_Get</c>（那个结构的字段顺序在 ADL 各版本间变过，算错就静默失效），
/// 改成**按适配器编号逐个试**，谁答得上来就是谁；不用 <c>ADL2_OverdriveN_Temperature_Get</c>
/// （多一个「温度类型」参数，枚举值各版本不一）。</para>
/// </summary>
internal static class AmdGpu
{
    const string T = "[硬件]";

    /// <summary>ADL 返回码：0 = OK，其余一律当"没读到"。</summary>
    const int ADL_OK = 0;

    /// <summary>温度合理区间：超出当"读不到"（和 CPU 温度那条同一个口径，别念假数）。</summary>
    const int TempMin = 20, TempMax = 110;

    // ── 状态 ────────────────────────────────────────────────────────────────
    static readonly object _lock = new();
    static bool _tried, _ok;
    static IntPtr _ctx = IntPtr.Zero;
    static int _adapterCount;
    static bool _loggedFail;

    /// <summary>回调委托挂在静态字段里，否则被 GC 收走就是野函数指针。</summary>
    static AdlMalloc? _mallocKeepAlive;
    static UcrtMalloc? _ucrtMalloc;

    /// <summary>一次读数：<c>Known</c> = 认出这张 A 卡（哪怕某个数没读到）；数值 -1 = 读不到。</summary>
    internal struct Reading
    {
        public bool Known;
        public int Usage;
        public int TempC;
    }

    // ── 对外 ───────────────────────────────────────────────────────────────
    /// <summary>读一次 A 卡占用/温度。<c>false</c> = 这台机器上没有可用的 A 卡读数。</summary>
    internal static bool TryRead(out Reading reading)
    {
        reading = default;
        reading.Usage = -1;
        reading.TempC = -1;

        lock (_lock)
        {
            if (!EnsureAdl()) return false;
            try
            {
                // 按编号逐个试（见文件头）；谁最忙就是游戏在用的那张
                int bestUsage = -1, bestTemp = -1, bestScore = -1;
                for (int i = 0; i < _adapterCount; i++)
                {
                    int usage = -1, temp = -1;
                    if (!ReadOd6(i, ref usage, ref temp)) continue;

                    int score = usage >= 0 ? usage : 0;
                    if (score > bestScore) { bestScore = score; bestUsage = usage; bestTemp = temp; }
                }

                if (bestScore < 0)
                {
                    if (!_loggedFail)
                    {
                        _loggedFail = true;
                        A11yLog.Info($"{T} ADL 起来了，但 {_adapterCount} 个适配器都没给出 A 卡读数 → A 卡这一路不参与");
                    }
                    return false;
                }

                reading.Known = true;
                reading.Usage = bestUsage;
                reading.TempC = bestTemp;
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
            if (_ctx != IntPtr.Zero)
            {
                try { ADL2_Main_Control_Destroy(_ctx); } catch { }
                _ctx = IntPtr.Zero;
            }
            _ok = false;
            _tried = false;
            _adapterCount = 0;
            _loggedFail = false;
            _mallocKeepAlive = null;
        }
    }

    // ── 老问法：Overdrive6 两句 ─────────────────────────────────────────────
    static bool ReadOd6(int adapterIndex, ref int usage, ref int temp)
    {
        bool any = false;
        if (ADL2_Overdrive6_CurrentStatus_Get(_ctx, adapterIndex, out Od6Status st) == ADL_OK
            && st.ActivityPercent >= 0 && st.ActivityPercent <= 100)
        {
            usage = st.ActivityPercent;
            any = true;
        }
        if (ADL2_Overdrive6_Temperature_Get(_ctx, adapterIndex, out int t) == ADL_OK
            && t >= TempMin && t <= TempMax)
        {
            temp = t;
            any = true;
        }
        return any;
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
            A11yLog.Info($"{T} ✅ ADL 可用（{count} 个适配器；atiadlxx.dll），A 卡 GPU 占用/温度走老问法 Overdrive6");
            return true;
        }
        catch (DllNotFoundException)
        {
            A11yLog.Info($"{T} 找不到 atiadlxx.dll（不是 A 卡 / 没装 AMD 驱动）→ A 卡这一路不参与");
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
    /// <c>malloc</c>；用 <c>Marshal.AllocHGlobal</c>（LocalAlloc）会和 <c>free()</c> 混用坏堆。</summary>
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

    [DllImport("kernel32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
    static extern IntPtr GetProcAddress(IntPtr module, string procName);

    [DllImport("atiadlxx.dll")]
    static extern int ADL2_Main_Control_Create(AdlMalloc callback, int enumConnectedAdapters, out IntPtr context);

    [DllImport("atiadlxx.dll")]
    static extern int ADL2_Main_Control_Destroy(IntPtr context);

    [DllImport("atiadlxx.dll")]
    static extern int ADL2_Adapter_NumberOfAdapters_Get(IntPtr context, out int numAdapters);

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
