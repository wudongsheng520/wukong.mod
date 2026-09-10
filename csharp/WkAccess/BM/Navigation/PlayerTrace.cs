using System.Text;
using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 玩家行进轨迹记录（2026-09-10，诊断用）：每 2 秒把玩家坐标 + 当前地图写一行 JSONL 到
/// mod 目录 nav-trace.jsonl。用途：路线实测后能精确回放"走了哪、在哪停下、是不是原地蹭墙"
/// （原先只有 AirWall 每 20 秒那条，太粗，8 分钟才两个点，判断不了蹭墙）。
/// 只写位置，不碰导航逻辑；看完实测就可以删掉这个类或加开关。
/// </summary>
public static class PlayerTrace
{
    const double IntervalSec = 2.0;
    static DateTime _last = DateTime.MinValue;
    static string _map = "";
    static int _step;

    static string ModDir => Path.Combine(
        AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName);
    static string PathFile => Path.Combine(ModDir, "nav-trace.jsonl");

    public static void Poll()
    {
        var now = DateTime.UtcNow;
        if ((now - _last).TotalSeconds < IntervalSec) return;
        _last = now;
        try
        {
            var pawn = WkUtils.GetControlledPawn();
            if (pawn == null || pawn.IsDestroyed) return;
            var p = pawn.GetActorLocation();
            string map = "";
            try { map = WkUtils.GetWorld()?.GetName() ?? ""; } catch { }
            if (map.IndexOf("Transient", StringComparison.OrdinalIgnoreCase) >= 0) return;

            // 换关：写一条分隔，方便回放时切开
            if (map != _map)
            {
                _map = map;
                File.AppendAllText(PathFile, $"{{\"t\":{Environment.TickCount},\"ev\":\"map\",\"map\":\"{Esc(map)}\"}}\n", Encoding.UTF8);
            }

            _step++;
            File.AppendAllText(PathFile,
                $"{{\"t\":{Environment.TickCount},\"n\":{_step},\"map\":\"{Esc(map)}\"," +
                $"\"x\":{(long)Math.Round(p.X)},\"y\":{(long)Math.Round(p.Y)},\"z\":{(long)Math.Round(p.Z)}}}\n",
                Encoding.UTF8);
        }
        catch (Exception ex)
        {
            A11yLog.Debug($"[Trace] 记录失败: {ex.Message}");
        }
    }

    public static void Stop()
    {
        _last = DateTime.MinValue;
        _map = "";
        _step = 0;
    }

    static string Esc(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");
}
