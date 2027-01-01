using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Drawing;
using System.Drawing.Imaging;
using System.Diagnostics;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TabExplorer
{
    static partial class Check
    {
        static string root, app;
        static bool offscreen;
        static Exception failure;
        static List<double> pulse = new List<double>();
        static void Assert(bool ok, string message)
        {
            if (!ok)
                throw new Exception(message);
            Console.WriteLine("PASS " + message);
        }
        static async Task Until(Func<bool> check, int ms, string label)
        {
            var watch = Stopwatch.StartNew();
            while (!check())
            {
                if (watch.ElapsedMilliseconds > ms)
                    throw new Exception("Timeout " + label);
                await Task.Delay(35);
            }
        }
        static async Task WaitForTransfers(MainWindow window)
        {
            while (window.IsTransferring && !window.IsDisposed) await Task.Delay(35);
        }
        static void CheckBrowserImage()
        {
            byte[] header = new byte[596];
            header[0] = 1;
            header[4] = 64;
            header[72] = 27;
            long size;
            Encoding.Unicode.GetBytes("夕方.jpg").CopyTo(header, 76);
            Assert(BrowserImage.ReadName(header, out size) == "夕方.jpg" && size == 27,
                "virtual image name and byte length");
            foreach (string bad in new[] { @"..\out.png", "photo.png:stream", "NUL.jpg", "", "a/b.gif" })
            {
                Array.Clear(header, 76, 520);
                Encoding.Unicode.GetBytes(bad).CopyTo(header, 76);
                bool refused = false;
                try { BrowserImage.ReadName(header, out size); }
                catch (InvalidDataException) { refused = true; }
                Assert(refused, "invalid virtual image name refused");
            }
            Encoding.Unicode.GetBytes("image.png").CopyTo(header, 76);
            byte[] multiple = (byte[])header.Clone(), oversized = (byte[])header.Clone();
            multiple[0] = 2;
            oversized[68] = 1;
            foreach (byte[] suspect in new[] { new byte[12], multiple, oversized })
            {
                bool refused = false;
                try { BrowserImage.ReadName(suspect, out size); }
                catch (InvalidDataException) { refused = true; }
                Assert(refused, "short, multiple or oversized image descriptor refused");
            }
            bool unsafeType = false;
            try { BrowserImage.ImageName("a.png", Encoding.ASCII.GetBytes("<html>not an image</html>")); }
            catch (InvalidDataException) { unsafeType = true; }
            Assert(unsafeType, "HTML with image extension refused");
            using (var bitmap = new Bitmap(20, 10))
            using (var output = new MemoryStream())
            {
                bitmap.Save(output, ImageFormat.Png);
                byte[] bytes = output.ToArray();
                Assert(BrowserImage.ImageName("sun.exe", bytes) == "sun.png", "use extension from image bytes only");
                string dir = Directory.CreateDirectory(Path.Combine(root, "browser-images")).FullName;
                string existing = Path.Combine(dir, "sun.png");
                File.WriteAllText(existing, "keep");
                string next = Actions.StoreBrowserImage(dir, "sun.png", bytes);
                Assert(next == "sun (2).png" && File.ReadAllText(existing) == "keep" &&
                    File.ReadAllBytes(Path.Combine(dir, next)).SequenceEqual(bytes) && Directory.GetFiles(dir).Length == 2,
                    "image collision keeps old bytes and saves distinct complete file");
            }
        }


        static void SetUp(string profile)
        {
            var session = new Session { Active = 2 };
            for (int p = 0; p < 4; p++)
            {
                var pane = new PaneState();
                session.Panes.Add(pane);
                int count = p == 3 ? 8 : 9;
                for (int i = 0; i < count; i++)
                {
                    string dir = Path.Combine(root, "p" + p + "-t" + i);
                    Directory.CreateDirectory(dir);
                    var t = new FolderTab(dir) { Pictures = i == 0, Pinned = i == 0 };
                    pane.Tabs.Add(t);
                    if (i == 0)
                    {
                        using (var bitmap = new Bitmap(800, 600)) using (var g = Graphics.FromImage(bitmap))
                        {
                            g.Clear(Color.FromArgb(30 + p * 35, 80, 130));
                            for (int j = 0; j < 32; j++)
                                g.FillEllipse(Brushes.Wheat, j * 18, j * 8, 150, 50);
                            var jpeg = new MemoryStream();
                            var png = new MemoryStream();
                            bitmap.Save(jpeg, ImageFormat.Jpeg);
                            bitmap.Save(png, ImageFormat.Png);
                            byte[] a = jpeg.ToArray(), b = png.ToArray();
                            for (int n = 0; n < 300; n++)
                                File.WriteAllBytes(
                                    Path.Combine(dir, n.ToString("000") + (n % 2 == 0 ? ".jpg" : ".png")),
                                    n % 2 == 0 ? a : b);
                        }
                    }
                }
            }
            Directory.CreateDirectory(Path.Combine(session.Panes[0].Current.Path, "子フォルダー"));
            session.Save(profile);
        }
        [STAThread]
        public static int Main(string[] args)
        {
            try
            {
                Console.OutputEncoding = new UTF8Encoding(false);
                if (args.Length == 2 && args[0] == "--archive")
                {
                    var dir = new DirectoryInfo(args[1]);
                    if (dir.Name != "archive-test" || dir.Parent == null ||
                        !File.Exists(Path.Combine(dir.Parent.FullName, ".tabexplorer-qa")))
                        return 8;
                    return NativeMenu.Archive(dir.FullName);
                }
                root = Path.GetFullPath(args[0]);
                app = Path.GetFullPath(args[1]);
                offscreen = args.Length == 4 && args[3] == "--offscreen";
                if (offscreen) Console.WriteLine("OFFSCREEN subset: no physical focus, desktop dialogs or external UI tests");
                if (args.Length >= 3) dailyDuration = TimeSpan.FromMinutes(Int32.Parse(args[2]));
                if (!File.Exists(Path.Combine(root, ".tabexplorer-qa")))
                    throw new Exception("専用試験フォルダーが必要です。");
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
                string profile = Path.Combine(root, "profile", "session.xml");
                SetUp(profile);
                bool feedbackOnly = offscreen && !Environment.UserInteractive &&
                    Environment.GetEnvironmentVariable("TABEXPLORER_QA_FEEDBACK_ONLY") == "1";
                bool moveOnly = !offscreen && Environment.GetEnvironmentVariable("TABEXPLORER_QA_MOVE_ONLY") == "1";
                bool tabsOnly = !offscreen && Environment.GetEnvironmentVariable("TABEXPLORER_QA_MANY_TABS_ONLY") == "1";
                if (!tabsOnly && !moveOnly) { CheckWebP(); CheckSumiSave(); CheckBrowserImage(); CheckGifAndUpdate(); }
                using (var window = new MainWindow(profile))
                {
                    window.Shown += async (s, e) =>
                    {
                        try
                        {
                            // The launcher hides the test console. Windows can apply that startup
                            // setting to the first Form too, preventing keyboard focus and painting.
                            if (!IsWindowVisible(window.Handle)) ShowWindow(window.Handle, 4);
                            if (!offscreen) Assert(IsWindowVisible(window.Handle), "test desktop window is visible");
                            window.Activate();
                            Assert(window.Active == window.Panes[2] && window.ActiveControl == window.Panes[2].List,
                                   "keyboard starts in the restored third pane");
                            if (tabsOnly || moveOnly)
                            {
                                if (moveOnly) await CheckFolderMove(); else await CheckManyTabs();
                                window.Close();
                                return;
                            }
                            if (feedbackOnly)
                            {
                                await CheckMoveFeedback();
                                window.Close();
                                return;
                            }
                            CheckLongHistory();
                            await CheckSideButtons(window);
                            await CheckPaneLabelClick(window);
                            await CheckInactivePaneClick(window);
                            await CheckDriveMenu(window);
                            if (!offscreen) await CheckOpenPreviewChanges(window);
                            await CheckPopupCommands(window);
                            if (!offscreen) await CheckNavigationFromInputs(window);
                            await Test(window, profile);
                            await CheckFileIcons(window);
                            await CheckTabFilters(window);
                            await CheckRecoveryAndDrops(window);
                            await CheckReleaseWorkflow();
                            await CheckMenus();
                            await CheckWorkspaces();
                            await CheckBufferedCopy();
                            if (!offscreen) await CheckManyTabs();
                            if (!offscreen) await CheckFolderMove();
                            if (!offscreen) await CheckSaveAndClose();
                        }
                        catch (Exception ex)
                        {
                            failure = ex;
                            Console.Error.WriteLine(ex);
                        }
                        if (window.IsTransferring) await Task.WhenAny(Task.Delay(10000), WaitForTransfers(window));
                        window.Close();
                    };
                    Application.Run(window);
                }
                if (failure != null)
                    throw failure;
                if (feedbackOnly) { Console.WriteLine("COMPLETE feedback only"); return 0; }
                if (moveOnly) { Console.WriteLine("COMPLETE move only"); return 0; }
                if (tabsOnly) { Console.WriteLine("COMPLETE many tabs only"); return 0; }
                if (!offscreen)
                {
                    var info = new ProcessStartInfo(app) { UseShellExecute = false };
                    info.EnvironmentVariables["TABEXPLORER_PROFILE"] = Path.GetDirectoryName(profile);
                    using (var process = Process.Start(info))
                    {
                        try
                        {
                            var clock = Stopwatch.StartNew();
                            while (process.MainWindowHandle == IntPtr.Zero && clock.ElapsedMilliseconds < 12000)
                            {
                                System.Threading.Thread.Sleep(100);
                                process.Refresh();
                            }
                            Assert(process.MainWindowHandle != IntPtr.Zero,
                                   "release EXE opened with saved session");
                            if (Environment.OSVersion.Version >= new Version(10, 0, 15063))
                            {
                                var context = GetWindowDpiAwarenessContext(process.MainWindowHandle);
                                Assert(AreDpiAwarenessContextsEqual(context, (IntPtr)(-4)),
                                    "release window uses PerMonitorV2 at " + GetDpiForWindow(process.MainWindowHandle) + " DPI");
                            }
                            System.Threading.Thread.Sleep(800);
                            process.CloseMainWindow();
                            Assert(process.WaitForExit(10000) && process.ExitCode == 0,
                                   "release EXE graceful exit");
                            var session = Session.Load(profile);
                            Assert(session.Panes[0].Index == 1 &&
                                       session.Panes[0].Current.Path.EndsWith("子フォルダー"),
                                   "restart preserved active child");
                        }
                        finally
                        {
                            if (!process.HasExited)
                                process.Kill();
                        }
                    }
                }
                // A timing miss must not skip the independent recovery and release-EXE checks.
                var clicks = pulse.OrderBy(v => v).ToArray();
                Assert(clicks[(int)((clicks.Length - 1) * .95)] <= 200 && clicks.Last() < 1000,
                       "click latency objective in this run");
                Console.WriteLine(offscreen ? "OFFSCREEN SUBSET COMPLETE" : "COMPLETE");
                return 0;
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                return 1;
            }
        }
        [DllImport("user32.dll")]
        static extern IntPtr GetWindowDpiAwarenessContext(IntPtr window);
        [DllImport("user32.dll")]
        static extern bool AreDpiAwarenessContextsEqual(IntPtr left, IntPtr right);
        [DllImport("user32.dll")]
        static extern uint GetDpiForWindow(IntPtr window);

        static async Task InlineName(Pane pane, string value, Action<Control, TextBox> edit = null)
        {
            pane.List.Focus();
            var window = (MainWindow)pane.FindForm();
            Command(window, Keys.F2);
            var box = pane.List.Controls.OfType<TextBox>().Single(b => b.Name == "inlineRename");
            Assert(box.Focused && box.FindForm() == window && !Application.OpenForms.Cast<Form>().Any(f => f.Text == "名前の変更"),
                   "F2 edits the name inside the file list");
            if (edit == null) box.Text = value;
            else edit(pane.List, box);
            if (value != null) Assert(Actions.NameError(box.Text).Length == 0, "valid name can be confirmed");
            SendMessage(box.Handle, 0x0100, (IntPtr)(value == null ? Keys.Escape : Keys.Enter), IntPtr.Zero);
            await Until(() => !window.IsTransferring, 6000, "inline name operation finished");
        }

        static async Task CreateInline(Pane p, string value, Action<FolderEntryBar, TextBox> edit = null)
        {
            p.List.Focus();
            var owner = (MainWindow)p.FindForm();
            Command(owner, Keys.Control | Keys.Shift | Keys.N);
            var bar = p.Controls.OfType<FolderEntryBar>().Single();
            var box = bar.Input;
            Assert(box.Focused && box.FindForm() == owner && bar.Bottom <= p.List.Top,
                "folder input is focused inside the destination pane above the list");
            if (edit != null) edit(bar, box);
            if (value == null) bar.CancelButton.PerformClick();
            else
            {
                box.Text = value;
                Assert(bar.CreateButton.Enabled, "valid name can be confirmed");
                bar.CreateButton.PerformClick();
            }
            await Until(() => bar.IsDisposed, 5000, "folder editor dismissed");
        }
        static void DropFiles(Pane pane, string[] paths, int keys, Control destination = null, int? releaseKeys = null)
        {
            var list = destination ?? pane.List;
            var point = list.PointToScreen(new Point(10, list.ClientSize.Height - 8));
            var args = new DragEventArgs(new DataObject(DataFormats.FileDrop, paths), keys, point.X, point.Y,
                                         DragDropEffects.Copy | DragDropEffects.Move, DragDropEffects.None);
            foreach (var name in new[] { "OnDragEnter", "OnDragDrop" })
            {
                typeof(Control)
                    .GetMethod(name, System.Reflection.BindingFlags.Instance |
                                         System.Reflection.BindingFlags.NonPublic)
                    .Invoke(list, new object[] { args });
                if (name == "OnDragEnter" &&
                    args.Effect != ((keys & 8) != 0 ? DragDropEffects.Copy : DragDropEffects.Move))
                    throw new Exception("Wrong drop effect");
                if (name == "OnDragEnter" && releaseKeys.HasValue)
                    args = new DragEventArgs(args.Data, releaseKeys.Value, args.X, args.Y, args.AllowedEffect, args.Effect);
            }
        }
        [DllImport("user32.dll")]
        static extern bool PostMessage(IntPtr h, int m, IntPtr w, IntPtr l);
        sealed class ClickProbe : NativeWindow
        {
            public TaskCompletionSource<bool> Ack;
            public ListView List;
            public int Expected;
            protected override void WndProc(ref Message m)
            {
                if (m.Msg == 0x8321)
                {
                    List.Update();
                    Ack.TrySetResult(List.SelectedIndices.Contains(Expected));
                    return;
                }
                base.WndProc(ref m);
            }
        }
        static async Task Test(MainWindow w, string profile)
        {
            var initial = Stopwatch.StartNew();
            await Until(() => w.Panes.All(p => p.List.VirtualListSize >= 300), 20000, "4 panes");
            // No WM_PAINT on the service desktop. Request the first virtual rows explicitly.
            if (offscreen) foreach (var paneToPaint in w.Panes)
                for (int row = 0; row < 2; row++) GC.KeepAlive(paneToPaint.List.Items[row].ImageIndex);
            Assert(w.Model.Panes.Sum(p => p.Tabs.Count) == 35, "restore 35 tabs, 4 thumbnail folders");
            await Until(() => w.Panes.All(p => p.List.LargeImageList.Images.Count > 2), 20000,
                        "JPEG/PNG thumbnail display");
            Console.WriteLine("All four panes have a thumbnail after Shown ms=" +
                              initial.ElapsedMilliseconds);
            string src = w.Panes[0].Tab.Path, target = w.Panes[1].State.Tabs[1].Path,
                   child = Path.Combine(src, "子フォルダー");
            using (var thumb = Pictures.Read(Path.Combine(src, "001.png")))
                Assert(thumb.GetPixel(60, 50).A > 0, "decoded PNG pixels");
            using (var thumb = Pictures.Read(Path.Combine(src, "000.jpg")))
                Assert(thumb.GetPixel(60, 50).A > 0, "decoded JPEG pixels");
            using (var captured = new Bitmap(w.ClientSize.Width, w.ClientSize.Height))
            {
                foreach (Control control in w.Controls)
                    if (control.Visible) control.DrawToBitmap(captured, control.Bounds);
                captured.Save(Path.Combine(root, "window.png"));
            }
            var p0 = w.Panes[0];
            p0.Open(child);
            await Until(() => p0.Tab.Path == child, 3000, "pinned child");
            Assert(p0.State.Index == 1 && p0.State.Tabs[0].Pinned && !p0.Tab.Pinned,
                   "pinned child opens adjacent and unpinned");
            w.LayoutMode(1);
            Assert(w.Panes.Count(x => x.Live) == 1, "single visible reader");
            w.LayoutMode(3);
            Assert(w.Panes[1].Top > w.Panes[0].Top, "vertical split");
            w.LayoutMode(2);
            Assert(w.Panes[1].Left > w.Panes[0].Left, "horizontal split");
            w.LayoutMode(4);
            p0.SelectTab(p0.State.Tabs[0]);
            await Until(() => p0.List.VirtualListSize == 301, 10000, "revisit");
            p0.SetView(false);
            // Hold the enumeration after the original sort/filter was captured.
            // A late result must still obey the settings chosen during that read.
            var heldReaders = Pane.ReadersFor(p0.Tab.Path);
            int originalOrder = p0.Tab.SortColumn;
            bool originalDirection = p0.Tab.Descending;
            var jpegNames = Directory.GetFiles(src, "*.jpg").Select(f => Path.GetFileName(f))
                .OrderByDescending(f => f, Pane.FileNames).ToArray();
            await heldReaders.WaitAsync();
            await heldReaders.WaitAsync();
            try
            {
                p0.Reload(false);
                p0.Filter("*.jpg");
                p0.SortRows(0,true);
            }
            finally { heldReaders.Release(2); }
            await Until(() => p0.List.VirtualListSize == jpegNames.Length, 10000, "in-flight filter");
            Assert(jpegNames.Length > 1 && p0.List.Items[0].Text == jpegNames[0] &&
                p0.List.Items[jpegNames.Length-1].Text == jpegNames.Last(), "latest sort and filter win during scan");
            p0.SortRows(originalOrder,originalDirection);
            p0.Filter("000.jpg");
            Assert(p0.List.VirtualListSize == 1, "name filter");
            p0.List.SelectedIndices.Add(0);
            p0.SelectTab(p0.State.Tabs[1]);
            p0.SelectTab(p0.State.Tabs[0]);
            await Until(() => p0.Selection().Length == 1, 10000, "selection restore");
            p0.Filter("");
            p0.SetView(true);
            p0.List.EnsureVisible(85);
            p0.List.Update();
            p0.Remember();
            string anchor = p0.Tab.Anchor;
            int offset = p0.Tab.AnchorY;
            p0.SelectTab(p0.State.Tabs[1]);
            p0.SelectTab(p0.State.Tabs[0]);
            await Until(() => p0.List.VirtualListSize == 301, 10000, "thumbnail revisit");
            p0.Remember();
            Assert(anchor != null && p0.Tab.Anchor == anchor && Math.Abs(p0.Tab.AnchorY - offset) < 4,
                   "thumbnail scroll position restored");
            p0.SetView(false);
            p0.List.TopItem = p0.List.Items[123];
            int firstDetail = p0.List.TopItem.Index;
            p0.Tab.AnchorY = -120; // former partial thumbnail row from an older session
            p0.SetView(true);
            Assert(p0.Tab.AnchorY == 0 && Math.Abs(p0.List.GetItemRect(firstDetail).Top) < 5,
                   "details to pictures drops the previous thumbnail offset");
            p0.AddTab(Path.Combine(root, "missing-folder"), false);
            await Until(() => p0.Status.Text.StartsWith("開けません"), 5000,
                        "missing folder feedback");
            var retryLink = p0.List.Controls.OfType<LinkLabel>().Single();
            Assert(retryLink.Visible && retryLink.Links.Count == 1 &&
                Object.Equals(retryLink.Links[0].LinkData, "retry"), "missing folder offers reload");
            p0.CloseTab(p0.Tab);
            await Until(() => !retryLink.Visible, 5000, "closing failed tab clears retry action");
            var pane = w.Panes[1];
            pane.SelectTab(pane.State.Tabs[1]);
            await Until(() => pane.List.VirtualListSize == 0, 5000, "destination");
            string image = Path.Combine(src, "000.jpg"), copied = Path.Combine(target, "000.jpg");
            Assert(await w.TransferAsync(new[] { image }, target, false, false), "Windows shell copy");
            Assert(File.ReadAllBytes(image).SequenceEqual(File.ReadAllBytes(copied)), "copy bytes");
            await Until(() => pane.List.VirtualListSize == 1, 8000, "destination watcher");
            var archiveDir = Path.Combine(root, "archive-test");
            Directory.CreateDirectory(archiveDir);
            Assert(await w.TransferAsync(new[] { copied }, archiveDir, true, false), "Windows shell move");
            Assert(!File.Exists(copied) && File.Exists(Path.Combine(archiveDir, "000.jpg")),
                   "move source and destination");
            await Until(() => pane.List.VirtualListSize == 0, 8000, "move watcher");
            if (!offscreen)
            {
                await CreateInline(pane, "作業");
                await Until(() =>
                                Directory.Exists(Path.Combine(target, "作業")) && pane.List.VirtualListSize == 1,
                            5000, "new folder");
                pane.List.SelectedIndices.Add(0);
                await InlineName(pane, "整理先");
                await Until(() => Directory.Exists(Path.Combine(target, "整理先")), 5000, "renamed folder");
                Assert(!Directory.Exists(Path.Combine(target, "作業")), "new folder and F2 rename");
                Assert(await w.TransferAsync(new[] { Path.Combine(target, "整理先") }, archiveDir, true, false),
                       "move renamed test folder");
            }
            if (!File.Exists(Path.Combine(target, "marker.txt")))
                File.WriteAllText(Path.Combine(target, "marker.txt"), "test");
            File.WriteAllText(Path.Combine(target, "second.txt"), "test");
            await Until(() => pane.List.VirtualListSize == 2, 8000, "markers");
            byte[] buffer = new byte[1024 * 1024];
            new Random(7).NextBytes(buffer);
            string load = Path.Combine(root, "copy-load.bin");
            using (var f = File.Create(load))
            {
                for (int i = 0; i < 96; i++)
                    f.Write(buffer, 0, buffer.Length);
                f.Flush(true);
            }
            var stop = new System.Threading.CancellationTokenSource();
            var ticker = Stopwatch.StartNew();
            double prev = 0;
            int copying = 0, duringCopy = 0;
            var probe = new ClickProbe { List = pane.List };
            IntPtr list = pane.List.Handle;
            probe.AssignHandle(list);
            var points = new[] { 0, 1 }
                             .Select(i => (IntPtr)(((pane.List.GetItemRect(i).Top + 5) << 16) | 10))
                             .ToArray();
            var monitoring = Task.Run(async delegate {
                while (!stop.IsCancellationRequested)
                {
                    await Task.Delay(30);
                    if (stop.IsCancellationRequested)
                        break;
                    int i = pulse.Count % 2;
                    probe.Expected = i;
                    probe.Ack = new TaskCompletionSource<bool>();
                    double start = ticker.Elapsed.TotalMilliseconds;
                    PostMessage(list, 0x201, (IntPtr)1, points[i]);
                    PostMessage(list, 0x202, IntPtr.Zero, points[i]);
                    PostMessage(list, 0x8321, IntPtr.Zero, IntPtr.Zero);
                    if (!await probe.Ack.Task)
                        throw new Exception("Test click did not select its row");
                    pulse.Add(ticker.Elapsed.TotalMilliseconds - start);
                    if (System.Threading.Volatile.Read(ref copying) == 1)
                        duringCopy++;
                }
            });
            var diskCopy =
                Task.Run(() =>
                         {
                             System.Threading.Volatile.Write(ref copying, 1);
                             try
                             {
                                 using (var a = File.OpenRead(load)) using (
                                     var b = new FileStream(load + ".copy", FileMode.Create, FileAccess.Write,
                                                            FileShare.None, 65536, FileOptions.WriteThrough))
                                 {
                                     a.CopyTo(b, 65536);
                                     b.Flush(true);
                                 }
                             }
                             finally
                             {
                                 System.Threading.Volatile.Write(ref copying, 0);
                             }
                         });
            for (int i = 0; i < 22; i++)
            {
                p0.SelectTab(p0.State.Tabs[1]);
                p0.SelectTab(p0.State.Tabs[0]);
                await Task.Delay(85);
            }
            await diskCopy;
            stop.Cancel();
            await monitoring;
            probe.ReleaseHandle();
            var sorted = pulse.OrderBy(v => v).ToList();
            Assert(sorted.Count > 10, "click samples");
            prev = sorted[(int)((sorted.Count - 1) * .95)];
            Console.WriteLine("CLICK n={0} p95_ms={1:F1} max_ms={2:F1} over_1s={3} during_copy={4}",
                              pulse.Count, prev, sorted.Last(), sorted.Count(v => v >= 1000), duringCopy);
            Assert(duringCopy > 0, "clicks during write-through HDD copy");
            var mem = new List<long>();
            for (int j = 0; j < 3; j++)
            {
                for (int i = 0; i < 16; i++)
                {
                    p0.AddTab(child, true);
                    p0.CloseTab(p0.Tab);
                    await Task.Delay(20);
                }
                await Task.Delay(250);
                GC.Collect();
                GC.WaitForPendingFinalizers();
                mem.Add(Process.GetCurrentProcess().PrivateMemorySize64 / 1048576);
            }
            Console.WriteLine("PRIVATE_MiB " + String.Join(", ", mem));
            Assert(mem.Last() - mem.First() < 48, "bounded repeated open/close");
            p0.SelectTab(p0.State.Tabs[1]);
            await Task.Delay(850);
            var restored = Session.Load(profile);
            Assert(restored.Panes[0].Current.Path == child && restored.Panes[0].Tabs[0].Pinned,
                   "saved active child and pinned parent");
            var sourceFiles = new[] { "002.jpg", "003.png" }.Select(n => Path.Combine(src, n)).ToArray();
            var destFiles = sourceFiles.Select(n => Path.Combine(target, Path.GetFileName(n))).ToArray();
            DropFiles(pane, sourceFiles, 8, releaseKeys: 0);
            await Until(() => !w.IsTransferring && destFiles.All(File.Exists), 8000, "two-file Ctrl-drop copy");
            Assert(sourceFiles.All(File.Exists), "copy preview survives Ctrl release at drop");
            DropFiles(p0, destFiles, 4);
            await Until(() => !w.IsTransferring && destFiles.All(n => !File.Exists(n)), 8000, "two-file Shift-drop move");
            foreach (var n in sourceFiles)
                Assert(File.ReadAllBytes(n).SequenceEqual(
                           File.ReadAllBytes(Path.Combine(child, Path.GetFileName(n)))),
                       "drop bytes " + Path.GetFileName(n));
            await CheckTabSortingAndDrops(w, src);
            if (offscreen) return;
            await CheckImageWorkflow(w);
            await CheckSelectionAndRename(w);
            await CheckDailyUse(w);
            await CheckPaneTargets(w);
            await CheckFolderPaths(w);
            await CheckLiveUpdates(w);
            await CheckFolderPictures(w);
            await NativeMenu.Check(app, archiveDir);
        }
        static async Task CheckTabSortingAndDrops(MainWindow w, string images)
        {
            var pane = w.Panes[2];
            var original = pane.Tab;
            var saved = pane.State.Tabs[2];
            var tabButton = pane.Controls.OfType<FlowLayoutPanel>().Single().Controls
                                .OfType<Button>().Single(b => b.Tag == saved);
            string[] files = {"page10.jpg", "page2.jpg"};
            var inputs = files.Select(n => Path.Combine(root, n)).ToArray();
            foreach (string path in inputs) File.Copy(Path.Combine(images, "000.jpg"), path);
            var copies = files.Select(n => Path.Combine(saved.Path, n)).ToArray();
            DropFiles(pane, inputs, 8, tabButton);
            await Until(() => !w.IsTransferring && copies.All(File.Exists), 8000, "copy to background tab");
            Assert(pane.Tab == original && inputs.All(File.Exists), "tab drop kept the source and active tab");
            foreach (var unsafeSource in new[] { copies, new[]{saved.Path}, new[]{Path.GetDirectoryName(saved.Path)} })
            {
                var invalid = new DragEventArgs(new DataObject(DataFormats.FileDrop, unsafeSource), 4, 0, 0,
                    DragDropEffects.Copy | DragDropEffects.Move, DragDropEffects.Move);
                typeof(Control).GetMethod("OnDragEnter", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                    .Invoke(tabButton, new object[] { invalid });
                Assert(invalid.Effect == DragDropEffects.None, "self or descendant move rejected");
            }
            pane.SelectTab(saved);
            await Until(() => pane.List.VirtualListSize == 2, 5000, "open drop destination");
            Assert(pane.List.Items[0].Text == "page2.jpg", "numeric file-name order");
            pane.Filter("page2");
            pane.List.SelectedIndices.Add(0);
            var status = pane.Status;
            await Until(() => status.Text.Contains("1 / 2") && status.Text.Contains("1 件選択"), 2500, "filter and selection count");
            pane.CloseTab(saved);
            pane.ReopenTab();
            await Until(() => pane.Selection().Length == 1, 5000, "reopened tab selection");
            Assert(pane.Tab == saved && pane.State.Index == 2 && pane.Tab.Filter == "page2", "reopen at previous position with filter");
            var receiver = w.Panes[3];
            var otherTab = receiver.Tab;
            int slot = pane.State.Index;
            bool couldReopen = pane.CanReopenTab;
            if (!offscreen) w.ShowPreview(pane, pane.Selection(), 0, true);
            receiver.MoveTabHere(pane, saved, 0);
            await Until(() => receiver.Selection().Length == 1, 5000, "tab transfer restores filtered selection");
            Assert(receiver.Tab == saved && w.Active == receiver && saved.Filter == "page2" &&
                   !pane.State.Tabs.Contains(saved) && couldReopen == pane.CanReopenTab,
                   "cross-pane transfer keeps tab identity without adding a closed tab");
            if (!offscreen)
            {
                var preview = Application.OpenForms.OfType<PicturePreview>().Single();
                var pick = preview.Controls.OfType<ToolStrip>().SelectMany(b => b.Items.OfType<ToolStripButton>())
                    .Single(b => b.AccessibleName == "この画像の選択を切り替える");
                await Until(() => pick.Enabled && pick.Checked, 3000, "preview follows moved tab");
                pick.PerformClick();
                Assert(receiver.Selection().Length == 0, "preview unselects on new pane");
                pick.PerformClick();
                Assert(receiver.Selection().Length == 1, "preview reselects on new pane");
                preview.Close();
            }
            pane.MoveTabHere(receiver, saved, slot);
            await Until(() => pane.Selection().Length == 1, 5000, "tab selection returns to original pane");
            receiver.SelectTab(otherTab);
            pane.FocusFiles();
            pane.Filter("");
            var moveTo = pane.State.Tabs[3];
            var moveButton = pane.Controls.OfType<FlowLayoutPanel>().Single().Controls
                                 .OfType<Button>().Single(b => b.Tag == moveTo);
            DropFiles(pane, copies, 4, moveButton);
            await Until(() => !w.IsTransferring && copies.All(n => !File.Exists(n)), 8000, "move to background tab");
            foreach (var path in inputs)
                Assert(File.ReadAllBytes(path).SequenceEqual(File.ReadAllBytes(Path.Combine(moveTo.Path, Path.GetFileName(path)))), "tab-drop contents");
            foreach (var p in w.Panes) p.SetView(false);
            var timer = (Timer)typeof(MainWindow).GetField("pictures", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(w);
            await Until(() => !timer.Enabled, 2500, "idle thumbnail scheduler");
            pane.SelectTab(moveTo);
            pane.SetView(true);
            // Resizing can replace the image list, so verify the two actual rows.
            await Until(() => pane.List.VirtualListSize == 2 && pane.List.Items[0].ImageIndex >= 2 &&
                pane.List.Items[1].ImageIndex >= 2, 5000, "thumbnail scheduler resumed");
            pane.SelectTab(original);
        }
    }
}
