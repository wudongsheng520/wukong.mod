using System.Collections.Generic;
using System.Reflection;
using b1.Protobuf.DataAPI;
using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.BM.UI;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 怪物/Boss 名字解析：
/// 1) CardDesc（影神图卡片表）的 CardIndexId 映射（全怪含小怪，进游戏时加载）；
/// 2) B2D 图鉴表查询（运行时可能为空）；
/// 3) 单位战斗信息扩展表（BGW_GameDB.GetUnitBattleInfoExtendDesc(GetFinalBattleInfoExtendID(单位)).UnitName，
///    2026-09-20 加）——2.0 新内容（神之猎场/试炼）单位没有影神图卡，名字在这张表里；
/// 4) 手工 resId 兜底表 _resIdFallback；
/// 5) 兜底「妖王／头目／小妖」——按血条等级取游戏自己的词（<see cref="UnnamedWord"/>，
///    2026-10-08 用户要求：扫怪**不再念**「怪物/Boss」这种没有任何信息的兜底词）。
/// Boss 判定不在此处：统一走 BUC_UnitBarInfoData.BarType（EnvironmentScanner/RouteFollower/StoryData 同源，
/// 2026-08-09 移除血条池备用通道——GetEnemies 无消费方，且事件订阅可能不触发）。
/// </summary>
public static class EnemyTracker
{
    static bool _cardLoaded;

    // 图鉴名字缓存（影神图打开时抓取）
    static readonly Dictionary<int, string> _b2dCache = new();

    // 单位 ResID → 名字（从 CardDesc 的 CardIndexId 映射建立，全怪含小怪）
    static readonly Dictionary<int, string> _resIdToName = new();

