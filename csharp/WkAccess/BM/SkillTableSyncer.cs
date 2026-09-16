using System.Diagnostics;
using System.Text;
using WkAccess.A11y;

namespace WkAccess.BM;

/// <summary>
/// 技能表同步（2026-08-29 开发工具，Ctrl+S 触发）：
/// 审查游戏目录固化的 4 张数据表（attack-movesets/warnings/skeletons/waves.bundled.json），
/// 与开发仓库 csharp\WkAccess\ 比对，有更新则复制回仓库、git 提交并 push origin dev。
/// 后台线程执行（git 操作可能耗时数十秒，不能卡游戏线程），结果由调用方投递回游戏线程播报。
///
/// ★闸门与推送策略：
///   ① 启用标记（2026-09-14 老师批复）：必须显式存在 <see cref="EnableMarker"/> 才生效
///      （默认不存在 = 按了没用，防玩家机/日常游玩误触）。
///   ② 自动 push（2026-09-17 用户明确要求恢复）：Ctrl+S = 落盘 → 复制回仓库 → 提交 → push origin dev；
///      推送失败会提示"稍后再按一次 Ctrl+S 补推"，且无新数据时也会补推上次失败的提交。
///      注意：本机就是开发机，一次误按就会改开发仓库并推远端。
/// </summary>
public static class SkillTableSyncer
{
    /// <summary>开发仓库 mod 目录（本机路径；发布版无此路径，功能自动失效）</summary>
    const string RepoModDir = @"E:\mod\wukong.mod\csharp\WkAccess";

    /// <summary>
    /// ★开发机启用标记：这个文件**存在**时本工具才工作。
    /// 默认不存在 → 游戏内按 Ctrl+S 只会听到"已停用"，不碰任何文件、不碰 git。
    /// 需要同步时手动创建：E:\mod\.skilltable-sync-enabled（空文件即可），用完删掉。
    /// </summary>
    const string EnableMarker = @"E:\mod\.skilltable-sync-enabled";

    static readonly string[] Files =
    {
        "attack-movesets.bundled.json",
        "attack-warnings.bundled.json",
        "attack-skeletons.bundled.json",
        "attack-waves.bundled.json",
    };

    /// <summary>审查 + 同步，返回播报文本。后台线程调用。</summary>
    public static string Run()
    {
        try
        {
            // ★闸门 ①：没有启用标记 → 直接停用（玩家机器/日常游玩永远不会走到下面的逻辑）
            if (!File.Exists(EnableMarker))
            {
                A11yLog.Info($"[SkillTableSync] 已停用（未找到启用标记 {EnableMarker}），本次不做任何事");
                return "技能表同步已停用（需要开发机标记）";
            }

            if (!Directory.Exists(RepoModDir))
                return "未找到开发仓库，技能表同步仅限开发机";

            var modDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory ?? ".", Common.ModDir, BuildInfo.ModName);
            // csharp\WkAccess 上溯两级 = 仓库根
            var repoRoot = Path.GetFullPath(Path.Combine(RepoModDir, @"..\.."));
            var git = FindGit();
            var changed = new List<string>();
            foreach (var f in Files)
            {
                var src = Path.Combine(modDir, f);
                var dst = Path.Combine(RepoModDir, f);
                if (!File.Exists(src)) continue;
                if (!File.Exists(dst) || !Md5Equals(src, dst))
                {
                    File.Copy(src, dst, true);
                    changed.Add(f);
                }
            }
            if (changed.Count == 0)
            {
                // 无文件更新时：上次 push 失败会留下"本地已提交、远端没有"的未推送提交，
                // 不能直接报无更新（否则"再按一次补推"永远不执行，2026-08-29 老师核对）。
                if (git == null) return "技能表无更新";
                var (code, output) = RunProcCapture(git, "rev-list --count origin/dev..dev", repoRoot);
                if (code == 0 && output.Trim() != "0")
                {
                    if (RunProc(git, "push origin dev", repoRoot) == 0)
                        return "技能表无新数据，已补推上次未推送的提交";
                    return "技能表无更新（本地有未推送提交，推送仍失败，稍后再按一次）";
                }
                return "技能表无更新";
            }

            if (git == null) return "技能表已复制到开发仓库，但找不到 git 命令，无法提交";

            // git add 只加这 4 张表（不带仓库里其它未提交改动）
            var adds = string.Join(" ", Files.Select(f => "csharp/WkAccess/" + f));
            if (RunProc(git, $"add {adds}", repoRoot) != 0) return "技能表已复制，但 git 提交失败";

            var msg = $"data: 技能表同步 {DateTime.Now:yyyy-MM-dd HH:mm}（{string.Join("、", changed)}）";
            if (RunProc(git, $"commit -m \"{msg}\"", repoRoot) != 0) return "技能表已复制，但 git 提交失败";

            // 自动 push（2026-09-17 用户要求恢复）：失败不致命，提示再按一次补推
            if (RunProc(git, "push origin dev", repoRoot) != 0)
                return "技能表已提交到本地，推送失败，稍后再按一次 Ctrl+S 补推";

            A11yLog.Info($"[SkillTableSync] 已同步: {string.Join(", ", changed)}");
            return "技能表已更新，已提交并推送";
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[SkillTableSync] 异常: {ex.GetType().Name}: {ex.Message}");
            return "技能表同步失败";
        }
    }

    /// <summary>查找 git：PATH 优先（试运行 --version），回退常见安装路径；找不到返回 null。</summary>
    static string? FindGit()
    {
        try
        {
            var psi = new ProcessStartInfo("git", "--version")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi);
            if (p != null)
            {
                p.WaitForExit(3000);
                if (p.ExitCode == 0) return "git";
            }
        }
        catch { }
        foreach (var cand in new[]
        {
            @"C:\Program Files\Git\cmd\git.exe",
            @"C:\Program Files\Git\bin\git.exe",
            @"C:\Program Files (x86)\Git\cmd\git.exe",
        })
        {
            if (File.Exists(cand)) return cand;
        }
        return null;
    }

    static bool Md5Equals(string a, string b)
    {
        try
        {
            using var md5 = System.Security.Cryptography.MD5.Create();
            return md5.ComputeHash(File.ReadAllBytes(a))
                   .SequenceEqual(md5.ComputeHash(File.ReadAllBytes(b)));
        }
        catch { return false; }
    }

    /// <summary>同步执行 git 子命令，返回退出码；超时（40s）视为失败。</summary>
    static int RunProc(string git, string args, string cwd) => RunProcCapture(git, args, cwd).Code;

    /// <summary>同步执行 git 子命令并带回标准输出；超时（40s，网络不通时 push 会卡）视为失败。</summary>
    static (int Code, string Output) RunProcCapture(string git, string args, string cwd)
    {
        try
        {
            var psi = new ProcessStartInfo(git, args)
            {
                WorkingDirectory = cwd,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            using var p = Process.Start(psi);
            if (p == null) return (-1, "");
            var so = p.StandardOutput.ReadToEndAsync();
            var se = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(40000))
            {
                try { p.Kill(); } catch { }
                return (-1, "");
            }
            if (p.ExitCode != 0)
                A11yLog.Warning($"[SkillTableSync] git {args} 退出码 {p.ExitCode}: {se.Result.Trim()}");
            return (p.ExitCode, so.Result.Trim());
        }
        catch (Exception ex)
        {
            A11yLog.Warning($"[SkillTableSync] 启动 git 失败: {ex.Message}");
            return (-1, "");
        }
    }
}
