using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;

namespace AutoContinueApp
{
    // Validate the actual icon embedded by the build. No control, visible window,
    // user settings or running application is created or modified by this suite.
    public static class AppIconTests
    {
        private static readonly int[] ExpectedSizes = { 16, 20, 24, 32, 40, 48, 64, 96, 128, 256 };
        private static readonly byte[] PngSignature = { 137, 80, 78, 71, 13, 10, 26, 10 };

        public static int Run(string resultPath)
        {
            List<string> report = new List<string>();
            int failures = 0, cases = 0;
            Thread worker = new Thread(delegate()
            {
                try
                {
                    report.Add("INFO AppDomain target framework: " + (AppDomain.CurrentDomain.SetupInformation.TargetFrameworkName ?? "<unset>"));
                    byte[] data = null;
                    List<IconFrame> frames = null;
                    RunCase(report, "embedded ICO header, exact sizes, 32bpp and disjoint ranges", delegate
                    {
                        data = ReadResource("AutoContinue.ico");
                        frames = ReadDirectory(data);
                    }, ref cases, ref failures);
                    RunCase(report, "embedded Brand PNG is 256px RGBA with valid CRC, transparency and artwork", delegate
                    {
                        byte[] brand = ReadResource("AutoContinue.Brand.png");
                        ValidatePng(brand, new IconFrame(256, 256, 0, brand.Length));
                    }, ref cases, ref failures);
                    if (frames == null) return;

                    foreach (IconFrame current in frames)
                    {
                        IconFrame frame = current;
                        if (frame.Width == 256)
                            RunCase(report, "256px PNG chunks, CRC, RGBA dimensions and transparency", delegate
                            {
                                ValidatePng(data, frame);
                            }, ref cases, ref failures);
                        else
                            RunCase(report, frame.Width + "px DIB header, XOR/AND lengths and transparent mask", delegate
                            {
                                ValidateDib(data, frame);
                            }, ref cases, ref failures);
                    }
                    foreach (IconFrame current in frames)
                    {
                        IconFrame frame = current;
                        string name = frame.Width == 256 ?
                            "256px original PNG payload in single-entry Icon and visible artwork" :
                            frame.Width + "px System.Drawing.Icon selection and visible artwork";
                        RunCase(report, name, delegate
                        {
                            byte[] source = data;
                            if (frame.Width == 256)
                            {
                                // Some Framework Icon.Initialize implementations
                                // compare byte directory dimensions before mapping
                                // zero to 256, selecting the 128px entry instead.
                                // Report that master selection honestly, then test
                                // the original PNG bytes in a one-entry ICO. Never
                                // count a decoded 128px icon as a 256px success.
                                using (MemoryStream masterStream = new MemoryStream(data, false))
                                using (Icon masterSelection = new Icon(masterStream, new Size(256, 256)))
                                {
                                    string selected = masterSelection.Width + "x" + masterSelection.Height;
                                    report.Add(masterSelection.Size == new Size(256, 256) ?
                                        "INFO Framework multi-frame 256px request selected " + selected + "." :
                                        "NOTE Framework multi-frame 256px request selected " + selected +
                                        "; this is not a 256px pass. The exact 256px payload is validated separately in a single-entry ICO.");
                                }
                                source = SingleFrameIcon(data, frame);
                            }
                            using (MemoryStream stream = new MemoryStream(source, false))
                            using (Icon icon = new Icon(stream, new Size(frame.Width, frame.Height)))
                            {
                                Require(icon.Size == new Size(frame.Width, frame.Height), "native icon selected a different frame size: " + icon.Size);
                                using (Bitmap bitmap = icon.ToBitmap())
                                {
                                    Require(bitmap.Width == frame.Width && bitmap.Height == frame.Height, "decoded icon bitmap has a different size");
                                    ValidateBitmapCoverage(bitmap, frame.Width + "px native icon");
                                }
                            }
                        }, ref cases, ref failures);
                    }
                }
                catch (Exception ex) { failures++; report.Add("FAIL icon worker: " + ex); }
            });
            worker.IsBackground = true;
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();
            if (!worker.Join(30000))
            {
                WriteReport(resultPath, new string[] { "FAIL isolated icon validation timed out", "visible windows=0; Claude interactions=0" });
                return 1;
            }
            report.Add("TOTAL groups=" + cases + "; failures=" + failures + "; expected frames=10; visible windows=0; Claude interactions=0");
            WriteReport(resultPath, report.ToArray());
            return failures;
        }

        private static void WriteReport(string path, string[] report)
        {
            if (!String.IsNullOrEmpty(path)) File.WriteAllLines(path, report, new UTF8Encoding(true));
        }