    /// <summary>手工兜底名字表（2026-09-20）：影神图查不到的 Boss 单位。
    /// 起因（用户实测）：隐·梅山决战区（map 62，x≈80 万那套坐标）下键扫描/击败播报只会念
    /// 「Boss」「头目」——日志 `名字解析失败(Boss/精英): resId=1999`。原因：① 影神图 CardDesc 里
    /// 这几个单位没有挂到自己 ResID 的卡（「二郎显圣真君」那张卡的 index 绑在 b01 杨戬的 8000 上）；
    /// ② areas.json 里隐梅山一个登记点都没有，坐标兜底也兜不住 → 三级名字全空。
    /// 名字来源：官方关卡表 GMMapStaticDataLocal.json 的 ResId↔CategoryName + 游戏本地化字符串。
    /// 注意四条天王都写「四大天王」：游戏字符串里只存在「四大天王」（还有任务阶段
    /// 「四大天王开始/战胜四大天王」），**持国/增长/广目/多闻的单体名在游戏里根本不存在**
    /// （资产名 TAMER_hgs_chiguo/zengzhang/duowen/guangmu 只是英文资源名）——四个单位游戏自己就统一叫
    /// 「四大天王」，靠扫描报的距离区分。resId 全局唯一性已核：1990~1993/1996/1999/8001
    /// 全图只出现在 map 62；8002 被虎和鹰共用（名字定不了）故不收；8000 杨戬影神图能查到，不必收。
    /// 2026-09-20 二次补充（石中境 map 61，玩家打最终 boss 时又念 Boss）：7001「大圣残躯」/ 7401「石猿」
    /// —— 该图实体只有这两个；名字依据：`End_A02/BossRush/EndA02_BR_yuan.umap`＋`BR_lzshiyuan.umap`
    /// （yuan=石猿）、游戏中文字符串里「石猿」「大圣残躯」正好并列在**复战/连战可选对手名单**里
    /// （同段还有二郎神/寅虎/石敢当/毒敌大王…）、GM 调试表里 jsds 的开发名叫「僵尸大圣」。
    /// 只作**最后兜底**：游戏自己的卡片/图鉴/B2D 数据优先。</summary>
    static readonly Dictionary<int, string> _resIdFallback = new()
    {
        { 1990, "四大天王" },      // TAMER_hgs_zengzhang
        { 1991, "四大天王" },      // TAMER_hgs_duowen
        { 1992, "四大天王" },      // TAMER_hgs_chiguo
        { 1993, "四大天王" },      // TAMER_hgs_guangmu
        { 1996, "天兵" },          // TAMER_mgd_tianbing_04（决战区 40 个）
        { 1999, "二郎显圣真君" },   // TAMER_mgd_erlangshen_01（决战区二郎神；想听口语名「二郎神」改这里）
        { 8001, "哮天犬" },        // Tamer_mgd_xiaotian
        { 7001, "大圣残躯" },      // TAMER_mgd_jsds（石中境 map 61；开发名「僵尸大圣」，有 _P_2/_Sp 阶段变体）
        { 7401, "石猿" },          // TAMER_mgd_yuan（石中境 map 61；连战关卡 EndA02_BR_yuan / BR_lzshiyuan）
        // ── 2026-09-20 三次补充：复战/连战名单「补全」（用户要求） ──────────────────────────
        // 做法：`PakNav --dump "PBTable/Runtime/CardDesc"` 掏出影神图卡表（203 张卡 → 181 个 resId），
        // 再和官方表里所有 BRT(复战/连战触发点)+TAMER*BOSSRush 的 119 条对差集 → 下面这些就是
        // **没有影神图卡、复战/连战里必然念「Boss」**的。中文名依据 = GM 表 CategoryName 拼音
        // + 游戏复战名单/本地化词条（如 Xinggongxian→兴烘掀、Xiangongxing→掀烘兴、Huang Mei 03→黄眉）。
        // 未收（名字定不下来，宁可不写也别写错）：1008(Baiyi)、2017(Huanwuzhe)、3011(Fsys)、4407(Tudigong 01a)。
        { 1989, "二郎神" },        // BRT_mgd_erlangshen_duel（连战·二郎神；决战区那只 1999 记作二郎显圣真君）
        { 1024, "幽魂" },          // BRT_hfs_01_youhun
        { 2019, "黄袍员外" },      // TAMER_hfm_huangpaozhu（黄袍猪）
        { 3800, "黄眉" },          // TAMER_LYS_HuangMei_03
        { 4001, "急如火" },        // TAMER_hys_jiruhuo
        { 4005, "云里雾" },        // TAMER_hys_yunliwu
        { 4006, "雾里云" },        // TAMER_hys_wuliyun
        { 4019, "快如风" },        // TAMER_hys_kuairufeng_01
        { 4311, "靡道人" },        // TAMER_psd_daoshi_04
        { 4402, "兴烘掀" },        // TAMER_hys_xinggongxian
        { 4403, "掀烘兴" },        // TAMER_hys_xiangongxing
        { 5003, "猪八戒" },        // TAMER_PSD_ZhuBaJie_01B
        { 5005, "百眼魔君" },      // TAMER_PSD_BaiYanMoJun_01
        { 5100, "猪八戒" },        // TAMER_psd_zhubajie_02a（二阶段，游戏里血条仍叫猪八戒）
        // ── 2026-09-20 四次补充：2.0「神之猎场(SZLC)」猎物（游戏数据里连名字字段都是空的） ──────────
        // 依据：官方表 FUStUnitDeadDesc.data 里 418001~418501 的死亡配置资产路径逐个指出身份——
        //   Online/SZLC/SZLC_chicken_M（鸡）、SZLC_rhinoceros_M（犀牛）、SZLC_Crane（鹤）、
        //   SZLC_rabbit（兔子）、SZLC_deer_M（鹿）、SZLC_tortoise（龟）；
        //   这六个在 FUStUnitBattleInfoExtendDesc-SZ 里的 UnitName 字段是**空**的（同表里别的 SZ 单位
        //   有名字，如 413501 试炼甲虫总兵 / 413701 游魂 / 412101 大石敢当）→ 游戏自己也没给它们起中文名，
        //   只能按资产名念。实锤：用户 2026-09-20 20:27 在牯护院一带下键扫怪，扫到的兔子（resId=4183，
        //   攻击技能号 418355）被念成「怪物」。
        { 4180, "鸡" },            // SZLC_chicken_M
        { 4181, "犀牛" },          // SZLC_rhinoceros_M
        { 4182, "鹤" },            // SZLC_Crane
        { 4183, "兔子" },          // SZLC_rabbit
        { 4184, "鹿" },            // SZLC_deer_M
        { 4185, "乌龟" },          // SZLC_tortoise
        // ── 2026-09-21 补充：同族的 2.0 环境生物「青蛙」 ────────────────────────────────
        // 依据（用户 2026-09-21 14:48 第一章苍狼林下键扫怪实测）：日志
        //   `怪物@45m(100%)(res=4718 UNIT_szlc_Bullfrog_02_C)`
        //   ——名字四级全空（影神图卡表无、B2D 无、战斗信息扩展表无/空、手工表无），只念「怪物」；
        //   同轮还有 5 只这种单位被坐标兜底借成了「广智」「赤髯龙」（见 EnvironmentScanner 2026-09-21 注释）。
        // 身份依据：pak 文件清单里同族资产是
        //   `00Main/Animation/Online/SZLC/SZLC_Frog/AmericanBullfrog/...`（AmericanBullfrog = 牛蛙）。
        // **念什么由用户 2026-09-21 定**：起先按资产名念「牛蛙」，用户实机听到后确认链路没错，并要求
        // 改用游戏自己的词——zh locres 全文计数：**「青蛙」28 次、「牛蛙」0 次**（游戏压根没说过"牛蛙"），
        // 于是改成「青蛙」。与 4180~4185 六只猎物同源（SZLC 补充表 UnitName 为空、zh locres 没有对应
        // 词条、影神图无卡），只能按资产名+游戏用词念。**同批还有 UNIT_szlc_Wa_01 / hema_01 /
        // xishuai_01 / tanglang_01 / WildBoar / Hedgehog / Scorpion / mouse 等**：中文名定不下来或
        // 游戏文本里没有对应词的（鼠奴守 0 次、鹰嘴鹭 0 次）一律不写，宁可不写、让它走等级兜底词，
        // 也不写错名。以后遇到就按日志里的 `(res=xxxx 类名)` 逐条补。
        { 4718, "青蛙" },          // UNIT_szlc_Bullfrog_02_C（SZLC_Frog/AmericanBullfrog）
        // ── 2026-09-20 五次补充：官方「单位战斗信息扩展（SZ 补充表）」里有名字、影神图卡表里没有的条目 ──
        // 来源：`PakNav --dump "PBTable/NoneRuntime/FUStUnitBattleInfoExtendDesc-SZ"` → 逐条把
        // ID（resId*100+序号）折算成 resId 后，和 CardDesc 的 164 条映射对差集，下面这些是**卡表里没有**的。
        // 这批是 2.0 新内容（神之猎场试炼 / 连战变体）单位，正常应该由上面第 4 条运行时那条链念出来
        // （BGW_GameDB.GetUnitBattleInfoExtendDesc → UnitName），这里只是保险：万一运行时不合并 SZ 补充表，
        // 也不至于再念「怪物」。用户实测踩过：4020（皓斧力士，03:53）与 4121（大石敢当，03:16，63 次起手）
        // 当时全念「怪物」。名字照抄官方表 Name 字段，不改写。
        { 1125, "青牛精" },        // 112501
        { 4020, "皓斧力士" },      // 402001（HYS_NiuMo）
        { 4119, "守山大妖" },      // 411901
        { 4121, "大石敢当" },      // 412101
        { 4123, "青冉冉" },        // 412301
        { 4125, "大树精" },        // 412501
        { 4129, "孢子石精" },      // 412901
        { 4130, "锁链甲" },        // 413001
        { 4131, "锁链乙" },        // 413101
        { 4135, "试炼甲虫总兵" },  // 413501
        { 4136, "试炼僧面" },      // 413601
        { 4137, "游魂" },          // 413701
        { 4138, "沙大郎" },        // 413801
        { 4139, "黑风大王" },      // 413901
        { 4140, "虎先锋" },        // 414001
        { 4141, "白衣秀士" },      // 414101
        { 4146, "青牛精" },        // 414601
        { 4156, "广智" },          // 415601
        { 4164, "破败百眼魔君" },  // 416401
        { 4169, "魔化百眼魔君" },  // 416901
        { 4172, "两界山蜘蛛" },    // 417201
        { 4711, "凤翅将军" },      // 471101
        // ── 2026-09-24 补充：第三章无量蝠的「小号版」（用户实机下键扫到只念「怪物」，名字由用户定） ──────
        // 实锤日志（2026-09-24 06:24，苦海-苦海北岸）：`怪物@29m(100%)(res=3402 Unit_LYS_Mo3_Small_C)`，
        //   同轮还有 `[EnemyTracker] 资产名认不出（念「怪物」）: Unit_LYS_Mo3_Small_C`；随后传送到
        //   (41110,-251482,-30043)，与官方 GM 表里 `TAMER_Lys_Mo3_Small @ (41109.9,-251482,-29994)`
        //   是同一只。影响面：下键扫怪 / 出招预警 / 锁定与传送的目标名都会跟着念。
        // 身份依据：类名与死亡配置资产都落在 `Characters/Enemy/LYS/LYS_Mo3/SmallVersion/`——和 resId 3021
        //   （影神图卡名「无量蝠」，名字正常，苦海那只 boss）**同一目录的 Small 版**；官方 GM 表里全游戏
        //   只有这一族带 Small：13 个投放点，9 个苦海-苦海北岸、2 个极乐谷-长生大道、1 个罪业塔林、
        //   1 个瓜田，全在 map 30（第三章）。
        // 名字四级全空的证据：影神图卡表无 3402；B2D 无；扩展表 340201 的 UnitName 是**本地化 key**
        //   `UnitBattleInfoExtendDesc.340201.UnitName`，而这条 key 在 zh(2.7MB) / en(3.1MB) / zh-Hans-CN
        //   三份 locres 里零命中（同表的 340101 亢金星君查得到，说明查法没错）→ 游戏自己没给它中文名。
        // **念什么由用户 2026-09-24 定**：「蝙蝠妖」。不沿用同族的「无量蝠」，是为了和那只 boss 区分开。
        //   以后想改口语名只动这一行。
        { 3402, "蝙蝠妖" },        // TAMER_Lys_Mo3_Small（Unit_LYS_Mo3_Small_C；LYS_Mo3/SmallVersion）
        // ── 2026-09-24 补充：翠笠武师的「火轮」形态（用户实机下键扫到只念「怪物」，名字由用户定） ──────
        // 实锤日志（2026-09-24 20:16~20:18，第三章瓜田那场翠笠武师战）：
        //   `[EnemyTracker] 资产名认不出（念「怪物」）: Unit_HFM_LunZi_C`，
        //   随后每次下键都是 `怪物@22m(100%)(res=2010 Unit_HFM_LunZi_C)`，与体外的 `翠笠武师@16m(95%)`
        //   同时在场；它一会儿在、一会儿没了、距离来回跳（12/18/22/29/36m）。
        // 身份依据：① resId 2017（翠笠武师本体）的死亡表现配置在
        //   `/Game/00MainHZ/Characters/Enemy/HFM/HFM_HuanWuZhe_01a/`，而该目录里那套网格就叫
        //   `SK_HFM_LunZi_01a`——瓜田结局关卡 `LYS_seq_Leiyinguatian_yangxian` 把它摆在
        //   `LSP_lys_yangxian_real_C`（斗笠和尚本人）同一个坐标 (-155185,-272535,-45690)；
        //   这场战斗的投放点是 `TAMER_HFM_HuanWuZhe_01a_C_1 @(-151691,-270028,-45507)`
        //   （= game-coords.json 里 t:boss 的「翠笠武师」坐标）。②攻略原话印证这个形态：
        //   「此时他会变成火轮漫场跑，如果分身消失轮子会攻击我们」（360game《翠笠武师打法攻略》）。
        // 名字四级全空的证据：影神图卡表无 2010；B2D 无；扩展表 201001 的 UnitName 是**本地化 key**
        //   `UnitBattleInfoExtendDesc.201001.UnitName`，在 zh/en/zh-Hans-CN 三份 locres 里零命中
        //   （同表 201701 查得到「翠笠武师」，说明查法没错）→ 游戏自己没给它中文名。
        // **念什么由用户 2026-09-24 定**：「火轮」。影响面：下键扫怪 / 出招预警 / 锁定与传送的目标名；
        //   按「翠笠武师」本体去认人会漏掉这个形态，所以单列一行。以后想改口语名只动这一行。
        { 2010, "火轮" },          // TAMER_HFM_HuanWuZhe_01a（Unit_HFM_LunZi_C；HFM_HuanWuZhe_01a 的火轮形态）
        // ── 2026-09-29 补充：火焰山环道那个「滚来滚去的大铁球」（用户实机下键扫到只念「怪物」） ────────
        // 实锤日志（2026-09-29 07:42:08，火光地-火燎三关 → 陨砖坑 的环道上，用户正试着不开无敌走过去）：
        //   `[EnemyTracker] 资产名认不出（念「怪物」）: Unit_HYS_BallForRound_C`，
        //   同一轮下键扫描是 `怪物@20m(100%)(res=4499 Unit_HYS_BallForRound_C)`。
        // 身份依据：官方 actor 摆位表 GMMapStaticDataLocal（map 50 火光地）里那条
        //   `Unit_HYS_BallForRound_C_2` → CategoryName「TAMER Hys Ballforround」、ResId **4499**、
        //   ExtendId 449901、ActorLoction (33937.4,39695.6,36764.4)；pak 侧同族资产是
        //   `Design/AI/BTs/HYS/HYS_Ball_01/BT_HYS_Ball_01`，动画 `AS_HYS_Ball_01_Start/_Atk_01/_Atk_02`。
        // 名字四级全空的证据：影神图卡表无 4499、B2D 无、战斗信息扩展表 449901 也没有中文名
        //   → 游戏自己没给它起名（与 3402 蝙蝠妖 / 2010 火轮 同款情形）。
        // **念什么按游戏自己的词**（规矩同 4718 青蛙）：zh locres 全文计数「大铁球」2 次
        //   （「只是这大铁球滚来滚去」「还是前头的大铁球好使」）、含「铁球」的串共 3 条 —— 取「大铁球」。
        // 2026-09-29 用户要求补这个名字。影响面：下键扫怪（Ctrl+Q 含环境单位时）/ 受击播报 /
        //   锁定与传送的目标名都会跟着念。以后想改口语名只动这一行。
        { 4499, "大铁球" },        // TAMER Hys Ballforround（Unit_HYS_BallForRound_C；HYS_Ball_01）
        // ── 2026-10-08 补充：复战/连战与日常扫怪里「五级名字源全空」的 boss 级单位 ────────────────
        // 起因（用户要求）：「把名字补全，我不希望扫到怪物和boss」。做法：拿游戏自己的三张表反查身份——
        //   ① 死亡表现表 `FUStUnitDeadDesc` 的 DeathDispConfigPath（单位自己的资产路径）；
        //   ② 受击配置表 `FUStUnitBeAttackedInfoDesc` 的 UnitBeAttackedConfigPath；
        //   ③ 官方 GM 摆位表的 CategoryName；中文名一律取 **zh locres 里真有的词**（逐字查过）。
        // 纪律不变：**认不出身份的一律不写**（宁可念等级兜底词「妖王/头目/小妖」，也不编名字）。
        // 这几条的 resId 依据、以及「查不出来」的那批，见 docs/LESSONS-新内容单位名字.md 第八节。
        { 7402, "石卵" },          // 死亡配置 = Enemy/MGD/MGD_ftxd/UDDC_mgd_yuan_egg（石猿的蛋）；locres「石卵」7 次
        { 4441, "阴阳鱼" },        // 死亡+受击配置都在 Enemy/HYS/HYS_TuDi_01（火焰山土地公）；locres「阴阳鱼」3 次
        { 4442, "阴阳鱼" },        // 同上（土地公那一对阴阳鱼，30 万血；2026-09-20 曾被坐标兜底借成「火焰山土地」）
        { 7002, "大圣残躯" },      // 受击配置 = Enemy/MGD/MGD_JSDS（＝7001 大圣残躯同族），阶段体照念本体名
        // 2026-10-15 核对（两份官方摆位表全表反查，`ResId` 全局唯一性已确认）：1000 / 4191 / 1402
        //   三个 ID 在 GMMapStaticData.json 与 GMMapStaticDataLocal.json 里**只挂在 Tamer Gycy Emptyunit
        //   这一个 tamer 上**（1000 三处：黑风山 map10 / 小西天 map30 / 盘丝岭 map40；4191 四处、1402 一处：
        //   都是花果山 map98 的同一个占位单位，两张表编号不一致）——没有任何真怪在用这三个号。
        { 1000, "空单位" },        // GM 表 CategoryName = Gycy Emptyunit（占位空单位，游戏没给它名字）
        { 4191, "空单位" },        // 同上：Tamer_gycy_emptyunit（实机日志 2026-10-08 07:04 `Unit_emptyunit_C`）
        { 1402, "空单位" },        // **同一单位的别名ID**：GMMapStaticDataLocal 把 map98 那个记作 1402/140201
        { 3500, "弥勒" },          // GM 表 CategoryName = Lys Mile；locres「弥勒」12 次
        { 3999, "土地公" },        // GM 表 CategoryName = Lys Tudi；locres「土地公」15 次
    };

