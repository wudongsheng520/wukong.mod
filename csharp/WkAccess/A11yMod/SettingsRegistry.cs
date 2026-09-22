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

        // 2026-09-23（用户要求）：**热重载要把设置复位成默认值**，只有游戏重启才读回 WkConfig.json。
        // 原委：M1 接了持久化之后，每次 Init 都用文件里的值把模块字段贴回去，于是 Ctrl+F5 之后
        // 「无敌/隐身/秒怪」这些还是上次留下的开着状态；而接持久化之前热重载 = 全新程序集 = 全部回默认，
        // 用户的肌肉记忆就是拿热重载当"恢复干净状态"用。
        // 判据为什么放 AppDomain 上：mod 与游戏同进程同 AppDomain（要打 Harmony 补丁、直接碰游戏对象），
        // 但**静态字段在热重载时会被重置**（日志实证：16 次构造 = 16 次完整加载 HRIR，从没走过
        // "已就绪就跳过"那条捷径），所以静态标记区分不了"刚开游戏"和"按了 Ctrl+F5"。
        // AppDomain 数据跨程序集重载保留、随进程退出消失 —— 正好是要的语义。
        IsHotReload = TakeHotReloadFlag();

        // 注意：热重载时也照常读文件。不读的话 _values 是空的，之后面板/热键改任何一项，
        // Save() 会把整个文件重写成"只剩这一项"，等于悄悄抹掉用户其他已保存设置。
        WkConfig.Load();

        foreach (var g in _groups)
            foreach (var d in g.Items)
            {
                if (IsHotReload) ResetToDefault(d);   // 热重载：回默认（不动 WkConfig.json）
                else ApplyLoaded(d);                  // 冷启动：应用文件里的值
            }

        if (IsHotReload)
        {
            A11yLog.Info("[SettingsRegistry] 热重载：设置全部复位为默认值（WkConfig.json 未改动）");
            A11yTolk.Speak("Mod 已热重载，设置复位为默认值", interrupt: true, bypassSuppress: true);
        }
        else
        {
            A11yLog.Info("[SettingsRegistry] 冷启动：已应用 WkConfig.json");
        }
    }

    /// <summary>本次 Init 是"热重载（Ctrl+F5）"而不是"游戏刚启动"。</summary>
    public static bool IsHotReload { get; private set; }

    const string InitedKey = "WkAccess.SettingsRegistry.Inited";

    /// <summary>取"这个进程里已经初始化过"的标记：返回 true = 之前 Init 过（= 热重载）。</summary>
    static bool TakeHotReloadFlag()
    {
        try
        {
            bool before = AppDomain.CurrentDomain.GetData(InitedKey) != null;
            AppDomain.CurrentDomain.SetData(InitedKey, true);
            return before;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[SettingsRegistry] 热重载检测失败（按冷启动处理）: {ex.Message}");
            return false;
        }
    }

    /// <summary>复位为默认值（只改模块字段，**不写 WkConfig.json** —— 用户文件保持原样）。</summary>
    static void ResetToDefault(SettingDef d)
    {
        try
        {
            switch (d.Kind)
            {
                case SettingKind.Bool: d.ApplyBool?.Invoke(d.DefaultBool); break;
                case SettingKind.Int: d.ApplyInt?.Invoke(d.DefaultInt); break;
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[SettingsRegistry] 复位默认值失败 {d.Key}: {ex.Message}");
        }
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
