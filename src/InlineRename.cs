using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using System.Threading.Tasks;

namespace TabExplorer
{
    // During IME composition Text can be just the unselected suffix (or empty).
    // Recheck after the native edit has processed the result or cancellation.
    sealed class NameInputBox : TextBox
    {
        internal bool Composing { get; private set; }
        internal event Action CompositionChanged;

        protected override void WndProc(ref Message m)
        {
            const int WM_IME_STARTCOMPOSITION = 0x010D, WM_IME_ENDCOMPOSITION = 0x010E;
            if (m.Msg == WM_IME_STARTCOMPOSITION)
            {
                Composing = true;
                if (CompositionChanged != null) CompositionChanged();
            }
            base.WndProc(ref m);
            if (m.Msg == WM_IME_ENDCOMPOSITION && !IsDisposed && !Disposing)
            {
                Composing = false;
                if (CompositionChanged != null) CompositionChanged();
            }
        }
    }

    sealed partial class FileList
    {
        // Native selection has already changed by the time MouseDown runs.
        internal Action<Point> NamePressed;
        internal Action CancelNameClick;
        void ObserveNamePress(ref Message m)
        {
            if (m.Msg == 0x0201 && NamePressed != null)
                NamePressed(new Point(unchecked((int)m.LParam.ToInt64())));
            else if (CancelNameClick != null && (m.Msg == 0x0203 || m.Msg == 0x0204 ||
                m.Msg == 0x0207 || m.Msg == 0x0100 || m.Msg == 0x020A || m.Msg == 0x0115))
                CancelNameClick();
        }
    }

    sealed partial class Pane
    {
        readonly Timer renameDelay = new Timer();
        string pressedName;
        Point pressPoint;
        NameInputBox nameBox;
        Label nameHint;
        Entry editing;
        int editingIndex;
        FolderTab editingTab;
        Task<string> editingIdentity;

        internal bool EditingName { get { return nameBox != null && nameBox.Focused; } }

        Rectangle CaptionBounds(int index)
        {
            var rect = List.GetItemRect(index, ItemBoundsPortion.Label);
            if (!Tab.Pictures)
                return Rectangle.FromLTRB(rect.Left, rect.Top, Math.Min(rect.Right, List.Columns[0].Width), rect.Bottom);
            var icon = List.GetItemRect(index, ItemBoundsPortion.Icon);
            int pitch = List.ThumbnailPitch;
            int top = Math.Min(List.GetItemRect(index).Bottom - List.Font.Height - 1,
                icon.Top + (icon.Height - large.ImageSize.Height) / 2 + large.ImageSize.Height + LogicalToDeviceUnits(3) + 1);
            return new Rectangle(icon.Left + (icon.Width - pitch) / 2, top, pitch, List.Font.Height + 1);
        }

        void CancelNameClick()
        {
            renameDelay.Stop();
            pressedName = null;
        }

        void EnableNameEditing()
        {
            List.CancelNameClick = CancelNameClick;
            List.NamePressed = point => {
                CancelNameClick();
                if (!loaded || applyingRows || nameBox != null || ModifierKeys != Keys.None ||
                    List.SelectedIndices.Count != 1 || rows.Length != List.VirtualListSize) return;
                int i = List.SelectedIndices[0];
                var rect = CaptionBounds(i);
                if (!Tab.Pictures)
                    rect.Width = Math.Min(rect.Width, TextRenderer.MeasureText(rows[i].Caption, List.Font).Width + 4);
                if (!rect.Contains(point)) return;
                pressPoint = point;
                pressedName = rows[i].Path;
            };
            List.ItemDrag += (s,e) => CancelNameClick();
            List.MouseUp += (s,e) => {
                if (pressedName == null) return;
                Size drag = SystemInformation.DragSize;
                if (e.Button != MouseButtons.Left || Math.Abs(e.X - pressPoint.X) > drag.Width / 2 ||
                    Math.Abs(e.Y - pressPoint.Y) > drag.Height / 2) { CancelNameClick(); return; }
                // A second rapid click must still reach the normal double-click action.
                renameDelay.Interval = SystemInformation.DoubleClickTime;
                renameDelay.Start();
            };
            renameDelay.Tick += (s,e) => {
                string path = pressedName;
                CancelNameClick();
                if (List.Focused && host.Active == this && MouseButtons == MouseButtons.None &&
                    ModifierKeys == Keys.None && Form.ActiveForm == host) StartRename(path);
            };
            List.Leave += (s,e) => { if (!Disposing) CancelNameClick(); };
            List.SizeChanged += (s,e) => { if (!applyingRows) PositionNameBox(); };
        }

