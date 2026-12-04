using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace AssetStudio.GUI.Theming
{
    using Color = System.Drawing.Color;
    using Font = System.Drawing.Font;

    /// <summary>
    /// Draws menus, context menus and the status bar flat, in the current <see cref="Theme"/>'s colours.
    /// </summary>
    public sealed class ThemeRenderer : ToolStripProfessionalRenderer
    {
        public ThemeRenderer() : base(new ThemeColorTable())
        {
            RoundedEdges = false;
        }

        private static Palette P => Theme.Current;

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            var color = e.ToolStrip is ToolStripDropDown ? P.Raised : P.Chrome;
            using var brush = new SolidBrush(color);
            e.Graphics.FillRectangle(brush, e.AffectedBounds);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            if (e.ToolStrip is ToolStripDropDown)
            {
                using var pen = new Pen(P.Border);
                var r = e.AffectedBounds;
                e.Graphics.DrawRectangle(pen, r.X, r.Y, r.Width - 1, r.Height - 1);
            }
            else if (e.ToolStrip is StatusStrip)
            {
                using var pen = new Pen(P.Border);
                e.Graphics.DrawLine(pen, 0, 0, e.ToolStrip.Width, 0);
            }
        }

        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e)
        {
            // No separate margin colour: the drop-down is one flat surface
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            var item = e.Item;
            var g = e.Graphics;
            var r = new Rectangle(Point.Empty, item.Size);
            Color? fill = null;
            if (item.Selected || item.Pressed)
                fill = item.Pressed && item.IsOnDropDown == false ? P.Pressed : P.Hover;
            if (fill == null)
                return;
            if (item.IsOnDropDown)
                r = new Rectangle(r.X + 3, r.Y + 1, r.Width - 5, r.Height - 2);
            else
                r = new Rectangle(r.X + 1, r.Y + 2, r.Width - 2, r.Height - 4);
            using var brush = new SolidBrush(item.Enabled ? fill.Value : P.Raised);
            FillRounded(g, brush, r, 4);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? P.Text : P.TextMuted;
            if (e.Item.Owner is StatusStrip)
                e.TextColor = P.TextMuted;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = e.Item?.Enabled == false ? P.TextMuted : P.Text;
            base.OnRenderArrow(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            var g = e.Graphics;
            var r = e.ImageRectangle;
            r.Inflate(2, 2);
            using (var brush = new SolidBrush(P.AccentSoft))
                FillRounded(g, brush, r, 4);
            // A tick in the accent colour
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var w = r.Width;
            var h = r.Height;
            using (var pen = new Pen(P.Accent, System.Math.Max(1.6f, w / 9f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                g.DrawLines(pen, new[]
                {
                    new PointF(r.X + w * 0.26f, r.Y + h * 0.52f),
                    new PointF(r.X + w * 0.43f, r.Y + h * 0.69f),
                    new PointF(r.X + w * 0.75f, r.Y + h * 0.33f),
                });
            }
            g.SmoothingMode = old;
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            using var pen = new Pen(P.Border);
            var r = e.Item.ContentRectangle;
            if (e.Vertical)
            {
                var x = r.Width / 2;
                e.Graphics.DrawLine(pen, x, r.Top + 3, x, r.Bottom - 3);
            }
            else
            {
                var y = r.Height / 2;
                e.Graphics.DrawLine(pen, r.Left + 4, y, r.Right - 4, y);
            }
        }

        protected override void OnRenderStatusStripSizingGrip(ToolStripRenderEventArgs e)
        {
            using var brush = new SolidBrush(P.Border);
            var r = e.AffectedBounds;
            for (var i = 0; i < 3; i++)
            {
                for (var j = 0; j <= i; j++)
                {
                    e.Graphics.FillRectangle(brush, r.Right - 5 - j * 4, r.Bottom - 5 - (2 - i) * 4, 2, 2);
                }
            }
        }

        internal static void FillRounded(Graphics g, Brush brush, Rectangle r, int radius)
        {
            if (r.Width <= 0 || r.Height <= 0)
                return;
            var old = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using var path = RoundedRect(r, radius);
            g.FillPath(brush, path);
            g.SmoothingMode = old;
        }

        internal static GraphicsPath RoundedRect(Rectangle r, int radius)
        {
            var d = System.Math.Min(radius * 2, System.Math.Min(r.Width, r.Height));
            var path = new GraphicsPath();
            if (d <= 1)
            {
                path.AddRectangle(r);
                return path;
            }
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private sealed class ThemeColorTable : ProfessionalColorTable
        {
            public ThemeColorTable()
            {
                UseSystemColors = false;
            }

            public override Color MenuBorder => P.Border;
            public override Color MenuItemBorder => Color.Transparent;
            public override Color MenuItemSelected => P.Hover;
            public override Color MenuItemSelectedGradientBegin => P.Hover;
            public override Color MenuItemSelectedGradientEnd => P.Hover;
            public override Color MenuItemPressedGradientBegin => P.Pressed;
            public override Color MenuItemPressedGradientMiddle => P.Pressed;
            public override Color MenuItemPressedGradientEnd => P.Pressed;
            public override Color MenuStripGradientBegin => P.Chrome;
            public override Color MenuStripGradientEnd => P.Chrome;
            public override Color ToolStripDropDownBackground => P.Raised;
            public override Color ImageMarginGradientBegin => P.Raised;
            public override Color ImageMarginGradientMiddle => P.Raised;
            public override Color ImageMarginGradientEnd => P.Raised;
            public override Color SeparatorDark => P.Border;
            public override Color SeparatorLight => P.Border;
            public override Color StatusStripGradientBegin => P.Chrome;
            public override Color StatusStripGradientEnd => P.Chrome;
            public override Color ToolStripBorder => P.Border;
            public override Color ToolStripGradientBegin => P.Chrome;
            public override Color ToolStripGradientMiddle => P.Chrome;
            public override Color ToolStripGradientEnd => P.Chrome;
            public override Color CheckBackground => P.AccentSoft;
            public override Color CheckSelectedBackground => P.AccentSoft;
            public override Color CheckPressedBackground => P.AccentSoft;
            public override Color ButtonSelectedBorder => Color.Transparent;
        }
    }
}
