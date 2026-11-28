using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Text;

// Development-only, dependency-free vector renderer. Small sizes are drawn
// independently; a single large raster is never stretched into all ICO frames.
internal static class IconMaker
{
    private static readonly int[] Sizes = { 16, 20, 24, 32, 40, 48, 64, 96, 128, 256 };
    private static readonly PointF[] Arrow = { new PointF(202, 113), new PointF(168, 97), new PointF(198, 77) };
    private static readonly PointF[] Play = { new PointF(109, 101), new PointF(154, 128), new PointF(109, 155) };

    private static int Main(string[] args)
    {
        if (args.Length < 1 || args.Length > 2)
        {
            Console.Error.WriteLine("Usage: IconMaker.exe OUTPUT.ico [ASSET_DIRECTORY]");
            return 2;
        }
        string output = Path.GetFullPath(args[0]);
        Directory.CreateDirectory(Path.GetDirectoryName(output));
        List<byte[]> frames = new List<byte[]>();
        foreach (int size in Sizes)
        {
            using (Bitmap bitmap = Render(size))
                frames.Add(size == 256 ? EncodePng(bitmap) : EncodeDib(bitmap));
        }
        WriteIcon(output, frames);

        if (args.Length == 2)
        {
            string assets = Path.GetFullPath(args[1]);
            Directory.CreateDirectory(assets);
            using (Bitmap bitmap = Render(256)) bitmap.Save(Path.Combine(assets, "AutoContinue-256.png"), ImageFormat.Png);
            using (Bitmap bitmap = Render(1024)) bitmap.Save(Path.Combine(assets, "AutoContinue-1024.png"), ImageFormat.Png);
            File.WriteAllText(Path.Combine(assets, "AutoContinue.svg"), CreateSvg(), new UTF8Encoding(false));
            using (Bitmap preview = CreatePreview()) preview.Save(Path.Combine(assets, "AutoContinue-preview.png"), ImageFormat.Png);
        }
        Console.WriteLine("Generated 10 RGBA icon frames: " + output);
        return 0;
    }

    private static Bitmap Render(int size)
    {
        int factor = size <= 48 ? 8 : size <= 128 ? 4 : size <= 256 ? 2 : 1;
        using (Bitmap large = new Bitmap(size * factor, size * factor, PixelFormat.Format32bppArgb))
        {
            using (Graphics graphics = Graphics.FromImage(large))
            {
                graphics.Clear(Color.Transparent);
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                graphics.ScaleTransform(large.Width / 256F, large.Height / 256F);
                DrawMark(graphics, size);
            }
            Bitmap result = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            result.SetResolution(96, 96);
            using (Graphics graphics = Graphics.FromImage(result))
            using (ImageAttributes attributes = new ImageAttributes())
            {
                graphics.CompositingMode = CompositingMode.SourceCopy;
                graphics.CompositingQuality = CompositingQuality.HighQuality;
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                // Clamp edge sampling to avoid dark fringes on transparent pixels.
                attributes.SetWrapMode(WrapMode.TileFlipXY);
                graphics.DrawImage(large, new Rectangle(0, 0, size, size), 0, 0, large.Width, large.Height, GraphicsUnit.Pixel, attributes);
            }
            return result;
        }
    }

    private static void DrawMark(Graphics graphics, int size)
    {
        RectangleF tile = new RectangleF(12, 12, 232, 232);
        using (GraphicsPath shape = RoundedRectangle(tile, 54))
        using (LinearGradientBrush gradient = new LinearGradientBrush(new PointF(24, 20), new PointF(230, 244), Color.White, Color.Black))
        {
            gradient.InterpolationColors = new ColorBlend {
                Colors = new Color[] { Color.FromArgb(66, 143, 250), Color.FromArgb(53, 107, 242), Color.FromArgb(70, 57, 211) },
                Positions = new float[] { 0, 0.52F, 1 }
            };
            graphics.FillPath(gradient, shape);
            if (size >= 48)
            {
                using (Pen rim = new Pen(Color.FromArgb(35, 255, 255, 255), 1.4F))
                    graphics.DrawPath(rim, shape);
            }
        }

        bool tiny = size <= 24;
        bool small = size <= 40;
        float stroke = tiny ? 18F : small ? 16F : 14.5F;
        PointF[] arrow = tiny
            ? new PointF[] { new PointF(204, 117), new PointF(165, 99), new PointF(199, 75) } : Arrow;
        PointF[] play = tiny
            ? new PointF[] { new PointF(107, 99), new PointF(156, 128), new PointF(107, 157) }
            : small ? new PointF[] { new PointF(108, 100), new PointF(155, 128), new PointF(108, 156) } : Play;
        using (GraphicsPath arrowPath = RoundedPolygon(arrow, 3.5F))
        using (GraphicsPath playPath = RoundedPolygon(play, 5F))
        using (Pen loop = new Pen(Color.White, stroke))
        using (SolidBrush white = new SolidBrush(Color.White))
        {
            loop.StartCap = LineCap.Round;
            loop.EndCap = LineCap.Flat;
            graphics.DrawArc(loop, 56, 56, 144, 144, 48, 282);
            graphics.FillPath(white, arrowPath);
            graphics.FillPath(white, playPath);
        }
    }

