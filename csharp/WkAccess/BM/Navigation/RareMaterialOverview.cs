using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.BM.UI;

namespace WkAccess.BM.Navigation;

/// <summary>一条来源记录（rare-materials.tsv 的一行）+ 运行时解析结果。</summary>
public sealed class RareSource
{
    /// <summary>物品 ID（1998 三冬虫 / 3925 通天角）。</summary>
    public int ItemId;
    /// <summary>物品名（`ItemDesc.Name`，离线生成时抄进来的）。</summary>
    public string ItemName = "";
    /// <summary>采集名 / 别名（"仙藤"）；没有就是空串。</summary>
    public string Alias = "";
    /// <summary>品阶：5 = 仙品，6 = 神珍（`ItemDesc.Quality`）。</summary>
    public int Tier;
    /// <summary>第几回（1..6）。0 = 离线没定下来（这种行不会出现在菜单里）。</summary>
    public int Chapter;
    /// <summary>来源类型：collect 采集点 / jar 破坏物（缸）/ chest 宝箱 / shop 商店 / boss。</summary>
    public string Kind = "";
    /// <summary>游戏内部子关卡名（只进日志）。</summary>
    public string Level = "";
    /// <summary>菜单里念的地点名。</summary>
    public string Place = "";
    /// <summary>场景物持久主键（collect/jar/chest 有；shop/boss 空）。</summary>
    public string Guid = "";
    public float X, Y, Z;
    /// <summary>商店组号（只有 shop 用，可能形如 "4001/4002"）。</summary>
    public int ShopGroup;
    /// <summary>商品 ID（只有 shop 用，对应 `BuyRecords[].Id`）。</summary>
    public int GoodsId;
    /// <summary>限购份数（只有 shop 用）。tsv 里限购 N 就写 N 行，每行占一处。</summary>
    public int Limit;
    /// <summary>附加文案（商店写价格；boss 写"击败后获取"）。</summary>
    public string Info = "";

    /// <summary>boss 行专用：影神图卡片 id（`ResB1.CardDesc.Id`，第 17 列）。0 = 没对上卡。
    /// 这是"这只 boss 打没打过"的**统一台账**（见 <see cref="ResolveBossJournal"/>）。</summary>
    public int CardId;

    /// <summary>任务阶段 id（第 18 列，`ResB1.FUStTaskStageDesc` 的 Id）。0 = 这行不走任务判据。
    /// 任务阶段是**单向事件记录**（见 <see cref="ResolveTaskStage"/>），用来救那些"关卡里读不到
    /// 状态、材料又会被消耗掉"的来源——现在只有行蕴 3966 填了 `1400004`
    /// （「土地婆-收集“行蕴”」）。**不许**拿背包数量顶这个位置。</summary>
    public int TaskStage;

    /// <summary>这件材料在**整张清单里只有这一处来源**（load 时按 itemid 数出来的）。
    /// 只用于 <see cref="DiagnoseBag"/> 的日志措辞（"全区就这一处来源，包里却有"更好定位问题），
    /// **不作任何判据**：材料会被消耗/交出去，包里有几个说明不了这一处拿没拿
    /// （例：通天角有 3 处来源、虚空结有 19 处）。</summary>
    public bool OnlySource;

    // ── 运行时（每次 BuildResolved / Summary 覆盖）──
    /// <summary>当前加载区域里的活体 actor（null = 这片区域现在没有它）。</summary>
    public AActor? Actor;
    /// <summary>是否在当前加载的这片区域里。**判据只有一条：枚举到了它的活体**（同 ChestOverview）。</summary>
    public bool SameMap;
    /// <summary>**坐标兜底可用**（2026-10-11 用户口径「直接焊死坐标」，目前只有酒行走这条）：
    /// 这一处的表坐标**属于当前这张关卡图**（<c>AreasData.MapIdFromMapName(Level) == CurrentMapId()</c>）。
    /// 用它的场景：酒缸是生成器/触发器（<c>BP_JiuSpawner_*_C_1</c>），装它的那片子关卡没加载时
    /// 枚举不到活体，<see cref="SameMap"/> 只能是 false —— 但表里的 x/y/z 就是它自己的坐标，
    /// 同图就该能带路，不必等活体（实机对账 2026-10-10：表坐标算 152.3 米 vs 活体 153 米，差 &lt;1 米）。
    /// 播报口径照打坐点那套：坐标兜底一律带「（估算）」。见 <see cref="Usable"/>。</summary>
    public bool CoordsUsable;
    /// <summary>这一处**现在能不能带路**：本图枚举到了活体，或者坐标兜底可用（见 <see cref="CoordsUsable"/>）。
    /// 动作列表（「导航」/「传送」）与 <see cref="RareMaterialOverview.TryNavigate"/> 共用这一条判断，
    /// 别在两处各写一遍（2026-10-11：「传送」原来只认活体，酒走坐标兜底时就被漏掉了）。
    /// 注意 boss 行恒为 false —— <see cref="RareMaterialOverview.Resolve"/> 对 boss 提前 return，
    /// 从来不填 Actor（boss 没有可站的交互位），所以它仍然只挂「导航」、由 Usable 念那句"不带路"。</summary>
    public bool CanGuide => Actor != null || CoordsUsable;
    /// <summary>这一处是否已拿到。对 shop 行 = 这一份买到了（见 Bought 与计数口径）。</summary>
    public bool Done;
    /// <summary>这一处算不算已获取：**只有 0 / 1**（处数，不是份数）。
    /// 2026-09-28 实机踩坑：原来 shop 行直接写 `Num`（这个商品一共买过几份），同一商品在多个
    /// 土地庙共用一份计数（细金线 993953 在盘丝岭/隐·紫云山各写一行），于是 9 处的地方
    /// 算出"已获取 9 处"而里面还有 2 处念"状态未知" —— 用户原话"明明你自己都说了有两个未知
    /// 状态，却说这个材料收集完了"。计数一律按"处"，份数只给 Guidance 念。</summary>
    public int Bought;
    /// <summary>shop 行专用：这个商品**一共买过几份**（存档按商品 id 记，-1 = 没读到）。
    /// 只用来播报"你买过 N 份（终身）"，**不参与任何计数**。</summary>
    public int Owned = -1;
    /// <summary>shop 行专用：**本周目**这个货位还剩几份（`ShopItem.StoreNum`，-1 = 没读到）。
    /// 这是"还能不能买"的真值，`Done` 就是按它算的（见 <see cref="RareMaterialOverview.ResolveShop"/>）；
    /// 只额外用于播报。非 shop 行恒为 -1。</summary>
    public int Stock = -1;
    /// <summary>shop 行专用：这是同一 (物品, 回, 商品id, <b>商店组</b>) 的第几行（1 起）。
    /// 只用来切分"一家店卖 N 份"的情形：第 i 行算买到了 ⇔ 本店本周目已买份数 ≥ i。
    /// <para><b>2026-11-05 修</b>：原来键里没有商店组，于是"同一商品在几座土地庙各挂一行"
    /// 被当成"一家店卖 5 份"——细金线 993953 在盘丝岭/隐·紫云山/火焰山/璧水洞/花果山各一行，
    /// 用户在盘丝岭与紫云山各买一份（两处货架都剩 0）后，紫云山那行仍算 `已买1 &lt; 第2行` →
    /// 报「未获取」，概览永远差 1 处，用户照它跑过去只听到「已售罄」。现在按商店组各自编号，
    /// 每条商店行都是本店这一格自己的账。</para>
    /// 非 shop 行恒为 0。</summary>
    public int Ordinal;
    /// <summary>状态读到了吗。false = 两条路都失效（**不许**当成"没拿到"，菜单要念"状态未知"）。</summary>
    public bool Known;
    /// <summary>boss 行专用：影神图里"曾经打死过"（跨轮回的**历史**台账）。
    /// **只用于播报补一句说明**，不参与 Known/Done/Bought（见 <see cref="RareMaterialOverview.ResolveBoss"/>）。</summary>
    public bool HistoryBeaten;
    /// <summary>水平距离（米）；-1 = 不在本图 / 算不出。</summary>
    public double Distance = -1;
    /// <summary>方位角（0 = 正前，顺时针）；只有本图才有意义。</summary>
    public double Azimuth;
}

/// <summary>某件材料在当前这一回的汇总（菜单第 1 层用）。</summary>
public sealed class RareMaterial
{
    public int ItemId;
    /// <summary>菜单里的显示名："落伽香藤（仙藤）"；alias 空时就是物品名（"三冬虫"）。</summary>
    public string DisplayName = "";
    /// <summary>这一处已拿到几份（shop 行按买到的份数累加）。</summary>
    public int Done;
    /// <summary>这一回共几处（= 本章行数）。</summary>
    public int Total;
}

