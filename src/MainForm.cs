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
        private enum ButtonRole
        {
            Primary,
            SoftAccent,
            Neutral,
            SurfaceNeutral,
            Warning
        }

        private sealed class ButtonRoleMeta
        {
            public ButtonRole Role;
            public string Glyph;

            public ButtonRoleMeta(ButtonRole role, string glyph = null)
            {
                Role = role;
                Glyph = glyph;
            }
        }

        private readonly string codexHome;
        private readonly string settingsPath;
        private readonly string providersPath;
        private readonly string modelCatalogPath;
        private readonly string fetchedModelsPath;
        private readonly string customOptionsPath;
        private readonly ProviderStore providerStore;
        private readonly ProfileStore profileStore;

        private AppThemeMode themeMode = AppThemeMode.Auto;
        private ThemePalette currentPalette = ThemePalette.Light;
        private bool appliedDarkMode;
        private bool showingJsonDevTab = true;
        private string skippedUpdateVersion = "";
        private DateTime upToDateBadgeUntilUtc = DateTime.MinValue;
        private Size lastNormalWindowSize;

        private bool refreshingProviders;
        private bool refreshingModelChoices;
        private bool refreshingModelOptions;
        private bool syncingDeveloperPanel;
        private bool jsonEditorDirty;
        private bool busyOperation;
        private string preferredReasoning = "";
        private string preferredSpeed = "auto";

        private TableLayoutPanel headerPanel;
        private Label headerTerminalMark;
        private Label headerTitleLabel;
        private RoundedPillButton pillVersion;
        private RoundedPillButton pillCheckUpdates;
        private RoundedPillButton btnUpdateAvailable;
        private FlowLayoutPanel themeSegmentHost;
        private RoundedPillButton pillThemeAuto;
        private RoundedPillButton pillThemeLight;
        private RoundedPillButton pillThemeDark;

        private BusyIndicatorBar busyBar;
        private ThemedTabControl navTabs;
        private TabPage mainModelTabPage;
        private TabPage launchTabPage;
        private TabPage profilesTabPage;
        private TabPage sessionsTabPage;
        private TableLayoutPanel toolbarPanel;
        private TableLayoutPanel statusBarPanel;

        private Button btnCancelTask;
        private System.Windows.Forms.Timer elapsedTimer;
        private System.Windows.Forms.Timer systemMonitorTimer;
        private Stopwatch taskStopwatch;
        private CancellationTokenSource activeTaskCts;
        private string activeTaskMessage = "";
        private Control activeTaskButton;
        private string activeTaskButtonOriginalText;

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
        private TableLayoutPanel permissionsPanel;
        private Label permissionsHeadingLabel;
        private Label permissionsDescriptionLabel;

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
        private bool devJsonFeedbackIsError;

        private TextBox txtWorkDir;
        private TextBox txtCodexPath;
        private ComboBox cmbTerminalHost;
        private TextBox txtLaunchArgs;
        private CheckBox chkNoAltScreen;
        private CheckBox chkUnixShell;
        private TextBox txtBashPath;
        private Button btnBrowseBash;
        private Label lblProfilePath;
        private Label lblStatus;
        private Panel launchGuideCard;
        private Label launchGuideLabel;

        private ListView lvProfiles;
        private Button btnDirectLaunchProfile;
        private Button btnLoadProfile;
        private Button btnDuplicateProfile;
        private Button btnDeleteProfile;
        private Button btnRevealProfile;
        private Label lblProfilesHint;
        private int profileSortColumn;
        private bool profileSortDescending;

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
        private int sessionSortColumn = 1;
        private bool sessionSortDescending = true;
        private int sessionRefreshGeneration;

        public MainForm()
            : this(null, null)
        {
        }

        internal MainForm(string overrideDataDirectory, string overrideCodexHome)
        {
            codexHome = String.IsNullOrWhiteSpace(overrideCodexHome)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex")
                : overrideCodexHome;
            string appDataDir = String.IsNullOrWhiteSpace(overrideDataDirectory)
                ? PortablePaths.DataDirectory
                : overrideDataDirectory;
            Directory.CreateDirectory(appDataDir);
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
            ApplyTheme(true);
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
            WinTheme.EnableDoubleBuffering(this);

            string version = AppVersion.Display;
            Text = String.IsNullOrWhiteSpace(version)
                ? "Codex CLI 模型配置器"
                : "Codex CLI 模型配置器 " + version;
            ApplyWindowIcon();
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(900, 650);
            ClientSize = new Size(1020, 756);
            lastNormalWindowSize = Size;
            Font = new Font("Microsoft YaHei UI", 9F);
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            BackColor = currentPalette.Canvas;
            ForeColor = currentPalette.Ink;
            KeyPreview = true;
            AllowDrop = true;

            var root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.RowCount = 5;
            root.ColumnCount = 1;
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 3F));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(root);

            // 单行定高居中顶栏（对齐 JMComic Downloader GUI v2.1.0 胶囊规格）
            headerPanel = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                ColumnCount = 3,
                RowCount = 1,
                BackColor = currentPalette.Surface,
                Margin = Padding.Empty,
                Padding = new Padding(18, 10, 18, 10),
                Tag = "surface"
            };
            headerPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            headerPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            headerPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            headerTerminalMark = new Label
            {
                Text = ">_",
                TextAlign = ContentAlignment.MiddleCenter,
                Anchor = AnchorStyles.Left,
                Size = new Size(38, 34),
                BackColor = currentPalette.AccentSurface,
                ForeColor = currentPalette.Accent,
                Font = WinTheme.CreateCodeFont(12.5F),
                Margin = new Padding(0, 0, 12, 0),
                Tag = "keep-color"
            };

            var headerLeftFlow = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                WrapContents = false,
                FlowDirection = FlowDirection.LeftToRight,
                Anchor = AnchorStyles.Left,
                BackColor = Color.Transparent,
                Margin = Padding.Empty
            };

            headerTitleLabel = new Label
            {
                Text = "Codex CLI 模型配置器",
                AutoSize = true,
                TextAlign = ContentAlignment.MiddleLeft,
                Font = new Font("Microsoft YaHei UI", 14F, FontStyle.Bold),
                Margin = new Padding(0, 2, 10, 0),
                Tag = "ink"
            };

            pillVersion = new RoundedPillButton(
                String.IsNullOrWhiteSpace(version) ? "v" + AppVersion.Semantic : version,
                currentPalette.AccentSurface, currentPalette.Accent, false);
            pillVersion.Height = 27;
            pillVersion.Margin = new Padding(0, 4, 8, 0);
            pillVersion.FitContentWidth(11, 62);

            pillCheckUpdates = new RoundedPillButton("检查更新",
                currentPalette.NeutralSurface, currentPalette.Muted, true, currentPalette.Divider);
            pillCheckUpdates.Height = 27;
            pillCheckUpdates.Margin = new Padding(0, 4, 8, 0);
            pillCheckUpdates.FitContentWidth(12, 78);
            pillCheckUpdates.Click += delegate { CheckForUpdatesManuallyAsync(); };

            btnUpdateAvailable = new RoundedPillButton("可更新",
                currentPalette.SuccessSurface, currentPalette.SuccessInk, true, currentPalette.SuccessInk);
            btnUpdateAvailable.Height = 27;
            btnUpdateAvailable.Margin = new Padding(0, 4, 8, 0);
            btnUpdateAvailable.Visible = false;
            btnUpdateAvailable.Click += delegate { PromptAndInstallUpdate(); };

            headerLeftFlow.Controls.Add(headerTitleLabel);
            headerLeftFlow.Controls.Add(pillVersion);
            headerLeftFlow.Controls.Add(pillCheckUpdates);
            headerLeftFlow.Controls.Add(btnUpdateAvailable);

            // 右侧三段式主题胶囊切换（自动 / 浅色 / 深色）
            themeSegmentHost = new FlowLayoutPanel
            {
                AutoSize = true,
                WrapContents = false,
                FlowDirection = FlowDirection.LeftToRight,
                Anchor = AnchorStyles.Right,
                BackColor = Color.Transparent,
                Margin = Padding.Empty,
                Padding = new Padding(0, 4, 0, 0)
            };

            pillThemeAuto = MakeThemePill("自动", AppThemeMode.Auto);
            pillThemeLight = MakeThemePill("浅色", AppThemeMode.Light);
            pillThemeDark = MakeThemePill("深色", AppThemeMode.Dark);
            themeSegmentHost.Controls.Add(pillThemeAuto);
            themeSegmentHost.Controls.Add(pillThemeLight);
            themeSegmentHost.Controls.Add(pillThemeDark);

            var headerTips = new ToolTip();
            headerTips.SetToolTip(btnUpdateAvailable, "发现新版本，点击查看更新说明并一键后台升级");
            headerTips.SetToolTip(pillCheckUpdates, "检查 GitHub Releases 最新正式版本（零配额快速预检）");
            headerTips.SetToolTip(pillThemeAuto, "自动跟随 Windows 11 系统浅色/深色模式");

            headerPanel.Controls.Add(headerTerminalMark, 0, 0);
            headerPanel.Controls.Add(headerLeftFlow, 1, 0);
            headerPanel.Controls.Add(themeSegmentHost, 2, 0);
            root.Controls.Add(headerPanel, 0, 0);

            busyBar = new BusyIndicatorBar(currentPalette.AccentSurface, currentPalette.Accent, currentPalette.Divider);
            root.Controls.Add(busyBar, 0, 1);

            navTabs = new ThemedTabControl();
            navTabs.Dock = DockStyle.Fill;
            navTabs.Margin = new Padding(16, 10, 16, 8);
            navTabs.DrawMode = TabDrawMode.OwnerDrawFixed;
            navTabs.Padding = new Point(20, 8);
            navTabs.DrawItem += DrawNavigationTab;

            mainModelTabPage = BuildMainModelTab();
            launchTabPage = BuildLaunchTab();
            profilesTabPage = BuildProfilesTab();
            sessionsTabPage = BuildSessionsTab();

            navTabs.TabPages.Add(mainModelTabPage);
            navTabs.TabPages.Add(launchTabPage);
            navTabs.TabPages.Add(profilesTabPage);
            navTabs.TabPages.Add(sessionsTabPage);
            navTabs.SelectedIndexChanged += delegate
            {
                navTabs.Invalidate();
                if (navTabs.SelectedTab == profilesTabPage) RefreshProfiles();
                else if (navTabs.SelectedTab == sessionsTabPage) RefreshSessionsAsync();
            };
            root.Controls.Add(navTabs, 0, 2);

            // 底部工具栏：全部采用 AutoSize 列与自适应按钮宽度，彻底消除 125% / 150% / 200% 高 DPI 下的裁切问题
            toolbarPanel = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                ColumnCount = 2,
                RowCount = 1,
                BackColor = currentPalette.Surface,
                Margin = new Padding(0, 1, 0, 0),
                Padding = new Padding(12, 8, 16, 8),
                Tag = "surface"
            };
            toolbarPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            toolbarPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            var tools = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                WrapContents = false,
                Margin = Padding.Empty,
                BackColor = Color.Transparent
            };
            var actions = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false,
                Margin = Padding.Empty,
                BackColor = Color.Transparent
            };

            btnLaunch = MakeThemedButton("保存并启动 CLI", ButtonRole.Primary, 152, 36, "\uE768");
            btnSave = MakeThemedButton("保存配置", ButtonRole.SoftAccent, 112, 36, "\uE74E");
            btnValidate = MakeThemedButton("测试主模型", ButtonRole.Neutral, 118, 36, "\uE73E");
            btnFetchModels = MakeThemedButton("获取模型列表", ButtonRole.Neutral, 130, 36, "\uE72C");
            btnOpen = MakeThemedButton("打开配置位置", ButtonRole.Neutral, 132, 36, "\uE838");

            btnLaunch.Click += delegate { SaveAndLaunch(); };
            btnSave.Click += delegate { SaveProfile(true); };
            btnValidate.Click += delegate { ValidateProfileAsync(); };
            btnFetchModels.Click += delegate { FetchProviderModelsAsync(); };
            btnOpen.Click += delegate { OpenProfileLocation(); };

            var toolbarTips = new ToolTip();
            toolbarTips.SetToolTip(btnLaunch, "保存当前 Profile 并启动 Codex CLI（快捷键 Ctrl + Enter）");
            toolbarTips.SetToolTip(btnSave, "保存当前 Profile 配置（快捷键 Ctrl + S）");

            actions.Controls.Add(btnLaunch);
            actions.Controls.Add(btnSave);
            tools.Controls.Add(btnValidate);
            tools.Controls.Add(btnFetchModels);
            tools.Controls.Add(btnOpen);
            toolbarPanel.Controls.Add(tools, 0, 0);
            toolbarPanel.Controls.Add(actions, 1, 0);
            root.Controls.Add(toolbarPanel, 0, 3);

            statusBarPanel = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                MinimumSize = new Size(0, 34),
                ColumnCount = 2,
                RowCount = 1,
                BackColor = currentPalette.NeutralSurface,
                Margin = Padding.Empty,
                Padding = new Padding(18, 4, 14, 4),
                Tag = "neutral-surface"
            };
            statusBarPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            statusBarPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

            lblStatus = new Label();
            lblStatus.Dock = DockStyle.Fill;
            lblStatus.TextAlign = ContentAlignment.MiddleLeft;
            lblStatus.Margin = Padding.Empty;
            lblStatus.BackColor = Color.Transparent;
            lblStatus.ForeColor = currentPalette.Muted;
            lblStatus.AutoEllipsis = true;
            lblStatus.Text = "就绪  ·  Ctrl+Enter 保存并启动 · 支持拖入项目文件夹或 JSON/TOML 配置";
            lblStatus.Tag = "status";

            btnCancelTask = MakeThemedButton("取消", ButtonRole.Warning, 68, 26);
            btnCancelTask.Margin = new Padding(8, 1, 0, 1);
            btnCancelTask.Visible = false;
            btnCancelTask.Click += delegate { CancelActiveBackgroundTask(); };

            statusBarPanel.Controls.Add(lblStatus, 0, 0);
            statusBarPanel.Controls.Add(btnCancelTask, 1, 0);
            root.Controls.Add(statusBarPanel, 0, 4);

            elapsedTimer = new System.Windows.Forms.Timer();
            elapsedTimer.Interval = 100;
            elapsedTimer.Tick += delegate { RefreshActiveTaskStatusText(); };

            // 监听系统深浅色切换与「已是最新」胶囊自动复位
            systemMonitorTimer = new System.Windows.Forms.Timer();
            systemMonitorTimer.Interval = 1000;
            systemMonitorTimer.Tick += delegate
            {
                if (IsDisposed) return;
                if (themeMode == AppThemeMode.Auto)
                {
                    bool sysDark = WinTheme.DetectSystemDarkMode();
                    if (sysDark != appliedDarkMode)
                        ApplyTheme(false);
                }
                if (upToDateBadgeUntilUtc != DateTime.MinValue && DateTime.UtcNow >= upToDateBadgeUntilUtc)
                {
                    upToDateBadgeUntilUtc = DateTime.MinValue;
                    SyncHeaderUpdatePills();
                }
            };
            systemMonitorTimer.Start();

            Resize += delegate
            {
                if (WindowState == FormWindowState.Normal && Width >= MinimumSize.Width && Height >= MinimumSize.Height)
                    lastNormalWindowSize = Size;
            };

            KeyDown += OnFormKeyDown;
            DragEnter += OnFormDragEnter;
            DragDrop += OnFormDragDrop;

            Shown += delegate
            {
                ApplyTheme(true);
                CheckForUpdatesOnStartupAsync();
            };
            FormClosing += delegate
            {
                CancelActiveBackgroundTask();
                if (elapsedTimer != null) elapsedTimer.Stop();
                if (systemMonitorTimer != null) systemMonitorTimer.Stop();
                SaveSettings();
            };
            Disposed += delegate
            {
                if (elapsedTimer != null) { elapsedTimer.Stop(); elapsedTimer.Dispose(); }
                if (systemMonitorTimer != null) { systemMonitorTimer.Stop(); systemMonitorTimer.Dispose(); }
            };

            ResumeLayout(true);
        }

        private RoundedPillButton MakeThemePill(string text, AppThemeMode targetMode)
        {
            var pill = new RoundedPillButton(text, currentPalette.NeutralSurface, currentPalette.Muted, true);
            pill.Height = 26;
            pill.Width = 52;
            pill.Margin = new Padding(4, 0, 0, 0);
            pill.Click += delegate
            {
                if (themeMode == targetMode) return;
                themeMode = targetMode;
                ApplyTheme(true);
                SaveSettings();
            };
            return pill;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            WinTheme.ApplyWindowFrameDarkMode(Handle, currentPalette.IsDark);
        }

        // ---------- 主题引擎 ----------

        private void ApplyTheme(bool force)
        {
            bool dark = WinTheme.ResolveEffectiveDark(themeMode);
            if (!force && dark == appliedDarkMode) return;
            appliedDarkMode = dark;
            currentPalette = ThemePalette.For(dark);

            if (IsHandleCreated)
                WinTheme.ApplyWindowFrameDarkMode(Handle, dark);

            SuspendLayout();
            try
            {
                BackColor = currentPalette.Canvas;
                ForeColor = currentPalette.Ink;

                if (headerTerminalMark != null)
                {
                    headerTerminalMark.BackColor = currentPalette.AccentSurface;
                    headerTerminalMark.ForeColor = currentPalette.Accent;
                }
                if (pillVersion != null)
                {
                    pillVersion.SetColors(currentPalette.AccentSurface, currentPalette.Accent, Color.Empty);
                }
                SyncThemeSegmentPills();
                SyncHeaderUpdatePills();

                if (busyBar != null) busyBar.ApplyTheme(currentPalette);
                if (navTabs != null) navTabs.ApplyPalette(currentPalette);
                if (txtModelJson != null) txtModelJson.ApplyTheme(currentPalette);
                if (txtTomlPreview != null) txtTomlPreview.ApplyTheme(currentPalette);

                ApplyThemeRecursive(this);
                SyncPermissionsPanelColors();
                SyncDeveloperTabButtonColors();
                SyncJsonFeedbackColor();
            }
            finally
            {
                ResumeLayout(true);
                Invalidate(true);
            }
        }

        private void SyncThemeSegmentPills()
        {
            StyleSingleThemePill(pillThemeAuto, themeMode == AppThemeMode.Auto);
            StyleSingleThemePill(pillThemeLight, themeMode == AppThemeMode.Light);
            StyleSingleThemePill(pillThemeDark, themeMode == AppThemeMode.Dark);
        }

        private void StyleSingleThemePill(RoundedPillButton pill, bool selected)
        {
            if (pill == null) return;
            if (selected)
                pill.SetColors(currentPalette.Accent, Color.White, Color.Empty);
            else
                pill.SetColors(currentPalette.NeutralSurface, currentPalette.Muted, currentPalette.Divider);
        }

        private void ApplyThemeRecursive(Control parent)
        {
            if (parent == null) return;
            foreach (Control child in parent.Controls)
            {
                if (child is CodeEditorBox || child is RoundedPillButton || child is BusyIndicatorBar)
                    continue;

                string tagStr = child.Tag as string ?? "";
                if (tagStr == "keep-color") continue;

                var btnMeta = child.Tag as ButtonRoleMeta;
                var button = child as Button;
                if (button != null && btnMeta != null)
                {
                    ApplyButtonTheme(button, btnMeta);
                    continue;
                }

                var tabPage = child as TabPage;
                if (tabPage != null)
                {
                    tabPage.BackColor = currentPalette.Surface;
                    tabPage.ForeColor = currentPalette.Ink;
                }
                else if (child is TextBox)
                {
                    var tb = (TextBox)child;
                    tb.BackColor = tb.ReadOnly ? currentPalette.InputReadOnlyBack : currentPalette.InputBack;
                    tb.ForeColor = currentPalette.Ink;
                }
                else if (child is ComboBox)
                {
                    var cb = (ComboBox)child;
                    cb.BackColor = currentPalette.InputBack;
                    cb.ForeColor = currentPalette.Ink;
                    cb.FlatStyle = currentPalette.IsDark ? FlatStyle.Flat : FlatStyle.Standard;
                }
                else if (child is ListView)
                {
                    var lv = (ListView)child;
                    lv.BackColor = currentPalette.InputBack;
                    lv.ForeColor = currentPalette.Ink;
                }
                else if (child is CheckBox)
                {
                    child.ForeColor = tagStr.Contains("muted") ? currentPalette.Muted : currentPalette.Ink;
                }
                else if (child is Label)
                {
                    if (tagStr == "section")
                        child.ForeColor = currentPalette.Accent;
                    else if (tagStr == "status")
                        child.ForeColor = busyOperation ? currentPalette.Accent : currentPalette.Muted;
                    else if (tagStr.Contains("muted"))
                        child.ForeColor = currentPalette.Muted;
                    else if (!tagStr.Contains("custom-fore"))
                        child.ForeColor = currentPalette.Ink;
                }
                else if (child is Panel || child is TableLayoutPanel || child is FlowLayoutPanel)
                {
                    if (tagStr == "surface")
                        child.BackColor = currentPalette.Surface;
                    else if (tagStr == "canvas")
                        child.BackColor = currentPalette.Canvas;
                    else if (tagStr == "neutral-surface")
                        child.BackColor = currentPalette.NeutralSurface;
                    else if (tagStr == "accent-card")
                        child.BackColor = currentPalette.AccentSurface;
                }

                if (child.HasChildren)
                    ApplyThemeRecursive(child);
            }
        }

        private void ApplyButtonTheme(Button button, ButtonRoleMeta meta)
        {
            Color back;
            Color fore;
            switch (meta.Role)
            {
                case ButtonRole.Primary:
                    back = currentPalette.Accent;
                    fore = Color.White;
                    break;
                case ButtonRole.SoftAccent:
                    back = currentPalette.AccentSurface;
                    fore = currentPalette.Accent;
                    break;
                case ButtonRole.Warning:
                    back = currentPalette.NeutralSurface;
                    fore = currentPalette.WarningInk;
                    break;
                case ButtonRole.SurfaceNeutral:
                    back = currentPalette.Surface;
                    fore = currentPalette.Ink;
                    break;
                default:
                    back = currentPalette.NeutralSurface;
                    fore = currentPalette.Ink;
                    break;
            }

            if (!button.Enabled)
            {
                button.BackColor = currentPalette.DisabledSurface;
                button.ForeColor = currentPalette.DisabledInk;
                button.Cursor = Cursors.Default;
            }
            else
            {
                button.BackColor = back;
                button.ForeColor = fore;
                button.Cursor = Cursors.Hand;
            }
            button.FlatAppearance.BorderSize = currentPalette.IsDark && meta.Role == ButtonRole.SurfaceNeutral ? 1 : 0;
            button.FlatAppearance.BorderColor = currentPalette.Divider;
            button.FlatAppearance.MouseOverBackColor = ControlPaint.Light(back, currentPalette.IsDark ? 0.14F : 0.22F);
            button.FlatAppearance.MouseDownBackColor = ControlPaint.Dark(back, 0.06F);

            if (!String.IsNullOrEmpty(meta.Glyph))
                ApplyButtonIcon(button, meta.Glyph, button.ForeColor);
        }

        // ---------- 快捷键与拖拽导入 ----------

        private void OnFormKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Control && e.KeyCode == Keys.S && !e.Shift && !e.Alt)
            {
                if (!busyOperation) SaveProfile(true);
                e.SuppressKeyPress = true;
                e.Handled = true;
            }
            else if (e.Control && e.KeyCode == Keys.Return && !e.Shift && !e.Alt)
            {
                if (!busyOperation) SaveAndLaunch();
                e.SuppressKeyPress = true;
                e.Handled = true;
            }
            else if (e.Control && e.KeyCode == Keys.F && !e.Shift && !e.Alt)
            {
                if (navTabs != null && navTabs.SelectedTab == sessionsTabPage && txtSessionFilter != null)
                {
                    txtSessionFilter.Focus();
                    txtSessionFilter.SelectAll();
                }
                else
                {
                    OpenModelSearchDialog();
                }
                e.SuppressKeyPress = true;
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.F5 && !e.Control && !e.Alt && !e.Shift)
            {
                if (navTabs != null)
                {
                    if (navTabs.SelectedTab == profilesTabPage) RefreshProfiles();
                    else if (navTabs.SelectedTab == sessionsTabPage) RefreshSessionsAsync();
                    else RefreshTomlPreview();
                }
                e.Handled = true;
            }
        }

        private void OnFormDragEnter(object sender, DragEventArgs e)
        {
            if (!busyOperation && e.Data != null && e.Data.GetDataPresent(DataFormats.FileDrop))
                e.Effect = DragDropEffects.Copy;
            else
                e.Effect = DragDropEffects.None;
        }

        private void OnFormDragDrop(object sender, DragEventArgs e)
        {
            if (busyOperation || e.Data == null || !e.Data.GetDataPresent(DataFormats.FileDrop))
                return;
            string[] dropped = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (dropped == null || dropped.Length == 0) return;

            foreach (string rawPath in dropped)
            {
                if (String.IsNullOrWhiteSpace(rawPath)) continue;
                string path = rawPath.Trim();

                if (Directory.Exists(path))
                {
                    txtWorkDir.Text = path;
                    SaveSettings();
                    lblStatus.Text = "已通过拖拽更新 CLI 工作目录：" + path;
                    continue;
                }

                if (!File.Exists(path)) continue;
                string fileName = Path.GetFileName(path);
                string ext = Path.GetExtension(path).ToLowerInvariant();

                if (String.Equals(fileName, "bash.exe", StringComparison.OrdinalIgnoreCase))
                {
                    txtBashPath.Text = path;
                    chkUnixShell.Checked = true;
                    UpdateUnixShellEnabledState();
                    lblStatus.Text = "已通过拖拽设置 Git Bash 路径：" + path;
                }
                else if (String.Equals(fileName, "codex.exe", StringComparison.OrdinalIgnoreCase) ||
                         String.Equals(fileName, "codex.cmd", StringComparison.OrdinalIgnoreCase))
                {
                    txtCodexPath.Text = path;
                    lblStatus.Text = "已通过拖拽设置 Codex CLI 可执行文件：" + path;
                }
                else if (ext == ".json")
                {
                    ImportDeveloperJsonFromPath(path);
                }
                else if (ext == ".toml")
                {
                    ImportManagedTomlFromPath(path);
                }
            }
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
            if (lblStatus != null) lblStatus.ForeColor = currentPalette.Accent;
            UpdateToolbarBusyState();
            UpdateSessionActionButtons();
            UpdateProfileActionButtons();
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
            if (lblStatus != null && !lblStatus.IsDisposed) lblStatus.ForeColor = currentPalette.Muted;
            UpdateToolbarBusyState();
            UpdateSessionActionButtons();
            UpdateProfileActionButtons();
            SyncHeaderUpdatePills();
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
            if (pillCheckUpdates != null) pillCheckUpdates.Enabled = ready;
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
            settings.Profile = (txtProfile.Text ?? "").Trim();
            settings.ProviderModeIndex = cmbProviderMode.SelectedIndex;
            settings.ProviderId = (txtProviderId.Text ?? "").Trim();
            settings.ProviderName = (txtProviderName.Text ?? "").Trim();
            settings.Model = (cmbModel.Text ?? "").Trim();
            settings.BaseUrl = AppSettings.CleanBaseUrl(txtBaseUrl.Text);
            settings.MainKeyEnv = (txtMainKeyEnv.Text ?? "").Trim();
            settings.MainApiKey = AppSettings.CleanApiKey(txtMainApiKey.Text);
            settings.Reasoning = SelectedValue(cmbReasoning);
            settings.ServiceTier = SelectedValue(cmbServiceTier);
            settings.SupportsWebSockets = chkSupportsWebSockets.Checked;
            settings.WorkDir = (txtWorkDir.Text ?? "").Trim();
            settings.CodexPath = (txtCodexPath.Text ?? "").Trim();
            settings.TerminalHost = SelectedTerminalHost();
            settings.LaunchArgs = txtLaunchArgs.Text ?? "";
            settings.LaunchPermissions = SelectedLaunchPermissions();
            settings.NoAltScreen = chkNoAltScreen.Checked;
            settings.UnixShellEnabled = chkUnixShell.Checked;
            settings.BashPath = (txtBashPath.Text ?? "").Trim();
            settings.SessionIsolationEnabled = chkSessionIsolation.Checked;
            settings.SessionIsolationHome = (txtIsolationHome.Text ?? "").Trim();
            var preset = cmbSavedProvider == null
                ? null : cmbSavedProvider.SelectedItem as ProviderPreset;
            settings.SelectedProviderId = preset == null ? "" : preset.ProviderId;
            settings.SelectedModel = preset == null ? "" : preset.Model;

            settings.ThemeMode = themeMode;
            Size saveSize = WindowState == FormWindowState.Normal ? Size : lastNormalWindowSize;
            settings.WindowWidth = saveSize.Width;
            settings.WindowHeight = saveSize.Height;
            settings.DevPanelExpanded = devConfigPanel != null && devConfigPanel.Visible;
            settings.SkippedUpdateVersion = skippedUpdateVersion ?? "";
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
            SelectTerminalHost(settings.TerminalHost);
            txtLaunchArgs.Text = settings.LaunchArgs;
            cmbLaunchPermissions.SelectedItem = settings.LaunchPermissions;
            chkNoAltScreen.Checked = settings.NoAltScreen;
            chkUnixShell.Checked = settings.UnixShellEnabled;
            txtBashPath.Text = settings.BashPath;
            UpdateUnixShellEnabledState();
            txtIsolationHome.Text = settings.SessionIsolationHome ?? "";
            chkSessionIsolation.Checked = settings.SessionIsolationEnabled;
            UpdateIsolationState();

            themeMode = settings.ThemeMode;
            skippedUpdateVersion = settings.SkippedUpdateVersion ?? "";

            if (settings.WindowWidth >= MinimumSize.Width && settings.WindowHeight >= MinimumSize.Height)
            {
                Rectangle working = Screen.FromControl(this).WorkingArea;
                int clampedW = Math.Min(settings.WindowWidth, Math.Max(MinimumSize.Width, working.Width - 24));
                int clampedH = Math.Min(settings.WindowHeight, Math.Max(MinimumSize.Height, working.Height - 24));
                Size = new Size(clampedW, clampedH);
                lastNormalWindowSize = Size;
            }

            if (devConfigPanel != null && btnToggleDevPanel != null && settings.DevPanelExpanded != devConfigPanel.Visible)
            {
                devConfigPanel.Visible = settings.DevPanelExpanded;
                btnToggleDevPanel.Text = devConfigPanel.Visible
                    ? "▾ 收起开发者 JSON 配置与 TOML 预览"
                    : "▸ 高级：开发者 JSON 配置与 TOML 预览";
            }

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
                string baseUrl = AppSettings.CleanBaseUrl(txtBaseUrl.Text);
                string keyEnv = txtMainKeyEnv.Text.Trim();
                string apiKey = AppSettings.CleanApiKey(txtMainApiKey.Text);
                if (String.IsNullOrWhiteSpace(apiKey))
                {
                    if (String.IsNullOrWhiteSpace(keyEnv))
                        throw new InvalidOperationException("没有可用的 API Key。");
                    apiKey = AppSettings.CleanApiKey(Environment.GetEnvironmentVariable(keyEnv));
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
                    FormatElapsed(elapsed) + "）" +
                    (models.Count >= 20 ? "，可点击主模型右侧「搜索…」快速过滤。" : "。") +
                    (providerStore.LastExportError == null ? "" : " CLI 模型目录导出失败：" + providerStore.LastExportError);
                if (models.Count >= 35)
                {
                    OpenModelSearchDialog();
                }
                else
                {
                    cmbModel.Focus();
                    cmbModel.DroppedDown = true;
                }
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

        private bool ConfirmPendingDeveloperJsonBeforeSave()
        {
            if (devConfigPanel == null || !devConfigPanel.Visible || !jsonEditorDirty)
                return true;

            DialogResult answer = MessageBox.Show(this,
                "开发者 JSON 面板中有尚未应用到主模型表单的改动。\r\n\r\n" +
                "• 点击「是」：先应用 JSON 改动再继续保存\r\n" +
                "• 点击「否」：忽略未应用的 JSON 改动，按当前表单保存\r\n" +
                "• 点击「取消」：返回继续编辑",
                "未应用的 JSON 改动",
                MessageBoxButtons.YesNoCancel,
                MessageBoxIcon.Question);
            if (answer == DialogResult.Cancel) return false;
            if (answer == DialogResult.Yes)
            {
                ApplyDeveloperJsonToForm();
                if (jsonEditorDirty) return false; // JSON 存在语法/校验错误未通过应用
            }
            return true;
        }

        private bool SaveProfile(bool showSuccess)
        {
            if (!ConfirmPendingDeveloperJsonBeforeSave()) return false;
            try
            {
                // 自动回写清洗后的 URL / Key（去掉粘贴误带的换行与 Bearer 前缀）
                string cleanedUrl = AppSettings.CleanBaseUrl(txtBaseUrl.Text);
                if (txtBaseUrl.Text != cleanedUrl) txtBaseUrl.Text = cleanedUrl;
                string cleanedKey = AppSettings.CleanApiKey(txtMainApiKey.Text);
                if (txtMainApiKey.Text != cleanedKey) txtMainApiKey.Text = cleanedKey;

                AppSettings settings = CaptureSettings();
                ValidateInputs(settings);
                CodexModelCatalog.Validate(settings);
                string home = CurrentHome();
                Directory.CreateDirectory(home);
                string path = GetProfilePath(true);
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
                        AtomicFile.WriteAllText(apiCatalogPath, catalog, false);
                }
                AtomicFile.WriteAllText(path, TomlGenerator.Build(settings, apiCatalogPath), true);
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
                    (settings.ChatCompletionsMode ? "，Chat 安全桥接" : "") +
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
                if (lblStatus != null && !lblStatus.IsDisposed)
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
                dialog.Filter = "Codex CLI (codex.exe;codex.cmd)|codex.exe;codex.cmd|可执行文件 (*.exe;*.cmd)|*.exe;*.cmd|所有文件 (*.*)|*.*";
                dialog.CheckFileExists = true;
                if (File.Exists(txtCodexPath.Text)) dialog.FileName = txtCodexPath.Text;
                if (dialog.ShowDialog(this) == DialogResult.OK)
                    txtCodexPath.Text = dialog.FileName;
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

        // ---------- UI 辅助与高 DPI 工厂 ----------

        /// <summary>消除原生 TabControl 在深色模式下四周残留系统浅色 3D 边框的自绘容器。</summary>
        private sealed class ThemedTabControl : TabControl
        {
            private const int WmPaint = 0x000F;
            private ThemePalette palette = ThemePalette.Light;

            public ThemedTabControl()
            {
                WinTheme.EnableDoubleBuffering(this);
            }

            public void ApplyPalette(ThemePalette next)
            {
                palette = next ?? ThemePalette.Light;
                Invalidate();
            }

            protected override void WndProc(ref Message m)
            {
                base.WndProc(ref m);
                if (m.Msg == WmPaint && palette != null && TabCount > 0)
                {
                    using (Graphics g = CreateGraphics())
                    {
                        Rectangle pageRect = DisplayRectangle;
                        Rectangle stripFill = new Rectangle(0, 0, Width, Math.Max(0, pageRect.Top));
                        int lastTabRight = GetTabRect(TabCount - 1).Right;
                        if (lastTabRight < Width)
                        {
                            using (var stripBrush = new SolidBrush(palette.Canvas))
                                g.FillRectangle(stripBrush, lastTabRight, 0, Width - lastTabRight, stripFill.Height);
                        }

                        // 覆盖系统自带的 3D 亮白凸起边框为干净的 1px 主题分隔框
                        Rectangle borderOuter = Rectangle.Inflate(pageRect, 2, 2);
                        using (var maskPen = new Pen(palette.Surface, 4F))
                            g.DrawRectangle(maskPen, pageRect.Left - 1, pageRect.Top - 1, pageRect.Width + 2, pageRect.Height + 2);
                        using (var dividerPen = new Pen(palette.Divider, 1F))
                            g.DrawRectangle(dividerPen, borderOuter.Left, pageRect.Top - 1,
                                Math.Max(1, Width - borderOuter.Left - 1), Math.Max(1, Height - pageRect.Top));
                    }
                }
            }
        }

        private void DrawNavigationTab(object sender, DrawItemEventArgs args)
        {
            var tabs = (TabControl)sender;
            if (args.Index < 0 || args.Index >= tabs.TabPages.Count) return;
            bool selected = args.Index == tabs.SelectedIndex;
            using (var background = new SolidBrush(selected ? currentPalette.AccentSurface : currentPalette.Canvas))
                args.Graphics.FillRectangle(background, args.Bounds);
            if (selected)
            {
                int lineHeight = Math.Max(2, (int)Math.Round(args.Graphics.DpiY / 42.0));
                using (var underline = new SolidBrush(currentPalette.Accent))
                    args.Graphics.FillRectangle(underline, args.Bounds.Left,
                        args.Bounds.Bottom - lineHeight, args.Bounds.Width, lineHeight);
            }
            TextRenderer.DrawText(args.Graphics, tabs.TabPages[args.Index].Text, tabs.Font,
                args.Bounds, selected ? currentPalette.Accent : currentPalette.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        private TabPage MakePage(string title)
        {
            var page = new TabPage(title);
            page.BackColor = currentPalette.Surface;
            page.ForeColor = currentPalette.Ink;
            page.Padding = new Padding(12);
            WinTheme.EnableDoubleBuffering(page);
            return page;
        }

        private static TableLayoutPanel MakeFormTable()
        {
            var form = new TableLayoutPanel();
            form.Dock = DockStyle.Top;
            form.AutoSize = true;
            form.ColumnCount = 2;
            form.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            form.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            form.Padding = new Padding(12, 8, 18, 18);
            WinTheme.EnableDoubleBuffering(form);
            return form;
        }

        private Control WrapScrollable(TableLayoutPanel form)
        {
            var panel = new StableScrollPanel();
            panel.Dock = DockStyle.Fill;
            panel.AutoScroll = true;
            panel.BackColor = currentPalette.Surface;
            panel.Tag = "surface";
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

            public StableScrollPanel()
            {
                WinTheme.EnableDoubleBuffering(this);
            }

            protected override Point ScrollToControl(Control activeControl)
            {
                if (allowScrollToControl) return base.ScrollToControl(activeControl);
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
            int leftColWidth = 160;
            var parentTable = parent as TableLayoutPanel;
            if (parentTable != null && parentTable.ColumnCount >= 2 && parentTable.Controls.Count > 0)
            {
                int[] widths = parentTable.GetColumnWidths();
                if (widths != null && widths.Length >= 2 && widths[0] > 80)
                    leftColWidth = widths[0] + 12;
            }

            foreach (Control child in parent.Controls)
            {
                var label = child as Label;
                string tagStr = label == null ? "" : (label.Tag as string ?? "");
                if (label != null && tagStr.Contains("adaptive-full"))
                {
                    label.MaximumSize = new Size(fullWidth, 0);
                }
                else if (label != null && tagStr.Contains("adaptive-field"))
                {
                    label.MaximumSize = new Size(Math.Max(220, fullWidth - leftColWidth), 0);
                }
                if (child.HasChildren)
                    UpdateAdaptiveLabelWidths(child, fullWidth);
            }
        }

        private TextBox MakeTextBox(string text)
        {
            var box = new TextBox();
            box.Text = text;
            box.Dock = DockStyle.Top;
            box.BorderStyle = BorderStyle.FixedSingle;
            box.BackColor = currentPalette.InputBack;
            box.ForeColor = currentPalette.Ink;
            box.Margin = new Padding(3, 4, 3, 2);
            return box;
        }

        /// <summary>
        /// 单行输入框/下拉框 + 右侧操作按钮组合容器，操作列全部使用 SizeType.AutoSize，
        /// 保证在 100% / 125% / 150% / 200% 任意 DPI 下按钮绝不被挤压裁切。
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
                row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                btn.MinimumSize = new Size(Math.Max(54, btn.MinimumSize.Width), 28);
                btn.Height = 28;
                btn.Dock = DockStyle.None;
                btn.Anchor = AnchorStyles.Left;
                btn.Margin = new Padding(4, 2, 0, 2);
                row.Controls.Add(btn, i + 1, 0);
            }
            return row;
        }

        private Button MakeThemedButton(string text, ButtonRole role, int minWidth, int height = 34, string glyph = null)
        {
            var meta = new ButtonRoleMeta(role, glyph);
            var button = new Button();
            button.Text = text;
            button.AutoSize = true;
            button.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            button.MinimumSize = new Size(minWidth, height);
            button.Padding = new Padding(8, 0, 8, 0);
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderSize = 0;
            button.Margin = new Padding(8, 0, 0, 0);
            button.Tag = meta;

            button.EnabledChanged += delegate { ApplyButtonTheme(button, meta); };
            ApplyButtonTheme(button, meta);
            return button;
        }

        private void ApplyButtonIcon(Button button, string glyph, Color iconColor)
        {
            string iconFamily = WinTheme.GetIconFontFamily();
            using (var font = new Font(iconFamily, 10F))
            using (Graphics screen = IsHandleCreated ? CreateGraphics() : Graphics.FromHwnd(IntPtr.Zero))
            {
                if (!String.Equals(font.Name, iconFamily, StringComparison.OrdinalIgnoreCase)) return;
                int iconSize = (int)Math.Ceiling(16 * screen.DpiX / 96.0);
                int padRight = (int)Math.Ceiling(4 * screen.DpiX / 96.0);
                Image previous = button.Image;
                var image = new Bitmap(iconSize + padRight, iconSize);
                image.SetResolution(screen.DpiX, screen.DpiY);
                using (Graphics graphics = Graphics.FromImage(image))
                using (var brush = new SolidBrush(iconColor))
                using (var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                    graphics.DrawString(glyph, font, brush, new RectangleF(0, 0, iconSize, iconSize), format);
                }
                button.Image = image;
                button.TextImageRelation = TextImageRelation.ImageBeforeText;
                if (previous != null) previous.Dispose();
            }
        }

        private void AddSection(TableLayoutPanel form, string title, int row)
        {
            AddFullRow(form, new Label
            {
                Text = title,
                ForeColor = currentPalette.Accent,
                Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold),
                AutoSize = true,
                Padding = new Padding(0, row == 0 ? 2 : 10, 0, 2),
                Tag = "section"
            }, row);
        }

        private Label AddRow(TableLayoutPanel form, string label, Control control,
            string help, int row)
        {
            form.RowCount = Math.Max(form.RowCount, row + 1);
            form.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var left = new Label();
            left.Text = label;
            left.AutoSize = true;
            left.MinimumSize = new Size(134, 0);
            left.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
            left.ForeColor = currentPalette.Ink;
            left.Padding = new Padding(0, 7, 10, 0);
            left.Margin = new Padding(2, 2, 8, 4);
            left.Tag = "ink";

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
                    Text = help,
                    AutoSize = true,
                    ForeColor = currentPalette.Muted,
                    Padding = new Padding(3, 4, 0, 2),
                    Tag = "adaptive-field|muted"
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
