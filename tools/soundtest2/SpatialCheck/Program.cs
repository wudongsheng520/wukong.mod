// Windows 空间音频可用性检查 v2：枚举所有渲染设备，逐个测试 ISpatialAudioClient
using System.Runtime.InteropServices;

[DllImport("ole32.dll")]
static extern int CoInitializeEx(IntPtr pvReserved, uint dwCoInit);
[DllImport("ole32.dll")]
static extern int CoCreateInstance(ref Guid rclsid, IntPtr pUnkOuter, uint dwClsContext, ref Guid riid, out IntPtr ppv);

Guid CLSID_MMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
Guid IID_IMMDeviceEnumerator = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
Guid IID_IMMDeviceCollection = new("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E");
Guid IID_IMMDevice = new("D666063F-1587-4E43-81F1-B948E807363F");
Guid IID_ISpatialAudioClient = new("BBF8E066-AAAA-49BE-9A4D-FD2A858EA27F");
const uint CLSCTX_ALL = 0x17;
const int EDataFlow_render = 0;
const uint DEVICE_STATE_ACTIVE = 0x1;

CoInitializeEx(IntPtr.Zero, 0x2);

int hr = CoCreateInstance(ref CLSID_MMDeviceEnumerator, IntPtr.Zero, CLSCTX_ALL, ref IID_IMMDeviceEnumerator, out IntPtr enumerator);
if (hr < 0) { Console.WriteLine($"MMDeviceEnumerator: 0x{hr:X8}"); return; }

IntPtr enVtbl = Marshal.ReadIntPtr(enumerator);
var fnEnum = Marshal.GetDelegateForFunctionPointer<D_Enum>(Marshal.ReadIntPtr(enVtbl, 3 * IntPtr.Size));
IntPtr collection = IntPtr.Zero;
hr = fnEnum(enumerator, EDataFlow_render, DEVICE_STATE_ACTIVE, out collection);
Console.WriteLine($"EnumAudioEndpoints: 0x{hr:X8}");

IntPtr colVtbl = Marshal.ReadIntPtr(collection);
var fnCount = Marshal.GetDelegateForFunctionPointer<D_Count>(Marshal.ReadIntPtr(colVtbl, 3 * IntPtr.Size));
var fnItem = Marshal.GetDelegateForFunctionPointer<D_Item>(Marshal.ReadIntPtr(colVtbl, 4 * IntPtr.Size));
uint count = 0;
fnCount(collection, out count);
Console.WriteLine($"渲染设备数量: {count}\n");

for (uint i = 0; i < count; i++)
{
    IntPtr device = IntPtr.Zero;
    fnItem(collection, i, out device);
    if (device == IntPtr.Zero) { Console.WriteLine($"[{i}] (获取失败)"); continue; }

    // 设备 ID（GUID）
    IntPtr devVtbl = Marshal.ReadIntPtr(device);
    var fnGetId = Marshal.GetDelegateForFunctionPointer<D_GetId>(Marshal.ReadIntPtr(devVtbl, 5 * IntPtr.Size));
    IntPtr idPtr = IntPtr.Zero;
    fnGetId(device, out idPtr);
    string id = Marshal.PtrToStringUni(idPtr) ?? "?";
    string known = id switch
    {
        var s when s.Contains("6EDEC88C-2CE6-4E79-9F5B-3181E34C0B3C") => "（Celest CD20 USB小尾巴）",
        var s when s.Contains("795898B7-1CDE-44BB-B3E2-39716419D95F") => "（Realtek 板载声卡）",
        var s when s.Contains("4840BF8F-5B77-4913-AEB7-4B3BD1AA822A") => "（G27H2 显示器 HDMI）",
        _ => "",
    };

    var fnActivate = Marshal.GetDelegateForFunctionPointer<D_Activate>(Marshal.ReadIntPtr(devVtbl, 3 * IntPtr.Size));
    IntPtr spatial = IntPtr.Zero;
    int hrS = fnActivate(device, ref IID_ISpatialAudioClient, CLSCTX_ALL, IntPtr.Zero, out spatial);
    if (hrS >= 0 && spatial != IntPtr.Zero)
    {
        IntPtr spVtbl = Marshal.ReadIntPtr(spatial);
        var fnMaxObj = Marshal.GetDelegateForFunctionPointer<D_MaxObj>(Marshal.ReadIntPtr(spVtbl, 5 * IntPtr.Size));
        uint maxObj = 0;
        int hrM = fnMaxObj(spatial, out maxObj);
        Console.WriteLine($"[{i}] {known} {id} → {(maxObj > 0 ? $"✅ 空间音频可用！动态对象数={maxObj}" : "⚠️ Sonic 未启用（0）")}");
    }
    else
    {
        Console.WriteLine($"[{i}] {known} {id} → ❌ 无空间音频接口 (0x{hrS:X8})");
    }
}

// 默认输出设备
IntPtr defDev = IntPtr.Zero;
var fnGetEndpoint = Marshal.GetDelegateForFunctionPointer<D_GetEndpoint>(Marshal.ReadIntPtr(enVtbl, 4 * IntPtr.Size));
int hrD = fnGetEndpoint(enumerator, 0 /*eRender*/, 1 /*eConsole*/, out defDev);
if (hrD >= 0 && defDev != IntPtr.Zero)
{
    IntPtr dvVtbl = Marshal.ReadIntPtr(defDev);
    var fnGetId2 = Marshal.GetDelegateForFunctionPointer<D_GetId>(Marshal.ReadIntPtr(dvVtbl, 5 * IntPtr.Size));
    IntPtr idPtr2 = IntPtr.Zero;
    fnGetId2(defDev, out idPtr2);
    Console.WriteLine($"\n默认输出设备: {Marshal.PtrToStringUni(idPtr2)}");
}

Console.WriteLine();
Console.WriteLine("提示：Windows Sonic for Headphones 只对【耳机】设备提供 HRTF 空间音效；");
Console.WriteLine("被识别为【扬声器】的 USB 设备可能没有空间音频接口。");

[UnmanagedFunctionPointer(CallingConvention.StdCall)]
delegate int D_Enum(IntPtr self, int dataFlow, uint stateMask, out IntPtr collection);
[UnmanagedFunctionPointer(CallingConvention.StdCall)]
delegate int D_Count(IntPtr self, out uint count);
[UnmanagedFunctionPointer(CallingConvention.StdCall)]
delegate int D_Item(IntPtr self, uint index, out IntPtr device);
[UnmanagedFunctionPointer(CallingConvention.StdCall)]
delegate int D_Activate(IntPtr self, ref Guid iid, uint clsCtx, IntPtr activationParams, out IntPtr pv);
[UnmanagedFunctionPointer(CallingConvention.StdCall)]
delegate int D_MaxObj(IntPtr self, out uint maxDynamic);
[UnmanagedFunctionPointer(CallingConvention.StdCall)]
delegate int D_GetId(IntPtr self, out IntPtr id);
[UnmanagedFunctionPointer(CallingConvention.StdCall)]
delegate int D_GetEndpoint(IntPtr self, int dataFlow, int role, out IntPtr device);
