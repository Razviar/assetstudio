using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace AssetStudio.GUI.Theming
{
    using Color = System.Drawing.Color;
    using Font = System.Drawing.Font;

    /// <summary>
    /// A thin progress bar in the accent gradient, in place of the system's green one.
    /// </summary>
    public class FlatProgressBar : ProgressBar
    {
        public FlatProgressBar()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var p = Theme.Current;
            var g = e.Graphics;
            using (var chrome = new SolidBrush(Parent?.BackColor ?? p.Chrome))
                g.FillRectangle(chrome, ClientRectangle);

            // Shown only while something is in progress: nothing when idle or done
            var range = Maximum - Minimum;
            if (range <= 0 || Value <= Minimum || Value >= Maximum)
                return;

            var thickness = System.Math.Min(Height, LogicalToDeviceUnits(4));
            var track = new Rectangle(0, (Height - thickness) / 2, Width, thickness);
            using (var back = new SolidBrush(p.Border))
                ThemeRenderer.FillRounded(g, back, track, thickness / 2);
            var width = (int)((long)track.Width * (Value - Minimum) / range);
            if (width <= 0)
                return;
            var fill = new Rectangle(track.X, track.Y, width, track.Height);
            using var accent = new LinearGradientBrush(new Rectangle(track.X - 1, track.Y, track.Width + 2, track.Height), p.Accent, p.Accent2, LinearGradientMode.Horizontal);
            ThemeRenderer.FillRounded(g, accent, fill, thickness / 2);
        }
    }
}
