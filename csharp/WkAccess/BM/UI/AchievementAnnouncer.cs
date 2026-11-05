using System.Threading.Tasks;
using WkAccess.A11y;

namespace WkAccess.BM.UI;

/// <summary>
/// 成就播报（2026-11-03 新增，2026-11-04 两次修正；
/// 计划见 <c>docs\屏幕文字播报-章节与成就-实施计划-20261103.md</c> §三）。
///
/// <para><b>口径（用户 2026-11-03 定稿）</b>：念「成就达成：xxx」，**只念成就名**，
/// 不念数据库里的说明（<c>AchievementDesc.AchiDesc</c> 存在，但游戏那条提示不显示它）。</para>
///
/// <para><b>为什么挂"成就完成"那一拍</b>：页 69 只在"没接平台/纯离线"时才弹
/// （<c>GSG.OnAchievementCompleted</c> 里 <c>if (OnlineSubsystemType == Null) ShowAchievementUI(id)</c>），
/// Steam 在线永远不开，那条路是死路（2026-11-03 夜里整场页 69 没激活过，实机实锤）。
/// 现在的主路是 <c>AchievementListener.OnAchievementCompletedStatusChange</c> 后置
/// （见 <c>AchievementListenerPatch</c>）：成就是 <c>PlayerAchievement</c> 本地算的，跟平台/UI 无关。</para>
///
/// <para><b>为什么攒稿（2026-11-04 18:57 用户反馈后加）</b>：实机打毒敌大王时**同一毫秒完成三条成就**
/// （id 81045 / 3001 / 30，日志实锤），三条各自 <c>interrupt: true</c> 抢麦 → 前一句被后一句掐掉、
/// 听着像"重播/播了两遍"，还会跟击败横幅、升级这些排队播报抢。现在改成：
/// <b>500ms 窗口内的几条合成一句</b>（「成就达成：A、B、C」），并且 <c>interrupt: false</c> 走排队，
/// 不再掐任何人的话。攒稿手法照 <c>SoundHintSpeaker.Queue</c>（<c>Task.Delay</c> + 代号作废，不是轮询）。</para>
///
/// <para><b>零轮询</b>：只有"一条成就完成 → 起一支一次性延时"，没有周期表、没有 Tick。</para>
/// </summary>
public static class AchievementAnnouncer
{
    /// <summary>攒稿窗口（毫秒）：同一瞬间完成的几条成就合成一句念。</summary>
    const int MergeWindowMs = 500;

    /// <summary>已经入过账的成就 id（同一条只念一次：完成钩子与离线页钩子可能都会到）。</summary>
    static readonly HashSet<int> _announced = new();

    /// <summary>还没开口的这一批 id。</summary>
    static readonly List<int> _pending = new();

    static readonly object _lock = new();

    /// <summary>念过的 id 上限（正常一周目 80 条上下；超了清空重来，防呆不防漏）。</summary>
    const int MaxRemembered = 256;

    static volatile bool _alive = true;

    /// <summary>攒稿代号：后到的把前一支延时作废（同 <c>SoundHintSpeaker</c>）。</summary>
    static int _mergeGen;

    /// <summary>成就完成那一拍（主路，<c>AchievementListener</c> 后置）。</summary>
    public static void NotifyCompleted(int achievementId) => Queue(achievementId);

    /// <summary>这一条成就开始展示（离线/无平台时才有的页 69，<c>VIAchieveTips.UpdateContent(int)</c> 后置）。</summary>
    public static void NotifyShown(int achievementId) => Queue(achievementId);

    /// <summary>页 69 的 id 变化（更早一拍，主钩子挂不上时才挂）。</summary>
    public static void NotifyUnlocked(int achievementId) => Queue(achievementId);

    /// <summary>Mod 启动 / 热重载复位：清"念过的 id"记账与在途攒稿。</summary>
    public static void Start()
    {
        _alive = true;
        _mergeGen++;
        lock (_lock)
        {
            _announced.Clear();
            _pending.Clear();
        }
    }

    /// <summary>热重载 / 卸载：旧程序集的延时不许再开口。</summary>
    public static void Stop()
    {
        _alive = false;
        _mergeGen++;
        lock (_lock) _pending.Clear();
    }

