// 方位听感自动演示：双击即播，无需按键。
// 顺序：右方→左方→前方→后方→近处→远处，每处响两下，全程自动。
using System.Speech.Synthesis;
using NAudio.Wave;

const int SR = 44100;
const double FREQ = 880.0;
const double DUR = 0.9;
const double DECAY = 4.5;

// ── 生成"叮"（mono）──
float[] ding = new float[(int)(SR * DUR)];
for (int i = 0; i < ding.Length; i++)
{
    double t = (double)i / SR;
    double env = Math.Min(t / 0.008, 1.0) * Math.Exp(-t * DECAY);
    ding[i] = (float)(Math.Sin(2 * Math.PI * FREQ * t) * env * 0.85);
}

// ── 立体声合成：pan(-1左~1右)、闷(lp 0~1)、音量(0~1) ──
static (float l, float r) Mix(float mono, double pan, double lp, double vol)
{
    float l = (float)(mono * (1.0 - pan) * 0.5 * vol);
    float r = (float)(mono * (1.0 + pan) * 0.5 * vol);
    if (lp > 0)
    {
        l = (float)(l * (1.0 - lp * 0.65));
        r = (float)(r * (1.0 - lp * 0.65));
    }
    return (l, r);
}

var player = new WaveOutEvent();
void PlayBeep(double pan, double lp, double vol)
{
    var samples = new List<float>();
    for (int i = 0; i < ding.Length; i++)
    {
        var (l, r) = Mix(ding[i], pan, lp, vol);
        samples.Add(l); samples.Add(r);
    }
    var bytes = new byte[samples.Count * 4];
    Buffer.BlockCopy(samples.ToArray(), 0, bytes, 0, bytes.Length);
    var stream = new RawSourceWaveStream(new MemoryStream(bytes), WaveFormat.CreateIeeeFloatWaveFormat(SR, 2));
    player.Init(stream);
    player.Play();
    Thread.Sleep((int)(DUR * 1000) + 120);
}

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
    try { tts.SpeakAsync(text); } catch { }
}

Say("方位演示开始，请戴好耳机仔细听。每个位置响两下，报名字后播放。");
Thread.Sleep(1500);

// 8 方位：pan = sin(az)，闷 = max(0,-cos(az))*0.85（后方更闷）
var segs = new (string name, double pan, double lp)[]
{
    ("前方", 0.0, 0.0),
    ("前方", 0.0, 0.0),
    ("右前方", 0.707, 0.0),
    ("右前方", 0.707, 0.0),
    ("右方", 1.0, 0.0),
    ("右方", 1.0, 0.0),
    ("右后方", 0.707, 0.6),
    ("右后方", 0.707, 0.6),
    ("后方", 0.0, 0.85),
    ("后方", 0.0, 0.85),
    ("左后方", -0.707, 0.6),
    ("左后方", -0.707, 0.6),
    ("左方", -1.0, 0.0),
    ("左方", -1.0, 0.0),
    ("左前方", -0.707, 0.0),
    ("左前方", -0.707, 0.0),
};

foreach (var s in segs)
{
    Say(s.name);
    Thread.Sleep(700);
    PlayBeep(s.pan, s.lp, 0.9);
    Thread.Sleep(250);
    PlayBeep(s.pan, s.lp, 0.9);
    Thread.Sleep(500);
}

Say("下面测试距离。先近处，再远处，交替两次，注意听音量差别。");
Thread.Sleep(1500);
var dists = new (string name, double vol, double lp)[]
{
    ("近处", 1.0, 0.0),
    ("远处", 0.12, 0.3),
    ("近处", 1.0, 0.0),
    ("远处", 0.12, 0.3),
};
foreach (var d in dists)
{
    Say(d.name);
    Thread.Sleep(900);
    PlayBeep(0.0, d.lp, d.vol);
    Thread.Sleep(250);
    PlayBeep(0.0, d.lp, d.vol);
    Thread.Sleep(600);
}

Say("演示完毕。请告诉我：左右能分辨吗？前后听起来有没有区别？远近音量差明显吗？");
Thread.Sleep(6000);
Say("程序即将退出。");
tts.Dispose();
player.Dispose();
