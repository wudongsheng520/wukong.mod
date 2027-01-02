using UnrealEngine.InputCore;
using WkAccess.A11y;
using WkAccess.BM.Battle;
using WkAccess.BM.Navigation;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod;

public enum SettingKind
{
    Bool,
    Int,
    Action,
    /// <summary>键位：值是一串按键文本（"O键" / "Shift+O键"），按回车进改键态。
    /// 条目自带 <see cref="SettingDef.EditAction"/>，读写由 <c>KeyTable</c> 负责（2026-10-11）。</summary>
    Key,
    /// <summary>循环取值型（2026-10-27 加，「声呐音色」第一个用）：值是一组固定名字（"低沉"/"高亢"），
    /// <b>按回车切到下一种</b>（到最后一种再按绕回第一种），既不是"开/关"两态、也不占左右键。
    /// <para><b>念法与别的条目两样</b>（用户口径）：浏览时念「名字：当前值」（「声呐音色：当前低沉」），
    /// 切换时<b>只念新值那一个词</b>（「高亢」）、不带条目名，并且当场把新音色响一声
    /// ——见 <see cref="SettingsRegistry.CycleNext"/> 与 <see cref="SettingDef.PreviewAction"/>。</para></summary>
    Cycle,
}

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
    /// <summary>启动时（冷启动 / 热重载）把 WkConfig.json 里的值贴回来用的入口（2026-10-01 加）。
    /// 为空则退回 <see cref="ApplyBool"/>。分开的原因：<see cref="ApplyBool"/> 是"用户此刻按了开关"，
    /// 允许附带提示/校验（如大圣模式的"套装齐没齐 / 补丁活没活"）；而启动贴配置时人还在主菜单，
    /// 那些校验的前提不成立，会误报 —— 详见 <c>BM/Battle/DaShengMode.ApplyFromConfig</c> 的注释。</summary>
    public Action<bool>? ApplyBoolFromConfig;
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

    /// <summary>「光标停到本条目上」时自动执行的动作（第 1 层，<see cref="SettingsMenu.AnnounceCurrent"/> 里调）。
    /// 目前只有「查询毛猴数量」用：↑↓ 一停上去就顺口把只数念出来，省一次回车；
    /// 回车那条路（<see cref="RunAction"/>）同时保留，想再查一遍就再按一次。
    /// 与 RunAction 分开是因为发声方式不同：选中即查要**排队**念（接在条目名后面），
    /// 回车要**抢断**念（用户此刻只想听那个数）。</summary>
    public Action? FocusAction;

    /// <summary>改开关前的**否决钩子**（2026-10-24 加，「自动转视角」用）：返回非空 = 这一下不许改，
    /// 返回值就是念给玩家听的那句话。<b>不改模块状态、不落盘、也不念"名称：开/关"</b>
    /// ——"开着却什么都不发生"比"开不成并说清原因"糟得多。
    /// 目前唯一使用者是 <c>nav.autopath</c>：声呐没开时去开它 → 只念「需开启声呐导航」、依旧是关
    /// （用户 2026-10-24 第 4 条口径）。</summary>
    public Func<bool, string?>? VetoSetBool;

    /// <summary>本条目「回车往里钻一层」时提供的明细列表（第 2 层，2026-09-25）：
    /// 非空 = 这一项不是开关/动作，而是一个列表入口（剧情线路 → 站点列表、宝箱分类 → 箱子列表）。
    /// 返回 null = 现在打不开（菜单会念「这一项现在打不开」）。</summary>
    public Func<MenuList?>? DetailProvider;

    /// <summary>第 1 层念条目时附在名字后面的实时值（如「已开 46/49」）。只在
    /// <see cref="Kind"/> 为 Action（没有自己的读写值时）需要；静态文本也行，用 Func 是为了跟着游戏状态变。</summary>
    public Func<string>? ValueProvider;

    /// <summary>键位条目（<see cref="SettingKind.Key"/>）对应的键位表 ID；空 = 不是键位条目。</summary>
    public string KeyId = "";

    // ── 循环取值型（<see cref="SettingKind.Cycle"/>，2026-10-27 加）────────────────────────
    /// <summary>全部取值的名字，顺序就是切换顺序。空数组 = 不是循环条目。
    /// 同一个数组供两处用：浏览时拼「：当前值」、切换时只念其中的那一个词。
    /// <b>名字是给耳朵听的，别写英文缩写</b>（这是 TTS 念出来的那句）。</summary>
    public string[] CycleValues = Array.Empty<string>();
    /// <summary>读当前下标（0 起）。</summary>
    public Func<int>? ReadCycle;
    /// <summary>写下标（0 起）。<b>只负责真改，不负责播报与试听</b>——那两件事在
    /// <see cref="SettingsRegistry.CycleNext"/> 里统一做，免得"切换成功但没声"或"念了却没改"。</summary>
    public Action<int>? ApplyCycle;
    /// <summary>切换后"顺手响一下"的试听钩子：于播报<b>同时</b>触发（2026-10-27 用户口径
    /// 「直接一起响就行」）。目前只有「声呐音色」用，响的是刚切到的那个音色。
    /// 与 <see cref="ApplyCycle"/> 解耦：试听失败/无声也不影响"已经切过去了"这件事。</summary>
    public Action? PreviewAction;

    /// <summary>「光标停在条目上按回车」时进哪个动作（2026-10-11 加）。
    /// 目前只有键位条目用：按回车 = <b>进改键态</b>（等下一个键），见 <c>KeyCapture</c>。
    /// 与 <see cref="RunAction"/> 分开是因为键位的"回车"不是执行一次就完，而是要**进一个状态**。</summary>
    public Action? EditAction;
}

public sealed class SettingGroup
{
    /// <summary>AD659 第 50 项：带子组的上级栏目（如「无障碍提示音」→「战斗」）。叶子组仍只用 Items。</summary>
    public List<SettingGroup> Children = new();
    public string Name = "";
    public List<SettingDef> Items = new();
    /// <summary>递归取本组及所有子组的条目；配置文件贴值必须覆盖子组，不能只遍历最外层 Items。</summary>
    public IEnumerable<SettingDef> AllSettings() => Items.Concat(Children.SelectMany(g => g.AllSettings()));
    /// <summary>动态条目提供者：非空时用它（「剧情站点」组的条目 = 当前章节的线路，随章节变）。
    /// 静态组用 Items，两边互斥。</summary>
    public Func<List<SettingDef>>? ItemsProvider;

    /// <summary>本组「回车就直接执行」的动作：非空 = 这一组不是往下钻的列表，而是一个入口/开关。
    /// 目前只有「复查记录」用（2026-09-23 用户要求单开一条主菜单）：首页选中它按回车 → 关面板、开复查门。</summary>
    public Action? EnterAction;

    /// <summary>动态组条目为空时念的话（如「不知道现在在第几章，没法列剧情站点」）。
    /// 空 = 念通用的「这一组现在是空的」。</summary>
    public string EmptyHint = "";

    /// <summary>第 1 层念条目时**不补**「第几/共几」位置序号（默认补）。2026-10-04 用户要求：
    /// 条目自带的值本身就是"分子/分母"形状的组，补上位置就是两个分数连读
    /// （「三冬虫，0/2 1/4」——前一个是"拿了几个/有几处"，后一个是"第几件/共几件"，
    /// 听着分不出谁是谁），所以那种组翻条目只念「名字 + 值」。
    /// 目前**六个**"概览"组都置真：「本章稀罕材料概览」（"三冬虫，0/2"）、「章节宝箱概览」
    /// （"已开 46/49，还差 3 个"）、「打坐点概览」（只有一条，位置恒为 1/1 = 纯废字）、
    /// 「本章酒类概览」、「本章精魄概览」（"共14个，已获取3个，还差11个"）、
    /// 「本章珍玩概览」（"共10个，已获取3个，还差7个"）。
    /// 第 0 层组名、第 2 层明细、第 3 层动作不受它影响（明细里的数字是条目自己的编号，
    /// 见 <see cref="SettingsMenu"/> 类注释）。</summary>
    public bool HideItemIndex;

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

    // 各条目静态引用（KeyBindings / SettingsMenu 直接用，避免按字符串查找）——
    // 只留"确实有代码在读"的那些句柄。
    // 2026-10-11 清理（两轮）：另有 12 个同款字段
    // （NoSkillCd / ScanAmbient / Beacon / BeaconInterval / ScanVolEnemy / ScanVolBuilding /
    //  ScanVolInteract / Marker / MarkerVolume / KeyFocusFrameSetting / TalentTwinSetting /
    //  ArrowCameraSetting）+ 5 个战斗开关句柄（OneHitKill / LockVitals / Invisible /
    //  AttackAlert / DamageSpeech）都只赋值、全仓没有任何一处读它们（读写设置一律走 SettingGroup
    //  里的条目 + WkConfig 字符串键；这几个名字以前看着"有人用"，其实是日志前缀
    //  "[AttackAlert] "/"[LockVitals] " 和注释里的同名字样命中了），已删；
    // Build() 里对应的 Bool(...)/Int(...) 调用原地保留 —— 登记条目靠的是它的副作用，不靠返回值。
    // 2026-12-11（v1.0.0）：这两个句柄的条目在玩家版不注册，字段跟着一起只留给调试版
    // （全仓没有任何一处读它们，值恒为 null）。
#if !WKA_STABLE
    public static SettingDef SummonKeeper = null!;
    public static SettingDef QueryMonkeys = null!;
#endif
    public static SettingDef DaShengMode = null!;
    public static SettingDef CombatTracker = null!;
    public static SettingDef FollowLock = null!;

    // 2026-10-03 晚（用户定）：**传送预加载不做成开关** —— 它现在是传送机制的一部分，
    // 用户面板里不再多一条；每条传送都预载，"至少等多久"由 TeleportPreloader 按距离算
    // （近距离 2 秒起、越远越久、最多 8 秒；放源失败自动退回老路子）。
    // 见 BM/Navigation/TeleportPreloader.cs。

    /// <summary>「剧情站点」组（不是设置项，是搬进面板的剧情导航入口；条目随当前章节线路变）。</summary>
    public static SettingGroup StoryGroup = null!;

    /// <summary>「复查记录」组（2026-09-23 用户要求单开一条主菜单：不跟战斗设置混在一起）。</summary>
    public static SettingGroup ReviewGroup = null!;

    /// <summary>「章节宝箱概览」组（2026-09-25：本章/战场/特殊三类箱子的开关概览与导航）。</summary>
    public static SettingGroup ChestGroup = null!;

    /// <summary>「本章珍玩概览」组（2026-11-06：这一回有几个珍玩、拿到几个、没拿的那件在哪/怎么拿）。
    /// 条目形状与「本章精魄概览」同款（一条带"共N个，已获取M个，还差K个"，回车进列表）。</summary>
    public static SettingGroup ZhenwanGroup = null!;

    /// <summary>「打坐点概览」组（2026-09-25：这一回有几个打坐点、哪几个还没用过、剩下的在哪）。</summary>
    public static SettingGroup MeditationGroup = null!;

    /// <summary>「本章稀罕材料概览」组（2026-09-27：这一回还有哪些稀罕材料没拿到、在哪拿）。</summary>
    public static SettingGroup RareMaterialGroup = null!;

    /// <summary>「本章酒类概览」组（2026-10-11：酒 2001-2012/2019-2024 与酒食 2301-2329
    /// 这一批单独一组；条目形状与「本章稀罕材料概览」完全一样，只是过滤条件相反）。</summary>
    public static SettingGroup WineGroup = null!;

    /// <summary>「本章精魄概览」组（2026-11-05：这一回有几个精魄、拿到几个、没拿的那一只在哪）。
    /// 条目形状与「本章稀罕材料概览 / 酒类概览」同款（一条带分子/分母，回车进列表）。</summary>
    public static SettingGroup SoulGroup = null!;

    /// <summary>「种子概览」组（2026-12-19：全局 12 种种子、拿到几个、没拿的那颗在哪）。
    /// 条目形状与「本章精魄概览」同款（一条带合计，回车进 12 颗的列表）。</summary>
    public static SettingGroup SeedGroup = null!;

