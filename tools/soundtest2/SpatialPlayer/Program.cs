// 真空间音频播放器 v2（ComImport 接口 + Windows Sonic HRTF）
using System.Runtime.InteropServices;
using System.Speech.Synthesis;
using NAudio.Wave;
[DllImport("ole32.dll")]
static extern int CoInitializeEx(IntPtr pvReserved, uint dwCoInit);
[DllImport("ole32.dll")]
static extern int CoCreateInstance(ref Guid rclsid, IntPtr pUnkOuter, uint dwClsContext, ref Guid riid, out IntPtr ppv);

Guid CLSID_MMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
Guid IID_IMMDeviceEnumerator = new("A95664D2-9614-4F35-A746-DE8DB63617E6");
Guid IID_ISpatialAudioClient = new("BBF8E066-AAAA-49BE-9A4D-FD2A858EA27F");
Guid IID_ISpatialAudioObjectRenderStream = new("BAB5F473-B423-477B-85F5-B5A332A04153");
const uint CLSCTX_ALL = 0x17;

// 不手动 CoInitializeEx（避免干扰 NAudio 的 COM 初始化）

int hr = CoCreateInstance(ref CLSID_MMDeviceEnumerator, IntPtr.Zero, CLSCTX_ALL, ref IID_IMMDeviceEnumerator, out IntPtr enPtr);
if (hr < 0) { Console.WriteLine($"CoCreateInstance: 0x{hr:X8}"); return; }
var enumerator = (IMMDeviceEnumerator)Marshal.GetObjectForIUnknown(enPtr);

IMMDevice device = null!;
hr = enumerator.GetDefaultAudioEndpoint(0 /*eRender*/, 1 /*eConsole*/, out device);
if (hr < 0) { Console.WriteLine($"GetDefaultAudioEndpoint: 0x{hr:X8}"); return; }

ISpatialAudioClient spa = null!;
hr = device.Activate(ref IID_ISpatialAudioClient, CLSCTX_ALL, IntPtr.Zero, out IntPtr spaPtr);
if (hr < 0) { Console.WriteLine($"Activate ISpatialAudioClient: 0x{hr:X8}"); return; }
spa = (ISpatialAudioClient)Marshal.GetObjectForIUnknown(spaPtr);
Console.WriteLine($"ISpatialAudioClient OK, MaxDynamicObjectCount={spa.GetMaxDynamicObjectCount()}");

// ── 激活参数：WAVEFORMATEXTENSIBLE float32 mono 48k ───────────
byte[] fmt = new byte[40];
BitConverter.GetBytes(unchecked((short)0xFFFE)).CopyTo(fmt, 0);
BitConverter.GetBytes((short)1).CopyTo(fmt, 2);
BitConverter.GetBytes(48000).CopyTo(fmt, 4);
BitConverter.GetBytes(48000 * 4).CopyTo(fmt, 8);
BitConverter.GetBytes((short)4).CopyTo(fmt, 12);
BitConverter.GetBytes((short)32).CopyTo(fmt, 14);
BitConverter.GetBytes((short)22).CopyTo(fmt, 16);
BitConverter.GetBytes((short)32).CopyTo(fmt, 18);
BitConverter.GetBytes(0x4u).CopyTo(fmt, 20);
new Guid("00000003-0000-0010-8000-00AA00389B71").ToByteArray().CopyTo(fmt, 24);
var fmtGch = GCHandle.Alloc(fmt, GCHandleType.Pinned);

var actParams = new SpatialActivationParams
{
    ObjectFormat = fmtGch.AddrOfPinnedObject(),
    MinDynamicObjectCount = 1,
    MaxDynamicObjectCount = 32,
    Category = 4,
};
var actGch = GCHandle.Alloc(actParams, GCHandleType.Pinned);
var propVar = new PropVariantBlob { vt = 65, cbSize = (uint)Marshal.SizeOf<SpatialActivationParams>(), pBlobData = actGch.AddrOfPinnedObject() };
var propGch = GCHandle.Alloc(propVar, GCHandleType.Pinned);

