using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CodexCliProfileManager
{
    internal sealed partial class MainForm
    {
        // ---------- 会话管理页 ----------

        private TabPage BuildSessionsTab()
        {
            var page = MakePage("会话管理");
            Color neutralBack = NeutralSurface;
            Color neutralFore = Ink;

            lvSessions = new ListView();
            lvSessions.Dock = DockStyle.Fill;
            lvSessions.View = View.Details;
            lvSessions.FullRowSelect = true;
            lvSessions.MultiSelect = false;
            lvSessions.HideSelection = false;
            lvSessions.ShowItemToolTips = true;
            lvSessions.BorderStyle = BorderStyle.FixedSingle;
            lvSessions.Columns.Add("名称", 220);
            lvSessions.Columns.Add("时间", 136);
            lvSessions.Columns.Add("提供商", 120);
            lvSessions.Columns.Add("工作目录", 260);
            lvSessions.Columns.Add("会话 ID", 90);
            lvSessions.SelectedIndexChanged += delegate { UpdateSessionActionButtons(); };
            lvSessions.DoubleClick += delegate { LaunchSelectedSession(false); };
            lvSessions.Resize += delegate { FitSessionColumns(); };

            var buttons = new FlowLayoutPanel();
            buttons.Dock = DockStyle.Bottom;
            buttons.AutoSize = true;
            buttons.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            buttons.WrapContents = true;
            buttons.FlowDirection = FlowDirection.LeftToRight;
            buttons.Padding = new Padding(0, 8, 0, 0);

            btnRefreshSessions = MakeButton("刷新", neutralBack, neutralFore, 70);
            btnRefreshSessions.Click += delegate { RefreshSessions(); };
            btnResumeSession = MakeButton("继续会话", Accent, Color.White, 96);
            btnResumeSession.Click += delegate { LaunchSelectedSession(false); };
            btnResumeLast = MakeButton("继续最近", AccentSurface, Accent, 96);
            btnResumeLast.Click += delegate { ResumeLastSession(); };
            btnForkSession = MakeButton("分支继续", neutralBack, neutralFore, 96);
            btnForkSession.Click += delegate { LaunchSelectedSession(true); };
            btnRenameSession = MakeButton("重命名", neutralBack, neutralFore, 80);
            btnRenameSession.Click += delegate { RenameSelectedSession(); };
            btnArchiveSession = MakeButton("归档", neutralBack, neutralFore, 70);
            btnArchiveSession.Click += delegate { ArchiveSelectedSessionAsync(); };
            btnDeleteSession = MakeButton("彻底删除", neutralBack, WarningInk, 90);
            btnDeleteSession.Click += delegate { DeleteSelectedSessionAsync(); };
            btnRevealSession = MakeButton("打开文件位置", neutralBack, neutralFore, 110);
            btnRevealSession.Click += delegate { RevealSelectedSession(); };
            btnCopySessionId = MakeButton("复制会话 ID", neutralBack, neutralFore, 100);
            btnCopySessionId.Click += delegate { CopySelectedSessionId(); };
            btnImportSessions = MakeButton("导入共享库 CLI 会话", neutralBack, neutralFore, 156);
            btnImportSessions.Click += delegate { ImportSharedSessions(); };

            Button[] all = {
                btnRefreshSessions, btnResumeSession, btnResumeLast, btnForkSession, btnRenameSession,
                btnArchiveSession, btnDeleteSession, btnRevealSession, btnCopySessionId, btnImportSessions
            };
            foreach (Button button in all)
            {
                button.Margin = new Padding(0, 0, 8, 6);
                buttons.Controls.Add(button);
            }

            var tips = new ToolTip();
            tips.SetToolTip(btnResumeSession, "用当前主模型继续该会话（codex resume <ID>，自动切回原工作目录）");
            tips.SetToolTip(btnResumeLast, "按当前「CLI 工作目录」继续最近一次会话（codex resume --last）");
            tips.SetToolTip(btnForkSession, "从该会话分叉出一条新轨迹（codex fork <ID>），原对话不受影响");
            tips.SetToolTip(btnRenameSession, "向 session_index.jsonl 追加新显示名称（不改对话内容）");
            tips.SetToolTip(btnArchiveSession, "隐藏并归档该会话，日后可用 codex unarchive <ID> 恢复");
            tips.SetToolTip(btnDeleteSession, "永久删除该会话（codex delete --force <ID>），不可恢复");
            tips.SetToolTip(btnImportSessions, "把共享库 ~/.codex 里的 CLI 会话复制到当前隔离目录（原文件不动）");

            var filterPanel = new TableLayoutPanel();
            filterPanel.Dock = DockStyle.Top;
            filterPanel.Height = 34;
            filterPanel.ColumnCount = 2;
            filterPanel.RowCount = 1;
            filterPanel.Margin = new Padding(0, 0, 0, 6);
            filterPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 148F));
            filterPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            filterPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            var filterLabel = new Label();
            filterLabel.Text = "筛选（名称/目录/ID）";
            filterLabel.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
            filterLabel.ForeColor = Ink;
            filterLabel.Dock = DockStyle.Fill;
            filterLabel.TextAlign = ContentAlignment.MiddleLeft;
            txtSessionFilter = MakeTextBox("");
            txtSessionFilter.Dock = DockStyle.None;
            txtSessionFilter.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            txtSessionFilter.Margin = new Padding(0, 4, 0, 4);
            txtSessionFilter.TextChanged += delegate { PopulateSessions(); };
            filterPanel.Controls.Add(filterLabel, 0, 0);
            filterPanel.Controls.Add(txtSessionFilter, 1, 0);

            lblSessionsHint = new Label();
            lblSessionsHint.Dock = DockStyle.Top;
            lblSessionsHint.AutoSize = true;
            lblSessionsHint.ForeColor = Muted;
            lblSessionsHint.Padding = new Padding(2, 2, 4, 6);
            page.Resize += delegate
            {
                lblSessionsHint.MaximumSize = new Size(Math.Max(320, page.ClientSize.Width - 28), 0);
            };

            page.Controls.Add(lvSessions);
            page.Controls.Add(buttons);
            page.Controls.Add(filterPanel);
            page.Controls.Add(lblSessionsHint);
            UpdateSessionActionButtons();
            return page;
        }

        private void FitSessionColumns()
        {
            if (lvSessions == null || lvSessions.Columns.Count < 5) return;
            int width = lvSessions.ClientSize.Width - 4;
            if (width <= 520) return;
            lvSessions.Columns[1].Width = 136;
            lvSessions.Columns[2].Width = 116;
            lvSessions.Columns[4].Width = 88;
            int remaining = width - 136 - 116 - 88;
            lvSessions.Columns[0].Width = (int)(remaining * 0.44);
            lvSessions.Columns[3].Width = Math.Max(140, remaining - lvSessions.Columns[0].Width);
        }

        /// <summary>重新读取当前 home 的会话：隔离模式列全部，共享模式只列 CLI（codex-tui）会话。</summary>
        private void RefreshSessions()
        {
            if (lvSessions == null) return;
            UpdateIsolationState();
            try
            {
                loadedSessionsHome = CurrentHome();
                loadedSessions = SessionStore.ListSessions(loadedSessionsHome, !IsolationOn());
            }
            catch (Exception ex)
            {
                loadedSessions = new List<SessionSummary>();
                PopulateSessions();
                lblStatus.Text = "无法列出会话：" + ex.Message;
                return;
            }
            FitSessionColumns();
            PopulateSessions();
        }

        private void PopulateSessions()
        {
            if (lvSessions == null) return;
            string filter = txtSessionFilter == null ? "" : txtSessionFilter.Text.Trim();
            string selectedId = null;
            SessionSummary selected = SelectedSession();
            if (selected != null) selectedId = selected.Id;

            lvSessions.BeginUpdate();
            try
            {
                lvSessions.Items.Clear();
                foreach (SessionSummary session in loadedSessions)
                {
                    if (filter.Length > 0 && !SessionMatches(session, filter)) continue;
                    bool unnamed = String.IsNullOrWhiteSpace(session.Name);
                    var item = new ListViewItem(unnamed ? "（未命名）" : session.Name);
                    item.SubItems.Add(session.TimestampUtc == DateTime.MinValue
                        ? "—" : session.TimestampUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"));
                    item.SubItems.Add(String.IsNullOrEmpty(session.Provider) ? "—" : session.Provider);
                    item.SubItems.Add(session.Cwd ?? "");
                    item.SubItems.Add(SessionStore.ShortId(session.Id));
                    item.ToolTipText = session.Id + "\r\n" + session.FilePath;
                    if (unnamed) item.ForeColor = Muted;
                    item.Tag = session;
                    lvSessions.Items.Add(item);
                    if (selectedId != null && session.Id == selectedId) item.Selected = true;
                }
            }
            finally
            {
                lvSessions.EndUpdate();
            }
            UpdateSessionActionButtons();
            if (!busyOperation)
            {
                lblStatus.Text = (IsolationOn() ? "隔离目录" : "共享库（仅 CLI）") + "共 " +
                    loadedSessions.Count + " 个会话" +
                    (filter.Length > 0 ? "，筛选后显示 " + lvSessions.Items.Count + " 个" : "") + "。";
            }
        }

        private static bool SessionMatches(SessionSummary session, string filter)
        {
            return ContainsIgnoreCase(session.Name, filter) ||
                ContainsIgnoreCase(session.Cwd, filter) ||
                ContainsIgnoreCase(session.Provider, filter) ||
                ContainsIgnoreCase(session.Id, filter);
        }

        private static bool ContainsIgnoreCase(string text, string part)
        {
            return text != null && text.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private SessionSummary SelectedSession()
        {
            if (lvSessions == null || lvSessions.SelectedItems.Count == 0) return null;
            return lvSessions.SelectedItems[0].Tag as SessionSummary;
        }

        private string SessionHomeForAction()
        {
            return String.IsNullOrWhiteSpace(loadedSessionsHome) ? CurrentHome() : loadedSessionsHome;
        }

        private void UpdateSessionActionButtons()
        {
            if (btnResumeSession == null) return;
            bool has = SelectedSession() != null;
            bool interactive = !busyOperation;
            if (btnRefreshSessions != null) btnRefreshSessions.Enabled = interactive;
            if (btnResumeLast != null) btnResumeLast.Enabled = interactive;
            if (btnImportSessions != null) btnImportSessions.Enabled = interactive;
            btnResumeSession.Enabled = interactive && has;
            btnForkSession.Enabled = interactive && has;
            btnRenameSession.Enabled = interactive && has;
            btnArchiveSession.Enabled = interactive && has;
            btnDeleteSession.Enabled = interactive && has;
            btnRevealSession.Enabled = has;
            btnCopySessionId.Enabled = has;
        }

        private static string SessionLabel(SessionSummary session)
        {
            return (String.IsNullOrWhiteSpace(session.Name) ? "（未命名）" : session.Name) +
                "  [" + SessionStore.ShortId(session.Id) + "]";
        }

        /// <summary>隔离 + OpenAI 内置模式且隔离目录还没有登录凭据时的提示（否则为空串）。</summary>
        private static string IsolationLoginHint(AppSettings settings)
        {
            try
            {
                if (!settings.SessionIsolationEnabled || settings.CustomProviderMode) return "";
                string home = CodexHomes.ResolveIsolatedHome(settings.SessionIsolationHome);
                if (File.Exists(Path.Combine(home, "auth.json"))) return "";
                return " 提示：隔离目录尚未登录，请在新窗口中执行 codex login。";
            }
            catch
            {
                return "";
            }
        }

        /// <summary>resume / fork：先保存 Profile（保证当前 home 下存在），再在会话原目录启动。</summary>
        private void LaunchSelectedSession(bool fork)
        {
            if (busyOperation) return;
            SessionSummary session = SelectedSession();
            if (session == null) return;
            if (!SaveProfile(false)) return;
            try
            {
                AppSettings settings = CaptureSettings();
                CodexLauncher.Launch(settings, modelCatalogPath,
                    fork ? CodexLauncher.ForkArguments(session.Id)
                         : CodexLauncher.ResumeArguments(session.Id),
                    session.Cwd);
                string workDir = CodexLauncher.ResolveSessionWorkDir(session.Cwd, settings.WorkDir);
                lblStatus.Text = (fork ? "已分支继续会话：" : "已继续会话：") + SessionLabel(session) +
                    "（权限：" + settings.LaunchPermissions.DisplayName + "，目录：" + workDir + "）" + IsolationLoginHint(settings);
            }
            catch (Exception ex)
            {
                lblStatus.Text = "启动失败：" + ex.Message;
                MessageBox.Show(this, ex.Message, "无法继续会话",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void ResumeLastSession()
        {
            if (busyOperation) return;
            if (!SaveProfile(false)) return;
            try
            {
                AppSettings settings = CaptureSettings();
                CodexLauncher.Launch(settings, modelCatalogPath,
                    CodexLauncher.ResumeLastArguments(), null);
                lblStatus.Text = "已启动最近会话（权限：" + settings.LaunchPermissions.DisplayName +
                    "，目录：" + settings.WorkDir.Trim() + "）" +
                    IsolationLoginHint(settings);
            }
            catch (Exception ex)
            {
                lblStatus.Text = "启动失败：" + ex.Message;
                MessageBox.Show(this, ex.Message, "无法继续最近会话",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void RenameSelectedSession()
        {
            if (busyOperation) return;
            SessionSummary session = SelectedSession();
            if (session == null) return;
            string newName = InputDialog.Show(this, "重命名会话",
                "新名称（写入 session_index.jsonl；codex 自带列表是否同步取决于其版本）：",
                session.Name ?? "");
            if (newName == null) return;
            try
            {
                SessionStore.Rename(SessionHomeForAction(), session.Id, newName);
                RefreshSessions();
                lblStatus.Text = "已重命名会话 " + SessionStore.ShortId(session.Id) + "：" + newName.Trim();
            }
            catch (Exception ex)
            {
                lblStatus.Text = "重命名失败：" + ex.Message;
                MessageBox.Show(this, ex.Message, "无法重命名会话",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        /// <summary>后台异步运行一条可取消的 codex 会话命令；失败时把 codex 原始输出展示给用户。</summary>
        private async Task<bool> RunSessionCommandWithUiAsync(
            Func<CancellationToken, SessionCommandResult> runCommand,
            string actionName, string commandDescription, Button triggerButton)
        {
            CancellationToken token = BeginBackgroundTask(
                "正在" + actionName + "会话…", triggerButton, actionName + "中…");
            bool taskStarted = true;
            try
            {
                SessionCommandResult result = await Task.Run(delegate { return runCommand(token); }, token);
                if (IsDisposed) return false;
                EndBackgroundTask();
                taskStarted = false;
                if (result.ExitCode == 0) return true;
                string output = (result.Output ?? "").Trim();
                if (output.Length > 4000) output = output.Substring(output.Length - 4000);
                lblStatus.Text = actionName + "失败。";
                MessageBox.Show(this,
                    commandDescription + "\r\n\r\n" + (output.Length == 0 ? "（codex 没有输出）" : output),
                    actionName + "失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
            catch (OperationCanceledException)
            {
                if (taskStarted && !IsDisposed) EndBackgroundTask();
                if (!IsDisposed) lblStatus.Text = "已取消" + actionName + "会话。";
                return false;
            }
            catch (Exception ex)
            {
                if (taskStarted && !IsDisposed) EndBackgroundTask();
                if (IsDisposed) return false;
                lblStatus.Text = actionName + "失败：" + ex.Message;
                MessageBox.Show(this, ex.Message, actionName + "失败",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
            finally
            {
                if (taskStarted && !IsDisposed) EndBackgroundTask();
            }
        }

        private async void ArchiveSelectedSessionAsync()
        {
            if (busyOperation) return;
            SessionSummary session = SelectedSession();
            if (session == null) return;
            var answer = MessageBox.Show(this,
                "归档会话 " + SessionLabel(session) + "？\r\n\r\n" +
                "归档后不再出现在列表和 resume 中，可用 codex unarchive " + session.Id + " 恢复。",
                "归档会话", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes) return;

            AppSettings settings = CaptureSettings();
            string targetHome = SessionHomeForAction();
            bool ok = await RunSessionCommandWithUiAsync(delegate(CancellationToken token)
            {
                return CodexLauncher.ArchiveSession(settings, modelCatalogPath, targetHome, session.Id, token);
            }, "归档", "会话 ID：" + session.Id, btnArchiveSession);
            if (!ok || IsDisposed) return;
            RefreshSessions();
            lblStatus.Text = "已归档会话：" + SessionLabel(session);
        }

        private async void DeleteSelectedSessionAsync()
        {
            if (busyOperation) return;
            SessionSummary session = SelectedSession();
            if (session == null) return;
            var first = MessageBox.Show(this,
                "彻底删除会话 " + SessionLabel(session) + "？\r\n\r\n" +
                "工作目录：" + session.Cwd + "\r\n文件：" + session.FilePath + "\r\n\r\n" +
                "删除后无法恢复。如只是想收起，请改用“归档”。",
                "彻底删除会话", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2);
            if (first != DialogResult.Yes) return;
            var second = MessageBox.Show(this,
                "再次确认：永久删除会话 " + session.Id + "？此操作不可撤销。",
                "二次确认", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                MessageBoxDefaultButton.Button2);
            if (second != DialogResult.Yes) return;

            AppSettings settings = CaptureSettings();
            string targetHome = SessionHomeForAction();
            List<string> arguments = CodexLauncher.DeleteArguments(session.Id);
            bool ok = await RunSessionCommandWithUiAsync(delegate(CancellationToken token)
            {
                return CodexLauncher.RunSessionCommand(settings, modelCatalogPath, targetHome, arguments, token);
            }, "删除", "codex " + String.Join(" ", arguments), btnDeleteSession);
            if (IsDisposed) return;
            RefreshSessions();
            if (ok) lblStatus.Text = "已彻底删除会话：" + SessionLabel(session);
        }

        private void RevealSelectedSession()
        {
            SessionSummary session = SelectedSession();
            if (session == null) return;
            try
            {
                Process_StartExplorer("/select," + QuotePath(session.FilePath));
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "无法打开",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void CopySelectedSessionId()
        {
            SessionSummary session = SelectedSession();
            if (session == null) return;
            try
            {
                Clipboard.SetText(session.Id);
                lblStatus.Text = "已复制会话 ID：" + session.Id;
            }
            catch (Exception ex)
            {
                lblStatus.Text = "复制失败：" + ex.Message;
            }
        }

        private void ImportSharedSessions()
        {
            if (busyOperation || !IsolationOn()) return;
            try
            {
                string isolated = CurrentHome();
                CodexHomes.ValidateIsolatedHome(isolated, codexHome);
                var answer = MessageBox.Show(this,
                    "把共享库 " + codexHome + " 中由 CLI 创建的会话复制到隔离目录：\r\n" + isolated + "\r\n\r\n" +
                    "只复制、不移动：~/.codex 中的原会话保持不变，已存在的会话会跳过。是否继续？",
                    "导入共享库 CLI 会话", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (answer != DialogResult.Yes) return;
                SessionImportResult result = SessionStore.ImportCliSessions(codexHome, isolated);
                RefreshSessions();
                string message = "导入完成：新增 " + result.Imported + " 个，已存在跳过 " +
                    result.AlreadyPresent + " 个" +
                    (result.Failed > 0 ? "，失败 " + result.Failed + " 个" : "") + "。";
                lblStatus.Text = message;
                MessageBox.Show(this,
                    message + "\r\n\r\n若 codex 自带的 resume 列表暂未显示导入的会话，可直接在本页选中后“继续会话”。",
                    "导入共享库 CLI 会话", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                lblStatus.Text = "导入失败：" + ex.Message;
                MessageBox.Show(this, ex.Message, "无法导入会话",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}
