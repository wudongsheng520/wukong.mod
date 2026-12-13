using UnrealEngine.InputCore;
using WkAccess.A11y;
using WkAccess.A11yMod.Patches;
using WkAccess.BM;
#if !WKA_STABLE
using WkAccess.BM.Diag;   // 路线录制 / 真实轨迹录制（Ctrl+E / Ctrl+Z，开发功能，稳定版整块不编译）
#endif
using WkAccess.BM.Navigation;
using WkAccess.BM.UI;

namespace WkAccess.A11yMod;

/// <summary>
/// 快捷键集中注册。所有回调定义为私有方法，不对外暴露。
/// Init() 中调用 RegisterAll() 即可完成全部注册。
///
/// <para><b>2026-10-02 用户要求：Mod 的键盘绑定全部撤掉，键盘上只留设置菜单这一套。</b>
/// 入口 <c>F3</c>（原 Ctrl+Z），门内 <c>↑↓</c> 选、<c>←→</c> 调数值或选「导航／传送」、
/// <c>回车</c> 开关/进入/执行、<c>退格</c> 返回/退出；<b>复查门内</b> <c>Ctrl+回车</c> 清空记录（见下）。
/// <b>2026-10-04 深夜追加</b>：<c>F3</c> 只在战斗主界面能呼出（与 <c>F2</c> 剧情菜单同口径，
/// 主菜单/背包/各种非战斗主页面一律不响应），闸在 <see cref="MenuGate.CanOpenInBattle"/>
/// （2026-10-05 起 F2 与手柄长按上键也走同一道闸，<b>两扇门一份判据</b>）；
/// 同夜再加 <c>ESC</c> = 直接关掉此刻开着的门（设置菜单/复查门），
/// 用户明知会与游戏自己的 ESC 撞车也要求照做，见 <see cref="OnEscapeKey"/>。</para>
///
/// <para>撤掉的键（不再注册，按了 mod 什么都不做）：
/// <c>Ctrl+D</c> 秒怪 / <c>Ctrl+H</c> 无敌 / <c>Ctrl+I</c> 隐身 / <c>Ctrl+U</c> 技能无冷却 /
/// <c>Ctrl+X</c> 群殴 / <c>Ctrl+G</c> 攻击预警 / <c>Ctrl+A</c> 信标 / <c>Ctrl+K</c> 伤害播报 /
/// <c>Ctrl+Q</c> 环境生物扫描——这 9 个功能都还在，只是入口统一到设置菜单里
/// （见 <see cref="SettingsRegistry"/>）；<c>Ctrl+L</c>/<c>Ctrl+Shift+L</c> 复查开关与清空（开=F3 菜单首页
/// 「复查记录」，关=F3，清空=门内 Ctrl+回车）；<c>Ctrl+Z</c> 设置菜单（现为 F3）。
/// <c>Ctrl+S</c> 技能表同步与 <c>Ctrl+W/E/Y</c> 开发功能是**整块移出主线**，见下。</para>
///
/// <para><b>F1（场景/页面状态播报）是唯一"删功能"而不是"换入口"的一条</b>（用户 2026-10-02：
/// 页面状态播报不准，不要了）：<c>A11yMod/PageSpeaker.cs</c> 与它专用的按键提示扫描器
/// <c>BM/UI/B1InputTipsScanner.cs</c>（F1 顺手念页面底部那些"确认/返回"提示的半截）连同
/// <c>ModMain</c> 里的初始化与事件订阅，已一并从主线删除，菜单里也不加入口。
/// 想看回原实现：<c>git show bc9d45a:csharp/WkAccess/A11yMod/PageSpeaker.cs</c> 之类即可。</para>
///
/// <para>开发功能（战斗捕获 / 全量单位清单导出 / 路线录制 / 真实轨迹录制 / 技能表同步）已于同日
/// **整块移出主线源码**——不再是"靠 -p:Stable=true 编译期排除"，而是文件与调用点都从主线删掉了，
/// 代码留档在分支 <c>archive/dev-features-20261002</c>。</para>
///
/// <para><b>2026-10-03 键盘适配（用户键位表）：导航/扫描/锁定/传送/状态这一整套搬回键盘</b>，
/// 一字一句都对着用户给的表：<c>O</c> 可交互物扫描、<c>U</c> 建筑扫描、<c>I</c> 怪物扫描（反向都加 Shift）、
/// <c>\</c> 锁定目标朝向、<c>Y</c> 锁定目标血量（2026-10-15 由 <c>G</c> 挪来——<c>G</c> 撞游戏的
/// 召唤筋斗云/上下坐骑，见 <see cref="RegisterAll"/> 里那一段）、<c>H</c> 自身状态、
/// <c>Shift+H</c> 气力/神力（2026-10-13 追加时是 <c>P</c>；同日用户报"P 撞游戏的拍照键"改成 <c>Shift+H</c>，
/// =手柄双击 X／双击 RB）、<c>Alt+O/U/I</c> 锁定/解锁（**2026-10-04 删除**，
/// 锁定统一到 <c>回车</c>）、
/// <c>Alt+Shift+O/U/I</c> 传送到那个锁、<c>Alt+Enter</c> 解锁全部、<c>Alt+\</c> 声呐信标、
/// <c>Shift+\</c> 当前坐标、<c>F2</c> 剧情站点菜单、门内 <c>↑↓</c> 翻站 / <c>→</c> 传送询问 / <c>E</c> 确认 /
/// <c>F2</c> 退出、<c>J</c>/<c>K</c> 鼠标左/右键按住松开、<c>N</c> 朗读当前物品描述。
/// （物品描述键原本按用户表写成 <c>V</c>，实机核对游戏键位后换成 <c>N</c>：游戏里 <c>V</c> 是棍花与排序，
/// 详见 <c>docs/键盘键位表-20261003.md</c> §七。）
/// <b>2026-10-04 追加</b>：世界里 <c>回车</c> = 锁定"刚扫到的那个目标"（按最后一次扫描的类型分发：
/// 怪走游戏自己的锁定系统 <see cref="GameTargetLock"/>，建筑/交互物走 mod 自己的锁槽；
/// 二次追加把三个 <c>Alt+Shift+O/U/I</c> 传送键**统一成 <c>Shift+回车</c>**，随当前锁定的目标走，
/// 见 <c>docs/键盘键位表-20261003.md</c> §十二）；战斗主界面里 <c>方向键</c> = 转镜头（<see cref="CameraTurnKeys"/>）。
/// 实现体在 <see cref="KeyboardHotkeys"/>（本文件只管注册与"谁的门归谁"的分发）。
/// <b>注意这是"加回键盘"，不是"恢复旧键位"</b>：旧的那批 <c>Ctrl+字母</c> 一个都没回来，
/// 战斗类开关（秒怪/无敌/隐身/无冷却/群殴/攻击预警/伤害播报/环境生物扫描）仍然只在设置菜单里。</para>
///
/// <para><b>2026-10-06 深夜：键盘键位的"读键方式"整块换掉了</b>（用户先报"按第一下没反应、
/// 要按第二次"，随后拍板「直接把键盘所有的键位都和那个 jk 一样吧」）。原先这批键全部挂在加载器的
/// <c>Utils.RegisterKeyBind</c> 上，那套是"加载器自己的线程 10ms 读一次 <c>GetKeyState</c> ＋
/// 修饰键<b>精确</b>相等"：按着或刚松开 <c>Shift</c>（游戏里是疾跑）时，裸键整条不匹配、
/// 静默丢掉、一行日志都不留。现在全部改由 <see cref="KeyboardPoller"/> 轮询
/// <c>GetAsyncKeyState</c> 并自己认按下沿（与 <c>J</c>/<c>K</c> 同一条路子），
/// 加载器键位一条不剩（不留双路 = 不会按一下响两下）。</para>
///
/// <para><b>键位本身一个都没动</b>，玩家看到的行为只是"更不容易漏"；另外顺手修好一处：
/// 复查门内 <c>Ctrl+回车</c> 清空记录，在老那套下因为"修饰键必须精确相等"其实<b>从来没触发过</b>，
/// 现在同一拍读 Ctrl，它才真的能用。改动缘由与排查口径见 <c>docs/键盘键位表-20261003.md</c>。</para>
///
/// <para>手柄那套基本没动：XInputPoller（右/下/左十字、上键长按、L3 双击、左摇杆双击）
/// 与加载器手柄绑定 <c>Y</c>（读当前聚焦物品描述）。
/// **唯一例外是下键长按锁怪**：2026-10-04 按用户要求与键盘同步（先试游戏原生锁定，
/// 锁不上退 mod 自己的强行锁定；原生锁上时锁槽照样装，手柄那些功能都挂在锁槽上），
/// 见 <see cref="GameTargetLock.LockScannedEnemy"/> 的 <c>alwaysForceSlot</c>。</para>
/// </summary>
internal static class KeyBindings
{
    /// <summary>把全部键盘键位登记进 <see cref="KeyTable"/>（"搬家"后的唯一登记处，2026-10-11）。
    ///
    /// <para><b>⚠ 裸键什么时候必须写"不许按修饰键"（2026-10-11 修正，上一版就是栽在这里）</b>：
    /// 裸键的出厂默认是 <see cref="KeyTable.Req.Any"/>（按着也认、没按也认），这是 2026-10-06 那次修复
    /// 要保的东西——按住 Shift 疾跑时按 <c>G</c>/<c>H</c>/<c>F3</c> 照样认。但对
    /// <b>"同一个物理键上还挂着带修饰键的条目"</b>的那些键，裸键那条<b>必须</b>明写
    /// <c>shift: Req.No</c> / <c>alt: Req.No</c> / <c>ctrl: Req.No</c>：
    /// <see cref="KeyTable.Match"/> 是"从前往后取第一条匹配的"，而全 Any 的条目<b>对任何修饰键都算匹配</b>
    /// → 它排在前面就把后面带 Shift/Alt/Ctrl 的那几条整条盖住（<see cref="KeyTable.SelfCheck"/> 会报警）。
    /// 2026-10-11 之前漏写的后果：26.10.10 / 26.10.10.2 两个包里
    /// <c>Shift+回车</c> 传送、<c>Alt+回车</c> 解锁、<c>Alt+\</c> 声呐、<c>Shift+\</c> 坐标、
    /// <c>Shift+O/U/I</c> 反向扫描、<c>Alt+Tab</c> 全都不对（玩家反馈"所有 Alt/Shift 组合键用不了"）。
    /// 口径与"搬家"之前那版（<c>KeyMod.No</c>）逐字同义。</para>
    ///
    /// <para><b>其余键不要乱加</b>：只有"一个键上挂着好几个动作"的地方才写修饰键要求
    /// （回车那三条、O/U/I 的正反向、反斜杠那三个、E 与开发键 Ctrl+E 那对、Tab 排掉 Alt）；
    /// 一个键只干一件事的（G/H/N/L/F2/F3/PageUp/PageDown…）保持出厂默认全 Any 不动。
    /// 动作照旧排队到游戏线程（<c>KeyboardPoller</c> 里调 <c>Utils.TryRunOnGameThread</c>），线程亲和性不变。</para>
    ///
    /// <para><b>本轮哪些不给玩家改</b>（计划 §六）：与游戏撞车的那批（方向键、退格、ESC、E）
    /// 与开发键（<c>Ctrl+E</c>/<c>Ctrl+Z</c> 四路）登记成 <c>playerEditable: false</c>——
    /// 功能一字不改，只是不进「键位设置」界面。
    /// <para>2026-12-13 变更：<b>回车那三条（锁定/传送/解锁全部）改成玩家可改</b>（用户拍板），
    /// 它们之间与其它功能键之间一律"一个键位组合只归一个功能"，撞了在改键时当场拦下。</para></summary>
    public static void RegisterAll()
    {
        // ══ 以下 = 玩家能在「键位设置」里改的那些（F3 → 键位设置 → 分类顺序照下面走）════
        // 登记顺序 = 菜单里的显示顺序（用户 2026-10-11 定稿：扫描 6 → 播报 6 → 菜单与操作 9，
        // 播报那一组 2026-10-13 多了一条 Shift+H＝气力/神力，2026-11-29 再多一条 Alt+F1＝实时帧率播报，2026-12-09 该条改绑 Ctrl+F1），
        // 不是按"键"归堆、也不是按历史改动顺序。同一物理键上的多条靠修饰键区分，
        // 取"先登记先赢"——所以带修饰键的写在裸键后面，**裸键那一条必须明写"不许按"**
        // （上面类注释那段：写漏了就会把后面的组合键整条盖住）。

        // ── 扫描 6 条（2026-10-03 用户键位表；反向 = 加 Shift）──
        // 全部走 KeyboardHotkeys：守卫口径与手柄那套一致（非游戏内/教学/输入页面/mod 的门开着 → 静默）。
        // 2026-10-06 起"按着 Shift"只影响 O/U/I 的正反向，Ctrl/Alt 一律不参与
        // （老那套按着 Ctrl 时三个扫描键会整条消失；跑着按 O/U/I 会念反方向的账，
        // 因为正向和反向在只有一个目标时念的是同一句，见 docs/键盘键位表-20261003.md §四）。
        // 正向与反向是两条独立条目（用户 2026-10-11 拍板"方案乙"）：改了正向，反向还留在 Shift+O，
        // 反向也可以被玩家绑成不带 Shift 的裸键——不做任何成对联动。
        // 正向三条明写 shift: No（2026-10-11 修正）：不然"全 Any"的正向会把 Shift+O/U/I 整条盖住。
        KeyTable.Add("kb.scan.interact", "扫描交互物", EKeys.O, KeyboardHotkeys.InteractScan,
                     shift: KeyTable.Req.No);
        KeyTable.Add("kb.scan.interactBack", "反向扫描交互物", EKeys.O, KeyboardHotkeys.InteractScanBack,
                     shift: KeyTable.Req.Yes);
        KeyTable.Add("kb.scan.building", "扫描建筑", EKeys.U, KeyboardHotkeys.BuildingScan,
                     shift: KeyTable.Req.No);
        KeyTable.Add("kb.scan.buildingBack", "反向扫描建筑", EKeys.U, KeyboardHotkeys.BuildingScanBack,
                     shift: KeyTable.Req.Yes);
        KeyTable.Add("kb.scan.enemy", "扫描怪物", EKeys.I, KeyboardHotkeys.EnemyScan,
                     shift: KeyTable.Req.No);
        KeyTable.Add("kb.scan.enemyBack", "反向扫描怪物", EKeys.I, KeyboardHotkeys.EnemyScanBack,
                     shift: KeyTable.Req.Yes);
        // ── 播报 7 条 ──
        // \ 这个键上三个动作：裸键 = 报**声呐所指方位**（2026-10-24 起，原来是"报锁定目标方位"）、
        // Alt+\ = 声呐信标、Shift+\ = 当前坐标
        // 裸键明写"Shift 与 Alt 都不许按"（2026-10-11 修正），否则后两条按不出来。
        // 2026-10-24：条目 ID 故意**不改**（还是 kb.speak.heading）——玩家以前在「键位设置」里改过的键
        // 继续有效，只是这个位置上的功能换成了"报声呐所指方位"；名字跟着改，菜单里一听就知道。
        KeyTable.Add("kb.speak.heading", "报声呐方位", EKeys.Backslash, KeyboardHotkeys.SpeakBeaconHeading,
                     shift: KeyTable.Req.No, alt: KeyTable.Req.No);
        // ] = 报**下一节点方位**（2026-10-24 用户新定的键：原来那句在 \ 上，用户要求挪到"反斜杠左边那个键"）。
        // 这个物理键上只有这一条，修饰键不设限（按着 Shift 疾跑时也认，与 2026-10-06 那套口径一致）。
        KeyTable.Add("kb.speak.nextnode", "报节点方位", EKeys.RightBracket, KeyboardHotkeys.SpeakNextNode);
        KeyTable.Add("kb.speak.coords", "报当前坐标", EKeys.Backslash, KeyboardHotkeys.SpeakCoords,
                     shift: KeyTable.Req.Yes);
        // H 自身状态（=手柄那一下：类型二 X / 类型一 RB）。
        // 2026-10-13 同日：气力/神力热键从 P 改绑到 Shift+H（用户报"P 与游戏的拍照键冲突"），
        // 于是 H 这个物理键上挂了两行 → 裸键这一条必须明写"不许按 Shift"（上面类注释那段的老坑：
        // 全 Any 的裸键排在前面会把后面的 Shift+H 整条盖住，`KeyTable.SelfCheck` 也会报警）。
        // 代价只有一个、且与 O/U/I 的正反向同款：**按着 Shift（疾跑）时按 H 念的是气力/神力，
        // 不再念全量状态**；裸按 H 一字未变。想查全量状态就松开 Shift 再按。
        // 2026-11-12：补 `alt: Req.No`——同一天新加了 Alt+H（报元气）。不补的话这条对 Alt
        // 不设限，`Match` 会先命中它，Alt+H 那条一辈子按不出来（遮蔽检查专盯这个）。
        // 裸按 H、Shift+H(气力/神力) 一字不动；Alt+H 从"念全量状态"变成"念元气"。
        KeyTable.Add("kb.speak.status", "报自己状态", EKeys.H, KeyboardHotkeys.SpeakSelfStatus,
                     shift: KeyTable.Req.No, alt: KeyTable.Req.No);
        // Shift+H 气力/神力（=手柄双击 X / 双击 RB，2026-10-13 用户点名的新热键）。
        // **先给的 P、同日改到这里**：P 在 `_DS`/`_MH` 那两组 IMC 变体里是**拍照模式的键**
        // （`docs\键盘键位表-20261003.md` §七 记过"只有拍照模式的 P"），玩家一按就把相机举起来。
        KeyTable.Add("kb.speak.staminaEnergy", "报气力神力", EKeys.H, KeyboardHotkeys.SpeakStaminaEnergy,
                     shift: KeyTable.Req.Yes);
        // Alt+H 化身元气/法宝元气（= 手柄类型二三连 X / 类型一三连 RB，2026-11-12 用户点名的新热键，
        // 原话"加能听当前化身元气和法宝元气的按键…只播报数值类型就行"）。念法：
        // 「化身元气50%，法宝元气30%」——不加冒号、不念"满了"、上限为 0（没精魄/没法宝/新手）就念 0%。
        // **必须配上面 status 那条补的 `alt: Req.No`**，理由见那条注释（遮蔽）。
        KeyTable.Add("kb.speak.vigorFabao", "报元气", EKeys.H, KeyboardHotkeys.SpeakVigorFabao,
                     shift: KeyTable.Req.No, ctrl: KeyTable.Req.No, alt: KeyTable.Req.Yes);
        // Y 报锁定目标血量（2026-10-15 由 G 挪过来，玩家反馈"按 G 会同时召唤筋斗云"）。
        // 冲突是真的，解包实锤：`IMC_Ride` 里 `G` = `IA_B1RideMount`（上/下坐骑，筋斗云那套骑乘动作）
        // ——§七 那份 IMC 核对表早就记着"骑乘上下文 G = 上/下坐骑"（2026-10-03 当时选择保留 G），
        // 直到玩家在第六章实际踩上才报回来。**换 `Y` 而不是别的键**：
        // 世界里游戏一个键都没绑 Y（`IMC_Move`/`IMC_Skill`/`IMC_SpellAndUseItem`/`IMC_Ride` 等逐个核过），
        // 唯一挨着的是界面上下文 `IMC_GSUI` 的 `IA_GSUITips`（提示）——它被 `WorldKeyOk` 那道
        // "输入型页面静默"挡在外面（与 `H`=界面里确认、`O`/`U`/`I`=GM 上下文同一套口径）。
        // 唯一一处要按修饰键要求的地方：**这个物理键上曾经还挂着调试版的两条 `Ctrl+Y`**
        // （真实轨迹录制；2026-10-19 按用户要求整对挪到 `Ctrl+Z` / `Ctrl+Shift+Z`，见下面那段注释）。
        // 那一笔 `ctrl: Req.No` 留着不撤：Y 上没有别的条目，撤了也只是让"Ctrl+Y 也报血量"，
        // 而万一以后开发键挪回 Y，这条又会救一次命（`SelfCheck` 的遮蔽检查专盯这个，写法与
        // `O`/`\`/`回车`/`E`/`Tab` 同款）。`Shift`/`Alt` 不排：Y 上没有别的条目，
        // 保住"按着 Shift 疾跑时也能按"这条 2026-10-06 的老口径。
        KeyTable.Add("kb.speak.vitals", "报锁定目标血量", EKeys.Y, KeyboardHotkeys.SpeakLockVitals,
                     ctrl: KeyTable.Req.No);
        // N 朗读当前物品/装备/技能描述（手柄 Y 键的键盘等价键，同一段实现）。
        // 键位表原本写的是 V，实机核对游戏自带键位后改成 N：游戏世界里 V = 棍花、界面里 V = 排序
        // （Enhanced Input 的 IMC_Skill / IMC_GSUI 实锤），按 V 会一边念描述一边把背包排序。
        // N 在游戏世界里与界面里都空着（同一份 IMC dump 核过），2026-10-03 用户拍板换 N。
        KeyTable.Add("kb.speak.itemDesc", "念物品描述", EKeys.N, OnDescKey);
        // F1 报当前帧率（2026-11-28 用户要求「加一个按 F1 播报当前画面帧率就可以」）。
        // F1 原来那条「场景/页面状态播报」2026-10-02 已按用户要求整块删掉（见类注释），此后这键一直空着，
        // 与游戏也没有撞车（游戏世界里 F 系键一个都没绑）。算法/取数见 FpsSpeaker。
        // **修饰键沿革**：2026-11-28 加 `Shift+F1` 硬件播报时给这条补过 `shift: Req.No`（同键先登记先赢，
        // 不补就轮到硬件那条）；2026-12-09 用户要求**删掉 `Shift+F1` 硬件播报**（原话：「大部分读屏软件
        // 有资源监控的效果，把 mod 里关于 shift 的功能去掉，让玩家自己看自己电脑的资源占用和温度」），
        // 于是那条连同这条的 `shift: Req.No` 一起撤掉——现在按着 Shift 疾跑时按 F1 也念帧率。
        // `alt: Req.No` 留着：同键还有第三条 `Ctrl+F1`（实时帧率播报开关），不补这一笔按 `Ctrl+F1` 会先命中这条。
        // **2026-12-09 二次改键**：那条开关从 `Alt+F1` 挪到 `Ctrl+F1`，于是这条还得补 `ctrl: Req.No`
        // （同样道理：不排 Ctrl，按 `Ctrl+F1` 命中的还是这条，开关永远按不出来）。
        KeyTable.Add("kb.speak.fps", "播报帧率", EKeys.F1, KeyboardHotkeys.SpeakFps,
                     ctrl: KeyTable.Req.No, alt: KeyTable.Req.No);
        // Ctrl+F1 = 实时帧率播报开/关（2026-11-29 用户要求：「长按 f1 可以开启实时帧率播报，每 1 秒
        // 播报一次当前帧率」→「改成 alt+f1 吧」→ 当天又定「不要长按，按一下就切」；
        // **2026-12-09 再改成 `Ctrl+F1`**：`Alt+F1` 被 NVIDIA 的"保存截图"全局快捷键抢走了
        // （用户按一次就存一张图，游戏和 mod 都收不到这一下；实证是 `Videos\NVIDIA\Black Myth  Wukong\`
        // 里 11 张截图，时间与他按 Alt+F1 的那几下完全对上）。Ctrl+F1 在 NVIDIA / 游戏 / 系统里都空着）。
        // 开/关口径、每秒整点、绝对优先、只在战斗主界面念，全在 FpsSpeaker 的类注释里。
        // **写在 F1 那两条之后、且 shift/ctrl/alt 三个都写死**：同键几条靠修饰键区分，
        // 前面那条已经明写 `ctrl: No` / `alt: No`，几条互不遮蔽（SelfCheck 的遮蔽检查会验）。
        KeyTable.Add("kb.fps.realtime", "实时帧率播报", EKeys.F1, KeyboardHotkeys.ToggleRealtimeFps,
                     shift: KeyTable.Req.No, ctrl: KeyTable.Req.Yes, alt: KeyTable.Req.No);
        // ── 菜单与操作 9 条 ──
        // 声呐信标（Alt+\）与"报声呐方位"共用一个物理键，登记在它后面（先登记先赢）。
        KeyTable.Add("kb.beacon.toggle", "声呐信标开关", EKeys.Backslash, KeyboardHotkeys.ToggleBeacon,
                     alt: KeyTable.Req.Yes);
        // L = 披挂页玩家属性菜单（手柄左摇杆单击）；世界里与界面里都空着
        KeyTable.Add("kb.ui.playerAttr", "属性菜单（披挂页）", EKeys.L, KeyboardHotkeys.TogglePlayerAttrMenu);
        // Tab = 导航中主动重询路线（手柄左摇杆双击）。Tab 在背包/披挂页是游戏自己的「对比」/地图分组，
        // 所以 RepathRoute 只在"真在导航 + 不是输入型页面"时才响应，见那个方法的注释。
        // 排掉 Alt：Alt+Tab 是切窗口的常用键，按下去那一瞬游戏还算前台，不排掉就会顺手重询一次路线。
        // 2026-10-11 修正：这句"排掉 Alt"必须**真的写进表里**（alt: No）——搬家时误以为
        // "没配上就什么都不做"能代替它，结果全 Any 的 Tab 连 Alt+Tab 也一并认了（那次回归的一处）。
        KeyTable.Add("kb.route.repath", "重刷导航路线", EKeys.Tab, KeyboardHotkeys.RepathRoute,
                     alt: KeyTable.Req.No);
        // F2 剧情站点菜单开/关（等价手柄"长按上键"：门开着=返回/退出，传送确认框=取消，Idle=开门）
        KeyTable.Add("kb.menu.story", "剧情站点菜单", EKeys.F2, OnStoryMenuKey);
        // F3 → 设置菜单呼出/关闭（2026-10-02 由 Ctrl+Z 改为 F3，用户指定键位）。
        // 复查门开着时这一下改去关复查门，理由见 OnMenuKey 的注释。
        KeyTable.Add("kb.menu.settings", "设置菜单", EKeys.F3, OnMenuKey);
        // PageUp / PageDown = 鼠标滚轮上 / 下（战斗中换丹药格，2026-10-06 用户要求）。
        // 游戏里这两个键一个都没绑（同一份 IMC dump 核过），走的是与 J/K 同一条"注入鼠标消息"通道；
        // 注入之后由挂在 BI_ShortcutItemCS.UpdateGrid 上的补丁念出选中格，见 MouseHoldKeys/QuickItemSelectPatch。
        KeyTable.Add("kb.item.wheelUp", "丹药格往前", EKeys.PageUp, MouseHoldKeys.WheelUp);
        KeyTable.Add("kb.item.wheelDown", "丹药格往后", EKeys.PageDown, MouseHoldKeys.WheelDown);
        // ;（分号）= 视角回中（2026-10-23 用户需求：「按一下把镜头转回角色正前方」）。
        // 键位沿革：用户最初提的是**大小写切换键**，实机前改成右边 L 的这颗分号——理由是本 mod
        // 不给系统留副作用：CapsLock 按一下会把系统大写状态翻一次（键盘灯变），用户不要这个。
        // 为什么 `;` 干净：① 游戏本体没用它——`E:\mod\_tools\out-imc` 那份 20 个 IMC 的 dump 里
        // 一条 `Semicolon` 都没有（世界里/界面里/骑乘/GM 全查过）；② mod 自己的表里也没有别的条目占它
        // （`KeyTable.cs` 只有名字映射，没有绑定）；③ 玩家可改，嫌不顺手的自己在「键位设置」里换。
        // 不写修饰键要求（全 Any）：这是 2026-10-06 的老口径「按着 Shift 疾跑时也要能按」；
        // 这颗键上没有别的条目，不存在遮蔽问题（`SelfCheck` 的遮蔽检查会替这条兜底）。
        KeyTable.Add("kb.camera.recenter", "视角回中", EKeys.Semicolon, CameraTurnKeys.RequestRecenter);
        // Shift+`;` 在 UE 里可能被报成 `:`（`EKeys.Colon`）——同功能的别名，不进「键位设置」。
        // 为什么要防这一手、以及它为什么在玩家改键后自动失效，见 OnShiftSemicolonRecenter 的注释。
        KeyTable.Add("kb.camera.recenter.colon", "视角回中（Shift+分号）", EKeys.Colon,
                     OnShiftSemicolonRecenter, playerEditable: false);

        // ══ 回车那三条（锁定/传送/解锁全部）：2026-12-13 起玩家可改 ══
        // 这一条键上挂三个动作，所以必须写死修饰键要求（全表唯一"不敢不写"的一组）：
        //   回车       = 世界里锁定刚扫到的目标
        //   Shift+回车 = 传送到当前锁定目标（要求 Shift、且不按 Alt/Ctrl）
        //   Alt+回车   = 解锁全部锁定目标（要求 Alt、且不按 Shift/Ctrl）
        // 三个修饰键必须全写死：漏写一个，这条全 Any 的裸键就会把同键上的另两条整条吃掉
        // （2026-10-11 玩家反馈"Shift+回车 / Alt+回车 双双失灵"的正是这个）。
        // 三条各自独立改（要改哪个改哪个，互不联动——用户 2026-12-13 拍板）。
        // 「门内回车 = 确认」不在这三条里，它是写死的固定键——见 TryFixedMenuEnter。
        KeyTable.Add("kb.world.lock", "锁定目标", EKeys.Enter, KeyboardHotkeys.LockScannedTarget,
                     shift: KeyTable.Req.No, ctrl: KeyTable.Req.No, alt: KeyTable.Req.No);
        KeyTable.Add("kb.lock.teleport", "传送到锁定目标", EKeys.Enter, KeyboardHotkeys.TeleportToLockedTarget,
                     shift: KeyTable.Req.Yes, ctrl: KeyTable.Req.No, alt: KeyTable.Req.No);
        KeyTable.Add("kb.lock.unlockAll", "解锁全部目标", EKeys.Enter, KeyboardHotkeys.UnlockAllLocks,
                     shift: KeyTable.Req.No, ctrl: KeyTable.Req.No, alt: KeyTable.Req.Yes);

        // ══ 以下 = 不开放给玩家改的键（与游戏撞车的那批 + 开发键）════
        // 功能一字不改，只是 playerEditable: false → 不进「键位设置」界面。
        // 上下左右 → 复查门 > 设置菜单 > 披挂页属性菜单 > 剧情菜单（前一扇开着，后面的就听不见）。
        // 键盘方向键在游戏里没绑功能（用户 2026-09-21 实机确认），可以安全借用。
        // 2026-09-23 定下的顺序是"复查优先"；2026-10-03 把剧情菜单接在最后一级。
        // 不开放改键的理由：这 4 个键在 mod 里是"门内导航 + 转镜头"两个用途（转镜头那半在
        // CameraTurnKeys，自己轮询 VK），要改就得两处一起改，见 docs/键位配置表-20261011.md §六.5。
        KeyTable.Add("kb.key.up", "方向上", EKeys.Up, OnUpKey, playerEditable: false);
        KeyTable.Add("kb.key.down", "方向下", EKeys.Down, OnDownKey, playerEditable: false);
        KeyTable.Add("kb.key.left", "方向左", EKeys.Left, OnLeftKey, playerEditable: false);
        KeyTable.Add("kb.key.right", "方向右", EKeys.Right, OnRightKey, playerEditable: false);
        // 退格（Backspace）：mod 的门开着 → 老行为（设置菜单逐层退 / 关复查门）；
        // 门没开而在游戏界面里 → 当手柄 B 用：先试"子菜单退一层"（土地庙/申猴/复战结算那三处页面的菜单树，
        // 键盘版 FMenuHelper.TryBack，见 MenuTreeBack），退不动再注入一下鼠标右键
        // （= 游戏自己的 IA_GSUIBack = 返回上一层/关页面，2026-10-05 用户要求；
        // 2026-10-06 用户选"方案A"补上退一层，见 UIActionBack 与 docs/键盘键位表-20261003.md §十九）。
        // 改键态里它另有身份（= 取消改键）：2026-12-13 起在 KeyCapture 收键口第一道就拦掉，走不到这里。
        KeyTable.Add("kb.ui.back", "退格", EKeys.BackSpace, UIActionBack.OnBackspace, playerEditable: false);
        // ESC → 直接关掉此刻开着的 mod 门（设置菜单 / 复查门），2026-10-04 深夜用户追加，见 OnEscapeKey。
        // 用户明确知道会与游戏自己的 ESC（返回/暂停）撞车，还是要这一条。
        // 改键态里它另有身份（= 取消改键，同样在 KeyCapture 收键口第一道处理）。
        KeyTable.Add("kb.door.close", "ESC", EKeys.Escape, OnEscapeKey, playerEditable: false);
        // E 剧情菜单内确认当前项（只在 mod 自己的菜单里响应；游戏里 E 是交互键，绝不碰）。
        // 明确排掉 Ctrl：它跟开发键 Ctrl+E / Ctrl+Shift+E 共用一个键（稳定版没有那两条，排掉也无害）。
        // 2026-10-11 修正：这句"排掉 Ctrl"必须真的写进表里（ctrl: No）——搬家时漏写，
        // 结果全 Any 的 E 把 Ctrl+E / Ctrl+Shift+E 也吃掉了（调试版才有的两条，顺手一并修好）。
        KeyTable.Add("kb.menu.confirm", "菜单确认（E）", EKeys.E, OnConfirmKey,
                     ctrl: KeyTable.Req.No, playerEditable: false);
        // 2026-10-04 用户要求统一入口：锁定全部收到回车（按最后一次扫描的类型分发，见
        // KeyboardHotkeys.LockScannedTarget），**Alt+O/U/I 三个锁定键随之删除**（当天二次追加）；
        // 传送从 Alt+Shift+U/I 三键改成 Shift+回车一键（按"当前锁定的那个目标"分发）。

        // ── 开发功能：路线录制 / 真实轨迹录制（2026-10-06 用户要求，从归档分支捞回）──
        // 这两条键 2026-09-21 起就在用（route-record.jsonl / trail-record.jsonl 里的实录都是它们录的），
        // 2026-10-02 随"五个开发功能整块移出主线"一起消失（归档在分支 archive/dev-features-20261002）；
        // 这次**只捞这两个**，战斗捕获 / 全量单位清单导出 / 技能表同步仍留在归档分支。
        //   Ctrl+E        = 路线录制开/关：mod 每次问出并采纳的导航路线（发起导航/切换目标/玩家重询/
        //                   CG 恢复重询/接力换段/截断续航/偏离重规划）整条落 route-record.jsonl
        //   Ctrl+Shift+E  = 清空 route-record.jsonl（计数归零 + 删文件）
        //   Ctrl+Z        = 真实轨迹录制开/关：20Hz 录玩家**真实走过**的坐标+朝向 → trail-record.jsonl
        //   Ctrl+Shift+Z  = 清空**全部**轨迹（正在录就先停再清，播报清掉了几段/几点；2026-10-13 用户口径）
        // **2026-10-19 用户要求把这一对从 `Ctrl+Y` / `Ctrl+Shift+Y` 挪到 `Z`**（原话「录制实时轨迹的那个
        // 功能又出问题了…你先把那个录制实时轨迹的功能移到 ctrl+z，ctrl+shift+z 是删除所有录制的轨迹」）。
        // 为什么 Z 能接：① mod 自己的键位表里 Z 一个条目都没有（`KeyTable.cs:382` 只有名字映射），
        // 不会像 Y 那样跟"报锁定目标血量"抢同一个物理键、也不必再靠 `ctrl: No` 互相让路；
        // ② 游戏里裸 Z 是"劈棍式"（Z/X/C = 劈棍/立棍/戳棍），但**带 Ctrl 的组合游戏不认**
        // ——与"游戏裸 E = 交互、而 Ctrl+E 用了大半年没冲突"同一条口径（IMC 的组合键要求是严格的）。
        // 实机第一次按的时候留意一下：万一真在战斗里把姿态切了，说明这一版 IMC 不严格，
        // 那就换一个不挂任何世界动作的键（改这一处 + `TrailRecorder` 里的提示字即可）。
        // 2026-10-13 当天曾给 ClearAll 再挂一条"只要求 Shift"的兜底别名 Shift+Y（起因：11:01:13 实机日志里
        // Ctrl+Shift+Y 被读成 Shift=是/Ctrl=否 而落空），**同一天又按用户要求撤掉**——裸 Shift+Y 少一道修饰键、
        // 更容易被顺手按到，而这一按是不可撤销的整份清空。现在清空只剩 `Ctrl+Shift+Z` 一条（当时叫 Ctrl+Shift+Y）。
        // 组合键用"按没按着 Shift"互相区分，各管一件事（老那套靠加载器修饰键精确匹配，
        // 现在由 KeyboardPoller 在同一拍读 Ctrl/Shift，语义一致）。
        // **前一条必须明写 shift: No**（2026-10-11 修正）：不然"Ctrl+E"会把"Ctrl+Shift+E"整条吃掉
        // （只写 ctrl: Yes 不等于"另一个不许按"——漏了这一笔，两条组合键就并成一条了）。
        // 同理，任何"只要求 Shift"的别名都必须明写 ctrl: No，否则它会把 Ctrl+Shift+X 也认下来
        // （Match 是"从前往后取第一条匹配的"）——这条是 2026-10-13 那条 Shift+Y 别名留下的教训（同日已撤）。
        // 游戏自己的 IMC 里没有 Ctrl+E / Ctrl+Z（只有裸 LeftControl），不会抢游戏功能。
        // **只在调试版存在**：稳定版（-p:Stable=true）定义 WKA_STABLE，本块整个不编译，
        // 玩家包里没有这两个键，tools\package-stable.ps1 的第 ⑨ 道自检也按类型名断言它们不在包里。
        // 不进改键界面（playerEditable: false）。
#if !WKA_STABLE
        KeyTable.Add("kb.diag.routeRecord", "Ctrl+E", EKeys.E, RouteRecorder.Toggle,
                     ctrl: KeyTable.Req.Yes, shift: KeyTable.Req.No, playerEditable: false);
        KeyTable.Add("kb.diag.routeClear", "Ctrl+Shift+E", EKeys.E, RouteRecorder.Clear,
                     ctrl: KeyTable.Req.Yes, shift: KeyTable.Req.Yes, playerEditable: false);
        KeyTable.Add("kb.diag.trailRecord", "Ctrl+Z", EKeys.Z, TrailRecorder.Toggle,
                     ctrl: KeyTable.Req.Yes, shift: KeyTable.Req.No, playerEditable: false);
        KeyTable.Add("kb.diag.trailClear", "Ctrl+Shift+Z", EKeys.Z, TrailRecorder.ClearAll,
                     ctrl: KeyTable.Req.Yes, shift: KeyTable.Req.Yes, playerEditable: false);
#endif

        // ── 开发功能：性能录制（F4 开/关，2026-11-29）──
        // 干的事：F4 开录 → 每秒往 mod 目录 `WkAccess.perf-<时间戳>.csv` 落一行
        // （帧率 + CPU/GPU 占用与温度 + 显存/功耗/频率/降频原因 + 是否在战斗中 + 备注）→ 再按 F4 停并落盘。
        // 本体在 BM\UI\PerfRecorder.cs；用户原话「按下某个按钮后就开始不断收集…等我再次按下这个键就停止，
        // 然后生成一个文件，我会让你来评估」→「用 f4 吧」。
        // **裸 F4 把三个修饰键都写死**：同键上还挂着 Ctrl+F4 / Ctrl+Shift+F4（下面那对主线串链），
        // 不写死的话"全 Any"的这条会把那两条整条盖住（KeyTable 类注释那个坑，SelfCheck 遮蔽检查会验）。
        // 不进改键界面：调试用的东西，不占玩家那张键位表。
        // **2026-12-09 多一档「开发版·仅性能录制」**（-p:DevPerf=true ⇒ 同时定义 WKA_STABLE 与 WKA_DEV_PERF）：
        // 这一档里 F4 / Shift+F4 是**唯一**带回来的两个开发键（用户口径「相较于稳定版，只多一个 f4 和 shift+f4」），
        // 上面那对路线录制/轨迹录制与下面那对主线串链在这一档照旧不编译、不进包。
#if !WKA_STABLE || WKA_DEV_PERF
        KeyTable.Add("kb.perf.record", "F4 性能录制", EKeys.F4, KeyboardHotkeys.TogglePerfRecord,
                     shift: KeyTable.Req.No, ctrl: KeyTable.Req.No, alt: KeyTable.Req.No, playerEditable: false);

        // Shift+F4 = 清理**全部**性能录制文件（2026-12-05 用户要求：「加一个 shift+f4，按下后是清理性能记录」）。
        // 删 mod 目录下所有 `WkAccess.perf-*.csv`；正在录的那份先停再删（写句柄不关就删不掉）。
        // 修饰键同样写死：shift Yes / ctrl No / alt No —— ctrl 必须是 No，否则它会把主线串链的
        // `Ctrl+Shift+F4` 也认下来（KeyTable 从前往后取第一条匹配，这条排在它前面）。
        // 不可撤销的动作挂组合键（与 `Ctrl+Shift+Z` 清轨迹同一思路），别裸按。
        KeyTable.Add("kb.perf.clear", "Shift+F4 清理性能记录", EKeys.F4, KeyboardHotkeys.ClearPerfRecords,
                     shift: KeyTable.Req.Yes, ctrl: KeyTable.Req.No, alt: KeyTable.Req.No, playerEditable: false);
#endif

#if !WKA_STABLE
        // ── 开发功能：主线串链录制（Ctrl+F4 / Ctrl+Shift+F4，2026-10-15，第一章「主线地图网」）──
        // 2026-11-29：裸 F4 让给性能录制，这一对**整体挪到 Ctrl+F4 / Ctrl+Shift+F4**（用户同日定「用 f4 吧」）。
        // 干的事见 docs\第一章主线地图网-规划.md：Ctrl+F4 弹线路菜单 → ↑↓ 选 → **回车**开跑；
        // Ctrl+Shift+F4 立刻停；退格取消；ESC 关门。跑批本体在 BM\Diag\MainLineChainRecorder.cs。
        // **Ctrl+F4 那条也必须明写 shift/alt: No**（2026-10-11 那条老坑）：不写的话它会顺带吃掉
        // Ctrl+Shift+F4，停止键当场失效（同 Ctrl+E / Ctrl+Shift+E 那对的处理）。
        // 它还会往 KeyBindings.TryFixedMenuEnter 的分发链里加一支（排在"世界里锁定目标"之前）、
        // 往 ↑↓ 与退格/ESC 各加一支——都只在菜单开着时响应，别的时候一个字节都不动。
        KeyTable.Add("kb.diag.chainMenu", "Ctrl+F4 主线串链", EKeys.F4, MainLineChainRecorder.OnHotkey,
                     shift: KeyTable.Req.No, ctrl: KeyTable.Req.Yes, alt: KeyTable.Req.No, playerEditable: false);
        KeyTable.Add("kb.diag.chainStop", "Ctrl+Shift+F4 停止串链", EKeys.F4, MainLineChainRecorder.RequestStop,
                     shift: KeyTable.Req.Yes, ctrl: KeyTable.Req.Yes, alt: KeyTable.Req.No, playerEditable: false);
#endif

        // J / K 已在上面的表中登记（按住型）；方向键转镜头那一路仍由 A11yMod/CameraTurnKeys.cs
        // 自己轮询 GetAsyncKeyState（转镜头要的是按住连续转、松手就停，且要能"让位给门"，
        // 不是"按一下"）：到 2026-10-11 为止，还在每拍轮询的只剩它一条。

        // 绑了哪些键、以及"按了没反应怎么查"，都打在 KeyboardPoller.Start() 那两行日志里
        // （实机若某个键没反应，先看那里有没有它）。这里不再重复打一遍整张键位表。

        // Y（手柄）→ 朗读当前聚焦背包物品的描述（2026-08-14 实测：RegisterGamePadBind 有效，
        // 保持加载器绑定通道；勿改 XInputPoller 双通道——会双播报）。
        // 这是**最后一条还没搬进 mod 的键位**（键位归游戏、本轮不开放玩家改，见配置表 §四）。
        Utils.RegisterGamePadBind(CSharpModBase.Input.GamePadButton.Y, SpeakCurrentItemDescription);

        // 注意：右键（交互物扫描）/ 下十字（怪物扫描）由 XInputPoller 处理
        // （加载器手柄绑定对模拟扳机键触发不灵敏；2026-10-10 §四.7·7.3 之前是每拍读 wButtons，
        //   现在订的是游戏手柄按键事件，判据与动作体未改）
        // 2026-08-11：F7（系统路线导航）已按用户要求整体移除——与锁槽导航重复，多余。
    }

