using System;
using System.IO;
using NAudio.Wave;

namespace WkAccess.A11y;

/// <summary>
/// 空间音效引擎（自研 HRTF 卷积，完全独立于系统空间音效）。
/// 数据：MIT KEMAR 真人头模实测 HRIR（水平面 72 方位 × 左右耳，512 点 44.1kHz）。
/// 渲染：流式 FIR 卷积（每耳 512 抽头），方位角实时切换 + 交叉淡化 —— 转视角声音跟着动。
/// 输出：NAudio WaveOutEvent（winmm），立体声。
/// </summary>
public static class SpatialBeep
{
    public const int SR = 44100;
    const int AZ_COUNT = 72;          // 每 5° 一个
    const string HRTF_DIR = "hrtf";   // 相对 mod 目录

    // ── 状态 ──
    static float[][][] _hrirs;        // [azIdx][ear(0=L,1=R)][512]
    static float[] _ping;             // 生成的"叮"（mono，导航/扫描用）
    static float[] _pingDodge;        // 攻击预警"躲"音（高频短促，命中前 lead 时刻响）
    static WaveOutEvent? _player;
    static SpatialPingProvider? _provider;
    static readonly object _lock = new object();

    // 声呐信标专用声道（2026-09-03 接入 NavigationBeacon）：独立播放器，不与扫描/攻击预警的共享 _player 抢。
    static float[]? _samplePing;                  // 自定义导航音效（ypdh.wav），null 则回退合成"叮"
    static WaveOutEvent? _beaconPlayer;
    static SpatialPingProvider? _beaconProvider;
    static readonly object _beaconLock = new object();

    public static bool IsReady => _hrirs != null;

    /// <summary>初始化：加载 HRIR + 生成"叮"。dataDir = mod 目录（含 hrtf/ 子目录）。</summary>
    public static bool TryInit(string dataDir)
    {
        // 重复初始化守卫（2026-08-22）：同一个程序集实例内被二次 TryInit 时跳过，不重复读 144 个 wav、不重建音频设备。
        // 2026-09-11 实测更正：B1CSharpLoader 热重载（Ctrl+F5）是全新程序集，静态字段会清零——
        // 日志佐证 108 次 MOD Init() 对应 108 次"HRIR 加载完成"，一次都没跳过。此处只防同实例重复调用。
        if (IsReady) return true;
        try
        {
            var dir = Path.Combine(dataDir, HRTF_DIR);
            _hrirs = LoadHrirs(dir);
            _ping = MakeTone(new double[] { 880, 1760, 2640, 3520 }, new double[] { 1.0, 0.5, 0.3, 0.2 }, 0.4);
            // 攻击预警音色（2026-08-22）：躲=高频短促"现在按"。
            _pingDodge = MakeTone(new double[] { 1318, 2637, 3951 }, new double[] { 1.0, 0.55, 0.3 }, 0.18);
            // 热重载防泄漏：替换设备前先释放旧设备
            lock (_lock)
            {
                try { _player?.Stop(); _player?.Dispose(); } catch { }
                _player = new WaveOutEvent();
            }
            // 声呐信标专用声道初始化（2026-09-03）：独立设备，与共享 _player 互不抢占
            lock (_beaconLock)
            {
                try { _beaconPlayer?.Stop(); _beaconPlayer?.Dispose(); } catch { }
                _beaconPlayer = new WaveOutEvent();
            }
            A11yLog.Info($"[SpatialBeep] ✅ HRIR 加载完成（{AZ_COUNT} 方位），引擎就绪");
            return true;
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[SpatialBeep] 初始化失败: {ex.Message}");
            _hrirs = null;
            return false;
        }
    }

    /// <summary>播放一个方位音。azimuthDeg = 相对玩家朝向的方位角（0=正前，顺时针）；播放中可 UpdateAzimuth 动态转向。</summary>
    public static void Play(double azimuthDeg, double distMeters)
    {
        PlayCore(_ping, azimuthDeg, distMeters, 0.15);
    }

