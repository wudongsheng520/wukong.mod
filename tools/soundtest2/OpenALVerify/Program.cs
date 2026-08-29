// OpenAL HRTF 输出客观验证 v2
// 两轮对比：默认 HRTF vs Built-In HRTF，强制源空间化，
// 环回录音分析左右声道 RMS 差 + ITD。定位"HRTF 激活但输出无方位"的根因。
using System.Runtime.InteropServices;
using NAudio.Wave;

[DllImport("OpenAL32.dll")]
static extern void alGenBuffers(int n, int[] buffers);
[DllImport("OpenAL32.dll")]
static extern void alBufferData(int buffer, int format, IntPtr data, int size, int freq);
[DllImport("OpenAL32.dll")]
static extern void alGenSources(int n, int[] sources);
[DllImport("OpenAL32.dll")]
static extern void alSource3f(int sid, int param, float v1, float v2, float v3);
[DllImport("OpenAL32.dll")]
static extern void alSourcef(int sid, int param, float value);
[DllImport("OpenAL32.dll")]
static extern void alSourcei(int sid, int param, int value);
[DllImport("OpenAL32.dll")]
static extern void alSourcePlay(int sid);
[DllImport("OpenAL32.dll")]
static extern void alSourceStop(int sid);
[DllImport("OpenAL32.dll")]
static extern void alDeleteSources(int n, int[] sources);
[DllImport("OpenAL32.dll")]
static extern void alDeleteBuffers(int n, int[] buffers);
[DllImport("OpenAL32.dll", CharSet = CharSet.Ansi)]
static extern IntPtr alcOpenDevice(string? devicename);
[DllImport("OpenAL32.dll")]
static extern int alcCloseDevice(IntPtr device);
[DllImport("OpenAL32.dll")]
static extern IntPtr alcCreateContext(IntPtr device, [In] int[]? attrlist);
[DllImport("OpenAL32.dll")]
static extern int alcMakeContextCurrent(IntPtr ctx);
[DllImport("OpenAL32.dll")]
static extern void alcDestroyContext(IntPtr ctx);
[DllImport("OpenAL32.dll", CharSet = CharSet.Ansi)]
static extern IntPtr alcGetString(IntPtr device, int param);
[DllImport("OpenAL32.dll", CharSet = CharSet.Ansi)]
static extern IntPtr alcGetProcAddress(IntPtr device, string funcName);
[DllImport("OpenAL32.dll")]
static extern void alcGetIntegerv(IntPtr device, int param, int size, [Out] int[] values);

const int AL_FORMAT_MONO16 = 0x1101;
const int AL_BUFFER = 0x1009;
const int AL_POSITION = 0x1204;
const int AL_REFERENCE_DISTANCE = 0x1020;
const int AL_MAX_DISTANCE = 0x1023;
const int AL_ROLLOFF_FACTOR = 0x1021;
const int AL_LOOPING = 0x1007;
const int AL_SOURCE_SPATIALIZE_SOFT = 0x1214;
const int AL_TRUE = 1;
const int ALC_DEVICE_SPECIFIER = 0x1005;
const int ALC_HRTF_SOFT = 0x1992;
const int ALC_HRTF_STATUS_SOFT = 0x1993;
const int ALC_HRTF_SPECIFIER_SOFT = 0x1994;
const int ALC_HRTF_ID_SOFT = 0x1996;
const int ALC_TRUE = 1;

const int SR = 44100;

// ── 生成音色 ────────────────────────────────────────────────────
byte[] MakePulse(double dur, double decay)
{
    var rnd = new Random(42);
    int n = (int)(SR * dur);
    var w = new byte[n * 2];
    for (int i = 0; i < n; i++)
    {
        double t = (double)i / SR;
        double env = Math.Min(t / 0.004, 1.0) * Math.Exp(-t * decay);
        short v = (short)((rnd.NextDouble() * 2 - 1) * env * 0.9 * short.MaxValue);
        w[i * 2] = (byte)(v & 0xFF); w[i * 2 + 1] = (byte)((v >> 8) & 0xFF);
    }
    return w;
}
byte[] MakeTone(double freq, double dur, double decay)
{
    int n = (int)(SR * dur);
    var w = new byte[n * 2];
    for (int i = 0; i < n; i++)
    {
        double t = (double)i / SR;
        double env = Math.Min(t / 0.008, 1.0) * Math.Exp(-t * decay);
        short v = (short)(Math.Sin(2 * Math.PI * freq * t) * env * 0.9 * short.MaxValue);
        w[i * 2] = (byte)(v & 0xFF); w[i * 2 + 1] = (byte)((v >> 8) & 0xFF);
    }
    return w;
}

var device = alcOpenDevice(null);
if (device == IntPtr.Zero) { Console.WriteLine("打开设备失败"); return; }
Console.WriteLine($"设备: {Marshal.PtrToStringAnsi(alcGetString(device, ALC_DEVICE_SPECIFIER))}");

