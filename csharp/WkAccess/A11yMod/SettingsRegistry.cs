using WkAccess.A11y;
using WkAccess.BM.Battle;
using WkAccess.BM.Navigation;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod;

public enum SettingKind { Bool, Int, Action }

/// <summary>单条设置元数据：Key、中文名、类型、默认值、读/写回调。唯一真相源（模块字段仍是运行时真值）。</summary>
public sealed class SettingDef
{
    public string Key = "";
    public string Name = "";
    public SettingKind Kind;
    // 开关
    public bool DefaultBool;
    public string OnText = "开";
    public string OffText = "关";
    public Func<bool>? ReadBool;
    public Action<bool>? ApplyBool;
    // 数值
    public int DefaultInt;
    public int Min;
    public int Max;
    public int Step = 1;
    public string Unit = "";      // "秒" / "%"
    public Func<int>? ReadInt;
    public Action<int>? ApplyInt;
    // 动作
    public Action? RunAction;
}

public sealed class SettingGroup
{
    public string Name = "";
    public List<SettingDef> Items = new();
    /// <summary>动态条目提供者：非空时用它（「剧情站点」组的条目 = 当前章节的线路，随章节变）。
    /// 静态组用 Items，两边互斥。</summary>
    public Func<List<SettingDef>>? ItemsProvider;

    /// <summary>本组「回车就直接执行」的动作：非空 = 这一组不是往下钻的列表，而是一个入口/开关。
    /// 目前只有「复查记录」用（2026-09-23 用户要求单开一条主菜单）：首页选中它按回车 → 关面板、开复查门。</summary>
    public Action? EnterAction;

    /// <summary>本组当前的条目列表（静态组直接给 Items，动态组现算）。</summary>
    public List<SettingDef> ResolveItems() => ItemsProvider?.Invoke() ?? Items;
}

/// <summary>
/// 设置注册表：所有设置的元数据 + 唯一"改值"入口。快捷键与设置菜单都从这里改，
/// 改完统一①写模块字段（生效）②写 WkConfig.json（持久化）③播报「名称：值」。
/// </summary>
public static class SettingsRegistry
{
    static readonly List<SettingGroup> _groups = new();

    public static IReadOnlyList<SettingGroup> Groups => _groups;

    // 各条目静态引用（KeyBindings / SettingsMenu 直接用，避免按字符串查找）
    public static SettingDef OneHitKill = null!;
    public static SettingDef LockVitals = null!;
    public static SettingDef Invisible = null!;
    public static SettingDef SummonKeeper = null!;
    public static SettingDef AttackAlert = null!;
    public static SettingDef DamageSpeech = null!;
    public static SettingDef ScanAmbient = null!;
    public static SettingDef Beacon = null!;
    public static SettingDef BeaconInterval = null!;
    // 三类扫描音量（2026-09-23 M2）
    public static SettingDef ScanVolEnemy = null!;
    public static SettingDef ScanVolBuilding = null!;
    public static SettingDef ScanVolInteract = null!;

    /// <summary>「剧情站点」组（不是设置项，是搬进面板的剧情导航入口；条目随当前章节线路变）。</summary>
    public static SettingGroup StoryGroup = null!;

    /// <summary>「复查记录」组（2026-09-23 用户要求单开一条主菜单：不跟战斗设置混在一起）。</summary>
    public static SettingGroup ReviewGroup = null!;

    public static void Init()
    {
        Build();

        // 2026-09-23（用户定稿）：**热重载不复位设置**，冷启动与 Ctrl+F5 走同一条路 ——
        // 先把 WkConfig.json 读进来，再按文件里的值贴回各模块字段。
        //
        // 为什么不需要区分"冷启动"和"热重载"：改设置的唯一入口是 SetBool / SetInt
        // （组合键与面板共用同一条路），它每次都会立刻 Save() 落盘，
        // 所以"内存里的值"和"文件里的值"永远一致 —— 热重载等于照文件再贴一遍，
        // 贴完还是用户最后设定的那个状态，既不会分叉，也没什么可复位的。
        //
        // 历史：2026-09-23 早先曾按用户要求加过"热重载复位为默认值"（用 AppDomain 标记区分两者），
        // 同日用户要求撤掉。想恢复默认值就直接改 / 删 WkConfig.json。
        WkConfig.Load();

        foreach (var g in _groups)
            foreach (var d in g.Items)
                ApplyLoaded(d);

        A11yLog.Info("[SettingsRegistry] 已应用 WkConfig.json（冷启动与热重载同一条路）");
    }

