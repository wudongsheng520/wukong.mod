using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using WkAccess.A11y;
using WkAccess.BM.Navigation;
using WkAccess.BM.UI;

namespace WkAccess.BM.Diag;

/// <summary>一次性「全量单位清单」导出（**仅开发构建**：csproj 里 Stable=true 时整个文件被排除）。
/// 目的（2026-09-21 用户需求）：把游戏自带的两张单位表一次掏空，看清到底有多少单位、哪些
/// **游戏自己没给名字**（下键扫怪只念「怪物」的就是这批），据此把"资产名→中文"词表一次补齐。
///   ① `BGW_GameDB.GetAllUnitBattleInfoExtendDesc()`：ID(=resId*100+序号) → UnitName / 品质 / 血条类型
///   ② `BGW_GameDB.GetAllUnitDeadDesc()`：ID → UnitResID + DeathDispConfigPath/DeadPAPath（资产路径）
/// 写 `unit-names-dump.txt` 到 mod 目录（TSV，一行一个单位）；每次上游戏只导一次（进游戏后按一次下键触发）。
/// 名字字段名依据（反射实查 GSE.ProtobufDB.dll）：
///   `BtlShare.FUStUnitBattleInfoExtendDesc{ ID, UnitName, QualityType, BloodBarType, ... }`、
///   `BtlB1.FUStUnitDeadDesc{ ID, UnitResID, DeadPAPath, DeathDispConfigPath, ... }`。</summary>
public static class UnitTableDump
{
    static bool _started;

    static string ModDir => Path.Combine(AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName);

    /// <summary>在游戏里（按一次下键扫怪时）导出一次；之后直接返回。</summary>
    public static void DumpOnceInGame()
    {
        if (_started) return;
        _started = true;
        try
        {
            var sb = new StringBuilder();
            sb.AppendLine($"# WkAccess 单位清单导出 {DateTime.Now:yyyy-MM-dd HH:mm:ss}");

            int ext = 0, dead = 0;
            try
            {
                var t = BGW_GameDB.GetAllUnitBattleInfoExtendDesc();
                sb.AppendLine("# [A] UnitBattleInfoExtend: ID\tresId\tUnitName原始\t形态(空/key/中文)\t品质\t血条类型\t影神图卡名");
                if (t != null)
                    foreach (var kv in t)
                    {
                        ext++;
                        var v = kv.Value;
                        int resId = kv.Key / 100;   // ID = resId*100 + 序号
                        string name = v?.UnitName ?? "";
                        string kind = name.Length == 0 ? "空" : (B1WidgetResolvers.LooksLikeLocKey(name) ? "key" : "中文");
                        sb.AppendLine($"A\t{kv.Key}\t{resId}\t{name}\t{kind}\t{v?.QualityType}\t{v?.BloodBarType}\t{EnemyTracker.PeekCardName(resId)}");
                    }
            }
            catch (Exception ex) { sb.AppendLine($"# [A] 导出失败: {ex.Message}"); }

            try
            {
                var d = BGW_GameDB.GetAllUnitDeadDesc();
                sb.AppendLine("# [B] UnitDead: ID\tresId\t资产名翻译\tDeathDispConfigPath\tDeadPAPath");
                if (d != null)
                    foreach (var kv in d)
                    {
                        dead++;
                        var v = kv.Value;
                        var disp = v?.DeathDispConfigPath;
                        var pa = v?.DeadPAPath;
                        var p = string.IsNullOrEmpty(disp) ? pa : disp;
                        sb.AppendLine($"B\t{kv.Key}\t{v?.UnitResID}\t{EnemyTracker.TranslateAssetName(p)}\t{disp}\t{pa}");
                    }
            }
            catch (Exception ex) { sb.AppendLine($"# [B] 导出失败: {ex.Message}"); }

            sb.AppendLine($"# 合计: A={ext} 行, B={dead} 行");

            var text = sb.ToString();
            var path = Path.Combine(ModDir, "unit-names-dump.txt");
            Task.Run(() => { try { File.WriteAllText(path, text, new UTF8Encoding(false)); } catch { } });
            A11yLog.Info($"[UnitTableDump] 单位清单导出: A={ext} 行 B={dead} 行 → {path}");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[UnitTableDump] 导出异常: {ex.Message}");
        }
    }
}
