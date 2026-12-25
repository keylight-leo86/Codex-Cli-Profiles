using System;
using System.Drawing;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace CodexCliProfileManager
{
    internal sealed partial class MainForm
    {
        private sealed class TerminalHostOption
        {
            public readonly string Key;
            public readonly string Label;

            public TerminalHostOption(string key, string label)
            {
                Key = key;
                Label = label;
            }

            public override string ToString() { return Label; }
        }

        // ---------- 启动与隔离页 ----------

        private TabPage BuildLaunchTab()
        {
            var page = MakePage("启动与隔离");
            var form = MakeFormTable();

            AddSection(form, "目录与启动", 0);

            txtWorkDir = MakeTextBox(Environment.CurrentDirectory);
            var browseWork = MakeThemedButton("浏览…", ButtonRole.Neutral, 76, 28);
            browseWork.Click += delegate { BrowseWorkDirectory(); };
            AddRow(form, "CLI 工作目录", MakeInlineFieldRow(txtWorkDir, browseWork),
                "新会话启动时进入的项目目录（支持直接把文件夹拖入主窗口自动填入）。", 1);

            txtCodexPath = MakeTextBox("");
            var browseCodex = MakeThemedButton("浏览…", ButtonRole.Neutral, 76, 28);
            browseCodex.Click += delegate { BrowseCodexExecutable(); };
            AddRow(form, "Codex 可执行文件", MakeInlineFieldRow(txtCodexPath, browseCodex),
                "留空自动查找桌面端内置 codex.exe、系统 PATH 或 npm 全局安装的 codex.cmd。", 2);

            cmbTerminalHost = new NoWheelComboBox();
            cmbTerminalHost.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbTerminalHost.Items.Add(new TerminalHostOption(AppSettings.TerminalAuto, "自动（优先 Windows Terminal + PowerShell 7）"));
            cmbTerminalHost.Items.Add(new TerminalHostOption(AppSettings.TerminalWindowsTerminal, "Windows Terminal (wt.exe)"));
            cmbTerminalHost.Items.Add(new TerminalHostOption(AppSettings.TerminalPowerShell7, "PowerShell 7 (pwsh.exe)"));
            cmbTerminalHost.Items.Add(new TerminalHostOption(AppSettings.TerminalWindowsPowerShell, "Windows PowerShell 5.1 (powershell.exe)"));
            cmbTerminalHost.SelectedIndex = 0;
            AddRow(form, "启动终端宿主", cmbTerminalHost,
                "选择承载 Codex CLI 的终端程序；所选宿主未安装时会自动降级回退到本机可用 PowerShell。", 3);

            chkNoAltScreen = new CheckBox();
            chkNoAltScreen.Text = "中文输入兼容模式（启动时添加 --no-alt-screen，推荐开启）";
            chkNoAltScreen.Checked = true;
            chkNoAltScreen.AutoSize = true;
            AddRow(form, "终端兼容", chkNoAltScreen,
                "作用：关闭备用屏幕，解决 Windows 下中文输入法错位、无法滚轮回看和选中复制的问题。代价：退出后对话内容会留在终端历史中。", 4);

            txtLaunchArgs = MakeTextBox("");
            AddRow(form, "额外启动参数", txtLaunchArgs,
                "透传给 codex CLI 的附加参数（如 --search）；权限类参数仅在「启动权限 = 沿用 Codex 配置」时可自定义。", 5);

            AddSection(form, "Unix 执行环境（可选）", 6);

            chkUnixShell = new CheckBox();
            chkUnixShell.Text = "通过 Git Bash 执行命令（模型使用 POSIX 语法；默认关闭保持零注入）";
            chkUnixShell.Checked = false;
            chkUnixShell.AutoSize = true;
            chkUnixShell.CheckedChanged += delegate { UpdateUnixShellEnabledState(); };
            AddRow(form, "Unix 环境", chkUnixShell,
                "作用：启动时仅对子进程前置 Git Unix 工具链，并引导模型用 bash -lc（适合 ls/grep/sed/awk）。代价：会写入模型引导指令，调用原生 Windows 命令（如 taskkill /IM）可能触发 MSYS 路径转换。", 7);

            txtBashPath = MakeTextBox("");
            btnBrowseBash = MakeThemedButton("浏览…", ButtonRole.Neutral, 76, 28);
            btnBrowseBash.Click += delegate { BrowseBashExecutable(); };
            AddRow(form, "Git Bash 路径", MakeInlineFieldRow(txtBashPath, btnBrowseBash),
                "留空自动进程内检测本机 Git Bash（主动避开 WSL 的 bash.exe）；仅在上方勾选后生效。", 8);

            AddSection(form, "彻底会话隔离（可选）", 9);

            chkSessionIsolation = new CheckBox();
            chkSessionIsolation.Text = "启用独立 CODEX_HOME（会话、历史与登录态与桌面端完全分开）";
            chkSessionIsolation.Checked = false;
            chkSessionIsolation.AutoSize = true;
            chkSessionIsolation.CheckedChanged += delegate { UpdateIsolationState(); };
            AddRow(form, "会话隔离", chkSessionIsolation,
                "作用：实验/测试对话彻底不混入官方共享库，桌面端列表看不到。代价：① 官方内置模式需单独执行一次 codex login；② 不再继承桌面端全局 config.toml 里的 MCP 等配置；③ 切换开关后请重新「保存配置」。", 10);

            txtIsolationHome = MakeTextBox("");
            txtIsolationHome.TextChanged += delegate { UpdateIsolationState(); };
            btnBrowseIsolationHome = MakeThemedButton("浏览…", ButtonRole.Neutral, 76, 28);
            btnBrowseIsolationHome.Click += delegate { BrowseIsolationHome(); };
            AddRow(form, "会话隔离目录", MakeInlineFieldRow(txtIsolationHome, btnBrowseIsolationHome),
                "留空默认：" + CodexHomes.DefaultIsolatedHome() + "（支持 %环境变量%；不能是 ~/.codex 或其子目录）。", 11);

            launchGuideCard = new Panel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                BackColor = currentPalette.AccentSurface,
                Padding = new Padding(12, 8, 12, 10),
                Margin = new Padding(2, 4, 2, 6),
                Visible = false,
                Tag = "accent-card"
            };
            launchGuideLabel = new Label
            {
                Text =
                    "隔离原理：本工具只写 <CODEX_HOME>/<profile>.config.toml（默认 ~/.codex，开启彻底隔离后为隔离目录），始终用 --profile 启动，绝不改写全局 config.toml；覆盖已有 Profile 时自动留一份 .bak 备份。\r\n\r\n" +
                    "日常流程：① 在「主模型」页选好模型与权限 → ② 第三方接口可点左下角「获取模型列表」或「测试主模型」→ ③ 点击「保存并启动 CLI」（Ctrl+Enter）→ ④ 历史对话随时到「会话管理」续聊或分支继续。",
                AutoSize = true,
                ForeColor = currentPalette.Ink,
                Tag = "adaptive-full|ink"
            };
            launchGuideCard.Controls.Add(launchGuideLabel);

            var toggleGuide = MakeThemedButton("▸ 查看隔离原理与日常流程", ButtonRole.SoftAccent, 210, 28);
            toggleGuide.Margin = new Padding(2, 10, 2, 2);
            toggleGuide.Click += delegate
            {
                launchGuideCard.Visible = !launchGuideCard.Visible;
                toggleGuide.Text = launchGuideCard.Visible
                    ? "▾ 收起隔离原理与日常流程"
                    : "▸ 查看隔离原理与日常流程";
            };
            AddFullRow(form, toggleGuide, 12);
            AddFullRow(form, launchGuideCard, 13);

            page.Controls.Add(WrapScrollable(form));
            return page;
        }

        private string SelectedTerminalHost()
        {
            if (cmbTerminalHost == null) return AppSettings.TerminalAuto;
            var opt = cmbTerminalHost.SelectedItem as TerminalHostOption;
            return opt == null ? AppSettings.TerminalAuto : opt.Key;
        }

        private void SelectTerminalHost(string key)
        {
            if (cmbTerminalHost == null) return;
            string norm = AppSettings.NormalizeTerminalHost(key);
            for (int i = 0; i < cmbTerminalHost.Items.Count; i++)
            {
                var opt = cmbTerminalHost.Items[i] as TerminalHostOption;
                if (opt != null && opt.Key == norm)
                {
                    cmbTerminalHost.SelectedIndex = i;
                    return;
                }
            }
            if (cmbTerminalHost.Items.Count > 0) cmbTerminalHost.SelectedIndex = 0;
        }

        // ---------- 状态与校验 ----------

        private bool IsCustomProviderSelected()
        {
            return cmbProviderMode != null &&
                (cmbProviderMode.SelectedIndex == AppSettings.ModeCustomResponses ||
                 cmbProviderMode.SelectedIndex == AppSettings.ModeCustomChatCompletions);
        }

        private bool IsChatCompletionsSelected()
        {
            return cmbProviderMode != null &&
                cmbProviderMode.SelectedIndex == AppSettings.ModeCustomChatCompletions;
        }

        private void UpdateEnabledState()
        {
            bool custom = IsCustomProviderSelected();
            bool chat = IsChatCompletionsSelected();
            if (txtProviderId != null) txtProviderId.Enabled = custom;
            if (txtProviderName != null) txtProviderName.Enabled = custom;
            if (txtBaseUrl != null) txtBaseUrl.Enabled = custom;
            if (txtMainKeyEnv != null) txtMainKeyEnv.Enabled = custom;
            if (txtMainApiKey != null) txtMainApiKey.Enabled = custom;
            if (chkShowMainApiKey != null) chkShowMainApiKey.Enabled = custom;
            if (chkSupportsWebSockets != null)
            {
                chkSupportsWebSockets.Enabled = custom && !chat;
                if (chat && chkSupportsWebSockets.Checked) chkSupportsWebSockets.Checked = false;
            }
            UpdateProviderModeHints();
            UpdateUnixShellEnabledState();
        }

        private void UpdateUnixShellEnabledState()
        {
            bool enabled = chkUnixShell != null && chkUnixShell.Checked;
            if (txtBashPath != null) txtBashPath.Enabled = enabled;
            if (btnBrowseBash != null) btnBrowseBash.Enabled = enabled;
        }

        private void UpdateProfilePathLabel()
        {
            if (lblProfilePath == null || txtProfile == null) return;
            try
            {
                lblProfilePath.Text = "将写入：" + GetProfilePath(false) +
                    (IsolationOn() ? "（会话隔离目录）" : "");
            }
            catch (Exception ex)
            {
                lblProfilePath.Text = "将写入：（" + ex.Message + "）";
            }
        }

        private bool IsolationOn()
        {
            return chkSessionIsolation != null && chkSessionIsolation.Checked;
        }

        private string CurrentHome()
        {
            if (!IsolationOn()) return codexHome;
            return CodexHomes.ResolveIsolatedHome(
                txtIsolationHome == null ? "" : txtIsolationHome.Text);
        }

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
                lblProfilesHint.Text = "当前目录：" + homeText +
                    (on ? "（会话隔离模式）" : "（共享目录）") +
                    "。仅列出本工具生成的 Profile；可双击载入表单（自动按提供商匹配候选库已存 Key，切换不同服务商时自动清空旧明文 Key 防串号），也可直接点击「直接启动 CLI」。";
            if (lblSessionsHint != null)
                lblSessionsHint.Text = on
                    ? "隔离模式：列出 " + homeText + " 中的全部会话，官方/桌面端看不到它们。双击用当前「主模型」续聊；支持点击列头排序与右键菜单操作。"
                    : "共享模式：仅列出 ~/.codex 中由 CLI 创建的会话（桌面端会话不显示也不受影响）。双击用当前「主模型」续聊；支持点击列头排序与右键菜单操作。";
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
                !File.Exists(Environment.ExpandEnvironmentVariables(txtCodexPath.Text.Trim().Trim('"'))))
                throw new InvalidOperationException("指定的 Codex 可执行文件不存在：" + txtCodexPath.Text.Trim());
            if (chkUnixShell.Checked)
                CodexLauncher.ResolveBashPath(settings);
            CodexLauncher.BuildLaunchArguments(settings, null);

            if (IsCustomProviderSelected())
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
                String.Equals(providerId, "lmstudio", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(providerId, "amazon-bedrock", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("自定义提供商 ID 不能使用保留名称 openai、ollama、lmstudio 或 amazon-bedrock。");
            Require(txtProviderName.Text, "提供商显示名称");
            string cleanUrl = AppSettings.CleanBaseUrl(txtBaseUrl.Text);
            Require(cleanUrl, "主模型 API Base URL");
            Uri parsed;
            if (!Uri.TryCreate(cleanUrl, UriKind.Absolute, out parsed) ||
                (parsed.Scheme != Uri.UriSchemeHttp && parsed.Scheme != Uri.UriSchemeHttps))
                throw new InvalidOperationException("主模型 API Base URL 必须是有效的 http/https 地址。");
            if (String.IsNullOrWhiteSpace(txtMainKeyEnv.Text))
            {
                if (String.IsNullOrWhiteSpace(AppSettings.CleanApiKey(txtMainApiKey.Text)))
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
    }
}
