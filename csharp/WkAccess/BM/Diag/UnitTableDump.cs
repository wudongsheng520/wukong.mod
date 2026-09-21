using System;
using System.Collections.Generic;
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
/// 四段输出（写 `unit-names-dump.txt` 到 mod 目录，TSV，进游戏后按一次下键触发，每次上游戏只导一次）：
///   A) `GetAllUnitBattleInfoExtendDesc()` 原始行：ID / resId / UnitName原始 / 形态 / 品质 / 血条类型
///      / 影神图卡名 / 该 key 解析出的中文
///   B) `GetAllUnitDeadDesc()`：ID / resId / 资产名翻译 / DeathDispConfigPath / DeadPAPath
///   C) `GetAllB2DUnitCommDesc()`：图鉴（B2D）表里 resId → 名字（名字链第 3 级的数据源）
///   D) **逐 resId 判决**：五级名字源（卡名 / B2D / 扩展表 / 手工表 / 资产名）各是什么，
///      以及**最终会念什么**——「（无→怪物）」就是还会念「怪物」的单位，是补词表的唯一依据。
/// 字段名依据（反射实查 GSE.ProtobufDB.dll）：
///   `BtlShare.FUStUnitBattleInfoExtendDesc{ ID, UnitName, QualityType, BloodBarType, ... }`、
///   `BtlB1.FUStUnitDeadDesc{ ID, UnitResID, DeadPAPath, DeathDispConfigPath, ... }`；
///   取数 API：`BGW_GameDB.GetAllUnitBattleInfoExtendDesc / GetAllUnitDeadDesc / GetAllB2DUnitCommDesc`。</summary>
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

            // ── B 段先跑：resId → 资产路径（D 段判决要用）────────────────────────────
            var deadPath = new Dictionary<int, string>();
            int dead = 0;
            var sbB = new StringBuilder();
            try
            {
                var d = BGW_GameDB.GetAllUnitDeadDesc();
                foreach (var kv in d)
                {
                    dead++;
                    var v = kv.Value;
                    var disp = v?.DeathDispConfigPath;
                    var pa = v?.DeadPAPath;
                    var p = string.IsNullOrEmpty(disp) ? pa : disp;
                    if (v != null && v.UnitResID > 0 && !string.IsNullOrEmpty(p) && !deadPath.ContainsKey(v.UnitResID))
                        deadPath[v.UnitResID] = p!;
                    sbB.AppendLine($"B\t{kv.Key}\t{v?.UnitResID}\t{EnemyTracker.TranslateAssetName(p)}\t{disp}\t{pa}");
                }
            }
            catch (Exception ex) { sbB.AppendLine($"# [B] 导出失败: {ex.Message}"); }

            // ── C 段：图鉴（B2D）表 ────────────────────────────────────────────────
            var b2d = new Dictionary<int, string>();
            int b2dRows = 0;
            var sbC = new StringBuilder();
            try
            {
                var all = BGW_GameDB.GetAllB2DUnitCommDesc();
                foreach (var kv in all)
                {
                    b2dRows++;
                    var nm = B1WidgetResolvers.ResolveLocKey(kv.Value?.Name);
                    if (string.IsNullOrEmpty(nm) || B1WidgetResolvers.LooksLikeLocKey(nm)) nm = "";
                    if (!string.IsNullOrEmpty(nm)) b2d[kv.Key] = nm!;
                    sbC.AppendLine($"C\t{kv.Key}\t{kv.Value?.Name}\t{nm}");
                }
            }
            catch (Exception ex) { sbC.AppendLine($"# [C] 导出失败: {ex.Message}"); }

            // ── A 段 + D 段判决 ───────────────────────────────────────────────────
            var sbA = new StringBuilder();
            var locByRes = new Dictionary<int, string>();     // resId → 扩展表里能解析出的中文（任一变体）
            var metaByRes = new Dictionary<int, string[]>();  // resId → [品质, 血条]
            int ext = 0, verdicts = 0, stillMonster = 0;
            sbA.AppendLine("# [A] UnitBattleInfoExtend: ID\tresId\tUnitName原始\t形态(空/key/中文)\t品质\t血条类型\t影神图卡名\tkey解析出的中文");
            sbA.AppendLine("# [D] 逐 resId 判决: resId\t品质\t血条\t卡名\tB2D\t扩展表\t手工表\t资产名\t最终会念");
            try
            {
                var t = BGW_GameDB.GetAllUnitBattleInfoExtendDesc();
                var seen = new HashSet<int>();
                foreach (var kv in t)
                {
                    ext++;
                    var v = kv.Value;
                    int resId = kv.Key / 100;   // ID = resId*100 + 序号
                    string raw = v?.UnitName ?? "";
                    string kind = raw.Length == 0 ? "空" : (B1WidgetResolvers.LooksLikeLocKey(raw) ? "key" : "中文");
                    string loc = raw.Length == 0 ? "" : (B1WidgetResolvers.ResolveLocKey(raw) ?? "");
                    if (B1WidgetResolvers.LooksLikeLocKey(loc)) loc = "";
                    if (!string.IsNullOrEmpty(loc) && !locByRes.ContainsKey(resId)) locByRes[resId] = loc;
                    if (!metaByRes.ContainsKey(resId)) metaByRes[resId] = new[] { v?.QualityType.ToString() ?? "", v?.BloodBarType.ToString() ?? "" };
                    sbA.AppendLine($"A\t{kv.Key}\t{resId}\t{raw}\t{kind}\t{v?.QualityType}\t{v?.BloodBarType}\t{EnemyTracker.PeekCardName(resId)}\t{loc}");

                    if (!seen.Add(resId)) continue;   // D 段每个 resId 只判一次
                    verdicts++;
                    string card = EnemyTracker.PeekCardName(resId) ?? "";
                    string b2dName = b2d.TryGetValue(resId, out var bn) ? bn : "";
                    string locName = locByRes.TryGetValue(resId, out var ln) ? ln : "";
                    string manual = EnemyTracker.PeekManualName(resId) ?? "";
                    string asset = EnemyTracker.TranslateAssetName(deadPath.TryGetValue(resId, out var dp) ? dp : null) ?? "";
                    string final =
                        card.Length > 0 ? card :
                        b2dName.Length > 0 ? b2dName :
                        locName.Length > 0 ? locName :
                        manual.Length > 0 ? manual :
                        asset.Length > 0 ? asset : "（无→怪物）";
                    if (final == "（无→怪物）") stillMonster++;
                    sbA.AppendLine($"D\t{resId}\t{metaByRes[resId][0]}\t{metaByRes[resId][1]}\t{card}\t{b2dName}\t{locName}\t{manual}\t{asset}\t{final}");
                }
            }
            catch (Exception ex) { sbA.AppendLine($"# [A] 导出失败: {ex.Message}"); }

            sb.AppendLine($"# 合计: A={ext} 行, B={dead} 行, C={b2dRows} 行, D={verdicts} 个 resId（其中仍会念「怪物」= {stillMonster}）");
            sb.Append(sbA).Append(sbB).Append(sbC);

            var text = sb.ToString();
            var path = Path.Combine(ModDir, "unit-names-dump.txt");
            Task.Run(() => { try { File.WriteAllText(path, text, new UTF8Encoding(false)); } catch { } });
            A11yLog.Info($"[UnitTableDump] 单位清单导出: A={ext} B={dead} C={b2dRows} D={verdicts}（仍念怪物 {stillMonster}）→ {path}");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[UnitTableDump] 导出异常: {ex.Message}");
        }
    }
}
