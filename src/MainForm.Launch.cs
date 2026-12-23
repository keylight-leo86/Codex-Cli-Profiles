using System;
using System.Drawing;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace CodexCliProfileManager
{
    internal sealed partial class MainForm
    {
        // ---------- 启动与隔离页 ----------

        private TabPage BuildLaunchTab()
        {
            var page = MakePage("启动与隔离");
            var form = MakeFormTable();

            AddSection(form, "目录与启动", 0);

            txtWorkDir = MakeTextBox(Environment.CurrentDirectory);
            var browseWork = MakeButton("浏览…", NeutralSurface, Ink, 76);
            browseWork.Click += delegate { BrowseWorkDirectory(); };
            AddRow(form, "CLI 工作目录", MakeInlineFieldRow(txtWorkDir, browseWork),
                "新会话启动时进入的项目目录；从「会话管理」续聊时会优先回到该会话原目录。", 1);

            txtCodexPath = MakeTextBox("");
            var browseCodex = MakeButton("浏览…", NeutralSurface, Ink, 76);
            browseCodex.Click += delegate { BrowseCodexExecutable(); };
            AddRow(form, "Codex 可执行文件", MakeInlineFieldRow(txtCodexPath, browseCodex),
                "留空自动使用桌面端内置的 codex.exe（随桌面端同步升级），找不到再查系统 PATH。", 2);

            chkNoAltScreen = new CheckBox();
            chkNoAltScreen.Text = "中文输入兼容模式（启动时添加 --no-alt-screen，推荐开启）";
            chkNoAltScreen.Checked = true;
            chkNoAltScreen.AutoSize = true;
            AddRow(form, "终端兼容", chkNoAltScreen,
                "作用：关闭备用屏幕，解决 Windows 下中文输入法错位、无法滚轮回看和选中复制的问题。代价：退出后对话内容会留在终端历史中。", 3);

            txtLaunchArgs = MakeTextBox("");
            AddRow(form, "额外启动参数", txtLaunchArgs,
                "透传给 codex CLI 的附加参数（如 --search）；权限类参数仅在「启动权限 = 沿用 Codex 配置」时可自定义。", 4);

            AddSection(form, "Unix 执行环境（可选）", 5);

            chkUnixShell = new CheckBox();
            chkUnixShell.Text = "通过 Git Bash 执行命令（模型使用 POSIX 语法；默认关闭保持零注入）";
            chkUnixShell.Checked = false;
            chkUnixShell.AutoSize = true;
            chkUnixShell.CheckedChanged += delegate { UpdateUnixShellEnabledState(); };
            AddRow(form, "Unix 环境", chkUnixShell,
                "作用：启动时仅对子进程前置 Git Unix 工具链，并引导模型用 bash -lc（适合 ls/grep/sed/awk）。代价：会写入模型引导指令，调用原生 Windows 命令（如 taskkill /IM）可能触发 MSYS 路径转换。", 6);

            txtBashPath = MakeTextBox("");
            btnBrowseBash = MakeButton("浏览…", NeutralSurface, Ink, 76);
            btnBrowseBash.Click += delegate { BrowseBashExecutable(); };
            AddRow(form, "Git Bash 路径", MakeInlineFieldRow(txtBashPath, btnBrowseBash),
                "留空自动检测本机 Git Bash（主动避开 WSL 的 bash.exe）；仅在上方勾选后生效。", 7);

            AddSection(form, "彻底会话隔离（可选）", 8);

            chkSessionIsolation = new CheckBox();
            chkSessionIsolation.Text = "启用独立 CODEX_HOME（会话、历史与登录态与桌面端完全分开）";
            chkSessionIsolation.Checked = false;
            chkSessionIsolation.AutoSize = true;
            chkSessionIsolation.CheckedChanged += delegate { UpdateIsolationState(); };
            AddRow(form, "会话隔离", chkSessionIsolation,
                "作用：实验/测试对话彻底不混入官方共享库，桌面端列表看不到。代价：① 官方内置模式需单独执行一次 codex login；② 不再继承桌面端全局 config.toml 里的 MCP 等配置；③ 切换开关后请重新「保存配置」。", 9);

            txtIsolationHome = MakeTextBox("");
            txtIsolationHome.TextChanged += delegate { UpdateIsolationState(); };
            btnBrowseIsolationHome = MakeButton("浏览…", NeutralSurface, Ink, 76);
            btnBrowseIsolationHome.Click += delegate { BrowseIsolationHome(); };
            AddRow(form, "会话隔离目录", MakeInlineFieldRow(txtIsolationHome, btnBrowseIsolationHome),
                "留空默认：" + CodexHomes.DefaultIsolatedHome() + "（支持 %环境变量%；不能是 ~/.codex 或其子目录）。", 10);

            // 可折叠的原理与快速上手说明，默认收起以保持页面清爽。
            var guideCard = new Panel
            {
                Dock = DockStyle.Top, AutoSize = true, BackColor = AccentSurface,
                Padding = new Padding(12, 8, 12, 10), Margin = new Padding(2, 4, 2, 6), Visible = false
            };
            var guideLabel = new Label
            {
                Text =
                    "隔离原理：本工具只写 <CODEX_HOME>/<profile>.config.toml（默认 ~/.codex，开启彻底隔离后为隔离目录），始终用 --profile 启动，绝不改写全局 config.toml；覆盖已有 Profile 时自动留一份 .bak 备份。\r\n\r\n" +
                    "日常流程：① 在「主模型」页选好模型与权限 → ② 第三方接口可点左下角「获取模型列表」或「测试主模型」→ ③ 点击「保存并启动 CLI」→ ④ 历史对话随时到「会话管理」续聊或分支继续。",
                AutoSize = true, ForeColor = Ink, Tag = "adaptive-full"
            };
            guideCard.Controls.Add(guideLabel);

            var toggleGuide = MakeButton("▸ 查看隔离原理与日常流程", NeutralSurface, Accent, 210);
            toggleGuide.Height = 28;
            toggleGuide.Margin = new Padding(2, 10, 2, 2);
            toggleGuide.Click += delegate
            {
                guideCard.Visible = !guideCard.Visible;
                toggleGuide.Text = guideCard.Visible
                    ? "▾ 收起隔离原理与日常流程"
                    : "▸ 查看隔离原理与日常流程";
            };
            AddFullRow(form, toggleGuide, 11);
            AddFullRow(form, guideCard, 12);

            page.Controls.Add(WrapScrollable(form));
            return page;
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
                lblProfilesHint.Text = "当前目录：" + homeText +
                    (on ? "（会话隔离模式）" : "（共享目录）") +
                    "。仅列出本工具生成的 Profile；双击可载入到表单（不会清空当前的 API Key、工作目录与启动选项，换服务商后请核对）。";
            if (lblSessionsHint != null)
                lblSessionsHint.Text = on
                    ? "隔离模式：列出 " + homeText + " 中的全部会话，官方/桌面端看不到它们。双击用当前「主模型」续聊；「归档」可用 codex unarchive 恢复，「彻底删除」不可撤销；「导入共享库 CLI 会话」仅复制不改原文件。"
                    : "共享模式：仅列出 ~/.codex 中由 CLI 创建的会话（桌面端会话不显示也不受影响）。双击用当前「主模型」续聊；「归档」可用 codex unarchive 恢复，「彻底删除」不可撤销。";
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
    }
}
