using System.Threading.Tasks;
using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 传送预加载（2026-10-03 用户拍板落地）：**在目的地放一个游戏自己的流送源，把那个点附近的地面先加载出来，
/// 等一会儿再把人搬过去。**
///
/// <para><b>为什么要有它</b>：游戏原生的传送是"人先到坐标，场景再以人新位置为中心流式加载"。
/// 我们复刻的瞬移只有前半句 —— 到了 4 公里外，那块地还在加载，人脚下是空的，于是摔进虚空
/// （2026-09-30 与 10-03 两次实录）。而"能不能让游戏先把远处的地加载出来"这件事，
/// 当天的 5 轮探针实机已经给出肯定答案：放一个流送源，游戏就会去加载那个点周围的地
/// （目的地关卡从"未加载"变成"正在加载/正在变可见"，一次最多 129 块同时排队），
/// 而且**撤掉流送源，那些地又会还回未加载** —— 所以顺序必须是"放源 → 等着 → 搬人 → 落地后再撤源"。</para>
///
/// <para><b>探针日志实测的等待时长</b>（用户的 5 个目标）：
/// 雪山径两点 1.5~2.5 秒就加载完，浮屠界与魔将两点 4.5 秒~6 秒以上还没完。
/// 所以本类的口径是（2026-10-10 用户定）：**至少等 <see cref="MinWaitForDistance"/> 按距离算出的下限
/// （近距离 2 秒起，越远越久），到点后游戏手上还有活就继续等，最多到 <see cref="MaxWaitMs"/>（8 秒）**。</para>
///
/// <para><b>探针日志实测的坑（都写进代码了）</b>：
/// <list type="number">
/// <item>游戏的 <c>IsDistanceStreamingValid</c> 只回答"流送系统此刻正常吗"，人站在 5 公里外时它**恒为真**
/// —— 不能拿它当"目的地加载好了"的判据（10-03 摔虚空就是它骗的）。本类改用**游戏手上还有几块地在处理**
/// （<c>GetProcessingStreamingLevelNum</c>）；探针里这个数会随放源从 ~196 涨到 ~330，再回落到 0。</item>
/// <item>撤源 = 目的地那几块地被卸回去。所以落地之后源还要多留 <see cref="SettleMs"/> 再撤。</item>
/// <item>近距传送**也要预载**（2026-10-10 用户改的口径）："距离近"不等于"地在那儿" —— 目的地那一片
/// 地面可能就是还没加载的子关卡 / 世界合成瓦片，人在几百米外时它就是空的（10-10 两次传
/// `1004 黑风洞崖岸前`，直线 232 / 262 米，跳过预载后摔穿虚空，一路掉到 -1893 米 / -1066 米）。
/// 所以现在**每条传送都放源**，距离只用来决定"至少等多久"。</item>
/// <item>探针那轮出现过"角色在探针期间自己往下掉了 3.9 米"，复查发现是角色在雪坡上**自己滑**
/// （探针没跑的空档也在滑，0.8~1.1 米/秒）。本类曾据此"预载期间矮了 3 米就立刻搬人" ——
/// 2026-10-10 用户把这条判据**删了**：下降有很多因素，"立刻搬人"反而容易把还没加载好的地面塞给人，
/// 是摔虚空的一大原因（日志实证：它触发过 2 次，都是只等了约 0.5 秒、目的地 0 块地可见时就硬搬人）。
/// 现在高度**只记一行日志**，不参与任何判定。</item>
/// </list></para>
///
/// <para><b>接进传送的方式</b>（见 <see cref="TeleportHelper.StartTeleport"/>）：
/// 传送入口一确认就调 <see cref="Arm"/>：放源 + 返回一个"等到可以搬人"的 Task。
/// 传送那两条延时线（搬人线、"已到达"线）都先 <c>await</c> 这个 Task 再走原来的节奏，
/// 所以"咻"和"已到达"之间的 1.8 秒不受影响，只是整体往后挪了几秒。
/// <see cref="Arm"/> 只有读现场出异常时才返回 null（那两条线各多一次 null 判断，传送与以前完全一样）；
/// 放源失败走的是"返回一个已完成的任务"，即马上搬人。
/// <b>不做用户开关</b>（2026-10-03 用户定）：它跟落点计算、落地补踢同级，属于传送机制本身。
/// <b>2026-10-20：怪物传送不调它</b>——怪就在同一片已加载的战斗区里，用户要"按下就传、落在怪 2 米内"，
/// 那 2 秒只留给跨区传送（见 <see cref="TeleportHelper.StartTeleport"/> 的 monsterTeleport 参数）。</para>
/// </summary>
public static class TeleportPreloader
{
    /// <summary>至少等这么久（**下限**）：2026-10-10 用户口径 —— 近距离传送也至少 2 秒，
    /// 给游戏把目的地地面拉起来的时间。实际下限按距离算，见 <see cref="MinWaitForDistance"/>。</summary>
    const int MinWaitFloorMs = 2000;