// 批量尝试参数组合（用 AllocHGlobal 分配，排除 GCHandle 对齐问题）
[DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
static extern IntPtr CreateEvent(IntPtr attrs, bool manualReset, bool initialState, string? name);
IntPtr evt = CreateEvent(IntPtr.Zero, false, false, null);
Console.WriteLine($"EventHandle: 0x{evt.ToInt64():X}");
// (mask, cat, min, max, event)
(int mask, int cat, uint min, uint max, IntPtr ev)[] combos = {
    (0x0, 4, 1, 32, evt),
};
ISpatialAudioObjectRenderStream stream = null!;
int hrAvail = spa.IsSpatialAudioStreamAvailable(ref IID_ISpatialAudioObjectRenderStream, IntPtr.Zero);
Console.WriteLine($"IsSpatialAudioStreamAvailable(RenderStream): 0x{hrAvail:X8}");

IntPtr actMem = Marshal.AllocHGlobal(40);
IntPtr pvMem = Marshal.AllocHGlobal(24);
foreach (var combo in combos)
{
    var z40 = new byte[40]; Marshal.Copy(z40, 0, actMem, 40);
    var z24 = new byte[24]; Marshal.Copy(z24, 0, pvMem, 24);
    Marshal.WriteIntPtr(actMem, 0, fmtGch.AddrOfPinnedObject());
    Marshal.WriteInt32(actMem, 8, combo.mask);
    Marshal.WriteInt32(actMem, 12, (int)combo.min);
    Marshal.WriteInt32(actMem, 16, (int)combo.max);
    Marshal.WriteInt32(actMem, 20, combo.cat);
    Marshal.WriteIntPtr(actMem, 24, combo.ev);
    Marshal.WriteIntPtr(actMem, 32, IntPtr.Zero); // NotifyObject = null
    Marshal.WriteInt16(pvMem, 0, 65);
    Marshal.WriteInt32(pvMem, 8, 40); // cbSize = 40
    Marshal.WriteIntPtr(pvMem, 16, actMem);
    IntPtr strPtr = IntPtr.Zero;
    int hrT = spa.ActivateSpatialAudioStream(pvMem, ref IID_ISpatialAudioObjectRenderStream, out strPtr);
    Console.WriteLine($"ActivateStream(mask=0x{combo.mask:X} cat={combo.cat} min={combo.min} max={combo.max} evt={(combo.ev != IntPtr.Zero)}): 0x{hrT:X8}");
    if (hrT >= 0 && strPtr != IntPtr.Zero)
    {
        stream = (ISpatialAudioObjectRenderStream)Marshal.GetObjectForIUnknown(strPtr);
        break;
    }
}
if (stream == null) { Console.WriteLine("所有组合都失败"); return; }
hr = stream.Start();
Console.WriteLine($"stream.Start: 0x{hr:X8}");
Thread.Sleep(200);

// ── 生成"叮"（float32 mono 48k，0.5s 宽带脉冲）────────────────
const int SR = 48000;
var rnd = new Random(3);
int N = (int)(SR * 0.5);
var pcm = new float[N];
for (int i = 0; i < N; i++)
{
    double t = (double)i / SR;
    double env = Math.Min(t / 0.004, 1.0) * Math.Exp(-t * 5.5);
    pcm[i] = (float)((rnd.NextDouble() * 2 - 1) * env * 0.85);
}

// ── 播放一个方位（x 右+，y 上+，z 后+；前方 = -z）────────────────
void PlayPing(double azimuthDeg, double distMeters, double volume)
{
    double rad = azimuthDeg * Math.PI / 180.0;
    float x = (float)(Math.Sin(rad) * distMeters);
    float z = (float)(-Math.Cos(rad) * distMeters); // 前方 = -z

    hr = stream.BeginUpdatingAudioObjects(out uint available, out uint frameCount);
    if (hr < 0) { Console.WriteLine($"BeginUpdating: 0x{hr:X8}"); return; }

    ISpatialAudioObject obj = null!;
    hr = stream.ActivateSpatialAudioObject(1 /*Dynamic*/, out obj);
    if (hr < 0) { Console.WriteLine($"ActivateObj: 0x{hr:X8}"); return; }

    hr = obj.SetPosition(x, 0f, z);
    hr = obj.SetVolume((float)volume);
    hr = obj.GetBuffer(out IntPtr buf, out uint bufLen);
    if (hr < 0) { Console.WriteLine($"GetBuffer: 0x{hr:X8}"); return; }
    uint maxFrames = bufLen / 4;
    uint frames = (uint)Math.Min(N, maxFrames);
    var copy = new float[frames];
    Array.Copy(pcm, copy, frames);
    Marshal.Copy(copy, 0, buf, copy.Length);
    hr = obj.SetEndOfStream(frames);
    if (hr < 0) Console.WriteLine($"SetEndOfStream: 0x{hr:X8}");
    Marshal.ReleaseComObject(obj);
    hr = stream.EndUpdatingAudioObjects();
    Console.WriteLine($"  播放: 方位={azimuthDeg}° 距离={distMeters} 帧={frames} vol={volume}");
}

// ── 播放 8 方位（真 3D 空间音效）+ 环回录音验证 ────────────────
var cap = new WasapiLoopbackCapture();
var recBuf = new List<float>();
cap.DataAvailable += (s, e) =>
{
    var floats = new float[e.BytesRecorded / 4];
    Buffer.BlockCopy(e.Buffer, 0, floats, 0, e.BytesRecorded);
    recBuf.AddRange(floats);
};
var sw = System.Diagnostics.Stopwatch.StartNew();
cap.StartRecording();
Thread.Sleep(200);

var tts = new SpeechSynthesizer();
try
{
    var zh = tts.GetInstalledVoices().FirstOrDefault(v => v.VoiceInfo?.Culture?.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase) == true);
    if (zh != null) tts.SelectVoice(zh.VoiceInfo!.Name);
}
catch { }

