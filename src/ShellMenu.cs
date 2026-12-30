using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Drawing;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace TabExplorer
{
    [ComImport, Guid("000214E6-0000-0000-C000-000000000046"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellFolder
    {
        void Parse();
        void Enum();
        void Bind();
        void Storage();
        void Compare();
        void View();
        void Attributes();
        [PreserveSig]
        int GetUIObjectOf(IntPtr hwnd, uint count, IntPtr ids, ref Guid iid, IntPtr reserved,
                          [MarshalAs(UnmanagedType.Interface)] out IContextMenu menu);
    }
    [ComImport, Guid("000214E4-0000-0000-C000-000000000046"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IContextMenu
    {
        [PreserveSig]
        int QueryContextMenu(IntPtr menu, uint index, uint first, uint last, uint flags);
        [PreserveSig]
        int InvokeCommand(ref InvokeInfo info);
        [PreserveSig]
        int GetCommandString(UIntPtr id, uint type, IntPtr reserved, IntPtr output, uint length);
    }
    [ComImport, Guid("000214F4-0000-0000-C000-000000000046"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IContextMenu2
    {
        void A();
        void B();
        void C();
        [PreserveSig]
        int HandleMenuMsg(uint msg, IntPtr w, IntPtr l);
    }
    [ComImport, Guid("BCFCE0A0-EC17-11D0-8D10-00A0C90F2719"),
     InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IContextMenu3
    {
        void A();
        void B();
        void C();
        void D();
        [PreserveSig]
        int HandleMenuMsg2(uint msg, IntPtr w, IntPtr l, out IntPtr result);
    }
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct InvokeInfo
    {
        public int size, mask;
        public IntPtr hwnd, verb, parameters;
        [MarshalAs(UnmanagedType.LPStr)]
        public string directory;
        public int show, hotkey;
        public IntPtr icon, title, verbW, parametersW;
        [MarshalAs(UnmanagedType.LPWStr)]
        public string directoryW;
        public IntPtr titleW;
        public Point location;
    }
    sealed class ShellMenu : Form
    {
        internal const int AppMenu = 6, AppDelete = 7, AppPaste = 8;
        // QueryContextMenu owns 1..0x7fff. Keep our entry outside that range.
        const uint AppCommand = 0x8000, PasteCommand = 0x8001;
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool AppendMenu(IntPtr menu, uint flags, UIntPtr id, string label);
        internal static DragDropEffects ChooseDrop(IntPtr owner, int x, int y, DragDropEffects allowed)
        {
            IntPtr menu = CreatePopupMenu();
            if (menu == IntPtr.Zero) return DragDropEffects.None;
            try
            {
                if (((allowed & DragDropEffects.Copy) != 0 && !AppendMenu(menu, 0, (UIntPtr)1, "ここにコピー(&C)")) ||
                    ((allowed & DragDropEffects.Move) != 0 && !AppendMenu(menu, 0, (UIntPtr)2, "ここに移動(&M)")) ||
                    ((allowed & DragDropEffects.Link) != 0 && !AppendMenu(menu, 0, (UIntPtr)4, "ショートカットをここに作成(&S)")) ||
                    !AppendMenu(menu, 0x800, UIntPtr.Zero, null) || !AppendMenu(menu, 0, (UIntPtr)8, "キャンセル"))
                    return DragDropEffects.None;
                uint choice = TrackPopupMenuEx(menu, 0x102, x, y, owner, IntPtr.Zero);
                return choice == 1 || choice == 2 || choice == 4 ? (DragDropEffects)choice & allowed : DragDropEffects.None;
            }
            finally { DestroyMenu(menu); }
        }
        IContextMenu2 menu2;
        IContextMenu3 menu3;
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHParseDisplayName(string name, IntPtr ctx, out IntPtr pidl, uint flags,
                                             out uint attr);
        [DllImport("shell32.dll")]
        static extern int SHBindToParent(IntPtr pidl, ref Guid iid,
                                         [MarshalAs(UnmanagedType.Interface)] out IShellFolder parent,
                                         out IntPtr child);
        [DllImport("shell32.dll")]
        static extern IntPtr ILFindLastID(IntPtr pidl);
        [DllImport("user32.dll")]
        static extern IntPtr CreatePopupMenu();
        [DllImport("user32.dll")]
        static extern bool DestroyMenu(IntPtr h);
        [DllImport("user32.dll")]
        static extern uint TrackPopupMenuEx(IntPtr menu, uint flags, int x, int y, IntPtr hwnd, IntPtr param);
        [DllImport("user32.dll")]
        static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("ole32.dll")]
        static extern int OleFlushClipboard();
        [DllImport("user32.dll")]
        static extern uint GetClipboardSequenceNumber();
        delegate void WindowEvent(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);
        [DllImport("user32.dll", SetLastError = true)]
        static extern IntPtr SetWinEventHook(uint first, uint last, IntPtr dll, WindowEvent callback,
                                             uint pid, uint thread, uint flags);
        [DllImport("user32.dll")]
        static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("user32.dll")]
        static extern IntPtr GetAncestor(IntPtr hwnd, uint flag);
        [DllImport("user32.dll")]
        static extern bool IsWindow(IntPtr hwnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern int GetClassName(IntPtr hwnd, StringBuilder name, int count);
        [DllImport("kernel32.dll")]
        static extern uint GetCurrentProcessId();

        // The ZIP wizard can be created asynchronously in this helper. Keep its
        // STA pumping until all dialogs, including progress windows, have closed.
        delegate bool WindowVisitor(IntPtr window, IntPtr data);
        [DllImport("user32.dll")]
        static extern bool EnumWindows(WindowVisitor visit, IntPtr data);
        [DllImport("user32.dll")]
        static extern bool IsWindowVisible(IntPtr window);
        [DllImport("user32.dll")]
        static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);

        // Only a repeated request from this app needs a lookup. A property
        // sheet can be owned by the invisible shell host, so MainWindowHandle
        // is not sufficient. Never match by a localized title or file name.
        internal static bool ShowExistingProperties(int helper)
        {
            IntPtr sheet = IntPtr.Zero;
            EnumWindows(delegate(IntPtr window, IntPtr unused) {
                uint owner;
                GetWindowThreadProcessId(window, out owner);
                if (owner != helper || !IsWindowVisible(window)) return true;
                var name = new StringBuilder(32);
                if (GetClassName(window, name, name.Capacity) == 0 || name.ToString() != "#32770") return true;
                sheet = window;
                return false;
            }, IntPtr.Zero);
            if (sheet == IntPtr.Zero) return false;
            SetForegroundWindow(sheet);
            return true;
        }

        void WaitForArchiveWindows()
        {
            uint pid = GetCurrentProcessId();
            var idle = System.Diagnostics.Stopwatch.StartNew();
            using (var loop = new ApplicationContext())
            using (var timer = new Timer { Interval = 150 })
            {
                timer.Tick += (s, e) => {
                    EnumWindows(delegate(IntPtr window, IntPtr unused) {
                        uint owner;
                        GetWindowThreadProcessId(window, out owner);
                        if (owner == pid && window != Handle && IsWindowVisible(window))
                        {
                            idle.Restart();
                            return false;
                        }
                        return true;
                    }, IntPtr.Zero);
                    if (idle.ElapsedMilliseconds >= 2000) loop.ExitThread();
                };
                timer.Start();
                Application.Run(loop);
            }
        }

        // InvokeCommand can return before the shell creates the property sheet.
        // Watch only this one-shot helper's top-level dialog, never an Explorer
        // window from another process. Keep pumping messages for the shell STA.
        static void InvokeProperties(IContextMenu menu, ref InvokeInfo info)
        {
            const uint ObjectShow = 0x8002, Root = 2;
            IntPtr sheet = IntPtr.Zero;
            WindowEvent shown = delegate(IntPtr hook, uint ev, IntPtr window, int obj, int child, uint thread, uint time)
            {
                if (sheet != IntPtr.Zero || obj != 0 || child != 0 || GetAncestor(window, Root) != window) return;
                var name = new StringBuilder(32);
                if (GetClassName(window, name, name.Capacity) != 0 && name.ToString() == "#32770")
                    sheet = window;
            };
            IntPtr registration = SetWinEventHook(ObjectShow, ObjectShow, IntPtr.Zero, shown, GetCurrentProcessId(), 0, 0);
            if (registration == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
            try
            {
                Marshal.ThrowExceptionForHR(menu.InvokeCommand(ref info));
                using (var context = new ApplicationContext())
                using (var timer = new Timer { Interval = 150 })
                {
                    var started = System.Diagnostics.Stopwatch.StartNew();
                    timer.Tick += (s, e) => {
                        if (sheet != IntPtr.Zero ? !IsWindow(sheet) : started.ElapsedMilliseconds >= 15000)
                            context.ExitThread();
                    };
                    timer.Start();
                    Application.Run(context);
                }
                if (sheet == IntPtr.Zero)
                    throw new IOException("プロパティ画面を開けませんでした。");
            }
            finally
            {
                UnhookWinEvent(registration);
                GC.KeepAlive(shown);
            }
        }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x117 || m.Msg == 0x2b || m.Msg == 0x2c || m.Msg == 0x120)
            {
                IntPtr r;
                if (menu3 != null && menu3.HandleMenuMsg2((uint)m.Msg, m.WParam, m.LParam, out r) == 0)
                {
                    m.Result = r;
                    return;
                }
                if (menu3 == null && menu2 != null &&
                    menu2.HandleMenuMsg((uint)m.Msg, m.WParam, m.LParam) == 0)
                {
                    m.Result = IntPtr.Zero;
                    return;
                }
            }
            base.WndProc(ref m);
        }
        public static int Run(string[] args)
        {
            try
            {
                Application.OleRequired();
                var files = new List<string>();
                using (var rd = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8))
                {
                    string line;
                    while ((line = rd.ReadLine()) != null)
                        files.Add(line);
                }
                if (files.Count == 0)
                    return 0;
                using (var w = new ShellMenu())
                {
                    w.ShowInTaskbar = false;
                    w.FormBorderStyle = FormBorderStyle.None;
                    w.StartPosition = FormStartPosition.Manual;
                    w.Location = new Point(Int32.Parse(args[1]), Int32.Parse(args[2]));
                    w.Size = new Size(1, 1);
                    w.Opacity = 0;
                    w.Show();
                    SetForegroundWindow(w.Handle);
                    return w.Choose(files, args.Length > 3 && args[3] == "shift",
                                    properties: args.Length > 3 && args[3] == "properties",
                                    archive: args.Length > 3 && (args[3] == "archive" || args[3] == "archive-paste"),
                                    paste: args.Length > 3 && args[3] == "archive-paste");
                }
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e.Message);
                return 9;
            }
        }
        internal int Choose(List<string> files, bool extended, Func<IntPtr, uint> select = null, bool properties = false, bool archive = false, bool paste = false)
        {
            var allocations = new List<IntPtr>();
            IntPtr hm = IntPtr.Zero, array = Marshal.AllocCoTaskMem(files.Count * IntPtr.Size);
            try
            {
                string basePath = Path.GetDirectoryName(files[0]);
                IShellFolder folder = null;
                for (int i = 0; i < files.Count; i++)
                {
                    if (!String.Equals(basePath, Path.GetDirectoryName(files[i]),
                                       StringComparison.OrdinalIgnoreCase))
                        return 9;
                    IntPtr id;
                    uint attr;
                    Marshal.ThrowExceptionForHR(
                        SHParseDisplayName(files[i], IntPtr.Zero, out id, 0, out attr));
                    allocations.Add(id);
                    if (i == 0)
                    {
                        Guid iid = typeof(IShellFolder).GUID;
                        IntPtr child;
                        Marshal.ThrowExceptionForHR(SHBindToParent(id, ref iid, out folder, out child));
                    }
                    Marshal.WriteIntPtr(array, i * IntPtr.Size, ILFindLastID(id));
                }
                IContextMenu menu;
                Guid cm = typeof(IContextMenu).GUID;
                Marshal.ThrowExceptionForHR(
                    folder.GetUIObjectOf(Handle, (uint)files.Count, array, ref cm, IntPtr.Zero, out menu));
                menu3 = menu as IContextMenu3;
                menu2 = menu as IContextMenu2;
                uint offset = 0;
                string verb = "properties";
                if (!properties)
                {
                    hm = CreatePopupMenu();
                    Marshal.ThrowExceptionForHR(
                        menu.QueryContextMenu(hm, 0, 1, 0x7fff, 0x10u | (extended ? 0x100u : 0)));
                    if (archive && (!AppendMenu(hm, 0x800, UIntPtr.Zero, null) ||
                        (paste && !AppendMenu(hm, 0, (UIntPtr)PasteCommand, "このタブに貼り付け")) ||
                        !AppendMenu(hm, 0, (UIntPtr)AppCommand, "TabExplorer の操作…")))
                        return AppMenu;
                    uint chosen = select == null
                                      ? TrackPopupMenuEx(hm, 0x102, Location.X, Location.Y, Handle, IntPtr.Zero)
                                      : select(hm);
                    if (chosen == 0)
                        return 1;
                    if (archive && chosen == AppCommand) return AppMenu;
                    if (archive && paste && chosen == PasteCommand) return AppPaste;
                    offset = chosen - 1;
                    verb = "";
                    IntPtr buf = Marshal.AllocCoTaskMem(1024);
                    try
                    {
                        Marshal.WriteInt16(buf, 0);
                        if (menu.GetCommandString((UIntPtr)offset, 4, IntPtr.Zero, buf, 512) == 0)
                            verb = (Marshal.PtrToStringUni(buf) ?? "").ToLowerInvariant();
                    }
                    finally
                    {
                        Marshal.FreeCoTaskMem(buf);
                    }
                }
                if (archive && verb == "delete") return AppDelete;
                if (verb == "rename")
                    return 2;
                if (verb == "copy")
                    return 3;
                if (verb == "cut")
                    return 4;
                if (verb == "open" && files.Count == 1 && Directory.Exists(files[0]))
                    return 5;
                uint seq = GetClipboardSequenceNumber();
                var info = new InvokeInfo { size = Marshal.SizeOf(typeof(InvokeInfo)),
                                            mask = 0x4000 | 0x20000000 | 0x100,
                                            hwnd = Handle,
                                            verb = (IntPtr)(int)offset,
                                            verbW = (IntPtr)(int)offset,
                                            directory = basePath,
                                            directoryW = basePath,
                                            show = 1,
                                            location = Location };
                if (verb == "properties")
                {
                    if (properties)
                    {
                        info.verb = Marshal.StringToCoTaskMemAnsi(verb);
                        allocations.Add(info.verb);
                        info.verbW = Marshal.StringToCoTaskMemUni(verb);
                        allocations.Add(info.verbW);
                    }
                    InvokeProperties(menu, ref info);
                    return 0;
                }
                Marshal.ThrowExceptionForHR(menu.InvokeCommand(ref info));
                if (seq != GetClipboardSequenceNumber())
                    OleFlushClipboard();
                // Extended menus and third-party extensions can omit the canonical verb.
                if (archive || verb == "extract" || verb == "extractall" || files.Any(MainWindow.IsArchivePath))
                    WaitForArchiveWindows();
                return 0;
            }
            finally
            {
                if (hm != IntPtr.Zero)
                    DestroyMenu(hm);
                Marshal.FreeCoTaskMem(array);
                foreach (var p in allocations)
                    Marshal.FreeCoTaskMem(p);
            }
        }
    }
}