    /// <summary>F3：复查门开着 → 关复查门；否则 → 开/关设置菜单。
    /// <para><b>2026-10-04 深夜用户要求：F3 与 F2 同口径，只在战斗主界面能开</b>
    /// （刚进游戏的主菜单、背包、各种非战斗主页面一律不响应）——闸在
    /// <see cref="MenuGate.CanOpenInBattle"/>（<see cref="SettingsMenu.Open"/> 里），
    /// 这个回调本身不判，因为"关门"这一半必须畅通无阻。</para>
    /// <para>为什么这一个键要管复查门：2026-10-02 撤掉 Ctrl+L 之后，设置菜单首页那条「复查记录」
    /// （<see cref="SettingsRegistry"/> 里 EnterAction 调 ReviewMode.Toggle）是**唯一**的开门入口，
    /// 而菜单自己在复查门开着时是拒绝打开的（互斥，<see cref="SettingsMenu.Open"/>）。
    /// 不放这一手，进了复查就只能靠热重载（**Ctrl+F5**，B1CSharpLoader 的那一下；
    /// 2026-10-15 更正：这里原写成 Ctrl+R，而仓库里 Ctrl+F5 共 11 处（BuildInfo 2 / ModMain /
    /// SpatialBeep 2 / SpeechHistory / SettingsRegistry 2 / BattleDamageMonitor / SummonKeeper 2），
    /// 按多数口径改回来）或重启游戏出来。</para>
    /// <para>口径：这一下是"关一眼复查"，会语音播报"复查关闭"，不会静默改状态；
    /// 复查记录本身（内存 + 复查记录.txt）一条不丢。</para></summary>
    static void OnMenuKey()
    {
        try
        {
            if (ReviewMode.IsOpen) { ReviewMode.Toggle(); return; }
            SettingsMenu.Toggle();
        }
        catch (Exception ex) { A11yLog.Error($"[键位] F3 处理异常: {ex.Message}"); }
    }

