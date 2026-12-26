using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Diagnostics;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace TabExplorer
{
    static class NativeMenu
    {
        delegate bool Iterate(IntPtr w, IntPtr p);
        [DllImport("user32.dll")]
        static extern bool AllowSetForegroundWindow(int pid);
        [DllImport("user32.dll")]
        static extern bool EnumWindows(Iterate fn, IntPtr p);
        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetClassName(IntPtr h, StringBuilder text, int n);
        [DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr h, int m, IntPtr w, IntPtr l);
        [DllImport("user32.dll")]
        static extern bool PostMessage(IntPtr h, int m, IntPtr w, IntPtr l);
        [DllImport("user32.dll")]
        static extern int GetMenuItemCount(IntPtr menu);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetMenuString(IntPtr menu, int i, StringBuilder text, int n, int flags);
        [DllImport("user32.dll")]
        static extern IntPtr GetSubMenu(IntPtr menu, int i);
        [DllImport("user32.dll")]
        static extern uint GetMenuItemID(IntPtr menu, int i);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int count);
        [DllImport("user32.dll")]
        static extern bool IsWindowVisible(IntPtr hwnd);
        static List<IntPtr> Windows(int pid, string windowClass = "#32768")
        {
            var list = new List<IntPtr>();
            EnumWindows(delegate(IntPtr w, IntPtr p) {
                uint id;
                GetWindowThreadProcessId(w, out id);
                var s = new StringBuilder(60);
                if (id == pid && GetClassName(w, s, 60) > 0 && s.ToString() == windowClass)
                    list.Add(w);
                return true;
            }, IntPtr.Zero);
            return list;
        }
        static async Task Popup(string app, string[] paths, bool properties = false, bool archive = false, bool paste = false)
        {
            using (var proc = Process.Start(new ProcessStartInfo(
                       app, "--shell 100 100" + (properties ? " properties" : paste ? " archive-paste" : archive ? " archive" : "")) { UseShellExecute = false, RedirectStandardInput = true,
                                                 RedirectStandardError = true, CreateNoWindow = true }))
            {
                try
                {
                    AllowSetForegroundWindow(proc.Id);
                    using (var wr = new StreamWriter(proc.StandardInput.BaseStream, new UTF8Encoding(false)))
                    {
                        foreach (var p in paths)
                            wr.WriteLine(p);
                    }
                    var clock = Stopwatch.StartNew();
                    if (properties)
                    {
                        string expected = paths.Length == 1 ? Path.GetFileNameWithoutExtension(paths[0]) : "";
                        IntPtr sheet = IntPtr.Zero;
                        while (!proc.HasExited && clock.ElapsedMilliseconds < 10000 && sheet == IntPtr.Zero)
                        {
                            foreach (var h in Windows(proc.Id, "#32770"))
                            {
                                var title = new StringBuilder(512);
                                GetWindowText(h, title, title.Capacity);
                                if (IsWindowVisible(h) && title.Length > 0 && title.ToString().Contains(expected))
                                { sheet = h; break; }
                            }
                            await Task.Delay(80);
                        }
                        await Task.Delay(650);
                        if (sheet == IntPtr.Zero || proc.HasExited || !IsWindowVisible(sheet) ||
                            !Windows(proc.Id, "#32770").Contains(sheet))
                            throw new Exception("Missing or transient property sheet: " + expected);
                        PostMessage(sheet, 0x10, IntPtr.Zero, IntPtr.Zero);
                        clock.Restart();
                        while (!proc.HasExited && clock.ElapsedMilliseconds < 5000) await Task.Delay(80);
                        if (!proc.HasExited || proc.ExitCode != 0)
                            throw new Exception("Properties helper did not exit cleanly");
                        Console.WriteLine("PASS release property sheet, visible and closed: " +
                            (paths.Length > 1 ? "multiple" : Directory.Exists(paths[0]) ? "folder" : "file"));
                        return;
                    }
                    bool foundApp = false, foundExtract = false, foundPaste = false;
                    int count = 0;
                    while (clock.ElapsedMilliseconds < 12000 && !proc.HasExited)
                    {
                        foreach (var w in Windows(proc.Id))
                        {
                            var menu = SendMessage(w, 0x1e1, IntPtr.Zero, IntPtr.Zero);
                            count = Math.Max(count, GetMenuItemCount(menu));
                            if (archive)
                            {
                                for (int i = 0; i < GetMenuItemCount(menu); i++)
                                {
                                    var label = new StringBuilder(512);
                                    GetMenuString(menu, i, label, label.Capacity, 0x400);
                                    if (label.ToString() == "TabExplorer の操作…") foundApp = true;
                                    if (label.ToString() == "このタブに貼り付け") foundPaste = true;
                                    string caption = label.ToString().Replace("&", "");
                                    if (caption.StartsWith("すべて展開", StringComparison.Ordinal) ||
                                        caption.StartsWith("Extract All", StringComparison.OrdinalIgnoreCase))
                                        foundExtract = true;
                                }
                            }
                            if (count > 0)
                                PostMessage(w, 0x100, (IntPtr)27, IntPtr.Zero);
                        }
                        await Task.Delay(80);
                    }
                    if (!proc.HasExited || proc.ExitCode != 1 || count == 0)
                        throw new Exception("Shell popup did not open and cancel cleanly: items=" + count +
                            ", exit=" + (proc.HasExited ? proc.ExitCode + ", stderr=" + proc.StandardError.ReadToEnd() : "running"));
                    if (archive && foundPaste != paste) throw new Exception("Wrong ZIP paste availability");
                    if (archive && (!foundApp || count < 3))
                        throw new Exception("Missing Windows or app commands on ZIP");
                    if (archive)
                    {
                        Console.WriteLine("PASS ZIP shell popup includes TabExplorer actions");
                        string language = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
                        string handler = Microsoft.Win32.Registry.GetValue(
                            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.zip\UserChoice",
                            "ProgId", null) as string ?? Microsoft.Win32.Registry.GetValue(
                            @"HKEY_CLASSES_ROOT\.zip", "", null) as string;
                        if (!foundExtract && (language == "ja" || language == "en") &&
                            String.Equals(handler, "CompressedFolder", StringComparison.OrdinalIgnoreCase))
                            throw new Exception("Extract All missing on a Windows-associated ZIP");
                        Console.WriteLine(foundExtract ? "PASS ZIP Extract All visible in release menu" :
                            "SKIP verify localized or third-party extraction commands manually");
                    }
                    Console.WriteLine("PASS release shell popup items=" + count + " objects=" + paths.Length);
                }
                finally
                {
                    if (!proc.HasExited)
                        proc.Kill();
                }
            }
        }
        static uint FindArchiveCommand(IntPtr owner, IntPtr menu)
        {
            for (int i = 0; i < GetMenuItemCount(menu); i++)
            {
                var s = new StringBuilder(512);
                GetMenuString(menu, i, s, 512, 0x400);
                string name = s.ToString();
                if (name.IndexOf("archive-test.rar", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    (name.Contains("圧縮") || name.Contains("Add to")) && !name.Contains("メール") &&
                    !name.ToLowerInvariant().Contains("email"))
                {
                    Console.WriteLine("WinRAR command " + name);
                    return GetMenuItemID(menu, i);
                }
                var sub = GetSubMenu(menu, i);
                if (sub != IntPtr.Zero && name.Contains("WinRAR"))
                {
                    SendMessage(owner, 0x117, sub, (IntPtr)i);
                    uint command = FindArchiveCommand(owner, sub);
                    if (command != 0)
                        return command;
                }
            }
            return 0;
        }
        internal static int Archive(string dir)
        {
            Application.EnableVisualStyles();
            Application.OleRequired();
            using (var form = new ShellMenu())
            {
                var files =
                    new List<string> { Path.Combine(dir, "000.jpg"), Path.Combine(dir, "日本語.txt") };
                return form.Choose(files, false, menu => FindArchiveCommand(form.Handle, menu));
            }
        }
        public static async Task Check(string app, string dir)
        {
            string a = Path.Combine(dir, "000.jpg"), b = Path.Combine(dir, "日本語.txt");
            File.WriteAllText(b, "archive verification");
            await Popup(app, new[] { dir });
            await Popup(app, new[] { a });
            await Popup(app, new[] { a, b });
            await Popup(app, new[] { dir }, true);
            await Popup(app, new[] { b }, true);
            await Popup(app, new[] { a, b }, true);
            // Exercise ZIP integration even on clean Windows installations without WinRAR.
            string zip = Path.Combine(dir, "展開 & 確認.ZIP");
            var emptyZip = new byte[22]; // ZIP end-of-central-directory record
            emptyZip[0] = 0x50; emptyZip[1] = 0x4b; emptyZip[2] = 5; emptyZip[3] = 6;
            File.WriteAllBytes(zip, emptyZip);
            try
            {
                await Popup(app, new[] { zip }, archive: true);
                await Popup(app, new[] { zip }, archive: true, paste: true);
                Console.WriteLine("PASS ZIP offers paste alongside extraction only when requested");
            }
            finally { File.Delete(zip); }
            string unrar = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                                        "WinRAR", "UnRAR.exe");
            if (!File.Exists(unrar))
            {
                Console.WriteLine("SKIP WinRAR is not installed");
                return;
            }
            using (var proc = Process.Start(new ProcessStartInfo(
                       Application.ExecutablePath, "--archive \"" + dir + "\"") { UseShellExecute = false,
                                                                                  CreateNoWindow = true }))
            {
                if (!await Task.Run(() => proc.WaitForExit(15000)))
                {
                    proc.Kill();
                    throw new Exception("WinRAR shell invoke timeout");
                }
                if (proc.ExitCode != 0)
                    throw new Exception("WinRAR shell command result " + proc.ExitCode);
            }
            string output = Path.Combine(dir, "archive-test.rar");
            for (int i = 0; i < 120 && !File.Exists(output); i++)
                await Task.Delay(100);
            if (!File.Exists(output))
                throw new Exception("WinRAR command did not create " + output);
            string outDir = Path.Combine(dir, "verified");
            Directory.CreateDirectory(outDir);
            using (var proc = Process.Start(new ProcessStartInfo(unrar, "x -inul -y \"" + output + "\"") {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = outDir
            }))
            {
                if (!await Task.Run(() => proc.WaitForExit(15000)))
                {
                    proc.Kill();
                    throw new Exception("UnRAR timeout");
                }
                if (proc.ExitCode != 0)
                    throw new Exception("Archive verification failed");
            }
            foreach (var path in new[] { a, b })
                if (!File.ReadAllBytes(path).SequenceEqual(
                        File.ReadAllBytes(Path.Combine(outDir, Path.GetFileName(path)))))
                    throw new Exception("Archive member mismatch");
            Console.WriteLine(
                "PASS WinRAR shell extension compressed two files, both extracted byte-identically");
        }
    }
}
