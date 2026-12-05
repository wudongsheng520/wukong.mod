using System.Runtime.InteropServices;
using System.Threading;
using UnrealEngine.InputCore;
using UnrealEngine.SlateCore;
using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.A11yMod;
using WkAccess.BM;
using WkAccess.BM.Battle;
using WkAccess.BM.UI;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 手柄输入轮询：直接读 XInput（绕开加载器手柄绑定的触发阈值，响应更即时）。
/// 右十字 → 交互物扫描/锁定导航；下十字 → 怪物扫描；左十字 → 地标扫描；上键长按 → 剧情导航菜单。
/// 四套按键互不冲突（2026-08-10 定稿）：长按哪个键锁定/开导航，就只有长按同一个键才能解锁/取消，
/// 解锁只停自己发起的导航（owner 判定，见 NavMenu/RouteFollower）；菜单打开期间非菜单键全部忽略（NavMenu 守卫）。
/// 双击传送定稿（08.22.5，用户"每键只管自己的传送"）：左/右/下三键松开沿判定双击（两次松开间隔 ≤400ms），
/// 双击对应键只弹"自己锁定的目标"的传送询问（左=建筑锁/右=交互锁/下=怪物锁，NavMenu.OnXxxTeleportRequest）；
/// 无对应锁时双击=两次扫描，静默不打扰。短按一律=扫描（08-21 原契约，锁定/导航中照常扫）。
/// <para><b>2026-10-07（盲人玩家反馈）：战斗中左/上/右的"先按一下武装"整段撤掉</b>——原先是
/// 战斗中第一次短按只武装（没声）、第二下才真扫/真引导，长按还得先武装一次；玩家反馈"扫描不用多按
/// 一次"。现在战斗里四个十字键与战斗外同款：短按即扫、长按即锁、双击即问传送、上键短按即方位引导。
/// 组合静默闸门（法术/技能组合键按住时 mod 全静默）保留——那是玩家的手指告诉 mod"这键归游戏"，
/// 与战斗闸门不是一回事。</para>
/// 右十字分模式：Selecting=剧情站传送询问；TeleportConfirm=切选项；Idle 短按=交互物扫描/双击=交互锁传送询问。
/// 2026-09-19 菜单按键（用户方案，含当日二改恢复并清理）：剧情菜单翻站=十字键上/下，
/// 传送询问=十字键右，重播当前项=十字键左，确认框选项=十字键左/右，长按上键=退出/返回。
/// 由来与回收：当日早些时候因第六章十字键"下"是召唤筋斗云、菜单翻站会误触，曾把菜单挑选全挪到左摇杆、
/// 十字键装聋；随后筋斗云闸门（见下）接管了招云，且闸门第一道就是"菜单/确认框开着时一律不放行招云"，
/// 误触风险消失 → 十字键按用户要求恢复原职，左摇杆那套菜单操作同日按用户要求**整段清理**（已无代码）。
/// 2026-09-19 筋斗云闸门（用户方案 A，当日三改）：第六章十字键"下"=召唤筋斗云，与 mod 的扫怪/锁怪抢同一个键 →
/// 下键现在只认"连按三下=上云/落云"（游戏那个招云动作由 A11yMod.Patches.CloudMoveGate 拦着），
/// 单击扫怪 / 长按锁怪 的手感一个字没动；锁着"还活着的怪"时双击仍是怪物传送询问
/// （靠 NavMenu.EnemyLockUsable 分流：锁的目标死了就让位给招云，不然打完一只小怪就飞不起来）。
/// 2026-09-20：左/上/右 的**切棍式闸门整体删除**（用户要求）——这三键恢复游戏原样，按一下切一下，
/// mod 既不拦也不复核播报；"非战斗连按三下才切"那套（含第 2 下起静默、ConsumeStanceGesture 领牌子）
/// 随之作废，左/上/右 的松开沿一律走原来的扫描/引导播报。
/// 2026-10-04 同日二事：先照筋斗云闸门**重做**了一版切棍式闸门（非战斗连按三下才切），
/// 轮询侧配套加了"手势中静默 + 左/右双击的传送询问压后 400ms"；用户实机后当天拍板**再撤掉**——
/// 闸门确实按住了棍式，可"非战斗双击问传送"被拖慢 0.4 秒、手势中间那两下又不出声，整体体验更差。
/// 至此代码、静默牌子与压后判定一并清干净（StanceSwitchGate.cs 已从仓库移除），
/// 左/上/右 就按上面 2026-09-20 那条：按一下切一下，轮询侧一点也不掺和。
/// 下键招云闸门**不受影响**：仍然只认"连按三下=上云/落云"，牌子由 ConsumeCloudPress 领。
/// 2026-08-21 起 LT 的"交互物扫描/导航"已迁至右十字，LT 只剩**组合静默**：LT+任意键两键组合（定身术 LT+X、
/// 法术/技能 LT+方向/A/B/Y 等）同时按住期间 mod 全部静默透传（战斗零干扰）。**2026-10-06 起这一条跟着输入类型走，见本条末尾。**
/// <para><b>2026-10-09 补充：LT 短按 = 路标声呐启停</b>（用户需求，计划 <c>docs/路标声呐-实施计划.md</c>）——
/// 两档输入类型都用 LT，<b>只认"干净地短按一下"</b>：按下→松开 ≤400ms 且按住期间没碰任何别的键，
/// 判定做在松开那一下；长按一律不算（类型一按住 LT 是在舞棍花）。类型一短按 LT 的代价 = 舞一下棍花，
/// 用户实机前已知并接受。组合静默那条规则一个字没动：LT+任意键仍然是"归游戏"。</para>
/// <para><b>2026-11-05 修：组合的"另一半"补全</b>（用户实机：类型二放精魄 LT+RT、放法宝 LT+右摇杆(R3)时，
/// 松开 LT 被当成"干净地短按一下" → 路标声呐被顺手打开；类型一同病）。
/// 病根：原来只把"十字四键 + A/B/X/Y（类型一另加 Start/Back）"算作"按住期间碰过别的键"，
/// <b>另一根扳机与 R3 都不在里面</b>，而游戏这两套组合恰恰靠它们（IMC dump 实证，
/// <c>_tools/out-imc2/</c>：<c>IMC_Chord_DS</c>=LT / <c>IMC_Chord_MH</c>=RT 是组合前缀，
/// <c>IA_B1UseVigorSkill</c>（精魄）与 <c>IA_B1MagicArtifact</c>（法宝）都挂 <c>GSInputTriggerChordAction</c>）：
/// <list type="bullet">
/// <item>类型二：精魄 = <c>LT+RT</c>、法宝 = <c>LT+R3</c>、拍照 = <c>LT+Back</c>；</item>
/// <item>类型一：精魄 = <c>RT+LT</c>、法宝 = <c>RT+L3</c>、拍照 = <c>RT+Back</c>。</item>
/// </list>
/// 现在<b>组合静默闸门与 LT 短按共用一套"另一半"</b>（<see cref="PAD_PARTNER_BITS"/>）：
/// XInput <c>wButtons</c> 里除 LB/RB/L3 之外的任意按键（含 <b>R3</b>、Start/Back、十字、面键）
/// + <b>另一根扳机</b>（闸门看"非闸门键那根"，LT 短按恒看 RT）。LB/RB/L3 有意不算：
/// 它们跟本类型这两组组合无关，而且 L3 是 mod 自己的属性菜单键（类型二 LT+L3 仍要能开菜单）、
/// 用户 2026-10-06 定过"类型一按住 LT 舞棍花时十字那套照常可用"。</para>
/// 教学序章地图（MGD）：状态查询静默（类型二 X / 类型一 RB；扫描由 EnvScan/NavMenu 守卫拦截）。
/// 边缘检测：仅按下沿触发一次，避免连发。
/// <para><b>2026-10-06 手柄输入类型适配</b>（用户要求"类型一/类型二都要能切，mod 自己认"）：
/// 游戏「输入类型」只有两档（类型一 MH / 类型二 DS，识别见 <see cref="GamepadScheme"/>），
/// 两档在 mod 侧的分叉**只有三处**：
/// ① <b>播报玩家状态</b>（松开沿）：类型二 X（就是类型二的交互键）、类型一 RB（疾奔键）——
///    类型一的 RB 另加"短按才念"判定：按住不放那次是在疾奔，松手不念（防"每停一次疾奔念一遍"）；
/// ② <b>组合静默闸门</b>（按住+任意键=mod 全静默）：跟着"当前类型的法术/技能组合键"走——
///    类型二 LT（原来那句"定身术 LT+X"就是这档）、类型一 RT；
///    类型一的 LT 是棍花/技能**直按**键（不是组合键），按用户 2026-10-06 拍板**不当闸门**，
///    按住 LT 打棍花时下十字那套照常可用；
/// ③ <b>类型一的 L3</b>：法宝（技能同理）走 RT 组合，法宝=<c>RT+L3</c>（用户实机口径）
///    → RT 已经按着时 L3 让给游戏；类型一里 L3 单独按是空闲的，属性菜单/重询路线照旧。
/// 十字键/A 键/菜单那几套两档**完全一样**（游戏那两档的差异落不到它们身上），一个字没动。</para>
///
/// <para><b>2026-10-10 性能改造 §四.7·7.3：开关键（十字键/面键/肩键/L3/Start/Back）改由游戏按键事件驱动</b>
/// ——订 <c>BGW_EventCollection.Evt_OnKeyDownEvent</c> / <c>Evt_OnKeyUpEvent</c>，取键用
/// <c>UGSE_EngineFuncLib.GetInputKey(FKeyEvent)</c>（与 <c>KeyboardPoller</c> / <c>MouseHoldKeys</c>
/// 同一对事件、同一套订阅 / 退订 / 热重载实例令牌写法）。原来这十几位靠"每 33ms 问一次
/// <c>XInputGetState</c>"认按下/松开沿，现在事件里写同一批时刻字段、判同一条公式——
/// 分支体（哪一套导航、哪种输入类型、什么页面下有效）逐字没动。
/// <b>长按</b>由"按住期间某一拍发现超时"改成"按下时挂一支<b>只在这个键被按住期间才存在</b>的看门狗"
/// （<see cref="LongWatch"/>：到点若守卫还挡着就重挂再看——输入型页面里重挂一整段
/// <see cref="LONG_PRESS_MS"/>，与旧轮询"页面内持续刷新按下时刻"逐字一致；其它守卫重挂
/// <see cref="LONG_RECHECK_MS"/>，与旧轮询"每一拍都判一遍"一致）。
/// <b>双击不需要定时器</b>（本来就是松开那一刻跟 <c>_xxxReleasedAt</c> 比，原样保留）。
/// <b>组合静默闸门</b>仍在那一拍判：数字那几位来自事件，扳机位仍来自 XInput 直读，
/// 判定公式（类型一 = RT / 类型二 = LT）一个字没改。摇杆与扳机继续直读，33ms 循环照旧存在
/// （声呐、锁定巡检、属性菜单那一拍上的活计一处没删）。</para>
///
/// <para><b>实机取证（本轮唯一的"证不到"处）</b>：每一套键第一次收到"按下"与"松开"各留一行 Info
/// （<c>[XInputPoller] ✅ 事件收到(按下): 十字键上</c>）——面键有反编译实证
/// （<c>b1\BGW_ExceptionUIMgr.cs:378</c> 比的就是 <c>EKeys.Gamepad_FaceButton_Bottom</c>），
/// 十字键 / 肩键 / L3 / Start / Back 在 C# 层找不到任何比键用点，只是"机制上同一条通道"，
/// 那两行日志就是判断"哪几套真的会来"的唯一凭据。</para>
/// </summary>
public static class XInputPoller
{
    // 2026-10-11 清理：原来这里有 12 个 BTN_*（wButtons 的位掩码），随 §四.7·7.3"删掉每拍读 wButtons
    // 整套"一起作废——开关键现在全部走游戏按键事件，组合掩码由下面那组 _xxxHeld 布尔拼（见
    // OnKeyDown 里 comboMask 那段），位掩码一个都不再读，12 个常量全仓零引用。
    const byte TRIGGER_THRESHOLD = 40;   // 0-255，扳机（LT/RT）轻按即触发（仅组合静默闸门判定用）
    /// <summary>组合键"另一半"的按键位（XInput <c>wButtons</c> 口径，2026-11-05）：
    /// 十字四键 + Start + Back + <b>R3（右摇杆按下）</b> + A/B/X/Y。
    /// <para><b>为什么从这里读 wButtons</b>：开关键早改由游戏按键事件维护（§四.7·7.3），但那些标志里
    /// 从来没有 LB/R3 这两个（<c>PadKeyName</c> 不认它们），而"类型二 法宝 = LT+R3"恰恰要用 R3。
    /// 扳机不在 wButtons 里，仍按类型另取（见 Tick 里 <c>chordPartner</c> / <c>ltPartner</c>）。</para>
    /// <para><b>有意不含</b>：LB（喝葫芦）、RB（类型二轻攻／类型一疾奔+播报状态键）、L3（mod 自己的属性菜单键）。
    /// 位值：十字 0x000F / Start 0x0010 / Back 0x0020 / R3 0x0080 / A 0x1000 / B 0x2000 / X 0x4000 / Y 0x8000。</para></summary>
    const ushort PAD_PARTNER_BITS = 0xF0BF;
    const long LONG_PRESS_MS = 500;   // 长按阈值（打开/退出导航菜单、锁定）
    const long DOUBLE_PRESS_MS = 400;   // 双击阈值（两次松开间隔 ≤400ms=双击：对应锁的传送询问，08.22.5）
    const long L3_DOUBLE_MS = 500;   // 左摇杆双击窗口（2026-09-16：导航中双击=主动重询路线）
    const long RB_TAP_MS = 400;   // 类型一：RB（疾奔键）算"短按"的上限——按住超过它=在疾奔，松手不念状态
    /// <summary>状态键双击窗口（2026-10-13）：两次"有效松开"间隔 ≤ 它 = 双击 → 改念气力/神力。
    /// 取 500ms：与左摇杆双击（<see cref="L3_DOUBLE_MS"/>）同一档，比十字键那三个的 400ms 宽松一点
    /// ——状态查询用不着手那么快，双击太紧反而按不出来。</summary>
    const long STATUS_DOUBLE_MS = 500;
    /// <summary>LT 算"短按"的上限（2026-10-09 路标声呐）：按住超过它一律不算（类型一按住 LT 是在舞棍花）。
    /// 与类型一 RB 那条同一个量级（<see cref="RB_TAP_MS"/>），判定做在松开那一下。</summary>
    const long LT_TAP_MS = 400;