    /// <summary>3 秒到点时游戏手上还有活，最多再等到这里。上限只是防"永远等下去"，不保证一定加载完。
    /// 2026-10-03 晚从 6 秒提到 8 秒：实机第一轮里，浮屠界-上层（6082ms）与极乐谷-一念壁（6102ms，
    /// 180 块地在排队、前 3 秒一块没动）**正好卡在 6 秒那一刻**才归零 —— 说明 6 秒是"刚好够"，
    /// 再大一点的地方就会在"还有几十块没搬完"的状态下把人送过去。</summary>
    const int MaxWaitMs = 8000;

    /// <summary>等待期间的采样间隔（探针实测一次"处理中+队列"的代价是 0~1ms）。</summary>
    const int PollMs = 500;

    /// <summary>落地之后流送源还留这么久再撤（撤早了目的地那几块地会被卸回去）。</summary>
    const int SettleMs = 2000;

    /// <summary>兜底撤源：从放源算起最多挂这么久（万一"已到达"那条线没跑到，别把地一直挂在内存里）。</summary>
    const int WatchdogMs = 20000;

    /// <summary>这个距离以内取下限（<see cref="MinWaitFloorMs"/>）—— 就是原来"跳过预载"的那一档，
    /// 现在改成"照样放源，但只等最少的时间"。</summary>
    const float MinWaitNearM = 300f;

    /// <summary>这个距离以外取上限（<see cref="MaxWaitMs"/>）；中间线性过渡。</summary>
    const float MinWaitFarM = 2000f;

    /// <summary>预载期间角色比开始时低了这么多就记一行日志（**只记录，不参与判定**）。
    /// 够大是为了滤掉站立时的正常微抖；雪坡自己滑（0.8~1.1 米/秒）几秒就超了。</summary>
    const float HeightNoteCm = 100f;

    /// <summary>日志里队列最多列几个名字。</summary>
    const int MaxQueueLog = 8;

    /// <summary>本轮"至少等多久"：距离越远等得越久，夹在
    /// [<see cref="MinWaitFloorMs"/>, <see cref="MaxWaitMs"/>] 之间，取整到 100ms。
    /// 读不到玩家位置（<paramref name="distM"/> &lt; 0）取下限。
    /// <para>用户口径（2026-10-10）：8 秒上限不动；近距离至少 2 秒；越远越长；最多 8 秒。
    /// 这条曲线只回答"至少等多久"，**不再回答"要不要等"**（近距一样要等）。</para></summary>
    static int MinWaitForDistance(double distM)
    {
        if (distM < 0 || distM <= MinWaitNearM) return MinWaitFloorMs;
        if (distM >= MinWaitFarM) return MaxWaitMs;
        double t = (distM - MinWaitNearM) / (MinWaitFarM - MinWaitNearM);
        int ms = (int)System.Math.Round((MinWaitFloorMs + (MaxWaitMs - MinWaitFloorMs) * t) / 100.0) * 100;
        return ms < MinWaitFloorMs ? MinWaitFloorMs : ms > MaxWaitMs ? MaxWaitMs : ms;
    }