    /// <summary>2.0「神之猎场(SZLC)」环境生物（2026-09-20 用户实测，2026-09-21 补青蛙）：有血条数据组件、
    /// 下键能扫到，但游戏里**打不了也打不着**（用户实机确认：它们不会打人），只是丰富环境的生物——
    /// 可一靠近就会把 mod 推进战斗闸门（左/上/右 静默、导航暂停），跑图时很烦。
    /// 判据：单位ID（精确零误伤）为主 —— 4180~4185 六只猎场猎物（资产名 SZLC_chicken / rhinoceros / Crane /
    /// rabbit / deer / tortoise）+ 4718 青蛙（UNIT_szlc_Bullfrog_02_C）；拿不到 ID 的同批野生动物
    /// （老鼠，2026-09-23 补）走 <see cref="IsAmbientPreyByName"/> 那条资产名词表判据。
    /// **注意**：这批单位游戏都给挂了"敌对"阵营旗（BGUIsEnemyTeam 为 true），所以"非敌对阵营"那条
    /// 通用判据对它们没用，只能靠这张ID表——青蛙当初漏在表外，就是因此在蛇径被当成敌人
    /// （靠近进战斗 + 下键念出来，2026-09-21 实机）。
    ///
    /// **2026-09-29 加入第二类「机关单位」——火焰山环道的大铁球（4499）**：它跟上面这批猎物正好相反，
    /// **会打人、滚到身上基本就是死**，绝不是"环境装饰"。放进这张表只为两件事：
    ///   ① 不让它把 mod 推进战斗闸门——它沿着环道来回滚，人只要在道上就一直在 30 米交战圈里，
    ///      闸门一进（左/上/右 静默 + 导航暂停），用户 2026-09-29 实机就卡在"没法用导航冲过去"；
    ///   ② 下键扫怪默认不列它（想把环境/机关单位也列出来，按 Ctrl+Q）。
    /// **不受影响的部分**：名字照旧念「大铁球」（见上面的手工表）、受击照旧配对、该挨的打照挨
    ///   （豁免的只是"这算不算一场战斗"，不是"它打不着你"）。
    /// **2026-10-15 加入第三类「占位空单位」——第六章花果山打螳螂那关（猪八戒肚子里）与水帘洞后山
    ///   反复扫到的那个「空单位」（1000 / 4191 / 1402）**：用户 2026-10-15 实机反馈后排查确认，
    ///   它是游戏自己的占位单位（GUID `UGuid.PSD.EmptyUnit`，tamer `Tamer_gycy_emptyunit` 生成
    ///   `Unit_emptyunit`），**不会主动打人、也不是给玩家打的怪**：全 pak 里跟它有关的资产只有
    ///   `Design/Units/GYCY/Tamer_gycy_emptyunit.*` 与 `.../Unit_emptyunit.*` 两个蓝图（没有网格/动画/
    ///   音效/AI 行为树），unit 蓝图导出属性全为空壳（无 mesh、无 AIController、无 BT），游戏的动画表里
    ///   没有它、死亡表现表 `FUStUnitDeadDesc` 没有它、我们的出招数据里也没有它。
    ///   它却带着战斗信息扩展表条目（419101：`CoreElite` + `EliteBar`、名字字段为空）→ 会被
    ///   <see cref="WorldEntityScanner.GetEnemyActors"/> 的"血条口径"收进敌人列表，于是下键扫怪、
    ///   CombatGate、AttackAlertMonitor 全把它当真怪对待（"它这颗血条真被游戏点亮了"这一环是
    ///   **用户反馈 + 数据推断**，没拿到玩家侧 `WkAccess.log`；判"它不会打人"靠的是没有任何攻击/动画/
    ///   死亡配置）。放进这张表只为两件事（同 4499 大铁球）：
    ///   ① 下键扫怪默认不列它（要含它按 Ctrl+Q）；② 不让它把 mod 推进战斗闸门。
    ///   **不受影响的部分**：名字照旧念「空单位」（见上面的手工表）、受击照旧配对。
    ///   排查证据（关卡引用、坐标、pak 清单、编号反查）见 docs/LESSONS-新内容单位名字.md 第十节。
    /// 用途：① CombatGate 判"算不算战斗"；② 下键怪物扫描判"扫不扫"（Ctrl+Q 开关）；
    ///   ③ AttackAlertMonitor 不给它排起手预警铃（它本来也没有官方预警动画）；
    ///   ④ CombatTracker 不把它当"本场该念的那只"（2026-10-15 补：占位空单位也是 `EliteBar`，
    ///   跟螳螂「碧臂螂」同档，同档比距离 → 它离得近就会把战斗中每 3 秒一次的播报抢走）。</summary>
    public static bool IsAmbientPrey(int resId) => resId switch
    {
        4180 or 4181 or 4182 or 4183 or 4184 or 4185 => true,
        4718 => true,   // 青蛙 UNIT_szlc_Bullfrog_02_C（用户 2026-09-21 实机确认不会打人）
        4499 => true,   // 大铁球 Unit_HYS_BallForRound_C（2026-09-29；会打人，但属"机关"——只为不触发战斗闸门）
        1000 or 4191 or 1402 => true,   // 占位空单位 Tamer_gycy_emptyunit（2026-10-15；三个号只挂这一个 tamer）
        _ => false,
    };