    /// <summary>这一拍的登记项（<b>2026-10-12 性能改造 §第 4 批</b>：原来这里是一支
    /// <c>Thread(Loop)</c> 的 33ms 线程，现在登记到游戏每帧泵上——线程已撤）。</summary>
    static GameFrameTick.Entry? _tickEntry;
    static volatile bool _running;
    /// <summary>上一拍的手柄原始状态（扳机沿、组合闸门判定用）。原来是循环里的局部变量，
    /// 2026-10-12 循环改成"每帧泵上的一拍"，它跟着变成常驻字段，语义（"上一拍"）与原来一致。</summary>
    static XINPUT_STATE _prevPad;
    static bool _hasPrevPad;
    /// <summary>上一拍在不在游戏内：把"离开游戏内"那一段一次性清账压成只做一次
    /// （旧版是每 300ms 醒来重做一遍）。</summary>
    static bool _wasInGame = true;
    // 2026-10-11 清理：十字四键原来的 _leftDownAt/_downDownAt/_rightDownAt/_upDownAt（旧轮询的
    // "长按起算点"）已删——那次读 wButtons 在 dc14d78 换成了游戏按键事件 + LongWatch 一次性看门狗，
    // 起算点由看门狗自己管（按下那一下 Arm、到点才判、返回 false 就重挂），这四个字段从那天起只写不读。
    // _xxLongFired 仍在用（保证长按只触发一次），留着。
    static bool _leftLongFired;
    static long _leftReleasedAt;   // 左键最近一次有效松开时刻（双击判定用，08.22.5）
    static bool _downLongFired;
    static long _downReleasedAt;   // 下键最近一次有效松开时刻（双击判定用，08.22.5）
    static bool _rightLongFired;
    static long _rightReleasedAt;   // 右键最近一次有效松开时刻（双击判定用，08.22.5）
    static bool _upLongFired;
    /// <summary>左摇杆（L3）第一次按下时刻（2026-09-16）：导航中用于双击判定，0=无待判定。</summary>
    static long _l3FirstPressAt;
    /// <summary>右摇杆按下（R3）这一轮长按是否已经触发过（2026-11-07：长按=解除所有锁定）。
    /// 与十字键那几个 <c>_xxLongFired</c> 同一个用途：长按只算一次；触发过之后松开沿
    /// 既不补一次回中、也不参与双击计时。</summary>
    static bool _r3LongFired;
    /// <summary>右摇杆按下（R3）的按下时刻（2026-11-07：双击 R3 = 视角回中）。松开时按按住时长区分
    /// "单击/双击"与"按住不放"——按住超过 <see cref="LONG_PRESS_MS"/> 那一轮不参与双击
    /// （免得"按住听完方位再松手"被当成双击的第一下）。</summary>
    static long _r3DownAt;
    /// <summary>R3 最近一次"有效松开"时刻（双击=视角回中用；0=没有待判定的前一按）。用后清零，防三击再触发。</summary>
    static long _r3ReleasedAt;
    /// <summary>类型一 RB（疾奔键／播报状态键）按下时刻（2026-10-06）：松开时按按住时长区分
    /// "短按=我要听状态"与"长按=在疾奔"，0=这一轮没记到按下沿（当长按处理，不念）。</summary>
    static long _rbDownAt;
    /// <summary>LT 按下时刻（2026-10-09 路标声呐）：松开时按按住时长与"按住期间碰没碰别的键"区分
    /// "干净地短按一下"与"在放组合键/在舞棍花"，0=这一轮没记到按下沿（当长按处理，不算短按）。</summary>
    static long _ltDownAt;
    /// <summary>状态键（类型二 X / 类型一 RB）最近一次"有效松开"时刻：0 = 没有待判定的前一按。
    /// 2026-10-13 起用于双击判定——双击改念气力/神力（<see cref="StatusKeyReleased"/>）。</summary>
    static long _xReleasedAt;
    static long _rbReleasedAt;
    /// <summary>状态键"上一次的前一次"有效松开时刻（2026-11-12 三连用）：三连 = 本次与
    /// <see cref="_xReleasedAt"/> 都在窗口内、且那一次与前一次也在窗口内。
    /// 与 <see cref="_xReleasedAt"/> 同生同灭（三连判定完成、或出游戏内时一起清零）。</summary>
    static long _xPrevReleasedAt;
    static long _rbPrevReleasedAt;
    /// <summary>这一轮 LT 按住期间碰过别的键没有（组合键集合里出现任意一位就算）：
    /// 碰过 = 那是在放法术/技能/精魄/法宝/拍照那类组合，松手绝不当成"短按一下"（2026-10-09；
    /// 2026-11-05 把"另一半"补全到 <see cref="PAD_PARTNER_BITS"/> + 另一根扳机）。</summary>
    static bool _ltChordDuringHold;

    // 战斗防误触（2026-09-01 加，2026-10-07 按盲人玩家反馈撤掉）：原先左/上/右三键在战斗中
    // 第一次短按只"武装"（静默）、第二下才真的扫/引导，长按也得先武装一次。玩家反馈"扫描不用多按一次"
    // → 整套武装判定与它的几个时刻字段（_leftArmedAt/_rightArmedAt/_upArmedAt/_leftDoubleAt/
    // _rightDoubleAt）一并删除，战斗里四个十字键与战斗外完全同款。
    /// <summary>组合静默闸门：<b>当前类型的法术/技能组合键</b>与"另一半"同时按住期间，mod 全部静默透传，
    /// 避免播报干扰战斗（长按/短按/扫描/菜单/状态查询都不触发）。
    /// 2026-08-21：LT 本身的 mod 功能（交互物扫描/锁定导航）已迁到右十字，LT 只保留这个静默判定。
    /// 2026-10-06 按输入类型分叉（用户"涉及到组合键放技能的都闸门"）：类型二=LT（原样）、
    /// 类型一=RT；类型一的 LT 是棍花/技能直按键，不当闸门。
    /// 2026-11-05："另一半"从"十字 + 面键（类型一另加 Start/Back）"扩到
    /// <see cref="PAD_PARTNER_BITS"/> + 另一根扳机（精魄 LT+RT、法宝 LT+R3 / RT+L3、拍照 +Back）。</summary>
    static bool _chordGate;
    /// <summary>锁定目标巡检节拍（每 15 帧 ≈500ms 查四个锁定槽：死亡/被交互自动解锁）。</summary>
    static int _pollTick;
    /// <summary>手柄在位状态（-1=还没看过，0=没接，1=在位），只在变化那拍留一行 Info（2026-10-05）。
    /// 没手柄时上半段按键逻辑整个跳过、下半段记账/巡检照跑；这一行是"那场到底有没有手柄"的唯一证据。</summary>
    static int _padState = -1;

    // ───────── 开关键（数字键）状态：2026-10-10 性能改造 §四.7·7.3，改由游戏按键事件写 ─────────
    // 原来这十几位的按下沿/松开沿靠"每 33ms 问一次 XInputGetState"得到；现在订游戏自己那对
    // Evt_OnKeyDownEvent / Evt_OnKeyUpEvent（与 KeyboardPoller/MouseHoldKeys 同一对、同一套订阅写法），
    // 事件里写下面这批标志与时刻字段，分支体（哪一套导航、哪种输入类型、什么页面下有效）逐字不动。
    // 摇杆与扳机**仍直读 XInputGetState**（§〇 决策），所以那支 33ms 线程照旧。

    /// <summary>长按到点、但守卫（组合闸门/输入页/菜单…）还挡着时的复看间隔（毫秒）。
    /// 与旧轮询"每一拍都判一遍"等价，区别只是这张表<b>只在这个键真被按住时才存在</b>（松开即停）。</summary>
    const long LONG_RECHECK_MS = 50;
    /// <summary>多久没有按键事件就清一次"按着"账（切窗口出去时游戏收不到 KeyUp，会留脏账
    /// 把回来后的第一下吞掉）。与 <c>KeyboardPoller</c> 同一条口径、同一个阈值。</summary>
    const int StaleClearMs = 2000;

    static volatile bool _dpUpHeld, _dpDownHeld, _dpLeftHeld, _dpRightHeld;
    static volatile bool _aHeld, _bHeld, _xHeld, _yHeld, _rbHeld, _l3Held, _r3Held, _startHeld, _backHeld;
    /// <summary>上一拍 XInput 读到的 RT（类型一：RT+L3=放法宝 → 那一下 L3 让给游戏）。
    /// 只在 L3 按下那一下用（见 <c>L3DownEdge</c>）；33ms 的陈旧无所谓——那本来就是"一直按着"的键。</summary>
    static volatile bool _rtDownNow;
    static long _lastKeyEventAt;
    static readonly LongWatch _leftWatch = new(), _downWatch = new(), _rightWatch = new(), _upWatch = new(),
                              _r3Watch = new();   // R3（2026-11-07）：长按=解除所有锁定
    static readonly HashSet<string> _seenDown = new();   // 每一套第一次收到"按下"留一行（取证）
    static readonly HashSet<string> _seenUp = new();     // 每一套第一次收到"松开"留一行（取证）
    /// <summary>轴/扳机事件取证（2026-10-12 §六·决策 3 的打点）：每根轴第一次收到留一行。
    /// <b>现在只写日志、一点行为都不改</b>——扳机照旧直读 XInput（那一套是实机验过的）。
    /// 等日志里确认两根扳机的轴事件真的会来，才轮到"扳机改走事件、撤掉 33ms 直读"。</summary>
    static readonly HashSet<string> _seenAnalog = new();
    /// <summary>打点用：上一拍（上一根轴事件）里两根扳机越过阈值的状态，只在边沿各留一行。</summary>
    static bool _analogLtDown, _analogRtDown;
    /// <summary>轴事件打点自己出过异常（只记一次，防刷屏）。</summary>
    static bool _analogErrLogged;
    /// <summary>轴事件里扳机算"按下"的门槛：轴事件的 AnalogValue 是 0~1（<c>FAnalogInputEvent</c>），
    /// 而 <see cref="TRIGGER_THRESHOLD"/>=40 是 XInput 的 0~255 口径 → 40/255≈0.157 才是同一个门槛。</summary>
    const float ANALOG_TRIGGER_THRESHOLD = TRIGGER_THRESHOLD / 255f;

