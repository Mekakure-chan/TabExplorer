using System;
using System.IO;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TabExplorer
{
    static partial class Check
    {
        static void CheckReviewPages()
        {
            string displayed = null;
            using (var form = new Form())
            using (var strip = new SelectionStrip(path => displayed = path))
            {
                form.Controls.Add(strip);
                form.Show();
                form.ClientSize = new Size(form.LogicalToDeviceUnits(620), form.LogicalToDeviceUnits(280));
                var entries = Enumerable.Range(1, 20).Select(i => new Entry {
                    Key = i.ToString(), Name = i + ".jpg", Path = i + ".jpg", Image = true }).ToArray();
                strip.ShowEntries(entries, entries[0].Path, true);
                var summary = strip.Controls.OfType<Label>().Single();
                var last = strip.Controls.OfType<Button>().Single(b => b.Visible && b.AccessibleName == "選択一覧の4ページ目");
                last.PerformClick();
                Assert(summary.Text == "残す画像 20枚　4 / 4 ページ" && displayed == entries[18].Path,
                    "numbered review page previews its first remaining photo");
                strip.ShowEntries(entries.Take(18).ToArray(), displayed, false);
                Assert(summary.Text == "残す画像 18枚　3 / 3 ページ" && !last.Visible && displayed == entries[18].Path,
                    "empty final page collapses without replacing the excluded preview");
                form.ClientSize = new Size(form.LogicalToDeviceUnits(360), form.ClientSize.Height);
                strip.ShowEntries(entries, entries[0].Path, true);
                foreach (int page in new[]{5, 7, 3, 1})
                {
                    var b = strip.Controls.OfType<Button>().Single(button => button.Visible &&
                        button.AccessibleName == "選択一覧の" + page + "ページ目");
                    b.PerformClick();
                    Assert(displayed == entries[(page-1)*3].Path && strip.ClientRectangle.Contains(b.Bounds) &&
                        !summary.Bounds.IntersectsWith(b.Bounds), "narrow review can reach page " + page + " and keep the count visible");
                }
            }
        }

        static byte[] Quadrants()
        {
            using (var image = new Bitmap(80, 40))
            using (var drawing = Graphics.FromImage(image))
            using (var memory = new MemoryStream())
            {
                drawing.FillRectangle(Brushes.Red, 0, 0, 40, 20);
                drawing.FillRectangle(Brushes.Lime, 40, 0, 40, 20);
                drawing.FillRectangle(Brushes.Blue, 0, 20, 40, 20);
                drawing.FillRectangle(Brushes.Yellow, 40, 20, 40, 20);
                image.Save(memory, ImageFormat.Jpeg);
                return memory.ToArray();
            }
        }

        static void WritePhoto(string file, byte[] jpeg, byte orientation)
        {
            // A single EXIF IFD with the unsigned short Orientation tag (0x0112).
            byte[] app1 = {255,225,0,34, 69,120,105,102,0,0, 73,73,42,0,8,0,0,0,
                           1,0, 18,1,3,0,1,0,0,0, orientation,0,0,0, 0,0,0,0};
            using (var stream = File.Create(file))
            {
                stream.Write(jpeg, 0, 2);
                stream.Write(app1, 0, app1.Length);
                stream.Write(jpeg, 2, jpeg.Length - 2);
            }
        }

        static char Corner(Bitmap b, bool right)
        {
            Color pixel = b.GetPixel(right ? 3*b.Width/4 : b.Width/4, b.Height/4);
            if (pixel.R > 160 && pixel.G > 160) return 'D';
            if (pixel.R > 160) return 'A';
            if (pixel.G > 160) return 'B';
            return 'C';
        }

        static async Task CheckOpenPreviewChanges(MainWindow w)
        {
            string dir = Directory.CreateDirectory(Path.Combine(root, "preview-file-changes")).FullName;
            string first = Path.Combine(dir, "01.png"), second = Path.Combine(dir, "02.png");
            string moved = Path.Combine(root, "moved-preview.png");
            File.WriteAllBytes(first, SolidPng(Color.Red));
            File.WriteAllBytes(second, SolidPng(Color.Green));
            var pane = w.Panes[3];
            var original = pane.Tab;
            pane.AddTab(dir, false);
            await Until(() => RowNamed(pane, "01.png") >= 0, 5000, "preview source listed");
            pane.List.SelectedIndices.Add(RowNamed(pane, "01.png"));
            Assert(pane.PreviewSelection(), "open preview before external file changes");
            var preview = w.OwnedForms.OfType<PicturePreview>().Single();
            var canvas = preview.Controls.OfType<PictureBox>().Single();
            var status = preview.Controls.OfType<ToolStrip>().Single().Items.OfType<ToolStripLabel>().Single();
            Func<Color,bool> shows = color => canvas.Image != null &&
                ((Bitmap)canvas.Image).GetPixel(10,10).ToArgb() == color.ToArgb();
            await Until(() => shows(Color.Red), 5000, "initial red preview");
            var strip = preview.Controls.OfType<SelectionStrip>().Single();
            var processKey = typeof(PicturePreview).GetMethod("ProcessCmdKey",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            Action<int> toggle = flags => processKey.Invoke(preview, new object[] {
                Message.Create(preview.Handle, 0x100, (IntPtr)Keys.P, (IntPtr)flags), Keys.Control | Keys.Shift | Keys.P });
            toggle(1);
            Assert(strip.Visible, "preview selection strip appears on fresh shortcut");
            toggle(0x40000001);
            Assert(strip.Visible, "holding preview shortcut does not hide selection strip");
            toggle(1);
            Assert(!strip.Visible, "next separate press hides selection strip");
            var sourceTab = pane.Tab;
            pane.SelectTab(original);
            File.Move(first, moved);
            await Until(() => canvas.Image == null && status.Text.Contains("読み込めません"), 5000,
                "moving the open image clears stale pixels while source tab is hidden");
            File.WriteAllBytes(first, SolidPng(Color.Blue));
            await Until(() => shows(Color.Blue) && status.Text.Contains("80 × 80"), 5000,
                "recreated image automatically replaces missing preview");
            File.WriteAllBytes(first, SolidPng(Color.Gold));
            await Until(() => shows(Color.Gold), 5000, "preview reflects external overwrite");
            preview.Step(1);
            preview.Step(-1);
            preview.Step(1);
            File.Delete(first);
            await Until(() => shows(Color.Green) && status.ToolTipText == second, 5000, "rapid navigation shows final file");
            File.Delete(second);
            await Until(() => canvas.Image == null && status.Text.StartsWith("2 / 2") &&
                status.Text.Contains("読み込めません"), 5000, "deleted current image clears final frame");
            preview.Close();
            pane.CloseTab(sourceTab);
            w.Panes[0].FocusFiles();
            Assert(true, "preview tracks move, recreation, overwrite, rapid switching and deletion");
        }

        static async Task CheckImageWorkflow(MainWindow w)
        {
            string dir = Path.Combine(root, "preview");
            Directory.CreateDirectory(dir);
            byte[] photo = Quadrants();
            string[] expected = { "", "AB", "BA", "DC", "CD", "AC", "CA", "DB", "BD" };
            for (byte n = 1; n <= 8; n++)
            {
                string path = Path.Combine(dir, "photo" + n + ".jpg");
                WritePhoto(path, photo, n);
                Size originalSize;
                using (var image = Pictures.ReadImage(path, new Size(80, 80), out originalSize))
                {
                    if (Pictures.ReadDimensions(path) != originalSize) throw new Exception("Focus size EXIF " + n);
                    string corners = "" + Corner(image, false) + Corner(image, true);
                    if (corners != expected[n] || image.Width != (n < 5 ? 80 : 40) || image.Size != originalSize)
                        throw new Exception("Incorrect orientation " + n + " " + corners);
                }
            }
            Assert(true, "EXIF all 8 orientations, focus dimensions and corner pixels");
            File.WriteAllBytes(Path.Combine(dir, "photo9.png"), new byte[]{1,2,3});
            File.WriteAllText(Path.Combine(dir, "photo1.txt"), "not an image");
            await Task.Run(() =>
            {
                using (var portrait = new Bitmap(3072, 4608))
                using (var g = Graphics.FromImage(portrait))
                {
                    g.Clear(Color.SteelBlue);
                    g.FillEllipse(Brushes.Gold, 200, 240, 1900, 1100);
                    portrait.Save(Path.Combine(dir, "large.png"), ImageFormat.Png);
                }
            });
            var p = w.Panes[3];
            var original = p.Tab;
            p.AddTab(dir, false);
            await Until(() => p.List.VirtualListSize == 11, 6000, "preview fixture");
            p.SetThumbnailSize(2);
            await Until(() => p.List.LargeImageList.Images.Count > 2, 6000, "large thumbnail");
            var largeSize = p.List.LargeImageList.ImageSize;
            Assert(largeSize.Width <= 256 && Math.Abs(largeSize.Width * 5 - largeSize.Height * 8) <= 4,
                "large tab fits pane at 16:10");
            PostMessage(p.List.Handle, 0x020A, (IntPtr)unchecked((-120 << 16) | 8), IntPtr.Zero);
            await Until(() => p.Tab.ThumbnailSize == 1 && p.List.LargeImageList.ImageSize.Width <= largeSize.Width, 3000, "Ctrl-wheel smaller");
            PostMessage(p.List.Handle, 0x020A, (IntPtr)((120 << 16) | 8), IntPtr.Zero);
            await Until(() => p.Tab.ThumbnailSize == 2, 3000, "Ctrl-wheel larger");
            Action halfDown = () => SendMessage(p.List.Handle, 0x020A, (IntPtr)unchecked((-60 << 16) | 8), IntPtr.Zero);
            halfDown();
            Assert(p.Tab.ThumbnailSize == 2, "partial wheel waits for a complete step");
            var big = p.Tab;
            p.AddTab(dir, true);
            Assert(p.Tab.ThumbnailSize == 2, "duplicate inherits thumbnail size");
            halfDown();
            Assert(p.Tab.ThumbnailSize == 2, "new tab does not inherit wheel remainder");
            halfDown();
            Assert(p.Tab.ThumbnailSize == 1, "two half steps in the same tab change size");
            halfDown();
            p.SetView(false);
            p.SetView(true);
            halfDown();
            Assert(p.Tab.ThumbnailSize == 1, "details view ends the previous zoom gesture");
            halfDown();
            p.SetThumbnailSize(0);
            Assert(p.List.LargeImageList.ImageSize.Width < largeSize.Width && Math.Abs(p.List.LargeImageList.ImageSize.Width * 4 - p.List.LargeImageList.ImageSize.Height * 5) <= 3, "small tab tiles");
            p.SelectTab(big);
            await Until(() => p.List.VirtualListSize == 11, 6000, "restored large tab");
            Assert(p.List.LargeImageList.ImageSize == largeSize, "independent tab sizes");
            p.ToggleSquareThumbnails();
            Assert(p.List.LargeImageList.ImageSize.Width == p.List.LargeImageList.ImageSize.Height && p.Tab.NewWithView(dir).SquareThumbnails,
                "square option restores portrait height and copies to new tab");
            string saved = Path.Combine(root, "image-profile.xml");
            w.Model.Save(saved);
            Assert(Session.Load(saved).Panes[3].Current.ThumbnailSize == 2, "saved thumbnail size");
            Assert(Session.Load(saved).Panes[3].Current.SquareThumbnails, "square option persisted");
            p.ToggleSquareThumbnails();
            Assert(p.List.LargeImageList.ImageSize == largeSize, "return to compact grid");
            var legacy = new System.Xml.XmlDocument(); legacy.Load(saved);
            foreach (System.Xml.XmlNode setting in legacy.SelectNodes("//SquareThumbnails")) setting.ParentNode.RemoveChild(setting);
            foreach (System.Xml.XmlNode setting in legacy.SelectNodes("//ThumbnailSize")) setting.ParentNode.RemoveChild(setting);
            legacy.Save(saved);
            Assert(!Session.Load(saved).Panes[3].Current.SquareThumbnails && Session.Load(saved).Panes[3].Current.ThumbnailSize == 1, "legacy profile defaults to standard size");

            p.SetView(false); p.Filter("photo");
            int index = Enumerable.Range(0, p.List.VirtualListSize).First(i => p.List.Items[i].Text == "photo1.jpg");
            p.List.SelectedIndices.Add(index);
            p.List.Focus();
            PostMessage(p.List.Handle, 0x100, (IntPtr)Keys.Space, IntPtr.Zero);
            PostMessage(p.List.Handle, 0x101, (IntPtr)Keys.Space, IntPtr.Zero);
            await Until(() => w.OwnedForms.OfType<PicturePreview>().Any(), 5000, "Space opens preview");
            var preview = w.OwnedForms.OfType<PicturePreview>().Single();
            var canvas = preview.Controls.OfType<PictureBox>().Single();
            await Until(() => canvas.Image != null, 5000, "first preview");
            for (int i = 0; i < 5; i++) PostMessage(preview.Handle, 0x100, (IntPtr)Keys.Right, IntPtr.Zero);
            await Until(() => canvas.Image != null && canvas.Image.Height == 80 && preview.Text.StartsWith("photo6.jpg"), 5000, "rapid skip and portrait preview");
            using (new FileStream(Path.Combine(dir, "photo6.jpg"), FileMode.Open, FileAccess.ReadWrite, FileShare.None)) {}
            for (int i = 0; i < 3; i++) preview.Step(1);
            var status = preview.Controls.OfType<ToolStrip>().Single().Items.OfType<ToolStripLabel>().Single();
            await Until(() => status.Text.Contains("読み込めません"), 5000, "bad image feedback");
            Assert(canvas.Image == null && status.Text.StartsWith("9 / 9"), "bad image and image-only navigation");
            preview.Step(-1);
            await Until(() => canvas.Image != null && preview.Text.StartsWith("photo8.jpg"), 5000, "preview recovery");
            preview.Step(-1);
            PostMessage(preview.Handle, 0x100, (IntPtr)Keys.Escape, IntPtr.Zero);
            await Until(() => preview.IsDisposed, 5000, "Escape closes preview");
            Assert(p.Selection().Single().EndsWith("photo1.jpg"), "closing preview keeps source selection");
            p.Filter("large.png"); p.List.SelectedIndices.Add(0);
            Assert(p.PreviewSelection(), "reopen preview for high resolution PNG");
            preview = w.OwnedForms.OfType<PicturePreview>().Single();
            canvas = preview.Controls.OfType<PictureBox>().Single();
            status = preview.Controls.OfType<ToolStrip>().Single().Items.OfType<ToolStripLabel>().Single();
            await Until(() => canvas.Image != null, 10000, "large PNG preview");
            Assert(canvas.Image.Size == new Size(800,1200) && status.Text.Contains("3072 × 4608 px"),
                   "large PNG bounded decode and original dimensions");
            using (var screen = new Bitmap(preview.ClientSize.Width, preview.ClientSize.Height))
            {
                foreach (Control c in preview.Controls) if (c.Visible) c.DrawToBitmap(screen, c.Bounds);
                screen.Save(Path.Combine(root, "preview.png"));
            }
            preview.Close();
            await CheckFilteredPreview(w, p);
            await CheckPreviewTiming(w, p);
            p.SelectTab(original);
            w.ActivatePane(w.Panes[0]);
        }

        static async Task CheckFilteredPreview(MainWindow window, Pane pane)
        {
            var filter = window.Controls.OfType<ToolStrip>().Single().Items.OfType<ToolStripControlHost>()
                .Select(item => item.Control).OfType<TextBox>().Single(box => box.AccessibleName == "名前で絞り込み");
            Action<string> submit = text => {
                Command(window, Keys.Control | Keys.F);
                Assert(filter.Focused, "filter received keyboard focus");
                filter.Text = text;
                PostMessage(filter.Handle, 0x100, (IntPtr)Keys.Enter, IntPtr.Zero);
                PostMessage(filter.Handle, 0x101, (IntPtr)Keys.Enter, IntPtr.Zero);
            };
            submit("photo6.jpg");
            await Until(() => pane.List.Focused && pane.Selection().Length == 1 &&
                Path.GetFileName(pane.Selection()[0]) == "photo6.jpg", 5000, "Enter selects filtered image");
            PostMessage(pane.List.Handle, 0x100, (IntPtr)Keys.Space, IntPtr.Zero);
            PostMessage(pane.List.Handle, 0x101, (IntPtr)Keys.Space, IntPtr.Zero);
            await Until(() => window.OwnedForms.OfType<PicturePreview>().Any(f => f.Text.StartsWith("photo6.jpg")),
                        5000, "Space after filter opens result without a mouse click");
            window.OwnedForms.OfType<PicturePreview>().Single().Close();
            await new KeyBarrier().Press(pane.List, Keys.Escape);
            Assert(filter.Text == "" && pane.List.VirtualListSize == 11 &&
                   Path.GetFileName(pane.Selection().Single()) == "photo6.jpg", "Escape restores full list and keeps chosen photo");
            submit("no-such-image");
            await Until(() => pane.List.VirtualListSize == 0 && filter.Focused, 5000, "empty filter result");
            Assert(pane.List.Controls.OfType<LinkLabel>().Single().Visible,
                "no match keeps filter editable and offers clear in the list");
            Assert(!pane.PreviewSelection(), "empty result cannot preview previous selection");
            window.Panes[0].FocusFiles();
            var chip = pane.Controls.OfType<FlowLayoutPanel>().Single().Controls.OfType<FolderButton>()
                .Single(b => b.Tag == pane.Tab);
            Assert(chip.Visible && !chip.HasChildren && chip.FilterText == "no-such-image" &&
                   chip.AccessibleDescription.Contains("no-such-image") && !pane.Status.Visible,
                   "inactive filtered pane shows a passive filter beside the tab without a footer");
            int badgeEdge = chip.FilterRight;
            chip.PerformClick();
            Assert(pane.List.Focused && pane.List.VirtualListSize == 0 && filter.Text == "no-such-image" &&
                   pane.Tab.Filter == filter.Text && chip.FilterRight == badgeEdge,
                   "selecting a filtered tab in another pane keeps the query and badge position");
            await new KeyBarrier().Press(pane.List, Keys.Escape);
            Assert(pane.List.Focused && pane.List.VirtualListSize == 11 && filter.Text == "",
                   "explicit Escape restores the empty filtered pane after switching");
            submit("photo");
            await Until(() => pane.List.Focused && pane.List.VirtualListSize == 10, 5000, "restore photo list");
            pane.List.SelectedIndices.Clear();
            pane.List.Items[RowNamed(pane, "photo2.jpg")].Selected = true;
            pane.List.Items[RowNamed(pane, "photo1.txt")].Selected = true;
            Command(window, Keys.Control | Keys.Shift | Keys.P);
            Assert(!window.OwnedForms.OfType<PicturePreview>().Any() && pane.SelectedImageCount() == 1,
                "compare shortcut ignores one image mixed with non-images");
            string[] names = {"photo1.txt", "photo2.jpg", "photo6.jpg"};
            foreach (string name in names) pane.List.Items[RowNamed(pane, name)].Selected = true;
            pane.List.Items[RowNamed(pane, "photo6.jpg")].Focused = true;
            submit("photo");
            await Until(() => pane.List.Focused, 5000, "return from unchanged filter");
            Command(window, Keys.Control | Keys.Shift | Keys.P);
            var preview = window.OwnedForms.OfType<PicturePreview>().Single();
            var status = preview.Controls.OfType<ToolStrip>().Single().Items.OfType<ToolStripLabel>().Single();
            await Until(() => preview.Text.StartsWith("photo6.jpg") && status.Text.Contains("2 / 2") &&
                        preview.Controls.OfType<PictureBox>().Single().Image != null, 5000, "start at focused selected image");
            var picture = preview.Controls.OfType<PictureBox>().Single();
            var point = picture.PointToScreen(new Point(18, 18));
            Func<int, int, bool> wheel = (amount, flags) => preview.WheelImage(Message.Create(picture.Handle,
                0x20A, (IntPtr)((amount << 16) | flags), (IntPtr)((point.X & 65535) | (point.Y << 16))));
            Assert(!wheel(120, 8) && wheel(60, 0) && preview.Text.StartsWith("photo6.jpg"),
                "preview ignores Ctrl wheel and accumulates partial wheel steps");
            Assert(wheel(60, 0) && preview.Text.StartsWith("photo2.jpg") && wheel(-360, 0) &&
                preview.Text.StartsWith("photo6.jpg"), "wheel steps among comparison candidates and clamps at last");
            PostMessage(preview.Handle, 0x100, (IntPtr)Keys.Left, IntPtr.Zero);
            await Until(() => status.Text.Contains("1 / 2") && preview.Text.StartsWith("photo2.jpg"), 5000, "skip unselected images");
            preview.Close();
            Assert(pane.Selection().Select(Path.GetFileName).OrderBy(n => n).SequenceEqual(names) &&
                   pane.List.FocusedItem.Text == "photo6.jpg", "comparison preserves mixed multiselection and focus");

            pane.PreviewSelection(true);
            preview = window.OwnedForms.OfType<PicturePreview>().Single();
            var pick = preview.Controls.OfType<ToolStrip>().Single().Items.OfType<ToolStripButton>()
                .Single(b => b.AccessibleName == "この画像の選択を切り替える");
            CheckReviewPages();
            var gallery = preview.Controls.OfType<SelectionStrip>().Single();
            var visibleTiles = gallery.Controls.OfType<Button>().Where(b => b.Visible).ToArray();
            Assert(visibleTiles.Select(b => b.Text).OrderBy(n => n).SequenceEqual(new[]{"photo2.jpg", "photo6.jpg"}),
                "selection strip shows both selected images and skips selected text files");
            visibleTiles.Single(b => b.Text == "photo2.jpg").PerformClick();
            Assert(preview.Text.StartsWith("photo2.jpg") && pane.List.FocusedItem.Text == "photo6.jpg",
                "jumping across preview candidates leaves list focus in place");
            visibleTiles.Single(b => b.Text == "photo6.jpg").PerformClick();
            pick.PerformClick();
            Assert(preview.Text.Contains("選択から外した画像") && pick.Text.Contains("選択に戻す"),
                "removed comparison photo is clearly identified and can be restored");
            Assert(!pick.Checked && pane.Selection().Select(Path.GetFileName).OrderBy(n => n)
                .SequenceEqual(new[]{"photo1.txt", "photo2.jpg"}), "preview removes only the displayed selection");
            var origin = pane.Tab;
            pane.AddTab(origin.Path, false);
            await Until(() => !pick.Enabled, 5000, "preview cannot change a second tab at the same path");
            pane.SelectTab(origin);
            await Until(() => pick.Enabled, 5000, "original tab restores the preview control");
            pick.PerformClick();
            Assert(pick.Checked && pane.Selection().Select(Path.GetFileName).OrderBy(n => n).SequenceEqual(names),
                "preview can reselect a comparison candidate without disturbing nonimages");
            var toolbar = preview.Controls.OfType<ToolStrip>().Single();
            var info = toolbar.Items.OfType<ToolStripLabel>().Single();
            var compact = preview.Controls.OfType<Label>().Single();
            await Until(() => info.Text.Contains("画像 2 枚選択") && info.Text.Contains("ほか 1 件"), 4000, "mixed selection status");
            Assert(pick.Text == "選択を外す", "preview action and mixed selection count are explicit");
            preview.EnableMoveHistory();
            foreach (int width in new[]{360, 490, 540, 820, 960})
            {
                preview.Width = preview.LogicalToDeviceUnits(width);
                toolbar.PerformLayout();
                var buttons = toolbar.Items.OfType<ToolStripButton>().Where(b => b.Available).ToArray();
                Assert(buttons.Length == 6 && buttons.All(b => b.Placement == ToolStripItemPlacement.Main &&
                    toolbar.ClientRectangle.Contains(b.Bounds)) &&
                    (compact.Visible ? compact.Text == info.Text && !info.Available :
                        info.Placement == ToolStripItemPlacement.Main && toolbar.ClientRectangle.Contains(info.Bounds)),
                    "preview controls and status fit width " + width);
            }
            pane.List.SelectedIndices.Clear();
            pane.List.Items[RowNamed(pane, "photo7.jpg")].Selected = true;
            await Until(() => gallery.Controls.OfType<Button>().Any(b => b.Visible && b.Text == "photo7.jpg"),
                4000, "new single selection visible in strip");
            gallery.Controls.OfType<Button>().Single(b => b.Visible && b.Text == "photo7.jpg").PerformClick();
            Assert(preview.Text.StartsWith("photo7.jpg") && pick.Checked &&
                Path.GetFileName(pane.Selection().Single()) == "photo7.jpg",
                "click a single new tile outside original comparison without reselecting old files");
            preview.Step(-1);
            Assert(preview.Text.StartsWith("photo6.jpg") && !pick.Checked,
                "earlier comparison remains accessible after jumping to a new tile");
            preview.Close();

            // Complete Enter synchronously, before the asynchronous directory read can
            // post its result to this UI thread.
            pane.Reload(false);
            Command(window, Keys.Control | Keys.F);
            filter.Text = "photo7.jpg";
            typeof(Control).GetMethod("OnKeyDown", System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic).Invoke(filter, new object[]{new KeyEventArgs(Keys.Enter)});
            await Until(() => pane.Selection().Length == 1 && pane.List.FocusedItem != null &&
                pane.List.FocusedItem.Text == "photo7.jpg", 5000, "Enter before directory load restores filtered focus");
        }
    }
}
