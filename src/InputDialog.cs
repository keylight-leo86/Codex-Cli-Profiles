using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace CodexCliProfileManager
{
    /// <summary>高 DPI 与深浅色主题自适应的单行文本输入对话框。</summary>
    internal sealed class InputDialog : Form
    {
        private readonly TextBox textBox;

        private InputDialog(string title, string label, string initialValue, ThemePalette palette)
        {
            ThemePalette p = palette ?? ThemePalette.Light;
            Text = title;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(436, 146);
            Font = new Font("Microsoft YaHei UI", 9F);
            BackColor = p.Surface;
            ForeColor = p.Ink;

            WinTheme.ApplyWindowFrameDarkMode(Handle, p.IsDark);

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 3,
                Padding = new Padding(16, 14, 16, 12),
                BackColor = p.Surface
            };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var lbl = new Label
            {
                Text = label,
                AutoSize = true,
                ForeColor = p.Ink,
                MaximumSize = new Size(400, 0),
                Margin = new Padding(0, 0, 0, 8)
            };
            root.Controls.Add(lbl, 0, 0);

            textBox = new TextBox
            {
                Text = initialValue ?? "",
                Dock = DockStyle.Top,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = p.InputBack,
                ForeColor = p.Ink,
                Margin = new Padding(0, 2, 0, 8)
            };
            root.Controls.Add(textBox, 0, 1);

            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false,
                Margin = Padding.Empty
            };

            var btnOk = UpdateConfirmDialog.MakeDialogButton("确定", p.Accent, Color.White, 86);
            btnOk.DialogResult = DialogResult.OK;

            var btnCancel = UpdateConfirmDialog.MakeDialogButton("取消", p.NeutralSurface, p.Ink, 82);
            btnCancel.DialogResult = DialogResult.Cancel;

            buttons.Controls.Add(btnOk);
            buttons.Controls.Add(btnCancel);
            root.Controls.Add(buttons, 0, 2);

            AcceptButton = btnOk;
            CancelButton = btnCancel;
            Controls.Add(root);
        }

        public static string Show(IWin32Window owner, string title, string label,
            string initialValue, ThemePalette palette = null)
        {
            using (var dialog = new InputDialog(title, label, initialValue, palette))
            {
                return dialog.ShowDialog(owner) == DialogResult.OK
                    ? dialog.textBox.Text.Trim()
                    : null;
            }
        }
    }

    /// <summary>
    /// 模型子串实时搜索与快速点选对话框：解决拉取到数百个第三方模型（如 OpenRouter / OneAPI）后原生 ComboBox 难以查找的问题。
    /// 支持多词空格与子串过滤、方向键上下直选、回车或双击确认。
    /// </summary>
    internal sealed class ModelSearchDialog : Form
    {
        private readonly string[] allModels;
        private readonly TextBox txtSearch;
        private readonly ListBox lstModels;
        private readonly Label lblCount;

        public string SelectedModelId { get; private set; }

        private ModelSearchDialog(string[] models, string currentModel, ThemePalette palette)
        {
            ThemePalette p = palette ?? ThemePalette.Light;
            allModels = models ?? new string[0];

            Text = "搜索并选择模型";
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            MinimumSize = new Size(440, 360);
            ClientSize = new Size(480, 420);
            Font = new Font("Microsoft YaHei UI", 9F);
            BackColor = p.Surface;
            ForeColor = p.Ink;

            WinTheme.ApplyWindowFrameDarkMode(Handle, p.IsDark);

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 4,
                Padding = new Padding(16, 14, 16, 12),
                BackColor = p.Surface
            };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            lblCount = new Label
            {
                Text = "输入关键词过滤模型（支持多个空格分隔的子串，上下方向键切换，回车确认）：",
                AutoSize = true,
                ForeColor = p.Muted,
                Margin = new Padding(0, 0, 0, 6)
            };
            root.Controls.Add(lblCount, 0, 0);

            txtSearch = new TextBox
            {
                Dock = DockStyle.Top,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = p.InputBack,
                ForeColor = p.Ink,
                Margin = new Padding(0, 0, 0, 8)
            };
            txtSearch.TextChanged += delegate { ApplyFilter(null); };
            txtSearch.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Down && lstModels.Items.Count > 0)
                {
                    lstModels.SelectedIndex = Math.Min(lstModels.Items.Count - 1, lstModels.SelectedIndex + 1);
                    e.Handled = true;
                }
                else if (e.KeyCode == Keys.Up && lstModels.Items.Count > 0)
                {
                    lstModels.SelectedIndex = Math.Max(0, lstModels.SelectedIndex - 1);
                    e.Handled = true;
                }
            };
            root.Controls.Add(txtSearch, 0, 1);

            lstModels = new ListBox
            {
                Dock = DockStyle.Fill,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = p.InputBack,
                ForeColor = p.Ink,
                IntegralHeight = false,
                Font = WinTheme.CreateCodeFont(9.5F),
                Margin = new Padding(0, 0, 0, 10)
            };
            lstModels.DoubleClick += delegate { ConfirmSelection(); };
            root.Controls.Add(lstModels, 0, 2);

            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false,
                Margin = Padding.Empty
            };

            var btnSelect = UpdateConfirmDialog.MakeDialogButton("选用模型", p.Accent, Color.White, 98);
            btnSelect.Click += delegate { ConfirmSelection(); };

            var btnCancel = UpdateConfirmDialog.MakeDialogButton("取消", p.NeutralSurface, p.Ink, 82);
            btnCancel.DialogResult = DialogResult.Cancel;

            buttons.Controls.Add(btnSelect);
            buttons.Controls.Add(btnCancel);
            root.Controls.Add(buttons, 0, 3);

            AcceptButton = btnSelect;
            CancelButton = btnCancel;
            Controls.Add(root);

            ApplyFilter(currentModel);
            Shown += delegate { txtSearch.Focus(); };
        }

        private void ApplyFilter(string preferredSelection)
        {
            string query = (txtSearch.Text ?? "").Trim();
            string[] tokens = query.Length == 0
                ? new string[0]
                : query.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);

            var matched = new List<string>();
            foreach (string id in allModels)
            {
                if (String.IsNullOrWhiteSpace(id)) continue;
                bool ok = true;
                for (int i = 0; i < tokens.Length; i++)
                {
                    if (id.IndexOf(tokens[i], StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        ok = false;
                        break;
                    }
                }
                if (ok) matched.Add(id);
            }

            lstModels.BeginUpdate();
            try
            {
                lstModels.Items.Clear();
                foreach (string item in matched)
                    lstModels.Items.Add(item);

                if (lstModels.Items.Count > 0)
                {
                    int idx = 0;
                    if (!String.IsNullOrWhiteSpace(preferredSelection))
                    {
                        for (int i = 0; i < matched.Count; i++)
                        {
                            if (String.Equals(matched[i], preferredSelection.Trim(), StringComparison.OrdinalIgnoreCase))
                            {
                                idx = i;
                                break;
                            }
                        }
                    }
                    lstModels.SelectedIndex = idx;
                }
            }
            finally
            {
                lstModels.EndUpdate();
            }

            lblCount.Text = tokens.Length == 0
                ? "共 " + allModels.Length + " 个候选模型（输入关键词实时过滤，上下键切换，回车确认）："
                : "匹配 " + matched.Count + " / " + allModels.Length + " 个模型：";
        }

        private void ConfirmSelection()
        {
            string picked = lstModels.SelectedItem as string;
            if (String.IsNullOrWhiteSpace(picked) && !String.IsNullOrWhiteSpace(txtSearch.Text))
                picked = txtSearch.Text.Trim();
            if (String.IsNullOrWhiteSpace(picked)) return;
            SelectedModelId = picked;
            DialogResult = DialogResult.OK;
            Close();
        }

        public static string Show(IWin32Window owner, string[] models, string currentModel, ThemePalette palette = null)
        {
            using (var dialog = new ModelSearchDialog(models, currentModel, palette))
            {
                return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.SelectedModelId : null;
            }
        }
    }
}
