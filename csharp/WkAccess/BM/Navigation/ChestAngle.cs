using b1.ECS;
using BtlB1;
using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 宝箱任意角度交互（2026-12-12 用户定稿）：玩家一走近宝箱，就把这只箱子的交互判定角度
/// 从 120°（正中面 ±60°）改成 360°，之后站在 3 米内任何方向按交互键都能开。
///
/// <para><b>为什么卡的是角度</b>：游戏判"能不能按交互键"两个条件（反编译口径见
/// <see cref="InteractLanding"/> 类注释）：① 离交互锚点 ≤ <c>InteractDistance</c>（宝箱 3 米）；
/// ② 人在物件正面 <c>InteractAngle/2</c> 的锥内（宝箱 120°）。盲人跟着路线能走到箱子边
/// ——距离不是问题，问题是"对着它"这件事没声音可循。所以这里只放宽②，距离一个字不动。</para>
///
/// <para><b>触发时机</b>：玩家 pawn 事件集上的 <c>Evt_EnterActiveArea</c>（宝箱按
/// <c>ActivableDistance</c> 10 米进这个区，与角度无关，所以人还没转对就会到；2026-12-12 实测
/// 两次分别是 9.6 米和 9.9 米触发）。收到当下改完，玩家再往前走到 3 米内，任意方向都能按开。
/// **事件驱动，零轮询**。</para>
///
/// <para><b>只认箱子</b>：按类名认（TreasureBox / Chest / Coffin / Box），外加 <c>StrangeBox</c>
/// 类型。门（<c>BPO_Door02_C</c>）也是 StandardObj 类型，类型不能当判据；土地庙、采集物、NPC 一概不碰。</para>
///
/// <para><b>可逆</b>：开关关掉就把改过的角度写回原值（不重启游戏）。</para>
/// </summary>
public static class ChestAngle
{
    /// <summary>目标扇形总角度（度）：360 = 任意方向。</summary>
    public const float TargetDeg = 360f;

    /// <summary>总开关，绑「设置 → 导航辅助 → 宝箱简易交互」。</summary>
    public static bool Enabled = true;

    static readonly List<(FUStInteractiveUnitCommDesc Desc, float OldDeg, int Uid)> _original = new();
    static readonly HashSet<int> _done = new();
    static int _logBudget = 12;

    /// <summary>设置项入口：关掉 = 把改过的全部还原。</summary>
    public static void SetEnabled(bool on)
    {
        Enabled = on;
        if (!on) RestoreAll();
    }

    /// <summary>交互物进"可激活区"当拍调用（宝箱 10 米，早于"够得着"）。</summary>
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

            string cls = SafeClassName(actor);
            if (!IsChest(cls, type, desc.InteractType)) return;

            if (_done.Contains(uid)) return;
            _done.Add(uid);

            float old = desc.InteractAngle;
            if (old >= TargetDeg) return;               // 已经是 360（同类共用一份配置）

            desc.InteractAngle = TargetDeg;
            float now = desc.InteractAngle;
            if (now < TargetDeg)
            {
                Log($"[ChestAngle] 放宽失败 uid={uid} {cls} 写后读回={now:F0}");
                return;
            }
            _original.Add((desc, old, uid));
            Log($"[ChestAngle] 放宽 uid={uid} {cls} 角度 {old:F0}→{now:F0}");
        }
        catch (Exception ex)
        {
            Log($"[ChestAngle] 处理异常: {ex.GetType().Name} {ex.Message}");
        }
    }

    /// <summary>只认箱子：类名带 Box / Chest / Coffin，或交互类型是 StrangeBox（特殊宝箱）。</summary>
    static bool IsChest(string cls, EInteractType type, EInteractType descType)
    {
        if (type == EInteractType.StrangeBox || descType == EInteractType.StrangeBox) return true;
        return cls.IndexOf("TreasureBox", StringComparison.OrdinalIgnoreCase) >= 0
            || cls.IndexOf("Chest", StringComparison.OrdinalIgnoreCase) >= 0
            || cls.IndexOf("Coffin", StringComparison.OrdinalIgnoreCase) >= 0
            || cls.IndexOf("Box", StringComparison.OrdinalIgnoreCase) >= 0;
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
        if (n > 0) Log($"[ChestAngle] 已还原 {n} 种箱子的原角度");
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