    /// <summary>「界面显示」组（2026-10-02：键盘焦点框实验开关单开一条主菜单）。
    /// <b>2026-12-10 起是「开发版专有」</b>：玩家版（`WKA_STABLE` 且不带 `WKA_DEV_PERF`）整组不注册，
    /// 这四项恒为开（默认值），所以玩家版里本字段<b>一直是 null</b> —— 全仓没有任何一处读它。</summary>
    public static SettingGroup UiGroup = null!;

    /// <summary>「键位设置」组（2026-10-11：玩家自定义 mod 键位；条目 = 键位表里可改的那些键）。</summary>
    public static SettingGroup KeyGroup = null!;

    /// <summary>「片尾报幕」组（2026-11-08 建，2026-11-28 加开关）：**三个条目**——
    /// 第一条是总开关「播报片尾演职表」（<b>默认关</b>），后两条「好结局」「坏结局」回车进该结局
    /// 演职表的段列表（再回车进段里逐条念）。**它是第 13 组、也是最后一组**
    /// （用户要求排在「键位设置」后面）。</summary>
    public static SettingGroup EndCreditsGroup = null!;

    // 2026-10-11 清理：这里原来还有三个句柄——KeyFocusFrameSetting（键盘焦点框，见 KeyFocusFrame）、
    // TalentTwinSetting（修行页键盘焦点，见 KeyFocusReclaim.TwinEnabled）、ArrowCameraSetting
    // （方向键转镜头，见 CameraTurnKeys）——三个都只赋值、全仓没人读（各模块自己读 Enabled 真值），
    // 已删；Build() 里那三行 Bool(...) 原地保留（条目仍照常出现在「界面显示」组里）。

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
            foreach (var d in g.AllSettings())
                ApplyLoaded(d);

#if WKA_STABLE && !WKA_DEV_PERF
        // 玩家版自检（2026-12-10）：「界面显示」整组没有注册（见 Build() 里那段 `#if`），四个模块字段
        // 走自己的默认值 true → 恒为开。这里只留一行日志当证据，改不了任何值（玩家版也没有能改的入口）。
        A11yLog.Info("[SettingsRegistry] 界面显示四项恒开（玩家版无该组、无配置键）："
            + $"焦点框={KeyFocusFrame.Enabled} 修行页键盘焦点={KeyFocusReclaim.TwinEnabled} "
            + $"方向键转镜头={CameraTurnKeys.Enabled} 视角回中={CameraTurnKeys.RecenterEnabled}");
#endif

        // 键位表：配置文件读进来之后贴一次改键值（2026-10-11）。必须在这一步、不在键位表装配那一刻——
        // 装配发生在 WkConfig.Load 之前，那时文件里的值还没读进来。
        KeyConfig.Apply();

        // 自动转视角（2026-10-24）：贴完配置做一次收尾校验——它在「导航辅助」里排在声呐**前面**，
        // 贴值那一刻声呐还是默认值（关），在条目自己的回调里校验会把"两个都开着"的存档误关掉。
        // 这里等全部贴完再看一眼：声呐没开 → 自动转视角本次维持关闭（用户第 3 条口径）。
        AutoPath.SanitizeAfterLoad();

