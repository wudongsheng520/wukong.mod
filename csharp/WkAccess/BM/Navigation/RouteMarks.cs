using System.Collections.Generic;
using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 路线标记点（2026-08-17，Ctrl+M）：在当前位置落一个带提示语的标记（如墙缝"向前跳跃"），
/// 导航跟随中靠近（水平 10m 内）自动播报提示，离开 25m 后再靠近可再报。
/// 标记按地图存放，跨会话保留（maps/marks.json）；为"以后的盲人玩家"烘进随 mod 打包的固定数据时，
/// 把 marks.json 内容并入 bundled 标记列表即可。
/// </summary>
public static class RouteMarks
{
    class Mark
    {
        public string Map = "";
        public float X, Y, Z;
        public string Note = "";
        public int Kind;              // 0=普通跳点，1=窄段起点，2=窄段终点（2026-08-19）
        public bool IsBundled;        // 内置固定标记（bundled-marks.json，随 mod 发布）——删除时永不触碰
        public bool NearSpoken;   // 本次靠近是否已报（离开 25m 后复位）
    }

    /// <summary>窄段标记引用（RouteFollower 读用，2026-08-19）：起点/终点标记的世界坐标。</summary>
    public readonly struct NarrowMarkRef
    {
        public readonly FVector Pos;
        public readonly bool IsStart;
        public NarrowMarkRef(FVector pos, bool isStart) { Pos = pos; IsStart = isStart; }
    }

    static readonly List<Mark> _marks = new();
    static bool _loaded;
    static bool _bundledLoaded;

    static string MarksFile => Path.Combine(
        AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName, "maps", "marks.json");
    /// <summary>内置固定标记（2026-08-17）：随 mod 打包（bundled-marks.json），重装/换机不丢。
    /// 与用户标记（Ctrl+M → marks.json）同格式，加载时按"同图 5m 内"去重，防双播。</summary>
    static string BundledMarksFile => Path.Combine(
        AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName, "bundled-marks.json");

    /// <summary>mod 初始化时加载历史标记（2026-08-17）。用户标记（Ctrl+M → maps/marks.json）可删。</summary>
    public static void Load()
    {
        if (_loaded) return;
        _loaded = true;
        _marks.AddRange(ParseFile(MarksFile, isBundled: false));
        if (_marks.Count > 0) A11yLog.Info($"[路线标记] 加载标记: {_marks.Count} 个");
    }

    /// <summary>加载内置固定标记（2026-08-17）：随 mod 发布，所有玩家默认生效，删除时永不触碰。
    /// 用户已自己标过（同图 5m 内）则跳过，防靠近时双播。</summary>
    public static void LoadBundled()
    {
        if (_bundledLoaded) return;
        _bundledLoaded = true;
        try
        {
            var bundled = ParseFile(BundledMarksFile, isBundled: true);
            int added = 0;
            foreach (var bm in bundled)
            {
                bool dup = false;
                foreach (var m in _marks)
                {
                    if (m.Map != bm.Map) continue;
                    double dx = m.X - bm.X, dy = m.Y - bm.Y;
                    if (System.Math.Sqrt(dx * dx + dy * dy) / 100.0 < 5.0) { dup = true; break; }
                }
                if (!dup) { _marks.Add(bm); added++; }
            }
            if (added > 0) A11yLog.Info($"[路线标记] 内置标记加载: {added} 个");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[路线标记] 内置标记加载失败: {ex.Message}");
        }
    }