    // ───────── 游戏按键事件订阅（2026-10-10 起开关键的唯一输入来源）─────────
    static BGW_EventCollection? _events;
    static bool _subscribed;
    static b1.EventDelDefine.Del_Void_FKeyEvent? _onKeyDown;
    static b1.EventDelDefine.Del_Void_FKeyEvent? _onKeyUp;
    /// <summary>轴/扳机事件（2026-10-12 §六·决策 3 打点，见 <see cref="_seenAnalog"/>）。</summary>
    static b1.EventDelDefine.Del_Void_FAnalogInputEvent? _onAnalog;
    /// <summary>进程级槽位：放着"当前活着的那个实例的令牌"（热重载防双响，与 KeyboardPoller 同款）。</summary>
    const string SlotInstance = "WkAccess.XInputPoller.Instance";
    static readonly object _token = new();

    static bool IsSlotOwner()
    {
        try { return ReferenceEquals(AppDomain.CurrentDomain.GetData(SlotInstance), _token); }
        catch { return true; }   // 取不到槽位（异常）时按"还是我"处理，绝不误杀
    }

    public static void Start()
    {
        if (_running) return;
        _running = true;
        GamepadScheme.LoadFallbackFromIni();   // 2026-10-06：先按存档定住兜底档位
        // 2026-10-10：权威档位不再靠每秒巡检读，启动后补读一次（一次性，替掉原来最迟 1 秒才换口径那段）
        FThreading.RunOnGameThread(GamepadScheme.RefreshNow);
        try { AppDomain.CurrentDomain.SetData(SlotInstance, _token); } catch { }
        // 2026-10-12 §第 4 批：不再起线程——登记到"游戏每帧泵"上，按 33ms 节流跑 <see cref="Tick"/>。
        // 节拍与旧的 Thread.Sleep(33) 同款；钩子万一挂不上，GameFrameTick 会自动退化成
        // 一支 33ms 兜底泵线程驱动同一张表，这里一个字都不用改。
        _tickEntry = GameFrameTick.Register("[手柄/声呐] 扳机直读 + 声呐 + 锁定巡检（33ms）", 33, Tick);
        // 开关键的按键事件订阅（2026-10-10 §四.7·7.3）：世界还没起来就等 SceneMonitor 的 2 秒对账重试
        try { FThreading.RunOnGameThread(() => TryInitKeyEvents(WkUtils.GetWorld())); } catch { }
        A11yLog.Debug("[XInputPoller] ✅ 启动（四套导航按键 + 摇杆/扳机直读；开关键改由按键事件驱动；"
                      + "33ms 节拍改由游戏每帧泵驱动，不再自起线程）");
    }

    public static void Stop()
    {
        _running = false;
        GameFrameTick.Unregister(_tickEntry);   // 2026-10-12 §第 4 批：从每帧泵上摘掉这一拍
        _tickEntry = null;
        StopAllWatches();
        ClearHeldAll();
        Unbind();
        try
        {
            if (ReferenceEquals(AppDomain.CurrentDomain.GetData(SlotInstance), _token))
                AppDomain.CurrentDomain.SetData(SlotInstance, null);
        }
        catch { }
    }

    /// <summary>开关键/轴事件订上了没有（2026-10-12 性能改造 §0.3：供 2 秒心跳做闸）。</summary>
    public static bool Subscribed => _subscribed;

    /// <summary>订开关键事件（SceneMonitor 每 2 秒对账调用；world = <c>WkUtils.GetWorld()</c>）。
    /// 拿到的事件集换了对象（换图 / 新 GameInstance）就退掉重订——与 <c>CgSpeaker.TryInit</c>、
    /// <c>KeyboardPoller.TryInit</c> 同款。</summary>
    public static void TryInitKeyEvents(UObject? world)
    {
        if (!_running || world == null) return;
        try
        {
            var col = BGW_EventCollection.Get(world);
            if (col == null) return;
            if (_subscribed)
            {
                if (ReferenceEquals(col, _events)) return;
                Unbind();
            }
            _onKeyDown ??= OnKeyDown;
            _onKeyUp ??= OnKeyUp;
            _onAnalog ??= OnAnalogInput;
            col.Evt_OnKeyDownEvent += _onKeyDown;
            col.Evt_OnKeyUpEvent += _onKeyUp;
            col.Evt_OnAnalogInputEvent += _onAnalog;   // 2026-10-12 §六·决策 3：只打点，不改行为
            _events = col;
            _subscribed = true;
            A11yLog.Info("[XInputPoller] ✅ 开关键事件订阅完成（十字键/面键/肩键/L3/Start/Back 都走事件；"
                         + "每一套第一次收到事件会各留一行日志，用来实机确认哪几套真的会来）"
                         + "｜另外顺带订了轴/扳机事件（Evt_OnAnalogInputEvent），只写日志取证："
                         + "扳机现在照旧直读 XInput，日志里看到「轴事件收到: LT/RT」才算这一路真的会来");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[XInputPoller] 开关键事件订阅失败（下轮重试）: {ex.Message}");
        }
    }

    static void Unbind()
    {
        try
        {
            if (_events != null)
            {
                if (_onKeyDown != null) _events.Evt_OnKeyDownEvent -= _onKeyDown;
                if (_onKeyUp != null) _events.Evt_OnKeyUpEvent -= _onKeyUp;
                if (_onAnalog != null) _events.Evt_OnAnalogInputEvent -= _onAnalog;
            }
        }
        catch { }
        _events = null;
        _subscribed = false;
    }

    static void StopAllWatches()
    {
        _leftWatch.Stop();
        _downWatch.Stop();
        _rightWatch.Stop();
        _upWatch.Stop();
        _r3Watch.Stop();
    }

    /// <summary>把"按着"账全部清空（切窗口丢 KeyUp / 出游戏内 / 手柄掉线时用）。
    /// 宁可让后面那一次系统重复被当成新按下，也不能把脏账留着吞掉用户的下一按。</summary>
    static void ClearHeldAll()
    {
        _dpUpHeld = _dpDownHeld = _dpLeftHeld = _dpRightHeld = false;
        _aHeld = _bHeld = _xHeld = _yHeld = _rbHeld = _l3Held = _r3Held = _startHeld = _backHeld = false;
    }

    /// <summary>一个"按住类"开关键的长按看门狗：按下时挂、松开时停，
    /// <b>只有这个键真被按住时这张表才存在</b>（空闲期零开销）。
    /// 到点跑 <paramref name="tryFire"/>：返回 false = 守卫挡着 → 重挂再看
    /// （输入型页面里重挂一整段 <see cref="LONG_PRESS_MS"/>，与旧轮询"页面内持续刷新按下时刻"逐字一致；
    /// 其它守卫重挂 <see cref="LONG_RECHECK_MS"/>，与旧轮询"每拍都判一遍"逐字一致）。</summary>
    sealed class LongWatch
    {
        Timer? _timer;

        public void Arm(Func<bool> tryFire, long delayMs)
        {
            var next = new Timer(_ => OnTick(tryFire), null, (int)delayMs, Timeout.Infinite);
            var old = _timer;
            _timer = next;
            try { old?.Dispose(); } catch { }
        }

        void OnTick(Func<bool> tryFire)
        {
            try
            {
                if (!_running || !IsSlotOwner()) { Stop(); return; }   // 热重载：旧实例的表自行收工
                if (tryFire()) { Stop(); return; }
                bool blockedByUi = EnvironmentScanSpeaker.IsInputPageBlocked();
                Arm(tryFire, blockedByUi ? LONG_PRESS_MS : LONG_RECHECK_MS);
            }
            catch { }
        }

        public void Stop()
        {
            var t = _timer;
            _timer = null;
            try { t?.Dispose(); } catch { }
        }
    }

    /// <summary>手柄开关键的中文名（日志与"第一次收到事件"取证用）。不是我们认的键 → null。</summary>
    static string? PadKeyName(FKey k)
    {
        if (k.Equals(EKeys.Gamepad_DPad_Up)) return "十字键上";
        if (k.Equals(EKeys.Gamepad_DPad_Down)) return "十字键下";
        if (k.Equals(EKeys.Gamepad_DPad_Left)) return "十字键左";
        if (k.Equals(EKeys.Gamepad_DPad_Right)) return "十字键右";
        if (k.Equals(EKeys.Gamepad_FaceButton_Bottom)) return "面键A";
        if (k.Equals(EKeys.Gamepad_FaceButton_Right)) return "面键B";
        if (k.Equals(EKeys.Gamepad_FaceButton_Left)) return "面键X";
        if (k.Equals(EKeys.Gamepad_FaceButton_Top)) return "面键Y";
        if (k.Equals(EKeys.Gamepad_RightShoulder)) return "肩键RB";
        if (k.Equals(EKeys.Gamepad_LeftThumbstick)) return "左摇杆按下L3";
        if (k.Equals(EKeys.Gamepad_RightThumbstick)) return "右摇杆按下R3";
        if (k.Equals(EKeys.Gamepad_Special_Right)) return "Start";
        if (k.Equals(EKeys.Gamepad_Special_Left)) return "Back";
        return null;
    }

    /// <summary>轴/扳机的中文名（轴事件打点日志用）。不是我们关心的那两根扳机 → null（连一次都不记）。</summary>
    static string? AnalogKeyName(FKey k)
    {
        if (k.Equals(EKeys.Gamepad_LeftTriggerAxis) || k.Equals(EKeys.Gamepad_LeftTrigger)) return "LT(左扳机)";
        if (k.Equals(EKeys.Gamepad_RightTriggerAxis) || k.Equals(EKeys.Gamepad_RightTrigger)) return "RT(右扳机)";
        return null;
    }

