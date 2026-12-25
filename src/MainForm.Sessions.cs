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

            lvSessions = new ListView();
            WinTheme.EnableDoubleBuffering(lvSessions);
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
            lvSessions.ColumnClick += delegate(object sender, ColumnClickEventArgs e)
            {
                if (sessionSortColumn == e.Column)
                    sessionSortDescending = !sessionSortDescending;
                else
                {
                    sessionSortColumn = e.Column;
                    sessionSortDescending = (e.Column == 1);
                }
                PopulateSessions();
            };

            var menu = new ContextMenuStrip();
            menu.Items.Add("继续会话", null, delegate { LaunchSelectedSession(false); });
            menu.Items.Add("分支继续（Fork）", null, delegate { LaunchSelectedSession(true); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("重命名会话…", null, delegate { RenameSelectedSession(); });
            menu.Items.Add("复制会话 ID", null, delegate { CopySelectedSessionId(); });
            menu.Items.Add("打开文件位置", null, delegate { RevealSelectedSession(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("归档会话", null, delegate { ArchiveSelectedSessionAsync(); });
            menu.Items.Add("彻底删除会话…", null, delegate { DeleteSelectedSessionAsync(); });
            menu.Opening += delegate(object sender, System.ComponentModel.CancelEventArgs e)
            {
                if (SelectedSession() == null || busyOperation) e.Cancel = true;
            };
            lvSessions.ContextMenuStrip = menu;

            var buttons = new FlowLayoutPanel();
            buttons.Dock = DockStyle.Bottom;
            buttons.AutoSize = true;
            buttons.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            buttons.WrapContents = true;
            buttons.FlowDirection = FlowDirection.LeftToRight;
            buttons.Padding = new Padding(0, 8, 0, 0);

            btnRefreshSessions = MakeThemedButton("刷新", ButtonRole.Neutral, 70, 34);
            btnRefreshSessions.Click += delegate { RefreshSessionsAsync(); };
            btnResumeSession = MakeThemedButton("继续会话", ButtonRole.Primary, 96, 34);
            btnResumeSession.Click += delegate { LaunchSelectedSession(false); };
            btnResumeLast = MakeThemedButton("继续最近", ButtonRole.SoftAccent, 96, 34);
            btnResumeLast.Click += delegate { ResumeLastSession(); };
            btnForkSession = MakeThemedButton("分支继续", ButtonRole.Neutral, 96, 34);
            btnForkSession.Click += delegate { LaunchSelectedSession(true); };
            btnRenameSession = MakeThemedButton("重命名", ButtonRole.Neutral, 80, 34);
            btnRenameSession.Click += delegate { RenameSelectedSession(); };
            btnArchiveSession = MakeThemedButton("归档", ButtonRole.Neutral, 70, 34);
            btnArchiveSession.Click += delegate { ArchiveSelectedSessionAsync(); };
            btnDeleteSession = MakeThemedButton("彻底删除", ButtonRole.Warning, 90, 34);
            btnDeleteSession.Click += delegate { DeleteSelectedSessionAsync(); };
            btnRevealSession = MakeThemedButton("打开文件位置", ButtonRole.Neutral, 110, 34);
            btnRevealSession.Click += delegate { RevealSelectedSession(); };
            btnCopySessionId = MakeThemedButton("复制会话 ID", ButtonRole.Neutral, 100, 34);
            btnCopySessionId.Click += delegate { CopySelectedSessionId(); };
            btnImportSessions = MakeThemedButton("导入共享库 CLI 会话", ButtonRole.Neutral, 156, 34);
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
            filterPanel.AutoSize = true;
            filterPanel.ColumnCount = 3;
            filterPanel.RowCount = 1;
            filterPanel.Margin = new Padding(0, 0, 0, 6);
            filterPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            filterPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            filterPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            filterPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var filterLabel = new Label();
            filterLabel.Text = "筛选（名称/目录/ID）";
            filterLabel.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
            filterLabel.ForeColor = currentPalette.Ink;
            filterLabel.AutoSize = true;
            filterLabel.Padding = new Padding(0, 6, 10, 0);
            filterLabel.Tag = "ink";

            txtSessionFilter = MakeTextBox("");
            txtSessionFilter.Dock = DockStyle.None;
            txtSessionFilter.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            txtSessionFilter.Margin = new Padding(0, 4, 6, 4);
            txtSessionFilter.TextChanged += delegate { PopulateSessions(); };

            var btnClearFilter = MakeThemedButton("清空", ButtonRole.Neutral, 58, 26);
            btnClearFilter.Margin = new Padding(0, 3, 0, 3);
            btnClearFilter.Click += delegate
            {
                txtSessionFilter.Text = "";
                txtSessionFilter.Focus();
            };

            filterPanel.Controls.Add(filterLabel, 0, 0);
            filterPanel.Controls.Add(txtSessionFilter, 1, 0);
            filterPanel.Controls.Add(btnClearFilter, 2, 0);

            lblSessionsHint = new Label();
            lblSessionsHint.Dock = DockStyle.Top;
            lblSessionsHint.AutoSize = true;
            lblSessionsHint.ForeColor = currentPalette.Muted;
            lblSessionsHint.Padding = new Padding(2, 2, 4, 6);
            lblSessionsHint.Tag = "muted";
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
            int width = lvSessions.ClientSize.Width - 6;
            if (width <= 520) return;
            lvSessions.Columns[1].Width = 136;
            lvSessions.Columns[2].Width = 116;
            lvSessions.Columns[4].Width = 88;
            int remaining = width - 136 - 116 - 88;
            lvSessions.Columns[0].Width = (int)(remaining * 0.44);
            lvSessions.Columns[3].Width = Math.Max(140, remaining - lvSessions.Columns[0].Width);
        }

        /// <summary>后台非阻塞异步列举会话（配合 SessionStore 内存增量缓存，上千条会话切页零卡顿）。</summary>
        private async void RefreshSessionsAsync()
        {
            if (lvSessions == null) return;
            UpdateIsolationState();
            int generation = ++sessionRefreshGeneration;
            string targetHome;
            bool filterCliOnly = !IsolationOn();
            try
            {
                targetHome = CurrentHome();
            }
            catch (Exception ex)
            {
                loadedSessions = new List<SessionSummary>();
                PopulateSessions();
                lblStatus.Text = "无法列出会话：" + ex.Message;
                return;
            }

            try
            {
                List<SessionSummary> fetched = await Task.Run(delegate
                {
                    return SessionStore.ListSessions(targetHome, filterCliOnly);
                });
                if (IsDisposed || generation != sessionRefreshGeneration) return;
                loadedSessionsHome = targetHome;
                loadedSessions = fetched;
                FitSessionColumns();
                PopulateSessions();
            }
            catch (Exception ex)
            {
                if (IsDisposed || generation != sessionRefreshGeneration) return;
                loadedSessions = new List<SessionSummary>();
                PopulateSessions();
                lblStatus.Text = "无法列出会话：" + ex.Message;
            }
        }

        private void PopulateSessions()
        {
            if (lvSessions == null) return;
            string filter = txtSessionFilter == null ? "" : txtSessionFilter.Text.Trim();
            string selectedId = null;
            SessionSummary selected = SelectedSession();
            if (selected != null) selectedId = selected.Id;

            var filtered = new List<SessionSummary>();
            foreach (SessionSummary session in loadedSessions)
            {
                if (filter.Length > 0 && !SessionMatches(session, filter)) continue;
                filtered.Add(session);
            }
            filtered.Sort(CompareSessions);

            lvSessions.BeginUpdate();
            try
            {
                lvSessions.Items.Clear();
                foreach (SessionSummary session in filtered)
                {
                    bool unnamed = String.IsNullOrWhiteSpace(session.Name);
                    var item = new ListViewItem(unnamed ? "（未命名）" : session.Name);
                    item.SubItems.Add(session.TimestampUtc == DateTime.MinValue
                        ? "—" : session.TimestampUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"));
                    item.SubItems.Add(String.IsNullOrEmpty(session.Provider) ? "—" : session.Provider);
                    item.SubItems.Add(session.Cwd ?? "");
                    item.SubItems.Add(SessionStore.ShortId(session.Id));
                    item.ToolTipText = session.Id + "\r\n" + session.FilePath;
                    if (unnamed) item.ForeColor = currentPalette.Muted;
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

        private int CompareSessions(SessionSummary a, SessionSummary b)
        {
            int cmp;
            switch (sessionSortColumn)
            {
                case 0:
                    cmp = StringComparer.CurrentCultureIgnoreCase.Compare(a.Name ?? "", b.Name ?? "");
                    break;
                case 2:
                    cmp = StringComparer.OrdinalIgnoreCase.Compare(a.Provider ?? "", b.Provider ?? "");
                    break;
                case 3:
                    cmp = StringComparer.CurrentCultureIgnoreCase.Compare(a.Cwd ?? "", b.Cwd ?? "");
                    break;
                case 4:
                    cmp = StringComparer.OrdinalIgnoreCase.Compare(a.Id ?? "", b.Id ?? "");
                    break;
                default:
                    cmp = a.TimestampUtc.CompareTo(b.TimestampUtc);
                    break;
            }
            if (cmp == 0)
                cmp = a.TimestampUtc.CompareTo(b.TimestampUtc);
            return sessionSortDescending ? -cmp : cmp;
        }

        private static bool SessionMatches(SessionSummary session, string filter)
        {
            string[] parts = filter.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            for (int i = 0; i < parts.Length; i++)
            {
                string part = parts[i];
                bool matched = ContainsIgnoreCase(session.Name, part) ||
                    ContainsIgnoreCase(session.Cwd, part) ||
                    ContainsIgnoreCase(session.Provider, part) ||
                    ContainsIgnoreCase(session.Id, part);
                if (!matched) return false;
            }
            return true;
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
                session.Name ?? "", currentPalette);
            if (newName == null) return;
            try
            {
                SessionStore.Rename(SessionHomeForAction(), session.Id, newName);
                RefreshSessionsAsync();
                lblStatus.Text = "已重命名会话 " + SessionStore.ShortId(session.Id) + "：" + newName.Trim();
            }
            catch (Exception ex)
            {
                lblStatus.Text = "重命名失败：" + ex.Message;
                MessageBox.Show(this, ex.Message, "无法重命名会话",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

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
            RefreshSessionsAsync();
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
            RefreshSessionsAsync();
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
                RefreshSessionsAsync();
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
