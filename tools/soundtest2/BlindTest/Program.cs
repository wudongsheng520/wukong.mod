// 方位盲测工具 v3（NAudio 自渲染立体声 + 手柄答题）
// 编码：左右 = 声像 pan；前后 = 音高（前高后低）；斜向 = 居中 pan + 中间音高；距离 = 音量+闷
using System.Runtime.InteropServices;
using System.Speech.Synthesis;
using System.Text;
using NAudio.Wave;

Console.OutputEncoding = Encoding.UTF8;

// ── XInput（手柄读取，系统 API）─────────────────────────────────
[DllImport("xinput1_4.dll")]
static extern int XInputGetState(int dwUserIndex, out XINPUT_STATE pState);

const ushort BTN_A = 0x1000, BTN_B = 0x2000, BTN_X = 0x4000, BTN_Y = 0x8000;
const ushort BTN_LB = 0x0100, BTN_RB = 0x0200, BTN_START = 0x0010;
const int DEADZONE = 6000;

const int SR = 44100;
const double DUR = 0.9;
const double DECAY = 4.5;

// ── 方位编码表 ─────────────────────────────────────────────────
// pan: -1 全左 ~ 1 全右；pitch: 频率(Hz) 前高后低；lp: 闷 0~1
var dirs = new (char Key, string Name, double Pan, double Pitch, double Lp)[]
{
    ('8', "前方", 0.0, 1046.5, 0.0),
    ('9', "右前方", 0.707, 932.3, 0.0),
    ('6', "右方", 1.0, 880.0, 0.0),
    ('3', "右后方", 0.707, 784.0, 0.5),
    ('2', "后方", 0.0, 659.3, 0.7),
    ('1', "左后方", -0.707, 784.0, 0.5),
    ('4', "左方", -1.0, 880.0, 0.0),
    ('7', "左前方", -0.707, 932.3, 0.0),
};
var dists = new (char Key, string Name, double Meters, double Vol)[]
{
    ('1', "近", 3f, 1.0),
    ('2', "远", 12f, 0.35),
};

// ── TTS ─────────────────────────────────────────────────────────
SpeechSynthesizer? tts = null;
try
{
    var s = new SpeechSynthesizer();
    var zh = s.GetInstalledVoices().FirstOrDefault(v => v.VoiceInfo?.Culture?.Name.StartsWith("zh", StringComparison.OrdinalIgnoreCase) == true);
    if (zh != null) { s.SelectVoice(zh.VoiceInfo!.Name); tts = s; }
    else { s.Dispose(); Console.WriteLine("[提示] 未找到中文语音，方位名仅在控制台显示（NVDA 会朗读控制台）。"); }
}
catch (Exception ex) { Console.WriteLine($"[提示] TTS 不可用: {ex.Message}"); }
void Speak(string text)
{
    Console.WriteLine(text);
    try { tts?.SpeakAsyncCancelAll(); tts?.SpeakAsync(text); }
    catch { }
}

// ── 音频：WaveOutEvent 播放自合成"叮" ───────────────────────────
var player = new WaveOutEvent();
double lastPan = 0, lastPitch = 880, lastLp = 0, lastVol = 0.5;
bool changed = true;

void PlayAt(double pan, double pitch, double lp, double vol)
{
    var samples = new List<float>();
    int n = (int)(SR * DUR);
    for (int i = 0; i < n; i++)
    {
        double t = (double)i / SR;
        double env = Math.Min(t / 0.008, 1.0) * Math.Exp(-t * DECAY);
        double mono = Math.Sin(2 * Math.PI * pitch * t) * env * 0.9;
        double l = mono * (1.0 - pan) * 0.5;
        double r = mono * (1.0 + pan) * 0.5;
        if (lp > 0) { l *= 1.0 - lp * 0.7; r *= 1.0 - lp * 0.7; }
        l *= vol; r *= vol;
        samples.Add((float)l); samples.Add((float)r);
    }
    var bytes = new byte[samples.Count * 4];
    Buffer.BlockCopy(samples.ToArray(), 0, bytes, 0, bytes.Length);
    var stream = new RawSourceWaveStream(new MemoryStream(bytes), WaveFormat.CreateIeeeFloatWaveFormat(SR, 2));
    player.Stop();
    player.Init(stream);
    player.Play();
}

void WaitPlaying()
{
    Thread.Sleep((int)(DUR * 1000) + 150);
}

