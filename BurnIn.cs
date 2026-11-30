using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace BurnIn
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            string autoMode = null;
            string autoCpu = null;
            int autoSec = 0;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--auto" && i + 2 < args.Length)
                {
                    autoMode = args[i + 1];
                    int.TryParse(args[i + 2], out autoSec);
                    if (i + 3 < args.Length) autoCpu = args[i + 3];
                }
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            MainForm f = new MainForm();
            if (autoMode != null) f.AutoStart(autoMode, autoSec, autoCpu);
            Application.Run(f);
        }
    }

    // ------------------------------------------------------------------
    // PDH wrapper. Uses PdhAddEnglishCounterW so it works on Chinese
    // Windows, where PerformanceCounter category names are localized.
    // ------------------------------------------------------------------
    class PdhCounter : IDisposable
    {
        const uint FMT_DOUBLE = 0x00000200;
        const uint MORE_DATA = 0x800007D2;

        [StructLayout(LayoutKind.Sequential)]
        struct Val { public uint Status; public double V; }

        [StructLayout(LayoutKind.Sequential)]
        struct Item { public IntPtr Name; public Val V; }

        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        static extern uint PdhOpenQueryW(string src, IntPtr ud, out IntPtr q);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        static extern uint PdhAddEnglishCounterW(IntPtr q, string path, IntPtr ud, out IntPtr c);
        [DllImport("pdh.dll")]
        static extern uint PdhCollectQueryData(IntPtr q);
        [DllImport("pdh.dll")]
        static extern uint PdhCloseQuery(IntPtr q);
        [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
        static extern uint PdhGetFormattedCounterArrayW(IntPtr c, uint fmt, ref uint size, out uint count, IntPtr buf);

        IntPtr _q, _c;
        public bool Ok { get; private set; }
        public string Error { get; private set; }

        public PdhCounter(string path)
        {
            IntPtr q, c;
            if (PdhOpenQueryW(null, IntPtr.Zero, out q) != 0) { Error = "PdhOpenQuery 失败"; return; }
            uint r = PdhAddEnglishCounterW(q, path, IntPtr.Zero, out c);
            if (r != 0) { Error = "未找到计数器: " + path; PdhCloseQuery(q); return; }
            _q = q; _c = c; Ok = true;
            Collect();
        }

        public void Collect()
        {
            if (Ok) PdhCollectQueryData(_q);
        }

        public Dictionary<string, double> Read()
        {
            if (!Ok) return null;
            uint size = 0, count = 0;
            uint r = PdhGetFormattedCounterArrayW(_c, FMT_DOUBLE, ref size, out count, IntPtr.Zero);
            if (r != MORE_DATA || size == 0) return null;
            IntPtr buf = Marshal.AllocHGlobal((int)size);
            try
            {
                r = PdhGetFormattedCounterArrayW(_c, FMT_DOUBLE, ref size, out count, buf);
                if (r != 0) return null;
                Dictionary<string, double> d = new Dictionary<string, double>();
                int itemSize = Marshal.SizeOf(typeof(Item));
                long baseAddr = buf.ToInt64();
                for (int i = 0; i < (int)count; i++)
                {
                    IntPtr p = new IntPtr(baseAddr + (long)i * itemSize);
                    Item it = (Item)Marshal.PtrToStructure(p, typeof(Item));
                    string name = Marshal.PtrToStringUni(it.Name);
                    if (name == null) name = "";
                    d[name] = it.V.V;
                }
                return d;
            }
            finally { Marshal.FreeHGlobal(buf); }
        }

        public void Dispose()
        {
            if (_q != IntPtr.Zero) { PdhCloseQuery(_q); _q = IntPtr.Zero; }
        }
    }

    enum Mode { Cpu, Gpu, Both }

    class MainForm : Form
    {
        static readonly CultureInfo INV = CultureInfo.InvariantCulture;

        const int UI_W = 580;

        ComboBox modeBox;
        ComboBox cpuModeBox;
        NumericUpDown minBox;
        Button startBtn;
        Button cleanBtn;
        Button openBtn;
        // 读数用只读文本框而不是 Label：Label 是静态文字，读屏软件按 Tab 走不到，
        // 只读文本框既能用 Tab 走到、方向键逐行读，读屏软件也能把内容当文本念出来。
        TextBox txtGpu, txtCpu, txtTime;
        Label lcpu;
        Panel pnlRead;
        ProgressBar progress;
        StringBuilder logSb = new StringBuilder();

        Thread sampler;
        volatile bool running;
        volatile bool stopRequested;
        DateTime startTime;
        int totalSeconds;
        Mode mode;

        List<double> gpuPow = new List<double>();
        List<double> cpuPow = new List<double>();
        List<double> gpuTmp = new List<double>();
        List<double> cpuTmp = new List<double>();
        List<double> gpuClk = new List<double>();
        List<double> gpuHot = new List<double>();
        List<double> gpuVram = new List<double>();
        List<string[]> rows = new List<string[]>();
        List<double[]> furmarkRows = new List<double[]>();

        double gpuPeak, cpuPeak, gpuTmpPeak, cpuTmpPeak, gpuHotPeak, gpuVramPeak;
        string gpuSource = "未启动";
        string gpuLogPath = "";
        Dictionary<string, int> gpuCols;
        bool gpuFromLog = false;
        string stopReason = "";
        DateTime endTime;
        string resultText = "";

        string furmarkPath, primePath;
        Process gpuProc, cpuProc;
        PdhCounter pdhCpuPow, pdhCpuTmp;
        bool nvidiaOk = true;
        string resultsFile = "";
        string payloadDir = "";
        const string PAYLOAD_RES = "BurnIn.payload.zip";

        // 安全阀：开机 20 秒后才开始判定（开头是正常的 PL2 冲刺），且要连续 5 秒超限才停
        const double GPU_TEMP_LIMIT = 92.0;
        const double CPU_TEMP_LIMIT = 100.0;
        const int TEMP_GRACE_S = 20;
        const int TEMP_HOLD_S = 5;

        delegate bool EnumWindowsProc(IntPtr h, IntPtr p);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc cb, IntPtr p);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern bool PostMessageW(IntPtr h, uint msg, IntPtr w, IntPtr l);

        bool autoMode;
        string autoModeArg;
        string autoCpuArg;
        int autoSeconds;

        public MainForm()
        {
            Text = "烤机小工具 v1.11";
            ClientSize = new Size(UI_W, 240);
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            BackColor = Color.FromArgb(28, 30, 34);
            ForeColor = Color.Gainsboro;
            Font = new Font("Microsoft YaHei UI", 9f);

            Label lm = new Label();
            lm.Text = "测试模式"; lm.SetBounds(16, 18, 60, 20); lm.ForeColor = Color.Gainsboro;
            Controls.Add(lm);

            modeBox = new ComboBox();
            modeBox.DropDownStyle = ComboBoxStyle.DropDownList;
            modeBox.Items.AddRange(new object[] { "单烤 CPU", "单烤 GPU", "双烤 CPU+GPU" });
            modeBox.SelectedIndex = 1;
            modeBox.SetBounds(80, 14, 150, 24);
            modeBox.TabIndex = 0;
            modeBox.AccessibleName = "测试模式";
            Controls.Add(modeBox);

            Label ld = new Label();
            ld.Text = "烤机时长"; ld.SetBounds(246, 18, 64, 20); ld.ForeColor = Color.Gainsboro;
            Controls.Add(ld);

            minBox = new NumericUpDown();
            minBox.Minimum = 1; minBox.Maximum = 120; minBox.Value = 3;
            minBox.SetBounds(314, 14, 56, 24);
            minBox.TabIndex = 1;
            minBox.AccessibleName = "烤机时长（分钟）";
            Controls.Add(minBox);

            Label lu = new Label();
            lu.Text = "分钟";
            lu.SetBounds(374, 18, 36, 20);
            lu.ForeColor = Color.FromArgb(255, 210, 110);
            lu.Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold);
            Controls.Add(lu);

            startBtn = new Button();
            startBtn.Text = "开始烤机";
            startBtn.SetBounds(620, 12, 164, 34);
            startBtn.FlatStyle = FlatStyle.Flat;
            startBtn.FlatAppearance.BorderColor = Color.FromArgb(90, 160, 220);
            startBtn.BackColor = Color.FromArgb(45, 90, 130);
            startBtn.ForeColor = Color.White;
            startBtn.Click += new EventHandler(startBtn_Click);
            startBtn.TabIndex = 6;
            Controls.Add(startBtn);

            lcpu = new Label();
            lcpu.Text = "CPU 模式"; lcpu.SetBounds(16, 56, 64, 20); lcpu.ForeColor = Color.Gainsboro;
            Controls.Add(lcpu);

            cpuModeBox = new ComboBox();
            cpuModeBox.DropDownStyle = ComboBoxStyle.DropDownList;
            cpuModeBox.Items.AddRange(new object[] { "Small FFTs（最热）", "Blend（混合）" });
            cpuModeBox.SelectedIndex = 0;
            cpuModeBox.SetBounds(84, 52, 220, 24);
            cpuModeBox.TabIndex = 2;
            cpuModeBox.AccessibleName = "CPU 模式";
            Controls.Add(cpuModeBox);

            modeBox.SelectedIndexChanged += new EventHandler(modeBox_Changed);

            pnlRead = new Panel();
            pnlRead.BackColor = Color.FromArgb(36, 39, 45);
            pnlRead.TabIndex = 3;
            Controls.Add(pnlRead);

            txtGpu = Readout(Color.FromArgb(110, 215, 150), new Font("Consolas", 12f, FontStyle.Bold));
            txtGpu.AccessibleName = "显卡";
            txtGpu.Text = "GPU  --";
            txtGpu.TabIndex = 0;
            pnlRead.Controls.Add(txtGpu);

            txtCpu = Readout(Color.FromArgb(235, 185, 105), new Font("Consolas", 12f, FontStyle.Bold));
            txtCpu.AccessibleName = "处理器";
            txtCpu.Text = "CPU  --";
            txtCpu.TabIndex = 1;
            pnlRead.Controls.Add(txtCpu);

            txtTime = Readout(Color.FromArgb(150, 156, 166), new Font("Microsoft YaHei UI", 9f));
            txtTime.AccessibleName = "状态";
            txtTime.Text = "等待开始";
            txtTime.TabIndex = 2;
            pnlRead.Controls.Add(txtTime);

            progress = new ProgressBar();
            progress.Minimum = 0; progress.Maximum = 1000;
            progress.AccessibleName = "进度";
            Controls.Add(progress);

            cleanBtn = new Button();
            cleanBtn.Text = "清理烤机数据";
            cleanBtn.FlatStyle = FlatStyle.Flat;
            cleanBtn.FlatAppearance.BorderColor = Color.FromArgb(150, 90, 90);
            cleanBtn.BackColor = Color.FromArgb(50, 52, 56);
            cleanBtn.ForeColor = Color.FromArgb(225, 150, 150);
            cleanBtn.Click += new EventHandler(cleanBtn_Click);
            cleanBtn.TabIndex = 4;
            Controls.Add(cleanBtn);

            openBtn = new Button();
            openBtn.Text = "打开数据文件夹";
            openBtn.FlatStyle = FlatStyle.Flat;
            openBtn.FlatAppearance.BorderColor = Color.FromArgb(110, 110, 110);
            openBtn.BackColor = Color.FromArgb(50, 52, 56);
            openBtn.ForeColor = Color.Gainsboro;
            openBtn.Click += new EventHandler(openBtn_Click);
            openBtn.TabIndex = 5;
            Controls.Add(openBtn);

            Load += new EventHandler(MainForm_Load);
            FormClosing += new FormClosingEventHandler(MainForm_FormClosing);

            LayoutUi(modeBox.SelectedIndex != 1);
            ActiveControl = null;   // 启动时不要把下拉框点亮
        }

        // 只读多行文本框：外观和 Label 一样，但读屏软件能把它当文本逐行读
        static TextBox Readout(Color fore, Font f)
        {
            TextBox t = new TextBox();
            t.Multiline = true;
            t.ReadOnly = true;
            t.WordWrap = false;
            t.ScrollBars = ScrollBars.None;
            t.TabStop = true;
            t.BorderStyle = BorderStyle.None;
            t.BackColor = Color.FromArgb(36, 39, 45);
            t.ForeColor = fore;
            t.Font = f;
            return t;
        }

        // 按当前测试模式重排：烤 GPU 时整行 CPU 模式收起来，窗口跟着变矮
        void LayoutUi(bool showCpu)
        {
            lcpu.Visible = showCpu;
            cpuModeBox.Visible = showCpu;

            int top = showCpu ? 96 : 58;
            int w = UI_W - 28;

            pnlRead.SetBounds(14, top - 8, w, 96);
            txtGpu.SetBounds(13, 10, w - 26, 26);
            txtCpu.SetBounds(13, 38, w - 26, 26);
            txtTime.SetBounds(13, 66, w - 26, 24);

            progress.SetBounds(14, top + 94, w, 10);

            startBtn.SetBounds(14 + w - 168, top + 112, 168, 38);
            openBtn.SetBounds(14 + w - 168 - 8 - 136, top + 116, 136, 30);
            cleanBtn.SetBounds(14, top + 116, 136, 30);

            ClientSize = new Size(UI_W, top + 166);
        }

        // 烤机期间锁住所有输入，只留「停止」
        void SetUiBusy(bool busy)
        {
            modeBox.Enabled = !busy;
            minBox.Enabled = !busy;
            cpuModeBox.Enabled = !busy && modeBox.SelectedIndex != 1;
            cleanBtn.Enabled = !busy;
            openBtn.Enabled = !busy;
            startBtn.Text = busy ? "停止" : "开始烤机";
        }

        public void AutoStart(string m, int sec, string cpu)
        {
            autoMode = true;
            autoModeArg = m;
            autoSeconds = sec;
            autoCpuArg = cpu;
        }

        void MainForm_Load(object sender, EventArgs e)
        {
            Log("烤机小工具 v1.10（单文件版）");
            Log("---------------------------------------------");
            EnsurePayload();
            furmarkPath = FindTool("furmark.exe", "FurMark");
            primePath = FindTool("prime95.exe", "Prime95");
            Log("FurMark : " + (furmarkPath == null ? "未找到" : furmarkPath));
            Log("Prime95 : " + (primePath == null ? "未找到" : primePath));

            pdhCpuPow = new PdhCounter("\\Energy Meter(*)\\Power");
            pdhCpuTmp = new PdhCounter("\\Thermal Zone Information(*)\\Temperature");
            Log("CPU 功耗计数器 : " + (pdhCpuPow.Ok ? "可用" : pdhCpuPow.Error));
            if (pdhCpuPow.Ok) Log("  实例: " + InstanceList(pdhCpuPow));
            Log("CPU 温度计数器 : " + (pdhCpuTmp.Ok ? "可用" : pdhCpuTmp.Error));
            if (pdhCpuTmp.Ok) Log("  实例: " + InstanceList(pdhCpuTmp));

            nvidiaOk = ProbeNvidia();
            Log("GPU 读数 : 由 FurMark 提供（NVIDIA / AMD 通用）");
            if (nvidiaOk) Log("  nvidia-smi 也可用，仅在没启动 FurMark 时作为后备");
            else Log("  nvidia-smi 不可用（非 NVIDIA 显卡，不影响烤机）");
            Log("");
            Log("安全阀：开机 20 秒后才开始判定，GPU >= " + GPU_TEMP_LIMIT + " 度或 CPU >= "
                + CPU_TEMP_LIMIT + " 度并持续 5 秒才自动停止");
            Log("");

            startBtn.Select();   // 启动时焦点给主按钮，别让下拉框一直亮着

            if (autoMode)
            {
                int idx = 1;
                if (autoModeArg == "cpu") idx = 0;
                else if (autoModeArg == "both") idx = 2;
                modeBox.SelectedIndex = idx;
                if (autoCpuArg == "blend") cpuModeBox.SelectedIndex = 1;
                else if (autoCpuArg == "small") cpuModeBox.SelectedIndex = 0;
                minBox.Value = Math.Max(1, (decimal)Math.Ceiling(autoSeconds / 60.0));
                BeginInvoke((MethodInvoker)delegate { StartTest(autoSeconds); });
            }
        }

        void MainForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            stopRequested = true;
            KillEngines();
            CleanEngineResidue();
            DeletePayload();
        }

        void modeBox_Changed(object sender, EventArgs e)
        {
            bool cpuInvolved = modeBox.SelectedIndex != 1;
            cpuModeBox.Enabled = cpuInvolved;
            LayoutUi(cpuInvolved);
        }

        // ------------------------------------------------------------
        // 内置组件释放 / 查找 / 清理
        // ------------------------------------------------------------
        bool EnsurePayload()
        {
            payloadDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BurnIn", "bin");
            string pm = Path.Combine(Path.Combine(payloadDir, "Prime95"), "prime95.exe");
            string fk = Path.Combine(Path.Combine(payloadDir, "FurMark"), "furmark.exe");
            if (File.Exists(pm) && File.Exists(fk)) { Log("内置组件: 已就绪"); return true; }

            try
            {
                Log("首次运行：正在释放内置组件（约 60 MB，需要十几秒）...");
                Assembly asm = Assembly.GetExecutingAssembly();
                using (Stream s = asm.GetManifestResourceStream(PAYLOAD_RES))
                {
                    if (s == null) { Log("内置组件缺失（资源未嵌入），改为在当前目录查找"); return false; }
                    string tmp = Path.Combine(Path.GetTempPath(), "burnin_" + Guid.NewGuid().ToString("N") + ".zip");
                    using (FileStream fs = File.Create(tmp)) { s.CopyTo(fs); }
                    try
                    {
                        if (Directory.Exists(payloadDir)) Directory.Delete(payloadDir, true);
                        Directory.CreateDirectory(payloadDir);
                        ZipFile.ExtractToDirectory(tmp, payloadDir);
                    }
                    finally { try { File.Delete(tmp); } catch { } }
                }
                Log("组件已释放到: " + payloadDir);
                return File.Exists(pm) && File.Exists(fk);
            }
            catch (Exception ex)
            {
                Log("释放组件失败: " + ex.Message);
                return false;
            }
        }

        string FindTool(string exeName, string folderHint)
        {
            List<string> roots = new List<string>();
            if (payloadDir.Length > 0) roots.Add(payloadDir);
            string baseDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
            roots.Add(baseDir);
            try
            {
                DirectoryInfo parent = Directory.GetParent(baseDir);
                if (parent != null) roots.Add(parent.FullName);
                if (parent != null && parent.Parent != null) roots.Add(parent.Parent.FullName);
            }
            catch { }

            string[] subs = new string[] { "", folderHint, "p95", "Prime95", "furmark", "FurMark", "FurMark_win64" };
            foreach (string r in roots)
            {
                foreach (string s in subs)
                {
                    string p = s.Length == 0 ? Path.Combine(r, exeName) : Path.Combine(Path.Combine(r, s), exeName);
                    if (File.Exists(p)) return p;
                }
            }
            foreach (string r in roots)
            {
                try
                {
                    string[] found = Directory.GetFiles(r, exeName, SearchOption.AllDirectories);
                    if (found.Length > 0) return found[0];
                }
                catch { }
            }
            return null;
        }

        void CleanEngineResidue()
        {
            try
            {
                if (gpuLogPath.Length > 0 && File.Exists(gpuLogPath))
                { try { File.Delete(gpuLogPath); } catch { } }
                if (payloadDir.Length == 0 || !Directory.Exists(payloadDir)) return;
                int n = 0;
                string pd = Path.Combine(payloadDir, "Prime95");
                string fm = Path.Combine(payloadDir, "FurMark");
                string[] p95Junk = { "prime.txt", "local.txt", "results.txt", "results.txt.bak", "prime.log", "worktodo.txt" };
                foreach (string f in p95Junk)
                {
                    string p = Path.Combine(pd, f);
                    if (File.Exists(p)) { try { File.Delete(p); n++; } catch { } }
                }
                if (Directory.Exists(pd))
                {
                    foreach (string f in Directory.GetFiles(pd, "*.bak"))
                    { try { File.Delete(f); n++; } catch { } }
                    foreach (string d in Directory.GetDirectories(pd, "spool*"))
                    { try { Directory.Delete(d, true); n++; } catch { } }
                }
                string[] fmJunk = { "_furmark_log.txt", "_scores.csv", "_scores_maxtime.csv" };
                foreach (string f in fmJunk)
                {
                    string p = Path.Combine(fm, f);
                    if (File.Exists(p)) { try { File.Delete(p); n++; } catch { } }
                }
                if (Directory.Exists(fm))
                {
                    foreach (string f in Directory.GetFiles(fm, "log_*.csv"))
                    { try { File.Delete(f); n++; } catch { } }
                    foreach (string d in Directory.GetDirectories(fm, "exports"))
                    { try { Directory.Delete(d, true); n++; } catch { } }
                }
                if (n > 0) Log("已清理烤机残留文件（" + n + " 项）");
            }
            catch (Exception ex) { Log("清理残留出错: " + ex.Message); }
        }

        void DeletePayload()
        {
            if (payloadDir.Length == 0) return;
            for (int attempt = 0; attempt < 8; attempt++)
            {
                try
                {
                    if (!Directory.Exists(payloadDir))
                    {
                        Log("已删除解压的组件，不留残留");
                        return;
                    }
                    Directory.Delete(payloadDir, true);
                    try
                    {
                        string parent = Directory.GetParent(payloadDir).FullName;
                        if (Directory.Exists(parent) && Directory.GetFileSystemEntries(parent).Length == 0)
                            Directory.Delete(parent);
                    }
                    catch { }
                    Log("已删除解压的组件，不留残留（下次启动重新解压约 5 秒）");
                    return;
                }
                catch (Exception ex)
                {
                    if (attempt == 7) Log("组件目录未能删除: " + ex.Message);
                    System.Threading.Thread.Sleep(400);
                }
            }
        }

        // ------------------------------------------------------------
        // 传感器
        // ------------------------------------------------------------
        static string RunCapture(string exe, string args, int timeoutMs)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(exe, args);
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                psi.CreateNoWindow = true;
                using (Process p = Process.Start(psi))
                {
                    string outp = p.StandardOutput.ReadToEnd();
                    if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } return null; }
                    return outp;
                }
            }
            catch { return null; }
        }

        string InstanceList(PdhCounter c)
        {
            c.Collect();
            Dictionary<string, double> d = c.Read();
            if (d == null) return "(无)";
            StringBuilder sb = new StringBuilder();
            foreach (string k in d.Keys) { if (sb.Length > 0) sb.Append(", "); sb.Append(k); }
            return sb.Length == 0 ? "(无)" : sb.ToString();
        }

        bool ProbeNvidia()
        {
            string s = RunCapture("nvidia-smi", "--query-gpu=power.draw --format=csv,noheader,nounits", 4000);
            return s != null && s.Trim().Length > 0;
        }

        // GPU 数据优先取 FurMark 自己的日志（NVIDIA 走 NVML/NVAPI，AMD 走 ADL2），
        // 只有没启动 FurMark 时才退回 nvidia-smi。
        double[] ReadGpu()
        {
            if (gpuFromLog) return ReadGpuLog();
            if (mode != Mode.Cpu && gpuLogPath.Length > 0)
            {
                double[] r = ReadGpuLog();
                if (r != null) { gpuFromLog = true; gpuSource = "FurMark 日志"; return r; }
            }
            if (!nvidiaOk) return null;
            string s = RunCapture("nvidia-smi",
                "--query-gpu=power.draw,temperature.gpu,clocks.sm,utilization.gpu --format=csv,noheader,nounits", 4000);
            if (s == null) return null;
            s = s.Trim();
            if (s.Length == 0) return null;
            string[] parts = s.Split(new char[] { '\n' })[0].Split(',');
            if (parts.Length < 4) return null;
            gpuSource = "nvidia-smi";
            double[] v = new double[6];
            for (int i = 0; i < 4; i++)
            {
                double d;
                if (!double.TryParse(parts[i].Trim(), NumberStyles.Float, INV, out d)) d = -1;
                v[i] = d;
            }
            v[4] = -1; v[5] = -1;
            return v;
        }

        double[] ReadGpuLog()
        {
            if (gpuLogPath.Length == 0 || !File.Exists(gpuLogPath)) return null;
            try
            {
                string all;
                using (FileStream fs = new FileStream(gpuLogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (StreamReader sr = new StreamReader(fs))
                    all = sr.ReadToEnd();
                string[] lines = all.Split(new char[] { '\n' }, StringSplitOptions.RemoveEmptyEntries);
                if (lines.Length < 2) return null;
                if (gpuCols == null)
                {
                    gpuCols = new Dictionary<string, int>();
                    string[] h = lines[0].Split(',');
                    for (int i = 0; i < h.Length; i++) gpuCols[h[i].Trim().ToLowerInvariant()] = i;
                    if (!gpuCols.ContainsKey("gpu_power")) { gpuCols = null; return null; }
                }
                string[] f = lines[lines.Length - 1].Split(',');
                double[] v = new double[6];
                v[0] = ColVal(f, "gpu_power");
                v[1] = ColVal(f, "gpu_temp");
                v[2] = ColVal(f, "gpu_core_clock");
                v[3] = ColVal(f, "gpu_usage");
                v[4] = ColVal(f, "gpu_hotspot");
                v[5] = ColVal(f, "vram_temp");
                if (v[0] < 0 && v[1] < 0) return null;
                return v;
            }
            catch { return null; }
        }

        double ColVal(string[] f, string name)
        {
            int i;
            if (gpuCols == null || !gpuCols.TryGetValue(name, out i)) return -1;
            if (i >= f.Length) return -1;
            string t = f[i].Trim();
            if (t.Length == 0) return -1;
            double d;
            if (!double.TryParse(t, NumberStyles.Float, INV, out d)) return -1;
            return d;
        }

        static double Pick(string[] f, Dictionary<string, int> col, string name)
        {
            int i;
            if (!col.TryGetValue(name, out i) || i >= f.Length) return -1;
            string t = f[i].Trim();
            if (t.Length == 0) return -1;
            double d;
            if (!double.TryParse(t, NumberStyles.Float, INV, out d)) return -1;
            return d;
        }

        double ReadCpuPower()
        {
            if (pdhCpuPow == null || !pdhCpuPow.Ok) return -1;
            pdhCpuPow.Collect();
            Dictionary<string, double> d = pdhCpuPow.Read();
            if (d == null) return -1;
            foreach (KeyValuePair<string, double> kv in d)
            {
                string n = kv.Key.ToLowerInvariant();
                if (n.Contains("pkg")) return kv.Value / 1000.0;   // 毫瓦 -> 瓦
            }
            return -1;
        }

        double ReadCpuTemp()
        {
            if (pdhCpuTmp == null || !pdhCpuTmp.Ok) return -1;
            pdhCpuTmp.Collect();
            Dictionary<string, double> d = pdhCpuTmp.Read();
            if (d == null) return -1;
            double best = -1;
            foreach (KeyValuePair<string, double> kv in d)
            {
                double c = kv.Value - 273.15;   // 开尔文 -> 摄氏度
                if (c > best) best = c;
            }
            return best;
        }

        static string N(double v, string fmt)
        {
            return v < 0 ? "--" : v.ToString(fmt, INV);
        }

        static string Human(long bytes)
        {
            if (bytes >= 1048576L) return (bytes / 1048576.0).ToString("F1", INV) + " MB";
            if (bytes >= 1024L) return (bytes / 1024.0).ToString("F0", INV) + " KB";
            return bytes + " 字节";
        }

        // ------------------------------------------------------------
        // 负载引擎
        // ------------------------------------------------------------
        void WritePrimeConfig()
        {
            int fftMax = cpuModeBox.SelectedIndex == 0 ? 64 : 4096;
            string dir = Path.GetDirectoryName(primePath);
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("NumWorkers=1");
            sb.AppendLine("WorkPreference=0");
            sb.AppendLine("CoresPerWorker=6");
            sb.AppendLine("TortureMem=0");
            sb.AppendLine("TortureTime=3");
            sb.AppendLine("MinTortureFFT=4");
            sb.AppendLine("MaxTortureFFT=" + fftMax);
            sb.AppendLine("TortureAlternateInPlace=0");
            File.WriteAllText(Path.Combine(dir, "prime.txt"), sb.ToString(), Encoding.ASCII);
            Log("CPU 模式: " + (cpuModeBox.SelectedIndex == 0 ? "Small FFTs（最热）" : "Blend（混合）")
                + "   FFT 4K - " + fftMax + "K");
        }

        void StartEngines()
        {
            if (mode != Mode.Gpu && primePath != null)
            {
                try
                {
                    WritePrimeConfig();
                    ProcessStartInfo psi = new ProcessStartInfo(primePath, "-t");
                    psi.WorkingDirectory = Path.GetDirectoryName(primePath);
                    psi.UseShellExecute = false;
                    psi.CreateNoWindow = true;   // 别冒出控制台窗口抢前台
                    cpuProc = Process.Start(psi);
                    Log("已启动 Prime95 (torture test)");
                }
                catch (Exception ex) { Log("Prime95 启动失败: " + ex.Message); }
            }
            if (mode != Mode.Cpu && furmarkPath != null)
            {
                try
                {
                    string args = string.Format(INV,
                        "--demo furmark-gl --width 1600 --height 900 --vsync 0 --max-time {0} --no-score-box --hw-polling-interval 1000 --log-gpu-data --log-gpu-data-filename \"{1}\"",
                        totalSeconds + 15, gpuLogPath);
                    ProcessStartInfo psi = new ProcessStartInfo(furmarkPath, args);
                    psi.WorkingDirectory = Path.GetDirectoryName(furmarkPath);
                    psi.UseShellExecute = false;
                    psi.CreateNoWindow = true;   // furmark.exe 是控制台子系统，不藏起来会蹦黑窗口
                    gpuProc = Process.Start(psi);
                    Log("已启动 FurMark (1600x900, 窗口模式, 每秒记录 GPU 数据)");
                }
                catch (Exception ex) { Log("FurMark 启动失败: " + ex.Message); }
            }
        }

        // FurMark 的日志是退出时才写盘的，所以要先请它正常关闭，再兜底强杀
        bool StopFurmarkGracefully()
        {
            if (gpuProc == null) return false;
            try
            {
                if (gpuProc.HasExited) return true;
                uint pid = (uint)gpuProc.Id;
                List<IntPtr> wins = new List<IntPtr>();
                EnumWindows(delegate(IntPtr h, IntPtr l)
                {
                    uint id;
                    GetWindowThreadProcessId(h, out id);
                    if (id == pid && IsWindowVisible(h)) wins.Add(h);
                    return true;
                }, IntPtr.Zero);
                foreach (IntPtr h in wins) PostMessageW(h, 0x0010, IntPtr.Zero, IntPtr.Zero);
                return gpuProc.WaitForExit(12000);
            }
            catch { return false; }
        }

        void KillEngines()
        {
            try { if (cpuProc != null && !cpuProc.HasExited) cpuProc.Kill(); } catch { }
            try { if (gpuProc != null && !gpuProc.HasExited) gpuProc.Kill(); } catch { }
            try
            {
                foreach (Process p in Process.GetProcessesByName("prime95")) { try { p.Kill(); } catch { } }
                foreach (Process p in Process.GetProcessesByName("furmark")) { try { p.Kill(); } catch { } }
            }
            catch { }
        }

        // ------------------------------------------------------------
        // 运行
        // ------------------------------------------------------------
        void startBtn_Click(object sender, EventArgs e)
        {
            if (running) { stopRequested = true; startBtn.Text = "正在停止..."; return; }
            StartTest((int)minBox.Value * 60);
        }

        void openBtn_Click(object sender, EventArgs e)
        {
            string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "results");
            try
            {
                Directory.CreateDirectory(dir);
                Process.Start("explorer.exe", "\"" + dir + "\"");
            }
            catch (Exception ex) { Log("打开文件夹失败: " + ex.Message); }
        }

        void cleanBtn_Click(object sender, EventArgs e)
        {
            if (running)
            {
                MessageBox.Show(this, "正在烤机，先停下来再清理。", "清理烤机数据", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "results");
            if (!Directory.Exists(dir) ||
                (Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Length == 0))
            {
                MessageBox.Show(this, "没有找到之前的烤机数据。", "清理烤机数据", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            int n = Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Length;
            long bytes = 0;
            foreach (string f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
            {
                try { bytes += new FileInfo(f).Length; } catch { }
            }
            string ask = "确定删除 results 里的 " + n + " 个文件吗？\n\n约 " + Human(bytes) + "，删除后无法恢复。";
            if (MessageBox.Show(this, ask, "清理烤机数据", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;

            int del = 0;
            foreach (string f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
            {
                try { File.Delete(f); del++; } catch { }
            }
            foreach (string d in Directory.GetDirectories(dir))
            {
                try { Directory.Delete(d, true); } catch { }
            }
            Log("已清理烤机数据：" + del + " 个文件，释放 " + Human(bytes));
            MessageBox.Show(this, "已删除 " + del + " 个文件。", "清理完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        void StartTest(int seconds)
        {
            if (running) return;
            totalSeconds = Math.Max(60, seconds);   // 最短 1 分钟，没有"只烤几秒"
            mode = modeBox.SelectedIndex == 0 ? Mode.Cpu : (modeBox.SelectedIndex == 1 ? Mode.Gpu : Mode.Both);

            if (mode != Mode.Cpu && furmarkPath == null)
            {
                MessageBox.Show(this, "找不到 furmark.exe，无法测 GPU。", "缺少组件", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            if (mode != Mode.Gpu && primePath == null)
            {
                MessageBox.Show(this, "找不到 prime95.exe，无法测 CPU。", "缺少组件", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            // 开烤后 FurMark / Prime95 会自己跳到最前面，主窗口被盖住。
            // 与其跟系统抢前台（抢不干净、还会闪），不如先讲清楚，让用户自己切回来。
            if (!autoMode)
            {
                DialogResult ask = MessageBox.Show(this,
                    "开始烤机后会切换到烤机工具窗口，需要手动切换窗口回来看进度和状态哦。\n是否确认开始烤机？",
                    "开始烤机", MessageBoxButtons.OKCancel, MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button1);
                if (ask != DialogResult.OK) return;
            }

            gpuPow.Clear(); cpuPow.Clear(); gpuTmp.Clear(); cpuTmp.Clear(); gpuClk.Clear();
            gpuHot.Clear(); gpuVram.Clear(); rows.Clear();
            gpuPeak = 0; cpuPeak = 0; gpuTmpPeak = 0; cpuTmpPeak = 0;
            gpuHotPeak = 0; gpuVramPeak = 0;
            gpuCols = null; gpuFromLog = false; gpuSource = "未启动";
            stopReason = "";
            gpuLogPath = Path.Combine(Path.GetTempPath(), "burnin_gpu_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", INV) + ".csv");
            try { if (File.Exists(gpuLogPath)) File.Delete(gpuLogPath); } catch { }

            Log("========== 开始测试 ==========");
            Log("模式  : " + modeBox.Text);
            Log("时长  : " + (totalSeconds / 60) + " 分钟（共 " + totalSeconds + " 秒）");
            Log("");

            startTime = DateTime.Now;
            running = true;
            stopRequested = false;
            SetUiBusy(true);
            txtTime.Text = "准备中…";
            StartEngines();

            sampler = new Thread(SampleLoop);
            sampler.IsBackground = true;
            sampler.Start();
        }

        void SampleLoop()
        {
            int overGpu = 0, overCpu = 0;
            DateTime tickAt = DateTime.Now;   // 固定的 1 秒节拍，不随每轮耗时而漂移
            try
            {
                while (running && !stopRequested)
                {
                    double el = (DateTime.Now - startTime).TotalSeconds;
                    if (el >= totalSeconds) { stopReason = "时间到"; break; }

                    double[] g = ReadGpu();
                    double gp = g != null ? g[0] : -1;
                    double gt = g != null ? g[1] : -1;
                    double gc = g != null ? g[2] : -1;
                    double gu = g != null ? g[3] : -1;
                    double gh = g != null ? g[4] : -1;
                    double gv = g != null ? g[5] : -1;
                    double cp = ReadCpuPower();
                    double ct = ReadCpuTemp();

                    if (gp > 0) { gpuPow.Add(gp); if (gp > gpuPeak) gpuPeak = gp; }
                    if (gt > 0) { gpuTmp.Add(gt); if (gt > gpuTmpPeak) gpuTmpPeak = gt; }
                    if (gc > 0) gpuClk.Add(gc);
                    if (gh > 0) { gpuHot.Add(gh); if (gh > gpuHotPeak) gpuHotPeak = gh; }
                    if (gv > 0) { gpuVram.Add(gv); if (gv > gpuVramPeak) gpuVramPeak = gv; }
                    if (cp > 0) { cpuPow.Add(cp); if (cp > cpuPeak) cpuPeak = cp; }
                    if (ct > 0) { cpuTmp.Add(ct); if (ct > cpuTmpPeak) cpuTmpPeak = ct; }

                    rows.Add(new string[] {
                        DateTime.Now.ToString("HH:mm:ss", INV),
                        ((int)el).ToString(INV),
                        gp < 0 ? "" : gp.ToString("F1", INV),
                        gt < 0 ? "" : gt.ToString("F0", INV),
                        gh < 0 ? "" : gh.ToString("F0", INV),
                        gv < 0 ? "" : gv.ToString("F0", INV),
                        gc < 0 ? "" : gc.ToString("F0", INV),
                        gu < 0 ? "" : gu.ToString("F0", INV),
                        cp < 0 ? "" : cp.ToString("F1", INV),
                        ct < 0 ? "" : ct.ToString("F1", INV)
                    });

                    string gpuTxt;
                    if (g == null)
                    {
                        gpuTxt = mode == Mode.Cpu ? "GPU    --" : "GPU    --   （读不到显卡数据）";
                    }
                    else
                    {
                        gpuTxt = string.Format(INV, "GPU {0,5} W   {1,3} °C", N(gp, "F0"), N(gt, "F0"));
                        if (gh > 0) gpuTxt += "   热点 " + N(gh, "F0") + " °C";
                    }
                    string cpuTxt = string.Format(INV, "CPU {0,5} W   {1,3} °C", N(cp, "F1"), N(ct, "F0"));

                    int pct = (int)(el * 1000.0 / totalSeconds);
                    if (pct > 1000) pct = 1000;

                    try
                    {
                        BeginInvoke((MethodInvoker)delegate
                        {
                            txtGpu.Text = gpuTxt;
                            txtCpu.Text = cpuTxt;
                            txtTime.Text = string.Format("{0:mm\\:ss} / {1:mm\\:ss}",
                                TimeSpan.FromSeconds(el), TimeSpan.FromSeconds(totalSeconds));
                            progress.Value = pct;
                        });
                    }
                    catch { }

                    if (el >= TEMP_GRACE_S)
                    {
                        if (gt >= GPU_TEMP_LIMIT) overGpu++; else overGpu = 0;
                        if (ct >= CPU_TEMP_LIMIT) overCpu++; else overCpu = 0;
                        if (overGpu >= TEMP_HOLD_S) { stopReason = "GPU 温度持续超过安全阀"; break; }
                        if (overCpu >= TEMP_HOLD_S) { stopReason = "CPU 温度持续超过安全阀"; break; }
                    }

                    // 睡到下一个整秒节拍。以前是死等 1000 ms，每轮采集本身要花几十毫秒，
                    // 累积下来 3 分钟就少采 11 个点、时间列还会跳秒。
                    tickAt = tickAt.AddMilliseconds(1000);
                    int waitMs = (int)(tickAt - DateTime.Now).TotalMilliseconds;
                    if (waitMs > 0) Thread.Sleep(waitMs);
                    else if (waitMs < -1000) tickAt = DateTime.Now;   // 落后太多就重新对齐
                }
            }
            catch (Exception ex) { stopReason = "内部错误: " + ex.Message; }

            running = false;
            StopFurmarkGracefully();
            KillEngines();
            if (stopReason.Length == 0) stopReason = "手动停止";
            try { BeginInvoke((MethodInvoker)delegate { Finish(); }); }
            catch { }
        }

        double Median(List<double> v)
        {
            if (v.Count == 0) return 0;
            List<double> s = new List<double>(v);
            s.Sort();
            return s[s.Count / 2];
        }

        double MedianTail(List<double> v)
        {
            if (v.Count == 0) return 0;
            int from = v.Count / 2;
            return Median(v.GetRange(from, v.Count - from));
        }

        static double MaxOf(List<double> v)
        {
            double m = 0;
            foreach (double x in v) { if (x > m) m = x; }
            return m;
        }

        static double MinOf(List<double> v)
        {
            if (v.Count == 0) return 0;
            double m = v[0];
            foreach (double x in v) { if (x < m) m = x; }
            return m;
        }

        static double MeanOf(List<double> v)
        {
            if (v.Count == 0) return 0;
            double s = 0;
            foreach (double x in v) s += x;
            return s / v.Count;
        }

        // 时长写成"3 分 0 秒"，读屏软件念出来最自然
        static string FmtSpan(int sec)
        {
            if (sec < 0) sec = 0;
            int m = sec / 60, s = sec % 60;
            if (m == 0) return s + " 秒";
            return m + " 分 " + s + " 秒";
        }

        int ParseFurmarkLog()
        {
            furmarkRows = new List<double[]>();
            if (gpuLogPath.Length == 0 || !File.Exists(gpuLogPath)) return 0;
            try
            {
                string[] lines = File.ReadAllLines(gpuLogPath);
                if (lines.Length < 2) return 0;
                Dictionary<string, int> col = new Dictionary<string, int>();
                string[] h = lines[0].Split(',');
                for (int i = 0; i < h.Length; i++) col[h[i].Trim().ToLowerInvariant()] = i;
                if (!col.ContainsKey("gpu_power")) return 0;
                for (int i = 1; i < lines.Length; i++)
                {
                    if (lines[i].Trim().Length == 0) continue;
                    string[] f = lines[i].Split(',');
                    double[] r = new double[7];
                    r[0] = Pick(f, col, "time");
                    r[1] = Pick(f, col, "gpu_power");
                    r[2] = Pick(f, col, "gpu_temp");
                    r[3] = Pick(f, col, "gpu_hotspot");
                    r[4] = Pick(f, col, "vram_temp");
                    r[5] = Pick(f, col, "gpu_core_clock");
                    r[6] = Pick(f, col, "gpu_usage");
                    if (r[1] > 0 || r[2] > 0) furmarkRows.Add(r);
                }
                return furmarkRows.Count;
            }
            catch { return 0; }
        }

        void CollectFurmarkLog()
        {
            int fr = ParseFurmarkLog();
            if (fr == 0) return;
            gpuSource = "FurMark 日志（" + fr + " 个采样）";
            List<double> lp = new List<double>(), lt = new List<double>(), lh = new List<double>(),
                          lv = new List<double>(), lc = new List<double>();
            for (int i = 0; i < fr; i++)
            {
                double[] r = furmarkRows[i];
                if (r[1] > 0) lp.Add(r[1]);
                if (r[2] > 0) lt.Add(r[2]);
                if (r[3] > 0) lh.Add(r[3]);
                if (r[4] > 0) lv.Add(r[4]);
                if (r[5] > 0) lc.Add(r[5]);
            }
            if (lp.Count > 0) { gpuPow = lp; gpuPeak = MaxOf(lp); }
            if (lt.Count > 0) { gpuTmp = lt; gpuTmpPeak = MaxOf(lt); }
            if (lh.Count > 0) { gpuHot = lh; gpuHotPeak = MaxOf(lh); }
            if (lv.Count > 0) { gpuVram = lv; gpuVramPeak = MaxOf(lv); }
            if (lc.Count > 0) { gpuClk = lc; }

            // 用 FurMark 的值回填每秒的 GPU 列，保证 CSV 和汇总一致。
            // 关键：必须按 FurMark 日志自己的 time 列对齐，不能按下标硬凑 ——
            // 两边采样节奏不一样（这边 1.00 s 一条、FurMark 约 1.02 s 一条），
            // 按下标对齐的话跑得越久错位越大，3 分钟就能差出 5 秒以上。
            int fj = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                double el;
                if (!double.TryParse(rows[i][1], NumberStyles.Number, INV, out el)) continue;
                while (fj + 1 < fr &&
                       Math.Abs(furmarkRows[fj + 1][0] - el) <= Math.Abs(furmarkRows[fj][0] - el)) fj++;
                double[] r = furmarkRows[fj];
                if (Math.Abs(r[0] - el) > 3.0) continue;   // 对不上就留空，不硬凑
                rows[i][2] = r[1] > 0 ? r[1].ToString("F1", INV) : "";
                rows[i][3] = r[2] > 0 ? r[2].ToString("F0", INV) : "";
                rows[i][4] = r[3] > 0 ? r[3].ToString("F0", INV) : "";
                rows[i][5] = r[4] > 0 ? r[4].ToString("F0", INV) : "";
                rows[i][6] = r[5] > 0 ? r[5].ToString("F0", INV) : "";
                rows[i][7] = r[6] > 0 ? r[6].ToString("F0", INV) : "";
            }
        }

        void Finish()
        {
            endTime = DateTime.Now;
            SetUiBusy(false);
            txtTime.Text = stopReason;
            progress.Value = 0;

            if (mode != Mode.Cpu) CollectFurmarkLog();

            Log("");
            Log("========== 结果 ==========");
            Log("结束原因 : " + stopReason);
            Log("采样点数 : " + rows.Count + "（每秒 1 次）");
            Log("");
            Log("GPU 数据来源 : " + gpuSource);
            if (gpuPow.Count > 0 || gpuTmp.Count > 0)
            {
                if (gpuPow.Count > 0)
                    Log(string.Format(INV, "GPU 功耗   稳态中位数 {0:F1} W   峰值 {1:F1} W", MedianTail(gpuPow), gpuPeak));
                if (gpuTmp.Count > 0)
                    Log(string.Format(INV, "GPU 温度   稳态 {0:F0} °C   峰值 {1:F0} °C", MedianTail(gpuTmp), gpuTmpPeak));
                if (gpuHot.Count > 0)
                    Log(string.Format(INV, "GPU 热点   稳态 {0:F0} °C   峰值 {1:F0} °C", MedianTail(gpuHot), gpuHotPeak));
                if (gpuVram.Count > 0)
                    Log(string.Format(INV, "显存温度   稳态 {0:F0} °C   峰值 {1:F0} °C", MedianTail(gpuVram), gpuVramPeak));
                if (gpuClk.Count > 0)
                    Log(string.Format(INV, "GPU 核心频率  稳态 {0:F0} MHz", MedianTail(gpuClk)));
            }
            if (cpuPow.Count > 0)
            {
                Log(string.Format(INV, "CPU 功耗   稳态中位数 {0:F1} W   峰值 {1:F1} W", MedianTail(cpuPow), cpuPeak));
                Log(string.Format(INV, "CPU 温度   稳态 {0:F0} °C   峰值 {1:F0} °C", MedianTail(cpuTmp), cpuTmpPeak));
            }

            try
            {
                string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "results");
                Directory.CreateDirectory(dir);
                // 用开始时刻命名：看到文件名就知道这轮是从几点开始烤的
                DateTime stampAt = startTime == DateTime.MinValue ? DateTime.Now : startTime;
                string stamp = stampAt.ToString("yyyyMMdd_HHmmss", INV);
                resultsFile = Path.Combine(dir, "burnin_" + stamp + ".csv");
                resultText = BuildResultText();
                StringBuilder sb = new StringBuilder();
                sb.AppendLine("time,elapsed_s,gpu_power_W,gpu_temp_C,gpu_hotspot_C,gpu_vram_temp_C,gpu_clock_MHz,gpu_util_pct,cpu_package_W,cpu_temp_C");
                foreach (string[] r in rows) sb.AppendLine(string.Join(",", r));
                sb.AppendLine();
                sb.AppendLine("# summary," + modeBox.Text + "," + stopReason);
                sb.AppendLine("# gpu_source," + gpuSource);
                sb.AppendLine("# duration_s," + totalSeconds.ToString(INV) + ",sampled," + rows.Count.ToString(INV));
                sb.AppendLine("# cpu_mode," + (mode == Mode.Gpu ? "-" : (cpuModeBox.SelectedIndex == 0 ? "Small FFTs" : "Blend")));
                sb.AppendLine("# start," + stampAt.ToString("yyyy-MM-dd HH:mm:ss", INV) + ",end," + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", INV));
                sb.AppendLine("# gpu_power_median," + MedianTail(gpuPow).ToString("F1", INV) + ",gpu_power_peak," + gpuPeak.ToString("F1", INV));
                sb.AppendLine("# gpu_hotspot_median," + MedianTail(gpuHot).ToString("F0", INV) + ",gpu_hotspot_peak," + gpuHotPeak.ToString("F0", INV));
                sb.AppendLine("# cpu_power_median," + MedianTail(cpuPow).ToString("F1", INV) + ",cpu_power_peak," + cpuPeak.ToString("F1", INV));
                File.WriteAllText(resultsFile, sb.ToString(), Encoding.UTF8);
                Log("");
                Log("========== 结果窗口里显示的内容 ==========");
                Log(resultText);
                File.WriteAllText(Path.Combine(dir, "burnin_" + stamp + "_log.txt"), logSb.ToString(), Encoding.UTF8);
                if (gpuLogPath.Length > 0 && File.Exists(gpuLogPath))
                {
                    File.Copy(gpuLogPath, Path.Combine(dir, "burnin_" + stamp + "_gpu_raw.csv"), true);
                }
                Log("");
                Log("已保存: " + resultsFile);
            }
            catch (Exception ex) { Log("保存失败: " + ex.Message); }

            CleanEngineResidue();

            // 数据文件写完了，再弹窗口把这次的数据逐行列出来给读屏软件读
            ShowResult();

            if (autoMode) BeginInvoke((MethodInvoker)delegate { Close(); });
        }

        // 一块数据 = 一行标题 + 平均 / 最高 / 最低三行
        static void AppendBlock(StringBuilder sb, string head, string word, string unit, List<double> v, string fmt)
        {
            if (v == null || v.Count == 0) return;
            sb.AppendLine();
            sb.AppendLine(head);
            sb.AppendLine("平均" + word + "：" + MeanOf(v).ToString(fmt, INV) + " " + unit);
            sb.AppendLine("最高" + word + "：" + MaxOf(v).ToString(fmt, INV) + " " + unit);
            sb.AppendLine("最低" + word + "：" + MinOf(v).ToString(fmt, INV) + " " + unit);
        }

        // 结果窗口和 log.txt 里的正文：一行一件事，读屏软件顺着念就是完整报告。
        // 单位都写成汉字（摄氏度、瓦），别写 °C / W —— 读屏软件念符号会读成"度C"、"W"。
        string BuildResultText()
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("烤机结果");
            sb.AppendLine("模式：" + modeBox.Text
                + (mode == Mode.Gpu ? "" : "，CPU 模式 " + cpuModeBox.Text));
            sb.AppendLine("计划时长：" + FmtSpan(totalSeconds));
            sb.AppendLine("实际用时：" + FmtSpan(rows.Count));
            sb.AppendLine("采样点数：" + rows.Count + " 个（每秒 1 个）");
            sb.AppendLine("结束原因：" + stopReason);
            sb.AppendLine("开始时间：" + startTime.ToString("yyyy-MM-dd HH:mm:ss", INV));
            sb.AppendLine("结束时间："
                + (endTime == DateTime.MinValue ? DateTime.Now : endTime).ToString("yyyy-MM-dd HH:mm:ss", INV));

            if (mode != Mode.Gpu)
            {
                AppendBlock(sb, "CPU 温度", "温度", "摄氏度", cpuTmp, "F0");
                AppendBlock(sb, "CPU 功耗", "功耗", "瓦", cpuPow, "F1");
            }
            if (mode != Mode.Cpu)
            {
                AppendBlock(sb, "GPU 温度", "温度", "摄氏度", gpuTmp, "F0");
                AppendBlock(sb, "GPU 功耗", "功耗", "瓦", gpuPow, "F1");
                AppendBlock(sb, "GPU 热点温度", "温度", "摄氏度", gpuHot, "F0");
                AppendBlock(sb, "显存温度", "温度", "摄氏度", gpuVram, "F0");
                AppendBlock(sb, "GPU 核心频率", "频率", "兆赫兹", gpuClk, "F0");
                if (gpuTmp.Count == 0 && gpuPow.Count == 0)
                {
                    sb.AppendLine();
                    sb.AppendLine("这次没读到显卡数据");
                }
            }

            sb.AppendLine();
            sb.AppendLine("数据文件：");
            sb.AppendLine(resultsFile);
            return sb.ToString();
        }

        void ShowResult()
        {
            try
            {
                if (resultText.Length == 0) resultText = BuildResultText();
                string dir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "results");
                ResultForm rf = new ResultForm("烤机结果 · " + modeBox.Text, resultText, dir);
                rf.ShowDialog(this);
                rf.Dispose();
                txtTime.Text = stopReason;
            }
            catch (Exception ex) { Log("结果窗口没能打开: " + ex.Message); }
        }

        void Log(string s)
        {
            if (InvokeRequired) { BeginInvoke((MethodInvoker)delegate { Log(s); }); return; }
            logSb.AppendLine(s);
        }
    }

    // ------------------------------------------------------------------
    // 烤机结果窗口。正文放在只读多行文本框里（不是 Label）：
    // 读屏软件能把文本框的内容当文本逐行读，Label 的文字常常读不出来。
    // 打开时焦点直接落在正文第一行，读屏软件一进来就开始念。
    // ------------------------------------------------------------------
    class ResultForm : Form
    {
        TextBox body;
        Button copyBtn;
        Button openBtn;
        Button closeBtn;
        System.Windows.Forms.Timer copyTimer;   // 注意 timer 和 System.Threading.Timer 重名
        string dirPath;

        public ResultForm(string caption, string text, string dir)
        {
            dirPath = dir;

            Text = caption;
            ClientSize = new Size(600, 520);
            MinimumSize = new Size(440, 320);
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = true;
            MinimizeBox = false;
            ShowInTaskbar = false;
            BackColor = Color.FromArgb(28, 30, 34);
            ForeColor = Color.Gainsboro;
            Font = new Font("Microsoft YaHei UI", 9f);

            // 浅底深字：像一张报告，对比度最高，读屏软件和放大镜都好认
            body = new TextBox();
            body.Multiline = true;
            body.ReadOnly = true;
            body.WordWrap = true;
            body.ScrollBars = ScrollBars.Vertical;
            body.BorderStyle = BorderStyle.FixedSingle;
            body.BackColor = Color.FromArgb(250, 250, 250);
            body.ForeColor = Color.FromArgb(20, 20, 20);
            body.Font = new Font("Microsoft YaHei UI", 10.5f);
            body.TabStop = true;
            body.Text = text;
            body.SetBounds(16, 16, 568, 424);
            body.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            body.SelectionStart = 0;
            body.SelectionLength = 0;
            Controls.Add(body);

            copyBtn = new Button();
            copyBtn.Text = "复制数据";
            copyBtn.FlatStyle = FlatStyle.Flat;
            copyBtn.FlatAppearance.BorderColor = Color.FromArgb(110, 110, 110);
            copyBtn.BackColor = Color.FromArgb(50, 52, 56);
            copyBtn.ForeColor = Color.Gainsboro;
            copyBtn.SetBounds(16, 456, 120, 34);
            copyBtn.Anchor = AnchorStyles.Left | AnchorStyles.Bottom;
            copyBtn.TabIndex = 1;
            copyBtn.AccessibleName = "复制数据";
            copyBtn.Click += new EventHandler(copyBtn_Click);
            Controls.Add(copyBtn);

            openBtn = new Button();
            openBtn.Text = "打开数据文件夹";
            openBtn.FlatStyle = FlatStyle.Flat;
            openBtn.FlatAppearance.BorderColor = Color.FromArgb(110, 110, 110);
            openBtn.BackColor = Color.FromArgb(50, 52, 56);
            openBtn.ForeColor = Color.Gainsboro;
            openBtn.SetBounds(146, 456, 150, 34);
            openBtn.Anchor = AnchorStyles.Left | AnchorStyles.Bottom;
            openBtn.TabIndex = 2;
            openBtn.Click += new EventHandler(openBtn_Click);
            Controls.Add(openBtn);

            closeBtn = new Button();
            closeBtn.Text = "关闭";
            closeBtn.FlatStyle = FlatStyle.Flat;
            closeBtn.FlatAppearance.BorderColor = Color.FromArgb(90, 160, 220);
            closeBtn.BackColor = Color.FromArgb(45, 90, 130);
            closeBtn.ForeColor = Color.White;
            closeBtn.SetBounds(464, 456, 120, 34);
            closeBtn.Anchor = AnchorStyles.Right | AnchorStyles.Bottom;
            closeBtn.TabIndex = 3;
            closeBtn.DialogResult = DialogResult.Cancel;
            Controls.Add(closeBtn);

            // 「已复制」提示 1.5 秒后自己恢复，不用弹框打断读屏
            copyTimer = new System.Windows.Forms.Timer();
            copyTimer.Interval = 1500;
            copyTimer.Tick += new EventHandler(copyTimer_Tick);

            CancelButton = closeBtn;   // Esc 也能关
            KeyPreview = true;         // 正文是只读文本框，Esc 得靠窗体先接住
            Shown += new EventHandler(ResultForm_Shown);
            KeyDown += new KeyEventHandler(ResultForm_KeyDown);
        }

        void copyBtn_Click(object sender, EventArgs e)
        {
            if (body.Text.Length == 0) return;
            bool ok = false;
            for (int attempt = 0; attempt < 3 && !ok; attempt++)
            {
                try
                {
                    Clipboard.SetText(body.Text);   // 剪贴板偶尔被别人占着，重试几次
                    ok = true;
                }
                catch { Thread.Sleep(120); }
            }
            copyBtn.Text = ok ? "已复制" : "复制失败";
            copyBtn.AccessibleName = copyBtn.Text;
            copyTimer.Stop();
            copyTimer.Start();
        }

        void copyTimer_Tick(object sender, EventArgs e)
        {
            copyTimer.Stop();
            copyBtn.Text = "复制数据";
            copyBtn.AccessibleName = "复制数据";
        }

        void ResultForm_Shown(object sender, EventArgs e)
        {
            // 焦点进正文，读屏软件进来就会从头念。
            // 注意要延迟一次：窗体的 Shown 早于系统把窗口激活，太早设焦点会被激活那一步抢走。
            ActiveControl = body;
            body.SelectionStart = 0;
            body.SelectionLength = 0;
            BeginInvoke((MethodInvoker)delegate { body.Focus(); });
        }

        void ResultForm_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape) Close();
        }

        void openBtn_Click(object sender, EventArgs e)
        {
            try
            {
                Directory.CreateDirectory(dirPath);
                Process.Start("explorer.exe", "\"" + dirPath + "\"");
            }
            catch { }
        }
    }
}