        A11yLog.Info("[SettingsRegistry] 已应用 WkConfig.json（冷启动与热重载同一条路）");
    }

    /// <summary>
    /// AD659 第三批第 50 项的最小 F3 入口：只建「无障碍提示音 → 战斗 → 击杀提示音效」这一条路径。
    /// 条目由独立注册函数 KillCueSettings.Register 登记，沿用 SettingDef.Bool / SettingsRegistry 的
    /// Apply + WkConfig + 播报通道；不含第 41 项的完整声音管理页，不搬动原有「战斗辅助」条目。
    /// </summary>
    static SettingGroup BuildKillCueMenu()
    {
        KillCueSettings.ResetForConfigLoad();
        var combat = new SettingGroup { Name = "战斗", HideItemIndex = true };
        KillCueSettings.Register(combat);
        var sounds = new SettingGroup { Name = "无障碍提示音" };
        sounds.Children.Add(combat);
        return sounds;
    }

    static void Build()
    {
        // 2026-09-23 M2：不用 `_built` 早退，改成**每次都先清空再重建**——
        // 这样新加的条目（如三类扫描音量）不会因为任何"建过就不再建"的旧标记而注册不上。
        // 重建很便宜（几个对象），且 SettingsMenu 每次都是现读 Groups（不缓存），所以安全。
        _groups.Clear();

        var battle = new SettingGroup { Name = "战斗辅助" };
        var nav = new SettingGroup { Name = "导航辅助" };

        // 2026-12-11 **正式版 v1.0.0：四样不花哨的东西不再进玩家版**（用户原话：「正式版的 MOD 不需要
        // 秒怪的功能，其他的可以保留」→ 追加「群殴模式和查询毛猴数量也不要了，正式版不需要这么花哨」
        // → 再追加「隐身这个功能正式版也不需要了」）。
        // 做法仍是**编译期排除**（`#if !WKA_STABLE`）：玩家版与"仅 F4"那一档都没有这四条，
        // 完整调试版照旧保留。删掉这四条后「战斗辅助」由 14 条变 10 条，**后面各条全部前移**
        // （无敌 1 … 跟随锁定怪物 10）——老玩家靠"第几条"记路会错一格，更新日志里已写明。
#if !WKA_STABLE
        Bool(battle, "battle.oneHitKill", "秒怪", false,
            () => BattleDamageMonitor.OneHitKillEnabled, BattleDamageMonitor.SetOneHitKill);
#endif
        Bool(battle, "battle.lockVitals", "无敌", false,
            () => BattleDamageMonitor.LockVitalsEnabled, BattleDamageMonitor.SetLockVitals);
        // 隐身（2026-08-16 用户需求）——**同日追加：正式版也不要了**（「隐身这个功能正式版也不需要了」），
        // 与上面三样同款：`#if !WKA_STABLE` 编译期排除，整个 BM\Battle\InvisibleMonitor.cs 一起不编。
#if !WKA_STABLE
        Bool(battle, "battle.invisible", "隐身", false,
            () => InvisibleMonitor.InvisibleEnabled, InvisibleMonitor.SetInvisible);
#endif
        // 技能无冷却（2026-09-24 用户需求）：**紧跟「隐身」下一行**（几个战斗开关连成一串）。
        // 开着 = 给玩家挂游戏自带的 33 号状态 CancelSkillCD（游戏自己的"取消技能CD"控制台指令就是
        // 给全部玩家角色挂这个状态，判定点 GSSkillCastChecker.CheckCoolDown 头一行就查它）；
        // 关掉 = 摘掉状态，冷却照常。只挂玩家，敌人不受影响。实现见 BM/Battle/SkillCdMonitor.cs。
        Bool(battle, "battle.noSkillCd", "技能无冷却", false,
            () => SkillCdMonitor.Enabled, SkillCdMonitor.SetEnabled);
        // 群殴模式（2026-09-24 用户需求，A 方案）：开着 = 自己召唤出来的身外身法毛猴不会「时间到」消失，
        // 直到关掉开关（关掉即按游戏自己的消失流程收回）。只按寿命，不改数值、不自动补召。
        // 注意：这里的字段名与本类同名的类会冲突，所以下面的回调写全名 global::WkAccess.BM.Battle.SummonKeeper。
        // **2026-12-11 起玩家版（WKA_STABLE）不注册这两条**（连同 BM\Battle\SummonKeeper.cs 整份不编译）。
#if !WKA_STABLE
        SummonKeeper = Bool(battle, "battle.summonKeeper", "群殴模式", false,
            () => global::WkAccess.BM.Battle.SummonKeeper.Enabled,
            global::WkAccess.BM.Battle.SummonKeeper.SetEnabled);
        // 查询毛猴数量（2026-09-24 用户需求）：**紧跟「群殴模式」下一行**——查的就是它的数。
        // 由来：原来想知道"我现在几只"只能按 Ctrl+F5 热重载、靠「已接管N只毛猴」那句反推，
        // 等于拿热重载的副作用当查询用。现在菜单里选中它按回车，当场念出只数。
        // Action 条目：不读值不落盘（WkConfig 里不会多出垃圾键），回车 → SummonKeeper 去游戏线程清点。
        // 名字用动词开头（「查询…」），因为第 1 层里 Action 条目不会额外念"回车执行"这几个字，
        // 名字本身得让人听出"这条是要按回车的"。
        QueryMonkeys = Run(battle, "battle.queryMonkeys", "查询毛猴数量",
            global::WkAccess.BM.Battle.SummonKeeper.QueryCountForMenu);
        // 光标停上去就自动念一遍（省一次回车）；播报接在条目名后面，不抢断。
        QueryMonkeys.FocusAction = global::WkAccess.BM.Battle.SummonKeeper.QueryCountOnFocus;
#endif
        // 大圣模式（2026-10-01 用户需求；方案与实锤见 docs/大圣模式常驻-实施计划.md）：
        // 开着 = 不限地图、不限时长、不查六根，只保留游戏自己那条准入（穿齐 5 件神珍大圣套，含如意金箍棒）。
        // 做法是一个补丁让游戏那个私有的 IsInHGSLevel() 恒回答「是」（A11yMod/Patches/QiTianDaSheng.cs），
        // 开关真值+提示在 BM/Battle/DaShengMode.cs。位置紧跟「查询毛猴数量」（战斗开关连成一串）。
        // 注意：字段名与本类同名的类会冲突，所以回调写全名 global::WkAccess.BM.Battle.DaShengMode。
        DaShengMode = Bool(battle, "battle.daShengMode", "大圣模式", false,
            () => global::WkAccess.BM.Battle.DaShengMode.Enabled,
            global::WkAccess.BM.Battle.DaShengMode.SetEnabled,
            global::WkAccess.BM.Battle.DaShengMode.ApplyFromConfig);
        // 口语与实施计划第 4.4 节一致：念「大圣模式：开启／关闭」（别再自己念一遍，会打架）
        DaShengMode.OnText = "开启";
        DaShengMode.OffText = "关闭";
        // 2026-10-11 清理：这一条与下面「伤害播报」的句柄也删了（同上：只赋值没人读），
        // 名字以前看着"有代码读"，其实是日志前缀 "[AttackAlert] " 命中的。
        Bool(battle, "battle.attackAlert", "攻击预警提示音", true,
            () => AttackAlertMonitor.Enabled, AttackAlertMonitor.SetEnabled);
        // 攻击预警提示音效（2026-12-05 用户需求，原话：「在 MOD 的设置菜单里，攻击预警提示音的下面多出一个
        // 项目，叫：攻击预警提示音效，里面可以选择两个音效，一个叫合成，就是老版本的那个音效，另一个叫自然，
        // 就是现在用的这个」）：
        //   · **自然** = 现在这版 1224.wav（默认）；**合成** = 2026-10-13 换 1224 之前老版本那颗合成"躲"音
        //     （`SpatialBeep._pingDodge`，2026-08-22 起就在代码里、一直当兜底，一个字节没改过）。
        //   · **紧跟在「攻击预警提示音」后面**（读起来就是 开关 → 音色 → 音量，与「导航辅助」组里
        //     「声呐导航 → 声呐音色 → 声呐导航音量」同一形状）；代价是音量条起后面各条序号 +1：
        //     本条 = 第 9；音量 9→10；伤害播报 10→11；环境生物扫描 11→12；战斗追踪 12→13；跟随锁定 13→14。
        //     这是 2026-12-05 用户明确要求的插队，**别当失误改回末尾**（老规矩"新条目加末尾"见下面几处注释）。
        //   · 口径照 2026-10-27「声呐音色」那一版：浏览时念「攻击预警提示音效：当前自然」，回车只念新音色名
        //     （「合成」）并当场响一声；**只换样本**——音量条（battle.attackAlertVolume）、共享声道、
        //     响铃时机一个字不动，所以换音色绝不会把调好的音量弄失效。
        var attackTone = Cycle(battle, "battle.attackAlertTone", "攻击预警提示音效", 0,
            new[] { "自然", "合成" },
            () => SpatialBeep.DodgeTone, SpatialBeep.SetDodgeTone);
        attackTone.PreviewAction = () => SpatialBeep.PlayDodgePreview();
        // 注册时保持在攻击预警音色下方。声音菜单沿用此项，旧配置优先。
        Int(battle, "battle.attackAlertVolume", "攻击预警提示音音量",
            SpatialBeep.DefaultDodgeVolume, 0, 100, 1, "%",
            () => SpatialBeep.DodgeVolume, v => SpatialBeep.SetDodgeVolume(v));
        // 2026-12-13（v1.5.0）：默认值跟着用户实机那套走 —— 他 WkConfig.json 里 `battle.damageSpeech`
        // 是 false（伤害播报太吵，自己关了），这里默认值跟着改成 false。模块字段
        // （BattleSpeaker.Enabled）同步改成 false，因为读不到配置时贴的是字段默认值、不是这个默认值。
        Bool(battle, "battle.damageSpeech", "伤害播报", false,
            () => BattleSpeaker.Enabled, BattleSpeaker.SetEnabled);
        Bool(battle, "battle.scanAmbient", "环境生物扫描", false,
            () => EnvironmentScanner.ScanAmbientCreatures, EnvironmentScanner.SetScanAmbient);
        // 战斗追踪（2026-10-08 用户需求）：**加在最后**（当时第 11 条；2026-10-13 插音量、2026-12-05
        // 再插音色之后现在是第 13 条），前面各条的位置一个不动
        // ——盲人靠"第几条"记路径，插队等于把肌肉记忆全打乱。
        // 开着 = 进战斗且战场上找得到 Boss 时，每 3 秒报一次 Boss 的方位和距离（「灵虚子，右前方，12米」）。
        // 它替代的是 NavMenu 原来那条"锁怪雷达"（2026-10-08 撤）：那条想报方位就必须先锁一只怪，
        // 而一锁怪 mod 就连带起导航；用户要的只是"打 Boss 时自己知道 Boss 在哪"。
        // 本开关只读扫战场，不装锁槽、不起导航、不动锁定状态（"\"/G 那两条按键播报也没碰）。
        // 没做快捷键：不跟"\"、G 抢键，也免得战斗中误触。实现见 BM\Battle\CombatTracker.cs。
        // 注意：这里的字段名与本类同名的类会冲突，所以下面的回调写全名 global::WkAccess.BM.Battle.CombatTracker。
        CombatTracker = Bool(battle, "battle.combatTracker", "战斗追踪", false,
            () => global::WkAccess.BM.Battle.CombatTracker.Enabled,
            global::WkAccess.BM.Battle.CombatTracker.SetEnabled);
        // 跟随锁定怪物（2026-10-27 用户需求；计划与口径定稿 docs\跟随锁定怪物-计划-20261027.md）：
        // **紧跟「战斗追踪」之后**（本组第 14 条；2026-12-05 上面插了「攻击预警提示音效」，从 13 挪到 14），
        // 前面各条的位置一个不动。
        // 开着 = 游戏的原生锁定锁上任何一只活着的敌人就跟住它；游戏把锁拿走了念一句「锁定丢失」，
        // 它一恢复成"能锁"就替玩家把原生锁定挂回去（念「锁定成功」）；玩家自己解的静默收工。
        // 与强行锁定（mod 锁槽 + 带路导航）**完全无关**：不武装它、也不受它影响。
        // **全程不轮询**（用户明确口径）：回锁只由"目标的状态层变化"与"玩家扫到它"两处触发。
        // 开关打开那一刻如果正锁着一只，立刻开始跟。实现见 BM\Battle\FollowLock.cs。
        // 注意：这里的字段名与本类同名的类会冲突，所以回调写全名 global::WkAccess.BM.Battle.FollowLock。
        FollowLock = Bool(battle, "battle.followLock", "跟随锁定怪物", false,
            () => global::WkAccess.BM.Battle.FollowLock.Enabled,
            global::WkAccess.BM.Battle.FollowLock.SetEnabled);
        // 复查播报记录**不进面板**（2026-09-23 用户明确要求）：它继续只用 Ctrl+L 一条路，
        // 面板与复查不共享任何状态。原来这里挂过一个"复查播报记录"动作条目，已按用户要求撤掉。

        // 自动转视角（原名「自动寻路」；2026-10-24 用户需求，计划 docs\自动转视角-实施计划-20261024.md）：
        // **插在「导航辅助」最前面**（用户第 1 条口径：放在「声呐导航」前面、成为第 1 条），
        // 原因也直白——它跟的正是声呐那一声"叮"，读起来是"先有自动转视角，再是声呐"。
        // 代价是本组后面五条的序号整体后移一位（声呐导航变第 2 条）；用户知情并接受。
        // 三条规矩：① 声呐是前提（声呐没开时它处于关的状态）；② 硬开 → 只念「需开启声呐导航」、
        // 依旧是关（走 VetoSetBool，不落盘）；③ 声呐关掉 → 它跟着关，要玩家再手动开一次
        // （在 NavigationBeacon.SetEnabled 里联动，见 AutoPath.OnBeaconChanged）。
        // **2026-10-25 改名**：显示名从「自动寻路」改成「自动转视角」——它只转镜头、不走路，
        // 叫"寻路"会被当成自动走路。**配置键 nav.autopath 不动**，老存档里的开关值继续有效。
        var autoPath = Bool(nav, "nav.autopath", "自动转视角", true,
            () => AutoPath.Enabled, on => AutoPath.SetEnabled(on),
            AutoPath.SetEnabledFromConfig);
        autoPath.VetoSetBool = on => (on && !AutoPath.CanEnable) ? "需开启声呐导航" : null;

        // 2026-12-13（v1.5.0）：默认值改成 true（用户实机那条是开的，导航一进游戏就有声呐）。
        // 模块字段 NavigationBeacon._enabled 同步改成 true。
        Bool(nav, "nav.beacon", "声呐导航", true,
            () => NavigationBeacon.IsEnabled, NavigationBeacon.SetEnabled);

        // 声呐音色（2026-10-27 用户需求）：两种音色自己切——「低沉」= 现在这版「扫建筑」闷咚（默认），
        // 「高亢」= 2026-10-23 之前那版 ypdh.wav（老玩家点名要回来）。
        // 为什么要有：玩家反馈里两头都有——一些老玩家喜欢以前那个高亢的；另一些要直播黑猴，
        // 嫌以前那个太吵。所以两种都留着、自己切，而不是替谁做决定。
        // 口径（用户逐条确认）：
        //   ① **紧跟在「声呐导航」后面**（用户原话"就在声呐导航后面"），成为本组第 3 条；
        //      代价是音量/间隔/三条扫描音量/路标声呐那几条的序号各 +1，用户知情并接受。
        //   ② 浏览时念「声呐音色：当前低沉」，回车切到另一种、**只念新音色名**（「高亢」）并同时响一声。
        //   ③ **只管「声呐导航」这一路**：路标声呐（lubiao.wav）一个字不动——它是主动扫才响几声，
        //      跟"一直响、嫌吵"不是一回事，混用只会听混。
        //   ④ 「声呐导航」关着也能切、也能试听（音色是纯偏好，不依赖声呐开着）；切完立刻落盘。
        //   ⑤ **就两种，按一下切过去、再按一下切回来**。
        //   ⚠ 切换只换"喂给播放器的那份样本"，音量系数（nav.beaconVolume）与响铃间隔（nav.beaconInterval）
        //     都在这份样本之外（SpatialBeep.PlaySampleDedicated / NavigationBeacon.Update），
        //     所以换音色绝不会把这两条调好的设置弄失效——这正是用户特别点出的那个坑。
        var beaconTone = Cycle(nav, "nav.beaconTone", "声呐音色", 0,
            new[] { "低沉", "高亢" },
            () => NavigationBeacon.BeaconTone, NavigationBeacon.SetBeaconTone);
        beaconTone.PreviewAction = () => SpatialBeep.PlayBeaconPreview();

        // 声呐导航音量（2026-10-23 用户要求补）：这一路此前**没有**音量条，只有写死的距离地板 0.14
        // ——玩家嫌吵只能整个关掉。现在补上，口径与后面几条音量完全一致：0~100、乘在距离衰减之上、
        // 0 = 彻底静音（此时连声道都不占）。
        // **位置按用户 2026-10-23 拍板紧跟在「声呐导航」后面**（开关 → 音量 → 响铃间隔，读起来顺）：
        // 这是对"新条目一律追加在组尾"那条老规矩的一次**有意破例**，代价是后面五条的序号各 +1
        // （扫怪/扫建筑/扫交互物音量、路标声呐、路标声呐音量）。用户知情并接受。
        // 2026-10-27：「声呐音色」又插进了开关与它之间（成为第 3 条），这里变第 4 条，用户当次拍板。
        Int(nav, "nav.beaconVolume", "声呐导航音量",
            100, 0, 100, 1, "%",
            () => NavigationBeacon.BeaconVolume, NavigationBeacon.SetBeaconVolume);
        Int(nav, "nav.beaconInterval", "声呐响铃间隔",
            500, 100, 2000, 100, "秒",
            () => NavigationBeacon.BeaconIntervalMs, NavigationBeacon.SetBeaconIntervalMs);

        // 三类扫描音量（2026-09-23 M2，计划 §5.3）：乘在已有的距离衰减之上，三类互不影响；
        // 调到 0 = 该类彻底静音（其余两类照旧）。
        Int(nav, "nav.scanVolEnemy", "扫怪音量",
            50, 0, 100, 1, "%",
            () => SpatialBeep.ScanVolumeEnemy, v => SpatialBeep.SetScanVolume(ScanKind.Enemy, v));
        Int(nav, "nav.scanVolBuilding", "扫建筑音量",
            50, 0, 100, 1, "%",
            () => SpatialBeep.ScanVolumeBuilding, v => SpatialBeep.SetScanVolume(ScanKind.Building, v));
        Int(nav, "nav.scanVolInteract", "扫交互物音量",
            50, 0, 100, 1, "%",
            () => SpatialBeep.ScanVolumeInteract, v => SpatialBeep.SetScanVolume(ScanKind.Interact, v));

        // 路标声呐（2026-10-09 用户需求，设计与逐条口径见 docs/路标声呐-实施计划.md）：
        // 把"刚扫到的那个目标"挂上声呐——不锁定、不规划路线，只是那个目标身上持续响方位声，
        // 节拍随距离（≤3 米 0.3 秒/声，远端 1 秒/声）。**加在「导航辅助」组最后两条**，
        // 前面五条（声呐导航 / 声呐响铃间隔 / 三个扫描音量）位置一个不动 —— 盲人靠"第几条"
        // 记路径，插队等于把肌肉记忆全打乱。
        //   ① 总开关 nav.marker：**默认关**（用户口径）。关着时退格/手柄 LT 照旧走原来的路，
        //      这一路整个不工作；开着时退格/LT 才是"暂时开关"（运行时状态，不落盘）。
        //   ② 音量 nav.markerVolume：0~100 默认 100。**与三条扫描音量同款**——乘在距离衰减之上的
        //      系数：这一路响度照旧随距离衰减（每米 −6%）。这一天这条口径改了三回：先按实机
        //      "远距离听不清"改成远近一样响（`SetTargetFlat`）→ 玩家反馈「音量随距离衰减是空间感的
        //      一大因素」→ **整支撤掉、改回衰减曲线** → 用户再提议"把音效调尖点好让远处听见"
        //      （量下来是反效果：这颗音效一半能量已在 10–16 kHz）→ 最终改成**抬最轻档 0.15→0.30
        //      ＋不叠"越远越闷"那道额外压低**（两处都在 SpatialBeep 里，只影响这一路：
        //      8 米以内一字未变，150 米外响 3.3 倍，远近落差仍在）。
        //      用户明确**不要"响铃间隔"那一条**：节拍是算出来的（随距离），不是设的。
        // 2026-12-13（v1.5.0）：默认值改成 true（用户实机那条是开的；临时开关仍要玩家自己按退格/LT）。
        // 模块字段 WaypointSonar.Enabled 同步改成 true。
        Bool(nav, "nav.marker", "路标声呐", true,
            () => WaypointSonar.Enabled, WaypointSonar.SetEnabled);
        Int(nav, "nav.markerVolume", "路标声呐音量",
            100, 0, 100, 1, "%",
            () => WaypointSonar.Volume, WaypointSonar.SetVolume);

        // 简易交互（2026-12-12 建为"宝箱任意角度交互"，2026-12-13 用户要求扩到建筑/交互物并改名）：
        // 走近任何一个交互物（进它自己的可激活区）就把这只物件的交互判定角度改成 360°
        // （宝箱/棺材原本 120°、土地庙 150°、门 180°），之后走到够得着的地方任何方向都能按。
        // **距离判定一个字不动**——路线本来就能把人领到物件边，卡人的是"正对"。
        // 关掉当场把原角度写回去，不用重启游戏。
        // 配置 ID 保持 nav.chestReach（v1.5.0 已发布，改 ID 会让玩家存过的"关"失效）。
        // **加在「导航辅助」组最后一条**（新条目追加在组尾，不动前面任何一条的序号）。
        Bool(nav, "nav.chestReach", "简易交互", true,
            () => SimpleInteract.Enabled, SimpleInteract.SetEnabled);

        // 第59项：三类主动扫描距离。追加在导航辅助组尾，旧条目序号不动；
        // 只登记三个 Cycle，不在这个共用入口发起任何扫描或读取玩家输入。
        ScanRadiusSettings.Register(nav);

        // 2026-10-03 晚（用户定）：传送预加载**不做成设置项**——它已经是传送机制的一部分，
        // 「导航辅助」组里不再多一条。**每条传送都预载**（2026-10-10 用户改：不再"远距才预载、
        // 近距跳过"——"距离近"不等于"地在那儿"），"至少等多久"由 TeleportPreloader 按距离算
        // （近距离 2 秒起、越远越久、最多 8 秒）；放源失败自动退回老路子、异常自动兜底撤源。
        // 前一天那轮"传送预加载探针"的实机数据就是它的依据：放源确实能把 4 公里外那一片地拉起来
        // （一次最多 180 块），而撤源会把它卸回去，所以顺序必须是"先加载、再搬人、落地后才撤"。
        // 实现见 BM/Navigation/TeleportPreloader.cs。

        _groups.Add(battle);
        _groups.Add(nav);
        // AD659 第 50 项：只加这一个带子组的新顶层栏目，排在原首页“战斗辅助/导航辅助”之后，
        // 原各组的相对顺序不动。后续第 41 项可在此栏目下继续复用 KillCueSettings.Register 的稳定键。
        var soundRoot = BuildKillCueMenu();
        _groups.Add(soundRoot);
        // AD659 第41项：在第三批同一根下补全导航/战斗/剧情。先建最小根再由本组注册；旧键对象与值原样沿用。
        SoundMenuSettings.Populate(soundRoot, battle, nav);

        // 「剧情站点」（计划 §2.2 第三组）：条目不是设置项，是当前章节的线路（主线/支线1…），
        // 回车进站点列表 → 回车选「导航／传送」。数据与长按上键那套同源（StoryData.GetLines），
        // 执行也走 NavMenu 同一段代码、同一个剧情锁槽（计划 §2.3①，防两套状态分叉）。
        // **保持第 4 组**（用户已经记住"剧情站点"这一组，别把它挤到别处去；
        // 2026-10-11 「键位设置」插到最前后，它的编号由 3 变 4，相对顺序没动）。
        StoryGroup = new SettingGroup
        {
            Name = "剧情站点",
            ItemsProvider = BuildStoryItems,
            EmptyHint = "不知道现在在第几章，没法列剧情站点",
        };
        _groups.Add(StoryGroup);

        // 复查播报记录（2026-09-23 用户定稿）：**不跟战斗设置混在一起**，在首页单开一条（第 5 组）。
        // 这一组下面不挂条目 —— 选中它按回车就直接进复查门（EnterAction）。
        // 注意：这里只给它多一个入口，**ReviewMode 本身一个字都没改**（Ctrl+L、↑↓ 口径原样）。
        ReviewGroup = new SettingGroup
        {
            Name = "复查记录",
            EnterAction = () => { SettingsMenu.HandOff(); ReviewMode.Toggle(); },
        };
        _groups.Add(ReviewGroup);

        // 「章节宝箱概览」（2026-09-25 用户需求）：这一回还剩几个箱子没开、剩下的在哪。
        // **加在最后（第 5 条）**，不动前面四条的位置——盲人靠"第几条"记路径，插队等于把肌肉记忆全打乱。
        // 条目 = 三个分类（本章宝箱／战场宝箱／特殊宝箱），回车进箱子列表 → 回车「导航／传送」。
        // 数据与右键扫描同源同口径（EnvironmentScanner.IsInteractDone：持久状态 1/3 = 已开），
        // 所以概览说"已开"的箱子，右键扫描一定会念【已激活】，不会互相打架（详见 ChestOverview 类注释）。
        ChestGroup = new SettingGroup
        {
            Name = "章节宝箱概览",
            ItemsProvider = BuildChestItems,
            EmptyHint = "现在列不出宝箱概览（不在游戏里，或者宝箱清单没装上）",
            // 条目自带的值已经是"已开 46/49，还差 3 个"，后面再跟"1/3"就是两个分数连读。
            HideItemIndex = true,
        };
        _groups.Add(ChestGroup);

        // 「本章珍玩概览」（2026-11-06 用户需求，原话：「我想在 MOD 设置菜单里开一栏本章珍丸概览……
        // 本章珍玩概览放到本章宝箱概览后面，然后玩家回车点进去，就会听到本章一共几个珍玩，
        // 已经获取了几个，还差几个，然后再点进下一级，就是本章的珍玩条目……
        // 我要调整的是对于那些没办法导航的，玩家回车点进这个珍玩条目的时候该说什么而已」）。
        // ★ **位置是用户明确指定的**：紧挨「章节宝箱概览」下一行。
        //   【代价，别当成失误】仓库老规矩是"新组一律加在最后一位、不动前面组的编号"（盲人靠
        //   "第几条"记路径）。这一组插队会让**它后面的组全部往后挪一号**（打坐点 6→7、稀罕材料 7→8、
        //   酒类 8→9、精魄 9→10、界面显示 10→11、键位设置 11→12）——这是用户 2026-11-06 的明确选择
        //   （珍玩和宝箱都是"这一回捡了哪些"，放一起才好找），与 2026-10-11 酒类、2026-11-05 精魄
        //   两次插队同一性质，**不是漏看了老规矩**，别被后人当失误改回去。
        // 第 1 层 = 一条「本章珍玩，共N个，已获取M个，还差K个」；第 2 层 = 本章珍玩列表
        // （未获取在前、本图在前、近→远）；26 件可导航（boss13/宝箱11/商店2）、14 件只给一句提示
        // （概率刷怪8/特殊条件2/连战3/豪华版1）。数据 = 随 mod 打包的 zhenwan-overview.tsv，
        // 判据见 ZhenwanOverview 类注释。
        ZhenwanGroup = new SettingGroup
        {
            Name = "本章珍玩概览",
            ItemsProvider = BuildZhenwanItems,
            EmptyHint = "现在列不出珍玩概览（不在游戏里，或者珍玩清单没装上）",
            // 条目自带的值就是"共N个，已获取M个，还差K个"，再补"1/1"纯属噪音（同其它概览组）。
            HideItemIndex = true,
        };
        _groups.Add(ZhenwanGroup);

        // 「打坐点概览」（2026-09-25 用户需求）：这一回有几个打坐点、哪几个还没用过（还能领灵光点）、在哪儿。
        // **加在最后（第 6 条）**，同样不动前面五条的位置。条目只有一个（打坐点不分"本章/战场/特殊"），
        // 回车进列表 → 回车「导航／传送」。数据现读游戏自己的打坐点表，状态读存档名单（详见 MeditationOverview 类注释）。
        MeditationGroup = new SettingGroup
        {
            Name = "打坐点概览",
            ItemsProvider = BuildMeditationItems,
            EmptyHint = "现在列不出打坐点（不在游戏里，或者判不出第几回）",
            // 只有一条，位置恒为"1/1"= 纯废字（同上，2026-10-04 用户要求）。
            HideItemIndex = true,
        };
        _groups.Add(MeditationGroup);

        // 「本章稀罕材料概览」（2026-09-27 用户需求）：这一回还有哪些稀罕材料没拿到、在哪拿。
        // **加在最后（第 7 条）**，不动前面六条的位置——盲人靠"第几条"记路径。
        // 第 1 层 = 材料列表（每件带"已拿到/本章共几处"）；第 2 层 = 该材料本章的来源（未获取在前）。
        // 数据 = 随 mod 打包的 rare-materials.tsv（离线对账出来的清单）；状态判据见 RareMaterialOverview 类注释。
        // 2026-10-11：**酒与酒食（2001-2012/2019-2024/2301-2329）从这一组挪进下一行的
        // 「本章酒类概览」**（过滤条件见 IsWineOrFoodItem）——同一件东西不许两组各念一遍。
        RareMaterialGroup = new SettingGroup
        {
            Name = "本章稀罕材料概览",
            ItemsProvider = BuildRareMaterialItems,
            EmptyHint = "现在列不出稀罕材料（不在游戏里，或者材料清单没装上）",
            // 本组条目自带的值就是"分子/分母"（「三冬虫，0/2」= 本章拿了 0 处/共 2 处），
            // 再补位置序号会变成两个分数连读，2026-10-04 用户要求这一组不要序号。
            HideItemIndex = true,
        };
        _groups.Add(RareMaterialGroup);

        // 「本章酒类概览」（2026-10-11 用户需求）：这一回有哪些酒/酒食、拿到没有、在哪拿
        // （17 件带坐标 → 条目旁「××附近」+ 回车「导航/传送」；其余 22 件 → 回车只念一句）。
        // ★ **位置是用户明确指定的**：插在「本章稀罕材料概览」的下一行。
        //   【代价，别当成失误】仓库老规矩是"新组一律加在最后一位，不动前面组的编号"（盲人靠
        //   "第几条"记路径，见「章节宝箱概览」「打坐点概览」「界面显示」几处的注释）。这一组插队
        //   会让**它后面的所有组往后挪一号**（界面显示 8→9、键位设置 9→10）——这是用户 2026-10-11
        //   的明确选择（酒/酒食与稀罕材料是同一类"本章收集进度"，放一起才好找），不是漏看了老规矩。
        // 条目形状与「本章稀罕材料概览」一模一样（同一个 ItemsProvider 工厂，过滤条件相反），
        // 第 2 层也共用 BuildRareSourceList（动作按 kind 分流，见那里）。
        WineGroup = new SettingGroup
        {
            Name = "本章酒类概览",
            ItemsProvider = BuildWineItems,
            EmptyHint = "现在列不出酒类概览（不在游戏里，或者材料清单没装上）",
            HideItemIndex = true,
        };
        _groups.Add(WineGroup);

        // 「本章精魄概览」（2026-11-05 用户需求，原话：「MOD 设置菜单里酒类概览后面弄一个章节精魄概览，
        // 回车后看到本张共几个，获取了几个，还差几个…我回车点进去，看到本章的精魄列表，未获取的在上面，
        // 已经获取的在下面，每个精魄都有准确坐标，我选中一个精魄后，回车弹出导航和传送选项」）。
        // ★ **位置是用户明确指定的**：紧挨「本章酒类概览」下一行（同 2026-10-11 酒类那次插队，
        //   代价是**它后面的组再往后挪一号**：界面显示 9→10、键位设置 10→11）。用户已知情。
        // 第 1 层 = 一条「本章精魄，共N个，已获取M个，还差K个」；第 2 层 = 本章精魄列表
        // （未获取在前、本图在前、近→远），每条「名字，××附近，方位，距离，未获取」+「导航/传送」。
        // 数据 = 随 mod 打包的 soul-overview.tsv（54 行，一精魄一条坐标），判据见 SoulOverview 类注释。
        SoulGroup = new SettingGroup
        {
            Name = "本章精魄概览",
            ItemsProvider = BuildSoulItems,
            EmptyHint = "现在列不出精魄概览（不在游戏里，或者精魄清单没装上）",
            // 条目自带的值就是"共N个，已获取M个，还差K个"，再补"1/1"纯属噪音（同前三个概览组）。
            HideItemIndex = true,
        };
        _groups.Add(SoulGroup);

        // 「种子概览」（2026-12-19 用户需求，原话：「MOD 设置菜单里给种子弄一个概览，
        // 跟本章精魄概览一模一样」）。**位置是用户明确指定的**：紧跟「本章精魄概览」下一行。
        // 它与精魄概览最大的不同：**全局 12 种**，不按当前回目过滤。
        // 第 1 层 = 一条「种子，共12个，已获取M个，还差K个」；第 2 层 = 12 颗种子列表
        // （未获取在前、本图在前、近→远），每条「种子名，第X回，××附近，方位，距离，未获取」+「导航/传送」。
        // 已获取的行只念「已获取」，不挂动作（底层仍保留与精魄同款的已获取拦截）。
        // 数据 = 随 mod 打包的 seed-overview.tsv（12 行，一种子一条坐标），判据见 SeedOverview 类注释。
        // 插队代价（与酒类、精魄两次相同）：它后面的组各往后挪一号
        // （界面显示 11→12、键位设置 12→13、片尾报幕 13→14）。用户已知情。
        SeedGroup = new SettingGroup
        {
            Name = "种子概览",
            ItemsProvider = BuildSeedItems,
            EmptyHint = "现在列不出种子概览（不在游戏里，或者种子清单没装上）",
            // 条目自带的值就是"共N个，已获取M个，还差K个"，再补"1/1"纯属噪音（同前几个概览组）。
            HideItemIndex = true,
        };
        _groups.Add(SeedGroup);

        // 「界面显示」（2026-10-02 用户实验：键盘方向键能不能像手柄那样看见焦点框）。
        // **加在最后（第 8 条）**，不动前面七条的位置——盲人靠"第几条"记路径。
        // 默认开（2026-10-03 实机确认可用后按用户要求从"默认关"改成"默认开"）：
        // 关掉时这条链一个字节都不改，行为与加它之前完全一致（可随时对比开关前后）。
        // 这一个开关管三半：① 焦点外观（键盘焦点框）；② 键盘引擎焦点回推（返回页面后
        // "得碰一下手柄才能接着走"的那个坑）；③ 修行页双树翻译与方向键落点桥接
        // （②③ 见 A11yMod/KeyFocusReclaim.cs、A11yMod/Patches/TalentNavBridge.cs）。
        // 机制、风险边界（只改运行期显示属性/只推一次引擎焦点，不碰文件/存档）
        // 见 A11yMod/KeyFocusFrame.cs 与 A11yMod/KeyFocusReclaim.cs 的类注释。
        // 2026-12-10 **正式发布：玩家版（-p:Stable=true）整组不注册**（用户原话：「玩家不需要看到这个
        // 界面设置的菜单栏，这些开关本来也应该保持开启的状态」→ 定稿：菜单栏移除、开关也不要，
        // 这四项恒为开）。因为**四个模块字段的默认值本来就是 true**（KeyFocusFrame.Enabled /
        // KeyFocusReclaim.TwinEnabled / CameraTurnKeys.Enabled / RecenterEnabled），删掉条目只等于
        // "关不掉"，行为与以前全开时逐条相同 —— 功能代码一行没改，`if (!Enabled) return;` 那些守卫
        // 只是恒不触发。
        // **配置键也跟着没了**：不注册就不会被 ApplyLoaded 读到（那一层只遍历已注册条目），
        // 所以玩家从开发版换回稳定版时，WkConfig.json 里残留的 ui.* 一律被当未知键忽略，改不动这四项。
        // 为什么用 `|| WKA_DEV_PERF`：`-p:DevPerf=true`（开发版·仅性能录制）**同时也定义 WKA_STABLE**，
        // 只写 `#if !WKA_STABLE` 会把自己那个包的菜单也削掉；完整调试版不带 WKA_STABLE，同样保留。
#if !WKA_STABLE || WKA_DEV_PERF
        UiGroup = new SettingGroup { Name = "界面显示" };
        Bool(UiGroup, "ui.keyFocusFrame", "键盘焦点框", true,
            () => KeyFocusFrame.Enabled, KeyFocusFrame.SetEnabled);
        // 「修行页键盘焦点」（2026-10-03）：修行页 GP/KB 双树的孪生翻译 + 键盘侧方向键注册，
        // 默认开着（父开关关着时它没作用）。
        // 单独一条是为了万一这页还有怪状态，能在设置菜单里一句话关掉这一页的处理，别的页面不受影响。
        Bool(UiGroup, "ui.talentTwin", "修行页键盘焦点", true,
            () => KeyFocusReclaim.TwinEnabled, KeyFocusReclaim.SetTwinEnabled);
        // 「方向键转镜头」（2026-10-04 用户需求）：游戏内战斗主界面里 ←→ = 左右转镜头、↑↓ = 抬头低头，
        // 按住连续转、松手就停（机制、守卫、排查判据见 A11yMod/CameraTurnKeys.cs 的类注释）。
        // 单开一条是为了万一它在某个页面里乱转，能在菜单里一句话关掉（关掉即"方向键在游戏里什么也不做"，
        // 与加这个功能之前完全一致）。放在「界面显示」这一组（该组里两条也都是键盘/输入相关的）。
        Bool(UiGroup, "ui.arrowCamera", "方向键转镜头", true,
            () => CameraTurnKeys.Enabled, CameraTurnKeys.SetEnabled);
        // 「视角回中」（2026-10-23 用户需求）：游戏内按分号键，把镜头转回"角色正前方 + 游戏默认俯仰"，
        // 约 0.4 秒滑过去；游戏原生锁定着怪时不回中，只念一句「原生锁定中」
        // （机制、锁定判据、缓出曲线、实机排查判据见 A11yMod/CameraTurnKeys.cs 的 RequestRecenter）。
        // 单开一条、与「方向键转镜头」并列，理由同上一行：两件事各自都能一句话关掉；
        // 加在这一组**末尾**（新条目一律加在最后，不动上面三条的位置——盲人靠"第几条"记路径）。
        Bool(UiGroup, "ui.cameraRecenter", "视角回中", true,
            () => CameraTurnKeys.RecenterEnabled, CameraTurnKeys.SetRecenterEnabled);

        _groups.Add(UiGroup);
#endif

        // ── 「键位设置」= 最后一条（2026-10-11 用户要求挪到最后；计划见 docs/键位自定义-实施计划.md）──
        // 【位置沿革】它 2026-10-11 加进来时插在**最前面**（当时的理由：改键是装完 mod 第一件想干的事，
        // 且这一组新、没有肌肉记忆负担）——代价是全部老编号整体后移一位，而盲人是靠"第几条"记路径的。
        // 用户随后要求「那个键位设置放到最后」：改键是**低频**操作，没必要占第一条；放最后就等于
        // 前面八组的编号（战斗辅助 1 … 界面显示 8）一个不动，老肌肉记忆全部保住，键位设置 = 第 9 条。
        // 单开一组、不塞进「界面显示」（用户 2026-10-11 定稿）；条目 = 键位表里"玩家可改"的那些
        // 键，条目上按回车进改键态（KeyCapture），最后一条是「键位恢复默认」。
        KeyGroup = new SettingGroup
        {
            Name = "键位设置",
            ItemsProvider = BuildKeyItems,
            // 那些条都是"名字 + 当前键"，再补一个"1/N"的位置序号纯属噪音（用户 2026-10-11 口径：从简）。
            HideItemIndex = true,
        };
        // AD659-06 最后一步独立补丁：保留 KeyGroup 对象供回退，但不再挂到 F3 可见分组。

        // ── 「片尾报幕」= 最后一组（2026-11-08 用户要求：排在「键位设置」后面）──
        // 第一条是**总开关**（2026-11-28 用户要求）：默认关 —— 片尾一出来不再自动念，
        // 想听的人自己打开（用户原话：「默认是关的，只有玩家主动打开才能播报片尾的演职表」）。
        // 放在最上面、在两条浏览入口之前：这一组一进来第一声就是它，不用先翻过两个结局。
        // 值落盘 <c>credits.announce</c>；关着时 `EndCreditsAnnouncer` 连定时器都不挂。
        // 后两条「好结局」「坏结局」回车进段列表（设置菜单第 2 层），再回车进段里逐条念（第 4 层）。
        // 数据是游戏内存里那份演职表（UIEndCredits.DataHelper，启动时两份都预载），不随包带 json。
        EndCreditsGroup = new SettingGroup
        {
            Name = "片尾报幕",
            // 段列表里每段自带"第几段/几条"，再补"1/2"的位置序号纯属噪音（同「键位设置」组的处理）
            HideItemIndex = true,
        };
        Bool(EndCreditsGroup, "credits.announce", "播报片尾演职表", false,
            () => EndCreditsAnnouncer.Enabled, EndCreditsAnnouncer.SetEnabled);
        EndCreditsGroup.Items.Add(new SettingDef
        {
            Key = "credits.good",
            Name = "好结局",
            Kind = SettingKind.Action,
            DetailProvider = () => BuildEndCreditsList(EndCreditsEnding.Good),
        });
        EndCreditsGroup.Items.Add(new SettingDef
        {
            Key = "credits.bad",
            Name = "坏结局",
            Kind = SettingKind.Action,
            DetailProvider = () => BuildEndCreditsList(EndCreditsEnding.Bad),
        });
        _groups.Add(EndCreditsGroup);

        var captions = new SettingGroup { Name = "字幕与口述", HideItemIndex = true };
        CaptionSettings.Register(captions);
        NarrationSettings.Register(captions);
        NarrationFeedbackSettings.Register(captions);
        _groups.Add(captions);
        _groups.Add(Loot.RewardOptions.CreateGroup());
    }

    /// <summary>「片尾报幕」的段列表（设置菜单第 2 层）：每段一行，回车进段里逐条念。
    /// 读不到数据返回 null（菜单会念「这一项现在打不开」）。</summary>
    static MenuList? BuildEndCreditsList(EndCreditsEnding ending)
    {
        var sections = EndCreditsCatalog.ForEnding(ending);
        if (sections == null || sections.Count == 0) return null;

        var list = new MenuList
        {
            Title = "片尾报幕，" + EndCreditsCatalog.NameOf(ending),
            Header = $"共 {sections.Count} 段",
        };
        for (int i = 0; i < sections.Count; i++)
        {
            var s = sections[i];
            int no = i + 1;
            string title = string.IsNullOrWhiteSpace(s.Title) ? "（无标题）" : s.Title;
            list.Items.Add(new MenuListItem
            {
                // 第 2 层照明细列表的老格式：编号在前（"6、浮屠界-下层"同款）
                Text = () => s.Lines.Count > 0
                    ? $"{no}、{title}，{s.Lines.Count} 条"
                    : $"{no}、{title}",
                // 有名单的段才让往里钻；「演 出」这种屏上标注行回车不动（但要说明一句，
                // 否则玩家按回车只听到一声不响，会以为菜单卡了）
                Drill = s.Lines.Count > 0 ? () => s.Lines : null,
                Explain = s.Lines.Count > 0 ? null : () => "这一段没有名单",
            });
        }
        return list;
    }

    /// <summary>「键位设置」组的条目 = 键位表里"玩家可改"的那些键（按表的登记顺序：扫描 6 → 播报 7 →
    /// 菜单与操作 9，播报那一组 2026-10-13 多了一条 Shift+H＝气力/神力、2026-11-29 再多一条
    /// Ctrl+F1＝实时帧率播报），末尾再挂一条「键位恢复默认」。
    ///
    /// <para><b>条目播报</b>：名字取键位表里的中文名，值是当前键（<c>ValueProvider</c> 现读，
    /// 改完立刻变），位置序号由 <see cref="SettingGroup.HideItemIndex"/> 关掉
    /// → 听起来就是「扫描交互物 O键」。<b>没有</b>"按回车编辑"那半句（用户 2026-10-11 定稿）。</para>
    ///
    /// <para><b>按回车</b>：进改键态（<see cref="KeyCapture.Begin"/>），下一个键就是新键；
    /// 成功/失败/重复的台词全在 <see cref="OnKeyRebound"/> 里拼，改键态本身只管收键。</para>
    ///
    /// <para><b>为什么现算而不是缓存</b>：这一组是 <c>ItemsProvider</c>（动态组），菜单每次进组都重建；
    /// 键位表在启动装配后不再增减条目，所以这里的开销只有"几个对象"。</para></summary>
    static List<SettingDef> BuildKeyItems()
    {
        var list = new List<SettingDef>();
        try
        {
            foreach (var e in KeyTable.Entries)
            {
                if (!e.PlayerEditable) continue;
                var target = e;   // 闭包捕获：别在循环里直接用 e
                list.Add(new SettingDef
                {
                    Key = "key." + target.Id,
                    KeyId = target.Id,
                    Name = target.Name,
                    Kind = SettingKind.Key,
                    ValueProvider = () => KeyTable.Describe(target),
                    EditAction = () =>
                    {
                        // 玩家把「设置菜单」自己的键改掉之后，只能靠改配置文件回来——
                        // 这半句提醒是 2026-10-11 计划 §九.3 留的坑，这里按"提醒但不拦"落地。
                        if (target.Id == "kb.menu.settings")
                            A11yTolk.Speak("提醒：这是打开设置菜单的键，改掉以后要记住新键",
                                           interrupt: true, bypassSuppress: true);
                        KeyCapture.Begin(target.Name, target.Id,
                                         (k, sh, ct, al) => OnKeyRebound(target, k, sh, ct, al));
                    },
                });
            }
            list.Add(new SettingDef
            {
                Key = "action.keyRestoreDefaults",
                Name = "键位恢复默认",
                Kind = SettingKind.Action,
                RunAction = () =>
                {
                    KeyTable.RestoreDefaults();
                    A11yTolk.Speak("键位已恢复默认", interrupt: true, bypassSuppress: true);
                },
            });
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[SettingsRegistry] 键位条目构建失败: {ex.Message}");
        }
        return list;
    }

    /// <summary>改键成功之后：写表（<see cref="KeyTable.SetKey"/> 里同时落盘与重建索引）→ 播报一句
    /// 「功能名 + 新键」。
    ///
    /// <para><b>撞键走不到这里</b>：一个键位组合已经被别的功能占着时，<c>KeyCapture.TryKeyDown</c>
    /// 当场就拦下来、根本不回调（2026-12-13 用户拍板；原来是照存不拦、末尾补半句"，与XX重复"）。</para>
    ///
    /// <para>成功播报<b>只有这一句</b>，不补"已生效/已保存"之类（计划 §二 定稿）。按住型
    /// （<c>J</c>/<c>K</c>）也走这里，它是在<b>按下那一刻</b>念的（松手不会再念——收键口只认按下沿）。</para></summary>
    static void OnKeyRebound(KeyTable.Entry e, FKey key, bool shift, bool ctrl, bool alt)
    {
        try
        {
            KeyTable.SetKey(e.Id, key,
                            shift ? KeyTable.Req.Yes : KeyTable.Req.No,
                            ctrl ? KeyTable.Req.Yes : KeyTable.Req.No,
                            alt ? KeyTable.Req.Yes : KeyTable.Req.No);

            A11yTolk.Speak($"{e.Name} {KeyTable.Describe(e)}", interrupt: true, bypassSuppress: true);
        }
        catch (Exception ex) { A11yLog.Error($"[键位设置] 改键失败 {e.Id}: {ex.Message}"); }
    }

    /// <summary>「剧情站点」组的条目 = 当前章节的线路。空列表 = 判不出章节（不在游戏内/story.json 没加载），
    /// 由设置菜单负责播报"不知道现在在第几章"。</summary>
    static List<SettingDef> BuildStoryItems()    {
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

    /// <summary>「章节宝箱概览」组的条目 = 三个分类（本章宝箱／战场宝箱／特殊宝箱）。
    /// 空列表 = 判不出章节（不在游戏内），由设置菜单念 EmptyHint。
    /// 每个条目带 ValueProvider（实时"已开 D/T"）与 DetailProvider（回车进箱子列表）。</summary>
    static List<SettingDef> BuildChestItems()
    {
        var list = new List<SettingDef>();
        try
        {
            int chapter = StoryData.GetCurrentChapter();
            if (chapter <= 0) return list;
            if (ChestOverview.All.Count == 0)
            {
                // 清单是随 mod 打包的静态文件，读不到 = 装漏了（ChestOverview 里已经记了 Error）
                A11yLog.Error("[SettingsRegistry] 章节宝箱清单为空，整组不可用");
                return list;
            }
            foreach (var bucket in new[] { ChestOverview.BucketChapter, ChestOverview.BucketArena, ChestOverview.BucketSpecial })
            {
                var captured = bucket;
                list.Add(new SettingDef
                {
                    Key = "chest.bucket",
                    Name = ChestOverview.BucketName(captured),
                    Kind = SettingKind.Action,
                    // 第 1 层边翻边念：三项扫一遍就知道这一回还剩几个（不用挨个进去看）
                    ValueProvider = () =>
                    {
                        var (done, total) = ChestOverview.Summary(chapter, captured);
                        if (total == 0) return "这一回没有";
                        return $"已开 {done}/{total}，还差 {total - done} 个";
                    },
                    DetailProvider = () => BuildChestList(chapter, captured),
                });
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[SettingsRegistry] 章节宝箱条目构建失败: {ex.Message}");
        }
        return list;
    }

    /// <summary>某一类箱子的明细列表（第 2 层）。顺序由 ChestOverview 定：未开在前、能带路的在前（近→远）。
    /// 每项动作：「导航」恒有（能带路的会带路，去不了的会告诉你它在哪张图）；「传送」只在**确认同图**时才给
    /// ——要么这张图里枚举到了它的活体（精确），要么清单里的图号 == 当前图（坐标兜底，估算口径，
    /// 2026-10-09 追加：站在见谛峰时那只箱子所在的子关卡没加载也要能带路）。判错图会把人丢进未加载区域。</summary>
    static MenuList BuildChestList(int chapter, string bucket)
    {
        var entries = ChestOverview.BuildResolved(chapter, bucket);
        // 用游戏自己的回目名（"第四回·曲度紫鸳"），比光念"第4回"好认——用户是按回目名记地图的
        var chapterName = ChapterTitle(chapter);
        var list = new MenuList
        {
            Title = $"{chapterName} {ChestOverview.BucketName(bucket)}",
            Header = ChestOverview.Header(chapter, bucket, entries),
        };
        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            int idx = i, total = entries.Count;
            var item = new MenuListItem
            {
                // 用 Func 而不是写死字符串：列表是在进列表那一刻快照的，但导航后重进列表要拿到新距离
                Text = () => ChestOverview.ItemText(e, idx, total),
                Actions = { new MenuAction { Name = "导航", Run = () => ChestOverview.TryNavigate(e) } },
            };
            if (e.ReferenceUsable)
                item.Actions.Add(new MenuAction { Name = "传送", Run = () => ChestOverview.TryTeleport(e) });
            list.Items.Add(item);
        }
        return list;
    }

    /// <summary>回目名（"第二回·风起黄昏"）；判不出就退回"第2回"。</summary>
    static string ChapterTitle(int chapter)
    {
        var name = "";
        try { name = StoryData.GetChapter(chapter)?.Name ?? ""; } catch { }
        return string.IsNullOrEmpty(name) ? $"第{chapter}回" : name;
    }

    /// <summary>「打坐点概览」组的条目 = 只有一条（打坐点不分"本章/战场/特殊"）。
    /// 空列表 = 判不出章节（不在游戏内），由设置菜单念 EmptyHint。
    /// 条目带 ValueProvider（实时"用过 D/T"）与 DetailProvider（回车进打坐点列表）。</summary>
    static List<SettingDef> BuildMeditationItems()
    {
        var list = new List<SettingDef>();
        try
        {
            int chapter = StoryData.GetCurrentChapter();
            if (chapter <= 0) return list;
            if (MeditationOverview.All.Count == 0)
            {
                // 打坐点表是游戏自己的 DB（不在游戏里/还没就绪时读不到）。空了就整组不可用，
                // 免得报出"这一回没有打坐点"这种把读失败说成"真没有"的话。
                A11yLog.Warning("[SettingsRegistry] 打坐点表为空（不在游戏里？），整组暂不可用");
                return list;
            }
            list.Add(new SettingDef
            {
                Key = "meditation.chapter",
                Name = "本章打坐点",
                Kind = SettingKind.Action,
                // 第 1 层边翻边念：停在这一条上就知道这一回还剩几个能领灵光点
                ValueProvider = () =>
                {
                    var (used, total, unknown) = MeditationOverview.Summary(chapter);
                    if (total == 0) return "这一回没有";
                    if (unknown > 0) return $"共{total}个，名单没读到（分不出用没用）";
                    return $"已用 {used}/{total}，还剩 {total - used} 个没用";
                },
                DetailProvider = () => BuildMeditationList(chapter),
            });
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[SettingsRegistry] 打坐点条目构建失败: {ex.Message}");
        }
        return list;
    }

    /// <summary>这一回的打坐点明细（第 2 层）。顺序由 MeditationOverview 定：没用过的在前、现在能去的在前（近→远）。
    /// 每项动作：「导航」恒有（能去的会带路，去不了的会告诉你它在哪座土地庙那侧）；「传送」在
    /// <see cref="MeditationOverview.MeditationEntry.Reachable"/> 时给——活体枚举到（精确）或坐标兜底判定同图
    /// （估算）都算；跨图不给（坐标瞬移没有跨关卡加载，判错图会把人丢进未加载区域，与宝箱列表同一条守则）。
    /// 2026-10-01 前这里只看 `e.Actor != null`，于是火焰山里 290 米外的打坐点连传送按钮都不给。</summary>
    static MenuList BuildMeditationList(int chapter)
    {
        var entries = MeditationOverview.BuildResolved(chapter);
        var list = new MenuList
        {
            Title = $"{ChapterTitle(chapter)} 打坐点",
            Header = MeditationOverview.Header(chapter, entries),
        };
        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            int idx = i, total = entries.Count;
            var item = new MenuListItem
            {
                Text = () => MeditationOverview.ItemText(e, idx, total),
                Actions = { new MenuAction { Name = "导航", Run = () => MeditationOverview.TryNavigate(e) } },
            };
            if (e.Reachable)
                item.Actions.Add(new MenuAction { Name = "传送", Run = () => MeditationOverview.TryTeleport(e) });
            list.Items.Add(item);
        }
        return list;
    }

    /// <summary>「本章稀罕材料概览」组的条目 = 本章有来源的**材料**（按 itemid 排序）。
    /// 空列表 = 判不出章节（不在游戏内），由设置菜单念 EmptyHint。
    /// 每个条目带 ValueProvider（实时"已拿到 D/T"）与 DetailProvider（回车进来源清单）。</summary>
    static List<SettingDef> BuildRareMaterialItems() => BuildChapterItemGroup(wineOnly: false);

    /// <summary>「本章酒类概览」组的条目 = 本章有来源的**酒与酒食**（同一套形状，过滤条件相反）。
    /// 2026-10-11 用户口径：酒/酒食单开一组，插在「本章稀罕材料概览」的下一行。</summary>
    static List<SettingDef> BuildWineItems() => BuildChapterItemGroup(wineOnly: true);

    /// <summary>两组共用的条目工厂。<paramref name="wineOnly"/> = true 只要酒与酒食
    /// （<see cref="RareMaterialOverview.IsWineOrFoodItem"/>），false 只要其余材料 ——
    /// **两个集合互斥且合起来是全部**，所以 39 件酒/酒食只会在新组里出现一次。
    /// 条目形状两组完全一致（名字 + "已拿到 D/T"，回车进来源清单），第 2 层共用
    /// <see cref="BuildRareSourceList"/>。</summary>
    static List<SettingDef> BuildChapterItemGroup(bool wineOnly)
    {
        var list = new List<SettingDef>();
        try
        {
            int chapter = StoryData.GetCurrentChapter();
            if (chapter <= 0) return list;
            if (RareMaterialOverview.All.Count == 0)
            {
                // 清单是随 mod 打包的静态文件，读不到 = 装漏了（RareMaterialOverview 里已经记了 Error）
                A11yLog.Error("[SettingsRegistry] 稀罕材料清单为空，整组不可用");
                return list;
            }
            foreach (var m in RareMaterialOverview.MaterialsInChapter(chapter))
            {
                if (RareMaterialOverview.IsWineOrFoodItem(m.ItemId) != wineOnly) continue;
                var captured = m;   // 闭包捕获：别在循环里直接用 m
                list.Add(new SettingDef
                {
                    Key = wineOnly ? "rare.wine" : "rare.material",
                    Name = captured.DisplayName,
                    Kind = SettingKind.Action,
                    // 第 1 层边翻边念：停在这条就知道这一件拿了几个。
                    // ★ 必须现算，不能用构建列表时那份快照——拿完东西回到菜单，值要立刻变
                    // ★ 状态未知的处数也念出来（2026-09-28 实机投诉：分子按"份"算，9 处的地方
                    //   念成 9/9"收集完了"，进去却有两处念"状态未知"）
                    ValueProvider = () =>
                    {
                        // 2026-11-06 加（用户口径「酒类概览那个也要弄」）：**能存多份的酒食**
                        // （12 款，`ItemDesc.CarryMax=3`，例：2323 胆中珠）第 1 层改报件数：
                        //   0 份 → 「未获取」（不报上限，与珍玩第 1 条同一口径）
                        //   1~2 份 → 「已获取1个，还差2个」
                        //   拿满 → 「已获取」
                        // 上限 1 的酒食与所有酒（2001~2024 按系列解锁）：**一个字不动**，照旧 `D/T` 处数。
                        // 第 2 层（来源清单）一律不动——那里一行就是一处来源，报"还差几个"会指错地方。
                        if (wineOnly && RareMaterialOverview.IsWineFoodItem(captured.ItemId)
                            && ItemCap.Get(captured.ItemId) > 1)
                        {
                            var (copies, cap, known) = RareMaterialOverview.WineFoodCount(captured.ItemId);
                            if (!known) return "状态未知";
                            if (copies <= 0) return "未获取";
                            int rest = cap - copies;
                            return rest > 0 ? $"已获取{copies}个，还差{rest}个" : "已获取";
                        }
                        var (done, total, unknown) = RareMaterialOverview.Summary(chapter, captured.ItemId);
                        if (total == 0) return "这一回没有";
                        return unknown > 0 ? $"{done}/{total}，{unknown}处状态未知" : $"{done}/{total}";
                    },
                    DetailProvider = () => BuildRareSourceList(chapter, captured),
                });
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[SettingsRegistry] 稀罕材料条目构建失败（wineOnly={wineOnly}）: {ex.Message}");
        }
        return list;
    }

    /// <summary>某一材料的来源明细（第 2 层）。顺序由 RareMaterialOverview 定：未获取在前、本图的在前（近→远）。
    /// 交互按 kind 分流（2026-11-06 改：**"只念一句话"的一律走 Explain，不再做成动作**——
    /// 用户原话「那个用完了按完听提示会退出菜单的机制如果其他几个概览还在用的话，
    /// 也改为听完提示依旧还在菜单里，只有选了导航或者传送后菜单才退出」）：
    ///   · shop —— 只念「获取方法」（酒/酒食那句「在××购买获得」也在这一支里，见 Guidance）；
    ///   · bag（酒食）与"没有可用坐标的酒"（2001 椰子酒 / 2024 苦酒）—— 只念「详情」（tsv 的 `info` 列）；
    ///   · boss —— 只念一句"是 boss，概览不带路"。**原来这里挂着假「导航」**（按下去只念同一句话），
    ///     玩家会以为按了能带路，现在把动作撤掉、改成提示；
    ///   · 其余（6 个酒缸 / 11 个宝箱 / 采集 / 缸）—— 「导航」，可带路的再补「传送」。
    /// 「传送」的准入 = <see cref="RareSource.CanGuide"/>（本图活体 **或** 焊死坐标可用）。</summary>
    static MenuList BuildRareSourceList(int chapter, RareMaterial m)
    {
        var entries = RareMaterialOverview.BuildResolved(chapter, m.ItemId);
        var list = new MenuList
        {
            Title = $"{ChapterTitle(chapter)} {m.DisplayName}",
            Header = RareMaterialOverview.Header(chapter, m, entries),
        };
        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            int idx = i, total = entries.Count;
            var item = new MenuListItem
            {
                // 用 Func 而不是写死字符串：列表是在进列表那一刻快照的，导航后重进要拿到新距离
                Text = () => RareMaterialOverview.ItemText(e, idx, total),
            };
            if (e.Kind == RareMaterialOverview.KindShop)
            {
                // 用户口径：商店来源回车就播报获取指引（念完留在菜单里，见 MenuListItem.Explain）
                item.Explain = () => RareMaterialOverview.Guidance(e);
            }
            else if (e.Kind == RareMaterialOverview.KindBag
                     || (e.Kind == RareMaterialOverview.KindWine && !e.CanGuide))
            {
                // 酒食、以及没有坐标的酒：**只念「详情」**那句定稿文案。
                // ★ **不受 Done 拦截** —— 椰子酒开局自带（Done 从第一天起就是 true），
                //   但"开局自带，申猴处升阶"这条提示照样要能听到（2026-10-11 用户口径）。
                //   Explain 这条路径本来就不看 Done（菜单只负责念），这条例外天然保住。
                if (!string.IsNullOrEmpty(e.Info))
                    item.Explain = () => e.Info;
            }
            else if (e.Kind == RareMaterialOverview.KindBoss)
            {
                // boss 行没有可站的活体：从"假导航"改成提示（同样念完留在菜单里）
                item.Explain = () => RareMaterialOverview.BossNote(e);
            }
            else
            {
                item.Actions.Add(new MenuAction { Name = "导航", Run = () => RareMaterialOverview.TryNavigate(e) });
                // 2026-10-11：这里原来是 `e.Actor != null`，酒走「焊死坐标」（子关卡没加载时枚举不到活体）
                // 就永远挂不上「传送」。改用 CanGuide（活体 或 坐标兜底），与 TryNavigate 同一份判断。
                if (e.CanGuide)
                    item.Actions.Add(new MenuAction { Name = "传送", Run = () => RareMaterialOverview.TryTeleport(e) });
            }
            list.Items.Add(item);
        }
        return list;
    }

    /// <summary>「本章精魄概览」组的条目 = **只有一条**「本章精魄」（这一回共几个、拿到几个、还差几个）。
    /// 空列表 = 判不出章节（不在游戏内）或清单没装上，由设置菜单念 EmptyHint。
    /// 条目带 ValueProvider（实时进度，现算——拿完一只回菜单立刻变）与 DetailProvider（回车进精魄列表）。</summary>
    static List<SettingDef> BuildSoulItems()
    {
        var list = new List<SettingDef>();
        try
        {
            int chapter = StoryData.GetCurrentChapter();
            if (chapter <= 0) return list;
            if (SoulOverview.All.Count == 0)
            {
                // 清单是随 mod 打包的静态文件，读不到 = 装漏了（SoulOverview 里已经记了 Error）
                A11yLog.Error("[SettingsRegistry] 精魄清单为空，整组不可用");
                return list;
            }
            list.Add(new SettingDef
            {
                Key = "soul.chapter",
                Name = "本章精魄",
                Kind = SettingKind.Action,
                // 第 1 层边翻边念：用户口径「回车后看到本张共几个，获取了几个，还差几个」。
                // ★ 必须现算，不能用构建列表时那份快照——拿完一只回到菜单，数字要立刻变。
                // ★ 背包读不到时念「背包没读到」，**不许**把未知说成"还差"（会让人白跑）。
                ValueProvider = () =>
                {
                    var (done, total, unknown) = SoulOverview.Summary(chapter);
                    if (total == 0) return "这一回没有精魄";
                    if (unknown > 0) return $"共{total}个，背包没读到（分不出拿到几个）";
                    return $"共{total}个，已获取{done}个，还差{total - done}个";
                },
                DetailProvider = () => BuildSoulList(chapter),
            });
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[SettingsRegistry] 精魄条目构建失败: {ex.Message}");
        }
        return list;
    }

    /// <summary>这一回的精魄明细（第 2 层）。顺序由 SoulOverview 定：未获取在前 → 本图在前 → 近→远。
    /// 每项动作：「导航」恒有（按**静态坐标**锁定，头目通常不在场上；不同图会念「先去××附近」）；
    /// 「传送」只在**本图**才给（跨图瞬移没有关卡加载，会把人丢到本图的同名坐标上），
    /// 且 tsv 里 `teleport=0` 的那几只不给（坐标不在土地庙坐标系里，传过去是世界另一角）。
    /// 已获取的那几只不给「传送」（没东西可去，与稀罕材料/宝箱列表同一条守则）。</summary>
    static MenuList BuildSoulList(int chapter)
    {
        var entries = SoulOverview.BuildResolved(chapter);
        var list = new MenuList
        {
            Title = $"{ChapterTitle(chapter)} 精魄",
            Header = SoulOverview.Header(chapter, entries),
        };
        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            int idx = i, total = entries.Count;
            var item = new MenuListItem
            {
                // 用 Func 而不是写死字符串：列表是在进列表那一刻快照的，导航后重进要拿到新距离
                Text = () => SoulOverview.ItemText(e, idx, total),
                Actions = { new MenuAction { Name = "导航", Run = () => SoulOverview.TryNavigate(e) } },
            };
            if (e.TeleportAllowed && e.Here && !(e.Known && e.Done))
                item.Actions.Add(new MenuAction { Name = "传送", Run = () => SoulOverview.TryTeleport(e) });
            list.Items.Add(item);
        }
        return list;
    }

    /// <summary>「种子概览」组的条目 = **只有一条**「种子」（全局 12 种，拿到几个、还差几个）。
    /// 空列表 = 清单没装上，由设置菜单念 EmptyHint。
    /// 条目带 ValueProvider（实时进度，现算——拿完一颗回菜单立刻变）与 DetailProvider（回车进种子列表）。</summary>
    static List<SettingDef> BuildSeedItems()
    {
        var list = new List<SettingDef>();
        try
        {
            if (SeedOverview.All.Count == 0)
            {
                // 清单是随 mod 打包的静态文件，读不到 = 装漏了（SeedOverview 里已经记了 Error）
                A11yLog.Error("[SettingsRegistry] 种子清单为空，整组不可用");
                return list;
            }
            list.Add(new SettingDef
            {
                Key = "seed.all",
                Name = "种子",
                Kind = SettingKind.Action,
                // 第 1 层边翻边念：用户口径「先看到共几个，获取了几个，还差几个」。
                // ★ 必须现算，不能用构建列表时那份快照——拿完一颗回到菜单，数字要立刻变。
                // ★ 背包/花园读不到时念「状态未知」，**不许**把未知说成"还差"（会让人白跑）。
                ValueProvider = () =>
                {
                    var (done, total, unknown) = SeedOverview.Summary();
                    if (total == 0) return "没有种子";
                    if (unknown > 0) return $"共{total}个，状态未知（分不出拿到几个）";
                    return $"共{total}个，已获取{done}个，还差{total - done}个";
                },
                DetailProvider = () => BuildSeedList(),
            });
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[SettingsRegistry] 种子条目构建失败: {ex.Message}");
        }
        return list;
    }

    /// <summary>全局种子明细（第 2 层）。顺序由 SeedOverview 定：未获取在前 → 本图在前 → 近→远。
    /// 未获取的每项动作有「导航」；「传送」只在**本图**才给（跨图瞬移没有关卡加载，
    /// 会把人丢到本图的同名坐标上）。已获取的行不挂动作，只念「已获取」。</summary>
    static MenuList BuildSeedList()
    {
        var entries = SeedOverview.BuildResolved();
        var list = new MenuList
        {
            Title = "种子",
            Header = SeedOverview.Header(entries),
        };
        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            int idx = i, total = entries.Count;
            var item = new MenuListItem
            {
                // 用 Func 而不是写死字符串：列表是在进列表那一刻快照的，导航后重进要拿到新距离
                Text = () => SeedOverview.ItemText(e, idx, total),
            };
            bool acquired = e.Known && e.Done;
            if (!acquired)
                item.Actions.Add(new MenuAction { Name = "导航", Run = () => SeedOverview.TryNavigate(e) });
            if (!acquired && e.TeleportAllowed && e.Here)
                item.Actions.Add(new MenuAction { Name = "传送", Run = () => SeedOverview.TryTeleport(e) });
            list.Items.Add(item);
        }
        return list;
    }

    /// <summary>「本章珍玩概览」组的条目 = **只有一条**「本章珍玩」（这一回共几个、拿到几个、还差几个）。
    /// 空列表 = 判不出章节（不在游戏内）或清单没装上，由设置菜单念 EmptyHint。
    /// 条目带 ValueProvider（实时进度，现算——拿完一件回菜单立刻变）与 DetailProvider（回车进珍玩列表）。</summary>
    static List<SettingDef> BuildZhenwanItems()
    {
        var list = new List<SettingDef>();
        try
        {
            int chapter = StoryData.GetCurrentChapter();
            if (chapter <= 0) return list;
            if (ZhenwanOverview.All.Count == 0)
            {
                // 清单是随 mod 打包的静态文件，读不到 = 装漏了（ZhenwanOverview 里已经记了 Error）
                A11yLog.Error("[SettingsRegistry] 珍玩清单为空，整组不可用");
                return list;
            }
            list.Add(new SettingDef
            {
                Key = "zhenwan.chapter",
                Name = "本章珍玩",
                Kind = SettingKind.Action,
                // 第 1 层边翻边念：用户口径「回车后听到本章一共几个珍玩，已经获取了几个，还差几个」。
                // ★ 必须现算，不能用构建列表时那份快照——拿完一件回到菜单，数字要立刻变。
                // ★ 背包读不到时念「背包没读到」，**不许**把未知说成"还差"（会让人白跑）。
                ValueProvider = () =>
                {
                    var (done, total, unknown) = ZhenwanOverview.Summary(chapter);
                    if (total == 0) return "这一回没有珍玩";
                    if (unknown > 0) return $"共{total}个，背包没读到（分不出拿到几个）";
                    return $"共{total}个，已获取{done}个，还差{total - done}个";
                },
                DetailProvider = () => BuildZhenwanList(chapter),
            });
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[SettingsRegistry] 珍玩条目构建失败: {ex.Message}");
        }
        return list;
    }

    /// <summary>这一回的珍玩明细（第 2 层）。顺序由 <see cref="ZhenwanOverview"/> 定：
    /// 未获取在前 → 本图在前 → 近→远 → id 升序。
    /// 动作按 kind 分流（2026-11-06 用户口径「只有选了导航或者传送后菜单才退出」）：
    ///   · **已获取的** —— 不给「导航」（没东西可去），回车只念「××已经拿到了」，念完留在菜单里；
    ///   · 有坐标的三类（boss/宝箱/商店）—— 「导航」恒有，「传送」只在**本图**且清单允许时给；
    ///   · 没坐标的四类（概率刷怪/特殊条件/连战/豪华版）—— **不挂动作**，挂 <see cref="MenuListItem.Explain"/>：
    ///     回车当场念那句定稿提示，**念完还在菜单里**（挂成动作的话，`RunCurrentAction` 会先 `HandOff()`
    ///     把人踢出菜单，想听下一条得重新开门数七个组回来）。</summary>
    static MenuList BuildZhenwanList(int chapter)
    {
        var entries = ZhenwanOverview.BuildResolved(chapter);
        var list = new MenuList
        {
            Title = $"{ChapterTitle(chapter)} 珍玩",
            Header = ZhenwanOverview.Header(chapter, entries),
        };
        for (int i = 0; i < entries.Count; i++)
        {
            var e = entries[i];
            int idx = i, total = entries.Count;
            var item = new MenuListItem
            {
                // 用 Func 而不是写死字符串：列表是在进列表那一刻快照的，导航后重进要拿到新距离
                Text = () => ZhenwanOverview.ItemText(e, idx, total),
            };
            if (e.Known && e.Done)
            {
                // 已获取：不给「导航」（没东西可去了），回车只念一句"已经拿到了"，**念完留在菜单里**
                item.Explain = () => ZhenwanOverview.DoneNote(e);
            }
            else if (e.Navigable)
            {
                item.Actions.Add(new MenuAction { Name = "导航", Run = () => ZhenwanOverview.TryNavigate(e) });
                if (e.TeleportAllowed && e.Here)
                    item.Actions.Add(new MenuAction { Name = "传送", Run = () => ZhenwanOverview.TryTeleport(e) });
            }
            else
            {
                // 只能念一句：菜单不关、层级不变（见 MenuListItem.Explain）
                item.Explain = () => ZhenwanOverview.Explain(e);
            }
            list.Items.Add(item);
        }
        return list;
    }

    static SettingDef Bool(SettingGroup g, string key, string name, bool def, Func<bool> read, Action<bool> apply,
        Action<bool>? applyFromConfig = null)
    {
        var d = new SettingDef
        {
            Key = key, Name = name, Kind = SettingKind.Bool, DefaultBool = def,
            ReadBool = read, ApplyBool = apply, ApplyBoolFromConfig = applyFromConfig,
        };
        g.Items.Add(d);
        return d;
    }

    /// <summary>动作条目：第 1 层里选中按回车就执行（不读值、不写 WkConfig）。
    /// 名字叫 Run 不叫 Action —— 后者在本文件里是类型名（<see cref="SettingDef.RunAction"/> 等），
    /// 重名会让下面的 <c>Action&lt;bool&gt;</c> 形参看着像在调方法，纯属自找麻烦。</summary>
    static SettingDef Run(SettingGroup g, string key, string name, Action run)
    {
        var d = new SettingDef { Key = key, Name = name, Kind = SettingKind.Action, RunAction = run };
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

    /// <summary>循环取值型条目（<see cref="SettingKind.Cycle"/>，2026-10-27 加）：回车切下一种、绕圈。
    /// 不占左右键——那两个键在 <see cref="SettingKind.Int"/> 条目上是"加减"，这里不抢。
    /// <b>念法与试听不在这里配</b>：统一由 <see cref="CycleNext"/> 做（只念新值名字 + 同时响一声）。</summary>
    static SettingDef Cycle(SettingGroup g, string key, string name, int def, string[] values,
        Func<int> read, Action<int> apply)
    {
        var d = new SettingDef
        {
            Key = key, Name = name, Kind = SettingKind.Cycle,
            DefaultInt = def, CycleValues = values,
            ReadCycle = read, ApplyCycle = apply,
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
                    if (WkConfig.TryGetBool(d.Key, out var b)) (d.ApplyBoolFromConfig ?? d.ApplyBool)?.Invoke(b);
                    break;
                case SettingKind.Int:
                    if (WkConfig.Has(d.Key)) d.ApplyInt?.Invoke(WkConfig.TryGetInt(d.Key, d.DefaultInt));
                    break;
                case SettingKind.Cycle:
                    // 循环型也只是一串下标，落盘走 Int 那套（同一个键、同一个 WkConfig.SetInt）
                    if (WkConfig.Has(d.Key))
                    {
                        int idx = WkConfig.TryGetInt(d.Key, d.DefaultInt);
                        // 第59项的范围档位按白名单校验：越界旧配置保持本组默认，不按通用取模猜档。
                        // 其他旧 Cycle 仍维持原来的规范化规则，不动它们的既有存档行为。
                        if (ScanRadiusSettings.RejectsOutOfRangeCycle(d.Key)
                            && (idx < 0 || idx >= d.CycleValues.Length))
                        {
                            A11yLog.Warning($"[SettingsRegistry] 忽略越界扫描距离档位 {d.Key}={idx}，保持默认");
                            break;
                        }
                        if (d.CycleValues.Length > 0)
                        {
                            idx %= d.CycleValues.Length;
                            if (idx < 0) idx += d.CycleValues.Length;
                        }
                        d.ApplyCycle?.Invoke(idx);
                    }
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

    /// <summary>循环型条目的当前下标（0 起；越界一律夹回合法范围——配置文件被人手改坏也不炸）。</summary>
    public static int ReadCycle(SettingDef d)
    {
        int n = d.CycleValues.Length;
        if (n <= 0) return 0;
        int v = d.ReadCycle?.Invoke() ?? d.DefaultInt;
        v %= n;
        if (v < 0) v += n;
        return v;
    }

    /// <summary>条目"当前值"显示文本（开/关 或 数值+单位 或 循环型的名字）。</summary>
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
            // 第59项的 Cycle 可以带实时 ValueProvider（建筑自动值随图变化，不能缓存）；
            // 旧 Cycle 没设 ValueProvider，仍走 CycleText，输出不变。
            case SettingKind.Cycle: return d.ValueProvider?.Invoke() ?? CycleText(d);
            default: return "";
        }
    }

    /// <summary>循环型条目的当前值名字（越界夹回合法范围）。</summary>
    static string CycleText(SettingDef d)
    {
        var values = d.CycleValues;
        if (values.Length == 0) return "";
        return values[ReadCycle(d)];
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
        // 否决钩子（2026-10-24）：「自动转视角」在声呐没开时不许打开，只念那句话、值不变、不落盘。
        var veto = d.VetoSetBool?.Invoke(v);
        if (veto != null)
        {
            A11yLog.Info($"[Settings] {d.Key} 拒绝改为 {v}：{veto}");
            A11yTolk.Speak(veto, interrupt: true, bypassSuppress: true);
            return;
        }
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

    /// <summary>循环型条目"按一下回车"（2026-10-27，「声呐音色」第一个用）：改值 → 落盘 → 响一声 + 念新值。
    /// <para><b>为什么只念新值、不念条目名</b>（用户口径）：连按时条目名会把耳朵占满，而这一下唯一要判断的
    /// 就是"现在切到哪个音色了"；念一个词（「高亢」）已经够，念全称反而慢。</para>
    /// <para><b>为什么试听放在念之前</b>：两者本来就要重叠（用户原话「直接一起响就行」），先起音色
    /// 能让那声"叮"从头响出来，TTS 的名字紧跟其后；反过来念名字会先把 0.3~0.5 秒的起音盖掉一半。</para>
    /// <para><b>⚠ 别把这条改成 <see cref="SpeakValue"/></b>：那会念成「声呐音色：高亢」——与浏览时同一句，
    /// 用户就分不清"刚才是切了还是没切"。</para></summary>
    public static void CycleNext(SettingDef d)
    {
        var values = d.CycleValues;
        if (values.Length == 0) return;
        int next = (ReadCycle(d) + 1) % values.Length;
        d.ApplyCycle?.Invoke(next);
        WkConfig.SetInt(d.Key, next);   // 循环型的下标也走 Int 那套持久化（同一个键）
        A11yLog.Info($"[Settings] {d.Key} = {next}（{values[next]}）");
        try { d.PreviewAction?.Invoke(); }
        catch (Exception ex) { A11yLog.Warning($"[Settings] {d.Key} 试听失败: {ex.Message}"); }
        // 第59项在切到自动后要立刻报出新图实际生效值；走 ValueText 只读这一次，
        // 旧 Cycle 没有 ValueProvider 时 ValueText 仍等于新档位名字，原读句不变。
        A11yTolk.Speak(ValueText(d), interrupt: true, bypassSuppress: true);
    }
}