/// <summary>
/// 本章稀罕材料概览：「我这一回还有哪些稀罕材料没拿到、在哪拿」。
///
/// 数据 = 随 mod 打包的 rare-materials.tsv（18 列，离线对账出来的清单：24 件品阶 ≥ 仙品的材料
/// × 六回里的每一处来源，外加两批人工例外 —— **2010「羔儿酿」**（上品档的酒，2026-10-11 用户点名
/// 要进第二回列表，见 <see cref="KindWine"/>）与 **「酒与酒食」39 件**（酒 2001-2012/2019-2024 +
/// 酒食 2301-2329，2026-10-11 按回目归类后整批进来；其中 17 件带坐标、22 件只写一句获取方式，
/// 见 <see cref="KindBag"/> 与 <see cref="IsWineOrFoodItem"/>）。
/// 生成脚本 tools\gen-rare-materials.ps1；口径见 docs\稀罕材料概览-调研与计划.md。
///
/// 计数口径（手册 §3.2，别改）：**分母 = 这件材料在当前这一回的行数；分子 = 这些行里已获取的"处"数**。
/// 别章拿过的不参与、背包里有几个也不参与。本章一行都没有的材料压根不进列表。
/// ★ "处"不是"份"（2026-09-28 实机订正）：每行最多记 1。原来 shop 行把"N 份"直接塞进分子，
///   同一商品在多个土地庙共用一个购买计数（细金线 993953 在第四回写了两行），于是 9 处的地方
///   会念成"已拿到 9 处"、里面却有两处"状态未知" —— 分子分母不同口径，菜单自己打自己的脸。
///   现在 `RareSource.Bought` 恒为 0/1，`Owned` 才是一共买过几份（只给商店文案念）。
///
/// 状态判定按 kind 分开写，每条都有依据：
///   ① collect（采集物）—— **只认 `BUC_CollectionData.BeCollected`**（2026-09-28 存档实证）：
///      采集物压根不走"交互状态"那套。`BUC_InteractData.InteractUnitStatePersistent` 对采到的和
///      没采的都是同值（实测 2），所以旧口径永远念「未获取」——用户实机原话："山道这个仙藤我早
///      已经拿了，他却无法识别"。真值在采集组件上：`BeCollected=true` = 已采。
///      两条路（本图活体 / 存档持久表）都读同一个字段：
///      `BGU_DataUtil.GetReadOnlyData<BUC_CollectionData>(actor)`（与右键扫描取名字同源）与
///      `BIC_PersistentECSData.FindBUCDataByGuid(guid, 0, out buc).BUCCollectionData`。
///      **存档持久表是全地图的**（离线对账：2周目存档里 12 株仙藤的 BeCollected 全为 1，
///      初始存档里同 guid 全为 0/无记录），所以这一支不需要关卡加载。
///      没记录 = 这块地图从没进过 = Known false（菜单念"状态未知"），**不许**当成"没采"。
///      ★ 读不到 `BUC_CollectionData` 时**什么都不设**，不许退回"交互状态"口径
///      （2026-09-28：蕴拾取物 `HFS_Tudipo_Yun_C` 身上只有 `BUC_InteractData` 且默认值
///       `f1=1`，`1` 在"什么都没拿"的初始档和"五蕴齐全"的档里一模一样 —— 退回那一支必然假报
///      "已获取"。见下 ⑤ 的任务阶段判据）。
///      ★ 2026-11-05 补漏：**存档持久表那一支**（`ResolvePersistentTable`）当时还留着退回口径
///      （采集行没有 `BUC_CollectionData` 时落到 `SetInteractState`），行蕴 3966 因此被钉成
///      "未获取"、⑤ 再也进不去（实机：包里有 1 个行蕴、概览念「共1处，已拿到0处」）。现已改成
///      与活体那条一样"什么都不设"。
///   ①b chest（宝箱）—— **只认 `AfterInactive(3)` = 已开**（2026-10-01 订正，见 ChestOverview 类注释）。
///      旧口径「1 或 3」是错的：`1` 是 `OnSendUpdateInteractGroup` 写的"此刻这个交互组不可交互"
///      默认桶，玩家什么都不用做它就会出现（一份"开局什么都没做"的存档里 661 条记录中 `3` 有 0 条、
///      `1` 有 180 条）。两条路：本图活体的 `BUC_InteractData.InteractUnitStatePersistent`，
///      兜底读存档持久表 `BIC_PersistentECSData.FindBUCDataByGuid`（只读；**FindOrAlloc 会给没记录的
///      目标凭空建一条 = 写存档，禁用**）。两处都没记录 = 从没交互过 = **未获取**（不是"未知"，
///      理由见 <see cref="ResolvePersistentTable"/>）。
///      ★ **例外：战场宝箱**（2026-10-12 实机修，已复测通过）——那 4 个箱子（tsv 的 `lv` 列 ∈
///      <c>ChestOverview.ArenaBossKey</c>）的交互状态**永远读 1、到不了 3**，只认 3 会让它们
///      永远报「未获取」。判据改成「本轮回那只 boss 死了没有」（死亡单位台账
///      <c>EnvironmentScanner.IsUnitDead</c>），与宝箱概览**共用同一份键表**
///      （<c>ChestOverview.IsArenaLevel</c> / <c>ArenaChestDone</c>，不许各写一套）。
///      台账读不到 → 什么都不设，落到下面持久表的保守口径（**虚报已获取比漏报更坏**）。
///      用户实机案情：开箱拿到「摇山爪」后材料条目仍念「未获取」、宝箱概览同一时刻念「已开」。
///      ★ **例外：换交互组型容器**（同一天一并修，通用化）——棺材那类开完是 `state` 落 1 +
///      交互组换成"已开组"，凭据在 `ActionGroupIDPersistent` 上（例外表 `ChestOverview.DoneByAg`）。
///      本文件的判据已改成与宝箱概览同一份：<c>ChestOverview.InteractDone(guid, state, ag)</c>
///      = `state==3` 或 `ag==已开组`。不在例外表里的 guid 仍只看 `state==3`，主流容器行为不变。
///   ② jar（缸）—— 只走一条路（整章状态机，不用加载地图）：
///      `BIC_StateMachineData.GetCurrentSceneObjState(guid, out tags, bOuterQuery: false)`
///      的标签里有没有 `BGW_FlowUtils.DestructionTag.State_CantGen_CantDrop`
///      —— 那个标签是游戏的破坏物"已碎、不再生成、不再掉落"状态（`DestructionTagName` 常量字面量
///      就是 `B1.SceneObj.Destruction.State_CantGen_CantDrop`）。
///      为什么不像宝箱那样再叠"本图活体 / 存档持久表"两条路：`BUC_DestructibleData`
///      （活体 `IsDestroyFinished` 和 `PersistentBUCData` 上的那个字段都挂在它上面）
///      对 C# 是 CS0122 不可访问，强引用编译不过；而且缸砸了以后活体会消失，本图活体那条
///      本来就不稳。所以收口到状态机这一条（2026-09-27 定稿）。
///      ★ `bOuterQuery` **必须传 false**：传 true（默认值）会对本图活体发一次 `Spawn` 事件
///        （反编译 BIC_StateMachineData.GetCurrentSceneObjState 实锤），那是有副作用的。
///      读不到 = Known false（菜单念"状态未知"，**不许**当成"没砸"）。
///   ③ shop —— **先读货架 `RoleShop.ShopList[*].ItemList[*].StoreNum`（本周目口径）**，读不到才退回
///      `RoleCs.Shop.BuyRecords`（`Id` = 商品 ID、`Num` = **终身**买过几个；取 role 的写法同
///      MeditationOverview.cs:177）。tsv 里限购 N 就写 N 行，第 i 行"本周目已买"的判据 =
///      本周目已买份数 >= i（`RareSource.Ordinal`，加载清单时按 (物品, 回, 商品id, **商店组**)
///      数出来的——同一商品挂在几座土地庙时，每座店各数各的，见 <see cref="NumberShopOrdinals"/>）。
///      **`Owned` = 终身总份数（只给文案念），不进分子。** 为什么换见 <see cref="ResolveShop"/>：
///      BuyRecords 跨轮回不清，而"删除"类商品二周目会重新上架 ⇒ 旧口径二周目虚报。
///   ④ boss —— 「**这一轮回**打没打过」读游戏自己的**死亡单位台账**
///      （<see cref="EnvironmentScanner.IsUnitDead"/>：运行时 `BIC_GlobalActorData.GetActorAliveState(键)`，
///      存档里是 `LevelArchiveBaseData.DeadUnitData`）。它进轮回整表重建（`BIS_LevelManager.cs:59-63`
///      ↔ `:185-191`）⇒ 按本轮回。tsv 的 guid 列就是那个 `UGuid.<图>.<代号>` 场景物键。
///      台账读不到才退回场景物状态机的 `Performer.State_Completed`（**结构性不可靠**：
///      `BUS_PerformerComp.cs:173` 非等待型演员一出生就是 Completed）。**影神图只作历史说明**
///      （它跨轮回保留）。详见 <see cref="ResolveBoss"/> 与
///      docs\宝箱与稀罕材料-获取判据考证.md。
///   ⑤ 任务阶段判据（2026-09-28 夜加，**取代原来的"背包兜底"**）——
///      `BPC_PlayerRoleData.RoleData.RoleCs.Task.QuestList[i].Id / .Stage`
///      （`ReadOnlyRoleTask` → `ReadOnlyQuestStageOne`；`ResB1.QuestStage { Default=0, Activated=1,
///      Finished=2 }`）。任务阶段是**单向事件记录**：`Finished` 表示那件事已经发生过，做完就一直在。
///      本档实证：土地婆线的 1400001「色蕴」/1400003「想蕴」/1400004「行蕴」全是 Finished、
///      1400005「识蕴」不在表里 —— 与"四个蕴拿了、识蕴没拿"完全一致；而其中行蕴**当时还在包里**，
///      也就是说：就算之后把五蕴交给土地婆（材料消失），这一行仍然念「已获取」。
///      游戏自己也拿这个字段当"采集物被拿了吗"的判据（`BUS_CollectiontInteractComp.HasFinshPreTask`：
///      `item.Id == CollectionData.TaskId && item.Stage == QuestStage.Finished`）。
///      tsv 第 18 列 `taskstage` 填了阶段 id 的行才走这条（原来只有行蕴 3966 = 1400004；
///      2026-11-05 行蕴已按用户要求从概览里删掉，所以**现在没有任何一行填这一列**，
///      分支留着给以后"事件记录只存在任务表里"的来源用）：
///      Finished ⇒ 已获取；表里有但停在 Activated ⇒ 未获取；**表里压根没这条** ⇒ 这个阶段从没
///      激活过 ⇒ 未获取（依据同 boss 状态机那条"没记录 = 没发生"）；任务表读不到 ⇒ 什么都不设。
///   ⑥ 背包数量**不是判据**（2026-09-28 夜订正，用户当面指出）——
///      材料会被打造/升级消耗（架海筋、先天锟钢、通天角、金光眼眸…），行蕴这类道具还会被交出去，
///      所以"现在包里剩几个"**事后会变 0**。拿它当判据 = 给玩家一个会自己往回跳的仪表
///      （用户原话："一会儿已获取，一会儿又没获取吗？"）。
///      背包现在**只写日志**（<see cref="DiagnoseBag"/>），**永不改 Known/Done/Bought**。
///      "拿过没拿过"只能靠事件记录：采集物 `BeCollected`、宝箱交互状态、商店货架 `StoreNum`、
///      boss 死亡台账、任务阶段 —— 这几样都是只前进不回头的。
///   ⑦ **周目（NG+）** —— 2026-10-01 全量实证，这是"二周目不准"的根：
///      进轮回时 `BIC_PersistentECSData.ResetOnNewGamePlus()`（`BIC_PersistentECSData.cs:97-122`）
///      把整张场景物持久表逐条筛，只留配了 `PersistentDataDontResetOnNewGamePlus` 的；
///      312 份存档实测白名单**恒为 7 条**（`BP_JiuSpawner_*_C_1` ×6 + `BP_lys_guilei_spawnctrl_C_1`），
///      **宝箱/采集/缸罐/boss 一条都不在**。所以：
///        · 宝箱交互状态、采集 `BeCollected`、缸罐状态机、boss 死亡台账 = **按本轮回**（清了重记）；
///        · **影神图 `MonsterCollectionList`、商店 `BuyRecords` = 跨轮回保留**（`b1ui-all.cs:213536-213547`
///          的清理名单里都没有）⇒ 拿它们判本轮回必错，本文件的 boss / shop 两支已改掉。
///        · 任务阶段 `QuestList` 进轮回被 `Clear()`（`b1ui-all.cs:214717-214720`）⇒ 按本轮回。
///      另一个结构性差异：一周目开局游戏会把**全游戏**场景物预注册进存档，二周目重置后
///      **只有进过的关卡才有记录**（实测：一周目第二回开篇档里第三~六回 171 个箱子全有记录；
///      用户二周目实档第三回 54 个箱子一条都没有）⇒ 二周目「没记录」是常态，
///      **必须当成"没拿"**，当成"未知"就会满屏状态未知。
///   ⑧ wine（酒，世界拾取）—— 2026-10-11 加。判据 = **背包酒列表** `GSG.GamePlayer.Bag.WineList`，
///      按**系列**（`GameDBRuntime.GetWineSeriesId` = `WineDesc.f2`）比：酒是永久解锁，
///      进轮回不清；酒品升阶会把这件酒换成同系列下一阶（2010 羔儿酿 → 2008 干和烧），
///      只比 id 会把升过阶的人误报成未获取。**不用场景物状态机**：6 个酒生成器
///      `BP_JiuSpawner_*_C_1` 在所有存档里一律停在 `Trigger.State_UnTriggered`。
///      详见 <see cref="ResolveWineBag"/>。
///   ⑨ wine 的**导航/传送**走「焊死坐标」（2026-10-11 用户口径，见 <see cref="RareSource.CoordsUsable"/>）：
///      酒缸是生成器/触发器，装它的那片子关卡没加载时枚举不到活体，而"能不能带路"原来只看活体
///      ⇒ 站在 400 多米外选「导航」会被拦下（实机 2026-10-10 19:43:18 `导航跳过（不在这片区域）`）。
///      现在**只要这一处属于当前这张关卡图**就按表坐标带路（播报带「（估算）」）；
///      锁定时 actor 传 null —— 顺带绕开"酒缸没有交互组件、导航起来 0.4 秒被自动解锁掐掉"那个坑
///      （实机同日 19:43:51.918 / 19:44:31.230 两次，见 <see cref="TryNavigate"/>）。
///   ⑩ bag（酒食 / 泡酒物，2026-10-11 加）—— 判据 = **行囊道具列表里有没有这件东西**
///      （`DSRoleBag.ItemList`，只取 `Num >= 1`）。这是"材料不能用背包判、酒食可以"的那一类：
///      酒食不会被消耗/交出，装备到酒槽上也不会从列表里挪走（本机存档实证）。详见 <see cref="ResolveBag"/>。
/// </summary>
public static class RareMaterialOverview
{
    const string FileName = "rare-materials.tsv";

    // 固定列数（手册 §5 冻结；改列号 = 全部错位）
    const int ColumnCount = 18;

    static List<RareSource>? _all;
    static bool _loadFailed;

    // ── 清单加载（照抄 ChestOverview.Load，只改列数与文件名）────────────

    /// <summary>清单（懒加载，失败返回空表；只读，调用方不要改）。</summary>
    public static List<RareSource> All
    {
        get
        {
            if (_all != null) return _all;
            if (_loadFailed) return _all ?? new List<RareSource>();
            try
            {
                _all = Load();
                A11yLog.Info($"[RareMaterialOverview] {FileName} 加载完成: {_all.Count} 处来源");
            }
            catch (Exception ex)
            {
                _loadFailed = true;   // 打包自带的静态清单，缺了就是装错了，不再重试
                A11yLog.Error($"[RareMaterialOverview] {FileName} 加载失败: {ex.Message}");
                _all = new List<RareSource>();
            }
            return _all;
        }
    }

    static List<RareSource> Load()
    {
        var list = new List<RareSource>();
        var modDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName);
        var path = Path.Combine(modDir, FileName);
        if (!File.Exists(path))
        {
            A11yLog.Error($"[RareMaterialOverview] {FileName} 不存在: {path}");
            return list;
        }

