using Microsoft.Win32;
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AssetStudio.GUI.Theming
{
    using Color = System.Drawing.Color;
    using Font = System.Drawing.Font;

    public enum ThemeMode
    {
        System,
        Light,
        Dark,
    }

    /// <summary>
    /// The colours of one theme. Accent and Accent2 are the two ends of the icon's gradient.
    /// </summary>
    public sealed class Palette
    {
        public bool IsDark { get; init; }
        /// <summary>Window background: menu bar, status bar, tab strips and the gutter between panes.</summary>
        public Color Chrome { get; init; }
        /// <summary>Content background: lists, trees and text areas.</summary>
        public Color Surface { get; init; }
        /// <summary>Drop-down menus, inputs and buttons.</summary>
        public Color Raised { get; init; }
        public Color Border { get; init; }
        public Color Text { get; init; }
        public Color TextMuted { get; init; }
        public Color Hover { get; init; }
        public Color Pressed { get; init; }
        public Color Accent { get; init; }
        public Color Accent2 { get; init; }
        /// <summary>Text drawn on the accent.</summary>
        public Color AccentText { get; init; }
        /// <summary>A tint of the accent for checked menu items.</summary>
        public Color AccentSoft { get; init; }
        public Color Preview { get; init; }
        public Color CheckerA { get; init; }
        public Color CheckerB { get; init; }

        public static readonly Palette Light = new()
        {
            IsDark = false,
            Chrome = Hex(0xF3F4F6),
            Surface = Hex(0xFFFFFF),
            Raised = Hex(0xFFFFFF),
            Border = Hex(0xDCDFE4),
            Text = Hex(0x1F2329),
            TextMuted = Hex(0x6B7280),
            Hover = Hex(0xE7E9ED),
            Pressed = Hex(0xDADDE3),
            Accent = Hex(0xE5174F),
            Accent2 = Hex(0xF5502F),
            AccentText = Hex(0xFFFFFF),
            AccentSoft = Hex(0xFCE4EA),
            Preview = Hex(0xE8EAEE),
            CheckerA = Hex(0xFFFFFF),
            CheckerB = Hex(0xE3E5E9),
        };

        public static readonly Palette Dark = new()
        {
            IsDark = true,
            Chrome = Hex(0x1B1D22),
            Surface = Hex(0x23262C),
            Raised = Hex(0x2B2E35),
            Border = Hex(0x373B44),
            Text = Hex(0xE6E8EC),
            TextMuted = Hex(0x9BA1AC),
            Hover = Hex(0x30343C),
            Pressed = Hex(0x3A3E47),
            Accent = Hex(0xFF2D6A),
            Accent2 = Hex(0xFF5A3C),
            AccentText = Hex(0xFFFFFF),
            AccentSoft = Hex(0x4A2433),
            Preview = Hex(0x15171B),
            CheckerA = Hex(0x2A2D33),
            CheckerB = Hex(0x202328),
        };

        private static Color Hex(int rgb) => Color.FromArgb(255, (rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);
    }

    /// <summary>
    /// Colours every form of the GUI: <see cref="Apply(Form)"/> walks a form's controls and styles each by type.
    /// The mode is a user setting; System follows the Windows app theme and changes with it.
    /// </summary>
    public static class Theme
    {
        public static ThemeMode Mode { get; private set; } = ThemeMode.System;
        public static Palette Current { get; private set; } = Palette.Light;
        public static event EventHandler Changed;

        private static readonly HashSet<Control> hooked = new();
        private static bool initialized;

        public static void Initialize(ThemeMode mode)
        {
            Mode = mode;
            Current = Resolve(mode);
            ToolStripManager.Renderer = new ThemeRenderer();
            if (!initialized)
            {
                initialized = true;
                SystemEvents.UserPreferenceChanged += (_, e) =>
                {
                    if (Mode == ThemeMode.System && e.Category == UserPreferenceCategory.General)
                    {
                        var palette = Resolve(ThemeMode.System);
                        if (palette != Current)
                            SetMode(ThemeMode.System);
                    }
                };
            }
        }

        public static void SetMode(ThemeMode mode)
        {
            Mode = mode;
            Current = Resolve(mode);
            ToolStripManager.Renderer = new ThemeRenderer();
            foreach (Form form in Application.OpenForms)
            {
                Apply(form);
                form.Invalidate(true);
            }
            Changed?.Invoke(null, EventArgs.Empty);
        }

        private static Palette Resolve(ThemeMode mode) => mode switch
        {
            ThemeMode.Light => Palette.Light,
            ThemeMode.Dark => Palette.Dark,
            _ => SystemUsesDark() ? Palette.Dark : Palette.Light,
        };

        private static bool SystemUsesDark()
        {
            try
            {
                using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                return key?.GetValue("AppsUseLightTheme") is int light && light == 0;
            }
            catch
            {
                return false;
            }
        }

        public static void Apply(Form form)
        {
            var p = Current;
            form.BackColor = p.Chrome;
            form.ForeColor = p.Text;
            WhenHandle(form, () => SetTitleBar(form, p));
            if (form.MainMenuStrip != null)
                ApplyToolStrip(form.MainMenuStrip, p);
            ApplyChildren(form, p);
        }

        private static void ApplyChildren(Control parent, Palette p)
        {
            foreach (Control c in parent.Controls)
            {
                ApplyControl(c, p);
                ApplyChildren(c, p);
            }
        }

        private static void ApplyControl(Control c, Palette p)
        {
            if (c.ContextMenuStrip != null)
                ApplyToolStrip(c.ContextMenuStrip, p);

            switch (c)
            {
                case ToolStrip strip:
                    ApplyToolStrip(strip, p);
                    break;
                case SplitContainer split:
                    split.BackColor = p.Chrome;
                    split.BorderStyle = BorderStyle.None;
                    split.Panel1.BackColor = p.Chrome;
                    split.Panel2.BackColor = p.Chrome;
                    break;
                case FlatTabControl tabs:
                    tabs.Invalidate();
                    break;
                case TabPage page:
                    page.UseVisualStyleBackColor = false;
                    page.BackColor = p.Surface;
                    page.ForeColor = p.Text;
                    break;
                case PreviewPanel preview:
                    preview.Invalidate();
                    break;
                case ListView list:
                    ApplyListView(list, p);
                    break;
                case TreeView tree:
                    ApplyTreeView(tree, p);
                    break;
                case RichTextBox rich:
                    rich.BackColor = p.Surface;
                    rich.ForeColor = p.Text;
                    rich.BorderStyle = BorderStyle.None;
                    WhenHandle(rich, () => SetWindowTheme(rich.Handle, p.IsDark ? "DarkMode_Explorer" : "Explorer", null));
                    break;
                case TextBox text:
                    ApplyTextBox(text, p);
                    break;
                case DataGridView grid:
                    ApplyGrid(grid, p);
                    break;
                case Button button:
                    ApplyButton(button, p);
                    break;
                case ComboBox combo:
                    combo.FlatStyle = FlatStyle.Flat;
                    combo.BackColor = p.Raised;
                    combo.ForeColor = p.Text;
                    break;
                case NumericUpDown number:
                    number.BackColor = p.Raised;
                    number.ForeColor = p.Text;
                    number.BorderStyle = BorderStyle.FixedSingle;
                    break;
                case CheckBox or RadioButton:
                    c.ForeColor = p.Text;
                    break;
                case GroupBox group:
                    group.ForeColor = p.Text;
                    group.BackColor = p.Chrome;
                    break;
                case FlatProgressBar progress:
                    progress.Invalidate();
                    break;
                case TrackBar track:
                    track.BackColor = c.Parent?.BackColor ?? p.Surface;
                    break;
                case Label label when label.Tag as string == "overlay":
                    // Drawn over the preview image: a dark badge that reads on any picture
                    label.BackColor = Color.FromArgb(185, 12, 13, 16);
                    label.ForeColor = Color.FromArgb(240, 240, 240);
                    break;
                case Label label when label.Tag as string == "muted":
                    label.ForeColor = p.TextMuted;
                    break;
                case Label label:
                    label.ForeColor = p.Text;
                    break;
                case Panel panel when panel.Tag as string == "surface":
                    panel.BackColor = p.Surface;
                    panel.ForeColor = p.Text;
                    break;
                case TableLayoutPanel or FlowLayoutPanel:
                    c.BackColor = c.Parent?.BackColor ?? p.Chrome;
                    c.ForeColor = p.Text;
                    break;
            }
        }

        private static void ApplyToolStrip(ToolStrip strip, Palette p)
        {
            strip.RenderMode = ToolStripRenderMode.ManagerRenderMode;
            strip.BackColor = strip is ToolStripDropDown ? p.Raised : p.Chrome;
            strip.ForeColor = p.Text;
            foreach (ToolStripItem item in strip.Items)
                ApplyToolStripItem(item, p);
        }

        private static void ApplyToolStripItem(ToolStripItem item, Palette p)
        {
            item.ForeColor = p.Text;
            switch (item)
            {
                case ToolStripComboBox combo:
                    combo.FlatStyle = FlatStyle.Flat;
                    combo.BackColor = p.Surface;
                    combo.ForeColor = p.Text;
                    break;
                case ToolStripTextBox text:
                    text.BorderStyle = BorderStyle.FixedSingle;
                    text.BackColor = p.Surface;
                    text.ForeColor = p.Text;
                    break;
                case ToolStripDropDownItem drop when drop.HasDropDownItems || drop.DropDown != null:
                    if (drop.HasDropDownItems)
                    {
                        drop.DropDown.BackColor = p.Raised;
                        foreach (ToolStripItem child in drop.DropDownItems)
                            ApplyToolStripItem(child, p);
                    }
                    break;
            }
        }

        private static void ApplyTextBox(TextBox text, Palette p)
        {
            text.ForeColor = p.Text;
            if (text.Multiline)
            {
                text.BackColor = p.Surface;
                text.BorderStyle = BorderStyle.None;
                WhenHandle(text, () => SetWindowTheme(text.Handle, p.IsDark ? "DarkMode_Explorer" : "Explorer", null));
            }
            else
            {
                text.BackColor = p.Raised;
                text.BorderStyle = BorderStyle.Fixed3D;
                WhenHandle(text, () =>
                {
                    // Null restores the default theme after a switch back from dark
                    SetWindowTheme(text.Handle, p.IsDark ? "DarkMode_CFD" : null, null);
                    // Room between the border and the text
                    var margin = text.LogicalToDeviceUnits(4);
                    SendMessage(text.Handle, EM_SETMARGINS, (IntPtr)(EC_LEFTMARGIN | EC_RIGHTMARGIN), (IntPtr)(margin | (margin << 16)));
                });
            }
        }

        private static void ApplyButton(Button button, Palette p)
        {
            var primary = button.FindForm()?.AcceptButton == button;
            button.FlatStyle = FlatStyle.Flat;
            button.UseVisualStyleBackColor = false;
            button.FlatAppearance.BorderSize = primary ? 0 : 1;
            button.FlatAppearance.BorderColor = p.Border;
            button.BackColor = primary ? p.Accent : p.Raised;
            button.ForeColor = primary ? p.AccentText : p.Text;
            button.FlatAppearance.MouseOverBackColor = primary ? ControlPaint.Light(p.Accent, 0.15f) : p.Hover;
            button.FlatAppearance.MouseDownBackColor = primary ? ControlPaint.Dark(p.Accent, 0.05f) : p.Pressed;
        }

        private static void ApplyListView(ListView list, Palette p)
        {
            list.BackColor = p.Surface;
            list.ForeColor = p.Text;
            list.BorderStyle = BorderStyle.None;
            list.GridLines = false;
            if (list.View == View.Details && hooked.Add(list))
            {
                // Rows are drawn here, so selection looks the same in both themes and on any Windows
                list.OwnerDraw = true;
                list.DrawColumnHeader += DrawColumnHeader;
                list.DrawItem += (_, e) => e.DrawDefault = false;
                list.DrawSubItem += DrawSubItem;
                list.GotFocus += (_, _) => list.Invalidate();
                list.LostFocus += (_, _) => list.Invalidate();
                typeof(Control).GetProperty("DoubleBuffered", BindingFlags.NonPublic | BindingFlags.Instance)?.SetValue(list, true);
                // Column widths are set in 96 DPI pixels and, unlike controls, are not scaled with the form
                var scale = list.DeviceDpi / 96f;
                if (scale > 1.01f)
                {
                    foreach (ColumnHeader column in list.Columns)
                        column.Width = (int)Math.Round(column.Width * scale);
                }
                // Rows a little taller than the text: a 1 px wide image list sets the row height
                if (list.SmallImageList == null)
                {
                    var height = list.Font.Height + list.LogicalToDeviceUnits(8);
                    list.SmallImageList = new ImageList { ImageSize = new Size(1, height) };
                }
            }
            WhenHandle(list, () =>
            {
                // Dark mode needs the dark theme for its scroll bars. That theme also draws a line down
                // the empty space below the last row at every column edge, and group titles in dark
                // blue: ListPainter covers both. Light keeps the default theme, which draws no lines.
                SetWindowTheme(list.Handle, p.IsDark ? "DarkMode_Explorer" : null, null);
                var header = SendMessage(list.Handle, LVM_GETHEADER, IntPtr.Zero, IntPtr.Zero);
                if (header != IntPtr.Zero)
                    SetWindowTheme(header, p.IsDark ? "DarkMode_ItemsView" : "ItemsView", null);
                if (!listPainters.ContainsKey(list))
                    listPainters[list] = new ListPainter(list);
                listPainters[list].Attach(header);
            });
        }

        private static readonly Dictionary<ListView, ListPainter> listPainters = new();

        /// <summary>
        /// Draws what the list's own owner drawing does not reach: group titles, the space below the
        /// last row (over the column lines the dark theme draws there) and the header right of the
        /// last column.
        /// </summary>
        private sealed class ListPainter : NativeWindow
        {
            private readonly ListView list;
            private readonly HeaderFiller header = new();

            public ListPainter(ListView list)
            {
                this.list = list;
                list.HandleDestroyed += (_, _) =>
                {
                    ReleaseHandle();
                    header.ReleaseHandle();
                };
            }

            public void Attach(IntPtr headerHandle)
            {
                if (Handle != list.Handle)
                {
                    if (Handle != IntPtr.Zero)
                        ReleaseHandle();
                    AssignHandle(list.Handle);
                }
                if (header.Handle != headerHandle)
                {
                    if (header.Handle != IntPtr.Zero)
                        header.ReleaseHandle();
                    if (headerHandle != IntPtr.Zero)
                        header.AssignHandle(headerHandle);
                }
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WM_REFLECT_NOTIFY && DrawGroupTitle(ref m))
                    return;
                base.WndProc(ref m);
                if (m.Msg == WM_PAINT && Current.IsDark)
                    PaintEmptyArea();
            }

            /// <summary>Draws a group's title row: its name in the accent colour, then a line.</summary>
            private bool DrawGroupTitle(ref Message m)
            {
                if (Marshal.PtrToStructure<NMHDR>(m.LParam).code != NM_CUSTOMDRAW)
                    return false;
                var draw = Marshal.PtrToStructure<NMLVCUSTOMDRAW>(m.LParam);
                // A group comes in the paint stage itself
                if ((draw.dwDrawStage != CDDS_PREPAINT && draw.dwDrawStage != CDDS_ITEMPREPAINT) || draw.dwItemType != LVCDI_GROUP)
                    return false;
                var id = (int)draw.dwItemSpec;
                var group = FindGroup(id);
                var rect = new RECT { Top = LVGGR_HEADER };
                if (group == null || SendMessage(list.Handle, LVM_GETGROUPRECT, (IntPtr)id, ref rect) == IntPtr.Zero)
                    return false;

                var p = Current;
                var bounds = Rectangle.FromLTRB(rect.Left, rect.Top, Math.Max(rect.Right, list.ClientSize.Width), rect.Bottom);
                using var g = Graphics.FromHdc(draw.hdc);
                using (var back = new SolidBrush(list.BackColor))
                    g.FillRectangle(back, bounds);
                using var font = new Font(list.Font, FontStyle.Bold);
                var pad = list.LogicalToDeviceUnits(10);
                // Default padding, as the rows have, so the title lines up with their text
                var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
                var text = group.Header ?? string.Empty;
                var width = TextRenderer.MeasureText(g, text, font, bounds.Size, flags).Width;
                TextRenderer.DrawText(g, text, font, new Rectangle(bounds.X + pad, bounds.Y, bounds.Width - pad, bounds.Height), p.Accent, flags);
                var lineLeft = bounds.X + pad + width + pad;
                if (lineLeft < bounds.Right - pad)
                {
                    using var line = new Pen(p.Border);
                    var y = bounds.Y + bounds.Height / 2;
                    g.DrawLine(line, lineLeft, y, bounds.Right - pad, y);
                }
                m.Result = (IntPtr)CDRF_SKIPDEFAULT;
                return true;
            }

            private ListViewGroup FindGroup(int id)
            {
                if (GroupId == null)
                    return null;
                foreach (ListViewGroup group in list.Groups)
                {
                    if (GroupId.GetValue(group) is int value && value == id)
                        return group;
                }
                return null;
            }

            // The id the native list knows a group by; WinForms keeps it internal
            private static readonly PropertyInfo GroupId = typeof(ListViewGroup).GetProperty("ID", BindingFlags.NonPublic | BindingFlags.Instance);

            private void PaintEmptyArea()
            {
                var client = list.ClientRectangle;
                var top = ContentBottom();
                if (top >= client.Bottom)
                    return;
                using var g = Graphics.FromHwnd(list.Handle);
                using var brush = new SolidBrush(list.BackColor);
                g.FillRectangle(brush, client.Left, top, client.Width, client.Bottom - top);
            }

            /// <summary>The bottom of the lowest row on screen, or of the header when there are no rows.</summary>
            private int ContentBottom()
            {
                var bottom = 0;
                var header = SendMessage(list.Handle, LVM_GETHEADER, IntPtr.Zero, IntPtr.Zero);
                if (header != IntPtr.Zero && GetWindowRect(header, out var hr))
                    bottom = hr.Bottom - hr.Top;

                var count = list.VirtualMode ? list.VirtualListSize : list.Items.Count;
                if (count == 0)
                    return bottom;
                if (list.VirtualMode || list.Groups.Count == 0)
                {
                    // Rows run in index order: the last one on screen is the lowest
                    var first = (int)SendMessage(list.Handle, LVM_GETTOPINDEX, IntPtr.Zero, IntPtr.Zero);
                    var page = (int)SendMessage(list.Handle, LVM_GETCOUNTPERPAGE, IntPtr.Zero, IntPtr.Zero);
                    return Math.Max(bottom, RowBottom(Math.Min(count - 1, first + page)));
                }
                // In groups, rows are not in index order
                foreach (ListViewItem item in list.Items)
                    bottom = Math.Max(bottom, RowBottom(item.Index));
                return bottom;
            }

            private int RowBottom(int index)
            {
                var rect = new RECT { Left = LVIR_BOUNDS };
                return SendMessage(list.Handle, LVM_GETITEMRECT, (IntPtr)index, ref rect) != IntPtr.Zero ? rect.Bottom : 0;
            }
        }

        /// <summary>
        /// Paints the header right of its last column like the columns, which the list's header
        /// drawing does not reach: the dark header theme leaves a darker block there.
        /// </summary>
        private sealed class HeaderFiller : NativeWindow
        {
            protected override void WndProc(ref Message m)
            {
                base.WndProc(ref m);
                if (m.Msg == WM_PAINT)
                    PaintFiller();
            }

            private void PaintFiller()
            {
                var right = 0;
                var count = (int)SendMessage(Handle, HDM_GETITEMCOUNT, IntPtr.Zero, IntPtr.Zero);
                if (count > 0)
                {
                    var last = SendMessage(Handle, HDM_ORDERTOINDEX, (IntPtr)(count - 1), IntPtr.Zero);
                    var item = new RECT();
                    if (SendMessage(Handle, HDM_GETITEMRECT, last, ref item) != IntPtr.Zero)
                        right = item.Right;
                }
                if (!GetClientRect(Handle, out var client) || right >= client.Right)
                    return;
                var p = Current;
                using var g = Graphics.FromHwnd(Handle);
                using (var back = new SolidBrush(p.Surface))
                    g.FillRectangle(back, right, 0, client.Right - right, client.Bottom);
                using var line = new Pen(p.Border);
                g.DrawLine(line, right, client.Bottom - 1, client.Right, client.Bottom - 1);
            }
        }

        // Header and cells share it, so a column's text lines up with its title.
        // The column shown first has room for the selection bar.
        private static int CellPadding(ListView list, int column) =>
            list.LogicalToDeviceUnits(column < list.Columns.Count && list.Columns[column].DisplayIndex == 0 ? 10 : 6);

        private static void DrawSubItem(object sender, DrawListViewSubItemEventArgs e)
        {
            var p = Current;
            var list = (ListView)sender;
            var g = e.Graphics;
            var selected = e.Item.Selected;
            var bounds = e.Bounds;
            // The first column's bounds span the whole row. Its cell starts after the columns shown
            // before it: the classes list shows its second column first.
            if (e.ColumnIndex == 0 && list.Columns.Count > 1)
            {
                var before = 0;
                foreach (ColumnHeader column in list.Columns)
                {
                    if (column.DisplayIndex < list.Columns[0].DisplayIndex)
                        before += column.Width;
                }
                bounds = new Rectangle(e.Bounds.X + before, e.Bounds.Y, list.Columns[0].Width, e.Bounds.Height);
            }
            var shownFirst = list.Columns.Count <= e.ColumnIndex || list.Columns[e.ColumnIndex].DisplayIndex == 0;

            var back = selected ? (list.Focused ? p.AccentSoft : p.Hover) : list.BackColor;
            using (var brush = new SolidBrush(back))
                g.FillRectangle(brush, bounds);
            if (selected && shownFirst)
            {
                var inset = list.LogicalToDeviceUnits(4);
                var bar = new Rectangle(bounds.X, bounds.Y + inset, list.LogicalToDeviceUnits(3), Math.Max(1, bounds.Height - inset * 2));
                using var accent = new SolidBrush(list.Focused ? p.Accent : p.TextMuted);
                ThemeRenderer.FillRounded(g, accent, bar, bar.Width / 2);
            }

            var pad = CellPadding(list, e.ColumnIndex);
            var textBounds = Rectangle.FromLTRB(bounds.Left + pad, bounds.Top, bounds.Right - list.LogicalToDeviceUnits(4), bounds.Bottom);
            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
            flags |= list.Columns.Count > e.ColumnIndex && list.Columns[e.ColumnIndex].TextAlign == HorizontalAlignment.Right ? TextFormatFlags.Right : TextFormatFlags.Left;
            TextRenderer.DrawText(g, e.SubItem?.Text ?? string.Empty, list.Font, textBounds, p.Text, flags);
        }

        private static void DrawColumnHeader(object sender, DrawListViewColumnHeaderEventArgs e)
        {
            var p = Current;
            var list = (ListView)sender;
            var g = e.Graphics;
            using (var back = new SolidBrush(p.Surface))
                g.FillRectangle(back, e.Bounds);
            using (var line = new Pen(p.Border))
            {
                g.DrawLine(line, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
                var inset = e.Bounds.Height / 4;
                g.DrawLine(line, e.Bounds.Right - 1, e.Bounds.Top + inset, e.Bounds.Right - 1, e.Bounds.Bottom - inset);
            }
            var pad = CellPadding(list, e.ColumnIndex);
            var textBounds = new Rectangle(e.Bounds.X + pad, e.Bounds.Y, Math.Max(0, e.Bounds.Width - pad - list.LogicalToDeviceUnits(4)), e.Bounds.Height);
            var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
            flags |= e.Header.TextAlign switch
            {
                HorizontalAlignment.Right => TextFormatFlags.Right,
                HorizontalAlignment.Center => TextFormatFlags.HorizontalCenter,
                _ => TextFormatFlags.Left,
            };
            TextRenderer.DrawText(g, e.Header.Text, e.Font, textBounds, p.TextMuted, flags);
        }

        private static void ApplyTreeView(TreeView tree, Palette p)
        {
            tree.BackColor = p.Surface;
            tree.ForeColor = p.Text;
            tree.LineColor = p.Border;
            tree.BorderStyle = BorderStyle.None;
            tree.ShowLines = false;
            if (hooked.Add(tree))
                tree.ItemHeight = tree.Font.Height + tree.LogicalToDeviceUnits(6);
            if (tree.CheckBoxes)
            {
                // The system's check boxes are drawn once, in the theme the tree had when it was
                // created: white boxes in dark mode. These follow the palette.
                var size = tree.LogicalToDeviceUnits(14);
                var boxes = new ImageList { ImageSize = new Size(size, size), ColorDepth = ColorDepth.Depth32Bit };
                boxes.Images.Add(CheckBoxImage(size, false, p));
                boxes.Images.Add(CheckBoxImage(size, true, p));
                var previous = tree.StateImageList;
                tree.StateImageList = boxes;
                previous?.Dispose();
            }
            WhenHandle(tree, () => SetWindowTheme(tree.Handle, p.IsDark ? "DarkMode_Explorer" : "Explorer", null));
        }

        private static Bitmap CheckBoxImage(int size, bool check, Palette p)
        {
            var bitmap = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(bitmap);
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var box = new Rectangle(1, 1, size - 3, size - 3);
            var radius = Math.Max(2, size / 6);
            using var path = ThemeRenderer.RoundedRect(box, radius);
            if (check)
            {
                using var fill = new SolidBrush(p.Accent);
                g.FillPath(fill, path);
                using var tick = new Pen(p.AccentText, Math.Max(1.5f, size / 8f)) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round, LineJoin = System.Drawing.Drawing2D.LineJoin.Round };
                g.DrawLines(tick, new[]
                {
                    new PointF(box.X + box.Width * 0.24f, box.Y + box.Height * 0.52f),
                    new PointF(box.X + box.Width * 0.43f, box.Y + box.Height * 0.70f),
                    new PointF(box.X + box.Width * 0.77f, box.Y + box.Height * 0.32f),
                });
            }
            else
            {
                using var fill = new SolidBrush(p.Raised);
                g.FillPath(fill, path);
                using var border = new Pen(p.TextMuted, Math.Max(1f, size / 14f));
                g.DrawPath(border, path);
            }
            return bitmap;
        }

        private static void ApplyGrid(DataGridView grid, Palette p)
        {
            grid.BorderStyle = BorderStyle.None;
            grid.BackgroundColor = p.Surface;
            grid.GridColor = p.Border;
            grid.EnableHeadersVisualStyles = false;
            grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
            grid.RowHeadersVisible = false;
            grid.DefaultCellStyle.BackColor = p.Surface;
            grid.DefaultCellStyle.ForeColor = p.Text;
            grid.DefaultCellStyle.SelectionBackColor = p.AccentSoft;
            grid.DefaultCellStyle.SelectionForeColor = p.Text;
            grid.ColumnHeadersDefaultCellStyle.BackColor = p.Chrome;
            grid.ColumnHeadersDefaultCellStyle.ForeColor = p.TextMuted;
            grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = p.Chrome;
            grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = p.TextMuted;
            if (hooked.Add(grid))
            {
                // Row heights are pixels the form does not scale: rows a little taller than the text
                grid.RowTemplate.Height = grid.Font.Height + grid.LogicalToDeviceUnits(8);
                foreach (DataGridViewRow row in grid.Rows)
                    row.Height = grid.RowTemplate.Height;
                var pad = new Padding(grid.LogicalToDeviceUnits(4), 0, grid.LogicalToDeviceUnits(4), 0);
                grid.DefaultCellStyle.Padding = pad;
                grid.ColumnHeadersDefaultCellStyle.Padding = pad;
                // Column widths are 96 DPI pixels too
                var scale = grid.DeviceDpi / 96f;
                if (scale > 1.01f)
                {
                    foreach (DataGridViewColumn column in grid.Columns)
                    {
                        if (column.AutoSizeMode != DataGridViewAutoSizeColumnMode.Fill)
                            column.Width = (int)Math.Round(column.Width * scale);
                    }
                }
            }
            WhenHandle(grid, () => SetWindowTheme(grid.Handle, p.IsDark ? "DarkMode_Explorer" : "Explorer", null));
        }

        private static void SetTitleBar(Form form, Palette p)
        {
            var dark = p.IsDark ? 1 : 0;
            DwmSetWindowAttribute(form.Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
            // Windows 11: give the caption the chrome colour so title bar and menu bar read as one
            var caption = ColorTranslator.ToWin32(p.Chrome);
            DwmSetWindowAttribute(form.Handle, DWMWA_CAPTION_COLOR, ref caption, sizeof(int));
            var text = ColorTranslator.ToWin32(p.Text);
            DwmSetWindowAttribute(form.Handle, DWMWA_TEXT_COLOR, ref text, sizeof(int));
        }

        /// <summary>
        /// Runs a native call now if the control has its window, and again each time the window is
        /// created: some controls recreate theirs when a property changes (a tree view when its check
        /// boxes are set), and a new window starts with the default theme.
        /// </summary>
        private static void WhenHandle(Control c, Action action)
        {
            if (!nativeStyles.ContainsKey(c))
            {
                c.HandleCreated += (_, _) =>
                {
                    if (nativeStyles.TryGetValue(c, out var latest))
                        latest();
                };
                c.Disposed += (_, _) => nativeStyles.Remove(c);
            }
            // The latest call replaces the one for the previous theme
            nativeStyles[c] = action;
            if (c.IsHandleCreated)
                action();
        }

        private static readonly Dictionary<Control, Action> nativeStyles = new();

        public static void FillCheckerboard(Graphics g, Rectangle r, int cell, Palette p)
        {
            using var a = new SolidBrush(p.CheckerA);
            using var b = new SolidBrush(p.CheckerB);
            g.FillRectangle(a, r);
            for (var y = r.Top; y < r.Bottom; y += cell)
            {
                var odd = ((y - r.Top) / cell) % 2 == 1;
                for (var x = r.Left + (odd ? cell : 0); x < r.Right; x += cell * 2)
                {
                    g.FillRectangle(b, x, y, Math.Min(cell, r.Right - x), Math.Min(cell, r.Bottom - y));
                }
            }
        }

        private const int LVM_GETHEADER = 0x101F;
        private const int LVM_GETITEMRECT = 0x100E;
        private const int LVM_GETTOPINDEX = 0x1027;
        private const int LVM_GETCOUNTPERPAGE = 0x1028;
        private const int LVM_GETGROUPRECT = 0x1062;
        private const int LVGGR_HEADER = 1;
        private const int LVIR_BOUNDS = 0;
        private const int LVCDI_GROUP = 1;
        private const int HDM_GETITEMCOUNT = 0x1200;
        private const int HDM_GETITEMRECT = 0x1207;
        private const int HDM_ORDERTOINDEX = 0x120F;
        private const int NM_CUSTOMDRAW = -12;
        private const int CDDS_PREPAINT = 0x1;
        private const int CDDS_ITEMPREPAINT = 0x10001;
        private const int CDRF_SKIPDEFAULT = 0x4;
        private const int WM_REFLECT_NOTIFY = 0x2000 + 0x004E;
        private const int WM_PAINT = 0x000F;
        private const int EM_SETMARGINS = 0xD3;
        private const int EC_LEFTMARGIN = 0x1;
        private const int EC_RIGHTMARGIN = 0x2;
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        private const int DWMWA_CAPTION_COLOR = 35;
        private const int DWMWA_TEXT_COLOR = 36;

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr hWnd, string pszSubAppName, string pszSubIdList);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, ref RECT lParam);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GetClientRect(IntPtr hWnd, out RECT rect);

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left, Top, Right, Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NMHDR
        {
            public IntPtr hwndFrom;
            public IntPtr idFrom;
            public int code;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NMLVCUSTOMDRAW
        {
            public NMHDR hdr;
            public int dwDrawStage;
            public IntPtr hdc;
            public RECT rc;
            public IntPtr dwItemSpec;
            public int uItemState;
            public IntPtr lItemlParam;
            public int clrText;
            public int clrTextBk;
            public int iSubItem;
            public int dwItemType;
            public int clrFace;
            public int iIconEffect;
            public int iIconPhase;
            public int iPartId;
            public int iStateId;
            public RECT rcText;
            public int uAlign;
        }
    }
}