    static void Build()
    {
        // 2026-09-23 M2：不用 `_built` 早退，改成**每次都先清空再重建**——
        // 这样新加的条目（如三类扫描音量）不会因为任何"建过就不再建"的旧标记而注册不上。
        // 重建很便宜（几个对象），且 SettingsMenu 每次都是现读 Groups（不缓存），所以安全。
        _groups.Clear();

        var battle = new SettingGroup { Name = "战斗辅助" };
        var nav = new SettingGroup { Name = "导航辅助" };

        OneHitKill = Bool(battle, "battle.oneHitKill", "秒怪", false,
            () => BattleDamageMonitor.OneHitKillEnabled, BattleDamageMonitor.SetOneHitKill);
        LockVitals = Bool(battle, "battle.lockVitals", "无敌", false,
            () => BattleDamageMonitor.LockVitalsEnabled, BattleDamageMonitor.SetLockVitals);
        Invisible = Bool(battle, "battle.invisible", "隐身", false,
            () => InvisibleMonitor.InvisibleEnabled, InvisibleMonitor.SetInvisible);
        // 群殴模式（2026-09-24 用户需求，A 方案）：开着 = 自己召唤出来的身外身法毛猴不会「时间到」消失，
        // 直到关掉开关（关掉即按游戏自己的消失流程收回）。只按寿命，不改数值、不自动补召。
        // 注意：这里的字段名与本类同名的类会冲突，所以下面的回调写全名 global::WkAccess.BM.Battle.SummonKeeper。
        SummonKeeper = Bool(battle, "battle.summonKeeper", "群殴模式", false,
            () => global::WkAccess.BM.Battle.SummonKeeper.Enabled,
            global::WkAccess.BM.Battle.SummonKeeper.SetEnabled);
        AttackAlert = Bool(battle, "battle.attackAlert", "攻击预警提示音", true,
            () => AttackAlertMonitor.Enabled, AttackAlertMonitor.SetEnabled);
        DamageSpeech = Bool(battle, "battle.damageSpeech", "伤害播报", true,
            () => BattleSpeaker.Enabled, BattleSpeaker.SetEnabled);
        ScanAmbient = Bool(battle, "battle.scanAmbient", "环境生物扫描", false,
            () => EnvironmentScanner.ScanAmbientCreatures, EnvironmentScanner.SetScanAmbient);
        // 复查播报记录**不进面板**（2026-09-23 用户明确要求）：它继续只用 Ctrl+L 一条路，
        // 面板与复查不共享任何状态。原来这里挂过一个"复查播报记录"动作条目，已按用户要求撤掉。

        Beacon = Bool(nav, "nav.beacon", "声呐导航", false,
            () => NavigationBeacon.IsEnabled, NavigationBeacon.SetEnabled);
        BeaconInterval = Int(nav, "nav.beaconInterval", "声呐响铃间隔",
            500, 100, 2000, 100, "秒",
            () => NavigationBeacon.BeaconIntervalMs, NavigationBeacon.SetBeaconIntervalMs);

        // 三类扫描音量（2026-09-23 M2，计划 §5.3）：乘在已有的距离衰减之上，三类互不影响；
        // 调到 0 = 该类彻底静音（其余两类照旧）。
        ScanVolEnemy = Int(nav, "nav.scanVolEnemy", "扫怪音量",
            100, 0, 100, 1, "%",
            () => SpatialBeep.ScanVolumeEnemy, v => SpatialBeep.SetScanVolume(ScanKind.Enemy, v));
        ScanVolBuilding = Int(nav, "nav.scanVolBuilding", "扫建筑音量",
            100, 0, 100, 1, "%",
            () => SpatialBeep.ScanVolumeBuilding, v => SpatialBeep.SetScanVolume(ScanKind.Building, v));
        ScanVolInteract = Int(nav, "nav.scanVolInteract", "扫交互物音量",
            100, 0, 100, 1, "%",
            () => SpatialBeep.ScanVolumeInteract, v => SpatialBeep.SetScanVolume(ScanKind.Interact, v));

        _groups.Add(battle);
        _groups.Add(nav);

        // 「剧情站点」（计划 §2.2 第三组）：条目不是设置项，是当前章节的线路（主线/支线1…），
        // 回车进站点列表 → 回车选「导航／传送」。数据与长按上键那套同源（StoryData.GetLines），
        // 执行也走 NavMenu 同一段代码、同一个剧情锁槽（计划 §2.3①，防两套状态分叉）。
        // **保持第 3 组**（用户已经记住"3 = 剧情站点"，别插队把它的位置挤掉）。
        StoryGroup = new SettingGroup { Name = "剧情站点", ItemsProvider = BuildStoryItems };
        _groups.Add(StoryGroup);

        // 复查播报记录（2026-09-23 用户定稿）：**不跟战斗设置混在一起**，在首页单开一条（第 4 条）。
        // 这一组下面不挂条目 —— 选中它按回车就直接进复查门（EnterAction）。
        // 注意：这里只给它多一个入口，**ReviewMode 本身一个字都没改**（Ctrl+L、↑↓ 口径原样）。
        ReviewGroup = new SettingGroup
        {
            Name = "复查记录",
            EnterAction = () => { SettingsMenu.HandOff(); ReviewMode.Toggle(); },
        };
        _groups.Add(ReviewGroup);
    }

