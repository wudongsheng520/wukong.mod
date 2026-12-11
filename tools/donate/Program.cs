// WkAccess 打赏小程序（发布名 打赏.exe）
//
// 干什么：弹一个小窗，把开发者想说的话原样念/显示出来，下面三个按钮——微信打赏、支付宝打赏、关闭。
// 点前两个再弹一层，把收款码整张图铺满窗口，方便玩家把窗口交给身边人用手机扫。
//
// 设计取舍（2026-12-11 与用户定的）：
//   · 不自己发声，靠读屏（NVDA/争渡/保益）：说明文字放在只读多行文本框里，窗口一打开焦点就在它上面，
//     读屏会念第一行，玩家按方向键往下看；回车不绑定任何按钮，免得手一抖直接跳到收款码。
//     （2026-12-11 试过用 Tolk 把整段一次念完，用户觉得太复杂，回滚成现在这样。）
//   · 二维码整张嵌进 exe（/resource 编译成嵌入资源），发布只有单个 exe，没有散图。
//   · 窗口不联网、不写任何文件、不需要管理员权限。
//   · 不加“打赏后解锁什么”之类的东西，功能本来就不设限。
//
// 注意：本文件是**无 BOM 的 UTF-8**，里有中文字面量，用 csc 编译必须带 /codepage:65001，
//       否则窗口里全是乱码。csc（.NET Framework 自带那个）只支持 C# 5：
//       不许用字符串插值、?.、nameof、表达式体成员、out var 等新语法。见同目录 build-donate.ps1。

using System;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

namespace WkDonate
{
    internal static class Program
    {
        /// <summary>开发者原话，一个字没改（2026-12-11 用户发来的原文）。</summary>
        internal const string MessageText =
            "让我瞧瞧是哪位大方的姥爷点开了这个打赏小程序呢？天呐，我观姥爷您天庭饱满地额方圆，" +
            "瞅着就是一个有福气之人啊，能得到您的认可，本开发者是受宠若惊啊，您的这笔打赏，" +
            "相信会对无障碍事业的发展造成不可估量的正向蝴蝶效应，再次拜谢您的慷慨。";

