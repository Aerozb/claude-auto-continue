using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

namespace AutoContinueApp
{
    internal enum UiGlyph
    {
        None, Play, Pause, Dashboard, Settings, Info, Refresh, Folder,
        Check, Clock, Shield, Terminal, Tray, Pin, Link, Plus, Minus
    }

    internal static class UiPalette
    {
        internal static readonly Color Ink = Color.FromArgb(0x1D, 0x2D, 0x4D);
        internal static readonly Color Muted = Color.FromArgb(0x70, 0x7D, 0x94);
        internal static readonly Color Accent = Color.FromArgb(0x2F, 0x6F, 0xE4);
        internal static readonly Color Green = Accent;
        internal static readonly Color Edge = Color.FromArgb(0xDF, 0xE7, 0xF4);
        internal static readonly Color Canvas = Color.FromArgb(0xF5, 0xF8, 0xFE);
        internal static readonly Color Sidebar = Color.White;
        internal static readonly Color Field = Color.FromArgb(0xF3, 0xF7, 0xFE);
        internal static readonly Color AccentSoft = Color.FromArgb(0xE8, 0xF0, 0xFF);
        internal static readonly Color AccentHover = Color.FromArgb(0x25, 0x60, 0xCC);
        internal static readonly Color AccentPressed = Color.FromArgb(0x1D, 0x4E, 0xAB);
        internal static readonly Color SoftHover = Color.FromArgb(0xEC, 0xF3, 0xFF);
        internal static readonly Color SoftPressed = Color.FromArgb(0xDA, 0xE7, 0xFC);
    }

    // Sizes below are logical 96-DPI units. Control.Bounds, Padding and Font are
    // already scaled by WinForms; only our additional drawing metrics are scaled.
    internal static class UiDrawing
    {
        internal static float Scale(Control control, float value)
        {
            return value * Math.Max(96, control.DeviceDpi) / 96F;
        }

        internal static int Pixels(Control control, float value)
        {
            return (int)Math.Round(Scale(control, value), MidpointRounding.AwayFromZero);
        }

        internal static Color Mix(Color first, Color second, float amount)
        {
            amount = Math.Max(0F, Math.Min(1F, amount));
            return Color.FromArgb(
                first.A + (int)Math.Round((second.A - first.A) * amount),
                first.R + (int)Math.Round((second.R - first.R) * amount),
                first.G + (int)Math.Round((second.G - first.G) * amount),
                first.B + (int)Math.Round((second.B - first.B) * amount));
        }

        internal static bool IsDark(Color color)
        {
            return color.R * 0.299F + color.G * 0.587F + color.B * 0.114F < 140F;
        }

