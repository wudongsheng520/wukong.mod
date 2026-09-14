using System.Diagnostics;
using System.Text;
using WkAccess.A11y;

namespace WkAccess.BM;

/// <summary>
/// 技能表同步（2026-08-29 开发工具，Ctrl+S 触发）：
/// 审查游戏目录固化的 4 张数据表（attack-movesets/warnings/skeletons/waves.bundled.json），
/// 与开发仓库 csharp\WkAccess\ 比对，有更新则复制回仓库并 git 提交（**不再自动 push**）。
/// 后台线程执行（git 操作可能耗时，不能卡游戏线程），结果由调用方投递回游戏线程播报。
///
/// ★2026-09-14 安全闸门（老师批复，用户点头）：
///   原实现只靠"仓库路径不存在"来区分开发机与玩家机器 —— 但**用户本机就是开发机**，
///   等于用户在游戏里误按一下 Ctrl+S 就能改写开发仓库、并且被自动 push 到 origin/dev。
///   现在改为两条硬约束：
///     ① 必须显式存在启用标记文件 <see cref="EnableMarker"/> 才生效（默认不存在 = 按了也没用）；
///     ② **不再调用 git push**：只做本地提交，推送由人手动执行。
///   需要真正的开发机同步时，手动创建那个标记文件即可（见 EnableMarker 注释）。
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
                // 无文件更新时：如果本地还有未推送的提交，提醒人手动推（★闸门 ②：本工具不再 push）
                if (git == null) return "技能表无更新";
                var (code, output) = RunProcCapture(git, "rev-list --count origin/dev..dev", repoRoot);
                if (code == 0 && output.Trim() != "0")
                    return "技能表无新数据（本地有未推送的提交，请手动 push）";
                return "技能表无更新";
            }

            if (git == null) return "技能表已复制到开发仓库，但找不到 git 命令，无法提交";

            // git add 只加这 4 张表（不带仓库里其它未提交改动）
            var adds = string.Join(" ", Files.Select(f => "csharp/WkAccess/" + f));
            if (RunProc(git, $"add {adds}", repoRoot) != 0) return "技能表已复制，但 git 提交失败";

            var msg = $"data: 技能表同步 {DateTime.Now:yyyy-MM-dd HH:mm}（{string.Join("、", changed)}）";
            if (RunProc(git, $"commit -m \"{msg}\"", repoRoot) != 0) return "技能表已复制，但 git 提交失败";

            // ★闸门 ②：不再自动 push（推送交给人在终端里做，避免游戏内一次误按改写远端）
            A11yLog.Info($"[SkillTableSync] 已同步并本地提交（未推送）: {string.Join(", ", changed)}");
            return "技能表已更新并提交到本地（推送请手动执行）";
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

    /// <summary>同步执行 git 子命令并带回标准输出；超时（40s）视为失败。</summary>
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