    /// <summary>轴/扳机事件（<b>游戏线程</b>；2026-10-12 性能改造 §六·决策 3 的<b>打点</b>）。
    /// <b>只写日志，一点行为都不改</b>：扳机与摇杆照旧由 33ms 循环直读 XInput（那一套是实机验过的）。
    /// <para>这一路是有的（反编译实锤）：<c>b1\UInputPreProcEvent.cs:175-180</c>
    /// （<c>OnAnalogInputEvent</c> 这个 UFunction 体内只有一句 <c>Evt_OnAnalogInputEvent(...)</c>，
    /// 声明在 <c>BGW_EventCollection.cs:1062</c>），而且<b>游戏自己就在订它</b>——
    /// 滑动条 <c>B1UI.GSUI\VISlider.cs:248-254</c> 拿它读轴名/轴值；
    /// 取键取值用 <c>UGSE_UMGFuncLib.GetAnalogKey/GetAnalogValue</c>（与那里同一对函数）。</para>
    /// <para>唯一证不到的是"<b>扳机</b>这一档会不会真的发"——那要看实机日志里有没有
    /// 「轴事件收到(首见): LT/RT」。证到了才轮到"扳机改走事件、撤掉 33ms 直读"。</para></summary>
    static void OnAnalogInput(FAnalogInputEvent e)
    {
        try
        {
            if (!_running) return;
            if (!IsSlotOwner())
            {
                // 热重载：槽位已经是新实例的 → 旧实例立刻摘掉自己（与 OnKeyDown 同款）
                Unbind();
                return;
            }
            var key = UGSE_UMGFuncLib.GetAnalogKey(e);
            float v = UGSE_UMGFuncLib.GetAnalogValue(e);
            var name = AnalogKeyName(key);
            if (name == null) return;
            if (_seenAnalog.Add(name))
                A11yLog.Info($"[XInputPoller] 🎮 轴事件收到(首见): {name} 值={v:0.###}"
                             + "（这一路真的会来；扳机仍走 XInput 直读，行为未改）");
            // 扳机的"过阈/回落到阈下"两沿各留一行（值给三位小数，够看出阈值该定在哪）
            bool down = v >= ANALOG_TRIGGER_THRESHOLD;
            if (name.StartsWith("LT"))
            {
                if (down != _analogLtDown)
                {
                    _analogLtDown = down;
                    A11yLog.Info($"[XInputPoller] 🎮 轴事件: LT {(down ? "过阈(按下)" : "回落(松开)")} 值={v:0.###}");
                }
            }
            else if (down != _analogRtDown)
            {
                _analogRtDown = down;
                A11yLog.Info($"[XInputPoller] 🎮 轴事件: RT {(down ? "过阈(按下)" : "回落(松开)")} 值={v:0.###}");
            }
        }
        catch (Exception ex)
        {
            if (!_analogErrLogged)
            {
                _analogErrLogged = true;
                A11yLog.Warning($"[XInputPoller] 轴事件处理异常（只影响打点，扳机直读照旧）: {ex.Message}");
            }
        }
    }

    /// <summary>开关键按下（<b>游戏线程</b>：跑在游戏的输入预处理里，整体 try/catch）。
    /// ⚠ 这里（以及 <see cref="OnKeyUp"/>、四个 <c>*LongTry</c>、四个 <c>*UpEdge</c>）调
    /// <c>FThreading.RunOnGameThread(...)</c> 是<b>当拍同步执行、不是投递</b>：它在游戏线程上会直接
    /// 内联调用（反编译 <c>FThreading.cs:190-194</c>：<c>if (IsInGameThread()) { func(); return; }</c>）。
    /// 这正是我们要的——判据与动作体与旧轮询逐字一致，只是执行时机从"投递到游戏线程队列"
    /// 变成同帧内立刻跑；<b>刻意不改成 RunOnGameThreadAsync</b>（异步会让"按下→改游戏状态"的时序
    /// 与旧轮询不一致，风险比收益大，2026-10-10 与用户/主代理确认）。</summary>
    static void OnKeyDown(FKeyEvent e)
    {
        try
        {
            if (!_running) return;
            if (!IsSlotOwner())
            {
                // 热重载：槽位已经是新实例的 → 旧实例立刻摘掉自己，防"按一下响两下"
                Unbind();
                return;
            }

            var key = UGSE_EngineFuncLib.GetInputKey(e);
            var name = PadKeyName(key);
            if (name == null) return;    // 键盘事件也从这条路过来：不是手柄开关键就立刻放行

            // 改键态（2026-10-11）：手柄键不能拿来绑 mod 键位（键位归游戏），补一句"只支持键盘键"，
            // 仍在改键态继续等。手柄动作整段让路——不然玩家在改键时按手柄会顺手把游戏功能按出来。
            if (KeyCapture.IsActive)
            {
                KeyCapture.TryAnnounceEditing();
                return;
            }

            long now = Environment.TickCount;
            if (_seenDown.Add(name))
                A11yLog.Info($"[XInputPoller] ✅ 事件收到(按下): {name}");   // 逐套取证：这一套到底会不会来
            if (now - _lastKeyEventAt > StaleClearMs) { ClearHeldAll(); StopAllWatches(); }
            _lastKeyEventAt = now;

            // 非游戏内（主菜单/加载）：与旧轮询同款——整段不响应（按键透传给游戏）
            if (!GameState.IsInGame) return;

            // 2026-12-05：十字键也是"玩家自己在翻确认弹窗的选项"。确认弹窗的"题面优先"闸门
            // 原来只认键盘方向键（KeyboardHotkeys → ConfirmSpeaker.NotifyPlayerNav），手柄玩家在
            // 题面念着时按的每一下都被当成"游戏自己挪焦点"压住 → 听感就是"按了没反应、隔很久才念选项"
            // （实机 12-05 11:19 两个披挂弹窗：四次翻选项全部无声，等闸门自估到点才出声）。
            // 这里只是"让路"，不开口、不拦按键；没在管弹窗时 NotifyPlayerNav 自己什么都不做。
            if (key.Equals(EKeys.Gamepad_DPad_Up) || key.Equals(EKeys.Gamepad_DPad_Down)
                || key.Equals(EKeys.Gamepad_DPad_Left) || key.Equals(EKeys.Gamepad_DPad_Right))
            {
                ConfirmSpeaker.NotifyPlayerNav();
            }

            // 下面每一支都是"旧轮询里那一段按下沿"，判据与分支体逐字照抄；
            // 唯一的形状变化：原来靠"上一拍 wButtons"认边沿，现在靠 _xxxHeld 去重（手柄键不会有系统重复，
            // 顺手把重复也挡了）。
            if (key.Equals(EKeys.Gamepad_DPad_Up))
            {
                if (_dpUpHeld) return;
                _dpUpHeld = true;
                // 2026-10-10 起与其余三键统一：上键的长按计时不再有"在组合闸门里不刷新按下时刻"
                // 那个特例（旧轮询里它可能带着旧时刻，闸门一清就立刻触发长按，偏意外）。
                // 现在一律"闸门清了，再从那一刻起算 500ms"（见 UpLongTry 的返回 false 重挂）。
                _upLongFired = false;
                _upWatch.Arm(UpLongTry, LONG_PRESS_MS);
                if (PlayerAttrMenu.IsOpen) FThreading.RunOnGameThread(PlayerAttrMenu.OnUp);
            }
            else if (key.Equals(EKeys.Gamepad_DPad_Down))
            {
                if (_dpDownHeld) return;
                _dpDownHeld = true;
                _downLongFired = false;
                _downWatch.Arm(DownLongTry, LONG_PRESS_MS);
                if (PlayerAttrMenu.IsOpen) FThreading.RunOnGameThread(PlayerAttrMenu.OnDown);
            }
            else if (key.Equals(EKeys.Gamepad_DPad_Left))
            {
                if (_dpLeftHeld) return;
                _dpLeftHeld = true;
                _leftLongFired = false;
                _leftWatch.Arm(LeftLongTry, LONG_PRESS_MS);
            }
            else if (key.Equals(EKeys.Gamepad_DPad_Right))
            {
                if (_dpRightHeld) return;
                _dpRightHeld = true;
                _rightLongFired = false;
                _rightWatch.Arm(RightLongTry, LONG_PRESS_MS);
            }
            else if (key.Equals(EKeys.Gamepad_FaceButton_Bottom))
            {
                if (_aHeld) return;
                _aHeld = true;
                ADownEdge();
            }
            else if (key.Equals(EKeys.Gamepad_FaceButton_Right)) _bHeld = true;
            else if (key.Equals(EKeys.Gamepad_FaceButton_Left))
            {
                if (_xHeld) return;
                _xHeld = true;
            }
            else if (key.Equals(EKeys.Gamepad_FaceButton_Top)) _yHeld = true;
            else if (key.Equals(EKeys.Gamepad_RightShoulder))
            {
                if (_rbHeld) return;
                _rbHeld = true;
                // 类型一 RB = 疾奔键／播报状态键（短按判定要按下时刻）；类型二也记（松开时顺手清，无害）
                _rbDownAt = now;
            }
            else if (key.Equals(EKeys.Gamepad_LeftThumbstick))
            {
                if (_l3Held) return;
                _l3Held = true;
                L3DownEdge();
            }
            else if (key.Equals(EKeys.Gamepad_RightThumbstick))
            {
                // 2026-11-07 用户需求：双击 R3 = 视角回中、长按 R3 = 解除所有锁定
                // （单击不做事——单击本来就是游戏的"锁定敌人"）。
                if (_r3Held) return;
                _r3Held = true;
                _r3DownAt = now;
                _r3LongFired = false;
                _r3Watch.Arm(R3LongTry, LONG_PRESS_MS);
            }
            else if (key.Equals(EKeys.Gamepad_Special_Right)) _startHeld = true;
            else if (key.Equals(EKeys.Gamepad_Special_Left)) _backHeld = true;
        }
        catch (Exception ex) { A11yLog.Warning($"[XInputPoller] 开关键按下处理异常: {ex.Message}"); }
    }

    /// <summary>开关键松开（游戏线程）。十字键的"短按/双击/菜单"全在这一沿上，与旧轮询的松开沿逐字对应。</summary>
    static void OnKeyUp(FKeyEvent e)
    {
        try
        {
            if (!_running) return;
            var key = UGSE_EngineFuncLib.GetInputKey(e);
            var name = PadKeyName(key);
            if (name == null) return;

            long now = Environment.TickCount;
            if (_seenUp.Add(name))
                A11yLog.Info($"[XInputPoller] ✅ 事件收到(松开): {name}");   // 逐套取证：松开这一沿来不来
            _lastKeyEventAt = now;

            if (key.Equals(EKeys.Gamepad_DPad_Up))
            {
                if (!_dpUpHeld) return;
                _dpUpHeld = false;
                _upWatch.Stop();
                UpUpEdge();
            }
            else if (key.Equals(EKeys.Gamepad_DPad_Down))
            {
                if (!_dpDownHeld) return;
                _dpDownHeld = false;
                _downWatch.Stop();
                DownUpEdge(now);
            }
            else if (key.Equals(EKeys.Gamepad_DPad_Left))
            {
                if (!_dpLeftHeld) return;
                _dpLeftHeld = false;
                _leftWatch.Stop();
                LeftUpEdge(now);
            }
            else if (key.Equals(EKeys.Gamepad_DPad_Right))
            {
                if (!_dpRightHeld) return;
                _dpRightHeld = false;
                _rightWatch.Stop();
                RightUpEdge(now);
            }
            else if (key.Equals(EKeys.Gamepad_FaceButton_Bottom)) _aHeld = false;
            else if (key.Equals(EKeys.Gamepad_FaceButton_Right)) _bHeld = false;
            else if (key.Equals(EKeys.Gamepad_FaceButton_Top)) _yHeld = false;
            else if (key.Equals(EKeys.Gamepad_FaceButton_Left))
            {
                if (!_xHeld) return;
                _xHeld = false;
                if (!GamepadScheme.IsTypeA)
                    StatusKeyReleased(false, -1);   // 类型二：X 是状态键
            }
            else if (key.Equals(EKeys.Gamepad_RightShoulder))
            {
                if (!_rbHeld) return;
                _rbHeld = false;
                long heldMs = _rbDownAt != 0 ? now - _rbDownAt : -1;
                _rbDownAt = 0;
                if (GamepadScheme.IsTypeA)
                    StatusKeyReleased(true, heldMs);       // 类型一：RB 是状态键（短按才算）
            }
            else if (key.Equals(EKeys.Gamepad_LeftThumbstick)) _l3Held = false;
            else if (key.Equals(EKeys.Gamepad_RightThumbstick))
            {
                if (!_r3Held) return;
                _r3Held = false;
                _r3Watch.Stop();
                R3UpEdge(now);   // 2026-11-07：双击=视角回中（长按那一轮不补、按住不放不算单击）
            }
            else if (key.Equals(EKeys.Gamepad_Special_Right)) _startHeld = false;
            else if (key.Equals(EKeys.Gamepad_Special_Left)) _backHeld = false;
        }
        catch (Exception ex) { A11yLog.Warning($"[XInputPoller] 开关键松开处理异常: {ex.Message}"); }
    }

