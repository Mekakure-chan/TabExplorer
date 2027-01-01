using System;
using System.IO;
using System.Collections.Generic;
using System.Threading;
using System.Drawing;
using System.Drawing.Imaging;
using System.Windows.Forms;
using System.Windows.Media.Imaging;

namespace TabExplorer
{
    static class Pictures
    {
        internal static bool IsImageExtension(string ext)
        {
            switch (ext.ToLowerInvariant())
            {
                case ".jpg": case ".jpeg": case ".png": case ".gif": case ".webp": return true;
                default: return false;
            }
        }
        public const int Width = 192, Height = 120;
        public const int CachePixelsPerPane = 96 * 128 * 100;
        internal static int ThumbnailCapacity(Size tile, Size viewport, int pitch, int rowHeight)
        {
            int budget = CachePixelsPerPane / (tile.Width * tile.Height);
            if (pitch <= 0 || rowHeight <= 0) return budget;
            int columns = Math.Max(1, viewport.Width / pitch);
            int rows = (viewport.Height + rowHeight - 1) / rowHeight + 1;
            return Math.Max(budget, columns * rows);
        }
        public static Size TileSize(int setting, bool square = false)
        {
            if (setting == 0) return new Size(80, square ? 80 : 64);
            if (setting == 2) return new Size(256, square ? 256 : 160);
            return new Size(Width, square ? Width : Height);
        }
        public static Bitmap Icon(bool folder, int w, int h)
        {
            var b = new Bitmap(w, h);
            using (var g = Graphics.FromImage(b))
            {
                // One silhouette at every DPI. Leave a little breathing room on large thumbnail tiles.
                float side = Math.Min(w, h);
                if (side > 40) side *= 0.72f;
                g.TranslateTransform((w - side) / 2f, (h - side) / 2f);
                g.ScaleTransform(side / 24f, side / 24f);
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                var outline = folder ? Color.FromArgb(145, 94, 40) : Color.FromArgb(82, 108, 118);
                using (var stroke = new Pen(outline, 1.35f))
                using (var back = new SolidBrush(folder ? Color.FromArgb(207, 154, 76) : Color.FromArgb(245, 249, 249)))
                using (var front = new SolidBrush(folder ? Color.FromArgb(255, 211, 99) : Color.FromArgb(194, 216, 218)))
                {
                    stroke.LineJoin = System.Drawing.Drawing2D.LineJoin.Round;
                    var body = folder ? new Point[] { new Point(2,5), new Point(9,5), new Point(12,8),
                        new Point(21,8), new Point(21,19), new Point(2,19) } :
                        new Point[] { new Point(5,2), new Point(14,2), new Point(20,8), new Point(20,22), new Point(5,22) };
                    g.FillPolygon(back, body);
                    g.DrawPolygon(stroke, body);
                    var detail = folder ? new Point[] { new Point(2,10), new Point(22,10), new Point(20,20), new Point(3,20) } :
                        new Point[] { new Point(14,2), new Point(20,8), new Point(14,8) };
                    g.FillPolygon(front, detail);
                    g.DrawPolygon(stroke, detail);
                    if (!folder)
                    {
                        g.DrawLine(stroke, 8, 13, 17, 13);
                        g.DrawLine(stroke, 8, 16, 14, 16);
                    }
                }
            }
            return b;
        }
        public static ImageList Icons(int w, int h)
        {
            var images = new ImageList { ImageSize = new Size(w, h), ColorDepth = ColorDepth.Depth32Bit };
            var handle = images.Handle;
            using (var folder = Icon(true, w, h)) images.Images.Add(folder);
            using (var file = Icon(false, w, h)) images.Images.Add(file);
            if (w <= 64)
            {
                using (var photo = new Bitmap(w, h))
                using (var g = Graphics.FromImage(photo))
                {
                    g.ScaleTransform(w / 24f, h / 24f);
                    g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                    g.FillRectangle(Brushes.AliceBlue, 2, 4, 20, 16);
                    g.FillEllipse(Brushes.Orange, 5, 6, 4, 4);
                    g.FillPolygon(Brushes.SteelBlue, new[] {new Point(3,18),new Point(9,12),
                        new Point(12,15),new Point(17,9),new Point(21,15),new Point(21,19),new Point(3,19)});
                    g.DrawRectangle(Pens.SlateGray, 2, 4, 20, 16);
                    images.Images.Add(photo);
                }
            }
            return images;
        }
        public static Bitmap Read(string path)
        {
            return ReadThumbnail(path, TileSize(1));
        }
        public static Bitmap ReadThumbnail(string path, Size tile)
        {
            Size content;
            return ReadThumbnail(path, tile, out content);
        }
        public static Bitmap ReadThumbnail(string path, Size tile, out Size content)
        {
            Size originalSize;
            using (var image = ReadImage(path, tile, out originalSize))
                return Center(image, tile, out content);
        }
        internal static Bitmap Center(Bitmap image, Size tile, out Size content)
        {
            content = image.Size;
            var output = new Bitmap(tile.Width, tile.Height);
            using (var g = Graphics.FromImage(output))
                g.DrawImageUnscaled(image, (tile.Width - image.Width) / 2, (tile.Height - image.Height) / 2);
            return output;
        }
        // Only the visible folders are requested. Keep a few names for a corrupt
        // first file, not a list of every file in the folder or a recursive watcher.
        internal const int CoverLimit = 12;
        internal static List<string> CoverNames(string path, IComparer<string> order, CancellationToken token)
        {
            const FileAttributes skip = FileAttributes.Hidden | FileAttributes.System |
                FileAttributes.ReparsePoint | FileAttributes.Offline;
            var names = new List<string>(CoverLimit + 1);
            foreach (var f in new DirectoryInfo(path).EnumerateFiles())
            {
                token.ThrowIfCancellationRequested();
                if ((f.Attributes & skip) != 0) continue;
                if (!IsImageExtension(f.Extension)) continue;
                int at = names.Count;
                while (at > 0 && order.Compare(f.Name, names[at - 1]) < 0) at--;
                if (at < CoverLimit)
                {
                    names.Insert(at, f.Name);
                    if (names.Count > CoverLimit) names.RemoveAt(CoverLimit);
                }
            }
            return names;
        }
        public static Bitmap ReadCover(string path, Size tile, IComparer<string> order,
                                       CancellationToken token, out Size content,
                                       List<string> names = null, Func<string, Size, Bitmap> loader = null)
        {
            content = Size.Empty;
            if (tile.Width < 32 || tile.Height < 32) return null;
            if (names == null)
            {
                if ((File.GetAttributes(path) & (FileAttributes.Hidden | FileAttributes.System |
                    FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0) return null;
                names = CoverNames(path, order, token);
            }
            int h = tile.Height - 4, w = Math.Min(tile.Width - 6, h * 3 / 2);
            int inset = Math.Max(3, h / 19);
            int lip = Math.Max(5, h / 9);
            var inner = new Size(w - 2 * inset, h - lip - 2 * inset);
            foreach (string name in names)
            {
                token.ThrowIfCancellationRequested();
                Size original;
                Bitmap picture;
                try { picture = loader == null ? ReadImage(Path.Combine(path, name), inner, out original)
                                               : loader(Path.Combine(path, name), inner); }
                catch (IOException) { continue; }
                catch (UnauthorizedAccessException) { continue; }
                catch (NotSupportedException) { continue; }
                catch (FileFormatException) { continue; }
                catch (ArgumentException) { continue; }
                catch (System.Runtime.InteropServices.COMException) { continue; }
                using (picture)
                {
                    token.ThrowIfCancellationRequested();
                    var result = new Bitmap(tile.Width, tile.Height);
                    try
                    {
                        using (var g = Graphics.FromImage(result))
                        {
                            Color back = Color.FromArgb(236, 167, 47), front = Color.FromArgb(255, 209, 100);
                            int x = (tile.Width - w) / 2, y = (tile.Height - h) / 2;
                            int r = Math.Max(2, h / 19);
                            Chrome.Fill(g, new Rectangle(x, y, w * 2 / 5, 2 * lip), back, r);
                            Chrome.Fill(g, new Rectangle(x, y + lip - 2, w, h - lip + 2), back, r);
                            Chrome.Fill(g, new Rectangle(x, y + lip, w, h - lip - 1), front, r);
                            int left = x + (w - picture.Width) / 2;
                            int top = y + lip + (h - lip - picture.Height) / 2;
                            g.FillRectangle(Brushes.White, left - 2, top - 2, picture.Width + 4, picture.Height + 4);
                            g.DrawImageUnscaled(picture, left, top);
                        }
                        content = new Size(w, h);
                        return result;
                    }
                    catch { result.Dispose(); throw; }
                }
            }
            return null;
        }
        static int Orientation(BitmapFrame frame)
        {
            try
            {
                var metadata = frame.Metadata as BitmapMetadata;
                object value = metadata == null ? null : metadata.GetQuery("/app1/ifd/{ushort=274}");
                return value is ushort ? (ushort)value : 1;
            }
            catch (NotSupportedException) { return 1; }
            catch (System.Runtime.InteropServices.COMException) { return 1; }
            catch (ArgumentException) { return 1; }
            catch (FileFormatException) { return 1; }
        }
        static readonly RotateFlipType[] transforms = {
            RotateFlipType.RotateNoneFlipNone, RotateFlipType.RotateNoneFlipNone,
            RotateFlipType.RotateNoneFlipX, RotateFlipType.Rotate180FlipNone,
            RotateFlipType.RotateNoneFlipY, RotateFlipType.Rotate90FlipX,
            RotateFlipType.Rotate90FlipNone, RotateFlipType.Rotate270FlipX, RotateFlipType.Rotate270FlipNone
        };
        // Inspect only metadata. Do not create pixel buffers or add full images to the thumbnail cache.
        internal static Size ReadDimensions(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (String.Equals(Path.GetExtension(path), ".webp", StringComparison.OrdinalIgnoreCase))
                    return WebP.HeaderSize(stream);
                var frame = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                int w = frame.PixelWidth, h = frame.PixelHeight;
                if (w <= 0 || h <= 0) return Size.Empty;
                int rotation = frame.Decoder is JpegBitmapDecoder ? Orientation(frame) : 1;
                return rotation >= 5 && rotation <= 8 ? new Size(h, w) : new Size(w, h);
            }
        }
        public static Bitmap ReadImage(string path, Size bounds, out Size originalSize)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
                                               FileShare.ReadWrite | FileShare.Delete))
            {
                if (String.Equals(Path.GetExtension(path), ".webp", StringComparison.OrdinalIgnoreCase))
                    return WebP.Read(stream, bounds, out originalSize);
                var frame =
                    BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                int w = frame.PixelWidth, h = frame.PixelHeight;
                if (w < 1 || h < 1)
                    throw new InvalidDataException("画像サイズを読み取れません。");
                bool jpeg = frame.Decoder is JpegBitmapDecoder;
                int orientation = jpeg ? Orientation(frame) : 1;
                bool swap = orientation >= 5 && orientation <= 8;
                originalSize = swap ? new Size(h, w) : new Size(w, h);
                double scale = Math.Min(1, Math.Min((double)(swap ? bounds.Height : bounds.Width) / w,
                                                    (double)(swap ? bounds.Width : bounds.Height) / h));
                stream.Position = 0;
                // BitmapImage uses frame zero. Copy pixels into a static bitmap;
                // never retain an animation decoder or a file handle in the list.
                var source = new BitmapImage();
                source.BeginInit();
                source.StreamSource = stream;
                source.DecodePixelWidth = Math.Max(1, (int)Math.Round(w * scale));
                source.DecodePixelHeight = Math.Max(1, (int)Math.Round(h * scale));
                source.CacheOption = BitmapCacheOption.OnLoad;
                source.EndInit();
                var pixels =
                    new FormatConvertedBitmap(source, System.Windows.Media.PixelFormats.Pbgra32, null, 0);
                var small = new Bitmap(pixels.PixelWidth, pixels.PixelHeight, PixelFormat.Format32bppPArgb);
                try
                {
                    var data = small.LockBits(new Rectangle(0, 0, small.Width, small.Height),
                                              ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                    try
                    {
                        pixels.CopyPixels(System.Windows.Int32Rect.Empty, data.Scan0,
                                          data.Stride * small.Height, data.Stride);
                    }
                    finally
                    {
                        small.UnlockBits(data);
                    }
                    if (orientation > 1 && orientation < transforms.Length)
                        small.RotateFlip(transforms[orientation]);
                    return small;
                }
                catch { small.Dispose(); throw; }
            }
        }
    }
}