    /// <summary>「剧情站点」组的条目 = 当前章节的线路。空列表 = 判不出章节（不在游戏内/story.json 没加载），
    /// 由设置菜单负责播报"不知道现在在第几章"。</summary>
    static List<SettingDef> BuildStoryItems()
    {
        var list = new List<SettingDef>();
        try
        {
            var chapter = StoryData.GetChapter(StoryData.GetCurrentChapter());
            if (chapter == null) return list;
            foreach (var line in StoryData.GetLines(chapter))
            {
                var captured = line;   // 闭包捕获：别在循环里直接用 line（C# 5+ 其实安全，但明确点）
                list.Add(new SettingDef
                {
                    Key = "story.line",
                    Name = captured.Name,
                    Kind = SettingKind.Action,
                    RunAction = () => SettingsMenu.EnterStations(captured),
                });
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[SettingsRegistry] 剧情线路表构建失败: {ex.Message}");
        }
        return list;
    }

    static SettingDef Bool(SettingGroup g, string key, string name, bool def, Func<bool> read, Action<bool> apply)
    {
        var d = new SettingDef { Key = key, Name = name, Kind = SettingKind.Bool, DefaultBool = def, ReadBool = read, ApplyBool = apply };
        g.Items.Add(d);
        return d;
    }

    static SettingDef Int(SettingGroup g, string key, string name, int def, int min, int max, int step, string unit,
        Func<int> read, Action<int> apply)
    {
        var d = new SettingDef
        {
            Key = key, Name = name, Kind = SettingKind.Int,
            DefaultInt = def, Min = min, Max = max, Step = step, Unit = unit,
            ReadInt = read, ApplyInt = apply,
        };
        g.Items.Add(d);
        return d;
    }

    /// <summary>启动时把持久化值应用到模块（静默，不播报）。</summary>
    static void ApplyLoaded(SettingDef d)
    {
        try
        {
            switch (d.Kind)
            {
                case SettingKind.Bool:
                    if (WkConfig.TryGetBool(d.Key, out var b)) d.ApplyBool?.Invoke(b);
                    break;
                case SettingKind.Int:
                    if (WkConfig.Has(d.Key)) d.ApplyInt?.Invoke(WkConfig.TryGetInt(d.Key, d.DefaultInt));
                    break;
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[SettingsRegistry] 应用配置失败 {d.Key}: {ex.Message}");
        }
    }

    public static bool ReadBool(SettingDef d) => d.ReadBool?.Invoke() ?? d.DefaultBool;
    public static int ReadInt(SettingDef d) => d.ReadInt?.Invoke() ?? d.DefaultInt;

    /// <summary>条目"当前值"显示文本（开/关 或 数值+单位）。</summary>
    public static string ValueText(SettingDef d)
    {
        switch (d.Kind)
        {
            case SettingKind.Bool: return ReadBool(d) ? d.OnText : d.OffText;
            case SettingKind.Int:
                var v = ReadInt(d);
                if (d.Unit == "秒") return (v / 1000.0).ToString("0.#") + " 秒";
                if (d.Unit == "%") return v + "%";
                return v.ToString();
            default: return "";
        }
    }

    /// <summary>统一播报：名称 + 值。</summary>
    public static void SpeakValue(SettingDef d)
    {
        A11yTolk.Speak($"{d.Name}：{ValueText(d)}", interrupt: true, bypassSuppress: true);
    }

    /// <summary>开关切换（快捷键/菜单共用）。</summary>
    public static void ToggleBool(SettingDef d) => SetBool(d, !ReadBool(d));

    public static void SetBool(SettingDef d, bool v)
    {
        d.ApplyBool?.Invoke(v);
        WkConfig.SetBool(d.Key, v);
        A11yLog.Info($"[Settings] {d.Key} = {v}");
        SpeakValue(d);
    }

    public static void SetInt(SettingDef d, int v)
    {
        v = Math.Max(d.Min, Math.Min(d.Max, v));
        d.ApplyInt?.Invoke(v);
        WkConfig.SetInt(d.Key, v);
        A11yLog.Info($"[Settings] {d.Key} = {v}");
        SpeakValue(d);
    }
}
