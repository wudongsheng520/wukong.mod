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

    // 路标声呐专用声道（2026-10-09 用户需求，计划 docs/路标声呐-实施计划.md §3.4）：**第三路**，
    // 独立播放器，与共享声道（扫描/攻击预警）、信标声道（路线声呐）三方互不抢占、可同时响。
    // 音效是 lubiao.wav（试听第 9 个，用户选定）：**独立字段，绝不跟信标的 _samplePing 共用**
    // ——共用的话换音效会连带把路线声呐的音色也改掉，而且两者要能同时响。
    static float[]? _sampleMarker;                // 路标声呐音效（lubiao.wav），null 则回退合成尖嘀 _pingSharp
    static WaveOutEvent? _markerPlayer;
    static SpatialPingProvider? _markerProvider;
    static readonly object _markerLock = new object();

    // 攻击预警"躲"音专用声道（2026-10-13 用户需求，计划 docs\攻击预警提示音-实施计划.md）：**第四路**，
    // 独立播放器，与共享声道（三类扫描/近距叮）、信标声道、路标声呐声道四方互不抢占、可同时响。
    // 音效是 1224.wav（用户给的素材，砍掉拖尾只留 0.5 秒）：**独立字段，绝不跟别的样本共用**。
    // 换这一路的病根：老路子走共享 _player（PlayCore 里 `_player.Stop()`），战斗中一按扫描，
    // 扫描的"叮"就把正在响的"躲"音掐掉，反过来也一样。
    static float[]? _sampleDodge;                 // 攻击预警音效（1224.wav），null 则回退合成"躲"音 _pingDodge
    static WaveOutEvent? _dodgePlayer;
    static SpatialPingProvider? _dodgeProvider;
    static readonly object _dodgeLock = new object();

    /// <summary>攻击预警提示音音量（0~100，<b>默认 50</b>，与另两路的 100 不同——为什么见 <see cref="DodgeGain"/>）。
    /// 运行时真值在这里，元数据/持久化在 SettingsRegistry（唯一真相源）。</summary>
    static int _dodgeVolume = 50;

    /// <summary>攻击预警提示音音量（0~100）：面板读它显示（与 <c>WaypointSonar.Volume</c> 同款）。</summary>
    public static int DodgeVolume => _dodgeVolume;

    /// <summary>这一路的<b>总增益</b>（线性，写死；= 10^(15/20) × 2 = 11.2468）。
    /// <para><b>为什么是这个数</b>：用户 2026-10-13 听完四档增益对比后定「加15分贝的那个，且在设置菜单里是
    /// 50 的档位」——即 <b>音量条 50 档 = +15.00 dB</b>。音量条走的是 <c>gainScale</c>（vol/100），
    /// 50 档要得 ×5.6234 ⇒ 100 档 = ×11.2468（+21.02 dB，玩家嫌小还能再往上拧）；0 档 = 彻底静音。</para>
    /// <para><b>为什么走 compress 而不是 gainScale</b>：<see cref="SpatialPingProvider.SetTargetCore"/> 里
    /// <c>_gainScale</c> 被夹在 0~1（既有一路都 ≤1），而 <c>compress</c>（"整条曲线压缩系数"）是允许 >1 的
    /// 现成口子——路标声呐用它把整条曲线压矮（0.85），这里反过来把它抬起来。<b>形状不变</b>：还是每米 −6%、
    /// 地板同比例（<see cref="DodgeGainFloor"/>），只是整条曲线变高。</para>
    /// <para><b>代价是量过的、也跟用户讲明了</b>：1224 过 HRTF 全 72 方位最差峰值 0.4816（-6.35 dBFS），
    /// 乘这个增益后是 +8.62 dBFS ⇒ 最差方位削波 8.6 dB（现状那个合成躲音本来就削 4.5 dB）。
    /// 账在计划文档 §二，用户明确要这个响度。</para></summary>
    const double DodgeGain = 2.0 * 5.623413251903491;

    /// <summary>这一路的"最轻档"（距离地板增益）：与另三路同形——<c>0.2 × 总增益</c>。
    /// 这样"远端贴到地板"的距离仍精确落在同一处，只是整条曲线按 <see cref="DodgeGain"/> 抬高。</summary>
    const double DodgeGainFloor = 0.2 * DodgeGain;

    /// <summary>路标声呐音量（0~100，默认 100）：乘在已有的距离衰减之上（与三类扫描音量同款做法，计划 §3.1）。
    /// 运行时真值在这里，元数据/持久化在 SettingsRegistry（唯一真相源）。
    /// <para>2026-10-09 这路上改了三回（以现在为准）：① 先按实机"远距离听不清"改成**响度不随距离衰减**
    /// （当时的 <c>SetTargetFlat</c>）；② 玩家反馈「音量随距离衰减是空间感的一大因素」→ 那一档整支删除、
    /// 回到 <see cref="SpatialPingProvider.SetTarget(double,double,double,double)"/> 那条衰减曲线；
    /// ③ 玩家再问"能不能调尖点、远处也听得见"→ 量下来调尖是反效果（这颗音效一半能量已在 10–16 kHz），
    /// 改成**抬最轻档 + 不叠"越远越闷"那道额外压低**（见 <see cref="MarkerGainFloor"/> 与
    /// <c>SpatialPingProvider.ExtraFade</c>）；④ <b>2026-10-12</b> 再按实机反馈"远处还是小"，
    /// 量出天花板后把近端压到 <see cref="MarkerGainNear"/>、远端地板抬到
    /// <see cref="MarkerGainFloor"/>（0.485），远端实得 +4.2 dB。本音量始终是"乘在衰减之上"的系数。</para></summary>
    static int _markerVolume = 100;

    /// <summary>路标声呐的<b>近端满档增益</b>（贴到目标时那一档）。这条曲线原本是 1.00 满值，
    /// 2026-10-12 按实机反馈"远处还是小"压到 0.85：量下来整条链路在天花板下只剩 <b>2.76 dB</b>
    /// （见 <see cref="MarkerGainFloor"/> 的账），而近端就占着 1.00 满值 ⇒ 远端想抬必须先从近端
    /// 让出这 1.4 dB。<b>为什么让得起</b>：近端本来就是最响的一档（比别的音效都响），−1.4 dB
    /// 听感上基本无差别，而远端 +4.2 dB 是一耳朵的事。</summary>
    const double MarkerGainNear = 0.85;

    /// <summary>路标声呐那一路的"最轻档"（距离地板增益）。
    /// <para>2026-10-09 按用户口径"远处也要听得见"从 0.15 抬到 0.30；<b>2026-10-12 再抬到 0.485</b>
    /// （用户实机反馈"远处声音还是太小"）。<b>为什么单列而不是共用 0.15</b>：那 0.15 是给三类扫描音
    /// 定的（"看清附近"够用），路标声呐要"够到远处"。</para>
    /// <para><b>0.485 是量出来的、不是拍的</b>（2026-10-12 离线量测，账见
    /// <c>docs\路标声呐-实施计划.md</c> §10.9）：把 <c>lubiao.wav</c> 逐样本过 mod 目录里那 144 个
    /// HRTF 滤波器（走 <see cref="SpatialPingProvider.Read"/> 的同一条路径），最差朝向（305°）
    /// 滤波后峰值 <b>0.7279 = −2.76 dBFS</b>——HRTF 是<b>抬峰</b>（比输入峰值高 4.83 dB），不是削峰。
    /// 近端 g=1.00 时输出峰值因此只有 −2.76 dBFS，<b>距 0 dBFS 仅剩 2.76 dB</b>，这就是整条链路的
    /// 总增益天花板（1.374 倍）。⇒ 近端压到 <see cref="MarkerGainNear"/>（0.85）后，远端地板取
    /// 0.85 × <see cref="SpatialPingProvider.MarkerFloorRatio"/> = <b>0.485</b>，实得 <b>+4.2 dB</b>，
    /// 同时留下 1.35 dB 余量（两路同时响、方位归一化误差的保险）。<b>代价</b>：远近落差从 10.46 dB
    /// 收到 4.87 dB，仍是"明显听得出的远近差"，只是比原来浅。</para></summary>
    const double MarkerGainFloor = MarkerGainNear * SpatialPingProvider.MarkerFloorRatio;

    public static bool IsReady => _hrirs != null;

    /// <summary>初始化：加载 HRIR + 生成"叮"。dataDir = mod 目录（含 hrtf/ 子目录）。</summary>
    public static bool TryInit(string dataDir)
    {
        // 2026-10-11 清理：这里原来有一块热重载守卫（2026-08-22 加）——
        // `if (IsReady) { EnsureScanTones(); TryLoadScanSamples(); EnsureMarkerChannel(); return true; }`，
        // 前提是"静态字段跨重载保留"。2026-09-23 日志已实证该前提是错的（16 次 Ctrl+F5 里
        // "Constructor called" 与 "HRIR 加载完成" 次数完全相等，每次都是全新程序集、静态字段全重置），
        // 又说"保留只是防御性写法"——即"留着备用"。既然全仓只有 ModMain 一处调用 TryInit
        // （每次加载只调一次）、这一支从未执行过，整块删掉。
        // 万一将来加载器改成复用程序集：那时静态字段会带过来，需要重新加守卫防"重复读 144 个 wav +
        // 重建设备"；下面 lock 里"替换设备前先释放旧设备"的防泄漏处理一直都在。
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
            // 路标声呐专用声道初始化（2026-10-09）：第三路独立设备，与上面两路互不抢占
            EnsureMarkerChannel();
            // 攻击预警专用声道初始化（2026-10-13）：第四路独立设备，与上面三路互不抢占
            EnsureDodgeChannel();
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

    /// <summary>攻击预警"躲"音（学习数据调度，命中前 lead 时刻）：从攻击者方向传来。
    /// <para><b>2026-10-13 起整个改道</b>（用户需求：换音色 1224 + 开第四条独立通道；口径与实测账见
    /// <c>docs\攻击预警提示音-实施计划.md</c>）：本方法只剩一个转发壳，实体在
    /// <see cref="PlayDodgeDedicated"/>——走 <c>_dodgePlayer</c>，不再跟三类扫描音抢共享 <c>_player</c>。
    /// <b>为什么保留这个名字不删</b>：两个调用点（<c>AttackAlertMonitor</c> 的骨架铃与弹波铃）继续用同一个
    /// 入口；回退链（没音效文件 → 合成"躲"音）在实体方法里面，而"音量调到 0"是彻底不响，
    /// 不会再掉回共享声道出声。</para></summary>
    public static void PlayDodge(double azimuthDeg, double distMeters)
    {
        PlayDodgeDedicated(azimuthDeg, distMeters);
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

    // ── 路标声呐声道（2026-10-09 用户需求，计划 docs/路标声呐-实施计划.md §3.4）──────────
    //
    // 用途：把"刚扫到的那个目标"挂上声呐，声源朝那个目标持续响（不锁定、不规划路线）。
    // 三路互不抢占：共享 _player（三类扫描/攻击预警）、_beaconPlayer（路线声呐）、_markerPlayer（本路）。
    // 音效 lubiao.wav 由用户在 12 个候选里选定（第 9 个 xb9.wav，0.800 秒）；文件缺失时回退
    // **合成尖嘀 _pingSharp**（与"扫怪"同音色），保证框架在没素材的机器上照样能听。

    /// <summary>补建路标声呐声道（幂等）。老静态状态经热重载上来时 _markerPlayer 还不存在，
    /// 不补的话路标声呐会整个哑掉（"按了退格没声音"）。</summary>
    static void EnsureMarkerChannel()
    {
        lock (_markerLock)
        {
            if (_markerPlayer != null) return;
            try { _markerPlayer?.Stop(); _markerPlayer?.Dispose(); } catch { }   // 防御性：与上面两条声道同款写法
            try { _markerPlayer = new WaveOutEvent(); } catch { }
        }
    }

    /// <summary>加载路标声呐音效（可选，<c>lubiao.wav</c>，放在 mod 目录根）。失败/不存在 → 返回 false，
    /// 播放时自动回退合成尖嘀。**独立字段**（见上面那段注释，绝不与 _samplePing 共用）。</summary>
    public static bool TryLoadMarkerSample(string path)
    {
        var s = LoadSampleFile(path);
        _sampleMarker = s;
        if (s == null) return false;
        A11yLog.Info($"[SpatialBeep] 路标声呐音效加载完成: {Path.GetFileName(path)}，样本={s.Length}");
        return true;
    }

    /// <summary>路标声呐音量（0~100）。由 SettingsRegistry 统一调用（面板/持久化）。</summary>
    public static void SetMarkerVolume(int percent)
    {
        _markerVolume = Math.Max(0, Math.Min(100, percent));
    }

    /// <summary>路标声呐专用播放：走 _markerPlayer，不跟共享声道、信标声道抢。
    /// 返回"是不是真的响了"（音量为 0 / 引擎没就绪 → false）。
    /// <para><b>响度随距离衰减</b>（与三类扫描音、路线声呐同一条曲线：<b>每米 −6%</b>），但这一路按用户口径
    /// 另做了三处"够到远处"的调整（见 <c>docs\路标声呐-实施计划.md</c> §3.4 与 §10.9）：
    /// ① <b>最轻档 0.15 → 0.30 → 0.485</b>（<see cref="MarkerGainFloor"/>）；
    /// ② <b>不叠</b> 8 米以外那层"越远越闷"的额外压低（<c>SpatialPingProvider.ExtraFade = false</c>；
    /// 它本就只压音量、不改音色，等于把"越远越轻"说了第二遍）；
    /// ③ <b>2026-10-12：整条曲线压到 <see cref="MarkerGainNear"/>（0.85 倍）</b>——因为这条链路的总增益
    /// 已顶到天花板（近端满值 1.00 时输出 −2.76 dBFS，距 0 dBFS 只剩 2.76 dB），远端想抬必须先从近端让。
    /// 三处叠起来：近端 −1.4 dB（1.00 → 0.85）、远端 <b>+4.2 dB</b>（0.30 → 0.485），
    /// 远近落差 10.46 dB → <b>4.87 dB</b>（仍是一耳朵能分出的远近差）；峰值实测 −9.04 dBFS，留 1.35 dB 余量。
    /// 设置里那条「路标声呐音量」仍是<b>乘在这条衰减之上</b>的系数，不是它的全部音量。</para>
    /// <para><b>2026-10-09/10-12 这条口径前后改了几回（以现在这条为准）</b>：① 实机"远距离听不清"→ 改成远近一样响
    /// （<c>SetTargetFlat</c>）；② 玩家反馈「音量随距离衰减是空间感的一大因素」→ 那一档整支撤掉、回到衰减曲线；
    /// ③ 用户提议"把音效调尖点、远处也听得见"→ 量下来调尖是反效果（这颗音效一半能量已在 10–16 kHz，
    /// 往上抬只会推出听觉上限）；④ 抬地板到 0.30 后仍反馈"远处太小"→ 量出天花板、改近端换算远端（见上）。</para>
    /// <para>方向性照旧交给 HRTF（方位实时可改，见 <see cref="UpdateMarkerAzimuth"/>）。</para></summary>
    public static bool PlayMarkerDedicated(double azimuthDeg, double distMeters)
    {
        int vol = _markerVolume;
        if (vol <= 0) return false;                                   // 静音：连播放器都不占
        EnsureMarkerChannel();
        if (_markerPlayer == null || _hrirs == null) return false;
        var tone = _sampleMarker ?? _pingSharp ?? _ping;              // 没文件 → 合成尖嘀 → 兜底"叮"
        if (tone == null) return false;
        lock (_markerLock)
        {
            try
            {
                _markerProvider = new SpatialPingProvider(_hrirs, tone);
                _markerProvider.ExtraFade = false;                                    // 不叠"越远越闷"那道额外压低（2026-10-09 用户口径：远处也要听得见）
                // 2026-10-12：近端压到 MarkerGainNear（0.85）、远端地板抬到 0.485，见 MarkerGainFloor 的账
                _markerProvider.SetTarget(azimuthDeg, distMeters, MarkerGainFloor, vol / 100.0, MarkerGainNear);
                _markerPlayer.Stop();
                _markerPlayer.Init(_markerProvider);
                _markerPlayer.Play();
                return true;
            }
            catch (Exception ex)
            {
                A11yLog.Error($"[SpatialBeep] 路标声呐 Play 异常: {ex.Message}");
                return false;
            }
        }
    }

    /// <summary>响着的这一声跟方位（玩家转视角/目标在跑时每拍调一次）。
    /// <b>必须带本路自己的地板增益 <see cref="MarkerGainFloor"/> 与压缩系数
    /// <see cref="MarkerGainNear"/></b>：2 参重载那边写死的是三类扫描音的 0.15、而且不压缩，
    /// 走它的话，开播那一下刚按 0.485/0.85 算好的增益会在 33ms 后被这一拍打回 0.15——
    /// 远处的"抬起来"就白抬了（只在开播那一瞬间生效）。
    /// 与 <see cref="UpdateAzimuth"/> 同款：<b>不动 _gainScale</b>，跟方位不会把音量重置回 100%。</summary>
    public static void UpdateMarkerAzimuth(double azimuthDeg, double distMeters)
    {
        lock (_markerLock)
        {
            _markerProvider?.SetTarget(azimuthDeg, distMeters, MarkerGainFloor, MarkerGainNear);
        }
    }

    /// <summary>停路标声呐声道（关掉声呐 / 卸载时调）。</summary>
    public static void StopMarkerDedicated()
    {
        lock (_markerLock)
        {
            try { _markerPlayer?.Stop(); } catch { }
        }
    }

    // ── 攻击预警声道（2026-10-13 用户需求，计划 docs\攻击预警提示音-实施计划.md）────────────────
    //
    // 用途：把"敌人要打你了"这一下"躲"音从共享声道里搬出来——原来它跟三类扫描音、近距叮挤一条
    // （PlayCore 每次开播都 `_player.Stop()`），战斗中一按扫描就把预警音掐掉。现在第四路独立。
    // 音效 1224.wav 由用户提供（原是 0.99 秒的 ogg，实测"开头就是最响的一下、后面 0.6 秒是几乎听不见的
    // 拖尾"，按"要干脆和明显"砍到 0.5 秒）；文件缺失时回退合成"躲"音，保证框架在没素材的机器上照样能听。

    /// <summary>补建攻击预警声道（幂等）。老静态状态经热重载上来时 _dodgePlayer 还不存在，
    /// 不补的话预警音会整个哑掉（"敌人要打我却不响"）。</summary>
    static void EnsureDodgeChannel()
    {
        lock (_dodgeLock)
        {
            if (_dodgePlayer != null) return;
            try { _dodgePlayer?.Stop(); _dodgePlayer?.Dispose(); } catch { }   // 防御性：与上面三条声道同款写法
            try { _dodgePlayer = new WaveOutEvent(); } catch { }
        }
    }

    /// <summary>加载攻击预警音效（可选，<c>1224.wav</c>，放在 mod 目录根）。失败/不存在 → 返回 false，
    /// 播放时自动回退合成"躲"音。<b>独立字段</b>（见上面那段注释，绝不与别的样本共用）。</summary>
    public static bool TryLoadDodgeSample(string path)
    {
        var s = LoadSampleFile(path);
        _sampleDodge = s;
        if (s == null) return false;
        A11yLog.Info($"[SpatialBeep] 攻击预警音效加载完成: {Path.GetFileName(path)}，样本={s.Length}");
        return true;
    }

    /// <summary>攻击预警提示音音量（0~100，默认 50）。由 SettingsRegistry 统一调用（面板/持久化）。</summary>
    public static void SetDodgeVolume(int percent)
    {
        _dodgeVolume = Math.Max(0, Math.Min(100, percent));
    }

    /// <summary>攻击预警专用播放：走 <c>_dodgePlayer</c>，不跟另外三条声道抢。
    /// 返回"是不是真的响了"（音量为 0 / 引擎没就绪 → false）。
    /// <para><b>增益</b>：走 <c>compress</c> 那条路（见 <see cref="DodgeGain"/>），音量条仍是 <c>gainScale</c>；
    /// 但<b>只有 1224.wav 在的时候才抬</b>——回退的合成"躲"音本来就响（实测最差方位已削 4.5 dB），
    /// 再乘 11 倍会削成一片噪声，所以回退时 compress = 1.0（等于老行为，只是换了条声道）。</para>
    /// <para>方向性照旧交给 HRTF；<b>不做方位跟随</b>——老的 PlayDodge 也不跟，本次不动这个行为。</para></summary>
    public static bool PlayDodgeDedicated(double azimuthDeg, double distMeters)
    {
        int vol = _dodgeVolume;
        if (vol <= 0) return false;                                   // 静音：连播放器都不占
        EnsureDodgeChannel();
        if (_dodgePlayer == null || _hrirs == null) return false;
        bool custom = _sampleDodge != null;
        var tone = _sampleDodge ?? _pingDodge;                        // 没音效文件 → 回退合成"躲"音
        if (tone == null) return false;
        double gain = custom ? DodgeGain : 1.0;
        lock (_dodgeLock)
        {
            try
            {
                _dodgeProvider = new SpatialPingProvider(_hrirs, tone);
                // 地板同比例抬高（保持"每米 −6%、远端贴地板的距离"与另三路同形）；
                // 回退合成音那一支的 compress = 1.0，地板就是老行为那个 0.2。
                _dodgeProvider.SetTarget(azimuthDeg, distMeters, custom ? DodgeGainFloor : 0.2, vol / 100.0, gain);
                _dodgePlayer.Stop();
                _dodgePlayer.Init(_dodgeProvider);
                _dodgePlayer.Play();
                return true;
            }
            catch (Exception ex)
            {
                A11yLog.Error($"[SpatialBeep] 攻击预警 Play 异常: {ex.Message}");
                return false;
            }
        }
    }

    /// <summary>停攻击预警声道（卸载 / 热重载时调；不停的话旧程序集还在响）。</summary>
    public static void StopDodgeDedicated()
    {
        lock (_dodgeLock)
        {
            try { _dodgePlayer?.Stop(); } catch { }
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

    /// <summary>路标声呐"远端地板 ÷ 近端满档"的比例（2026-10-12 定，<b>只在路标声呐这一路用</b>）。
    /// 值 = 0.485 ÷ 0.85 ≈ 0.5706，由离线量测的天花板反推而来（账见
    /// <see cref="SpatialBeep.MarkerGainFloor"/> 与 <c>docs\路标声呐-实施计划.md</c> §10.9）。
    /// <b>为什么要有这个比例而不是直接把地板写成 0.485</b>：近端一改，远端要跟着同比例走，
    /// 否则远近落差就不是设计值了；写成一个比例，改一处即可。</summary>
    internal const double MarkerFloorRatio = 0.5706;

    /// <summary>8 米以外那层"越远越闷"的额外衰减开不开（默认开）。
    /// <para><b>它不是什么低通滤波器</b>：<see cref="Read"/> 里只是把它当系数再乘一次
    /// （<c>× (1 − _lp × 0.7)</c>，最高乘 0.615），效果 = 在"每米 −6%"之外又把远处压低一点。
    /// <b>路标声呐这一路把它关掉</b>（2026-10-09 用户口径"远处也要听得见"）：它不改音色，
    /// 等于把"越远越轻"说了第二遍。
    /// <b>2026-10-12 更新数值</b>：本路现在近端 0.85、远端 0.485（<see cref="MarkerFloorRatio"/>），
    /// 远近落差 4.87 dB（含这层的算法下这层关掉是本路的前提，开着会再砍一刀）。
    /// 三类扫描音与路线声呐照旧开着，一个字没动。</para>
    /// <para>与"该路音量倍数"（<c>_gainScale</c>）分开：这个是"整条曲线不平"，与播放中跟方位无关。</para></summary>
    internal bool ExtraFade = true;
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

    /// <summary>带"整条曲线压缩系数"的重载（2026-10-12，<b>只有路标声呐这一路用</b>）：
    /// compress = 近端满档增益，见 <see cref="SetTargetCore"/>。</summary>
    public void SetTarget(double azimuthDeg, double distMeters, double gainMin, double gainScale, double compress)
        => SetTargetCore(azimuthDeg, distMeters, gainMin, gainScale, compress);

    /// <summary>设置目标方位与距离（带地板增益 / 类音量倍数）。<b>响应随距离衰减</b>：
    /// 增益 = <c>1 − (距离−3 米) × 0.06</c>（夹在 <paramref name="gainMin"/> 与 1.0 之间，即每米 −6%），
    /// 8 米以外再叠一层名叫"越远越闷"的<b>额外衰减</b>——注意 <c>_lp</c> <b>不是低通滤波器</b>，
    /// <see cref="Read"/> 里就是把它当系数再乘一次（<c>× (1 − _lp × 0.7)</c>，最高乘 0.615）；
    /// 这一层由 <see cref="ExtraFade"/> 控制（默认开，路标声呐关）。
    /// <para>三类扫描音、路线声呐走的都是这一条；跟方位走的 2 参重载按<b>实时距离</b>重算，
    /// 所以玩家越走越近，同一路声呐自然变响。</para>
    /// <para><b>2026-10-12 新增"整条曲线压缩"</b>（<paramref name="compress"/>，只有路标声呐传）：
    /// 因为这条链路的总增益已经顶到天花板（近端满值 1.00 = 输出 −2.76 dBFS，距 0 dBFS 只剩
    /// 2.76 dB），远端想抬高就必须先把近端按同一比例压下来，否则一动就削波。
    /// 做法 = 原曲线乘一个 &lt;1 的系数、再用同一个地板夹住：<b>形状（每米 −6%、地板位置）完全不变</b>，
    /// 只是整条曲线变矮，于是"远端贴到地板"的距离仍精确落在同一处（15 米，算式见
    /// <see cref="SpatialBeep.MarkerGainFloor"/>）。<b>默认 1.0 = 不做任何压缩，
    /// 三类扫描音与路线声呐照旧一个字不动。</b></para></summary>
    void SetTargetCore(double azimuthDeg, double distMeters, double gainMin, double? gainScale, double compress = 1.0)
    {
        lock (_sync)
        {
            _pendingAz = SpatialBeep.AzToIndex(azimuthDeg);
            double raw = (1.0 - (distMeters - 3.0) * 0.06) * compress;
            _gain = Clamp(raw, gainMin, 1.0 * compress);
            _lp = ExtraFade ? Clamp((distMeters - 8.0) * 0.03, 0.0, 0.55) : 0.0;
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
