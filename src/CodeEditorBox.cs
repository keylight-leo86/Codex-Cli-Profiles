using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace CodexCliProfileManager
{
    /// <summary>
    /// 轻量等宽代码编辑框（参考 CC-Switch 风格）：带左侧同步行号栏、淡边框与 Ctrl+A 快捷键。
    /// </summary>
    internal sealed class CodeEditorBox : UserControl
    {
        private const int EmGetFirstVisibleLine = 0x00CE;

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        private readonly LineNumberGutter gutter;
        private readonly CodeTextBox editor;

        public event EventHandler CodeTextChanged;

        public CodeEditorBox()
        {
            BackColor = Color.FromArgb(220, 229, 232);
            Padding = new Padding(1);

            var surface = new Panel();
            surface.Dock = DockStyle.Fill;
            surface.BackColor = Color.White;

            var codeFont = new Font("Consolas", 9.5F);

            editor = new CodeTextBox();
            editor.Dock = DockStyle.Fill;
            editor.Multiline = true;
            editor.WordWrap = false;
            editor.AcceptsTab = true;
            editor.AcceptsReturn = true;
            editor.ScrollBars = ScrollBars.Both;
            editor.BorderStyle = BorderStyle.None;
            editor.Font = codeFont;
            editor.BackColor = Color.White;
            editor.ForeColor = Color.FromArgb(28, 43, 50);
            editor.TextChanged += delegate
            {
                gutter.Invalidate();
                EventHandler handler = CodeTextChanged;
                if (handler != null) handler(this, EventArgs.Empty);
            };
            editor.Scrolled += delegate { gutter.Invalidate(); };
            editor.Resize += delegate { gutter.Invalidate(); };
            editor.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.Control && e.KeyCode == Keys.A)
                {
                    editor.SelectAll();
                    e.SuppressKeyPress = true;
                }
            };

            gutter = new LineNumberGutter(editor);
            gutter.Dock = DockStyle.Left;
            gutter.Width = 42;
            gutter.Font = codeFont;

            var editorHost = new Panel();
            editorHost.Dock = DockStyle.Fill;
            editorHost.BackColor = Color.White;
            editorHost.Padding = new Padding(6, 4, 4, 4);
            editorHost.Controls.Add(editor);

            surface.Controls.Add(editorHost);
            surface.Controls.Add(gutter);
            Controls.Add(surface);
        }

        public string CodeText
        {
            get { return editor.Text; }
            set
            {
                string next = value ?? "";
                if (editor.Text == next) return;
                editor.Text = next;
                editor.SelectionStart = 0;
                editor.SelectionLength = 0;
                if (editor.IsHandleCreated) editor.ScrollToCaret();
                gutter.Invalidate();
            }
        }

        public bool ReadOnly
        {
            get { return editor.ReadOnly; }
            set
            {
                editor.ReadOnly = value;
                editor.BackColor = value ? Color.FromArgb(249, 251, 252) : Color.White;
                if (editor.Parent != null) editor.Parent.BackColor = editor.BackColor;
            }
        }

        public bool EditorFocused
        {
            get { return editor.Focused; }
        }

        private sealed class CodeTextBox : TextBox
        {
            private const int WmVScroll = 0x0115;
            private const int WmMouseWheel = 0x020A;
            private const int WmKeyUp = 0x0101;
            private const int WmLButtonUp = 0x0202;

            public event EventHandler Scrolled;

            protected override void WndProc(ref Message m)
            {
                base.WndProc(ref m);
                if (m.Msg == WmVScroll || m.Msg == WmMouseWheel || m.Msg == WmKeyUp || m.Msg == WmLButtonUp)
                {
                    EventHandler handler = Scrolled;
                    if (handler != null) handler(this, EventArgs.Empty);
                }
            }
        }

        private sealed class LineNumberGutter : Control
        {
            private readonly TextBox target;

            public LineNumberGutter(TextBox target)
            {
                this.target = target;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                    ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
                BackColor = Color.FromArgb(244, 247, 248);
                ForeColor = Color.FromArgb(136, 152, 160);
                TabStop = false;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Rectangle rect = ClientRectangle;
                using (var bg = new SolidBrush(BackColor))
                    e.Graphics.FillRectangle(bg, rect);
                using (var border = new Pen(Color.FromArgb(228, 235, 238)))
                    e.Graphics.DrawLine(border, rect.Right - 1, 0, rect.Right - 1, rect.Bottom);

                if (!target.IsHandleCreated) return;
                int firstLine = SendMessage(target.Handle, EmGetFirstVisibleLine, IntPtr.Zero, IntPtr.Zero).ToInt32();
                int lineCount = Math.Max(1, target.Lines.Length);
                int lineHeight = Math.Max(12, TextRenderer.MeasureText(e.Graphics, "0", Font).Height);

                int y = 4;
                int line = firstLine;
                while (y < rect.Height && line < lineCount)
                {
                    var lineRect = new Rectangle(0, y, rect.Width - 8, lineHeight);
                    TextRenderer.DrawText(e.Graphics, (line + 1).ToString(), Font, lineRect, ForeColor,
                        TextFormatFlags.Right | TextFormatFlags.Top | TextFormatFlags.NoPadding);
                    y += lineHeight;
                    line++;
                }
            }
        }
    }
}