    /// <summary>攻击预警"躲"音（学习数据调度，命中前 lead 时刻）：高频短促，从攻击者方向传来。</summary>
    public static void PlayDodge(double azimuthDeg, double distMeters)
    {
        if (_pingDodge == null) return;
        PlayCore(_pingDodge, azimuthDeg, distMeters, 0.2);
    }

    /// <summary>加载自定义导航音效（可选）。失败/null 时 PlaySampleDedicated 自动回退合成"叮"。</summary>
    public static bool TryLoadSample(string path)
    {
        try
        {
            using var reader = new AudioFileReader(path);
            var src = reader.ToSampleProvider();
            int ch = src.WaveFormat.Channels;
            var buf = new float[src.WaveFormat.SampleRate * ch];
            var list = new List<float>();
            int n;
            while ((n = src.Read(buf, 0, buf.Length)) > 0)
            {
                for (int i = 0; i + ch <= n; i += ch)
                {
                    float s = 0;
                    for (int j = 0; j < ch; j++) s += buf[i + j];
                    list.Add(s / ch);
                    if (list.Count >= 132300) break;
                }
                if (list.Count >= 132300) break;
            }
            if (list.Count == 0) return false;
            _samplePing = list.ToArray();
            A11yLog.Info($"[SpatialBeep] 导航音效加载完成: {Path.GetFileName(path)}，样本={_samplePing.Length}");
            return true;
        }
        catch (Exception ex)
        {
            A11yLog.Warning("[SpatialBeep] 导航音效加载失败: " + ex.Message);
            _samplePing = null;
            return false;
        }
    }

    /// <summary>声呐信标专用播放：走 _beaconPlayer，不跟共享 _player 抢。</summary>
    public static void PlaySampleDedicated(double azimuthDeg, double distMeters)
    {
        if (_beaconPlayer == null || _hrirs == null || (_samplePing ?? _ping) == null) return;
        lock (_beaconLock)
        {
            try
            {
                _beaconProvider = new SpatialPingProvider(_hrirs, _samplePing ?? _ping);
                _beaconProvider.SetTarget(azimuthDeg, distMeters, 0.14);
                _beaconPlayer.Stop();
                _beaconPlayer.Init(_beaconProvider);
                _beaconPlayer.Play();
            }
            catch (Exception ex)
            {
                A11yLog.Error($"[SpatialBeep] dedicated Play 异常: {ex.Message}");
            }
        }
    }

    /// <summary>停声呐信标声道。</summary>
    public static void StopDedicated()
    {
        lock (_beaconLock)
        {
            try { _beaconPlayer?.Stop(); } catch { }
        }
    }

    static void PlayCore(float[] ping, double azimuthDeg, double distMeters, double gainMin)
    {
        if (_player == null || _hrirs == null || ping == null) return;
        lock (_lock)
        {
            try
            {
                _provider = new SpatialPingProvider(_hrirs, ping);
                _provider.SetTarget(azimuthDeg, distMeters, gainMin);
                _player.Stop();
                _player.Init(_provider);
                _player.Play();
            }
            catch (Exception ex)
            {
                A11yLog.Error($"[SpatialBeep] Play 异常: {ex.Message}");
            }
        }
    }

    /// <summary>播放中更新方位（玩家转动视角时调用，声音实时跟随）。
    /// 2026-08-09 修复：与 PlayCore 的换 provider 操作抢同一变量——加锁防刷新打在旧声音上。</summary>
    public static void UpdateAzimuth(double azimuthDeg, double distMeters)
    {
        lock (_lock)
        {
            _provider?.SetTarget(azimuthDeg, distMeters);
        }
    }

    public static void Stop()
    {
        lock (_lock)
        {
            try { _player?.Stop(); } catch { }
        }
    }

