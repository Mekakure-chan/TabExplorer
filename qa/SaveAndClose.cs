using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TabExplorer
{
    static partial class Check
    {
        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr window, IntPtr processId);
        delegate bool VisitWindow(IntPtr window, IntPtr parameter);
        [DllImport("user32.dll")]
        static extern bool EnumThreadWindows(uint thread, VisitWindow visit, IntPtr parameter);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetWindowText(IntPtr window, StringBuilder text, int length);
        [DllImport("user32.dll")]
        static extern IntPtr GetDlgItem(IntPtr hwnd, int id);

        static Task<bool> ChooseCloseAnswer(IntPtr owner, int answer)
        {
            uint thread = GetWindowThreadProcessId(owner, IntPtr.Zero);
            return Task.Run(async () => {
                var clock = Stopwatch.StartNew();
                while (clock.ElapsedMilliseconds < 6000)
                {
                    bool? offered = null;
                    EnumThreadWindows(thread, delegate(IntPtr dialog, IntPtr parameter)
                    {
                        var title = new StringBuilder(80);
                        GetWindowText(dialog, title, title.Capacity);
                        if (title.ToString() != "配置を保存できません") return true;
                        var button = GetDlgItem(dialog, answer);
                        bool found = button != IntPtr.Zero;
                        if (!found) button = GetDlgItem(dialog, 1); // Acknowledge old OK-only dialog.
                        if (button != IntPtr.Zero)
                        {
                            PostMessage(dialog, 0x0111, (IntPtr)(found ? answer : 1), button);
                            offered = found;
                            return false;
                        }
                        return true;
                    }, IntPtr.Zero);
                    if (offered.HasValue) return offered.Value;
                    await Task.Delay(30).ConfigureAwait(false);
                }
                throw new Exception("No save-failure dialog owned by the test window");
            });
        }

        static async Task CheckSaveAndClose()
        {
            var dir = Directory.CreateDirectory(Path.Combine(root, "close-check")).FullName;
            var file = Path.Combine(dir, "session.xml");
            var initial = Session.Load(file);
            foreach (var p in initial.Panes) p.Current.Path = dir;
            initial.Save(file);
            var first = File.ReadAllBytes(file);
            initial.Layout = 2;
            initial.Save(file);
            initial.Save(file);
            bool distinctBackup = first.SequenceEqual(File.ReadAllBytes(file + ".bak"));
            Console.WriteLine((distinctBackup ? "PASS " : "FAIL ") + "identical save retains previous distinct layout");

            var child = Directory.CreateDirectory(Path.Combine(dir, "追加タブ")).FullName;
            using (var window = new MainWindow(file))
            {
                window.Show();
                using (File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    window.Panes[0].AddTab(child, false);
                    window.Panes[0].Tab.Pinned = true;
                    await Until(() => window.Controls.OfType<Label>().Any(l => l.Text.Contains("配置を保存できません")),
                                5000, "autosave failure shown");
                    var answer = ChooseCloseAnswer(window.Handle, 7); // No: continue using the window.
                    window.Close();
                    bool offered = await answer;
                    await Until(() => window.IsDisposed || window.Enabled, 4000, "close decision handled");
                    Assert(offered && !window.IsDisposed && window.Panes[0].Tab.Path == child,
                           "save failure offers continuing with unsaved tab intact");
                }
                await Until(() => !window.Controls.OfType<Label>().Any(l => l.Text.Contains("配置を保存できません")),
                            16000, "autosave clears stale error after retry");
                Assert(Session.Load(file).Panes[0].Current.Path == child, "retry saved latest tab without a new edit");
                window.Close();
                await Until(() => window.IsDisposed, 5000, "close after successful retry");
            }
            var restored = Session.Load(file);
            Assert(restored.Panes[0].Current.Pinned && restored.Panes[0].Current.Path == child &&
                   restored.Layout == 2 && Session.Load(file + ".bak").Panes[0].Current.Path == dir,
                   "normal close retains recovered configuration and distinct backup");
            byte[] beforeDiscard;
            using (var window = new MainWindow(file))
            {
                window.Show();
                using (File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    window.LayoutMode(3);
                    await Until(() => window.Controls.OfType<Label>().Any(l => l.Text.Contains("配置を保存できません")),
                                5000, "failed autosave while browsing");
                }
                await Until(() => !window.Controls.OfType<Label>().Any(l => l.Text.Contains("配置を保存できません")),
                            16000, "automatic retry while browsing");
                Assert(Session.Load(file).Layout == 3, "autosave recovers without close or further edits");
                beforeDiscard = File.ReadAllBytes(file);
                using (File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    window.LayoutMode(4);
                    var answer = ChooseCloseAnswer(window.Handle, 6); // Yes: discard unsaved layout.
                    window.Close();
                    Assert(await answer, "explicit discard offered");
                    await Until(() => window.IsDisposed, 5000, "close after discard");
                }
            }
            Assert(beforeDiscard.SequenceEqual(File.ReadAllBytes(file)), "discard leaves saved profile intact");
            Assert(distinctBackup, "backup rotates only for a change");
            var info = new ProcessStartInfo(app) { UseShellExecute = false };
            info.EnvironmentVariables["TABEXPLORER_PROFILE"] = dir;
            using (var fileLock = File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            using (var process = Process.Start(info))
            {
                try
                {
                    await Until(() => { process.Refresh(); return process.MainWindowTitle == "配置を読み込めません"; },
                        7000, "locked profile startup shows retry");
                    IntPtr dialog = process.MainWindowHandle;
                    IntPtr retry = GetDlgItem(dialog, 4);
                    Assert(retry != IntPtr.Zero, "launch waits for the original session");
                    fileLock.Close();
                    PostMessage(dialog, 0x0111, (IntPtr)4, retry);
                    string expectedTitle = "TabExplorer v" + FileVersionInfo.GetVersionInfo(app).ProductVersion;
                    await Until(() => { process.Refresh(); return process.MainWindowTitle == expectedTitle; },
                        7000, "retry starts release EXE with its product version in the title");
                    IntPtr original = process.MainWindowHandle;
                    using (var again = Process.Start(info))
                    {
                        try
                        {
                            await Until(() => again.HasExited, 6000, "same-profile second launch exits without a prompt");
                            process.Refresh();
                            Assert(again.ExitCode == 0 && !process.HasExited && process.MainWindowHandle == original,
                                "same-profile launch keeps the original window");
                        }
                        finally { if (!again.HasExited) again.Kill(); }
                    }
                    process.CloseMainWindow();
                    await Until(() => process.HasExited, 7000, "release exits after startup retry");
                    Assert(process.ExitCode == 0 && beforeDiscard.SequenceEqual(File.ReadAllBytes(file)),
                        "locked-profile retry kept latest settings byte-identical");
                }
                finally { if (!process.HasExited) process.Kill(); }
            }
        }
    }
}
