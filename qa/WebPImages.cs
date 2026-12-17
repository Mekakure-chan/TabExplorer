using System;
using System.Drawing;
using System.IO;
using System.Threading;

namespace TabExplorer
{
    static partial class Check
    {
        // Tiny fixtures generated with cwebp / img2webp 1.6.0. The test
        // does not need either encoder or a WebP extension installed.
        static void CheckWebP()
        {
            var dir = Directory.CreateDirectory(Path.Combine(root, "webp")).FullName;
            string photo = Path.Combine(dir, "2.WEBP"), alpha = Path.Combine(dir, "3.WebP"),
                animated = Path.Combine(dir, "4.webp"), broken = Path.Combine(dir, "1.webp");
            File.WriteAllBytes(photo, Convert.FromBase64String("UklGRloAAABXRUJQVlA4IE4AAADwBACdASp4ADwAPlEokkajoqGhIQgAcAoJaQB2APwAABLxvNbX06dOnTp06dOnRwAA/vIiX//5glfkG7UP//0KH9Ch/Qof/QSAAAAAAAA="));
            File.WriteAllBytes(alpha, Convert.FromBase64String("UklGRi4AAABXRUJQVlA4TCIAAAAvd8AOEA8wY5Mw7wMY8DDTtk2k8uc0ZgaxJ6L/UR1g1dMB"));
            File.WriteAllBytes(animated, Convert.FromBase64String("UklGRpAAAABXRUJQVlA4WAoAAAACAAAAdwAAOwAAQU5JTQYAAAD/////AABBTk1GLgAAAAAAAAAAAHcAADsAACwBAAJWUDhMFQAAAC93wA4ABxD9j/4HgITw/74S0f9UEABBTk1GLgAAAAAAAAAAAHcAADsAACwBAABWUDhMFQAAAC93wA4AB9D/iP4HgITw/74S0f9UEAA="));
            File.WriteAllText(broken, "invalid webp");
            Assert(Entry.From(new FileInfo(photo)).Image && Entry.From(new FileInfo(alpha)).Image &&
                !Pictures.IsImageExtension(".webp.tmp"), "WebP in file lists regardless of extension case");
            Assert(Pictures.ReadDimensions(photo) == new Size(120,60) && Pictures.ReadDimensions(alpha) == new Size(120,60) &&
                   Pictures.ReadDimensions(animated) == new Size(120,60), "WebP focus dimensions for lossy, lossless and animated headers");
            Size bounds = new Size(80, 80), content;
            using (var thumb = Pictures.ReadThumbnail(photo, bounds, out content))
            {
                var red = thumb.GetPixel(40,40);
                Assert(content == new Size(80,40) && red.R > 240 && red.B < 12 && thumb.GetPixel(20,3).A == 0,
                    "lossy WebP scaled, centered and correct color channels");
            }
            using (var sample = Pictures.ReadImage(alpha, bounds, out content))
            {
                var center = sample.GetPixel(40,20);
                Assert(content == new Size(120,60) && sample.GetPixel(2,10).A == 0 && center.A == 128 &&
                       center.B > 224 && center.R < 16, "lossless WebP transparent and semitransparent pixels");
            }
            using (var image = Pictures.ReadImage(animated, bounds, out content))
                Assert(content == new Size(120,60) && image.Size == new Size(80,40) &&
                       image.GetPixel(30,20).R > 240, "animated WebP first frame and original canvas");
            using (var cover = Pictures.ReadCover(dir, new Size(192,120), Pane.FileNames, CancellationToken.None, out content))
                Assert(cover != null && cover.GetPixel(96,60).R > 240 && cover.GetPixel(96,60).G < 12,
                    "WebP folder cover skips broken first file");
            var truncated = File.ReadAllBytes(alpha);
            Array.Resize(ref truncated, truncated.Length - 1);
            File.WriteAllBytes(broken, truncated);
            Assert(Pictures.ReadDimensions(broken).IsEmpty, "incomplete WebP has no resolution");
            bool rejected = false;
            try { using (Pictures.Read(broken)) { } } catch (IOException) { rejected = true; }
            Assert(rejected, "incomplete WebP rejected");
            using (File.Open(photo, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                Assert(true, "WebP source unlocked after reading");
        }
    }
}