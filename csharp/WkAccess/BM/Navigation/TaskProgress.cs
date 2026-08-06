using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using WkAccess.A11y;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 任务点完成记录：任务引导到达过的 renwu/zhixian 点标记为"已完成"，
/// 后续长按导航自动跳过（游戏无任务状态查询 API，静态地图数据无法感知剧情推进；
/// NPC 触发剧情消失后，点位仍在 areas.json 里）。
/// 持久化到 mod 目录 task_progress.txt（热重载/重开游戏不丢）。
///
/// 存档隔离：游戏存档（SaveGames\&lt;steamid&gt;\ArchiveSaveFile.*.sav）是 Protobuf 格式，
/// 每条槽位 field1 内有唯一实例 GUID（field 9）。记录文件首行保存"存档指纹"
/// （所有槽位 GUID 排序拼接）——指纹变化 = 换了新档/新周目 → 自动重置记录，
/// 免去手动 Ctrl+D9。旧文件（无指纹行）保留记录并补写指纹，向前兼容。
/// </summary>
public static class TaskProgress
{
    static readonly HashSet<string> Done = new(StringComparer.Ordinal);
    static string _path = "";
    static string _fingerprint = "";
    static bool _loaded;

    const string FingerprintPrefix = "#fingerprint=";

    public static string KeyOf(string name, float x, float y, float z)
        => $"{name}|{x:F0}|{y:F0}|{z:F0}";

    static void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            var modDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName);
            _path = Path.Combine(modDir, "task_progress.txt");
            var stored = "";
            var lines = new List<string>();
            if (File.Exists(_path))
            {
                foreach (var raw in File.ReadAllLines(_path))
                {
                    var t = raw.Trim();
                    if (t.Length == 0) continue;
                    if (t.StartsWith(FingerprintPrefix)) stored = t.Substring(FingerprintPrefix.Length);
                    else lines.Add(t);
                }
            }
            // 存档指纹：变了 = 新档/新周目 → 清空记录（仅当文件里已有指纹才判定，旧文件保留并补写）
            _fingerprint = ComputeSaveFingerprint();
            if (stored.Length > 0 && _fingerprint.Length > 0 && stored != _fingerprint)
            {
                A11yLog.Warning($"[TaskProgress] 存档指纹变化，任务记录自动重置 ({stored} -> {_fingerprint})");
                lines.Clear();
            }
            else if (_fingerprint.Length > 0)
            {
                _fingerprint = stored.Length > 0 ? stored : _fingerprint;
            }
            foreach (var l in lines) Done.Add(l);
            A11yLog.Debug($"[TaskProgress] 加载完成: {Done.Count} 个已完成任务点, 指纹={(stored.Length > 0 ? "已存" : "新")}");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[TaskProgress] 加载失败: {ex.Message}");
        }
    }

    public static bool IsDone(string key)
    {
        EnsureLoaded();
        return Done.Contains(key);
    }

    public static void MarkDone(string key)
    {
        EnsureLoaded();
        if (!Done.Add(key)) return;
        Save();
        A11yLog.Warning($"[TaskProgress] 任务点标记完成: {key}");
    }

    /// <summary>清空全部记录（手动 Ctrl+D9 调用）。</summary>
    public static void Reset()
    {
        Done.Clear();
        EnsureLoaded();
        Done.Clear();
        Save();
    }

    static void Save()
    {
        try
        {
            var lines = new List<string>();
            if (_fingerprint.Length > 0) lines.Add(FingerprintPrefix + _fingerprint);
            lines.AddRange(Done);
            File.WriteAllLines(_path, lines);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[TaskProgress] 保存失败: {ex.Message}");
        }
    }

    // ── 存档指纹（Protobuf 解析）────────────────────────────

    /// <summary>
    /// 计算当前存档指纹：SaveGames\&lt;steamid&gt;\ArchiveSaveFile.*.sav 全部槽位
    /// 的实例 GUID（field1[9]）排序拼接。返回 "" = 无法读取（此时不触发重置）。
    /// </summary>
    static string ComputeSaveFingerprint()
    {
        try
        {
            var saveDir = FindSaveDir();
            if (saveDir == null) return "";
            var guids = new List<string>();
            foreach (var f in Directory.GetFiles(saveDir, "ArchiveSaveFile.*.sav"))
            {
                try
                {
                    var g = ReadSlotGuid(File.ReadAllBytes(f));
                    if (!string.IsNullOrEmpty(g)) guids.Add(g);
                }
                catch { }
            }
            if (guids.Count == 0) return "";
            guids.Sort(StringComparer.Ordinal);
            return string.Join(",", guids);
        }
        catch (Exception ex)
        {
            A11yLog.Debug($"[TaskProgress] 指纹计算失败: {ex.Message}");
            return "";
        }
    }

    /// <summary>定位存档目录：从 mod 目录上溯到 b1\Saved\SaveGames\&lt;steamid&gt;（取第一个用户目录）。</summary>
    static string? FindSaveDir()
    {
        var dir = new DirectoryInfo(AppDomain.CurrentDomain.BaseDirectory ?? ".");
        for (int i = 0; i < 8 && dir != null; i++)
        {
            if (dir.Name.Equals("b1", StringComparison.OrdinalIgnoreCase))
            {
                var saveRoot = Path.Combine(dir.FullName, "Saved", "SaveGames");
                if (!Directory.Exists(saveRoot)) return null;
                var subs = Directory.GetDirectories(saveRoot);
                return subs.Length > 0 ? subs[0] : saveRoot;
            }
            dir = dir.Parent;
        }
        return null;
    }

    /// <summary>解析 ArchiveSaveFile 槽位实例 GUID：顶层 field1 → 内部 field 9（wire 2 的 ASCII 字符串）。</summary>
    static string? ReadSlotGuid(byte[] b)
    {
        try
        {
            int i = 0;
            if (b.Length < 2 || b[0] != 0x0A) return null;   // field 1, wire 2
            i = 1;
            int f1Len = (int)ReadVarint(b, ref i);
            int end = Math.Min(i + f1Len, b.Length);
            while (i + 1 < end)
            {
                byte k = b[i];
                int field = k >> 3;
                int wire = k & 7;
                i++;
                if (i >= end) break;
                if (wire == 2)
                {
                    int l = (int)ReadVarint(b, ref i);
                    if (field == 9)
                    {
                        if (i + l > b.Length) return null;
                        return System.Text.Encoding.ASCII.GetString(b, i, l);
                    }
                    i += l;
                }
                else if (wire == 0) ReadVarint(b, ref i);
                else if (wire == 5) i += 4;
                else if (wire == 1) i += 8;
                else return null;
            }
            return null;
        }
        catch { return null; }
    }

    static ulong ReadVarint(byte[] b, ref int i)
    {
        ulong v = 0;
        int sh = 0;
        while (i < b.Length)
        {
            byte c = b[i++];
            v |= (ulong)(c & 0x7F) << sh;
            if ((c & 0x80) == 0) return v;
            sh += 7;
        }
        return v;
    }
}
