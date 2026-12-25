using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;

namespace TabExplorer
{
    static partial class Actions
    {
        [ComImport, Guid("000214F9-0000-0000-C000-000000000046"),
         InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellLinkW
        {
            void GetPath(IntPtr path, int length, IntPtr data, uint flags);
            void GetIDList(out IntPtr id);
            void SetIDList(IntPtr id);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern int SHParseDisplayName(string path, IntPtr context, out IntPtr id, uint attrs, IntPtr result);
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        static extern bool SHGetNewLinkInfoW(string source, string destination, StringBuilder name, out bool copy, uint flags);

        // Runs on the existing shell STA. Never fall back to a copy/move on
        // failure, and publish a completed .lnk without overwriting a collision.
        static string CreateShortcut(string source, string destination)
        {
            bool copy;
            var path = new StringBuilder(260);
            if (!SHGetNewLinkInfoW(source, destination, path, out copy, 0))
                throw new IOException("ショートカットの名前を決定できません。");
            string output = path.ToString();
            if (!String.Equals(Path.GetExtension(output), ".lnk", StringComparison.OrdinalIgnoreCase) ||
                !AlreadyHere(new[]{output}, destination))
                throw new IOException("ショートカットの保存先を確認できません。");
            if (copy && String.Equals(Path.GetExtension(source), ".lnk", StringComparison.OrdinalIgnoreCase))
            {
                File.Copy(source, output, false);
                return output;
            }
            var link = (IShellLinkW)Activator.CreateInstance(
                Type.GetTypeFromCLSID(new Guid("00021401-0000-0000-C000-000000000046")));
            IntPtr id = IntPtr.Zero;
            try
            {
                Marshal.ThrowExceptionForHR(SHParseDisplayName(source, IntPtr.Zero, out id, 0, IntPtr.Zero));
                link.SetIDList(id);
                string temp = Path.Combine(destination, Path.GetRandomFileName() + ".lnk");
                using (File.Open(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
                try
                {
                    ((IPersistFile)link).Save(temp, false);
                    File.Move(temp, output);
                }
                catch
                {
                    try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                    throw;
                }
                return output;
            }
            finally
            {
                Marshal.FreeCoTaskMem(id);
                Marshal.FinalReleaseComObject(link);
            }
        }
    }
}
