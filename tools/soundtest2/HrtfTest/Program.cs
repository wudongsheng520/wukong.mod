// 自研 HRTF 卷积引擎 + 方位演示
// 使用 MIT KEMAR 真实测量数据（左右耳脉冲响应），完全独立于系统空间音效
using System.Speech.Synthesis;
using NAudio.Wave;

const string DATA_DIR = @"E:\kaifa\BlackMyth-A11y\tools\soundtest2\thirdparty\MITfull\elev0";
const int SR = 44100;

// 8 方位（az 度 → MIT 文件名编号）
int[] AZIMUTHS = { 0, 45, 90, 135, 180, 225, 270, 315 };

// ── 加载 HRIR ──────────────────────────────────────────────────
// hrirs[azIdx][ear(0=左,1=右)][sample]
float[][][] LoadHrirs()
{
    var result = new float[8][][];
    for (int i = 0; i < 8; i++)
    {
        int az = AZIMUTHS[i];
        string num = az.ToString("D3");
        result[i] = new float[2][];
        result[i][0] = ReadMonoWav(Path.Combine(DATA_DIR, $"L0e{num}a.wav"));
        result[i][1] = ReadMonoWav(Path.Combine(DATA_DIR, $"R0e{num}a.wav"));
    }
    return result;
}

float[] ReadMonoWav(string path)
{
    using var reader = new WaveFileReader(path);
    var buf = new byte[reader.Length];
    _ = reader.Read(buf, 0, buf.Length);
    var samples = new float[buf.Length / 2];
    for (int i = 0; i < samples.Length; i++)
        samples[i] = BitConverter.ToInt16(buf, i * 2) / 32768f;
    return samples;
}

// ── 卷积 ───────────────────────────────────────────────────────
float[] Convolve(float[] x, float[] h)
{
    int n = x.Length + h.Length - 1;
    var y = new float[n];
    for (int i = 0; i < x.Length; i++)
    {
        if (x[i] == 0f) continue;
        for (int j = 0; j < h.Length; j++)
            y[i + j] += x[i] * h[j];
    }
    return y;
}

// ── 渲染：方位角 → 立体声"叮" ────────────────────────────────
// 距离 → 音量衰减 + 高频衰减（远=闷）
float[] RenderPing(float[][][] hrirs, double azDeg, double distMeters, float[] ping)
{
    // 最近邻方位
    int bestIdx = 0; double bestDiff = double.MaxValue;
    for (int i = 0; i < 8; i++)
    {
        double diff = Math.Abs(((AZIMUTHS[i] - azDeg + 540) % 360) - 180);
        if (diff < bestDiff) { bestDiff = diff; bestIdx = i; }
    }

    var left = Convolve(ping, hrirs[bestIdx][0]);
    var right = Convolve(ping, hrirs[bestIdx][1]);

    // 距离衰减
    double gain = Math.Clamp(1.0 - (distMeters - 3.0) * 0.06, 0.15, 1.0);
    double lp = Math.Clamp((distMeters - 8.0) * 0.03, 0.0, 0.55); // 远处低频衰减
    int len = Math.Max(left.Length, right.Length);
    var stereo = new float[len * 2];
    float prevL = 0, prevR = 0;
    for (int i = 0; i < len; i++)
    {
        float l = (i < left.Length ? left[i] : 0f) * (float)gain;
        float r = (i < right.Length ? right[i] : 0f) * (float)gain;
        if (lp > 0)
        {
            l = (float)(prevL + lp * (l - prevL));
            r = (float)(prevR + lp * (r - prevR));
            prevL = l; prevR = r;
        }
        stereo[i * 2] = l;
        stereo[i * 2 + 1] = r;
    }
    return stereo;
}

// ── 生成"叮"（880Hz 基频+谐波，钟声音色，HRTF 频谱线索保留）────
float[] MakePing(double dur = 0.5)
{
    double[] freqs = { 880, 1760, 2640, 3520 };
    double[] amps = { 1.0, 0.5, 0.3, 0.2 };
    int n = (int)(SR * dur);
    var ping = new float[n];
    for (int i = 0; i < n; i++)
    {
        double t = (double)i / SR;
        double env = Math.Min(t / 0.003, 1.0) * Math.Exp(-t * 9.0);
        double s = 0;
        for (int k = 0; k < freqs.Length; k++)
            s += Math.Sin(2 * Math.PI * freqs[k] * t) * amps[k];
        ping[i] = (float)(s * env * 0.5);
    }
    return ping;
}