    private static GraphicsPath RoundedRectangle(RectangleF bounds, float radius)
    {
        float diameter = radius * 2;
        GraphicsPath path = new GraphicsPath();
        path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static PointF Towards(PointF origin, PointF target, float distance)
    {
        float dx = target.X - origin.X, dy = target.Y - origin.Y;
        float length = (float)Math.Sqrt(dx * dx + dy * dy);
        float scale = Math.Min(distance, length * 0.3F) / length;
        return new PointF(origin.X + dx * scale, origin.Y + dy * scale);
    }

    private static GraphicsPath RoundedPolygon(PointF[] points, float radius)
    {
        GraphicsPath path = new GraphicsPath();
        for (int i = 0; i < points.Length; i++)
        {
            PointF corner = points[i];
            PointF start = Towards(corner, points[(i + points.Length - 1) % points.Length], radius);
            PointF end = Towards(corner, points[(i + 1) % points.Length], radius);
            PointF control1 = new PointF(start.X + (corner.X - start.X) * 2F / 3F, start.Y + (corner.Y - start.Y) * 2F / 3F);
            PointF control2 = new PointF(end.X + (corner.X - end.X) * 2F / 3F, end.Y + (corner.Y - end.Y) * 2F / 3F);
            path.AddBezier(start, control1, control2, end);
        }
        path.CloseFigure();
        return path;
    }

    private static byte[] EncodePng(Bitmap bitmap)
    {
        using (MemoryStream stream = new MemoryStream())
        {
            bitmap.Save(stream, ImageFormat.Png);
            return stream.ToArray();
        }
    }

    private static byte[] EncodeDib(Bitmap bitmap)
    {
        int size = bitmap.Width;
        int maskStride = ((size + 31) / 32) * 4;
        int xorLength = size * size * 4;
        using (MemoryStream stream = new MemoryStream())
        using (BinaryWriter writer = new BinaryWriter(stream))
        {
            writer.Write(40);                    // BITMAPINFOHEADER, not a BMP file header.
            writer.Write(size);
            writer.Write(size * 2);              // XOR height plus AND-mask height.
            writer.Write((ushort)1);
            writer.Write((ushort)32);
            writer.Write(0);                     // BI_RGB; straight-alpha BGRA.
            writer.Write(xorLength + maskStride * size);
            writer.Write(0); writer.Write(0);    // Resolution is not used for ICO images.
            writer.Write(0); writer.Write(0);    // No palette.
            for (int y = size - 1; y >= 0; y--)
                for (int x = 0; x < size; x++)
                {
                    Color pixel = bitmap.GetPixel(x, y);
                    writer.Write(pixel.B); writer.Write(pixel.G); writer.Write(pixel.R); writer.Write(pixel.A);
                }
            for (int y = size - 1; y >= 0; y--)
            {
                byte[] mask = new byte[maskStride];
                for (int x = 0; x < size; x++)
                    if (bitmap.GetPixel(x, y).A == 0) mask[x / 8] |= (byte)(0x80 >> (x % 8));
                writer.Write(mask);
            }
            writer.Flush();
            return stream.ToArray();
        }
    }

    private static void WriteIcon(string path, IList<byte[]> frames)
    {
        using (FileStream stream = File.Create(path))
        using (BinaryWriter writer = new BinaryWriter(stream))
        {
            writer.Write((ushort)0); writer.Write((ushort)1); writer.Write((ushort)Sizes.Length);
            uint offset = (uint)(6 + Sizes.Length * 16);
            for (int i = 0; i < Sizes.Length; i++)
            {
                byte dimension = Sizes[i] == 256 ? (byte)0 : (byte)Sizes[i];
                writer.Write(dimension); writer.Write(dimension);
                writer.Write((byte)0); writer.Write((byte)0);
                writer.Write((ushort)1); writer.Write((ushort)32);
                writer.Write((uint)frames[i].Length); writer.Write(offset);
                offset += (uint)frames[i].Length;
            }
            foreach (byte[] frame in frames) writer.Write(frame);
        }
    }

    private static string PointText(PointF point)
    {
        return point.X.ToString("0.###", CultureInfo.InvariantCulture) + " " + point.Y.ToString("0.###", CultureInfo.InvariantCulture);
    }

    private static string SvgPolygon(PointF[] points, float radius)
    {
        StringBuilder path = new StringBuilder();
        for (int i = 0; i < points.Length; i++)
        {
            PointF corner = points[i];
            PointF start = Towards(corner, points[(i + points.Length - 1) % points.Length], radius);
            PointF end = Towards(corner, points[(i + 1) % points.Length], radius);
            path.Append(i == 0 ? "M" : " L").Append(PointText(start)).Append(" Q").Append(PointText(corner)).Append(" ").Append(PointText(end));
        }
        return path.Append(" Z").ToString();
    }

    private static string CreateSvg()
    {
        PointF start = new PointF(128 + 72 * (float)Math.Cos(48 * Math.PI / 180), 128 + 72 * (float)Math.Sin(48 * Math.PI / 180));
        PointF end = new PointF(128 + 72 * (float)Math.Cos(330 * Math.PI / 180), 128 + 72 * (float)Math.Sin(330 * Math.PI / 180));
        return "<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"1024\" height=\"1024\" viewBox=\"0 0 256 256\" role=\"img\" aria-labelledby=\"title desc\">\n" +
            "  <title id=\"title\">AutoContinue</title>\n" +
            "  <desc id=\"desc\">A white continuation loop and play mark on a blue-indigo rounded square.</desc>\n" +
            "  <defs><linearGradient id=\"tile\" gradientUnits=\"userSpaceOnUse\" x1=\"24\" y1=\"20\" x2=\"230\" y2=\"244\"><stop stop-color=\"#428ffa\"/><stop offset=\".52\" stop-color=\"#356bf2\"/><stop offset=\"1\" stop-color=\"#4639d3\"/></linearGradient></defs>\n" +
            "  <rect x=\"12\" y=\"12\" width=\"232\" height=\"232\" rx=\"54\" fill=\"url(#tile)\" stroke=\"#fff\" stroke-opacity=\".137\" stroke-width=\"1.4\"/>\n" +
            "  <path d=\"M" + PointText(start) + " A72 72 0 1 1 " + PointText(end) + "\" fill=\"none\" stroke=\"#fff\" stroke-width=\"14.5\" stroke-linecap=\"round\"/>\n" +
            "  <path d=\"" + SvgPolygon(Arrow, 3.5F) + "\" fill=\"#fff\"/>\n" +
            "  <path d=\"" + SvgPolygon(Play, 5F) + "\" fill=\"#fff\"/>\n" +
            "</svg>\n";
    }

    private static Bitmap CreatePreview()
    {
        Bitmap image = new Bitmap(1280, 760, PixelFormat.Format32bppArgb);
        image.SetResolution(96, 96);
        using (Graphics graphics = Graphics.FromImage(image))
        using (Font heading = new Font("Segoe UI", 27F, FontStyle.Bold, GraphicsUnit.Pixel))
        using (Font body = new Font("Segoe UI", 15F, FontStyle.Regular, GraphicsUnit.Pixel))
        using (Font caption = new Font("Segoe UI", 12F, FontStyle.Bold, GraphicsUnit.Pixel))
        using (SolidBrush ink = new SolidBrush(Color.FromArgb(23, 35, 59)))
        using (SolidBrush muted = new SolidBrush(Color.FromArgb(113, 128, 152)))
        using (SolidBrush darkText = new SolidBrush(Color.FromArgb(177, 193, 221)))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.Clear(Color.FromArgb(245, 247, 251));
            graphics.DrawString("AutoContinue", heading, ink, 48, 36);
            graphics.DrawString("A clearer mark. At every size.", body, muted, 49, 81);
            graphics.DrawString("APP ICON / 2.1.1", caption, muted, 1100, 54);
            using (GraphicsPath light = RoundedRectangle(new RectangleF(48, 128, 580, 364), 22))
            using (GraphicsPath dark = RoundedRectangle(new RectangleF(652, 128, 580, 364), 22))
            using (SolidBrush darkFill = new SolidBrush(Color.FromArgb(20, 33, 56)))
            {
                graphics.FillPath(Brushes.White, light);
                graphics.FillPath(darkFill, dark);
            }
            graphics.DrawString("LIGHT", caption, muted, 73, 152);
            graphics.DrawString("DARK", caption, darkText, 677, 152);
            using (Bitmap icon = Render(256))
            {
                graphics.DrawImageUnscaled(icon, 210, 178);
                graphics.DrawImageUnscaled(icon, 814, 178);
            }
            graphics.DrawString("Original vector geometry", body, muted, 251, 449);
            graphics.DrawString("Transparent edges", body, darkText, 880, 449);

            graphics.DrawString("WINDOWS / NATIVE-SIZE FRAMES", caption, muted, 49, 524);
            int[] thumbnailSizes = { 16, 20, 24, 32, 40, 48, 64, 96, 128 };
            int[] centers = { 86, 190, 294, 402, 514, 634, 766, 918, 1102 };
            for (int i = 0; i < thumbnailSizes.Length; i++)
            {
                int size = thumbnailSizes[i];
                using (Bitmap icon = Render(size)) graphics.DrawImageUnscaled(icon, centers[i] - size / 2, 615 - size / 2);
                string label = size + " px";
                SizeF measured = graphics.MeasureString(label, body);
                graphics.DrawString(label, body, muted, centers[i] - measured.Width / 2, 690);
            }
            graphics.DrawString("10 ICO frames  /  32-bit alpha  /  1024 px PNG + SVG master", caption, muted, 49, 731);
        }
        return image;
    }
}