    // 2026-10-03 晚（用户定）：**不做开关**。它已经是传送机制的一部分（跟落点计算、落地补踢同级），
    // 面板里不占一条；每条传送都预载，"至少等多久"由本类按距离算，异常一律自动退回老路子。
    // 真要临时关掉：让 Arm 一进来就 return null 即可（TeleportHelper 那边按"返回 null = 不预载"处理），
    // 或者直接回退本次提交。（不写成 const 开关：常量一旦为 true，编译器会报"无法访问的代码"告警。）

    // ── 一轮预载的状态（都只在游戏线程里改动；_gen 是"第几次请求"的序号，后台线程只读它判自己是否过期）──
    static int _gen;             // 第几次预载请求（新的顶掉旧的）
    static int _ownerGen = -1;   // 当前挂着的流送源是谁放的
    static bool _spawned;        // 我们放的流送源还挂着吗

    /// <summary>
    /// 传送请求确认时调用（任意线程；**会立刻返回**）。
    /// 返回 null = 本次不预载（比如读现场时出异常；调用方照旧自己念"正在前往XX"）。
    /// 返回非 null = 本次走预载：调用方先 <c>await</c> 它再走原来的延时节奏即可。
    /// 播报由本类包办（2026-10-03 用户定的口径：只有「正在加载」/「正在前往XX」/「已到达XX」三句）：
    /// 插旗时念「正在加载」，"可以搬人"那一刻念「正在前往XX」，落地那句仍由 TeleportHelper 念。
    /// </summary>
    public static Task? Arm(string name, float x, float y, float z)
    {
        int gen = ++_gen;
        try
        {
            // ① 读现场：玩家在哪、离目的地多远、此刻什么高度（高度只用来记日志）
            var site = ReadSite(x, y, z);

            // ② 本轮"至少等多久"：越远越久（下限 2 秒、上限 8 秒）。近距**不再跳过预载** ——
            //    "距离近"不等于"地在那儿"（见类注释第 3 条）。
            int minWaitMs = MinWaitForDistance(site.DistanceM);

            A11yLog.Info($"[预载] 收到传送请求: {name} @ ({x:F0},{y:F0},{z:F0})"
                         + (site.HasPlayer ? $" —— 距目的地 {site.DistanceM:F0} 米" : " —— 读不到玩家位置")
                         + $" → 本轮至少等 {minWaitMs}ms 再搬人"
                         + $"（≤{MinWaitNearM:F0} 米取下限 {MinWaitFloorMs}ms"
                         + $"，≥{MinWaitFarM:F0} 米取上限 {MaxWaitMs}ms，中间按距离递增）");

            // ③ 在目的地放一个游戏自己的流送源（这就是游戏过场节点预热远处地形的原动作）
            if (!SpawnSource(gen, name, x, y, z, site))
            {
                A11yLog.Warning("[预载] 没能在目的地放上流送源（接口不可用/世界没就绪）→ 本次退回原来的传送");
                Speak($"正在前往{name}");
                return System.Threading.Tasks.Task.CompletedTask;
            }
            StartWatchdog(gen);

            // 让玩家知道"按下去有反应，正在等地面"——否则确认传送之后要静默好几秒，
            // 盲人玩家只会以为按键没生效。真正的"正在前往"等加载好那一刻再念（下一句）。
            // 播报口径（2026-10-03 用户定）：全程只有「正在加载」→「正在前往XX」→「已到达XX」三句，
            // 等待期间不报进度（不念"还剩几块"）。**每条传送都会念这句**（2026-10-10 起近距也预载了）。
            Speak("正在加载");

            // ④ 返回"等待"任务：至少 minWaitMs（按本轮距离算出来的），游戏还在忙最多 MaxWaitMs
            return WaitReadyAsync(gen, name, site, minWaitMs);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[预载] 放源异常: {ex.GetType().Name}: {ex.Message}");
            return null;   // 退回原来的传送（调用方会自己念"正在前往"）
        }
    }

