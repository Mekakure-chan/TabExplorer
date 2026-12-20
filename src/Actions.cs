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
        void CopyItem(IntPtr item, IntPtr target, [MarshalAs(UnmanagedType.LPWStr)] string name, IntPtr sink);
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

        public static Task<bool> Transfer(string[] files, string destination, bool move, bool recycle, MoveReceipt receipt = null, Entry singleFile = null, RecycleBatch deleted = null)
        {
            var result = new TaskCompletionSource<bool>();
            var thread = new Thread(delegate() {
                try
                {
                    if (!recycle) ValidateTransfer(files, destination, move);
                    // The watcher may not have reported a replacement yet. Check on the shell thread.
                    if (recycle && singleFile != null && (files.Length != 1 || !singleFile.MatchesRecycleFile(files[0])))
                        throw new IOException("ファイルが変更されたため、ごみ箱への移動を中止しました。一覧を更新して選び直してください。");
                    var op = (IFileOperation)Activator.CreateInstance(
                        Type.GetTypeFromCLSID(new Guid("3AD05575-8857-4850-9277-11B85BDB8E09")));
                    IntPtr target = IntPtr.Zero;
                    try
                    {
                        // The shell progress window can take the keyboard while a single
                        // file is being recycled. Keep warnings and confirmations enabled.
                        const uint AllowUndo = 0x40, RecycleOnDelete = 0x80000, Silent = 0x4;
                        op.SetOperationFlags(AllowUndo | (recycle ? RecycleOnDelete : 0) |
                                             (singleFile != null ? Silent : 0));
                        if (!recycle)
                            target = Item(destination);
                        for (int i = 0; i < files.Length; i++)
                        {
                            IntPtr source = Item(files[i]);
                            try
                            {
                                if (recycle)
                                    op.DeleteItem(source, deleted == null ? null : new MoveItemProgress(deleted, i));
                                else if (move)
                                {
                                    if (receipt != null) receipt.BeforeMove(i, files[i], destination);
                                    op.MoveItem(source, target, null, receipt == null ? null : new MoveItemProgress(receipt, i));
                                }
                                else
                                    op.CopyItem(source, target, null, IntPtr.Zero);
                            }
                            finally
                            {
                                Marshal.Release(source);
                            }
                        }
                        int hr = op.PerformOperations();
                        if (receipt != null) receipt.FinishMerges(files, destination);
                        bool aborted;
                        op.GetAnyOperationsAborted(out aborted);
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
            return s.ReadByte() == 2;
        }
        public static void EditName(MainWindow owner, string directory, string value, Func<string, Task> apply,
                                    bool keepExtension = false, Action<string, bool, bool> created = null)
        {
            bool create = created != null;
            int count = owner.Active.List.SelectedIndices.Count;
            bool offerKeep = create && count > 1;
            int commands = offerKeep ? 132 : 102;
            string filter = owner.Active.Tab.Filter;
            var matches = String.Equals(directory, owner.Active.Tab.Path, StringComparison.OrdinalIgnoreCase) &&
                          !String.IsNullOrEmpty(filter) ? SearchTerms.NameFilter(filter) : null;
            using (var tips = new ToolTip())
            using (var f = new Form { Text = create ? "新しいフォルダー" : "名前の変更",
                                      FormBorderStyle = FormBorderStyle.FixedDialog, BackColor = ExplorerColors.Surface,
                                      StartPosition = FormStartPosition.CenterParent,
                                      ClientSize = new System.Drawing.Size(456, commands + 48), MaximizeBox = false,
                                      MinimizeBox = false })
            {
                f.SuspendLayout();
                f.Font = owner.Font;
                f.AutoScaleDimensions = new System.Drawing.SizeF(96, 96);
                f.AutoScaleMode = AutoScaleMode.Dpi;
                var location = new LocationLabel { Left = 14, Top = 10, Width = 428, Height = 24,
                    ForeColor = ExplorerColors.SecondaryInk, UseMnemonic = false,
                    Text = (create ? "作成先" : "場所") + "　枠 " + (owner.Model.Active + 1) + "　" + directory };
                tips.SetToolTip(location, directory);
                var box = new TextBox { Text = value, Left = 16, Top = 42, Width = 424,
                    AccessibleName = create ? "フォルダー名" : "新しい名前", TabIndex = 0 };
                var hint = new Label { Name = "nameHint", Left = 14, Top = 73, Width = 428, Height = 25,
                    UseMnemonic = false, AutoEllipsis = true };
                var keep = new CheckBox { Text = "現在の選択を維持する（" + count.ToString("N0") + " 件）",
                    Left = 16, Top = 97, AutoSize = true, Visible = offerKeep, Checked = offerKeep,
                    ForeColor = ExplorerColors.Ink, TabIndex = 1 };
                var ok = new Button { Text = create ? "作成" : "変更", Left = 242, Top = commands,
                    Width = 94, Height = 32, FlatStyle = FlatStyle.Flat, UseVisualStyleBackColor = false,
                    BackColor = ExplorerColors.Accent, ForeColor = ExplorerColors.OnAccent, TabIndex = 2 };
                ok.FlatAppearance.BorderSize = 0;
                ok.EnabledChanged += (s, e) => {
                    ok.BackColor = ok.Enabled ? ExplorerColors.Accent : ExplorerColors.Rail;
                };
                var cancel = new Button { Text = "キャンセル", Left = 346, Top = commands,
                    Width = 94, Height = 32, FlatStyle = FlatStyle.Flat, ForeColor = ExplorerColors.Ink,
                    TabIndex = 3, DialogResult = DialogResult.Cancel };
                cancel.FlatAppearance.BorderColor = ExplorerColors.Line;
                f.Controls.AddRange(new Control[] { box, location, hint, keep, ok, cancel });
                bool openCreated=false;
                var open=new Button { Text="作成して別タブで開く", Left=16, Top=commands, Width=212, Height=32,
                    FlatStyle=FlatStyle.Flat, ForeColor=ExplorerColors.Accent, TabIndex=4 };
                open.FlatAppearance.BorderColor=ExplorerColors.Line;
                if(create)
                {
                    f.Controls.Add(open);
                    tips.SetToolTip(open,"元のタブの選択を残し、右隣に新しいフォルダーを開きます。 Ctrl+Enter");
                    if(offerKeep)keep.Text="「作成」時に現在の選択を維持する（"+count.ToString("N0")+" 件）";
                }
                else open.Dispose();
                f.AcceptButton = ok;
                f.CancelButton = cancel;
                string originalExtension=keepExtension && value.LastIndexOf('.')>0 ? Path.GetExtension(value) : "";
                box.KeyDown += (s,e) => {
                    if(create && e.KeyData==(Keys.Control|Keys.Enter))
                    {
                        e.SuppressKeyPress=true;
                        if(!box.ReadOnly && open.Enabled)open.PerformClick();
                        return;
                    }
                    if(create || e.KeyData!=Keys.F2 || box.ReadOnly)return;
                    e.SuppressKeyPress=true;
                    int dot=keepExtension ? box.Text.LastIndexOf('.') : -1;
                    bool all=box.SelectionStart==0 && box.SelectionLength==box.TextLength;
                    box.Select(0,all && dot>0 ? dot : box.TextLength);
                };
                Action validate = () => {
                    string error = NameError(box.Text);
                    ok.Enabled = error.Length == 0;
                    if(create)open.Enabled=ok.Enabled;
                    hint.ForeColor = ok.Enabled ? ExplorerColors.SecondaryInk : ExplorerColors.ErrorInk;
                    hint.Text = !ok.Enabled ? error : create && matches != null && !matches(box.Text)
                        ? "「作成」では絞り込みを解除します。別タブなら維持します。" : "";
                    bool extensionWarning = false;
                    if(ok.Enabled && originalExtension.Length>0)
                    {
                        string ext=box.Text.LastIndexOf('.')>0 ? Path.GetExtension(box.Text) : "";
                        if(!String.Equals(originalExtension,ext,StringComparison.OrdinalIgnoreCase))
                        {
                            extensionWarning = true;
                            hint.ForeColor=ExplorerColors.ErrorInk;
                            hint.Text=ext.Length==0 ? "拡張子がなくなります。元の形式は "+originalExtension+" です。" :
                                "拡張子を変更してもファイル形式は変わりません。 "+originalExtension+" → "+ext;
                        }
                        else hint.Text="F2 で名前部分とファイル名全体の選択を切り替え";
                    }
                    if (!create && ok.Enabled && !extensionWarning && matches != null && !matches(box.Text))
                    {
                        hint.ForeColor = ExplorerColors.DropEdge;
                        hint.Text = "変更後は絞り込みで隠れます。一覧で Esc を押すと解除できます。";
                    }
                    tips.SetToolTip(hint,hint.Text);
                };
                box.TextChanged += (s, e) => validate();
                validate();
                bool applying = false;
                f.FormClosing += (s, e) => { if (applying) e.Cancel = true; };
                EventHandler submit = async (s, e) => {
                    if (applying || !ok.Enabled) return;
                    applying = true;
                    box.ReadOnly = true;
                    keep.Enabled = false;
                    if(create)open.Enabled=false;
                    ok.Enabled = cancel.Enabled = false;
                    try
                    {
                        await apply(box.Text);
                    }
                    catch (Exception error)
                    {
                        var native = error as System.ComponentModel.Win32Exception;
                        bool exists = native != null && (native.NativeErrorCode == 80 || native.NativeErrorCode == 183);
                        hint.ForeColor = ExplorerColors.ErrorInk;
                        hint.Text = exists ? "同じ名前が既にあります。別の名前を入力してください。" : error.Message;
                        box.Focus();
                        int dot = keepExtension ? box.Text.LastIndexOf('.') : -1;
                        box.Select(0, dot > 0 ? dot : box.Text.Length);
                        return;
                    }
                    finally
                    {
                        applying = false;
                        box.ReadOnly = false;
                        keep.Enabled = ok.Enabled = cancel.Enabled = true;
                        if(create)open.Enabled=true;
                    }
                    openCreated=s==open;
                    f.DialogResult = DialogResult.OK;
                };
                ok.Click+=submit;
                if(create)open.Click+=submit;
                f.Shown += (s, e) => {
                    box.Focus();
                    int dot = keepExtension ? value.LastIndexOf('.') : -1;
                    box.Select(0, dot > 0 ? dot : value.Length);
                };
                f.ResumeLayout(true);
                if (f.ShowDialog(owner) == DialogResult.OK && create) created(box.Text, keep.Checked, openCreated);
            }
        }
        static string NameError(string name)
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
