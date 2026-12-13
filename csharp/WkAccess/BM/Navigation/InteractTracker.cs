using System.Collections.Generic;
using b1.ECS;
using b1.EventDelDefine;   // 2026-10-12：Del_Void_Actor / Del_EnterInteractActiveArea / Del_Param_APawn
using WkAccess.A11y;
using WkAccess.A11y.UE;    // WkUtils（取玩家 pawn / 世界）

namespace WkAccess.BM.Navigation;

/// <summary>
/// 交互物跟踪器：从 H_TickForInteractiveActor 补丁获取游戏维护的
/// 全量交互列表（BPC_PlayerInteractData.InteractiveActors）——权威信号，只读不干预。
///
/// <para><b>2026-10-12 性能改造 §2.1：清单改成事件驱动增量维护</b>。替掉的是原"挂在游戏每帧函数后置上、
/// 每 100 毫秒全量重建一次 + count 闸"那一套——数据本体自己没有任何通知
/// （<c>b1\BPC_PlayerInteractData.cs:11</c> 的 <c>InteractiveActors</c> 是裸字段，
/// <c>:59-64</c> 的 <c>OnUnPersistentDestroy</c> 直接 <c>Clear()</c>，<c>EntitySharedRefList</c> 无 event）。
/// 现在订玩家 pawn 事件集上的三条事件（<b>官方就是靠它们维护同一份清单</b>，
/// <c>b1\BPS_PlayerInteractComp.cs:65-67</c> 订阅 → <c>:419-439</c> 增删）：
/// <list type="bullet">
/// <item><c>Evt_EnterInteractiveArea</c>（声明 <c>b1\BUS_EventCollectionCS.cs:2590</c>，<c>Del_Void_Actor</c>，
/// 发点 <c>BUS_InteractCompImpl.cs:431</c>）→ 增量加一个；</item>
/// <item><c>Evt_LeaveInteractiveArea</c>（声明 <c>:2593</c>，发点 <c>:455</c>（走远出交互角/距离）、
/// 组件状态变化那条在 <c>:895</c>）→ 增量删一个；</item>
/// <item><c>Evt_LeaveActiveArea</c>（声明 <c>:2162</c>，<c>Del_EnterInteractActiveArea</c>，
/// 发点 <c>:300-301</c>（交互组件 OnEndPlay，销毁）、<c>:475-476</c>（走远出可交互区））——
/// 官方同样拿它当"离开交互清单"用（<c>BPS_PlayerInteractComp.cs:429-432</c>）。</item>
/// </list>
/// 订阅/消费先例：<c>b1.UI\GSUIActorMgr.cs:202-203</c>。</para>
///
/// <para><b>兜底一条都不省</b>：换图清空整份清单、交互组件消失都没有通知，所以补丁那一拍<b>仍然每帧进来一次</b>，
/// 只是事件订上后 2 秒才真正做一次全量重建（空闲帧开销 = 一次 bool + 一次 TickCount 比较，零 UE 调用）；
/// 事件订不上（玩家 pawn/事件集没就绪）时整支退回老路径（100ms + count 闸），功能与改造前一模一样。</para>
///
/// <para><b>订阅挂谁</b>：三条事件都发在<b>玩家 pawn</b> 的事件集上，换人/变身/换图必须重挂——
/// 即时路径是 <c>Evt_BPS_OnControlledPawnChange</c>（声明 <c>b1\BPS_EventCollectionCS.cs:102</c>，
/// 发点 <c>b1\BGUFuncLibPlayer.cs:43/72</c>），2 秒对账那一拍再按引用比对兜一道。</para>
/// </summary>
public static class InteractTracker
{
    // 交互物集合：actor（引用相等）→ 交互类型
    static readonly Dictionary<AActor, EInteractType> _interactables = new(new ActorRefComparer());