    /// <summary>落地核验走完、人已经站在目的地上之后调用（任意线程）：源再多留一会儿再撤。</summary>
    public static void ReleaseAfterArrival()
    {
        if (!_spawned) return;
        int gen = _gen;
        System.Threading.Tasks.Task.Run(async () =>
        {
            try
            {
                await System.Threading.Tasks.Task.Delay(SettleMs);
                if (gen != _gen) return;   // 期间又有新的传送：让新的那轮自己管
                DestroySource(gen, $"落地 {SettleMs}ms 后");
            }
            catch (Exception ex) { A11yLog.Warning($"[预载] 落地后撤源异常: {ex.Message}"); }
        });
    }

    /// <summary>mod 卸载/功能关闭时调用：把还挂着的流送源撤掉（别把目的地那几块地一直留在内存里）。</summary>
    public static void Abort(string why)
    {
        try
        {
            if (_spawned) DestroySource(_ownerGen, why);
        }
        catch (Exception ex) { A11yLog.Warning($"[预载] 撤源异常: {ex.Message}"); }
    }

    // ── 等待 ────────────────────────────────────────────────────

    static async Task WaitReadyAsync(int gen, string name, SiteInfo site, int minWaitMs)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var watched = new HashSet<string>(StringComparer.Ordinal);   // 这一轮目的地涉及到的关卡名（等待开始时它们正在排队）
        foreach (var q in site.QueueAtSpawn) watched.Add(q);