        private static void RunCase(List<string> report, string name, Action action, ref int cases, ref int failures)
        {
            cases++;
            try { action(); report.Add("PASS " + name); }
            catch (Exception ex) { failures++; report.Add("FAIL " + name + ": " + ex.Message); }
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private static byte[] ReadResource(string resourceName)
        {
            using (Stream source = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName))
            {
                Require(source != null, "missing embedded resource " + resourceName);
                using (MemoryStream copy = new MemoryStream())
                {
                    source.CopyTo(copy);
                    return copy.ToArray();
                }
            }
        }

        private static List<IconFrame> ReadDirectory(byte[] data)
        {
            Require(data != null && data.Length >= 6, "ICO header is truncated");
            Require(ReadU16(data, 0) == 0 && ReadU16(data, 2) == 1, "expected ICONDIR reserved=0 and type=1");
            int count = ReadU16(data, 4);
            Require(count == ExpectedSizes.Length, "expected ten icon frames, found " + count);
            int directoryEnd = checked(6 + count * 16);
            Require(data.Length >= directoryEnd, "ICO directory is truncated");
            bool[] seen = new bool[ExpectedSizes.Length];
            List<IconFrame> frames = new List<IconFrame>();
            for (int index = 0; index < count; index++)
            {
                int position = 6 + index * 16;
                int width = data[position] == 0 ? 256 : data[position];
                int height = data[position + 1] == 0 ? 256 : data[position + 1];
                int expectedIndex = Array.IndexOf(ExpectedSizes, width);
                Require(width == height && expectedIndex >= 0, "unexpected frame dimensions " + width + "x" + height);
                Require(!seen[expectedIndex], "duplicate frame size " + width);
                seen[expectedIndex] = true;
                Require(data[position + 2] == 0 && data[position + 3] == 0, width + "px directory palette/reserved fields are not zero");
                Require(ReadU16(data, position + 4) == 1 && ReadU16(data, position + 6) == 32,
                    width + "px directory must declare one plane and 32 bits per pixel");
                uint length = ReadU32(data, position + 8);
                uint offset = ReadU32(data, position + 12);
                Require(length > 0 && offset >= directoryEnd && (long)offset + length <= data.Length,
                    width + "px payload range falls outside the embedded resource");
                frames.Add(new IconFrame(width, height, checked((int)offset), checked((int)length)));
            }
            for (int index = 0; index < seen.Length; index++) Require(seen[index], "missing frame size " + ExpectedSizes[index]);
            List<IconFrame> byOffset = new List<IconFrame>(frames);
            byOffset.Sort(delegate(IconFrame first, IconFrame second) { return first.Offset.CompareTo(second.Offset); });
            long previousEnd = directoryEnd;
            foreach (IconFrame frame in byOffset)
            {
                Require(frame.Offset >= previousEnd, frame.Width + "px payload overlaps another frame or the directory");
                previousEnd = (long)frame.Offset + frame.Length;
            }
            frames.Sort(delegate(IconFrame first, IconFrame second) { return first.Width.CompareTo(second.Width); });
            return frames;
        }

        private static void ValidateDib(byte[] data, IconFrame frame)
        {
            Require(frame.Width < 256 && frame.Length >= 40, "DIB payload is truncated or assigned to the PNG frame");
            int offset = frame.Offset;
            Require(ReadU32(data, offset) == 40, "expected a 40-byte BITMAPINFOHEADER");
            Require(ReadI32(data, offset + 4) == frame.Width, "DIB width differs from the icon directory");
            Require(ReadI32(data, offset + 8) == frame.Height * 2, "DIB height must include both bottom-up XOR and AND planes");
            Require(ReadU16(data, offset + 12) == 1 && ReadU16(data, offset + 14) == 32, "DIB must have one plane and 32 bits per pixel");
            Require(ReadU32(data, offset + 16) == 0, "DIB must use uncompressed BI_RGB pixels");
            Require(ReadU32(data, offset + 32) == 0 && ReadU32(data, offset + 36) == 0, "32bpp DIB must not declare a palette");
            int xorStride = checked(((frame.Width * 32 + 31) / 32) * 4);
            int maskStride = checked(((frame.Width + 31) / 32) * 4);
            int xorLength = checked(xorStride * frame.Height);
            int maskLength = checked(maskStride * frame.Height);
            Require(frame.Length == checked(40 + xorLength + maskLength), "DIB payload does not contain exact XOR pixels plus a DWORD-aligned AND mask");
            uint declaredImageLength = ReadU32(data, offset + 20);
            // BI_RGB permits zero, and ICO writers use either the XOR length or
            // the combined XOR/AND length. All three forms have fixed bounds here.
            Require(declaredImageLength == 0 || declaredImageLength == xorLength || declaredImageLength == xorLength + maskLength,
                "DIB biSizeImage does not match its actual pixel planes");

            byte[] alpha = new byte[frame.Width * frame.Height];
            int maskOffset = offset + 40 + xorLength;
            for (int y = 0; y < frame.Height; y++)
            {
                int storedRow = frame.Height - 1 - y;
                for (int x = 0; x < frame.Width; x++)
                {
                    byte opacity = data[offset + 40 + storedRow * xorStride + x * 4 + 3];
                    alpha[y * frame.Width + x] = opacity;
                    bool masked = (data[maskOffset + storedRow * maskStride + x / 8] & (0x80 >> (x % 8))) != 0;
                    if (opacity == 0) Require(masked, "fully transparent pixel is absent from the AND mask at " + x + "," + y);
                    if (opacity == 255) Require(!masked, "fully opaque pixel is erased by the AND mask at " + x + "," + y);
                }
            }
            ValidateAlphaCoverage(alpha, frame.Width, frame.Height, frame.Width + "px DIB");
        }

