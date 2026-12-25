using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CodexCliProfileManager
{
    internal enum UpdatePromptChoice
    {
        Later,
        SkipVersion,
        OpenReleasePage,
        InstalledAndRestarting
    }

    /// <summary>顶栏等高抗锯齿圆角胶囊控件（用于版本号、检查更新/已是最新、可更新提示与主题切换）。</summary>
    internal sealed class RoundedPillButton : Control
    {
        private Color normalBack;
        private Color hoverBack;
        private Color pressBack;
        private Color textColor;
        private Color borderColor;
        private bool clickable;
        private bool hovered;
        private bool pressed;

        public RoundedPillButton(string text, Color back, Color fore, bool isClickable = true, Color? border = null)
        {
            Text = text;
            clickable = isClickable;
            SetColors(back, fore, border ?? Color.Empty);
            Font = new Font("Microsoft YaHei UI", 8.75F, isClickable ? FontStyle.Regular : FontStyle.Bold);
            Cursor = isClickable ? Cursors.Hand : Cursors.Default;
            TabStop = isClickable;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Size = new Size(88, 27);
        }

        public bool Clickable
        {
            get { return clickable; }
            set
            {
                clickable = value;
                Cursor = clickable && Enabled ? Cursors.Hand : Cursors.Default;
                TabStop = clickable;
                Invalidate();
            }
        }

        public void SetColors(Color back, Color fore, Color border)
        {
            normalBack = back;
            hoverBack = Blend(back, fore, 0.10F);
            pressBack = Blend(back, fore, 0.18F);
            textColor = fore;
            borderColor = border;
            Invalidate();
        }

        public void FitContentWidth(int horizontalPaddingPx, int minWidthPx)
        {
            int textWidth = TextRenderer.MeasureText(Text ?? "", Font).Width;
            Width = Math.Max(minWidthPx, textWidth + horizontalPaddingPx * 2);
        }

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            if (!clickable) return;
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
            if (clickable && e.Button == MouseButtons.Left)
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

        protected override void OnClick(EventArgs e)
        {
            if (!clickable) return;
            base.OnClick(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            var rect = new RectangleF(0.5F, 0.5F, Math.Max(2F, Width - 1.5F), Math.Max(2F, Height - 1.5F));
            float diameter = Math.Max(4F, rect.Height);
            Color fill = !Enabled
                ? Blend(normalBack, Color.Gray, 0.25F)
                : (!clickable ? normalBack : (pressed ? pressBack : (hovered ? hoverBack : normalBack)));
            Color ink = !Enabled ? Blend(textColor, Color.Gray, 0.45F) : textColor;

            using (var path = CreatePillPath(rect, diameter))
            {
                using (var brush = new SolidBrush(fill))
                    g.FillPath(brush, path);
                if (borderColor != Color.Empty && borderColor.A > 0)
                {
                    using (var pen = new Pen(borderColor, 1F))
                        g.DrawPath(pen, path);
                }
            }

            TextRenderer.DrawText(g, Text, Font, ClientRectangle, ink,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }

        private static Color Blend(Color a, Color b, float amount)
        {
            float t = Math.Max(0F, Math.Min(1F, amount));
            int r = (int)Math.Round(a.R + (b.R - a.R) * t);
            int g = (int)Math.Round(a.G + (b.G - a.G) * t);
            int bl = (int)Math.Round(a.B + (b.B - a.B) * t);
            return Color.FromArgb(a.A, Math.Max(0, Math.Min(255, r)),
                Math.Max(0, Math.Min(255, g)), Math.Max(0, Math.Min(255, bl)));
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

    /// <summary>
    /// 无声自定义更新弹窗（对齐 JMComic Downloader GUI v2.1.0）：
    /// 展示版本号、安装包体积、发布日期、轻量 Markdown 渲染更新说明，
    /// 并支持弹窗内后台流式下载、实时网速显示、「取消更新」与「跳过此版本」。
    /// </summary>
    internal sealed class UpdateConfirmDialog : Form
    {
        private readonly ReleaseInfo release;
        private readonly string currentExePath;
        private readonly ThemePalette palette;

        private readonly Label lblProgressStage;
        private readonly Label lblProgressSpeed;
        private readonly Panel progressTrack;
        private readonly Panel progressFill;
        private readonly Panel progressArea;
        private readonly Button btnUpdate;
        private readonly Button btnCancelDownload;
        private readonly Button btnSkipVersion;
        private readonly Button btnOpenPage;
        private readonly Button btnLater;

        private CancellationTokenSource downloadCts;
        private bool downloading;
        private float currentFraction;

        public UpdatePromptChoice Choice { get; private set; }
        public string PreparedExePath { get; private set; }
        public Exception DownloadError { get; private set; }

        private UpdateConfirmDialog(ReleaseInfo release, string currentVersionText,
            bool canAutoReplace, string extraNotice, string currentExePath, ThemePalette palette)
        {
            this.release = release;
            this.currentExePath = currentExePath;
            this.palette = palette ?? ThemePalette.Light;

            Choice = UpdatePromptChoice.Later;
            Text = "发现新版本 " + release.DisplayTag;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;
            BackColor = this.palette.Surface;
            ForeColor = this.palette.Ink;
            Font = new Font("Microsoft YaHei UI", 9F);
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(540, 446);

            WinTheme.ApplyWindowFrameDarkMode(Handle, this.palette.IsDark);

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 6,
                Padding = new Padding(20, 16, 20, 14),
                BackColor = this.palette.Surface
            };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var heading = new Label
            {
                Text = "发现新版本 " + release.DisplayTag,
                Font = new Font("Microsoft YaHei UI", 12.5F, FontStyle.Bold),
                ForeColor = this.palette.Accent,
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 4)
            };
            root.Controls.Add(heading, 0, 0);

            var metaParts = new List<string>();
            metaParts.Add("当前 " + currentVersionText + " → 最新 " + release.DisplayTag);
            if (release.AssetSize > 0)
            {
                double mb = release.AssetSize / (1024.0 * 1024.0);
                metaParts.Add(mb >= 0.1
                    ? "安装包 " + mb.ToString("0.0", CultureInfo.InvariantCulture) + " MB"
                    : "安装包 " + Math.Max(1, release.AssetSize / 1024) + " KB");
            }
            if (!String.IsNullOrWhiteSpace(release.PublishedDate))
                metaParts.Add("发布于 " + release.PublishedDate);
            metaParts.Add("SHA-256 强制校验");

            var versionLine = new Label
            {
                Text = String.Join("  ·  ", metaParts.ToArray()),
                ForeColor = this.palette.Muted,
                AutoSize = true,
                Margin = new Padding(0, 0, 0, 10)
            };
            root.Controls.Add(versionLine, 0, 1);

            bool hasWarning = !String.IsNullOrEmpty(extraNotice);
            var banner = new Panel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                BackColor = hasWarning ? this.palette.WarningSurface : this.palette.AccentSurface,
                Padding = new Padding(10, 8, 10, 8),
                Margin = new Padding(0, 0, 0, 10)
            };
            var bannerText = new Label
            {
                Text = hasWarning
                    ? extraNotice
                    : "点击「立即后台更新」将流式下载并强制校验 SHA-256 完整性，无黑框安全替换并自动重启（全部 Profile、配置与 DPAPI 加密密钥原样保留）。",
                AutoSize = true,
                MaximumSize = new Size(476, 0),
                ForeColor = hasWarning ? this.palette.WarningInk : this.palette.Ink
            };
            banner.Controls.Add(bannerText);
            root.Controls.Add(banner, 0, 2);

            var notesBox = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = this.palette.InputReadOnlyBack,
                ForeColor = this.palette.Ink,
                Margin = new Padding(0, 0, 0, 10),
                Text = FormatReleaseNotesMarkdown(release.ReleaseNotes)
            };
            notesBox.SelectionStart = 0;
            notesBox.SelectionLength = 0;
            root.Controls.Add(notesBox, 0, 3);

            // 下载进度与网速区（点击「立即后台更新」后内联展开）
            progressArea = new Panel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                Visible = false,
                Margin = new Padding(0, 0, 0, 10),
                BackColor = this.palette.Surface
            };
            var progressLayout = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                ColumnCount = 2,
                RowCount = 2,
                Margin = Padding.Empty
            };
            progressLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            progressLayout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            progressLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            progressLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            lblProgressStage = new Label
            {
                Text = "正在连接 GitHub…",
                AutoSize = true,
                ForeColor = this.palette.Ink,
                Margin = new Padding(0, 0, 0, 5)
            };
            lblProgressSpeed = new Label
            {
                Text = "",
                AutoSize = true,
                ForeColor = this.palette.Accent,
                Anchor = AnchorStyles.Right,
                Margin = new Padding(8, 0, 0, 5)
            };
            progressTrack = new Panel
            {
                Dock = DockStyle.Top,
                Height = 8,
                BackColor = this.palette.NeutralSurface,
                Margin = Padding.Empty
            };
            progressFill = new Panel
            {
                Dock = DockStyle.Left,
                Width = 0,
                BackColor = this.palette.Accent
            };
            progressTrack.Controls.Add(progressFill);
            progressTrack.Resize += delegate { SyncProgressFillWidth(); };

            progressLayout.Controls.Add(lblProgressStage, 0, 0);
            progressLayout.Controls.Add(lblProgressSpeed, 1, 0);
            progressLayout.Controls.Add(progressTrack, 0, 1);
            progressLayout.SetColumnSpan(progressTrack, 2);
            progressArea.Controls.Add(progressLayout);
            root.Controls.Add(progressArea, 0, 4);

            // 底部操作栏：左侧「跳过此版本」，右侧主次操作按钮
            var footer = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                ColumnCount = 2,
                RowCount = 1,
                Margin = Padding.Empty,
                Padding = new Padding(0, 2, 0, 0)
            };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));

            btnSkipVersion = MakeDialogButton("跳过此版本", this.palette.NeutralSurface, this.palette.Muted, 98);
            btnSkipVersion.Margin = new Padding(0, 0, 8, 0);
            var tip = new ToolTip();
            tip.SetToolTip(btnSkipVersion, "下次启动静默检查不再提示此版本（手动点击「检查更新」仍可随时查看）");
            btnSkipVersion.Click += delegate
            {
                if (downloading) return;
                Choice = UpdatePromptChoice.SkipVersion;
                DialogResult = DialogResult.Cancel;
                Close();
            };

            var rightButtons = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false,
                Margin = Padding.Empty
            };

            btnUpdate = MakeDialogButton("立即后台更新", this.palette.Accent, Color.White, 126);
            btnUpdate.Enabled = canAutoReplace;
            if (!canAutoReplace)
            {
                btnUpdate.BackColor = this.palette.DisabledSurface;
                btnUpdate.ForeColor = this.palette.DisabledInk;
            }
            btnUpdate.Click += delegate { StartInModalDownloadAsync(); };

            btnCancelDownload = MakeDialogButton("取消更新", this.palette.WarningSurface, this.palette.WarningInk, 96);
            btnCancelDownload.Visible = false;
            btnCancelDownload.Click += delegate { CancelInModalDownload(); };

            btnOpenPage = MakeDialogButton("打开发布页", this.palette.AccentSurface, this.palette.Accent, 104);
            btnOpenPage.Click += delegate
            {
                if (downloading) return;
                Choice = UpdatePromptChoice.OpenReleasePage;
                DialogResult = DialogResult.OK;
                Close();
            };

            btnLater = MakeDialogButton("稍后再说", this.palette.NeutralSurface, this.palette.Ink, 86);
            btnLater.Click += delegate
            {
                if (downloading) return;
                Choice = UpdatePromptChoice.Later;
                DialogResult = DialogResult.Cancel;
                Close();
            };

            rightButtons.Controls.Add(btnUpdate);
            rightButtons.Controls.Add(btnCancelDownload);
            rightButtons.Controls.Add(btnOpenPage);
            rightButtons.Controls.Add(btnLater);

            footer.Controls.Add(btnSkipVersion, 0, 0);
            footer.Controls.Add(rightButtons, 1, 0);
            root.Controls.Add(footer, 0, 5);

            AcceptButton = canAutoReplace ? btnUpdate : btnOpenPage;
            CancelButton = btnLater;
            Controls.Add(root);

            FormClosing += delegate(object sender, FormClosingEventArgs e)
            {
                if (downloading && e.CloseReason == CloseReason.UserClosing)
                {
                    e.Cancel = true;
                    CancelInModalDownload();
                }
            };
        }

        private void SyncProgressFillWidth()
        {
            if (progressTrack == null || progressFill == null) return;
            int w = (int)Math.Round(progressTrack.ClientSize.Width * Math.Max(0.04F, Math.Min(1F, currentFraction)));
            progressFill.Width = Math.Max(0, Math.Min(progressTrack.ClientSize.Width, w));
        }

        private async void StartInModalDownloadAsync()
        {
            if (downloading) return;
            downloading = true;
            DownloadError = null;
            PreparedExePath = null;
            currentFraction = 0.04F;
            progressArea.Visible = true;
            SyncProgressFillWidth();

            btnUpdate.Visible = false;
            btnOpenPage.Enabled = false;
            btnLater.Enabled = false;
            btnSkipVersion.Enabled = false;
            btnCancelDownload.Enabled = true;
            btnCancelDownload.Text = "取消更新";
            btnCancelDownload.Visible = true;

            downloadCts = new CancellationTokenSource();
            CancellationToken token = downloadCts.Token;

            try
            {
                string prepared = await Task.Run(delegate
                {
                    return AppUpdater.DownloadAndPrepareExecutable(release, 30000, token, OnDownloadProgressFromWorker);
                }, token);

                if (IsDisposed) return;
                lblProgressStage.Text = "校验通过，正在安全替换程序并重启…";
                lblProgressSpeed.Text = "100%";
                currentFraction = 1.0F;
                SyncProgressFillWidth();
                Refresh();

                AppUpdater.ReplaceExecutableInPlace(currentExePath, prepared);
                PreparedExePath = prepared;
                downloading = false;
                Choice = UpdatePromptChoice.InstalledAndRestarting;
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (OperationCanceledException)
            {
                downloading = false;
                if (IsDisposed) return;
                lblProgressStage.Text = "已取消本次更新下载。";
                lblProgressSpeed.Text = "";
                RestoreIdleButtons();
            }
            catch (Exception ex)
            {
                downloading = false;
                DownloadError = ex;
                if (IsDisposed) return;
                DialogResult = DialogResult.Abort;
                Close();
            }
            finally
            {
                if (downloadCts != null)
                {
                    downloadCts.Dispose();
                    downloadCts = null;
                }
            }
        }

        private void OnDownloadProgressFromWorker(UpdateDownloadProgress p)
        {
            if (IsDisposed || p == null) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action<UpdateDownloadProgress>(OnDownloadProgressFromWorker), p); }
                catch { }
                return;
            }

            lblProgressStage.Text = p.Stage;
            if (p.TotalBytes > 0)
            {
                currentFraction = (float)p.ReceivedBytes / (float)p.TotalBytes;
            }
            else if (p.ReceivedBytes > 0)
            {
                currentFraction = Math.Min(0.85F, 0.1F + (p.ReceivedBytes / (1024F * 1024F)) * 0.12F);
            }
            SyncProgressFillWidth();

            if (p.SpeedMegabytesPerSec >= 0.05)
            {
                lblProgressSpeed.Text = p.SpeedMegabytesPerSec.ToString("0.00", CultureInfo.InvariantCulture) + " MB/s";
            }
            else if (p.ReceivedBytes > 0 && p.SpeedMegabytesPerSec > 0.001)
            {
                lblProgressSpeed.Text = (p.SpeedMegabytesPerSec * 1024.0).ToString("0", CultureInfo.InvariantCulture) + " KB/s";
            }
            else
            {
                lblProgressSpeed.Text = "";
            }
        }

        private void CancelInModalDownload()
        {
            if (downloadCts == null) return;
            btnCancelDownload.Enabled = false;
            btnCancelDownload.Text = "取消中…";
            lblProgressStage.Text = "正在取消下载并清理临时文件…";
            try { downloadCts.Cancel(); }
            catch { }
        }

        private void RestoreIdleButtons()
        {
            btnCancelDownload.Visible = false;
            btnUpdate.Visible = true;
            btnOpenPage.Enabled = true;
            btnLater.Enabled = true;
            btnSkipVersion.Enabled = true;
        }

        /// <summary>
        /// 将 GitHub Release Markdown 清洗为清爽易读的中文排版（去掉裸 ### / ** / 反引号，统一圆点列表）。
        /// </summary>
        internal static string FormatReleaseNotesMarkdown(string rawMarkdown)
        {
            if (String.IsNullOrWhiteSpace(rawMarkdown))
                return "该版本未填写更新说明，可点击「打开发布页」查看完整发布记录。";

            string normalized = rawMarkdown.Replace("\r\n", "\n").Replace("\r", "\n");
            string[] lines = normalized.Split('\n');
            var sb = new StringBuilder();
            bool inCodeBlock = false;
            bool previousBlank = true;

            foreach (string rawLine in lines)
            {
                string trimmed = rawLine.Trim();
                if (trimmed.StartsWith("```", StringComparison.Ordinal))
                {
                    inCodeBlock = !inCodeBlock;
                    continue;
                }

                if (inCodeBlock)
                {
                    sb.Append("  ").Append(rawLine).Append("\r\n");
                    previousBlank = false;
                    continue;
                }

                if (trimmed.Length == 0 || trimmed == "---" || trimmed == "***")
                {
                    if (!previousBlank)
                    {
                        sb.Append("\r\n");
                        previousBlank = true;
                    }
                    continue;
                }

                if (trimmed.StartsWith("#", StringComparison.Ordinal))
                {
                    int hashes = 0;
                    while (hashes < trimmed.Length && trimmed[hashes] == '#') hashes++;
                    string title = StripInlineMarkdown(trimmed.Substring(hashes).Trim());
                    if (!previousBlank && sb.Length > 0) sb.Append("\r\n");
                    sb.Append("【").Append(title).Append("】\r\n");
                    previousBlank = false;
                    continue;
                }

                if (trimmed.StartsWith("- ", StringComparison.Ordinal) ||
                    trimmed.StartsWith("* ", StringComparison.Ordinal))
                {
                    int indentSpaces = 0;
                    while (indentSpaces < rawLine.Length && rawLine[indentSpaces] == ' ') indentSpaces++;
                    string bullet = indentSpaces >= 2 ? "    ◦ " : "  • ";
                    sb.Append(bullet).Append(StripInlineMarkdown(trimmed.Substring(2).Trim())).Append("\r\n");
                    previousBlank = false;
                    continue;
                }

                if (trimmed.StartsWith("> ", StringComparison.Ordinal) || trimmed == ">")
                {
                    string quoteText = trimmed.Length > 2 ? StripInlineMarkdown(trimmed.Substring(2).Trim()) : "";
                    if (quoteText.Length > 0)
                    {
                        sb.Append("  │ ").Append(quoteText).Append("\r\n");
                        previousBlank = false;
                    }
                    continue;
                }

                sb.Append(StripInlineMarkdown(trimmed)).Append("\r\n");
                previousBlank = false;
            }

            return sb.ToString().Trim();
        }

        private static string StripInlineMarkdown(string text)
        {
            if (String.IsNullOrEmpty(text)) return "";
            string s = Regex.Replace(text, @"\[([^\]]+)\]\(([^)]+)\)", "$1 ($2)");
            s = s.Replace("**", "").Replace("`", "");
            return s;
        }

        public static UpdateConfirmDialog CreateDialog(ReleaseInfo release,
            string currentVersionText, bool canAutoReplace, string extraNotice,
            string currentExePath, ThemePalette palette)
        {
            return new UpdateConfirmDialog(release, currentVersionText, canAutoReplace,
                extraNotice, currentExePath, palette);
        }

        internal static Button MakeDialogButton(string text, Color back, Color fore, int width)
        {
            var button = new Button
            {
                Text = text,
                AutoSize = true,
                MinimumSize = new Size(width, 32),
                Height = 32,
                Padding = new Padding(10, 0, 10, 0),
                FlatStyle = FlatStyle.Flat,
                BackColor = back,
                ForeColor = fore,
                Margin = new Padding(8, 0, 0, 0),
                Cursor = Cursors.Hand
            };
            button.FlatAppearance.BorderSize = 0;
            button.FlatAppearance.MouseOverBackColor = ControlPaint.Light(back, 0.18F);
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
        public bool OpenReleasePageRequested { get; private set; }

        private SilentUpdateFallbackDialog(string title, string headline, string detail, ThemePalette palette)
        {
            ThemePalette p = palette ?? ThemePalette.Light;
            Text = title;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;
            BackColor = p.Surface;
            ForeColor = p.Ink;
            Font = new Font("Microsoft YaHei UI", 9F);
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(468, 224);

            WinTheme.ApplyWindowFrameDarkMode(Handle, p.IsDark);

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 3,
                Padding = new Padding(18, 16, 18, 14),
                BackColor = p.Surface
            };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var lblHeadline = new Label
            {
                Text = headline,
                Font = new Font("Microsoft YaHei UI", 10.5F, FontStyle.Bold),
                ForeColor = p.Ink,
                AutoSize = true,
                MaximumSize = new Size(426, 0),
                Margin = new Padding(0, 0, 0, 8)
            };
            root.Controls.Add(lblHeadline, 0, 0);

            var lblDetail = new Label
            {
                Text = detail,
                ForeColor = p.Muted,
                AutoSize = true,
                MaximumSize = new Size(426, 0),
                Margin = new Padding(0, 0, 0, 10)
            };
            root.Controls.Add(lblDetail, 0, 1);

            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false,
                Margin = Padding.Empty
            };

            var btnOpen = UpdateConfirmDialog.MakeDialogButton("打开 Release 页面", p.Accent, Color.White, 138);
            btnOpen.Click += delegate
            {
                OpenReleasePageRequested = true;
                DialogResult = DialogResult.OK;
                Close();
            };

            var btnClose = UpdateConfirmDialog.MakeDialogButton("关闭", p.NeutralSurface, p.Ink, 76);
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

        public static bool ShowFallback(IWin32Window owner, string title, string headline,
            string detail, ThemePalette palette = null)
        {
            using (var dialog = new SilentUpdateFallbackDialog(title, headline, detail, palette))
            {
                dialog.ShowDialog(owner);
                return dialog.OpenReleasePageRequested;
            }
        }
    }
}
