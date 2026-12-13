using b1.ECS;
using BtlB1;
using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Navigation;

/// <summary>
/// <b>简易交互</b>（2026-12-12 建，原名"宝箱任意角度交互" `ChestAngle`；2026-12-13 用户要求
/// 扩到<b>建筑物与交互物</b>、菜单名改成「简易交互」）：玩家一走进任何一个交互物的"可激活区"，
/// 就把这只物件的交互判定角度改成 360°，之后走到够得着的地方、**随便哪个方向**都能按交互键。
///
/// <para><b>为什么卡的是角度</b>：游戏判"能不能按交互键"两个条件（反编译口径见
/// <see cref="InteractLanding"/> 类注释）：① 离交互锚点 ≤ <c>InteractDistance</c>（宝箱 3 米、
/// 寺门 2.5~3 米、土地庙 6 米）；② 人在物件正面 <c>InteractAngle/2</c> 的锥内
/// （实测宝箱/棺材 120°、土地庙 150°、门 180°）。盲人跟着路线能走到物件边——<b>距离不是问题，
/// 问题是"对着它"这件事没声音可循</b>。所以这里只放宽②，距离一个字不动。</para>
///
/// <para><b>触发时机</b>：玩家 pawn 事件集上的 <c>Evt_EnterActiveArea</c>（物件按自己的
/// <c>ActivableDistance</c> 进这个区，与角度无关，所以人还没转对就会到；宝箱实测 9.6/9.9 米触发）。
/// 收到当下改完，玩家再往前走到够得着的位置，任意方向都能按。**事件驱动，零轮询**。</para>
///
/// <para><b>2026-12-13 扩范围</b>：原来是"只认箱子"（类名带 Box/Chest/Coffin 或 StrangeBox），
/// 现在<b>所有带交互数据的物件一律放宽</b>——建筑、门、土地庙、采集物、NPC、特殊宝箱都算，
/// 用户口径「这个功能对建筑物和交互物都生效」。代价说清楚：门、土地庙这类原本只要 150~180°
/// 的物件，现在背后也能按开（只影响"能不能按"，不影响按了之后干什么）。</para>
///
/// <para><b>可逆</b>：开关关掉就把改过的角度写回原值（不重启游戏）。
/// <b>配置 ID 仍是 <c>nav.chestReach</c></b>：它随 v1.5.0 发布过，改 ID 会让玩家存过的
/// "关掉"记录失效、静默回到开，所以只改显示名、不动键名。</para>
/// </summary>
public static class SimpleInteract
{
    /// <summary>目标扇形总角度（度）：360 = 任意方向。</summary>
    public const float TargetDeg = 360f;

    /// <summary>总开关，绑「设置 → 导航辅助 → 简易交互」。</summary>
    public static bool Enabled = true;

    static readonly List<(FUStInteractiveUnitCommDesc Desc, float OldDeg, int Uid)> _original = new();
    static readonly HashSet<int> _done = new();
    static int _logBudget = 20;   // 扩到"所有交互物"之后种类变多，日志留 20 行够对账

    /// <summary>设置项入口：关掉 = 把改过的全部还原。</summary>
    public static void SetEnabled(bool on)
    {
        Enabled = on;
        if (!on) RestoreAll();
    }

    /// <summary>交互物进"可激活区"当拍调用（早于"够得着"，所以来得及改）。</summary>
    public static void OnEnterActiveArea(AActor actor, EInteractType type)
    {
        if (!Enabled) return;
        try
        {
            var data = BGU_DataUtil.GetReadOnlyData<BUC_InteractData>(actor);
            var desc = data?.InteractiveUnitCommDesc;
            if (desc == null) return;

            int uid = data!.InteractiveUnitID;
            if (uid == 0) return;                       // 没 id 的不动：宁可不放宽，也不乱写
            if (!_done.Add(uid)) return;                // 同一只只算一次（同一类共用一份配置）

            float old = desc.InteractAngle;
            if (old <= 0f)
            {
                // 配置里没有角度（InteractLanding 把 0 当"配置缺失"）：不猜，原样不动
                Log($"[简易交互] 跳过 uid={uid} {SafeClassName(actor)}：配置角度是 {old:F0}");
                return;
            }
            if (old >= TargetDeg) return;               // 已经是 360（同类共用一份配置）

            desc.InteractAngle = TargetDeg;
            float now = desc.InteractAngle;
            if (now < TargetDeg)
            {
                Log($"[简易交互] 放宽失败 uid={uid} {SafeClassName(actor)} 写后读回={now:F0}");
                return;
            }
            _original.Add((desc, old, uid));
            Log($"[简易交互] 放宽 uid={uid} {SafeClassName(actor)} 类型={type} 角度 {old:F0}→{now:F0}");
        }
        catch (Exception ex)
        {
            Log($"[简易交互] 处理异常: {ex.GetType().Name} {ex.Message}");
        }
    }

    static void RestoreAll()
    {
        int n = _original.Count;
        foreach (var (desc, old, _) in _original)
        {
            try { desc.InteractAngle = old; } catch { }
        }
        _original.Clear();
        _done.Clear();
        if (n > 0) Log($"[简易交互] 已还原 {n} 种物件的原角度");
    }

    static string SafeClassName(AActor actor)
    {
        try { return WkUtils.GetClassName(actor); } catch { return "?"; }
    }

    static void Log(string s)
    {
        if (_logBudget <= 0) return;
        _logBudget--;
        try { A11yLog.Info(s); } catch { }
    }
}
