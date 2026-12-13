// WkAccess 模组安装器（程序集名 WkAccess-installer，发布名 模组安装器.exe）
//
// 干什么：玩家解压压缩包后**双击这一个 exe**，弹一个小窗问一句「你想如何操作模组？」，
// 下面三个按钮：安装/更新模组、卸载模组、关闭。它自己找游戏目录、自己搬文件，
// 不再要求玩家理解"把 b1 文件夹复制到游戏根目录"这句话（2026-12-13 用户需求：
// 「许多玩家都是小白，他们甚至连复制粘贴都不会弄」）。
//
// 三条硬规矩：
//   ① **不碰游戏本体**：只往 <游戏根>\b1\Binaries\Win64 下写随包的文件，删也只删这些；
//   ② **不毁玩家数据**：更新时只覆盖、不删除，WkConfig.json（设置）/ 日志 / 复查记录 / 坐标缓存全部留着；
//   ③ **装/卸只做一次明确的动作**：装错了、卸错了都能说清楚是哪一步、哪个文件。
//
// 找游戏目录（正版 Steam / 破解绿色版 / 装在中文路径 / 文件夹被改名 都按同一套办）：
//   判据只有一条 —— <根>\b1\Binaries\Win64\b1-Win64-Shipping.exe 存在（游戏本体那个 700MB 的 exe），
//   **不看文件夹叫什么名字**。查找顺序（找到就停，多个候选让玩家选）：
//     ① 本 exe 自己所在目录往上 4 层（说明书写"解压到哪都行"，但解压进游戏根的玩家这条就命中）；
//     ② Steam 注册表 SteamPath → libraryfolders.vdf 里所有库 → appmanifest_2358720.acf 的 installdir；
//     ③ 几个常见默认位置（各盘 SteamLibrary / Steam / 以及 BlackMythWukong 等目录名）；
//     ④ 限时 6 秒的浅扫（每个硬盘只往下看两层），兜破解版绿色安装、路径偏门的那种；
//     ⑤ 还找不到 → 弹文件夹选择框，说清"选到能看到 b1 文件夹的那一层"，选完当场校验，不对就重说。
//
// 管理员权限：本 exe 的清单是 asInvoker（双击不弹 UAC），**真到要写游戏目录那一刻**才判断——
//   当前不是管理员就 runas 重新拉起自己（带 --action=... --game=...），父进程退场、子进程干活。
//   这样玩家点"关闭"时不会白挨一次 UAC。
//
// 命令行（给自测/远程排查用，普通玩家用不到）：
//   --action=install|uninstall --game=<游戏根> [--quiet]
//       直接执行一个动作。--quiet 全程不弹窗，只靠退出码汇报。
//       这是提权子进程走的那条路，也是自测走的那条路（--quiet 时完全无 UI）。
//   --probe[=<输出文件>]
//       只找游戏目录、什么都不动：找到就往那个文件里逐行写路径（不指定文件名就只靠退出码）。
//
// 退出码：0 成功 / 1 有失败（含部分文件没删掉）/ 2 没找到游戏目录或参数不对 /
//         3 游戏正在运行 / 4 安装包里缺 b1 或缺游戏本体标记
//
// 注意：本文件是**无 BOM 的 UTF-8**，里面有中文字面量，用 csc 编译必须带 /codepage:65001，
//       否则窗口里全是乱码。csc（.NET Framework 自带那个）只支持 C# 5：
//       不许用字符串插值、?.、nameof、表达式体成员、out var 等新语法。见同目录 build-installer.ps1。

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using Microsoft.Win32;

namespace WkAccessInstaller
{
    // ────────────────────────────────────────────────────────────────────────────
    //  入口
    // ────────────────────────────────────────────────────────────────────────────

    internal static class Program
    {
        internal const string AppTitle = "黑神话悟空 无障碍模组";

        [STAThread]
        private static int Main(string[] args)
        {
            string action = null;
            string game = null;
            string probe = null;
            bool quiet = false;

            for (int i = 0; i < args.Length; i++)
            {
                string a = args[i] == null ? "" : args[i].Trim();
                if (a.StartsWith("--action=", StringComparison.OrdinalIgnoreCase))
                {
                    action = a.Substring(9).Trim().ToLowerInvariant();
                }
                else if (a.StartsWith("--game=", StringComparison.OrdinalIgnoreCase))
                {
                    game = a.Substring(7).Trim().Trim('"');
                }
                else if (a.StartsWith("--probe", StringComparison.OrdinalIgnoreCase))
                {
                    int eq = a.IndexOf('=');
                    probe = eq < 0 ? "" : a.Substring(eq + 1).Trim().Trim('"');
                }
                else if (a.Equals("--quiet", StringComparison.OrdinalIgnoreCase))
                {
                    quiet = true;
                }
            }

            // ── 只查不干（远程排查用）──
            if (probe != null)
            {
                List<string> found = GameLocator.FindAll();
                if (probe.Length > 0)
                {
                    try { File.WriteAllLines(probe, found.ToArray(), new UTF8Encoding(false)); }
                    catch { }
                }
                return found.Count > 0 ? 0 : 2;
            }

            // ── 直接执行一个动作：提权子进程走这条，自测也走这条 ──
            if (action != null)
            {
                if (action != "install" && action != "uninstall") return 2;
                if (string.IsNullOrEmpty(game) || !GameLocator.IsGameRoot(game)) return 4;

                if (quiet)
                {
                    OpResult qr = Runner.Run(action, game, null);
                    return qr.Ok ? 0 : 1;
                }

                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);

                ProgressForm pf = new ProgressForm(action, game);
                Application.Run(pf);
                OpResult r = pf.Result;
                if (r == null)
                {
                    MessageBox.Show("操作没有完成（没有拿到结果），请重试。", AppTitle,
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return 1;
                }
                MessageBox.Show(r.Message, r.Ok ? "完成" : "没成功", MessageBoxButtons.OK,
                    r.Ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
                return r.Ok ? 0 : 1;
            }

            // ── 正常双击：问一句，三个按钮 ──
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm());
            return 0;
        }