var segs = new (string name, double az, double dist, double vol)[]
{
    ("前方", 0, 6, 0.9),
    ("右前方", 45, 6, 0.9),
    ("右方", 90, 6, 0.9),
    ("右后方", 135, 6, 0.9),
    ("后方", 180, 6, 0.9),
    ("左后方", 225, 6, 0.9),
    ("左方", 270, 6, 0.9),
    ("左前方", 315, 6, 0.9),
    ("近处", 0, 3, 1.0),
    ("远处", 0, 15, 0.3),
};
var segTimes = new double[segs.Length];
for (int i = 0; i < segs.Length; i++)
{
    var s = segs[i];
    Console.WriteLine($"播放 {s.name}...");
    try { tts.Speak(s.name); } catch { }
    Thread.Sleep(600);
    segTimes[i] = sw.Elapsed.TotalSeconds;
    PlayPing(s.az, s.dist, s.vol);
    Thread.Sleep(400);
}
Thread.Sleep(300);
cap.StopRecording();

// 分析：每个方位段的左右声道 RMS + ITD
Console.WriteLine();
Console.WriteLine($"{$"片段",-8} {$"左RMS",8} {$"右RMS",8} {$"右/左",6} {$"ITD(ms)",8}");
for (int si = 0; si < segs.Length; si++)
{
    int searchStart = (int)(segTimes[si] * SR);
    int searchEnd = (int)((segTimes[si] + 0.7) * SR);
    if (searchEnd > recBuf.Count / 2) searchEnd = recBuf.Count / 2;
    int win = (int)(0.05 * SR);
    int bestK = searchStart; double bestE = -1;
    for (int k = searchStart; k + win < searchEnd; k += 220)
    {
        double e = 0;
        for (int j = k; j < k + win; j++)
            e += recBuf[j * 2] * recBuf[j * 2] + recBuf[j * 2 + 1] * recBuf[j * 2 + 1];
        if (e > bestE) { bestE = e; bestK = k; }
    }
    int sIdx = bestK, eIdx = bestK + win;
    double sumL = 0, sumR = 0;
    for (int k = sIdx; k < eIdx; k++)
    {
        sumL += recBuf[k * 2] * recBuf[k * 2];
        sumR += recBuf[k * 2 + 1] * recBuf[k * 2 + 1];
    }
    int n = Math.Max(1, eIdx - sIdx);
    double rmsL = Math.Sqrt(sumL / n), rmsR = Math.Sqrt(sumR / n);
    int bestShift = 0; double bestCorr = -1;
    for (int sh = -60; sh <= 60; sh++)
    {
        double corr = 0, eL = 0, eR = 0;
        for (int k = sIdx; k < eIdx; k++)
        {
            int k2 = k + sh;
            if (k2 < 0 || k2 >= recBuf.Count / 2) continue;
            corr += recBuf[k * 2] * recBuf[k2 * 2 + 1];
            eL += recBuf[k * 2] * recBuf[k * 2];
            eR += recBuf[k2 * 2 + 1] * recBuf[k2 * 2 + 1];
        }
        if (eL > 1e-9 && eR > 1e-9)
        {
            double c = corr / Math.Sqrt(eL * eR);
            if (c > bestCorr) { bestCorr = c; bestShift = sh; }
        }
    }
    Console.WriteLine($"{segs[si].name,-8} {rmsL,8:F4} {rmsR,8:F4} {rmsR / (rmsL + 1e-9),6:F2} {bestShift / (double)SR * 1000.0,8:F2}");
}
Console.WriteLine();
Console.WriteLine("解读：右方 右/左>1.3，左方 <0.7，前后 ITD 有差异 = Sonic HRTF 真实生效。");

