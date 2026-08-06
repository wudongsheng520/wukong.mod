using System.Collections.Generic;
using System.Text;
using System.Threading;
using WkAccess.A11y;
using WkAccess.A11y.UE;
using WkAccess.BM.UI;
using UnrealEngine.Engine;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 探针/工具集（2026-08-06 清理：历史探针 P1-P10/FindPathAll/GetMapBlockVal 使命完成已删）：
///   Ctrl+D5 锁血开关（Hp 持续写为 HpMax，防传送/扫描途中被怪打死；F3/F6 自动扫描内部依赖）
///   F2 空气墙枚举（BGWBlockingVolume 位置+尺寸落盘 maps/&lt;map&gt;-airwalls.json）
///   Ctrl+D0 BuffID 探针（读玩家表演状态 BuffID：无法选中/无敌/隐身/暂停AI——F3 扫描免疫用）
/// </summary>
internal static class NavigationProbe
{
    // ── 锁血（P3，保留） ──

    static readonly object HealthLock = new();
    static volatile bool _healthLockRunning;
    static int _healthLockRefs;
    static Thread? _healthThread;

    /// <summary>开启锁血（引用计数：自动扫描/传送补扫临时开启用）。开启瞬间立即写一次。</summary>
    public static void StartHealthLock()
    {
        lock (HealthLock)
        {
            _healthLockRefs++;
            if (_healthLockRunning) return;
            _healthLockRunning = true;
            _healthThread = new Thread(HealthLockLoop) { IsBackground = true, Name = "NavProbeHealthLock" };
            _healthThread.Start();
            A11yLog.Warning("[NavProbe] 锁血已开启");
        }
        ApplyHealthLock();
    }

    /// <summary>关闭锁血（引用计数归零才真正关闭）。</summary>
    public static void StopHealthLock()
    {
        lock (HealthLock)
        {
            if (_healthLockRefs > 0) _healthLockRefs--;
            if (_healthLockRefs > 0) return;
            _healthLockRunning = false;
            _healthThread = null;
            A11yLog.Warning("[NavProbe] 锁血已关闭");
        }
    }

    /// <summary>手动开关（Ctrl+D5）。</summary>
    public static void ToggleHealthLock()
    {
        lock (HealthLock)
        {
            if (_healthLockRefs > 0)
            {
                _healthLockRefs = 0;
                _healthLockRunning = false;
                _healthThread = null;
                A11yLog.Warning("[NavProbe] 锁血已关闭");
                A11yTolk.Speak("锁血已关闭", true);
                return;
            }
        }
        StartHealthLock();
        A11yTolk.Speak("锁血已开启", true);
    }

    static void HealthLockLoop()
    {
        while (_healthLockRunning)
        {
            try { FThreading.RunOnGameThread(ApplyHealthLock); } catch { }
            Thread.Sleep(100);
        }
    }

    static void ApplyHealthLock()
    {
        try
        {
            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return;
            float hpMax = BGUFunctionLibraryCS.GetAttrValue(player, EBGUAttrFloat.HpMax);
            if (hpMax > 0)
                BGUFunctionLibraryCS.BGUSetAttrValue(player, EBGUAttrFloat.Hp, hpMax);
        }
        catch { }
    }

    // ── 空气墙枚举（F2，保留：BGWBlockingVolume 位置+尺寸落盘） ──

