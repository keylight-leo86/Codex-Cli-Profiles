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
        // ---------- 主模型页 ----------

        private TabPage BuildMainModelTab()
        {
            var page = MakePage("主模型");
            var form = MakeFormTable();

            AddSection(form, "CLI Profile", 0);
            txtProfile = MakeTextBox("cli-managed");
            txtProfile.TextChanged += delegate
            {
                UpdateProfilePathLabel();
                OnMainModelFieldChanged();
            };
            AddRow(form, "Profile 名称", txtProfile,
                "独立保存为 <名称>.config.toml，不会修改 Codex 桌面端全局配置。", 1);

            lblProfilePath = new Label();
            lblProfilePath.ForeColor = currentPalette.Muted;
            lblProfilePath.AutoSize = true;
            lblProfilePath.Dock = DockStyle.Top;
            lblProfilePath.Padding = new Padding(3, 0, 0, 4);
            lblProfilePath.Tag = "adaptive-field|muted";
            form.RowCount = 3;
            form.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            form.Controls.Add(lblProfilePath, 1, 2);

            AddSection(form, "模型与提供商", 3);
            cmbSavedProvider = new NoWheelComboBox();
            cmbSavedProvider.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbSavedProvider.SelectedIndexChanged += delegate { SavedProviderChanged(); };
            var btnSaveProvider = MakeThemedButton("保存 API/模型", ButtonRole.SoftAccent, 108, 28);
            btnSaveProvider.Click += delegate { SaveCurrentProviderPreset(); };
            var btnDeleteProvider = MakeThemedButton("删除", ButtonRole.Warning, 66, 28);
            btnDeleteProvider.Click += delegate { DeleteSelectedProviderPreset(); };
            AddRow(form, "候选 API/模型",
                MakeInlineFieldRow(cmbSavedProvider, btnSaveProvider, btnDeleteProvider),
                "将常用的第三方接口、模型与加密 Key 存为模板，方便一键切换。", 4);

            cmbProviderMode = new NoWheelComboBox();
            cmbProviderMode.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbProviderMode.Items.Add("自定义 OpenAI Responses 接口");
            cmbProviderMode.Items.Add("OpenAI 内置提供商");
            cmbProviderMode.Items.Add("OpenAI Chat Completions 兼容接口（内置本地桥接）");
            cmbProviderMode.SelectedIndex = AppSettings.ModeCustomResponses;
            cmbProviderMode.SelectedIndexChanged += delegate
            {
                if (!refreshingProviders && !IsCustomProviderSelected() &&
                    cmbSavedProvider != null && cmbSavedProvider.SelectedIndex > 0)
                    cmbSavedProvider.SelectedIndex = 0;
                UpdateEnabledState();
                RefreshModelChoices();
                OnMainModelFieldChanged();
            };
            lblProviderModeHint = AddRow(form, "提供商模式", cmbProviderMode,
                "直连兼容 OpenAI Responses API 的第三方中转站或自建服务（原生协议，功能最完整，无额外代理层）。", 5);

            cmbModel = new NoWheelComboBox
            {
                AccessibleName = "主模型 ID",
                DropDownStyle = ComboBoxStyle.DropDown,
                MaxDropDownItems = 14,
                Text = "deepseek-v4-flash"
            };
            var btnSearchModel = MakeThemedButton("搜索…", ButtonRole.Neutral, 68, 28);
            btnSearchModel.Click += delegate { OpenModelSearchDialog(); };
            var modelTips = new ToolTip();
            modelTips.SetToolTip(btnSearchModel, "按关键词子串实时搜索模型列表（快捷键 Ctrl + F）");
            AddRow(form, "主模型 ID", MakeInlineFieldRow(cmbModel, btnSearchModel),
                "可下拉选择、直接输入或点「搜索…」过滤数百个模型；第三方接口可点左下角「获取模型列表」。", 6);

            txtBaseUrl = MakeTextBox("https://api.deepseek.com");
            txtBaseUrl.TextChanged += delegate
            {
                RefreshModelChoices();
                OnMainModelFieldChanged();
            };
            var btnPasteUrl = MakeThemedButton("粘贴", ButtonRole.Neutral, 60, 28);
            btnPasteUrl.Click += delegate { PasteCleanedBaseUrl(); };
            lblBaseUrlHint = AddRow(form, "API Base URL", MakeInlineFieldRow(txtBaseUrl, btnPasteUrl),
                "需兼容 OpenAI Responses API；填服务商给出的根地址或以 /v1 结尾的地址。", 7);

            var apiKeyPanel = new TableLayoutPanel();
            apiKeyPanel.ColumnCount = 3;
            apiKeyPanel.RowCount = 1;
            apiKeyPanel.Dock = DockStyle.Top;
            apiKeyPanel.AutoSize = true;
            apiKeyPanel.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            apiKeyPanel.Margin = new Padding(0, 1, 0, 2);
            apiKeyPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            apiKeyPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            apiKeyPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            apiKeyPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            txtMainApiKey = MakeTextBox("");
            txtMainApiKey.Dock = DockStyle.None;
            txtMainApiKey.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            txtMainApiKey.Margin = new Padding(3, 3, 6, 3);
            txtMainApiKey.UseSystemPasswordChar = true;
            txtMainApiKey.TextChanged += delegate
            {
                if (chkJsonIncludeApiKey != null && chkJsonIncludeApiKey.Checked)
                    OnMainModelFieldChanged();
            };

            var btnPasteKey = MakeThemedButton("粘贴", ButtonRole.Neutral, 60, 28);
            btnPasteKey.Margin = new Padding(2, 2, 6, 2);
            btnPasteKey.Click += delegate { PasteCleanedApiKey(); };

            chkShowMainApiKey = new CheckBox();
            chkShowMainApiKey.Text = "显示 Key";
            chkShowMainApiKey.AutoSize = true;
            chkShowMainApiKey.Anchor = AnchorStyles.Left;
            chkShowMainApiKey.Margin = new Padding(4, 3, 0, 0);
            chkShowMainApiKey.CheckedChanged += delegate
            {
                txtMainApiKey.UseSystemPasswordChar = !chkShowMainApiKey.Checked;
            };
            apiKeyPanel.Controls.Add(txtMainApiKey, 0, 0);
            apiKeyPanel.Controls.Add(btnPasteKey, 1, 0);
            apiKeyPanel.Controls.Add(chkShowMainApiKey, 2, 0);
            AddRow(form, "API Key", apiKeyPanel,
                "仅按当前 Windows 账户 DPAPI 加密存本地，绝不写入 TOML；点「粘贴」会自动剔除多余空白与 Bearer 前缀。", 8);

            txtMainKeyEnv = MakeTextBox("DEEPSEEK_API_KEY");
            txtMainKeyEnv.TextChanged += delegate { OnMainModelFieldChanged(); };
            AddRow(form, "密钥环境变量", txtMainKeyEnv,
                "可选：填写系统已有环境变量名（此时上方 API Key 可留空）；两者都填时优先使用上方 Key。", 9);

            txtProviderId = MakeTextBox("cli_provider");
            txtProviderId.TextChanged += delegate
            {
                RefreshModelChoices();
                OnMainModelFieldChanged();
            };
            AddRow(form, "提供商 ID", txtProviderId,
                "写入 TOML 配置段的英文标识（字母、数字、下划线或连字符）；同一 ID 下不同模型共用 URL 与 Key。", 10);

            txtProviderName = MakeTextBox("DeepSeek API");
            txtProviderName.TextChanged += delegate { OnMainModelFieldChanged(); };
            AddRow(form, "显示名称", txtProviderName,
                "仅用于候选列表与配置展示，方便自己区分不同服务商。", 11);

            AddSection(form, "推理、速度与传输", 12);
            cmbReasoning = new NoWheelComboBox();
            cmbReasoning.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbReasoning.AccessibleName = "推理强度";
            cmbReasoning.SelectedIndexChanged += delegate
            {
                if (!refreshingModelOptions)
                {
                    preferredReasoning = SelectedValue(cmbReasoning);
                    OnMainModelFieldChanged();
                }
            };
            AddRow(form, "推理强度", cmbReasoning,
                "已知型号按官方能力过滤，未收录/第三方型号提供通用档位；切换型号不兼容时会自动就近匹配，不会留空报错。", 13);

            cmbServiceTier = new NoWheelComboBox();
            cmbServiceTier.DropDownStyle = ComboBoxStyle.DropDownList;
            cmbServiceTier.AccessibleName = "响应速度";
            cmbServiceTier.SelectedIndexChanged += delegate
            {
                if (!refreshingModelOptions)
                {
                    preferredSpeed = SelectedValue(cmbServiceTier);
                    OnMainModelFieldChanged();
                }
            };
            AddRow(form, "响应速度", cmbServiceTier,
                "仅部分型号支持：弹性更省费用，快速/极速响应更快但单价通常更高；普通接口选「自动」。", 14);

            chkSupportsWebSockets = new CheckBox
            {
                Text = "启用 Responses WebSocket（仅第三方接口支持时勾选）",
                AutoSize = true
            };
            chkSupportsWebSockets.CheckedChanged += delegate { OnMainModelFieldChanged(); };
            AddRow(form, "第三方传输", chkSupportsWebSockets,
                "通过长连接复用传输，可缓解部分接口的工具历史报错；普通 HTTP 中转站开启后会连接失败，请保持关闭。", 15);

            cmbModel.TextChanged += delegate
            {
                if (!refreshingModelChoices)
                {
                    RefreshModelOptions();
                    OnMainModelFieldChanged();
                }
            };
            RefreshModelOptions();

            BuildDeveloperConfigPanel(form, 16);

            page.Controls.Add(WrapScrollable(form));
            page.Controls.Add(BuildPermissionsPanel());
            return page;
        }

        private void PasteCleanedBaseUrl()
        {
            try
            {
                if (!Clipboard.ContainsText()) return;
                string cleaned = AppSettings.CleanBaseUrl(Clipboard.GetText());
                if (cleaned.Length == 0) return;
                txtBaseUrl.Text = cleaned;
                lblStatus.Text = "已粘贴并清洗 API Base URL。";
            }
            catch (Exception ex)
            {
                lblStatus.Text = "读取剪贴板失败：" + ex.Message;
            }
        }

        private void PasteCleanedApiKey()
        {
            try
            {
                if (!Clipboard.ContainsText()) return;
                string cleaned = AppSettings.CleanApiKey(Clipboard.GetText());
                if (cleaned.Length == 0) return;
                txtMainApiKey.Text = cleaned;
                lblStatus.Text = "已粘贴 API Key（已自动清理首尾空白与 Bearer 前缀）。";
            }
            catch (Exception ex)
            {
                lblStatus.Text = "读取剪贴板失败：" + ex.Message;
            }
        }

        private void OpenModelSearchDialog()
        {
            if (cmbModel == null) return;
            var models = new List<string>();
            foreach (object item in cmbModel.Items)
            {
                if (item != null && !String.IsNullOrWhiteSpace(item.ToString()))
                    models.Add(item.ToString());
            }
            if (models.Count == 0)
            {
                foreach (string builtIn in CodexModelCatalog.ListModelIds())
                    models.Add(builtIn);
            }

            string picked = ModelSearchDialog.Show(this, models.ToArray(), cmbModel.Text, currentPalette);
            if (!String.IsNullOrWhiteSpace(picked))
            {
                cmbModel.Text = picked;
                lblStatus.Text = "已选择主模型：" + picked;
            }
        }

        // ---------- 可折叠开发者 JSON / TOML 面板 ----------

        private void BuildDeveloperConfigPanel(TableLayoutPanel form, int startRow)
        {
            btnToggleDevPanel = MakeThemedButton("▸ 高级：开发者 JSON 配置与 TOML 预览", ButtonRole.SoftAccent, 286, 30);
            btnToggleDevPanel.Margin = new Padding(2, 10, 2, 4);
            btnToggleDevPanel.Click += delegate
            {
                devConfigPanel.Visible = !devConfigPanel.Visible;
                btnToggleDevPanel.Text = devConfigPanel.Visible
                    ? "▾ 收起开发者 JSON 配置与 TOML 预览"
                    : "▸ 高级：开发者 JSON 配置与 TOML 预览";
                if (devConfigPanel.Visible)
                    SyncDeveloperPanelFromForm(!jsonEditorDirty);
            };
            AddFullRow(form, btnToggleDevPanel, startRow);

            devConfigPanel = new Panel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                BackColor = currentPalette.Canvas,
                Padding = new Padding(12, 10, 12, 12),
                Margin = new Padding(2, 2, 2, 8),
                Visible = false,
                Tag = "canvas"
            };

            var stack = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                ColumnCount = 1,
                RowCount = 2,
                BackColor = currentPalette.Canvas,
                Margin = Padding.Empty,
                Padding = Padding.Empty,
                Tag = "canvas"
            };
            stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));

            var modeBar = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                WrapContents = false,
                Margin = new Padding(0, 0, 0, 8),
                Padding = Padding.Empty,
                BackColor = Color.Transparent
            };
            btnDevTabJson = MakeThemedButton("JSON 配置（双向编辑 + 自定义选项）", ButtonRole.Primary, 232, 28);
            btnDevTabJson.Margin = new Padding(0, 0, 8, 0);
            btnDevTabJson.Click += delegate { SwitchDeveloperView(true); };

            btnDevTabToml = MakeThemedButton("Profile TOML（实时预览）", ButtonRole.SurfaceNeutral, 174, 28);
            btnDevTabToml.Margin = Padding.Empty;
            btnDevTabToml.Click += delegate { SwitchDeveloperView(false); };

            modeBar.Controls.Add(btnDevTabJson);
            modeBar.Controls.Add(btnDevTabToml);
            stack.Controls.Add(modeBar, 0, 0);

            var viewHost = new Panel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                BackColor = currentPalette.Canvas,
                Margin = Padding.Empty,
                Tag = "canvas"
            };
            devJsonView = BuildDeveloperJsonView();
            devTomlView = BuildDeveloperTomlView();
            devTomlView.Visible = false;
            viewHost.Controls.Add(devTomlView);
            viewHost.Controls.Add(devJsonView);
            stack.Controls.Add(viewHost, 0, 1);

            devConfigPanel.Controls.Add(stack);
            AddFullRow(form, devConfigPanel, startRow + 1);
            SwitchDeveloperView(true);
        }

        private Panel BuildDeveloperJsonView()
        {
            var container = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                ColumnCount = 1,
                RowCount = 4,
                BackColor = currentPalette.Canvas,
                Margin = Padding.Empty,
                Tag = "canvas"
            };
            container.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));

            var hint = new Label
            {
                Text = "实时映射主模型字段，也可通过 options 自定义下拉候选项（models / reasoning_levels / speed_tiers / model_capabilities）。支持增量修改与直接拖入 .json 文件。",
                AutoSize = true,
                ForeColor = currentPalette.Muted,
                Margin = new Padding(0, 0, 0, 6),
                Tag = "adaptive-full|muted"
            };
            container.Controls.Add(hint, 0, 0);

            var tools = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                WrapContents = true,
                Margin = new Padding(0, 0, 0, 6),
                Padding = Padding.Empty,
                BackColor = Color.Transparent
            };
            var btnApplyJson = MakeThemedButton("应用到主模型", ButtonRole.Primary, 106, 28);
            btnApplyJson.Margin = new Padding(0, 0, 6, 4);
            btnApplyJson.Click += delegate { ApplyDeveloperJsonToForm(); };

            var btnFormatJson = MakeThemedButton("格式化", ButtonRole.SoftAccent, 70, 28);
            btnFormatJson.Margin = new Padding(0, 0, 6, 4);
            btnFormatJson.Click += delegate { FormatDeveloperJson(); };

            var btnRefreshJson = MakeThemedButton("从表单刷新", ButtonRole.SurfaceNeutral, 88, 28);
            btnRefreshJson.Margin = new Padding(0, 0, 6, 4);
            btnRefreshJson.Click += delegate
            {
                jsonEditorDirty = false;
                SyncDeveloperPanelFromForm(true);
                SetJsonFeedback("已从当前表单重新生成 JSON。", false);
            };

            var btnCopyJson = MakeThemedButton("复制", ButtonRole.SurfaceNeutral, 56, 28);
            btnCopyJson.Margin = new Padding(0, 0, 6, 4);
            btnCopyJson.Click += delegate { CopyCodeText(txtModelJson.CodeText, "已复制 JSON 配置到剪贴板。"); };

            var btnImportJson = MakeThemedButton("导入…", ButtonRole.SurfaceNeutral, 64, 28);
            btnImportJson.Margin = new Padding(0, 0, 6, 4);
            btnImportJson.Click += delegate { ImportDeveloperJsonFile(); };

            var btnExportJson = MakeThemedButton("导出…", ButtonRole.SurfaceNeutral, 64, 28);
            btnExportJson.Margin = new Padding(0, 0, 6, 4);
            btnExportJson.Click += delegate { ExportDeveloperJsonFile(); };

            var btnResetOptions = MakeThemedButton("重置选项", ButtonRole.Warning, 78, 28);
            btnResetOptions.Margin = new Padding(0, 0, 10, 4);
            btnResetOptions.Click += delegate { ResetCustomDropdownOptions(); };

            chkJsonIncludeApiKey = new CheckBox
            {
                Text = "包含明文 API Key",
                AutoSize = true,
                Checked = false,
                Margin = new Padding(2, 5, 0, 0),
                ForeColor = currentPalette.Muted,
                Tag = "muted"
            };
            chkJsonIncludeApiKey.CheckedChanged += delegate
            {
                if (!jsonEditorDirty) SyncDeveloperPanelFromForm(true);
            };

            tools.Controls.Add(btnApplyJson);
            tools.Controls.Add(btnFormatJson);
            tools.Controls.Add(btnRefreshJson);
            tools.Controls.Add(btnCopyJson);
            tools.Controls.Add(btnImportJson);
            tools.Controls.Add(btnExportJson);
            tools.Controls.Add(btnResetOptions);
            tools.Controls.Add(chkJsonIncludeApiKey);
            container.Controls.Add(tools, 0, 1);

            txtModelJson = new CodeEditorBox();
            txtModelJson.Dock = DockStyle.Top;
            txtModelJson.Height = 260;
            txtModelJson.Margin = new Padding(0, 0, 0, 6);
            txtModelJson.CodeTextChanged += delegate
            {
                if (!syncingDeveloperPanel)
                {
                    jsonEditorDirty = true;
                    SetJsonFeedback("已修改 JSON（尚未应用到主模型表单；点击「应用到主模型」生效）。", false);
                }
            };
            container.Controls.Add(txtModelJson, 0, 2);

            lblJsonFeedback = new Label
            {
                Text = "提示：点击「应用到主模型」即可把改动同步回表单，自定义 options 会自动持久化保存。",
                AutoSize = true,
                ForeColor = currentPalette.Muted,
                Margin = Padding.Empty,
                Tag = "adaptive-full|custom-fore"
            };
            container.Controls.Add(lblJsonFeedback, 0, 3);
            return container;
        }

        private Panel BuildDeveloperTomlView()
        {
            var container = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                ColumnCount = 1,
                RowCount = 3,
                BackColor = currentPalette.Canvas,
                Margin = Padding.Empty,
                Tag = "canvas"
            };
            container.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));

            var hint = new Label
            {
                Text = "只读预览：实时展示当前配置保存后写入 <Profile>.config.toml 的内容（绝不包含明文 API Key）。",
                AutoSize = true,
                ForeColor = currentPalette.Muted,
                Margin = new Padding(0, 0, 0, 6),
                Tag = "adaptive-full|muted"
            };
            container.Controls.Add(hint, 0, 0);

            var tools = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                WrapContents = true,
                Margin = new Padding(0, 0, 0, 6),
                Padding = Padding.Empty,
                BackColor = Color.Transparent
            };
            var btnRefreshToml = MakeThemedButton("刷新预览", ButtonRole.SurfaceNeutral, 82, 28);
            btnRefreshToml.Margin = new Padding(0, 0, 6, 4);
            btnRefreshToml.Click += delegate { RefreshTomlPreview(); };

            var btnCopyToml = MakeThemedButton("复制 TOML", ButtonRole.SoftAccent, 88, 28);
            btnCopyToml.Margin = new Padding(0, 0, 6, 4);
            btnCopyToml.Click += delegate { CopyCodeText(txtTomlPreview.CodeText, "已复制 Profile TOML 到剪贴板。"); };

            tools.Controls.Add(btnRefreshToml);
            tools.Controls.Add(btnCopyToml);
            container.Controls.Add(tools, 0, 1);

            txtTomlPreview = new CodeEditorBox();
            txtTomlPreview.Dock = DockStyle.Top;
            txtTomlPreview.Height = 260;
            txtTomlPreview.ReadOnly = true;
            container.Controls.Add(txtTomlPreview, 0, 2);
            return container;
        }

        private void SwitchDeveloperView(bool showJson)
        {
            showingJsonDevTab = showJson;
            if (devJsonView == null || devTomlView == null) return;
            ScrollableControl scrollHost = FindScrollHost(devConfigPanel);
            Point savedScroll = scrollHost == null
                ? Point.Empty
                : new Point(-scrollHost.AutoScrollPosition.X, -scrollHost.AutoScrollPosition.Y);

            if (scrollHost != null) scrollHost.SuspendLayout();
            devConfigPanel.SuspendLayout();
            try
            {
                if (showJson)
                {
                    devJsonView.Visible = true;
                    devTomlView.Visible = false;
                }
                else
                {
                    devTomlView.Visible = true;
                    devJsonView.Visible = false;
                }

                SyncDeveloperTabButtonColors();

                if (showJson) SyncDeveloperPanelFromForm(!jsonEditorDirty);
                else RefreshTomlPreview();
            }
            finally
            {
                devConfigPanel.ResumeLayout(true);
                if (scrollHost != null)
                {
                    scrollHost.ResumeLayout(true);
                    scrollHost.AutoScrollPosition = savedScroll;
                }
            }
        }

        private void SyncDeveloperTabButtonColors()
        {
            if (btnDevTabJson == null || btnDevTabToml == null) return;
            var jsonMeta = btnDevTabJson.Tag as ButtonRoleMeta;
            var tomlMeta = btnDevTabToml.Tag as ButtonRoleMeta;
            if (jsonMeta != null)
            {
                jsonMeta.Role = showingJsonDevTab ? ButtonRole.Primary : ButtonRole.SurfaceNeutral;
                ApplyButtonTheme(btnDevTabJson, jsonMeta);
            }
            if (tomlMeta != null)
            {
                tomlMeta.Role = showingJsonDevTab ? ButtonRole.SurfaceNeutral : ButtonRole.Primary;
                ApplyButtonTheme(btnDevTabToml, tomlMeta);
            }
        }

        private static ScrollableControl FindScrollHost(Control control)
        {
            Control current = control == null ? null : control.Parent;
            while (current != null)
            {
                var scrollable = current as ScrollableControl;
                if (scrollable != null && scrollable.AutoScroll) return scrollable;
                current = current.Parent;
            }
            return null;
        }

        private void OnMainModelFieldChanged()
        {
            if (syncingDeveloperPanel || devConfigPanel == null || !devConfigPanel.Visible) return;
            SyncDeveloperPanelFromForm(!jsonEditorDirty);
        }

        private void SyncDeveloperPanelFromForm(bool updateJsonEditor)
        {
            if (txtModelJson == null || txtTomlPreview == null) return;
            if (devConfigPanel == null || !devConfigPanel.Visible) return;

            syncingDeveloperPanel = true;
            try
            {
                if (updateJsonEditor)
                {
                    bool includeKey = chkJsonIncludeApiKey != null && chkJsonIncludeApiKey.Checked;
                    txtModelJson.CodeText = MainModelJson.Export(
                        CaptureSettings(), CodexModelCatalog.GetCustomOptions(), includeKey);
                    jsonEditorDirty = false;
                }
                RefreshTomlPreview();
            }
            finally
            {
                syncingDeveloperPanel = false;
            }
        }

        private void RefreshTomlPreview()
        {
            if (txtTomlPreview == null) return;
            try
            {
                AppSettings settings = CaptureSettings();
                string previewCatalogPath = CodexModelCatalog.NeedsSpeedCatalog(settings)
                    ? Path.Combine(
                        Path.GetDirectoryName(modelCatalogPath),
                        "api-models",
                        CodexModelCatalog.GetSpeedCatalogFileName(
                            settings.Model, CodexModelCatalog.NormalizeSpeed(settings.ServiceTier)))
                    : null;
                txtTomlPreview.CodeText = TomlGenerator.Build(settings, previewCatalogPath);
            }
            catch (Exception ex)
            {
                txtTomlPreview.CodeText = "# 预览暂不可用：" + ex.Message;
            }
        }

        private void ApplyDeveloperJsonToForm()
        {
            if (txtModelJson == null) return;
            CustomDropdownOptions previousOptions = CodexModelCatalog.GetCustomOptions();
            try
            {
                AppSettings current = CaptureSettings();
                MainModelJsonApplyResult result = MainModelJson.Apply(
                    txtModelJson.CodeText, current, previousOptions);

                if (result.OptionsUpdated)
                    CodexModelCatalog.SetCustomOptions(result.Options);

                CodexModelCatalog.Validate(result.Settings);

                if (result.OptionsUpdated)
                    MainModelJson.SaveCustomOptions(customOptionsPath, result.Options);

                syncingDeveloperPanel = true;
                try
                {
                    ApplyMainModelSettingsFromJson(result.Settings);
                }
                finally
                {
                    syncingDeveloperPanel = false;
                }

                jsonEditorDirty = false;
                SyncDeveloperPanelFromForm(true);
                string message = "已应用到主模型表单（更新 " + result.UpdatedFieldCount + " 项" +
                    (result.OptionsUpdated ? "，自定义下拉选项已保存" : "") + "）。";
                SetJsonFeedback(message, false);
                lblStatus.Text = message;
            }
            catch (Exception ex)
            {
                CodexModelCatalog.SetCustomOptions(previousOptions);
                SetJsonFeedback("应用失败：" + ex.Message, true);
                lblStatus.Text = "JSON 应用失败：" + ex.Message;
            }
        }

        private void ApplyMainModelSettingsFromJson(AppSettings settings)
        {
            cmbSavedProvider.SelectedIndex = 0;
            txtProfile.Text = settings.Profile;
            if (settings.ProviderModeIndex >= 0 && settings.ProviderModeIndex < cmbProviderMode.Items.Count)
                cmbProviderMode.SelectedIndex = settings.ProviderModeIndex;
            txtProviderId.Text = settings.ProviderId;
            txtProviderName.Text = settings.ProviderName;
            txtBaseUrl.Text = AppSettings.CleanBaseUrl(settings.BaseUrl);
            txtMainKeyEnv.Text = settings.MainKeyEnv;
            txtMainApiKey.Text = AppSettings.CleanApiKey(settings.MainApiKey);
            RefreshModelChoices();
            cmbModel.Text = settings.Model;
            RestoreModelOptions(settings.Reasoning, settings.ServiceTier);
            chkSupportsWebSockets.Checked = settings.SupportsWebSockets;
            cmbLaunchPermissions.SelectedItem = settings.LaunchPermissions ?? CodexPermissions.Inherit;
            UpdateEnabledState();
            UpdateProfilePathLabel();
        }

        private void FormatDeveloperJson()
        {
            if (txtModelJson == null) return;
            try
            {
                string formatted = MainModelJson.FormatJson(txtModelJson.CodeText);
                bool wasDirty = jsonEditorDirty;
                syncingDeveloperPanel = true;
                try { txtModelJson.CodeText = formatted; }
                finally { syncingDeveloperPanel = false; }
                jsonEditorDirty = wasDirty;
                SetJsonFeedback("JSON 语法正常，已格式化。", false);
            }
            catch (Exception ex)
            {
                SetJsonFeedback(ex.Message, true);
            }
        }

        private void ImportDeveloperJsonFile()
        {
            using (var dialog = new OpenFileDialog())
            {
                dialog.Title = "导入主模型 JSON 配置";
                dialog.Filter = "JSON 文件 (*.json)|*.json|所有文件 (*.*)|*.*";
                dialog.CheckFileExists = true;
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                ImportDeveloperJsonFromPath(dialog.FileName);
            }
        }

        private void ImportDeveloperJsonFromPath(string filePath)
        {
            try
            {
                string content = File.ReadAllText(filePath, Encoding.UTF8);
                if (navTabs != null && navTabs.SelectedTab != mainModelTabPage)
                    navTabs.SelectedTab = mainModelTabPage;
                if (devConfigPanel != null && !devConfigPanel.Visible)
                {
                    devConfigPanel.Visible = true;
                    btnToggleDevPanel.Text = "▾ 收起开发者 JSON 配置与 TOML 预览";
                }
                SwitchDeveloperView(true);
                syncingDeveloperPanel = true;
                try { txtModelJson.CodeText = content; }
                finally { syncingDeveloperPanel = false; }
                jsonEditorDirty = true;
                ApplyDeveloperJsonToForm();
            }
            catch (Exception ex)
            {
                SetJsonFeedback("导入失败：" + ex.Message, true);
                lblStatus.Text = "导入 JSON 失败：" + ex.Message;
            }
        }

        private void ExportDeveloperJsonFile()
        {
            using (var dialog = new SaveFileDialog())
            {
                dialog.Title = "导出主模型 JSON 配置";
                dialog.Filter = "JSON 文件 (*.json)|*.json|所有文件 (*.*)|*.*";
                string profileName = String.IsNullOrWhiteSpace(txtProfile.Text) ? "profile" : txtProfile.Text.Trim();
                dialog.FileName = profileName + ".main-model.json";
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    string content = jsonEditorDirty
                        ? txtModelJson.CodeText
                        : MainModelJson.Export(CaptureSettings(), CodexModelCatalog.GetCustomOptions(),
                            chkJsonIncludeApiKey != null && chkJsonIncludeApiKey.Checked);
                    AtomicFile.WriteAllText(dialog.FileName, content, false);
                    SetJsonFeedback("已导出 JSON：" + dialog.FileName, false);
                    lblStatus.Text = "已导出主模型 JSON：" + dialog.FileName;
                }
                catch (Exception ex)
                {
                    SetJsonFeedback("导出失败：" + ex.Message, true);
                }
            }
        }

        private void ResetCustomDropdownOptions()
        {
            var answer = MessageBox.Show(this,
                "确定清空已自定义的下拉选项（models / reasoning_levels / speed_tiers / model_capabilities）并恢复内置默认列表？\r\n\r\n当前表单已填写的值不受影响。",
                "重置自定义选项", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (answer != DialogResult.Yes) return;
            try
            {
                CodexModelCatalog.SetCustomOptions(new CustomDropdownOptions());
                AtomicFile.TryDeleteSilently(customOptionsPath);
                RefreshModelChoices();
                RefreshModelOptions();
                jsonEditorDirty = false;
                SyncDeveloperPanelFromForm(true);
                SetJsonFeedback("已恢复内置默认下拉选项。", false);
                lblStatus.Text = "已重置自定义下拉选项。";
            }
            catch (Exception ex)
            {
                SetJsonFeedback("重置失败：" + ex.Message, true);
            }
        }

        private void CopyCodeText(string text, string successMessage)
        {
            try
            {
                if (!String.IsNullOrEmpty(text)) Clipboard.SetText(text);
                lblStatus.Text = successMessage;
                if (devJsonView != null && devJsonView.Visible) SetJsonFeedback(successMessage, false);
            }
            catch (Exception ex)
            {
                lblStatus.Text = "复制失败：" + ex.Message;
            }
        }

        private void SetJsonFeedback(string message, bool isError)
        {
            devJsonFeedbackIsError = isError;
            if (lblJsonFeedback == null) return;
            lblJsonFeedback.Text = message;
            SyncJsonFeedbackColor();
        }

        private void SyncJsonFeedbackColor()
        {
            if (lblJsonFeedback == null) return;
            lblJsonFeedback.ForeColor = devJsonFeedbackIsError ? currentPalette.WarningInk : currentPalette.Accent;
        }

        private void UpdateProviderModeHints()
        {
            if (cmbProviderMode == null) return;
            int mode = cmbProviderMode.SelectedIndex;
            if (lblProviderModeHint != null)
            {
                if (mode == AppSettings.ModeCustomChatCompletions)
                {
                    lblProviderModeHint.Text =
                        "兼容仅支持 /v1/chat/completions 的第三方服务（如 DeepSeek、通义、Kimi、GLM、OpenRouter 等）。" +
                        "启动 CLI 时自动托管带一次性会话令牌鉴权的本地桥接进程实时转译 Responses 协议（CLI 退出后自动回收）。";
                }
                else if (mode == AppSettings.ModeOpenAiBuiltIn)
                {
                    lblProviderModeHint.Text =
                        "使用官方 Codex 登录态（codex login），无需手动填写 API Base URL 与 API Key。";
                }
                else
                {
                    lblProviderModeHint.Text =
                        "直连原生支持 OpenAI Responses API 的第三方中转站或自建服务（零代理层，支持 WebSocket 与全部原生特性）。";
                }
            }
            if (lblBaseUrlHint != null)
            {
                lblBaseUrlHint.Text = mode == AppSettings.ModeCustomChatCompletions
                    ? "填服务商根地址、子路径网关（如 https://openrouter.ai/api）或 /v1 地址，也可直接填到 /chat/completions。"
                    : "需兼容 OpenAI Responses API；填服务商给出的根地址或以 /v1 结尾的地址。";
            }
        }

        // ---------- 模型下拉与智能推理联动 ----------

        private void RefreshModelChoices()
        {
            if (cmbModel == null || txtProviderId == null || txtBaseUrl == null) return;
            string[] models = IsCustomProviderSelected()
                ? CodexModelCatalog.MergeCustomModels(
                    providerStore.GetFetchedModelIds(txtProviderId.Text, txtBaseUrl.Text))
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
            string modelId = cmbModel.Text.Trim();
            CodexModelCatalog model = CodexModelCatalog.Find(modelId);
            string[] reasoningLevels = CodexModelCatalog.GetAvailableReasoningLevels(modelId);
            string[] speedTiers = CodexModelCatalog.GetAvailableSpeedTiers(modelId);

            string defaultLabel = "使用模型默认";
            if (model != null && !String.IsNullOrEmpty(model.DefaultReasoning))
                defaultLabel += "（" + model.DefaultReasoning + "）";
            else if (model == null)
                defaultLabel += "（不显式写入）";

            string resolvedReasoning = CodexModelCatalog.ResolveClosestReasoning(preferredReasoning, reasoningLevels);
            string resolvedSpeed = CodexModelCatalog.ResolveClosestSpeed(preferredSpeed, speedTiers);

            refreshingModelOptions = true;
            cmbReasoning.BeginUpdate();
            cmbReasoning.Items.Clear();
            cmbReasoning.Items.Add(new ModelOption("", defaultLabel));
            foreach (string level in reasoningLevels)
                cmbReasoning.Items.Add(new ModelOption(level, CodexModelCatalog.FormatReasoningLabel(level)));
            SelectModelOption(cmbReasoning, resolvedReasoning);
            cmbReasoning.EndUpdate();

            cmbServiceTier.BeginUpdate();
            cmbServiceTier.Items.Clear();
            cmbServiceTier.Items.Add(new ModelOption("auto", CodexModelCatalog.FormatSpeedLabel("auto")));
            foreach (string speed in speedTiers)
                cmbServiceTier.Items.Add(new ModelOption(speed, CodexModelCatalog.FormatSpeedLabel(speed)));
            SelectModelOption(cmbServiceTier, resolvedSpeed);
            cmbServiceTier.EndUpdate();
            refreshingModelOptions = false;

            if (lblStatus != null && !busyOperation)
            {
                bool reasoningAdjusted = !String.Equals(resolvedReasoning, preferredReasoning, StringComparison.Ordinal);
                bool speedAdjusted = !String.Equals(resolvedSpeed, preferredSpeed, StringComparison.Ordinal);
                if (reasoningAdjusted && speedAdjusted)
                {
                    lblStatus.Text = "模型 " + modelId + " 不支持原推理/速度档位，已自动匹配为 " +
                        (resolvedReasoning.Length == 0 ? "默认" : resolvedReasoning) + " / " + resolvedSpeed + "。";
                }
                else if (reasoningAdjusted)
                {
                    lblStatus.Text = "模型 " + modelId + " 不支持「" + preferredReasoning +
                        "」，推理强度已自动就近匹配为「" +
                        (resolvedReasoning.Length == 0 ? "使用模型默认" : resolvedReasoning) + "」。";
                }
                else if (speedAdjusted)
                {
                    lblStatus.Text = "模型 " + modelId + " 不支持原速度档位「" + preferredSpeed +
                        "」，响应速度已自动调整为「" + resolvedSpeed + "」。";
                }
            }
        }

        private void RestoreModelOptions(string reasoning, string speed)
        {
            preferredReasoning = CodexModelCatalog.NormalizeReasoning(reasoning);
            preferredSpeed = CodexModelCatalog.NormalizeSpeed(speed);
            RefreshModelOptions();
        }

        private static string SelectedValue(ComboBox combo)
        {
            if (combo == null) return "";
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
            if (combo.Items.Count > 0) combo.SelectedIndex = 0;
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
            permissionsPanel = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                ColumnCount = 2,
                RowCount = 2,
                Margin = Padding.Empty,
                Padding = new Padding(14, 8, 14, 8),
                Tag = "keep-color"
            };
            permissionsPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            permissionsPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            permissionsPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            permissionsPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            permissionsHeadingLabel = new Label
            {
                Text = "启动权限",
                AutoSize = true,
                MinimumSize = new Size(134, 0),
                Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold),
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(0, 3, 12, 0),
                Tag = "keep-color"
            };
            cmbLaunchPermissions = new NoWheelComboBox
            {
                AccessibleName = "启动权限",
                DropDownStyle = ComboBoxStyle.DropDownList,
                Width = 236,
                Anchor = AnchorStyles.Left
            };
            cmbLaunchPermissions.Items.AddRange(CodexPermissions.Options);
            permissionsDescriptionLabel = new Label
            {
                AutoSize = true,
                Margin = new Padding(3, 4, 0, 0),
                Tag = "adaptive-field|keep-color"
            };
            cmbLaunchPermissions.SelectedIndexChanged += delegate
            {
                SyncPermissionsPanelColors();
                OnMainModelFieldChanged();
            };
            cmbLaunchPermissions.SelectedItem = CodexPermissions.Inherit;
            permissionsPanel.Controls.Add(permissionsHeadingLabel, 0, 0);
            permissionsPanel.Controls.Add(cmbLaunchPermissions, 1, 0);
            permissionsPanel.Controls.Add(permissionsDescriptionLabel, 1, 1);
            return permissionsPanel;
        }

        private void SyncPermissionsPanelColors()
        {
            if (permissionsPanel == null || cmbLaunchPermissions == null) return;
            CodexPermissions permissions = SelectedLaunchPermissions();
            bool fullAccess = permissions == CodexPermissions.FullAccess;
            permissionsPanel.BackColor = fullAccess ? currentPalette.WarningSurface : currentPalette.AccentSurface;
            if (permissionsHeadingLabel != null)
                permissionsHeadingLabel.ForeColor = fullAccess ? currentPalette.WarningInk : currentPalette.Accent;
            if (permissionsDescriptionLabel != null)
            {
                permissionsDescriptionLabel.ForeColor = fullAccess ? currentPalette.WarningInk : currentPalette.Ink;
                permissionsDescriptionLabel.Text = permissions.Description;
            }
            cmbLaunchPermissions.BackColor = currentPalette.InputBack;
            cmbLaunchPermissions.ForeColor = currentPalette.Ink;
        }

        private CodexPermissions SelectedLaunchPermissions()
        {
            return cmbLaunchPermissions.SelectedItem as CodexPermissions ?? CodexPermissions.Inherit;
        }

        // ---------- 候选 API 库 ----------

        private void SavedProviderChanged()
        {
            if (refreshingProviders || cmbSavedProvider == null) return;
            var preset = cmbSavedProvider.SelectedItem as ProviderPreset;
            if (preset == null) return;

            cmbProviderMode.SelectedIndex = preset.ProviderModeIndex == AppSettings.ModeCustomChatCompletions
                ? AppSettings.ModeCustomChatCompletions : AppSettings.ModeCustomResponses;
            txtProviderId.Text = preset.ProviderId;
            txtProviderName.Text = preset.DisplayName;
            cmbModel.Text = preset.Model;
            txtBaseUrl.Text = AppSettings.CleanBaseUrl(preset.BaseUrl);
            txtMainKeyEnv.Text = preset.KeyEnvironmentName;
            txtMainApiKey.Text = "";
            chkShowMainApiKey.Checked = false;
            if (!String.IsNullOrWhiteSpace(preset.ProtectedApiKey))
            {
                try
                {
                    txtMainApiKey.Text = AppSettings.CleanApiKey(Crypto.UnprotectSecret(preset.ProtectedApiKey));
                }
                catch (Exception ex)
                {
                    lblStatus.Text = "已载入 API，但 Key 无法解密：" + ex.Message;
                    UpdateEnabledState();
                    SyncDeveloperPanelFromForm(true);
                    MessageBox.Show(
                        "API 配置已载入，但保存的 Key 无法由当前 Windows 用户解密。请重新输入 Key 并更新该候选 API。",
                        "Key 解密失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }
            UpdateEnabledState();
            SyncDeveloperPanelFromForm(true);
            lblStatus.Text = "已选用候选 API：" + preset.DisplayName;
        }

        private void SaveCurrentProviderPreset()
        {
            try
            {
                if (!IsCustomProviderSelected())
                    throw new InvalidOperationException("OpenAI 内置提供商不需要保存到第三方 API 候选库。");

                txtBaseUrl.Text = AppSettings.CleanBaseUrl(txtBaseUrl.Text);
                txtMainApiKey.Text = AppSettings.CleanApiKey(txtMainApiKey.Text);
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
                preset.ProviderModeIndex = cmbProviderMode.SelectedIndex;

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
                if (txtProviderId != null && ex.Message != null &&
                    ex.Message.IndexOf("提供商 ID", StringComparison.Ordinal) >= 0)
                {
                    var scrollPanel = FindScrollHost(txtProviderId) as StableScrollPanel;
                    if (scrollPanel != null) scrollPanel.EnsureVisible(txtProviderId);
                    txtProviderId.Focus();
                    txtProviderId.SelectAll();
                }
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
            SyncDeveloperPanelFromForm(true);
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
    }
}