        private static void ValidatePng(byte[] data, IconFrame frame)
        {
            Require(frame.Width == 256 && frame.Height == 256 && frame.Length >= 57, "PNG frame has invalid dimensions or a truncated payload");
            for (int index = 0; index < PngSignature.Length; index++)
                Require(data[frame.Offset + index] == PngSignature[index], "256px frame does not have the PNG signature");
            int position = frame.Offset + PngSignature.Length;
            int end = frame.Offset + frame.Length;
            bool headerSeen = false, imageSeen = false, imageEnded = false, paletteSeen = false, endSeen = false;
            long imageDataBytes = 0;
            while (position < end)
            {
                Require(end - position >= 12, "PNG chunk header or CRC is truncated");
                uint unsignedLength = ReadU32Big(data, position);
                Require((long)position + 12 + unsignedLength <= end, "PNG chunk exceeds its payload range");
                int length = checked((int)unsignedLength);
                for (int index = 0; index < 4; index++)
                {
                    byte character = data[position + 4 + index];
                    Require((character >= 'A' && character <= 'Z') || (character >= 'a' && character <= 'z'), "PNG chunk type is not alphabetic");
                }
                Require((data[position + 6] & 32) == 0, "PNG chunk type reserved bit is set");
                string type = Encoding.ASCII.GetString(data, position + 4, 4);
                uint actualCrc = Crc32(data, position + 4, checked(length + 4));
                Require(actualCrc == ReadU32Big(data, position + 8 + length), "PNG " + type + " chunk CRC mismatch");
                if (!headerSeen) Require(type == "IHDR", "PNG must begin with IHDR");
                if (imageSeen && type != "IDAT") imageEnded = true;
                Require((data[position + 4] & 32) != 0 || type == "IHDR" || type == "PLTE" || type == "IDAT" || type == "IEND",
                    "PNG contains an unrecognized critical chunk: " + type);
                if (type == "IHDR")
                {
                    Require(!headerSeen && length == 13, "PNG IHDR is duplicated or has the wrong length");
                    Require(ReadU32Big(data, position + 8) == 256 && ReadU32Big(data, position + 12) == 256,
                        "PNG IHDR must declare 256x256 pixels");
                    Require(data[position + 16] == 8 && data[position + 17] == 6, "PNG must encode 8-bit RGBA (32bpp)");
                    Require(data[position + 18] == 0 && data[position + 19] == 0 && data[position + 20] <= 1,
                        "PNG IHDR compression, filter or interlace method is invalid");
                    headerSeen = true;
                }
                else if (type == "IDAT")
                {
                    Require(headerSeen && !imageEnded && !endSeen, "PNG image data is misplaced or split by other chunks");
                    imageSeen = true;
                    imageDataBytes += length;
                }
                else if (type == "PLTE")
                {
                    Require(!paletteSeen && !imageSeen && length > 0 && length <= 768 && length % 3 == 0,
                        "PNG optional palette is duplicated, misplaced or malformed");
                    paletteSeen = true;
                }
                else if (type == "tRNS")
                    Require(false, "RGBA PNG must use its alpha channel rather than a tRNS chunk");
                else if (type == "IEND")
                {
                    Require(length == 0 && imageSeen && imageDataBytes > 0, "PNG IEND appears before nonempty image data");
                    endSeen = true;
                    Require(position + 12 == end, "PNG has bytes after IEND");
                }
                position = checked(position + length + 12);
            }
            Require(headerSeen && imageSeen && endSeen && position == end, "PNG chunk sequence is incomplete");
            using (MemoryStream stream = new MemoryStream(data, frame.Offset, frame.Length, false))
            using (Image decoded = Image.FromStream(stream, true, true))
            {
                Require(decoded.Width == 256 && decoded.Height == 256, "decoded PNG has the wrong size");
                using (Bitmap bitmap = new Bitmap(decoded)) ValidateBitmapCoverage(bitmap, "256px PNG");
            }
        }