    /// <summary>由 Tick 补丁每帧更新全量交互列表。
    /// 2026-08-11 回退：原"变化检测"优化用反射调 Actor() 解析 actor，反射失败 → 列表永久为空 →
    /// X 键交互守卫失效（土地庙前按 X 仍播血量，用户实锤）。功能优先，恢复无条件重建 + 编译期调用。
    /// 2026-08-21 性能优化：改为 100ms 重建一次（时间节流，不碰数据来源与判定逻辑）。
    /// 原每帧无条件重建是 mod 最大常驻开销（60Hz × 字典清空重填 + 每交互物 ECS 查询 +
    /// 托管包装分配）；附近交互列表变化很慢，100ms 延迟对 X 键守卫/扫描完全不可感知。
    /// 2026-10-12 §2.1：事件主干接管（见类注释）——订上后本函数只剩 2 秒一次的全量对账；
    /// 那套 100ms + count 闸只服务"事件订不上"的兜底路径。</summary>
    public static void UpdateFrom(EntitySharedRefList? list)
    {
        if (!_eventDriven) TryInit();

        var now = Environment.TickCount;
        if (_eventDriven)
        {
            // 事件主干：增量维护已经就位，这里只做低频对账（换图清空 / 组件消失 / 漏事件）。
            // 空闲帧的开销就是下面这一行比较：零 UE 调用。
            if (!_forceRebuild && now - _lastRebuildMs < RECONCILE_INTERVAL_MS) return;
            _lastRebuildMs = now;
            RebindPawnIfChanged();   // 换 pawn 的安全网（即时路径是换 pawn 事件回调）
            Rebuild(list);
            _forceRebuild = false;   // 刚订上/刚换 pawn 的那一次已经在这里补上了
            return;
        }

        // 事件订不上：老路径原样兜底（100ms + count 闸）
        if (now - _lastRebuildMs < REBUILD_INTERVAL_MS) return;
        _lastRebuildMs = now;
        int count = list?.Count ?? 0;
        if (count == _lastCount) return;   // 交互列表没变化：跳过重建
        _lastCount = count;
        Rebuild(list);
    }

    /// <summary>全量重建（唯一的"清单来自游戏列表"的入口：订阅那一刻 / 低频对账 / 兜底老路径都走它）。</summary>
    static void Rebuild(EntitySharedRefList? list)
    {
        lock (_interactables)
        {
            _interactables.Clear();
            if (list == null) return;
            foreach (var entityRef in list)
            {
                try
                {
                    var actor = entityRef.Actor();
                    if (actor == null || actor.IsDestroyed) continue;
                    _interactables[actor] = GetInteractType(actor);
                }
                catch { }
            }
        }
    }

    /// <summary>获取当前所有交互物（actor + 类型）。</summary>
    public static IEnumerable<(AActor Actor, EInteractType Type)> GetInteractables()
    {
        List<(AActor, EInteractType)> snapshot;
        lock (_interactables) snapshot = _interactables.Select(kv => (kv.Key, kv.Value)).ToList();
        return snapshot;
    }

    /// <summary>交互类型（BUC_InteractData.InteractiveUnitCommDesc.InteractType）。</summary>
    static EInteractType GetInteractType(AActor actor)
    {
        try
        {
            var data = BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(actor);
            if (data?.InteractiveUnitCommDesc != null) return data.InteractiveUnitCommDesc.InteractType;
        }
        catch { }
        return EInteractType.None;
    }

    // ════════════════ 事件主干（2026-10-12 性能改造 §2.1）════════════════════

    static long _lastRebuildMs;
    const int REBUILD_INTERVAL_MS = 100;
    /// <summary>上次更新的条目数（2026-08-27 性能优化：交互列表绝大多数帧不变，
    /// count 相同直接跳过重建——省掉全量 Clear+重填+每交互物 ECS 查询；
    /// count 变化（拾取/掉落/进出范围）才重建。同进同出的极端情况延迟一个周期更新，
    /// 100ms 对 X 键守卫/扫描完全不可感知）。<b>2026-10-12 起只服务兜底老路径</b>。</summary>
    static int _lastCount = -1;

    /// <summary>事件订上后全量对账的间隔（老口径是 100ms）。换图/组件消失没有通知，
    /// 2 秒内兜住：X 键守卫与扫描读的是"附近有没有可交互物"，2 秒的最坏延迟对它们是可感知门限以外。</summary>
    const int RECONCILE_INTERVAL_MS = 2000;

    static bool _eventDriven;
    static bool _forceRebuild;      // 刚订上 / 刚换 pawn：下一次调用必须全量重建一次
    static bool _firstEventLogged;  // 第一次真收到事件留一行 Info（"订上了"与"事件真在来"是两件事）

    /// <summary>事件主干是否已接管（订上那一刻置位）。</summary>
    public static bool EventDriven => _eventDriven;

