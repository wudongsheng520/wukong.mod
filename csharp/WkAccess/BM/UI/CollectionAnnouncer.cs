using WkAccess.A11y;
using WkAccess.BM;

namespace WkAccess.BM.UI;

/// <summary>
/// 影神图（游记 → 影神图；页面 EnPageID.CollectionMain=52，C# 类 UICollectionMain，
/// UE 类 BUI_CollectionMain_C）的 Y 键详情：「名字。诗：…。故事：…」。
///
/// 数据链路（反编译实锤，2026-09-21）：
///   ① 当前卡片 ID = GSG.DStoreSvc.GetDSCollectionComm().FocusUnitId
///      —— 由 UICollectionMain.OnSecContentInit 里 BUI_Button.OnGSButtonFocused 回调
///      `GenACollectionComm.SetFocusUnitId(item.UnitId)` 写入（UICollectionMain.cs:796-809），
///      和焦点播报同源、同帧；切大类页签(妖王/头目/小妖/人物)时会先置 -1。
///   ② 卡片数据 = GameDBRuntime.GetCardDesc(id) → UnitName / UnitPoetry / CardStory[]。
///   ③ 解锁进度 = GSG.GamePlayer.PlayerUtil.FindMonsterCollectionDS(id).StoryStatus.CollectionStage。
///      FirstSight(0) = 只见过、名字在游戏里都显示成「？？？」，故事锁着 → 这里只报未解锁，不剧透；
///      Story1(1) 及以上 = 已誊录，名字/诗/故事都可读（游戏 UpdateDetail/UpdateStoryStat 同判据）。
///
/// 表数据核对（PakNav 掏出 CardDesc.data / TBCardDesc.data，203 张卡全量解析）：
///   每张卡只有一段 CardStory（stage=Story1）—— UnitStory 是完整故事正文；
///   StoryBrief 是正文开头 + 「……」的预览（游戏详情面板显示的就是它，故此处只念 UnitStory，避免重复）。
///   字段值是字面中文（不是本地化 key），仍走 ResolveLocKey 兼底 + CleanRichText 剥富文本/折叠空行。
/// </summary>
public static class CollectionAnnouncer
{
    /// <summary>是否正在影神图：① 事件驱动的页面打开状态（这页会发 Evt_UIActived，实测有）；
    /// ② 按下那一刻直接按类型查 UIMgr 的实时判断（热重载后事件不会再补发时兜底）。
    /// 两路都是"读状态"，不轮询、不订阅定时器。</summary>
    public static bool IsCurrentPage()
    {
        try
        {
            if (GameState.IsPageOpen((int)EnPageID.CollectionMain)) return true;
        }
        catch { }
        return B1WidgetExtractors.IsCollectionPageShowing();
    }

    /// <summary>Y 键：当前聚焦卡片的详情；读不到返回 null（调用方报"没有可读条目"）。</summary>
    public static string? GetCurrentDescription()
    {
        try
        {
            var unitId = CurrentUnitId();
            if (unitId <= 0) return null;

            var card = GameDBRuntime.GetCardDesc(unitId);
            if (card == null)
            {
                A11yLog.Info($"[影神图] 读不到卡片数据: id={unitId}");
                return null;
            }

            // 未誊录（只有初见、名字还是「？？？」）：不念名字也不念故事，防剧透
            if (UnlockedStage(unitId) < 1) return "该条目尚未誊录，暂时没有故事";

            var name = Text(card.UnitName);
            var parts = new List<string>();
            if (!string.IsNullOrEmpty(name)) parts.Add(name!);

            var poem = Text(card.UnitPoetry);
            if (!string.IsNullOrEmpty(poem)) parts.Add($"诗：{poem}");

            var story = StoryText(unitId, card);
            if (!string.IsNullOrEmpty(story)) parts.Add($"故事：{story}");

            if (parts.Count == 0) return null;
            if (parts.Count == 1 && !string.IsNullOrEmpty(name)) return $"{name}。暂时没有故事";
            return string.Join("。", parts);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[影神图] 详情读取异常: {ex.Message}");
            return null;
        }
    }

    /// <summary>当前聚焦/预览的卡片 ID：焦点单元优先（与游戏详情面板同源），
    /// 为 0 / -1（刚切大类页签、尚未落到具体条目）时退回页面 DataStore.UnitId。</summary>
    static int CurrentUnitId()
    {
        try
        {
            var comm = GSG.DStoreSvc?.GetDSCollectionComm();
            var id = comm?.FocusUnitId.Value ?? 0;
            if (id > 0) return id;
        }
        catch (Exception ex)
        {
            A11yLog.Debug($"[影神图] FocusUnitId 读取失败: {ex.Message}");
        }
        return B1WidgetExtractors.CollectionPageUnitId();
    }

    /// <summary>已解锁到哪个阶段（0=初见/无档案；1=Story1…）。</summary>
    static int UnlockedStage(int unitId)
    {
        try
        {
            var ds = GSG.GamePlayer?.PlayerUtil?.FindMonsterCollectionDS(unitId);
            if (ds == null) return 0;
            return Convert.ToInt32(ds.StoryStatus.CollectionStage);
        }
        catch (Exception ex)
        {
            A11yLog.Debug($"[影神图] 解锁进度读取失败: id={unitId}, {ex.Message}");
            return 0;
        }
    }

    /// <summary>已解锁的阶段故事正文（按阶段顺序拼接；表里每张卡只有 Story1 一段）。</summary>
    static string? StoryText(int unitId, ResB1.CardDesc card)
    {
        try
        {
            var unlocked = UnlockedStage(unitId);
            var list = new List<KeyValuePair<int, string>>();
            foreach (var s in card.CardStory)
            {
                if (s == null) continue;
                var stage = Convert.ToInt32(s.CollectionStage);
                if (stage < 1 || stage > unlocked) continue;
                var t = Text(s.UnitStory);
                if (!string.IsNullOrEmpty(t)) list.Add(new KeyValuePair<int, string>(stage, t!));
            }
            if (list.Count == 0) return null;
            list.Sort((a, b) => a.Key.CompareTo(b.Key));
            return string.Join(" ", list.Select(x => x.Value));
        }
        catch (Exception ex)
        {
            A11yLog.Debug($"[影神图] 故事读取失败: id={unitId}, {ex.Message}");
            return null;
        }
    }

    /// <summary>表文本 → 可朗读文本：本地化 key 解析（字面中文原样返回）+ 剥富文本/折叠换行。</summary>
    static string? Text(string? raw)
    {
        var s = B1WidgetResolvers.CleanRichText(B1WidgetResolvers.ResolveLocKey(raw));
        return string.IsNullOrEmpty(s) ? null : s;
    }
}