    // ── HRIR 加载 ──────────────────────────────────────────────
    static float[][][] LoadHrirs(string dir)
    {
        var result = new float[AZ_COUNT][][];
        for (int i = 0; i < AZ_COUNT; i++)
        {
            int az = i * 5;
            string num = az.ToString("D3");
            result[i] = new float[2][];
            result[i][0] = ReadMonoWav(Path.Combine(dir, $"L0e{num}a.wav"));
            result[i][1] = ReadMonoWav(Path.Combine(dir, $"R0e{num}a.wav"));
        }
        return result;
    }

    static float[] ReadMonoWav(string path)
    {
        using var reader = new WaveFileReader(path);
        var buf = new byte[reader.Length];
        _ = reader.Read(buf, 0, buf.Length);
        var samples = new float[buf.Length / 2];
        for (int i = 0; i < samples.Length; i++)
            samples[i] = BitConverter.ToInt16(buf, i * 2) / 32768f;
        return samples;
    }

    /// <summary>生成"叮"：880Hz 基频 + 谐波（钟声音色，HRTF 频谱线索保留），指数衰减。
    /// decay 控制衰减速度（默认 9.0/s：0.4s 后基本静音；预警"注意"音用 4.0 留更长尾音）。</summary>
    static float[] MakeTone(double[] freqs, double[] amps, double dur, double decay = 9.0)
    {
        int n = (int)(SR * dur);
        var ping = new float[n];
        for (int i = 0; i < n; i++)
        {
            double t = (double)i / SR;
            double env = Math.Min(t / 0.003, 1.0) * Math.Exp(-t * decay);
            double s = 0;
            for (int k = 0; k < freqs.Length; k++)
                s += Math.Sin(2 * Math.PI * freqs[k] * t) * amps[k];
            ping[i] = (float)(s * env * 0.5);
        }
        return ping;
    }

    /// <summary>方位角 → 最近 5° 索引。</summary>
    internal static int AzToIndex(double azimuthDeg)
    {
        int r = (int)Math.Round(azimuthDeg / 5.0) * 5;
        r = ((r % 360) + 360) % 360;
        return r / 5;
    }
}

/// <summary>流式 HRTF 渲染器：ISampleProvider，方位实时切换（交叉淡化）。</summary>
internal class SpatialPingProvider : ISampleProvider
{
    readonly float[][][] _hrirs;
    readonly float[] _ping;
    readonly FirFilter _firL = new(512);
    readonly FirFilter _firR = new(512);

    readonly object _sync = new object();
    int _azIdx = 0;
    double _gain = 1.0;
    double _lp = 0.0;
    int _sampleIdx = 0;
    bool _finished = false;
    int _crossIdx = -1;           // 交叉淡化进度（-1=无切换）
    // 旧系数双缓冲（2026-08-27：原切换时 Clone 在音频回调内分配数组 → GC 毛刺，
    // 改预分配 + Array.Copy 原地拷贝，回调零分配）
    float[] _oldL = new float[512], _oldR = new float[512];
    int _pendingAz = -1;

    public SpatialPingProvider(float[][][] hrirs, float[] ping)
    {
        _hrirs = hrirs;
        _ping = ping;
        _azIdx = 0;
        _firL.SetCoeffs(hrirs[0][0]);
        _firR.SetCoeffs(hrirs[0][1]);
    }

    public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(SpatialBeep.SR, 2);

    /// <summary>设置目标方位（播放中可多次调用，平滑切换）。</summary>
    public void SetTarget(double azimuthDeg, double distMeters) => SetTarget(azimuthDeg, distMeters, 0.15);

    public void SetTarget(double azimuthDeg, double distMeters, double gainMin)
    {
        lock (_sync)
        {
            _pendingAz = SpatialBeep.AzToIndex(azimuthDeg);
            _gain = Clamp(1.0 - (distMeters - 3.0) * 0.06, gainMin, 1.0);
            _lp = Clamp((distMeters - 8.0) * 0.03, 0.0, 0.55);
        }
    }

    static double Clamp(double v, double lo, double hi) => v < lo ? lo : (v > hi ? hi : v);

