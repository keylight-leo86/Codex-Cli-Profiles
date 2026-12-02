using System;
using System.Drawing;
using System.Windows.Forms;

namespace CodexCliProfileManager
{
    /// <summary>简单的单行文本输入对话框，替代 VB InputBox。</summary>
    internal sealed class InputDialog : Form
    {
        private readonly TextBox textBox;

        private InputDialog(string title, string label, string initialValue)
        {
            Text = title;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(420, 128);
            Font = new Font("Microsoft YaHei UI", 9F);

            var lbl = new Label();
            lbl.Text = label;
            lbl.AutoSize = true;
            lbl.Location = new Point(12, 14);
            lbl.MaximumSize = new Size(396, 0);

            textBox = new TextBox();
            textBox.Text = initialValue ?? "";
            textBox.SetBounds(12, 40, 396, 24);
            textBox.BorderStyle = BorderStyle.FixedSingle;

            var btnOk = new Button();
            btnOk.Text = "确定";
            btnOk.DialogResult = DialogResult.OK;
            btnOk.SetBounds(236, 82, 84, 30);
            btnOk.FlatStyle = FlatStyle.Flat;

            var btnCancel = new Button();
            btnCancel.Text = "取消";
            btnCancel.DialogResult = DialogResult.Cancel;
            btnCancel.SetBounds(326, 82, 82, 30);
            btnCancel.FlatStyle = FlatStyle.Flat;

            AcceptButton = btnOk;
            CancelButton = btnCancel;
            Controls.Add(lbl);
            Controls.Add(textBox);
            Controls.Add(btnOk);
            Controls.Add(btnCancel);
        }

        /// <summary>返回用户输入；取消时返回 null。</summary>
        public static string Show(IWin32Window owner, string title, string label, string initialValue)
        {
            using (var dialog = new InputDialog(title, label, initialValue))
            {
                return dialog.ShowDialog(owner) == DialogResult.OK
                    ? dialog.textBox.Text.Trim()
                    : null;
            }
        }
    }
}
