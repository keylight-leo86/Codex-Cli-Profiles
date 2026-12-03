using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace CodexCliProfileManager
{
    internal enum UpdatePromptChoice
    {
        Later,
        DownloadAndRestart,
        OpenReleasePage
    }

    /// <summary>顶栏版本号旁边的抗锯齿圆角胶囊按钮（用于「可更新」提示）。</summary>
    internal sealed class RoundedPillButton : Control
    {
        private readonly Color normalBack;
        private readonly Color hoverBack;
        private readonly Color pressBack;
        private readonly Color textColor;
        private bool hovered;
        private bool pressed;

        public RoundedPillButton(string text, Color back, Color fore)
        {
            Text = text;
            normalBack = back;
            hoverBack = ControlPaint.Light(back, 0.14F);
            pressBack = ControlPaint.Dark(back, 0.08F);
            textColor = fore;
            Font = new Font("Microsoft YaHei UI", 8.5F, FontStyle.Bold);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Size = new Size(88, 26);
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            hovered = true;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hovered = false;
            pressed = false;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left)
            {
                pressed = true;
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            pressed = false;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            var rect = new RectangleF(0.5F, 0.5F, Width - 1.5F, Height - 1.5F);
            float diameter = Math.Max(4F, rect.Height);
            Color fill = !Enabled
                ? Color.FromArgb(224, 232, 235)
                : pressed ? pressBack : hovered ? hoverBack : normalBack;
            Color ink = !Enabled ? Color.FromArgb(145, 160, 167) : textColor;

            using (var path = CreatePillPath(rect, diameter))
            using (var brush = new SolidBrush(fill))
            {
                g.FillPath(brush, path);
            }

            TextRenderer.DrawText(g, Text, Font, ClientRectangle, ink,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }

        private static GraphicsPath CreatePillPath(RectangleF rect, float diameter)
        {
            var path = new GraphicsPath();
            float r = Math.Min(diameter, rect.Width);
            path.AddArc(rect.X, rect.Y, r, rect.Height, 90, 180);
            path.AddArc(rect.Right - r, rect.Y, r, rect.Height, 270, 180);
            path.CloseFigure();
            return path;
        }
    }

    /// <summary>无声自定义更新确认弹窗：展示版本变化、更新说明，并提示完成后自动重启应用。</summary>
    internal sealed class UpdateConfirmDialog : Form
    {
        private static readonly Color Ink = Color.FromArgb(24, 39, 45);
        private static readonly Color Muted = Color.FromArgb(80, 99, 108);
        private static readonly Color Accent = Color.FromArgb(0, 105, 97);
        private static readonly Color AccentSurface = Color.FromArgb(230, 245, 241);
        private static readonly Color NeutralSurface = Color.FromArgb(236, 241, 244);
        private static readonly Color WarningSurface = Color.FromArgb(255, 242, 224);
        private static readonly Color WarningInk = Color.FromArgb(130, 62, 14);

        public UpdatePromptChoice Choice { get; private set; }

        private UpdateConfirmDialog(ReleaseInfo release, string currentVersionText,
            bool canAutoReplace, string extraNotice)
        {
            Choice = UpdatePromptChoice.Later;
            Text = "发现新版本";
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;
            BackColor = Color.White;
            ForeColor = Ink;
            Font = new Font("Microsoft YaHei UI", 9F);
            ClientSize = new Size(500, 386);

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5,
                Padding = new Padding(18, 16, 18, 14)
            };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 42F));

            var heading = new Label
            {
                Text = "发现可用更新：" + release.DisplayTag,
                Font = new Font("Microsoft YaHei UI", 12F, FontStyle.Bold),
                ForeColor = Accent, AutoSize = true, Margin = new Padding(0, 0, 0, 4)
            };
            root.Controls.Add(heading, 0, 0);

            var versionLine = new Label
            {
                Text = "当前版本：" + currentVersionText + "   →   最新版本：" + release.DisplayTag,
                ForeColor = Muted, AutoSize = true, Margin = new Padding(0, 0, 0, 10)
            };
            root.Controls.Add(versionLine, 0, 1);

            bool hasWarning = !String.IsNullOrEmpty(extraNotice);
            var banner = new Panel
            {
                Dock = DockStyle.Top, AutoSize = true,
                BackColor = hasWarning ? WarningSurface : AccentSurface,
                Padding = new Padding(10, 8, 10, 8),
                Margin = new Padding(0, 0, 0, 10)
            };
            var bannerText = new Label
            {
                Text = hasWarning
                    ? extraNotice
                    : "点击「立即后台更新」后，程序会在后台下载并校验安装包，随后无黑框安全替换可执行文件并自动重启应用（您的 Profile、配置与加密 Key 均不受影响）。",
                AutoSize = true, MaximumSize = new Size(440, 0),
                ForeColor = hasWarning ? WarningInk : Ink
            };
            banner.Controls.Add(bannerText);
            root.Controls.Add(banner, 0, 2);

            var notesBox = new TextBox
            {
                Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
                ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.FixedSingle,
                BackColor = Color.FromArgb(248, 250, 251), ForeColor = Ink,
                Margin = new Padding(0, 0, 0, 10),
                Text = String.IsNullOrWhiteSpace(release.ReleaseNotes)
                    ? "该版本未填写更新说明，可点击「打开发布页」查看完整发布记录。"
                    : release.ReleaseNotes.Replace("\r\n", "\n").Replace("\n", "\r\n")
            };
            root.Controls.Add(notesBox, 0, 3);

            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false, Margin = Padding.Empty, Padding = new Padding(0, 4, 0, 0)
            };

            var btnUpdate = MakeDialogButton("立即后台更新", Accent, Color.White, 124);
            btnUpdate.Enabled = canAutoReplace;
            if (!canAutoReplace)
            {
                btnUpdate.BackColor = Color.FromArgb(233, 238, 240);
                btnUpdate.ForeColor = Color.FromArgb(152, 166, 173);
            }
            btnUpdate.Click += delegate
            {
                Choice = UpdatePromptChoice.DownloadAndRestart;
                DialogResult = DialogResult.OK;
                Close();
            };

            var btnOpenPage = MakeDialogButton("打开发布页", AccentSurface, Accent, 104);
            btnOpenPage.Click += delegate
            {
                Choice = UpdatePromptChoice.OpenReleasePage;
                DialogResult = DialogResult.OK;
                Close();
            };

            var btnLater = MakeDialogButton("稍后再说", NeutralSurface, Ink, 86);
            btnLater.Click += delegate
            {
                Choice = UpdatePromptChoice.Later;
                DialogResult = DialogResult.Cancel;
                Close();
            };

            buttons.Controls.Add(btnUpdate);
            buttons.Controls.Add(btnOpenPage);
            buttons.Controls.Add(btnLater);
            root.Controls.Add(buttons, 0, 4);

            AcceptButton = canAutoReplace ? btnUpdate : btnOpenPage;
            CancelButton = btnLater;
            Controls.Add(root);
        }

        public static UpdatePromptChoice ShowPrompt(IWin32Window owner, ReleaseInfo release,
            string currentVersionText, bool canAutoReplace, string extraNotice)
        {
            using (var dialog = new UpdateConfirmDialog(release, currentVersionText, canAutoReplace, extraNotice))
            {
                dialog.ShowDialog(owner);
                return dialog.Choice;
            }
        }

        internal static Button MakeDialogButton(string text, Color back, Color fore, int width)
        {
            var button = new Button
            {
                Text = text, Width = width, Height = 32,
                FlatStyle = FlatStyle.Flat, BackColor = back, ForeColor = fore,
                Margin = new Padding(8, 0, 0, 0), Cursor = Cursors.Hand
            };
            button.FlatAppearance.BorderSize = 0;
            button.FlatAppearance.MouseOverBackColor = ControlPaint.Light(back, 0.22F);
            button.FlatAppearance.MouseDownBackColor = ControlPaint.Dark(back, 0.06F);
            return button;
        }
    }

    /// <summary>
    /// 完全无声的友好提示弹窗（不触发系统 MessageBox 叮咚提示音），
    /// 用于直连 GitHub 超时、限流或网络异常时提供一键打开 Release 页的兜底入口。
    /// </summary>
    internal sealed class SilentUpdateFallbackDialog : Form
    {
        private static readonly Color Ink = Color.FromArgb(24, 39, 45);
        private static readonly Color Muted = Color.FromArgb(80, 99, 108);
        private static readonly Color Accent = Color.FromArgb(0, 105, 97);
        private static readonly Color NeutralSurface = Color.FromArgb(236, 241, 244);

        public bool OpenReleasePageRequested { get; private set; }

        private SilentUpdateFallbackDialog(string title, string headline, string detail)
        {
            Text = title;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;
            BackColor = Color.White;
            ForeColor = Ink;
            Font = new Font("Microsoft YaHei UI", 9F);
            ClientSize = new Size(456, 212);

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3,
                Padding = new Padding(18, 16, 18, 14)
            };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 40F));

            var lblHeadline = new Label
            {
                Text = headline,
                Font = new Font("Microsoft YaHei UI", 10.5F, FontStyle.Bold),
                ForeColor = Ink, AutoSize = true, MaximumSize = new Size(420, 0),
                Margin = new Padding(0, 0, 0, 8)
            };
            root.Controls.Add(lblHeadline, 0, 0);

            var lblDetail = new Label
            {
                Text = detail,
                ForeColor = Muted, AutoSize = true, MaximumSize = new Size(420, 0),
                Margin = new Padding(0, 0, 0, 10)
            };
            root.Controls.Add(lblDetail, 0, 1);

            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false, Margin = Padding.Empty
            };

            var btnOpen = UpdateConfirmDialog.MakeDialogButton("打开 Release 页面", Accent, Color.White, 138);
            btnOpen.Click += delegate
            {
                OpenReleasePageRequested = true;
                DialogResult = DialogResult.OK;
                Close();
            };

            var btnClose = UpdateConfirmDialog.MakeDialogButton("关闭", NeutralSurface, Ink, 76);
            btnClose.Click += delegate
            {
                OpenReleasePageRequested = false;
                DialogResult = DialogResult.Cancel;
                Close();
            };

            buttons.Controls.Add(btnOpen);
            buttons.Controls.Add(btnClose);
            root.Controls.Add(buttons, 0, 2);

            AcceptButton = btnOpen;
            CancelButton = btnClose;
            Controls.Add(root);
        }

        public static bool ShowFallback(IWin32Window owner, string title, string headline, string detail)
        {
            using (var dialog = new SilentUpdateFallbackDialog(title, headline, detail))
            {
                dialog.ShowDialog(owner);
                return dialog.OpenReleasePageRequested;
            }
        }
    }
}
