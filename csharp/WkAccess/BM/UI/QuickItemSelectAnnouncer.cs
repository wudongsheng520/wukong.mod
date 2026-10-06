using WkAccess.A11y;
using WkAccess.A11yMod;
using WkAccess.BM.Navigation;

namespace WkAccess.BM.UI;

/// <summary>
/// 战斗里"当前选中哪一格、是什么"的播报（2026-10-06 用户需求 J）。
///
/// <para><b>怎么知道换了格</b>：不轮询，盯 HUD <b>移动焦点的那一下</b>——
/// <see cref="QuickItemSelectPatch"/> 挂在 <c>BI_ShortcutItemCS.UpdateGrid(bool IsInit, int OldIdx, int NewIdx)</c>
/// 之后，把 <c>NewIdx</c> 递进来。那个方法就是 HUD 挪选中框的地方（旧格
/// <c>SwitchState(IsSelected:false)</c>、新格 <c>true</c>，顺手写 <c>SelectIdx</c>），
/// 全游戏只有 <c>VIMShortcutItem.OnSectedChange</c> 会调它，而它只有两个来源：
/// 控件刚建好时的 <c>UiInit</c>（补丁里跳过）和<b>鼠标滚轮换格</b>。
/// 再往上查，写"当前选中格"的 <c>BattleLogicSvc.UpdateDefaultShortcutsPosition</c> 也只有一个调用者，
/// 就是滚轮那一处 —— 也就是说这个口子<b>只有键盘滚轮能进来</b>，不会掺进别的东西。</para>
///
/// <para><b>为什么不用轮询（2026-10-06 初版是 33ms 轮询，当日按用户要求撤掉）</b>：
/// 轮询是在"猜"哪一拍变了，而且分不清是玩家滚的还是游戏自己改的；补丁是游戏<b>推</b>给我们的，
/// 什么时候移焦点什么时候出声，中间没有空档、也没有多余的那一拍。</para>
///
/// <para><b>为什么不订阅 <c>BPC_PlayerRoleData.OnDefaultShortcutsPositionChg</c> 数据事件</b>
/// （那个事件也能用，游戏自己就挂它同步存档）：热重载时<b>订阅摘不掉</b>。补丁能按固定 id 一把摘净
/// （ModMain 里现成的 <c>UnpatchAll(HarmonyId)</c>）；游戏 C# 事件的订阅在旧实例没走完 DeInit 时
/// 摘不掉（实测 35 次加载有 10 次没走完），结果就是同一句念两遍。</para>
///
/// <para><b>名字从哪来</b>：还是 <c>Wear.ShortcutsList</c> 那份数据 + <c>GameDBRuntime.GetItemDesc</c>
/// （复用披挂页/行囊页的 <see cref="B1WidgetResolvers.ResolveQuickItemNameByPos"/>）。
/// HUD 自己显示的也是同一个来源（<c>UpdateName</c> 读的就是 GetItemDesc.Name），所以不会出现
/// "念的和屏幕上显示的不是一个"。这也是 Q 键真正会吃下去的那一格
/// （Q 的输入参数是 -1 = 用当前选中格），跟盲操需要的口径完全一致。</para>
///
/// <para><b>不做什么</b>（用户 2026-10-06 口径："盲人是看不到，不是傻子"）：不跟踪吃没吃成功、
/// 不报剩余数量、不判断够不够用、不改游戏任何字段、不注入按键。只读 + 出声。</para>
/// </summary>
public static class QuickItemSelectAnnouncer
{
    /// <summary>补丁转发入口（游戏线程，<c>UpdateGrid</c> 执行完之后调）。
    /// 自己带异常保护：播报出问题也绝不影响游戏这次刷新 HUD。</summary>
    public static void NotifySelected(int pos)
    {
        try
        {
            if (pos < 0 || pos > 3) return;
            var blocked = BlockReason();
            if (blocked != null)
            {
                // 焦点是移了，但这会儿不该出声（罕见）——留一行 Info 方便实机对账
                A11yLog.Info($"[快捷丹药] 焦点移到第{pos + 1}格，但此刻不播报（{blocked}）");
                return;
            }
            Announce(pos);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[快捷丹药] 播报异常: {ex.Message}");
        }
    }

    /// <summary>此刻该不该出声；返回 null = 可以，否则是不该出声的<b>原因</b>（进日志，方便实机对账）。
    /// 只留三条：不在游戏内、被输入型页面挡着、mod 自己的菜单开着（别抢它的话）。
    /// 设置菜单/复查门不用在这里管 —— 那两扇门开着时 <c>A11yTolk.Suppressed</c> 已经把播报全掐了。</summary>
    static string? BlockReason()
    {
        if (!GameState.IsInGame) return "不在游戏内";
        if (EnvironmentScanSpeaker.IsInputPageBlocked()) return "有输入型页面开着";   // 背包/修行/设置等
        if (NavMenu.CurrentMode != NavMenu.Mode.Idle) return "mod 菜单开着";          // 剧情/传送确认
        return null;
    }

    /// <summary>念一格：第N格 + 现在放的是什么。<b>只念这一句</b>，别的不碰。</summary>
    static void Announce(int pos)
    {
        var itemId = ReadSlotItemId(pos);
        if (itemId == null)
        {
            A11yLog.Info($"[快捷丹药] 焦点移到第{pos + 1}格，但物品数据这拍读不到，跳过");
            return;
        }

        string spoken;
        if (itemId.Value <= 0)
        {
            spoken = $"第{pos + 1}格，空";
        }
        else
        {
            var name = B1WidgetResolvers.ResolveQuickItemNameByPos(pos);
            if (string.IsNullOrEmpty(name))
            {
                // 名字解析不出来（理论上不该发生：披挂/行囊页用的是同一条路）——
                // 念个能对上号的兜底，并留一行警告方便实机抓。
                A11yLog.Warning($"[快捷丹药] 第{pos + 1}格的物品 ID={itemId.Value} 名字没解析出来");
                spoken = $"第{pos + 1}格，物品名读不到";
            }
            else
            {
                spoken = $"第{pos + 1}格，{name}";
            }
        }

        A11yLog.Info($"[快捷丹药] 滚轮换格 → {spoken}");
        try { A11yTolk.Speak(spoken, interrupt: true); } catch { }
    }

    /// <summary>读某格现在放的物品 ID。返回 null = 这一拍读不到（游戏数据没就绪，别念）；
    /// 0 = 空格（游戏侧就是 <c>ItemId == 0</c>；整格没有记录同样算空——游戏只给"放过东西"的格子建记录）。</summary>
    static int? ReadSlotItemId(int pos)
    {
        try
        {
            if (GSG.GamePlayer == null) return null;
            foreach (var s in GSG.GamePlayer.Actor.Wear.ShortcutsList.ValueList)
            {
                if (s.Position == pos) return s.ItemId > 0 ? s.ItemId : 0;
            }
            return 0;
        }
        catch { return null; }
    }
}