    /// <summary>ESC（2026-10-04 深夜用户追加）：直接关掉此刻开着的 mod 门——设置菜单 / 复查门。
    ///
    /// <para><b>用户原话</b>：「再加一个 esc 键也能直接退出 Mod 的设置页面，我知道会误触到背包页面里，
    /// 但我是经过了考量的，你做就是」。所以这里**一道额外守卫都不加**（不看游戏内/不看页面/不看窗口）：
    /// 门开着就关。这也是 F3 上了战斗主界面闸之后的必要配套——门开着时人可能已经走进背包/土地庙，
    /// 那时 F3 被 <see cref="MenuGate.CanOpenInBattle"/> 挡着不开新门（关门那半仍然通），
    /// ESC 就是那条"无论人在哪都能出来"的路。</para>
    ///
    /// <para><b>分发口径与 F3 逐字一致</b>（都走"复查门优先"）：复查门开着 → <see cref="ReviewMode.Toggle"/>
    /// 关复查（念"复查关闭"）；设置菜单开着 → <see cref="SettingsMenu.Close"/>（念"设置菜单关闭"）；
    /// <b>两扇门都不开 → 一个字节都不做</b>，绝不碰游戏自己的 ESC（暂停菜单/背包返回照旧原生行为）。</para>
    ///
    /// <para><b>已知副作用（用户点名接受）</b>：ESC 在游戏里是"返回/暂停"，所以背包里按 ESC 会
    /// 一边关背包、一边关 mod 的门；两条路各干各的，不互相影响（mod 这边不吞按键，
    /// 加载器那套 <c>RegisterKeyBind</c> 本来也只有"多一个回调"，没有"拦下"。</para></summary>
    static void OnEscapeKey()
    {
        try
        {
            // 改键态里 ESC 由 KeyCapture 自己认成"取消改键"（2026-12-13 起在收键口第一道处理，
            // 这里只在它没挡住时兜底一次，防止哪天收键口顺序变了把菜单一起关掉）
            if (KeyCapture.IsActive)
            {
                A11yLog.Info("[键位] ESC 取消改键（兜底：正常应在 KeyCapture 里就吃掉）");
                KeyCapture.Cancel();
                A11yTolk.Speak("已取消改键", interrupt: true, bypassSuppress: true);
                return;
            }
            if (ReviewMode.IsOpen) { A11yLog.Info("[键位] ESC 关复查门"); ReviewMode.Toggle(); return; }
            if (SettingsMenu.IsOpen) { A11yLog.Info("[键位] ESC 关设置菜单"); SettingsMenu.Close(); return; }
#if !WKA_STABLE
            // 串链菜单（开发功能，F4）：开着就关掉这个门（与上面两扇"门开着就关"同口径）
            if (MainLineChainRecorder.HandleEscape()) return;
#endif
        }
        catch (Exception ex) { A11yLog.Error($"[键位] ESC 处理异常: {ex.Message}"); }
    }