        /// <summary>按钮下面那行小字：纯操作提示，不是开发者的话。</summary>
        internal const string HintText = "Tab 切换按钮，空格或回车打开收款码，Esc 关闭。";

        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new DonateForm());
        }

        /// <summary>从嵌入资源读图；读不到返回 null（调用方自己决定怎么报错）。</summary>
        internal static Image LoadImage(string resourceName)
        {
            Assembly asm = Assembly.GetExecutingAssembly();
            using (Stream s = asm.GetManifestResourceStream(resourceName))
            {
                if (s == null) { return null; }
                using (Image raw = Image.FromStream(s))
                {
                    // Image.FromStream 要求流一直活着，这里拷一份出来再放流。
                    return new Bitmap(raw);
                }
            }
        }
    }


    /// <summary>主窗：说明 + 三个按钮。</summary>
    internal sealed class DonateForm : Form
    {
        private const int Pad = 24;

        private readonly TextBox _message;

        public DonateForm()
        {
            Text = "打赏";
            AccessibleName = "打赏";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = true;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.None;
            Font = new Font("Microsoft YaHei", 10F);
            BackColor = SystemColors.Control;

            // 框高按正文实际高度算：话短就矮，话长才出滚动条，不留一大片白。
            Font bodyFont = new Font("Microsoft YaHei", 13F);
            const int BoxWidth = 652;
            int innerWidth = BoxWidth - 24;   // 左右边框 + 给竖滚动条留的位
            Size textSize = TextRenderer.MeasureText(Program.MessageText, bodyFont,
                new Size(innerWidth, 4000),
                TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPadding);
            int wanted = textSize.Height + 14;
            int boxHeight = Math.Max(96, Math.Min(320, wanted));

            _message = new TextBox();
            _message.Multiline = true;
            _message.ReadOnly = true;
            _message.WordWrap = true;
            // 话放得下就不出滚动条（省得一块白配一根空条）；万一以后话变长被 320 截住，就自动给条。
            _message.ScrollBars = wanted > boxHeight ? ScrollBars.Vertical : ScrollBars.None;
            _message.BorderStyle = BorderStyle.FixedSingle;
            _message.BackColor = Color.White;
            _message.ForeColor = Color.Black;
            _message.Font = bodyFont;
            _message.Text = Program.MessageText;
            _message.AccessibleName = "打赏说明";
            _message.TabStop = true;
            _message.Bounds = new Rectangle(Pad, Pad, BoxWidth, boxHeight);
            Controls.Add(_message);

            Label hint = new Label();
            hint.Text = Program.HintText;
            hint.ForeColor = SystemColors.GrayText;
            hint.AutoSize = true;
            hint.Location = new Point(Pad, Pad + _message.Height + 12);
            hint.AccessibleName = "操作提示";
            Controls.Add(hint);

            Button btnWechat = MakeButton("微信打赏", 150);
            Button btnAlipay = MakeButton("支付宝打赏", 150);
            Button btnClose = MakeButton("关闭", 110);
            btnClose.DialogResult = DialogResult.Cancel;

            int rowY = hint.Location.Y + hint.Height + 14;
            int right = _message.Right;
            btnClose.Location = new Point(right - btnClose.Width, rowY);
            btnAlipay.Location = new Point(btnClose.Left - 12 - btnAlipay.Width, rowY);
            btnWechat.Location = new Point(btnAlipay.Left - 12 - btnWechat.Width, rowY);
            Controls.Add(btnWechat);
            Controls.Add(btnAlipay);
            Controls.Add(btnClose);

            ClientSize = new Size(700, rowY + btnClose.Height + Pad);

            CancelButton = btnClose;

            btnWechat.Click += delegate { ShowQr("微信收款码", "微信收款码", "wechat"); };
            btnAlipay.Click += delegate { ShowQr("支付宝收款码", "支付宝收款码", "alipay"); };
            btnClose.Click += delegate { Close(); };

            // 打开就落在说明上，读屏会念；光标停开头。
            Shown += delegate
            {
                _message.Focus();
                _message.SelectionStart = 0;
                _message.SelectionLength = 0;
            };
        }

        private static Button MakeButton(string text, int width)
        {
            Button b = new Button();
            b.Text = text;
            b.AccessibleName = text;
            b.Size = new Size(width, 40);
            b.Font = new Font("Microsoft YaHei", 12F);
            b.UseVisualStyleBackColor = true;
            return b;
        }

        private void ShowQr(string windowTitle, string note, string which)
        {
            Image img = Program.LoadImage("WkDonate." + which + ".jpg");
            if (img == null)
            {
                MessageBox.Show(this, "收款码图没能读出来，请把这个 exe 重新解压一次再试。", "打赏",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            using (QrForm f = new QrForm(windowTitle, note, img))
            {
                f.ShowDialog(this);
            }
        }
    }

    /// <summary>收款码窗：一行提示 + 整张图 + 关闭。</summary>
    internal sealed class QrForm : Form
    {
        private const int Pad = 16;

        public QrForm(string windowTitle, string note, Image image)
        {
            Text = windowTitle;
            AccessibleName = windowTitle;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.None;
            Font = new Font("Microsoft YaHei", 10F);

            Rectangle wa = Screen.FromPoint(Cursor.Position).WorkingArea;
            int maxW = Math.Min(860, wa.Width - 160);
            int maxH = Math.Min(880, wa.Height - 200);
            double scale = Math.Min((double)maxW / image.Width, (double)maxH / image.Height);
            if (scale > 1.0) { scale = 1.0; }
            int w = (int)Math.Round(image.Width * scale);
            int h = (int)Math.Round(image.Height * scale);

            TextBox txtNote = new TextBox();
            txtNote.ReadOnly = true;
            txtNote.BorderStyle = BorderStyle.None;
            txtNote.BackColor = SystemColors.Control;
            txtNote.Font = new Font("Microsoft YaHei", 11F);
            txtNote.Text = "这是" + note + "，请让身边的人用手机扫这个窗口里的图。";
            txtNote.AccessibleName = "收款码提示";
            txtNote.Bounds = new Rectangle(Pad, Pad, w, 26);
            Controls.Add(txtNote);

            PictureBox pic = new PictureBox();
            pic.Image = image;
            pic.SizeMode = PictureBoxSizeMode.Zoom;
            pic.BackColor = Color.White;
            pic.BorderStyle = BorderStyle.FixedSingle;
            pic.Bounds = new Rectangle(Pad, Pad + 30, w, h);
            pic.TabStop = false;
            pic.AccessibleName = windowTitle;
            Controls.Add(pic);

            Button btnClose = new Button();
            btnClose.Text = "关闭";
            btnClose.AccessibleName = "关闭";
            btnClose.Font = new Font("Microsoft YaHei", 12F);
            btnClose.Size = new Size(110, 40);
            btnClose.DialogResult = DialogResult.Cancel;
            btnClose.Location = new Point(Pad + w - 110, Pad + 30 + h + 12);
            Controls.Add(btnClose);

            ClientSize = new Size(w + Pad * 2, Pad + 30 + h + 12 + 40 + Pad);
            CancelButton = btnClose;

            Shown += delegate { txtNote.Focus(); };
        }
    }
}