    // ───────── 长按：到点那一下（判据与动作照抄旧轮询里那段长按条件）─────────
    // 返回 true = 这一轮处理完（不再重挂）；false = 守卫还挡着 → 看门狗稍后再看一次。

    static bool LeftLongTry()
    {
        if (!_dpLeftHeld || _leftLongFired) return true;          // 已经松开/已经触发 → 收工
        if (_chordGate || EnvironmentScanSpeaker.IsInputPageBlocked()
            || NavMenu.CurrentMode == NavMenu.Mode.Selecting
            || NavMenu.CurrentMode == NavMenu.Mode.TeleportConfirm)
            return false;
        _leftLongFired = true;
        A11yLog.Debug("[XInputPoller] 左十字长按（建筑锁定）");
        FThreading.RunOnGameThread(NavMenu.OnLeftLongPress);
        return true;
    }

    static bool DownLongTry()
    {
        if (!_dpDownHeld || _downLongFired) return true;
        if (_chordGate || EnvironmentScanSpeaker.IsInputPageBlocked()
            || NavMenu.CurrentMode == NavMenu.Mode.Selecting
            || NavMenu.CurrentMode == NavMenu.Mode.TeleportConfirm
            || PlayerAttrMenu.IsOpen)
            return false;
        _downLongFired = true;
        A11yLog.Debug("[XInputPoller] 下十字长按（怪物锁定）");
        FThreading.RunOnGameThread(NavMenu.OnDownLongPress);
        return true;
    }

    static bool RightLongTry()
    {
        if (!_dpRightHeld || _rightLongFired) return true;
        if (_chordGate || EnvironmentScanSpeaker.IsInputPageBlocked() || GameState.IsTutorialMap
            || PlayerAttrMenu.IsOpen || NavMenu.CurrentMode != NavMenu.Mode.Idle)
            return false;
        _rightLongFired = true;
        A11yLog.Debug("[XInputPoller] 右十字长按（交互物锁定/解锁）");
        FThreading.RunOnGameThread(NavMenu.OnInteractLongPress);
        return true;
    }

    /// <summary>右摇杆长按（<b>2026-11-07 用户需求</b>）：<b>解除所有锁定</b>，与键盘 Alt+回车 同一支
    /// （<see cref="NavMenu.UnlockAll"/>——四个锁槽 + 游戏原生锁一起解、导航归属判定、播报全在那边）。
    /// <para><b>不分输入类型</b>（用户明确"这个就不用分输入类型一和二了"）：两档同一个键。</para>
    /// <para><b>守卫</b>：组合闸门（类型二 LT+R3=放法宝，组合按住期间 R3 归游戏）、输入型页面、mod 自己的门。
    /// 输入型页面在这里<b>挡</b>（键盘 Alt+回车 不挡是因为那是"收拾局面"；而手柄 R3 在菜单里常是别的东西，
    /// 按住半秒的概率不小）——要解锁，先退出菜单再长按。</para>
    /// <para>不要求"在战斗主界面"：锁了一堆之后进背包、出来前想清干净也该管用。</para></summary>
    static bool R3LongTry()
    {
        if (!_r3Held || _r3LongFired) return true;
        if (_chordGate || EnvironmentScanSpeaker.IsInputPageBlocked()
            || PlayerAttrMenu.IsOpen || SettingsMenu.IsOpen || ReviewMode.IsOpen)
            return false;
        _r3LongFired = true;
        A11yLog.Info("[XInputPoller] 右摇杆长按（解除所有锁定）");
        FThreading.RunOnGameThread(NavMenu.UnlockAll);
        return true;
    }

    /// <summary>R3 松开沿（<b>2026-11-07 用户需求</b>）：<b>双击 = 视角回中</b>，与键盘分号键同一支
    /// <see cref="CameraTurnKeys.RequestRecenter"/>——"只在战斗主界面生效"「游戏原生锁定时让位」
    /// 都在那支自己的闸门里（<c>CameraTurnKeys.Allowed</c> + <c>NativeLockName</c>），这里不另判一套，
    /// 免得以后两处判据分叉。
    /// <para>单击什么都不做（单击本来就是游戏的"锁定敌人"，归游戏）。<b>长按那一轮不补一次回中</b>
    /// （<c>_r3LongFired</c>）：按住半秒解锁后再松手，不该再触发一次视角回中。</para>
    /// <para>两次<b>有效松开</b>间隔 ≤ <see cref="DOUBLE_PRESS_MS"/> 才算双击，用完清零防三击。</para></summary>
    static void R3UpEdge(long nowRel)
    {
        long heldMs = _r3DownAt != 0 ? nowRel - _r3DownAt : -1;
        _r3DownAt = 0;
        bool longFired = _r3LongFired;
        _r3LongFired = false;
        bool inputBlocked = EnvironmentScanSpeaker.IsInputPageBlocked();
        bool longHold = heldMs < 0 || heldMs > LONG_PRESS_MS;   // 按住不放 / 没记到按下沿 → 不算单击
        bool dbl = !longFired && !longHold && !_chordGate && !inputBlocked && !PlayerAttrMenu.IsOpen
                   && _r3ReleasedAt != 0 && nowRel - _r3ReleasedAt <= DOUBLE_PRESS_MS;
        if (longFired || longHold || _chordGate || inputBlocked || PlayerAttrMenu.IsOpen)
            _r3ReleasedAt = 0;
        else
            _r3ReleasedAt = nowRel;
        if (dbl)
        {
            _r3ReleasedAt = 0;
            A11yLog.Info("[XInputPoller] 右摇杆双击（视角回中）");
            FThreading.RunOnGameThread(CameraTurnKeys.RequestRecenter);
        }
    }

    static bool UpLongTry()
    {
        if (!_dpUpHeld || _upLongFired) return true;
        if (_chordGate || EnvironmentScanSpeaker.IsInputPageBlocked() || PlayerAttrMenu.IsOpen)
            return false;
        _upLongFired = true;
        A11yLog.Debug("[XInputPoller] 上键长按（剧情导航）");
        FThreading.RunOnGameThread(NavMenu.OnUpLongPress);
        return true;
    }

    // ───────── 按下沿里"当场就干"的两支（A 确认 / L3 属性菜单与重询路线）─────────

    static void ADownEdge()
    {
        if (_chordGate || EnvironmentScanSpeaker.IsInputPageBlocked() || GameState.IsTutorialMap) return;
        if (NavMenu.CurrentMode == NavMenu.Mode.Selecting)
            FThreading.RunOnGameThread(NavMenu.OnConfirm);
        else if (NavMenu.CurrentMode == NavMenu.Mode.TeleportConfirm)
            FThreading.RunOnGameThread(NavMenu.OnTeleportConfirm);
    }

    static void L3DownEdge()
    {
        // 2026-10-06 类型一：法宝（技能同理）是 RT 当组合键 → RT 已经按着时 L3 归游戏
        // （只挡"先按住 RT、再按 L3"这个顺序，游戏那种组合触发要的就是这个顺序）。
        if (_chordGate || (GamepadScheme.IsTypeA && _rtDownNow)) return;
        long now = Environment.TickCount;
        bool l3Double = RouteFollower.IsFollowing && _l3FirstPressAt != 0
                        && now - _l3FirstPressAt <= L3_DOUBLE_MS;
        if (l3Double)
        {
            _l3FirstPressAt = 0;
            A11yLog.Debug("[XInputPoller] 左摇杆双击（主动重询路线）");
            FThreading.RunOnGameThread(RouteFollower.RequestRepath);
        }
        else
        {
            _l3FirstPressAt = RouteFollower.IsFollowing ? now : 0;
            FThreading.RunOnGameThread(PlayerAttrMenu.Toggle);
        }
    }

    // ───────── 松开沿（判据与分支体照抄旧轮询，一个字没改）─────────

    static void UpUpEdge()
    {
        // 上键短按分发：剧情菜单 → 上一站；传送确认中 → 忽略（防翻站干扰确认）；导航中 → 方向引导；无导航静默
        // （探墙已按用户要求移除，2026-08-10；属性菜单打开时上键只属于属性菜单）
        // 2026-10-07（盲人玩家反馈）：战斗中"先短按一次武装、第二下才给方向引导"那段删除 ——
        // 战斗中短按上键＝立即播方位引导，与战斗外一个手感。
        if (!_chordGate && !_upLongFired && !EnvironmentScanSpeaker.IsInputPageBlocked()
            && !GameState.IsTutorialMap && !PlayerAttrMenu.IsOpen)
        {
            if (NavMenu.CurrentMode == NavMenu.Mode.Selecting)
            {
                // 2026-09-19 二改（用户要求恢复）：十字键上=上一站（长按上仍是退出菜单，不受影响）
                A11yLog.Debug("[XInputPoller] 上十字短按（剧情菜单：上一站）");
                FThreading.RunOnGameThread(NavMenu.OnUp);
            }
            else if (NavMenu.CurrentMode != NavMenu.Mode.TeleportConfirm)
            {
                // 导航中 → 路线朝向引导；没在导航（例：问不到路、接力也没落脚点）→
                // 播报当前锁定目标的实时方位/距离（2026-09-19 用户要求）
                A11yLog.Debug("[XInputPoller] 上键短按（导航朝向引导 / 锁定目标实时播报）");
                FThreading.RunOnGameThread(NavMenu.OnUpShortPress);
            }
        }
        _upLongFired = false;
    }

    static void DownUpEdge(long nowRel)
    {
        // 下键松开沿分发（08.22.5 增双击）：Idle+已锁怪物+两次松开间隔≤400ms → 怪物传送询问；
        // 否则单击：剧情菜单 → 下一站（2026-09-19 二改恢复）；传送确认中 → 忽略（防翻站）；怪物已锁定 → 播报锁定目标；Idle → 怪物循环扫描
        // 属性菜单打开时下键只属于属性菜单（松开沿不扫怪，2026-08-11 修复双触发）
        // 战斗下键不静默（08-21 定稿）→ 双击判定同战斗外，战里战外同一套传送规矩
        bool inputBlocked = EnvironmentScanSpeaker.IsInputPageBlocked();
        // 双击下键（2026-09-19 改A方案，三改维持）：锁着"还活着的怪" → 怪物传送询问
        // （用户 2026-09-19 选的方案 A：这条不改，所以锁怪时三击招云也会被第 2 下弹框挡掉）；
        // 没有可用的怪锁 → 双击只是"连按三下手势"的前半截，由 CloudMoveGate 拦着，
        // 满三下那一下才放行招云/落云（见下面的 ConsumeCloudPress）
        bool downDouble = !_chordGate && !_downLongFired && !inputBlocked && !PlayerAttrMenu.IsOpen
                          && NavMenu.CurrentMode == NavMenu.Mode.Idle && NavMenu.EnemyLockUsable
                          && _downReleasedAt != 0 && nowRel - _downReleasedAt <= DOUBLE_PRESS_MS;
        // 长按/组合/输入页/菜单/属性页里的松开不参与双击计时（防跨场景误判：长按锁定后紧接单击）
        if (_downLongFired || _chordGate || inputBlocked || PlayerAttrMenu.IsOpen || NavMenu.CurrentMode != NavMenu.Mode.Idle)
            _downReleasedAt = 0;
        else
            _downReleasedAt = nowRel;
        if (!_chordGate && !_downLongFired && !PlayerAttrMenu.IsOpen)
        {
            if (NavMenu.CurrentMode == NavMenu.Mode.Selecting)
            {
                // 2026-09-19 二改（用户要求恢复）：招云已由 CloudMoveGate 接管，
                // 且闸门第一道就是"菜单/确认框开着时一律不招云" → 误触风险消失，下键恢复"下一站"
                A11yLog.Debug("[XInputPoller] 下十字短按（剧情菜单：下一站）");
                FThreading.RunOnGameThread(NavMenu.OnDown);
            }
            else if (downDouble)
            {
                A11yLog.Debug("[XInputPoller] 下十字双击（怪物传送询问）");
                // 先取消第一下的单击播报（叮声 + 挂起的念词），再弹传送询问（2026-08-30）
                FThreading.RunOnGameThread(() =>
                {
                    EnvironmentScanSpeaker.CancelCurrentScan();
                    NavMenu.OnEnemyTeleportRequest();
                });
            }
            else if (A11yMod.Patches.CloudMoveGate.ConsumeCloudPress(out bool isCloudFire))
            {
                // 连按招云手势（2026-09-19 三改）：云那边已放行/已拦下，这里只掐掉扫怪播报。
                // 中间那下（第 2 下）**不掐**前一下的播报——用户定的是"只听第 1 下的扫怪 +
                // 最后一下的上云/落云"，中间那下就掐会把第 1 下掐成半声叮、什么都听不见；
                // 招云那下（第 3 下）才顺带取消挂起的叮声/念词（承接 2026-08-30 的写法）。
                A11yLog.Debug($"[XInputPoller] 下十字连按招云（第{(isCloudFire ? "3" : "2")}下）：跳过本次扫怪");
                if (isCloudFire)
                    FThreading.RunOnGameThread(EnvironmentScanSpeaker.CancelCurrentScan);
            }
            // 2026-10-05：槽空但**游戏手动原生锁**着时也走播报（HasEnemyLockOrNative）——
            // 原生锁（键盘回车那条路）不装槽，以前这里会掉到下面"再扫一遍怪"；
            // 游戏自己挂的自动锁/技能锁不算（那会把扫怪键长期顶掉，见 NavMenu 那个标志的注释）
            else if (NavMenu.CurrentMode != NavMenu.Mode.TeleportConfirm && NavMenu.HasEnemyLockOrNative && !inputBlocked)
            {
                FThreading.RunOnGameThread(NavMenu.SpeakEnemyLocked);
            }
            else if (!inputBlocked && NavMenu.CurrentMode != NavMenu.Mode.TeleportConfirm)
            {
                A11yLog.Debug("[XInputPoller] 下十字触发（怪物扫描）");
                FThreading.RunOnGameThread(() => EnvironmentScanSpeaker.OnEnemyScanKey());
            }
        }
        _downLongFired = false;
    }

