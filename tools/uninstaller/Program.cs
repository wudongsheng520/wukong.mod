// WkAccess 卸载器（程序集名 WkAccess-uninstall，发布名 卸载WkAccess-mod.exe）
//
// 干什么：把随稳定版压缩包发出去的东西从游戏目录里清干净——
//   · b1\Binaries\Win64\ 根下的语音/读屏相关文件（2026-11-29 换成 Tolk 2.0 整套后是 15 个：
//     version.dll 注入钩子、Tolk.dll 语音引擎、nvdaControllerClient64.dll（NVDA 的桥）、
//     保益 byctrl-x64.dll + byctrl.conf、争渡 ZDSRAPI_x64.dll + ZDSRAPI.ini、
//     之多云 ZDCloudAPI.dll + TTSHelper.dll + TTSHelperIFly.dll、SAAPI64.dll、
//     dolapi32.dll / ibmeci.dll / PCTKUSR.dll；另加旧包的 BoyCtrl-x64.dll 等残留名，
//     完整名单见 RootDlls 的注释）
//   · b1\Binaries\Win64\CSharpLoader\（加载器框架 + Mods\WkAccess 本体，含玩家日志/缓存/复查记录）
//   · 包根那几份说明文档与 licenses\（**只在内容确实是本 mod 的时候才删**，见 LooksLikeOurs）
// 不碰游戏本体一个字节。
//
// 历史：
//   2026-09-02 首次编写（单文件 WinForms），随群里单独发给玩家。
//   2026-10-04 更新（随 26.10.4.3 稳定版一起发，命令行开关见下）：
//     ① **补上 ZDSRAPI_x64.dll**——旧版名单里没有它（那时包里也没带争渡桥），
//        玩家用完卸载器会在 bin64 根残留一个 404KB 的 DLL。这是本次更新的主因。
//     ② 不再写死开发机那台 `E:\Steam\...`：自动查找改成「工具自己所在目录往上找 4 层」→
//        「注册表 SteamPath + 所有 Steam 库（libraryfolders.vdf）」→「几个常见默认位置」。
//        玩家把压缩包解进游戏根再运行，第一条就命中，不必手选。
//     ③ 删不掉时**逐个列出是哪个文件**（旧版只说一句"部分文件未能删除"，出问题没法排查）。
//     ④ CSharpLoader 里还有**别人的 mod** 时，只删 Mods\WkAccess，加载器框架与别的 mod 一律保留——
//        旧版会整个删掉 CSharpLoader，等于顺手废掉别人装的 mod。
//     ⑤ 命令行开关（自测/远程排查用，普通玩家用不到）：
//          --dir=<游戏根目录>   指定目录，跳过自动查找
//          --yes                跳过确认弹窗
//          --quiet              全程不弹窗，靠退出码汇报（0=删干净 1=有残留 2=没找到/取消 3=游戏在跑）
//          --selfdelete         强制把自己也删掉（默认只在"工具就在游戏目录里"时才自杀）
//   2026-10-05（随 26.10.5 稳定版）：
//     ① **修一个一直存在的漏删**：LooksLikeOurs 原来只读文档开头 512 个字符找 "WkAccess"，
//        而 更新日志.txt 里第一次出现它是在第 2458 个字符（"卸载WkAccess-mod.exe"那行），
//        所以卸载完游戏根目录会剩下一个 更新日志.txt。现在改成读整份文件（上限 256KB）。
//     ② 本版起发布包**不再随带**保益／争渡／System Access 三家的桥 DLL（只留 NVDA），
//        但 RootDlls 名单**一个都没减**——旧包装过它们，卸载必须照清（原因见 RootDlls 注释）。
//
// 退出码：0 删干净 / 1 有残留 / 2 没找到游戏目录或用户取消 / 3 游戏正在运行
//
// 注意：本文件是**无 BOM 的 UTF-8**（与仓库其它 .cs 一致），里面有中文字面量，
//       用 csc 编译必须带 /codepage:65001，否则中文会变乱码。见同目录 build-uninstaller.ps1。
//       csc（.NET Framework 自带那个）只支持 C# 5，本文件不用字符串插值等新语法。

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;

