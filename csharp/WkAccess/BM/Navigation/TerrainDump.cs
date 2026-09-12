using System.Text;
using WkAccess.A11y;
using WkAccess.A11y.UE;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 地形快照（Ctrl+D6，2026-09-13 深夜新增）。
///
/// <para>【解决什么】离线从 pak 挖出的 258 张地形瓦片里，77 张没有世界摆放信息
/// （"两轴都无法求步长"），第四~六章地标又全是 (0,0) 占位、没有 Z 锚点，钉不回去。
/// 但游戏运行时这些地形是真实摆在世界里的——本按键枚举玩家周围的地形 actor，
/// 读出每个 actor 的摆放变换（原点/朝向/缩放），日志一行一个：</para>
///
/// <code>[TerrainDump] ★地形行: map=30 actor=LYS_Landscape_Grid_0_2 class=... loc=(x,y,z) rot=(p,y,r) scale=(x,y,z)</code>
///
/// <para>离线拿这些行 + 瓦片自带的网格索引（minSX/minSY）就能把整片瓦片摆回世界坐标。
/// 【怎么用】传送到任意土地庙，按一次 Ctrl+D6 即可（读的是当前流送区域内的所有地形，
/// 不用走遍每个点）。</para>
/// </summary>
internal static class TerrainDump
{
    internal static void Dump()
    {
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine("[TerrainDump] ═══════════ 地形快照 ═══════════");
            var pawn = WkUtils.GetControlledPawn();
            if (pawn == null || pawn.IsDestroyed)
            {
                A11yLog.Warning("[TerrainDump] 取不到玩家");
                A11yTolk.Speak("地形快照：取不到玩家位置", interrupt: true);
                return;
            }
            var p = pawn.GetActorLocation();
            string mapName = GameState.CurrentMapName ?? "";
            int mapId = AreasData.MapIdFromMapName(mapName);
            sb.AppendLine("[TerrainDump] 玩家 (" + F(p.X) + "," + F(p.Y) + "," + F(p.Z)
                + ")  map=" + mapId + "  " + mapName);

            var world = WkUtils.GetWorld();
            int total = 0, kept = 0;
            if (world == null)
            {
                sb.AppendLine("[TerrainDump] World 不可用");
            }
            else
            {
                var actors = world.GetAllActorsOfClassList<AActor>();
                if (actors == null)
                {
                    sb.AppendLine("[TerrainDump] 枚举不可用");
                }
                else
                {
                    foreach (var a in actors)
                    {
                        if (a == null || a.IsDestroyed) continue;
                        string cls = "", nm = "";
                        try { cls = a.GetClass()?.GetName() ?? ""; nm = a.GetName() ?? ""; }
                        catch { }
                        if (!cls.Contains("Landscape") && !nm.Contains("Landscape")) continue;
                        total++;
                        var al = a.GetActorLocation();
                        double dx = al.X - p.X, dy = al.Y - p.Y;
                        if (dx * dx + dy * dy > 1e10) continue;   // 100km 外不管
                        kept++;
                        string loc = F(al.X) + "," + F(al.Y) + "," + F(al.Z);
                        string rot = "?", sc = "?";
                        try
                        {
                            var ar = a.GetActorRotation();
                            rot = F(ar.Pitch) + "," + F(ar.Yaw) + "," + F(ar.Roll);
                            var asc = a.GetActorScale3D();
                            sc = F(asc.X) + "," + F(asc.Y) + "," + F(asc.Z);
                        }
                        catch (Exception ex)
                        {
                            sb.AppendLine("[TerrainDump] !!" + nm + " 变换读取失败: " + ex.Message);
                        }
                        sb.AppendLine("[TerrainDump] ★地形行: map=" + mapId + " actor=" + nm
                            + " class=" + cls + " loc=(" + loc + ") rot=(" + rot + ") scale=(" + sc + ")");
                    }
                }
            }
            sb.AppendLine("[TerrainDump] 地形 actor 共 " + total + " 个，玩家附近 " + kept + " 个");
            foreach (var line in sb.ToString().Split('\n'))
                if (line.Trim().Length > 0) A11yLog.Info(line.TrimEnd());
            A11yTolk.Speak("地形快照完成，抓到 " + kept + " 个地形", interrupt: true);
        }
        catch (Exception ex)
        {
            A11yLog.Error("[TerrainDump] 异常: " + ex.Message);
            A11yTolk.Speak("地形快照出错", interrupt: true);
        }
    }

    static string F(double v) => v.ToString("F2", System.Globalization.CultureInfo.InvariantCulture);
}