Console.WriteLine("播放完毕。");
tts.Dispose();
stream.Stop();
cap.Dispose();

// ── ComImport 接口定义 ─────────────────────────────────────────
[ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDeviceEnumerator
{
    [PreserveSig] int EnumAudioEndpoints(int dataFlow, uint stateMask, out IntPtr collection);
    [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
}

[ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IMMDevice
{
    [PreserveSig] int Activate(ref Guid iid, uint clsCtx, IntPtr activationParams, out IntPtr pv);
    [PreserveSig] int OpenPropertyStore(uint stgmAccess, out IntPtr store);
    [PreserveSig] int GetId(out IntPtr id);
    [PreserveSig] int GetState(out uint state);
}

[ComImport, Guid("BBF8E066-AAAA-49BE-9A4D-FD2A858EA27F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ISpatialAudioClient
{
    void GetStaticObjectPosition(int type, out float x, out float y, out float z);
    int GetNativeStaticObjectTypeMask();
    uint GetMaxDynamicObjectCount();
    [PreserveSig] int GetSupportedAudioObjectFormatEnumerator(out IntPtr enumerator);
    uint GetMaxFrameCount(IntPtr format);
    [PreserveSig] int IsAudioObjectFormatSupported(IntPtr format);
    [PreserveSig] int IsSpatialAudioStreamAvailable(ref Guid streamUuid, IntPtr auxiliaryInfo);
    [PreserveSig] int ActivateSpatialAudioStream(IntPtr activationParams, ref Guid riid, out IntPtr stream);
}

[ComImport, Guid("BAB5F473-B423-477B-85F5-B5A332A04153"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ISpatialAudioObjectRenderStream
{
    uint GetAvailableDynamicObjectCount();
    [PreserveSig] int GetService(ref Guid riid, out IntPtr service);
    [PreserveSig] int Start();
    [PreserveSig] int Stop();
    [PreserveSig] int Reset();
    [PreserveSig] int BeginUpdatingAudioObjects(out uint available, out uint frameCountPerBuffer);
    [PreserveSig] int EndUpdatingAudioObjects();
    [PreserveSig] int ActivateSpatialAudioObject(int type, out ISpatialAudioObject obj);
}

[ComImport, Guid("DDE28967-521B-46E5-8F00-BD6F2BC8AB1D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface ISpatialAudioObject
{
    [PreserveSig] int GetBuffer(out IntPtr buffer, out uint bufferLength);
    [PreserveSig] int SetEndOfStream(uint frameCount);
    [PreserveSig] int IsActive(out int isActive);
    [PreserveSig] int GetAudioObjectType(out int type);
    [PreserveSig] int SetPosition(float x, float y, float z);
    [PreserveSig] int SetVolume(float volume);
}

[StructLayout(LayoutKind.Sequential)]
struct SpatialActivationParams
{
    public IntPtr ObjectFormat;
    public uint StaticObjectTypeMask;
    public uint MinDynamicObjectCount;
    public uint MaxDynamicObjectCount;
    public int Category;
    public IntPtr EventHandle;
    public IntPtr NotifyObject;  // ISpatialAudioObjectRenderStreamNotify*，可 null
}

[StructLayout(LayoutKind.Sequential)]
struct PropVariantBlob
{
    public ushort vt;
    public ushort wReserved1, wReserved2, wReserved3;
    public uint cbSize;
    public IntPtr pBlobData;
}
