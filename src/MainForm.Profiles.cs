using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace CodexCliProfileManager
{
    internal sealed partial class MainForm
    {
        private List<ProfileSummary> loadedProfiles = new List<ProfileSummary>();

        // ---------- Profile 管理页 ----------

        private TabPage BuildProfilesTab()
        {
            var page = MakePage("Profile 管理");

            lvProfiles = new ListView();
            WinTheme.EnableDoubleBuffering(lvProfiles);
            lvProfiles.Dock = DockStyle.Fill;
            lvProfiles.View = View.Details;
            lvProfiles.FullRowSelect = true;
            lvProfiles.MultiSelect = false;
            lvProfiles.HideSelection = false;
            lvProfiles.ShowItemToolTips = true;
            lvProfiles.BorderStyle = BorderStyle.FixedSingle;
            lvProfiles.Columns.Add("Profile 名称", 160);
            lvProfiles.Columns.Add("模式", 96);
            lvProfiles.Columns.Add("主模型", 210);
            lvProfiles.Columns.Add("提供商 / 地址", 220);
            lvProfiles.Columns.Add("修改时间", 138);
            lvProfiles.Columns.Add("状态", 78);
            lvProfiles.SelectedIndexChanged += delegate { UpdateProfileActionButtons(); };
            lvProfiles.DoubleClick += delegate { LoadSelectedProfile(); };
            lvProfiles.Resize += delegate { FitProfileColumns(); };
            lvProfiles.ColumnClick += delegate(object sender, ColumnClickEventArgs e)
            {
                if (profileSortColumn == e.Column)
                    profileSortDescending = !profileSortDescending;
                else
                {
                    profileSortColumn = e.Column;
                    profileSortDescending = (e.Column == 4);
                }
                PopulateProfilesList();
            };

            var menu = new ContextMenuStrip();
            menu.Items.Add("直接启动 CLI", null, delegate { DirectLaunchSelectedProfile(); });
            menu.Items.Add("载入到主模型表单", null, delegate { LoadSelectedProfile(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("复制为新 Profile…", null, delegate { DuplicateSelectedProfile(); });
            menu.Items.Add("在资源管理器中显示", null, delegate { RevealSelectedProfile(); });
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("删除 Profile", null, delegate { DeleteSelectedProfile(); });
            menu.Opening += delegate(object sender, System.ComponentModel.CancelEventArgs e)
            {
                if (SelectedProfileSummary() == null || busyOperation) e.Cancel = true;
            };
            lvProfiles.ContextMenuStrip = menu;

            var buttons = new FlowLayoutPanel();
            buttons.Dock = DockStyle.Bottom;
            buttons.AutoSize = true;
            buttons.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            buttons.WrapContents = true;
            buttons.FlowDirection = FlowDirection.LeftToRight;
            buttons.Padding = new Padding(0, 8, 0, 2);

            var btnRefreshProfiles = MakeThemedButton("刷新", ButtonRole.Neutral, 78, 34);
            btnRefreshProfiles.Margin = new Padding(0, 0, 8, 6);
            btnRefreshProfiles.Click += delegate { RefreshProfiles(); };

            btnDirectLaunchProfile = MakeThemedButton("直接启动 CLI", ButtonRole.Primary, 122, 34, "\uE768");
            btnDirectLaunchProfile.Margin = new Padding(0, 0, 8, 6);
            btnDirectLaunchProfile.Click += delegate { DirectLaunchSelectedProfile(); };

            btnLoadProfile = MakeThemedButton("载入到表单", ButtonRole.SoftAccent, 108, 34);
            btnLoadProfile.Margin = new Padding(0, 0, 8, 6);
            btnLoadProfile.Click += delegate { LoadSelectedProfile(); };

            btnDuplicateProfile = MakeThemedButton("复制为新 Profile", ButtonRole.Neutral, 132, 34);
            btnDuplicateProfile.Margin = new Padding(0, 0, 8, 6);
            btnDuplicateProfile.Click += delegate { DuplicateSelectedProfile(); };

            btnDeleteProfile = MakeThemedButton("删除", ButtonRole.Warning, 78, 34);
            btnDeleteProfile.Margin = new Padding(0, 0, 8, 6);
            btnDeleteProfile.Click += delegate { DeleteSelectedProfile(); };

            btnRevealProfile = MakeThemedButton("打开所在位置", ButtonRole.Neutral, 118, 34);
            btnRevealProfile.Margin = new Padding(0, 0, 8, 6);
            btnRevealProfile.Click += delegate { RevealSelectedProfile(); };

            buttons.Controls.Add(btnRefreshProfiles);
            buttons.Controls.Add(btnDirectLaunchProfile);
            buttons.Controls.Add(btnLoadProfile);
            buttons.Controls.Add(btnDuplicateProfile);
            buttons.Controls.Add(btnDeleteProfile);
            buttons.Controls.Add(btnRevealProfile);

            lblProfilesHint = new Label();
            lblProfilesHint.Dock = DockStyle.Top;
            lblProfilesHint.AutoSize = true;
            lblProfilesHint.ForeColor = currentPalette.Muted;
            lblProfilesHint.Padding = new Padding(2, 2, 4, 8);
            lblProfilesHint.Tag = "muted";
            page.Resize += delegate
            {
                lblProfilesHint.MaximumSize = new Size(Math.Max(320, page.ClientSize.Width - 28), 0);
            };

            page.Controls.Add(lvProfiles);
            page.Controls.Add(buttons);
            page.Controls.Add(lblProfilesHint);
            UpdateProfileActionButtons();
            return page;
        }

        private void FitProfileColumns()
        {
            if (lvProfiles == null || lvProfiles.Columns.Count < 6) return;
            int width = lvProfiles.ClientSize.Width - 6;
            if (width <= 520) return;
            lvProfiles.Columns[1].Width = 92;
            lvProfiles.Columns[4].Width = 136;
            lvProfiles.Columns[5].Width = 76;
            int remaining = width - 92 - 136 - 76;
            lvProfiles.Columns[0].Width = (int)(remaining * 0.27);
            lvProfiles.Columns[2].Width = (int)(remaining * 0.34);
            lvProfiles.Columns[3].Width = Math.Max(130, remaining - lvProfiles.Columns[0].Width - lvProfiles.Columns[2].Width);
        }

        private void RefreshProfiles()
        {
            if (lvProfiles == null) return;
            try
            {
                profileStore.Home = CurrentHome();
                loadedProfiles = profileStore.ListManaged();
            }
            catch (Exception ex)
            {
                loadedProfiles = new List<ProfileSummary>();
                PopulateProfilesList();
                lblStatus.Text = "无法列出 Profile：" + ex.Message;
                return;
            }
            PopulateProfilesList();
            lblStatus.Text = "共发现 " + loadedProfiles.Count + " 个受管 Profile（" +
                profileStore.Home + "）。";
        }

        private void PopulateProfilesList()
        {
            if (lvProfiles == null) return;
            ProfileSummary prev = SelectedProfileSummary();
            string prevName = prev == null ? null : prev.Name;

            var sorted = new List<ProfileSummary>(loadedProfiles);
            sorted.Sort(CompareProfiles);

            lvProfiles.BeginUpdate();
            try
            {
                lvProfiles.Items.Clear();
                foreach (ProfileSummary summary in sorted)
                {
                    var item = new ListViewItem(summary.Name);
                    item.SubItems.Add(String.IsNullOrEmpty(summary.ProviderModeLabel) ? "—" : summary.ProviderModeLabel);
                    item.SubItems.Add(String.IsNullOrEmpty(summary.Model) ? "—" : summary.Model);
                    string providerInfo = summary.ProviderDisplay;
                    if (!String.IsNullOrWhiteSpace(summary.BaseUrl))
                        providerInfo = providerInfo + " · " + summary.BaseUrl;
                    item.SubItems.Add(String.IsNullOrEmpty(providerInfo) ? "—" : providerInfo);
                    item.SubItems.Add(summary.ModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"));
                    item.SubItems.Add(summary.ParseError == null ? "正常" : "解析失败");
                    item.ToolTipText = summary.FilePath +
                        (String.IsNullOrEmpty(summary.BaseUrl) ? "" : "\r\n" + summary.BaseUrl);
                    if (summary.ParseError != null)
                        item.ForeColor = currentPalette.Muted;
                    item.Tag = summary;
                    lvProfiles.Items.Add(item);
                    if (prevName != null && String.Equals(summary.Name, prevName, StringComparison.OrdinalIgnoreCase))
                        item.Selected = true;
                }
            }
            finally
            {
                lvProfiles.EndUpdate();
            }
            FitProfileColumns();
            UpdateProfileActionButtons();
        }

        private int CompareProfiles(ProfileSummary a, ProfileSummary b)
        {
            int cmp;
            switch (profileSortColumn)
            {
                case 1:
                    cmp = StringComparer.CurrentCultureIgnoreCase.Compare(a.ProviderModeLabel, b.ProviderModeLabel);
                    break;
                case 2:
                    cmp = StringComparer.OrdinalIgnoreCase.Compare(a.Model, b.Model);
                    break;
                case 3:
                    cmp = StringComparer.CurrentCultureIgnoreCase.Compare(a.ProviderDisplay, b.ProviderDisplay);
                    break;
                case 4:
                    cmp = a.ModifiedUtc.CompareTo(b.ModifiedUtc);
                    break;
                case 5:
                    cmp = StringComparer.CurrentCultureIgnoreCase.Compare(a.ParseError ?? "", b.ParseError ?? "");
                    break;
                default:
                    cmp = StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name);
                    break;
            }
            if (cmp == 0)
                cmp = StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name);
            return profileSortDescending ? -cmp : cmp;
        }

        private ProfileSummary SelectedProfileSummary()
        {
            if (lvProfiles == null || lvProfiles.SelectedItems.Count == 0) return null;
            return lvProfiles.SelectedItems[0].Tag as ProfileSummary;
        }

        private void UpdateProfileActionButtons()
        {
            if (btnLoadProfile == null) return;
            bool has = SelectedProfileSummary() != null;
            bool interactive = !busyOperation;
            if (btnDirectLaunchProfile != null) btnDirectLaunchProfile.Enabled = interactive && has;
            btnLoadProfile.Enabled = interactive && has;
            btnDuplicateProfile.Enabled = interactive && has;
            btnDeleteProfile.Enabled = interactive && has;
            btnRevealProfile.Enabled = has;
        }

        /// <summary>无需覆盖当前主模型表单，直接以选中的已保存 Profile 启动 Codex CLI。</summary>
        private void DirectLaunchSelectedProfile()
        {
            if (busyOperation) return;
            ProfileSummary summary = SelectedProfileSummary();
            if (summary == null) return;
            try
            {
                string content = File.ReadAllText(summary.FilePath, Encoding.UTF8);
                ManagedProfile parsed;
                string error;
                if (!ManagedTomlParser.TryParse(content, out parsed, out error))
                    throw new InvalidOperationException(error);

                AppSettings launchSettings = CaptureSettings();
                launchSettings.Profile = summary.Name;
                launchSettings.Model = parsed.Model;
                if (parsed.HasProviderSection)
                {
                    launchSettings.ProviderModeIndex = parsed.ChatCompletionsMode
                        ? AppSettings.ModeCustomChatCompletions
                        : AppSettings.ModeCustomResponses;
                    launchSettings.ProviderId = parsed.ProviderSectionId;
                    launchSettings.ProviderName = parsed.ProviderName;
                    launchSettings.BaseUrl = AppSettings.CleanBaseUrl(parsed.BaseUrl);
                    launchSettings.MainKeyEnv = parsed.EnvKey != null &&
                        parsed.EnvKey.StartsWith("CODEX_CLI_PM_KEY_", StringComparison.Ordinal)
                            ? "" : parsed.EnvKey;

                    launchSettings.MainApiKey = ResolveSavedApiKeyForProfile(
                        parsed.ProviderSectionId, parsed.Model, parsed.BaseUrl, launchSettings);
                    if (String.IsNullOrWhiteSpace(launchSettings.MainApiKey) &&
                        String.IsNullOrWhiteSpace(launchSettings.MainKeyEnv))
                    {
                        throw new InvalidOperationException(
                            "候选库中未找到提供商「" + parsed.ProviderSectionId + "」保存的加密 API Key。\r\n\r\n" +
                            "请先双击该 Profile 载入到表单，填写 API Key（可点「保存 API/模型」存入候选库）后再启动。");
                    }
                }
                else
                {
                    launchSettings.ProviderModeIndex = AppSettings.ModeOpenAiBuiltIn;
                    launchSettings.MainApiKey = "";
                }

                CodexLauncher.Launch(launchSettings, modelCatalogPath);
                lblStatus.Text = "已直接启动 Profile：" + summary.Name +
                    (launchSettings.ChatCompletionsMode ? "（Chat 安全桥接）" : "");
            }
            catch (Exception ex)
            {
                lblStatus.Text = "直接启动失败：" + ex.Message;
                MessageBox.Show(this, ex.Message, "无法直接启动 Profile",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private string ResolveSavedApiKeyForProfile(string providerId, string model, string baseUrl,
            AppSettings currentFormSettings)
        {
            ProviderPreset exact = providerStore.Find(providerId, model);
            ProviderPreset fallback = exact ?? providerStore.FindFirstByProviderId(providerId, baseUrl);
            if (fallback != null && !String.IsNullOrWhiteSpace(fallback.ProtectedApiKey))
            {
                try
                {
                    return AppSettings.CleanApiKey(Crypto.UnprotectSecret(fallback.ProtectedApiKey));
                }
                catch
                {
                }
            }
            // 若当前主表单刚好填的就是同一提供商 ID + BaseUrl 的明文 Key，允许复用；绝不跨不同提供商复用！
            if (currentFormSettings != null &&
                String.Equals(currentFormSettings.ProviderId, providerId, StringComparison.OrdinalIgnoreCase) &&
                String.Equals(ProviderStore.NormalizeBaseUrl(currentFormSettings.BaseUrl),
                    ProviderStore.NormalizeBaseUrl(baseUrl), StringComparison.OrdinalIgnoreCase))
            {
                return AppSettings.CleanApiKey(currentFormSettings.MainApiKey);
            }
            return "";
        }

        private void LoadSelectedProfile()
        {
            ProfileSummary summary = SelectedProfileSummary();
            if (summary == null) return;
            var answer = MessageBox.Show(this,
                "将用 Profile “" + summary.Name + "” 的内容载入主模型表单（并自动从候选库匹配对应服务商的加密 Key）。\r\n" +
                "工作目录和启动选项保持不变。是否继续？",
                "载入 Profile", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes) return;
            ImportManagedTomlFromPath(summary.FilePath, summary.Name);
        }

        private void ImportManagedTomlFromPath(string filePath, string explicitProfileName = null)
        {
            try
            {
                string content = File.ReadAllText(filePath, Encoding.UTF8);
                ManagedProfile parsed;
                string error;
                if (!ManagedTomlParser.TryParse(content, out parsed, out error))
                    throw new InvalidOperationException(error);

                string profileName = explicitProfileName;
                if (String.IsNullOrWhiteSpace(profileName))
                {
                    string fileName = Path.GetFileName(filePath);
                    if (fileName.EndsWith(".config.toml", StringComparison.OrdinalIgnoreCase))
                        profileName = fileName.Substring(0, fileName.Length - ".config.toml".Length);
                    else
                        profileName = Path.GetFileNameWithoutExtension(fileName);
                }

                string keyNotice = ApplyManagedProfileToForm(profileName, parsed);
                if (navTabs != null && navTabs.SelectedTab != mainModelTabPage)
                    navTabs.SelectedTab = mainModelTabPage;
                lblStatus.Text = "已载入 Profile：" + profileName + keyNotice;
            }
            catch (Exception ex)
            {
                lblStatus.Text = "载入失败：" + ex.Message;
                MessageBox.Show(this, ex.Message, "无法载入 Profile",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private string ApplyManagedProfileToForm(string name, ManagedProfile parsed)
        {
            AppSettings previousForm = CaptureSettings();
            string keyNotice = "";

            cmbSavedProvider.SelectedIndex = 0;
            txtProfile.Text = name;

            if (parsed.HasProviderSection)
            {
                cmbProviderMode.SelectedIndex = parsed.ChatCompletionsMode
                    ? AppSettings.ModeCustomChatCompletions
                    : AppSettings.ModeCustomResponses;
                txtProviderId.Text = parsed.ProviderSectionId;
                txtProviderName.Text = parsed.ProviderName;
                txtBaseUrl.Text = AppSettings.CleanBaseUrl(parsed.BaseUrl);
                txtMainKeyEnv.Text = parsed.EnvKey != null &&
                    parsed.EnvKey.StartsWith("CODEX_CLI_PM_KEY_", StringComparison.Ordinal)
                        ? "" : parsed.EnvKey;

                string matchedKey = ResolveSavedApiKeyForProfile(
                    parsed.ProviderSectionId, parsed.Model, parsed.BaseUrl, previousForm);
                txtMainApiKey.Text = matchedKey;
                chkShowMainApiKey.Checked = false;

                if (String.IsNullOrEmpty(matchedKey) && String.IsNullOrWhiteSpace(txtMainKeyEnv.Text))
                {
                    keyNotice = "（提供商已切换且候选库未存此密钥，已自动清空旧 API Key，请填写该服务商密钥）";
                }
                else if (!String.IsNullOrEmpty(matchedKey))
                {
                    RefreshProviderChoices(parsed.ProviderSectionId, parsed.Model, false);
                }
            }
            else
            {
                cmbProviderMode.SelectedIndex = AppSettings.ModeOpenAiBuiltIn;
                txtMainApiKey.Text = "";
                chkShowMainApiKey.Checked = false;
            }

            cmbModel.Text = parsed.Model;
            RestoreModelOptions(parsed.Reasoning, parsed.ServiceTier);
            chkSupportsWebSockets.Checked = parsed.SupportsWebSockets;
            chkUnixShell.Checked = parsed.DeveloperInstructions != null &&
                parsed.DeveloperInstructions.Contains(ShellEnvironment.InstructionsMarker);
            UpdateUnixShellEnabledState();

            UpdateEnabledState();
            UpdateProfilePathLabel();
            jsonEditorDirty = false;
            SyncDeveloperPanelFromForm(true);
            return keyNotice;
        }

        private void DuplicateSelectedProfile()
        {
            ProfileSummary summary = SelectedProfileSummary();
            if (summary == null) return;
            string newName = InputDialog.Show(this, "复制 Profile",
                "新 Profile 名称（仅字母、数字、下划线和连字符）：",
                summary.Name + "-copy", currentPalette);
            if (newName == null) return;
            try
            {
                profileStore.Duplicate(summary.Name, newName);
                RefreshProfiles();
                lblStatus.Text = "已复制为 Profile：" + newName;
            }
            catch (Exception ex)
            {
                lblStatus.Text = "复制失败：" + ex.Message;
                MessageBox.Show(this, ex.Message, "无法复制 Profile",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void DeleteSelectedProfile()
        {
            ProfileSummary summary = SelectedProfileSummary();
            if (summary == null) return;
            var answer = MessageBox.Show(this,
                "确定删除 Profile “" + summary.Name + "”？\r\n\r\n" +
                "将删除 " + summary.FilePath + " 及其 .bak 备份，此操作不可恢复。",
                "确认删除", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (answer != DialogResult.Yes) return;
            try
            {
                profileStore.Delete(summary.Name);
                RefreshProfiles();
                lblStatus.Text = "已删除 Profile：" + summary.Name;
            }
            catch (Exception ex)
            {
                lblStatus.Text = "删除失败：" + ex.Message;
                MessageBox.Show(this, ex.Message, "无法删除 Profile",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void RevealSelectedProfile()
        {
            ProfileSummary summary = SelectedProfileSummary();
            if (summary == null) return;
            try
            {
                Process_StartExplorer("/select," + QuotePath(summary.FilePath));
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message, "无法打开",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }
}
