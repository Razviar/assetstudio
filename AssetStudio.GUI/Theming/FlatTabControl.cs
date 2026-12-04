using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace AssetStudio.GUI.Theming
{
    using Color = System.Drawing.Color;
    using Font = System.Drawing.Font;

    /// <summary>
    /// A tab control drawn flat: plain text tabs on the chrome, the selected one marked by an accent bar,
    /// and the pages framed by a hairline instead of the 3D border.
    /// </summary>
    public class FlatTabControl : TabControl
    {
        private int hotIndex = -1;

        public FlatTabControl()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnCreateControl()
        {
            base.OnCreateControl();
            SizeMode = TabSizeMode.Normal;
            Padding = new Point(LogicalToDeviceUnits(12), LogicalToDeviceUnits(5));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            var index = -1;
            for (var i = 0; i < TabCount; i++)
            {
                if (GetTabRect(i).Contains(e.Location))
                {
                    index = i;
                    break;
                }
            }
            if (index != hotIndex)
            {
                hotIndex = index;
                Invalidate();
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hotIndex != -1)
            {
                hotIndex = -1;
                Invalidate();
            }
        }

        protected override void OnSelectedIndexChanged(EventArgs e)
        {
            base.OnSelectedIndexChanged(e);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            var g = e.Graphics;
            g.Clear(p.Chrome);
            if (TabCount == 0)
                return;

            // The page area: a surface card framed by a hairline
            var page = DisplayRectangle;
            var frame = Rectangle.FromLTRB(0, GetTabRect(0).Bottom, Width - 1, Height - 1);
            using (var surface = new SolidBrush(p.Surface))
                g.FillRectangle(surface, Rectangle.FromLTRB(frame.Left, frame.Top, frame.Right + 1, frame.Bottom + 1));
            using (var border = new Pen(p.Border))
                g.DrawRectangle(border, frame);

            var bar = Math.Max(2, LogicalToDeviceUnits(2));
            var inset = LogicalToDeviceUnits(8);
            for (var i = 0; i < TabCount; i++)
            {
                var r = GetTabRect(i);
                var selected = i == SelectedIndex;
                if (i == hotIndex && !selected)
                {
                    using var hover = new SolidBrush(p.Hover);
                    var hr = new Rectangle(r.X + 1, r.Y + 2, r.Width - 2, r.Height - 3);
                    ThemeRenderer.FillRounded(g, hover, hr, LogicalToDeviceUnits(4));
                }
                var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
                TextRenderer.DrawText(g, TabPages[i].Text, Font, r, selected ? p.Text : p.TextMuted, flags);
                if (selected)
                {
                    var br = new Rectangle(r.X + inset, frame.Top - bar, Math.Max(1, r.Width - inset * 2), bar);
                    using var accent = new LinearGradientBrush(new Rectangle(br.X - 1, br.Y, br.Width + 2, br.Height), p.Accent, p.Accent2, LinearGradientMode.Horizontal);
                    g.FillRectangle(accent, br);
                }
            }
        }
    }
}