// ── 主流程 ────────────────────────────────────────────────────
Console.WriteLine("加载 MIT KEMAR HRIR 数据...");
var hrirs = LoadHrirs();
Console.WriteLine("加载完成。" + string.Join(", ", hrirs.Select(h => $"{h[0].Length}点")));

var ping = MakePing();
var tts = new SpeechSynthesizer();
try
{
    var zh = tts.GetInstalledVoices().FirstOrDefault(v => v.VoiceInfo?.Culture?.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase) == true);
    if (zh != null) tts.SelectVoice(zh.VoiceInfo!.Name);
}
catch { }

void Say(string text)
{
    Console.WriteLine(text);
    try { tts.Speak(text); } catch { }
}

var player = new WaveOutEvent();
void PlayStereo(float[] stereo)
{
    var bytes = new byte[stereo.Length * 4];
    Buffer.BlockCopy(stereo, 0, bytes, 0, bytes.Length);
    var stream = new RawSourceWaveStream(new MemoryStream(bytes), WaveFormat.CreateIeeeFloatWaveFormat(SR, 2));
    player.Stop();
    player.Init(stream);
    player.Play();
    Thread.Sleep((int)(stereo.Length / 2f / SR * 1000) + 150);
}

Say("空间音效演示开始。每个方位响两下。");
Thread.Sleep(1200);

var segs = new (string name, double az)[]
{
    ("前方", 0), ("前方", 0),
    ("右前方", 45), ("右前方", 45),
    ("右方", 90), ("右方", 90),
    ("右后方", 135), ("右后方", 135),
    ("后方", 180), ("后方", 180),
    ("左后方", 225), ("左后方", 225),
    ("左方", 270), ("左方", 270),
    ("左前方", 315), ("左前方", 315),
    ("近处", 0), ("远处", 0),
};
foreach (var s in segs)
{
    var stereo = RenderPing(hrirs, s.az, s.name == "近处" ? 3 : s.name == "远处" ? 15 : 6, ping);
    // 验证：左右声道 RMS 比（右方应 >1.3，左方应 <0.7）
    double sumL = 0, sumR = 0;
    for (int i = 0; i < stereo.Length / 2; i++)
    {
        sumL += stereo[i * 2] * stereo[i * 2];
        sumR += stereo[i * 2 + 1] * stereo[i * 2 + 1];
    }
    int n = stereo.Length / 2;
    double rmsL = Math.Sqrt(sumL / n), rmsR = Math.Sqrt(sumR / n);
    // ITD：右声道相对左声道的时延（互相关峰值，±60 样本）
    int bestShift = 0; double bestCorr = -1;
    for (int sh = -60; sh <= 60; sh++)
    {
        double corr = 0, eL = 0, eR = 0;
        for (int k = 2000; k < n - 2000; k++)
        {
            int k2 = k + sh;
            if (k2 < 0 || k2 >= n) continue;
            corr += stereo[k * 2] * stereo[k2 * 2 + 1];
            eL += stereo[k * 2] * stereo[k * 2];
            eR += stereo[k2 * 2 + 1] * stereo[k2 * 2 + 1];
        }
        if (eL > 1e-9 && eR > 1e-9)
        {
            double c = corr / Math.Sqrt(eL * eR);
            if (c > bestCorr) { bestCorr = c; bestShift = sh; }
        }
    }
    double itdMs = bestShift / (double)SR * 1000.0;
    Console.WriteLine($"[验证] {s.name}: 左={rmsL:F4} 右={rmsR:F4} 右/左={rmsR / (rmsL + 1e-9):F2} ITD={itdMs:F2}ms (右耳先到为负)");
    Say(s.name);
    Thread.Sleep(600);
    PlayStereo(stereo);
    Thread.Sleep(300);
}

Say("演示完毕。");
tts.Dispose();
player.Dispose();