    /// <summary>↑：四扇门按优先级分发 —— 复查门开着 → 复查上一条（与加设置菜单之前一致）；
    /// 设置菜单开着 → 菜单上一项；披挂页属性菜单开着 → 属性菜单上一项（手柄左摇杆单击开的那扇）；
    /// 剧情菜单开着 → 上一站（线路表里就是上一条线路）。都不开 → 静默。
    /// <para>日志（2026-10-03 诊断）：只在"真分发给某扇门"时留一行 Info
    /// —— 设置菜单那一支不记（它自己的动作日志已经够用），免得方向键把日志刷满。</para></summary>
    static void OnUpKey()
    {
        // 玩家真按了导航键（2026-12-05）：确认弹窗那边"题面优先"的闸立刻让路
        ConfirmSpeaker.NotifyPlayerNav();
        // 串链菜单（开发功能，F4）：开着时整表归它；没开返回 false，下面一个字不变
#if !WKA_STABLE
        if (MainLineChainRecorder.HandleUp()) return;
#endif
        if (ReviewMode.IsOpen) { A11yLog.Info("[键位] ↑ 复查上一条"); ReviewMode.Prev(); return; }
        if (SettingsMenu.IsOpen) { SettingsMenu.OnUp(); return; }
        if (PlayerAttrMenu.IsOpen) { A11yLog.Info("[键位] ↑ 属性菜单上一项"); PlayerAttrMenu.OnUp(); return; }
        if (NavMenu.CurrentMode == NavMenu.Mode.Selecting) A11yLog.Info("[键位] ↑ 剧情菜单上一站");
        NavMenu.OnUp();
    }

