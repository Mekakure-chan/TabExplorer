using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace TabExplorer
{
    internal static class WebP
    {
        const string Library = "TabWebP.dll";
        const int MaxInput = 128 * 1024 * 1024;

        [DefaultDllImportSearchPaths(DllImportSearchPath.ApplicationDirectory | DllImportSearchPath.System32)]
        [DllImport(Library, CallingConvention=CallingConvention.Cdecl, ExactSpelling=true)]
        static extern int WebPDimensions([In] byte[] input, int length, out int width, out int height);

        [DefaultDllImportSearchPaths(DllImportSearchPath.ApplicationDirectory | DllImportSearchPath.System32)]
        [DllImport(Library, CallingConvention=CallingConvention.Cdecl, ExactSpelling=true)]
        static extern int WebPRender([In] byte[] input, int length, IntPtr pixels, int stride, int width, int height);

        // Read only through the first complete animation frame, even on a long clip.
        // The decoder validates the actual bitstream. Do not allocate from a chunk size alone.
        static byte[] ReadData(FileStream stream)
        {
            long length = stream.Length;
            var reader = new BinaryReader(stream);
            if (length < 20 || reader.ReadUInt32() != 0x46464952) throw new IOException("WebP ヘッダーが不正です。");
            long end = 8L + reader.ReadUInt32();
            if (reader.ReadUInt32() != 0x50424557 || end < 20 || end > length)
                throw new IOException("WebP ファイルが不完全です。");
            long needed = end;
            const uint VP8X = 0x58385056, ANMF = 0x464D4E41;
            if (reader.ReadUInt32() == VP8X && reader.ReadUInt32() == 10 && (reader.ReadByte() & 2) != 0)
            {
                long offset = 30;
                for (int i = 0; i < 256 && offset <= end - 8 && offset < MaxInput; i++)
                {
                    stream.Position = offset;
                    uint tag = reader.ReadUInt32(), size = reader.ReadUInt32();
                    offset += 8L + size + (size & 1);
                    if (offset > end) throw new IOException("WebP フレームが不完全です。");
                    if (tag == ANMF) { needed = offset; break; }
                }
            }
            if (needed > MaxInput) throw new IOException("WebP の読み込みサイズが上限を超えました。");
            stream.Position = 0;
            var data = reader.ReadBytes((int)needed);
            if (data.Length != needed) throw new EndOfStreamException();
            return data;
        }

        internal static Size HeaderSize(FileStream stream)
        {
            byte[] header = new BinaryReader(stream).ReadBytes(64);
            int width, height;
            if (header.Length < 20 || BitConverter.ToUInt32(header, 4) + 8L > stream.Length) return Size.Empty;
            return WebPDimensions(header, header.Length, out width, out height) != 0
                ? new Size(width, height) : Size.Empty;
        }

        internal static Bitmap Read(FileStream stream, Size bounds, out Size original)
        {
            var input = ReadData(stream);
            int width, height;
            if (WebPDimensions(input, input.Length, out width, out height) == 0)
                throw new IOException("WebP のサイズを読み取れません。");
            original = new Size(width, height);
            double scale = Math.Min(1, Math.Min((double)bounds.Width / width, (double)bounds.Height / height));
            var result = new Bitmap(Math.Max(1, (int)Math.Round(width * scale)),
                                    Math.Max(1, (int)Math.Round(height * scale)), PixelFormat.Format32bppPArgb);
            try
            {
                var bits = result.LockBits(new Rectangle(Point.Empty, result.Size),
                    ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                try
                {
                    if (WebPRender(input, input.Length, bits.Scan0, bits.Stride, result.Width, result.Height) == 0)
                        throw new IOException("WebP をデコードできません。");
                }
                finally { result.UnlockBits(bits); }
                return result;
            }
            catch { result.Dispose(); throw; }
        }
    }
}