    static void LeftUpEdge(long nowRelL)
    {
        // 左键松开沿分发（08.22.5 增双击）：Idle+已锁建筑+两次松开间隔≤400ms → 建筑传送询问；
        // 否则单击：传送确认中左短按=切"取消"；Selecting=重播当前站；其余=建筑扫描（锁定与否都可扫）
        // 08.22.6：战斗中传送询问框打开时左键解禁（只切选项，框关闭即恢复静默）
        // 2026-10-07（盲人玩家反馈）：战斗中"先短按一次武装、第二下才扫"那段删除 ——
        // 战斗中短按左键＝立即扫建筑，与战斗外一个手感。
        bool inputBlocked = EnvironmentScanSpeaker.IsInputPageBlocked();
        bool leftDouble = !_chordGate && !_leftLongFired && !inputBlocked
                          && NavMenu.CurrentMode == NavMenu.Mode.Idle && NavMenu.IsLandmarkLocked
                          && _leftReleasedAt != 0 && nowRelL - _leftReleasedAt <= DOUBLE_PRESS_MS;
        // 长按/组合/输入页/菜单里的松开不参与双击计时（防跨场景误判：长按锁定后紧接单击）
        if (_leftLongFired || _chordGate || inputBlocked || NavMenu.CurrentMode != NavMenu.Mode.Idle)
            _leftReleasedAt = 0;
        else
            _leftReleasedAt = nowRelL;
        if (!_chordGate && !_leftLongFired && !inputBlocked)
        {
            if (NavMenu.CurrentMode == NavMenu.Mode.TeleportConfirm)
            {
                // 2026-09-19 二改（用户要求恢复）：十字键左=选"取消"
                A11yLog.Debug("[XInputPoller] 左十字短按（传送确认：取消）");
                FThreading.RunOnGameThread(() => NavMenu.OnTeleportChoiceSet(false));
            }
            else if (leftDouble)
            {
                A11yLog.Debug("[XInputPoller] 左十字双击（建筑传送询问）");
                // 先取消第一下的单击播报（叮声 + 挂起的念词），再弹传送询问（2026-08-30）
                FThreading.RunOnGameThread(() =>
                {
                    EnvironmentScanSpeaker.CancelCurrentScan();
                    NavMenu.OnLandmarkTeleportRequest();
                });
            }
            else
            {
                A11yLog.Debug("[XInputPoller] 左十字短按");
                FThreading.RunOnGameThread(NavMenu.OnShortPress);
            }
        }
        _leftLongFired = false;
    }

    static void RightUpEdge(long nowRelR)
    {
        // 右键松开沿分发（08.22.5 用户定稿"每键只管自己的传送"）：
        // 输入型页面/教学/属性菜单静默；**战斗中不再静默**（2026-10-07 撤闸）；
        // Selecting=剧情站传送确认入口；TeleportConfirm=切"确认/取消"；
        // Idle 单击=交互物扫描（08-21 原契约恢复，锁定/导航中照扫）；
        // Idle 双击+已锁交互物=交互锁传送询问（锁空时双击=两次扫描，静默不打扰）。
        // 2026-10-07（盲人玩家反馈）：战斗中"先短按一次武装、第二下才扫"那段删除 ——
        // 战斗中短按右键＝立即扫交互物，与战斗外一个手感。
        bool inputBlocked = EnvironmentScanSpeaker.IsInputPageBlocked();
        bool rightDouble = !_chordGate && !_rightLongFired && !inputBlocked
                           && !GameState.IsTutorialMap && !PlayerAttrMenu.IsOpen
                           && NavMenu.CurrentMode == NavMenu.Mode.Idle && NavMenu.IsInteractLocked
                           && _rightReleasedAt != 0 && nowRelR - _rightReleasedAt <= DOUBLE_PRESS_MS;
        // 长按/组合/输入页/教学/属性/菜单里的松开不参与双击计时（防跨场景误判）
        if (_rightLongFired || _chordGate || inputBlocked || GameState.IsTutorialMap
            || PlayerAttrMenu.IsOpen || NavMenu.CurrentMode != NavMenu.Mode.Idle)
            _rightReleasedAt = 0;
        else
            _rightReleasedAt = nowRelR;
        if (!_chordGate && !_rightLongFired && !inputBlocked
            && !GameState.IsTutorialMap && !PlayerAttrMenu.IsOpen)
        {
            if (NavMenu.CurrentMode == NavMenu.Mode.Selecting)
            {
                // 2026-09-19 二改（用户要求恢复）：十字键右=传送询问
                A11yLog.Debug("[XInputPoller] 右十字短按（剧情菜单：传送询问）");
                FThreading.RunOnGameThread(NavMenu.OnTeleportRequest);
            }
            else if (NavMenu.CurrentMode == NavMenu.Mode.TeleportConfirm)
            {
                // 2026-09-19 二改（用户要求恢复）：十字键右=选"确认"
                A11yLog.Debug("[XInputPoller] 右十字短按（传送确认：确认）");
                FThreading.RunOnGameThread(() => NavMenu.OnTeleportChoiceSet(true));
            }
            else if (rightDouble)
            {
                A11yLog.Debug("[XInputPoller] 右十字双击（交互锁传送询问）");
                // 先取消第一下的单击播报（叮声 + 挂起的念词），再弹传送询问（2026-08-30）
                FThreading.RunOnGameThread(() =>
                {
                    EnvironmentScanSpeaker.CancelCurrentScan();
                    NavMenu.OnInteractTeleportRequest();
                });
            }
            else if (NavMenu.IsInteractLocked)
            {
                // 锁定交互物时短按右键 = 复读锁定目标（到达后重新确认宝箱位置），
                // 不再走扫描循环（2026-08-30 方案二）。想扫别的先长按右键解锁。
                A11yLog.Debug("[XInputPoller] 右十字短按（锁定交互物复读）");
                FThreading.RunOnGameThread(NavMenu.SpeakInteractLocked);
            }
            else
            {
                A11yLog.Debug("[XInputPoller] 右十字短按（交互物扫描）");
                FThreading.RunOnGameThread(() => EnvironmentScanSpeaker.OnInteractScanKey());
            }
        }
        _rightLongFired = false;
    }