    /// <summary>↓：同 ↑ 的四级分发（复查下一条 / 菜单下一项 / 属性菜单下一项 / 剧情下一站）。</summary>
    static void OnDownKey()
    {
        ConfirmSpeaker.NotifyPlayerNav();   // 同 ↑（玩家按键 → 题面让路，口径 A）
#if !WKA_STABLE
        if (MainLineChainRecorder.HandleDown()) return;   // 串链菜单（同 ↑）
#endif
        if (ReviewMode.IsOpen) { A11yLog.Info("[键位] ↓ 复查下一条"); ReviewMode.Next(); return; }
        if (SettingsMenu.IsOpen) { SettingsMenu.OnDown(); return; }
        if (PlayerAttrMenu.IsOpen) { A11yLog.Info("[键位] ↓ 属性菜单下一项"); PlayerAttrMenu.OnDown(); return; }
        if (NavMenu.CurrentMode == NavMenu.Mode.Selecting) A11yLog.Info("[键位] ↓ 剧情菜单下一站");
        NavMenu.OnDown();
    }

    /// <summary>←：设置菜单门内调数值；传送确认框里选"取消"（与手柄十字键左同款）。
    /// 复查门/剧情菜单里没有左键功能 → 静默。</summary>
    static void OnLeftKey()
    {
        ConfirmSpeaker.NotifyPlayerNav();   // 同 ↑
        if (SettingsMenu.IsOpen) { SettingsMenu.OnLeft(); return; }
        if (NavMenu.CurrentMode == NavMenu.Mode.TeleportConfirm)
        {
            A11yLog.Info("[键位] ← 传送确认选「取消」");
            NavMenu.OnTeleportChoiceSet(false);
        }
    }

