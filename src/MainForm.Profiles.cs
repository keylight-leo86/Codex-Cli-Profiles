using System;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace CodexCliProfileManager
{
    internal sealed partial class MainForm
    {
        // ---------- Profile 管理页 ----------

        private TabPage BuildProfilesTab()
        {
            var page = MakePage("Profile 管理");

            lvProfiles = new ListView();
            lvProfiles.Dock = DockStyle.Fill;
            lvProfiles.View = View.Details;
            lvProfiles.FullRowSelect = true;
            lvProfiles.MultiSelect = false;
            lvProfiles.HideSelection = false;
            lvProfiles.BorderStyle = BorderStyle.FixedSingle;
            lvProfiles.Columns.Add("Profile 名称", 220);
            lvProfiles.Columns.Add("主模型", 280);
            lvProfiles.Columns.Add("修改时间", 160);
            lvProfiles.Columns.Add("状态", 110);
            lvProfiles.SelectedIndexChanged += delegate { UpdateProfileActionButtons(); };
            lvProfiles.DoubleClick += delegate { LoadSelectedProfile(); };
            lvProfiles.Resize += delegate { FitProfileColumns(); };

            var buttons = new FlowLayoutPanel();
            buttons.Dock = DockStyle.Bottom;
            buttons.Height = 46;
            buttons.FlowDirection = FlowDirection.LeftToRight;
            buttons.Padding = new Padding(0, 8, 0, 2);
            var btnRefreshProfiles = MakeButton("刷新", NeutralSurface, Ink, 84);
            btnRefreshProfiles.Margin = new Padding(0, 0, 8, 0);
            btnRefreshProfiles.Click += delegate { RefreshProfiles(); };
            btnLoadProfile = MakeButton("载入到表单", Accent, Color.White, 112);
            btnLoadProfile.Margin = new Padding(0, 0, 8, 0);
            btnLoadProfile.Click += delegate { LoadSelectedProfile(); };
            btnDuplicateProfile = MakeButton("复制为新 Profile", AccentSurface, Accent, 136);
            btnDuplicateProfile.Margin = new Padding(0, 0, 8, 0);
            btnDuplicateProfile.Click += delegate { DuplicateSelectedProfile(); };
            btnDeleteProfile = MakeButton("删除", NeutralSurface, WarningInk, 84);
            btnDeleteProfile.Margin = new Padding(0, 0, 8, 0);
            btnDeleteProfile.Click += delegate { DeleteSelectedProfile(); };
            btnRevealProfile = MakeButton("在资源管理器中显示", NeutralSurface, Ink, 150);
            btnRevealProfile.Margin = new Padding(0, 0, 8, 0);
            btnRevealProfile.Click += delegate { RevealSelectedProfile(); };
            buttons.Controls.Add(btnRefreshProfiles);
            buttons.Controls.Add(btnLoadProfile);
            buttons.Controls.Add(btnDuplicateProfile);
            buttons.Controls.Add(btnDeleteProfile);
            buttons.Controls.Add(btnRevealProfile);

            lblProfilesHint = new Label();
            lblProfilesHint.Dock = DockStyle.Top;
            lblProfilesHint.AutoSize = true;
            lblProfilesHint.ForeColor = Muted;
            lblProfilesHint.Padding = new Padding(2, 2, 4, 8);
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
            if (lvProfiles == null || lvProfiles.Columns.Count < 4) return;
            int width = lvProfiles.ClientSize.Width - 4;
            if (width <= 400) return;
            lvProfiles.Columns[2].Width = 150;
            lvProfiles.Columns[3].Width = 96;
            int remaining = width - 150 - 96;
            lvProfiles.Columns[0].Width = (int)(remaining * 0.42);
            lvProfiles.Columns[1].Width = Math.Max(140, remaining - lvProfiles.Columns[0].Width);
        }

        private void RefreshProfiles()
        {
            if (lvProfiles == null) return;
            try
            {
                lvProfiles.BeginUpdate();
                lvProfiles.Items.Clear();
                profileStore.Home = CurrentHome();
                foreach (ProfileSummary summary in profileStore.ListManaged())
                {
                    var item = new ListViewItem(summary.Name);
                    item.SubItems.Add(String.IsNullOrEmpty(summary.Model) ? "—" : summary.Model);
                    item.SubItems.Add(summary.ModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"));
                    item.SubItems.Add(summary.ParseError == null ? "正常" : "解析失败");
                    if (summary.ParseError != null)
                        item.ForeColor = Muted;
                    item.Tag = summary;
                    lvProfiles.Items.Add(item);
                }
            }
            catch (Exception ex)
            {
                UpdateProfileActionButtons();
                lblStatus.Text = "无法列出 Profile：" + ex.Message;
                return;
            }
            finally
            {
                lvProfiles.EndUpdate();
            }
            FitProfileColumns();
            UpdateProfileActionButtons();
            lblStatus.Text = "共发现 " + lvProfiles.Items.Count + " 个受管 Profile（" +
                profileStore.Home + "）。";
        }

        private ProfileSummary SelectedProfileSummary()
        {
            if (lvProfiles == null || lvProfiles.SelectedItems.Count == 0) return null;
            return lvProfiles.SelectedItems[0].Tag as ProfileSummary;
        }

        private void UpdateProfileActionButtons()
        {
            bool has = SelectedProfileSummary() != null;
            btnLoadProfile.Enabled = has;
            btnDuplicateProfile.Enabled = has;
            btnDeleteProfile.Enabled = has;
            btnRevealProfile.Enabled = has;
        }

        private void LoadSelectedProfile()
        {
            ProfileSummary summary = SelectedProfileSummary();
            if (summary == null) return;
            var answer = MessageBox.Show(this,
                "将用 Profile “" + summary.Name + "” 的内容替换当前表单字段。\r\n" +
                "API Key、工作目录和启动选项不受影响。是否继续？",
                "载入 Profile", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes) return;

            try
            {
                string content = File.ReadAllText(summary.FilePath, Encoding.UTF8);
                ManagedProfile parsed;
                string error;
                if (!ManagedTomlParser.TryParse(content, out parsed, out error))
                    throw new InvalidOperationException(error);
                ApplyManagedProfileToForm(summary.Name, parsed);
                lblStatus.Text = "已载入 Profile：" + summary.Name;
            }
            catch (Exception ex)
            {
                lblStatus.Text = "载入失败：" + ex.Message;
                MessageBox.Show(this, ex.Message, "无法载入 Profile",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void ApplyManagedProfileToForm(string name, ManagedProfile parsed)
        {
            cmbSavedProvider.SelectedIndex = 0;
            txtProfile.Text = name;

            if (parsed.HasProviderSection)
            {
                cmbProviderMode.SelectedIndex = parsed.ChatCompletionsMode
                    ? AppSettings.ModeCustomChatCompletions
                    : AppSettings.ModeCustomResponses;
                txtProviderId.Text = parsed.ProviderSectionId;
                txtProviderName.Text = parsed.ProviderName;
                txtBaseUrl.Text = parsed.BaseUrl;
                txtMainKeyEnv.Text = parsed.EnvKey != null &&
                    parsed.EnvKey.StartsWith("CODEX_CLI_PM_KEY_", StringComparison.Ordinal)
                        ? "" : parsed.EnvKey;
            }
            else
            {
                cmbProviderMode.SelectedIndex = 1;
            }

            cmbModel.Text = parsed.Model;
            RestoreModelOptions(parsed.Reasoning, parsed.ServiceTier);
            chkSupportsWebSockets.Checked = parsed.SupportsWebSockets;
            chkUnixShell.Checked = parsed.DeveloperInstructions != null &&
                parsed.DeveloperInstructions.Contains(ShellEnvironment.InstructionsMarker);
            UpdateUnixShellEnabledState();

            UpdateEnabledState();
            UpdateProfilePathLabel();
            SyncDeveloperPanelFromForm(true);
        }

        private void DuplicateSelectedProfile()
        {
            ProfileSummary summary = SelectedProfileSummary();
            if (summary == null) return;
            string newName = InputDialog.Show(this, "复制 Profile",
                "新 Profile 名称（仅字母、数字、下划线和连字符）：",
                summary.Name + "-copy");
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