    /// <summary>播报玩家状态：松开沿 → 查询自己状态（战斗辅助）。
    /// 2026-10-06 按输入类型定键：类型二 = X（就是交互键，原来那口径一字未改）；
    /// 类型一 = RB（疾奔键）—— RT 在类型一是法术/技能/法宝的组合键，太忙，不挂状态查询。
    /// 类型一多一道"短按"判定：RB 按住不放是疾奔，松开时超过 RB_TAP_MS 一律不念
    /// （不然每停一次疾奔就念一遍状态，纯噪音）；想听状态就干净地短按一下 RB。
    /// 守卫：组合静默闸门；输入型页面打开时不响应；教学序章地图不响应；
    /// 剧情菜单打开时不响应（菜单契约：只有上下/A/长按上有效，其余按键全部忽略——2026-08-11 排查补齐）；
    /// "面前有交互物就静默"那条守卫在 BattleSpeaker 内（游戏线程）——类型二是因为 X 就是
    /// 交互键才需要它，类型一的 RB 照走同一条路（用户 2026-10-06 要求参照类型二）。
    /// <para><b>2026-10-13 双击</b>（用户原话「手柄的话就是双击x键，输入类型一的手柄的话就是
    /// 双击那个疾奔键，好像是rb来着」）：同一个松开沿上再看一眼"上一次有效松开是不是就在
    /// <see cref="STATUS_DOUBLE_MS"/> 之内"——是就是双击，改念气力/神力百分比
    /// （<see cref="BattleSpeaker.OnStaminaEnergyKeyShortPress"/>），单击那套一字未动。
    /// 类型一的"短按"判定对两下都生效（RB 按住那两下本来就按 statusUp 拦掉了）。</para>
    /// <para><b>2026-11-12 三连</b>（用户要求新加"元气"热键）：同一把尺子再往前看一次——本次、
    /// 上一次、上上次三者的相邻间隔都 ≤ <see cref="STATUS_DOUBLE_MS"/> 就是三连，改念
    /// 化身元气/法宝元气百分比（<see cref="BattleSpeaker.OnVigorFabaoKeyShortPress"/>）。
    /// 三连时第 1、2 下已经把"全量状态""气力/神力"念出去了（不延迟口径，用户 2026-11-12 明确
    /// 接受"漏半句无所谓"），第 3 下把它们打断；念完把两个时间戳清零，第 4 下重新从单击算起。</para></summary>
    static void StatusKeyReleased(bool typeA, long rbHeldMs)
    {
        string statusKey = typeA ? "RB" : "X";
        bool statusUp = !typeA || (rbHeldMs >= 0 && rbHeldMs <= RB_TAP_MS);
        if (statusUp)
        {
            bool inputBlocked = EnvironmentScanSpeaker.IsInputPageBlocked();
            bool storyMenu = NavMenu.CurrentMode == NavMenu.Mode.Selecting
                             || NavMenu.CurrentMode == NavMenu.Mode.TeleportConfirm;
            long now = Environment.TickCount;
            // 双击 = 两次"有效松开"间隔 ≤ STATUS_DOUBLE_MS（与十字键那三个双击同一把尺子：
            // 松到松，不是按到按）。2026-10-13 用户要求：双击改念气力/神力。
            // **第一下不拦**（用户在"不延迟"与"第一下等 0.4 秒"里选了前者）——所以双击时会先
            // 听到半句全量状态、随即被气力/神力那句打断，换来的是单击状态播报零延迟。
            long lastRelease = typeA ? _rbReleasedAt : _xReleasedAt;
            long prevRelease = typeA ? _rbPrevReleasedAt : _xPrevReleasedAt;
            bool isDouble = lastRelease != 0 && now - lastRelease <= STATUS_DOUBLE_MS;
            // 三连（2026-11-12 元气键）：在"双击成立"之上，上一次松开与上上次也得在同一个窗口里。
            bool isTriple = isDouble && prevRelease != 0 && lastRelease - prevRelease <= STATUS_DOUBLE_MS;
            // 长按/组合闸门/输入页/教学/剧情菜单里的松开不参与双击/三连计时（照抄十字键那三个，
            // 防跨场景误判：菜单里那一下不该和回来后的第一下凑成"双击"）。
            long stamp = (!_chordGate && !inputBlocked && !GameState.IsTutorialMap && !storyMenu) ? now : 0;
            // 时间戳往前挪一格：本轮的 lastRelease 变成下一轮的"前一次"。
            if (typeA) { _rbPrevReleasedAt = lastRelease; _rbReleasedAt = stamp; }
            else { _xPrevReleasedAt = lastRelease; _xReleasedAt = stamp; }

            if (_chordGate)
            {
                A11yLog.Debug($"[XInputPoller] {statusKey} 键忽略: 组合静默闸门（{DescribeChordKey(typeA)}）");
            }
            else if (storyMenu)
            {
                A11yLog.Debug($"[XInputPoller] {statusKey} 键忽略: 剧情菜单/传送确认打开");
            }
            else if (inputBlocked)
            {
                A11yLog.Debug($"[XInputPoller] {statusKey} 键忽略: 输入型页面 ({string.Join(",", GameState.VisiblePages)})");
            }
            else if (GameState.IsTutorialMap)
            {
                A11yLog.Debug($"[XInputPoller] {statusKey} 键忽略: 教学序章地图");
            }
            else if (isTriple)
            {
                // 元气查询（2026-11-12）：三下的相邻间隔都在 STATUS_DOUBLE_MS 内。
                // 念完把两个时间戳都清掉——第 4 下重新从"单击"算起，不然一路连按会一直当三连。
                bool isInteractKey = !typeA;
                A11yLog.Info($"[XInputPoller] {statusKey} 键三连（元气查询，输入类型{(typeA ? "一" : "二")}）");
                if (typeA) { _rbReleasedAt = 0; _rbPrevReleasedAt = 0; }
                else { _xReleasedAt = 0; _xPrevReleasedAt = 0; }
                FThreading.RunOnGameThread(() => BattleSpeaker.OnVigorFabaoKeyShortPress(isInteractKey));
            }
            else if (isDouble)
            {
                // 交互守卫只跟"交互键"走（用户 2026-10-06 口径，2026-10-13 的新查询照走同一条）：
                // 类型二的状态键 X 就是交互键 → 套守卫；类型一的 RB 是疾奔键 → 不套。
                bool isInteractKey = !typeA;
                A11yLog.Info($"[XInputPoller] {statusKey} 键双击（气力/神力查询，输入类型{(typeA ? "一" : "二")}）");
                FThreading.RunOnGameThread(() => BattleSpeaker.OnStaminaEnergyKeyShortPress(isInteractKey));
            }
            else
            {
                // 交互守卫只跟"交互键"走（用户 2026-10-06 口径）：类型二的状态键 X 就是
                // 交互键 → 套守卫（靠近交互物静默透传）；类型一的状态键是 RB（疾奔键），
                // 跟交互没关系 → 不套守卫，站宝箱跟前按也照念。
                bool isInteractKey = !typeA;
                A11yLog.Debug($"[XInputPoller] {statusKey} 键单击（玩家状态查询，输入类型{(typeA ? "一" : "二")}，"
                              + $"{(isInteractKey ? "走交互守卫" : "不套交互守卫")}）");
                FThreading.RunOnGameThread(() => BattleSpeaker.OnStatusKeyShortPress(isInteractKey));
            }
        }
        else if (typeA)
        {
            // 类型一独有：RB 是疾奔键，按住时长超上限那一下=疾奔松手，不念状态
            A11yLog.Debug($"[XInputPoller] RB 键忽略: 按住 {(rbHeldMs < 0 ? "未记到" : rbHeldMs + "ms")}"
                          + $" 超过短按上限 {RB_TAP_MS}ms（在疾奔，松手不念状态）");
        }
    }

    /// <summary>日志用：当前输入类型的组合静默闸门是哪个键（类型一 RT / 类型二 LT）。</summary>
    static string DescribeChordKey(bool typeA) => typeA ? "类型一闸门=RT" : "类型二闸门=LT";