    /// <summary>→：设置菜单门内调数值；传送确认框里选"确认"；剧情菜单里对当前站发起传送询问。
    /// 2026-10-03 用户键位表：「→：剧情菜单内传送选中的站点」。</summary>
    static void OnRightKey()
    {
        ConfirmSpeaker.NotifyPlayerNav();   // 同 ↑
        if (SettingsMenu.IsOpen) { SettingsMenu.OnRight(); return; }
        if (NavMenu.CurrentMode == NavMenu.Mode.TeleportConfirm)
        {
            A11yLog.Info("[键位] → 传送确认选「确认」");
            NavMenu.OnTeleportChoiceSet(true);
            return;
        }
        if (NavMenu.CurrentMode == NavMenu.Mode.Selecting)
        {
            A11yLog.Info("[键位] → 剧情菜单：传送询问");
            NavMenu.OnTeleportRequest();
        }
    }

    /// <summary>F2：剧情站点菜单开/关——就是把"手柄长按上键"那一下搬到键盘上，全部分支都归它：
    /// 门开着 → 返回线路表 / 退出；传送确认框 → 取消传送；Idle → 打开剧情菜单；
    /// 已经锁着剧情站 → 解锁。设置菜单开着时 <see cref="NavMenu.OnUpLongPress"/> 自己会装聋（两套菜单不能同时在门里），
    /// 复查门开着时这里先挡一下（复查门吃 ↑↓，两个门同时在门里用户会不知道在跟谁说话）。
    /// <para><b>呼出闸</b>（2026-10-05 用户要求："把 f2 和长按上键的那个主/支线站点菜单设定为只有在战斗主界面中
    /// 才能被呼出，其他页面一律不允许"）：<b>只有"要开门"那一下</b>（<see cref="NavMenu.Mode.Idle"/>）
    /// 走 <see cref="MenuGate.CanOpenInBattle"/>，与 F3 设置菜单同一份判据；门开着时 F2 仍是退出键
    /// （2026-10-04 深夜那条口径不动）。原来这里只有"输入型页面"一道弱闸，
    /// 大地图/拍照/炼丹那类没被 mod 清单收录的页面照样开得出来，这一天补齐。</para></summary>
    static void OnStoryMenuKey()
    {
        try
        {
            A11yLog.Info("[键位] F2 剧情菜单开关");
            if (ReviewMode.IsOpen) return;
            // 输入型页面/非战斗页面里不许开门：手柄那条路（长按上键）在 XInputPoller 里就被 inputBlocked 挡着，
            // 键盘这边少这一道的话，背包里按 F2 会把剧情菜单开在背包上面（菜单约定是"只能在战斗主界面用"）。
            // 菜单已经开着时仍然允许 F2——它是退出键。
            if (NavMenu.CurrentMode == NavMenu.Mode.Idle && !MenuGate.CanOpenInBattle(out string why))
            {
                A11yLog.Info($"[键位] F2 忽略：剧情菜单只在战斗主界面能呼出（{why}）");
                return;
            }
            NavMenu.OnUpLongPress();
        }
        catch (Exception ex) { A11yLog.Error($"[键位] F2 处理异常: {ex.Message}"); }
    }

