using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TabExplorer
{
    static partial class Check
    {
        static async Task CheckFolderMove()
        {
            string dir = Directory.CreateDirectory(Path.Combine(root, "folder-move")).FullName;
            string file = Path.Combine(dir,"session.xml");
            var model = Session.Load(file);
            string source = Directory.CreateDirectory(Path.Combine(dir,"受入")).FullName;
            string dest = Directory.CreateDirectory(Path.Combine(dir,"保存")).FullName;
            string folder = Path.Combine(source,"写真");
            string similar = Directory.CreateDirectory(folder + "-別").FullName;
            string child = Directory.CreateDirectory(Path.Combine(folder,"イベント")).FullName;
            string nested = Directory.CreateDirectory(Path.Combine(child,"日別")).FullName;
            string target = Path.Combine(dest,"写真");
            string moved = Path.Combine(target,"イベント");
            string txt = Path.Combine(child,"記録.txt");
            File.WriteAllText(txt,"sample-1234");
            File.WriteAllText(Path.Combine(child,"other.log"),"unmatched");
            for (int i = 0; i < 4; ++i) {
                var p = model.Panes[i];
                p.Tabs.Clear();
                for (int j = 0; j < 16; ++j)
                    p.Tabs.Add(new FolderTab(j == 0 ? new[]{source,dest,child,similar}[i] : similar));
                if (i == 0)
                {
                    p.Tabs[0].Alias = "受け入れ";
                    for (int j = 1; j < 16; j++) p.Tabs[j].Alias = "資料番号" + j;
                }
                p.Index = 0;
            }
            model.Active = 2;
            var open = model.Panes[2].Current;
            open.Filter = "*.txt";
            open.Alias = "作業";
            open.TabColor = 4;
            var pinned = model.Panes[3].Tabs[3];
            pinned.Path = folder;
            pinned.Pinned = true;
            model.Cache.Excluded = new[]{ child, similar };
            model.Favorites.Add(child);
            model.TabSets.Add(TabSet.Capture(model, "記録"));
            model.PreviousSet = TabSet.Capture(model, "前回");
            model.Save(file);
            using (var w = new MainWindow(file))
            {
                w.Show();
                w.Activate();
                var pane = w.Panes[2];
                await Until(() => RowNamed(pane,"記録.txt") >= 0 && RowNamed(w.Panes[0],"写真") >= 0, 7000,"folder move fixture");
                w.Size = new System.Drawing.Size(880,570);
                var shortStrip = w.Panes[0].Controls.OfType<TabStrip>().Single();
                Assert(shortStrip.Height <= shortStrip.RowHeight * 2 + shortStrip.Padding.Vertical &&
                    shortStrip.ClientRectangle.Contains(shortStrip.Controls.OfType<FolderButton>().Single(b => b.Current).Bounds) &&
                    w.Panes[0].Controls.OfType<Button>().Any(b => b.Visible && b.AccessibleName == "この枠のタブ一覧"),
                    "short split limits the tab rows and keeps the current tab and tab list visible");
                w.Size = new System.Drawing.Size(1220,688);
                // Some desktops cap the window at the screen width. Reproduce the same
                // 600 px pane by widening the left column, keeping all four panes live.
                if (w.ClientSize.Width < 1200)
                {
                    w.Model.Across = 600.0 / (w.ClientSize.Width - 5);
                    w.LayoutMode(4);
                }
                await Task.Delay(270);
                var strip = w.Panes[0].Controls.OfType<TabStrip>().Single();
                var shownTabs = strip.Controls.OfType<FolderButton>().ToArray();
                var tools = w.Panes[0].Controls.OfType<Button>().Where(b => b.AccessibleName == "新しいタブ" ||
                    b.AccessibleName == "この枠のタブ一覧").ToArray();
                Assert(shownTabs.Length == 16 && !strip.VerticalScroll.Visible && !strip.HorizontalScroll.Visible &&
                    shownTabs.All(b => b.Visible && strip.ClientRectangle.Contains(b.Bounds)) &&
                    tools.Length == 2 && tools.All(t => t.Visible && w.Panes[0].ClientRectangle.Contains(t.Bounds) &&
                        shownTabs.All(b => !t.Bounds.IntersectsWith(new System.Drawing.Rectangle(strip.Left+b.Left,
                            strip.Top+b.Top, b.Width, b.Height)))) && !tools[0].Bounds.IntersectsWith(tools[1].Bounds),
                    "three fitting rows retain all 16 tabs and separate add and list buttons after widening" +
                    " (client " + w.ClientSize + ", pane " + w.Panes[0].ClientSize + ", strip " + strip.ClientSize + ")");
                pane.AddTab(nested,false);
                pane.CloseTab(pane.Tab);
                pane.Navigate(nested);
                pane.History(false);
                await Until(() => pane.List.VirtualListSize == 1, 5000, "filtered tab before move");
                pane.List.SelectedIndices.Add(0);
                pane.FocusFiles();
                var sample = new MoveReceipt(4);
                var candidates = new[]{folder,similar,Path.Combine(source,"未完了"),Path.Combine(source,"不明")};
                var outcomes = new PathRename(candidates);
                var renamed = Path.Combine(dest, "写真 (2)");
                sample.Record(0,renamed);
                sample.BeginMerge(2);
                sample.Record(2,Path.Combine(dest,"未完了","一部.txt"));
                sample.Record(3,null);
                sample.WasInterrupted = true;
                outcomes.Complete(candidates,dest,sample);
                Assert(outcomes.Map(child) == Path.Combine(renamed,"イベント") && outcomes.Map(similar) == similar &&
                    outcomes.Map(candidates[2]) == candidates[2] && outcomes.Map(candidates[3]) == candidates[3],
                    "interrupted batch maps only confirmed results, not skipped, incomplete or unknown items");
                var unchanged = new PathRename(new[]{folder});
                unchanged.Complete(new[]{folder},dest,new MoveReceipt(1));
                Assert(unchanged.Map(child) == child && unchanged.Map(similar) == similar, "cancel without results preserves every path");
                var callback = new MoveReceipt(1);
                callback.Record(0,Path.Combine(target,"子"));
                unchanged.Complete(new[]{folder},dest,callback);
                Assert(unchanged.Map(folder) == folder,"child callback cannot become the new parent");
                var many = Enumerable.Range(0,510).Select(i => Path.Combine(source,i.ToString())).ToArray();
                var large = new MoveReceipt(many.Length);
                for (int i = 0; i < many.Length; ++i) large.Record(i,Path.Combine(dest,i.ToString()));
                var bulk = new PathRename(many);
                bulk.Complete(many,dest,large);
                Assert(bulk.Map(many[0]) == Path.Combine(dest,"0") && bulk.Map(many[509]) == Path.Combine(dest,"509"),
                    "folder relocation works beyond the 500 item history limit");
                var receipt = new MoveReceipt(1);
                Assert(await w.TransferAsync(new[]{folder},dest,true,false,receipt) && receipt.Completed == 1 &&
                    !Directory.Exists(folder) && File.ReadAllText(Path.Combine(moved,"記録.txt")) == "sample-1234",
                    "Windows shell moved parent folder and preserved nested data");
                Assert(w.Model.Cache.Excluded.SequenceEqual(new[]{moved, similar}),
                    "cache exclusion follows the moved parent but not its prefix sibling");
                var exclusions = new CacheSettings { Excluded = new[]{ child, moved, similar } };
                exclusions.FollowPaths(unchanged);
                Assert(exclusions.Excluded.SequenceEqual(new[]{child,moved,similar}),
                    "skipped move leaves cache exclusions unchanged");
                exclusions.FollowPaths(new PathRename(folder,target,true));
                Assert(exclusions.Excluded.SequenceEqual(new[]{moved,similar}),
                    "renamed cache exclusions collapse duplicate rules");
                Console.WriteLine("Move probe: active={0} pinned={1} forward={2} favorite={3} preset={4}",
                    pane.Tab.Path == moved, w.Panes[3].State.Tabs[3].Path == target,
                    pane.Tab.Forward.Last().Path == Path.Combine(moved,"日別"), w.Model.Favorites.Contains(moved),
                    w.Model.TabSets[0].Panes[2].Current.Path == moved);
                Assert(pane.Tab.Path == moved && pane.Tab.Filter == "*.txt" && pane.Tab.Alias == "作業" && pane.Tab.TabColor == 4,
                    "active filtered descendant follows parent move with alias and colour");
                Assert(w.Panes[3].State.Tabs[3].Path == target && w.Panes[3].State.Tabs[3].Pinned &&
                    w.Panes[3].Tab.Path == similar, "pinned tab follows move and prefix sibling stays put");
                Assert(w.Model.Favorites.Contains(moved) && w.Model.TabSets[0].Panes[2].Current.Path == moved &&
                    w.Model.PreviousSet.Panes[2].Current.Path == moved, "favorite, saved and previous sets follow folder");
                await Until(() => pane.Selection().Contains(Path.Combine(moved,"記録.txt")),5000,"new path selected");
                File.WriteAllText(Path.Combine(moved,"追加.txt"),"more");
                await Until(() => RowNamed(pane,"追加.txt") >= 0,6000,"watcher follows moved child");
                Assert(pane.List.VirtualListSize == 2, "new watcher observes matching files only");
                pane.History(true);
                Assert(pane.Tab.Path == Path.Combine(moved,"日別"),"forward follows relocated descendant");
                pane.History(false);
                Assert(pane.Tab.Path == moved && pane.Tab.Filter == "*.txt", "back restores filter in relocated folder");
                pane.ReopenTab();
                Assert(pane.Tab.Path == Path.Combine(moved,"日別"),"reopen closed tab follows relocated parent");
                pane.CloseTab(pane.Tab);
                Command(w, System.Windows.Forms.Keys.Control | System.Windows.Forms.Keys.Z);
                await Until(() => !w.IsTransferring && pane.Tab.Path == child, 8000, "undo open parent move");
                Assert(w.Panes[3].State.Tabs[3].Path == folder && w.Model.Favorites.Contains(child) &&
                    w.Model.TabSets[0].Panes[2].Current.Path == child && w.Model.Cache.Excluded.Contains(child) &&
                    File.Exists(Path.Combine(child,"追加.txt")) && !Directory.Exists(target),
                    "undo returns parent, pinned tabs, saved sets, favorites, cache and new contents");
                Assert(await w.TransferAsync(new[]{folder}, dest, true, false) && pane.Tab.Path == moved,
                    "moving again after undo keeps descendant paths valid");
                var merge = new MoveReceipt(1);
                merge.BeginMerge(0);
                merge.Record(0, Path.Combine(target,"child"));
                merge.FinishMerges(new[]{folder},dest);
                var mergedUndo = new PathUndo(new[]{folder},dest,merge);
                Assert(mergedUndo.Count == 0 && mergedUndo.Unavailable == 1, "undo never takes a merged destination");
                string foreign = String.Equals(Path.GetPathRoot(dest),Path.GetPathRoot(@"X:\from\one"),StringComparison.OrdinalIgnoreCase)
                    ? @"Y:\from\one" : @"X:\from\one";
                var mixedReceipt = new MoveReceipt(2) { TrackUndo=true };
                mixedReceipt.Record(0,Path.Combine(dest,"external"));
                mixedReceipt.RecordShellMove(1,target);
                var subset=new PathUndo(new[]{foreign,folder},dest,mixedReceipt);
                Assert(subset.CrossDrive && subset.Count==1 && subset.Identity[0]==null && subset.Current[0]==null &&
                       subset.Identity[1]!=null && subset.Unavailable==1,"mixed move undo excludes the other drive");
                Assert(mixedReceipt.Completed==2 && mixedReceipt.Paths.Count==2,"cross drive result retained in move history");
                var external=new MoveReceipt(1){ TrackUndo=true };
                external.RecordShellMove(0,target);
                var blocked=new PathUndo(new[]{foreign},dest,external);
                Assert(blocked.CrossDrive && blocked.Count==0 && blocked.Current[0]==null &&
                    blocked.Identity[0]==null,"cross drive undo disabled even for a shell receipt");
                w.Close();
                await Until(() => w.IsDisposed,5000,"closed folder move test");
            }
            var restored = Session.Load(file);
            Assert(restored.Cache.Excluded.SequenceEqual(new[]{moved,similar}), "relocated cache exclusion persists after reload");
            Assert(restored.Panes.Sum(p => p.Tabs.Count) == 64 && restored.Panes[2].Current.Path == moved &&
                restored.Panes[2].Current.Filter == "*.txt" && restored.Favorites.Contains(moved) &&
                restored.TabSets[0].Panes[3].Tabs[3].Path == target,"64 tabs and saved paths survive session reload");
        }
    }
}
