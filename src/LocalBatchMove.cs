using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace TabExplorer
{
    static partial class Actions
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
        static extern uint GetFileAttributesW(string path);

        // Only ordinary sibling entries on a fixed local NTFS volume. Never
        // traverse a directory tree or translate a failed rename into a delete.
        const uint BatchFlags = 0x02000000 | 0x00200000; // backup semantics, open reparse point
        const uint BatchAccess = 0x10000 | 0x80; // DELETE (rename), FILE_READ_ATTRIBUTES
        const FileAttributes BatchAttributes = FileAttributes.Archive | FileAttributes.Directory |
            FileAttributes.Normal | FileAttributes.NotContentIndexed;

        static bool PinParents(string path, Dictionary<string,SafeFileHandle> pinned)
        {
            for (var dir = new DirectoryInfo(path); dir.Parent != null; dir = dir.Parent)
            {
                if (pinned.ContainsKey(dir.FullName)) break;
                var handle = CreateFile(dir.FullName, 0x80, FileShare.ReadWrite, IntPtr.Zero,
                                        FileMode.Open, BatchFlags, IntPtr.Zero);
                pinned.Add(dir.FullName, handle);
                FileInformation info;
                if (handle.IsInvalid || !GetFileInformationByHandle(handle, out info)) return false;
                var flags = (FileAttributes)info.Attributes;
                if ((flags & FileAttributes.Directory) == 0 ||
                    (flags & ~(BatchAttributes | FileAttributes.ReadOnly | FileAttributes.Hidden)) != 0)
                    return false;
            }
            return true;
        }

        static string BatchIdentity(SafeFileHandle handle)
        {
            FileInformation info;
            if (handle.IsInvalid || !GetFileInformationByHandle(handle, out info) ||
                ((FileAttributes)info.Attributes & ~BatchAttributes) != 0 || info.Links != 1)
                return null;
            return IdentityOf(handle);
        }

        // null means no change was made and the Shell can take the whole batch.
        // Once any item moves, only the recorded successes can enter undo.
        static bool? MoveLocalBatch(string[] sources, string destination, MoveReceipt receipt, TransferJob job)
        {
            const int MinimumFolders = 16;
            if (job.Mode == 3 || !job.LocalMove || receipt == null || !receipt.TrackUndo ||
                sources.Length < MinimumFolders) return null;
            var pins = new Dictionary<string,SafeFileHandle>(StringComparer.OrdinalIgnoreCase);
            var targets = new string[sources.Length];
            var ids = new string[sources.Length];
            try
            {
                string parent = Path.GetDirectoryName(sources[0]);
                string root = Path.GetPathRoot(destination);
                if (root.Length != 3 || root[1] != ':' || String.IsNullOrEmpty(parent)) return null;
                var drive = new DriveInfo(root);
                if (drive.DriveType != DriveType.Fixed || drive.DriveFormat != "NTFS") return null;
                if (destination.Length > 242 || destination.IndexOf(':', 2) >= 0 ||
                    !String.Equals(Path.GetFullPath(destination), destination, StringComparison.Ordinal) ||
                    !String.Equals(Path.GetFullPath(parent), parent, StringComparison.Ordinal) ||
                    !String.Equals(Path.GetPathRoot(parent), root, StringComparison.OrdinalIgnoreCase))
                    return null;
                if (!PinParents(parent, pins) || !PinParents(destination, pins)) return null;
                var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var unicode = new System.Text.UnicodeEncoding(false, false, true);
                int folders = 0;
                for (int i = 0; i < sources.Length; i++)
                {
                    job.Check();
                    string source = sources[i], name = Path.GetFileName(source);
                    if (source.Length > 242 || !String.Equals(parent, Path.GetDirectoryName(source),
                        StringComparison.OrdinalIgnoreCase) || !names.Add(name) || name.Length == 0 ||
                        name.EndsWith(".", StringComparison.Ordinal) || name.EndsWith(" ", StringComparison.Ordinal) ||
                        name.Contains(":") || !String.Equals(source, Path.Combine(parent, name), StringComparison.Ordinal)) return null;
                    var flags = (FileAttributes)GetFileAttributesW(source);
                    if ((flags & ~BatchAttributes) != 0) return null;
                    if ((flags & FileAttributes.Directory) != 0) folders++;
                    if (folders + sources.Length - i - 1 < MinimumFolders) return null;
                    targets[i] = Path.Combine(destination, name);
                    // RenameHandle encodes UTF-16. Never allow replacement characters
                    // to turn a malformed surrogate into a different destination.
                    try { unicode.GetByteCount(targets[i]); }
                    catch (System.Text.EncoderFallbackException) { return null; }
                    if (targets[i].Length > 242 || GetFileAttributesW(targets[i]) != UInt32.MaxValue ||
                        Marshal.GetLastWin32Error() != 2) return null;
                }
                // Check permission and identity before changing the first name.
                for (int i = 0; i < sources.Length; i++)
                {
                    job.Check();
                    using (var handle = OpenUndoItem(sources[i], BatchAccess))
                        ids[i] = BatchIdentity(handle);
                    if (ids[i] == null) return null;
                }
                return CommitLocalBatch(sources, targets, ids, receipt, job);
            }
            catch (IOException) { if (receipt.Completed != 0) throw; return null; }
            catch (UnauthorizedAccessException) { if (receipt.Completed != 0) throw; return null; }
            finally { foreach (var handle in pins.Values) handle.Dispose(); }
        }

        static bool CommitLocalBatch(string[] sources, string[] targets, string[] ids,
                                     MoveReceipt receipt, TransferJob job)
        {
            for (int i = 0; i < sources.Length; i++)
            {
                job.Check();
                job.SetItem(sources[i], i, sources.Length);
                using (var handle = CreateFile(sources[i], BatchAccess, FileShare.ReadWrite, IntPtr.Zero,
                                               FileMode.Open, BatchFlags, IntPtr.Zero))
                {
                    // Never fall through to a path-based move on replacement.
                    int error = BatchIdentity(handle) == ids[i] ? RenameHandle(handle, targets[i]) : -1;
                    if (error != 0)
                    {
                        string reason = error == -1 ? "移動元の変更または使用中" :
                            error == 80 || error == 183 ? "同名の項目あり" :
                            "移動できません（Windows エラー " + error + "）";
                        receipt.LocalIssue = reason + "　" + Path.GetFileName(sources[i]);
                        receipt.WasInterrupted = true;
                        return false;
                    }
                    receipt.RecordLocalMove(i, targets[i], ids[i]);
                }
                Interlocked.Exchange(ref job.Done, receipt.Completed);
            }
            job.Finalizing = true;
            return true;
        }
    }
}