    /// <summary>E：剧情菜单内确认当前项（线路表里 = 进入该线路；站点表里 = 锁定该站并导航）。
    /// 传送确认框里 = 执行传送（←→ 先选确认/取消）。
    /// 首次设置的「亮度」那一步 = 确定继续（2026-12-13 用户要求：那一步键盘没有入口，E 顶上）。
    /// <b>其余情况一律静默</b>——游戏里 E 是交互键，mod 绝不能在这里插一脚。</summary>
    static void OnConfirmKey()
    {
        try
        {
            // 只在"亮度滑块视图正显示着"时认（那页还管语言/字幕/帧率优先，那些步骤按 E 不该往下推）。
            // 这一步的 E 一律到此为止——亮度视图开着时 mod 别的门不可能同时开着。
            if (SliderPageDetector.IsActive)
            {
                if (InitSettingPatch.TryClickConfirm())
                    A11yLog.Info("[键位] E：首次设置-亮度，确定继续");
                return;
            }
            if (NavMenu.CurrentMode == NavMenu.Mode.Selecting) NavMenu.OnConfirm();
            else if (NavMenu.CurrentMode == NavMenu.Mode.TeleportConfirm) NavMenu.OnTeleportConfirm();
        }
        catch (Exception ex) { A11yLog.Error($"[键位] E 处理异常: {ex.Message}"); }
    }

    /// <summary><b>固定键「回车 = 门内确认」</b>：由 <see cref="KeyboardPoller"/> 在派发之前先问一句
    /// （2026-12-13 从原来的 <c>kb.world.lock</c> 里拆出来，见 <see cref="RegisterAll"/> 回车那组的注释）。
    ///
    /// <para><b>认哪些</b>：只认 Shift/Alt 都没按的回车（那两条组合键是表里的另外两条）；
    /// 命中顺序：复查门（Ctrl+回车 = 清空记录，不按 Ctrl 则静默）→ 设置菜单 →
    /// 剧情菜单/传送确认框 → 串链菜单（开发功能）。<b>门都没开就返回假</b>，这一下交给表里的
    /// 「锁定目标」——所以玩家把「锁定」改到 F 之后，mod 菜单里的确认仍然是回车
    /// （用户 2026-12-13 的选择：菜单永远用回车）。</para>
    ///
    /// <para>为什么清空藏在"Ctrl+回车"里：清空不可逆，而回车是门内最顺手的键，单按回车就清太容易误清；
    /// 加一个 Ctrl 等于"两道手"，且只在复查门内有效（<see cref="ReviewMode.ClearAll"/> 自己还会再核一遍门开着没有）。
    /// 为什么不在 <see cref="ReviewMode"/> 里判断 Ctrl：那层只管"门"的状态，组合键归键位层管
    /// （2026-10-02 撤 Ctrl+L 时把原来藏在 ReviewMode 里的 Shift 判断移到了这里）。</para>
    ///
    /// <para><b>为什么不进键位表</b>：它要<b>排在</b>「锁定目标」之前把门内那一下吃掉，而表里同键同修饰键的两条
    /// 只能有一条生效（<see cref="KeyTable.Match"/> 取先登记的）。代价说清楚：玩家把别的功能绑到
    /// 裸回车或 Ctrl+回车 时不会被拦——这两下只在 mod 的门里被这里抢走，世界里照常按得出来。</para></summary>
    internal static bool TryFixedMenuEnter(FKey key, bool shift, bool ctrl, bool alt)
    {
        try
        {
            if (!key.Equals(EKeys.Enter) || shift || alt) return false;
            if (ReviewMode.IsOpen)
            {
                if (ctrl) ReviewMode.ClearAll();
                return true;
            }
            if (SettingsMenu.IsOpen) { SettingsMenu.OnEnter(); return true; }
            if (NavMenu.CurrentMode == NavMenu.Mode.Selecting) { NavMenu.OnConfirm(); return true; }
            if (NavMenu.CurrentMode == NavMenu.Mode.TeleportConfirm) { NavMenu.OnTeleportConfirm(); return true; }
#if !WKA_STABLE
            // 串链菜单（开发功能，F4）：必须排在"世界里锁定目标"之前——菜单开着时回车是"开跑"。
            if (MainLineChainRecorder.HandleEnter()) return true;
#endif
            return false;
        }
        catch (Exception ex) { A11yLog.Error($"[键位] 回车处理异常: {ex.Message}"); return true; }
    }

    // 2026-12-13：原来的 HeldCtrl()（Ctrl+回车清空复查记录用）删了——那一条现在由
    // TryFixedMenuEnter 直接拿轮询器同一拍算好的 ctrl 参数判，不再二次问 GetAsyncKeyState。

    /// <summary>N：朗读当前物品描述（手柄 Y 键的键盘等价键）。
    /// <para>为什么套一层、不直接注册 <see cref="SpeakCurrentItemDescription"/>：那一段是和手柄 <c>Y</c> 共用的，
    /// 里面没有 <c>[键位]</c> 日志（加了的话手柄按 Y 也会记成键盘）。套这一层只为留一行 Info
    /// ——2026-10-03 诊断口径是"每个键盘动作进门先留一行"，用户报"按 N 没反应"时要能一眼看出
    /// 是键没到 mod、还是到了但当前页面没有可读的详情。</para></summary>
    static void OnDescKey()
    {
        try
        {
            A11yLog.Info("[键位] N 朗读物品描述（手柄 Y 同功能）");
            SpeakCurrentItemDescription();
        }
        catch (Exception ex) { A11yLog.Error($"[键位] N 处理异常: {ex.Message}"); }
    }

    /// <summary>「视角回中」在 `:`（Shift+分号）上的别名——只在主键位还绑在分号键上时才认。
    ///
    /// <para><b>为什么需要它</b>：UE 的按键事件里，可打印字符有可能按"打出来的那个字符"报键
    /// （`FInputKeyManager` 先查字符表）。`EKeys.Colon` 在游戏键表里**确实存在**，所以 Shift+`;`
    /// 有被报成 `Colon` 的可能；而玩家赶路时本来就一直按着 Shift，这一下要是不认，
    /// 表现就是"跑着按分号没反应"。反过来 `EKeys.Pipe` 在这份绑定里**根本不存在**
    /// （20 个 IMC 与键表都查过），所以 Shift+`\` 一直报的还是 `Backslash`——
    /// 10-22 的日志里那行「按下: Shift+Backslash」就是实锤。</para>
    ///
    /// <para>它是一条<b>别名</b>：不进「键位设置」（`playerEditable: false`）；玩家把「视角回中」
    /// 改到别的键上之后，这里第一句就返回，别名自动失效，不会留一个按了还会动的幽灵键。</para></summary>
    static void OnShiftSemicolonRecenter()
    {
        try
        {
            var e = KeyTable.Get("kb.camera.recenter");
            if (e == null || !e.Key.Equals(EKeys.Semicolon)) return;   // 玩家改键了：别名失效
            CameraTurnKeys.RequestRecenter();
        }
        catch (Exception ex) { A11yLog.Error($"[键位] Shift+分号回中异常: {ex.Message}"); }
    }

