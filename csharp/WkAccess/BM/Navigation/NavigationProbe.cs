using System.Collections.Generic;
using System.Text;
using System.Threading;
using WkAccess.A11y;
using WkAccess.A11y.UE;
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
                        var dist = new Dictionary<byte, int>();
                        foreach (var kv in map)
                        {
                            dist[kv.Value] = dist.TryGetValue(kv.Value, out var c) ? c + 1 : 1;
                            n++;
                        }
                        A11yLog.Warning($"[MapData] Detail: 像素总数={n}");
                        foreach (var kv in dist.OrderBy(k => k.Key))
                            A11yLog.Warning($"[MapData]   值 {kv.Key} = {kv.Value} 像素 ({kv.Value * 100.0 / n:F1}%)");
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
}