        var lines = File.ReadAllLines(path, System.Text.Encoding.UTF8);
        bool header = true;
        int bad = 0;
        foreach (var raw in lines)
        {
            // 第一行是表头；顺带吃掉可能的 BOM（写到磁盘的工具不该加，但不值得因为这个整表报废）
            var line = header ? raw.TrimStart('\uFEFF') : raw;
            if (header) { header = false; continue; }
            if (string.IsNullOrWhiteSpace(line)) continue;
            var f = line.Split('\t');
            if (f.Length < ColumnCount) { bad++; continue; }
            try
            {
                var s = new RareSource
                {
                    ItemId = int.Parse(f[0], System.Globalization.CultureInfo.InvariantCulture),
                    ItemName = f[1],
                    Alias = f[2],
                    Tier = int.Parse(f[3], System.Globalization.CultureInfo.InvariantCulture),
                    Chapter = int.Parse(f[4], System.Globalization.CultureInfo.InvariantCulture),
                    Kind = f[5],
                    Level = f[6],
                    Place = f[7],
                    Guid = f[8],
                    X = float.Parse(f[9], System.Globalization.CultureInfo.InvariantCulture),
                    Y = float.Parse(f[10], System.Globalization.CultureInfo.InvariantCulture),
                    Z = float.Parse(f[11], System.Globalization.CultureInfo.InvariantCulture),
                    ShopGroup = ParseOr0(f[12]),
                    GoodsId = ParseOr0(f[13]),
                    Limit = ParseOr0(f[14]),
                    Info = f[15],
                    // 第 17 列（2026-09-28 追加，老清单没有这一列 → 0）：boss 行的影神图卡片 id
                    CardId = f.Length > 16 ? ParseOr0(f[16]) : 0,
                    // 第 18 列（2026-09-28 夜追加）：任务阶段 id（单向事件记录，见 ResolveTaskStage）
                    TaskStage = f.Length > 17 ? ParseOr0(f[17]) : 0,
                };
                list.Add(s);
            }
            catch { bad++; }
        }
        if (bad > 0) A11yLog.Warning($"[RareMaterialOverview] {FileName} 有 {bad} 行解析失败（已跳过）");
        int badKind = 0;
        foreach (var s in list) if (!IsKind(s.Kind)) badKind++;
        if (badKind > 0) A11yLog.Warning($"[RareMaterialOverview] {FileName} 有 {badKind} 行 kind 不认识（仍按未获取处理）");
        NumberShopOrdinals(list);
        MarkOnlySource(list);
        return list;
    }

    /// <summary>标出"整张清单里只有这一处来源"的材料（见 <see cref="RareSource.OnlySource"/>）。</summary>
    static void MarkOnlySource(List<RareSource> list)
    {
        var count = new Dictionary<int, int>();
        foreach (var s in list)
        {
            count.TryGetValue(s.ItemId, out int n);
            count[s.ItemId] = n + 1;
        }
        foreach (var s in list) s.OnlySource = count[s.ItemId] == 1;
    }

    /// <summary>给 shop 行编号：同一 (物品, 回, 商品id, <b>商店组</b>) 的第 N 行 = 这家店的第 N 份。
    /// `ShopItem.StoreNum` 是**每座店各自一格**（`ReadStoreNum` 先按 `ShopId == ShopGroup` 精确命中，
    /// 见那里的注释：细金线 993953 就是"五座店各一行"），所以序号必须按店分开数。
    /// <para>2026-11-05 修（用户实机报告）：原来键里没有商店组 → 把五座店的行当成一家店的五份，
    /// 第 2 行起永远算"还没买到第 N 份"，即使那家店已经卖空也照报「未获取」，
    /// 概览因此虚报「还差 1 处」（细金线 8/9）。按店编号之后，每条店行的账只由本店货架决定。</para>
    /// <para>同一座店真挂多行（限购 N 写 N 行）时行为不变：序号 1..N，第 i 行 ⇔ 本店已买 ≥ i。</para></summary>
    static void NumberShopOrdinals(List<RareSource> list)
    {
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var s in list)
        {
            if (s.Kind != KindShop || s.GoodsId <= 0) continue;
            string key = s.ItemId + "/" + s.Chapter + "/" + s.GoodsId + "/" + s.ShopGroup;
            seen.TryGetValue(key, out int n);
            n++;
            seen[key] = n;
            s.Ordinal = n;
        }
    }

    static bool IsKind(string k) => k == KindCollect || k == KindJar || k == KindChest || k == KindShop || k == KindBoss || k == KindWine || k == KindBag;

    /// <summary>可空数字列的解析：空 = 0。
    /// 手册 §5 的表里 `shopgroup`/`goodsid`/`limit` 三列"必填"标的是**否**，非商店行天然就是空的
    /// （示例行 `-1539.0\t\t\t\t9个缸之一` 也是空的）。**2026-09-28 实机踩坑**：这里原来直接
    /// `int.Parse`，空串抛异常被外层 catch 吞成"坏行"，79 行只剩 35 行商店行 ——
    /// 于是第 1 层只剩「细金线」一条、名字还念成了地点（"1/1，第四回 土地庙，4/8"）。
    /// 空列不是坏数据，不认识的非空内容才交给 catch。</summary>
    static int ParseOr0(string v)
        => string.IsNullOrWhiteSpace(v) ? 0 : int.Parse(v, System.Globalization.CultureInfo.InvariantCulture);

    public const string KindCollect = "collect";
    public const string KindJar = "jar";
    public const string KindChest = "chest";
    public const string KindShop = "shop";
    public const string KindBoss = "boss";
    /// <summary>酒（世界拾取，永久解锁）。判据 = 背包里的**酒列表**，见 <see cref="ResolveWineBag"/>。
    /// 2026-10-11 加：用户要求把第二回的「羔儿酿」（2010，上品）放进本章稀罕材料概览——
    /// 这是对"≥仙品"门槛的**人工例外**，数据侧只加这一行（见 rare-materials.tsv 末行）。</summary>
    public const string KindWine = "wine";
    /// <summary>酒食 / 泡酒物（2026-10-11 加，用户口径「酒与酒食」那一批）。判据 = **行囊道具列表里
    /// 有没有这件东西**（`DSRoleBag.ItemList`；实证与理由见 <see cref="ResolveBag"/>）。
    /// 这批条目**不给坐标**：地点/获取方式只写在 tsv 的 `info` 列里，回车念一句（见
    /// <see cref="Guidance"/> 之外的「详情」动作）。
    /// <para><b>为什么材料（见类型注释 ⑥）不能用背包当判据、酒食却可以</b>：材料会被打造/升级消耗、
    /// 会被交出去（数量能掉回 0）；酒食不会被消耗也不会交出，装备到酒槽上照样留在道具列表里
    /// （2026-10-11 本机存档实证：15 件酒食在列表里，其中 4 件正装在龙膏的槽上、数量一份不少）。</para></summary>
    public const string KindBag = "bag";

    /// <summary>这批「酒与酒食」的 id 范围（2026-10-11 用户口径）：酒 `2001-2012 / 2019-2024`，
    /// 酒食（泡酒物）`2301-2329`。**只用来分流文案（商店念「可购买/不可购买」+ 一句获取方式）与
    /// 菜单分组（单开一组「本章酒类概览」）**，不作任何状态判据 —— 判据一律按 kind 走。
    /// 范围两侧都是闭区间；`2013-2018` 在这个游戏里没有酒，`2330` 起是别的道具。</summary>
    public static bool IsWineOrFoodItem(int id)
        => (id >= 2001 && id <= 2012) || (id >= 2019 && id <= 2024) || (id >= 2301 && id <= 2329);

    // ── 第 1 层：本章有来源的材料 ────────────────────────────────

    /// <summary>本章有来源的材料，按 itemid 升序（稳定即可）。
    /// Total = 本章行数；Done = 本章已获取份数（shop 行按买到的份数）。
    /// **别章的行既不进分母也不进分子**；本章一行都没有的材料不进返回列表。</summary>
    public static List<RareMaterial> MaterialsInChapter(int chapter)
    {
        var result = new List<RareMaterial>();
        if (chapter <= 0) return result;
        var byItem = new Dictionary<int, RareMaterial>();
        foreach (var s in All)
        {
            if (s.Chapter != chapter) continue;
            if (!byItem.TryGetValue(s.ItemId, out var m))
            {
                // 显示名走「物品名（采集名）」口径（手册 §3.1：落伽香藤（仙藤））。
                // **不是** DisplayName(s) —— 那个返回的是地点，2026-09-28 实机就是这个错的，
                // 第 1 层把材料名念成了"第四回 土地庙"。
                m = new RareMaterial { ItemId = s.ItemId, DisplayName = MaterialName(s.ItemId, s.ItemName, s.Alias) };
                byItem[s.ItemId] = m;
                result.Add(m);
            }
            m.Total++;
        }
        // 分子要现算（商店买过几个 / 缸砸没砸），所以在这里解析一次
        FVector? playerPos = PlayerPos();
        EnsureLiveIndex(force: false);
        ResetSnapshots();   // 快照每趟重读：刚捡的东西回到菜单要立刻算数
        foreach (var s in All)
        {
            if (s.Chapter != chapter) continue;
            Resolve(s, playerPos);
            if (byItem.TryGetValue(s.ItemId, out var m)) m.Done += s.Bought;
        }
        result.Sort((a, b) => a.ItemId.CompareTo(b.ItemId));
        return result;
    }

    /// <summary>单件材料在当前这一回的「已拿到 / 共几处 / 状态未知几处」（菜单第 1 层值文本用）。
    /// 分子分母同口径（处数）；`Unknown` 单独报，别把它藏起来 —— 藏起来就会念成
    /// "还差 N 处"而 N 处里全是未知（用户 2026-09-28 实机投诉的正是这个）。</summary>
    public static (int Done, int Total, int Unknown) Summary(int chapter, int itemId)
    {
        int total = 0, done = 0, unknown = 0;
        try
        {
            FVector? playerPos = PlayerPos();
            EnsureLiveIndex(force: false);
            ResetSnapshots();
            foreach (var s in All)
            {
                if (s.Chapter != chapter || s.ItemId != itemId) continue;
                Resolve(s, playerPos);
                total++;
                done += s.Bought;
                if (!s.Known) unknown++;
            }
            if (total > 0 && unknown == total)
                A11yLog.Warning($"[RareMaterialOverview] 物品{itemId} 第{chapter}回: {total} 处**状态全都没读到**"
                                + "；本次概览会全报未获取，请把日志发回来");
        }
        catch (Exception ex) { A11yLog.Warning($"[RareMaterialOverview] 统计异常: {ex.Message}"); }
        return (done, total, unknown);
    }

    /// <summary>第 2 层：这一章这一件材料的全部来源，解析好状态/距离并排好序
    /// （未获取在前 → 本图在前 → 近的在前 → 地点名/guid 兜底）。
    /// 每次调用都重新解析（菜单每次进列表调一次，距离是进列表那一刻的实况）。</summary>
    public static List<RareSource> BuildResolved(int chapter, int itemId)
    {
        var list = new List<RareSource>();
        foreach (var s in All) if (s.Chapter == chapter && s.ItemId == itemId) list.Add(s);
        if (list.Count == 0) return list;

        FVector? playerPos = PlayerPos();
        EnsureLiveIndex(force: true);   // 进列表强制重枚举：子关卡是流式加载的，缓存可能少了刚进来的
        ResetSnapshots();
        foreach (var s in list) Resolve(s, playerPos);
        list.Sort(CompareSources);

        int done = 0, here = 0, unknown = 0;
        foreach (var s in list) { done += s.Bought; if (s.SameMap) here++; if (!s.Known) unknown++; }
        A11yLog.Info($"[RareMaterialOverview] 物品{itemId} 第{chapter}回: 共{list.Count}处 已获取{done}"
                     + $" 本区域{here} 状态未知{unknown}");
        if (unknown == list.Count && list.Count > 0)
            A11yLog.Warning($"[RareMaterialOverview] 物品{itemId} 第{chapter}回: {list.Count} 处**一条记录都没读到**"
                            + "（活体 / 状态机 / 存档持久表都是空）→ 本次概览会全部报未获取，请把日志发回来");
        if (here == 0 && list.Count > 0)
            A11yLog.Info($"[RareMaterialOverview] 物品{itemId} 第{chapter}回: 这片区域里一处都没有"
                         + "（子关卡没加载 / 都在其它区域），只能报总数");
        return list;
    }

    /// <summary>未获取在前 → 本图在前（近→远）→ 地点名/关卡/guid 兜底（保证顺序稳定可预期）。</summary>
    static int CompareSources(RareSource a, RareSource b)
    {
        if (a.Done != b.Done) return a.Done ? 1 : -1;
        if (a.SameMap != b.SameMap) return a.SameMap ? -1 : 1;
        if (a.SameMap && b.SameMap)
        {
            int c = a.Distance.CompareTo(b.Distance);
            if (c != 0) return c;
        }
        int n = string.CompareOrdinal(a.Place, b.Place);
        if (n != 0) return n;
        n = string.CompareOrdinal(a.Kind, b.Kind);
        if (n != 0) return n;
        n = string.CompareOrdinal(a.Level, b.Level);
        if (n != 0) return n;
        return string.CompareOrdinal(a.Guid, b.Guid);
    }

    // ── 运行时解析 ──────────────────────────────────────────────

    // 当前地图的 交互物 guid → actor 索引（重建时机：地图名变了 / 强制刷新）
    static Dictionary<string, AActor>? _liveByGuid;
    static string _liveMapName = "";
    static bool _warnedLookup;
    static bool _warnedShop;
    static bool _warnedBoss;

    static FVector? PlayerPos()
    {
        try
        {
            var pawn = WkUtils.GetControlledPawn();
            if (pawn != null && !pawn.IsDestroyed) return pawn.GetActorLocation();
        }
        catch { }
        return null;
    }

    /// <summary>世界枚举一次，建立本图交互物的 guid→actor 索引（复用 WorldEntityScanner 的全量枚举）。
    /// 与 ChestOverview.EnsureLiveIndex 同一套写法（同图判定只有这一条路）。</summary>
    static void EnsureLiveIndex(bool force)
    {
        string map = "";
        try { map = WkUtils.GetWorld()?.GetName() ?? ""; } catch { }
        if (!force && _liveByGuid != null && _liveMapName == map) return;

        var idx = new Dictionary<string, AActor>(StringComparer.Ordinal);
        int noGuid = 0;
        try
        {
            foreach (var a in WorldEntityScanner.GetInteractableActors())
            {
                try
                {
                    if (a == null || a.IsDestroyed) continue;
                    var g = BGUFuncLibSceneObj.BGUGetFinalGuidByComponent(a);
                    if (string.IsNullOrEmpty(g)) { noGuid++; continue; }
                    if (!idx.ContainsKey(g)) idx[g] = a;
                }
                catch { }
            }
        }
        catch (Exception ex) { A11yLog.Warning($"[RareMaterialOverview] 本图交互物枚举异常: {ex.Message}"); }

        _liveByGuid = idx;
        _liveMapName = map;
        A11yLog.Info($"[RareMaterialOverview] 本图交互物索引: 地图[{map}] {idx.Count} 个带 guid"
                     + (noGuid > 0 ? $"（{noGuid} 个取不到 guid，已跳过）" : ""));
    }

    /// <summary>解析一条来源：是否在这片区域、活体、获取状态、距离方位。</summary>
    static void Resolve(RareSource s, FVector? playerPos)
    {
        s.Actor = null;
        s.SameMap = false;
        s.CoordsUsable = false;
        s.Distance = -1;
        s.Azimuth = 0;
        s.Done = false;
        s.Bought = 0;
        s.Known = false;
        s.HistoryBeaten = false;
        s.Stock = -1;

        try
        {
            if (s.Kind == KindShop) { ResolveShop(s); return; }
            if (s.Kind == KindBoss) { ResolveBoss(s, WkUtils.GetWorld()); return; }
            // 酒食：只判"行囊里有没有这件东西"，没有坐标也谈不上距离/本图（ResolveBag 里一次判完）
            if (s.Kind == KindBag) { ResolveBag(s); return; }

            // 酒：判据只有背包酒列表（整章在读、跨轮回），与场景物状态无关。
            // 这里**不 return**：后面那段活体查找还要用来算距离、决定能不能带路。
            if (s.Kind == KindWine) ResolveWineBag(s);

            // ① 本区域活体
            EnsureLiveIndex(force: false);
            if (_liveByGuid != null && !string.IsNullOrEmpty(s.Guid)
                && _liveByGuid.TryGetValue(s.Guid, out var a) && a != null && !a.IsDestroyed)
            {
                s.Actor = a;
                s.SameMap = true;
                // jar 的"砸没砸"由状态机（ResolveJarStateMachine）按 guid 读，这里只认活体与距离；
                // 酒的"拿没拿"由背包酒列表判（ResolveWineBag），也别让交互状态覆盖它
                if (s.Kind != KindJar && s.Kind != KindWine) ResolveInteractLive(s, a);
            }

            var world = WkUtils.GetWorld();

            // ② 兜底找活体（世界枚举里没有：可能没挂 BUS_GuidComp，走游戏自己的 guid→actor 表）
            if (s.Actor == null && world != null && !string.IsNullOrEmpty(s.Guid))
            {
                var a2 = BGU_DataUtil.GetActorByGuid(world, s.Guid);
                if (a2 != null && !a2.IsDestroyed)
                {
                    s.Actor = a2;
                    s.SameMap = true;
                    if (s.Kind != KindJar && s.Kind != KindWine) ResolveInteractLive(s, a2);
                }
            }

            // ②b 酒：**坐标兜底（"焊死坐标"）**——装酒缸的子关卡没加载时枚举不到活体，
            //     但表里的 x/y/z 就是它自己的坐标；只要这一处属于当前这张关卡图，就认它。
            //     2026-10-10 实机：站在村外 434 米外（那片子关卡没加载）时 SameMap=false，
            //     于是「导航」被当成"不在这片区域"拦下 —— 用户原话「直接焊死坐标不就完事了」。
            if (s.Kind == KindWine && s.Actor == null)
            {
                int srcMap = MapIdOfLevel(s.Level);
                if (srcMap > 0 && srcMap == MapBoundsProvider.CurrentMapId())
                {
                    s.CoordsUsable = true;
                    A11yLog.Info($"[RareMaterialOverview] 酒走坐标兜底（同图，子关卡没加载）: {s.Place} "
                                 + $"图[{s.Level}] 表坐标=({s.X:F0},{s.Y:F0},{s.Z:F0})");
                }
            }

            // ③ 不依赖活体的整章判据
            if (!s.Known && s.Kind == KindJar) ResolveJarStateMachine(s, world);
            if (!s.Known && (s.Kind == KindCollect || s.Kind == KindChest)) ResolvePersistentTable(s, world);

            // ③b 战场宝箱**强制改写**（2026-10-12 实机修，第二次才修对）：必须放在所有常规判据**之后**、
            //     且**不受 `s.Known` 约束**——这 4 个箱子在本图有活体，① 那条会先把 Known 置 true、
            //     Done=false（活体的 `InteractUnitStatePersistent` 恒为 1），于是"只在 !Known 时才判"的
            //     写法根本进不去（第一版就是这么白改的，用户实机回报"没变化"）。
            //   权威判据只有一个：**本轮回这只 boss 死了没有**（死亡单位台账）。与宝箱概览共用
            //     `ChestOverview.IsArenaLevel` / `ArenaChestDone`，不许各写一套。
            //   台账读不到（null）→ **不改写**：保留常规判据的保守结果（报未获取），
            //     绝不把"读不到"当"已拿到"（虚报已获取比漏报更坏）。
            if (s.Kind == KindChest && ChestOverview.IsArenaLevel(s.Level))
            {
                bool? dead = ChestOverview.ArenaChestDone(world, s.Level);
                if (dead.HasValue)
                {
                    s.Known = true;
                    s.Done = dead.Value;
                    s.Bought = s.Done ? 1 : 0;
                    A11yLog.Info($"[RareMaterialOverview] 战场宝箱按 boss 死亡台账判定（覆盖常规判据）: {s.Place} "
                                 + $"boss→{(dead.Value ? "已击败(箱可拿)" : "未击败")}");
                }
                else
                {
                    A11yLog.Warning($"[RareMaterialOverview] 战场宝箱的 boss 死亡台账读不到，"
                                    + $"保留常规判据结果: {s.Place} level={s.Level}");
                }
            }

            // ④ 任务阶段兜底（关卡里读不到状态的来源；单向事件记录，见 ResolveTaskStage）
            if (!s.Known) ResolveTaskStage(s);

            // ⑤ 背包只做日志核对，**永不改判据**（材料会被消耗/交出去，见 DiagnoseBag）
            DiagnoseBag(s);

            // 距离方位：活体在就按活体算；只有酒行允许按**表坐标**算（CoordsUsable = 同图）。
            // 其余来源没活体时一律不算——坐标是 pak 里的静态值，跨子关卡不可比
            // （ChestOverview 2026-09-25 实机踩坑：算出来的"4 米"会指向空地）。
            if (playerPos != null && (s.Actor != null || s.CoordsUsable))
            {
                try
                {
                    if (s.Actor != null)
                    {
                        var p = s.Actor.GetActorLocation();
                        s.X = p.X; s.Y = p.Y; s.Z = p.Z;   // 活体坐标优先（比表里的静态坐标新）
                    }
                    double dx = s.X - playerPos.Value.X, dy = s.Y - playerPos.Value.Y;
                    s.Distance = Math.Sqrt(dx * dx + dy * dy) / 100.0;
                    s.Azimuth = EnvironmentScanner.RecalcAzimuth(new FVector(s.X, s.Y, s.Z));
                }
                catch { }
            }
        }
        catch (Exception ex)
        {
            if (!_warnedLookup)
            {
                _warnedLookup = true;   // 只记一次，别刷屏
                A11yLog.Error($"[RareMaterialOverview] 状态读取异常（后续同类只记一次）: {ex.Message}");
            }
        }
    }

    /// <summary>采集点：`BUC_CollectionData.BeCollected`（2026-09-28 存档实证，见类型注释①）。
    /// **读不到采集组件时什么都不设**——不许退回交互状态口径（见类型注释①末尾：
    /// 蕴拾取物那个 `interactData.f1=1` 是默认值，谁都念"已获取"）。</summary>
    static void ResolveInteractLive(RareSource s, AActor a)
    {
        if (s.Kind == KindCollect)
        {
            var cd = BGU_DataUtil.GetReadOnlyData<BUC_CollectionData>(a);
            if (cd != null) SetCollected(s, cd.BeCollected);
            return;   // ★ 别在这里退回 BUC_InteractData：那不是采集物的判据
        }
        var d = BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(a);
        if (d == null) return;
        int state = (int)d.InteractUnitStatePersistent;
        int ag = d.ActionGroupIDPersistent;
        SetInteractState(s, state, ag);
    }

    /// <summary>采集物的已采标志 → 状态。</summary>
    static void SetCollected(RareSource s, bool collected)
    {
        s.Known = true;
        s.Done = collected;
        s.Bought = collected ? 1 : 0;
    }

    /// <summary>采集点 / 宝箱的兜底：存档持久表（整章都在，含没加载的地图）。
    /// **只读查询**：FindOrAllocBUCDataByGuid 会给没记录的目标凭空建一条 = 写存档，禁用。
    /// 采集物走 `BUCCollectionData.BeCollected`（全地图权威判据）；宝箱走交互状态。
    ///
    /// ★ 2026-11-05：采集行在这份记录里**没有** `BUCCollectionData` 时（蕴拾取物就是这种），
    /// 现在返回前**什么都不设**（Known 保持 false），把判定让给上面 ④ 的任务阶段；
    /// 原来会落到下面的 `SetInteractState`，等于拿交互状态判采集，见类型注释 ① 末段。
    ///
    /// ★ 2026-10-01：`FindBUCDataByGuid` 返回 false（表里没这条）时**算"未获取"**，不是"未知"。
    /// 理由：一周目开局游戏会把全游戏场景物预注册进存档，二周目重置后**只有进过的关卡才有记录**
    /// （实测：一周目第二回开篇档里第三~六回 171 个箱子全有记录；用户二周目实档第三回 54 个箱子
    /// 一条记录都没有）⇒ 没记录只可能是"这块地图本轮回没进过"，那当然**没拿**。
    /// 只有"持久表本身读不到"（`pes == null`、角色进度没就绪）才叫未知。</summary>
    static void ResolvePersistentTable(RareSource s, UObject? world)
    {
        if (world == null || string.IsNullOrEmpty(s.Guid)) return;
        var pes = BGU_DataUtil.GetGameInstanceReadonlyData<BIC_PersistentECSData, BIC_PersistentECSData>(world);
        if (pes == null) return;   // 表读不到 → 保持 Known=false（未知）
        // 表**整个是空的**（连内部 map 都没建起来）= 接口没就绪，不能据此说"没拿" → 保持未知。
        // 只有"表在、里面确实没这个 guid"才算"没进过这块地图"。
        if (pes.PersistentBUCData == null)
        {
            A11yLog.Warning($"[RareMaterialOverview] 场景物持久表是空的（PersistentBUCData == null），"
                            + $"本次按「状态未知」处理: {s.Place} item={s.ItemId}");
            return;
        }
        if (!pes.FindBUCDataByGuid(s.Guid, 0, out var buc) || buc == null)
        {
            SetNotObtained(s, "存档持久表里没这条记录（本轮回没进过这块地图）");
            return;
        }
        // ★ 2026-11-05 修（行蕴 3966 实机案情：包里明明有 1 个行蕴，菜单却念"未获取"）：
        //   采集行**只认 `BeCollected`**；这条记录里没有 `BUC_CollectionData` 就**什么都不设**，
        //   留给 ④ 任务阶段（1400004「行蕴」= Finished ⇒ 已获取）来判。
        //   原来这里顺手退回"交互状态"口径，把 Known=true / Done=false 钉死，④ 再也进不去 ——
        //   而蕴拾取物 `HFS_Tudipo_Yun_C` 身上偏偏只有 `BUC_InteractData`（`f1` 恒为 1，
        //   见类型注释 ① 末段，2026-09-28 就写死"不许退回这一支"），于是这一行永远念"未获取"。
        if (s.Kind == KindCollect)
        {
            if (buc.BUCCollectionData != null)
            {
                SetCollected(s, buc.BUCCollectionData.BeCollected);
            }
            else
            {
                A11yLog.Info($"[RareMaterialOverview] 采集点记录里没有 BUC_CollectionData（不是采集组件），"
                             + $"按类型注释①不拿交互状态当判据，留给任务阶段判: {s.Place} "
                             + $"item={s.ItemId} taskstage={s.TaskStage}");
            }
            return;
        }
        if (buc.BUCInteractData != null)
            SetInteractState(s, buc.BUCInteractData.InteractUnitStatePersistent, buc.BUCInteractData.ActionGroupIDPersistent);
        else
            SetNotObtained(s, "有记录但没有可判的字段");
    }

    /// <summary>确定地判成"未获取"（区别于"读不到 = 未知"）。
    /// 用在"没记录"这类**信息完整**的情况上：没记录 = 这件事本轮回没发生过 = 没拿到。</summary>
    static void SetNotObtained(RareSource s, string why)
    {
        s.Known = true;
        s.Done = false;
        s.Bought = 0;
        A11yLog.Info($"[RareMaterialOverview] 判为未获取（{why}）: {s.Place} item={s.ItemId} kind={s.Kind}");
    }

    /// <summary>破坏物的整章判据：场景物状态机。bOuterQuery 必须 false（true 会发 Spawn 事件）。
    /// 状态机里没这条记录 = 这个缸本轮回从没注册过 = **没砸**（不是"未知"）——
    /// 状态机进轮回会被清空重建（`BIS_StateMachineManager.cs:395-428` ↔ `:499-562`），
    /// 二周目只有进过的关卡才有记录（同一周目存档实测：一周目开篇档有全游戏的记录，二周目只有进过的）。</summary>
    static void ResolveJarStateMachine(RareSource s, UObject? world)
    {
        if (world == null || string.IsNullOrEmpty(s.Guid)) return;
        var smd = BGU_DataUtil.GetGameInstanceReadonlyData<IBIC_StateMachineData, BIC_StateMachineData>(world);
        if (smd == null) return;   // 状态机读不到 → 保持 Known=false（未知）
        if (!smd.GetCurrentSceneObjState(s.Guid, out var tags, bOuterQuery: false))
        {
            SetNotObtained(s, "状态机里没这条记录（本轮回没进过这块地图）");
            return;
        }
        s.Known = true;
        s.Done = tags.HasTag(BGW_FlowUtils.DestructionTag.State_CantGen_CantDrop);
        s.Bought = s.Done ? 1 : 0;
    }

    /// <summary>交互物持久状态 → 已获取。判据 = <c>state == AfterInactive(3)</c> **或** 交互组等于该容器的
    /// "已开组"（`ChestOverview.InteractDone`，与宝箱概览共用同一份口径）。
    /// <para><b>2026-10-12 订正</b>：原来只认 <c>state == 3</c>。`1` 确实不能单独算"已开"
    /// （它是 `OnSendUpdateInteractGroup` 写的"此刻这个交互组不可交互"默认桶，玩家什么都不做就会出现，
    /// 见类型注释 ①b），但**"换交互组"型容器开完恰恰是 `state` 落 1 + 交互组换掉**
    /// （棺材那类，见 `ChestOverview.DoneByAg`）——只认 3 会让它们漏报已开。
    /// 现在两个凭据都看：`state==3`（主流写法）或 `ag==已开组`（例外表里逐条带证据的那些）。</para>
    /// <para><paramref name="ag"/> = <c>ActionGroupIDPersistent</c>；`InteractDone` 内部对
    /// 不在例外表里的 guid 只看 `state==3`，所以主流容器行为一字未变。</para></summary>
    static void SetInteractState(RareSource s, int state, int ag)
    {
        s.Known = true;
        s.Done = ChestOverview.InteractDone(s.Guid, state, ag);
        s.Bought = s.Done ? 1 : 0;
        if (ChestOverview.IsAgContainer(s.Guid))
            A11yLog.Info($"[RareMaterialOverview] 换组型容器判据: {s.Place} state={state} ag={ag} "
                         + $"→ {(s.Done ? "已获取" : "未获取")}");
    }

    // ── 酒（world pickups，永久解锁）────────────────────────────────
    // 这是全文件**唯一**拿"包里有什么"当判据的地方，而且拿的不是数量、是**解锁名单**：
    //   `GSG.GamePlayer.Bag.WineList`（`DSRoleBag.WineList` → `RoleWineWrapperList`，
    //   每条 RoleWine = {WineId, Uid, ItemList(泡酒物栏位)}，见 CommB1\DSRoleBag.cs:74、
    //   CommB1\DSRoleWine.cs）。酒在本作里是**永久解锁**：拿到就进这份名单，进轮回也不清
    //   （`PlayerBag.AddWine`/`AddRoleWine` 只按系列去重，`IsWineSeriesExist` 保证一个系列只有一件），
    //   和"材料会被消耗、数量会掉回 0"（类型注释 ⑥）完全是两回事。
    //
    // 为什么**按系列**判而不是按 id：酒品升阶会把这件酒**换成**同系列的下一阶
    //   （WineDesc：`f4` = 升到的下一件；2010 羔儿酿 f2=3000 f4=2008 干和烧 —— 升完之后
    //   包里就只剩 2008 了）。只比 id 会把"已经升阶"的人误报成未获取，所以走游戏自己的
    //   `GameDBRuntime.GetWineSeriesId`（= WineDesc.f2）。
    //
    // 为什么不用场景物状态机：这 6 个酒生成器（`BP_JiuSpawner_*_C_1`）在手上所有存档里
    //   （拿了酒的、没拿的、第一轮回的、第二轮回的）一律停在
    //   `B1.SceneObj.Trigger.State_UnTriggered`，状态机根本不反映"拿没拿"。
    //
    // 读不到酒名单 → 什么都不设（菜单念「酒列表没读到」），**不许**猜。

    static Dictionary<int, int>? _wineSeries;
    static bool _warnedWine;

    /// <summary>这件酒属于哪一条升阶线（`WineDesc.f2`）。读不到返回 0（调用方只比 id）。</summary>
    static int WineSeries(int wineId)
    {
        if (wineId <= 0) return 0;
        _wineSeries ??= new Dictionary<int, int>();
        if (_wineSeries.TryGetValue(wineId, out int cached)) return cached;
        int series = 0;
        try { series = GameDBRuntime.GetWineSeriesId(wineId); }
        catch { series = 0; }
        _wineSeries[wineId] = series;
        return series;
    }

    /// <summary>这一处的子关卡名（表中第 6 列）属于哪张关卡图（`areas.json` 的 code 前缀匹配；判不出 = 0）。
    /// 只给酒行的坐标兜底用（见 <see cref="RareSource.CoordsUsable"/>）。名字是固定的，按字符串缓存。</summary>
    static int MapIdOfLevel(string level)
    {
        if (string.IsNullOrEmpty(level)) return 0;
        _levelMapId ??= new Dictionary<string, int>();
        if (_levelMapId.TryGetValue(level, out int cached)) return cached;
        int id = 0;
        try { id = AreasData.MapIdFromMapName(level); }
        catch { id = 0; }
        if (id < 0) id = 0;
        _levelMapId[level] = id;
        return id;
    }

    static Dictionary<string, int>? _levelMapId;

    /// <summary>酒：背包酒列表里有这件酒（或同系列的任一阶）就算拿到了。见上面那段说明。</summary>
    static void ResolveWineBag(RareSource s)
    {
        try
        {
            var bag = GSG.GamePlayer?.Bag;
            if (bag == null) return;                 // 玩家还没就绪 → 保持未知
            var list = bag.WineList.Protobuf;        // RepeatedField<RoleWine>：只读遍历，不建 UI 镜像
            if (list == null) return;

            int target = WineSeries(s.ItemId);
            var ids = new List<int>(list.Count);
            for (int i = 0; i < list.Count; i++)
            {
                var w = list[i];
                if (w == null || w.WineId <= 0) continue;
                ids.Add(w.WineId);
            }
            bool got = false;
            foreach (int id in ids)
            {
                if (id == s.ItemId) { got = true; break; }
                if (target > 0 && WineSeries(id) == target) { got = true; break; }
            }
            s.Known = true;
            s.Done = got;
            s.Bought = got ? 1 : 0;
            A11yLog.Info($"[RareMaterialOverview] 酒按背包酒列表判定: {s.Place} item={s.ItemId} "
                         + $"系列{target} 名单[{string.Join(",", ids)}] → {(got ? "已获取" : "未获取")}");
        }
        catch (Exception ex)
        {
            if (!_warnedWine)
            {
                _warnedWine = true;   // 只记一次，别刷屏
                A11yLog.Error($"[RareMaterialOverview] 酒列表读取异常（后续同类只记一次）: {ex.Message}");
            }
        }
    }

    // ── 酒食（泡酒物）：判据 = 行囊道具列表 ─────────────────────────
    // 全文件**第二个**拿"包里有什么"当判据的地方（第一个是酒的解锁名单，见 ResolveWineBag），
    // 也是唯一一个直接按"数量 >= 1"判的地方。凭什么可以（材料就不行，见类型注释 ⑥）：
    //   ① 酒食**不会被消耗**：不进打造/升级配方，也不用交任务（区别于架海筋、通天角、五蕴那类）；
    //   ② 装备到酒槽上**不会把它从道具列表挪走**：2026-10-11 解密本机存档 `ArchiveSaveFile.3.sav`
    //      实证 —— `RoleBag` 字段 2（道具列表）里有 15 件酒食，其中正装在龙膏 2012 那 4 个槽上的
    //      龟泪/清虚道果/虎舍利/蜂山石髓**照样都在**，虎舍利还是 2 份（`RoleBag` 字段 5 = 酒列表）；
    //   ③ 因此"有记录"只前进不回头，不会出现"一会儿已获取、一会儿又没获取"的仪表跳动。
    // 判据口径：**`Num >= 1` 就算拿到**（处数口径 —— 一件酒食在清单里就一行，第 2 层那一行
    // 说的是"这一处来源"，不是"第几份"）。
    // 份数口径（2026-11-06 加）：只在**菜单第 1 层那一行**额外报「已获取N个，还差M个」，
    // 见 WineFoodCount —— 12 款酒食能存 3 份（胆中珠 2323 就是用户点名的那件）。
    // 列表在、没这条 = **确定没拿到**（不是"未知"）；角色数据读不到 = 未知（保持 Known=false）。

    /// <summary>酒食：行囊道具列表里有这件东西（`Num >= 1`）就算拿到。见上面那段说明。</summary>
    static void ResolveBag(RareSource s)
    {
        var bag = Bag();
        if (bag == null) return;   // 玩家还没就绪 → 保持 Known=false（菜单念"状态未知"）
        int num = 0;
        bag.TryGetValue(s.ItemId, out num);
        s.Known = true;
        s.Done = num >= 1;
        s.Bought = s.Done ? 1 : 0;
        // 这一行同时就是 §4.7 要的"该 id 在行囊里的数量"日志（日后对账用）；
        // 2026-11-06 起带上**上限**（12 款酒食能存 3 份，菜单第 1 层要报"还差几个"）
        A11yLog.Info($"[RareMaterialOverview] 酒食按行囊道具列表判定: item={s.ItemId} {s.ItemName} "
                     + $"行囊数量={num} 上限{ItemCap.Get(s.ItemId)} → {(s.Done ? "已获取" : "未获取")}");
    }

    /// <summary>是不是**酒食（泡酒物）**——酒与酒食这批 id 里 2301~2329 那一段。
    /// 只有这一段参与"按件计数"（酒 2001~2024 是系列永久解锁，一件就是一件，数份数没意义）。</summary>
    public static bool IsWineFoodItem(int id) => id >= 2301 && id <= 2329;

    /// <summary>酒食的**份数 + 上限**（2026-11-06 加，用户口径「酒类概览那个也要弄」：
    /// 胆中珠这类能拿 3 个，只拿到 1 个时要念「已获取1个，还差2个」）。
    /// <para>份数直接取 <see cref="Bag"/> 快照里的 `Num`（`ResolveBag` 已经在读，不新增读取路径）；
    /// 上限取 <see cref="ItemCap"/>（`ItemDesc.CarryMax`：12 款是 3、其余 17 款是 1）。
    /// `Known = false` = 行囊还没读到 → 调用方必须念「状态未知」，**不许**当成 0 份。</para>
    /// <para>**只用在第 1 层那一行**（"这一件拿了几个"）；第 2 层一行就是"一处来源"（宝箱/货架/采集点），
    /// 那里说"还差2个"会指错地方，一字不动。</para></summary>
    public static (int Copies, int Cap, bool Known) WineFoodCount(int itemId)
    {
        // 和 Summary/BuildResolved 一个规矩：**每趟重读**，别吃上一趟的背包快照
        // （刚捡到的酒食回到菜单要立刻算数；这个分支不经过 Summary，得自己清）
        _bag = null;
        var bag = Bag();
        int cap = ItemCap.Get(itemId);
        if (bag == null) return (0, cap, false);
        bag.TryGetValue(itemId, out int num);
        if (num < 0) num = 0;
        return (num, cap, true);
    }

    // ── 背包（RoleCs.Bag.ItemList）—— 材料只给日志看（见类型注释 ⑥）；**酒食是判据**（ResolveBag）──
    // 快照按"一趟菜单"缓存：MaterialsInChapter / Summary / BuildResolved 开头各 ResetSnapshots() 一次，
    // 所以刚捡到的东西回到菜单立刻算数，又不会每行都去翻一遍 role。
    // ★ 酒的解锁名单不走这里（那是判据，见 ResolveWineBag），别把两件事混了。

    static Dictionary<int, int>? _bag;
    static bool _warnedBag;

    // ── 任务阶段（RoleCs.Task.QuestList）—— 单向事件记录（见类型注释 ⑤）──────
    // 游戏自己的任务阶段表，跨回目、跨子关卡一直留着：`Finished` = 那件事已经发生过。
    // 行蕴这类"材料会被交出去"的来源，靠它才判得准。

    static Dictionary<int, int>? _quests;
    static bool _warnedQuest;

    // ── 影神图（RoleCs.Collection.MonsterCollectionList）─────────
    // 游戏自己的"这只我打过"台账：条目存在 + CollectionStage >= 1 = 至少击杀过一次。
    // 依据（反编译 CsB1.CSRpc）：HandleActorKillUnitReq → PushCardStoryStage(Story1 = 1)；
    // HandleActorUnitEncounterReq → PushCardStoryStage(FirstSight = 0)；PlayerCollection.
    // UpdateCardStory 只升不降。**注意语义是"曾经打死过"**，不是"本轮回还活着"。

    static Dictionary<int, int>? _journal;
    static bool _warnedJournal;

    /// <summary>重置本趟菜单用的快照（背包 + 任务阶段 + 影神图）。</summary>
    static void ResetSnapshots()
    {
        _bag = null;
        _quests = null;
        _journal = null;
    }

    /// <summary>影神图快照：卡片 id → CollectionStage（-1 = 条目在但没读到阶段）。
    /// null = 读不到（不在游戏里 / 角色进度没就绪），失败**不缓存**。</summary>
    static Dictionary<int, int>? Journal()
    {
        if (_journal != null) return _journal;
        try
        {
            var ctrl = WkUtils.GetPlayerController();
            if (ctrl == null) return null;
            var role = BGU_DataUtil.GetReadOnlyData<BPC_PlayerRoleData>(ctrl);
            var col = role?.RoleData?.RoleCs?.Collection;
            var list = col?.MonsterCollectionList;
            if (list == null) return null;
            var d = new Dictionary<int, int>(list.Count);
            for (int i = 0; i < list.Count; i++)
            {
                var m = list[i];
                if (m == null || m.Id <= 0) continue;
                var st = m.StoryStatus;
                d[m.Id] = st != null ? (int)st.CollectionStage : -1;
            }
            _journal = d;
            A11yLog.Info($"[RareMaterialOverview] 影神图快照: {d.Count} 条");
            return d;
        }
        catch (Exception ex)
        {
            if (!_warnedJournal)
            {
                _warnedJournal = true;
                A11yLog.Error($"[RareMaterialOverview] 影神图读取异常（后续同类只记一次）: {ex.Message}");
            }
            return null;
        }
    }

    /// <summary>影神图里"这只曾经被打死过"吗 —— **只用来生成说明文字，永不判本轮回已获取**
    /// （2026-10-01 从判据降级为说明，理由见 <see cref="ResolveBoss"/>）。
    /// 判据：条目在且 `CollectionStage >= 1`（`ResB1.ECollectionStage.Story1` = 至少击杀过一次；
    /// 写入点 `b1ui-all.cs:162184` `HandleActorKillUnitReq`，单调性 `:215618` 只升不降）。
    /// 返回 false 也表示"没读到"——因为调用方只拿它补一句"历史：击败过"，读不到就别提。</summary>
    static bool ResolveBossHistory(RareSource s)
    {
        if (s.CardId <= 0) return false;
        var j = Journal();
        if (j == null) return false;
        if (!j.TryGetValue(s.CardId, out int stage)) return false;
        return stage >= 1;
    }

    /// <summary>背包快照：物品id → 数量。null = 没读到（不在游戏里 / 角色进度没就绪）。
    /// 失败**不缓存**，下次再试。
    /// <para><b>两个用途</b>：① 材料行只喂 <see cref="DiagnoseBag"/> 的日志（见类型注释 ⑥）；
    /// ② **酒食行（kind=bag）是判据本体**（<see cref="ResolveBag"/>，2026-10-11 存档实证）。</para></summary>
    static Dictionary<int, int>? Bag()
    {
        if (_bag != null) return _bag;
        try
        {
            var ctrl = WkUtils.GetPlayerController();
            if (ctrl == null) return null;
            var role = BGU_DataUtil.GetReadOnlyData<BPC_PlayerRoleData>(ctrl);
            var bag = role?.RoleData?.RoleCs?.Bag;
            if (bag == null) return null;
            var list = bag.ItemList;   // ReadOnlyRoleItemList：Count + this[i]{ItemId,Num}
            if (list == null) return null;
            var d = new Dictionary<int, int>(list.Count);
            for (int i = 0; i < list.Count; i++)
            {
                var it = list[i];
                if (it != null && it.ItemId > 0) d[it.ItemId] = it.Num;
            }
            _bag = d;
            A11yLog.Info($"[RareMaterialOverview] 背包快照: {d.Count} 种物品");
            return d;
        }
        catch (Exception ex)
        {
            if (!_warnedBag)
            {
                _warnedBag = true;   // 只记一次，别刷屏
                A11yLog.Error($"[RareMaterialOverview] 背包读取异常（后续同类只记一次）: {ex.Message}");
            }
            return null;
        }
    }

    /// <summary>任务阶段快照：阶段 id → `QuestStage`（-1 = 条目在但没读到阶段）。
    /// null = 读不到（不在游戏里 / 角色进度没就绪 / 没有任务表），失败**不缓存**。</summary>
    static Dictionary<int, int>? Quests()
    {
        if (_quests != null) return _quests;
        try
        {
            var ctrl = WkUtils.GetPlayerController();
            if (ctrl == null) return null;
            var role = BGU_DataUtil.GetReadOnlyData<BPC_PlayerRoleData>(ctrl);
            var task = role?.RoleData?.RoleCs?.Task;
            var list = task?.QuestList;   // ReadOnlyRoleTask.QuestList：Count + this[i]{Id, Stage}
            if (list == null) return null;
            var d = new Dictionary<int, int>(list.Count);
            for (int i = 0; i < list.Count; i++)
            {
                var q = list[i];
                if (q == null || q.Id <= 0) continue;
                d[q.Id] = (int)q.Stage;
            }
            _quests = d;
            A11yLog.Info($"[RareMaterialOverview] 任务阶段快照: {d.Count} 条");
            return d;
        }
        catch (Exception ex)
        {
            if (!_warnedQuest)
            {
                _warnedQuest = true;   // 只记一次，别刷屏
                A11yLog.Error($"[RareMaterialOverview] 任务阶段读取异常（后续同类只记一次）: {ex.Message}");
            }
            return null;
        }
    }

    /// <summary>`ResB1.QuestStage` 的数值（枚举本身在 Protobuf.RunTime.dll，名字与取值见类型注释 ⑤）。
    /// 这里用字面量比对：枚举只在 tsv 这一列出现，写成常量免得跟 protobuf 生成的类型名绑死。</summary>
    const int QuestStageDefault = 0;
    const int QuestStageActivated = 1;
    const int QuestStageFinished = 2;

    /// <summary>任务阶段判据（见类型注释 ⑤）：只对 tsv 第 18 列填了阶段 id 的行生效。
    /// 这是**单向事件记录**——材料被消耗/交出去都不会把它变回去，所以不会出现"一会儿已获取、
    /// 一会儿又没获取"。语义（本档实证：1400001/1400003/1400004 = Finished、1400005 不在表里）：
    /// ① `Finished` ⇒ 已获取；② 表里有但停在 `Activated`/`Default` ⇒ 未获取；
    /// ③ **表里压根没这条** ⇒ 这个阶段从没激活过 ⇒ 未获取（依据同 boss 状态机那一支）；
    /// ④ 任务表读不到 ⇒ 什么都不设（菜单念「状态未知」，**不许**猜）。</summary>
    static void ResolveTaskStage(RareSource s)
    {
        if (s.TaskStage <= 0) return;
        var quests = Quests();
        if (quests == null) return;
        if (quests.TryGetValue(s.TaskStage, out int stage))
        {
            s.Known = true;
            s.Done = stage == QuestStageFinished;
            s.Bought = s.Done ? 1 : 0;
            string st = stage == QuestStageFinished ? "已完成"
                      : stage == QuestStageActivated ? "已激活未完成"
                      : stage == QuestStageDefault ? "未激活" : ("未知" + stage);
            A11yLog.Info($"[RareMaterialOverview] 按任务阶段判状态: {s.Place} item={s.ItemId} "
                         + $"stage={s.TaskStage} state={stage}({st}) → {(s.Done ? "已获取" : "未获取")}");
        }
        else
        {
            s.Known = true;   // 任务表里没这个阶段 = 从没激活过 = 这个世界拾取物还没被拿
            s.Done = false;
            s.Bought = 0;
            A11yLog.Info($"[RareMaterialOverview] 任务阶段没有记录，按未获取处理: {s.Place} "
                         + $"item={s.ItemId} stage={s.TaskStage}");
        }
    }

    /// <summary>背包核对 —— **只写日志，永不改判据**（见类型注释 ⑥）。
    /// 材料会被打造/升级消耗，任务道具会被交出去，所以"现在包里剩几个"**不能**用来判断
    /// "这一处拿过没有"：拿它当判据就会出现"一会儿已获取、一会儿又没获取"。
    /// 这里只在"这行判成未获取/未知、而包里却有这件材料"时记一条 Info —— 这是排查
    /// "boss 键认错了人 / 判据漏了一条路"的线索，**不参与计数**。</summary>
    static void DiagnoseBag(RareSource s)
    {
        if (s.Done) return;                 // 已经判成已获取了，没什么好核对的
        var bag = Bag();
        if (bag == null) return;
        if (!bag.TryGetValue(s.ItemId, out int num) || num <= 0) return;
        A11yLog.Info($"[RareMaterialOverview] 背包核对（仅供参考，不作判据）: {s.Place} "
                     + $"item={s.ItemId} 现在包里有{num}个 kind={s.Kind} "
                     + $"{(s.OnlySource ? "全区只此一处来源" : "")} "
                     + "—— 材料会被消耗/交出，数量说明不了这一处拿没拿");
    }

    /// <summary>商店：**先问货架还剩几份**（本周目口径），读不到再退回终身购买记录（会警告）。
    ///
    /// 为什么要换（2026-10-01）：`RoleShop.BuyRecords[].Num` 是**终身累计**
    /// （`b1ui-all.cs:214330-214347` `FindOrInsertBuyRecord(...).Num += BuyNum`，只加不减），
    /// 而进轮回时 `PlayerShop.NewGamePlusClearRoleData()` 只按 `ShopItemDesc.NewGameResetType`
    /// 删/藏货架条目（`:214446-214478`），**一个字节都没碰 BuyRecords**；
    /// "删除"类商品二周目还会 `StoreNum = AddGoodsNum` 重新上架（`:214275-214287`）
    /// ⇒ 上周目买满的东西本周目又能买，旧口径仍报「已获取」= 虚报。
    ///
    /// `ShopItem.StoreNum` = **这个货位此刻还剩几份**，扣减点就是买的那一刻
    /// （`b1ui-all.cs:214357-214365`：`if (shopItem.StoreNum < BuyNum) return ErrClientShopItemNotEnough;
    /// shopItem.StoreNum -= BuyNum;`）。对玩家来说"还能不能买"就是它。
    /// tsv 里限购 N 写了 N 行，第 i 行"本周目已买"的判据 = 本周目已买份数 >= i。
    ///
    /// <para><b>2026-11-05 修（用户实机报告，细金线）</b>：`StoreNum` 是**每座店各自一格**
    /// （`ReadStoreNum` 用 `ShopId == ShopGroup` 精确命中，就是为此），所以"第 i 行 = 第 i 份"只能
    /// 在**同一座店**内部数。原来的序号是跨店数的（键里没有商店组），于是"五座店各卖一份"
    /// 被当成"一家店卖五份"：用户在盘丝岭、隐·紫云山各买一份（两家货架都剩 0）后，
    /// 紫云山那行按 `已买1 >= 第2行` 算成「未获取」，概览一直虚报「细金线 8/9、还差 1 处」，
    /// 用户照它跑过去，店里念的是「已售罄」。现在序号按商店组分开，每行只看本店货架：
    /// 货架剩 0（本店卖空）⇒ 这一处已获取；剩 > 0 ⇒ 未获取。</para></summary>
    static void ResolveShop(RareSource s)
    {
        int stock = ReadStoreNum(s);              // -1 = 读不到
        int num = ReadBoughtCount(s.GoodsId);     // 终身累计；-1 = 读不到
        s.Owned = num;
        s.Stock = stock;
        if (stock >= 0)
        {
            s.Known = true;
            int boughtThisRun = s.Limit > 0
                ? Math.Max(0, s.Limit - stock)
                : (stock <= 0 ? Math.Max(1, s.Ordinal) : 0);
            bool got = boughtThisRun >= Math.Max(1, s.Ordinal);
            s.Done = got;
            s.Bought = got ? 1 : 0;
            A11yLog.Info($"[RareMaterialOverview] 商店按货架判定: {s.Place} goods={s.GoodsId} 限购{s.Limit} "
                         + $"店{s.ShopGroup} 货架剩{stock} → 本店本周目已买{boughtThisRun}，"
                         + $"本店第{s.Ordinal}行={(got ? "已获取" : "未获取")}"
                         + $"（终身累计 {num}）");
            return;
        }
        if (num < 0) { s.Known = false; return; }   // 货架 + 购买记录都读不到 → 未知
        s.Known = true;
        bool fallback = num >= Math.Max(1, s.Ordinal);
        s.Done = fallback;
        s.Bought = fallback ? 1 : 0;
        A11yLog.Warning($"[RareMaterialOverview] 货架条目读不到，退回**终身**购买记录判定（二周目可能虚报）: "
                        + $"{s.Place} goods={s.GoodsId} 累计={num}");
    }

    /// <summary>本周目这个货位还剩几份（`RoleShop.ShopList[*].ItemList[*].StoreNum` 里
    /// `ShopItem.Id == goodsId` 的那一条）。-1 = 货架上没有这条（没逛过店 / 已经下架 / 字段没对上）。
    ///
    /// 两趟查：**先按 `ShopId == s.ShopGroup` 精确命中那一座店**（同一商品可能在几座土地庙各有一行，
    /// 各自有自己的库存 —— 细金线 993953 就是这种），找不到再全局扫一遍兜底。
    /// 只读，不写。</summary>
    static int ReadStoreNum(RareSource s)
    {
        int goodsId = s.GoodsId;
        if (goodsId <= 0) return -1;
        try
        {
            var ctrl = WkUtils.GetPlayerController();
            if (ctrl == null) return -1;
            var role = BGU_DataUtil.GetReadOnlyData<BPC_PlayerRoleData>(ctrl);
            var shop = role?.RoleData?.RoleCs?.Shop;
            if (shop == null) return -1;
            var shops = shop.ShopList;
            if (s.ShopGroup > 0)
            {
                for (int i = 0; i < shops.Count; i++)
                {
                    var one = shops[i];
                    if (one == null || one.ShopId != s.ShopGroup) continue;
                    var items = one.ItemList;   // 不抽成带类型参数的小函数：ReadOnlyShopOne 在 CommB1，本文件没引那个命名空间
                    for (int j = 0; j < items.Count; j++)
                    {
                        var it = items[j];
                        if (it != null && it.Id == goodsId) return it.StoreNum;
                    }
                }
            }
            for (int i = 0; i < shops.Count; i++)
            {
                var one = shops[i];
                if (one == null) continue;
                var items = one.ItemList;
                for (int j = 0; j < items.Count; j++)
                {
                    var it = items[j];
                    if (it != null && it.Id == goodsId) return it.StoreNum;
                }
            }
            return -1;
        }
        catch (Exception ex)
        {
            if (!_warnedShop)
            {
                _warnedShop = true;
                A11yLog.Error($"[RareMaterialOverview] 货架读取异常（后续同类只记一次）: {ex.Message}");
            }
            return -1;
        }
    }

    /// <summary>某商品买过几个；-1 = 没读到（角色进度还没就绪 / 不在游戏里）。
    /// 取 role 的写法与 MeditationOverview.ReadUsedIds 同源。</summary>
    static int ReadBoughtCount(int goodsId)
    {
        if (goodsId <= 0) return -1;
        try
        {
            var ctrl = WkUtils.GetPlayerController();
            if (ctrl == null) return -1;
            var role = BGU_DataUtil.GetReadOnlyData<BPC_PlayerRoleData>(ctrl);
            var shop = role?.RoleData?.RoleCs?.Shop;
            if (shop == null) return -1;
            var recs = shop.BuyRecords;
            for (int i = 0; i < recs.Count; i++)
            {
                var r = recs[i];
                if (r != null && r.Id == goodsId) return r.Num;
            }
            return 0;   // 读到了名单，但没这条记录 = 没买过
        }
        catch (Exception ex)
        {
            if (!_warnedShop)
            {
                _warnedShop = true;   // 只记一次，别刷屏
                A11yLog.Error($"[RareMaterialOverview] 商店购买记录读取异常（后续同类只记一次）: {ex.Message}");
            }
            return -1;
        }
    }

    /// <summary>只写在场景物状态机里、死亡单位台账**永远没有**的 boss 键。
    /// 2026-10-14：语料 106 份存档实测，这两个键在那一轮回之前**每一份**都不存在，
    /// 从它自己那档起恒为 `Performer.State_Completed`，而影神图卡（602007 / 602003）
    /// 就在同一个窗口由 0 翻 1 ⇒ 是真·击杀翻转，不是"非等待型演员一出生就 Completed"：
    ///   UGuid.BYS.HMS.02   花果山·石子（关卡 BYS_Monster_heimoshou；`.01` 是先前那次见面）
    ///   UGuid.BYS.TangLang 花果山·碧臂螂（关卡 BYS_Monster_Tanglang）
    /// 这两只 boss 是场景物演员，游戏不给它们写 `DeadUnitData`，所以台账那句
    /// 「表里没这个键 = 默认活着」对它们没有意义，必须让 ② 状态机兜底接管。
    /// **不许**把摆放位 guid 混进来：TAMER 演员是非等待型，一出生就是 Completed
    /// （用户存档实测：燧先锋的摆放位 guid 已是 Completed，而那只 boss 本轮回根本没打过）。
    /// 键的来路见 tools\gen-rare-materials.ps1 的 $bossStateKey 注释。</summary>
    static readonly HashSet<string> SmOnlyBossKeys = new(StringComparer.Ordinal)
    {
        "UGuid.BYS.HMS.02",     // 石子
        "UGuid.BYS.TangLang",   // 碧臂螂
    };

    /// <summary>**一只 boss 有几个摆放实例、各自单独记账**的那几族：值 = 除主键之外的其余实例键。
    /// 判定改成「**任意一个死了** = 本轮回已击败」——打死其中一只就算打过（材料从那只掉，
    /// 图鉴 / 成就也只要求打 1 只）。
    ///
    /// 2026-11-19 实机实证（用户报「花果山·毒统领 明明打过，概览说本轮回未击败」）：
    ///   用户存档 `DeadUnitData` 里**只有 `UGuid.BYS.Shitongling.04`**，没有 `.01`；
    ///   `GetActorAliveState` 对"表里没有的键"一律回答活着 ⇒ 查 `.01` 必然判「未击败」。
    ///   当初 tsv 只写 `.01` 是因为语料那一档把 `.01`~`.04` 一起加进了台账（`tools\gen-rare-materials.ps1`
    ///   的 $bossStateKey 注释："`.01` 只是代表"）——**那句"一起翻"不成立**：杀一只只写一只。
    ///   同一份存档里 58 条带 `UGuid.*` 键的 boss 行逐条核过，压在"没死的实例"上的**只有毒统领这一条**
    ///   （碧臂螂那条走 <see cref="SmOnlyBossKeys"/> 状态机兜底，本来就判对）。
    ///   tsv 那一行**保持 `.01` 不动**，改由本表兜住：以后重跑生成脚本也不会把这个修复冲掉。</summary>
    static readonly Dictionary<string, string[]> BossKeysAnyOf = new(StringComparer.Ordinal)
    {
        // 花果山·毒统领（细金线 3953）：四只同名头目，四个摆放实例各记各的键
        ["UGuid.BYS.Shitongling.01"] = new[]
        {
            "UGuid.BYS.Shitongling.02",
            "UGuid.BYS.Shitongling.03",
            "UGuid.BYS.Shitongling.04",
        },
    };

    /// <summary>boss：「**这一轮回**打没打过」的权威判据是游戏自己的**死亡单位台账**
    /// （`EnvironmentScanner.IsUnitDead` → 存档 `LevelArchiveBaseData.DeadUnitData`），
    /// 它进轮回整表重建 ⇒ 按本轮回。tsv 的 guid 列就是那个 `UGuid.<图>.<代号>` 场景物键
    /// （27 条带键的行已逐条在成品存档里核到：键同时存在于状态机与死亡台账）。
    ///
    /// 优先级（2026-10-01 重写）：
    ///   ① 有键 → 问死亡台账：死了 = 本轮回已击败；活着 = 本轮回未击败。**这是终审**——
    ///      例外只有 <see cref="SmOnlyBossKeys"/> 里那几个"游戏压根不写台账"的场景物键；
    ///      同一只 boss 有几个摆放实例的（<see cref="BossKeysAnyOf"/>），任意一个死了就算打过。
    ///   ② 台账读不到（世界没就绪/接口异常）→ 退回场景物状态机的
    ///      `Performer.State_Completed`/`State_Waiting`（有键且状态机有记录时才有意义）。
    ///   ③ 两者都拿不到 → 问影神图，但**只用来生成"历史上击败过"的说明**，
    ///      `Known` 仍为 false（菜单念「本轮回状态未知（历史：击败过）」）。
    ///
    /// ★★ 为什么必须弃用影神图当判据（2026-10-01 实证）：
    ///   影神图 `RoleCs.Collection.MonsterCollectionList[].StoryStatus.CollectionStage` 跨轮回保留
    ///   （轮回清理函数 `PlayerDataMgr.Actor.NewGamePlusClear()`，`b1ui-all.cs:213536-213547`
    ///   的名单里**没有** Collection；清卡是另一个函数 `:215789-215792`），语义是"**曾经**打死过"。
    ///   二周目 boss 复活后它仍然记着 ⇒ 开局就把上周目打过的 boss 全报「已击败」。
    ///   用户实机日志实锤：二周目第二回，`boss 按影神图判为已击败: 蝜蝂 card=213001 stage=1`
    ///   → 「通天角 1/1」；而同一份存档的死亡台账里**没有蝜蝂**（本轮回确实没打）。
    ///   旧版还有第二个问题：`Performer.State_Completed` **结构性不可靠**——
    ///   `BUS_PerformerComp.cs:173` `InitialState = 等待型 ? Waiting : Completed`，
    ///   非等待型演员**一出生就是 Completed**。所以它只配当兜底，不配当主判据。
    ///
    /// 另外：状态机进轮回会被清空重建（`BIS_StateMachineManager.cs:395-428` ↔ `:499-562`），
    /// 二周目只有进过的关卡才有记录 —— 所以"有键但状态机没记录"在二周目是常态，**不能**当成
    /// "这个 boss 从没注册过 = 没打过"（旧注释就是这么写的），必须转去问死亡台账。</summary>
    static void ResolveBoss(RareSource s, UObject? world)
    {
        s.Known = false;
        s.Done = false;
        s.Bought = 0;
        s.HistoryBeaten = false;
        if (world == null) return;
        try
        {
            // ① 死亡单位台账（权威，按本轮回）
            bool? dead = null;
            string hitKey = "";
            if (!string.IsNullOrEmpty(s.Guid))
            {
                dead = EnvironmentScanner.IsUnitDead(world, s.Guid);
                // 同一只 boss 有几个摆放实例时（见 BossKeysAnyOf）：任意一个死了就算打过。
                // 只在"主键说活着"时多问几个键；主键已死不必再问。
                if (dead == false && BossKeysAnyOf.TryGetValue(s.Guid, out var altKeys))
                {
                    foreach (var alt in altKeys)
                    {
                        if (EnvironmentScanner.IsUnitDead(world, alt) == true)
                        {
                            dead = true;
                            hitKey = alt;
                            break;
                        }
                    }
                }
            }
            // 台账"说活着"对场景物键是假信号（表里没这个键就默认活着；见 SmOnlyBossKeys），
            // 那几个键必须交给 ② 状态机去判。
            bool ledgerFinal = dead.HasValue && (dead.Value || !SmOnlyBossKeys.Contains(s.Guid));
            if (ledgerFinal)
            {
                bool isDead = dead.GetValueOrDefault();
                s.Known = true;
                s.Done = isDead;
                s.Bought = isDead ? 1 : 0;
                A11yLog.Info($"[RareMaterialOverview] boss 按死亡台账判定: {s.Place} id={s.Guid} "
                             + (string.IsNullOrEmpty(hitKey) ? "" : $"命中实例={hitKey} ")
                             + $"→ {(s.Done ? "本轮回已击败" : "本轮回未击败")}");
                // 台账说没死，就别再拿影神图往上贴金了；死了才顺手记一句历史
                if (s.Done) s.HistoryBeaten = true;
                return;
            }

            // ② 兜底：场景物状态机（台账读不到时走；SmOnlyBossKeys 那几个键台账只会说"活着"，也走这里）
            if (!string.IsNullOrEmpty(s.Guid))
            {
                var smd = BGU_DataUtil.GetGameInstanceReadonlyData<IBIC_StateMachineData, BIC_StateMachineData>(world);
                if (smd != null && smd.GetCurrentSceneObjState(s.Guid, out var tags, bOuterQuery: false))
                {
                    if (tags.HasTag(BGW_FlowUtils.PerformerTag.State_Completed))
                    {
                        s.Known = true; s.Done = true; s.Bought = 1;
                        A11yLog.Info($"[RareMaterialOverview] boss 按状态机兜底判为已击败: {s.Place} id={s.Guid}");
                        return;
                    }
                    if (tags.HasTag(BGW_FlowUtils.PerformerTag.State_Waiting))
                    {
                        s.Known = true; s.Done = false; s.Bought = 0;
                        A11yLog.Info($"[RareMaterialOverview] boss 按状态机兜底判为未击败: {s.Place} id={s.Guid}");
                        return;
                    }
                    // 落在别的剧情态 → 不算击败也不说没打过，继续往下问影神图（只补历史说明）
                }
            }

            // ③ 影神图：**永不判本轮回已获取**，只补"历史上击败过"
            s.HistoryBeaten = ResolveBossHistory(s);
        }
        catch (Exception ex)
        {
            if (!_warnedBoss)
            {
                _warnedBoss = true;
                A11yLog.Warning($"[RareMaterialOverview] boss 状态读取异常（后续同类只记一次）: {ex.Message}");
            }
        }
    }

    // ── 播报文本 ────────────────────────────────────────────────

    /// <summary>第 1 层那条的显示名：alias 空 = 物品名；否则「物品名（别名）」。
    /// **只认物品名**。2026-09-28 的 bug 就是第 1 层拿"来源地点"当材料名，菜单念成
    /// 「第四回 土地庙」而不是「细金线」——地点名由第 2 层的 `RareSource.Place` 负责念。
    /// （`itemId` 参数只为让调用点读起来明确指向哪一件材料。）</summary>
    public static string MaterialName(int itemId, string itemName, string alias)
        => string.IsNullOrEmpty(alias) ? itemName : $"{itemName}（{alias}）";

    /// <summary>列表里一处的播报：
    ///   在这片区域：「第1处，共7处，黑风山·翠竹林-蛇径，前方，12米，未获取」
    ///   已获取：「第5处，共5处，黄花观·山道，已获取」（**不念"不在这片区域"**）
    ///   不在这片：「第1处，共7处，隐·旧观音禅院，不在这片区域，未获取」
    ///   酒（坐标兜底）：「第1处，共1处，小西天·苦海-苦海北岸附近，右方，434米（估算），未获取」
    ///   商店 / boss / 酒食：不念方位距离（没有可站的活体，坐标是配置值 / 压根没坐标）
    /// **不在区域的不念方位距离**——那坐标是 pak 里的静态值，跨子关卡不可比，念出来就是把人往空地指。
    /// **已获取的不念"不在这片区域"**（2026-09-28 实机踩坑：站在山道听它念"不在这片区域；先过去"，
    /// 而那株仙藤早就采了——已采的采集物活体消失，按活体判"在不在这片区域"必然判成不在）。
    /// **详情不在这里念**（2026-10-11 用户口径）：条目浏览只有「名字 + 地点 + 方位 + 距离 + 状态」，
    /// 获取方式/升阶提示一律放进回车后的「详情」动作（<see cref="Guidance"/> 或 tsv 的 `info` 列），
    /// 免得翻一条听一长串。</summary>
    public static string ItemText(RareSource s, int index, int total)
    {
        var sb = new System.Text.StringBuilder();
        sb.Append("第").Append(index + 1).Append("处，共").Append(total).Append("处");
        if (!string.IsNullOrEmpty(s.Place)) sb.Append('，').Append(s.Place);
        // 这几种**没有"你站过去"这回事**，所以既不念方位距离、也不念"不在这片区域"：
        //   · shop —— 货架不是一个可站的位置；
        //   · boss —— 战场没有固定交互位（Resolve 对 boss 提前 return，Actor 恒 null）；
        //   · bag（酒食）—— 东西只在行囊里，压根没有场景地点；
        //   · 没坐标的酒（2001 椰子酒 / 2024 苦酒，place 空）—— 地点与获取方式写在回车后的详情里。
        bool canGuide = s.Kind != KindShop && s.Kind != KindBoss && s.Kind != KindBag
                        && !string.IsNullOrEmpty(s.Place);
        if (!canGuide)
        {
            // 商店的 place 全都一样（同一座土地庙的若干货位），只念 place 就是一串完全相同的
            // 条目 —— 2026-09-28 用户实测原话"全都是这个"，那时靠 `info`（价格 + 礼包含量）区分。
            // 2026-10-11：**酒/酒食的商店行不再补 info**（用户口径「商店不需要坐标，回车提示词播报
            // 在××购买获得就行」，条目旁只念「可购买 / 不可购买」，见 StatusWord）；其余材料商店行
            // 一字未变（仍念价格）。
            if (s.Kind == KindShop && !IsWineOrFoodItem(s.ItemId) && !string.IsNullOrEmpty(s.Info))
                sb.Append('，').Append(s.Info);
        }
        else if (s.Done)
        {
            // 已经拿到的一处：没东西可去了。状态词会念「已获取」，不再补"在不在这片区域"的判断
            // （那个判断只能靠活体，已采的采集物活体不在了，只会给出错误的地点提示）。
        }
        else if ((s.SameMap || s.CoordsUsable) && s.Distance >= 0)
        {
            sb.Append('，').Append(EnvironmentScanner.AzimuthToWord(s.Azimuth));
            int m = (int)Math.Round(s.Distance);
            // 坐标兜底（活体还没加载）报「（估算）」，与打坐点同一口径
            bool est = s.CoordsUsable && !s.SameMap;
            if (m > 0) sb.Append('，').Append(m).Append(est ? "米（估算）" : "米");
            else sb.Append('，').Append(est ? "就在脚下（估算）" : "就在脚下");
        }
        else
        {
            sb.Append('，').Append("不在这片区域");
        }
        sb.Append('，').Append(StatusWord(s));
        return sb.ToString();
    }

    /// <summary>一条来源的状态词。shop 行按"本周目这个货位还能不能买"报；
    /// boss 行报「本轮回已击败/未击败」（那是"这一轮回打没打"，不是"材料到手没有"），
    /// 判不出来时念「本轮回状态未知」，并把跨轮回的影神图结论作为**历史说明**补在后面。
    /// 酒/酒食的商店行按用户口径（2026-10-11）念「可购买 / 不可购买」——不念"已获取/未获取"，
    /// 因为买不到不等于"这件东西你已经有了"（别的地方还能拿；二周目还会重新上架）。</summary>
    static string StatusWord(RareSource s)
    {
        if (s.Kind == KindBoss)
        {
            if (s.Known) return s.Done ? "本轮回已击败" : "本轮回未击败";
            return s.HistoryBeaten ? "本轮回状态未知（历史记录：击败过）" : "本轮回状态未知";
        }
        if (s.Kind == KindShop)
        {
            if (!s.Known) return "货架没读到";
            if (IsWineOrFoodItem(s.ItemId)) return s.Done ? "不可购买" : "可购买";
            return s.Done ? "已获取" : "未获取";
        }
        if (s.Kind == KindWine && !s.Known) return "酒列表没读到";
        if (!s.Known) return "状态未知";
        return s.Done ? "已获取" : "未获取";
    }

    /// <summary>进列表时的摘要：「共9处，已拿到7处，2处状态未知」；本图有的话再接「其中3处在这片区域」。
    /// **状态未知的处数必须报出来**，而且不并进"还差"里（还差 = 总处数 − 已拿到 − 未知）：
    /// 2026-09-28 实机投诉原话「明明你自己都说了有两个未知状态，却说这个材料收集完了」——
    /// 既不能拿未知凑满分子（份数口径的老 bug），也不能把未知说成"还差"（让人白跑）。
    /// 本图一处都没有时不播报这件事（同 ChestOverview：每条自己会念「不在这片区域」）。</summary>
    public static string Header(int chapter, RareMaterial m, List<RareSource> list)
    {
        if (list.Count == 0)
            return chapter <= 0 ? "不知道现在在第几回" : "这一回没有它的来源";
        int done = 0, here = 0, unknown = 0, est = 0;
        foreach (var s in list)
        {
            done += s.Bought;
            if (s.SameMap) here++;
            else if (s.CoordsUsable) est++;      // 酒：同图但子关卡没加载，坐标兜底也能带路
            if (!s.Known) unknown++;
        }
        var text = $"共{list.Count}处，已拿到{done}处";
        int rest = list.Count - done - unknown;
        if (rest > 0) text += $"，还差{rest}处";
        if (unknown > 0) text += $"，{unknown}处状态未知";
        if (here > 0) text += $"，其中{here}处在这片区域";
        if (est > 0) text += $"，另有{est}处按坐标估算也能带路";
        return text;
    }

    // ── 导航 / 传送（走 NavMenu 的交互锁那一套，与右键锁定同源）────

    /// <summary>导航到这一处来源：锁定交互槽并开始跟随。不在这片区域 → 已播报原因并返回 false。
    /// 酒行一律按**静态坐标**锁（actor 传 null，用户口径「焊死坐标」）：酒缸没有交互组件，
    /// 带上活体会被「开箱/拾取自动解锁」巡检误判成"刚被捡走"，0.4 秒就把导航掐掉
    /// （2026-10-10 实机日志两次同款：19:43:51.918、19:44:31.230 都是「交互物自动解锁」之后带路没了）；
    /// 静态坐标锁没有自动解锁（<c>NavMenu.PollSlot</c> 开头那行：actor == null 直接 return）。</summary>
    public static bool TryNavigate(RareSource s)
    {
        if (!Usable(s, "导航")) return false;
        return NavMenu.TryLockInteractPoint(NavName(s), s.X, s.Y, s.Z, StaticCoordsOnly(s));
    }

    /// <summary>传送到这一处来源：同图才传（跨图没有关卡加载，坐标瞬移会把人丢到本图的同名坐标上）。
    /// 商店 / boss 没有活体，一律不给传送。酒行同上：静态坐标 + <c>trustedCoords</c>
    /// （同图这一条我们自己已经按关卡图号核过了，别让 NavMenu 再去猜点名）。</summary>
    public static bool TryTeleport(RareSource s)
    {
        if (s.Kind == KindShop) return false;
        if (!Usable(s, "传送")) return false;
        return NavMenu.TryTeleportInteractPoint(NavName(s), s.X, s.Y, s.Z, StaticCoordsOnly(s),
                                                trustedCoords: s.Kind == KindWine);
    }

    /// <summary>锁定/传送时交给 NavMenu 的活体：**酒行一律给 null**（走静态坐标兜底，见 TryNavigate）。</summary>
    static AActor? StaticCoordsOnly(RareSource s) => s.Kind == KindWine ? null : s.Actor;

    /// <summary>导航/传送时念的名字：已获取的补一句，免得对着拿过的东西还带路。</summary>
    static string NavName(RareSource s) => s.Done ? s.Place + "（已获取）" : s.Place;

    /// <summary>能不能去：**必须在这片区域里枚举到它**（<see cref="RareSource.SameMap"/>）；
    /// 酒行例外——坐标兜底可用（<see cref="RareSource.CoordsUsable"/>，同图但子关卡没加载）也能去，
    /// 用户口径「直接焊死坐标」。
    /// 已获取的一处直接拦下来（本来就没东西可去；再说"先过去"就是把人在原地往外指）。
    /// 不在区域就给一句能让人接下去的话。</summary>
    static bool Usable(RareSource s, string action)
    {
        if (s.Done)
        {
            A11yLog.Info($"[RareMaterialOverview] {action}跳过（已获取）: {s.Place} kind={s.Kind}");
            // 2026-10-11 用户口径：走不通的话要短（原来那句"这一处已经拿到了，不用再跑一趟"太长）
            A11yTolk.Speak($"{s.Place}已经拿到了", interrupt: true, bypassSuppress: true);
            return false;
        }
        // 酒：焊死的坐标就够（同图，只是装它的子关卡还没加载）
        if (s.Kind == KindWine && s.CoordsUsable)
        {
            A11yLog.Info($"[RareMaterialOverview] {action}走坐标兜底（估算）: {s.Place} 图[{s.Level}] "
                         + $"表坐标=({s.X:F0},{s.Y:F0},{s.Z:F0})");
            return true;
        }
        if (s.SameMap && s.Actor != null) return true;
        A11yLog.Info($"[RareMaterialOverview] {action}跳过（不在这片区域）: {s.Place} 图[{s.Level}] kind={s.Kind}");
        // boss 行**没有可站的活体**，导航/传送本来就走不通：别再说"到了再打开概览就能带路"
        // （2026-09-28：boss 状态一旦能报"未击败"，用户一定会试着让它带路，那句承诺就是空头支票）。
        // 其余来源（采集/宝箱/酒缸）2026-10-11 按用户口径压短：「不在这一片，先去××」。
        A11yTolk.Speak(s.Kind == KindBoss
                           ? BossNote(s)
                           : $"不在这一片，先去{s.Place}",
                       interrupt: true, bypassSuppress: true);
        return false;
    }

    /// <summary>boss 那一行的提示（2026-11-06 从"假导航"改成"提示"）：
    /// boss 行**没有可站的活体**，导航/传送本来就走不通。以前 `BuildRareSourceList` 给它挂了一个
    /// 「导航」动作，按下去只念这一句——玩家会以为按了能带路。现在动作撤掉，菜单直接念这句
    /// （念完留在菜单里，见 `MenuListItem.Explain`），这里只负责出这句话，两处共用一份措辞。
    /// 2026-09-28 的由来：boss 状态一旦能报"未击败"，用户一定会试着让它带路，
    /// 所以那句承诺（"到了再打开概览就能带路"）是空头支票，不能许。</summary>
    public static string BossNote(RareSource s)
        => $"{s.Place}是 boss，概览不带路；自己过去打，打完再回来看状态";

    /// <summary>商店来源回车念的获取指引：第几回 + 哪家店 + 什么价 + 限购几个 + 你买过几个。
    /// 用户口径（手册 §3.3）：商店条目文案是「在第几章土地庙 / ××NPC 可购买」再补价格、限购、买过几个。
    /// <para><b>例外：酒与酒食（2026-10-11 用户口径）</b>——只念 tsv `info` 列里那一句
    /// （「在申猴处购买获得」/「二周目在申猴处购买获得」/「在石中人处购买获得」），
    /// **不念价格、限购、买过几份**（"商店不需要坐标，回车提示词播报在××购买获得就行"）。</para></summary>
    public static string Guidance(RareSource s)
    {
        if (IsWineOrFoodItem(s.ItemId) && !string.IsNullOrEmpty(s.Info)) return s.Info;
        var sb = new System.Text.StringBuilder();
        sb.Append(MaterialName(s.ItemId, s.ItemName, s.Alias));
        bool shelf = s.ShopGroup > 0;
        if (shelf) sb.Append("，第").Append(s.Chapter).Append("回 ").Append(StripChapterPrefix(s.Place)).Append(" 可购买");
        else sb.Append("，在").Append(s.Place);
        if (!string.IsNullOrEmpty(s.Info)) sb.Append('，').Append(s.Info);
        // 限购/不限量只对商店货位有意义：boss / 采集 / 宝箱行的 limit 是 0，念「不限量」是假信息
        // （2026-09-28：boss 行会念成「…击败后获取，不限量」）。
        if (shelf)
        {
            if (s.Limit > 0)
            {
                sb.Append("，限购 ").Append(s.Limit).Append(" 份");
                // 2026-10-01：口径改成本周目。`Owned` 是**终身**累计，二周目念它就等于把上周目的账
                // 算到这一轮回头上（"删除"类商品二周目会重新上架）。有货架读数就只念本周目。
                if (s.Stock >= 0)
                {
                    int boughtThisRun = Math.Max(0, s.Limit - s.Stock);
                    sb.Append("，本周目已买 ").Append(boughtThisRun)
                      .Append(" 份，货架还剩 ").Append(s.Stock).Append(" 份");
                }
                else if (s.Owned >= 0)
                {
                    sb.Append("，你一共买过 ").Append(s.Owned).Append(" 份（终身累计，货架没读到）");
                }
                else
                {
                    sb.Append("，你买过几份没读到");
                }
            }
            else
            {
                sb.Append("，不限量");
            }
        }
        return sb.ToString();
    }

    /// <summary>剥掉地点名里多余的章号前缀：tsv 里商店的 place 生成成了「第四回 土地庙」，
    /// 而商店文案本身就要补「第4回」，直接拼会念成「第4回 第四回 土地庙」（2026-09-28 实机踩坑）。
    /// 只认「第 + 纯数字 + 回」，别的地点名一律原样返回。</summary>
    static string StripChapterPrefix(string place)
    {
        if (string.IsNullOrEmpty(place) || place[0] != '第') return place;
        int i = place.IndexOf('回');
        if (i < 2 || i + 1 >= place.Length) return place;
        for (int k = 1; k < i; k++) if (!char.IsDigit(place[k])) return place;
        return place.Substring(i + 1).TrimStart(' ', '　');
    }
}
