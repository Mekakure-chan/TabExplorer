using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TabExplorer
{
    [ComImport, Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileOperation
    {
        void Advise(IntPtr sink, out uint cookie);
        void Unadvise(uint cookie);
        void SetOperationFlags(uint flags);
        void SetProgressMessage([MarshalAs(UnmanagedType.LPWStr)] string msg);
        void SetProgressDialog(IntPtr dlg);
        void SetProperties(IntPtr properties);
        void SetOwnerWindow(IntPtr hwnd);
        void ApplyPropertiesToItem(IntPtr item);
        void ApplyPropertiesToItems(IntPtr items);
        void RenameItem(IntPtr item, [MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr sink);
        void RenameItems(IntPtr items, [MarshalAs(UnmanagedType.LPWStr)] string name);
        void MoveItem(IntPtr item, IntPtr target, [MarshalAs(UnmanagedType.LPWStr)] string name, IMoveProgress sink);
        void MoveItems(IntPtr items, IntPtr target);
        void CopyItem(IntPtr item, IntPtr target, [MarshalAs(UnmanagedType.LPWStr)] string name, IMoveProgress sink);
        void CopyItems(IntPtr items, IntPtr target);
        void DeleteItem(IntPtr item, IMoveProgress sink);
        void DeleteItems(IntPtr items);
        void NewItem(IntPtr target, uint attrs, [MarshalAs(UnmanagedType.LPWStr)] string name,
                     [MarshalAs(UnmanagedType.LPWStr)] string template, IntPtr sink);
        [PreserveSig]
        int PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }
    sealed class LocationLabel : Label
    {
        protected override void OnPaint(PaintEventArgs e)
        {
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, ForeColor,
                TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
                TextFormatFlags.PathEllipsis | TextFormatFlags.NoPrefix);
        }
    }

    static partial class Actions
    {
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHCreateItemFromParsingName(string path, IntPtr ctx, ref Guid iid, out IntPtr item);
        [DllImport("user32.dll")]
        public static extern uint GetClipboardSequenceNumber();
        [DllImport("user32.dll")]
        static extern bool OpenClipboard(IntPtr window);
        [DllImport("user32.dll")]
        static extern bool EmptyClipboard();
        [DllImport("user32.dll")]
        static extern bool CloseClipboard();

        // An external copy can arrive between the Escape key and the clipboard
        // notification. Only discard our own cut, with the sequence locked.
        internal static bool CancelCut(IntPtr window, uint sequence)
        {
            if (!OpenClipboard(window)) return false;
            try { return sequence == GetClipboardSequenceNumber() && EmptyClipboard(); }
            finally { CloseClipboard(); }
        }
        static IntPtr Item(string path)
        {
            var iid = new Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE");
            IntPtr item;
            Marshal.ThrowExceptionForHR(SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out item));
            return item;
        }
        internal static bool ContainsDestination(string[] sources, string destination)
        {
            string target = destination.TrimEnd(Path.DirectorySeparatorChar);
            foreach (var path in sources)
            {
                string from = path.TrimEnd(Path.DirectorySeparatorChar);
                if (target.Equals(from, StringComparison.OrdinalIgnoreCase) ||
                    target.StartsWith(from + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        internal static bool AlreadyHere(string[] sources, string destination)
        {
            string target = destination.TrimEnd(Path.DirectorySeparatorChar);
            return sources.All(path => String.Equals((Path.GetDirectoryName(path) ?? "").TrimEnd(Path.DirectorySeparatorChar),
                                                     target, StringComparison.OrdinalIgnoreCase));
        }

        public static Task<bool> Transfer(string[] files, string destination, bool move, bool recycle, MoveReceipt receipt = null, Entry singleFile = null, RecycleBatch deleted = null, string[] copies = null, bool link = false, TransferJob job = null)
        {
            var result = new TaskCompletionSource<bool>();
            var thread = new Thread(delegate() {
                try
                {
                    if (job != null && !link && !recycle) job.Check();
                    if (link && (move || recycle)) throw new ArgumentException("ショートカット操作が不正です。");
                    bool quietMove = !recycle && ValidateTransfer(files, destination, move) &&
                        (job != null || files.Length == 1);
                    if (link)
                    {
                        for (int i = 0; i < files.Length; ++i)
                        {
                            string path = CreateShortcut(files[i], destination);
                            if (copies != null) copies[i] = path;
                        }
                        result.SetResult(true);
                        return;
                    }
                    bool across = move && !recycle && files.Any(p => DifferentDrive(p,destination));
                    bool[] shellItems = null;
                    if (job != null && !recycle)
                    {
                        if (job.Mode != 3 && (!move || across) && TryBuffered(files, destination, copies, job,
                            move ? receipt ?? new MoveReceipt(files.Length) : null, out shellItems) && shellItems == null)
                        {
                            result.SetResult(true);
                            return;
                        }
                        if (job.MemoryMove)
                        {
                            job.Refused = true;
                            result.SetResult(false);
                            return;
                        }
                        if (quietMove)
                        {
                            job.BeginLocalMove(files.Length);
                            bool? moved = MoveLocalBatch(files, destination, receipt, job);
                            if (moved.HasValue)
                            {
                                result.SetResult(moved.Value);
                                return;
                            }
                        }
                        else job.Shell(across);
                    }
                    // The watcher may not have reported a replacement yet. Check on the shell thread.
                    if (recycle && singleFile != null && (files.Length != 1 || !singleFile.MatchesRecycleFile(files[0])))
                        throw new IOException("ファイルが変更されたため、ごみ箱への移動を中止しました。一覧を更新して選び直してください。");
                    var op = (IFileOperation)Activator.CreateInstance(
                        Type.GetTypeFromCLSID(new Guid("3AD05575-8857-4850-9277-11B85BDB8E09")));
                    IntPtr target = IntPtr.Zero;
                    try
                    {
                        // The shell progress window can take the keyboard while a single
                        // file is recycled or a local move finishes. Keep all prompts enabled.
                        const uint AllowUndo = 0x40, RecycleOnDelete = 0x80000, Silent = 0x4;
                        // Only duplicates in their own directory get a new name.
                        // Conflicts with files in other folders still go to the shell.
                        const uint RenameOnCollision = 0x8;
                        bool duplicate = !move && !recycle && AlreadyHere(files, destination);
                        op.SetOperationFlags((across ? 0u : AllowUndo) | (duplicate ? RenameOnCollision : 0) | (recycle ? RecycleOnDelete : 0) |
                                             (singleFile != null || quietMove ? Silent : 0));
                        if (!recycle)
                            target = Item(destination);
                        for (int i = 0; i < files.Length; i++)
                        {
                            if (shellItems != null && !shellItems[i]) continue;
                            if (quietMove && job != null) job.Check();
                            IntPtr source = Item(files[i]);
                            try
                            {
                                if (recycle)
                                    op.DeleteItem(source, deleted == null ? null : new MoveItemProgress(deleted, i));
                                else if (move)
                                {
                                    if (receipt != null) receipt.BeforeMove(i, files[i], destination);
                                    op.MoveItem(source, target, null, receipt == null ? null : new MoveItemProgress(receipt, i, quietMove ? job : null));
                                }
                                else
                                    op.CopyItem(source, target, null, copies == null ? null : new MoveItemProgress(copies, i, destination));
                            }
                            finally
                            {
                                Marshal.Release(source);
                            }
                        }
                        if (quietMove && job != null) job.Check();
                        int hr = op.PerformOperations();
                        if (receipt != null) receipt.FinishMerges(files, destination);
                        bool aborted;
                        op.GetAnyOperationsAborted(out aborted);
                        // PreMoveItem returns ERROR_CANCELLED on a user stop. Some
                        // shell versions return this HRESULT without setting aborted.
                        if (quietMove && job != null && job.Cancelled && hr == unchecked((int)0x800704C7))
                            aborted = true;
                        if (receipt != null) receipt.WasInterrupted = aborted;
                        if (!aborted)
                            Marshal.ThrowExceptionForHR(hr);
                        result.SetResult(!aborted && hr >= 0);
                    }
                    finally
                    {
                        if (target != IntPtr.Zero)
                            Marshal.Release(target);
                        Marshal.FinalReleaseComObject(op);
                    }
                }
                catch (OperationCanceledException)
                {
                    if (receipt != null) receipt.WasInterrupted = true;
                    result.TrySetResult(false);
                }
                catch (Exception e)
                {
                    result.TrySetException(e);
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return result.Task;
        }
        public static void ToClipboard(string[] files, bool move)
        {
            if (files.Length == 0)
                return;
            var data = new DataObject();
            data.SetData(DataFormats.FileDrop, files);
            data.SetData("Preferred DropEffect", new MemoryStream(BitConverter.GetBytes(move ? 2 : 1)));
            Clipboard.SetDataObject(data, true);
        }
        public static bool Cut(IDataObject data)
        {
            var s = data.GetData("Preferred DropEffect") as Stream;
            if (s == null)
                return false;
            if (s.CanSeek)
                s.Position = 0;
            // Preferred DropEffect is a little-endian DWORD. An incomplete or
            // ambiguous value must never authorize removing the source.
            return s.ReadByte() == 2 && s.ReadByte() == 0 && s.ReadByte() == 0 && s.ReadByte() == 0;
        }
        internal static string NameError(string name)
        {
            if (String.IsNullOrWhiteSpace(name)) return "名前を入力してください。";
            int invalid = name.IndexOfAny(Path.GetInvalidFileNameChars());
            if (invalid >= 0) return Char.IsControl(name[invalid]) ? "名前に制御文字は使えません。" :
                "「" + name[invalid] + "」は名前に使えません。";
            if (name.EndsWith(".") || name.EndsWith(" ")) return "末尾のピリオドまたは空白を取り除いてください。";
            if (name.Length > 255) return "名前は255文字以内で入力してください。";
            if (System.Text.RegularExpressions.Regex.IsMatch(name,
                @"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[1-9¹²³]|LPT[1-9¹²³]) *(\.|$)",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant))
                return "Windowsが予約している名前です。別の名前を入力してください。";
            return "";
        }
    }
}