    public static void RunAirWallEnum()
    {
        A11yLog.Warning("[NavProbe] === 空气墙枚举开始 ===");
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                FThreading.RunOnGameThread(() =>
                {
                    try
                    {
                        var world = WkUtils.GetWorld();
                        if (world == null) return;
                        var mapName = GameState.CurrentMapName;
                        var sb = new System.Text.StringBuilder();
                        sb.AppendLine("{");
                        sb.AppendLine($"  \"map\": \"{mapName}\",");
                        var all = new List<string>();
                        int total = 0;
                        UClass cls = null;
                        try { cls = b1.BGUFunctionLibraryManaged.FindOrLoadClass("/Script/UnrealExtent.BGWBlockingVolume"); } catch { }
                        if (cls == null)
                        {
                            A11yLog.Error("[NavProbe] BGWBlockingVolume 类加载失败");
                            return;
                        }
                        var actors = UGameplayStatics.GetAllActorsOfClass(world, cls);
                        A11yLog.Info($"[NavProbe] BGWBlockingVolume: {actors?.Length ?? 0} 个");
                        if (actors != null)
                        {
                            foreach (var a in actors)
                            {
                                if (a == null || a.IsDestroyed) continue;
                                var loc = a.GetActorLocation();
                                a.GetActorBounds(false, out var origin, out var extent);
                                all.Add($"    {{\"x\":{(int)loc.X},\"y\":{(int)loc.Y},\"z\":{(int)loc.Z},\"cx\":{(int)origin.X},\"cy\":{(int)origin.Y},\"cz\":{(int)origin.Z},\"sx\":{(int)extent.X},\"sy\":{(int)extent.Y},\"sz\":{(int)extent.Z}}}");
                                total++;
                                if (total <= 15)
                                    A11yLog.Info($"[NavProbe]   {WkUtils.GetClassName(a)} {a.GetName()} 位置=({loc.X:F0},{loc.Y:F0},{loc.Z:F0}) 半尺寸=({extent.X:F0},{extent.Y:F0},{extent.Z:F0})");
                            }
                        }
                        sb.AppendLine($"  \"count\": {total},");
                        sb.AppendLine("  \"walls\": [");
                        sb.AppendLine(string.Join(",\n", all));
                        sb.AppendLine("  ]");
                        sb.AppendLine("}");
                        var modDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName);
                        var dir = Path.Combine(modDir, "maps");
                        Directory.CreateDirectory(dir);
                        var safeName = mapName.Replace("/", "_").Replace("\\", "_").Replace(":", "_");
                        var path = Path.Combine(dir, $"{safeName}-airwalls.json");
                        File.WriteAllText(path, sb.ToString(), System.Text.Encoding.UTF8);
                        A11yLog.Warning($"[NavProbe] 已保存 {total} 个空气墙: {path}");
                        A11yTolk.Speak($"空气墙枚举完成，共{total}个", true);
                    }
                    catch (Exception ex)
                    {
                        A11yLog.Error($"[NavProbe] 枚举异常: {ex}");
                    }
                });
            }
            catch { }
            A11yLog.Warning("[NavProbe] === 空气墙枚举结束 ===");
        });
    }

    // ── BuffID 探针（Ctrl+D0）：读玩家身上的表演状态 BuffID（无法选中/无敌/隐身/暂停AI/关碰撞）──

    /// <summary>
    /// BuffID 探针（Ctrl+D0，2026-08-06）：读玩家身上的 BUC_PerformerData（表演者数据，含 7 个 BuffID 字段）。
    /// 用途：F3 自动扫描期间给玩家施加"无法选中"Buff（怪打不到），需先确认玩家身上有这些 ID。
    /// 读取方式：BGU_DataUtil.GetReadOnlyData&lt;BUC_PerformerData&gt;(player)（与 ECS 扫描同模式）。
    /// </summary>
    public static void ProbePlayerBuffIds()
    {
        A11yLog.Warning("[BuffID] === 玩家表演状态 BuffID 探针开始 ===");
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                FThreading.RunOnGameThread(() =>
                {
                    try
                    {
                        var player = WkUtils.GetControlledPawn();
                        if (player == null || player.IsDestroyed)
                        {
                            A11yLog.Error("[BuffID] 玩家无效");
                            return;
                        }
                        A11yLog.Info($"[BuffID] 玩家类型: {WkUtils.GetClassName(player)}");

                        // 1) 反射遍历玩家类型上的 BUC_*ShowData/PerformerData/NPCShowData 字段
                        var t = player.GetType();
                        int foundFields = 0;
                        foreach (var f in t.GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance))
                        {
                            if (f.Name.Contains("NPCShowData") || f.Name.Contains("PerformerData") || f.Name.Contains("ShowData"))
                            {
                                try
                                {
                                    var v = f.GetValue(player);
                                    DumpBuffIds(f.Name, v);
                                    foundFields++;
                                }
                                catch (Exception ex) { A11yLog.Info($"[BuffID] 字段 {f.Name} 读取异常: {ex.Message}"); }
                            }
                        }
                        if (foundFields == 0)
                            A11yLog.Warning("[BuffID] 玩家类型上未找到 ShowData 字段（走 GetReadOnlyData 反射兜底）");

                        // 2) 兜底：GetReadOnlyData(AActor, TypeIndex) 遍历索引 0-30，反射找含 BuffID 字段的对象
                        //    （BUC_*Data 组件通过 ECS 数据容器访问，TypeIndex = 组件注册索引）
                        var getM = typeof(b1.BGU_DataUtil).GetMethod("GetReadOnlyData",
                            System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static,
                            null, new[] { typeof(AActor), typeof(int) }, null);
                        if (getM != null)
                        {
                            for (int idx = 0; idx <= 30; idx++)
                            {
                                try
                                {
                                    var obj = getM.Invoke(null, new object[] { player, idx });
                                    if (obj == null) continue;
                                    var ot = obj.GetType();
                                    bool hasBuffId = ot.GetField("CannotSelectedBuffID",
                                        System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance) != null;
                                    if (hasBuffId)
                                    {
                                        A11yLog.Warning($"[BuffID] TypeIndex={idx} 类型={ot.FullName} 含 BuffID 字段");
                                        DumpBuffIds($"TypeIndex{idx}", obj);
                                    }
                                }
                                catch { }
                            }
                        }
                        A11yLog.Warning("[BuffID] === 探针结束 ===");
                    }
                    catch (Exception ex)
                    {
                        A11yLog.Error($"[BuffID] 探针异常: {ex}");
                    }
                });
            }
            catch { }
        });
    }

    /// <summary>反射 dump 对象上的 7 个 BuffID 字段（PauseAI/Invisible/Invincible/CannotSelected/DisableCapsule/DisableMesh/DisableGravity）。</summary>
    static void DumpBuffIds(string tag, object data)
    {
        if (data == null)
        {
            A11yLog.Warning($"[BuffID] {tag}: 无数据");
            return;
        }
        var dt = data.GetType();
        var sb = new System.Text.StringBuilder($"[BuffID] {tag}: ");
        string[] names = { "PauseAIBuffID", "InvisibleBuffID", "InvincibleBuffID", "CannotSelectedBuffID", "DisableCapsuleCollisionBuffID", "DisableMeshCollisionBuffID", "DisableGravityBuffID" };
        foreach (var n in names)
        {
            var f = dt.GetField(n, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            if (f != null)
            {
                try
                {
                    var v = f.GetValue(data);
                    sb.Append($"{n}={v} ");
                }
                catch { sb.Append($"{n}=? "); }
            }
        }
        A11yLog.Warning(sb.ToString());
    }

    // ── 扫描免疫（F3/F6 自动扫描期间：无法选中 + 暂停AI，怪打不到玩家） ──

    /// <summary>已解析的 BuffID（从玩家 PerformerData 读取；0=未找到）。</summary>
    static int _cannotSelectedBuffId;
    static int _pauseAiBuffId;
    static bool _immunityActive;

    /// <summary>读取玩家身上的表演状态 BuffID（无法选中/暂停AI），成功后缓存。F3 扫描前调用。</summary>
    public static void CacheScanImmunityIds()
    {
        if (_cannotSelectedBuffId != 0 || _pauseAiBuffId != 0) return;
        try
        {
            object data = null;
            // 1) 反射找玩家类型上的 ShowData 字段
            var player = WkUtils.GetControlledPawn();
            if (player == null || player.IsDestroyed) return;
            var t = player.GetType();
            foreach (var f in t.GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance))
            {
                if (f.Name.Contains("PerformerData") || f.Name.Contains("NPCShowData"))
                {
                    try { data = f.GetValue(player); } catch { }
                    if (data != null) break;
                }
            }
            // 2) 兜底：GetReadOnlyData(AActor, TypeIndex) 遍历
            if (data == null)
            {
                var getM = typeof(b1.BGU_DataUtil).GetMethod("GetReadOnlyData",
                    System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static,
                    null, new[] { typeof(AActor), typeof(int) }, null);
                if (getM != null)
                {
                    for (int idx = 0; idx <= 30; idx++)
                    {
                        try
                        {
                            var obj = getM.Invoke(null, new object[] { player, idx });
                            if (obj == null) continue;
                            if (obj.GetType().GetField("CannotSelectedBuffID",
                                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance) != null)
                            { data = obj; break; }
                        }
                        catch { }
                    }
                }
            }
            if (data == null)
            {
                A11yLog.Warning("[BuffID] 未能定位玩家表演状态数据，扫描免疫不可用（仅锁血）");
                return;
            }
            var dt = data.GetType();
            int Read(string name)
            {
                var f = dt.GetField(name, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                if (f == null) return 0;
                try { return (int)(f.GetValue(data) ?? 0); } catch { return 0; }
            }
            _cannotSelectedBuffId = Read("CannotSelectedBuffID");
            _pauseAiBuffId = Read("PauseAIBuffID");
            A11yLog.Warning($"[BuffID] 扫描免疫 ID 缓存: CannotSelected={_cannotSelectedBuffId} PauseAI={_pauseAiBuffId}");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[BuffID] 缓存异常: {ex.Message}");
        }
    }

    /// <summary>开启扫描免疫：施加"无法选中 + 暂停AI"Buff（玩家不可选中、怪不攻击）。失败静默（仅锁血兜底）。</summary>
    public static void StartScanImmunity()
    {
        CacheScanImmunityIds();
        if (_cannotSelectedBuffId == 0 && _pauseAiBuffId == 0)
        {
            A11yLog.Warning("[BuffID] 无可用 BuffID，扫描免疫跳过");
            return;
        }
        try
        {
            FThreading.RunOnGameThread(() =>
            {
                try
                {
                    var player = WkUtils.GetControlledPawn();
                    if (player == null || player.IsDestroyed) return;
                    if (_cannotSelectedBuffId > 0)
                    {
                        BGUFunctionLibraryCS.BGUAddBuff(player, player, _cannotSelectedBuffId, EBuffSourceType.GM, -1f);
                        A11yLog.Warning($"[BuffID] 已施加无法选中 Buff={_cannotSelectedBuffId}");
                    }
                    if (_pauseAiBuffId > 0)
                    {
                        BGUFunctionLibraryCS.BGUAddBuff(player, player, _pauseAiBuffId, EBuffSourceType.GM, -1f);
                        A11yLog.Warning($"[BuffID] 已施加暂停AI Buff={_pauseAiBuffId}");
                    }
                    _immunityActive = true;
                }
                catch (Exception ex)
                {
                    A11yLog.Warning($"[BuffID] 施加异常: {ex.Message}");
                }
            });
        }
        catch { }
    }

    /// <summary>关闭扫描免疫：移除对应 Buff。</summary>
    public static void StopScanImmunity()
    {
        if (!_immunityActive) return;
        _immunityActive = false;
        try
        {
            FThreading.RunOnGameThread(() =>
            {
                try
                {
                    var player = WkUtils.GetControlledPawn();
                    if (player == null || player.IsDestroyed) return;
                    if (_cannotSelectedBuffId > 0)
                        BGUFunctionLibraryCS.BGURemoveBuffImmediately(player, _cannotSelectedBuffId, EBuffEffectTriggerType.Remove);
                    if (_pauseAiBuffId > 0)
                        BGUFunctionLibraryCS.BGURemoveBuffImmediately(player, _pauseAiBuffId, EBuffEffectTriggerType.Remove);
                    A11yLog.Warning("[BuffID] 扫描免疫已关闭");
                }
                catch (Exception ex)
                {
                    A11yLog.Warning($"[BuffID] 移除异常: {ex.Message}");
                }
            });
        }
        catch { }
    }

    // ── 地图数据探针（Ctrl+D3）：读游戏内置行旅图数据（GSMapArea*Data 资产）──

    /// <summary>
    /// 地图数据探针（Ctrl+D3，2026-08-06）：读取游戏内置地图（行旅图）的原始像素数据。
    /// 资产：/Game/00Main/Design/MapArea/DA_MapArea_Base_{levelId} / DA_MapArea_Detail_{levelId} / DA_MapArea_Sprite_{levelId}
    /// 结构：GSMapAreaBaseData.AreaColorData（颜色→区域ID）+ OriginPos/MapSize/MapScale（世界坐标换算）
    ///       GSMapAreaDetailData.MapAreaData（int→byte 像素数据）
    ///       GSMapAreaSpriteData.Widght/Height/MapSpriteData（精灵图宽高+像素）
    /// 用途：若 byte 值可区分地形类型（道路/可走/阻挡），可直接导出整图路网，替代射线扫描。
    /// </summary>
    public static void ProbeMapAreaData()
    {
        A11yLog.Warning("[MapData] === 地图数据探针开始 ===");
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                FThreading.RunOnGameThread(() =>
                {
                    try
                    {
                        // 尝试各 levelId 加载资产（黑风山可能 10/1/1000）
                        int[] candidates = { 10, 1, 1000, 1010, 20 };
                        foreach (var levelId in candidates)
                        {
                            try
                            {
                                string basePath = $"/Game/00Main/Design/MapArea/DA_MapArea_Base_{levelId}.DA_MapArea_Base_{levelId}";
                                string detailPath = $"/Game/00Main/Design/MapArea/DA_MapArea_Detail_{levelId}.DA_MapArea_Detail_{levelId}";
                                string spritePath = $"/Game/00Main/Design/MapArea/DA_MapArea_Sprite_{levelId}.DA_MapArea_Sprite_{levelId}";
                                var baseData = UnrealEngine.Runtime.UObject.LoadObject<b1.GSMapAreaBaseData>(null, basePath, null, UnrealEngine.Runtime.ELoadFlags.None);
                                var detailData = UnrealEngine.Runtime.UObject.LoadObject<b1.GSMapAreaDetailData>(null, detailPath, null, UnrealEngine.Runtime.ELoadFlags.None);
                                var spriteData = UnrealEngine.Runtime.UObject.LoadObject<b1.GSMapAreaSpriteData>(null, spritePath, null, UnrealEngine.Runtime.ELoadFlags.None);
                        A11yLog.Warning($"[MapData] levelId={levelId}: Base={(baseData != null ? "OK" : "null")} Detail={(detailData != null ? "OK" : "null")} Sprite={(spriteData != null ? "OK" : "null")}");
                        if (baseData != null || detailData != null)
                        {
                            DumpMapData(levelId, baseData, detailData, spriteData);
                            DumpMapAreaNames();
                            ExportMapData(detailData, baseData);
                            break;
                        }
                            }
                            catch (Exception ex)
                            {
                                A11yLog.Info($"[MapData] levelId={levelId} 加载异常: {ex.Message}");
                            }
                        }
                        A11yLog.Warning("[MapData] === 探针结束 ===");
                    }
                    catch (Exception ex)
                    {
                        A11yLog.Error($"[MapData] 探针异常: {ex}");
                    }
                });
            }
            catch { }
        });
    }

    /// <summary>
    /// 全量导出地图数据：尝试 key 解码（坐标），按值聚类输出空间范围，判断 26 个值语义。
    /// 若"值>0 像素"构成连片可走区域 → 可直接生成路网。
    /// </summary>
    static void ExportMapData(b1.GSMapAreaDetailData detailData, b1.GSMapAreaBaseData baseData)
    {
        try
        {
            var map = detailData?.MapAreaData;
            if (map == null) return;
            A11yLog.Warning("[MapData] === 全量导出开始 ===");

            // 尝试多种 key 解码：key = y*W+x？key = 坐标cm 编码？
            // 先统计每个值的 key 空间范围（假设 key=px*1000+py 或 key=坐标）
            var valueRange = new Dictionary<byte, (long min, long max, int count)>();
            long globalMin = long.MaxValue, globalMax = long.MinValue;
            int zeroCount = 0;
            foreach (var kv in map)
            {
                if (kv.Value == 0) { zeroCount++; continue; }
                if (!valueRange.TryGetValue(kv.Value, out var r))
                    valueRange[kv.Value] = (kv.Key, kv.Key, 1);
                else
                    valueRange[kv.Value] = (Math.Min(r.min, kv.Key), Math.Max(r.max, kv.Key), r.count + 1);
                if (kv.Key < globalMin) globalMin = kv.Key;
                if (kv.Key > globalMax) globalMax = kv.Key;
            }
            A11yLog.Warning($"[MapData] 全量: key 范围 [{globalMin},{globalMax}] 零值 {zeroCount}");
            foreach (var kv in valueRange.OrderBy(k => k.Key))
            {
                var r = kv.Value;
                A11yLog.Warning($"[MapData]   值{kv.Key}: {r.count}px key范围[{r.min},{r.max}] 跨度{r.max - r.min}");
            }

            // 判断 key 与坐标关系：找玩家附近 key 邻域（±50），看是否有值、是否连片
            var player = WkUtils.GetControlledPawn();
            if (player != null && !player.IsDestroyed)
            {
                var pos = player.GetActorLocation();
                A11yLog.Warning($"[MapData] 玩家附近 key 邻域分析 (pos={pos.X:F0},{pos.Y:F0})");
                // key 编码 = py*1500+px，px=(X-989)/100, py=(Y-425)/100（MapScale=100cm/像素）
                // 验证：玩家 (-59390,21185) → px=-603, py=207, key=309897 值=1 ✓
                long playerKeyGuess = (long)pos.X * 10000 + (long)pos.Y;
                A11yLog.Warning($"[MapData]   猜测玩家key(x*10000+y)={playerKeyGuess}");
                // 反向验证：从 map 里找离玩家坐标最近的 key（用 key % 10000 = y 的假设）
                long bestKey = 0; long bestDist = long.MaxValue;
                int probes = 0;
                foreach (var kv in map)
                {
                    long k = kv.Key;
                    long dx = k / 10000 - (long)pos.X;
                    long dy = k % 10000 - (long)pos.Y;
                    long d = dx * dx + dy * dy;
                    if (d < bestDist) { bestDist = d; bestKey = k; }
                    if (++probes > 200000) break;
                }
                A11yLog.Warning($"[MapData]   最近key={bestKey} (x={bestKey / 10000},y={bestKey % 10000}) 距离玩家={(long)Math.Sqrt(bestDist)}cm 值={(map.TryGetValue((int)bestKey, out var bv) ? bv.ToString() : "-1")}");

                // ===== 决定性验证：key=py*1500+px 编码，查已知点 =====
                // 可走点：玩家位置、土地庙；不可走点：空气墙内、山体
                A11yLog.Warning("[MapData]   已知点 key 验证 (key=py*1500+px, px=(X-989)/100, py=(Y-425)/100):");
                var probes2 = new (string name, double x, double y)[]
                {
                    ("玩家(可走)", pos.X, pos.Y),
                    ("起点土地庙(可走)", -59315, 21804),
                    ("苍狼林-前山(可走)", -35128, 18013),
                    ("黑风洞-沙中客(可走)", -64231, 28626),
                    ("空气墙样本1(不可走)", -68701, 40341),
                    ("空气墙样本2(不可走)", -59215, 20581),
                    ("空气墙样本3(不可走)", -15517, 40438),
                };
                foreach (var p2 in probes2)
                {
                    int pxx = (int)((p2.x - 989) / 100.0);
                    int pyy = (int)((p2.y - 425) / 100.0);
                    int k2 = pyy * 1500 + pxx;
                    bool has = map.TryGetValue(k2, out var v2);
                    A11yLog.Warning($"[MapData]     {p2.name}: 像素({pxx},{pyy}) key={k2} {(has ? $"值={v2}" : "无数据(不可走?)")}");
                }

                // 玩家周围 ±10 像素 ASCII 图（值>0=有数据）
                A11yLog.Warning($"[MapData]   玩家周围 ±10px ASCII 图 (#=有数据 .=无):");
                int cpx = (int)((pos.X - 989) / 100.0);
                int cpy = (int)((pos.Y - 425) / 100.0);
                for (int dy2 = -10; dy2 <= 10; dy2++)
                {
                    var sb2 = new System.Text.StringBuilder();
                    for (int dx2 = -10; dx2 <= 10; dx2++)
                    {
                        int k3 = (cpy + dy2) * 1500 + (cpx + dx2);
                        sb2.Append(map.ContainsKey(k3) ? "#" : ".");
                    }
                    A11yLog.Warning($"[MapData]     {sb2}");
                }
            }
            A11yLog.Warning("[MapData] === 导出结束 ===");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[MapData] 导出异常: {ex.Message}");
        }
    }

    /// <summary>读区域配置表：值 1-26 分别是什么区域（名字/颜色），判断 byte 值语义。</summary>
    static void DumpMapAreaNames()
    {
        try
        {
            var getDesc = typeof(b1.GameDBRuntime).GetMethod("GetMapAreaConfigDesc",
                System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static,
                null, new[] { typeof(int) }, null);
            if (getDesc == null) { A11yLog.Warning("[MapData] GetMapAreaConfigDesc(int) 未找到"); return; }
            for (int id = 1; id <= 30; id++)
            {
                try
                {
                    var desc = getDesc.Invoke(null, new object[] { id });
                    if (desc == null) { A11yLog.Info($"[MapData]   AreaId={id}: null"); continue; }
                    var dt = desc.GetType();
                    string name = "", color = "";
                    var nameP = dt.GetProperty("AreaName") ?? dt.GetProperty("Name");
                    if (nameP != null) name = nameP.GetValue(desc)?.ToString() ?? "";
                    var colorP = dt.GetProperty("AreaColor");
                    if (colorP != null) color = colorP.GetValue(desc)?.ToString() ?? "";
                    A11yLog.Warning($"[MapData]   AreaId={id}: 名={name} 色={color}");
                }
                catch (Exception ex) { A11yLog.Info($"[MapData]   AreaId={id} 异常: {ex.Message}"); }
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[MapData] 区域名读取异常: {ex.Message}");
        }
    }

    /// <summary>dump 地图数据资产内容。</summary>
    static void DumpMapData(int levelId, b1.GSMapAreaBaseData baseData, b1.GSMapAreaDetailData detailData, b1.GSMapAreaSpriteData spriteData)
    {
        try
        {
            if (baseData != null)
            {
                A11yLog.Warning($"[MapData] Base: OriginPos=({baseData.OriginPos.X:F0},{baseData.OriginPos.Y:F0}) MapSize=({baseData.MapSize.X:F0},{baseData.MapSize.Y:F0}) MapScale={baseData.MapScale:F4}");
                try
                {
                    var colors = baseData.AreaColorData;
                    if (colors != null)
                    {
                        int n = 0;
                        foreach (var kv in colors)
                        {
                            if (n < 20)
                                A11yLog.Warning($"[MapData]   颜色[{kv.Key.R},{kv.Key.G},{kv.Key.B}] -> AreaId={kv.Value}");
                            n++;
                        }
                        A11yLog.Warning($"[MapData]   颜色→区域映射共 {n} 条");
                    }
                    else A11yLog.Warning("[MapData]   AreaColorData 为空");
                }
                catch (Exception ex) { A11yLog.Warning($"[MapData]   AreaColorData 读取异常: {ex.Message}"); }
            }
            if (detailData != null)
            {
                try
                {
                    var map = detailData.MapAreaData;
                    if (map != null)
                    {
                        int n = 0;
                        int minKey = int.MaxValue, maxKey = int.MinValue;
                        var dist = new Dictionary<byte, int>();
                        var sampleKeys = new List<int>();
                        foreach (var kv in map)
                        {
                            dist[kv.Value] = dist.TryGetValue(kv.Value, out var c) ? c + 1 : 1;
                            if (kv.Key < minKey) minKey = kv.Key;
                            if (kv.Key > maxKey) maxKey = kv.Key;
                            if (sampleKeys.Count < 8 && kv.Key % 20000 == 0) sampleKeys.Add(kv.Key);
                            n++;
                        }
                        A11yLog.Warning($"[MapData] Detail: 像素总数={n} key范围=[{minKey},{maxKey}]");
                        foreach (var kv in dist.OrderBy(k => k.Key))
                            A11yLog.Warning($"[MapData]   值 {kv.Key} = {kv.Value} 像素 ({kv.Value * 100.0 / n:F1}%)");
                        A11yLog.Warning($"[MapData]   key 采样: {string.Join(",", sampleKeys)}");

                        // 玩家位置换算验证：MapSize 1500x1500，MapScale=100（cm/像素？）
                        // 尝试几种换算公式，看玩家像素落在哪个 key/值
                        var player = WkUtils.GetControlledPawn();
                        if (player != null && !player.IsDestroyed)
                        {
                            var pos = player.GetActorLocation();
                            double[] scales = { 100.0, 1.0, 1697.0 / 1500.0, 1640.0 / 1500.0 };
                            foreach (var sc in scales)
                            {
                                // 公式1: px = (wx - OriginX)/sc, py = (wy - OriginY)/sc
                                int px1 = (int)((pos.X - baseData.OriginPos.X) / sc);
                                int py1 = (int)((pos.Y - baseData.OriginPos.Y) / sc);
                                int key1 = py1 * 1500 + px1;
                                int v1 = map.TryGetValue(key1, out var vv1) ? vv1 : -1;
                                A11yLog.Warning($"[MapData]   玩家({pos.X:F0},{pos.Y:F0}) sc={sc:F3} -> 像素({px1},{py1}) key={key1} 值={v1}");
                            }
                        }
                    }
                    else A11yLog.Warning("[MapData]   MapAreaData 为空");
                }
                catch (Exception ex) { A11yLog.Warning($"[MapData]   MapAreaData 读取异常: {ex.Message}"); }
            }
            if (spriteData != null)
            {
                try
                {
                    A11yLog.Warning($"[MapData] Sprite: Widght={spriteData.Widght} Height={spriteData.Height} 像素数={spriteData.MapSpriteData?.Count ?? -1}");
                }
                catch (Exception ex) { A11yLog.Warning($"[MapData]   Sprite 读取异常: {ex.Message}"); }
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[MapData] dump 异常: {ex.Message}");
        }
    }

    // ── 点判定探针（Ctrl+D6）：GSPathFind IsPointFree / IsPointInStaticBlock 可走性对照 ──

    /// <summary>
    /// 点判定探针（Ctrl+D6，2026-08-06）：验证 GSPathFind 的"点判定"能否区分可走/不可走。
    /// 背景：线段判定（IsLineThrough）在 5m 短段全堵（AI 图格子分辨率约 10-20m），网格判据失败。
    /// 点判定不依赖线段长度——若玩家(可走)→空闲、空气墙内/山体(不可走)→阻挡，则可用点判定做网格判据。
    /// 测试点：玩家位置（可走）+ 空气墙内（不可走）+ 远点开阔地（可走）+ 玩家前方 50m（未知）。
    /// </summary>
    public static void ProbePointWalkability()
    {
        A11yLog.Warning("[Pnt] === 点判定探针开始 ===");
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                FThreading.RunOnGameThread(() =>
                {
                    try
                    {
                        var free = b1.BGW_NativeFuncs.GSPathFind_IsPointFree;
                        var block = b1.BGW_NativeFuncs.GSPathFind_IsPointInStaticBlock;
                        if (free == null || block == null)
                        {
                            A11yLog.Error($"[Pnt] 委托未绑定 free={(free != null)} block={(block != null)}");
                            return;
                        }
                        var player = WkUtils.GetControlledPawn();
                        if (player == null || player.IsDestroyed)
                        {
                            A11yLog.Error("[Pnt] 玩家无效");
                            return;
                        }
                        var pos = player.GetActorLocation();
                        if (pos.X > -2000f)
                        {
                            A11yLog.Error($"[Pnt] 玩家 X={pos.X:F0} 在图外区（X>-2000），GSPathFind 可能崩，拒绝");
                            return;
                        }
                        double yaw = PathGuidance.GetPlayerYaw() * System.Math.PI / 180.0;

                        // 测试点集合：(标签, x, y)
                        var pts = new (string tag, int x, int y)[]
                        {
                            ("玩家(应可走)", (int)pos.X, (int)pos.Y),
                            ("玩家北50m(未知)", (int)(pos.X + System.Math.Cos(yaw) * 5000f), (int)(pos.Y + System.Math.Sin(yaw) * 5000f)),
                            ("玩家北200m(未知)", (int)(pos.X + System.Math.Cos(yaw) * 20000f), (int)(pos.Y + System.Math.Sin(yaw) * 20000f)),
                        };

                        // 空气墙样本（黑风山，airwalls.json 已确认）
                        var wallPts = new (string tag, int x, int y)[]
                        {
                            ("空气墙1(-68701,40341)", -68701, 40341),
                            ("空气墙2(-59215,20581)", -59215, 20581),
                            ("空气墙3(-15517,40438)", -15517, 40438),
                            ("空气墙4(-12463,31016)", -12463, 31016),
                            ("空气墙5(-19374,33210)", -19374, 33210),
                        };

                        A11yLog.Warning("[Pnt] === 可走性点判定（mapId=0, unitSize=2, unitType=0）===");
                        foreach (var p in pts)
                        {
                            ProbeOnePoint("IsPointFree", "IsPointInStaticBlock", free, block, p.tag, p.x, p.y);
                        }
                        A11yLog.Warning("[Pnt] === 空气墙内点（应判阻挡）===");
                        foreach (var p in wallPts)
                        {
                            ProbeOnePoint("IsPointFree", "IsPointInStaticBlock", free, block, p.tag, p.x, p.y);
                        }

                        // 追加：玩家周围 8 方向 30m 采样，看判据变化（能否当网格判据）
                        A11yLog.Warning("[Pnt] === 玩家周围 8 方向 30m 采样 ===");
                        for (int d = 0; d < 8; d++)
                        {
                            double a = d * System.Math.PI / 4.0;
                            int px = (int)(pos.X + System.Math.Cos(a) * 3000f);
                            int py = (int)(pos.Y + System.Math.Sin(a) * 3000f);
                            ProbeOnePoint("IsPointFree", "IsPointInStaticBlock", free, block, $"方向{d}(30m)", px, py);
                        }
                        A11yLog.Warning("[Pnt] === 探针结束 ===");
                    }
                    catch (Exception ex)
                    {
                        A11yLog.Error($"[Pnt] 探针异常: {ex}");
                    }
                });
            }
            catch { }
        });
    }

    static void ProbeOnePoint(string freeName, string blockName, object free, object block, string tag, int x, int y)
    {
        try
        {
            char f = (char)free.GetType().GetMethod("Invoke").Invoke(free, new object[] { 0, x, y, (char)2, (char)0 });
            char b = (char)block.GetType().GetMethod("Invoke").Invoke(block, new object[] { 0, x, y, (char)2, (char)0 });
            string fs = f == 0 ? "空闲(可走)" : f == 1 ? "占用(不可走)" : $"值={f}";
            string bs = b == 0 ? "不在阻挡(可走)" : b == 1 ? "在阻挡(不可走)" : $"值={b}";
            A11yLog.Warning($"[Pnt] {tag} ({x},{y}): Free={fs} | StaticBlock={bs}");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[Pnt] {tag} 异常: {ex.Message}");
        }
    }

    // ── NavMesh 实时寻路探针（Ctrl+D7）：怪物实际用的 FindPathToLocation（UE 导航系统） ──

    /// <summary>
    /// NavMesh 实时寻路探针（Ctrl+D7）：调用 AIFuncLibForCS.FindPathToLocation（怪物移动实际使用，
    /// 内部走 UNavigationSystemV1.FindPathToLocationSynchronously = UE 导航系统）。
    /// 08-04 曾测"9 米断"但可能是早期测试 bug；若此 API 全图有效 → 实时寻路方案成立，
    /// 无需建图：按一下键直接让游戏算路径并播报。
    /// 测试：玩家位置 → 附近土地庙/Boss（用 areas.json 坐标）。
    /// </summary>
    public static void ProbeNavMeshPath()
    {
        A11yLog.Warning("[Nav] === NavMesh 实时寻路探针开始 ===");
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                FThreading.RunOnGameThread(() =>
                {
                    try
                    {
                        var player = WkUtils.GetControlledPawn();
                        if (player == null || player.IsDestroyed)
                        {
                            A11yLog.Error("[Nav] 玩家无效");
                            return;
                        }
                        var pos = player.GetActorLocation();
                        A11yLog.Warning($"[Nav] 玩家=({pos.X:F0},{pos.Y:F0},{pos.Z:F0})");

                        // 目标：最近土地庙/Boss（areas.json）
                        AreasData.TryLoad();
                        var targets = AreasData.GetNearby(pos.X, pos.Y, pos.Z, new[] { "start", "teleport", "boss", "renwu" }, 3000);
                        A11yLog.Warning($"[Nav] 附近目标: {targets.Count} 个");
                        if (targets.Count == 0)
                        {
                            A11yLog.Warning("[Nav] 3km 内无目标点");
                            return;
                        }

                        for (int i = 0; i < Math.Min(targets.Count, 5); i++)
                        {
                            var t = targets[i];
                            try
                            {
                                var points = b1.AIFuncLibForCS.FindPathToLocation(player,
                                    new FVector(pos.X, pos.Y, pos.Z),
                                    new FVector(t.X, t.Y, t.Z));
                                int n = points?.Count ?? 0;
                                A11yLog.Warning($"[Nav] 目标[{i}] {t.Name} ({t.X:F0},{t.Y:F0},{t.Z:F0}): 路径点 {n} 个");
                                if (n > 0 && points != null)
                                {
                                    // 打印首尾 + 路径长估算
                                    var first = points[0];
                                    var last = points[n - 1];
                                    double len = 0;
                                    for (int p = 1; p < n; p++)
                                    {
                                        double dx = points[p].X - points[p - 1].X, dy = points[p].Y - points[p - 1].Y;
                                        len += Math.Sqrt(dx * dx + dy * dy);
                                    }
                                    A11yLog.Warning($"[Nav]   首=({first.X:F0},{first.Y:F0},{first.Z:F0}) 尾=({last.X:F0},{last.Y:F0},{last.Z:F0}) 估算长度={len / 100f:F0}m");
                                    if (n <= 12)
                                    {
                                        var sb = new System.Text.StringBuilder("[Nav]   路径: ");
                                        foreach (var p in points) sb.Append($"({p.X:F0},{p.Y:F0},{p.Z:F0}) ");
                                        A11yLog.Warning(sb.ToString());
                                    }
                                }
                                else if (n == 0)
                                {
                                    A11yLog.Warning($"[Nav]   目标 {t.Name} 无路径（NavMesh 该区域无数据？）");
                                }
                            }
                            catch (Exception ex)
                            {
                                A11yLog.Warning($"[Nav]   目标[{i}] {t.Name} 异常: {ex.Message}");
                            }
                        }
                        A11yLog.Warning("[Nav] === 探针结束 ===");
                    }
                    catch (Exception ex)
                    {
                        A11yLog.Error($"[Nav] 探针异常: {ex}");
                    }
                });
            }
            catch { }
        });
    }

    // ── 传送+寻路组合探针（Ctrl+D4）：传送到黑风洞-沙中客 → 等 NavMesh 流送加载 → 自动跑寻路测试 → 传回 ──

    /// <summary>
    /// 组合探针（Ctrl+D4）：验证"传送到新区域后 NavMesh 是否加载生效"。
    /// 流程：记录原位 → 传送到黑风洞-沙中客 (-64231,28626,8183) → 等 5s 流送 → 跑 FindPathToLocation 寻路
    ///       → 打印结果 → 传回原位。若新区域寻路点 &gt;5 = NavMesh 流送生效 → 实时导航方案完全成立。
    /// </summary>
    public static void ProbeTeleportAndNav()
    {
        A11yLog.Warning("[TNav] === 传送+寻路组合探针开始 ===");
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                FThreading.RunOnGameThread(() =>
                {
                    try
                    {
                        var player = WkUtils.GetControlledPawn();
                        if (player == null || player.IsDestroyed)
                        {
                            A11yLog.Error("[TNav] 玩家无效");
                            return;
                        }
                        var origin = player.GetActorLocation();
                        A11yLog.Warning($"[TNav] 原位=({origin.X:F0},{origin.Y:F0},{origin.Z:F0})");

                        // 1) 传送（sweep=true 防穿墙）
                        var target = new FVector(-64231f, 28626f, 8183f);
                        player.SetActorLocation(target, false, out var hit, true);
                        A11yLog.Warning($"[TNav] 已传送到黑风洞-沙中客 ({target.X:F0},{target.Y:F0},{target.Z:F0})");

                        // 2) 等流送加载（游戏线程外等）
                        Thread.Sleep(5000);

                        // 3) 落地后重新取玩家位置（传送可能被碰撞修正）
                        FVector newPos = default;
                        FThreading.RunOnGameThread(() =>
                        {
                            var p = WkUtils.GetControlledPawn();
                            if (p != null && !p.IsDestroyed) newPos = p.GetActorLocation();
                        });
                        A11yLog.Warning($"[TNav] 落地位置=({newPos.X:F0},{newPos.Y:F0},{newPos.Z:F0})");

                        // 4) 从新位置跑寻路测试
                        FThreading.RunOnGameThread(() =>
                        {
                            try
                            {
                                AreasData.TryLoad();
                                var targets = AreasData.GetNearby(newPos.X, newPos.Y, newPos.Z, new[] { "start", "teleport", "boss", "renwu" }, 3000);
                                A11yLog.Warning($"[TNav] 新区域附近目标: {targets.Count} 个");
                                var player2 = WkUtils.GetControlledPawn();
                                for (int i = 0; i < Math.Min(targets.Count, 5); i++)
                                {
                                    var t = targets[i];
                                    try
                                    {
                                        var points = b1.AIFuncLibForCS.FindPathToLocation(player2,
                                            new FVector(newPos.X, newPos.Y, newPos.Z),
                                            new FVector(t.X, t.Y, t.Z));
                                        int n = points?.Count ?? 0;
                                        double len = 0;
                                        if (n > 1)
                                            for (int p = 1; p < n; p++)
                                            {
                                                double dx = points[p].X - points[p - 1].X, dy = points[p].Y - points[p - 1].Y;
                                                len += Math.Sqrt(dx * dx + dy * dy);
                                            }
                                        A11yLog.Warning($"[TNav]   目标[{i}] {t.Name}: 路径点 {n} 个 全长 {len / 100f:F0}m");
                                        if (n > 0 && n <= 12)
                                        {
                                            var sb = new System.Text.StringBuilder("[TNav]   路径: ");
                                            foreach (var p in points) sb.Append($"({p.X:F0},{p.Y:F0},{p.Z:F0}) ");
                                            A11yLog.Warning(sb.ToString());
                                        }
                                    }
                                    catch (Exception ex)
                                    {
                                        A11yLog.Warning($"[TNav]   目标[{i}] {t.Name} 异常: {ex.Message}");
                                    }
                                }
                            }
                            catch (Exception ex)
                            {
                                A11yLog.Error($"[TNav] 寻路测试异常: {ex}");
                            }
                        });

                        // 5) 传回原位
                        Thread.Sleep(1500);
                        FThreading.RunOnGameThread(() =>
                        {
                            var p = WkUtils.GetControlledPawn();
                            if (p != null && !p.IsDestroyed) p.SetActorLocation(origin, false, out var h2, true);
                        });
                        A11yLog.Warning("[TNav] 已传回原位");
                        A11yLog.Warning("[TNav] === 探针结束 ===");
                    }
                    catch (Exception ex)
                    {
                        A11yLog.Error($"[TNav] 探针异常: {ex}");
                    }
                });
            }
            catch { }
        });
    }

    // ── 传送辅助（F8）：传送到指定土地庙（F7 路线跟随测试用） ──

    static readonly (string name, float x, float y, float z)[] _teleportPoints =
    {
        ("关卡起点", -59315, 21804, -2114),
        ("黑风洞-沙中客", -64231, 28626, 8183),
        ("苍狼林-前山", -35128, 18013, -809),
        ("黑风洞-黑风山", -84970, 59926, -71),
        ("黑风洞", -27493, 70685, -2430),
        ("黑风洞-金池长老", -13272, 92032, -1732),
        ("黑风山-苍狼林", -15707, 23245, 1743),
        ("苍狼林-观音禅院", 1319, 64694, 1093),
        ("苍狼林-高岗", -471, 54654, 1329),
        ("黑风洞-翠竹林", -61964, 64543, -1650),
    };
    static int _teleportIdx;

    /// <summary>F8：传送到下一个土地庙（循环）。附带锁血防掉血。</summary>
    public static void TeleportNextShrine()
    {
        var p = _teleportPoints[_teleportIdx % _teleportPoints.Length];
        _teleportIdx++;
        A11yLog.Warning($"[Teleport] 传送到 {p.name} ({p.x},{p.y},{p.z})");
        A11yTolk.Speak($"正在传送到{p.name}", true);
        NavigationProbe.StartHealthLock();
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                FThreading.RunOnGameThread(() =>
                {
                    try
                    {
                        var player = WkUtils.GetControlledPawn();
                        if (player == null || player.IsDestroyed) return;
                        player.SetActorLocation(new FVector(p.x, p.y, p.z), false, out var h, true);
                        A11yLog.Warning($"[Teleport] 落地完成");
                    }
                    catch (Exception ex)
                    {
                        A11yLog.Error($"[Teleport] 异常: {ex.Message}");
                    }
                });
                Thread.Sleep(3000);
                NavigationProbe.StopHealthLock();
            }
            catch { }
        });
    }

    // ── 交互物名字探针（Ctrl+D9）：dump 最近采集物/交互物的全部候选名字来源 ──

    /// <summary>
    /// 交互物名字探针（2026-08-06）：枚举附近交互物，逐项 dump：
    ///   ① BUC_InteractData.InteractiveUnitCommDesc.Name（本地化 key 原文 + 解析结果）
    ///   ② InteractiveUnitID / RewardDropID（掉落配置）
    ///   ③ CollectionDropDesc 掉落表（RewardDropID 匹配 → ItemId → GetItemDesc 物品名）
    ///   ④ HandbookCardID → CardDesc（影神图卡片名）
    /// 用于确认"采集物测试"这类开发遗留名背后是否有真实名字可替代。
    /// </summary>
    public static void ProbeInteractNames()
    {
        A11yLog.Warning("[InteractName] === 交互物名字探针开始 ===");
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                FThreading.RunOnGameThread(() =>
                {
                    try
                    {
                        var player = WkUtils.GetControlledPawn();
                        if (player == null || player.IsDestroyed) return;
                        var ppos = player.GetActorLocation();
                        var all = WorldEntityScanner.GetInteractableActors();
                        // 就近排序
                        all.Sort((a, b) =>
                        {
                            double da = System.Math.Sqrt(System.Math.Pow(a.GetActorLocation().X - ppos.X, 2) + System.Math.Pow(a.GetActorLocation().Y - ppos.Y, 2));
                            double db = System.Math.Sqrt(System.Math.Pow(b.GetActorLocation().X - ppos.X, 2) + System.Math.Pow(b.GetActorLocation().Y - ppos.Y, 2));
                            return da.CompareTo(db);
                        });
                        int shown = 0;
                        foreach (var actor in all)
                        {
                            if (shown >= 8) break;
                            try
                            {
                                var data = BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(actor);
                                if (data == null || data.InteractiveUnitCommDesc == null) continue;
                                var cd = data.InteractiveUnitCommDesc;
                                var pos = actor.GetActorLocation();
                                double dist = System.Math.Sqrt(System.Math.Pow(pos.X - ppos.X, 2) + System.Math.Pow(pos.Y - ppos.Y, 2)) / 100.0;
                                if (dist > 30) continue;
                                shown++;
                                A11yLog.Warning($"[InteractName] --- 距离{dist:F0}m 类型={cd.InteractType} UnitID={data.InteractiveUnitID} RewardDropID={data.RewardDropID} HandbookCardID={cd.HandbookCardID}");
                                A11yLog.Warning($"[InteractName]    Name原文='{cd.Name}'");
                                var resolved = B1WidgetResolvers.ResolveFText(cd.Name);
                                A11yLog.Warning($"[InteractName]    Name解析='{resolved}'");

                                // ⑨ 交互状态（宝箱已开判断）：InteractUnitStatePersistent == AfterInactive(3)
                                try
                                {
                                    var istate = data.InteractUnitStatePersistent;
                                    var istateNow = data.InteractUnitState;
                                    A11yLog.Warning($"[InteractName]    交互状态: Persistent={istate}({(int)istate}) 当前={istateNow}({(int)istateNow}) AfterInactive={(int)EBGUInteractUnitState.AfterInactive} 已开判定={EnvironmentScanner.IsInteractDone(actor)}");
                                }
                                catch (Exception ex) { A11yLog.Warning($"[InteractName]    交互状态读取异常: {ex.Message}"); }

                                // ⑤ actor 配置组件 BUS_InteractComp.RewardDropID（native 属性，可能比 ECS 数据更完整）
                                int compDropId = -1;
                                try
                                {
                                    var cls = UClass.GetClass(typeof(BUS_InteractComp));
                                    var comps = actor.GetComponentsByClass(cls);
                                    if (comps != null && comps.Count > 0)
                                    {
                                        var comp = comps[0];
                                        compDropId = (int)(comp.GetType().GetProperty("RewardDropID")?.GetValue(comp) ?? -1);
                                        A11yLog.Warning($"[InteractName]    配置组件BUS_InteractComp.RewardDropID={compDropId}");
                                    }
                                    else A11yLog.Warning($"[InteractName]    无 BUS_InteractComp 组件");
                                }
                                catch (Exception ex) { A11yLog.Warning($"[InteractName]    配置组件读取异常: {ex.Message}"); }

                                // ⑥ 采集物专用组件 BUC_CollectionData.CollectionDropId（反编译确认：采集交互用它查掉落表）
                                int collectDropId = -1;
                                try
                                {
                                    var cd2 = BGU_DataUtil.GetReadOnlyData<BUC_CollectionData>(actor);
                                    if (cd2 != null)
                                    {
                                        collectDropId = cd2.CollectionDropId;
                                        A11yLog.Warning($"[InteractName]    采集组件BUC_CollectionData.CollectionDropId={collectDropId} 类型={cd2.CollectiontType} 质量={cd2.CollectionQuality} GroupId={cd2.GroupId}");
                                        // 直接查掉落表 → ItemId → 物品名
                                        if (collectDropId > 0)
                                        {
                                            try
                                            {
                                                var dd = b1.GameDBRuntime.GetCollectionDropDesc(collectDropId, 1);
                                                if (dd != null)
                                                {
                                                    A11yLog.Warning($"[InteractName]    掉落表(CollectionDropId={collectDropId},lv1): Id={dd.Id} DropLevel={dd.DropLevel} ItemId={dd.ItemId} DropRule={dd.DropRule} DropId={dd.DropId} Efx={dd.DropEfx}");
                                                    // ItemId 直接是物品
                                                    if (dd.ItemId > 0)
                                                    {
                                                        var itemDesc = b1.GameDBRuntime.GetItemDesc(dd.ItemId);
                                                        var itemName = B1WidgetResolvers.ResolveFText(itemDesc?.Name);
                                                        A11yLog.Warning($"[InteractName]    ★物品名='{itemName}' (ItemId={dd.ItemId})");
                                                    }
                                                    // DropId 指向通用掉落组表（FUStUnitDropDesc）
                                                    if (dd.DropId > 0)
                                                    {
                                                        var unitDrop = b1.GameDBRuntime.GetFUStUnitDropDesc(dd.DropId);
                                                        A11yLog.Warning($"[InteractName]    通用掉落组(FUStUnitDropDesc.DropId={dd.DropId}): {(unitDrop != null ? $"ID={unitDrop.ID} DropNum={unitDrop.DropNum} RoomIdx={unitDrop.RoomIdx}" : "null")}");
                                                    }
                                                }
                                                else A11yLog.Warning($"[InteractName]    掉落表(CollectionDropId={collectDropId}) 无记录");
                                            }
                                            catch (Exception ex) { A11yLog.Warning($"[InteractName]    掉落表查询异常: {ex.Message}"); }
                                        }

                                        // ⑧ 掉落物品名全链路验证（DropId → CommDropRuleDesc → randDrop[].ItemId / dropLib 递归）
                                        try
                                        {
                                            if (collectDropId > 0)
                                            {
                                                var dd8 = b1.GameDBRuntime.GetCollectionDropDesc(collectDropId, 1);
                                                if (dd8 != null && dd8.DropId > 0)
                                                {
                                                    var rule = b1.GameDBRuntime.GetCommDropRuleDesc(dd8.DropId);
                                                    if (rule != null)
                                                    {
                                                        A11yLog.Warning($"[InteractName]    掉落规则(DropId={dd8.DropId}): Type={rule.Type} randDrop数={rule.RandDrop.Count} dropLib数={rule.DropLib.Count} unique数={rule.UniqueDropOnce.Count}");
                                                        foreach (var it in rule.RandDrop)
                                                        {
                                                            var nm = b1.GameDBRuntime.GetItemDesc(it.ItemId);
                                                            A11yLog.Warning($"[InteractName]      randDrop: ItemId={it.ItemId} 名='{B1WidgetResolvers.ResolveFText(nm?.Name)}' x{it.MinNum}-{it.MaxNum} rate={it.Rate}");
                                                        }
                                                        // dropLib 递归一层
                                                        foreach (var lib in rule.DropLib)
                                                        {
                                                            try
                                                            {
                                                                var sub = b1.GameDBRuntime.GetCommDropRuleDesc(lib.DropId);
                                                                if (sub == null) { A11yLog.Warning($"[InteractName]      dropLib {lib.DropId} 无规则"); continue; }
                                                                foreach (var it in sub.RandDrop)
                                                                {
                                                                    var nm = b1.GameDBRuntime.GetItemDesc(it.ItemId);
                                                                    A11yLog.Warning($"[InteractName]      dropLib[{lib.DropId}]->randDrop: ItemId={it.ItemId} 名='{B1WidgetResolvers.ResolveFText(nm?.Name)}'");
                                                                }
                                                            }
                                                            catch { }
                                                        }
                                                    }
                                                    else A11yLog.Warning($"[InteractName]    掉落规则(DropId={dd8.DropId}) null");
                                                }
                                            }
                                        }
                                        catch (Exception ex) { A11yLog.Warning($"[InteractName]    掉落规则查询异常: {ex.Message}"); }

                                        // ⑦ 采集生成信息表（FUStCollectionSpawnInfoDesc.CollectionName——游戏表里的采集物名字！）
                                        try
                                        {
                                            // 按 GroupId 查采集组名
                                            try
                                            {
                                                var group = b1.BGW_GameDB.GetCollectionSpawnGroupDescByID(cd2.GroupId);
                                                if (group != null)
                                                {
                                                    A11yLog.Warning($"[InteractName]    采集组(GroupId={cd2.GroupId}): ID={group.ID} MapName={group.MapName} GroupName='{group.GroupName}'");
                                                }
                                                else A11yLog.Warning($"[InteractName]    采集组(GroupId={cd2.GroupId}) 无记录");
                                            }
                                            catch (Exception ex) { A11yLog.Warning($"[InteractName]    采集组查询异常: {ex.Message}"); }
                                            // 按 Guid 精确查采集信息（含 CollectionName 真名）
                                            try
                                            {
                                                var guidData = BGU_DataUtil.GetReadOnlyData<BUC_GuidData>(actor);
                                                if (guidData != null)
                                                {
                                                    var guid = string.IsNullOrEmpty(guidData.UnitRandomGuid)
                                                        ? guidData.UnitFixedGuid.ToString()
                                                        : guidData.UnitRandomGuid;
                                                    A11yLog.Warning($"[InteractName]    Guid: Fixed='{guidData.UnitFixedGuid}' Random='{guidData.UnitRandomGuid}' Final='{guid}'");
                                                    var info = b1.BGW_GameDB.GetCollectionSpawnInfoDesc(guid);
                                                    A11yLog.Warning($"[InteractName]    采集信息(Guid='{guid}'): {(info != null ? $"CollectionName='{info.CollectionName}' MapName={info.MapName} GroupId={info.GroupId} TaskId={info.TaskId}" : "null")}");
                                                }
                                                else A11yLog.Warning($"[InteractName]    无 BUC_GuidData 组件");
                                            }
                                            catch (Exception ex) { A11yLog.Warning($"[InteractName]    Guid 查询异常: {ex.Message}"); }
                                        }
                                        catch (Exception ex) { A11yLog.Warning($"[InteractName]    采集信息查询异常: {ex.Message}"); }
                                    }
                                    else A11yLog.Warning($"[InteractName]    无 BUC_CollectionData 组件(非采集物)");
                                }
                                catch (Exception ex) { A11yLog.Warning($"[InteractName]    采集组件读取异常: {ex.Message}"); }

                                // ③ 掉落表：RewardDropID（ECS 或配置组件）→ CollectionDropDesc.ItemId → GetItemDesc
                                try
                                {
                                    int dropId = data.RewardDropID > 0 ? data.RewardDropID : compDropId;
                                    var tb = b1.GameDBRuntime.GetTBCollectionDropDesc();
                                    if (tb != null && dropId > 0)
                                    {
                                        bool hit = false;
                                        foreach (var dd in tb.List)
                                        {
                                            if (dd.Id == dropId || dd.DropId == dropId)
                                            {
                                                hit = true;
                                                A11yLog.Warning($"[InteractName]    掉落表命中: Id={dd.Id} DropId={dd.DropId} ItemId={dd.ItemId} DropLevel={dd.DropLevel}");
                                                if (dd.ItemId > 0)
                                                {
                                                    var itemDesc = b1.GameDBRuntime.GetItemDesc(dd.ItemId);
                                                    var itemName = B1WidgetResolvers.ResolveFText(itemDesc?.Name);
                                                    A11yLog.Warning($"[InteractName]    物品名='{itemName}' (ItemId={dd.ItemId})");
                                                }
                                                break;
                                            }
                                        }
                                        if (!hit) A11yLog.Warning($"[InteractName]    掉落表无匹配 (DropId={dropId})，全表共{tb.List.Count}条");
                                    }
                                    else A11yLog.Warning($"[InteractName]    无掉落表/无 DropId(ECS={data.RewardDropID} 组件={compDropId})");
                                }
                                catch (Exception ex) { A11yLog.Warning($"[InteractName]    掉落表查询异常: {ex.Message}"); }

                                // ④ 图鉴卡：HandbookCardID → CardDesc.UnitName
                                try
                                {
                                    if (cd.HandbookCardID > 0)
                                    {
                                        var card = b1.GameDBRuntime.GetCardDesc(cd.HandbookCardID);
                                        var cardName = B1WidgetResolvers.ResolveFText(card?.UnitName);
                                        A11yLog.Warning($"[InteractName]    图鉴名='{cardName}' (CardID={cd.HandbookCardID})");
                                    }
                                }
                                catch (Exception ex) { A11yLog.Warning($"[InteractName]    图鉴查询异常: {ex.Message}"); }
                            }
                            catch (Exception ex) { A11yLog.Warning($"[InteractName]   条目异常: {ex.Message}"); }
                        }
                        A11yLog.Warning("[InteractName] === 探针结束 ===");
                    }
                    catch (Exception ex)
                    {
                        A11yLog.Error($"[InteractName] 探针异常: {ex}");
                    }
                });
            }
            catch { }
        });
    }
}
