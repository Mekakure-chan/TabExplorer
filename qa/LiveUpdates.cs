using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TabExplorer
{
    static partial class Check
    {
        static byte[] SolidPng(Color color)
        {
            using (var image = new Bitmap(80, 80))
            using (var graphics = Graphics.FromImage(image))
            using (var bytes = new MemoryStream())
            {
                graphics.Clear(color);
                image.Save(bytes, ImageFormat.Png);
                return bytes.ToArray();
            }
        }

        static bool InspectTileColor(Pane pane, string name, Color wanted)
        {
            int row = RowNamed(pane, name);
            if (row < 0) return false;
            // Thumbnails are decoded on demand. Smaller QA desktops show one column at this size.
            if (!pane.List.ClientRectangle.IntersectsWith(pane.List.GetItemRect(row)))
                pane.List.EnsureVisible(row);
            var images = pane.List.LargeImageList;
            int slot = pane.List.Items[row].ImageIndex;
            if (slot < 2) return false;
            using (var tile = (Bitmap)images.Images[slot])
                return tile.GetPixel(tile.Width / 2, tile.Height / 2).ToArgb() == wanted.ToArgb();
        }

        static async Task CheckFolderPictures(MainWindow window)
        {
            var pane = window.Panes[3];
            var original = pane.Tab;
            string dir = Directory.CreateDirectory(Path.Combine(root, "folder-covers")).FullName;
            string a = Directory.CreateDirectory(Path.Combine(dir, "album")).FullName;
            string b = Directory.CreateDirectory(Path.Combine(dir, "empty", "nested")).FullName;
            File.WriteAllBytes(Path.Combine(a, "10.png"), SolidPng(Color.Red));
            File.WriteAllBytes(Path.Combine(a, "2.PNG"), SolidPng(Color.Green));
            File.WriteAllBytes(Path.Combine(a, "1.jpg"), new byte[]{1,2,3});
            string hidden = Path.Combine(a, "0.png");
            File.WriteAllBytes(hidden, SolidPng(Color.Blue));
            File.SetAttributes(hidden, FileAttributes.Hidden);
            File.WriteAllBytes(Path.Combine(b, "1.png"), SolidPng(Color.Red));
            Directory.SetLastWriteTimeUtc(a, DateTime.UtcNow.Date.AddDays(-1));
            pane.AddTab(dir, false);
            pane.SetView(true);
            await Until(() => pane.List.VirtualListSize == 2, 5000, "two picture folders");
            await Until(() => InspectTileColor(pane, "album", Color.Green), 6000,
                "folder cover uses natural order and skips hidden and damaged files");
            var misses = (HashSet<string>)typeof(Pane).GetField("failed", BindingFlags.Instance |
                BindingFlags.NonPublic).GetValue(pane);
            pane.List.EnsureVisible(1);
            await Until(() => pane.List.Items[1].ImageIndex == 0 &&
                misses.Any(k => k.StartsWith(Path.Combine(dir, "empty") + "|")), 5000, "no recursive folder covers");
            pane.List.SelectedIndices.Add(0);
            Assert(pane.SelectedImageCount() == 0 && pane.Selection().SequenceEqual(new[]{a}),
                   "folder cover remains a folder for preview and selection");
            DateTime stamp = Directory.GetLastWriteTimeUtc(a);
            var album = pane.Tab;
            pane.AddTab(b, false);
            await Until(() => pane.List.VirtualListSize == 1, 5000, "switch away from cover tab");
            var other = pane.Tab;
            File.WriteAllBytes(Path.Combine(a, "2.PNG"), SolidPng(Color.Gold));
            Directory.SetLastWriteTimeUtc(a, stamp);
            pane.SelectTab(album);
            await Until(() => pane.List.VirtualListSize == 2 && InspectTileColor(pane, "album", Color.Gold),
                6000, "cover refreshed on returning to a tab with unchanged folder timestamp");
            pane.CloseTab(other);
            window.LayoutMode(1);
            File.WriteAllBytes(Path.Combine(a, "2.PNG"), SolidPng(Color.Blue));
            Directory.SetLastWriteTimeUtc(a, stamp);
            window.LayoutMode(4);
            await Until(() => pane.List.VirtualListSize == 2 && InspectTileColor(pane, "album", Color.Blue),
                6000, "cover refreshed after changing a photo while pane was hidden");
            Assert(pane.Selection().SequenceEqual(new[]{a}), "hidden folder selection restored");
            File.Delete(Path.Combine(a, "2.PNG"));
            pane.RefreshFolder();
            await Until(() => InspectTileColor(pane, "album", Color.Red), 6000, "refresh picks next folder image");
            var tab = pane.Tab;
            pane.SelectTab(original);
            pane.CloseTab(tab);
        }

        static async Task CheckWritingStatus(MainWindow window, Pane pane, string dir)
        {
            string video = Path.Combine(dir, "video.mp4.crdownload");
            File.WriteAllBytes(video, new byte[1024]);
            // Thumbnail captions can be elided. The tooltip retains the complete name.
            Func<ListViewItem> videoRow = () => Enumerable.Range(0, pane.List.VirtualListSize).Select(i => pane.List.Items[i]).FirstOrDefault(row =>
                row.Text == Path.GetFileName(video) || row.ToolTipText.Split('\n')[0] == Path.GetFileName(video));
            await Until(() => videoRow() != null, 5000, "download started");
            pane.FocusFiles();
            pane.List.SelectedIndices.Clear();
            var image = pane.List.Items[RowNamed(pane, "paint.png")];
            image.Selected = image.Focused = true;
            var footer = window.Controls.OfType<Label>().Single();
            await Until(() => pane.FocusedImage() != null && pane.FocusedImage().Pixels == new Size(80,80),
                        5000, "focused image dimensions available");
            await Until(() => footer.Text.Contains("80 × 80 px"), 5000, "resolution shown before writes");
            const int GetSelectionMark = 0x1042, SetSelectionMark = 0x1043;
            int mark = videoRow().Index;
            SendMessage(pane.List.Handle, SetSelectionMark, IntPtr.Zero, (IntPtr)mark);
            int width = footer.Width;
            bool shrank = false, loading = false, lostSize = false;
            EventHandler resized = (s,e) => shrank |= footer.Width < width;
            EventHandler status = (s,e) => loading |= pane.Status.Text.Contains("読み込み中");
            EventHandler summary = (s,e) => {
                if (!footer.Text.Contains("80 × 80 px"))
                {
                    Console.WriteLine("Unexpected status during write: " + footer.Text);
                    lostSize = true;
                }
            };
            footer.SizeChanged += resized;
            pane.Status.TextChanged += status;
            footer.TextChanged += summary;
            try
            {
                for (int i = 1; i <= 2; ++i)
                {
                    using (var stream = File.Open(video, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                        stream.Write(new byte[1024], 0, 1024);
                    long expected = 1024 * (i + 1);
                    await Until(() => pane.TransferListing.Any(row => row.Path == video && row.Size == expected),
                                5000, "download size updated");
                    Assert((int)SendMessage(pane.List.Handle, GetSelectionMark, IntPtr.Zero, IntPtr.Zero) == mark,
                           "unrelated write retains the Shift selection anchor independently of focus");
                    Assert(pane.FocusedImage() != null && pane.FocusedImage().Pixels == new Size(80,80),
                           "unrelated writes retain focused image dimensions");
                }
                Assert(!lostSize && footer.Text.Contains("80 × 80 px"), "resolution never disappears during writes");
                footer.TextChanged -= summary;
                string earlier = Path.Combine(dir, "000-first.mp4");
                File.WriteAllBytes(earlier, new byte[32]);
                await Until(() => videoRow() != null && videoRow().Index > mark, 5000, "earlier row inserted");
                Assert((int)SendMessage(pane.List.Handle, GetSelectionMark, IntPtr.Zero, IntPtr.Zero) == videoRow().Index,
                       "Shift selection anchor follows its file across insertion");
                Assert(pane.Selection().SequenceEqual(new[]{Path.Combine(dir, "paint.png")}),
                       "insertion preserves selected file independently of Shift anchor");
                pane.List.SelectedIndices.Clear();
                var item = videoRow();
                item.Selected = item.Focused = true;
                File.WriteAllBytes(video, new byte[4096]);
                await Until(() => pane.Status.Text.Contains("4 KB"), 5000, "selected download size updated");
                Assert(!loading && !shrank && footer.Width == width, "no loading flash or footer collapse on watcher refresh");
            }
            finally
            {
                footer.SizeChanged -= resized;
                pane.Status.TextChanged -= status;
                footer.TextChanged -= summary;
            }
        }

        static async Task CheckRemovalNavigation(Pane pane, string dir)
        {
            pane.SetView(false);
            pane.Filter("*.txt");
            pane.SortRows(0, true);
            pane.FocusFiles();
            string removed = Path.Combine(dir, "step2.txt");
            string following = Path.Combine(dir, "step1.txt");
            File.WriteAllText(following, "next");
            File.WriteAllText(removed, "delete");
            File.WriteAllText(Path.Combine(dir, "step3.txt"), "previous");
            File.WriteAllText(Path.Combine(dir, "step15.png"), "filtered out");
            await Until(() => RowNamed(pane, "step2.txt") == 1 && RowNamed(pane, "step1.txt") == 2,
                        5000, "filtered descending rows ready");
            pane.List.SelectedIndices.Clear();
            pane.List.Items[1].Selected = pane.List.Items[1].Focused = true;
            File.Delete(removed);
            await Until(() => RowNamed(pane, "step2.txt") < 0 && RowNamed(pane, "step1.txt") == 1,
                        5000, "selected file removed");
            Assert(pane.Selection().Length == 0, "removal does not arm another Delete");
            File.WriteAllText(Path.Combine(dir, "step4.txt"), "insert before pressing Down");
            await Until(() => RowNamed(pane, "step1.txt") == 2, 5000, "neighbour shifted by insertion");
            await pane.ReloadAsync(true, false);
            Assert(pane.Selection().Length == 0, "refresh after removal never selects a new delete target");
            SendMessage(pane.List.Handle, 0x0100, (IntPtr)Keys.Down, IntPtr.Zero);
            Assert(pane.Selection().SequenceEqual(new[]{following}) && pane.List.FocusedItem.Index == 2,
                   "Down follows the visible neighbour after deletion and insertion");
            SendMessage(pane.List.Handle, 0x0100, (IntPtr)Keys.Down, IntPtr.Zero);
            Assert(pane.Selection().SequenceEqual(new[]{Path.Combine(dir, "marker.txt")}),
                   "second Down continues normal navigation");
        }

        static async Task CheckLiveUpdates(MainWindow window)
        {
            var pane = window.Panes[2];
            var original = pane.Tab;
            string dir = Directory.CreateDirectory(Path.Combine(root, "live-updates")).FullName;
            string img = Path.Combine(dir, "paint.png"), locked = Path.Combine(dir, "locked.png");
            string marker = Path.Combine(dir, "marker.txt");
            byte[] red = SolidPng(Color.Red), blue = SolidPng(Color.Blue);
            int length = Math.Max(red.Length, blue.Length);
            Array.Resize(ref red, length);
            Array.Resize(ref blue, length);
            File.WriteAllBytes(img, red);
            File.WriteAllBytes(locked, blue);
            File.WriteAllText(marker, "marker");
            var stamp = File.GetLastWriteTimeUtc(img);
            var failures = new List<string>();
            Func<Func<bool>, string, Task> check = async (condition, label) => {
                var clock = Stopwatch.StartNew();
                while (!condition() && clock.ElapsedMilliseconds < 3200) await Task.Delay(50);
                if (condition()) Assert(true, label);
                else { failures.Add(label); Console.WriteLine("FAIL " + label); }
            };
            using (File.Open(locked, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                pane.AddTab(dir, false);
                pane.SetView(true);
                var failed = (HashSet<string>)typeof(Pane).GetField("failed", BindingFlags.Instance |
                    BindingFlags.NonPublic).GetValue(pane);
                await Until(() => failed.Any(k => k.StartsWith(locked + "|")), 7000, "locked first tile");
                await Until(() => InspectTileColor(pane, "paint.png", Color.Red), 7000, "initial red tile");
            }
            Command(window, Keys.F5);
            await check(() => InspectTileColor(pane, "locked.png", Color.Blue), "F5 retries previously locked image");
            pane.List.Items[RowNamed(pane, "paint.png")].Selected = true;
            pane.List.Items[RowNamed(pane, "paint.png")].Focused = true;
            File.WriteAllBytes(img, blue);
            File.SetLastWriteTimeUtc(img, stamp);
            await check(() => InspectTileColor(pane, "paint.png", Color.Blue), "same-length timestamp-preserving overwrite updates visible pixels");
            using (File.Open(locked, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                File.SetAttributes(marker, FileAttributes.Hidden);
                await check(() => RowNamed(pane, "marker.txt") < 0, "hidden attribute removes row without F5");
                File.SetAttributes(marker, FileAttributes.Normal);
                await check(() => RowNamed(pane, "marker.txt") >= 0, "clearing hidden attribute restores row");
                Assert(InspectTileColor(pane, "locked.png", Color.Blue), "unrelated changes reuse existing thumbnail pixels");
            }
            int slots = pane.List.LargeImageList.Images.Count;
            for (int i = 0; i < 3; i++)
            {
                Command(window, Keys.F5);
                await Until(() => InspectTileColor(pane, "locked.png", Color.Blue) && InspectTileColor(pane, "paint.png", Color.Blue),
                            5000, "repeat refresh");
            }
            Assert(pane.List.LargeImageList.Images.Count == slots, "refresh reuses thumbnail slots");
            var current = pane.Tab;
            for (int i = 0; i < 5; i++) { pane.SelectTab(original); pane.SelectTab(current); }
            File.WriteAllText(Path.Combine(dir, "new.txt"), "after switching");
            await Until(() => RowNamed(pane, "new.txt") >= 0 && pane.List.VirtualListSize == 4, 6000, "watch new tab after rapid switches");
            Assert(pane.Selection().SequenceEqual(new[]{img}) && pane.List.FocusedItem.Text == "paint.png",
                   "selected image survives changes and rapid tab switches");
            string moved = Path.Combine(root, "live-updates-moved");
            Directory.Move(dir, moved);
            await check(() => pane.List.VirtualListSize == 0 && pane.Status.Text.StartsWith("開けません"),
                        "moving the open directory clears obsolete entries");
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(img, red);
            File.SetLastWriteTimeUtc(img, stamp);
            await check(() => pane.List.VirtualListSize == 1 && InspectTileColor(pane, "paint.png", Color.Red),
                        "recreated directory shows replacement pixels with identical file metadata");
            Command(window, Keys.F5);
            await Until(() => InspectTileColor(pane, "paint.png", Color.Red), 5000, "replacement folder refreshed");
            File.WriteAllText(marker, "in replacement");
            await check(() => RowNamed(pane, "marker.txt") >= 0 && pane.List.VirtualListSize == 2,
                        "subsequent changes in the replacement directory stay visible");
            // Previous file operations can still occupy the shared status line.
            // Start the continuous-write test with a clean window and the same folder.
            string profile = Path.Combine(root, "writing-status.xml");
            var state = Session.Load(profile);
            foreach (var slot in state.Panes)
            {
                slot.Tabs.Clear();
                slot.Tabs.Add(new FolderTab(dir) { Pictures = true });
                slot.Index = 0;
            }
            state.Active = 0;
            state.Save(profile);
            using (var clean = new MainWindow(profile))
            {
                clean.Show();
                clean.Activate();
                await Until(() => RowNamed(clean.Panes[0], "paint.png") >= 0, 5000, "status fixture ready");
                await CheckWritingStatus(clean, clean.Panes[0], dir);
                await CheckRemovalNavigation(clean.Panes[0], dir);
                clean.Close();
                await Until(() => clean.IsDisposed, 5000, "status fixture closed");
            }
            pane.CloseTab(current);
            pane.SelectTab(original);
            window.Panes[0].List.Focus();
            if (failures.Count != 0) throw new Exception(String.Join(" / ", failures));
        }
    }
}