    static void Queue(int achievementId)
    {
        try
        {
            if (achievementId <= 0) return;
            lock (_lock)
            {
                if (_announced.Contains(achievementId)) return;
                if (_announced.Count >= MaxRemembered) _announced.Clear();
                _announced.Add(achievementId);
                _pending.Add(achievementId);
            }

            int gen = ++_mergeGen;
            Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(MergeWindowMs);
                    if (!_alive || gen != _mergeGen) return;   // 又被后来的成就续上 / mod 已卸载
                    Flush();
                }
                catch { }
            });
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[成就] 入队异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>把这一批念成一句（多条用顿号连），排队式，不抢断。
    ///
    /// <para><b>为什么整段挪回游戏线程</b>（2026-11-04 21:30 修）：攒稿的延时跑在线程池上，
    /// 第一版就在那儿查成就表、`ToFText()` 解本地化——<b>离线线程拿不到本地化文本</b>，
    /// 名字全解析成空，于是 20:46 / 21:25 两次「id=81044 / 70 / 81046 / 20 查不到成就名，不播」
    /// （实机日志实锤）。现在这里只做取件，查表与开口都在 <c>RunOnGameThread</c> 里做。</para></summary>
    static void Flush()
    {
        List<int> ids;
        lock (_lock)
        {
            if (_pending.Count == 0) return;
            ids = new List<int>(_pending);
            _pending.Clear();
        }

        FThreading.RunOnGameThread(() => SpeakBatch(ids));
    }

    static void SpeakBatch(List<int> ids)
    {
        try
        {
            if (!_alive) return;
            var names = new List<string>(ids.Count);
            foreach (int id in ids)
            {
                var desc = GameDBRuntime.GetAchievementDesc(id);
                if (desc == null)
                {
                    A11yLog.Info($"[成就] id={id} 成就表里没有这个 id，不播");
                    continue;
                }
                string name = DescText.Read(desc, "Name");
                if (string.IsNullOrEmpty(name))
                {
                    // 运行时名字是"语言表里没有的 key"时（实机 id=38 就是这样），用游戏包里导出的中文名兜底
                    name = AchievementNameFallback.Get(id);
                    if (string.IsNullOrEmpty(name))
                    {
                        A11yLog.Info($"[成就] id={id} 名字取不到（表里空 / 语言表没这条 / 兜底表没这条），不播");
                        continue;
                    }
                    A11yLog.Info($"[成就] id={id} 运行时名字解析不出来，用内置中文名兜底");
                }
                string clean = StripDevNote(name);
                if (clean != name)
                    A11yLog.Info($"[成就] id={id} 名字里的开发备注已剥掉：「{name}」→「{clean}」");
                if (string.IsNullOrEmpty(clean))
                {
                    A11yLog.Info($"[成就] id={id} 剥掉开发备注后没剩下名字，不播");
                    continue;
                }
                names.Add(clean);
            }
            if (names.Count == 0) return;

            string text = "成就达成：" + string.Join("、", names);
            A11yLog.Info($"[成就] 念「{text}」");
            A11yTolk.Speak(text, interrupt: false);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[成就] 播报异常: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>名字里混着开发备注的，念之前先剥掉（用户 2026-11-04 明确要求「不要播报请勿修改」）。
    ///
    /// <para>游戏成就表里有一批名字长这样（表里原文，游戏自己的成就页也这么显示）：
    /// <c>毒敌大王 请勿修改id</c>、<c>蝎驸马 请勿修改id</c>、<c>急如火快如风 勿改id</c>、
    /// <c>影神图-小怪 请勿修改id</c>……那是给内部人员的"这行别动"备注，不是给人念的。</para>
    ///
    /// <para>规则：把「请勿修改」「勿改」连同后面的 <c>id</c>（大小写都算）整段删掉，再清一下尾部标点/空白。
    /// 只在这一句播报里剥，**不改游戏数据**；剥完为空就不念。</para></summary>
    static string StripDevNote(string name)
    {
        if (string.IsNullOrEmpty(name)) return "";
        if (name.IndexOf("勿改", StringComparison.Ordinal) < 0
            && name.IndexOf("请勿", StringComparison.Ordinal) < 0)
            return name;
        var s = DevNoteRegex.Replace(name, "");
        return s.Trim().TrimEnd('，', '。', '、', '：', ':', '-', '—', ' ');
    }

    static readonly System.Text.RegularExpressions.Regex DevNoteRegex =
        new(@"\s*(请勿修改|勿改)\s*(id|ID|Id|iD)?", System.Text.RegularExpressions.RegexOptions.Compiled);
}