        internal void StartRename(string path)
        {
            CancelNameClick();
            if (nameBox != null || !live || !loaded || applyingRows || host.Active != this ||
                List.SelectedIndices.Count != 1 || List.VirtualListSize != rows.Length) return;
            int index = List.SelectedIndices[0];
            if (rows[index].Path != path) return;
            List.EnsureVisible(index);
            editingIndex = index;
            editing = rows[index];
            editingTab = Tab;
            long created = editing.Created;
            bool folder = editing.Folder;
            editingIdentity = Task.Run(() => Actions.RenameIdentity(path, created, folder));
            var box = nameBox = new NameInputBox {
                Name = "inlineRename", AccessibleName = "新しい名前", Text = editing.Name,
                Font = List.Font, BorderStyle = BorderStyle.FixedSingle, HideSelection = false
            };
            nameHint = new Label { Name = "nameHint", UseMnemonic = false, AutoEllipsis = true,
                TextAlign = ContentAlignment.MiddleLeft, BackColor = ExplorerColors.Surface,
                Font = List.Font, Visible = false };
            List.Controls.Add(nameHint);
            List.Controls.Add(box);
            nameHint.BringToFront();
            box.BringToFront();
            box.TextChanged += (s,e) => ShowNameHint();
            box.CompositionChanged += () => { if (nameBox == box) ShowNameHint(); };
            box.PreviewKeyDown += (s,e) => {
                if (e.KeyData == Keys.Enter || e.KeyData == Keys.Escape || e.KeyData == Keys.F2 ||
                    e.KeyData == Keys.Tab || e.KeyData == (Keys.Shift | Keys.Tab))
                    e.IsInputKey = true;
            };
            box.KeyDown += (s,e) => {
                if (box.Composing) return;
                int step = e.KeyData == Keys.Tab ? 1 : e.KeyData == (Keys.Shift | Keys.Tab) ? -1 : 0;
                if (step == 0 && e.KeyData != Keys.Enter && e.KeyData != Keys.Escape && e.KeyData != Keys.F2) return;
                e.SuppressKeyPress = true;
                if (box.ReadOnly) return;
                if (e.KeyData == Keys.Escape) CloseNameBox(true);
                else if (e.KeyData == Keys.Enter || step != 0) SubmitName(true, step);
                else SelectName(box.SelectionLength != box.TextLength);
            };
            box.LostFocus += (s,e) => { if (box == nameBox && !box.ReadOnly) SubmitName(false); };
            ShowNameHint();
            if (box != nameBox) return;
            box.Focus();
            SelectName(false);
        }

        void SelectName(bool all)
        {
            int dot = all || editing.Folder ? -1 : nameBox.Text.LastIndexOf('.');
            nameBox.Select(0, dot > 0 ? dot : nameBox.TextLength);
        }

        void PositionNameBox()
        {
            if (nameBox == null || !loaded || applyingRows || rows.Length != List.VirtualListSize) return;
            int index = editingIndex;
            if (index < 0 || index >= rows.Length || rows[index].Path != editing.Path || rows[index].Folder != editing.Folder)
                index = editingIndex = Array.FindIndex(rows, r => r.Path == editing.Path && r.Folder == editing.Folder);
            if (index < 0 || Tab != editingTab) { CloseNameBox(false); return; }
            var rect = CaptionBounds(index);
            var bounds = List.ClientRectangle;
            if (!bounds.IntersectsWith(rect)) { CloseNameBox(false); return; }
            int padding = LogicalToDeviceUnits(12);
            int width = Math.Min(bounds.Width, Math.Max(LogicalToDeviceUnits(136),
                TextRenderer.MeasureText(nameBox.Text, List.Font).Width + padding));
            int left = Tab.Pictures ? rect.Left + (rect.Width - width) / 2 : rect.Left - 2;
            int height = nameBox.PreferredHeight;
            int top = Math.Max(0, Math.Min(bounds.Height - height, rect.Top + (rect.Height - height) / 2));
            left = Math.Max(0, Math.Min(bounds.Width - width, left));
            if (!Tab.Pictures)
            {
                // Do not leave a fragment of a date, file type or size beside the editor.
                int edge = List.GetItemRect(index).Left;
                foreach (ColumnHeader column in List.Columns)
                {
                    edge += column.Width;
                    if (edge >= left + width)
                    {
                        if (column.Index > 0) width = Math.Min(bounds.Width, edge) - left;
                        break;
                    }
                }
            }
            nameBox.SetBounds(left, top, width, height);
            if (!nameHint.Visible) return;
            int w = Math.Min(bounds.Width, TextRenderer.MeasureText(nameHint.Text, List.Font).Width + padding);
            int h = List.Font.Height + LogicalToDeviceUnits(8);
            nameHint.SetBounds(Math.Max(0, Math.Min(left, bounds.Width - w)),
                top + height + h <= bounds.Height ? top + height : Math.Max(0, top - h), w, h);
        }