    /// <summary>这一拍跑一次（游戏线程）。<b>2026-10-12 性能改造 §第 4 批</b>：原来是
    /// <c>while(...) { … Thread.Sleep(33); }</c> 那支自己起的线程，现在由 <see cref="GameFrameTick"/>
    /// 按 33ms 节流在游戏每帧泵上调用——节拍口径不变（声呐响铃、组合静默闸门的判定一个字没改），
    /// 省掉的是"每拍往游戏线程投一趟"的跨线程往返与那支线程本身。
    /// 钩子万一挂不上，<see cref="GameFrameTick"/> 会退化成 33ms 兜底泵线程，这里一个字都不用改。</summary>
    public static void Tick()
    {
        if (!_running) return;

        // 非游戏内（主菜单/加载）：把"按着"的账、长按看门狗、组合闸门一并作废。
        // 旧版是每 300ms 醒来重做一遍；现在只在"刚离开游戏内"那一拍做一次（同一件事，不重复做）。
        if (!GameState.IsInGame)
        {
            if (_wasInGame)
            {
                _wasInGame = false;
                _hasPrevPad = false;
                // 2026-10-10 §四.7·7.3：开关键的"按着"账与长按看门狗一并作废（与 hasPrev 同款基线复位）
                ClearHeldAll();
                StopAllWatches();
                _chordGate = false;
                _ltDownAt = 0;
                _ltChordDuringHold = false;
                _rtDownNow = false;
                // 2026-10-13：状态键的双击计时一并作废（不然"上把退出前按的那一下"可能和
                // 回来后的第一下凑成双击，念出气力/神力而不是全量状态）。
                // 2026-11-12：三连的"前一次"时刻一起清（同理会跟回来后的两下凑成三连，念出元气）。
                _xReleasedAt = 0;
                _rbReleasedAt = 0;
                _xPrevReleasedAt = 0;
                _rbPrevReleasedAt = 0;
                // 2026-10-05：出游戏内（加载/主菜单/回标题）时把属性菜单收掉——
                // 下面是"离开披挂页自动关闭"那一段，出游戏内之后不再跑，不收就会把菜单状态带过场景。
                if (PlayerAttrMenu.IsOpen) PlayerAttrMenu.Close();
            }
            return;
        }
        _wasInGame = true;

        try
        {
                // 2026-10-05 修复（用户实机：不接手柄时键盘 L 呼不出属性菜单＋切到根器页菜单不关）：
                // 这一段原来整个包在"XInput 读到了手柄"里面，于是**没手柄时下半段那些与手柄无关的
                // 每拍活计全都停摆**——属性菜单自动关闭、锁定目标巡检、声呐一个都不跑；键盘侧功能于是
                // "有时灵有时不灵"。现在只有"读手柄扳机"关在 hasPad 里，下半段每拍照跑。
                // （原文还点了"一级页签/分类记账"和"输入类型巡检"两项：2026-10-10 §四.5·5.1/5.2/5.3
                //   已把它们从这一拍挪去订游戏通知，这一拍不再有那两件事。）
                bool hasPad = XInputGetState(0, out var st) == 0;
                int padState = hasPad ? 1 : 0;
                if (padState != _padState)
                {
                    _padState = padState;
                    A11yLog.Info(hasPad
                        ? "[XInputPoller] 手柄已连接：手柄按键由游戏按键事件投递（本拍只读扳机 + 声呐/巡检）"
                        : "[XInputPoller] 未检测到手柄：手柄按键没有来源，键盘侧功能与声呐/锁定巡检/属性菜单照常");
                }
                if (hasPad)
                {
                    // 2026-12-05：左摇杆同样在翻确认弹窗的选项（手柄十字键那条走 OnKeyDown）。
                    // 只在"本类正在管一个确认弹窗"时看，过阈（0.6，正常漂移远达不到）就让题面让路。
                    // 这不是新增轮询：这一拍本来就在直读 XInput（扳机/摇杆），这里只是顺手看一眼数字。
                    if (ConfirmSpeaker.IsHandling)
                    {
                        short stickX = st.Gamepad.sThumbLX, stickY = st.Gamepad.sThumbLY;
                        if (Math.Abs((int)stickX) > 19660 || Math.Abs((int)stickY) > 19660)
                            ConfirmSpeaker.NotifyPlayerNav();
                    }

                    // 输入型页面（菜单/背包/设置等）打开时：不拦截任何按键，全部透传给游戏
                    bool inputBlocked = EnvironmentScanSpeaker.IsInputPageBlocked();

                    // 剧情菜单只能在战斗主界面使用：输入型页面打开（背包/修行/设置等）→ 自动退出菜单（2026-08-11）。
                    // 2026-10-05 起这条判据的"大网"在 MenuGate（2026-10-10 起由 Evt_SetInputMode / Evt_UIActived
                    // 触发 MenuGate.OnGateMaybeChanged，事件之后一次性 200ms 确认），
                    // 这里留着的是手柄这一拍的即时反应（更早一点点，两者重复调用是空操作）。
                    if (NavMenu.CurrentMode == NavMenu.Mode.Selecting && inputBlocked)
                        FThreading.RunOnGameThread(() => NavMenu.ExitMenuOnUiOpen());

                    // ── 当前手柄输入类型（2026-10-06）──
                    // 类型二（DS）：法术/技能组合键 = LT、交互键 = X —— 就是本文件原来的那套，一字未改；
                    // 类型一（MH）：法术/技能/法宝的组合键 = RT、交互键 = RT、疾奔 = RB，
                    // LT 只是棍花/技能直按键（不当闸门），播报玩家状态挂在 RB（疾奔键）上。
                    bool typeA = GamepadScheme.IsTypeA;

                    // ── 按键状态（2026-10-10 性能改造 §四.7·7.3）──
                    // 手柄开关键（十字键/面键/肩键/L3/Start/Back）的按下沿、长按、短按、双击
                    // **已经全部搬到游戏按键事件里**（见上面 OnKeyDown/OnKeyUp 与 *_Try/*Edge 那一批）。
                    // 这一拍只剩两件事：① 摇杆/扳机直读（§〇 决策，不改）；② 组合静默闸门
                    // （它的判定要同时看扳机与数字键，数字那几位由事件维护）。
                    //
                    // ── 战斗闸门（2026-08-21 加，2026-10-07 按盲人玩家反馈**整段撤掉**）──
                    // 原先战斗中（Boss/头目/小怪）左/上/右 全部静默透传，只有下键与状态查询键能出声，
                    // 左/右/上还得先短按一次"武装"才放行；盲人玩家反馈"扫描建筑和交互物不要多按一次、
                    // 不要战斗限制" → 战斗里与战斗外一套规矩。搬到按键事件里的那些分支同样是这个"没有
                    // 战斗闸门"的版本（CombatGate 本身继续跑：它只负责"这算不算一场战斗"，
                    // 供击败播报认 Boss、伤害播报等用）。
                    //
                    // 组合静默闸门（原 LT 那套，2026-10-06 改成"跟当前类型的技能组合键走"）：
                    // 类型二 LT+任意键、类型一 RT+任意键（放法术/技能/法宝那几种组合键）
                    // 同时按住期间 mod 全部静默（长按/短按/扫描/菜单/状态查询都不触发）。
                    bool ltDown = st.Gamepad.bLeftTrigger >= TRIGGER_THRESHOLD;
                    bool ltWas = _hasPrevPad && _prevPad.Gamepad.bLeftTrigger >= TRIGGER_THRESHOLD;
                    bool rtDown = st.Gamepad.bRightTrigger >= TRIGGER_THRESHOLD;
                    bool chordDown = typeA ? rtDown : ltDown;      // 闸门键当前按住？
                    // 事件那边要用它（类型一：RT 按着时 L3 让给游戏 = 放法宝）；33ms 的陈旧无妨，
                    // 那本来就是"一直按着"的键。
                    _rtDownNow = rtDown;

                    // 组合键集合：方向四键 + A/B/X/Y（两两组合，非四键同时）。
                    // 位序与原来逐字一致，只是这几位现在由**按键事件**维护（_xxxHeld），
                    // 扳机那两位照旧来自上面这几次 XInput 直读。
                    ushort comboMask = (ushort)((_dpUpHeld ? 1 : 0) | (_dpDownHeld ? 2 : 0) | (_dpLeftHeld ? 4 : 0) |
                                                (_dpRightHeld ? 8 : 0) | (_aHeld ? 0x10 : 0) | (_bHeld ? 0x20 : 0) |
                                                (_xHeld ? 0x40 : 0) | (_yHeld ? 0x80 : 0));
                    // 类型一额外算进组合集合的两个键（类型二一个位都没动）：
                    //  类型一的拍照是 RT+Start，不认它俩的话"按 RT 拍照、松手"会被当成
                    //  "干净地按了一下"而误念状态。
                    //  RB（类型一的播报状态键）**不**算进来——用户 2026-10-06 口径：
                    //  跟"交互/组合静默"沾边的只有 RT（类型一的交互键），RB 只管播报，不参与静默。
                    if (typeA)
                    {
                        if (_startHeld) comboMask |= 0x100;
                        if (_backHeld) comboMask |= 0x200;
                    }

                    // ── "组合的另一半"（2026-11-05 补全）──────────────────────────────
                    // 用户实机：类型二 放精魄（LT+RT）、放法宝（LT+R3）时松手被判成"短按一下"，
                    // 顺手把路标声呐打开了。原因就是这里原来只认 comboMask（十字/面键），
                    // 而这两组组合的另一半是**另一根扳机**与 **R3**——都不在 mask 里。
                    // 现在从 XInput 的 wButtons 直接取（<see cref="PAD_PARTNER_BITS"/>：十字/面键/
                    // Start/Back/R3；LB/RB/L3 有意不含，理由见常量注释），扳机单独按类型取。
                    bool otherButtons = (st.Gamepad.wButtons & PAD_PARTNER_BITS) != 0;
                    // 闸门键的"另一半"：类型二闸门键是 LT → 另一半是 RT；类型一闸门键是 RT → 另一半是 LT。
                    // （注意类型一**不能**因此把"按住 LT 舞棍花 + 十字"变成闸门：chordDown 是 RT，LT 单独时 false。）
                    bool chordPartner = otherButtons || (typeA ? ltDown : rtDown) || comboMask != 0;
                    // LT 短按的"另一半"：LT 自己永远不算，另一根扳机恒为 RT
                    // （类型二 精魄 = LT+RT、类型一 精魄 = RT+LT，反正都得按着 RT）。
                    bool ltPartner = otherButtons || rtDown || comboMask != 0;

                    // 组合进入/解除（2026-11-05 改写）：闸门键与"另一半"**同时按着**就是一次组合。
                    // 原来靠 comboMask 的两个"上升沿"条件拼（谁先按都认），现在每拍直接看"两个都按着"，
                    // 先按后按都成立、也不会因为中间丢一拍而漏判。
                    if (chordDown && chordPartner) _chordGate = true;

                    // ── 路标声呐：LT 短按（2026-10-09 用户需求，计划 docs/路标声呐-实施计划.md §3.3）──
                    // 两档输入类型**都用 LT**：类型二 LT 本来就是组合前缀（单独按游戏里什么都不干），
                    // 类型一 LT 是棍花/技能直按键——用户已知并接受"短按 LT 会舞一下棍花"这个代价
                    // （类型一没有空闲键可用，RT 一按就交互，见计划 §2.5）。
                    // 只认**干净地短按一下**：按下 → 松开 ≤ LT_TAP_MS，且**按住期间没碰任何别的键**；
                    // 判定做在松开那一下（与类型一 RB"短按才念状态"那套同一个写法）。
                    // 长按一律不算：类型一按住 LT 要持续舞棍花，松手不该顺手把声呐开上。
                    // 2026-11-05：判据里的"别的键"换成上面的 ltPartner（补上 RT 与 R3 等），
                    // 并在松开那一拍再取一次现况——防"另一半与 LT 同一拍松手"被漏掉。
                    if (ltDown && !ltWas)
                    {
                        _ltDownAt = Environment.TickCount;
                        _ltChordDuringHold = false;
                    }
                    if (ltDown && ltPartner) _ltChordDuringHold = true;   // 按住期间碰了"另一半" → 这一轮作废
                    if (!ltDown && ltWas)
                    {
                        long ltHeldMs = _ltDownAt != 0 ? Environment.TickCount - _ltDownAt : -1;
                        _ltDownAt = 0;
                        bool touched = _ltChordDuringHold || otherButtons || rtDown || comboMask != 0;
                        _ltChordDuringHold = false;
                        // 这一下算不算"干净地短按一下"：按住期间没碰别的键 + 时长在上限内 + 不在组合静默闸门里 + 没开输入型页面。
                        bool ltTap = !touched && ltHeldMs >= 0 && ltHeldMs <= LT_TAP_MS
                                     && !_chordGate && !inputBlocked;
                        if (ltTap) FThreading.RunOnGameThread(WaypointSonar.HandleGamepadTap);
                        // 取证（2026-11-05）：本来够得上"短按一下"、却因为碰过组合的另一半被作废时留一行。
                        // 精魄/法宝那几下都该走到这里；日志里看不到这一行 = 组合还没被认出来。
                        else if (touched && ltHeldMs >= 0 && ltHeldMs <= LT_TAP_MS)
                            A11yLog.Debug("[XInputPoller] LT 短按作废：按住期间碰过组合的另一半"
                                          + "（另一根扳机 / R3 / 面键 / 十字 / Start / Back）");
                    }

                    // 输入页面内按住不计长按时长（2026-08-11 修复）：原来靠"输入页里每拍刷新按下时刻"
                    // 实现；2026-10-10 起把等价做法放进长按看门狗（到点发现还在输入页 → 重挂一整段
                    // LONG_PRESS_MS，离开输入页后重新起算），见 LongWatch 的注释。

                    // 组合解除判定：闸门键与"另一半"全部松开才清除（"依次松手"照样不会提前清）
                    if (!chordDown && !chordPartner) _chordGate = false;

                    _prevPad = st;
                    _hasPrevPad = true;
                }
                else if (_hasPrevPad || _chordGate)
                {
                    // 手柄掉了（拔线/休眠/换档位）：边沿基线作废，免得重连后第一拍把
                    // "上次的按键"当成一直按着（会把长按判定直接点着）；组合闸门一并作废。
                    _hasPrevPad = false;
                    _chordGate = false;
                    // LT 短按（路标声呐）的记账一并作废：拔线时按着的那个 LT 不该在重连后被凑成"短按一下"
                    _ltDownAt = 0;
                    _ltChordDuringHold = false;
                    // 2026-10-10 §四.7·7.3：开关键的"按着"账与长按看门狗同理作废
                    _rtDownNow = false;
                    ClearHeldAll();
                    StopAllWatches();
                }

                // ── 以下每拍都跑（与有没有手柄无关）──────────────────────────────
                // 2026-10-05 从上面"有手柄"那一段里搬出来：这些是 mod 自己的记账/巡检，
                // 手柄只是它们的另一个输入源；跟着手柄一起停摆，键盘玩家就整个功能失灵。

                // 路标声呐（2026-10-09 用户需求）：跟方位 / 算节拍 / 响铃 / 盯"目标还在不在"。
                // 33ms 一拍（比计划要的 50ms 方位刷新还密）。
                // 放在这一段（而不是"有手柄"那一段）是必须的：键盘玩家按退格启停声呐，一样得响。
                // 2026-10-12 §0.1：声呐关着时连这一句都不进来（原来每拍无条件投一趟，
                // 关着声呐也在往游戏线程跑空趟）；判据只读 mod 自己的字段，不碰 UE。
                if (WaypointSonar.NeedsTick) WaypointSonar.Poll();

                // 输入类型（2026-10-06；2026-10-10 性能改造 §四.5·5.3）：原来这里每 30 拍
                // （≈1s）投一趟 GamepadScheme.Poll 读权威档位——整支删掉，改成挂游戏自己的
                // FGamepadTracker.Apply() 后置（InputSettingTrackerPatch），切档当拍换口径。

                // 锁定目标主动巡检（消失/被交互自动解锁）：每 ~500ms
                if (++_pollTick >= 15)
                {
                    _pollTick = 0;
                    NavMenu.PollLockedTarget();
                }

                // 门自动退出（2026-10-05 用户要求）：2026-10-10 性能改造 §四.5·5.4 起**不再巡检**——
                // 改由游戏自己的 Evt_SetInputMode / Evt_ResetInputMode 与 Evt_UIActived 触发
                // MenuGate.OnGateMaybeChanged()（事件之后一次性 200ms 再确认，判据一个字没改）。
                // 这里那一趟每 3 拍 ≈100ms 的阻塞投递因此整支删掉。

                // 属性菜单自动关闭：离开披挂分类（切页签）或披挂页不在台上（关背包/换页）→ 菜单关闭。
                // 双保险（2026-08-11 修复）：关背包回战斗主界面时焦点事件可能不触发（分类不更新），
                // 用页面可见性兜底——任一条件成立即关。
                // 2026-10-05：判据并成 PlayerAttrMenu.IsEquipContext()（与开关守卫同一句），
                // 且这一拍现在没手柄也跑——用户实机就是"手柄掉线后切到根器页，菜单再没人关"。
                if (PlayerAttrMenu.IsOpen && !PlayerAttrMenu.IsEquipContext())
                    PlayerAttrMenu.Close();
                // 一级页签播报（2026-08-29 方案 B）：2026-10-10 性能改造已改为订
                // DSRoleMain.WorkingTab（`BagTabAnnouncer.TryInit`，见计划 §四.5·5.1），
                // 这里那一趟 33ms 阻塞投递**整支删掉**——常态下这一拍不再往游戏线程跑。

                // 行囊二级分类播报（2026-08-29 提速）：2026-10-10 性能改造已改为页面构造时订
                // DSBagMain.WorkingTab（`BagMainPatch` + `BagSubTabAnnouncer`，见计划 §四.5·5.2），
                // 这里那一趟 33ms 阻塞投递**整支删掉**。原来"原挂 SceneMonitor.OnTick 实测切页后
                // 约 1s 才报"的问题由订阅直接解决（当拍）。
            }
            catch (Exception ex)
            {
                A11yLog.Warning($"[XInputPoller] 轮询异常: {ex.Message}");
            }
    }

    [DllImport("xinput1_4.dll")]
    static extern int XInputGetState(int dwUserIndex, out XINPUT_STATE pState);

    // ⚠️ 这是 XInputGetState 的原生结构（XINPUT_GAMEPAD = 12 字节，XINPUT_STATE = 16 字节），
    // 字段一个都不能删：mod 只读两根扳机（bLeftTrigger/bRightTrigger，见上面的组合静默判定）
    // 与 wButtons（<see cref="PAD_PARTNER_BITS"/>，2026-11-05 起读：R3 只能从这儿拿），
    // 但少一个字段后面所有字段的偏移就全错，而原生那边照旧写满 16 字节（托管结构装不下 = 越界写）。
    // 摇杆四项与 dwPacketNumber 因此保留——2026-10-08 清理时看着"没人读"，但那不是冗余。
    // （2026-10-11 补记：那 12 个 BTN_* 位掩码常量已删，改由"另一半"那个常量一条管住；
    //   2026-11-05：wButtons 重新被读，但只是一位一位地跟 <see cref="PAD_PARTNER_BITS"/> 相与。）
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
}