        internal static GraphicsPath RoundedRectangle(RectangleF bounds, float radius)
        {
            GraphicsPath path = new GraphicsPath();
            if (bounds.Width <= 0F || bounds.Height <= 0F) return path;
            radius = Math.Max(0F, Math.Min(radius, Math.Min(bounds.Width, bounds.Height) / 2F));
            if (radius < 0.5F)
            {
                path.AddRectangle(bounds);
                return path;
            }
            float diameter = radius * 2F;
            path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180F, 90F);
            path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270F, 90F);
            path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0F, 90F);
            path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90F, 90F);
            path.CloseFigure();
            return path;
        }

        internal static void PaintParent(Control owner, PaintEventArgs e)
        {
            GraphicsState state = e.Graphics.Save();
            try
            {
                e.Graphics.SetClip(owner.ClientRectangle, CombineMode.Intersect);
                using (SolidBrush brush = new SolidBrush(SystemColors.Control))
                    e.Graphics.FillRectangle(brush, owner.ClientRectangle);
                if (owner.Parent != null)
                    PaintAncestor(e.Graphics, owner.Parent, -owner.Left, -owner.Top);
            }
            finally { e.Graphics.Restore(state); }
        }

        private static void PaintAncestor(Graphics graphics, Control ancestor, int left, int top)
        {
            // A rectangular opaque surface completely covers its ancestors. Stop
            // there instead of replaying every canvas for each nested child paint.
            if (ancestor.Parent != null && (ancestor.BackColor.A < 255 || ancestor is ModernPanel))
                PaintAncestor(graphics, ancestor.Parent, left - ancestor.Left, top - ancestor.Top);
            Rectangle bounds = new Rectangle(left, top, ancestor.ClientSize.Width, ancestor.ClientSize.Height);
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            ModernPanel panel = ancestor as ModernPanel;
            if (panel != null)
            {
                PaintPanelBackground(panel, graphics, bounds);
                PaintPanelBorder(panel, graphics, bounds);
                return;
            }
            if (ancestor.BackColor.A > 0)
                using (SolidBrush brush = new SolidBrush(ancestor.BackColor)) graphics.FillRectangle(brush, bounds);
            if (ancestor.BackgroundImage != null) PaintBackgroundImage(graphics, ancestor, bounds);
            // Backgrounds are composed in one coordinate space using GDI+ only.
            // InvokePaint on a translated child Graphics mixes native GDI parent
            // painting into this surface: transparent corners can stay alpha=0,
            // and parent text can appear in unrelated children. Never replay the
            // parent's foreground or rely on native transparent ButtonBase paints.
        }

        private static void PaintBackgroundImage(Graphics graphics, Control control, Rectangle bounds)
        {
            Image image = control.BackgroundImage;
            if (control.BackgroundImageLayout == ImageLayout.Tile)
            {
                using (TextureBrush brush = new TextureBrush(image, WrapMode.Tile))
                {
                    brush.TranslateTransform(bounds.Left, bounds.Top);
                    graphics.FillRectangle(brush, bounds);
                }
                return;
            }
            Rectangle destination = new Rectangle(bounds.Location, image.Size);
            if (control.BackgroundImageLayout == ImageLayout.Stretch) destination = bounds;
            else if (control.BackgroundImageLayout == ImageLayout.Center)
                destination.Offset((bounds.Width - image.Width) / 2, (bounds.Height - image.Height) / 2);
            else if (control.BackgroundImageLayout == ImageLayout.Zoom)
            {
                float ratio = Math.Min(bounds.Width / (float)image.Width, bounds.Height / (float)image.Height);
                destination.Size = new Size(Math.Max(1, (int)Math.Round(image.Width * ratio)), Math.Max(1, (int)Math.Round(image.Height * ratio)));
                destination.Location = new Point(bounds.Left + (bounds.Width - destination.Width) / 2,
                    bounds.Top + (bounds.Height - destination.Height) / 2);
            }
            GraphicsState state = graphics.Save();
            try
            {
                graphics.SetClip(bounds, CombineMode.Intersect);
                graphics.DrawImage(image, destination);
            }
            finally { graphics.Restore(state); }
        }

        internal static void PaintPlainBackground(Control owner, PaintEventArgs e)
        {
            PaintParent(owner, e);
            Color fill = SystemInformation.HighContrast ? SystemColors.Window : owner.BackColor;
            if (fill.A > 0)
                using (SolidBrush brush = new SolidBrush(fill)) e.Graphics.FillRectangle(brush, owner.ClientRectangle);
        }

        internal static void PaintPanelBackground(ModernPanel panel, Graphics graphics, Rectangle bounds)
        {
            if (bounds.Width < 1 || bounds.Height < 1) return;
            GraphicsState state = graphics.Save();
            try
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                float inset = panel.DrawBorder ? Scale(panel, 0.5F) : 0F;
                RectangleF surface = new RectangleF(bounds.Left + inset, bounds.Top + inset,
                    bounds.Width - inset * 2F, bounds.Height - inset * 2F);
                using (GraphicsPath path = RoundedRectangle(surface, Scale(panel, panel.CornerRadius)))
                {
                    if (path.PointCount == 0) return;
                    Color fill = SystemInformation.HighContrast ? SystemColors.Window : panel.BackColor;
                    if (!SystemInformation.HighContrast && !panel.GradientEndColor.IsEmpty && fill.A > 0)
                    {
                        using (LinearGradientBrush brush = new LinearGradientBrush(bounds,
                            fill, panel.GradientEndColor, LinearGradientMode.Horizontal)) graphics.FillPath(brush, path);
                    }
                    else
                        using (SolidBrush brush = new SolidBrush(fill)) graphics.FillPath(brush, path);
                }
            }
            finally { graphics.Restore(state); }
        }

        internal static void PaintPanelBorder(ModernPanel panel, Graphics graphics, Rectangle bounds)
        {
            if (!panel.DrawBorder || bounds.Width < 2 || bounds.Height < 2) return;
            GraphicsState state = graphics.Save();
            try
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                float width = Scale(panel, 1F);
                RectangleF surface = new RectangleF(bounds.Left + width / 2F, bounds.Top + width / 2F,
                    bounds.Width - width, bounds.Height - width);
                using (GraphicsPath path = RoundedRectangle(surface, Scale(panel, panel.CornerRadius)))
                using (Pen pen = new Pen(SystemInformation.HighContrast ? SystemColors.WindowText : panel.BorderColor, width))
                    if (path.PointCount > 0) graphics.DrawPath(pen, path);
            }
            finally { graphics.Restore(state); }
        }
    }

    internal class ModernPanel : Panel
    {
        private int cornerRadius = 14;
        private Color borderColor = UiPalette.Edge;
        private bool drawBorder = true;
        private Color gradientEndColor = Color.Empty;

        public ModernPanel()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.White;
            TabStop = false;
        }

        [DefaultValue(14)]
        public int CornerRadius
        {
            get { return cornerRadius; }
            set { int next = Math.Max(0, value); if (cornerRadius != next) { cornerRadius = next; Invalidate(); } }
        }

        public Color BorderColor
        {
            get { return borderColor; }
            set { if (borderColor != value) { borderColor = value; Invalidate(); } }
        }

        [DefaultValue(true)]
        public bool DrawBorder
        {
            get { return drawBorder; }
            set { if (drawBorder != value) { drawBorder = value; Invalidate(); } }
        }

        public Color GradientEndColor
        {
            get { return gradientEndColor; }
            set { if (gradientEndColor != value) { gradientEndColor = value; Invalidate(); } }
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            UiDrawing.PaintParent(this, e);
            UiDrawing.PaintPanelBackground(this, e.Graphics, ClientRectangle);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            UiDrawing.PaintPanelBorder(this, e.Graphics, ClientRectangle);
            base.OnPaint(e);
        }

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            Invalidate();
        }
    }

    internal class BufferedPanel : Panel
    {
        public BufferedPanel()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }
    }

    internal class BufferedTableLayoutPanel : TableLayoutPanel
    {
        public BufferedTableLayoutPanel()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw, true);
        }
    }

    internal sealed class BufferedScrollPanel : BufferedPanel
    {
        public BufferedScrollPanel() { AutoScroll = true; }
        protected override void OnScroll(ScrollEventArgs e)
        {
            base.OnScroll(e);
            // WinForms scrolls existing pixels before moving native child windows.
            // Repaint the complete descendant tree once via the normal message
            // queue; synchronous Refresh/Update in every wheel event adds stalls.
            Invalidate(true);
        }
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            Invalidate(true);
        }
        internal static bool ForwardWheel(Control origin, MouseEventArgs e)
        {
            for (Control parent = origin.Parent; parent != null; parent = parent.Parent)
            {
                BufferedScrollPanel scroll = parent as BufferedScrollPanel;
                if (scroll == null) continue;
                scroll.OnMouseWheel(e);
                HandledMouseEventArgs handled = e as HandledMouseEventArgs;
                if (handled != null) handled.Handled = true;
                return true;
            }
            return false;
        }
    }

    internal sealed class ModernFieldFrame : ModernPanel
    {
        private readonly Control editor;
        private bool arranging;
        public ModernFieldFrame(Control input)
        {
            if (input == null) throw new ArgumentNullException("input");
            editor = input;
            CornerRadius = 8;
            BackColor = UiPalette.Field;
            BorderColor = UiPalette.Edge;
            Padding = new Padding(10, 5, 10, 5);
            input.Margin = Padding.Empty;
            input.BackColor = BackColor;
            input.ForeColor = UiPalette.Ink;
            input.Enter += delegate { BorderColor = UiPalette.Accent; };
            input.Leave += delegate { BorderColor = UiPalette.Edge; };
            input.FontChanged += delegate { PerformLayout(); };
            Controls.Add(input);
        }
        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (editor == null || arranging) return;
            arranging = true;
            try
            {
                TextBox singleLine = editor as TextBox;
                if (singleLine != null && !singleLine.Multiline)
                {
                    editor.Dock = DockStyle.None;
                    editor.Anchor = AnchorStyles.Left | AnchorStyles.Right;
                    int height = singleLine.PreferredHeight;
                    editor.Bounds = new Rectangle(Padding.Left, Math.Max(0, (ClientSize.Height - height) / 2),
                        Math.Max(0, ClientSize.Width - Padding.Horizontal), height);
                }
                else editor.Dock = DockStyle.Fill;
            }
            finally { arranging = false; }
        }
    }

    internal class ModernButton : Button
    {
        private UiGlyph glyph;
        private bool navigationStyle, selected, hovered, mousePressed, keyboardPressed;
        private int cornerRadius = 9;
        private int contentInset = 12;

        public ModernButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                ControlStyles.SupportsTransparentBackColor, true);
            FlatStyle = FlatStyle.Flat;
            UseVisualStyleBackColor = false;
            FlatAppearance.BorderSize = 1;
            FlatAppearance.BorderColor = UiPalette.Edge;
            BackColor = Color.White;
            ForeColor = UiPalette.Ink;
            Cursor = Cursors.Hand;
            Size = new Size(120, 40);
        }

        [DefaultValue(UiGlyph.None)]
        public UiGlyph Glyph
        {
            get { return glyph; }
            set
            {
                if (glyph == value) return;
                glyph = value;
                Invalidate();
                if (AutoSize && Parent != null) Parent.PerformLayout(this, "Glyph");
            }
        }

        [DefaultValue(false)]
        public bool NavigationStyle
        {
            get { return navigationStyle; }
            set { if (navigationStyle != value) { navigationStyle = value; Invalidate(); } }
        }

        [DefaultValue(false)]
        public bool Selected
        {
            get { return selected; }
            set { if (selected != value) { selected = value; Invalidate(); } }
        }

        [DefaultValue(9)]
        public int CornerRadius
        {
            get { return cornerRadius; }
            set { int next = Math.Max(0, value); if (cornerRadius != next) { cornerRadius = next; Invalidate(); } }
        }

        [DefaultValue(12)]
        public int ContentInset
        {
            get { return contentInset; }
            set { int next = Math.Max(0, value); if (next != contentInset) { contentInset = next; Invalidate(); } }
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            UiDrawing.PaintParent(this, e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            // Flat ButtonBase sets ControlStyles.Opaque and may skip the separate
            // background stage entirely. Our owner paint must fill its whole
            // surface before drawing the rounded button, including its corners.
            UiDrawing.PaintParent(this, e);
            if (ClientSize.Width < 2 || ClientSize.Height < 2) return;
            bool pressed = Enabled && ((mousePressed && hovered) || keyboardPressed);
            Color fill = BackColor;
            Color foreground = ForeColor;
            if (selected)
                fill = FlatAppearance.CheckedBackColor.IsEmpty ?
                    UiDrawing.Mix(fill, UiPalette.Accent, UiDrawing.IsDark(fill) ? 0.30F : 0.12F) :
                    FlatAppearance.CheckedBackColor;
            if (Enabled && hovered)
                fill = FlatAppearance.MouseOverBackColor.IsEmpty ?
                    UiDrawing.Mix(fill, UiDrawing.IsDark(fill) ? Color.White : Color.Black, 0.06F) :
                    FlatAppearance.MouseOverBackColor;
            if (pressed)
                fill = FlatAppearance.MouseDownBackColor.IsEmpty ?
                    UiDrawing.Mix(fill, UiDrawing.IsDark(fill) ? Color.White : Color.Black, 0.12F) :
                    FlatAppearance.MouseDownBackColor;
            if (!Enabled)
            {
                fill = UiDrawing.Mix(fill, UiDrawing.IsDark(fill) ? Color.Black : Color.White, 0.15F);
                foreground = UiDrawing.Mix(foreground, fill, 0.48F);
            }
            if (SystemInformation.HighContrast)
            {
                bool highlight = Enabled && (selected || hovered || pressed);
                fill = highlight ? SystemColors.Highlight : SystemColors.Control;
                foreground = !Enabled ? SystemColors.GrayText : highlight ? SystemColors.HighlightText : SystemColors.ControlText;
            }

            GraphicsState state = e.Graphics.Save();
            try
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                float lineWidth = UiDrawing.Scale(this, Math.Max(1, FlatAppearance.BorderSize));
                float inset = lineWidth / 2F;
                RectangleF bounds = new RectangleF(inset, inset,
                    ClientSize.Width - lineWidth, ClientSize.Height - lineWidth);
                using (GraphicsPath path = UiDrawing.RoundedRectangle(bounds, UiDrawing.Scale(this, cornerRadius)))
                {
                    if (path.PointCount == 0) return;
                    using (SolidBrush brush = new SolidBrush(fill)) e.Graphics.FillPath(brush, path);
                    if (SystemInformation.HighContrast || (!navigationStyle && FlatAppearance.BorderSize > 0))
                    {
                        Color border = SystemInformation.HighContrast ? foreground : FlatAppearance.BorderColor;
                        if (border.IsEmpty) border = UiPalette.Edge;
                        using (Pen pen = new Pen(border, lineWidth)) e.Graphics.DrawPath(pen, path);
                    }
                }

                if (navigationStyle && selected && Enabled)
                {
                    float markerHeight = Math.Min(UiDrawing.Scale(this, 20F), Math.Max(0F, ClientSize.Height - UiDrawing.Scale(this, 12F)));
                    float markerWidth = UiDrawing.Scale(this, 3F);
                    float markerX = RightToLeft == RightToLeft.Yes ? ClientSize.Width - UiDrawing.Scale(this, 5F) : UiDrawing.Scale(this, 2F);
                    using (GraphicsPath marker = UiDrawing.RoundedRectangle(
                        new RectangleF(markerX, (ClientSize.Height - markerHeight) / 2F, markerWidth, markerHeight), markerWidth / 2F))
                    using (SolidBrush brush = new SolidBrush(SystemInformation.HighContrast ? foreground : UiPalette.Accent))
                        if (marker.PointCount > 0) e.Graphics.FillPath(brush, marker);
                }

            }
            finally { e.Graphics.Restore(state); }
            // Finish GDI+ state scopes before TextRenderer obtains its native DC.
            // On Framework 4.8, an active translated Graphics.Save scope can make
            // the native text bridge apply the translation/clip a second time.
            DrawContent(e.Graphics, foreground, pressed);
            if (Focused && ShowFocusCues)
            {
                Rectangle focus = ClientRectangle;
                focus.Inflate(-UiDrawing.Pixels(this, 5F), -UiDrawing.Pixels(this, 5F));
                if (focus.Width > 0 && focus.Height > 0)
                    ControlPaint.DrawFocusRectangle(e.Graphics, focus, foreground, fill);
            }
            // Button's native paint is intentionally replaced; its message handling,
            // accessibility object, mnemonics and Click semantics remain unchanged.
        }

        private void DrawContent(Graphics graphics, Color color, bool pressed)
        {
            int horizontalInset = UiDrawing.Pixels(this, navigationStyle ? 17F : contentInset);
            Rectangle content = new Rectangle(Padding.Left + horizontalInset,
                Padding.Top + UiDrawing.Pixels(this, 2F),
                ClientSize.Width - Padding.Horizontal - horizontalInset * 2,
                ClientSize.Height - Padding.Vertical - UiDrawing.Pixels(this, 4F));
            if (content.Width < 1 || content.Height < 1) return;
            bool hasGlyph = glyph != UiGlyph.None;
            bool hasText = !String.IsNullOrEmpty(Text);
            int iconSize = Math.Min(UiDrawing.Pixels(this, navigationStyle ? 19F : 18F), Math.Min(content.Width, content.Height));
            int gap = hasGlyph && hasText ? UiDrawing.Pixels(this, navigationStyle ? 11F : 8F) : 0;
            int iconWidth = hasGlyph ? iconSize + gap : 0;
            int availableTextWidth = Math.Max(0, content.Width - iconWidth);

            TextFormatFlags flags = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
                TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.PreserveGraphicsClipping |
                TextFormatFlags.PreserveGraphicsTranslateTransform;
            if (!UseMnemonic) flags |= TextFormatFlags.NoPrefix;
            else if (!ShowKeyboardCues) flags |= TextFormatFlags.HidePrefix;
            bool rtl = RightToLeft == RightToLeft.Yes;
            if (rtl) flags |= TextFormatFlags.RightToLeft;
            TextFormatFlags measureFlags = flags & ~(TextFormatFlags.EndEllipsis |
                TextFormatFlags.PreserveGraphicsClipping | TextFormatFlags.PreserveGraphicsTranslateTransform);
            int measuredWidth = hasText ? TextRenderer.MeasureText(graphics, Text, Font,
                new Size(Int32.MaxValue, content.Height), measureFlags).Width : 0;
            int textWidth = Math.Min(availableTextWidth, measuredWidth);
            int groupWidth = iconWidth + textWidth;
            int left = content.Left;
            if (navigationStyle)
            {
                if (rtl) left = content.Right - groupWidth;
            }
            else
            {
                bool alignLeft = TextAlign == ContentAlignment.TopLeft || TextAlign == ContentAlignment.MiddleLeft || TextAlign == ContentAlignment.BottomLeft;
                bool alignRight = TextAlign == ContentAlignment.TopRight || TextAlign == ContentAlignment.MiddleRight || TextAlign == ContentAlignment.BottomRight;
                if (rtl) { bool oldLeft = alignLeft; alignLeft = alignRight; alignRight = oldLeft; }
                if (alignRight) left = content.Right - groupWidth;
                else if (!alignLeft) left = content.Left + (content.Width - groupWidth) / 2;
            }
            int offset = pressed ? UiDrawing.Pixels(this, 1F) : 0;
            int iconLeft = rtl ? left + textWidth + gap : left;
            if (hasGlyph && iconSize > 0)
                UiIcons.Draw(graphics, glyph, new Rectangle(iconLeft + offset,
                    content.Top + (content.Height - iconSize) / 2 + offset, iconSize, iconSize), color);
            if (hasText && textWidth > 0)
            {
                Rectangle textBounds = new Rectangle(left + (rtl ? 0 : iconWidth) + offset,
                    content.Top + offset, textWidth, content.Height);
                TextRenderer.DrawText(graphics, Text, Font, textBounds, color, flags);
            }
        }

        public override Size GetPreferredSize(Size proposedSize)
        {
            Size size = base.GetPreferredSize(proposedSize);
            if (glyph != UiGlyph.None) size.Width += UiDrawing.Pixels(this, navigationStyle ? 30F : 26F);
            size.Height = Math.Max(size.Height, UiDrawing.Pixels(this, 36F));
            return size;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            hovered = true;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            hovered = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool next = ClientRectangle.Contains(e.Location);
            if (hovered != next) { hovered = next; Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (Enabled && e.Button == MouseButtons.Left)
            {
                mousePressed = true;
                hovered = ClientRectangle.Contains(e.Location);
                Invalidate();
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) { mousePressed = false; Invalidate(); }
            base.OnMouseUp(e);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (!Capture) { mousePressed = false; Invalidate(); }
            base.OnMouseCaptureChanged(e);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (Enabled && (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) && e.Modifiers == Keys.None)
            {
                keyboardPressed = true;
                Invalidate();
            }
            base.OnKeyDown(e);
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { keyboardPressed = false; Invalidate(); }
            base.OnKeyUp(e);
        }

        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            Invalidate();
        }

        protected override void OnLostFocus(EventArgs e)
        {
            keyboardPressed = false;
            mousePressed = false;
            Invalidate();
            base.OnLostFocus(e);
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            if (!Enabled) { hovered = false; mousePressed = false; keyboardPressed = false; }
            base.OnEnabledChanged(e);
            Invalidate();
        }

        protected override void OnChangeUICues(UICuesEventArgs e)
        {
            base.OnChangeUICues(e);
            Invalidate();
        }

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            Invalidate();
        }
    }

    internal sealed class ModernSwitch : CheckBox
    {
        private bool hovered;

        public ModernSwitch()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                ControlStyles.SupportsTransparentBackColor, true);
            AutoSize = false;
            FlatStyle = FlatStyle.Flat;
            BackColor = Color.Transparent;
            ForeColor = UiPalette.Ink;
            TextAlign = ContentAlignment.MiddleLeft;
            Cursor = Cursors.Hand;
            Size = new Size(320, 34);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            UiDrawing.PaintPlainBackground(this, e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            // CheckBox's flat style is also opaque; a transparent BackColor alone
            // does not request a background paint on this owner-drawn control.
            UiDrawing.PaintPlainBackground(this, e);
            if (ClientSize.Width < 2 || ClientSize.Height < 2) return;
            int trackWidth = UiDrawing.Pixels(this, 32F);
            int trackHeight = UiDrawing.Pixels(this, 18F);
            int inset = UiDrawing.Pixels(this, 3F);
            int gap = UiDrawing.Pixels(this, 11F);
            int contentHeight = ClientSize.Height - Padding.Vertical;
            if (contentHeight < trackHeight || ClientSize.Width - Padding.Horizontal < trackWidth + inset * 2) return;
            bool rtl = RightToLeft == RightToLeft.Yes;
            int trackX = rtl ? ClientSize.Width - Padding.Right - inset - trackWidth : Padding.Left + inset;
            RectangleF track = new RectangleF(trackX, Padding.Top + (contentHeight - trackHeight) / 2F, trackWidth, trackHeight);
            bool active = CheckState != CheckState.Unchecked;
            Color fill = active ? UiPalette.Accent : Color.FromArgb(195, 208, 229);
            Color thumb = Color.White;
            Color foreground = ForeColor;
            if (Enabled && hovered) fill = UiDrawing.Mix(fill, active ? Color.Black : UiPalette.Accent, active ? 0.07F : 0.14F);
            if (!Enabled)
            {
                fill = active ? Color.FromArgb(167, 193, 239) : Color.FromArgb(224, 232, 247);
                foreground = UiDrawing.Mix(ForeColor, UiPalette.Canvas, 0.48F);
            }
            if (SystemInformation.HighContrast)
            {
                fill = active ? SystemColors.Highlight : SystemColors.Window;
                thumb = !Enabled ? SystemColors.GrayText : active ? SystemColors.HighlightText : SystemColors.WindowText;
                foreground = Enabled ? SystemColors.WindowText : SystemColors.GrayText;
            }

            GraphicsState state = e.Graphics.Save();
            try
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (GraphicsPath path = UiDrawing.RoundedRectangle(track, track.Height / 2F))
                {
                    using (SolidBrush brush = new SolidBrush(fill)) e.Graphics.FillPath(brush, path);
                    if (SystemInformation.HighContrast)
                        using (Pen pen = new Pen(Enabled ? SystemColors.WindowText : SystemColors.GrayText, UiDrawing.Scale(this, 1F)))
                            e.Graphics.DrawPath(pen, path);
                }
                float thumbInset = UiDrawing.Scale(this, 2F);
                float diameter = track.Height - thumbInset * 2F;
                bool thumbOnRight = active != rtl;
                float thumbX = CheckState == CheckState.Indeterminate ? track.Left + (track.Width - diameter) / 2F :
                    thumbOnRight ? track.Right - thumbInset - diameter : track.Left + thumbInset;
                RectangleF knob = new RectangleF(thumbX, track.Top + thumbInset, diameter, diameter);
                if (!SystemInformation.HighContrast)
                    using (SolidBrush shadow = new SolidBrush(Color.FromArgb(22, 13, 32, 61)))
                        e.Graphics.FillEllipse(shadow, knob.X, knob.Y + UiDrawing.Scale(this, 0.6F), knob.Width, knob.Height);
                using (SolidBrush brush = new SolidBrush(thumb)) e.Graphics.FillEllipse(brush, knob);
                if (CheckState == CheckState.Indeterminate)
                {
                    using (Pen pen = new Pen(fill, UiDrawing.Scale(this, 1.5F)))
                        e.Graphics.DrawLine(pen, knob.Left + diameter * 0.29F, knob.Top + diameter / 2F,
                            knob.Right - diameter * 0.29F, knob.Top + diameter / 2F);
                }

            }
            finally { e.Graphics.Restore(state); }
            int textLeft = rtl ? Padding.Left + inset : trackX + trackWidth + gap;
            int textRight = rtl ? trackX - gap : ClientSize.Width - Padding.Right - inset;
            if (textRight > textLeft)
            {
                TextFormatFlags flags = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.PreserveGraphicsClipping |
                    TextFormatFlags.PreserveGraphicsTranslateTransform;
                if (!UseMnemonic) flags |= TextFormatFlags.NoPrefix;
                else if (!ShowKeyboardCues) flags |= TextFormatFlags.HidePrefix;
                if (rtl) flags |= TextFormatFlags.RightToLeft | TextFormatFlags.Right;
                TextRenderer.DrawText(e.Graphics, Text, Font,
                    new Rectangle(textLeft, Padding.Top, textRight - textLeft, contentHeight), foreground, flags);
            }
            if (Focused && ShowFocusCues)
            {
                Rectangle focus = ClientRectangle;
                focus.Inflate(-UiDrawing.Pixels(this, 1F), -UiDrawing.Pixels(this, 2F));
                if (focus.Width > 0 && focus.Height > 0)
                    ControlPaint.DrawFocusRectangle(e.Graphics, focus, foreground, SystemInformation.HighContrast ? SystemColors.Window : UiPalette.Canvas);
            }
            // CheckBox retains the native toggle, keyboard and accessibility logic.
        }

        public override Size GetPreferredSize(Size proposedSize)
        {
            Size text = TextRenderer.MeasureText(Text ?? String.Empty, Font);
            return new Size(text.Width + Padding.Horizontal + UiDrawing.Pixels(this, 49F),
                Math.Max(UiDrawing.Pixels(this, 34F), text.Height + Padding.Vertical + UiDrawing.Pixels(this, 8F)));
        }

        protected override void OnCheckedChanged(EventArgs e)
        {
            base.OnCheckedChanged(e);
            Invalidate();
        }

        protected override void OnCheckStateChanged(EventArgs e)
        {
            base.OnCheckStateChanged(e);
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            hovered = true;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            hovered = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            Invalidate();
        }

        protected override void OnLostFocus(EventArgs e)
        {
            base.OnLostFocus(e);
            Invalidate();
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            if (!Enabled) hovered = false;
            base.OnEnabledChanged(e);
            Invalidate();
        }

        protected override void OnChangeUICues(UICuesEventArgs e)
        {
            base.OnChangeUICues(e);
            Invalidate();
        }

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            Invalidate();
        }
    }

    // Use the native editor for parsing, keyboard arrows and accessibility, but
    // replace the cramped vertical spinner with two independent, generous buttons.
    internal sealed class ModernStepper : ModernPanel
    {
        private readonly SpinEditor editor;
        private readonly SpinEditorViewport editorViewport;
        private readonly ModernButton decrease, increase;
        public event EventHandler ValueChanged;

        public ModernStepper()
        {
            Height = 36;
            CornerRadius = 9;
            BackColor = UiPalette.Field;
            Padding = new Padding(3);
            TableLayoutPanel grid = new BufferedTableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1,
                Margin = Padding.Empty, Padding = Padding.Empty, BackColor = Color.Transparent };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 28));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 28));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            decrease = StepButton("−", "减少数值");
            increase = StepButton("+", "增加数值");
            editor = new SpinEditor { AccessibleRole = AccessibleRole.SpinButton, BorderStyle = BorderStyle.None, TextAlign = HorizontalAlignment.Center,
                ThousandsSeparator = true, BackColor = BackColor, ForeColor = UiPalette.Ink,
                Margin = Padding.Empty, TabIndex = 0 };
            editorViewport = new SpinEditorViewport(editor) { Dock = DockStyle.Fill, Margin = Padding.Empty, BackColor = BackColor };
            decrease.TabIndex = 1;
            increase.TabIndex = 2;
            decrease.Click += delegate { Value = Math.Max(Minimum, Value - editor.Increment); };
            increase.Click += delegate { Value = Math.Min(Maximum, Value + editor.Increment); };
            editor.ValueChanged += delegate { UpdateButtons(); if (ValueChanged != null) ValueChanged(this, EventArgs.Empty); };
            editor.Enter += delegate { BorderColor = UiPalette.Accent; };
            editor.Leave += delegate { BorderColor = UiPalette.Edge; };
            grid.Controls.Add(decrease, 0, 0);
            grid.Controls.Add(editorViewport, 1, 0);
            grid.Controls.Add(increase, 2, 0);
            Controls.Add(grid);
            UpdateButtons();
        }

        private static ModernButton StepButton(string text, string name)
        {
            ModernButton button = new ModernButton { Text = String.Empty, Glyph = text == "+" ? UiGlyph.Plus : UiGlyph.Minus, AccessibleName = name, Dock = DockStyle.Fill,
                Margin = Padding.Empty, BackColor = UiPalette.Field, ForeColor = UiPalette.Accent,
                Font = new Font("Segoe UI", 14F), CornerRadius = 6, Cursor = Cursors.Hand,
                ContentInset = 0, Padding = Padding.Empty, TextAlign = ContentAlignment.MiddleCenter };
            button.FlatAppearance.BorderSize = 0;
            button.FlatAppearance.MouseOverBackColor = UiPalette.SoftHover;
            return button;
        }

        public decimal Minimum { get { return editor.Minimum; } set { editor.Minimum = value; UpdateButtons(); } }
        public decimal Maximum { get { return editor.Maximum; } set { editor.Maximum = value; UpdateButtons(); } }
        public decimal Value { get { return editor.Value; } set { editor.Value = value; } }
        internal NumericUpDown Editor { get { return editor; } }
        internal Control EditorViewport { get { return editorViewport; } }
        internal Button DecreaseButton { get { return decrease; } }
        internal Button IncreaseButton { get { return increase; } }
        private void UpdateButtons() { decrease.Enabled = Value > Minimum; increase.Enabled = Value < Maximum; }
        protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); if (editor != null) editor.Font = Font; }
        protected override void OnCreateControl()
        {
            base.OnCreateControl();
            editor.AccessibleName = AccessibleName;
            decrease.AccessibleName = AccessibleName + "，减少";
            increase.AccessibleName = AccessibleName + "，增加";
        }

        private sealed class SpinEditorViewport : Panel
        {
            private readonly SpinEditor editor;
            private bool arranging;
            public SpinEditorViewport(SpinEditor editor)
            {
                this.editor = editor;
                Controls.Add(editor);
                editor.SizeChanged += delegate { ArrangeEditor(); };
                editor.FontChanged += delegate { ArrangeEditor(); };
                editor.RightToLeftChanged += delegate { ArrangeEditor(); };
                foreach (Control child in editor.Controls)
                    if (child is TextBox)
                    {
                        child.SizeChanged += delegate { ArrangeEditor(); };
                        child.LocationChanged += delegate { ArrangeEditor(); };
                    }
            }
            protected override void OnLayout(LayoutEventArgs e)
            {
                base.OnLayout(e);
                ArrangeEditor();
            }
            private void ArrangeEditor()
            {
                if (arranging || editor == null) return;
                arranging = true;
                try
                {
                    TextBox input = editor.Input;
                    if (input == null) return;
                    // Keep UpDownBase's native layout intact, but place its
                    // reserved spinner area outside this clipping HWND. Native
                    // resize can restore the gutter even after Layout handlers;
                    // clipping avoids painting it at all instead of repaint races.
                    for (int attempt = 0; attempt < 3; attempt++)
                    {
                        int gutter = Math.Max(0, editor.ClientSize.Width - input.Width);
                        int width = Math.Max(1, ClientSize.Width + gutter);
                        Rectangle desired = new Rectangle(-input.Left, (ClientSize.Height - editor.Height) / 2, width, editor.Height);
                        if (editor.Bounds == desired) break;
                        editor.Bounds = desired;
                    }
                }
                finally { arranging = false; }
            }
        }

        private sealed class SpinEditor : NumericUpDown
        {
            internal TextBox Input
            {
                get { foreach (Control child in Controls) if (child is TextBox) return (TextBox)child; return null; }
            }
            protected override void OnMouseWheel(MouseEventArgs e)
            {
                if (!ContainsFocus && BufferedScrollPanel.ForwardWheel(this, e)) return;
                base.OnMouseWheel(e);
            }
            protected override void OnLayout(LayoutEventArgs e)
            {
                base.OnLayout(e);
                HideNativeButtons();
            }
            protected override void OnHandleCreated(EventArgs e)
            {
                base.OnHandleCreated(e);
                HideNativeButtons();
            }
            private void HideNativeButtons()
            {
                foreach (Control child in Controls)
                    if (!(child is TextBox)) { child.Visible = false; child.TabStop = false; }
            }
        }
    }

    internal sealed class ModernContextMenu : ContextMenuStrip
    {
        private bool arranging;
        public ModernContextMenu()
        {
            Font = new Font("Microsoft YaHei UI", 9F);
            BackColor = Color.White;
            ForeColor = UiPalette.Ink;
            Padding = new Padding(7);
            ShowImageMargin = false;
            ShowCheckMargin = false;
            AutoSize = false;
            LayoutStyle = ToolStripLayoutStyle.VerticalStackWithOverflow;
            Renderer = new ModernMenuRenderer();
        }

        internal ToolStripMenuItem AddAction(string text, UiGlyph glyph, string shortcut, EventHandler handler)
        {
            ToolStripMenuItem item = new ToolStripMenuItem(text, null, handler) { Tag = glyph,
                AutoSize = false, Width = 272, Height = 39, Margin = Padding.Empty,
                ShortcutKeyDisplayString = shortcut ?? String.Empty };
            Items.Add(item);
            return item;
        }

        private float MenuScale
        {
            get { return Math.Max(Math.Max(96, DeviceDpi) / 96F, Font == null ? 1F : Font.SizeInPoints / 9F); }
        }

        protected override void OnOpening(CancelEventArgs e)
        {
            ArrangeMenu();
            base.OnOpening(e);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            if (arranging) return;
            // Pre-size before the native layout calculates scroll necessity;
            // post-size after it applies its preferred popup bounds. Otherwise
            // its cached overflow flags survive an outer-size correction.
            ArrangeMenu();
            base.OnLayout(e);
            ArrangeMenu();
        }

        private void ArrangeMenu()
        {
            if (arranging) return;
            arranging = true;
            try
            {
                float scale = MenuScale;
                int inset = (int)Math.Ceiling(7 * scale);
                int width = (int)Math.Ceiling(272 * scale);
                int rowHeight = (int)Math.Ceiling(39 * scale);
                int separatorHeight = (int)Math.Ceiling(8 * scale);
                // ToolStripDropDownMenu's default table layout measures its own
                // caption columns and ignores fixed item Width when sizing the
                // popup. A vertical stack with explicit outer size keeps painted
                // shortcut columns within the real native window.
                foreach (ToolStripItem item in Items)
                {
                    ToolStripMenuItem action = item as ToolStripMenuItem;
                    if (action == null) continue;
                    int caption = TextRenderer.MeasureText(action.Text, action.Font).Width;
                    int shortcut = String.IsNullOrEmpty(action.ShortcutKeyDisplayString) ? 0 :
                        TextRenderer.MeasureText(action.ShortcutKeyDisplayString, action.Font).Width;
                    width = Math.Max(width, caption + shortcut + (int)Math.Ceiling(78 * scale));
                }
                Padding = new Padding(inset);
                // ToolStripDropDownMenu reserves a two-pixel frame above and
                // below DisplayRectangle in addition to our public Padding.
                int height = Padding.Vertical + (int)Math.Ceiling(4 * scale);
                foreach (ToolStripItem item in Items)
                {
                    item.AutoSize = false;
                    item.Margin = Padding.Empty;
                    item.Overflow = ToolStripItemOverflow.Never;
                    item.Size = new Size(width, item is ToolStripSeparator ? separatorHeight : rowHeight);
                    if (item.Available) height += item.Height;
                }
                Size desired = new Size(width + Padding.Horizontal, height);
                if (Size != desired) Size = desired;
            }
            finally { arranging = false; }
        }

        private sealed class ModernMenuRenderer : ToolStripProfessionalRenderer
        {
            protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
            {
                e.Graphics.Clear(SystemInformation.HighContrast ? SystemColors.Menu : Color.White);
            }
            protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
            {
                using (Pen pen = new Pen(SystemInformation.HighContrast ? SystemColors.MenuText : UiPalette.Edge))
                    e.Graphics.DrawRectangle(pen, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
            }
            protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
            {
                if (!e.Item.Selected || !e.Item.Enabled) return;
                Rectangle bounds = new Rectangle(1, 1, e.Item.Width - 2, e.Item.Height - 2);
                GraphicsState state = e.Graphics.Save();
                try
                {
                    e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    using (GraphicsPath path = UiDrawing.RoundedRectangle(bounds, 7))
                    using (SolidBrush brush = new SolidBrush(SystemInformation.HighContrast ? SystemColors.Highlight : UiPalette.AccentSoft))
                        e.Graphics.FillPath(brush, path);
                }
                finally { e.Graphics.Restore(state); }
            }
            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                ToolStripMenuItem item = e.Item as ToolStripMenuItem;
                if (item == null) { base.OnRenderItemText(e); return; }
                // ToolStrip requests shortcut and caption separately. Paint both once,
                // keeping the accelerator right-aligned without padding the caption.
                if (e.Text != item.Text) return;
                Color foreground = !item.Enabled ? SystemColors.GrayText :
                    SystemInformation.HighContrast ? (item.Selected ? SystemColors.HighlightText : SystemColors.MenuText) : UiPalette.Ink;
                int icon = Math.Max(16, (int)Math.Round(18 * e.Graphics.DpiX / 96F));
                int inset = Math.Max(10, (int)Math.Round(12 * e.Graphics.DpiX / 96F));
                if (item.Tag is UiGlyph) UiIcons.Draw(e.Graphics, (UiGlyph)item.Tag,
                    new Rectangle(inset, (item.Height - icon) / 2, icon, icon), foreground);
                string shortcut = item.ShortcutKeyDisplayString;
                int shortcutWidth = String.IsNullOrEmpty(shortcut) ? 0 : TextRenderer.MeasureText(shortcut, item.Font).Width + inset;
                TextFormatFlags flags = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;
                TextRenderer.DrawText(e.Graphics, item.Text, item.Font,
                    new Rectangle(inset + icon + 10, 0, Math.Max(1, item.Width - inset * 2 - icon - 10 - shortcutWidth), item.Height), foreground, flags);
                if (shortcutWidth > 0)
                    TextRenderer.DrawText(e.Graphics, shortcut, item.Font,
                        new Rectangle(item.Width - shortcutWidth - inset, 0, shortcutWidth, item.Height),
                        SystemInformation.HighContrast ? foreground : UiPalette.Muted, flags | TextFormatFlags.Right);
            }
            protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
            {
                using (Pen pen = new Pen(SystemInformation.HighContrast ? SystemColors.MenuText : UiPalette.Edge))
                    e.Graphics.DrawLine(pen, 12, e.Item.Height / 2, e.Item.Width - 12, e.Item.Height / 2);
            }
            protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }
        }
    }

    internal sealed class ModernSessionList : UserControl
    {
        private readonly Panel viewport;
        private readonly Label empty;
        private readonly List<SessionRow> rows = new List<SessionRow>();
        private readonly ToolTip tips = new ToolTip { ShowAlways = true };
        private bool updating, arrangingRows, selectionEnabled = true;
        public event EventHandler SelectionChanged;
        public event Action<TargetProcess> ShowWindowRequested;

        public ModernSessionList()
        {
            BackColor = Color.White;
            viewport = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Color.White };
            empty = new Label { Dock = DockStyle.Fill, Text = "尚未发现 Claude 会话\n打开 Claude 后，点击右上角刷新。",
                TextAlign = ContentAlignment.MiddleCenter, ForeColor = UiPalette.Muted, BackColor = Color.White };
            viewport.Controls.Add(empty);
            Controls.Add(viewport);
            viewport.Resize += delegate { ArrangeRows(); };
            viewport.Layout += delegate { ArrangeRows(); };
        }

        internal bool SelectionEnabled
        {
            get { return selectionEnabled; }
            set
            {
                selectionEnabled = value;
                foreach (SessionRow row in rows) { row.AutoCheck = value; row.Cursor = value ? Cursors.Hand : Cursors.Default; }
            }
        }

        internal List<TargetProcess> SelectedTargets
        {
            get
            {
                List<TargetProcess> selected = new List<TargetProcess>();
                foreach (SessionRow row in rows) if (row.Checked) selected.Add(Copy(row.Target));
                return selected;
            }
        }

        internal void SetTargets(IEnumerable<TargetProcess> targets, IList<TargetProcess> selected)
        {
            updating = true;
            viewport.SuspendLayout();
            try
            {
                foreach (SessionRow old in rows) { tips.SetToolTip(old, null); viewport.Controls.Remove(old); old.Dispose(); }
                rows.Clear();
                foreach (TargetProcess target in targets)
                {
                    if (target == null || target.Id <= 0) continue;
                    SessionRow row = new SessionRow(Copy(target), rows.Count + 1);
                    row.AutoCheck = selectionEnabled;
                    row.Cursor = selectionEnabled ? Cursors.Hand : Cursors.Default;
                    row.Checked = Contains(selected, target);
                    row.CheckedChanged += delegate { if (!updating && SelectionChanged != null) SelectionChanged(this, EventArgs.Empty); };
                    row.ShowWindowButton.Click += delegate { if (ShowWindowRequested != null) ShowWindowRequested(Copy(row.Target)); };
                    rows.Add(row);
                    viewport.Controls.Add(row);
                    tips.SetToolTip(row, row.Text + "\nPID " + row.Target.Id);
                    tips.SetToolTip(row.ShowWindowButton, "恢复并显示这个会话的窗口。\n不改变会话勾选或运行状态。\n仅本次显示，不设为永久置顶。");
                }
                empty.Visible = rows.Count == 0;
                ArrangeRows();
            }
            finally { viewport.ResumeLayout(); updating = false; }
        }

        internal void SelectAll(bool selected)
        {
            if (!selectionEnabled) return;
            updating = true;
            try { foreach (SessionRow row in rows) row.Checked = selected; }
            finally { updating = false; }
            if (SelectionChanged != null) SelectionChanged(this, EventArgs.Empty);
        }

        internal void SetWindowRequestPending(TargetProcess target, bool pending)
        {
            foreach (SessionRow row in rows)
                if (row.Target.Id == target.Id && row.Target.StartTimeUtcTicks == target.StartTimeUtcTicks) row.SetWindowPending(pending);
        }

        internal void RefreshTitles(IList<TargetProcess> latest)
        {
            if (latest == null) return;
            foreach (SessionRow row in rows)
            {
                TargetProcess found = null;
                foreach (TargetProcess candidate in latest)
                    if (candidate != null && candidate.Id == row.Target.Id && candidate.StartTimeUtcTicks == row.Target.StartTimeUtcTicks)
                    { found = candidate; break; }
                row.RefreshTitle(found);
                UpdateRowHint(row);
            }
        }

        private void UpdateRowHint(SessionRow row)
        {
            string hint = row.Text + "\nPID " + row.Target.Id +
                (String.IsNullOrEmpty(row.TitleNotice) ? String.Empty : "\n" + row.TitleNotice) +
                (String.IsNullOrEmpty(row.StatusText) ? String.Empty : "\n" + row.StatusText);
            if (tips.GetToolTip(row) != hint) tips.SetToolTip(row, hint);
        }

        internal void ApplySnapshot(IList<SessionSnapshot> sessions)
        {
            foreach (SessionRow row in rows)
            {
                SessionSnapshot found = null;
                if (sessions != null) foreach (SessionSnapshot snapshot in sessions)
                    if (snapshot.TargetPid == row.Target.Id && snapshot.TargetStartTimeUtcTicks == row.Target.StartTimeUtcTicks) { found = snapshot; break; }
                row.ApplySnapshot(found);
                UpdateRowHint(row);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) tips.Dispose();
            base.Dispose(disposing);
        }
        internal int TargetCount { get { return rows.Count; } }
        private void ArrangeRows()
        {
            if (arrangingRows) return;
            arrangingRows = true;
            try
            {
                int y = viewport.AutoScrollPosition.Y;
                int height = UiDrawing.Pixels(this, 56F);
                int gap = UiDrawing.Pixels(this, 4F);
                // Decide the vertical gutter before placing rows. Waiting for
                // AutoScroll to add it leaves old full-width rows wide enough
                // to create a second, horizontal scrollbar.
                int outerWidth = viewport.ClientSize.Width + (viewport.VerticalScroll.Visible ? SystemInformation.VerticalScrollBarWidth : 0);
                int outerHeight = viewport.ClientSize.Height + (viewport.HorizontalScroll.Visible ? SystemInformation.HorizontalScrollBarHeight : 0);
                bool needsVertical = rows.Count > 0 && rows.Count * (height + gap) - gap > outerHeight;
                int width = Math.Max(1, outerWidth - (needsVertical ? SystemInformation.VerticalScrollBarWidth : 0));
                foreach (SessionRow row in rows)
                {
                    row.Bounds = new Rectangle(0, y, width, height);
                    y += height + gap;
                }
            }
            finally { arrangingRows = false; }
        }
        private static bool Contains(IList<TargetProcess> targets, TargetProcess target)
        {
            if (targets != null) foreach (TargetProcess candidate in targets)
                if (candidate.Id == target.Id && candidate.StartTimeUtcTicks == target.StartTimeUtcTicks) return true;
            return false;
        }
        private static TargetProcess Copy(TargetProcess target)
        {
            return target.Clone();
        }

        private sealed class SessionRow : CheckBox
        {
            internal readonly TargetProcess Target;
            internal readonly ModernButton ShowWindowButton;
            private string status;
            private int sendCount;
            private bool hovered, running, windowPending, windowAvailable = true;
            internal string TitleNotice { get; private set; }
            internal string StatusText { get { return status; } }
            internal void RefreshTitle(TargetProcess latest)
            {
                string previousNotice = TitleNotice;
                bool missing = latest == null;
                windowAvailable = !missing;
                ShowWindowButton.Enabled = windowAvailable && !windowPending;
                if (!missing)
                {
                    bool verified = latest.TitleKnown;
                    bool fallback = String.IsNullOrEmpty(latest.TitleRefreshStatus) && !String.IsNullOrWhiteSpace(latest.Title);
                    if (verified || fallback) Target.Title = latest.Title;
                    Target.TitleKnown = latest.TitleKnown;
                    Target.TitleRefreshStatus = latest.TitleRefreshStatus;
                    TitleNotice = verified ? String.Empty : "标题待刷新";
                }
                else TitleNotice = "会话已退出，保留上次标题";
                string label = String.IsNullOrWhiteSpace(Target.Title) ? "Claude 会话 · PID " + Target.Id : Target.Title;
                if (missing) label += " · 已退出";
                if (Text != label) Text = label;
                string accessible = label + "，PID " + Target.Id;
                if (AccessibleName != accessible) AccessibleName = accessible;
                if (previousNotice != TitleNotice) Invalidate();
            }
            internal SessionRow(TargetProcess target, int ordinal)
            {
                Target = target;
                AutoSize = false;
                Margin = Padding.Empty;
                FlatStyle = FlatStyle.Flat;
                BackColor = Color.White;
                ForeColor = UiPalette.Ink;
                Cursor = Cursors.Hand;
                Text = String.IsNullOrWhiteSpace(target.Title) ? "Claude 会话 · PID " + target.Id : target.Title;
                AccessibleName = Text + "，PID " + target.Id;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                ShowWindowButton = new ModernButton { Name = "ShowTargetWindowButton", Text = "显示窗口", Glyph = UiGlyph.Link,
                    BackColor = UiPalette.AccentSoft, ForeColor = UiPalette.Accent, TabStop = true,
                    AccessibleName = "显示 PID " + target.Id + " 的窗口", Cursor = Cursors.Hand };
                Controls.Add(ShowWindowButton);
            }
            internal void SetWindowPending(bool pending)
            {
                windowPending = pending;
                ShowWindowButton.Text = pending ? "定位中" : "显示窗口";
                ShowWindowButton.Enabled = windowAvailable && !pending;
            }
            protected override void OnLayout(LayoutEventArgs e)
            {
                base.OnLayout(e);
                if (ShowWindowButton == null) return;
                int inset = UiDrawing.Pixels(this, 11F), width = Math.Min(UiDrawing.Pixels(this, 94F), Math.Max(1, Width - inset * 2));
                int height = Math.Min(UiDrawing.Pixels(this, 32F), Height);
                ShowWindowButton.Bounds = new Rectangle(Math.Max(0, Width - inset - width), Math.Max(0, (Height - height) / 2), width, height);
            }
            internal void ApplySnapshot(SessionSnapshot snapshot)
            {
                string next = snapshot == null ? null : snapshot.Status;
                int count = snapshot == null ? 0 : snapshot.SendCount;
                bool active = snapshot != null && snapshot.Running;
                if (status == next && sendCount == count && running == active) return;
                status = next; sendCount = count; running = active; AccessibleDescription = next; Invalidate();
            }
            protected override void OnCheckedChanged(EventArgs e) { base.OnCheckedChanged(e); Invalidate(); }
            protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
            protected override void OnMouseLeave(EventArgs e) { hovered = false; Invalidate(); base.OnMouseLeave(e); }
            protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
            protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
            protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
            protected override void OnPaint(PaintEventArgs e)
            {
                UiDrawing.PaintParent(this, e);
                Color foreground = SystemInformation.HighContrast ? (Enabled ? SystemColors.WindowText : SystemColors.GrayText) : UiPalette.Ink;
                Color fill = SystemInformation.HighContrast ? SystemColors.Window : Checked ? UiPalette.AccentSoft : hovered ? UiPalette.Field : Color.White;
                GraphicsState state = e.Graphics.Save();
                int inset = UiDrawing.Pixels(this, 11F), boxSize = UiDrawing.Pixels(this, 18F), gap = UiDrawing.Pixels(this, 11F);
                Rectangle box = new Rectangle(inset, (Height - boxSize) / 2, boxSize, boxSize);
                try
                {
                    e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    using (GraphicsPath path = UiDrawing.RoundedRectangle(new Rectangle(0, 0, Width - 1, Height - 1), UiDrawing.Scale(this, 9)))
                    using (SolidBrush brush = new SolidBrush(fill)) e.Graphics.FillPath(brush, path);
                    using (GraphicsPath check = UiDrawing.RoundedRectangle(box, UiDrawing.Scale(this, 5)))
                    {
                        using (SolidBrush brush = new SolidBrush(Checked ? UiPalette.Accent : Color.White)) e.Graphics.FillPath(brush, check);
                        using (Pen pen = new Pen(Checked ? UiPalette.Accent : UiPalette.Edge, UiDrawing.Scale(this, 1.3F))) e.Graphics.DrawPath(pen, check);
                    }
                    if (Checked)
                    {
                        using (Pen pen = new Pen(Color.White, UiDrawing.Scale(this, 1.7F)))
                            e.Graphics.DrawLines(pen, new PointF[] { new PointF(box.Left + box.Width * .24F, box.Top + box.Height * .51F),
                                new PointF(box.Left + box.Width * .43F, box.Top + box.Height * .69F), new PointF(box.Left + box.Width * .77F, box.Top + box.Height * .32F) });
                    }
                }
                finally { e.Graphics.Restore(state); }
                int left = box.Right + gap;
                int countWidth = UiDrawing.Pixels(this, 46F);
                int right = ShowWindowButton.Left - UiDrawing.Pixels(this, 8F);
                TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;
                Rectangle titleBounds = new Rectangle(left, UiDrawing.Pixels(this, 6F), Math.Max(1, right - left - countWidth), UiDrawing.Pixels(this, 22F));
                TextRenderer.DrawText(e.Graphics, Text, Font, titleBounds, foreground, flags);
                string detail = "PID " + Target.Id + "  ·  " + (String.IsNullOrEmpty(status) ? Checked ? "已选择，等待开始" : "点击勾选此会话" : status);
                Rectangle detailBounds = new Rectangle(left, UiDrawing.Pixels(this, 29F), Math.Max(1, right - left), UiDrawing.Pixels(this, 19F));
                TextRenderer.DrawText(e.Graphics, detail, Font, detailBounds, SystemInformation.HighContrast ? foreground : UiPalette.Muted, flags);
                if (sendCount > 0 || running)
                    TextRenderer.DrawText(e.Graphics, sendCount + " 次", Font, new Rectangle(Math.Max(left, right - countWidth), titleBounds.Top, countWidth, titleBounds.Height),
                        SystemInformation.HighContrast ? foreground : UiPalette.Accent, flags | TextFormatFlags.Right);
                if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, new Rectangle(3, 3, Width - 6, Height - 6), foreground, fill);
            }
        }
    }

    internal class GlyphView : Control
    {
        private UiGlyph glyph;
        private Color glyphColor = UiPalette.Muted;

        public GlyphView()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Size = new Size(24, 24);
            TabStop = false;
            AccessibleRole = AccessibleRole.Graphic;
        }

        [DefaultValue(UiGlyph.None)]
        public UiGlyph Glyph
        {
            get { return glyph; }
            set { if (glyph != value) { glyph = value; Invalidate(); } }
        }

        public Color GlyphColor
        {
            get { return glyphColor; }
            set { if (glyphColor != value) { glyphColor = value; Invalidate(); } }
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            UiDrawing.PaintPlainBackground(this, e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            int size = Math.Min(UiDrawing.Pixels(this, 24F),
                Math.Min(ClientSize.Width - Padding.Horizontal, ClientSize.Height - Padding.Vertical));
            if (size <= 0) return;
            Color color = glyphColor;
            if (!Enabled) color = SystemColors.GrayText;
            else if (SystemInformation.HighContrast) color = SystemColors.WindowText;
            UiIcons.Draw(e.Graphics, glyph, new Rectangle(
                Padding.Left + (ClientSize.Width - Padding.Horizontal - size) / 2,
                Padding.Top + (ClientSize.Height - Padding.Vertical - size) / 2, size, size), color);
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            base.OnEnabledChanged(e);
            Invalidate();
        }

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            Invalidate();
        }
    }

    internal static class UiIcons
    {
        private static readonly object cacheLock = new object();
        private static readonly Dictionary<UiGlyph, Bitmap> cache = new Dictionary<UiGlyph, Bitmap>();

        internal static void Draw(Graphics graphics, UiGlyph glyph, Rectangle bounds, Color color)
        {
            if (glyph == UiGlyph.None || bounds.Width <= 0 || bounds.Height <= 0 || color.A == 0) return;
            if (graphics == null) throw new ArgumentNullException("graphics");
            if (glyph == UiGlyph.Plus || glyph == UiGlyph.Minus)
            {
                GraphicsState symbolState = graphics.Save();
                try
                {
                    graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    float size = Math.Min(bounds.Width, bounds.Height);
                    float cx = bounds.Left + bounds.Width / 2F, cy = bounds.Top + bounds.Height / 2F;
                    using (Pen pen = new Pen(color, Math.Max(1.8F, size / 9F)))
                    {
                        pen.StartCap = pen.EndCap = LineCap.Round;
                        graphics.DrawLine(pen, cx - size * .28F, cy, cx + size * .28F, cy);
                        if (glyph == UiGlyph.Plus) graphics.DrawLine(pen, cx, cy - size * .28F, cx, cy + size * .28F);
                    }
                }
                finally { graphics.Restore(symbolState); }
                return;
            }
            lock (cacheLock)
            {
                Bitmap bitmap;
                if (!cache.TryGetValue(glyph, out bitmap))
                {
                    string name = ResourceName(glyph);
                    if (name == null) return;
                    using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("AutoContinue.UiIcons." + name + ".png"))
                    {
                        if (stream == null) return;
                        // Clone before closing the PNG stream: Image.FromStream
                        // retains its input stream for the source image's lifetime.
                        using (Image source = Image.FromStream(stream)) bitmap = new Bitmap(source);
                    }
                    cache.Add(glyph, bitmap);
                }

                int size = Math.Min(bounds.Width, bounds.Height);
                Rectangle destination = new Rectangle(bounds.X + (bounds.Width - size) / 2,
                    bounds.Y + (bounds.Height - size) / 2, size, size);
                GraphicsState state = graphics.Save();
                try
                {
                    graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    using (ImageAttributes attributes = new ImageAttributes())
                    {
                        // Replace RGB while preserving every antialiased alpha edge.
                        ColorMatrix matrix = new ColorMatrix(new float[][] {
                            new float[] { 0F, 0F, 0F, 0F, 0F },
                            new float[] { 0F, 0F, 0F, 0F, 0F },
                            new float[] { 0F, 0F, 0F, 0F, 0F },
                            new float[] { 0F, 0F, 0F, color.A / 255F, 0F },
                            new float[] { color.R / 255F, color.G / 255F, color.B / 255F, 0F, 1F }
                        });
                        attributes.SetColorMatrix(matrix, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                        attributes.SetWrapMode(WrapMode.TileFlipXY);
                        graphics.DrawImage(bitmap, destination, 0, 0, bitmap.Width, bitmap.Height, GraphicsUnit.Pixel, attributes);
                    }
                }
                finally { graphics.Restore(state); }
            }
        }

        internal static void DisposeCache()
        {
            lock (cacheLock)
            {
                foreach (Bitmap bitmap in cache.Values) bitmap.Dispose();
                cache.Clear();
            }
        }

        private static string ResourceName(UiGlyph glyph)
        {
            switch (glyph)
            {
                case UiGlyph.Play: return "play";
                case UiGlyph.Pause: return "pause";
                case UiGlyph.Dashboard: return "layout-dashboard";
                case UiGlyph.Settings: return "settings";
                case UiGlyph.Info: return "info";
                case UiGlyph.Refresh: return "refresh-cw";
                case UiGlyph.Folder: return "folder-open";
                case UiGlyph.Check: return "circle-check";
                case UiGlyph.Clock: return "clock";
                case UiGlyph.Shield: return "shield-check";
                case UiGlyph.Terminal: return "terminal";
                case UiGlyph.Tray: return "panel-bottom-close";
                case UiGlyph.Pin: return "pin";
                case UiGlyph.Link: return "external-link";
                default: return null;
            }
        }
    }
}