// ── 按键匹配（小键盘 + 主键盘数字）──────────────────────────────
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

// ── 手柄读取：左摇杆 8 方向 → 方位键；A/B → 距离；RB=重听 LB=跳过 START=退出 ──
bool PadGetState(out XINPUT_STATE st)
{
    st = default;
    for (int i = 0; i < 4; i++)
    {
        if (XInputGetState(i, out st) == 0) return true;
    }
    return false;
}

// 返回: 0=无输入 1=方位键 2=重听 3=跳过 4=退出；out key 返回方位字符 '8'..'7'
char PadToDirKey(double angleDeg)
{
    // 手柄: +Y=上(前) +X=右。az=0 右, 逆时针为正。az 归一到 [-180,180]
    double az = angleDeg;
    // 8 分桶（每桶 45°，中心偏移 22.5°）
    int idx = (int)Math.Round((az + 180.0) / 45.0) % 8;
    if (idx < 0) idx += 8;
    // idx: 0=右,1=右后,2=后,3=左后,4=左,5=左前,6=前,7=右前
    return idx switch
    {
        0 => '6', 1 => '3', 2 => '2', 3 => '1', 4 => '4', 5 => '7', 6 => '8', _ => '9'
    };
}

// 统一等待输入：手柄优先，键盘备用。kind: 0=方位 1=距离
// 返回: ('K', 字符) 键盘 / ('P', 方位键字符) 手柄方位 / ('D', '1'/'2') 手柄距离 / ('R',0)重听 ('S',0)跳过 ('Q',0)退出
(char Type, char Val) WaitInput(int kind)
{
    XINPUT_STATE prev = default;
    bool hasPrev = false;
    while (true)
    {
        // 键盘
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
        // 手柄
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

// ── 说明 ────────────────────────────────────────────────────────
Speak("方位盲测开始。戴上耳机，握住手柄。");
Console.WriteLine();
Console.WriteLine("听'叮'声判断方向。左右听声像，前后听音高（前高后低），");
Console.WriteLine("斜向是两者结合（左前=偏左+偏高）。距离听音量。");
Console.WriteLine();
Console.WriteLine("答题（手柄）：左摇杆推方向 = 答方位（推到哪算哪）；");
Console.WriteLine("  A = 近，B = 远；RB = 重听本声；LB = 跳过本题；Start = 退出");
Console.WriteLine("答题（键盘备用）：小键盘 8前 9右前 6右 3右后 2后 1左后 4左 7左前；");
Console.WriteLine("  1近 2远；5 或 R 重听；S 跳过；Q 退出");
Console.WriteLine();

// ── 预习 ────────────────────────────────────────────────────────
tts?.Speak("下面播放八个方位各一遍作为预习。先听声音，再报名字。");
Thread.Sleep(1200);
foreach (var d in dirs)
{
    PlayAt(d.Pan, d.Pitch, d.Lp, 0.8);
    WaitPlaying();
    Thread.Sleep(350);
    Speak(d.Name);
    Thread.Sleep(700);
}
Speak("预习完毕，测试开始。");
Thread.Sleep(800);

// ── 正式测试 ────────────────────────────────────────────────────
const int TOTAL = 20;
var rnd = new Random();
int correctDir = 0, correctDist = 0, answered = 0, skipped = 0;
for (int qi = 1; qi <= TOTAL; qi++)
{
    var dir = dirs[rnd.Next(dirs.Length)];
    var dist = dists[rnd.Next(dists.Length)];
    PlayAt(dir.Pan, dir.Pitch, dir.Lp, dist.Vol);

    char? dirKey = null, distKey = null;
    while (dirKey == null)
    {
        var (typ, val) = WaitInput(0);
        if (typ == 'Q') { goto done; }
        if (typ == 'R') { PlayAt(dir.Pan, dir.Pitch, dir.Lp, dist.Vol); continue; }
        if (typ == 'S') { skipped++; goto next; }
        if (typ == 'P' || typ == 'K') dirKey = val;
    }
    while (distKey == null)
    {
        var (typ, val) = WaitInput(1);
        if (typ == 'Q') { goto done; }
        if (typ == 'R') { PlayAt(dir.Pan, dir.Pitch, dir.Lp, dist.Vol); continue; }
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

// ── XInput 结构（类型声明必须位于顶级语句之后）──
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