var pPause = alcGetProcAddress(device, "alcDevicePauseSOFT");
var pReset = alcGetProcAddress(device, "alcResetDeviceSOFT");
var pResume = alcGetProcAddress(device, "alcDeviceResumeSOFT");
var pGetStringi = alcGetProcAddress(device, "alcGetStringiSOFT");
var pause = Marshal.GetDelegateForFunctionPointer<F2>(pPause);
var reset = Marshal.GetDelegateForFunctionPointer<F1>(pReset);
var resume = Marshal.GetDelegateForFunctionPointer<F2>(pResume);
var getStringi = Marshal.GetDelegateForFunctionPointer<F3>(pGetStringi);

// 枚举 HRTF profile，找 Built-In 的 index
var profileNames = new List<string>();
for (int i = 0; i < 8; i++)
{
    var p = getStringi(device, ALC_HRTF_SPECIFIER_SOFT, i);
    if (p == IntPtr.Zero) break;
    profileNames.Add(Marshal.PtrToStringAnsi(p) ?? "");
}
Console.WriteLine($"HRTF profiles: {string.Join(" | ", profileNames)}");
int builtInIdx = profileNames.FindIndex(n => n.Contains("Built-In"));
Console.WriteLine($"Built-In HRTF index: {builtInIdx}");

// ── 一轮测试：reset 设备（指定 HRTF）→ context → 播放 → 录音 → 分析 ──
void RunRound(string label, int[] attrs)
{
    pause(device);
    reset(device, attrs);
    resume(device);
    var ctx = alcCreateContext(device, attrs);
    alcMakeContextCurrent(ctx);
    var hv = new int[1];
    alcGetIntegerv(device, ALC_HRTF_SOFT, 1, hv);
    Console.WriteLine($"\n=== {label} === HRTF 激活: {hv[0]}");

    var pulseBuf = MakePulse(0.35, 6.0);
    var buffers = new int[1];
    var sources = new int[1];
    alGenBuffers(1, buffers);
    alGenSources(1, sources);
    var h = GCHandle.Alloc(pulseBuf, GCHandleType.Pinned);
    alBufferData(buffers[0], AL_FORMAT_MONO16, h.AddrOfPinnedObject(), pulseBuf.Length, SR);
    h.Free();
    alSourcei(sources[0], AL_BUFFER, buffers[0]);
    alSourcei(sources[0], AL_LOOPING, 0);
    alSourcef(sources[0], AL_REFERENCE_DISTANCE, 3f);
    alSourcef(sources[0], AL_MAX_DISTANCE, 15f);
    alSourcef(sources[0], AL_ROLLOFF_FACTOR, 1f);
    alSourcei(sources[0], AL_SOURCE_SPATIALIZE_SOFT, AL_TRUE); // 强制空间化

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

    var segs = new (string name, float az)[]
    {
        ("右", 90f), ("左", 270f), ("前", 0f), ("后", 180f), ("右前", 45f), ("左后", 225f),
    };
    var segTimes = new double[segs.Length];
    for (int i = 0; i < segs.Length; i++)
    {
        segTimes[i] = sw.Elapsed.TotalSeconds;
        double rad = segs[i].az * Math.PI / 180.0;
        alSourceStop(sources[0]);
        alSource3f(sources[0], AL_POSITION, (float)(Math.Sin(rad) * 6f), 0f, (float)(-Math.Cos(rad) * 6f));
        alSourcePlay(sources[0]);
        Thread.Sleep(700);
    }
    Thread.Sleep(400);
    cap.StopRecording();

    Console.WriteLine($"{$"方位",-6} {$"左RMS",8} {$"右RMS",8} {$"右/左",6} {$"ITD(ms)",8}");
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
        Console.WriteLine($"{segs[si].name,-6} {rmsL,8:F4} {rmsR,8:F4} {rmsR / (rmsL + 1e-9),6:F2} {bestShift / (double)SR * 1000.0,8:F2}");
    }

    alDeleteSources(1, sources);
    alDeleteBuffers(1, buffers);
    alcMakeContextCurrent(IntPtr.Zero);
    alcDestroyContext(ctx);
    cap.Dispose();
}

RunRound("默认 HRTF", new[] { ALC_HRTF_SOFT, ALC_TRUE, 0 });
if (builtInIdx >= 0)
    RunRound("Built-In HRTF", new[] { ALC_HRTF_SOFT, ALC_TRUE, ALC_HRTF_ID_SOFT, builtInIdx, 0 });

Console.WriteLine("\n解读：右/左>1.3=右响；<0.7=左响；ITD 正=右耳先到(右方)，负=左耳先到(左方)。");
alcCloseDevice(device);

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
delegate int F1(IntPtr device, int[] attrs);
[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
delegate int F2(IntPtr device);
[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
delegate IntPtr F3(IntPtr device, int pname, int index);
