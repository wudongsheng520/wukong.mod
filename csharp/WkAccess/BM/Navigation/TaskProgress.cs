using System;
using System.Collections.Generic;
using System.IO;
using WkAccess.A11y;

namespace WkAccess.BM.Navigation;

/// <summary>
/// 任务点完成记录：任务引导到达过的 renwu/zhixian 点标记为"已完成"，
/// 后续长按导航自动跳过（游戏无任务状态查询 API，静态地图数据无法感知剧情推进；
/// NPC 触发剧情消失后，点位仍在 areas.json 里）。
/// 持久化到 mod 目录 task_progress.txt（每行一个 key，热重载/重开游戏不丢）。
/// </summary>
public static class TaskProgress
{
    static readonly HashSet<string> Done = new(StringComparer.Ordinal);
    static string _path = "";
    static bool _loaded;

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
            if (!File.Exists(_path)) return;
            foreach (var line in File.ReadAllLines(_path))
            {
                var t = line.Trim();
                if (t.Length > 0) Done.Add(t);
            }
            A11yLog.Debug($"[TaskProgress] 加载完成: {Done.Count} 个已完成任务点");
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
        try
        {
            File.WriteAllLines(_path, Done);
            A11yLog.Warning($"[TaskProgress] 任务点标记完成: {key}");
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[TaskProgress] 保存失败: {ex.Message}");
        }
    }

    /// <summary>清空全部记录（新存档/换档时手动调用）。</summary>
    public static void Reset()
    {
        Done.Clear();
        EnsureLoaded();
        Done.Clear();
        try
        {
            if (File.Exists(_path)) File.Delete(_path);
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[TaskProgress] 重置保存失败: {ex.Message}");
        }
    }
}