namespace WkAccessUninstaller
{
    internal static class Program
    {
        /// <summary>bin64 根：注入钩子 + 语音引擎 + 各读屏桥与配置。
        /// ★ 2026-10-05 起发布包曾**只随带 NVDA 这一份桥**（nvdaControllerClient64.dll），
        /// 保益 / 争渡 / System Access 三份移出发布包、改由玩家自备；
        /// ★ 2026-11-29 换成 Tolk 2.0 整套后，桥又都随包了（保益 byctrl-x64.dll、争渡
        /// ZDSRAPI_x64.dll、之多云 ZDCloudAPI.dll + TTSHelper*.dll、System Access SAAPI64.dll、
        /// SuperNova dolapi32/ibmeci、PC-Talker PCTKUSR）以及两份配置（byctrl.conf / ZDSRAPI.ini）。
        /// 这份名单**一个都不能删**：玩家从更早的版本升上来时，旧包可能装过别的名字
        /// （老包里保益叫 BoyCtrl-x64.dll、SuperNova 叫 dolapi64.dll），卸载器得照样清掉，
        /// 否则卸载后残留。</summary>
        private static readonly string[] RootDlls = new string[]
        {
            "version.dll",
            "Tolk.dll",
            "TolkGml.dll",                  // GameMaker 封装（全盘接入大佬包后跟着下发，本 mod 不 Load 它）
            "nvdaControllerClient64.dll",
            "SAAPI64.dll",
            "ZDSRAPI_x64.dll",
            "ZDSRAPI.ini",
            "BoyCtrl-x64.dll",              // 旧版 Tolk 里保益叫这个名（玩家自备/旧包残留）
            "byctrl-x64.dll",               // 2026-11-29 起 Tolk 2.0 用的是这个名
            "byctrl.conf",                  // 保益的通道配置（随包）
            "ZDCloudAPI.dll",               // 之多云
            "TTSHelper.dll",                // 之多云/争渡的语音引擎（32 位，给桥用）
            "TTSHelperIFly.dll",
            "dolapi32.dll",                 // SuperNova
            "ibmeci.dll",
            "PCTKUSR.dll"                   // PC-Talker
        };

        /// <summary>加载器框架的固定文件（随包发出去的那几个；只在没有别人的 mod 时才连框架一起删）。</summary>
        private static readonly string[] LoaderFiles = new string[]
        {
            "0Harmony.dll",
            "b1cs.ini",
            "CSharpManager.bin",
            "CSharpModBase.dll",
            "Mono.Cecil.dll",
            "Mono.Cecil.Mdb.dll",
            "Mono.Cecil.Pdb.dll",
            "Mono.Cecil.Rocks.dll",
            "SharpDX.dll",
            "SharpDX.XInput.dll"
        };

        /// <summary>包根随包的说明文档（删之前要用 LooksLikeOurs 确认是本 mod 的那份）。</summary>
        private static readonly string[] RootDocs = new string[]
        {
            "安装说明.txt",
            "更新日志.txt",
            "操作键位说明.txt",
            "文件校验.txt"
        };

        /// <summary>常见默认安装位置（自动查找的最后兜底）。</summary>
        private static readonly string[] CommonRoots = new string[]
        {
            "C:\\Program Files (x86)\\Steam\\steamapps\\common\\BlackMythWukong",
            "C:\\Program Files\\Steam\\steamapps\\common\\BlackMythWukong",
            "D:\\Steam\\steamapps\\common\\BlackMythWukong",
            "E:\\Steam\\steamapps\\common\\BlackMythWukong",
            "F:\\Steam\\steamapps\\common\\BlackMythWukong",
            "D:\\SteamLibrary\\steamapps\\common\\BlackMythWukong",
            "E:\\SteamLibrary\\steamapps\\common\\BlackMythWukong",
            "F:\\SteamLibrary\\steamapps\\common\\BlackMythWukong"
        };

        [STAThread]
        private static int Main(string[] args)
        {
            bool yes = false;
            bool quiet = false;
            bool forceSelfDelete = false;
            string dir = null;
            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i] == null ? "" : args[i].Trim();
                if (a.Equals("--yes", StringComparison.OrdinalIgnoreCase)) yes = true;
                else if (a.Equals("--quiet", StringComparison.OrdinalIgnoreCase)) quiet = true;
                else if (a.Equals("--selfdelete", StringComparison.OrdinalIgnoreCase)) forceSelfDelete = true;
                else if (a.StartsWith("--dir=", StringComparison.OrdinalIgnoreCase)) dir = a.Substring(6).Trim().Trim('"');
                else if (dir == null && a.Length > 1 && Directory.Exists(a)) dir = a;   // 直接把目录拖到 exe 上也认
            }