    static BUS_GSEventCollection? _pawnCol;   // 当前操控 pawn 的事件集
    static AActor? _subPawn;                  // 已挂在哪只 pawn 上（换人按引用比对重挂）
    static Del_Void_Actor? _onEnter, _onLeave;
    static Del_EnterInteractActiveArea? _onLeaveActive;
    static Del_EnterInteractActiveArea? _onEnterActive;   // 2026-12-12：宝箱任意角度交互靠它提前动手
    static BPS_GSEventCollection? _playerCol; // 玩家集子（只用它接"换 pawn"通知）
    static Del_Param_APawn? _onPawnChange;

    /// <summary>补订事件（幂等；失败返回 false，由老路径兜底）。</summary>
    static bool TryInit()
    {
        if (_eventDriven) return true;
        try
        {
            var pawn = WkUtils.GetControlledPawn();
            if (pawn == null || pawn.IsDestroyed) return false;
            if (!HookPawnEvents(pawn)) return false;   // 玩家 pawn 事件集没就绪：下一帧再试
            SubscribePawnChange();
            _eventDriven = true;
            _forceRebuild = true;   // 订上那一刻立刻按老办法全量快照一次
            A11yLog.Info("[InteractTracker] ✅ 已订阅 Evt_EnterInteractiveArea / Evt_LeaveInteractiveArea / "
                         + "Evt_LeaveActiveArea（玩家 pawn 事件集，交互清单改增量维护）");
            return true;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[InteractTracker] 订阅失败（老 100ms 全量重建照跑）: {ex.Message}");
            return false;
        }
    }

    /// <summary>把三条事件挂到指定 pawn 的事件集上（先退订旧的）。false = 事件集没就绪。
    /// <b>只能 <c>+=</c></b>：这几个 Evt_* 是"getter 返回缓存包装对象、setter 空实现"的属性
    /// （<c>b1\BUS_GSEventCollection.cs:19815-19847</c>），官方也用 <c>Delegate.Combine</c>。</summary>
    static bool HookPawnEvents(AActor pawn)
    {
        UnhookPawnEvents();
        var col = BUS_EventCollectionCS.Get(pawn);
        if (col == null) return false;
        _onEnter ??= OnEnterInteractiveArea;
        _onLeave ??= OnLeaveInteractiveArea;
        _onLeaveActive ??= OnLeaveActiveArea;
        _onEnterActive ??= OnEnterActiveArea;
        col.Evt_EnterInteractiveArea += _onEnter;
        col.Evt_LeaveInteractiveArea += _onLeave;
        col.Evt_LeaveActiveArea += _onLeaveActive;
        col.Evt_EnterActiveArea += _onEnterActive;
        _pawnCol = col;
        _subPawn = pawn;
        return true;
    }

    static void UnhookPawnEvents()
    {
        try
        {
            if (_pawnCol != null)
            {
                if (_onEnter != null) _pawnCol.Evt_EnterInteractiveArea -= _onEnter;
                if (_onLeave != null) _pawnCol.Evt_LeaveInteractiveArea -= _onLeave;
                if (_onLeaveActive != null) _pawnCol.Evt_LeaveActiveArea -= _onLeaveActive;
                if (_onEnterActive != null) _pawnCol.Evt_EnterActiveArea -= _onEnterActive;
            }
        }
        catch { }
        _pawnCol = null;
        _subPawn = null;
    }

    /// <summary>订"操控的 pawn 变了"（声明 <c>BPS_EventCollectionCS.cs:102</c>，发点
    /// <c>BGUFuncLibPlayer.cs:43/72</c>）：换人/变身当拍把三条事件搬到新 pawn 的集子上。
    /// 订不上不影响主干（2 秒对账那一拍按引用比对照样会重挂）。</summary>
    static void SubscribePawnChange()
    {
        try
        {
            var world = WkUtils.GetWorld();
            if (world == null) return;
            var col = BPS_EventCollectionCS.GetLocal(world);
            if (col == null) return;
            _onPawnChange ??= OnControlledPawnChange;
            col.Evt_BPS_OnControlledPawnChange += _onPawnChange;   // 只能 +=
            _playerCol = col;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[InteractTracker] 换 pawn 订阅失败（2 秒对账兜底照跑）: {ex.Message}");
        }
    }

    /// <summary>换人/变身：重挂三条事件并请求一次全量重建（新 pawn 的清单从头来）。</summary>
    static void OnControlledPawnChange(APawn pawn)
    {
        try
        {
            var actor = pawn as AActor;
            if (actor == null || actor.IsDestroyed) return;
            if (ReferenceEquals(actor, _subPawn)) return;
            if (!HookPawnEvents(actor)) return;
            _forceRebuild = true;   // 下一帧补丁那一拍全量重建
            A11yLog.Info("[InteractTracker] 🔄 操控 pawn 变了：交互清单三条事件已重挂");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[InteractTracker] 换 pawn 重挂异常: {ex.Message}");
        }
    }