    /// <summary>朗读当前聚焦背包物品/装备的描述（实时查询，感知当前界面类型）</summary>
    static void SpeakCurrentItemDescription()
    {
        try
        {
            // 影神图（游记 → 影神图）：Y 键读当前卡片的「名字。诗：…。故事：…」
            // （2026-09-20 适配，数据链路见 CollectionAnnouncer）。
            // 页面判断是"按下那一刻实时查"，不是轮询/状态订阅；
            // 放在最前：这页也吃方向键选条目，不能被下面申猴/背包等分支抢走 Y 键。
            if (CollectionAnnouncer.IsCurrentPage())
            {
                var cardDesc = CollectionAnnouncer.GetCurrentDescription();
                if (!string.IsNullOrEmpty(cardDesc))
                    A11yTolk.Speak(cardDesc!, interrupt: true);
                else
                    A11yTolk.Speak("当前没有可读的影神图条目", interrupt: true);
                return;
            }

            // 守卫：仅背包类页面打开时才响应 Y 键。
            // 战斗中 Y 键是棍花/技能，必须静默透传（否则会误播"没有物品描述"）。
            // 修行页含子页面"学习页"（LearnTalent，选中天赋后进入），同样支持 Y 键描述。
            // 土地庙商店页（Shop/EquipShop）：读商店详情面板（BI_ItemDetail，2026-08-11）。
            // 2026-08-13 补充：披挂铸造/装备商店（UIEquipShop）无 BIItemDetail 面板
            // （探针实锤：该页详情是 BIEquipDetailCompare 装备对比面板）→ ShopAnnouncer 读到
            // null → fallback 到背包 tracker（格子聚焦已记录当前装备，走属性+描述播报）。
            if (GameState.IsPageOpen((int)EnPageID.Shop) || GameState.IsPageOpen((int)EnPageID.EquipShop))
            {
                var shopDesc = ShopAnnouncer.GetCurrentDescription();
                if (!string.IsNullOrEmpty(shopDesc))
                {
                    A11yTolk.Speak(shopDesc!, interrupt: true);
                    return;
                }
                if (GameState.IsPageOpen((int)EnPageID.EquipShop))
                {
                    var fName = BagItemTracker.ResolveCurrentName();
                    if (!string.IsNullOrEmpty(fName))
                    {
                        var fDesc = BagItemTracker.ResolveCurrentDescription();
                        if (!string.IsNullOrEmpty(fDesc))
                            A11yTolk.Speak($"{fName}。{fDesc}", interrupt: true);
                        else
                            A11yTolk.Speak($"{fName}。该物品没有描述", interrupt: true);
                        return;
                    }
                }
                A11yTolk.Speak("当前没有可读的商品描述", interrupt: true);
                return;
            }

            // 兵器铸造页（UIWeaponBuild，2026-08-14 适配）：读 DSEquipDetail 数据链路
            // （武器名+属性+状态+材料清单，材料来自 WeaponBuildDesc 数据表）
            if (GameState.IsPageOpen((int)EnPageID.WeaponBuild) || GameState.IsPageOpen((int)EnPageID.RoleWeaponBuild))
            {
                var wbDesc = WeaponBuildAnnouncer.GetCurrentDescription();
                if (!string.IsNullOrEmpty(wbDesc))
                {
                    A11yTolk.Speak(wbDesc!, interrupt: true);
                    return;
                }
                A11yTolk.Speak("当前没有可读的武器详情", interrupt: true);
                return;
            }

            // 装备铸造=披挂强化页（UIEquipBuild，2026-09-10 盲写首版）：读 DSEquipDetail
            // 对比链路（名/属性/满级/未解锁/材料/描述），结构自检日志见 [EquipBuild] 结构自检
            if (GameState.IsPageOpen((int)EnPageID.EquipBuild))
            {
                var ebDesc = EquipBuildAnnouncer.GetCurrentDescription();
                if (!string.IsNullOrEmpty(ebDesc))
                {
                    A11yTolk.Speak(ebDesc!, interrupt: true);
                    return;
                }
                A11yTolk.Speak("当前没有可读的装备详情", interrupt: true);
                return;
            }

            // 种植页（UIFarm，2026-09-10 适配）：Y 键读当前格子物品名+描述（GetItemDesc）
            if (GameState.IsPageOpen((int)EnPageID.Farm))
            {
                var farmDesc = FarmAnnouncer.GetCurrentDescription();
                if (!string.IsNullOrEmpty(farmDesc))
                {
                    A11yTolk.Speak(farmDesc!, interrupt: true);
                    return;
                }
                A11yTolk.Speak("当前没有可读的种植详情", interrupt: true);
                return;
            }

            // 土地庙修行页（UITalentMain，2026-08-15 适配）：Y 键按当前视图分流——
            // 法术整备(SpellConfig)：法术详情（主动/冷却/消耗/神力消耗 + 描述）；
            // 学习天赋/根基/棍法(LearnTalent)：天赋详情（名字 + 描述，不读法术字段）。
            if (GameState.IsPageOpen((int)EnPageID.TalentMain))
            {
                if (SpellBuildAnnouncer.IsSpellConfigView())
                {
                    var spellDesc = SpellBuildAnnouncer.GetCurrentDescription();
                    if (!string.IsNullOrEmpty(spellDesc))
                    {
                        A11yTolk.Speak(spellDesc!, interrupt: true);
                        return;
                    }
                    A11yTolk.Speak("当前没有可读的法术详情", interrupt: true);
                    return;
                }

                // 天赋树：走天赋描述（已学/未学 + 描述），不读法术的主动/冷却/消耗字段
                var talentName = BagItemTracker.ResolveCurrentName();
                if (!string.IsNullOrEmpty(talentName))
                {
                    // 未学习的天赋再补一句"能不能学/卡在哪"（2026-10-11 用户要求，见 TalentLearnGate）：
                    // 判断用游戏自己的 IsTalentUnlockable，与屏幕上图标亮不亮同一个函数。
                    var gate = TalentLearnGate.Suffix(BagItemTracker.CurrentTalentId);
                    var talentDesc = BagItemTracker.ResolveCurrentDescription();
                    if (!string.IsNullOrEmpty(talentDesc))
                        A11yTolk.Speak($"{talentName}。{talentDesc}{gate}", interrupt: true);
                    else
                        A11yTolk.Speak($"{talentName}。该技能没有描述{gate}", interrupt: true);
                    return;
                }
                A11yTolk.Speak("当前没有可读的技能详情", interrupt: true);
                return;
            }

            // 申猴葫芦/酒升阶页（UIHuluStrength/UIWineStrength）：读详情面板
            // （BI_HuluDetail_C / BI_WineDetail_C，选中格子自动更新，2026-08-13 探针实锤）
            var npcDetail = NpcInteractAnnouncer.GetCurrentDetailText();
            if (!string.IsNullOrEmpty(npcDetail))
            {
                A11yTolk.Speak(npcDetail!, interrupt: true);
                return;
            }

            // 炼丹-药方页 / 炼丹主页（UIMedicineRecipe/UIMedicineRecipe=43/UIAlchemy=44，2026-08-18 适配）：
            // Y 键读"成品名/品质/描述/材料/灵蕴/成功率"（列表态）或"数量/材料/灵蕴"（确认子页态）。
            // 注意：此行在背包守卫之前，炼丹页不必进背包页列表。
            if (GameState.IsPageOpen((int)EnPageID.MedicineRecipe) || GameState.IsPageOpen((int)EnPageID.Alchemy))
            {
                var alchemyDesc = AlchemyAnnouncer.GetCurrentDescription();
                if (!string.IsNullOrEmpty(alchemyDesc))
                    A11yTolk.Speak(alchemyDesc!, interrupt: true);
                else
                    A11yTolk.Speak("当前没有可读的丹方详情", interrupt: true);
                return;
            }

            // 土地庙炼精=精魂强化页（SoulSkillStrength）：Y 键读详情+数据表综合描述
            // （名字/类型/等级/神力消耗/效果/升级效果/材料，2026-08-16）
            if (GameState.IsPageOpen((int)EnPageID.SoulSkillStrength))
            {
                var soulDesc = SoulSkillStrengthAnnouncer.GetCurrentDescription();
                if (!string.IsNullOrEmpty(soulDesc))
                    A11yTolk.Speak(soulDesc!, interrupt: true);
                else
                    A11yTolk.Speak("当前没有可读的精魄详情", interrupt: true);
                return;
            }

            // 通关结算/章节奖励页（ChapterAward）：奖励物品页 Y 键读详情面板
            // （名字/品质/数量/描述，2026-08-14；摘要页无聚焦物品→提示无描述）。
            // 注意：该页不走 Evt_UIActived 事件，IsPageOpen(ChapterAward) 恒 false，
            // 必须用页面类型判断（IsCurrentPage，同 ChapterAwardAnnouncer 的 Poll 通道）。
            if (ChapterAwardAnnouncer.IsCurrentPage())
            {
                var awardDesc = ChapterAwardAnnouncer.GetCurrentDescription();
                if (!string.IsNullOrEmpty(awardDesc))
                    A11yTolk.Speak(awardDesc!, interrupt: true);
                else
                    A11yTolk.Speak("当前没有可读的物品", interrupt: true);
                return;
            }

            // Boss 挑战结算页（UIBossRushSettlement，复战/连战，2026-10-08 用户报"连战打完一声不吭"）：
            // Y 键按当前阶段读——奖励阶段=当前奖励物品名/品质/数量/描述，战绩阶段=完整战绩，
            // 其余阶段=结算摘要。同 ChapterAward，用页面类型判断（不依赖 Evt_UIActived 的开关状态）。
            if (BossRushSettlementAnnouncer.IsCurrentPage())
            {
                var settleDesc = BossRushSettlementAnnouncer.GetCurrentDetail();
                if (!string.IsNullOrEmpty(settleDesc))
                    A11yTolk.Speak(settleDesc!, interrupt: true);
                else
                    A11yTolk.Speak("当前没有可读的结算内容", interrupt: true);
                return;
            }

            // 根器页（LearnLegacyTalent）：Y 键读当前强化选项的"名字。描述"（2026-08-15）
            if (GameState.IsPageOpen((int)EnPageID.LearnLegacyTalent))
            {
                var legacyDesc = LearnLegacyTalentAnnouncer.GetCurrentDescription();
                if (!string.IsNullOrEmpty(legacyDesc))
                    A11yTolk.Speak(legacyDesc!, interrupt: true);
                else
                    A11yTolk.Speak("当前没有可读的根器选项", interrupt: true);
                return;
            }

            // 土地庙拾遗=精魂收集页（SoulSkillCollect）：无详情面板，Y 键读当前格子
            // 名字+数量（2026-08-13）。
            if (GameState.IsPageOpen((int)EnPageID.SoulSkillCollect))
            {
                var soulText = SoulCollectAnnouncer.GetCurrentRecordText();
                if (!string.IsNullOrEmpty(soulText))
                    A11yTolk.Speak(soulText!, interrupt: true);
                else
                    A11yTolk.Speak("当前没有可收集的精魂", interrupt: true);
                return;
            }

            if (!GameState.IsPageOpen((int)EnPageID.BagMain) &&
                !GameState.IsPageOpen((int)EnPageID.EquipMain) &&
                !GameState.IsPageOpen((int)EnPageID.TalentMain) &&
                !GameState.IsPageOpen((int)EnPageID.LearnTalent))
            {
                A11yLog.Debug("[SpeakItemDesc] 守卫：非背包页面，Y 键透传");
                return;
            }

            var name = BagItemTracker.ResolveCurrentName();
            if (string.IsNullOrEmpty(name))
            {
                A11yTolk.Speak("当前没有可读描述的物品或装备", interrupt: true);
                return;
            }

            // 学习天赋页（在天赋树上按确定钻进来的那页，2026-10-11）：与天赋树那支同一个判据、
            // 同一句话 —— 用户要求"两页都加"，别只有在树上才听得到能不能学。
            var learnPageGate = GameState.IsPageOpen((int)EnPageID.LearnTalent)
                ? TalentLearnGate.Suffix(BagItemTracker.CurrentTalentId)
                : null;

            var desc = BagItemTracker.ResolveCurrentDescription();
            if (!string.IsNullOrEmpty(desc))
                A11yTolk.Speak($"{name}。{desc}{learnPageGate}", interrupt: true);
            else
                A11yTolk.Speak($"{name}。该物品没有描述{learnPageGate}", interrupt: true);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[SpeakItemDesc] 异常: {ex.Message}");
        }
    }
}
