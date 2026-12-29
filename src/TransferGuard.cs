using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace TabExplorer
{
    static partial class Actions
    {
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern SafeFileHandle CreateFile(string path, uint access, FileShare share, IntPtr security,
            FileMode mode, uint flags, IntPtr template);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, StringBuilder text, uint capacity, uint flags);

        // Only the transfer worker contacts the filesystem. Resolve the parent once per group
        // so selecting thousands of files doesn't require opening thousands of new handles.
        static string ResolvedDirectory(string path)
        {
            const uint BackupSemantics = 0x02000000, VolumeNameNt = 2;
            using (var h = CreateFile(path, 0, FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero,
                                      FileMode.Open, BackupSemantics, IntPtr.Zero))
            {
                if (h.IsInvalid) return null;
                var result = new StringBuilder(512);
                uint n = GetFinalPathNameByHandle(h, result, (uint)result.Capacity, VolumeNameNt);
                if (n >= result.Capacity && n <= 32768)
                {
                    result.EnsureCapacity((int)n);
                    n = GetFinalPathNameByHandle(h, result, (uint)result.Capacity, VolumeNameNt);
                }
                return n > 0 && n < result.Capacity ? result.ToString().TrimEnd('\\') : null;
            }
        }

        static bool Inside(string target, string source)
        {
            return target.StartsWith(source, StringComparison.OrdinalIgnoreCase) &&
                (target.Length == source.Length || target[source.Length] == '\\');
        }

        internal static bool DifferentDrive(string source, string destination)
        {
            return !String.Equals(Path.GetPathRoot(source), Path.GetPathRoot(destination), StringComparison.OrdinalIgnoreCase);
        }

        internal static string TransferRoot(string path)
        {
            if (String.IsNullOrWhiteSpace(path)) return null;
            string root = Path.GetPathRoot(path);
            return root.Length >= 3 && path.Length > root.Length &&
                (root.StartsWith(@"\\", StringComparison.Ordinal) || root.EndsWith(@"\", StringComparison.Ordinal)) ? root : null;
        }

        // True only for short local moves that need no copy progress.
        // Compare resolved device names, since a mount can share a drive letter.
        internal static bool ValidateTransfer(string[] sources, string destination, bool move)
        {
            string target = FolderAddress.TrimEndSeparators(Path.GetFullPath(destination));
            string resolved = ResolvedDirectory(target);
            bool quiet = move && sources.Length <= 32 && resolved != null &&
                resolved.StartsWith(@"\Device\HarddiskVolume", StringComparison.OrdinalIgnoreCase);
            int slash = quiet ? resolved.IndexOf('\\', 8) : -1;
            string volume = slash < 0 ? resolved : resolved.Substring(0, slash);
            var parents = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
            foreach (string source in sources)
            {
                if (TransferRoot(source) == null) throw new IOException("項目の場所を確認できません。");
                string path = FolderAddress.TrimEndSeparators(Path.GetFullPath(source));
                string parent = Path.GetDirectoryName(path);
                if (String.IsNullOrEmpty(parent)) throw new IOException("ドライブ全体は操作できません。");
                string actual = null;
                if (resolved != null && !parents.TryGetValue(parent, out actual))
                    parents[parent] = actual = ResolvedDirectory(parent);
                // Some providers cannot resolve an NT path. Keep the lexical checks and
                // the Shell's normal conflict/permission handling for those locations.
                if (Inside(target, path) || (actual != null && Inside(resolved, actual + "\\" + Path.GetFileName(path))))
                    throw new IOException("自身やその中にはコピー・移動できません。別のフォルダーを選んでください。");
                if (move && (String.Equals(parent, target, StringComparison.OrdinalIgnoreCase) ||
                             (actual != null && String.Equals(actual, resolved, StringComparison.OrdinalIgnoreCase))))
                    throw new IOException("移動元と移動先が同じです。別のフォルダーを選んでください。");
                // A merge can be a long operation. Retain normal progress for it.
                if (quiet && (actual == null || !Inside(actual, volume) || DifferentDrive(path, target) ||
                    Directory.Exists(Path.Combine(target, Path.GetFileName(path))))) quiet = false;
            }
            return quiet;
        }
    }
}