    /// <summary>2 秒对账那一拍的安全网：pawn 换了（事件漏了/没订上）就重挂。返回 true = 真换了。
    /// 只在低频那一拍调，所以这里问 UE 不影响空闲帧开销。</summary>
    static bool RebindPawnIfChanged()
    {
        try
        {
            var pawn = WkUtils.GetControlledPawn();
            if (pawn == null || pawn.IsDestroyed || ReferenceEquals(pawn, _subPawn)) return false;
            if (!HookPawnEvents(pawn)) return false;
            _forceRebuild = true;
            A11yLog.Info("[InteractTracker] 🔄 操控 pawn 变了（对账发现）：交互清单三条事件已重挂");
            return true;
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[InteractTracker] 换 pawn 重挂异常: {ex.Message}");
            return false;
        }
    }

    /// <summary>交互物进范围（玩家 pawn 集子，载荷 = 交互物 actor）。</summary>
    static void OnEnterInteractiveArea(AActor actor)
    {
        if (actor == null || actor.IsDestroyed) return;
        NoteFirstEvent("Evt_EnterInteractiveArea");
        lock (_interactables) _interactables[actor] = GetInteractType(actor);
    }

    /// <summary>交互物离开交互范围（玩家 pawn 集子，载荷 = 交互物 actor）。</summary>
    static void OnLeaveInteractiveArea(AActor actor)
    {
        if (actor == null) return;
        NoteFirstEvent("Evt_LeaveInteractiveArea");
        lock (_interactables) _interactables.Remove(actor);
    }

    /// <summary>离开可交互区（载荷 = (交互物, 交互类型)）：官方同样当"离开清单"处理
    /// （<c>BPS_PlayerInteractComp.cs:429-432</c> → <c>:434-438</c>），交互组件销毁也走这条。</summary>
    static void OnLeaveActiveArea(AActor actor, EInteractType type)
    {
        if (actor == null) return;
        NoteFirstEvent("Evt_LeaveActiveArea");
        lock (_interactables) _interactables.Remove(actor);
    }

    /// <summary>进入可激活区（载荷 = (交互物, 交互类型)，与离开同一套委托类型）：2026-12-12 新订。
    /// 物件按 <c>ActivableDistance</c> 进这个区、与角度无关，是目前唯一早于"够得着"的信号，
    /// 「简易交互」（<see cref="SimpleInteract"/>）靠它提前放宽角度。</summary>
    static void OnEnterActiveArea(AActor actor, EInteractType type)
    {
        if (actor == null || actor.IsDestroyed) return;
        NoteFirstEvent("Evt_EnterActiveArea");
        try { SimpleInteract.OnEnterActiveArea(actor, type); } catch { }
    }

    /// <summary>第一次真收到事件留一行 Info（订阅成功 ≠ 事件真在来；对账用，只一行）。</summary>
    static void NoteFirstEvent(string name)
    {
        if (_firstEventLogged) return;
        _firstEventLogged = true;
        A11yLog.Info($"[InteractTracker] 📣 首次收到 {name}：交互清单增量维护已生效");
    }

    /// <summary>热重载/卸载退订（2026-10-12 §2.1）。
    /// <b>待接线</b>：<c>ModMain.Stop()</c> 里补一行 <c>InteractTracker.Stop();</c>（那个文件不在本次改造范围）。</summary>
    public static void Stop()
    {
        UnhookPawnEvents();
        try
        {
            if (_playerCol != null && _onPawnChange != null)
                _playerCol.Evt_BPS_OnControlledPawnChange -= _onPawnChange;
        }
        catch { }
        _playerCol = null;
        _onPawnChange = null;
        _onEnter = _onLeave = null;
        _onLeaveActive = null;
        _onEnterActive = null;
        _eventDriven = false;
        _forceRebuild = false;
        _firstEventLogged = false;
        _lastCount = -1;
        lock (_interactables) _interactables.Clear();
    }
}

/// <summary>AActor 引用相等比较器。</summary>
internal sealed class ActorRefComparer : IEqualityComparer<AActor>
{
    public bool Equals(AActor? a, AActor? b) => ReferenceEquals(a, b);
    public int GetHashCode(AActor o) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o);
}