        /// <summary>本 exe 所在目录；取不到返回当前目录。</summary>
        internal static string ExeDir()
        {
            try
            {
                return Path.GetDirectoryName(Application.ExecutablePath);
            }
            catch
            {
                return Directory.GetCurrentDirectory();
            }
        }

        /// <summary>本进程是不是管理员（决定要不要 runas 重新拉起自己）。</summary>
        internal static bool IsAdmin()
        {
            try
            {
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                {
                    WindowsPrincipal p = new WindowsPrincipal(id);
                    return p.IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch
            {
                return false;
            }
        }
    }

    // ────────────────────────────────────────────────────────────────────────────
    //  找游戏目录
    // ────────────────────────────────────────────────────────────────────────────

    internal static class GameLocator
    {
        /// <summary>游戏本体标记：这一个文件在，才认这是游戏根。跟目录名、跟是不是 Steam 装的全无关。</summary>
        internal const string MarkerRel = @"b1\Binaries\Win64\b1-Win64-Shipping.exe";

        /// <summary>黑神话的 Steam AppID（appmanifest_2358720.acf 里记着 installdir）。</summary>
        private const string SteamAppId = "2358720";

        /// <summary>常见默认位置（自动查找的兜底；找不到就手动选）。</summary>
        private static readonly string[] CommonRoots = new string[]
        {
            @"C:\Program Files (x86)\Steam\steamapps\common\BlackMythWukong",
            @"C:\Program Files\Steam\steamapps\common\BlackMythWukong",
            @"D:\Steam\steamapps\common\BlackMythWukong",
            @"E:\Steam\steamapps\common\BlackMythWukong",
            @"F:\Steam\steamapps\common\BlackMythWukong",
            @"D:\SteamLibrary\steamapps\common\BlackMythWukong",
            @"E:\SteamLibrary\steamapps\common\BlackMythWukong",
            @"F:\SteamLibrary\steamapps\common\BlackMythWukong",
            @"D:\Games\BlackMythWukong",
            @"E:\Games\BlackMythWukong",
            @"D:\黑神话悟空",
            @"E:\黑神话悟空"
        };

        /// <summary>浅扫时跳过的目录名（系统目录，里面有游戏的概率为零，还费时间）。</summary>
        private static readonly string[] SkipDirs = new string[]
        {
            "windows", "$recycle.bin", "system volume information", "recovery",
            "perflogs", "config.msi", "programdata", "appdata", "node_modules",
            "onedrivetemp", "windowsapps"
        };

        internal static bool IsGameRoot(string dir)
        {
            if (string.IsNullOrEmpty(dir)) return false;
            try
            {
                if (!Directory.Exists(dir)) return false;
                return File.Exists(Path.Combine(dir, MarkerRel));
            }
            catch
            {
                return false;
            }
        }

        /// <summary>按优先级找所有候选（去重、已校验）。第 ①②③ 步很快；④ 是限时浅扫。</summary>
        internal static List<string> FindAll()
        {
            List<string> found = FindQuick();
            ScanDrives(found);
            return found;
        }

        /// <summary>只要"快"的那三步：自己身边 → Steam 注册表 → 常见位置。
        /// 不扫盘（扫盘最多 6 秒），给窗口一打开就想显示"找到了没"的场合用。</summary>
        internal static List<string> FindQuick()
        {
            List<string> found = new List<string>();

            // ① 自己身边往上 4 层（玩家把压缩包解压进游戏根就是这条）
            string self = Program.ExeDir();
            for (int i = 0; i < 4 && !string.IsNullOrEmpty(self); i++)
            {
                AddIfGame(found, self);
                DirectoryInfo up = Directory.GetParent(self);
                self = up == null ? null : up.FullName;
            }

            // ② Steam：注册表里的安装位置 → 所有库 → 每个库的 appmanifest
            foreach (string lib in SteamLibraries())
            {
                foreach (string cand in LibraryCandidates(lib)) AddIfGame(found, cand);
            }

            // ③ 常见位置
            for (int i = 0; i < CommonRoots.Length; i++) AddIfGame(found, CommonRoots[i]);
            return found;
        }

        /// <summary>只要一个（含扫盘）：取第一个候选。</summary>
        internal static string FindFirst()
        {
            List<string> all = FindAll();
            return all.Count > 0 ? all[0] : null;
        }

        private static void AddIfGame(List<string> found, string dir)
        {
            if (!IsGameRoot(dir)) return;
            string full;
            try { full = Path.GetFullPath(dir).TrimEnd('\\'); }
            catch { return; }
            for (int i = 0; i < found.Count; i++)
            {
                if (string.Equals(found[i], full, StringComparison.OrdinalIgnoreCase)) return;
            }
            found.Add(full);
        }

        /// <summary>一个 Steam 库根下所有可能的游戏目录：优先读 appmanifest 里的 installdir，
        /// 读不到再退回默认目录名。</summary>
        private static List<string> LibraryCandidates(string lib)
        {
            List<string> list = new List<string>();
            try
            {
                string acf = Path.Combine(lib, @"steamapps\appmanifest_" + SteamAppId + ".acf");
                if (File.Exists(acf))
                {
                    string text = File.ReadAllText(acf, Encoding.UTF8);
                    Match m = Regex.Match(text, "\"installdir\"\\s+\"([^\"]+)\"");
                    if (m.Success)
                    {
                        string dir = m.Groups[1].Value.Trim();
                        if (dir.Length > 0)
                            list.Add(Path.Combine(lib, @"steamapps\common\" + dir));
                    }
                }
            }
            catch { }
            list.Add(Path.Combine(lib, @"steamapps\common\BlackMythWukong"));
            return list;
        }

        /// <summary>Steam 库根清单：注册表 SteamPath（另加 InstallPath 兜底）+ libraryfolders.vdf 里所有库。</summary>
        private static List<string> SteamLibraries()
        {
            List<string> roots = new List<string>();
            List<string> found = new List<string>();

            string steam = ReadRegistryString(Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath");
            if (string.IsNullOrEmpty(steam))
                steam = ReadRegistryString(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath");
            if (string.IsNullOrEmpty(steam))
                steam = ReadRegistryString(Registry.LocalMachine, @"SOFTWARE\Valve\Steam", "InstallPath");

            if (!string.IsNullOrEmpty(steam))
            {
                steam = steam.Replace('/', '\\').TrimEnd('\\');
                AddDistinct(roots, steam);

                // libraryfolders.vdf：v2 格式每条库有 "path" "X:\...\SteamLibrary"，
                // 老格式直接是 "1" "D:\SteamLibrary"。两种都靠"带盘符的引号字符串"一把捞。
                string vdf = Path.Combine(steam, @"steamapps\libraryfolders.vdf");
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
                catch { }
            }

            for (int i = 0; i < roots.Count; i++)
            {
                try { if (Directory.Exists(roots[i])) found.Add(roots[i]); }
                catch { }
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

        /// <summary>限时浅扫（每个盘只看两层）。破解版绿色安装常常就在第一层或第二层，
        /// 再深就交给"手动选"——全盘递归能把一块机械盘扫上几分钟，不值得。</summary>
        private static void ScanDrives(List<string> found)
        {
            Stopwatch sw = Stopwatch.StartNew();
            DriveInfo[] drives;
            try { drives = DriveInfo.GetDrives(); }
            catch { return; }

            for (int d = 0; d < drives.Length; d++)
            {
                if (sw.ElapsedMilliseconds > 6000) return;
                string root;
                try
                {
                    DriveInfo di = drives[d];
                    if (!di.IsReady) continue;
                    if (di.DriveType != DriveType.Fixed && di.DriveType != DriveType.Removable) continue;
                    root = di.RootDirectory.FullName;
                }
                catch { continue; }

                AddIfGame(found, root);
                AddIfGame(found, Path.Combine(root, "BlackMythWukong"));

                string[] lv1;
                try { lv1 = Directory.GetDirectories(root); }
                catch { continue; }

                for (int i = 0; i < lv1.Length; i++)
                {
                    if (sw.ElapsedMilliseconds > 6000) return;
                    string a = lv1[i];
                    string an = Path.GetFileName(a);
                    if (SkipName(an)) continue;
                    AddIfGame(found, a);
                    AddIfGame(found, Path.Combine(a, @"steamapps\common\BlackMythWukong"));

                    string[] lv2;
                    try { lv2 = Directory.GetDirectories(a); }
                    catch { continue; }

                    for (int j = 0; j < lv2.Length; j++)
                    {
                        if (sw.ElapsedMilliseconds > 6000) return;
                        string b = lv2[j];
                        if (SkipName(Path.GetFileName(b))) continue;
                        AddIfGame(found, b);
                        AddIfGame(found, Path.Combine(b, @"steamapps\common\BlackMythWukong"));
                    }
                }
            }
        }

        private static bool SkipName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            for (int i = 0; i < SkipDirs.Length; i++)
            {
                if (string.Equals(name, SkipDirs[i], StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }
    }

    // ────────────────────────────────────────────────────────────────────────────
    //  干活：装 / 卸
    // ────────────────────────────────────────────────────────────────────────────

    internal sealed class OpResult
    {
        public bool Ok;
        public string Message;
        public OpResult(bool ok, string message) { Ok = ok; Message = message; }
    }

    internal static class Runner
    {
        /// <summary>bin64 根下随包发出去的东西（卸载名单）。
        /// ⚠ 这份名单**只能加不能减**：玩家从更早的版本升上来时，旧包可能装过别的名字
        /// （老包里保益叫 BoyCtrl-x64.dll、SuperNova 叫 dolapi64.dll），卸载得照样清掉。
        /// 与 tools\uninstaller\Program.cs 的 RootDlls 同源。</summary>
        private static readonly string[] RootDlls = new string[]
        {
            "version.dll",
            "Tolk.dll",
            "TolkGml.dll",
            "nvdaControllerClient64.dll",
            "SAAPI64.dll",
            "ZDSRAPI_x64.dll",
            "ZDSRAPI.ini",
            "BoyCtrl-x64.dll",
            "byctrl-x64.dll",
            "byctrl.conf",
            "ZDCloudAPI.dll",
            "TTSHelper.dll",
            "TTSHelperIFly.dll",
            "dolapi32.dll",
            "ibmeci.dll",
            "PCTKUSR.dll"
        };

        /// <summary>加载器框架的固定文件（只在没有别人的 mod 时才连框架一起删）。</summary>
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

        /// <summary>包根的说明文档（删之前要用 LooksLikeOurs 确认是本 mod 的那份）。</summary>
        private static readonly string[] RootDocs = new string[]
        {
            "安装说明.txt",
            "更新日志.txt",
            "操作键位说明.txt",
            "文件校验.txt"
        };

        /// <summary>装完必须能在游戏目录里看到的证据（缺一个都算没装好）。</summary>
        private static readonly string[] VerifyRel = new string[]
        {
            @"b1\Binaries\Win64\version.dll",
            @"b1\Binaries\Win64\Tolk.dll",
            @"b1\Binaries\Win64\CSharpLoader\Mods\WkAccess\WkAccess.dll",
            @"b1\Binaries\Win64\CSharpLoader\Mods\WkAccess\bundled-paths.json"
        };

        internal static bool GameRunning()
        {
            try
            {
                if (Process.GetProcessesByName("b1-Win64-Shipping").Length > 0) return true;
                if (Process.GetProcessesByName("b1").Length > 0) return true;
            }
            catch { }
            return false;
        }

        /// <summary>执行一个动作。<paramref name="progress"/> 为空 = 不要进度（--quiet 那条路）。</summary>
        internal static OpResult Run(string action, string game, Action<int, int, string> progress)
        {
            if (action == "install") return Install(game, progress);
            if (action == "uninstall") return Uninstall(game, progress);
            return new OpResult(false, "不认识的操作：" + action);
        }

        // ── 安装 / 更新 ──────────────────────────────────────────────────────

        private static OpResult Install(string game, Action<int, int, string> progress)
        {
            string src = Path.Combine(Program.ExeDir(), "b1");
            if (!Directory.Exists(src))
            {
                return new OpResult(false,
                    "安装包里找不到 b1 文件夹。\n\n" +
                    "请先把压缩包**完整解压**出来（右键 → 全部解压缩），再双击" +
                    "解压出来的这个 exe。\n" +
                    "不要直接在压缩包窗口里双击运行。\n\n" +
                    "找的是：" + src);
            }

            string dstRoot = Path.Combine(game, "b1");
            string[] files;
            string[] dirs;
            try
            {
                files = Directory.GetFiles(src, "*", SearchOption.AllDirectories);
                dirs = Directory.GetDirectories(src, "*", SearchOption.AllDirectories);
            }
            catch (Exception ex)
            {
                return new OpResult(false, "读安装包文件失败：" + ex.Message);
            }

            int total = files.Length + dirs.Length;
            if (total == 0)
            {
                return new OpResult(false, "安装包里的 b1 文件夹是空的：" + src);
            }

            int done = 0;
            List<string> failed = new List<string>();

            for (int i = 0; i < dirs.Length; i++)
            {
                string rel = dirs[i].Substring(src.Length).TrimStart('\\');
                string dst = Path.Combine(dstRoot, rel);
                try { Directory.CreateDirectory(dst); }
                catch (Exception ex) { failed.Add(dst + "（" + ex.Message + "）"); }
                done++;
                if (progress != null) progress(done, total, rel);
            }

            for (int i = 0; i < files.Length; i++)
            {
                string rel = files[i].Substring(src.Length).TrimStart('\\');
                string dst = Path.Combine(dstRoot, rel);
                done++;
                if (progress != null) progress(done, total, rel);

                if (SamePath(files[i], dst)) continue;   // 玩家把包解压在游戏根：源和目标同一个文件

                try
                {
                    string parent = Path.GetDirectoryName(dst);
                    if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
                    File.Copy(files[i], dst, true);
                }
                catch (Exception ex)
                {
                    failed.Add(rel + "（" + ex.Message + "）");
                }
            }

            // 装完自己验一遍：缺证据就是没装好，别报"成功"
            List<string> missing = new List<string>();
            for (int i = 0; i < VerifyRel.Length; i++)
            {
                if (!File.Exists(Path.Combine(game, VerifyRel[i]))) missing.Add(VerifyRel[i]);
            }

            StringBuilder sb = new StringBuilder();
            if (failed.Count == 0 && missing.Count == 0)
            {
                sb.AppendLine("安装完成，共 " + files.Length + " 个文件。");
                sb.AppendLine();
                sb.AppendLine("游戏目录：" + game);
                sb.AppendLine();
                sb.AppendLine("启动游戏就能用。如果游戏本来开着，请先完全退出再重新启动。");
                return new OpResult(true, sb.ToString());
            }

            sb.AppendLine("安装没有完全成功。");
            sb.AppendLine();
            if (failed.Count > 0)
            {
                sb.AppendLine("有 " + failed.Count + " 个文件没能写进去：");
                for (int i = 0; i < failed.Count && i < 8; i++) sb.AppendLine("  " + failed[i]);
                if (failed.Count > 8) sb.AppendLine("  ……（共 " + failed.Count + " 项）");
                sb.AppendLine();
                sb.AppendLine("常见原因：游戏还开着（文件被占用）、或者没有管理员权限。");
            }
            if (missing.Count > 0)
            {
                sb.AppendLine("装完自检时这些文件不在：");
                for (int i = 0; i < missing.Count; i++) sb.AppendLine("  " + missing[i]);
            }
            return new OpResult(false, sb.ToString());
        }

        // ── 卸载 ─────────────────────────────────────────────────────────────

        private static OpResult Uninstall(string game, Action<int, int, string> progress)
        {
            string bin64 = Path.Combine(game, @"b1\Binaries\Win64");
            string loader = Path.Combine(bin64, "CSharpLoader");
            string mods = Path.Combine(loader, "Mods");
            string ourMod = Path.Combine(mods, "WkAccess");

            List<string> failed = new List<string>();
            List<string> notes = new List<string>();
            int total = RootDlls.Length + 1 + 1 + RootDocs.Length + 1;
            int done = 0;

            for (int i = 0; i < RootDlls.Length; i++)
            {
                string p = Path.Combine(bin64, RootDlls[i]);
                if (progress != null) progress(++done, total, RootDlls[i]);
                if (File.Exists(p) && !TryDeleteFile(p)) failed.Add(p);
            }

            if (progress != null) progress(++done, total, "Mods\\WkAccess");
            if (Directory.Exists(ourMod) && !TryDeleteDir(ourMod)) failed.Add(ourMod);

            // 加载器：Mods\ 下还有别人的 mod → 只删我们自己的，框架和别人的东西一律保留
            bool otherMods = false;
            try
            {
                if (Directory.Exists(mods)) otherMods = Directory.GetFileSystemEntries(mods).Length > 0;
            }
            catch { }

            if (progress != null) progress(++done, total, "CSharpLoader");
            if (Directory.Exists(loader))
            {
                if (otherMods)
                {
                    notes.Add("加载器里还有别的 mod，已保留 CSharpLoader 和那些 mod（只删了 WkAccess）。");
                }
                else if (!TryDeleteDir(loader))
                {
                    foreach (string name in LoaderFiles)
                    {
                        string p = Path.Combine(loader, name);
                        if (File.Exists(p) && !TryDeleteFile(p)) failed.Add(p);
                    }
                    TryDeleteEmptyDir(mods);
                    TryDeleteEmptyDir(loader);
                }
            }

            for (int i = 0; i < RootDocs.Length; i++)
            {
                if (progress != null) progress(++done, total, RootDocs[i]);
                string p = Path.Combine(game, RootDocs[i]);
                if (File.Exists(p) && LooksLikeOurs(p) && !TryDeleteFile(p)) failed.Add(p);
            }

            string licenses = Path.Combine(game, "licenses");
            if (progress != null) progress(++done, total, "licenses");
            if (File.Exists(Path.Combine(licenses, "来源说明.txt")) && !TryDeleteDir(licenses)) failed.Add(licenses);

            // 复查：目标一个一个再看一眼（删不掉的、删了又冒出来的都算残留）
            for (int i = 0; i < RootDlls.Length; i++)
            {
                string p = Path.Combine(bin64, RootDlls[i]);
                if (File.Exists(p) && !failed.Contains(p)) failed.Add(p);
            }
            if (Directory.Exists(ourMod) && !failed.Contains(ourMod)) failed.Add(ourMod);
            if (!otherMods && Directory.Exists(loader) && !failed.Contains(loader)) failed.Add(loader);

            // 游戏本体必须还在（卸载不许碰它）——不在了就直接喊停
            string body = Path.Combine(game, GameLocator.MarkerRel);
            if (!File.Exists(body))
            {
                failed.Add("游戏本体不见了：" + body);
            }

            StringBuilder sb = new StringBuilder();
            if (failed.Count == 0)
            {
                sb.AppendLine("卸载完成，模组已清除，游戏本体没动。");
                if (notes.Count > 0)
                {
                    sb.AppendLine();
                    for (int i = 0; i < notes.Count; i++) sb.AppendLine(notes[i]);
                }
                sb.AppendLine();
                sb.AppendLine("如果这个安装包当初是解压在游戏目录里的，剩下那几个 exe 和说明文档" +
                              "（打赏、安装器、几份 txt）可以直接删掉，不影响游戏。");
                return new OpResult(true, sb.ToString());
            }

            sb.AppendLine("卸载没有完全做完。");
            sb.AppendLine();
            sb.AppendLine("没处理干净的有 " + failed.Count + " 项：");
            for (int i = 0; i < failed.Count && i < 10; i++) sb.AppendLine("  " + failed[i]);
            if (failed.Count > 10) sb.AppendLine("  ……（共 " + failed.Count + " 项）");
            sb.AppendLine();
            sb.AppendLine("最常见的原因是游戏还在运行（文件被占用），请完全退出游戏后重试。");
            return new OpResult(false, sb.ToString());
        }

        // ── 小工具 ───────────────────────────────────────────────────────────

        private static bool SamePath(string a, string b)
        {
            try
            {
                return string.Equals(Path.GetFullPath(a).TrimEnd('\\'),
                                     Path.GetFullPath(b).TrimEnd('\\'),
                                     StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        private static bool TryDeleteFile(string p)
        {
            try { File.Delete(p); }
            catch { }
            return !File.Exists(p);
        }

        private static bool TryDeleteDir(string p)
        {
            try { Directory.Delete(p, true); }
            catch { }
            return !Directory.Exists(p);
        }

        private static void TryDeleteEmptyDir(string p)
        {
            try
            {
                if (Directory.Exists(p) && Directory.GetFileSystemEntries(p).Length == 0) Directory.Delete(p, false);
            }
            catch { }
        }

        /// <summary>是不是本 mod 发出去的那份文档：看整份文件里有没有 "WkAccess" 这个记号
        /// （同名文档理论上不会出现在别的游戏目录里，但还是按内容认，宁可少删不可错删）。</summary>
        private static bool LooksLikeOurs(string path)
        {
            try
            {
                FileInfo fi = new FileInfo(path);
                if (!fi.Exists || fi.Length > 256 * 1024) return false;
                string text = File.ReadAllText(path, Encoding.UTF8);
                return text.IndexOf("WkAccess", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch
            {
                return false;
            }
        }
    }

    // ────────────────────────────────────────────────────────────────────────────
    //  进度窗（装/卸时显示"正在第几个"）
    // ────────────────────────────────────────────────────────────────────────────

    internal sealed class ProgressForm : Form
    {
        private readonly string _action;
        private readonly string _game;
        private Label _label;
        private ProgressBar _bar;
        private BackgroundWorker _worker;

        internal OpResult Result;

        internal ProgressForm(string action, string game)
        {
            _action = action;
            _game = game;

            Text = action == "install" ? "正在安装模组" : "正在卸载模组";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterScreen;
            ControlBox = false;
            ClientSize = new Size(540, 130);
            AccessibleName = Text;

            _label = new Label();
            _label.Text = "准备中……";
            _label.Location = new Point(20, 20);
            _label.Size = new Size(500, 44);
            _label.AccessibleName = "进度";
            Controls.Add(_label);

            _bar = new ProgressBar();
            _bar.Location = new Point(20, 76);
            _bar.Size = new Size(500, 22);
            _bar.Minimum = 0;
            _bar.Maximum = 100;
            _bar.Value = 0;
            _bar.AccessibleName = "进度";
            Controls.Add(_bar);

            _worker = new BackgroundWorker();
            _worker.WorkerReportsProgress = true;
            _worker.DoWork += OnDoWork;
            _worker.ProgressChanged += OnProgress;
            _worker.RunWorkerCompleted += OnDone;
            Shown += OnShown;
        }

        private void OnShown(object sender, EventArgs e)
        {
            _worker.RunWorkerAsync();
        }

        private void OnDoWork(object sender, DoWorkEventArgs e)
        {
            Action<int, int, string> cb = delegate(int done, int total, string name)
            {
                _worker.ReportProgress(0, new Step(done, total, name));
            };
            e.Result = Runner.Run(_action, _game, cb);
        }

        private void OnProgress(object sender, ProgressChangedEventArgs e)
        {
            Step s = e.UserState as Step;
            if (s == null) return;
            if (s.Total > 0)
            {
                int pct = (int)(100L * s.Done / s.Total);
                if (pct < 0) pct = 0;
                if (pct > 100) pct = 100;
                _bar.Value = pct;
            }
            _label.Text = (_action == "install" ? "正在复制第 " : "正在清理第 ") +
                          s.Done + " / " + s.Total + " 个：" + s.Name;
        }

        private void OnDone(object sender, RunWorkerCompletedEventArgs e)
        {
            OpResult r = e.Error != null ? null : e.Result as OpResult;
            if (r == null)
            {
                string why = e.Error != null ? e.Error.Message : "没有拿到结果";
                r = new OpResult(false, "操作没做完：" + why);
            }
            Result = r;
            Close();
        }

        private sealed class Step
        {
            internal readonly int Done;
            internal readonly int Total;
            internal readonly string Name;
            internal Step(int done, int total, string name) { Done = done; Total = total; Name = name; }
        }
    }

    // ────────────────────────────────────────────────────────────────────────────
    //  主窗：一句话 + 三个按钮
    // ────────────────────────────────────────────────────────────────────────────

    internal sealed class MainForm : Form
    {
        private Button _btnInstall;
        private Button _btnUninstall;
        private Button _btnClose;
        private Label _gameLabel;
        private string _game;

        internal MainForm()
        {
            Text = Program.AppTitle;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(600, 290);
            AccessibleName = Program.AppTitle;
            AccessibleDescription = "选择要如何操作模组";

            Font baseFont = SystemFonts.MessageBoxFont;

            Label ask = new Label();
            ask.Text = "你想如何操作模组？";
            ask.Font = new Font(baseFont.FontFamily, 13f, FontStyle.Bold);
            ask.Location = new Point(24, 22);
            ask.Size = new Size(550, 32);
            ask.AccessibleName = "你想如何操作模组？";
            Controls.Add(ask);

            _gameLabel = new Label();
            _gameLabel.Text = "正在查找游戏目录……";
            _gameLabel.Location = new Point(24, 66);
            _gameLabel.Size = new Size(550, 56);
            _gameLabel.AutoEllipsis = true;
            _gameLabel.AccessibleName = "游戏目录";
            Controls.Add(_gameLabel);

            _btnInstall = new Button();
            _btnInstall.Text = "安装/更新模组";
            _btnInstall.Location = new Point(24, 138);
            _btnInstall.Size = new Size(170, 44);
            _btnInstall.AccessibleName = "安装/更新模组";
            _btnInstall.AccessibleDescription = "把模组装进游戏目录；装过旧版就直接覆盖更新，你的设置和日志都留着";
            _btnInstall.Click += OnInstallClick;
            Controls.Add(_btnInstall);

            _btnUninstall = new Button();
            _btnUninstall.Text = "卸载模组";
            _btnUninstall.Location = new Point(210, 138);
            _btnUninstall.Size = new Size(140, 44);
            _btnUninstall.AccessibleName = "卸载模组";
            _btnUninstall.AccessibleDescription = "把模组从游戏目录里清掉，不碰游戏本体";
            _btnUninstall.Click += OnUninstallClick;
            Controls.Add(_btnUninstall);

            _btnClose = new Button();
            _btnClose.Text = "关闭";
            _btnClose.Location = new Point(366, 138);
            _btnClose.Size = new Size(120, 44);
            _btnClose.AccessibleName = "关闭";
            _btnClose.AccessibleDescription = "什么都不做，直接退出";
            _btnClose.Click += delegate { Close(); };
            Controls.Add(_btnClose);

            Label hint = new Label();
            hint.Text = "提醒：安装或更新前，请先把游戏完全退出。\r\n" +
                        "Tab 键切换按钮，回车执行，Esc 关闭。";
            hint.Location = new Point(24, 200);
            hint.Size = new Size(550, 60);
            hint.AccessibleName = "操作提示";
            Controls.Add(hint);

            AcceptButton = _btnInstall;
            CancelButton = _btnClose;

            Shown += OnShown;
        }

        private void OnShown(object sender, EventArgs e)
        {
            // 窗口刚打开只做"快"的三步（自己身边 / Steam 注册表 / 常见位置），不扫盘
            // —— 扫盘最多 6 秒，留到玩家真按了按钮再干（EnsureGame 里）。
            List<string> quick = GameLocator.FindQuick();

            if (quick.Count == 1)
            {
                _game = quick[0];
                _gameLabel.Text = "游戏目录：" + _game;
            }
            else if (quick.Count > 1)
            {
                _game = ChooseGame(quick);
                _gameLabel.Text = _game == null ? "还没确定装到哪个游戏目录。" : "游戏目录：" + _game;
            }
            else
            {
                _gameLabel.Text = "还没找到游戏目录。点「安装/更新模组」，我会继续找；" +
                                  "找不到会让你手动选。";
            }
        }

        private void OnInstallClick(object sender, EventArgs e)
        {
            string game = EnsureGame();
            if (game == null) return;

            string q = "安装或更新到这个游戏目录吗？\r\n\r\n" + game +
                       "\r\n\r\n装过旧版就直接覆盖更新，你调的设置、日志、复查记录都会留着。";
            if (MessageBox.Show(q, "安装/更新模组", MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question) != DialogResult.Yes)
            {
                game = PickFolder(game);
                if (game == null) return;
            }

            if (!CheckNotRunning()) return;
            if (!EnsureAdmin("install", game)) return;

            using (ProgressForm pf = new ProgressForm("install", game))
            {
                pf.ShowDialog(this);
                ShowResult(pf.Result);
            }
            _game = game;
            _gameLabel.Text = "游戏目录：" + game;
        }

        private void OnUninstallClick(object sender, EventArgs e)
        {
            string game = EnsureGame();
            if (game == null) return;

            string q = "确定要把模组从下面这个游戏目录里卸载掉吗？\r\n\r\n" + game +
                       "\r\n\r\n只删模组的文件，游戏本体一个字节不动。";
            if (MessageBox.Show(q, "卸载模组", MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question) != DialogResult.Yes) return;

            if (!CheckNotRunning()) return;
            if (!EnsureAdmin("uninstall", game)) return;

            using (ProgressForm pf = new ProgressForm("uninstall", game))
            {
                pf.ShowDialog(this);
                ShowResult(pf.Result);
            }
        }

        /// <summary>要动手了：没找到就先找（含浅扫）、再让玩家选。</summary>
        private string EnsureGame()
        {
            if (_game != null && GameLocator.IsGameRoot(_game)) return _game;

            Cursor = Cursors.WaitCursor;
            _gameLabel.Text = "正在查找游戏目录，最多等几秒……";
            List<string> all;
            try { all = GameLocator.FindAll(); }
            finally { Cursor = Cursors.Default; }

            if (all.Count == 0)
            {
                _gameLabel.Text = "还没找到游戏目录。";
                return PickFolder(null);
            }
            if (all.Count > 1)
            {
                _game = ChooseGame(all);
                if (_game == null) return null;
            }
            else
            {
                _game = all[0];
            }
            _gameLabel.Text = "游戏目录：" + _game;
            return _game;
        }

        /// <summary>让玩家手动选一个游戏根。选完当场校验，不对就重说，不会乱装。</summary>
        private string PickFolder(string current)
        {
            string tip = "没有自动找到游戏目录。\r\n\r\n" +
                         "请选到游戏根目录——就是那个里面有 b1 文件夹、" +
                         "或者能直接看到 b1.exe 的文件夹。\r\n\r\n" +
                         "现在要选一个吗？";
            if (MessageBox.Show(tip, "选择游戏目录", MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question) != DialogResult.Yes) return null;

            while (true)
            {
                string picked = null;
                using (FolderBrowserDialog fbd = new FolderBrowserDialog())
                {
                    fbd.Description = "请选择游戏根目录（里面能看到 b1 文件夹）";
                    fbd.ShowNewFolderButton = false;
                    if (!string.IsNullOrEmpty(current)) fbd.SelectedPath = current;
                    if (fbd.ShowDialog(this) != DialogResult.OK) return null;
                    picked = fbd.SelectedPath;
                }
                if (GameLocator.IsGameRoot(picked))
                {
                    _game = Path.GetFullPath(picked);
                    _gameLabel.Text = "游戏目录：" + _game;
                    return _game;
                }
                MessageBox.Show("这个文件夹不像游戏目录。\r\n\r\n" +
                                "判断依据：里面应该有 b1\\Binaries\\Win64\\b1-Win64-Shipping.exe。\r\n" +
                                "再往上或往下找一层试试。",
                                "不是游戏目录", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                current = picked;
            }
        }

        /// <summary>多个候选时让玩家挑（上下键选、回车确定）。</summary>
        private string ChooseGame(List<string> all)
        {
            using (PickForm pf = new PickForm(all))
            {
                if (pf.ShowDialog(this) != DialogResult.OK) return null;
                return pf.Selected;
            }
        }

        private bool CheckNotRunning()
        {
            if (!Runner.GameRunning()) return true;
            MessageBox.Show("检测到游戏正在运行。\r\n\r\n请先完全退出游戏，再回来操作。",
                "游戏还开着", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        /// <summary>要写游戏目录了：不是管理员就用 runas 重新拉起自己，把活儿交给新进程。
        /// 返回 false = 本窗体该退场（提权已启动、或玩家取消了授权）。</summary>
        private bool EnsureAdmin(string action, string game)
        {
            if (Program.IsAdmin()) return true;

            ProcessStartInfo psi = new ProcessStartInfo(Application.ExecutablePath);
            psi.UseShellExecute = true;
            psi.Verb = "runas";
            psi.Arguments = "--action=" + action + " --game=\"" + game + "\"";
            try
            {
                Process.Start(psi);
            }
            catch (Exception)
            {
                MessageBox.Show("需要管理员权限才能往游戏目录里写文件，但刚才的授权被取消了。\r\n\r\n" +
                                "可以再点一次、在弹窗里选「是」；或者右键这个 exe → 以管理员身份运行。",
                                "需要管理员权限", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return false;
            }

            // 新进程已经把活儿接过去了，本窗体直接收工，不再弹结果（结果由新进程自己报）
            Close();
            return false;
        }

        private void ShowResult(OpResult r)
        {
            if (r == null)
            {
                MessageBox.Show("操作没有完成（没有拿到结果），请重试。", Program.AppTitle,
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            MessageBox.Show(r.Message, r.Ok ? "完成" : "没成功", MessageBoxButtons.OK,
                r.Ok ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        }
    }

    /// <summary>多个候选时的选择窗：一个列表框 + 确定/取消。列表项就是完整路径，
    /// 读屏会念当前项；上下键选、回车确定。</summary>
    internal sealed class PickForm : Form
    {
        private ListBox _list;
        internal string Selected;

        internal PickForm(List<string> items)
        {
            Text = "用哪个游戏目录？";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            ClientSize = new Size(620, 260);
            AccessibleName = "选择游戏目录";

            Label tip = new Label();
            tip.Text = "找到不止一个游戏目录，请选一个（上下键选择，回车确定）：";
            tip.Location = new Point(18, 16);
            tip.Size = new Size(580, 24);
            Controls.Add(tip);

            _list = new ListBox();
            _list.Location = new Point(18, 44);
            _list.Size = new Size(580, 140);
            _list.AccessibleName = "游戏目录列表";
            for (int i = 0; i < items.Count; i++) _list.Items.Add(items[i]);
            if (_list.Items.Count > 0) _list.SelectedIndex = 0;
            _list.DoubleClick += delegate { Accept(); };
            Controls.Add(_list);

            Button ok = new Button();
            ok.Text = "确定";
            ok.Location = new Point(360, 200);
            ok.Size = new Size(110, 38);
            ok.AccessibleName = "确定";
            ok.Click += delegate { Accept(); };
            Controls.Add(ok);

            Button cancel = new Button();
            cancel.Text = "取消";
            cancel.Location = new Point(486, 200);
            cancel.Size = new Size(110, 38);
            cancel.AccessibleName = "取消";
            cancel.DialogResult = DialogResult.Cancel;
            Controls.Add(cancel);

            AcceptButton = ok;
            CancelButton = cancel;
        }

        private void Accept()
        {
            if (_list.SelectedItem == null) return;
            Selected = _list.SelectedItem.ToString();
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
