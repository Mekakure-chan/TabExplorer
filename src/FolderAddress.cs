using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;

namespace TabExplorer
{
    static class FolderAddress
    {
        // Both locations are already resolved. Do not probe ancestor folders on disk.
        internal static string ChildOnPath(string parent, string current)
        {
            string prefix = parent.Replace('/', '\\').TrimEnd('\\') + "\\";
            current = current.Replace('/', '\\').TrimEnd('\\');
            if (!current.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
            int next = current.IndexOf('\\', prefix.Length);
            return next < 0 ? current : current.Substring(0, next);
        }

        public static string TrimEndSeparators(string path)
        {
            string root = Path.GetPathRoot(path);
            string trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return root != null && trimmed.Length < root.Length ? root : trimmed;
        }

        internal static IEnumerable<string> Suffixes(string path)
        {
            int start = path.Length;
            int rootLength = Path.GetPathRoot(path).Length;
            while (start > rootLength)
            {
                start = path.LastIndexOf('\\', start - 1);
                if (start < 0) break;
                yield return path.Substring(start + 1);
            }
            yield return path;
        }

        // Compare only the visible history and current location. Keep the drive or UNC share intact.
        internal static Dictionary<string, string> HistoryLabels(IEnumerable<string> paths,
            Func<string, string> fitBranch, Func<string, string> fitLeaf)
        {
            var comparer = StringComparer.OrdinalIgnoreCase;
            var components = paths.Distinct(comparer).ToDictionary(p => p, p => {
                string root = Path.GetPathRoot(p);
                return new[] { root }.Concat(p.Substring(root.Length)
                    .Split(new[]{'\\'}, StringSplitOptions.RemoveEmptyEntries)).ToArray();
            }, comparer);
            var result = new Dictionary<string, string>(comparer);
            foreach (var entry in components)
            {
                var parts = entry.Value;
                // Multiple differences can matter, e.g. both drives have both A and B.
                var show = new SortedSet<int>();
                foreach (var other in components.Values)
                {
                    if (other == parts) continue;
                    int n = 0;
                    while (n < parts.Length && n < other.Length &&
                        comparer.Equals(parts[parts.Length - 1 - n], other[other.Length - 1 - n])) n++;
                    if (n > 0 && n < parts.Length) show.Add(parts.Length - 1 - n);
                }
                string leaf = fitLeaf(parts[parts.Length - 1]);
                if (parts.Length == 1) { result[entry.Key] = leaf; continue; }
                if (show.Count == 0) show.Add(parts.Length - 2);
                string branch = "";
                int previous = -1;
                foreach (int index in show)
                {
                    if (previous >= 0) branch += Separator(previous, index);
                    branch += parts[index];
                    previous = index;
                }
                result[entry.Key] = fitBranch(branch) + Separator(previous, parts.Length - 1) + leaf;
            }
            return result;
        }

        static string Separator(int left, int right)
        {
            return left + 1 == right ? "  ›  " : "  ›  …  ›  ";
        }

        public static string Resolve(string input, string current)
        {
            string path = input.Trim(' ', '\t', '\r', '\n');
            if (path.Length >= 2 && path[0] == '"' && path[path.Length - 1] == '"')
                path = path.Substring(1, path.Length - 2);
            if (path.Length == 0) return null;

            // Only the leading address component is a shortcut. Folder names
            // following it, including other percent-delimited names, are literal.
            if (path[0] == '%')
            {
                int end = path.IndexOf('%', 1);
                if (end > 1 && (end + 1 == path.Length || path[end + 1] == '\\' || path[end + 1] == '/'))
                {
                    string value = Environment.GetEnvironmentVariable(path.Substring(1, end - 1));
                    if (value != null) path = value + path.Substring(end + 1);
                }
            }
            path = path.Replace('/', '\\');
            // A bare drive in the address bar should agree with the drive picker.
            // Keep C:child relative to the current tab on that drive.
            if (path.Length == 2 && path[1] == ':' &&
                ((path[0] >= 'a' && path[0] <= 'z') || (path[0] >= 'A' && path[0] <= 'Z')))
                return Char.ToUpperInvariant(path[0]) + @":\";
            string currentRoot = Path.GetPathRoot(current);
            if (path.StartsWith(@"\") && !path.StartsWith(@"\\"))
                path = Path.Combine(currentRoot, path.Substring(1));
            else if (currentRoot.Length >= 2 && path.Length >= 2 && path[1] == ':' &&
                     (path.Length == 2 || path[2] != '\\') &&
                     path.StartsWith(currentRoot.Substring(0, 2), StringComparison.OrdinalIgnoreCase))
                path = Path.Combine(current, path.Substring(2));
            else if (!Path.IsPathRooted(path))
                path = Path.Combine(current, path);
            return TrimEndSeparators(Path.GetFullPath(path));
        }
    }
}