    /// <summary>解析标记文件（marks.json / bundled-marks.json 同格式）。</summary>
    static List<Mark> ParseFile(string filePath, bool isBundled)
    {
        var result = new List<Mark>();
        try
        {
            if (!File.Exists(filePath)) return result;
            var text = File.ReadAllText(filePath, System.Text.Encoding.UTF8);
            var p = new AreasData.JsonParser(text);
            var arr = p.ParseArray();
            foreach (var obj in arr)
            {
                if (obj is not Dictionary<string, object> od) continue;
                string map = "", note = "";
                float x = 0, y = 0, z = 0;
                int kind = 0;
                foreach (var kv in od)
                {
                    switch (kv.Key)
                    {
                        case "map": map = kv.Value as string ?? ""; break;
                        case "note": note = kv.Value as string ?? ""; break;
                        case "kind": kind = (int)Num(kv.Value); break;
                        case "x": x = (float)Num(kv.Value); break;
                        case "y": y = (float)Num(kv.Value); break;
                        case "z": z = (float)Num(kv.Value); break;
                    }
                }
                if (map == "") continue;
                result.Add(new Mark { Map = map, X = x, Y = y, Z = z, Note = note, Kind = kind, IsBundled = isBundled });
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[路线标记] 解析失败: {filePath}: {ex.Message}");
        }
        return result;
    }

    /// <summary>Ctrl+M：在当前位置落一个标记（游戏线程）。note 缺省"向前跳跃"。</summary>
    public static void AddCurrent(string note = "向前跳跃")
    {
        try
        {
            if (!TryGetCurrentPos(out var pos))
            {
                A11yTolk.Speak("无法获取当前位置", interrupt: true);
                return;
            }
            _marks.Add(new Mark { Map = GameState.CurrentMapName, X = pos.X, Y = pos.Y, Z = pos.Z, Note = note, IsBundled = false });
            Save();
            A11yLog.Info($"[路线标记] 新标记: ({pos.X:F0},{pos.Y:F0},{pos.Z:F0}) {note}");
            A11yTolk.Speak($"已标记：{note}", interrupt: true);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[路线标记] 标记异常: {ex.Message}");
        }
    }

    /// <summary>Ctrl+B：在当前位置落一个"窄段"端点标记（2026-08-19）。
    /// 交替模式：按一次 = 窄段起点，再按 = 终点，再按又起点（多段可连续录）。
    /// 起/终以"磁盘上最后一条窄段标记"来决定——跨热重载/重启也不串
    /// （实测：static 开关随 mod 重载复位，两次按下都落成"起点"，改从列表推导）。
    /// 导航时 RouteFollower 在起终两点之间的路线段进入"居中引导"（窄桥防掉）。
    /// 持久化 kind 字段；删除走 Ctrl+N（最近一个用户标记）。</summary>
    public static void AddNarrow()
    {
        try
        {
            if (!TryGetCurrentPos(out var pos))
            {
                A11yTolk.Speak("无法获取当前位置", interrupt: true);
                return;
            }
            // 最后一条窄段标记是什么 → 本次反着来（持久化推导，抗重载）
            bool isStart = true;
            for (int i = _marks.Count - 1; i >= 0; i--)
            {
                var m = _marks[i];
                if (m.IsBundled || (m.Kind != 1 && m.Kind != 2)) continue;
                isStart = m.Kind != 1;   // 最后是起点→本次终点；最后是终点→本次起点
                break;
            }
            int kind = isStart ? 1 : 2;
            string note = isStart ? "窄段起点" : "窄段终点";
            _marks.Add(new Mark { Map = GameState.CurrentMapName, X = pos.X, Y = pos.Y, Z = pos.Z, Note = note, Kind = kind, IsBundled = false });
            Save();
            A11yLog.Info($"[路线标记] 窄段{note}: ({pos.X:F0},{pos.Y:F0},{pos.Z:F0})");
            A11yTolk.Speak($"已标记：{note}", interrupt: true);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[路线标记] 窄段标记异常: {ex.Message}");
        }
    }

    /// <summary>取游戏线程内当前位置（in-game 校验 + pawn 坐标）。</summary>
    static bool TryGetCurrentPos(out FVector pos)
    {
        pos = default;
        bool inGame = false;
        FThreading.RunOnGameThread(() => inGame = GameState.IsInGame);
        if (!inGame)
        {
            A11yTolk.Speak("请进入游戏后再标记", interrupt: true);
            return false;
        }
        bool has = false;
        FVector got = default;
        FThreading.RunOnGameThread(() =>
        {
            var pawn = WkUtils.GetControlledPawn();
            if (pawn != null && !pawn.IsDestroyed)
            {
                got = pawn.GetActorLocation();
                has = true;
            }
        });
        pos = got;
        return has;
    }

    /// <summary>收集当前地图所有用户"窄段"端点标记（起点 kind=1 / 终点 kind=2），
    /// RouteFollower 用它算导航路线上的窄段区间（2026-08-19）。内置 bundled 不含窄段。</summary>
    public static void CollectNarrowMarks(List<NarrowMarkRef> dst)
    {
        if (dst == null) return;
        foreach (var m in _marks)
        {
            if (m.IsBundled) continue;
            if (m.Map != GameState.CurrentMapName) continue;
            if (m.Kind != 1 && m.Kind != 2) continue;
            dst.Add(new NarrowMarkRef(new FVector(m.X, m.Y, m.Z), m.Kind == 1));
        }
    }

    /// <summary>跟随循环每轮调用（跟随线程，pos 已确认有效）：
    /// 当前地图上有标记在水平 10m 内 → 播报提示（一次靠近只报一次）。</summary>
    public static void CheckNearby(FVector playerPos)
    {
        try
        {
            foreach (var m in _marks)
            {
                if (m.Map != GameState.CurrentMapName) continue;
                double dx = m.X - playerPos.X, dy = m.Y - playerPos.Y;
                double dist = System.Math.Sqrt(dx * dx + dy * dy) / 100.0;
                if (dist <= 10.0)
                {
                    if (!m.NearSpoken)
                    {
                        m.NearSpoken = true;
                        A11yLog.Info($"[路线标记] 靠近标记({dist:F0}m): {m.Note}");
                        A11yTolk.Speak($"前方标记：{m.Note}", interrupt: true);
                    }
                }
                else if (dist > 25.0)
                {
                    m.NearSpoken = false;   // 离开 25m：下次靠近再报
                }
            }
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[路线标记] 靠近检查异常: {ex.Message}");
        }
    }

    /// <summary>标记落盘（maps/marks.json，同 path-cache.json 目录）。
    /// 2026-08-18：只写用户标记（Ctrl+M / 从 marks.json 加载），内置 bundled 标记
    /// 不重复落盘（它们本就随 mod 发布在 bundled-marks.json）。</summary>
    static void Save()
    {
        try
        {
            var sb = new System.Text.StringBuilder();
            sb.Append("[\n");
            bool first = true;
            foreach (var m in _marks)
            {
                if (m.IsBundled) continue;   // 内置不写用户文件（2026-08-18 防误删后仍残留）
                if (!first) sb.Append(",\n");
                first = false;
                sb.Append("  {\"map\":\"").Append(m.Map).Append("\",\"x\":")
                  .Append(m.X.ToString("F0", System.Globalization.CultureInfo.InvariantCulture)).Append(",\"y\":")
                  .Append(m.Y.ToString("F0", System.Globalization.CultureInfo.InvariantCulture)).Append(",\"z\":")
                  .Append(m.Z.ToString("F0", System.Globalization.CultureInfo.InvariantCulture)).Append(",\"note\":\"")
                  .Append(m.Note).Append("\",\"kind\":")
                  .Append(m.Kind).Append("}");
            }
            sb.Append("\n]\n");
            var dir = Path.GetDirectoryName(MarksFile);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            // 2026-08-18：无 BOM UTF8（带 BOM 会被 JsonParser 解析失败，已加 BOM 跳过兜底）
            File.WriteAllText(MarksFile, sb.ToString(), new System.Text.UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[路线标记] 保存失败: {ex.Message}");
        }
    }

    /// <summary>Ctrl+N：删除当前最近的用户标记（2026-08-18 用户要求——误标错点可手动清除）。
    /// 双按确认防误删（5 秒内再按才删，同 Ctrl+K 清缓存模式）。只删用户标记（Ctrl+M 加的或
    /// maps/marks.json 里存的），内置 bundled 标记永不触碰。删除落盘。</summary>
    static long _lastDeletePromptMs;
    public static void DeleteNearestPrompt()
    {
        try
        {
            long now = Environment.TickCount;
            if (now - _lastDeletePromptMs < 5000)
            {
                // 5 秒内再按 → 确认删除
                _lastDeletePromptMs = 0;
                if (DeleteNearest())
                    A11yLog.Info("[路线标记] 已删除最近的用户标记");
                return;   // 播报已在 DeleteNearest 内完成
            }
            _lastDeletePromptMs = now;

            // 第一次按：报最近用户标记 + 距离，提醒再按确认
            if (!GetNearestUserMark(out _, out _, out float distM))
            {
                A11yTolk.Speak("当前地图没有可删除的用户标记", interrupt: true);
                return;
            }
            A11yTolk.Speak($"最近的用户标记距离{distM:F0}米，再按一次删除", interrupt: true);
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[路线标记] 删除标记异常: {ex.Message}");
        }
    }

    /// <summary>删除当前地图上离玩家最近的一个用户标记（内置 bundled 不上榜、不删除）。
    /// 返回是否删成；播报删除结果。</summary>
    static bool DeleteNearest()
    {
        try
        {
            FVector pos = default;
            bool has = false;
            FThreading.RunOnGameThread(() =>
            {
                var pawn = WkUtils.GetControlledPawn();
                if (pawn != null && !pawn.IsDestroyed)
                {
                    pos = pawn.GetActorLocation();
                    has = true;
                }
            });
            if (!has)
            {
                A11yTolk.Speak("无法获取当前位置", interrupt: true);
                return false;
            }

            Mark? nearest = null;
            double nearestD = double.MaxValue;
            foreach (var m in _marks)
            {
                if (m.IsBundled) continue;          // 内置永不动
                if (m.Map != GameState.CurrentMapName) continue;
                double dx = m.X - pos.X, dy = m.Y - pos.Y;
                double d = System.Math.Sqrt(dx * dx + dy * dy);
                if (d < nearestD) { nearestD = d; nearest = m; }
            }
            if (nearest == null)
            {
                A11yTolk.Speak("当前地图没有可删除的用户标记", interrupt: true);
                return false;
            }

            _marks.Remove(nearest);
            Save();
            double distM = nearestD / 100.0;
            A11yTolk.Speak($"已删除标记：{nearest.Note}，距离{distM:F0}米", interrupt: true);
            return true;
        }
        catch (Exception ex)
        {
            A11yLog.Error($"[路线标记] 删除标记异常: {ex.Message}");
            return false;
        }
    }

    /// <summary>当前地图距玩家最近用户标记的水平距离（米）。false = 无可删用户标记。</summary>
    static bool GetNearestUserMark(out string note, out double distM, out float speakM)
    {
        note = "";
        distM = 0;
        speakM = 0;
        try
        {
            FVector pos = default;
            bool has = false;
            FThreading.RunOnGameThread(() =>
            {
                var pawn = WkUtils.GetControlledPawn();
                if (pawn != null && !pawn.IsDestroyed)
                {
                    pos = pawn.GetActorLocation();
                    has = true;
                }
            });
            if (!has) return false;

            double nearestD = double.MaxValue;
            string? nearestNote = null;
            foreach (var m in _marks)
            {
                if (m.IsBundled) continue;
                if (m.Map != GameState.CurrentMapName) continue;
                double dx = m.X - pos.X, dy = m.Y - pos.Y;
                double d = System.Math.Sqrt(dx * dx + dy * dy);
                if (d < nearestD) { nearestD = d; nearestNote = m.Note; }
            }
            if (nearestNote == null) return false;
            note = nearestNote;
            distM = nearestD / 100.0;
            speakM = (float)distM;
            return true;
        }
        catch { return false; }
    }

    static long Num(object v)
    {
        if (v is long l) return l;
        if (v is double d) return (long)d;
        if (v is int i) return i;
        return 0;
    }
}