        private static void ValidateBitmapCoverage(Bitmap bitmap, string label)
        {
            byte[] alpha = new byte[bitmap.Width * bitmap.Height];
            for (int y = 0; y < bitmap.Height; y++)
                for (int x = 0; x < bitmap.Width; x++) alpha[y * bitmap.Width + x] = bitmap.GetPixel(x, y).A;
            ValidateAlphaCoverage(alpha, bitmap.Width, bitmap.Height, label);
        }

        private static byte[] SingleFrameIcon(byte[] original, IconFrame frame)
        {
            // Only the directory is reconstructed. The frame payload is copied
            // byte-for-byte from the real embedded icon, not regenerated or resized.
            using (MemoryStream stream = new MemoryStream(checked(22 + frame.Length)))
            using (BinaryWriter writer = new BinaryWriter(stream))
            {
                writer.Write((ushort)0);
                writer.Write((ushort)1);
                writer.Write((ushort)1);
                writer.Write((byte)(frame.Width == 256 ? 0 : frame.Width));
                writer.Write((byte)(frame.Height == 256 ? 0 : frame.Height));
                writer.Write((byte)0);
                writer.Write((byte)0);
                writer.Write((ushort)1);
                writer.Write((ushort)32);
                writer.Write((uint)frame.Length);
                writer.Write((uint)22);
                writer.Write(original, frame.Offset, frame.Length);
                writer.Flush();
                return stream.ToArray();
            }
        }

        private static void ValidateAlphaCoverage(byte[] alpha, int width, int height, string label)
        {
            Require(alpha[0] == 0 && alpha[width - 1] == 0 && alpha[(height - 1) * width] == 0 && alpha[height * width - 1] == 0,
                label + " must have transparent outer corners");
            int opaque = 0, transparent = 0, center = 0;
            int centerLeft = width / 4, centerRight = width - centerLeft;
            int centerTop = height / 4, centerBottom = height - centerTop;
            for (int y = 0; y < height; y++)
                for (int x = 0; x < width; x++)
                {
                    byte opacity = alpha[y * width + x];
                    if (opacity == 0) transparent++;
                    if (opacity >= 240) opaque++;
                    if (opacity >= 128 && x >= centerLeft && x < centerRight && y >= centerTop && y < centerBottom) center++;
                }
            // Low, shape-independent coverage floors catch blank/nearly invisible
            // frames while permitting different colors and optical-size artwork.
            int minimumOpaque = Math.Max(8, width * height / (width <= 32 ? 8 : 12));
            int minimumCenter = Math.Max(1, (centerRight - centerLeft) * (centerBottom - centerTop) / 16);
            Require(opaque >= minimumOpaque, label + " has too few sufficiently opaque pixels: " + opaque + " < " + minimumOpaque);
            Require(center >= minimumCenter, label + " has no meaningful central artwork");
            Require(transparent >= 4, label + " has no transparent background");
        }

        private static ushort ReadU16(byte[] data, int offset)
        {
            Require(offset >= 0 && (long)offset + 2 <= data.Length, "truncated 16-bit icon field");
            return (ushort)(data[offset] | data[offset + 1] << 8);
        }

        private static uint ReadU32(byte[] data, int offset)
        {
            Require(offset >= 0 && (long)offset + 4 <= data.Length, "truncated 32-bit icon field");
            return (uint)data[offset] | (uint)data[offset + 1] << 8 | (uint)data[offset + 2] << 16 | (uint)data[offset + 3] << 24;
        }

        private static int ReadI32(byte[] data, int offset)
        {
            return unchecked((int)ReadU32(data, offset));
        }

        private static uint ReadU32Big(byte[] data, int offset)
        {
            Require(offset >= 0 && (long)offset + 4 <= data.Length, "truncated PNG field");
            return (uint)data[offset] << 24 | (uint)data[offset + 1] << 16 | (uint)data[offset + 2] << 8 | data[offset + 3];
        }

        private static uint Crc32(byte[] data, int offset, int count)
        {
            uint crc = 0xffffffffU;
            for (int index = offset; index < offset + count; index++)
            {
                crc ^= data[index];
                for (int bit = 0; bit < 8; bit++) crc = (crc & 1U) == 0 ? crc >> 1 : (crc >> 1) ^ 0xedb88320U;
            }
            return crc ^ 0xffffffffU;
        }

        private sealed class IconFrame
        {
            internal readonly int Width, Height, Offset, Length;

            internal IconFrame(int width, int height, int offset, int length)
            {
                Width = width;
                Height = height;
                Offset = offset;
                Length = length;
            }
        }
    }
}