        int waited = 0;         // 已等待时长
        int last = -1;          // 最后一次看到的"处理中"
        long readyAtMs = -1;    // 第一次看到"游戏手上没活了"的时间点
        bool superseded = false;   // 被新的传送请求顶掉了（那句"正在前往"让新的那轮去念）
        bool heightNoted = false;  // 本轮"比开始时低了"只记一次日志（**只记录，不参与判定**）
        try
        {
            while (waited < MaxWaitMs)
            {
                await System.Threading.Tasks.Task.Delay(PollMs);
                if (gen != _gen)
                {
                    A11yLog.Info($"[预载] 本轮的预载被新的传送请求顶掉（+{waited}ms），不再等");
                    superseded = true;
                    return;   // 源已经归新的那轮管了
                }
                waited += PollMs;
                var s = ReadBusy();
                foreach (var q in s.Queue) watched.Add(q);
                if (s.Processing >= 0) last = s.Processing;
                A11yLog.Info($"[预载] +{waited}ms 处理中={s.Processing} 队列={Describe(s.Queue)}"
                             + (s.HasPlayer ? $" 角色高度={s.PlayerZ:F0}" : ""));

                // 高度只记录（2026-10-10 用户删掉了"矮 3 米就立刻搬人"那条判据）：留着回答
                // "这次传送是不是在滑落/坠落中发的"。等待该等多久就等多久，**任何情况下都不会
                // 在下限 minWaitMs 之前把人搬走**。
                if (!heightNoted && site.HasPlayer && s.HasPlayer && s.PlayerZ < site.PlayerZ - HeightNoteCm)
                {
                    heightNoted = true;
                    A11yLog.Info($"[预载] 备注：角色比放源时低了 {(site.PlayerZ - s.PlayerZ) / 100.0:F1} 米"
                                 + "（在滑落/坠落中发的传送；只记录，等待照走）");
                }

                if (waited >= minWaitMs && s.Processing <= 0)
                {
                    readyAtMs = waited;
                    break;
                }
            }

            sw.Stop();
            var fin = TakeSnapshot(watched);
            A11yLog.Info($"[预载] 等待结束 {name}：共等 {sw.ElapsedMilliseconds}ms"
                         + (readyAtMs >= 0
                             ? $"（{readyAtMs}ms 时游戏手上已没有在处理的关卡；本轮下限 {minWaitMs}ms）"
                             : $"（到 {MaxWaitMs}ms 上限，游戏手上还有 {last} 块没处理完；本轮下限 {minWaitMs}ms）")
                         + $"；目的地这批关卡 {fin.Ready}/{fin.Watched} 块已加载可见"
                         + $"（已加载可见={fin.Visible} 正在变可见={fin.MakingVisible} 正在加载={fin.Loading}"
                         + $" 未加载={fin.Unloaded} 其他={fin.Other}）");
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[预载] 等待异常: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            // 无论等成什么样都要往下走：人是要搬过去的，"正在前往"由这里发（说明可以搬人了）；
            // 被新一轮顶掉时这一句交给新的那轮念，免得两句"正在前往"打架。
            if (!superseded) Speak($"正在前往{name}");
        }
    }

    // ── 游戏侧动作 ───────────────────────────────────────────────

    /// <summary>现场信息（放源那一刻的玩家位置/距离/游戏手上还有几块地在处理）。</summary>
    sealed class SiteInfo
    {
        public bool HasPlayer;
        public float PlayerX, PlayerY, PlayerZ;
        public double DistanceM = -1;
        public int ProcessingAtSpawn = -1;
        public string[] QueueAtSpawn = Array.Empty<string>();
    }

    static SiteInfo ReadSite(float x, float y, float z)
    {
        var s = new SiteInfo();
        OnGameThread(() =>
        {
            try
            {
                var p = WkUtils.GetControlledPawn();
                if (p != null && !p.IsDestroyed)
                {
                    var l = p.GetActorLocation();
                    s.HasPlayer = true;
                    s.PlayerX = l.X; s.PlayerY = l.Y; s.PlayerZ = l.Z;
                    double dx = x - l.X, dy = y - l.Y;
                    s.DistanceM = System.Math.Sqrt(dx * dx + dy * dy) / 100.0;
                }
                var w = WkUtils.GetWorld();
                if (w != null)
                {
                    s.ProcessingAtSpawn = UBGUWCStreamingFuncLib.GetProcessingStreamingLevelNum(w);
                    s.QueueAtSpawn = QueueNames(w);
                }
            }
            catch (Exception ex) { A11yLog.Warning($"[预载] 读现场失败: {ex.Message}"); }
        });
        return s;
    }

    /// <summary>在目的地放一个流送源（游戏自己的 SpawnStreamingSource）。返回是否放上了。</summary>
    static bool SpawnSource(int gen, string name, float x, float y, float z, SiteInfo site)
    {
        bool ok = false;
        string? err = null;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        OnGameThread(() =>
        {
            try
            {
                var w = WkUtils.GetWorld();
                if (w == null) { err = "世界没就绪"; return; }

                // 上一轮还挂着源（用户连按两次传送）→ 先撤掉，免得两个源打架
                if (_spawned && _ownerGen != gen)
                {
                    A11yLog.Info($"[预载] 上一轮的流送源还挂着（第 {_ownerGen} 轮）→ 先撤掉再放新的");
                    UBGUWCStreamingFuncLib.DestroyGSWCWorldStreamingSources(w);
                    _spawned = false;
                    _ownerGen = -1;
                }

                if (!ApiValid("SpawnStreamingSource"))
                {
                    err = "这个版本的游戏没提供 SpawnStreamingSource";
                    return;
                }

                UBGUWCStreamingFuncLib.SpawnStreamingSource(w, new FVector(x, y, z));
                _spawned = true;
                _ownerGen = gen;
                ok = true;
            }
            catch (Exception ex) { err = ex.Message; }
        });
        sw.Stop();

        A11yLog.Info(ok
            ? $"[预载] 已在目的地放上流送源: {name} @ ({x:F0},{y:F0},{z:F0})（游戏线程耗时 {sw.ElapsedMilliseconds}ms；"
              + $"放源前 处理中={site.ProcessingAtSpawn} 队列={Describe(site.QueueAtSpawn)}"
              + (site.HasPlayer ? $"；玩家距目的地 {site.DistanceM:F0} 米" : "") + "）"
            : $"[预载] 放流送源失败: {err}");
        return ok;
    }

    /// <summary>撤掉流送源（只有"源是这一轮放的"才撤，免得把新一轮的源误撤）。</summary>
    static void DestroySource(int gen, string why)
    {
        if (!_spawned || _ownerGen != gen)
        {
            A11yLog.Info($"[预载] 撤源跳过（{why}）：源已经不归本轮了");
            return;
        }
        int busy = -1;
        bool ok = false;
        string? err = null;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        OnGameThread(() =>
        {
            try
            {
                var w = WkUtils.GetWorld();
                if (w == null) { err = "世界没就绪"; return; }
                busy = UBGUWCStreamingFuncLib.GetProcessingStreamingLevelNum(w);
                UBGUWCStreamingFuncLib.DestroyGSWCWorldStreamingSources(w);
                _spawned = false;
                _ownerGen = -1;
                ok = true;
            }
            catch (Exception ex) { err = ex.Message; }
        });
        sw.Stop();
        A11yLog.Info(ok
            ? $"[预载] 已撤掉流送源（{why}，游戏线程耗时 {sw.ElapsedMilliseconds}ms，撤时处理中={busy}）"
            : $"[预载] 撤流送源失败（{why}）: {err}");
    }

    static void StartWatchdog(int gen)
    {
        System.Threading.Tasks.Task.Run(async () =>
        {
            try
            {
                await System.Threading.Tasks.Task.Delay(WatchdogMs);
                if (gen == _gen && _spawned && _ownerGen == gen)
                {
                    A11yLog.Warning($"[预载] 兜底：流送源挂了 {WatchdogMs}ms 还没撤（传送那条线可能没跑到）→ 现在撤掉");
                    DestroySource(gen, "兜底超时");
                }
            }
            catch { }
        });
    }

    // ── 快照 ────────────────────────────────────────────────────

    sealed class Busy
    {
        public int Processing = -1;
        public string[] Queue = Array.Empty<string>();
        public bool HasPlayer;
        public float PlayerZ;
    }

    /// <summary>廉价快照：游戏手上还有几块地在处理 + 队列里是谁 + 角色高度。</summary>
    static Busy ReadBusy()
    {
        var s = new Busy();
        OnGameThread(() =>
        {
            try
            {
                var w = WkUtils.GetWorld();
                if (w == null) return;
                s.Processing = UBGUWCStreamingFuncLib.GetProcessingStreamingLevelNum(w);
                s.Queue = QueueNames(w);
                var p = WkUtils.GetControlledPawn();
                if (p != null && !p.IsDestroyed) { s.HasPlayer = true; s.PlayerZ = p.GetActorLocation().Z; }
            }
            catch (Exception ex) { A11yLog.Warning($"[预载] 读状态失败: {ex.Message}"); }
        });
        return s;
    }

    sealed class Snapshot
    {
        public int Watched, Ready;
        public int Visible, MakingVisible, Loading, Unloaded, Other;
    }

    /// <summary>全量快照（只在等待结束时取一次）：我们盯着的这批关卡里，有几块真正"已加载可见"了。
    /// 注意状态字节用的是游戏自己的 <c>BGW_LevelStreamingManger.GSLevelCurrentState</c>
    /// （0 Removed 1 Unloaded 2 FailedToLoad 3 Loading 4 LoadedNotVisible 5 MakingVisible 6 LoadedVisible 7 MakingInvisible）
    /// —— 探针第一版误用了另一个同名枚举 <c>EGSLevelState</c>，把"已加载可见"和"未加载"印反了，日志结论没受影响（是照直方图差值看的）。</summary>
    static Snapshot TakeSnapshot(HashSet<string> watched)
    {
        var s = new Snapshot();
        var states = new Dictionary<string, byte>();
        OnGameThread(() =>
        {
            try
            {
                var w = WkUtils.GetWorld();
                if (w == null) return;
                // bIgnoreWCTile: false —— 远处那片地面常常就是世界合成瓦片，按游戏默认口径（忽略瓦片）看会正好滤掉它
                UBGUWCStreamingFuncLib.GetAllLevelCurrentState(w, out var dict, false);
                if (dict != null) states = dict;
            }
            catch (Exception ex) { A11yLog.Warning($"[预载] 全量快照失败: {ex.Message}"); }
        });

        foreach (var name in watched)
        {
            if (!states.TryGetValue(name, out var v)) continue;
            s.Watched++;
            switch ((BGW_LevelStreamingManger.GSLevelCurrentState)v)
            {
                case BGW_LevelStreamingManger.GSLevelCurrentState.LoadedVisible: s.Visible++; s.Ready++; break;
                case BGW_LevelStreamingManger.GSLevelCurrentState.MakingVisible: s.MakingVisible++; break;
                case BGW_LevelStreamingManger.GSLevelCurrentState.Loading: s.Loading++; break;
                case BGW_LevelStreamingManger.GSLevelCurrentState.Unloaded: s.Unloaded++; break;
                default: s.Other++; break;
            }
        }
        return s;
    }

    // ── 杂项 ────────────────────────────────────────────────────

    static string[] QueueNames(UObject world)
    {
        try
        {
            var q = UBGUWCStreamingFuncLib.QueryProcessingStreamingLevels(world);
            if (q == null || q.Count == 0) return Array.Empty<string>();
            var list = new List<string>(q.Count);
            foreach (var kv in q) list.Add(kv.Key);
            return list.ToArray();
        }
        catch { return Array.Empty<string>(); }
    }

    static string Describe(string[] queue)
        => queue.Length == 0 ? "空" : string.Join(" ", queue.Take(MaxQueueLog)) + (queue.Length > MaxQueueLog ? $" 等{queue.Length}块" : "");

    /// <summary>游戏每个导出函数都带一个 <c>xxx_IsValid</c> 静态标志：没填好时调用它**不抛异常**、
    /// 只是什么都不做。放源前先问一句，免得"放了个寂寞"却当成加载慢。</summary>
    static bool ApiValid(string func)
    {
        try
        {
            var f = typeof(UBGUWCStreamingFuncLib).GetField(func + "_IsValid",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
            return f == null || f.GetValue(null) is bool b && b;
        }
        catch { return true; }
    }

    /// <summary>在游戏线程执行（<c>FThreading.RunOnGameThread</c> 已经在游戏线程时是直接内联执行的，
    /// 所以在游戏线程调用本方法也不会死等自己）。
    /// 形参类型是 <c>FSimpleDelegate</c> 而不是 <c>Action</c>：<c>RunOnGameThread</c> 只收前者
    /// （lambda 能隐式转过去，但已经装进 <c>Action</c> 变量的不行，2026-10-03 编译踩过）。</summary>
    static void OnGameThread(FSimpleDelegate action)
    {
        try { FThreading.RunOnGameThread(action); }
        catch (Exception ex) { A11yLog.Warning($"[预载] 跳游戏线程失败: {ex.Message}"); }
    }

    static void Speak(string text)
    {
        try { A11yTolk.Speak(text, interrupt: true); }
        catch (Exception ex) { A11yLog.Warning($"[预载] 播报失败: {ex.Message}"); }
    }
}
