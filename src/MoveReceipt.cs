using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;

namespace TabExplorer
{
    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMovedShellItem
    {
        void BindToHandler(IntPtr ctx, ref Guid handler, ref Guid iid, out IntPtr obj);
        void GetParent(out IntPtr parent);
        [PreserveSig] int GetDisplayName(uint format, out IntPtr name);
    }

    [ComVisible(true), Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMoveProgress
    {
        void StartOperations();
        void FinishOperations(int result);
        void PreRenameItem(uint flags, IntPtr src, IntPtr name);
        void PostRenameItem(uint flags, IntPtr src, IntPtr name, int result, IntPtr item);
        void PreMoveItem(uint flags, IntPtr src, IntPtr dest, IntPtr name);
        void PostMoveItem(uint flags, IntPtr src, IntPtr dest, IntPtr name, int result, IMovedShellItem item);
        void PreCopyItem(uint flags, IntPtr src, IntPtr dest, IntPtr name);
        void PostCopyItem(uint flags, IntPtr src, IntPtr dest, IntPtr name, int result, IMovedShellItem item);
        void PreDeleteItem(uint flags, IntPtr src);
        void PostDeleteItem(uint flags, IntPtr src, int result, IntPtr item);
        void PreNewItem(uint flags, IntPtr dest, IntPtr name);
        void PostNewItem(uint flags, IntPtr dest, IntPtr name, IntPtr template, uint attrs, int result, IntPtr item);
        void UpdateProgress(uint total, uint done);
        void ResetTimer();
        void PauseTimer();
        void ResumeTimer();
    }

    sealed class MoveReceipt
    {
        internal const int Limit = 500;
        internal readonly Queue<string> Paths = new Queue<string>();
        readonly bool[] moved;
        // Per-source outcomes must not be inferred from the bounded, chronological history.
        readonly string[] destinations;
        readonly Dictionary<int, string> identities = new Dictionary<int, string>();
        internal bool MergedAt(int index) { return merging.ContainsKey(index); }
        internal string IdentityAt(int index)
        {
            string value;
            return identities.TryGetValue(index, out value) ? value : null;
        }
        internal bool TrackUndo;
        internal readonly Dictionary<int, string> OriginalIds = new Dictionary<int, string>();
        internal void BeforeMove(int index, string source, string destination)
        {
            // A copy/delete across drive roots can change the file ID in both directions.
            if (!TrackUndo || String.Equals(Path.GetPathRoot(source), Path.GetPathRoot(destination),
                                            StringComparison.OrdinalIgnoreCase)) return;
            string id = Actions.ItemIdentity(source);
            if (id != null) OriginalIds[index] = id;
        }
        internal void RecordLocalMove(int index, string location, string identity)
        {
            identities[index] = identity;
            Record(index, location);
        }
        internal void RecordShellMove(int index, string location)
        {
            if (TrackUndo && !moved[index] && !MergedAt(index))
                identities[index] = Actions.ItemIdentity(location);
            Record(index, location);
        }
        internal string DestinationAt(int index) { return moved[index] ? destinations[index] : null; }
        // Nested merge notifications share the index of the selected parent.
        // Track actual child moves independently of the 500-entry history limit.
        readonly Dictionary<int, int> merging = new Dictionary<int, int>();
        internal int PartialChildren { get; private set; }
        internal bool HasUnfinishedMerge { get; private set; }
        internal void PartialMove(int count)
        {
            PartialChildren+=count;
            HasUnfinishedMerge=WasInterrupted=true;
        }
        internal int Completed { get; private set; }
        internal string LocalIssue;
        internal bool WasInterrupted { get; set; }

        internal MoveReceipt(int count) { moved = new bool[count]; destinations = new string[count]; }

        internal void Record(int index, string location)
        {
            if (moved[index]) return;
            int children;
            if (merging.TryGetValue(index, out children))
                merging[index] = children + 1;
            else
            {
                moved[index] = true;
                destinations[index] = location;
                Completed++;
            }
            AddPath(location);
        }

        void AddPath(string location)
        {
            if (String.IsNullOrEmpty(location)) return;
            if (Paths.Count == Limit) Paths.Dequeue();
            Paths.Enqueue(location);
        }

        // A merge notification opens an existing destination folder. Child moves follow it.
        internal void BeginMerge(int index)
        {
            if (merging.ContainsKey(index)) return;
            merging.Add(index, 0);
            if (moved[index])
            {
                moved[index] = false;
                Completed--;
            }
        }

        internal void FinishMerges(string[] sources, string destination)
        {
            foreach (var merge in merging)
            {
                int index = merge.Key;
                bool gone = false;
                try { File.GetAttributes(sources[index]); }
                catch (FileNotFoundException) { gone = true; }
                catch (DirectoryNotFoundException) { gone = true; }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                // A missing drive or disconnected parent must not be treated as a completed move.
                string target = Path.Combine(destination, Path.GetFileName(FolderAddress.TrimEndSeparators(sources[index])));
                if (gone && Directory.Exists(Path.GetDirectoryName(sources[index])) && Directory.Exists(target))
                {
                    moved[index] = true;
                    destinations[index] = target;
                    Completed++;
                    // An empty directory merged into a pre-existing directory produces no child callbacks.
                    if (merge.Value == 0) AddPath(target);
                }
                else
                {
                    HasUnfinishedMerge = true;
                    PartialChildren += merge.Value;
                }
            }
        }

        internal string UnfinishedSummary(bool ok)
        {
            string result = ok ? "スキップあり" : "移動を中断";
            if (PartialChildren > 0) result += String.Format("　中身 {0:N0} 件は移動済み", PartialChildren);
            if (Completed > 0) result += String.Format("　選択 {0:N0} 件完了", Completed);
            return result + String.Format("　{0:N0} 件未完了", moved.Length - Completed);
        }

        internal string[] Remaining(string[] sources)
        {
            var remaining = new List<string>(sources.Length - Completed);
            for (int i = 0; i < sources.Length; i++)
                if (!moved[i]) remaining.Add(sources[i]);
            return remaining.ToArray();
        }
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class MoveItemProgress : IMoveProgress
    {
        readonly MoveReceipt receipt;
        readonly RecycleBatch deleted;
        readonly string[] copies;
        readonly string copyTarget;
        internal MoveItemProgress(string[] copies, int index, string destination)
        {
            this.copies = copies;
            copyTarget = destination.TrimEnd(Path.DirectorySeparatorChar);
            this.index = index;
        }
        internal MoveItemProgress(RecycleBatch deleted, int index)
        {
            this.deleted = deleted;
            this.index = index;
        }
        readonly int index;

        readonly TransferJob localMove;
        internal MoveItemProgress(MoveReceipt receipt, int index, TransferJob localMove = null)
        {
            this.localMove = localMove;
            this.receipt = receipt;
            this.index = index;
        }

        // The shell supplies the actual item after collision handling. A skipped item has no new location.
        public void PostMoveItem(uint flags, IntPtr src, IntPtr dest, IntPtr name, int result, IMovedShellItem item)
        {
            if (receipt == null) return;
            const int CopyEngineMerge = 0x00270006;
            if (result == CopyEngineMerge) { receipt.BeginMerge(index); return; }
            if (result < 0 || item == null) return;
            receipt.RecordShellMove(index, ShellPath(item));
            if (localMove != null)
            {
                System.Threading.Interlocked.Exchange(ref localMove.Done, receipt.Completed);
                if (receipt.Completed == localMove.Total)
                {
                    // The shell can spend several seconds notifying folder views
                    // after the last move. No further item can be stopped here.
                    localMove.Finalizing = true;
                    localMove.Stage = "移動を確定中";
                }
            }
        }
        static string ShellPath(IMovedShellItem item)
        {
            IntPtr path = IntPtr.Zero;
            string location = null;
            try
            {
                const uint FileSystemPath = 0x80058000;
                if (item.GetDisplayName(FileSystemPath, out path) >= 0 && path != IntPtr.Zero)
                    location = Marshal.PtrToStringUni(path);
            }
            catch (COMException) { } // Failure to display a path must not put a completed move back on the clipboard.
            finally { Marshal.FreeCoTaskMem(path); }
            return location;
        }
        public void StartOperations() {}
        public void FinishOperations(int result) {}
        public void PreRenameItem(uint flags, IntPtr src, IntPtr name) {}
        public void PostRenameItem(uint flags, IntPtr src, IntPtr name, int result, IntPtr item) {}
        public void PreMoveItem(uint flags, IntPtr src, IntPtr dest, IntPtr name)
        {
            if (localMove == null) return;
            // The shell checks this HRESULT before touching the next item.
            // Never discard the receipts for earlier items on cancellation.
            try { localMove.Check(); }
            catch (OperationCanceledException)
            {
                throw new COMException("移動を中止しました", unchecked((int)0x800704C7));
            }
            if (localMove.Files != null)
                localMove.SetItem(localMove.Files[index], index, localMove.Files.Length);
        }
        public void PreCopyItem(uint flags, IntPtr src, IntPtr dest, IntPtr name) {}
        public void PostCopyItem(uint flags, IntPtr src, IntPtr dest, IntPtr name, int result, IMovedShellItem item)
        {
            // Folder copies also report descendants through this sink.
            if (copies == null || copies[index] != null || result < 0 || item == null) return;
            string path = ShellPath(item);
            if (!String.IsNullOrEmpty(path) && String.Equals((Path.GetDirectoryName(path) ?? "").TrimEnd(Path.DirectorySeparatorChar),
                copyTarget, StringComparison.OrdinalIgnoreCase)) copies[index] = path;
        }
        public void PreDeleteItem(uint flags, IntPtr src) {}
        public void PostDeleteItem(uint flags, IntPtr src, int result, IntPtr item)
        {
            if (deleted != null && result >= 0 && item != IntPtr.Zero)
                deleted.Capture(index, item);
        }
        public void PreNewItem(uint flags, IntPtr dest, IntPtr name) {}
        public void PostNewItem(uint flags, IntPtr dest, IntPtr name, IntPtr template, uint attrs, int result, IntPtr item) {}
        public void UpdateProgress(uint total, uint done) {}
        public void ResetTimer() {}
        public void PauseTimer() {}
        public void ResumeTimer() {}
    }
}
