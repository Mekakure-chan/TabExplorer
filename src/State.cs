using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Xml.Serialization;
[assembly:System.Reflection.AssemblyTitle("タブ式エクスプローラー")]
[assembly:System.Reflection.AssemblyProduct("タブ式エクスプローラー")]
[assembly:System.Reflection.AssemblyInformationalVersion("2.35")]
[assembly:System.Reflection.AssemblyVersion("2.0.35.0")]
[assembly:System.Reflection.AssemblyFileVersion("2.0.35.0")]
[assembly:System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.7")]

namespace TabExplorer
{
    // Navigation history lives only while the tab is open.
    sealed class FolderVisit
    {
        public string Path, Filter = "", Anchor, FocusedPath, RangeOrigin;
        public int AnchorY;
        public string[] Selected = new string[0];

        public FolderVisit(string path) { Path = path; }

        public FolderVisit Copy()
        {
            var visit = (FolderVisit)MemberwiseClone();
            visit.Selected = (string[])Selected.Clone();
            return visit;
        }

        public FolderVisit(FolderTab tab) : this(tab.Path)
        {
            Filter = tab.Filter;
            Anchor = tab.Anchor;
            AnchorY = tab.AnchorY;
            FocusedPath = tab.FocusedPath;
            RangeOrigin = tab.RangeOrigin;
            Selected = (string[])tab.Selected.Clone();
        }

        public void Restore(FolderTab tab)
        {
            tab.Path = Path;
            tab.PendingRenameReveal = null;
            tab.ClearRemovalPosition();
            tab.Filter = Filter;
            tab.Anchor = Anchor;
            tab.SavedTop = tab.NextRow = tab.PreviousRow = tab.TopFilter = null;
            tab.AnchorY = AnchorY;
            tab.FocusedPath = FocusedPath;
            tab.RangeOrigin = RangeOrigin;
            tab.Selected = (string[])Selected.Clone();
        }
    }
    public class FolderTab
    {
        public string Path;
        public bool Pinned, Pictures, Descending;
        [System.ComponentModel.DefaultValue("")]
        public string Alias = "";
        [System.ComponentModel.DefaultValue("")]
        public string GroupName = "";
        [System.ComponentModel.DefaultValue(false)]
        public bool GroupFolded;
        [System.ComponentModel.DefaultValue(0)]
        public int TabColor;
        public int SortColumn;
        public int ThumbnailSize = 1;
        public bool SquareThumbnails;
        [System.ComponentModel.DefaultValue(false)]
        public bool ShowHidden;
        public string Filter = "";
        [XmlIgnore]
        public string Anchor;
        [XmlIgnore]
        public string FocusedPath;
        [XmlIgnore]
        public string RangeOrigin;
        [XmlIgnore]
        public int AnchorY;
        [XmlIgnore]
        public string[] Selected = new string[0];
        // A tab may be inactive when its first visible item moves elsewhere.
        // Only retain neighbours, never the listing or its thumbnail resources.
        internal string SavedTop, TopFilter, NextRow, PreviousRow;
        internal int TopIndex;
        // The last F2 target hidden by this tab's filter. Never persisted or copied.
        internal string PendingRenameReveal;
        // A one-shot keyboard continuation, local to this tab and never saved.
        internal string NextAfterRemoval, PreviousAfterRemoval;
        internal void ClearRemovalPosition() { NextAfterRemoval = PreviousAfterRemoval = null; }
        // Only the automatic home after closing the last tab, never saved or cloned.
        internal bool TemporaryHome;
        internal readonly List<FolderVisit> Back = new List<FolderVisit>(), Forward = new List<FolderVisit>();
        // The opener is only meaningful within this run. Do not retain closed tabs or their selections.
        internal WeakReference<FolderTab> Opener;
        // Keep old visits lightweight and bound the path list as well as the snapshots.
        internal const int HistoryLimit = 1024, SnapshotLimit = 64;
        internal void RecordHistory(List<FolderVisit> history)
        {
            if (history.Count >= HistoryLimit)
                history.RemoveRange(0, history.Count - HistoryLimit + 1);
            if (history.Count >= SnapshotLimit)
            {
                int older = history.Count - SnapshotLimit;
                history[older] = new FolderVisit(history[older].Path);
            }
            history.Add(new FolderVisit(this));
        }
        public FolderTab()
        {
        }
        public FolderTab(string path)
        {
            Path = path;
        }
        internal FolderTab NewWithView(string path)
        {
            var tab = new FolderTab(path) { Pictures = Pictures, ThumbnailSize = ThumbnailSize,
                                            SquareThumbnails = SquareThumbnails, ShowHidden = ShowHidden,
                                            SortColumn = SortColumn, Descending = Descending };
            if (String.Equals(path, Path, StringComparison.OrdinalIgnoreCase))
            {
                tab.Filter = Filter;
                tab.Anchor = Anchor;
                tab.AnchorY = AnchorY;
                tab.FocusedPath = FocusedPath;
                tab.RangeOrigin = RangeOrigin;
                tab.Selected = (string[])Selected.Clone();
            }
            return tab;
        }
        public string Title { get { return String.IsNullOrEmpty(Alias) ? FolderName : Alias; } }
        public string FolderName
        {
            get {
                string name = System.IO.Path.GetFileName(Path.TrimEnd('\\'));
                return name.Length == 0 ? Path : name;
            }
        }
    }
    public class PaneState
    {
        public List<FolderTab> Tabs = new List<FolderTab>();
        public int Index;
        public FolderTab Current
        {
            get {
                return Tabs[Index];
            }
        }
    }
    public class Session
    {
        public int SumiScale = 2;
        public string SumiMode = "fast", SumiType = "png";
        public CacheSettings Cache = new CacheSettings();
        public List<TabSet> TabSets = new List<TabSet>();
        public TabSet PreviousSet;
        public List<string> Favorites = new List<string>();
        public bool HideHelp, MonitorDelays, HideEnhanceButton, HideAudioButton;
        public bool MoveAcrossDrives;
        public int TransferMode;
        public int Layout = 4, Active;
        public int WindowLeft, WindowTop, WindowWidth, WindowHeight;
        public bool Maximized;
        public double Across = .5, Down = .5;
        public List<PaneState> Panes = new List<PaneState>();
        // The first replacement after a backup restore must not rotate the damaged primary into .bak.
        string recoveredFile;
        bool recoveredTemp;
        public static string Home
        {
            get {
                return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            }
        }
        internal static bool ValidTab(FolderTab tab)
        {
            if (tab == null || String.IsNullOrWhiteSpace(tab.Path) ||
                tab.Path.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return false;
            try
            {
                string root = Path.GetPathRoot(tab.Path);
                return root.Length >= 3 && (root.StartsWith(@"\\") || root.EndsWith(@"\"));
            }
            catch (ArgumentException) { return false; }
            catch (PathTooLongException) { return false; }
        }

        public static Session Load(string file)
        {
            Session s = null;
            // A complete temporary snapshot can be the only surviving copy after
            // an interrupted first save. Never prefer it over committed data.
            foreach (string name in new[] { file, file + ".bak", file + ".tmp" })
            {
                try
                {
                    using (var f = File.OpenRead(name)) s =
                        (Session) new XmlSerializer(typeof(Session)).Deserialize(f);
                    if (s == null || !s.Panes.Take(4).Any(p => p != null && p.Tabs.Any(ValidTab)))
                    {
                        s = null;
                        continue;
                    }
                    if (name != file) s.recoveredFile = Path.GetFullPath(file);
                    s.recoveredTemp = name == file + ".tmp";
                    break;
                }
                catch (FileNotFoundException)
                {
                }
                catch (DirectoryNotFoundException)
                {
                }
                catch (InvalidOperationException)
                {
                }
                catch (UnauthorizedAccessException e)
                {
                    throw new IOException("設定ファイルを読み取れません。 " + name, e);
                }
            }
            if (s == null)
                s = new Session();
            if (s.Panes.Count > 4) s.Panes.RemoveRange(4, s.Panes.Count - 4);
            while (s.Panes.Count < 4)
                s.Panes.Add(new PaneState());
            for (int i = 0; i < 4; i++)
            {
                var p = s.Panes[i] ?? (s.Panes[i] = new PaneState());
                // Removing an unusable entry before the active tab must not select its neighbour.
                for (int j = p.Tabs.Count - 1; j >= 0; j--)
                {
                    var t = p.Tabs[j];
                    if (ValidTab(t)) continue;
                    p.Tabs.RemoveAt(j);
                    if (j < p.Index) p.Index--;
                }
                foreach (var tab in p.Tabs)
                {
                    tab.Alias = TabPalette.CleanAlias(tab.Alias);
                    tab.GroupName = TabPalette.CleanAlias(tab.GroupName);
                    if (tab.GroupName.Length == 0) tab.GroupFolded = false;
                    if (tab.TabColor < 0 || tab.TabColor >= TabPalette.Names.Length) tab.TabColor = 0;
                    if (tab.ThumbnailSize < 0 || tab.ThumbnailSize > 2) tab.ThumbnailSize = 1;
                    if (tab.SortColumn < 0 || tab.SortColumn > 3) tab.SortColumn = 0;
                }
                if (p.Tabs.Count == 0)
                    p.Tabs.Add(new FolderTab(Home));
                p.Index = Math.Max(0, Math.Min(p.Index, p.Tabs.Count - 1));
            }
            if (PaneLayout.VisibleCount(s.Layout) == 0)
                s.Layout = 4;
            s.Active = Math.Max(0, Math.Min(PaneLayout.VisibleCount(s.Layout) - 1, s.Active));
            s.TabSets.RemoveAll(x => x == null || !x.Valid());
            if (s.PreviousSet != null && !s.PreviousSet.Valid()) s.PreviousSet = null;
            s.Favorites = s.Favorites.Where(p => ValidTab(new FolderTab(p))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return s;
        }
        public byte[] Snapshot()
        {
            using (var stream = new MemoryStream())
            {
                new XmlSerializer(typeof(Session)).Serialize(stream, this);
                return stream.ToArray();
            }
        }
        public void Save(string file)
        {
            WriteSnapshot(file, Snapshot());
        }
        public void WriteSnapshot(string file, byte[] data)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file));
            bool afterRecovery = String.Equals(recoveredFile, Path.GetFullPath(file), StringComparison.OrdinalIgnoreCase);
            if (SameContents(file, data))
            {
                if (afterRecovery) recoveredFile = null;
                return;
            }
            // Keep the last good snapshot intact even if the retry fails.
            bool rescue = afterRecovery && recoveredTemp;
            string tmp = file + (rescue ? ".recovery.tmp" : ".tmp");
            using (var f = File.Create(tmp))
            {
                f.Write(data, 0, data.Length);
                f.Flush(true);
            }
            if (File.Exists(file))
                File.Replace(tmp, file, afterRecovery ? null : file + ".bak");
            else
                File.Move(tmp, file);
            if (afterRecovery) recoveredFile = null;
            if (rescue)
            {
                recoveredTemp = false;
                // Only retire the fallback after the primary has been committed.
                try
                {
                    if (File.Exists(file + ".bak")) File.Replace(file + ".tmp", file + ".bak", null);
                    else File.Move(file + ".tmp", file + ".bak");
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        static bool SameContents(string file, byte[] data)
        {
            // Closing after an autosave must not replace the last distinct backup.
            try
            {
                using (var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                {
                    if (input.Length != data.Length) return false;
                    byte[] block = new byte[8192];
                    int offset = 0;
                    while (offset < data.Length)
                    {
                        int n = input.Read(block, 0, Math.Min(block.Length, data.Length - offset));
                        if (n == 0) return false;
                        for (int i = 0; i < n; i++)
                            if (data[offset + i] != block[i]) return false;
                        offset += n;
                    }
                    return true;
                }
            }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
    }
    static class Program
    {
        internal static bool RestartAfterUpdate;
        // Only a window registered by this profile is a candidate. Titles and
        // executable names are not unique (other profiles may be open).
        internal static string WindowMarker;
        delegate bool Visit(IntPtr window, IntPtr parameter);
        [DllImport("user32.dll")]
        static extern bool EnumWindows(Visit visit, IntPtr parameter);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr GetProp(IntPtr window, string name);
        [DllImport("user32.dll")]
        static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")]
        static extern bool IsWindowEnabled(IntPtr window);
        [DllImport("user32.dll")]
        static extern bool IsIconic(IntPtr window);
        [DllImport("user32.dll")]
        static extern bool ShowWindowAsync(IntPtr window, int command);
        [DllImport("user32.dll")]
        static extern IntPtr GetLastActivePopup(IntPtr window);
        [DllImport("user32.dll")]
        static extern bool SetForegroundWindow(IntPtr window);

        static bool ActivateExisting()
        {
            IntPtr main = IntPtr.Zero;
            EnumWindows((handle, unused) => {
                if (GetProp(handle, WindowMarker) == IntPtr.Zero || !IsWindowVisible(handle)) return true;
                main = handle;
                return false;
            }, IntPtr.Zero);
            if (main == IntPtr.Zero) return false;
            // Never wait for the first process to finish a slow file operation.
            // Do not unmaximize a visible window or bypass a modal question.
            if (IsIconic(main)) ShowWindowAsync(main, 9); // SW_RESTORE
            var target = IsWindowEnabled(main) ? main : GetLastActivePopup(main);
            if (target == IntPtr.Zero || !IsWindowVisible(target)) target = main;
            SetForegroundWindow(target);
            return true;
        }

        [STAThread]
        static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            if (args.Length > 0 && args[0] == "--shell")
                return ShellMenu.Run(args);
            string folder = Environment.GetEnvironmentVariable("TABEXPLORER_PROFILE");
            if (String.IsNullOrEmpty(folder))
                folder = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TabExplorer");
            string file = Path.Combine(Path.GetFullPath(folder), "session.xml");
            string key = Convert
                             .ToBase64String(System.Security.Cryptography.SHA256.Create().ComputeHash(
                                 System.Text.Encoding.UTF8.GetBytes(file.ToUpperInvariant())))
                             .Replace('/', '_');
            WindowMarker = "TabExplorer.Profile." + key;
            bool first;
            using (var mutex = new Mutex(true, @"Local\TabExplorer-" + key, out first))
            {
                if (!first)
                {
                    if (!ActivateExisting()) MessageBox.Show("すでに起動しています。", "タブ式エクスプローラー");
                    return 0;
                }
                try { UpdatePackage.Recover(Application.ExecutablePath); }
                catch (Exception)
                {
                    MessageBox.Show("前回の更新を安全に復旧できませんでした。ほかの起動中の本体を閉じて再試行してください。\n解消しない場合は、正式版の ZIP を新しいフォルダーに展開してください。タブや設定は引き継がれます。\n\n" + Application.StartupPath,
                        "アップデートの復旧", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return 1;
                }
                Session saved;
                while (true)
                {
                    try { saved = Session.Load(file); break; }
                    catch (IOException e)
                    {
                        if (MessageBox.Show(e.Message + "\n\n読み込みをやり直しますか？",
                            "配置を読み込めません", MessageBoxButtons.RetryCancel, MessageBoxIcon.Warning)
                            != DialogResult.Retry) return 0;
                    }
                }
                Application.Run(new MainWindow(file, saved));
            }
            if (RestartAfterUpdate)
            {
                try
                {
                    using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                        Application.ExecutablePath) { UseShellExecute = false, WorkingDirectory = Application.StartupPath })) { }
                }
                catch (Exception) { MessageBox.Show("更新しました。TabExplorer.exe を開き直してください。", "アップデート"); }
            }
            return 0;
        }
    }
}
