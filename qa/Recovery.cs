using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TabExplorer
{
    static partial class Check
    {
        static async Task CheckRecoveryAndDrops(MainWindow window)
        {
            var problems = new List<string>();
            Action<bool, string> check = (ok, label) => {
                if (ok) Assert(true, label);
                else { problems.Add(label); Console.WriteLine("FAIL " + label); }
            };
            var folder = Directory.CreateDirectory(Path.Combine(root, "recovery")).FullName;
            var file = Path.Combine(folder, "session.xml");
            var initial = Session.Load(file);
            var pane = initial.Panes[0];
            pane.Current.Path = folder;
            pane.Current.Pinned = true;
            initial.Save(file);
            byte[] healthy = File.ReadAllBytes(file);
            initial.Layout = 2;
            initial.Save(file);
            File.WriteAllText(file, "<Session/>");
            check(Session.Load(file).Panes[0].Current.Pinned, "empty but valid XML falls back to pinned backup");
            File.WriteAllText(file, "<interrupted");
            var recovered = Session.Load(file);
            check(recovered.Layout == 4 && recovered.Panes[0].Current.Pinned &&
                  recovered.Panes[0].Current.Path == folder, "restore pinned session from backup");
            recovered.Layout = 3;
            bool saveBlocked = false;
            using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                try { recovered.Save(file); }
                catch (IOException) { saveBlocked = true; }
            }
            check(saveBlocked && healthy.SequenceEqual(File.ReadAllBytes(file + ".bak")),
                  "locked session leaves recovered backup available for retry");
            recovered.Save(file);
            check(healthy.SequenceEqual(File.ReadAllBytes(file + ".bak")),
                  "first save after recovery preserves the healthy backup");
            var latest = File.ReadAllBytes(file);
            recovered.Layout = 1;
            recovered.Save(file);
            check(latest.SequenceEqual(File.ReadAllBytes(file + ".bak")), "resume normal backup rotation");

            pane.Tabs.Insert(0, new FolderTab("C:\\bad|tab"));
            pane.Tabs.Add(new FolderTab(Path.Combine(folder, "not-mounted")));
            pane.Index = 1;
            initial.Save(file);
            var restored = Session.Load(file).Panes[0];
            check(restored.Tabs.Count == 2 && restored.Current.Pinned && restored.Current.Path == folder &&
                  restored.Tabs[1].Path.EndsWith("not-mounted"),
                  "discard invalid path while keeping active tab and offline path");

            var targetTab = window.Panes[2].State.Tabs[3];
            var target = window.Panes[2].Controls.OfType<FlowLayoutPanel>().Single().Controls
                               .OfType<Button>().Single(b => b.Tag == targetTab);
            var path = Path.Combine(folder, "copy-only.txt");
            File.WriteAllText(path, "copy-only source");
            var copied = Path.Combine(targetTab.Path, Path.GetFileName(path));
            var data = new DataObject(DataFormats.FileDrop, new[]{path});
            Func<string, int, DragDropEffects> drag = (method, keys) => {
                Point point = target.PointToScreen(Point.Empty);
                var args = new DragEventArgs(data, keys, point.X, point.Y, DragDropEffects.Copy, DragDropEffects.None);
                typeof(Control).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)
                               .Invoke(target, new object[]{args});
                return args.Effect;
            };
            var good = data;
            data = new DataObject(DataFormats.FileDrop, new[]{@"Z:\remote\source.txt", "bad|path"});
            check(drag("OnDragEnter", 0) == DragDropEffects.None && drag("OnDragDrop", 0) == DragDropEffects.None,
                  "malformed second path after another drive rejected before shell transfer");
            data = new DataObject(DataFormats.FileDrop, new[]{path, "relative.txt"});
            check(drag("OnDragOver", 0) == DragDropEffects.None, "relative drop source rejected");
            data = good;
            check(drag("OnDragEnter", 32) == DragDropEffects.None && drag("OnDragDrop", 12) == DragDropEffects.None,
                  "shortcut gesture never falls back to a copy-only transfer");
            check(drag("OnDragEnter", 4) == DragDropEffects.None, "explicit move rejected for a copy-only source");
            check(drag("OnDragEnter", 0) == DragDropEffects.Copy, "copy-only drop accepted on same drive");
            if (drag("OnDragDrop", 0) == DragDropEffects.Copy)
            {
                await Until(() => !window.IsTransferring && File.Exists(copied) && new FileInfo(copied).Length == new FileInfo(path).Length,
                            5000, "copy-only file arrival");
                check(File.ReadAllBytes(path).SequenceEqual(File.ReadAllBytes(copied)), "copy-only drop preserved both files");
            }
            var ownFolder = Directory.CreateDirectory(Path.Combine(folder, "duplicate")).FullName;
            var originals = new[] {Path.Combine(ownFolder, "notes.txt"), Path.Combine(ownFolder, "work")};
            File.WriteAllText(originals[0], "unique");
            Directory.CreateDirectory(Path.Combine(originals[1], "nested"));
            File.WriteAllText(Path.Combine(originals[1], "nested", "item.txt"), "nested");
            string[] lastCopies = null;
            for (int attempt = 1; attempt <= 2; ++attempt)
            {
                var copies = new string[2];
                bool complete = await Actions.Transfer(originals, ownFolder, false, false, copies:copies);
                check(complete && copies.All(p => p != null && Path.GetDirectoryName(p) == ownFolder &&
                      !originals.Contains(p) && (lastCopies == null || !lastCopies.Contains(p))) &&
                      File.ReadAllText(copies[0]) == "unique" &&
                      File.ReadAllText(Path.Combine(copies[1], "nested", "item.txt")) == "nested" &&
                      Directory.GetFileSystemEntries(ownFolder).Length == 2 + 2*attempt,
                      "same-folder paste returns actual file and top-level folder " + attempt);
                lastCopies = copies;
            }
            var linkFolder = Directory.CreateDirectory(Path.Combine(folder, "shortcuts")).FullName;
            var links = new string[2];
            check(await Actions.Transfer(originals, linkFolder, false, false, copies:links, link:true) &&
                  links.All(p => File.Exists(p) && Path.GetExtension(p) == ".lnk" && new FileInfo(p).Length > 0) &&
                  File.Exists(originals[0]) && Directory.Exists(originals[1]), "shortcut drop keeps file and folder");
            var another = new string[2];
            check(await Actions.Transfer(originals, linkFolder, false, false, copies:another, link:true) &&
                  another.All(p => File.Exists(p) && !links.Contains(p)) && Directory.GetFiles(linkFolder).Length == 4,
                  "shortcut drop keeps existing links without temporary files");
            var receipt = new MoveReceipt(2);
            bool failed = false;
            try { await Actions.Transfer(new[]{path, Path.Combine(folder, "vanished.txt")}, targetTab.Path, true, false, receipt); }
            catch (System.Runtime.InteropServices.COMException) { failed = true; }
            catch (IOException) { failed = true; }
            check(failed && File.Exists(path), "missing second source leaves first move unexecuted");
            check(receipt.Completed == 0 && receipt.Paths.Count == 0, "unqueued move records no history");
            var many = Enumerable.Range(0, MoveReceipt.Limit + 4).Select(i => i.ToString()).ToArray();
            var bulk = new MoveReceipt(many.Length);
            for (int i = 1; i < many.Length; i++)
                bulk.Record(i, i == 1 ? null : many[i]);
            bulk.Record(2, many[2]);
            check(bulk.Completed == many.Length - 1 && bulk.Paths.Count == MoveReceipt.Limit &&
                  bulk.Remaining(many).SequenceEqual(new[] { many[0] }), "retry excludes completed items beyond history limit and duplicate callbacks");
            var original = new[] { Path.Combine("A", "photo.jpg"), Path.Combine("B", "photo.jpg") };
            var collision = new MoveReceipt(2);
            collision.Record(1, Path.Combine("Target", "photo (2).jpg"));
            check(collision.Remaining(original).SequenceEqual(original.Take(1)), "retry retains original source identity after collision rename");
            var merge = new MoveReceipt(2);
            merge.BeginMerge(0);
            merge.Record(0, Path.Combine("target", "moved-child.jpg"));
            merge.Record(1, Path.Combine("target", "loose.jpg"));
            merge.FinishMerges(new[] { folder, path }, targetTab.Path);
            check(merge.Completed == 1 && merge.HasUnfinishedMerge &&
                  merge.Remaining(new[] { folder, path }).SequenceEqual(new[] { folder }) &&
                  merge.Paths.Count == 2, "unfinished folder merge retains its source and records completed children");
            check(merge.PartialChildren == 1 && merge.UnfinishedSummary(false).Contains("移動済み") &&
                  merge.UnfinishedSummary(true).Contains("スキップ"), "skip and cancel report already moved children separately");
            var nested = new MoveReceipt(1);
            nested.BeginMerge(0);
            for (int i = 0; i < many.Length; i++) { nested.BeginMerge(0); nested.Record(0, many[i]); }
            nested.FinishMerges(new[] {folder}, targetTab.Path);
            check(nested.PartialChildren == many.Length && nested.Paths.Count == MoveReceipt.Limit,
                  "nested merge count survives repeated notifications and history truncation");
            var empty = new MoveReceipt(2);
            empty.BeginMerge(0);
            empty.BeginMerge(1);
            string confirmed = Directory.CreateDirectory(Path.Combine(folder,"empty-dest","combined")).FullName;
            var old = new[]{Path.Combine(folder,"combined"),Path.Combine(folder,"missing")};
            empty.FinishMerges(old,Path.GetDirectoryName(confirmed));
            check(empty.Completed == 1 && empty.Paths.Single() == confirmed && empty.Remaining(old).Single() == old[1],
                  "empty merged folder appears once and a missing target never completes");
            string compact = "3 件移動 → 仕分け先";
            string full = @"3 件移動 → C:\Photos\旅行\仕分け先";
            string info = "枠 2（右上）　3 項目";
            check(MainWindow.ResultLine(full, compact, info, window.Font, TextRenderer.MeasureText(compact, window.Font).Width)
                == compact, "narrow result preserves action, count and destination folder");
            check(MainWindow.ResultLine(full, compact, info, window.Font, 2048) == full + "　｜　" + info,
                "wide result includes full path and active pane");
            string withSelection = compact + "　｜　7 件選択";
            check(MainWindow.ResultLine(full, compact, info, window.Font, TextRenderer.MeasureText(withSelection, window.Font).Width, 7)
                == withSelection, "new selection stays visible next to a compact move result");
            using (var history = new MoveHistory(window.Font))
            {
                var layout = history.Controls.OfType<TableLayoutPanel>().Single();
                var folders = layout.Controls.OfType<ListBox>().Single(b => b.AccessibleName == "移動先");
                var names = layout.Controls.OfType<ListBox>().Single(b => b.AccessibleName == "移動した項目");
                var fields = layout.Controls.OfType<Panel>().SelectMany(p => p.Controls.OfType<TextBox>()).ToArray();
                var location = fields.Single(t => t.ReadOnly);
                var query = fields.OfType<SearchField>().Single();
                history.ShowMoves(new string[0]);
                check(history.Destination == null && !((Button)history.AcceptButton).Enabled,
                    "empty history cannot open a destination");
                var first = Path.Combine(folder, @"A\同名");
                var second = Path.Combine(folder, @"B\同名");
                history.ShowMoves(new[] { Path.Combine(first, "01.jpg"), Path.Combine(second, "02.jpg"),
                                          Path.Combine(first, "03.jpg") });
                check(folders.Items.Count == 2 && folders.Items[0].ToString().Contains(@"A\同名") &&
                      folders.Items[1].ToString().Contains(@"B\同名") && location.Text == first &&
                      names.Items.Cast<string>().SequenceEqual(new[] { "01.jpg", "03.jpg" }),
                      "history groups repeat moves and disambiguates destination names");
                folders.SelectedIndex = 1;
                check(history.Destination == second && ((Button)history.AcceptButton).Enabled && location.Text == second && names.Items.Cast<string>().Single() == "02.jpg", "history folder selection shows exact names and path");
                check(history.Visit().Selected.Length == 0, "folder-only history opens without selecting other files");
                query.Text = "missing-item";
                check(history.Destination == null && !((Button)history.AcceptButton).Enabled,
                    "empty filter result does not open previous destination");
                query.Clear();
                check(history.Destination == second && location.Text == second,
                    "clearing zero matches restores the previous destination");
                query.Text = @"A\同名　03.JPG";
                check(folders.Items.Count == 1 && folders.Items[0].ToString().Contains(@"A\同名") &&
                    history.Visit().Selected.SequenceEqual(new[] { Path.Combine(first, "03.jpg") }) &&
                    history.Visit().Anchor == history.Visit().FocusedPath && history.Visit().Anchor == Path.Combine(first, "03.jpg"),
                    "history finds a moved item by folder and filename and targets that path");
                query.Text = "no-such-file";
                check(history.Visit() == null && location.Text == "" && names.Items.Count == 0 &&
                    !((Button)history.AcceptButton).Enabled, "no stale history action at zero hits");
                query.Text = "*.jpg";
                var sample = new[] { Path.Combine(first, "img10.jpg"), Path.Combine(first, "img2.jpg"),
                                     Path.Combine(first, "img1.png") };
                history.ShowMoves(sample);
                check(names.Items.Cast<string>().SequenceEqual(new[] { "img2.jpg", "img10.jpg" }),
                    "history uses natural filename order and extension filters");
                names.SetSelected(0, true);
                names.SetSelected(1, true);
                history.ShowMoves(sample.Concat(new[]{ Path.Combine(second, "live.jpg"), Path.Combine(first, "img2.jpg") }));
                check(history.Destination == first && history.Visit().Selected.SequenceEqual(new[]{sample[1],sample[0]}) &&
                    names.Items.Count == 3, "live refresh keeps destination and selected paths, retaining duplicate records");
                query.Clear();
                check(names.SelectedItems.Count == 2 && history.Visit().Selected.SequenceEqual(new[]{sample[1],sample[0]}),
                    "clearing history filter retains explicit choices without expanding repeated moves");
                query.Text = "img1";
                check(names.SelectedItems.Count == 1 && history.Visit().Selected.Single() == sample[0],
                    "narrowing keeps only explicit choices still visible");
                query.Clear();
                check(history.Visit().Selected.Single() == sample[0], "hidden choices do not reappear");
                query.Text = "img1.png";
                check(history.Visit().Selected.Single() == sample[2], "single result is selected automatically");
                query.Clear();
                check(history.Visit().Selected.Length == 0, "changing the history filter clears obsolete selections");
                names.SetSelected(0, true);
                query.Text = "live.jpg";
                query.Clear();
                check(history.Destination == second && history.Visit().Selected.Length == 0,
                    "history never transfers a selection between destinations");
                history.ShowMoves(Enumerable.Range(0, 500).Select(n => Path.Combine(folder, n.ToString(), "item.png")));
                check(folders.Items.Count == 500 && history.Destination == Path.Combine(folder, "499"),
                    "history shows 500 destinations newest first");
            }
            if (problems.Count > 0) throw new Exception(String.Join(" / ", problems));
        }
    }
}
