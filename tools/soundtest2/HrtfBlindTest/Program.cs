// HRTF 卷积盲测工具（MIT KEMAR 真实测量数据，完全独立方案）
// 交互：手柄左摇杆 8 方向答方位 / A=近 B=远 / RB=重听 / LB=跳过 / Start=退出
//       键盘备用：小键盘 8前 9右前 6右 3右后 2后 1左后 4左 7左前；1近 2远；5或R重听
using System.Runtime.InteropServices;
using System.Speech.Synthesis;
using System.Text;
using NAudio.Wave;

Console.OutputEncoding = Encoding.UTF8;

// ── XInput ─────────────────────────────────────────────────────
[DllImport("xinput1_4.dll")]
static extern int XInputGetState(int dwUserIndex, out XINPUT_STATE pState);
const ushort BTN_A = 0x1000, BTN_B = 0x2000, BTN_LB = 0x0100, BTN_RB = 0x0200, BTN_START = 0x0010;
const int DEADZONE = 6000;

// ── 常量 ───────────────────────────────────────────────────────
const int SR = 44100;
const string DATA_DIR = @"E:\kaifa\BlackMyth-A11y\tools\soundtest2\thirdparty\MITfull\elev0";
// 水平面 72 方位（每 5° 一个），任意角度最近邻（误差 ≤2.5°）
int[] AZIMUTHS = Enumerable.Range(0, 72).Select(i => i * 5).ToArray();

// 8 方位定义（键位 = 小键盘隐喻，用于作答）
var dirs = new (char Key, string Name, double Az)[]
{
    ('8', "前方", 0),
    ('9', "右前方", 45),
    ('6', "右方", 90),
    ('3', "右后方", 135),
    ('2', "后方", 180),
    ('1', "左后方", 225),
    ('4', "左方", 270),
    ('7', "左前方", 315),
};
var dists = new (char Key, string Name, double Meters)[]
{
    ('1', "近", 3),
    ('2', "远", 12),
};

// ── HRIR 加载与卷积引擎 ────────────────────────────────────────
float[][][] hrirs = LoadHrirs();
float[] ping = MakePing();