    /// <summary>「占位空单位」专项判据（2026-10-15）：`Tamer_gycy_emptyunit`（GUID `UGuid.PSD.EmptyUnit`）
    /// 的三个编号 1000 / 4191 / 1402——两份官方摆位表全表反查过，这三个号**只挂这一个 tamer**。
    /// 只用于把日志里的豁免原因说准（"占位空单位"而不是笼统的"猎场猎物"）；
    /// "算不算环境单位"仍统一走 <see cref="IsAmbientPrey"/>（含本判据那三个号）。</summary>
    public static bool IsPlaceholderUnit(int resId) => resId is 1000 or 4191 or 1402;

    /// <summary>环境生物「资产词表」——**第二判据**（2026-09-23 补老鼠）：
    /// resId 不在上表、又拿不到 resId 的同批 2.0 猎场野生动物，靠资产名里的整词认。
    /// 为什么老鼠只能走这条：`UNIT_szlc_mouse_01_C` 在官方死亡表 `FUStUnitDeadDesc` 里**没有资产路径**
    /// （unit-names-dump.txt 的 B 段全量查过，4180~4185/4718 都有、mouse 没有），
    /// 所以掏不出 resId；而游戏给这批猎物都挂了"敌对"旗，`BGUIsEnemyTeam` 也认不出它们。
    /// **纪律：只收用户实机确认过"不会打人"的词**，宁可多扫，不可把真怪滤掉。
    /// 词按整词匹配类名（`UNIT_szlc_mouse_01_C` → mouse），不做模糊猜词。</summary>
    static readonly HashSet<string> _ambientAssetWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "mouse",   // UNIT_szlc_mouse_01_C（2026-09-23 用户实机确认：跟鸡/兔子/青蛙同批，是环境怪，不会打人）
        // 2026-10-15：占位空单位（`Unit_emptyunit_C` / `Tamer_gycy_emptyunit_C`）再加一道按类名的兜底——
        // 它的 resId 在两个版本的游戏数据里编号不一致（4191 / 1402），万一运行时读到别的号或读不到号，
        // 上面那张 ID 表就漏；类名里的 `emptyunit` 是游戏自己的资产名，整词匹配不会误伤（全 pak 只有
        // 这两个 emptyunit 蓝图，见 filelist 里 Design/Units/GYCY/ 那两条）。
        "emptyunit",
    };

    static readonly HashSet<string> _ambientNameLogged = new(StringComparer.Ordinal);

    /// <summary>环境生物判定（第二判据：按资产名里的词认）。命中时记一行日志把类名 + resId 落下来，
    /// 以后拿到 resId 就能把它挪进上面的 ID 表（那时这条兜底可以删）。</summary>
    public static bool IsAmbientPreyByName(AActor? actor)
    {
        try
        {
            if (actor == null) return false;
            string cls = WkUtils.GetClassName(actor);
            if (string.IsNullOrEmpty(cls)) return false;

            bool hit = false;
            foreach (var word in cls.Split('_', ' ', '/', '\\', '.'))
                if (word.Length > 0 && _ambientAssetWords.Contains(word)) { hit = true; break; }
            if (!hit) return false;

            lock (_ambientNameLogged)
            {
                if (_ambientNameLogged.Add(cls))
                {
                    int resId = (actor as BGUCharacterCS)?.GetResID() ?? 0;
                    A11yLog.Info($"[EnemyTracker] 环境生物（按资产名认）: {cls} resId={resId} " +
                                 $"→ 归环境生物：Ctrl+Q 关着不扫、不算战斗");
                }
            }
            return true;
        }
        catch { return false; }
    }

    // ── 资产名 → 中文（名字链最后一级，2026-09-21）───────────────────────────────
    /// <summary>物种词表：认 actor 类名 / 资产路径里的**整段单词**（`UNIT_szlc_Bullfrog_02_C` → Bullfrog → 牛蛙；
    /// `.../SZLC_rabbit/UDDC_szlc_rabbit` → rabbit → 兔子），不做模糊猜词。
    /// 用途：游戏自己的名字表里**压根没有**这只单位时（2.0 环境生物那批：SZ 补充表 UnitName 为空、
    /// zh locres 没词条、影神图没卡、手工表也没有）至少念出"是什么东西"，而不是没信息量的等级词。
    /// 纪律：每个词都要有出处（注释里写明资产路径或实机日志）；**中文定不下来的一律不收**——
    /// 宁可念等级兜底词「妖王/头目/小妖」也不写错名（docs/LESSONS-新内容单位名字.md）。</summary>
    static readonly Dictionary<string, string> _assetWords = new(StringComparer.OrdinalIgnoreCase)
    {
        // 2.0「神之猎场(SZLC)」野生动物：六只猎物的中文名本来也是按资产名念的
        { "Bullfrog",   "青蛙" },   // SZLC_Frog/AmericanBullfrog（实机类名 UNIT_szlc_Bullfrog_02_C；用户定名「青蛙」）
        { "chicken",    "鸡" },     // SZLC_chicken_M
        { "rabbit",     "兔子" },   // SZLC_rabbit
        { "deer",       "鹿" },     // SZLC_deer_M
        { "rhinoceros", "犀牛" },   // SZLC_rhinoceros_M
        { "tortoise",   "乌龟" },   // SZLC_tortoise
        { "turtle",     "乌龟" },   // SZLC_turtle（另一种拼法的龟）
        { "Crane",      "鹤" },     // SZLC_Crane
        { "Hedgehog",   "刺猬" },   // UNIT_szlc_Hedgehog_01（pak 资产清单）
        { "Scorpion",   "蝎子" },   // UNIT_szlc_Scorpion_01
        { "WildBoar",   "野猪" },   // AM_SZLC_WildBoar_01_Attack_*（attack-skeletons 表）
        { "mouse",      "老鼠" },   // UNIT_szlc_mouse_01
        { "XiShuai",    "蟋蟀" },   // 实机类名 Unit_SZLC_XiShuai_01_C；游戏叫它「蟋蟀击杀点」
        // ── 2026-09-21 二次补充：拿"单位清单"（unit-names-dump.txt，581 行 / 422 个 resId）对出来的
        //    2.0 单位。每个词都先确认**游戏自己的中文文本里真的用这个词**（zh locres 全文计数，见行尾），
        //    再收；游戏文本里没有的词（鼠奴守 0 次、鹰嘴鹭 0 次、牛蛙 0 次）一律不收。
        { "tanglang01", "螳螂" },   // UNIT_szlc_tanglang01（游戏文本「螳螂」3 次）
        { "hema",       "蛤蟆" },   // UNIT_szlc_hema_01/02（「蛤蟆」2 次；「河马」0 次 → 不是河马）
        { "zizhuer",    "蜘蛛" },   // UNIT_szlc_zizhuer_01（「蜘蛛」20 次；「蜘蛛儿」0 次 → 用「蜘蛛」）
        { "shujing",    "鼠精" },   // UNIT_szlc_shujing_01~03（「鼠精」4 次）
        { "shijing",    "石精" },   // UNIT_szlc_shijing_01a（「石精」44 次）
        { "XunShanGui", "巡山鬼" },  // HFM_XunShanGui_01a（「巡山鬼」4 次）
        { "GanShi",     "干尸" },   // HFM_GanShi_01A（「干尸」1 次）
        { "XueHou",     "雪猴" },   // LYS_XueHou_P（「雪猴」1 次）
        { "Wanglingguan", "王灵官" }, // TAMER_szlc_wanglingguan_01（「王灵官」13 次；resId 4712 本身有官方名）
        { "LingXuZi",   "灵虚子" },  // GYCY_LingXuZi_01（「灵虚子」15 次；resId 1007 在扩展表里没名字）
        { "YouHun",     "幽魂" },   // GYCY_YouHun（「幽魂」1 次；resId 1039 在扩展表里没名字）
        { "baiyanmojun", "百眼魔君" }, // UNIT_szlc_baiyanmojun_01（「百眼魔君」10 次）
        { "daoshi",     "道士" },   // UNIT_szlc_daoshi_01/03/04（「道士」113 次；具体是哪位道人认不出时才用这个通用词）
        // ── 2026-09-21 三次补充：拿"判决段"（unit-names-dump.txt 的 D 段）剩下的 41 个**有资产路径**
        //    却仍念「怪物」的单位，按资产物种词逐个核（游戏文本计数见行尾）。剩下 101 个连资产路径
        //    都没有（游戏数据里没有死亡配置，基本是内部/未启用单位），认不出物种 → 走等级兜底词
        //    （2026-10-08 起：妖王/头目/小妖，不再念「怪物」）。
        { "Lang",       "狼" },     // GYCY_Lang_01A/03/04/05/06/08（「狼」165 次；第一章那群狼的未收录变体）
        { "Xiong",      "熊" },     // GYCY_Xiong_02（「熊」46 次）
        { "Seng",       "僧" },     // GYCY_Seng_01/03（「僧」137 次）
        { "TianJiang",  "天将" },   // HGS_TianJiang_01（「天将」22 次）
        { "ShiBing",    "士兵" },   // FTT_ShiBing_01（「士兵」2 次）
        { "SengMian",   "僧面" },   // LYS_SengMian（「僧面」1 次；试炼僧面同族）
        { "lingzhijing", "灵芝精" }, // PDS_lingzhijing_01a（「灵芝精」3 次）
        { "xiezijing",  "蝎子精" }, // PSD_xiezijing_01（「蝎子精」3 次）
        { "chongluan",  "虫卵" },   // PSD_chongluan_01（「虫卵」5 次）
        { "princexiaozhang", "小张太子" }, // LYS_princexiaozhang（「小张太子」6 次）
        // ── 2026-10-08 四次补充：复战/连战里「没名字的 boss 级单位」按资产物种词补 ────────────────
        // 这四条都是**按类名整词命中**（不是 resId），所以同族的所有变体一起有名字——比一条条写 resId 更耐新内容。
        // 中文名照样取游戏自己的词（zh locres 计数见行尾；查法：UTF-16LE 双对齐逐字搜，见 LESSONS 第八节）。
        { "hawk",   "鹰" },   // Unit_mgd_hawk_01_C（隐梅山·二郎神那场的鹰；实机日志 2026-10-08 07:23 「怪物」）
                              //   ——「鹰」11 次
        { "tiger",  "虎" },   // Tamer Mgd Tiger（与上面的鹰**共用一个 resId 8002**，只能靠类名分开念）；
                              //   「虎」477 次。5 个字母 < 6，只走整词匹配，不会误命中别的词
        { "wolf",   "狼" },   // HYS_wolf_test（4099，火焰山的测试狼）；「狼」178 次
        { "fox",    "狐狸" }, // HYS_fox_01（4024）；「狐狸」11 次
        // 以下是**故意不收**的（要么中文定不下来，要么游戏文本里没这个词）：
        //   HFM_ShuNuShou（鼠奴守 0 次，也可能是"鼠弩手"）、HFM_RouBianFu（蝙蝠 0 次）、
        //   LYS_yaoseng（「妖僧」在 locres 里只出现在「变身化作妖僧」这种变身词条里，不是怪的名字）、
        //   LYS_KJL_Patrol（缩写 KJL，不猜）、LYS_RuYiLong（如意龙 0 次）、HYS_YuMian（玉面只出现在
        //   「玉面公主/玉面狸精」的人物词条里，跟 4021 这只对不上）、
        //   HYS_JJShou（4004，金睛兽有词但它和 4110 璧水金睛兽是不是同一只没证据）、
        //   PSD_YouYan（幽眼 0 次）、GYCY_YanJianXi（6006，只有资产名）、HFM_ShiTongLing（石统领/童铃 0 次）、
        //   HFM_ShanZhen 与 HYS_Shanzhen（山魈 0 次、山神 37 次但 ShanZhen 对不上）。
        //   —— 这些一律走等级兜底词（妖王/头目/小妖），**不编名字**。
        // ── 2026-10-11 五次补充：石敢当那只"没名字的同族" ─────────────────────────────────
        // 实机日志 12:24:32 `妖王@10m(100%)(res=202202 Unit_HFM_shigandang_tttb_C)`（用户放完六颗佛头眼珠、
        // 石敢当被召唤出来之后下键扫怪）。影神图里那只石敢当是 **resId 2205**（卡名就叫「石敢当」），
        // 这只是 **202202**，同族变体，前六级名字源全空：
        //   影神图卡无条目 / B2D 无条目 / 官方扩展表 `UnitBattleInfoExtendDesc.20220201.UnitName`
        //   是个**指向空词条的 key**（zh 文本里没这条）/ 血条类型 None（`unit-names-dump.txt` 852 行
        //   的判决：卡名+B2D+扩展表+手工表+资产名五列全空，故当时念「怪物」，2026-10-08 起念「妖王」）。
        // 中文名取游戏自己的词：影神图那张卡的卡名就是「石敢当」，UI 词表亦有
        // `f1=1505 f3="石敢当"`（`docs/audio/uiword-table-dump.txt`）。按类名整词命中，同族变体一起有名字。
        { "shigandang", "石敢当" }, // Unit_HFM_shigandang_tttb_C（resId 202202，血条 None、品质 NormalBoss）
    };

    /// <summary>按物种词表翻译一段资产名/类名文本（整词匹配，长词优先）。认不出返回 null。
    /// 运行期名字链与"单位清单导出"共用这一支，保证两边口径一致。</summary>
    public static string? TranslateAssetName(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        foreach (var word in text!.Split('_', ' ', '/', '\\', '.'))
        {
            if (word.Length == 0) continue;
            if (_assetWords.TryGetValue(word, out var cn)) return cn;
            // 复合词（如 AmericanBullfrog）：整词里含长度 ≥ 6 的词表项才算，防短词乱命中
            foreach (var kv in _assetWords)
            {
                if (kv.Key.Length >= 6 && word.IndexOf(kv.Key, StringComparison.OrdinalIgnoreCase) >= 0)
                    return kv.Value;
            }
        }
        return null;
    }

    /// <summary>资产名兜底（2026-09-21，名字链第 6 级）：先认 actor 类名，认不出再拿游戏死亡表里的
    /// 资产路径认一次（`BGW_GameDB.GetUnitDeadDescDicByUnitResID` → `DeathDispConfigPath`）。
    /// 结果按类名缓存（含"认不出"的负结果），扫描热路径不重复算；每次新类名记一行日志，
    /// 以后要补词表就看日志里这一行。</summary>
    static readonly Dictionary<string, string?> _assetNameCache = new();

    static string? ResolveByAssetName(AActor? actor)
    {
        try
        {
            if (actor == null) return null;
            string cls = "";
            try { cls = WkUtils.GetClassName(actor); } catch { }
            if (string.IsNullOrEmpty(cls)) return null;
            lock (_assetNameCache)
            {
                if (_assetNameCache.TryGetValue(cls, out var cached)) return cached;   // cached 可能是 null（认不出）
            }

            var hit = TranslateAssetName(cls);
            if (hit == null && actor is BGUCharacterCS unit)
            {
                // 类名认不出 → 用游戏自己的死亡配置资产路径再认一次
                string? path = null;
                try
                {
                    var dic = BGW_GameDB.GetUnitDeadDescDicByUnitResID(unit.GetResID());
                    if (dic != null)
                        foreach (var kv in dic)
                        {
                            path = kv.Value?.DeathDispConfigPath;
                            if (string.IsNullOrEmpty(path)) path = kv.Value?.DeadPAPath;
                            if (!string.IsNullOrEmpty(path)) break;
                        }
                }
                catch { }
                if (!string.IsNullOrEmpty(path)) hit = TranslateAssetName(path);
            }

            lock (_assetNameCache) _assetNameCache[cls] = hit;
            // 只记一行/类名：认出来了记"翻译成啥"，认不出记"下次照这个类名补词表"
            if (hit != null) A11yLog.Info($"[EnemyTracker] 资产名认物种: {cls} → {hit}");
            else A11yLog.Info($"[EnemyTracker] 资产名认不出（走等级兜底词）: {cls}");
            return hit;
        }
        catch { return null; }
    }

    // 2026-10-08 清理：PeekManualName／PeekCardName 两个"清单导出/排查"读口，随开发功能整块
    // 移出主线（2026-08-30 commit 5ee8511）失去唯一调用者，已删；将来导出清单要用，
    // 从归档分支 archive/dev-features-20261002 拿回来。运行期名字链不碰这两张表。

    /// <summary>进游戏时主动加载名字表（避免首次扫描才加载导致第一只怪没名字）。
    /// 2026-08-11 修复：只有成功解析出文件才置位——原"先置位后加载"在文件系统未就绪
    /// （加载早期调用）时首次失败后名字表永久缺失，所有怪只能走等级兜底词。</summary>
    public static void EnsureNameTables()
    {
        if (_cardLoaded) return;
        try
        {
            if (LoadCardDesc()) _cardLoaded = true;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[EnemyTracker] 名字表加载异常: {ex.Message}");
        }
    }

    /// <summary>读取 CardDesc.data / TBCardDesc.data（影神图卡片）→ ResID→名字 映射（全怪含小怪）。
    /// 返回 true = 至少一个文件成功解析。</summary>
    static bool LoadCardDesc()
    {
        bool anyLoaded = false;
        foreach (var fname in new[] { "CardDesc.data", "TBCardDesc.data" })
        {
            try
            {
                var cbytes = new List<byte>();
                if (UGSE_FileFuncLib.LoadFileToArray("../../../b1/Content/00Main/PBTable/Runtime/" + fname, out cbytes) && cbytes != null && cbytes.Count > 0)
                {
                    var table = ResB1.TBCardDesc.Parser.ParseFrom(cbytes.ToArray());
                    foreach (var c in table.List)
                    {
                        if (string.IsNullOrEmpty(c.UnitName)) continue;
                        lock (_b2dCache)
                        {
                            _b2dCache[c.Id] = c.UnitName;
                            // CardIndexId = 单位 ResID*100 + 变体号 → 名字映射（全怪）
                            foreach (var idx in c.CardIndexId)
                            {
                                if (idx > 0) _resIdToName[idx / 100] = c.UnitName;
                            }
                        }
                    }
                    anyLoaded = true;
                    A11yLog.Info($"[EnemyTracker] {fname} 加载: {table.List.Count} 卡片, ResID映射累计: {_resIdToName.Count} 条");
                    // 2026-08-11 修复：不再 return——CardDesc.data 与 TBCardDesc.data 两个文件
                    // 都要加载合并（幽魂等头目卡片可能只在 TBCardDesc.data，只读第一个会漏）
                }
            }
            catch (Exception ex)
            {
                A11yLog.Warning($"[EnemyTracker] CardDesc 读取失败({fname}): {ex.Message}");
            }
        }
        return anyLoaded;
    }

    /// <summary>影神图（图鉴）打开时抓取 B2D 表（补充已解锁的图鉴条目）。</summary>
    public static void CaptureB2DFromUI()
    {
        try
        {
            var all = BGW_GameDB.GetAllB2DUnitCommDesc();
            if (all == null || all.Count == 0) return;
            lock (_b2dCache)
            {
                foreach (var kv in all)
                {
                    if (kv.Value != null && !string.IsNullOrEmpty(kv.Value.Name))
                        _b2dCache[kv.Key] = kv.Value.Name;
                }
            }
            A11yLog.Debug($"[EnemyTracker] 图鉴缓存: {_b2dCache.Count} 条");
        }
        catch { }
    }

    /// <summary>无名单位的兜底词（2026-10-08 用户要求「我不希望扫到怪物和boss」）：
    /// 五级名字源全空时**不再念「怪物／Boss」**，改念游戏自己的等级词——
    /// Boss 血条（或品质档 FinalBoss/NormalBoss，血条没点亮时用）=「妖王」、
    /// 精英血条（或 CoreElite/NormalElite）=「头目」、其余 =「小妖」。
    /// 三个词都是游戏文本里真有的（zh locres：「妖王」46 次、「头目」7 次、「小妖」88 次），
    /// 也是游戏击败条/影神图用的口径（`FUStBossRushConfigDesc.UnitDefeatType` = "妖王 ·"/"头目 ·"）；
    /// 玩家听到「妖王」至少知道"这是妖王级的东西"，听「怪物」什么信息都没有。
    /// **纪律不变**：这只是兜底词，不是名字——真名一律走上面五级链；日志会把
    /// resId + 类名记下来（见 EnvironmentScanner.DescribeEnemy），以后照着补 <see cref="_resIdFallback"/>。</summary>
    public static string UnnamedWord(AActor? unit)
    {
        bool boss = false, elite = false;
        try
        {
            var bar = unit == null ? null : BGU_DataUtil.GetReadOnlyData<BUC_UnitBarInfoData>(unit);
            if (bar != null)
            {
                boss = bar.BarType == BtlShare.EBGUBloodBarType.BossBar;
                elite = bar.BarType == BtlShare.EBGUBloodBarType.EliteBar;
            }
            // 血条没点亮（BarType=None）的单位（第六章花果山/连战阶段体那类）血条判不出来，
            // 再看游戏自己的品质档（`FUStUnitBattleInfoExtendDesc.QualityType`，就是影神图那套妖王/头目分档）。
            if (!boss && !elite && unit is BGUCharacterCS u)
            {
                int id = BGU_DataUtil.GetFinalBattleInfoExtendID(u);
                var desc = id > 0 ? BGW_GameDB.GetUnitBattleInfoExtendDesc(id) : null;
                if (desc != null)
                {
                    switch (desc.QualityType.ToString())
                    {
                        case "FinalBoss":
                        case "NormalBoss": boss = true; break;
                        case "CoreElite":
                        case "NormalElite": elite = true; break;
                    }
                }
            }
        }
        catch { }
        return boss ? "妖王" : elite ? "头目" : "小妖";
    }

    /// <summary>是不是「没解析出真名、只拿到兜底词」——扫描日志靠它决定要不要补 resId+类名
    /// （<see cref="EnvironmentScanner.DescribeEnemy"/>），坐标兜底也靠它判"这个名字是不是空的"
    /// （<see cref="EnvironmentScanner.ResolveUnitName"/> ③）。「怪物／Boss」是 2026-10-08 之前的旧兜底词，
    /// 留在这里只为兼容旧调用点/旧日志。</summary>
    public static bool IsUnnamedFallback(string? name)
        => name == "妖王" || name == "头目" || name == "小妖" || name == "怪物" || name == "Boss";

    /// <summary>敌人名字（AActor 入口）：BGUCharacterCS → 反射 ResID → 缓存/表 → 等级兜底词。</summary>
    public static string ResolveEnemyName(AActor actor)
    {
        try
        {
            var unit = actor as BGUCharacterCS;
            if (unit != null) return ResolveEnemyName(unit);

            // 反射兜底：从 actor 类型上找 ResID 属性/字段
            int resId = ReadResIdByReflection(actor);
            if (resId > 0)
            {
                lock (_resIdToName)
                {
                    if (_resIdToName.TryGetValue(resId, out var n) && !string.IsNullOrEmpty(n)) return n;
                }
                var comm = BGW_GameDB.GetB2DUnitCommDesc(resId);
                if (comm != null && !string.IsNullOrEmpty(comm.Name)) return comm.Name;
                if (_resIdFallback.TryGetValue(resId, out var fb0) && !string.IsNullOrEmpty(fb0)) return fb0;
            }
            // 资产名兜底（2026-09-21）：反射拿不到 ResID 的单位也认一次资产名
            var byAsset0 = ResolveByAssetName(actor);
            if (byAsset0 != null) return byAsset0;
        }
        catch { }
        return UnnamedWord(actor);
    }

    /// <summary>反射读取 actor 上的 ResID（属性优先，字段兜底，遍历继承链）。</summary>
    static int ReadResIdByReflection(AActor actor)
    {
        try
        {
            var t = actor.GetType();
            while (t != null)
            {
                var p = t.GetProperty("ResID", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (p != null)
                {
                    var v = p.GetValue(actor, null);
                    if (v is int i) return i;
                }
                var f = t.GetField("ResID", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (f != null)
                {
                    var v = f.GetValue(actor);
                    if (v is int i) return i;
                }
                t = t.BaseType;
            }
        }
        catch { }
        return 0;
    }

    /// <summary>敌人名字（单位入口）：缓存 → B2D → 影神图卡 → 手工表 → 资产名 → 等级兜底词。</summary>
    public static string ResolveEnemyName(BGUCharacterCS? unit)
    {
        try
        {
            if (unit == null) return UnnamedWord(null);
            int resId = unit.GetResID();

            // 1) CardDesc 映射（全怪含小怪）
            lock (_resIdToName)
            {
                if (_resIdToName.TryGetValue(resId, out var n) && !string.IsNullOrEmpty(n)) return n;
            }
            // 2) 图鉴缓存（影神图打开时抓取）
            lock (_b2dCache)
            {
                if (_b2dCache.TryGetValue(resId, out var cached) && !string.IsNullOrEmpty(cached)) return cached;
            }
            // 3) B2D 表查询
            var comm = BGW_GameDB.GetB2DUnitCommDesc(resId);
            if (comm != null && !string.IsNullOrEmpty(comm.Name)) return comm.Name;
            // 4) 游戏自己的「单位战斗信息扩展表」（2026-09-20 新增）：
            //    起因（用户实测）：2.0 新增内容（神之猎场/SZLC 等）的单位没有影神图卡——
            //    CardDesc 203 张卡全量核对过，4180~4185 这类压根不在里面，GM 表也没有，
            //    于是名字三级全空，下键扫怪只念「怪物」（当时靠攻击技能号 418355 反推才认出 resId=4183）。
            //    游戏自己这张表里有中文名：BGU_DataUtil.GetFinalBattleInfoExtendID(单位) → ID，
            //    BGW_GameDB.GetUnitBattleInfoExtendDesc(ID).UnitName（BtlShare.FUStUnitBattleInfoExtendDesc）。
            //    官方补充表 FUStUnitBattleInfoExtendDesc-SZ.data 里那些新内容名字（试炼甲虫总兵 / 试炼僧面 /
            //    游魂 / 两界山蜘蛛 / 大石敢当 / 天将 …）就走这条链念出来，以后再加新内容也自动跟上。
            //    放在手工表之前：游戏自己的数据优先，手工表只当最后一张救生网。
            try
            {
                int battleInfoId = BGU_DataUtil.GetFinalBattleInfoExtendID(unit);
                if (battleInfoId > 0)
                {
                    var extend = BGW_GameDB.GetUnitBattleInfoExtendDesc(battleInfoId);
                    var raw = extend?.UnitName;
                    if (!string.IsNullOrEmpty(raw))
                    {
                        // 这张表的 UnitName 有两种：直接是中文（如 740101 石猿），或者是本地化 key
                        // （"UnitBattleInfoExtendDesc.418301.UnitName"）。key 必须走本地化解析；
                        // **解析不出来时绝不能把 key 念出去**——2026-09-20 实机就是念出了
                        // "UnitBattleInfoExtendDesc.418301.UnitName，100%，左方，15米"（六只猎场猎物
                        // 在 zh locres 里根本没有对应词条，key 指向空）。解析不出就落到手工表按 resId 念。
                        var resolved = B1WidgetResolvers.ResolveLocKey(raw);
                        if (!string.IsNullOrEmpty(resolved) && !B1WidgetResolvers.LooksLikeLocKey(resolved))
                            return resolved!;
                    }
                }
            }
            catch { }
            // 5) 手工兜底（2026-09-20）：游戏数据全空时，按单位ID念名字（隐梅山决战区四大天王/二郎神等）
            if (_resIdFallback.TryGetValue(resId, out var fb) && !string.IsNullOrEmpty(fb)) return fb;
            // 6) 资产名兜底（2026-09-21）：连手工表都没有的单位（2.0 环境生物等），认资产名里的物种
            var byAsset = ResolveByAssetName(unit);
            if (byAsset != null) return byAsset;
        }
        catch { }
        // 7) 等级兜底词（2026-10-08）：不再念「怪物/Boss」，按血条等级念「妖王/头目/小妖」
        return UnnamedWord(unit);
    }
}