    public int Read(float[] buffer, int offset, int count)
    {
        int frames = count / 2;
        for (int i = 0; i < frames; i++)
        {
            // 方位切换（交叉淡化 ~10ms = 441 样本）
            if (_pendingAz >= 0 && _pendingAz != _azIdx)
            {
                Array.Copy(_firL.Coeffs, _oldL, _firL.Coeffs.Length);   // 预分配原地拷贝（2026-08-27 回调零分配）
                Array.Copy(_firR.Coeffs, _oldR, _firR.Coeffs.Length);
                _azIdx = _pendingAz;
                _firL.SetCoeffs(_hrirs[_azIdx][0]);
                _firR.SetCoeffs(_hrirs[_azIdx][1]);
                _crossIdx = 0;
                _pendingAz = -1;
            }

            float s = _sampleIdx < _ping.Length ? _ping[_sampleIdx] : 0f;
            _sampleIdx++;

            float outL = _firL.Process(s);
            float outR = _firR.Process(s);

            if (_crossIdx >= 0)
            {
                // 交叉淡化：旧系数输出 × (1-t) + 新系数输出 × t
                float t = Math.Min(1f, _crossIdx / 441f);
                outL = outL * t + _firL.ProcessOld(s, _oldL) * (1f - t);
                outR = outR * t + _firR.ProcessOld(s, _oldR) * (1f - t);
                _crossIdx++;
                if (_crossIdx > 441) _crossIdx = -1;
            }

            if (_lp > 0)
            {
                outL = (float)(outL * (1.0 - _lp * 0.7));
                outR = (float)(outR * (1.0 - _lp * 0.7));
            }

            buffer[offset + i * 2] = outL * (float)_gain;
            buffer[offset + i * 2 + 1] = outR * (float)_gain;

            if (_sampleIdx >= _ping.Length + 512)
            {
                _finished = true;
                break;
            }
        }
        if (_finished) return 0;   // 结束（NAudio 会停止）
        return frames * 2;
    }
}

/// <summary>FIR 滤波器（流式卷积，512 抽头）。</summary>
internal class FirFilter
{
    readonly float[] _delay;
    int _pos;
    public float[] Coeffs { get; private set; }

    public FirFilter(int len)
    {
        _delay = new float[len];
        Coeffs = new float[len];
        _pos = 0;
    }

    public void SetCoeffs(float[] c)
    {
        // 2026-08-27：预分配原地拷贝（原 Clone 在音频回调内分配数组 → GC 毛刺），回调零分配
        Array.Copy(c, Coeffs, Math.Min(c.Length, Coeffs.Length));
    }

    /// <summary>处理一个样本，返回当前输出。</summary>
    public float Process(float input)
    {
        _delay[_pos] = input;
        int idx = _pos;
        float acc = 0;
        for (int j = 0; j < Coeffs.Length; j++)
        {
            acc += _delay[idx] * Coeffs[j];
            idx = (idx + Coeffs.Length - 1) % Coeffs.Length;
        }
        _pos = (_pos + 1) % _delay.Length;
        return acc;
    }

    /// <summary>用指定系数处理一个样本（交叉淡化用，只读不写）。
    /// 2026-08-11 修复：原实现写 `_delay[_pos]=input` 但不推进 _pos——本样本被写进相邻两个
    /// 位置（重复计入）、延迟线语义错乱，交叉淡化窗口（~10ms）内旧分支输出失真。
    /// 现在只读：延迟线由主 Process 维护，最新样本在 _pos-1（Process 刚写入并推进），
    /// 从那里按旧系数卷积即可，不动任何状态。</summary>
    public float ProcessOld(float input, float[] coeffs)
    {
        int idx = (_pos + _delay.Length - 1) % _delay.Length;
        float acc = 0;
        for (int j = 0; j < coeffs.Length; j++)
        {
            acc += _delay[idx] * coeffs[j];
            idx = (idx + _delay.Length - 1) % _delay.Length;
        }
        return acc;
    }
}