        void ShowNameHint(string error = null)
        {
            if (nameBox.Composing) { nameHint.Visible = false; return; }
            string name = nameBox.Text;
            string hint = error ?? Actions.NameError(name);
            nameHint.ForeColor = ExplorerColors.ErrorInk;
            if (hint.Length == 0 && !editing.Folder && editing.Name.LastIndexOf('.') > 0)
            {
                string original = Path.GetExtension(editing.Name);
                string ext = name.LastIndexOf('.') > 0 ? Path.GetExtension(name) : "";
                if (!String.Equals(original, ext, StringComparison.OrdinalIgnoreCase))
                    hint = ext.Length == 0 ? "拡張子がなくなります。元の形式は " + original + " です。" :
                        "拡張子を変更してもファイル形式は変わりません。 " + original + " → " + ext;
            }
            if (hint.Length == 0 && !String.IsNullOrEmpty(Tab.Filter) && !SearchTerms.NameFilter(Tab.Filter)(name))
            {
                nameHint.ForeColor = ExplorerColors.DropEdge;
                hint = "変更後は絞り込みで隠れます。一覧で Esc を押すと解除できます。";
            }
            nameHint.Text = hint;
            nameHint.Visible = hint.Length != 0;
            PositionNameBox();
        }

        void CloseNameBox(bool focus)
        {
            if (nameBox == null) return;
            var box = nameBox;
            nameBox = null;
            editing = null;
            editingTab = null;
            editingIdentity = null;
            if (focus && !Disposing && !List.IsDisposed) List.Focus();
            nameHint.Dispose();
            nameHint = null;
            box.Dispose();
        }

        void ContinueRename(FolderTab tab, string target)
        {
            if (target == null || IsDisposed || !live || !loaded || applyingRows || nameBox != null ||
                host.Active != this || Tab != tab || !List.Focused || rows.Length != List.VirtualListSize) return;
            int index = Array.FindIndex(rows, r => r.Path == target);
            if (index < 0) return;
            List.SelectedIndices.Clear();
            List.Items[index].Selected = List.Items[index].Focused = true;
            SendMessage(List.Handle, SetSelectionMark, IntPtr.Zero, (IntPtr)index);
            StartRename(target);
        }

        internal async void SubmitName(bool enter, int step = 0)
        {
            var box = nameBox;
            if (box == null || box.ReadOnly || Disposing || host.IsDisposed || host.Disposing) return;
            if (box.Composing)
            {
                if (!enter) CloseNameBox(false);
                return;
            }
            string value = box.Text;
            if (editingTab != Tab) { CloseNameBox(enter); return; }
            // Remember the neighbour before sorting can move the edited item.
            int adjacent = editingIndex + step;
            string target = step != 0 && adjacent >= 0 && adjacent < rows.Length ? rows[adjacent].Path : null;
            if (value == editing.Name)
            {
                CloseNameBox(enter);
                ContinueRename(Tab, target);
                return;
            }
            string error = Actions.NameError(value);
            if (error.Length != 0)
            {
                if (enter) ShowNameHint(error);
                else { CloseNameBox(false); host.TabHint(error); }
                return;
            }
            var sourceTab = editingTab;
            string source = editing.Path;
            var identity = editingIdentity;
            box.ReadOnly = true;
            if (!enter) CloseNameBox(false);
            try
            {
                await host.ApplyNameAsync(this, sourceTab, source, value, identity);
                if (box == nameBox) CloseNameBox(enter && box.Focused);
                if (target != null && !IsDisposed && host.Active == this && Tab == sourceTab && List.Focused)
                {
                    int listing = version;
                    var refresh = renameListing;
                    if (refresh != null) await refresh;
                    if (listing == version) ContinueRename(sourceTab, target);
                }
            }
            catch (Exception ex)
            {
                if (IsDisposed || host.IsDisposed) return;
                if (ex is InvalidOperationException && box == nameBox)
                {
                    CloseNameBox(box.Focused);
                    host.TabHint(ex.Message);
                    return;
                }
                var native = ex as System.ComponentModel.Win32Exception;
                string reason = native != null && (native.NativeErrorCode == 80 || native.NativeErrorCode == 183)
                    ? "同じ名前が既にあります。別の名前を入力してください。" : ex.Message;
                if (box != nameBox) { host.TabHint(reason); return; }
                box.ReadOnly = false;
                ShowNameHint(reason);
                if (box == nameBox && host.Active == this) { box.Focus(); SelectName(false); }
            }
        }
    }
}
