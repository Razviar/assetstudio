using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace AssetStudio.GUI.Theming
{
    using Color = System.Drawing.Color;
    using Font = System.Drawing.Font;

    /// <summary>
    /// The preview area. Draws <see cref="Control.BackgroundImage"/> over a checkerboard, so a texture's
    /// transparent parts show as transparent, and a placeholder when there is no image.
    /// </summary>
    public class PreviewPanel : Panel
    {
        public PreviewPanel()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        /// <summary>Shown when there is no image.</summary>
        [System.ComponentModel.DefaultValue("Preview not available")]
        public string Placeholder { get; set; } = "Preview not available";

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            var p = Theme.Current;
            var g = e.Graphics;
            using (var back = new SolidBrush(p.Preview))
                g.FillRectangle(back, ClientRectangle);

            var image = BackgroundImage;
            if (image == null)
            {
                DrawPlaceholder(g, p);
                return;
            }

            var r = ImageBounds(image);
            Theme.FillCheckerboard(g, r, LogicalToDeviceUnits(8), p);
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.InterpolationMode = r.Width < image.Width ? InterpolationMode.HighQualityBicubic : InterpolationMode.NearestNeighbor;
            g.DrawImage(image, r);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            // Everything is drawn in OnPaintBackground
        }

        private Rectangle ImageBounds(Image image)
        {
            var area = ClientRectangle;
            switch (BackgroundImageLayout)
            {
                case ImageLayout.Zoom:
                    var scale = Math.Min((double)area.Width / image.Width, (double)area.Height / image.Height);
                    var w = Math.Max(1, (int)Math.Round(image.Width * scale));
                    var h = Math.Max(1, (int)Math.Round(image.Height * scale));
                    return new Rectangle(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h);
                case ImageLayout.Stretch:
                    return area;
                case ImageLayout.None:
                    return new Rectangle(area.Location, image.Size);
                default:
                    return new Rectangle(area.X + (area.Width - image.Width) / 2, area.Y + (area.Height - image.Height) / 2, image.Width, image.Height);
            }
        }

        // A picture, from Segoe MDL2 Assets
        private const string Glyph = "\uEB9F";

        private void DrawPlaceholder(Graphics g, Palette p)
        {
            var color = p.IsDark ? ControlPaint.Light(p.Preview, 0.9f) : ControlPaint.Dark(p.Preview, 0.12f);
            var area = ClientRectangle;
            using var glyphFont = new Font("Segoe MDL2 Assets", 30f, FontStyle.Regular, GraphicsUnit.Point);
            using var textFont = new Font(Font.FontFamily, 11f, FontStyle.Regular, GraphicsUnit.Point);
            var glyph = TextRenderer.MeasureText(g, Glyph, glyphFont);
            var text = TextRenderer.MeasureText(g, Placeholder, textFont);
            var gap = LogicalToDeviceUnits(6);
            var top = area.Y + (area.Height - glyph.Height - gap - text.Height) / 2;
            var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
            TextRenderer.DrawText(g, Glyph, glyphFont, new Rectangle(area.X, top, area.Width, glyph.Height), color, flags);
            TextRenderer.DrawText(g, Placeholder, textFont, new Rectangle(area.X, top + glyph.Height + gap, area.Width, text.Height), color, flags);
        }
    }
}
