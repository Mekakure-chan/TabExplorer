using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TabExplorer
{
    static partial class Check
    {
        static TimeSpan dailyDuration;
        [DllImport("user32.dll")]
        static extern int GetGuiResources(IntPtr process, int type);
        [DllImport("user32.dll")]
        static extern bool ShowWindow(IntPtr handle, int command);
        [DllImport("user32.dll")]
        static extern bool IsWindowVisible(IntPtr handle);
        static void Command(MainWindow window, Keys keys)
        {
            typeof(MainWindow).GetMethod("ProcessCmdKey", BindingFlags.Instance | BindingFlags.NonPublic)
                .Invoke(window, new object[] {new Message(), keys});
        }

        static async Task CheckDailyUse(MainWindow window, bool reuseTab = false)
        {
            string dir = Directory.CreateDirectory(Path.Combine(root, "daily-use")).FullName;
            string child = Directory.CreateDirectory(Path.Combine(dir, "仕分け250")).FullName;
            Directory.CreateDirectory(Path.Combine(dir, "仕分け240"));
            await Task.Run(() => {
                using (var bitmap = new Bitmap(2560, 1440))
                using (var g = Graphics.FromImage(bitmap))
                {
                    for (int v = 0; v < 8; v++)
                    {
                        g.Clear(Color.FromArgb(45 + 18 * v, 80, 135));
                        for (int n = 0; n < 130; n++)
                            g.DrawEllipse(Pens.Gold, n*18, (n*69 + v*72)%1400, 400, 170);
                        using (var buffer = new MemoryStream())
                        {
                            bool jpeg = v % 2 == 0;
                            bitmap.Save(buffer, jpeg ? ImageFormat.Jpeg : ImageFormat.Png);
                            var bytes = buffer.ToArray();
                            for (int i = v; i < 300; i += 8)
                                File.WriteAllBytes(Path.Combine(dir, i.ToString("000") + (jpeg ? ".jpg" : ".png")), bytes);
                        }
                    }
                }
            });
            var pane = window.Panes[2];
            var original = pane.Tab;
            var issues = new List<string>();
            Action<bool,string> observe = (ok, label) => {
                if (ok) Assert(true, label);
                else { Console.WriteLine("FAIL " + label); issues.Add(label); }
            };
            var daily = reuseTab ? pane.State.Tabs[1] : null;
            if (reuseTab)
            {
                daily.Path = dir;
                pane.SelectTab(daily);
            }
            else
            {
                pane.AddTab(dir, false);
                daily = pane.Tab;
            }
            await Until(() => pane.List.VirtualListSize == 302, 7000, "daily listing");
            if (!offscreen)
            {
                var boxes = window.Controls.OfType<ToolStrip>().Single().Items.OfType<ToolStripControlHost>()
                    .Select(x => x.Control).OfType<TextBox>().ToArray();
                var addressBox = boxes.Single(b => b.AccessibleName.Contains("アドレス"));
                var filterBox = boxes.Single(b => b != addressBox);
                window.Activate();
                pane.List.Focus();
                Command(window, Keys.Control | Keys.L);
                await Until(() => addressBox.Focused, 3000, "address keyboard focus");
                typeof(Control).GetMethod("OnKeyDown", BindingFlags.Instance | BindingFlags.NonPublic)
                    .Invoke(addressBox, new object[]{new KeyEventArgs(Keys.Enter)});
                observe(pane.List.Focused, "Enter on current address returns keyboard focus to files");
                Command(window, Keys.Control | Keys.F);
                await Until(() => filterBox.Focused, 3000, "filter keyboard focus");
                filterBox.Text = "仕分け";
                Command(window, Keys.Control | Keys.Tab);
                observe(pane.Tab != daily && daily.Filter == "仕分け", "switch tabs directly while typing filter");
                pane.SelectTab(daily);
                pane.List.Focus();
                await Until(() => pane.List.VirtualListSize == 2, 7000, "filtered folders");
                pane.List.Items[1].Selected = pane.List.Items[1].Focused = true;
                pane.OpenSelection();
                await Until(() => pane.Tab.Path == child, 4000, "open filtered child");
                Command(window, Keys.Alt | Keys.Left);
                await Until(() => pane.Tab.Path == dir && pane.List.VirtualListSize > 0, 7000, "back to parent");
                observe(pane.Tab.Filter == "仕分け" && pane.List.VirtualListSize == 2 &&
                        pane.Selection().SequenceEqual(new[]{child}), "back restores filter and selected child");
                Command(window, Keys.Alt | Keys.Right);
                await Until(() => pane.Tab.Path == child, 4000, "forward to child");
                Command(window, Keys.Alt | Keys.Up);
                await Until(() => pane.Tab.Path == dir && pane.List.VirtualListSize == 302, 7000, "up to parent");
                observe(pane.Selection().SequenceEqual(new[]{child}) && pane.List.FocusedItem != null &&
                        pane.List.FocusedItem.Text == Path.GetFileName(child), "up selects folder just left");
            }
            else
            {
                pane.FocusFiles();
                Assert(window.Model.Panes.Sum(p => p.Tabs.Count) == 64, "repeat gallery at 64 tabs");
            }
            pane.SetView(true);
            var counts = window.Panes.Select(p=>p.State.Tabs.Count).ToArray();
            if (dailyDuration.TotalMinutes > 0 && !reuseTab)
            {
                foreach(var p in window.Panes)
                {
                    while (p.State.Tabs.Count<64)
                        p.State.Tabs.Add(new FolderTab(dir) { Pictures=true, Alias="写真"+p.State.Tabs.Count });
                    p.RenderTabs();
                }
                Assert(window.Panes.Sum(p=>p.State.Tabs.Count)==256,"continuous gallery test with 256 tabs");
                await Task.Delay(350);
            }
            var times = new List<double>();
            var backTimes = new List<double>();
            var previews = new List<double>();
            var total = Stopwatch.StartNew();
            var memory = new List<long>();
            var gdi = new List<int>();
            using (var process = Process.GetCurrentProcess())
            for (int round = 0; round < 24 || total.Elapsed < dailyDuration; round++)
            {
                if (total.Elapsed.TotalSeconds >= 15 * memory.Count)
                {
                    process.Refresh();
                    memory.Add(process.PrivateMemorySize64 / 1048576);
                    gdi.Add(GetGuiResources(process.Handle, 0));
                }
                int row = 2 + (round * 103 + 15) % 300;
                var clock = Stopwatch.StartNew();
                pane.List.EnsureVisible(row);
                pane.List.Update();
                await Until(() => pane.List.Items[row].ImageIndex >= 2, 9000, "thumbnail at scroll destination");
                times.Add(clock.Elapsed.TotalMilliseconds);
                pane.List.SelectedIndices.Clear();
                pane.List.Items[row].Selected = pane.List.Items[row].Focused = true;
                string selected = pane.Selection().Single();
                pane.Remember();
                string anchor = daily.Anchor;
                int offset = daily.AnchorY;
                if (round % 3 == 0)
                {
                    clock.Restart();
                    PicturePreview preview;
                    if (offscreen)
                    {
                        preview = new PicturePreview { Owner = window, Size = new Size(900, 650) };
                        preview.Show();
                        preview.OpenFiles(pane, new[] { selected }, 0, false);
                    }
                    else
                    {
                        if (!pane.PreviewSelection()) throw new Exception("daily preview missing");
                        preview = window.OwnedForms.OfType<PicturePreview>().Single();
                    }
                    var canvas = preview.Controls.OfType<PictureBox>().Single();
                    await Until(() => canvas.Image != null, 9000, "daily preview pixels");
                    previews.Add(clock.Elapsed.TotalMilliseconds);
                    preview.Close();
                }
                pane.SelectTab(original);
                clock.Restart();
                pane.SelectTab(daily);
                await Until(() => pane.List.VirtualListSize == 302 && pane.Selection().Contains(selected), 7000, "daily tab return");
                backTimes.Add(clock.Elapsed.TotalMilliseconds);
                pane.Remember();
                if (anchor == null || daily.Anchor != anchor || Math.Abs(daily.AnchorY-offset) > 4 ||
                    pane.List.FocusedItem == null || pane.List.FocusedItem.Text != Path.GetFileName(selected))
                    throw new Exception("Daily thumbnail tab lost position or focus at round " + round);
            }
            foreach (var pair in new[]{new {name="thumbnail", data=times}, new {name="tab_return", data=backTimes},
                                      new {name="preview", data=previews}})
                Console.WriteLine("DAILY {0} n={1} median_ms={2:F0} max_ms={3:F0}", pair.name, pair.data.Count,
                    pair.data.OrderBy(t => t).ElementAt(pair.data.Count / 2), pair.data.Max());
            Console.WriteLine("DAILY seconds={0:F1} private_MiB_15s={1} GDI_15s={2}", total.Elapsed.TotalSeconds,
                String.Join(",", memory), String.Join(",", gdi));
            Assert(true, times.Count + " scroll and tab round trips kept selection, focus and viewport");
            var lastSelection = pane.Selection();
            string lastAnchor = daily.Anchor;
            int lastOffset = daily.AnchorY;
            pane.Navigate(child);
            await Until(() => pane.Tab.Path == child && pane.List.VirtualListSize == 0, 7000, "visit child from scrolled gallery");
            Command(window, Keys.Alt | Keys.Left);
            await Until(() => pane.List.VirtualListSize == 302, 7000, "restore gallery history");
            pane.Remember();
            Assert(daily.Anchor == lastAnchor && Math.Abs(daily.AnchorY - lastOffset) <= 4 &&
                pane.Selection().SequenceEqual(lastSelection), "back restores scrolled image and selection");
            if (!reuseTab) pane.CloseTab(daily);
            pane.SelectTab(original);
            if (dailyDuration.TotalMinutes > 0 && !reuseTab)
            {
                for(int p=0;p<4;p++)
                {
                    var group=window.Panes[p];
                    int start=counts[p]-(group==pane ? 1 : 0);
                    group.State.Tabs.RemoveRange(start,group.State.Tabs.Count-start);
                    group.RenderTabs();
                }
            }
            window.ActivatePane(window.Panes[0]);
            if (issues.Count > 0) throw new Exception(String.Join(" / ", issues));
        }
    }
}
