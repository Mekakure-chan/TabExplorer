using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TabExplorer
{
    static partial class Check
    {
        // Wait for the target window to handle both keyboard messages before continuing.
        sealed class KeyBarrier : NativeWindow
        {
            const int Complete = 0x8342;
            readonly TaskCompletionSource<bool> handled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            protected override void WndProc(ref Message msg)
            {
                if (msg.Msg == Complete) { handled.TrySetResult(true); return; }
                base.WndProc(ref msg);
            }
            public async Task Press(Control target, Keys key, bool repeat = false)
            {
                IntPtr handle = target.Handle;
                AssignHandle(handle);
                try
                {
                    PostMessage(handle, 0x100, (IntPtr)key, (IntPtr)(repeat ? 0x40000001 : 1));
                    PostMessage(handle, 0x101, (IntPtr)key, (IntPtr)unchecked((int)0xc0000001));
                    PostMessage(handle, Complete, IntPtr.Zero, IntPtr.Zero);
                    if (await Task.WhenAny(handled.Task, Task.Delay(4000)) != handled.Task)
                        throw new Exception("Keyboard messages did not reach " + target.AccessibleName);
                }
                finally { ReleaseHandle(); }
            }
        }

        static async Task CheckPreviewTiming(MainWindow window, Pane pane)
        {
            var filter = window.Controls.OfType<ToolStrip>().Single().Items.OfType<ToolStripControlHost>()
                .Select(i => i.Control).OfType<TextBox>().Single(b => b.AccessibleName == "名前で絞り込み");
            Func<PicturePreview> current = () => window.OwnedForms.OfType<PicturePreview>().SingleOrDefault();
            Func<string, Task> enter = async name => {
                Command(window, Keys.Control | Keys.F);
                filter.Text = name;
                await new KeyBarrier().Press(filter, Keys.Enter);
            };
            var failures = new List<string>();
            Action<bool,string> check = (ok, label) => {
                Console.WriteLine((ok ? "PASS " : "FAIL ") + label);
                if (!ok) failures.Add(label);
            };
            for (int i = 0; i < 24; i++)
            {
                string name = i % 2 == 0 ? "photo6.jpg" : "large.png";
                await enter(name);
                await new KeyBarrier().Press(pane.List, Keys.Space);
                await Until(() => current() != null && current().Text.StartsWith(name) &&
                    current().Controls.OfType<PictureBox>().Single().Image != null, 6000, "filtered preview round " + i);
                var preview = current();
                PostMessage(preview.Handle, 0x100, (IntPtr)Keys.Space, (IntPtr)1);
                await Until(() => preview.IsDisposed, 4000, "Space closes preview");
            }
            Assert(true, "24 filtered Space open/close rounds show intended JPEG and PNG");
            await new KeyBarrier().Press(pane.List, Keys.Space, true);
            check(current() == null, "held closing Space does not reopen preview on return to list");
            if (current() != null) current().Close();

            var readers = Pane.ReadersFor(pane.Tab.Path);
            // Choose a different logical key without requiring a second physical disk.
            char different = Enumerable.Range('A', 26).Select(i => (char)i)
                .First(letter => letter != Char.ToUpperInvariant(pane.Tab.Path[0]));
            var other = Pane.ReadersFor(String.Concat(different, System.IO.Path.VolumeSeparatorChar, System.IO.Path.DirectorySeparatorChar));
            Assert(other != readers, "drive letters have independent listing limits");
            await other.WaitAsync();
            await other.WaitAsync();
            try
            {
                pane.Reload(false);
                await Until(() => pane.List.VirtualListSize > 0, 4000, "local read with both other slots stalled");
                Assert(other.CurrentCount == 0, "local tab loaded while another drive was blocked");
            }
            finally { other.Release(2); }
            foreach (string scenario in new[]{"open", "switch focus", "Escape", "switch tab", "change filter", "no match"})
            {
                await readers.WaitAsync();
                await readers.WaitAsync();
                try
                {
                    pane.Reload(false);
                    await enter(scenario == "no match" ? "missing-photo" : "photo2.jpg");
                    await new KeyBarrier().Press(pane.List, Keys.Space);
                    if (scenario == "switch focus")
                    {
                        window.Panes[0].List.Focus();
                        pane.List.Focus();
                    }
                    if (scenario == "Escape") await new KeyBarrier().Press(pane.List, Keys.Escape);
                    if (scenario == "change filter") await enter("photo3.jpg");
                    if (scenario == "switch tab")
                    {
                        var tab = pane.Tab;
                        pane.SelectTab(pane.State.Tabs.First(t => t != tab));
                        pane.SelectTab(tab);
                    }
                }
                finally { readers.Release(2); }
                var label = pane.Status;
                await Until(() => label.Text.Contains(" / "), 5000, "directory read completed");
                if (scenario == "open")
                {
                    bool opened = current() != null && current().Text.StartsWith("photo2.jpg");
                    check(opened, "Space before listing is ready opens filtered result");
                    if (opened) await Until(() => current().Controls.OfType<PictureBox>().Single().Image != null,
                                             5000, "deferred preview displays pixels");
                }
                else check(current() == null, "no delayed preview after " + scenario);
                if (current() != null) current().Close();
            }
            if (failures.Count > 0) throw new Exception(String.Join(" / ", failures));
        }
    }
}
