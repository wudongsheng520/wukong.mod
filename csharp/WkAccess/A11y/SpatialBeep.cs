using System;
using System.IO;
using NAudio.Wave;

namespace WkAccess.A11y;

/// <summary>三类环境扫描（2026-09-23 M2，计划 §5.1）：各有一个音色，玩家按键就能听出"扫的是什么"。</summary>
public enum ScanKind
{
    /// <summary>下十字：怪物/Boss。尖嘀。</summary>
    Enemy,
    /// <summary>左十字：建筑（土地庙/打坐点）。闷咚。</summary>
    Building,
    /// <summary>右键：交互物。轻嗒。</summary>
    Interact,
}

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

    // 三类扫描音色（2026-09-23 M2，计划 §5.1）。参数与 E:\mod\_sounds-proposal\gen.ps1 里
    // 用户试听拍板的"99-三件套对比"逐字一致（生成算法就是本类 MakeTone 的同一份实现），
    // 所以**合成音 = 用户已经听过并点头的那个音**，零素材即可运行（§5.2 优先级 2）。
    static float[]? _pingSharp;       // 尖嘀 2000+4000，0.15s，衰减 20.0 → 扫怪物
    static float[]? _pingThud;        // 闷咚 220+440+660，0.35s，衰减 7.0  → 扫建筑
    static float[]? _pingTap;         // 轻嗒 1200+2400，0.08s，衰减 30.0    → 扫交互物

    // sounds\ 下的 wav 覆盖（计划 §5.2 优先级 1）：玩家丢文件就用文件，没文件回退合成音。
    static readonly float[]?[] _scanSamples = new float[]?[3];
    static string _soundsDir = "";

    // 三类音量（0~100，默认 100，计划 §5.3）：运行时真值在这里，元数据/持久化在
    // SettingsRegistry（唯一真相源）。乘在**已有的距离衰减之上**，不是取代它。
    public static int ScanVolumeEnemy = 100;
    public static int ScanVolumeBuilding = 100;
    public static int ScanVolumeInteract = 100;

    // 声呐信标专用声道（2026-09-03 接入 NavigationBeacon）：独立播放器，不与扫描/攻击预警的共享 _player 抢。
    static float[]? _samplePing;                  // 自定义导航音效（ypdh.wav），null 则回退合成"叮"
    static WaveOutEvent? _beaconPlayer;
    static SpatialPingProvider? _beaconProvider;
    static readonly object _beaconLock = new object();

    public static bool IsReady => _hrirs != null;

    /// <summary>初始化：加载 HRIR + 生成"叮"。dataDir = mod 目录（含 hrtf/ 子目录）。</summary>
    public static bool TryInit(string dataDir)
    {
        // 热重载守卫（2026-08-22）：HRIR/音色已加载就跳过，避免同一次 Init 里反复读 144 个 wav
        // 并重建音频设备（连按几次就重建几次，易引发设备抖动）。
        // ⚠️ 更正（2026-09-23）：原注释写"静态字段跨重载保留"，**这是错的**。日志实证：
        // WkAccess.log 里 "Constructor called" 与 "HRIR 加载完成" 次数完全相等（各 16 次），
        // 从没走过这条捷径 —— 说明每次 Ctrl+F5 都是全新程序集、静态字段全部重置。
        // 保留这个分支只是防御性写法（万一加载器将来改成复用程序集）。
        if (IsReady)
        {
            EnsureScanTones();          // M2 新增音色：老静态状态上来时补齐，否则扫描变哑巴
            TryLoadScanSamples(dataDir); // sounds\ wav 覆盖：丢/删文件后热重载即可生效，不用重启游戏
            return true;
        }
        try
        {
            var dir = Path.Combine(dataDir, HRTF_DIR);
            _hrirs = LoadHrirs(dir);
            _ping = MakeTone(new double[] { 880, 1760, 2640, 3520 }, new double[] { 1.0, 0.5, 0.3, 0.2 }, 0.4);
            // 攻击预警音色（2026-08-22）：躲=高频短促"现在按"。
            _pingDodge = MakeTone(new double[] { 1318, 2637, 3951 }, new double[] { 1.0, 0.55, 0.3 }, 0.18);
            // 三类扫描音色（2026-09-23 M2，计划 §5.1）
            EnsureScanTones();
            TryLoadScanSamples(dataDir);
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

    // ── 三类扫描（2026-09-23 M2，计划 §5.1~5.3）────────────────────────

    /// <summary>补建三类扫描音色（幂等）。老版静态状态经热重载上来时这三个数组还不存在，
    /// 不补的话 PlayScan 会直接静默——"按了键没声音"。</summary>
    static void EnsureScanTones()
    {
        _pingSharp ??= MakeTone(new double[] { 2000, 4000 }, new double[] { 1.0, 0.5 }, 0.15, 20.0);
        _pingThud ??= MakeTone(new double[] { 220, 440, 660 }, new double[] { 1.0, 0.6, 0.3 }, 0.35, 7.0);
        _pingTap ??= MakeTone(new double[] { 1200, 2400 }, new double[] { 1.0, 0.6 }, 0.08, 30.0);
    }

    /// <summary>sounds\ 下的三类扫描 wav 覆盖（计划 §5.2）：有文件用文件，没文件回退合成音。
    /// 每次 Init 都重新探一遍（不是"加载过就不管"），所以中途丢进/删掉 wav 后按 Ctrl+F5
    /// 热重载即刻生效，不用重启游戏 —— 验收清单 M2 第 4 条就靠这个。</summary>
    static void TryLoadScanSamples(string dataDir)
    {
        try
        {
            _soundsDir = Path.Combine(dataDir, "sounds");
            Directory.CreateDirectory(_soundsDir);   // 先建好目录，玩家直接往里丢 wav
            var used = new List<string>();
            for (int i = 0; i < 3; i++)
            {
                var name = ScanSampleName((ScanKind)i);
                _scanSamples[i] = LoadSampleFile(Path.Combine(_soundsDir, name));
                used.Add($"{ScanName((ScanKind)i)}={(_scanSamples[i] != null ? name : "合成音")}");
            }
            A11yLog.Info($"[SpatialBeep] 扫描音效（覆盖目录 {_soundsDir}）: {string.Join("，", used)}");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[SpatialBeep] 扫描音效覆盖检查失败（回退合成音）: {ex.Message}");
        }
    }

    static string ScanSampleName(ScanKind kind) => kind switch
    {
        ScanKind.Enemy => "scan-enemy.wav",
        ScanKind.Building => "scan-building.wav",
        _ => "scan-interact.wav",
    };

    static string ScanName(ScanKind kind) => kind switch
    {
        ScanKind.Enemy => "扫怪",
        ScanKind.Building => "扫建筑",
        _ => "扫交互物",
    };

    static float[]? SynthScan(ScanKind kind) => kind switch
    {
        ScanKind.Enemy => _pingSharp,
        ScanKind.Building => _pingThud,
        _ => _pingTap,
    };

    /// <summary>播放一次环境扫描音（计划 §5.1/§5.3）：按类型取音源 + 乘以该类音量。
    /// 返回"是不是真的响了"——音量为 0（或引擎没就绪）时返回 false，
    /// 调用方据此跳过"跟方位"的循环，免得空转还把别人的叮声拖到自己这个方位上。</summary>
    public static bool PlayScan(ScanKind kind, double azimuthDeg, double distMeters)
    {
        int vol = GetScanVolume(kind);
        if (vol <= 0) return false;   // 静音：连共享播放器都不占，也不去掐别的"叮"
        var tone = _scanSamples[(int)kind] ?? SynthScan(kind);
        if (tone == null) return false;
        return PlayCore(tone, azimuthDeg, distMeters, 0.15, vol / 100.0);
    }

    /// <summary>近距方位"叮"那一声（计划 §5.4）：**尖嘀**（与"扫怪"同音色）。
    /// 走这里的是 4 个场景：锁定剧情站 / 按键播报锁定目标 / 接近目标 / 传送落点
    /// （都经 NavMenu.PlayNearBeep）。**音量不受三类扫描音量影响**（§7 M4 才做那一项），
    /// 仍然只有距离衰减。
    /// <para>2026-10-08：原来这里写的是"锁怪雷达那一声"——雷达（战斗中每 3 秒自动念一路）
    /// 当天撤掉，它从来没走过这个叮；这四个场景一个没变。</para></summary>
    public static void PlayRadar(double azimuthDeg, double distMeters)
    {
        PlayCore(_pingSharp, azimuthDeg, distMeters, 0.15);
    }

    public static int GetScanVolume(ScanKind kind) => kind switch
    {
        ScanKind.Enemy => ScanVolumeEnemy,
        ScanKind.Building => ScanVolumeBuilding,
        _ => ScanVolumeInteract,
    };

    /// <summary>设置某类扫描音量（0~100）。由 SettingsRegistry 统一调用（面板/持久化）。</summary>
    public static void SetScanVolume(ScanKind kind, int percent)
    {
        percent = Math.Max(0, Math.Min(100, percent));
        switch (kind)
        {
            case ScanKind.Enemy: ScanVolumeEnemy = percent; break;
            case ScanKind.Building: ScanVolumeBuilding = percent; break;
            default: ScanVolumeInteract = percent; break;
        }
    }

    /// <summary>加载自定义导航音效（可选）。失败/null 时 PlaySampleDedicated 自动回退合成"叮"。</summary>
    public static bool TryLoadSample(string path)
    {
        var s = LoadSampleFile(path);
        _samplePing = s;
        if (s == null) return false;
        A11yLog.Info($"[SpatialBeep] 导航音效加载完成: {Path.GetFileName(path)}，样本={s.Length}");
        return true;
    }

    /// <summary>读一个 wav 成 mono float[]（最多留 3 秒）。文件不存在/读失败 → null（调用方回退合成音）。
    /// 2026-09-23 M2：从 TryLoadSample 里抽出来，导航音效与三类扫描音效共用这一份读取逻辑。</summary>
    static float[]? LoadSampleFile(string path)
    {
        try
        {
            if (!File.Exists(path)) return null;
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
            return list.Count == 0 ? null : list.ToArray();
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[SpatialBeep] 音效读取失败 {Path.GetFileName(path)}: {ex.Message}");
            return null;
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

    /// <summary>播放核心。gainScale = 该类音量倍数（计划 §5.3，默认 1.0 = 只用距离衰减）。
    /// 返回是否真的开播（引擎未就绪 / 音量为 0 → false）。</summary>
    static bool PlayCore(float[]? ping, double azimuthDeg, double distMeters, double gainMin, double gainScale = 1.0)
    {
        if (_player == null || _hrirs == null || ping == null || gainScale <= 0) return false;
        lock (_lock)
        {
            try
            {
                _provider = new SpatialPingProvider(_hrirs, ping);
                _provider.SetTarget(azimuthDeg, distMeters, gainMin, gainScale);
                _player.Stop();
                _player.Init(_provider);
                _player.Play();
                return true;
            }
            catch (Exception ex)
            {
                A11yLog.Error($"[SpatialBeep] Play 异常: {ex.Message}");
                return false;
            }
        }
    }

    /// <summary>播放中更新方位（玩家转动视角时调用，声音实时跟随）。
    /// 2026-08-09 修复：与 PlayCore 的换 provider 操作抢同一变量——加锁防刷新打在旧声音上。
    /// 2026-09-23 M2：走 2 参重载，**不动 _gainScale** —— 跟方位不会把音量重置回 100%。</summary>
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
    double _gainScale = 1.0;      // 该类音量倍数（M2 §5.3）：跟方位时保持不变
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
    public void SetTarget(double azimuthDeg, double distMeters) => SetTargetCore(azimuthDeg, distMeters, 0.15, null);

    public void SetTarget(double azimuthDeg, double distMeters, double gainMin) => SetTargetCore(azimuthDeg, distMeters, gainMin, null);

    /// <summary>带类音量的重载（M2 §5.3）：gainScale = 0~1 的音量倍数。
    /// 只有"开播那一次"传它；后续 <see cref="SpatialBeep.UpdateAzimuth"/> 走 2 参重载（传 null）
    /// 保留已设的 _gainScale，所以转视角跟方位不会把音量打回 100%。</summary>
    public void SetTarget(double azimuthDeg, double distMeters, double gainMin, double gainScale)
        => SetTargetCore(azimuthDeg, distMeters, gainMin, gainScale);

    void SetTargetCore(double azimuthDeg, double distMeters, double gainMin, double? gainScale)
    {
        lock (_sync)
        {
            _pendingAz = SpatialBeep.AzToIndex(azimuthDeg);
            _gain = Clamp(1.0 - (distMeters - 3.0) * 0.06, gainMin, 1.0);
            _lp = Clamp((distMeters - 8.0) * 0.03, 0.0, 0.55);
            if (gainScale.HasValue) _gainScale = Clamp(gainScale.Value, 0.0, 1.0);
        }
    }

    static double Clamp(double v, double lo, double hi) => v < lo ? lo : (v > hi ? hi : v);

    public int Read(float[] buffer, int offset, int count)
    {
        // 2026-09-23 M2 修（实机反馈："扫交互物没声音"）：原实现是"写完 → break → return 0"，
        // 这违反 ISampleProvider 契约。NAudio 的 WaveOutBuffer.OnDone 拿到 0 就当"流已结束"，
        // **不用 waveOutWrite 把这块缓冲送声卡**（NAudio.WinMM/WaveOutBuffer.cs：
        // `bytes = waveStream.Read(...); if (bytes == 0) return false;`），
        // 于是刚写进去的声音连同整块缓冲一起被丢掉。
        // 一个缓冲 = DesiredLatency / NumberOfBuffers = 300/2 = 150ms，所以只有
        // **比 150ms 还短**的音会彻底没声 —— 轻嗒 0.08s（含 512 尾巴≈92ms）正是唯一一个
        // （闷咚 0.35s、尖嘀 0.15s 能在第一个缓冲里凑满 150ms，所以照样响）。
        // 正确做法：如实上报这次写出去的样本数；尾巴交完了，下一次调用才 return 0 报结束。
        // 顺带保住"wav 覆盖"这条路：玩家自备的短音（<150ms）原来也会被无声吞掉。
        if (_finished) return 0;
        int frames = count / 2;
        int written = 0;
        double g = _gain * _gainScale;   // 距离衰减 × 该类音量（M2 §5.3）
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

            buffer[offset + i * 2] = outL * (float)g;
            buffer[offset + i * 2 + 1] = outR * (float)g;
            written++;   // 已交出去的帧数：必须如实上报，否则 NAudio 丢掉整块

            if (_sampleIdx >= _ping.Length + 512)
            {
                _finished = true;   // 尾巴也交出去了；下一轮 Read 才报"结束"
                break;
            }
        }
        return written * 2;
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
