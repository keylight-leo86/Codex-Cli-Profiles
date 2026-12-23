using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace CodexCliProfileManager
{
    internal sealed partial class MainForm : Form
    {
        private static readonly Color Canvas = Color.FromArgb(244, 247, 248);
        private static readonly Color Ink = Color.FromArgb(24, 39, 45);
        private static readonly Color Muted = Color.FromArgb(80, 99, 108);
        private static readonly Color Accent = Color.FromArgb(0, 105, 97);
        private static readonly Color AccentSurface = Color.FromArgb(230, 245, 241);
        private static readonly Color NeutralSurface = Color.FromArgb(236, 241, 244);
        private static readonly Color DisabledSurface = Color.FromArgb(233, 238, 240);
        private static readonly Color DisabledInk = Color.FromArgb(152, 166, 173);
        private static readonly Color DividerColor = Color.FromArgb(220, 229, 232);
        private static readonly Color WarningSurface = Color.FromArgb(255, 242, 224);
        private static readonly Color WarningInk = Color.FromArgb(130, 62, 14);

        private readonly string codexHome;
        private readonly string settingsPath;
        private readonly string providersPath;
        private readonly string modelCatalogPath;
        private readonly string fetchedModelsPath;
        private readonly string customOptionsPath;
        private readonly ProviderStore providerStore;
        private readonly ProfileStore profileStore;
        private bool refreshingProviders;
        private bool refreshingModelChoices;
        private bool refreshingModelOptions;
        private bool syncingDeveloperPanel;
        private bool jsonEditorDirty;
        private bool busyOperation;
        private string preferredReasoning = "";
        private string preferredSpeed = "auto";

        private BusyIndicatorBar busyBar;
        private Button btnCancelTask;
        private System.Windows.Forms.Timer elapsedTimer;
        private Stopwatch taskStopwatch;
        private CancellationTokenSource activeTaskCts;
        private string activeTaskMessage = "";
        private Control activeTaskButton;
        private string activeTaskButtonOriginalText;

        private RoundedPillButton btnUpdateAvailable;
        private Button btnCheckUpdates;
        private ReleaseInfo availableUpdate;
        private bool startupUpdateCheckStarted;

        private Button btnLaunch;
        private Button btnSave;
        private Button btnValidate;
        private Button btnFetchModels;
        private Button btnOpen;

        private TextBox txtProfile;
        private ComboBox cmbSavedProvider;
        private ComboBox cmbProviderMode;
        private Label lblProviderModeHint;
        private Label lblBaseUrlHint;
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

        private Panel devConfigPanel;
        private Button btnToggleDevPanel;
        private Button btnDevTabJson;
        private Button btnDevTabToml;
        private Panel devJsonView;
        private Panel devTomlView;
        private CodeEditorBox txtModelJson;
        private CodeEditorBox txtTomlPreview;
        private CheckBox chkJsonIncludeApiKey;
        private Label lblJsonFeedback;

        private TextBox txtWorkDir;
        private TextBox txtCodexPath;
        private TextBox txtLaunchArgs;
        private CheckBox chkNoAltScreen;
        private CheckBox chkUnixShell;
        private TextBox txtBashPath;
        private Button btnBrowseBash;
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
        private Button btnRefreshSessions;
        private Button btnResumeSession;
        private Button btnResumeLast;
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
            customOptionsPath = Path.Combine(appDataDir, MainModelJson.CustomOptionsFileName);
            providerStore = new ProviderStore(providersPath, modelCatalogPath, fetchedModelsPath);
            profileStore = new ProfileStore(codexHome);

            BuildUi();
            LoadStoresAndSettings();
            RefreshModelChoices();
            UpdateEnabledState();
            UpdateIsolationState();
        }

        // ---------- 初始化 ----------

        private void LoadStoresAndSettings()
        {
            string customOptionsError;
            CustomDropdownOptions loadedOptions = MainModelJson.LoadCustomOptions(
                customOptionsPath, out customOptionsError);
            CodexModelCatalog.SetCustomOptions(loadedOptions);
            if (customOptionsError != null)
                lblStatus.Text = "自定义选项文件无法读取，已使用默认选项：" + customOptionsError;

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
            string version = AppVersion.Display;
            Text = String.IsNullOrWhiteSpace(version)
                ? "Codex CLI 模型配置器"
                : "Codex CLI 模型配置器 " + version;
            ApplyWindowIcon();
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(880, 660);
            ClientSize = new Size(980, 740);
            Font = new Font("Microsoft YaHei UI", 9F);
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            BackColor = Canvas;
            ForeColor = Ink;

            var root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.RowCount = 5;
            root.ColumnCount = 1;
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 64F));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 3F));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 58F));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 34F));
            Controls.Add(root);

            var header = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, BackColor = Color.White,
                Margin = Padding.Empty, Padding = new Padding(20, 9, 20, 9)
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
            var headerRight = new FlowLayoutPanel
            {
                AutoSize = true,
                WrapContents = false,
                FlowDirection = FlowDirection.LeftToRight,
                Anchor = AnchorStyles.Right,
                BackColor = Color.White,
                Margin = Padding.Empty,
                Padding = new Padding(0, 6, 0, 0)
            };
            btnUpdateAvailable = new RoundedPillButton("可更新", Accent, Color.White);
            btnUpdateAvailable.Margin = new Padding(0, 2, 8, 0);
            btnUpdateAvailable.Visible = false;
            btnUpdateAvailable.Click += delegate { PromptAndInstallUpdateAsync(); };

            btnCheckUpdates = MakeButton("检查更新", NeutralSurface, Muted, 78);
            btnCheckUpdates.Height = 26;
            btnCheckUpdates.Margin = new Padding(0, 2, 10, 0);
            btnCheckUpdates.Click += delegate { CheckForUpdatesManuallyAsync(); };

            var versionLabel = new Label
            {
                Text = version, ForeColor = Muted, AutoSize = true,
                Margin = new Padding(0, 6, 4, 0)
            };
            var headerTips = new ToolTip();
            headerTips.SetToolTip(btnUpdateAvailable, "发现新版本，点击查看更新说明并后台更新");
            headerTips.SetToolTip(btnCheckUpdates, "从 GitHub Releases 检查是否有新版本");

            headerRight.Controls.Add(btnUpdateAvailable);
            headerRight.Controls.Add(btnCheckUpdates);
            headerRight.Controls.Add(versionLabel);

            header.Controls.Add(terminalMark, 0, 0);
            header.Controls.Add(title, 1, 0);
            header.Controls.Add(headerRight, 2, 0);
            root.Controls.Add(header, 0, 0);

            busyBar = new BusyIndicatorBar(AccentSurface, Accent, DividerColor);
            root.Controls.Add(busyBar, 0, 1);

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
            root.Controls.Add(tabs, 0, 2);

            var toolbar = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = Color.White,
                Margin = new Padding(0, 1, 0, 0), Padding = new Padding(10, 10, 16, 6)
            };
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 286F));
            var tools = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
            var actions = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false, Margin = Padding.Empty
            };
            btnLaunch = MakeButton("保存并启动 CLI", Accent, Color.White, 154, "\uE768");
            btnSave = MakeButton("保存配置", AccentSurface, Accent, 114, "\uE74E");
            btnValidate = MakeButton("测试主模型", NeutralSurface, Ink, 120, "\uE73E");
            btnFetchModels = MakeButton("获取模型列表", NeutralSurface, Ink, 132, "\uE72C");
            btnOpen = MakeButton("打开配置位置", NeutralSurface, Ink, 136, "\uE838");
            btnLaunch.Click += delegate { SaveAndLaunch(); };
            btnSave.Click += delegate { SaveProfile(true); };
            btnValidate.Click += delegate { ValidateProfileAsync(); };
            btnFetchModels.Click += delegate { FetchProviderModelsAsync(); };
            btnOpen.Click += delegate { OpenProfileLocation(); };
            actions.Controls.Add(btnLaunch);
            actions.Controls.Add(btnSave);
            tools.Controls.Add(btnValidate);
            tools.Controls.Add(btnFetchModels);
            tools.Controls.Add(btnOpen);
            toolbar.Controls.Add(tools, 0, 0);
            toolbar.Controls.Add(actions, 1, 0);
            root.Controls.Add(toolbar, 0, 3);

            var statusBar = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1,
                BackColor = NeutralSurface, Margin = Padding.Empty, Padding = new Padding(18, 3, 14, 3)
            };
            statusBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            statusBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            lblStatus = new Label();
            lblStatus.Dock = DockStyle.Fill;
            lblStatus.TextAlign = ContentAlignment.MiddleLeft;
            lblStatus.Margin = Padding.Empty;
            lblStatus.BackColor = Color.Transparent;
            lblStatus.ForeColor = Muted;
            lblStatus.AutoEllipsis = true;
            lblStatus.Text = "就绪";

            btnCancelTask = MakeButton("取消", WarningSurface, WarningInk, 68);
            btnCancelTask.Height = 26;
            btnCancelTask.Margin = new Padding(8, 1, 0, 1);
            btnCancelTask.Visible = false;
            btnCancelTask.Click += delegate { CancelActiveBackgroundTask(); };

            statusBar.Controls.Add(lblStatus, 0, 0);
            statusBar.Controls.Add(btnCancelTask, 1, 0);
            root.Controls.Add(statusBar, 0, 4);

            elapsedTimer = new System.Windows.Forms.Timer();
            elapsedTimer.Interval = 100;
            elapsedTimer.Tick += delegate { RefreshActiveTaskStatusText(); };

            Shown += delegate { CheckForUpdatesOnStartupAsync(); };
            FormClosing += delegate
            {
                CancelActiveBackgroundTask();
                if (elapsedTimer != null) elapsedTimer.Stop();
            };

            ResumeLayout(true);
        }

        private void ApplyWindowIcon()
        {
            try
            {
                string executable = Assembly.GetExecutingAssembly().Location;
                if (!String.IsNullOrWhiteSpace(executable) && File.Exists(executable))
                {
                    Icon associated = Icon.ExtractAssociatedIcon(executable);
                    if (associated != null)
                    {
                        Icon = associated;
                        Disposed += delegate { associated.Dispose(); };
                    }
                }
            }
            catch
            {
            }
        }

        // ---------- 非阻塞后台任务状态管理 ----------

        private CancellationToken BeginBackgroundTask(string message, Control triggerButton, string runningLabel)
        {
            CancelActiveBackgroundTask();
            activeTaskCts = new CancellationTokenSource();
            activeTaskMessage = message;
            activeTaskButton = triggerButton;
            if (triggerButton != null)
            {
                activeTaskButtonOriginalText = triggerButton.Text;
                if (!String.IsNullOrEmpty(runningLabel)) triggerButton.Text = runningLabel;
            }
            taskStopwatch = Stopwatch.StartNew();
            busyOperation = true;
            if (busyBar != null) busyBar.Active = true;
            if (btnCancelTask != null)
            {
                btnCancelTask.Enabled = true;
                btnCancelTask.Text = "取消";
                btnCancelTask.Visible = true;
            }
            if (lblStatus != null) lblStatus.ForeColor = Accent;
            UpdateToolbarBusyState();
            UpdateSessionActionButtons();
            RefreshActiveTaskStatusText();
            if (elapsedTimer != null) elapsedTimer.Start();
            return activeTaskCts.Token;
        }

        private void UpdateBackgroundTaskMessage(string message)
        {
            if (IsDisposed || !busyOperation) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action<string>(UpdateBackgroundTaskMessage), message); }
                catch { }
                return;
            }
            activeTaskMessage = message;
            RefreshActiveTaskStatusText();
        }

        private void RefreshActiveTaskStatusText()
        {
            if (!busyOperation || lblStatus == null) return;
            string elapsed = taskStopwatch == null ? "0.0s" : FormatElapsed(taskStopwatch.Elapsed);
            lblStatus.Text = activeTaskMessage + "  " + elapsed;
        }

        private void CancelActiveBackgroundTask()
        {
            if (activeTaskCts == null) return;
            try
            {
                if (!activeTaskCts.IsCancellationRequested)
                    activeTaskCts.Cancel();
            }
            catch
            {
            }
            if (btnCancelTask != null && !IsDisposed)
            {
                btnCancelTask.Enabled = false;
                btnCancelTask.Text = "取消中…";
            }
            if (busyOperation && !IsDisposed)
            {
                activeTaskMessage = "正在取消…";
                RefreshActiveTaskStatusText();
            }
        }

        private TimeSpan EndBackgroundTask()
        {
            TimeSpan elapsed = TimeSpan.Zero;
            if (taskStopwatch != null)
            {
                taskStopwatch.Stop();
                elapsed = taskStopwatch.Elapsed;
            }
            if (elapsedTimer != null) elapsedTimer.Stop();
            if (activeTaskCts != null)
            {
                activeTaskCts.Dispose();
                activeTaskCts = null;
            }
            if (activeTaskButton != null && !activeTaskButton.IsDisposed)
                activeTaskButton.Text = activeTaskButtonOriginalText;
            activeTaskButton = null;
            activeTaskButtonOriginalText = null;
            busyOperation = false;
            if (busyBar != null && !busyBar.IsDisposed) busyBar.Active = false;
            if (btnCancelTask != null && !btnCancelTask.IsDisposed) btnCancelTask.Visible = false;
            if (lblStatus != null && !lblStatus.IsDisposed) lblStatus.ForeColor = Muted;
            UpdateToolbarBusyState();
            UpdateSessionActionButtons();
            return elapsed;
        }

        private void UpdateToolbarBusyState()
        {
            bool ready = !busyOperation;
            if (btnLaunch != null) btnLaunch.Enabled = ready;
            if (btnSave != null) btnSave.Enabled = ready;
            if (btnValidate != null) btnValidate.Enabled = ready;
            if (btnFetchModels != null) btnFetchModels.Enabled = ready;
            if (btnOpen != null) btnOpen.Enabled = ready;
            if (btnCheckUpdates != null) btnCheckUpdates.Enabled = ready;
            if (btnUpdateAvailable != null) btnUpdateAvailable.Enabled = ready;
        }

        private static string FormatElapsed(TimeSpan elapsed)
        {
            return elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + "s";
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
            settings.Reasoning = SelectedValue(cmbReasoning);
            settings.ServiceTier = SelectedValue(cmbServiceTier);
            settings.SupportsWebSockets = chkSupportsWebSockets.Checked;
            settings.WorkDir = txtWorkDir.Text;
            settings.CodexPath = txtCodexPath.Text;
            settings.LaunchArgs = txtLaunchArgs.Text;
            settings.LaunchPermissions = SelectedLaunchPermissions();
            settings.NoAltScreen = chkNoAltScreen.Checked;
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
            chkUnixShell.Checked = settings.UnixShellEnabled;
            txtBashPath.Text = settings.BashPath;
            UpdateUnixShellEnabledState();
            txtIsolationHome.Text = settings.SessionIsolationHome ?? "";
            chkSessionIsolation.Checked = settings.SessionIsolationEnabled;
            UpdateIsolationState();
            SyncDeveloperPanelFromForm(true);
        }

        // ---------- 获取提供商模型列表 ----------

        private async void FetchProviderModelsAsync()
        {
            if (busyOperation) return;
            bool taskStarted = false;
            try
            {
                if (!IsCustomProviderSelected())
                {
                    RefreshModelChoices();
                    lblStatus.Text = "已载入内置模型列表（" + cmbModel.Items.Count + " 个型号）。";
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

                CancellationToken token = BeginBackgroundTask("正在从提供商获取模型列表…", btnFetchModels, "获取中…");
                taskStarted = true;
                List<string> models = await Task.Run(delegate
                {
                    return ProviderModels.FetchModelIds(baseUrl, apiKey, 15000, token, UpdateBackgroundTaskMessage);
                }, token);
                if (IsDisposed) return;

                TimeSpan elapsed = EndBackgroundTask();
                taskStarted = false;
                providerStore.SaveFetched(providerId, baseUrl, models);
                RefreshModelChoices();
                lblStatus.Text = "已获取 " + models.Count + " 个模型（" + providerId + "，耗时 " +
                    FormatElapsed(elapsed) + "）。" +
                    (providerStore.LastExportError == null ? "" : " CLI 模型目录导出失败：" + providerStore.LastExportError);
                cmbModel.Focus();
                cmbModel.DroppedDown = true;
            }
            catch (OperationCanceledException)
            {
                if (taskStarted && !IsDisposed) EndBackgroundTask();
                if (!IsDisposed) lblStatus.Text = "已取消获取模型列表。";
            }
            catch (Exception ex)
            {
                if (taskStarted && !IsDisposed) EndBackgroundTask();
                if (IsDisposed) return;
                lblStatus.Text = "获取模型列表失败：" + ex.Message;
                MessageBox.Show(this, ex.Message, "获取模型列表失败",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                if (taskStarted && !IsDisposed) EndBackgroundTask();
            }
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
                    string existing = File.ReadAllText(path, Encoding.UTF8);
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
                    apiCatalogPath = Path.Combine(
                        Path.GetDirectoryName(modelCatalogPath),
                        "api-models",
                        CodexModelCatalog.GetSpeedCatalogFileName(settings.Model, speed));
                    Directory.CreateDirectory(Path.GetDirectoryName(apiCatalogPath));
                    if (!File.Exists(apiCatalogPath) || File.ReadAllText(apiCatalogPath, Encoding.UTF8) != catalog)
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

        private async void ValidateProfileAsync()
        {
            if (busyOperation) return;
            if (!SaveProfile(false)) return;
            var confirmation = MessageBox.Show(
                "测试会向当前主模型发送一条很短的 CONFIG_OK 探针请求，可能产生极少量 API 用量。是否继续？",
                "测试主模型", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (confirmation != DialogResult.Yes) return;

            AppSettings settings = CaptureSettings();
            string modelLabel = String.IsNullOrWhiteSpace(settings.Model) ? "主模型" : settings.Model;
            CancellationToken token = BeginBackgroundTask(
                "正在测试 " + modelLabel + "（等待 CONFIG_OK 响应，可自由浏览界面或点右侧取消）…",
                btnValidate, "测试中…");
            bool taskStarted = true;
            try
            {
                string combined = await Task.Run(delegate
                {
                    return CodexLauncher.Validate(settings, modelCatalogPath, token);
                }, token);
                if (IsDisposed) return;
                TimeSpan elapsed = EndBackgroundTask();
                taskStarted = false;
                lblStatus.Text = "主模型测试通过（" + modelLabel + "，耗时 " + FormatElapsed(elapsed) + "）。";
                if (combined.Length > 5000) combined = combined.Substring(combined.Length - 5000);
                MessageBox.Show(this,
                    String.IsNullOrWhiteSpace(combined)
                        ? "主模型测试通过（耗时 " + FormatElapsed(elapsed) + "）。"
                        : "响应耗时：" + FormatElapsed(elapsed) + "\r\n\r\n" + combined,
                    "验证通过", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (OperationCanceledException)
            {
                if (taskStarted && !IsDisposed) EndBackgroundTask();
                if (!IsDisposed) lblStatus.Text = "已取消主模型测试。";
            }
            catch (Exception ex)
            {
                TimeSpan elapsed = taskStarted && !IsDisposed ? EndBackgroundTask() : TimeSpan.Zero;
                taskStarted = false;
                if (IsDisposed) return;
                lblStatus.Text = "验证失败（" + FormatElapsed(elapsed) + "）：" + ex.Message;
                MessageBox.Show(this, ex.Message, "验证失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                if (taskStarted && !IsDisposed) EndBackgroundTask();
            }
        }

        private void SaveAndLaunch()
        {
            if (busyOperation) return;
            if (!SaveProfile(false)) return;
            try
            {
                AppSettings settings = CaptureSettings();
                CodexLauncher.Launch(settings, modelCatalogPath);
                lblStatus.Text = "已启动 Codex CLI（Profile：" + settings.Profile.Trim() +
                    (settings.ChatCompletionsMode ? "，Chat 本地桥接" : "") +
                    "，权限：" + settings.LaunchPermissions.DisplayName +
                    (settings.NoAltScreen ? "，中文输入兼容" : "") +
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

        private static void Process_StartExplorer(string arguments)
        {
            var psi = new ProcessStartInfo();
            psi.FileName = "explorer.exe";
            psi.Arguments = arguments;
            psi.UseShellExecute = true;
            using (Process.Start(psi))
            {
            }
        }

        private static string QuotePath(string value)
        {
            return "\"" + (value ?? "").Replace("\"", "\\\"") + "\"";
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
            form.Padding = new Padding(12, 8, 18, 18);
            return form;
        }

        /// <summary>包装可滚动表单，并在容器宽度变化时自动同步说明文本的换行宽度。</summary>
        private static Control WrapScrollable(TableLayoutPanel form)
        {
            var panel = new StableScrollPanel();
            panel.Dock = DockStyle.Fill;
            panel.AutoScroll = true;
            panel.BackColor = Color.White;
            panel.Controls.Add(form);
            EventHandler syncWidths = delegate
            {
                int available = Math.Max(360, panel.ClientSize.Width - 46);
                UpdateAdaptiveLabelWidths(form, available);
            };
            panel.Resize += syncWidths;
            panel.HandleCreated += syncWidths;
            return panel;
        }

        private sealed class StableScrollPanel : Panel
        {
            private bool allowScrollToControl;

            protected override Point ScrollToControl(Control activeControl)
            {
                if (allowScrollToControl) return base.ScrollToControl(activeControl);
                // 避免切换折叠区或内部视图时，WinForms 因焦点/布局变化强制把滚动条拉回顶部。
                return DisplayRectangle.Location;
            }

            public void EnsureVisible(Control target)
            {
                if (target == null) return;
                allowScrollToControl = true;
                try { ScrollControlIntoView(target); }
                finally { allowScrollToControl = false; }
            }
        }

        /// <summary>
        /// 防止收起状态下滚轮误触切换选项：列表未展开时把 WM_MOUSEWHEEL 透传给外层滚动容器，
        /// 展开后仍可正常用滚轮浏览下拉项。
        /// </summary>
        private sealed class NoWheelComboBox : ComboBox
        {
            private const int WmMouseWheel = 0x020A;

            [DllImport("user32.dll")]
            private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WmMouseWheel && !DroppedDown)
                {
                    Control target = Parent;
                    while (target != null)
                    {
                        var scrollable = target as ScrollableControl;
                        if (scrollable != null && scrollable.AutoScroll && scrollable.IsHandleCreated)
                        {
                            SendMessage(scrollable.Handle, m.Msg, m.WParam, m.LParam);
                            return;
                        }
                        target = target.Parent;
                    }
                    return;
                }
                base.WndProc(ref m);
            }
        }

        private static void UpdateAdaptiveLabelWidths(Control parent, int fullWidth)
        {
            foreach (Control child in parent.Controls)
            {
                var label = child as Label;
                if (label != null && Equals(label.Tag, "adaptive-full"))
                {
                    label.MaximumSize = new Size(fullWidth, 0);
                }
                else if (label != null && Equals(label.Tag, "adaptive-field"))
                {
                    label.MaximumSize = new Size(Math.Max(220, fullWidth - 156), 0);
                }
                if (child.HasChildren)
                    UpdateAdaptiveLabelWidths(child, fullWidth);
            }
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

        /// <summary>
        /// 单行输入框/下拉框 + 右侧操作按钮组合容器，按内容与 DPI 自适应行高，避免高缩放下裁切下方提示语。
        /// </summary>
        private static TableLayoutPanel MakeInlineFieldRow(Control fieldControl, params Button[] actionButtons)
        {
            var row = new TableLayoutPanel();
            row.ColumnCount = 1 + actionButtons.Length;
            row.RowCount = 1;
            row.Dock = DockStyle.Top;
            row.AutoSize = true;
            row.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            row.Margin = new Padding(0, 1, 0, 2);
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            row.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            fieldControl.Dock = DockStyle.None;
            fieldControl.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            fieldControl.Margin = new Padding(3, 3, 6, 3);
            row.Controls.Add(fieldControl, 0, 0);

            for (int i = 0; i < actionButtons.Length; i++)
            {
                Button btn = actionButtons[i];
                int colWidth = btn.Width + 6;
                row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, colWidth));
                btn.Height = 28;
                btn.Dock = DockStyle.None;
                btn.Anchor = AnchorStyles.Left | AnchorStyles.Right;
                btn.Margin = new Padding(6, 2, 0, 2);
                row.Controls.Add(btn, i + 1, 0);
            }
            return row;
        }

        private static Button MakeButton(string text, Color back, Color fore, int width, string glyph = null)
        {
            var button = new Button();
            button.Text = text;
            button.Width = width;
            button.Height = 36;
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderSize = 0;
            button.FlatAppearance.MouseOverBackColor = ControlPaint.Light(back, 0.25F);
            button.FlatAppearance.MouseDownBackColor = ControlPaint.Dark(back, 0.06F);
            button.BackColor = back;
            button.ForeColor = fore;
            button.Margin = new Padding(8, 0, 0, 0);
            button.Cursor = Cursors.Hand;
            if (glyph != null) ApplyButtonIcon(button, glyph);

            // 禁用态自动切为柔和浅灰，避免主色按钮禁用后出现深绿底配暗灰字的割裂感。
            button.EnabledChanged += delegate
            {
                if (button.Enabled)
                {
                    button.BackColor = back;
                    button.ForeColor = fore;
                    button.Cursor = Cursors.Hand;
                }
                else
                {
                    button.BackColor = DisabledSurface;
                    button.ForeColor = DisabledInk;
                    button.Cursor = Cursors.Default;
                }
            };
            return button;
        }

        private static void ApplyButtonIcon(Button button, string glyph)
        {
            using (var font = new Font("Segoe MDL2 Assets", 10F))
            using (var screen = Graphics.FromHwnd(IntPtr.Zero))
            {
                if (font.Name != "Segoe MDL2 Assets") return;
                int iconSize = (int)Math.Ceiling(16 * screen.DpiX / 96);
                int padRight = (int)Math.Ceiling(4 * screen.DpiX / 96);
                var image = new Bitmap(iconSize + padRight, iconSize);
                image.SetResolution(screen.DpiX, screen.DpiY);
                using (var graphics = Graphics.FromImage(image))
                using (var brush = new SolidBrush(button.ForeColor))
                using (var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    graphics.DrawString(glyph, font, brush, new RectangleF(0, 0, iconSize, iconSize), format);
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
                AutoSize = true, Padding = new Padding(0, row == 0 ? 2 : 10, 0, 2)
            }, row);
        }

        private static Label AddRow(TableLayoutPanel form, string label, Control control,
            string help, int row)
        {
            form.RowCount = Math.Max(form.RowCount, row + 1);
            form.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var left = new Label();
            left.Text = label;
            left.AutoSize = true;
            left.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
            left.ForeColor = Ink;
            left.Padding = new Padding(0, 7, 0, 0);
            left.Margin = new Padding(2, 2, 8, 4);

            var right = new TableLayoutPanel();
            right.Dock = DockStyle.Fill;
            right.AutoSize = true;
            right.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            right.ColumnCount = 1;
            right.RowCount = String.IsNullOrEmpty(help) ? 1 : 2;
            right.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            if (right.RowCount == 2) right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            right.Margin = new Padding(0, 0, 0, 6);
            control.Dock = DockStyle.Top;
            right.Controls.Add(control, 0, 0);
            Label hint = null;
            if (right.RowCount == 2)
            {
                hint = new Label
                {
                    Text = help, AutoSize = true, ForeColor = Muted,
                    Padding = new Padding(3, 4, 0, 2), Tag = "adaptive-field"
                };
                right.Controls.Add(hint, 0, 1);
            }
            form.Controls.Add(left, 0, row);
            form.Controls.Add(right, 1, row);
            return hint;
        }

        private static void AddFullRow(TableLayoutPanel form, Control control, int row)
        {
            form.RowCount = Math.Max(form.RowCount, row + 1);
            form.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            control.Margin = new Padding(2, 3, 2, 6);
            form.Controls.Add(control, 0, row);
            form.SetColumnSpan(control, 2);
        }
    }
}
