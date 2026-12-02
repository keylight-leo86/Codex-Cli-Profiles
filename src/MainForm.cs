using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace CodexCliProfileManager
{
    internal sealed class MainForm : Form
    {
        private static readonly Color Canvas = Color.FromArgb(244, 247, 248);
        private static readonly Color Ink = Color.FromArgb(24, 39, 45);
        private static readonly Color Muted = Color.FromArgb(80, 99, 108);
        private static readonly Color Accent = Color.FromArgb(0, 105, 97);
        private static readonly Color AccentSurface = Color.FromArgb(230, 245, 241);
        private static readonly Color NeutralSurface = Color.FromArgb(236, 241, 244);
        private static readonly Color WarningSurface = Color.FromArgb(255, 242, 224);
        private static readonly Color WarningInk = Color.FromArgb(130, 62, 14);

        private readonly string codexHome;
        private readonly string settingsPath;
        private readonly string providersPath;
        private readonly string modelCatalogPath;
        private readonly string fetchedModelsPath;
        private readonly ProviderStore providerStore;
        private readonly ProfileStore profileStore;
        private bool refreshingProviders;
        private bool refreshingModelChoices;
        private bool refreshingModelOptions;
        private string preferredReasoning = "";
        private string preferredSpeed = "auto";

        private TextBox txtProfile;
        private ComboBox cmbSavedProvider;
        private ComboBox cmbProviderMode;
        private TextBox txtProviderId;
        private TextBox txtProviderName;
        private ComboBox cmbModel;
        private TextBox txtBaseUrl;
        private TextBox txtMainKeyEnv;
        private TextBox txtMainApiKey;
        private CheckBox chkShowMainApiKey;
        private ComboBox cmbReasoning;
        private ComboBox cmbServiceTier;
        private CheckBox chkSupportsWebSockets;
        private ComboBox cmbLaunchPermissions;

        private TextBox txtWorkDir;
        private TextBox txtCodexPath;
        private TextBox txtLaunchArgs;
        private CheckBox chkNoAltScreen;
        private CheckBox chkSlimCli;
        private CheckBox chkUnixShell;
        private TextBox txtBashPath;
        private Label lblProfilePath;
        private Label lblStatus;

        private ListView lvProfiles;
        private Button btnLoadProfile;
        private Button btnDuplicateProfile;
        private Button btnDeleteProfile;
        private Button btnRevealProfile;
        private Label lblProfilesHint;

        private CheckBox chkSessionIsolation;
        private TextBox txtIsolationHome;
        private Button btnBrowseIsolationHome;

        private ListView lvSessions;
        private TextBox txtSessionFilter;
        private Label lblSessionsHint;
        private Button btnResumeSession;
        private Button btnForkSession;
        private Button btnRenameSession;
        private Button btnArchiveSession;
        private Button btnDeleteSession;
        private Button btnImportSessions;
        private Button btnRevealSession;
        private Button btnCopySessionId;
        private List<SessionSummary> loadedSessions = new List<SessionSummary>();
        private string loadedSessionsHome;

        public MainForm()
        {
            codexHome = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
            string appDataDir = PortablePaths.DataDirectory;
            settingsPath = Path.Combine(appDataDir, "settings.txt");
            providersPath = Path.Combine(appDataDir, "providers.v1.dat");
            modelCatalogPath = Path.Combine(appDataDir, "models.v1.json");
            fetchedModelsPath = Path.Combine(appDataDir, "fetched-models.v1.json");
            providerStore = new ProviderStore(providersPath, modelCatalogPath, fetchedModelsPath);
            profileStore = new ProfileStore(codexHome);

            BuildUi();
            LoadStoresAndSettings();
            RefreshModelChoices();
            UpdateEnabledState();
            UpdateIsolationState();
        }

        private static string GetDisplayVersion()
        {
            try
            {
                Version version = Assembly.GetExecutingAssembly().GetName().Version;
                return "v" + version.Major + "." + version.Minor;
            }
            catch
            {
                return "";
            }
        }

        // ---------- 初始化 ----------

        private void LoadStoresAndSettings()
        {
            providerStore.Load();
            if (providerStore.LastLoadError != null)
                MessageBox.Show("候选 API 库无法读取，将以空列表启动。\r\n\r\n" + providerStore.LastLoadError,
                    "候选 API 库错误", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            if (providerStore.LastFetchedError != null)
                MessageBox.Show("已获取的模型列表无法读取，将被忽略。\r\n\r\n" + providerStore.LastFetchedError,
                    "模型列表错误", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            providerStore.ExportModelCatalog();
            if (providerStore.LastExportError != null)
                lblStatus.Text = "模型目录导出失败：" + providerStore.LastExportError;

            RefreshProviderChoices(null);

            AppSettings settings = SettingsStore.Load(settingsPath);
            ApplySettings(settings);
            if (!String.IsNullOrWhiteSpace(settings.SelectedProviderId))
                RefreshProviderChoices(settings.SelectedProviderId, settings.SelectedModel, false);
        }

        private void BuildUi()
        {
            SuspendLayout();
            string version = GetDisplayVersion();
            Text = String.IsNullOrWhiteSpace(version)
                ? "Codex CLI 模型配置器"
                : "Codex CLI 模型配置器 " + version;
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(860, 650);
            ClientSize = new Size(960, 720);
            Font = new Font("Microsoft YaHei UI", 9F);
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            BackColor = Canvas;
            ForeColor = Ink;

            var root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.RowCount = 4;
            root.ColumnCount = 1;
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 66F));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 58F));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 30F));
            Controls.Add(root);

            var header = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, BackColor = Color.White,
                Margin = new Padding(0, 0, 0, 1), Padding = new Padding(20, 9, 20, 9)
            };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 51F));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var terminalMark = new Label
            {
                Text = ">_", TextAlign = ContentAlignment.MiddleCenter, Anchor = AnchorStyles.Left,
                Size = new Size(38, 36), BackColor = AccentSurface, ForeColor = Accent,
                Font = new Font("Consolas", 13F, FontStyle.Bold), Margin = Padding.Empty
            };
            var title = new Label
            {
                Text = "Codex CLI 模型配置器", TextAlign = ContentAlignment.MiddleLeft,
                Font = new Font("Microsoft YaHei UI", 15F, FontStyle.Bold), Dock = DockStyle.Fill
            };
            var versionLabel = new Label
            {
                Text = version, ForeColor = Muted, AutoSize = true, Anchor = AnchorStyles.Right
            };
            header.Controls.Add(terminalMark, 0, 0);
            header.Controls.Add(title, 1, 0);
            header.Controls.Add(versionLabel, 2, 0);
            root.Controls.Add(header, 0, 0);

            var tabs = new TabControl();
            tabs.Dock = DockStyle.Fill;
            tabs.Margin = new Padding(16, 10, 16, 8);
            tabs.DrawMode = TabDrawMode.OwnerDrawFixed;
            tabs.Padding = new Point(20, 8);
            tabs.DrawItem += DrawNavigationTab;
            tabs.TabPages.Add(BuildMainModelTab());
            tabs.TabPages.Add(BuildLaunchTab());
            TabPage profilesTab = BuildProfilesTab();
            tabs.TabPages.Add(profilesTab);
            TabPage sessionsTab = BuildSessionsTab();
            tabs.TabPages.Add(sessionsTab);
            tabs.SelectedIndexChanged += delegate
            {
                tabs.Invalidate();
                if (tabs.SelectedTab == profilesTab) RefreshProfiles();
                else if (tabs.SelectedTab == sessionsTab) RefreshSessions();
            };
            root.Controls.Add(tabs, 0, 1);

            var toolbar = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = Color.White,
                Margin = new Padding(0, 1, 0, 0), Padding = new Padding(8, 10, 16, 6)
            };
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 278F));
            var tools = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
            var actions = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false, Margin = Padding.Empty
            };
            var btnLaunch = MakeButton("保存并启动 CLI", Accent, Color.White, 150, "\uE768");
            var btnSave = MakeButton("保存配置", AccentSurface, Accent, 112, "\uE74E");
            var btnValidate = MakeButton("测试主模型", NeutralSurface, Ink, 112, "\uE73E");
            var btnFetchModels = MakeButton("获取模型列表", NeutralSurface, Ink, 124, "\uE72C");
            var btnOpen = MakeButton("打开配置位置", NeutralSurface, Ink, 130, "\uE838");
            btnLaunch.Click += delegate { SaveAndLaunch(); };
            btnSave.Click += delegate { SaveProfile(true); };
            btnValidate.Click += delegate { ValidateProfile(); };
            btnFetchModels.Click += delegate { FetchProviderModels(); };
            btnOpen.Click += delegate { OpenProfileLocation(); };
            actions.Controls.Add(btnLaunch);
            actions.Controls.Add(btnSave);
            tools.Controls.Add(btnValidate);
            tools.Controls.Add(btnFetchModels);
            tools.Controls.Add(btnOpen);
            toolbar.Controls.Add(tools, 0, 0);
            toolbar.Controls.Add(actions, 1, 0);
            root.Controls.Add(toolbar, 0, 2);

            lblStatus = new Label();
            lblStatus.Dock = DockStyle.Fill;
            lblStatus.TextAlign = ContentAlignment.MiddleLeft;
            lblStatus.Padding = new Padding(18, 0, 0, 0);
            lblStatus.Margin = Padding.Empty;
            lblStatus.BackColor = NeutralSurface;
            lblStatus.ForeColor = Muted;
            lblStatus.AutoEllipsis = true;
            lblStatus.Text = "就绪";
            root.Controls.Add(lblStatus, 0, 3);
            ResumeLayout(true);
        }

        // ---------- 主模型页 ----------

        private TabPage BuildMainModelTab()
        {
            var page = MakePage("主模型");
            var form = MakeFormTable();

            AddSection(form, "CLI Profile", 0);
            txtProfile = MakeTextBox("cli-managed");
            txtProfile.TextChanged += delegate { UpdateProfilePathLabel(); };
            AddRow(form, "Profile 名称", txtProfile, null, 1);

            lblProfilePath = new Label();
            lblProfilePath.AutoSize = true;
            lblProfilePath.ForeColor = Muted;
            lblProfilePath.AutoSize = false;
            lblProfilePath.AutoEllipsis = true;
            lblProfilePath.Dock = DockStyle.Fill;
            form.RowCount = 3;
            form.RowStyles.Add(new RowStyle(SizeType.Absolute, 21F));
            form.Controls.Add(lblProfilePath, 1, 2);

            AddSection(form, "模型与提供商", 3);
            var savedProviderPanel = new TableLayoutPanel();
            savedProviderPanel.ColumnCount = 3;
            savedProviderPanel.RowCount = 1;
            savedProviderPanel.Dock = DockStyle.Fill;
            savedProviderPanel.Height = 38;
            savedProviderPanel.MinimumSize = new Size(0, 38);
            savedProviderPanel.MaximumSize = new Size(0, 38);
            savedProviderPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            savedProviderPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 112F));
            savedProviderPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 82F));
            savedProviderPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 38F));
            cmbSavedProvider = new ComboBox();
            cmbSavedProvider.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbSavedProvider.Dock = DockStyle.Fill;
            cmbSavedProvider.SelectedIndexChanged += delegate { SavedProviderChanged(); };
            var btnSaveProvider = MakeButton("保存 API/模型", AccentSurface, Accent, 106);
            btnSaveProvider.Dock = DockStyle.Fill;
            btnSaveProvider.Click += delegate { SaveCurrentProviderPreset(); };
            var btnDeleteProvider = MakeButton("删除", NeutralSurface, WarningInk, 76);
            btnDeleteProvider.Dock = DockStyle.Fill;
            btnDeleteProvider.Click += delegate { DeleteSelectedProviderPreset(); };
            savedProviderPanel.Controls.Add(cmbSavedProvider, 0, 0);
            savedProviderPanel.Controls.Add(btnSaveProvider, 1, 0);
            savedProviderPanel.Controls.Add(btnDeleteProvider, 2, 0);
            AddRow(form, "候选 API/模型", savedProviderPanel, null, 4);

            cmbProviderMode = new ComboBox();
            cmbProviderMode.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbProviderMode.Items.Add("自定义 OpenAI 兼容接口");
            cmbProviderMode.Items.Add("OpenAI 内置提供商");
            cmbProviderMode.SelectedIndex = 0;
            cmbProviderMode.SelectedIndexChanged += delegate {
                if (!refreshingProviders && cmbProviderMode.SelectedIndex != 0 &&
                    cmbSavedProvider != null && cmbSavedProvider.SelectedIndex > 0)
                    cmbSavedProvider.SelectedIndex = 0;
                UpdateEnabledState();
                RefreshModelChoices();
            };
            AddRow(form, "提供商模式", cmbProviderMode, null, 5);

            cmbModel = new ComboBox
            {
                AccessibleName = "主模型 ID",
                DropDownStyle = ComboBoxStyle.DropDown,
                MaxDropDownItems = 12,
                Text = "deepseek-v4-flash"
            };
            AddRow(form, "主模型 ID", cmbModel, null, 6);

            txtBaseUrl = MakeTextBox("https://api.deepseek.com");
            txtBaseUrl.TextChanged += delegate { RefreshModelChoices(); };
            AddRow(form, "API Base URL", txtBaseUrl, null, 7);

            var apiKeyPanel = new TableLayoutPanel();
            apiKeyPanel.ColumnCount = 2;
            apiKeyPanel.RowCount = 1;
            apiKeyPanel.Dock = DockStyle.Fill;
            apiKeyPanel.Height = 34;
            apiKeyPanel.MinimumSize = new Size(0, 34);
            apiKeyPanel.MaximumSize = new Size(0, 34);
            apiKeyPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            apiKeyPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 88F));
            apiKeyPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 34F));
            txtMainApiKey = MakeTextBox("");
            txtMainApiKey.UseSystemPasswordChar = true;
            chkShowMainApiKey = new CheckBox();
            chkShowMainApiKey.Text = "显示 Key";
            chkShowMainApiKey.AutoSize = true;
            chkShowMainApiKey.Padding = new Padding(6, 5, 0, 0);
            chkShowMainApiKey.CheckedChanged += delegate {
                txtMainApiKey.UseSystemPasswordChar = !chkShowMainApiKey.Checked;
            };
            apiKeyPanel.Controls.Add(txtMainApiKey, 0, 0);
            apiKeyPanel.Controls.Add(chkShowMainApiKey, 1, 0);
            AddRow(form, "API Key", apiKeyPanel,
                "使用当前 Windows 用户的凭据加密，不写入 TOML。", 8);

            txtMainKeyEnv = MakeTextBox("DEEPSEEK_API_KEY");
            AddRow(form, "密钥环境变量", txtMainKeyEnv,
                "留空时，需填写上方 API Key。", 9);

            txtProviderId = MakeTextBox("cli_provider");
            txtProviderId.TextChanged += delegate { RefreshModelChoices(); };
            AddRow(form, "提供商 ID", txtProviderId,
                "仅允许字母、数字、下划线和连字符。", 10);

            txtProviderName = MakeTextBox("DeepSeek API");
            AddRow(form, "显示名称", txtProviderName, null, 11);

            AddSection(form, "推理与速度", 12);
            cmbReasoning = new ComboBox();
            cmbReasoning.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbReasoning.AccessibleName = "推理强度";
            cmbReasoning.SelectedIndexChanged += delegate
            {
                if (!refreshingModelOptions) preferredReasoning = SelectedValue(cmbReasoning);
            };
            AddRow(form, "推理强度", cmbReasoning, null, 13);

            cmbServiceTier = new ComboBox();
            cmbServiceTier.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbServiceTier.AccessibleName = "响应速度";
            cmbServiceTier.SelectedIndexChanged += delegate
            {
                if (!refreshingModelOptions) preferredSpeed = SelectedValue(cmbServiceTier);
            };
            AddRow(form, "响应速度", cmbServiceTier, null, 14);
            chkSupportsWebSockets = new CheckBox { Text = "启用 Responses WebSocket", AutoSize = true };
            AddRow(form, "第三方传输", chkSupportsWebSockets, null, 15);
            cmbModel.TextChanged += delegate
            {
                if (!refreshingModelChoices) RefreshModelOptions();
            };
            RefreshModelOptions();

            page.Controls.Add(WrapScrollable(form));
            page.Controls.Add(BuildPermissionsPanel());
            return page;
        }

        private void RefreshModelChoices()
        {
            if (cmbModel == null || txtProviderId == null || txtBaseUrl == null) return;
            string[] models = cmbProviderMode.SelectedIndex == 0
                ? providerStore.GetFetchedModelIds(txtProviderId.Text, txtBaseUrl.Text)
                : CodexModelCatalog.ListModelIds();
            string currentModel = cmbModel.Text;
            refreshingModelChoices = true;
            cmbModel.BeginUpdate();
            try
            {
                cmbModel.Items.Clear();
                cmbModel.Items.AddRange(models);
                cmbModel.Text = currentModel;
            }
            finally
            {
                cmbModel.EndUpdate();
                refreshingModelChoices = false;
            }
        }

        private void RefreshModelOptions()
        {
            CodexModelCatalog model = CodexModelCatalog.Find(cmbModel.Text);
            string defaultLabel = "使用模型默认";
            if (model != null && !String.IsNullOrEmpty(model.DefaultReasoning))
                defaultLabel += "（" + model.DefaultReasoning + "）";

            refreshingModelOptions = true;
            cmbReasoning.BeginUpdate();
            cmbReasoning.Items.Clear();
            cmbReasoning.Items.Add(new ModelOption("", defaultLabel));
            if (model != null)
                foreach (string level in model.ReasoningLevels) cmbReasoning.Items.Add(new ModelOption(level, level));
            SelectModelOption(cmbReasoning, preferredReasoning);
            cmbReasoning.EndUpdate();

            cmbServiceTier.BeginUpdate();
            cmbServiceTier.Items.Clear();
            cmbServiceTier.Items.Add(new ModelOption("auto", "自动（由 API 项目决定）"));
            if (model != null)
                foreach (string speed in model.SpeedTiers)
                    cmbServiceTier.Items.Add(new ModelOption(speed, speed == "flex" ? "弹性（Flex）" :
                        speed == "priority" ? "快速（Fast / Priority）" : "极速（Ultrafast）"));
            SelectModelOption(cmbServiceTier, preferredSpeed);
            cmbServiceTier.EndUpdate();
            refreshingModelOptions = false;
            if (lblStatus != null && (cmbReasoning.SelectedIndex < 0 || cmbServiceTier.SelectedIndex < 0))
                lblStatus.Text = "当前模型不支持原推理或速度档位，请重选。";
        }

        private void RestoreModelOptions(string reasoning, string speed)
        {
            preferredReasoning = CodexModelCatalog.NormalizeReasoning(reasoning);
            preferredSpeed = CodexModelCatalog.NormalizeSpeed(speed);
            RefreshModelOptions();
        }

        private static string SelectedValue(ComboBox combo)
        {
            var option = combo.SelectedItem as ModelOption;
            return option == null ? "" : option.Value;
        }

        private static void SelectModelOption(ComboBox combo, string value)
        {
            foreach (ModelOption option in combo.Items)
            {
                if (!String.Equals(option.Value, value, StringComparison.Ordinal)) continue;
                combo.SelectedItem = option;
                return;
            }
            combo.SelectedIndex = -1;
        }

        private sealed class ModelOption
        {
            public readonly string Value;
            private readonly string label;

            public ModelOption(string value, string label)
            {
                Value = value;
                this.label = label;
            }

            public override string ToString() { return label; }
        }

        private Control BuildPermissionsPanel()
        {
            var panel = new TableLayoutPanel
            {
                Dock = DockStyle.Top, Height = 74, ColumnCount = 2, RowCount = 2,
                Margin = Padding.Empty, Padding = new Padding(14, 7, 14, 7)
            };
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 146F));
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 30F));
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            var heading = new Label
            {
                Text = "启动权限", Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold),
                TextAlign = ContentAlignment.MiddleLeft, Dock = DockStyle.Fill
            };
            cmbLaunchPermissions = new ComboBox
            {
                AccessibleName = "启动权限", DropDownStyle = ComboBoxStyle.DropDownList,
                Width = 226, Anchor = AnchorStyles.Left
            };
            cmbLaunchPermissions.Items.AddRange(CodexPermissions.Options);
            var description = new Label
            {
                Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true, Margin = new Padding(3, 0, 0, 0)
            };
            cmbLaunchPermissions.SelectedIndexChanged += delegate
            {
                CodexPermissions permissions = SelectedLaunchPermissions();
                bool fullAccess = permissions == CodexPermissions.FullAccess;
                panel.BackColor = fullAccess ? WarningSurface : AccentSurface;
                heading.ForeColor = fullAccess ? WarningInk : Accent;
                description.ForeColor = fullAccess ? WarningInk : Ink;
                description.Text = permissions.Description;
            };
            cmbLaunchPermissions.SelectedItem = CodexPermissions.Inherit;
            panel.Controls.Add(heading, 0, 0);
            panel.Controls.Add(cmbLaunchPermissions, 1, 0);
            panel.Controls.Add(description, 1, 1);
            return panel;
        }

        private CodexPermissions SelectedLaunchPermissions()
        {
            return cmbLaunchPermissions.SelectedItem as CodexPermissions ?? CodexPermissions.Inherit;
        }

        // ---------- 启动与隔离页 ----------

        private TabPage BuildLaunchTab()
        {
            var page = MakePage("启动与隔离");
            var form = MakeFormTable();

            var workPanel = new TableLayoutPanel();
            workPanel.ColumnCount = 2;
            workPanel.RowCount = 1;
            workPanel.Dock = DockStyle.Fill;
            workPanel.Height = 38;
            workPanel.MinimumSize = new Size(0, 38);
            workPanel.MaximumSize = new Size(0, 38);
            workPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            workPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90F));
            workPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 38F));
            txtWorkDir = MakeTextBox(Environment.CurrentDirectory);
            var browse = MakeButton("浏览…", Color.FromArgb(232, 238, 247), Color.FromArgb(34, 42, 58), 80);
            browse.Dock = DockStyle.Fill;
            browse.Click += delegate { BrowseWorkDirectory(); };
            workPanel.Controls.Add(txtWorkDir, 0, 0);
            workPanel.Controls.Add(browse, 1, 0);
            AddRow(form, "CLI 工作目录", workPanel,
                "启动 Codex CLI 时使用的项目目录。", 0);

            var codexPanel = new TableLayoutPanel();
            codexPanel.ColumnCount = 2;
            codexPanel.RowCount = 1;
            codexPanel.Dock = DockStyle.Fill;
            codexPanel.Height = 38;
            codexPanel.MinimumSize = new Size(0, 38);
            codexPanel.MaximumSize = new Size(0, 38);
            codexPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            codexPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90F));
            codexPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 38F));
            txtCodexPath = MakeTextBox("");
            var browseCodex = MakeButton("浏览…", Color.FromArgb(232, 238, 247), Color.FromArgb(34, 42, 58), 80);
            browseCodex.Dock = DockStyle.Fill;
            browseCodex.Click += delegate { BrowseCodexExecutable(); };
            codexPanel.Controls.Add(txtCodexPath, 0, 0);
            codexPanel.Controls.Add(browseCodex, 1, 0);
            AddRow(form, "Codex 可执行文件", codexPanel,
                "留空时自动使用桌面端安装的 codex.exe，随桌面端一起升级；也可以手动指定其他版本。", 1);

            chkNoAltScreen = new CheckBox();
            chkNoAltScreen.Text = "中文输入兼容模式（启动时添加 --no-alt-screen）";
            chkNoAltScreen.Checked = true;
            chkNoAltScreen.AutoSize = true;
            AddFullRow(form, chkNoAltScreen, 2);

            txtLaunchArgs = MakeTextBox("");
            AddRow(form, "额外启动参数", txtLaunchArgs,
                "例如 --search；权限参数仅可在「沿用 Codex 配置」时自定义。", 3);

            chkSlimCli = new CheckBox();
            chkSlimCli.Text = "减少启动报错（可选：禁用 Apps、浏览器 MCP、Docs MCP 和 Data Analytics）";
            chkSlimCli.Checked = false;
            chkSlimCli.AutoSize = true;
            AddFullRow(form, chkSlimCli, 4);

            chkUnixShell = new CheckBox();
            chkUnixShell.Text = "Unix 执行环境（命令经 Git Bash 执行，模型使用 POSIX 语法；默认关闭保持零注入）";
            chkUnixShell.Checked = false;
            chkUnixShell.AutoSize = true;
            chkUnixShell.CheckedChanged += delegate { UpdateUnixShellEnabledState(); };
            AddFullRow(form, chkUnixShell, 5);

            var bashPanel = new TableLayoutPanel();
            bashPanel.ColumnCount = 2;
            bashPanel.RowCount = 1;
            bashPanel.Dock = DockStyle.Fill;
            bashPanel.Height = 38;
            bashPanel.MinimumSize = new Size(0, 38);
            bashPanel.MaximumSize = new Size(0, 38);
            bashPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            bashPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90F));
            bashPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 38F));
            txtBashPath = MakeTextBox("");
            var browseBash = MakeButton("浏览…", Color.FromArgb(232, 238, 247), Color.FromArgb(34, 42, 58), 80);
            browseBash.Dock = DockStyle.Fill;
            browseBash.Click += delegate { BrowseBashExecutable(); };
            bashPanel.Controls.Add(txtBashPath, 0, 0);
            bashPanel.Controls.Add(browseBash, 1, 0);
            AddRow(form, "Git Bash 路径", bashPanel,
                "留空时自动检测本机 Git Bash（自动排除 WSL 的 bash.exe）；启动时把 Git 工具目录前置到该子进程的 PATH。", 6);

            var unixNote = new Label();
            unixNote.Text =
                "Unix 执行环境说明：开启后 Profile 会注入一段引导指令，要求模型用 bash -lc 执行全部命令并使用 POSIX 语法；" +
                "codex 的命令工具默认在 Windows 上使用 PowerShell，此选项不改变官方 codex 二进制与工具集。" +
                "注意：Git Bash 调用原生 Windows 程序时可能发生 MSYS 路径转换（如 taskkill /IM 参数）。";
            unixNote.AutoSize = true;
            unixNote.MaximumSize = new Size(760, 0);
            unixNote.ForeColor = Color.FromArgb(112, 122, 140);
            unixNote.Padding = new Padding(2, 4, 0, 8);
            AddFullRow(form, unixNote, 7);

            chkSessionIsolation = new CheckBox();
            chkSessionIsolation.Text = "彻底会话隔离（独立 CODEX_HOME，与官方/桌面端完全分开）";
            chkSessionIsolation.Checked = false;
            chkSessionIsolation.AutoSize = true;
            chkSessionIsolation.CheckedChanged += delegate { UpdateIsolationState(); };
            AddFullRow(form, chkSessionIsolation, 8);

            var isolationPanel = new TableLayoutPanel();
            isolationPanel.ColumnCount = 2;
            isolationPanel.RowCount = 1;
            isolationPanel.Dock = DockStyle.Fill;
            isolationPanel.Height = 38;
            isolationPanel.MinimumSize = new Size(0, 38);
            isolationPanel.MaximumSize = new Size(0, 38);
            isolationPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            isolationPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90F));
            isolationPanel.RowStyles.Add(new RowStyle(SizeType.Absolute, 38F));
            txtIsolationHome = MakeTextBox("");
            txtIsolationHome.TextChanged += delegate { UpdateIsolationState(); };
            btnBrowseIsolationHome = MakeButton("浏览…", Color.FromArgb(232, 238, 247), Color.FromArgb(34, 42, 58), 80);
            btnBrowseIsolationHome.Dock = DockStyle.Fill;
            btnBrowseIsolationHome.Click += delegate { BrowseIsolationHome(); };
            isolationPanel.Controls.Add(txtIsolationHome, 0, 0);
            isolationPanel.Controls.Add(btnBrowseIsolationHome, 1, 0);
            AddRow(form, "会话隔离目录", isolationPanel,
                "留空使用默认：" + CodexHomes.DefaultIsolatedHome() + "（支持 %变量%；不能是 ~/.codex 或其子目录）", 9);

            var isolationNote = new Label();
            isolationNote.Text =
                "彻底会话隔离说明：开启后给本程序启动的 codex 子进程注入 CODEX_HOME=<隔离目录>（仅子进程生效，不改系统环境变量），" +
                "会话、历史、索引、登录凭据全部独立，官方/桌面端的 resume 列表看不到这些会话。代价：" +
                "① OpenAI 内置提供商模式需在隔离目录重新登录（开启后启动一次 CLI 并执行 codex login）；自定义提供商用本程序注入的 Key，不受影响；" +
                "② 不再继承桌面端全局 config.toml 中的 MCP 等配置；" +
                "③ Profile 文件改为保存在隔离目录，切换开关后请重新“保存配置”；已有的 CLI 会话可在“会话管理”页导入。";
            isolationNote.AutoSize = true;
            isolationNote.MaximumSize = new Size(760, 0);
            isolationNote.ForeColor = Color.FromArgb(112, 122, 140);
            isolationNote.Padding = new Padding(2, 4, 0, 8);
            AddFullRow(form, isolationNote, 10);

            var isolation = new Label();
            isolation.Text =
                "隔离原理：程序只生成 <CODEX_HOME>/<profile>.config.toml（默认 ~/.codex，开启会话隔离后为隔离目录），并始终通过 --profile 启动。" +
                "不会写入任何 config.toml，因此不会改变 Codex 桌面端模型、服务等级或 MCP 开关。" +
                "未开启会话隔离且未勾选“减少启动报错”时，CLI 会继承完整的全局工具配置。覆盖受管 Profile 时会自动保留 .bak 备份。";
            isolation.AutoSize = true;
            isolation.MaximumSize = new Size(760, 0);
            isolation.ForeColor = Color.FromArgb(55, 104, 78);
            isolation.Padding = new Padding(2, 12, 0, 12);
            AddFullRow(form, isolation, 11);

            var help = new Label();
            help.Text =
                "使用流程：\r\n" +
                "1. 设置主模型；需要 /model 热切换时先点“获取模型列表”。\r\n" +
                "2. 中文输入异常时保持兼容模式勾选；需要时填写额外启动参数。\r\n" +
                "3. 点击“保存并启动 CLI”。\r\n" +
                "4. 以后只从本程序启动需要该配置的 Codex CLI；历史会话在“会话管理”页继续。\r\n" +
                "5. Codex 桌面端继续使用原全局 config.toml。";
            help.AutoSize = true;
            help.ForeColor = Color.FromArgb(65, 75, 92);
            help.Padding = new Padding(2, 12, 0, 8);
            AddFullRow(form, help, 12);

            page.Controls.Add(WrapScrollable(form));
            return page;
        }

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
            lvProfiles.Columns.Add("名称", 200);
            lvProfiles.Columns.Add("主模型", 250);
            lvProfiles.Columns.Add("修改时间", 150);
            lvProfiles.Columns.Add("状态", 90);
            lvProfiles.SelectedIndexChanged += delegate { UpdateProfileActionButtons(); };
            lvProfiles.DoubleClick += delegate { LoadSelectedProfile(); };

            var buttons = new FlowLayoutPanel();
            buttons.Dock = DockStyle.Bottom;
            buttons.Height = 46;
            buttons.FlowDirection = FlowDirection.LeftToRight;
            buttons.Padding = new Padding(4, 6, 4, 4);
            var btnRefreshProfiles = MakeButton("刷新", NeutralSurface, Ink, 90);
            btnRefreshProfiles.Click += delegate { RefreshProfiles(); };
            btnLoadProfile = MakeButton("载入到表单", Accent, Color.White, 112);
            btnLoadProfile.Click += delegate { LoadSelectedProfile(); };
            btnDuplicateProfile = MakeButton("复制为新 Profile", AccentSurface, Accent, 136);
            btnDuplicateProfile.Click += delegate { DuplicateSelectedProfile(); };
            btnDeleteProfile = MakeButton("删除", NeutralSurface, WarningInk, 90);
            btnDeleteProfile.Click += delegate { DeleteSelectedProfile(); };
            btnRevealProfile = MakeButton("在资源管理器中显示", NeutralSurface, Ink, 150);
            btnRevealProfile.Click += delegate { RevealSelectedProfile(); };
            buttons.Controls.Add(btnRefreshProfiles);
            buttons.Controls.Add(btnLoadProfile);
            buttons.Controls.Add(btnDuplicateProfile);
            buttons.Controls.Add(btnDeleteProfile);
            buttons.Controls.Add(btnRevealProfile);

            lblProfilesHint = new Label();
            lblProfilesHint.Dock = DockStyle.Top;
            lblProfilesHint.AutoSize = true;
            lblProfilesHint.ForeColor = Color.FromArgb(112, 122, 140);
            lblProfilesHint.Padding = new Padding(2, 8, 8, 2);

            page.Controls.Add(lvProfiles);
            page.Controls.Add(buttons);
            page.Controls.Add(lblProfilesHint);
            UpdateProfileActionButtons();
            return page;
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
                        item.ForeColor = Color.FromArgb(150, 150, 150);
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
                string content = File.ReadAllText(summary.FilePath, System.Text.Encoding.UTF8);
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
                cmbProviderMode.SelectedIndex = 0;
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
            chkSlimCli.Checked = parsed.SlimFeatures;
            chkUnixShell.Checked = parsed.DeveloperInstructions != null &&
                parsed.DeveloperInstructions.Contains(ShellEnvironment.InstructionsMarker);
            UpdateUnixShellEnabledState();

            UpdateEnabledState();
            UpdateProfilePathLabel();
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

        private static void Process_StartExplorer(string arguments)
        {
            var psi = new System.Diagnostics.ProcessStartInfo();
            psi.FileName = "explorer.exe";
            psi.Arguments = arguments;
            psi.UseShellExecute = true;
            System.Diagnostics.Process.Start(psi);
        }

        private static string QuotePath(string value)
        {
            return "\"" + (value ?? "").Replace("\"", "\\\"") + "\"";
        }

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
            lvSessions.Columns.Add("时间", 130);
            lvSessions.Columns.Add("提供商", 120);
            lvSessions.Columns.Add("工作目录", 230);
            lvSessions.Columns.Add("会话 ID", 90);
            lvSessions.SelectedIndexChanged += delegate { UpdateSessionActionButtons(); };
            lvSessions.DoubleClick += delegate { LaunchSelectedSession(false); };

            var buttons = new FlowLayoutPanel();
            buttons.Dock = DockStyle.Bottom;
            buttons.AutoSize = true;
            buttons.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            buttons.WrapContents = true;
            buttons.FlowDirection = FlowDirection.LeftToRight;
            buttons.Padding = new Padding(4, 6, 4, 0);

            var btnRefreshSessions = MakeButton("刷新", neutralBack, neutralFore, 70);
            btnRefreshSessions.Click += delegate { RefreshSessions(); };
            btnResumeSession = MakeButton("继续会话", Accent, Color.White, 96);
            btnResumeSession.Click += delegate { LaunchSelectedSession(false); };
            var btnResumeLast = MakeButton("继续最近", AccentSurface, Accent, 96);
            btnResumeLast.Click += delegate { ResumeLastSession(); };
            btnForkSession = MakeButton("分支继续", neutralBack, neutralFore, 96);
            btnForkSession.Click += delegate { LaunchSelectedSession(true); };
            btnRenameSession = MakeButton("重命名", neutralBack, neutralFore, 80);
            btnRenameSession.Click += delegate { RenameSelectedSession(); };
            btnArchiveSession = MakeButton("归档", neutralBack, neutralFore, 70);
            btnArchiveSession.Click += delegate { ArchiveSelectedSession(); };
            btnDeleteSession = MakeButton("彻底删除", neutralBack, WarningInk, 90);
            btnDeleteSession.Click += delegate { DeleteSelectedSession(); };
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
                button.Margin = new Padding(8, 0, 0, 6);
                buttons.Controls.Add(button);
            }

            var tips = new ToolTip();
            tips.SetToolTip(btnResumeSession, "codex resume <会话ID>（在会话原工作目录打开）");
            tips.SetToolTip(btnResumeLast, "codex resume --last（按“工作目录”设置选取最近会话）");
            tips.SetToolTip(btnForkSession, "codex fork <会话ID>（从该会话分叉出新会话，原会话不变）");
            tips.SetToolTip(btnRenameSession, "当前 codex 没有 rename 子命令：向 session_index.jsonl 追加新名称");
            tips.SetToolTip(btnArchiveSession, "codex archive <会话ID>（可用 codex unarchive 恢复）");
            tips.SetToolTip(btnDeleteSession, "codex delete --force <会话ID>（不可恢复）");
            tips.SetToolTip(btnImportSessions, "把 ~/.codex 中的 CLI 会话复制到隔离目录（原文件不动）");

            var filterPanel = new TableLayoutPanel();
            filterPanel.Dock = DockStyle.Top;
            filterPanel.Height = 38;
            filterPanel.ColumnCount = 2;
            filterPanel.RowCount = 1;
            filterPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150F));
            filterPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            filterPanel.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            var filterLabel = new Label();
            filterLabel.Text = "筛选（名称/目录/ID）";
            filterLabel.Dock = DockStyle.Fill;
            filterLabel.TextAlign = ContentAlignment.MiddleLeft;
            txtSessionFilter = MakeTextBox("");
            txtSessionFilter.TextChanged += delegate { PopulateSessions(); };
            filterPanel.Controls.Add(filterLabel, 0, 0);
            filterPanel.Controls.Add(txtSessionFilter, 1, 0);

            lblSessionsHint = new Label();
            lblSessionsHint.Dock = DockStyle.Top;
            lblSessionsHint.AutoSize = true;
            lblSessionsHint.MaximumSize = new Size(820, 0);
            lblSessionsHint.ForeColor = Color.FromArgb(112, 122, 140);
            lblSessionsHint.Padding = new Padding(2, 8, 8, 2);

            page.Controls.Add(lvSessions);
            page.Controls.Add(buttons);
            page.Controls.Add(filterPanel);
            page.Controls.Add(lblSessionsHint);
            UpdateSessionActionButtons();
            return page;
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
                    if (unnamed) item.ForeColor = Color.FromArgb(112, 122, 140);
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
            lblStatus.Text = (IsolationOn() ? "隔离目录" : "共享库（仅 CLI）") + "共 " +
                loadedSessions.Count + " 个会话" +
                (filter.Length > 0 ? "，筛选后显示 " + lvSessions.Items.Count + " 个" : "") + "。";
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

        private void UpdateSessionActionButtons()
        {
            bool has = SelectedSession() != null;
            btnResumeSession.Enabled = has;
            btnForkSession.Enabled = has;
            btnRenameSession.Enabled = has;
            btnArchiveSession.Enabled = has;
            btnDeleteSession.Enabled = has;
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
            SessionSummary session = SelectedSession();
            if (session == null) return;
            string newName = InputDialog.Show(this, "重命名会话",
                "新名称（写入 session_index.jsonl；codex 自带列表是否同步取决于其版本）：",
                session.Name ?? "");
            if (newName == null) return;
            try
            {
                SessionStore.Rename(CurrentHome(), session.Id, newName);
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

        /// <summary>隐藏运行一条 codex 会话命令；失败时把 codex 的原始输出展示给用户。</summary>
        private bool RunSessionCommandWithUi(Func<SessionCommandResult> runCommand, string actionName,
            string commandDescription)
        {
            Cursor previous = Cursor;
            Cursor = Cursors.WaitCursor;
            try
            {
                SessionCommandResult result = runCommand();
                if (result.ExitCode == 0) return true;
                string output = (result.Output ?? "").Trim();
                if (output.Length > 4000) output = output.Substring(output.Length - 4000);
                lblStatus.Text = actionName + "失败。";
                MessageBox.Show(this,
                    commandDescription + "\r\n\r\n" + (output.Length == 0 ? "（codex 没有输出）" : output),
                    actionName + "失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
            catch (Exception ex)
            {
                lblStatus.Text = actionName + "失败：" + ex.Message;
                MessageBox.Show(this, ex.Message, actionName + "失败",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
            finally
            {
                Cursor = previous;
            }
        }

        private void ArchiveSelectedSession()
        {
            SessionSummary session = SelectedSession();
            if (session == null) return;
            var answer = MessageBox.Show(this,
                "归档会话 " + SessionLabel(session) + "？\r\n\r\n" +
                "归档后不再出现在列表和 resume 中，可用 codex unarchive " + session.Id + " 恢复。",
                "归档会话", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes) return;
            bool ok = RunSessionCommandWithUi(delegate
            {
                return CodexLauncher.ArchiveSession(CaptureSettings(), modelCatalogPath, loadedSessionsHome, session.Id);
            }, "归档", "会话 ID：" + session.Id);
            if (!ok) return;
            RefreshSessions();
            lblStatus.Text = "已归档会话：" + SessionLabel(session);
        }

        private void DeleteSelectedSession()
        {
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
            List<string> arguments = CodexLauncher.DeleteArguments(session.Id);
            bool ok = RunSessionCommandWithUi(delegate
            {
                return CodexLauncher.RunSessionCommand(CaptureSettings(), modelCatalogPath, arguments);
            }, "删除", "codex " + String.Join(" ", arguments));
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
            if (!IsolationOn()) return;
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

        // ---------- 设置与表单互转 ----------

        private AppSettings CaptureSettings()
        {
            var settings = new AppSettings();
            settings.Profile = txtProfile.Text;
            settings.ProviderModeIndex = cmbProviderMode.SelectedIndex;
            settings.ProviderId = txtProviderId.Text;
            settings.ProviderName = txtProviderName.Text;
            settings.Model = cmbModel.Text.Trim();
            settings.BaseUrl = txtBaseUrl.Text;
            settings.MainKeyEnv = txtMainKeyEnv.Text;
            settings.MainApiKey = txtMainApiKey.Text;
            settings.Reasoning = preferredReasoning;
            settings.ServiceTier = preferredSpeed;
            settings.SupportsWebSockets = chkSupportsWebSockets.Checked;
            settings.WorkDir = txtWorkDir.Text;
            settings.CodexPath = txtCodexPath.Text;
            settings.LaunchArgs = txtLaunchArgs.Text;
            settings.LaunchPermissions = SelectedLaunchPermissions();
            settings.NoAltScreen = chkNoAltScreen.Checked;
            settings.SlimCli = chkSlimCli.Checked;
            settings.UnixShellEnabled = chkUnixShell.Checked;
            settings.BashPath = txtBashPath.Text;
            settings.SessionIsolationEnabled = chkSessionIsolation.Checked;
            settings.SessionIsolationHome = txtIsolationHome.Text.Trim();
            var preset = cmbSavedProvider == null
                ? null : cmbSavedProvider.SelectedItem as ProviderPreset;
            settings.SelectedProviderId = preset == null ? "" : preset.ProviderId;
            settings.SelectedModel = preset == null ? "" : preset.Model;
            return settings;
        }

        private void ApplySettings(AppSettings settings)
        {
            txtProfile.Text = settings.Profile;
            if (settings.ProviderModeIndex >= 0 && settings.ProviderModeIndex < cmbProviderMode.Items.Count)
                cmbProviderMode.SelectedIndex = settings.ProviderModeIndex;
            txtProviderId.Text = settings.ProviderId;
            txtProviderName.Text = settings.ProviderName;
            cmbModel.Text = settings.Model;
            txtBaseUrl.Text = settings.BaseUrl;
            txtMainKeyEnv.Text = settings.MainKeyEnv;
            txtMainApiKey.Text = settings.MainApiKey;
            chkShowMainApiKey.Checked = false;
            RestoreModelOptions(settings.Reasoning, settings.ServiceTier);
            chkSupportsWebSockets.Checked = settings.SupportsWebSockets;
            if (!String.IsNullOrWhiteSpace(settings.WorkDir))
                txtWorkDir.Text = settings.WorkDir;
            txtCodexPath.Text = settings.CodexPath;
            txtLaunchArgs.Text = settings.LaunchArgs;
            cmbLaunchPermissions.SelectedItem = settings.LaunchPermissions;
            chkNoAltScreen.Checked = settings.NoAltScreen;
            chkSlimCli.Checked = settings.SlimCli;
            chkUnixShell.Checked = settings.UnixShellEnabled;
            txtBashPath.Text = settings.BashPath;
            UpdateUnixShellEnabledState();
            txtIsolationHome.Text = settings.SessionIsolationHome ?? "";
            chkSessionIsolation.Checked = settings.SessionIsolationEnabled;
            UpdateIsolationState();
        }

        // ---------- 候选 API 库 ----------

        private void SavedProviderChanged()
        {
            if (refreshingProviders || cmbSavedProvider == null) return;
            var preset = cmbSavedProvider.SelectedItem as ProviderPreset;
            if (preset == null) return;

            cmbProviderMode.SelectedIndex = 0;
            txtProviderId.Text = preset.ProviderId;
            txtProviderName.Text = preset.DisplayName;
            cmbModel.Text = preset.Model;
            txtBaseUrl.Text = preset.BaseUrl;
            txtMainKeyEnv.Text = preset.KeyEnvironmentName;
            txtMainApiKey.Text = "";
            chkShowMainApiKey.Checked = false;
            if (!String.IsNullOrWhiteSpace(preset.ProtectedApiKey))
            {
                try
                {
                    txtMainApiKey.Text = Crypto.UnprotectSecret(preset.ProtectedApiKey);
                }
                catch (Exception ex)
                {
                    lblStatus.Text = "已载入 API，但 Key 无法解密：" + ex.Message;
                    UpdateEnabledState();
                    MessageBox.Show(
                        "API 配置已载入，但保存的 Key 无法由当前 Windows 用户解密。请重新输入 Key 并更新该候选 API。",
                        "Key 解密失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }
            UpdateEnabledState();
            lblStatus.Text = "已选用候选 API：" + preset.DisplayName;
        }

        private void SaveCurrentProviderPreset()
        {
            try
            {
                if (cmbProviderMode.SelectedIndex != 0)
                    throw new InvalidOperationException("OpenAI 内置提供商不需要保存到第三方 API 候选库。");
                ValidateProviderFields();
                Require(cmbModel.Text, "主模型 ID");

                string id = txtProviderId.Text.Trim();
                string model = cmbModel.Text.Trim();
                ProviderStore.ValidateGroupCompatibility(providerStore.Presets, id, model,
                    txtBaseUrl.Text, txtMainKeyEnv.Text, txtMainApiKey.Text);
                ProviderPreset preset = providerStore.Find(id, model);
                bool replacing = preset != null;
                if (replacing)
                {
                    var answer = MessageBox.Show(
                        "候选模型 “" + preset.DisplayName + " · " + preset.Model +
                        "” 已存在，是否用当前内容更新？",
                        "更新候选模型", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                    if (answer != DialogResult.Yes) return;
                }
                else
                {
                    preset = new ProviderPreset();
                    providerStore.Presets.Add(preset);
                }

                preset.ProviderId = id;
                preset.DisplayName = txtProviderName.Text.Trim();
                preset.Model = model;
                preset.BaseUrl = txtBaseUrl.Text.Trim();
                preset.KeyEnvironmentName = txtMainKeyEnv.Text.Trim();
                preset.ProtectedApiKey = String.IsNullOrWhiteSpace(txtMainApiKey.Text)
                    ? "" : Crypto.ProtectSecret(txtMainApiKey.Text);

                ProviderStore.Sort(providerStore.Presets);
                providerStore.Save();
                RefreshProviderChoices(id, model);
                SaveSettings();
                lblStatus.Text = (replacing ? "已更新候选 API：" : "已保存候选 API：") + preset.DisplayName;
            }
            catch (Exception ex)
            {
                lblStatus.Text = "候选 API 保存失败：" + ex.Message;
                MessageBox.Show(ex.Message, "无法保存候选 API", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void DeleteSelectedProviderPreset()
        {
            var preset = cmbSavedProvider == null
                ? null : cmbSavedProvider.SelectedItem as ProviderPreset;
            if (preset == null)
            {
                MessageBox.Show("请先选择要删除的候选 API。", "未选择",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            var answer = MessageBox.Show(
                "确定删除候选 API “" + preset.DisplayName + "”及其加密 Key？\r\n\r\n" +
                "已经生成的 CLI Profile 不会被删除。",
                "确认删除", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
            if (answer != DialogResult.Yes) return;

            providerStore.Presets.Remove(preset);
            txtMainApiKey.Text = "";
            chkShowMainApiKey.Checked = false;
            providerStore.Save();
            RefreshProviderChoices(null);
            SaveSettings();
            lblStatus.Text = "已删除候选 API：" + preset.DisplayName;
        }

        private void RefreshProviderChoices(string selectedProviderId, string selectedModel = null, bool applyPreset = true)
        {
            if (cmbSavedProvider == null) return;
            refreshingProviders = true;
            try
            {
                cmbSavedProvider.Items.Clear();
                cmbSavedProvider.Items.Add("（未选择：使用当前手动配置）");
                int selectedIndex = 0;
                for (int i = 0; i < providerStore.Presets.Count; i++)
                {
                    cmbSavedProvider.Items.Add(providerStore.Presets[i]);
                    if (!String.IsNullOrWhiteSpace(selectedProviderId) &&
                        String.Equals(providerStore.Presets[i].ProviderId, selectedProviderId,
                            StringComparison.OrdinalIgnoreCase) &&
                        (String.IsNullOrWhiteSpace(selectedModel) ||
                         String.Equals(providerStore.Presets[i].Model, selectedModel,
                             StringComparison.OrdinalIgnoreCase)))
                        selectedIndex = i + 1;
                }
                cmbSavedProvider.SelectedIndex = selectedIndex;
            }
            finally
            {
                refreshingProviders = false;
            }
            if (applyPreset && cmbSavedProvider.SelectedItem is ProviderPreset) SavedProviderChanged();
        }

        // ---------- 获取提供商模型列表 ----------

        private void FetchProviderModels()
        {
            try
            {
                if (cmbProviderMode.SelectedIndex != 0)
                {
                    RefreshModelChoices();
                    lblStatus.Text = "已载入内置模型列表。";
                    return;
                }
                ValidateProviderFields();

                string providerId = txtProviderId.Text.Trim();
                string baseUrl = txtBaseUrl.Text.Trim();
                string keyEnv = txtMainKeyEnv.Text.Trim();
                string apiKey = txtMainApiKey.Text;
                if (String.IsNullOrWhiteSpace(apiKey))
                {
                    if (String.IsNullOrWhiteSpace(keyEnv))
                        throw new InvalidOperationException("没有可用的 API Key。");
                    apiKey = Environment.GetEnvironmentVariable(keyEnv);
                    if (String.IsNullOrWhiteSpace(apiKey))
                        throw new InvalidOperationException(
                            "环境变量 " + keyEnv + " 不存在或为空；请直接填写 API Key 后重试。");
                }

                lblStatus.Text = "正在从提供商获取模型列表…";
                var models = ProviderModels.FetchModelIds(baseUrl, apiKey, 15000);

                providerStore.SaveFetched(providerId, baseUrl, models);
                RefreshModelChoices();
                lblStatus.Text = "已获取 " + models.Count + " 个模型（提供商 " + providerId + "）。" +
                    (providerStore.LastExportError == null ? "" : " CLI 模型目录导出失败：" + providerStore.LastExportError);
                cmbModel.Focus();
                cmbModel.DroppedDown = true;
            }
            catch (Exception ex)
            {
                lblStatus.Text = "获取模型列表失败：" + ex.Message;
                MessageBox.Show(this, ex.Message, "获取模型列表失败",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        // ---------- 状态与校验 ----------

        private void UpdateEnabledState()
        {
            bool custom = cmbProviderMode != null && cmbProviderMode.SelectedIndex == 0;
            if (txtProviderId != null) txtProviderId.Enabled = custom;
            if (txtProviderName != null) txtProviderName.Enabled = custom;
            if (txtBaseUrl != null) txtBaseUrl.Enabled = custom;
            if (txtMainKeyEnv != null) txtMainKeyEnv.Enabled = custom;
            if (txtMainApiKey != null) txtMainApiKey.Enabled = custom;
            if (chkShowMainApiKey != null) chkShowMainApiKey.Enabled = custom;
            if (chkSupportsWebSockets != null) chkSupportsWebSockets.Enabled = custom;
            UpdateUnixShellEnabledState();
        }

        private void UpdateUnixShellEnabledState()
        {
            if (txtBashPath == null || chkUnixShell == null) return;
            txtBashPath.Enabled = chkUnixShell.Checked;
        }

        private void UpdateProfilePathLabel()
        {
            if (lblProfilePath == null || txtProfile == null) return;
            try
            {
                lblProfilePath.Text = "配置文件：" + GetProfilePath(false) +
                    (IsolationOn() ? "（会话隔离目录）" : "");
            }
            catch (Exception ex)
            {
                lblProfilePath.Text = "配置文件：（" + ex.Message + "）";
            }
        }

        private bool IsolationOn()
        {
            return chkSessionIsolation != null && chkSessionIsolation.Checked;
        }

        /// <summary>
        /// 当前生效的 CODEX_HOME：隔离开关关闭 = 官方 ~/.codex，开启 = 隔离目录。
        /// Profile 落盘、Profile 管理、会话列举全部以它为准。隔离目录填写非法时抛出异常。
        /// </summary>
        private string CurrentHome()
        {
            if (!IsolationOn()) return codexHome;
            return CodexHomes.ResolveIsolatedHome(
                txtIsolationHome == null ? "" : txtIsolationHome.Text);
        }

        /// <summary>隔离开关或目录变化后，同步各处依赖 home 的显示。</summary>
        private void UpdateIsolationState()
        {
            bool on = IsolationOn();
            if (txtIsolationHome != null) txtIsolationHome.Enabled = on;
            if (btnBrowseIsolationHome != null) btnBrowseIsolationHome.Enabled = on;
            UpdateProfilePathLabel();

            string homeText;
            try { homeText = CurrentHome(); }
            catch { homeText = "（隔离目录无效）"; }
            if (lblProfilesHint != null)
                lblProfilesHint.Text = "列出 " + homeText +
                    " 下由本工具生成的全部 Profile（按首行标记识别" +
                    (on ? "；当前为会话隔离目录" : "") +
                    "）。双击条目可载入到表单；API Key 与启动选项不会随之改变。";
            if (lblSessionsHint != null)
                lblSessionsHint.Text = on
                    ? "会话隔离已开启：列出隔离目录 " + homeText + " 中的全部会话，官方/桌面端看不到它们。" +
                      "双击 = 继续会话。归档后可在该 CODEX_HOME 下用 codex unarchive <ID> 恢复；" +
                      "“导入共享库 CLI 会话”只复制、不改动 ~/.codex 中的原文件。"
                    : "共享模式：仅列出 ~/.codex 中由 CLI 创建的会话（originator = codex-tui），桌面端会话不显示也不受影响。" +
                      "双击 = 继续会话。归档后可用 codex unarchive <ID> 恢复。";
            if (btnImportSessions != null) btnImportSessions.Visible = on;
        }

        private void BrowseIsolationHome()
        {
            using (var dialog = new FolderBrowserDialog())
            {
                dialog.Description = "选择会话隔离目录（独立的 CODEX_HOME）";
                dialog.ShowNewFolderButton = true;
                try
                {
                    string current = CodexHomes.ResolveIsolatedHome(txtIsolationHome.Text);
                    if (Directory.Exists(current)) dialog.SelectedPath = current;
                }
                catch
                {
                }
                if (dialog.ShowDialog(this) == DialogResult.OK)
                    txtIsolationHome.Text = dialog.SelectedPath;
            }
        }

        private string GetProfilePath(bool validate)
        {
            string name = txtProfile == null ? "cli-managed" : txtProfile.Text.Trim();
            if (validate && !Regex.IsMatch(name, "^[A-Za-z0-9_-]+$"))
                throw new InvalidOperationException("Profile 名称只能包含字母、数字、下划线和连字符。");
            if (name.Length == 0) name = "cli-managed";
            return Path.Combine(CurrentHome(), name + ".config.toml");
        }

        private void ValidateInputs(AppSettings settings)
        {
            GetProfilePath(true);
            if (IsolationOn())
                CodexHomes.ValidateIsolatedHome(CurrentHome(), codexHome);
            Require(cmbModel.Text, "主模型 ID");
            Require(txtWorkDir.Text, "CLI 工作目录");
            if (!Directory.Exists(txtWorkDir.Text.Trim()))
                throw new InvalidOperationException("CLI 工作目录不存在。");
            if (!String.IsNullOrWhiteSpace(txtCodexPath.Text) &&
                !File.Exists(txtCodexPath.Text.Trim()))
                throw new InvalidOperationException("指定的 Codex 可执行文件不存在：" + txtCodexPath.Text.Trim());
            if (chkUnixShell.Checked)
                CodexLauncher.ResolveBashPath(settings);
            CodexLauncher.BuildLaunchArguments(settings, null);

            if (cmbProviderMode.SelectedIndex == 0)
                ValidateProviderFields();
        }

        private void ValidateProviderFields()
        {
            Require(txtProviderId.Text, "提供商 ID");
            if (!Regex.IsMatch(txtProviderId.Text.Trim(), "^[A-Za-z0-9_-]+$"))
                throw new InvalidOperationException("提供商 ID 只能包含字母、数字、下划线和连字符。");
            string providerId = txtProviderId.Text.Trim();
            if (String.Equals(providerId, "openai", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(providerId, "ollama", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(providerId, "lmstudio", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("自定义提供商 ID 不能使用保留名称 openai、ollama 或 lmstudio。");
            Require(txtProviderName.Text, "提供商显示名称");
            Require(txtBaseUrl.Text, "主模型 API Base URL");
            Uri parsed;
            if (!Uri.TryCreate(txtBaseUrl.Text.Trim(), UriKind.Absolute, out parsed) ||
                (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
                throw new InvalidOperationException("主模型 API Base URL 必须是有效的 http/https 地址。");
            if (String.IsNullOrWhiteSpace(txtMainKeyEnv.Text))
            {
                if (String.IsNullOrWhiteSpace(txtMainApiKey.Text))
                    throw new InvalidOperationException("密钥环境变量留空时，必须填写 API Key。");
            }
            else
            {
                TomlGenerator.ValidateEnvName(txtMainKeyEnv.Text.Trim(), "主模型密钥环境变量");
            }
        }

        private static void Require(string value, string label)
        {
            if (String.IsNullOrWhiteSpace(value))
                throw new InvalidOperationException(label + "不能为空。");
        }

        // ---------- 保存 / 测试 / 启动 ----------

        private bool SaveProfile(bool showSuccess)
        {
            try
            {
                AppSettings settings = CaptureSettings();
                ValidateInputs(settings);
                CodexModelCatalog.Validate(settings);
                string home = CurrentHome();
                Directory.CreateDirectory(home);
                string path = GetProfilePath(true);
                // 两个 home 的全局 config.toml 都不允许被本程序写入。
                if (CodexHomes.SamePath(path, Path.Combine(codexHome, "config.toml")) ||
                    CodexHomes.SamePath(path, Path.Combine(home, "config.toml")))
                    throw new InvalidOperationException("拒绝写入全局 config.toml。");

                if (File.Exists(path))
                {
                    string existing = File.ReadAllText(path, System.Text.Encoding.UTF8);
                    if (!existing.StartsWith(TomlGenerator.ManagedMarker, StringComparison.Ordinal))
                    {
                        var answer = MessageBox.Show(
                            "目标 Profile 已存在且不是本程序生成的文件。是否覆盖？\r\n\r\n" + path +
                            "\r\n\r\n（原文件会保留为 .bak 备份）",
                            "确认覆盖", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                        if (answer != DialogResult.Yes) return false;
                    }
                }

                string apiCatalogPath = null;
                if (CodexModelCatalog.NeedsSpeedCatalog(settings))
                {
                    string speed = CodexModelCatalog.NormalizeSpeed(settings.ServiceTier);
                    string catalog = CodexModelCatalog.WithApiSpeed(CodexModelCatalog.ReadBundled(settings.CodexPath), settings.Model, speed);
                    apiCatalogPath = Path.Combine(Path.GetDirectoryName(modelCatalogPath), "api-models", settings.Model + "." + speed + ".json");
                    Directory.CreateDirectory(Path.GetDirectoryName(apiCatalogPath));
                    if (!File.Exists(apiCatalogPath) || File.ReadAllText(apiCatalogPath) != catalog)
                        AtomicFile.WriteAllText(apiCatalogPath, catalog);
                }
                AtomicFile.WriteAllText(path, TomlGenerator.Build(settings, apiCatalogPath));
                SettingsStore.Save(settingsPath, settings);
                lblStatus.Text = "已保存 CLI Profile：" + path;
                if (showSuccess)
                    MessageBox.Show("配置已保存" + (IsolationOn() ? "到会话隔离目录" : "") +
                        "。桌面端全局 config.toml 未被修改。",
                        "保存成功", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return true;
            }
            catch (Exception ex)
            {
                lblStatus.Text = "保存失败：" + ex.Message;
                MessageBox.Show(ex.Message, "无法保存", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }

        private void ValidateProfile()
        {
            if (!SaveProfile(false)) return;
            var confirmation = MessageBox.Show(
                "测试会向当前主模型发送一条很短的 CONFIG_OK 请求，可能产生少量 API 用量。是否继续？",
                "测试主模型", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (confirmation != DialogResult.Yes) return;
            try
            {
                string combined = CodexLauncher.Validate(CaptureSettings(), modelCatalogPath);
                lblStatus.Text = "配置验证通过";
                if (combined.Length > 5000) combined = combined.Substring(combined.Length - 5000);
                MessageBox.Show(String.IsNullOrWhiteSpace(combined) ? "主模型测试通过。" : combined,
                    "验证结果", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                lblStatus.Text = "验证失败：" + ex.Message;
                MessageBox.Show(ex.Message, "验证失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void SaveAndLaunch()
        {
            if (!SaveProfile(false)) return;
            try
            {
                AppSettings settings = CaptureSettings();
                CodexLauncher.Launch(settings, modelCatalogPath);
                lblStatus.Text = "已启动 Codex CLI（Profile：" + settings.Profile.Trim() +
                    "，权限：" + settings.LaunchPermissions.DisplayName +
                    (settings.NoAltScreen ? "，中文输入兼容模式" : "") +
                    (settings.SessionIsolationEnabled ? "，会话隔离" : "") + "）" +
                    IsolationLoginHint(settings);
            }
            catch (Exception ex)
            {
                lblStatus.Text = "启动失败：" + ex.Message;
                MessageBox.Show(ex.Message, "启动失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void SaveSettings()
        {
            try
            {
                SettingsStore.Save(settingsPath, CaptureSettings());
            }
            catch (Exception ex)
            {
                lblStatus.Text = "设置保存失败：" + ex.Message;
            }
        }

        // ---------- 浏览与定位 ----------

        private void BrowseWorkDirectory()
        {
            using (var dialog = new FolderBrowserDialog())
            {
                dialog.Description = "选择 Codex CLI 工作目录";
                if (Directory.Exists(txtWorkDir.Text)) dialog.SelectedPath = txtWorkDir.Text;
                if (dialog.ShowDialog(this) == DialogResult.OK) txtWorkDir.Text = dialog.SelectedPath;
            }
        }

        private void BrowseCodexExecutable()
        {
            using (var dialog = new OpenFileDialog())
            {
                dialog.Title = "选择 Codex CLI 可执行文件";
                dialog.Filter = "可执行文件 (*.exe)|*.exe|所有文件 (*.*)|*.*";
                dialog.CheckFileExists = true;
                if (File.Exists(txtCodexPath.Text)) dialog.FileName = txtCodexPath.Text;
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    txtCodexPath.Text = dialog.FileName;
                }
            }
        }

        private void BrowseBashExecutable()
        {
            using (var dialog = new OpenFileDialog())
            {
                dialog.Title = "选择 Git Bash 的 bash.exe";
                dialog.Filter = "bash (bash.exe)|bash.exe|可执行文件 (*.exe)|*.exe|所有文件 (*.*)|*.*";
                dialog.CheckFileExists = true;
                if (File.Exists(txtBashPath.Text)) dialog.FileName = txtBashPath.Text;
                if (dialog.ShowDialog(this) == DialogResult.OK) txtBashPath.Text = dialog.FileName;
            }
        }

        private void OpenProfileLocation()
        {
            try
            {
                string home = CurrentHome();
                Directory.CreateDirectory(home);
                string path = GetProfilePath(false);
                if (File.Exists(path))
                    Process_StartExplorer("/select," + QuotePath(path));
                else
                    Process_StartExplorer(QuotePath(home));
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, "无法打开", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        // ---------- UI 辅助 ----------

        private static void DrawNavigationTab(object sender, DrawItemEventArgs args)
        {
            var tabs = (TabControl)sender;
            if (args.Index < 0) return;
            bool selected = args.Index == tabs.SelectedIndex;
            using (var background = new SolidBrush(selected ? AccentSurface : Canvas))
                args.Graphics.FillRectangle(background, args.Bounds);
            if (selected)
            {
                int lineHeight = Math.Max(2, (int)(args.Graphics.DpiY / 48));
                using (var underline = new SolidBrush(Accent))
                    args.Graphics.FillRectangle(underline, args.Bounds.Left,
                        args.Bounds.Bottom - lineHeight, args.Bounds.Width, lineHeight);
            }
            TextRenderer.DrawText(args.Graphics, tabs.TabPages[args.Index].Text, tabs.Font,
                args.Bounds, selected ? Accent : Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            if ((args.State & DrawItemState.Focus) != 0)
                ControlPaint.DrawFocusRectangle(args.Graphics, Rectangle.Inflate(args.Bounds, -4, -4));
        }

        private static TabPage MakePage(string title)
        {
            var page = new TabPage(title);
            page.BackColor = Color.White;
            page.Padding = new Padding(12);
            return page;
        }

        private static TableLayoutPanel MakeFormTable()
        {
            var form = new TableLayoutPanel();
            form.Dock = DockStyle.Top;
            form.AutoSize = true;
            form.ColumnCount = 2;
            form.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 148F));
            form.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            form.Padding = new Padding(12, 10, 18, 20);
            return form;
        }

        private static Control WrapScrollable(Control child)
        {
            var panel = new Panel();
            panel.Dock = DockStyle.Fill;
            panel.AutoScroll = true;
            panel.BackColor = Color.White;
            panel.Controls.Add(child);
            return panel;
        }

        private static TextBox MakeTextBox(string text)
        {
            var box = new TextBox();
            box.Text = text;
            box.Dock = DockStyle.Top;
            box.BorderStyle = BorderStyle.FixedSingle;
            box.Margin = new Padding(3, 4, 3, 2);
            return box;
        }

        private static Button MakeButton(string text, Color back, Color fore, int width, string glyph = null)
        {
            var button = new Button();
            button.Text = text;
            button.Width = width;
            button.Height = 36;
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderSize = 0;
            button.FlatAppearance.MouseOverBackColor = ControlPaint.Light(back, 0.30F);
            button.FlatAppearance.MouseDownBackColor = ControlPaint.Dark(back, 0.05F);
            button.BackColor = back;
            button.ForeColor = fore;
            button.Margin = new Padding(8, 0, 0, 0);
            if (glyph != null) ApplyButtonIcon(button, glyph);
            return button;
        }

        private static void ApplyButtonIcon(Button button, string glyph)
        {
            using (var font = new Font("Segoe MDL2 Assets", 9F))
            using (var screen = Graphics.FromHwnd(IntPtr.Zero))
            {
                if (font.Name != "Segoe MDL2 Assets") return;
                int size = (int)Math.Ceiling(16 * screen.DpiX / 96);
                var image = new Bitmap(size, size);
                image.SetResolution(screen.DpiX, screen.DpiY);
                using (var graphics = Graphics.FromImage(image))
                using (var brush = new SolidBrush(button.ForeColor))
                using (var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    graphics.DrawString(glyph, font, brush, new RectangleF(0, 0, size, size), format);
                }
                button.Image = image;
                button.TextImageRelation = TextImageRelation.ImageBeforeText;
                button.Disposed += delegate { image.Dispose(); };
            }
        }

        private static void AddSection(TableLayoutPanel form, string title, int row)
        {
            AddFullRow(form, new Label
            {
                Text = title, ForeColor = Accent, Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold),
                AutoSize = true, Padding = new Padding(0, 5, 0, 2)
            }, row);
        }

        private static void AddRow(TableLayoutPanel form, string label, Control control,
            string help, int row)
        {
            form.RowCount = Math.Max(form.RowCount, row + 1);
            form.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var left = new Label();
            left.Text = label;
            left.AutoSize = true;
            left.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
            left.ForeColor = Ink;
            left.Padding = new Padding(0, 5, 0, 0);
            left.Margin = new Padding(2, 3, 8, 4);

            var right = new TableLayoutPanel();
            right.Dock = DockStyle.Fill;
            right.AutoSize = true;
            right.ColumnCount = 1;
            right.RowCount = String.IsNullOrEmpty(help) ? 1 : 2;
            right.Margin = new Padding(0, 0, 0, 5);
            control.Dock = DockStyle.Top;
            right.Controls.Add(control, 0, 0);
            if (right.RowCount == 2)
            {
                var hint = new Label { Text = help, AutoSize = true, ForeColor = Muted, Padding = new Padding(2, 1, 0, 1) };
                right.Controls.Add(hint, 0, 1);
            }
            form.Controls.Add(left, 0, row);
            form.Controls.Add(right, 1, row);
        }

        private static void AddFullRow(TableLayoutPanel form, Control control, int row)
        {
            form.RowCount = Math.Max(form.RowCount, row + 1);
            form.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            control.Margin = new Padding(2, 3, 2, 8);
            form.Controls.Add(control, 0, row);
            form.SetColumnSpan(control, 2);
        }
    }
}
