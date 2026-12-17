using System;
using System.IO;
using System.Collections.Generic;

namespace TabExplorer
{
    static class FolderAddress
    {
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
