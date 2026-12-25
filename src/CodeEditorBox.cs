using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace CodexCliProfileManager
{
    /// <summary>
    /// 轻量等宽代码编辑框：优先使用 Cascadia Mono 字体栈，通过 EM_LINEINDEX + EM_POSFROMCHAR
    /// 读取每一行真实像素 Y 坐标实现零偏移行号栏，并支持深浅色主题无缝切换。
    /// </summary>
    internal sealed class CodeEditorBox : UserControl
    {
        private const int EmGetFirstVisibleLine = 0x00CE;
        private const int EmLineIndex = 0x00BB;
        private const int EmPosFromChar = 0x00D6;
        private const int EditorTopPadding = 4;

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        private readonly Panel surface;
        private readonly Panel editorHost;
        private readonly LineNumberGutter gutter;
        private readonly CodeTextBox editor;
        private ThemePalette currentPalette = ThemePalette.Light;

        public event EventHandler CodeTextChanged;

        public CodeEditorBox()
        {
            BackColor = currentPalette.Divider;
            Padding = new Padding(1);

            surface = new Panel();
            surface.Dock = DockStyle.Fill;
            surface.BackColor = currentPalette.InputBack;

            Font codeFont = WinTheme.CreateCodeFont(9.5F);

            editor = new CodeTextBox();
            editor.Dock = DockStyle.Fill;
            editor.Multiline = true;
            editor.WordWrap = false;
            editor.AcceptsTab = true;
            editor.AcceptsReturn = true;
            editor.ScrollBars = ScrollBars.Both;
            editor.BorderStyle = BorderStyle.None;
            editor.Font = codeFont;
            editor.BackColor = currentPalette.InputBack;
            editor.ForeColor = currentPalette.Ink;
            editor.TextChanged += delegate
            {
                UpdateGutterWidth();
                gutter.Invalidate();
                EventHandler handler = CodeTextChanged;
                if (handler != null) handler(this, EventArgs.Empty);
            };
            editor.Scrolled += delegate { gutter.Invalidate(); };
            editor.Resize += delegate
            {
                UpdateGutterWidth();
                gutter.Invalidate();
            };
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
            gutter.Width = 44;
            gutter.Font = codeFont;

            editorHost = new Panel();
            editorHost.Dock = DockStyle.Fill;
            editorHost.BackColor = currentPalette.InputBack;
            editorHost.Padding = new Padding(6, EditorTopPadding, 4, 4);
            editorHost.Controls.Add(editor);

            surface.Controls.Add(editorHost);
            surface.Controls.Add(gutter);
            Controls.Add(surface);
        }

        private void UpdateGutterWidth()
        {
            int lineCount = Math.Max(1, editor.Lines.Length);
            string sample = Math.Max(99, lineCount).ToString();
            int measured = TextRenderer.MeasureText(sample, gutter.Font).Width + 20;
            int targetWidth = Math.Max(44, measured);
            if (gutter.Width != targetWidth)
                gutter.Width = targetWidth;
        }

        public void ApplyTheme(ThemePalette palette)
        {
            currentPalette = palette ?? ThemePalette.Light;
            BackColor = currentPalette.Divider;
            Color editorBg = editor.ReadOnly ? currentPalette.InputReadOnlyBack : currentPalette.InputBack;
            surface.BackColor = editorBg;
            editorHost.BackColor = editorBg;
            editor.BackColor = editorBg;
            editor.ForeColor = currentPalette.Ink;
            gutter.ApplyPalette(currentPalette);
            Invalidate();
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
                UpdateGutterWidth();
                gutter.Invalidate();
            }
        }

        public bool ReadOnly
        {
            get { return editor.ReadOnly; }
            set
            {
                editor.ReadOnly = value;
                Color bg = value ? currentPalette.InputReadOnlyBack : currentPalette.InputBack;
                editor.BackColor = bg;
                editorHost.BackColor = bg;
                surface.BackColor = bg;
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
            private Color borderColor = ThemePalette.Light.Divider;

            public LineNumberGutter(TextBox target)
            {
                this.target = target;
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                    ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
                BackColor = ThemePalette.Light.GutterBack;
                ForeColor = ThemePalette.Light.GutterInk;
                TabStop = false;
            }

            public void ApplyPalette(ThemePalette palette)
            {
                BackColor = palette.GutterBack;
                ForeColor = palette.GutterInk;
                borderColor = palette.Divider;
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Rectangle rect = ClientRectangle;
                using (var bg = new SolidBrush(BackColor))
                    e.Graphics.FillRectangle(bg, rect);
                using (var border = new Pen(borderColor))
                    e.Graphics.DrawLine(border, rect.Right - 1, 0, rect.Right - 1, rect.Bottom);

                if (!target.IsHandleCreated) return;
                int firstLine = SendMessage(target.Handle, EmGetFirstVisibleLine, IntPtr.Zero, IntPtr.Zero).ToInt32();
                int lineCount = Math.Max(1, target.Lines.Length);
                int lineHeight = Math.Max(13, TextRenderer.MeasureText(e.Graphics, "0", Font).Height);
                int textLen = target.TextLength;

                int fallbackY = EditorTopPadding;
                for (int line = firstLine; line < lineCount; line++)
                {
                    int y = fallbackY;
                    int charIdx = SendMessage(target.Handle, EmLineIndex, (IntPtr)line, IntPtr.Zero).ToInt32();
                    if (charIdx >= 0 && charIdx < textLen)
                    {
                        long pos = SendMessage(target.Handle, EmPosFromChar, (IntPtr)charIdx, IntPtr.Zero).ToInt64();
                        if (pos >= 0)
                        {
                            short exactY = (short)((pos >> 16) & 0xFFFF);
                            y = exactY + EditorTopPadding;
                        }
                    }

                    if (y > rect.Height) break;
                    if (y + lineHeight >= 0)
                    {
                        var lineRect = new Rectangle(0, y, rect.Width - 8, lineHeight);
                        TextRenderer.DrawText(e.Graphics, (line + 1).ToString(), Font, lineRect, ForeColor,
                            TextFormatFlags.Right | TextFormatFlags.Top | TextFormatFlags.NoPadding);
                    }
                    fallbackY = y + lineHeight;
                }
            }
        }
    }
}
