using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Windows.Forms;

namespace AutoContinueApp
{
    // The full-color application mark is independent of the monochrome Lucide
    // glyph cache. Each view owns one detached bitmap and follows Control lifetime.
    internal sealed class BrandView : Control
    {
        private Bitmap brandBitmap;

        public BrandView()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            TabStop = false;
            Size = new Size(36, 36);
            AccessibleRole = AccessibleRole.Graphic;
            AccessibleName = "AutoContinue 应用标志";
            AccessibleDescription = "应用标志；运行状态显示在状态卡片中。";
            using (Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("AutoContinue.Brand.png"))
            {
                if (stream != null)
                {
                    // Unlike Icon(Stream), Image.FromStream retains its stream.
                    // Detach a Bitmap while both the source Image and stream live.
                    using (Image source = Image.FromStream(stream)) brandBitmap = new Bitmap(source);
                }
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            Rectangle content = new Rectangle(Padding.Left, Padding.Top,
                ClientSize.Width - Padding.Horizontal, ClientSize.Height - Padding.Vertical);
            int size = Math.Min(content.Width, content.Height);
            if (size <= 0) return;
            Rectangle destination = new Rectangle(content.Left + (content.Width - size) / 2,
                content.Top + (content.Height - size) / 2, size, size);
            if (brandBitmap == null)
            {
                UiIcons.Draw(e.Graphics, UiGlyph.Play, destination, Color.FromArgb(135, 177, 255));
                return;
            }

            GraphicsState state = e.Graphics.Save();
            try
            {
                e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                e.Graphics.CompositingQuality = CompositingQuality.HighQuality;
                using (ImageAttributes attributes = new ImageAttributes())
                {
                    attributes.SetWrapMode(WrapMode.TileFlipXY);
                    e.Graphics.DrawImage(brandBitmap, destination, 0, 0,
                        brandBitmap.Width, brandBitmap.Height, GraphicsUnit.Pixel, attributes);
                }
            }
            finally { e.Graphics.Restore(state); }
        }

        protected override void OnDpiChangedAfterParent(EventArgs e)
        {
            base.OnDpiChangedAfterParent(e);
            // Bounds have already been scaled by WinForms. Draw the 256px source
            // into those bounds; do not multiply its destination by DPI again.
            Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            try
            {
                if (disposing)
                {
                    Bitmap ownedBitmap = brandBitmap;
                    brandBitmap = null;
                    if (ownedBitmap != null) ownedBitmap.Dispose();
                }
            }
            finally { base.Dispose(disposing); }
        }
    }
}
