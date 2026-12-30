using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TabExplorer
{
    static partial class Check
    {
        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SendMessageW")]
        static extern IntPtr SendScroll(IntPtr handle, int message, IntPtr w, IntPtr l);
        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern int GetScrollPos(IntPtr handle, int bar);

        static async Task CheckRapidResize(MainWindow w, Pane pane)
        {
            var list = pane.List;
            foreach (bool wheel in new[]{true, false})
            {
                list.EnsureVisible(0);
                Command(w, Keys.F11);
                if (wheel)
                    SendScroll(list.Handle, 0x020A, (IntPtr)(-360 << 16), IntPtr.Zero);
                else
                    SendScroll(list.Handle, 0x0115, (IntPtr)3, IntPtr.Zero);
                int position = GetScrollPos(list.Handle, 1);
                await Task.Delay(350);
                Assert(position > 0 && position == GetScrollPos(list.Handle, 1),
                    (wheel ? "wheel" : "scrollbar page") + " immediately after F11 keeps new viewport");
            }
            list.EnsureVisible(0);
            pane.SetView(false);
            Command(w, Keys.F11);
            Command(w, Keys.F6);
            Command(w, Keys.F11);
            await Task.Delay(350);
            Assert(list.Columns.Cast<ColumnHeader>().Sum(c => c.Width) <= list.ClientSize.Width &&
                list.ClientSize.Height == list.Height, "no stale horizontal scrollbar after expanding details and cycling");
            pane.FocusFiles();
            Command(w, Keys.F11);
            await Task.Delay(240);
            int last = list.VirtualListSize - 1;
            list.Items[last].Selected = list.Items[last].Focused = true;
            list.EnsureVisible(last);
            Command(w, Keys.F11);
            await Task.Delay(350);
            Assert(list.SelectedIndices.Contains(last) && list.GetItemRect(last).Bottom <= list.ClientSize.Height &&
                list.GetItemRect(last).Top >= 0, "last selected details row stays visible when shrinking");
            Command(w, Keys.F11);
            await Task.Delay(240);
            list.TopItem = list.Items[25];
            int top = list.TopItem.Index;
            Command(w, Keys.F11);
            await Task.Delay(350);
            Assert(list.TopItem.Index == top && list.SelectedIndices.Contains(last),
                "shrinking does not jump back to a selected details row off screen");
            list.SelectedIndices.Clear();
            var initialTab = pane.Tab;
            var neighbour = list.Items[top + 1].Text;
            pane.SelectTab(pane.State.Tabs.First(tab => tab != initialTab));
            var originalTop = initialTab.Anchor;
            var parked = Path.Combine(root, "parked-" + Path.GetFileName(originalTop));
            File.Move(originalTop, parked);
            try
            {
                pane.SelectTab(initialTab);
                await Until(() => list.VirtualListSize == last, 6000, "reload without former top row");
                Assert(list.TopItem.Index == top && list.TopItem.Text == neighbour && list.SelectedIndices.Count == 0,
                    "return to next visible row without inventing a selection");
            }
            finally { File.Move(parked, originalTop); }
            pane.Reload(true);
            await Until(() => list.VirtualListSize == last + 1, 6000, "restore parked top row");
            list.TopItem = list.Items[0];
            pane.SetView(true);
            list.EnsureVisible(0);
        }

        static async Task CheckReleaseWorkflow()
        {
            var dir = Directory.CreateDirectory(Path.Combine(root, "release")).FullName;
            var file = Path.Combine(dir, "session.xml");
            var model = Session.Load(file);
            model.WindowLeft = -90000;
            model.WindowWidth = 1100;
            model.WindowHeight = 730;
            model.Across = .32;
            model.Down = .59;
            for (int i = 0; i < 4; i++)
            {
                var pane = model.Panes[i];
                pane.Tabs.Clear();
                for (int j = 0; j < 16; j++)
                {
                    var path = Directory.CreateDirectory(Path.Combine(dir, i + "-" + j)).FullName;
                    pane.Tabs.Add(new FolderTab(path) { Pictures = true, Pinned = j == 0 });
                }
            }
            var src = model.Panes[0].Current.Path;
            var sample = Path.Combine(root, "p0-t0");
            for (int i = 0; i < 300; i++)
            {
                string name = i.ToString("000") + (i % 2 == 0 ? ".jpg" : ".png");
                File.Copy(Path.Combine(sample, i % 2 == 0 ? "000.jpg" : "001.png"), Path.Combine(src, name));
            }
            model.Save(file);
            using (var w = new MainWindow(file))
            {
                w.Show();
                var source = w.Panes[0];
                await Until(() => source.List.VirtualListSize == 300, 10000, "release fixture");
                Assert(Screen.FromControl(w).WorkingArea.IntersectsWith(w.Bounds) && w.Left > -90000,
                    "recover window from disconnected monitor");
                Assert(w.Model.Panes.Sum(p => p.Tabs.Count) == 64 && w.Panes.All(p => p.Live),
                    "64 tabs restored in four live panes");
                if (source.List.ClientSize.Width >= 460)
                    Assert(source.List.GetItemRect(1).Top == source.List.GetItemRect(0).Top &&
                        source.List.GetItemRect(0).Width >= 140, "at least two fitted thumbnails in a compact pane");
                var grid = source.List;
                int next = Enumerable.Range(1, grid.VirtualListSize - 1).First(i => grid.GetItemRect(i).Top > grid.GetItemRect(0).Top);
                int pitch = grid.GetItemRect(next).Top - grid.GetItemRect(0).Top;
                var shortName = new Entry { Name = "IMG_0123.jpg" };
                var longName = new Entry { Name = new string('画', 80) + ".jpg" };
                Assert(!shortName.CaptionClipped(grid) && longName.CaptionClipped(grid),
                    "only clipped names require a thumbnail tooltip");
                string common = "旅行アルバム_印刷用レイアウトと表紙データ_修正版_";
                var sampleEntry = new Entry { Name = common + "002.csv" };
                int compactWidth = grid.LogicalToDeviceUnits(106);
                var fitted = sampleEntry.VisibleName(grid, compactWidth);
                Assert(fitted.Contains("…") && fitted.EndsWith("002.csv") &&
                       fitted != Entry.FitName(common + "102.csv", grid.Font, compactWidth),
                       "compact labels distinguish sequence and extension");
                Assert(sampleEntry.VisibleName(grid, 2000) == sampleEntry.Name &&
                       sampleEntry.VisibleName(grid, compactWidth) == fitted && sampleEntry.Name == common + "002.csv",
                       "fit responds to width without changing original name");
                var unicode = String.Concat(Enumerable.Repeat("🌄か\u3099", 24)) + "_123.png";
                var unicodeLabel = Entry.FitName(unicode, grid.Font, grid.LogicalToDeviceUnits(150));
                var strict = new System.Text.UTF8Encoding(false, true);
                Assert(strict.GetBytes(unicodeLabel).Length > 0 && !unicodeLabel.Contains("…\u3099") &&
                    unicodeLabel.EndsWith("_123.png"), "unicode name clipping keeps combining sequences and surrogate pairs");
                Assert(Pictures.ThumbnailCapacity(new Size(182, 114), new Size(3840, 2100), 196, 148) >= 19 * 16 &&
                    Pictures.ThumbnailCapacity(new Size(182, 114), new Size(640, 450), 196, 148) ==
                        Pictures.CachePixelsPerPane / (182 * 114), "large viewport covers visible tiles, compact cache unchanged");
                int spare = grid.ClientSize.Width - grid.ThumbnailPitch * next;
                Assert(spare >= 0 && spare < next + 3, "no unused column space after fitting");
                Assert(pitch == grid.LargeImageList.ImageSize.Height + grid.Font.Height + (int)Math.Round(16.0 * grid.DeviceDpi / 96),
                    "standard thumbnail spacing has only one caption line");
                var third = grid.GetItemRect(next * 2, ItemBoundsPortion.Icon);
                if (grid.ClientRectangle.Contains(third.Left + 48, third.Top + 40))
                    Assert(grid.GetItemAt(third.Left + 48, third.Top + 40).Index == next * 2, "row three hit test");
                Command(w, Keys.Control | Keys.NumPad8);
                Assert(source.State.Index == 7, "Ctrl+keypad 8 reaches the eighth tab");
                Command(w, Keys.Control | Keys.NumPad9);
                Assert(source.State.Index == 15, "Ctrl+keypad 9 reaches the final tab");
                Command(w, Keys.Control | Keys.NumPad1);
                Assert(source.State.Index == 0, "Ctrl+keypad 1 reaches the first tab");
                Command(w, Keys.Control | Keys.D9);
                Assert(source.State.Index == 15, "Ctrl+9 reaches the final tab");
                Command(w, Keys.Control | Keys.PageDown);
                Assert(source.State.Index == 0, "Ctrl+PageDown wraps forward");
                Command(w, Keys.Control | Keys.PageUp);
                Assert(source.State.Index == 15, "Ctrl+PageUp wraps backward");
                Command(w, Keys.Control | Keys.D1);
                Assert(source.State.Index == 0, "Ctrl+1 returns to pinned first tab");
                await Until(() => source.List.VirtualListSize == 300, 6000, "shortcut tab return");
                Command(w, Keys.Shift | Keys.F6);
                Assert(w.Active == w.Panes[3], "Shift+F6 wraps to fourth pane");
                Command(w, Keys.F6);
                Assert(w.Active == source, "F6 wraps to first pane");
                w.LayoutMode(3);
                Command(w, Keys.Shift | Keys.F6);
                Assert(w.Active == w.Panes[1], "pane cycling skips hidden panes");
                w.LayoutMode(1);
                Command(w, Keys.F6);
                Assert(w.Active == source, "single pane keeps F6 on list");
                Command(w, Keys.F11);
                Assert(w.Model.Layout == 1 && source.Visible && w.Panes.Count(p => p.Visible) == 1,
                    "single pane ignores expand shortcut");
                w.LayoutMode(4);
                var separator = w.Controls.OfType<Panel>().SelectMany(p => p.Controls.OfType<Panel>())
                    .Single(p => p.Cursor == Cursors.VSplit);
                double initialSplit = w.Model.Across;
                typeof(Control).GetMethod("OnMouseDown", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(separator, new object[]{new MouseEventArgs(MouseButtons.Left, 1, 1, 1, 0)});
                w.Model.Across = .67;
                Command(w, Keys.Escape);
                Assert(!separator.Capture && w.Model.Across == initialSplit && w.Model.Down == .59,
                    "Escape cancels only the captured divider");
                typeof(Control).GetMethod("OnMouseDoubleClick", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(separator, new object[]{new MouseEventArgs(MouseButtons.Left, 2, 1, 1, 0)});
                Assert(w.Model.Across == .5 && w.Model.Down == .59, "double-click resets only the selected divider");
                var bar = w.Controls.OfType<ToolStrip>().Single();
                bar.Items.OfType<ToolStripDropDownButton>().Single(b => b.Text == "分割")
                    .DropDownItems.OfType<ToolStripMenuItem>().Single(b => b.Text == "均等に分割").PerformClick();
                Assert(w.Model.Across == .5 && w.Model.Down == .5, "reset split ratios");
                var splits = bar.Items.OfType<ToolStripDropDownButton>().Single(b => b.Text == "分割")
                    .DropDownItems.OfType<ToolStripMenuItem>().ToArray();
                var rowDivider = separator.Parent.Controls.OfType<Panel>().Single(p => p.Cursor == Cursors.HSplit);
                var diagrams = splits.OfType<LayoutChoice>().ToArray();
                Assert(diagrams.Length == 6 && diagrams.Select(c => c.Mode).Distinct().Count() == 6,
                    "split menu contains six distinct layout choices");
                w.Panes[3].FocusFiles();
                var workTab = w.Active.Tab;
                foreach (int mode in new[] { 5, 6, 2, 3, 1, 2, 5 }) w.LayoutMode(mode);
                Assert(w.Active == source, "intermediate expansion keeps the fallback pane until the work pane returns");
                w.LayoutMode(4);
                Assert(w.Active == w.Panes[3] && w.Active.Tab == workTab &&
                    (offscreen || w.Active.List.Focused), "return to hidden work pane after successive layout changes");
                w.LayoutMode(2);
                Command(w, Keys.F6);
                w.LayoutMode(4);
                Assert(w.Active == source, "new keyboard pane choice supersedes hidden pane");
                w.Panes[3].FocusFiles();
                w.LayoutMode(1);
                Command(w, Keys.Control | Keys.D2);
                w.LayoutMode(4);
                Assert(w.Active == source && source.State.Index == 1, "new tab choice supersedes hidden pane");
                Command(w, Keys.Control | Keys.D1);
                await Until(() => source.Tab.Path == src && grid.VirtualListSize == 300, 8000, "source reloaded after deliberate tab change");
                var fourth = w.Panes[3].Tab;
                foreach (bool left in new[]{true, false})
                {
                    w.Panes[3].FocusFiles();
                    w.Model.Across = .36;
                    w.Model.Down = .58;
                    splits.Single(item => item.Text == (left ? "左2枠・右1枠" : "左1枠・右2枠")).PerformClick();
                    int mode = left ? 5 : 6;
                    var upper = w.Panes[left ? 0 : 1];
                    var tall = w.Panes[left ? 1 : 0];
                    var lower = w.Panes[2];
                    Assert(w.Model.Layout == mode && w.Panes.Count(p => p.Visible && p.Live) == 3 &&
                        !w.Panes[3].Visible && !w.Panes[3].Live && w.Active == lower && (offscreen || lower.List.Focused),
                        "three-pane focus and visibility " + mode);
                    Assert(tall.Top == 0 && tall.Bottom == separator.Height && upper.Bottom == rowDivider.Top &&
                        lower.Top == rowDivider.Bottom && lower.Bottom == tall.Bottom && upper.Left == lower.Left &&
                        upper.Width == lower.Width && lower.Left == rowDivider.Left && lower.Width == rowDivider.Width &&
                        (left ? lower.Right == separator.Left && tall.Left == separator.Right :
                                tall.Right == separator.Left && lower.Left == separator.Right),
                        "divider limited to stacked column " + mode);
                    Command(w, Keys.F6);
                    Assert(w.Active == source && (offscreen || source.List.Focused), "three-pane forward wrap " + mode);
                    Command(w, Keys.Shift | Keys.F6);
                    Assert(w.Active == lower && (offscreen || lower.List.Focused), "three-pane reverse wrap " + mode);
                    var beforeZoom = w.Panes.Select(p => p.Bounds).ToArray();
                    var zoom = w.Controls.OfType<Label>().Single().Controls.OfType<Button>()
                        .Single(b => b.AccessibleName == "枠を広げる");
                    zoom.PerformClick();
                    Assert(w.Panes.Count(p => p.Visible) == 1 && lower.Visible && lower.Bounds == lower.Parent.ClientRectangle &&
                        !separator.Visible && !rowDivider.Visible && zoom.Text == "分割に戻す",
                        "expand bottom pane without dividers " + mode);
                    Command(w, Keys.F6);
                    Assert(w.Active == source && source.Visible && !lower.Visible && (offscreen || source.List.Focused),
                        "expanded F6 changes the visible file list " + mode);
                    Command(w, Keys.Shift | Keys.F6);
                    Assert(w.Active == lower && lower.Visible && !source.Visible && (offscreen || lower.List.Focused),
                        "expanded reverse F6 skips inactive fourth pane " + mode);
                    var snapshot = Path.Combine(dir, "split-" + mode + ".xml");
                    w.Model.Save(snapshot);
                    var savedLayout = Session.Load(snapshot);
                    Assert(savedLayout.Layout == mode && savedLayout.Active == 2 &&
                        savedLayout.Across == .36 && savedLayout.Down == .58 &&
                        savedLayout.Panes.Sum(p => p.Tabs.Count) == 64, "persist three panes and hidden tabs " + mode);
                    Command(w, Keys.F11);
                    Assert(w.Panes.Select(p => p.Bounds).SequenceEqual(beforeZoom) && w.Panes.Count(p => p.Visible) == 3 &&
                        separator.Visible && rowDivider.Visible && w.Active == lower, "restore exact split bounds " + mode);
                    Command(w, Keys.F11);
                    splits.Single(item => item.Text == "4枠").PerformClick();
                    Assert(w.Panes.All(p => p.Visible) && w.Active == lower, "selecting a layout exits expansion " + mode);
                    w.LayoutMode(mode);
                    splits.Single(item => item.Text == "均等に分割").PerformClick();
                    Assert(w.Model.Across == .5 && w.Model.Down == .5, "reset both three-pane dividers " + mode);
                    splits.Single(item => item.Text == "4枠").PerformClick();
                    Assert(w.Panes[3].Tab == fourth && w.Panes.All(p => p.Visible && p.Live) &&
                        rowDivider.Width == separator.Parent.ClientSize.Width, "restore fourth pane " + mode);
                }
                source.FocusFiles();
                // Select before the delayed resize from the split change has completed.
                var picked = grid.Items[143];
                picked.Focused = picked.Selected = true;
                grid.EnsureVisible(143);
                await Task.Delay(250);
                Assert(grid.ClientRectangle.IntersectsWith(grid.GetItemRect(143, ItemBoundsPortion.Icon)),
                    "delayed split resize keeps the newly selected thumbnail visible");
                for (int i = 0; i < 2; i++)
                {
                    Command(w, Keys.F11);
                    await Task.Delay(280);
                    Console.WriteLine("ZOOM {0} {1}, focus={2}, selected={3}", grid.ClientRectangle,
                        grid.GetItemRect(143), grid.FocusedItem == null ? -1 : grid.FocusedItem.Index, grid.SelectedIndices.Contains(143));
                    Assert(grid.SelectedIndices.Contains(143) && grid.FocusedItem.Index == 143 &&
                        grid.ClientRectangle.IntersectsWith(grid.GetItemRect(143, ItemBoundsPortion.Icon)),
                        "distant selected thumbnail remains visible " + (i == 0 ? "expanded" : "restored"));
                }
                grid.SelectedIndices.Clear();
                grid.EnsureVisible(0);
                await CheckRapidResize(w, source);
                Assert(Actions.ContainsDestination(new[]{src}, Path.Combine(src,"child")) &&
                    !Actions.ContainsDestination(new[]{src}, src+"-other") &&
                    Actions.AlreadyHere(new[]{Path.Combine(src,"000.jpg")}, src + "\\"),
                    "paste guards distinguish descendants, siblings and same folder");
                await Until(() => source.List.VirtualListSize == 300, 6000, "reopened list");
                for (int i = 0; i < 20; i++) source.List.SelectedIndices.Add(i * 15);
                var files = source.Selection();
                Assert(source.Status.Text.Contains("KB") || source.Status.Text.Contains("MB"), "selection includes total file size");
                Assert(files.Length == 20 && files.Distinct().Count() == 20, "20 separated candidates selected");
                if (!offscreen)
                {
                    var previewField = typeof(MainWindow).GetField("preview", BindingFlags.NonPublic | BindingFlags.Instance);
                    w.ShowPreview(source, files, 0, true);
                    var closingPreview = (PicturePreview)previewField.GetValue(w);
                    closingPreview.WindowState = FormWindowState.Minimized;
                    w.ShowPreview(source, files, 1, true);
                    Assert(closingPreview.WindowState == FormWindowState.Normal && previewField.GetValue(w) == closingPreview &&
                        closingPreview.Text.Contains(Path.GetFileName(files[1])), "restore minimized preview with new image");
                    closingPreview.Close();
                    Assert(closingPreview.IsDisposed && previewField.GetValue(w) == null &&
                        !w.OwnedForms.OfType<PicturePreview>().Any(), "immediately closed preview releases the file list");
                }
                using (var preview = new PicturePreview { Owner = w, Size = new Size(820, 550) })
                {
                    preview.Show();
                    preview.OpenFiles(source, files, 0, true);
                    var canvas = preview.Controls.OfType<PictureBox>().Single();
                    foreach (var step in new[]{0, 19, -12, 4})
                    {
                        preview.Step(step);
                        await Until(() => canvas.Image != null, 6000, "preview image");
                    }
                    Assert(source.Selection().SequenceEqual(files) && preview.Text.Contains(Path.GetFileName(files[11])),
                        "preview across selection pages keeps all 20 candidates");
                    Action<Keys> send = key => typeof(PicturePreview).GetMethod("ProcessCmdKey",
                        BindingFlags.Instance | BindingFlags.NonPublic).Invoke(preview, new object[]{new Message(), key});
                    send(Keys.Home);
                    Assert(preview.Text.StartsWith(Path.GetFileName(files[0])), "preview Home");
                    send(Keys.PageDown);
                    Assert(!preview.Text.StartsWith(Path.GetFileName(files[0])), "preview PageDown advances");
                    send(Keys.PageUp);
                    Assert(preview.Text.StartsWith(Path.GetFileName(files[0])), "preview PageUp returns");
                    send(Keys.End);
                    Assert(preview.Text.StartsWith(Path.GetFileName(files[19])) && source.Selection().SequenceEqual(files),
                        "preview End preserves picks");
                    preview.Close();
                }
                var expected = new List<string>();
                var content = files.ToDictionary(f => Path.GetFileName(f), f => File.ReadAllBytes(f));
                for (int dest = 1; dest <= 3; dest++)
                {
                    var group = files.Where((f,i) => i % 3 == dest - 1).ToArray();
                    var folder = w.Panes[dest].Tab.Path;
                    DropFiles(w.Panes[dest], group, 4);
                    expected.AddRange(group.Select(f => Path.Combine(folder, Path.GetFileName(f))));
                    await Until(() => !w.IsTransferring && group.All(f => !File.Exists(f)) && expected.All(File.Exists) &&
                        w.Panes[dest].List.VirtualListSize == group.Length, 12000, "three-way sort");
                }
                await Until(() => source.List.VirtualListSize == 280, 7000, "source refresh");
                var history = (Queue<string>)typeof(MainWindow).GetField("movedPaths",
                    BindingFlags.Instance | BindingFlags.NonPublic).GetValue(w);
                Assert(history.Count == 20 && history.OrderBy(f => f).SequenceEqual(expected.OrderBy(f => f)) &&
                    expected.All(f => File.ReadAllBytes(f).SequenceEqual(content[Path.GetFileName(f)])),
                    "three destinations, move history, filenames and bytes agree");
                var clipboard = offscreen && !Environment.UserInteractive ? Clipboard.GetDataObject() : null;
                if (offscreen && !Environment.UserInteractive && (clipboard == null || clipboard.GetFormats().Length == 0))
                {
                    source.FocusFiles();
                    source.List.SelectedIndices.Clear();
                    source.List.SelectedIndices.Add(0);
                    var one = source.Selection().Single();
                    Command(w, Keys.Control | Keys.X);
                    Command(w, Keys.Escape);
                    Assert(!Clipboard.ContainsFileDropList() && !w.IsCut(one) && File.Exists(one),
                        "Escape cancels cut without deleting the source");
                    Command(w, Keys.Control | Keys.C);
                    Command(w, Keys.Escape);
                    Assert(Clipboard.GetFileDropList().Contains(one), "Escape preserves ordinary copy");
                    Command(w, Keys.Control | Keys.X);
                    Clipboard.SetText("replacement");
                    Command(w, Keys.Escape);
                    Assert(Clipboard.GetText() == "replacement", "Escape preserves newer clipboard data");
                    var label = w.Controls.OfType<Label>().Single();
                    Command(w, Keys.Control | Keys.X);
                    Command(w, Keys.Control | Keys.V);
                    Assert(!w.IsTransferring && File.Exists(one) && label.Text.Contains("Ctrl+V") &&
                        Clipboard.GetFileDropList().Contains(one), "paste to source keeps the cut item for retry");
                    Clipboard.SetText("release-check");
                    await Until(() => !label.Text.Contains("Ctrl+V"), 3500, "clipboard notification");
                    Assert(Clipboard.GetText() == "release-check", "new clipboard data retires stale hint");
                    Clipboard.Clear();
                    Command(w, Keys.Control | Keys.X);
                    Command(w, Keys.F6);
                    Command(w, Keys.Control | Keys.V);
                    var newPath = Path.Combine(w.Active.Tab.Path, Path.GetFileName(one));
                    await Until(() => !w.IsTransferring && File.Exists(newPath), 8000, "cut and paste across panes");
                    Assert(!File.Exists(one) && history.Last() == newPath && !Clipboard.ContainsFileDropList(),
                        "F6 paste reaches next pane and clears completed cut");
                }
                else Console.WriteLine("SKIP clipboard test requires empty service session clipboard");
                if (offscreen && dailyDuration > TimeSpan.Zero) await CheckDailyUse(w, true);
                source.FocusFiles();
                source.Filter("no-match-in-release");
                Assert(source.Status.Text.Contains("該当なし"), "empty filter result explains how to reset");
                source.Filter("");
                var other = w.Panes[1];
                var original = other.Tab;
                other.InsertCopy(source.Tab);
                Assert(other.State.Index == 1 && !other.Tab.Pinned && other.Tab.Path == source.Tab.Path &&
                    other.Tab != source.Tab && other.Tab.Pictures && source.Tab.Pinned, "independent cross-pane copy");
                other.CloseTab(other.Tab);
                Assert(other.Tab == original, "closing cross-pane copy returns to prior destination tab");
                source.FocusFiles();
                await w.NavigateAddress(src, true);
                Assert(source.State.Index == 1 && !source.Tab.Pinned && source.Tab.Path == src,
                    "explicit new address tab even for the current path");
                source.CloseTab(source.Tab);
                Assert(source.Tab == source.State.Tabs[0], "closing address tab returns to opener, not right neighbour");
                var opener = source.Tab;
                source.AddTab(src, true);
                var childTab = source.Tab;
                source.AddTab(src, true);
                source.CloseTab(childTab);
                source.CloseTab(source.Tab);
                Assert(source.Tab != childTab && source.State.Tabs.Count == 16 && source.State.Tabs.Contains(source.Tab),
                    "missing opener falls back to a live tab");
                source.SelectTab(opener);
                w.Panes[2].FocusFiles();
                w.Size = new Size(w.Width - 15, w.Height - 15);
                var bounds = w.Bounds;
                w.Close();
                await Until(() => w.IsDisposed, 7000, "release window close");
                var restored = Session.Load(file);
                Assert(restored.Panes.All(p => p.Tabs.Count == 16 && p.Current.Pinned) &&
                    restored.Active == 2 && restored.Layout == 4 && restored.WindowWidth == bounds.Width &&
                    restored.WindowHeight == bounds.Height && restored.WindowLeft == bounds.Left &&
                    restored.WindowTop == bounds.Top, "64 tabs, pins, active pane and bounds survive close");
            }
        }
    }
}
