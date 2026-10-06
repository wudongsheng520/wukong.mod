namespace WkAccess;

internal static class BuildInfo
{
    internal const string ModName = "WkAccess";
    internal const string ModDevName = "Game-A11y";
    /// <summary>发布版本号（跟着 release\ 里的稳定包走；AssemblyVersion / AssemblyFileVersion
    /// 与日志启动行都用它）。2026-10-03 起与发布包同名：v26.10.3.1 之前一直是 08.22.6（陈旧值，
    /// 玩家在日志里看到的"版本"其实是它）。发版前必须同步改成当天的包名；同日重发带 .1 后缀的
    /// 版本时也照包名写（如 26.10.4.1）。2026-10-04 的 .2：随包补上争渡、保益两份读屏桥 DLL，
    /// 代码一行未动，版本号照包名走。同日的 .3：设置菜单播报改成**序号后置**
    /// （"战斗辅助 1/8"，用户要求：先听见名字），并随包附上更新过的卸载器。
    /// 同日的 .4：三个"概览"组（稀罕材料／宝箱／打坐点）取消位置序号——那些条目自带的值
    /// 本身就是"分子/分母"，再跟一个"1/4"就是两个分数连读（用户原话「三冬虫，0/2 1/4
    /// 这个听着太奇怪了」）。
    /// 同日的 .5：三处行为改动（都不是新功能，全是"什么时候能按/什么时候出声"的规矩）——
    /// ① F3 设置菜单**只在战斗主界面能呼出**（与 F2 剧情菜单同口径，用户要求）；
    /// ② **ESC 直接关掉开着的 mod 门**（设置菜单 / 复查门，用户要求）；
    /// ③ **保益朗读前先清空排队**（修用户反馈的"排队朗读、跳焦点不跟手"，实机确认修好；
    ///    只对保益做，NVDA / 争渡一字未动，定性见 docs\读屏排队问题-20261004.md）。
    /// 2026-10-05 的 v26.10.5：**除 NVDA 外所有读屏桥（保益 BoyCtrl-x64.dll、争渡 ZDSRAPI_x64.dll、
    /// System Access SAAPI64.dll）整体移出发布包**，桥接改由玩家按需自备（用户要求）。mod 代码一行未动，
    /// 只动随包 DLL、卸载器与文档；玩家自备方法与取名规则见 runtime\licenses\来源说明.txt 的「自助桥接」。
    /// 同版随包的卸载器另修了一个一直存在的漏删（更新日志.txt 从没被删掉过，见 tools\uninstaller\Program.cs）。
    /// 同日的 v26.10.5.1：**手柄支持「输入类型一」**——游戏那两档「输入类型」改由 mod 自动识别
    /// （BM\Navigation\GamepadScheme.cs：游戏对象 BGW_SettingMgrV2.EnhancedInput.CustomizedInputType 为权威值、
    /// 存档 GameUserSettings.ini 兜底）；类型一的播报状态键是 RB（短按）、组合静默闸门是 RT、
    /// L3 在 RT 按着时让给法宝（RT+L3），类型二那一套一字未动，见 XInputPoller.cs 顶部注释。
    /// 同日的 v26.10.5.2：三处修复（都不是新功能）——
    /// ① **属性菜单与页面记账不再跟手柄绑在一起**（用户实机反馈：不插手柄时披挂页按 L 出不来，
    ///    插着手柄又拔掉/休眠后菜单还赖在根器页不走。根因：手柄轮询里"有没有手柄"那句把
    ///    一级页签记账、属性菜单自动关闭、锁定巡检、输入类型巡检**整段包住了**，现在只有
    ///    "读手柄按键"还看有没有手柄，见 XInputPoller.cs / PlayerAttrMenu.cs）；
    /// ② 主日志被上一份残留实例占用时**改写带时间戳的新文件**（热重载后整场没有文件日志，
    ///    排查 ① 时踩到的，见 A11yLog.cs）；
    /// ③ 游戏「设置→键盘与鼠标→自定义按键」页**念出每行当前绑的是哪个键**（以前只有功能名）——
    ///    键位在键帽图的**动态材质** MainTex 参数里，既不在文本控件也不在 Brush 上，
    ///    见 B1WidgetExtractors.cs 的 TryReadKeyNameFromKeyIcon。
    /// 同日的 v26.10.5.6：五处改动（没有新功能开关，全是"什么时候能按 / 能听见什么"与一条站点数据）——
    /// ① **键盘回车锁怪之后，G（血量）／\（朝向）／手柄短按下键不再报"没有锁定目标"**
    ///    （三个入口改成"锁槽优先，四个槽都空就认游戏此刻锁着的那只"，原生锁只读不装槽）；
    /// ② **法术整备页：键盘能进法术列表了，列表里每一格播报的名字也不再是同一个**
    ///    （照抄手柄那套送焦点＋补调"显示详情"，见 A11yMod\TalentSpellLayout.cs 与
    ///    docs\键盘焦点框实验-20261002.md 第十三节）；
    /// ③ **Alt+回车 连游戏的原生锁一起解**（GameTargetLock.ReleaseNativeManualLock）；
    /// ④ **F2 与手柄长按上键的剧情站点菜单收进 F3 那道呼出闸**（判据从 SettingsMenu 搬到新的
    ///    A11yMod\MenuGate.cs，两扇门的"呼出"共用一份判据），并新增 **MenuGate.PollAutoExit**
    ///    ——切到非战斗主页面后，设置菜单与剧情站点菜单都自动退出；
    /// ⑤ **第二章主线新增「须弥之间入口（砸开拿飞龙鳞片）」站**（story.json，坐标取自
    ///    2026-10-05 实机传送到黄风庙通用石缝的日志）。
    /// 2026-10-06 的 v26.10.6：三处新东西（都是用户点名要的，没有新开关、没有新设置项）——
    /// ① **导航中每走到一个路径点，自动播报一次方位和距离**（用户要求"就和短按手柄上键和键盘
    ///    反斜杠键那个一样"；口径从 SpeakHeadingGuide 抽出共用，见 BM\Navigation\RouteFollower.cs
    ///    的 ComputeHeading / AnnounceNodeArrival 与 docs\导航方案-剧情导航.md §十五）；
    /// ② **键盘退格 = 返回上一层**（键位用户定；游戏自己的界面输入里这个动作只绑了手柄 B 与鼠标右键，
    ///    所以键盘这一下是"先退子菜单、退不动再发一次右键"，见 A11yMod\UIActionBack.cs）；
    /// ③ **土地庙 / 申猴 / 复战结算的子菜单，键盘也能像手柄 B 那样一层层退**（用户实机报"键鼠
    ///    只能退出整个菜单"，根因是 FMenuHelper.TryBack 开头那句手柄专属早退；改法见
    ///    A11yMod\MenuTreeBack.cs 与 docs\键盘键位表-20261003.md §十九.5；手柄那条路一字未动）。</summary>
    internal const string ModVersion = "26.10.6";
    internal const string ModCopyright = "Copyright (c) 2025-2026 inkydragon @ Github";
    internal const string ModDescription = "A CSharp accessbility mod for BlackMyth: Wukong.";
}