            // ⓪ 找游戏目录：指定 > 自动查找 > 手动选
            string game = null;
            if (!string.IsNullOrEmpty(dir) && IsGameRoot(dir)) game = Path.GetFullPath(dir);
            if (game == null) game = FindGame();
            if (game == null)
            {
                if (quiet) return 2;
                DialogResult pick = MessageBox.Show(
                    "未能自动找到游戏目录。\n\n是否手动选择游戏根目录（BlackMythWukong 文件夹）？",
                    "提示", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (pick == DialogResult.Yes)
                {
                    using (FolderBrowserDialog fbd = new FolderBrowserDialog())
                    {
                        fbd.Description = "请选择游戏根目录（包含 b1 文件夹的 BlackMythWukong 目录）";
                        if (fbd.ShowDialog() == DialogResult.OK && IsGameRoot(fbd.SelectedPath)) game = fbd.SelectedPath;
                    }
                }
            }
            if (game == null)
            {
                if (quiet) return 2;
                MessageBox.Show("未找到游戏目录，卸载已取消。", "已取消", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return 2;
            }

            // ① 动手前让玩家看清"要卸的是哪个目录"（旧版没显示，选错了也不知道）
            if (!yes && !quiet)
            {
                DialogResult r = MessageBox.Show(
                    "是否卸载黑神话悟空 WkAccess 无障碍 mod？\n\n游戏目录：" + game +
                    "\n\n将删除 mod 相关文件（含 version.dll 与各家读屏桥 DLL），不影响游戏本体。",
                    "卸载 WkAccess mod", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (r != DialogResult.Yes) return 2;
            }

            // ② 游戏在跑就别动（文件被占用，删一半更糟）
            Process[] running = Process.GetProcessesByName("b1-Win64-Shipping");
            if (running.Length > 0)
            {
                if (quiet) return 3;
                MessageBox.Show("检测到游戏正在运行！\n请先完全退出游戏，再重新运行本工具。",
                    "警告", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return 3;
            }

            string bin64 = Path.Combine(game, Path.Combine("b1", Path.Combine("Binaries", "Win64")));
            string loader = Path.Combine(bin64, "CSharpLoader");
            string mods = Path.Combine(loader, "Mods");
            string ourMod = Path.Combine(mods, "WkAccess");

            List<string> failed = new List<string>();
            List<string> notes = new List<string>();

            // ③ bin64 根的 6 个 DLL
            foreach (string name in RootDlls)
            {
                string p = Path.Combine(bin64, name);
                if (File.Exists(p) && !TryDeleteFile(p)) failed.Add(p);
            }

            // ④ mod 本体
            if (Directory.Exists(ourMod) && !TryDeleteDir(ourMod)) failed.Add(ourMod);

            // ⑤ 加载器：Mods\ 下还有别人的 mod → 只删我们自己的，框架和别人的东西一律保留
            bool otherMods = false;
            if (Directory.Exists(mods))
            {
                string[] left = Directory.GetFileSystemEntries(mods);
                otherMods = left.Length > 0;
            }
            if (Directory.Exists(loader))
            {
                if (otherMods)
                {
                    notes.Add("加载器里还有别的 mod，已保留 CSharpLoader 与那些 mod（只删了 WkAccess）");
                }
                else if (!TryDeleteDir(loader))
                {
                    // 整个目录删不掉（多半被占用）：退一步，逐个删我们随包发出去的文件
                    foreach (string name in LoaderFiles)
                    {
                        string p = Path.Combine(loader, name);
                        if (File.Exists(p) && !TryDeleteFile(p)) failed.Add(p);
                    }
                    TryDeleteEmptyDir(mods);
                    TryDeleteEmptyDir(loader);
                }
            }

            // ⑥ 包根的说明文档 + licenses\（内容确认是本 mod 的才删）
            foreach (string name in RootDocs)
            {
                string p = Path.Combine(game, name);
                if (File.Exists(p) && LooksLikeOurs(p) && !TryDeleteFile(p)) failed.Add(p);
            }
            string licenses = Path.Combine(game, "licenses");
            if (File.Exists(Path.Combine(licenses, "来源说明.txt")) && !TryDeleteDir(licenses)) failed.Add(licenses);

            // ⑦ 复查：目标一个一个再看一眼（删不掉的、删了又冒出来的都算残留）
            foreach (string name in RootDlls)
            {
                string p = Path.Combine(bin64, name);
                if (File.Exists(p) && !failed.Contains(p)) failed.Add(p);
            }
            if (Directory.Exists(ourMod) && !failed.Contains(ourMod)) failed.Add(ourMod);
            if (!otherMods && Directory.Exists(loader) && !failed.Contains(loader)) failed.Add(loader);

            // ⑧ 汇报
            bool ok = failed.Count == 0;
            string exePath = CurrentExePath();
            bool selfInside = !string.IsNullOrEmpty(exePath) && IsUnder(exePath, game);

            if (!quiet)
            {
                if (!ok)
                {
                    StringBuilder sb = new StringBuilder();
                    sb.AppendLine("部分文件未能删除（可能被占用）。");
                    sb.AppendLine("请确认游戏已完全退出后重试。");
                    sb.AppendLine();
                    sb.AppendLine("没删掉的：");
                    for (int i = 0; i < failed.Count && i < 10; i++) sb.AppendLine("  " + failed[i]);
                    if (failed.Count > 10) sb.AppendLine("  ...（共 " + failed.Count + " 项）");
                    MessageBox.Show(sb.ToString(), "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
                else
                {
                    string msg = "卸载完成！\n\nmod 已彻底清除，游戏本体未受影响。";
                    if (notes.Count > 0)
                    {
                        msg += "\n\n";
                        for (int i = 0; i < notes.Count; i++) msg += notes[i] + "\n";
                    }
                    if (selfInside || forceSelfDelete)
                    {
                        msg += "\n本工具自己也会在几秒后自动删除。";
                    }
                    msg += "\n\n重新安装：解压稳定版压缩包，把里面的 b1 文件夹复制进游戏目录合并即可。";
                    MessageBox.Show(msg, "完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }

            // ⑨ 收尾：工具本身就在游戏目录里（跟着压缩包解出来的那种）时，把自己也删掉，免得留个 exe
            if (ok && (forceSelfDelete || selfInside)) ScheduleSelfDelete(exePath);

            return ok ? 0 : 1;
        }

        // ── 找游戏目录 ───────────────────────────────────────────────────────────

        /// <summary>游戏根判定：<c>&lt;根&gt;\b1\Binaries\Win64\b1-Win64-Shipping.exe</c> 存在。</summary>
        private static bool IsGameRoot(string dir)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return false;
            return File.Exists(Path.Combine(dir, Path.Combine("b1", Path.Combine("Binaries", Path.Combine("Win64", "b1-Win64-Shipping.exe")))));
        }

        private static string FindGame()
        {
            // ① 工具自己所在目录往上找 4 层：玩家把压缩包解进游戏根时，第一条就命中
            string self = CurrentExeDir();
            for (int i = 0; i < 4 && !string.IsNullOrEmpty(self); i++)
            {
                if (IsGameRoot(self)) return self;
                DirectoryInfo up = Directory.GetParent(self);
                self = up == null ? null : up.FullName;
            }

            // ② 注册表里的 Steam 安装位置 + 它记录的所有 Steam 库（libraryfolders.vdf）
            List<string> libs = SteamLibraries();
            for (int i = 0; i < libs.Count; i++)
            {
                string cand = Path.Combine(libs[i], Path.Combine("steamapps", Path.Combine("common", "BlackMythWukong")));
                if (IsGameRoot(cand)) return cand;
            }

            // ③ 常见默认位置兜底
            for (int i = 0; i < CommonRoots.Length; i++)
            {
                if (IsGameRoot(CommonRoots[i])) return CommonRoots[i];
            }
            return null;
        }

        /// <summary>Steam 库根目录清单：注册表 SteamPath（含 InstallPath 兜底）+ libraryfolders.vdf 里所有库。</summary>
        private static List<string> SteamLibraries()
        {
            List<string> roots = new List<string>();
            List<string> found = new List<string>();

            string steam = ReadRegistryString(Registry.CurrentUser, "Software\\Valve\\Steam", "SteamPath");
            if (string.IsNullOrEmpty(steam))
            {
                steam = ReadRegistryString(Registry.LocalMachine, "SOFTWARE\\WOW6432Node\\Valve\\Steam", "InstallPath");
            }
            if (string.IsNullOrEmpty(steam))
            {
                steam = ReadRegistryString(Registry.LocalMachine, "SOFTWARE\\Valve\\Steam", "InstallPath");
            }

            if (!string.IsNullOrEmpty(steam))
            {
                steam = steam.Replace('/', '\\').TrimEnd('\\');
                AddDistinct(roots, steam);

                // libraryfolders.vdf：v2 格式里每条库都有 "path" "X:\\...\\SteamLibrary"；
                // 老格式直接是 "1" "D:\\SteamLibrary"。两种都靠"带盘符的引号字符串"一把捞，
                // 捞到的可能是双反斜杠（vdf 的写法），下面统一还原成单反斜杠。
                string vdf = Path.Combine(steam, Path.Combine("steamapps", "libraryfolders.vdf"));
                try
                {
                    if (File.Exists(vdf))
                    {
                        string text = File.ReadAllText(vdf);
                        foreach (Match m in Regex.Matches(text, "\"([A-Za-z]:[^\"]*)\""))
                        {
                            string lib = m.Groups[1].Value.Replace("\\\\", "\\").TrimEnd('\\');
                            AddDistinct(roots, lib);
                        }
                    }
                }
                catch
                {
                    // vdf 读不了不算错（游戏说不定就在主库里），下面照样按已有清单找
                }
            }

            for (int i = 0; i < roots.Count; i++)
            {
                if (Directory.Exists(roots[i])) found.Add(roots[i]);
            }
            return found;
        }

        private static void AddDistinct(List<string> list, string v)
        {
            if (string.IsNullOrEmpty(v)) return;
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i], v, StringComparison.OrdinalIgnoreCase)) return;
            }
            list.Add(v);
        }

        private static string ReadRegistryString(RegistryKey hive, string subKey, string name)
        {
            try
            {
                using (RegistryKey k = hive.OpenSubKey(subKey))
                {
                    if (k == null) return null;
                    object v = k.GetValue(name);
                    return v as string;
                }
            }
            catch
            {
                return null;
            }
        }

        // ── 删文件/目录 ─────────────────────────────────────────────────────────

        private static bool TryDeleteFile(string p)
        {
            try
            {
                File.Delete(p);
            }
            catch
            {
                // 占用/只读：下面靠"还在不在"判定，不在这里报错
            }
            return !File.Exists(p);
        }

        private static bool TryDeleteDir(string p)
        {
            try
            {
                Directory.Delete(p, true);
            }
            catch
            {
            }
            return !Directory.Exists(p);
        }

        private static void TryDeleteEmptyDir(string p)
        {
            try
            {
                if (Directory.Exists(p) && Directory.GetFileSystemEntries(p).Length == 0) Directory.Delete(p, false);
            }
            catch
            {
            }
        }

        /// <summary>是不是本 mod 发出去的那份文档：看文件里有没有 "WkAccess" 这个记号
        /// （同名文档理论上不可能出现在别的游戏目录里，但还是按内容认，宁可少删不可错删）。
        /// ★ 2026-10-05 修漏删：原来只读**开头 512 个字符**，而 更新日志.txt 里第一次出现
        /// "WkAccess" 是在第 2458 个字符（"+ 随包附上**卸载工具**「卸载WkAccess-mod.exe」"那行），
        /// 于是这份文档**从来没被删掉过**——旧包里就是这样，卸载完游戏根目录会剩一个
        /// 更新日志.txt。现在改成读整份文件（上限 256KB），本 mod 的文档最大的也就 60KB 上下；
        /// 超过上限的直接判定"不是我们的"，宁可少删。</summary>
        private static bool LooksLikeOurs(string path)
        {
            try
            {
                FileInfo fi = new FileInfo(path);
                if (!fi.Exists || fi.Length > 256 * 1024) return false;
                // File.ReadAllText 内部就是 StreamReader(UTF8, detectEncodingFromByteOrderMarks: true)，
                // 与旧实现的解码口径一致（无 BOM 的 UTF-8 也照样读）。
                string text = File.ReadAllText(path, Encoding.UTF8);
                return text.IndexOf("WkAccess", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch
            {
                return false;
            }
        }

        // ── 自己 ─────────────────────────────────────────────────────────────────

        private static string CurrentExePath()
        {
            try
            {
                return Assembly.GetExecutingAssembly().Location;
            }
            catch
            {
                return null;
            }
        }

        private static string CurrentExeDir()
        {
            string p = CurrentExePath();
            return string.IsNullOrEmpty(p) ? null : Path.GetDirectoryName(p);
        }

        private static bool IsUnder(string file, string dir)
        {
            try
            {
                string a = Path.GetFullPath(file).TrimEnd('\\');
                string b = Path.GetFullPath(dir).TrimEnd('\\');
                return a.StartsWith(b + "\\", StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>延迟自删：起一个隐藏 cmd，等本进程退出后（ping 两下 ≈ 2 秒）再 del 自己。
        /// 失败也无所谓——大不了让玩家手动删掉这个 exe。</summary>
        private static void ScheduleSelfDelete(string exePath)
        {
            if (string.IsNullOrEmpty(exePath)) return;
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(
                    "cmd.exe",
                    "/c ping -n 3 127.0.0.1 >nul & del /f /q \"" + exePath + "\"");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                Process.Start(psi);
            }
            catch
            {
            }
        }
    }
}
