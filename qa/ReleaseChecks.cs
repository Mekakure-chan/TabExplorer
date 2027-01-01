using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Drawing;
using System.Diagnostics;

namespace TabExplorer
{
    static partial class Check
    {
        static void CheckGifAndUpdate()
        {
            string folder = Directory.CreateDirectory(Path.Combine(root, "gif")).FullName;
            string gif = Path.Combine(folder, "Two.GIF");
            // Two 3x2 frames, solid red then green.
            File.WriteAllBytes(gif, new byte[] {
                71, 73, 70, 56, 57, 97, 3, 0, 2, 0, 129, 0,
                0, 255, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
                0, 33, 255, 11, 78, 69, 84, 83, 67, 65, 80, 69,
                50, 46, 48, 3, 1, 0, 0, 0, 33, 249, 4, 0,
                20, 0, 0, 0, 44, 0, 0, 0, 0, 3, 0, 2,
                0, 0, 8, 6, 0, 1, 8, 28, 24, 16, 0, 33,
                249, 4, 0, 20, 0, 0, 0, 44, 0, 0, 0, 0,
                3, 0, 2, 0, 129, 0, 255, 0, 0, 0, 0, 0,
                0, 0, 0, 0, 0, 8, 6, 0, 1, 8, 28, 24,
                16, 0, 59,
            });
            Assert(Entry.From(new FileInfo(gif)).Image && !Pictures.IsImageExtension(".gif.tmp"), "GIF in image list");
            Size size;
            using (var b = Pictures.ReadImage(gif, new Size(192,120), out size))
                Assert(size.Width == 3 && size.Height == 2 && b.GetPixel(1, 1).ToArgb() == Color.Red.ToArgb() &&
                    b.FrameDimensionsList.Length == 1, "animated GIF first frame only");
            Assert(MainWindow.ImageInputs(new[] { Entry.From(new FileInfo(gif)) }).Length == 0,
                "GIF does not enter enhancement queue");

            byte[] payload = Encoding.UTF8.GetBytes("test package");
            string digest = ReleaseUpdate.Hash(new MemoryStream(payload));
            string body = "{\"tag_name\":\"v3.10\",\"draft\":false,\"prerelease\":false,\"assets\":[{" +
                "\"name\":\"TabExplorer-3.10-win-x64.zip\",\"state\":\"uploaded\",\"size\":" + payload.Length +
                ",\"digest\":\"sha256:" + digest + "\",\"browser_download_url\":" +
                "\"https://github.com/Mekakure-chan/TabExplorer/releases/download/v3.10/TabExplorer-3.10-win-x64.zip\"}]}";
            Func<string,string,ReleaseUpdate> parse = (data, version) =>
                ReleaseUpdate.Parse(new MemoryStream(Encoding.UTF8.GetBytes(data)), version);
            var info = parse(body, "3.9");
            Assert(info.Number == "3.10" && parse(body, "3.10") == null && parse(body, "4.00") == null,
                "update compares numeric versions and excludes downgrades");
            foreach (string bad in new[] { body.Replace("false","true"), body.Replace("github.com","example.org"),
                body.Replace("sha256:","unknown:"), body.Replace("win-x64","win-x86"), body.Replace("v3.10","v3.10-beta") })
            {
                bool rejected = false;
                try { parse(bad, "3.9"); } catch (InvalidDataException) { rejected = true; }
                Assert(rejected, "nonstandard release refused");
            }
            info.Verify(new MemoryStream(payload));
            payload[0] ^= 1;
            bool invalid = false;
            try { info.Verify(new MemoryStream(payload)); } catch (InvalidDataException) { invalid = true; }
            Assert(invalid, "changed package refused before extraction");

            string dir = Directory.CreateDirectory(Path.Combine(root, "package")).FullName;
            string exe = Path.Combine(dir, "TabExplorer.exe");
            string notes = Path.Combine(dir, "使い方.md");
            string product = FileVersionInfo.GetVersionInfo(app).ProductVersion;
            using (var bytes = new MemoryStream())
            {
                using (var z = new ZipArchive(bytes, ZipArchiveMode.Create, true))
                    foreach (string name in UpdatePackage.Names())
                    {
                        string path = Path.Combine(dir, name.Replace('/', '\\'));
                        Directory.CreateDirectory(Path.GetDirectoryName(path));
                        File.WriteAllText(path, "old");
                        using (var stream = z.CreateEntry(name).Open())
                        {
                            var data = name == "TabExplorer.exe" ? File.ReadAllBytes(app) :
                                Encoding.UTF8.GetBytes(name == "使い方.md" ? "next" : "old");
                            stream.Write(data, 0, data.Length);
                        }
                    }
                bytes.Position = 0;
                using (var plan = UpdatePackage.Prepare(bytes, exe, product, CancellationToken.None))
                using (File.OpenRead(exe))
                {
                    bool blocked = false;
                    try { plan.Apply(); } catch (IOException) { blocked = true; }
                    Assert(blocked && File.ReadAllText(notes) == "old" && File.ReadAllText(exe) == "old",
                        "locked executable rolls back earlier changes");
                }
                bytes.Position = 0;
                bool stopped = false;
                try { using (UpdatePackage.Prepare(bytes, exe, product, new CancellationToken(true))) { } }
                catch (OperationCanceledException) { stopped = true; }
                Assert(stopped && !Directory.GetDirectories(dir, ".update-*").Any(), "cancel leaves no staging folder");
                bytes.Position = 0;
                using (var plan = UpdatePackage.Prepare(bytes, exe, product, CancellationToken.None))
                {
                    plan.Apply();
                    Assert(File.ReadAllText(Path.Combine(plan.Backup, "TabExplorer.exe")) == "old" &&
                        File.ReadAllText(Path.Combine(plan.Backup, "使い方.md")) == "old" &&
                        File.ReadAllText(notes) == "next" && File.ReadAllBytes(app).SequenceEqual(File.ReadAllBytes(exe)),
                        "replace changed files and keep exact backups");
                }
                using (var z = new ZipArchive(bytes, ZipArchiveMode.Update, true))
                    z.CreateEntry("../unexpected.txt");
                bytes.Position = 0;
                bool extra = false;
                try { using (UpdatePackage.Prepare(bytes, exe, product, CancellationToken.None)) { } }
                catch (InvalidDataException) { extra = true; }
                Assert(extra && !File.Exists(Path.Combine(root, "unexpected.txt")), "unexpected package path refused");
            }
        }
    }
}