float[][][] LoadHrirs()
{
    var result = new float[72][][];
    for (int i = 0; i < 72; i++)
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

float[] RenderPing(double azDeg, double distMeters)
{
    // 任意角度 → 最近 5° 方位（误差 ≤2.5°，基本连续）
    int azRound = (int)Math.Round(azDeg / 5.0) * 5;
    azRound = ((azRound % 360) + 360) % 360;
    int bestIdx = azRound / 5;
    var left = Convolve(ping, hrirs[bestIdx][0]);
    var right = Convolve(ping, hrirs[bestIdx][1]);
    double gain = Math.Clamp(1.0 - (distMeters - 3.0) * 0.06, 0.15, 1.0);
    double lp = Math.Clamp((distMeters - 8.0) * 0.03, 0.0, 0.55);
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

// ── 播放 ───────────────────────────────────────────────────────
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

// ── TTS ────────────────────────────────────────────────────────
var tts = new SpeechSynthesizer();
try
{
    var zh = tts.GetInstalledVoices().FirstOrDefault(v => v.VoiceInfo?.Culture?.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase) == true);
    if (zh != null) tts.SelectVoice(zh.VoiceInfo!.Name);
}
catch { }
void Speak(string text)
{
    Console.WriteLine(text);
    try { tts.SpeakAsyncCancelAll(); tts.SpeakAsync(text); } catch { }
}

// ── 按键匹配 ───────────────────────────────────────────────────
bool IsKey(char c, ConsoleKeyInfo k)
{
    if (char.ToUpperInvariant(k.KeyChar) == char.ToUpperInvariant(c)) return true;
    return c switch
    {
        '1' => k.Key == ConsoleKey.NumPad1 || k.Key == ConsoleKey.D1,
        '2' => k.Key == ConsoleKey.NumPad2 || k.Key == ConsoleKey.D2,
        '3' => k.Key == ConsoleKey.NumPad3 || k.Key == ConsoleKey.D3,
        '4' => k.Key == ConsoleKey.NumPad4 || k.Key == ConsoleKey.D4,
        '5' => k.Key == ConsoleKey.NumPad5 || k.Key == ConsoleKey.D5,
        '6' => k.Key == ConsoleKey.NumPad6 || k.Key == ConsoleKey.D6,
        '7' => k.Key == ConsoleKey.NumPad7 || k.Key == ConsoleKey.D7,
        '8' => k.Key == ConsoleKey.NumPad8 || k.Key == ConsoleKey.D8,
        '9' => k.Key == ConsoleKey.NumPad9 || k.Key == ConsoleKey.D9,
        _ => false
    };
}

bool PadGetState(out XINPUT_STATE st)
{
    st = default;
    for (int i = 0; i < 4; i++)
        if (XInputGetState(i, out st) == 0) return true;
    return false;
}

char PadToDirKey(double angleDeg)
{
    double az = angleDeg;
    int idx = (int)Math.Round((az + 180.0) / 45.0) % 8;
    if (idx < 0) idx += 8;
    return idx switch
    {
        0 => '6', 1 => '3', 2 => '2', 3 => '1', 4 => '4', 5 => '7', 6 => '8', _ => '9'
    };
}

(char Type, char Val) WaitInput(int kind)
{
    XINPUT_STATE prev = default;
    bool hasPrev = false;
    while (true)
    {
        while (Console.KeyAvailable)
        {
            var k = Console.ReadKey(true);
            if (k.Key == ConsoleKey.Q) return ('Q', '\0');
            if (k.Key == ConsoleKey.R || IsKey('5', k)) return ('R', '\0');
            if (k.Key == ConsoleKey.S) return ('S', '\0');
            if (kind == 0)
            {
                var hit = dirs.FirstOrDefault(d => IsKey(d.Key, k));
                if (hit.Name != null) return ('K', hit.Key);
            }
            else
            {
                var hit = dists.FirstOrDefault(d => IsKey(d.Key, k));
                if (hit.Name != null) return ('K', hit.Key);
            }
        }
        if (PadGetState(out var st))
        {
            bool pressed(ushort btn) => (st.Gamepad.wButtons & btn) != 0 && !(hasPrev && (prev.Gamepad.wButtons & btn) != 0);
            if (pressed(BTN_START)) return ('Q', '\0');
            if (pressed(BTN_RB)) return ('R', '\0');
            if (pressed(BTN_LB)) return ('S', '\0');
            if (kind == 1)
            {
                if (pressed(BTN_A)) return ('D', '1');
                if (pressed(BTN_B)) return ('D', '2');
            }
            double lx = st.Gamepad.sThumbLX, ly = st.Gamepad.sThumbLY;
            double mag = Math.Sqrt(lx * lx + ly * ly);
            if (kind == 0 && mag > DEADZONE)
            {
                double az = Math.Atan2(ly, lx) * 180.0 / Math.PI;
                return ('P', PadToDirKey(az));
            }
            prev = st;
            hasPrev = true;
        }
        Thread.Sleep(16);
    }
}

// ── 主流程 ─────────────────────────────────────────────────────
Speak("HRTF 空间方位盲测开始。戴上耳机，握住手柄。");
Console.WriteLine();
Console.WriteLine("听'叮'声判断方向：左右靠耳间时差+响度，前后靠频谱。");
Console.WriteLine("手柄：左摇杆推方向=答方位，A=近 B=远，RB=重听，LB=跳过，Start=退出");
Console.WriteLine("键盘：小键盘 8前 9右前 6右 3右后 2后 1左后 4左 7左前；1近 2远；5 重听");
Console.WriteLine();

tts?.Speak("下面播放八个方位各一遍作为预习。先听声音，再报名字。");
Thread.Sleep(1200);
foreach (var d in dirs)
{
    PlayStereo(RenderPing(d.Az, 6));
    Thread.Sleep(300);
    Speak(d.Name);
    Thread.Sleep(700);
}
Speak("预习完毕，测试开始。");
Thread.Sleep(800);

const int TOTAL = 20;
var rnd = new Random();
int correctDir = 0, correctDist = 0, answered = 0, skipped = 0;
for (int qi = 1; qi <= TOTAL; qi++)
{
    // 任意连续角度（真实场景：玩家朝向 + 目标方位差）
    double azActual = rnd.NextDouble() * 360.0;
    var dir = dirs.OrderBy(d => Math.Abs(((d.Az - azActual + 540) % 360) - 180)).First();
    var dist = dists[rnd.Next(dists.Length)];
    PlayStereo(RenderPing(azActual, dist.Meters));

    char? dirKey = null, distKey = null;
    while (dirKey == null)
    {
        var (typ, val) = WaitInput(0);
        if (typ == 'Q') { goto done; }
        if (typ == 'R') { PlayStereo(RenderPing(dir.Az, dist.Meters)); continue; }
        if (typ == 'S') { skipped++; goto next; }
        if (typ == 'P' || typ == 'K') dirKey = val;
    }
    while (distKey == null)
    {
        var (typ, val) = WaitInput(1);
        if (typ == 'Q') { goto done; }
        if (typ == 'R') { PlayStereo(RenderPing(dir.Az, dist.Meters)); continue; }
        if (typ == 'D' || typ == 'K') distKey = val;
    }

    answered++;
    bool dirOk = dirKey == dir.Key;
    bool distOk = distKey == dist.Key;
    if (dirOk) correctDir++;
    if (distOk) correctDist++;
    var dName = dirs.First(d => d.Key == dir.Key).Name;
    var sName = dists.First(d => d.Key == dist.Key).Name;
    Speak($"正确方位：{dName}，距离：{sName}。你答得" + (dirOk && distOk ? "完全正确。" : $"：方位{(dirOk ? "正确" : "错误")}，距离{(distOk ? "正确" : "错误")}。"));
    next: ;
}

done:
Console.WriteLine();
Console.WriteLine("══════ 测试结果 ══════");
Console.WriteLine($"完成 {answered} 题（跳过 {skipped} 题）");
double dirRate = answered > 0 ? correctDir * 100.0 / answered : 0;
double distRate = answered > 0 ? correctDist * 100.0 / answered : 0;
Console.WriteLine($"方位正确率: {correctDir}/{answered} = {dirRate:F1}% （随机基准 12.5%）");
Console.WriteLine($"距离正确率: {correctDist}/{answered} = {distRate:F1}% （随机基准 50%）");
try { tts?.Speak($"测试结束。方位正确率 {dirRate:F0}%。距离正确率 {distRate:F0}%。"); } catch { }

tts?.Dispose();
player.Dispose();

[StructLayout(LayoutKind.Sequential)]
struct XINPUT_GAMEPAD
{
    public ushort wButtons;
    public byte bLeftTrigger;
    public byte bRightTrigger;
    public short sThumbLX;
    public short sThumbLY;
    public short sThumbRX;
    public short sThumbRY;
}

[StructLayout(LayoutKind.Sequential)]
struct XINPUT_STATE
{
    public uint dwPacketNumber;
    public XINPUT_GAMEPAD Gamepad;
}
