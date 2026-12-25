using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace CodexCliProfileManager
{
    /// <summary>
    /// 3px 细长青绿流光进度条：空闲时退化为柔和分隔线，运行后台任务时平滑流动，支持深浅色主题同步。
    /// </summary>
    internal sealed class BusyIndicatorBar : Control
    {
        private Color idleSurfaceColor = Color.White;
        private Color trackColor;
        private Color accentColor;
        private Color idleDividerColor;
        private readonly Timer animationTimer;
        private float phase;
        private bool active;

        public BusyIndicatorBar(Color trackColor, Color accentColor, Color idleDividerColor)
        {
            this.trackColor = trackColor;
            this.accentColor = accentColor;
            this.idleDividerColor = idleDividerColor;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
            Height = 3;
            Dock = DockStyle.Fill;
            Margin = Padding.Empty;
            TabStop = false;

            animationTimer = new Timer();
            animationTimer.Interval = 24;
            animationTimer.Tick += delegate
            {
                phase += 0.028F;
                if (phase > 1.4F) phase = -0.4F;
                Invalidate();
            };
        }

        public void ApplyTheme(ThemePalette palette)
        {
            if (palette == null) return;
            idleSurfaceColor = palette.Surface;
            trackColor = palette.AccentSurface;
            accentColor = palette.Accent;
            idleDividerColor = palette.Divider;
            Invalidate();
        }

        public bool Active
        {
            get { return active; }
            set
            {
                if (active == value) return;
                active = value;
                if (active)
                {
                    phase = -0.35F;
                    animationTimer.Start();
                }
                else
                {
                    animationTimer.Stop();
                }
                Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Rectangle rect = ClientRectangle;
            if (rect.Width <= 0 || rect.Height <= 0) return;

            if (!active)
            {
                using (var bg = new SolidBrush(idleSurfaceColor))
                    e.Graphics.FillRectangle(bg, rect);
                using (var line = new SolidBrush(idleDividerColor))
                    e.Graphics.FillRectangle(line, 0, rect.Height - 1, rect.Width, 1);
                return;
            }

            using (var track = new SolidBrush(trackColor))
                e.Graphics.FillRectangle(track, rect);

            int barWidth = Math.Max(72, (int)(rect.Width * 0.28F));
            float x = phase * (rect.Width + barWidth) - barWidth;
            var barRect = new RectangleF(x, 0, barWidth, rect.Height);
            using (var brush = new LinearGradientBrush(
                new PointF(barRect.Left, 0), new PointF(barRect.Right, 0),
                trackColor, trackColor))
            {
                var blend = new ColorBlend(3);
                blend.Colors = new[] { trackColor, accentColor, trackColor };
                blend.Positions = new[] { 0.0F, 0.5F, 1.0F };
                brush.InterpolationColors = blend;
                e.Graphics.FillRectangle(brush, barRect);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                animationTimer.Stop();
                animationTimer.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
