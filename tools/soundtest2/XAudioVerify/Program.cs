// XAudio2 + X3DAudio 空间音频验证器
// 7.1 声道输出（配合 Windows Sonic 空间音效 = 真 HRTF），
// 环回录音分析左右声道差异，验证"真立体声方位"。
using System.Runtime.InteropServices;
using NAudio.Wave;

[DllImport("xaudio2_9.dll")]
static extern int XAudio2Create(out IntPtr ppXAudio2, uint flags, int processor);
[DllImport("xaudio2_9.dll")]
unsafe static extern void X3DAudioInitialize(uint speakerChannelMask, float speedOfSound, byte* instance);
[DllImport("xaudio2_9.dll")]
static extern void X3DAudioCalculate(byte[] instance, ref X3DListener listener, ref X3DEmitter emitter, uint flags, ref X3DDspSettings dsp);

unsafe
{
    // ── WAVEFORMATEX（mono 16bit 44.1k）──────────────────────
    byte[] fmtBytes = new byte[18];
    BitConverter.GetBytes((short)1).CopyTo(fmtBytes, 0);   // PCM
    BitConverter.GetBytes((short)1).CopyTo(fmtBytes, 2);   // mono
    BitConverter.GetBytes(44100).CopyTo(fmtBytes, 4);
    BitConverter.GetBytes(44100 * 2).CopyTo(fmtBytes, 8);
    BitConverter.GetBytes((short)2).CopyTo(fmtBytes, 12);  // block align
    BitConverter.GetBytes((short)16).CopyTo(fmtBytes, 14);

    // ── 生成宽带脉冲"叮"（mono 16bit）───────────────────────
    const int SR = 44100;
    var rnd = new Random(7);
    int pulseN = (int)(SR * 0.35);
    byte[] pulse = new byte[pulseN * 2];
    for (int i = 0; i < pulseN; i++)
    {
        double t = (double)i / SR;
        double env = Math.Min(t / 0.004, 1.0) * Math.Exp(-t * 6.0);
        short v = (short)((rnd.NextDouble() * 2 - 1) * env * 0.9 * short.MaxValue);
        pulse[i * 2] = (byte)(v & 0xFF); pulse[i * 2 + 1] = (byte)((v >> 8) & 0xFF);
    }

    // ── 初始化 XAudio2 ───────────────────────────────────────
    [DllImport("ole32.dll")]
    static extern int CoInitializeEx(IntPtr pvReserved, uint dwCoInit);
    CoInitializeEx(IntPtr.Zero, 0x2 /*COINIT_MULTITHREADED*/);

    var keepAlive = new List<Delegate>();  // 保持 COM 委托引用防 GC 回收
    int hr = XAudio2Create(out IntPtr xa2, 0, 0);
    Console.WriteLine($"XAudio2Create: 0x{hr:X8} xa2=0x{xa2.ToInt64():X}");
    if (hr < 0) { Console.WriteLine($"XAudio2Create 失败: 0x{hr:X8}"); return; }
    IntPtr vtbl = Marshal.ReadIntPtr(xa2);
    for (int i = 0; i < 16; i++)
        Console.WriteLine($"  vtable[{i}]: 0x{Marshal.ReadIntPtr(vtbl, i * IntPtr.Size).ToInt64():X}");
    var fnInitG = Marshal.GetDelegateForFunctionPointer<Gen5>(Marshal.ReadIntPtr(vtbl, 5 * IntPtr.Size));
    var fnCMV = Marshal.GetDelegateForFunctionPointer<D_CMV>(Marshal.ReadIntPtr(vtbl, 10 * IntPtr.Size));
    var fnCSV = Marshal.GetDelegateForFunctionPointer<D_CSV>(Marshal.ReadIntPtr(vtbl, 8 * IntPtr.Size));
    keepAlive.Add(fnInitG); keepAlive.Add(fnCMV); keepAlive.Add(fnCSV);
    // 验证 vtable[3] = GetDeviceCount
    try
    {
        var fnDevCount = Marshal.GetDelegateForFunctionPointer<Gen1>(Marshal.ReadIntPtr(vtbl, 3 * IntPtr.Size));
        keepAlive.Add(fnDevCount);
        uint devCount = 0;
        int hrDev = fnDevCount(xa2, out devCount);
        Console.WriteLine($"GetDeviceCount: 0x{hrDev:X8} count={devCount}");
    }
    catch (Exception ex) { Console.WriteLine($"GetDeviceCount 异常: {ex.Message}"); }
    // 批量尝试 Initialize 组合
    foreach (uint proc in new uint[] { 1, 2, 0xFFFFFFFF, 0 })
    {
        hr = fnInitG(xa2, 0, proc);
        Console.WriteLine($"Initialize(proc={proc}): 0x{hr:X8}");
        if (hr >= 0) break;
    }
    // 若全部失败：跳过 Initialize 直接 CreateMasteringVoice
    IntPtr master = IntPtr.Zero, src = IntPtr.Zero;
    hr = fnCMV(xa2, out master, 8, 44100, 0, 0, IntPtr.Zero, 0);
    Console.WriteLine($"CreateMasteringVoice(跳过Init): 0x{hr:X8} master=0x{master.ToInt64():X}");
    if (hr < 0 || master == IntPtr.Zero)
    {
        hr = fnCMV(xa2, out master, 2, 44100, 0, 0, IntPtr.Zero, 0);
        Console.WriteLine($"CreateMasteringVoice(2ch): 0x{hr:X8} master=0x{master.ToInt64():X}");
    }
    if (master == IntPtr.Zero) { Console.WriteLine("无法创建 mastering voice"); return; }
    var fmtPin = GCHandle.Alloc(fmtBytes, GCHandleType.Pinned);
    hr = fnCSV(xa2, out src, fmtPin.AddrOfPinnedObject(), 0, 2f, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
    Console.WriteLine($"CreateSourceVoice: 0x{hr:X8} src=0x{src.ToInt64():X}");
    if (hr < 0 || src == IntPtr.Zero) { Console.WriteLine($"CreateSourceVoice 失败: 0x{hr:X8}"); return; }
    IntPtr srcV = Marshal.ReadIntPtr(src);
    var fnStart = Marshal.GetDelegateForFunctionPointer<D_Start>(Marshal.ReadIntPtr(srcV, 22 * IntPtr.Size));
    var fnSubmit = Marshal.GetDelegateForFunctionPointer<D_Start>(Marshal.ReadIntPtr(srcV, 17 * IntPtr.Size));
    var fnSetMatrix = Marshal.GetDelegateForFunctionPointer<D_SetOutputMatrix>(Marshal.ReadIntPtr(srcV, 13 * IntPtr.Size));
    keepAlive.Add(fnStart); keepAlive.Add(fnSubmit); keepAlive.Add(fnSetMatrix);

    // ── X3DAudio ─────────────────────────────────────────────
    var hrtf = new byte[24];
    var hrtfPin = GCHandle.Alloc(hrtf, GCHandleType.Pinned);
    unsafe { X3DAudioInitialize(0xFF /*7.1*/, 343f, (byte*)hrtfPin.AddrOfPinnedObject()); }
    var listener = new X3DListener
    {
        OrientFront = new X3DVECTOR { x = 0, y = 0, z = 1 },
        OrientTop = new X3DVECTOR { x = 0, y = 1, z = 0 },
    };
    var emitter = new X3DEmitter { ChannelCount = 1 };
    var matrix = new float[8];
    var matrixPin = GCHandle.Alloc(matrix, GCHandleType.Pinned);
    var dsp = new X3DDspSettings
    {
        SrcChannelCount = 1,
        DstChannelCount = 8,
        pMatrixCoefficients = matrixPin.AddrOfPinnedObject(),
    };

    void PlayAt(float azDeg)
    {
        double rad = azDeg * Math.PI / 180.0;
        emitter.Position = new X3DVECTOR
        {
            x = (float)(Math.Sin(rad) * 6f),
            y = 0,
            z = (float)(Math.Cos(rad) * 6f), // +Z = 前
        };
        X3DAudioCalculate(hrtf, ref listener, ref emitter, 0x1 /*MATRIX*/, ref dsp);
        unsafe { fixed (float* mp = matrix) fnSetMatrix(src, master, 1, 8, mp); }

        var gch = GCHandle.Alloc(pulse, GCHandleType.Pinned);
        var buf = stackalloc byte[32];
        *(uint*)(buf) = 1;                                    // Flags = END_OF_STREAM
        *(uint*)(buf + 4) = (uint)pulse.Length;               // AudioBytes
        *(IntPtr*)(buf + 8) = gch.AddrOfPinnedObject();       // pAudioData
        fnSubmit(src, (uint)(IntPtr)buf, 0);
        fnStart(src, 0, 0);
        Thread.Sleep(550);
        gch.Free();
    }

    // ── 环回录音 ─────────────────────────────────────────────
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
    Thread.Sleep(250);

    var segs = new (string name, float az)[] { ("右", 90), ("左", 270), ("前", 0), ("后", 180), ("右前", 45), ("左后", 225) };
    var segTimes = new double[segs.Length];
    for (int i = 0; i < segs.Length; i++)
    {
        segTimes[i] = sw.Elapsed.TotalSeconds;
        PlayAt(segs[i].az);
    }
    Thread.Sleep(400);
    cap.StopRecording();

    Console.WriteLine();
    Console.WriteLine($"{$"方位",-6} {$"左RMS",8} {$"右RMS",8} {$"右/左",6} {$"ITD(ms)",8}");
    for (int si = 0; si < segs.Length; si++)
    {
        int searchStart = (int)(segTimes[si] * SR);
        int searchEnd = (int)((segTimes[si] + 0.65) * SR);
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
        Console.WriteLine($"{segs[si].name,-6} {rmsL,8:F4} {rmsR,8:F4} {rmsR / (rmsL + 1e-9),6:F2} {bestShift / (double)SR * 1000.0,8:F2}");
    }
    Console.WriteLine();
    Console.WriteLine("解读：右/左>1.3=右响；<0.7=左响；ITD 正=右耳先到。");
    Console.WriteLine("若右/前/左/后差异明显=系统空间音效(Windows Sonic)在起作用。");
    cap.Dispose();
    fmtPin.Free();
}

// ── 类型声明（必须位于顶级语句之后）──────────────────────────
[StructLayout(LayoutKind.Sequential)]
struct X3DVECTOR { public float x, y, z; }

[StructLayout(LayoutKind.Sequential)]
struct X3DListener
{
    public IntPtr pCone;
    public X3DVECTOR OrientFront, OrientTop, Position, Velocity;
    public float dfltConeOuterAngle, dfltConeOuterVolume;
}

[StructLayout(LayoutKind.Sequential)]
struct X3DEmitter
{
    public IntPtr pCone;
    public X3DVECTOR Position, Velocity;
    public float InnerRadius, InnerRadiusAngle;
    public uint ChannelCount;
    public IntPtr pChannelAzimuths;
    public IntPtr pVolumeCurve, pReverbCurve;
    public float CurveDistanceScaler, DopplerScaler;
    public IntPtr pChannelDelayCurves, pLPFDirectCurve, pLPFReverbCurve, pReverbSendCurve;
}

[StructLayout(LayoutKind.Sequential)]
struct X3DDspSettings
{
    public uint SrcChannelCount, DstChannelCount;
    public IntPtr pMatrixCoefficients;
    public IntPtr pDelayTimes;
    public IntPtr pLPFDirectCoefficients, pLPFReverbCoefficients;
    public float ReverbLevel, DopplerFactor, EmitterToListenerDistance;
    public float EmitterToListenerAngle, EmitterToListenerInnerAngle;
    public int FilterType;
    public float FilterFrequency, FilterOneOverQ;
    public float FilterQ, LPFDirectCoefficient, LPFReverbCoefficient;
}

[UnmanagedFunctionPointer(CallingConvention.StdCall)]
delegate int Gen5(IntPtr self, uint a, uint b);
[UnmanagedFunctionPointer(CallingConvention.StdCall)]
delegate int Gen1(IntPtr self, out uint value);
[UnmanagedFunctionPointer(CallingConvention.StdCall)]
delegate int D_CMV(IntPtr self, out IntPtr voice, uint channels, uint rate, uint flags, uint deviceIndex, IntPtr effectChain, int streamCategory);
[UnmanagedFunctionPointer(CallingConvention.StdCall)]
delegate int D_CSV(IntPtr self, out IntPtr voice, IntPtr fmt, uint flags, float maxFreq, IntPtr cb, IntPtr sends, IntPtr fx);
[UnmanagedFunctionPointer(CallingConvention.StdCall)]
delegate int D_Start(IntPtr self, uint a, uint b);
[UnmanagedFunctionPointer(CallingConvention.StdCall)]
unsafe delegate void D_SetOutputMatrix(IntPtr self, IntPtr dst, uint srcCh, uint dstCh, float* matrix);
